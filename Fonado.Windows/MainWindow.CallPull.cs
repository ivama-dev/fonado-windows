using Fonado.Windows.Accounts;
using Microsoft.UI.Xaml;

namespace Fonado.Windows;

public sealed partial class MainWindow
{
    private CancellationTokenSource? pullAttempt;
    private string? pendingPullId;
    private string? displayedPullId;
    // A later presence observation of the same call is not a new grant opportunity.
    // Keep only call IDs and retry deadlines in memory for this account/company.
    private readonly Dictionary<string, long> pullBlockedUntil = new(StringComparer.Ordinal);

    private bool PullBusy => callActionPending || operation is not null || modalOpen || audioDialogOpen || quitDialogOpen;

    private PresenceSnapshot? AvailableCallPull()
    {
        if (closed || closingWithEngine || previewMode || !account.SignedIn || !presenceForeground ||
            presenceLifetime is not { IsCancellationRequested: false } || presenceSession != account.SessionGeneration ||
            engine is null || !snapshot.Registered || snapshot.InCall || snapshot.Incoming)
            return null;
        var current = phonePresence?.Current;
        if (current?.CallPull is not { } offer || current.TenantId != activeTenant || current.SelfUserId != accountId)
            return null;
        if (offer.CallId != pendingPullId && pullBlockedUntil.TryGetValue(offer.CallId, out var deadline) &&
            Environment.TickCount64 < deadline) return null;
        return current;
    }

    private void RenderCallPull()
    {
        if (closed) { pullAttempt?.Cancel(); return; }
        var offer = AvailableCallPull()?.CallPull;
#if FONADO_DESIGN_PREVIEW
        if (previewMode && !snapshot.InCall) offer = phonePresence?.Current?.CallPull;
#endif
        if (pullAttempt is not null && (PullBusy || offer?.CallId != pendingPullId))
            pullAttempt.Cancel();
        displayedPullId = offer?.CallId;
        CallPullPanel.Visibility = offer is null ? Visibility.Collapsed : Visibility.Visible;
        CallPullButton.IsEnabled = offer is not null && pullAttempt is null && !PullBusy;
        if (offer is null) return;
        CallPullCaption.Text = offer.Caption;
        CallPullButton.Content = pendingPullId == offer.CallId ? "Übernehme …" : "Hier übernehmen";
    }

    private async void CallPullClicked(object sender, RoutedEventArgs e)
    {
#if FONADO_DESIGN_PREVIEW
        if (previewMode)
        {
            if (phonePresence?.Current?.CallPull is { } demo && displayedPullId == demo.CallId && !snapshot.InCall)
                UpdatePhone(new(false, true, false, false, "Übernahme · Designvorschau", demo.PeerNumber ?? "anonymous", Active: true));
            else RenderCallPull();
            return;
        }
#endif
        if (pullAttempt is not null || PullBusy || AvailableCallPull() is not { CallPull: { } offer } scope ||
            displayedPullId != offer.CallId || engine is not { } current || presenceLifetime is not { } lifetime)
        {
            if (!closed) RenderCallPull();
            return;
        }
        // Keep Answer and Decline usable throughout the request. The SIP worker
        // checks the token up to INVITE only. OutgoingInit may precede completion.
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(CallPullGrant.LifetimeSeconds));
        using var attempt = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token, timeout.Token);
        var session = account.SessionGeneration;
        var presence = phonePresence;
        bool SameScope() => !closed && !closingWithEngine && ReferenceEquals(engine, current) &&
            ReferenceEquals(presence, phonePresence) && activeTenant == scope.TenantId && accountId == scope.SelfUserId;
        PresenceSnapshot RequireCurrent()
        {
            attempt.Token.ThrowIfCancellationRequested();
            if (!SameScope() || session != account.SessionGeneration || !ReferenceEquals(lifetime, presenceLifetime) ||
                PullBusy || AvailableCallPull() is not { } latest || latest.CallPull?.CallId != offer.CallId)
                throw new OperationCanceledException();
            return latest;
        }
        pendingPullId = offer.CallId;
        pullAttempt = attempt;
        RenderCallPull();
        Notice.IsOpen = false;
        CallPullGrant? grant = null;
        var requested = false;
        try
        {
            StopMicrophoneMeter();
            StopSpeakerTest();
            await current.ValidateCallPullAudioAsync(attempt.Token);
            RequireCurrent();
            requested = true;
            pullBlockedUntil[offer.CallId] = long.MaxValue;
            grant = await account.RequestCallPullAsync(scope.TenantId, offer, attempt.Token);
            var latest = RequireCurrent();
            // The worker may still be queued when the current observation expires.
            var remaining = latest.ExpiresAt!.Value * 1000 - DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            if (remaining < 1) throw new OperationCanceledException();
            using var invite = CancellationTokenSource.CreateLinkedTokenSource(attempt.Token);
            invite.CancelAfter(TimeSpan.FromMilliseconds(remaining));
            await current.PullCallAsync(grant, invite.Token);
        }
        catch (AccountException ex) when (ex.SessionExpired)
        {
            if (SameScope() && !account.SignedIn) ResetSession();
            else if (SameScope() && session == account.SessionGeneration)
                ShowNotice("Die Freigabe für die Übernahme konnte nicht bestätigt werden. Bitte prüfe deine Anmeldung.");
        }
        catch (Exception ex)
        {
            if (!SameScope() || session != account.SessionGeneration || !account.SignedIn) return;
            if (requested && grant is null && (!attempt.IsCancellationRequested || timeout.IsCancellationRequested) &&
                ex is HttpRequestException or OperationCanceledException or AccountException { StatusCode: >= 500 or 408 or 429 })
            {
                // A lost response might still have issued a grant. Only a new
                // click on fresh presence after that grant's lifetime may retry.
                pullBlockedUntil[offer.CallId] = Environment.TickCount64 + CallPullGrant.LifetimeSeconds * 1000;
            }
            if (Notice.IsOpen) return;
            ShowNotice(ex switch
            {
                AccountException { StatusCode: 409 } => "Das Gespräch ist nicht mehr zur Übernahme verfügbar.",
                _ when snapshot.Incoming => "Übernahme abgebrochen. Der eingehende Anruf hat Vorrang.",
                _ when attempt.IsCancellationRequested || ex is OperationCanceledException =>
                    "Übernahme abgebrochen oder Zeit abgelaufen. Bitte prüfe das Gespräch auf deinem Smartphone.",
                _ when !requested => "Übernahme nicht gestartet. Prüfe, ob die Leitung frei ist und ob unter „Audio“ Mikrofon und Ausgabe verfügbar sind.",
                _ when grant is null => "Keine Freigabe für die Übernahme erhalten. Prüfe bitte die Verbindung und das Gespräch auf deinem Smartphone.",
                _ => "Übernahme nicht bestätigt. Prüfe das Gespräch auf deinem Smartphone und die gewählten Audiogeräte."
            });
        }
        finally
        {
            grant?.Discard();
            pendingPullId = null;
            pullAttempt = null;
            if (!closed) RenderCallPull();
        }
    }
}
