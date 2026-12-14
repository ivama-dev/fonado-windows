using System.Security.Cryptography;
using System.Text.Json;
using Fonado.Windows.Accounts;

internal static class SessionPersistenceTests
{
    private sealed class TestVault : ISessionVault
    {
        public readonly Dictionary<Guid, byte[]> Stored = [];
        public int Reads, Failures;
        public bool WrongValue, InvalidValue, DeleteDenied;
        public bool TryWrite(Guid id, byte[] bytes) { Stored.Add(id, bytes.ToArray()); return true; }
        public byte[] Read(Guid id)
        {
            Reads++;
            if (Failures-- > 0) throw new CryptographicException();
            if (InvalidValue) throw new InvalidDataException();
            return WrongValue ? [1] : Stored[id].ToArray();
        }
        public void Delete(Guid id)
        {
            if (DeleteDenied) throw new IOException("Synthetic vault unavailable");
            Stored.Remove(id);
        }
    }

    private sealed class LockedStore(DeviceSession session) : IDeviceSessionStore
    {
        public DeviceSession Load() => session;
        public void Save(DeviceSession value) => throw new UnauthorizedAccessException();
        public void Clear() => throw new UnauthorizedAccessException();
    }

    public static async Task Run(Action<bool, string> check)
    {
        var folder = Path.Combine(Path.GetTempPath(), "fonado-memory-vault-" + Guid.NewGuid().ToString("N"));
        var vault = new TestVault();
        var store = new ProtectedSessionStore(folder, vault);
        var device = Guid.NewGuid().ToString();
        var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var fixture = new DeviceSession { UserId = "test", DeviceId = device, Email = "test@example.invalid",
            Token = new string('a', 43), RefreshToken = new string('b', 64), ExpiresAt = now + 60, DeviceExpiresAt = now + 3600 };
        var handler = new FakeHandler();
        try
        {
            store.Save(fixture);
            var original = vault.Stored.Single().Key;
            vault.WrongValue = true;
            try { store.Save(fixture); throw new Exception("Unverified write committed"); }
            catch (CryptographicException) { }
            vault.WrongValue = false;
            check(vault.Stored.Single().Key == original && store.Load()?.Token == fixture.Token,
                "Failed readback must preserve the previous login and discard the staged credential");

            // Separate unpackaged builds can run at the same time. A delayed
            // refresh or unauthorized response must not erase a later sign-in.
            var staleStore = new ProtectedSessionStore(folder, vault);
            using var stale = new AccountClient(new FakeHandler(), staleStore, device);
            check(stale.Restore(), "Second instance could not load test session");
            store.Save(fixture);
            var replacement = vault.Stored.Single().Key;
            check(replacement != original, "No new session reference after login");
            try { staleStore.Save(fixture); throw new Exception("Stale rotation replaced a new login"); }
            catch (IOException) { }
            stale.SignOut();
            stale.SignOut();
            check(vault.Stored.Single().Key == replacement && store.Load()?.Token == fixture.Token,
                "Late logout from a different instance erased a newer session");
            Console.WriteLine("PASS: stale sign-out and refresh in another installation preserve the current login.");

            using var client = new AccountClient(handler, store, device);
            vault.Failures = 1;
            var reads = vault.Reads;
            check(await client.RestoreAtStartupAsync(default) && client.CanRenew &&
                vault.Reads == reads + 2 && handler.RequestPaths.IsEmpty, "Transient local failure should recover without HTTP");
            client.SignOut();
            check(vault.Stored.Count == 0 && store.Load() is null, "Sign-out left a stored session");

            store.Save(fixture);
            vault.Failures = 1;
            using var cancel = new CancellationTokenSource();
            var retry = client.RestoreAtStartupAsync(cancel.Token);
            cancel.Cancel();
            try { await retry; throw new Exception("Cancelled restore completed"); }
            catch (OperationCanceledException) { }
            check(!client.SignedIn && vault.Stored.Count == 1, "Cancellation incorrectly removed or loaded a grant");

            handler.Next = _ => Task.FromResult(FakeHandler.Response(JsonSerializer.Serialize(new { token = new string('c', 43) })));
            await client.PasswordAsync(fixture.Email, "synthetic", default, remember: true);
            check(store.Load()?.Token == fixture.Token, "Password login erased the previous state before account verification");
            client.RememberAccessSession(new AccountSummary { Id = fixture.UserId, Email = fixture.Email });
            check(vault.Stored.Count == 1 && store.Load() is { AccessOnly: true, RefreshToken: "" },
                "Missing access-only login or leftover credential after replacement");
            await client.PasswordAsync(fixture.Email, "synthetic", default);
            check(client.SignedIn && !client.Remembered && store.Load() is null && vault.Stored.Count == 0,
                "Opt-out retained an earlier session");
            client.SignOut();

            var json = JsonSerializer.Serialize(fixture, new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower });
            handler.Next = _ => Task.FromResult(FakeHandler.Response(json));
            vault.WrongValue = true;
            await client.VerifyDeviceAsync("synthetic", "000000", default);
            check(client.SignedIn && !client.Remembered && client.RememberFailed && vault.Stored.Count == 0,
                "A failed save should not consume the login or claim persistence");
            client.SignOut();
            check(!client.RememberFailed && !client.SignedIn, "Sign-out retained persistence error state");
            Console.WriteLine("PASS: verified replacement, temporary local failure, cancellation, password, opt-out and failed save.");

            vault.WrongValue = false;
            vault.InvalidValue = true;
            await client.VerifyDeviceAsync("synthetic", "000000", default);
            check(client.SignedIn && client.RememberFailed && !client.Remembered && vault.Stored.Count == 0,
                "Invalid credential readback discarded an approved login or retained unverified data");
            vault.InvalidValue = false;
            await client.VerifyDeviceAsync("synthetic", "000000", default);
            var oldId = vault.Stored.Single().Key;
            vault.DeleteDenied = true;
            var revoked = false;
            handler.Next = request =>
            {
                revoked = request.RequestUri!.AbsolutePath == "/v1/account/logout" &&
                    request.Headers.Authorization?.Parameter == fixture.Token && !client.SignedIn;
                return Task.FromResult(FakeHandler.Response("{}"));
            };
            await client.RevokeDeviceAsync(default);
            check(revoked && client.SessionClearFailed && !client.Remembered &&
                vault.Stored.ContainsKey(oldId) && new ProtectedSessionStore(folder, vault).Load() is null,
                "Vault deletion failure blocked server logout or allowed a signed-out session to restart");
            vault.DeleteDenied = false;
            vault.Delete(oldId);
            handler.Next = _ => Task.FromResult(FakeHandler.Response(json));
            await client.VerifyDeviceAsync("synthetic", "000000", default);
            check(client.Remembered && !client.SessionClearFailed, "A new durable login inherited the old cleanup error");
            client.SignOut();

            var saved = new DeviceSession { DeviceId = device, AccessOnly = true, Email = fixture.Email,
                UserId = fixture.UserId, Token = fixture.Token };
            using var locked = new AccountClient(handler, new LockedStore(saved), device);
            check(locked.Restore(), "Missing locked test login");
            handler.Next = _ => Task.FromResult(FakeHandler.Response("{}", System.Net.HttpStatusCode.Unauthorized));
            try { await locked.GetAccountAsync(default); throw new Exception("Expected expired login"); }
            catch (AccountException ex) when (ex.SessionExpired) { }
            check(!locked.SignedIn && !locked.Remembered && locked.SessionClearFailed,
                "A locked file masked HTTP 401 or left the login active");
            Console.WriteLine("PASS: invalid readback, vault cleanup failure, logout request, signed-out marker and locked file on HTTP 401.");
        }
        finally
        {
            store.Clear();
            File.Delete(Path.Combine(folder, "session.windows"));
            if (Directory.Exists(folder)) Directory.Delete(folder);
        }
    }
}
