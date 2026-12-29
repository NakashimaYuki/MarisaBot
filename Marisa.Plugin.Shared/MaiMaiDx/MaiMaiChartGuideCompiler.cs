using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Marisa.Plugin.Shared.Util;

namespace Marisa.Plugin.Shared.MaiMaiDx;

public sealed class MaiMaiChartGuideCompileRequest
{
    public Ma2Document? Document { get; init; }
    public PatternEvidence? Evidence { get; init; }
    public Ma2PassageSelection? Selection { get; init; }
    public int Page { get; init; } = 1;
    public string? RawMa2Text { get; set; }
    public Ma2ParsedChart? ParsedChart { get; set; }
    public Ma2ChartCatalog? ChartCatalog { get; set; }

    public long? SongId { get; set; }
    public string? SongTitle { get; set; }
    public int LevelIndex { get; set; } = 3;
    public string? Difficulty { get; set; }
    public string? Level { get; set; }
    public string? ChartType { get; set; }
    public double? Bpm { get; set; }
    public string? CoverPath { get; set; }
    public string? CoverUrl { get; set; }

    public string? PassageSelector { get; set; }
    public double DefaultWindowSeconds { get; set; } = 9.0;

    public string? Title { get; set; }
    public string? Subtitle { get; set; }
    public IReadOnlyList<string>? Tips { get; set; }
    public IReadOnlyDictionary<string, string>? HandOverrides { get; set; }
    public IReadOnlyList<int>? FlipPanels { get; set; }
    public IReadOnlyList<int>? PanelSplits { get; set; }
    public int MaxPanels { get; set; } = 4;

    public Ma2SolveOptions? SolveOptions { get; set; }
}

public sealed class MaiMaiChartGuideRefineRequest
{
    public string? Title { get; set; }
    public string? Subtitle { get; set; }
    public IReadOnlyList<string>? Tips { get; set; }
    public IReadOnlyDictionary<string, string>? HandOverrides { get; set; }
    public IReadOnlyList<int>? FlipPanels { get; set; }
    public IReadOnlyList<int>? PanelSplits { get; set; }
    public bool ResetOverrides { get; set; }
    public int MaxPanels { get; set; } = 4;
}

public sealed record CompiledGuideNoteState(
    int GlobalIndex,
    string Kind,
    long AbsTick,
    int Measure,
    double RelativeTimeMs,
    double RelativeEndMs,
    string Key,
    int? Button,
    string? TouchArea,
    bool IsBreak,
    bool IsEx,
    bool IsEach,
    bool HasFirework,
    string SolvedHand,
    string? SolvedHeadHand,
    string EffectiveHand,
    string? EffectiveHeadHand,
    bool IsGap,
    double? SlideStartMs = null,
    double? SlideEndMs = null,
    int? SlideEndButton = null,
    string? SlideShape = null,
    int? SlideMidButton = null,
    IReadOnlyList<Ma2SlideSegmentData>? SlideSegments = null,
    string? SlideNotation = null,
    string? SlideDurationText = null,
    bool SlideIsBreak = false,
    bool HideStarHead = false,
    int WaitTicks = 0,
    int ShootTicks = 0,
    int Beat = 1)
{
    public int EventId { get; init; } = -1;
    public int? HeadId { get; init; }
    public int[] EventIds { get; init; } = [];
    public bool HeadGap { get; init; }
    public bool BodyGap { get; init; }
    public IEnumerable<int> OriginalGapIds => EventIds.Where(id => id == HeadId ? HeadGap : BodyGap);

    public string DisplayHands()
    {
        var body = string.IsNullOrEmpty(EffectiveHand) ? "留白" : EffectiveHand;
        if (Kind != "slide" || HideStarHead) return body;
        var head = string.IsNullOrEmpty(EffectiveHeadHand) ? "留白" : EffectiveHeadHand;
        return head == body ? body : $"星头{head}，滑体{body}";
    }
}

/// <summary>
///     Serializable state stored in <see cref="BotCardSnapshot.Payload" /> so quoting a rendered guide card
///     enables exact local refinement (hand overrides, panel flips, custom splits, tips) without dropping any <c>.ma2</c> note.
/// </summary>
public sealed class CompiledChartGuideState
{
    public ChartKey? Chart { get; set; }
    public string? SourceHash { get; set; }
    public string? EvidenceId { get; set; }
    public int Page { get; set; } = 1;
    public int Pages { get; set; } = 1;
    public int[] PreviousGroup { get; set; } = [];
    public int[] NextGroup { get; set; } = [];
    public string Basis { get; set; } = "timeline";
    public Ma2ConfidenceTier OriginalTier { get; set; }
    public string OriginalBadge { get; set; } = "";
    public bool TimedOut { get; set; }
    public string? Reason { get; set; }
    public int[] GapIds => Notes.SelectMany(n => n.OriginalGapIds).Distinct().ToArray();
    public int Version { get; set; } = 1;
    public string? SongId { get; set; }
    public string? SongTitle { get; set; }
    public int LevelIndex { get; set; } = 3;
    public string Difficulty { get; set; } = "MASTER";
    public string? Level { get; set; }
    public string? ChartType { get; set; }
    public double Bpm { get; set; } = 120.0;
    public string? CoverPath { get; set; }
    public string? CoverUrl { get; set; }

    public string Title { get; set; } = "";
    public string? Subtitle { get; set; }
    public string PassageSelector { get; set; } = "";
    public string PassageLabel { get; set; } = "";
    public string PassageRange { get; set; } = "";
    public double SongOffsetMs { get; set; }
    public double DurationMs { get; set; }
    public int StartMeasure { get; set; }
    public int EndMeasure { get; set; }

    public Ma2ConfidenceTier ConfidenceTier { get; set; } = Ma2ConfidenceTier.Verified240Hz;
    public string SolverBadge { get; set; } = "参考手序 · 240Hz 验证";
    public List<string> TechniqueTags { get; set; } = [];
    public List<string> Tips { get; set; } = [];

    public Dictionary<string, string> AppliedHandOverrides { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public List<int>? AppliedPanelSplits { get; set; }

    public List<CompiledGuideNoteState> Notes { get; set; } = [];

    public MaiMaiChartGuideSpec Spec { get; set; } = new();
}

public sealed record MaiMaiChartGuideCompileResult(
    MaiMaiChartGuideSpec Spec,
    CompiledChartGuideState State,
    Ma2SolvedPassage? SolvedPassage,
    string StructuredSummary,
    Ma2ConfidenceTier ConfidenceTier,
    string SolverBadge,
    IReadOnlyList<string> TechniqueTags,
    int PanelCount,
    int StepCount,
    int SlideCount,
    int GapCount);

public sealed record SemanticPanelSlice(
    int PanelIndex,
    IReadOnlyList<CompiledGuideNoteState> Notes,
    double StartMs,
    double EndMs,
    int StartMeasure,
    int EndMeasure,
    int StartBeat = 1,
    int EndBeat = 1);

/// <summary>
///     Stage 4 true chart compiler: transforms raw <c>.ma2</c> + 240Hz <c>MaiPlay.Core</c> solution into
///     semantically sliced 1~4 panel <see cref="MaiMaiChartGuideSpec" /> cards and <see cref="CompiledChartGuideState" />
///     for quoted refinement.
/// </summary>
public static partial class MaiMaiChartGuideCompiler
{
    public const int TargetMinStepsPerPanel = 4;
    public const int TargetMaxStepsPerPanel = 6;
    public const int MaxRotationBlockSize = 8;
    public const int PreferredMaxSlidesPerPanel = 2;
    public const int HardMaxPanels = 4;

    private enum AtomicKind { Normal, Rotation, SlideCluster }

    private sealed record AtomicBlock(
        List<CompiledGuideNoteState> Notes,
        AtomicKind Kind,
        double StartMs,
        double EndMs,
        double ActiveSlideEndMs,
        int FirstMeasure,
        int LastMeasure,
        int SlideCount);

    // -------------------------------------------------------------------------
    // 1. Primary Compile Pipeline (.ma2 -> HumanPlanner -> Semantic Panels -> Spec)
    // -------------------------------------------------------------------------

    public static async Task<MaiMaiChartGuideCompileResult> CompileAsync(
        MaiMaiChartGuideCompileRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        Ma2ManifestSong? manifestSong = null;
        Ma2ManifestChart? manifestChart = null;
        Ma2ParsedChart? parsedChart = request.Document == null ? request.ParsedChart :
            Ma2ToMaiPlayAdapter.FromDocument(request.Document);

        if (parsedChart is null && !string.IsNullOrWhiteSpace(request.RawMa2Text))
        {
            parsedChart = Ma2ToMaiPlayAdapter.ParseMa2(request.RawMa2Text);
        }
        else if (parsedChart is null && request.SongId.HasValue)
        {
            var catalog = request.ChartCatalog ?? Ma2ChartCatalog.Default;
            parsedChart = Ma2ToMaiPlayAdapter.TryLoadChart(catalog, request.SongId.Value, request.LevelIndex, out manifestSong, out manifestChart);
        }

        if (parsedChart is null)
        {
            throw new InvalidOperationException("未找到可用的 .ma2 谱面数据（请提供 RawMa2Text、ParsedChart 或有效的 SongId/ChartCatalog）。");
        }

        var selection = request.Evidence != null ? Ma2ToMaiPlayAdapter.SelectEvidence(parsedChart, request.Evidence)
            : request.Selection ?? (parsedChart.RawChart.Document is { } doc && request.PassageSelector != null
                ? SelectRange(parsedChart, ResolveRange(doc, request.PassageSelector, cancellationToken))
                : Ma2ToMaiPlayAdapter.SelectPassage(parsedChart, request.PassageSelector, request.DefaultWindowSeconds));
        if (selection.Notes.Count == 0) throw new InvalidOperationException("所选段落没有可显示的音符");
        var pages = Paginate(parsedChart, selection);
        if (request.Page < 1 || request.Page > pages.Count) throw new ArgumentOutOfRangeException(nameof(request.Page));
        var page = pages[request.Page - 1];
        var solved = await Ma2ToMaiPlayAdapter.SolvePassageAsync(parsedChart, page, request.SolveOptions, cancellationToken)
            .ConfigureAwait(false);
        return CompileFromSolved(solved, request, manifestSong, manifestChart);
    }

    public readonly record struct TickRange(long Start, long End, string Label, EvidenceStatus Status = EvidenceStatus.Ok, PatternEvidence? Evidence = null);

    public static bool MatchesSpeed(PatternEvidence hit, string selector) =>
        hit.Geometry is [{ StepCount: >= 8 }, ..] && hit.Transitions.Any(t => selector switch
        {
            "加速圈" or "accel_spin" => t.SpeedRatio > 1 + 1e-7,
            "减速圈" or "decel_spin" => t.SpeedRatio < 1 - 1e-7,
            _ => Math.Abs(t.SpeedRatio - 1) > 1e-7
        });

    // Inclusive endpoints. Convert musical measures through the effective meter map, never file bars.
    public static TickRange ResolveRange(Ma2Document doc, string? selector, CancellationToken cancellation = default)
    {
        if (selector == null) return new(0, doc.LastTick, "全谱");
        var text = selector.Trim().ToLowerInvariant();
        var invalid = new TickRange(0, 0, text, EvidenceStatus.Invalid);
        int r = doc.Header.Resolution;
        var bar = Regex.Match(text, @"^b(\d+):(\d+)(?:-b(\d+):(\d+))?$");
        if (bar.Success)
        {
            long Point(int i) => int.TryParse(bar.Groups[i].Value, out var b) &&
                int.TryParse(bar.Groups[i + 1].Value, out var t) && t < r ? (long)b * r + t : -1;
            long a = Point(1), b = bar.Groups[3].Success ? Point(3) : a;
            return a < 0 || b < a ? invalid : new(a, b, text);
        }
        var m = Regex.Match(text, @"^(?:m|#|第)(\d{1,5})(?:[-~到至](?:m|#)?(\d{1,5}))?(?:小节)?$");
        if (m.Success)
        {
            var a = int.Parse(m.Groups[1].Value);
            var b = m.Groups[2].Success ? int.Parse(m.Groups[2].Value) : a;
            if (a > b) return invalid;
            var measures = doc.Clock.Measures(doc.LastTick).TakeWhile(x => x.MeasureIndex <= b)
                .Where(x => x.MeasureIndex >= a).ToArray();
            return measures.Length == 0 ? new(0, 0, text, EvidenceStatus.NotFound)
                : new(measures[0].StartTick, measures[^1].EndTick - 1, text);
        }
        const string stamp = @"(?:(?:\d{1,3}[:：][0-5]?\d(?:\.\d+)?)|(?:\d{1,5}(?:\.\d+)?(?:s|秒)))";
        var time = Regex.Match(text, "^约?(" + stamp + ")(?: *[-~～到至] *(" + stamp + "))?(?:附近)?$");
        if (time.Success)
        {
            double Ms(int i)
            {
                var p = time.Groups[i].Value.TrimEnd('s','秒').Split(':','：');
                return 1000 * (double.Parse(p[^1], CultureInfo.InvariantCulture) + (p.Length == 2 ? 60 * int.Parse(p[0]) : 0));
            }
            var point = !time.Groups[2].Success;
            var start = point ? Math.Max(0, Ms(1) - 2000) : Ms(1);
            var end = point ? Ms(1) + 2000 : Ms(2);
            if (end < start) return invalid;
            long Lower(double ms)
            {
                long lo = 0, hi = doc.LastTick + 1;
                while (lo < hi)
                {
                    long mid = (hi + lo) / 2;
                    if (doc.Clock.TickToMs(mid) < ms) lo = mid + 1;
                    else hi = mid;
                }
                return lo;
            }
            return new(Lower(start - 1e-6), Lower(end + 1e-6) - 1, text);
        }
        var preset = text switch
        {
            "变速圈" or "非匀速圈" or "不匀速圈" or "加速圈" or "减速圈" or "accel_spin" or "decel_spin" => PatternPreset.SpinFamily,
            "转圈" or "大风车" or "spin" => PatternPreset.Rotation,
            "扫键" => PatternPreset.Sweep, "交互" => PatternPreset.Trill, "纵连" => PatternPreset.Jack,
            "防蹭" => PatternPreset.AntiRub, "一笔画" => PatternPreset.ChainSlide,
            "尾杀" or "结尾" => PatternPreset.Ending, "高潮" or "最密" => PatternPreset.Peak,
            "闪电" => PatternPreset.Thunder, "内屏" or "touch" => PatternPreset.TouchRun,
            _ => Enum.GetValues<PatternPreset>().Cast<PatternPreset?>()
                .FirstOrDefault(p => new Ma2PatternPlan(p).Version == text + "@1")
        };
        var plan = text switch
        {
            "星星" or "滑条" => new Ma2PatternPlan(Where: [new(PatternOp.Slide)]),
            "绝赞" => new Ma2PatternPlan(Where: [new(PatternOp.Frame, Flags: [PatternFlag.Break])]),
            _ => preset.HasValue ? new Ma2PatternPlan(preset) : null
        };
        if (plan == null) return invalid;
        var matches = Ma2Matcher.MatchChart(doc, plan, cancellation);
        var requireChange = text is "变速圈" or "非匀速圈" or "不匀速圈" or "加速圈" or "减速圈" or "accel_spin" or "decel_spin";
        var target = matches.Items.Where(p => !requireChange || MatchesSpeed(p, text))
            .OrderByDescending(p => p.Edges.Length).FirstOrDefault();
        if (target == null) return new(0, 0, text, matches.Coverage.Complete ? EvidenceStatus.NoMatch : EvidenceStatus.Partial);
        // A generic slide keyword asks for a playable example. Anchor the window to an actual
        // matching head and retain the nearby onsets. Explicit evidence always stays exact.
        if (text is "星星" or "滑条" or "防蹭")
        {
            var rows = matches.Items;
            int best = 0, count = 0;
            for (int i = 0, j = 0; i < rows.Length; i++)
            {
                while (j < rows.Length && rows[j].StartTick < rows[i].StartTick + r * 2) j++;
                if (j - i > count) (best, count) = (i, j - i);
            }
            var anchor = rows[best];
            return new(anchor.StartTick, Math.Max(anchor.EndTick, Math.Min(doc.LastTick, anchor.StartTick + r * 2 - 1)), text);
        }
        return new(target.StartTick, target.EndTick, text, Evidence: target);
    }

    public static Ma2PassageSelection SelectRange(Ma2ParsedChart chart, TickRange range)
    {
        var notes = chart.Notes.Where(n => range.Status == EvidenceStatus.Ok &&
            n.AbsTick >= range.Start && n.AbsTick <= range.End).ToArray();
        return new(chart.TickToMs(range.Start), chart.TickToMs(range.End), chart.GetMeasureAtTick(range.Start),
            chart.GetMeasureAtTick(range.End), range.Label, range.Label, "exact", notes);
    }

    public static List<Ma2PassageSelection> Paginate(Ma2ParsedChart chart, Ma2PassageSelection selected)
    {
        var pages = new List<Ma2PassageSelection>();
        var batch = new List<Ma2ParsedNote>();
        foreach (var group in selected.Notes.GroupBy(n => n.AbsTick))
        {
            if (batch.Count > 0 && (batch.Count + group.Count() > Ma2ToMaiPlayAdapter.DefaultGuideMaxNotes ||
                batch.Concat(group).Count(n => n.Kind == "slide") > 8)) Flush();
            batch.AddRange(group);
        }
        if (batch.Count > 0) Flush();
        for (int i = 0; i < pages.Count; i++)
            pages[i] = pages[i] with
            {
                Page = i + 1, Pages = pages.Count,
                PreviousGroup = i == 0 ? [] : EventIds(chart, pages[i - 1].Notes[^1].AbsTick),
                NextGroup = i + 1 == pages.Count ? [] : EventIds(chart, pages[i + 1].Notes[0].AbsTick)
            };
        return pages;

        void Flush()
        {
            var first = batch[0];
            var last = batch[^1];
            string At(double ms) => TimeSpan.FromMilliseconds(Math.Round(ms)).ToString(@"m\:ss\.fff");
            pages.Add(selected with { Notes = batch, StartMs = first.TimeMs, EndMs = last.TimeMs,
                StartMeasure = first.Measure, EndMeasure = last.Measure, RangeDisplay = $"{At(first.TimeMs)}–{At(last.TimeMs)} " +
                    Ma2ToMaiPlayAdapter.FormatMeasureSpan(first.Measure, first.Beat, last.Measure, last.Beat, true) });
            batch = [];
        }
    }

    private static int[] EventIds(Ma2ParsedChart chart, long tick) =>
        chart.Notes.Where(n => n.AbsTick == tick).SelectMany(n => n.EventIds).Distinct().ToArray();

    public static MaiMaiChartGuideCompileResult CompileFromSolved(
        Ma2SolvedPassage solved,
        MaiMaiChartGuideCompileRequest request,
        Ma2ManifestSong? manifestSong = null,
        Ma2ManifestChart? manifestChart = null)
    {
        ArgumentNullException.ThrowIfNull(solved);
        ArgumentNullException.ThrowIfNull(request);

        var songTitle = !string.IsNullOrWhiteSpace(request.SongTitle)
            ? request.SongTitle.Trim()
            : (!string.IsNullOrWhiteSpace(manifestSong?.Title) ? manifestSong.Title.Trim() : null);
        var songIdText = request.SongId?.ToString(CultureInfo.InvariantCulture)
                         ?? (manifestSong is not null ? manifestSong.Id.ToString(CultureInfo.InvariantCulture) : null);
        var levelIndex = request.LevelIndex;
        var difficulty = !string.IsNullOrWhiteSpace(request.Difficulty)
            ? NormalizeDifficulty(request.Difficulty)
            : DifficultyFromIndex(levelIndex);
        var levelText = !string.IsNullOrWhiteSpace(request.Level)
            ? request.Level.Trim()
            : (manifestChart is { Level: > 0 } ? $"{manifestChart.Level}.{manifestChart.LevelDecimal}" : "");
        var chartType = request.ChartType?.Trim().ToUpperInvariant() is ("SD" or "DX") and var type ? type : "unknown";
        var localBpm = solved.Chart.GetPassageBpm(solved.Selection.Notes);
        var bpm = request.Bpm is > 0 ? Math.Round(request.Bpm.Value, 1) : Math.Round(localBpm, 1);

        var originMs = solved.Selection.StartMs;
        var durationMs = Math.Round(Math.Max(100.0, solved.Selection.EndMs - originMs), 2);

        var baseNotes = new List<CompiledGuideNoteState>(solved.SolvedNotes.Count);
        for (var i = 0; i < solved.SolvedNotes.Count; i++)
        {
            var sn = solved.SolvedNotes[i];
            var n = sn.Note;
            var relStart = Math.Round(Math.Max(0.0, n.TimeMs - originMs), 2);
            var relEnd = Math.Round(Math.Max(relStart, n.EndMs - originMs), 2);
            double? relSlideStart = n.SlideStartMs.HasValue ? Math.Round(Math.Max(relStart, n.SlideStartMs.Value - originMs), 2) : null;
            double? relSlideEnd = n.SlideEndMs.HasValue ? Math.Round(Math.Max(relSlideStart ?? relStart, n.SlideEndMs.Value - originMs), 2) : null;

            baseNotes.Add(new CompiledGuideNoteState(
                GlobalIndex: i + 1,
                Kind: n.Kind,
                AbsTick: n.AbsTick,
                Measure: n.Measure,
                RelativeTimeMs: relStart,
                RelativeEndMs: relEnd,
                Key: n.Key,
                Button: n.Button,
                TouchArea: n.TouchArea,
                IsBreak: n.IsBreak,
                IsEx: n.IsEx,
                IsEach: n.IsEach,
                HasFirework: n.HasFirework,
                SolvedHand: sn.Hand,
                SolvedHeadHand: sn.HeadHand,
                EffectiveHand: sn.Hand,
                EffectiveHeadHand: sn.HeadHand,
                IsGap: sn.HeadGap || sn.BodyGap,
                SlideStartMs: relSlideStart,
                SlideEndMs: relSlideEnd,
                SlideEndButton: n.SlideEndButton,
                SlideShape: n.SlideShape,
                SlideMidButton: n.SlideMidButton,
                SlideSegments: n.SlideSegments,
                SlideNotation: n.SlideNotation,
                SlideDurationText: n.SlideDurationText,
                SlideIsBreak: n.SlideIsBreak,
                HideStarHead: n.HideStarHead,
                WaitTicks: n.WaitTicks,
                ShootTicks: n.ShootTicks,
                Beat: n.Beat)
            {
                EventId = n.EventId, HeadId = n.HeadId, EventIds = n.EventIds,
                HeadGap = sn.HeadGap, BodyGap = sn.BodyGap
            });
        }

        var defaultTitle = !string.IsNullOrWhiteSpace(request.Title)
            ? request.Title.Trim()
            : BuildDefaultTitle(songTitle, solved.Selection);

        var initialState = new CompiledChartGuideState
        {
            Version = 2,
            Chart = solved.Chart.RawChart.Document?.Key,
            SourceHash = solved.Chart.RawChart.Document?.SourceHash,
            EvidenceId = request.Evidence?.EvidenceId,
            Page = solved.Selection.Page, Pages = solved.Selection.Pages,
            PreviousGroup = solved.Selection.PreviousGroup, NextGroup = solved.Selection.NextGroup,
            TimedOut = solved.TimedOut, Reason = solved.FallbackReason,
            OriginalTier = solved.ConfidenceTier, OriginalBadge = solved.SolverBadge,
            SongId = songIdText,
            SongTitle = songTitle,
            LevelIndex = levelIndex,
            Difficulty = difficulty,
            Level = levelText,
            ChartType = chartType,
            Bpm = bpm,
            CoverPath = request.CoverPath,
            CoverUrl = ResolveCoverUrl(request.CoverUrl, songIdText),
            Title = ClampText(defaultTitle, 60),
            Subtitle = string.IsNullOrWhiteSpace(request.Subtitle) ? null : ClampText(request.Subtitle.Trim(), 72),
            PassageSelector = request.PassageSelector ?? "",
            PassageLabel = solved.Selection.Label,
            PassageRange = solved.Selection.RangeDisplay,
            SongOffsetMs = Math.Round(originMs, 2),
            DurationMs = durationMs,
            StartMeasure = solved.Selection.StartMeasure,
            EndMeasure = solved.Selection.EndMeasure,
            ConfidenceTier = solved.ConfidenceTier,
            SolverBadge = solved.SolverBadge,
            TechniqueTags = solved.TechniqueTags.ToList(),
            Tips = NormalizeTips(request.Tips),
            AppliedPanelSplits = request.PanelSplits?.ToList(),
            Notes = baseNotes
        };

        return BuildCompiledArtifacts(
            initialState,
            request.HandOverrides,
            request.FlipPanels,
            request.PanelSplits,
            request.MaxPanels,
            solved);
    }

    // -------------------------------------------------------------------------
    // 2. Quoted-Card Local Refinement (HandOverrides / FlipPanelHands / PanelSplits / Tips)
    // -------------------------------------------------------------------------

    public static MaiMaiChartGuideCompileResult Refine(
        CompiledChartGuideState previousState,
        MaiMaiChartGuideRefineRequest request)
    {
        ArgumentNullException.ThrowIfNull(previousState);
        ArgumentNullException.ThrowIfNull(request);

        var clonedNotes = previousState.Notes
            .Select(n => request.ResetOverrides
                ? n with { EffectiveHand = n.SolvedHand, EffectiveHeadHand = n.SolvedHeadHand }
                : n)
            .ToList();

        var mergedOverrides = request.ResetOverrides
            ? new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            : new Dictionary<string, string>(previousState.AppliedHandOverrides, StringComparer.OrdinalIgnoreCase);

        var splits = request.PanelSplits is { Count: > 0 }
            ? request.PanelSplits.ToList()
            : (request.ResetOverrides ? null : previousState.AppliedPanelSplits?.ToList());

        var nextState = new CompiledChartGuideState
        {
            Version = previousState.Version,
            Chart = previousState.Chart, SourceHash = previousState.SourceHash, EvidenceId = previousState.EvidenceId,
            Page = previousState.Page, Pages = previousState.Pages,
            PreviousGroup = previousState.PreviousGroup, NextGroup = previousState.NextGroup,
            TimedOut = previousState.TimedOut, Reason = previousState.Reason,
            OriginalTier = previousState.OriginalTier, OriginalBadge = previousState.OriginalBadge,
            SongId = previousState.SongId,
            SongTitle = previousState.SongTitle,
            LevelIndex = previousState.LevelIndex,
            Difficulty = previousState.Difficulty,
            Level = previousState.Level,
            ChartType = previousState.ChartType,
            Bpm = previousState.Bpm,
            CoverPath = previousState.CoverPath,
            CoverUrl = previousState.CoverUrl,
            Title = !string.IsNullOrWhiteSpace(request.Title) ? ClampText(request.Title.Trim(), 60) : previousState.Title,
            Subtitle = request.Subtitle is not null
                ? (string.IsNullOrWhiteSpace(request.Subtitle) ? null : ClampText(request.Subtitle.Trim(), 72))
                : previousState.Subtitle,
            PassageSelector = previousState.PassageSelector,
            PassageLabel = previousState.PassageLabel,
            PassageRange = previousState.PassageRange,
            SongOffsetMs = previousState.SongOffsetMs,
            DurationMs = previousState.DurationMs,
            StartMeasure = previousState.StartMeasure,
            EndMeasure = previousState.EndMeasure,
            ConfidenceTier = previousState.ConfidenceTier,
            SolverBadge = previousState.SolverBadge,
            TechniqueTags = previousState.TechniqueTags.ToList(),
            Tips = request.Tips is not null ? NormalizeTips(request.Tips) : previousState.Tips.ToList(),
            AppliedHandOverrides = mergedOverrides,
            AppliedPanelSplits = splits,
            Notes = clonedNotes
        };

        return BuildCompiledArtifacts(
            nextState,
            request.HandOverrides,
            request.FlipPanels,
            splits,
            request.MaxPanels,
            solvedPassage: null);
    }

    /// <summary>
    ///     Convenience helper that flips all L/R hand assignments in the specified 1-based panel
    ///     (<paramref name="panelNumber1Based" />) while preserving every note faithfully.
    /// </summary>
    public static MaiMaiChartGuideCompileResult FlipPanelHands(
        CompiledChartGuideState previousState,
        int panelNumber1Based)
    {
        ArgumentNullException.ThrowIfNull(previousState);
        return Refine(previousState, new MaiMaiChartGuideRefineRequest
        {
            FlipPanels = [panelNumber1Based]
        });
    }

    // -------------------------------------------------------------------------
    // 3. Elastic Semantic Panel Slicer (4~6 steps, max 1~2 slides per panel, 1~4 panels)
    // -------------------------------------------------------------------------

    public static IReadOnlyList<SemanticPanelSlice> SliceIntoSemanticPanels(
        IReadOnlyList<CompiledGuideNoteState> notes,
        IReadOnlyList<int>? customPanelSplits = null,
        int maxPanels = HardMaxPanels)
    {
        ArgumentNullException.ThrowIfNull(notes);
        if (notes.Count == 0) return [];

        var panelCap = Math.Clamp(maxPanels, 1, HardMaxPanels);

        // Honor explicit user/LLM panel splits first (1-based cumulative cut points, e.g. [8, 16])
        if (customPanelSplits is { Count: > 0 })
        {
            return SliceByExplicitSplits(notes, customPanelSplits, panelCap);
        }

        // Build unbreakable atomic semantic blocks (each-pairs, rotations <= 8, slide clusters <= 2 slides)
        var blocks = BuildAtomicBlocks(notes);
        var totalSlides = notes.Count(n => n.Kind == "slide");
        if (blocks.Count == 1 ||
            (notes.Count <= TargetMaxStepsPerPanel && totalSlides <= PreferredMaxSlidesPerPanel) ||
            panelCap == 1)
        {
            return [CreatePanelSlice(0, notes)];
        }

        var bCount = blocks.Count;
        var prefixCounts = new int[bCount + 1];
        var prefixSlides = new int[bCount + 1];
        for (var i = 0; i < bCount; i++)
        {
            prefixCounts[i + 1] = prefixCounts[i] + blocks[i].Notes.Count;
            prefixSlides[i + 1] = prefixSlides[i] + blocks[i].SlideCount;
        }

        var maxK = Math.Min(panelCap, bCount);
        var bestTotalCost = double.PositiveInfinity;
        var bestCuts = new List<int> { 0, bCount };

        for (var k = 1; k <= maxK; k++)
        {
            var dp = new double[k + 1, bCount + 1];
            var parent = new int[k + 1, bCount + 1];
            for (var p = 0; p <= k; p++)
            {
                for (var j = 0; j <= bCount; j++)
                {
                    dp[p, j] = double.PositiveInfinity;
                    parent[p, j] = -1;
                }
            }

            dp[0, 0] = 0.0;

            for (var p = 1; p <= k; p++)
            {
                for (var end = p; end <= bCount; end++)
                {
                    for (var start = p - 1; start < end; start++)
                    {
                        if (double.IsPositiveInfinity(dp[p - 1, start])) continue;
                        var noteCount = prefixCounts[end] - prefixCounts[start];
                        var slideCount = prefixSlides[end] - prefixSlides[start];
                        var isPureSingleRotation = end - start == 1 && blocks[start].Kind == AtomicKind.Rotation;
                        var panelCost = EvaluatePanelCost(noteCount, slideCount, isPureSingleRotation, notes.Count);
                        var boundaryBonus = start > 0 ? EvaluateCutCost(blocks[start - 1], blocks[start]) : 0.0;
                        var candidate = dp[p - 1, start] + panelCost + boundaryBonus;
                        if (candidate < dp[p, end])
                        {
                            dp[p, end] = candidate;
                            parent[p, end] = start;
                        }
                    }
                }
            }

            if (dp[k, bCount] < bestTotalCost)
            {
                bestTotalCost = dp[k, bCount];
                var cuts = new int[k + 1];
                cuts[k] = bCount;
                var cur = bCount;
                for (var p = k; p >= 1; p--)
                {
                    cur = parent[p, cur];
                    cuts[p - 1] = cur;
                }
                bestCuts = cuts.ToList();
            }
        }

        var slices = new List<SemanticPanelSlice>(bestCuts.Count - 1);
        for (var p = 0; p < bestCuts.Count - 1; p++)
        {
            var panelNotes = new List<CompiledGuideNoteState>();
            for (var b = bestCuts[p]; b < bestCuts[p + 1]; b++)
            {
                panelNotes.AddRange(blocks[b].Notes);
            }

            slices.Add(CreatePanelSlice(p, panelNotes));
        }

        return slices;
    }

    private static List<SemanticPanelSlice> SliceByExplicitSplits(
        IReadOnlyList<CompiledGuideNoteState> notes,
        IReadOnlyList<int> splits,
        int maxPanels)
    {
        var cutPoints = splits
            .Where(x => x > 0 && x < notes.Count)
            .Distinct()
            .OrderBy(x => x)
            .Take(maxPanels - 1)
            .ToList();

        var result = new List<SemanticPanelSlice>(cutPoints.Count + 1);
        var start = 0;
        foreach (var cut in cutPoints)
        {
            if (cut > start)
            {
                result.Add(CreatePanelSlice(result.Count, notes.Skip(start).Take(cut - start).ToList()));
                start = cut;
            }
        }

        if (start < notes.Count)
        {
            result.Add(CreatePanelSlice(result.Count, notes.Skip(start).ToList()));
        }

        return result;
    }

    private static List<AtomicBlock> BuildAtomicBlocks(IReadOnlyList<CompiledGuideNoteState> notes)
    {
        // Step 1: Group simultaneous notes (same AbsTick or <= 2ms apart) into beat events
        var beatGroups = new List<List<CompiledGuideNoteState>>();
        for (var i = 0; i < notes.Count;)
        {
            var group = new List<CompiledGuideNoteState> { notes[i] };
            var j = i + 1;
            while (j < notes.Count && (notes[j].AbsTick == notes[i].AbsTick || Math.Abs(notes[j].RelativeTimeMs - notes[i].RelativeTimeMs) <= 2.0))
            {
                group.Add(notes[j]);
                j++;
            }

            beatGroups.Add(group);
            i = j;
        }

        // Step 2: Merge atomic rotations & active slide wait-window clusters
        var blocks = new List<AtomicBlock>(beatGroups.Count);
        for (var i = 0; i < beatGroups.Count;)
        {
            // Check directional rotation / continuous sweep starting at beatGroups[i]
            if (beatGroups[i].Count == 1 && IsRotationCandidate(beatGroups[i][0]))
            {
                var dir = 0;
                var end = i;
                while (end + 1 < beatGroups.Count &&
                       beatGroups[end + 1].Count == 1 &&
                       IsRotationCandidate(beatGroups[end + 1][0]))
                {
                    var prev = beatGroups[end][0];
                    var cur = beatGroups[end + 1][0];
                    var dt = cur.RelativeTimeMs - prev.RelativeTimeMs;
                    var step = ButtonSignedStep(prev.Button!.Value, cur.Button!.Value);
                    if (dt is <= 1.0 or > 175.0 || Math.Abs(step) != 1 || (dir != 0 && step != dir))
                    {
                        break;
                    }

                    dir = step;
                    end++;
                }

                var runLen = end - i + 1;
                if (runLen >= 4)
                {
                    if (runLen <= MaxRotationBlockSize)
                    {
                        // Keep a single 4..8-key rotation completely intact in one unbreakable block!
                        var rotNotes = new List<CompiledGuideNoteState>(runLen);
                        for (var k = i; k <= end; k++) rotNotes.AddRange(beatGroups[k]);
                        blocks.Add(MakeBlock(rotNotes, AtomicKind.Rotation));
                    }
                    else
                    {
                        // Multi-revolution spin (>8 notes): split cleanly into 4..6 note legs (preferring hand-switch boundaries)
                        var cursor = i;
                        while (cursor <= end)
                        {
                            var remaining = end - cursor + 1;
                            if (remaining <= TargetMaxStepsPerPanel)
                            {
                                var tail = new List<CompiledGuideNoteState>(remaining);
                                for (var k = cursor; k <= end; k++) tail.AddRange(beatGroups[k]);
                                blocks.Add(MakeBlock(tail, AtomicKind.Rotation));
                                break;
                            }

                            var chunkLen = Math.Min(TargetMaxStepsPerPanel, remaining);
                            if (remaining - chunkLen > 0 && remaining - chunkLen < TargetMinStepsPerPanel)
                            {
                                chunkLen = Math.Max(TargetMinStepsPerPanel, remaining / 2);
                            }

                            // Prefer cutting at a hand-switch inside [TargetMinStepsPerPanel..TargetMaxStepsPerPanel]
                            var chosen = chunkLen;
                            for (var len = TargetMinStepsPerPanel; len <= Math.Min(TargetMaxStepsPerPanel, remaining - TargetMinStepsPerPanel); len++)
                            {
                                var aHand = beatGroups[cursor + len - 1][0].EffectiveHand;
                                var bHand = beatGroups[cursor + len][0].EffectiveHand;
                                if (!string.IsNullOrEmpty(aHand) && !string.IsNullOrEmpty(bHand) && aHand != bHand)
                                {
                                    chosen = len;
                                    break;
                                }
                            }

                            var chunk = new List<CompiledGuideNoteState>(chosen);
                            for (var k = cursor; k < cursor + chosen; k++) chunk.AddRange(beatGroups[k]);
                            blocks.Add(MakeBlock(chunk, AtomicKind.Rotation));
                            cursor += chosen;
                        }
                    }

                    i = end + 1;
                    continue;
                }
            }

            // Check active slide wait-window cluster (bind interfering taps inside slide's wait window,
            // strictly capped at <= TargetMaxStepsPerPanel notes AND <= PreferredMaxSlidesPerPanel slides!)
            var currentSlides = beatGroups[i].Where(n => n.Kind == "slide").ToList();
            if (currentSlides.Count > 0)
            {
                var clusterNotes = new List<CompiledGuideNoteState>(beatGroups[i]);
                var slideCount = currentSlides.Count;
                var maxWaitEnd = currentSlides.Max(s => s.SlideStartMs ?? s.RelativeTimeMs);
                var j = i + 1;
                while (j < beatGroups.Count &&
                       beatGroups[j][0].RelativeTimeMs < maxWaitEnd - 5.0 &&
                       clusterNotes.Count + beatGroups[j].Count <= TargetMaxStepsPerPanel)
                {
                    var nextSlides = beatGroups[j].Count(n => n.Kind == "slide");
                    if (slideCount + nextSlides > PreferredMaxSlidesPerPanel)
                    {
                        break;
                    }

                    clusterNotes.AddRange(beatGroups[j]);
                    slideCount += nextSlides;
                    foreach (var extraSlide in beatGroups[j].Where(n => n.Kind == "slide"))
                    {
                        maxWaitEnd = Math.Max(maxWaitEnd, extraSlide.SlideStartMs ?? extraSlide.RelativeTimeMs);
                    }
                    j++;
                }

                blocks.Add(MakeBlock(clusterNotes, AtomicKind.SlideCluster));
                i = j;
                continue;
            }

            blocks.Add(MakeBlock(beatGroups[i], AtomicKind.Normal));
            i++;
        }

        return blocks;
    }

    private static AtomicBlock MakeBlock(List<CompiledGuideNoteState> notes, AtomicKind kind)
    {
        var startMs = notes[0].RelativeTimeMs;
        var endMs = notes.Max(n => n.RelativeEndMs);
        var slideEndMs = notes.Where(n => n.Kind == "slide").Select(n => n.SlideEndMs ?? n.RelativeEndMs).DefaultIfEmpty(endMs).Max();
        var slideCount = notes.Count(n => n.Kind == "slide");
        return new AtomicBlock(
            Notes: notes,
            Kind: kind,
            StartMs: startMs,
            EndMs: endMs,
            ActiveSlideEndMs: slideEndMs,
            FirstMeasure: notes[0].Measure,
            LastMeasure: notes[^1].Measure,
            SlideCount: slideCount);
    }

    private static double EvaluatePanelCost(int count, int slideCount, bool isPureSingleRotation, int totalNotes)
    {
        if (count <= 0) return 1e6;

        // Heavily penalize >= 3 slides in a single panel so slide-heavy passages ALWAYS prefer <= 2 slides/panel
        var slidePenalty = 0.0;
        if (slideCount > PreferredMaxSlidesPerPanel)
        {
            var excessSlides = slideCount - PreferredMaxSlidesPerPanel;
            slidePenalty = 160.0 * excessSlides * excessSlides;
        }
        else if (slideCount == PreferredMaxSlidesPerPanel && count > TargetMaxStepsPerPanel)
        {
            slidePenalty = 12.0;
        }

        if (totalNotes < TargetMinStepsPerPanel) return slidePenalty;

        var effectiveMax = isPureSingleRotation ? MaxRotationBlockSize : TargetMaxStepsPerPanel;
        // Slides carry both a star head and a glowing track, so a 2-slide panel with 2-3 notes is visually full
        var effectiveMin = slideCount >= 2 ? 2 : (slideCount == 1 ? 3 : TargetMinStepsPerPanel);

        if (count >= effectiveMin && count <= effectiveMax)
        {
            var ideal = isPureSingleRotation ? 8.0 : (slideCount >= 2 ? 4.0 : 5.0);
            return slidePenalty + 0.45 * Math.Abs(count - ideal);
        }

        if (count < effectiveMin)
        {
            var diff = effectiveMin - count;
            return slidePenalty + 16.0 * diff * diff;
        }

        var over = count - effectiveMax;
        if (count <= MaxRotationBlockSize)
        {
            return slidePenalty + 12.0 * over * over;
        }

        return slidePenalty + 28.0 * over * over;
    }

    private static double EvaluateCutCost(AtomicBlock left, AtomicBlock right)
    {
        var cost = 0.0;
        var gapMs = right.StartMs - left.EndMs;
        if (gapMs >= 260.0) cost -= 6.5;
        else if (gapMs >= 150.0) cost -= 3.2;

        if (right.FirstMeasure > left.LastMeasure) cost -= 4.8;
        else if (right.Notes[0].Beat != left.Notes[^1].Beat) cost -= 2.4;

        if (left.Kind != right.Kind) cost -= 2.5;
        if (left.ActiveSlideEndMs > right.StartMs + 15.0) cost += 5.5;
        return cost;
    }

    private static bool IsRotationCandidate(CompiledGuideNoteState n) =>
        n.Kind is "tap" or "star" && n.Button.HasValue;

    private static int ButtonSignedStep(int from, int to)
    {
        var d = (to - from + 8) % 8;
        return d > 4 ? d - 8 : d;
    }

    private static SemanticPanelSlice CreatePanelSlice(int panelIdx, IReadOnlyList<CompiledGuideNoteState> notes)
    {
        var startMs = notes.Count > 0 ? notes[0].RelativeTimeMs : 0.0;
        var endMs = notes.Count > 0 ? notes.Max(n => Math.Max(n.RelativeEndMs, n.SlideEndMs ?? n.RelativeTimeMs)) : 0.0;
        var startM = notes.Count > 0 ? notes[0].Measure : 0;
        var endM = notes.Count > 0 ? notes[^1].Measure : 0;
        var startB = notes.Count > 0 ? Math.Max(1, notes[0].Beat) : 1;
        var endB = notes.Count > 0 ? Math.Max(1, notes[^1].Beat) : 1;
        return new SemanticPanelSlice(panelIdx, notes, startMs, endMs, startM, endM, startB, endB);
    }

    // -------------------------------------------------------------------------
    // 4. Artifact Assembly (Apply Overrides -> Spec + Structured Summary)
    // -------------------------------------------------------------------------

    private static MaiMaiChartGuideCompileResult BuildCompiledArtifacts(
        CompiledChartGuideState state,
        IReadOnlyDictionary<string, string>? handOverrides,
        IReadOnlyList<int>? flipPanels,
        IReadOnlyList<int>? panelSplits,
        int maxPanels,
        Ma2SolvedPassage? solvedPassage)
    {
        if (panelSplits?.Any(i => i < 1 || i >= state.Notes.Count ||
                state.Notes[i - 1].AbsTick == state.Notes[i].AbsTick) == true)
            throw new ArgumentOutOfRangeException(nameof(panelSplits), "切点必须位于两组完整起音之间");
        var slices = SliceIntoSemanticPanels(state.Notes, panelSplits, maxPanels);

        // Apply panel flips FIRST so subsequent step-level HandOverrides cleanly take precedence!
        var mutableNotes = state.Notes.ToList();
        var alreadyFlippedNotes = new HashSet<int>();

        if (flipPanels is { Count: > 0 })
        {
            foreach (var p1 in flipPanels)
            {
                if (p1 >= 1 && p1 <= slices.Count)
                {
                    var pIdx = p1 - 1;
                    if (alreadyFlippedNotes.Add(pIdx))
                    {
                        FlipSliceNotes(slices[pIdx], mutableNotes);
                    }
                    state.AppliedHandOverrides[$"panel:{p1}:flip"] = "true";
                }
            }
        }

        if (handOverrides is { Count: > 0 })
        {
            foreach (var kv in handOverrides)
            {
                if (string.IsNullOrWhiteSpace(kv.Key)) continue;
                state.AppliedHandOverrides[kv.Key.Trim()] = kv.Value?.Trim() ?? "";
                ApplySingleOverride(kv.Key.Trim(), kv.Value?.Trim() ?? "", slices, mutableNotes, alreadyFlippedNotes);
            }
        }

        state.Notes = mutableNotes;
        var edited = mutableNotes.Any(n => n.SolvedHand != n.EffectiveHand || n.SolvedHeadHand != n.EffectiveHeadHand);
        state.Basis = edited ? "manual" : state.OriginalTier == Ma2ConfidenceTier.LosslessTimelineOnly ? "timeline" : "planner";
        state.ConfidenceTier = edited ? Ma2ConfidenceTier.PartialWithGaps : state.OriginalTier;
        state.SolverBadge = edited ? "手动改手 · 未复验" : state.OriginalBadge;
        // Re-slice with updated note hands using exact same cuts
        var finalSlices = SliceIntoSemanticPanels(state.Notes, panelSplits, maxPanels);

        var spec = BuildGuideSpec(state, finalSlices);
        state.Spec = spec;

        var summary = BuildStructuredSummary(state, finalSlices);
        var stepCount = spec.Panels.Sum(p => p.Steps.Count);
        var slideCount = spec.Panels.Sum(p => p.Slides.Count);
        var gapCount = state.Notes.Count(n => n.IsGap);

        return new MaiMaiChartGuideCompileResult(
            Spec: spec,
            State: state,
            SolvedPassage: solvedPassage,
            StructuredSummary: summary,
            ConfidenceTier: state.ConfidenceTier,
            SolverBadge: state.SolverBadge,
            TechniqueTags: state.TechniqueTags,
            PanelCount: spec.Panels.Count,
            StepCount: stepCount,
            SlideCount: slideCount,
            GapCount: gapCount);
    }

    /// <summary>
    ///     Applies a single override entry onto <paramref name="mutableNotes" />.
    /// </summary>
    private static void ApplySingleOverride(
        string key,
        string value,
        IReadOnlyList<SemanticPanelSlice> slices,
        List<CompiledGuideNoteState> mutableNotes,
        HashSet<int> alreadyFlippedNotes)
    {
        var kLower = key.ToLowerInvariant();
        var vLower = value.ToLowerInvariant();
        var isFlipVal = vLower is "flip" or "swap" or "invert" or "mirror" or "镜像" or "互换" or "反手" or "交换";

        // 1. "all:flip" or "all" -> "flip" / "L" / "R" / ""
        if (kLower is "all:flip" or "flip_all" || (kLower == "all" && isFlipVal))
        {
            for (var p = 0; p < slices.Count; p++)
            {
                if (alreadyFlippedNotes.Add(p))
                {
                    FlipSliceNotes(slices[p], mutableNotes);
                }
            }
            return;
        }

        if (kLower == "all")
        {
            var hand = ParseOverrideHand(value);
            for (var i = 0; i < mutableNotes.Count; i++)
            {
                mutableNotes[i] = SetNoteHand(mutableNotes[i], hand);
            }
            return;
        }

        // 2. "panel:2:flip" or "p2:flip"
        var panelFlipMatch = PanelFlipKeyRegex().Match(kLower);
        if (panelFlipMatch.Success)
        {
            if (int.TryParse(panelFlipMatch.Groups[1].Value, out var pNum) &&
                pNum >= 1 && pNum <= slices.Count &&
                vLower is not ("false" or "0" or "no"))
            {
                if (alreadyFlippedNotes.Add(pNum - 1))
                {
                    FlipSliceNotes(slices[pNum - 1], mutableNotes);
                }
            }
            return;
        }

        // 3. "panel:2" or "p2" -> "flip" | "L" | "R" | "B" | ""
        var panelOnlyMatch = PanelOnlyKeyRegex().Match(kLower);
        if (panelOnlyMatch.Success)
        {
            if (int.TryParse(panelOnlyMatch.Groups[1].Value, out var pNum) && pNum >= 1 && pNum <= slices.Count)
            {
                var slice = slices[pNum - 1];
                if (isFlipVal)
                {
                    if (alreadyFlippedNotes.Add(pNum - 1))
                    {
                        FlipSliceNotes(slice, mutableNotes);
                    }
                    return;
                }

                var hand = ParseOverrideHand(value);
                foreach (var n in slice.Notes)
                {
                    var idx = n.GlobalIndex - 1;
                    if (idx >= 0 && idx < mutableNotes.Count)
                    {
                        mutableNotes[idx] = SetNoteHand(mutableNotes[idx], hand);
                    }
                }
            }
            else throw new ArgumentOutOfRangeException(nameof(key));
            return;
        }

        // 4. "p2:s1" or "p2:s1-s4" or "p2:s1..4"
        var panelStepMatch = PanelStepKeyRegex().Match(kLower);
        if (panelStepMatch.Success)
        {
            if (int.TryParse(panelStepMatch.Groups[1].Value, out var pNum) &&
                int.TryParse(panelStepMatch.Groups[2].Value, out var sStart) &&
                pNum >= 1 && pNum <= slices.Count)
            {
                var slice = slices[pNum - 1];
                var sEnd = panelStepMatch.Groups[3].Success && int.TryParse(panelStepMatch.Groups[3].Value, out var parsedEnd)
                    ? parsedEnd
                    : sStart;
                if (sEnd < sStart || sStart < 1 || sEnd > slice.Notes.Count)
                    throw new ArgumentOutOfRangeException(nameof(key));

                for (var s = Math.Max(1, sStart); s <= Math.Min(slice.Notes.Count, sEnd); s++)
                {
                    var idx = slice.Notes[s - 1].GlobalIndex - 1;
                    if (idx >= 0 && idx < mutableNotes.Count)
                    {
                        mutableNotes[idx] = isFlipVal
                            ? FlipNoteHands(mutableNotes[idx])
                            : SetNoteHand(mutableNotes[idx], ParseOverrideHand(value));
                    }
                }
            }
            else throw new ArgumentOutOfRangeException(nameof(key));
            return;
        }

        // 5. Global index: "#5", "s5", "n5", "5", "#5-#8"
        var globalMatch = GlobalStepKeyRegex().Match(kLower);
        if (globalMatch.Success && int.TryParse(globalMatch.Groups[1].Value, out var gStart))
        {
            var gEnd = globalMatch.Groups[2].Success && int.TryParse(globalMatch.Groups[2].Value, out var parsedGEnd)
                ? parsedGEnd
                : gStart;
            if (gEnd < gStart || gStart < 1 || gEnd > mutableNotes.Count)
                throw new ArgumentOutOfRangeException(nameof(key));

            for (var g = Math.Max(1, gStart); g <= Math.Min(mutableNotes.Count, gEnd); g++)
            {
                var idx = g - 1;
                mutableNotes[idx] = isFlipVal
                    ? FlipNoteHands(mutableNotes[idx])
                    : SetNoteHand(mutableNotes[idx], ParseOverrideHand(value));
            }
        }
    }

    private static void FlipSliceNotes(SemanticPanelSlice slice, List<CompiledGuideNoteState> mutableNotes)
    {
        foreach (var n in slice.Notes)
        {
            var idx = n.GlobalIndex - 1;
            if (idx >= 0 && idx < mutableNotes.Count)
            {
                mutableNotes[idx] = FlipNoteHands(mutableNotes[idx]);
            }
        }
    }

    private static CompiledGuideNoteState FlipNoteHands(CompiledGuideNoteState note) =>
        note with
        {
            EffectiveHand = FlipHandCode(note.EffectiveHand),
            EffectiveHeadHand = note.EffectiveHeadHand is null ? null : FlipHandCode(note.EffectiveHeadHand)
        };

    private static CompiledGuideNoteState SetNoteHand(CompiledGuideNoteState note, string hand) =>
        note with
        {
            EffectiveHand = hand,
            EffectiveHeadHand = note.Kind == "slide" && !note.HideStarHead ? hand : note.EffectiveHeadHand
        };

    private static string FlipHandCode(string hand) => hand switch
    {
        "L" => "R",
        "R" => "L",
        _ => hand
    };

    private static string ParseOverrideHand(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "";
        return raw.Trim().ToLowerInvariant() switch
        {
            "l" or "left" or "左" or "左手" => "L",
            "r" or "right" or "右" or "右手" => "R",
            "b" or "both" or "双" or "双手" or "双押" => "B",
            "n" or "none" or "blank" or "clear" or "留白" or "空" or "-" => "",
            _ => ""
        };
    }

    private static MaiMaiChartGuideSpec BuildGuideSpec(
        CompiledChartGuideState state,
        IReadOnlyList<SemanticPanelSlice> slices)
    {
        var panels = new List<MaiMaiChartGuidePanel>(slices.Count);
        var displayedNotes = new List<CompiledGuideNoteState>(state.Notes.Count);

        // Use tenth-second timestamps on panel titles when multiple panels fall within the same whole second
        // (or when the entire passage is short / stays within a single measure like Tsunagite bar 28).
        var wholeSecLabels = slices.Select(s => Ma2ToMaiPlayAdapter.FormatMinSec(state.SongOffsetMs + s.StartMs)).ToList();
        var anySharedMeasure = slices.Count > 1 && slices.Select(s => s.StartMeasure).Distinct().Count() < slices.Count;
        var useTenthSec = slices.Count > 1
            ? (wholeSecLabels.Distinct().Count() < wholeSecLabels.Count || state.DurationMs < 4500.0 || anySharedMeasure)
            : (state.DurationMs < 4000.0 ||
               (slices.Count == 1 &&
                Ma2ToMaiPlayAdapter.FormatMinSec(state.SongOffsetMs + slices[0].StartMs) ==
                Ma2ToMaiPlayAdapter.FormatMinSec(state.SongOffsetMs + slices[0].EndMs)));

        for (var pIdx = 0; pIdx < slices.Count; pIdx++)
        {
            var slice = slices[pIdx];
            var steps = new List<MaiMaiChartGuideStep>();
            var slides = new List<MaiMaiChartGuideSlide>();

            // Assign 1-based panel-local Order (simultaneous notes share Order!)
            var orderByTick = new Dictionary<long, int>();
            var nextOrder = 1;
            foreach (var n in slice.Notes)
            {
                if (!orderByTick.ContainsKey(n.AbsTick))
                {
                    orderByTick[n.AbsTick] = nextOrder++;
                }
            }

            // Collect keys covered by non-slide steps so we know when a slide's star head must also be emitted explicitly
            var nonSlideButtonKeys = new HashSet<int>(
                slice.Notes
                    .Where(n => n.Kind != "slide" && n.Button.HasValue)
                    .Select(n => n.Button!.Value));

            var emittedStarHeads = new HashSet<(long Tick, int Btn)>();

            foreach (var n in slice.Notes)
            {
                var ord = orderByTick[n.AbsTick];
                var rendererHand = ToRendererHand(n.EffectiveHand);

                if (n.Kind == "slide")
                {
                    var headHand = ToRendererHand(n.EffectiveHeadHand ?? "");
                    var handSwap = !string.IsNullOrEmpty(n.EffectiveHeadHand) &&
                                   !string.IsNullOrEmpty(n.EffectiveHand) &&
                                   n.EffectiveHeadHand != n.EffectiveHand &&
                                   n.EffectiveHand != "B";
                    var startKey = n.Button ?? 1;
                    var needsExplicitHead = !n.HideStarHead &&
                                            (handSwap || nonSlideButtonKeys.Contains(startKey));

                    if (needsExplicitHead && emittedStarHeads.Add((n.AbsTick, startKey)) && steps.Count < 24)
                    {
                        steps.Add(new MaiMaiChartGuideStep
                        {
                            Key = n.Key,
                            Order = ord,
                            Hand = headHand, EventId = n.HeadId,
                            Kind = n.IsBreak ? "break_star" : "star",
                            IsBreak = n.IsBreak,
                            IsEx = n.IsEx
                        });
                    }

                    if (slides.Count < 12)
                    {
                        var timing = !string.IsNullOrWhiteSpace(n.SlideDurationText)
                            ? n.SlideDurationText
                            : (n.SlideStartMs.HasValue && n.SlideEndMs.HasValue
                                ? $"{Math.Round(n.SlideEndMs.Value - n.SlideStartMs.Value):0}ms"
                                : null);

                        slides.Add(new MaiMaiChartGuideSlide
                        {
                            Notation = n.SlideNotation,
                            StartKey = startKey,
                            EndKey = n.SlideEndButton ?? Ma2SlideGeometry.NormalizeKey(startKey + 4),
                            Shape = n.SlideShape ?? "SI_",
                            MidKey = n.SlideMidButton,
                            Hand = rendererHand, HeadHand = headHand, HeadId = n.HeadId,
                            EventIds = n.EventIds,
                            Timing = timing,
                            Order = ord,
                            IsEach = n.IsEach,
                            IsBreak = n.SlideIsBreak || n.IsBreak,
                            IsEx = n.IsEx,
                            HideStarHead = n.HideStarHead || needsExplicitHead
                        });
                        displayedNotes.Add(n);
                    }
                }
                else
                {
                    if (steps.Count >= 24) continue;
                    var stepKind = n.Kind switch
                    {
                        "tap" when n.IsBreak => "break",
                        "tap" when n.IsEx => "ex",
                        "tap" => "tap",
                        "hold" => "hold",
                        "star" when n.IsBreak => "break_star",
                        "star" => "star",
                        "touch" => "touch",
                        "touch_hold" => "touch_hold",
                        _ => "tap"
                    };

                    steps.Add(new MaiMaiChartGuideStep
                    {
                        Key = n.Key,
                        Order = ord,
                        Hand = rendererHand, EventId = n.EventId,
                        Kind = stepKind,
                        IsBreak = n.IsBreak,
                        IsEx = n.IsEx
                    });
                    displayedNotes.Add(n);
                }
            }

            var panelAbsStartMs = state.SongOffsetMs + slice.StartMs;
            var panelAbsEndMs = state.SongOffsetMs + slice.EndMs;
            var badge = FormatPanelBadge(slices, pIdx);
            var startTimeText = useTenthSec
                ? Ma2ToMaiPlayAdapter.FormatMinSecTenth(panelAbsStartMs)
                : Ma2ToMaiPlayAdapter.FormatMinSec(panelAbsStartMs);
            var endTimeText = useTenthSec
                ? Ma2ToMaiPlayAdapter.FormatMinSecTenth(panelAbsEndMs)
                : Ma2ToMaiPlayAdapter.FormatMinSec(panelAbsEndMs);
            var panelTitle = slices.Count == 1
                ? $"{startTimeText} - {endTimeText}"
                : $"第 {pIdx + 1} 盘 · {startTimeText}";

            var keyPreview = BuildCompactKeyPreview(slice.Notes);
            var hasAssignedHands = state.ConfidenceTier != Ma2ConfidenceTier.LosslessTimelineOnly &&
                                   (steps.Count(s => s.Hand is "L" or "R") + slides.Count(sl => sl.Hand is "L" or "R")) >= 2;
            var hasTouch = steps.Any(s => s.Kind is "touch" or "touch_hold");

            panels.Add(new MaiMaiChartGuidePanel
            {
                Title = panelTitle,
                Subtitle = keyPreview,
                Badge = badge,
                Steps = steps,
                Slides = slides,
                ShowHandPaths = hasAssignedHands,
                ShowTouchGrid = hasTouch
            });
        }

        // Filter TechniqueTags strictly against the final displayed notes!
        var filteredTags = FilterTagsForDisplayedNotes(state.TechniqueTags, displayedNotes);
        state.TechniqueTags = filteredTags;

        var timeline = BuildKeyTimeline(displayedNotes);

        return new MaiMaiChartGuideSpec
        {
            Title = state.Title,
            Subtitle = state.Subtitle ?? state.PassageRange,
            SongTitle = state.SongTitle,
            SongId = state.SongId,
            Difficulty = state.Difficulty,
            LevelIndex = state.LevelIndex,
            Level = string.IsNullOrWhiteSpace(state.Level) ? null : state.Level,
            ChartType = state.ChartType,
            Bpm = state.Bpm > 0 ? state.Bpm : null,
            CoverPath = state.CoverPath,
            SolverBadge = state.SolverBadge,
            Page = state.Page, Pages = state.Pages, ActualRange = state.PassageRange,
            TechniqueTags = filteredTags.Count > 0 ? filteredTags.ToList() : null,
            Panels = panels,
            Timeline = timeline,
            Tips = state.Tips.Take(3).ToList()
        };
    }

    public static string BuildStructuredSummary(
        CompiledChartGuideState state,
        IReadOnlyList<SemanticPanelSlice>? slices = null)
    {
        ArgumentNullException.ThrowIfNull(state);
        slices ??= SliceIntoSemanticPanels(state.Notes, state.AppliedPanelSplits);

        var sb = new StringBuilder(768);
        sb.Append("标题: ").Append(state.Title);
        sb.Append(" | 校验: ").Append(state.SolverBadge);
        if (!string.IsNullOrWhiteSpace(state.PassageRange))
        {
            sb.Append(" | 区间: ").Append(state.PassageRange);
        }

        var meta = new List<string>();
        if (!string.IsNullOrWhiteSpace(state.SongTitle)) meta.Add($"曲目: {state.SongTitle}");
        if (!string.IsNullOrWhiteSpace(state.SongId)) meta.Add($"ID:{state.SongId}");
        if (!string.IsNullOrWhiteSpace(state.ChartType)) meta.Add(state.ChartType);
        if (!string.IsNullOrWhiteSpace(state.Difficulty)) meta.Add(state.Difficulty);
        if (!string.IsNullOrWhiteSpace(state.Level)) meta.Add($"定数:{state.Level}");
        if (state.Bpm > 0) meta.Add($"BPM:{state.Bpm:0.#}");
        if (meta.Count > 0) sb.AppendLine().Append(string.Join(" | ", meta));

        if (state.TechniqueTags.Count > 0)
        {
            sb.AppendLine().Append("手法标签: ").Append(string.Join("、", state.TechniqueTags));
        }

        var gapCount = state.Notes.Count(n => n.IsGap);
        sb.AppendLine().Append($"共 {slices.Count} 盘, 音符 {state.Notes.Count} (留白 {gapCount})");

        for (var pIdx = 0; pIdx < slices.Count; pIdx++)
        {
            var sl = slices[pIdx];
            var panelBadge = FormatPanelBadge(slices, pIdx);
            sb.AppendLine().Append($"盘{pIdx + 1}[{panelBadge}]: ");
            var tokens = new List<string>(Math.Min(sl.Notes.Count, 14));
            for (var sIdx = 0; sIdx < sl.Notes.Count && sIdx < 14; sIdx++)
            {
                var n = sl.Notes[sIdx];
                var hand = n.DisplayHands();
                var body = n.Kind == "slide"
                    ? (n.SlideNotation ?? $"{n.Key}{n.SlideShape}{n.SlideEndButton}")
                    : $"{n.Key}{(n.IsBreak ? "b" : "")}{(n.IsEx ? "x" : "")}{(n.Kind == "hold" ? "h" : "")}";
                tokens.Add($"p{pIdx + 1}:s{sIdx + 1}(#{n.GlobalIndex})={body}[{hand}]");
            }

            if (sl.Notes.Count > 14) tokens.Add($"...(+{sl.Notes.Count - 14})");
            sb.Append(string.Join(", ", tokens));
        }

        if (state.Tips.Count > 0)
        {
            sb.AppendLine().Append("提示: ").Append(string.Join("；", state.Tips));
        }

        return BotCardSnapshotStore.TruncateSummary(sb.ToString(), 3200);
    }

    // -------------------------------------------------------------------------
    // Helpers
    // -------------------------------------------------------------------------

    private static string FormatPanelBadge(IReadOnlyList<SemanticPanelSlice> slices, int panelIndex)
    {
        var slice = slices[panelIndex];
        var sharesMeasureWithAnotherPanel = false;
        for (var i = 0; i < slices.Count; i++)
        {
            if (i == panelIndex) continue;
            var other = slices[i];
            if (other.StartMeasure <= slice.EndMeasure && other.EndMeasure >= slice.StartMeasure)
            {
                sharesMeasureWithAnotherPanel = true;
                break;
            }
        }

        return Ma2ToMaiPlayAdapter.FormatMeasureSpan(
            slice.StartMeasure,
            slice.StartBeat,
            slice.EndMeasure,
            slice.EndBeat,
            forceBeats: slice.StartMeasure == slice.EndMeasure || sharesMeasureWithAnotherPanel);
    }

    private static List<string> FilterTagsForDisplayedNotes(
        IReadOnlyList<string> rawTags,
        IReadOnlyList<CompiledGuideNoteState> displayedNotes)
    {
        if (rawTags.Count == 0 || displayedNotes.Count == 0) return [];

        var slideNotes = displayedNotes.Where(n => n.Kind == "slide").ToList();
        var hasSlide = slideNotes.Count > 0;
        var hasMultiSegmentSlide = slideNotes.Any(n => n.SlideSegments is { Count: > 1 });
        var hasHold = displayedNotes.Any(n => n.Kind == "hold");
        var hasTouch = displayedNotes.Any(n => n.Kind is "touch" or "touch_hold");
        var hasButton = displayedNotes.Any(n => n.Button.HasValue);
        var hasRotation = HasRotationInCompiledNotes(displayedNotes);

        var filtered = new List<string>(rawTags.Count);
        foreach (var tag in rawTags)
        {
            var keep = tag switch
            {
                "单手双星" => slideNotes.Count >= 2,
                "慢星换手" or "防蹭让位" => hasSlide,
                "一笔画" => hasMultiSegmentSlide,
                "长按换手" => hasHold,
                "内外籼米" => hasButton && hasTouch,
                "内屏连划" => hasTouch,
                "接力转圈" or "单手转圈" or "连续转圈" => hasRotation,
                _ => true
            };

            if (keep && !filtered.Contains(tag, StringComparer.Ordinal))
            {
                filtered.Add(tag);
            }
        }

        return filtered;
    }

    private static bool HasRotationInCompiledNotes(IReadOnlyList<CompiledGuideNoteState> notes)
    {
        var btnNotes = notes.Where(n => n.Button.HasValue && n.Kind is "tap" or "star" or "hold").ToList();
        if (btnNotes.Count < 4) return false;

        for (var i = 0; i < btnNotes.Count; i++)
        {
            foreach (var dir in new[] { 1, -1 })
            {
                var lastBtn = btnNotes[i].Button!.Value;
                var lastMs = btnNotes[i].RelativeTimeMs;
                var run = 1;
                for (var j = i + 1; j < btnNotes.Count; j++)
                {
                    var dt = btnNotes[j].RelativeTimeMs - lastMs;
                    if (dt > 180.0) break;
                    if (dt <= 1.0) continue;
                    var step = ButtonSignedStep(lastBtn, btnNotes[j].Button!.Value);
                    if (step == dir)
                    {
                        lastBtn = btnNotes[j].Button!.Value;
                        lastMs = btnNotes[j].RelativeTimeMs;
                        run++;
                        if (run >= 4) return true;
                    }
                }
            }
        }

        return false;
    }

    private static MaiMaiChartGuideTimeline? BuildKeyTimeline(IReadOnlyList<CompiledGuideNoteState> displayedNotes)
    {
        // Only attach a concise ms marker timeline when fast slides (<= 135ms) or long waits (>= 320ms) exist in displayed notes
        var fastSlides = displayedNotes
            .Where(n => n.Kind == "slide" && n.SlideStartMs.HasValue && n.SlideEndMs.HasValue)
            .Select(n => (Note: n, ShootMs: n.SlideEndMs!.Value - n.SlideStartMs!.Value, WaitMs: n.SlideStartMs.Value - n.RelativeTimeMs))
            .Where(x => x.ShootMs <= 135.0 || x.WaitMs >= 320.0)
            .Take(5)
            .ToList();

        if (fastSlides.Count == 0) return null;

        var items = new List<MaiMaiChartGuideTimelineItem>(fastSlides.Count);
        foreach (var (note, shootMs, _) in fastSlides)
        {
            var atStart = note.HideStarHead ? note.EffectiveHand : note.EffectiveHeadHand;
            var hand = atStart is "L" or "R" or "B" ? atStart : null;
            items.Add(new MaiMaiChartGuideTimelineItem
            {
                Time = $"{Math.Round(note.RelativeTimeMs):0}ms",
                TimeMs = Math.Round(note.RelativeTimeMs, 1),
                Label = note.SlideNotation ?? $"{note.Key}-{note.SlideEndButton}",
                Detail = $"{Math.Round(shootMs):0}ms",
                Hand = hand,
                Highlight = shootMs <= 100.0
            });
        }

        return new MaiMaiChartGuideTimeline
        {
            Title = "滑条节奏点",
            Mode = "markers",
            Items = items
        };
    }

    private static string? BuildCompactKeyPreview(IReadOnlyList<CompiledGuideNoteState> notes)
    {
        if (notes.Count is 0 or > 12) return null;
        var parts = new List<string>(notes.Count);
        for (var i = 0; i < notes.Count;)
        {
            var j = i + 1;
            while (j < notes.Count && notes[j].AbsTick == notes[i].AbsTick) j++;
            if (j - i == 1)
            {
                parts.Add(notes[i].Key);
            }
            else
            {
                parts.Add(string.Join("/", notes.Skip(i).Take(j - i).Select(x => x.Key).Distinct()));
            }
            i = j;
        }

        var joined = string.Join("-", parts);
        return joined.Length <= 42 ? joined : null;
    }

    private static string BuildDefaultTitle(string? songTitle, Ma2PassageSelection selection)
    {
        var rangeShort = Ma2ToMaiPlayAdapter.FormatMinSec(selection.StartMs);
        var suffix = selection.MatchedRule switch
        {
            "keyword:尾杀" => "尾杀手序",
            "keyword:转圈" => "转圈手序",
            "keyword:防蹭" => "防蹭手序",
            "keyword:绝赞" => "绝赞段手序",
            "keyword:星星" => "星星段手序",
            "keyword:交互" => "交互段手序",
            "keyword:纵连" => "纵连段手序",
            _ => $"{rangeShort} 手序"
        };

        return string.IsNullOrWhiteSpace(songTitle) ? suffix : $"{songTitle} · {suffix}";
    }

    private static string? ResolveCoverUrl(string? explicitUrl, string? songId)
    {
        if (!string.IsNullOrWhiteSpace(explicitUrl)) return explicitUrl.Trim();
        if (!string.IsNullOrWhiteSpace(songId)) return $"/assets/maimai/cover/{songId}.png";
        return null;
    }

    private static string ToRendererHand(string hand) => hand switch
    {
        "L" => "L",
        "R" => "R",
        "B" => "B",
        _ => "N"
    };

    private static List<string> NormalizeTips(IReadOnlyList<string>? tips)
    {
        if (tips is null || tips.Count == 0) return [];
        return tips
            .Where(t => !string.IsNullOrWhiteSpace(t))
            .Select(t => ClampText(t.Trim(), 90))
            .Take(3)
            .ToList();
    }

    private static string DifficultyFromIndex(int levelIndex) => levelIndex switch
    {
        0 => "BASIC",
        1 => "ADVANCED",
        2 => "EXPERT",
        3 => "MASTER",
        4 => "Re:MASTER",
        _ => "MASTER"
    };

    private static string NormalizeDifficulty(string raw)
    {
        var t = raw.Trim().ToLowerInvariant();
        if (t.Contains("re:") || t.Contains("remas") || t == "白") return "Re:MASTER";
        if (t.Contains("mas") || t == "紫") return "MASTER";
        if (t.Contains("exp") || t == "红") return "EXPERT";
        if (t.Contains("adv") || t == "黄") return "ADVANCED";
        if (t.Contains("bas") || t == "绿") return "BASIC";
        return raw.Trim().ToUpperInvariant();
    }

    private static string ClampText(string text, int maxChars) =>
        text.Length <= maxChars ? text : text[..maxChars];

    [GeneratedRegex(@"^(?:panel|p)\s*[:_]?\s*(\d{1,2})\s*[:_]\s*(?:flip|swap|invert|mirror)$")]
    private static partial Regex PanelFlipKeyRegex();

    [GeneratedRegex(@"^(?:panel|p)\s*[:_]?\s*(\d{1,2})$")]
    private static partial Regex PanelOnlyKeyRegex();

    [GeneratedRegex(@"^(?:panel|p)\s*[:_]?\s*(\d{1,2})\s*[:_]\s*s?(\d{1,3})(?:\s*(?:-|~|\.\.)\s*s?(\d{1,3}))?$")]
    private static partial Regex PanelStepKeyRegex();

    [GeneratedRegex(@"^(?:#|s|n)?(\d{1,4})(?:\s*(?:-|~|\.\.)\s*(?:#|s|n)?(\d{1,4}))?$")]
    private static partial Regex GlobalStepKeyRegex();
}
