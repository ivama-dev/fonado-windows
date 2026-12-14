using Fonado.Windows.Accounts;
using Fonado.Windows.Telephony;
using System.Net;
using System.Text.Json;

internal static class CallPullChecks
{
    private const string Device = "da16f457-3d91-4031-b272-2bd67c489e45";
    private const string Call = "dcf85aac0c9946169534a9eb2d314783";
    private static readonly string SessionToken = new('s', 43);
    private static void Check(bool ok, string message) { if (!ok) throw new Exception(message); }

    internal static async Task RunAsync()
    {
        var clock = new TestClock();
        var state = new TeamPresenceState("company", "self", clock);
        var handler = new PullHandler();
        using var client = new AccountClient(handler, new NoPersistence(), Device);
        await client.PasswordAsync("sample@example.invalid", "test", default);
        async Task<CallPullOffer?> Read(string platform, string id = Call, int count = 1, string? number = null)
        {
            var now = clock.GetUtcNow().ToUnixTimeSeconds();
            handler.Content = JsonSerializer.Serialize(new
            {
                schema_version = 1, tenant_id = "company", self_user_id = "self", collector_available = true,
                observed_at = now, expires_at = now + 15,
                members = new[] { new { user_id = "self", state = count == 0 ? "idle" : "busy", call_count = count } },
                call_pull = new { call_id = id, platform, peer_number = number }
            });
            Check(state.TryApply(await client.GetPresenceAsync("company", "self", default)), "Invalid presence fixture");
            return state.Current?.CallPull;
        }

        Check((await Read("ios"))?.Caption == "Gespräch am iPhone" &&
            (await Read("android"))?.Caption == "Gespräch am Android-Gerät" &&
            (await Read("mobile"))?.Caption == "Gespräch am Smartphone", "Supported mobile platform missing");
        foreach (var id in new[] { "", Call.ToUpperInvariant(), Call + "0", Call + "\n", new string('g', 32) })
            Check(await Read("ios", id) is null, "Invalid call ID offered");
        Check(await Read("windows") is null && await Read("ios", count: 0) is null &&
            await Read("ios", count: 2) is null && await Read("ios", number: "*89") is null, "Unsafe pull offered");
        foreach (var malformed in new[] { "false", "[]", "{\"platform\":42}", "{\"call_id\":[]}" })
        {
            await Read("ios");
            handler.Content = handler.Content[..handler.Content.IndexOf("\"call_pull\":", StringComparison.Ordinal)] +
                "\"call_pull\":" + malformed + "}";
            var validTeam = await client.GetPresenceAsync("company", "self", default);
            Check(validTeam.CallPull is null && validTeam.Members.Single().State == "busy", "Malformed offer lost team presence");
        }
        var offer = (await Read("ios", number: "510"))!;
        clock.Advance(15);
        Check(state.Current is null && handler.Pulls == 0, "Expired offer retained or presence initiated a pull");

        var token = new string('a', 32);
        async Task<CallPullGrant> Request(string? key, string? peer, int duration = 15)
        {
            handler.Content = JsonSerializer.Serialize(new { pull_token = key, peer_number = peer, expires_in = duration });
            return await client.RequestCallPullAsync("company", offer, default);
        }
        var grant = await Request(token, null);
        Check(grant.PeerNumber is null && !JsonSerializer.Serialize(grant).Contains(token) && !grant.ToString()!.Contains(token) &&
            grant.TakeToken() == token && !grant.IsValid, "Hidden peer exposed, token disclosed or reusable");
        try { grant.TakeToken(); throw new Exception("Grant reused"); } catch (InvalidOperationException) { }
        var late = await Request(token, "100");
        late.LimitToRequest(Environment.TickCount64 - 15000);
        try { late.TakeToken(); throw new Exception("Expired grant consumed"); } catch (InvalidOperationException) { }
        var unused = await Request(token, "100");
        unused.Discard();
        try { unused.TakeToken(); throw new Exception("Discarded grant consumed"); } catch (InvalidOperationException) { }
        Check((await Request(token, "+43720010000")).PeerNumber == "+43720010000", "Public peer lost");
        foreach (var invalid in new (string? Key, string? Peer, int Duration)[]
        {
            (null, null, 15), (token.ToUpperInvariant(), null, 15), (token + "\r\n", null, 15),
            (token, null, 0), (token, null, 500), (token, "sip:101@other.invalid", 15), (token, "*89", 15)
        })
        {
            try { await Request(invalid.Key, invalid.Peer, invalid.Duration); throw new Exception("Invalid grant accepted"); }
            catch (AccountException) { }
        }
        var before = handler.Pulls;
        handler.Status = HttpStatusCode.Conflict;
        try { await Request(token, "510"); throw new Exception("Unavailable call accepted"); }
        catch (AccountException ex) { Check(ex.StatusCode == 409 && !ex.Message.Contains(token), "Conflict mishandled"); }
        Check(client.SignedIn && handler.Pulls == before + 1, "Conflict signed out or retried");
        var unauthorized = new PullHandler { Status = HttpStatusCode.Unauthorized };
        var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        using var renewable = new AccountClient(unauthorized, new NoPersistence(new DeviceSession
        {
            Token = SessionToken, RefreshToken = new string('r', 43), DeviceId = Device,
            UserId = "self", Email = "sample@example.invalid", ExpiresAt = now + 60, DeviceExpiresAt = now + 600
        }), Device);
        Check(renewable.Restore() && renewable.CanRenew, "Session fixture not renewable");
        try { await renewable.RequestCallPullAsync("company", offer, new CancellationToken(true)); throw new Exception("Cancelled grant sent"); }
        catch (OperationCanceledException) { }
        Check(unauthorized.Pulls == 0, "Cancellation reached network");
        try { await renewable.RequestCallPullAsync("company", offer, default); throw new Exception("Unauthorized grant accepted"); }
        catch (AccountException ex) when (ex.SessionExpired) { }
        Check(unauthorized.Pulls == 1 && renewable.SignedIn, "Grant renewed, retried or signed out before polling");
        handler.Status = HttpStatusCode.OK;
        handler.Wait = new(TaskCreationOptions.RunContinuationsAsynchronously);
        var old = Request(token, "510");
        client.SignOut();
        handler.Wait.SetResult();
        try { await old; throw new Exception("Grant survived sign-out"); } catch (OperationCanceledException) { }
        using var other = new AccountClient(handler, new NoPersistence(), Guid.Empty.ToString());
        await other.PasswordAsync("sample@example.invalid", "test", default);
        try { await other.RequestCallPullAsync("company", offer, default); throw new Exception("Empty device ID accepted"); }
        catch (AccountException) { }
        Console.WriteLine("PASS: optional mobile call offer, expiry, scoped desktop grant, privacy and no automatic retry.");
    }

    private sealed class NoPersistence(DeviceSession? seed = null) : IDeviceSessionStore
    {
        public DeviceSession? Load() => seed;
        public void Save(DeviceSession session) => throw new Exception("Unexpected persisted session");
        public void Clear() { }
    }

    private sealed class PullHandler : HttpMessageHandler
    {
        public string Content = "";
        public int Pulls;
        public HttpStatusCode Status = HttpStatusCode.OK;
        public TaskCompletionSource? Wait;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            if (request.RequestUri!.AbsolutePath == "/v1/account/password")
                return new(HttpStatusCode.OK) { Content = new StringContent(JsonSerializer.Serialize(new { token = SessionToken })) };
            Check(request.Method == HttpMethod.Post && request.Headers.Authorization is { Scheme: "Bearer" } auth && auth.Parameter == SessionToken,
                "Missing authentication");
            using var json = JsonDocument.Parse(await request.Content!.ReadAsByteArrayAsync(ct));
            var data = json.RootElement;
            Check(data.GetProperty("tenant_id").GetString() == "company", "Wrong tenant");
            if (request.RequestUri.AbsolutePath == "/v1/cloud/call-pull")
            {
                Pulls++;
                Check(data.EnumerateObject().Count() == 3 && data.GetProperty("device_id").GetString() == Device &&
                    data.GetProperty("call_id").GetString() == Call, "Wrong device or call ID");
            }
            else Check(request.RequestUri.AbsolutePath == "/v1/cloud/team/presence" &&
                data.EnumerateObject().Count() == 1, "Presence request changed");
            if (Wait is not null) await Wait.Task;
            return new(Status) { Content = new StringContent(Content) };
        }
    }
}
