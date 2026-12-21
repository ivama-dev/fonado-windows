# Shared telephone presence

## Standalone phones in Team

Version 0.2.4 displays **Endgeräte** from the active company's authenticated `cloud/availability/read` response. The app searches `standalone_devices` by name and extension. Each entry shows its internal extension or **Keine DW** plus the current registration label. **Deaktiviert** takes precedence. An enabled device needs current registration data to show **Erreichbar** or **Nicht erreichbar**. If the optional `registered` flag is absent, only the explicit technical states `registered` and `unregistered` can establish either result.

The existing 15-second availability refresh updates these rows independently of colleagues' call states. An unsuccessful refresh, a false `registration_current` flag or expiry of the 20-second observation window switches the label to **Status unbekannt**. Personal device profiles exclude these shared phones. Company and account changes clear the list before accepting the next company's data.

## Team members

Windows implements the PBX-authoritative Windows presence contract dated 2026-10-08. Its four source checksums were verified before implementation. The live Web server's `call_presence.py` was inspected read-only on 2026-10-09 and confirms schema 1 and a 15-second maximum lifetime.

The authenticated client posts only `{ "tenant_id": "selected-company" }` to `/v1/cloud/team/presence`. It validates schema, company, signed-in user, unique participant IDs, peer references, direction and timestamps. It does not infer colleagues' calls from the Windows SIP engine and uploads no address book.

## Display and lifecycle

- Team and internal favorites share one in-memory snapshot and color/text presentation: Frei (green), Telefoniert (red), Klingelt / Ruft an (orange), Telefonstatus unbekannt (neutral).
- A single busy conversation shows the counterpart only when a number is disclosed. Multiple conversations show a count. Unanswered calls and suppressed numbers show no inferred counterpart.
- A visible, non-minimized main window refreshes about every three seconds with at most one presence request in flight. A separate one-second timer removes expired data even while HTTP is pending. A monotonic 15-second deadline also bounds lifetime if the local wall clock moves backwards.
- Switching focus to another application keeps the line colors and labels live in Team and Favorites. The window hides conversation details and call pull offers immediately and cancels any pending pull request. Returning to the window restores details from the latest valid observation.
- Minimizing, hiding, logout, shutdown and account/company transitions cancel pending reads and clear displayed status/peers. Late replies are rejected by the lifetime, account, company and session generation. Older `observed_at` cannot roll back an accepted snapshot or resurrect it after expiry.
- Unavailable collector, authorization failure, malformed response, timeout and network failure mean Unknown. This status describes Fonado calls only; neither SIP registration nor calls outside Fonado establish personal availability.

## Identities and contact resolution

New team favorites use `team:<tenant_id>:<user_id>`, with the active company's exact extension. Old/manual favorites correlate only when exactly one member has the same internal extension. Foreign company favorites, suffix matches and name similarity never correlate. Editing an internal favorite to a different number detaches its team identity.

In a single connected call with a disclosed number, the Team list uses `peer_user_id` when available. Without that ID, an exact, unique extension in the current team takes priority over personal aliases. The same extension rule applies to the live call in the main window, mini window and tray, including the held party during a consultation. The main window keeps the number below the name. Duplicate assignments stay numeric.

An internal call can fetch the team directory while foreground presence polling is suspended or the extension is missing. This request sends only the company ID. Answering or muting the call keeps the pending read. A changed party, hang-up or session switch invalidates it. A late reply must still pass the directory revision check. The original SIP numbers and call history are unchanged.

Other numbers use already authorized contacts and favorites. The AT dial region for presence equates national `0…`, `+43…` and `0043…` numbers. Multiple different matching contact names leave the original number visible. Microsoft disconnect or detected authorization revocation clears names immediately through its existing contact lifecycle. Windows contact capability changes discard Windows-derived contacts. Imported vCards retain their independent user authorization.

For an unresolved external peer, a focused Team or Favorites panel can ask the active company's Odoo/LDAP address book for a single contact. This requires fresh `resolve_incoming` permission. The existing `cloud/addressbook/lookup` endpoint receives only the tenant ID and normalized number. Incoming calls, history and presence share the in-memory lookup cache and rate limit. A missing or ambiguous match leaves the original number visible. Closing the panel or losing focus withdraws its outstanding requests. A late reply cannot restore an ended call or reveal details in the background.

Team favorites display the current member's inline picture when the team ID, company, account and extension still match. The image is independent of the Team search filter. Missing or invalid photos fall back to initials. No photo is written to the favorite library or synchronized with personal favorites.

Telephone presence is never written to disk. Existing favorite files and protected Outlook contact caches keep their existing storage policies; this feature does not change call-history retention.

## Compatibility and verification

`PresenceLifecycle.Tests` runs the main window presence and call pull code with simulated focus, timers and server replies. It checks Team and Favorites through focus changes, calls, expiry, minimization, tray, network loss and sign-out.

Windows uses liblinphone exclusively and requests `sip_engine: "liblinphone"` during device provisioning. The server returns that device's SDK declaration without changing the account's preferences for other devices. An incompatible returned declaration is rejected. Call routing profiles are separate from the device's SIP library.

`Presence.Tests` verifies API authentication/Content-Length, contract validation, context/session isolation, out-of-order replies, expiry while a request is pending, suppressed/ambiguous peers, foreign-company favorites and AT numbers. Existing account, history, favorite and desktop suites also pass. Native synthetic preview shows the actual colors, text, shared favorite status and expiry. Real calls 500↔505, external counterpart resolution, network loss and packaged Windows permission revocation still require coordinated acceptance; the agent placed no real calls and changed no real contact permission.

The handoff contains telephone presence only. It has neither the new macOS call-profile UI nor its routing profile contract; matching that new UI remains a separate handoff item.
