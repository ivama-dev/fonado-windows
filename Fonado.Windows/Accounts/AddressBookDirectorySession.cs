namespace Fonado.Windows.Accounts;

public interface IAddressBookApi
{
    Task<AddressBookStatus> GetAddressBookStatusAsync(string tenant, CancellationToken ct);
    Task<AddressBookSearchResult> SearchAddressBookAsync(string tenant, string query, CancellationToken ct);
    Task<AddressBookLookupResult> LookupAddressBookAsync(string tenant, string number, CancellationToken ct);
}

public sealed partial class AccountClient : IAddressBookApi { }

/// <summary>In-memory directory state for one account, company and login only.</summary>
public sealed class AddressBookDirectorySession(IAddressBookApi api, Func<int> sessionGeneration,
    Func<bool> signedIn, TimeSpan? debounce = null, Func<DateTimeOffset>? clock = null) : IDisposable
{
    private readonly TimeSpan delay = debounce ?? TimeSpan.FromMilliseconds(350);
    private readonly Func<DateTimeOffset> now = clock ?? (() => DateTimeOffset.UtcNow);
    private CancellationTokenSource? lifetime, statusRequest, searchRequest;
    private AddressBookContact[] contacts = [];
    private DateTimeOffset confirmedAt;
    private bool confirmed, disposed;

    public long Epoch { get; private set; }
    public long SearchVersion { get; private set; }
    public long PolicyVersion { get; private set; }
    public string Owner { get; private set; } = "";
    public string Tenant { get; private set; } = "";
    public int SessionGeneration { get; private set; }
    public AddressBookStatus? Status { get; private set; }
    public string Query { get; private set; } = "";
    public string Message { get; private set; } = "Suche nach Name, E-Mail oder Rufnummer.";
    public bool IsRefreshing { get; private set; }
    public bool IsSearching { get; private set; }
    public bool HasCurrentScope => !disposed && lifetime is not null && !lifetime.IsCancellationRequested &&
        signedIn() && sessionGeneration() == SessionGeneration && Owner.Length > 0 && Tenant.Length > 0;
    public bool PolicyConfirmed => HasCurrentScope && confirmed && now() >= confirmedAt && now() - confirmedAt < TimeSpan.FromSeconds(45);
    public bool NavigationEnabled => HasCurrentScope && Status?.Enabled == true;
    public bool CanSearch => PolicyConfirmed && Status?.CanSearch == true;
    public bool CanResolveIncoming => PolicyConfirmed && Status?.CanResolve == true;
    public AddressBookContact[] Contacts => CanSearch ? contacts : [];
    public event Action? Changed;
    public event Action? SessionExpired;

    private readonly record struct Scope(long Epoch, string Owner, string Tenant, int Session);
    private Scope Capture() => new(Epoch, Owner, Tenant, SessionGeneration);
    private bool Current(Scope scope) => HasCurrentScope && scope == Capture();
    private bool OwnsScope(Scope scope) => !disposed && lifetime is not null && scope == Capture();
    private bool ExpiredScope(Scope scope) => OwnsScope(scope) && (sessionGeneration() == scope.Session || !signedIn());
    private void Publish() => Changed?.Invoke();
    private static void Cancel(ref CancellationTokenSource? request)
    {
        var old = request; request = null; old?.Cancel();
        // Each asynchronous owner disposes its own source after cancellation.
    }

    public void Begin(string owner, string tenant, AddressBookStatus? hint = null)
    {
        Reset();
        if (disposed || !signedIn() || string.IsNullOrWhiteSpace(owner) || string.IsNullOrWhiteSpace(tenant)) return;
        Owner = owner; Tenant = tenant; SessionGeneration = sessionGeneration(); lifetime = new();
        if (hint is { Enabled: not null, Configured: not null, ResolveIncoming: not null } &&
            (string.IsNullOrEmpty(hint.TenantId) || hint.TenantId == tenant))
            Status = new() { TenantId = tenant, Enabled = hint.Enabled, Configured = hint.Configured, ResolveIncoming = hint.ResolveIncoming };
        Message = Status?.Enabled == true ? "Adressbuchfreigabe wird geprüft …" : "";
        Publish();
    }

    public void ClearResults()
    {
        Cancel(ref searchRequest); SearchVersion++; contacts = []; IsSearching = false;
        Message = DefaultMessage(); Publish();
    }

    public void Reset()
    {
        Epoch++; PolicyVersion++; SearchVersion++;
        Cancel(ref statusRequest); Cancel(ref searchRequest);
        lifetime?.Cancel(); lifetime?.Dispose(); lifetime = null;
        Owner = Tenant = Query = ""; Status = null; contacts = []; confirmed = false;
        IsRefreshing = IsSearching = false; Message = ""; Publish();
    }

    private string DefaultMessage() => !PolicyConfirmed ? "Adressbuchfreigabe wird geprüft …" :
        Status?.Enabled != true ? "Das Adressbuch ist für diese Firma nicht freigeschaltet." :
        Status.Configured != true ? "Das Adressbuch ist freigeschaltet. Bitte lass die Einrichtung von eurem Administrator abschließen." :
        "Suche nach Name, E-Mail oder Rufnummer.";

    public async Task RefreshStatusAsync(CancellationToken cancellationToken = default)
    {
        if (!HasCurrentScope) { if (!disposed) Reset(); return; }
        var scope = Capture(); Cancel(ref statusRequest);
        using var request = CancellationTokenSource.CreateLinkedTokenSource(lifetime!.Token, cancellationToken);
        request.CancelAfter(TimeSpan.FromSeconds(8)); var ct = request.Token;
        statusRequest = request; IsRefreshing = true; Publish();
        try
        {
            var next = await api.GetAddressBookStatusAsync(scope.Tenant, ct).WaitAsync(ct);
            if (!Current(scope) || ct.IsCancellationRequested || !ReferenceEquals(statusRequest, request)) return;
            if (next.TenantId != scope.Tenant || next.Enabled is null || next.Configured is null || next.ResolveIncoming is null)
                throw new AccountException("Die Adressbuchfreigabe konnte nicht sicher übernommen werden.");
            var changed = Status?.Enabled != next.Enabled || Status?.Configured != next.Configured || Status?.ResolveIncoming != next.ResolveIncoming;
            if (changed || next.Enabled != true || next.Configured != true)
            {
                PolicyVersion++; Cancel(ref searchRequest); SearchVersion++; contacts = []; IsSearching = false;
            }
            Status = next; confirmed = true; confirmedAt = now();
            if (contacts.Length == 0 && !IsSearching) Message = DefaultMessage();
        }
        catch (AccountException ex) when (ex.SessionExpired)
        {
            if (ExpiredScope(scope) && ReferenceEquals(statusRequest, request)) { Reset(); SessionExpired?.Invoke(); }
        }
        catch (Exception) when (Current(scope) && ReferenceEquals(statusRequest, request))
        {
            confirmed = false; PolicyVersion++; Cancel(ref searchRequest); SearchVersion++; contacts = []; IsSearching = false;
            Message = "Die Adressbuchfreigabe konnte nicht bestätigt werden. Bitte aktualisiere sie erneut.";
        }
        catch (OperationCanceledException) { }
        catch { /* A response belonging to a replaced scope has no effect. */ }
        finally
        {
            if (ReferenceEquals(statusRequest, request))
            {
                statusRequest = null;
                if (Current(scope)) { IsRefreshing = false; Publish(); }
                else if (OwnsScope(scope)) Reset();
            }
        }
    }

    public async Task SearchAsync(string? value)
    {
        Cancel(ref searchRequest); var version = ++SearchVersion; contacts = []; IsSearching = false;
        Query = value?.Trim() ?? ""; Message = DefaultMessage(); Publish();
        if (!CanSearch) return;
        if (!AddressBookQuery.TryNormalize(value, out var query))
        {
            Message = Query.Length == 0 ? DefaultMessage() : "Suche mit 2 bis 128 Zeichen, ohne Steuerzeichen."; Publish(); return;
        }
        var scope = Capture(); var policy = PolicyVersion;
        using var request = CancellationTokenSource.CreateLinkedTokenSource(lifetime!.Token);
        var ct = request.Token; searchRequest = request; IsSearching = true; Message = "Adressbuch wird durchsucht …"; Publish();
        bool CurrentSearch() => Current(scope) && !ct.IsCancellationRequested && ReferenceEquals(searchRequest, request) &&
            version == SearchVersion && policy == PolicyVersion && CanSearch;
        try
        {
            await Task.Delay(delay, ct);
            if (!CurrentSearch()) return;
            request.CancelAfter(TimeSpan.FromSeconds(8));
            var next = await api.SearchAddressBookAsync(scope.Tenant, query, ct).WaitAsync(ct);
            if (!CurrentSearch()) return;
            if (next.TenantId != scope.Tenant || next.Truncated is null || next.Contacts is null || next.Contacts.Length > 100)
                throw new AccountException("Die Adressbuchantwort konnte nicht sicher übernommen werden.");
            contacts = next.Contacts;
            Message = next.Truncated == true ? $"{contacts.Length} Treffer · Bitte suche genauer, um weitere Kontakte zu finden." :
                contacts.Length == 0 ? "Keine passenden Kontakte gefunden." :
                contacts.Length == 1 ? "1 Kontakt gefunden." : $"{contacts.Length} Kontakte gefunden.";
        }
        catch (AccountException ex) when (ex.SessionExpired)
        {
            if (ExpiredScope(scope) && ReferenceEquals(searchRequest, request) && version == SearchVersion)
            { Reset(); SessionExpired?.Invoke(); }
        }
        catch (OperationCanceledException)
        {
            if (Current(scope) && ReferenceEquals(searchRequest, request) && version == SearchVersion)
                Message = "Die Suche dauert zu lange. Bitte versuche es erneut.";
        }
        catch (Exception) when (CurrentSearch()) { Message = "Das Adressbuch konnte nicht durchsucht werden. Bitte versuche es erneut."; }
        catch { /* Ignore failures from searches whose context was replaced. */ }
        finally
        {
            if (ReferenceEquals(searchRequest, request))
            {
                searchRequest = null;
                if (Current(scope) && version == SearchVersion) { IsSearching = false; Publish(); }
                else if (OwnsScope(scope)) Reset();
            }
        }
    }

    public void Dispose() { if (disposed) return; Reset(); disposed = true; }
}
