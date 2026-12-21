using Linphone;

namespace Fonado.Windows.Telephony;

public sealed partial class SipEngine
{
    // SIP worker only. Take one decision per INVITE, even if Teams ends while it rings.
    private readonly Func<bool> teamsCallActive;
    private readonly HashSet<Call> quietCalls = [];
    private bool restoreHeadsetControl;

    private void ConfigureIncomingAlert(Core owner, Call native)
    {
        // In 5.5.39 the tone manager and USB headset are notified BEFORE the
        // IncomingReceived callback. CallCreated runs before either of them.
        try
        {
            if (native.Dir != CallDir.Incoming || !teamsCallActive()) return;

            var parameters = owner.CreateCallParams(native);
            parameters.DisableRinging(true);
            parameters.ToneIndicationsEnabled = false; // Also suppress the call-waiting beep.
            native.Params = parameters;

            // HID is core-wide. Keep it suspended through decline/cancel/end so
            // the SDK cannot send an end-call command to the Teams headset.
            if (quietCalls.Add(native) && quietCalls.Count == 1 && owner.HidEnabled)
            {
                restoreHeadsetControl = true;
                owner.HidEnabled = false;
            }
        }
        catch { /* Never break SIP delivery if Windows or the SDK cannot configure an alert. */ }
    }

    private void FinishIncomingAlert(Call native)
    {
        if (!quietCalls.Remove(native) || quietCalls.Count != 0 || !restoreHeadsetControl) return;
        restoreHeadsetControl = false;
        try { core!.HidEnabled = true; }
        catch { /* Call teardown must still complete if the headset disappeared. */ }
    }
}

