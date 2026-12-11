using Fonado.Windows.Desktop;

static void Check(bool condition, string message) { if (!condition) throw new Exception(message); }
static string Fixture(string name) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", name)).Trim();
static byte[] Decode(string value) => Convert.FromBase64String(value);
static int FrameOffset(byte[] bytes)
{
    for (var i = 0; i < bytes.Length - 1; i++)
        if (bytes[i] == 0xff && bytes[i + 1] is 0xc0 or 0xc1 or 0xc2) return i + 2;
    throw new Exception("Fixture has no JPEG frame");
}

Check(AddressBookThumbnail.DecodeJpeg(null) is null && AddressBookThumbnail.DecodeJpeg("") is null,
    "Missing photos must use initials.");
Check(AddressBookThumbnail.DecodeJpeg("   ") is null && AddressBookThumbnail.DecodeJpeg("not base64!") is null,
    "Invalid Base64 must be an ordinary missing photo.");
Check(AddressBookThumbnail.DecodeJpeg(new string('A', AddressBookThumbnail.MaximumEncodedCharacters + 1)) is null,
    "Reject encoded data above the API limit before allocating decoded image data.");
Check(AddressBookThumbnail.DecodeJpeg("https://example.invalid/avatar.jpg") is null,
    "The thumbnail reader must never treat an external URL as an image source.");
Check(AddressBookThumbnail.DecodeJpeg(Convert.ToBase64String([0x89, 0x50, 0x4e, 0x47, 0x0d, 0x0a, 0x1a, 0x0a])) is null,
    "The API promises JPEG, not arbitrary bitmap formats.");

foreach (var name in new[] { "demo-contact.jpg.base64", "demo-progressive.jpg.base64" })
{
    var encoded = Fixture(name);
    var bytes = Decode(encoded);
    Check(encoded.Length <= AddressBookThumbnail.MaximumEncodedCharacters &&
        AddressBookThumbnail.DecodeJpeg(encoded)?.SequenceEqual(bytes) == true,
        "A real 128x128 JPEG, including progressive encoding, must remain usable.");
    Check(AddressBookThumbnail.DecodeJpeg("data:image/jpeg;base64," + encoded) is null,
        "Only the bounded Base64 field is accepted, not a data URI.");

    var frame = FrameOffset(bytes);
    foreach (var (height, width) in new[] { (0, 128), (127, 128), (128, 127), (65535, 65535) })
    {
        var altered = bytes.ToArray();
        altered[frame + 3] = (byte)(height >> 8); altered[frame + 4] = (byte)height;
        altered[frame + 5] = (byte)(width >> 8); altered[frame + 6] = (byte)width;
        Check(AddressBookThumbnail.DecodeJpeg(Convert.ToBase64String(altered)) is null,
            "Wrong, dynamic or enormous JPEG dimensions must be rejected before native decoding.");
    }
    Check(AddressBookThumbnail.DecodeJpeg(Convert.ToBase64String(bytes[..^2])) is null,
        "A truncated JPEG must not reach the image decoder.");
    var badLength = bytes.ToArray(); badLength[frame] = 0; badLength[frame + 1] = 1;
    Check(AddressBookThumbnail.DecodeJpeg(Convert.ToBase64String(badLength)) is null,
        "Malformed segment lengths must not cause out-of-range reads or loops.");
}

// Every prefix of valid data is attacker-controlled truncation at a different
// marker/length/payload boundary. Only complete frames may pass the header gate.
var baseline = Decode(Fixture("demo-contact.jpg.base64"));
Check(AddressBookThumbnail.DecodeTeamJpeg(Fixture("demo-contact.jpg.base64"))?.SequenceEqual(baseline) == true &&
    AddressBookThumbnail.DecodeTeamJpeg(new string('A', AddressBookThumbnail.MaximumTeamEncodedCharacters + 1)) is null,
    "Team portraits must accept a valid inline JPEG and reject input beyond their separate 40000-character bound.");
var teamFrame = FrameOffset(baseline);
foreach (var (size, accepted) in new[] { (0, false), (256, true), (512, true), (513, false), (65535, false) })
{
    var changed = baseline.ToArray();
    changed[teamFrame + 3] = changed[teamFrame + 5] = (byte)(size >> 8);
    changed[teamFrame + 4] = changed[teamFrame + 6] = (byte)size;
    var encoded = Convert.ToBase64String(changed);
    Check((AddressBookThumbnail.DecodeTeamJpeg(encoded) is not null) == accepted && AddressBookThumbnail.DecodeJpeg(encoded) is null,
        "Team JPEG dimensions need their own bounded header gate without relaxing exact 128px Odoo thumbnails.");
}
Check(AddressBookThumbnail.DecodeTeamJpeg("https://example.invalid/avatar.jpg") is null &&
    AddressBookThumbnail.DecodeTeamJpeg(Convert.ToBase64String(baseline[..^2])) is null,
    "Team pictures must reject remote URLs and truncated JPEGs before native decoding.");
for (var length = 0; length < baseline.Length; length++)
    Check(AddressBookThumbnail.DecodeJpeg(Convert.ToBase64String(baseline.AsSpan(0, length))) is null,
        "Truncated input must fail safely at every byte boundary.");

var random = new Random(128);
for (var i = 0; i < 250; i++)
{
    var bytes = new byte[random.Next(0, AddressBookThumbnail.MaximumDecodedBytes + 1)];
    random.NextBytes(bytes);
    Check(AddressBookThumbnail.DecodeJpeg(Convert.ToBase64String(bytes)) is null,
        "Random malformed data must fail safely inside fixed memory limits.");
}

Console.WriteLine("PASS: address-book and separate team JPEG bounds, baseline/progressive fixtures, dimensions, truncation, invalid formats and malformed payloads.");
