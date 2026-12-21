using Fonado.Windows.Accounts;
using Fonado.Windows.Telephony;
using System.Diagnostics;

static void Check(bool ok, string message) { if (!ok) throw new Exception(message); }
static async Task Until(Func<bool> ready)
{
    var limit = Stopwatch.StartNew();
    while (!ready()) { if (limit.Elapsed > TimeSpan.FromSeconds(5)) throw new Exception("Timed out waiting for fixture"); await Task.Delay(2); }
}
static AddressBookLookupResult Match(string tenant, string? name) => new()
{
    TenantId = tenant, Contact = name is null ? null : new() { Id = "one", Name = name, Company = "", Email = "", Phones = [] }
};
static TaskCompletionSource<AddressBookLookupResult> Delayed() => new(TaskCreationOptions.RunContinuationsAsynchronously);
static AddressBookNameResolver Resolver(FakeApi api, int cache = 512, int pending = 128,
    int spacing = 0, int backoff = 0, int timeout = 1000) => new(api, TimeSpan.FromMilliseconds(spacing),
        TimeSpan.FromMilliseconds(backoff), TimeSpan.FromMilliseconds(timeout), cache, pending);
var scope = new AddressBookNameScope("account", "company", 4, 1);

foreach (var (input, expected) in new[] {
    ("00 43 1 234567", "+431234567"), ("+43 1-234567", "+431234567"),
    ("+43 (0)1 234567", "+431234567"), ("0043 (0)1 234567", "+431234567"),
    ("01 / 234567", "national:01234567") })
{
    Check(AddressBookLookupNumber.TryNormalize(input, out var key, out _ ) && key == expected, "Number normalization failed: " + input);
}
Check(AddressBookLookupNumber.TryNormalize("0043 (0)1 234567", out _, out var trunkRequest) && trunkRequest == "+43 (0)1 234567",
    "Optional trunk notation was lost before the country-aware server");
foreach (var invalid in new[] { "100", "anonymous", "Anonym", "1234+567", "+00431234567", "+43123\n4567", "sip:01234567", "１２３４５６７" })
    Check(!AddressBookLookupNumber.TryNormalize(invalid, out _, out _), "Invalid or internal number accepted: " + invalid);
Check(AddressBookLookupNumber.DisplayName("+431234567", "Existing contact", "Other contact") == "Existing contact", "Existing name overwritten");
Check(AddressBookLookupNumber.DisplayName("+431234567", "+431234567", "Anna") == "Anna", "Numeric history title not enriched");
Check(AddressBookLookupNumber.DisplayName("anonymous", null, null) == "Unbekannte Rufnummer", "Anonymous fallback lost");

// Duplicate history rows and an incoming call share the same international lookup.
{
    var api = new FakeApi(); var response = Delayed(); api.Load = (_, _, _) => response.Task;
    using var resolver = Resolver(api); resolver.SetScope(scope);
    var first = resolver.ResolveAsync(scope, "+43 1 234567");
    var second = resolver.ResolveAsync(scope, "00431234567", priority: true);
    await Until(() => api.Count == 1);
    Check(!first.IsCompleted && !second.IsCompleted && resolver.PendingCount == 1, "Coalescing or asynchronous display failed");
    response.SetResult(Match("company", "Anna Beispiel"));
    Check(await first == "Anna Beispiel" && await second == "Anna Beispiel" && api.Count == 1, "Duplicate lookup issued");
    Check(resolver.GetName(scope, "+43 (0)1 234567") == "Anna Beispiel", "Optional trunk key differs");
    Check(await resolver.ResolveAsync(scope, "00431234567") == "Anna Beispiel" && api.Count == 1, "Cached match queried again");
}

// A server-confirmed null (including ambiguous contacts) is cached, never guessed.
{
    var api = new FakeApi(); api.Load = (tenant, _, _) => Task.FromResult(Match(tenant, null));
    using var resolver = Resolver(api); resolver.SetScope(scope);
    Check(await resolver.ResolveAsync(scope, "01234567") is null && await resolver.ResolveAsync(scope, "01 234567") is null,
        "No-match should retain numeric display");
    Check(api.Count == 1 && resolver.CachedCount == 1, "No-match not cached");
}

// Every owner/company/login/selection change cancels pending rows and discards late results.
foreach (var changed in new[] { scope with { Owner = "other" }, scope with { Tenant = "other" }, scope with { Session = 5 }, scope with { Epoch = 2 } })
{
    var api = new FakeApi(); var old = Delayed(); var current = Delayed();
    api.Load = (_, _, _) => api.Count == 1 ? old.Task : current.Task;
    using var resolver = Resolver(api); resolver.SetScope(scope);
    var first = resolver.ResolveAsync(scope, "+431234567"); await Until(() => api.Count == 1);
    resolver.SetScope(changed); Check(await first is null && resolver.GetName(scope, "+431234567") is null, "Old scope not cleared");
    var next = resolver.ResolveAsync(changed, "+431234567"); await Until(() => api.Count == 2);
    old.SetResult(Match(scope.Tenant, "Old contact")); current.SetResult(Match(changed.Tenant, "Current contact"));
    Check(await next == "Current contact" && resolver.GetName(changed, "+431234567") == "Current contact", "Late scope response leaked");
    resolver.SetScope(null); Check(resolver.CachedCount == 0 && resolver.PendingCount == 0 && resolver.GetName(changed, "+431234567") is null,
        "Sign-out retained names");
}

// Canceling an off-screen row leaves another row/call's shared lookup alive.
{
    var api = new FakeApi(); var result = Delayed(); api.Load = (_, _, _) => result.Task;
    using var resolver = Resolver(api); resolver.SetScope(scope); using var row = new CancellationTokenSource();
    var first = resolver.ResolveAsync(scope, "+431234567", row.Token); var second = resolver.ResolveAsync(scope, "+431234567");
    await Until(() => api.Count == 1); row.Cancel();
    try { await first; throw new Exception("Canceled row completed normally"); } catch (OperationCanceledException) { }
    result.SetResult(Match("company", "Still current")); Check(await second == "Still current", "Row cancellation canceled shared incoming work");
}

// Losing focus removes undispatched presence requests but preserves other consumers.
{
    var api = new FakeApi(); var active = Delayed();
    api.Load = (tenant, number, _) => api.Count == 1 ? active.Task : Task.FromResult(Match(tenant, "Shared"));
    using var resolver = Resolver(api); resolver.SetScope(scope);
    var ongoing = resolver.ResolveAsync(scope, "+431234560"); await Until(() => api.Count == 1);
    resolver.UpdatePresenceLookups(scope, ["+431234561", "+431234562"]);
    Check(resolver.PendingCount == 2, "Unbounded presence backlog");
    resolver.UpdatePresenceLookups(null, []);
    Check(resolver.PendingCount == 1, "Hidden peer retained in queue");
    resolver.UpdatePresenceLookups(scope, ["+431234562"]);
    var incoming = resolver.ResolveAsync(scope, "+431234562", priority: true);
    resolver.UpdatePresenceLookups(null, []);
    active.SetResult(Match("company", "First"));
    Check(await ongoing == "First" && await incoming == "Shared" &&
        api.Numbers.SequenceEqual(new[] { "+431234560", "+431234562" }), "Canceled peer queried or shared lookup lost");
    Console.WriteLine("PASS: hidden presence work removed, incoming lookup preserved.");
}

// One broken entry cannot consume all subsequent polls for other visible calls.
{
    var api = new FakeApi();
    api.Load = (tenant, number, _) => number == "+431234561" ? Task.FromException<AddressBookLookupResult>(new HttpRequestException())
        : Task.FromResult(Match(tenant, "Second"));
    using var resolver = Resolver(api, backoff: 60000); resolver.SetScope(scope);
    string[] peers = ["+431234561", "+431234562"];
    resolver.UpdatePresenceLookups(scope, peers);
    await Until(() => resolver.PendingCount == 0);
    resolver.UpdatePresenceLookups(scope, peers);
    await Until(() => resolver.PendingCount == 0);
    Check(resolver.GetName(scope, peers[1]) == "Second" && api.Numbers.SequenceEqual(peers),
        "Failing company lookup prevented resolution of a second call");
}

// Pending/cache sizes are bounded, and incoming work jumps ahead of queued history.
{
    var api = new FakeApi(); var firstReply = Delayed();
    api.Load = (tenant, number, _) => api.Count == 1 ? firstReply.Task : Task.FromResult(Match(tenant, number));
    using var resolver = Resolver(api, pending: 4); resolver.SetScope(scope);
    var first = resolver.ResolveAsync(scope, "+431234560"); await Until(() => api.Count == 1);
    var second = resolver.ResolveAsync(scope, "+431234561"); var third = resolver.ResolveAsync(scope, "+431234562");
    var ring = resolver.ResolveAsync(scope, "+431234562", priority: true);
    var fourth = resolver.ResolveAsync(scope, "+431234563");
    Check(await resolver.ResolveAsync(scope, "+431234564") is null && resolver.PendingCount == 4, "Pending limit exceeded");
    firstReply.SetResult(Match("company", "First")); await Task.WhenAll(first, second, third, ring, fourth);
    Check(api.Numbers.SequenceEqual(new[] { "+431234560", "+431234562", "+431234561", "+431234563" }), "Incoming priority or coalescing failed");
}
{
    var api = new FakeApi(); using var resolver = Resolver(api, cache: 2); resolver.SetScope(scope);
    foreach (var number in new[] { "+431234560", "+431234561", "+431234562" }) await resolver.ResolveAsync(scope, number);
    Check(resolver.CachedCount == 2, "Cache bound exceeded");
    await resolver.ResolveAsync(scope, "+431234560"); Check(api.Count == 4, "Old cache entry was not evicted");
}

// A ringing call still gets a bounded queue slot after a visible history page fills it.
{
    var api = new FakeApi(); var active = Delayed(); api.Load = (tenant, number, _) => api.Count == 1 ? active.Task : Task.FromResult(Match(tenant, number));
    using var resolver = Resolver(api, pending: 2); resolver.SetScope(scope);
    var running = resolver.ResolveAsync(scope, "+431234560"); await Until(() => api.Count == 1);
    var history = resolver.ResolveAsync(scope, "+431234561");
    var ring = resolver.ResolveAsync(scope, "+431234562", priority: true);
    Check(await history is null && resolver.PendingCount == 2, "Full history queue prevented a ringing lookup or exceeded its limit");
    active.SetResult(Match("company", "Active")); await Task.WhenAll(running, ring);
    Check(api.Numbers.SequenceEqual(new[] { "+431234560", "+431234562" }), "Priority request did not replace queued history");
}
// Requests arriving while an idle worker exits must always start a replacement worker.
{
    var api = new FakeApi(); using var resolver = Resolver(api); resolver.SetScope(scope);
    var batches = Enumerable.Range(0, 100).Select(async index =>
    {
        await Task.Delay(index % 5);
        var number = "+431" + (2345000 + index).ToString();
        await resolver.ResolveAsync(scope, number).WaitAsync(TimeSpan.FromSeconds(5));
    });
    await Task.WhenAll(batches);
    Check(api.Count == 100 && resolver.PendingCount == 0, "Idle worker exit stranded a queued lookup");
    for (var index = 100; index < 300; index++)
        await resolver.ResolveAsync(scope, "+431" + (2345000 + index).ToString()).WaitAsync(TimeSpan.FromSeconds(5));
    Check(api.Count == 300 && resolver.PendingCount == 0, "Repeated empty-to-active transitions stranded a lookup");
}
// One transport at a time, monotonic spacing, and bounded 429 backoff/retry.
{
    var api = new FakeApi(); using var resolver = Resolver(api, spacing: 30); resolver.SetScope(scope);
    await Task.WhenAll(resolver.ResolveAsync(scope, "+431234560"), resolver.ResolveAsync(scope, "+431234561"), resolver.ResolveAsync(scope, "+431234562"));
    Check(api.MaxActive == 1 && api.Times.Zip(api.Times.Skip(1), (a,b) => Stopwatch.GetElapsedTime(a,b).TotalMilliseconds).All(ms => ms >= 20),
        "Lookups were concurrent or request spacing was bypassed");
}
{
    var api = new FakeApi(); api.Load = (tenant, _, _) => api.Count == 1
        ? Task.FromException<AddressBookLookupResult>(new AccountException("Slow down", statusCode: 429)) : Task.FromResult(Match(tenant, null));
    using var resolver = Resolver(api, backoff: 25); resolver.SetScope(scope);
    Check(await resolver.ResolveAsync(scope, "+431234560") is null && api.Count == 2 &&
        Stopwatch.GetElapsedTime(api.Times[0], api.Times[1]).TotalMilliseconds >= 20, "429 did not delay and retry");
}

// Timeout and invalid/foreign responses do not turn into stale names or negative cache.
{
    var api = new FakeApi(); var tooLate = Delayed(); api.Load = (_, _, _) => tooLate.Task;
    using var resolver = Resolver(api, timeout: 25); resolver.SetScope(scope);
    Check(await resolver.ResolveAsync(scope, "+431234567") is null && resolver.CachedCount == 0, "Timeout cached an unfinished result");
    tooLate.SetResult(Match("company", "Late name")); await Task.Delay(10);
    Check(resolver.GetName(scope, "+431234567") is null, "Cancellation-ignoring timeout resurrected a name");
    api.Load = (_, _, _) => Task.FromResult(Match("foreign", "Other company"));
    Check(await resolver.ResolveAsync(scope, "+431234567") is null && resolver.CachedCount == 0, "Foreign company accepted");
    api.Load = (tenant, _, _) => Task.FromResult(Match(tenant, "Bad\nname"));
    Check(await resolver.ResolveAsync(scope, "+431234567") is null, "Control characters accepted in a caller name");
}
{
    var api = new FakeApi(); api.Load = (_, _, _) => Task.FromException<AddressBookLookupResult>(new AccountException("Expired", sessionExpired: true));
    using var resolver = Resolver(api); resolver.SetScope(scope); var expired = 0; resolver.SessionExpired += () => expired++;
    await resolver.ResolveAsync(scope, "+431234567"); await Until(() => expired == 1);
    Check(resolver.CachedCount == 0, "Expired session cached directory data");
}

// Display enrichment does not replace stable history identities, raw numbers or metadata.
foreach (var (incoming, outcome) in new[] { (true,"completed"), (false,"completed"), (true,"missed") })
{
    var entry = new CallHistoryEntry(Guid.NewGuid().ToString(), "0043 (0)1 234567", incoming, DateTimeOffset.UtcNow, 42, outcome);
    var before = entry;
    var display = AddressBookLookupNumber.DisplayName(entry.Number, null, "Anna Beispiel");
    Check(display == "Anna Beispiel" && entry == before && entry.Id == before.Id && entry.Number == "0043 (0)1 234567" &&
        entry.Incoming == incoming && entry.Outcome == outcome, "Display enrichment changed call identity or callback metadata");
}
Check(!AddressBookLookupNumber.HasExistingName("+431234567", "+431234567"), "Numeric history name prevents lookup");
Check(!AddressBookLookupNumber.HasExistingName("+431234567", "0043 (0)1 234567"), "Equivalent formatted number prevents lookup");
Check(AddressBookLookupNumber.HasExistingName("+431234567", "Bereits bekannter Kontakt"), "Existing human name lost");
Console.WriteLine("PASS: scoped Odoo history/caller names, safe international/national formats, existing-name priority, raw call identity, coalescing, incoming priority, bounded queues/cache, serial spacing, 429 backoff, timeout and stale-scope rejection.");

sealed class FakeApi : IAddressBookApi
{
    private int count, active, maxActive;
    public int Count => Volatile.Read(ref count);
    public int MaxActive => Volatile.Read(ref maxActive);
    public readonly List<string> Numbers = [];
    public readonly List<long> Times = [];
    public Func<string,string,CancellationToken,Task<AddressBookLookupResult>> Load = (tenant, _, _) => Task.FromResult(new AddressBookLookupResult { TenantId = tenant, Contact = null });
    public async Task<AddressBookLookupResult> LookupAddressBookAsync(string tenant, string number, CancellationToken ct)
    {
        Interlocked.Increment(ref count); var nowActive = Interlocked.Increment(ref active);
        InterlockedExtensions.Max(ref maxActive, nowActive);
        lock (Numbers) { Numbers.Add(number); Times.Add(Stopwatch.GetTimestamp()); }
        try { return await Load(tenant, number, ct); } finally { Interlocked.Decrement(ref active); }
    }
    public Task<AddressBookStatus> GetAddressBookStatusAsync(string tenant, CancellationToken ct) => throw new NotSupportedException();
    public Task<AddressBookSearchResult> SearchAddressBookAsync(string tenant, string query, CancellationToken ct) => throw new NotSupportedException();
}
static class InterlockedExtensions
{
    public static void Max(ref int location, int value)
    {
        int prior; do { prior = Volatile.Read(ref location); if (prior >= value) return; } while (Interlocked.CompareExchange(ref location, value, prior) != prior);
    }
}
