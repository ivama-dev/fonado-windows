using Fonado.Windows.Accounts;
using Fonado.Windows.Telephony;
using Fonado.Windows.Desktop;
using System.Net;
using System.Text.Json;
using System.Text;

if (args is ["--session-restart-child", var testId]) return SessionRestartTests.Child(testId);

static void Check(bool value, string message) { if (!value) throw new Exception(message); }
static async Task Reject(Func<Task> action) { try { await action(); } catch (AccountException) { return; } throw new Exception("Unsafe response accepted"); }
var json = new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower };
var device = "b1eaf427-ef75-4e62-9730-c8433f07c829";
DeviceSession Session(string token = "a", string refresh = "b") => new() { Token = new(token[0], 43), RefreshToken = new(refresh[0], 43), DeviceId = device, UserId = "user-A", Email = "user@example.invalid", ExpiresAt = DateTimeOffset.UtcNow.AddMinutes(5).ToUnixTimeSeconds(), DeviceExpiresAt = DateTimeOffset.UtcNow.AddDays(30).ToUnixTimeSeconds() };
var summary = "{\"id\":\"user-A\",\"email\":\"user@example.invalid\"}";
var folder = Path.Combine(Path.GetTempPath(), "fonado-desktop-tests-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(folder);
try
{
    StartupTests.Run(Check);
    WindowGeometryTests.Run(Check);
    await StartupRecoveryTests.Run(Check);
    await RotationRecoveryTests.Run(Check);
    await SessionPersistenceTests.Run(Check);
    var desktopStore = new DesktopSettingsStore(folder);
    Check(desktopStore.Load().MinimizeToTray, "Tray mode not enabled by default");
    desktopStore.Save(new(MinimizeToTray: false));
    Check(!new DesktopSettingsStore(folder).Load().MinimizeToTray, "Desktop mode lost after restart");
    var desktopPath = Path.Combine(folder, "desktop-settings.json");
    File.WriteAllText(desktopPath, "{\"Version\":1,\"MinimizeToTray\":false,\"StartWithWindows\":false,\"StartMinimized\":false,\"StartupInitialized\":true}");
    var legacyDesktop = new DesktopSettingsStore(folder).Load();
    Check(legacyDesktop.ContentZoomPercent == 100 && !legacyDesktop.MinimizeToTray && !legacyDesktop.StartWithWindows &&
        !legacyDesktop.StartMinimized && legacyDesktop.StartupInitialized, "Legacy zoom migration changed startup preferences");
    for (var percent = 75; percent <= 150; percent += 5)
    {
        Check(DesktopSettings.IsSupportedContentZoom(percent), "Supported zoom rejected");
        var zoomStore = new DesktopSettingsStore(folder); zoomStore.Load();
        var next = legacyDesktop with { ContentZoomPercent = percent, StartMinimized = percent == 125 };
        zoomStore.Save(next);
        Check(new DesktopSettingsStore(folder).Load() == next, "Zoom or other settings lost after restart");
    }
    foreach (var percent in new[] { int.MinValue, 0, 70, 74, 76, 84, 99, 101, 124, 149, 151, 155, int.MaxValue })
        Check(!DesktopSettings.IsSupportedContentZoom(percent), "Unsupported zoom accepted");
    File.WriteAllText(desktopPath, "{\"Version\":1,\"MinimizeToTray\":false,\"StartWithWindows\":false,\"StartMinimized\":false,\"StartupInitialized\":true,\"ContentZoomPercent\":175}");
    var fallbackStore = new DesktopSettingsStore(folder); var fallback = fallbackStore.Load();
    Check(fallback == legacyDesktop && File.ReadAllText(desktopPath).Contains("175"),
        "Unsupported numeric zoom did not fall back without changing startup preferences or the original file");
    fallbackStore.Save(fallback);
    var beforeInvalidZoomSave = File.ReadAllText(desktopPath);
    try { fallbackStore.Save(fallback with { ContentZoomPercent = 101 }); throw new Exception("Unsupported zoom saved"); }
    catch (ArgumentOutOfRangeException) { }
    Check(File.ReadAllText(desktopPath) == beforeInvalidZoomSave, "Rejected zoom save changed stored preferences");
    Console.WriteLine("PASS: content zoom defaults, legacy startup preferences, exact supported sizes, restart persistence and unsupported-value fallback.");
    File.WriteAllText(desktopPath, "{\"Version\":2,\"MinimizeToTray\":true}");
    var invalidDesktop = new DesktopSettingsStore(folder);
    try { invalidDesktop.Load(); throw new Exception("Unsupported settings accepted"); } catch (InvalidDataException) { }
    try { invalidDesktop.Save(new()); throw new Exception("Damaged settings overwritten"); } catch (InvalidOperationException) { }
    Check(File.ReadAllText(desktopPath).Contains("\"Version\":2"), "Unsupported settings destroyed");
    Check(Directory.GetFiles(folder, "*.tmp").Length == 0, "Desktop temporary files leaked");
    Check(TrayPresentation.ShouldHideOnMinimize(true, true, true, true, false, false), "Minimized window not hidden");
    foreach (var mode in new[] { (false,true,true,true,false,false), (true,false,true,true,false,false), (true,true,false,true,false,false),
        (true,true,true,false,false,false), (true,true,true,true,true,false), (true,true,true,true,false,true) })
        Check(!TrayPresentation.ShouldHideOnMinimize(mode.Item1,mode.Item2,mode.Item3,mode.Item4,mode.Item5,mode.Item6), "Unsafe hide policy");
    var idle = new SipSnapshot(true, false, false, false, "Registriert", "");
    QuickAccessChecks.Run();
    QuickDialDirectoryChecks.Run();
    await QuickDialSearchChecks.Run();
    TrayIdentityChecks.Run();
    Check(TrayPresentation.From(idle, "").Kind == TrayStatusKind.Ready, "Ready icon wrong");
    Check(TrayPresentation.From(idle with { Registered = false }, "Nicht angemeldet").Status == "Nicht angemeldet", "Signed-out tray status stale");
    Check(TrayPresentation.From(idle with { DoNotDisturb = true }, "").Kind == TrayStatusKind.DoNotDisturb, "DND badge missing");
    var talking = idle with { InCall = true, Active = true, Peer = "Alex Beispiel", DoNotDisturb = true };
    Check(TrayPresentation.From(talking, "").Kind == TrayStatusKind.Call, "DND hid active call");
    Check(TrayPresentation.From(talking with { Registered = false }, "").Kind == TrayStatusKind.Call, "Registration interruption hid call");
    Check(TrayPresentation.From(talking with { Muted = true }, "").Kind == TrayStatusKind.Muted, "Muted feedback missing");
    Check(TrayPresentation.From(talking with { Muted = true, Held = true }, "").Kind == TrayStatusKind.Held, "Held state priority wrong");
    Check(TrayPresentation.From(talking with { Incoming = true }, "").Kind == TrayStatusKind.Ringing, "Incoming priority wrong");
    var quietIncoming = TrayPresentation.From(talking with { Incoming = true, VisualOnly = true }, "");
    Check(quietIncoming.Kind == TrayStatusKind.Ringing && quietIncoming.Tooltip.Contains(SipSnapshot.TeamsAlert),
        "A visual Teams alert must keep the incoming-call icon and explain the missing ringtone.");
    Check(TrayPresentation.From(talking with { Active = false }, "").Kind == TrayStatusKind.Calling, "Outgoing setup falsely shown as connected call");
    Check(TrayPresentation.From(talking, "", "1:24").Tooltip.Contains("Alex Beispiel · 1:24"), "Call details missing");
    var scopedTip = TrayPresentation.From(idle, "", company: "Firma & Co", extension: "Nebenstelle: 101", profile: "Büro").Tooltip;
    Check(scopedTip.Contains("Firma & Co") && scopedTip.Contains("101") && scopedTip.Contains("Büro"), "Tray account/profile details missing");
    var longTip = TrayPresentation.From(talking with { Peer = new string('x', 105) + "😀" }, "", "1:24").Tooltip;
    Check(longTip.Length <= 127 && !char.IsHighSurrogate(longTip[^1]), "Tooltip truncation broke a Unicode character");
    Check(TrayPresentation.Clean("A\r\nB\0").Equals("AB"), "Unsafe menu text retained");
    var background = Enumerable.Repeat((byte)180, 32 * 32 * 4).ToArray(); var unchanged = background.ToArray();
    var generated = Enum.GetValues<TrayStatusKind>().Select(k => StatusBadgePixels.Draw(k, 32)).ToArray();
    Check(generated.Select(Convert.ToHexString).Distinct().Count() == generated.Length, "Status glyphs indistinguishable");
    Check(generated.All(p => p[3] == 0 && p[(16 * 32 + 16) * 4 + 3] == 255), "Badge transparency wrong");
    Check(StatusBadgePixels.Draw(TrayStatusKind.Ready, 32, background).Take(16).SequenceEqual(background.Take(16)) && background.SequenceEqual(unchanged), "Brand pixels or caller buffer changed");
    foreach (var size in new[] { 0, 15, 65 }) { try { StatusBadgePixels.Draw(TrayStatusKind.Ready, size); throw new Exception("Invalid badge size accepted"); } catch (ArgumentException) { } }
    Console.WriteLine("PASS: tray minimize policy, persisted settings/corruption preservation, status priority, Unicode tooltip and cached badge pixels.");
    if (!args.Contains("--skip-dpapi"))
    {
    await SessionRestartTests.Run(Check);
    var protectedStore = new ProtectedSessionStore(folder); var session = Session(); protectedStore.Save(session);
    Check(protectedStore.Load()!.RefreshToken == session.RefreshToken, "DPAPI round trip");
    var ciphertext = File.ReadAllBytes(Path.Combine(folder, "session.protected"));
    Check(!Encoding.UTF8.GetString(ciphertext).Contains(session.RefreshToken), "Plaintext refresh token on disk");
    // An unreadable login must not clear the user's device session or reach the network.
    ciphertext[^1] ^= 1;
    var sessionFile = Path.Combine(folder, "session.protected");
    File.WriteAllBytes(sessionFile, ciphertext);
    using var unreadable = new AccountClient(new FakeHandler(), protectedStore, device);
    try { unreadable.Restore(); throw new Exception("Corrupt protected login restored"); }
    catch (AccountException ex) when (!ex.SessionExpired && ex.Message.Contains("entschlüsseln")) { }
    Check(!unreadable.SignedIn && File.ReadAllBytes(sessionFile).SequenceEqual(ciphertext), "Damaged login altered on restore");
    protectedStore.Clear(); Check(protectedStore.Load() is null, "DPAPI logout removal");
    }
    var history = new CallHistoryStore(folder, "user-A", "tenant-A"); Check(history.Load().Length == 0, "History starts empty");
    var entry = new CallHistoryEntry(Guid.NewGuid().ToString(), "101", true, DateTimeOffset.UtcNow, 35, "completed"); history.Save([entry]);
    Check(new CallHistoryStore(folder, "user-A", "tenant-A").Load().Single() == entry, "History survives restart");
    Check(new CallHistoryStore(folder, "user-B", "tenant-A").Load().Length == 0 && new CallHistoryStore(folder, "user-A", "tenant-B").Load().Length == 0, "History scope isolation");
    var historyPath = Directory.GetFiles(folder, "history-*.json").Single(); File.WriteAllText(historyPath, "broken");
    var broken = new CallHistoryStore(folder, "user-A", "tenant-A"); try { broken.Load(); } catch (JsonException) { }
    try { broken.Save([]); throw new Exception("Corrupt history overwritten"); } catch (InvalidOperationException) { }
    Check(File.ReadAllText(historyPath) == "broken", "Corrupt history preserved");
    var vcard = VCardDirectory.Parse("BEGIN:VCARD\r\nVERSION:3.0\r\nFN:Alex\\, Beispiel\r\nTEL;TYPE=WORK:+43 (1) 234-\r\n 567\r\nTEL:sip:evil@other.example\r\nEND:VCARD\r\n");
    Check(vcard.Length == 1 && vcard[0].Name == "Alex, Beispiel" && vcard[0].Number == "+431234567", "vCard unfolding and number validation");
    Check(vcard[0].Matches("alex 234") && !vcard[0].Matches("alex missing"), "Contact search all words");

    var store = new MemoryStore { Saved = Session() };
    var handler = new FakeHandler();
    using var client = new AccountClient(handler, store, device); Check(client.Restore(), "Remembered session restore");
    var requestId = "";
    handler.Next = async request =>
    {
        var path = request.RequestUri!.AbsolutePath;
        if (path.EndsWith("device/refresh"))
        {
            var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync());
            requestId = body.RootElement.GetProperty("request_id").GetString()!;
            Check(store.Saved!.PendingRequestId == requestId, "Rotation id must be saved before HTTP");
            throw new HttpRequestException("Test: lost response");
        }
        return FakeHandler.Response("{}", HttpStatusCode.Unauthorized);
    };
    try { await client.GetAccountAsync(default); } catch (HttpRequestException) { }
    Check(client.SignedIn && store.Saved!.PendingRequestId == requestId, "Network failure must preserve recovery credential");
    handler.Next = async request =>
    {
        if (request.RequestUri!.AbsolutePath.EndsWith("device/refresh"))
        {
            var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync()); Check(body.RootElement.GetProperty("request_id").GetString() == requestId, "Lost rotation retries same request id");
            return FakeHandler.Response(JsonSerializer.Serialize(Session("c", "d"), json));
        }
        return request.Headers.Authorization?.Parameter == new string('c', 43) ? FakeHandler.Response(summary) : FakeHandler.Response("{}", HttpStatusCode.Unauthorized);
    };
    Check((await client.GetAccountAsync(default)).Id == "user-A" && store.Saved!.PendingRequestId is null, "Recovered session rotation");
    client.SignOut(); Check(!client.SignedIn && store.Saved is null, "Logout clears credential");

    // Both callers receive 401 for the old access token; refresh must be coalesced.
    store.Saved = Session(); client.Restore(); var both = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously); var oldRequests = 0; var renewals = 0;
    handler.Next = async request =>
    {
        if (request.RequestUri!.AbsolutePath.EndsWith("device/refresh")) { Interlocked.Increment(ref renewals); return FakeHandler.Response(JsonSerializer.Serialize(Session("e", "f"), json)); }
        if (request.Headers.Authorization?.Parameter == new string('a', 43))
        { if (Interlocked.Increment(ref oldRequests) == 2) both.TrySetResult(); await both.Task; return FakeHandler.Response("{}", HttpStatusCode.Unauthorized); }
        return FakeHandler.Response(summary);
    };
    await Task.WhenAll(client.GetAccountAsync(default), client.GetAccountAsync(default)); Check(renewals == 1, "Concurrent 401s rotated twice");
    handler.Next = _ => Task.FromResult(FakeHandler.Response("{}", HttpStatusCode.Unauthorized));
    await Reject(() => client.GetAccountAsync(default)); Check(!client.SignedIn && store.Saved is null, "Confirmed revocation clears credentials");

    // Revocation has its own request builder; it must use the same approved
    // HTTPS authority, while still clearing the local session before HTTP.
    store.Saved = Session(); Check(client.Restore(), "Session for device logout");
    handler.Next = async request =>
    {
        Check(request.Method == HttpMethod.Post && request.RequestUri!.AbsolutePath == "/v1/account/logout", "Device logout endpoint/method");
        Check(request.Headers.Authorization?.Parameter == new string('a', 43), "Device logout bearer missing");
        using var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync());
        Check(body.RootElement.GetProperty("device_id").GetString() == device, "Device logout scope");
        Check(!client.SignedIn && store.Saved is null, "Local sign-out must precede remote logout");
        return FakeHandler.Response("{}");
    };
    await client.RevokeDeviceAsync(default);
    Check(!client.SignedIn && store.Saved is null, "Device logout must keep credentials cleared");

    // A delayed authenticated response must not revive a logged-out session.
    store.Saved = Session(); client.Restore(); var release = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
    handler.Next = _ => release.Task; var delayed = client.GetAccountAsync(default); client.SignOut(); release.SetResult(FakeHandler.Response(summary));
    try { await delayed; throw new Exception("Late old response accepted"); } catch (OperationCanceledException) { }

    // Compatibility with services that lack device/verify: only 404 falls back.
    var paths = new List<string>(); handler.Next = request =>
    {
        paths.Add(request.RequestUri!.AbsolutePath);
        return Task.FromResult(request.RequestUri.AbsolutePath.EndsWith("device/verify") ? FakeHandler.Response("{}", HttpStatusCode.NotFound) : FakeHandler.Response("{\"token\":\"" + new string('g', 43) + "\"}"));
    };
    await client.VerifyDeviceAsync("synthetic-challenge", "123456", default); client.RememberAccessSession(new() { Id = "user-A", Email = "user@example.invalid" });
    Check(paths.Count == 2 && client.Remembered && !client.CanRenew && store.Saved!.AccessOnly, "Protected access-session fallback");
    client.Dispose(); Check(store.Saved is not null, "Closing app deleted remembered login");
    using var restored = new AccountClient(handler, store, device); Check(restored.Restore(), "Access-only session restart");
    handler.Next = _ => Task.FromResult(FakeHandler.Response("{}", HttpStatusCode.Unauthorized)); await Reject(() => restored.GetAccountAsync(default)); Check(!restored.SignedIn, "Expired legacy token attempts unsupported refresh");

    var team = new TeamSnapshot { SchemaVersion = 1, TenantId = "tenant-A", TenantName = "Firma", SelfUserId = "user-A", Revision = 2,
        Members = [new() { Id = "user-A", Name = "Du", Email = "user@example.invalid", Number = "100" }, new() { Id = "user-B", Name = "Alex", Email = "alex@example.invalid", Number = "101" }] };
    team.Validate("tenant-A", "user-A");
    try { team.Validate("tenant-B", "user-A"); throw new Exception("Foreign team accepted"); } catch (AccountException) { }
    team.Members[1].PersonalDevices = [new() { Id = "private-device", Name = "Private" }]; team.Members[1].PersonalDeviceCount = 1;
    try { team.Validate("tenant-A", "user-A"); throw new Exception("Foreign private devices accepted"); } catch (AccountException) { }
    team.Members[1].PersonalDevices = []; team.Members[1].Number = "sip:101@evil.example";
    try { team.Validate("tenant-A", "user-A"); throw new Exception("SIP injection accepted"); } catch (AccountException) { }
    foreach (var path in new[] { "/v1/account/me", "/v1/account/device/verify", "/v1/account/verify", "/v1/account/device/refresh", "/v1/account/logout" })
        Check(handler.RequestPaths.Contains(path), "Missing real API request coverage: " + path);
    Console.WriteLine("PASS: " + (args.Contains("--skip-dpapi") ? "DPAPI skipped (requires Windows user context); " : "DPAPI; ") + "exact Fonado HTTPS API host for device verification, session refresh and logout; restart, rotation recovery/coalescing/revocation, stale-response rejection, legacy compatibility, scoped history, vCards and team isolation.");
}
catch (Exception ex) { Console.Error.WriteLine("FAIL: " + ex.Message); return 1; }
finally { foreach (var file in Directory.GetFiles(folder)) File.Delete(file); Directory.Delete(folder); }

return 0;

sealed class MemoryStore : IDeviceSessionStore
{
    public DeviceSession? Saved;
    public DeviceSession? Load() => Saved is null ? null : JsonSerializer.Deserialize<DeviceSession>(JsonSerializer.Serialize(Saved));
    public void Save(DeviceSession session) => Saved = JsonSerializer.Deserialize<DeviceSession>(JsonSerializer.Serialize(session));
    public void Clear() => Saved = null;
}
sealed class FakeHandler : HttpMessageHandler
{
    public readonly System.Collections.Concurrent.ConcurrentBag<string> RequestPaths = new();
    public Func<HttpRequestMessage, Task<HttpResponseMessage>> Next = _ => throw new Exception("Unexpected HTTP request");
    public static HttpResponseMessage Response(string json, HttpStatusCode status = HttpStatusCode.OK) => new(status) { Content = new StringContent(json) };
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        ApiRequestAssertions.Check(request);
        RequestPaths.Add(request.RequestUri!.AbsolutePath);
        return Next(request);
    }
}
