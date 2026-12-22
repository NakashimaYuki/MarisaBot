using System.Collections.Concurrent;
using System.IO.Compression;
using System.Text;
using Marisa.Plugin.Shared.MaiMaiDx;
using Marisa.Plugin.Shared.Util.SongDb;
using Newtonsoft.Json;
using NLog;

namespace Marisa.Plugin.Shared.Util;

/// <summary>
///     Compact per-chart snapshot entry stored inside a gzipped player snapshot file.
/// </summary>
public readonly record struct CompactChartSnapshotEntry(
    [property: JsonProperty("s")] long SongId,
    [property: JsonProperty("l")] int LevelIdx,
    [property: JsonProperty("a")] int Ach10000,
    [property: JsonProperty("d")] int DxScore,
    [property: JsonProperty("c")] byte FcByte,
    [property: JsonProperty("f")] byte FsByte)
{
    [JsonIgnore]
    public double Achievement => Ach10000 / 10000.0;
}

/// <summary>
///     Serialized player snapshot document persisted as <c>{DataRoot}\snapshots\{game}\{qq}.json.gz</c>.
/// </summary>
public sealed class PlayerSnapshotDocument
{
    [JsonProperty("v")]
    public int Version { get; set; } = 1;

    [JsonProperty("g")]
    public string Game { get; set; } = "";

    [JsonProperty("q")]
    public long Qq { get; set; }

    [JsonProperty("t")]
    public DateTimeOffset CapturedAtUtc { get; set; }

    [JsonProperty("r")]
    public int Rating { get; set; }

    [JsonProperty("src", NullValueHandling = NullValueHandling.Ignore)]
    public string? Source { get; set; }

    [JsonProperty("e")]
    public List<CompactChartSnapshotEntry> Entries { get; set; } = [];
}

/// <summary>
///     A B50 chart that newly entered the player's B50 or improved since the previous snapshot.
/// </summary>
public sealed record MaiMaiB50DiffEntry(
    long SongId,
    string Title,
    int LevelIdx,
    double Constant,
    bool IsNewEntry,
    bool IsNewB15,
    double? PreviousAchievement,
    double CurrentAchievement,
    int? PreviousRating,
    int CurrentRating,
    int DeltaRating,
    string Fc,
    string Fs,
    int DxScore,
    long MaxDxScore,
    int DxStar);

/// <summary>
///     A notable non-B50 improvement (e.g. new AP+/AP/SSS+/SSS/FC+/FC/FDX+/FDX or major achievement jump).
/// </summary>
public sealed record MaiMaiHighlightImprovement(
    long SongId,
    string Title,
    int LevelIdx,
    double Constant,
    double? PreviousAchievement,
    double CurrentAchievement,
    string? PreviousFc,
    string CurrentFc,
    string? PreviousFs,
    string CurrentFs,
    int PreviousDxScore,
    int CurrentDxScore,
    string Reason);

/// <summary>
///     Structured session diff between a player's previous full-chart snapshot and current scores / B50.
/// </summary>
public sealed record MaiMaiSessionDiff(
    int PreviousRating,
    int CurrentRating,
    int DeltaRating,
    int B35Rating,
    int B15Rating,
    IReadOnlyList<MaiMaiB50DiffEntry> NewB50Entries,
    IReadOnlyList<MaiMaiB50DiffEntry> ImprovedB50Entries,
    IReadOnlyList<MaiMaiHighlightImprovement> OtherHighlightImprovements,
    int ChangedChartCount,
    bool IsBaseline,
    bool IsCircuitBroken,
    string? CircuitBreakReason,
    DateTimeOffset? PreviousCapturedAtUtc,
    DateTimeOffset CurrentCapturedAtUtc);

/// <summary>
///     Persists compact gzipped full-chart player snapshots under <c>{DataRoot}\snapshots\{game}\{qq}.json.gz</c>,
///     with per-user locking, write throttling, atomic writes, cold-start baseline handling, and comeback circuit breaking.
/// </summary>
public sealed class PlayerSnapshotStore
{
    public const string DefaultFallbackDataRoot = @"E:\MarisaBot-data";
    public static readonly TimeSpan DefaultWriteThrottle = TimeSpan.FromMinutes(5);
    public static readonly TimeSpan DefaultComebackGapThreshold = TimeSpan.FromDays(14);
    public const int DefaultMaxChangedChartsBeforeCircuitBreak = 30;

    private static readonly Logger Logger = LogManager.GetCurrentClassLogger();
    private static readonly Encoding Utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);

    public static PlayerSnapshotStore Default { get; } = new();

    private readonly string _dataRoot;
    private readonly TimeProvider _timeProvider;
    private readonly TimeSpan _writeThrottle;
    private readonly ConcurrentDictionary<(string Game, long Qq), SemaphoreSlim> _userLocks = new();
    private readonly ConcurrentDictionary<(string Game, long Qq), DateTimeOffset> _lastWriteUtc = new();

    public PlayerSnapshotStore(
        string? dataRoot = null,
        TimeProvider? timeProvider = null,
        TimeSpan? writeThrottle = null)
    {
        _dataRoot = string.IsNullOrWhiteSpace(dataRoot)
            ? ResolveDefaultDataRoot()
            : Path.GetFullPath(dataRoot.Trim());
        _timeProvider = timeProvider ?? TimeProvider.System;
        _writeThrottle = writeThrottle ?? DefaultWriteThrottle;
    }

    public string DataRoot => _dataRoot;

    public static string ResolveDefaultDataRoot()
    {
        var envRoot = Environment.GetEnvironmentVariable("MARISA_DATA_ROOT");
        if (!string.IsNullOrWhiteSpace(envRoot))
        {
            return Path.GetFullPath(envRoot.Trim());
        }

        return DefaultFallbackDataRoot;
    }

    public string GetSnapshotPath(string game, long qq)
    {
        var normalizedGame = NormalizeGameName(game);
        if (qq <= 0) throw new ArgumentOutOfRangeException(nameof(qq), "QQ must be positive.");
        return Path.Combine(_dataRoot, "snapshots", normalizedGame, $"{qq}.json.gz");
    }

    public async Task<PlayerSnapshotDocument?> TryLoadAsync(
        string game,
        long qq,
        CancellationToken cancellationToken = default)
    {
        var normalizedGame = NormalizeGameName(game);
        var path = GetSnapshotPath(normalizedGame, qq);
        var gate = GetUserLock(normalizedGame, qq);

        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return await ReadDocumentUnsafeAsync(path, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            gate.Release();
        }
    }

    /// <summary>
    ///     Atomically writes a gzipped snapshot for <paramref name="snapshot" />.
    ///     Returns <c>false</c> when skipped by the per-user write throttle (unless <paramref name="forceWrite" /> is true).
    /// </summary>
    public async Task<bool> SaveAsync(
        PlayerSnapshotDocument snapshot,
        bool forceWrite = false,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        var normalizedGame = NormalizeGameName(snapshot.Game);
        var path = GetSnapshotPath(normalizedGame, snapshot.Qq);
        var key = (normalizedGame, snapshot.Qq);
        var gate = GetUserLock(normalizedGame, snapshot.Qq);

        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var now = _timeProvider.GetUtcNow();
            if (!forceWrite &&
                _writeThrottle > TimeSpan.Zero &&
                _lastWriteUtc.TryGetValue(key, out var lastWrite) &&
                now - lastWrite < _writeThrottle)
            {
                return false;
            }

            var toPersist = new PlayerSnapshotDocument
            {
                Version = snapshot.Version <= 0 ? 1 : snapshot.Version,
                Game = normalizedGame,
                Qq = snapshot.Qq,
                CapturedAtUtc = snapshot.CapturedAtUtc == default ? now : snapshot.CapturedAtUtc.ToUniversalTime(),
                Rating = snapshot.Rating,
                Source = snapshot.Source,
                Entries = snapshot.Entries ?? []
            };

            await WriteDocumentAtomicallyUnsafeAsync(path, toPersist, cancellationToken).ConfigureAwait(false);
            _lastWriteUtc[key] = now;
            return true;
        }
        finally
        {
            gate.Release();
        }
    }

    /// <summary>
    ///     Builds a compact snapshot document from a MaiMai full-chart score collection.
    /// </summary>
    public static PlayerSnapshotDocument BuildMaiMaiDocument(
        long qq,
        IEnumerable<SongScore> scores,
        int rating,
        DateTimeOffset capturedAtUtc,
        string? source = null,
        string game = "maimai")
    {
        ArgumentNullException.ThrowIfNull(scores);
        var normalizedGame = NormalizeGameName(game);
        var deduped = new Dictionary<(long SongId, int LevelIdx), CompactChartSnapshotEntry>();

        foreach (var score in scores)
        {
            var entry = ToCompactEntry(score);
            var key = (entry.SongId, entry.LevelIdx);
            if (!deduped.TryGetValue(key, out var existing) || IsBetterOrEqualEntry(entry, existing))
            {
                deduped[key] = entry;
            }
        }

        var ordered = deduped.Values
            .OrderBy(e => e.SongId)
            .ThenBy(e => e.LevelIdx)
            .ToList();

        return new PlayerSnapshotDocument
        {
            Version = 1,
            Game = normalizedGame,
            Qq = qq,
            CapturedAtUtc = capturedAtUtc.ToUniversalTime(),
            Rating = rating,
            Source = source,
            Entries = ordered
        };
    }

    public static CompactChartSnapshotEntry ToCompactEntry(SongScore score)
    {
        ArgumentNullException.ThrowIfNull(score);
        return new CompactChartSnapshotEntry(
            SongId: score.Id,
            LevelIdx: score.LevelIdx,
            Ach10000: EncodeAchievement(score.Achievement),
            DxScore: score.DxScore,
            FcByte: EncodeFc(score.Fc),
            FsByte: EncodeFs(score.Fs));
    }

    public static int EncodeAchievement(double achievement) =>
        (int)Math.Round(achievement * 10000.0, MidpointRounding.AwayFromZero);

    public static byte EncodeFc(string? fc)
    {
        if (string.IsNullOrWhiteSpace(fc)) return 0;
        return fc.Trim().ToLowerInvariant() switch
        {
            "fc" => 1,
            "fcp" or "fc+" => 2,
            "ap" => 3,
            "app" or "ap+" => 4,
            _ => 0
        };
    }

    public static string DecodeFc(byte fcByte) => fcByte switch
    {
        1 => "fc",
        2 => "fcp",
        3 => "ap",
        4 => "app",
        _ => ""
    };

    public static byte EncodeFs(string? fs)
    {
        if (string.IsNullOrWhiteSpace(fs)) return 0;
        return fs.Trim().ToLowerInvariant() switch
        {
            "sync" => 1,
            "fs" => 2,
            "fsp" or "fs+" => 3,
            "fsd" or "fdx" => 4,
            "fsdp" or "fdxp" or "fdx+" => 5,
            _ => 0
        };
    }

    public static string DecodeFs(byte fsByte) => fsByte switch
    {
        1 => "sync",
        2 => "fs",
        3 => "fsp",
        4 => "fsd",
        5 => "fsdp",
        _ => ""
    };

    /// <summary>
    ///     Computes a MaiMai session diff between an optional previous snapshot and the current full score list + B50.
    ///     Handles cold-start baseline and comeback circuit-breaker (&gt; 14 days OR &gt; 30 changed charts).
    /// </summary>
    public static MaiMaiSessionDiff ComputeMaiMaiDiff(
        PlayerSnapshotDocument? previousSnapshot,
        IReadOnlyDictionary<(long Id, int LevelIdx), SongScore> currentScores,
        DxRating currentB50,
        SongDb<MaiMaiSong>? songDb,
        DateTimeOffset currentCapturedAtUtc,
        TimeSpan? comebackGapThreshold = null,
        int maxChangedChartsBeforeCircuitBreak = DefaultMaxChangedChartsBeforeCircuitBreak)
    {
        ArgumentNullException.ThrowIfNull(currentScores);
        ArgumentNullException.ThrowIfNull(currentB50);

        var songsById = songDb?.SongIndexer;
        return ComputeMaiMaiDiff(
            previousSnapshot,
            currentScores,
            currentB50,
            songsById,
            currentCapturedAtUtc,
            comebackGapThreshold,
            maxChangedChartsBeforeCircuitBreak);
    }

    public static MaiMaiSessionDiff ComputeMaiMaiDiff(
        PlayerSnapshotDocument? previousSnapshot,
        IReadOnlyDictionary<(long Id, int LevelIdx), SongScore> currentScores,
        DxRating currentB50,
        IReadOnlyDictionary<long, MaiMaiSong>? songsById,
        DateTimeOffset currentCapturedAtUtc,
        TimeSpan? comebackGapThreshold = null,
        int maxChangedChartsBeforeCircuitBreak = DefaultMaxChangedChartsBeforeCircuitBreak)
    {
        ArgumentNullException.ThrowIfNull(currentScores);
        ArgumentNullException.ThrowIfNull(currentB50);

        var oldB35 = currentB50.OldScores ?? [];
        var newB15 = currentB50.NewScores ?? [];
        var b35Rating = oldB35.Sum(s => s.Rating);
        var b15Rating = newB15.Sum(s => s.Rating);
        var currentRating = b35Rating + b15Rating;
        var nowUtc = currentCapturedAtUtc.ToUniversalTime();

        if (previousSnapshot is null)
        {
            return new MaiMaiSessionDiff(
                PreviousRating: currentRating,
                CurrentRating: currentRating,
                DeltaRating: 0,
                B35Rating: b35Rating,
                B15Rating: b15Rating,
                NewB50Entries: [],
                ImprovedB50Entries: [],
                OtherHighlightImprovements: [],
                ChangedChartCount: 0,
                IsBaseline: true,
                IsCircuitBroken: false,
                CircuitBreakReason: null,
                PreviousCapturedAtUtc: null,
                CurrentCapturedAtUtc: nowUtc);
        }

        var prevMap = new Dictionary<(long SongId, int LevelIdx), CompactChartSnapshotEntry>(previousSnapshot.Entries.Count);
        foreach (var entry in previousSnapshot.Entries)
        {
            prevMap[(entry.SongId, entry.LevelIdx)] = entry;
        }

        var changedChartCount = 0;
        foreach (var (key, score) in currentScores)
        {
            var curr = ToCompactEntry(score);
            if (!prevMap.TryGetValue(key, out var prev) ||
                curr.Ach10000 != prev.Ach10000 ||
                curr.DxScore != prev.DxScore ||
                curr.FcByte != prev.FcByte ||
                curr.FsByte != prev.FsByte)
            {
                changedChartCount++;
            }
        }

        var prevRating = previousSnapshot.Rating;
        var deltaRating = currentRating - prevRating;
        var prevCapturedAt = previousSnapshot.CapturedAtUtc.ToUniversalTime();
        var elapsed = nowUtc - prevCapturedAt;
        var gapThreshold = comebackGapThreshold ?? DefaultComebackGapThreshold;

        var isGapExceeded = elapsed > gapThreshold;
        var isCountExceeded = changedChartCount > maxChangedChartsBeforeCircuitBreak;
        if (isGapExceeded || isCountExceeded)
        {
            var elapsedDays = Math.Max(0, (int)Math.Floor(elapsed.TotalDays));
            var reason = isGapExceeded && isCountExceeded
                ? $"距上次记录已过 {elapsedDays} 天且变动曲目达 {changedChartCount} 首，已折叠为简要汇总"
                : isGapExceeded
                    ? $"距上次记录已过 {elapsedDays} 天（超过 {(int)gapThreshold.TotalDays} 天），已折叠为简要汇总"
                    : $"本次变动曲目达 {changedChartCount} 首（超过 {maxChangedChartsBeforeCircuitBreak} 首），已折叠为简要汇总";

            return new MaiMaiSessionDiff(
                PreviousRating: prevRating,
                CurrentRating: currentRating,
                DeltaRating: deltaRating,
                B35Rating: b35Rating,
                B15Rating: b15Rating,
                NewB50Entries: [],
                ImprovedB50Entries: [],
                OtherHighlightImprovements: [],
                ChangedChartCount: changedChartCount,
                IsBaseline: false,
                IsCircuitBroken: true,
                CircuitBreakReason: reason,
                PreviousCapturedAtUtc: prevCapturedAt,
                CurrentCapturedAtUtc: nowUtc);
        }

        var prevB50 = ReconstructPreviousB50(previousSnapshot.Entries, songsById);
        var newB50Entries = new List<MaiMaiB50DiffEntry>();
        var improvedB50Entries = new List<MaiMaiB50DiffEntry>();
        var b50ReportedKeys = new HashSet<(long SongId, int LevelIdx)>();

        void ProcessB50Slice(IReadOnlyList<SongScore> slice, bool isNewB15)
        {
            foreach (var score in slice)
            {
                var key = (score.Id, score.LevelIdx);
                var song = songsById is not null && songsById.TryGetValue(score.Id, out var foundSong) ? foundSong : null;
                var ds = ResolveConstant(score, song);
                var currRa = score.Rating;
                var currAch10000 = EncodeAchievement(score.Achievement);
                var currFcByte = EncodeFc(score.Fc);
                var currFsByte = EncodeFs(score.Fs);
                var maxDx = ResolveMaxDx(score, song);
                var dxStar = PlateData.DxScoreStar(score.DxScore, maxDx);
                var title = ResolveTitle(score, song);

                var hasPrev = prevMap.TryGetValue(key, out var prev);
                var prevAch = hasPrev ? prev.Achievement : (double?)null;
                var prevRa = hasPrev ? SongScore.Ra(prev.Achievement, ds, DecodeFc(prev.FcByte)) : (int?)null;

                var wasInPrevB50 = prevB50 is not null
                    ? prevB50.Keys.Contains(key)
                    : hasPrev;

                var hasScoreChange = !hasPrev ||
                                     currAch10000 > prev.Ach10000 ||
                                     currRa > (prevRa ?? 0) ||
                                     currFcByte > prev.FcByte ||
                                     currFsByte > prev.FsByte ||
                                     score.DxScore > prev.DxScore;

                if (!hasScoreChange) continue;

                if (!wasInPrevB50)
                {
                    var baselineRa = prevB50 is not null
                        ? Math.Max(isNewB15 ? prevB50.B15FloorRa : prevB50.B35FloorRa, prevRa ?? 0)
                        : (prevRa ?? 0);
                    var item = new MaiMaiB50DiffEntry(
                        SongId: score.Id,
                        Title: title,
                        LevelIdx: score.LevelIdx,
                        Constant: ds,
                        IsNewEntry: true,
                        IsNewB15: isNewB15,
                        PreviousAchievement: prevAch,
                        CurrentAchievement: Math.Round(score.Achievement, 4),
                        PreviousRating: prevRa,
                        CurrentRating: currRa,
                        DeltaRating: Math.Max(0, currRa - baselineRa),
                        Fc: score.Fc ?? "",
                        Fs: score.Fs ?? "",
                        DxScore: score.DxScore,
                        MaxDxScore: maxDx,
                        DxStar: dxStar);
                    newB50Entries.Add(item);
                    b50ReportedKeys.Add(key);
                }
                else
                {
                    var item = new MaiMaiB50DiffEntry(
                        SongId: score.Id,
                        Title: title,
                        LevelIdx: score.LevelIdx,
                        Constant: ds,
                        IsNewEntry: false,
                        IsNewB15: isNewB15,
                        PreviousAchievement: prevAch,
                        CurrentAchievement: Math.Round(score.Achievement, 4),
                        PreviousRating: prevRa,
                        CurrentRating: currRa,
                        DeltaRating: Math.Max(0, currRa - (prevRa ?? 0)),
                        Fc: score.Fc ?? "",
                        Fs: score.Fs ?? "",
                        DxScore: score.DxScore,
                        MaxDxScore: maxDx,
                        DxStar: dxStar);
                    improvedB50Entries.Add(item);
                    b50ReportedKeys.Add(key);
                }
            }
        }

        ProcessB50Slice(newB15, isNewB15: true);
        ProcessB50Slice(oldB35, isNewB15: false);

        newB50Entries.Sort((a, b) =>
        {
            var cmp = b.DeltaRating.CompareTo(a.DeltaRating);
            if (cmp != 0) return cmp;
            cmp = b.CurrentRating.CompareTo(a.CurrentRating);
            return cmp != 0 ? cmp : a.SongId.CompareTo(b.SongId);
        });

        improvedB50Entries.Sort((a, b) =>
        {
            var cmp = b.DeltaRating.CompareTo(a.DeltaRating);
            if (cmp != 0) return cmp;
            cmp = b.CurrentAchievement.CompareTo(a.CurrentAchievement);
            return cmp != 0 ? cmp : a.SongId.CompareTo(b.SongId);
        });

        var highlights = new List<(int Priority, MaiMaiHighlightImprovement Item)>();
        foreach (var (key, score) in currentScores)
        {
            if (score.Id >= 100000 || b50ReportedKeys.Contains(key)) continue;

            var hasPrev = prevMap.TryGetValue(key, out var prev);
            var currAch10000 = EncodeAchievement(score.Achievement);
            var currFcByte = EncodeFc(score.Fc);
            var currFsByte = EncodeFs(score.Fs);

            var prevAch = hasPrev ? prev.Achievement : 0.0;
            var prevFcByte = hasPrev ? prev.FcByte : (byte)0;
            var prevFsByte = hasPrev ? prev.FsByte : (byte)0;
            var prevDx = hasPrev ? prev.DxScore : 0;

            if (hasPrev &&
                currAch10000 <= prev.Ach10000 &&
                currFcByte <= prevFcByte &&
                currFsByte <= prevFsByte &&
                score.DxScore <= prevDx)
            {
                continue;
            }

            var (priority, reason) = ClassifyHighlight(
                prevAch,
                score.Achievement,
                prevFcByte,
                currFcByte,
                prevFsByte,
                currFsByte);

            if (priority <= 0 || reason is null) continue;

            var song = songsById is not null && songsById.TryGetValue(score.Id, out var foundSong) ? foundSong : null;
            highlights.Add((priority, new MaiMaiHighlightImprovement(
                SongId: score.Id,
                Title: ResolveTitle(score, song),
                LevelIdx: score.LevelIdx,
                Constant: ResolveConstant(score, song),
                PreviousAchievement: hasPrev ? prev.Achievement : null,
                CurrentAchievement: Math.Round(score.Achievement, 4),
                PreviousFc: hasPrev ? DecodeFc(prevFcByte) : null,
                CurrentFc: score.Fc ?? "",
                PreviousFs: hasPrev ? DecodeFs(prevFsByte) : null,
                CurrentFs: score.Fs ?? "",
                PreviousDxScore: prevDx,
                CurrentDxScore: score.DxScore,
                Reason: reason)));
        }

        var orderedHighlights = highlights
            .OrderByDescending(x => x.Priority)
            .ThenByDescending(x => x.Item.Constant)
            .ThenByDescending(x => x.Item.CurrentAchievement)
            .ThenBy(x => x.Item.SongId)
            .Select(x => x.Item)
            .ToList();

        return new MaiMaiSessionDiff(
            PreviousRating: prevRating,
            CurrentRating: currentRating,
            DeltaRating: deltaRating,
            B35Rating: b35Rating,
            B15Rating: b15Rating,
            NewB50Entries: newB50Entries,
            ImprovedB50Entries: improvedB50Entries,
            OtherHighlightImprovements: orderedHighlights,
            ChangedChartCount: changedChartCount,
            IsBaseline: false,
            IsCircuitBroken: false,
            CircuitBreakReason: null,
            PreviousCapturedAtUtc: prevCapturedAt,
            CurrentCapturedAtUtc: nowUtc);
    }

    private static (int Priority, string? Reason) ClassifyHighlight(
        double prevAch,
        double currAch,
        byte prevFc,
        byte currFc,
        byte prevFs,
        byte currFs)
    {
        if (currFc == 4 && prevFc < 4) return (100, "AP+");
        if (currFc >= 3 && prevFc < 3) return (90, "AP");
        if (currAch >= 100.5 && prevAch < 100.5) return (80, "SSS+");
        if (currAch >= 100.0 && prevAch < 100.0) return (70, "SSS");
        if (currFs == 5 && prevFs < 5) return (65, "FDX+");
        if (currFs >= 4 && prevFs < 4) return (60, "FDX");
        if (currFc >= 2 && prevFc < 2) return (50, "FC+");
        if (currFc >= 1 && prevFc < 1) return (40, "FC");
        if (prevAch > 0 && currAch - prevAch >= 0.5 && currAch >= 97.0)
            return (30, $"+{currAch - prevAch:F4}%");
        return (0, null);
    }

    private sealed record ReconstructedB50(
        HashSet<(long SongId, int LevelIdx)> Keys,
        int B35FloorRa,
        int B15FloorRa);

    private static ReconstructedB50? ReconstructPreviousB50(
        IReadOnlyList<CompactChartSnapshotEntry> entries,
        IReadOnlyDictionary<long, MaiMaiSong>? songsById)
    {
        if (songsById is null || songsById.Count == 0) return null;

        var oldCandidates = new List<(long SongId, int LevelIdx, int Ra)>();
        var newCandidates = new List<(long SongId, int LevelIdx, int Ra)>();

        foreach (var entry in entries)
        {
            if (entry.SongId >= 100000) continue;
            if (!songsById.TryGetValue(entry.SongId, out var song)) continue;
            if (entry.LevelIdx < 0 || entry.LevelIdx >= song.Constants.Count) continue;

            var ra = SongScore.Ra(entry.Achievement, song.Constants[entry.LevelIdx], DecodeFc(entry.FcByte));
            if (song.Info.IsNew)
            {
                newCandidates.Add((entry.SongId, entry.LevelIdx, ra));
            }
            else
            {
                oldCandidates.Add((entry.SongId, entry.LevelIdx, ra));
            }
        }

        var topOld = oldCandidates
            .OrderByDescending(x => x.Ra)
            .ThenByDescending(x => x.SongId)
            .Take(35)
            .ToList();

        var topNew = newCandidates
            .OrderByDescending(x => x.Ra)
            .ThenByDescending(x => x.SongId)
            .Take(15)
            .ToList();

        var keys = new HashSet<(long SongId, int LevelIdx)>(topOld.Count + topNew.Count);
        foreach (var item in topOld)
        {
            keys.Add((item.SongId, item.LevelIdx));
        }

        foreach (var item in topNew)
        {
            keys.Add((item.SongId, item.LevelIdx));
        }

        var b35FloorRa = topOld.Count >= 35 ? topOld[^1].Ra : 0;
        var b15FloorRa = topNew.Count >= 15 ? topNew[^1].Ra : 0;
        return new ReconstructedB50(keys, b35FloorRa, b15FloorRa);
    }

    private static double ResolveConstant(SongScore score, MaiMaiSong? song)
    {
        if (score.Constant > 0) return score.Constant;
        if (song is not null && score.LevelIdx >= 0 && score.LevelIdx < song.Constants.Count)
            return song.Constants[score.LevelIdx];
        return 0.0;
    }

    private static long ResolveMaxDx(SongScore score, MaiMaiSong? song)
    {
        if (score.MaxDx > 0) return score.MaxDx;
        if (song is not null && score.LevelIdx >= 0 && score.LevelIdx < song.Charts.Count)
            return song.Charts[score.LevelIdx].Notes.Sum() * 3L;
        return 0L;
    }

    private static string ResolveTitle(SongScore score, MaiMaiSong? song) =>
        !string.IsNullOrWhiteSpace(score.Title)
            ? score.Title
            : song?.Title ?? $"ID:{score.Id}";

    private static bool IsBetterOrEqualEntry(CompactChartSnapshotEntry candidate, CompactChartSnapshotEntry existing)
    {
        if (candidate.Ach10000 != existing.Ach10000) return candidate.Ach10000 > existing.Ach10000;
        if (candidate.FcByte != existing.FcByte) return candidate.FcByte > existing.FcByte;
        if (candidate.DxScore != existing.DxScore) return candidate.DxScore > existing.DxScore;
        return candidate.FsByte >= existing.FsByte;
    }

    private SemaphoreSlim GetUserLock(string normalizedGame, long qq) =>
        _userLocks.GetOrAdd((normalizedGame, qq), static _ => new SemaphoreSlim(1, 1));

    private static string NormalizeGameName(string game)
    {
        if (string.IsNullOrWhiteSpace(game))
            throw new ArgumentException("Game name cannot be empty.", nameof(game));

        var trimmed = game.Trim().ToLowerInvariant();
        foreach (var ch in trimmed)
        {
            if (!((ch is >= 'a' and <= 'z') || (ch is >= '0' and <= '9') || ch is '-' or '_'))
            {
                throw new ArgumentException($"Invalid game name '{game}'.", nameof(game));
            }
        }

        return trimmed;
    }

    private static async Task<PlayerSnapshotDocument?> ReadDocumentUnsafeAsync(string path, CancellationToken cancellationToken)
    {
        if (!File.Exists(path)) return null;

        try
        {
            await using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 4096, useAsync: true);
            await using var gzip = new GZipStream(fs, CompressionMode.Decompress);
            using var reader = new StreamReader(gzip, Utf8NoBom);
            var json = await reader.ReadToEndAsync(cancellationToken).ConfigureAwait(false);
            return JsonConvert.DeserializeObject<PlayerSnapshotDocument>(json);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            Logger.Warn("Failed to read player snapshot {0} ({1}: {2})", path, ex.GetType().Name, ex.Message);
            return null;
        }
    }

    private static async Task WriteDocumentAtomicallyUnsafeAsync(
        string path,
        PlayerSnapshotDocument document,
        CancellationToken cancellationToken)
    {
        var dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrWhiteSpace(dir))
        {
            Directory.CreateDirectory(dir);
        }

        var tmpPath = $"{path}.{Guid.NewGuid():N}.tmp";
        try
        {
            var json = JsonConvert.SerializeObject(document, Formatting.None);
            var payload = Utf8NoBom.GetBytes(json);

            await using (var fs = new FileStream(tmpPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, useAsync: true))
            await using (var gzip = new GZipStream(fs, CompressionLevel.Optimal, leaveOpen: false))
            {
                await gzip.WriteAsync(payload, cancellationToken).ConfigureAwait(false);
                await gzip.FlushAsync(cancellationToken).ConfigureAwait(false);
            }

            File.Move(tmpPath, path, overwrite: true);
        }
        catch
        {
            try
            {
                if (File.Exists(tmpPath)) File.Delete(tmpPath);
            }
            catch
            {
                // Best-effort cleanup of temp file.
            }

            throw;
        }
    }
}
