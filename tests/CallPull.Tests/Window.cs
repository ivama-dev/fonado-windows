using Fonado.Windows.Accounts;
using Fonado.Windows.Telephony;
using Microsoft.UI.Xaml;
using System.Net;
using System.Text.Json;

namespace Microsoft.UI.Xaml
{
    internal enum Visibility { Visible, Collapsed }
    internal class RoutedEventArgs { }
    internal class Control { public bool IsEnabled, IsOpen; public Visibility Visibility; public string Text = "", Content = ""; }
}
namespace Fonado.Windows.Telephony
{
    public sealed partial class SipEngine
    {
        public int Dials => core.Invites;
        public bool LocalIncoming => call is { Terminated: false } && incoming;
        public bool ActiveLeg => call is { Terminated: false };
        public void SetHeadset() { preferredInput = "headset-mic"; preferredOutput = "headset"; }
        public void Disconnect(string id) => core.ExtendedAudioDevices = core.ExtendedAudioDevices.Where(d => d.Id != id).ToArray();
        public void OnAudioCheck(Action action) => core.OnReload = action;
        public void Receive() => Emit(new(), Linphone.CallState.IncomingReceived);
        public void FailInvite() => core.ReturnNull = true;
        public void OnOutgoing(Action action) => core.OnInvite = (leg, _) =>
        {
            Emit(leg, Linphone.CallState.OutgoingInit);
            action();
        };
    }
}
namespace Fonado.Windows
{
public sealed partial class MainWindow
{
    private bool closed = false, modalOpen = false, audioDialogOpen = false, presenceForeground = true;
    private readonly AccountClient account;
    private SipSnapshot snapshot = new(true,false,false,false,"","");
    private TeamPresenceState? phonePresence = new("tenant","me");
    private string activeTenant = "tenant", accountId = "me";
    private SipEngine? engine = new();
    private CancellationTokenSource? operation = null, presenceLifetime = new();
    private bool closingWithEngine = false, quitDialogOpen = false, previewMode = false, callActionPending = false;
    private int presenceSession;
    private Control CallPullPanel = new(), CallPullCaption = new(), CallPullButton = new(), Notice = new();
    private void ShowNotice(string message) { Notice.IsOpen = true; Notice.Text = message; }
    private void ResetSession() => account.SignOut();
    private void StopMicrophoneMeter() { }
    private void StopSpeakerTest() { }
    private sealed class Store : IDeviceSessionStore { public void Save(DeviceSession s) {} public DeviceSession? Load() => null; public void Clear() {} }
    private sealed class Http : HttpMessageHandler
    {
        public readonly TaskCompletionSource Grant = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public HttpStatusCode Code = HttpStatusCode.OK;
        public int Count;
        public bool Offline;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            if (request.RequestUri!.AbsolutePath == "/v1/account/password")
                return new(HttpStatusCode.OK) { Content = new StringContent("{\"token\":\"sample-session\"}") };
            ++Count;
            // Deliberately ignore cancellation until the late response arrives.
            await Grant.Task;
            if (Offline) throw new HttpRequestException("private network detail");
            return new(Code){Content = new StringContent(JsonSerializer.Serialize(new{pull_token = new string('b', 32), peer_number = "530", expires_in = 15}))};
        }
    }
    private readonly Http handler = new();
    private MainWindow()
    {
        account = new(handler,new Store(),Guid.NewGuid().ToString());
        engine!.SetHeadset();
        engine.CallPullFailed += ShowNotice;
    }
    private double observation;
    private void Refresh(char id = 'a', string platform = "ios", bool render = true)
    {
        observation = Math.Max(observation + 0.001, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()/1000d);
        if (!phonePresence!.TryApply(new PresenceSnapshot{SchemaVersion=1,TenantId="tenant",SelfUserId="me",CollectorAvailable=true,
            ObservedAt=observation, ExpiresAt=observation+15, Members=[new CallPresence{UserId="me",State="busy",CallCount=1}],
            CallPull=new CallPullOffer{CallId=new string(id,32),Platform=platform}})) throw new Exception("Test presence rejected");
        if (render) RenderCallPull();
    }
    private void Click() => CallPullClicked(this, new());
    private void Background()
    {
        presenceForeground = false;
        presenceLifetime!.Cancel();
        presenceLifetime = null;
        RenderCallPull();
    }
    private async Task Complete()
    {
        handler.Grant.SetResult();
        for (int i=0; i<200 && pullAttempt!=null; i++) await Task.Delay(5);
        if (pullAttempt!=null) throw new Exception("Attempt did not complete");
    }
    public static async Task Main()
    {
        foreach (var scenario in new[]{"ok","busy","conflict","changed","logout","lost","background","expired","otheroperation",
            "incoming","brief-incoming","identity","tenant","focus-restored","audio-dialog","network","server-error","unauthorized",
            "unplugged","invite-failed","outgoing-focus","incoming-before-sip","same-call","changed-back","focus-before-sip",
            "visible-unfocused"})
        {
            var w=new MainWindow();
            using var account = w.account;
            await account.PasswordAsync("test@example.invalid","test",default);
            w.presenceSession=account.SessionGeneration;
            w.Refresh();
            if(w.CallPullPanel.Visibility!=Visibility.Visible || !w.CallPullButton.IsEnabled ||
                w.CallPullCaption.Text!="Gespräch am iPhone" || w.CallPullButton.Content!="Hier übernehmen") throw new Exception("Offer missing");
            var phone = w.engine!;
            w.Click(); w.Click();
            if(w.handler.Count!=1 || w.CallPullButton.IsEnabled || w.callActionPending)throw new Exception("duplicate or call controls locked");
            switch(scenario)
            {
                case "busy":w.snapshot=w.snapshot with {InCall=true};break;
                case "conflict":w.handler.Code=HttpStatusCode.Conflict;break;
                case "logout":account.SignOut();break;
                case "lost":w.snapshot=w.snapshot with {Registered=false};break;
                case "background":w.Background();break;
                case "visible-unfocused":
                    w.presenceForeground = false;
                    w.RenderCallPull();
                    if (w.pullAttempt?.IsCancellationRequested != true || w.CallPullPanel.Visibility != Visibility.Collapsed ||
                        w.presenceLifetime is not { IsCancellationRequested: false } || w.phonePresence?.Current is null)
                        throw new Exception("Losing focus must cancel the pull without stopping presence");
                    w.presenceForeground = true;
                    w.Refresh();
                    break;
                case "changed":w.Refresh('c');break;
                case "expired":w.phonePresence!.Clear();break;
                case "otheroperation":w.operation=new();break;
                case "incoming":w.snapshot = w.snapshot with {Incoming=true};break;
                case "brief-incoming":
                    w.snapshot = w.snapshot with {InCall=true,Incoming=true}; w.RenderCallPull();
                    w.snapshot = w.snapshot with {InCall=false,Incoming=false}; break;
                case "identity":w.accountId="other";break;
                case "tenant":w.activeTenant="other";break;
                case "focus-restored":w.Background(); w.presenceForeground=true; w.presenceLifetime=new(); w.Refresh();break;
                case "audio-dialog":w.audioDialogOpen=true;w.RenderCallPull();w.audioDialogOpen=false;break;
                case "network":w.handler.Offline=true;break;
                case "server-error":w.handler.Code=HttpStatusCode.ServiceUnavailable;break;
                case "unauthorized":w.handler.Code=HttpStatusCode.Unauthorized;break;
                case "unplugged":phone.Disconnect("headset");break;
                case "invite-failed":phone.FailInvite();break;
                case "outgoing-focus":
                    phone.OnOutgoing(() => { w.snapshot=w.snapshot with {InCall=true}; w.RenderCallPull(); w.Background(); });
                    break;
                case "incoming-before-sip":phone.Receive();break;
                case "focus-before-sip":phone.OnAudioCheck(w.Background);break;
                case "same-call":w.Refresh();break;
                case "changed-back":w.Refresh('c');w.Refresh();break;
            }
            w.RenderCallPull();
            await w.Complete();
            var expected = scenario is "ok" or "same-call" or "outgoing-focus" or "invite-failed" ? 1 : 0;
            if(w.handler.Count!=1 || phone.Dials!=expected ||
               (scenario=="conflict" && (!w.Notice.IsOpen || w.CallPullPanel.Visibility!=Visibility.Collapsed)))throw new Exception(scenario);
            if(scenario=="incoming-before-sip" && !phone.LocalIncoming)throw new Exception("Incoming displaced");
            if(scenario=="outgoing-focus" && (!phone.ActiveLeg || w.Notice.IsOpen))throw new Exception("OutgoingInit interrupted");
            if(scenario is "network" or "server-error" or "unauthorized" or "unplugged" or "invite-failed" or "background" or "expired" or "focus-before-sip"
                && (!w.Notice.IsOpen || w.Notice.Text.Contains("private network detail") || w.Notice.Text.Contains(new string('b',32))))
                throw new Exception("Missing or unsafe feedback: "+scenario);
            if(scenario is "conflict" or "network" or "server-error" or "unplugged" or "invite-failed" or "ok" or "focus-restored")
            {
                w.Refresh(); w.Click();
                if(w.CallPullButton.IsEnabled || w.CallPullPanel.Visibility!=Visibility.Collapsed || w.handler.Count!=1)
                    throw new Exception("Replayed on next poll: "+scenario);
                w.Refresh('d',"android");
                if(!w.CallPullButton.IsEnabled || w.CallPullCaption.Text!="Gespräch am Android-Gerät")throw new Exception("New offer blocked");
            }
            if(scenario=="network")
            {
                var id = new string('a',32);
                var remaining = w.pullBlockedUntil[id] - Environment.TickCount64;
                if(remaining is < 13500 or > 15000)throw new Exception("Unsafe retry interval");
                w.pullBlockedUntil[id] = Environment.TickCount64 - 1; // Advance past the possible grant lifetime.
                w.handler.Offline = false;
                w.Refresh();
                if(!w.CallPullButton.IsEnabled || w.handler.Count!=1 || phone.Dials!=0)throw new Exception("Automatic network retry");
                w.Click();
                if(w.handler.Count!=2 || phone.Dials!=1)throw new Exception("Manual retry missing");
            }
            Console.WriteLine("PASS "+scenario);
        }

        foreach (var scenario in new[]{"missing-mic","missing-speaker","incoming-preflight","changed-preflight","stale-button",
            "lost-focus","cancelled-lifetime","modal","busy-action","quit","before-click-expiry"})
        {
            var w=new MainWindow();
            using var account = w.account;
            await account.PasswordAsync("test@example.invalid","test",default);
            w.presenceSession=account.SessionGeneration;
            w.Refresh();
            var phone = w.engine!;
            switch(scenario)
            {
                case "missing-mic":phone.Disconnect("headset-mic");break;
                case "missing-speaker":phone.Disconnect("headset");break;
                case "incoming-preflight":phone.OnAudioCheck(phone.Receive);break;
                case "changed-preflight":phone.OnAudioCheck(()=>w.Refresh('e'));break;
                case "stale-button":w.Refresh('e',render:false);break;
                case "lost-focus":w.presenceForeground=false;break;
                case "cancelled-lifetime":w.presenceLifetime!.Cancel();break;
                case "modal":w.modalOpen=true;break;
                case "busy-action":w.callActionPending=true;break;
                case "quit":w.quitDialogOpen=true;break;
                case "before-click-expiry":w.phonePresence!.Current!.ExpiresAt=0;break;
            }
            w.Click();
            if(w.handler.Count!=0 || phone.Dials!=0 || w.pullAttempt!=null)throw new Exception(scenario);
            if(scenario.StartsWith("missing-") && (!w.Notice.IsOpen || !w.Notice.Text.Contains("Audio") || !w.CallPullButton.IsEnabled))
                throw new Exception("Missing audio feedback or manual retry");
            if(scenario=="incoming-preflight" && !phone.LocalIncoming)throw new Exception("Incoming displaced by preflight");
            if(scenario is "lost-focus" or "cancelled-lifetime" or "modal" or "busy-action" or "quit" or "before-click-expiry"
                && w.CallPullButton.IsEnabled)throw new Exception("Stale button still enabled");
            Console.WriteLine("PASS "+scenario);
        }
    }
}
}
