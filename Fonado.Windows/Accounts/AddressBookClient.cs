namespace Fonado.Windows.Accounts;

public sealed partial class AccountClient
{
    public async Task<AddressBookStatus> GetAddressBookStatusAsync(string tenant, CancellationToken ct)
    {
        ValidateAddressBookTenant(tenant);
        var result = await RequestAsync<AddressBookStatus>("cloud/addressbook/status", new { tenant_id = tenant }, ct);
        ct.ThrowIfCancellationRequested();
        result.Validate(tenant);
        return result;
    }

    public async Task<AddressBookSearchResult> SearchAddressBookAsync(string tenant, string query, CancellationToken ct)
    {
        ValidateAddressBookTenant(tenant);
        var normalized = AddressBookQuery.Normalize(query);
        var result = await RequestAsync<AddressBookSearchResult>("cloud/addressbook/search", new { tenant_id = tenant, query = normalized }, ct);
        ct.ThrowIfCancellationRequested();
        result.Validate(tenant);
        return result;
    }

    public async Task<AddressBookLookupResult> LookupAddressBookAsync(string tenant, string number, CancellationToken ct)
    {
        ValidateAddressBookTenant(tenant);
        var normalized = number?.Trim() ?? "";
        if (normalized.Length is < 1 or > 128 || normalized.Any(char.IsControl))
            throw new AccountException("Diese Rufnummer kann nicht im Adressbuch gesucht werden.");
        var result = await RequestAsync<AddressBookLookupResult>("cloud/addressbook/lookup", new { tenant_id = tenant, number = normalized }, ct);
        ct.ThrowIfCancellationRequested();
        result.Validate(tenant);
        return result;
    }

    private static void ValidateAddressBookTenant(string tenant)
    {
        if (string.IsNullOrWhiteSpace(tenant) || tenant.Length > 256 || tenant != tenant.Trim() || tenant.Any(char.IsControl))
            throw new AccountException("Bitte wähle zuerst deine Firma in Fonado aus.");
    }
}
