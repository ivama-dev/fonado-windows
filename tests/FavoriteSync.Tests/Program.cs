using System.Text.Json;
using Fonado.Windows.Telephony;

static void Check(bool value, string message) { if (!value) throw new Exception(message); }
var vectors = JsonSerializer.Deserialize<MergeCase[]>(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "merge-cases.json")),
    new JsonSerializerOptions { PropertyNameCaseInsensitive = true })!;
foreach (var vector in vectors)
    Check(vector.Local.Merge(vector.Remote, vector.Base, vector.DeletedContactIds).Same(vector.Expected), vector.Name);
Console.WriteLine("PASS: identical Swift/Windows merge contract fixtures");
var largeUnicodeLibrary = new CloudFavoriteLibrary([
    new("ungrouped", "Allgemein", []),
    new("00000000-0000-0000-0000-000000000001", "Arbeit", Enumerable.Range(0, 130).Select(i =>
        new CloudFavoriteContact("favorite-" + i, new string('ü', 193), "work", "+431234567")).ToArray()),
    new("00000000-0000-0000-0000-000000000002", "Privat", [])]);
largeUnicodeLibrary.Validate();
Check(JsonSerializer.SerializeToUtf8Bytes(largeUnicodeLibrary, CloudFavoriteLibrary.WireJson).Length < 60_000 &&
    JsonSerializer.SerializeToUtf8Bytes(largeUnicodeLibrary).Length > 60_000, "UTF-8 fixture does not exercise the shared limit");
Console.WriteLine("PASS: compact UTF-8 limit agrees with Apple and the API");
const string general = CloudFavoriteLibrary.GeneralId;
const string office = "00000000-0000-0000-0000-000000000022";
const string teamId = "team:company-a:person-a";
var phone = new CloudFavoriteLibrary([
    new(office, "Büro", [new(teamId, "Alex", "Service", "101"), new("ios", "Sam", "Mobil", "+43 (0) 664 123")]),
    new(general, "Allgemein", [new("reserved", "Alt", "", "*89"), new("unknown", "Info", "", "N/A")])]);
var windows = FavoriteCloudBridge.ToCloud(new([new(teamId, "Alex", "101"), new("win", "Robin", "102")], []),
    "user-a", "company-a");
var combined = windows.Merge(phone);
Check(combined.Contacts.Length == 5 && combined.Groups.Single(g => g.Id == office).Contacts.Any(c =>
    c.Id == teamId && c.Role == "Service"), "First sync lost a favorite, membership or iOS role");
var localView = FavoriteCloudBridge.ToLocal(combined);
Check(localView.Favorites.Single(c => c.Id == "ios").Number == "+43664123" &&
    localView.Favorites.Where(c => c.Id is "reserved" or "unknown").All(c => DialNumber.Normalize(c.Number) is null) &&
    FavoriteCloudBridge.ToCloud(localView, "user-a", "company-a").Same(combined), "Phone formatting or reserved target changed");
var moved = FavoriteGroups.MoveFavorite(localView, teamId, general);
Check(moved.Favorites.Single(f => f.Id == teamId).GroupId is null &&
    FavoriteCloudBridge.ToCloud(moved, "user-a", "company-a").Merge(combined, combined)
        .Groups.Single(g => g.Id == general).Contacts.Any(c => c.Id == teamId), "Explicit move to General lost");
Check(FavoriteGroups.Delete(localView, office).Favorites.All(f => f.GroupId is null), "Delete lost group members");
var collision = new CloudFavoriteLibrary([new(office, "Allgemein", [new("other", "Other", "", "105")]), new(general, "Default", [])]);
var coalesced = CloudFavoriteLibrary.Empty.Merge(collision, new CloudFavoriteLibrary([new(general, "Default", [])]));
Check(coalesced.Groups.Single().Id == general && coalesced.Contacts.Single().Id == "other", "Default group replaced by alias");
Console.WriteLine("PASS: iPhone plus Windows first merge, team fields, raw numbers, safe dialing and default group");
var root = Path.Combine(Path.GetTempPath(), "Fonado-favorite-sync-" + Guid.NewGuid());
Directory.CreateDirectory(root);
try
{
    var cache = new CloudFavoriteCache(root, "user-a"); cache.Load();
    var original = new FavoriteLibrary([new("a", "A", "101", "legacy-group", "work")], [new("legacy-group", "Arbeit")]);
    FavoriteCloudBridge.ImportOnce(cache, original, "company-a");
    var first = cache.State.Library;
    Check(first.Groups.Length == 2 && first.Contacts[0].Role == "work", "Migration lost group or role");
    FavoriteCloudBridge.ImportOnce(cache, FavoriteLibrary.Empty, "company-a");
    Check(cache.State.Library.Same(first), "Repeated import changed data");
    var wire = JsonSerializer.Serialize(cache.State.Library);
    Check(!wire.Contains("GroupId") && wire.Contains("\"contacts\""), "Incorrect shared wire format");
    var local = FavoriteCloudBridge.ToLocal(first);
    Check(FavoriteCloudBridge.ToCloud(local, "user-a", "company-b").Same(first), "Cross-company bridge changed canonical identities or role");
    Console.WriteLine("PASS: personal cache, canonical migration, role and ordered wire format");
    var isolated = new CloudFavoriteCache(root, "migration"); isolated.Load();
    FavoriteCloudBridge.ImportOnce(isolated, original, "company-a");
    isolated.Save(isolated.State.Edit(CloudFavoriteLibrary.Empty));
    isolated = new CloudFavoriteCache(root, "migration"); isolated.Load();
    FavoriteCloudBridge.ImportOnce(isolated, original, "company-a");
    Check(isolated.State.Library.Same(CloudFavoriteLibrary.Empty), "Deleted item resurrected on migration");
    var oversized = new FavoriteLibrary(Enumerable.Range(1, 501).Select(i => new Favorite(i.ToString(), "Test", "104")).ToArray(), []);
    FavoriteGroups.Validate(oversized);
    try { FavoriteCloudBridge.ImportOnce(isolated, oversized, "company-b"); throw new Exception("Oversized upload accepted"); }
    catch (InvalidDataException) { }
    Check(isolated.State.ImportedSources!.SequenceEqual(["company-a"]) && isolated.State.Library.Same(CloudFavoriteLibrary.Empty),
        "Oversized legacy library partially imported");
    Console.WriteLine("PASS: one-time migration survives restart, rejects oversized import without truncation");

    var server = new CloudFavoriteSnapshot(1, "user-a", 0, CloudFavoriteLibrary.Empty);
    var race = 0; var writes = 0; var offline = false;
    Task<CloudFavoriteSnapshot> Read(CancellationToken ct) => offline ? Task.FromException<CloudFavoriteSnapshot>(new IOException()) : Task.FromResult(server);
    Task<CloudFavoriteSnapshot> Write(long revision, CloudFavoriteLibrary library, CancellationToken ct)
    {
        if (race > 0)
        {
            race--;
            var extra = new CloudFavoriteGroup(Guid.NewGuid().ToString(), "Remote " + server.Revision, []);
            server = server with { Revision = server.Revision + 1, Library = new([..server.Library.Groups, extra]) };
            return Task.FromException<CloudFavoriteSnapshot>(new FavoriteSyncConflict());
        }
        Check(server.Revision == revision, "CAS mismatch"); writes++;
        return Task.FromResult(server = new(1, "user-a", revision + 1, library));
    }
    var worker = new CloudFavoriteSync(cache, Read, Write);
    await worker.RefreshAsync(CancellationToken.None);
    Check(server.Library.Same(first) && !cache.State.Dirty, "Automatic first sync failed");
    var unchanged = cache.State;
    await worker.RefreshAsync(CancellationToken.None);
    Check(ReferenceEquals(unchanged, cache.State) && writes == 1, "Unchanged poll rewrote data");
    var second = new CloudFavoriteCache(Path.Combine(root, "second"), "user-a"); second.Load();
    var other = new CloudFavoriteSync(second, Read, Write); await other.RefreshAsync(CancellationToken.None);
    Check(second.State.Library.Same(first), "Second device did not automatically load groups");

    var group = first.Groups.Single(g => g.Id != CloudFavoriteLibrary.GeneralId);
    var edited = first with { Groups = first.Groups.Select(g => g.Id == group.Id ? g with { Name = "Büro" } : g).ToArray() };
    cache.Save(cache.State.Edit(edited)); offline = true;
    try { await worker.RefreshAsync(CancellationToken.None); throw new Exception("Offline request succeeded"); } catch (IOException) { }
    var restarted = new CloudFavoriteCache(root, "user-a"); restarted.Load();
    Check(restarted.State.Library.Same(edited) && restarted.State.Dirty, "Offline edits lost on restart");
    offline = false; race = 2; await worker.RefreshAsync(CancellationToken.None); await other.RefreshAsync(CancellationToken.None);
    Check(!cache.State.Dirty && second.State.Library.Same(cache.State.Library) && second.State.Library.Groups.Any(g => g.Name == "Büro"), "Race did not converge");
    Console.WriteLine("PASS: offline restart, automatic cross-device sync and bounded CAS retries preserve independent changes");

    var pending = cache.State.Edit(cache.State.Library with { Groups = cache.State.Library.Groups.Select(g => g.Id == group.Id ? g with { Name = "Office" } : g).ToArray() });
    cache.Save(pending); race = 4; await worker.RefreshAsync(CancellationToken.None);
    Check(cache.State.Dirty && race == 1, "Race retry unbounded or pending edits discarded");
    race = 0; await worker.RefreshAsync(CancellationToken.None); Check(!cache.State.Dirty, "Polling could not recover pending race");
    var before = cache.State;
    try { cache.Save(cache.State.Observe(server with { UserId = "user-b" })); throw new Exception("Wrong owner accepted"); } catch (InvalidDataException) { }
    Check(cache.State == before && new CloudFavoriteCache(root, "user-b").Load().Library.Same(CloudFavoriteLibrary.Empty), "Account libraries mixed");
    Console.WriteLine("PASS: retry bounds and account isolation");

    var late = new TaskCompletionSource<CloudFavoriteSnapshot>(); using var lifetime = new CancellationTokenSource();
    var lateWorker = new CloudFavoriteSync(cache, _ => late.Task, Write);
    var job = lateWorker.RefreshAsync(lifetime.Token); lifetime.Cancel(); late.SetResult(server);
    try { await job; throw new Exception("Old request not cancelled"); } catch (OperationCanceledException) { }
    Check(cache.State == before, "Late signed-out reply changed library");
    Console.WriteLine("PASS: cancelled old-login callbacks do not change cache");
    var writeReply = new TaskCompletionSource<CloudFavoriteSnapshot>();
    var slowWorker = new CloudFavoriteSync(cache, Read, (_, _, _) => writeReply.Task);
    using var writeLifetime = new CancellationTokenSource();
    cache.Save(cache.State.Edit(combined));
    var posting = slowWorker.RefreshAsync(writeLifetime.Token);
    var inFlight = cache.State;
    writeLifetime.Cancel();
    var lost = new CloudFavoriteSnapshot(1, "user-a", server.Revision + 1, combined);
    writeReply.SetResult(lost);
    try { await posting; throw new Exception("Late write not cancelled"); } catch (OperationCanceledException) { }
    Check(ReferenceEquals(cache.State, inFlight) && inFlight.Dirty, "Late write changed session");
    var deleted = inFlight.Edit(CloudFavoriteLibrary.Empty);
    var observed = deleted.Observe(lost);
    Check(observed.Dirty && observed.Library.Same(CloudFavoriteLibrary.Empty), "Lost success revived deleted contacts");
    try { observed.Acknowledge(server with { Library = CloudFavoriteLibrary.Empty }, CloudFavoriteLibrary.Empty);
        throw new Exception("Stale confirmation accepted"); } catch (InvalidDataException) { }
    Console.WriteLine("PASS: late POST ignored, pending deletion survives lost response, stale acknowledgement refused");
}
finally { Directory.Delete(root, true); }

sealed record MergeCase(string Name, CloudFavoriteLibrary Base, CloudFavoriteLibrary Local, CloudFavoriteLibrary Remote,
    CloudFavoriteLibrary Expected, [property: System.Text.Json.Serialization.JsonPropertyName("deleted_contact_ids")] string[]? DeletedContactIds);
