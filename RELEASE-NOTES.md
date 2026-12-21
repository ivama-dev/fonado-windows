# Fonado Windows 0.2.5

21 December 2026 · Windows x64 · MSIX **0.2.5.0**

- Incoming calls appear silently when the Windows Teams desktop app has an active microphone session. The compact call window allows answering and declining without an automatic focus switch. The next incoming call checks the Teams session again.
- This build bundles Microsoft.NETCore.App 10.0.16 for Windows x64. The runtime notices and package checks match that version.
- Team favorites show the same profile pictures as the Team list, with initials when a picture is unavailable.
- In the focused Team and Favorites views, a single connected call can now show a matching company contact for a disclosed external number when address-book lookup is enabled.
- Team and Favorites keep their line indicators live when you work in another app and leave the main window visible. Caller details and call pull controls stay hidden until you return to Fonado. Minimizing or hiding the window suspends updates. Expired observations clear the displayed line color.
- Internal calls show the current team's name for an unambiguous extension, including calls answered before the directory has loaded. The original and consultation calls keep separate names. Anonymous calls stay anonymous.

The package keeps the previous identity, publisher, permissions and native SDK. See the [local Windows build](BUILD-0.2.5.md).

The [source and unit checks](https://github.com/ivama-dev/fonado-windows/actions/runs/50830607926) passed on [`d9ca4cb`](https://github.com/ivama-dev/fonado-windows/tree/d9ca4cb937a219685cefee6ff3cbdd9cf9844f16). The local Windows build completed all 15 test suites, including DPAPI, and verified the x64 package. Local SIP calls exercised silent and audible alerts with a simulated Teams detection result. These checks do not cover a live Teams call with a physical headset or installation of the Store-signed package.

We submitted the package to the [Microsoft Store](https://apps.microsoft.com/detail/9NSPVSR5GX14) on 21 December 2026 for automatic publication after certification.

SHA-256 of `Fonado.Windows_0.2.5.0_x64.msixupload`

`3E55D6A316FA84BB05F8A0F624A869C3CAB2E0F479FF1BBA6E4B34AB6CC78D54`

## Previous Fonado Windows 0.2.4

16 December 2026 · Application version **0.2.4** · MSIX **0.2.4.0** · Windows x64. The existing Store identity, publisher, permissions and native SDK remain unchanged.

- **Team → Endgeräte** shows the name, internal extension and registration status of each standalone phone. A text label accompanies the status color. Search by name or extension.
- A failed refresh or expired registration report shows **Status unbekannt**. Disabled phones retain the **Deaktiviert** label. Personal devices stay with their account and call profiles.
- Availability updates apply to the active account and company. Switching companies accepts the new company's own profile revision.

The [source and unit checks](https://github.com/ivama-dev/fonado-windows/actions/runs/49835465237) and [Windows build](https://github.com/ivama-dev/fonado-windows/actions/runs/49835465590) passed on [`827bd5e`](https://github.com/ivama-dev/fonado-windows/commit/827bd5e7a0f1e7c9b479c91a2337d24c500fe010), the commit tagged [`v0.2.4`](https://github.com/ivama-dev/fonado-windows/releases/tag/v0.2.4). The build completed all 14 test suites, including DPAPI, and verified the x64 package. The [previous build instructions](https://github.com/ivama-dev/fonado-windows/blob/v0.2.4/BUILD-0.2.4.md) cover that release.

We submitted the package to the [Microsoft Store](https://apps.microsoft.com/detail/9NSPVSR5GX14) on 16 December 2026 for automatic publication after certification. The build checks do not cover installation or live device testing.

SHA-256 of `Fonado.Windows_0.2.4.0_x64.msixupload`

`8E557AAE6E2C0F2C8ABEB9A2036682BCCB0E71732649D9A57EF0C6D80650045C`

## Previous Fonado Windows 0.2.2

15 December 2026 · Application version **0.2.2** · MSIX **0.2.2.0** · Windows x64. Package identity, publisher, the independent Linphone build and Outlook permissions remain unchanged.

- Use the same Fonado account on Windows and iPhone to sync personal favorites, groups and their order. Windows imports existing favorites once per company and keeps the original files. The Favorites page shows whether an update is pending. Changes saved offline sync when the connection returns.
- Windows checks the current company's team directory before dialing a saved internal extension. Odoo favorites use the same identifiers as on iOS.

- Fonado initiates the SIP/TLS connection and receives incoming calls on the registered connection. This removes a redundant listening port that could trigger a Windows Firewall prompt after package updates. The app leaves firewall rules, media negotiation and the Microsoft sign-in callback unchanged.

- **Mit Microsoft anmelden** opens the default browser for a linked work account. The application exchanges a single-use code using a proof key. Only the Fonado session is retained when the user chooses to remember this PC.
- An explicit email attempt receiving HTTP 403 with `entra_required` switches to Microsoft once. Cancellation, missing links and a denied second attempt return control to the user. Background refresh never starts an interactive login.
- An explicit suspension response explains the restriction. Account-level revocation ends the affected session. A company-specific denial leaves the other memberships signed in. Network failures preserve device credentials and the saved request ID for rotation recovery.
- Includes the existing local transfer search, selected extension and presence updates, direct and consultation transfer checks, and mobile call pickup changes.

All 14 Windows test suites passed, including the shared iOS merge cases, simulated Microsoft sign-in, a loopback browser callback and DPAPI storage tests. The desktop app displayed the confirmed account favorites. The x64 Store package passed local verification. Packaged launch, live call transfer, mobile call pickup and production Microsoft sign-in still require device testing.

## Previous Fonado Windows 0.2.1

The tray search shows separate destinations for extensions, mobile and work numbers. Type a name, use the arrow keys to select a result and press Enter to call. A click also dials the displayed number. Direct dial strings are handled locally.

The active company's address book, including Odoo when configured, contributes results alongside team members, favorites, Windows and connected Outlook contacts. Dismissing the tray clears results. Superseded responses cannot change the call target.

- Pick up an eligible mobile call on Windows and use the Windows headset.
- Find team members by name or extension when transferring a call.
- Lists expand with the window. Compact navigation leaves more room for names at high zoom.
- The account page shows the current version and links to changes. Remembered sign-in and sign-out handling have been improved.

## Previous Fonado Windows 0.2.0

Adds the centrally configured company address book in the sidebar directly below **Kontakte**, using the existing Fonado account, active company and `/v1/cloud/addressbook/status`, `/search` and `/lookup` API. Contact cards support available names, company, photo, phone numbers, email and address, with direct call, favorites and the backend-provided **In Odoo öffnen** link.

Team members' photos appear when available. The **Kontakte** page keeps Windows and Outlook sources and removes the vCard import controls. The main view scales from **75% to 150% in 5-point steps** and remembers the chosen size. A Windows menu chevron beside the active call profile opens the profile chooser.

Call-history name enrichment applies to existing incoming, outgoing and missed calls as well as call details. It preserves any existing resolved name, the original phone number, entry identity and callback target. Names from the company directory remain scoped in memory rather than being added to persisted history. Missing or ambiguous matches leave the number visible. Ringing-call lookup is optional under the company's `resolve_incoming` flag and does not delay ringing. Existing local, Outlook, favorite and team names retain priority.

Lookup work is bounded and coalesced, with request spacing, timeout and rate-limit handling. Account/company/session changes clear directory state and reject late results. The matching iOS and Android 0.2.0 branches are behavior references; their visual layout is not copied into the Windows client. See [ADDRESS-BOOK.md](ADDRESS-BOOK.md).

The application version is **0.2.0** and the MSIX identity version is **0.2.0.0**. The registered Store name **Fonoo.fonoo**, publisher **CN=650F94F0-5748-40C0-A4DB-FE00BDA46215**, application ID **App**, Microsoft public application configuration and pinned x64 Linphone SDK **5.5.39** remain unchanged.

Validation and device acceptance for this candidate must be recorded with the actual final commit and package hashes. Historical 0.1.x test, WACK and certification results below do not establish acceptance of 0.2.0. Building an upload package does not upload it or submit certification.

## Previous Fonado Windows 0.1.5

Windows setup now supplies bounded operating-system, computer-name and application-version information to the account service. Device information and last server-confirmed activity are shown in the personal call-profile editor when available; older device records clearly show missing information. Archived devices remain visible and cannot be selected for ringing.

Setup distinguishes the device limit from an expired device sign-in. A full device list keeps the account signed in and directs the user to device management. A device explicitly retired by the service requires a fresh sign-in; silent token refresh cannot bypass that requirement. Older servers' generic setup errors no longer suggest requesting an unrelated email code.

The associated service supports per-company device retirement after 30 days, with registration/call/activity safeguards and retained archive records. This is managed in the customer portal. The Windows update adds the compatible metadata and error handling; it does not choose or enable a company's policy.

The unpackaged Windows candidate was accepted on 29 November 2026: automatic company/extension setup and SIP registration succeeded, then a regular quit/relaunch restored the connection without manual setup. Device metadata was visible in the customer portal. No new physical audio/call acceptance is claimed for this update. All eight local source/unit suites passed, with the two Windows-user DPAPI checks explicitly skipped in the isolated local environment. Package validation, CI and Microsoft certification results are recorded separately for the final release artifact.

Native SDK binaries, framework dependencies, package identity and existing account/device storage remain unchanged. Startup preferences and remembered window size from 0.1.4 are retained.

## 0.1.5 validation and publication

As of **29 November 2026**, the [0.1.5 source release](https://github.com/ivama-dev/fonado-windows/releases/tag/v0.1.5) is published and **0.1.5.0 has been submitted to Microsoft Store as Submission 4**. Partner Center confirms submission complete, pre-processing in progress and automatic publication after approval. **0.1.4 is currently the public Store version** while this update is reviewed.

All eight suites passed on [GitHub's Windows runner for the exact final commit](https://github.com/ivama-dev/fonado-windows/actions/runs/46254867322), including normal Windows-user DPAPI checks. Release/x64 packaging and independent archive review passed. The exact upload SHA-256 is `F4AB6926C244D88E6CF8873885CA50A649378BBC0C79522CA53EF23617F4E2B8`; the MSIX embedded in that upload has SHA-256 `7B7BD3993D69EBD8DD57EB8A466B0DC84D0E92658D415A288826DDC95BCCA18A`. All 49 native runtime/resource files, 2,426 notices, framework references, capabilities and the startup declaration are unchanged from 0.1.4. A fresh local WACK, signed-package installation or physical two-way call result is not claimed for 0.1.5.

The immutable application source tag `v0.1.5` pins commit `8eb0ba6773dac39281ee59053892a20b0bf726f8`, which is also recorded in the packaged assembly's informational version. Later publication-status documentation does not alter that tag or package. Microsoft certification is pending.

## Previous Fonado Windows 0.1.4

The main window now opens at a compact, useful size within the current monitor's work area. Its normal size and maximized state are remembered separately from startup preferences, with DPI-aware sizing and a safe fit when the display changes. Reopening from the tray preserves a maximized window. A more compact dialpad layout keeps the call controls accessible on shorter screens.

Adds **Mit Windows starten** and **Im Hintergrund starten** under **Konto → Fenster & Infobereich**. Both preferences default to enabled. The existing minimize-to-tray preference is preserved, and explicit startup opt-outs survive restarts.

The packaged desktop app declares an enabled Windows startup task. Windows activates this default after the first application launch; the installation alone does not start the app. The unpackaged local build registers a quoted command for the current Windows user on its first launch. Windows user/policy decisions are respected, and unrelated existing startup registrations are not overwritten.

An automatic Windows startup restores the saved account without initially activating the main window. Required sign-in/company selection or an unavailable tray reveals the window. Temporary account-network failures can recover silently when the network returns. A deliberate launch always opens the main view, including when another instance is already in the tray.

See [background startup details](DESKTOP-BACKGROUND.md).

## 0.1.4 validation and publication

The exact Store package **0.1.4.0** was submitted on **28 November 2026** as Submission 3. Partner Center confirmed it live on **29 November 2026**. It remains the public Store version while 0.1.5 is reviewed.

The submitted package is built from commit `56d11ab352b2ad03c9d59fe7ac76bb132bce86ac`, pinned by tag `v0.1.4`. Independent archive review verified the generated enabled startup task, assembly version and source commit, all 49 pinned runtime/resource files, 2,426 notice files and unchanged framework dependencies. The exact upload SHA-256 is `0F46C8E4DADE13B46FD31F45D2503FD7E7C77CCA816694613AF50A28B69C6A74`; its MSIX payload SHA-256 is `262E1800D77A1EA74B5D7A2F431BA54C46CA3316B354705D531706818BF3BF36`.

All eight source/unit suites passed on [GitHub's Windows runner for the final commit](https://github.com/ivama-dev/fonado-windows/actions/runs/46164480573), including normal Windows-user DPAPI checks. The geometry/desktop-data regression checks also passed. Final manual window-size/relaunch acceptance and a fresh local WACK run for 0.1.4 were not executed. The earlier 0.1.3 WACK result remains evidence for that earlier package only; it is not a 0.1.4 test result. Microsoft certification has completed for 0.1.4. Later documentation updates do not change the submitted package or its source tag.

## Previous Fonado Windows 0.1.3

Account, authentication and provisioning requests now use `https://api.fonado.ai/v1/`. This removes the dependency on the retired service endpoint that prevented sign-in and account refresh. The API origin is declared separately from persisted installation identifiers; requests do not redirect or fall back to the retired domain.

The correction covers email-code/password sign-in, remembered-device verification and refresh, remote logout, company provisioning, team, device profiles and call history. Existing package identity, local account/device storage and service capability identifiers are preserved. SIP identity, registrar, STUN and TURN values continue to come from validated provisioning and are not rewritten by the client.

The account-flow and desktop-session regression handlers inspect actual outgoing request URIs for the exact HTTPS host and port, including the separate logout request builder. The tests use synthetic responses and do not make account or telephone calls.

## 0.1.3 validation and publication

As of **28 November 2026**, the [0.1.3 source release](https://github.com/ivama-dev/fonado-windows/releases/tag/v0.1.3) is published, and **0.1.3.0 is the live Microsoft Store version** from Submission 2. The subsequent 0.1.4 update is now in certification as described above. The following validation results apply specifically to the 0.1.3 package.

- All eight source/unit suites passed on [GitHub's Windows runner](https://github.com/ivama-dev/fonado-windows/actions/runs/46151401417), including the normal Windows-user DPAPI checks.
- The new API's TLS certificate, hostname and read-only health/protected routes were checked independently.
- The complete Windows App Certification Kit Centennial run on the exact Store MSIX payload returned **PASS**: all **13 required checks passed**, without required failures or warnings. Ten optional checks passed; optional blocked-executable analysis reports static API/string references. Independent review found no named blocked programs or shell scripts bundled.
- Package validation verified the unchanged pinned SDK/runtime resources and third-party notices. These results do not claim a new signed installation or physical audio/call test for 0.1.3. Earlier 0.1.2 acceptance remains historical evidence; Microsoft certification is separate.

The application source remains pinned to commit `d93d4c021db76c80d606598c8a1afb35d74d5273` by tag `v0.1.3`. Later documentation updates do not change the submitted package or its source tag.

## Previous 0.1.2 source-build changes

This revision retains the Fonado branding, artwork without the AI suffix and Manrope font with its OFL license. Project names, executable, C# namespaces, UI text and documentation use Fonado.

The main wordmark is smaller and left-aligned at the bottom of navigation. The tray and quick-access views use the revised artwork and restrained logo sizing. The notification-area identity is stable for each executable/package.

Customer-portal links now open `https://app.fonado.ai/kunden/`. Existing package identity, account data, service capabilities and encrypted contact caches remain compatible with earlier installations. Microsoft dependency license/notice texts are included with hashes and source references.

Availability now loads for accounts without previously saved availability settings. Windows accepts the server's explicit initial revision 0, while still rejecting missing/negative revisions and mismatched company/user identities. This fixes the repeated “Die Verfügbarkeit konnte nicht sicher geladen werden” error for that initial state.

## Scope and validation

The native SDK is now a Fonado source build based on **Linphone SDK 5.5.39**, with a matching generated C# wrapper, MbedTLS 3.6.7 and RNNoise v0.2. It retains the required Windows audio/SRTP/Opus features and excludes unused video and Xerces-dependent native services. Source archives, build instructions/adapters and original component notices accompany the SDK delivery; see [SDK-SOURCES.md](SDK-SOURCES.md).

The independent native SDK and matching managed wrapper compile successfully. Component checks cover MbedTLS configuration, RNNoise processing and SRTP packet protection/rejection. All 24 native DLLs load and all 2,936 wrapper imports resolve in the standalone preflight. The matching release evidence records application packaging, installed runtime, audio/call acceptance and WACK results with their actual hashes and limitations.

The earlier vendor-based 0.1.2 candidate passed signed upgrade, two-way calls, mute, hold/resume and incoming background-call checks. Its WACK run completed with warnings. Those historical results and the separate 0.1.0 WACK PASS do not establish acceptance of the new source-built binaries. Microsoft Store certification is separate from local validation.
