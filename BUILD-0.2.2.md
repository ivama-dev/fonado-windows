# Windows 0.2.2 lokal bauen

Die Arbeitskopie enthält die Windows-Quellen mit der Anwendungsversion 0.2.2 und der Paketversion 0.2.2.0. Für die Verpackung ist ein x64-Windows-Rechner erforderlich. Auf dem Mac entstanden nur die automatisierten Prüfungen und ein Referenzbuild für Teile der Benutzeroberfläche.

## Voraussetzungen

- PowerShell 7.2 oder neuer für x64, Visual Studio 2026 mit WinUI-Entwicklung, Windows SDK 10.0.26100.0 einschließlich MakeAppx und .NET SDK 10.0.401 laut `global.json`.
- Die separate Fonado-Ausgabe von Linphone 5.5.39. Die beiden benötigten Archive, Prüfsummen und Bezugsquellen stehen in [SDK-SOURCES.md](SDK-SOURCES.md). Das Laufzeit-ZIP bleibt gepackt. Das Quellarchiv muss entpackt vorliegen, damit der Pfad auf sein Verzeichnis `Notices` zeigt.
- Das signierte VC-Libs-Desktop-Framework für x64 in Version 14.0.33728.0 aus dem Windows SDK. Liegt es außerhalb des Standardpfads aus `store-frameworks.json`, beim Aufruf `-VCLibsPath C:\SDK\Microsoft.VCLibs.x64.14.00.Desktop.appx` ergänzen. Für die Wiederherstellung der NuGet-Pakete benötigt der Windows-Build die zugehörigen Paketquellen oder einen lokalen Cache. Die Kontotests verwenden synthetische Antworten und eine temporäre lokale Rückleitung über 127.0.0.1.

## Ausführung

Das Projekt in einen kurzen Pfad entpacken. In PowerShell im Verzeichnis `windows` die Pfade an die tatsächlichen Speicherorte der SDK-Dateien anpassen.

```powershell
./Build-022.ps1 -NativeSdkArchivePath 'C:\SDK\Fonado-Independent-SDK-5.5.39-win64-20261112-audio-v1.zip' -NativeNoticesDirectory 'C:\SDK\Fonado-Independent-SDK-5.5.39-source\Notices'
```

Der Ablauf prüft die Versionsangaben und Quellen und startet alle 14 Testsuiten inklusive Favoritenabgleich, Gesprächsübernahme und Vermittlung. Die Windows-Prüfungen verwenden DPAPI, auch für eine simulierte Microsoft-Anmeldung. Bei einem zu langen TEMP-Pfad legt der Build eine eindeutige temporäre Kopie neben dem Ordner `windows` an. Danach erstellt `Build-StoreBeta.ps1` das unsignierte Paket und ruft `Verify-StoreBeta.ps1` auf. Die Abhängigkeiten und Zwischendateien liegen außerhalb des Quellordners.

Standardausgabe ist `../Builds/windows/Store-0.2.2/`. Für einen weiteren Durchlauf einen neuen leeren Ordner mit `-OutputDirectory 'C:\Build\Fonado022-b'` angeben. Bei Erfolg liegen dort `package-check.json`, `packages/Fonado.Windows_0.2.2.0_x64.msixupload` und die zugehörige SHA-256-Datei. Der Ablauf signiert nichts und lädt nichts hoch.

## Abnahme auf Windows

Mit einem Testkonto die manuelle Anmeldung, die einmalige Weiterleitung bei Microsoft-Pflicht, den Abbruch im Browser und in der App, die erneute Anmeldung nach Neustart sowie die Abmeldung prüfen. Ein gesperrtes Konto muss einen verständlichen Hinweis erhalten. Eine fehlende Netzwerkverbindung darf keine gespeicherte Anmeldung löschen. Direkte Vermittlung, Rückfrage, Gesprächsübernahme und Audio mit echten Geräten getrennt prüfen. Vor einer Veröffentlichung gelten die weiteren Hinweise aus [STORE-BETA.md](STORE-BETA.md).
