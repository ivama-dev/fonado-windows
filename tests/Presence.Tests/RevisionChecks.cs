using Fonado.Windows.Accounts;
using Fonado.Windows.Telephony;

internal static class RevisionChecks
{
    public static void Run()
    {
        static void Check(bool success, string reason)
        {
            if (!success) throw new Exception(reason);
        }

        var clock = new TestClock();
        var state = new TeamPresenceState("company", "self", clock);
        TeamSnapshot Team(int revision, string tenant = "company", string user = "self") =>
            new() { TenantId = tenant, SelfUserId = user, Revision = revision };
        PresenceSnapshot Phone(int? revision, int offset = 0) => new()
        {
            SchemaVersion = 1, TenantId = "company", SelfUserId = "self", TeamRevision = revision,
            CollectorAvailable = true, ObservedAt = clock.GetUtcNow().ToUnixTimeSeconds() + offset,
            ExpiresAt = clock.GetUtcNow().ToUnixTimeSeconds() + offset + 15
        };

        var delayedInitialRead = Team(2);
        Check(state.TryApply(Phone(3)) && !state.TryAcceptDirectory(delayedInitialRead),
            "Initial slow read restored outdated extensions");
        Check(state.TryAcceptDirectory(Team(3)) && state.TryAcceptDirectory(Team(5)) &&
            !state.TryAcceptDirectory(Team(4)), "A late team refresh replaced newer assignments");
        Check(state.TryApply(Phone(null)) && state.TryApply(Phone(2)) && state.MinimumTeamRevision == 5,
            "Missing or older team revision lowered the minimum");
        Check(!state.TryApply(Phone(6, -1)) && state.MinimumTeamRevision == 6 &&
            !state.TryAcceptDirectory(Team(5)), "Observation timestamp masked an independent directory change");
        clock.Advance(16);
        Check(state.Current is null && !state.TryAcceptDirectory(Team(5)), "Expiry resurrected obsolete extensions");
        var unavailable = Phone(7);
        unavailable.CollectorAvailable = false;
        Check(state.TryApply(unavailable) && state.Current is null && state.MinimumTeamRevision == 7,
            "Unavailable collector masked a team change");
        state.Clear();
        Check(!state.TryAcceptDirectory(Team(8, "foreign")) && !state.TryAcceptDirectory(Team(8, user: "other")) &&
            state.MinimumTeamRevision == 7 && state.TryAcceptDirectory(Team(7)), "Directory crossed identity or suspension");
        var wrong = Phone(9);
        wrong.TenantId = "foreign";
        try { state.TryApply(wrong); throw new Exception("Foreign presence accepted"); }
        catch (AccountException) { }
        Check(state.MinimumTeamRevision == 7 && new TeamPresenceState("foreign", "self", clock)
            .TryAcceptDirectory(Team(1, "foreign")), "Revision leaked between company scopes");
        Console.WriteLine("PASS: delayed team reads, independent presence and team revisions, expiry and scope changes.");
    }
}
