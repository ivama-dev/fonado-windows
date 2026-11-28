using Microsoft.UI.Xaml;
using Microsoft.Windows.AppLifecycle;
using Fonado.Windows.Desktop;

namespace Fonado.Windows;

public partial class App : Application
{
    private MainWindow? window;

    public App() => InitializeComponent();

    protected override async void OnLaunched(LaunchActivatedEventArgs args)
    {
#if !FONADO_DESIGN_PREVIEW
        // Get packaged activation data only once; reuse it for redirection.
        var activation = AppInstance.GetCurrent().GetActivatedEventArgs();
        var automaticStartup = StartupLaunchPolicy.IsAutomaticStartup(
            Environment.GetCommandLineArgs().Skip(1), activation.Kind == ExtendedActivationKind.StartupTask);
        var instance = AppInstance.FindOrRegisterForKey(ExistingInstallation.SingleInstanceKey);
        if (!instance.IsCurrent)
        {
            // A login startup must not reveal an already-running background instance.
            if (StartupLaunchPolicy.ShouldOpenExistingWindow(automaticStartup))
                await instance.RedirectActivationToAsync(activation);
            Exit(); return;
        }
        instance.Activated += (_, activationArgs) =>
        {
            if (StartupLaunchPolicy.ShouldOpenExistingWindow(activationArgs.Kind == ExtendedActivationKind.StartupTask))
                window?.DispatcherQueue.TryEnqueue(() => window?.ShowMain());
        };
#else
        var automaticStartup = false;
#endif
        window = new MainWindow();
        await window.StartAsync(automaticStartup);
    }
}
