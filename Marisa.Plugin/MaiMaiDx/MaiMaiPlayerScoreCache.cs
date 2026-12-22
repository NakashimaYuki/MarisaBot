using System.Globalization;
using System.Text;
using Marisa.Configuration;
using Marisa.Plugin.Shared.MaiMaiDx;
using Marisa.Plugin.Shared.Util;
using Marisa.Plugin.Shared.Util.SongDb;
using Newtonsoft.Json;
using NLog;

namespace Marisa.Plugin.MaiMaiDx;

public sealed record MaiMaiSnapshotScore(
    [property: JsonProperty("songId")] long SongId,
    [property: JsonProperty("title")] string Title,
    [property: JsonProperty("type")] string Type,
    [property: JsonProperty("levelIndex")] int LevelIndex,
    [property: JsonProperty("diff")] string Diff,
    [property: JsonProperty("level")] string Level,
    [property: JsonProperty("ds")] double Ds,
    [property: JsonProperty("ach")] double Ach,
    [property: JsonProperty("ra")] int Ra,
    [property: JsonProperty("fc")] string Fc,
    [property: JsonProperty("fs")] string Fs,
    [property: JsonProperty("dxScore")] int DxScore,
    [property: JsonProperty("maxDxScore")] long MaxDxScore,
    [property: JsonProperty("isNew")] bool IsNew);

public sealed record MaiMaiB50Summary(
    [property: JsonProperty("b35Sum")] int B35Sum,
    [property: JsonProperty("b15Sum")] int B15Sum,
    [property: JsonProperty("totalRa")] int TotalRa,
    [property: JsonProperty("b35Count")] int B35Count,
    [property: JsonProperty("b15Count")] int B15Count,
    [property: JsonProperty("b35MinRa")] int B35MinRa,
    [property: JsonProperty("b35MaxRa")] int B35MaxRa,
    [property: JsonProperty("b15MinRa")] int B15MinRa,
    [property: JsonProperty("b15MaxRa")] int B15MaxRa,
    [property: JsonProperty("b35ApCount")] int B35ApCount,
    [property: JsonProperty("b15ApCount")] int B15ApCount,
    [property: JsonProperty("b35AvgDs")] double B35AvgDs,
    [property: JsonProperty("b15AvgDs")] double B15AvgDs);

public sealed record MaiMaiB50Snapshot(
    [property: JsonProperty("location")] long Location,
    [property: JsonProperty("botMessageId")] long BotMessageId,
    [property: JsonProperty("targetQq")] long? TargetQq,
    [property: JsonProperty("targetUsername")] string? TargetUsername,
    [property: JsonProperty("nickname")] string Nickname,
    [property: JsonProperty("source")] string Source,
    [property: JsonProperty("filterTitle")] string? FilterTitle,
    [property: JsonProperty("merged")] bool Merged,
    [property: JsonProperty("oldScores")] IReadOnlyList<MaiMaiSnapshotScore> OldScores,
    [property: JsonProperty("newScores")] IReadOnlyList<MaiMaiSnapshotScore> NewScores,
    [property: JsonProperty("summary")] MaiMaiB50Summary Summary,
    [property: JsonProperty("createdAt")] DateTimeOffset CreatedAt,
    [property: JsonProperty("lastAccessedAt")] DateTimeOffset LastAccessedAt)
{
    [JsonIgnore]
    public bool IsFiltered => !string.IsNullOrWhiteSpace(FilterTitle);

    public static MaiMaiB50Snapshot FromDxRating(
        long location,
        long botMessageId,
        long? targetQq,
        string? targetUsername,
        string source,
        DxRating rating,
        SongDb<MaiMaiSong>? songDb,
        DateTimeOffset now,
        string? filterTitleOverride = null)
    {
        var oldList = (rating.OldScores ?? [])
            .Select(s => ToSnapshotScore(s, songDb, defaultIsNew: false))
            .ToList();
        var newList = (rating.NewScores ?? [])
            .Select(s => ToSnapshotScore(s, songDb, defaultIsNew: true))
            .ToList();

        var summary = ComputeSummary(oldList, newList);
        var effectiveTitle = !string.IsNullOrWhiteSpace(filterTitleOverride)
            ? filterTitleOverride.Trim()
            : string.IsNullOrWhiteSpace(rating.Title) ? null : rating.Title.Trim();

        // Username queries do not belong to a QQ account; clear TargetQq to prevent misattribution.
        var normalizedUsername = string.IsNullOrWhiteSpace(targetUsername) ? null : targetUsername.Trim();
        var normalizedQq = normalizedUsername is not null ? null : targetQq;

        return new MaiMaiB50Snapshot(
            Location: location,
            BotMessageId: botMessageId,
            TargetQq: normalizedQq,
            TargetUsername: normalizedUsername,
            Nickname: rating.Nickname ?? normalizedUsername ?? (normalizedQq?.ToString(CultureInfo.InvariantCulture) ?? "未知玩家"),
            Source: string.IsNullOrWhiteSpace(source) ? "DivingFish" : source,
            FilterTitle: effectiveTitle,
            Merged: rating.Merged,
            OldScores: oldList,
            NewScores: newList,
            Summary: summary,
            CreatedAt: now,
            LastAccessedAt: now);
    }

    public static MaiMaiB50Summary ComputeSummary(
        IReadOnlyList<MaiMaiSnapshotScore> oldScores,
        IReadOnlyList<MaiMaiSnapshotScore> newScores)
    {
        var b35Sum = oldScores.Sum(s => s.Ra);
        var b15Sum = newScores.Sum(s => s.Ra);
        var b35Min = oldScores.Count > 0 ? oldScores.Min(s => s.Ra) : 0;
        var b35Max = oldScores.Count > 0 ? oldScores.Max(s => s.Ra) : 0;
        var b15Min = newScores.Count > 0 ? newScores.Min(s => s.Ra) : 0;
        var b15Max = newScores.Count > 0 ? newScores.Max(s => s.Ra) : 0;
        var b35Ap = oldScores.Count(s => PlateData.FcLevel(s.Fc) >= 3);
        var b15Ap = newScores.Count(s => PlateData.FcLevel(s.Fc) >= 3);
        var b35AvgDs = oldScores.Count > 0 ? Math.Round(oldScores.Average(s => s.Ds), 2) : 0.0;
        var b15AvgDs = newScores.Count > 0 ? Math.Round(newScores.Average(s => s.Ds), 2) : 0.0;

        return new MaiMaiB50Summary(
            B35Sum: b35Sum,
            B15Sum: b15Sum,
            TotalRa: b35Sum + b15Sum,
            B35Count: oldScores.Count,
            B15Count: newScores.Count,
            B35MinRa: b35Min,
            B35MaxRa: b35Max,
            B15MinRa: b15Min,
            B15MaxRa: b15Max,
            B35ApCount: b35Ap,
            B15ApCount: b15Ap,
            B35AvgDs: b35AvgDs,
            B15AvgDs: b15AvgDs);
    }

    public static MaiMaiSnapshotScore ToSnapshotScore(
        SongScore score,
        SongDb<MaiMaiSong>? songDb,
        bool defaultIsNew)
    {
        var song = songDb?.GetSongById(score.Id);
        var maxDx = score.MaxDx > 0
            ? score.MaxDx
            : (song is not null && score.LevelIdx >= 0 && score.LevelIdx < song.Charts.Count
                ? song.Charts[score.LevelIdx].Notes.Sum() * 3
                : 0L);
        var isNew = song?.Info.IsNew ?? defaultIsNew;
        var ds = score.Constant > 0
            ? score.Constant
            : (song is not null && score.LevelIdx >= 0 && score.LevelIdx < song.Constants.Count
                ? song.Constants[score.LevelIdx]
                : 0.0);
        var level = !string.IsNullOrWhiteSpace(score.Level)
            ? score.Level
            : (song is not null && score.LevelIdx >= 0 && score.LevelIdx < song.Levels.Count
                ? song.Levels[score.LevelIdx]
                : "");

        return new MaiMaiSnapshotScore(
            SongId: score.Id,
            Title: string.IsNullOrWhiteSpace(score.Title) ? (song?.Title ?? $"ID:{score.Id}") : score.Title,
            Type: string.IsNullOrWhiteSpace(score.Type) ? (song?.Type ?? (score.Id >= 10000 && score.Id < 100000 ? "DX" : "SD")) : score.Type,
            LevelIndex: score.LevelIdx,
            Diff: FormatDiffName(score.LevelIdx),
            Level: level,
            Ds: ds,
            Ach: Math.Round(score.Achievement, 4),
            Ra: score.Rating,
            Fc: score.Fc ?? "",
            Fs: score.Fs ?? "",
            DxScore: score.DxScore,
            MaxDxScore: maxDx,
            IsNew: isNew);
    }

    public static string FormatDiffName(int levelIdx) => levelIdx switch
    {
        0 => "Basic",
        1 => "Advanced",
        2 => "Expert",
        3 => "Master",
        4 => "Re:Master",
        _ => $"Lv{levelIdx}"
    };

    public string FormatPromptMetadata()
    {
        var kind = IsFiltered ? $"条件B50({FilterTitle})" : "标准B50";
        var s = Summary;
        var breakdown = Merged || s.B15Count == 0
            ? $"合计 {s.B35Count} 首，Rating {s.TotalRa}（范围 {s.B35MinRa}~{s.B35MaxRa}，AP {s.B35ApCount} 首）"
            : $"总 Rating {s.TotalRa}（B35: {s.B35Sum} [{s.B35Count}首, 地板 {s.B35MinRa}, 最高 {s.B35MaxRa}, AP {s.B35ApCount}首]；B15: {s.B15Sum} [{s.B15Count}首, 地板 {s.B15MinRa}, 最高 {s.B15MaxRa}, AP {s.B15ApCount}首]）";

        return $"玩家: {Nickname}（来源: {Source}，类型: {kind}）\n" +
               $"{breakdown}\n" +
               "完整精确数据已就绪，请优先调用 get_player_maimai_b50 或 query_player_maimai_scores 核对具体曲目与全账号数据，切勿靠肉眼数图或凭印象估算。";
    }

    public BotCardSnapshot ToBotCardSnapshot()
    {
        var title = IsFiltered ? $"舞萌DX 条件B50({FilterTitle})" : "舞萌DX B50";
        var s = Summary;
        var sb = new StringBuilder(512);
        sb.Append($"玩家: {Nickname} | 来源: {Source} | 类型: {(IsFiltered ? $"条件B50({FilterTitle})" : "标准B50")}");
        if (Merged || s.B15Count == 0)
        {
            sb.AppendLine()
              .Append($"总计: {s.B35Count} 首, Rating {s.TotalRa} (范围 {s.B35MinRa}~{s.B35MaxRa}, AP {s.B35ApCount} 首, 均定 {s.B35AvgDs:F2})");
        }
        else
        {
            sb.AppendLine()
              .Append($"总 Rating: {s.TotalRa} | B35: {s.B35Sum} ({s.B35Count}首, 地板 {s.B35MinRa}, 最高 {s.B35MaxRa}, AP {s.B35ApCount}, 均定 {s.B35AvgDs:F2}) | B15: {s.B15Sum} ({s.B15Count}首, 地板 {s.B15MinRa}, 最高 {s.B15MaxRa}, AP {s.B15ApCount}, 均定 {s.B15AvgDs:F2})");
        }

        if (OldScores.Count > 0)
        {
            sb.AppendLine().Append(Merged ? "前列曲目: " : "B35前列: ");
            sb.Append(string.Join("；", OldScores.Take(8).Select(FormatCompactScore)));
        }

        if (!Merged && NewScores.Count > 0)
        {
            sb.AppendLine().Append("B15前列: ");
            sb.Append(string.Join("；", NewScores.Take(5).Select(FormatCompactScore)));
        }

        var extra = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["source"] = Source,
            ["totalRa"] = s.TotalRa.ToString(CultureInfo.InvariantCulture),
            ["merged"] = Merged ? "true" : "false"
        };
        if (!string.IsNullOrWhiteSpace(TargetUsername)) extra["targetUsername"] = TargetUsername;
        if (!string.IsNullOrWhiteSpace(FilterTitle)) extra["filterTitle"] = FilterTitle;

        return new BotCardSnapshot(
            Kind: BotCardKind.MaiMaiB50,
            Game: "maimai",
            OwnerQq: TargetQq,
            OwnerName: Nickname,
            Title: title,
            StructuredSummary: sb.ToString(),
            CapturedAtUtc: CreatedAt.ToUniversalTime(),
            ExtraData: extra,
            Payload: this);
    }

    private static string FormatCompactScore(MaiMaiSnapshotScore sc)
    {
        var badges = string.Join("/", new[] { sc.Fc, sc.Fs }.Where(x => !string.IsNullOrWhiteSpace(x)));
        var badgePart = string.IsNullOrEmpty(badges) ? "" : $" [{badges}]";
        return $"{sc.Title}({sc.Diff} {sc.Ds:F1}) {sc.Ach:F4}% Ra:{sc.Ra}{badgePart}";
    }
}

public sealed record MaiMaiPlayerTarget(
    long? Qq,
    string? Username,
    bool IsSelf,
    string ResolvedKind)
{
    public string CacheKey => !string.IsNullOrWhiteSpace(Username)
        ? $"user:{Username.Trim().ToLowerInvariant()}"
        : $"qq:{Qq ?? 0}";
}

public sealed record MaiMaiPlayerScoreDataset(
    string Nickname,
    string Source,
    string Scope,
    long? TargetQq,
    string? TargetUsername,
    IReadOnlyDictionary<(long SongId, int LevelIdx), SongScore> Scores,
    IReadOnlyList<SongScore>? PublicOldScores,
    IReadOnlyList<SongScore>? PublicNewScores,
    string? PrivacyNote,
    DateTimeOffset FetchedAt);

public delegate Task<MaiMaiPlayerScoreDataset> PlayerScoreFetcherDelegate(
    MaiMaiPlayerTarget target,
    CancellationToken cancellationToken);

/// <summary>
///     Manages two caches for maimai player analysis:
///     1. Persistent LRU cache (200 entries, 7-day TTL) mapping (Location, BotMessageId) -> exact B50 / filtered B50 snapshot,
///        bridged into <see cref="BotCardSnapshotStore" />.
///     2. In-memory 3-minute cache of full player score datasets backed by <see cref="UnifiedPlayerScoreCache{TKey,TValue}" />
///        to prevent hammering prober APIs during multi-turn chats.
/// </summary>
public sealed class MaiMaiPlayerScoreCache
{
    private const int MaxCachedPlayers = 200;
    private const int MaxSessionLinks = 500;

    private static readonly Logger Logger = LogManager.GetCurrentClassLogger();

    public static readonly MaiMaiPlayerScoreCache Default = new(
        storagePathResolver: ResolveDefaultStoragePath,
        cardSnapshotStore: BotCardSnapshotStore.Default);

    private readonly TimeProvider _timeProvider;
    private readonly TimeSpan _snapshotTtl;
    private readonly int _maxSnapshots;
    private readonly string? _storagePath;
    private readonly Func<string?>? _storagePathResolver;
    private readonly BotCardSnapshotStore? _cardSnapshotStore;

    private readonly object _snapshotGate = new();
    private readonly Dictionary<(long Location, long MessageId), MaiMaiB50Snapshot> _snapshots = new();
    private readonly Dictionary<(long Location, long MessageId), (MaiMaiB50Snapshot Snapshot, DateTimeOffset LinkedAt)> _sessionLinks = new();
    private bool _loaded;

    private readonly UnifiedPlayerScoreCache<string, MaiMaiPlayerScoreDataset> _unifiedScoreCache;
    private readonly object _userKeyGate = new();
    private readonly Dictionary<long, HashSet<string>> _qqToCacheKeys = new();

    public MaiMaiPlayerScoreCache(
        TimeProvider? timeProvider = null,
        TimeSpan? snapshotTtl = null,
        int maxSnapshots = 200,
        TimeSpan? scoreCacheTtl = null,
        string? storagePath = null,
        Func<string?>? storagePathResolver = null,
        BotCardSnapshotStore? cardSnapshotStore = null)
    {
        _timeProvider = timeProvider ?? TimeProvider.System;
        _snapshotTtl = snapshotTtl ?? TimeSpan.FromDays(7);
        _maxSnapshots = Math.Max(1, maxSnapshots);
        _storagePath = storagePath;
        _storagePathResolver = storagePathResolver;
        _cardSnapshotStore = cardSnapshotStore;

        _unifiedScoreCache = new UnifiedPlayerScoreCache<string, MaiMaiPlayerScoreDataset>(
            userQqExtractor: ExtractQqFromCacheKey,
            ttl: scoreCacheTtl ?? TimeSpan.FromMinutes(3),
            maxEntries: MaxCachedPlayers,
            timeProvider: _timeProvider,
            comparer: StringComparer.OrdinalIgnoreCase);
    }

    public void RecordSentB50Snapshot(MaiMaiB50Snapshot snapshot) => RecordB50Snapshot(snapshot);

    public void RecordB50Snapshot(MaiMaiB50Snapshot snapshot)
    {
        var now = _timeProvider.GetUtcNow();
        var stamped = snapshot with { LastAccessedAt = now };

        lock (_snapshotGate)
        {
            EnsureLoadedLocked();
            _snapshots[(stamped.Location, stamped.BotMessageId)] = stamped;
            PruneSnapshotsLocked(now);
            PersistLocked();
        }

        _cardSnapshotStore?.Record(stamped.Location, stamped.BotMessageId, stamped.ToBotCardSnapshot());
    }

    public bool TryGetB50Snapshot(long location, long botMessageId, out MaiMaiB50Snapshot snapshot)
    {
        var now = _timeProvider.GetUtcNow();
        lock (_snapshotGate)
        {
            EnsureLoadedLocked();
            if (!_snapshots.TryGetValue((location, botMessageId), out var existing))
            {
                snapshot = null!;
                return false;
            }

            if (now - existing.CreatedAt > _snapshotTtl)
            {
                _snapshots.Remove((location, botMessageId));
                PersistLocked();
                snapshot = null!;
                return false;
            }

            // Refresh LRU timestamp in memory (persistence happens on next write/eviction)
            snapshot = existing with { LastAccessedAt = now };
            _snapshots[(location, botMessageId)] = snapshot;
            return true;
        }
    }

    public void LinkSessionReplyToSnapshot(long location, long botReplyMessageId, MaiMaiB50Snapshot snapshot)
    {
        var now = _timeProvider.GetUtcNow();
        lock (_snapshotGate)
        {
            _sessionLinks[(location, botReplyMessageId)] = (snapshot, now);
            if (_sessionLinks.Count > MaxSessionLinks)
            {
                var expired = _sessionLinks
                    .Where(kv => now - kv.Value.LinkedAt > _snapshotTtl)
                    .Select(kv => kv.Key)
                    .ToList();
                foreach (var k in expired) _sessionLinks.Remove(k);

                if (_sessionLinks.Count > MaxSessionLinks)
                {
                    var overflow = _sessionLinks.Count - MaxSessionLinks;
                    foreach (var k in _sessionLinks.OrderBy(kv => kv.Value.LinkedAt).Take(overflow).Select(kv => kv.Key).ToList())
                    {
                        _sessionLinks.Remove(k);
                    }
                }
            }
        }

        _cardSnapshotStore?.LinkReplyToSnapshot(location, botReplyMessageId, snapshot.ToBotCardSnapshot());
    }

    public bool TryGetSessionB50Snapshot(long location, long parentBotMessageId, out MaiMaiB50Snapshot snapshot)
    {
        var now = _timeProvider.GetUtcNow();
        lock (_snapshotGate)
        {
            if (!_sessionLinks.TryGetValue((location, parentBotMessageId), out var entry))
            {
                snapshot = null!;
                return false;
            }

            if (now - entry.LinkedAt > _snapshotTtl || now - entry.Snapshot.CreatedAt > _snapshotTtl)
            {
                _sessionLinks.Remove((location, parentBotMessageId));
                snapshot = null!;
                return false;
            }

            snapshot = entry.Snapshot;
            return true;
        }
    }

    public bool TryGetCachedPlayerScores(string cacheKey, out MaiMaiPlayerScoreDataset dataset)
        => _unifiedScoreCache.TryGet(cacheKey, out dataset);

    public Task<MaiMaiPlayerScoreDataset> GetOrFetchAsync(
        string cacheKey,
        Func<CancellationToken, Task<MaiMaiPlayerScoreDataset>> fetchAsync,
        CancellationToken cancellationToken = default)
        => GetOrFetchPlayerScoresAsync(cacheKey, fetchAsync, cancellationToken);

    public async Task<MaiMaiPlayerScoreDataset> GetOrFetchPlayerScoresAsync(
        string cacheKey,
        Func<CancellationToken, Task<MaiMaiPlayerScoreDataset>> fetchAsync,
        CancellationToken cancellationToken = default)
    {
        var result = await _unifiedScoreCache.GetOrFetchAsync(
            cacheKey,
            async ct =>
            {
                var fetched = await fetchAsync(ct).ConfigureAwait(false);
                if (fetched.TargetQq is { } targetQq && targetQq > 0)
                {
                    TrackUserCacheKey(targetQq, cacheKey);
                }
                return fetched;
            },
            cancellationToken).ConfigureAwait(false);

        return result;
    }

    public void Invalidate(long qq)
    {
        _unifiedScoreCache.InvalidateByUser(qq);

        List<string>? extraKeys = null;
        lock (_userKeyGate)
        {
            if (_qqToCacheKeys.Remove(qq, out var keys))
            {
                extraKeys = keys.ToList();
            }
        }

        if (extraKeys is not null)
        {
            foreach (var key in extraKeys)
            {
                _unifiedScoreCache.Invalidate(key);
            }
        }
    }

    public void InvalidatePlayerScores(string cacheKey)
    {
        _unifiedScoreCache.Invalidate(cacheKey);
    }

    public void Clear()
    {
        lock (_snapshotGate)
        {
            _snapshots.Clear();
            _sessionLinks.Clear();
            _loaded = true;
        }

        _unifiedScoreCache.Clear();
        lock (_userKeyGate)
        {
            _qqToCacheKeys.Clear();
        }
    }

    private void TrackUserCacheKey(long qq, string cacheKey)
    {
        lock (_userKeyGate)
        {
            if (!_qqToCacheKeys.TryGetValue(qq, out var set))
            {
                set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                _qqToCacheKeys[qq] = set;
            }
            set.Add(cacheKey);
        }
    }

    private static long? ExtractQqFromCacheKey(string cacheKey)
    {
        if (string.IsNullOrWhiteSpace(cacheKey)) return null;
        if (cacheKey.StartsWith("qq:", StringComparison.OrdinalIgnoreCase) &&
            long.TryParse(cacheKey.AsSpan(3), NumberStyles.Integer, CultureInfo.InvariantCulture, out var qq) &&
            qq > 0)
        {
            return qq;
        }
        return null;
    }

    private string? GetStoragePath()
    {
        if (!string.IsNullOrWhiteSpace(_storagePath)) return _storagePath;
        if (_storagePathResolver is null) return null;

        try { return _storagePathResolver(); }
        catch { return null; }
    }

    private static string? ResolveDefaultStoragePath()
    {
        var dbPath = ConfigurationManager.TryGetConfiguration()?.DatabasePath;
        if (string.IsNullOrWhiteSpace(dbPath)) return null;
        var dbDir = Path.GetDirectoryName(dbPath);
        return string.IsNullOrWhiteSpace(dbDir) ? null : Path.Combine(dbDir, "maimai-b50-snapshots.json");
    }

    private void EnsureLoadedLocked()
    {
        if (_loaded) return;
        _loaded = true;

        var path = GetStoragePath();
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return;

        try
        {
            var json = File.ReadAllText(path);
            var list = JsonConvert.DeserializeObject<List<MaiMaiB50Snapshot>>(json);
            if (list is null) return;

            var now = _timeProvider.GetUtcNow();
            foreach (var item in list)
            {
                if (now - item.CreatedAt <= _snapshotTtl)
                {
                    _snapshots[(item.Location, item.BotMessageId)] = item;
                }
            }

            PruneSnapshotsLocked(now);
        }
        catch (Exception ex)
        {
            Logger.Warn("Failed to load MaiMai B50 snapshots from {0} ({1}: {2})", path, ex.GetType().Name, ex.Message);
        }
    }

    private void PersistLocked()
    {
        var path = GetStoragePath();
        if (string.IsNullOrWhiteSpace(path)) return;

        try
        {
            var dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrWhiteSpace(dir)) Directory.CreateDirectory(dir);

            var tmpPath = $"{path}.{Guid.NewGuid():N}.tmp";
            var json = JsonConvert.SerializeObject(_snapshots.Values.ToList(), Formatting.None);
            File.WriteAllText(tmpPath, json);
            File.Move(tmpPath, path, overwrite: true);
        }
        catch (Exception ex)
        {
            Logger.Warn("Failed to persist MaiMai B50 snapshots to {0} ({1}: {2})", path, ex.GetType().Name, ex.Message);
        }
    }

    private void PruneSnapshotsLocked(DateTimeOffset now)
    {
        var expired = _snapshots
            .Where(kv => now - kv.Value.CreatedAt > _snapshotTtl)
            .Select(kv => kv.Key)
            .ToList();
        foreach (var key in expired) _snapshots.Remove(key);

        if (_snapshots.Count <= _maxSnapshots) return;

        var overflow = _snapshots.Count - _maxSnapshots;
        var lruKeys = _snapshots
            .OrderBy(kv => kv.Value.LastAccessedAt)
            .ThenBy(kv => kv.Value.CreatedAt)
            .Take(overflow)
            .Select(kv => kv.Key)
            .ToList();
        foreach (var key in lruKeys) _snapshots.Remove(key);
    }
}
