using System.Net;
using System.Text.Json;
using Fonado.Windows.Accounts;

internal static class RotationRecoveryTests
{
    private enum Scenario
    {
        Recovered, StillFresh, NoPendingId, BothExpired, DeviceExpired,
        SaveRecoveredFailed, SaveRequestFailed, LostResponse, Revoked, SignedOut
    }

    private sealed class Store(Scenario scenario, DeviceSession initial) : IDeviceSessionStore
    {
        private readonly MemoryStore memory = new() { Saved = initial };
        public DeviceSession? Load() => memory.Load();
        public void Clear() => memory.Clear();
        public void Save(DeviceSession session)
        {
            if (session.RefreshToken == RecoveredRefresh &&
                ((scenario == Scenario.SaveRecoveredFailed && session.PendingRequestId is null) ||
                 (scenario == Scenario.SaveRequestFailed && session.PendingRequestId is not null)))
                throw new IOException("Synthetic storage failure");
            memory.Save(session);
        }
    }

    private static readonly string RecoveredRefresh = new('d', 43);

    public static async Task Run(Action<bool, string> check)
    {
        var json = new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower };
        var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        const string device = "48d40974-7989-4d3e-80f3-4480874099a7";
        const string pendingId = "5567bd94-088f-4514-8998-11ecb299077a";
        DeviceSession Session(char access, char refresh, bool expired) => new()
        {
            Token = new string(access, 43), RefreshToken = new string(refresh, 43), DeviceId = device,
            Email = "test@example.invalid", UserId = "test", ExpiresAt = now + (expired ? -3600 : 3600),
            DeviceExpiresAt = now + 86400
        };
        foreach (var scenario in Enum.GetValues<Scenario>())
        {
            var old = Session('a', 'b', true);
            if (scenario != Scenario.NoPendingId) old.PendingRequestId = pendingId;
            var replay = Session('c', 'd', scenario != Scenario.StillFresh);
            if (scenario == Scenario.DeviceExpired) replay.DeviceExpiresAt = now - 60;
            var latest = Session('e', 'f', scenario == Scenario.BothExpired);
            var store = new Store(scenario, old);
            var handler = new FakeHandler();
            using var client = new AccountClient(handler, store, device);
            check(client.Restore(), $"Restore failed for {scenario}");
            var ids = new List<string>();
            var accepted = 0;
            handler.Next = async request =>
            {
                if (request.RequestUri!.AbsolutePath == "/v1/account/me")
                {
                    var bearer = request.Headers.Authorization?.Parameter;
                    if (bearer == old.Token) return FakeHandler.Response("{}", HttpStatusCode.Unauthorized);
                    var expected = scenario == Scenario.StillFresh ? replay : latest;
                    check(bearer == expected.Token && expected.ExpiresAt > now && store.Load()?.Token == bearer,
                        $"Used a stale or unsaved access token for {scenario}");
                    accepted++;
                    return FakeHandler.Response("{\"id\":\"test\",\"email\":\"test@example.invalid\"}");
                }
                check(request.RequestUri.AbsolutePath == "/v1/account/device/refresh" && ids.Count < 2,
                    $"Unexpected refresh for {scenario}");
                using var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync());
                var id = body.RootElement.GetProperty("request_id").GetString()!;
                var credential = body.RootElement.GetProperty("refresh_token").GetString();
                var saved = store.Load();
                check(Guid.TryParseExact(id, "D", out _) && saved is not null && saved.PendingRequestId == id &&
                    saved.RefreshToken == credential, $"Rotation not persisted before HTTP for {scenario}");
                ids.Add(id);
                if (ids.Count == 1)
                {
                    check(credential == old.RefreshToken && (old.PendingRequestId is null || id == pendingId),
                        $"Incorrect recovery request for {scenario}");
                    return FakeHandler.Response(JsonSerializer.Serialize(replay, json));
                }
                check(id != pendingId && credential == RecoveredRefresh, $"Second rotation reused old grant for {scenario}");
                if (scenario == Scenario.LostResponse) throw new HttpRequestException("Synthetic network loss");
                if (scenario == Scenario.Revoked) return FakeHandler.Response("{}", HttpStatusCode.Unauthorized);
                if (scenario == Scenario.SignedOut) client.SignOut();
                return FakeHandler.Response(JsonSerializer.Serialize(latest, json));
            };

            try
            {
                await client.GetAccountAsync(default);
                check(scenario is Scenario.Recovered or Scenario.StillFresh, $"Unexpected success for {scenario}");
            }
            catch (IOException) when (scenario is Scenario.SaveRecoveredFailed or Scenario.SaveRequestFailed) { }
            catch (HttpRequestException) when (scenario == Scenario.LostResponse) { }
            catch (OperationCanceledException) when (scenario == Scenario.SignedOut) { }
            catch (AccountException ex) when (ex.SessionExpired && scenario == Scenario.Revoked) { }
            catch (AccountException ex) when (!ex.SessionExpired &&
                scenario is Scenario.NoPendingId or Scenario.BothExpired or Scenario.DeviceExpired) { }

            var two = scenario is Scenario.Recovered or Scenario.BothExpired or Scenario.LostResponse or
                Scenario.Revoked or Scenario.SignedOut;
            check(ids.Count == (two ? 2 : 1), $"Wrong number of rotations for {scenario}");
            check(accepted == (scenario is Scenario.Recovered or Scenario.StillFresh ? 1 : 0),
                $"Unexpected authenticated retry for {scenario}");
            var persisted = store.Load();
            if (scenario is Scenario.SignedOut or Scenario.Revoked)
                check(!client.SignedIn && persisted is null, $"Revived invalidated session for {scenario}");
            else
            {
                check(client.SignedIn && persisted is not null, $"Lost a recoverable session for {scenario}");
                var expected = scenario switch
                {
                    Scenario.DeviceExpired or Scenario.SaveRecoveredFailed => old,
                    Scenario.Recovered or Scenario.BothExpired => latest,
                    _ => replay
                };
                var expectedId = scenario switch
                {
                    Scenario.DeviceExpired or Scenario.SaveRecoveredFailed => pendingId,
                    Scenario.LostResponse => ids[1],
                    _ => null
                };
                check(persisted!.RefreshToken == expected.RefreshToken && persisted.PendingRequestId == expectedId,
                    $"Incorrect persisted rotation state for {scenario}");
            }
        }
        Console.WriteLine("PASS: delayed rotation recovery, bounded requests, durable writes, network loss, revocation and logout.");
    }
}
