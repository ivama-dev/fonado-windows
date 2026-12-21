using Fonado.Windows.Desktop;
using Fonado.Windows.Telephony;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Rectangle = Microsoft.UI.Xaml.Shapes.Rectangle;
using Windows.Networking.Connectivity;

namespace Fonado.Windows;

public sealed partial class MainWindow
{
    private TrayHost? tray;
    private MiniCallWindow? miniCall;
    private bool miniDismissed;
    private DispatcherQueueTimer? activityTimer;
    private bool activityBusy;
    private DateTimeOffset lastTrayActivity;
    private string durationText = "";
    private bool reconnectAfterCall;
    private bool quitDialogOpen { get; set { field = value; RenderCallPull(); } }
    private bool manualDoNotDisturb;
    private readonly double[] activityLevels = new double[5];
    private string activityCallId = "";
    private DesktopSettings desktopSettings = new();
    private DesktopSettingsStore? desktopSettingsStore;
    private bool applyingDesktopSettings;
    private bool backgroundHintShown;
    private DispatcherQueueTimer? shellRecoveryTimer;

    private void InitializeDesktop()
    {
        InitializeDesktopSettings();
        Closed += (_, _) =>
        {
            NetworkInformation.NetworkStatusChanged -= NetworkStatusChanged;
            StopStartupRecovery();
            activityTimer?.Stop(); availabilityTimer?.Stop(); shellRecoveryTimer?.Stop(); tray?.Dispose(); miniCall?.DisposeWindow(); quickAccess?.DisposeWindow();
        };
        if (previewMode) return;
        try
        {
            tray = new(Path.Combine(AppContext.BaseDirectory, "Assets", "Fonado.Tray.ico"), WinRT.Interop.WindowNative.GetWindowHandle(this));
            tray.Command += DesktopCommand;
            // TrayHost already runs on this UI thread. Open within the shell's user
            // activation callback, before Explorer takes back foreground focus.
            tray.QuickAccessRequested += ToggleQuickAccess;
            tray.MenuOpening += () => quickAccess?.Hide();
            tray.Resumed += ScheduleRegistrationRefresh;
            tray.Unavailable += () => DispatcherQueue.TryEnqueue(() => { ShowMain(); ShowNotice("Das Symbol im Infobereich ist nicht verfügbar. Fonado bleibt im Fenster geöffnet."); });
            shellRecoveryTimer = DispatcherQueue.CreateTimer(); shellRecoveryTimer.Interval = TimeSpan.FromSeconds(1);
            shellRecoveryTimer.Tick += (_, _) => { shellRecoveryTimer.Stop(); if (!closed) tray?.RefreshTaskbar(true); };
            tray.ShellRestarted += () => shellRecoveryTimer.Start();
        }
        catch { ShowNotice("Das Symbol im Infobereich konnte nicht eingerichtet werden. Fonado bleibt im Fenster geöffnet."); }
        UpdateShellStatus();
        ((FrameworkElement)Content).Loaded += (_, _) => tray?.RefreshTaskbar(true);
        AppWindow.Closing += (ownerWindow, e) =>
        {
            if (closingWithEngine) return;
            e.Cancel = true;
            if (tray?.Available == true) HideInTray();
            else _ = QuitAsync();
        };
        AppWindow.Changed += (_, e) =>
        {
            if (e.DidPresenterChange || e.DidVisibilityChange || e.DidSizeChange)
            {
                var minimized = AppWindow.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Minimized };
                if (TrayPresentation.ShouldHideOnMinimize(desktopSettings.MinimizeToTray, tray?.Available == true, AppWindow.IsVisible, minimized,
                    modalOpen || audioDialogOpen || quitDialogOpen, closingWithEngine)) HideInTray();
                if (AppWindow.IsVisible && !minimized) miniCall?.AppWindow.Hide();
                else ShowMiniCall(false);
                if (AppWindow.IsVisible && !minimized) tray?.RefreshTaskbar(true);
                RefreshActivityCadence();
                RefreshPresenceLifecycle();
            }
        };
        NetworkInformation.NetworkStatusChanged += NetworkStatusChanged;
        activityTimer = DispatcherQueue.CreateTimer(); activityTimer.Interval = TimeSpan.FromMilliseconds(80);
        activityTimer.Tick += ActivityTick;
    }
    public void ShowMain()
    {
        if (closed) return;
        quickAccess?.Hide();
        if (AppWindow.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Minimized } presenter) presenter.Restore();
        PrepareWindowForShow();
        AppWindow.Show(); Activate(); miniCall?.AppWindow.Hide();
        tray?.RefreshTaskbar(true);
    }
    private void HideInTray()
    {
        if (tray?.Available != true || closed || closingWithEngine) return;
        if (modalOpen || audioDialogOpen || quitDialogOpen) { ShowMain(); return; }
        AppWindow.Hide(); ShowMiniCall(false); RefreshActivityCadence(); RefreshPresenceLifecycle();
        if (!backgroundHintShown) { backgroundHintShown = true; tray.ShowBackgroundHint(); }
    }
    private void InitializeDesktopSettings()
    {
        try
        {
            var store = new DesktopSettingsStore(previewMode ? Path.Combine(AppContext.BaseDirectory, "qa", "desktop") : UserDataDirectory);
            desktopSettings = store.Load(); desktopSettingsStore = store;
        }
        catch { desktopSettings = new(MinimizeToTray: false, StartWithWindows: false, StartMinimized: false, StartupInitialized: true); ShowNotice("Die Fenstereinstellung konnte nicht geladen werden. Fonado bleibt beim Minimieren in der Taskleiste.", InfoBarSeverity.Informational); }
        applyingDesktopSettings = true;
        MinimizeToTraySwitch.IsOn = desktopSettings.MinimizeToTray;
        MinimizeToTraySwitch.IsEnabled = desktopSettingsStore is not null;
        applyingDesktopSettings = false;
        UpdateTraySummary();
        InitializeContentZoom();
        UpdateShellStatus();
    }
    private void HideInTrayClicked(object sender, RoutedEventArgs e)
    {
        if (tray?.Available == true) HideInTray();
        else ShowNotice("Das Symbol im Infobereich ist gerade nicht verfügbar. Fonado bleibt im Fenster erreichbar.", InfoBarSeverity.Informational);
    }
    private void TrayMenuClicked(object sender, RoutedEventArgs e)
    {
        if (tray?.Available == true) tray.ShowMenu();
        else ShowNotice(previewMode ? "Die Designvorschau zeigt das Fensterlayout. Das echte Schnellmenü ist in der regulären App verfügbar." : "Das Symbol im Infobereich ist gerade nicht verfügbar.", InfoBarSeverity.Informational);
    }
    private void MinimizeToTrayToggled(object sender, RoutedEventArgs e)
    {
        if (applyingDesktopSettings || desktopSettingsStore is null) return;
        var next = desktopSettings with { MinimizeToTray = MinimizeToTraySwitch.IsOn };
        try { desktopSettingsStore.Save(next); desktopSettings = next; }
        catch
        {
            applyingDesktopSettings = true; MinimizeToTraySwitch.IsOn = desktopSettings.MinimizeToTray; applyingDesktopSettings = false;
            ShowNotice("Die Fenstereinstellung konnte nicht gespeichert werden. Die bisherige Auswahl bleibt aktiv.");
        }
        UpdateTraySummary();
    }
    private void UpdateTraySummary() => TraySummary.Text = desktopSettings.MinimizeToTray
        ? "Beim Minimieren im Infobereich" : "Beim Minimieren in der Taskleiste";
    private void UpdateShellStatus()
    {
        if (closed || TrayStatusLabel is null) return;
        var state = DisplaySnapshot;
        var shown = TrayPresentation.From(state, Status.Text, durationText, CompanyName.Text, ExtensionLabel.Text, ProfileName.Text);
        TrayStatusLabel.Text = shown.Status;
        tray?.Update(state, Status.Text, durationText, CompanyName.Text, ExtensionLabel.Text, ProfileName.Text, callActionPending, engine is not null);
        UpdateQuickAccess();
    }
    private void ShowMiniCall(bool explicitRequest)
    {
        if (!snapshot.InCall || (miniDismissed && !explicitRequest) || quickAccess?.AppWindow.IsVisible == true) return;
        if (miniCall is null)
        {
            miniCall = new(DesktopCommand); miniCall.Dismissed += () => { miniDismissed = true; RefreshActivityCadence(); };
        }
        miniDismissed = false; miniCall.Update(DisplaySnapshot, callActionPending); miniCall.SetActivity(durationText, activityLevels); miniCall.ShowWithoutFocus(); RefreshActivityCadence();
    }
    private void UpdateDesktop(bool wasInCall)
    {
        miniCall?.Update(DisplaySnapshot, callActionPending);
        if (snapshot.CallId != activityCallId) { activityCallId = snapshot.CallId; Array.Clear(activityLevels); durationText = ""; CallDuration.Text = ""; }
        if (snapshot.InCall && !wasInCall)
        {
            miniDismissed = false; durationText = ""; CallDuration.Text = ""; activityTimer?.Start();
            // Teams can cover an unminimized main window. Surface silent calls without stealing focus.
            if ((snapshot.VisualOnly && !presenceForeground) || !AppWindow.IsVisible ||
                AppWindow.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Minimized }) ShowMiniCall(false);
            if (snapshot.Incoming) TrayHost.RequestAttention(WinRT.Interop.WindowNative.GetWindowHandle(this));
        }
        else if (!snapshot.InCall && wasInCall)
        {
            activityTimer?.Stop(); miniCall?.AppWindow.Hide(); miniDismissed = false; durationText = "";
            if (reconnectAfterCall) { reconnectAfterCall = false; ScheduleRegistrationRefresh(); }
            if (refreshAccountAfterCall) { refreshAccountAfterCall = false; _ = RunAsync(LoadAccountAsync); }
        }
        UpdateShellStatus();
    }
    private void RefreshActivityCadence()
    {
        if (activityTimer is null) return;
        var mainVisible = AppWindow.IsVisible && AppWindow.Presenter is not OverlappedPresenter { State: OverlappedPresenterState.Minimized } && CallPanel.Visibility == Visibility.Visible;
        activityTimer.Interval = TimeSpan.FromMilliseconds(mainVisible || miniCall?.AppWindow.IsVisible == true || quickAccess?.AppWindow.IsVisible == true ? 40 : 1000);
    }
    private async void ActivityTick(DispatcherQueueTimer sender, object args)
    {
        if (activityBusy || !snapshot.InCall || engine is not { } current) return;
        activityBusy = true;
        try
        {
            var activity = await current.GetActivityAsync();
            if (closed || !ReferenceEquals(current, engine) || !snapshot.InCall || activity.CallId != snapshot.CallId) return;
            var seconds = activity.ConnectedAt is { } at ? Math.Max(0, (DateTimeOffset.UtcNow - at).TotalSeconds) : 0;
            durationText = activity.ConnectedAt is null ? "" : TimeSpan.FromSeconds(seconds).ToString(seconds >= 3600 ? @"h\:mm\:ss" : @"m\:ss");
            if (snapshot.Active) { Array.Copy(activityLevels, 1, activityLevels, 0, 4); activityLevels[4] = activity.Level; } else Array.Clear(activityLevels);
            CallDuration.Text = durationText;
            if (miniCall?.AppWindow.IsVisible == true) miniCall.SetActivity(durationText, activityLevels);
            quickAccess?.SetActivity(durationText, activityLevels);
            for (var i = 0; i < 5; i++) ((Rectangle)CallWave.Children[i]).Height = 4 + 20 * activityLevels[i];
            if ((DateTimeOffset.UtcNow - lastTrayActivity).TotalSeconds >= 1) { lastTrayActivity = DateTimeOffset.UtcNow; UpdateShellStatus(); }
        }
        catch { /* A queued read can be cancelled by logout or shutdown. */ }
        finally { activityBusy = false; }
    }
    private async void DesktopCommand(int command)
    {
        switch (command)
        {
            case 1: ShowMain(); if (snapshot.InCall) DesktopNavigation.SelectedItem = ConversationTab; break;
            case 2: ShowMiniCall(true); break;
            case 3: await PhoneActionAsync(e => e.AnswerAsync()); break;
            case 4: await PhoneActionAsync(e => e.MuteAsync(!snapshot.Muted)); break;
            case 5: await PhoneActionAsync(e => e.HoldAsync(!snapshot.Held)); break;
            case 6: await PhoneActionAsync(e => e.HangUpAsync()); break;
            case 7: await SetLocalDndAsync(!snapshot.DoNotDisturb); break;
            case 8: await QuitAsync(); break;
            case 9: ShowMain(); DesktopNavigation.SelectedItem = DialpadTab; break;
            case 10: ShowMain(); DesktopNavigation.SelectedItem = ConversationTab; TransferClicked(this, new RoutedEventArgs()); break;
            case 11: await PhoneActionAsync(e => e.CompleteTransferAsync()); break;
            case 12: await PhoneActionAsync(e => e.ReturnToOriginalAsync()); break;
            case 13: ShowMain(); DesktopNavigation.SelectedItem = FavoritesTab; break;
            case 14: ShowMain(); DesktopNavigation.SelectedItem = RecentsTab; break;
            case 15: ShowMain(); AudioClicked(this, new RoutedEventArgs()); break;
            case 16: ShowMain(); ManageProfilesClicked(this, new RoutedEventArgs()); break;
            case 17: ShowMain(); if (!snapshot.InCall) ReconnectClicked(this, new RoutedEventArgs()); break;
            case 18: HideInTray(); break;
            case 19: ShowQuickAccess(); break;
            case 20: ShowMain(); DesktopNavigation.SelectedItem = DesktopNavigation.MenuItems.OfType<NavigationViewItem>().First(item => item.Tag as string == "team"); break;
        }
    }
    private void NetworkStatusChanged(object sender) => DispatcherQueue.TryEnqueue(ScheduleRegistrationRefresh);
    private void ScheduleRegistrationRefresh()
    {
        if (TryScheduleStartupRecovery()) return;
        if (closed || closingWithEngine || engine is null || configuration is null) return;
        if (snapshot.InCall) { reconnectAfterCall = true; return; }
        _ = RefreshRegistrationSafelyAsync();
    }
    private async Task RefreshRegistrationSafelyAsync()
    {
        try { if (engine is { } current) await current.RefreshRegistrationAsync(); }
        catch { if (!closed) ShowNotice("Telefonie konnte nach dem Netzwechsel nicht erneut verbunden werden. Bitte erneut verbinden."); }
    }
    private async Task SetLocalDndAsync(bool value)
    {
        if (engine is null) { ShowNotice("Bitte verbinde zuerst deine Nebenstelle.", InfoBarSeverity.Informational); return; }
        manualDoNotDisturb = value;
        var companyDnd = availability?.Company.RoutingEnabled == true && availability.Effective.Presence?.State == "do_not_disturb";
        await PhoneActionAsync(e => e.SetDoNotDisturbAsync(value || companyDnd));
        if (!value && companyDnd) ShowNotice("In deiner Firmenverfügbarkeit ist „Nicht stören“ aktiv. Du kannst den Status unter Team → Meine Verfügbarkeit ändern.", InfoBarSeverity.Informational);
    }
    private async void DndClicked(object sender, RoutedEventArgs e) => await SetLocalDndAsync(!snapshot.DoNotDisturb);
    private async void QuitClicked(object sender, RoutedEventArgs e) => await QuitAsync();
    private async Task QuitAsync()
    {
        if (closingWithEngine || quitDialogOpen) return;
        if (audioDialogOpen || modalOpen) { ShowMain(); return; }
        if (snapshot.InCall)
        {
            quitDialogOpen = true; ShowMain();
            try
            {
                var dialog = new ContentDialog { XamlRoot = ((FrameworkElement)Content).XamlRoot, RequestedTheme = ElementTheme.Light, Title = "Gespräch beenden und Fonado schließen?",
                    Content = "Dein laufendes Gespräch wird beendet. Danach bist du auf diesem PC nicht mehr erreichbar.", PrimaryButtonText = "Beenden", CloseButtonText = "Weiter telefonieren" };
                if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;
            }
            finally { quitDialogOpen = false; }
        }
        closingWithEngine = true; StopPresence(); StopFavoriteSync(); StopHistorySync(); operation?.Cancel(); Actions.IsEnabled = false; activityTimer?.Stop(); availabilityTimer?.Stop();
        try { await StopSipAsync().WaitAsync(TimeSpan.FromSeconds(10)); } catch { }
        Close();
    }
}
