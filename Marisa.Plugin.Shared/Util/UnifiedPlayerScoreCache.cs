namespace Marisa.Plugin.Shared.Util;

/// <summary>
///     Generic thread-safe TTL + LRU player score cache with SingleFlight concurrent fetch deduplication
///     and user-level invalidation (<see cref="InvalidateByUser" />).
/// </summary>
public sealed class UnifiedPlayerScoreCache<TKey, TValue> where TKey : notnull
{
    public const int DefaultMaxEntries = 200;
    public static readonly TimeSpan DefaultTtl = TimeSpan.FromMinutes(3);

    private readonly Func<TKey, long?>? _userQqExtractor;
    private readonly TimeSpan _ttl;
    private readonly int _maxEntries;
    private readonly TimeProvider _timeProvider;
    private readonly object _gate = new();
    private readonly Dictionary<TKey, CacheEntry> _entries;
    private readonly LinkedList<TKey> _lruOrder = new();
    private readonly Dictionary<TKey, InFlightFetch> _inFlight;

    private sealed class CacheEntry(
        TValue value,
        DateTimeOffset cachedAtUtc,
        long? userQq,
        LinkedListNode<TKey> node)
    {
        public TValue Value { get; set; } = value;
        public DateTimeOffset CachedAtUtc { get; set; } = cachedAtUtc;
        public long? UserQq { get; set; } = userQq;
        public LinkedListNode<TKey> Node { get; } = node;
    }

    private sealed class InFlightFetch(Task<TValue> task, long? userQq)
    {
        public Task<TValue> Task { get; } = task;
        public long? UserQq { get; } = userQq;
        public volatile bool Invalidated;
    }

    public UnifiedPlayerScoreCache(
        Func<TKey, long?>? userQqExtractor = null,
        TimeSpan? ttl = null,
        int maxEntries = DefaultMaxEntries,
        TimeProvider? timeProvider = null,
        IEqualityComparer<TKey>? comparer = null)
    {
        _userQqExtractor = userQqExtractor;
        _ttl = ttl ?? DefaultTtl;
        _maxEntries = Math.Max(1, maxEntries);
        _timeProvider = timeProvider ?? TimeProvider.System;
        _entries = new Dictionary<TKey, CacheEntry>(comparer);
        _inFlight = new Dictionary<TKey, InFlightFetch>(comparer);
    }

    public int Count
    {
        get
        {
            lock (_gate) return _entries.Count;
        }
    }

    public bool TryGet(TKey key, out TValue value)
    {
        var now = _timeProvider.GetUtcNow();
        lock (_gate)
        {
            if (_entries.TryGetValue(key, out var entry))
            {
                if (now - entry.CachedAtUtc <= _ttl)
                {
                    MoveToBackLocked(entry.Node);
                    value = entry.Value;
                    return true;
                }

                _entries.Remove(key);
                _lruOrder.Remove(entry.Node);
            }

            value = default!;
            return false;
        }
    }

    public void Set(TKey key, TValue value, long? userQq = null)
    {
        var now = _timeProvider.GetUtcNow();
        var effectiveQq = userQq ?? ExtractUserQq(key);

        lock (_gate)
        {
            SetLocked(key, value, effectiveQq, now);
            PruneLocked(now);
        }
    }

    /// <summary>
    ///     Returns a cached entry if still fresh; otherwise deduplicates concurrent fetches for the same
    ///     <paramref name="key" /> via SingleFlight and caches the fetched value.
    /// </summary>
    public async Task<TValue> GetOrFetchAsync(
        TKey key,
        Func<CancellationToken, Task<TValue>> fetchAsync,
        CancellationToken cancellationToken = default,
        long? userQq = null)
    {
        ArgumentNullException.ThrowIfNull(fetchAsync);
        cancellationToken.ThrowIfCancellationRequested();

        InFlightFetch flight;
        lock (_gate)
        {
            var now = _timeProvider.GetUtcNow();
            if (_entries.TryGetValue(key, out var entry))
            {
                if (now - entry.CachedAtUtc <= _ttl)
                {
                    MoveToBackLocked(entry.Node);
                    return entry.Value;
                }

                _entries.Remove(key);
                _lruOrder.Remove(entry.Node);
            }

            if (!_inFlight.TryGetValue(key, out flight!))
            {
                var effectiveQq = userQq ?? ExtractUserQq(key);
                var tcs = new TaskCompletionSource<TValue>(TaskCreationOptions.RunContinuationsAsynchronously);
                var created = new InFlightFetch(tcs.Task, effectiveQq);
                _inFlight[key] = created;
                flight = created;

                _ = RunSingleFlightAsync(key, created, tcs, fetchAsync);
            }
        }

        return await flight.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
    }

    public bool Invalidate(TKey key)
    {
        lock (_gate)
        {
            var removed = false;
            if (_entries.Remove(key, out var entry))
            {
                _lruOrder.Remove(entry.Node);
                removed = true;
            }

            if (_inFlight.Remove(key, out var flight))
            {
                flight.Invalidated = true;
                removed = true;
            }

            return removed;
        }
    }

    /// <summary>
    ///     Invalidates all cached entries and in-flight fetches associated with <paramref name="qq" />
    ///     (either via <c>userQqExtractor</c> or the explicit <c>userQq</c> passed to <see cref="GetOrFetchAsync" /> / <see cref="Set" />).
    /// </summary>
    public int InvalidateByUser(long qq)
    {
        lock (_gate)
        {
            var invalidated = 0;

            var matchingEntryKeys = new List<TKey>();
            foreach (var (key, entry) in _entries)
            {
                var mappedQq = entry.UserQq ?? ExtractUserQq(key);
                if (mappedQq == qq)
                {
                    matchingEntryKeys.Add(key);
                }
            }

            foreach (var key in matchingEntryKeys)
            {
                if (_entries.Remove(key, out var entry))
                {
                    _lruOrder.Remove(entry.Node);
                    invalidated++;
                }
            }

            var matchingFlightKeys = new List<TKey>();
            foreach (var (key, flight) in _inFlight)
            {
                var mappedQq = flight.UserQq ?? ExtractUserQq(key);
                if (mappedQq == qq)
                {
                    matchingFlightKeys.Add(key);
                }
            }

            foreach (var key in matchingFlightKeys)
            {
                if (_inFlight.Remove(key, out var flight))
                {
                    flight.Invalidated = true;
                    invalidated++;
                }
            }

            return invalidated;
        }
    }

    public void Clear()
    {
        lock (_gate)
        {
            _entries.Clear();
            _lruOrder.Clear();
            foreach (var flight in _inFlight.Values)
            {
                flight.Invalidated = true;
            }

            _inFlight.Clear();
        }
    }

    private async Task RunSingleFlightAsync(
        TKey key,
        InFlightFetch flight,
        TaskCompletionSource<TValue> tcs,
        Func<CancellationToken, Task<TValue>> fetchAsync)
    {
        try
        {
            var fetched = await fetchAsync(CancellationToken.None).ConfigureAwait(false);
            var now = _timeProvider.GetUtcNow();

            lock (_gate)
            {
                if (!flight.Invalidated)
                {
                    SetLocked(key, fetched, flight.UserQq, now);
                    PruneLocked(now);
                }

                if (_inFlight.TryGetValue(key, out var current) && ReferenceEquals(current, flight))
                {
                    _inFlight.Remove(key);
                }
            }

            tcs.TrySetResult(fetched);
        }
        catch (Exception ex)
        {
            lock (_gate)
            {
                if (_inFlight.TryGetValue(key, out var current) && ReferenceEquals(current, flight))
                {
                    _inFlight.Remove(key);
                }
            }

            tcs.TrySetException(ex);
        }
    }

    private void SetLocked(TKey key, TValue value, long? userQq, DateTimeOffset now)
    {
        if (_entries.TryGetValue(key, out var existing))
        {
            existing.Value = value;
            existing.CachedAtUtc = now;
            existing.UserQq = userQq;
            MoveToBackLocked(existing.Node);
        }
        else
        {
            var node = _lruOrder.AddLast(key);
            _entries[key] = new CacheEntry(value, now, userQq, node);
        }
    }

    private void PruneLocked(DateTimeOffset now)
    {
        var node = _lruOrder.First;
        while (node is not null)
        {
            var next = node.Next;
            if (_entries.TryGetValue(node.Value, out var entry) && now - entry.CachedAtUtc > _ttl)
            {
                _entries.Remove(node.Value);
                _lruOrder.Remove(node);
            }

            node = next;
        }

        while (_entries.Count > _maxEntries && _lruOrder.First is { } oldest)
        {
            _entries.Remove(oldest.Value);
            _lruOrder.RemoveFirst();
        }
    }

    private void MoveToBackLocked(LinkedListNode<TKey> node)
    {
        if (ReferenceEquals(_lruOrder.Last, node)) return;
        _lruOrder.Remove(node);
        _lruOrder.AddLast(node);
    }

    private long? ExtractUserQq(TKey key)
    {
        if (_userQqExtractor is null) return null;
        return _userQqExtractor(key);
    }
}
