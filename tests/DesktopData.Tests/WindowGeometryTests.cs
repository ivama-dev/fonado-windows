using System.Text.Json;
using Fonado.Windows.Desktop;

internal static class WindowGeometryTests
{
    public static void Run(Action<bool, string> check)
    {
        static bool Fits(WindowBounds bounds, int x, int y, int width, int height)
            => bounds.Width > 0 && bounds.Height > 0 && bounds.X >= x && bounds.Y >= y &&
               (long)bounds.X + bounds.Width <= (long)x + width &&
               (long)bounds.Y + bounds.Height <= (long)y + height;

        var desktop = WindowGeometryPolicy.Calculate(null, 0, 0, 1920, 1040, 96);
        check(desktop.Width == 900 && desktop.Height == 720, "Default window must remain compact on a normal desktop");
        check(desktop.X == 510 && desktop.Y == 160, "Default window must be centered in the actual work area");
        var small = WindowGeometryPolicy.Calculate(null, 0, 0, 1280, 672, 96);
        check(Fits(small, 0, 0, 1280, 672) && small.Height <= 648 && small.Width == 900,
            "The default window must fit above the taskbar on a 720p display");
        var scaled = WindowGeometryPolicy.Calculate(null, 0, 0, 3840, 2080, 192);
        check(scaled.Width == desktop.Width * 2 && scaled.Height == desktop.Height * 2,
            "Window size must retain logical dimensions on a high-DPI display");
        var saved = new WindowGeometry(WidthDip: 777, HeightDip: 611);
        var rounded = WindowGeometryPolicy.Calculate(saved, -1920, -200, 1920, 1080, 144);
        check(rounded.Width == 1166 && rounded.Height == 917 && Fits(rounded, -1920, -200, 1920, 1080),
            "Saved sizes must round correctly and remain on monitors with negative coordinates");
        var smallerChoice = WindowGeometryPolicy.Calculate(new(WidthDip: 640, HeightDip: 480), 0, 0, 1920, 1040, 96);
        check(smallerChoice.Width == 640 && smallerChoice.Height == 480, "A usable manually chosen smaller size must not be enlarged");
        var removedMonitor = WindowGeometryPolicy.Calculate(new(WidthDip: 16000, HeightDip: 12000, Maximized: true), 20, 40, 1024, 600, 144);
        check(Fits(removedMonitor, 20, 40, 1024, 600), "A saved large-monitor window must be clamped to the current work area");
        var unknownDpi = WindowGeometryPolicy.Calculate(saved, 0, 0, 1920, 1040, 0);
        check(unknownDpi.Width == 777 && unknownDpi.Height == 611, "Unknown DPI must use a safe logical-size fallback");
        var invalidSaved = WindowGeometryPolicy.Calculate(new(WidthDip: -1, HeightDip: int.MaxValue), 0, 0, 1920, 1040, 96);
        check(invalidSaved == desktop, "Invalid supplied geometry must not reach Windows resizing APIs");
        foreach (var width in new[] { 1, 2, 10, 320 })
        foreach (var height in new[] { 1, 2, 10, 240 })
        {
            var tiny = WindowGeometryPolicy.Calculate(null, -500, -300, width, height, int.MaxValue);
            check(Fits(tiny, -500, -300, width, height), "Tiny work areas and extreme DPI must not overflow or produce an inaccessible window");
        }
        foreach (var invalid in new[] { (0, 0, 0, 100), (0, 0, 100, -1), (int.MaxValue, 0, 10, 100), (0, int.MaxValue, 100, 10) })
        {
            var rejected = false;
            try { _ = WindowGeometryPolicy.Calculate(null, invalid.Item1, invalid.Item2, invalid.Item3, invalid.Item4, 96); }
            catch (ArgumentOutOfRangeException) { rejected = true; }
            check(rejected, "Invalid Windows work areas must be rejected before rectangle arithmetic");
        }
        var extremeOrigin = WindowGeometryPolicy.Calculate(null, int.MinValue, int.MinValue, int.MaxValue, int.MaxValue, 96);
        check(Fits(extremeOrigin, int.MinValue, int.MinValue, int.MaxValue, int.MaxValue), "Virtual desktop coordinates must not overflow centering");

        var folder = Path.Combine(Path.GetTempPath(), "fonado-window-geometry-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            var path = Path.Combine(folder, "window-geometry.json");
            var store = new WindowGeometryStore(folder);
            check(store.Load() is null && !File.Exists(path), "A new install should calculate a default without writing a window preference");
            var resized = new WindowGeometry(WidthDip: 1050, HeightDip: 780, Maximized: true);
            store.Save(resized);
            check(new WindowGeometryStore(folder).Load() == resized, "Manual window size and maximized state must survive application restart");
            store.Save(resized with { WidthDip = 860, HeightDip = 620, Maximized = false });
            var normal = new WindowGeometryStore(folder).Load();
            check(normal == (resized with { WidthDip = 860, HeightDip = 620, Maximized = false }), "Restored normal size must replace the previous normal size independently of maximization");
            var before = File.ReadAllText(path);
            var invalidWriteRejected = false;
            try { store.Save(new(WidthDip: 1)); }
            catch (InvalidDataException) { invalidWriteRejected = true; }
            check(invalidWriteRejected && File.ReadAllText(path) == before, "A bad resize must not corrupt the last usable stored size");
            foreach (var damaged in new[] { "{", "null", "{\"Version\":2}", "{\"WidthDip\":0}",
                "{\"HeightDip\":2147483647}", "{\"Maximized\":\"yes\"}", new string(' ', 4097) })
            {
                File.WriteAllText(path, JsonSerializer.Serialize(resized));
                var reload = new WindowGeometryStore(folder);
                _ = reload.Load();
                File.WriteAllText(path, damaged);
                var rejected = false;
                try { _ = reload.Load(); }
                catch (Exception ex) when (ex is JsonException or InvalidDataException) { rejected = true; }
                check(rejected, "Malformed, oversized or unsupported geometry must be rejected");
                var writeRejected = false;
                try { reload.Save(resized); }
                catch (InvalidOperationException) { writeRejected = true; }
                check(writeRejected && File.ReadAllText(path) == damaged, "Failed geometry reload must preserve the user's file and revoke writes");
            }
            var unopened = new WindowGeometryStore(folder);
            var unopenedRejected = false;
            try { unopened.Save(resized); }
            catch (InvalidOperationException) { unopenedRejected = true; }
            check(unopenedRejected, "Window geometry must not be saved without a successful initial read");
            check(Directory.GetFiles(folder, "*.tmp").Length == 0, "Atomic window saves must not leak temporary files");
        }
        finally
        {
            foreach (var file in Directory.GetFiles(folder)) File.Delete(file);
            Directory.Delete(folder);
        }
        Console.WriteLine("PASS: compact DPI-aware window sizing, taskbar/work-area fitting, remembered manual dimensions/maximization and corrupt-file preservation.");
    }
}
