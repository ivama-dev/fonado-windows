# Fonado for Windows

Native Windows softphone built with C#, WinUI 3 and a **Fonado source build of liblinphone SDK 5.5.39**. The client uses liblinphone exclusively; its provisioning request declares `sip_engine: "liblinphone"`. All call controls use actual SDK callbacks.

## Fonado 0.2.5 for Windows

Windows x64 · MSIX **0.2.5.0**. Incoming calls appear silently while the Teams desktop app has an active microphone session on the same PC. You can answer or decline without the call window automatically taking focus. Muting in Teams is compatible with detection as long as Teams keeps the capture session active. Team and Favorites keep line colors up to date while the visible window is unfocused. Internal calls show the team name for a unique extension. **Team → Endgeräte** shows internal extensions and registration status for standalone phones. Search by name or extension. Sign in with a linked Microsoft 365 account or use your existing Fonado login. Your [favorites and groups](FAVORITE-GROUPS.md) sync automatically between Windows and iPhone when both apps use the same Fonado account. Changes made offline sync when you reconnect. See the [0.2.5 source](https://github.com/ivama-dev/fonado-windows/tree/d9ca4cb937a219685cefee6ff3cbdd9cf9844f16) and [release notes](RELEASE-NOTES.md) for details.

Use **Mit Microsoft anmelden** for a linked work account. If necessary, first link the account under **Microsoft 365** in the Fonado customer portal. A firm requiring Microsoft sign-in can direct an explicit email login to the default browser. Outlook contact access is separate. A suspended login shows a local explanation and never launches a retry loop.

To build and test in a clean Windows staging directory, follow [0.2.5 build instructions](BUILD-0.2.5.md). The script produces a local, unsigned Store candidate. It never uploads or submits it.

## Store links and previous release

Install Fonado for Windows from the [Microsoft Store](https://apps.microsoft.com/detail/9NSPVSR5GX14). Find the mobile and desktop clients on the [Fonado apps page](https://fonado.ai/apps/).

[Fonado 0.2.2](https://github.com/ivama-dev/fonado-windows/releases/tag/v0.2.2) (MSIX 0.2.2.0) added favorites sync between Windows and iPhone and sign-in with a linked Microsoft 365 work account.

## Features

- In the tray, type a name, select a specific number with ↑ or ↓ and press Enter to call. Direct dial strings are handled locally.
- Search results include team extensions, favorites, Windows and connected Outlook contacts. Name searches of at least two characters also use the active company's enabled address book (including Odoo).

- Fonado sign-in by email code, password or a linked Microsoft work account, optional DPAPI-protected remembered login and company/extension provisioning.
- Dialpad, incoming/outgoing SRTP audio, mute, hold/resume and direct/consultative transfer.
- Personal favorites and ordered groups synchronized across Windows and iOS, with offline edits and keyboard-accessible move actions. Team extensions are verified against the active company. Includes synchronized call history with All/Missed filters and shared single-call/list deletion.
- Windows contacts, read-only personal Outlook/Microsoft 365 mailbox contacts, an internal team directory and the company Odoo/LDAP address book in the sidebar directly below **Kontakte**. Existing, outgoing and missed calls can display unique directory names while retaining their original callback number and identity.
- Shared PBX telephone presence in team/internal favorites, scoped counterpart names and a 15-second Unknown fallback.
- Shared incoming-call device profiles: quick switch, dynamic Standard, create/edit/delete and per-user/company synchronization.
- Audio device selection, measured microphone levels, local hearing/speaker tests and a compact call window.
- Configurable minimize-to-tray, native status badges/quick actions, taskbar overlays, hide-on-close, network/resume registration refresh and one app instance.
- Windows sign-in startup and background startup, both enabled by default, with explicit opt-outs under **Konto → Fenster & Infobereich**. Manual launches open the main window.
- A compact main-window default that fits the current screen, remembered manual resizing/maximized state and a compact dialpad on shorter displays.

This repository contains the Windows application, tests, assets and build scripts. The Fonado backend and Apple/Android clients are separate projects. Using Fonado services requires an active Fonado account, an assigned extension and company permissions. Publishing the client does not grant access to those services.

## Microsoft sign-in

Link the work account in the Fonado customer portal under **Microsoft 365** before choosing **Mit Microsoft anmelden**. The system browser returns a one-time code to the running app on a temporary IPv4 loopback port. Fonado exchanges it with the original verifier for a regular Fonado session. **Auf diesem PC angemeldet bleiben** enables the same protected device session used for email-code sign-in. Cancel in the app if you close the browser before completing the flow. The listener also closes after five minutes.

This sign-in does not grant Outlook contact access. [Outlook contacts](MICROSOFT-CONTACTS.md) use a separate connection.

## Build

Use Windows 10 19041 or later, Visual Studio 2026 with WinUI application development, .NET SDK 10.0.405 and the Windows SDK 26100. The native SDK integration supports **x64**. ARM64 is explicitly rejected until a matching runtime is integrated.

First restore the matching native runtime and notices using [SDK-SOURCES.md](SDK-SOURCES.md). Then open `Fonado.Windows.slnx` and select x64, or run:

```powershell
./Start-Dev.ps1 -Restore -BuildOnly
./Start-Dev.ps1
```

Development binaries default to ignored `artifacts/dev`; pass `-OutputDirectory` to use a shorter absolute directory when needed for Windows path limits. Store binaries and upload packages default to ignored `artifacts/store` and support the same override. Both build scripts explicitly disable synthetic preview fixtures for the normal client.

Managed dependencies are pinned in `Fonado.Windows/packages.lock.json`. The separate native SDK archive, source inputs and SHA-256 pins are recorded in `native-sdk.json`. `Restore-NativeSdk.ps1` verifies the source-built runtime, resources and notices in an ignored `.sdk` cache. It does not fall back to the earlier vendor archive. See [SDK-SOURCES.md](SDK-SOURCES.md) for source/build delivery and restore arguments. SDK binaries are not committed. Choose **Fonado beenden** before rebuilding; closing the main window keeps the app in the notification area.

For a synthetic UI preview, build Debug with `-p:FonadoDesignPreview=true`. The preview is visibly labeled, uses isolated test storage and creates no real account, SIP registration or call. Release builds cannot enable it.

## Tests

```powershell
./Test.ps1
./Verify-Source.ps1
```

The tests use synthetic identities, responses and audio. Desktop/Microsoft contact storage checks need a normal Windows user context for DPAPI; `./Test.ps1 -SkipDpapi` explicitly skips those checks in a restricted command sandbox. [Native SDK diagnostics](diagnostics/LinphoneProbe/README.md) additionally cover local SRTP call/transfer scenarios.

See [background mode and shell status](DESKTOP-BACKGROUND.md), [favorite groups and synchronization](FAVORITE-GROUPS.md), [device profiles](DEVICE-PROFILES.md), [audio](AUDIO-INTEGRATION.md), [desktop behavior](DESKTOP-UI-2026-10-05.md), [Outlook contacts](MICROSOFT-CONTACTS.md), [telephone presence](TEAM-PRESENCE.md) and [call history](CALL-HISTORY.md). Hardware hotplug, sleep/network recovery, high DPI/accessibility, resource budgets and signed MSIX acceptance remain release checks.

## License and releases

Fonado Windows is licensed under **AGPL-3.0-or-later**; see [LICENSE](LICENSE) and [NOTICE.md](NOTICE.md). The upstream SDK tag uses AGPLv3; each component retains its own terms. [SDK source and dependency information](SDK-SOURCES.md) records the selected inputs and Fonado build changes.

This repository distributes source code. Microsoft Store distribution additionally requires the corresponding SDK/dependency sources and build information for the shipped binaries, third-party notices, package acceptance and Store certification. Source publication itself is not Store approval. [Store build instructions](STORE-BETA.md) describe the packaging process.

Account and provisioning requests use `https://api.fonado.ai/v1/`; customer-portal links use `https://app.fonado.ai/kunden/`. SIP and media servers are supplied by validated company provisioning.

See [address-book behavior](ADDRESS-BOOK.md) for the 0.2.0 integration and [release notes](RELEASE-NOTES.md) for the historical device, startup and validation/publication records.

The Microsoft client ID and Store/package identities in the source are public application identifiers. No client secret, SIP password, bearer/refresh token, customer contact/history file, SSH key or signing key belongs in this repository.

## Fonado branding and compatibility

The brand, executable, solution, C# namespaces, assets and current documentation use **Fonado**. The canonical repository is [ivama-dev/fonado-windows](https://github.com/ivama-dev/fonado-windows), and customer-portal links use `https://app.fonado.ai/kunden/`. [Branding details](FONADO-BRANDING.md) document the smaller, left-aligned main wordmark and the notification-area artwork.

Existing Store identity, service protocol identifiers and encrypted-cache keys remain compatible with existing installations. They are isolated in `Compatibility/ExistingInstallation.cs` and the package manifest. These persisted values are compatibility identifiers, and changing them requires a separately tested migration. Published source tags remain pinned to the exact released code. The source release does not deploy the backend or change existing accounts.
