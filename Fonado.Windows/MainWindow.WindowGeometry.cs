using System.Runtime.InteropServices;
using Fonado.Windows.Desktop;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml.Controls;
using Windows.Graphics;

namespace Fonado.Windows;

public sealed partial class MainWindow
{
    private WindowGeometryStore? windowGeometryStore;
    private WindowGeometry windowGeometry = new();
    private DispatcherQueueTimer? windowGeometrySaveTimer;
    private bool windowGeometryInitialized;
    private bool windowGeometryWasShown;
    private bool applyingWindowGeometry;
    private bool windowGeometryPending;
    private bool windowGeometryWarningShown;
    private bool windowDisplaySettling;
    private bool windowGeometryNeedsDisplayFit;
    private int normalWindowWidth;
    private int normalWindowHeight;
    private int geometryDpi = 96;
    private RectInt32 geometryWorkArea;

    private void InitializeWindowGeometry()
    {
        try
        {
            var store = new WindowGeometryStore(previewMode ? Path.Combine(AppContext.BaseDirectory, "qa", "desktop") : UserDataDirectory);
            windowGeometry = store.Load() ?? new();
            windowGeometryStore = store;
        }
        catch
        {
            // Preserve unsupported or damaged settings. The window still gets
            // safe defaults, but this process must not overwrite that file.
            windowGeometry = new();
        }

        var area = CurrentGeometryWorkArea();
        var dpi = CurrentGeometryDpi();
        var bounds = WindowGeometryPolicy.Calculate(windowGeometry, area.X, area.Y, area.Width, area.Height, dpi);
        applyingWindowGeometry = true;
        try
        {
            SetGeometryMinimum(area, dpi);
            AppWindow.MoveAndResize(new RectInt32(bounds.X, bounds.Y, bounds.Width, bounds.Height));
        }
        finally { applyingWindowGeometry = false; }
        normalWindowWidth = bounds.Width;
        normalWindowHeight = bounds.Height;
        geometryDpi = dpi;
        geometryWorkArea = area;
        windowGeometryInitialized = true;

        windowGeometrySaveTimer = DispatcherQueue.CreateTimer();
        windowGeometrySaveTimer.Interval = TimeSpan.FromMilliseconds(400);
        windowGeometrySaveTimer.IsRepeating = false;
        windowGeometrySaveTimer.Tick += WindowGeometrySaveTick;
        AppWindow.Changed += WindowGeometryChanged;
        Closed += (_, _) =>
        {
            AppWindow.Changed -= WindowGeometryChanged;
            windowGeometrySaveTimer?.Stop();
            if (windowGeometrySaveTimer is not null) windowGeometrySaveTimer.Tick -= WindowGeometrySaveTick;
            // The main lifetime handler may already have set closed=true.
            // Save captured normal bounds, never the closing/minimized size.
            FlushWindowGeometry();
        };
    }

    private void PrepareWindowForShow()
    {
        if (!windowGeometryInitialized || closed) return;
        windowGeometryWasShown = true;
        if (AppWindow.Presenter is not OverlappedPresenter presenter) return;
        // Do not normalize an already maximized window. The caller restores
        // only a genuinely minimized presenter before entering this method.
        if (presenter.State == OverlappedPresenterState.Maximized) return;

        var area = CurrentGeometryWorkArea();
        var dpi = CurrentGeometryDpi();
        var position = AppWindow.Position;
        var size = AppWindow.Size;
        var displayChanged = dpi != geometryDpi || !SameWorkArea(area, geometryWorkArea);
        applyingWindowGeometry = true;
        try
        {
            SetGeometryMinimum(area, dpi);
            if (windowGeometryNeedsDisplayFit || displayChanged || !FitsWorkArea(position, size, area))
            {
                var bounds = WindowGeometryPolicy.Calculate(windowGeometry, area.X, area.Y, area.Width, area.Height, dpi);
                // Keep the user's position whenever possible; resizing to fit
                // another display must not recenter every deliberate opening.
                var x = (int)Math.Clamp((long)position.X, area.X, (long)area.X + area.Width - bounds.Width);
                var y = (int)Math.Clamp((long)position.Y, area.Y, (long)area.Y + area.Height - bounds.Height);
                AppWindow.MoveAndResize(new RectInt32(x, y, bounds.Width, bounds.Height));
                normalWindowWidth = bounds.Width;
                normalWindowHeight = bounds.Height;
            }
            geometryDpi = dpi;
            geometryWorkArea = area;
            windowGeometryNeedsDisplayFit = false;
            windowDisplaySettling = false;
            // Saved maximization is applied only on an intentional reveal,
            // never during construction of a hidden Windows startup instance.
            if (windowGeometry.Maximized) presenter.Maximize();
        }
        finally { applyingWindowGeometry = false; }
    }

    private void WindowGeometryChanged(AppWindow sender, AppWindowChangedEventArgs args)
    {
        if (!windowGeometryInitialized || applyingWindowGeometry || closed || !windowGeometryWasShown || !AppWindow.IsVisible) return;
        if (AppWindow.Presenter is not OverlappedPresenter presenter || presenter.State == OverlappedPresenterState.Minimized) return;
        var area = CurrentGeometryWorkArea();
        var currentDpi = CurrentGeometryDpi();
        var displayChanged = currentDpi != geometryDpi || !SameWorkArea(area, geometryWorkArea);
        if (displayChanged)
        {
            // Windows may move/resize a normal window when a display disappears
            // or its DPI changes. That is not a new user-chosen logical size.
            geometryDpi = currentDpi;
            geometryWorkArea = area;
            windowGeometryNeedsDisplayFit = true;
            windowDisplaySettling = true;
            applyingWindowGeometry = true;
            try { SetGeometryMinimum(area, currentDpi); }
            finally { applyingWindowGeometry = false; }
        }
        if (windowDisplaySettling || windowGeometryNeedsDisplayFit)
        {
            // Wait until the display/move event burst settles before fitting.
            // Keep the original DIP preference for a later larger monitor.
            windowDisplaySettling = true;
            if (presenter.State == OverlappedPresenterState.Restored)
            {
                normalWindowWidth = AppWindow.Size.Width;
                normalWindowHeight = AppWindow.Size.Height;
            }
            var maximized = presenter.State == OverlappedPresenterState.Maximized;
            if (windowGeometry.Maximized != maximized)
            {
                windowGeometry = windowGeometry with { Maximized = maximized };
                windowGeometryPending = true;
            }
            windowGeometrySaveTimer?.Stop();
            windowGeometrySaveTimer?.Start();
            return;
        }
        if (!args.DidSizeChange && !args.DidPresenterChange) return;

        WindowGeometry next;
        if (presenter.State == OverlappedPresenterState.Maximized)
        {
            next = windowGeometry with { Maximized = true };
        }
        else
        {
            var size = AppWindow.Size;
            var dpi = CurrentGeometryDpi();
            var sizeChanged = size.Width != normalWindowWidth || size.Height != normalWindowHeight || dpi != geometryDpi;
            if (!sizeChanged && !windowGeometry.Maximized) return;
            var widthDip = (int)Math.Round(size.Width * 96d / dpi);
            var heightDip = (int)Math.Round(size.Height * 96d / dpi);
            // Minimized/maximized and pathological sizes must not destroy the
            // last valid normal size, even on unusually small virtual screens.
            if (widthDip is < 320 or > 16384 || heightDip is < 240 or > 16384) return;
            next = windowGeometry with { WidthDip = widthDip, HeightDip = heightDip, Maximized = false };
            normalWindowWidth = size.Width;
            normalWindowHeight = size.Height;
            geometryDpi = dpi;
        }
        if (next == windowGeometry) return;
        windowGeometry = next;
        windowGeometryPending = true;
        windowGeometrySaveTimer?.Stop();
        windowGeometrySaveTimer?.Start();
    }

    private void WindowGeometrySaveTick(DispatcherQueueTimer sender, object args)
    {
        if (windowDisplaySettling)
        {
            windowDisplaySettling = false;
            if (!closed && AppWindow.IsVisible && AppWindow.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Restored })
                PrepareWindowForShow();
        }
        FlushWindowGeometry();
    }

    private void FlushWindowGeometry()
    {
        if (!windowGeometryPending || windowGeometryStore is null) return;
        try
        {
            windowGeometryStore.Save(windowGeometry);
            windowGeometryPending = false;
        }
        catch
        {
            // Saving uses the store's atomic replacement. Leave existing bytes
            // intact and avoid repeated writes after a storage failure.
            windowGeometryStore = null;
            if (!closed && !windowGeometryWarningShown)
            {
                windowGeometryWarningShown = true;
                ShowNotice("Die Fenstergröße konnte nicht gespeichert werden. Die bisherige Einstellung bleibt erhalten.", InfoBarSeverity.Informational);
            }
        }
    }

    private RectInt32 CurrentGeometryWorkArea()
    {
        try
        {
            var area = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Nearest).WorkArea;
            if (ValidWorkArea(area)) return area;
        }
        catch { }
        // A display can disappear while Windows is rearranging monitors.
        // Querying the primary work area keeps the title bar reachable then.
        if (SystemParametersInfo(0x0030, 0, out var primary, 0))
        {
            var width = (long)primary.Right - primary.Left;
            var height = (long)primary.Bottom - primary.Top;
            if (width is > 0 and <= int.MaxValue && height is > 0 and <= int.MaxValue)
                return new RectInt32(primary.Left, primary.Top, (int)width, (int)height);
        }
        return new RectInt32(0, 0, Math.Max(1, GetSystemMetrics(0)), Math.Max(1, GetSystemMetrics(1)));
    }

    private int CurrentGeometryDpi()
    {
        var dpi = GetDpiForWindow(WinRT.Interop.WindowNative.GetWindowHandle(this));
        return dpi is > 0 and <= 960 ? (int)dpi : 96;
    }

    private void SetGeometryMinimum(RectInt32 area, int dpi)
    {
        if (AppWindow.Presenter is not OverlappedPresenter presenter) return;
        var fit = WindowGeometryPolicy.Calculate(null, area.X, area.Y, area.Width, area.Height, dpi);
        try
        {
            presenter.PreferredMinimumWidth = Math.Min((int)Math.Round(640 * dpi / 96d), fit.Width);
            presenter.PreferredMinimumHeight = Math.Min((int)Math.Round(520 * dpi / 96d), fit.Height);
        }
        catch (Exception ex) when (ex is NotSupportedException or NotImplementedException or COMException or ArgumentException)
        {
            // Older windowing hosts can lack preferred minimum support. The
            // explicit initial/show-time work-area fitting still remains safe.
        }
    }

    private static bool SameWorkArea(RectInt32 first, RectInt32 second)
        => first.X == second.X && first.Y == second.Y && first.Width == second.Width && first.Height == second.Height;

    private static bool ValidWorkArea(RectInt32 area)
        => area.Width > 0 && area.Height > 0 && (long)area.X + area.Width <= int.MaxValue && (long)area.Y + area.Height <= int.MaxValue;

    private static bool FitsWorkArea(PointInt32 position, SizeInt32 size, RectInt32 area)
        => size.Width > 0 && size.Height > 0 && position.X >= area.X && position.Y >= area.Y &&
            (long)position.X + size.Width <= (long)area.X + area.Width &&
            (long)position.Y + size.Height <= (long)area.Y + area.Height;

    [StructLayout(LayoutKind.Sequential)]
    private struct GeometryNativeRect { public int Left, Top, Right, Bottom; }

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern uint GetDpiForWindow(IntPtr window);

    [DllImport("user32.dll", EntryPoint = "SystemParametersInfoW", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SystemParametersInfo(uint action, uint parameter, out GeometryNativeRect rectangle, uint flags);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern int GetSystemMetrics(int index);
}
