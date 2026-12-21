using Fonado.Windows.Accounts;

namespace Fonado.Windows;

public sealed partial class MainWindow
{
    private AddressBookNameResolver? addressBookNames;
    private int addressBookNamesRenderQueued;

    private AddressBookNameScope? CurrentAddressBookNameScope =>
        addressBookDirectory is { CanSearch: true } directory &&
        AddressBookContextIsCurrent(directory.Epoch, directory.Owner, directory.Tenant)
            ? new(directory.Owner, directory.Tenant, directory.SessionGeneration, directory.Epoch) : null;

    private void ConfigureAddressBookNames(IAddressBookApi api)
    {
        if (addressBookNames is { } previous)
        {
            previous.Changed -= AddressBookNamesChanged;
            previous.SessionExpired -= AddressBookNamesSessionExpired;
            previous.Dispose();
        }
        addressBookNames = new(api);
        addressBookNames.Changed += AddressBookNamesChanged;
        addressBookNames.SessionExpired += AddressBookNamesSessionExpired;
    }

    private void SynchronizeAddressBookNameScope()
    {
        addressBookNames?.SetScope(CurrentAddressBookNameScope);
        RefreshAddressBookHistoryNames();
        if (renderedPresenceScope != PresenceNameScope) RenderPresence();
    }

    private void AddressBookNamesSessionExpired() => DispatcherQueue.TryEnqueue(() =>
    {
        if (!closed && !previewMode && !account.SignedIn) ResetSession();
    });

    private void AddressBookNamesChanged()
    {
        if (Interlocked.Exchange(ref addressBookNamesRenderQueued, 1) != 0) return;
        if (!DispatcherQueue.TryEnqueue(() =>
        {
            Interlocked.Exchange(ref addressBookNamesRenderQueued, 0);
            if (closed) return;
            RefreshAddressBookHistoryNames();
            RefreshPeerDisplay();
            if (renderedPresenceScope is not null) RenderPresence();
        })) Interlocked.Exchange(ref addressBookNamesRenderQueued, 0);
    }
}
