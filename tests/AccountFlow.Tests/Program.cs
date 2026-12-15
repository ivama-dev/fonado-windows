using Fonado.Windows.Accounts;
using Fonado.Windows.Telephony;
using System.Net;
using System.Text.Json;
using System.Text;

await EntraChecks.RunAsync(checkDpapi: OperatingSystem.IsWindows() && !args.Contains("--skip-dpapi"));
await EntraPolicyChecks.RunAsync();

static void Check(bool condition, string message) { if (!condition) throw new Exception(message); }
static async Task Reject(Func<Task> work, string message)
{
    try { await work(); } catch (AccountException) { return; }
    throw new Exception(message);
}
var configuration = """
{"status":"ready","tenant_id":"company-1","device_id":"windows-device","schema_version":1,"backend":"asterisk","revision":2,"configuration":{"server":"sip.example.test","domain":"sip.example.test","username":"endpoint-1","authentication_name":"endpoint-1","password":"test-only","transport":"TLS","port":5061,"media_encryption":"SRTP","media_encryption_mandatory":true}}
""";
var metadata = DeviceInformation.Create(" 10.0.26100\r\n", "\u202eDESKTOP-DEMO\0", "0.1.5.0");
Check(metadata.OsVersion == "10.0.26100" && metadata.Hostname == "DESKTOP-DEMO" && metadata.AppVersion == "0.1.5.0", "Device metadata must be readable bounded text");
Check(DeviceInformation.Create("", string.Concat(Enumerable.Repeat("💻", 81)), "").Hostname.EnumerateRunes().Count() == 80, "Device metadata must not split Unicode characters");
var legacyDevice = new PersonalDevice { Id = "legacy", Name = "Früheres Gerät" };
Check(legacyDevice.InformationLabel.Contains("noch nicht erfasst") && !legacyDevice.IsRetired, "Legacy metadata must remain unknown, not invented or retired");
var describedDevice = new PersonalDevice { Id = "demo", Name = "Arbeitsplatz", Platform = "windows", OsVersion = "10.0.26100", Hostname = "DESKTOP-DEMO", AppVersion = "0.1.5.0", LastActiveAt = 1_800_000_000 };
Check(describedDevice.InformationLabel.Contains("Windows 10.0.26100") && describedDevice.InformationLabel.Contains("DESKTOP-DEMO") && describedDevice.InformationLabel.Contains("Zuletzt aktiv"), "Device overview metadata missing");
describedDevice.RetiredAt = 1_800_000_001;
Check(describedDevice.IsRetired && describedDevice.DisplayLabel.Contains("abgemeldet") && describedDevice.InformationLabel.Contains("erneute Anmeldung"), "Archived device must be clearly distinguishable");
legacyDevice.LastActiveAt = long.MaxValue;
Check(legacyDevice.InformationLabel.Contains("Letzte Aktivität noch nicht erfasst"), "Invalid optional timestamp must not crash the device overview");
var handler = new QueueHandler();
using var client = new AccountClient(handler);
handler.Add("account/code", "{\"challenge\":\"email-challenge\"}", request =>
{
    Check(request.Headers.Authorization is null, "Code request must not send a bearer token");
    Check(request.Method == HttpMethod.Post, "Code request must be POST");
});
Check(await client.SendCodeAsync("user@example.test", default) == "email-challenge", "Challenge missing");
handler.Add("account/verify", "{\"token\":\"test-session\"}");
await client.VerifyAsync("email-challenge", "123456", default);
Check(client.SignedIn, "Verify must establish session");
handler.Add("account/me", "{\"id\":\"user-1\",\"email\":\"user@example.test\"}", request =>
    Check(request.Headers.Authorization?.ToString() == "Bearer test-session", "Authenticated request missing token"));
Check((await client.GetAccountAsync(default)).Id == "user-1", "Account failed");
var favoriteLibrary = new CloudFavoriteLibrary([new("ungrouped", "Allgemein", [new("peer-1", "Büro München", "Arbeit", "+43500101")])]);
var snapshot = new CloudFavoriteSnapshot(1, "user-1", 4, favoriteLibrary);
handler.Add("cloud/favorites", JsonSerializer.Serialize(snapshot), request =>
{
    Check(request.Method == HttpMethod.Get && request.Content is null, "Favorites read must use GET");
    Check(request.Headers.Authorization?.ToString() == "Bearer test-session", "Personal favorites require authentication");
});
Check((await client.ReadFavoritesAsync(default)).Validate("user-1").Library.Same(favoriteLibrary), "Favorites snapshot decode failed");
handler.Add("cloud/favorites", JsonSerializer.Serialize(snapshot), request =>
{
    Check(request.Method == HttpMethod.Post && request.Headers.Authorization?.ToString() == "Bearer test-session",
        "Favorites writes must use authenticated POST");
    var body = request.Content!.ReadAsStringAsync().GetAwaiter().GetResult();
    using var data = JsonDocument.Parse(body);
    Check(data.RootElement.GetProperty("expected_revision").GetInt64() == 3, "Favorites CAS missing");
    Check(data.RootElement.EnumerateObject().Count() == 2 &&
        data.RootElement.GetProperty("library").GetRawText() == JsonSerializer.Serialize(favoriteLibrary, CloudFavoriteLibrary.WireJson) &&
        Encoding.UTF8.GetByteCount(body) == request.Content.Headers.ContentLength, "Invalid favorites POST body or length");
    Check(!body.Contains("tenant_id") && !body.Contains("user_id"), "Client must not select another favorites owner");
    Check(body.Contains("Büro München"), "Transport must preserve compact UTF-8 budget");
});
Check((await client.WriteFavoritesAsync(3, favoriteLibrary, default)).Library.Same(favoriteLibrary), "Favorites write failed");
handler.Add("cloud/favorites", "{}", status: HttpStatusCode.Conflict);
try { await client.WriteFavoritesAsync(3, favoriteLibrary, default); throw new Exception("Missing CAS conflict"); }
catch (FavoriteSyncConflict) { }
Check(client.SignedIn, "Revision conflict must not expire the account");
Console.WriteLine("PASS: authenticated personal favorites wire format, UTF-8 and CAS conflict transport.");
handler.Add("cloud/me", "{\"tenants\":[{\"id\":\"company-1\",\"name\":\"Firma\",\"extension\":\"101\",\"trial\":{\"expired\":false}}]}");
var membership = (await client.GetMembershipsAsync(default)).Single();
Check(membership.CanProvision && membership.Extension == "101", "Membership decode failed");
handler.Add("cloud/device-configuration", configuration, request =>
{
    var body = request.Content!.ReadAsStringAsync().GetAwaiter().GetResult();
    using var data = JsonDocument.Parse(body);
    Check(data.RootElement.GetProperty("device_id").GetString() == "windows-device", "Wrong device");
    Check(data.RootElement.GetProperty("sip_engine").GetString() == "liblinphone", "Windows must explicitly request its fixed SDK");
    Check(data.RootElement.GetProperty("device_name").GetString() == "Fonado auf Windows", "Provisioning must identify the Windows app by name");
    Check(data.RootElement.GetProperty("device_type").GetString() == "desktop_app", "Windows must not be enrolled as a desk phone");
    Check(data.RootElement.GetProperty("device_platform").GetString() == "windows", "Device platform missing");
    foreach (var field in new[] { "device_os_version", "device_hostname", "device_app_version" })
        Check(data.RootElement.GetProperty(field).GetString() is { Length: > 0 and <= 80 }, "Device overview metadata missing or oversized: " + field);
    Check(!data.RootElement.TryGetProperty("last_active_at", out _) && !data.RootElement.TryGetProperty("device_last_active_at", out _), "Activity timestamps belong to the server");
    Check(data.RootElement.GetProperty("capabilities").GetArrayLength() == 2, "Capabilities missing");
    Check(!body.Contains("push_token"), "Windows must not enroll iOS push");
});
var sip = await client.ProvisionAsync(membership, "windows-device", default);
Check(sip.Password == "test-only", "Provisioned credentials missing");
sip.ClearSecrets();
Check(sip.Password.Length == 0, "Secret reference not cleared");
foreach (var bad in new[] {
    configuration.Replace("company-1", "other-company"),
    configuration.Replace("windows-device", "other-device"),
    configuration.Replace("\"TLS\"", "\"UDP\""),
    configuration.Replace("\"schema_version\":1", "\"schema_version\":2"),
    configuration.Replace("\"configuration\":", "\"sip_engine\":{\"engine\":\"unsupported\"},\"configuration\":"),
    configuration.Replace("\"media_encryption_mandatory\":true", "\"media_encryption_mandatory\":false") })
{
    handler.Add("cloud/device-configuration", bad);
    await Reject(() => client.ProvisionAsync(membership, "windows-device", default), "Unsafe configuration accepted");
}
await Reject(() => client.ProvisionAsync(new Membership { Id = "none" }, "windows-device", default), "Unassigned membership accepted");
handler.Add("account/me", "{}", status: HttpStatusCode.Unauthorized);
await Reject(() => client.GetAccountAsync(default), "401 accepted");
Check(!client.SignedIn, "401 must clear session");
handler.Add("account/password", "{\"token\":\"password-session\"}");
await client.PasswordAsync("user@example.test", "test-only", default);
Check(client.SignedIn, "Password login failed");
handler.Add("cloud/device-configuration", "{\"error\":\"untrusted-service-detail-test-only\"}", status: HttpStatusCode.BadRequest);
try
{
    await client.ProvisionAsync(membership, "windows-device", default);
    throw new Exception("Rejected provisioning accepted");
}
catch (AccountException ex)
{
    Check(ex.StatusCode == 400, "Provisioning rejection must retain its HTTP status");
    Check(ex.Message.Contains("Nebenstelle") && ex.Message.Contains("Gerätezuordnung"), "Provisioning rejection needs setup guidance");
    Check(!ex.Message.Contains("Code") && !ex.Message.Contains("untrusted-service-detail"), "Provisioning must not recommend a login code or expose raw service details");
}
Check(client.SignedIn, "Provisioning rejection must preserve the authenticated account");
handler.Add("cloud/device-configuration", "{\"code\":\"device_limit_reached\",\"error\":\"untrusted-service-detail-test-only\"}", status: HttpStatusCode.Conflict);
try
{
    await client.ProvisionAsync(membership, "windows-device", default);
    throw new Exception("Device quota rejection accepted");
}
catch (AccountException ex)
{
    Check(ex.ServiceCode == "device_limit_reached" && ex.StatusCode == 409 && !ex.SessionExpired, "Device quota classification wrong");
    Check(ex.Message.Contains("Gerätelimit") && !ex.Message.Contains("untrusted-service-detail"), "Quota needs safe actionable guidance");
}
Check(client.SignedIn, "Device quota must not sign out a valid account");
foreach (var failureBody in new[] { "{\"code\":\"<unsafe-code>\"}", "{\"code\":\"device_limit_reached\",\"padding\":\"" + new string('x', 5000) + "\"}", "not JSON" })
{
    handler.Add("cloud/device-configuration", failureBody, status: HttpStatusCode.Conflict);
    try { await client.ProvisionAsync(membership, "windows-device", default); throw new Exception("Invalid error body accepted"); }
    catch (AccountException ex)
    {
        Check(ex.ServiceCode is null && !ex.Message.Contains("Gerätelimit") && !ex.Message.Contains("unsafe-code"), "Unknown, malformed or oversized server error details must be ignored");
    }
}
client.SignOut();
Check(!client.SignedIn, "Sign out failed");
handler.Add("account/verify", "{\"token\":\"\"}");
await Reject(() => client.VerifyAsync("c", "123456", default), "Empty token accepted");
Check(!client.SignedIn, "Invalid token established session");
handler.Add("account/code", "{}", status: HttpStatusCode.BadRequest);
try
{
    await client.SendCodeAsync("user@example.test", default);
    throw new Exception("Invalid code request accepted");
}
catch (AccountException ex)
{
    Check(ex.Message.Contains("Code"), "Code requests must retain their own input guidance");
}
handler.Add("account/code", "{}", status: HttpStatusCode.Forbidden);
try
{
    await client.SendCodeAsync("user@example.test", default);
    throw new Exception("Password-only account accepted code request");
}
catch (AccountException ex)
{
    Check(ex.Message.Contains("Mit Passwort anmelden"), "Password-only account needs actionable guidance");
}
Check(handler.Remaining == 0, "Not all responses consumed");
var rememberedDeviceId = "2c67f34b-f39e-40d5-adcf-164cfe5c8e2d";
var rememberedHandler = new QueueHandler();
var rememberedStore = new MemorySessionStore(new DeviceSession
{
    Token = new string('a', 32), RefreshToken = new string('b', 32), DeviceId = rememberedDeviceId,
    UserId = "user-1", Email = "user@example.test", ExpiresAt = DateTimeOffset.UtcNow.AddHours(1).ToUnixTimeSeconds(),
    DeviceExpiresAt = DateTimeOffset.UtcNow.AddDays(1).ToUnixTimeSeconds()
});
using (var rememberedClient = new AccountClient(rememberedHandler, rememberedStore, rememberedDeviceId))
{
    Check(rememberedClient.Restore() && rememberedClient.CanRenew, "Synthetic remembered session missing");
    rememberedHandler.Add("cloud/device-configuration", "{\"code\":\"device_reauthentication_required\",\"error\":\"test-only-detail\"}", status: HttpStatusCode.Unauthorized);
    try { await rememberedClient.ProvisionAsync(membership, rememberedDeviceId, default); throw new Exception("Retired device accepted old session"); }
    catch (AccountException ex)
    {
        Check(ex.SessionExpired && ex.ServiceCode == "device_reauthentication_required" && ex.Message.Contains("erneut an"), "Retired device needs a new sign-in");
    }
    Check(!rememberedClient.SignedIn && rememberedStore.Value is null, "Retired device must clear its cached account grant");
    Check(rememberedHandler.Remaining == 0 && !rememberedHandler.RequestPaths.Contains("/v1/account/device/refresh"), "Retired-device rejection must not be bypassed by automatic refresh");
}
foreach (var path in new[] { "/v1/account/code", "/v1/account/verify", "/v1/account/password", "/v1/account/me", "/v1/cloud/me", "/v1/cloud/device-configuration" })
    Check(handler.RequestPaths.Contains(path), "Missing real API request coverage: " + path);
Console.WriteLine("PASS: exact Fonado HTTPS API host for email/password authentication and provisioning; device/tenant isolation, TLS/SRTP validation and session expiry.");

// The address book uses the account session and a company-scoped common
// Odoo/LDAP contract; these fixtures never contact a service or launch apps.
Check(AddressBookQuery.TryNormalize("  Anita  ", out var trimmedQuery) && trimmedQuery == "Anita", "Address-book query must trim once before sending");
Check(AddressBookQuery.TryNormalize("😀😀", out _), "Unicode characters must be counted as scalars, not UTF-16 units");
Check(AddressBookQuery.TryNormalize(string.Concat(Enumerable.Repeat("😀", 128)), out _), "128 Unicode scalar query must be accepted");
foreach (var query in new[] { "", "  ", "x", "ab\0cd", "ab\ncd", new string('x', 129), string.Concat(Enumerable.Repeat("😀", 129)), "\ud800a" })
    Check(!AddressBookQuery.TryNormalize(query, out _), "Invalid address-book query accepted");

var addressBookContactJson = """
{"id":"1797","name":"Beispiel GmbH, Anita Muster","first_name":"Anita","last_name":"Muster","company":"Beispiel GmbH","email":"anita+buero@example.invalid","function":"Support","street":"Musterstraße 1","street2":"2. Stock","zip":"4020","city":"Linz","country_code":"AT","phones":[{"label":"phone","value":"+43 1 234567"},{"label":"mobile","value":"+43 676 1234567"}],"website":"https://example.invalid/odoo/contacts/1797","thumbnail":"invalid-image"}
""";
var addressBookSearchJson = "{\"tenant_id\":\"company-1\",\"contacts\":[" + addressBookContactJson + "],\"truncated\":false}";
var addressBookStatusJson = "{\"tenant_id\":\"company-1\",\"enabled\":true,\"configured\":true,\"resolve_incoming\":true}";
var addressBookHandler = new QueueHandler();
using (var addressBookClient = new AccountClient(addressBookHandler))
{
    addressBookHandler.Add("account/verify", "{\"token\":\"addressbook-session\"}");
    await addressBookClient.VerifyAsync("addressbook-challenge", "123456", default);
    addressBookHandler.Add("cloud/me", "{\"tenants\":[{\"id\":\"company-1\",\"name\":\"Firma\",\"addressbook\":{\"enabled\":true,\"configured\":false,\"resolve_incoming\":false}},{\"id\":\"company-2\",\"name\":\"Andere Firma\"}]}");
    var membershipsWithDirectory = await addressBookClient.GetMembershipsAsync(default);
    Check(membershipsWithDirectory[0].AddressBook is { Enabled: true, CanSearch: false }, "Membership addressbook flags must deserialize with the shared wire name");
    Check(membershipsWithDirectory[1].AddressBook is null, "Missing membership address book must remain unavailable");
    addressBookHandler.Add("cloud/addressbook/status", addressBookStatusJson, request =>
    {
        Check(request.Headers.Authorization?.ToString() == "Bearer addressbook-session", "Address-book status must use the existing Fonado bearer token");
        using var body = JsonDocument.Parse(request.Content!.ReadAsStringAsync().GetAwaiter().GetResult());
        Check(body.RootElement.GetProperty("tenant_id").GetString() == "company-1" && body.RootElement.EnumerateObject().Count() == 1, "Status request must contain only the selected tenant");
    });
    Check((await addressBookClient.GetAddressBookStatusAsync("company-1", default)).CanResolve, "Enabled/configured incoming lookup policy missing");
    addressBookHandler.Add("cloud/addressbook/status", addressBookStatusJson.Replace("\"enabled\":true", "\"enabled\":false"));
    Check(!(await addressBookClient.GetAddressBookStatusAsync("company-1", default)).CanSearch, "Disabled company cannot search even if configuration exists");
    addressBookHandler.Add("cloud/addressbook/search", addressBookSearchJson, request =>
    {
        using var body = JsonDocument.Parse(request.Content!.ReadAsStringAsync().GetAwaiter().GetResult());
        Check(body.RootElement.GetProperty("tenant_id").GetString() == "company-1" && body.RootElement.GetProperty("query").GetString() == "Anita", "Search must bind tenant and trimmed query");
    });
    var found = (await addressBookClient.SearchAddressBookAsync("company-1", " Anita ", default)).Contacts.Single();
    Check(found.DisplayName == "Anita Muster" && found.Company == "Beispiel GmbH" && found.Function == "Support", "Extended Odoo fields must stay separate from the title");
    Check(found.AddressLabel.Contains("Musterstraße 1") && found.AddressLabel.Contains("4020 Linz") && found.AddressLabel.EndsWith("AT"), "Optional address components missing");
    Check(found.Phones.Select(p => p.DisplayLabel).SequenceEqual(new[] { "Festnetz", "Handy" }), "Odoo phone labels must be localized by kind");
    Check(AddressBookContact.PhoneLabel("telephoneNumber") == "Festnetz" && AddressBookContact.PhoneLabel("mobilePhone") == "Handy", "LDAP phone labels must share the same actions");
    Check(new AddressBookContact { Name = "Beispiel GmbH, Anita Muster", Company = "Beispiel GmbH" }.DisplayName == "Anita Muster", "Legacy display name must remove repeated company prefix");
    Check(new AddressBookContact { Name = "Beispiel GmbH", Company = "Beispiel GmbH" }.DisplayName == "Beispiel GmbH", "Company-only contact must retain its title");
    var opaqueIdContact = new AddressBookContact { Id = "opaque id ", Name = "Muster" }; opaqueIdContact.Validate();
    Check(opaqueIdContact.Id == "opaque id ", "Company-scoped contact IDs are opaque and must not be rewritten");
    addressBookHandler.Add("cloud/addressbook/search", addressBookSearchJson.Replace("\"thumbnail\":\"invalid-image\"", "\"thumbnail\":" + JsonSerializer.Serialize(new string('A', 16_001))));
    Check((await addressBookClient.SearchAddressBookAsync("company-1", "Anita", default)).Contacts.Single().Thumbnail is null, "Oversized optional image must fall back, not reject contacts");
    var minimalLdap = "{\"tenant_id\":\"company-1\",\"contacts\":[{\"id\":\"ldap-1\",\"name\":\"LDAP Muster\",\"company\":\"\",\"email\":\"\",\"phones\":[]}],\"truncated\":true}";
    addressBookHandler.Add("cloud/addressbook/search", minimalLdap);
    var ldap = await addressBookClient.SearchAddressBookAsync("company-1", "LDAP", default);
    Check(ldap.Truncated == true && ldap.Contacts.Single().DisplayName == "LDAP Muster" && ldap.Contacts.Single().AddressLabel == "", "Minimal shared LDAP contract must not require Odoo-only fields");
    addressBookHandler.Add("cloud/addressbook/lookup", "{\"tenant_id\":\"company-1\",\"contact\":null}", request =>
    {
        using var body = JsonDocument.Parse(request.Content!.ReadAsStringAsync().GetAwaiter().GetResult());
        Check(body.RootElement.GetProperty("number").GetString() == "+431234567" && body.RootElement.GetProperty("tenant_id").GetString() == "company-1", "Lookup request lost number/company binding");
    });
    Check((await addressBookClient.LookupAddressBookAsync("company-1", "+431234567", default)).Contact is null, "No/ambiguous lookup match is expected, not an error");
    addressBookHandler.Add("cloud/addressbook/lookup", "{\"tenant_id\":\"company-1\",\"contact\":" + addressBookContactJson + "}");
    Check((await addressBookClient.LookupAddressBookAsync("company-1", "+431234567", default)).Contact is { DisplayName: "Anita Muster", Thumbnail: null }, "Lookup must retain text but never an unexpected image");
    foreach (var endpoint in new[] { "status", "search", "lookup" })
    {
        var good = endpoint == "status" ? addressBookStatusJson : endpoint == "search" ? addressBookSearchJson : "{\"tenant_id\":\"company-1\",\"contact\":null}";
        addressBookHandler.Add("cloud/addressbook/" + endpoint, good.Replace("company-1", "company-2"));
        await Reject(() => endpoint == "status" ? (Task)addressBookClient.GetAddressBookStatusAsync("company-1", default) : endpoint == "search" ? addressBookClient.SearchAddressBookAsync("company-1", "Anita", default) : addressBookClient.LookupAddressBookAsync("company-1", "+431234567", default), "Cross-company address-book response accepted");
    }
    addressBookHandler.Add("cloud/addressbook/status", "{\"tenant_id\":\"company-1\",\"enabled\":true,\"configured\":true}");
    await Reject(() => addressBookClient.GetAddressBookStatusAsync("company-1", default), "Incomplete policy accepted");
    addressBookHandler.Add("cloud/addressbook/search", addressBookSearchJson.Replace(",\"truncated\":false", ""));
    await Reject(() => addressBookClient.SearchAddressBookAsync("company-1", "Anita", default), "Missing truncation signal accepted");
    addressBookHandler.Add("cloud/addressbook/lookup", "{\"tenant_id\":\"company-1\"}");
    await Reject(() => addressBookClient.LookupAddressBookAsync("company-1", "+431234567", default), "Missing lookup contract accepted as no match");
    addressBookHandler.Add("cloud/addressbook/search", "{\"tenant_id\":\"company-1\",\"contacts\":[" + string.Join(",", Enumerable.Range(1, 101).Select(id => "{\"id\":\"" + id + "\",\"name\":\"Muster\",\"company\":\"\",\"email\":\"\",\"phones\":[]}")) + "],\"truncated\":false}");
    await Reject(() => addressBookClient.SearchAddressBookAsync("company-1", "Muster", default), "More than 100 LDAP/Odoo results accepted");
    foreach (var badQuery in new[] { "x", "ab\0cd", string.Concat(Enumerable.Repeat("😀", 129)) })
        await Reject(() => addressBookClient.SearchAddressBookAsync("company-1", badQuery, default), "Invalid query reached HTTP");
    Check(addressBookHandler.Remaining == 0, "Address-book response fixture was not fully consumed");
}

var mailto = AddressBookContactActions.MailtoUri("anita+buero@example.invalid");
Check(mailto is not null && mailto.AbsoluteUri == "mailto:anita%2Bbuero@example.invalid" && mailto.Query.Length == 0 && mailto.Fragment.Length == 0, "Mail draft must encode plus and contain exactly one recipient, without headers");
foreach (var invalidEmail in new[] { "", "anita@example.invalid,bob@example.invalid", "anita@example.invalid;bob@example.invalid", "Anita <anita@example.invalid>", "anita@example.invalid\r\nBcc: other@example.invalid", "anita@example.invalid?cc=other@example.invalid" })
    Check(AddressBookContactActions.MailtoUri(invalidEmail) is null, "Unsafe recipient or injected header accepted");
var directOdoo = AddressBookContactActions.WebsiteUri("https://example.invalid/odoo/contacts/1797");
Check(directOdoo is not null && directOdoo.AbsoluteUri == "https://example.invalid/odoo/contacts/1797" && AddressBookContactActions.WebsiteLabel(directOdoo) == "In Odoo öffnen", "Direct backend Odoo URL must be kept unchanged");
var regularWebsite = AddressBookContactActions.WebsiteUri("http://example.invalid/company");
Check(regularWebsite is not null && AddressBookContactActions.WebsiteLabel(regularWebsite) == "Website öffnen", "Regular HTTP website must not be relabeled as an Odoo contact");
foreach (var invalidWebsite in new[] { "javascript:alert(1)", "mailto:anita@example.invalid", "file:///C:/test", "https://user:password@example.invalid/odoo/contacts/1797", "https:///missing-host", "https://example.invalid/\r\nheader" })
    Check(AddressBookContactActions.WebsiteUri(invalidWebsite) is null, "Unsafe address-book URL accepted");

var renewalDirectoryHandler = new QueueHandler();
var renewalDirectoryStore = new MemorySessionStore(new DeviceSession { Token = new string('a', 32), RefreshToken = new string('b', 32), DeviceId = rememberedDeviceId, UserId = "user-1", Email = "user@example.test", ExpiresAt = DateTimeOffset.UtcNow.AddHours(1).ToUnixTimeSeconds(), DeviceExpiresAt = DateTimeOffset.UtcNow.AddDays(1).ToUnixTimeSeconds() });
using (var renewingDirectoryClient = new AccountClient(renewalDirectoryHandler, renewalDirectoryStore, rememberedDeviceId))
{
    Check(renewingDirectoryClient.Restore(), "Remembered address-book session missing");
    renewalDirectoryHandler.Add("cloud/addressbook/status", "{}", status: HttpStatusCode.Unauthorized);
    renewalDirectoryHandler.Add("account/device/refresh", JsonSerializer.Serialize(new { token = new string('c', 32), refresh_token = new string('d', 32), device_id = rememberedDeviceId, user_id = "user-1", email = "user@example.test", expires_at = DateTimeOffset.UtcNow.AddHours(1).ToUnixTimeSeconds(), device_expires_at = DateTimeOffset.UtcNow.AddDays(1).ToUnixTimeSeconds() }));
    renewalDirectoryHandler.Add("cloud/addressbook/status", addressBookStatusJson, request => Check(request.Headers.Authorization?.Parameter == new string('c', 32), "Address-book retry must use the renewed Fonado token"));
    Check((await renewingDirectoryClient.GetAddressBookStatusAsync("company-1", default)).CanSearch && renewingDirectoryClient.SignedIn, "Address book must share existing refresh behavior");
    Check(renewalDirectoryHandler.Remaining == 0, "Renewal response fixture not consumed");
}
using (var delayedDirectoryHandler = new DelayedAddressBookHandler(addressBookSearchJson))
using (var delayedDirectoryClient = new AccountClient(delayedDirectoryHandler))
{
    await delayedDirectoryClient.VerifyAsync("directory-challenge", "123456", default);
    var oldSearch = delayedDirectoryClient.SearchAddressBookAsync("company-1", "Anita", default);
    await delayedDirectoryHandler.Entered.Task;
    delayedDirectoryClient.SignOut();
    await delayedDirectoryClient.VerifyAsync("directory-challenge", "123456", default);
    delayedDirectoryHandler.Release.TrySetResult(true);
    try { await oldSearch; throw new Exception("A late search crossed a logout/re-login boundary"); }
    catch (OperationCanceledException) { }
}
Console.WriteLine("PASS: shared Odoo/LDAP address-book API, Unicode query bounds, tenant/session isolation, refresh, optional fields/images and safe single-recipient mailto/HTTP(S) actions.");

sealed class MemorySessionStore(DeviceSession? value) : IDeviceSessionStore
{
    public DeviceSession? Value { get; private set; } = value;
    public DeviceSession? Load() => Value;
    public void Save(DeviceSession session) => Value = session;
    public void Clear() => Value = null;
}

sealed class DelayedAddressBookHandler(string searchResponse) : HttpMessageHandler
{
    public TaskCompletionSource<bool> Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public TaskCompletionSource<bool> Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        ApiRequestAssertions.Check(request);
        if (request.RequestUri!.AbsolutePath == "/v1/account/verify")
            return new(HttpStatusCode.OK) { Content = new StringContent("{\"token\":\"delayed-test-session\"}") };
        if (request.RequestUri.AbsolutePath != "/v1/cloud/addressbook/search") throw new Exception("Unexpected delayed request");
        Entered.TrySetResult(true);
        await Release.Task; // Intentionally ignores cancellation to exercise stale-reply defenses.
        return new(HttpStatusCode.OK) { Content = new StringContent(searchResponse) };
    }
}

sealed class QueueHandler : HttpMessageHandler
{
    private readonly Queue<(string Path, string Json, Action<HttpRequestMessage>? Check, HttpStatusCode Status)> queue = new();
    public readonly HashSet<string> RequestPaths = [];
    public int Remaining => queue.Count;
    public void Add(string path, string json, Action<HttpRequestMessage>? check = null, HttpStatusCode status = HttpStatusCode.OK)
        => queue.Enqueue((path, json, check, status));
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ApiRequestAssertions.Check(request);
        RequestPaths.Add(request.RequestUri!.AbsolutePath);
        if (request.Method == HttpMethod.Post)
        {
            // The Python account service rejects POST bodies without Content-Length.
            var length = request.Content?.Headers.ContentLength;
            if (length is null or <= 0) throw new Exception("POST must declare Content-Length before serialization");
            var bytes = request.Content!.ReadAsByteArrayAsync(cancellationToken).GetAwaiter().GetResult();
            if (length != bytes.Length) throw new Exception("Content-Length must match UTF-8 byte length");
            if (request.Content.Headers.ContentType?.MediaType != "application/json") throw new Exception("JSON content type required");
        }
        var next = queue.Dequeue();
        if (request.RequestUri!.AbsolutePath != "/v1/" + next.Path) throw new Exception("Wrong endpoint");
        next.Check?.Invoke(request);
        return Task.FromResult(new HttpResponseMessage(next.Status) { Content = new StringContent(next.Json) });
    }
}
