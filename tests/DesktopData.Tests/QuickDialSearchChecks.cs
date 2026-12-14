using Fonado.Windows.Accounts;
using Fonado.Windows.Desktop;

static class QuickDialSearchChecks
{
    private static readonly QuickDialScope Initial = new("company", "owner", 1, 2, 3, true);
    private static readonly QuickDialTarget Anna = new("Team", "a", "Anna", "Durchwahl", "100");
    private static readonly QuickDialTarget Anton = new("Team", "b", "Anton", "Durchwahl", "101");
    private static void Check(bool ok, string message) { if (!ok) throw new Exception(message); }
    private static Task Finish(Task task) => task.WaitAsync(TimeSpan.FromSeconds(2));

    // Transport intentionally ignores cancellation. Complete replies in any order.
    private sealed record Request(string Tenant, string Query, CancellationToken Token)
    {
        public readonly TaskCompletionSource<AddressBookSearchResult> Reply = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public void Complete(string name, string? tenant = null) => Reply.SetResult(new()
        {
            TenantId = tenant ?? Tenant, Truncated = false,
            Contacts = [new() { Id = "remote", Name = name, Phones = [new() { Label = "phone", Value = "+431234" }] }]
        });
    }

    private sealed class Fixture
    {
        public QuickDialScope Scope = Initial;
        public QuickDialTarget[] Local = [Anna, Anton];
        public readonly List<Request> Calls = [];
        public readonly List<string> PublishedNames = [];
        public readonly QuickDialSearch Search;
        public int Expirations;

        public Fixture(TimeSpan? delay = null)
        {
            Search = new(() => Scope, Find, Remote, Expire, delay ?? TimeSpan.Zero);
            Search.Changed += () => PublishedNames.AddRange(Search.Rows.Select(row => row.Name));
        }

        // Recreate rows on every pass, including when values have not changed.
        private QuickDialTarget[] Find(string text, AddressBookContact[] contacts) =>
            [.. Local.Select(row => row with { }), .. contacts.Select(c =>
                new QuickDialTarget("Adressbuch", c.Id, c.Name, "Festnetz", c.Phones.Single().Value))];

        private Task<AddressBookSearchResult> Remote(string tenant, string query, CancellationToken token)
        {
            var call = new Request(tenant, query, token);
            Calls.Add(call);
            return call.Reply.Task;
        }

        private void Expire() { Expirations++; Search.Clear(); }
    }

    public static async Task Run()
    {
        await DirectDialAndSelection();
        await ReorderedReplies();
        await ScopeChanges();
        await FailureAndIsolation();
        Console.WriteLine("PASS: quick dial, keyboard selection, stale clicks, delayed replies, directory revocation, session and owner isolation.");
    }

    private static async Task DirectDialAndSelection()
    {
        var f = new Fixture();
        var s = f.Search;
        foreach (var (text, number) in new (string, string?)[]
        {
            ("+43 (0)1 234", "+431234"), ("tel:101", "101"), ("*21*100#", "*21*100#"),
            (CallPullGrant.Destination, null), ("A", null), (" ", null)
        })
        {
            var task = s.SetQueryAsync(text);
            Check(f.Calls.Count == 0, "Direct dial, reserved code or short query sent to the address book");
            await Finish(task);
            Check(s.Resolve(text) == number && s.Selected is null, "Incorrect direct or implicit dial target");
        }

        await Finish(s.SetQueryAsync("10"));
        Check(s.Resolve("10") == "10" && s.Resolve("100") is null, "Direct dial ignored the current input");
        s.Move(-1);
        Check(s.Selected == Anton, "Up with no highlight did not select the last row");
        s.Move(-1); s.Move(-1);
        Check(s.Selected == Anna, "Up did not clamp at the first row");
        s.Move(1); s.Move(1);
        Check(s.Selected == Anton && s.Resolve("10") == "101", "Down did not clamp at the last row");
        var clicked = s.Rows[0];
        Check(s.Resolve("10", clicked) == "100" && s.Resolve("11", clicked) is null, "Click used the highlight or stale text");
        s.Refresh();
        Check(s.Selected == Anton && s.Resolve("10", clicked) is null, "Recycled click accepted or stable selection lost");
        f.Local = [Anton with { Id = "new-owner", Name = "Anita" }];
        Check(s.Resolve("10") is null, "Reassigned extension dialed before refresh");
        s.Refresh();
        Check(s.Selected is null && s.Resolve("10") is null, "Lost selection fell back to the typed digits");
        f.Scope = f.Scope with { Policy = 4, CanSearch = false };
        s.Refresh();
        Check(s.Resolve("10") is null, "Policy refresh re-enabled implicit dialing after selection loss");
        s.Move(1);
        Check(s.Resolve("10") == "101", "Explicit reselection did not recover dialing");
    }

    private static async Task ReorderedReplies()
    {
        var waiting = new Fixture(TimeSpan.FromMinutes(1));
        var delayed = waiting.Search.SetQueryAsync("An");
        await Finish(waiting.Search.SetQueryAsync("100"));
        await Finish(delayed);
        Check(waiting.Calls.Count == 0 && !waiting.Search.Searching, "Replaced input escaped debounce");

        var f = new Fixture();
        var s = f.Search;
        var first = s.SetQueryAsync("An");
        var second = s.SetQueryAsync(" Anna ");
        Check(f.Calls.Count == 2 && f.Calls[0].Token.IsCancellationRequested &&
            f.Calls[1].Tenant == Initial.Tenant && f.Calls[1].Query == "Anna", "Wrong request scope, text or cancellation");
        await Finish(first);
        Check(s.Searching && !s.Unavailable && s.Rows.Length == 2, "Old completion hid current work or blocked local results");
        s.Move(1);
        f.Calls[1].Complete("Current");
        await Finish(second);
        f.Calls[0].Complete("Stale");
        Check(!s.Searching && s.Selected == Anna && s.Rows[^1].Name == "Current" &&
            !f.PublishedNames.Contains("Stale"), "Late reply replaced current results or selection");
        var old = s.Rows[^1];
        Check(s.Resolve(" Anna ", old) == "+431234", "Current directory row could not be dialed");
        s.Clear();
        Check(s.Rows.Length == 0 && s.Query == "" && s.Selected is null && s.Resolve(" Anna ", old) is null,
            "Closing quick access retained a result");
    }

    private static async Task ScopeChanges()
    {
        foreach (var next in new[] { Initial with { Tenant = "other" }, Initial with { Owner = "other" },
            Initial with { Session = 2 }, Initial with { Epoch = 3 }, Initial with { Owner = "", Tenant = "" } })
        {
            var f = new Fixture();
            var s = f.Search;
            var pending = s.SetQueryAsync("Anna");
            s.Move(1);
            f.Scope = next;
            Check(s.Resolve("Anna") is null, "Old target remained callable before scope refresh");
            s.Refresh();
            Check(s.Query == "" && s.Rows.Length == 0 && s.Selected is null && !s.Searching &&
                f.Calls.Single().Token.IsCancellationRequested, "Scope change did not revoke rows and pending work");
            f.Calls[0].Complete("Stale");
            await Finish(pending);
            Check(!f.PublishedNames.Contains("Stale") && s.Rows.Length == 0, "Previous scope published a reply");
            if (next.Owner.Length == 0)
            {
                await Finish(s.SetQueryAsync("Anna"));
                await Finish(s.SetQueryAsync("100"));
                Check(f.Calls.Count == 1 && s.Rows.Length == 0 && s.Resolve("100") is null, "Signed-out quick dial remained active");
            }
        }

        var revoked = new Fixture();
        var search = revoked.Search;
        var query = search.SetQueryAsync("Anna");
        revoked.Calls.Single().Complete("Private");
        await Finish(query);
        var privateRow = search.Rows[^1];
        revoked.Scope = Initial with { CanSearch = false, Policy = 4 };
        search.Refresh();
        Check(revoked.Calls.Count == 1 && search.Rows.SequenceEqual(revoked.Local) && search.Resolve("Anna", privateRow) is null,
            "Directory revocation retained private rows or removed local suggestions");

        var midFlight = new Fixture();
        var request = midFlight.Search.SetQueryAsync("Anna");
        midFlight.Scope = revoked.Scope;
        midFlight.Search.Refresh();
        midFlight.Calls.Single().Complete("Stale");
        await Finish(request);
        Check(midFlight.Calls.Single().Token.IsCancellationRequested && !midFlight.PublishedNames.Contains("Stale") &&
            midFlight.Search.Rows.SequenceEqual(midFlight.Local), "Reply outlived search permission");
    }

    private static async Task FailureAndIsolation()
    {
        var a = new Fixture();
        var b = new Fixture { Scope = Initial with { Owner = "second" } };
        var first = a.Search.SetQueryAsync("Anna");
        var second = b.Search.SetQueryAsync("Anna");
        b.Calls.Single().Complete("Second owner");
        await Finish(second);
        a.Calls.Single().Complete("First owner");
        await Finish(first);
        Check(a.Search.Rows[^1].Name == "First owner" && b.Search.Rows[^1].Name == "Second owner" &&
            !a.PublishedNames.Contains("Second owner") && !b.PublishedNames.Contains("First owner"), "Two open searches shared data");

        foreach (var failure in new[] { "timeout", "wrong-company", "expired", "signed-out-before-401", "previous-owner" })
        {
            var expirations = a.Expirations;
            var pending = a.Search.SetQueryAsync("Anton");
            var call = a.Calls[^1];
            Check(a.Search.Rows.SequenceEqual(a.Local), "Old directory rows survived a new query");
            if (failure == "timeout") call.Reply.SetException(new TimeoutException("Private detail"));
            else if (failure == "wrong-company") call.Complete("Private detail", "other");
            else
            {
                // AccountClient can end the session before propagating the final 401.
                if (failure == "signed-out-before-401") a.Scope = Initial with { Owner = "", Tenant = "", Session = 2 };
                if (failure == "previous-owner") a.Scope = b.Scope;
                call.Reply.SetException(new AccountException("Private detail", sessionExpired: true));
            }
            await Finish(pending);
            Check(!a.Search.Searching && !a.PublishedNames.Contains("Private detail"), "Invalid reply escaped or left the search busy");
            var expires = failure is "expired" or "signed-out-before-401";
            Check(a.Expirations == expirations + (expires ? 1 : 0), "Wrong session expiry notification for " + failure);
            if (expires || failure == "previous-owner")
                Check(a.Search.Rows.Length == 0, "Session expiry retained directory rows");
            else Check(a.Search.Unavailable && a.Search.Rows.SequenceEqual(a.Local), "Directory failure disabled local results");
            a.Scope = Initial;
        }
    }
}
