using System.Buffers.Text;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;

namespace Fonado.Windows.Accounts;

public sealed partial class AccountClient
{
    private bool entraPending;

    // Only the three explicit email actions use this boundary. Neither background
    // refresh nor the follow-up Microsoft attempt can recursively open a browser.
    internal async Task RunEmailSignInAsync(Func<CancellationToken, Task> email, Func<CancellationToken, Task> microsoft, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (SignedIn || entraPending) throw new AccountException("Es läuft bereits eine Anmeldung.");
        try { await email(ct); }
        catch (AccountException ex) when (ex is { StatusCode: 403, ServiceCode: "entra_required" } && !SignedIn)
        {
            ct.ThrowIfCancellationRequested();
            await microsoft(ct);
        }
    }

    internal async Task SignInWithMicrosoftAsync(Func<Uri, Task<bool>> launch, bool remember, CancellationToken ct)
    {
        if (SignedIn || entraPending) throw new AccountException("Es läuft bereits eine Anmeldung.");
        if (remember && (sessionStore is null || !Guid.TryParseExact(sessionDeviceId, "D", out var id) || id.ToString() != sessionDeviceId))
            throw new AccountException("Die Geräteanmeldung ist nicht verfügbar.");

        var generation = loginGeneration;
        entraPending = true;
        try
        {
            var (code, verifier) = await EntraBrowser.AuthorizeAsync(launch, ct);
            ct.ThrowIfCancellationRequested();
            if (generation != loginGeneration) throw new OperationCanceledException();

            var name = DeviceInformation.Current().Hostname;
            object body = remember
                ? new { code, verifier, device_id = sessionDeviceId, device_name = name.Length == 0 ? DeviceInformation.Name : name }
                : new { code, verifier };
            DeviceSession result;
            try { result = await RequestAsync<DeviceSession>("account/entra/exchange", body, ct, false); }
            catch (AccountException ex) when (ex.ServiceCode is null && ex.StatusCode is (400 or 401 or 403 or 409))
            {
                throw new AccountException(ex.StatusCode switch
                {
                    403 => EntraBrowser.LinkHelp,
                    409 => "Zu viele angemeldete Geräte. Versuche es ohne „Auf diesem PC angemeldet bleiben“ oder wende dich an deinen Administrator.",
                    _ => "Die Microsoft-Anmeldung ist ungültig oder abgelaufen. Bitte starte sie erneut."
                });
            }
            ct.ThrowIfCancellationRequested();
            if (generation != loginGeneration) throw new OperationCanceledException();
            if (result.Token is not { Length: >= 32 and <= 128 } || string.IsNullOrWhiteSpace(result.Token) || string.IsNullOrWhiteSpace(result.Email) ||
                string.IsNullOrWhiteSpace(result.UserId) || result.PendingRequestId is not null || result.AccessOnly ||
                (remember ? string.IsNullOrWhiteSpace(result.RefreshToken) : !string.IsNullOrEmpty(result.RefreshToken)))
                throw new AccountException("Die Microsoft-Anmeldung konnte nicht sicher übernommen werden.");

            if (remember) AcceptDeviceLogin(result);
            else SetTemporaryToken(result.Token, remember: false);
        }
        finally { entraPending = false; }
    }
}

// Only the one-time Fonado code crosses loopback. The verifier stays in memory
// until exchange with the account service. This flow uses no local Microsoft tokens.
internal static class EntraBrowser
{
    internal const string LinkHelp = "Verknüpfe dein Microsoft-Konto zuerst im Fonado-Kundenportal unter „Microsoft 365“. Melde dich dort mit deinem bisherigen Fonado-Zugang an.";

    internal static async Task<(string Code, string Verifier)> AuthorizeAsync(Func<Uri, Task<bool>> launch, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(ct);
        lifetime.CancelAfter(TimeSpan.FromMinutes(5));
        var cancel = lifetime.Token;
        var verifier = Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(32));
        var challenge = Base64Url.EncodeToString(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));
        var state = Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(32));

        try
        {
            using var listener = new TcpListener(IPAddress.Loopback, 0) { ExclusiveAddressUse = true };
            listener.Start(8);
            var endpoint = (IPEndPoint)listener.LocalEndpoint;
            if (endpoint.Port < 1024) throw new AccountException("Kein freier Port für die Microsoft-Anmeldung.");
            var uri = new Uri($"https://konto.fonado.ai/v1/cloud/entra/native?platform=windows&challenge={challenge}&state={state}&port={endpoint.Port}");
            if (!await launch(uri).WaitAsync(cancel))
                throw new AccountException("Der Browser konnte nicht geöffnet werden. Bitte prüfe deinen Standardbrowser.");

            while (true)
            {
                using var client = await listener.AcceptTcpClientAsync(cancel);
                if (!endpoint.Equals(client.Client.LocalEndPoint) ||
                    client.Client.RemoteEndPoint is not IPEndPoint peer || !peer.Address.Equals(IPAddress.Loopback)) continue;
                var (code, error) = await ReceiveAsync(client.GetStream(), endpoint, state, cancel);
                cancel.ThrowIfCancellationRequested();
                if (code is not null) return (code, verifier);
                if (error is not null) throw new AccountException(error switch
                {
                    "unlinked" => LinkHelp,
                    "entra_suspended" => AccountException.SuspendedMessage,
                    "cancelled" => "Die Microsoft-Anmeldung wurde abgebrochen.",
                    _ => "Die Microsoft-Anmeldung ist fehlgeschlagen. Bitte versuche es erneut."
                });
            }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new AccountException("Die Zeit für die Microsoft-Anmeldung ist abgelaufen. Bitte starte sie erneut.");
        }
        catch (SocketException)
        {
            throw new AccountException("Die lokale Verbindung für die Microsoft-Anmeldung konnte nicht hergestellt werden.");
        }
    }

    private static async Task<(string? Code, string? Error)> ReceiveAsync(NetworkStream stream, IPEndPoint endpoint, string state, CancellationToken ct)
    {
        // Browsers can open speculative connections. Bound each read and ignore
        // unrelated requests without consuming this sign-in attempt.
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(3));
        var buffer = new byte[16384];
        var length = 0;
        (string? Code, string? Error) result = default;
        try
        {
            while (length < buffer.Length)
            {
                var read = await stream.ReadAsync(buffer.AsMemory(length), timeout.Token);
                if (read == 0) return default;
                length += read;
                var end = buffer.AsSpan(0, length).IndexOf("\r\n\r\n"u8);
                if (end < 0) continue;
                if (end + 4 == length)
                    result = ParseCallback(Encoding.ASCII.GetString(buffer, 0, end), endpoint, state);
                break;
            }
            var accepted = result != default;
            var status = accepted ? "200 OK" : "400 Bad Request";
            var message = accepted ? "Du kannst dieses Fenster schließen und zu Fonado zurückkehren." : "Ungültige Anfrage.";
            var response = $"HTTP/1.1 {status}\r\nContent-Type: text/plain; charset=utf-8\r\nCache-Control: no-store\r\n" +
                "Referrer-Policy: no-referrer\r\nContent-Security-Policy: default-src 'none'; frame-ancestors 'none'\r\n" +
                $"Connection: close\r\nContent-Length: {Encoding.UTF8.GetByteCount(message)}\r\n\r\n{message}";
            await stream.WriteAsync(Encoding.UTF8.GetBytes(response), timeout.Token);
        }
        catch (IOException) { }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { }
        return result;
    }

    private static (string? Code, string? Error) ParseCallback(string headers, IPEndPoint endpoint, string state)
    {
        var lines = headers.Split("\r\n");
        var request = lines[0].Split(' ');
        if (request is not ["GET", var target, "HTTP/1.1"] || !target.StartsWith("/entra?", StringComparison.Ordinal)) return default;
        var foundHost = false;
        foreach (var header in lines.Skip(1))
        {
            var separator = header.IndexOf(':');
            if (separator <= 0 || header[..separator].Any(char.IsWhiteSpace)) return default;
            var name = header[..separator];
            if (name.Equals("Transfer-Encoding", StringComparison.OrdinalIgnoreCase) ||
                name.Equals("Content-Length", StringComparison.OrdinalIgnoreCase)) return default;
            if (!name.Equals("Host", StringComparison.OrdinalIgnoreCase)) continue;
            if (foundHost || header[(separator + 1)..].Trim() != endpoint.ToString()) return default;
            foundHost = true;
        }
        var fields = target["/entra?".Length..].Split('&');
        if (!foundHost || fields.Length != 2) return default;
        var value = fields[0] == "state=" + state ? fields[1] : fields[1] == "state=" + state ? fields[0] : "";
        if (value is "error=cancelled" or "error=unlinked" or "error=failed" or "error=entra_suspended") return (null, value[6..]);
        if (!value.StartsWith("code=", StringComparison.Ordinal) || value.Length != 48) return default;
        var code = value[5..];
        return code.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_') ? (code, null) : default;
    }
}
