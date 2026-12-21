using Fonado.Windows.Accounts;
using Fonado.Windows.Desktop;
using Fonado.Windows.Telephony;
using Microsoft.UI.Xaml.Controls;

namespace Fonado.Windows;

public sealed partial class MainWindow
{
    private CancellationTokenSource? teamPictures;
    private TeamSnapshot? pictureDirectory;
    private readonly SemaphoreSlim teamPictureSlots = new(4);

    private void SetTeamRows(TeamListItem[]? rows)
    {
        // Favorites can appear before the directory arrives, or while the Team
        // search hides their member. Scope pictures to the full snapshot.
        if (!ReferenceEquals(pictureDirectory, teamSnapshot))
        {
            StopTeamPictures();
            if (teamSnapshot is not null)
            {
                pictureDirectory = teamSnapshot;
                teamPictures = new();
                foreach (var row in favoriteRows)
                    if (row.PictureRequested) LoadFavoritePicture(row);
            }
        }
        TeamList.ItemsSource = rows;
        RenderTeamDevices();
    }

    private void StopTeamPictures()
    {
        var previous = teamPictures;
        teamPictures = null;
        pictureDirectory = null;
        previous?.Cancel();
        previous?.Dispose();
        foreach (var row in favoriteRows)
        {
            row.PictureLoadStarted = false;
            row.SetProfilePicture(null);
        }
    }

    private void TeamContainerContentChanging(ListViewBase sender, ContainerContentChangingEventArgs args)
    {
        if (args.InRecycleQueue) return;
        if (args.Item is TeamListItem member) LoadTeamPicture(member, member.Member);
        else if (args.Item is FavoriteListItem favorite && favorite.Favorite.Id.StartsWith("team:", StringComparison.Ordinal))
        {
            favorite.PictureRequested = true;
            LoadFavoritePicture(favorite);
        }
    }

    private void LoadFavoritePicture(FavoriteListItem row)
    {
        if (!row.PictureLoadStarted &&
            TeamPresenceResolver.FavoriteMember(row.Favorite, pictureDirectory, activeTenant, accountId) is { } member)
            LoadTeamPicture(row, member);
    }

    private async void LoadTeamPicture(PersonListItem row, TeamMember member)
    {
        if (row.PictureLoadStarted || member.Picture is not { Length: > 0 } picture ||
            teamPictures is not { } request || pictureDirectory is not { } team) return;

        var session = account.SessionGeneration;
        var ct = request.Token;
        bool IsCurrent() => !ct.IsCancellationRequested && !closed && !closingWithEngine &&
            (account.SignedIn || previewMode) && account.SessionGeneration == session &&
            team.TenantId == activeTenant && team.SelfUserId == accountId &&
            ReferenceEquals(teamSnapshot, team) && ReferenceEquals(teamPictures, request) &&
            (row is FavoriteListItem favorite ? favoriteRows.Contains(favorite)
                : TeamList.ItemsSource is TeamListItem[] rows && rows.Contains(row));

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
