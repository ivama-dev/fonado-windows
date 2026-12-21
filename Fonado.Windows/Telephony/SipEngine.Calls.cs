using Linphone;
using Fonado.Windows.Accounts;
using System.Text.RegularExpressions;

namespace Fonado.Windows.Telephony;

public sealed record CallActivity(double Level, DateTimeOffset? ConnectedAt, string CallId = "");

public sealed partial class SipEngine
{
    private sealed class Session(Call native, string number, bool received, PullAudio? pullDevices = null)
    {
        public Call Native { get; } = native;
        public string Number { get; } = number;
        // Connected-line indications apply to this dialog only. Keep the
        // original number for history and never copy a consultation's identity.
        public string DisplayNumber { get; set; } = number;
        public bool HadMedia => FirstMediaAt is not null;
        public bool Received { get; } = received;
        public PullAudio? PullDevices = pullDevices;
        public bool Pulled => PullDevices is not null;
        public bool AudioLost;
        public long? FirstMediaAt;
        public string Id { get; } = Guid.NewGuid().ToString();
        public DateTimeOffset Started { get; } = DateTimeOffset.UtcNow;
        public DateTimeOffset? Connected;
        public bool Declined;
    }
    private readonly Dictionary<Call, Session> sessions = [];
    private Call? consultation;
    private string? consultationTarget;
    private string? launchingConsultation;
    private (string Party, PullAudio Devices)? launchingPull;
    private bool resumeWhenHeld;
    private bool endingAll;
    private bool holdPending;
    private bool transferPending;
    private long actionDeadline;
    private bool doNotDisturb;
    private string callStatus = "";
    public event Action<CallHistoryEntry>? CallEnded;
    public event Action<string>? CallPullFailed;
    public event Action? CallPullEnded;
    private Call? ControlledCall => consultation ?? call;
    private string LiveNumber(Call? leg) => leg is not null && sessions.TryGetValue(leg, out var session)
        ? session.DisplayNumber : peer;
    private bool Active => ControlledCall?.State == CallState.StreamsRunning;
    private bool Held => call?.State == CallState.Paused;
    private bool CanTransfer => call is not null && sessions.ContainsKey(call) && sessions[call].Connected is not null &&
        consultation is null && consultationTarget is null && !holdPending && !transferPending && !endingAll &&
        call.State is CallState.StreamsRunning or CallState.Paused;

    private static bool IsPrivate(string? privacy) =>
        !string.IsNullOrEmpty(privacy) && !string.Equals(privacy.Trim(), "none", StringComparison.OrdinalIgnoreCase);

    private static string InitialNumber(Call native, bool received)
    {
        var remote = native.RemoteAddress;
        var number = remote?.Username ?? "Unbekannt";
        if (number == CallPullGrant.Destination) return "anonymous";
        if (received && (IsPrivate(native.RemoteParams?.GetCustomHeader("Privacy")) ||
            string.Equals(remote?.Domain, "anonymous.invalid", StringComparison.OrdinalIgnoreCase) ||
            number.Equals("anonymous", StringComparison.OrdinalIgnoreCase))) return "anonymous";
        return number;
    }

    private static void UpdateConnectedLine(Session session, CallState state)
    {
        // Linphone may report a remote resume directly as StreamsRunning.
        // Ignore the initial INVITE/answer, local renegotiations without a
        // new identity and ordinary state callbacks carrying the old From.
        if (session.Pulled && session.Number == "anonymous") return;
        if (session.Connected is null || !(state is CallState.UpdatedByRemote or CallState.PausedByRemote ||
            (state == CallState.StreamsRunning && session.HadMedia))) return;
        var parameters = session.Native.RemoteParams;
        if (parameters is null) return;
        var privacy = parameters.GetCustomHeader("Privacy");
        if (IsPrivate(privacy)) { session.DisplayNumber = "anonymous"; return; }
        var value = parameters.GetCustomHeader("P-Asserted-Identity");
        if (string.IsNullOrWhiteSpace(value) || value.Length > 512 || value.Any(char.IsControl)) return;
        var uri = value.Trim();
        if (uri.EndsWith('>'))
        {
            var start = uri.IndexOf('<');
            if (start < 0 || uri[..start].IndexOfAny([',', '>']) >= 0) return;
            uri = uri[(start + 1)..^1];
        }
        // Host varies by PBX. Use only a single asserted numeric SIP user,
        // never the display name, host, Contact, Referred-By or URI parameters.
        var match = Regex.Match(uri,
            @"\Asips?:(?<user>\+?[0-9]{2,32}|anonymous|private|restricted)@(?<host>[a-z0-9._-]+|\[[0-9a-f:.]+\])(?::[0-9]{1,5})?(?:;user=phone)?\z",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
        if (!match.Success) return;
        var user = match.Groups["user"].Value;
        if (char.IsLetter(user[0]) || match.Groups["host"].Value.Equals("anonymous.invalid", StringComparison.OrdinalIgnoreCase))
            session.DisplayNumber = "anonymous";
        else if (session.DisplayNumber != "anonymous" || string.Equals(privacy?.Trim(), "none", StringComparison.OrdinalIgnoreCase))
            session.DisplayNumber = user;
    }

    private void HandleCallState(Call native, CallState state)
    {
        // ICE gathering can defer transmission beyond InviteAddressWithParams.
        // OutgoingProgress is emitted once Belle-SIP has built the INVITE.
        if (state == CallState.OutgoingProgress || (launchingPull is not null && state is CallState.Error or CallState.End))
            ClearPullHeader(native);
        if (state is CallState.IncomingReceived or CallState.OutgoingInit)
        {
            StopAudioTest();
            if (!sessions.ContainsKey(native))
            {
                var received = state == CallState.IncomingReceived;
                sessions.Add(native, !received && launchingPull is { } pull
                    ? new(native, pull.Party, false, pull.Devices)
                    : new(native, InitialNumber(native, received), received));
            }
            if (state == CallState.IncomingReceived)
            {
                if (call is not null && ReferenceEquals(native.ReplacedCall, call) && consultation is null)
                {
                    // The SDK matched SIP Replaces against the existing dialog.
                    // This is continuation of that call, not a second ringing call.
                    call = native; incoming = false; peer = sessions[native].Number;
                    var parameters = core!.CreateCallParams(native); parameters.AudioEnabled = true; parameters.VideoEnabled = false; parameters.MediaEncryption = MediaEncryption.SRTP;
                    native.AcceptWithParams(parameters); Publish("Gespräch wird übernommen …"); return;
                }
                // ICE setup and the unanswered INVITE can outlive the click handler.
                // Only cancel that pending PC leg. A connected call stays in place.
                if (!doNotDisturb && call is { } pending && consultation is null &&
                    sessions.TryGetValue(pending, out var waiting) && waiting.Pulled && waiting.Connected is null &&
                    pending.State is CallState.OutgoingInit or CallState.OutgoingProgress or CallState.OutgoingRinging)
                {
                    try
                    {
                        pending.Terminate();
                        // End may be synchronous or delivered after the local call rings.
                        if (ReferenceEquals(call, pending)) call = null;
                    }
                    catch { /* Do not mix two audio paths if cancellation was rejected. */ }
                }
                if (doNotDisturb || call is not null) { sessions[native].Declined = true; native.Decline(doNotDisturb ? Reason.DoNotDisturb : Reason.Busy); return; }
                call = native; incoming = true; muted = false;
                var quiet = quietCalls.Contains(native);
                if (!quiet) core!.MicEnabled = true; // AnswerAsync enables audio on explicit acceptance.
                peer = sessions[native].Number; callStatus = quiet ? SipSnapshot.TeamsAlert : "Eingehender Anruf";
            }
            else if (launchingConsultation is not null) { consultation = native; callStatus = "Rückfrage wird aufgebaut …"; }
            else if (call is not null && ReferenceEquals(native.TransfererCall, call)) { call = native; peer = sessions[native].Number; incoming = false; callStatus = "Weiterleitung wird aufgebaut …"; }
            else if (call is null) { call = native; peer = sessions[native].Number; incoming = false; callStatus = "Verbindung wird aufgebaut …"; }
        }
        if (state is CallState.End or CallState.Error or CallState.Released)
        {
            if (sessions.Remove(native, out var finished))
            {
                if (finished.Pulled && launchingPull is null && state != CallState.Released) ClearPullHeader(native);
                Archive(finished);
                if (finished.Pulled) CallPullEnded?.Invoke();
                // Local media is not confirmation from the PBX. An early BYE
                // can still be the failed receive-audio check on the PC.
                if (finished.Pulled && !finished.AudioLost && !endingAll && launchingPull is null &&
                    (state == CallState.Error || finished.FirstMediaAt is null ||
                     Environment.TickCount64 - finished.FirstMediaAt.Value < 15_000))
                    CallPullFailed?.Invoke("Die PC-Verbindung wurde beendet. Prüfe den Gesprächsstatus am Smartphone.");
            }
            if (ReferenceEquals(native, consultation))
            {
                consultation = null;
                if (transferPending) { Publish("Weiterleitung wird bestätigt …"); return; }
                if (!endingAll) ResumeOriginal();
            }
            else if (ReferenceEquals(native, call))
            {
                if (!endingAll && state != CallState.Released && native.TransfererCall is { } previous && sessions.ContainsKey(previous) && previous.State is not (CallState.End or CallState.Error or CallState.Released))
                {
                    call = previous; incoming = false; peer = sessions[previous].Number;
                    Publish("Weiterleitung fehlgeschlagen · ursprüngliches Gespräch bleibt verfügbar"); return;
                }
                endingAll = true;
                if (finished?.Pulled == true) peer = "";
                consultationTarget = launchingConsultation = null; resumeWhenHeld = false;
                call = null;
                var other = consultation; consultation = null;
                try { other?.Terminate(); } catch { }
                holdPending = transferPending = incoming = muted = false; actionDeadline = 0;
                if (!quietCalls.Contains(native) || finished?.Connected is not null) core!.MicEnabled = true;
                endingAll = false;
            }
            else return;
            Publish(call is null ? (state == CallState.Error ? "Anruf fehlgeschlagen" : "Anruf beendet") : "Gespräch wird fortgesetzt …");
            return;
        }
        if (!ReferenceEquals(native, call) && !ReferenceEquals(native, consultation)) return;
        var controlled = ReferenceEquals(native, ControlledCall);
        if (sessions.TryGetValue(native, out var session)) UpdateConnectedLine(session, state);
        switch (state)
        {
            case CallState.OutgoingProgress: if (controlled) callStatus = consultation is null ? "Verbindung wird aufgebaut …" : "Rückfrage wird aufgebaut …"; break;
            case CallState.OutgoingRinging: if (controlled) callStatus = "Es klingelt …"; break;
            case CallState.Connected:
                if (session is not null)
                {
                    if (!CheckPullAudio(session)) return;
                    session.Connected ??= DateTimeOffset.UtcNow;
                }
                if (controlled) { incoming = false; callStatus = "Audio wird aufgebaut …"; }
                break;
            case CallState.StreamsRunning:
                if (session is not null)
                {
                    if (!CheckPullAudio(session)) return;
                    session.Connected ??= DateTimeOffset.UtcNow;
                    session.FirstMediaAt ??= Environment.TickCount64;
                }
                if (ReferenceEquals(native, call))
                {
                    holdPending = resumeWhenHeld = false;
                    if (!transferPending) actionDeadline = 0;
                    if (consultationTarget is not null)
                    {
                        consultationTarget = null;
                        Publish("Halten fehlgeschlagen · keine Rückfrage gestartet"); return;
                    }
                }
                if (controlled)
                {
                    incoming = false;
                    callStatus = consultation is not null ? "Rückfrage · ursprüngliches Gespräch gehalten" :
                        session?.Pulled == true ? "PC-Audio aktiv · SRTP" : "Gespräch läuft · SRTP";
                }
                break;
            case CallState.Pausing: if (ReferenceEquals(native, call)) holdPending = true; if (controlled) callStatus = "Gespräch wird gehalten …"; break;
            case CallState.Resuming: if (ReferenceEquals(native, call)) holdPending = true; if (controlled) callStatus = "Gespräch wird fortgesetzt …"; break;
            case CallState.Paused:
                if (ReferenceEquals(native, call))
                {
                    holdPending = false; if (!transferPending) actionDeadline = 0;
                    if (resumeWhenHeld) { resumeWhenHeld = false; ResumeOriginal(); }
                    else if (consultationTarget is { } target) LaunchConsultation(target);
                }
                if (controlled && consultation is null && Held && !holdPending) callStatus = "Gespräch gehalten";
                break;
            case CallState.PausedByRemote:
                if (ReferenceEquals(native, call))
                {
                    holdPending = resumeWhenHeld = false; consultationTarget = null;
                    if (!transferPending) actionDeadline = 0;
                }
                if (controlled) callStatus = "Gegenstelle hält das Gespräch"; break;
        }
        Publish(callStatus);
    }
    private void HandleTransfer(Call native, CallState state)
    {
        if (!ReferenceEquals(native, call) || !transferPending) return;
        if (state is CallState.Connected or CallState.StreamsRunning) { transferPending = false; actionDeadline = 0; EndAll(); }
        else if (state is CallState.Error or CallState.End) RecoverTransfer("Weiterleitung fehlgeschlagen");
    }
    private void RecoverTransfer(string reason)
    {
        transferPending = false; actionDeadline = 0;
        if (endingAll || call is null) return;
        // REFER and the consultation BYE can arrive in either order. Never mix
        // the two legs, and only hang up on a confirmed successful transfer.
        if (consultation is not null)
        {
            Publish(reason + " · mit „Zurück“ zum ursprünglichen Gespräch"); return;
        }
        if (call.State == CallState.Pausing) resumeWhenHeld = true;
        if (Held)
        {
            ResumeOriginal();
            Publish(reason + (holdPending || Active ? " · Gespräch wird fortgesetzt" : " · bitte „Fortsetzen“ wählen"));
        }
        else Publish(reason + " · Gespräch bleibt verfügbar");
    }
    internal Task PullCallAsync(CallPullGrant grant, CancellationToken ct) => Enqueue(() =>
    {
        try
        {
            if (!grant.IsValid) throw new InvalidOperationException();
            var (input, output) = PreparePullAudio(ct);
            core!.MicEnabled = true;
            muted = endingAll = false;
            var party = grant.PeerNumber ?? "anonymous";
            var route = new PullAudio(input.Id, output.Id);
            launchingPull = (party, route);
            var native = Invite(CallPullGrant.Destination, grant, input, output, ct);
            if (native.State is CallState.End or CallState.Error or CallState.Released)
            {
                // Linphone may return a terminal leg with no final callback.
                HandleCallState(native, native.State);
                throw new InvalidOperationException();
            }
            if (call is not null && !ReferenceEquals(call, native))
            {
                native.Terminate();
                throw new InvalidOperationException();
            }
            // OutgoingInit can run inside Invite or on the next core iteration.
            if (!sessions.ContainsKey(native)) sessions.Add(native, new(native, party, false, route));
            call = native;
            peer = party;
            if (!CheckPullAudio(sessions[native])) return;
            if (native.State is CallState.OutgoingInit or CallState.OutgoingProgress)
                Publish("Gespräch wird übernommen …");
        }
        finally { launchingPull = null; preparedAudio = null; grant.Discard(); }
    });

    private Call Invite(string number, CallPullGrant? grant = null, AudioDevice? input = null,
        AudioDevice? output = null, CancellationToken ct = default)
    {
        if ((number == CallPullGrant.Destination) != (grant is not null)) throw new InvalidOperationException();
        var address = Factory.Instance.CreateAddress($"sip:{domain}"); address.Username = number;
        var parameters = core!.CreateCallParams(null);
        parameters.AudioEnabled = true; parameters.VideoEnabled = false; parameters.MediaEncryption = MediaEncryption.SRTP;
        if (grant is not null)
        {
            parameters.InputAudioDevice = input ?? throw new InvalidOperationException();
            parameters.OutputAudioDevice = output ?? throw new InvalidOperationException();
            if (parameters.InputAudioDevice?.Id != input.Id || parameters.OutputAudioDevice?.Id != output.Id)
                throw new InvalidOperationException();
            ct.ThrowIfCancellationRequested();
            SetPullHeader(address, grant);
            ct.ThrowIfCancellationRequested();
        }
        return core.InviteAddressWithParams(address, parameters) ?? throw new InvalidOperationException();
    }
    private static void SetPullHeader(Address address, CallPullGrant grant)
    {
        // Belle-SIP promotes address headers to the initial request and strips
        // them from its URI. CallParams headers recur on hold/resume re-INVITEs.
        if (address.Username != CallPullGrant.Destination) throw new InvalidOperationException();
        address.SetHeader("X-Fonado-Pull", grant.TakeToken());
    }
    private static void ClearPullHeader(Call native)
    {
        // The SDK shares this address with the in-memory call log. The
        // internal destination is created without any other URI parameters.
        var address = native.RemoteAddress;
        if (address?.Username == CallPullGrant.Destination) address.Clean();
    }
    private void EndAll()
    {
        endingAll = true; consultationTarget = null; launchingConsultation = null; resumeWhenHeld = false; actionDeadline = 0;
        var original = call; var declineOriginal = incoming;
        foreach (var session in sessions.Values.ToArray())
        {
            if (session.Native.State is CallState.End or CallState.Error or CallState.Released) continue;
            if (declineOriginal && ReferenceEquals(session.Native, original)) { session.Declined = true; session.Native.Decline(Reason.Declined); }
            else session.Native.Terminate();
        }
    }
    private void Archive(Session finished)
    {
        // The mobile call has its own history. Never persist its control leg.
        if (finished.Pulled) return;
        CallEnded?.Invoke(new(finished.Id, finished.Number, finished.Received, finished.Started,
            finished.Connected is { } at ? (int)Math.Max(0, (DateTimeOffset.UtcNow - at).TotalSeconds) : 0,
            finished.Connected is not null ? "completed" : finished.Declined ? "declined" : finished.Received ? "missed" : "failed"));
    }
    private void ResumeOriginal()
    {
        if (call?.State != CallState.Paused || endingAll) return;
        try { holdPending = true; actionDeadline = Environment.TickCount64 + 10000; core!.MicEnabled = !muted; call.Resume(); callStatus = "Gespräch wird fortgesetzt …"; }
        catch { holdPending = false; actionDeadline = 0; Publish("Fortsetzen fehlgeschlagen · bitte erneut versuchen"); }
    }
    private void LaunchConsultation(string target)
    {
        if (call?.State != CallState.Paused || consultation is not null || endingAll) return;
        consultationTarget = null; actionDeadline = 0; launchingConsultation = target;
        try { consultation = Invite(target); }
        catch { consultation = null; ResumeOriginal(); callStatus = "Rückfrage fehlgeschlagen · Gespräch wird fortgesetzt"; }
        finally { launchingConsultation = null; }
    }
    public Task MuteAsync(bool value) => Enqueue(() =>
    {
        if (call is null) return;
        core!.MicEnabled = !value; muted = value; Publish(callStatus);
    });
    public Task HoldAsync(bool hold) => Enqueue(() =>
    {
        if (call is null || consultation is not null || consultationTarget is not null || holdPending || transferPending || endingAll ||
            (hold && call.State != CallState.StreamsRunning) || (!hold && !Held)) throw new InvalidOperationException();
        holdPending = true; actionDeadline = Environment.TickCount64 + 10000;
        try { if (hold) call.Pause(); else call.Resume(); }
        catch { holdPending = false; actionDeadline = 0; throw; }
    });
    public Task TransferAsync(string number, bool consult, string? expectedCallId = null) => Enqueue(() =>
    {
        var targetNumber = DialNumber.Normalize(number);
        if (!CanTransfer || targetNumber is null || (expectedCallId is not null && sessions[call!].Id != expectedCallId))
            throw new InvalidOperationException();
        if (consult)
        {
            consultationTarget = targetNumber; actionDeadline = Environment.TickCount64 + 10000;
            try { if (Held) LaunchConsultation(targetNumber); else { holdPending = true; call!.Pause(); } }
            catch { consultationTarget = null; holdPending = false; actionDeadline = 0; throw; }
        }
        else
        {
            transferPending = true; actionDeadline = Environment.TickCount64 + 25000;
            try { var target = Factory.Instance.CreateAddress($"sip:{domain}"); target.Username = targetNumber; call!.TransferTo(target); }
            catch { RecoverTransfer("Weiterleitung fehlgeschlagen"); throw; }
            if (transferPending) Publish("Weiterleitung wird bestätigt …");
        }
    });
    public Task CompleteTransferAsync() => Enqueue(() =>
    {
        if (!Held || consultation?.State != CallState.StreamsRunning || transferPending || endingAll) throw new InvalidOperationException();
#if FONADO_CALL_DIAGNOSTICS
        if (TraceEnabled) Console.WriteLine($"{TraceLabel}: consultation contact port {consultation.RemoteContactAddress?.Port}; target port {consultation.RemoteAddress?.Port}");
#endif
        transferPending = true; actionDeadline = Environment.TickCount64 + 25000;
        try { call!.TransferToAnother(consultation); }
        catch { RecoverTransfer("Weiterleitung fehlgeschlagen"); throw; }
        if (transferPending) Publish("Weiterleitung wird bestätigt …");
    });
    public Task ReturnToOriginalAsync() => Enqueue(() =>
    {
        if (transferPending || endingAll) throw new InvalidOperationException();
        resumeWhenHeld = consultationTarget is not null && !Held;
        consultationTarget = null; actionDeadline = 0;
        if (consultation is { } other) other.Terminate(); else ResumeOriginal();
        Publish("Zurück zum Gespräch …");
    });
    public Task SetDoNotDisturbAsync(bool value) => Enqueue(() =>
    {
        doNotDisturb = value;
        core!.Ring = value ? null! : Path.Combine(AppContext.BaseDirectory, "share", "sounds", "linphone", "rings", "oldphone-mono.wav");
        if (call is null) Publish(value ? "Nicht stören" : registered ? "Bereit zum Telefonieren" : "Nicht verbunden");
    });
    public Task RefreshRegistrationAsync() => Enqueue(() => core!.RefreshRegisters());
    public async Task<CallActivity> GetActivityAsync()
    {
        CallActivity result = new(0, null);
        await Enqueue(() =>
        {
            var controlled = ControlledCall;
            if (controlled is null) return;
            var level = 0.0;
            if (controlled.State == CallState.StreamsRunning)
            {
                var db = Math.Max(muted ? -120 : controlled.RecordVolume, controlled.PlayVolume);
                if (double.IsFinite(db)) level = Math.Clamp((db + 60) / 60.0, 0, 1);
            }
            var session = sessions.GetValueOrDefault(controlled);
            result = new(level, session?.Connected, session?.Id ?? "");
        });
        return result;
    }
    private void CheckActionDeadline()
    {
        if (actionDeadline == 0 || Environment.TickCount64 < actionDeadline) return;
        actionDeadline = 0;
        if (transferPending) { RecoverTransfer("Weiterleitung nicht bestätigt"); return; }
        if (consultationTarget is not null)
        {
            // A late pause must not start a consultation after cancellation.
            consultationTarget = null;
            resumeWhenHeld = call?.State == CallState.Pausing;
            if (Held) ResumeOriginal();
            else if (!resumeWhenHeld) holdPending = false;
            Publish("Halten nicht bestätigt · Rückfrage abgebrochen"); return;
        }
        if (Held || Active) holdPending = false;
        Publish("Gesprächsstatus nicht bestätigt. Bitte erneut prüfen.");
    }
}
