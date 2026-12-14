using System.Globalization;
using Fonado.Windows.Accounts;

namespace Fonado.Windows.Telephony;

public static class TransferDirectory
{
    public static TeamMember[] Search(TeamSnapshot? team, string tenant, string user, string query)
    {
        query = query.Trim();
        if (string.IsNullOrWhiteSpace(tenant) || string.IsNullOrWhiteSpace(user) ||
            team is null || team.TenantId != tenant || team.SelfUserId != user) return [];
        var compare = CultureInfo.CurrentCulture.CompareInfo;
        const CompareOptions options = CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace;
        var terms = query.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        var first = terms.FirstOrDefault();
        int Rank(TeamMember member) => first is null || member.Number == first ? 0 :
            member.Number!.StartsWith(first, StringComparison.Ordinal) || compare.IsPrefix(member.Name, first, options) ? 1 : 2;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var duplicate = new HashSet<string>(StringComparer.Ordinal);
        foreach (var member in team.Members)
            if (member.Callable && !seen.Add(member.Number!)) duplicate.Add(member.Number!);
        return team.Members.Where(m => m.Id != user && m.Callable && !duplicate.Contains(m.Number!) && terms.All(term =>
                m.Number!.StartsWith(term, StringComparison.Ordinal) || compare.IndexOf(m.Name, term, options) >= 0))
            .OrderBy(Rank)
            .ThenBy(m => m.Name, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(m => m.Number, StringComparer.Ordinal)
            .ThenBy(m => m.Id, StringComparer.Ordinal).ToArray();
    }

    public static string? Resolve(string text, TeamMember? selected, TeamSnapshot? team, string tenant, string user)
    {
        if (DialNumber.Normalize(text) is not { } number || string.IsNullOrWhiteSpace(user) ||
            string.IsNullOrWhiteSpace(tenant)) return null;
        if (team is null) return selected is null ? number : null;
        if (team.TenantId != tenant || team.SelfUserId != user) return null;
        var matches = team.Members.Where(m => m.Callable && m.Number == number).Take(2).ToArray();
        if (matches.Length > 1 || matches.Length == 1 && matches[0].Id == user) return null;
        // A directory refresh can remove a member or reassign their extension.
        if (selected is not null && (matches.Length != 1 || matches[0].Id != selected.Id ||
            selected.Number != number)) return null;
        return number;
    }

    public static PhonePresenceDisplay Status(TeamMember member, TeamPresenceState? source, string tenant, string user)
    {
        var current = source?.Current;
        if (current is null || current.TenantId != tenant || current.SelfUserId != user) return PhonePresenceDisplay.Unknown;
        return Status(member, current.Members.FirstOrDefault(m => m.UserId == member.Id)?.State);
    }

    // One lookup table per refresh, even when the unfiltered directory is open.
    internal static Func<TeamMember, PhonePresenceDisplay> StatusLookup(TeamPresenceState? source, string tenant, string user)
    {
        var current = source?.Current;
        if (current is null || current.TenantId != tenant || current.SelfUserId != user) return _ => PhonePresenceDisplay.Unknown;
        var states = current.Members.ToDictionary(m => m.UserId, m => m.State, StringComparer.Ordinal);
        return member => Status(member, states.GetValueOrDefault(member.Id));
    }

    private static PhonePresenceDisplay Status(TeamMember member, string? state)
    {
        if (state == "idle" && member.Availability is { State: not "available" } personal &&
            (personal.ValidUntil is null || personal.ValidUntil > DateTimeOffset.UtcNow.ToUnixTimeSeconds()) &&
            PersonalAvailability.States.TryGetValue(personal.State, out var label))
            return new(label, "", "#A95B00");
        // Only the line state belongs in the transfer picker, never the other party.
        return TeamPresenceResolver.LineStatus(state);
    }
}
