using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Fonado.Windows.Accounts;

internal static class SessionRestartTests
{
    private const string ChildScope = "FONADO_SYNTHETIC_SESSION_RESTART";
    private const string User = "restart-test";
    private const string Email = "restart@example.invalid";
    private static readonly string Access = new('r', 43);
    private static readonly string Refresh = new('s', 43);
    private static readonly string LegacyAccess = new('t', 43);

    private static string Folder(string id) => Path.Combine(Path.GetTempPath(), "fonado-session-restart-" + id);
    private static ProtectedSessionStore Open(string folder) => new(folder, new WindowsSessionVault());

    public static async Task Run(Action<bool, string> check)
    {
        var id = Guid.NewGuid().ToString("N");
        var folder = Folder(id);
        var path = Path.Combine(folder, "session.windows");
        var legacyPath = Path.Combine(folder, "session.protected");
        var device = Guid.ParseExact(id, "N").ToString();
        var session = new DeviceSession
        {
            DeviceId = device, UserId = User, Email = Email, Token = LegacyAccess, RefreshToken = Refresh,
            ExpiresAt = DateTimeOffset.UtcNow.AddMinutes(5).ToUnixTimeSeconds(),
            DeviceExpiresAt = DateTimeOffset.UtcNow.AddDays(30).ToUnixTimeSeconds()
        };
        check(!Directory.Exists(folder), "Restart test requires a fresh directory");
        Directory.CreateDirectory(folder);
        try
        {
            new ProtectedSessionStore(folder).Save(session);
            var oldBytes = File.ReadAllBytes(legacyPath);
            check(Open(folder).Load()?.Token == LegacyAccess, "Legacy current-user DPAPI read");

            // Clearing the production store would create a sign-out marker and suppress the legacy read.
            oldBytes[^1] ^= 1;
            File.WriteAllBytes(legacyPath, oldBytes);
            var handler = new FakeHandler();
            using (var login = new AccountClient(handler, Open(folder), device))
            {
                try { login.Restore(); throw new Exception("Corrupt legacy session accepted"); }
                catch (AccountException ex) when (!ex.SessionExpired) { }
                check(!login.SignedIn && handler.RequestPaths.IsEmpty && !File.Exists(path) &&
                    File.ReadAllBytes(legacyPath).SequenceEqual(oldBytes),
                    "Unsuccessful restore must preserve the file and stay offline");

                session.Token = Access;
                var response = JsonSerializer.Serialize(session, new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower });
                handler.Next = request =>
                {
                    check(request.RequestUri!.AbsolutePath == "/v1/account/device/verify", "OTP recovery used wrong endpoint");
                    return Task.FromResult(FakeHandler.Response(response));
                };
                await login.VerifyDeviceAsync("synthetic-challenge", "123456", default);
                check(login.SignedIn && login.CanRenew && login.Remembered, "Remembered OTP login did not replace unreadable data");
                check(!File.Exists(legacyPath), "Successful OTP recovery left the old login file behind");
            }
            session.Token = LegacyAccess;
            await CheckRestart("device");

            var compatibility = new FakeHandler
            {
                Next = _ => Task.FromResult(FakeHandler.Response(JsonSerializer.Serialize(new { token = LegacyAccess })))
            };
            using (var login = new AccountClient(compatibility, Open(folder), device))
            {
                await login.VerifyAsync("synthetic-challenge", "123456", default);
                login.RememberAccessSession(new AccountSummary { Id = User, Email = Email });
                check(login.Remembered && !login.CanRenew, "Access-only compatibility session not persisted");
            }
            await CheckRestart("access");
        }
        finally
        {
            Open(folder).Clear();
            new ProtectedSessionStore(folder).Clear();
            File.Delete(path); // Remove only this disposable test directory's sign-out marker.
            Directory.Delete(folder);
        }

        async Task RunChild(string kind)
        {
            var start = new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = false, CreateNoWindow = true };
            if (string.Equals(Path.GetFileNameWithoutExtension(start.FileName), "dotnet", StringComparison.OrdinalIgnoreCase))
                start.ArgumentList.Add(typeof(SessionRestartTests).Assembly.Location);
            start.ArgumentList.Add("--session-restart-child");
            start.ArgumentList.Add(id);
            start.Environment[ChildScope] = id + ":" + kind;
            using var child = Process.Start(start) ?? throw new Exception("Could not launch restart test");
            await child.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(30));
            check(child.ExitCode == 0, $"Fresh process failed {kind} session check ({child.ExitCode})");
        }

        async Task CheckRestart(string kind)
        {
            var bytes = File.ReadAllBytes(path);
            foreach (var value in new[] { Access, Refresh, LegacyAccess, Email })
                check(bytes.AsSpan().IndexOf(Encoding.UTF8.GetBytes(value)) < 0 &&
                    bytes.AsSpan().IndexOf(Encoding.Unicode.GetBytes(value)) < 0, "Unprotected session data found in file");
            var inVault = bytes.AsSpan().StartsWith("Fonado.Windows.Session.v1:"u8);
            var format = inVault ? "Windows Credential Manager" : "current-user DPAPI";

            // Model a running old client which saves, then clears, its own login on a stale 401.
            var legacy = new ProtectedSessionStore(folder);
            legacy.Save(session);
            var current = Open(folder).Load();
            check(current is not null && current.Token == (kind == "device" ? Access : LegacyAccess) && current.AccessOnly == (kind == "access"),
                "A legacy write superseded the current login");
            legacy.Clear();
            check(!File.Exists(legacyPath) && File.ReadAllBytes(path).SequenceEqual(bytes),
                "Legacy logout removed or changed the current login");
            await RunChild(kind);

            using var reopened = new AccountClient(new FakeHandler(), Open(folder), device);
            check(reopened.Restore(), "Closing the second process removed the login");
            reopened.SignOut();
            check(File.ReadAllBytes(path).AsSpan().SequenceEqual("Fonado.Windows.SignedOut.v1"u8) &&
                Open(folder).Load() is null, "Logout did not leave only a signed-out marker");
            if (inVault)
            {
                var testEntry = Guid.ParseExact(Encoding.ASCII.GetString(bytes)["Fonado.Windows.Session.v1:".Length..], "N");
                try
                {
                    CryptographicOperations.ZeroMemory(new WindowsSessionVault().Read(testEntry));
                    throw new Exception("Logout left the synthetic credential in Windows Credential Manager");
                }
                catch (CryptographicException ex) when ((ex.HResult & 0xffff) == 1168) { } // ERROR_NOT_FOUND
            }
            // A stale client may finish its own write after logout. Even a fresh process must stay signed out.
            legacy.Save(session);
            check(legacy.Load()?.Token == LegacyAccess && Open(folder).Load() is null, "Legacy data revived a logged-out session");
            await RunChild("signed-out");
            legacy.Clear();
            Console.WriteLine($"PASS: {kind} session via {format}, no plaintext, restart after legacy deletion, logout blocked stale legacy login.");
        }
    }

    // The child accepts only the parent's fresh test ID, never a path. No application profile or network.
    public static int Child(string testId)
    {
        try
        {
            if (!Guid.TryParseExact(testId, "N", out var guid) || guid.ToString("N") != testId) return 2;
            var scope = Environment.GetEnvironmentVariable(ChildScope);
            var deviceLogin = scope == testId + ":device";
            var signedOut = scope == testId + ":signed-out";
            if (!deviceLogin && !signedOut && scope != testId + ":access") return 3;
            var folder = Folder(testId);
            var legacyPath = Path.Combine(folder, "session.protected");
            if (File.GetAttributes(folder).HasFlag(FileAttributes.ReparsePoint) ||
                File.GetAttributes(Path.Combine(folder, "session.windows")).HasFlag(FileAttributes.ReparsePoint) ||
                File.Exists(legacyPath) != signedOut || (signedOut && File.GetAttributes(legacyPath).HasFlag(FileAttributes.ReparsePoint))) return 4;
            var store = Open(folder);
            var saved = store.Load();
            using var client = new AccountClient(new FakeHandler(), store, guid.ToString());
            if (signedOut) return saved is null && !client.Restore() && !client.SignedIn ? 0 : 8;
            if (saved is null || saved.DeviceId != guid.ToString() || saved.UserId != User || saved.Email != Email ||
                saved.AccessOnly == deviceLogin || saved.Token != (deviceLogin ? Access : LegacyAccess) ||
                saved.RefreshToken != (deviceLogin ? Refresh : "")) return 5;
            return client.Restore() && client.SignedIn && client.Remembered && client.CanRenew == deviceLogin ? 0 : 6;
        }
        catch { return 7; } // Never print file contents, credentials or exception details from the child.
    }
}
