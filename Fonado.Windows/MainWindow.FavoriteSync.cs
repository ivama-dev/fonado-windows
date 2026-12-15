using Fonado.Windows.Accounts;
using Fonado.Windows.Telephony;
using Microsoft.UI.Dispatching;

namespace Fonado.Windows;

public sealed partial class MainWindow
{
    private CloudFavoriteCache? cloudFavorites;
    private CloudFavoriteSync? favoriteSync;
    private CloudFavoriteLibrary? presentedFavorites;
    private CancellationTokenSource? favoriteLifetime;
    private DispatcherQueueTimer? favoriteTimer;

    private void InitializeFavoriteSync()
    {
        favoriteTimer = DispatcherQueue.CreateTimer(); favoriteTimer.Interval = TimeSpan.FromSeconds(5);
        favoriteTimer.Tick += async (_, _) =>
        {
            // A hidden tray app only needs to retry outstanding edits. Pull on reopening.
            if (cloudFavorites?.State.Dirty == true || quickAccess?.AppWindow.IsVisible == true ||
                (AppWindow.IsVisible && AppWindow.Presenter is not Microsoft.UI.Windowing.OverlappedPresenter
                    { State: Microsoft.UI.Windowing.OverlappedPresenterState.Minimized }))
                await SyncFavoritesAsync();
        };
        Activated += async (_, e) => { if (e.WindowActivationState != Microsoft.UI.Xaml.WindowActivationState.Deactivated) await SyncFavoritesAsync(); };
    }
    private void StartFavoriteSync(FavoritesStore store, string source)
    {
        StopFavoriteSync();
        var owner = accountId;
        var cache = new CloudFavoriteCache(UserDataDirectory, owner); cache.Load();
        // A bad or oversized legacy file must not replace the account library.
        // Do not reopen an imported file, even if a later Windows version changed it.
        if (cache.State.ImportedSources?.Contains(source) != true)
        {
            try { FavoriteCloudBridge.ImportOnce(cache, store.LoadLibrary(), source); }
            catch (Exception ex) when (ex is IOException or InvalidDataException or System.Text.Json.JsonException or UnauthorizedAccessException)
            {
                ShowNotice("Die bisherigen PC-Favoriten konnten nicht übernommen werden. Die lokale Datei bleibt erhalten. Angezeigt werden deine Kontofavoriten.", Microsoft.UI.Xaml.Controls.InfoBarSeverity.Warning);
            }
        }
        cloudFavorites = cache; favoriteLifetime = new();
        favoriteSync = new CloudFavoriteSync(cache, account.ReadFavoritesAsync, account.WriteFavoritesAsync);
        favoriteSync.Updated += status =>
        {
            if (closed || owner != accountId || !ReferenceEquals(cache, cloudFavorites)) return;
            FavoriteSyncStatus.Text = status;
        };
        ApplyCloudFavorites(); FavoriteSyncStatus.Text = "Favoriten werden automatisch synchronisiert …";
        favoriteTimer?.Start(); _ = SyncFavoritesAsync();
    }
    private void StopFavoriteSync()
    {
        favoriteLifetime?.Cancel(); favoriteLifetime?.Dispose(); favoriteLifetime = null;
        favoriteTimer?.Stop(); cloudFavorites = null; favoriteSync = null; presentedFavorites = null;
        draggedFavorite = null; draggedFavoriteGroup = null; favoriteGroupDragStore = null;
        if (FavoriteSyncStatus is not null) FavoriteSyncStatus.Text = "Favoriten gehören zu deinem Fonado-Konto.";
    }
    private void ApplyCloudFavorites()
    {
        if (cloudFavorites is null || cloudFavorites.State.Owner != accountId) return;
        var library = cloudFavorites.State.Library;
        if (library.Same(presentedFavorites)) return;
        FavoriteLibrary local;
        try { local = FavoriteCloudBridge.ToLocal(library); }
        catch (InvalidDataException)
        {
            FavoriteSyncStatus.Text = "Die Kontofavoriten konnten nicht vollständig geladen werden. Die bisherige Liste bleibt erhalten.";
            return;
        }
        favorites.Clear(); foreach (var favorite in local.Favorites) favorites.Add(favorite);
        favoriteGroups.Clear(); favoriteGroups.AddRange(local.Groups); presentedFavorites = library;
        RenderFavoriteRows(); UpdateContactFavorites(); RefreshPeerDisplay();
        if (quickAccess?.AppWindow.IsVisible == true) quickAccess.RefreshSearch();
    }
    private async Task SyncFavoritesAsync(bool afterEdit = false)
    {
        if (previewMode || closed || closingWithEngine || !account.SignedIn || favoriteSync is null || favoriteLifetime is null ||
            (!afterEdit && modalOpen) || draggedFavoriteGroup is not null || draggedFavorite is not null ||
            cloudFavorites?.State.Owner != accountId) return;
        var worker = favoriteSync; var lifetime = favoriteLifetime;
        try { await worker.RefreshAsync(lifetime.Token); }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
        catch (AccountException ex) when (ex.SessionExpired)
        { if (!closed && ReferenceEquals(worker, favoriteSync) && !account.SignedIn) ResetSession(); }
        catch (AccountException ex) when (ex.StatusCode is 404 or 405)
        {
            if (!closed && ReferenceEquals(worker, favoriteSync))
                FavoriteSyncStatus.Text = "Der Dienst für den Favoritenabgleich ist noch nicht verfügbar. Änderungen bleiben auf diesem PC.";
        }
        catch (InvalidDataException)
        {
            if (!closed && ReferenceEquals(worker, favoriteSync))
                FavoriteSyncStatus.Text = "Abgleich nicht möglich. Bitte prüfe die Einträge. Maximal 500 Favoriten, 50 Gruppen und 60 kB insgesamt.";
        }
        catch
        {
            if (!closed && ReferenceEquals(worker, favoriteSync))
                FavoriteSyncStatus.Text = "Abgleich ausstehend · Fonado versucht es automatisch erneut";
        }
        // A GET may have merged new phone contacts before the subsequent POST failed.
        if (!closed && ReferenceEquals(worker, favoriteSync) && !modalOpen && draggedFavoriteGroup is null && draggedFavorite is null)
            ApplyCloudFavorites();
    }
}
