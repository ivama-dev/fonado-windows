using Fonado.Windows.Accounts;
using System.Collections.Concurrent;
using System.Diagnostics;

// Match WinUI's single-threaded state ownership while deliberately reordering
// transport completions. Fake API tasks ignore every CancellationToken.
SingleThreadContext.Run(RunAsync);

static void Check(bool condition, string message) { if (!condition) throw new Exception(message); }
static AddressBookStatus Allowed(string tenant = "company") => new()
    { TenantId = tenant, Enabled = true, Configured = true, ResolveIncoming = true };
static AddressBookStatus Hint() => new() { Enabled = true, Configured = true, ResolveIncoming = true };
static AddressBookSearchResult Found(string tenant = "company", string name = "Anita Muster", bool truncated = false) => new()
{
    TenantId = tenant, Truncated = truncated,
    Contacts = [new() { Id = "1797", Name = name, Company = "Beispiel GmbH", Email = "anita@example.invalid", Phones = [] }]
};
static async Task Settle(Task task) => await task.WaitAsync(TimeSpan.FromSeconds(2));
static async Task Confirm(Fixture fixture, AddressBookStatus? status = null)
{
    var pending = fixture.Session.RefreshStatusAsync();
    fixture.Api.StatusCalls[^1].Complete(status ?? Allowed(fixture.Session.Tenant));
    await Settle(pending);
}
static async Task Seed(Fixture fixture, string name = "Anita Muster")
{
    await Confirm(fixture);
    var search = fixture.Session.SearchAsync("Anita");
    fixture.Api.SearchCalls[^1].Complete(Found(fixture.Session.Tenant, name));
    await Settle(search);
    Check(fixture.Session.Contacts.Length == 1, "Fixture contact was not accepted");
}

static async Task RunAsync()
{
    using (var f = new Fixture())
    {
        f.Session.Begin("account", "company", Hint());
        Check(f.Session.NavigationEnabled && !f.Session.PolicyConfirmed && !f.Session.CanSearch && !f.Session.CanResolveIncoming,
            "Membership hint grants unconfirmed search or incoming lookup permission");
        await f.Session.SearchAsync("Anita");
        Check(f.Api.SearchCalls.Count == 0, "Membership hint starts a search before status confirmation");
        await Confirm(f);
        Check(f.Session.NavigationEnabled && f.Session.CanSearch && f.Session.CanResolveIncoming, "Confirmed flags did not unlock the address book");
    }

    // Both company and account changes must synchronously empty the visible
    // result array and cancel the old token, even if the server ignores it.
    foreach (var target in new[] { ("account", "other-company"), ("other-account", "company") })
    {
        using var f = new Fixture(); await Seed(f);
        var oldSearch = f.Session.SearchAsync("Anita old");
        var oldCall = f.Api.SearchCalls[^1];
        f.Session.Begin(target.Item1, target.Item2, Hint());
        Check(f.Session.Contacts.Length == 0 && !f.Session.IsSearching && oldCall.Token.IsCancellationRequested,
            "Account/company change did not immediately revoke previous rows and request");
        await Confirm(f);
        var newSearch = f.Session.SearchAsync("Current");
        f.Api.SearchCalls[^1].Complete(Found(target.Item2, "Current company contact"));
        await Settle(newSearch); await Settle(oldSearch);
        oldCall.Complete(Found("company", "Old company contact"));
        await Task.Yield();
        Check(f.Session.Owner == target.Item1 && f.Session.Tenant == target.Item2 &&
            f.Session.Contacts is [{ DisplayName: "Current company contact" }], "Cancellation-ignoring response crossed an account/company boundary");
    }

    using (var f = new Fixture())
    {
        await Confirm(f);
        var oldSearch = f.Session.SearchAsync("Anita"); var oldCall = f.Api.SearchCalls[^1];
        f.Generation++;
        Check(!f.Session.HasCurrentScope && !f.Session.NavigationEnabled && !f.Session.CanSearch && f.Session.Contacts.Length == 0,
            "New login generation still exposes the prior session's permissions or contacts");
        oldCall.Complete(Found()); await Settle(oldSearch);
        Check(f.Session.Contacts.Length == 0, "Late result crossed a login-generation boundary");
        f.Session.Begin("account", "company", Hint());
        Check(f.Session.SessionGeneration == f.Generation && !f.Session.CanSearch, "Same account re-login reused an old status confirmation");
    }

    using (var f = new Fixture())
    {
        await Confirm(f);
        var pendingSearch = f.Session.SearchAsync("Anita"); var call = f.Api.SearchCalls[^1];
        f.SignedIn = false;
        Check(!f.Session.CanSearch && f.Session.Contacts.Length == 0, "Signed-out account can still use directory data");
        call.Complete(Found()); await Settle(pendingSearch);
        Check(f.Session.Contacts.Length == 0, "Cancellation-ignoring search restored rows after sign-out");
    }

    using (var f = new Fixture())
    {
        await Seed(f);
        var oldStatus = f.Session.RefreshStatusAsync(); var oldCall = f.Api.StatusCalls[^1];
        f.Generation++;
        oldCall.Complete(Allowed()); await Settle(oldStatus);
        Check(!f.Session.IsRefreshing && !f.Session.CanSearch && f.Session.Contacts.Length == 0,
            "Completed old-session status leaves a stale busy flag or data");
        // Both status and search finally blocks must release their request
        // field before their using-owned CTS is disposed, even after logout.
        f.Session.Begin("account", "company", Hint()); await Confirm(f);
        Check(f.Session.CanSearch, "A disposed status CTS prevents the next login's Begin/Reset");
    }

    foreach (var kind in new[] { "status", "search" })
    {
        using var f = new Fixture(); await Seed(f);
        var expiredEvents = 0; f.Session.SessionExpired += () => expiredEvents++;
        Task request; Action<Exception> fail;
        if (kind == "status") { request = f.Session.RefreshStatusAsync(); fail = f.Api.StatusCalls[^1].Fail; }
        else { request = f.Session.SearchAsync("Anita pending"); fail = f.Api.SearchCalls[^1].Fail; }
        // AccountClient.SignOut changes its generation before propagating the
        // final unauthorized response. Reproduce that exact ordering here.
        f.SignedIn = false; f.Generation++;
        fail(new AccountException("synthetic expired account", sessionExpired: true, statusCode: 401));
        await Settle(request);
        Check(expiredEvents == 1 && !f.Session.HasCurrentScope && !f.Session.NavigationEnabled &&
            !f.Session.CanSearch && !f.Session.CanResolveIncoming && f.Session.Status is null &&
            f.Session.Contacts.Length == 0 && f.Session.Owner.Length == 0 && f.Session.Tenant.Length == 0 &&
            !f.Session.IsRefreshing && !f.Session.IsSearching,
            "Real account-expiry ordering did not clear the directory and notify the UI exactly once: " + kind);
        await f.Session.RefreshStatusAsync();
        Check(expiredEvents == 1, "Already-expired directory emits duplicate session-expired notifications");
    }

    foreach (var kind in new[] { "status", "search" })
    {
        using var f = new Fixture(); await Seed(f);
        var expiredEvents = 0; f.Session.SessionExpired += () => expiredEvents++;
        Task oldRequest; Action<Exception> fail;
        if (kind == "status") { oldRequest = f.Session.RefreshStatusAsync(); fail = f.Api.StatusCalls[^1].Fail; }
        else { oldRequest = f.Session.SearchAsync("Anita old"); fail = f.Api.SearchCalls[^1].Fail; }
        f.Generation++; // a different login has already succeeded
        fail(new AccountException("old login unauthorized", sessionExpired: true, statusCode: 401));
        await Settle(oldRequest);
        Check(f.SignedIn && expiredEvents == 0, "Late 401 signed out a newer authenticated account: " + kind);
        f.Session.Begin("new-account", "new-company", Hint()); await Seed(f, "New login contact");
        Check(f.Session.Contacts is [{ DisplayName: "New login contact" }], "Old unauthorized request prevents a clean new directory scope");
    }

    foreach (var kind in new[] { "status", "search" })
    {
        using var f = new Fixture(); await Seed(f);
        var expiredEvents = 0; f.Session.SessionExpired += () => expiredEvents++;
        Task oldRequest; Action<Exception> fail;
        if (kind == "status") { oldRequest = f.Session.RefreshStatusAsync(); fail = f.Api.StatusCalls[^1].Fail; }
        else { oldRequest = f.Session.SearchAsync("Anita old"); fail = f.Api.SearchCalls[^1].Fail; }
        f.Generation++; f.Session.Begin("new-account", "new-company", Hint());
        await Seed(f, "New scope contact"); await Settle(oldRequest);
        fail(new AccountException("replaced scope unauthorized", sessionExpired: true, statusCode: 401));
        await Task.Yield();
        Check(f.SignedIn && expiredEvents == 0 && f.Session.Owner == "new-account" && f.Session.Tenant == "new-company" &&
            f.Session.Contacts is [{ DisplayName: "New scope contact" }], "Cancelled old-scope 401 revoked a newer directory scope: " + kind);
    }

    using (var f = new Fixture())
    {
        await Confirm(f);
        var searchA = f.Session.SearchAsync("Anita"); var callA = f.Api.SearchCalls[^1];
        var searchB = f.Session.SearchAsync("Berta"); var callB = f.Api.SearchCalls[^1];
        Check(callA.Token.IsCancellationRequested && f.Session.Query == "Berta" && f.Session.Contacts.Length == 0,
            "New query retains previous rows/request");
        callB.Complete(Found(name: "Berta Muster")); await Settle(searchB); await Settle(searchA);
        callA.Complete(Found(name: "Anita old result")); await Task.Yield();
        Check(f.Session.Contacts is [{ DisplayName: "Berta Muster" }] && f.Session.Query == "Berta" && !f.Session.IsSearching,
            "Older query overwrote the latest query or its completion state");
    }

    foreach (var enabled in new[] { false, true })
    {
        using var f = new Fixture(); await Seed(f);
        var search = f.Session.SearchAsync("Anita pending"); var oldCall = f.Api.SearchCalls[^1];
        await Confirm(f, new() { TenantId = "company", Enabled = enabled, Configured = false, ResolveIncoming = true });
        Check(f.Session.Contacts.Length == 0 && !f.Session.IsSearching && !f.Session.CanSearch && !f.Session.CanResolveIncoming &&
            f.Session.NavigationEnabled == enabled && oldCall.Token.IsCancellationRequested,
            "Disabled/unconfigured status retains rows or grants search/incoming permission");
        oldCall.Complete(Found()); await Settle(search);
        Check(f.Session.Contacts.Length == 0, "Late search resurrected contacts after deactivation/incomplete setup");
        if (enabled) Check(f.Session.Message.Contains("Administrator"), "Incomplete setup has no usable setup hint");
    }

    using (var f = new Fixture())
    {
        await Seed(f);
        await Confirm(f, Allowed("foreign-company"));
        Check(!f.Session.PolicyConfirmed && !f.Session.CanSearch && !f.Session.CanResolveIncoming && f.Session.Contacts.Length == 0,
            "Foreign status response confirmed the current company");
    }

    using (var f = new Fixture())
    {
        await Seed(f);
        var oldStatus = f.Session.RefreshStatusAsync(); var oldCall = f.Api.StatusCalls[^1];
        var newStatus = f.Session.RefreshStatusAsync(); var newCall = f.Api.StatusCalls[^1];
        Check(oldCall.Token.IsCancellationRequested && f.Session.IsRefreshing, "New status read did not replace the old request");
        newCall.Complete(new() { TenantId = "company", Enabled = false, Configured = false, ResolveIncoming = false });
        await Settle(newStatus); await Settle(oldStatus);
        oldCall.Complete(Allowed()); await Task.Yield();
        Check(!f.Session.NavigationEnabled && !f.Session.CanSearch && f.Session.Contacts.Length == 0 && !f.Session.IsRefreshing,
            "Older enabled status revived a newer disabled policy");
    }

    foreach (var invalid in new[] {
        new AddressBookStatus { TenantId = "company", Configured = true, ResolveIncoming = true },
        new AddressBookStatus { TenantId = "company", Enabled = true, ResolveIncoming = true },
        new AddressBookStatus { TenantId = "company", Enabled = true, Configured = true } })
    {
        using var f = new Fixture(); await Seed(f);
        await Confirm(f, invalid);
        Check(!f.Session.PolicyConfirmed && !f.Session.CanSearch && !f.Session.CanResolveIncoming && f.Session.Contacts.Length == 0,
            "Missing required status flag retained an effective permission");
    }
    using (var f = new Fixture())
    {
        f.Session.Begin("account", "company", new() { Enabled = true });
        Check(!f.Session.NavigationEnabled && !f.Session.CanSearch, "Incomplete membership hint was treated as confirmed capabilities");
    }

    foreach (var failure in new Exception[] { new HttpRequestException("synthetic transport failure"),
        new AccountException("synthetic forbidden", statusCode: 403) })
    {
        using var f = new Fixture(); await Seed(f);
        var search = f.Session.SearchAsync("Anita pending"); var searchCall = f.Api.SearchCalls[^1];
        var status = f.Session.RefreshStatusAsync(); f.Api.StatusCalls[^1].Fail(failure); await Settle(status);
        Check(!f.Session.CanSearch && !f.Session.CanResolveIncoming && f.Session.Contacts.Length == 0 &&
            searchCall.Token.IsCancellationRequested, "Failed policy confirmation did not fail closed immediately");
        searchCall.Complete(Found()); await Settle(search);
        Check(f.Session.Contacts.Length == 0, "Late search bypassed failed-closed policy");
    }

    using (var f = new Fixture())
    {
        await Seed(f); var confirmedAt = f.Now;
        f.Now = confirmedAt.AddSeconds(44.999);
        Check(f.Session.PolicyConfirmed && f.Session.Contacts.Length == 1, "Fresh confirmation expired before 45 seconds");
        var search = f.Session.SearchAsync("Anita pending"); var call = f.Api.SearchCalls[^1];
        f.Now = confirmedAt.AddSeconds(45);
        Check(!f.Session.PolicyConfirmed && !f.Session.CanSearch && !f.Session.CanResolveIncoming && f.Session.Contacts.Length == 0,
            "45-second stale policy still exposes data or actions");
        call.Complete(Found()); await Settle(search);
        Check(f.Session.Contacts.Length == 0, "Late search reused a stale policy confirmation");
        var count = f.Api.SearchCalls.Count; await f.Session.SearchAsync("Anita");
        Check(f.Api.SearchCalls.Count == count, "Expired policy starts a fresh search without revalidation");
        f.Now = confirmedAt.AddSeconds(-1);
        Check(!f.Session.PolicyConfirmed && !f.Session.CanSearch, "Backwards wall clock makes a confirmation valid");
    }

    using (var f = new Fixture())
    {
        await Confirm(f);
        foreach (var response in new[] {
            Found("foreign-company"),
            new AddressBookSearchResult { TenantId = "company", Contacts = [], Truncated = null },
            new AddressBookSearchResult { TenantId = "company", Contacts = new AddressBookContact[101], Truncated = false } })
        {
            var search = f.Session.SearchAsync("Anita"); f.Api.SearchCalls[^1].Complete(response); await Settle(search);
            Check(f.Session.Contacts.Length == 0 && !f.Session.IsSearching, "Malformed/foreign search data reached the view");
        }
        var truncated = f.Session.SearchAsync("Anita"); f.Api.SearchCalls[^1].Complete(Found(truncated: true)); await Settle(truncated);
        Check(f.Session.Contacts.Length == 1 && f.Session.Message.Contains("genauer"), "Truncated results lack a refinement hint");
    }

    using (var f = new Fixture())
    {
        await Seed(f); var old = f.Session.SearchAsync("Anita pending"); var call = f.Api.SearchCalls[^1];
        f.Session.Reset();
        Check(f.Session.Contacts.Length == 0 && !f.Session.NavigationEnabled && f.Session.Query.Length == 0 && call.Token.IsCancellationRequested,
            "Reset leaves data or active requests behind");
        call.Complete(Found()); await Settle(old);
        Check(f.Session.Contacts.Length == 0, "Reset session accepted late search data");
    }

    using (var f = new Fixture(useDefaultDebounce: true))
    {
        await Confirm(f);
        var elapsed = Stopwatch.StartNew(); f.Api.MeasureSearchFrom = elapsed;
        var first = f.Session.SearchAsync("An");
        var middle = f.Session.SearchAsync("Ani");
        var last = f.Session.SearchAsync("Anita");
        Check(f.Api.SearchCalls.Count == 0, "Default search did not debounce input");
        await f.Api.FirstSearchStarted.Task.WaitAsync(TimeSpan.FromSeconds(3));
        Check(f.Api.SearchCalls.Count == 1 && f.Api.SearchCalls[0].Query == "Anita" && f.Api.SearchCalls[0].StartedAfter >= TimeSpan.FromMilliseconds(300),
            "350-ms debounce did not coalesce the burst into only the final query");
        f.Api.SearchCalls[0].Complete(Found()); await Settle(Task.WhenAll(first, middle, last));
        Check(f.Session.Contacts.Length == 1 && !f.Session.IsSearching && f.Api.SearchCalls.Count == 1, "Debounced search failed or restarted an old query");
    }

    Console.WriteLine("PASS: address-book session controller with cancellation-ignoring transport, account/company/login/query/status races, real auth-expiry ordering, fail-closed flags/errors, membership hints, 45-second expiry and 350-ms debounce.");
}

sealed class Fixture : IDisposable
{
    public readonly FakeApi Api = new();
    public readonly AddressBookDirectorySession Session;
    public int Generation = 7;
    public bool SignedIn = true;
    public DateTimeOffset Now = DateTimeOffset.FromUnixTimeSeconds(1796810400);
    public Fixture(bool useDefaultDebounce = false)
    {
        Session = new(Api, () => Generation, () => SignedIn, useDefaultDebounce ? null : TimeSpan.Zero, () => Now);
        Session.Begin("account", "company");
    }
    public void Dispose() => Session.Dispose();
}

sealed class Pending<T>(string tenant, string query, CancellationToken token, TimeSpan startedAfter)
{
    private readonly TaskCompletionSource<T> response = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public string Tenant { get; } = tenant;
    public string Query { get; } = query;
    public CancellationToken Token { get; } = token;
    public TimeSpan StartedAfter { get; } = startedAfter;
    public Task<T> Task => response.Task;
    public void Complete(T value) => response.SetResult(value);
    public void Fail(Exception error)
    {
        response.SetException(error);
        // The cancellation-ignoring transport can finish after WaitAsync has
        // detached. Observe its synthetic fault without changing await behavior.
        _ = response.Task.Exception;
    }
}

sealed class FakeApi : IAddressBookApi
{
    public List<Pending<AddressBookStatus>> StatusCalls { get; } = [];
    public List<Pending<AddressBookSearchResult>> SearchCalls { get; } = [];
    public TaskCompletionSource FirstSearchStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public Stopwatch? MeasureSearchFrom;
    public Task<AddressBookStatus> GetAddressBookStatusAsync(string tenant, CancellationToken ct)
    {
        var request = new Pending<AddressBookStatus>(tenant, "", ct, TimeSpan.Zero);
        StatusCalls.Add(request); return request.Task;
    }
    public Task<AddressBookSearchResult> SearchAddressBookAsync(string tenant, string query, CancellationToken ct)
    {
        var request = new Pending<AddressBookSearchResult>(tenant, query, ct, MeasureSearchFrom?.Elapsed ?? TimeSpan.Zero);
        SearchCalls.Add(request); FirstSearchStarted.TrySetResult(); return request.Task;
    }
    public Task<AddressBookLookupResult> LookupAddressBookAsync(string tenant, string number, CancellationToken ct)
        => throw new InvalidOperationException("Directory-session search must not perform caller lookup");
}

sealed class SingleThreadContext : SynchronizationContext, IDisposable
{
    private readonly BlockingCollection<(SendOrPostCallback Callback, object? State)> queue = new();
    public override void Post(SendOrPostCallback callback, object? state) => queue.Add((callback, state));
    public static void Run(Func<Task> action)
    {
        var previous = Current;
        using var context = new SingleThreadContext();
        SetSynchronizationContext(context);
        try
        {
            var task = action();
            while (!task.IsCompleted)
                if (context.queue.TryTake(out var work, 100)) work.Callback(work.State);
            task.GetAwaiter().GetResult();
        }
        finally { SetSynchronizationContext(previous); }
    }
    public void Dispose() => queue.Dispose();
}
