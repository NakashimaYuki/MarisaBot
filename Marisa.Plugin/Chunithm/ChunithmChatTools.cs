using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text.RegularExpressions;
using Flurl.Http;
using Marisa.Configuration;
using Marisa.Database;
using Marisa.Database.Entity.Plugin.Chunithm;
using Marisa.Plugin.Shared.Chunithm;
using Marisa.Plugin.Shared.Chunithm.DataFetcher;
using Marisa.Plugin.Shared.DivingFish;
using Marisa.Plugin.Shared.Util;
using Marisa.Plugin.Shared.Util.SongDb;
using Newtonsoft.Json.Linq;
using NLog;

namespace Marisa.Plugin.Chunithm;

public sealed record ChunithmPlayerContext(
    long SenderQq,
    IReadOnlyList<long> MentionedQqs,
    string? CurrentUserPrompt = null,
    bool IsQuoteContinuation = false,
    BotCardSnapshot? QuotedCardSnapshot = null);

public sealed record ChunithmPlayerTarget(
    long? Qq,
    string? Username,
    bool IsSelf,
    string ResolvedKind)
{
    public string CacheKey => !string.IsNullOrWhiteSpace(Username)
        ? $"user:{Username.Trim().ToLowerInvariant()}"
        : $"qq:{Qq ?? 0}:{(IsSelf ? "self" : "pub")}";
}

public sealed record ChunithmPlayerScoreDataset(
    string Nickname,
    string Source,
    string Scope,
    long? TargetQq,
    string? TargetUsername,
    IReadOnlyDictionary<(long SongId, int LevelIdx), ChunithmScore> Scores,
    IReadOnlyList<ChunithmScore>? Best30Scores = null,
    IReadOnlyList<ChunithmScore>? New20Scores = null,
    decimal? RatingOverride = null,
    string? PrivacyNote = null,
    DateTimeOffset FetchedAt = default)
{
    // 与成绩一起缓存，避免汇总或公开 B50 降级时重新选到合并查歌曲库。
    internal IReadOnlyList<ChunithmSong> Catalog { get; init; } = [];
}

public delegate Task<ChunithmPlayerScoreDataset> ChunithmPlayerScoreFetcherDelegate(
    ChunithmPlayerTarget target,
    CancellationToken cancellationToken);

/// <summary>
///     In-memory 3-minute TTL + SingleFlight cache for CHUNITHM player score datasets,
///     backed by <see cref="UnifiedPlayerScoreCache{TKey,TValue}" /> with user-level invalidation.
/// </summary>
public sealed class ChunithmPlayerScoreCache
{
    public static readonly ChunithmPlayerScoreCache Default = new();

    private readonly UnifiedPlayerScoreCache<string, ChunithmPlayerScoreDataset> _cache;
    private readonly object _userKeyGate = new();
    private readonly Dictionary<long, HashSet<string>> _qqToCacheKeys = new();

    public ChunithmPlayerScoreCache(
        TimeProvider? timeProvider = null,
        TimeSpan? ttl = null,
        int maxEntries = UnifiedPlayerScoreCache<string, ChunithmPlayerScoreDataset>.DefaultMaxEntries)
    {
        _cache = new UnifiedPlayerScoreCache<string, ChunithmPlayerScoreDataset>(
            userQqExtractor: ExtractQqFromCacheKey,
            ttl: ttl ?? UnifiedPlayerScoreCache<string, ChunithmPlayerScoreDataset>.DefaultTtl,
            maxEntries: maxEntries,
            timeProvider: timeProvider,
            comparer: StringComparer.OrdinalIgnoreCase);
    }

    public int Count => _cache.Count;

    public bool TryGet(string cacheKey, out ChunithmPlayerScoreDataset dataset)
        => _cache.TryGet(cacheKey, out dataset);

    public Task<ChunithmPlayerScoreDataset> GetOrFetchAsync(
        string cacheKey,
        Func<CancellationToken, Task<ChunithmPlayerScoreDataset>> fetchAsync,
        CancellationToken cancellationToken = default,
        long? userQq = null)
    {
        return _cache.GetOrFetchAsync(
            cacheKey,
            async ct =>
            {
                var fetched = await fetchAsync(ct).ConfigureAwait(false);
                var mappedQq = userQq ?? fetched.TargetQq;
                if (mappedQq is { } qq and > 0)
                {
                    TrackUserCacheKey(qq, cacheKey);
                }

                return fetched;
            },
            cancellationToken,
            userQq);
    }

    public int Invalidate(long qq)
    {
        var removed = _cache.InvalidateByUser(qq);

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
                if (_cache.Invalidate(key)) removed++;
            }
        }

        return removed;
    }

    public bool Invalidate(string cacheKey) => _cache.Invalidate(cacheKey);

    public void Clear()
    {
        _cache.Clear();
        lock (_userKeyGate)
        {
            _qqToCacheKeys.Clear();
        }
    }

    private void TrackUserCacheKey(long qq, string cacheKey)
    {
        lock (_userKeyGate)
        {
            if (!_qqToCacheKeys.TryGetValue(qq, out var keys))
            {
                keys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                _qqToCacheKeys[qq] = keys;
            }

            keys.Add(cacheKey);
        }
    }

    internal static long? ExtractQqFromCacheKey(string cacheKey)
    {
        if (string.IsNullOrWhiteSpace(cacheKey)) return null;
        if (!cacheKey.StartsWith("qq:", StringComparison.OrdinalIgnoreCase)) return null;

        var span = cacheKey.AsSpan(3);
        var colonIdx = span.IndexOf(':');
        if (colonIdx >= 0) span = span[..colonIdx];

        return long.TryParse(span, NumberStyles.Integer, CultureInfo.InvariantCulture, out var qq) && qq > 0
            ? qq
            : null;
    }
}

/// <summary>
///     High-cohesion CHUNITHM AI Function Calling tools exposed to Gemini via <see cref="MarisaChat" />:
///     1. <c>search_chunithm_songs</c>: unified song/alias/constant/genre/version/difficulty catalog lookup with tolerance stats.
///     2. <c>get_player_chunithm_scores</c>: cached player Rating / OP / Possession tier gap / B30+N20 summary &amp; filtered score query.
/// </summary>
public sealed partial class ChunithmChatTools
{
    private const string StatsNote = "aj已含AJC，fc已含AJ/AJC，sss已含SSS+，请直接引用切勿重复相加";

    private static readonly Logger Logger = LogManager.GetCurrentClassLogger();

    private static readonly string[] DiffShortNames = ["BAS", "ADV", "EXP", "MAS", "ULT", "WE"];

    private readonly SongDb<ChunithmSong> _songDb;
    private readonly ChunithmPlayerContext _playerContext;
    private readonly ChunithmPlayerScoreCache _cache;
    private readonly ChunithmPlayerScoreFetcherDelegate _scoreFetcher;
    private readonly Func<CancellationToken, Task<IReadOnlySet<string>>> _latestVersionsProvider;

    public ChunithmChatTools(
        SongDb<ChunithmSong> songDb,
        ChunithmPlayerContext? playerContext = null,
        ChunithmPlayerScoreCache? cache = null,
        ChunithmPlayerScoreFetcherDelegate? scoreFetcher = null,
        Func<CancellationToken, Task<IReadOnlySet<string>>>? latestVersionsProvider = null)
    {
        _songDb = songDb ?? throw new ArgumentNullException(nameof(songDb));
        _playerContext = playerContext ?? new ChunithmPlayerContext(0, []);
        _cache = cache ?? ChunithmPlayerScoreCache.Default;
        _latestVersionsProvider = latestVersionsProvider ?? DefaultLatestVersionsProviderAsync;
        _scoreFetcher = scoreFetcher ?? CreateDefaultFetcher(songDb, _playerContext.SenderQq, _latestVersionsProvider);
    }

    public IReadOnlyList<GeminiFunctionTool> BuildTools()
    {
        return
        [
            new GeminiFunctionTool(
                "search_chunithm_songs",
                "按曲名、社区别名、曲师、曲目ID、等级、定数区间、类别、版本或难度(BAS/ADV/EXP/MAS/ULT)检索中二节奏(CHUNITHM)国服统一曲库，返回各难度定数、等级、物量(max_combo)、谱师及SSS(1007500)/SSS+(1009000)小J容错数。",
                JObject.Parse("""
                {
                  "type": "OBJECT",
                  "properties": {
                    "query": { "type": "STRING", "description": "可选：曲名、社区别名、曲师名或曲目ID（支持难度前缀如 MAS Titania、黑谱 祈）" },
                    "level": { "type": "STRING", "description": "可选：等级或等级区间，如 14+、15、14-14+" },
                    "min_constant": { "type": "NUMBER", "description": "可选：最低定数（含），如 14.5" },
                    "max_constant": { "type": "NUMBER", "description": "可选：最高定数（含），如 15.0" },
                    "genre": { "type": "STRING", "description": "可选：类别/流派（支持 术力口/V家/东方/原创/流行/动漫/彩绿/音击舞萌/其他 或原名 ORIGINAL 等）" },
                    "version": { "type": "STRING", "description": "可选：版本名，如 VERSE、LUMINOUS PLUS、SUN、NEW" },
                    "difficulty": { "type": "STRING", "description": "可选：难度筛选 BAS/ADV/EXP/MAS/ULT" },
                    "limit": { "type": "INTEGER", "description": "返回条数上限，默认8，最大20" }
                  }
                }
                """),
                (args, _) => Task.FromResult(SearchSongs(args))),

            new GeminiFunctionTool(
                "get_player_chunithm_scores",
                "查询中二节奏(CHUNITHM)玩家的Rating、B30/N20、全曲OverPower(OP)与底板(银/金/白金/彩/彩·极)进度缺口及筛选成绩（内置3分钟SingleFlight缓存）。" +
                "默认 detail_level=\"summary\" 返回紧凑摘要（含B30均分、N20均分、总Rating、AJC/AJ/FC/SSS+/SSS计数、总OP/最大OP/OP%/当前底板/下一底板与OP缺口、B30前10+N20前5），非常适合与舞萌B50做双修对比；" +
                "需要查具体单曲/定数/难度/分数区间/灯筛选时传 detail_level=\"full\"。target 支持 auto(默认，优先级：引用中二卡片 > @群友 > 自己)、self、mentioned、quoted 或水鱼用户名。",
                JObject.Parse("""
                {
                  "type": "OBJECT",
                  "properties": {
                    "target": {
                      "type": "STRING",
                      "description": "查询对象：auto(默认，引用中二卡片 > @群友 > 自己)、self(提问者自己)、mentioned(被@群友)、quoted(被引用的中二卡片图主)，或直接传具体水鱼用户名（仅当用户本条消息明确写出用户名时）"
                    },
                    "detail_level": {
                      "type": "STRING",
                      "description": "返回粒度：summary(默认，紧凑总览+OP底板缺口+B30前10/N20前5) 或 full(按条件筛选具体谱面成绩)"
                    },
                    "query": { "type": "STRING", "description": "可选(full模式)：曲名、别名或曲目ID（支持难度前缀如 ULT Titania）" },
                    "min_constant": { "type": "NUMBER", "description": "可选(full模式)：最低定数（含）" },
                    "max_constant": { "type": "NUMBER", "description": "可选(full模式)：最高定数（含）" },
                    "difficulty": { "type": "STRING", "description": "可选(full模式)：难度筛选 BAS/ADV/EXP/MAS/ULT" },
                    "min_score": { "type": "INTEGER", "description": "可选(full模式)：最低分数（含），如 1007500" },
                    "max_score": { "type": "INTEGER", "description": "可选(full模式)：最高分数（含），如 1008999" },
                    "fc": { "type": "STRING", "description": "可选(full模式)：灯筛选 ajc / aj / fc / none" },
                    "limit": { "type": "INTEGER", "description": "可选(full模式)：返回条数上限，默认20，最大50" }
                  }
                }
                """),
                GetPlayerScoresAsync)
        ];
    }

    // ─── Tool 1: search_chunithm_songs ───

    public JObject SearchSongs(JObject args)
    {
        var query = args["query"]?.Value<string>()?.Trim();
        var levelFilter = args["level"]?.Value<string>()?.Trim();
        var minConst = args["min_constant"]?.Value<double?>();
        var maxConst = args["max_constant"]?.Value<double?>();
        if (minConst.HasValue && maxConst.HasValue && minConst.Value > maxConst.Value)
        {
            (minConst, maxConst) = (maxConst, minConst);
        }

        var genreFilter = args["genre"]?.Value<string>()?.Trim();
        var versionFilter = args["version"]?.Value<string>()?.Trim();
        var diffArg = args["difficulty"]?.Value<string>()?.Trim();
        var limit = Math.Clamp(args["limit"]?.Value<int?>() ?? 8, 1, 20);

        int? explicitDiff = null;
        if (!string.IsNullOrWhiteSpace(diffArg))
        {
            if (!TryParseStandardDifficulty(diffArg, out var parsedDiff))
            {
                return new JObject
                {
                    ["total_matched"] = 0,
                    ["returned"] = 0,
                    ["songs"] = new JArray(),
                    ["error"] = $"无效难度筛选：{diffArg}（支持 BAS/ADV/EXP/MAS/ULT）"
                };
            }

            explicitDiff = parsedDiff;
        }

        double? minLevelNum = null;
        double? maxLevelNum = null;
        if (!string.IsNullOrWhiteSpace(levelFilter))
        {
            if (!TryParseLevelFilter(levelFilter, out minLevelNum, out maxLevelNum))
            {
                return new JObject
                {
                    ["total_matched"] = 0,
                    ["returned"] = 0,
                    ["songs"] = new JArray(),
                    ["error"] = $"无效等级筛选：{levelFilter}（例如 14、14+、14-14+）"
                };
            }
        }

        int? inferredDiff = null;
        var exactIds = new HashSet<long>();
        var titleOrAliasIds = new HashSet<long>();
        List<ChunithmSong> candidates;

        if (!string.IsNullOrWhiteSpace(query))
        {
            candidates = ResolveQueryCandidates(query, exactIds, titleOrAliasIds, out inferredDiff);
        }
        else
        {
            candidates = _songDb.SongList.ToList();
        }

        var effectiveDiff = explicitDiff ?? inferredDiff;
        var hasChartFilter = effectiveDiff.HasValue || minConst.HasValue || maxConst.HasValue || minLevelNum.HasValue;

        var matched = new List<(ChunithmSong Song, List<ChunithmOpChart> Charts, double MaxConst, int RelevanceTier)>();
        var seenSongIds = new HashSet<long>();

        foreach (var song in candidates)
        {
            if (song is null || !seenSongIds.Add(song.Id)) continue;
            if (!MatchesGenreFilter(song.Genre, genreFilter)) continue;
            if (!MatchesVersionFilter(song.Version, versionFilter)) continue;

            var stdCharts = ChunithmOverPower.GetPlayableStandardCharts(song);
            if (stdCharts.Count == 0) continue;

            var matchingCharts = new List<ChunithmOpChart>();
            foreach (var chart in stdCharts)
            {
                if (effectiveDiff.HasValue && chart.LevelIndex != effectiveDiff.Value) continue;
                if (minConst.HasValue && chart.Constant < minConst.Value - 0.001) continue;
                if (maxConst.HasValue && chart.Constant > maxConst.Value + 0.001) continue;
                if (minLevelNum.HasValue && maxLevelNum.HasValue)
                {
                    var lvNum = ParseLevelNumber(chart.Level);
                    if (lvNum < minLevelNum.Value - 0.001 || lvNum > maxLevelNum.Value + 0.001) continue;
                }

                matchingCharts.Add(chart);
            }

            if (matchingCharts.Count == 0) continue;

            var chartsToReturn = hasChartFilter ? matchingCharts : stdCharts;
            var maxMatchedConst = matchingCharts.Max(c => c.Constant);
            var tier = exactIds.Contains(song.Id) ? 3
                : titleOrAliasIds.Contains(song.Id) ? 2
                : 1;

            matched.Add((song, chartsToReturn, maxMatchedConst, tier));
        }

        var ordered = !string.IsNullOrWhiteSpace(query)
            ? matched.OrderByDescending(x => x.RelevanceTier).ThenByDescending(x => x.MaxConst).ThenBy(x => x.Song.Id)
            : matched.OrderByDescending(x => x.MaxConst).ThenBy(x => x.Song.Id);

        var top = ordered.Take(limit).ToList();
        var songsArray = new JArray();

        foreach (var (song, charts, _, _) in top)
        {
            var chartsArr = new JArray();
            foreach (var chart in charts)
            {
                var idx = chart.ChartIndex;
                var cObj = new JObject
                {
                    ["diff"] = FormatDiffShort(chart.LevelIndex),
                    ["constant"] = Math.Round(chart.Constant, 1),
                    ["level"] = chart.Level
                };

                var maxCombo = idx >= 0 && idx < song.MaxCombo.Count ? song.MaxCombo[idx] : 0L;
                if (maxCombo > 0)
                {
                    cObj["max_combo"] = maxCombo;
                    cObj["tolerance_sss_justice"] = (int)(2_500L * maxCombo / 10_000L);
                    cObj["tolerance_sssp_justice"] = (int)(1_000L * maxCombo / 10_000L);
                }

                var charter = idx >= 0 && idx < song.Charters.Count ? song.Charters[idx]?.Trim() : null;
                if (!string.IsNullOrWhiteSpace(charter) && charter != "-" && !charter.Equals("N/A", StringComparison.OrdinalIgnoreCase))
                {
                    cObj["charter"] = charter;
                }

                chartsArr.Add(cObj);
            }

            var sObj = new JObject
            {
                ["song_id"] = song.Id,
                ["title"] = song.Title,
                ["artist"] = song.Artist ?? "",
                ["genre"] = song.Genre ?? "",
                ["version"] = song.Version ?? ""
            };

            var bpmToken = ResolveBpmToken(song);
            if (bpmToken is not null)
            {
                sObj["bpm"] = bpmToken;
            }

            if (top.Count <= 5)
            {
                var aliases = GetDistinctAliases(song.Title, maxCount: 6);
                if (aliases.Length > 0)
                {
                    sObj["aliases"] = new JArray(aliases);
                }
            }

            sObj["charts"] = chartsArr;
            songsArray.Add(sObj);
        }

        var result = new JObject
        {
            ["total_matched"] = matched.Count,
            ["returned"] = top.Count,
            ["songs"] = songsArray
        };

        if (inferredDiff.HasValue)
        {
            result["inferred_difficulty"] = FormatDiffShort(inferredDiff.Value);
        }

        return result;
    }

    // ─── Tool 2: get_player_chunithm_scores ───

    public async Task<JObject> GetPlayerScoresAsync(JObject args, CancellationToken cancellationToken = default)
    {
        var rawTarget = args["target"]?.Value<string>();
        var rawUsername = args["username"]?.Value<string>();
        var (target, resolveError) = ResolveTarget(rawTarget, rawUsername);

        if (resolveError is not null || target is null)
        {
            return new JObject
            {
                ["found"] = false,
                ["error"] = resolveError ?? "无法解析目标玩家"
            };
        }

        ChunithmPlayerScoreDataset dataset;
        try
        {
            dataset = await _cache.GetOrFetchAsync(
                target.CacheKey,
                ct => _scoreFetcher(target, ct),
                cancellationToken,
                userQq: target.Qq).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return new JObject
            {
                ["found"] = false,
                ["target_resolved"] = target.ResolvedKind,
                ["error"] = "查询中二节奏成绩超时或已取消，请稍后再试"
            };
        }
        catch (Exception ex)
        {
            Logger.Warn("Failed to fetch CHUNITHM player scores for {0} ({1}: {2})",
                target.CacheKey, ex.GetType().Name, ex.Message);
            return new JObject
            {
                ["found"] = false,
                ["target_resolved"] = target.ResolvedKind,
                ["error"] = FormatFriendlyError(ex)
            };
        }

        if (dataset.Catalog.Count == 0)
            dataset = dataset with { Catalog = DataFetcher.StatisticsCatalog(_songDb.SongList) };

        var detailLevel = (args["detail_level"]?.Value<string>() ?? "summary").Trim().ToLowerInvariant();
        if (detailLevel == "full")
        {
            return BuildFullScoresResponse(dataset, target, args);
        }

        return await BuildSummaryResponseAsync(dataset, target, cancellationToken).ConfigureAwait(false);
    }

    private async Task<JObject> BuildSummaryResponseAsync(
        ChunithmPlayerScoreDataset dataset,
        ChunithmPlayerTarget target,
        CancellationToken cancellationToken)
    {
        var normalizedScores = NormalizeDatasetScores(dataset);
        var (b30, n20) = await ResolveB30AndN20Async(dataset, normalizedScores, cancellationToken).ConfigureAwait(false);

        var b30Avg = ComputeSafeAverageRa(b30);
        var n20Avg = ComputeSafeAverageRa(n20);
        var totalRating = dataset.RatingOverride ?? ComputeOfficialRating(b30, n20);

        var standardScores = normalizedScores.Values.Where(s => s.LevelIndex is >= 0 and <= 4 && s.Achievement > 0).ToList();
        var ajcCount = standardScores.Count(s => s.IsAllJusticeCritical);
        var ajCount = standardScores.Count(s => s.IsAllJustice);
        var fcCount = standardScores.Count(s => s.IsFullCombo);
        var ssspCount = standardScores.Count(s => s.Achievement >= ChunithmScore.RankSssp);
        var sssCount = standardScores.Count(s => s.Achievement >= ChunithmScore.RankSss);

        var opSummary = ChunithmOverPower.ComputePlayerOpSummary(dataset.Catalog, normalizedScores, totalRating);

        var opJson = new JObject
        {
            ["current"] = Math.Round(opSummary.CurrentOp, 2),
            ["max"] = Math.Round(opSummary.MaxOp, 2),
            ["percent"] = Math.Round(opSummary.OpPercent, 2),
            ["current_tier"] = opSummary.CurrentTier is not null
                ? $"{opSummary.CurrentTier.Name}({opSummary.CurrentTier.ShortBadge})"
                : "无",
            ["next_tier"] = opSummary.NextTier is not null
                ? $"{opSummary.NextTier.Name}({opSummary.NextTier.ShortBadge})"
                : null
        };

        if (opSummary.NextTier is { } nextTier)
        {
            if (nextTier.RequiredOpPercent.HasValue)
            {
                opJson["next_tier_op_percent"] = nextTier.RequiredOpPercent.Value;
                opJson["op_gap"] = Math.Round(opSummary.OpToNextTier, 2);
            }

            opJson["next_tier_min_rank"] = nextTier.RequiredMinRank;
            opJson["missing_rank_charts"] = opSummary.MissingRankChartsToNextTier;
        }

        if (dataset.Scope != "all_scores")
        {
            opJson["partial"] = true;
        }

        var result = new JObject
        {
            ["found"] = true,
            ["detail_level"] = "summary",
            ["scope"] = dataset.Scope,
            ["source"] = dataset.Source,
            ["nickname"] = dataset.Nickname,
            ["target_resolved"] = target.ResolvedKind,
            ["rating"] = new JObject
            {
                ["total"] = totalRating,
                ["b30_avg"] = b30Avg,
                ["n20_avg"] = n20Avg,
                ["b30_count"] = b30.Count,
                ["n20_count"] = n20.Count
            },
            ["total_played"] = standardScores.Count,
            ["stats_note"] = StatsNote,
            ["counts"] = new JObject
            {
                ["ajc"] = ajcCount,
                ["aj"] = ajCount,
                ["fc"] = fcCount,
                ["sssp"] = ssspCount,
                ["sss"] = sssCount
            },
            ["op"] = opJson,
            ["b30_top10"] = new JArray(b30.Take(10).Select(ToCompactSummaryEntry)),
            ["n20_top5"] = new JArray(n20.Take(5).Select(ToCompactSummaryEntry))
        };

        if (!string.IsNullOrWhiteSpace(dataset.PrivacyNote))
        {
            result["privacy_note"] = dataset.PrivacyNote;
        }

        return result;
    }

    private JObject BuildFullScoresResponse(
        ChunithmPlayerScoreDataset dataset,
        ChunithmPlayerTarget target,
        JObject args)
    {
        var query = args["query"]?.Value<string>()?.Trim();
        var minConst = args["min_constant"]?.Value<double?>();
        var maxConst = args["max_constant"]?.Value<double?>();
        if (minConst.HasValue && maxConst.HasValue && minConst.Value > maxConst.Value)
        {
            (minConst, maxConst) = (maxConst, minConst);
        }

        var diffArg = args["difficulty"]?.Value<string>()?.Trim();
        var minScore = args["min_score"]?.Value<int?>();
        var maxScore = args["max_score"]?.Value<int?>();
        if (minScore.HasValue && maxScore.HasValue && minScore.Value > maxScore.Value)
        {
            (minScore, maxScore) = (maxScore, minScore);
        }

        var fcFilter = args["fc"]?.Value<string>()?.Trim().ToLowerInvariant();
        var limit = Math.Clamp(args["limit"]?.Value<int?>() ?? 20, 1, 50);

        int? explicitDiff = null;
        if (!string.IsNullOrWhiteSpace(diffArg))
        {
            if (!TryParseStandardDifficulty(diffArg, out var parsedDiff))
            {
                return new JObject
                {
                    ["found"] = false,
                    ["target_resolved"] = target.ResolvedKind,
                    ["error"] = $"无效难度筛选：{diffArg}（支持 BAS/ADV/EXP/MAS/ULT）"
                };
            }

            explicitDiff = parsedDiff;
        }

        HashSet<long>? matchedSongIds = null;
        int? inferredDiff = null;
        string? rawTitleFallback = null;
        if (!string.IsNullOrWhiteSpace(query))
        {
            var exactIds = new HashSet<long>();
            var titleOrAliasIds = new HashSet<long>();
            var foundSongs = ResolveQueryCandidates(query, exactIds, titleOrAliasIds, out inferredDiff);
            matchedSongIds = foundSongs.Select(s => s.Id).ToHashSet();
            rawTitleFallback = query;
        }

        var effectiveDiff = explicitDiff ?? inferredDiff;
        var normalizedScores = NormalizeDatasetScores(dataset);
        var filtered = new List<(ChunithmScore Score, double Constant, double Op)>();

        foreach (var sc in normalizedScores.Values)
        {
            if (sc.LevelIndex is < 0 or > 4 || sc.Achievement <= 0) continue;
            if (effectiveDiff.HasValue && sc.LevelIndex != effectiveDiff.Value) continue;

            if (matchedSongIds is not null)
            {
                var matchesSong = matchedSongIds.Contains(sc.Id) ||
                    (!string.IsNullOrWhiteSpace(rawTitleFallback) &&
                     !string.IsNullOrWhiteSpace(sc.Title) &&
                     sc.Title.Contains(rawTitleFallback, StringComparison.OrdinalIgnoreCase));
                if (!matchesSong) continue;
            }

            var constant = (double)sc.Constant;
            if (minConst.HasValue && constant < minConst.Value - 0.001) continue;
            if (maxConst.HasValue && constant > maxConst.Value + 0.001) continue;
            if (minScore.HasValue && sc.Achievement < minScore.Value) continue;
            if (maxScore.HasValue && sc.Achievement > maxScore.Value) continue;
            if (!MatchesFcFilter(sc, fcFilter)) continue;

            var op = ChunithmOverPower.CalcOverPower(sc, constant);
            filtered.Add((sc, constant, op));
        }

        var ordered = filtered
            .OrderByDescending(x => x.Score.Rating)
            .ThenByDescending(x => x.Score.Achievement)
            .ThenByDescending(x => x.Constant)
            .ThenBy(x => x.Score.Id)
            .ToList();

        var top = ordered.Take(limit).ToList();
        var scoresArr = new JArray();
        foreach (var (sc, constant, op) in top)
        {
            scoresArr.Add(new JObject
            {
                ["song_id"] = sc.Id,
                ["title"] = sc.Title,
                ["diff"] = FormatDiffShort((int)sc.LevelIndex),
                ["constant"] = Math.Round(constant, 1),
                ["score"] = sc.Achievement,
                ["rank"] = FormatRankUpper(sc.Rank),
                ["fc"] = FormatFcBadge(sc),
                ["rating"] = sc.Rating,
                ["op"] = Math.Round(op, 2)
            });
        }

        var result = new JObject
        {
            ["found"] = true,
            ["detail_level"] = "full",
            ["scope"] = dataset.Scope,
            ["source"] = dataset.Source,
            ["nickname"] = dataset.Nickname,
            ["target_resolved"] = target.ResolvedKind,
            ["stats_note"] = StatsNote,
            ["total_matched"] = ordered.Count,
            ["returned"] = top.Count,
            ["scores"] = scoresArr
        };

        if (inferredDiff.HasValue)
        {
            result["inferred_difficulty"] = FormatDiffShort(inferredDiff.Value);
        }

        if (!string.IsNullOrWhiteSpace(dataset.PrivacyNote))
        {
            result["privacy_note"] = dataset.PrivacyNote;
        }

        return result;
    }

    // ─── Target Resolution ───

    internal (ChunithmPlayerTarget? Target, string? Error) ResolveTarget(string? rawTarget, string? rawUsername)
    {
        var trimmedTarget = rawTarget?.Trim();
        var trimmedUsername = rawUsername?.Trim();

        // Treat non-keyword target values as an explicit username string (matches schema: "self"|"mentioned"|"quoted"|username).
        string? explicitUsername = !string.IsNullOrWhiteSpace(trimmedUsername) ? trimmedUsername : null;
        var mode = "auto";

        if (!string.IsNullOrWhiteSpace(trimmedTarget))
        {
            var lowered = trimmedTarget.ToLowerInvariant();
            if (lowered is "auto" or "self" or "mentioned" or "quoted")
            {
                mode = lowered;
            }
            else if (explicitUsername is null)
            {
                explicitUsername = trimmedTarget;
            }
        }

        var hasQuotedChuniCard = TryGetQuotedChunithmCardTarget(out var quotedCardTarget);

        if (!string.IsNullOrWhiteSpace(explicitUsername) && _playerContext.CurrentUserPrompt is not null)
        {
            var mentionedInPrompt = _playerContext.CurrentUserPrompt.Contains(explicitUsername, StringComparison.OrdinalIgnoreCase);
            if (!mentionedInPrompt &&
                (_playerContext.MentionedQqs.Count > 0 || hasQuotedChuniCard || !_playerContext.IsQuoteContinuation))
            {
                Logger.Warn(
                    "Ignored LLM-supplied CHUNITHM username '{0}' absent from current prompt (mentioned={1}, hasQuotedCard={2}, isQuoteContinuation={3})",
                    explicitUsername,
                    _playerContext.MentionedQqs.Count,
                    hasQuotedChuniCard,
                    _playerContext.IsQuoteContinuation);
                explicitUsername = null;
            }
        }

        if (!string.IsNullOrWhiteSpace(explicitUsername))
        {
            return (
                new ChunithmPlayerTarget(Qq: null, Username: explicitUsername, IsSelf: false, ResolvedKind: "username"),
                null);
        }

        switch (mode)
        {
            case "self":
                if (_playerContext.SenderQq <= 0)
                {
                    return (null, "无法识别当前提问者 QQ，请先使用 chu bind 绑定查分器");
                }
                return (
                    new ChunithmPlayerTarget(Qq: _playerContext.SenderQq, Username: null, IsSelf: true, ResolvedKind: "self"),
                    null);

            case "quoted":
                if (hasQuotedChuniCard && quotedCardTarget is not null)
                {
                    return (quotedCardTarget, null);
                }
                return (null, "当前消息未引用魔理沙发出的中二节奏玩家卡片");

            case "mentioned":
                if (_playerContext.MentionedQqs.Count == 0)
                {
                    return (null, "当前消息未 @ 其他玩家");
                }
                var mentionedQq = _playerContext.MentionedQqs[0];
                return (
                    new ChunithmPlayerTarget(
                        Qq: mentionedQq,
                        Username: null,
                        IsSelf: mentionedQq == _playerContext.SenderQq,
                        ResolvedKind: "mentioned"),
                    null);

            default: // "auto"
                if (hasQuotedChuniCard && quotedCardTarget is not null)
                {
                    return (quotedCardTarget, null);
                }

                if (_playerContext.MentionedQqs.Count > 0)
                {
                    var autoMentioned = _playerContext.MentionedQqs[0];
                    return (
                        new ChunithmPlayerTarget(
                            Qq: autoMentioned,
                            Username: null,
                            IsSelf: autoMentioned == _playerContext.SenderQq,
                            ResolvedKind: "mentioned"),
                        null);
                }

                if (_playerContext.SenderQq <= 0)
                {
                    return (null, "无法识别目标玩家 QQ，请指定用户名或先使用 chu bind 绑定查分器");
                }

                return (
                    new ChunithmPlayerTarget(Qq: _playerContext.SenderQq, Username: null, IsSelf: true, ResolvedKind: "self"),
                    null);
        }
    }

    private bool TryGetQuotedChunithmCardTarget(out ChunithmPlayerTarget? target)
    {
        target = null;
        var card = _playerContext.QuotedCardSnapshot;
        if (card is null) return false;

        var isChunithmCard =
            string.Equals(card.Game, "chunithm", StringComparison.OrdinalIgnoreCase) &&
            card.Kind is BotCardKind.ChunithmB50 or BotCardKind.ChunithmOp or BotCardKind.ChunithmVersus or BotCardKind.ChunithmSummary;

        if (!isChunithmCard) return false;

        if (card.ExtraData is not null &&
            card.ExtraData.TryGetValue("targetUsername", out var rawUser) &&
            !string.IsNullOrWhiteSpace(rawUser))
        {
            target = new ChunithmPlayerTarget(Qq: null, Username: rawUser.Trim(), IsSelf: false, ResolvedKind: "quoted");
            return true;
        }

        if (card.OwnerQq is { } ownerQq and > 0)
        {
            target = new ChunithmPlayerTarget(
                Qq: ownerQq,
                Username: null,
                IsSelf: ownerQq == _playerContext.SenderQq,
                ResolvedKind: "quoted");
            return true;
        }

        return false;
    }

    // ─── Default Fetcher ───

    private static ChunithmPlayerScoreFetcherDelegate CreateDefaultFetcher(
        SongDb<ChunithmSong> songDb,
        long senderQq,
        Func<CancellationToken, Task<IReadOnlySet<string>>> latestVersionsProvider)
    {
        return async (target, ct) =>
        {
            var (player, source) = ResolveBoundPlayer(songDb, senderQq, target);
            return await FetchDatasetFromResolvedPlayerAsync(
                player,
                source,
                target,
                songDb,
                latestVersionsProvider,
                DivingFishOAuth.IsConfigured,
                ct).ConfigureAwait(false);
        };
    }

    public static async Task<ChunithmPlayerScoreDataset> FetchDatasetFromResolvedPlayerAsync(
        ResolvedPlayer player,
        string source,
        ChunithmPlayerTarget target,
        SongDb<ChunithmSong> songDb,
        Func<CancellationToken, Task<IReadOnlySet<string>>> latestVersionsProvider,
        bool isDivingFishOAuthConfigured,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        List<ChunithmSong>? catalog = null;
        try
        {
            // 查分器负责区服在线曲库及快照回退。
            catalog = player.Fetcher.GetSongList();
        }
        catch (Exception ex) when (ex is HttpRequestException or FlurlHttpException or InvalidDataException)
        {
            Logger.Warn(ex, "CHUNITHM player catalog unavailable, using local song list.");
        }

        if (catalog is not { Count: > 0 }) catalog = DataFetcher.StatisticsCatalog(songDb.SongList);
        var dataset = await FetchScoresAsync(player, source, target, catalog, latestVersionsProvider,
            isDivingFishOAuthConfigured, ct).ConfigureAwait(false);
        return dataset with { Catalog = catalog };
    }

    private static async Task<ChunithmPlayerScoreDataset> FetchScoresAsync(
        ResolvedPlayer player,
        string source,
        ChunithmPlayerTarget target,
        IReadOnlyList<ChunithmSong> songList,
        Func<CancellationToken, Task<IReadOnlySet<string>>> latestVersionsProvider,
        bool isDivingFishOAuthConfigured,
        CancellationToken ct)
    {
        var now = DateTimeOffset.UtcNow;

        // DivingFish OAuth + username only supports public B30/N20.
        if (player.Username is not null &&
            player.Fetcher is DivingFishDataFetcher &&
            isDivingFishOAuthConfigured)
        {
            var publicRating = await player.Fetcher.GetRating(player).ConfigureAwait(false);
            return BuildB50OnlyDataset(
                publicRating,
                source,
                target,
                "水鱼 OAuth 模式下按用户名仅支持查询公开 B50，无法获取全曲成绩与完整 OP。",
                now);
        }

        // Strict privacy / OAuth boundary: never call GetBattleData or GetScores using another player's private OAuth token.
        if (!player.IsSelf &&
            (player.Fetcher is LxnsDataFetcher ||
             (player.Fetcher is DivingFishDataFetcher && isDivingFishOAuthConfigured)))
        {
            var publicRating = await player.Fetcher.GetRating(player).ConfigureAwait(false);
            return BuildB50OnlyDataset(
                publicRating,
                source,
                target,
                "为保护隐私，查询他人成绩时仅读取公开 B50（不访问对方私密 OAuth 全曲数据），OP 数据仅覆盖 B50 曲目。",
                now);
        }

        // Self query on Lxns/DivingFish: single-call GetBattleData returns both nickname + full normalized scores.
        if (player.IsSelf &&
            player.Username is null &&
            (player.Fetcher is LxnsDataFetcher or DivingFishDataFetcher))
        {
            try
            {
                var battle = await player.Fetcher.GetBattleData(player).ConfigureAwait(false);
                var (b30, n20) = await SplitB30AndN20Async(battle.Scores, songList, latestVersionsProvider, ct)
                    .ConfigureAwait(false);
                return new ChunithmPlayerScoreDataset(
                    Nickname: string.IsNullOrWhiteSpace(battle.Nickname)
                        ? (target.Qq?.ToString(CultureInfo.InvariantCulture) ?? "未知玩家")
                        : battle.Nickname,
                    Source: source,
                    Scope: "all_scores",
                    TargetQq: target.Qq,
                    TargetUsername: target.Username,
                    Scores: battle.Scores,
                    Best30Scores: b30,
                    New20Scores: n20,
                    RatingOverride: null,
                    PrivacyNote: null,
                    FetchedAt: now);
            }
            catch (Exception ex) when (ex is HttpRequestException or FlurlHttpException or NotSupportedException or InvalidOperationException)
            {
                var fallbackRating = await player.Fetcher.GetRating(player).ConfigureAwait(false);
                return BuildB50OnlyDataset(
                    fallbackRating,
                    source,
                    target,
                    $"未能获取全曲成绩（{FormatFriendlyError(ex)}），已自动降级为公开 B50（OP 数据仅覆盖 B50 曲目）。",
                    now);
            }
        }

        // Other fetchers (Louis / AllNet / DivingFish dev-token without OAuth): try GetScores + GetRating, degrade to GetRating.
        try
        {
            var scores = await player.Fetcher.GetScores(player).ConfigureAwait(false);
            ChunithmRating? rating = null;
            try
            {
                rating = await player.Fetcher.GetRating(player).ConfigureAwait(false);
            }
            catch
            {
                // Rating split can still be computed locally from full scores.
            }

            IReadOnlyList<ChunithmScore> b30;
            IReadOnlyList<ChunithmScore> n20;
            if (rating is not null && (rating.Records.Best.Length > 0 || rating.Records.Recent.Length > 0))
            {
                if (rating.Records.Recent.Length > 0) rating.IsB50 = true;
                b30 = rating.Records.Best;
                n20 = rating.Records.Recent;
            }
            else
            {
                (b30, n20) = await SplitB30AndN20Async(scores, songList, latestVersionsProvider, ct)
                    .ConfigureAwait(false);
            }

            var nickname = !string.IsNullOrWhiteSpace(rating?.Username)
                ? rating!.Username
                : (target.Username ?? target.Qq?.ToString(CultureInfo.InvariantCulture) ?? "未知玩家");

            return new ChunithmPlayerScoreDataset(
                Nickname: nickname,
                Source: source,
                Scope: "all_scores",
                TargetQq: target.Qq,
                TargetUsername: target.Username,
                Scores: scores,
                Best30Scores: b30,
                New20Scores: n20,
                RatingOverride: rating is not null ? rating.Rating : null,
                PrivacyNote: null,
                FetchedAt: now);
        }
        catch (Exception ex) when (ex is HttpRequestException or FlurlHttpException or InvalidOperationException)
        {
            var publicRating = await player.Fetcher.GetRating(player).ConfigureAwait(false);
            return BuildB50OnlyDataset(
                publicRating,
                source,
                target,
                $"未能获取全曲成绩（{FormatFriendlyError(ex)}），已自动降级为公开 B50（OP 数据仅覆盖 B50 曲目）。",
                now);
        }
    }

    private static (ResolvedPlayer Player, string Source) ResolveBoundPlayer(
        SongDb<ChunithmSong> songDb,
        long senderQq,
        ChunithmPlayerTarget target)
    {
        if (!string.IsNullOrWhiteSpace(target.Username))
        {
            return (
                new ResolvedPlayer(senderQq, target.Username.Trim(), IsSelf: false, new DivingFishDataFetcher(songDb)),
                "DivingFish");
        }

        var qq = target.Qq ?? senderQq;
        string? serverName = null;
        string? accessCode = null;
        try
        {
            using var realm = BotDbContext.OpenRealm();
            var bind = realm.All<ChunithmBind>().FirstOrDefault(x => x.UId == qq);
            serverName = bind?.ServerName;
            accessCode = bind?.AccessCode;
        }
        catch (Exception ex)
        {
            Logger.Warn("Failed to read ChunithmBind for QQ {0} ({1}: {2})", qq, ex.GetType().Name, ex.Message);
        }

        var effectiveServer = string.IsNullOrWhiteSpace(serverName) ? "DivingFish" : serverName;
        var fetcher = CreateFetcherByName(songDb, effectiveServer, accessCode);
        var source = effectiveServer switch
        {
            "lxns" => "Lxns",
            "DivingFish" => "DivingFish",
            "Louis" => "Louis",
            _ => effectiveServer
        };

        return (new ResolvedPlayer(qq, null, target.IsSelf, fetcher), source);
    }

    private static DataFetcher CreateFetcherByName(SongDb<ChunithmSong> songDb, string name, string? accessCode)
    {
        try
        {
            return name switch
            {
                "DivingFish" => new DivingFishDataFetcher(songDb),
                "Louis"      => new LouisDataFetcher(songDb),
                "lxns"       => new LxnsDataFetcher(songDb),
                "RinNET"     => new AllNetBasedNetDataFetcher(songDb, "RinNET", "aqua.naominet.live",
                    ConfigurationManager.Configuration.Chunithm.RinNetKeyChip, accessCode ?? ""),
                "Aqua"       => new AllNetBasedNetDataFetcher(songDb, "Aqua", "aqua.msm.moe",
                    ConfigurationManager.Configuration.Chunithm.AllNetKeyChip, accessCode ?? ""),
                _ => Dns.GetHostAddresses(name).Length != 0
                    ? new AllNetBasedNetDataFetcher(songDb, name, name,
                        ConfigurationManager.Configuration.Chunithm.AllNetKeyChip, accessCode ?? "")
                    : throw new InvalidDataException("无效的中二查分器服务器名：" + name)
            };
        }
        catch (Exception ex) when (ex is SocketException or ArgumentException)
        {
            throw new InvalidDataException("无效的中二查分器服务器名：" + name, ex);
        }
    }

    private static ChunithmPlayerScoreDataset BuildB50OnlyDataset(
        ChunithmRating rating,
        string source,
        ChunithmPlayerTarget target,
        string privacyNote,
        DateTimeOffset now)
    {
        var best = rating.Records.Best ?? [];
        var recent = rating.Records.Recent ?? [];
        rating.IsB50 = recent.Length > 0;
        var dict = new Dictionary<(long SongId, int LevelIdx), ChunithmScore>();

        foreach (var sc in best.Concat(recent))
        {
            var key = (sc.Id, (int)sc.LevelIndex);
            if (!dict.TryGetValue(key, out var existing) || sc.Achievement > existing.Achievement)
            {
                dict[key] = sc;
            }
        }

        var nickname = !string.IsNullOrWhiteSpace(rating.Username)
            ? rating.Username.Trim()
            : (target.Username ?? target.Qq?.ToString(CultureInfo.InvariantCulture) ?? "未知玩家");

        return new ChunithmPlayerScoreDataset(
            Nickname: nickname,
            Source: string.IsNullOrWhiteSpace(rating.DataSource) ? source : rating.DataSource,
            Scope: "b50_only",
            TargetQq: target.Qq,
            TargetUsername: target.Username,
            Scores: dict,
            Best30Scores: best,
            New20Scores: recent,
            RatingOverride: rating.Rating,
            PrivacyNote: privacyNote,
            FetchedAt: now);
    }

    // ─── Normalization & Rating Helpers ───

    private Dictionary<(long SongId, int LevelIdx), ChunithmScore> NormalizeDatasetScores(ChunithmPlayerScoreDataset dataset)
    {
        var result = new Dictionary<(long SongId, int LevelIdx), ChunithmScore>(dataset.Scores.Count);
        foreach (var (key, raw) in dataset.Scores)
        {
            if (raw is null) continue;
            var normalized = EnrichScore(raw, key.LevelIdx, dataset.Catalog);
            var normKey = (normalized.Id, (int)normalized.LevelIndex);
            if (!result.TryGetValue(normKey, out var existing) || normalized.Achievement > existing.Achievement)
            {
                result[normKey] = normalized;
            }
        }

        return result;
    }

    private static ChunithmScore EnrichScore(ChunithmScore raw, int fallbackLevelIdx, IReadOnlyList<ChunithmSong> catalog)
    {
        var song = catalog.FirstOrDefault(s => s.Id == raw.Id);
        var levelIdx = raw.LevelIndex is >= 0 and <= 5 ? (int)raw.LevelIndex : fallbackLevelIdx;

        decimal constant = raw.Constant;
        string level = raw.Level ?? "";
        string title = !string.IsNullOrWhiteSpace(raw.Title) ? raw.Title : (song?.Title ?? $"ID:{raw.Id}");
        string levelLabel = !string.IsNullOrWhiteSpace(raw.LevelLabel) ? raw.LevelLabel : FormatDiffFull(levelIdx);

        if (song is not null)
        {
            var chart = ChunithmOverPower.GetPlayableStandardCharts(song)
                .FirstOrDefault(c => c.LevelIndex == levelIdx);
            if (chart is not null)
            {
                if (constant <= 0) constant = (decimal)chart.Constant;
                if (string.IsNullOrWhiteSpace(level)) level = chart.Level;
                levelLabel = chart.LevelName;
            }
        }

        return new ChunithmScore
        {
            Id = raw.Id,
            Title = title,
            LevelIndex = levelIdx,
            LevelLabel = levelLabel,
            Level = level,
            Constant = constant,
            Achievement = raw.Achievement,
            Fc = raw.Fc ?? "",
            FullChain = raw.FullChain ?? "",
            Clear = raw.Clear
        };
    }

    private async Task<(List<ChunithmScore> B30, List<ChunithmScore> N20)> ResolveB30AndN20Async(
        ChunithmPlayerScoreDataset dataset,
        IReadOnlyDictionary<(long SongId, int LevelIdx), ChunithmScore> normalizedScores,
        CancellationToken cancellationToken)
    {
        if (dataset.Best30Scores is not null || dataset.New20Scores is not null)
        {
            var b30 = (dataset.Best30Scores ?? [])
                .Select(s => EnrichScore(s, (int)s.LevelIndex, dataset.Catalog))
                .OrderByDescending(s => s.Rating)
                .ThenByDescending(s => s.Achievement)
                .Take(30)
                .ToList();
            var n20 = (dataset.New20Scores ?? [])
                .Select(s => EnrichScore(s, (int)s.LevelIndex, dataset.Catalog))
                .OrderByDescending(s => s.Rating)
                .ThenByDescending(s => s.Achievement)
                .Take(20)
                .ToList();
            return (b30, n20);
        }

        return await SplitB30AndN20Async(normalizedScores, dataset.Catalog, _latestVersionsProvider, cancellationToken)
            .ConfigureAwait(false);
    }

    private static async Task<(List<ChunithmScore> B30, List<ChunithmScore> N20)> SplitB30AndN20Async(
        IReadOnlyDictionary<(long SongId, int LevelIdx), ChunithmScore> scores,
        IReadOnlyList<ChunithmSong> songList,
        Func<CancellationToken, Task<IReadOnlySet<string>>> latestVersionsProvider,
        CancellationToken cancellationToken)
    {
        IReadOnlySet<string> newest;
        try
        {
            newest = await latestVersionsProvider(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            Logger.Warn("Failed to fetch CHUNITHM latest_version for B30/N20 split ({0}: {1}); falling back to B30-only ordering.",
                ex.GetType().Name, ex.Message);
            newest = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        }

        var versionBySongId = new Dictionary<long, string>(songList.Count);
        foreach (var song in songList)
        {
            versionBySongId.TryAdd(song.Id, song.Version ?? "");
        }

        var oldList = new List<ChunithmScore>();
        var newList = new List<ChunithmScore>();

        foreach (var sc in scores.Values)
        {
            if (sc.LevelIndex is < 0 or > 4 || sc.Achievement <= 0) continue;
            var isNew = newest.Count > 0 &&
                versionBySongId.TryGetValue(sc.Id, out var ver) &&
                newest.Contains(DataFetcher.NormalizeVersion(ver));

            if (isNew) newList.Add(sc);
            else oldList.Add(sc);
        }

        var b30 = oldList
            .OrderByDescending(s => s.Rating)
            .ThenByDescending(s => s.Achievement)
            .ThenBy(s => s.Id)
            .Take(30)
            .ToList();
        var n20 = newList
            .OrderByDescending(s => s.Rating)
            .ThenByDescending(s => s.Achievement)
            .ThenBy(s => s.Id)
            .Take(20)
            .ToList();

        return (b30, n20);
    }

    private static async Task<IReadOnlySet<string>> DefaultLatestVersionsProviderAsync(CancellationToken _)
        => await DataFetcher.FetchLatestVersions().ConfigureAwait(false);

    private static decimal ComputeSafeAverageRa(IReadOnlyList<ChunithmScore> scores)
    {
        if (scores.Count == 0) return 0m;
        return Math.Round(scores.Sum(s => s.Rating) / scores.Count, 2, MidpointRounding.ToZero);
    }

    private static decimal ComputeOfficialRating(IReadOnlyList<ChunithmScore> b30, IReadOnlyList<ChunithmScore> n20)
    {
        var bSum = b30.Sum(s => s.Rating);
        var nSum = n20.Sum(s => s.Rating);
        var raw = n20.Count > 0 ? (bSum + nSum) / 50m : bSum / 30m;
        return Math.Round(raw, 2, MidpointRounding.ToZero);
    }

    private static JObject ToCompactSummaryEntry(ChunithmScore sc)
    {
        var obj = new JObject
        {
            ["id"] = sc.Id,
            ["title"] = sc.Title,
            ["diff"] = FormatDiffShort((int)sc.LevelIndex),
            ["ds"] = Math.Round((double)sc.Constant, 1),
            ["score"] = sc.Achievement,
            ["ra"] = sc.Rating
        };

        var fc = FormatFcBadge(sc);
        if (!string.IsNullOrEmpty(fc))
        {
            obj["fc"] = fc;
        }

        return obj;
    }

    // ─── Query, Filter & Formatting Helpers ───

    private List<ChunithmSong> ResolveQueryCandidates(
        string query,
        HashSet<long> exactIds,
        HashSet<long> titleOrAliasIds,
        out int? inferredDiff)
    {
        inferredDiff = null;

        var exact = _songDb.SearchSongExact(query.AsMemory());
        foreach (var s in exact)
        {
            exactIds.Add(s.Id);
            titleOrAliasIds.Add(s.Id);
        }

        var broad = _songDb.SearchSong(query.AsMemory());
        foreach (var s in broad)
        {
            titleOrAliasIds.Add(s.Id);
        }

        var merged = exact.Concat(broad).DistinctBy(s => s.Id).ToList();

        // Try stripping leading/trailing difficulty affix (e.g. "MAS Titania", "黑谱 祈", "ULTIMA Titania").
        if (merged.Count == 0 &&
            ChunithmVersusScope.TryStripDifficultyAffix(query.AsMemory(), out var strippedDiff, out var rest) &&
            strippedDiff is >= 0 and <= 4)
        {
            var restStr = rest.ToString().Trim();
            if (!string.IsNullOrEmpty(restStr))
            {
                inferredDiff = strippedDiff;
                var restExact = _songDb.SearchSongExact(restStr.AsMemory());
                foreach (var s in restExact)
                {
                    exactIds.Add(s.Id);
                    titleOrAliasIds.Add(s.Id);
                }

                var restBroad = _songDb.SearchSong(restStr.AsMemory());
                foreach (var s in restBroad)
                {
                    titleOrAliasIds.Add(s.Id);
                }

                merged = restExact.Concat(restBroad).DistinctBy(s => s.Id).ToList();
            }
        }

        // Also match by artist substring (ranked below title/alias matches).
        var artistQuery = inferredDiff.HasValue && ChunithmVersusScope.TryStripDifficultyAffix(query.AsMemory(), out _, out var strippedRest)
            ? strippedRest.ToString().Trim()
            : query;
        if (!string.IsNullOrWhiteSpace(artistQuery))
        {
            var seen = merged.Select(s => s.Id).ToHashSet();
            foreach (var song in _songDb.SongList)
            {
                if (!string.IsNullOrWhiteSpace(song.Artist) &&
                    song.Artist.Contains(artistQuery, StringComparison.OrdinalIgnoreCase) &&
                    seen.Add(song.Id))
                {
                    merged.Add(song);
                }
            }
        }

        return merged;
    }

    private string[] GetDistinctAliases(string title, int maxCount)
    {
        try
        {
            return _songDb.GetSongAliasesByName(title)
                .Select(m => m.ToString().Trim())
                .Where(a => !string.IsNullOrWhiteSpace(a) && !a.Equals(title, StringComparison.OrdinalIgnoreCase))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Take(maxCount)
                .ToArray();
        }
        catch
        {
            return [];
        }
    }

    private static JToken? ResolveBpmToken(ChunithmSong song)
    {
        var allBpms = song.BpmList
            .SelectMany(list => list)
            .Where(b => b > 0)
            .ToList();

        if (allBpms.Count > 0)
        {
            var min = allBpms.Min();
            var max = allBpms.Max();
            if (Math.Abs(max - min) < 0.01)
            {
                return Math.Abs(min - Math.Round(min)) < 0.01
                    ? new JValue((long)Math.Round(min))
                    : new JValue(Math.Round(min, 1));
            }

            return new JValue($"{FormatBpmNum(min)}-{FormatBpmNum(max)}");
        }

        if (song.Bpm > 0)
        {
            return Math.Abs(song.Bpm - Math.Round(song.Bpm)) < 0.01
                ? new JValue((long)Math.Round(song.Bpm))
                : new JValue(Math.Round(song.Bpm, 1));
        }

        return null;
    }

    private static string FormatBpmNum(double bpm)
        => Math.Abs(bpm - Math.Round(bpm)) < 0.01
            ? ((long)Math.Round(bpm)).ToString(CultureInfo.InvariantCulture)
            : Math.Round(bpm, 1).ToString(CultureInfo.InvariantCulture);

    internal static bool TryParseStandardDifficulty(string? input, out int levelIndex)
    {
        levelIndex = -1;
        if (string.IsNullOrWhiteSpace(input)) return false;
        if (!ChunithmVersusScope.TryParseDifficulty(input.Trim(), out var parsed)) return false;
        if (parsed is < 0 or > 4) return false;
        levelIndex = parsed;
        return true;
    }

    private static bool TryParseLevelFilter(string input, out double? minLevel, out double? maxLevel)
    {
        minLevel = null;
        maxLevel = null;

        var parts = LevelRangeSplitRegex().Split(input.Trim());
        if (parts.Length is < 1 or > 2) return false;

        var lo = ParseLevelNumber(parts[0].Trim());
        var hi = parts.Length == 2 ? ParseLevelNumber(parts[1].Trim()) : lo;
        if (lo < 1 || hi < 1 || lo > 16 || hi > 16) return false;
        if (lo > hi) (lo, hi) = (hi, lo);

        minLevel = lo;
        maxLevel = hi;
        return true;
    }

    private static double ParseLevelNumber(string? level)
    {
        if (string.IsNullOrWhiteSpace(level)) return -1;
        var trimmed = level.Trim();
        var plus = trimmed.EndsWith('+');
        var numPart = plus ? trimmed[..^1] : trimmed;
        return int.TryParse(numPart, NumberStyles.Integer, CultureInfo.InvariantCulture, out var whole)
            ? whole + (plus ? 0.5 : 0.0)
            : -1;
    }

    private static bool MatchesGenreFilter(string? songGenre, string? filter)
    {
        if (string.IsNullOrWhiteSpace(filter)) return true;
        if (string.IsNullOrWhiteSpace(songGenre)) return false;

        var f = filter.Trim();
        if (songGenre.Contains(f, StringComparison.OrdinalIgnoreCase)) return true;

        var canonicalFilter = CanonicalizeGenre(f);
        var canonicalSong = CanonicalizeGenre(songGenre);
        return canonicalFilter is not null && canonicalFilter == canonicalSong;
    }

    private static string? CanonicalizeGenre(string genre)
    {
        var g = genre.Trim();
        if (g.Contains("niconico", StringComparison.OrdinalIgnoreCase) ||
            g.Contains("VOCALOID", StringComparison.OrdinalIgnoreCase) ||
            g.Contains("术力口") || g.Contains("V家", StringComparison.OrdinalIgnoreCase))
            return "niconico";
        if (g.Contains("東方") || g.Contains("东方") || g.Contains("touhou", StringComparison.OrdinalIgnoreCase))
            return "touhou";
        if (g.Contains("ORIGINAL", StringComparison.OrdinalIgnoreCase) || g.Contains("原创"))
            return "original";
        if (g.Contains("VARIETY", StringComparison.OrdinalIgnoreCase) || g.Contains("其他") || g.Contains("其它"))
            return "variety";
        if (g.Contains("POPS", StringComparison.OrdinalIgnoreCase) ||
            g.Contains("ANIME", StringComparison.OrdinalIgnoreCase) ||
            g.Contains("流行") || g.Contains("动漫"))
            return "pops_anime";
        if (g.Contains("イロドリミドリ") || g.Contains("彩绿"))
            return "irodorimidori";
        if (g.Contains("ゲキマイ") || g.Contains("音击舞萌") || g.Contains("击中"))
            return "gekimai";
        return null;
    }

    private static bool MatchesVersionFilter(string? songVersion, string? filter)
    {
        if (string.IsNullOrWhiteSpace(filter)) return true;
        if (string.IsNullOrWhiteSpace(songVersion)) return false;

        var normSong = NormalizeVersionKey(songVersion);
        var normFilter = NormalizeVersionKey(filter);
        if (string.IsNullOrEmpty(normFilter)) return true;

        return normSong.Equals(normFilter, StringComparison.OrdinalIgnoreCase) ||
               normSong.Contains(normFilter, StringComparison.OrdinalIgnoreCase);
    }

    private static string NormalizeVersionKey(string version)
    {
        var s = version.Trim();
        s = ChunithmPrefixRegex().Replace(s, "");
        s = s.Replace("-", "").Replace(" ", "").Replace("!", "").Replace("！", "");
        if (s.EndsWith("＋", StringComparison.Ordinal)) s = s[..^1] + "PLUS";
        else if (s.EndsWith("+", StringComparison.Ordinal)) s = s[..^1] + "PLUS";
        return s.ToUpperInvariant();
    }

    private static bool MatchesFcFilter(ChunithmScore score, string? fcFilter)
    {
        if (string.IsNullOrWhiteSpace(fcFilter)) return true;

        return fcFilter switch
        {
            "ajc" or "alljusticecritical" => score.IsAllJusticeCritical,
            "aj" or "alljustice"          => score.IsAllJustice,
            "fc" or "fullcombo"           => score.IsFullCombo,
            "none" or "nofc"              => !score.IsFullCombo,
            _                             => true
        };
    }

    private static string FormatDiffShort(int levelIdx)
        => levelIdx >= 0 && levelIdx < DiffShortNames.Length ? DiffShortNames[levelIdx] : $"LV{levelIdx}";

    private static string FormatDiffFull(int levelIdx)
        => levelIdx >= 0 && levelIdx < ChunithmSong.LevelLabel.Count ? ChunithmSong.LevelLabel[levelIdx] : $"Lv{levelIdx}";

    private static string FormatFcBadge(ChunithmScore sc)
    {
        if (sc.IsAllJusticeCritical) return "AJC";
        if (sc.IsAllJustice) return "AJ";
        if (sc.IsFullCombo) return "FC";
        return "";
    }

    private static string FormatRankUpper(string? rank) => (rank ?? "").Trim().ToLowerInvariant() switch
    {
        "sssp" => "SSS+",
        "sss"  => "SSS",
        "ssp"  => "SS+",
        "ss"   => "SS",
        "sp"   => "S+",
        "s"    => "S",
        var other => other.ToUpperInvariant()
    };

    internal static string FormatFriendlyError(Exception ex)
    {
        if (UserFriendlyErrorFormatter.TryFormat(ex, "chu", out var formatted))
        {
            return formatted;
        }

        var msg = ex.Message;
        if (msg.Contains("403", StringComparison.Ordinal) ||
            msg.Contains("隐私", StringComparison.Ordinal) ||
            msg.Contains("公开", StringComparison.Ordinal))
        {
            return "对方未公开中二节奏成绩或当前无权访问完整记录，可请对方使用 chu bind 完成 OAuth 授权或开启查分器公开权限。";
        }

        if (msg.Contains("绑定", StringComparison.Ordinal) ||
            msg.Contains("OAuth", StringComparison.OrdinalIgnoreCase) ||
            msg.Contains("404", StringComparison.Ordinal))
        {
            return "未找到该玩家的中二节奏查分器绑定记录，请先使用 chu bind 绑定水鱼或落雪查分器。";
        }

        return string.IsNullOrWhiteSpace(msg)
            ? "获取中二节奏玩家成绩失败，请稍后再试。"
            : $"获取中二节奏玩家成绩失败：{msg}";
    }

    [GeneratedRegex(@"\s*[-～~至]\s*")]
    private static partial Regex LevelRangeSplitRegex();

    [GeneratedRegex(@"^CHUNITHM\s*", RegexOptions.IgnoreCase)]
    private static partial Regex ChunithmPrefixRegex();
}
