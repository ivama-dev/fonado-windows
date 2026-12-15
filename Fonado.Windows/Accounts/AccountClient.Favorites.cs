using Fonado.Windows.Telephony;

namespace Fonado.Windows.Accounts;

public sealed partial class AccountClient
{
    // Use the same compact UTF-8 representation for the size check and the wire.
    private static System.Text.Json.JsonSerializerOptions FavoritesJson => CloudFavoriteLibrary.WireJson;
    public Task<CloudFavoriteSnapshot> ReadFavoritesAsync(CancellationToken ct)
        => RequestAsync<CloudFavoriteSnapshot>("cloud/favorites", null, ct);
    public async Task<CloudFavoriteSnapshot> WriteFavoritesAsync(long revision, CloudFavoriteLibrary library, CancellationToken ct)
    {
        library.Validate();
        try { return await RequestAsync<CloudFavoriteSnapshot>("cloud/favorites", new { expected_revision = revision, library }, ct); }
        catch (AccountException ex) when (ex.StatusCode == 409) { throw new FavoriteSyncConflict(); }
    }
}
