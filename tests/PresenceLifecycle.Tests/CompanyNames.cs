using Fonado.Windows.Accounts;
using Fonado.Windows.Desktop;
using Fonado.Windows.Telephony;
using Microsoft.UI.Xaml;

namespace Fonado.Windows;

public sealed partial class MainWindow
{
    private sealed class CompanyDirectory : IAddressBookApi
    {
        public bool Allowed;
        public readonly System.Collections.Concurrent.ConcurrentQueue<(string Tenant, string Number)> Calls = new();
        public TaskCompletionSource<AddressBookLookupResult> Reply = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Task<AddressBookStatus> GetAddressBookStatusAsync(string tenant, CancellationToken ct) =>
            Task.FromResult(new AddressBookStatus { TenantId = tenant, Enabled = true, Configured = true, ResolveIncoming = Allowed });
        public Task<AddressBookSearchResult> SearchAddressBookAsync(string tenant, string query, CancellationToken ct) =>
            throw new InvalidOperationException("Presence must never perform a broad search");
        public Task<AddressBookLookupResult> LookupAddressBookAsync(string tenant, string number, CancellationToken ct)
        {
            Calls.Enqueue((tenant, number));
            return Reply.Task;
        }
    }

    private async Task CheckCompanyNames()
    {
        var api = new CompanyDirectory();
        using var session = new AddressBookDirectorySession(api, () => account.SessionGeneration, () => account.SignedIn,
            clock: () => clock.Now);
        addressBookDirectory = session;
        ConfigureAddressBookNames(api);
        using var resolver = addressBookNames!;
        session.Changed += SynchronizeAddressBookNameScope;
        session.Begin(accountId, activeTenant);
        await session.RefreshStatusAsync();
        var row = new TeamListItem(teamSnapshot!.Members[0]);
        TeamList.ItemsSource = new[] { row };
        TeamList.SelectedItem = row;
        TeamPanel.Visibility = Visibility.Collapsed;
        InitializePresence();
        RenderFavoriteRows();
        phonePresence = new(activeTenant, accountId, clock);
        presenceSession = account.SessionGeneration;
        const string national = "06640001234";
        const string canonical = "+436640001234";
        var peer = national;
        account.Next = () =>
        {
            var sample = Sample(true);
            sample.Members[0].PeerUserId = null;
            sample.Members[0].PeerNumber = peer;
            return Task.FromResult(sample);
        };
        string FavoriteDetail() => favoriteRows[0].Phone.Detail;
        async Task Until(Func<bool> done)
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            while (!done()) { await Task.Delay(5, timeout.Token); DispatcherQueue.Drain(); }
        }
        Focus(true);
        Check(FavoriteDetail() == "Mit " + national && resolver.PendingCount == 0,
            "Search permission alone never initiates live peer lookups");
        Focus(false);
        api.Allowed = true;
        await session.RefreshStatusAsync();
        Check(FavoriteDetail() == "" && resolver.PendingCount == 0, "No unfocused company lookup");
        FavoritesPanel.Visibility = Visibility.Collapsed;
        Focus(true);
        Check(resolver.PendingCount == 0, "No company lookup on unrelated pages");
        FavoritesPanel.Visibility = Visibility.Visible;
        RenderPresence();
        await Until(() => api.Calls.Count > 0);
        Check(FavoriteDetail() == "Mit " + national && api.Calls.Single() == (activeTenant, canonical),
            "Favorite requests just the full AT number for the current company without delaying display");
        api.Reply.SetResult(new() { TenantId = activeTenant, Contact = new() { Id = "demo", Name = "Alex Beispiel",
            Phones = [new() { Value = "+43 (0)664 000 1234" }] } });
        await Until(() => FavoriteDetail() == "Mit Alex Beispiel");
        Check(phonePresence.Current!.Members[0].PeerNumber == national,
            "Company name updates the favorite without changing the original number");
        TeamPanel.Visibility = Visibility.Visible;
        FavoritesPanel.Visibility = Visibility.Collapsed;
        peer = "00436640001234";
        presenceTimer!.Fire();
        Check(row.Phone.Detail == "Mit Alex Beispiel" && TeamDetailPresence.Text.EndsWith("Mit Alex Beispiel") &&
            api.Calls.Count == 1, "Team, selection and favorite share the same international match");
        Focus(false);
        Check(row.Phone.Detail == "" && !TeamDetailPresence.Text.Contains("Beispiel"), "Focus loss hides a resolved name");
        Focus(true);
        api.Allowed = false;
        await session.RefreshStatusAsync();
        Check(row.Phone.Detail == "Mit " + peer && !TeamDetailPresence.Text.Contains("Beispiel"),
            "Revoked resolution permission removes a cached company name immediately");
        api.Allowed = true;
        await session.RefreshStatusAsync();
        api.Reply = new(TaskCreationOptions.RunContinuationsAsynchronously);
        peer = "06640005678";
        presenceTimer.Fire();
        await Until(() => api.Calls.Count == 2);
        account.Next = () => Task.FromResult(Sample(false));
        presenceTimer.Fire();
        api.Reply.SetResult(new() { TenantId = activeTenant, Contact = new() { Id = "old", Name = "Old contact" } });
        await Until(() => resolver.PendingCount == 0);
        Check(row.Phone.Detail == "" && resolver.GetName(CurrentAddressBookNameScope!, "+436640005678") is null,
            "Hang-up discards a late presence-only reply");
        clock.Now = clock.Now.AddSeconds(44);
        account.Next = () =>
        {
            var sample = Sample(true);
            sample.Members[0].PeerUserId = null;
            sample.Members[0].PeerNumber = national;
            return Task.FromResult(sample);
        };
        presenceTimer.Fire();
        Check(row.Phone.Detail == "Mit Alex Beispiel", "Fresh authorization permits a cached name");
        clock.Now = clock.Now.AddSeconds(1);
        presenceExpiryTimer!.Fire();
        Check(row.Phone.Detail == "Mit " + national && api.Calls.Count == 2,
            "Directory permission expires before the active call and removes its name");
        StopPresence();
        session.Changed -= SynchronizeAddressBookNameScope;
    }
}
