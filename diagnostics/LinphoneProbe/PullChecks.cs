using Fonado.Windows.Accounts;
using Fonado.Windows.Telephony;
using Linphone;
using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;

namespace Fonado.Windows.Telephony
{
    public sealed partial class SipEngine
    {
        // File mode intentionally has no input/output routes. Exercise the same
        // header on this leg, without weakening the production device checks.
        internal Task InviteFilePeerAsync(CallPullGrant grant) => Enqueue(() =>
        {
            if (!core!.UseFiles) throw new InvalidOperationException();
            var parameters = core.CreateCallParams(null);
            parameters.AudioEnabled = true;
            parameters.VideoEnabled = false;
            parameters.MediaEncryption = MediaEncryption.SRTP;
            var address = Factory.Instance.CreateAddress($"sip:*89@{domain}");
            SetPullHeader(address, grant);
            call = core.InviteAddressWithParams(address, parameters);
        });

        internal Task CheckPullAddressesAsync(string token) => Enqueue(() =>
        {
            bool RetainsToken(Address? address) => address?.AsString()?.Contains(token) == true ||
                address?.GetHeader("X-Fonado-Pull") is { Length: > 0 };
            if (call is null || RetainsToken(call.RemoteAddress) || RetainsToken(call.ToAddress) ||
                RetainsToken(call.CallLog?.RemoteAddress) || call.Params.GetCustomHeader("X-Fonado-Pull") is { Length: > 0 })
                throw new InvalidOperationException();
        });
    }
}

namespace Fonado.Windows.Diagnostics
{
    public static partial class CallChecks
    {
        // Keep SIP and SDP entirely in memory. Even synthetic SRTP keys and
        // grants must never be logged or included in assertion failures.
        public static async Task RunPullAsync(bool answer)
        {
            using var peer = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
            using var media = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            var port = ((IPEndPoint)peer.Client.LocalEndPoint!).Port;
            var mediaPort = ((IPEndPoint)media.Client.LocalEndPoint!).Port;
            var engine = new SipEngine(null);
            var events = new ConcurrentQueue<SipSnapshot>();
            var failures = new ConcurrentQueue<string>();
            var archived = new ConcurrentQueue<CallHistoryEntry>();
            int ended = 0;
            engine.CallPullEnded += () => Interlocked.Increment(ref ended);
            engine.Changed += events.Enqueue;
            engine.CallPullFailed += failures.Enqueue;
            engine.CallEnded += archived.Enqueue;
            try
            {
                await engine.Ready.WaitAsync(deadline.Token);
                var local = await engine.ConfigureLoopbackAsync(answer ? SyntheticAudio() : null);
                Check(local > 0, "SIP transport not listening");
                await engine.PointAtLoopbackAsync(port);
                var token = Guid.NewGuid().ToString("N");
                var grant = new CallPullGrant { ExpiresIn = 15, PullToken = token };
                var key = Convert.ToBase64String(RandomNumberGenerator.GetBytes(30));
                if (answer) await engine.InviteFilePeerAsync(grant);
                else
                {
                    // Verify the actual production path with real device IDs.
                    // Reject the INVITE without opening any media device.
                    await engine.ValidateCallPullAudioAsync(deadline.Token);
                    await engine.PullCallAsync(grant, deadline.Token);
                }

                async Task<string> Receive()
                {
                    var packet = await peer.ReceiveAsync(deadline.Token);
                    Check(packet.RemoteEndPoint.Equals(new IPEndPoint(IPAddress.Loopback, local)), "Unexpected SIP sender");
                    return Encoding.ASCII.GetString(packet.Buffer);
                }
                bool Clean(string message) => !message.Contains(token) && !message.Contains("X-Fonado-Pull", StringComparison.OrdinalIgnoreCase);
                for (int step = 0; step < (answer ? 3 : 1); step++)
                {
                    bool hold = step == 1;
                    if (step > 0) await engine.HoldAsync(hold);
                    var message = await Receive();
                    var headers = message.Split("\r\n\r\n", 2)[0].Split("\r\n");
                    string Header(string name) => headers.Single(line => line.StartsWith(name + ":", StringComparison.OrdinalIgnoreCase));
                    Check(headers[0] == $"INVITE sip:*89@127.0.0.1:{port} SIP/2.0", "Pull destination");
                    if (step == 0)
                    {
                        Check(Header("X-Fonado-Pull") == "X-Fonado-Pull: " + token &&
                            message.Split(token).Length == 2 && !grant.IsValid, "Pull header must be single-use");
                        await engine.CheckPullAddressesAsync(token);
                    }
                    else Check(Clean(message), "Pull header repeated during hold or resume");
                    Check(message.Contains(" RTP/SAVP ") && message.Contains("\r\na=crypto:") &&
                        !message.Contains(" RTP/AVP "), "Secure audio offer");

                    var to = Header("To") + (step == 0 ? ";tag=probe" : "");
                    var response = string.Join("\r\n", answer ? "SIP/2.0 200 OK" : "SIP/2.0 486 Busy Here",
                        Header("Via"), Header("From"), to, Header("Call-ID"), Header("CSeq"), "");
                    if (answer)
                    {
                        var sdp = string.Join("\r\n", "v=0", $"o=probe 101 {step + 1} IN IP4 127.0.0.1",
                            "s=probe", "c=IN IP4 127.0.0.1", "t=0 0", $"m=audio {mediaPort} RTP/SAVP 0",
                            "a=rtpmap:0 PCMU/8000", $"a=rtcp:{mediaPort}", $"a=crypto:1 AES_CM_128_HMAC_SHA1_80 inline:{key}",
                            hold ? "a=recvonly" : "a=sendrecv", "");
                        response += string.Join("\r\n", $"Contact: <sip:*89@127.0.0.1:{port}>",
                            "Content-Type: application/sdp", $"Content-Length: {sdp.Length}", "", sdp);
                    }
                    else response += "Content-Length: 0\r\n\r\n";
                    await peer.SendAsync(Encoding.ASCII.GetBytes(response), new IPEndPoint(IPAddress.Loopback, local), deadline.Token);
                    var ack = await Receive();
                    Check(ack.StartsWith("ACK ") && Clean(ack), "Expected ACK without pull header");
                    if (!answer)
                    {
                        await Wait(() => events.Any(e => e.InCall) && !events.Last().InCall, "rejected pull");
                        Check(events.Where(e => e.InCall).All(e => e.Peer == "anonymous" && e.OriginalPeer == "anonymous") &&
                            failures.Count == 1 && Volatile.Read(ref ended) == 1 && archived.IsEmpty, "Rejected pull display, failure or history");
                        Console.WriteLine("PASS: native pull preflight, single-use INVITE header, SRTP offer, 486 rejection and no extra history.");
                        return;
                    }
                    await Wait(() => hold ? events.Last().Held : events.Last() is { Active: true, HoldPending: false }, "media state " + step);
                    if (!hold) await engine.CheckFileMediaAsync();
                    await engine.CheckPullAddressesAsync(token);
                }
                await engine.HangUpAsync();
                var bye = await Receive();
                Check(bye.StartsWith("BYE ") && Clean(bye), "Expected BYE without pull header");
                Console.WriteLine("PASS: file audio with negotiated SRTP and no pull header on ACK, hold, resume or BYE.");
            }
            finally { await engine.StopAsync().WaitAsync(TimeSpan.FromSeconds(10)); }
        }
    }
}
