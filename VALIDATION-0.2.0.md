# Windows 0.2.0 validation — 10 December 2026

Base: origin/main 8e656fbec273b69912e1cc8f8bf2a30c9e0e7b51.
Branch: feature/windows-0.2.0-odoo-20261210.
The earlier working tree and index were copied separately without modifying that checkout.

Behavior references:
- iOS release/ios-0.2.0-6-odoo-recents at 06d4d47fdd7233bd366426b9b6e665383beb7fd3.
- Android release/android-0.2.0-3-odoo-recents at e5cf490e980fb98ed2b8a7bccdbbf872ed575c9b.

Verified before packaging:
- Verify-Source.ps1: PASS.
- Test.ps1 and final Test.ps1 -NoRestore: all eleven suites PASS, including normal Windows-user DPAPI checks.
- Start-Dev.ps1 -Restore -BuildOnly: PASS after replacing an unsupported Symbol enum value with a native FontIcon glyph.
- Published App.xaml, BrandResources.xaml, fonts and existing icon assets are unchanged.
- Linphone 5.5.39 source-built x64 cache: all 49 runtime/resource files and 2,426 notices verified.
- Native Windows app restored its existing test session and registered successfully.
- Existing incoming, missed and outgoing history rows displayed names alongside unchanged original numbers.
- An existing call's details showed the same name, original number, timestamp and duration.
- The address-book search returned results for the test company; photo, name/company, address, email, phone and Odoo action were visible.
- An outgoing test to an authorized test extension reached the SIP ringing state and was ended without an answered conversation.
- Existing team view loaded members and live telephone status.

Open physical/device acceptance:
- A callback from a real history row: the test extension was not present in the server-synchronized list after the test; collector status was pending. No unrelated contact was called.
- Switching between two real companies: the logged-in account exposed only one company.
- A real incoming Odoo-identified call and two-way audio on this exact build. The second device was unattended.
- Fresh signed-MSIX installation/upgrade, WACK and actual high-DPI/device/network-recovery acceptance.
- Outlook and Windows-contact behavior is covered by automated checks; no new personal mailbox connection or OS contact permission was requested.

The final implementation commit is created before the Store build so package metadata identifies that commit.
Store archive validation and final hashes are recorded outside the repository next to the generated package.
This is package preparation only; no Store submission, certification result or public 0.2.0 release is claimed.