using Fonado.Windows.Accounts;
using Fonado.Windows.Controls;
using Fonado.Windows.Telephony;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Fonado.Windows;

public sealed partial class MainWindow
{
    private AddressBookDirectorySession? addressBookDirectory;
    private IAddressBookApi addressBookApi = null!;
    private DispatcherQueueTimer? addressBookTimer;
    private long addressBookEpoch;
    private string addressBookOwner = "", addressBookTenant = "";
    private AddressBookStatus? addressBookStatus;
    private ContactRow[] addressBookPhoneRows = [];
    private readonly List<AddressBookContactCard> addressBookContactCards = [];
    private AddressBookContact[] renderedAddressBookContacts = [];
    private long renderedAddressBookEpoch = -1, renderedAddressBookSearch = -1;
    private CancellationTokenSource? addressBookPictures;
    private readonly SemaphoreSlim addressBookImageSlots = new(4);
    private bool addressBookResetting;
    private bool IsAddressBookSelected => AddressBookTab is { Visibility: Visibility.Visible } &&
        ReferenceEquals(DesktopNavigation.SelectedItem, AddressBookTab);

    private bool AddressBookContextIsCurrent(long epoch, string owner, string tenant) => !closed && !closingWithEngine &&
        (account.SignedIn || previewMode) && (configuration is not null || previewMode) &&
        addressBookDirectory is { HasCurrentScope: true } directory && directory.Epoch == epoch &&
        directory.SessionGeneration == account.SessionGeneration && directory.Owner == owner && directory.Tenant == tenant &&
        owner == accountId && tenant == activeTenant && owner == addressBookOwner && tenant == addressBookTenant;
    private bool AddressBookIncomingEnabled => addressBookDirectory?.CanResolveIncoming == true &&
        AddressBookContextIsCurrent(addressBookEpoch, addressBookOwner, addressBookTenant);

    private void InitializeAddressBook()
    {
        ConfigureAddressBookDirectory(account);
        addressBookTimer = DispatcherQueue.CreateTimer(); addressBookTimer.Interval = TimeSpan.FromSeconds(30);
        addressBookTimer.Tick += async (_, _) =>
        {
            if (addressBookDirectory is { HasCurrentScope: true, IsRefreshing: false } directory && !closed && !closingWithEngine)
                await directory.RefreshStatusAsync();
        };
        Activated += (_, args) =>
        {
            if (args.WindowActivationState != WindowActivationState.Deactivated &&
                addressBookDirectory is { HasCurrentScope: true, IsRefreshing: false } directory && !closed && !closingWithEngine)
                _ = directory.RefreshStatusAsync();
        };
        Closed += (_, _) =>
        {
            addressBookTimer?.Stop(); addressBookPictures?.Cancel(); addressBookNames?.Dispose();
            if (addressBookDirectory is { } directory)
            { directory.Changed -= RenderAddressBookState; directory.SessionExpired -= AddressBookSessionExpired; directory.Dispose(); }
        };
    }

    private void ConfigureAddressBookDirectory(IAddressBookApi api)
    {
        if (addressBookDirectory is { } old)
        { old.Changed -= RenderAddressBookState; old.SessionExpired -= AddressBookSessionExpired; old.Dispose(); }
        addressBookApi = api;
        ConfigureAddressBookNames(api);
        addressBookDirectory = new(api, () => account.SessionGeneration, () => account.SignedIn || previewMode);
        addressBookDirectory.Changed += RenderAddressBookState;
        addressBookDirectory.SessionExpired += AddressBookSessionExpired;
    }

    private void AddressBookSessionExpired() { if (!closed && !previewMode) ResetSession(); }

    private void ResetAddressBookScope()
    {
        addressBookTimer?.Stop(); addressBookNames?.SetScope(null); ResetAddressBookLookup();
        addressBookResetting = true;
        try { if (AddressBookSearch is not null) AddressBookSearch.Text = ""; addressBookDirectory?.Reset(); }
        finally { addressBookResetting = false; }
    }

    private void BeginAddressBookScope(Membership membership)
    {
        if (addressBookDirectory is not { } directory || !account.SignedIn || activeTenant != membership.Id || accountId.Length == 0) return;
        directory.Begin(accountId, membership.Id, membership.AddressBook);
        addressBookTimer?.Start(); _ = directory.RefreshStatusAsync();
    }

    private void RenderAddressBookState()
    {
        if (closed || addressBookDirectory is not { } directory || AddressBookTab is null) return;
        var previousEpoch = addressBookEpoch; var couldResolve = addressBookStatus?.CanResolve == true;
        addressBookEpoch = directory.Epoch; addressBookOwner = directory.Owner; addressBookTenant = directory.Tenant; addressBookStatus = directory.Status;
        quickAccess?.RefreshSearch();
        if (previousEpoch != addressBookEpoch || couldResolve && !directory.CanResolveIncoming) ResetAddressBookLookup();
        var wasSelected = ReferenceEquals(DesktopNavigation.SelectedItem, AddressBookTab);
        AddressBookTab.Visibility = directory.NavigationEnabled ? Visibility.Visible : Visibility.Collapsed;
        AddressBookSearch.IsEnabled = directory.CanSearch;
        RefreshAddressBookButton.IsEnabled = directory.HasCurrentScope && !directory.IsRefreshing;
        AddressBookCompany.Text = directory.HasCurrentScope ? CompanyName.Text : "";
        AddressBookMessage.Text = directory.Message;
        AddressBookLoading.IsActive = directory.IsRefreshing || directory.IsSearching;
        AddressBookLoading.Visibility = AddressBookLoading.IsActive ? Visibility.Visible : Visibility.Collapsed;
        RenderAddressBookCards(directory);
        if (AddressBookTab.Visibility == Visibility.Collapsed && wasSelected)
            DesktopNavigation.SelectedItem = ContactsTab;
        SynchronizeAddressBookNameScope();
        UpdateAddressBookLookup();
    }

    private async Task OpenAddressBookAsync()
    {
        if (addressBookDirectory is not { HasCurrentScope: true } directory) return;
        directory.ClearResults();
        await directory.RefreshStatusAsync();
        if (!closed && ReferenceEquals(directory, addressBookDirectory) && IsAddressBookSelected)
            await directory.SearchAsync(AddressBookSearch.Text);
    }

    private async void RefreshAddressBookClicked(object sender, RoutedEventArgs e) => await OpenAddressBookAsync();
    private async void AddressBookSearchChanged(object sender, TextChangedEventArgs e)
    {
        if (!addressBookResetting && addressBookDirectory is { } directory) await directory.SearchAsync(AddressBookSearch.Text);
    }

    private void RenderAddressBookCards(AddressBookDirectorySession directory)
    {
        var contacts = directory.Contacts;
        if (ReferenceEquals(contacts, renderedAddressBookContacts) && renderedAddressBookEpoch == directory.Epoch && renderedAddressBookSearch == directory.SearchVersion) return;
        addressBookPictures?.Cancel(); addressBookPictures?.Dispose(); addressBookPictures = new();
        var ct = addressBookPictures.Token; var epoch = directory.Epoch; var search = directory.SearchVersion; var policy = directory.PolicyVersion;
        var owner = directory.Owner; var tenant = directory.Tenant;
        renderedAddressBookContacts = contacts; renderedAddressBookEpoch = epoch; renderedAddressBookSearch = search;
        addressBookContactCards.Clear(); addressBookPhoneRows = []; AddressBookCards.Children.Clear(); AddressBookCards.RowDefinitions.Clear();
        var rows = new List<ContactRow>();
        bool Current() => !ct.IsCancellationRequested && ReferenceEquals(directory, addressBookDirectory) &&
            directory.CanSearch && directory.SearchVersion == search && directory.PolicyVersion == policy && AddressBookContextIsCurrent(epoch, owner, tenant);
        foreach (var contact in contacts)
        {
            var phoneSources = contact.Phones.Select((phone, index) => (phone, index, number: DialNumber.Normalize(phone.Value)))
                .Where(entry => entry.number is not null)
                .ToDictionary(entry => new ContactRow($"addressbook:{epoch}:{contact.Id}:{entry.index}", contact.DisplayName, entry.number!, entry.phone.DisplayLabel),
                    entry => entry.phone);
            var phones = phoneSources.Keys.ToArray();
            rows.AddRange(phones);
            var card = new AddressBookContactCard(contact, phones);
            card.CallRequested += async row => { if (Current() && IsCurrentAddressBookPhone(row)) await CallNumberAsync(row.Number); };
            card.FavoriteRequested += (sender, _) =>
            {
                if (Current() && sender is Button { Tag: ContactRow row } && IsCurrentAddressBookPhone(row) &&
                    phoneSources.TryGetValue(row, out var phone))
                    AddContactFavorite(TeamPresenceResolver.AddressBookFavorite(contact, phone));
            };
            card.LinkRequested += async uri =>
            {
                if (!Current()) return;
                try { await global::Windows.System.Launcher.LaunchUriAsync(uri); }
                catch { if (Current()) ShowNotice("Der Link konnte nicht geöffnet werden.", InfoBarSeverity.Informational); }
            };
            addressBookContactCards.Add(card); AddressBookCards.Children.Add(card);
            if (!string.IsNullOrEmpty(contact.Thumbnail)) _ = LoadAddressBookPictureAsync(card, contact.Thumbnail, Current, ct);
        }
        addressBookPhoneRows = rows.ToArray(); UpdateAddressBookFavoriteButtons(); LayoutAddressBookCards();
    }

    private async Task LoadAddressBookPictureAsync(AddressBookContactCard card, string value, Func<bool> current, CancellationToken ct)
    {
        try
        {
            await addressBookImageSlots.WaitAsync(ct);
            try { if (current()) await card.LoadPictureAsync(value, current, ct); }
            finally { addressBookImageSlots.Release(); }
        }
        catch (OperationCanceledException) { }
    }

    private bool IsCurrentAddressBookPhone(ContactRow contact) => addressBookDirectory?.CanSearch == true &&
        AddressBookContextIsCurrent(addressBookEpoch, addressBookOwner, addressBookTenant) && addressBookPhoneRows.Contains(contact);

    private void UpdateAddressBookFavoriteButtons()
    {
        var saved = FavoriteNumberKeys();
        foreach (var card in addressBookContactCards) card.UpdateFavoriteState(saved,
            favoritesStore is not null && addressBookDirectory?.CanSearch == true && AddressBookContextIsCurrent(addressBookEpoch, addressBookOwner, addressBookTenant));
    }

    private void AddressBookCardsSizeChanged(object sender, SizeChangedEventArgs e) => LayoutAddressBookCards();
    private void LayoutAddressBookCards()
    {
        var gap = AddressBookCards.ColumnSpacing;
        var columns = Math.Max(1, (int)((AddressBookCards.ActualWidth + gap) / (300 + gap)));
        if (AddressBookCards.ColumnDefinitions.Count != columns)
        {
            AddressBookCards.ColumnDefinitions.Clear();
            for (var c = 0; c < columns; c++) AddressBookCards.ColumnDefinitions.Add(new() { Width = new(1, GridUnitType.Star) });
        }
        var rowCount = (addressBookContactCards.Count + columns - 1) / columns;
        while (AddressBookCards.RowDefinitions.Count > rowCount) AddressBookCards.RowDefinitions.RemoveAt(AddressBookCards.RowDefinitions.Count - 1);
        while (AddressBookCards.RowDefinitions.Count < rowCount) AddressBookCards.RowDefinitions.Add(new() { Height = GridLength.Auto });
        for (var i = 0; i < addressBookContactCards.Count; i++)
        { Grid.SetColumn(addressBookContactCards[i], i % columns); Grid.SetRow(addressBookContactCards[i], i / columns); }
    }
}
