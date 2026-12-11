namespace Fonado.Windows.Desktop;

// This is an in-memory call identity, never an address-book or caller cache.
// Incoming starts a lookup; answering that same call may keep its late result.
internal readonly record struct AddressBookLookupCall(long Epoch, int Session, string Owner,
    string Tenant, string CallId, string Peer, bool InCall, bool Incoming, bool Enabled,
    int LocalNameCount)
{
    public bool CanRetain => Enabled && InCall && LocalNameCount == 0 &&
        !string.IsNullOrWhiteSpace(Owner) && !string.IsNullOrWhiteSpace(Tenant) &&
        !string.IsNullOrWhiteSpace(CallId) && !string.IsNullOrWhiteSpace(Peer);

    public bool SameCall(AddressBookLookupCall other) => Epoch == other.Epoch && Session == other.Session &&
        Owner == other.Owner && Tenant == other.Tenant && CallId == other.CallId && Peer == other.Peer;
}

internal readonly record struct AddressBookLookupTicket(long Generation, AddressBookLookupCall Call);

internal sealed class AddressBookLookupGate
{
    private AddressBookLookupCall? observed;
    private AddressBookLookupTicket? attempted;
    private string? resolvedName;
    public long Generation { get; private set; }
    public string? ResolvedName => resolvedName;

    public void Reset()
    {
        Generation++;
        observed = null;
        attempted = null;
        resolvedName = null;
    }

    public void Update(AddressBookLookupCall current)
    {
        if (!current.CanRetain)
        {
            if (observed is not null || attempted is not null || resolvedName is not null) Reset();
            return;
        }
        if (observed is not { } previous || !previous.SameCall(current))
        {
            Reset();
            observed = current;
            return;
        }
        observed = current;
    }

    public bool TryBegin(AddressBookLookupCall current, out AddressBookLookupTicket ticket)
    {
        Update(current);
        ticket = default;
        if (!current.CanRetain || !current.Incoming || attempted is not null) return false;
        ticket = new(Generation, current);
        attempted = ticket;
        return true;
    }

    public bool TryApply(AddressBookLookupTicket ticket, AddressBookLookupCall current,
        string responseTenant, string? name)
    {
        // Re-check the live context even if cancellation was ignored by HTTP.
        if (ticket.Generation != Generation || attempted != ticket || !current.CanRetain ||
            !ticket.Call.SameCall(current) || responseTenant != current.Tenant ||
            string.IsNullOrWhiteSpace(name) || name.Length > 512 || name.Any(char.IsControl)) return false;
        resolvedName = name;
        return true;
    }

    public string? NameFor(AddressBookLookupCall current) => current.CanRetain &&
        observed is { } previous && previous.SameCall(current) ? resolvedName : null;
}
