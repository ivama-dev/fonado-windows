#if FONADO_DESIGN_PREVIEW
using Fonado.Windows.Accounts;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using System.Text.Json;

namespace Fonado.Windows;

public sealed partial class MainWindow
{
    private string? addressBookPreviewLog;
    private int addressBookPreviewObservations;
    private CancellationTokenSource? addressBookPreviewLifetime;

    // This entire adapter and its synthetic image are absent from ordinary builds.
    // The existing preview guard prevents account restore, SIP and real tray setup.
    private bool TryInitializeAddressBookPreview()
    {
        var args = Environment.GetCommandLineArgs();
        var light = args.Contains("--preview-addressbook-ui");
        var dark = args.Contains("--preview-addressbook-dark");
        var disabled = args.Contains("--preview-addressbook-disabled");
        var unconfigured = args.Contains("--preview-addressbook-unconfigured");
        var incoming = args.Contains("--preview-addressbook-incoming");
        if (!light && !dark && !disabled && !unconfigured && !incoming)
        {
            // Optional app-owned QA input for launchers that cannot pass arguments.
            // Read at most 65 characters so oversized or unknown fixtures are ignored.
            try
            {
                using var reader = File.OpenText(Path.Combine(AppContext.BaseDirectory, "qa", "addressbook-scenario.txt"));
                var buffer = new char[65];
                var length = reader.ReadBlock(buffer, 0, buffer.Length);
                if (length > 64) return false;
                var scenario = new string(buffer, 0, length).Trim();
                light = scenario == "light"; dark = scenario == "dark"; incoming = scenario == "incoming";
                disabled = scenario == "disabled"; unconfigured = scenario == "unconfigured";
            }
            catch { return false; }
        }
        if (!light && !dark && !disabled && !unconfigured && !incoming) return false;

        RootLayout.RequestedTheme = dark ? ElementTheme.Dark : ElementTheme.Light;
        // Keep the address-book acceptance viewport comparable to the product.
        PreviewCallButton.Visibility = PreviewMiniButton.Visibility = PreviewQuickButton.Visibility = Visibility.Collapsed;
        CompanyName.Text = "Beispiel GmbH · Designvorschau";
        ExtensionLabel.Text = "Deine Nebenstelle: 100";
        try
        {
            var folder = Path.Combine(AppContext.BaseDirectory, "qa"); Directory.CreateDirectory(folder);
            var scenario = incoming ? "incoming" : disabled ? "disabled" : unconfigured ? "unconfigured" : dark ? "dark" : "light";
            addressBookPreviewLog = Path.Combine(folder, "addressbook-preview-" + scenario + ".jsonl");
            File.WriteAllText(addressBookPreviewLog, "");
        }
        catch { addressBookPreviewLog = null; }
        ConfigureAddressBookDirectory(new AddressBookPreviewApi(!disabled, !disabled && !unconfigured, LogAddressBookPreview));
        if (addressBookDirectory is not { } directory) return true;
        directory.Begin(accountId, activeTenant, new()
        {
            TenantId = activeTenant, Enabled = !disabled, Configured = !disabled && !unconfigured,
            ResolveIncoming = !disabled && !unconfigured
        });

        addressBookResetting = true;
        try { AddressBookSearch.Text = "Anita"; }
        finally { addressBookResetting = false; }

        // Use the ordinary navigation path: it confirms the synthetic status
        // synchronously and runs the normal 350-ms debounced search thereafter.
        DesktopNavigation.SelectedItem = disabled ? DialpadTab : AddressBookTab;
        RenderDestination();
        directory.Changed += AddressBookPreviewChanged;
        RootLayout.Loaded += (_, _) => LogAddressBookPreview("loaded");
        RootLayout.SizeChanged += (_, _) => LogAddressBookPreview("size_changed");
        Closed += (_, _) =>
        {
            directory.Changed -= AddressBookPreviewChanged;
            addressBookPreviewLifetime?.Cancel(); addressBookPreviewLifetime?.Dispose();
        };
        LogAddressBookPreview("configured");
        if (incoming && directory.CanResolveIncoming)
        {
            UpdatePhone(new(false, true, true, false, "Eingehender Anruf · Designvorschau", "+431234567",
                CallId: "preview-addressbook-incoming"));
            LogAddressBookPreview("incoming_first_display");
        }
        addressBookPreviewLifetime = new();
        _ = ObserveAddressBookPreviewAsync(addressBookPreviewLifetime.Token);
        return true;
    }

    private void AddressBookPreviewChanged() => LogAddressBookPreview("directory_changed");

    private async Task ObserveAddressBookPreviewAsync(CancellationToken ct)
    {
        try
        {
            await Task.Delay(TimeSpan.FromMilliseconds(1000), ct);
            LogAddressBookPreview("cards_ready");
            await Task.Delay(TimeSpan.FromMilliseconds(600), ct);
            LogAddressBookPreview("late_call_display");
        }
        catch (OperationCanceledException) { }
    }

    private void LogAddressBookPreview(string milestone)
    {
        if (closed || !previewMode || accountId != "preview-user" || activeTenant != "preview-company" ||
            addressBookPreviewLog is null || addressBookPreviewObservations++ >= 100) return;
        try
        {
            var syntheticCall = snapshot.CallId == "preview-addressbook-incoming";
            var record = new
            {
                atUtc = DateTimeOffset.UtcNow, milestone, theme = RootLayout.ActualTheme.ToString(),
                rasterizationScale = RootLayout.XamlRoot?.RasterizationScale,
                logicalWidth = RootLayout.ActualWidth, logicalHeight = RootLayout.ActualHeight,
                cards = addressBookContactCards.Count,
                loadedPhotos = addressBookContactCards.Sum(card => PreviewPictures(card).Count(p => p.ProfilePicture is not null)),
                navigation = AddressBookTab.Visibility.ToString(),
                incoming = syntheticCall && snapshot.Incoming,
                callId = syntheticCall ? snapshot.CallId : null,
                displayedPeer = syntheticCall ? CallPeer.Text : null,
                originalPeer = syntheticCall ? snapshot.Peer : null
            };
            File.AppendAllText(addressBookPreviewLog, JsonSerializer.Serialize(record) + Environment.NewLine);
        }
        catch { /* Optional, synthetic QA observations do not change the preview. */ }
    }

    private static IEnumerable<PersonPicture> PreviewPictures(DependencyObject root)
    {
        if (root is PersonPicture picture) yield return picture;
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            foreach (var child in PreviewPictures(VisualTreeHelper.GetChild(root, i))) yield return child;
    }

    private sealed class AddressBookPreviewApi(bool enabled, bool configured, Action<string> observe) : IAddressBookApi
    {
        public Task<AddressBookStatus> GetAddressBookStatusAsync(string tenant, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            return Task.FromResult(new AddressBookStatus
            {
                TenantId = tenant, Enabled = enabled, Configured = configured,
                ResolveIncoming = enabled && configured
            });
        }

        public async Task<AddressBookSearchResult> SearchAddressBookAsync(string tenant, string query, CancellationToken ct)
        {
            // Extra synthetic latency makes the progress state and async photos
            // observable without touching a server, credentials or SIP engine.
            await Task.Delay(TimeSpan.FromMilliseconds(350), ct);
            if (!enabled || !configured) return new() { TenantId = tenant, Contacts = [], Truncated = false };
            var contacts = PreviewContacts().Append(new AddressBookContact { Id = "quick-test", Name = "Kevin Muster",
                Phones = [new() { Label = "mobile", Value = "+43123450000" }] })
                .Where(c => new[] { c.DisplayName, c.Name, c.Company, c.Email }
                .Concat(c.Phones.Select(p => p.Value)).Any(value => value.Contains(query, StringComparison.OrdinalIgnoreCase))).ToArray();
            var result = new AddressBookSearchResult { TenantId = tenant, Contacts = contacts, Truncated = false };
            result.Validate(tenant);
            return result;
        }

        public async Task<AddressBookLookupResult> LookupAddressBookAsync(string tenant, string number, CancellationToken ct)
        {
            await Task.Delay(TimeSpan.FromMilliseconds(1200), ct);
            var contact = enabled && configured && number == "+431234567" ? PreviewContacts()[0] : null;
            if (contact is not null) contact.Thumbnail = null;
            var result = new AddressBookLookupResult { TenantId = tenant, Contact = contact };
            result.Validate(tenant); observe("lookup_reply");
            return result;
        }

        private static AddressBookContact[] PreviewContacts() =>
        [
            new()
            {
                Id = "1797", Name = "Beispiel GmbH, Anita Muster", FirstName = "Anita", LastName = "Muster",
                Company = "Beispiel GmbH", Email = "anita+buero@example.invalid", Function = "Support",
                Street = "Musterstraße 1", Zip = "4020", City = "Linz", CountryCode = "AT",
                Phones = [new() { Label = "phone", Value = "+43 1 234567" }, new() { Label = "mobile", Value = "+43 676 1234567" }],
                Website = "https://example.invalid/odoo/contacts/1797", Thumbnail = PreviewPhoto
            },
            new()
            {
                Id = "1798", Name = "Beispiel GmbH, Anita Beispiel", Company = "Beispiel GmbH",
                Email = "anita.beispiel@example.invalid", Function = "Buchhaltung", Street = "Beispielgasse 2",
                Street2 = "2. Stock", Zip = "1010", City = "Wien", CountryCode = "AT",
                Phones = [new() { Label = "telephoneNumber", Value = "+43 1 234568" }, new() { Label = "mobilePhone", Value = "+43 676 1234568" }],
                Website = "https://example.invalid/odoo/contacts/1798"
            },
            new()
            {
                Id = "1799", Name = "Anita-Maria Musterfrau mit einem besonders langen Nachnamen",
                FirstName = "Anita-Maria", LastName = "Musterfrau mit einem besonders langen Nachnamen",
                Company = "Beispielunternehmen für Beratung und internationale Zusammenarbeit GmbH",
                Email = "anita-maria.musterfrau+kontakt@beispielunternehmen.example.invalid", Function = "Kundenbetreuung und Projektkoordination",
                Street = "Lange Beispielstraße 123", Street2 = "Haus B · Büro 12", Zip = "5020", City = "Salzburg", CountryCode = "AT",
                Phones = [new() { Label = "phone", Value = "+43 662 123456" }, new() { Label = "mobile", Value = "+43 676 1234569" }],
                Website = "https://example.invalid/"
            },
            new()
            {
                Id = "1800", Name = "Anita Foto-Fallback", FirstName = "Anita", LastName = "Foto-Fallback",
                Company = "Beispiel Services GmbH", Email = "", Function = "Empfang", Street = "Demoweg 3",
                Zip = "4040", City = "Linz", CountryCode = "AT",
                Phones = [new() { Label = "telephoneNumber", Value = "+43 732 123456" }],
                Thumbnail = "not-a-valid-jpeg"
            },
            new()
            {
                Id = "1801", Name = "Anita Mobil", FirstName = "Anita", LastName = "Mobil",
                Company = "", Email = "anita.mobil@example.invalid",
                Phones = [new() { Label = "mobilePhone", Value = "+43 676 1234570" }]
            },
            new()
            {
                Id = "1802", Name = "Anita Büro", FirstName = "Anita", LastName = "Büro",
                Company = "Beispiel Partner KG", Email = "", Function = "Disposition", City = "Graz", CountryCode = "AT",
                Phones = [new() { Label = "phone", Value = "+43 316 123456" }],
                Website = "https://example.invalid/odoo/contacts/1802"
            },
            new()
            {
                Id = "1803", Name = "Beispiel GmbH, Anita Kontakt ohne Rufnummer", Company = "Beispiel GmbH",
                Email = "anita.kontakt@example.invalid", Function = "Organisation", Phones = [],
                Website = "https://example.invalid/kontakt"
            }
        ];

        private const string PreviewPhoto = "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";
    }
}
#endif
