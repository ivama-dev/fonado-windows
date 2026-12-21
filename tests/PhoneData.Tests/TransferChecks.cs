using Linphone;

namespace Fonado.Windows.Telephony;

// Drive the production event handlers in a deterministic order, without the
// Windows native library, real calls, a microphone, or 25-second sleeps.
public sealed partial class SipEngine
{
    public SipEngine() : this(() => false) { }
    private SipEngine(Func<bool> active) => teamsCallActive = active;

    private readonly Core core = new();
    private Call? call;
    private bool incoming, muted;
    private bool registered = true;
    private string peer = "";
    private const string domain = "example.invalid";
    private void Publish(string status) => callStatus = status;
    private static Task Enqueue(Action action) { action(); return Task.CompletedTask; }
    private void Emit(Call leg, CallState state)
    {
        leg.State = state;
        try { HandleCallState(leg, state); }
        finally
        {
            if (state is CallState.End or CallState.Error or CallState.Released)
                FinishIncomingAlert(leg);
        }
    }
    private void Expire()
    {
        if (actionDeadline == 0) throw new Exception("No pending action deadline");
        actionDeadline = Environment.TickCount64 - 1;
        CheckActionDeadline();
    }

    public static async Task CheckTransferAsync()
    {
        static void Check(bool value, string message) { if (!value) throw new Exception(message); }
        static SipEngine Incoming(out Call original)
        {
            var engine = new SipEngine();
            original = new();
            engine.Emit(original, CallState.IncomingReceived);
            engine.Emit(original, CallState.StreamsRunning);
            return engine;
        }
        foreach (var timeout in new[] { false, true })
        foreach (var consultationEndsFirst in new[] { false, true })
        {
            var engine = Incoming(out var original);
            await engine.TransferAsync("105", true, engine.sessions[original].Id);
            Check(original.State == CallState.Pausing && engine.consultation is null, "Consultation before hold");
            engine.Emit(original, CallState.Paused);
            var other = engine.consultation!;
            engine.Emit(other, CallState.StreamsRunning);
            await engine.CompleteTransferAsync();
            if (consultationEndsFirst) engine.Emit(other, CallState.End);
            Check(engine.transferPending && original.Resumes == 0, "Resumed during pending REFER");
            if (timeout) engine.Expire(); else engine.HandleTransfer(original, CallState.Error);
            Check(!engine.transferPending && !original.Terminated && original.Transfers == 1, "Failure locked, dropped or retried");
            if (!consultationEndsFirst)
            {
                Check(original.Resumes == 0 && !other.Terminated, "Interrupted active consultation");
                await engine.ReturnToOriginalAsync();
                Check(other.Terminated, "Consultation not cancelled");
                engine.Emit(other, CallState.End);
            }
            Check(original.Resumes == 1, "Caller left on hold");
            engine.Emit(original, CallState.StreamsRunning);
            engine.HandleTransfer(original, CallState.Connected);
            Check(!original.Terminated && engine.CanTransfer, "Stale success ended recovered call");
        }
        var direct = Incoming(out var first);
        try { await direct.TransferAsync("105", false, "previous"); throw new Exception("Wrong call"); }
        catch (InvalidOperationException) { }
        await direct.TransferAsync("105", false);
        direct.Expire();
        Check(direct.CanTransfer && !first.Terminated && first.Transfers == 1, "Blind timeout lost original");
        await direct.TransferAsync("105", false);
        direct.HandleTransfer(first, CallState.Connected);
        Check(first.Terminated, "Confirmed transfer retained transferor");

        var slow = Incoming(out var second);
        await slow.TransferAsync("105", true);
        slow.Expire();
        slow.Emit(second, CallState.Paused);
        Check(slow.consultation is null && second.Resumes == 1, "Late hold launched consultation");

        var line = Incoming(out var kept);
        CallHistoryEntry? archived = null;
        line.CallEnded += entry => archived = entry;
        void Update(string? identity, string? privacy = null, CallState state = CallState.UpdatedByRemote)
        {
            kept.RemoteParams.Identity = identity; kept.RemoteParams.Privacy = privacy;
            line.Emit(kept, state);
        }
        Update("\"Vermittler 101\" <sip:530@192.0.2.1:5061>");
        Check(line.LiveNumber(line.ControlledCall) == "530", "Connected-line update not shown");
        foreach (var invalid in new[] { null, "sip:bad@example.invalid", "530", "<sip:510@example.invalid>,<sip:502@example.invalid>",
            "<sip:500@example.invalid>\r\n", "sip:530:password@example.invalid", "sip:1+9@example.invalid" })
            Update(invalid);
        Update(null, state: CallState.StreamsRunning);
        Check(line.LiveNumber(kept) == "530", "Absent identity reverted to initial From");
        line.Emit(kept, CallState.PausedByRemote);
        Update("<sips:+43720010000@pbx.example.invalid;user=phone>", state: CallState.StreamsRunning);
        Check(line.LiveNumber(kept) == "+43720010000", "Remote resume lost new identity");
        await line.TransferAsync("107", true);
        line.Emit(kept, CallState.Paused);
        var consultation = line.consultation!;
        consultation.RemoteAddress.Username = "107";
        line.Emit(consultation, CallState.OutgoingInit);
        line.Emit(consultation, CallState.StreamsRunning);
        consultation.RemoteParams.Identity = "sip:108@pbx.example.invalid";
        line.Emit(consultation, CallState.UpdatedByRemote);
        Check(line.LiveNumber(line.ControlledCall) == "108" && line.LiveNumber(kept) == "+43720010000", "Consultation corrupted original number");
        line.Emit(consultation, CallState.End);
        Update(null, state: CallState.StreamsRunning);
        Check(line.LiveNumber(line.ControlledCall) == "+43720010000", "Return restored wrong identity");
        Update("<sip:anonymous@anonymous.invalid>");
        Check(line.LiveNumber(kept) == "anonymous", "Anonymous line exposed");
        Update("<sip:510@example.invalid>", "none");
        Check(line.LiveNumber(kept) == "510", "Explicit public identity missing");
        Update("<sip:500@example.invalid>", "id;user");
        Update("<sip:500@example.invalid>");
        Check(line.LiveNumber(kept) == "anonymous", "Private identity exposed");
        line.Emit(kept, CallState.End);
        Check(archived?.Number == "101", "Connected-line update rewrote history");
        // Asterisk retains the original From user throughout the dialog. Its
        // anonymous PAI uses the ordinary PBX host, with no Privacy header.
        var pbx = new SipEngine();
        var leg = new Call();
        leg.RemoteAddress.Username = "100"; leg.RemoteAddress.Domain = "127.0.0.1";
        pbx.Emit(leg, CallState.IncomingReceived);
        pbx.Emit(leg, CallState.StreamsRunning);
        leg.RemoteParams.Identity = "<sip:102@127.0.0.1>";
        pbx.Emit(leg, CallState.UpdatedByRemote);
        leg.RemoteParams.Identity = null;
        pbx.Emit(leg, CallState.StreamsRunning);
        Check(pbx.LiveNumber(leg) == "102" && leg.RemoteAddress.Username == "100", "Original From replaced confirmed remote party");
        leg.RemoteParams.Identity = "<sip:anonymous@127.0.0.1>";
        pbx.Emit(leg, CallState.UpdatedByRemote);
        leg.RemoteParams.Identity = null;
        pbx.Emit(leg, CallState.StreamsRunning);
        Check(pbx.LiveNumber(leg) == "anonymous", "Anonymous PAI on PBX IP exposed prior party");
        var privatePhone = new SipEngine();
        var hidden = new Call();
        hidden.RemoteParams.Privacy = "id";
        privatePhone.Emit(hidden, CallState.IncomingReceived);
        Check(privatePhone.LiveNumber(hidden) == "anonymous" && privatePhone.sessions[hidden].Number == "anonymous", "Private From exposed");
        Console.WriteLine("PASS: dialog-scoped connected-line updates, privacy, remote resume, consultation and unchanged history.");
        Console.WriteLine("PASS: pending, failed, unconfirmed and confirmed transfers, late hold and call identity.");
    }
}
