# Windows 0.2.4 lokal bauen

Mit [Build-024.ps1](Build-024.ps1) erstellst du auf Windows x64 den unsignierten Microsoft-Store-Kandidaten für Fonado **0.2.4** mit der Paketversion **0.2.4.0**. Die geprüfte Arbeitskopie enthält die neue Anzeige unter **Team → Endgeräte**. Das Projektarchiv enthält den Quellcode, die Tests und die Buildskripte. Das native SDK und die Windows-Werkzeuge werden separat benötigt.

## Voraussetzungen

- PowerShell 7.2 oder neuer für x64, Visual Studio 2026 mit WinUI-Entwicklung, Windows SDK 10.0.26100.0 einschließlich MakeAppx und .NET SDK 10.0.401 laut `global.json`.
- Die separate Fonado-Ausgabe von Linphone 5.5.39. Die beiden Archive, Prüfsummen und Bezugsquellen stehen in [SDK-SOURCES.md](SDK-SOURCES.md). Vergleiche beide SHA-256-Werte vorab mit `Get-FileHash -Algorithm SHA256`. Lass das Laufzeit-ZIP gepackt. Entpacke das Quellarchiv und ermittle den Pfad zu dessen Verzeichnis `Notices`.
- Das signierte VC-Libs-Desktop-Framework für x64 in Version 14.0.33728.0 aus dem Windows SDK. Liegt es außerhalb des Standardpfads aus `store-frameworks.json`, beim Aufruf `-VCLibsPath C:\SDK\Microsoft.VCLibs.x64.14.00.Desktop.appx` ergänzen. Für die Wiederherstellung der NuGet-Pakete benötigt der Windows-Build die zugehörigen Paketquellen oder einen lokalen Cache. Die Kontotests verwenden synthetische Antworten und eine temporäre lokale Rückleitung über 127.0.0.1.

## Ausführung

Das Projekt in einen kurzen Pfad entpacken. In PowerShell im Verzeichnis `windows` die Pfade an die tatsächlichen Speicherorte der SDK-Dateien anpassen.

```powershell
./Build-024.ps1 -NativeSdkArchivePath 'C:\SDK\Fonado-Independent-SDK-5.5.39-win64-20261112-audio-v1.zip' -NativeNoticesDirectory 'C:\SDK\Fonado-Independent-SDK-5.5.39-source\Notices'
```

Das Skript prüft die Versionsangaben und Quellen, kopiert sie in ein temporäres Verzeichnis und startet alle 14 Testsuiten im Release-Modus einschließlich der Windows-Datenschutzprüfung (DPAPI). Danach erstellt `Build-StoreBeta.ps1` das unsignierte Paket und ruft `Verify-StoreBeta.ps1` auf. Abschließend vergleicht das Skript die SHA-256-Prüfsumme der fertigen Datei mit dem Prüfbericht. Bei einem langen TEMP-Pfad legt der Build eine eindeutige temporäre Kopie neben dem Projekt an. Die Abhängigkeiten und Zwischendateien liegen außerhalb des Quellordners.

Standardausgabe ist `../Builds/windows/Store-0.2.4/`. Für einen weiteren Durchlauf einen neuen leeren Ordner mit `-OutputDirectory 'C:\Build\Fonado024-b'` angeben. Bei Erfolg liegen dort `package-check.json`, `packages/Fonado.Windows_0.2.4.0_x64.msixupload` und die zugehörige SHA-256-Datei. Der Ablauf signiert nichts und lädt nichts hoch.

## Abnahme auf Windows

1. Öffne **Team → Endgeräte**. Vergleiche bei einem eigenständigen Telefon die interne Durchwahl mit der Konfiguration und suche nach Gerätename und Durchwahl. Persönliche Geräte bleiben der jeweiligen Person zugeordnet.
2. Vergleiche die Anzeige mit der aktuellen Telefonregistrierung. Prüfe mit vorbereiteten Testdaten die Fälle **Erreichbar**, **Nicht erreichbar**, **Deaktiviert** und **Status unbekannt**. Bei unterbrochener Aktualisierung muss ein zuvor grüner Status spätestens nach Ablauf des 20-Sekunden-Zeitfensters verschwinden.
3. Wechsle zwischen zwei Testfirmen mit unterschiedlichen Revisionsständen. Die Geräteliste muss zur jeweils aktiven Firma gehören. Prüfe anschließend Anmeldung und Telefonie.

Mit einem Testkonto die manuelle Anmeldung, die einmalige Weiterleitung bei Microsoft-Pflicht, den Abbruch im Browser und in der App, die erneute Anmeldung nach Neustart sowie die Abmeldung prüfen. Ein gesperrtes Konto muss einen verständlichen Hinweis erhalten. Eine fehlende Netzwerkverbindung darf keine gespeicherte Anmeldung löschen. Direkte Vermittlung, Rückfrage, Gesprächsübernahme und Audio mit echten Geräten getrennt prüfen. Vor einer Veröffentlichung gelten die weiteren Hinweise aus [STORE-BETA.md](STORE-BETA.md).
