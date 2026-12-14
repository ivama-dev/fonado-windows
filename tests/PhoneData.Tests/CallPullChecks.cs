using Fonado.Windows.Accounts;
using Linphone;

namespace Fonado.Windows.Telephony;

public sealed partial class SipEngine
{
    public static async Task CheckCallPullAsync()
    {
        static void Check(bool valid, string message) { if (!valid) throw new Exception(message); }
        static CallPullGrant Grant(string? peer = null) => new() { PeerNumber = peer, ExpiresIn = 15, PullToken = new('a', 32) };
        static async Task Reject(SipEngine phone, CallPullGrant grant, CancellationToken ct = default)
        {
            var before = phone.core.Invites;
            try { await phone.PullCallAsync(grant, ct); throw new Exception("Invalid pull accepted"); }
            catch (Exception ex) when (ex is InvalidOperationException or OperationCanceledException) { }
            Check(phone.core.Invites == before, "Invalid pull sent an INVITE");
        }

        Check(DialNumber.Normalize("*89") is null && DialNumber.Normalize("tel:* 8-9") is null, "Manual pull dial permitted");
        var failed = new SipEngine { registered = false };
        await Reject(failed, Grant());
        failed.registered = true;
        await Reject(failed, Grant(), new(true));
        await Reject(failed, Grant("*89"));
        await Reject(failed, new() { PullToken = new('A', 32), ExpiresIn = 15 });
        failed.preferredOutput = "removed-headset";
        await Reject(failed, Grant());
        failed.preferredOutput = null;
        failed.core.ExtendedAudioDevices = [];
        await Reject(failed, Grant());
        var busy = new SipEngine();
        var caller = new Call();
        busy.Emit(caller, CallState.IncomingReceived);
        await Reject(busy, Grant());
        Check(busy.call == caller && busy.incoming && !caller.Terminated, "Pull displaced a local call");

        static SipEngine Headset() => new() { preferredInput = "headset-mic", preferredOutput = "headset" };
        static void Unplug(SipEngine phone, string id) =>
            phone.core.ExtendedAudioDevices = phone.core.ExtendedAudioDevices.Where(d => d.Id != id).ToArray();

        foreach (var missing in new[] { "headset", "headset-mic" })
        {
            var phone = Headset();
            phone.core.OnReload = () => Unplug(phone, missing);
            try { await phone.ValidateCallPullAudioAsync(default); throw new Exception("Missing headset passed preflight"); }
            catch (InvalidOperationException) { }
            Check(phone.core.Invites == 0, "Preflight sent INVITE");
            phone = Headset();
            await phone.ValidateCallPullAudioAsync(default);
            phone.core.OnReload = () => Unplug(phone, missing);
            await Reject(phone, Grant());
            Check(phone.core.DefaultOutputAudioDevice?.Id == "headset", "Second probe selected a replacement speaker");

            foreach (var media in new[] { true, false })
            {
                phone = Headset();
                var notices = new List<string>();
                phone.CallPullFailed += notices.Add;
                await phone.PullCallAsync(Grant(), default);
                var pc = phone.call!;
                phone.Emit(pc, media ? CallState.StreamsRunning : CallState.Connected);
                Unplug(phone, missing);
                phone.ApplyAudioPreferences();
                phone.ApplyAudioPreferences();
                Check(pc.Terminated && pc.SpeakerMuted && pc.MicrophoneMuted &&
                    pc.OutputAudioDevice?.Id == "headset" && phone.core.DefaultOutputAudioDevice?.Id == "headset",
                    "Unplug routed pulled audio onto a fallback or kept the PC leg");
                phone.Emit(pc, CallState.End);
                phone.Emit(pc, CallState.Released);
                Check(notices.Count == 1 && notices[0].Contains("Headset") && phone.core.Invites == 1,
                    "Unplug missed notice, repeated notice or retried");
            }
        }
        var moved = Headset();
        await moved.PullCallAsync(Grant(), default);
        var rerouted = moved.call!;
        rerouted.OutputAudioDevice = moved.core.ExtendedAudioDevices[0];
        moved.Emit(rerouted, CallState.StreamsRunning);
        Check(rerouted.Terminated && rerouted.SpeakerMuted, "Native route change ignored at media start");

        var race = Headset();
        race.muted = true;
        await race.ValidateCallPullAudioAsync(default);
        var local = new Call();
        race.core.OnReload = () => race.Emit(local, CallState.IncomingReceived);
        await Reject(race, Grant());
        Check(race.call == local && race.incoming && !local.Terminated && !race.muted && race.core.MicEnabled,
            "Incoming call lost or muted during final device check");
        race.Emit(local, CallState.StreamsRunning);
        await race.MuteAsync(true);
        await Reject(race, Grant());
        Check(race.muted && !race.core.MicEnabled && !local.Terminated, "Rejected pull unmuted the local call");

        foreach (var phase in new[] { CallState.OutgoingInit, CallState.OutgoingProgress, CallState.OutgoingRinging,
                                       CallState.Connected, CallState.StreamsRunning })
        {
            var phone = Headset();
            await phone.PullCallAsync(Grant(), default);
            var pc = phone.call!;
            phone.Emit(pc, phase);
            var ringing = new Call();
            phone.Emit(ringing, CallState.IncomingReceived);
            if (phase is CallState.Connected or CallState.StreamsRunning)
                Check(phone.call == pc && !pc.Terminated && phone.sessions[ringing].Declined,
                    "Incoming call interrupted an already connected conversation");
            else
            {
                phone.Emit(pc, CallState.End);
                phone.Emit(pc, CallState.Released);
                Check(pc.Terminated && phone.call == ringing && phone.incoming && !phone.sessions[ringing].Declined &&
                    !ringing.Terminated && phone.core.Invites == 1, "Local caller lost while waiting for the PC leg");
            }
        }

        var defaults = new SipEngine();
        await defaults.ValidateCallPullAudioAsync(default);
        defaults.core.DefaultOutputAudioDevice = defaults.core.ExtendedAudioDevices[2];
        var unused = Grant();
        await Reject(defaults, unused);
        Check(!unused.IsValid, "Unsent grant remained reusable after a default endpoint change");

        using var cancel = new CancellationTokenSource();
        var delayed = Headset();
        delayed.core.OnReload = cancel.Cancel;
        await Reject(delayed, Grant(), cancel.Token);
        var expires = Grant();
        delayed.core.OnReload = () => expires.LimitToRequest(Environment.TickCount64 - 16_000);
        await Reject(delayed, expires);

        foreach (var terminal in new[] { CallState.Error, CallState.End, CallState.Released, (CallState?)null })
        foreach (var callback in new[] { false, true })
        {
            var phone = Headset();
            var archived = 0;
            Call? attempted = null;
            phone.CallEnded += _ => archived++;
            phone.core.ReturnNull = terminal is null;
            phone.core.OnInvite = (leg, _) =>
            {
                attempted = leg;
                if (callback) { phone.Emit(leg, CallState.OutgoingInit); phone.Emit(leg, terminal!.Value); }
                else leg.State = terminal!.Value;
            };
            var grant = Grant();
            try { await phone.PullCallAsync(grant, default); throw new Exception("Immediate INVITE failure appeared successful"); }
            catch (InvalidOperationException) { }
            await Reject(phone, grant);
            if (terminal is CallState.End or CallState.Error)
                Check(attempted?.RemoteAddress.Headers.Count == 0, "Immediate failure retained a grant in the SDK log");
            Check(phone.call is null && phone.sessions.Count == 0 && phone.core.Invites == 1 && archived == 0,
                "Immediate INVITE failure left or retried a control leg");
        }

        foreach (var terminal in new[] { CallState.Error, CallState.End, CallState.Released })
        foreach (var hangUp in new[] { false, true })
        {
            var phone = Headset();
            var notices = new List<string>();
            var historyRefreshes = 0;
            phone.CallPullEnded += () => historyRefreshes++;
            phone.CallPullFailed += notices.Add;
            await phone.PullCallAsync(Grant(), default);
            var pc = phone.call!;
            phone.Emit(pc, CallState.Connected);
            phone.Emit(pc, CallState.StreamsRunning);
            Check(!phone.callStatus.Contains("übernommen"), "Local media claimed PBX confirmation");
            if (hangUp) phone.EndAll();
            phone.Emit(pc, terminal);
            phone.Emit(pc, CallState.Released);
            Check(notices.Count == (hangUp ? 0 : 1) && historyRefreshes == 1 && phone.call is null && phone.sessions.Count == 0 &&
                phone.core.Invites == 1, "Early media loss or deliberate hang-up handled incorrectly");
        }
        Console.WriteLine("PASS: headset preflight, unplug, route change, cancellation, expiry, immediate failures and early media loss.");

        foreach (var synchronous in new[] { true, false })
        foreach (var peer in new string?[] { null, "510", "+43720010000" })
        {
            var phone = new SipEngine { preferredInput = "headset-mic", preferredOutput = "headset", muted = true, audioDevicesChanged = false };
            await phone.TestAudioAsync(true);
            int archived = 0, rejected = 0;
            phone.CallEnded += _ => archived++;
            phone.CallPullFailed += _ => rejected++;
            phone.core.OnInvite = (leg, parameters) =>
            {
                Check(!phone.audioDevicesChanged && !phone.core.Testing && phone.core.MicEnabled && !phone.muted &&
                    phone.core.DefaultInputAudioDevice?.Id == "headset-mic" &&
                    phone.core.DefaultOutputAudioDevice?.Id == "headset" &&
                    parameters.InputAudioDevice?.Id == "headset-mic" &&
                    parameters.OutputAudioDevice?.Id == "headset", "Audio not prepared before INVITE");
                Check(leg.RemoteAddress.Username == "*89" && parameters.AudioEnabled && !parameters.VideoEnabled &&
                    parameters.MediaEncryption == MediaEncryption.SRTP && parameters.Headers.Count == 0 &&
                    leg.RemoteAddress.Headers.Count == 1 && leg.RemoteAddress.Headers["X-Fonado-Pull"] == new string('a', 32),
                    "Unexpected pull target, repeated dialog credential or media");
                if (synchronous) phone.Emit(leg, CallState.OutgoingInit);
            };
            var grant = Grant(peer);
            await phone.PullCallAsync(grant, default);
            var active = phone.call!;
            if (!synchronous) phone.Emit(active, CallState.OutgoingInit);
            Check(active.RemoteAddress.Headers.Count == 1, "Grant removed before delayed INVITE");
            phone.Emit(active, CallState.OutgoingProgress);
            Check(active.RemoteAddress.Headers.Count == 0, "One-time header remained in dialog after INVITE");
            Check(phone.LiveNumber(active) == (peer ?? "anonymous") && phone.peer != "*89", "Control code leaked into display");
            await Reject(phone, Grant());
            phone.Emit(active, CallState.Connected);
            phone.Emit(active, CallState.StreamsRunning);
            Check(phone.Active && phone.CanTransfer && !phone.incoming, "No normal call controls");
            await phone.MuteAsync(true);
            Check(phone.muted && !phone.core.MicEnabled, "Mute did not apply to pulled call");
            await phone.HoldAsync(true);
            phone.Emit(active, CallState.Paused);
            Check(phone.Held && phone.CanTransfer, "Hold unavailable on pulled call");
            await phone.HoldAsync(false);
            phone.Emit(active, CallState.StreamsRunning);
            Check(phone.Active && phone.muted && !phone.core.MicEnabled && active.Resumes == 1, "Resume lost mute");
            await phone.MuteAsync(false);
            Check(!phone.muted && phone.core.MicEnabled, "Microphone did not reactivate");
            active.RemoteParams.Identity = "<sip:*89@demo.invalid>";
            phone.Emit(active, CallState.UpdatedByRemote);
            Check(phone.LiveNumber(active) == (peer ?? "anonymous"), "Control code leaked via connected line");
            active.RemoteParams.Identity = "<sip:500@demo.invalid>";
            active.RemoteParams.Privacy = "none";
            phone.Emit(active, CallState.UpdatedByRemote);
            Check(phone.LiveNumber(active) == (peer is null ? "anonymous" : "500"), "Wrong pulled connected line or anonymity");
            phone.sessions[active].FirstMediaAt = Environment.TickCount64 - 30_000;
            phone.Emit(active, CallState.End);
            await Reject(phone, grant);
            Check(phone.call is null && phone.sessions.Count == 0 && archived == 0 && rejected == 0, "Control leg persisted or retained");
            await phone.PullCallAsync(Grant(), default);
            phone.Emit(phone.call!, CallState.Error);
            Check(phone.call is null && archived == 0 && rejected == 1 && phone.core.Invites == 2, "SIP failure retained or retried pull");
            phone.core.OnInvite = (leg, parameters) => Check(parameters.Headers.Count == 0 && leg.RemoteAddress.Headers.Count == 0,
                "Credential forwarded on ordinary call");
            phone.Invite("102");
        }
        Console.WriteLine("PASS: single-use call pull, audio readiness, safe display, local call priority and failed handoff.");
    }
}
