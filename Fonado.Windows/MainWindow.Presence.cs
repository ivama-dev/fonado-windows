using Fonado.Windows.Accounts;
using Fonado.Windows.Desktop;
using Fonado.Windows.Telephony;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;

namespace Fonado.Windows;

public sealed partial class MainWindow
{
    private DispatcherQueueTimer? presenceTimer;
    private DispatcherQueueTimer? presenceExpiryTimer;
    private CancellationTokenSource? presenceLifetime;
    private TeamPresenceState? phonePresence;
    private CancellationTokenSource? presencePolling;
    private CancellationTokenSource? directoryPolling;
    private bool presenceForeground;
    private int presenceSession;

    private void InitializePresence()
    {
        presenceTimer = DispatcherQueue.CreateTimer(); presenceTimer.Interval = TimeSpan.FromSeconds(3);
        presenceTimer.Tick += async (_, _) => await RefreshPresenceAsync();
        presenceExpiryTimer = DispatcherQueue.CreateTimer(); presenceExpiryTimer.Interval = TimeSpan.FromSeconds(1);
        presenceExpiryTimer.Tick += (_, _) =>
        {
            if (phonePresence?.Expire() == true || (displayedPullId is not null && phonePresence?.Current is null))
                RenderPresence();
        };
        Activated += (_, args) =>
        {
            presenceForeground = args.WindowActivationState != WindowActivationState.Deactivated;
            RefreshPresenceLifecycle();
        };
    }

    private void StartPresenceScope()
    {
        StopPresence();
        phonePresence = new(activeTenant, accountId); presenceSession = account.SessionGeneration;
        RenderPresence(); RefreshPresenceLifecycle();
    }

    private void StopPresence()
    {
        pullBlockedUntil.Clear();
        presenceLifetime?.Cancel(); presenceLifetime?.Dispose(); presenceLifetime = null;
        presenceTimer?.Stop(); presenceExpiryTimer?.Stop(); phonePresence = null;
        RenderPresence();
    }

    private void RefreshPresenceLifecycle()
    {
        if (previewMode) return;
        CheckWindowsContactAccess();
        var active = !closed && !closingWithEngine && presenceForeground && AppWindow.IsVisible &&
            AppWindow.Presenter is not OverlappedPresenter { State: OverlappedPresenterState.Minimized } &&
            account.SignedIn && activeTenant.Length > 0 && accountId.Length > 0;
        if (!active)
        {
            presenceLifetime?.Cancel(); presenceLifetime?.Dispose(); presenceLifetime = null;
            presenceTimer?.Stop(); presenceExpiryTimer?.Stop(); phonePresence?.Clear(); RenderPresence();
            return;
        }
        if (phonePresence is null || presenceSession != account.SessionGeneration)
        {
            presenceLifetime?.Cancel(); presenceLifetime?.Dispose(); presenceLifetime = null;
            pullBlockedUntil.Clear();
            phonePresence = new(activeTenant, accountId); presenceSession = account.SessionGeneration;
            RenderPresence();
        }
        if (presenceLifetime is not null) return;
        presenceLifetime = new(); presenceTimer?.Start(); presenceExpiryTimer?.Start();
        _ = RefreshPresenceAsync();
    }

    private async Task RefreshPresenceAsync()
    {
        if (previewMode || presenceLifetime is null || ReferenceEquals(presencePolling, presenceLifetime) ||
            phonePresence is null || !account.SignedIn) return;
        var lifetime = presenceLifetime; var state = phonePresence; var ct = lifetime.Token;
        var tenant = activeTenant; var user = accountId; var session = account.SessionGeneration;
        bool Current() => !closed && !closingWithEngine && !ct.IsCancellationRequested &&
            ReferenceEquals(lifetime, presenceLifetime) && ReferenceEquals(state, phonePresence) &&
            tenant == activeTenant && user == accountId && session == account.SessionGeneration;
        presencePolling = lifetime;
        try
        {
            var next = await account.GetPresenceAsync(tenant, user, ct);
            if (!Current()) return;
            var applied = state.TryApply(next);
            if (teamSnapshot is { } known && known.Revision < state.MinimumTeamRevision)
            {
                // Invalidate immediately, even when a previous directory read
                // is pending or another action delays the next request.
                teamSnapshot = null;
                RenderTeam();
                TeamMessage.Text = "Team wird aktualisiert …";
            }
            else if (applied) RenderPresence();
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (AccountException ex) when (ex.SessionExpired)
        {
            if (!closed && ReferenceEquals(lifetime, presenceLifetime) && tenant == activeTenant && user == accountId && !account.SignedIn)
                ResetSession();
            else if (Current()) { state.Clear(); RenderPresence(); }
        }
        catch { if (Current()) { state.Clear(); RenderPresence(); } }
        finally { if (ReferenceEquals(presencePolling, lifetime)) presencePolling = null; }

        // Favorites need the directory. A slow initial read cannot delay the
        // first mobile offer or prevent the next three-second presence poll.
        if (!Current() || teamSnapshot is not null || operation is not null || ReferenceEquals(directoryPolling, lifetime)) return;
        directoryPolling = lifetime;
        try
        {
            var directory = await account.GetTeamAsync(tenant, user, ct);
            if (!Current() || teamSnapshot is not null || operation is not null) return;
            TryApplyDirectory(state, directory);
        }
        catch (AccountException ex) when (ex.SessionExpired)
        {
            if (!closed && ReferenceEquals(lifetime, presenceLifetime) && tenant == activeTenant && user == accountId && !account.SignedIn)
                ResetSession();
        }
        catch { /* Keep current phone status when the optional directory is unavailable. */ }
        finally { if (ReferenceEquals(directoryPolling, lifetime)) directoryPolling = null; }
    }

    private void RenderFavoriteRows()
    {
        favoriteRows = favorites.Select(f => new FavoriteListItem(f)).ToArray();
        var sections = favoriteGroups.Select((g, i) => new FavoriteGroupSection(g.Id, g.Name,
            favoriteRows.Where(f => f.Favorite.GroupId == g.Id).ToArray(), i > 0, i < favoriteGroups.Count - 1)).ToList();
        sections.Add(new(null, "Ohne Gruppe", favoriteRows.Where(f => f.Favorite.GroupId is null).ToArray(), false, false, favoriteGroups.Count > 0));
        FavoriteSections.ItemsSource = sections;
        FavoriteSections.Visibility = favorites.Count > 0 || favoriteGroups.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        AddFavoriteButton.IsEnabled = favoritesStore is not null;
        AddFavoriteGroupButton.IsEnabled = favoritesStore is not null && favoriteGroups.Count < 50;
        NoFavorites.Visibility = favorites.Count == 0 && favoriteGroups.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        FavoriteOrderHint.Visibility = favoriteGroups.Count > 0 || favorites.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
        RenderPresence();
    }

    private void RenderPresence()
    {
        if (TeamList is null || FavoriteSections is null) return;
        RenderCallPull();
        refreshTransferDialog?.Invoke();
        var current = phonePresence?.Current;
        var allowedOutlook = previewMode || (microsoftOwner == accountId && microsoftCompany == activeTenant && microsoftPolicy is not null);
        var directory = contacts.Concat(allowedOutlook ? outlookContacts : []).ToArray();
        if (TeamList.ItemsSource is TeamListItem[] rows)
            foreach (var row in rows) row.Phone.Update(teamSnapshot?.TenantId == activeTenant && teamSnapshot.SelfUserId == accountId
                ? TeamPresenceResolver.Display(row.Member.Id, current, teamSnapshot, directory, favorites) : PhonePresenceDisplay.Unknown);
        foreach (var row in favoriteRows)
            {
                var member = TeamPresenceResolver.FavoriteMember(row.Favorite, teamSnapshot, activeTenant, accountId);
                // A scoped internal favorite still shows Unknown while its directory is loading.
                var scoped = row.Favorite.Id.StartsWith("team:" + activeTenant + ":", StringComparison.Ordinal);
                row.Phone.Update(member is not null ? TeamPresenceResolver.Display(member.Id, current, teamSnapshot, directory, favorites)
                    : scoped ? PhonePresenceDisplay.Unknown : null);
            }
        TeamPresenceStatus.Text = current is null ? "Telefonstatus unbekannt · keine aktuelle Rückmeldung"
            : "Telefonstatus live · Anrufe über Fonado";
        if (TeamList.SelectedItem is TeamListItem selected)
            TeamDetailPresence.Text = selected.Phone.Text + (selected.Phone.Detail.Length == 0 ? "" : " · " + selected.Phone.Detail);
    }

    private void PreviewPresenceClicked(object sender, RoutedEventArgs e)
    {
#if FONADO_DESIGN_PREVIEW
        if (previewMode) SetPresencePreview(withPull: true);
#endif
    }
}
