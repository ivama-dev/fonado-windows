using Fonado.Windows.Accounts;
using Fonado.Windows.Desktop;
using Fonado.Windows.Telephony;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Fonado.Windows.Controls;

public sealed partial class AddressBookContactCard : UserControl
{
    private readonly ContactListItem[] phoneItems;
    private readonly Uri? mailto, website;
    public event Action<ContactRow>? CallRequested;
    public event RoutedEventHandler? FavoriteRequested;
    public event Action<Uri>? LinkRequested;

    public AddressBookContactCard(AddressBookContact contact, ContactRow[] numbers)
    {
        InitializeComponent();
        ContactTitle.Text = contact.DisplayName; Picture.DisplayName = contact.DisplayName;
        Company.Text = contact.Company; Company.Visibility = string.IsNullOrWhiteSpace(contact.Company) ? Visibility.Collapsed : Visibility.Visible;
        Position.Text = contact.Function; Position.Visibility = string.IsNullOrWhiteSpace(contact.Function) ? Visibility.Collapsed : Visibility.Visible;
        Address.Text = contact.AddressLabel; Address.Visibility = Address.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        mailto = AddressBookContactActions.MailtoUri(contact.Email);
        EmailText.Text = contact.Email; EmailLink.Visibility = mailto is null ? Visibility.Collapsed : Visibility.Visible;
        website = AddressBookContactActions.WebsiteUri(contact.Website);
        WebsiteLink.Visibility = website is null ? Visibility.Collapsed : Visibility.Visible;
        if (website is not null) WebsiteLink.Content = AddressBookContactActions.WebsiteLabel(website);
        phoneItems = numbers.Select(n => new ContactListItem(n)).ToArray(); Phones.ItemsSource = phoneItems;
    }

    public void UpdateFavoriteState(IReadOnlySet<string> saved, bool writable)
    {
        foreach (var item in phoneItems) item.UpdateFavoriteState(saved.Contains(TeamPresenceResolver.FavoriteKey(item.Contact.Number)), writable);
    }

    public async Task LoadPictureAsync(string? value, Func<bool> current, CancellationToken ct)
    {
        try
        {
            var image = await ProfilePictureImage.FromBase64JpegAsync(value, ct);
            if (!ct.IsCancellationRequested && current()) Picture.ProfilePicture = image;
        }
        catch (OperationCanceledException) { }
    }

    private void CallPhoneClicked(object sender, RoutedEventArgs e)
    { if (sender is Button { Tag: ContactRow row }) CallRequested?.Invoke(row); }
    private void FavoriteClicked(object sender, RoutedEventArgs e) => FavoriteRequested?.Invoke(sender, e);
    private void EmailClicked(object sender, RoutedEventArgs e) { if (mailto is not null) LinkRequested?.Invoke(mailto); }
    private void WebsiteClicked(object sender, RoutedEventArgs e) { if (website is not null) LinkRequested?.Invoke(website); }
}
