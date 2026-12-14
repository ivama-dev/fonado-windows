using Fonado.Windows.Accounts;
using Fonado.Windows.Desktop;
using Fonado.Windows.Telephony;

static class QuickDialDirectoryChecks
{
    public static void Run()
    {
        static void Check(bool value, string message) { if (!value) throw new Exception(message); }
        static TeamMember Member(string id, string name, string? number) => new()
        {
            Id = id, Name = name, Number = number, Email = id + "@example.invalid"
        };
        var team = new TeamSnapshot
        {
            TenantId = "firm", SelfUserId = "me",
            Members = [Member("me", "Alex Ich", "500"), Member("a", "Álex Müller", "501"),
                Member("b", "Alex Doppelt", "502"), Member("c", "Jemand anders", "502"),
                Member("d", "Alex Ohne", null), Member("e", "Alex Code", "*89")]
        };
        ContactRow[] contacts = [new("same", "Alex Müller", "0664 123-4567", "Mobil"),
            new("same", "Alex Müller", "01 / 123 4567", "Arbeit"), new("own", "Alex Ich", "500", "Arbeit")];
        ContactRow[] outlook = [new("same", "Alex Müller", "+43 (0) 664 1234567", "Outlook · Mobil"),
            new("second", "Alex Müller", "+436761234567", "Outlook · Mobil")];
        ContactRow[] favorites = [new("team:firm:a", "Alex Müller", "501", "Favorit"),
            new("saved", "Alex Müller", "0043 720 1234567", "Favorit"),
            new("team:old:a", "Alex Alte Firma", "501", "Favorit"),
            new("team:firm:old", "Alex Veraltet", "501", "Favorit")];
        AddressBookContact[] server = [new()
        {
            Id = "same", Name = "Example GmbH, Muster", Company = "Example GmbH", FirstName = "Alex", LastName = "Müller",
            Phones = [new() { Label = "phone", Value = "tel:+43 1 8000-012" },
                new() { Label = "mobilePhone", Value = "0043 (0) 650 222 3344" },
                new() { Label = "phone", Value = "0043 664 1234567" },
                new() { Label = "mobile", Value = "502" }, new() { Label = "mobile", Value = "500" }]
        }];
        QuickDialTarget[] Search(string text, string tenant = "firm", string user = "me") =>
            QuickDialDirectory.Search(text, tenant, user, team, contacts, outlook, favorites, server);
        var all = Search("  MULler  alex ");
        Check(all.Length == 7 && all.Select(t => t.Id).Distinct().Count() == all.Length, "Quick dial lost a target or duplicated a person/number");
        Check(all[0] is { Source: "Team", Label: "Durchwahl", Number: "501" } &&
            all.Skip(1).Take(3).All(t => t.Label is "Mobil" or "Handy") &&
            all.Skip(4).Take(2).All(t => t.Label is "Arbeit" or "Festnetz"), "Extension, mobile and work priority");
        Check(all.All(t => t.Detail.Contains(t.Number) && t.Detail.Contains(t.Source) && t.Detail.Contains(t.Label)) &&
            all.Any(t => t.Source == "Kontakte" && t.Number == "06641234567") &&
            all.Any(t => t.Source == "Outlook" && t.Label == "Mobil" && t.Number == "+436761234567") &&
            all.Any(t => t.Source == "Favoriten" && t.Number == "00437201234567") &&
            all.Any(t => t.Source == "Adressbuch" && t.Label == "Handy" && t.Number == "00436502223344") &&
            all.Any(t => t.Source == "Adressbuch" && t.Label == "Festnetz" && t.Number == "+4318000012"),
            "Quick dial source, label, name or dial format lost");
        Check(Search("Alex").All(t => t.Number is not ("500" or "502") && !t.Name.Contains("Veraltet") && !t.Name.Contains("Alte Firma")),
            "Self, duplicate extension or stale team favorite leaked via another source");
        Check(Search(" ").Length == 0 && Search("Alex", "").Length == 0 && Search("Alex", user: "").Length == 0,
            "Empty query or inactive scope returned targets");
        Check(Search("Alex", "different").All(t => t.Source != "Team" && t.Number != "501") &&
            Search("Alex", user: "other").All(t => t.Source != "Team" && t.Number != "501"), "Cross-scope team result");
        Check(Search("example company").All(t => t is { Source: "Adressbuch", Name: "Alex Müller" }) &&
            Search("example company").Length == 3, "Server result was re-filtered on display name");

        QuickDialTarget[] Local(string text) => QuickDialDirectory.Search(text, "firm", "me", team, contacts, outlook, [], []);
        Check(Local("5")[0].Number == "501" && Local("m")[0].Number == "501" && Local("a@example").Single().Source == "Team",
            "Single character or email search failed");
        Check(Local("01 123").Single().Label == "Arbeit" && Local("alex 676").Single().Source == "Outlook" &&
            Local("0043 (0) 664-123").Single().Number == "06641234567" && Local("+43 664").Single().Number == "06641234567",
            "Formatted, partial or mixed phone search failed");
        Check(Local("Doppelt").Length == 0 && Local("Alex Ich").Length == 0, "Extension excluded only after name matching");
        var invalid = new[] { "*89", "*21*123#", "#100", "123*", "sip:501@example.invalid", "tel:", "", "123\n42" };
        Check(QuickDialDirectory.Search("Code", "firm", "me", null,
            invalid.Select(n => new ContactRow(n, "Code", n, "Mobil")), [], [],
            [new() { Id = "x", Phones = invalid.Select(n => new AddressBookPhone { Value = n }).ToArray() }]).Length == 0,
            "Service code or invalid dial target accepted");
        ContactRow[] shared = [new("x", "Alex A", "0123456789", "Telefon"), new("y", "Alex B", "0123456789", "Arbeit"),
            new("x", "Álex A", "+43123456789", "Mobil")];
        var switchboard = QuickDialDirectory.Search("alex", "firm", "me", null, shared, [], [], []);
        Check(switchboard.Length == 2 && switchboard[0].Label == "Mobil", "Shared switchboard merged different people or lost the mobile label");
        var many = Enumerable.Range(1, 200).Select(i => new ContactRow(i.ToString(), $"Alex {i:D3}", $"012345{i:D3}", "Arbeit"));
        var capped = QuickDialDirectory.Search("alex", "firm", "me", team, many, [], [], server);
        Check(capped.Length == 12 && capped[0].Source == "Team" && capped[1].Label == "Handy" &&
            capped.SequenceEqual(QuickDialDirectory.Search("alex", "firm", "me", team, many.Reverse(), [], [], server)),
            "Late mobile target starved by result cap or ordering unstable");
        Console.WriteLine("PASS: quick dial scope, source labels, ordering, number formats, collisions, service codes and result cap.");
    }
}
