using Fonado.Windows.Desktop;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Fonado.Windows;

public sealed partial class MainWindow
{
    private WindowsStartupRegistration? startupRegistration;
    private StartupRegistrationState startupRegistrationState = new(false, false, false, "Windows-Autostart wird geprüft …");
    private bool applyingStartupSettings;
    private bool changingWindowsStartup;

    public async Task StartAsync(bool automaticStartup)
    {
        var startHidden = !previewMode && StartupLaunchPolicy.ShouldStartHidden(
            automaticStartup, desktopSettings.StartMinimized, tray?.Available == true);
        // Never activate first and then hide: the login startup should not flash
        // or take focus. The tray is already available before this decision.
        if (!startHidden) ShowMain();
        await InitializeWindowsStartupAsync();
        // A never-shown window does not reliably receive Content.Loaded.
        // Both paths share the same task so foreground activation cannot race it.
        await RestoreStartupSessionAsync();
        ConfigureStartupRecovery(startHidden);
        if (startHidden && !closed && (!account.SignedIn || startupRequiresCompanySelection)) ShowMain();
    }

    private async Task InitializeWindowsStartupAsync()
    {
        if (previewMode)
        {
            StartupSummary.Text = "Automatisch im Hintergrund";
            StartWithWindowsSwitch.IsOn = StartMinimizedSwitch.IsOn = true;
            WindowsStartupStatus.Text = "Designvorschau – der Windows-Autostart wird nicht geändert.";
            return;
        }
        try
        {
            startupRegistration = new WindowsStartupRegistration();
            startupRegistrationState = desktopSettingsStore is not null && !desktopSettings.StartupInitialized
                ? await startupRegistration.InitializeAsync(desktopSettings.StartWithWindows)
                : await startupRegistration.ReadAsync();
            if (desktopSettingsStore is not null && startupRegistrationState.CanChange)
                SaveStartupSettings(desktopSettings with { StartWithWindows = startupRegistrationState.Enabled, StartupInitialized = true });
        }
        catch
        {
            startupRegistrationState = new(false, false, true,
                "Die Windows-Autostart-Einstellung konnte nicht geladen werden. Bitte prüfe die Windows-Autostart-Einstellungen.");
        }
        ApplyStartupSettingsToUi();
    }

    private void ApplyStartupSettingsToUi()
    {
        if (closed) return;
        applyingStartupSettings = true;
        try
        {
            StartWithWindowsSwitch.IsOn = startupRegistrationState.Enabled;
            StartWithWindowsSwitch.IsEnabled = desktopSettingsStore is not null && startupRegistrationState.CanChange && !changingWindowsStartup;
            StartupSummary.Text = startupRegistrationState.RequiresWindowsSettings ? "Windows-Einstellungen prüfen"
                : !startupRegistrationState.Enabled ? "Aus"
                : desktopSettings.StartMinimized ? "Automatisch im Hintergrund" : "Automatisch mit geöffnetem Fenster";
            StartupDetails.Visibility = startupRegistrationState.RequiresWindowsSettings ||
                (startupRegistration is { IsPackaged: false } && startupRegistrationState.Enabled) ? Visibility.Visible : Visibility.Collapsed;
            WindowsStartupStatus.Text = startupRegistrationState.Message;
            WindowsStartupSettingsLink.Visibility = startupRegistrationState.RequiresWindowsSettings ? Visibility.Visible : Visibility.Collapsed;
            StartMinimizedSwitch.IsOn = desktopSettings.StartMinimized;
            StartMinimizedSwitch.IsEnabled = desktopSettingsStore is not null;
        }
        finally { applyingStartupSettings = false; }
    }

    private bool SaveStartupSettings(DesktopSettings next)
    {
        try
        {
            if (desktopSettingsStore is null) throw new InvalidOperationException();
            desktopSettingsStore.Save(next);
            desktopSettings = next;
            return true;
        }
        catch
        {
            ShowNotice("Die Starteinstellung konnte nicht gespeichert werden. Die bisherige Auswahl bleibt erhalten.", InfoBarSeverity.Informational);
            return false;
        }
    }

    private async void StartWithWindowsToggled(object sender, RoutedEventArgs e)
    {
        if (applyingStartupSettings || changingWindowsStartup || previewMode || startupRegistration is null || desktopSettingsStore is null) return;
        var requested = StartWithWindowsSwitch.IsOn;
        // Persist an explicit opt-out before touching Windows. A failed write
        // must not cause the next first-run initialization to re-enable it.
        if (!SaveStartupSettings(desktopSettings with { StartWithWindows = requested, StartupInitialized = true }))
        {
            ApplyStartupSettingsToUi();
            return;
        }
        changingWindowsStartup = true;
        StartWithWindowsSwitch.IsEnabled = false;
        try
        {
            startupRegistrationState = await startupRegistration.SetEnabledAsync(requested);
            SaveStartupSettings(desktopSettings with { StartWithWindows = startupRegistrationState.Enabled });
        }
        catch
        {
            startupRegistrationState = new(false, false, true,
                "Der Windows-Autostart konnte nicht geändert werden. Bitte prüfe die Windows-Autostart-Einstellungen.");
        }
        finally
        {
            changingWindowsStartup = false;
            ApplyStartupSettingsToUi();
        }
    }

    private void StartMinimizedToggled(object sender, RoutedEventArgs e)
    {
        if (applyingStartupSettings || previewMode || desktopSettingsStore is null) return;
        SaveStartupSettings(desktopSettings with { StartMinimized = StartMinimizedSwitch.IsOn });
        ApplyStartupSettingsToUi();
    }
}
