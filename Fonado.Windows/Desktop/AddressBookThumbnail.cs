namespace Fonado.Windows.Desktop;

/// <summary>Bounds an untrusted address-book thumbnail before native image decoding.</summary>
internal static class AddressBookThumbnail
{
    public const int MaximumEncodedCharacters = 16_000;
    public const int MaximumDecodedBytes = MaximumEncodedCharacters / 4 * 3;
    public const int PixelSize = 128;
    public const int MaximumTeamEncodedCharacters = 40_000;
    public const int MaximumTeamDecodedBytes = MaximumTeamEncodedCharacters / 4 * 3;
    public const int MaximumTeamPixelSize = 512;

    /// <summary>
    /// Returns only a bounded JPEG candidate with the contracted frame size.
    /// This header check does not replace the native decoder's content validation.
    /// </summary>
    public static byte[]? DecodeJpeg(string? encoded)
        => Decode(encoded, MaximumEncodedCharacters, MaximumDecodedBytes, teamPicture: false);

    // Team portraits have a separate, larger contract. Do not relax Odoo thumbnails.
    public static byte[]? DecodeTeamJpeg(string? encoded)
        => Decode(encoded, MaximumTeamEncodedCharacters, MaximumTeamDecodedBytes, teamPicture: true);

    private static byte[]? Decode(string? encoded, int encodedLimit, int decodedLimit, bool teamPicture)
    {
        if (string.IsNullOrEmpty(encoded) || encoded.Length > encodedLimit) return null;
        var buffer = new byte[decodedLimit];
        if (!Convert.TryFromBase64String(encoded, buffer, out var length) ||
            !HasBoundedFrame(buffer.AsSpan(0, length), decodedLimit, teamPicture)) return null;
        return buffer.AsSpan(0, length).ToArray();
    }

    internal static bool HasExpectedFrame(ReadOnlySpan<byte> jpeg)
        => HasBoundedFrame(jpeg, MaximumDecodedBytes, teamPicture: false);

    private static bool HasBoundedFrame(ReadOnlySpan<byte> jpeg, int decodedLimit, bool teamPicture)
    {
        if (jpeg.Length < 16 || jpeg.Length > decodedLimit ||
            jpeg[0] != 0xff || jpeg[1] != 0xd8 || jpeg[^2] != 0xff || jpeg[^1] != 0xd9) return false;

        var offset = 2;
        var frameComponents = 0;
        while (offset < jpeg.Length - 2)
        {
            if (jpeg[offset++] != 0xff) return false;
            while (offset < jpeg.Length && jpeg[offset] == 0xff) offset++;
            if (offset >= jpeg.Length) return false;
            var marker = jpeg[offset++];
            // Restart markers belong in entropy data, not in this header walk.
            if (marker is 0x00 or 0x01 or >= 0xd0 and <= 0xd9) return false;
            if (offset > jpeg.Length - 2) return false;
            var segmentLength = ReadBigEndian(jpeg, offset);
            if (segmentLength < 2 || segmentLength > jpeg.Length - offset) return false;
            var segmentEnd = offset + segmentLength;

            var isFrame = marker is >= 0xc0 and <= 0xcf && marker is not (0xc4 or 0xc8 or 0xcc);
            if (isFrame)
            {
                // Baseline, extended sequential and progressive DCT JPEG.
                if (marker is not (0xc0 or 0xc1 or 0xc2) || frameComponents != 0 || segmentLength < 8) return false;
                var height = ReadBigEndian(jpeg, offset + 3);
                var width = ReadBigEndian(jpeg, offset + 5);
                frameComponents = jpeg[offset + 7];
                var validDimensions = teamPicture ? width is > 0 and <= MaximumTeamPixelSize && height is > 0 and <= MaximumTeamPixelSize
                    : width == PixelSize && height == PixelSize;
                if (!validDimensions || jpeg[offset + 2] is not (8 or 12) ||
                    frameComponents is not (1 or 3 or 4) || segmentLength != 8 + 3 * frameComponents) return false;
            }
            else if (marker == 0xda)
            {
                if (frameComponents == 0 || segmentLength < 6) return false;
                var scanComponents = jpeg[offset + 2];
                return scanComponents > 0 && scanComponents <= frameComponents &&
                    segmentLength == 6 + 2 * scanComponents && segmentEnd < jpeg.Length - 2;
            }
            offset = segmentEnd;
        }
        return false;
    }

    private static int ReadBigEndian(ReadOnlySpan<byte> bytes, int offset) => (bytes[offset] << 8) | bytes[offset + 1];
}
