using Fonado.Windows.Accounts;
using System.Globalization;

namespace Fonado.Windows.Telephony;

// Kept in memory only. Expiry is independent of a slow or stalled HTTP request.
public sealed class TeamPresenceState(string tenant, string user, TimeProvider? clock = null)
{
    private readonly TimeProvider time = clock ?? TimeProvider.System;
    private PresenceSnapshot? snapshot;
    private double? newestObserved;
    private long receivedAt;
    // Both endpoints can advance the directory. Losing live telephone
    // status must never make an obsolete extension assignment usable again.
    internal int MinimumTeamRevision { get; private set; }
    internal bool TryAcceptDirectory(TeamSnapshot team)
    {
        if (team.TenantId != tenant || team.SelfUserId != user ||
            team.Revision <= 0 || team.Revision < MinimumTeamRevision) return false;
        MinimumTeamRevision = team.Revision;
        return true;
    }
    public PresenceSnapshot? Current { get { Expire(); return snapshot; } }
    public bool TryApply(PresenceSnapshot next)
    {
        next.Validate(tenant, user);
        // The team revision and the collector's observation time are independent.
        MinimumTeamRevision = Math.Max(MinimumTeamRevision, next.TeamRevision.GetValueOrDefault());
        if (!next.CollectorAvailable) { Clear(); return true; }
        if (newestObserved is { } last && next.ObservedAt < last) return false;
        var now = time.GetUtcNow().ToUnixTimeMilliseconds() / 1000d;
        if (next.ObservedAt > now + 5) { Clear(); return true; }
        newestObserved = next.ObservedAt;
        receivedAt = time.GetTimestamp();
        snapshot = next.ExpiresAt <= now ? null : next;
        return true;
    }
    public bool Expire()
    {
        if (snapshot is null || (snapshot.ExpiresAt > time.GetUtcNow().ToUnixTimeMilliseconds() / 1000d &&
            time.GetElapsedTime(receivedAt).TotalSeconds < 15)) return false;
        Clear(); return true;
    }
    public void Clear() => snapshot = null; // Keep the watermark until the account/company context changes.
}

public sealed record PhonePresenceDisplay(string Text, string Detail, string Color)
{
    public static readonly PhonePresenceDisplay Unknown = new("Telefonstatus unbekannt", "", "#777386");
}

// A standalone phone has its own PBX registration, independent of anyone's call state.
public sealed record TeamDeviceRow(string Name, string Extension, PhonePresenceDisplay Status)
{
    private static readonly PhonePresenceDisplay Unknown = new("Status unbekannt", "", "#777386");
    // Bound a missed or stalled 15-second refresh to the PBX registration window.
    internal static TimeSpan Lifetime(double? observedAt, DateTimeOffset now)
    {
        var age = observedAt is { } stamp ? now.ToUnixTimeMilliseconds() / 1000d - stamp : 0;
        return age is >= -5 and < 20 ? TimeSpan.FromSeconds(20 - Math.Max(0, age)) : TimeSpan.Zero;
    }

    private static PhonePresenceDisplay Registration(StandaloneDevice device, bool fresh)
    {
        if (device.Enabled == false) return new("Deaktiviert", "", "#777386");
        if (!fresh || device.Enabled != true || device.RegistrationCurrent == false) return Unknown;
        bool? registered = device.Registered ?? (device.TechnicalStatus switch
        {
            "registered" => true, "unregistered" => false, _ => (bool?)null
        });
        return registered switch
        {
            true => new("Erreichbar", "", "#16813D"),
            false => new("Nicht erreichbar", "", "#C42B1C"),
            _ => Unknown
        };
    }

    public static TeamDeviceRow[] Rows(AvailabilitySnapshot? snapshot, string tenant, string user, string query, bool fresh)
    {
        if (snapshot is null || snapshot.TenantId != tenant || snapshot.UserId != user || snapshot.SelfUserId != user ||
            string.IsNullOrEmpty(tenant) || string.IsNullOrEmpty(user)) return [];
        var terms = query.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        const CompareOptions options = CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace;
        return snapshot.StandaloneDevices.Select(d => new TeamDeviceRow(d.Name,
                TeamMember.IsExtension(d.Number) ? $"DW {d.Number}" : "Keine DW", Registration(d, fresh)))
            .Where(d => terms.All(word => CultureInfo.CurrentCulture.CompareInfo.IndexOf(d.Name, word, options) >= 0 ||
                d.Extension.Contains(word, StringComparison.OrdinalIgnoreCase)))
            .OrderBy(d => d.Name, StringComparer.CurrentCultureIgnoreCase).ToArray();
    }
}

public static class TeamPresenceResolver
{
    // A disclosed extension identifies a person only within the active directory.
    // Two assignments must stay numeric even if both users share a display name.
    internal static string? ExtensionName(string number, TeamSnapshot? team, string tenant, string user)
    {
        if (!TeamMember.IsExtension(number) || team is null || team.TenantId != tenant || team.SelfUserId != user ||
            string.IsNullOrEmpty(tenant) || string.IsNullOrEmpty(user)) return null;
        var matches = team.Members.Where(m => m.Number == number).Take(2).ToArray();
        return matches.Length switch
        {
            0 => null,
            1 => AddressBookLookupNumber.ValidName(matches[0].Name) ?? number,
            _ => number
        };
    }

    public static string FavoriteId(string tenant, string user) => $"team:{tenant}:{user}";
    // The library is personal. A team extension is only meaningful in its original
    // company and must still belong to that team member before it is used.
    public static bool IsCurrentFavorite(Favorite favorite, TeamSnapshot? team, string tenant, string user) =>
        !favorite.Id.StartsWith("team:", StringComparison.Ordinal) ||
        FavoriteMember(favorite, team, tenant, user) is not null;
    public static string FavoriteKey(string number) => NumberKey(number) ?? DialNumber.Normalize(number) ?? number;
    public static Favorite AddressBookFavorite(AddressBookContact contact, AddressBookPhone phone)
    {
        var number = DialNumber.Normalize(phone.Value) ?? throw new InvalidDataException("Ungültige Rufnummer.");
        // Apple uses the original phone spelling in the ID, including any spaces.
        var id = $"ldap:{contact.Id}:{phone.Value}";
        if (id.EnumerateRunes().Count() > 256 || id.Any(char.IsControl)) id = Guid.NewGuid().ToString();
        var role = contact.Company.Trim();
        if (role.Length == 0 || role.EnumerateRunes().Count() > 128 || role.Any(char.IsControl)) role = "Adressbuch";
        return new Favorite(id, contact.DisplayName.Trim(), number, Role: role)
            { OriginalNumber = phone.Value.EnumerateRunes().Count() <= 128 ? phone.Value : null };
    }
    public static TeamMember? FavoriteMember(Favorite favorite, TeamSnapshot? team, string tenant, string user)
    {
        if (team is null || team.TenantId != tenant || team.SelfUserId != user) return null;
        if (favorite.Id.StartsWith("team:", StringComparison.Ordinal))
            return team.Members.SingleOrDefault(m => FavoriteId(tenant, m.Id) == favorite.Id && m.Callable && m.Number == favorite.Number);
        // Legacy/local favorites correlate only with an unambiguous, exact internal extension.
        var matches = team.Members.Where(m => m.Callable && m.Number == favorite.Number).Take(2).ToArray();
        return matches.Length == 1 ? matches[0] : null;
    }

    public static PhonePresenceDisplay Display(string memberId, PresenceSnapshot? presence, TeamSnapshot? team,
        IEnumerable<ContactRow> contacts, IEnumerable<Favorite> favorites, bool showDetails = true,
        Func<string, string?>? companyName = null)
    {
        var member = presence?.Members.SingleOrDefault(m => m.UserId == memberId);
        if (member is null) return PhonePresenceDisplay.Unknown;
        var detail = "";
        if (showDetails && member.State == "busy")
        {
            if (member.CallCount > 1) detail = $"{member.CallCount} Gespräche";
            else if (member.CallCount == 1 && member.PeerNumber is { } number)
            {
                string? name = null;
                if (team?.TenantId == presence!.TenantId && team.SelfUserId == presence.SelfUserId)
                    name = member.PeerUserId is { } id ? team.Members.SingleOrDefault(m => m.Id == id)?.Name
                        : ExtensionName(number, team, presence.TenantId, presence.SelfUserId);
                if (name is null && NumberKey(number) is { } key)
                {
                    var names = contacts.Where(c => NumberKey(c.Number) == key).Select(c => c.Name)
                        .Concat(favorites.Where(f => (!f.Id.StartsWith("team:", StringComparison.Ordinal) ||
                            FavoriteMember(f, team, presence!.TenantId, presence.SelfUserId) is not null) && NumberKey(f.Number) == key).Select(f => f.Name))
                        .Select(AddressBookLookupNumber.ValidName)
                        .Where(n => n is not null && NumberKey(n) != key).Distinct(StringComparer.CurrentCultureIgnoreCase).Take(2).ToArray();
                    if (names.Length == 1) name = names[0];
                    // A conflicting personal match must stay numeric. Internal peers
                    // belong to the team directory, even while it is being refreshed.
                    else if (names.Length == 0 && member.PeerUserId is null && companyName is not null &&
                        AddressBookLookupNumber.TryNormalize(number, out _, out _))
                        name = AddressBookLookupNumber.ValidName(companyName(key));
                }
                detail = "Mit " + (name ?? number);
            }
        }
        return LineStatus(member.State, detail);
    }

    internal static PhonePresenceDisplay LineStatus(string? state, string detail = "") =>
        state switch
        {
            "idle" => new("Frei", "", "#16813D"),
            "busy" => new("Telefoniert", detail, "#C42B1C"),
            "ringing" => new("Klingelt", "", "#A95B00"),
            "dialing" => new("Ruft an", "", "#A95B00"),
            _ => PhonePresenceDisplay.Unknown
        };

    // AT dial region; short extensions remain exact. Never compare number suffixes.
    public static string? NumberKey(string raw)
    {
        var number = DialNumber.Normalize(raw);
        if (number is null || number.Any(c => !char.IsAsciiDigit(c) && c != '+')) return null;
        if (number.Length <= 6) return number;
        if (number.StartsWith("00", StringComparison.Ordinal)) return "+" + number[2..];
        if (number[0] == '0') return "+43" + number[1..];
        return number;
    }
}
