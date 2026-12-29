using System.Globalization;
using Flurl.Http;
using Marisa.Plugin.Shared.DivingFish;
using Marisa.Plugin.Shared.MaiMaiDx;
using Marisa.Plugin.Shared.MaiMaiDx.DataFetcher;
using Marisa.Plugin.Shared.Util;
using Marisa.Plugin.Shared.Util.SongDb;
using Newtonsoft.Json.Linq;
using NLog;

namespace Marisa.Plugin.MaiMaiDx;

public sealed record MaiMaiPlayerContext(
    long SenderQq,
    IReadOnlyList<long> MentionedQqs,
    MaiMaiB50Snapshot? QuotedB50Snapshot = null,
    string? CurrentUserPrompt = null,
    bool IsQuoteContinuation = false,
    BotCardSnapshot? QuotedCardSnapshot = null);

/// <summary>
///     Player-scoped maimai DX analysis tools exposed to Gemini via native Function Calling:
///     1. get_player_maimai_b50: exact B35 + B15 + pre-computed summary + B35 bench (#36..#43) + full-account overview.
///     2. query_player_maimai_scores: millisecond in-memory filtering over a player's entire score table
///        with scoped bandSummary, silent real-difficulty representative chart selection, plate gaps, and push candidates.
///     3. compare_maimai_players: dedicated 2-player band & head-to-head comparison with silent difficulty ranking.
/// </summary>
public sealed class MaiMaiPlayerChatTools
{
    private const string StatsNote = "apCount已含AP+，fcCount已含FC+/AP/AP+，sssCount已含SSS+，请直接引用切勿重复相加";

    private static readonly Logger Logger = LogManager.GetCurrentClassLogger();
    private static readonly IReadOnlyDictionary<string, string[]> VersionLookup = BuildVersionLookup();

    private readonly SongDb<MaiMaiSong> _songDb;
    private readonly MaiMaiPlayerContext _context;
    private readonly MaiMaiPlayerScoreCache _cache;
    private readonly PlayerScoreFetcherDelegate _scoreFetcher;
    private readonly Func<Ma2ChartCatalog> _chartCatalogProvider;
    private readonly Func<RecommendationDifficultyCatalog> _difficultyCatalogProvider;
    private readonly DivingFishChartStatsProvider? _divingFishStatsProvider;

    public MaiMaiPlayerChatTools(
        SongDb<MaiMaiSong> songDb,
        MaiMaiPlayerContext context,
        MaiMaiPlayerScoreCache? cache = null,
        PlayerScoreFetcherDelegate? scoreFetcher = null,
        MaiMaiDx? plugin = null,
        Ma2ChartCatalog? chartCatalog = null,
        RecommendationDifficultyCatalog? difficultyCatalog = null,
        DivingFishChartStatsCatalog? divingFishStatsCatalog = null,
        DivingFishChartStatsProvider? divingFishStatsProvider = null)
    {
        _songDb = songDb;
        _context = context;
        _cache = cache ?? MaiMaiPlayerScoreCache.Default;
        _scoreFetcher = scoreFetcher ?? CreateDefaultFetcher(plugin, songDb, context.SenderQq);
        _chartCatalogProvider = chartCatalog is not null
            ? () => chartCatalog
            : () => Ma2ChartCatalog.Default;
        _difficultyCatalogProvider = difficultyCatalog is not null
            ? () => difficultyCatalog
            : () => RecommendationDifficultyCatalog.Default;

        if (divingFishStatsCatalog is not null)
        {
            _divingFishStatsProvider = DivingFishChartStatsProvider.FromCatalog(divingFishStatsCatalog);
        }
        else if (divingFishStatsProvider is not null)
        {
            _divingFishStatsProvider = divingFishStatsProvider;
        }
        else if (plugin is not null)
        {
            _divingFishStatsProvider = DivingFishChartStatsProvider.Default;
        }
    }

    public IReadOnlyList<GeminiFunctionTool> BuildTools()
    {
        return
        [
            new GeminiFunctionTool(
                "get_player_maimai_b50",
                "获取玩家的精确舞萌DX B50数据（完整B35旧曲35首 + B15新曲15首 + 精确总分/地板/AP数汇总 + 全成绩可用时的B35门外替补#36~#43与全账号统计概况）。" +
                "默认 target=\"auto\" 会自动识别对象：若引用了魔理沙发的B50成绩图则查图主，若@了其他群友则查被@者，否则查当前提问者自己；若用户追问“那我的呢”可传 target=\"self\"，也可显式传水鱼 username。注意：apCount已含AP+，sssCount已含SSS+。",
                JObject.Parse("""
                {
                  "type": "OBJECT",
                  "properties": {
                    "target": {
                      "type": "STRING",
                      "description": "查询对象模式：auto(默认，优先级：引用B50图主 > @群友 > 提问者本人)、self(提问者自己)、quoted(被引用的B50图主)、mentioned(被@的玩家)"
                    },
                    "username": {
                      "type": "STRING",
                      "description": "可选：仅当当前提问者在本条消息中亲口写出具体水鱼查分器账号名时才填写；若用户@了群友、引用了B50图或查自己，严禁填写此字段，也严禁从群聊历史里借用其他人的账号名"
                    },
                    "include_stats": {
                      "type": "BOOLEAN",
                      "description": "可选，默认false；仅当用户明确询问B50含金量/水不水/拟合定数/AP转化率时才设为true"
                    }
                  }
                }
                """),
                GetPlayerB50Async),

            new GeminiFunctionTool(
                "query_player_maimai_scores",
                "基于玩家全账号所有成绩做精确筛选、区间结构汇总、牌子缺口检查与推分候选检索（非全成绩权限时自动降级为b50_only并明确标出scope）。" +
                "支持：查个人单曲/别名/谱师成绩(query)、查牌子缺口(plate_name 如 彩将/晓将/辉将/霸者/真极/舞神)、按定数/等级(level 如 13+/14)/难度(红/紫/白)/版本/新旧曲/达成率/FC/FS筛选、只看未打曲(unplayed_only)，以及推分排序(close_to_sssp/close_to_sss/close_to_ap)。" +
                "返回当前筛选区间的 bandSummary（红/紫/白谱深度、鸟加/鸟/寸鸟/低分分布、寸鸟样例与代表高难曲）和全账号精确统计 accountStats（apCount已含AP+，fcCount已含FC+/AP/AP+，sssCount已含SSS+，切勿重复相加）。默认不附带统计拟合或绝赞拆解字段，仅当用户明确追问相关指标时才开启对应开关。",
                JObject.Parse("""
                {
                  "type": "OBJECT",
                  "properties": {
                    "target": {
                      "type": "STRING",
                      "description": "查询对象：auto(默认，引用B50图主 > @群友 > 提问者自己)、self、quoted、mentioned"
                    },
                    "username": {
                      "type": "STRING",
                      "description": "可选：仅当当前提问者在本条消息中亲口写出具体水鱼账号名时才填写；若用户@了群友、引用了B50图或查自己，严禁填写此字段，也严禁从群聊历史里借用其他人的账号名"
                    },
                    "query": {
                      "type": "STRING",
                      "description": "可选：曲名、社区别名、曲目ID或谱师名（支持难度前缀如 白潘、红系ぎて），查个人单曲或该谱师成绩"
                    },
                    "plate_name": {
                      "type": "STRING",
                      "description": "可选：牌子名（如 彩将、晓将、辉将、霸者、真极、舞神、镜将），精确对照完成表返回总需数、已完成数及未达标/未打缺口列表"
                    },
                    "level": {
                      "type": "STRING",
                      "description": "可选：等级区间，如 13+、14、14+、13（自动展开为对应定数范围，例如 13+ 为 13.6~13.9，14 为 14.0~14.5）"
                    },
                    "min_ds": { "type": "NUMBER", "description": "可选：最低定数（含），如 14.6（14+起）" },
                    "max_ds": { "type": "NUMBER", "description": "可选：最高定数（含），如 14.9" },
                    "level_index": { "type": "INTEGER", "description": "可选：难度索引 0=Basic, 1=Advanced, 2=Expert(红), 3=Master(紫), 4=Re:Master(白)" },
                    "version": { "type": "STRING", "description": "可选：版本名或牌子代字，如 彩、镜、舞萌DX 2026、FiNALE" },
                    "is_new": { "type": "BOOLEAN", "description": "可选：true 仅看当前版本新曲(B15池)，false 仅看旧曲(B35池)" },
                    "min_ach": { "type": "NUMBER", "description": "可选：最低达成率（含），如 99.8" },
                    "max_ach": { "type": "NUMBER", "description": "可选：最高达成率（含），如 100.4999" },
                    "fc": { "type": "STRING", "description": "可选：FC/AP筛选：ap(含AP和AP+)、app(仅AP+)、fc(含FC/FC+/AP/AP+)、fcp(含FC+及以上)、none(无FC)" },
                    "fs": { "type": "STRING", "description": "可选：FS/FDX筛选：fdx(含FDX/FDX+)、fdxp(仅FDX+)、fs(含FS及以上)、fsp(含FS+及以上)、sync(含SYNC及以上)、none(无同步)" },
                    "unplayed_only": { "type": "BOOLEAN", "description": "可选：true 仅返回未游玩的谱面" },
                    "sort_by": {
                      "type": "STRING",
                      "description": "排序方式：ra_desc(默认)、ach_desc、ach_asc、ds_desc、ds_asc、dx_ratio_desc、close_to_sssp(自动排除>=100.5%按最接近鸟加排)、close_to_sss(自动排除>=100.0%按最接近鸟排)、close_to_ap(自动排除已AP按达成率降序)、total_notes_desc；仅在用户明确询问绝赞或拟合统计时使用：break_desc、break_asc、true_break_desc、true_break_asc、ex_break_desc、fitted_ds_desc、fitted_ds_asc、ap_hardest"
                    },
                    "include_stats": {
                      "type": "BOOLEAN",
                      "description": "可选，默认false；仅当用户明确询问拟合定数、水不水、AP转化率或同定数排名时才设为true"
                    },
                    "include_break_detail": {
                      "type": "BOOLEAN",
                      "description": "可选，默认false；仅当用户明确询问真假绝赞、绝赞拆解或绝赞容错时才设为true"
                    },
                    "limit": { "type": "INTEGER", "description": "返回条数上限，默认15，最大30" }
                  }
                }
                """),
                QueryPlayerScoresAsync),

            new GeminiFunctionTool(
                "compare_maimai_players",
                "专门对比两位舞萌DX玩家在指定定数/等级区间（或全账号）的实力与成绩结构：自动分别汇总双方在该区间的红/紫/白谱深度、鸟加/鸟/寸鸟/低分分布、各自有代表性的高难成绩，以及两人共同打过谱面的直接交锋胜负(headToHead)。两人对比请直接调用本工具，无需分两次查询。支持自动识别提问者与@群友、两位@群友、引用卡片与@群友，或显式指定的两位目标。",
                JObject.Parse("""
                {
                  "type": "OBJECT",
                  "properties": {
                    "target_a": {
                      "type": "STRING",
                      "description": "可选：玩家A目标，支持 auto(默认)、self(提问者本人)、quoted(引用卡片主)、mentioned_1(第1位@群友)、mentioned_2(第2位@群友)，或当前消息中亲口写出的水鱼账号名"
                    },
                    "target_b": {
                      "type": "STRING",
                      "description": "可选：玩家B目标，支持 auto(默认)、self、quoted、mentioned_1、mentioned_2，或当前消息中亲口写出的水鱼账号名"
                    },
                    "level": {
                      "type": "STRING",
                      "description": "可选：等级区间，如 13+、14、14+、13（自动展开为对应定数范围，例如 13+ 为 13.6~13.9）"
                    },
                    "min_ds": { "type": "NUMBER", "description": "可选：最低定数（含），如 13.6" },
                    "max_ds": { "type": "NUMBER", "description": "可选：最高定数（含），如 13.9" },
                    "level_index": { "type": "INTEGER", "description": "可选：难度索引 0=Basic, 1=Advanced, 2=Expert(红), 3=Master(紫), 4=Re:Master(白)" },
                    "version": { "type": "STRING", "description": "可选：版本名或牌子代字，如 彩、镜、舞萌DX 2026" },
                    "include_stats": {
                      "type": "BOOLEAN",
                      "description": "可选，默认false；仅当用户明确询问拟合定数、含金量或水不水统计数值时才设为true"
                    }
                  }
                }
                """),
                ComparePlayersAsync)
        ];
    }

    public async Task<JObject> GetPlayerB50Async(JObject args, CancellationToken cancellationToken = default)
    {
        var (target, matchingSnapshot, resolveError) = ResolveTarget(
            args["target"]?.Value<string>(),
            args["username"]?.Value<string>());

        if (resolveError is not null || target is null)
        {
            return new JObject
            {
                ["found"] = false,
                ["error"] = resolveError ?? "无法解析目标玩家"
            };
        }

        var (dataset, loadError) = await LoadDatasetAsync(target, matchingSnapshot, cancellationToken);
        if (loadError is not null || dataset is null)
        {
            return new JObject
            {
                ["found"] = false,
                ["targetResolved"] = target.ResolvedKind,
                ["error"] = loadError ?? "未能获取玩家成绩"
            };
        }

        var computed = ComputeB50AndStats(dataset);
        var includeStats = args["include_stats"]?.Value<bool?>() ?? false;
        RecommendationDifficultyCatalog? diffCatalog = includeStats ? _difficultyCatalogProvider() : null;
        DivingFishChartStatsCatalog? divingFishStats = includeStats
            ? await ResolveDivingFishStatsAsync(awaitIfUncached: true, cancellationToken)
            : null;
        var b35Floor = computed.B35.Count >= DivingFishDataFetcher.OldScoreLimit
            ? computed.B35[^1].Rating
            : 0;

        var result = new JObject
        {
            ["found"] = true,
            ["scope"] = dataset.Scope,
            ["source"] = dataset.Source,
            ["nickname"] = SanitizeNickname(dataset.Nickname, target, "当前玩家"),
            ["targetResolved"] = target.ResolvedKind,
            ["apBonusEnabled"] = IsApBonusEnabled(),
            ["dualVersionB15Enabled"] = MaiMaiSongInfo.IsDualVersionB15Enabled,
            ["statsNote"] = StatsNote,
            ["summary"] = BuildSummaryJson(computed.Summary),
            ["accountStats"] = BuildAccountStatsJson(computed),
            ["b35"] = BuildRankedScoreArray(computed.B35, startRank: 1, defaultIsNew: false, b35Floor: null, includeStats, diffCatalog, divingFishStats),
            ["b15"] = BuildRankedScoreArray(computed.B15, startRank: 1, defaultIsNew: true, b35Floor: null, includeStats, diffCatalog, divingFishStats)
        };

        if (dataset.Scope == "all_scores" && computed.B35Bench.Count > 0)
        {
            result["b35Bench"] = BuildRankedScoreArray(
                computed.B35Bench,
                startRank: computed.B35.Count + 1,
                defaultIsNew: false,
                b35Floor: b35Floor,
                includeStats,
                diffCatalog,
                divingFishStats);
        }

        if (matchingSnapshot is { IsFiltered: true })
        {
            result["quotedFilteredB50"] = new JObject
            {
                ["filterTitle"] = matchingSnapshot.FilterTitle,
                ["merged"] = matchingSnapshot.Merged,
                ["summary"] = JObject.FromObject(matchingSnapshot.Summary),
                ["oldScores"] = JArray.FromObject(matchingSnapshot.OldScores),
                ["newScores"] = JArray.FromObject(matchingSnapshot.NewScores)
            };
        }

        if (!string.IsNullOrWhiteSpace(dataset.PrivacyNote))
        {
            result["privacyNote"] = dataset.PrivacyNote;
        }

        return result;
    }

    public async Task<JObject> QueryPlayerScoresAsync(JObject args, CancellationToken cancellationToken = default)
    {
        var (target, matchingSnapshot, resolveError) = ResolveTarget(
            args["target"]?.Value<string>(),
            args["username"]?.Value<string>());

        if (resolveError is not null || target is null)
        {
            return new JObject
            {
                ["found"] = false,
                ["error"] = resolveError ?? "无法解析目标玩家"
            };
        }

        var (dataset, loadError) = await LoadDatasetAsync(target, matchingSnapshot, cancellationToken);
        if (loadError is not null || dataset is null)
        {
            return new JObject
            {
                ["found"] = false,
                ["targetResolved"] = target.ResolvedKind,
                ["error"] = loadError ?? "未能获取玩家成绩"
            };
        }

        var computed = ComputeB50AndStats(dataset);

        var queryText = args["query"]?.Value<string>()?.Trim();
        var plateName = args["plate_name"]?.Value<string>()?.Trim();
        var levelText = args["level"]?.Value<string>()?.Trim();
        var minDs = args["min_ds"]?.Value<double?>();
        var maxDs = args["max_ds"]?.Value<double?>();
        if (!string.IsNullOrWhiteSpace(levelText) && TryParseLevelRange(levelText, out var lvlMin, out var lvlMax))
        {
            minDs ??= lvlMin;
            maxDs ??= lvlMax;
        }
        if (minDs.HasValue && maxDs.HasValue && minDs.Value > maxDs.Value)
        {
            (minDs, maxDs) = (maxDs, minDs);
        }

        var levelIndex = args["level_index"]?.Value<int?>();
        var version = args["version"]?.Value<string>()?.Trim();
        var isNew = args["is_new"]?.Value<bool?>();
        var minAch = args["min_ach"]?.Value<double?>();
        var maxAch = args["max_ach"]?.Value<double?>();
        if (minAch.HasValue && maxAch.HasValue && minAch.Value > maxAch.Value)
        {
            (minAch, maxAch) = (maxAch, minAch);
        }

        var fcFilter = args["fc"]?.Value<string>()?.Trim().ToLowerInvariant();
        var fsFilter = args["fs"]?.Value<string>()?.Trim().ToLowerInvariant();
        var unplayedOnly = args["unplayed_only"]?.Value<bool?>() ?? false;
        var rawSort = args["sort_by"]?.Value<string>()?.Trim().ToLowerInvariant();
        var includeStatsArg = args["include_stats"]?.Value<bool?>() ?? false;
        var includeBreakDetailArg = args["include_break_detail"]?.Value<bool?>() ?? false;
        var limit = Math.Clamp(args["limit"]?.Value<int?>() ?? 15, 1, 30);

        var effectiveSortForFlags = string.IsNullOrWhiteSpace(rawSort)
            ? (!string.IsNullOrWhiteSpace(plateName) ? "ds_desc" : "ra_desc")
            : rawSort;
        var includeBreakDetail = includeBreakDetailArg || IsBreakSortMode(effectiveSortForFlags);
        var includeStats = includeStatsArg || IsStatsSortMode(effectiveSortForFlags);

        var chartCatalog = includeBreakDetail ? _chartCatalogProvider() : null;
        var diffCatalog = _difficultyCatalogProvider();
        var divingFishStats = await ResolveDivingFishStatsAsync(awaitIfUncached: true, cancellationToken);

        if (!string.IsNullOrWhiteSpace(plateName))
        {
            return BuildPlateQueryResponse(
                dataset,
                target,
                computed,
                plateName,
                minDs,
                maxDs,
                levelIndex,
                minAch,
                maxAch,
                unplayedOnly,
                rawSort,
                limit,
                includeStats,
                includeBreakDetail,
                chartCatalog,
                diffCatalog,
                divingFishStats);
        }

        var effectiveSort = string.IsNullOrWhiteSpace(rawSort) ? "ra_desc" : rawSort;
        int? inferredDiff = null;
        var candidates = new List<EvaluatedChartScore>();

        if (!string.IsNullOrWhiteSpace(queryText))
        {
            var matchedCharts = ResolveQueryCharts(queryText, out inferredDiff);
            var effectiveLevel = levelIndex ?? inferredDiff;

            foreach (var (song, idx) in matchedCharts)
            {
                if (effectiveLevel.HasValue && idx != effectiveLevel.Value) continue;
                if (song.Id > 100000 && !string.IsNullOrWhiteSpace(version)) continue;

                var ds = idx < song.Constants.Count ? song.Constants[idx] : 0.0;
                if (minDs.HasValue && ds < minDs.Value - 0.001) continue;
                if (maxDs.HasValue && ds > maxDs.Value + 0.001) continue;
                if (!MatchesVersionFilter(song.Version, version)) continue;
                if (isNew.HasValue && song.Info.IsNew != isNew.Value) continue;

                dataset.Scores.TryGetValue((song.Id, idx), out var rawScore);
                var score = rawScore is not null ? NormalizeScore(rawScore, song) : null;

                if (unplayedOnly && score is not null) continue;
                if (!MatchesScoreFilters(score, minAch, maxAch, fcFilter, fsFilter, effectiveSort, includeUnplayed: unplayedOnly || (!minAch.HasValue && !maxAch.HasValue && string.IsNullOrEmpty(fcFilter) && string.IsNullOrEmpty(fsFilter))))
                    continue;

                candidates.Add(CreateEvaluated(song, idx, score, computed, chartCatalog, diffCatalog, divingFishStats, includeBreakDetail));
            }
        }
        else if (unplayedOnly)
        {
            foreach (var song in _songDb.SongList)
            {
                if (song.Id > 100000) continue;
                if (!MatchesVersionFilter(song.Version, version)) continue;
                if (isNew.HasValue && song.Info.IsNew != isNew.Value) continue;

                for (var idx = 0; idx < song.Constants.Count; idx++)
                {
                    if (levelIndex.HasValue && idx != levelIndex.Value) continue;
                    var ds = song.Constants[idx];
                    if (minDs.HasValue && ds < minDs.Value - 0.001) continue;
                    if (maxDs.HasValue && ds > maxDs.Value + 0.001) continue;
                    if (dataset.Scores.ContainsKey((song.Id, idx))) continue;

                    candidates.Add(CreateEvaluated(song, idx, score: null, computed, chartCatalog, diffCatalog, divingFishStats, includeBreakDetail));
                }
            }
        }
        else
        {
            foreach (var rawScore in dataset.Scores.Values)
            {
                if (rawScore.Id > 100000) continue;
                var song = _songDb.GetSongById(rawScore.Id);
                var score = NormalizeScore(rawScore, song);
                var idx = score.LevelIdx;
                var ds = score.Constant;

                if (levelIndex.HasValue && idx != levelIndex.Value) continue;
                if (minDs.HasValue && ds < minDs.Value - 0.001) continue;
                if (maxDs.HasValue && ds > maxDs.Value + 0.001) continue;
                if (!string.IsNullOrWhiteSpace(version) && (song is null || !MatchesVersionFilter(song.Version, version))) continue;
                if (isNew.HasValue && (song?.Info.IsNew ?? false) != isNew.Value) continue;
                if (!MatchesScoreFilters(score, minAch, maxAch, fcFilter, fsFilter, effectiveSort, includeUnplayed: false)) continue;

                candidates.Add(CreateEvaluated(song, idx, score, computed, chartCatalog, diffCatalog, divingFishStats, includeBreakDetail));
            }
        }

        var ordered = ApplySort(candidates, effectiveSort, defaultUnplayedLast: !unplayedOnly);
        var top = ordered.Take(limit).ToList();

        var result = new JObject
        {
            ["found"] = true,
            ["scope"] = dataset.Scope,
            ["source"] = dataset.Source,
            ["nickname"] = SanitizeNickname(dataset.Nickname, target, "当前玩家"),
            ["targetResolved"] = target.ResolvedKind,
            ["apBonusEnabled"] = IsApBonusEnabled(),
            ["dualVersionB15Enabled"] = MaiMaiSongInfo.IsDualVersionB15Enabled,
            ["statsNote"] = StatsNote,
            ["sortBy"] = effectiveSort,
            ["totalMatched"] = candidates.Count,
            ["returned"] = top.Count,
            ["bandSummary"] = BuildBandSummaryJson(candidates, includeRepresentativeCharts: true, includeStatsInRepresentative: false),
            ["accountStats"] = BuildAccountStatsJson(computed),
            ["items"] = new JArray(top.Select(item => ToItemJson(item, includeStats, includeBreakDetail)))
        };

        if (inferredDiff.HasValue)
        {
            result["inferredDifficulty"] = MaiMaiB50Snapshot.FormatDiffName(inferredDiff.Value);
        }

        if (!string.IsNullOrWhiteSpace(dataset.PrivacyNote))
        {
            result["privacyNote"] = dataset.PrivacyNote;
        }

        return result;
    }

    public async Task<JObject> ComparePlayersAsync(JObject args, CancellationToken cancellationToken = default)
    {
        var rawTargetA = args["target_a"]?.Value<string>();
        var rawTargetB = args["target_b"]?.Value<string>();

        var (targetA, snapA, targetB, snapB, resolveError) = ResolveComparisonTargets(rawTargetA, rawTargetB);
        if (resolveError is not null || targetA is null || targetB is null)
        {
            return new JObject
            {
                ["found"] = false,
                ["error"] = resolveError ?? "无法解析两位对比玩家"
            };
        }

        var levelText = args["level"]?.Value<string>()?.Trim();
        var minDs = args["min_ds"]?.Value<double?>();
        var maxDs = args["max_ds"]?.Value<double?>();
        if (!string.IsNullOrWhiteSpace(levelText) && TryParseLevelRange(levelText, out var lvlMin, out var lvlMax))
        {
            minDs ??= lvlMin;
            maxDs ??= lvlMax;
        }
        if (minDs.HasValue && maxDs.HasValue && minDs.Value > maxDs.Value)
        {
            (minDs, maxDs) = (maxDs, minDs);
        }

        var levelIndex = args["level_index"]?.Value<int?>();
        var version = args["version"]?.Value<string>()?.Trim();
        var includeStats = args["include_stats"]?.Value<bool?>() ?? false;

        var taskA = LoadDatasetAsync(targetA, snapA, cancellationToken);
        var taskB = LoadDatasetAsync(targetB, snapB, cancellationToken);
        var taskStats = ResolveDivingFishStatsAsync(awaitIfUncached: true, cancellationToken);
        await Task.WhenAll(taskA, taskB, taskStats);

        var (datasetA, errorA) = await taskA;
        var (datasetB, errorB) = await taskB;
        var divingFishStats = await taskStats;

        if (errorA is not null || datasetA is null)
        {
            return new JObject
            {
                ["found"] = false,
                ["error"] = $"无法获取玩家A成绩：{SanitizeErrorMessage(errorA, targetA)}"
            };
        }

        if (errorB is not null || datasetB is null)
        {
            return new JObject
            {
                ["found"] = false,
                ["error"] = $"无法获取玩家B成绩：{SanitizeErrorMessage(errorB, targetB)}"
            };
        }

        var diffCatalog = _difficultyCatalogProvider();
        var computedA = ComputeB50AndStats(datasetA);
        var computedB = ComputeB50AndStats(datasetB);

        var filteredA = CollectFilteredPlayedScores(datasetA, computedA, minDs, maxDs, levelIndex, version, diffCatalog, divingFishStats);
        var filteredB = CollectFilteredPlayedScores(datasetB, computedB, minDs, maxDs, levelIndex, version, diffCatalog, divingFishStats);

        var result = new JObject
        {
            ["found"] = true,
            ["apBonusEnabled"] = IsApBonusEnabled(),
            ["dualVersionB15Enabled"] = MaiMaiSongInfo.IsDualVersionB15Enabled,
            ["statsNote"] = StatsNote
        };

        var filterObj = new JObject();
        if (!string.IsNullOrWhiteSpace(levelText)) filterObj["level"] = levelText;
        if (minDs.HasValue) filterObj["minDs"] = Math.Round(minDs.Value, 1);
        if (maxDs.HasValue) filterObj["maxDs"] = Math.Round(maxDs.Value, 1);
        if (levelIndex.HasValue)
        {
            filterObj["levelIndex"] = levelIndex.Value;
            filterObj["diff"] = MaiMaiB50Snapshot.FormatDiffName(levelIndex.Value);
        }
        if (!string.IsNullOrWhiteSpace(version)) filterObj["version"] = version;
        if (filterObj.Count > 0) result["filter"] = filterObj;

        result["playerA"] = BuildComparisonPlayerJson(datasetA, targetA, computedA, filteredA, "玩家A", includeStats);
        result["playerB"] = BuildComparisonPlayerJson(datasetB, targetB, computedB, filteredB, "玩家B", includeStats);
        result["headToHead"] = BuildHeadToHeadJson(filteredA, filteredB, includeStats);

        if (datasetA.Scope != "all_scores" || datasetB.Scope != "all_scores")
        {
            result["comparisonNote"] = "至少有一位玩家当前仅获取到公开 B50（scope=b50_only），区间计数与共同交集仅反映可用成绩范围。";
        }

        return result;
    }

    private JObject BuildPlateQueryResponse(
        MaiMaiPlayerScoreDataset dataset,
        MaiMaiPlayerTarget target,
        ComputedB50 computed,
        string rawPlateName,
        double? minDs,
        double? maxDs,
        int? levelIndex,
        double? minAch,
        double? maxAch,
        bool unplayedOnly,
        string? rawSort,
        int limit,
        bool includeStats,
        bool includeBreakDetail,
        Ma2ChartCatalog? chartCatalog,
        RecommendationDifficultyCatalog? diffCatalog,
        DivingFishChartStatsCatalog divingFishStats)
    {
        var normalized = rawPlateName.EndsWith(PlateData.CommandSuffix, StringComparison.Ordinal)
            ? rawPlateName
            : rawPlateName + PlateData.CommandSuffix;

        var charters = _songDb.SongList
            .SelectMany(s => s.Charters)
            .Where(c => !string.IsNullOrWhiteSpace(c) && c != "-" && c != "N/A")
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        var artists = _songDb.SongList
            .Select(s => s.Info.Artist)
            .Where(a => !string.IsNullOrWhiteSpace(a))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        PlateData.Query? plateQuery = null;
        PlateData.ParseError? parseError = null;
        if (!PlateData.TryParse(normalized, charters, artists, out plateQuery, out parseError))
        {
            if (!PlateData.TryParseScope(rawPlateName, out plateQuery, out var scopeErr))
            {
                return new JObject
                {
                    ["found"] = false,
                    ["error"] = parseError?.Detail ?? scopeErr?.Detail ?? $"无法识别牌子：{rawPlateName}"
                };
            }
        }

        var nonUtageSongs = _songDb.SongList.Where(s => s.Id <= 100000).ToList();
        var requiredCharts = PlateData.SelectCharts(plateQuery!, nonUtageSongs);
        if (requiredCharts.Count == 0)
        {
            return new JObject
            {
                ["found"] = false,
                ["error"] = $"未找到牌子「{rawPlateName}」对应的谱面"
            };
        }

        var completedCount = 0;
        var unplayedGapCount = 0;
        var belowThresholdGapCount = 0;
        var gaps = new List<EvaluatedChartScore>();

        foreach (var (constant, lvlIdx, song) in requiredCharts)
        {
            dataset.Scores.TryGetValue((song.Id, lvlIdx), out var rawScore);
            var score = rawScore is not null ? NormalizeScore(rawScore, song) : null;

            if (IsThresholdReached(plateQuery!.Threshold, score, song, lvlIdx))
            {
                completedCount++;
                continue;
            }

            if (score is null) unplayedGapCount++;
            else belowThresholdGapCount++;

            if (levelIndex.HasValue && lvlIdx != levelIndex.Value) continue;
            if (minDs.HasValue && constant < minDs.Value - 0.001) continue;
            if (maxDs.HasValue && constant > maxDs.Value + 0.001) continue;
            if (unplayedOnly && score is not null) continue;
            if (minAch.HasValue && (score is null || score.Achievement < minAch.Value - 1e-6)) continue;
            if (maxAch.HasValue && (score is null || score.Achievement > maxAch.Value + 1e-6)) continue;

            gaps.Add(CreateEvaluated(song, lvlIdx, score, computed, chartCatalog, diffCatalog, divingFishStats, includeBreakDetail));
        }

        var effectiveSort = string.IsNullOrWhiteSpace(rawSort) ? "ds_desc" : rawSort;
        var orderedGaps = ApplySort(gaps, effectiveSort, defaultUnplayedLast: false);
        var topGaps = orderedGaps.Take(limit).ToList();

        var plateProgress = new JObject
        {
            ["plate"] = rawPlateName,
            ["threshold"] = plateQuery!.Threshold.DisplayName,
            ["targetDifficulties"] = new JArray(plateQuery.LevelIdxes.Select(MaiMaiB50Snapshot.FormatDiffName)),
            ["totalRequired"] = requiredCharts.Count,
            ["completed"] = completedCount,
            ["remainingCount"] = requiredCharts.Count - completedCount,
            ["unplayedCount"] = unplayedGapCount,
            ["belowThresholdCount"] = belowThresholdGapCount
        };

        var namePlateCharts = PlateData.NamePlateCharts(plateQuery, nonUtageSongs);
        if (namePlateCharts.Count > 0)
        {
            var byDiff = new JArray();
            var allDone = 0;
            foreach (var grp in namePlateCharts.GroupBy(c => c.LevelIdx).OrderBy(g => g.Key))
            {
                var grpTotal = grp.Count();
                var grpDone = grp.Count(c =>
                    dataset.Scores.TryGetValue((c.Song.Id, c.LevelIdx), out var s) &&
                    IsThresholdReached(plateQuery.Threshold, NormalizeScore(s, c.Song), c.Song, c.LevelIdx));
                allDone += grpDone;
                byDiff.Add(new JObject
                {
                    ["levelIndex"] = grp.Key,
                    ["diff"] = MaiMaiB50Snapshot.FormatDiffName(grp.Key),
                    ["total"] = grpTotal,
                    ["done"] = grpDone,
                    ["remaining"] = grpTotal - grpDone
                });
            }

            plateProgress["namePlateFullProgress"] = new JObject
            {
                ["totalAllDiffs"] = namePlateCharts.Count,
                ["completedAllDiffs"] = allDone,
                ["remainingAllDiffs"] = namePlateCharts.Count - allDone,
                ["byDifficulty"] = byDiff
            };
        }

        if (dataset.Scope != "all_scores")
        {
            plateProgress["warning"] = "当前仅获取到公开 B50（50首），未进 B50 的已打曲目会被计为未完成，牌子缺口仅供参考。";
        }

        var result = new JObject
        {
            ["found"] = true,
            ["scope"] = dataset.Scope,
            ["source"] = dataset.Source,
            ["nickname"] = SanitizeNickname(dataset.Nickname, target, "当前玩家"),
            ["targetResolved"] = target.ResolvedKind,
            ["apBonusEnabled"] = IsApBonusEnabled(),
            ["dualVersionB15Enabled"] = MaiMaiSongInfo.IsDualVersionB15Enabled,
            ["statsNote"] = StatsNote,
            ["sortBy"] = effectiveSort,
            ["plateProgress"] = plateProgress,
            ["totalMatched"] = gaps.Count,
            ["returned"] = topGaps.Count,
            ["accountStats"] = BuildAccountStatsJson(computed),
            ["items"] = new JArray(topGaps.Select(g =>
            {
                var obj = ToItemJson(g, includeStats, includeBreakDetail);
                obj["plateStatus"] = g.Played ? "below_threshold" : "unplayed";
                return obj;
            }))
        };

        if (!string.IsNullOrWhiteSpace(dataset.PrivacyNote))
        {
            result["privacyNote"] = dataset.PrivacyNote;
        }

        return result;
    }

    private (MaiMaiPlayerTarget? TargetA, MaiMaiB50Snapshot? SnapA, MaiMaiPlayerTarget? TargetB, MaiMaiB50Snapshot? SnapB, string? Error)
        ResolveComparisonTargets(string? rawTargetA, string? rawTargetB)
    {
        if (!TryResolveExplicitComparisonSlot(rawTargetA, out var targetA, out var snapA, out var errA))
        {
            return (null, null, null, null, errA);
        }

        if (!TryResolveExplicitComparisonSlot(rawTargetB, out var targetB, out var snapB, out var errB))
        {
            return (null, null, null, null, errB);
        }

        var autoCandidates = BuildAutoComparisonCandidates();

        if (targetA is null)
        {
            foreach (var cand in autoCandidates)
            {
                if (targetB is not null && IsSamePlayerTarget(cand.Target, targetB)) continue;
                targetA = cand.Target;
                snapA = cand.Snap;
                break;
            }
        }

        if (targetB is null)
        {
            foreach (var cand in autoCandidates)
            {
                if (targetA is not null && IsSamePlayerTarget(cand.Target, targetA)) continue;
                targetB = cand.Target;
                snapB = cand.Snap;
                break;
            }
        }

        if (targetA is null || targetB is null)
        {
            return (null, null, null, null, "未能确定两位对比玩家，请 @ 对方、同时 @ 两位群友、引用对方成绩卡，或直接写出两位水鱼账号名");
        }

        if (IsSamePlayerTarget(targetA, targetB))
        {
            return (null, null, null, null, "需要指定两位不同的玩家才能进行对比（请 @ 其他群友，或同时 @ 两位群友）");
        }

        return (targetA, snapA, targetB, snapB, null);
    }

    private bool TryResolveExplicitComparisonSlot(
        string? rawSlot,
        out MaiMaiPlayerTarget? target,
        out MaiMaiB50Snapshot? snapshot,
        out string? error)
    {
        target = null;
        snapshot = null;
        error = null;

        var trimmed = rawSlot?.Trim();
        if (string.IsNullOrWhiteSpace(trimmed) ||
            trimmed.Equals("auto", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        switch (trimmed.ToLowerInvariant())
        {
            case "self":
            case "me":
            case "我":
                target = new MaiMaiPlayerTarget(Qq: _context.SenderQq, Username: null, IsSelf: true, ResolvedKind: "self");
                return true;

            case "quoted":
            case "quote":
                if (TryGetAnyQuotedTarget(out var qTarget, out var qSnap))
                {
                    target = qTarget;
                    snapshot = qSnap;
                    return true;
                }
                error = "当前消息未引用魔理沙发出的舞萌玩家卡片";
                return false;

            case "mentioned":
            case "mentioned_1":
            case "mentioned1":
            case "mention_1":
            case "mention1":
            case "at1":
            case "@1":
                if (_context.MentionedQqs.Count == 0)
                {
                    error = "当前消息未 @ 其他玩家";
                    return false;
                }
                var m1 = _context.MentionedQqs[0];
                target = new MaiMaiPlayerTarget(Qq: m1, Username: null, IsSelf: m1 == _context.SenderQq, ResolvedKind: "mentioned_1");
                return true;

            case "mentioned_2":
            case "mentioned2":
            case "mention_2":
            case "mention2":
            case "at2":
            case "@2":
                if (_context.MentionedQqs.Count < 2)
                {
                    error = "当前消息未 @ 第二位玩家";
                    return false;
                }
                var m2 = _context.MentionedQqs[1];
                target = new MaiMaiPlayerTarget(Qq: m2, Username: null, IsSelf: m2 == _context.SenderQq, ResolvedKind: "mentioned_2");
                return true;

            default:
                // Explicit username candidate with anti-bleed protection.
                var hasQuotedContext = _context.QuotedB50Snapshot is not null || _context.QuotedCardSnapshot is not null;
                if (_context.CurrentUserPrompt is not null)
                {
                    var mentionedInPrompt = _context.CurrentUserPrompt.Contains(trimmed, StringComparison.OrdinalIgnoreCase);
                    if (!mentionedInPrompt &&
                        (_context.MentionedQqs.Count > 0 || hasQuotedContext || !_context.IsQuoteContinuation))
                    {
                        Logger.Warn(
                            "Ignored LLM-supplied comparison target '{0}' absent from current prompt (mentioned={1}, hasQuotedCard={2}, isQuoteContinuation={3})",
                            trimmed,
                            _context.MentionedQqs.Count,
                            hasQuotedContext,
                            _context.IsQuoteContinuation);
                        return true; // Leave null so auto-slot selection resolves safely.
                    }
                }

                target = new MaiMaiPlayerTarget(Qq: null, Username: trimmed, IsSelf: false, ResolvedKind: "username");
                return true;
        }
    }

    private List<(MaiMaiPlayerTarget Target, MaiMaiB50Snapshot? Snap)> BuildAutoComparisonCandidates()
    {
        var list = new List<(MaiMaiPlayerTarget Target, MaiMaiB50Snapshot? Snap)>();
        var hasQuoted = TryGetAnyQuotedTarget(out var quotedTarget, out var quotedSnap);
        var selfTarget = new MaiMaiPlayerTarget(Qq: _context.SenderQq, Username: null, IsSelf: true, ResolvedKind: "self");

        void AddIfDistinct(MaiMaiPlayerTarget cand, MaiMaiB50Snapshot? snap)
        {
            if (list.Any(existing => IsSamePlayerTarget(existing.Target, cand))) return;
            list.Add((cand, snap));
        }

        if (_context.MentionedQqs.Count >= 2)
        {
            var m1 = _context.MentionedQqs[0];
            var m2 = _context.MentionedQqs[1];
            AddIfDistinct(new MaiMaiPlayerTarget(m1, null, m1 == _context.SenderQq, "mentioned_1"), null);
            AddIfDistinct(new MaiMaiPlayerTarget(m2, null, m2 == _context.SenderQq, "mentioned_2"), null);
            if (hasQuoted) AddIfDistinct(quotedTarget, quotedSnap);
            AddIfDistinct(selfTarget, null);
        }
        else if (_context.MentionedQqs.Count == 1)
        {
            var m1 = _context.MentionedQqs[0];
            var m1Target = new MaiMaiPlayerTarget(m1, null, m1 == _context.SenderQq, "mentioned_1");
            if (hasQuoted && !IsSamePlayerTarget(quotedTarget, m1Target))
            {
                AddIfDistinct(quotedTarget, quotedSnap);
                AddIfDistinct(m1Target, null);
                AddIfDistinct(selfTarget, null);
            }
            else
            {
                AddIfDistinct(selfTarget, null);
                AddIfDistinct(m1Target, null);
                if (hasQuoted) AddIfDistinct(quotedTarget, quotedSnap);
            }
        }
        else
        {
            AddIfDistinct(selfTarget, null);
            if (hasQuoted) AddIfDistinct(quotedTarget, quotedSnap);
        }

        return list;
    }

    private bool TryGetAnyQuotedTarget(out MaiMaiPlayerTarget target, out MaiMaiB50Snapshot? snapshot)
    {
        if (_context.QuotedB50Snapshot is { } quotedSnap)
        {
            target = TargetFromSnapshot(quotedSnap);
            snapshot = quotedSnap;
            return true;
        }

        if (TryGetQuotedMaiMaiCardTarget(out var cardTarget, out var cardSnap))
        {
            target = cardTarget;
            snapshot = cardSnap;
            return true;
        }

        target = null!;
        snapshot = null;
        return false;
    }

    private static bool IsSamePlayerTarget(MaiMaiPlayerTarget a, MaiMaiPlayerTarget b)
    {
        if (!string.IsNullOrWhiteSpace(a.Username) || !string.IsNullOrWhiteSpace(b.Username))
        {
            return !string.IsNullOrWhiteSpace(a.Username) &&
                   !string.IsNullOrWhiteSpace(b.Username) &&
                   string.Equals(a.Username.Trim(), b.Username.Trim(), StringComparison.OrdinalIgnoreCase);
        }

        return a.Qq.HasValue && b.Qq.HasValue && a.Qq.Value == b.Qq.Value;
    }

    private static string SanitizeNickname(string? nickname, MaiMaiPlayerTarget target, string fallbackLabel)
    {
        var trimmed = nickname?.Trim();
        if (string.IsNullOrWhiteSpace(trimmed)) return fallbackLabel;

        if (target.Qq is { } qq and > 0 &&
            string.Equals(trimmed, qq.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal))
        {
            return fallbackLabel;
        }

        return trimmed;
    }

    private static string SanitizeErrorMessage(string? rawError, MaiMaiPlayerTarget target)
    {
        if (string.IsNullOrWhiteSpace(rawError)) return "未能获取玩家成绩";

        var sanitized = rawError;
        if (target.Qq is { } qq and > 0)
        {
            sanitized = sanitized.Replace(qq.ToString(CultureInfo.InvariantCulture), "[目标玩家]", StringComparison.Ordinal);
        }
        return sanitized;
    }

    private async Task<DivingFishChartStatsCatalog> ResolveDivingFishStatsAsync(
        bool awaitIfUncached,
        CancellationToken cancellationToken)
    {
        if (_divingFishStatsProvider is null) return DivingFishChartStatsCatalog.Empty;

        var cached = _divingFishStatsProvider.CachedCatalog;
        if (cached is not null) return cached;

        if (!awaitIfUncached)
        {
            _divingFishStatsProvider.TriggerBackgroundRefresh();
            return DivingFishChartStatsCatalog.Empty;
        }

        try
        {
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeoutCts.CancelAfter(TimeSpan.FromSeconds(3));
            return await _divingFishStatsProvider.GetAsync(timeoutCts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return _divingFishStatsProvider.GetCachedOrEmpty();
        }
        catch (Exception ex)
        {
            Logger.Debug(ex, "DivingFish chart stats fallback unavailable; proceeding without fallback");
            return _divingFishStatsProvider.GetCachedOrEmpty();
        }
    }

    private static bool TryParseLevelRange(string? rawLevel, out double minDs, out double maxDs)
    {
        minDs = 0;
        maxDs = 0;
        if (string.IsNullOrWhiteSpace(rawLevel)) return false;

        var s = rawLevel.Trim().Replace('＋', '+');
        var isPlus = s.EndsWith('+');
        var core = isPlus ? s[..^1] : s;
        if (!int.TryParse(core, NumberStyles.Integer, CultureInfo.InvariantCulture, out var whole)) return false;

        if (isPlus)
        {
            if (whole is < 7 or > 14) return false;
            minDs = whole + 0.6;
            maxDs = whole + 0.9;
            return true;
        }

        if (whole is < 1 or > 15) return false;
        if (whole == 15)
        {
            minDs = 15.0;
            maxDs = 15.9;
        }
        else if (whole >= 7)
        {
            minDs = whole + 0.0;
            maxDs = whole + 0.5;
        }
        else
        {
            minDs = whole + 0.0;
            maxDs = whole + 0.9;
        }
        return true;
    }

    private static bool IsBreakSortMode(string sortBy) => sortBy is
        "true_break_desc" or "true_break_asc" or
        "break_desc" or "break_asc" or
        "ex_break_desc";

    private static bool IsStatsSortMode(string sortBy) => sortBy is
        "fitted_ds_desc" or "fitted_ds_asc" or
        "ap_hardest";

    private (MaiMaiPlayerTarget? Target, MaiMaiB50Snapshot? MatchingSnapshot, string? Error) ResolveTarget(
        string? rawTarget,
        string? rawUsername)
    {
        var trimmedUsername = rawUsername?.Trim();
        var useExplicitUsername = !string.IsNullOrWhiteSpace(trimmedUsername);
        var hasQuotedContext = _context.QuotedB50Snapshot is not null || _context.QuotedCardSnapshot is not null;
        if (useExplicitUsername && _context.CurrentUserPrompt is not null)
        {
            var mentionedInPrompt = _context.CurrentUserPrompt.Contains(trimmedUsername!, StringComparison.OrdinalIgnoreCase);
            if (!mentionedInPrompt &&
                (_context.MentionedQqs.Count > 0 || hasQuotedContext || !_context.IsQuoteContinuation))
            {
                Logger.Warn(
                    "Ignored LLM-supplied username '{0}' absent from current prompt (mentioned={1}, hasQuotedCard={2}, isQuoteContinuation={3})",
                    trimmedUsername,
                    _context.MentionedQqs.Count,
                    hasQuotedContext,
                    _context.IsQuoteContinuation);
                useExplicitUsername = false;
            }
        }

        if (useExplicitUsername)
        {
            return (
                new MaiMaiPlayerTarget(Qq: null, Username: trimmedUsername, IsSelf: false, ResolvedKind: "username"),
                null,
                null);
        }

        var mode = (rawTarget ?? "auto").Trim().ToLowerInvariant();
        switch (mode)
        {
            case "self":
                return (
                    new MaiMaiPlayerTarget(Qq: _context.SenderQq, Username: null, IsSelf: true, ResolvedKind: "self"),
                    null,
                    null);

            case "quoted":
                if (_context.QuotedB50Snapshot is { } quotedSnap)
                {
                    return (TargetFromSnapshot(quotedSnap), quotedSnap, null);
                }
                if (TryGetQuotedMaiMaiCardTarget(out var quotedCardTarget, out var cardB50Snap))
                {
                    return (quotedCardTarget, cardB50Snap, null);
                }
                return (null, null, "当前消息未引用魔理沙发出的舞萌玩家卡片");

            case "mentioned":
                if (_context.MentionedQqs.Count == 0)
                {
                    return (null, null, "当前消息未 @ 其他玩家");
                }
                var mqq = _context.MentionedQqs[0];
                return (
                    new MaiMaiPlayerTarget(Qq: mqq, Username: null, IsSelf: mqq == _context.SenderQq, ResolvedKind: "mentioned"),
                    null,
                    null);

            default: // "auto"
                if (_context.QuotedB50Snapshot is { } autoSnap)
                {
                    return (TargetFromSnapshot(autoSnap), autoSnap, null);
                }
                if (TryGetQuotedMaiMaiCardTarget(out var autoCardTarget, out var autoCardB50))
                {
                    return (autoCardTarget, autoCardB50, null);
                }
                if (_context.MentionedQqs.Count > 0)
                {
                    var mentioned = _context.MentionedQqs[0];
                    return (
                        new MaiMaiPlayerTarget(Qq: mentioned, Username: null, IsSelf: mentioned == _context.SenderQq, ResolvedKind: "mentioned"),
                        null,
                        null);
                }
                return (
                    new MaiMaiPlayerTarget(Qq: _context.SenderQq, Username: null, IsSelf: true, ResolvedKind: "self"),
                    null,
                    null);
        }
    }

    private bool TryGetQuotedMaiMaiCardTarget(out MaiMaiPlayerTarget target, out MaiMaiB50Snapshot? b50Snapshot)
    {
        target = null!;
        b50Snapshot = null;

        var card = _context.QuotedCardSnapshot;
        if (card is null ||
            !string.Equals(card.Game, "maimai", StringComparison.OrdinalIgnoreCase) ||
            card.Kind == BotCardKind.MaiMaiChartGuide)
        {
            return false;
        }

        if (card.Payload is MaiMaiB50Snapshot payloadB50)
        {
            b50Snapshot = payloadB50;
            target = TargetFromSnapshot(payloadB50);
            return true;
        }

        string? username = null;
        if (card.ExtraData is not null &&
            card.ExtraData.TryGetValue("targetUsername", out var rawUser) &&
            !string.IsNullOrWhiteSpace(rawUser))
        {
            username = rawUser.Trim();
        }

        if (!string.IsNullOrWhiteSpace(username))
        {
            target = new MaiMaiPlayerTarget(Qq: null, Username: username, IsSelf: false, ResolvedKind: "quoted");
            return true;
        }

        if (card.OwnerQq is { } ownerQq and > 0)
        {
            target = new MaiMaiPlayerTarget(
                Qq: ownerQq,
                Username: null,
                IsSelf: ownerQq == _context.SenderQq,
                ResolvedKind: "quoted");
            return true;
        }

        return false;
    }

    private MaiMaiPlayerTarget TargetFromSnapshot(MaiMaiB50Snapshot snap)
    {
        var isSelf = string.IsNullOrWhiteSpace(snap.TargetUsername) && snap.TargetQq == _context.SenderQq;
        return new MaiMaiPlayerTarget(
            Qq: snap.TargetQq,
            Username: snap.TargetUsername,
            IsSelf: isSelf,
            ResolvedKind: "quoted");
    }

    private async Task<(MaiMaiPlayerScoreDataset? Dataset, string? Error)> LoadDatasetAsync(
        MaiMaiPlayerTarget target,
        MaiMaiB50Snapshot? matchingSnapshot,
        CancellationToken cancellationToken)
    {
        if (target.Qq is null && string.IsNullOrWhiteSpace(target.Username))
        {
            if (matchingSnapshot is not null)
            {
                return (DatasetFromSnapshot(matchingSnapshot, fallbackReason: null), null);
            }
            return (null, "无法确定目标玩家 QQ 或查分器账号名");
        }

        try
        {
            var dataset = await _cache.GetOrFetchPlayerScoresAsync(
                target.CacheKey,
                ct => _scoreFetcher(target, ct),
                cancellationToken);
            return (dataset, null);
        }
        catch (Exception ex)
        {
            Logger.Warn("Failed to fetch player maimai scores for {0} ({1}: {2})", target.CacheKey, ex.GetType().Name, ex.Message);
            if (matchingSnapshot is not null)
            {
                return (DatasetFromSnapshot(matchingSnapshot, fallbackReason: ex.Message), null);
            }
            return (null, ex.Message);
        }
    }

    private static MaiMaiPlayerScoreDataset DatasetFromSnapshot(MaiMaiB50Snapshot snapshot, string? fallbackReason)
    {
        SongScore ToSongScore(MaiMaiSnapshotScore s) => new()
        {
            Id = s.SongId,
            Title = s.Title,
            Type = s.Type,
            LevelIdx = s.LevelIndex,
            Level = s.Level,
            Constant = s.Ds,
            Achievement = s.Ach,
            Fc = s.Fc,
            Fs = s.Fs,
            DxScore = s.DxScore,
            MaxDx = s.MaxDxScore
        };

        var oldList = snapshot.OldScores.Select(ToSongScore).ToList();
        var newList = snapshot.NewScores.Select(ToSongScore).ToList();
        var dict = new Dictionary<(long SongId, int LevelIdx), SongScore>();
        foreach (var sc in oldList.Concat(newList))
        {
            var key = (sc.Id, sc.LevelIdx);
            if (!dict.TryGetValue(key, out var existing) || sc.Achievement > existing.Achievement)
            {
                dict[key] = sc;
            }
        }

        var note = string.IsNullOrWhiteSpace(fallbackReason)
            ? "当前仅使用被引用 B50 图的快照数据（50首范围）。"
            : $"实时拉取全成绩失败（{fallbackReason}），已优雅回退至被引用 B50 图快照数据（仅含图内成绩，范围 b50_only）。";

        return new MaiMaiPlayerScoreDataset(
            Nickname: snapshot.Nickname,
            Source: snapshot.Source,
            Scope: "b50_only",
            TargetQq: snapshot.TargetQq,
            TargetUsername: snapshot.TargetUsername,
            Scores: dict,
            PublicOldScores: oldList,
            PublicNewScores: newList,
            PrivacyNote: note,
            FetchedAt: snapshot.CreatedAt);
    }

    private static PlayerScoreFetcherDelegate CreateDefaultFetcher(
        MaiMaiDx? plugin,
        SongDb<MaiMaiSong> songDb,
        long senderQq)
    {
        return async (target, _) =>
        {
            if (plugin is null)
            {
                throw new InvalidOperationException("MaiMaiDx 插件实例不可用，无法拉取实时成绩");
            }

            var (player, source) = plugin.ResolvePlayerForChat(senderQq, target.Qq, target.Username);
            var now = DateTimeOffset.UtcNow;

            // DivingFish OAuth + username can only query public B50; calling GetScores would silently return 50 records.
            if (player.Username is not null &&
                player.Fetcher is DivingFishDataFetcher &&
                DivingFishOAuth.IsConfigured)
            {
                var publicB50 = await player.Fetcher.GetRating(player);
                return BuildB50OnlyDataset(
                    publicB50,
                    source,
                    target,
                    "水鱼 OAuth 模式下按账号名仅支持查询公开 B50（50首），无法获取全账号成绩。",
                    now);
            }

            try
            {
                var (nickname, rawScores) = await player.Fetcher.GetScores(player);
                var enriched = new Dictionary<(long SongId, int LevelIdx), SongScore>(rawScores.Count);
                foreach (var (key, sc) in rawScores)
                {
                    var song = songDb.GetSongById(key.Id);
                    enriched[key] = NormalizeScoreStatic(sc, song);
                }

                return new MaiMaiPlayerScoreDataset(
                    Nickname: string.IsNullOrWhiteSpace(nickname) ? (target.Username ?? target.Qq?.ToString() ?? "未知玩家") : nickname,
                    Source: source,
                    Scope: "all_scores",
                    TargetQq: target.Qq,
                    TargetUsername: target.Username,
                    Scores: enriched,
                    PublicOldScores: null,
                    PublicNewScores: null,
                    PrivacyNote: null,
                    FetchedAt: now);
            }
            catch (Exception ex) when (ex is HttpRequestException or FlurlHttpException)
            {
                // Graceful fallback to public B50 when full scores are blocked by privacy or missing OAuth.
                var publicB50 = await player.Fetcher.GetRating(player);
                return BuildB50OnlyDataset(
                    publicB50,
                    source,
                    target,
                    $"未能获取全账号成绩（{ex.Message}），已自动降级为公开 B50（仅含 50 首，范围 b50_only）。",
                    now);
            }
        };
    }

    private static MaiMaiPlayerScoreDataset BuildB50OnlyDataset(
        DxRating rating,
        string source,
        MaiMaiPlayerTarget target,
        string privacyNote,
        DateTimeOffset now)
    {
        var oldList = rating.OldScores ?? [];
        var newList = rating.NewScores ?? [];
        var dict = new Dictionary<(long SongId, int LevelIdx), SongScore>();
        foreach (var sc in oldList.Concat(newList))
        {
            var key = (sc.Id, sc.LevelIdx);
            if (!dict.TryGetValue(key, out var existing) || sc.Achievement > existing.Achievement)
            {
                dict[key] = sc;
            }
        }

        return new MaiMaiPlayerScoreDataset(
            Nickname: string.IsNullOrWhiteSpace(rating.Nickname) ? (target.Username ?? target.Qq?.ToString() ?? "未知玩家") : rating.Nickname,
            Source: source,
            Scope: "b50_only",
            TargetQq: target.Qq,
            TargetUsername: target.Username,
            Scores: dict,
            PublicOldScores: oldList,
            PublicNewScores: newList,
            PrivacyNote: privacyNote,
            FetchedAt: now);
    }

    private sealed record ComputedB50(
        List<SongScore> B35,
        List<SongScore> B15,
        List<SongScore> B35Bench,
        HashSet<(long SongId, int LevelIdx)> B35Keys,
        HashSet<(long SongId, int LevelIdx)> B15Keys,
        MaiMaiB50Summary Summary,
        int TotalPlayed,
        int ApCount,
        int AppCount,
        int FcCount,
        int FcpCount,
        int SsspCount,
        int SssCount);

    private ComputedB50 ComputeB50AndStats(MaiMaiPlayerScoreDataset dataset)
    {
        var nonUtage = dataset.Scores.Values
            .Where(s => s.Id <= 100000)
            .Select(s => NormalizeScore(s, _songDb.GetSongById(s.Id)))
            .ToList();

        List<SongScore> b35;
        List<SongScore> b15;
        List<SongScore> b35Bench;

        if (dataset.Scope == "b50_only" && (dataset.PublicOldScores is not null || dataset.PublicNewScores is not null))
        {
            b35 = (dataset.PublicOldScores ?? [])
                .Where(s => s.Id <= 100000)
                .Select(s => NormalizeScore(s, _songDb.GetSongById(s.Id)))
                .OrderByDescending(s => s.Rating)
                .ThenByDescending(s => s.Achievement)
                .ThenByDescending(s => s.Id)
                .Take(DivingFishDataFetcher.OldScoreLimit)
                .ToList();

            b15 = (dataset.PublicNewScores ?? [])
                .Where(s => s.Id <= 100000)
                .Select(s => NormalizeScore(s, _songDb.GetSongById(s.Id)))
                .OrderByDescending(s => s.Rating)
                .ThenByDescending(s => s.Achievement)
                .ThenByDescending(s => s.Id)
                .Take(DivingFishDataFetcher.NewScoreLimit)
                .ToList();

            b35Bench = [];
        }
        else
        {
            var oldAll = nonUtage
                .Where(s => !(_songDb.GetSongById(s.Id)?.Info.IsNew ?? false))
                .OrderByDescending(s => s.Rating)
                .ThenByDescending(s => s.Achievement)
                .ThenByDescending(s => s.Id)
                .ToList();

            var newAll = nonUtage
                .Where(s => _songDb.GetSongById(s.Id)?.Info.IsNew ?? false)
                .OrderByDescending(s => s.Rating)
                .ThenByDescending(s => s.Achievement)
                .ThenByDescending(s => s.Id)
                .ToList();

            b35 = oldAll.Take(DivingFishDataFetcher.OldScoreLimit).ToList();
            b35Bench = oldAll.Skip(DivingFishDataFetcher.OldScoreLimit).Take(8).ToList();
            b15 = newAll.Take(DivingFishDataFetcher.NewScoreLimit).ToList();
        }

        var oldSnapshots = b35.Select(s => MaiMaiB50Snapshot.ToSnapshotScore(s, _songDb, defaultIsNew: false)).ToList();
        var newSnapshots = b15.Select(s => MaiMaiB50Snapshot.ToSnapshotScore(s, _songDb, defaultIsNew: true)).ToList();
        var summary = MaiMaiB50Snapshot.ComputeSummary(oldSnapshots, newSnapshots);

        return new ComputedB50(
            B35: b35,
            B15: b15,
            B35Bench: b35Bench,
            B35Keys: b35.Select(s => (s.Id, s.LevelIdx)).ToHashSet(),
            B15Keys: b15.Select(s => (s.Id, s.LevelIdx)).ToHashSet(),
            Summary: summary,
            TotalPlayed: nonUtage.Count,
            ApCount: nonUtage.Count(s => PlateData.FcLevel(s.Fc) >= 3),
            AppCount: nonUtage.Count(s => PlateData.FcLevel(s.Fc) == 4),
            FcCount: nonUtage.Count(s => PlateData.FcLevel(s.Fc) >= 1),
            FcpCount: nonUtage.Count(s => PlateData.FcLevel(s.Fc) >= 2),
            SsspCount: nonUtage.Count(s => s.Achievement >= 100.5),
            SssCount: nonUtage.Count(s => s.Achievement >= 100.0));
    }

    private static JObject BuildSummaryJson(MaiMaiB50Summary s) => new()
    {
        ["totalRa"] = s.TotalRa,
        ["b35Sum"] = s.B35Sum,
        ["b15Sum"] = s.B15Sum,
        ["b35Count"] = s.B35Count,
        ["b15Count"] = s.B15Count,
        ["b35MinRa"] = s.B35MinRa,
        ["b35MaxRa"] = s.B35MaxRa,
        ["b15MinRa"] = s.B15MinRa,
        ["b15MaxRa"] = s.B15MaxRa,
        ["b35ApCount"] = s.B35ApCount,
        ["b15ApCount"] = s.B15ApCount,
        ["b35AvgDs"] = s.B35AvgDs,
        ["b15AvgDs"] = s.B15AvgDs
    };

    private static JObject BuildAccountStatsJson(ComputedB50 c) => new()
    {
        ["totalPlayed"] = c.TotalPlayed,
        ["apCount"] = c.ApCount,
        ["appCount"] = c.AppCount,
        ["fcCount"] = c.FcCount,
        ["fcpCount"] = c.FcpCount,
        ["ssspCount"] = c.SsspCount,
        ["sssCount"] = c.SssCount,
        ["b35Sum"] = c.Summary.B35Sum,
        ["b15Sum"] = c.Summary.B15Sum,
        ["totalRa"] = c.Summary.TotalRa,
        ["b35MinRa"] = c.Summary.B35MinRa,
        ["b15MinRa"] = c.Summary.B15MinRa
    };

    private JArray BuildRankedScoreArray(
        IReadOnlyList<SongScore> scores,
        int startRank,
        bool defaultIsNew,
        int? b35Floor,
        bool includeStats = false,
        RecommendationDifficultyCatalog? diffCatalog = null,
        DivingFishChartStatsCatalog? divingFishStats = null)
    {
        var arr = new JArray();
        for (var i = 0; i < scores.Count; i++)
        {
            var snap = MaiMaiB50Snapshot.ToSnapshotScore(scores[i], _songDb, defaultIsNew);
            var obj = new JObject
            {
                ["rank"] = startRank + i,
                ["songId"] = snap.SongId,
                ["title"] = snap.Title,
                ["type"] = snap.Type,
                ["levelIndex"] = snap.LevelIndex,
                ["diff"] = snap.Diff,
                ["ds"] = snap.Ds,
                ["ach"] = snap.Ach,
                ["ra"] = snap.Ra,
                ["fc"] = snap.Fc,
                ["fs"] = snap.Fs,
                ["dxScore"] = snap.DxScore,
                ["maxDxScore"] = snap.MaxDxScore
            };

            if (snap.Ach < 100.5)
            {
                var ssspRa = SongScore.Ra(100.5, snap.Ds, snap.Fc);
                var baseline = b35Floor ?? snap.Ra;
                obj["gapToSssp"] = Math.Round(100.5 - snap.Ach, 4);
                obj["potentialRaGainIfSssp"] = Math.Max(0, ssspRa - baseline);
            }

            if (b35Floor.HasValue)
            {
                obj["raBelowB35Floor"] = Math.Max(0, b35Floor.Value - snap.Ra);
            }

            if (includeStats)
            {
                AttachOptInStats(obj, snap.SongId, snap.LevelIndex, snap.Ds, diffCatalog, divingFishStats);
            }

            arr.Add(obj);
        }
        return arr;
    }

    private static void AttachOptInStats(
        JObject obj,
        long songId,
        int levelIdx,
        double ds,
        RecommendationDifficultyCatalog? diffCatalog,
        DivingFishChartStatsCatalog? divingFishStats)
    {
        var resolved = ResolveChartStats(songId, levelIdx, ds, diffCatalog, divingFishStats);
        if (resolved.FittedDs.HasValue) obj["fittedDs"] = Math.Round(resolved.FittedDs.Value, 3);
        if (resolved.DeltaDs.HasValue) obj["deltaDs"] = Math.Round(resolved.DeltaDs.Value, 3);
        if (resolved.BandPct.HasValue) obj["bandPct"] = Math.Round(resolved.BandPct.Value, 1);
        if (resolved.ScoreRank.HasValue && resolved.ScoreRankOf.HasValue)
            obj["scoreRankInDs"] = $"{resolved.ScoreRank.Value}/{resolved.ScoreRankOf.Value}";
        if (resolved.ApRatePct.HasValue) obj["ssspToApRatePct"] = Math.Round(resolved.ApRatePct.Value, 1);
        if (resolved.ApRank.HasValue && resolved.ApRankOf.HasValue)
            obj["apDifficultyRankInDs"] = $"{resolved.ApRank.Value}/{resolved.ApRankOf.Value}";
        if (!string.IsNullOrEmpty(resolved.StatsSource) &&
            (resolved.FittedDs.HasValue || resolved.BandPct.HasValue || resolved.ApRatePct.HasValue))
        {
            obj["statsSource"] = resolved.StatsSource;
        }
    }

    private readonly record struct ResolvedChartStats(
        double? FittedDs,
        double? DeltaDs,
        double? BandPct,
        int? ScoreRank,
        int? ScoreRankOf,
        double? ApRatePct,
        int? ApRank,
        int? ApRankOf,
        string? StatsSource);

    private static ResolvedChartStats ResolveChartStats(
        long songId,
        int levelIdx,
        double officialDs,
        RecommendationDifficultyCatalog? diffCatalog,
        DivingFishChartStatsCatalog? divingFishStats)
    {
        if (DivingFishChartStatsCatalog.TryResolveEffectiveFittedDs(
                songId, levelIdx, officialDs, diffCatalog, divingFishStats, out var effective))
        {
            var st = effective.StaticSummary;
            return new ResolvedChartStats(
                FittedDs: effective.FittedDifficulty,
                DeltaDs: effective.DeltaDs,
                BandPct: st?.BandPercentile,
                ScoreRank: st?.ScoreRank,
                ScoreRankOf: st?.ScoreRankOf,
                ApRatePct: st?.ApRatePct,
                ApRank: st?.ApRank,
                ApRankOf: st?.ApRankOf,
                StatsSource: effective.Source);
        }

        if (diffCatalog is not null && diffCatalog.TryGetSummary(songId, levelIdx, out var staticOnly))
        {
            return new ResolvedChartStats(
                FittedDs: staticOnly.FittedDifficulty,
                DeltaDs: staticOnly.PooledDelta,
                BandPct: staticOnly.BandPercentile,
                ScoreRank: staticOnly.ScoreRank,
                ScoreRankOf: staticOnly.ScoreRankOf,
                ApRatePct: staticOnly.ApRatePct,
                ApRank: staticOnly.ApRank,
                ApRankOf: staticOnly.ApRankOf,
                StatsSource: DivingFishChartStatsCatalog.StaticDifficultySource);
        }

        return default;
    }

    private sealed record EvaluatedChartScore(
        long SongId,
        string Title,
        string Type,
        int LevelIndex,
        string Diff,
        string Level,
        double Ds,
        string Version,
        bool IsNew,
        bool Played,
        double Ach,
        string Rank,
        int Ra,
        string Fc,
        string Fs,
        int DxScore,
        long MaxDxScore,
        double DxRatioPct,
        double? GapToSssp,
        int? PotentialB50GainIfSssp,
        int? TotalNotes = null,
        int? TotalBreak = null,
        int? TrueBreak = null,
        int? ExBreak = null,
        int? BreakSlide = null,
        double? TrueBreakRatioPct = null,
        double? FittedDs = null,
        double? DeltaDs = null,
        double? BandPct = null,
        int? ScoreRank = null,
        int? ScoreRankOf = null,
        double? ApRatePct = null,
        int? ApRank = null,
        int? ApRankOf = null,
        string? StatsSource = null);

    private EvaluatedChartScore CreateEvaluated(
        MaiMaiSong? song,
        int levelIdx,
        SongScore? score,
        ComputedB50 computed,
        Ma2ChartCatalog? chartCatalog,
        RecommendationDifficultyCatalog? diffCatalog,
        DivingFishChartStatsCatalog? divingFishStats = null,
        bool includeBreakDetail = false)
    {
        var songId = song?.Id ?? score!.Id;
        var title = song?.Title ?? score?.Title ?? $"ID:{songId}";
        var type = song?.Type ?? score?.Type ?? (songId >= 10000 && songId < 100000 ? "DX" : "SD");
        var ds = song is not null && levelIdx >= 0 && levelIdx < song.Constants.Count
            ? song.Constants[levelIdx]
            : (score?.Constant ?? 0.0);
        var level = song is not null && levelIdx >= 0 && levelIdx < song.Levels.Count
            ? song.Levels[levelIdx]
            : (score?.Level ?? "");
        var version = song?.Version ?? "";
        var isNew = song?.Info.IsNew ?? false;

        int? totalNotes = null;
        int? totalBreak = null;
        int? trueBreak = null;
        int? exBreak = null;
        int? breakSlide = null;
        double? trueBreakRatioPct = null;

        if (song is not null && MaiMaiChatTools.TryExtractChartNotes(song, levelIdx, out var noteStats))
        {
            totalNotes = (int)noteStats.Total;
            if (includeBreakDetail)
            {
                totalBreak = (int)noteStats.Break;
                if (MaiMaiChatTools.TryResolveBreakBreakdown(chartCatalog, song, levelIdx, noteStats, out var bb))
                {
                    totalBreak = bb.TotalBreak;
                    trueBreak = bb.TrueBreak;
                    exBreak = bb.ExBreak;
                    breakSlide = bb.BreakSlide;
                    trueBreakRatioPct = bb.TrueBreakRatioPct;
                }
            }
        }
        else if (includeBreakDetail &&
                 chartCatalog is { IsAvailable: true } &&
                 chartCatalog.TryGetFeature(songId, levelIdx, out var ma2Feat) &&
                 ma2Feat.TotalBreakCount > 0)
        {
            totalBreak = ma2Feat.TotalBreakCount;
            trueBreak = ma2Feat.TrueBreakCount;
            exBreak = ma2Feat.ExBreakCount;
            breakSlide = ma2Feat.BreakSlideCount;
            trueBreakRatioPct = Math.Round(100.0 * ma2Feat.TrueBreakCount / ma2Feat.TotalBreakCount, 1);
        }

        var stats = ResolveChartStats(songId, levelIdx, ds, diffCatalog, divingFishStats);

        var maxDx = score is { MaxDx: > 0 }
            ? score.MaxDx
            : (totalNotes.HasValue ? totalNotes.Value * 3L : 0L);

        if (score is null)
        {
            return new EvaluatedChartScore(
                SongId: songId,
                Title: title,
                Type: type,
                LevelIndex: levelIdx,
                Diff: MaiMaiB50Snapshot.FormatDiffName(levelIdx),
                Level: level,
                Ds: ds,
                Version: version,
                IsNew: isNew,
                Played: false,
                Ach: 0,
                Rank: "",
                Ra: 0,
                Fc: "",
                Fs: "",
                DxScore: 0,
                MaxDxScore: maxDx,
                DxRatioPct: 0,
                GapToSssp: null,
                PotentialB50GainIfSssp: null,
                TotalNotes: totalNotes,
                TotalBreak: totalBreak,
                TrueBreak: trueBreak,
                ExBreak: exBreak,
                BreakSlide: breakSlide,
                TrueBreakRatioPct: trueBreakRatioPct,
                FittedDs: stats.FittedDs,
                DeltaDs: stats.DeltaDs,
                BandPct: stats.BandPct,
                ScoreRank: stats.ScoreRank,
                ScoreRankOf: stats.ScoreRankOf,
                ApRatePct: stats.ApRatePct,
                ApRank: stats.ApRank,
                ApRankOf: stats.ApRankOf,
                StatsSource: stats.StatsSource);
        }

        var ach = Math.Round(score.Achievement, 4);
        var ra = score.Rating;
        var dxRatio = maxDx > 0 ? Math.Round(100.0 * score.DxScore / maxDx, 2) : 0.0;

        double? gapToSssp = null;
        int? potGain = null;
        if (ach < 100.5)
        {
            gapToSssp = Math.Round(100.5 - ach, 4);
            var ssspRa = SongScore.Ra(100.5, ds, score.Fc);
            int baseline;
            if (isNew)
            {
                baseline = computed.B15Keys.Contains((songId, levelIdx))
                    ? ra
                    : (computed.B15.Count < DivingFishDataFetcher.NewScoreLimit ? 0 : computed.Summary.B15MinRa);
            }
            else
            {
                baseline = computed.B35Keys.Contains((songId, levelIdx))
                    ? ra
                    : (computed.B35.Count < DivingFishDataFetcher.OldScoreLimit ? 0 : computed.Summary.B35MinRa);
            }
            potGain = Math.Max(0, ssspRa - baseline);
        }

        return new EvaluatedChartScore(
            SongId: songId,
            Title: title,
            Type: type,
            LevelIndex: levelIdx,
            Diff: MaiMaiB50Snapshot.FormatDiffName(levelIdx),
            Level: level,
            Ds: ds,
            Version: version,
            IsNew: isNew,
            Played: true,
            Ach: ach,
            Rank: score.Rank,
            Ra: ra,
            Fc: score.Fc ?? "",
            Fs: score.Fs ?? "",
            DxScore: score.DxScore,
            MaxDxScore: maxDx,
            DxRatioPct: dxRatio,
            GapToSssp: gapToSssp,
            PotentialB50GainIfSssp: potGain,
            TotalNotes: totalNotes,
            TotalBreak: totalBreak,
            TrueBreak: trueBreak,
            ExBreak: exBreak,
            BreakSlide: breakSlide,
            TrueBreakRatioPct: trueBreakRatioPct,
            FittedDs: stats.FittedDs,
            DeltaDs: stats.DeltaDs,
            BandPct: stats.BandPct,
            ScoreRank: stats.ScoreRank,
            ScoreRankOf: stats.ScoreRankOf,
            ApRatePct: stats.ApRatePct,
            ApRank: stats.ApRank,
            ApRankOf: stats.ApRankOf,
            StatsSource: stats.StatsSource);
    }

    private static JObject ToItemJson(EvaluatedChartScore x, bool includeStats, bool includeBreakDetail)
    {
        var obj = new JObject
        {
            ["songId"] = x.SongId,
            ["title"] = x.Title,
            ["type"] = x.Type,
            ["levelIndex"] = x.LevelIndex,
            ["diff"] = x.Diff,
            ["level"] = x.Level,
            ["ds"] = x.Ds,
            ["version"] = x.Version,
            ["isNew"] = x.IsNew,
            ["played"] = x.Played
        };

        if (x.Played)
        {
            obj["ach"] = x.Ach;
            obj["rank"] = x.Rank;
            obj["ra"] = x.Ra;
            obj["fc"] = x.Fc;
            obj["fs"] = x.Fs;
            obj["dxScore"] = x.DxScore;
            obj["maxDxScore"] = x.MaxDxScore;
            obj["dxRatioPct"] = x.DxRatioPct;

            if (x.GapToSssp.HasValue) obj["gapToSssp"] = x.GapToSssp.Value;
            if (x.PotentialB50GainIfSssp.HasValue) obj["potentialB50GainIfSssp"] = x.PotentialB50GainIfSssp.Value;
        }

        if (x.TotalNotes is > 0) obj["totalNotes"] = x.TotalNotes.Value;

        if (includeBreakDetail)
        {
            if (x.TotalBreak is > 0) obj["totalBreak"] = x.TotalBreak.Value;
            if (x.TrueBreak.HasValue)
            {
                obj["trueBreak"] = x.TrueBreak.Value;
                obj["exBreak"] = x.ExBreak ?? 0;
                obj["breakSlide"] = x.BreakSlide ?? 0;
                if (x.TrueBreakRatioPct.HasValue) obj["trueBreakRatioPct"] = x.TrueBreakRatioPct.Value;
            }
        }

        if (includeStats)
        {
            if (x.FittedDs.HasValue) obj["fittedDs"] = Math.Round(x.FittedDs.Value, 3);
            if (x.DeltaDs.HasValue) obj["deltaDs"] = Math.Round(x.DeltaDs.Value, 3);
            if (x.BandPct.HasValue) obj["bandPct"] = Math.Round(x.BandPct.Value, 1);
            if (x.ScoreRank.HasValue && x.ScoreRankOf.HasValue)
                obj["scoreRankInDs"] = $"{x.ScoreRank.Value}/{x.ScoreRankOf.Value}";
            if (x.ApRatePct.HasValue) obj["ssspToApRatePct"] = Math.Round(x.ApRatePct.Value, 1);
            if (x.ApRank.HasValue && x.ApRankOf.HasValue)
                obj["apDifficultyRankInDs"] = $"{x.ApRank.Value}/{x.ApRankOf.Value}";
            if (!string.IsNullOrEmpty(x.StatsSource) &&
                (x.FittedDs.HasValue || x.BandPct.HasValue || x.ApRatePct.HasValue))
            {
                obj["statsSource"] = x.StatsSource;
            }
        }

        return obj;
    }

    private List<EvaluatedChartScore> CollectFilteredPlayedScores(
        MaiMaiPlayerScoreDataset dataset,
        ComputedB50 computed,
        double? minDs,
        double? maxDs,
        int? levelIndex,
        string? version,
        RecommendationDifficultyCatalog diffCatalog,
        DivingFishChartStatsCatalog divingFishStats)
    {
        var list = new List<EvaluatedChartScore>();
        foreach (var rawScore in dataset.Scores.Values)
        {
            if (rawScore.Id > 100000) continue;
            var song = _songDb.GetSongById(rawScore.Id);
            var score = NormalizeScore(rawScore, song);
            var idx = score.LevelIdx;
            var ds = score.Constant;

            if (levelIndex.HasValue && idx != levelIndex.Value) continue;
            if (minDs.HasValue && ds < minDs.Value - 0.001) continue;
            if (maxDs.HasValue && ds > maxDs.Value + 0.001) continue;
            if (!string.IsNullOrWhiteSpace(version) && (song is null || !MatchesVersionFilter(song.Version, version))) continue;

            list.Add(CreateEvaluated(song, idx, score, computed, chartCatalog: null, diffCatalog, divingFishStats, includeBreakDetail: false));
        }
        return list;
    }

    private static JObject BuildBandSummaryJson(
        IReadOnlyList<EvaluatedChartScore> candidates,
        bool includeRepresentativeCharts,
        bool includeStatsInRepresentative)
    {
        var played = candidates.Where(c => c.Played).ToList();

        var totalSssp = 0;
        var totalSss = 0;
        var totalNearSss = 0;
        var totalSsBand = 0;
        var totalCasual = 0;
        var totalAp = 0;
        var totalFc = 0;

        var diffBuckets = new Dictionary<int, (int Played, int Sssp, int Sss, int NearSss, int SsBand, int Casual)>();

        foreach (var c in played)
        {
            var isSssp = c.Ach >= 100.5 - 1e-9;
            var isSss = !isSssp && c.Ach >= 100.0 - 1e-9;
            var isNearSss = !isSssp && !isSss && c.Ach >= 99.5 - 1e-9;
            var isSsBand = !isSssp && !isSss && !isNearSss && c.Ach >= 99.0 - 1e-9;
            var isCasual = c.Ach < 99.0 - 1e-9;

            if (isSssp) totalSssp++;
            else if (isSss) totalSss++;
            else if (isNearSss) totalNearSss++;
            else if (isSsBand) totalSsBand++;
            else totalCasual++;

            var fcLv = PlateData.FcLevel(c.Fc);
            if (fcLv >= 3) totalAp++;
            if (fcLv >= 1) totalFc++;

            diffBuckets.TryGetValue(c.LevelIndex, out var cur);
            diffBuckets[c.LevelIndex] = (
                cur.Played + 1,
                cur.Sssp + (isSssp ? 1 : 0),
                cur.Sss + (isSss ? 1 : 0),
                cur.NearSss + (isNearSss ? 1 : 0),
                cur.SsBand + (isSsBand ? 1 : 0),
                cur.Casual + (isCasual ? 1 : 0));
        }

        var byDifficulty = new JObject();
        foreach (var levelIdx in new[] { 2, 3, 4, 0, 1 })
        {
            if (!diffBuckets.TryGetValue(levelIdx, out var b) || b.Played <= 0) continue;
            byDifficulty[DifficultyBucketKey(levelIdx)] = new JObject
            {
                ["played"] = b.Played,
                ["sssp"] = b.Sssp,
                ["sss"] = b.Sss,
                ["nearSss"] = b.NearSss,
                ["ssBand"] = b.SsBand,
                ["casualBelow99"] = b.Casual
            };
        }

        var byTier = new JObject
        {
            ["sssp"] = totalSssp,
            ["sss"] = totalSss,
            ["nearSss"] = totalNearSss,
            ["ssBand"] = totalSsBand,
            ["casualBelow99"] = totalCasual,
            ["ap"] = totalAp,
            ["fc"] = totalFc
        };

        var nearSssExamples = new JArray(
            played
                .Where(c => c.Ach >= 99.5 - 1e-9 && c.Ach < 100.0 - 1e-9)
                .OrderByDescending(c => c.Ach)
                .ThenByDescending(ComputeSilentEffectiveDifficulty)
                .ThenByDescending(c => c.Ds)
                .ThenBy(c => c.SongId)
                .Take(5)
                .Select(c => new JObject
                {
                    ["title"] = c.Title,
                    ["type"] = c.Type,
                    ["diff"] = c.Diff,
                    ["ds"] = c.Ds,
                    ["ach"] = c.Ach
                }));

        var summary = new JObject
        {
            ["totalPlayed"] = played.Count,
            ["byDifficulty"] = byDifficulty,
            ["byTier"] = byTier,
            ["nearSssExamples"] = nearSssExamples
        };

        if (includeRepresentativeCharts)
        {
            summary["representativeCharts"] = BuildRepresentativeChartsJson(played, includeStatsInRepresentative);
        }

        return summary;
    }

    private static JArray BuildRepresentativeChartsJson(
        IReadOnlyList<EvaluatedChartScore> played,
        bool includeStats)
    {
        if (played.Count == 0) return [];

        // Prefer legitimate clears (>= 99.0%) so low-score throwaway sightreads never crowd out real achievements.
        var qualityPool = played.Where(c => c.Ach >= 99.0 - 1e-9).ToList();
        var pool = qualityPool.Count > 0 ? qualityPool : played;

        var selected = pool
            .OrderByDescending(ComputeSilentRepresentativeScore)
            .ThenByDescending(ComputeSilentEffectiveDifficulty)
            .ThenByDescending(c => c.Ach)
            .ThenBy(c => c.SongId)
            .Take(6)
            .ToList();

        var arr = new JArray();
        foreach (var c in selected)
        {
            var obj = new JObject
            {
                ["songId"] = c.SongId,
                ["title"] = c.Title,
                ["type"] = c.Type,
                ["diff"] = c.Diff,
                ["ds"] = c.Ds,
                ["ach"] = c.Ach,
                ["rank"] = c.Rank,
                ["fc"] = c.Fc,
                ["fs"] = c.Fs
            };

            if (includeStats)
            {
                if (c.FittedDs.HasValue) obj["fittedDs"] = Math.Round(c.FittedDs.Value, 3);
                if (c.DeltaDs.HasValue) obj["deltaDs"] = Math.Round(c.DeltaDs.Value, 3);
                if (!string.IsNullOrEmpty(c.StatsSource) && c.FittedDs.HasValue)
                    obj["statsSource"] = c.StatsSource;
            }

            arr.Add(obj);
        }
        return arr;
    }

    private static double ComputeSilentEffectiveDifficulty(EvaluatedChartScore c)
    {
        if (c.FittedDs is { } fitted && double.IsFinite(fitted) && fitted > 0)
        {
            return fitted;
        }

        if (c.BandPct is { } bandPct && double.IsFinite(bandPct))
        {
            // Map 0..100 within-band percentile around official DS (-0.45..+0.45) when fitted_ds is unavailable.
            return c.Ds + ((bandPct - 50.0) / 50.0) * 0.45;
        }

        return c.Ds;
    }

    private static double ComputeSilentRepresentativeScore(EvaluatedChartScore c)
    {
        var effectiveDs = ComputeSilentEffectiveDifficulty(c);
        var ach = c.Ach;

        double achAdjustment;
        if (ach >= 100.5)
        {
            achAdjustment = 0.25 + Math.Min(0.25, (ach - 100.5) * 0.5);
        }
        else if (ach >= 100.0)
        {
            achAdjustment = (ach - 100.0) * 0.5;
        }
        else if (ach >= 99.5)
        {
            achAdjustment = -0.50 + (ach - 99.5) * 1.0;
        }
        else if (ach >= 99.0)
        {
            achAdjustment = -1.20 + (ach - 99.0) * 1.4;
        }
        else if (ach >= 97.0)
        {
            achAdjustment = -2.60 + (ach - 97.0) * 0.7;
        }
        else
        {
            achAdjustment = -2.60 - (97.0 - ach) * 0.4;
        }

        var fcLv = PlateData.FcLevel(c.Fc);
        var badgeBonus = fcLv switch
        {
            4 => 0.18,
            3 => 0.12,
            2 => 0.04,
            1 => 0.02,
            _ => 0.0
        };

        var apDifficultyBonus = fcLv >= 3 && c.ApRatePct is { } apRate && apRate < 25.0
            ? Math.Clamp((25.0 - apRate) * 0.008, 0.0, 0.20)
            : 0.0;

        return effectiveDs + achAdjustment + badgeBonus + apDifficultyBonus;
    }

    private static string DifficultyBucketKey(int levelIdx) => levelIdx switch
    {
        0 => "basic",
        1 => "advanced",
        2 => "expert",
        3 => "master",
        4 => "remaster",
        _ => $"lv{levelIdx}"
    };

    private static JObject BuildComparisonPlayerJson(
        MaiMaiPlayerScoreDataset dataset,
        MaiMaiPlayerTarget target,
        ComputedB50 computed,
        IReadOnlyList<EvaluatedChartScore> filteredPlayed,
        string fallbackLabel,
        bool includeStats)
    {
        var obj = new JObject
        {
            ["nickname"] = SanitizeNickname(dataset.Nickname, target, fallbackLabel),
            ["targetResolved"] = target.ResolvedKind,
            ["scope"] = dataset.Scope,
            ["source"] = dataset.Source,
            ["b50Rating"] = new JObject
            {
                ["total"] = computed.Summary.TotalRa,
                ["b35"] = computed.Summary.B35Sum,
                ["b15"] = computed.Summary.B15Sum
            },
            ["bandSummary"] = BuildBandSummaryJson(filteredPlayed, includeRepresentativeCharts: false, includeStatsInRepresentative: false),
            ["representativeCharts"] = BuildRepresentativeChartsJson(filteredPlayed, includeStats)
        };

        if (!string.IsNullOrWhiteSpace(dataset.PrivacyNote))
        {
            obj["privacyNote"] = dataset.PrivacyNote;
        }

        return obj;
    }

    private sealed record SharedMatchup(
        EvaluatedChartScore ChartA,
        EvaluatedChartScore ChartB,
        double SignedGapPct,
        double AbsGapPct,
        double EffectiveDs);

    private static JObject BuildHeadToHeadJson(
        IReadOnlyList<EvaluatedChartScore> filteredA,
        IReadOnlyList<EvaluatedChartScore> filteredB,
        bool includeStats)
    {
        var mapB = new Dictionary<(long SongId, int LevelIdx), EvaluatedChartScore>(filteredB.Count);
        foreach (var b in filteredB)
        {
            var key = (b.SongId, b.LevelIndex);
            if (!mapB.TryGetValue(key, out var existing) || b.Ach > existing.Ach)
            {
                mapB[key] = b;
            }
        }

        var shared = new List<SharedMatchup>();
        var aWins = 0;
        var bWins = 0;
        var draws = 0;

        foreach (var a in filteredA)
        {
            if (!mapB.TryGetValue((a.SongId, a.LevelIndex), out var b)) continue;
            var signedGap = Math.Round(a.Ach - b.Ach, 4);
            var absGap = Math.Abs(signedGap);
            if (signedGap > 1e-6) aWins++;
            else if (signedGap < -1e-6) bWins++;
            else draws++;

            shared.Add(new SharedMatchup(
                ChartA: a,
                ChartB: b,
                SignedGapPct: signedGap,
                AbsGapPct: absGap,
                EffectiveDs: ComputeSilentEffectiveDifficulty(a)));
        }

        double ComputeWinPriority(SharedMatchup m, double winnerAch, double loserAch)
        {
            var tierDelta = (winnerAch >= 100.5 && loserAch < 100.5 ? 0.6 : 0.0) +
                            (winnerAch >= 100.0 && loserAch < 100.0 ? 0.4 : 0.0);
            var meaningfulDelta = Math.Min(m.AbsGapPct, 2.5) + tierDelta;
            if (loserAch < 97.0) meaningfulDelta *= 0.45;
            return (m.EffectiveDs - 10.0) * 1.15 + meaningfulDelta;
        }

        JObject ToMatchupJson(SharedMatchup m, bool includeWinner)
        {
            var item = new JObject
            {
                ["title"] = m.ChartA.Title,
                ["type"] = m.ChartA.Type,
                ["diff"] = m.ChartA.Diff,
                ["ds"] = m.ChartA.Ds,
                ["playerAAch"] = m.ChartA.Ach,
                ["playerBAch"] = m.ChartB.Ach,
                ["gapPct"] = Math.Round(m.AbsGapPct, 4)
            };

            if (includeWinner)
            {
                item["winner"] = m.SignedGapPct > 1e-6 ? "A" : (m.SignedGapPct < -1e-6 ? "B" : "draw");
            }

            if (includeStats)
            {
                if (m.ChartA.FittedDs.HasValue) item["fittedDs"] = Math.Round(m.ChartA.FittedDs.Value, 3);
                if (m.ChartA.DeltaDs.HasValue) item["deltaDs"] = Math.Round(m.ChartA.DeltaDs.Value, 3);
            }

            return item;
        }

        var playerABiggestWins = shared
            .Where(m => m.SignedGapPct > 1e-6)
            .OrderByDescending(m => ComputeWinPriority(m, m.ChartA.Ach, m.ChartB.Ach))
            .ThenByDescending(m => m.AbsGapPct)
            .ThenBy(m => m.ChartA.SongId)
            .Take(4)
            .Select(m => ToMatchupJson(m, includeWinner: false));

        var playerBBiggestWins = shared
            .Where(m => m.SignedGapPct < -1e-6)
            .OrderByDescending(m => ComputeWinPriority(m, m.ChartB.Ach, m.ChartA.Ach))
            .ThenByDescending(m => m.AbsGapPct)
            .ThenBy(m => m.ChartA.SongId)
            .Take(4)
            .Select(m => ToMatchupJson(m, includeWinner: false));

        var highQualityShared = shared.Where(m => m.ChartA.Ach >= 99.0 - 1e-9 && m.ChartB.Ach >= 99.0 - 1e-9).ToList();
        var closePool = highQualityShared.Count > 0 ? highQualityShared : shared;
        var closestMatchups = closePool
            .OrderBy(m => m.AbsGapPct)
            .ThenByDescending(m => m.EffectiveDs)
            .ThenByDescending(m => Math.Max(m.ChartA.Ach, m.ChartB.Ach))
            .ThenBy(m => m.ChartA.SongId)
            .Take(3)
            .Select(m => ToMatchupJson(m, includeWinner: true));

        var h2h = new JObject
        {
            ["sharedCount"] = shared.Count,
            ["playerAWins"] = aWins,
            ["playerBWins"] = bWins,
            ["draws"] = draws
        };

        if (shared.Count > 0)
        {
            h2h["avgGapPct"] = Math.Round(shared.Average(m => m.SignedGapPct), 4);
        }

        h2h["playerABiggestWins"] = new JArray(playerABiggestWins);
        h2h["playerBBiggestWins"] = new JArray(playerBBiggestWins);
        h2h["closestMatchups"] = new JArray(closestMatchups);

        return h2h;
    }

    private static bool MatchesScoreFilters(
        SongScore? score,
        double? minAch,
        double? maxAch,
        string? fcFilter,
        string? fsFilter,
        string effectiveSort,
        bool includeUnplayed)
    {
        if (score is null)
        {
            return includeUnplayed && effectiveSort is not ("close_to_sssp" or "close_to_sss" or "close_to_ap");
        }

        if (minAch.HasValue && score.Achievement < minAch.Value - 1e-6) return false;
        if (maxAch.HasValue && score.Achievement > maxAch.Value + 1e-6) return false;

        // close_to_* auto-boundaries when caller did not explicitly override max_ach
        if (effectiveSort == "close_to_sssp" && !maxAch.HasValue && score.Achievement >= 100.5 - 1e-9) return false;
        if (effectiveSort == "close_to_sss" && !maxAch.HasValue && score.Achievement >= 100.0 - 1e-9) return false;
        if (effectiveSort == "close_to_ap" && PlateData.FcLevel(score.Fc) >= 3) return false;

        if (!string.IsNullOrEmpty(fcFilter))
        {
            var fcLv = PlateData.FcLevel(score.Fc);
            var fcOk = fcFilter switch
            {
                "ap"            => fcLv >= 3,
                "app" or "ap+"  => fcLv == 4,
                "fc"            => fcLv >= 1,
                "fcp" or "fc+"  => fcLv >= 2,
                "none"          => fcLv == 0,
                _               => true
            };
            if (!fcOk) return false;
        }

        if (!string.IsNullOrEmpty(fsFilter))
        {
            var fsLv = PlateData.FsLevel(score.Fs);
            var fsOk = fsFilter switch
            {
                "fdx" or "fsd"                         => fsLv >= 4,
                "fdxp" or "fdx+" or "fsdp" or "fsd+"   => fsLv >= 5,
                "fs"                                   => fsLv >= 2,
                "fsp" or "fs+"                         => fsLv >= 3,
                "sync"                                 => fsLv >= 1,
                "none"                                 => fsLv == 0,
                _                                      => true
            };
            if (!fsOk) return false;
        }

        return true;
    }

    private static IEnumerable<EvaluatedChartScore> ApplySort(
        List<EvaluatedChartScore> items,
        string sortBy,
        bool defaultUnplayedLast)
    {
        return sortBy switch
        {
            "close_to_sssp" => items
                .OrderByDescending(x => x.Played)
                .ThenByDescending(x => x.Ach)
                .ThenByDescending(x => x.Ds)
                .ThenByDescending(x => x.Ra),

            "close_to_sss" => items
                .OrderByDescending(x => x.Played)
                .ThenByDescending(x => x.Ach)
                .ThenByDescending(x => x.Ds)
                .ThenByDescending(x => x.Ra),

            "close_to_ap" => items
                .OrderByDescending(x => x.Played)
                .ThenByDescending(x => x.Ach)
                .ThenByDescending(x => x.Ds),

            "ach_desc" => items
                .OrderByDescending(x => x.Played)
                .ThenByDescending(x => x.Ach)
                .ThenByDescending(x => x.Ds),

            "ach_asc" => defaultUnplayedLast
                ? items.OrderByDescending(x => x.Played).ThenBy(x => x.Ach).ThenByDescending(x => x.Ds)
                : items.OrderBy(x => x.Played).ThenBy(x => x.Ach).ThenByDescending(x => x.Ds),

            "ds_desc" => items
                .OrderByDescending(x => x.Ds)
                .ThenByDescending(x => x.Played)
                .ThenByDescending(x => x.Ach)
                .ThenBy(x => x.SongId),

            "ds_asc" => items
                .OrderBy(x => x.Ds)
                .ThenByDescending(x => x.Played)
                .ThenByDescending(x => x.Ach)
                .ThenBy(x => x.SongId),

            "dx_ratio_desc" => items
                .OrderByDescending(x => x.Played)
                .ThenByDescending(x => x.DxRatioPct)
                .ThenByDescending(x => x.Ds),

            "true_break_desc" => items
                .Where(x => x.TrueBreak.HasValue)
                .OrderByDescending(x => x.TrueBreak!.Value)
                .ThenByDescending(x => x.Ds)
                .ThenByDescending(x => x.Ach),

            "true_break_asc" => items
                .Where(x => x.TrueBreak.HasValue && x.TotalBreak > 0)
                .OrderBy(x => x.TrueBreak!.Value)
                .ThenByDescending(x => x.Ds)
                .ThenByDescending(x => x.Ach),

            "break_desc" => items
                .Where(x => x.TotalBreak > 0)
                .OrderByDescending(x => x.TotalBreak!.Value)
                .ThenByDescending(x => x.TrueBreak ?? -1)
                .ThenByDescending(x => x.Ds),

            "break_asc" => items
                .Where(x => x.TotalBreak > 0)
                .OrderBy(x => x.TotalBreak!.Value)
                .ThenByDescending(x => x.Ds),

            "ex_break_desc" => items
                .Where(x => x.ExBreak > 0)
                .OrderByDescending(x => x.ExBreak!.Value)
                .ThenByDescending(x => x.TotalBreak ?? 0)
                .ThenByDescending(x => x.Ds),

            "total_notes_desc" => items
                .Where(x => x.TotalNotes > 0)
                .OrderByDescending(x => x.TotalNotes!.Value)
                .ThenByDescending(x => x.Ds),

            "fitted_ds_desc" => items
                .Where(x => x.FittedDs.HasValue)
                .OrderByDescending(x => x.FittedDs!.Value)
                .ThenByDescending(x => x.Ds),

            "fitted_ds_asc" => items
                .Where(x => x.FittedDs.HasValue)
                .OrderBy(x => x.FittedDs!.Value)
                .ThenBy(x => x.Ds),

            "ap_hardest" => items
                .Where(x => x.ApRatePct.HasValue)
                .OrderBy(x => x.ApRatePct!.Value)
                .ThenByDescending(x => x.Ds),

            _ => items // ra_desc
                .OrderByDescending(x => x.Played)
                .ThenByDescending(x => x.Ra)
                .ThenByDescending(x => x.Ach)
                .ThenByDescending(x => x.Ds)
        };
    }

    private List<(MaiMaiSong Song, int LevelIdx)> ResolveQueryCharts(string query, out int? inferredDiff)
    {
        inferredDiff = null;
        var exact = _songDb.SearchSongExact(query.AsMemory());
        var broad = _songDb.SearchSong(query.AsMemory());
        var songs = exact.Concat(broad).DistinctBy(s => s.Id).ToList();

        if (songs.Count == 0 && PlateData.TryStripDifficultyAffix(query.AsMemory(), out var diffIdx, out var rest))
        {
            var restStr = rest.ToString().Trim();
            if (!string.IsNullOrEmpty(restStr))
            {
                var restExact = _songDb.SearchSongExact(restStr.AsMemory());
                var restBroad = _songDb.SearchSong(restStr.AsMemory());
                var stripped = restExact.Concat(restBroad).DistinctBy(s => s.Id).ToList();
                if (stripped.Count > 0)
                {
                    inferredDiff = diffIdx;
                    songs = stripped;
                }
            }
        }

        if (songs.Count > 0)
        {
            var charts = new List<(MaiMaiSong, int)>();
            foreach (var song in songs)
            {
                for (var i = 0; i < song.Constants.Count; i++)
                {
                    charts.Add((song, i));
                }
            }
            return charts;
        }

        // Fall back to charter matching (supports charter aliases & identity unification)
        var aliasMatch = PlateData.CharterAliasMap
            .FirstOrDefault(kv => kv.Key.Equals(query, StringComparison.OrdinalIgnoreCase));
        var aliasNames = aliasMatch.Key is not null ? aliasMatch.Value : null;
        var aliasExclude = aliasMatch.Key is not null
            ? PlateData.CharterAliasExclude.GetValueOrDefault(aliasMatch.Key, [])
            : [];

        var byCharter = new List<(MaiMaiSong, int)>();
        foreach (var song in _songDb.SongList)
        {
            if (song.Id > 100000) continue;
            for (var i = 0; i < song.Charters.Count && i < song.Constants.Count; i++)
            {
                var matched = aliasNames is not null
                    ? PlateData.MatchCharter(song.Charters[i], aliasNames, aliasExclude)
                    : PlateData.MatchCharter(song.Charters[i], query);
                if (matched)
                {
                    byCharter.Add((song, i));
                }
            }
        }
        return byCharter;
    }

    private static bool IsThresholdReached(
        PlateData.Threshold threshold,
        SongScore? score,
        MaiMaiSong song,
        int levelIdx)
    {
        if (score is null) return false;
        if (threshold.Dim == PlateData.Dimension.DxScore)
        {
            var maxDx = levelIdx < song.Charts.Count ? song.Charts[levelIdx].Notes.Sum() * 3 : 0;
            return PlateData.DxScoreStar(score.DxScore, maxDx) >= threshold.Level;
        }
        return PlateData.LevelOf(threshold.Dim, score) >= threshold.Level;
    }

    private SongScore NormalizeScore(SongScore score, MaiMaiSong? song) => NormalizeScoreStatic(score, song);

    private static SongScore NormalizeScoreStatic(SongScore score, MaiMaiSong? song)
    {
        if (song is null) return score;

        var needsConstant = score.Constant <= 0 && score.LevelIdx >= 0 && score.LevelIdx < song.Constants.Count;
        var needsMaxDx = score.MaxDx <= 0 && score.LevelIdx >= 0 && score.LevelIdx < song.Charts.Count;
        var needsTitle = string.IsNullOrWhiteSpace(score.Title);
        var needsType = string.IsNullOrWhiteSpace(score.Type);
        var needsLevel = string.IsNullOrWhiteSpace(score.Level) && score.LevelIdx >= 0 && score.LevelIdx < song.Levels.Count;

        if (!needsConstant && !needsMaxDx && !needsTitle && !needsType && !needsLevel)
        {
            return score;
        }

        return new SongScore
        {
            Id = score.Id,
            Title = needsTitle ? song.Title : score.Title,
            Type = needsType ? song.Type : score.Type,
            LevelIdx = score.LevelIdx,
            Level = needsLevel ? song.Levels[score.LevelIdx] : score.Level,
            Constant = needsConstant ? song.Constants[score.LevelIdx] : score.Constant,
            Achievement = score.Achievement,
            DxScore = score.DxScore,
            MaxDx = needsMaxDx ? song.Charts[score.LevelIdx].Notes.Sum() * 3 : score.MaxDx,
            Fc = score.Fc ?? "",
            Fs = score.Fs ?? ""
        };
    }

    private static bool IsApBonusEnabled() => SongScore.IsApRatingBonusEnabled;

    private static bool MatchesVersionFilter(string songVersion, string? versionFilter)
    {
        if (string.IsNullOrWhiteSpace(versionFilter)) return true;

        var key = versionFilter.Trim();
        if (VersionLookup.TryGetValue(key, out var mappedVersions))
        {
            return mappedVersions.Contains(songVersion, StringComparer.OrdinalIgnoreCase);
        }

        return songVersion.Contains(key, StringComparison.OrdinalIgnoreCase);
    }

    private static IReadOnlyDictionary<string, string[]> BuildVersionLookup()
    {
        var map = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase);
        foreach (var (plateChar, versions) in PlateData.PlateVersionMap)
        {
            map[plateChar] = versions;
        }

        void AddAliases(string[] targetVersions, params string[] aliases)
        {
            foreach (var alias in aliases) map[alias] = targetVersions;
        }

        AddAliases([..PlateData.PlateVersionMap["彩"], "舞萌DX 2026"], "prism plus", "prism+", "dx2026", "2026", "舞萌DX 2026", "舞萌2026");
        AddAliases([..PlateData.PlateVersionMap["镜"], "舞萌DX 2025"], "prism", "buddies plus", "buddies+", "dx2025", "2025", "舞萌DX 2025", "舞萌2025");
        AddAliases([..PlateData.PlateVersionMap["宴"], "舞萌DX 2024"], "buddies", "dx2024", "2024", "舞萌DX 2024", "舞萌2024");
        AddAliases([..PlateData.PlateVersionMap["祝"], "舞萌DX 2023"], "festival plus", "festival+", "festival", "dx2023", "2023", "舞萌DX 2023", "舞萌2023");
        AddAliases([..PlateData.PlateVersionMap["星"], "舞萌DX 2022"], "universe plus", "universe+", "universe", "dx2022", "2022", "舞萌DX 2022", "舞萌2022");
        AddAliases([..PlateData.PlateVersionMap["煌"], "舞萌DX 2021"], "splash plus", "splash+", "splash", "dx2021", "2021", "舞萌DX 2021", "舞萌2021");
        AddAliases([..PlateData.PlateVersionMap["华"], "舞萌DX"], "dx", "舞萌DX");
        AddAliases([..PlateData.PlateVersionMap["丸"], "舞萌DX 2027"], "circle", "circle plus", "circle+", "dx2027", "2027", "舞萌DX 2027", "舞萌2027");
        AddAliases([..PlateData.PlateVersionMap["辉"]], "finale");
        return map;
    }
}
