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

        var shortPage = Actions.Height < 400;
        TeamCompany.MaxLines = shortPage ? 1 : 0;
        TeamSubtitle.Visibility = shortPage ? Visibility.Collapsed : Visibility.Visible;
        TeamHeader.Spacing = shortPage ? 6 : 10;
        var narrow = width < 360;
        FavoriteHeaderActions.Orientation = TeamHeaderActions.Orientation = narrow ? Orientation.Vertical : Orientation.Horizontal;
        var compact = width < 430;
        OutlookSourceActions.Orientation = TeamDetailActions.Orientation =
            compact ? Orientation.Vertical : Orientation.Horizontal;
        Grid.SetColumnSpan(HistoryHeading, compact ? 3 : 1);
        Grid.SetRow(RefreshHistoryButton, compact ? 1 : 0);
        Grid.SetRow(ClearHistoryButton, compact ? 1 : 0);
        UpdateListViewports();
    }

    private void ListChromeSizeChanged(object sender, SizeChangedEventArgs e) => UpdateListViewports();

    private void UpdateListViewports()
    {
        if (Actions is null || !double.IsFinite(Actions.Height)) return;
        var padding = PageContent.Padding;
        var available = Math.Floor(Actions.Height - padding.Top - padding.Bottom);

        // A ScrollViewer measures its content with unbounded height. Give the star
        // rows a finite viewport so ListView keeps virtualizing even with long lists.
        // Only scroll the whole page when wrapped text or details leave too little room.
        void Fit(Grid page, FrameworkElement header, FrameworkElement? footer = null)
        {
            const double minimumBody = 144;
            var minimum = header.ActualHeight + page.RowSpacing + minimumBody;
            if (footer is not null) minimum += page.RowSpacing + footer.ActualHeight;
            var height = Math.Max(available, Math.Ceiling(minimum));
            if (page.Height != height) page.Height = height;
        }

        Fit(TeamPanel, TeamHeader, TeamFooter);
        Fit(RecentsPanel, HistoryHeader, HistoryFooter);
        Fit(ContactsPanel, ContactsHeader);
        Fit(AddressBookPanel, AddressBookHeader);
    }

    // Measure the actual column after the navigation pane, padding and zoom.
    private void AccountContentSizeChanged(object sender, SizeChangedEventArgs e)
    {
        var width = e.NewSize.Width;
        if (width <= 0 || width == e.PreviousSize.Width) return;
        var compact = width < 410;
        AccountIdentity.RowSpacing = AccountLine.RowSpacing = compact ? 10 : 0;
        Grid.SetColumnSpan(AccountIdentityText, compact ? 2 : 1);
        Grid.SetRow(SignOutButton, compact ? 1 : 0);
        Grid.SetColumn(SignOutButton, compact ? 1 : 2);
        Grid.SetColumnSpan(AccountLineText, compact ? 2 : 1);
        Grid.SetRow(AccountLineActions, compact ? 1 : 0);
        Grid.SetColumn(AccountLineActions, compact ? 1 : 2);
        Grid.SetColumnSpan(AccountLineActions, compact ? 2 : 1);
        CompanyActions.Orientation = width < 330 ? Orientation.Vertical : Orientation.Horizontal;
        TraySettingsActions.Orientation = width < 475 ? Orientation.Vertical : Orientation.Horizontal;
        var stackAppInfo = width < 460;
        Grid.SetColumnSpan(AppInfo, stackAppInfo ? 2 : 1);
        AppInfoLinks.Orientation = width < 315 ? Orientation.Vertical : Orientation.Horizontal;
        AppInfoLinks.Spacing = width < 315 ? 0 : 16;
        Grid.SetRow(QuitAppButton, stackAppInfo ? 1 : 0);
        Grid.SetColumn(QuitAppButton, stackAppInfo ? 0 : 1);
    }

    private void AccountSectionSizeChanged(object sender, SizeChangedEventArgs e)
    {
        // Bring newly expanded content into view without stealing keyboard focus
        // or moving the page when the window or zoom level changes.
        if (sender is not Expander { IsExpanded: true } section || e.PreviousSize.Height <= 0 ||
            e.NewSize.Width != e.PreviousSize.Width || e.NewSize.Height <= e.PreviousSize.Height) return;
        if (section.ActualHeight > PageScroll.ViewportHeight)
            section.StartBringIntoView(new BringIntoViewOptions { VerticalAlignmentRatio = 0 });
        else section.StartBringIntoView();
    }

    private void InitializeContentZoom()
    {
        PageContent.RegisterPropertyChangedCallback(Grid.PaddingProperty, (_, _) => UpdateListViewports());
        var count = (DesktopSettings.MaxContentZoom - DesktopSettings.MinContentZoom) / DesktopSettings.ContentZoomStep + 1;
        ZoomLevelSelector.ItemsSource = Enumerable.Range(0, count)
            .Select(index => $"{DesktopSettings.MinContentZoom + index * DesktopSettings.ContentZoomStep} %")
            .ToArray();
        RenderContentZoom();
    }

    private void RenderContentZoom()
    {
        var percent = desktopSettings.ContentZoomPercent;
        // Keep enough logical width for names and actions next to the open pane.
        DesktopNavigation.ExpandedModeThresholdWidth = DesktopNavigation.OpenPaneLength + 360 * percent / 100d;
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
