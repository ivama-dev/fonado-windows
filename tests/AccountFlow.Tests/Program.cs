using Fonado.Windows.Accounts;
using System.Net;
using System.Text.Json;
using System.Text;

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

sealed class MemorySessionStore(DeviceSession? value) : IDeviceSessionStore
{
    public DeviceSession? Value { get; private set; } = value;
    public DeviceSession? Load() => Value;
    public void Save(DeviceSession session) => Value = session;
    public void Clear() => Value = null;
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
