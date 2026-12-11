using System.Text.Json;

namespace Fonado.Windows.Desktop;

public sealed record DesktopSettings(int Version = 1, bool MinimizeToTray = true,
    bool StartWithWindows = true, bool StartMinimized = true, bool StartupInitialized = false,
    int ContentZoomPercent = 100)
{
    internal const int MinContentZoom = 75;
    internal const int MaxContentZoom = 150;
    internal const int ContentZoomStep = 5;

    public static bool IsSupportedContentZoom(int percent) =>
        percent is >= MinContentZoom and <= MaxContentZoom &&
        (percent - MinContentZoom) % ContentZoomStep == 0;
}

public sealed class DesktopSettingsStore(string directory)
{
    private readonly string path = Path.Combine(directory, "desktop-settings.json");
    private bool writable;
    public DesktopSettings Load()
    {
        writable = false;
        if (File.Exists(path) && new FileInfo(path).Length > 4096) throw new InvalidDataException("Desktop settings too large");
        var settings = File.Exists(path) ? JsonSerializer.Deserialize<DesktopSettings>(File.ReadAllText(path)) ?? throw new InvalidDataException() : new();
        if (settings.Version != 1) throw new InvalidDataException("Unsupported desktop settings");
        // A newer/unsupported zoom value must not erase the user's startup opt-outs.
        if (!DesktopSettings.IsSupportedContentZoom(settings.ContentZoomPercent))
            settings = settings with { ContentZoomPercent = 100 };
        writable = true; return settings;
    }
    public void Save(DesktopSettings settings)
    {
        if (!writable || settings.Version != 1) throw new InvalidOperationException("Desktop settings are read-only");
        if (!DesktopSettings.IsSupportedContentZoom(settings.ContentZoomPercent))
            throw new ArgumentOutOfRangeException(nameof(settings), "Unsupported content zoom");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try { File.WriteAllText(temporary, JsonSerializer.Serialize(settings)); File.Move(temporary, path, true); }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }
}
