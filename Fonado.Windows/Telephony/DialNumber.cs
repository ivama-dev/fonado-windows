namespace Fonado.Windows.Telephony;

public static class DialNumber
{
    public static string? Normalize(string? input)
    {
        if (input is not { Length: > 0 and <= 256 } || input.Any(char.IsControl)) return null;
        if (input.StartsWith("tel:", StringComparison.OrdinalIgnoreCase)) input = input[4..];
        input = System.Text.RegularExpressions.Regex.Replace(input.Trim(), @"^(\+43|0043)\s*\(0\)", "$1", System.Text.RegularExpressions.RegexOptions.CultureInvariant);
        var number = string.Concat(input.Where(c => c is not (' ' or '-' or '(' or ')' or '.' or '/' or '\u00a0' or '\u202f' or '\u2009')));
        return IsValid(number) ? number : null;
    }

    public static bool IsValid(string? number) => number != Accounts.CallPullGrant.Destination && HasValidFormat(number);

    // Legacy address books may contain a now-reserved service code. It must
    // never be dialed, but one such entry should not invalidate the entire file.
    internal static bool HasValidFormat(string? number) => number is { Length: > 0 and <= 64 } &&
        number.All(c => "0123456789+*#".Contains(c)) && number.Count(c => c == '+') <= 1 &&
        (!number.Contains('+') || number[0] == '+') && number.Any(char.IsAsciiDigit);
}
