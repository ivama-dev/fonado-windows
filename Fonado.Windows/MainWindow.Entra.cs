using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Fonado.Windows;

public sealed partial class MainWindow
{
    private Task RunEmailSignInAsync(Func<CancellationToken, Task> email) =>
        RunAsync(ct => account.RunEmailSignInAsync(email, async token =>
        {
            // A new local token may have been rejected while loading /me.
            // Clear only that attempted sign-in, preserving the active UI operation.
            if (AccountIdentity.Visibility == Visibility.Visible) ResetSession(cancelCurrent: false);
            await SignInWithMicrosoftAsync(token, required: true);
        }, ct));

    private async void EntraSignInClicked(object sender, RoutedEventArgs e) =>
        await RunAsync(ct => SignInWithMicrosoftAsync(ct, required: false));

    private async Task SignInWithMicrosoftAsync(CancellationToken ct, bool required)
    {
        ct.ThrowIfCancellationRequested();
        challenge = "";
        Password.Password = Code.Text = "";
        PasswordExpander.IsExpanded = false;
        CodePanel.Visibility = Visibility.Collapsed;
        SendCodeButton.Visibility = Visibility.Visible;
        EntraHint.Text = required
            ? "Deine Firma verlangt Microsoft. Schließe die Anmeldung im Browser ab."
            : "Schließe die Microsoft-Anmeldung im Browser ab.";
        EntraHint.Visibility = EntraCancel.Visibility = Visibility.Visible;
        try
        {
            await account.SignInWithMicrosoftAsync(
                async uri => await global::Windows.System.Launcher.LaunchUriAsync(uri),
                RememberDevice.IsChecked == true, ct);
        }
        finally
        {
            if (!closed && !closingWithEngine)
            {
                EntraHint.Visibility = EntraCancel.Visibility = Visibility.Collapsed;
                if (!ct.IsCancellationRequested) ShowMain();
            }
        }
        await LoadAccountAsync(ct);
    }

    private void CancelEntraSignInClicked(object sender, RoutedEventArgs e)
    {
        if (EntraCancel.Visibility != Visibility.Visible || operation is not { IsCancellationRequested: false } pending) return;
        pending.Cancel();
        ShowNotice("Die Microsoft-Anmeldung wurde abgebrochen.", InfoBarSeverity.Informational);
    }
}
