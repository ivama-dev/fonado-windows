# Fonado for Windows

Native Windows softphone built with C#, WinUI 3 and a **Fonado source build of liblinphone SDK 5.5.39**. The client uses liblinphone exclusively; its provisioning request declares `sip_engine: "liblinphone"`. All call controls use actual SDK callbacks.

## Download and release status

Install Fonado for Windows from the [Microsoft Store](https://apps.microsoft.com/detail/9NSPVSR5GX14). Find the mobile and desktop clients on the [Fonado apps page](https://fonado.ai/apps/).

**Fonado 0.2.1 / MSIX 0.2.1.0** adds keyboard dialing from the tray, mobile call pickup, team search for transfers and resizable lists. See the [release notes](RELEASE-NOTES.md) for details. Store distribution is subject to Microsoft certification.

## Features

- In the tray, type a name, select a specific number with ↑ or ↓ and press Enter to call. You can also click a result. Enter on a typed phone number still dials it directly.
- Team extensions, favorites, Windows and connected Outlook contacts are searched locally. Name queries of at least two characters also use the active company's enabled address book (including Odoo).

- Fonado email-code/password sign-in, optional Windows-protected remembered login and company/extension provisioning.
- Dialpad, incoming/outgoing SRTP audio, mute, hold/resume and direct/consultative transfer.
- Account/company-scoped favorites with personal groups, drag reordering and keyboard-accessible move actions; synchronized call history with All/Missed filters and shared single-call/list deletion.
- Windows contacts, read-only personal Outlook/Microsoft 365 mailbox contacts, an internal team directory and the company Odoo/LDAP address book in the sidebar directly below **Kontakte**. Existing, outgoing and missed calls can display unique directory names while retaining their original callback number and identity.
- Shared PBX telephone presence in team/internal favorites, scoped counterpart names and a 15-second Unknown fallback.
- Shared incoming-call device profiles: quick switch, dynamic Standard, create/edit/delete and per-user/company synchronization.
- Audio device selection, measured microphone levels, local hearing/speaker tests and a compact call window.
- Configurable minimize-to-tray, native status badges/quick actions, taskbar overlays, hide-on-close, network/resume registration refresh and one app instance.
- Windows sign-in startup and background startup, both enabled by default, with explicit opt-outs under **Konto → Windows-Start**. Manual launches open the main window.
- A compact main-window default that fits the current screen, remembered manual resizing/maximized state and a compact dialpad on shorter displays.

This repository contains the Windows application, tests, assets and build scripts. The Fonado backend and Apple/Android clients are separate projects. Using Fonado services requires an active Fonado account, an assigned extension and company permissions. Publishing the client does not grant access to those services.

## Remembered sign-in

For a renewable device session, select **Auf diesem PC angemeldet bleiben** before confirming the email code. Accounts that only return an access token, including managed password logins, stay signed in until the service expires that session. Closing the window or quitting the app preserves a remembered sign-in. **Abmelden** removes it.

The client saves the session in the current user's local Windows Credential Manager and keeps a random reference in `session.windows`. If Windows does not permit a new vault entry, the client can save a current-user DPAPI file. Both paths verify a new write before replacing the previous state. Passwords and provisioned SIP configuration are never included. If Windows cannot unlock the existing record after two short retries, confirm the account once in Fonado to create a fresh record. No other user's storage is searched.

Existing `session.protected` records are read until the first successful replacement. Older builds cannot erase the new file by clearing their own session. Sign-out replaces the new record with a fixed signed-out marker so an obsolete login can never become active again. Updates compare the last observed record under an exclusive file lock to prevent stale refreshes and sign-outs in another installation from overwriting a later login.

## Build

Use Windows 10 19041 or later, Visual Studio 2026 with WinUI application development, .NET SDK 10.0.401 and the Windows SDK 26100. The native SDK integration supports **x64**. ARM64 is explicitly rejected until a matching runtime is integrated.

First restore the matching native runtime and notices using [SDK-SOURCES.md](SDK-SOURCES.md). Then open `Fonado.Windows.slnx` and select x64, or run:

```powershell
./Start-Dev.ps1 -Restore -BuildOnly
./Start-Dev.ps1
```

Development binaries default to ignored `artifacts/dev`; pass `-OutputDirectory` to use a shorter absolute directory when needed for Windows path limits. Store binaries and upload packages default to ignored `artifacts/store` and support the same override. Both build scripts explicitly disable synthetic preview fixtures for the normal client.

Managed dependencies are pinned in `Fonado.Windows/packages.lock.json`. The separate native SDK archive, source inputs and SHA-256 pins are recorded in `native-sdk.json`. `Restore-NativeSdk.ps1` verifies the source-built runtime, resources and notices in an ignored `.sdk` cache. It does not fall back to the earlier vendor archive. See [SDK-SOURCES.md](SDK-SOURCES.md) for source/build delivery and restore arguments. SDK binaries are not committed. Choose **Fonado beenden** before rebuilding; closing the main window keeps the app in the notification area.

For a synthetic UI preview, build Debug with `-p:FonadoDesignPreview=true`. The preview is visibly labeled, uses isolated test storage and creates no real account, SIP registration or call. Release builds cannot enable it.

For an interactive persistence test, place an empty `qa/session-restart-preview` file next to the Debug preview executable under its `qa` folder. Launch the preview twice under the same Windows account. The first run verifies storage of a synthetic device grant, the second checks restoration and signs the test account out. Remove the flag after the test.

## Tests

```powershell
./Test.ps1
./Verify-Source.ps1
```

The tests use synthetic identities, responses and audio. Desktop/Microsoft contact storage checks need a normal Windows user context for DPAPI; `./Test.ps1 -SkipDpapi` explicitly skips those checks in a restricted command sandbox. [Native SDK diagnostics](diagnostics/LinphoneProbe/README.md) additionally cover local SRTP call/transfer scenarios.

See [background mode and shell status](DESKTOP-BACKGROUND.md), [favorite groups and local storage](FAVORITE-GROUPS.md), [device profiles](DEVICE-PROFILES.md), [audio](AUDIO-INTEGRATION.md), [desktop behavior](DESKTOP-UI-2026-10-05.md), [Outlook contacts](MICROSOFT-CONTACTS.md), [telephone presence](TEAM-PRESENCE.md) and [call history](CALL-HISTORY.md). Hardware hotplug, sleep/network recovery, high DPI/accessibility, resource budgets and signed MSIX acceptance remain release checks.

## License and releases

Fonado Windows is licensed under **AGPL-3.0-or-later**; see [LICENSE](LICENSE) and [NOTICE.md](NOTICE.md). The upstream SDK tag uses AGPLv3; each component retains its own terms. [SDK source and dependency information](SDK-SOURCES.md) records the selected inputs and Fonado build changes.

This repository distributes source code. Microsoft Store distribution additionally requires the corresponding SDK/dependency sources and build information for the shipped binaries, third-party notices, package acceptance and Store certification. Source publication itself is not Store approval. [Store build instructions](STORE-BETA.md) describe the packaging process.

Account and provisioning requests use `https://api.fonado.ai/v1/`; customer-portal links use `https://app.fonado.ai/kunden/`. SIP and media servers are supplied by validated company provisioning.

See [address-book behavior](ADDRESS-BOOK.md) for the 0.2.0 integration and [release notes](RELEASE-NOTES.md) for the historical device, startup and validation/publication records.

The Microsoft client ID and Store/package identities in the source are public application identifiers. No client secret, SIP password, bearer/refresh token, customer contact/history file, SSH key or signing key belongs in this repository.

## Fonado branding and compatibility

The brand, executable, solution, C# namespaces, assets and current documentation use **Fonado**. The canonical repository is [ivama-dev/fonado-windows](https://github.com/ivama-dev/fonado-windows), and customer-portal links use `https://app.fonado.ai/kunden/`. [Branding details](FONADO-BRANDING.md) document the smaller, left-aligned main wordmark and the notification-area artwork.

Existing Store identity, service protocol identifiers and encrypted-cache keys remain compatible with existing installations. They are isolated in `Compatibility/ExistingInstallation.cs` and the package manifest. These persisted values are compatibility identifiers, and changing them requires a separately tested migration. Published source tags remain pinned to the exact released code. The source release does not deploy the backend or change existing accounts.
