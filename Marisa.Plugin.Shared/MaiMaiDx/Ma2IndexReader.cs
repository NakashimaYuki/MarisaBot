using System.Collections.Immutable;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Win32.SafeHandles;

namespace Marisa.Plugin.Shared.MaiMaiDx;

public sealed record Ma2SearchFilter(string Scope = "manifest", string? Version = null, double? MinDs = null,
    double? MaxDs = null, int? LevelIndex = null, bool IncludeUtage = true, string? ChartType = null,
    BuddySide? Side = null, double? MinBpm = null, double? MaxBpm = null, string Order = "count")
{
    internal bool Valid => Scope is "manifest" or "cn" &&
        Order is "count" or "steps" or "fastest_slide" or "peak_density" or "ratio" or "first" && (Side == null || Enum.IsDefined(Side.Value)) &&
        ChartType?.ToUpperInvariant() is null or "SD" or "DX" or "UNKNOWN" &&
        !(MinDs > MaxDs || MinBpm > MaxBpm || LevelIndex < 0) &&
        new[] { MinDs, MaxDs, MinBpm, MaxBpm }.All(x => x == null || double.IsFinite(x.Value));

    internal bool Includes(Ma2IndexMetadata m) =>
        (Scope != "cn" || m.InCn) && (IncludeUtage || !m.IsUtage) &&
        (Version == null || Equal(Version, m.Version) || Equal(Version, m.AddVersion) || Equal(Version, m.CnVersion)) &&
        !(m.Ds < MinDs || m.Ds > MaxDs || m.Bpm < MinBpm || m.Bpm > MaxBpm) &&
        (LevelIndex == null || LevelIndex == m.Key.DiffIdx) && (Side == null || Side == m.Key.Side) &&
        (ChartType == null || Equal(ChartType, m.ChartType));

    private static bool Equal(string x, string y) => string.Equals(x, y, StringComparison.OrdinalIgnoreCase);
}

public sealed record Ma2IndexHit(Ma2IndexMetadata Chart, ImmutableArray<PatternEvidence> Evidence)
{
    public int MatchedGroups => Evidence.Select(e => e.StartTick).Distinct().Count();
    public int? MatchedNotes => Evidence is [{ MatchedNotes: not null }, ..] ? Evidence.Sum(e => e.MatchedNotes) : null;
    public int Count => MatchedNotes ?? Evidence.Length;
    public int Offset { get; init; }
    public double? OrderValue { get; init; }
}
public sealed record Ma2SearchResult(EvidenceStatus Status, CoverageInfo Coverage, int MatchedCharts,
    ImmutableArray<Ma2IndexHit> Items, EvidenceCursor? Next)
{
    public EvidenceCursor? PageStart { get; init; }
    public bool Complete => Coverage.Complete;
    internal static Ma2SearchResult Empty(EvidenceStatus status) =>
        new(status, new(0, 0, 0, "manifest", 0, status != EvidenceStatus.Invalid, false, false, 0, 0, 0, 0), 0, [], null);
}

public sealed class Ma2IndexReader(Ma2IndexBuilder builder) : IDisposable
{
    private readonly object _gate = new();
    private Ma2Snapshot? _snapshot;
    private Func<IReadOnlyDictionary<long, Ma2SongIdentity>>? _metadata;
    private Task<Ma2BuildResult>? _build;
    private readonly CancellationTokenSource _lifetime = new();
    private bool _disposed;

    public Task<Ma2BuildResult>? CurrentBuild { get { lock (_gate) return _build; } }

    public Task<Ma2BuildResult> StartAsync(Func<IReadOnlyDictionary<long, Ma2SongIdentity>>? metadata = null,
        CancellationToken cancellation = default)
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            _metadata = metadata ?? _metadata;
            return _build is { IsCompleted: false } ? _build : Schedule(false, cancellation);
        }
    }

    public void Reset()
    {
        lock (_gate)
            if (!_disposed && _build != null) Schedule(true, default);
    }

    private Task<Ma2BuildResult> Schedule(bool reset, CancellationToken token)
    {
        var previous = _build;
        (string Source, string Root) paths;
        try { paths = builder.ResolvePaths(); }
        catch (Exception ex)
        {
            var error = ex.GetType().Name;
            return _build = AfterPrevious();

            async Task<Ma2BuildResult> AfterPrevious()
            {
                if (previous != null) await previous.ConfigureAwait(false);
                return new(EvidenceStatus.Unavailable, null, 0, 0, 0, error);
            }
        }
        var metadata = _metadata;
        // Always serialize generations, even if Reset arrives during a cold start.
        return _build = Task.Run(async () =>
        {
            if (previous != null) await previous.ConfigureAwait(false);
            lock (_gate)
                if (_disposed) return new Ma2BuildResult(EvidenceStatus.Unavailable, null, 0, 0, 0);
            try
            {
                using var linked = CancellationTokenSource.CreateLinkedTokenSource(token, _lifetime.Token);
                var (snapshot, result) = builder.Build(paths, reset, metadata, linked.Token);
                Ma2Snapshot? retired;
                lock (_gate)
                {
                    retired = _disposed ? snapshot : _snapshot;
                    if (!_disposed)
                    {
                        snapshot.OnCorrupt = Rebuild;
                        _snapshot = snapshot;
                    }
                }
                retired?.Dispose();
                return result;
            }
            catch (Exception ex)
            {
                // Keep any already published snapshot alive. Never log source paths or metadata.
                return new Ma2BuildResult(EvidenceStatus.Unavailable, null, 0, 0, 0, ex.GetType().Name);
            }
        });
    }

    private void Rebuild(Ma2Snapshot damaged)
    {
        lock (_gate)
            if (!_disposed && ReferenceEquals(damaged, _snapshot) && _build is not { IsCompleted: false })
                Schedule(true, default);
    }

    internal Ma2IndexLease? AcquireReady()
    {
        lock (_gate)
            return _snapshot != null && _build is { IsCompletedSuccessfully: true, Result.Status: EvidenceStatus.Ok }
                ? new(_snapshot.Retain()) : null;
    }

    public Ma2IndexLease? Acquire()
    {
        lock (_gate) return _snapshot == null ? null : new(_snapshot.Retain());
    }

    public Ma2SearchResult Search(Ma2PatternPlan plan, Ma2SearchFilter? filter = null, int limit = 10,
        EvidenceCursor? cursor = null, string session = "", TimeSpan? timeout = null, CancellationToken cancellation = default)
    {
        Ma2IndexLease lease;
        lock (_gate)
        {
            if (_snapshot == null)
                return Ma2SearchResult.Empty(!_disposed && _build is { IsCompleted: false }
                    ? EvidenceStatus.Building : EvidenceStatus.Unavailable);
            lease = new(_snapshot.Retain());
        }
        using (lease) return lease.Search(plan, filter, limit, cursor, session, timeout, cancellation);
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            _lifetime.Cancel();
            _snapshot?.Dispose();
            _snapshot = null;
        }
        // A queued generation also awaits its predecessor. Never wait while holding _gate.
        _build?.GetAwaiter().GetResult();
        _lifetime.Dispose();
    }
}

public sealed class Ma2IndexLease : IDisposable
{
    private Ma2Snapshot? _snapshot;
    internal Ma2IndexLease(Ma2Snapshot snapshot) => _snapshot = snapshot;
    private Ma2Snapshot Snapshot => _snapshot ?? throw new ObjectDisposedException(nameof(Ma2IndexLease));
    public string Generation => Snapshot.Generation;
    public Ma2IndexHeader Header => Snapshot.Header;
    public IEnumerable<Ma2IndexMetadata> Charts => Snapshot.Entries.Select(e => e.Metadata);
    public ImmutableArray<ChartDiagnostic> Diagnostics(ChartKey key) => Snapshot.Entries[Snapshot.Ordinal[key]].Diagnostics;
    public Ma2IndexProfile Profile(ChartKey key) => Snapshot.Entries[Snapshot.Ordinal[key]].Profile;
    public Ma2Document? LoadDocument(ChartKey key) =>
        Snapshot.Ordinal.TryGetValue(key, out int i) && Snapshot.Entries[i].Length > 0 ? Snapshot.TryDecode(i) : null;

    public Ma2SearchResult Search(Ma2PatternPlan plan, Ma2SearchFilter? filter = null, int limit = 10,
        EvidenceCursor? cursor = null, string session = "", TimeSpan? timeout = null, CancellationToken cancellation = default)
        => Snapshot.Search(plan, filter ?? new(), limit, cursor, session, timeout ?? TimeSpan.FromMilliseconds(800), cancellation, null);

    // Streaming export/verification: visit every matching chart without retaining the corpus' evidence.
    public Ma2SearchResult Scan(Ma2PatternPlan plan, Action<Ma2IndexHit> visit, Ma2SearchFilter? filter = null,
        CancellationToken cancellation = default) =>
        Snapshot.Search(plan, filter ?? new(), 10, null, "", Timeout.InfiniteTimeSpan, cancellation, visit);

    public void Dispose() => Interlocked.Exchange(ref _snapshot, null)?.Dispose();
}

internal sealed class Ma2Snapshot(string path, Ma2IndexHeader header, Ma2IndexEntry[] entries, Ma2Postings postings,
    FileStream pin) : IDisposable
{
    private int _references = 1;
    private readonly Dictionary<int, SafeFileHandle> _files = [];
    private readonly Lru _cache = new(32 * 1024 * 1024);
    internal readonly string Generation = Path.GetFileName(path);
    internal readonly Ma2IndexHeader Header = header;
    internal readonly Ma2IndexEntry[] Entries = entries;
    internal readonly Ma2Postings Postings = postings;
    internal readonly Dictionary<ChartKey, int> Ordinal =
        entries.Select((entry, i) => (entry.Key, i)).ToDictionary(x => x.Key, x => x.i);

    internal Ma2Snapshot Retain()
    {
        Interlocked.Increment(ref _references);
        return this;
    }

    public void Dispose()
    {
        if (Interlocked.Decrement(ref _references) != 0) return;
        foreach (var file in _files.Values) file.Dispose();
        pin.Dispose();
        if (Generation.StartsWith("generation-", StringComparison.Ordinal))
            Ma2IndexBuilder.Cleanup(Path.GetDirectoryName(path)!);
    }

    internal byte[] Block(Ma2IndexEntry e)
    {
        SafeFileHandle handle;
        lock (_files)
        {
            if (!_files.TryGetValue(e.Shard, out handle!))
                _files.Add(e.Shard, handle = File.OpenHandle(Ma2IndexBuilder.ShardPath(path, e.Shard),
                    options: FileOptions.RandomAccess));
        }
        var bytes = new byte[e.Length];
        for (int read = 0; read < bytes.Length;)
        {
            int n = RandomAccess.Read(handle, bytes.AsSpan(read), e.Offset + read);
            if (n == 0) throw new EndOfStreamException();
            read += n;
        }
        if (!SHA256.HashData(bytes).AsSpan().SequenceEqual(e.Checksum)) throw new InvalidDataException("Bad MA2 block");
        return bytes;
    }

    private readonly System.Collections.Concurrent.ConcurrentDictionary<int, byte> _damaged = new();
    internal Action<Ma2Snapshot>? OnCorrupt { get; set; }

    private void Invalidate(int i)
    {
        _cache.Remove(i);
        if (_damaged.TryAdd(i, 0)) OnCorrupt?.Invoke(this);
    }

    internal Ma2Document? TryDecode(int i)
    {
        if (_damaged.ContainsKey(i)) return null;
        try { return Decode(i); }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or
            ArgumentException or FormatException or OverflowException or IndexOutOfRangeException)
        {
            Invalidate(i);
            return null;
        }
    }

    private Ma2Document Decode(int i)
    {
        if (_cache.Get<Ma2Document>(i) is { } cached) return cached;
        var e = Entries[i];
        var doc = Ma2IndexBlocks.Decode(Block(e), e);
        // Account for decoded arrays, duplicate head references, strings, intervals and tracks.
        var size = 8192L + 4L * e.Length + 96L * doc.Events.Length + 120L * doc.Frames.Length +
            360L * doc.Slides.Length + 256L * doc.Touches.Length + 512L * doc.Extensions.Length;
        _cache.Set(i, doc, size);
        return doc;
    }

    private static double Rank(string order, Ma2MatchResult matches, Ma2Document doc) => order switch
    {
        "first" => -doc.Clock.TickToMs(matches.Items[0].StartTick),
        "steps" => matches.Items.Max(e => e.Edges.Length),
        "fastest_slide" => -matches.Items.SelectMany(e => e.SlideTracks).SelectMany(t => t.Segments)
            .Select(s => s.ShootMs).DefaultIfEmpty(double.PositiveInfinity).Min(),
        "peak_density" => Ma2Matcher.MatchChart(doc, new(PatternPreset.Peak)).Items.FirstOrDefault()?.Metric ?? 0,
        "ratio" => Ma2Matcher.MatchChart(doc, new(PatternPreset.FakeBreakRatio)).Items.FirstOrDefault()?.Metric ?? -1,
        _ => matches.Coverage.Total
    };

    private sealed record Ranking((int Index, int Count, double Score)[] Rows, int Verified, int Skipped, int Unknown, int Total);

    // Eviction is synchronous so a long sequential scan cannot overflow the budget
    // or leave the freshly computed ranking out of the cache.
    private sealed class Lru(long capacity)
    {
        private sealed record Item(object Key, object Value, long Bytes);
        private readonly LinkedList<Item> _order = [];
        private readonly Dictionary<object, LinkedListNode<Item>> _map = [];
        private long _size;

        public T? Get<T>(object key) where T : class
        {
            lock (_map)
            {
                if (!_map.TryGetValue(key, out var node)) return null;
                _order.Remove(node);
                _order.AddLast(node);
                return (T)node.Value.Value;
            }
        }

        public void Set(object key, object value, long bytes)
        {
            if (bytes > capacity) return;
            lock (_map)
            {
                Remove(key);
                while (_size + bytes > capacity) Remove(_order.First!.Value.Key);
                _map.Add(key, _order.AddLast(new Item(key, value, bytes)));
                _size += bytes;
            }
        }

        public void Remove(object key)
        {
            lock (_map)
            {
                if (!_map.Remove(key, out var node)) return;
                _size -= node.Value.Bytes;
                _order.Remove(node);
            }
        }
    }

    internal Ma2SearchResult Search(Ma2PatternPlan plan, Ma2SearchFilter filter, int limit, EvidenceCursor? cursor,
        string session, TimeSpan budget, CancellationToken cancellation, Action<Ma2IndexHit>? visit)
    {
        var watch = Stopwatch.StartNew();
        var errors = plan.Validate();
        if (errors.Contains(Ma2PatternPlan.ComplexityLimit)) return Ma2SearchResult.Empty(EvidenceStatus.Unsupported);
        if (!filter.Valid || errors.Length != 0 || limit is < 1 or > 64 ||
            budget < TimeSpan.Zero && budget != Timeout.InfiniteTimeSpan)
            return Ma2SearchResult.Empty(EvidenceStatus.Invalid);
        string id = Ma2IndexBuilder.Hash(Encoding.UTF8.GetBytes(plan.Identity + JsonSerializer.Serialize(filter)));
        bool resume = cursor?.Plan == id + "/scan";
        if (cursor != null && (cursor.Generation != Generation || cursor.SourceHash != Header.ChartContentHash ||
            !resume && cursor.Plan != id || cursor.Session != session || cursor.Expires <= DateTimeOffset.UtcNow || cursor.Offset < 0))
            return Ma2SearchResult.Empty(EvidenceStatus.Stale);
        var checkpoint = resume ? _cache.Get<Ranking>(cursor!) : null;
        if (resume && checkpoint == null) return Ma2SearchResult.Empty(EvidenceStatus.Stale);
        using var timer = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        if (budget != Timeout.InfiniteTimeSpan && budget.TotalMilliseconds <= int.MaxValue) timer.CancelAfter(budget);
        bool Expired() => timer.IsCancellationRequested || budget != Timeout.InfiniteTimeSpan && watch.Elapsed >= budget;
        int eligible = Entries.Count(e => filter.Includes(e.Metadata));
        var items = ImmutableArray.CreateBuilder<Ma2IndexHit>();
        var offset = resume ? 0 : cursor?.Offset ?? 0;
        var expires = cursor?.Expires ?? DateTimeOffset.UtcNow.AddMinutes(10);
        EvidenceCursor? next = null;
        Ranking ranking;
        bool timedOut = false;
        if (visit == null && _damaged.IsEmpty && _cache.Get<Ranking>(id) is { } saved) ranking = saved;
        else
        {
            var rows = checkpoint?.Rows.ToList() ?? [];
            int verified = checkpoint?.Verified ?? 0, skipped = checkpoint?.Skipped ?? 0;
            int unknown = checkpoint?.Unknown ?? 0, total = checkpoint?.Total ?? 0;
            var candidates = Postings.Candidates(plan);
            int ordinal = resume ? cursor!.Offset : 0;
            for (; ordinal < Entries.Length; ordinal++)
            {
                int i = ordinal;
                if (Expired()) { timedOut = true; break; }
                var e = Entries[i];
                if (!filter.Includes(e.Metadata)) continue;
                // Keep pre-ranked positive positions stable for continuation. All other
                // known corrupt records must be unknown, even on a cached negative plan.
                if (e.Length == 0 || _damaged.ContainsKey(i) && !(visit == null && filter.Order == "count" &&
                    plan.Preset is { } ranked && e.Profile.Counts[(int)ranked] > 0))
                {
                    unknown++;
                    continue;
                }
                if ((candidates[i / 8] & (1 << (i % 8))) == 0 && !e.Diagnostics.Any(d => d.Affects != Ma2Domain.None))
                {
                    skipped++;
                    continue;
                }
                if (visit == null && filter.Order == "count" && plan.Preset is { } preset && e.Profile.Counts[(int)preset] is >= 0 and var count)
                {
                    verified++;
                    if (count > 0) rows.Add((i, count, count));
                    total += count;
                    continue;
                }
                var doc = TryDecode(i);
                if (doc == null) { unknown++; continue; }
                var result = Ma2Matcher.MatchChart(doc, plan, timer.Token);
                if (result.Diagnostics.Any(d => d.Code == "complexity_limit"))
                    return Ma2SearchResult.Empty(EvidenceStatus.Unsupported);
                if (Expired()) { timedOut = true; break; }
                if (result.Coverage.Complete) verified++;
                else unknown++;
                if (result.Items.IsEmpty) continue;
                rows.Add((i, result.Coverage.Total, Rank(filter.Order, result, doc)));
                total += result.Coverage.Total;
                visit?.Invoke(new(e.Metadata, result.Items));
            }
            if (timedOut)
            {
                // Only whole charts enter the checkpoint. Retry a cancelled chart from
                // its start, and never expose a provisional top-N as a global ranking.
                if (visit == null)
                {
                    next = new(Header.ChartContentHash, Generation, id + "/scan", session, ordinal, expires);
                    _cache.Set(next, new Ranking([.. rows], verified, skipped, unknown, total), 512 + rows.Count * 16);
                }
                var partial = new CoverageInfo(0, 0, 0, plan.Version, total, true, false, false,
                    eligible, verified, skipped, eligible - verified - skipped);
                return new(EvidenceStatus.Partial, partial, rows.Count, [], next);
            }
            ranking = new([.. rows.OrderByDescending(x => x.Score).ThenBy(x => Entries[x.Index].Key.SongId)
                .ThenBy(x => Entries[x.Index].Key.DiffIdx).ThenBy(x => Entries[x.Index].Key.Side)
                .ThenBy(x => Entries[x.Index].Key.RelativeFile, StringComparer.Ordinal)], verified, skipped, unknown, total);
            if (visit == null && unknown == 0 && _damaged.IsEmpty)
                _cache.Set(id, ranking, 512 + rows.Count * 16);
        }
        if (visit == null)
        {
            if (!resume && cursor != null && offset >= ranking.Rows.Length) return Ma2SearchResult.Empty(EvidenceStatus.Stale);
            // Keep the original rank positions even when an entry becomes unreadable.
            // A corrupt block consumes its position. A cancelled scan does not.
            var position = offset;
            foreach (var (i, count, score) in ranking.Rows.Skip(offset).Take(limit))
            {
                if (Expired()) { timedOut = true; break; }
                var doc = TryDecode(i);
                var r = doc == null ? null : Ma2Matcher.MatchChart(doc, plan, timer.Token);
                if (r != null && Expired()) { timedOut = true; break; }
                if (r == null || r.Coverage.Total != count)
                {
                    Invalidate(i);
                    _cache.Remove(id);
                    position++;
                    continue;
                }
                items.Add(new(Entries[i].Metadata, r.Items)
                {
                    Offset = position++,
                    OrderValue = !double.IsFinite(score) || filter.Order == "ratio" && score < 0 ? null
                        : filter.Order is "first" or "fastest_slide" ? -score : score
                });
            }
            if (position < ranking.Rows.Length)
                next = new(Header.ChartContentHash, Generation, id, session, position, expires);
        }
        var damaged = _damaged.IsEmpty ? [] : ranking.Rows.Where(r => _damaged.ContainsKey(r.Index)).ToArray();
        var missing = Math.Min(ranking.Verified, damaged.Length);
        ranking = ranking with { Total = ranking.Total - damaged.Sum(r => r.Count),
            Unknown = ranking.Unknown + missing, Verified = ranking.Verified - missing };
        var coverage = new CoverageInfo(0, 0, 0, plan.Version, ranking.Total, true, !timedOut && !Expired(),
            ranking.Unknown == 0, eligible, ranking.Verified, ranking.Skipped, ranking.Unknown);
        return new(coverage.Status, coverage, ranking.Rows.Length - damaged.Length, items.ToImmutable(), next)
        {
            PageStart = new(Header.ChartContentHash, Generation, id, session, offset, expires)
        };
    }
}
