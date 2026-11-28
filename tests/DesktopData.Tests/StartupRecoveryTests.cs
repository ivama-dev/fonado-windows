using Fonado.Windows.Desktop;

internal static class StartupRecoveryTests
{
    public static async Task Run(Action<bool, string> check)
    {
        check(StartupRecoveryPolicy.IsReady(true, true), "Configured startup with a telephone engine must be ready");
        check(!StartupRecoveryPolicy.IsReady(false, false), "Empty startup state must not be ready");
        check(!StartupRecoveryPolicy.IsReady(true, false), "A partially provisioned configuration without an engine must not be ready");
        check(!StartupRecoveryPolicy.IsReady(false, true), "An engine without account configuration must not be ready");

        var hasConfiguration = false;
        var hasEngine = false;
        var restoreCalls = 0;
        var connectCalls = 0;
        var interruptedProvisioning = new OperationCanceledException("Synthetic interruption after configuration was assigned");
        Task RestorePartialAccount()
        {
            restoreCalls++;
            hasConfiguration = true;
            return Task.FromException(interruptedProvisioning);
        }
        Task ConnectEngine()
        {
            connectCalls++;
            hasEngine = true;
            return Task.CompletedTask;
        }

        Exception? observed = null;
        try { await StartupRecoveryPolicy.RestoreOrConnectAsync(hasConfiguration, RestorePartialAccount, ConnectEngine); }
        catch (OperationCanceledException ex) { observed = ex; }
        check(ReferenceEquals(observed, interruptedProvisioning), "Interrupted account restoration must remain observable");
        check(hasConfiguration && !hasEngine && !StartupRecoveryPolicy.IsReady(hasConfiguration, hasEngine),
            "Configuration assigned before interruption must not incorrectly stop background recovery");

        await StartupRecoveryPolicy.RestoreOrConnectAsync(hasConfiguration, RestorePartialAccount, ConnectEngine);
        check(restoreCalls == 1 && connectCalls == 1, "Recovery with an existing configuration must connect the engine instead of re-entering account restore");
        check(StartupRecoveryPolicy.IsReady(hasConfiguration, hasEngine), "Retry after partial provisioning must reach a ready telephone engine");

        var freshRestoreCalls = 0;
        var unwantedConnectCalls = 0;
        await StartupRecoveryPolicy.RestoreOrConnectAsync(false,
            () => { freshRestoreCalls++; return Task.CompletedTask; },
            () => { unwantedConnectCalls++; return Task.CompletedTask; });
        check(freshRestoreCalls == 1 && unwantedConnectCalls == 0, "A startup without configuration must restore the account first");

        var restoreFailure = new IOException("Synthetic account restoration failure");
        observed = null;
        try
        {
            await StartupRecoveryPolicy.RestoreOrConnectAsync(false,
                () => Task.FromException(restoreFailure),
                () => { unwantedConnectCalls++; return Task.CompletedTask; });
        }
        catch (IOException ex) { observed = ex; }
        check(ReferenceEquals(observed, restoreFailure) && unwantedConnectCalls == 0,
            "An account restoration failure must propagate without attempting an unconfigured connection");
        Console.WriteLine("PASS: background startup recovery after partially completed provisioning, readiness and restore failure propagation.");
    }
}
