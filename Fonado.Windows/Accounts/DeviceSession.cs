using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Fonado.Windows.Accounts;

public sealed class DeviceSession
{
    public string Token { get; set; } = "";
    public string RefreshToken { get; set; } = "";
    public string DeviceId { get; set; } = "";
    public string UserId { get; set; } = "";
    public string Email { get; set; } = "";
    public long ExpiresAt { get; set; }
    public long DeviceExpiresAt { get; set; }
    public string? PendingRequestId { get; set; }
    public bool AccessOnly { get; set; }
    public DeviceSession Validate(string device, string? user = null)
    {
        if (DeviceId != device || !Guid.TryParse(DeviceId, out _) || (user is not null && UserId != user) || string.IsNullOrWhiteSpace(UserId) || string.IsNullOrWhiteSpace(Email) ||
            Token is not { Length: >= 32 and <= 128 } || RefreshToken is null ||
            (AccessOnly ? RefreshToken.Length != 0 || PendingRequestId is not null : RefreshToken.Length is < 32 or > 128 || ExpiresAt <= 0 || ExpiresAt > DeviceExpiresAt) ||
            (PendingRequestId is not null && !Guid.TryParse(PendingRequestId, out _)))
            throw new AccountException("Die Geräteanmeldung konnte nicht sicher übernommen werden.");
        return this;
    }
    public override string ToString() => "Fonado device session (protected)";
}
public interface IDeviceSessionStore
{
    DeviceSession? Load();
    void Save(DeviceSession session);
    void Clear();
}

// Older clients remove session.protected when a grant is revoked. They must
// never be able to remove a newer login, or resurrect an old one after logout.
public sealed class ProtectedSessionStore(string directory) : IDeviceSessionStore
{
    private const string Prefix = "Fonado.Windows.Session.v1:";
    private static readonly byte[] SignedOut = "Fonado.Windows.SignedOut.v1"u8.ToArray();
    private readonly ISessionVault? vault;
    internal ProtectedSessionStore(string directory, ISessionVault vault) : this(directory)
    {
        this.vault = vault;
        path = Path.Combine(directory, "session.windows");
    }
    private readonly string path = Path.Combine(directory, "session.protected");
    private readonly string legacyPath = Path.Combine(directory, "session.protected");
    private byte[]? observed;
    private bool hasObserved;
    private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower };
    private static Guid? Reference(byte[] bytes)
    {
        if (!bytes.AsSpan().StartsWith("Fonado.Windows.Session.v1:"u8)) return null;
        if (bytes.Length != Prefix.Length + 32 ||
            !Guid.TryParseExact(Encoding.ASCII.GetString(bytes, Prefix.Length, 32), "N", out var id) || id == Guid.Empty)
            throw new InvalidDataException();
        return id;
    }

    private static byte[]? ReadFile(string path)
    {
        try
        {
            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            // A malformed file still shadows older data. An explicit fresh
            // login can replace it without reading an unbounded allocation.
            if (file.Length is < 1 or > 65536) return [];
            var bytes = new byte[(int)file.Length];
            file.ReadExactly(bytes);
            return bytes;
        }
        catch (FileNotFoundException) { return null; }
        catch (DirectoryNotFoundException) { return null; }
    }

    private byte[]? Current() => ReadFile(path) ?? (vault is null ? null : ReadFile(legacyPath));

    // Keep read/compare/replace together even when another build of this
    // client is running from a different installation directory.
    private FileStream LockChanges()
    {
        Directory.CreateDirectory(directory);
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                return new FileStream(Path.Combine(directory, "session.lock"), FileMode.OpenOrCreate,
                    FileAccess.ReadWrite, FileShare.None, 1, FileOptions.DeleteOnClose);
            }
            catch (IOException ex) when ((ex.HResult & 0xffff) == 32 && attempt < 4)
            {
                Thread.Sleep(15);
            }
        }
    }
    private bool Changed(byte[]? current) => hasObserved &&
        ((current is null) != (observed is null) || !current.AsSpan().SequenceEqual(observed));
    private void Observe(byte[]? bytes)
    {
        observed = bytes;
        hasObserved = true;
    }
    private static Guid? PreviousReference(byte[]? bytes)
    {
        try { return bytes is null ? null : Reference(bytes); }
        catch (InvalidDataException) { return null; } // A fresh login may replace a damaged file.
    }

    public DeviceSession? Load()
    {
        var bytes = Current();
        Observe(bytes);
        if (bytes is null || bytes.AsSpan().SequenceEqual(SignedOut)) return null;
        if (bytes.Length == 0) throw new InvalidDataException();
        var plain = Reference(bytes) is { } id
            ? (vault ?? throw new InvalidDataException()).Read(id)
            : Transform(bytes, false);
        try { return JsonSerializer.Deserialize<DeviceSession>(plain, Json) ?? throw new InvalidDataException(); }
        finally { CryptographicOperations.ZeroMemory(plain); }
    }

    public void Save(DeviceSession session)
    {
        using var guard = LockChanges();
        var current = Current();
        if (Changed(current)) throw new IOException("Eine andere Fonado-Instanz hat die Anmeldung geändert.");
        var previous = PreviousReference(current);
        var plain = JsonSerializer.SerializeToUtf8Bytes(session, Json);
        var id = Guid.NewGuid();
        var staged = false;
        try
        {
            // Verify storage under this Windows login before replacing the
            // last known state, including the pending request for a rotation.
            staged = vault?.TryWrite(id, plain) == true;
            var file = staged ? Encoding.ASCII.GetBytes(Prefix + id.ToString("N")) : Transform(plain, true);
            var check = staged ? vault!.Read(id) : Transform(file, false);
            try
            {
                if (!CryptographicOperations.FixedTimeEquals(check, plain)) throw new CryptographicException();
            }
            finally { CryptographicOperations.ZeroMemory(check); }
            Commit(file);
            staged = false;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(plain);
            if (staged) vault!.Delete(id);
        }
        if (previous is { } old)
        {
            try { vault?.Delete(old); }
            catch (IOException) { /* The new grant has already been committed. Never roll it back. */ }
        }
    }

    private void Commit(byte[] contents)
    {
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var file = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                file.Write(contents);
                file.Flush(flushToDisk: true);
            }
            File.Move(temporary, path, true);
            Observe(contents);
            if (vault is not null)
            {
                // The new file is authoritative even if Windows still has
                // the legacy file open. Never fall back after this commit.
                try { File.Delete(legacyPath); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }
    public void Clear()
    {
        using var guard = LockChanges();
        var current = Current();
        // A late HTTP 401 in a second process belongs to its own login.
        if (Changed(current) || current is null || current.AsSpan().SequenceEqual(SignedOut)) return;
        var reference = PreviousReference(current);
        if (vault is null)
        {
            File.Delete(path);
            Observe(null);
        }
        else
        {
            Commit(SignedOut);
            if (reference is { } id) vault.Delete(id);
        }
    }
    [StructLayout(LayoutKind.Sequential)] private struct Blob { public int Length; public IntPtr Data; }
    [DllImport("crypt32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)] private static extern bool CryptProtectData(ref Blob input, string? description, IntPtr entropy, IntPtr reserved, IntPtr prompt, uint flags, out Blob output);
    [DllImport("crypt32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)] private static extern bool CryptUnprotectData(ref Blob input, IntPtr description, IntPtr entropy, IntPtr reserved, IntPtr prompt, uint flags, out Blob output);
    [DllImport("kernel32.dll")] private static extern IntPtr LocalFree(IntPtr memory);
    private static byte[] Transform(byte[] input, bool encrypt)
    {
        if (input.Length is < 1 or > 65536) throw new InvalidDataException();
        var pinned = GCHandle.Alloc(input, GCHandleType.Pinned);
        Blob result = default;
        try
        {
            var data = new Blob { Length = input.Length, Data = pinned.AddrOfPinnedObject() };
            var ok = encrypt ? CryptProtectData(ref data, "Fonado", IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, 1, out result)
                : CryptUnprotectData(ref data, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, 1, out result);
            if (!ok) throw new CryptographicException(Marshal.GetLastPInvokeError());
            var bytes = new byte[result.Length]; Marshal.Copy(result.Data, bytes, 0, bytes.Length); return bytes;
        }
        finally
        {
            if (result.Data != IntPtr.Zero)
            {
                if (!encrypt && result.Length > 0) Marshal.Copy(new byte[result.Length], 0, result.Data, result.Length);
                LocalFree(result.Data);
            }
            pinned.Free();
        }
    }
}

public sealed partial class AccountClient
{
    private IDeviceSessionStore? sessionStore;
    private string sessionDeviceId = "";
    internal string SessionDeviceId => sessionDeviceId;
    private DeviceSession? remembered;
    private int loginGeneration;
    private readonly SemaphoreSlim renewal = new(1, 1);
    public bool Remembered => remembered is not null;
    internal bool RememberFailed { get; private set; }
    internal bool SessionClearFailed { get; private set; }
    public bool CanRenew => remembered is { AccessOnly: false };
    public AccountClient(IDeviceSessionStore store, string deviceId) : this() { sessionStore = store; sessionDeviceId = deviceId; }
    public AccountClient(HttpMessageHandler handler, IDeviceSessionStore store, string deviceId) : this(handler) { sessionStore = store; sessionDeviceId = deviceId; }
    internal async Task<bool> RestoreAtStartupAsync(CancellationToken ct)
    {
        // The Windows profile or the credential store may not yet be ready at logon.
        // Retry only local reads, never an HTTP request, and do not cross a logout.
        var generation = loginGeneration;
        for (var attempt = 0; ; attempt++)
        {
            ct.ThrowIfCancellationRequested();
            if (generation != loginGeneration) throw new OperationCanceledException();
            try { return Restore(); }
            catch (AccountException ex) when (ex.ServiceCode == "local_session_unavailable" && attempt < 2)
            {
                await Task.Delay(attempt == 0 ? 300 : 900, ct);
            }
        }
    }

    public bool Restore()
    {
        DeviceSession? saved;
        try { saved = sessionStore?.Load(); }
        catch (CryptographicException)
        {
            throw new AccountException("Windows konnte die bisherige Anmeldung nicht entschlüsseln. Bitte melde dich erneut an und lass „Auf diesem PC angemeldet bleiben“ aktiviert.", serviceCode: "local_session_unavailable");
        }
        catch (Exception ex) when (ex is InvalidDataException or JsonException)
        {
            throw new AccountException("Die gespeicherte Anmeldung ist ungültig. Bitte melde dich erneut an.");
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        {
            throw new AccountException("Die gespeicherte Anmeldung ist gerade nicht lesbar. Bitte starte Fonado erneut.", serviceCode: "local_session_unavailable");
        }
        if (saved is null) return false;
        saved.Validate(sessionDeviceId);
        if (!saved.AccessOnly && saved.DeviceExpiresAt <= DateTimeOffset.UtcNow.ToUnixTimeSeconds()) { SignOut(); return false; }
        RememberFailed = false; remembered = saved; SetToken(saved.Token); return true;
    }
    private static bool IsSessionStorageError(Exception ex) =>
        ex is IOException or UnauthorizedAccessException or CryptographicException or InvalidDataException;

    private void ClearSavedLogin()
    {
        // A locked file or unavailable vault must not mask a 401 or prevent
        // the server-side revoke. Do not retry later against a different login.
        try
        {
            sessionStore?.Clear();
            SessionClearFailed = false;
        }
        catch (Exception ex) when (IsSessionStorageError(ex))
        {
            SessionClearFailed = true;
        }
    }

    private void SaveLogin(DeviceSession session)
    {
        try
        {
            sessionStore!.Save(session);
            remembered = session;
            RememberFailed = false;
            SessionClearFailed = false;
        }
        catch (Exception ex) when (IsSessionStorageError(ex))
        {
            // A successful sign-in consumes the one-time code. Keep the approved login usable
            // for this run and never misreport a failed write as a remembered login.
            remembered = null;
            RememberFailed = true;
        }
    }
    public void RememberAccessSession(AccountSummary summary)
    {
        if (remembered is not null || RememberFailed || sessionStore is null || !SignedIn) return;
        var saved = new DeviceSession { Token = token, DeviceId = sessionDeviceId, UserId = summary.Id, Email = summary.Email, AccessOnly = true };
        saved.Validate(sessionDeviceId); SaveLogin(saved);
    }
    public async Task VerifyDeviceAsync(string challenge, string code, CancellationToken ct)
    {
        if (sessionStore is null) throw new InvalidOperationException();
        var generation = loginGeneration;
        DeviceSession result;
        try { result = await RequestAsync<DeviceSession>("account/device/verify", new { challenge, code, device_id = sessionDeviceId, device_name = Environment.MachineName[..Math.Min(Environment.MachineName.Length, 80)] }, ct, false); }
        catch (AccountException ex) when (ex.StatusCode == 404)
        {
            // An older service must still permit ordinary OTP login. A missing route
            // did not consume the challenge; never retry an invalid/expired code here.
            await VerifyAsync(challenge, code, ct, remember: true); return;
        }
        if (generation != loginGeneration) throw new OperationCanceledException();
        AcceptDeviceLogin(result);
    }
    private void AcceptDeviceLogin(DeviceSession result)
    {
        result.Validate(sessionDeviceId);
        if (result.AccessOnly || result.DeviceExpiresAt <= DateTimeOffset.UtcNow.ToUnixTimeSeconds())
            throw new AccountException("Die Geräteanmeldung konnte nicht sicher übernommen werden.");
        SaveLogin(result); SetToken(result.Token);
    }
    private async Task RenewAsync(CancellationToken ct, string oldToken)
    {
        var generation = loginGeneration;
        await renewal.WaitAsync(ct);
        try
        {
            if (generation != loginGeneration) throw new OperationCanceledException();
            if (token != oldToken) return; // Another request already renewed this session.
            var saved = remembered ?? throw new AccountException("Bitte melde dich erneut an.", true);
            // Replaying an interrupted rotation returns the original response. Its
            // access token can have expired while the device grant is still valid.
            var limit = saved.PendingRequestId is null ? 1 : 2;
            for (var attempt = 0; attempt < limit; attempt++)
            {
                ct.ThrowIfCancellationRequested();
                if (generation != loginGeneration) throw new OperationCanceledException();
                var previousId = saved.PendingRequestId;
                saved.PendingRequestId ??= Guid.NewGuid().ToString();
                try { sessionStore!.Save(saved); } // Never rotate without a durable request ID.
                catch { saved.PendingRequestId = previousId; throw; }
                var next = await SendRequestAsync<DeviceSession>("account/device/refresh", new
                {
                    device_id = sessionDeviceId, refresh_token = saved.RefreshToken, request_id = saved.PendingRequestId
                }, ct, false);
                if (generation != loginGeneration) throw new OperationCanceledException();
                next.Validate(sessionDeviceId, saved.UserId);
                if (next.AccessOnly || next.DeviceExpiresAt <= DateTimeOffset.UtcNow.ToUnixTimeSeconds())
                    throw new AccountException("Die Geräteanmeldung konnte nicht sicher erneuert werden.");

                // Commit the rotated credential before using it again. Concurrent
                // callers must never retry their request with a stale access token.
                next.PendingRequestId = null;
                sessionStore.Save(next);
                saved = remembered = next;
                if (next.ExpiresAt <= DateTimeOffset.UtcNow.ToUnixTimeSeconds()) continue;
                token = next.Token;
                return;
            }
            throw new AccountException("Die erneuerte Sitzung ist bereits abgelaufen. Bitte prüfe die Uhrzeit auf diesem PC.");
        }
        catch (AccountException ex) when (ex.SessionExpired && generation == loginGeneration) { EndSession(ex); throw; }
        finally { renewal.Release(); }
    }
    public async Task SetPasswordAsync(string password, CancellationToken ct) => _ = await RequestAsync<AccountSummary>("account/password/set", new { password }, ct);
    public async Task RevokeDeviceAsync(CancellationToken ct)
    {
        var savedToken = token;
        var body = new { device_id = remembered?.DeviceId ?? sessionDeviceId };
        SignOut(); // Local sign-out is immediate, even if revocation cannot reach the server.
        if (savedToken.Length == 0) return;
        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(Endpoint, "account/logout"));
        request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", savedToken);
        request.Content = new ByteArrayContent(JsonSerializer.SerializeToUtf8Bytes(body, Json));
        request.Content.Headers.ContentType = new("application/json");
        using var response = await http.SendAsync(request, ct);
        if (!response.IsSuccessStatusCode) throw new AccountException("Du bist lokal abgemeldet. Die Geräteabmeldung im Kontodienst konnte nicht bestätigt werden.");
    }
}
