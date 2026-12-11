using System.Net.Mail;

namespace Fonado.Windows.Accounts;

public static class AddressBookContactActions
{
    public static Uri? MailtoUri(string? value)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length > 512 || value.Any(char.IsControl)) return null;
        var address = value.Trim();
        // Exclude address lists/display-name syntax, including quoted lists. A
        // generated mailto has exactly one recipient and never query headers.
        if (address.IndexOfAny([',', ';', '<', '>']) >= 0 || !MailAddress.TryCreate(address, out var parsed) ||
            parsed.Address != address || parsed.DisplayName.Length > 0 || Uri.CheckHostName(parsed.Host) == UriHostNameType.Unknown)
            return null;
        try
        {
            return new Uri("mailto:" + Uri.EscapeDataString(parsed.User) + "@" + Uri.EscapeDataString(parsed.Host), UriKind.Absolute);
        }
        catch (UriFormatException) { return null; }
    }

    public static Uri? WebsiteUri(string? value)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length > 8192 || value.Any(char.IsControl) ||
            !Uri.TryCreate(value.Trim(), UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp) ||
            uri.Host.Length == 0 || uri.UserInfo.Length != 0 || Uri.CheckHostName(uri.Host) == UriHostNameType.Unknown)
            return null;
        return uri;
    }

    public static string WebsiteLabel(Uri uri) =>
        uri.AbsolutePath.StartsWith("/odoo/contacts/", StringComparison.OrdinalIgnoreCase) &&
        uri.AbsolutePath.Length > "/odoo/contacts/".Length ? "In Odoo öffnen" : "Website öffnen";
}
