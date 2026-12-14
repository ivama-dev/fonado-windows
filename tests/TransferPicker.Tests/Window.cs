using Fonado.Windows.Accounts;
using Fonado.Windows.Desktop;
using Fonado.Windows.Telephony;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using static Windows.System.VirtualKey;
using static Microsoft.UI.Xaml.Visibility;

namespace Fonado.Windows;

public sealed partial class MainWindow
{
    private bool closed = false, closingWithEngine = false, modalOpen, audioDialogOpen = false, callActionPending = false;
    private string activeTenant = "company", accountId = "self";
    private readonly StackPanel RootLayout = new();
    private readonly Session account = new();
    private sealed class Session { public int SessionGeneration; }
    private SipSnapshot snapshot = new(true, true, false, false, "", "100", Active: true, CallId: "original");
    private readonly TeamPresenceState phonePresence = new("company", "self");
    private TeamSnapshot? teamSnapshot = Team();
    private ContentDialog dialog = null!;
    private TextBox Field => dialog.Field;
    private ListView List => dialog.List;
    private TeamListItem[] Rows => (TeamListItem[])List.ItemsSource;
    private string notice = "";
    private void ShowNotice(string message) => notice = message;
    private ContentDialog NewDialog(string title, object content, string primary) =>
        dialog = new ContentDialog((StackPanel)content, primary);
    private sealed class Phone
    {
        public List<(string, bool, string)> Calls = [];
        public Task TransferAsync(string number, bool consult, string id)
        {
            Calls.Add((number, consult, id));
            return Task.CompletedTask;
        }
        public Task HoldAsync(bool _) => throw new Exception("Unexpected hold");
        public Task CompleteTransferAsync() => throw new Exception("Unexpected completion");
        public Task ReturnToOriginalAsync() => throw new Exception("Unexpected return");
    }
    private readonly Phone phone = new();
    private Task PhoneActionAsync(Func<Phone, Task> action) => action(phone);
    private static TeamSnapshot Team(string id = "dav", string extension = "105", string name = "David Müller") =>
        new TeamSnapshot { SchemaVersion = 1, TenantId = "company", SelfUserId = "self", TenantName = "Demo", Revision = 1,
            Members = [
                new() { Id = "self", Name = "David Self", Number = "101", Email = "me@example.invalid" },
                new() { Id = "none", Name = "David Missing", Email = "n@example.invalid" },
                new() { Id = "other", Name = "Anna David", Number = "1050", Email = "a@example.invalid" },
                new() { Id = id, Name = name, Number = extension, Email = "d@example.invalid" }
            ] }.Validate("company", "self");
    private void Presence(bool busy)
    {
        var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        phonePresence.TryApply(new PresenceSnapshot { SchemaVersion = 1, TenantId = activeTenant, SelfUserId = accountId,
            CollectorAvailable = true, ObservedAt = now, ExpiresAt = now + 15,
            Members = [new() { UserId = "dav", State = busy ? "busy" : "idle", CallCount = busy ? 1 : 0,
                PeerNumber = busy ? "999" : null }, new() { UserId = "other", State = "ringing" }] });
        refreshTransferDialog?.Invoke();
    }
    private static void Check(bool ok, string error) { if (!ok) throw new Exception(error); }
    private void Enabled(bool value) => Check(dialog.IsPrimaryButtonEnabled == value &&
        dialog.IsSecondaryButtonEnabled == value, $"Expected both actions enabled={value}");
    private static MainWindow Open(bool withTeam = true)
    {
        var w = new MainWindow();
        if (!withTeam) w.teamSnapshot = null;
        w.Presence(false);
        w.TransferClicked(w, new());
        Check(w.modalOpen && w.Field.Focused && w.dialog.DefaultButton == ContentDialogButton.None, "Focus/default");
        Check(w.dialog.PrimaryButtonText.Contains("Rückfrage") && w.dialog.SecondaryButtonText == "Direkt vermitteln", "Labels");
        w.Enabled(false);
        if (withTeam) Check(w.List.Visibility == Visible && w.Rows.Select(r => r.Extension).SequenceEqual(["1050", "105"]),
            "Opening list, order, self, non-callable");
        return w;
    }
    private void ClosedWithoutTransfer() => Check(!modalOpen && refreshTransferDialog is null && phone.Calls.Count == 0, "Unexpected transfer or leak");
    private void Submit(string number, bool consult)
    {
        Enabled(true);
        Check(phone.Calls.Count == 0 && dialog.Click(consult), "Premature or blocked transfer");
        Check(!modalOpen && refreshTransferDialog is null && phone.Calls.SequenceEqual([(number, consult, "original")]), "Wrong target, mode or call");
    }
    private void ChooseDavid()
    {
        Field.Type("dav");
        Enabled(false);
        Check(Rows[0].Name == "David Müller" && Rows[0].Phone.Text == "Frei", "Search or presence");
        List.Click(Rows[0]);
        Field.DeliverChange();
        Check(Field.Text == "105" && Field.AllSelected && Rows.Length == 1, "Explicit selection");
        Enabled(true);
    }
    public static void Main()
    {
        var w = Open();
        w.Field.Type("dAv");
        var rows = w.Rows;
        w.Field.Press(Down); w.Field.Press(Down); w.Field.Press(Up);
        Check(w.List.SelectedItem == rows[0] && w.List.Scrolled == rows[0], "Arrow navigation");
        w.Presence(true);
        Check(w.Rows == rows && w.List.SelectedItem == rows[0] && rows[0].Phone.Text == "Telefoniert" &&
            rows[0].Phone.Detail == "" && rows[1].Phone.Text == "Klingelt", "Live update, selection or privacy");
        w.Enabled(false);
        w.Field.Press(Enter); w.Field.DeliverChange(); w.Field.Press(Enter);
        w.Submit("105", true);
        Console.WriteLine("PASS opening, focus, dav, arrows, live status, Enter selects only, explicit consultation");
        w = Open(); w.ChooseDavid();
        w.teamSnapshot = Team(name: "David Mayer"); w.refreshTransferDialog!();
        Check(w.Rows.Single().Name == "David Mayer", "Stale member");
        w.Presence(true);
        Check(w.Rows.Single().Phone.Text == "Telefoniert", "Selected presence");
        w.Submit("105", false);
        Console.WriteLine("PASS click, delayed TextChanged, rename, selected status, explicit direct transfer");
        w = Open(); w.ChooseDavid(); w.Field.Type("");
        w.Enabled(false); Check(w.Rows.Length == 2, "Clear");
        w.Field.Type("Müller"); w.Field.Press(Enter); w.Field.DeliverChange();
        w.Submit("105", false);
        Console.WriteLine("PASS clear, unique match via Enter");
        w = Open(false); w.Field.Type("dav"); w.Enabled(false);
        w.teamSnapshot = Team(); w.refreshTransferDialog!();
        Check(w.Rows.Length == 2, "Late directory");
        var stale = w.Rows[0]; w.Field.Press(Down); w.Field.Text = "Anna";
        w.List.Click(stale); w.Field.Press(Enter); w.Field.DeliverChange(); w.List.Click(stale);
        Check(w.Field.Text == "Anna", "Late selection replaced typed text");
        w.Enabled(false); w.List.Click(w.Rows.Single()); w.Submit("1050", false);
        Console.WriteLine("PASS delayed team, old click and Enter before/after TextChanged");
        foreach (var team in new TeamSnapshot?[] { null, Team(extension: "107"), Team(id: "replacement") })
        {
            w = Open(); w.ChooseDavid(); w.teamSnapshot = team; w.refreshTransferDialog!(); w.Enabled(false);
            Check(w.List.Visibility == Collapsed && !w.dialog.Click(false), "Stale team transfer");
            w.dialog.Hide(); w.ClosedWithoutTransfer();
        }
        Console.WriteLine("PASS removed team, changed extension and reassignment");
        foreach (var change in new Action<MainWindow>[] { v => v.activeTenant = "other", v => v.accountId = "other",
            v => v.account.SessionGeneration++, v => v.snapshot = v.snapshot with { CallId = "new" },
            v => v.snapshot = v.snapshot with { InCall = false } })
        {
            w = Open(); w.ChooseDavid(); change(w); w.refreshTransferDialog!(); w.ClosedWithoutTransfer();
            w = Open(); w.ChooseDavid(); w.dialog.Click(true, () => change(w)); w.ClosedWithoutTransfer();
        }
        Console.WriteLine("PASS tenant, user, session, replaced call and hangup before and after confirmation");
        w = Open(); w.ChooseDavid(); w.dialog.Click(false, () => w.teamSnapshot = Team(id: "replacement"));
        w.ClosedWithoutTransfer(); Check(w.notice.Length > 0, "Missing stale target warning");
        w = Open(); w.ChooseDavid(); w.Field.Text = "109";
        Check(!w.dialog.Click(false), "Queued text allowed stale confirmation");
        w.Field.DeliverChange(); w.callActionPending = true; w.refreshTransferDialog!(); w.Enabled(false);
        w.dialog.Hide(); w.ClosedWithoutTransfer();
        Console.WriteLine("PASS reassignment during dialog close, pending text and pending phone action");
        w = Open(false); w.Field.Type("David 105"); w.Enabled(false);
        w.Field.Type("+43 720 123-456"); w.Submit("+43720123456", true);
        Console.WriteLine("PASS manual number with unavailable team, mixed input rejected");
        w = Open(); w.Field.Type("105"); w.Enabled(true);
        w.Field.Press(Down); w.Field.Press(Down); w.Enabled(false);
        Check(!w.dialog.Click(false) && w.phone.Calls.Count == 0, "Highlighted prefix sent the typed extension");
        w.Field.Press(Enter); w.Field.DeliverChange();
        w.Submit("1050", true);
        Console.WriteLine("PASS prefix ambiguity, highlight never transfers the wrong extension");
        w = Open(); w.Field.Type("1 05"); w.Enabled(true);
        w.teamSnapshot = Team(id: "replacement"); w.refreshTransferDialog!(); w.Enabled(false);
        w.teamSnapshot = Team(); w.refreshTransferDialog!(); w.Enabled(false);
        w.Field.Type("105"); w.Submit("105", false);
        w = Open(); w.Field.Type("105"); w.Enabled(true);
        w.dialog.Click(true, () => w.teamSnapshot = Team(id: "replacement"));
        w.ClosedWithoutTransfer();
        Console.WriteLine("PASS typed extension pin, reassignment, explicit re-entry and stale confirmation");
        w = Open(); w.Field.Press(Up);
        Check(w.List.SelectedItem == w.Rows.Last(), "Up must reach last entry");
        w.Field.Press(Enter); w.Field.DeliverChange();
        w.Field.Type("Anna"); w.Field.Press(Enter); w.Field.DeliverChange();
        w.Submit("1050", false);
        Console.WriteLine("PASS reverse arrow and changing the selected target");
    }
}
