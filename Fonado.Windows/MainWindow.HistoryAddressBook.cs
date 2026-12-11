using System.ComponentModel;
using Fonado.Windows.Accounts;
using Fonado.Windows.Telephony;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
namespace Fonado.Windows;
public sealed partial class MainWindow
{
    private readonly Dictionary<string, HistoryDisplayRow> historyDisplayRows = new(StringComparer.Ordinal);
    private string historyRowsOwner = "", historyRowsTenant = "";
    private int historyRowsSession = -1;
    private ContentDialog? historyDetailsDialog;
    private HistoryDisplayRow? historyDetailsRow;
    private CallHistoryEntry? historyDetailsEntry;
    private TextBlock? historyDetailsTitle;
    private void InitializeHistoryAddressBook()
    {
        HistoryList.Loaded += (_, _) => QueueVisibleHistoryNames();
        Closed += (_, _) => { historyDetailsDialog?.Hide(); historyDisplayRows.Clear(); };
    }
    private HistoryDisplayRow[] HistoryDisplayRows()
    {
        if (historyRowsOwner != accountId || historyRowsTenant != activeTenant || historyRowsSession != account.SessionGeneration)
        {
            historyDisplayRows.Clear();
            historyRowsOwner = accountId; historyRowsTenant = activeTenant; historyRowsSession = account.SessionGeneration;
        }
        var present = history.Select(e => e.Id).ToHashSet(StringComparer.Ordinal);
        foreach (var id in historyDisplayRows.Keys.Where(id => !present.Contains(id)).ToArray()) historyDisplayRows.Remove(id);
        return history.Select(entry =>
        {
            if (!historyDisplayRows.TryGetValue(entry.Id, out var row))
                historyDisplayRows[entry.Id] = row = new(entry, accountId, activeTenant, account.SessionGeneration);
            row.Update(entry, HistoryDisplayTitle(entry)); return row;
        }).ToArray();
    }
    private string HistoryDisplayTitle(CallHistoryEntry entry)
    {
        if (AddressBookLookupNumber.HasExistingName(entry.Number, entry.Name)) return entry.Name;
        var local = LocalContactNames(entry.Number);
        if (local.Length == 1) return local[0];
        if (local.Length > 1) return AddressBookLookupNumber.DisplayName(entry.Number, null, null);
        return AddressBookLookupNumber.DisplayName(entry.Number, null, CurrentAddressBookNameScope is { } scope ? addressBookNames?.GetName(scope, entry.Number) : null);
    }
    private bool IsCurrentHistoryRow(HistoryDisplayRow row) => !closed && !closingWithEngine &&
        (account.SignedIn || previewMode) && row.Owner == accountId && row.Tenant == activeTenant &&
        row.Session == account.SessionGeneration && history.Any(e => e.Id == row.Entry.Id && e.Number == row.Entry.Number);
    private void RefreshAddressBookHistoryNames()
    {
        if (closed || HistoryList is null) return;
        foreach (var row in historyDisplayRows.Values) row.Update(row.Entry, IsCurrentHistoryRow(row) ? HistoryDisplayTitle(row.Entry) : row.Entry.Title);
        if (historyDetailsRow is { } details)
        {
            if (!IsCurrentHistoryRow(details) || historyDetailsEntry is not { } selected || details.Entry.Id != selected.Id || details.Entry.Number != selected.Number) historyDetailsDialog?.Hide();
            else if (historyDetailsTitle is { } title) title.Text = details.Title;
        }
        if (HistorySearch.Text.Trim().Length != 0) RenderHistory();
        QueueVisibleHistoryNames();
    }
    private void QueueVisibleHistoryNames()
    {
        if (closed || HistoryList is null || RecentsPanel.Visibility != Visibility.Visible) return;
        var queued = 0;
        for (var i = 0; i < HistoryList.Items.Count && queued < 64; i++)
            if (HistoryList.ContainerFromIndex(i) is ListViewItem { IsLoaded: true } && HistoryList.Items[i] is HistoryDisplayRow row)
            { queued++; _ = ResolveHistoryRowNameAsync(row); }
    }
    private void HistoryContainerContentChanging(ListViewBase sender, ContainerContentChangingEventArgs args)
    { if (!args.InRecycleQueue && args.Item is HistoryDisplayRow row) _ = ResolveHistoryRowNameAsync(row); }
    private async Task ResolveHistoryRowNameAsync(HistoryDisplayRow row, bool priority = false)
    {
        if (!IsCurrentHistoryRow(row) || RecentsPanel.Visibility != Visibility.Visible || AddressBookLookupNumber.HasExistingName(row.Entry.Number, row.Entry.Name) ||
            LocalContactNames(row.Entry.Number).Length != 0 || CurrentAddressBookNameScope is not { } scope || addressBookNames is not { } resolver) return;
        try
        {
            await resolver.ResolveAsync(scope, row.Entry.Number, historyLifetime?.Token ?? CancellationToken.None, priority);
            DispatcherQueue.TryEnqueue(() =>
            {
                if (IsCurrentHistoryRow(row) && CurrentAddressBookNameScope == scope && ReferenceEquals(resolver, addressBookNames))
                { row.Update(row.Entry, HistoryDisplayTitle(row.Entry)); if (ReferenceEquals(historyDetailsRow, row) && historyDetailsTitle is { } title) title.Text = row.Title; }
            });
        }
        catch (OperationCanceledException) { }
        catch { }
    }
    private async void HistoryDetailsClicked(object sender, RoutedEventArgs args)
    {
        if (sender is not FrameworkElement { Tag: HistoryDisplayRow row } || !IsCurrentHistoryRow(row) || modalOpen || audioDialogOpen) return;
        var selectedEntry = row.Entry;
        bool SelectedCurrent() => IsCurrentHistoryRow(row) && row.Entry.Id == selectedEntry.Id && row.Entry.Number == selectedEntry.Number;
        modalOpen = true;
        var title = new TextBlock { Text = row.Title, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap };
        var form = new StackPanel { Spacing = 12 };
        form.Children.Add(title);
        form.Children.Add(new TextBlock { Text = selectedEntry.Number, TextWrapping = TextWrapping.Wrap });
        form.Children.Add(new TextBlock { Text = selectedEntry.Detail, TextWrapping = TextWrapping.Wrap });
        if (row.Duration.Length != 0) form.Children.Add(new TextBlock { Text = "Dauer: " + row.Duration });
        var dialog = NewDialog("Anrufdetails", form, "Zurückrufen");
        dialog.CloseButtonText = "Schließen";
        dialog.IsPrimaryButtonEnabled = DialNumber.Normalize(selectedEntry.Number) is not null && !snapshot.InCall;
        historyDetailsDialog = dialog; historyDetailsRow = row; historyDetailsEntry = selectedEntry; historyDetailsTitle = title;
        var callback = false;
        try { _ = ResolveHistoryRowNameAsync(row, true); callback = await dialog.ShowAsync() == ContentDialogResult.Primary && SelectedCurrent(); }
        finally { historyDetailsDialog = null; historyDetailsRow = null; historyDetailsEntry = null; historyDetailsTitle = null; modalOpen = false; }
        if (callback && SelectedCurrent()) await CallNumberAsync(selectedEntry.Number);
    }
    public sealed class HistoryDisplayRow : INotifyPropertyChanged
    {
        public CallHistoryEntry Entry { get; private set; }
        public string Owner { get; }
        public string Tenant { get; }
        public int Session { get; }
        public string Title { get; private set; }
        public string Number => Entry.Number;
        public string Detail => Entry.Detail;
        public string Duration => Entry.Duration;
        public Visibility NumberVisibility => Title == Entry.Number ? Visibility.Collapsed : Visibility.Visible;
        public event PropertyChangedEventHandler? PropertyChanged;
        public HistoryDisplayRow(CallHistoryEntry entry, string owner, string tenant, int session)
        { Entry = entry; Title = entry.Title; Owner = owner; Tenant = tenant; Session = session; }
        public void Update(CallHistoryEntry entry, string title)
        {
            var changed = Entry != entry; var renamed = Title != title; Entry = entry; Title = title;
            if (changed) foreach (var name in new[] { nameof(Entry), nameof(Number), nameof(Detail), nameof(Duration) }) PropertyChanged?.Invoke(this, new(name));
            if (renamed || changed) foreach (var name in new[] { nameof(Title), nameof(NumberVisibility) }) PropertyChanged?.Invoke(this, new(name));
        }
    }
}