# Fonado Windows 0.1.4

The main window now opens at a compact, useful size within the current monitor's work area. Its normal size and maximized state are remembered separately from startup preferences, with DPI-aware sizing and a safe fit when the display changes. Reopening from the tray preserves a maximized window. A more compact dialpad layout keeps the call controls accessible on shorter screens.

Adds **Mit Windows starten** and **Im Hintergrund starten** under **Konto → Fenster & Infobereich**. Both preferences default to enabled. The existing minimize-to-tray preference is preserved, and explicit startup opt-outs survive restarts.

The packaged desktop app declares an enabled Windows startup task. Windows activates this default after the first application launch; the installation alone does not start the app. The unpackaged local build registers a quoted command for the current Windows user on its first launch. Windows user/policy decisions are respected, and unrelated existing startup registrations are not overwritten.

An automatic Windows startup restores the saved account without initially activating the main window. Required sign-in/company selection or an unavailable tray reveals the window. Temporary account-network failures can recover silently when the network returns. A deliberate launch always opens the main view, including when another instance is already in the tray.

The 0.1.4 source and local build are a separate update from the submitted 0.1.3 Store package. They do not change the 0.1.3 source tag or certification submission. See [background startup details](DESKTOP-BACKGROUND.md).

## Previous Fonado Windows 0.1.3

Account, authentication and provisioning requests now use `https://api.fonado.ai/v1/`. This removes the dependency on the retired service endpoint that prevented sign-in and account refresh. The API origin is declared separately from persisted installation identifiers; requests do not redirect or fall back to the retired domain.

The correction covers email-code/password sign-in, remembered-device verification and refresh, remote logout, company provisioning, team, device profiles and call history. Existing package identity, local account/device storage and service capability identifiers are preserved. SIP identity, registrar, STUN and TURN values continue to come from validated provisioning and are not rewritten by the client.

The account-flow and desktop-session regression handlers inspect actual outgoing request URIs for the exact HTTPS host and port, including the separate logout request builder. The tests use synthetic responses and do not make account or telephone calls.

## 0.1.3 validation and publication

As of **28 November 2026**, the [0.1.3 source release](https://github.com/ivama-dev/fonado-windows/releases/tag/v0.1.3) is published, and the exact Store package **0.1.3.0** is submitted to Microsoft for certification. Partner Center confirms submission complete and pre-processing in progress, with automatic publication after approval. Version 0.1.2 remains the public Store version until the update is approved and published.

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
