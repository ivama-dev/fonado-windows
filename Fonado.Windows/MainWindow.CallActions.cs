using Fonado.Windows.Accounts;
using Fonado.Windows.Desktop;
using Fonado.Windows.Telephony;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.System;

namespace Fonado.Windows;

public sealed partial class MainWindow
{
    private void PreviewCallClicked(object sender, RoutedEventArgs e)
    {
#if FONADO_DESIGN_PREVIEW
        UpdatePhone(new(false, true, false, false, "Gesprächsansicht · Designvorschau", "Alex Beispiel", Active: true));
        CallDuration.Text = "1:34";
        durationText = "1:34";
#endif
    }
    private void PreviewMiniClicked(object sender, RoutedEventArgs e)
    {
#if FONADO_DESIGN_PREVIEW
        if (!snapshot.InCall) PreviewCallClicked(sender, e);
        if (miniCall is null)
        {
            miniCall = new(PreviewMiniCommand);
            miniCall.Dismissed += () => miniDismissed = true;
        }
        if (previewMiniTimer is null)
        {
            previewMiniTimer = new Microsoft.UI.Xaml.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };
            previewMiniTimer.Tick += (_, _) =>
            {
                if (!snapshot.InCall || miniCall?.AppWindow.IsVisible != true) return;
                var level = snapshot.Active ? .48 + .16 * Math.Sin(Environment.TickCount64 / 210d) : 0;
                miniCall.SetActivity("1:34", [level * .8, level * .9, level, level + .05, level]);
            };
            Closed += (_, _) => previewMiniTimer.Stop();
        }
        previewMiniTimer.Start();
        ShowMiniCall(true);
        if (miniCall is not null) miniCall.Title = "Fonado · Mini-Designvorschau";
#endif
    }
#if FONADO_DESIGN_PREVIEW
    private Microsoft.UI.Xaml.DispatcherTimer? previewMiniTimer;
    private void PreviewMiniCommand(int command)
    {
        // Only this explicitly compiled preview simulates actions and audio feedback.
        switch (command)
        {
            case 1: ShowMain(); DesktopNavigation.SelectedItem = ConversationTab; break;
            case 4: UpdatePhone(snapshot with { Muted = !snapshot.Muted }); break;
            case 5: UpdatePhone(snapshot with { Held = !snapshot.Held, Active = snapshot.Held, Status = snapshot.Held ? "Gesprächsansicht · Designvorschau" : "Gehalten · Designvorschau" }); break;
            case 6: UpdatePhone(new(false, false, false, false, "Designvorschau · nicht verbunden", "")); break;
            case 9: ShowMain(); DesktopNavigation.SelectedItem = DialpadTab; break;
            case 10: UpdatePhone(snapshot with { Consulting = true, ConsultationActive = true, Held = true, Active = true, Peer = "Mara Beispiel", OriginalPeer = "Alex Beispiel", Status = "Rückfrage · Designvorschau" }); break;
            case 11: case 12: UpdatePhone(snapshot with { Consulting = false, ConsultationActive = false, Held = false, Active = true, Peer = "Alex Beispiel", OriginalPeer = "", Status = "Gesprächsansicht · Designvorschau" }); break;
        }
    }
#endif
    private async void HoldClicked(object sender, RoutedEventArgs e) => await PhoneActionAsync(e => e.HoldAsync(!snapshot.Held));
    private async void CompleteTransferClicked(object sender, RoutedEventArgs e) => await PhoneActionAsync(e => e.CompleteTransferAsync());
    private async void ReturnOriginalClicked(object sender, RoutedEventArgs e) => await PhoneActionAsync(e => e.ReturnToOriginalAsync());
    private Action? refreshTransferDialog;
#if WINDOWS
    // Older presence services may omit the directory revision. Before any
    // person-bound transfer, re-check the assignment against the active firm.
    private async Task<bool> VerifyTransferMemberAsync(TeamMember member, string tenant, string user, Func<bool> current)
    {
        if (previewMode) return false;
        if (phonePresence is not { } state || !CurrentDirectoryScope(state)) return false;
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(4));
        try
        {
            var fresh = await account.GetTeamAsync(tenant, user, limit.Token);
            if (!current() || !CurrentDirectoryScope(state)) return false;
            if (TryApplyDirectory(state, fresh) &&
                TransferDirectory.Resolve(member.Number!, member, fresh, tenant, user) is not null) return true;
            ShowNotice("Die Durchwahl hat sich geändert. Bitte wähle das Ziel erneut aus.");
        }
        catch (AccountException ex) when (ex.SessionExpired)
        {
            if (!closed && ReferenceEquals(state, phonePresence) && !account.SignedIn) ResetSession();
        }
        catch (Exception ex) when (ex is AccountException or OperationCanceledException or HttpRequestException
            or IOException or UnauthorizedAccessException or System.Security.Cryptography.CryptographicException)
        {
            if (current()) ShowNotice("Die Durchwahl konnte nicht bestätigt werden. Bitte versuche es erneut.");
        }
        return false;
    }
#endif
    private async void TransferClicked(object sender, RoutedEventArgs e)
    {
        if (modalOpen || audioDialogOpen || callActionPending || !snapshot.CanTransfer) return;
        modalOpen = true;
        try
        {
            var callId = snapshot.CallId;
            var tenant = activeTenant; var user = accountId; var session = account.SessionGeneration;
            bool Current() => !closed && !closingWithEngine && snapshot.InCall && snapshot.CallId == callId &&
                activeTenant == tenant && accountId == user && account.SessionGeneration == session;
            var number = new TextBox
            {
                Header = "Name, Durchwahl oder Rufnummer", PlaceholderText = "Team durchsuchen oder Nummer eingeben",
                IsSpellCheckEnabled = false, MaxLength = 256
            };
            var results = new ListView
            {
                IsItemClickEnabled = true, SelectionMode = ListViewSelectionMode.Single,
                ItemTemplate = (DataTemplate)RootLayout.Resources["TransferTargetTemplate"]
            };
            var hint = new TextBlock { TextWrapping = TextWrapping.Wrap };
            var form = new StackPanel { Spacing = 8 };
            form.Children.Add(number); form.Children.Add(results); form.Children.Add(hint);
            var dialog = NewDialog("Gespräch vermitteln", form, "Rückfrage");
            dialog.SecondaryButtonText = "Direkt vermitteln";
            dialog.DefaultButton = ContentDialogButton.None;
            dialog.IsPrimaryButtonEnabled = dialog.IsSecondaryButtonEnabled = false;
            TeamMember? selected = null;
            TeamMember? typedMember = null;
            bool invalidated = false;
            TeamSnapshot? lastTeam = null;
            TeamListItem[] rows = [];
            string? renderedText = null;
            bool RowsCurrent() => renderedText == number.Text && ReferenceEquals(lastTeam, teamSnapshot);
            bool Highlighted() => selected is null && results.SelectedIndex >= 0;
            string? Target() => RowsCurrent() && !Highlighted() && !invalidated
                ? TransferDirectory.Resolve(number.Text, selected ?? typedMember, teamSnapshot, tenant, user) : null;
            void Refresh(bool editing)
            {
                if (!Current()) { dialog.Hide(); return; }
                // Keep the keyboard position during status updates. Ignore old click/Enter
                // events while the text box has changed but TextChanged is still queued.
                if (editing)
                {
                    renderedText = number.Text;
                    invalidated = false;
                    typedMember = null;
                }
                if (editing || !ReferenceEquals(lastTeam, teamSnapshot))
                {
                    lastTeam = teamSnapshot;
                    // Pin a typed internal number as well as a clicked person.
                    // Never silently retarget it on an intervening directory update.
                    if (selected is null && typedMember is null && teamSnapshot?.TenantId == tenant &&
                        teamSnapshot.SelfUserId == user && DialNumber.Normalize(number.Text) is { } exact)
                        typedMember = teamSnapshot.Members.FirstOrDefault(m => m.Callable && m.Number == exact);
                    if ((selected ?? typedMember) is { } bound &&
                        TransferDirectory.Resolve(number.Text, bound, teamSnapshot, tenant, user) is null)
                        invalidated = true;
                    if (selected is null)
                        rows = TransferDirectory.Search(teamSnapshot, tenant, user, number.Text)
                            .Select(m => new TeamListItem(m)).ToArray();
                    else if (Target() is not null && teamSnapshot?.Members.FirstOrDefault(m => m.Id == selected.Id) is { } member)
                        rows = [new TeamListItem(member)];
                    else rows = [];
                    results.ItemsSource = rows;
                    results.SelectedIndex = selected is not null && rows.Length == 1 ? 0 : -1;
                    results.Visibility = rows.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
                }
                var target = Target();
                dialog.IsPrimaryButtonEnabled = dialog.IsSecondaryButtonEnabled =
                    snapshot.CanTransfer && !callActionPending && target is not null;
                var lookup = TransferDirectory.StatusLookup(phonePresence, tenant, user);
                foreach (var row in rows) row.Phone.Update(lookup(row.Member));
                hint.Text = Highlighted() ? "Mit der Eingabetaste auswählen."
                    : invalidated ? "Durchwahl nicht verfügbar. Bitte neu auswählen."
                    : selected is not null ? "Zum Ändern einen Namen oder eine Nummer eingeben."
                    : teamSnapshot is null ? "Team derzeit nicht verfügbar. Du kannst eine Durchwahl eingeben."
                    : rows.Length > 0 || target is not null ? ""
                    : string.IsNullOrWhiteSpace(number.Text) ? "Keine weiteren Durchwahlen im Team." : "Kein passendes Teammitglied gefunden.";
                hint.Visibility = hint.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
            }
            void Choose(TeamListItem row)
            {
                if (!Current() || !RowsCurrent() || !rows.Contains(row) ||
                    TransferDirectory.Resolve(row.Extension, row.Member, teamSnapshot, tenant, user) is null) return;
                selected = row.Member;
                number.Text = row.Extension;
                Refresh(true);
                number.Focus(FocusState.Programmatic);
                number.SelectAll();
            }
            number.TextChanged += (_, _) =>
            {
                // A programmatic selection can raise TextChanged after Choose returns.
                if (selected is not null && number.Text == selected.Number) return;
                selected = null;
                Refresh(true);
            };
            results.ItemClick += (_, args) =>
            {
                if (args.ClickedItem is TeamListItem row && selected is null) Choose(row);
            };
            number.PreviewKeyDown += (_, args) =>
            {
                if (args.Key == VirtualKey.Enter)
                {
                    args.Handled = true;
                    if (selected is not null) return;
                    if (results.SelectedItem is TeamListItem row) Choose(row);
                    else if (rows.Length == 1 && !string.IsNullOrWhiteSpace(number.Text)) Choose(rows[0]);
                    return;
                }
                if (selected is not null || rows.Length == 0 || args.Key is not (VirtualKey.Down or VirtualKey.Up)) return;
                args.Handled = true;
                var step = args.Key == VirtualKey.Down ? 1 : -1;
                var index = results.SelectedIndex;
                if (index < 0 && step < 0) index = rows.Length;
                var next = Math.Clamp(index + step, 0, rows.Length - 1);
                results.SelectedIndex = next;
                results.ScrollIntoView(rows[next]);
                Refresh(false);
            };
#if WINDOWS
            // Reserve space for results so a change of search term never
            // moves the buttons under a pointer aimed at an earlier result.
            const double searchAreaHeight = 94;
            var reservedHeight = 235d;
            void ReserveResults(object sender, SizeChangedEventArgs args)
            {
                reservedHeight = Math.Max(reservedHeight, args.NewSize.Height);
                form.MinHeight = Math.Min(reservedHeight, results.MaxHeight) + searchAreaHeight;
            }
            results.SizeChanged += ReserveResults;
            dialog.Closed += (_, _) => results.SizeChanged -= ReserveResults;
            FitDialogList(dialog, (width, height) =>
            {
                form.MaxWidth = Math.Min(width, 500);
                form.MinWidth = Math.Min(width, 380);
                results.MaxHeight = Math.Max(95, height - searchAreaHeight);
                form.MinHeight = Math.Min(reservedHeight, results.MaxHeight) + searchAreaHeight;
            });
            results.SelectionChanged += (_, _) => { if (RowsCurrent()) Refresh(false); };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(results, "Teammitglieder mit Durchwahl");
#endif
            dialog.Opened += (_, _) => { Refresh(true); number.Focus(FocusState.Programmatic); };
            string? confirmed = null;
            bool Confirm()
            {
                confirmed = Current() && snapshot.CanTransfer && !callActionPending ? Target() : null;
                return confirmed is not null;
            }
            dialog.PrimaryButtonClick += (_, args) => args.Cancel = !Confirm();
            dialog.SecondaryButtonClick += (_, args) => args.Cancel = !Confirm();
            refreshTransferDialog = () => Refresh(false);
            var result = await dialog.ShowAsync();
            refreshTransferDialog = null;
            if (result is ContentDialogResult.Primary or ContentDialogResult.Secondary &&
                Current() && snapshot.CanTransfer && !callActionPending && confirmed is { } normalized)
            {
                if (Target() != normalized)
                {
                    ShowNotice("Das Ziel hat sich geändert. Bitte erneut auswählen.");
                    return;
                }
#if WINDOWS
                if ((selected ?? typedMember) is { } member &&
                    !await VerifyTransferMemberAsync(member, tenant, user, Current)) return;
#endif
                if (Current() && snapshot.CanTransfer && !callActionPending &&
                    TransferDirectory.Resolve(number.Text, selected ?? typedMember, teamSnapshot, tenant, user) == normalized)
                    await PhoneActionAsync(e => e.TransferAsync(normalized, result == ContentDialogResult.Primary, callId));
            }
        }
        finally { refreshTransferDialog = null; modalOpen = false; }
    }
}
