using System.Runtime.InteropServices;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;

namespace Fonado.Windows.Desktop;

internal static class ProfilePictureImage
{
    /// <summary>
    /// Call on the XAML UI thread. The caller must recheck its account, company
    /// and request lifetime before assigning the asynchronously returned image.
    /// Invalid thumbnails leave PersonPicture free to display its initials.
    /// </summary>
    public static Task<ImageSource?> FromBase64JpegAsync(string? base64, CancellationToken ct)
        => FromJpegAsync(base64, teamPicture: false, ct);

    public static Task<ImageSource?> FromTeamPictureAsync(string? base64, CancellationToken ct)
        => FromJpegAsync(base64, teamPicture: true, ct);

    private static async Task<ImageSource?> FromJpegAsync(string? base64, bool teamPicture, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var dispatcher = DispatcherQueue.GetForCurrentThread();
        if (dispatcher is null || !dispatcher.HasThreadAccess) return null;
        var bytes = teamPicture ? AddressBookThumbnail.DecodeTeamJpeg(base64) : AddressBookThumbnail.DecodeJpeg(base64);
        if (bytes is null) return null;
        ct.ThrowIfCancellationRequested();

        try
        {
            using var stream = new InMemoryRandomAccessStream();
            using (var writer = new DataWriter(stream))
            {
                writer.WriteBytes(bytes);
                await writer.StoreAsync().AsTask(ct);
                writer.DetachStream();
            }
            ct.ThrowIfCancellationRequested();
            stream.Seek(0);
            // Select JPEG explicitly; metadata inspection precedes pixel decode.
            var decoder = await BitmapDecoder.CreateAsync(BitmapDecoder.JpegDecoderId, stream).AsTask(ct);
            ct.ThrowIfCancellationRequested();
            var validDimensions = teamPicture ? decoder.PixelWidth is > 0 and <= AddressBookThumbnail.MaximumTeamPixelSize &&
                decoder.PixelHeight is > 0 and <= AddressBookThumbnail.MaximumTeamPixelSize
                : decoder.PixelWidth == AddressBookThumbnail.PixelSize && decoder.PixelHeight == AddressBookThumbnail.PixelSize;
            if (!validDimensions ||
                decoder.FrameCount != 1 || !dispatcher.HasThreadAccess) return null;

            stream.Seek(0);
            var image = new BitmapImage
            {
                DecodePixelWidth = AddressBookThumbnail.PixelSize,
                DecodePixelHeight = AddressBookThumbnail.PixelSize
            };
            await image.SetSourceAsync(stream).AsTask(ct);
            ct.ThrowIfCancellationRequested();
            return dispatcher.HasThreadAccess ? image : null;
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) when (ex is COMException or ArgumentException or IOException or NotSupportedException)
        {
            return null;
        }
    }
}
