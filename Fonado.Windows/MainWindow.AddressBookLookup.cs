using Fonado.Windows.Accounts;
using Fonado.Windows.Desktop;
using Fonado.Windows.Telephony;

namespace Fonado.Windows;

public sealed partial class MainWindow
{
    private readonly AddressBookLookupGate addressBookLookup = new();
    private CancellationTokenSource? addressBookLookupOperation;

    private AddressBookLookupCall CaptureAddressBookLookupCall()
    {
        var owner = addressBookOwner;
        var tenant = addressBookTenant;
        var enabled = AddressBookIncomingEnabled &&
            AddressBookContextIsCurrent(addressBookEpoch, owner, tenant) &&
            DialNumber.Normalize(snapshot.Peer) is not null;
        return new(addressBookEpoch, account.SessionGeneration, owner, tenant, snapshot.CallId,
            snapshot.Peer, snapshot.InCall, snapshot.Incoming, enabled, LocalContactNames(snapshot.Peer).Length);
    }

    private void CancelAddressBookLookup()
    {
        var current = addressBookLookupOperation;
        addressBookLookupOperation = null;
        current?.Cancel();
        // The asynchronous owner disposes the source after WaitAsync has ended.
    }

    private void ResetAddressBookLookup()
    {
        CancelAddressBookLookup();
        addressBookLookup.Reset();
        if (!closed && CallPeer is not null) RefreshPeerDisplay();
    }

    private void UpdateAddressBookLookup()
    {
        var current = CaptureAddressBookLookupCall();
        var generation = addressBookLookup.Generation;
        var hadName = addressBookLookup.ResolvedName is not null;
        addressBookLookup.Update(current);
        if (generation != addressBookLookup.Generation) CancelAddressBookLookup();
        if (hadName && addressBookLookup.ResolvedName is null && !closed) RefreshPeerDisplay();
        if (addressBookLookup.TryBegin(current, out var ticket)) _ = ResolveAddressBookPeerAsync(ticket);
    }

    private string? AddressBookCallerName(string number)
    {
        if (number != snapshot.Peer) return null;
        return addressBookLookup.NameFor(CaptureAddressBookLookupCall());
    }

    private async Task ResolveAddressBookPeerAsync(AddressBookLookupTicket ticket)
    {
        if (CurrentAddressBookNameScope is not { } scope || addressBookNames is not { } resolver) return;
        using var pending = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        addressBookLookupOperation = pending;
        var ct = pending.Token;
        try
        {
            // A cancellation-ignoring response cannot hold the display open or
            // resurrect a name after timeout, account, company or call change.
            var request = resolver.ResolveAsync(scope, ticket.Call.Peer, ct, priority: true);
            var next = await request.WaitAsync(ct);
            if (ct.IsCancellationRequested || !ReferenceEquals(pending, addressBookLookupOperation)) return;
            if (addressBookLookup.TryApply(ticket, CaptureAddressBookLookupCall(), scope.Tenant,
                next)) RefreshPeerDisplay();
        }
        catch (OperationCanceledException) { }
        catch (AccountException ex) when (ex.SessionExpired)
        {
            if (!closed && !ct.IsCancellationRequested && ReferenceEquals(pending, addressBookLookupOperation) &&
                ticket.Call.Epoch == addressBookEpoch && ticket.Call.Owner == accountId &&
                ticket.Call.Tenant == activeTenant && !account.SignedIn) ResetSession();
        }
        catch { /* Optional caller lookup never replaces the current call display with an error. */ }
        finally
        {
            if (ReferenceEquals(pending, addressBookLookupOperation)) addressBookLookupOperation = null;
        }
    }
}
