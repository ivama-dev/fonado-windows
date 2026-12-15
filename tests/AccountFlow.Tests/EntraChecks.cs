using System.Buffers.Text;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Fonado.Windows.Accounts;

internal static class EntraChecks
{
    private sealed class UnavailableSessionStore : IDeviceSessionStore
    {
        public int Writes { get; private set; }
        public DeviceSession? Load() => null;
        public void Save(DeviceSession session) { Writes++; throw new IOException("Synthetic storage failure"); }
        public void Clear() { }
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
    }

    private static async Task RejectAsync(Task attempt, string expected = "")
    {
        try { await attempt; throw new Exception("Invalid Microsoft login succeeded"); }
        catch (AccountException ex) { Check(ex.Message.Contains(expected), "Wrong login error message"); }
    }

    private static async Task SendAsync(int port, string target, bool valid, CancellationToken ct, string? host = null)
    {
        using var client = new TcpClient(AddressFamily.InterNetwork);
        await client.ConnectAsync(IPAddress.Loopback, port, ct);
        using var stream = client.GetStream();
        var request = $"GET {target} HTTP/1.1\r\nHost: {host ?? $"127.0.0.1:{port}"}\r\nConnection: close\r\n\r\n";
        await stream.WriteAsync(Encoding.ASCII.GetBytes(request), ct);
        using var reader = new StreamReader(stream);
        var reply = await reader.ReadToEndAsync(ct);
        Check(reply.StartsWith(valid ? "HTTP/1.1 200 " : "HTTP/1.1 400 "), "Unexpected loopback status");
        Check(reply.Contains("Cache-Control: no-store") && !reply.Contains(target), "Unsafe callback response");
    }

    public static async Task RunAsync(bool checkDpapi)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(25));
        var ct = timeout.Token;
        var handler = new QueueHandler();
        var store = new MemorySessionStore(null);
        var device = Guid.NewGuid().ToString();
        using var client = new AccountClient(handler, store, device);
        var code = Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(32));
        var token = new string('t', 43);
        var state = "";
        var challenge = "";
        var port = 0;
        Task<bool> Launch(Uri uri)
        {
            Check(uri.GetLeftPart(UriPartial.Path) == "https://konto.fonado.ai/v1/cloud/entra/native" && uri.Fragment == "", "Wrong browser endpoint");
            var args = uri.Query[1..].Split('&').Select(v => v.Split('=')).ToDictionary(pair => pair[0], pair => pair[1]);
            Check(args.Count == 4 && args["platform"] == "windows", "Unexpected login parameter");
            port = int.Parse(args["port"]);
            Check(port is >= 1024 and <= 65535, "Invalid loopback port");
            Check(state != args["state"] && challenge != args["challenge"], "Attempt reused state or challenge");
            state = args["state"];
            challenge = args["challenge"];
            Check(state.Length == 43 && challenge.Length == 43 && state != challenge && Base64Url.DecodeFromChars(state).Length == 32, "Invalid state or challenge");
            return Task.FromResult(true);
        }

        string Grant(long expires, long deviceExpires) => JsonSerializer.Serialize(new
        {
            token, email = "test@example.test", user_id = "user", device_id = device,
            refresh_token = new string('r', 43), expires_at = expires, device_expires_at = deviceExpires
        });
        var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var grant = Grant(now + 600, now + 86400);
        foreach (var remember in new[] { false, true })
        {
            var attempt = client.SignInWithMicrosoftAsync(Launch, remember, ct);
            if (attempt.IsCompleted) await attempt;
            await RejectAsync(client.SignInWithMicrosoftAsync(Launch, remember, ct));
            var target = $"/entra?state={state}&code={code}";
            foreach (var invalid in new[] { target + "&code=" + code, target + "&error=failed", target[0..^1],
                         target.Replace("/entra?", "/entra/?"), target.Replace(state, new string('x', 43)),
                         target.Replace(code, new string('%', 43)), "/favicon.ico" })
                await SendAsync(port, invalid, false, ct);
            foreach (var host in new[] { $"localhost:{port}", $"127.0.0.1:{port-1}", $"127.0.0.1:{port}\r\nHost: 127.0.0.1:{port}" })
                await SendAsync(port, target, false, ct, host);
            Check(!attempt.IsCompleted && handler.RequestPaths.Count == 0, "Invalid callback consumed attempt");
            var json = remember
                ? grant
                : JsonSerializer.Serialize(new { token, email = "test@example.test", user_id = "user" });
            handler.Add("account/entra/exchange", json, request =>
            {
                Check(request.Method == HttpMethod.Post && request.Headers.Authorization == null && request.RequestUri!.Query == "", "Invalid exchange");
                using var data = JsonDocument.Parse(request.Content!.ReadAsStringAsync().GetAwaiter().GetResult());
                var body = data.RootElement;
                var verifier = body.GetProperty("verifier").GetString()!;
                Check(body.GetProperty("code").GetString() == code && verifier.Length == 43 && verifier != state &&
                    Base64Url.DecodeFromChars(verifier).Length == 32 &&
                    Base64Url.EncodeToString(SHA256.HashData(Encoding.ASCII.GetBytes(verifier))) == challenge, "Invalid code or proof");
                Check(body.EnumerateObject().Count() == (remember ? 4 : 2), "Unexpected exchange fields");
                if (remember) Check(body.GetProperty("device_id").GetString() == device && body.GetProperty("device_name").GetString() is { Length: > 0 and <= 80 }, "Device information missing");
            });
            await SendAsync(port, target, true, ct);
            await attempt;
            Check(client.SignedIn && client.CanRenew == remember && (store.Value != null) == remember, "Incorrect session persistence");
            handler.Add("account/me", """{"id":"user","email":"test@example.test","auth_method":"entra"}""",
                request => Check(request.Headers.Authorization?.Parameter == token, "Missing Fonado session"));
            Check((await client.GetAccountAsync(ct)).AuthMethod == "entra", "Microsoft session was not recognized");
            using (var restarted = new AccountClient(new QueueHandler(), store, device))
                Check(await restarted.RestoreAtStartupAsync(ct) == remember && restarted.CanRenew == remember,
                    "Microsoft login did not respect the persistence choice after restart");
            client.SignOut();
            Check(store.Value is null && !client.SignedIn, "Microsoft logout left a persisted login");
            handler.RequestPaths.Clear();
        }
        foreach (var error in new[] { "unlinked", "cancelled", "failed", "entra_suspended" })
        {
            var attempt = client.SignInWithMicrosoftAsync(Launch, false, ct);
            await SendAsync(port, $"/entra?error={error}&state={state}", true, ct);
            await RejectAsync(attempt, error switch { "unlinked" => "Microsoft 365", "cancelled" => "abgebrochen", "entra_suspended" => "gesperrt", _ => "fehlgeschlagen" });
        }
        await RejectAsync(client.SignInWithMicrosoftAsync(_ => Task.FromResult(false), false, ct), "Browser");
        using var cancelled = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var pending = client.SignInWithMicrosoftAsync(Launch, false, cancelled.Token);
        cancelled.Cancel();
        try { await pending; throw new Exception("Browser cancellation ignored"); } catch (OperationCanceledException) { }
        var stale = client.SignInWithMicrosoftAsync(Launch, true, ct);
        client.SignOut();
        await SendAsync(port, $"/entra?state={state}&code={code}", true, ct);
        try { await stale; throw new Exception("Stale callback accepted"); } catch (OperationCanceledException) { }
        Check(handler.RequestPaths.Count == 0 && !client.SignedIn && store.Value == null, "Aborted login reached exchange or persisted a session");
        var wrongDevice = client.SignInWithMicrosoftAsync(Launch, true, ct);
        handler.Add("account/entra/exchange", JsonSerializer.Serialize(new { token, email = "test@example.test", user_id = "user",
            device_id = Guid.NewGuid().ToString(), refresh_token = new string('r', 43), expires_at = 1900000000, device_expires_at = 2000000000 }));
        await SendAsync(port, $"/entra?state={state}&code={code}", true, ct);
        await RejectAsync(wrongDevice);
        Check(!client.SignedIn && store.Value == null && handler.Remaining == 0, "Invalid device response stored");
        var expired = client.SignInWithMicrosoftAsync(Launch, true, ct);
        handler.Add("account/entra/exchange", Grant(now - 120, now - 60));
        await SendAsync(port, $"/entra?state={state}&code={code}", true, ct);
        await RejectAsync(expired);
        Check(!client.SignedIn && store.Value == null, "Expired Microsoft device grant persisted");

        var late = client.SignInWithMicrosoftAsync(Launch, true, ct);
        handler.Add("account/entra/exchange", grant, _ => client.SignOut());
        await SendAsync(port, $"/entra?state={state}&code={code}", true, ct);
        try { await late; throw new Exception("Exchange response after sign-out was accepted"); } catch (OperationCanceledException) { }
        Check(!client.SignedIn && store.Value == null, "Late Microsoft exchange restored a logged-out session");

        var unavailable = new UnavailableSessionStore();
        var fallbackHandler = new QueueHandler();
        using (var fallback = new AccountClient(fallbackHandler, unavailable, device))
        {
            fallbackHandler.Add("account/entra/exchange", grant);
            var attempt = fallback.SignInWithMicrosoftAsync(Launch, true, ct);
            await SendAsync(port, $"/entra?state={state}&code={code}", true, ct);
            await attempt;
            fallback.RememberAccessSession(new AccountSummary { Id = "user", Email = "test@example.test" });
            Check(fallback.SignedIn && !fallback.Remembered && !fallback.CanRenew && fallback.RememberFailed &&
                unavailable.Writes == 1 && fallbackHandler.Remaining == 0, "Storage failure lost a valid login or retried persistence");
            fallback.SignOut();
            Check(!fallback.SignedIn && !fallback.RememberFailed, "Sign-out retained failed persistence flags");
        }
        foreach (var policy in new[] { "entra_suspended", "entra_required" })
        {
            var launches = 0;
            handler.Add("account/code", """{"code":"entra_required"}""", status:HttpStatusCode.Forbidden);
            handler.Add("account/entra/exchange", JsonSerializer.Serialize(new { code=policy }), status:HttpStatusCode.Forbidden);
            var handoff = client.RunEmailSignInAsync(token => client.SendCodeAsync("user@example.test", token),
                token => client.SignInWithMicrosoftAsync(uri => { launches++; return Launch(uri); }, true, token), ct);
            await SendAsync(port, $"/entra?state={state}&code={code}", true, ct);
            await RejectAsync(handoff, policy == "entra_suspended" ? "gesperrt" : "Microsoft");
            Check(launches == 1 && !client.SignedIn && store.Value == null && handler.Remaining == 0, "Microsoft handoff recursed or persisted a failed exchange");
        }
        var successfulLaunches = 0;
        handler.Add("account/code", """{"code":"entra_required"}""", status:HttpStatusCode.Forbidden);
        handler.Add("account/entra/exchange", grant);
        var requiredLogin = client.RunEmailSignInAsync(token => client.SendCodeAsync("user@example.test", token),
            token => client.SignInWithMicrosoftAsync(uri => { successfulLaunches++; return Launch(uri); }, true, token), ct);
        await SendAsync(port, $"/entra?state={state}&code={code}", true, ct);
        await requiredLogin;
        Check(successfulLaunches == 1 && client.SignedIn && client.CanRenew && store.Value is not null &&
            handler.Remaining == 0, "Required Microsoft handoff did not yield one remembered Fonado session");
        client.SignOut();
        if (checkDpapi)
        {
            // Use a fresh local DPAPI file without consulting any production credentials.
            var folder = Directory.CreateTempSubdirectory("FonadoEntra-");
            var file = Path.Combine(folder.FullName, "session.protected");
            try
            {
                var exchange = new QueueHandler();
                exchange.Add("account/entra/exchange", grant);
                using (var login = new AccountClient(exchange, new ProtectedSessionStore(folder.FullName), device))
                {
                    var signIn = login.SignInWithMicrosoftAsync(Launch, true, ct);
                    await SendAsync(port, $"/entra?state={state}&code={code}", true, ct);
                    await signIn;
                    Check(login.CanRenew && exchange.Remaining == 0, "Microsoft device login was not stored");
                }
                var fileBytes = File.ReadAllBytes(file);
                foreach (var value in new[] { token, new string('r', 43), "test@example.test" })
                    Check(fileBytes.AsSpan().IndexOf(Encoding.UTF8.GetBytes(value)) < 0 &&
                          fileBytes.AsSpan().IndexOf(Encoding.Unicode.GetBytes(value)) < 0, "Unexpected plaintext in DPAPI file");
                using var restored = new AccountClient(new QueueHandler(), new ProtectedSessionStore(folder.FullName), device);
                Check(await restored.RestoreAtStartupAsync(ct) && restored.CanRenew, "Microsoft device grant did not survive DPAPI restore");
                restored.SignOut();
                Check(!File.Exists(file) && !restored.SignedIn, "Microsoft device grant survived sign-out");
                Console.WriteLine("PASS: Microsoft loopback exchange, Windows DPAPI persistence, fresh client restore and logout.");
            }
            finally
            {
                File.Delete(file);
                folder.Delete();
            }
        }
        Console.WriteLine("PASS: Microsoft browser login, loopback isolation, PKCE, cancellation, stale attempts and Fonado session exchange.");
        Console.WriteLine("PASS: Microsoft handoff, restart, opt-out, failed storage, expired grant, logout and late exchange.");
    }
}
