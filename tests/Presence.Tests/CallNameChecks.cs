using Fonado.Windows.Accounts;
using Fonado.Windows.Telephony;
using Microsoft.UI.Xaml;
using System.Text.Json;

namespace Microsoft.UI.Xaml
{
    internal enum Visibility { Visible, Collapsed }
    internal class Label { public string Text = ""; public Visibility Visibility { get; set; } }
}

namespace Fonado.Windows
{
    // Exercise the same projection and refresh path used by the WinUI windows.
    public sealed partial class MainWindow
    {
        private readonly Label CallPeer = new(), CallPeerNumber = new(), OriginalCallLabel = new();
        private sealed class Mini
        {
            public SipSnapshot? Last;
            public void Update(SipSnapshot state, bool pending) => Last = state;
        }
        private readonly Mini miniCall = new();
        private readonly bool callActionPending = false;
        private SipSnapshot snapshot = new(true, true, true, false, "Klingelt", "510", CallId: "first");
        private SipSnapshot? shell;
        private void UpdateShellStatus() => shell = DisplaySnapshot;
        private string activeTenant = "company", accountId = "self";
        private readonly bool previewMode = false, closed = false;
        private readonly AccountClient account;
        private readonly TeamPresenceState phonePresence = new("company", "self");
        private CancellationTokenSource? presenceLifetime;
        private MainWindow(Handler handler) => account = new(handler);
        private bool CurrentDirectoryScope(TeamPresenceState state) => ReferenceEquals(phonePresence, state) && account.SignedIn;
        private void ResetSession() => account.SignOut();
        private bool TryApplyDirectory(TeamPresenceState state, TeamSnapshot next)
        {
            if (!CurrentDirectoryScope(state) || next.TenantId != activeTenant || next.SelfUserId != accountId ||
                !state.TryAcceptDirectory(next)) return false;
            teamSnapshot = next;
            RefreshPeerDisplay();
            return true;
        }
        private TeamSnapshot? teamSnapshot;
        private Favorite[] favorites = [];
        private ContactRow[] contacts = [], outlookContacts = [];
        private bool FavoriteInCurrentDirectory(Favorite f) =>
            TeamPresenceResolver.IsCurrentFavorite(f, teamSnapshot, activeTenant, accountId);
        private string? AddressBookCallerName(string number) => number == "+431234567" ? "External" : null;
        private static void Check(bool ok, string detail) { if (!ok) throw new Exception(detail); }
        private static TeamSnapshot Team() => new()
        {
            TenantId = "company", SelfUserId = "self", Revision = 2,
            Members = [new() { Id = "a", Name = "Alex Beispiel", Number = "510" },
                       new() { Id = "b", Name = "Mara Muster", Number = "530" }]
        };

        internal static void CheckCallNames()
        {
            var w = new MainWindow(new Handler());
            using var client = w.account;
            w.RefreshPeerDisplay();
            Check(w.CallPeer.Text == "510" && w.CallPeerNumber.Visibility == Visibility.Collapsed, "Missing directory");
            w.teamSnapshot = Team();
            w.favorites = [new("team:company:a", "Alex", "510")];
            w.outlookContacts = [new("outlook", "Old contact", "510", "Work")];
            w.RefreshPeerDisplay();
            Check(w.CallPeer.Text == "Alex Beispiel" && w.CallPeerNumber.Text == "510" &&
                w.CallPeerNumber.Visibility == Visibility.Visible, "Favorite and Outlook aliases hid the team name");
            w.snapshot = w.snapshot with { Incoming = false, Active = true };
            w.RefreshPeerDisplay();
            Check(w.shell?.Peer == "Alex Beispiel" && w.miniCall.Last?.Peer == "Alex Beispiel" &&
                w.snapshot.Peer == "510", "Answering lost the name or changed the SIP peer");
            w.snapshot = w.snapshot with { Peer = "530", OriginalPeer = "510", Consulting = true, Held = true };
            w.RefreshPeerDisplay();
            Check(w.CallPeer.Text == "Mara Muster" && w.OriginalCallLabel.Text == "Gehalten: Alex Beispiel" &&
                w.miniCall.Last?.OriginalPeer == "Alex Beispiel", "Consultation and held call mixed");
            w.favorites = []; w.outlookContacts = [];
            w.teamSnapshot.Members = [..w.teamSnapshot.Members, new() { Id = "c", Name = "Alex Beispiel", Number = "510" }];
            Check(w.ContactName("510") == "510", "Duplicate assignment guessed from identical names");
            Check(w.ContactName("anonymous") == "Anonym" && w.ContactName("+431510") == "+431510" &&
                w.ContactName("0530") == "0530" && w.ContactName("*530") == "*530", "Non-extension matched team");
            w.activeTenant = "other";
            Check(w.ContactName("530") == "530", "Foreign team leaked");
            w.activeTenant = "company"; w.accountId = "other";
            Check(w.ContactName("530") == "530", "Foreign account leaked");
            w.accountId = "self";
            Check(w.ContactName("+431234567") == "External", "Public address book fallback lost");
            w.contacts = [new("local", "Local", "+431234567", "Work")];
            Check(w.ContactName("+431234567") == "Local", "Local contact lost");
            w.outlookContacts = [new("remote", "Other", "00431234567", "Work")];
            Check(w.ContactName("+431234567") == "+431234567", "Ambiguous external name guessed");
            Console.WriteLine("PASS: live team names, aliases, held calls, shell, mini window, privacy and external contacts.");
        }

        private Task ShowAsync(SipSnapshot next)
        {
            var previous = snapshot;
            snapshot = next;
            RefreshPeerDisplay();
            return RefreshCallDirectoryAsync(previous);
        }

        internal static async Task CheckCallDirectoryAsync()
        {
            var directory = Team();
            directory.SchemaVersion = 1; directory.TenantName = "Demo";
            foreach (var m in directory.Members) m.Email = m.Id + "@example.invalid";
            var handler = new Handler("/v1/cloud/team/read")
            {
                Next = JsonSerializer.Serialize(directory, new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower }),
                Wait = new(TaskCreationOptions.RunContinuationsAsynchronously)
            };
            var w = new MainWindow(handler);
            using var client = w.account;
            await client.PasswordAsync("self@example.invalid", "test", default);
            var incoming = w.snapshot;
            var idle = new SipSnapshot(true, false, false, false, "Bereit", "");
            w.snapshot = idle;
            var first = w.ShowAsync(incoming);
            Check(!first.IsCompleted && w.CallPeer.Text == "510" && handler.Reads == 1, "Background call blocked or skipped lookup");
            var active = incoming with { Incoming = false, Active = true };
            await w.ShowAsync(active);
            Check(handler.Reads == 1, "Answer triggered another request");
            handler.Wait.SetResult();
            await first;
            Check(w.CallPeer.Text == "Alex Beispiel" && w.miniCall.Last?.Peer == "Alex Beispiel" &&
                w.CallPeerNumber.Text == "510", "Delayed directory failed to update an answered call");

            using var foreground = w.presenceLifetime = new();
            await w.ShowAsync(active with { Peer = "530" });
            Check(handler.Reads == 1 && w.CallPeer.Text == "Mara Muster", "Connected line lost a cached name");
            w.teamSnapshot = null;
            await w.ShowAsync(active with { Peer = "+431234567" });
            await w.ShowAsync(active with { Peer = "anonymous" });
            Check(handler.Reads == 1 && w.CallPeer.Text == "Anonym", "External or anonymous call requested the team");
            await w.ShowAsync(idle);
            var outgoing = active with { CallId = "outgoing" };
            await w.ShowAsync(outgoing);
            Check(handler.Reads == 2 && w.CallPeer.Text == "Alex Beispiel", "Outgoing call before first poll lost the name");

            w.presenceLifetime = null;
            w.teamSnapshot = null;
            handler.Wait = new(TaskCreationOptions.RunContinuationsAsynchronously);
            var pending = w.ShowAsync(active with { CallId = "late" });
            await w.ShowAsync(idle);
            handler.Wait.SetResult();
            await pending;
            Check(w.teamSnapshot is null && w.CallPeer.Text == "" && w.callDirectoryRequest is null,
                "Ended call accepted a late directory");
            handler.Wait = null;
            handler.Status = System.Net.HttpStatusCode.ServiceUnavailable;
            await w.ShowAsync(outgoing);
            await w.ShowAsync(outgoing with { Muted = true });
            Check(handler.Reads == 4 && w.CallPeer.Text == "510" && client.SignedIn, "Failure blocked call or caused retry loop");

            handler.Status = System.Net.HttpStatusCode.OK;
            handler.Wait = new(TaskCreationOptions.RunContinuationsAsynchronously);
            var oldLine = w.ShowAsync(outgoing with { Peer = "530" });
            await w.ShowAsync(outgoing with { Peer = "anonymous" });
            handler.Wait.SetResult();
            await oldLine;
            Check(w.teamSnapshot is null && w.miniCall.Last?.Peer == "Anonym" && w.CallPeerNumber.Text == "",
                "Late response revealed a previous connected line");
            handler.Wait = null;
            var newer = Team();
            newer.Revision = 3;
            newer.Members[0].Name = "New assignment";
            w.TryApplyDirectory(w.phonePresence, newer);
            await w.ShowAsync(outgoing);
            Check(handler.Reads == 6 && w.CallPeer.Text == "New assignment",
                "Background read rolled back a newer extension assignment");
            Console.WriteLine("PASS: tray and foreground calls, late team read after answer, connected line, hang-up and offline fallback.");
        }
    }
}
