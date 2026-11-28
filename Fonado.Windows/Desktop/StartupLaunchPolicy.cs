namespace Fonado.Windows.Desktop;

// Manual launches open the app. Only an identified Windows startup activation
// applies the saved background preference, and only with a working tray.
public static class StartupLaunchPolicy
{
    public static bool IsAutomaticStartup(IEnumerable<string> arguments, bool packagedStartup = false)
        => packagedStartup || arguments.Contains("--startup", StringComparer.Ordinal);

    public static bool ShouldStartHidden(bool automaticStartup, bool startMinimized, bool trayAvailable)
        => automaticStartup && startMinimized && trayAvailable;

    public static bool ShouldOpenExistingWindow(bool automaticStartup) => !automaticStartup;
}
