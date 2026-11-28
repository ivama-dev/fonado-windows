namespace Fonado.Windows.Desktop;

public static class StartupRecoveryPolicy
{
    // Provisioning may already have produced a configuration before the
    // optional presence request or native engine initialization failed.
    public static bool IsReady(bool hasConfiguration, bool hasEngine) => hasConfiguration && hasEngine;

    public static Task RestoreOrConnectAsync(bool hasConfiguration, Func<Task> restoreAccount, Func<Task> connectTelephony)
        => hasConfiguration ? connectTelephony() : restoreAccount();
}
