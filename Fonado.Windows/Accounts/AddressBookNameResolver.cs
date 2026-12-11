using System.Diagnostics;

namespace Fonado.Windows.Accounts;

public sealed record AddressBookNameScope(string Owner, string Tenant, int Session, long Epoch);

/// <summary>Memory-only caller/history enrichment. Directory data never changes a stored call.</summary>
public sealed class AddressBookNameResolver : IDisposable
{
    private readonly object gate = new();
    private readonly IAddressBookApi api;
    private readonly TimeSpan requestInterval, retryInterval, timeout;
    private readonly int maxCacheEntries, maxPendingRequests;
    private readonly Dictionary<string, string?> names = new(StringComparer.Ordinal);
    private readonly Queue<string> cacheOrder = new();
    private readonly Dictionary<string, Pending> pending = new(StringComparer.Ordinal);
    private readonly Queue<Pending> queue = new();
    private AddressBookNameScope? scope;
    private CancellationTokenSource lifetime = new();
    private long generation, workerGeneration = -1, workerId, nextWorkerId, lastRequest, lastRateLimit;
    private bool disposed;

    private sealed record Pending(string Key, string Number, TaskCompletionSource<string?> Completion) { public bool Priority { get; set; } }

    public AddressBookNameResolver(IAddressBookApi api, TimeSpan? requestInterval = null,
        TimeSpan? retryInterval = null, TimeSpan? timeout = null, int maxCacheEntries = 512,
        int maxPendingRequests = 128)
    {
        this.api = api;
        this.requestInterval = NonNegative(requestInterval ?? TimeSpan.FromSeconds(1));
        this.retryInterval = NonNegative(retryInterval ?? TimeSpan.FromSeconds(60));
        this.timeout = timeout ?? TimeSpan.FromSeconds(2);
        if (this.timeout <= TimeSpan.Zero || maxCacheEntries < 1 || maxPendingRequests < 1)
            throw new ArgumentOutOfRangeException(nameof(timeout));
        this.maxCacheEntries = maxCacheEntries; this.maxPendingRequests = maxPendingRequests;
    }

    private static TimeSpan NonNegative(TimeSpan value) => value < TimeSpan.Zero
        ? throw new ArgumentOutOfRangeException(nameof(value)) : value;
    public event Action? Changed;
    public event Action? SessionExpired;
    public int CachedCount { get { lock (gate) return names.Count; } }
    public int PendingCount { get { lock (gate) return pending.Count; } }

    public void SetScope(AddressBookNameScope? next)
    {
        bool changed;
        lock (gate)
        {
            if (disposed || scope == next) return;
            if (next is { } value && (string.IsNullOrWhiteSpace(value.Owner) || string.IsNullOrWhiteSpace(value.Tenant)))
                throw new ArgumentException("An address-book scope needs an account and company.", nameof(next));
            changed = true; scope = next; generation++; workerGeneration = -1;
            lifetime.Cancel(); lifetime.Dispose(); lifetime = new();
            foreach (var item in pending.Values) item.Completion.TrySetResult(null);
            pending.Clear(); queue.Clear(); names.Clear(); cacheOrder.Clear();
            // Preserve the monotonic request/backoff clocks across company changes.
        }
        if (changed) Changed?.Invoke();
    }

    public string? GetName(AddressBookNameScope current, string number)
    {
        if (!AddressBookLookupNumber.TryNormalize(number, out var key, out _)) return null;
        lock (gate) return !disposed && scope == current && names.TryGetValue(key, out var name) ? name : null;
    }

    public Task<string?> ResolveAsync(AddressBookNameScope current, string number, CancellationToken ct = default, bool priority = false)
    {
        if (ct.IsCancellationRequested) return Task.FromCanceled<string?>(ct);
        if (!AddressBookLookupNumber.TryNormalize(number, out var key, out var request)) return Task.FromResult<string?>(null);
        Task<string?> result;
        lock (gate)
        {
            if (disposed || scope != current) return Task.FromResult<string?>(null);
            if (names.TryGetValue(key, out var name)) return Task.FromResult(name);
            if (!pending.TryGetValue(key, out var work))
            {
                if (pending.Count >= maxPendingRequests)
                {
                    var victim = priority ? queue.LastOrDefault(item => !item.Priority) : null;
                    if (victim is null) return Task.FromResult<string?>(null);
                    var remaining = queue.Where(item => !ReferenceEquals(item, victim)).ToArray();
                    queue.Clear(); foreach (var item in remaining) queue.Enqueue(item);
                    pending.Remove(victim.Key); victim.Completion.TrySetResult(null);
                }
                work = new(key, request, new(TaskCreationOptions.RunContinuationsAsynchronously));
                pending.Add(key, work); queue.Enqueue(work);
            }
            work.Priority |= priority;
            if (priority && queue.Contains(work))
            {
                var rest = queue.Where(item => !ReferenceEquals(item, work)).ToArray();
                queue.Clear(); queue.Enqueue(work); foreach (var item in rest) queue.Enqueue(item);
            }
            result = work.Completion.Task;
            if (workerGeneration != generation)
            {
                workerGeneration = generation;
                StartWorker(current, generation, lifetime.Token);
            }
        }
        // A disappearing row must not cancel another row/call's shared lookup.
        return ct.CanBeCanceled ? result.WaitAsync(ct) : result;
    }

    private bool Current(AddressBookNameScope owner, long ticket, CancellationToken ct) =>
        !disposed && !ct.IsCancellationRequested && scope == owner && generation == ticket;

    private void StartWorker(AddressBookNameScope owner, long ticket, CancellationToken ct)
    {
        workerGeneration = ticket; workerId = ++nextWorkerId;
        _ = RunAsync(owner, ticket, workerId, ct);
    }

    private async Task RunAsync(AddressBookNameScope owner, long ticket, long runId, CancellationToken ct)
    {
        // Do not call back into XAML while ResolveAsync still holds the lock.
        await Task.Yield();
        try
        {
            while (true)
            {
                Pending item;
                lock (gate)
                {
                    if (!Current(owner, ticket, ct) || queue.Count == 0) return;
                    item = queue.Dequeue();
                }
                bool retry = false;
                string? name = null;
                bool confirmed = false, sessionExpired = false;
                try
                {
                    while (true)
                    {
                        TimeSpan wait;
                        lock (gate)
                        {
                            if (!Current(owner, ticket, ct)) return;
                            var spacing = lastRequest == 0 ? TimeSpan.Zero : requestInterval - Stopwatch.GetElapsedTime(lastRequest);
                            var backoff = lastRateLimit == 0 ? TimeSpan.Zero : retryInterval - Stopwatch.GetElapsedTime(lastRateLimit);
                            wait = spacing > backoff ? spacing : backoff;
                            if (wait <= TimeSpan.Zero) { lastRequest = Stopwatch.GetTimestamp(); break; }
                        }
                        await Task.Delay(wait, ct);
                    }
                    using var request = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    request.CancelAfter(timeout);
                    var reply = await api.LookupAddressBookAsync(owner.Tenant, item.Number, request.Token).WaitAsync(request.Token);
                    request.Token.ThrowIfCancellationRequested();
                    reply.Validate(owner.Tenant);
                    var contact = reply.Contact;
                    if (contact is not null && new[] { contact.Name, contact.FirstName, contact.LastName, contact.Company }.Any(s => !string.IsNullOrWhiteSpace(s)))
                        name = AddressBookLookupNumber.ValidName(contact.DisplayName);
                    confirmed = true; // An explicit no-match is also cached.
                }
                catch (AccountException ex) when (ex.StatusCode == 429)
                {
                    lock (gate) if (Current(owner, ticket, ct)) { lastRateLimit = Stopwatch.GetTimestamp(); retry = true; }
                }
                catch (AccountException ex) when (ex.SessionExpired) { sessionExpired = true; }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { return; }
                catch { /* Optional display enrichment leaves the original number intact. */ }

                bool publish = false;
                lock (gate)
                {
                    if (!Current(owner, ticket, ct)) return;
                    if (retry) { queue.Enqueue(item); continue; }
                    pending.Remove(item.Key);
                    if (confirmed)
                    {
                        while (names.Count >= maxCacheEntries && cacheOrder.TryDequeue(out var oldest)) names.Remove(oldest);
                        names[item.Key] = name; cacheOrder.Enqueue(item.Key); publish = true;
                    }
                    item.Completion.TrySetResult(name);
                }
                if (publish) Changed?.Invoke();
                if (sessionExpired) SessionExpired?.Invoke();
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        finally
        {
            lock (gate)
            {
                if (generation == ticket && workerId == runId)
                {
                    workerGeneration = -1;
                    // A concurrent ResolveAsync may enqueue after the empty observation.
                    if (Current(owner, ticket, ct) && queue.Count > 0) StartWorker(owner, ticket, ct);
                }
            }
        }
    }

    public void Dispose()
    {
        SetScope(null);
        lock (gate) { disposed = true; lifetime.Cancel(); lifetime.Dispose(); }
    }
}

public static class AddressBookLookupNumber
{
    /// <summary>International variants share a key. National numbers remain national for the tenant-aware server.</summary>
    public static bool TryNormalize(string? value, out string key, out string request)
    {
        key = request = "";
        var original = value?.Trim() ?? "";
        if (original.Length is < 1 or > 128 || original.Any(c => !"0123456789+ ()-./\u00a0".Contains(c))) return false;
        var withoutTrunk = original;
        var trunk = original.IndexOf("(0)", StringComparison.Ordinal);
        var optionalTrunk = false;
        if (trunk >= 0)
        {
            var prefix = new string(original[..trunk].Where(c => char.IsAsciiDigit(c) || c == '+').ToArray());
            if (prefix.StartsWith("00", StringComparison.Ordinal)) prefix = "+" + prefix[2..];
            var country = prefix.StartsWith('+') ? prefix[1..] : "";
            if (country.Length is >= 1 and <= 3 && country[0] != '0' && country.All(char.IsAsciiDigit))
            { withoutTrunk = original.Remove(trunk, 3); optionalTrunk = true; }
        }
        var clean = new string(withoutTrunk.Where(c => char.IsAsciiDigit(c) || c == '+').ToArray());
        if (clean.StartsWith("00", StringComparison.Ordinal)) clean = "+" + clean[2..];
        var digits = clean.StartsWith('+') ? clean[1..] : clean;
        if (digits.Length is < 7 or > 20 || !digits.All(char.IsAsciiDigit) || clean.StartsWith('+') && digits[0] == '0') return false;
        key = clean.StartsWith('+') ? clean : "national:" + clean;
        request = optionalTrunk ? original.StartsWith("00", StringComparison.Ordinal) ? "+" + original[2..] : original : clean;
        return true;
    }

    public static bool HasExistingName(string number, string? name)
    {
        var existing = ValidName(name);
        if (existing is null || existing == number.Trim()) return false;
        return !(TryNormalize(number, out var numberKey, out _) &&
            TryNormalize(existing, out var nameKey, out _) && numberKey == nameKey);
    }

    public static string DisplayName(string number, string? existingName, string? resolvedName)
    {
        var existing = ValidName(existingName);
        if (HasExistingName(number, existing)) return existing!;
        return ValidName(resolvedName) ?? (number == "anonymous" ? "Unbekannte Rufnummer" : number);
    }

    internal static string? ValidName(string? name)
    {
        var value = name?.Trim();
        return string.IsNullOrEmpty(value) || value.Length > 256 || value.Any(char.IsControl) ? null : value;
    }
}