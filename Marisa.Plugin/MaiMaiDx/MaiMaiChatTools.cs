using System.Globalization;
using Marisa.Plugin.Shared.MaiMaiDx;
using Marisa.Plugin.Shared.Util;
using Marisa.Plugin.Shared.Util.SongDb;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using NLog;

namespace Marisa.Plugin.MaiMaiDx;

public sealed record MaiMaiSongTitleEntry(
    [property: JsonProperty("id")] long Id,
    [property: JsonProperty("name")] string Name,
    [property: JsonProperty("rare")] string? Rare,
    [property: JsonProperty("text")] string? Text,
    [property: JsonProperty("diffIdx")] int? DiffIdx);

public sealed record MaiMaiDanCourseSongEntry(
    [property: JsonProperty("id")] long Id,
    [property: JsonProperty("title")] string Title,
    [property: JsonProperty("diffIdx")] int DiffIdx,
    [property: JsonProperty("level")] string? Level,
    [property: JsonProperty("constant")] double? Constant,
    [property: JsonProperty("charter")] string? Charter,
    [property: JsonProperty("artist")] string? Artist,
    [property: JsonProperty("bpm")] int? Bpm,
    [property: JsonProperty("inDb")] bool InDb);

public sealed record MaiMaiDanCourseEntry(
    [property: JsonProperty("version")] string Version,
    [property: JsonProperty("mode")] int Mode,
    [property: JsonProperty("dani")] string Dani,
    [property: JsonProperty("daniId")] int DaniId,
    [property: JsonProperty("life")] int Life,
    [property: JsonProperty("recover")] int Recover,
    [property: JsonProperty("damage")] IReadOnlyList<int> Damage,
    [property: JsonProperty("songs")] IReadOnlyList<MaiMaiDanCourseSongEntry> Songs);

/// <summary>
///     In-memory maimai DX knowledge tools exposed to Gemini via native Function Calling.
///     Backed directly by MarisaBot's live SongDb, PlateData, DanData, difficulty curves, song titles, and CiRCLE catalog.
/// </summary>
public sealed class MaiMaiChatTools
{
    private static readonly Logger Logger = LogManager.GetCurrentClassLogger();

    private static readonly Lazy<IReadOnlyDictionary<long, IReadOnlyList<MaiMaiSongTitleEntry>>> DefaultSongTitles =
        new(LoadDefaultSongTitles);

    private static readonly Lazy<IReadOnlyList<MaiMaiDanCourseEntry>> DefaultDanCourses =
        new(LoadDefaultDanCourses);

    private static readonly IReadOnlyDictionary<string, string[]> VersionLookup = BuildVersionLookup();

    private readonly SongDb<MaiMaiSong> _songDb;
    private readonly Func<RecommendationDifficultyCatalog> _difficultyCatalogProvider;
    private readonly Func<IReadOnlyDictionary<long, IReadOnlyList<MaiMaiSongTitleEntry>>> _songTitlesProvider;
    private readonly Func<IReadOnlyList<MaiMaiDanCourseEntry>> _danCoursesProvider;
    private readonly Func<IReadOnlyList<CircleCatalogSong>> _circleSongsProvider;
    private readonly Func<Ma2ChartCatalog> _chartCatalogProvider;
    private readonly Ma2SolveOptions _solveOptions;
    private readonly DivingFishChartStatsProvider _divingFishStatsProvider;

    public MaiMaiChatTools(
        SongDb<MaiMaiSong> songDb,
        RecommendationDifficultyCatalog? difficultyCatalog = null,
        Func<IReadOnlyDictionary<long, IReadOnlyList<MaiMaiSongTitleEntry>>>? songTitlesProvider = null,
        Func<IReadOnlyList<MaiMaiDanCourseEntry>>? danCoursesProvider = null,
        Func<IReadOnlyList<CircleCatalogSong>>? circleSongsProvider = null,
        Ma2ChartCatalog? chartCatalog = null,
        Ma2SolveOptions? solveOptions = null,
        DivingFishChartStatsProvider? divingFishStatsProvider = null,
        DivingFishChartStatsCatalog? divingFishStatsCatalog = null)
    {
        _songDb = songDb;
        _difficultyCatalogProvider = difficultyCatalog is not null
            ? () => difficultyCatalog
            : () => RecommendationDifficultyCatalog.Default;
        _songTitlesProvider = songTitlesProvider ?? (() => DefaultSongTitles.Value);
        _danCoursesProvider = danCoursesProvider ?? (() => DefaultDanCourses.Value);
        _circleSongsProvider = circleSongsProvider ?? (() => (IReadOnlyList<CircleCatalogSong>?)CircleCatalogService.Default.LoadLocalIfPresent()?.Songs ?? []);
        _chartCatalogProvider = chartCatalog is not null
            ? () => chartCatalog
            : () => Ma2ChartCatalog.Default;
        _solveOptions = solveOptions ?? new Ma2SolveOptions
        {
            Timeout = TimeSpan.FromSeconds(2.5)
        };
        _divingFishStatsProvider = divingFishStatsCatalog is not null
            ? DivingFishChartStatsProvider.FromCatalog(divingFishStatsCatalog)
            : divingFishStatsProvider
              ?? (difficultyCatalog is not null
                  ? DivingFishChartStatsProvider.FromCatalog(DivingFishChartStatsCatalog.Empty)
                  : DivingFishChartStatsProvider.Default);
    }

    public IReadOnlyList<GeminiFunctionTool> BuildTools(ChartReplyContext? context = null)
    {
        var tools = new List<GeminiFunctionTool>
        {
        new GeminiFunctionTool(
            "search_maimai_songs",
            "按曲名、社区别名、曲目ID、版本/牌子代字、定数区间、谱师（含谱师别名归并）、流派或是否当前版本新曲查询舞萌DX国服曲库；支持按定数、BPM、物量或各音符类型数量做全库排行（可选包含宴谱），并可额外检索日服CiRCLE目录。",
            JObject.Parse("""
            {
              "type": "OBJECT",
              "properties": {
                "query": { "type": "STRING", "description": "曲名、社区黑话别名或曲目ID，如 白潘、小黑、病女、PANDORA、834；支持带难度前缀如 红系ぎて、紫大象" },
                "version": { "type": "STRING", "description": "版本名或牌子代字，如 舞萌DX 2026、PRiSM PLUS、FiNALE、彩、镜、宴、双" },
                "min_ds": { "type": "NUMBER", "description": "最低定数（含），如 14.6" },
                "max_ds": { "type": "NUMBER", "description": "最高定数（含），如 14.9" },
                "level_index": { "type": "INTEGER", "description": "难度索引：0=Basic(绿), 1=Advanced(黄), 2=Expert(红), 3=Master(紫), 4=Re:Master(白)" },
                "charter": { "type": "STRING", "description": "谱师名或常用马甲，如 某S氏、小鳥遊さん、maimai TEAM" },
                "genre": { "type": "STRING", "description": "分类/流派关键词，如 舞萌、东方、音击、niconico、流行" },
                "is_new": { "type": "BOOLEAN", "description": "是否仅筛选当前国服版本新曲（b15池）" },
                "include_utage": { "type": "BOOLEAN", "description": "是否包含宴谱（默认false，仅排常规谱面；问及宴谱时设true）" },
                "include_circle": { "type": "BOOLEAN", "description": "是否额外搜索日服CiRCLE目录（含国服未实装新曲）" },
                "sort_by": { "type": "STRING", "description": "排序方式：relevance、ds_desc、ds_asc、bpm_desc、bpm_asc、total_notes_desc(总物量最多)、total_notes_asc(总物量最少)、tap_desc、hold_desc、slide_desc、touch_desc；仅当用户明确追问绝赞排行时使用：break_desc、break_asc、break_ratio_desc、true_break_desc、true_break_asc、ex_break_desc、fake_break_ratio_desc" },
                "limit": { "type": "INTEGER", "description": "返回条数上限，默认10，最大20" }
              }
            }
            """),
            (args, _) => Task.FromResult(SearchSongs(args))),

        new GeminiFunctionTool(
            "get_maimai_song_detail",
            "获取单首舞萌DX曲目的权威信息：全难度定数、谱师、基础物量、定性谱面倾向(chartProfile)、段位归属(danCourses)、社区别名、关联称号与所属版本牌子。chartProfile 与 notes 仅供定性理解配置手感，用户未问具体数字时不要照念物量/滑条数/字段计数；讨论曲目难点、社区口碑或推荐同类练习曲时请优先配合 google_search 获取玩家社区公认评价。默认不返回后台统计指标与绝赞拆解；仅当用户明确追问拟合定数/水不水/AP转化率或真假绝赞时，才开启对应可选开关。",
            JObject.Parse("""
            {
              "type": "OBJECT",
              "properties": {
                "song_id": { "type": "INTEGER", "description": "曲目数字ID（优先使用，如 834、11820）" },
                "query": { "type": "STRING", "description": "当未知ID时可传曲名或社区别名，如 白潘、Xaleid" },
                "include_stats": { "type": "BOOLEAN", "description": "可选，默认false。仅当用户明确追问拟合定数、水/诈称、同定数排名或AP转化率时才设为true" },
                "include_break_detail": { "type": "BOOLEAN", "description": "可选，默认false。仅当用户明确追问真假绝赞、保护套绝赞、绝赞拆解或绝赞容错时才设为true" }
              }
            }
            """),
            async (args, ct) =>
            {
                if (context?.QualitativeOnly == true)
                {
                    args = (JObject)args.DeepClone();
                    args.Remove("include_stats");
                    args.Remove("include_break_detail");
                }
                var detail = await GetSongDetailAsync(args, ct);
                context?.RememberProfile(detail, args);
                return detail;
            }),

        new GeminiFunctionTool(
            "query_maimai_difficulty_rank",
            "仅当用户明确询问某定数区间内最水、最诈称、最难/最易AP或统计难度排行时调用：按拟合难度与AP转换率查询指定定数区间内的舞萌DX谱面排行。",
            JObject.Parse("""
            {
              "type": "OBJECT",
              "properties": {
                "min_ds": { "type": "NUMBER", "description": "最低定数（含），如 14.6 或 14.0" },
                "max_ds": { "type": "NUMBER", "description": "最高定数（含），如 14.9 或 14.5" },
                "mode": { "type": "STRING", "description": "排行模式：overrated(相对定数最水/虚高)、underrated(相对定数最诈称/虚低)、easiest(绝对最简单)、hardest(绝对最难)、ap_hardest(SSS+→AP最难)、ap_easiest(SSS+→AP最易)" },
                "level_index": { "type": "INTEGER", "description": "可选难度筛选：2=Expert, 3=Master, 4=Re:Master" },
                "version": { "type": "STRING", "description": "可选版本名或牌子代字，如 彩、镜、舞萌DX 2026" },
                "is_new": { "type": "BOOLEAN", "description": "可选：是否只看当前版本新曲（b15推分）" },
                "limit": { "type": "INTEGER", "description": "返回条数，默认10，最大20" }
              },
              "required": ["min_ds", "max_ds", "mode"]
            }
            """),
            (args, ct) => QueryDifficultyRankAsync(args, ct)),

        new GeminiFunctionTool(
            "query_maimai_plate",
            "查询舞萌DX姓名框/版本牌子（如 彩将、真极、霸者、舞舞、镜神、双极、彩）的精确谱面总数、各难度分布、被排除的国服复活曲以及最高定数难点曲列表。",
            JObject.Parse("""
            {
              "type": "OBJECT",
              "properties": {
                "plate_name": { "type": "STRING", "description": "牌子名或版本代字，如 彩将、真极、霸者、舞舞、宴神、彩" },
                "min_ds": { "type": "NUMBER", "description": "可选：只列定数>=该值的难点曲，如 14.0 或 14.6" },
                "max_ds": { "type": "NUMBER", "description": "可选：只列定数<=该值的曲目" },
                "limit": { "type": "INTEGER", "description": "返回难点曲数量，默认15，最大30" }
              },
              "required": ["plate_name"]
            }
            """),
            (args, _) => Task.FromResult(QueryPlate(args))),

        new GeminiFunctionTool(
            "query_maimai_dan",
            "查询舞萌DX固定段位认定（初段-十段、真初段-真十段、真皆伝、裏皆伝，支持1.17至1.70共12个版本档）的4首课题曲、谱面难度定数、谱师以及血量扣血回复规则。",
            JObject.Parse("""
            {
              "type": "OBJECT",
              "properties": {
                "query": { "type": "STRING", "description": "段位查询，可带版本号或版本代字，如 真十段、彩 真皆传、prism 十段、1.55 裏皆伝、1.60 十段" }
              },
              "required": ["query"]
            }
            """),
            (args, _) => Task.FromResult(QueryDan(args)))
        };

        tools.AddRange(new MaiMaiChartInspectionTools(_songDb, _chartCatalogProvider(), context ?? new(), _solveOptions).BuildTools());

        return tools;
    }

    internal readonly record struct ChartNoteStats(
        long Tap,
        long Hold,
        long Slide,
        long Touch,
        long Break,
        long Total,
        long MaxDxScore,
        double BreakRatioPct);

    internal static bool TryExtractChartNotes(MaiMaiSong song, int levelIdx, out ChartNoteStats stats)
    {
        stats = default;
        if (levelIdx < 0 || levelIdx >= song.Charts.Count) return false;
        var notes = song.Charts[levelIdx].Notes;
        if (notes.Count < 4) return false;

        var isDx = string.Equals(song.Type, "DX", StringComparison.OrdinalIgnoreCase);
        var tap = notes[0];
        var hold = notes[1];
        var slide = notes[2];
        var touch = isDx && notes.Count >= 5 ? notes[3] : 0;
        var @break = notes[^1];
        var total = tap + hold + slide + touch + @break;
        if (total <= 0) return false;

        stats = new ChartNoteStats(
            tap,
            hold,
            slide,
            touch,
            @break,
            total,
            total * 3,
            Math.Round(100.0 * @break / total, 2));
        return true;
    }

    private static readonly HashSet<string> PreFestivalVersions = new(
        PlateData.PlateVersionMap["舞"]
            .Concat(PlateData.PlateVersionMap["华"])
            .Concat(PlateData.PlateVersionMap["煌"])
            .Concat(PlateData.PlateVersionMap["星"])
            .Concat([
                "maimai でらっくす PLUS",
                "maimai でらっくす Splash PLUS",
                "maimai でらっくす UNiVERSE PLUS",
                "舞萌DX",
                "舞萌DX 2021",
                "舞萌DX 2022"
            ]),
        StringComparer.OrdinalIgnoreCase);

    internal readonly record struct BreakBreakdown(
        int TotalBreak,
        int TrueBreak,
        int ExBreak,
        int BreakSlide,
        int PlainTap,
        int PlainStar,
        int PlainHold,
        double TrueBreakRatioPct,
        bool HasDetail);

    private static bool IsPreFestivalVersion(string? version)
        => !string.IsNullOrWhiteSpace(version) && PreFestivalVersions.Contains(version.Trim());

    internal static bool TryResolveBreakBreakdown(
        Ma2CatalogSnapshot? chartCatalog,
        MaiMaiSong song,
        int levelIdx,
        ChartNoteStats noteStats,
        out BreakBreakdown breakdown)
    {
        breakdown = default;
        if (chartCatalog is { IsAvailable: true } && chartCatalog.Score(song.Id, levelIdx) is { } feature)
        {
            if (feature.TotalBreakCount <= 0 && noteStats.Break <= 0) return false;
            var totalBreak = feature.TotalBreakCount > 0 ? feature.TotalBreakCount : (int)noteStats.Break;
            var ratioPct = totalBreak > 0 ? Math.Round(100.0 * feature.TrueBreakCount / totalBreak, 1) : 0.0;
            breakdown = new BreakBreakdown(
                totalBreak,
                feature.TrueBreakCount,
                feature.ExBreakCount,
                feature.BreakSlideCount,
                feature.PlainBreakTapCount,
                feature.PlainBreakStarCount,
                feature.PlainBreakHoldCount,
                ratioPct,
                HasDetail: feature.TotalBreakCount > 0);
            return true;
        }

        if (chartCatalog?.ResolveChart(song.Id, levelIdx, null, out _) == EvidenceStatus.Ambiguous) return false;
        if (IsPreFestivalVersion(song.Version) && noteStats.Break > 0)
        {
            var brk = (int)noteStats.Break;
            breakdown = new BreakBreakdown(brk, brk, 0, 0, 0, 0, 0, 100.0, HasDetail: false);
            return true;
        }

        return false;
    }

    private static JObject ToNotesJson(
        ChartNoteStats n,
        bool includeBreakRatio = false,
        BreakBreakdown? breakBreakdown = null,
        bool includeTrueBreakDetail = false)
    {
        var obj = new JObject
        {
            ["tap"] = n.Tap,
            ["hold"] = n.Hold,
            ["slide"] = n.Slide,
            ["touch"] = n.Touch,
            ["break"] = n.Break,
            ["total"] = n.Total,
            ["maxDxScore"] = n.MaxDxScore
        };
        if (includeBreakRatio) obj["breakRatioPct"] = n.BreakRatioPct;
        if (breakBreakdown is { } bb)
        {
            obj["trueBreak"] = bb.TrueBreak;
            obj["exBreak"] = bb.ExBreak;
            obj["breakSlide"] = bb.BreakSlide;
            obj["trueBreakRatioPct"] = bb.TrueBreakRatioPct;
            if (includeTrueBreakDetail && bb.HasDetail && bb.TrueBreak > 0)
            {
                obj["trueBreakDetail"] = new JObject
                {
                    ["tap"] = bb.PlainTap,
                    ["star"] = bb.PlainStar,
                    ["hold"] = bb.PlainHold
                };
            }
        }
        return obj;
    }

    private static bool IsBreakSortMode(string sortMode) => sortMode is
        "break_desc" or "break_asc" or "break_ratio_desc" or
        "true_break_desc" or "true_break_asc" or
        "ex_break_desc" or "fake_break_ratio_desc";

    private static bool IsNoteSortMode(string sortMode) => sortMode is
        "break_desc" or "break_asc" or
        "true_break_desc" or "true_break_asc" or
        "ex_break_desc" or "fake_break_ratio_desc" or
        "total_notes_desc" or "total_notes_asc" or
        "tap_desc" or "hold_desc" or "slide_desc" or "touch_desc" or
        "break_ratio_desc";

    private static bool TryEvaluateNoteMetric(
        Ma2CatalogSnapshot? chartCatalog,
        MaiMaiSong song,
        int levelIdx,
        ChartNoteStats n,
        string sortMode,
        out double value,
        out bool descending)
    {
        value = 0;
        descending = true;

        switch (sortMode)
        {
            case "break_desc":
                value = n.Break;
                return true;
            case "break_asc":
                value = n.Break;
                descending = false;
                return true;
            case "total_notes_desc":
                value = n.Total;
                return true;
            case "total_notes_asc":
                value = n.Total;
                descending = false;
                return true;
            case "tap_desc":
                value = n.Tap;
                return true;
            case "hold_desc":
                value = n.Hold;
                return true;
            case "slide_desc":
                value = n.Slide;
                return true;
            case "touch_desc":
                value = n.Touch;
                return true;
            case "break_ratio_desc":
                value = n.BreakRatioPct;
                return true;
            case "true_break_desc":
                if (!TryResolveBreakBreakdown(chartCatalog, song, levelIdx, n, out var tbDesc) || tbDesc.TotalBreak <= 0)
                    return false;
                value = tbDesc.TrueBreak;
                return true;
            case "true_break_asc":
                if (!TryResolveBreakBreakdown(chartCatalog, song, levelIdx, n, out var tbAsc) || tbAsc.TotalBreak <= 0)
                    return false;
                value = tbAsc.TrueBreak;
                descending = false;
                return true;
            case "ex_break_desc":
                if (!TryResolveBreakBreakdown(chartCatalog, song, levelIdx, n, out var exDesc) || exDesc.ExBreak <= 0)
                    return false;
                value = exDesc.ExBreak;
                return true;
            case "fake_break_ratio_desc":
                if (!TryResolveBreakBreakdown(chartCatalog, song, levelIdx, n, out var fbDesc) ||
                    fbDesc.TotalBreak < 20 ||
                    (fbDesc.ExBreak + fbDesc.BreakSlide) <= 0)
                    return false;
                value = 100.0 * (fbDesc.ExBreak + fbDesc.BreakSlide) / fbDesc.TotalBreak;
                return true;
            default:
                value = n.Total;
                return true;
        }
    }

    public JObject SearchSongs(JObject args)
    {
        var query = args["query"]?.Value<string>()?.Trim();
        var version = args["version"]?.Value<string>()?.Trim();
        var minDs = args["min_ds"]?.Value<double?>();
        var maxDs = args["max_ds"]?.Value<double?>();
        var levelIndex = args["level_index"]?.Value<int?>();
        var charter = args["charter"]?.Value<string>()?.Trim();
        var genre = args["genre"]?.Value<string>()?.Trim();
        var isNew = args["is_new"]?.Value<bool?>();
        var includeUtage = args["include_utage"]?.Value<bool?>() ?? false;
        var includeCircle = args["include_circle"]?.Value<bool?>() ?? false;
        var sortBy = args["sort_by"]?.Value<string>()?.Trim();
        var limit = Math.Clamp(args["limit"]?.Value<int?>() ?? 10, 1, 20);

        var effectiveSort = string.IsNullOrWhiteSpace(sortBy)
            ? (!string.IsNullOrWhiteSpace(query) ? "relevance" : "ds_desc")
            : sortBy.ToLowerInvariant();
        var isNoteSort = IsNoteSortMode(effectiveSort);
        var isBreakSort = IsBreakSortMode(effectiveSort);
        var chartCatalog = isBreakSort ? _chartCatalogProvider().Capture() : null;

        int? inferredDiff = null;
        var exactIds = new HashSet<long>();
        List<MaiMaiSong> candidates;

        if (!string.IsNullOrWhiteSpace(query))
        {
            candidates = ResolveQueryCandidates(query, exactIds, out inferredDiff);
        }
        else
        {
            candidates = _songDb.SongList.ToList();
        }

        var effectiveLevelIndex = levelIndex ?? inferredDiff;
        var hasNumericFilter = minDs.HasValue || maxDs.HasValue;

        var matched = new List<(MaiMaiSong Song, List<int> MatchingLevels, double MaxMatchDs, bool IsExact, int BestNoteLevel, double NoteMetric, bool NoteDesc)>();
        foreach (var song in candidates)
        {
            // Exclude Utage (id > 100000) by default during rankings/filters unless include_utage is true
            if (song.Id > 100000 && !includeUtage && (hasNumericFilter || isNoteSort || string.IsNullOrWhiteSpace(query))) continue;
            if (!MatchesVersionFilter(song.Version, version)) continue;
            if (!string.IsNullOrWhiteSpace(genre) &&
                !song.Info.Genre.Contains(genre, StringComparison.OrdinalIgnoreCase)) continue;
            if (isNew.HasValue && song.Info.IsNew != isNew.Value) continue;
            if (effectiveSort == "bpm_asc" && song.Bpm <= 0) continue;

            var levelMatches = new List<int>();
            for (var i = 0; i < song.Constants.Count; i++)
            {
                if (effectiveLevelIndex.HasValue && i != effectiveLevelIndex.Value) continue;
                var ds = song.Constants[i];
                if (minDs.HasValue && ds < minDs.Value - 0.001) continue;
                if (maxDs.HasValue && ds > maxDs.Value + 0.001) continue;
                if (!string.IsNullOrWhiteSpace(charter))
                {
                    if (i >= song.Charters.Count || !PlateData.MatchCharter(song.Charters[i], charter)) continue;
                }

                levelMatches.Add(i);
            }

            if (levelMatches.Count == 0) continue;

            var bestNoteLevel = -1;
            var bestMetric = 0.0;
            var noteDesc = true;
            if (isNoteSort)
            {
                foreach (var idx in levelMatches)
                {
                    if (!TryExtractChartNotes(song, idx, out var noteStats)) continue;
                    if (!TryEvaluateNoteMetric(chartCatalog, song, idx, noteStats, effectiveSort, out var val, out var desc)) continue;
                    if (bestNoteLevel < 0 || (desc ? val > bestMetric : val < bestMetric))
                    {
                        bestNoteLevel = idx;
                        bestMetric = val;
                        noteDesc = desc;
                    }
                }

                if (bestNoteLevel < 0) continue;
            }

            var maxMatchDs = levelMatches.Max(i => song.Constants[i]);
            matched.Add((song, levelMatches, maxMatchDs, exactIds.Contains(song.Id), bestNoteLevel, bestMetric, noteDesc));
        }

        IEnumerable<(MaiMaiSong Song, List<int> MatchingLevels, double MaxMatchDs, bool IsExact, int BestNoteLevel, double NoteMetric, bool NoteDesc)> ordered;
        if (isNoteSort)
        {
            var isDescending = matched.Count == 0 || matched[0].NoteDesc;
            ordered = isDescending
                ? matched.OrderByDescending(x => x.NoteMetric).ThenByDescending(x => x.Song.Constants[x.BestNoteLevel]).ThenByDescending(x => x.Song.Id)
                : matched.OrderBy(x => x.NoteMetric).ThenBy(x => x.Song.Constants[x.BestNoteLevel]).ThenBy(x => x.Song.Id);
        }
        else
        {
            ordered = effectiveSort switch
            {
                "ds_asc"    => matched.OrderBy(x => x.MatchingLevels.Min(i => x.Song.Constants[i])).ThenBy(x => x.Song.Id),
                "bpm_desc"  => matched.OrderByDescending(x => x.Song.Bpm).ThenByDescending(x => x.MaxMatchDs),
                "bpm_asc"   => matched.OrderBy(x => x.Song.Bpm).ThenBy(x => x.Song.Id),
                "ds_desc"   => matched.OrderByDescending(x => x.MaxMatchDs).ThenByDescending(x => x.Song.Id),
                _           => matched.OrderByDescending(x => x.IsExact).ThenByDescending(x => x.MaxMatchDs).ThenBy(x => x.Song.Id)
            };
        }

        var top = ordered.Take(limit).ToList();
        var songsArray = new JArray();
        for (var rankIdx = 0; rankIdx < top.Count; rankIdx++)
        {
            var (song, matchingLevels, _, _, bestNoteLevel, _, _) = top[rankIdx];
            var chartsArray = new JArray();
            var indices = isNoteSort
                ? new List<int> { bestNoteLevel }
                : (!string.IsNullOrWhiteSpace(charter) || hasNumericFilter || effectiveLevelIndex.HasValue)
                    ? matchingLevels
                    : Enumerable.Range(0, song.Constants.Count).ToList();

            foreach (var i in indices)
            {
                var chartJson = new JObject
                {
                    ["levelIndex"] = i,
                    ["diff"] = DiffLabel(i),
                    ["level"] = i < song.Levels.Count ? song.Levels[i] : "",
                    ["ds"] = song.Constants[i],
                    ["charter"] = i < song.Charters.Count ? song.Charters[i] : "N/A"
                };
                if (isNoteSort && TryExtractChartNotes(song, i, out var noteStats))
                {
                    BreakBreakdown? breakdown = isBreakSort &&
                        TryResolveBreakBreakdown(chartCatalog, song, i, noteStats, out var resolvedBreakdown)
                        ? resolvedBreakdown
                        : null;
                    chartJson["notes"] = ToNotesJson(noteStats, includeBreakRatio: isBreakSort, breakBreakdown: breakdown);
                }
                chartsArray.Add(chartJson);
            }

            var songObj = new JObject
            {
                ["id"] = song.Id,
                ["title"] = song.Title,
                ["type"] = song.Type,
                ["version"] = song.Version,
                ["isNew"] = song.Info.IsNew,
                ["artist"] = song.Info.Artist,
                ["bpm"] = song.Bpm,
                ["genre"] = song.Info.Genre,
                ["charts"] = chartsArray
            };
            if (isNoteSort)
            {
                songObj["rank"] = rankIdx + 1;
                songObj["isUtage"] = song.Id > 100000;
            }
            songsArray.Add(songObj);
        }

        var result = new JObject
        {
            ["sortBy"] = effectiveSort,
            ["includeUtage"] = includeUtage,
            ["totalMatched"] = matched.Count,
            ["returned"] = top.Count,
            ["songs"] = songsArray
        };

        if (inferredDiff.HasValue)
        {
            result["inferredDifficulty"] = DiffLabel(inferredDiff.Value);
        }

        if ((includeCircle || matched.Count == 0) && !string.IsNullOrWhiteSpace(query))
        {
            var circleHits = SearchCircleCatalog(query, limit: 5);
            if (circleHits.Count > 0)
            {
                result["jpnCircleCatalogMatches"] = circleHits;
            }
        }

        return result;
    }

    private Task<DivingFishChartStatsCatalog> ResolveDivingFishStatsAsync(CancellationToken ct)
    {
        if (_divingFishStatsProvider.CachedCatalog is { } cached)
        {
            return Task.FromResult(cached);
        }

        return _divingFishStatsProvider.GetAsync(ct);
    }

    private static IReadOnlyList<string> LookupChartDanCourses(
        IReadOnlyList<MaiMaiDanCourseEntry> courses,
        long songId,
        int levelIdx)
    {
        if (courses.Count == 0) return [];

        var labels = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var course in courses)
        {
            if (course.Songs.Any(s => s.Id == songId && s.DiffIdx == levelIdx))
            {
                var label = $"{course.Version} {course.Dani}";
                if (seen.Add(label))
                {
                    labels.Add(label);
                }
            }
        }

        return labels;
    }

    private static JObject? BuildChartFittingJson(
        long songId,
        int levelIdx,
        double officialDs,
        RecommendationDifficultyCatalog? diffCatalog,
        DivingFishChartStatsCatalog? divingFishCatalog)
    {
        if (diffCatalog is not null && diffCatalog.TryGetSummary(songId, levelIdx, out var summary))
        {
            var fitObj = new JObject
            {
                ["source"] = DivingFishChartStatsCatalog.StaticDifficultySource,
                ["kind"] = summary.Kind
            };
            if (summary.FittedDifficulty.HasValue)
            {
                fitObj["fittedDs"] = summary.FittedDifficulty.Value;
                if (summary.PooledDelta.HasValue) fitObj["deltaDs"] = Math.Round(summary.PooledDelta.Value, 3);
            }
            else if (DivingFishChartStatsCatalog.TryResolveEffectiveFittedDs(songId, levelIdx, officialDs, diffCatalog, divingFishCatalog, out var dfSupplement) &&
                     dfSupplement.IsFromDivingFish)
            {
                fitObj["fittedDs"] = dfSupplement.FittedDifficulty;
                if (dfSupplement.DeltaDs.HasValue) fitObj["deltaDs"] = dfSupplement.DeltaDs.Value;
                fitObj["fittedDsSource"] = DivingFishChartStatsCatalog.DivingFishSource;
                if (dfSupplement.AverageAchievement.HasValue) fitObj["avg"] = Math.Round(dfSupplement.AverageAchievement.Value, 4);
            }

            if (summary.BandPercentile.HasValue) fitObj["bandPct"] = Math.Round(summary.BandPercentile.Value, 1);
            if (summary.ScoreRank.HasValue && summary.ScoreRankOf.HasValue)
                fitObj["scoreRankInDs"] = $"{summary.ScoreRank}/{summary.ScoreRankOf}";
            if (summary.ApRatePct.HasValue) fitObj["ssspToApRatePct"] = Math.Round(summary.ApRatePct.Value, 1);
            if (summary.ApRank.HasValue && summary.ApRankOf.HasValue)
                fitObj["apDifficultyRankInDs"] = $"{summary.ApRank}/{summary.ApRankOf}";
            if (summary.SampleCount.HasValue) fitObj["sampleCount"] = summary.SampleCount.Value;
            return fitObj;
        }

        if (DivingFishChartStatsCatalog.TryResolveEffectiveFittedDs(songId, levelIdx, officialDs, diffCatalog, divingFishCatalog, out var effective) &&
            effective.IsFromDivingFish)
        {
            var fitObj = new JObject
            {
                ["source"] = DivingFishChartStatsCatalog.DivingFishSource,
                ["kind"] = "fitted_ds",
                ["fittedDs"] = effective.FittedDifficulty
            };
            if (effective.DeltaDs.HasValue) fitObj["deltaDs"] = effective.DeltaDs.Value;
            if (effective.AverageAchievement.HasValue) fitObj["avg"] = Math.Round(effective.AverageAchievement.Value, 4);
            if (effective.SampleCount.HasValue) fitObj["sampleCount"] = effective.SampleCount.Value;
            return fitObj;
        }

        return null;
    }

    public JObject GetSongDetail(JObject args)
        => GetSongDetailAsync(args, CancellationToken.None).GetAwaiter().GetResult();

    public async Task<JObject> GetSongDetailAsync(JObject args, CancellationToken ct = default)
    {
        var songId = args["song_id"]?.Value<long?>();
        var query = args["query"]?.Value<string>()?.Trim();
        var includeStats = args["include_stats"]?.Value<bool?>() ?? false;
        var includeBreakDetail = args["include_break_detail"]?.Value<bool?>() ?? false;

        MaiMaiSong? song = null;
        int? inferredDiff = null;
        if (songId.HasValue)
        {
            song = _songDb.GetSongById(songId.Value);
        }

        if (song is null && !string.IsNullOrWhiteSpace(query))
        {
            var exactIds = new HashSet<long>();
            var candidates = ResolveQueryCandidates(query, exactIds, out inferredDiff);
            var choices = candidates.Where(s => exactIds.Count == 0 || exactIds.Contains(s.Id)).ToArray();
            if (choices.Length > 1)
                return new JObject
                {
                    ["status"] = "ambiguous", ["found"] = false,
                    ["candidates"] = JArray.FromObject(choices.Take(10).Select(s => new { song_id = s.Id, title = s.Title, type = s.Type }))
                };
            song = choices.SingleOrDefault();
        }

        if (song is null)
        {
            var notFound = new JObject { ["found"] = false, ["message"] = "国服曲库未找到匹配曲目" };
            if (!string.IsNullOrWhiteSpace(query))
            {
                var circleHits = SearchCircleCatalog(query, limit: 5);
                if (circleHits.Count > 0)
                {
                    notFound["jpnCircleCatalogMatches"] = circleHits;
                }
            }
            return notFound;
        }

        var diffCatalog = includeStats ? _difficultyCatalogProvider() : null;
        DivingFishChartStatsCatalog? divingFishCatalog = null;
        if (includeStats)
        {
            var needsDivingFishFallback = false;
            for (var i = 0; i < song.Constants.Count; i++)
            {
                if (diffCatalog is null || !diffCatalog.TryGetSummary(song.Id, i, out var s) || !s.FittedDifficulty.HasValue)
                {
                    needsDivingFishFallback = true;
                    break;
                }
            }

            if (needsDivingFishFallback)
            {
                divingFishCatalog = await ResolveDivingFishStatsAsync(ct).ConfigureAwait(false);
            }
        }

        var chartCatalog = _chartCatalogProvider().Capture();
        var danCourses = _danCoursesProvider();
        var songDanEntries = new List<string>();
        var songDanSeen = new HashSet<string>(StringComparer.Ordinal);

        var chartsArray = new JArray();
        for (var i = 0; i < song.Constants.Count; i++)
        {
            var ds = song.Constants[i];
            var chartObj = new JObject
            {
                ["levelIndex"] = i,
                ["diff"] = DiffLabel(i),
                ["level"] = i < song.Levels.Count ? song.Levels[i] : "",
                ["ds"] = ds,
                ["charter"] = i < song.Charters.Count ? song.Charters[i] : "N/A"
            };

            var chartDanLabels = LookupChartDanCourses(danCourses, song.Id, i);
            if (chartDanLabels.Count > 0)
            {
                chartObj["danCourses"] = new JArray(chartDanLabels);
                foreach (var label in chartDanLabels)
                {
                    var songLevelLabel = $"{label} ({DiffLabel(i)})";
                    if (songDanSeen.Add(songLevelLabel))
                    {
                        songDanEntries.Add(songLevelLabel);
                    }
                }
            }

            var hasNotes = TryExtractChartNotes(song, i, out var noteStats);
            if (hasNotes)
            {
                BreakBreakdown? breakdown = includeBreakDetail &&
                    TryResolveBreakBreakdown(chartCatalog, song, i, noteStats, out var resolvedBreakdown)
                    ? resolvedBreakdown
                    : null;
                chartObj["notes"] = ToNotesJson(
                    noteStats,
                    includeBreakRatio: includeBreakDetail,
                    breakBreakdown: breakdown,
                    includeTrueBreakDetail: includeBreakDetail);
            }

            var document = chartCatalog?.LoadDocument(song.Id, i);
            var ma2Feature = document == null ? null : Ma2ChartParser.ExtractFeatures(song.Id, i,
                document.Key.RelativeFile, song.Id >= 100000, Ma2ChartParser.Project(document));

            if (hasNotes || ma2Feature is not null)
            {
                var profile = Ma2ChartCatalog.BuildConciseChartProfile(
                    ma2Feature,
                    hasNotes ? noteStats.Tap : 0,
                    hasNotes ? noteStats.Hold : 0,
                    hasNotes ? noteStats.Slide : 0,
                    hasNotes ? noteStats.Touch : 0,
                    hasNotes ? noteStats.Break : 0,
                    song.Bpm,
                    ds,
                    chartDanLabels.Count > 0 ? chartDanLabels : null);
                chartObj["chartProfile"] = ChartReplyContext.QualitativeProfile(profile, document);
            }

            if (includeStats)
            {
                var fitObj = BuildChartFittingJson(song.Id, i, ds, diffCatalog, divingFishCatalog);
                if (fitObj is not null)
                {
                    chartObj["fitting"] = fitObj;
                }
            }

            chartsArray.Add(chartObj);
        }

        var aliases = _songDb.GetSongAliasesByName(song.Title)
            .Select(m => m.ToString())
            .Where(a => !string.Equals(a, song.Title, StringComparison.OrdinalIgnoreCase))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(20)
            .ToArray();

        var plates = PlateData.PlateVersionMap
            .Where(kv => kv.Key != "霸者" && kv.Key != "舞" && kv.Value.Contains(song.Version, StringComparer.Ordinal))
            .Select(kv => kv.Key)
            .Distinct()
            .ToArray();

        var titlesArray = new JArray();
        if (_songTitlesProvider().TryGetValue(song.Id, out var songTitles))
        {
            foreach (var t in songTitles.Take(15))
            {
                titlesArray.Add(new JObject
                {
                    ["name"] = t.Name,
                    ["rare"] = t.Rare,
                    ["condition"] = t.Text
                });
            }
        }

        var result = new JObject
        {
            ["found"] = true,
            ["id"] = song.Id,
            ["title"] = song.Title,
            ["type"] = song.Type,
            ["artist"] = song.Info.Artist,
            ["genre"] = song.Info.Genre,
            ["bpm"] = song.Bpm,
            ["version"] = song.Version,
            ["releaseDate"] = song.Info.ReleaseDate,
            ["isNew"] = song.Info.IsNew,
            ["isRevivalSong"] = PlateData.IsRevivalSong(song.Id),
            ["versionPlates"] = new JArray(plates),
            ["danCourses"] = new JArray(songDanEntries),
            ["aliases"] = new JArray(aliases),
            ["charts"] = chartsArray,
            ["unlockableTitlesCount"] = _songTitlesProvider().TryGetValue(song.Id, out var allTitles) ? allTitles.Count : 0,
            ["unlockableTitles"] = titlesArray
        };

        if (inferredDiff.HasValue)
        {
            result["inferredDifficulty"] = DiffLabel(inferredDiff.Value);
        }

        return result;
    }

    public JObject QueryDifficultyRank(JObject args)
        => QueryDifficultyRankAsync(args, CancellationToken.None).GetAwaiter().GetResult();

    public async Task<JObject> QueryDifficultyRankAsync(JObject args, CancellationToken ct = default)
    {
        var minDs = args["min_ds"]?.Value<double?>() ?? 14.0;
        var maxDs = args["max_ds"]?.Value<double?>() ?? minDs;
        if (minDs > maxDs) (minDs, maxDs) = (maxDs, minDs);

        var mode = (args["mode"]?.Value<string>() ?? "overrated").Trim().ToLowerInvariant();
        var levelIndex = args["level_index"]?.Value<int?>();
        var version = args["version"]?.Value<string>()?.Trim();
        var isNew = args["is_new"]?.Value<bool?>();
        var limit = Math.Clamp(args["limit"]?.Value<int?>() ?? 10, 1, 20);

        var useFittedDs = minDs >= 13.6 - 0.001;
        var diffCatalog = _difficultyCatalogProvider();
        var candidates = new List<(ChartDifficultySummary Summary, MaiMaiSong Song, string Source, double? Avg)>();
        var coveredWithFitted = new HashSet<(long SongId, int LevelIndex)>();
        var seenAnyStatic = new HashSet<(long SongId, int LevelIndex)>();

        foreach (var summary in diffCatalog.GetAllSummaries())
        {
            if (summary.Constant < minDs - 0.001 || summary.Constant > maxDs + 0.001) continue;
            if (levelIndex.HasValue && summary.LevelIndex != levelIndex.Value) continue;

            var song = _songDb.GetSongById(summary.SongId);
            if (song is null || song.Id > 100000) continue;
            if (!MatchesVersionFilter(song.Version, version)) continue;
            if (isNew.HasValue && song.Info.IsNew != isNew.Value) continue;

            candidates.Add((summary, song, DivingFishChartStatsCatalog.StaticDifficultySource, null));
            seenAnyStatic.Add((summary.SongId, summary.LevelIndex));
            if (summary.FittedDifficulty.HasValue)
            {
                coveredWithFitted.Add((summary.SongId, summary.LevelIndex));
            }
        }

        if (useFittedDs && mode is not ("ap_hardest" or "ap_easiest"))
        {
            var divingFishCatalog = await ResolveDivingFishStatsAsync(ct).ConfigureAwait(false);
            if (divingFishCatalog.Count > 0)
            {
                foreach (var song in _songDb.SongList)
                {
                    if (song.Id > 100000) continue;
                    if (!MatchesVersionFilter(song.Version, version)) continue;
                    if (isNew.HasValue && song.Info.IsNew != isNew.Value) continue;

                    for (var i = 0; i < song.Constants.Count; i++)
                    {
                        if (levelIndex.HasValue && i != levelIndex.Value) continue;
                        var ds = song.Constants[i];
                        if (ds < minDs - 0.001 || ds > maxDs + 0.001) continue;
                        if (coveredWithFitted.Contains((song.Id, i))) continue;

                        if (!divingFishCatalog.TryGetChartStat(song.Id, i, out var dfStat)) continue;

                        var fittedRounded = Math.Round(dfStat.FittedDifficulty, 3);
                        var deltaRounded = Math.Round(dfStat.FittedDifficulty - ds, 3);
                        var fallbackSummary = new ChartDifficultySummary(
                            song.Id,
                            i,
                            ds,
                            "fitted_ds",
                            deltaRounded,
                            fittedRounded,
                            null,
                            null,
                            null,
                            null,
                            null,
                            null,
                            dfStat.SampleCount);

                        if (seenAnyStatic.Contains((song.Id, i)))
                        {
                            // Static had band_pct-only entry without fittedDs; replace for fittedDs ranking
                            candidates.RemoveAll(c => c.Summary.SongId == song.Id && c.Summary.LevelIndex == i);
                        }

                        candidates.Add((fallbackSummary, song, DivingFishChartStatsCatalog.DivingFishSource, dfStat.AverageAchievement));
                        coveredWithFitted.Add((song.Id, i));
                    }
                }
            }
        }

        string metricUsed;
        IEnumerable<(ChartDifficultySummary Summary, MaiMaiSong Song, string Source, double? Avg)> ordered;

        switch (mode)
        {
            case "ap_hardest":
                metricUsed = "ssspToApRatePct (ascending; lower conversion = harder AP)";
                ordered = candidates
                    .Where(x => x.Summary.ApRatePct.HasValue)
                    .OrderBy(x => x.Summary.ApRatePct!.Value)
                    .ThenByDescending(x => x.Summary.Constant);
                break;

            case "ap_easiest":
                metricUsed = "ssspToApRatePct (descending; higher conversion = easier AP)";
                ordered = candidates
                    .Where(x => x.Summary.ApRatePct.HasValue)
                    .OrderByDescending(x => x.Summary.ApRatePct!.Value)
                    .ThenBy(x => x.Summary.Constant);
                break;

            case "easiest":
                if (useFittedDs)
                {
                    metricUsed = "fittedDs (ascending; lower fitted constant = easier)";
                    ordered = candidates
                        .Where(x => x.Summary.FittedDifficulty.HasValue)
                        .OrderBy(x => x.Summary.FittedDifficulty!.Value);
                }
                else
                {
                    metricUsed = "bandPct (ascending; lower percentile = easier within band)";
                    ordered = candidates
                        .Where(x => x.Summary.BandPercentile.HasValue)
                        .OrderBy(x => x.Summary.BandPercentile!.Value);
                }
                break;

            case "hardest":
                if (useFittedDs)
                {
                    metricUsed = "fittedDs (descending; higher fitted constant = harder)";
                    ordered = candidates
                        .Where(x => x.Summary.FittedDifficulty.HasValue)
                        .OrderByDescending(x => x.Summary.FittedDifficulty!.Value);
                }
                else
                {
                    metricUsed = "bandPct (descending; higher percentile = harder within band)";
                    ordered = candidates
                        .Where(x => x.Summary.BandPercentile.HasValue)
                        .OrderByDescending(x => x.Summary.BandPercentile!.Value);
                }
                break;

            case "underrated":
                if (useFittedDs)
                {
                    metricUsed = "deltaDs = fittedDs - officialDs (descending; most underrated / 诈称)";
                    ordered = candidates
                        .Where(x => x.Summary.PooledDelta.HasValue)
                        .OrderByDescending(x => x.Summary.PooledDelta!.Value);
                }
                else
                {
                    metricUsed = "bandPct (descending; hardest within constant band / 诈称)";
                    ordered = candidates
                        .Where(x => x.Summary.BandPercentile.HasValue)
                        .OrderByDescending(x => x.Summary.BandPercentile!.Value);
                }
                break;

            default: // "overrated"
                if (useFittedDs)
                {
                    metricUsed = "deltaDs = fittedDs - officialDs (ascending; most overrated / 水曲)";
                    ordered = candidates
                        .Where(x => x.Summary.PooledDelta.HasValue)
                        .OrderBy(x => x.Summary.PooledDelta!.Value);
                }
                else
                {
                    metricUsed = "bandPct (ascending; easiest within constant band / 水曲)";
                    ordered = candidates
                        .Where(x => x.Summary.BandPercentile.HasValue)
                        .OrderBy(x => x.Summary.BandPercentile!.Value);
                }
                break;
        }

        var top = ordered.Take(limit).ToList();
        var items = new JArray();
        for (var idx = 0; idx < top.Count; idx++)
        {
            var (s, song, source, avg) = top[idx];
            var item = new JObject
            {
                ["rank"] = idx + 1,
                ["songId"] = song.Id,
                ["title"] = song.Title,
                ["type"] = song.Type,
                ["diff"] = DiffLabel(s.LevelIndex),
                ["ds"] = s.Constant,
                ["version"] = song.Version,
                ["isNew"] = song.Info.IsNew,
                ["source"] = source
            };
            if (s.FittedDifficulty.HasValue) item["fittedDs"] = s.FittedDifficulty.Value;
            if (s.PooledDelta.HasValue) item["deltaDs"] = Math.Round(s.PooledDelta.Value, 3);
            if (s.BandPercentile.HasValue) item["bandPct"] = Math.Round(s.BandPercentile.Value, 1);
            if (s.ApRatePct.HasValue) item["ssspToApRatePct"] = Math.Round(s.ApRatePct.Value, 1);
            if (avg.HasValue) item["avg"] = Math.Round(avg.Value, 4);
            items.Add(item);
        }

        return new JObject
        {
            ["range"] = $"{minDs:F1}..{maxDs:F1}",
            ["mode"] = mode,
            ["metric"] = metricUsed,
            ["totalEvaluated"] = candidates.Count,
            ["items"] = items
        };
    }

    public JObject QueryPlate(JObject args)
    {
        var rawName = args["plate_name"]?.Value<string>()?.Trim();
        if (string.IsNullOrWhiteSpace(rawName))
        {
            return new JObject { ["found"] = false, ["error"] = "请提供牌子名或版本代字，如 彩将、真极、霸者、彩" };
        }

        var minDs = args["min_ds"]?.Value<double?>();
        var maxDs = args["max_ds"]?.Value<double?>();
        var limit = Math.Clamp(args["limit"]?.Value<int?>() ?? 15, 1, 30);

        var normalized = rawName.EndsWith("完成表", StringComparison.Ordinal) ? rawName : $"{rawName}完成表";
        PlateData.Query? parsed = null;
        PlateData.ParseError? error = null;

        if (!PlateData.TryParse(normalized, [], [], out parsed, out error))
        {
            if (!PlateData.TryParseScope(rawName, out parsed, out var scopeErr))
            {
                return new JObject
                {
                    ["found"] = false,
                    ["error"] = error?.Detail ?? scopeErr?.Detail ?? $"无法识别牌子：{rawName}"
                };
            }
        }

        var allSongs = _songDb.SongList;
        var plateCharts = PlateData.SelectCharts(parsed!, allSongs);

        // Find revival songs in the same version(s) that were excluded from the plate
        var plateSelector = parsed!.Selectors.OfType<PlateData.Selector.Plate>().FirstOrDefault();
        var excludedRevivals = new List<string>();
        if (plateSelector is not null)
        {
            var versionSet = plateSelector.Versions.ToHashSet(StringComparer.Ordinal);
            excludedRevivals = allSongs
                .Where(s => s.Id <= 100000 && versionSet.Contains(s.Version) && PlateData.IsRevivalSong(s.Id))
                .Select(s => $"{s.Title} (ID:{s.Id})")
                .Distinct()
                .ToList();
        }

        var breakdown = plateCharts
            .GroupBy(c => c.LevelIdx < c.Song.Levels.Count ? c.Song.Levels[c.LevelIdx] : "?")
            .OrderByDescending(g => g.Max(x => x.Constant))
            .ToDictionary(g => g.Key, g => g.Count());

        var filteredCharts = plateCharts
            .Where(c => (!minDs.HasValue || c.Constant >= minDs.Value - 0.001) &&
                        (!maxDs.HasValue || c.Constant <= maxDs.Value + 0.001))
            .OrderByDescending(c => c.Constant)
            .ThenBy(c => c.Song.Id)
            .ThenBy(c => c.LevelIdx)
            .ToList();

        var includeStats = args["include_stats"]?.Value<bool?>() ?? false;
        var diffCatalog = includeStats ? _difficultyCatalogProvider() : null;
        var chartsArray = new JArray();
        foreach (var (constant, levelIdx, song) in filteredCharts.Take(limit))
        {
            var item = new JObject
            {
                ["songId"] = song.Id,
                ["title"] = song.Title,
                ["type"] = song.Type,
                ["diff"] = DiffLabel(levelIdx),
                ["level"] = levelIdx < song.Levels.Count ? song.Levels[levelIdx] : "",
                ["ds"] = constant
            };
            if (diffCatalog is not null && diffCatalog.TryGetSummary(song.Id, levelIdx, out var sum) && sum.FittedDifficulty.HasValue)
            {
                item["fittedDs"] = sum.FittedDifficulty.Value;
            }
            chartsArray.Add(item);
        }

        var result = new JObject
        {
            ["found"] = true,
            ["plate"] = rawName,
            ["versions"] = plateSelector is not null ? new JArray(plateSelector.Versions) : new JArray(),
            ["levelIndices"] = new JArray(parsed.LevelIdxes.Select(DiffLabel)),
            ["totalCharts"] = plateCharts.Count,
            ["totalSongs"] = plateCharts.Select(c => c.Song.Id).Distinct().Count(),
            ["difficultyBreakdown"] = JObject.FromObject(breakdown),
            ["excludedRevivalSongs"] = new JArray(excludedRevivals),
            ["filteredCount"] = filteredCharts.Count,
            ["topCharts"] = chartsArray
        };

        return result;
    }

    public JObject QueryDan(JObject args)
    {
        var query = args["query"]?.Value<string>()?.Trim();
        if (string.IsNullOrWhiteSpace(query))
        {
            return new JObject { ["found"] = false, ["error"] = "请提供段位名，如 真十段、彩 真皆传、prism 十段" };
        }

        if (!DanData.TryParse(query, out var version, out var dani, out var error))
        {
            return new JObject { ["found"] = false, ["error"] = error ?? $"无法识别段位：{query}" };
        }

        var courses = _danCoursesProvider();
        var course = courses.FirstOrDefault(c =>
            string.Equals(c.Version, version, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(c.Dani, dani, StringComparison.Ordinal));

        if (course is null)
        {
            return new JObject
            {
                ["found"] = false,
                ["version"] = version,
                ["dani"] = dani,
                ["error"] = $"未在段位表中找到 {version} 的 {dani}"
            };
        }

        var songsArray = new JArray();
        for (var i = 0; i < course.Songs.Count; i++)
        {
            var s = course.Songs[i];
            var dbSong = _songDb.GetSongById(s.Id);
            var ds = dbSong is not null && s.DiffIdx >= 0 && s.DiffIdx < dbSong.Constants.Count
                ? dbSong.Constants[s.DiffIdx]
                : s.Constant;
            var charter = dbSong is not null && s.DiffIdx >= 0 && s.DiffIdx < dbSong.Charters.Count
                ? dbSong.Charters[s.DiffIdx]
                : s.Charter;

            songsArray.Add(new JObject
            {
                ["track"] = i + 1,
                ["songId"] = s.Id,
                ["title"] = dbSong?.Title ?? s.Title,
                ["diff"] = DiffLabel(s.DiffIdx),
                ["level"] = s.Level ?? "",
                ["ds"] = ds.HasValue ? JToken.FromObject(ds.Value) : JValue.CreateNull(),
                ["charter"] = charter ?? "N/A",
                ["artist"] = s.Artist ?? "",
                ["bpm"] = s.Bpm.HasValue ? JToken.FromObject(s.Bpm.Value) : JValue.CreateNull(),
                ["inCnDb"] = dbSong is not null || s.InDb
            });
        }

        return new JObject
        {
            ["found"] = true,
            ["version"] = course.Version,
            ["dani"] = course.Dani,
            ["mode"] = course.Mode == 2 ? "真段位認定" : "段位認定",
            ["life"] = course.Life,
            ["recoverPerTrack"] = course.Recover,
            ["damageRule"] = new JObject
            {
                ["perfect"] = course.Damage.Count > 0 ? course.Damage[0] : 0,
                ["great"] = course.Damage.Count > 1 ? course.Damage[1] : 0,
                ["good"] = course.Damage.Count > 2 ? course.Damage[2] : 0,
                ["miss"] = course.Damage.Count > 3 ? course.Damage[3] : 0
            },
            ["songs"] = songsArray
        };
    }

    private List<MaiMaiSong> ResolveQueryCandidates(string query, HashSet<long> exactIds, out int? inferredDiff)
    {
        inferredDiff = null;
        var exact = _songDb.SearchSongExact(query.AsMemory());
        foreach (var s in exact) exactIds.Add(s.Id);

        var broad = _songDb.SearchSong(query.AsMemory());
        var merged = exact.Concat(broad).DistinctBy(s => s.Id).ToList();
        if (merged.Count > 0) return merged;

        // Try stripping leading/trailing difficulty affix like "白潘" -> (Re:Master, "潘") or "紫大象" -> (Master, "大象")
        if (PlateData.TryStripDifficultyAffix(query.AsMemory(), out var diffIdx, out var rest))
        {
            var restStr = rest.ToString().Trim();
            if (!string.IsNullOrEmpty(restStr))
            {
                inferredDiff = diffIdx;
                var restExact = _songDb.SearchSongExact(restStr.AsMemory());
                foreach (var s in restExact) exactIds.Add(s.Id);

                var restBroad = _songDb.SearchSong(restStr.AsMemory());
                merged = restExact.Concat(restBroad).DistinctBy(s => s.Id).ToList();
                if (merged.Count > 0) return merged;
            }
        }

        // Also match by artist name if title/alias search yielded nothing
        var byArtist = _songDb.SongList
            .Where(s => !string.IsNullOrWhiteSpace(s.Info.Artist) &&
                        s.Info.Artist.Contains(query, StringComparison.OrdinalIgnoreCase))
            .ToList();
        return byArtist;
    }

    private JArray SearchCircleCatalog(string query, int limit)
    {
        var hits = new JArray();
        try
        {
            var songs = _circleSongsProvider();
            var matched = songs.Where(s =>
                    s.Title.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                    (!string.IsNullOrWhiteSpace(s.Artist) && s.Artist.Contains(query, StringComparison.OrdinalIgnoreCase)) ||
                    s.Id.ToString() == query)
                .Take(limit);

            foreach (var s in matched)
            {
                var charts = new JArray(s.Charts.Select(c => new JObject
                {
                    ["diff"] = DiffLabel(c.LevelIndex),
                    ["level"] = c.Level,
                    ["ds"] = c.Constant
                }));
                hits.Add(new JObject
                {
                    ["id"] = s.Id,
                    ["title"] = s.Title,
                    ["artist"] = s.Artist,
                    ["type"] = s.Type,
                    ["version"] = s.Version,
                    ["charts"] = charts,
                    ["inCnDb"] = _songDb.GetSongById(s.Id) is not null,
                    ["source"] = "JPN_CiRCLE_Catalog"
                });
            }
        }
        catch (Exception ex)
        {
            Logger.Debug("CiRCLE catalog lookup skipped ({0})", ex.Message);
        }

        return hits;
    }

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

    private static string DiffLabel(int levelIdx) => levelIdx switch
    {
        0 => "Basic(绿)",
        1 => "Advanced(黄)",
        2 => "Expert(红)",
        3 => "Master(紫)",
        4 => "Re:Master(白)",
        _ => $"Lv{levelIdx}"
    };

    private static IReadOnlyDictionary<string, string[]> BuildVersionLookup()
    {
        var map = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase);
        foreach (var (plateChar, versions) in PlateData.PlateVersionMap)
        {
            map[plateChar] = versions;
        }

        // Common English / CN aliases users type in QQ chat -> map to PlateData's authoritative from strings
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

    private static IReadOnlyDictionary<long, IReadOnlyList<MaiMaiSongTitleEntry>> LoadDefaultSongTitles()
    {
        try
        {
            var path = Path.Join(ResourceManager.ResourcePath, "song_titles.json");
            if (!File.Exists(path)) return new Dictionary<long, IReadOnlyList<MaiMaiSongTitleEntry>>();

            var raw = JsonConvert.DeserializeObject<Dictionary<string, List<MaiMaiSongTitleEntry>>>(File.ReadAllText(path)) ?? [];
            return raw
                .Where(kv => long.TryParse(kv.Key, out _))
                .ToDictionary(kv => long.Parse(kv.Key), kv => (IReadOnlyList<MaiMaiSongTitleEntry>)kv.Value);
        }
        catch (Exception ex)
        {
            Logger.Warn(ex, "Failed to load maimai song_titles.json for chat tools");
            return new Dictionary<long, IReadOnlyList<MaiMaiSongTitleEntry>>();
        }
    }

    private static IReadOnlyList<MaiMaiDanCourseEntry> LoadDefaultDanCourses()
    {
        try
        {
            var path = Path.Join(ResourceManager.ResourcePath, "dan_courses.json");
            if (!File.Exists(path)) return [];

            return JsonConvert.DeserializeObject<List<MaiMaiDanCourseEntry>>(File.ReadAllText(path)) ?? [];
        }
        catch (Exception ex)
        {
            Logger.Warn(ex, "Failed to load maimai dan_courses.json for chat tools");
            return [];
        }
    }
}
