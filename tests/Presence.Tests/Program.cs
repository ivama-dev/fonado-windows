using Fonado.Windows.Accounts;
using Fonado.Windows.Telephony;
using Fonado.Windows.Desktop;
using System.Net;
using System.Text.Json;

await CallPullChecks.RunAsync();
RevisionChecks.Run();
Fonado.Windows.MainWindow.CheckCallNames();
await Fonado.Windows.MainWindow.CheckCallDirectoryAsync();

static void Check(bool ok, string message) { if (!ok) throw new Exception(message); }
static void Invalid(Action work, string message)
{
    try { work(); } catch (AccountException) { return; }
    throw new Exception(message);
}
var time = new TestClock();
var devices = JsonSerializer.Deserialize<AvailabilitySnapshot>("""
    {"schema_version":1,"tenant_id":"company","user_id":"self","self_user_id":"self","revision":0,
     "observed_at":1791467696,"standalone_devices":[
        {"id":"desk","name":"Empfang","extension":"220","enabled":true,"registered":true,"registration_current":true},
        {"id":"room","name":"Büro","extension":"221","enabled":true,"registered":false,"technical_status":"unknown"},
        {"id":"off","name":"Lager","extension":"222","enabled":false,"registered":true,"registration_current":false},
        {"id":"old","name":"Archiv","enabled":true,"technical_status":"unknown"},
        {"id":"unknown","name":"Flur","extension":"223","enabled":true,"registered":false,"registration_current":false}],
     "personal_devices":[{"id":"pc","name":"PC","user_id":"self"}]}
    """, new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower })!.Validate("company", "self");
TeamDeviceRow[] Devices(string query, bool fresh = true) => TeamDeviceRow.Rows(devices, "company", "self", query, fresh);
Check(Devices("").Length == 5 && Devices("PC").Length == 0, "Personal devices mixed into standalone phones");
Check(Devices("  empf\tDW 220 ").Single() is { Name: "Empfang", Extension: "DW 220", Status.Text: "Erreichbar" },
    "Missing extension, registration or combined team search");
Check(Devices("buro").Single().Status.Text == "Nicht erreichbar", "Explicit false lost to legacy technical status");
Check(Devices("222").Single().Status.Text == "Deaktiviert", "Disabled phone reported online");
Check(Devices("Archiv").Single() is { Extension: "Keine DW", Status.Text: "Status unbekannt" }, "Unknown state or extension guessed");
Check(Devices("Flur").Single().Status.Text == "Status unbekannt", "Stale negative registration reported as offline");
Check(Devices("220", false).Single().Status.Text == "Status unbekannt" && Devices("221", false).Single().Status.Text == "Status unbekannt",
    "Failed refresh kept a previous online/offline status");
Check(TeamDeviceRow.Rows(devices, "other", "self", "", true).Length == 0 &&
      TeamDeviceRow.Rows(devices, "company", "other", "", true).Length == 0 &&
      TeamDeviceRow.Rows(null, "company", "self", "", true).Length == 0, "Device leaked outside the active team");
var desk = devices.StandaloneDevices[0];
desk.RegistrationCurrent = false;
Check(Devices("Empfang").Single().Status.Text == "Status unbekannt", "Stale registration shown as online");
desk.RegistrationCurrent = null;
desk.Registered = null;
desk.TechnicalStatus = "registered";
Check(Devices("Empfang").Single().Status.Text == "Erreichbar", "Older registration status missing");
desk.TechnicalStatus = "unregistered";
Check(Devices("Empfang").Single().Status.Text == "Nicht erreichbar", "Older offline status missing");
desk.Number = "+431234";
desk.TechnicalStatus = "push_reachable";
Check(Devices("Empfang").Single() is { Extension: "Keine DW", Status.Text: "Status unbekannt" },
    "Public number or personal push signal treated as a standalone extension/registration");
Check(TeamDeviceRow.Lifetime(devices.ObservedAt, time.GetUtcNow()) == TimeSpan.FromSeconds(20) &&
      TeamDeviceRow.Lifetime(devices.ObservedAt, time.GetUtcNow().AddSeconds(19)) == TimeSpan.FromSeconds(1) &&
      TeamDeviceRow.Lifetime(devices.ObservedAt, time.GetUtcNow().AddSeconds(20)) == TimeSpan.Zero,
    "Device status survives a slow or stalled refresh");
Console.WriteLine("PASS: standalone phones, internal extension, registration freshness, legacy fallback, team search and company isolation.");

PresenceSnapshot Snapshot(double offset = 0) => new() {
    SchemaVersion = 1, TenantId = "company", SelfUserId = "self", CollectorAvailable = true,
    ObservedAt = time.GetUtcNow().ToUnixTimeSeconds() + offset, ExpiresAt = time.GetUtcNow().ToUnixTimeSeconds() + offset + 15,
    Members = [new() { UserId = "self", State = "idle" },
        new() { UserId = "alex", State = "busy", CallCount = 1, PeerNumber = "102", PeerUserId = "mara", Direction = "outgoing" },
        new() { UserId = "mara", State = "busy", CallCount = 1, PeerNumber = "101", PeerUserId = "alex", Direction = "incoming" }] };
var good = Snapshot(); good.Validate("company", "self");
Invalid(() => good.Validate("foreign", "self"), "Foreign company accepted");
Invalid(() => good.Validate("company", "other"), "Foreign session identity accepted");
var bad = Snapshot(); bad.SchemaVersion = 2; Invalid(() => bad.Validate("company", "self"), "Unknown schema accepted");
bad = Snapshot(); bad.Members[2].UserId = "alex"; Invalid(() => bad.Validate("company", "self"), "Duplicate identity accepted");
bad = Snapshot(); bad.Members[1].PeerUserId = "foreign"; Invalid(() => bad.Validate("company", "self"), "Foreign peer accepted");
bad = Snapshot(); bad.Members[1].Direction = "sideways"; Invalid(() => bad.Validate("company", "self"), "Invalid direction accepted");
bad = Snapshot(); bad.ExpiresAt = double.NaN; Invalid(() => bad.Validate("company", "self"), "NaN deadline accepted");
bad = Snapshot(); bad.ExpiresAt = good.ObservedAt + 60; Invalid(() => bad.Validate("company", "self"), "Long-lived presence accepted");
bad = Snapshot(); bad.Members[0].CallCount = 1; Invalid(() => bad.Validate("company", "self"), "Calling user marked idle");

var state = new TeamPresenceState("company", "self", time);
Check(state.TryApply(good) && state.Current is not null, "Fresh snapshot missing");
time.Advance(14); Check(state.Current is not null, "Snapshot expired early");
// This read deliberately remains in flight; expiry must not wait for its completion.
var stalled = new TaskCompletionSource<PresenceSnapshot>();
time.Advance(1); Check(state.Expire() && state.Current is null && !stalled.Task.IsCompleted, "Expiry waits for HTTP");
Check(state.TryApply(Snapshot()), "New snapshot rejected");
Check(!state.TryApply(good), "Older observed_at rolls back presence");
state.Clear(); Check(state.Current is null && !state.TryApply(good), "Suspension allows stale presence resurrection");
Check(state.TryApply(Snapshot()), "Fresh presence after suspension rejected");
bad = Snapshot(); bad.CollectorAvailable = false; bad.ObservedAt = bad.ExpiresAt = null;
Check(state.TryApply(bad) && state.Current is null, "Unavailable collector displays status");
state.TryApply(Snapshot()); time.AdvanceMonotonic(15);
Check(state.Current is null, "Backwards/frozen wall clock extends lifetime");
var anotherCompany = new TeamPresenceState("foreign", "self", time);
Invalid(() => anotherCompany.TryApply(good), "Company switch accepts late old response");

var team = new TeamSnapshot { TenantId = "company", SelfUserId = "self", Members = [
    new() { Id = "alex", Name = "Alex Beispiel", Number = "101" }, new() { Id = "mara", Name = "Mara Beispiel", Number = "102" }] };
var internalFavorite = new Favorite("team:company:alex", "Alex", "101");
Check(TeamPresenceResolver.FavoriteMember(internalFavorite, team, "company", "self")?.Id == "alex", "Scoped favorite missing");
Check(TeamPresenceResolver.IsCurrentFavorite(internalFavorite, team, "company", "self") &&
    !TeamPresenceResolver.IsCurrentFavorite(internalFavorite, team, "other", "self") &&
    !TeamPresenceResolver.IsCurrentFavorite(internalFavorite with { Number = "103" }, team, "company", "self") &&
    !TeamPresenceResolver.IsCurrentFavorite(internalFavorite, null, "company", "self"), "A team favorite cannot dial another extension by accident");
var odooFavorite = TeamPresenceResolver.AddressBookFavorite(new AddressBookContact { Id = "123", Name = "Alex", Company = "Firma" },
    new AddressBookPhone { Value = "+43 (0) 664 123-45" });
Check(odooFavorite.Id == "ldap:123:+43 (0) 664 123-45" && odooFavorite.Number == "+4366412345" &&
    odooFavorite.OriginalNumber == "+43 (0) 664 123-45" && odooFavorite.Role == "Firma" &&
    TeamPresenceResolver.IsCurrentFavorite(odooFavorite, null, "company", "self") &&
    TeamPresenceResolver.FavoriteKey(odooFavorite.Number) == TeamPresenceResolver.FavoriteKey("0664 12345") &&
    TeamPresenceResolver.FavoriteKey(odooFavorite.Number) == TeamPresenceResolver.FavoriteKey("0043 664 12345"),
    "Apple Odoo ID, formatted numbers and equivalent favorite stars");
Console.WriteLine("PASS: Apple Odoo favorite identity, Austrian phone formats, company and extension checks.");
Check(TeamPresenceResolver.FavoriteMember(internalFavorite with { Id = "team:foreign:alex" }, team, "company", "self") is null, "Foreign favorite correlates by extension");
Check(TeamPresenceResolver.FavoriteMember(internalFavorite with { Id = "local" }, team, "company", "self")?.Id == "alex", "Legacy exact internal favorite missing");
Check(TeamPresenceResolver.FavoriteMember(internalFavorite with { Id = "local", Number = "+43101" }, team, "company", "self") is null, "Number suffix matched");
team.Members = [..team.Members, new() { Id = "duplicate", Name = "Other", Number = "101" }];
Check(TeamPresenceResolver.FavoriteMember(internalFavorite with { Id = "local" }, team, "company", "self") is null, "Ambiguous extension guessed");
team.Members = team.Members[..2];
PhonePresenceDisplay Display(PresenceSnapshot source, ContactRow[]? contacts = null, Favorite[]? favorites = null) =>
    TeamPresenceResolver.Display("alex", source, team, contacts ?? [], favorites ?? []);
Check(Display(Snapshot()).Detail == "Mit Mara Beispiel", "Internal peer identity not resolved");
bad = Snapshot(); bad.Members[1].PeerUserId = null;
Check(Display(bad, [new("alias", "Old contact", "102", "Work")]).Detail == "Mit Mara Beispiel",
    "Disclosed extension without a peer ID lost the current team name");
bad = Snapshot(); bad.Members[1].PeerNumber = null;
Check(Display(bad).Detail == "", "Suppressed number leaks identity from peer_user_id");
bad.Members[1].CallCount = 2; Check(Display(bad).Detail == "2 Gespräche", "Multiple calls show peer identity");
foreach (var phase in new[] { "ringing", "dialing", "unknown", "idle" })
{
    bad = Snapshot(); bad.Members[1].State = phase; bad.Members[1].CallCount = 0;
    Check(Display(bad).Detail == "", "Unanswered/unknown/idle call shows peer identity");
}
bad = Snapshot(); bad.Members[1].PeerUserId = null; bad.Members[1].PeerNumber = "+437200101010";
var permitted = new ContactRow("outlook", "Kunde", "0720 0101010", "Arbeit");
Check(Display(bad, [permitted]).Detail == "Mit Kunde", "AT national contact not resolved");
bad.Members[1].PeerNumber = "00437200101010";
Check(Display(bad, [permitted]).Detail == "Mit Kunde", "0043 contact not resolved");
Check(Display(bad).Detail == "Mit 00437200101010", "Revoked/absent contact permission retains name");
Check(Display(bad, [permitted, permitted with { Name = "Andere Person" }]).Detail == "Mit 00437200101010", "Ambiguous contact guessed");
Check(Display(bad, [], [new("team:foreign:user", "Private name", "00437200101010")]).Detail == "Mit 00437200101010", "Foreign favorite name leaked");
{
    int lookups = 0;
    string Lookup(string number) { lookups++; return "Firma"; }
    string ForPeer(PresenceSnapshot current, ContactRow[]? local = null, bool focused = true) =>
        TeamPresenceResolver.Display("alex", current, team, local ?? [], [], focused, Lookup).Detail;
    Check(ForPeer(bad, [permitted]) == "Mit Kunde" &&
        ForPeer(bad, [permitted, permitted with { Name = "Andere Person" }]) == "Mit 00437200101010" &&
        ForPeer(bad, focused: false) == "" && ForPeer(Snapshot()) == "Mit Mara Beispiel" && lookups == 0,
        "Company lookup replaced a local name, guessed a conflict or exposed hidden details");
    Check(ForPeer(bad, [permitted with { Name = "+43 720 0101010" }]) == "Mit Firma" && lookups == 1,
        "Numeric contact title prevented company lookup");
    var privatePeer = Snapshot(); privatePeer.Members[1].PeerUserId = null;
    privatePeer.Members[1].PeerNumber = null;
    Check(ForPeer(privatePeer) == "", "Suppressed number resolved");
    privatePeer.Members[1].PeerNumber = "123";
    Check(ForPeer(privatePeer) == "Mit 123", "Unknown extension looked up externally");
    privatePeer.Members[1].PeerNumber = "+436640001234";
    privatePeer.Members[1].CallCount = 2;
    Check(ForPeer(privatePeer) == "2 Gespräche", "Multiple peers resolved");
    privatePeer.Members[1].State = "ringing"; privatePeer.Members[1].CallCount = 1;
    Check(ForPeer(privatePeer) == "" && lookups == 1, "Lookup for unanswered or private peer");
}
Check(TeamPresenceResolver.NumberKey("0101") != TeamPresenceResolver.NumberKey("101"), "Short extension normalized incorrectly");
Check(TeamPresenceResolver.Display("missing", good, team, [], []).Text == "Telefonstatus unbekannt", "Missing member defaults to idle");

var directory = new TeamSnapshot { TenantId = "company", SelfUserId = "self", Members = [
    new() { Id = "self", Name = "David Self", Number = "101" },
    new() { Id = "other", Name = "David No Extension" },
    new() { Id = "alex", Name = "David Müller", Number = "105" },
    new() { Id = "mara", Name = "Amelie Davidson", Number = "1050" }] };
TeamMember[] Find(string query) => TransferDirectory.Search(directory, "company", "self", query);
Check(Find("  dAv ").Select(m => m.Number).SequenceEqual(["105", "1050"]), "Transfer search order, self or missing extensions");
Check(Find("mull 10").Single().Id == "alex" && Find("105").First().Id == "alex", "Transfer search by name and extension");
Check(Find(" ").Select(m => m.Number).SequenceEqual(["1050", "105"]) && Find("zzz").Length == 0,
    "Initial team list must exclude self and members without extensions");
Check(TransferDirectory.Search(directory, "foreign", "self", "").Length == 0 &&
    TransferDirectory.Search(null, "company", "self", "").Length == 0, "Empty search crossed company or missing team");
var larger = new TeamSnapshot { TenantId = "company", SelfUserId = "self",
    Members = Enumerable.Range(200, 30).Select(n => new TeamMember { Id = $"u{n}", Number = $"{n}", Name = $"Person {n}" }).ToArray() };
Check(TransferDirectory.Search(larger, "company", "self", "").Length == 30, "Initial list silently truncated");
Check(Find("mull\t10").Single().Id == "alex", "Pasted search did not split whitespace");
Check(TransferDirectory.Search(directory, "foreign", "self", "dav").Length == 0 &&
      TransferDirectory.Search(directory, "company", "other", "dav").Length == 0, "Foreign transfer directory");
var selected = Find("dav")[0];
string? Target(string text, TeamMember? choice = null) => TransferDirectory.Resolve(text, choice, directory, "company", "self");
Check(Target("dav") is null && Target("David 105") is null && Target("105", selected) == "105", "Transfer target guessed");
Check(Target("+43 720 123-456") == "+43720123456" && Target("103") == "103", "Manual transfer number lost");
Check(Target("1050", selected) is null && Target("101", directory.Members[0]) is null &&
    Target("1 01") is null, "Mismatched or own transfer target");
directory.Members[1].Number = "105";
Check(!Find("").Any(member => member.Number == "105") && Target("105") is null && Target("105", selected) is null,
    "Ambiguous extension offered or accepted");
directory.Members[1].Number = null;
Check(TransferDirectory.Resolve("105", null, directory, "foreign", "self") is null &&
      TransferDirectory.Resolve("1 05", selected, directory, "company", "self") == "105",
    "Manual transfer ignored the directory scope or rejected an equivalent format");
directory.Members[2] = new() { Id = "new", Name = "Changed", Number = "105" };
Check(Target("105", selected) is null, "Reassigned transfer extension accepted");
directory.Members[2] = selected;
PhonePresenceDisplay Line() => TransferDirectory.Status(selected, state, "company", "self");
state.TryApply(Snapshot());
Check(Line().Text == "Telefoniert" && Line().Detail == "", "Transfer status wrong or revealed peer");
Check(TransferDirectory.StatusLookup(state, "company", "self")(selected) == Line() &&
      TransferDirectory.StatusLookup(state, "company", "other")(selected) == PhonePresenceDisplay.Unknown,
      "Team list status or privacy invalid");
var idle = Snapshot(); idle.Members[1] = new() { UserId = "alex", State = "idle" };
state.TryApply(idle);
Check(Line().Text == "Frei" && TransferDirectory.Status(selected, state, "foreign", "self") == PhonePresenceDisplay.Unknown,
    "Transfer status scope or idle indication");
selected.Availability = new() { State = "do_not_disturb" };
Check(Line().Text == "Nicht stören", "DND marked free");
time.Advance(16);
Check(Line() == PhonePresenceDisplay.Unknown && TransferDirectory.StatusLookup(state, "company", "self")(selected) == Line(),
    "Expired transfer status retained");
Console.WriteLine("PASS: transfer search, explicit selection, extension updates, live status and privacy.");

var handler = new Handler(); using var client = new AccountClient(handler);
await client.PasswordAsync("synthetic@example.invalid", "test", default);
var session = client.SessionGeneration;
handler.Next = JsonSerializer.Serialize(Snapshot(), new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower });
var read = await client.GetPresenceAsync("company", "self", default);
Check(read.TenantId == "company" && client.SessionGeneration == session, "Presence changes login/session");
handler.Next = handler.Next.Replace("\"tenant_id\":\"company\"", "\"tenant_id\":\"foreign\"");
try { await client.GetPresenceAsync("company", "self", default); throw new Exception("Foreign API response accepted"); } catch (AccountException) { }
handler.Next = JsonSerializer.Serialize(Snapshot(), new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower });
handler.Wait = new(TaskCreationOptions.RunContinuationsAsynchronously);
var oldRequest = client.GetPresenceAsync("company", "self", default);
client.SignOut(); handler.Wait.SetResult();
try { await oldRequest; throw new Exception("Late logout response applied"); } catch (OperationCanceledException) { }
handler.Wait = null; await client.PasswordAsync("synthetic@example.invalid", "test", default);
handler.Status = HttpStatusCode.Forbidden;
try { await client.GetPresenceAsync("company", "self", default); throw new Exception("403 accepted"); } catch (AccountException ex) { Check(ex.StatusCode == 403, "403 missing"); }
handler.Status = HttpStatusCode.Unauthorized;
try { await client.GetPresenceAsync("company", "self", default); throw new Exception("401 accepted"); } catch (AccountException ex) { Check(ex.SessionExpired && !client.SignedIn, "Expired session retained"); }
// Exercise the actual in-memory incoming-call gate with a delayed, cancellation-
// ignoring provider. Its result must fit the current identity at completion time.
var incoming = new AddressBookLookupCall(1, 4, "account", "company", "incoming-one", "+431234567", true, true, true, 0);
var lookupGate = new AddressBookLookupGate();
Check(lookupGate.TryBegin(incoming, out var lookupTicket) && lookupGate.NameFor(incoming) is null,
    "Incoming call waits for remote lookup before showing its ordinary peer");
Check(!lookupGate.TryBegin(incoming, out _), "Repeated SIP events start duplicate caller lookups");
Check(lookupGate.TryApply(lookupTicket, incoming with { Incoming = false }, "company", "Anita Muster") &&
    lookupGate.NameFor(incoming with { Incoming = false }) == "Anita Muster", "Answering the same call rejects its late caller name");
Check(lookupGate.NameFor(incoming with { LocalNameCount = 1 }) is null &&
    lookupGate.NameFor(incoming with { LocalNameCount = 2 }) is null, "Remote name overrides existing or ambiguous local contacts");

foreach (var changed in new[] {
    incoming with { Epoch = 2 }, incoming with { Session = 5 }, incoming with { Owner = "other" },
    incoming with { Tenant = "other" }, incoming with { CallId = "incoming-two" },
    incoming with { Peer = "+431234568" }, incoming with { InCall = false },
    incoming with { Enabled = false }, incoming with { LocalNameCount = 1 }, incoming with { LocalNameCount = 2 } })
{
    var gate = new AddressBookLookupGate(); Check(gate.TryBegin(incoming, out var started), "Fixture lookup not started");
    var delayed = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
    async Task<bool> CompleteLate() => gate.TryApply(started, changed, "company", await delayed.Task);
    var lateResult = CompleteLate();
    Check(!lateResult.IsCompleted && gate.NameFor(incoming) is null, "Caller lookup blocks or shows an unfinished response");
    delayed.SetResult("Old company contact");
    Check(!await lateResult && gate.NameFor(changed) is null, "Late caller name crossed a call, company, session or permission boundary");
}
lookupGate.Reset(); Check(lookupGate.TryBegin(incoming, out lookupTicket), "Lookup does not reset for a new lifetime");
Check(!lookupGate.TryApply(lookupTicket, incoming, "foreign", "Other contact"), "Foreign response tenant accepted");
Check(!lookupGate.TryApply(lookupTicket, incoming, "company", null) && !lookupGate.TryBegin(incoming, out _),
    "Null contact causes a retry loop or replaces the current display");
Check(!lookupGate.TryApply(lookupTicket, incoming, "company", "Bad\nname"), "Control characters in a caller name accepted");
var staleTicket = lookupTicket;
lookupGate.Reset(); Check(lookupGate.TryBegin(incoming, out var replacementTicket), "Replacement lookup missing");
Check(!lookupGate.TryApply(staleTicket, incoming, "company", "Old result") &&
    lookupGate.TryApply(replacementTicket, incoming, "company", "Current result"), "Cancelled same-identity lookup resurrected a stale name");
lookupGate.Update(incoming with { Enabled = false });
Check(lookupGate.NameFor(incoming) is null && lookupGate.ResolvedName is null, "Disabling address book retains a caller name");
var noCallId = incoming with { CallId = "" }; Check(!lookupGate.TryBegin(noCallId, out _), "Lookup starts without a stable CallId");
Check(!lookupGate.TryBegin(incoming with { Incoming = false }, out _), "Outgoing call starts incoming-only lookup");
Console.WriteLine("PASS: authenticated presence API, schema/scope/session isolation, independent 15-second expiry, stale replies and caller lookup isolation across account, company, CallId, number, permissions and late answer.");

sealed class TestClock : TimeProvider
{
    private DateTimeOffset now = DateTimeOffset.FromUnixTimeSeconds(1791467696);
    private long ticks;
    public override DateTimeOffset GetUtcNow() => now;
    public override long GetTimestamp() => ticks;
    public override long TimestampFrequency => 1000;
    public void Advance(int seconds) { now = now.AddSeconds(seconds); AdvanceMonotonic(seconds); }
    public void AdvanceMonotonic(int seconds) => ticks += seconds * 1000;
}
sealed class Handler(string endpoint = "/v1/cloud/team/presence") : HttpMessageHandler
{
    public int Reads { get; private set; }
    public string Next = "";
    public HttpStatusCode Status = HttpStatusCode.OK;
    public TaskCompletionSource? Wait;
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        var bytes = await request.Content!.ReadAsByteArrayAsync(ct);
        Check(request.Content.Headers.ContentLength == bytes.Length, "Missing Content-Length");
        if (request.RequestUri!.AbsolutePath == "/v1/account/password") return new(HttpStatusCode.OK) { Content = new StringContent("{\"token\":\"synthetic-session\"}") };
        Check(request.RequestUri.AbsolutePath == endpoint && request.Method == HttpMethod.Post, "Wrong team endpoint/method");
        Reads++;
        Check(request.Headers.Authorization?.ToString() == "Bearer synthetic-session", "Missing bearer");
        using var data = JsonDocument.Parse(bytes);
        Check(data.RootElement.EnumerateObject().Count() == 1 && data.RootElement.GetProperty("tenant_id").GetString() == "company", "Request uploads more than tenant ID");
        if (Wait is not null) await Wait.Task.WaitAsync(ct);
        return new(Status) { Content = new StringContent(Next) };
    }
    private static void Check(bool ok, string message) { if (!ok) throw new Exception(message); }
}
