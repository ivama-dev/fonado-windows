using Fonado.Windows.Accounts;
using Fonado.Windows.Telephony;
using Microsoft.UI.Xaml;

namespace Fonado.Windows;

public sealed partial class MainWindow
{
    private CancellationTokenSource? callDirectoryRequest;

    // The presence timer is suspended in the tray. Resolve an internal call
    // independently, once per change of dialog or connected line.
    private async Task RefreshCallDirectoryAsync(SipSnapshot previous)
    {
        var call = snapshot;
        if (previous.InCall == call.InCall && previous.CallId == call.CallId &&
            previous.Peer == call.Peer && previous.OriginalPeer == call.OriginalPeer) return;
        callDirectoryRequest?.Cancel();
        callDirectoryRequest = null;
        if (previewMode || !call.InCall || call.CallId.Length == 0 ||
            phonePresence is not { } state || !CurrentDirectoryScope(state)) return;

        var tenant = activeTenant; var user = accountId;
        bool NeedsDirectory(string number) => TeamMember.IsExtension(number) &&
            (presenceLifetime is null || TeamPresenceResolver.ExtensionName(number, teamSnapshot, tenant, user) is null);
        if (!NeedsDirectory(call.Peer) && !(call.Consulting && NeedsDirectory(call.OriginalPeer))) return;

        using var request = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        callDirectoryRequest = request;
        try
        {
            var fresh = await account.GetTeamAsync(tenant, user, request.Token);
            if (request.IsCancellationRequested || !ReferenceEquals(callDirectoryRequest, request) ||
                !snapshot.InCall || snapshot.CallId != call.CallId || snapshot.Peer != call.Peer ||
                snapshot.OriginalPeer != call.OriginalPeer) return;
            TryApplyDirectory(state, fresh);
        }
        catch (AccountException ex) when (ex.SessionExpired)
        {
            if (!closed && ReferenceEquals(state, phonePresence) && !account.SignedIn) ResetSession();
        }
        catch (Exception ex) when (ex is OperationCanceledException or AccountException or HttpRequestException
            or IOException or UnauthorizedAccessException or System.Security.Cryptography.CryptographicException)
        {
            // The phone remains usable with the number already displayed.
        }
        finally { if (ReferenceEquals(callDirectoryRequest, request)) callDirectoryRequest = null; }
    }

    private string[] LocalContactNames(string number, bool includeTeam = true)
    {
        var normalized = ContactRow.NormalizeNumber(number);
        if (normalized is null) return [];
        static string MatchKey(string? value) => AddressBookLookupNumber.TryNormalize(value, out var key, out _) ? key : DialNumber.Normalize(value) ?? value ?? "";
        var matchKey = MatchKey(normalized);
        return favorites.Where(f => MatchKey(f.Number) == matchKey && FavoriteInCurrentDirectory(f)).Select(f => f.Name)
            .Concat(contacts.Concat(outlookContacts).Where(c => MatchKey(c.Number) == matchKey).Select(c => c.Name))
            .Concat(includeTeam && teamSnapshot is { } team && team.TenantId == activeTenant && team.SelfUserId == accountId
                ? team.Members.Where(m => MatchKey(m.Number) == matchKey).Select(m => m.Name) : [])
            .Where(name => !string.IsNullOrWhiteSpace(name)).Distinct(StringComparer.CurrentCultureIgnoreCase).ToArray();
    }
    private string ContactName(string number)
    {
        if (number == "anonymous") return "Anonym";
        // A personal alias must not hide a colleague's current team name.
        if (TeamPresenceResolver.ExtensionName(number, teamSnapshot, activeTenant, accountId) is { } name) return name;
        var local = LocalContactNames(number, includeTeam: false);
        return local.Length == 1 ? local[0] : local.Length == 0 ? AddressBookCallerName(number) ?? number : number;
    }
    private SipSnapshot DisplaySnapshot
    {
        get
        {
            var peer = ContactName(snapshot.Peer);
            return snapshot with { Peer = peer, OriginalPeer = snapshot.OriginalPeer == snapshot.Peer ? peer : ContactName(snapshot.OriginalPeer) };
        }
    }
    private void RefreshPeerDisplay()
    {
        var display = DisplaySnapshot;
        CallPeer.Text = display.Peer;
        CallPeerNumber.Text = CallPeer.Text == snapshot.Peer || snapshot.Peer == "anonymous" ? "" : snapshot.Peer;
        CallPeerNumber.Visibility = CallPeerNumber.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        OriginalCallLabel.Text = "Gehalten: " + display.OriginalPeer;
        UpdateShellStatus(); miniCall?.Update(display, callActionPending);
    }
}
