using Fonado.Windows.Desktop;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Fonado.Windows;

public sealed partial class MainWindow
{
    private void PageHeaderSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (PageHeaderActions is null) return;
        var wrap = e.NewSize.Width < 580;
        Grid.SetRow(PageHeaderActions, wrap ? 1 : 0);
        Grid.SetColumn(PageHeaderActions, wrap ? 0 : 1);
        Grid.SetColumnSpan(PageHeaderActions, wrap ? 2 : 1);
        PageHeaderActions.Margin = wrap ? new Thickness(0, 8, 0, 0) : new Thickness(0);
    }

    private void ContentZoomViewportChanged(object sender, SizeChangedEventArgs e) => UpdateContentZoomViewport();

    private void UpdateContentZoomViewport()
    {
        if (Actions is null || ContentZoomHost is not { ActualWidth: > 0, ActualHeight: > 0 } host) return;
        var scale = desktopSettings.ContentZoomPercent / 100d;

        // Give the scroll viewers a finite logical viewport before the Viewbox scales it.
        var width = host.ActualWidth / scale;
        Actions.Width = width;
        Actions.Height = host.ActualHeight / scale;

        var narrow = scale > 1 && width < 360;
        AddressBookPanel.Padding = narrow ? new Thickness(20) : new Thickness(36);
        FavoriteHeaderActions.Orientation = TeamHeaderActions.Orientation = narrow ? Orientation.Vertical : Orientation.Horizontal;
        var compact = scale > 1 && width < 430;
        OutlookSourceActions.Orientation = TeamDetailActions.Orientation = TraySettingsActions.Orientation =
            compact ? Orientation.Vertical : Orientation.Horizontal;
    }

    private void InitializeContentZoom()
    {
        var count = (DesktopSettings.MaxContentZoom - DesktopSettings.MinContentZoom) / DesktopSettings.ContentZoomStep + 1;
        ZoomLevelSelector.ItemsSource = Enumerable.Range(0, count)
            .Select(index => $"{DesktopSettings.MinContentZoom + index * DesktopSettings.ContentZoomStep} %")
            .ToArray();
        RenderContentZoom();
    }

    private void RenderContentZoom()
    {
        var percent = desktopSettings.ContentZoomPercent;
        ZoomLevelSelector.SelectedIndex = (percent - DesktopSettings.MinContentZoom) / DesktopSettings.ContentZoomStep;
        ZoomOutButton.IsEnabled = percent > DesktopSettings.MinContentZoom;
        ZoomInButton.IsEnabled = percent < DesktopSettings.MaxContentZoom;
        UpdateContentZoomViewport();
    }

    private void ZoomOutClicked(object sender, RoutedEventArgs e) =>
        SetContentZoom(desktopSettings.ContentZoomPercent - DesktopSettings.ContentZoomStep);

    private void ZoomInClicked(object sender, RoutedEventArgs e) =>
        SetContentZoom(desktopSettings.ContentZoomPercent + DesktopSettings.ContentZoomStep);

    private void ZoomLevelChanged(object sender, SelectionChangedEventArgs e)
    {
        if (sender is ComboBox { SelectedIndex: >= 0 } selector)
            SetContentZoom(DesktopSettings.MinContentZoom + selector.SelectedIndex * DesktopSettings.ContentZoomStep);
    }

    private void SetContentZoom(int percent)
    {
        if (!DesktopSettings.IsSupportedContentZoom(percent) || percent == desktopSettings.ContentZoomPercent) return;
        desktopSettings = desktopSettings with { ContentZoomPercent = percent };
        RenderContentZoom();
        try
        {
            if (desktopSettingsStore is not null)
            {
                desktopSettingsStore.Save(desktopSettings);
                return;
            }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        ShowNotice("Die Darstellungsgröße gilt bis zum nächsten App-Start.", InfoBarSeverity.Informational);
    }
}
