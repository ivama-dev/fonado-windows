using System.Text.Json;
using Fonado.Windows.Desktop;

internal static class StartupTests
{
    public static void Run(Action<bool, string> check)
    {
        var folder = Path.Combine(Path.GetTempPath(), "fonado-startup-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            var path = Path.Combine(folder, "desktop-settings.json");
            var store = new DesktopSettingsStore(folder);
            var defaults = store.Load();
            check(defaults.StartWithWindows && defaults.StartMinimized, "New installations must enable Windows and background startup by default");
            check(defaults.MinimizeToTray && !defaults.StartupInitialized, "New startup defaults must keep tray mode and require one initialization");

            store.Save(defaults with { StartWithWindows = false, StartMinimized = false, MinimizeToTray = false, StartupInitialized = true });
            var optedOut = new DesktopSettingsStore(folder).Load();
            check(!optedOut.StartWithWindows && !optedOut.StartMinimized && !optedOut.MinimizeToTray && optedOut.StartupInitialized,
                "Explicit startup opt-outs or initialization state lost after restart");

            const string legacy = "{\"Version\":1,\"MinimizeToTray\":false}";
            File.WriteAllText(path, legacy);
            var legacyStore = new DesktopSettingsStore(folder);
            var migrated = legacyStore.Load();
            check(!migrated.MinimizeToTray && migrated.StartWithWindows && migrated.StartMinimized && !migrated.StartupInitialized,
                "Version-1 settings must preserve the existing tray choice and supply startup defaults");
            check(File.ReadAllText(path) == legacy, "Reading legacy settings must not rewrite the user's file");
            legacyStore.Save(migrated with { StartupInitialized = true });
            var savedMigration = new DesktopSettingsStore(folder).Load();
            check(!savedMigration.MinimizeToTray && savedMigration.StartWithWindows && savedMigration.StartMinimized && savedMigration.StartupInitialized,
                "Migrated startup settings did not survive persistence");

            foreach (var damaged in new[] { "{", "null", "{\"Version\":2,\"StartWithWindows\":false}",
                "{\"Version\":1,\"StartMinimized\":\"yes\"}", new string(' ', 4097) })
            {
                // Reuse an already writable instance to catch stale write permission
                // after a failed reload, rather than only exercising a fresh store.
                File.WriteAllText(path, "{\"Version\":1}");
                var damagedStore = new DesktopSettingsStore(folder);
                _ = damagedStore.Load();
                File.WriteAllText(path, damaged);
                var rejected = false;
                try { _ = damagedStore.Load(); }
                catch (Exception ex) when (ex is JsonException or InvalidDataException) { rejected = true; }
                check(rejected, "Malformed or unknown-version startup settings accepted");
                var writeRejected = false;
                try { damagedStore.Save(new DesktopSettings()); }
                catch (InvalidOperationException) { writeRejected = true; }
                check(writeRejected && File.ReadAllText(path) == damaged, "Failed startup settings reload must preserve the file and block writes");
            }
            var unopenedStore = new DesktopSettingsStore(folder);
            var unopenedWriteRejected = false;
            try { unopenedStore.Save(new DesktopSettings()); }
            catch (InvalidOperationException) { unopenedWriteRejected = true; }
            check(unopenedWriteRejected, "Startup settings must not be saved without a successful initial load");
            check(Directory.GetFiles(folder, "*.tmp").Length == 0, "Startup settings writes leaked temporary files");
        }
        finally
        {
            foreach (var file in Directory.GetFiles(folder)) File.Delete(file);
            Directory.Delete(folder);
        }

        check(StartupLaunchPolicy.IsAutomaticStartup([], packagedStartup: true), "Packaged StartupTask activation not identified");
        check(StartupLaunchPolicy.IsAutomaticStartup(["--startup"]), "Unpackaged Windows startup argument not identified");
        check(StartupLaunchPolicy.IsAutomaticStartup(["--other", "--startup"]), "Startup argument must be recognized as a complete token");
        check(!StartupLaunchPolicy.IsAutomaticStartup([]), "Manual launch incorrectly classified as Windows startup");
        foreach (var argument in new[] { "--startup=true", "x--startup", "--startup-other", "--Startup", "\"--startup\"", "C:\\Apps\\--startup\\Fonado.Windows.exe" })
            check(!StartupLaunchPolicy.IsAutomaticStartup([argument]), "Substring or quoted text incorrectly classified as Windows startup");

        foreach (var automaticStartup in new[] { false, true })
        foreach (var startMinimized in new[] { false, true })
        foreach (var trayAvailable in new[] { false, true })
        {
            var hidden = StartupLaunchPolicy.ShouldStartHidden(automaticStartup, startMinimized, trayAvailable);
            if (!automaticStartup) check(!hidden, "Explicit user launch must remain visible even when background startup is enabled");
            else if (!startMinimized) check(!hidden, "Background-start opt-out must be respected");
            else if (!trayAvailable) check(!hidden, "Missing tray must never leave Fonado inaccessible");
            else check(hidden, "Enabled automatic startup with an available tray must stay hidden");
        }
        check(StartupLaunchPolicy.ShouldOpenExistingWindow(false), "Manual activation must reopen the running window");
        check(!StartupLaunchPolicy.ShouldOpenExistingWindow(true), "Repeated Windows startup activation must not expose an existing background window");
        Console.WriteLine("PASS: startup defaults/opt-outs, legacy settings migration, corruption preservation, explicit Windows startup detection and safe hidden/manual activation.");
    }
}
