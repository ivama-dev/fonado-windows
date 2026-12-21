# Windows Linphone binding probe

The diagnostic links the production SipEngine sources against the same Fonado x64 build of Linphone SDK 5.5.39 as the Windows app. It has a separate data directory under its build output, opens no user account and needs no backend. Test calls stay on IPv4 loopback. Only tests with synthetic file audio accept a call.

## Reproduce

Follow [SDK-SOURCES.md](../../SDK-SOURCES.md) to populate the pinned SDK cache. From the repository root in PowerShell 7, run these checks with the .NET SDK selected by global.json.

```powershell
./Restore-NativeSdk.ps1 -VerifyOnly
dotnet run --project diagnostics/LinphoneProbe
dotnet run --project diagnostics/LinphoneProbe --no-build -- --client
dotnet run --project diagnostics/LinphoneProbe --no-build -- --audio
dotnet run --project diagnostics/LinphoneProbe --no-build -- --calls
dotnet run --project diagnostics/LinphoneProbe --no-build -- --pull
```

The native version API may report the upstream CMake fallback 5.5.0. Use the verified SDK manifest to identify the build. The probe copies the wrapper, DLLs, WASAPI and WebRTC plugins, BELR grammars, certificates and sounds from the local cache.

## Coverage

- `--calls` injects only the Teams activity decision. It checks actual Linphone call parameters and HID state, caller cancellation, the next audible call, and explicit acceptance with synthetic audio. A live Teams client and a physical headset require a separate Windows acceptance test.

- The default mode creates, starts, iterates and stops three cores without registration or listening SIP transports.
- `--client` runs a TLS registrar on an ephemeral port on 127.0.0.1. The probe generates a short-lived issuer solely for this test and installs no trusted certificate. It checks the outbound REGISTER using the production client engine and sends an inbound INVITE on the established connection. Both after registration and while ringing, the SDK must report UDP and TCP disabled and TLS in client-only mode. This test does not grant application firewall permissions or predict how a managed Windows device handles media.
- `--audio` runs three engine lifecycles, checks audio device enumeration, refresh, parameter routing, invalid-device rejection and shutdown. It starts no microphone or speaker test.
- `--calls` uses three local engines with generated audio. It checks negotiated SRTP, incoming calls, answer, mute, DTMF, hold and resume, consultation and return, attended and blind transfer, rejected transfer recovery, DND and call history. Optional `--trace` prints state transitions for the transfer checks.
- `--pull` uses a local SIP peer that inspects packets in memory. The first call uses the full production device preflight and pull path. It needs one available recording device and one playback device. The peer returns SIP 486 immediately, before media starts. Checks cover the destination, a single synthetic grant header, SRTP offer, anonymous display, rejection feedback, address cleanup and no extra history.
- The second `--pull` call uses the production header helper and synthetic file audio. Linphone disables default input and output routes in file mode, so this leg tests signaling separately from hardware preflight. It negotiates SRTP and verifies that the grant appears only on the initial INVITE. The native call addresses, ACK, hold and resume re-INVITEs and BYE must all be free of the grant.

The probe cannot establish live PBX or TLS interoperability, release of a mobile call, headset sound quality or hotplug behavior. Verify those separately on test devices.
