using Fonado.Windows.Accounts;
using Fonado.Windows.Desktop;
using Fonado.Windows.Telephony;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Fonado.Windows;

public sealed partial class MainWindow
{
    private QuickAccessWindow? quickAccess;
    private CancellationTokenSource? quickDirectoryRequest;
    private TeamSnapshot? quickTeam;
    private QuickAccessState QuickAccessSnapshot => new(DisplaySnapshot,
        snapshot.Registered ? previewMode ? "Verbunden · Designvorschau" : "Verbunden" : snapshot.InCall ? "Telefonie nicht registriert" : Status.Text,
        CompanyName.Text, ExtensionLabel.Text,
        ProfileName.Text, $"{accountId}:{activeTenant}:{account.SessionGeneration}", engine is not null || previewMode,
        callActionPending || operation is not null || closed || closingWithEngine || modalOpen || audioDialogOpen || quitDialogOpen,
        availability is not null && ProfileContextCurrent(CaptureProfileContext()), CanOpenProfiles);

    private bool quickInCall;
    private void UpdateQuickAccess()
    {
        if (quickAccess is null) return;
        var ended = quickInCall && !snapshot.InCall;
        quickInCall = snapshot.InCall;
        quickAccess.Update(QuickAccessSnapshot);
        if (ended && quickAccess.AppWindow.IsVisible) _ = RefreshQuickTeamAsync();
    }

    private QuickDialScope QuickScope()
    {
        var ready = !closed && !closingWithEngine && (previewMode || account.SignedIn && configuration is not null);
        return new(ready ? activeTenant : "", ready ? accountId : "", account.SessionGeneration,
            addressBookEpoch, addressBookDirectory?.PolicyVersion ?? 0,
            ready && addressBookDirectory?.CanSearch == true &&
            AddressBookContextIsCurrent(addressBookEpoch, addressBookOwner, addressBookTenant));
    }

    private QuickDialTarget[] QuickMatches(string text, AddressBookContact[] directory)
    {
        var scope = QuickScope();
        if (scope.Owner.Length == 0 || scope.Tenant.Length == 0) return [];
        var outlook = previewMode || microsoftOwner == scope.Owner && microsoftCompany == scope.Tenant && microsoftPolicy is not null;
        var team = previewMode || ReferenceEquals(quickTeam, teamSnapshot) ? teamSnapshot : null;
        return QuickDialDirectory.Search(text, scope.Tenant, scope.Owner, team, contacts,
            outlook ? outlookContacts : [], favorites.Select(f => new ContactRow(f.Id, f.Name, f.Number, "Favorit")),
            scope.CanSearch ? directory : []);
    }

    // Main-window presence polling is suspended in the tray. Check the directory
    // on open so an old extension is not suggested after a reassignment.
    private async Task RefreshQuickTeamAsync()
    {
        if (previewMode || snapshot.InCall || phonePresence is not { } state || !CurrentDirectoryScope(state)) return;
        var tenant = activeTenant; var owner = accountId;
        using var request = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        quickDirectoryRequest?.Cancel();
        quickDirectoryRequest = request;
        try
        {
            var fresh = await account.GetTeamAsync(tenant, owner, request.Token);
            if (request.IsCancellationRequested || quickAccess?.AppWindow.IsVisible != true ||
                !ReferenceEquals(quickDirectoryRequest, request) || !CurrentDirectoryScope(state)) return;
            if (teamSnapshot is not null && fresh.Revision == teamSnapshot.Revision && state.TryAcceptDirectory(fresh))
                quickTeam = teamSnapshot;
            else if (TryApplyDirectory(state, fresh)) quickTeam = fresh;
            quickAccess.RefreshSearch();
        }
        catch (AccountException ex) when (ex.SessionExpired)
        {
            if (!closed && ReferenceEquals(state, phonePresence) && !account.SignedIn) ResetSession();
        }
        catch (Exception) { /* Direct dialing and other contact sources stay available. */ }
        finally { if (ReferenceEquals(quickDirectoryRequest, request)) quickDirectoryRequest = null; }
    }

    private void ToggleQuickAccess()
    {
        if (quickAccess?.AppWindow.IsVisible == true) { quickAccess.Hide(); return; }
        if (quickAccess?.WasJustDismissed == true) return;
        ShowQuickAccess();
    }

    private void ShowQuickAccess()
    {
        if (closed || closingWithEngine) return;
        if (modalOpen || audioDialogOpen || quitDialogOpen) { ShowMain(); return; }
        if (quickAccess is null)
        {
            var search = new QuickDialSearch(QuickScope, QuickMatches,
                (tenant, query, ct) => addressBookApi.SearchAddressBookAsync(tenant, query, ct),
                AddressBookSessionExpired);
            quickAccess = new(QuickAccessCommand, QuickDialAsync, anchor => ProfilesClicked(anchor, new RoutedEventArgs()), search);
            quickAccess.VisibilityUpdated += () =>
            {
                RefreshActivityCadence();
                if (quickAccess.AppWindow.IsVisible) miniCall?.AppWindow.Hide();
                else
                {
                    quickDirectoryRequest?.Cancel();
                    quickTeam = null;
                    if (!AppWindow.IsVisible) ShowMiniCall(false);
                }
            };
        }
        CheckWindowsContactAccess();
        UpdateQuickAccess();
        quickAccess.SetActivity(durationText, activityLevels);
        quickAccess.Show(tray?.GetIconArea(), AppWindow.Id);
        _ = SyncFavoritesAsync();
        _ = RefreshQuickTeamAsync();
        _ = RefreshQuickProfilesAsync();
    }

    private async Task RefreshQuickProfilesAsync()
    {
        if (!CanOpenProfiles) return;
        var context = CaptureProfileContext(); profileBusy = true; RenderProfileButton();
        try { await ReadProfilesAsync(context); }
        catch (OperationCanceledException) when (!ProfileContextCurrent(context)) { }
        catch (Exception error) { if (ProfileScopeCurrent(context)) ShowNotice(ProfileError(error, context)); }
        finally { profileBusy = false; RenderProfileButton(); }
    }

    private async Task<bool> QuickDialAsync(string value)
    {
        if (!QuickAccessSnapshot.CanDial(value) || DialNumber.Normalize(value) is not { } number) return false;
#if FONADO_DESIGN_PREVIEW
        if (previewMode)
        {
            UpdatePhone(snapshot with { InCall = true, Active = true, Peer = number, CallId = Guid.NewGuid().ToString(), Status = "Gespräch · Designvorschau" });
            return true;
        }
#endif
        Number.Text = number;
        await PhoneActionAsync(phone => phone.DialAsync(number));
        return snapshot.InCall;
    }

    private void QuickAccessCommand(int command)
    {
        var state = QuickAccessSnapshot;
        if (command == 3 && !state.CanAnswer || command == 4 && !state.CanMute || command == 5 && !state.CanHold ||
            command == 6 && !state.CanEnd || command == 7 && (!state.CanPhone || state.Busy)) return;
#if FONADO_DESIGN_PREVIEW
        if (previewMode)
        {
            if (command == 3) { UpdatePhone(snapshot with { Incoming = false, Active = true, Status = "Gespräch · Designvorschau" }); return; }
            if (command == 7) { UpdatePhone(snapshot with { DoNotDisturb = !snapshot.DoNotDisturb }); return; }
            if (command == 6) { UpdatePhone(new(true, false, false, false, "Verbunden · Designvorschau", "")); return; }
            if (command is 4 or 5) { PreviewMiniCommand(command); return; }
        }
#endif
        DesktopCommand(command);
    }

    private void QuickAccessClicked(object sender, RoutedEventArgs e) => ShowQuickAccess();
    private void PreviewQuickClicked(object sender, RoutedEventArgs e)
    {
#if FONADO_DESIGN_PREVIEW
        var mode = (sender as FrameworkElement)?.Tag as string;
        CompanyName.Text = "Beispielfirma · Designvorschau"; ExtensionLabel.Text = "Deine Nebenstelle: 100";
        UpdatePhone(new(true, mode != "ready", mode == "incoming", false,
            mode == "incoming" ? "Eingehender Anruf · Designvorschau" : mode == "call" ? "Gespräch · Designvorschau" : "Verbunden · Designvorschau",
            mode == "ready" ? "" : "Alex Beispiel", Active: mode == "call", CallId: mode == "ready" ? "" : "preview-quick-call"));
        ShowQuickAccess();
#endif
    }
}
