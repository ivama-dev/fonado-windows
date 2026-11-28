using Fonado.Windows.Desktop;
using Microsoft.UI.Dispatching;

namespace Fonado.Windows;

public sealed partial class MainWindow
{
    // RunAsync records transport/timeout failures here. Other setup failures
    // need the visible account view rather than an endless background retry.
    private bool startupTransientFailure;
    private DispatcherQueueTimer? startupRecoveryTimer;
    private bool startupRecoveryActive;
    private bool startupRecoveryBusy;

    private void ConfigureStartupRecovery(bool startedHidden)
    {
        StopStartupRecovery();
        if (!startedHidden || closed || closingWithEngine || StartupRecoveryPolicy.IsReady(configuration is not null, engine is not null)) return;
        if (!account.SignedIn || startupRequiresCompanySelection || !startupTransientFailure)
        {
            ShowMain();
            return;
        }

        startupRecoveryActive = true;
        startupRecoveryTimer = DispatcherQueue.CreateTimer();
        startupRecoveryTimer.Interval = TimeSpan.FromSeconds(30);
        startupRecoveryTimer.Tick += StartupRecoveryTick;
        startupRecoveryTimer.Start();
    }

    private void StartupRecoveryTick(DispatcherQueueTimer sender, object args)
        => TryScheduleStartupRecovery();

    // The network-change handler calls this before the normal registered-SIP
    // refresh. Returning true means this startup recovery owns the event.
    private bool TryScheduleStartupRecovery()
    {
        if (!startupRecoveryActive) return false;
        if (closed || closingWithEngine || StartupRecoveryPolicy.IsReady(configuration is not null, engine is not null))
        {
            StopStartupRecovery();
            return false;
        }
        if (!account.SignedIn || startupRequiresCompanySelection)
        {
            StopStartupRecovery();
            ShowMain();
            return false;
        }
        // All entry points run on the UI dispatcher. Do not overlap an existing
        // account operation, call action or another retry; the timer will wait.
        if (startupRecoveryBusy || operation is not null || snapshot.InCall) return true;
        if (!startupTransientFailure)
        {
            StopStartupRecovery();
            ShowMain();
            return false;
        }
        startupRecoveryBusy = true;
        _ = RecoverStartupAccountAsync();
        return true;
    }

    private async Task RecoverStartupAccountAsync()
    {
        try
        {
            // Provisioning can already have assigned configuration before a
            // later transport failure. Resume SIP setup directly in that case;
            // LoadAccountAsync may otherwise return without creating an engine.
            await RunAsync(ct => StartupRecoveryPolicy.RestoreOrConnectAsync(
                configuration is not null,
                () => LoadAccountAsync(ct),
                () => ConnectSipAsync(ct)));
        }
        catch
        {
            // RunAsync normally handles service errors. A UI/lifetime failure
            // must also stop this fire-and-forget operation cleanly.
            StopStartupRecovery();
            if (!closed && !closingWithEngine) ShowMain();
            return;
        }
        finally { startupRecoveryBusy = false; }

        if (!startupRecoveryActive) return;
        if (closed || closingWithEngine || StartupRecoveryPolicy.IsReady(configuration is not null, engine is not null))
        {
            StopStartupRecovery();
            return;
        }
        if (!account.SignedIn || startupRequiresCompanySelection || !startupTransientFailure)
        {
            StopStartupRecovery();
            ShowMain();
        }
    }

    private void StopStartupRecovery()
    {
        startupRecoveryActive = false;
        if (startupRecoveryTimer is null) return;
        startupRecoveryTimer.Stop();
        startupRecoveryTimer.Tick -= StartupRecoveryTick;
        startupRecoveryTimer = null;
    }
}
