using System.Globalization;
using Fonado.Windows.Accounts;
using Fonado.Windows.Telephony;

namespace Fonado.Windows.Desktop;

public sealed record QuickDialTarget(string Source, string Id, string Name, string Label, string Number)
{
    public string Detail => $"{Label} · {Number} · {Source}";
    public override string ToString() => $"{Name}, {Detail}";
}

public static class QuickDialDirectory
{
    private const int Limit = 12;
    private const CompareOptions MatchOptions = CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace;

    public static QuickDialTarget[] Search(string query, string tenant, string user, TeamSnapshot? team,
        IEnumerable<ContactRow> contacts, IEnumerable<ContactRow> outlook, IEnumerable<ContactRow> favorites,
        IEnumerable<AddressBookContact> addressBook)
    {
        if (string.IsNullOrWhiteSpace(query) || string.IsNullOrWhiteSpace(tenant) || string.IsNullOrWhiteSpace(user)) return [];
        query = query.Trim();
        var terms = query.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        var digits = DialNumber.Normalize(query);
        var numeric = query.Any(char.IsAsciiDigit);
        var compare = CultureInfo.CurrentCulture.CompareInfo;
        var names = StringComparer.Create(CultureInfo.CurrentCulture, MatchOptions);
        var matches = new Dictionary<string, QuickDialTarget>(names);

        // Check the whole directory before filtering by name. A hidden second
        // owner or our own extension also rules out a saved copy in other sources.
        var extensions = new Dictionary<string, TeamMember?>(StringComparer.Ordinal);
        if (team?.TenantId == tenant && team.SelfUserId == user)
            foreach (var member in team.Members)
                if (member.Callable && (member.Id == user || !extensions.TryAdd(member.Number!, member)))
                    extensions[member.Number!] = null;
        foreach (var member in extensions.Values)
            if (member is not null)
                Add("Team", member.Id, member.Name, "Durchwahl", member.Number!, member.Email);
        AddRows(contacts, "Kontakte");
        AddRows(outlook, "Outlook");
        AddRows(favorites, "Favoriten");

        // The server already matched this query, possibly on a company, email or address.
        foreach (var contact in addressBook)
        {
            var name = contact.DisplayName;
            foreach (var phone in contact.Phones)
                Add("Adressbuch", contact.Id, name, phone.Label, phone.Value);
        }

        return matches.Values.OrderBy(Priority)
            .ThenBy(t => t.Number == digits || names.Equals(t.Name, query) ? 0 :
                compare.IsPrefix(t.Name, terms[0], MatchOptions) || t.Number.StartsWith(terms[0], StringComparison.Ordinal) ? 1 : 2)
            .ThenBy(t => t.Name, names).ThenBy(t => t.Id, StringComparer.Ordinal)
            .DistinctBy(t => t.Id).Take(Limit).ToArray();

        void AddRows(IEnumerable<ContactRow> rows, string source)
        {
            foreach (var row in rows) Add(source, row.Id, row.Name, row.Kind, row.Number);
        }

        void Add(string source, string id, string name, string kind, string raw, string email = "")
        {
            bool Matches(string term) => compare.IndexOf(name, term, MatchOptions) >= 0 ||
                (email.Length > 0 && compare.IndexOf(email, term, MatchOptions) >= 0);
            if (source != "Adressbuch" && !numeric && !terms.All(Matches)) return;
            if (DialNumber.Normalize(raw) is not { } number || number.AsSpan().ContainsAny('*', '#')) return;
            var assigned = extensions.TryGetValue(number, out var owner);
            if (assigned && owner is null) return;
            if (source == "Favoriten" && id.StartsWith("team:", StringComparison.Ordinal) &&
                (owner is null || id != TeamPresenceResolver.FavoriteId(tenant, owner.Id))) return;
            var key = TeamPresenceResolver.NumberKey(number)!;
            if (source != "Adressbuch" && numeric)
            {
                bool HasNumber(string part) => number.Contains(part, StringComparison.Ordinal) || key.Contains(part, StringComparison.Ordinal) ||
                    (part.StartsWith("00", StringComparison.Ordinal) && key.StartsWith("+" + part[2..], StringComparison.Ordinal)) ||
                    (part.StartsWith('0') && key.StartsWith("+43" + part[1..], StringComparison.Ordinal));
                if (digits is not null ? !HasNumber(digits) && !Matches(query) :
                    !terms.All(term => Matches(term) || HasNumber(term))) return;
            }
            name = string.IsNullOrWhiteSpace(name) ? number : name.Trim();
            var label = assigned ? "Durchwahl" : Label(kind);
            var item = new QuickDialTarget(source, $"{source}:{id}:{number}", name, label, number);
            // Shared switchboards are valid. Collapse only the same name AND number.
            var person = $"{key}|{name}";
            if (!matches.TryGetValue(person, out var previous) || Priority(item) < Priority(previous))
                matches[person] = item;
        }
    }

    private static int Priority(QuickDialTarget target) => target.Label switch
    {
        "Durchwahl" => target.Source == "Team" ? 0 : 1,
        "Handy" or "Mobil" => 2,
        "Arbeit" or "Festnetz" => 3,
        _ => 4
    };

    private static string Label(string kind) => kind[(kind.LastIndexOf('·') + 1)..].Trim().ToLowerInvariant() switch
    {
        "mobil" or "cell" => "Mobil",
        "handy" or "mobile" or "mobilephone" => "Handy",
        "arbeit" or "work" or "business" => "Arbeit",
        "festnetz" or "phone" or "telephonenumber" => "Festnetz",
        "privat" or "home" => "Privat",
        "durchwahl" or "dw" => "Durchwahl",
        _ => "Telefon"
    };
}
