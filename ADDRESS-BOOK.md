# Company address books

**Adressbuch** is a native sidebar destination directly below **Kontakte** for the active company. The active company's Fonado service selects its configured Odoo directory or LDAP fallback. Configuration, credentials and synchronization remain on the server. Windows uses the existing Fonado account token and session renewal through `AccountClient`; it never asks for an Odoo API key or connects directly to an Odoo instance.

## API and availability

All paths are relative to `https://api.fonado.ai/v1/`. Requests use the existing Bearer authentication; POST bodies are JSON.

| Request | Purpose |
| --- | --- |
| `GET cloud/me` | Company memberships and optional `addressbook` availability hints. |
| `POST cloud/addressbook/status` with `tenant_id` | Confirm `enabled`, `configured` and `resolve_incoming` for this company. |
| `POST cloud/addressbook/search` with `tenant_id`, `query` | Contacts and an explicit `truncated` flag. |
| `POST cloud/addressbook/lookup` with `tenant_id`, `number` | One contact or an expected `contact: null`. |

`enabled` controls navigation. An enabled but unconfigured directory shows a short administrator-setup hint and disables search. Membership hints never authorize a search by themselves. Status is checked when the company loads, when the directory opens, on window activation and every 30 seconds while its scope exists. Confirmed permission has a 45-second lease. Unconfirmed or expired permission prevents search, contact actions and incoming-number lookup; a failed refresh clears results.

Search trims input, accepts 2–128 Unicode scalar values and rejects C0 controls or malformed UTF-16. A 350 ms debounce cancels superseded requests. The common response limit is 100 contacts, accommodating Odoo's smaller 50-contact limit. A truncated result asks the user to refine the query. Status and search requests have an eight-second timeout.

## Context and contact actions

`AddressBookDirectorySession` binds state to account, company, session generation and a local scope epoch. Search version, permission version, cancellation and response `tenant_id` must still match before results are accepted. Company changes, sign-out and disabled access clear the current view and cancel its work. A late response cannot restore an earlier company's contacts. Search results, photos and resolved caller names are held in memory rather than added to a persistent directory cache.

Contact cards use first/last name when available, otherwise the provided display name with a repeated company prefix removed. Company, position and address are separate optional fields. `phone`/`telephoneNumber` display as **Festnetz**; `mobile`/`mobilePhone` display as **Handy**. Calls and favorites use the existing Fonado handlers. Directory rows participate in the handler's current-source check, and saved favorites retain the existing account/company scope.

Photos accept at most 16,000 Base64 characters and 12,000 decoded bytes. A JPEG header gate verifies the 128 × 128 frame before the native JPEG decoder inspects it. Native dimensions are checked again before asynchronous `SetSourceAsync`. Four concurrent image slots bound rendering work. Each completion rechecks context; absent or invalid photos leave `PersonPicture` initials visible. No external image URL is loaded.

Email is shown in Fonado green (`#556D0D` in light mode, `#96B914` in dark mode). The validated `mailto:` contains exactly one escaped recipient and no generated headers; for example, `anita+buero@example.invalid` becomes `mailto:anita%2Bbuero@example.invalid`. Windows opens the default mail application. Fonado does not send the message.

Website actions accept only absolute HTTP(S) URLs with a valid host and no embedded credentials. The backend-provided Odoo contact path is used unchanged; `/odoo/contacts/...` is labeled **In Odoo öffnen**, while other valid URLs use **Website öffnen**.

## Incoming calls and layout

Existing favorite, Windows/vCard, Outlook and team names retain priority. Only an unresolved incoming peer with fresh `resolve_incoming` permission starts the optional lookup (two-second transport timeout, up to five seconds including priority queue wait). Ringing and the initial number display do not wait. A result must still match session, company, scope, call ID and peer; call changes, timeout or revoked permission discard it. No match or an ambiguous result leaves the previous display intact. An accepted name refreshes the main call display, compact call window and shell presentation.

Cards form a vertically scrolling one-to-three-column grid, collapsing to one column in a narrow window. Names, addresses, email and phone numbers wrap; phone actions have accessible labels. Colors follow light, dark and high-contrast resources. Visual acceptance must include 150% Windows scaling, a narrow window and dark mode, checking that phone, email and link actions remain reachable.

## Verification

Run `./Start-Dev.ps1 -Restore -BuildOnly`, `./Test.ps1` and `./Verify-Source.ps1`. Development binaries default to ignored `artifacts/dev`; `-OutputDirectory` can select a shorter absolute output path. `./Build-StoreBeta.ps1 -Restore` creates the x64 upload candidate under ignored `artifacts/store` (or its explicit `-OutputDirectory`).

The synthetic checks cover the API and safe URI contract (`AccountFlow.Tests`), permission/debounce/context races (`AddressBookSession.Tests`), delayed caller-name gates (`Presence.Tests`) and JPEG bounds/truncation (`AddressBookImage.Tests`). The image fixtures are generated geometric avatars, not customer photos. Normal Windows-user DPAPI checks remain part of the full test command; `-SkipDpapi` explicitly omits those checks in restricted environments.

An explicitly built **Debug** copy with `FonadoDesignPreview=true` also accepts these launch switches:

| Switch | Synthetic view |
| --- | --- |
| `--preview-addressbook-ui` | Light-mode cards with valid, missing and invalid photos, long text and both phone labels. |
| `--preview-addressbook-dark` | The same directory in dark mode. |
| `--preview-addressbook-disabled` | Disabled company; the navigation entry is absent. |
| `--preview-addressbook-unconfigured` | Enabled but incomplete company; setup hint with search disabled. |
| `--preview-addressbook-incoming` | Numeric incoming-call display followed by the synthetic name Anita Muster after a 1.2-second lookup. |

For launchers that cannot pass arguments, place a single scenario name in `qa/addressbook-scenario.txt` beside the preview executable: `light`, `dark`, `disabled`, `unconfigured` or `incoming`. A recognized command-line preview switch takes priority over this file. Names are case-sensitive; surrounding whitespace is trimmed, and unknown or more-than-64-character input is ignored. This fixture-file option is also confined to explicitly enabled Debug previews.

The preview uses a fake address-book adapter and isolated synthetic identities, with no Fonado account restore or SIP registration. It is absent from ordinary and Release builds. `Start-Dev.ps1` explicitly builds the normal client, so enabling this preview requires a separate Debug build with the preview property. Clicking a preview email or website action still invokes the corresponding Windows handler; it does not send an email. Company-switch and delayed-response races are exercised by the automated suites.

When its output directory is writable, the preview records DPI/layout measurements and the synthetic caller-display transition under `qa/addressbook-preview-<scenario>.jsonl` beside its executable. `rasterizationScale` records the actual XAML scale; a narrower logical window alone is not a 150% Windows-scaling check. This logging is confined to the synthetic preview.

Record live acceptance separately: enabled, disabled and incomplete companies; a company change during search; valid/missing/invalid photos; both phone labels; a single-recipient mail draft without sending; the direct Odoo link; and delayed lookup during an incoming call. Automated and synthetic results alone do not establish live-service or physical-call acceptance.

## Windows appearance

The address-book addition preserves the published 0.1.5 typography, theme resources, existing icons, header, navigation behavior and existing page layouts. Only the native Adressbuch sidebar item directly below Kontakte and its own panel are added. It has a visible local search box; it does not depend on a global header search or content-zoom changes.

## Call-history names in 0.2.0

History enrichment resolves existing incoming, outgoing and missed calls through the same active-company lookup endpoint. It keeps existing resolved names, entry IDs, original phone numbers and callback targets. Directory display names are held only in the current account/company/session scope and cleared on sign-out or company changes. Duplicate numbers share bounded lookup work; missing and ambiguous results retain the number. International +43, 0043, national formatting and optional (0) trunk notation are handled without changing the saved call number. Existing local, Outlook, favorite and team names retain priority. Directory lookups are spaced and rate-limited; they do not block list rendering or ringing.

Behavior references: [iOS 0.2.0](https://github.com/ivama-dev/fonado-ios/tree/release/ios-0.2.0-6-odoo-recents) and [Android 0.2.0](https://github.com/ivama-dev/fonado-android/tree/release/android-0.2.0-3-odoo-recents). The shared resolver's synthetic checks are in `tests/AddressBookNames.Tests`; device acceptance remains separate.
