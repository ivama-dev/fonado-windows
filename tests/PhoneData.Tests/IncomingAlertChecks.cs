using Linphone;

namespace Fonado.Windows.Telephony;

public sealed partial class SipEngine
{
    internal static void CheckIncomingAlert()
    {
        static void Check(bool ok, string error) { if (!ok) throw new Exception(error); }
        var active = true;
        var checks = 0;
        var phone = new SipEngine(() => { checks++; return active; });
        var outgoing = new Call { Dir = CallDir.Outgoing };
        phone.ConfigureIncomingAlert(phone.core, outgoing);
        Check(checks == 0 && !outgoing.Params.RingingDisabled && phone.core.HidEnabled, "Outgoing call changed");

        foreach (var originalHid in new[] { true, false })
        {
            phone.core.HidEnabled = originalHid;
            phone.core.MicEnabled = false;
            var first = new Call();
            phone.ConfigureIncomingAlert(phone.core, first);
            Check(first.Params.RingingDisabled && !first.Params.ToneIndicationsEnabled && !phone.core.HidEnabled,
                "Too late: sound or HID enabled before IncomingReceived");
            phone.Emit(first, CallState.IncomingReceived);
            Check(phone.incoming && phone.callStatus == SipSnapshot.TeamsAlert && !phone.core.MicEnabled,
                "Expected visual alert with no microphone action");
            var second = new Call();
            phone.ConfigureIncomingAlert(phone.core, second);
            phone.Emit(second, CallState.IncomingReceived);
            phone.Emit(second, CallState.Error);
            phone.Emit(second, CallState.Released);
            Check(!phone.core.HidEnabled && phone.quietCalls.Count == 1 && phone.call == first,
                "A second busy call restored HID during an active alert");
            active = false;
            phone.Emit(first, CallState.End);
            phone.Emit(first, CallState.Released);
            Check(phone.core.HidEnabled == originalHid && !phone.core.MicEnabled && phone.quietCalls.Count == 0,
                "Cancellation did not preserve original device state");
            var next = new Call();
            phone.ConfigureIncomingAlert(phone.core, next);
            Check(!next.Params.RingingDisabled && next.Params.ToneIndicationsEnabled, "Following call was muted");
            active = true;
        }
        var failed = new SipEngine(() => throw new InvalidOperationException());
        var fallback = new Call();
        failed.ConfigureIncomingAlert(failed.core, fallback);
        failed.Emit(fallback, CallState.IncomingReceived);
        Check(failed.incoming && !fallback.Params.RingingDisabled && failed.core.HidEnabled, "Detection failure hid call");
        Console.WriteLine("PASS: early Teams alerts, overlapping calls, HID restoration, no mic change, error fallback.");
    }
}
