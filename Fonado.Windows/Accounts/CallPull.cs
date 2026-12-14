namespace Fonado.Windows.Accounts;

public sealed class CallPullOffer
{
    public string CallId { get; init; } = "";
    public string Platform { get; init; } = "";
    public string? PeerNumber { get; init; }

    internal static bool IsId(string? value) => value is { Length: 32 } && value.All(char.IsAsciiHexDigitLower);
    internal static bool IsPeer(string? value)
    {
        if (value is null) return true;
        var digits = value.StartsWith('+') ? value[1..] : value;
        return digits.Length is >= 1 and <= 32 && digits.All(char.IsAsciiDigit);
    }

    internal bool IsValid => IsId(CallId) && Platform is "ios" or "android" or "mobile" && IsPeer(PeerNumber);
    internal string Caption => Platform switch
    {
        "ios" => "Gespräch am iPhone",
        "android" => "Gespräch am Android-Gerät",
        _ => "Gespräch am Smartphone"
    };
}

// Keep the one-time credential out of records, serialization and call history.
internal sealed class CallPullGrant
{
    internal const string Destination = "*89";
    internal const int LifetimeSeconds = 15;
    private string? token;
    private long requestedAt = Environment.TickCount64;
    public string? PullToken { init => token = value; }
    public string? PeerNumber { get; init; }
    public int ExpiresIn { get; init; }
    // Include the network round trip and time in the SIP worker queue in the budget.
    // The local wall clock can change while the grant is in flight.
    internal void LimitToRequest(long startedAt) => requestedAt = Math.Min(requestedAt, startedAt);
    internal bool IsValid => ExpiresIn == LifetimeSeconds &&
        Environment.TickCount64 - requestedAt < LifetimeSeconds * 1000 &&
        CallPullOffer.IsId(Volatile.Read(ref token)) && CallPullOffer.IsPeer(PeerNumber);

    internal void Discard() => Interlocked.Exchange(ref token, null);

    internal string TakeToken()
    {
        if (!IsValid || Interlocked.Exchange(ref token, null) is not { } value)
            throw new InvalidOperationException();
        return value;
    }
}
