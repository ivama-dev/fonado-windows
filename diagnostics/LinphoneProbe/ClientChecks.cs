using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using Fonado.Windows.Accounts;
using Fonado.Windows.Telephony;
using Linphone;

namespace Fonado.Windows.Telephony
{
    // Only the standalone probe can supply this short-lived local test issuer.
    public sealed partial class SipEngine
    {
        internal static string? LoopbackIssuer { get; set; }
        private void ConfigureTestRegistrar()
        {
            core!.RootCaData = LoopbackIssuer ?? throw new InvalidOperationException();
            core.UseFiles = true;
            core.Ring = null!;
        }

        internal static void VerifyClientPorts(Core engine)
        {
            var ports = engine.TransportsUsed;
            if (ports.UdpPort != 0 || ports.TcpPort != 0 || ports.TlsPort != -2)
                throw new InvalidOperationException($"Unexpected SIP transports: UDP={ports.UdpPort}, TCP={ports.TcpPort}, TLS={ports.TlsPort}");
        }
        internal Task CheckClientAsync() => Enqueue(() => VerifyClientPorts(core!));
    }
}

namespace Fonado.Windows.Diagnostics
{
    public static partial class CallChecks
    {
        // Simulate the PBX on IPv4 loopback. Nothing is installed in a trust store.
        internal static async Task RunClientAsync()
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(25));
            var ct = timeout.Token;
            using var issuerKey = RSA.Create(2048);
            using var key = RSA.Create(2048);
            var now = DateTimeOffset.UtcNow;
            var issuerRequest = new CertificateRequest("CN=Fonado local probe", issuerKey, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            issuerRequest.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
            issuerRequest.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyCertSign, true));
            using var issuer = issuerRequest.CreateSelfSigned(now.AddMinutes(-5), now.AddHours(1));
            var request = new CertificateRequest("CN=127.0.0.1", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            var names = new SubjectAlternativeNameBuilder();
            names.AddIpAddress(IPAddress.Loopback);
            request.CertificateExtensions.Add(names.Build());
            using var pub = request.Create(issuer, now.AddMinutes(-1), now.AddMinutes(10), RandomNumberGenerator.GetBytes(16));
            // Schannel needs a key container. Dispose the temporary user key with the
            // certificate. Never persist it or add the test issuer to any system store.
            using var pair = pub.CopyWithPrivateKey(key);
            var pfx = pair.Export(X509ContentType.Pkcs12);
            using var server = X509CertificateLoader.LoadPkcs12(pfx, null, X509KeyStorageFlags.UserKeySet);
            CryptographicOperations.ZeroMemory(pfx);
            using var pbx = new TcpListener(IPAddress.Loopback, 0);
            pbx.Start(1);
            var port = ((IPEndPoint)pbx.LocalEndpoint).Port;
            SipEngine.LoopbackIssuer = issuer.ExportCertificatePem() + "\n";
            var phone = new SipEngine(new SipConfiguration {
                Username = "500", AuthenticationName = "500", Password = "probe-only",
                Server = "127.0.0.1", Domain = "127.0.0.1", Port = port, Transport = "TLS",
                MediaEncryption = "SRTP", MediaEncryptionMandatory = true
            });
            var registered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var incoming = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            phone.Changed += s => {
                if (s.Registered) registered.TrySetResult();
                if (s.Registered && s.Incoming && s.Peer == "100") incoming.TrySetResult();
            };
            var step = "start";
            try
            {
                await phone.Ready.WaitAsync(ct);
                step = "outbound TLS connection";
                using var peer = await pbx.AcceptTcpClientAsync(ct);
                pbx.Stop();
                using var tls = new SslStream(peer.GetStream());
                await tls.AuthenticateAsServerAsync(new SslServerAuthenticationOptions {
                    ServerCertificate = server, EnabledSslProtocols = System.Security.Authentication.SslProtocols.Tls12
                }, ct);
                step = "REGISTER";
                using var reader = new StreamReader(tls, Encoding.ASCII, leaveOpen: true);
                var lines = new List<string>();
                while (await reader.ReadLineAsync(ct) is { Length: > 0 } line) lines.Add(line);
                Check(lines.Count > 0 && lines[0].StartsWith("REGISTER "), "Missing REGISTER on TLS channel");
                string Field(string name) => lines.Single(s => s.StartsWith(name + ":", StringComparison.OrdinalIgnoreCase));
                var contact = Field("Contact");
                var start = contact.IndexOf('<') + 1;
                Check(start > 0 && contact.IndexOf('>') > start, "Invalid REGISTER contact");
                var target = contact[start..contact.IndexOf('>')];
                Check(!target.Contains(":-2") && !target.Contains(":0;"), "Unusable TLS contact");
                var ok = string.Join("\r\n", "SIP/2.0 200 OK", Field("Via"), Field("From"), Field("To") + ";tag=pbx",
                    Field("Call-ID"), Field("CSeq"), contact, "Expires: 600", "Content-Length: 0", "", "");
                await tls.WriteAsync(Encoding.ASCII.GetBytes(ok), ct);
                step = "registered";
                await registered.Task.WaitAsync(ct);
                await phone.CheckClientAsync();
                Console.WriteLine("PASS: verified outbound TLS registration without SIP listeners (UDP=0, TCP=0, TLS=-2).");
                step = "inbound INVITE on the same connection";
                var offer = string.Join("\r\n", "v=0", "o=probe 1 1 IN IP4 127.0.0.1", "s=probe", "c=IN IP4 127.0.0.1",
                    "t=0 0", "m=audio 40566 RTP/SAVP 0", "a=rtpmap:0 PCMU/8000",
                    "a=crypto:1 AES_CM_128_HMAC_SHA1_80 inline:" + Convert.ToBase64String(RandomNumberGenerator.GetBytes(30)), "");
                var invite = string.Join("\r\n", $"INVITE {target} SIP/2.0", $"Via: SIP/2.0/TLS 127.0.0.1:{port};branch=z9hG4bKprobe",
                    "From: <sip:100@127.0.0.1>;tag=probe", "To: <sip:500@127.0.0.1>", "Call-ID: fonado-probe@127.0.0.1",
                    "CSeq: 1 INVITE", "Max-Forwards: 70", $"Contact: <sip:100@127.0.0.1:{port};transport=tls>",
                    "Content-Type: application/sdp", $"Content-Length: {offer.Length}", "", offer);
                await tls.WriteAsync(Encoding.ASCII.GetBytes(invite), ct);
                await incoming.Task.WaitAsync(ct);
                await phone.CheckClientAsync();
                await phone.HangUpAsync().WaitAsync(ct);
                Console.WriteLine("PASS: extension 100 rang 500 over the established TLS connection. No audio accepted.");
            }
            catch (Exception ex) { throw new Exception($"Client test {step}: {ex.Message}", ex); }
            finally
            {
                await phone.StopAsync().WaitAsync(TimeSpan.FromSeconds(10));
                SipEngine.LoopbackIssuer = null;
            }
        }
    }
}
