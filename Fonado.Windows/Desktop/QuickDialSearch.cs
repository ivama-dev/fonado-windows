using Fonado.Windows.Accounts;
using Fonado.Windows.Telephony;

namespace Fonado.Windows.Desktop;

public readonly record struct QuickDialScope(string Tenant, string Owner, int Session, long Epoch, long Policy, bool CanSearch);

// Each open tray owns its results. Never write into the main address-book page.
public sealed class QuickDialSearch(Func<QuickDialScope> context,
    Func<string, AddressBookContact[], QuickDialTarget[]> find,
    Func<string, string, CancellationToken, Task<AddressBookSearchResult>> remote,
    Action expired, TimeSpan? delay = null)
{
    private CancellationTokenSource? pending;
    private QuickDialScope scope;
    private AddressBookContact[] directory = [];
    private bool lostSelection;
    public string Query { get; private set; } = "";
    public QuickDialTarget[] Rows { get; private set; } = [];
    public QuickDialTarget? Selected { get; private set; }
    public bool Searching => pending is not null;
    public bool Unavailable { get; private set; }
    public bool SelectionLost => lostSelection;
    public event Action? Changed;

    public void Clear() => Reset(true);

    private void Reset(bool notify)
    {
        var old = pending;
        pending = null;
        Query = ""; Selected = null; Rows = []; directory = [];
        lostSelection = Unavailable = false;
        old?.Cancel();
        if (notify) Changed?.Invoke();
    }

    public async Task SetQueryAsync(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) { Clear(); return; }
        Reset(false);
        scope = context();
        if (scope.Owner.Length == 0 || scope.Tenant.Length == 0) { Clear(); return; }
        Query = text;
        // A dial string (including a service code) stays local.
        if (!scope.CanSearch || DialNumber.Normalize(text) is not null || !AddressBookQuery.TryNormalize(text, out var query) ||
            !query.Any(char.IsLetter) || query.IndexOfAny(['*', '#']) >= 0)
        {
            RefreshRows();
            return;
        }
        var captured = scope;
        using var request = new CancellationTokenSource();
        pending = request;
        bool OwnsRequest() => ReferenceEquals(pending, request);
        bool Current() => OwnsRequest() && captured == context();
        RefreshRows();
        try
        {
            await Task.Delay(delay ?? TimeSpan.FromMilliseconds(320), request.Token);
            if (!Current()) return;
            request.CancelAfter(TimeSpan.FromSeconds(8));
            var result = await remote(captured.Tenant, query, request.Token).WaitAsync(request.Token);
            if (!Current() || request.IsCancellationRequested) return;
            result.Validate(captured.Tenant);
            // The tray only needs display names and numbers, never photos or addresses.
            directory = result.Contacts.Select(contact => new AddressBookContact
                { Id = contact.Id, Name = contact.DisplayName, Phones = contact.Phones }).ToArray();
        }
        catch (AccountException ex) when (ex.SessionExpired)
        {
            if (OwnsRequest() && (captured == context() || context().Owner.Length == 0)) expired();
        }
        catch (Exception) { if (Current()) Unavailable = true; }
        finally
        {
            if (OwnsRequest())
            {
                pending = null;
                if (captured != context()) Clear();
                else RefreshRows();
            }
        }
    }

    public void Refresh()
    {
        if (Query.Length == 0) return;
        var next = context();
        if (scope == next) { RefreshRows(); return; }
        if (next.Tenant != scope.Tenant || next.Owner != scope.Owner ||
            next.Session != scope.Session || next.Epoch != scope.Epoch) Clear();
        else if (DialNumber.Normalize(Query) is not null) { scope = next; RefreshRows(); }
        else _ = SetQueryAsync(Query);
    }

    private void RefreshRows()
    {
        var selected = Selected;
        Rows = find(Query, directory);
        Selected = selected is null ? null : Rows.FirstOrDefault(row => row == selected);
        if (selected is not null && Selected is null) lostSelection = true;
        Changed?.Invoke();
    }

    public void Move(int direction)
    {
        if (Rows.Length == 0 || scope != context()) return;
        var index = Array.IndexOf(Rows, Selected);
        if (index < 0 && direction < 0) index = Rows.Length;
        Selected = Rows[Math.Clamp(index + direction, 0, Rows.Length - 1)];
        lostSelection = false;
        Changed?.Invoke();
    }

    public string? Resolve(string text, QuickDialTarget? clicked = null)
    {
        if (text != Query || text.Length == 0 || context() != scope) return null;
        if ((clicked ?? Selected) is not { } target)
            return lostSelection ? null : DialNumber.Normalize(text);
        // Reject queued clicks on recycled rows and extensions reassigned while typing.
        return Rows.Any(row => ReferenceEquals(row, target)) && find(Query, directory).Contains(target)
            ? DialNumber.Normalize(target.Number) : null;
    }
}
