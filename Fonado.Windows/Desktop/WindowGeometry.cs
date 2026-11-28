using System.Text.Json;

namespace Fonado.Windows.Desktop;

public sealed record WindowGeometry(int Version = 1, int WidthDip = 900, int HeightDip = 720, bool Maximized = false);

public readonly record struct WindowBounds(int X, int Y, int Width, int Height);

public sealed class WindowGeometryStore(string directory)
{
    private readonly string path = Path.Combine(directory, "window-geometry.json");
    private bool writable;

    public WindowGeometry? Load()
    {
        writable = false;
        if (!File.Exists(path)) { writable = true; return null; }
        if (new FileInfo(path).Length > 4096) throw new InvalidDataException("Window geometry is too large.");
        var geometry = JsonSerializer.Deserialize<WindowGeometry>(File.ReadAllText(path))
            ?? throw new InvalidDataException("Window geometry is empty.");
        if (!WindowGeometryPolicy.IsSupported(geometry)) throw new InvalidDataException("Unsupported window geometry.");
        writable = true;
        return geometry;
    }

    public void Save(WindowGeometry geometry)
    {
        if (!writable) throw new InvalidOperationException("Window geometry is read-only.");
        if (!WindowGeometryPolicy.IsSupported(geometry)) throw new InvalidDataException("Unsupported window geometry.");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temporary, JsonSerializer.Serialize(geometry));
            File.Move(temporary, path, true);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }
}

public static class WindowGeometryPolicy
{
    public static bool IsSupported(WindowGeometry? geometry) => geometry is
        { Version: 1, WidthDip: >= 320 and <= 16384, HeightDip: >= 240 and <= 16384 };

    // Window sizes are persisted in logical units. The work area and returned
    // bounds are physical pixels, so a changed monitor/DPI cannot strand a window.
    public static WindowBounds Calculate(WindowGeometry? saved, int workX, int workY, int workWidth, int workHeight, int dpi)
    {
        if (workWidth <= 0 || (long)workX + workWidth > int.MaxValue)
            throw new ArgumentOutOfRangeException(nameof(workWidth));
        if (workHeight <= 0 || (long)workY + workHeight > int.MaxValue)
            throw new ArgumentOutOfRangeException(nameof(workHeight));
        if (dpi <= 0) dpi = 96;
        var geometry = IsSupported(saved) ? saved! : new WindowGeometry();
        static long Scale(int value, int scale) => Math.Max(1L,
            (long)Math.Round(value * (double)scale / 96d, MidpointRounding.AwayFromZero));

        // Shrink the margin on very small work areas; keep at least one pixel
        // available even when Windows temporarily reports an unusually small one.
        var margin = Scale(12, dpi);
        var marginX = Math.Min(margin, (workWidth - 1L) / 4L);
        var marginY = Math.Min(margin, (workHeight - 1L) / 4L);
        var width = (int)Math.Min(Scale(geometry.WidthDip, dpi), workWidth - marginX * 2);
        var height = (int)Math.Min(Scale(geometry.HeightDip, dpi), workHeight - marginY * 2);
        var x = (int)((long)workX + (workWidth - (long)width) / 2L);
        var y = (int)((long)workY + (workHeight - (long)height) / 2L);
        return new(x, y, width, height);
    }
}
