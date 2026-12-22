using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using MaiPlay.Core;
using NLog;

namespace Marisa.Plugin.Shared.MaiMaiDx;

public enum Ma2ConfidenceTier
{
    Verified240Hz,
    PartialWithGaps,
    LosslessTimelineOnly
}

public sealed record Ma2MeterPoint(long AbsTick, int Bar, int Tick, int Denominator, int Numerator);

public sealed record Ma2MeasureBoundary(
    int MeasureIndex,
    long StartTick,
    long EndTick,
    double StartMs,
    double EndMs,
    int Numerator,
    int Denominator);

public sealed record Ma2SlideSegmentData(
    int StartButton,
    int EndButton,
    string Shape,
    int? MidButton,
    int WaitTicks,
    int ShootTicks,
    double WaitMs,
    double ShootMs,
    bool IsBreak,
    bool IsChain);

public sealed record Ma2ParsedNote(
    int Index,
    string Kind,
    long AbsTick,
    int Bar,
    int Tick,
    int Measure,
    double TimeMs,
    double EndMs,
    string Key,
    int? Button,
    string? TouchArea,
    bool IsBreak,
    bool IsEx,
    bool IsEach,
    bool HasFirework = false,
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
    int Beat = 1);

public sealed class Ma2ParsedChart
{
    public int Resolution { get; init; } = 384;
    public double DefaultBpm { get; init; } = 120.0;
    public double MainBpm { get; init; } = 120.0;
    public double MinBpm { get; init; } = 120.0;
    public double MaxBpm { get; init; } = 120.0;
    public IReadOnlyList<Ma2BpmPoint> BpmPoints { get; init; } = [];
    public IReadOnlyList<Ma2MeterPoint> MeterPoints { get; init; } = [];
    public IReadOnlyList<Ma2MeasureBoundary> Measures { get; init; } = [];
    public IReadOnlyList<Ma2ParsedNote> Notes { get; init; } = [];
    public Ma2Chart RawChart { get; init; } = new();
    public int TotalBars { get; init; }
    public double DurationMs { get; init; }
    public double DurationSec => Math.Round(DurationMs / 1000.0, 2);

    public double GetBpmAtTick(long absTick) => RawChart.GetBpmAtTick(absTick);

    public double TickToMs(long absTick) => RawChart.TickToMs(absTick);

    public double SpanMs(long startTick, int durationTicks) => RawChart.SpanMs(startTick, durationTicks);

    public int GetMeasureAtTick(long absTick)
    {
        if (Measures.Count == 0)
        {
            return Resolution > 0 ? Math.Max(0, (int)(absTick / Resolution)) : 0;
        }

        var lo = 0;
        var hi = Measures.Count - 1;
        while (lo <= hi)
        {
            var mid = lo + (hi - lo) / 2;
            var m = Measures[mid];
            if (absTick < m.StartTick) hi = mid - 1;
            else if (absTick >= m.EndTick) lo = mid + 1;
            else return m.MeasureIndex;
        }

        return Math.Clamp(lo, 0, Measures.Count - 1);
    }

    public int GetMeasureAtMs(double timeMs)
    {
        if (Measures.Count == 0) return 0;
        var lo = 0;
        var hi = Measures.Count - 1;
        while (lo <= hi)
        {
            var mid = lo + (hi - lo) / 2;
            var m = Measures[mid];
            if (timeMs < m.StartMs) hi = mid - 1;
            else if (timeMs >= m.EndMs) lo = mid + 1;
            else return m.MeasureIndex;
        }

        return Math.Clamp(lo, 0, Measures.Count - 1);
    }

    public int GetBeatAtTick(long absTick, int? measureIndex = null)
    {
        var mIdx = measureIndex ?? GetMeasureAtTick(absTick);
        if (Measures.Count > 0 && mIdx >= 0 && mIdx < Measures.Count)
        {
            var m = Measures[mIdx];
            var beatTicks = Math.Max(1.0, (double)Resolution / Math.Max(1, m.Denominator));
            var relTicks = Math.Max(0L, absTick - m.StartTick);
            var beat = (int)Math.Floor((relTicks + 0.5) / beatTicks) + 1;
            return Math.Clamp(beat, 1, Math.Max(1, m.Numerator));
        }

        var fallbackBeatTicks = Math.Max(1, Resolution / 4);
        var offset = Resolution > 0 ? (int)(Math.Max(0L, absTick) % Resolution) : 0;
        return Math.Clamp(offset / fallbackBeatTicks + 1, 1, 4);
    }

    public double GetPassageBpm(IReadOnlyList<Ma2ParsedNote>? notes)
    {
        if (notes is null || notes.Count == 0) return MainBpm;
        if (BpmPoints.Count <= 1) return GetBpmAtTick(notes[0].AbsTick);

        var counts = new Dictionary<double, int>();
        foreach (var n in notes)
        {
            var key = Math.Round(GetBpmAtTick(n.AbsTick), 2);
            counts[key] = counts.GetValueOrDefault(key) + 1;
        }

        return counts.OrderByDescending(kv => kv.Value).First().Key;
    }
}

public sealed record Ma2PassageSelection(
    double StartMs,
    double EndMs,
    int StartMeasure,
    int EndMeasure,
    string Label,
    string RangeDisplay,
    string MatchedRule,
    IReadOnlyList<Ma2ParsedNote> Notes);

public sealed record Ma2SolvedNote(
    Ma2ParsedNote Note,
    string Hand,
    string? HeadHand,
    bool IsGap,
    string? SolverMethod = null,
    bool IsSweepContinuation = false);

public sealed class Ma2SolveOptions
{
    public TimeSpan Timeout { get; init; } = TimeSpan.FromSeconds(4.5);
    public double WarmupSeconds { get; init; } = 2.5;
    public int BeamWidth { get; init; } = 48;
    public int VerificationCandidates { get; init; } = 4;

    /// <summary>Optional test hook to inject a custom/slow/failing planner.</summary>
    public Func<Chart, HumanPlannerOptions, CancellationToken, HandPlan>? CustomPlanner { get; init; }
}

public sealed record Ma2SolvedPassage(
    Ma2ParsedChart Chart,
    Ma2PassageSelection Selection,
    IReadOnlyList<Ma2SolvedNote> SolvedNotes,
    Ma2ConfidenceTier ConfidenceTier,
    string SolverBadge,
    IReadOnlyList<string> TechniqueTags,
    int GapCount,
    int SolvedNoteCount,
    int TotalTargetNotes,
    double ElapsedMs,
    bool TimedOut = false,
    string? FallbackReason = null);

/// <summary>
///     Stage 4 adapter bridging raw SEGA <c>.ma2</c> chart files directly into <see cref="MaiPlay.Core" />'s
///     240Hz biomechanical <see cref="HumanPlanner" /> solver with exact BPM/MET timing, all 13 official Slide
///     paths, smart passage selection, warmup prefixing, and strict timeout guards.
/// </summary>
public static partial class Ma2ToMaiPlayAdapter
{
    public const int DefaultGuideMaxNotes = 24;

    private const double SliceLeadInSec = 1.0;
    private const double MaxExplicitSpanMs = 26_000.0;
    private const double DefaultSingleTimeWindowMs = 10_000.0;
    private const double DefaultKeywordWindowMs = 9_000.0;
    private const int DefaultGuideTargetNotes = 20;
    private const int DefaultGuideMaxSlides = 8;

    private static readonly Logger Logger = LogManager.GetCurrentClassLogger();

    private static readonly string[] OfficialSlideShapes =
    [
        "SI_", "SCL", "SCR", "SV_", "SLL", "SLR", "SUL", "SUR", "SXL", "SXR", "SSL", "SSR", "SF_"
    ];

    // -------------------------------------------------------------------------
    // 1. Exact .ma2 Parser (BPM_DEF/BPM + MET_DEF/MET + all note/slide opcodes)
    // -------------------------------------------------------------------------

    public static Ma2ParsedChart? TryLoadChart(
        Ma2ChartCatalog catalog,
        long songId,
        int diffIdx,
        out Ma2ManifestSong? manifestSong,
        out Ma2ManifestChart? manifestChart)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        manifestSong = null;
        manifestChart = null;
        if (!catalog.IsAvailable || !catalog.SongsById.TryGetValue(songId, out manifestSong))
        {
            return null;
        }

        manifestChart = manifestSong.Charts.FirstOrDefault(c => c.DiffIdx == diffIdx && c.IsEnable);
        if (manifestChart is null || string.IsNullOrWhiteSpace(manifestChart.File))
        {
            return null;
        }

        // Reuse Ma2ChartCatalog's chart loading when possible; read raw text for MET_DEF/MET fidelity.
        var rawText = TryReadCatalogChartText(catalog, manifestChart);
        if (!string.IsNullOrWhiteSpace(rawText))
        {
            return ParseMa2(rawText);
        }

        var fallback = catalog.LoadChart(songId, diffIdx, out manifestSong, out manifestChart);
        return fallback is not null ? FromMa2Chart(fallback) : null;
    }

    private static string? TryReadCatalogChartText(Ma2ChartCatalog catalog, Ma2ManifestChart manifestChart)
    {
        try
        {
            var field = typeof(Ma2ChartCatalog).GetField("_resolvedRoot", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
            var root = field?.GetValue(catalog) as string;
            if (string.IsNullOrWhiteSpace(root)) return null;
            var fullPath = Path.Combine(root, manifestChart.File.Replace('/', Path.DirectorySeparatorChar));
            return File.Exists(fullPath) ? File.ReadAllText(fullPath) : null;
        }
        catch
        {
            return null;
        }
    }

    public static Ma2ParsedChart ParseMa2(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return new Ma2ParsedChart();
        }

        var resolution = 384;
        var defaultBpm = 120.0;
        var defaultMetDen = 4;
        var defaultMetNum = 4;

        var bpmPoints = new List<Ma2BpmPoint>();
        var meterPoints = new List<Ma2MeterPoint>();
        var rawTaps = new List<Ma2TapNote>();
        var rawHolds = new List<Ma2HoldNote>();
        var rawStars = new List<Ma2StarHead>();
        var rawTouches = new List<Ma2TouchNote>();
        var rawSlides = new List<(long AbsTick, int Bar, int Tick, int StartBtn, int EndBtn, int WaitTicks, int ShootTicks, string Shape, bool IsBreak, bool IsChain)>();

        long maxTick = 0;

        using var reader = new StringReader(text);
        while (reader.ReadLine() is { } line)
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            var parts = line.Split('\t');
            if (parts.Length < 2) continue;

            var op = parts[0].Trim().ToUpperInvariant();
            switch (op)
            {
                case "RESOLUTION":
                    if (int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var res) && res > 0)
                        resolution = res;
                    break;

                case "BPM_DEF":
                    if (TryParseDouble(parts[1], out var defBpm) && defBpm > 0)
                        defaultBpm = defBpm;
                    break;

                case "MET_DEF":
                    if (parts.Length >= 3 &&
                        int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var mDefA) &&
                        int.TryParse(parts[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out var mDefB) &&
                        mDefA > 0 && mDefB > 0)
                    {
                        (defaultMetDen, defaultMetNum) = NormalizeMeterPair(mDefA, mDefB);
                    }
                    break;

                case "BPM":
                    if (parts.Length >= 4 &&
                        int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var bpmBar) &&
                        int.TryParse(parts[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out var bpmTick) &&
                        TryParseDouble(parts[3], out var bpmVal) &&
                        bpmVal > 0)
                    {
                        var abs = (long)bpmBar * resolution + bpmTick;
                        bpmPoints.Add(new Ma2BpmPoint(abs, bpmBar, bpmTick, bpmVal));
                    }
                    break;

                case "MET":
                    if (parts.Length >= 5 &&
                        int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var metBar) &&
                        int.TryParse(parts[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out var metTick) &&
                        int.TryParse(parts[3], NumberStyles.Integer, CultureInfo.InvariantCulture, out var metA) &&
                        int.TryParse(parts[4], NumberStyles.Integer, CultureInfo.InvariantCulture, out var metB) &&
                        metA > 0 && metB > 0)
                    {
                        var (den, num) = NormalizeMeterPair(metA, metB);
                        var abs = (long)metBar * resolution + metTick;
                        meterPoints.Add(new Ma2MeterPoint(abs, metBar, metTick, den, num));
                    }
                    break;

                case "TAP":
                case "NMTAP":
                case "BRK":
                case "BRTAP":
                case "XTP":
                case "EXTAP":
                case "BXT":
                case "BXTAP":
                    if (parts.Length >= 4 && TryParseBarTickPos(parts, resolution, out var tBar, out var tTick, out var tAbs, out var tBtn))
                    {
                        var isBreak = op is "BRK" or "BRTAP" or "BXT" or "BXTAP";
                        var isEx = op is "XTP" or "EXTAP" or "BXT" or "BXTAP";
                        rawTaps.Add(new Ma2TapNote(tAbs, tBar, tTick, tBtn, isBreak, isEx));
                        if (tAbs > maxTick) maxTick = tAbs;
                    }
                    break;

                case "HLD":
                case "NMHLD":
                case "XHO":
                case "EXHLD":
                case "BRH":
                case "BRHLD":
                case "BXH":
                case "BXHLD":
                    if (parts.Length >= 5 &&
                        TryParseBarTickPos(parts, resolution, out var hBar, out var hTick, out var hAbs, out var hBtn) &&
                        int.TryParse(parts[4], NumberStyles.Integer, CultureInfo.InvariantCulture, out var hDur))
                    {
                        hDur = Math.Max(0, hDur);
                        var isBreak = op is "BRH" or "BRHLD" or "BXH" or "BXHLD";
                        var isEx = op is "XHO" or "EXHLD" or "BXH" or "BXHLD";
                        rawHolds.Add(new Ma2HoldNote(hAbs, hBar, hTick, hBtn, hDur, isBreak, isEx));
                        if (hAbs + hDur > maxTick) maxTick = hAbs + hDur;
                    }
                    break;

                case "STR":
                case "NMSTR":
                case "BST":
                case "BRSTR":
                case "XST":
                case "EXSTR":
                case "BXS":
                case "BXSTR":
                    if (parts.Length >= 4 && TryParseBarTickPos(parts, resolution, out var sBar, out var sTick, out var sAbs, out var sBtn))
                    {
                        var isBreak = op is "BST" or "BRSTR" or "BXS" or "BXSTR";
                        var isEx = op is "XST" or "EXSTR" or "BXS" or "BXSTR";
                        rawStars.Add(new Ma2StarHead(sAbs, sBar, sTick, sBtn, isBreak, isEx));
                        if (sAbs > maxTick) maxTick = sAbs;
                    }
                    break;

                case "TTP":
                case "NMTTP":
                    if (parts.Length >= 6 &&
                        TryParseBarTickPos(parts, resolution, out var ttBar, out var ttTick, out var ttAbs, out var ttBtn))
                    {
                        var group = parts[4].Trim().ToUpperInvariant();
                        var fw = parts[5].Trim() == "1";
                        rawTouches.Add(new Ma2TouchNote(ttAbs, ttBar, ttTick, group, ttBtn, 0, fw));
                        if (ttAbs > maxTick) maxTick = ttAbs;
                    }
                    break;

                case "THO":
                case "NMTHO":
                    if (parts.Length >= 7 &&
                        TryParseBarTickPos(parts, resolution, out var thBar, out var thTick, out var thAbs, out var thBtn) &&
                        int.TryParse(parts[4], NumberStyles.Integer, CultureInfo.InvariantCulture, out var thDur))
                    {
                        thDur = Math.Max(0, thDur);
                        var group = parts[5].Trim().ToUpperInvariant();
                        var fw = parts[6].Trim() == "1";
                        rawTouches.Add(new Ma2TouchNote(thAbs, thBar, thTick, group, thBtn, thDur, fw));
                        if (thAbs + thDur > maxTick) maxTick = thAbs + thDur;
                    }
                    break;

                default:
                    if (TryParseSlideOpcode(op, out var shape, out var isBreakSlide, out var isChain) &&
                        parts.Length >= 7 &&
                        TryParseBarTickPos(parts, resolution, out var slBar, out var slTick, out var slAbs, out var slStart) &&
                        int.TryParse(parts[4], NumberStyles.Integer, CultureInfo.InvariantCulture, out var waitTicks) &&
                        int.TryParse(parts[5], NumberStyles.Integer, CultureInfo.InvariantCulture, out var shootTicks) &&
                        int.TryParse(parts[6], NumberStyles.Integer, CultureInfo.InvariantCulture, out var endPos))
                    {
                        waitTicks = Math.Max(0, waitTicks);
                        shootTicks = Math.Max(1, shootTicks);
                        var endBtn = ((endPos % 8) + 8) % 8 + 1;
                        rawSlides.Add((slAbs, slBar, slTick, slStart, endBtn, waitTicks, shootTicks, shape, isBreakSlide, isChain));
                        if (slAbs + waitTicks + shootTicks > maxTick) maxTick = slAbs + waitTicks + shootTicks;
                    }
                    break;
            }
        }

        bpmPoints = bpmPoints
            .OrderBy(b => b.AbsTick)
            .GroupBy(b => b.AbsTick)
            .Select(g => g.Last())
            .ToList();
        if (bpmPoints.Count == 0)
        {
            bpmPoints.Add(new Ma2BpmPoint(0, 0, 0, defaultBpm));
        }

        meterPoints = meterPoints
            .OrderBy(m => m.AbsTick)
            .GroupBy(m => m.AbsTick)
            .Select(g => g.Last())
            .ToList();
        if (meterPoints.Count == 0)
        {
            meterPoints.Add(new Ma2MeterPoint(0, 0, 0, defaultMetDen, defaultMetNum));
        }
        else if (meterPoints[0].AbsTick > 0)
        {
            meterPoints.Insert(0, new Ma2MeterPoint(0, 0, 0, defaultMetDen, defaultMetNum));
        }

        var tmpChart = new Ma2Chart
        {
            Resolution = resolution,
            DefaultBpm = defaultBpm,
            BpmPoints = bpmPoints
        };

        var slides = new List<Ma2SlideBody>(rawSlides.Count);
        foreach (var s in rawSlides)
        {
            var waitMs = Math.Round(tmpChart.SpanMs(s.AbsTick, s.WaitTicks), 3);
            var shootMs = Math.Round(tmpChart.SpanMs(s.AbsTick + s.WaitTicks, s.ShootTicks), 3);
            var effBpm = tmpChart.GetBpmAtTick(s.AbsTick + s.WaitTicks);
            slides.Add(new Ma2SlideBody(
                s.AbsTick, s.Bar, s.Tick, s.StartBtn, s.EndBtn,
                s.WaitTicks, s.ShootTicks, s.Shape, s.IsBreak, s.IsChain,
                waitMs, shootMs, effBpm));
        }

        var totalBars = (int)(maxTick / resolution) + 1;
        var durationMs = Math.Round(tmpChart.TickToMs(maxTick), 2);
        var rawChart = new Ma2Chart
        {
            Resolution = resolution,
            DefaultBpm = defaultBpm,
            BpmPoints = bpmPoints,
            Taps = rawTaps,
            Holds = rawHolds,
            Stars = rawStars,
            Touches = rawTouches,
            Slides = slides,
            TotalBars = totalBars,
            DurationSec = Math.Round(durationMs / 1000.0, 1)
        };

        return BuildParsedChart(rawChart, meterPoints, maxTick, durationMs);
    }

    public static Ma2ParsedChart FromMa2Chart(Ma2Chart rawChart)
    {
        ArgumentNullException.ThrowIfNull(rawChart);
        var maxTick = Math.Max(0L, (long)Math.Max(0, rawChart.TotalBars - 1) * rawChart.Resolution);
        foreach (var n in rawChart.Taps) maxTick = Math.Max(maxTick, n.AbsTick);
        foreach (var n in rawChart.Holds) maxTick = Math.Max(maxTick, n.AbsTick + n.DurationTicks);
        foreach (var n in rawChart.Stars) maxTick = Math.Max(maxTick, n.AbsTick);
        foreach (var n in rawChart.Touches) maxTick = Math.Max(maxTick, n.AbsTick + n.DurationTicks);
        foreach (var n in rawChart.Slides) maxTick = Math.Max(maxTick, n.AbsTick + n.WaitTicks + n.ShootTicks);

        var durationMs = Math.Round(rawChart.TickToMs(maxTick), 2);
        var meterPoints = new List<Ma2MeterPoint> { new(0, 0, 0, 4, 4) };
        return BuildParsedChart(rawChart, meterPoints, maxTick, durationMs);
    }

    private static Ma2ParsedChart BuildParsedChart(
        Ma2Chart rawChart,
        List<Ma2MeterPoint> meterPoints,
        long maxTick,
        double durationMs)
    {
        var measures = BuildMeasureBoundaries(rawChart, meterPoints, maxTick);
        var parsed = new Ma2ParsedChart
        {
            Resolution = rawChart.Resolution,
            DefaultBpm = rawChart.DefaultBpm,
            BpmPoints = rawChart.BpmPoints,
            MeterPoints = meterPoints,
            Measures = measures,
            RawChart = rawChart,
            TotalBars = rawChart.TotalBars,
            DurationMs = durationMs
        };

        // Compute BPM summary
        var minBpm = rawChart.BpmPoints.Count > 0 ? rawChart.BpmPoints.Min(b => b.Bpm) : rawChart.DefaultBpm;
        var maxBpm = rawChart.BpmPoints.Count > 0 ? rawChart.BpmPoints.Max(b => b.Bpm) : rawChart.DefaultBpm;
        var mainBpm = ComputeMainBpm(rawChart, maxTick);

        // Chain CN* slides onto parent non-chain slides
        var nonChainSlides = rawChart.Slides.Where(s => !s.IsChain).OrderBy(s => s.AbsTick).ThenBy(s => s.StartButton).ToList();
        var chainSlides = rawChart.Slides.Where(s => s.IsChain).OrderBy(s => s.AbsTick).ThenBy(s => s.StartButton).ToList();

        var chainLookup = new Dictionary<(long Tick, int Btn), Queue<Ma2SlideBody>>();
        foreach (var cs in chainSlides)
        {
            var key = (cs.AbsTick, cs.StartButton);
            if (!chainLookup.TryGetValue(key, out var q)) chainLookup[key] = q = new Queue<Ma2SlideBody>();
            q.Enqueue(cs);
        }

        var slideChains = new List<(Ma2SlideBody Head, List<Ma2SlideBody> Tail)>(nonChainSlides.Count);
        foreach (var head in nonChainSlides)
        {
            var tail = new List<Ma2SlideBody>();
            var curEndTick = head.AbsTick + head.WaitTicks + head.ShootTicks;
            var curEndBtn = head.EndButton;
            while (TryDequeueChain(chainLookup, curEndTick, curEndBtn, out var next))
            {
                tail.Add(next);
                curEndTick = next.AbsTick + next.WaitTicks + next.ShootTicks;
                curEndBtn = next.EndButton;
            }

            slideChains.Add((head, tail));
        }

        // Handle any orphan CN* slides gracefully (so no slide data is ever dropped)
        foreach (var q in chainLookup.Values)
        {
            while (q.Count > 0)
            {
                var orphan = q.Dequeue();
                slideChains.Add((orphan, []));
            }
        }

        // Index star heads by (AbsTick, Button)
        var starMap = new Dictionary<(long Tick, int Btn), Ma2StarHead>();
        foreach (var st in rawChart.Stars)
        {
            starMap[(st.AbsTick, st.Button)] = st;
        }

        var draftNotes = new List<Ma2ParsedNote>(
            rawChart.Taps.Count + rawChart.Holds.Count + rawChart.Touches.Count + rawChart.Stars.Count + slideChains.Count);

        foreach (var t in rawChart.Taps)
        {
            var timeMs = Math.Round(rawChart.TickToMs(t.AbsTick), 2);
            var measure = parsed.GetMeasureAtTick(t.AbsTick);
            draftNotes.Add(new Ma2ParsedNote(
                Index: 0,
                Kind: "tap",
                AbsTick: t.AbsTick,
                Bar: t.Bar,
                Tick: t.Tick,
                Measure: measure,
                TimeMs: timeMs,
                EndMs: timeMs,
                Key: t.Button.ToString(CultureInfo.InvariantCulture),
                Button: t.Button,
                TouchArea: null,
                IsBreak: t.IsBreak,
                IsEx: t.IsEx,
                IsEach: false,
                Beat: parsed.GetBeatAtTick(t.AbsTick, measure)));
        }

        foreach (var h in rawChart.Holds)
        {
            var timeMs = Math.Round(rawChart.TickToMs(h.AbsTick), 2);
            var endMs = Math.Round(rawChart.TickToMs(h.AbsTick + h.DurationTicks), 2);
            var measure = parsed.GetMeasureAtTick(h.AbsTick);
            draftNotes.Add(new Ma2ParsedNote(
                Index: 0,
                Kind: "hold",
                AbsTick: h.AbsTick,
                Bar: h.Bar,
                Tick: h.Tick,
                Measure: measure,
                TimeMs: timeMs,
                EndMs: Math.Max(timeMs, endMs),
                Key: h.Button.ToString(CultureInfo.InvariantCulture),
                Button: h.Button,
                TouchArea: null,
                IsBreak: h.IsBreak,
                IsEx: h.IsEx,
                IsEach: false,
                Beat: parsed.GetBeatAtTick(h.AbsTick, measure)));
        }

        foreach (var tt in rawChart.Touches)
        {
            var area = NormalizeTouchArea(tt.SensorGroup, tt.Button);
            var timeMs = Math.Round(rawChart.TickToMs(tt.AbsTick), 2);
            var endMs = tt.DurationTicks > 0 ? Math.Round(rawChart.TickToMs(tt.AbsTick + tt.DurationTicks), 2) : timeMs;
            var measure = parsed.GetMeasureAtTick(tt.AbsTick);
            draftNotes.Add(new Ma2ParsedNote(
                Index: 0,
                Kind: tt.DurationTicks > 0 ? "touch_hold" : "touch",
                AbsTick: tt.AbsTick,
                Bar: tt.Bar,
                Tick: tt.Tick,
                Measure: measure,
                TimeMs: timeMs,
                EndMs: Math.Max(timeMs, endMs),
                Key: area,
                Button: null,
                TouchArea: area,
                IsBreak: false,
                IsEx: false,
                IsEach: false,
                HasFirework: tt.HasFirework,
                Beat: parsed.GetBeatAtTick(tt.AbsTick, measure)));
        }

        var usedStars = new HashSet<(long Tick, int Btn)>();
        var slidesByHead = slideChains.GroupBy(sc => (sc.Head.AbsTick, sc.Head.StartButton));
        foreach (var group in slidesByHead)
        {
            var hasStar = starMap.TryGetValue(group.Key, out var star);
            if (hasStar) usedStars.Add(group.Key);

            var branchIndex = 0;
            foreach (var (head, tail) in group)
            {
                var timeMs = Math.Round(rawChart.TickToMs(head.AbsTick), 2);
                var slideStartTick = head.AbsTick + head.WaitTicks;
                var totalShootTicks = head.ShootTicks + tail.Sum(x => x.ShootTicks);
                var slideStartMs = Math.Round(rawChart.TickToMs(slideStartTick), 2);
                var slideEndMs = Math.Round(rawChart.TickToMs(slideStartTick + totalShootTicks), 2);

                var segments = new List<Ma2SlideSegmentData>(1 + tail.Count)
                {
                    ToSegmentData(head)
                };
                foreach (var seg in tail)
                {
                    segments.Add(ToSegmentData(seg));
                }

                var hideHead = !hasStar || head.IsChain || branchIndex > 0;
                var headBreak = hasStar && star!.IsBreak;
                var headEx = hasStar && star!.IsEx;
                var slideBreak = head.IsBreak || tail.Any(x => x.IsBreak);
                var durText = Ma2ChartParser.FormatDurationFraction(totalShootTicks, rawChart.Resolution);
                var notation = BuildSimaiSlideNotation(head.StartButton, headBreak, headEx, slideBreak, hideHead, segments, durText);
                var measure = parsed.GetMeasureAtTick(head.AbsTick);

                draftNotes.Add(new Ma2ParsedNote(
                    Index: 0,
                    Kind: "slide",
                    AbsTick: head.AbsTick,
                    Bar: head.Bar,
                    Tick: head.Tick,
                    Measure: measure,
                    TimeMs: timeMs,
                    EndMs: Math.Max(slideStartMs, slideEndMs),
                    Key: head.StartButton.ToString(CultureInfo.InvariantCulture),
                    Button: head.StartButton,
                    TouchArea: null,
                    IsBreak: headBreak,
                    IsEx: headEx,
                    IsEach: false,
                    SlideStartMs: slideStartMs,
                    SlideEndMs: Math.Max(slideStartMs + 1.0, slideEndMs),
                    SlideEndButton: segments[^1].EndButton,
                    SlideShape: head.Shape,
                    SlideMidButton: segments[0].MidButton,
                    SlideSegments: segments,
                    SlideNotation: notation,
                    SlideDurationText: durText,
                    SlideIsBreak: slideBreak,
                    HideStarHead: hideHead,
                    WaitTicks: head.WaitTicks,
                    ShootTicks: totalShootTicks,
                    Beat: parsed.GetBeatAtTick(head.AbsTick, measure)));

                branchIndex++;
            }
        }

        // Slide-less stars ($)
        foreach (var st in rawChart.Stars)
        {
            if (usedStars.Contains((st.AbsTick, st.Button))) continue;
            var timeMs = Math.Round(rawChart.TickToMs(st.AbsTick), 2);
            var measure = parsed.GetMeasureAtTick(st.AbsTick);
            draftNotes.Add(new Ma2ParsedNote(
                Index: 0,
                Kind: "star",
                AbsTick: st.AbsTick,
                Bar: st.Bar,
                Tick: st.Tick,
                Measure: measure,
                TimeMs: timeMs,
                EndMs: timeMs,
                Key: st.Button.ToString(CultureInfo.InvariantCulture),
                Button: st.Button,
                TouchArea: null,
                IsBreak: st.IsBreak,
                IsEx: st.IsEx,
                IsEach: false,
                Beat: parsed.GetBeatAtTick(st.AbsTick, measure)));
        }

        // Sort deterministically & compute Each flags
        draftNotes.Sort((a, b) =>
        {
            var cmp = a.AbsTick.CompareTo(b.AbsTick);
            if (cmp != 0) return cmp;
            var kindOrdA = a.Kind == "slide" ? 1 : 0;
            var kindOrdB = b.Kind == "slide" ? 1 : 0;
            cmp = kindOrdA.CompareTo(kindOrdB);
            if (cmp != 0) return cmp;
            cmp = string.CompareOrdinal(a.Key, b.Key);
            if (cmp != 0) return cmp;
            return (a.SlideEndButton ?? 0).CompareTo(b.SlideEndButton ?? 0);
        });

        var headCountByTick = new Dictionary<long, int>();
        var slideCountByTick = new Dictionary<long, int>();
        foreach (var n in draftNotes)
        {
            if (n.Kind != "slide" || !n.HideStarHead)
            {
                headCountByTick[n.AbsTick] = headCountByTick.GetValueOrDefault(n.AbsTick) + 1;
            }

            if (n.Kind == "slide")
            {
                slideCountByTick[n.AbsTick] = slideCountByTick.GetValueOrDefault(n.AbsTick) + 1;
            }
        }

        var finalNotes = new List<Ma2ParsedNote>(draftNotes.Count);
        for (var i = 0; i < draftNotes.Count; i++)
        {
            var n = draftNotes[i];
            var isEach = n.Kind == "slide"
                ? slideCountByTick.GetValueOrDefault(n.AbsTick) >= 2 ||
                  (!n.HideStarHead && headCountByTick.GetValueOrDefault(n.AbsTick) >= 2)
                : headCountByTick.GetValueOrDefault(n.AbsTick) >= 2;
            finalNotes.Add(n with { Index = i, IsEach = isEach });
        }

        return new Ma2ParsedChart
        {
            Resolution = rawChart.Resolution,
            DefaultBpm = rawChart.DefaultBpm,
            MainBpm = Math.Round(mainBpm, 2),
            MinBpm = Math.Round(minBpm, 2),
            MaxBpm = Math.Round(maxBpm, 2),
            BpmPoints = rawChart.BpmPoints,
            MeterPoints = meterPoints,
            Measures = measures,
            Notes = finalNotes,
            RawChart = rawChart,
            TotalBars = rawChart.TotalBars,
            DurationMs = durationMs
        };
    }

    private static List<Ma2MeasureBoundary> BuildMeasureBoundaries(
        Ma2Chart chart,
        List<Ma2MeterPoint> meterPoints,
        long maxTick)
    {
        var boundaries = new List<Ma2MeasureBoundary>();
        var res = Math.Max(1, chart.Resolution);
        var mpIdx = 0;
        var curDen = meterPoints.Count > 0 ? meterPoints[0].Denominator : 4;
        var curNum = meterPoints.Count > 0 ? meterPoints[0].Numerator : 4;
        long curTick = 0;
        var measureIdx = 0;
        var endLimit = Math.Max(maxTick, res);

        while (curTick <= endLimit && measureIdx < 4096)
        {
            while (mpIdx < meterPoints.Count && meterPoints[mpIdx].AbsTick <= curTick)
            {
                curDen = Math.Max(1, meterPoints[mpIdx].Denominator);
                curNum = Math.Max(1, meterPoints[mpIdx].Numerator);
                mpIdx++;
            }

            var barTicks = Math.Max(1L, (long)Math.Round(res * (double)curNum / curDen));
            var nextTick = curTick + barTicks;
            if (mpIdx < meterPoints.Count && meterPoints[mpIdx].AbsTick > curTick && meterPoints[mpIdx].AbsTick < nextTick)
            {
                nextTick = meterPoints[mpIdx].AbsTick;
            }
            if (nextTick <= curTick)
            {
                nextTick = curTick + Math.Max(1L, barTicks);
            }

            boundaries.Add(new Ma2MeasureBoundary(
                MeasureIndex: measureIdx,
                StartTick: curTick,
                EndTick: nextTick,
                StartMs: Math.Round(chart.TickToMs(curTick), 2),
                EndMs: Math.Round(chart.TickToMs(nextTick), 2),
                Numerator: curNum,
                Denominator: curDen));

            curTick = nextTick;
            measureIdx++;
        }

        return boundaries;
    }

    private static double ComputeMainBpm(Ma2Chart chart, long maxTick)
    {
        if (chart.BpmPoints.Count == 0) return chart.DefaultBpm;
        if (chart.BpmPoints.Count == 1) return chart.BpmPoints[0].Bpm;

        var endTick = Math.Max(maxTick, (long)chart.TotalBars * chart.Resolution);
        var spans = new Dictionary<double, long>();
        for (var i = 0; i < chart.BpmPoints.Count; i++)
        {
            var start = chart.BpmPoints[i].AbsTick;
            var end = i + 1 < chart.BpmPoints.Count ? chart.BpmPoints[i + 1].AbsTick : endTick;
            var span = Math.Max(0, end - start);
            var key = Math.Round(chart.BpmPoints[i].Bpm, 2);
            spans[key] = spans.GetValueOrDefault(key) + span;
        }

        return spans.OrderByDescending(kv => kv.Value).First().Key;
    }

    // -------------------------------------------------------------------------
    // 2. Smart Passage Selector (time / measure / feature keyword)
    // -------------------------------------------------------------------------

    public static Ma2PassageSelection SelectPassage(
        Ma2ParsedChart chart,
        string? selector = null,
        double defaultWindowSec = 9.0)
    {
        ArgumentNullException.ThrowIfNull(chart);
        if (chart.Notes.Count == 0)
        {
            return new Ma2PassageSelection(0, 0, 0, 0, "空谱面", "0:00 - 0:00", "empty", []);
        }

        var trimmed = (selector ?? "").Trim();
        var windowMs = Math.Clamp(defaultWindowSec * 1000.0, 3500.0, 16_000.0);

        // 1. Explicit time range: "1:18-1:28", "0:45~0:55", "78s-88s", "1:18 到 1:28"
        if (TryParseTimeRange(trimmed, out var startMs, out var endMs))
        {
            if (endMs < startMs) (startMs, endMs) = (endMs, startMs);
            if (endMs - startMs < 1000.0) endMs = startMs + 6000.0;
            if (endMs - startMs > MaxExplicitSpanMs) endMs = startMs + MaxExplicitSpanMs;
            return FinalizeSelection(chart, startMs, endMs, label: null, matchedRule: "time_range", clampByDensity: false);
        }

        // 2. Single explicit timestamp: "1:18", "约1:18", "78s", "78秒"
        if (TryParseSingleTime(trimmed, out var pointMs))
        {
            var s = Math.Max(0, pointMs - 250.0);
            var e = Math.Min(chart.DurationMs + 500.0, s + Math.Max(windowMs, DefaultSingleTimeWindowMs));
            return FinalizeSelection(chart, s, e, label: $"约{FormatMinSec(pointMs)}附近", matchedRule: "time_point", clampByDensity: true);
        }

        // 3. Measure range / single measure: "#40", "#40-#48", "m40-m48", "第40小节", "第40-48小节"
        if (TryParseMeasureSelector(trimmed, out var mStart, out var mEnd))
        {
            var maxIdx = Math.Max(0, chart.Measures.Count - 1);
            mStart = Math.Clamp(mStart, 0, maxIdx);
            if (mEnd.HasValue)
            {
                var endIdx = Math.Clamp(Math.Max(mStart, mEnd.Value), 0, maxIdx);
                var sMs = chart.Measures.Count > 0 ? chart.Measures[mStart].StartMs : 0;
                var eMs = chart.Measures.Count > 0 ? Math.Max(sMs + 10.0, chart.Measures[endIdx].EndMs - 2.0) : chart.DurationMs;
                if (eMs - sMs > MaxExplicitSpanMs) eMs = sMs + MaxExplicitSpanMs;
                return FinalizeSelection(chart, sMs, eMs, label: $"第{mStart}-{endIdx}小节", matchedRule: "measure_range", clampByDensity: false);
            }
            else
            {
                // Single measure: take 4 measures or ~windowMs
                var sMs = chart.Measures.Count > 0 ? chart.Measures[mStart].StartMs : 0;
                var endIdx = Math.Min(maxIdx, mStart + 3);
                var eMs = chart.Measures.Count > 0 ? Math.Max(sMs + 10.0, chart.Measures[endIdx].EndMs - 2.0) : sMs + windowMs;
                if (eMs - sMs < 4000.0) eMs = Math.Min(chart.DurationMs + 500.0, sMs + windowMs);
                return FinalizeSelection(chart, sMs, eMs, label: $"第{mStart}小节起", matchedRule: "measure_single", clampByDensity: true);
            }
        }

        // 4. Feature keyword or default peak scoring
        return SelectByKeyword(chart, trimmed, Math.Min(windowMs, DefaultKeywordWindowMs));
    }

    private static Ma2PassageSelection SelectByKeyword(Ma2ParsedChart chart, string rawKeyword, double windowMs)
    {
        var kw = rawKeyword.Trim().ToLowerInvariant();
        var durMs = Math.Max(1.0, chart.DurationMs);

        // Opening / intro
        if (ContainsAny(kw, "开头", "开局", "前奏", "intro", "start"))
        {
            var firstMs = chart.Notes[0].TimeMs;
            return FinalizeSelection(chart, Math.Max(0, firstMs - 200.0), firstMs + windowMs, "开头段", "keyword:开头", clampByDensity: true);
        }

        // Ending / 尾杀 (last 28% of chart)
        if (ContainsAny(kw, "尾杀", "结尾", "最后", "ending", "outro"))
        {
            var floorMs = durMs * 0.72;
            var (s, e) = FindBestScoredWindow(chart, floorMs, durMs, windowMs, n =>
                1.0 + (n.IsBreak ? 1.8 : 0.0) + (n.Kind == "slide" ? 1.4 : 0.0) + (n.IsEach ? 0.5 : 0.0));
            return FinalizeSelection(chart, s, e, "尾杀段", "keyword:尾杀", clampByDensity: true);
        }

        // Mid section
        if (ContainsAny(kw, "中段", "中间", "mid"))
        {
            var (s, e) = FindBestScoredWindow(chart, durMs * 0.32, durMs * 0.68, windowMs, n =>
                1.0 + (n.IsBreak ? 1.5 : 0.0) + (n.Kind == "slide" ? 1.2 : 0.0));
            return FinalizeSelection(chart, s, e, "中段配置", "keyword:中段", clampByDensity: true);
        }

        // Spins / rotations
        if (ContainsAny(kw, "转圈", "加速圈", "变速圈", "大风车", "spin", "rotation"))
        {
            var geom = Ma2ChartParser.AnalyzeGeometricPatterns(chart.RawChart);
            var targetTick = ContainsAny(kw, "加速", "变速") && geom.BestAccelSpinStartTick >= 0
                ? geom.BestAccelSpinStartTick
                : (geom.LongestSpinStartTick >= 0 ? geom.LongestSpinStartTick : geom.BestAccelSpinStartTick);
            if (targetTick >= 0)
            {
                var startMs = Math.Max(0, chart.TickToMs(targetTick) - 5.0);
                return FinalizeSelection(chart, startMs, startMs + windowMs, "转圈段", "keyword:转圈", clampByDensity: true);
            }

            var (s, e) = FindBestRunWindow(chart, windowMs, IsSpinStep);
            return FinalizeSelection(chart, s, e, "转圈/扫键段", "keyword:转圈", clampByDensity: true);
        }

        // Anti-rub slides
        if (ContainsAny(kw, "防蹭", "蹭星", "anti_rub", "antirub"))
        {
            var summary = Ma2ChartParser.ExtractFeatures(0, 0, "", false, chart.RawChart);
            var antiRubBars = Ma2ChartParser.FindPatternBars(chart.RawChart, summary, "anti_rub");
            if (antiRubBars.Count > 0)
            {
                // Pick bar with most nearby anti-rub bars
                var bestBar = antiRubBars
                    .OrderByDescending(b => antiRubBars.Count(x => Math.Abs(x - b) <= 2))
                    .ThenBy(b => b)
                    .First();
                var startMs = Math.Max(0, chart.TickToMs((long)bestBar * chart.Resolution) - 50.0);
                return FinalizeSelection(chart, startMs, startMs + windowMs, "防蹭滑条段", "keyword:防蹭", clampByDensity: true);
            }
        }

        // Slides / stars / wifi / thunder / chain
        if (ContainsAny(kw, "星星", "滑条", "slide", "一笔画", "wifi", "闪电"))
        {
            var preferWifi = kw.Contains("wifi");
            var preferThunder = kw.Contains("闪电");
            var preferChain = kw.Contains("一笔画");
            var (s, e) = FindBestScoredWindow(chart, 0, durMs, windowMs, n =>
            {
                if (n.Kind != "slide") return 0.15;
                var score = 3.0;
                if (preferWifi && n.SlideShape == "SF_") score += 10.0;
                if (preferThunder && n.SlideShape is "SSL" or "SSR") score += 10.0;
                if (preferChain && n.SlideSegments is { Count: > 1 }) score += 10.0;
                if (n.SlideIsBreak || n.IsBreak) score += 1.5;
                return score;
            });
            return FinalizeSelection(chart, s, e, "星星滑条段", "keyword:星星", clampByDensity: true);
        }

        // Breaks / true breaks
        if (ContainsAny(kw, "绝赞", "真绝赞", "break"))
        {
            var trueOnly = kw.Contains("真绝赞");
            var (s, e) = FindBestScoredWindow(chart, 0, durMs, windowMs, n =>
            {
                var isBreak = n.IsBreak || n.SlideIsBreak;
                if (!isBreak) return 0.1;
                if (trueOnly) return !n.IsEx ? 8.0 : 1.0;
                return 6.0;
            });
            return FinalizeSelection(chart, s, e, trueOnly ? "真绝赞段" : "绝赞难点段", "keyword:绝赞", clampByDensity: true);
        }

        // Jacks
        if (ContainsAny(kw, "纵连", "jack"))
        {
            var geom = Ma2ChartParser.AnalyzeGeometricPatterns(chart.RawChart);
            if (geom.LongestJackStartTick >= 0)
            {
                var startMs = Math.Max(0, chart.TickToMs(geom.LongestJackStartTick) - 50.0);
                return FinalizeSelection(chart, startMs, startMs + windowMs, "纵连段", "keyword:纵连", clampByDensity: true);
            }

            var (s, e) = FindBestRunWindow(chart, windowMs, (a, b) => a.Button.HasValue && a.Button == b.Button && b.TimeMs - a.TimeMs is > 1 and <= 200);
            return FinalizeSelection(chart, s, e, "纵连段", "keyword:纵连", clampByDensity: true);
        }

        // Trills / alternating
        if (ContainsAny(kw, "交互", "trill"))
        {
            var geom = Ma2ChartParser.AnalyzeGeometricPatterns(chart.RawChart);
            if (geom.LongestFastTrillStartTick >= 0)
            {
                var startMs = Math.Max(0, chart.TickToMs(geom.LongestFastTrillStartTick) - 50.0);
                return FinalizeSelection(chart, startMs, startMs + windowMs, "交互段", "keyword:交互", clampByDensity: true);
            }

            var (s, e) = FindBestAlternatingWindow(chart, windowMs);
            return FinalizeSelection(chart, s, e, "交互段", "keyword:交互", clampByDensity: true);
        }

        // Touch
        if (ContainsAny(kw, "touch", "内屏", "触屏"))
        {
            var (s, e) = FindBestScoredWindow(chart, 0, durMs, windowMs, n =>
                n.Kind is "touch" or "touch_hold" ? 6.0 : 0.1);
            return FinalizeSelection(chart, s, e, "内屏段", "keyword:内屏", clampByDensity: true);
        }

        // Default / 高潮 / 最难 / 最密
        var ruleName = string.IsNullOrEmpty(kw) ? "default_peak" : $"keyword:{kw}";
        var label = ContainsAny(kw, "高潮", "副歌") ? "高潮难点段" : "最密难点段";
        var (bestS, bestE) = FindBestScoredWindow(chart, 0, durMs, windowMs, n =>
            1.0 + (n.IsBreak || n.SlideIsBreak ? 1.8 : 0.0) + (n.Kind == "slide" ? 1.4 : 0.0) + (n.IsEach ? 0.5 : 0.0));
        return FinalizeSelection(chart, bestS, bestE, label, ruleName, clampByDensity: true);
    }

    private static (double StartMs, double EndMs) FindBestScoredWindow(
        Ma2ParsedChart chart,
        double minStartMs,
        double maxEndMs,
        double windowMs,
        Func<Ma2ParsedNote, double> noteWeight)
    {
        var notes = chart.Notes;
        var startIdx = 0;
        while (startIdx < notes.Count && notes[startIdx].TimeMs < minStartMs) startIdx++;
        if (startIdx >= notes.Count) startIdx = Math.Max(0, notes.Count - 1);

        var endLimitIdx = notes.Count - 1;
        while (endLimitIdx > startIdx && notes[endLimitIdx].TimeMs > maxEndMs) endLimitIdx--;

        if (startIdx > endLimitIdx)
        {
            return (Math.Max(0, minStartMs), Math.Min(chart.DurationMs, minStartMs + windowMs));
        }

        var bestScore = -1.0;
        var bestStart = notes[startIdx].TimeMs;
        var bestEnd = Math.Min(maxEndMs, bestStart + windowMs);

        var right = startIdx;
        var score = 0.0;
        for (var left = startIdx; left <= endLimitIdx; left++)
        {
            var winStart = notes[left].TimeMs;
            var winEnd = winStart + windowMs;
            while (right <= endLimitIdx && notes[right].TimeMs <= winEnd)
            {
                score += noteWeight(notes[right]);
                // High subdivision bonus
                if (right > startIdx && notes[right].TimeMs - notes[right - 1].TimeMs is > 1.0 and <= 95.0)
                {
                    score += 0.6;
                }
                right++;
            }

            if (score > bestScore)
            {
                bestScore = score;
                bestStart = winStart;
                bestEnd = Math.Min(maxEndMs + 250.0, winEnd);
            }

            score -= noteWeight(notes[left]);
            if (left + 1 <= endLimitIdx && notes[left + 1].TimeMs - notes[left].TimeMs is > 1.0 and <= 95.0)
            {
                score -= 0.6;
            }
        }

        return (Math.Max(0, bestStart - 150.0), bestEnd);
    }

    private static (double StartMs, double EndMs) FindBestRunWindow(
        Ma2ParsedChart chart,
        double windowMs,
        Func<Ma2ParsedNote, Ma2ParsedNote, bool> isLink)
    {
        var notes = chart.Notes;
        var bestScore = -1;
        var bestStart = notes[0].TimeMs;
        for (var i = 0; i < notes.Count; i++)
        {
            var score = 0;
            var winEnd = notes[i].TimeMs + windowMs;
            for (var j = i + 1; j < notes.Count && notes[j].TimeMs <= winEnd; j++)
            {
                if (isLink(notes[j - 1], notes[j])) score++;
            }

            if (score > bestScore)
            {
                bestScore = score;
                bestStart = notes[i].TimeMs;
            }
        }

        return (Math.Max(0, bestStart - 200.0), bestStart + windowMs);
    }

    private static (double StartMs, double EndMs) FindBestAlternatingWindow(Ma2ParsedChart chart, double windowMs)
    {
        var notes = chart.Notes;
        var bestScore = -1;
        var bestStart = notes[0].TimeMs;
        for (var i = 0; i < notes.Count; i++)
        {
            var score = 0;
            var winEnd = notes[i].TimeMs + windowMs;
            for (var j = i + 2; j < notes.Count && notes[j].TimeMs <= winEnd; j++)
            {
                if (notes[j].Button.HasValue &&
                    notes[j - 2].Button == notes[j].Button &&
                    notes[j - 1].Button != notes[j].Button &&
                    notes[j].TimeMs - notes[j - 1].TimeMs is > 1 and <= 140)
                {
                    score++;
                }
            }

            if (score > bestScore)
            {
                bestScore = score;
                bestStart = notes[i].TimeMs;
            }
        }

        return (Math.Max(0, bestStart - 200.0), bestStart + windowMs);
    }

    private static bool IsSpinStep(Ma2ParsedNote prev, Ma2ParsedNote cur)
    {
        if (!prev.Button.HasValue || !cur.Button.HasValue) return false;
        var dt = cur.TimeMs - prev.TimeMs;
        if (dt <= 1.0 || dt > 180.0) return false;
        var step = (cur.Button.Value - prev.Button.Value + 8) % 8;
        return step is 1 or 7;
    }

    private static Ma2PassageSelection FinalizeSelection(
        Ma2ParsedChart chart,
        double startMs,
        double endMs,
        string? label,
        string matchedRule,
        bool clampByDensity)
    {
        startMs = Math.Max(0, startMs);
        endMs = Math.Max(startMs + 200.0, Math.Min(chart.DurationMs + 500.0, endMs));

        var allNotes = chart.Notes;
        var selected = allNotes
            .Where(n => n.TimeMs >= startMs - 1.0 && n.TimeMs <= endMs + 1.0)
            .ToList();

        // If user asked for a window that landed in an empty gap, snap forward/backward to nearest notes
        if (selected.Count == 0 && allNotes.Count > 0)
        {
            var nearest = allNotes.OrderBy(n => Math.Abs(n.TimeMs - startMs)).First();
            startMs = Math.Max(0, nearest.TimeMs - 100.0);
            endMs = Math.Min(chart.DurationMs + 500.0, startMs + DefaultKeywordWindowMs);
            selected = allNotes.Where(n => n.TimeMs >= startMs - 1.0 && n.TimeMs <= endMs + 1.0).ToList();
        }

        // Align passage start cleanly on density-clamped selections so we NEVER chop mid-chord or mid-spin!
        if (clampByDensity && selected.Count > 0 && allNotes.Count > 0)
        {
            var firstIdx = selected[0].Index;
            var alignedIdx = AlignPassageStartIndex(chart, allNotes, firstIdx);
            if (alignedIdx != firstIdx && alignedIdx >= 0 && alignedIdx < allNotes.Count)
            {
                var alignedStartMs = allNotes[alignedIdx].TimeMs;
                var spanMs = Math.Max(endMs - startMs, DefaultKeywordWindowMs);
                startMs = alignedStartMs;
                endMs = Math.Min(chart.DurationMs + 500.0, startMs + spanMs);
                selected = allNotes
                    .Where(n => n.Index >= alignedIdx && n.TimeMs <= endMs + 1.0)
                    .ToList();
            }
        }

        // For keyword/single-time selections on dense charts, tighten cleanly to ~20-24 notes (and <= 8 slides across 4 panels)
        // without chopping an each-pair or an active short spin!
        if (clampByDensity && selected.Count > 12)
        {
            var cutIdx = FindCleanDensityCutoff(chart, selected);
            if (cutIdx < selected.Count)
            {
                selected = selected.Take(cutIdx).ToList();
            }
        }

        var requestedEndMs = endMs;
        if (selected.Count > 0)
        {
            var actualStartMs = clampByDensity
                ? selected[0].TimeMs
                : Math.Max(0, Math.Min(startMs, selected[0].TimeMs));
            var lastEndMs = selected.Max(n => Math.Max(n.EndMs, n.SlideEndMs ?? n.TimeMs));
            startMs = Math.Round(actualStartMs, 2);
            var minEndMs = Math.Max(selected[^1].TimeMs + 250.0, lastEndMs + 150.0);
            endMs = Math.Round(clampByDensity ? minEndMs : Math.Max(endMs, minEndMs), 2);
        }

        var startMeasure = selected.Count > 0 && clampByDensity
            ? selected[0].Measure
            : chart.GetMeasureAtMs(startMs);
        var endMeasure = selected.Count > 0 && clampByDensity
            ? selected[^1].Measure
            : Math.Max(selected.Count > 0 ? selected[^1].Measure : startMeasure, chart.GetMeasureAtMs(Math.Max(startMs, requestedEndMs - 1.0)));
        var startBeat = selected.Count > 0 ? selected[0].Beat : 1;
        var endBeat = selected.Count > 0 ? selected[^1].Beat : 1;

        var useTenthSec = (endMs - startMs) < 4000.0 || FormatMinSec(startMs) == FormatMinSec(endMs);
        var rangeText = useTenthSec
            ? $"{FormatMinSecTenth(startMs)} - {FormatMinSecTenth(endMs)}"
            : $"{FormatMinSec(startMs)} - {FormatMinSec(endMs)}";
        var measureSpan = FormatMeasureSpan(startMeasure, startBeat, endMeasure, endBeat, forceBeats: false);
        var finalLabel = string.IsNullOrWhiteSpace(label) ? rangeText : $"{rangeText} · {label}";

        return new Ma2PassageSelection(
            StartMs: startMs,
            EndMs: endMs,
            StartMeasure: startMeasure,
            EndMeasure: endMeasure,
            Label: finalLabel,
            RangeDisplay: $"{rangeText} ({measureSpan})",
            MatchedRule: matchedRule,
            Notes: selected);
    }

    private static int AlignPassageStartIndex(Ma2ParsedChart chart, IReadOnlyList<Ma2ParsedNote> allNotes, int idx)
    {
        if (idx <= 0 || idx >= allNotes.Count) return idx;

        // 1. Never start mid-chord (same AbsTick or <= 2ms apart)
        while (idx > 0 && (allNotes[idx].AbsTick == allNotes[idx - 1].AbsTick ||
                           Math.Abs(allNotes[idx].TimeMs - allNotes[idx - 1].TimeMs) <= 2.0))
        {
            idx--;
        }

        if (idx == 0) return 0;

        // 2. If already cleanly at a beat boundary (e.g., beat 1/2/3/4 tick), keep it!
        if (IsAtBeatBoundary(chart, allNotes[idx])) return idx;

        // 3. Check if we landed mid-spin (adjacent button step from predecessor within <= 180ms,
        //    allowing an interleaved partner note within <= 90ms)
        var prevSpin = FindPrecedingSpinNote(allNotes, idx);
        if (prevSpin < 0) return idx;

        var cursor = idx;
        var stepsBack = 0;
        while (cursor > 0 && stepsBack < 16)
        {
            var prev = FindPrecedingSpinNote(allNotes, cursor);
            if (prev < 0) break;
            cursor = prev;
            stepsBack++;

            // Pull in any simultaneous partner note at the same tick
            while (cursor > 0 && (allNotes[cursor].AbsTick == allNotes[cursor - 1].AbsTick ||
                                  Math.Abs(allNotes[cursor].TimeMs - allNotes[cursor - 1].TimeMs) <= 2.0))
            {
                cursor--;
            }

            if (IsAtBeatBoundary(chart, allNotes[cursor]))
            {
                break;
            }
        }

        return cursor;
    }

    private static int FindPrecedingSpinNote(IReadOnlyList<Ma2ParsedNote> allNotes, int idx)
    {
        var cur = allNotes[idx];
        if (!cur.Button.HasValue) return -1;

        for (var j = idx - 1; j >= Math.Max(0, idx - 3); j--)
        {
            var prev = allNotes[j];
            var dt = cur.TimeMs - prev.TimeMs;
            if (dt > 180.0) break;
            if (dt <= 1.0) continue;
            if (IsSpinStep(prev, cur)) return j;
        }

        return -1;
    }

    private static bool IsAtBeatBoundary(Ma2ParsedChart chart, Ma2ParsedNote note)
    {
        if (chart.Measures.Count > 0 && note.Measure >= 0 && note.Measure < chart.Measures.Count)
        {
            var m = chart.Measures[note.Measure];
            var beatTicks = Math.Max(1L, (long)Math.Round((double)chart.Resolution / Math.Max(1, m.Denominator)));
            var rel = Math.Max(0L, note.AbsTick - m.StartTick);
            return rel % beatTicks == 0;
        }

        var fallbackBeat = Math.Max(1, chart.Resolution / 4);
        return note.AbsTick % fallbackBeat == 0;
    }

    private static int FindCleanDensityCutoff(Ma2ParsedChart chart, List<Ma2ParsedNote> selected)
    {
        var slidesSoFar = 0;
        var rawCut = selected.Count;

        for (var i = 0; i < selected.Count; i++)
        {
            if (selected[i].Kind == "slide") slidesSoFar++;

            // Stop when hitting slide budget (<= 8 slides across 4 panels -> max 2 slides/panel) once we have >= 12 notes
            if (slidesSoFar > DefaultGuideMaxSlides && i >= 10)
            {
                rawCut = i;
                break;
            }

            if (i + 1 >= DefaultGuideTargetNotes)
            {
                rawCut = i + 1;
                break;
            }
        }

        if (rawCut >= selected.Count) return selected.Count;

        var cutIdx = rawCut;
        // Never split simultaneous notes (same tick / <= 2ms)
        while (cutIdx < selected.Count &&
               (selected[cutIdx].AbsTick == selected[cutIdx - 1].AbsTick ||
                Math.Abs(selected[cutIdx].TimeMs - selected[cutIdx - 1].TimeMs) <= 2.0))
        {
            cutIdx++;
        }

        // Allow up to DefaultGuideMaxNotes to finish cleanly at a beat boundary or short spin end
        // without exceeding slide budget
        var currentSlides = selected.Take(cutIdx).Count(n => n.Kind == "slide");
        var maxCut = Math.Min(selected.Count, DefaultGuideMaxNotes);
        while (cutIdx < maxCut && !IsAtBeatBoundary(chart, selected[cutIdx]) &&
               IsSpinStep(selected[cutIdx - 1], selected[cutIdx]))
        {
            if (selected[cutIdx].Kind == "slide" && currentSlides >= DefaultGuideMaxSlides) break;
            if (selected[cutIdx].Kind == "slide") currentSlides++;
            cutIdx++;
        }

        // Re-close any simultaneous each pair right at the boundary
        while (cutIdx < selected.Count &&
               (selected[cutIdx].AbsTick == selected[cutIdx - 1].AbsTick ||
                Math.Abs(selected[cutIdx].TimeMs - selected[cutIdx - 1].TimeMs) <= 2.0))
        {
            cutIdx++;
        }

        return cutIdx;
    }

    // -------------------------------------------------------------------------
    // 3. Build MaiPlay.Core.Chart (+2.5s Warmup Prefix) & All 13 Slide Paths
    // -------------------------------------------------------------------------

    public static SlidePath BuildMaiPlaySlidePath(Ma2ParsedNote slideNote)
    {
        ArgumentNullException.ThrowIfNull(slideNote);
        var rawSegments = slideNote.SlideSegments;
        if (rawSegments is null || rawSegments.Count == 0)
        {
            var s = slideNote.Button ?? 1;
            var e = slideNote.SlideEndButton ?? Ma2SlideGeometry.NormalizeKey(s + 4);
            var seg = BuildSafeMaiPlaySegment(s, e, slideNote.SlideShape ?? "SI_", slideNote.SlideMidButton, allowWifi: true);
            return new SlidePath([seg], [Math.Max(0.02, (slideNote.SlideEndMs ?? slideNote.TimeMs + 200) - (slideNote.SlideStartMs ?? slideNote.TimeMs)) / 1000.0]);
        }

        var allowWifi = rawSegments.Count == 1;
        var segments = new List<SlideSegment>(rawSegments.Count);
        var durations = new List<double?>(rawSegments.Count);

        foreach (var raw in rawSegments)
        {
            var seg = BuildSafeMaiPlaySegment(raw.StartButton, raw.EndButton, raw.Shape, raw.MidButton, allowWifi);
            segments.Add(seg);
            durations.Add(Math.Max(0.01, raw.ShootMs / 1000.0));
        }

        return new SlidePath(segments, durations);
    }

    public static SlideSegment BuildSafeMaiPlaySegment(
        int startButton,
        int endButton,
        string shape,
        int? midButton = null,
        bool allowWifi = true)
    {
        var s = Ma2SlideGeometry.NormalizeKey(startButton);
        var e = Ma2SlideGeometry.NormalizeKey(endButton);
        var diff = (e - s + 8) % 8;
        var upperHalf = s is 1 or 2 or 7 or 8;
        var norm = NormalizeMa2SlideOpcode(shape);

        switch (norm)
        {
            case "SI_":
                if (diff is >= 2 and <= 6) return new SlideSegment("-", s, e);
                if (diff is 1 or 7) return new SlideSegment("^", s, e);
                return new SlideSegment(upperHalf ? ">" : "<", s, e);

            case "SCL": // CCW circle arc
                return new SlideSegment(upperHalf ? "<" : ">", s, e);

            case "SCR": // CW circle arc
                return new SlideSegment(upperHalf ? ">" : "<", s, e);

            case "SV_":
                if (diff == 4) return new SlideSegment("-", s, e);
                if (diff == 0) return new SlideSegment(upperHalf ? ">" : "<", s, e);
                return new SlideSegment("v", s, e);

            case "SLL":
            {
                var via = midButton.HasValue ? Ma2SlideGeometry.NormalizeKey(midButton.Value) : Ma2SlideGeometry.NormalizeKey(s - 2);
                var turn = (via - s + 8) % 8;
                if (turn == 6 && diff is >= 1 and <= 4) return new SlideSegment("V", s, e, via);
                if (turn == 2 && diff >= 4) return new SlideSegment("V", s, e, via);
                if (diff == 4) return new SlideSegment("-", s, e);
                if (diff == 0) return new SlideSegment(upperHalf ? "<" : ">", s, e);
                return new SlideSegment("v", s, e);
            }

            case "SLR":
            {
                var via = midButton.HasValue ? Ma2SlideGeometry.NormalizeKey(midButton.Value) : Ma2SlideGeometry.NormalizeKey(s + 2);
                var turn = (via - s + 8) % 8;
                if (turn == 2 && diff >= 4) return new SlideSegment("V", s, e, via);
                if (turn == 6 && diff is >= 1 and <= 4) return new SlideSegment("V", s, e, via);
                if (diff == 4) return new SlideSegment("-", s, e);
                if (diff == 0) return new SlideSegment(upperHalf ? ">" : "<", s, e);
                return new SlideSegment("v", s, e);
            }

            case "SUL":
                return new SlideSegment("p", s, e);

            case "SUR":
                return new SlideSegment("q", s, e);

            case "SXL":
                return new SlideSegment("pp", s, e);

            case "SXR":
                return new SlideSegment("qq", s, e);

            case "SSL":
                if (diff == 4) return new SlideSegment("s", s, e);
                return diff is >= 2 and <= 6 ? new SlideSegment("-", s, e) : new SlideSegment("^", s, e);

            case "SSR":
                if (diff == 4) return new SlideSegment("z", s, e);
                return diff is >= 2 and <= 6 ? new SlideSegment("-", s, e) : new SlideSegment("^", s, e);

            case "SF_":
                if (allowWifi && diff == 4) return new SlideSegment("w", s, e);
                if (allowWifi) return new SlideSegment("w", s, Ma2SlideGeometry.NormalizeKey(s + 4));
                return diff is >= 2 and <= 6 ? new SlideSegment("-", s, e) : new SlideSegment("^", s, e);

            default:
                return diff is >= 2 and <= 6 ? new SlideSegment("-", s, e) : new SlideSegment(upperHalf ? ">" : "<", s, e);
        }
    }

    public sealed record MaiPlaySliceBuild(
        Chart Chart,
        double OriginChartMs,
        double OriginSliceSec,
        IReadOnlyDictionary<int, (int ParsedNoteIndex, bool IsSlideBody)> NoteIdMap,
        IReadOnlyDictionary<int, int> TargetHeadIds,
        IReadOnlyDictionary<int, int> TargetSlideIds);

    public static MaiPlaySliceBuild BuildMaiPlaySlice(
        Ma2ParsedChart parsedChart,
        Ma2PassageSelection selection,
        double warmupSeconds = 2.5,
        string title = "Slice",
        int difficulty = 5,
        string level = "")
    {
        ArgumentNullException.ThrowIfNull(parsedChart);
        ArgumentNullException.ThrowIfNull(selection);

        var warmupMs = Math.Max(0.0, warmupSeconds) * 1000.0;
        var originChartMs = Math.Max(0.0, selection.StartMs - warmupMs);
        var targetIndices = new HashSet<int>(selection.Notes.Select(n => n.Index));

        var sliceNotes = parsedChart.Notes
            .Where(n => n.TimeMs >= originChartMs - 1.0 && n.TimeMs <= selection.EndMs + 1.0)
            .ToList();

        // Count slides per (AbsTick, Button) to mark double-star heads accurately
        var slideCountAtHead = new Dictionary<(long Tick, int Btn), int>();
        foreach (var n in sliceNotes)
        {
            if (n.Kind == "slide" && n.Button.HasValue)
            {
                var k = (n.AbsTick, n.Button.Value);
                slideCountAtHead[k] = slideCountAtHead.GetValueOrDefault(k) + 1;
            }
        }

        double ToSec(double ms) => SliceLeadInSec + Math.Max(0.0, ms - originChartMs) / 1000.0;

        var rawItems = new List<(ChartNote Note, int ParsedNoteIndex, bool IsSlideBody)>(sliceNotes.Count * 2);

        foreach (var n in sliceNotes)
        {
            var tSec = ToSec(n.TimeMs);
            switch (n.Kind)
            {
                case "tap":
                    rawItems.Add((new ChartNote
                    {
                        Kind = NoteKind.Tap,
                        Time = tSec,
                        StartPosition = n.Button ?? 1,
                        EndPosition = n.Button ?? 1,
                        IsBreak = n.IsBreak,
                        IsEx = n.IsEx,
                        IsEach = n.IsEach
                    }, n.Index, false));
                    break;

                case "hold":
                    rawItems.Add((new ChartNote
                    {
                        Kind = NoteKind.Hold,
                        Time = tSec,
                        Duration = Math.Max(0.01, (n.EndMs - n.TimeMs) / 1000.0),
                        StartPosition = n.Button ?? 1,
                        EndPosition = n.Button ?? 1,
                        IsBreak = n.IsBreak,
                        IsEx = n.IsEx,
                        IsEach = n.IsEach
                    }, n.Index, false));
                    break;

                case "star":
                    rawItems.Add((new ChartNote
                    {
                        Kind = NoteKind.Tap,
                        Time = tSec,
                        StartPosition = n.Button ?? 1,
                        EndPosition = n.Button ?? 1,
                        IsBreak = n.IsBreak,
                        IsEx = n.IsEx,
                        IsEach = n.IsEach,
                        IsStar = true
                    }, n.Index, false));
                    break;

                case "touch":
                    rawItems.Add((new ChartNote
                    {
                        Kind = NoteKind.Touch,
                        Time = tSec,
                        StartPosition = 1,
                        EndPosition = 1,
                        TouchArea = n.TouchArea ?? "C",
                        IsEach = n.IsEach,
                        IsFirework = n.HasFirework
                    }, n.Index, false));
                    break;

                case "touch_hold":
                    rawItems.Add((new ChartNote
                    {
                        Kind = NoteKind.TouchHold,
                        Time = tSec,
                        Duration = Math.Max(0.01, (n.EndMs - n.TimeMs) / 1000.0),
                        StartPosition = 1,
                        EndPosition = 1,
                        TouchArea = n.TouchArea ?? "C",
                        IsEach = n.IsEach,
                        IsFirework = n.HasFirework
                    }, n.Index, false));
                    break;

                case "slide":
                {
                    var startBtn = n.Button ?? 1;
                    var endBtn = n.SlideEndButton ?? Ma2SlideGeometry.NormalizeKey(startBtn + 4);
                    var slideStartSec = ToSec(n.SlideStartMs ?? (n.TimeMs + 250.0));
                    var slideEndSec = ToSec(n.SlideEndMs ?? ((n.SlideStartMs ?? n.TimeMs + 250.0) + 250.0));
                    var shootSec = Math.Max(0.02, slideEndSec - slideStartSec);
                    var slidePath = BuildMaiPlaySlidePath(n);

                    if (!n.HideStarHead)
                    {
                        var isDouble = slideCountAtHead.GetValueOrDefault((n.AbsTick, startBtn)) >= 2;
                        rawItems.Add((new ChartNote
                        {
                            Kind = NoteKind.Tap,
                            Time = tSec,
                            StartPosition = startBtn,
                            EndPosition = startBtn,
                            IsBreak = n.IsBreak,
                            IsEx = n.IsEx,
                            IsEach = n.IsEach,
                            IsStar = true,
                            IsDoubleStar = isDouble
                        }, n.Index, false));
                    }

                    rawItems.Add((new ChartNote
                    {
                        Kind = NoteKind.Slide,
                        Time = tSec,
                        SlideStartTime = Math.Max(tSec, slideStartSec),
                        Duration = shootSec,
                        StartPosition = startBtn,
                        EndPosition = endBtn,
                        IsBreak = n.SlideIsBreak,
                        IsEach = n.IsEach,
                        IsHeadless = n.HideStarHead,
                        SlidePath = slidePath
                    }, n.Index, true));
                    break;
                }
            }
        }

        // Sort strictly by Time (then non-Slide before Slide) and assign sequential 0..Count-1 Ids (required by PlaybackSession!)
        rawItems.Sort((a, b) =>
        {
            var cmp = a.Note.Time.CompareTo(b.Note.Time);
            if (cmp != 0) return cmp;
            var slideA = a.Note.Kind == NoteKind.Slide ? 1 : 0;
            var slideB = b.Note.Kind == NoteKind.Slide ? 1 : 0;
            if (slideA != slideB) return slideA.CompareTo(slideB);
            return a.Note.StartPosition.CompareTo(b.Note.StartPosition);
        });

        // Recompute IsEach cleanly per timestamp group (matching SimaiParser.FinishGroup)
        var headCountsByTime = new Dictionary<long, int>();
        var slideCountsByTime = new Dictionary<long, int>();
        foreach (var item in rawItems)
        {
            var bucket = (long)Math.Round(item.Note.Time * 10000.0);
            if (item.Note.Kind == NoteKind.Slide)
                slideCountsByTime[bucket] = slideCountsByTime.GetValueOrDefault(bucket) + 1;
            else
                headCountsByTime[bucket] = headCountsByTime.GetValueOrDefault(bucket) + 1;
        }

        var finalNotes = new ChartNote[rawItems.Count];
        var noteIdMap = new Dictionary<int, (int ParsedNoteIndex, bool IsSlideBody)>(rawItems.Count);
        var targetHeadIds = new Dictionary<int, int>();
        var targetSlideIds = new Dictionary<int, int>();

        for (var i = 0; i < rawItems.Count; i++)
        {
            var (note, parsedIdx, isSlideBody) = rawItems[i];
            var bucket = (long)Math.Round(note.Time * 10000.0);
            var isEach = note.Kind == NoteKind.Slide
                ? slideCountsByTime.GetValueOrDefault(bucket) > 1
                : headCountsByTime.GetValueOrDefault(bucket) > 1;

            finalNotes[i] = note with { Id = i, IsEach = isEach };
            noteIdMap[i] = (parsedIdx, isSlideBody);

            if (targetIndices.Contains(parsedIdx))
            {
                if (isSlideBody) targetSlideIds[parsedIdx] = i;
                else targetHeadIds[parsedIdx] = i;
            }
        }

        var durationSec = finalNotes.Length == 0
            ? 1.0
            : Math.Max(1.0, finalNotes.Max(n => n.EndTime) + 0.5);

        var maiPlayChart = new Chart(
            Title: title,
            Artist: "",
            Designer: "",
            Difficulty: difficulty,
            Level: level,
            Notes: finalNotes,
            Duration: durationSec)
        {
            BpmRange = (parsedChart.MinBpm, parsedChart.MaxBpm)
        };

        return new MaiPlaySliceBuild(
            Chart: maiPlayChart,
            OriginChartMs: originChartMs,
            OriginSliceSec: SliceLeadInSec,
            NoteIdMap: noteIdMap,
            TargetHeadIds: targetHeadIds,
            TargetSlideIds: targetSlideIds);
    }

    // -------------------------------------------------------------------------
    // 4. Bounded HumanPlanner Execution + Target-Window Hand & Technique Mapping
    // -------------------------------------------------------------------------

    public static async Task<Ma2SolvedPassage> SolvePassageAsync(
        Ma2ParsedChart parsedChart,
        Ma2PassageSelection selection,
        Ma2SolveOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(parsedChart);
        ArgumentNullException.ThrowIfNull(selection);

        options ??= new Ma2SolveOptions();
        var sw = System.Diagnostics.Stopwatch.StartNew();

        if (selection.Notes.Count == 0)
        {
            return new Ma2SolvedPassage(
                parsedChart, selection, [], Ma2ConfidenceTier.LosslessTimelineOnly,
                "无损真谱时间轴", [], 0, 0, 0, 0, false, "所选区间内没有音符");
        }

        MaiPlaySliceBuild slice;
        try
        {
            slice = BuildMaiPlaySlice(parsedChart, selection, options.WarmupSeconds);
        }
        catch (Exception ex)
        {
            Logger.Warn(ex, "Failed to build MaiPlay slice for passage {0}; falling back to lossless timeline", selection.RangeDisplay);
            return BuildLosslessFallback(parsedChart, selection, sw.Elapsed.TotalMilliseconds, timedOut: false, $"谱面切片转换失败：{ex.Message}");
        }

        var plannerOptions = new HumanPlannerOptions
        {
            BeamWidth = Math.Max(4, options.BeamWidth),
            VerificationCandidates = Math.Max(1, options.VerificationCandidates)
        };

        var timeout = options.Timeout > TimeSpan.Zero ? options.Timeout : TimeSpan.FromSeconds(4.5);
        var waitBudget = timeout + TimeSpan.FromMilliseconds(250);
        var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(timeout);

        Task<HandPlan>? solveTask = null;
        HandPlan plan;
        try
        {
            var plannerFunc = options.CustomPlanner ?? HumanPlanner.Plan;
            var token = timeoutCts.Token;
            solveTask = Task.Run(() => plannerFunc(slice.Chart, plannerOptions, token), token);
            plan = await solveTask.WaitAsync(waitBudget, cancellationToken).ConfigureAwait(false);
            timeoutCts.Dispose();
        }
        catch (TimeoutException)
        {
            TryCancelAndDeferDispose(solveTask, timeoutCts);
            Logger.Warn("HumanPlanner timed out after {0}ms on passage {1}; falling back to lossless timeline",
                (int)sw.Elapsed.TotalMilliseconds, selection.RangeDisplay);
            return BuildLosslessFallback(parsedChart, selection, sw.Elapsed.TotalMilliseconds, timedOut: true, "求解超时，已降级为无损真谱时间轴");
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            TryCancelAndDeferDispose(solveTask, timeoutCts);
            Logger.Warn("HumanPlanner cancelled by soft timeout ({0}ms) on passage {1}; falling back to lossless timeline",
                (int)sw.Elapsed.TotalMilliseconds, selection.RangeDisplay);
            return BuildLosslessFallback(parsedChart, selection, sw.Elapsed.TotalMilliseconds, timedOut: true, "求解超时，已降级为无损真谱时间轴");
        }
        catch (OperationCanceledException)
        {
            TryCancelAndDeferDispose(solveTask, timeoutCts);
            throw;
        }
        catch (Exception ex)
        {
            TryCancelAndDeferDispose(solveTask, timeoutCts);
            Logger.Warn(ex, "HumanPlanner threw {0} on passage {1}; falling back to lossless timeline",
                ex.GetType().Name, selection.RangeDisplay);
            return BuildLosslessFallback(parsedChart, selection, sw.Elapsed.TotalMilliseconds, timedOut: false, $"求解异常：{ex.Message}");
        }

        return MapPlanToSolvedPassage(parsedChart, selection, slice, plan, sw.Elapsed.TotalMilliseconds);
    }

    private static void TryCancelAndDeferDispose(Task? task, CancellationTokenSource cts)
    {
        try { cts.Cancel(); }
        catch { /* ignore already-cancelled or disposed */ }

        if (task is null || task.IsCompleted)
        {
            try { cts.Dispose(); }
            catch { /* ignore */ }
            return;
        }

        _ = task.ContinueWith(
            static (completed, state) =>
            {
                _ = completed.Exception; // observe any late fault to prevent UnobservedTaskException
                try { ((CancellationTokenSource)state!).Dispose(); }
                catch { /* ignore */ }
            },
            cts,
            CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
    }

    private static Ma2SolvedPassage MapPlanToSolvedPassage(
        Ma2ParsedChart parsedChart,
        Ma2PassageSelection selection,
        MaiPlaySliceBuild slice,
        HandPlan plan,
        double elapsedMs)
    {
        var strokesByNote = plan.Strokes
            .GroupBy(s => s.NoteId)
            .ToDictionary(g => g.Key, g => g.ToList());
        var coveredByDemand = new Dictionary<int, IReadOnlyList<int>>();
        if (plan.Diagnostics?.CoveredDemands is { Count: > 0 } coveredList)
        {
            foreach (var c in coveredList)
            {
                coveredByDemand[c.DemandId] = c.ActionDemandIds;
            }
        }

        var gapIds = new HashSet<int>(plan.Gaps.Select(g => g.NoteId));
        var missedOrBadIds = new HashSet<int>(
            plan.Results
                .Where(r => PlaybackEvent.KindFor(r.Grade) != PlaybackEventKind.Perfect)
                .Select(r => r.Note.Id));

        var solvedNotes = new List<Ma2SolvedNote>(selection.Notes.Count);
        var targetGapCount = 0;
        var solvedCount = 0;
        var hasSlowSlideHandSwap = false;

        foreach (var note in selection.Notes)
        {
            if (note.Kind == "slide")
            {
                string? headHand = null;
                var headGap = false;
                if (!note.HideStarHead && slice.TargetHeadIds.TryGetValue(note.Index, out var headChartId))
                {
                    (headHand, headGap, _, _) = ResolveChartNoteHand(headChartId, strokesByNote, coveredByDemand, gapIds, missedOrBadIds);
                }

                var slideHand = "";
                var slideGap = true;
                string? slideMethod = null;
                var isSweep = false;
                if (slice.TargetSlideIds.TryGetValue(note.Index, out var slideChartId))
                {
                    (slideHand, slideGap, slideMethod, isSweep) = ResolveChartNoteHand(slideChartId, strokesByNote, coveredByDemand, gapIds, missedOrBadIds);
                }

                // If slide body has an unsolvable gap -> honest blanking!
                var isGap = slideGap || string.IsNullOrEmpty(slideHand);
                var effectiveHand = isGap ? "" : slideHand;
                if (!string.IsNullOrEmpty(headHand) && !string.IsNullOrEmpty(effectiveHand) &&
                    headHand != effectiveHand && effectiveHand != "B")
                {
                    hasSlowSlideHandSwap = true;
                }

                if (isGap || headGap) targetGapCount++;
                if (!isGap) solvedCount++;

                solvedNotes.Add(new Ma2SolvedNote(
                    Note: note,
                    Hand: effectiveHand,
                    HeadHand: headGap ? "" : headHand,
                    IsGap: isGap,
                    SolverMethod: slideMethod,
                    IsSweepContinuation: isSweep));
            }
            else
            {
                var hand = "";
                var isGap = true;
                string? method = null;
                var isSweep = false;
                if (slice.TargetHeadIds.TryGetValue(note.Index, out var chartId))
                {
                    (hand, isGap, method, isSweep) = ResolveChartNoteHand(chartId, strokesByNote, coveredByDemand, gapIds, missedOrBadIds);
                }

                if (isGap || string.IsNullOrEmpty(hand))
                {
                    targetGapCount++;
                    hand = "";
                    isGap = true;
                }
                else
                {
                    solvedCount++;
                }

                solvedNotes.Add(new Ma2SolvedNote(
                    Note: note,
                    Hand: hand,
                    HeadHand: null,
                    IsGap: isGap,
                    SolverMethod: method,
                    IsSweepContinuation: isSweep));
            }
        }

        var total = selection.Notes.Count;
        var gapRatio = total > 0 ? (double)targetGapCount / total : 1.0;

        Ma2ConfidenceTier tier;
        string solverBadge;
        if (total == 0 || solvedCount == 0 || gapRatio > 0.5)
        {
            // Extreme conflict / mostly unsolvable -> honest blanking across entire passage
            tier = Ma2ConfidenceTier.LosslessTimelineOnly;
            solverBadge = "无损真谱时间轴";
            solvedNotes = solvedNotes
                .Select(sn => sn with { Hand = "", HeadHand = sn.Note.Kind == "slide" ? "" : null, IsGap = true })
                .ToList();
        }
        else if ((plan.IsSolved || (plan.IsExecutable && plan.Gaps.Count == 0)) && targetGapCount == 0)
        {
            tier = Ma2ConfidenceTier.Verified240Hz;
            solverBadge = "参考手序 · 240Hz 验证";
        }
        else if (targetGapCount == 0 && plan.Diagnostics?.Movement.Collisions.Count == 0)
        {
            tier = Ma2ConfidenceTier.Verified240Hz;
            solverBadge = "参考手序 · 240Hz 验证";
        }
        else
        {
            tier = Ma2ConfidenceTier.PartialWithGaps;
            solverBadge = "参考手序 · 局部留白";
        }

        var tags = ExtractTechniqueTags(parsedChart, selection, slice, solvedNotes, plan, hasSlowSlideHandSwap);

        return new Ma2SolvedPassage(
            Chart: parsedChart,
            Selection: selection,
            SolvedNotes: solvedNotes,
            ConfidenceTier: tier,
            SolverBadge: solverBadge,
            TechniqueTags: tags,
            GapCount: targetGapCount,
            SolvedNoteCount: tier == Ma2ConfidenceTier.LosslessTimelineOnly ? 0 : solvedCount,
            TotalTargetNotes: total,
            ElapsedMs: Math.Round(elapsedMs, 1),
            TimedOut: false,
            FallbackReason: tier == Ma2ConfidenceTier.LosslessTimelineOnly ? "该段冲突过多，已保留无损真谱留白" : null);
    }

    private static (string Hand, bool IsGap, string? Method, bool IsSweep) ResolveChartNoteHand(
        int chartNoteId,
        Dictionary<int, List<PlannedStroke>> strokesByNote,
        Dictionary<int, IReadOnlyList<int>> coveredByDemand,
        HashSet<int> gapIds,
        HashSet<int> missedOrBadIds)
    {
        if (gapIds.Contains(chartNoteId) || missedOrBadIds.Contains(chartNoteId))
        {
            return ("", true, null, false);
        }

        List<PlannedStroke>? strokes = null;
        if (!strokesByNote.TryGetValue(chartNoteId, out strokes) || strokes.Count == 0)
        {
            // Check MaiPlay.Core indirect coverage (e.g., palm/sweep covering an adjacent demand)
            if (coveredByDemand.TryGetValue(chartNoteId, out var coveringIds) && coveringIds.Count > 0)
            {
                var merged = new List<PlannedStroke>();
                foreach (var cid in coveringIds)
                {
                    if (strokesByNote.TryGetValue(cid, out var covStrokes))
                    {
                        merged.AddRange(covStrokes);
                    }
                }

                strokes = merged;
            }
        }

        if (strokes is null || strokes.Count == 0)
        {
            return ("", true, null, false);
        }

        var hasL = strokes.Any(s => s.Hand == HandSide.Left);
        var hasR = strokes.Any(s => s.Hand == HandSide.Right);
        var hand = hasL && hasR ? "B" : (hasL ? "L" : "R");
        var primary = strokes[0];
        var isSweep = strokes.Any(s => s.SweepFromNoteId.HasValue || s.Technique == HandTechnique.Rotation);
        return (hand, false, primary.Technique.ToString(), isSweep);
    }

    private static Ma2SolvedPassage BuildLosslessFallback(
        Ma2ParsedChart parsedChart,
        Ma2PassageSelection selection,
        double elapsedMs,
        bool timedOut,
        string reason)
    {
        var blankNotes = selection.Notes
            .Select(n => new Ma2SolvedNote(n, "", n.Kind == "slide" ? "" : null, IsGap: true))
            .ToList();

        var fallbackTags = ExtractStructuralTagsOnly(parsedChart, selection);

        return new Ma2SolvedPassage(
            Chart: parsedChart,
            Selection: selection,
            SolvedNotes: blankNotes,
            ConfidenceTier: Ma2ConfidenceTier.LosslessTimelineOnly,
            SolverBadge: "无损真谱时间轴",
            TechniqueTags: fallbackTags,
            GapCount: blankNotes.Count,
            SolvedNoteCount: 0,
            TotalTargetNotes: blankNotes.Count,
            ElapsedMs: Math.Round(elapsedMs, 1),
            TimedOut: timedOut,
            FallbackReason: reason);
    }

    private static List<string> ExtractTechniqueTags(
        Ma2ParsedChart chart,
        Ma2PassageSelection selection,
        MaiPlaySliceBuild slice,
        List<Ma2SolvedNote> solvedNotes,
        HandPlan plan,
        bool hasSlowSlideHandSwap)
    {
        var tags = new List<string>(6);
        void AddTag(string tag)
        {
            if (tags.Count < 4 && !tags.Contains(tag, StringComparer.Ordinal))
                tags.Add(tag);
        }

        // Strict target-window stroke filtering (NEVER leak warmup prefix diagnostics/patterns!)
        var targetHeadIds = new HashSet<int>(slice.TargetHeadIds.Values);
        var targetSlideIds = new HashSet<int>(slice.TargetSlideIds.Values);
        var targetChartIds = new HashSet<int>(targetHeadIds);
        targetChartIds.UnionWith(targetSlideIds);

        var targetStrokes = plan.Strokes
            .Where(s => targetChartIds.Contains(s.NoteId))
            .ToList();
        var targetSlideStrokes = targetStrokes
            .Where(s => targetSlideIds.Contains(s.NoteId))
            .ToList();
        var targetHoldChartIds = new HashSet<int>(
            selection.Notes
                .Where(n => n.Kind == "hold" && slice.TargetHeadIds.TryGetValue(n.Index, out _))
                .Select(n => slice.TargetHeadIds[n.Index]));
        var targetHoldStrokes = targetStrokes
            .Where(s => targetHoldChartIds.Contains(s.NoteId))
            .ToList();

        var targetMethods = new HashSet<string>(targetStrokes.Select(s => s.Method), StringComparer.OrdinalIgnoreCase);
        var targetSlideMethods = new HashSet<string>(targetSlideStrokes.Select(s => s.Method), StringComparer.OrdinalIgnoreCase);
        var targetHoldMethods = new HashSet<string>(targetHoldStrokes.Select(s => s.Method), StringComparer.OrdinalIgnoreCase);

        bool HasTargetMethod(params string[] keys) => keys.Any(targetMethods.Contains);
        bool HasTargetSlideMethod(params string[] keys) => keys.Any(targetSlideMethods.Contains);
        bool HasTargetHoldMethod(params string[] keys) => keys.Any(targetHoldMethods.Contains);

        var notes = selection.Notes;
        var slideNotes = notes.Where(n => n.Kind == "slide").ToList();
        var hasSlide = slideNotes.Count > 0;
        var hasHold = notes.Any(n => n.Kind == "hold");
        var hasTouch = notes.Any(n => n.Kind is "touch" or "touch_hold");
        var hasButton = notes.Any(n => n.Button.HasValue);

        // 1. 接力转圈 vs 单手转圈:
        //    - "接力转圈" ONLY when target notes have a rotation AND BOTH L and R hands execute rotation notes!
        //    - "单手转圈" when target notes have a rotation executed by a single hand (e.g. Tsunagite m28 screen-rotation)!
        if (HasRotationInNotes(notes))
        {
            var rotStrokes = targetStrokes
                .Where(s => s.Technique == HandTechnique.Rotation ||
                            s.Method is "circle-relay" or "screen-rotation" or "paired-rotation")
                .ToList();
            var rotHasLeft = rotStrokes.Any(s => s.Hand == HandSide.Left);
            var rotHasRight = rotStrokes.Any(s => s.Hand == HandSide.Right);
            if (rotStrokes.Count >= 4 && rotHasLeft && rotHasRight)
            {
                AddTag("接力转圈");
            }
            else if (rotStrokes.Count >= 4 || HasTargetMethod("screen-rotation", "circle-relay", "paired-rotation"))
            {
                AddTag("单手转圈");
            }
        }

        // 2. 防蹭让位: ONLY if target notes contain slides AND anti-rub / clearance occurs strictly inside target window
        if (hasSlide &&
            (HasTargetSlideMethod("slide-clearance", "uncross", "skip-area", "fold-across", "mirror-loops") ||
             HasAntiRubStrictlyInSelection(chart, notes, selection.StartMs, selection.EndMs)))
        {
            AddTag("防蹭让位");
        }

        // 3. 慢星换手: ONLY if target notes contain slides AND target slide uses hand-swap/relay
        if (hasSlide &&
            (HasTargetSlideMethod("slide-relay", "slide-prepare", "slide-resume", "slide-late") ||
             hasSlowSlideHandSwap))
        {
            AddTag("慢星换手");
        }

        // 4. 一笔画: ONLY if target notes contain a multi-segment chained slide
        if (hasSlide && slideNotes.Any(n => n.SlideSegments is { Count: > 1 }))
        {
            AddTag("一笔画");
        }

        // 5. 单手双星: ONLY if target notes contain >= 2 slides AND target slides genuinely overlap/share the same single hand
        var hasSharedTargetSlideCoverage = plan.Diagnostics?.CoveredDemands is { Count: > 0 } coveredDemands &&
            coveredDemands.Any(c => targetSlideIds.Contains(c.DemandId) &&
                                    c.ActionDemandIds.Any(targetSlideIds.Contains));
        if (slideNotes.Count >= 2 &&
            (HasConcurrentSameHandSlides(solvedNotes) ||
             (hasSharedTargetSlideCoverage &&
              HasTargetSlideMethod("shared-path", "shared-circle", "shared-center", "shared-tail"))))
        {
            AddTag("单手双星");
        }

        // 6. 长按换手: ONLY if target notes contain holds AND hold strokes use hold-relay/staggered-hold/spread-hold
        if (hasHold &&
            (HasTargetHoldMethod("hold-relay", "staggered-hold", "spread-hold") ||
             HasTargetMethod("hold-relay", "staggered-hold", "spread-hold")))
        {
            AddTag("长按换手");
        }

        // 7. 连续扫键: strictly from target button strokes
        if (hasButton &&
            (HasTargetMethod("side-sweep", "fan-sweep", "converging-sweep", "paired-short-sweep", "sweep-relay", "sweep-through", "sweep-finish") ||
             (!tags.Contains("接力转圈", StringComparer.Ordinal) &&
              !tags.Contains("单手转圈", StringComparer.Ordinal) &&
              targetStrokes.Count(s => s.SweepFromNoteId.HasValue && targetChartIds.Contains(s.SweepFromNoteId.Value)) >= 3)))
        {
            AddTag("连续扫键");
        }

        // 8. 掐键: strictly from target button strokes
        if (hasButton && HasTargetMethod("palm-pair", "jack-scoop", "locked-return"))
        {
            AddTag("掐键");
        }

        // 9. 对拍: strictly from target strokes
        if (targetStrokes.Count >= 4 && HasTargetMethod("mixed-rhythm", "alternate-return"))
        {
            AddTag("对拍");
        }

        // 10. 内外籼米: strictly requires BOTH button and touch notes inside target window
        if (hasButton && hasTouch)
        {
            AddTag("内外籼米");
        }

        // 11. 内屏连划: strictly requires touch notes inside target window + touch-sweep method on target strokes
        if (hasTouch && HasTargetMethod("touch-sweep", "touch-line", "touch-lane", "touch-ring", "touch-sweep-hold"))
        {
            AddTag("内屏连划");
        }

        return tags;
    }

    private static List<string> ExtractStructuralTagsOnly(Ma2ParsedChart chart, Ma2PassageSelection selection)
    {
        var tags = new List<string>(3);
        var notes = selection.Notes;
        if (notes.Any(n => n.Kind == "slide" && n.SlideSegments is { Count: > 1 }))
            tags.Add("一笔画");
        if (HasAntiRubStrictlyInSelection(chart, notes, selection.StartMs, selection.EndMs))
            tags.Add("防蹭让位");
        if (notes.Any(n => n.Button.HasValue) && notes.Any(n => n.Kind is "touch" or "touch_hold"))
            tags.Add("内外籼米");
        return tags;
    }

    internal static bool HasRotationInNotes(IReadOnlyList<Ma2ParsedNote> notes)
    {
        if (notes.Count < 4) return false;
        // Extract button-bearing strike notes (tap/star/short-hold) and look for a >=4-note adjacent directional run,
        // tolerating interleaved simultaneous or short partner notes on non-adjacent keys.
        var btnNotes = notes.Where(n => n.Button.HasValue && n.Kind is "tap" or "star" or "hold").ToList();
        if (btnNotes.Count < 4) return false;

        for (var i = 0; i < btnNotes.Count; i++)
        {
            foreach (var dir in new[] { 1, -1 })
            {
                var lastBtn = btnNotes[i].Button!.Value;
                var lastMs = btnNotes[i].TimeMs;
                var run = 1;
                for (var j = i + 1; j < btnNotes.Count; j++)
                {
                    var dt = btnNotes[j].TimeMs - lastMs;
                    if (dt > 180.0) break;
                    if (dt <= 1.0) continue;
                    var step = ((btnNotes[j].Button!.Value - lastBtn + 8) % 8);
                    var signed = step > 4 ? step - 8 : step;
                    if (signed == dir)
                    {
                        lastBtn = btnNotes[j].Button!.Value;
                        lastMs = btnNotes[j].TimeMs;
                        run++;
                        if (run >= 4) return true;
                    }
                }
            }
        }

        return false;
    }

    private static bool HasConcurrentSameHandSlides(IReadOnlyList<Ma2SolvedNote> solvedNotes)
    {
        var slides = solvedNotes
            .Where(sn => sn.Note.Kind == "slide" && sn.Hand is "L" or "R" &&
                         sn.Note.SlideStartMs.HasValue && sn.Note.SlideEndMs.HasValue)
            .ToList();
        for (var i = 0; i < slides.Count; i++)
        {
            var a = slides[i];
            var aStart = a.Note.SlideStartMs!.Value;
            var aEnd = a.Note.SlideEndMs!.Value;
            for (var j = i + 1; j < slides.Count; j++)
            {
                var b = slides[j];
                if (b.Hand != a.Hand) continue;
                var bStart = b.Note.SlideStartMs!.Value;
                var bEnd = b.Note.SlideEndMs!.Value;
                if (Math.Min(aEnd, bEnd) - Math.Max(aStart, bStart) >= 15.0)
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static bool HasAntiRubStrictlyInSelection(
        Ma2ParsedChart chart,
        IReadOnlyList<Ma2ParsedNote> targetNotes,
        double startMs,
        double endMs)
    {
        var slides = targetNotes
            .Where(n => n.Kind == "slide" && n.WaitTicks > 0 && n.Button is >= 1 and <= 8)
            .ToList();
        if (slides.Count == 0) return false;

        // Gather all hits strictly within [startMs - 5, endMs + 5]
        var windowHits = chart.Notes
            .Where(n => n.TimeMs >= startMs - 5.0 && n.TimeMs <= endMs + 5.0 &&
                        (n.Kind != "slide" || !n.HideStarHead))
            .ToList();

        foreach (var s in slides)
        {
            var startTick = s.AbsTick;
            var launchTick = s.AbsTick + s.WaitTicks;
            var start = s.Button!.Value;
            var end = s.SlideEndButton ?? start;
            var shape = NormalizeMa2SlideOpcode(s.SlideShape);
            var cw1 = (start % 8) + 1;
            var ccw1 = ((start - 2 + 8) % 8) + 1;
            var cwDist = (end - start + 8) % 8;
            var ccwDist = (start - end + 8) % 8;

            foreach (var h in windowHits)
            {
                if (h.AbsTick <= startTick || h.AbsTick >= launchTick) continue;

                // Same-key re-hit during wait window
                if (h.Button == start || string.Equals(h.TouchArea, $"A{start}", StringComparison.OrdinalIgnoreCase))
                    return true;

                // Immediate first-segment sensor/button crossing during wait window
                if (IsFirstSegmentInterference(h, shape, start, cw1, ccw1, cwDist, ccwDist))
                    return true;
            }
        }

        return false;
    }

    private static bool IsFirstSegmentInterference(
        Ma2ParsedNote h,
        string shape,
        int start,
        int cw1,
        int ccw1,
        int cwDist,
        int ccwDist)
    {
        var area = h.TouchArea?.ToUpperInvariant();
        var btn = h.Button;

        return shape switch
        {
            "SCR" or "SLR" => btn == cw1 || area == $"A{cw1}" || area == $"D{cw1}" || area == $"E{cw1}" ||
                              (shape == "SLR" && area == $"B{cw1}"),
            "SCL" or "SLL" => btn == ccw1 || area == $"A{ccw1}" || area == $"D{start}" || area == $"E{start}" ||
                              (shape == "SLL" && area == $"B{ccw1}"),
            "SI_" => cwDist switch
            {
                1 => btn == cw1 || area == $"A{cw1}" || area == $"D{cw1}" || area == $"E{cw1}",
                2 => btn == cw1 || area == $"A{cw1}" || area == $"E{cw1}" || area == $"B{start}" || area == $"B{cw1}",
                3 => area == $"B{start}" || area == $"B{cw1}" || area == $"E{cw1}",
                _ when ccwDist == 1 => btn == ccw1 || area == $"A{ccw1}" || area == $"D{start}" || area == $"E{start}",
                _ when ccwDist == 2 => btn == ccw1 || area == $"A{ccw1}" || area == $"E{start}" || area == $"B{start}" || area == $"B{ccw1}",
                _ when ccwDist == 3 => area == $"B{start}" || area == $"B{ccw1}" || area == $"E{start}",
                _ => area == $"B{start}" || area == "C"
            },
            "SV_" or "SF_" => area == $"B{start}" || area == "C",
            "SUL" or "SXL" or "SSL" => area == $"B{start}" || area == $"B{ccw1}" || area == $"E{start}" || area == "C",
            "SUR" or "SXR" or "SSR" => area == $"B{start}" || area == $"B{cw1}" || area == $"E{cw1}" || area == "C",
            _ => false
        };
    }

    // -------------------------------------------------------------------------
    // Helpers
    // -------------------------------------------------------------------------

    private static (int Denominator, int Numerator) NormalizeMeterPair(int a, int b)
    {
        // Official SEGA .ma2 MET is <den> <num> where <den> is typically 4, 8, 12, 16, 24, 32
        // (e.g. "4 2" = 2/4, "4 6" = 6/4, "8 6" = 6/8, "12 11" = 11/12, "16 13" = 13/16).
        // Some charts (e.g. 10288_03.ma2 "2 4", 11232_03.ma2 "3 4") write "<num> <den>" instead.
        if (IsStandardMeterDenominator(a)) return (a, b);
        if (IsStandardMeterDenominator(b)) return (b, a);
        if (IsPowerOfTwo(a)) return (a, b);
        if (IsPowerOfTwo(b)) return (b, a);
        return (4, Math.Clamp(b, 1, 16));
    }

    private static bool IsStandardMeterDenominator(int n) => n is 4 or 8 or 12 or 16 or 24 or 32;

    private static bool IsPowerOfTwo(int n) => n > 0 && (n & (n - 1)) == 0;

    private static bool TryParseBarTickPos(string[] parts, int resolution, out int bar, out int tick, out long absTick, out int button)
    {
        bar = tick = button = 0;
        absTick = 0;
        if (!int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out bar) ||
            !int.TryParse(parts[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out tick) ||
            !int.TryParse(parts[3], NumberStyles.Integer, CultureInfo.InvariantCulture, out var pos))
        {
            return false;
        }

        absTick = (long)bar * resolution + tick;
        button = ((pos % 8) + 8) % 8 + 1;
        return true;
    }

    private static bool TryParseDouble(string s, out double value) =>
        double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out value);

    private static bool TryParseSlideOpcode(string op, out string shape, out bool isBreak, out bool isChain)
    {
        shape = "";
        isBreak = false;
        isChain = false;

        string candidate;
        if (op.Length == 3)
        {
            candidate = op;
        }
        else if (op.Length == 5)
        {
            var prefix = op[..2];
            candidate = op[2..];
            if (prefix == "NM") { }
            else if (prefix is "BR" or "BX") isBreak = true;
            else if (prefix == "CN") isChain = true;
            else if (prefix == "BC") { isBreak = true; isChain = true; }
            else if (prefix == "EX") { }
            else return false;
        }
        else
        {
            return false;
        }

        candidate = NormalizeMa2SlideOpcode(candidate);
        if (OfficialSlideShapes.Contains(candidate, StringComparer.Ordinal))
        {
            shape = candidate;
            return true;
        }

        return false;
    }

    public static string NormalizeMa2SlideOpcode(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "SI_";
        var upper = raw.Trim().ToUpperInvariant();
        if (upper.Length == 5 && upper[..2] is "NM" or "BR" or "CN" or "EX" or "BX" or "BC")
        {
            upper = upper[2..];
        }

        return upper switch
        {
            "SGL" => "SLL",
            "SGR" => "SLR",
            "SWF" => "SF_",
            _ => upper
        };
    }

    private static bool TryDequeueChain(
        Dictionary<(long Tick, int Btn), Queue<Ma2SlideBody>> lookup,
        long targetTick,
        int targetBtn,
        out Ma2SlideBody next)
    {
        for (var delta = 0; delta <= 1; delta++)
        {
            foreach (var tick in delta == 0 ? new[] { targetTick } : new[] { targetTick - delta, targetTick + delta })
            {
                if (lookup.TryGetValue((tick, targetBtn), out var q) && q.Count > 0)
                {
                    next = q.Dequeue();
                    return true;
                }
            }
        }

        next = null!;
        return false;
    }

    private static string NormalizeTouchArea(string group, int button)
    {
        var g = string.IsNullOrWhiteSpace(group) ? "C" : group.Trim().ToUpperInvariant();
        if (g.StartsWith('C')) return "C";
        var b = Ma2SlideGeometry.NormalizeKey(button);
        return $"{g[0]}{b}";
    }

    private static Ma2SlideSegmentData ToSegmentData(Ma2SlideBody body)
    {
        int? mid = body.Shape switch
        {
            "SLL" => Ma2SlideGeometry.NormalizeKey(body.StartButton - 2),
            "SLR" => Ma2SlideGeometry.NormalizeKey(body.StartButton + 2),
            _ => null
        };

        return new Ma2SlideSegmentData(
            StartButton: body.StartButton,
            EndButton: body.EndButton,
            Shape: body.Shape,
            MidButton: mid,
            WaitTicks: body.WaitTicks,
            ShootTicks: body.ShootTicks,
            WaitMs: body.WaitMs,
            ShootMs: body.ShootMs,
            IsBreak: body.IsBreak,
            IsChain: body.IsChain);
    }

    private static string BuildSimaiSlideNotation(
        int startBtn,
        bool headBreak,
        bool headEx,
        bool slideBreak,
        bool hideHead,
        IReadOnlyList<Ma2SlideSegmentData> segments,
        string durText)
    {
        var sb = new StringBuilder(32);
        sb.Append(startBtn);
        if (hideHead) sb.Append('!');
        else
        {
            if (headBreak) sb.Append('b');
            if (headEx) sb.Append('x');
        }

        foreach (var seg in segments)
        {
            sb.Append(FormatSlideSegmentSymbol(seg.StartButton, seg.EndButton, seg.Shape, seg.MidButton));
        }

        sb.Append('[').Append(durText).Append(']');
        if (slideBreak) sb.Append('b');
        return sb.ToString();
    }

    internal static string FormatSlideSegmentSymbol(int startBtn, int endBtn, string shape, int? midBtn = null)
    {
        var topHalf = startBtn is 1 or 2 or 7 or 8;
        return shape switch
        {
            "SI_" => $"-{endBtn}",
            "SCL" => $"{(topHalf ? "<" : ">")}{endBtn}",
            "SCR" => $"{(topHalf ? ">" : "<")}{endBtn}",
            "SUL" => $"p{endBtn}",
            "SUR" => $"q{endBtn}",
            "SSL" => $"s{endBtn}",
            "SSR" => $"z{endBtn}",
            "SV_" => $"v{endBtn}",
            "SXL" => $"pp{endBtn}",
            "SXR" => $"qq{endBtn}",
            "SLL" => $"V{midBtn ?? Ma2SlideGeometry.NormalizeKey(startBtn - 2)}{endBtn}",
            "SLR" => $"V{midBtn ?? Ma2SlideGeometry.NormalizeKey(startBtn + 2)}{endBtn}",
            "SF_" => $"w{endBtn}",
            _ => $"-{endBtn}"
        };
    }

    private static bool TryParseTimeRange(string input, out double startMs, out double endMs)
    {
        startMs = endMs = 0;
        if (string.IsNullOrWhiteSpace(input)) return false;

        var mmss = TimeRangeMinSecRegex().Match(input);
        if (mmss.Success)
        {
            var m1 = int.Parse(mmss.Groups[1].Value, CultureInfo.InvariantCulture);
            var s1 = double.Parse(mmss.Groups[2].Value, CultureInfo.InvariantCulture);
            var m2 = int.Parse(mmss.Groups[3].Value, CultureInfo.InvariantCulture);
            var s2 = double.Parse(mmss.Groups[4].Value, CultureInfo.InvariantCulture);
            startMs = (m1 * 60.0 + s1) * 1000.0;
            endMs = (m2 * 60.0 + s2) * 1000.0;
            return true;
        }

        var secs = TimeRangeSecRegex().Match(input);
        if (secs.Success)
        {
            startMs = double.Parse(secs.Groups[1].Value, CultureInfo.InvariantCulture) * 1000.0;
            endMs = double.Parse(secs.Groups[2].Value, CultureInfo.InvariantCulture) * 1000.0;
            return true;
        }

        return false;
    }

    private static bool TryParseSingleTime(string input, out double timeMs)
    {
        timeMs = 0;
        if (string.IsNullOrWhiteSpace(input)) return false;

        var mmss = SingleMinSecRegex().Match(input);
        if (mmss.Success)
        {
            var m = int.Parse(mmss.Groups[1].Value, CultureInfo.InvariantCulture);
            var s = double.Parse(mmss.Groups[2].Value, CultureInfo.InvariantCulture);
            timeMs = (m * 60.0 + s) * 1000.0;
            return true;
        }

        var sec = SingleSecRegex().Match(input);
        if (sec.Success)
        {
            timeMs = double.Parse(sec.Groups[1].Value, CultureInfo.InvariantCulture) * 1000.0;
            return true;
        }

        return false;
    }

    private static bool TryParseMeasureSelector(string input, out int startMeasure, out int? endMeasure)
    {
        startMeasure = 0;
        endMeasure = null;
        if (string.IsNullOrWhiteSpace(input)) return false;

        var range = MeasureRangeRegex().Match(input);
        if (range.Success)
        {
            startMeasure = int.Parse(range.Groups[1].Value, CultureInfo.InvariantCulture);
            endMeasure = int.Parse(range.Groups[2].Value, CultureInfo.InvariantCulture);
            return true;
        }

        var single = MeasureSingleRegex().Match(input);
        if (single.Success)
        {
            var rawVal = !string.IsNullOrEmpty(single.Groups[1].Value)
                ? single.Groups[1].Value
                : single.Groups[2].Value;
            startMeasure = int.Parse(rawVal, CultureInfo.InvariantCulture);
            return true;
        }

        return false;
    }

    private static bool ContainsAny(string text, params string[] terms)
    {
        foreach (var t in terms)
        {
            if (text.Contains(t, StringComparison.OrdinalIgnoreCase)) return true;
        }
        return false;
    }

    internal static string FormatMinSec(double ms)
    {
        if (ms < 0 || !double.IsFinite(ms)) ms = 0;
        var totalSec = (int)Math.Round(ms / 1000.0);
        return $"{totalSec / 60}:{totalSec % 60:D2}";
    }

    internal static string FormatMinSecTenth(double ms)
    {
        if (ms < 0 || !double.IsFinite(ms)) ms = 0;
        var totalTenths = (int)Math.Round(ms / 100.0);
        var mins = totalTenths / 600;
        var secs = (totalTenths % 600) / 10;
        var tenths = totalTenths % 10;
        return $"{mins}:{secs:D2}.{tenths}";
    }

    internal static string FormatMeasureSpan(int startMeasure, int startBeat, int endMeasure, int endBeat, bool forceBeats = false)
    {
        startBeat = Math.Max(1, startBeat);
        endBeat = Math.Max(1, endBeat);
        if (startMeasure == endMeasure)
        {
            return startBeat == endBeat
                ? $"m{startMeasure}.{startBeat}"
                : $"m{startMeasure}.{startBeat}-m{endMeasure}.{endBeat}";
        }

        return forceBeats
            ? $"m{startMeasure}.{startBeat}-m{endMeasure}.{endBeat}"
            : $"m{startMeasure}-m{endMeasure}";
    }

    [GeneratedRegex(@"(\d{1,2})\s*[:：]\s*(\d{1,2}(?:\.\d+)?)\s*(?:-|~|～|—|到|至)\s*(\d{1,2})\s*[:：]\s*(\d{1,2}(?:\.\d+)?)")]
    private static partial Regex TimeRangeMinSecRegex();

    [GeneratedRegex(@"(\d+(?:\.\d+)?)\s*(?:s|sec|秒)?\s*(?:-|~|～|—|到|至)\s*(\d+(?:\.\d+)?)\s*(?:s|sec|秒)", RegexOptions.IgnoreCase)]
    private static partial Regex TimeRangeSecRegex();

    [GeneratedRegex(@"(\d{1,2})\s*[:：]\s*(\d{1,2}(?:\.\d+)?)")]
    private static partial Regex SingleMinSecRegex();

    [GeneratedRegex(@"(?:^|[\s约])(\d+(?:\.\d+)?)\s*(?:s|sec|秒)(?:$|[\s附左])", RegexOptions.IgnoreCase)]
    private static partial Regex SingleSecRegex();

    [GeneratedRegex(@"(?:#|m|bar\s*|第)\s*(\d{1,4})\s*(?:-|~|～|—|到|至)\s*(?:#|m|bar\s*|第)?\s*(\d{1,4})(?:\s*小节)?", RegexOptions.IgnoreCase)]
    private static partial Regex MeasureRangeRegex();

    [GeneratedRegex(@"(?:(?:#|m|bar\s*|第)\s*(\d{1,4})(?:\s*小节)?|(\d{1,4})\s*小节)", RegexOptions.IgnoreCase)]
    private static partial Regex MeasureSingleRegex();
}
