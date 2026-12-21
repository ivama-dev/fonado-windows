using Fonado.Windows.Accounts;
using Fonado.Windows.Desktop;
using Fonado.Windows.Telephony;
using Microsoft.UI.Xaml;
using Microsoft.UI.Windowing;

namespace Fonado.Windows;

public sealed partial class MainWindow
{
    private sealed class TestClock : TimeProvider
    {
        public DateTimeOffset Now = DateTimeOffset.FromUnixTimeSeconds(1_800_000_000);
        public override DateTimeOffset GetUtcNow() => Now;
    }
    private readonly TestClock clock = new();
    private PresenceSnapshot Sample(bool busy)
    {
        var stamp = clock.Now.ToUnixTimeSeconds();
        return new()
        {
            SchemaVersion = 1, TenantId = activeTenant, SelfUserId = accountId, CollectorAvailable = true,
            ObservedAt = stamp, ExpiresAt = stamp + 15,
            Members = [
                new() { UserId = "other", State = busy ? "busy" : "idle", CallCount = busy ? 1 : 0,
                    PeerNumber = busy ? "124" : null, PeerUserId = busy ? "me" : null },
                new() { UserId = "me", State = "busy", CallCount = 1 }
            ],
            CallPull = new() { Platform = "ios", CallId = new string('a', 32) }
        };
    }
    private void Focus(bool focused) => Activated?.Invoke(this,
        new(focused ? WindowActivationState.PointerActivated : WindowActivationState.Deactivated));
    private static void Check(bool ok, string description)
    {
        if (!ok) throw new InvalidOperationException(description);
        Console.WriteLine("PASS  " + description);
    }
    private static int Main()
    {
        try
        {
            new MainWindow().CheckFavoritePictures();
            new MainWindow().Run();
            new MainWindow().CheckCompanyNames().GetAwaiter().GetResult();
            return 0;
        }
        catch (Exception ex) { Console.Error.WriteLine("FAIL  " + ex.Message); return 1; }
    }
    private void Run()
    {
        var row = new TeamListItem(teamSnapshot!.Members[0]);
        TeamList.ItemsSource = new[] { row };
        TeamList.SelectedItem = row;
        bool Match(string text, string hex) => new[] { row.Phone, favoriteRows[0].Phone }
            .All(p => p.Text == text && p.Brush.Color.Hex == hex);
        bool Green() => Match("Frei", "#16813D");
        bool Red() => Match("Telefoniert", "#C42B1C");
        bool Unknown() => Match("Telefonstatus unbekannt", "#777386");
        bool Private() => row.Phone.Detail == "" && favoriteRows[0].Phone.Detail == "" &&
            TeamDetailPresence.Text == row.Phone.Text && CallPullPanel.Visibility == Visibility.Collapsed;
        bool Running() => presenceTimer!.IsRunning && presenceExpiryTimer!.IsRunning;
        bool Stopped() => !presenceTimer!.IsRunning && !presenceExpiryTimer!.IsRunning && presenceLifetime is null;
        account.Next = () => Task.FromResult(Sample(false));
        InitializePresence();
        RenderFavoriteRows();
        phonePresence = new(activeTenant, accountId, clock);
        presenceSession = account.SessionGeneration;
        Focus(true);
        Check(Green() && Running() && presenceTimer!.Interval.TotalSeconds == 3 &&
            presenceExpiryTimer!.Interval.TotalSeconds == 1, "Focused team and favorite green, refresh 3 s, expiry check 1 s");
        Focus(false);
        Check(Green() && Running() && Private(), "Visible without focus stays green, no call pull");
        account.Next = () => Task.FromResult(Sample(true));
        presenceTimer!.Fire();
        Check(Red() && Private(), "Unfocused live poll switches team and favorite to red without peer details");
        Focus(true);
        Check(Red() && row.Phone.Detail == "Mit Self" && favoriteRows[0].Phone.Detail == "Mit Self" &&
            TeamDetailPresence.Text.Contains("Mit Self") && CallPullPanel.Visibility == Visibility.Visible,
            "Reactivation restores authorized details and call pull");
        Focus(false);
        Check(Red() && Private(), "Deactivation removes peer details in all rows and selection, keeps red");
        account.Next = () => Task.FromResult(Sample(false));
        presenceTimer.Fire();
        Check(Green() && Private(), "Hang-up turns the unfocused list green");
        account.Next = () => Task.FromResult(Sample(true));
        presenceTimer.Fire();
        Check(Red() && Private(), "Next call becomes red without reactivating the window");
        var pending = new TaskCompletionSource<PresenceSnapshot>();
        account.Next = () => pending.Task;
        presenceTimer.Fire();
        var count = account.Polls;
        var token = account.LastToken;
        Focus(true);
        Focus(false);
        presenceTimer.Fire();
        Check(account.Polls == count && !token.IsCancellationRequested && Red() && Private(),
            "Focus toggles preserve one in-flight request");
        clock.Now = clock.Now.AddSeconds(15);
        // A transfer lookup can read and expire the snapshot before the UI timer runs.
        _ = phonePresence.Current;
        presenceExpiryTimer!.Fire();
        Check(Unknown() && Private() && Running(), "Pending poll cannot extend data beyond 15 s");
        pending.SetResult(Sample(false));
        Check(Green() && Private(), "Fresh response restores green while unfocused");
        pending = new();
        presenceTimer.Fire();
        token = account.LastToken;
        AppWindow.Presenter.State = OverlappedPresenterState.Minimized;
        RefreshPresenceLifecycle();
        Check(Unknown() && Private() && Stopped() && token.IsCancellationRequested, "Minimize clears status, cancels request and timers");
        AppWindow.Presenter.State = OverlappedPresenterState.Restored;
        account.Next = () => Task.FromResult(Sample(false));
        RefreshPresenceLifecycle();
        pending.SetResult(Sample(true));
        Check(Green() && Running() && Private(), "Restored visible window ignores late response from before minimization");
        Focus(true);
        pending = new();
        account.Next = () => pending.Task;
        presenceTimer.Fire();
        token = account.LastToken;
        AppWindow.IsVisible = false;
        RefreshPresenceLifecycle();
        pending.SetResult(Sample(true));
        Check(Unknown() && Stopped() && Private() && token.IsCancellationRequested, "Tray hide stops timers and rejects late response");
        AppWindow.IsVisible = true;
        account.Next = () => Task.FromResult(Sample(true));
        RefreshPresenceLifecycle();
        Check(Running() && Red(), "Restore from tray obtains fresh status");
        account.Next = () => Task.FromException<PresenceSnapshot>(new HttpRequestException());
        presenceTimer.Fire();
        Check(Unknown() && Private(), "Network failure clears status and details");
        account.Next = () => Task.FromResult(Sample(false));
        presenceTimer.Fire();
        Check(Green(), "Recovery on next successful poll");
        account.SignedIn = false;
        RefreshPresenceLifecycle();
        Check(Unknown() && Stopped() && Private(), "Sign-out stops display and polling");
    }
}
