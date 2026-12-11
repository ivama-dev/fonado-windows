using System.Buffers;
using System.Text;
using System.Text.Json.Serialization;

namespace Fonado.Windows.Accounts;

public sealed class AddressBookStatus
{
    public string TenantId { get; set; } = "";
    public bool? Enabled { get; set; }
    public bool? Configured { get; set; }
    public bool? ResolveIncoming { get; set; }
    [JsonIgnore] public bool CanSearch => Enabled == true && Configured == true;
    [JsonIgnore] public bool CanResolve => CanSearch && ResolveIncoming == true;

    public void Validate(string tenant)
    {
        AddressBookResponse.RequireTenant(TenantId, tenant);
        if (Enabled is null || Configured is null || ResolveIncoming is null)
            throw new AccountException("Die Adressbuchfreigabe konnte nicht sicher gelesen werden.");
    }
}

public sealed class AddressBookSearchResult
{
    public string TenantId { get; set; } = "";
    public AddressBookContact[] Contacts { get; set; } = [];
    public bool? Truncated { get; set; }

    public void Validate(string tenant)
    {
        AddressBookResponse.RequireTenant(TenantId, tenant);
        if (Contacts is null || Contacts.Length > 100 || Truncated is null)
            throw new AccountException("Die Adressbuchantwort konnte nicht sicher gelesen werden.");
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var contact in Contacts)
        {
            if (contact is null) throw new AccountException("Die Adressbuchantwort enthält keinen gültigen Kontakt.");
            contact.Validate();
            if (!ids.Add(contact.Id)) throw new AccountException("Die Adressbuchantwort enthält mehrdeutige Kontakte.");
        }
    }
}

public sealed class AddressBookLookupResult
{
    public string TenantId { get; set; } = "";
    [JsonRequired] public AddressBookContact? Contact { get; set; }

    public void Validate(string tenant)
    {
        AddressBookResponse.RequireTenant(TenantId, tenant);
        Contact?.Validate();
        // A lookup is text-only. Never retain an unexpected image in the call path.
        if (Contact is not null) Contact.Thumbnail = null;
    }
}

public sealed class AddressBookContact
{
    [JsonRequired] public string Id { get; set; } = "";
    [JsonRequired] public string Name { get; set; } = "";
    public string FirstName { get; set; } = "";
    public string LastName { get; set; } = "";
    [JsonRequired] public string Company { get; set; } = "";
    [JsonRequired] public string Email { get; set; } = "";
    public string Function { get; set; } = "";
    public string Street { get; set; } = "";
    public string Street2 { get; set; } = "";
    public string Zip { get; set; } = "";
    public string City { get; set; } = "";
    public string CountryCode { get; set; } = "";
    [JsonRequired] public AddressBookPhone[] Phones { get; set; } = [];
    public string Website { get; set; } = "";
    public string? Thumbnail { get; set; }

    [JsonIgnore] public string DisplayName
    {
        get
        {
            var personal = string.Join(" ", new[] { FirstName, LastName }.Where(s => !string.IsNullOrWhiteSpace(s)).Select(s => s.Trim()));
            if (personal.Length > 0) return personal;
            var name = Name?.Trim() ?? "";
            var company = Company?.Trim() ?? "";
            if (company.Length > 0 && name.StartsWith(company + ",", StringComparison.OrdinalIgnoreCase))
            {
                var withoutCompany = name[(company.Length + 1)..].Trim();
                if (withoutCompany.Length > 0) name = withoutCompany;
            }
            return name.Length > 0 ? name : company.Length > 0 ? company : "Kontakt";
        }
    }

    [JsonIgnore] public string AddressLabel => string.Join("\n", new[]
    {
        Street?.Trim(), Street2?.Trim(),
        string.Join(" ", new[] { Zip, City }.Where(s => !string.IsNullOrWhiteSpace(s)).Select(s => s.Trim())),
        CountryCode?.Trim().ToUpperInvariant()
    }.Where(s => !string.IsNullOrWhiteSpace(s)));

    public static string PhoneLabel(string? label) => label?.Trim().ToLowerInvariant() switch
    {
        "phone" or "telephonenumber" => "Festnetz",
        "mobile" or "mobilephone" => "Handy",
        _ => "Telefon"
    };

    public void Validate()
    {
        if (string.IsNullOrWhiteSpace(Id) || Id.Length > 512 || Id.Any(char.IsControl) || Phones is null || Phones.Length > 64)
            throw new AccountException("Die Adressbuchantwort enthält keinen gültigen Kontakt.");
        Name ??= ""; FirstName ??= ""; LastName ??= ""; Company ??= ""; Email ??= "";
        Function ??= ""; Street ??= ""; Street2 ??= ""; Zip ??= ""; City ??= ""; CountryCode ??= ""; Website ??= "";
        if (new[] { Name, FirstName, LastName, Company, Email, Function, Street, Street2, Zip, City, CountryCode }.Any(s => s.Length > 4096) || Website.Length > 8192)
            throw new AccountException("Die Adressbuchantwort enthält einen zu großen Kontakt.");
        foreach (var phone in Phones)
        {
            if (phone is null || phone.Value is null || phone.Value.Length > 256 || phone.Label?.Length > 128)
                throw new AccountException("Die Adressbuchantwort enthält keine gültige Rufnummer.");
            phone.Label ??= "";
        }
        // Invalid images are optional. The image component validates the encoded
        // bytes/dimensions separately and falls back to initials.
        if (Thumbnail?.Length > 16_000) Thumbnail = null;
    }
}

public sealed class AddressBookPhone
{
    public string Label { get; set; } = "";
    public string Value { get; set; } = "";
    [JsonIgnore] public string DisplayLabel => AddressBookContact.PhoneLabel(Label);
}

public static class AddressBookQuery
{
    public static bool TryNormalize(string? value, out string normalized)
    {
        normalized = value?.Trim() ?? "";
        if (normalized.Any(c => c < 0x20)) { normalized = ""; return false; }
        var remaining = normalized.AsSpan();
        var count = 0;
        while (!remaining.IsEmpty)
        {
            if (Rune.DecodeFromUtf16(remaining, out _, out var consumed) != OperationStatus.Done)
            { normalized = ""; return false; }
            count++;
            if (count > 128) { normalized = ""; return false; }
            remaining = remaining[consumed..];
        }
        if (count < 2) { normalized = ""; return false; }
        return true;
    }

    public static string Normalize(string? value) => TryNormalize(value, out var query) ? query :
        throw new AccountException("Bitte suche mit 2 bis 128 Zeichen ohne Steuerzeichen.");
}

internal static class AddressBookResponse
{
    internal static void RequireTenant(string? actual, string expected)
    {
        if (string.IsNullOrWhiteSpace(expected) || actual != expected)
            throw new AccountException("Das Adressbuch gehört nicht zur ausgewählten Firma.");
    }
}
