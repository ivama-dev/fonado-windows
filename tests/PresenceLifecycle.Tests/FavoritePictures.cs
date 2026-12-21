using Fonado.Windows.Accounts;
using Fonado.Windows.Desktop;
using Microsoft.UI.Xaml.Media;

namespace Fonado.Windows;

public sealed partial class MainWindow
{
    private void RenderTeamDevices() {}

    private void CheckFavoritePictures()
    {
        var first = new ImageSource();
        var updated = new ImageSource();
        var pending = new TaskCompletionSource<ImageSource?>();
        var decodes = 0;
        ProfilePictureImage.Decode = picture =>
        {
            decodes++;
            return picture == "pending" ? pending.Task :
                Task.FromResult<ImageSource?>(picture switch { "first" => first, "updated" => updated, _ => null });
        };
        void DirectoryWith(string? picture, string tenant = "test", string user = "me", string number = "123")
        {
            teamSnapshot = new TeamSnapshot { TenantId = tenant, SelfUserId = user,
                Members = [new() { Id = "other", Name = "Other", Number = number, Picture = picture }] };
            SetTeamRows([]); // The Team search can filter out every member.
        }

        teamSnapshot = null;
        favorites.Add(new("local", "Personal", "123"));
        favorites.Add(new("team:other-company:other", "Other company", "123"));
        RenderFavoriteRows();
        var favorite = favoriteRows[0];
        var notifications = 0;
        favorite.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(favorite.ProfilePicture)) notifications++; };
        foreach (var row in favoriteRows) TeamContainerContentChanging(new(), new(row));
        Check(favorite.ProfilePicture is null && favorite.Initials == "O", "Favorite falls back to initials before Team loads");
        DirectoryWith("first");
        Check(favorite.ProfilePicture == first && notifications == 1 && favoriteRows.Skip(1).All(f => f.ProfilePicture is null),
            "Late team picture updates only its scoped favorite, independent of Team search");
        TeamContainerContentChanging(new(), new(favorite));
        SetTeamRows([]);
        Check(decodes == 1, "Reusing a favorite or filtering Team does not decode its photo again");
        DirectoryWith("pending");
        Check(favorite.ProfilePicture is null, "Old favorite photo clears before a new decode completes");
        DirectoryWith("updated");
        pending.SetResult(first);
        Check(favorite.ProfilePicture == updated, "Stale team photo cannot replace a newer image");
        DirectoryWith("first", number: "999");
        Check(favorite.ProfilePicture is null, "Reassigned extension clears the photo");
        DirectoryWith("first", tenant: "foreign");
        Check(favorite.ProfilePicture is null, "Other tenant cannot supply a photo");
        DirectoryWith("first", user: "foreign");
        Check(favorite.ProfilePicture is null, "Other account cannot supply a photo");
        DirectoryWith("broken");
        Check(favorite.ProfilePicture is null && favorite.Initials == "O", "Invalid team picture keeps initials");
        DirectoryWith("first");
        RenderFavoriteRows();
        TeamContainerContentChanging(new(), new(favoriteRows[0]));
        var teamRow = new TeamListItem(teamSnapshot!.Members[0]);
        SetTeamRows([teamRow]);
        TeamContainerContentChanging(new(), new(teamRow));
        Check(favoriteRows[0].ProfilePicture == first && teamRow.ProfilePicture == first,
            "Favorites added after Team loads use the same picture as Team");
        teamSnapshot = null;
        SetTeamRows(null);
        Check(favoriteRows[0].ProfilePicture is null, "Removing the directory clears favorite pictures");
    }
}
