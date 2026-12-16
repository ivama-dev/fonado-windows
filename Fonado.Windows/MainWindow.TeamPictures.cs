using Fonado.Windows.Desktop;
using Microsoft.UI.Xaml.Controls;

namespace Fonado.Windows;

public sealed partial class MainWindow
{
    private CancellationTokenSource? teamPictures;
    private readonly SemaphoreSlim teamPictureSlots = new(4);

    private void SetTeamRows(TeamListItem[]? rows)
    {
        StopTeamPictures();
        if (rows is { Length: > 0 }) teamPictures = new();
        TeamList.ItemsSource = rows;
        RenderTeamDevices();
    }

    private void StopTeamPictures()
    {
        var previous = teamPictures;
        teamPictures = null;
        previous?.Cancel();
        previous?.Dispose();
    }

    private async void TeamContainerContentChanging(ListViewBase sender, ContainerContentChangingEventArgs args)
    {
        if (args.InRecycleQueue || args.Item is not TeamListItem { PictureLoadStarted: false } row ||
            row.Member.Picture is not { Length: > 0 } picture || teamPictures is not { } request ||
            teamSnapshot is not { } team) return;

        var session = account.SessionGeneration;
        var ct = request.Token;
        bool IsCurrent() => !ct.IsCancellationRequested && !closed && !closingWithEngine &&
            (account.SignedIn || previewMode) && account.SessionGeneration == session &&
            team.TenantId == activeTenant && team.SelfUserId == accountId &&
            ReferenceEquals(teamSnapshot, team) && ReferenceEquals(teamPictures, request);

        if (!IsCurrent()) return;
        row.PictureLoadStarted = true;
        try
        {
            await teamPictureSlots.WaitAsync(ct);
            try
            {
                if (!IsCurrent()) return;
                var image = await ProfilePictureImage.FromTeamPictureAsync(picture, ct);
                if (image is not null && IsCurrent()) row.SetProfilePicture(image);
            }
            finally { teamPictureSlots.Release(); }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
    }
}
