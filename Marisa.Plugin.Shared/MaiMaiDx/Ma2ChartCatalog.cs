using System.Collections.Immutable;
using System.Globalization;
using System.Text;
using MaiPlay.Core;
using Marisa.Configuration;
using Marisa.Plugin.Shared.Interface;
using Newtonsoft.Json;
using NLog;

namespace Marisa.Plugin.Shared.MaiMaiDx;

public sealed record Ma2BpmPoint(long AbsTick, int Bar, int Tick, double Bpm);

public sealed record Ma2TapNote(long AbsTick, int Bar, int Tick, int Button, bool IsBreak, bool IsEx, int EventId = -1);

public sealed record Ma2HoldNote(long AbsTick, int Bar, int Tick, int Button, int DurationTicks, bool IsBreak, bool IsEx, int EventId = -1);

public sealed record Ma2StarHead(long AbsTick, int Bar, int Tick, int Button, bool IsBreak, bool IsEx, int EventId = -1);

public sealed record Ma2TouchNote(long AbsTick, int Bar, int Tick, string SensorGroup, int Button, int DurationTicks, bool HasFirework, int EventId = -1);

public sealed record Ma2SlideBody(
    long AbsTick,
    int Bar,
    int Tick,
    int StartButton,
    int EndButton,
    int WaitTicks,
    int ShootTicks,
    string Shape,
    bool IsBreak,
    bool IsChain,
    double WaitMs,
    double ShootMs,
    double EffectiveBpm, int EventId = -1, int? HeadId = null);

public sealed class Ma2Chart
{
    internal Ma2Document? Document { get; init; }
    public int Resolution { get; init; } = 384;
    public double DefaultBpm { get; init; } = 120.0;
    public List<Ma2BpmPoint> BpmPoints { get; init; } = [];
    public List<Ma2TapNote> Taps { get; init; } = [];
    public List<Ma2HoldNote> Holds { get; init; } = [];
    public List<Ma2StarHead> Stars { get; init; } = [];
    public List<Ma2TouchNote> Touches { get; init; } = [];
    public List<Ma2SlideBody> Slides { get; init; } = [];
    public int TotalBars { get; init; }
    public double DurationSec { get; init; }

    public double GetBpmAtTick(long absTick)
    {
        if (Document != null) return (double)Document.Clock.BpmAt(absTick);
        if (BpmPoints.Count == 0) return DefaultBpm;
        var bpm = BpmPoints[0].Bpm;
        foreach (var p in BpmPoints)
        {
            if (p.AbsTick <= absTick) bpm = p.Bpm;
            else break;
        }
        return bpm > 0 ? bpm : DefaultBpm;
    }

    public double TickToMs(long absTick)
    {
        if (Document != null) return Document.Clock.TickToMs(absTick);
        if (absTick <= 0) return 0;
        var ticksPerBeat = Resolution / 4.0;
        if (BpmPoints.Count == 0)
        {
            return absTick * (60000.0 / DefaultBpm) / ticksPerBeat;
        }

        double ms = 0;
        long cursor = 0;
        var curBpm = BpmPoints[0].Bpm > 0 ? BpmPoints[0].Bpm : DefaultBpm;

        foreach (var p in BpmPoints)
        {
            if (p.AbsTick <= 0)
            {
                if (p.Bpm > 0) curBpm = p.Bpm;
                continue;
            }

            if (p.AbsTick >= absTick) break;

            var delta = p.AbsTick - cursor;
            if (delta > 0) ms += delta * (60000.0 / curBpm) / ticksPerBeat;
            cursor = p.AbsTick;
            if (p.Bpm > 0) curBpm = p.Bpm;
        }

        var rem = absTick - cursor;
        if (rem > 0) ms += rem * (60000.0 / curBpm) / ticksPerBeat;
        return ms;
    }

    public double SpanMs(long startTick, int durationTicks)
        => durationTicks <= 0 ? 0 : Math.Max(0, TickToMs(startTick + durationTicks) - TickToMs(startTick));
}

public sealed record Ma2ChartPatternShares(
    double StreamPct = 0,
    double TrillPct = 0,
    double ChordStreamPct = 0,
    double EachPct = 0,
    double StairPct = 0,
    double RotationPct = 0,
    double JackPct = 0,
    double AnchorPct = 0,
    double HoldLockPct = 0,
    double SweepRelayPct = 0,
    double SweepPct = 0,
    double TouchPct = 0,
    double ButtonTouchInterleavePct = 0,
    double MultiSlidePct = 0,
    int MaxConcurrentSlides = 0,
    int SweepRelayCount = 0,
    int HoldLockHitCount = 0);

public sealed class Ma2ConciseChartProfile
{
    [JsonProperty("source")]
    public string Source { get; init; } = "note_composition";

    [JsonProperty("tempo")]
    public string Tempo { get; init; } = "";

    [JsonProperty("pace", NullValueHandling = NullValueHandling.Ignore)]
    public string? Pace { get; init; }

    [JsonProperty("densityShape", NullValueHandling = NullValueHandling.Ignore)]
    public string? DensityShape { get; init; }

    [JsonProperty("prominentTraits", NullValueHandling = NullValueHandling.Ignore)]
    public IReadOnlyList<string>? ProminentTraits { get; init; }

    [JsonProperty("keyHighlights", NullValueHandling = NullValueHandling.Ignore)]
    public IReadOnlyList<string>? KeyHighlights { get; init; }

    [JsonProperty("danCourses", NullValueHandling = NullValueHandling.Ignore)]
    public IReadOnlyList<string>? DanCourses { get; init; }
}

public sealed record Ma2ChartFeatureSummary(
    long SongId,
    int DiffIdx,
    string File,
    bool IsUtage,
    double MinBpm,
    double MaxBpm,
    double MainBpm,
    int BpmChangeCount,
    int TotalBars,
    double DurationSec,
    int SlideCount,
    int BreakSlideCount,
    int ChainSlideCount,
    int Slide16_1Count,
    int Slide8_1Count,
    int SlideUltraShortCount,
    int FastSlideUnder100msCount,
    int FastSlideUnder120msCount,
    double? MinSlideMs,
    int CustomWaitSlideCount,
    int ThunderSlideCount,
    int WifiSlideCount,
    int LoopSlideCount,
    int AntiRubSlideCount,
    int HighDiv24PlusBars,
    double PeakDensityNps,
    int PeakBar,
    int FirstSlide16_1Bar,
    int FirstFastSlideBar,
    int FirstThunderBar,
    int FirstWifiBar,
    int FirstBreakSlideBar,
    int FirstAntiRubBar,
    int LongestSpinLength = 0,
    int LongestSpinBar = -1,
    int AccelSpinCount = 0,
    int OffbeatAccelSpinCount = 0,
    bool HasStrictOffbeatAccelSpin = false,
    int BestAccelSpinBar = -1,
    int BestAccelSpinLength = 0,
    double? BestAccelSpinMinMs = null,
    string? BestAccelSpinDesc = null,
    int LongestFastTrillLength = 0,
    int LongestFastTrillBar = -1,
    double? LongestFastTrillMs = null,
    string? LongestFastTrillDesc = null,
    int LongestJackLength = 0,
    int LongestJackBar = -1,
    double? LongestJackMs = null,
    string? LongestJackDesc = null,
    int TotalBreakCount = 0,
    int TrueBreakCount = 0,
    int PlainBreakTapCount = 0,
    int PlainBreakStarCount = 0,
    int PlainBreakHoldCount = 0,
    int ExBreakCount = 0,
    int SameKeyAntiRubCount = 0,
    int PathCrossAntiRubCount = 0,
    double? PeakSampleTimeSec = null,
    double? FirstSlide16_1TimeSec = null,
    double? FirstFastSlideTimeSec = null,
    double? FirstThunderTimeSec = null,
    double? FirstWifiTimeSec = null,
    double? FirstBreakSlideTimeSec = null,
    double? FirstAntiRubTimeSec = null,
    double? LongestSpinTimeSec = null,
    double? BestAccelSpinTimeSec = null,
    double? LongestFastTrillTimeSec = null,
    double? LongestJackTimeSec = null,
    Dictionary<string, double>? SampleTimeSec = null,
    double MeanNps = 0,
    double[]? SectionNps = null,
    double PeakToMeanRatio = 0,
    double EndingToMeanRatio = 0,
    double EndingBreakSharePct = 0,
    Ma2ChartPatternShares? PatternShares = null)
{
    public double? GetSampleTimeSec(string pattern)
    {
        var key = pattern.Trim().ToLowerInvariant();
        if (SampleTimeSec is not null && SampleTimeSec.TryGetValue(key, out var mapped))
        {
            return mapped;
        }

        return key switch
        {
            "peak" or "最密" or "难点" or "peak_density" => PeakSampleTimeSec,
            "16:1" or "slide_16_1" => FirstSlide16_1TimeSec,
            "fast_slide" or "fast_slide_100ms" or "fast_slide_120ms" or "fast" => FirstFastSlideTimeSec,
            "min_slide_ms" => FirstFastSlideTimeSec ?? FirstSlide16_1TimeSec,
            "thunder" or "闪电" or "s" or "z" => FirstThunderTimeSec,
            "wifi" or "w" => FirstWifiTimeSec,
            "break_slide" or "绝赞星" or "绝赞星星" => FirstBreakSlideTimeSec,
            "anti_rub" or "防蹭" or "same_key_anti_rub" or "path_cross_anti_rub" => FirstAntiRubTimeSec,
            "long_spin" or "spin" or "转圈" => LongestSpinTimeSec,
            "accel_spin" or "加速圈" or "变速圈" or "offbeat_accel_spin" or "非正拍加速圈" => BestAccelSpinTimeSec,
            "fast_trill" or "trill" or "交互" => LongestFastTrillTimeSec,
            "jack" or "纵连" => LongestJackTimeSec,
            _ => null
        };
    }
}

public sealed record Ma2GeometricAnalysis(
    int LongestSpinLength,
    int LongestSpinBar,
    List<int> SpinBars,
    int AccelSpinCount,
    int OffbeatAccelSpinCount,
    bool HasStrictOffbeatAccelSpin,
    int BestAccelSpinBar,
    int BestAccelSpinLength,
    double? BestAccelSpinMinMs,
    string? BestAccelSpinDesc,
    List<int> AccelSpinBars,
    List<int> OffbeatAccelSpinBars,
    int LongestFastTrillLength,
    int LongestFastTrillBar,
    double? LongestFastTrillMs,
    string? LongestFastTrillDesc,
    List<int> FastTrillBars,
    int LongestJackLength,
    int LongestJackBar,
    double? LongestJackMs,
    string? LongestJackDesc,
    List<int> JackBars,
    long LongestSpinStartTick = -1,
    long BestAccelSpinStartTick = -1,
    long LongestFastTrillStartTick = -1,
    long LongestJackStartTick = -1);

public sealed class Ma2ManifestSong
{
    [JsonProperty("id")] public long Id { get; init; }
    [JsonProperty("title")] public string Title { get; init; } = "";
    [JsonProperty("artist")] public string Artist { get; init; } = "";
    [JsonProperty("bpm")] public double Bpm { get; init; }
    [JsonProperty("genre")] public string Genre { get; init; } = "";
    [JsonProperty("version")] public string Version { get; init; } = "";
    [JsonProperty("addVersion")] public string AddVersion { get; init; } = "";
    [JsonProperty("isUtage")] public bool IsUtage { get; init; }
    [JsonProperty("charts")] public ImmutableList<Ma2ManifestChart> Charts { get; init; } = [];
}

public sealed class Ma2ManifestChart
{
    [JsonProperty("buddySide")] public string? BuddySide { get; init; }
    [JsonProperty("diffIdx")] public int DiffIdx { get; init; }
    [JsonProperty("file")] public string File { get; init; } = "";
    [JsonProperty("format")] public string Format { get; init; } = "ma2";
    [JsonProperty("level")] public int Level { get; init; }
    [JsonProperty("levelDecimal")] public int LevelDecimal { get; init; }
    [JsonProperty("notesDesigner")] public string NotesDesigner { get; init; } = "";
    [JsonProperty("isEnable")] public bool IsEnable { get; init; } = true;
}

public static class Ma2ChartParser
{
    private static readonly int[] PreferredDivisors = [4, 8, 12, 16, 24, 32, 48, 64, 96, 128, 192, 384];

    public static Ma2Chart Parse(string text) => Project(Ma2Document.Parse(text));

    public static Ma2Chart Project(Ma2Document doc)
    {
        var r = doc.Header.Resolution;
        var chart = new Ma2Chart
        {
            Document = doc,
            Resolution = r,
            DefaultBpm = (double)doc.Header.DefaultBpm,
            TotalBars = checked((int)(doc.LastTick / r) + 1),
            DurationSec = Math.Round(doc.Clock.TickToMs(doc.LastTick) / 1000, 1),
            BpmPoints = doc.Clock.EffectiveBpms.Select(p =>
                new Ma2BpmPoint(p.AbsTick, (int)(p.AbsTick / r), (int)(p.AbsTick % r), (double)p.Value)).ToList()
        };
        foreach (var e in doc.Events)
        {
            switch (e.Kind)
            {
                case Ma2EventKind.Tap:
                    chart.Taps.Add(new(e.AbsTick, e.RawBar, e.RawTick, e.Button, e.IsBreak, e.IsEx, e.EventId));
                    break;
                case Ma2EventKind.Star:
                    chart.Stars.Add(new(e.AbsTick, e.RawBar, e.RawTick, e.Button, e.IsBreak, e.IsEx, e.EventId));
                    break;
                case Ma2EventKind.Hold:
                    chart.Holds.Add(new(e.AbsTick, e.RawBar, e.RawTick, e.Button, e.DurationTicks, e.IsBreak, e.IsEx, e.EventId));
                    break;
                case Ma2EventKind.Touch or Ma2EventKind.TouchHold:
                    var touch = doc.Touches[e.PayloadIndex];
                    chart.Touches.Add(new(e.AbsTick, e.RawBar, e.RawTick, touch.Group, e.Button, e.DurationTicks, touch.Firework, e.EventId));
                    break;
            }
        }
        foreach (var s in doc.Tracks.Segments)
        {
            var e = doc.Events[s.EventId];
            chart.Slides.Add(new(e.AbsTick, e.RawBar, e.RawTick, s.StartButton, s.EndButton, s.WaitTicks, s.ShootTicks,
                s.Shape, s.IsBreak, s.IsChain, Math.Round(s.WaitMs, 2), Math.Round(s.ShootMs, 2), (double)doc.Clock.BpmAt(s.LaunchTick), e.EventId, s.HeadId));
        }
        return chart;
    }

    public static Ma2ChartFeatureSummary ExtractFeatures(long songId, int diffIdx, string file, bool isUtage, Ma2Chart chart)
    {
        var distinctBpms = new List<Ma2BpmPoint>();
        foreach (var bp in chart.BpmPoints)
        {
            if (distinctBpms.Count == 0 || Math.Abs(distinctBpms[^1].Bpm - bp.Bpm) >= 0.05)
            {
                distinctBpms.Add(bp);
            }
        }

        var minBpm = distinctBpms.Count > 0 ? distinctBpms.Min(b => b.Bpm) : chart.DefaultBpm;
        var maxBpm = distinctBpms.Count > 0 ? distinctBpms.Max(b => b.Bpm) : chart.DefaultBpm;
        var bpmChanges = Math.Max(0, distinctBpms.Count - 1);

        // Main BPM = BPM covering the largest tick span
        var mainBpm = chart.DefaultBpm;
        if (distinctBpms.Count == 1)
        {
            mainBpm = distinctBpms[0].Bpm;
        }
        else if (distinctBpms.Count > 1)
        {
            var endTick = (long)chart.TotalBars * chart.Resolution;
            var spanByBpm = new Dictionary<double, long>();
            for (var i = 0; i < distinctBpms.Count; i++)
            {
                var start = distinctBpms[i].AbsTick;
                var end = i + 1 < distinctBpms.Count ? distinctBpms[i + 1].AbsTick : endTick;
                var span = Math.Max(0, end - start);
                var key = Math.Round(distinctBpms[i].Bpm, 2);
                spanByBpm[key] = spanByBpm.GetValueOrDefault(key) + span;
            }
            mainBpm = spanByBpm.OrderByDescending(kv => kv.Value).First().Key;
        }

        // Build sorted hit ticks for peak density, high-subdivision, and spatial anti-rub detection
        var hitTicks = new List<long>(chart.Taps.Count + chart.Holds.Count + chart.Stars.Count + chart.Touches.Count);
        foreach (var n in chart.Taps) hitTicks.Add(n.AbsTick);
        foreach (var n in chart.Holds) hitTicks.Add(n.AbsTick);
        foreach (var n in chart.Stars) hitTicks.Add(n.AbsTick);
        foreach (var n in chart.Touches) hitTicks.Add(n.AbsTick);
        hitTicks.Sort();

        var hitTickSet = new HashSet<long>(hitTicks);
        var uniqueHitTicks = hitTickSet.OrderBy(t => t).ToArray();
        var antiRubIndex = BuildAntiRubIndex(chart);

        int slide16_1 = 0, slide8_1 = 0, slideUltraShort = 0;
        int fast100 = 0, fast120 = 0, customWait = 0;
        int breakSlides = 0, chainSlides = 0;
        int thunder = 0, wifi = 0, loopSlides = 0;
        int sameKeyAntiRub = 0, pathCrossAntiRub = 0, antiRub = 0;
        double? minSlideMs = null;

        int first16_1 = -1, firstFast = -1, firstThunder = -1, firstWifi = -1, firstBreakSlide = -1, firstAntiRub = -1;
        long first16_1Tick = -1, firstFastTick = -1, firstThunderTick = -1, firstWifiTick = -1, firstBreakSlideTick = -1, firstAntiRubTick = -1;

        foreach (var s in chart.Slides)
        {
            var bar = (int)(s.AbsTick / chart.Resolution);
            if (s.IsBreak)
            {
                breakSlides++;
                if (firstBreakSlide < 0)
                {
                    firstBreakSlide = bar;
                    firstBreakSlideTick = s.AbsTick;
                }
            }

            if (s.IsChain) chainSlides++;

            if (s.ShootTicks * 16L == chart.Resolution)
            {
                slide16_1++;
                if (first16_1 < 0)
                {
                    first16_1 = bar;
                    first16_1Tick = s.AbsTick;
                }
            }
            else if (s.ShootTicks * 8L == chart.Resolution)
            {
                slide8_1++;
            }

            if (s.ShootTicks > 0 && s.ShootTicks * 16L <= chart.Resolution)
            {
                slideUltraShort++;
            }

            if (s.ShootMs > 0)
            {
                if (!minSlideMs.HasValue || s.ShootMs < minSlideMs.Value) minSlideMs = s.ShootMs;
                if (s.ShootMs <= 100.5)
                {
                    fast100++;
                    if (firstFast < 0)
                    {
                        firstFast = bar;
                        firstFastTick = s.AbsTick;
                    }
                }
                if (s.ShootMs <= 120.5) fast120++;
            }

            if (!s.IsChain && s.WaitTicks * 4L != chart.Resolution) customWait++;

            if (s.Shape is "SSL" or "SSR")
            {
                thunder++;
                if (firstThunder < 0)
                {
                    firstThunder = bar;
                    firstThunderTick = s.AbsTick;
                }
            }
            else if (s.Shape == "SF_")
            {
                wifi++;
                if (firstWifi < 0)
                {
                    firstWifi = bar;
                    firstWifiTick = s.AbsTick;
                }
            }
            else if (s.Shape is "SUL" or "SUR" or "SXL" or "SXR")
            {
                loopSlides++;
            }

            // Genuine anti-rub slide detection: split into same-key re-hit and first-segment sensor crossing
            var (hasSameKey, hasPathCross) = ClassifySlideAntiRub(s, antiRubIndex);
            if (hasSameKey) sameKeyAntiRub++;
            if (hasPathCross) pathCrossAntiRub++;
            if (hasSameKey || hasPathCross)
            {
                antiRub++;
                if (firstAntiRub < 0)
                {
                    firstAntiRub = bar;
                    firstAntiRubTick = s.AbsTick;
                }
            }
        }

        // High subdivision bars (24th or finer, at the written resolution).
        var highDivBars = new HashSet<int>();
        for (var i = 1; i < uniqueHitTicks.Length; i++)
        {
            var delta = uniqueHitTicks[i] - uniqueHitTicks[i - 1];
            if (delta > 0 && delta <= chart.Resolution / 24)
            {
                highDivBars.Add((int)(uniqueHitTicks[i] / chart.Resolution));
            }
        }

        // Peak density (notes per second in sliding 2.0s window)
        var hitTimesMs = new double[hitTicks.Count];
        for (var i = 0; i < hitTicks.Count; i++) hitTimesMs[i] = chart.TickToMs(hitTicks[i]);

        var peakNps = 0.0;
        var peakBar = 0;
        long peakTick = -1;
        var left = 0;
        for (var right = 0; right < hitTimesMs.Length; right++)
        {
            while (hitTimesMs[right] - hitTimesMs[left] > 2000.0) left++;
            var nps = (right - left + 1) / 2.0;
            if (nps > peakNps)
            {
                peakNps = nps;
                peakTick = hitTicks[(left + right) / 2];
                peakBar = (int)(peakTick / chart.Resolution);
            }
        }

        var plainBreakTapCount = 0;
        var plainBreakStarCount = 0;
        var plainBreakHoldCount = 0;
        var exBreakCount = 0;

        foreach (var n in chart.Taps)
        {
            if (!n.IsBreak) continue;
            if (n.IsEx) exBreakCount++;
            else plainBreakTapCount++;
        }
        foreach (var n in chart.Stars)
        {
            if (!n.IsBreak) continue;
            if (n.IsEx) exBreakCount++;
            else plainBreakStarCount++;
        }
        foreach (var n in chart.Holds)
        {
            if (!n.IsBreak) continue;
            if (n.IsEx) exBreakCount++;
            else plainBreakHoldCount++;
        }

        var trueBreakCount = plainBreakTapCount + plainBreakStarCount + plainBreakHoldCount;
        var totalBreakCount = trueBreakCount + exBreakCount + breakSlides;

        // 5-section density profile (opening / early / mid / late / ending) + ending break share
        var sectionNps = new double[5];
        var meanNps = 0.0;
        var peakToMeanRatio = 0.0;
        var endingToMeanRatio = 0.0;
        var endingBreakSharePct = 0.0;

        if (hitTimesMs.Length >= 2)
        {
            var firstMs = hitTimesMs[0];
            var lastMs = hitTimesMs[^1];
            var spanMs = lastMs - firstMs;
            if (spanMs >= 100.0)
            {
                var activeSpanSec = spanMs / 1000.0;
                var sliceMs = spanMs / 5.0;
                var sliceSec = activeSpanSec / 5.0;
                var bucketCounts = new int[5];
                foreach (var tMs in hitTimesMs)
                {
                    var bIdx = Math.Clamp((int)Math.Floor((tMs - firstMs) / sliceMs), 0, 4);
                    bucketCounts[bIdx]++;
                }

                for (var sIdx = 0; sIdx < 5; sIdx++)
                {
                    sectionNps[sIdx] = Math.Round(bucketCounts[sIdx] / sliceSec, 1);
                }

                var rawMean = hitTimesMs.Length / activeSpanSec;
                var rawEnding = bucketCounts[4] / sliceSec;
                meanNps = Math.Round(rawMean, 2);
                peakToMeanRatio = rawMean > 0 ? Math.Round(peakNps / rawMean, 2) : 0;
                endingToMeanRatio = rawMean > 0 ? Math.Round(rawEnding / rawMean, 2) : 0;

                if (totalBreakCount > 0)
                {
                    var endingStartMs = firstMs + 0.8 * spanMs - 1e-6;
                    var endingBreaks = 0;
                    foreach (var n in chart.Taps)
                    {
                        if (n.IsBreak && chart.TickToMs(n.AbsTick) >= endingStartMs) endingBreaks++;
                    }
                    foreach (var n in chart.Stars)
                    {
                        if (n.IsBreak && chart.TickToMs(n.AbsTick) >= endingStartMs) endingBreaks++;
                    }
                    foreach (var n in chart.Holds)
                    {
                        if (n.IsBreak && chart.TickToMs(n.AbsTick) >= endingStartMs) endingBreaks++;
                    }
                    foreach (var s in chart.Slides)
                    {
                        if (s.IsBreak && chart.TickToMs(s.AbsTick) >= endingStartMs) endingBreaks++;
                    }
                    endingBreakSharePct = Math.Round(100.0 * endingBreaks / totalBreakCount, 1);
                }
            }
            else
            {
                var fallbackSpanSec = Math.Max(chart.DurationSec, 1.0);
                meanNps = Math.Round(hitTimesMs.Length / fallbackSpanSec, 2);
                sectionNps[0] = Math.Round(hitTimesMs.Length / (fallbackSpanSec / 5.0), 1);
                peakToMeanRatio = meanNps > 0 ? Math.Round(peakNps / meanNps, 2) : 0;
            }
        }
        else if (hitTimesMs.Length == 1)
        {
            var fallbackSpanSec = Math.Max(chart.DurationSec, 1.0);
            meanNps = Math.Round(1.0 / fallbackSpanSec, 2);
            sectionNps[0] = Math.Round(1.0 / (fallbackSpanSec / 5.0), 1);
        }

        var patternShares = ExtractPatternShares(chart);
        var geom = AnalyzeGeometricPatterns(chart);

        double? ToSampleTimeSec(long absTick) => absTick >= 0 ? Math.Round(chart.TickToMs(absTick) / 1000.0, 1) : null;

        var peakSampleTimeSec = ToSampleTimeSec(peakTick);
        var firstSlide16_1TimeSec = ToSampleTimeSec(first16_1Tick);
        var firstFastSlideTimeSec = ToSampleTimeSec(firstFastTick);
        var firstThunderTimeSec = ToSampleTimeSec(firstThunderTick);
        var firstWifiTimeSec = ToSampleTimeSec(firstWifiTick);
        var firstBreakSlideTimeSec = ToSampleTimeSec(firstBreakSlideTick);
        var firstAntiRubTimeSec = ToSampleTimeSec(firstAntiRubTick);
        var longestSpinTimeSec = ToSampleTimeSec(geom.LongestSpinStartTick);
        var bestAccelSpinTimeSec = ToSampleTimeSec(geom.BestAccelSpinStartTick);
        var longestFastTrillTimeSec = ToSampleTimeSec(geom.LongestFastTrillStartTick);
        var longestJackTimeSec = ToSampleTimeSec(geom.LongestJackStartTick);

        var sampleTimeMap = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        if (peakSampleTimeSec.HasValue) sampleTimeMap["peak"] = peakSampleTimeSec.Value;
        if (firstSlide16_1TimeSec.HasValue) sampleTimeMap["slide_16_1"] = firstSlide16_1TimeSec.Value;
        if (firstFastSlideTimeSec.HasValue) sampleTimeMap["fast_slide"] = firstFastSlideTimeSec.Value;
        if (firstThunderTimeSec.HasValue) sampleTimeMap["thunder"] = firstThunderTimeSec.Value;
        if (firstWifiTimeSec.HasValue) sampleTimeMap["wifi"] = firstWifiTimeSec.Value;
        if (firstBreakSlideTimeSec.HasValue) sampleTimeMap["break_slide"] = firstBreakSlideTimeSec.Value;
        if (firstAntiRubTimeSec.HasValue) sampleTimeMap["anti_rub"] = firstAntiRubTimeSec.Value;
        if (longestSpinTimeSec.HasValue) sampleTimeMap["long_spin"] = longestSpinTimeSec.Value;
        if (bestAccelSpinTimeSec.HasValue) sampleTimeMap["accel_spin"] = bestAccelSpinTimeSec.Value;
        if (longestFastTrillTimeSec.HasValue) sampleTimeMap["fast_trill"] = longestFastTrillTimeSec.Value;
        if (longestJackTimeSec.HasValue) sampleTimeMap["jack"] = longestJackTimeSec.Value;

        return new Ma2ChartFeatureSummary(
            songId,
            diffIdx,
            file,
            isUtage,
            Math.Round(minBpm, 2),
            Math.Round(maxBpm, 2),
            Math.Round(mainBpm, 2),
            bpmChanges,
            chart.TotalBars,
            chart.DurationSec,
            chart.Slides.Count,
            breakSlides,
            chainSlides,
            slide16_1,
            slide8_1,
            slideUltraShort,
            fast100,
            fast120,
            minSlideMs.HasValue ? Math.Round(minSlideMs.Value, 1) : null,
            customWait,
            thunder,
            wifi,
            loopSlides,
            antiRub,
            highDivBars.Count,
            Math.Round(peakNps, 1),
            peakBar,
            first16_1,
            firstFast,
            firstThunder,
            firstWifi,
            firstBreakSlide,
            firstAntiRub,
            geom.LongestSpinLength,
            geom.LongestSpinBar,
            geom.AccelSpinCount,
            geom.OffbeatAccelSpinCount,
            geom.HasStrictOffbeatAccelSpin,
            geom.BestAccelSpinBar,
            geom.BestAccelSpinLength,
            geom.BestAccelSpinMinMs,
            geom.BestAccelSpinDesc,
            geom.LongestFastTrillLength,
            geom.LongestFastTrillBar,
            geom.LongestFastTrillMs,
            geom.LongestFastTrillDesc,
            geom.LongestJackLength,
            geom.LongestJackBar,
            geom.LongestJackMs,
            geom.LongestJackDesc,
            totalBreakCount,
            trueBreakCount,
            plainBreakTapCount,
            plainBreakStarCount,
            plainBreakHoldCount,
            exBreakCount,
            sameKeyAntiRub,
            pathCrossAntiRub,
            peakSampleTimeSec,
            firstSlide16_1TimeSec,
            firstFastSlideTimeSec,
            firstThunderTimeSec,
            firstWifiTimeSec,
            firstBreakSlideTimeSec,
            firstAntiRubTimeSec,
            longestSpinTimeSec,
            bestAccelSpinTimeSec,
            longestFastTrillTimeSec,
            longestJackTimeSec,
            sampleTimeMap,
            meanNps,
            sectionNps,
            peakToMeanRatio,
            endingToMeanRatio,
            endingBreakSharePct,
            patternShares);
    }

    internal static List<(Ma2SlideBody Head, List<Ma2SlideBody> Tail)> BuildSlideChains(Ma2Chart chart)
    {
        if (chart.Document is { } doc)
        {
            var bodies = chart.Slides.ToDictionary(s => s.EventId);
            return doc.Tracks.Slides.Select(t => (bodies[t.Root.EventId],
                t.Segments.Skip(1).Select(s => bodies[s.EventId]).ToList())).ToList();
        }

        // Public callers may also construct Ma2Chart directly without source records.
        var segments = chart.Slides.Select((s, i) => new SlideSegmentEvidence(i, null, s.StartButton, s.EndButton,
            s.Shape, s.AbsTick, s.AbsTick + s.WaitTicks, s.AbsTick + s.WaitTicks + s.ShootTicks, s.WaitTicks,
            s.ShootTicks, s.WaitMs, s.ShootMs, s.IsBreak, s.IsChain, null)).ToList();
        return Ma2Tracks.Connect(segments).Select(t => (chart.Slides[t.Root.EventId],
            t.Segments.Skip(1).Select(s => chart.Slides[s.EventId]).ToList())).ToList();
    }

    private static Ma2ChartPatternShares ExtractPatternShares(Ma2Chart chart)
    {
        // 1. Button-channel geometric pattern segmentation via MaiPlay.Core.PatternAnalyzer (pure O(N log N), no 240Hz solver)
        var dedupButtons = new Dictionary<(long AbsTick, int Button), (bool IsHold, int DurationTicks)>();
        void AddButton(long absTick, int button, bool isHold, int durationTicks)
        {
            if (button is < 1 or > 8) return;
            var key = (absTick, button);
            if (!dedupButtons.TryGetValue(key, out var cur) || (isHold && !cur.IsHold))
            {
                dedupButtons[key] = (isHold, durationTicks);
            }
        }

        foreach (var t in chart.Taps) AddButton(t.AbsTick, t.Button, isHold: false, durationTicks: 0);
        foreach (var st in chart.Stars) AddButton(st.AbsTick, st.Button, isHold: false, durationTicks: 0);
        foreach (var h in chart.Holds) AddButton(h.AbsTick, h.Button, isHold: true, durationTicks: h.DurationTicks);

        var buttonDemands = new List<GameplayDemand>(dedupButtons.Count);
        var demandId = 0;
        foreach (var kv in dedupButtons.OrderBy(k => k.Key.AbsTick).ThenBy(k => k.Key.Button))
        {
            var (absTick, btn) = kv.Key;
            var (isHold, durTicks) = kv.Value;
            var startSec = chart.TickToMs(absTick) / 1000.0;
            var durSec = isHold && durTicks > 0 ? chart.SpanMs(absTick, durTicks) / 1000.0 : 0.0;
            var kind = isHold ? NoteKind.Hold : NoteKind.Tap;
            var note = new ChartNote
            {
                Id = demandId,
                Kind = kind,
                Time = startSec,
                Duration = durSec,
                StartPosition = btn,
                EndPosition = btn
            };
            buttonDemands.Add(new GameplayDemand(
                demandId,
                note,
                InputChannel.Button,
                startSec,
                startSec + durSec,
                btn.ToString(CultureInfo.InvariantCulture)));
            demandId++;
        }

        int streamNotes = 0, trillNotes = 0, chordStreamNotes = 0, stairNotes = 0;
        int rotationNotes = 0, jackNotes = 0, anchorNotes = 0, sweepRelayNotes = 0, sweepNotes = 0;
        int sweepRelayCount = 0;

        if (buttonDemands.Count > 0)
        {
            var segments = PatternAnalyzer.Analyze(buttonDemands);
            foreach (var seg in segments)
            {
                var count = seg.Demands.Count;
                var avgStepSec = count > 1
                    ? (seg.Demands[^1].Start - seg.Demands[0].Start) / (count - 1)
                    : double.PositiveInfinity;

                switch (seg.Kind)
                {
                    case PatternKind.Stream:
                        streamNotes += count;
                        break;
                    case PatternKind.Trill:
                        if (avgStepSec <= 0.18) trillNotes += count;
                        break;
                    case PatternKind.ChordStream:
                        chordStreamNotes += count;
                        break;
                    case PatternKind.Stair:
                        stairNotes += count;
                        break;
                    case PatternKind.Rotation:
                        rotationNotes += count;
                        break;
                    case PatternKind.Jack:
                        if (avgStepSec <= 0.20) jackNotes += count;
                        break;
                    case PatternKind.Anchor:
                        if (avgStepSec <= 0.20) anchorNotes += count;
                        break;
                    case PatternKind.SweepRelay:
                        sweepRelayNotes += count;
                        sweepRelayCount++;
                        break;
                    case PatternKind.HoldSweep:
                    case PatternKind.ChordSweep:
                        sweepNotes += count;
                        break;
                }
            }
        }

        // 2. EachRatio (multi-note hits) & Button+Touch Interleaving (内外交互)
        var tickSummary = new SortedDictionary<long, (int Count, bool HasButton, bool HasTouch)>();
        void RecordTickHit(long absTick, bool isTouch)
        {
            if (tickSummary.TryGetValue(absTick, out var cur))
            {
                tickSummary[absTick] = (cur.Count + 1, cur.HasButton || !isTouch, cur.HasTouch || isTouch);
            }
            else
            {
                tickSummary[absTick] = (1, !isTouch, isTouch);
            }
        }

        foreach (var t in chart.Taps) RecordTickHit(t.AbsTick, isTouch: false);
        foreach (var st in chart.Stars) RecordTickHit(st.AbsTick, isTouch: false);
        foreach (var h in chart.Holds) RecordTickHit(h.AbsTick, isTouch: false);
        foreach (var tt in chart.Touches) RecordTickHit(tt.AbsTick, isTouch: true);

        var totalHitNotes = chart.Taps.Count + chart.Stars.Count + chart.Holds.Count + chart.Touches.Count;
        var eachHitNotes = 0;
        var interleavedTicks = 0;
        var prevHadButton = false;
        var prevHadTouch = false;
        var prevTimeMs = double.NegativeInfinity;
        var hasPrev = false;

        foreach (var (absTick, info) in tickSummary)
        {
            if (info.Count >= 2) eachHitNotes += info.Count;

            var tMs = chart.TickToMs(absTick);
            if (info.HasButton && info.HasTouch)
            {
                interleavedTicks++;
            }
            else if (hasPrev && (tMs - prevTimeMs) <= 240.0)
            {
                var prevButtonOnly = prevHadButton && !prevHadTouch;
                var prevTouchOnly = prevHadTouch && !prevHadButton;
                var curButtonOnly = info.HasButton && !info.HasTouch;
                var curTouchOnly = info.HasTouch && !info.HasButton;
                if ((prevButtonOnly && curTouchOnly) || (prevTouchOnly && curButtonOnly))
                {
                    interleavedTicks++;
                }
            }

            prevHadButton = info.HasButton;
            prevHadTouch = info.HasTouch;
            prevTimeMs = tMs;
            hasPrev = true;
        }

        // 3. True HoldLock (拘束): hits occurring strictly inside another sustained hold's active duration
        var holdSpans = new List<(double StartMs, double EndMs)>(chart.Holds.Count);
        foreach (var h in chart.Holds)
        {
            var durMs = chart.SpanMs(h.AbsTick, h.DurationTicks);
            if (durMs < 150.0) continue;
            var sMs = chart.TickToMs(h.AbsTick);
            holdSpans.Add((sMs + 35.0, sMs + durMs - 35.0));
        }
        foreach (var tt in chart.Touches)
        {
            if (tt.DurationTicks <= 0) continue;
            var durMs = chart.SpanMs(tt.AbsTick, tt.DurationTicks);
            if (durMs < 150.0) continue;
            var sMs = chart.TickToMs(tt.AbsTick);
            holdSpans.Add((sMs + 35.0, sMs + durMs - 35.0));
        }

        var holdLockHitCount = 0;
        if (holdSpans.Count > 0 && totalHitNotes > 0)
        {
            holdSpans.Sort((a, b) => a.StartMs.CompareTo(b.StartMs));
            var allHitMs = new List<double>(totalHitNotes);
            foreach (var t in chart.Taps) allHitMs.Add(chart.TickToMs(t.AbsTick));
            foreach (var st in chart.Stars) allHitMs.Add(chart.TickToMs(st.AbsTick));
            foreach (var h in chart.Holds) allHitMs.Add(chart.TickToMs(h.AbsTick));
            foreach (var tt in chart.Touches) allHitMs.Add(chart.TickToMs(tt.AbsTick));
            allHitMs.Sort();

            var activeEndMs = new List<double>(8);
            var hCursor = 0;
            foreach (var tMs in allHitMs)
            {
                while (hCursor < holdSpans.Count && holdSpans[hCursor].StartMs <= tMs)
                {
                    if (holdSpans[hCursor].EndMs >= tMs)
                    {
                        activeEndMs.Add(holdSpans[hCursor].EndMs);
                    }
                    hCursor++;
                }

                for (var idx = activeEndMs.Count - 1; idx >= 0; idx--)
                {
                    if (activeEndMs[idx] < tMs)
                    {
                        activeEndMs.RemoveAt(idx);
                    }
                }

                if (activeEndMs.Count > 0)
                {
                    holdLockHitCount++;
                }
            }
        }

        // 4. Concurrent overlapping slides (多星/星海) over merged logical slide spans
        var slideChains = BuildSlideChains(chart);
        var logicalSlides = new List<(double LaunchMs, double EndMs)>(slideChains.Count);
        foreach (var (head, tail) in slideChains)
        {
            var launchMs = chart.TickToMs(head.AbsTick + head.WaitTicks);
            var lastSeg = tail.Count > 0 ? tail[^1] : head;
            var endMs = chart.TickToMs(lastSeg.AbsTick + lastSeg.WaitTicks + lastSeg.ShootTicks);
            if (endMs < launchMs + 1.0) endMs = launchMs + 1.0;
            logicalSlides.Add((launchMs, endMs));
        }

        var maxConcurrentSlides = 0;
        var overlappingSlideCount = 0;
        if (logicalSlides.Count > 0)
        {
            logicalSlides.Sort((a, b) => a.LaunchMs != b.LaunchMs
                ? a.LaunchMs.CompareTo(b.LaunchMs)
                : a.EndMs.CompareTo(b.EndMs));

            const double OverlapGraceMs = 15.0;
            var overlapped = new bool[logicalSlides.Count];
            var maxEndSoFar = double.NegativeInfinity;
            var maxEndIdx = -1;
            for (var i = 0; i < logicalSlides.Count; i++)
            {
                var (sMs, eMs) = logicalSlides[i];
                if (maxEndIdx >= 0 && maxEndSoFar > sMs + OverlapGraceMs)
                {
                    overlapped[i] = true;
                    overlapped[maxEndIdx] = true;
                }

                if (eMs > maxEndSoFar)
                {
                    maxEndSoFar = eMs;
                    maxEndIdx = i;
                }
            }
            for (var i = 0; i < overlapped.Length; i++)
            {
                if (overlapped[i]) overlappingSlideCount++;
            }

            var events = new List<(double TimeMs, int Delta)>(logicalSlides.Count * 2);
            foreach (var (sMs, eMs) in logicalSlides)
            {
                var effectiveEnd = Math.Max(sMs + 0.5, eMs - OverlapGraceMs);
                events.Add((sMs, 1));
                events.Add((effectiveEnd, -1));
            }
            events.Sort((a, b) => a.TimeMs != b.TimeMs
                ? a.TimeMs.CompareTo(b.TimeMs)
                : a.Delta.CompareTo(b.Delta)); // process -1 before +1 at exact boundary

            var active = 0;
            foreach (var (_, delta) in events)
            {
                active += delta;
                if (active > maxConcurrentSlides) maxConcurrentSlides = active;
            }
        }

        static double Pct(int count, int denom) => denom > 0 ? Math.Round(100.0 * count / denom, 1) : 0;

        var btnDenom = buttonDemands.Count;
        var totalObjects = totalHitNotes + logicalSlides.Count;

        return new Ma2ChartPatternShares(
            StreamPct: Pct(streamNotes, btnDenom),
            TrillPct: Pct(trillNotes, btnDenom),
            ChordStreamPct: Pct(chordStreamNotes, btnDenom),
            EachPct: Pct(eachHitNotes, totalHitNotes),
            StairPct: Pct(stairNotes, btnDenom),
            RotationPct: Pct(rotationNotes, btnDenom),
            JackPct: Pct(jackNotes, btnDenom),
            AnchorPct: Pct(anchorNotes, btnDenom),
            HoldLockPct: Pct(holdLockHitCount, totalHitNotes),
            SweepRelayPct: Pct(sweepRelayNotes, btnDenom),
            SweepPct: Pct(sweepNotes, btnDenom),
            TouchPct: Pct(chart.Touches.Count, totalObjects),
            ButtonTouchInterleavePct: Pct(interleavedTicks, tickSummary.Count),
            MultiSlidePct: Pct(overlappingSlideCount, logicalSlides.Count),
            MaxConcurrentSlides: maxConcurrentSlides,
            SweepRelayCount: sweepRelayCount,
            HoldLockHitCount: holdLockHitCount);
    }

    /// <summary>
    ///     Render a measure range [startBar..endBar] into authentic, human- &amp; LLM-readable simai lines
    ///     annotated with measure numbers, live BPM, and exact slide timing notes.
    /// </summary>
    public static (List<string> Lines, List<string> SlideAnnotations) RenderSimaiRange(
        Ma2Chart chart,
        int startBar,
        int endBar,
        int maxAnnotations = 20, long startTick = 0, long endTick = long.MaxValue)
    {
        var res = chart.Resolution;
        startBar = Math.Max(0, startBar);
        endBar = Math.Min(Math.Max(0, chart.TotalBars - 1), endBar);

        // Group slides by (AbsTick, StartButton) and attach CN* chains onto their parent slides
        var slideChains = BuildSlideChains(chart);

        // Index events by bar -> relTick -> list of simai tokens
        var barEvents = new Dictionary<int, SortedDictionary<int, List<string>>>();
        void AddToken(long absTick, string token)
        {
            var bar = (int)(absTick / res);
            if (bar < startBar || bar > endBar || absTick < startTick || absTick > endTick) return;
            var rel = (int)(absTick % res);
            if (!barEvents.TryGetValue(bar, out var dict)) barEvents[bar] = dict = new SortedDictionary<int, List<string>>();
            if (!dict.TryGetValue(rel, out var list)) dict[rel] = list = [];
            list.Add(token);
        }

        foreach (var t in chart.Taps)
        {
            AddToken(t.AbsTick, $"{t.Button}{(t.IsBreak ? "b" : "")}{(t.IsEx ? "x" : "")}");
        }

        foreach (var h in chart.Holds)
        {
            AddToken(h.AbsTick, $"{h.Button}{(h.IsBreak ? "b" : "")}{(h.IsEx ? "x" : "")}h[{FormatDurationFraction(h.DurationTicks, res)}]");
        }

        foreach (var tt in chart.Touches)
        {
            var pos = tt.SensorGroup == "C" ? "C" : $"{tt.SensorGroup}{tt.Button}";
            var fw = tt.HasFirework ? "f" : "";
            var tok = tt.DurationTicks > 0
                ? $"{pos}h{fw}[{FormatDurationFraction(tt.DurationTicks, res)}]"
                : $"{pos}{fw}";
            AddToken(tt.AbsTick, tok);
        }

        // Group slides by star head (AbsTick, StartButton)
        // An ambiguous head cannot be attached by position. Emit every such star separately.
        var starMap = chart.Stars.GroupBy(s => (s.AbsTick, s.Button)).Where(g => g.Count() == 1)
            .ToDictionary(g => g.Key, g => g.Single());

        var usedStars = new HashSet<(long Tick, int Btn)>();
        var slidesByHead = slideChains.GroupBy(sc => (sc.Head.AbsTick, sc.Head.StartButton));
        var annotations = new List<string>();

        foreach (var group in slidesByHead)
        {
            var bar = (int)(group.Key.AbsTick / res);
            if (bar < startBar || bar > endBar) continue;

            var hasStar = starMap.TryGetValue(group.Key, out var star) &&
                (chart.Document == null || group.Any(branch => branch.Head.HeadId == star.EventId));
            if (hasStar) usedStars.Add(group.Key);
            var headPrefix = hasStar
                ? $"{star!.Button}{(star.IsBreak ? "b" : "")}{(star.IsEx ? "x" : "")}"
                : $"{group.Key.StartButton}!";

            var trackStrs = new List<string>();
            foreach (var (head, tail) in group)
            {
                var sb = new StringBuilder();
                sb.Append(FormatSlideSegment(head.StartButton, head.EndButton, head.Shape));
                foreach (var seg in tail)
                {
                    sb.Append(FormatSlideSegment(seg.StartButton, seg.EndButton, seg.Shape));
                }

                var totalShootTicks = head.ShootTicks + tail.Sum(t => t.ShootTicks);
                var totalShootMs = head.ShootMs + tail.Sum(t => t.ShootMs);
                var durSpec = head.WaitTicks * 4L == res
                    ? FormatDurationFraction(totalShootTicks, res)
                    : $"{head.WaitMs / 1000.0:F3}##{totalShootMs / 1000.0:F3}";

                var anyBreak = head.IsBreak || tail.Any(t => t.IsBreak);
                sb.Append('[').Append(durSpec).Append(']');
                if (anyBreak) sb.Append('b');
                trackStrs.Add(sb.ToString());

                if (annotations.Count < maxAnnotations)
                {
                    var relFrac = $"{head.AbsTick % res}/{res}";
                    var timeStr = FormatTimestamp(chart.TickToMs(head.AbsTick) / 1000.0);
                    annotations.Add(
                        $"约{timeStr} (bar {bar}+{relFrac}): {headPrefix}{sb} (wait={FormatDurationFraction(head.WaitTicks, res)}/{head.WaitMs:F0}ms, shoot={FormatDurationFraction(totalShootTicks, res)}/{totalShootMs:F1}ms @ {head.EffectiveBpm:F1}BPM)");
                }
            }

            AddToken(group.Key.AbsTick, headPrefix + string.Join("*", trackStrs));
        }

        foreach (var st in chart.Stars)
        {
            if (usedStars.Contains((st.AbsTick, st.Button))) continue;
            AddToken(st.AbsTick, $"{st.Button}${(st.IsBreak ? "b" : "")}{(st.IsEx ? "x" : "")}");
        }

        // Build simai lines measure by measure
        var lines = new List<string>();
        double lastEmittedBpm = -1;

        for (var bar = startBar; bar <= endBar; bar++)
        {
            var barStartTick = (long)bar * res;
            var barTimeStr = FormatTimestamp(chart.TickToMs(barStartTick) / 1000.0);
            var bpm = chart.GetBpmAtTick(barStartTick);
            var barBpmChanges = chart.BpmPoints
                .Where(b => b.AbsTick > barStartTick && b.AbsTick < barStartTick + res)
                .ToList();

            barEvents.TryGetValue(bar, out var events);
            var hasContent = events is { Count: > 0 } || barBpmChanges.Count > 0;
            if (!hasContent)
            {
                lines.Add($"M{bar} [{barTimeStr}] ({bpm:0.##} BPM) {{4}} ,,,,");
                lastEmittedBpm = bpm;
                continue;
            }

            var allOffsets = new HashSet<int>();
            if (events is not null)
            {
                foreach (var k in events.Keys) allOffsets.Add(k);
            }
            foreach (var bc in barBpmChanges) allOffsets.Add((int)(bc.AbsTick % res));

            var div = ChooseDivisor(allOffsets, res);
            var step = res / div;
            var sb = new StringBuilder();
            sb.Append($"M{bar} [{barTimeStr}] ");
            if (Math.Abs(bpm - lastEmittedBpm) >= 0.05 || bar == startBar)
            {
                sb.Append($"({bpm:0.##})");
                lastEmittedBpm = bpm;
            }
            sb.Append($"{{{div}}} ");

            for (var s = 0; s < div; s++)
            {
                var tick = s * step;
                var midBpm = barBpmChanges.FirstOrDefault(b => (int)(b.AbsTick % res) == tick);
                if (midBpm is not null)
                {
                    sb.Append($"({midBpm.Bpm:0.##})");
                    lastEmittedBpm = midBpm.Bpm;
                }

                if (events is not null && events.TryGetValue(tick, out var toks))
                {
                    sb.Append(string.Join("/", toks));
                }

                sb.Append(',');
            }

            lines.Add(sb.ToString());
        }

        return (lines, annotations);
    }

    public static List<int> FindPatternBars(Ma2Chart chart, Ma2ChartFeatureSummary summary, string pattern)
    {
        var p = pattern.Trim().ToLowerInvariant();
        var res = chart.Resolution;

        switch (p)
        {
            case "16:1":
            case "slide_16_1":
                return chart.Slides.Where(s => s.ShootTicks * 16L == res).Select(s => (int)(s.AbsTick / res)).Distinct().OrderBy(b => b).ToList();

            case "fast_slide":
            case "fast":
                return chart.Slides.Where(s => s.ShootMs > 0 && s.ShootMs <= 100.5).Select(s => (int)(s.AbsTick / res)).Distinct().OrderBy(b => b).ToList();

            case "thunder":
            case "闪电":
            case "s":
            case "z":
                return chart.Slides.Where(s => s.Shape is "SSL" or "SSR").Select(s => (int)(s.AbsTick / res)).Distinct().OrderBy(b => b).ToList();

            case "wifi":
            case "w":
                return chart.Slides.Where(s => s.Shape == "SF_").Select(s => (int)(s.AbsTick / res)).Distinct().OrderBy(b => b).ToList();

            case "break_slide":
            case "绝赞星":
            case "绝赞星星":
                return chart.Slides.Where(s => s.IsBreak).Select(s => (int)(s.AbsTick / res)).Distinct().OrderBy(b => b).ToList();

            case "true_break":
            case "真绝赞":
            case "无保护绝赞":
                return chart.Taps.Where(n => n.IsBreak && !n.IsEx).Select(n => (int)(n.AbsTick / res))
                    .Concat(chart.Stars.Where(n => n.IsBreak && !n.IsEx).Select(n => (int)(n.AbsTick / res)))
                    .Concat(chart.Holds.Where(n => n.IsBreak && !n.IsEx).Select(n => (int)(n.AbsTick / res)))
                    .Distinct()
                    .OrderBy(b => b)
                    .ToList();

            case "ex_break":
            case "保护套绝赞":
                return chart.Taps.Where(n => n.IsBreak && n.IsEx).Select(n => (int)(n.AbsTick / res))
                    .Concat(chart.Stars.Where(n => n.IsBreak && n.IsEx).Select(n => (int)(n.AbsTick / res)))
                    .Concat(chart.Holds.Where(n => n.IsBreak && n.IsEx).Select(n => (int)(n.AbsTick / res)))
                    .Distinct()
                    .OrderBy(b => b)
                    .ToList();

            case "chain_slide":
            case "一笔画":
                return chart.Slides.Where(s => s.IsChain).Select(s => (int)(s.AbsTick / res)).Distinct().OrderBy(b => b).ToList();

            case "custom_wait":
            case "延迟星":
                return chart.Slides.Where(s => !s.IsChain && s.WaitTicks * 4L != res).Select(s => (int)(s.AbsTick / res)).Distinct().OrderBy(b => b).ToList();

            case "bpm_change":
            case "变速":
                if (chart.Document is { } timed)
                    return timed.Clock.BpmChanges.Select(p => (int)(p.AbsTick / res)).Distinct().ToList();
                return chart.BpmPoints.Skip(1).Select(b => (int)(b.AbsTick / res)).Distinct().OrderBy(b => b).ToList();

            case "peak":
            case "最密":
            case "难点":
                return FindTopDenseBars(chart, maxClusters: 3);

            case "high_div":
            case "24分":
            case "32分":
            case "加速":
                return FindHighDivBars(chart);

            case "accel_spin":
            case "加速圈":
                return AnalyzeGeometricPatterns(chart).AccelSpinBars;

            case "spin_family":
            case "变速圈":
                if (chart.Document is not { } source) return [];
                return Ma2Matcher.MatchChart(source, new(PatternPreset.SpinFamily)).Items
                    .Select(p => (int)(p.StartTick / res)).Distinct().ToList();

            case "offbeat_accel_spin":
            case "非正拍加速圈":
                var offbeatGeom = AnalyzeGeometricPatterns(chart);
                return offbeatGeom.OffbeatAccelSpinBars.Count > 0 ? offbeatGeom.OffbeatAccelSpinBars : offbeatGeom.AccelSpinBars;

            case "spin":
            case "long_spin":
            case "转圈":
                return AnalyzeGeometricPatterns(chart).SpinBars;

            case "trill":
            case "fast_trill":
            case "交互":
                return AnalyzeGeometricPatterns(chart).FastTrillBars;

            case "jack":
            case "纵连":
                return AnalyzeGeometricPatterns(chart).JackBars;

            case "ending":
            case "尾杀":
                var start = Math.Max(0, (int)(chart.TotalBars * 0.8));
                return [start];

            case "anti_rub":
            case "防蹭":
            case "same_key_anti_rub":
            case "path_cross_anti_rub":
                var antiRubIdx = BuildAntiRubIndex(chart);
                var bars = new HashSet<int>();
                foreach (var s in chart.Slides)
                {
                    var (hasSameKey, hasPathCross) = ClassifySlideAntiRub(s, antiRubIdx);
                    var hit = p switch
                    {
                        "same_key_anti_rub" => hasSameKey,
                        "path_cross_anti_rub" => hasPathCross,
                        _ => hasSameKey || hasPathCross
                    };
                    if (hit)
                    {
                        bars.Add((int)(s.AbsTick / res));
                    }
                }
                return bars.OrderBy(b => b).ToList();

            default:
                // 1. If pattern looks like a button sequence (e.g. "7,8,7,8", "7878", "21876543", "2345"),
                //    match directly against the ordered hit-button stream regardless of simai divisor commas!
                if (TryExtractButtonSequence(pattern, out var btnSeq))
                {
                    var seqBars = FindButtonSequenceBars(chart, btnSeq);
                    if (seqBars.Count > 0) return seqBars;
                }

                // 2. Fallback: render entire chart and match substring case-insensitively
                var (allLines, _) = RenderSimaiRange(chart, 0, Math.Max(0, chart.TotalBars - 1), maxAnnotations: 0);
                var matched = new List<int>();
                for (var i = 0; i < allLines.Count; i++)
                {
                    if (allLines[i].Contains(pattern, StringComparison.OrdinalIgnoreCase))
                    {
                        matched.Add(i);
                    }
                }
                return matched;
        }
    }

    public static List<int> FindHighDivBars(Ma2Chart chart)
    {
        var uniqueHitTicks = chart.Taps.Select(x => x.AbsTick)
            .Concat(chart.Holds.Select(x => x.AbsTick))
            .Concat(chart.Stars.Select(x => x.AbsTick))
            .Concat(chart.Touches.Select(x => x.AbsTick))
            .Distinct()
            .OrderBy(t => t)
            .ToArray();

        var bars = new HashSet<int>();
        for (var i = 1; i < uniqueHitTicks.Length; i++)
        {
            var delta = uniqueHitTicks[i] - uniqueHitTicks[i - 1];
            if (delta > 0 && delta <= chart.Resolution / 24)
            {
                bars.Add((int)(uniqueHitTicks[i] / chart.Resolution));
            }
        }
        return bars.OrderBy(b => b).ToList();
    }

    public static List<int> FindTopDenseBars(Ma2Chart chart, int maxClusters = 5)
    {
        var counts = new Dictionary<int, int>();
        void Count(long absTick)
        {
            var b = (int)(absTick / chart.Resolution);
            counts[b] = counts.GetValueOrDefault(b) + 1;
        }
        foreach (var n in chart.Taps) Count(n.AbsTick);
        foreach (var n in chart.Holds) Count(n.AbsTick);
        foreach (var n in chart.Stars) Count(n.AbsTick);
        foreach (var n in chart.Touches) Count(n.AbsTick);

        var picked = new List<int>();
        foreach (var (bar, _) in counts.OrderByDescending(kv => kv.Value).ThenBy(kv => kv.Key))
        {
            if (picked.Any(p => Math.Abs(p - bar) <= 4)) continue;
            picked.Add(bar);
            if (picked.Count >= maxClusters) break;
        }
        return picked;
    }

    public static Ma2GeometricAnalysis AnalyzeGeometricPatterns(Ma2Chart chart)
    {
        var res = chart.Resolution > 0 ? chart.Resolution : 384;
        bool OnBeat(long tick) => chart.Document is { } doc
            ? doc.Clock.Position(tick).BeatOffset.Numerator == 0 : tick % res * 4 % res == 0;
        var maxStepTicks = res / 8; // <= 8th note

        // Build chronological button-hit stream (Taps + Holds + Star heads)
        var byTick = new SortedDictionary<long, (byte Mask, bool HasBreak)>();
        void AddHit(long absTick, int button, bool isBreak)
        {
            if (button is < 1 or > 8) return;
            var bit = (byte)(1 << (button - 1));
            if (byTick.TryGetValue(absTick, out var cur))
            {
                byTick[absTick] = ((byte)(cur.Mask | bit), cur.HasBreak || isBreak);
            }
            else
            {
                byTick[absTick] = (bit, isBreak);
            }
        }

        foreach (var n in chart.Taps) AddHit(n.AbsTick, n.Button, n.IsBreak);
        foreach (var n in chart.Holds) AddHit(n.AbsTick, n.Button, n.IsBreak);
        foreach (var n in chart.Stars) AddHit(n.AbsTick, n.Button, n.IsBreak);

        var hits = new (long AbsTick, byte Mask, bool HasBreak)[byTick.Count];
        var idx = 0;
        foreach (var kv in byTick)
        {
            hits[idx++] = (kv.Key, kv.Value.Mask, kv.Value.HasBreak);
        }

        var nHits = hits.Length;
        var longestSpinLen = 0;
        var longestSpinBar = -1;
        long longestSpinStartTick = -1;
        var spinBars = new HashSet<int>();

        var accelSpinCount = 0;
        var offbeatAccelSpinCount = 0;
        var hasStrictOffbeatAccel = false;
        var bestAccelScore = -1.0;
        var bestAccelBar = -1;
        long bestAccelStartTick = -1;
        var bestAccelLen = 0;
        double? bestAccelMinMs = null;
        string? bestAccelDesc = null;
        var accelSpinBars = new HashSet<int>();
        var offbeatAccelSpinBars = new HashSet<int>();

        // 1. Detect directional spins (CW / CCW) & accelerating spins
        var i = 0;
        while (i < nHits - 1)
        {
            var bestDir = 0;
            var bestStartBit = -1;
            var bestEnd = i;

            for (var d = -1; d <= 1; d += 2)
            {
                var dt0 = hits[i + 1].AbsTick - hits[i].AbsTick;
                if (dt0 <= 0 || dt0 > maxStepTicks) continue;

                var mask0 = hits[i].Mask;
                var mask1 = hits[i + 1].Mask;
                for (var sb = 0; sb < 8; sb++)
                {
                    if ((mask0 & (1 << sb)) == 0) continue;
                    var nxt0 = (sb + d + 8) & 7;
                    if ((mask1 & (1 << nxt0)) == 0) continue;

                    var curBit = sb;
                    var j = i;
                    while (j + 1 < nHits)
                    {
                        var dt = hits[j + 1].AbsTick - hits[j].AbsTick;
                        if (dt <= 0 || dt > maxStepTicks) break;
                        var nextBit = (curBit + d + 8) & 7;
                        if ((hits[j + 1].Mask & (1 << nextBit)) != 0)
                        {
                            curBit = nextBit;
                            j++;
                        }
                        else
                        {
                            break;
                        }
                    }

                    if (j > bestEnd)
                    {
                        bestEnd = j;
                        bestDir = d;
                        bestStartBit = sb;
                    }
                }
            }

            var startIdx = i;
            var runLen = bestEnd - startIdx + 1;

            // Trim false-glued trill tail (e.g. 5-4-5-6-7-8 where '4' is plain tap right before on-beat '5')
            if (runLen >= 9 && startIdx > 0 && bestStartBit >= 0)
            {
                var firstDt = hits[startIdx + 1].AbsTick - hits[startIdx].AbsTick;
                var prevDt = hits[startIdx].AbsTick - hits[startIdx - 1].AbsTick;
                var nextBit = (bestStartBit + bestDir + 8) & 7;
                var isSingleNote = (hits[startIdx].Mask & (hits[startIdx].Mask - 1)) == 0;
                if (prevDt == firstDt &&
                    isSingleNote &&
                    !hits[startIdx].HasBreak &&
                    !OnBeat(hits[startIdx].AbsTick) &&
                    OnBeat(hits[startIdx + 1].AbsTick) &&
                    (hits[startIdx - 1].Mask & (1 << nextBit)) != 0)
                {
                    startIdx++;
                    runLen--;
                }
            }

            if (runLen >= 8)
            {
                var startBar = (int)(hits[startIdx].AbsTick / res);
                var endBar = (int)(hits[bestEnd].AbsTick / res);
                spinBars.Add(startBar);
                if (runLen > longestSpinLen)
                {
                    longestSpinLen = runLen;
                    longestSpinBar = startBar;
                    longestSpinStartTick = hits[startIdx].AbsTick;
                }

                // Group consecutive steps into constant-speed segments
                var segs = new List<(long Dt, double Ms, int Steps, long StartTick)>();
                for (var k = startIdx; k < bestEnd; k++)
                {
                    var t0 = hits[k].AbsTick;
                    var t1 = hits[k + 1].AbsTick;
                    var dt = t1 - t0;
                    var ms = chart.SpanMs(t0, (int)dt);
                    if (segs.Count == 0 ||
                        segs[^1].Dt != dt ||
                        Math.Abs(segs[^1].Ms - ms) > Math.Max(2.0, segs[^1].Ms * 0.06))
                    {
                        segs.Add((dt, ms, 1, t0));
                    }
                    else
                    {
                        var last = segs[^1];
                        segs[^1] = (last.Dt, last.Ms, last.Steps + 1, last.StartTick);
                    }
                }

                // Detect genuine acceleration transitions (both sides >= 3 steps, >=13% faster, target <= 95ms, source <= 165ms)
                var firstAccelIdx = -1;
                var transOffbeat = false;
                var nonFullCircle = false;
                var minTargetMs = double.MaxValue;
                var maxSourceMs = 0.0;

                for (var s = 0; s < segs.Count - 1; s++)
                {
                    var a = segs[s];
                    var b = segs[s + 1];
                    if (a.Steps >= 3 && b.Steps >= 3 && b.Ms <= a.Ms * 0.87 && b.Ms <= 95.0 && a.Ms <= 165.0)
                    {
                        if (firstAccelIdx < 0) firstAccelIdx = s;
                        if (b.Ms < minTargetMs) minTargetMs = b.Ms;
                        if (a.Ms > maxSourceMs) maxSourceMs = a.Ms;
                        if (!OnBeat(b.StartTick)) transOffbeat = true;
                        if (a.Steps % 8 != 0) nonFullCircle = true;
                    }
                }

                if (firstAccelIdx >= 0)
                {
                    var activeSegs = segs.Skip(firstAccelIdx).ToList();
                    var activeLen = activeSegs.Sum(sg => sg.Steps) + 1;
                    var activeStartTick = activeSegs[0].StartTick;
                    var activeStartBar = (int)(activeStartTick / res);
                    var startOffbeat = !OnBeat(activeStartTick);

                    if (activeLen >= 10)
                    {
                        accelSpinCount++;
                        accelSpinBars.Add(activeStartBar);

                        var isStrictOffbeat = startOffbeat || transOffbeat;
                        var isOffbeatOrNonFull = isStrictOffbeat || nonFullCircle;
                        var isFastAccel = minTargetMs <= 65.0 && activeSegs[0].Ms <= 125.0;
                        if (isOffbeatOrNonFull)
                        {
                            offbeatAccelSpinCount++;
                            offbeatAccelSpinBars.Add(activeStartBar);
                        }

                        // Prioritize fast (>=16th->24th/32nd) & genuinely off-beat/non-full-circle accelerating spins
                        var score = activeLen
                            + (isFastAccel ? 40.0 : 0.0)
                            + (isStrictOffbeat ? 18.0 : nonFullCircle ? 6.0 : 0.0)
                            + (minTargetMs <= 45.0 ? 5.0 : 0.0);
                        if (score > bestAccelScore)
                        {
                            bestAccelScore = score;
                            bestAccelBar = activeStartBar;
                            bestAccelStartTick = activeStartTick;
                            bestAccelLen = activeLen;
                            bestAccelMinMs = Math.Round(minTargetMs, 1);
                            hasStrictOffbeatAccel = isStrictOffbeat && isFastAccel;

                            var segDesc = string.Join("→", activeSegs.Select(sg => $"{FormatStepDiv(sg.Dt, res)}({sg.Ms:F1}ms)×{sg.Steps}"));
                            var tags = new List<string>(3);
                            if (startOffbeat) tags.Add("反拍起手");
                            if (transOffbeat) tags.Add("非正拍加速");
                            if (nonFullCircle) tags.Add("非整圈");
                            var tagStr = tags.Count > 0 ? $" [{string.Join("/", tags)}]" : "";
                            var locStr = FormatTimeAndSection(chart, activeStartTick);
                            bestAccelDesc = $"{locStr} {activeLen}键 {(bestDir == 1 ? "CW" : "CCW")} {segDesc}{tagStr}";
                        }
                    }
                }

                i = bestEnd;
            }
            else
            {
                i++;
            }
        }

        // 2. Detect fast alternating trills (A-B-A-B... length >= 8, step <= 105ms)
        var longestTrillLen = 0;
        var longestTrillBar = -1;
        long longestTrillStartTick = -1;
        double? longestTrillMs = null;
        string? longestTrillDesc = null;
        var trillBars = new HashSet<int>();

        i = 0;
        while (i < nHits - 3)
        {
            var m0 = hits[i].Mask;
            var m1 = hits[i + 1].Mask;
            if (m0 != m1 && (m0 & (m0 - 1)) == 0 && (m1 & (m1 - 1)) == 0)
            {
                var dt0 = hits[i + 1].AbsTick - hits[i].AbsTick;
                var ms0 = dt0 > 0 ? chart.SpanMs(hits[i].AbsTick, (int)dt0) : 999.0;
                if (dt0 > 0 && ms0 <= 105.0)
                {
                    var j = i + 1;
                    var totalMs = ms0;
                    var steps = 1;
                    while (j + 1 < nHits)
                    {
                        var expectedMask = ((j + 1 - i) % 2 == 0) ? m0 : m1;
                        if (hits[j + 1].Mask != expectedMask) break;
                        var dt = hits[j + 1].AbsTick - hits[j].AbsTick;
                        var ms = dt > 0 ? chart.SpanMs(hits[j].AbsTick, (int)dt) : 999.0;
                        if (dt <= 0 || ms > 105.0 || Math.Abs(ms - ms0) > Math.Max(4.0, ms0 * 0.15)) break;
                        totalMs += ms;
                        steps++;
                        j++;
                    }

                    var len = j - i + 1;
                    if (len >= 8)
                    {
                        var bar = (int)(hits[i].AbsTick / res);
                        var avgMs = Math.Round(totalMs / steps, 1);
                        trillBars.Add(bar);
                        if (len > longestTrillLen || (len == longestTrillLen && (!longestTrillMs.HasValue || avgMs < longestTrillMs.Value)))
                        {
                            longestTrillLen = len;
                            longestTrillBar = bar;
                            longestTrillStartTick = hits[i].AbsTick;
                            longestTrillMs = avgMs;
                            longestTrillDesc = $"{FormatTimeAndSection(chart, hits[i].AbsTick)} {len}键 {MaskToButton(m0)}-{MaskToButton(m1)}交互 ({avgMs:F1}ms/键)";
                        }
                        i = j;
                        continue;
                    }
                }
            }
            i++;
        }

        // 3. Detect fast single-button jacks (A-A-A-A... length >= 4, step <= 165ms)
        //    Require zero intervening hits on other buttons between consecutive hits of button b
        //    so >=182 BPM 16th alternating trills (where same-button gap is <=165ms) are never misclassified as jacks.
        var longestJackLen = 0;
        var longestJackBar = -1;
        long longestJackStartTick = -1;
        double? longestJackMs = null;
        string? longestJackDesc = null;
        var jackBars = new HashSet<int>();

        for (var b = 0; b < 8; b++)
        {
            var bit = (byte)(1 << b);
            var runStart = -1;
            var runCount = 0;
            var lastTick = -1L;
            var totalMs = 0.0;

            for (var k = 0; k < nHits; k++)
            {
                if ((hits[k].Mask & bit) == 0)
                {
                    // Intervening note on another button breaks a consecutive single-button jack
                    if (runStart >= 0)
                    {
                        RecordJack(runStart, runCount, totalMs, b);
                        runStart = -1;
                        runCount = 0;
                        lastTick = -1L;
                        totalMs = 0;
                    }
                    continue;
                }

                if (runStart < 0)
                {
                    runStart = k;
                    runCount = 1;
                    lastTick = hits[k].AbsTick;
                    totalMs = 0;
                }
                else
                {
                    var dt = hits[k].AbsTick - lastTick;
                    var ms = dt > 0 ? chart.SpanMs(lastTick, (int)dt) : 999.0;
                    if (dt > 0 && dt <= maxStepTicks && ms <= 165.0)
                    {
                        runCount++;
                        totalMs += ms;
                        lastTick = hits[k].AbsTick;
                    }
                    else
                    {
                        RecordJack(runStart, runCount, totalMs, b);
                        runStart = k;
                        runCount = 1;
                        lastTick = hits[k].AbsTick;
                        totalMs = 0;
                    }
                }
            }
            RecordJack(runStart, runCount, totalMs, b);
        }

        void RecordJack(int runStartIdx, int count, double sumMs, int btnBit)
        {
            if (runStartIdx < 0 || count < 4) return;
            var bar = (int)(hits[runStartIdx].AbsTick / res);
            var avgMs = Math.Round(sumMs / (count - 1), 1);
            jackBars.Add(bar);
            if (count > longestJackLen || (count == longestJackLen && (!longestJackMs.HasValue || avgMs < longestJackMs.Value)))
            {
                longestJackLen = count;
                longestJackBar = bar;
                longestJackStartTick = hits[runStartIdx].AbsTick;
                longestJackMs = avgMs;
                longestJackDesc = $"{FormatTimeAndSection(chart, hits[runStartIdx].AbsTick)} {count}连 {btnBit + 1}号键 ({avgMs:F1}ms/键)";
            }
        }

        return new Ma2GeometricAnalysis(
            longestSpinLen,
            longestSpinBar,
            spinBars.OrderBy(x => x).ToList(),
            accelSpinCount,
            offbeatAccelSpinCount,
            hasStrictOffbeatAccel,
            bestAccelBar,
            bestAccelLen,
            bestAccelMinMs,
            bestAccelDesc,
            accelSpinBars.OrderBy(x => x).ToList(),
            offbeatAccelSpinBars.OrderBy(x => x).ToList(),
            longestTrillLen,
            longestTrillBar,
            longestTrillMs,
            longestTrillDesc,
            trillBars.OrderBy(x => x).ToList(),
            longestJackLen,
            longestJackBar,
            longestJackMs,
            longestJackDesc,
            jackBars.OrderBy(x => x).ToList(),
            longestSpinStartTick,
            bestAccelStartTick,
            longestTrillStartTick,
            longestJackStartTick);
    }

    public static string FormatTimestamp(double seconds)
    {
        if (seconds < 0 || double.IsNaN(seconds) || double.IsInfinity(seconds)) return "0:00";
        var total = (int)Math.Round(seconds);
        return $"{total / 60}:{total % 60:D2}";
    }

    public static string FormatSongSection(double seconds, double durationSec)
    {
        if (durationSec <= 1.0) return "中段";
        var ratio = Math.Clamp(seconds / durationSec, 0.0, 1.0);
        if (ratio < 0.12) return "开头";
        if (ratio < 0.35) return "前段";
        if (ratio < 0.62) return "中段";
        if (ratio < 0.80) return "后半段";
        return "尾杀";
    }

    public static string FormatTimeAndSection(Ma2Chart chart, long absTick)
    {
        var sec = chart.TickToMs(absTick) / 1000.0;
        return $"约{FormatTimestamp(sec)}({FormatSongSection(sec, chart.DurationSec)})";
    }

    private static string FormatStepDiv(long dt, int res)
        => dt > 0 && res % dt == 0 ? $"{res / dt}分" : $"{dt}t";

    private static int MaskToButton(byte mask)
    {
        for (var b = 0; b < 8; b++)
        {
            if ((mask & (1 << b)) != 0) return b + 1;
        }
        return 1;
    }

    private static bool TryExtractButtonSequence(string raw, out int[] buttons)
    {
        buttons = [];
        var list = new List<int>();
        foreach (var ch in raw)
        {
            if (ch is >= '1' and <= '8')
            {
                list.Add(ch - '0');
            }
            else if (ch is ',' or ' ' or '/' or '-' or '→' or '>' or 'b' or 'B' or 'x' or 'X')
            {
                continue;
            }
            else
            {
                return false;
            }
        }

        if (list.Count < 3) return false;
        buttons = list.ToArray();
        return true;
    }

    private static List<int> FindButtonSequenceBars(Ma2Chart chart, int[] targetButtons)
    {
        // Order button hits chronologically across the entire chart (so patterns crossing bar lines still match!)
        var events = new List<(long AbsTick, int Button)>(chart.Taps.Count + chart.Holds.Count + chart.Stars.Count);
        foreach (var n in chart.Taps) events.Add((n.AbsTick, n.Button));
        foreach (var n in chart.Holds) events.Add((n.AbsTick, n.Button));
        foreach (var n in chart.Stars) events.Add((n.AbsTick, n.Button));
        events.Sort((a, b) => a.AbsTick != b.AbsTick ? a.AbsTick.CompareTo(b.AbsTick) : a.Button.CompareTo(b.Button));

        var matchedBars = new HashSet<int>();
        var m = targetButtons.Length;
        for (var i = 0; i <= events.Count - m; i++)
        {
            var ok = true;
            for (var j = 0; j < m; j++)
            {
                if (events[i + j].Button != targetButtons[j])
                {
                    ok = false;
                    break;
                }
            }
            if (ok)
            {
                matchedBars.Add((int)(events[i].AbsTick / chart.Resolution));
            }
        }

        return matchedBars.OrderBy(b => b).ToList();
    }

    public static string FormatDurationFraction(int ticks, int resolution)
    {
        if (ticks <= 0) return "16:0";
        var g = Gcd(ticks, resolution);
        var num = ticks / g;
        var den = resolution / g;
        // Prefer at least 4 as denominator (simai standard: 4:1 instead of 1:1/4)
        while (den < 4)
        {
            den *= 2;
            num *= 2;
        }
        return $"{den}:{num}";
    }

    private static string FormatSlideSegment(int startBtn, int endBtn, string shape)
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
            "SLL" => $"V{((startBtn - 1 + 6) % 8) + 1}{endBtn}",
            "SLR" => $"V{((startBtn - 1 + 2) % 8) + 1}{endBtn}",
            "SF_" => $"w{endBtn}",
            _     => $"-{endBtn}"
        };
    }

    private static int ChooseDivisor(HashSet<int> offsets, int resolution)
    {
        foreach (var d in PreferredDivisors)
        {
            if (resolution % d != 0) continue;
            var step = resolution / d;
            if (offsets.All(o => o % step == 0)) return d;
        }
        return resolution;
    }

    private static int Gcd(int a, int b)
    {
        while (b != 0)
        {
            var t = a % b;
            a = b;
            b = t;
        }
        return Math.Max(1, a);
    }

    private sealed class AntiRubHitIndex
    {
        public long[][] ButtonHits { get; } = new long[9][];
        public Dictionary<(string Group, int Button), long[]> TouchHits { get; } = new();
    }

    private static AntiRubHitIndex BuildAntiRubIndex(Ma2Chart chart)
    {
        var byBtn = new List<long>[9];
        for (var b = 1; b <= 8; b++) byBtn[b] = [];

        foreach (var n in chart.Taps)
        {
            if (n.Button is >= 1 and <= 8) byBtn[n.Button].Add(n.AbsTick);
        }
        foreach (var n in chart.Holds)
        {
            if (n.Button is >= 1 and <= 8) byBtn[n.Button].Add(n.AbsTick);
        }
        foreach (var n in chart.Stars)
        {
            if (n.Button is >= 1 and <= 8) byBtn[n.Button].Add(n.AbsTick);
        }

        var index = new AntiRubHitIndex();
        for (var b = 1; b <= 8; b++)
        {
            index.ButtonHits[b] = byBtn[b].Distinct().OrderBy(t => t).ToArray();
        }

        var touchBuckets = new Dictionary<(string Group, int Button), List<long>>();
        foreach (var tt in chart.Touches)
        {
            var grp = string.IsNullOrWhiteSpace(tt.SensorGroup) ? "C" : tt.SensorGroup.Trim().ToUpperInvariant();
            var btn = grp == "C" ? 0 : tt.Button;
            var key = (grp, btn);
            if (!touchBuckets.TryGetValue(key, out var list))
            {
                touchBuckets[key] = list = [];
            }
            list.Add(tt.AbsTick);
        }

        foreach (var (key, list) in touchBuckets)
        {
            index.TouchHits[key] = list.Distinct().OrderBy(t => t).ToArray();
        }

        return index;
    }

    private static bool HasTickInOpenWindow(long[]? sortedTicks, long startExclusive, long endExclusive)
    {
        if (sortedTicks is null || sortedTicks.Length == 0 || endExclusive <= startExclusive + 1) return false;
        var idx = Array.BinarySearch(sortedTicks, startExclusive + 1);
        if (idx < 0) idx = ~idx;
        return idx < sortedTicks.Length && sortedTicks[idx] < endExclusive;
    }

    private static bool HasTouchInWindow(AntiRubHitIndex index, string group, int button, long startExclusive, long endExclusive)
    {
        var key = (group, group == "C" ? 0 : button);
        return index.TouchHits.TryGetValue(key, out var ticks) && HasTickInOpenWindow(ticks, startExclusive, endExclusive);
    }

    /// <summary>
    ///     Classify whether a non-chain slide genuinely suffers from anti-rub interference during its wait window
    ///     (AbsTick &lt; t &lt; AbsTick + WaitTicks):
    ///     - SameKey: another note hits the slide's exact start button (or outer sensor A{start}).
    ///     - PathCross: another note hits a sensor/button on the slide's immediate first segment after leaving A{start}.
    /// </summary>
    private static (bool SameKey, bool PathCross) ClassifySlideAntiRub(Ma2SlideBody s, AntiRubHitIndex index)
    {
        if (s.IsChain || s.WaitTicks <= 0 || s.StartButton is < 1 or > 8)
            return (false, false);

        var startTick = s.AbsTick;
        var launchTick = s.AbsTick + s.WaitTicks;
        var start = s.StartButton;
        var end = s.EndButton;

        var sameKey = HasTickInOpenWindow(index.ButtonHits[start], startTick, launchTick)
                   || HasTouchInWindow(index, "A", start, startTick, launchTick);

        var cw1 = (start % 8) + 1;
        var ccw1 = ((start - 2 + 8) % 8) + 1;
        var cwDist = (end - start + 8) % 8;
        var ccwDist = (start - end + 8) % 8;

        var pathCross = false;
        switch (s.Shape)
        {
            case "SCR":
            case "SLR":
                pathCross = HasTickInOpenWindow(index.ButtonHits[cw1], startTick, launchTick)
                         || HasTouchInWindow(index, "A", cw1, startTick, launchTick)
                         || HasTouchInWindow(index, "D", cw1, startTick, launchTick)
                         || HasTouchInWindow(index, "E", cw1, startTick, launchTick)
                         || (s.Shape == "SLR" && HasTouchInWindow(index, "B", cw1, startTick, launchTick));
                break;

            case "SCL":
            case "SLL":
                pathCross = HasTickInOpenWindow(index.ButtonHits[ccw1], startTick, launchTick)
                         || HasTouchInWindow(index, "A", ccw1, startTick, launchTick)
                         || HasTouchInWindow(index, "D", start, startTick, launchTick)
                         || HasTouchInWindow(index, "E", start, startTick, launchTick)
                         || (s.Shape == "SLL" && HasTouchInWindow(index, "B", ccw1, startTick, launchTick));
                break;

            case "SI_":
                if (cwDist == 1)
                {
                    pathCross = HasTickInOpenWindow(index.ButtonHits[cw1], startTick, launchTick)
                             || HasTouchInWindow(index, "A", cw1, startTick, launchTick)
                             || HasTouchInWindow(index, "D", cw1, startTick, launchTick)
                             || HasTouchInWindow(index, "E", cw1, startTick, launchTick);
                }
                else if (ccwDist == 1)
                {
                    pathCross = HasTickInOpenWindow(index.ButtonHits[ccw1], startTick, launchTick)
                             || HasTouchInWindow(index, "A", ccw1, startTick, launchTick)
                             || HasTouchInWindow(index, "D", start, startTick, launchTick)
                             || HasTouchInWindow(index, "E", start, startTick, launchTick);
                }
                else if (cwDist == 2)
                {
                    pathCross = HasTickInOpenWindow(index.ButtonHits[cw1], startTick, launchTick)
                             || HasTouchInWindow(index, "A", cw1, startTick, launchTick)
                             || HasTouchInWindow(index, "E", cw1, startTick, launchTick)
                             || HasTouchInWindow(index, "B", start, startTick, launchTick)
                             || HasTouchInWindow(index, "B", cw1, startTick, launchTick);
                }
                else if (ccwDist == 2)
                {
                    pathCross = HasTickInOpenWindow(index.ButtonHits[ccw1], startTick, launchTick)
                             || HasTouchInWindow(index, "A", ccw1, startTick, launchTick)
                             || HasTouchInWindow(index, "E", start, startTick, launchTick)
                             || HasTouchInWindow(index, "B", start, startTick, launchTick)
                             || HasTouchInWindow(index, "B", ccw1, startTick, launchTick);
                }
                else if (cwDist == 3)
                {
                    pathCross = HasTouchInWindow(index, "B", start, startTick, launchTick)
                             || HasTouchInWindow(index, "B", cw1, startTick, launchTick)
                             || HasTouchInWindow(index, "E", cw1, startTick, launchTick);
                }
                else if (ccwDist == 3)
                {
                    pathCross = HasTouchInWindow(index, "B", start, startTick, launchTick)
                             || HasTouchInWindow(index, "B", ccw1, startTick, launchTick)
                             || HasTouchInWindow(index, "E", start, startTick, launchTick);
                }
                else
                {
                    // Diametric (cwDist == 4) or 0: passes B{start} -> C
                    pathCross = HasTouchInWindow(index, "B", start, startTick, launchTick)
                             || HasTouchInWindow(index, "C", 0, startTick, launchTick);
                }
                break;

            case "SV_":
            case "SF_":
                pathCross = HasTouchInWindow(index, "B", start, startTick, launchTick)
                         || HasTouchInWindow(index, "C", 0, startTick, launchTick);
                break;

            case "SSL":
            case "SUL":
            case "SXL":
                pathCross = HasTouchInWindow(index, "B", start, startTick, launchTick)
                         || HasTouchInWindow(index, "B", ccw1, startTick, launchTick)
                         || HasTouchInWindow(index, "E", start, startTick, launchTick)
                         || (s.Shape == "SSL" && HasTouchInWindow(index, "C", 0, startTick, launchTick));
                break;

            case "SSR":
            case "SUR":
            case "SXR":
                pathCross = HasTouchInWindow(index, "B", start, startTick, launchTick)
                         || HasTouchInWindow(index, "B", cw1, startTick, launchTick)
                         || HasTouchInWindow(index, "E", cw1, startTick, launchTick)
                         || (s.Shape == "SSR" && HasTouchInWindow(index, "C", 0, startTick, launchTick));
                break;
        }

        return (sameKey, pathCross);
    }
}

/// <summary>Scoring counts for a single resolved physical chart.</summary>
public sealed record Ma2ScoreProjection(ChartKey Key, int TrueBreakCount, int ExBreakCount, int BreakSlideCount)
{
    public int TotalBreakCount => TrueBreakCount + ExBreakCount + BreakSlideCount;
    public int PlainBreakTapCount { get; init; }
    public int PlainBreakStarCount { get; init; }
    public int PlainBreakHoldCount { get; init; }
}

public sealed class Ma2CatalogSnapshot
{
    private readonly Ma2ChartCatalog? _owner;
    private readonly ILookup<(long Song, int Level), ChartKey> _byLevel;

    internal Ma2CatalogSnapshot(string? root, ImmutableDictionary<ChartKey, Ma2ManifestChart> charts,
        ImmutableDictionary<long, Ma2ManifestSong> songs, ImmutableArray<ChartDiagnostic> diagnostics,
        Ma2ChartCatalog? owner = null)
    {
        (Root, Charts, SongsById, Diagnostics, _owner) = (root, charts, songs, diagnostics, owner);
        ChartKeys = charts.Keys.ToImmutableArray();
        _byLevel = ChartKeys.ToLookup(k => (k.SongId, k.DiffIdx));
    }

    internal static readonly Ma2CatalogSnapshot Empty = new(null,
        ImmutableDictionary<ChartKey, Ma2ManifestChart>.Empty, ImmutableDictionary<long, Ma2ManifestSong>.Empty, []);
    private string? Root { get; }
    public ImmutableDictionary<ChartKey, Ma2ManifestChart> Charts { get; }
    public ImmutableDictionary<long, Ma2ManifestSong> SongsById { get; }
    public ImmutableArray<ChartDiagnostic> Diagnostics { get; }
    public IReadOnlyCollection<ChartKey> ChartKeys { get; }
    public bool IsAvailable => SongsById.Count > 0;

    public Ma2Document? LoadDocument(ChartKey key)
    {
        if (Root == null || !Charts.ContainsKey(key)) return null;
        try { return Ma2Document.Read(Ma2IndexBuilder.SourcePath(Root, key.RelativeFile), key); }
        catch (Exception ex) when (SourceFailure(ex)) { return null; }
    }

    public string[]? SourceLines(Ma2Document document)
    {
        if (Root == null || !Charts.ContainsKey(document.Key)) return null;
        try
        {
            var bytes = File.ReadAllBytes(Ma2IndexBuilder.SourcePath(Root, document.Key.RelativeFile));
            if (Ma2IndexBuilder.Hash(bytes) != document.SourceHash) return null;
            return new UTF8Encoding(false, true).GetString(bytes).TrimStart('\uFEFF').ReplaceLineEndings("\n").Split('\n');
        }
        catch (Exception ex) when (SourceFailure(ex)) { return null; }
    }

    private static bool SourceFailure(Exception ex) => ex is IOException or InvalidDataException
        or UnauthorizedAccessException or ArgumentException or OverflowException or NotSupportedException;

    public EvidenceStatus ResolveChart(long songId, int diffIdx, BuddySide? side, out ChartKey key)
    {
        key = default;
        if (!IsAvailable) return EvidenceStatus.Unavailable;
        var matches = _byLevel[(songId, diffIdx)].Where(k => side == null || side == k.Side).Take(2).ToArray();
        if (matches.Length == 0) return EvidenceStatus.NotFound;
        if (matches.Length != 1) return EvidenceStatus.Ambiguous;
        key = matches[0];
        return EvidenceStatus.Ok;
    }

    public Ma2Document? LoadDocument(long songId, int diffIdx, BuddySide? side = null)
        => ResolveChart(songId, diffIdx, side, out var key) == EvidenceStatus.Ok ? LoadDocument(key) : null;

    public Ma2ScoreProjection? Score(long songId, int diffIdx)
    {
        if (ResolveChart(songId, diffIdx, null, out var key) != EvidenceStatus.Ok) return null;
        using var lease = _owner?.AcquireFor(this);
        var doc = lease?.LoadDocument(key) ?? LoadDocument(key);
        return doc is { IsUsable: true } ? Ma2ChartCatalog.ProjectScore(doc) : null;
    }
}

public sealed class Ma2ChartCatalog : ICanReset
{
    private static readonly Logger Logger = LogManager.GetCurrentClassLogger();

    public static Ma2ChartCatalog Default { get; } = new(() => ConfigurationManager.Configuration.MaiMai.BeatMapPath);

    private readonly Func<string?> _rootResolver;
    private readonly object _gate = new();
    private Ma2CatalogSnapshot? _snapshot;
    public Ma2IndexReader Index { get; }

    public Ma2ChartCatalog(string? rootPath, string? indexRoot = null) : this(() => rootPath, indexRoot) { }

    public Ma2ChartCatalog(Func<string?> rootResolver, string? indexRoot = null)
    {
        _rootResolver = rootResolver;
        Index = new(new Ma2IndexBuilder(rootResolver, indexRoot));
    }

    public void Reset()
    {
        lock (_gate)
        {
            Interlocked.Exchange(ref _snapshot, null);
            Index.Reset();
        }
    }

    public bool IsAvailable => Capture().IsAvailable;
    public IReadOnlyDictionary<long, Ma2ManifestSong> SongsById => Capture().SongsById;
    public IReadOnlyCollection<ChartKey> ChartKeys => Capture().ChartKeys;
    public IReadOnlyList<ChartDiagnostic> Diagnostics => Capture().Diagnostics;
    public Ma2Document? LoadDocument(ChartKey key) => Capture().LoadDocument(key);
    public string[]? SourceLines(Ma2Document document) => Capture().SourceLines(document);
    public EvidenceStatus ResolveChart(long songId, int diffIdx, BuddySide? side, out ChartKey key)
        => Capture().ResolveChart(songId, diffIdx, side, out key);
    public Ma2Document? LoadDocument(long songId, int diffIdx, BuddySide? side = null)
        => Capture().LoadDocument(songId, diffIdx, side);

    public bool TryGetFeature(long songId, int diffIdx, out Ma2ChartFeatureSummary summary)
    {
        var snapshot = Capture();
        var doc = snapshot.LoadDocument(songId, diffIdx);
        summary = doc == null ? null! : Ma2ChartParser.ExtractFeatures(songId, diffIdx, doc.Key.RelativeFile,
            snapshot.SongsById[songId].IsUtage, Ma2ChartParser.Project(doc));
        return doc != null;
    }

    public Ma2ScoreProjection? Score(long songId, int diffIdx) => Capture().Score(songId, diffIdx);

    internal Ma2IndexLease? AcquireFor(Ma2CatalogSnapshot snapshot)
    {
        lock (_gate) return snapshot == _snapshot ? Index.AcquireReady() : null;
    }

    public static Ma2ScoreProjection ProjectScore(Ma2Document document)
    {
        var breaks = document.Timeline.Heads.Where(h => !h.IsTouch && h.IsBreak).ToList();
        return new(document.Key, breaks.Count(h => !h.IsEx), breaks.Count(h => h.IsEx),
            document.Tracks.Segments.Count(s => s.IsBreak))
        {
            PlainBreakTapCount = breaks.Count(h => !h.IsEx && h.Kind == Ma2EventKind.Tap),
            PlainBreakStarCount = breaks.Count(h => !h.IsEx && h.Kind == Ma2EventKind.Star),
            PlainBreakHoldCount = breaks.Count(h => !h.IsEx && h.Kind == Ma2EventKind.Hold)
        };
    }

    public Ma2Chart? LoadChart(long songId, int diffIdx, out Ma2ManifestSong? manifestSong, out Ma2ManifestChart? manifestChart)
    {
        var snapshot = Capture();
        var doc = snapshot.LoadDocument(songId, diffIdx);
        snapshot.SongsById.TryGetValue(songId, out manifestSong);
        manifestChart = doc == null ? null : snapshot.Charts.GetValueOrDefault(doc.Key);
        return doc == null ? null : Ma2ChartParser.Project(doc);
    }

    public IReadOnlyList<Ma2ManifestSong> SearchManifestSongs(string query, int limit = 10)
    {
        var songs = Capture().SongsById;
        if (string.IsNullOrWhiteSpace(query)) return [];
        var q = query.Trim();
        if (long.TryParse(q, out var id) && songs.TryGetValue(id, out var byId))
            return [byId];

        return songs.Values
            .Where(s => s.Title.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                        s.Artist.Contains(q, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(s => string.Equals(s.Title, q, StringComparison.OrdinalIgnoreCase))
            .ThenBy(s => s.IsUtage ? 1 : 0)
            .ThenBy(s => s.Id)
            .Take(limit)
            .ToList();
    }

    public Ma2CatalogSnapshot Capture()
    {
        if (Volatile.Read(ref _snapshot) is { } current) return current;
        lock (_gate)
        {
            if (_snapshot != null) return _snapshot;
            try
            {
                var source = _rootResolver();
                if (string.IsNullOrWhiteSpace(source)) return Ma2CatalogSnapshot.Empty;
                var root = Path.GetFullPath(source);
                var manifestPath = Ma2IndexBuilder.SourcePath(root, "manifest.json");
                if (!File.Exists(manifestPath)) return Ma2CatalogSnapshot.Empty;

                var manifestSongs = JsonConvert.DeserializeObject<List<Ma2ManifestSong>>(File.ReadAllText(manifestPath)) ?? [];
                var charts = new Dictionary<ChartKey, Ma2ManifestChart>();
                var diagnostics = new List<ChartDiagnostic>();
                foreach (var (key, ch, error) in ManifestCharts(manifestSongs))
                {
                    if (error != null) diagnostics.Add(error);
                    else if (!charts.TryAdd(key, ch))
                        diagnostics.Add(new("duplicate_chart", 0, key.RelativeFile, Ma2Domain.All));
                }
                var snapshot = new Ma2CatalogSnapshot(root, charts.ToImmutableDictionary(),
                    manifestSongs.ToImmutableDictionary(s => s.Id), [.. diagnostics], this);
                Interlocked.Exchange(ref _snapshot, snapshot);
                return snapshot;
            }
            catch (Exception ex)
            {
                Logger.Warn(ex, "Failed to read chart manifest");
                return Ma2CatalogSnapshot.Empty;
            }
        }
    }

    internal static IEnumerable<(ChartKey Key, Ma2ManifestChart Chart, ChartDiagnostic? Error)> ManifestCharts(
        IEnumerable<Ma2ManifestSong> songs)
    {
        foreach (var song in songs)
        foreach (var ch in song.Charts.Where(x => x.IsEnable))
        {
            var file = (ch.File ?? "").Replace('\\', '/');
            var suffix = file.EndsWith("_L.ma2", StringComparison.OrdinalIgnoreCase) ? BuddySide.Left :
                file.EndsWith("_R.ma2", StringComparison.OrdinalIgnoreCase) ? BuddySide.Right : BuddySide.Solo;
            var side = ch.BuddySide?.ToUpperInvariant() switch
            {
                "L" or "LEFT" => BuddySide.Left, "R" or "RIGHT" => BuddySide.Right, "SOLO" => BuddySide.Solo,
                null or "" => suffix, _ => (BuddySide?)null
            };
            ChartDiagnostic? error = null;
            if (string.IsNullOrWhiteSpace(file) || Path.IsPathRooted(file) || file.Contains(':') ||
                file.Split('/').Any(part => part.TrimEnd() is ".." or "." or ""))
                error = new("invalid_path", 0, file, Ma2Domain.All);
            else if (side != suffix) error = new("side_mismatch", 0, file, Ma2Domain.All);
            yield return (new(song.Id, ch.DiffIdx, side ?? suffix, file), ch, error);
        }
    }

    /// <summary>
    ///     Builds a concise, pure-qualitative, prominent-trait-only player-readable chart profile suitable for direct JSON serialization to LLMs.
    ///     Surfaces only genuinely prominent tempo, density-shape, configuration, and dan-course signals in natural player wording;
    ///     strips all raw count/percentage badges and noisy anti-rub labels, omits zero-value spam, and never leaks statistical boilerplate
    ///     (fittedDs, deltaDs, scoreRankInDs, apRate, or trueBreak/exBreak/breakSlide).
    /// </summary>
    public static Ma2ConciseChartProfile BuildConciseChartProfile(
        Ma2ChartFeatureSummary? ma2,
        int tap,
        int hold,
        int slide,
        int touch,
        int brk,
        double bpm,
        double ds,
        IReadOnlyList<string>? danCourses = null)
        => BuildConciseChartProfile(ma2, (long)tap, (long)hold, (long)slide, (long)touch, (long)brk, bpm, ds, danCourses);

    /// <inheritdoc cref="BuildConciseChartProfile(Ma2ChartFeatureSummary?, int, int, int, int, int, double, double, IReadOnlyList{string}?)" />
    public static Ma2ConciseChartProfile BuildConciseChartProfile(
        Ma2ChartFeatureSummary? ma2,
        long tap,
        long hold,
        long slide,
        long touch,
        long brk,
        double bpm,
        double ds,
        IReadOnlyList<string>? danCourses = null)
    {
        var totalNotes = Math.Max(0L, tap) + Math.Max(0L, hold) + Math.Max(0L, slide) + Math.Max(0L, touch) + Math.Max(0L, brk);
        var p = ma2?.PatternShares;

        var touchPct = totalNotes > 0
            ? Math.Round(100.0 * Math.Max(0L, touch) / totalNotes, 1)
            : (p?.TouchPct ?? 0);
        var slidePct = totalNotes > 0
            ? Math.Round(100.0 * Math.Max(0L, slide) / totalNotes, 1)
            : 0;
        var holdPct = totalNotes > 0
            ? Math.Round(100.0 * Math.Max(0L, hold) / totalNotes, 1)
            : 0;

        // 1. Tempo (BPM is normal player talk; no raw change counts)
        var effBpm = ma2 is { MainBpm: > 0 } ? ma2.MainBpm : bpm;
        var hasSignificantBpmChange = ma2 is { BpmChangeCount: > 0 } && (ma2.MaxBpm - ma2.MinBpm) >= 5.0;
        var tempo = BuildTempoLabel(effBpm, ma2, hasSignificantBpmChange);

        // 2. Pace & Density Shape (pure qualitative player descriptors)
        var pace = BuildPaceLabel(ma2, totalNotes, ds, touchPct, slidePct, holdPct);
        var densityShape = BuildDensityShape(ma2);

        // 3. Prominent traits (salience-ranked, capped at 8, zero-value & noisy anti-rub suppressed, zero raw counts/percentages)
        var traits = new List<(double Score, string Label)>();
        void AddTrait(double score, string label)
        {
            if (traits.Any(t => string.Equals(t.Label, label, StringComparison.Ordinal))) return;
            traits.Add((score, label));
        }

        // Composition traits (available both with & without .ma2 — strictly factual without claiming unmeasured interleaving)
        if (touchPct >= 18.0)
            AddTrait(88 + touchPct, "Touch配置密集");
        else if (touchPct >= 12.0)
            AddTrait(65 + touchPct, "Touch偏多");

        var hasMa2SlideDetail = false;
        if (ma2 is not null)
        {
            if (ma2.BpmChangeCount >= 2 && (ma2.MaxBpm - ma2.MinBpm) >= 10.0)
                AddTrait(90, "频繁变速");
            else if (ma2.BpmChangeCount >= 1 && (ma2.MaxBpm - ma2.MinBpm) >= 15.0)
                AddTrait(76, "带变速");

            if (ma2.HasStrictOffbeatAccelSpin)
                AddTrait(98, "含反拍/非整圈加速转圈");
            else if (ma2.AccelSpinCount > 0)
                AddTrait(89, "含加速转圈");
            else if (ma2.LongestSpinLength >= 10 || (p is { RotationPct: >= 6.0 }))
                AddTrait(78, p is { RotationPct: >= 8.0 } ? "大转圈段较多" : "含转圈段");

            if (p is { SweepRelayCount: > 0 })
                AddTrait(94, "含如龙扫/接力扫键");

            if (ma2.LongestFastTrillLength >= 10 && ma2.LongestFastTrillMs is > 0 and <= 85.0)
                AddTrait(87, "含高速交互");
            else if (p is { TrillPct: >= 8.0 })
                AddTrait(72 + p.TrillPct, "双键交互偏多");

            if (ma2.LongestJackLength >= 5 && ma2.LongestJackMs is > 0 and <= 145.0)
                AddTrait(86, "含高速单键纵连");
            else if (p is { JackPct: >= 5.0 })
                AddTrait(70 + p.JackPct, "含单键纵连");

            if (p is { ChordStreamPct: >= 6.0 })
                AddTrait(82 + p.ChordStreamPct, "含连续双押流");

            if (p is { EachPct: >= 32.0 })
                AddTrait(68 + p.EachPct * 0.5, "双押/多押偏多");

            if (p is { StreamPct: >= 18.0 })
                AddTrait(74 + p.StreamPct * 0.5, "大段散打/键位流较多");

            if (p is { StairPct: >= 10.0 })
                AddTrait(73 + p.StairPct * 0.5, "阶梯扫键密集");
            else if (p is { SweepPct: >= 6.0 })
                AddTrait(69 + p.SweepPct, "连扫/扫键配置较多");

            if (p is { AnchorPct: >= 5.0 })
                AddTrait(71 + p.AnchorPct, "含单键锚点配置");

            if (p is { HoldLockPct: >= 8.0 } || p is { HoldLockHitCount: >= 25, HoldLockPct: >= 5.0 })
                AddTrait(80 + p.HoldLockPct * 0.5, "拘束/长按压手偏多");

            if (p is { ButtonTouchInterleavePct: >= 12.0 })
                AddTrait(81 + p.ButtonTouchInterleavePct * 0.5, "内外交互偏多");

            if (p is { MaxConcurrentSlides: >= 3, MultiSlidePct: >= 25.0 } && ma2.SlideCount >= 20)
            {
                AddTrait(85, "多星并发/星海配置");
                hasMa2SlideDetail = true;
            }
            else if (p is { MultiSlidePct: >= 35.0 } && ma2.SlideCount >= 20)
            {
                AddTrait(75, "重叠双星配置偏多");
                hasMa2SlideDetail = true;
            }

            if (ma2.FastSlideUnder100msCount >= 3)
            {
                AddTrait(88, "含极速短滑星星");
                hasMa2SlideDetail = true;
            }
            else if (ma2.Slide16_1Count >= 4)
            {
                AddTrait(80, "含极短滑星星");
                hasMa2SlideDetail = true;
            }

            // AntiRubSlideCount intentionally omitted from BuildConciseChartProfile:
            // it fires on almost every ordinary slide+tap chart (e.g. ウミユリ海底譚) and causes noisy "防蹭谱" mislabeling.
            // AntiRubSlideCount remains available in Ma2ChartFeatureSummary and explicit slide inspection.

            if (ma2.ChainSlideCount >= 10)
            {
                AddTrait(77, "含一笔画滑条");
                hasMa2SlideDetail = true;
            }

            if (ma2.CustomWaitSlideCount >= 8)
            {
                AddTrait(79, "含延迟星");
                hasMa2SlideDetail = true;
            }

            if (ma2.WifiSlideCount >= 4)
            {
                AddTrait(70, "含WiFi滑条");
                hasMa2SlideDetail = true;
            }

            if (ma2.ThunderSlideCount >= 6)
            {
                AddTrait(72, "含闪电滑条");
                hasMa2SlideDetail = true;
            }

            if (ma2.LoopSlideCount >= 12)
            {
                AddTrait(67, "含大圆/绕圈滑条");
                hasMa2SlideDetail = true;
            }

            if (ma2.HighDiv24PlusBars >= 4)
                AddTrait(78, "含高细分快打段");
        }

        if (!hasMa2SlideDetail)
        {
            if (slidePct >= 15.0)
                AddTrait(74 + slidePct, "星星滑条密集");
            else if (slidePct >= 10.0)
                AddTrait(60 + slidePct, "星星滑条偏多");
        }

        if ((p is null || p.HoldLockPct < 5.0) && holdPct >= 14.0)
        {
            AddTrait(64 + holdPct, "长条配置偏多");
        }

        var topTraits = traits
            .OrderByDescending(t => t.Score)
            .Take(8)
            .Select(t => t.Label)
            .ToList();

        // 4. Key qualitative section highlights (no raw counts, percentages, ms, or internal bar numbers)
        var highlights = new List<string>(3);
        if (ma2 is not null)
        {
            if (ma2.AccelSpinCount > 0 || !string.IsNullOrWhiteSpace(ma2.BestAccelSpinDesc))
            {
                var sec = FormatHighlightSection(ma2.BestAccelSpinTimeSec, ma2.DurationSec);
                var kind = ma2.HasStrictOffbeatAccelSpin ? "反拍/非整圈加速转圈" : "加速转圈";
                highlights.Add(sec is not null ? $"{sec}含{kind}" : $"含{kind}");
            }
            if (ma2.LongestFastTrillLength >= 10 && ma2.LongestFastTrillMs is > 0 and <= 95.0)
            {
                var sec = FormatHighlightSection(ma2.LongestFastTrillTimeSec, ma2.DurationSec);
                highlights.Add(sec is not null ? $"{sec}含高速双键交互" : "含高速双键交互");
            }
            if (ma2.LongestJackLength >= 5 && ma2.LongestJackMs is > 0 and <= 155.0)
            {
                var sec = FormatHighlightSection(ma2.LongestJackTimeSec, ma2.DurationSec);
                highlights.Add(sec is not null ? $"{sec}含高速单键纵连" : "含高速单键纵连");
            }
        }

        // 5. Dan courses (non-empty only)
        var cleanedDans = danCourses?
            .Where(d => !string.IsNullOrWhiteSpace(d))
            .Select(d => d.Trim())
            .Distinct(StringComparer.Ordinal)
            .ToList();

        return new Ma2ConciseChartProfile
        {
            Source = ma2 is not null ? "ma2" : "note_composition",
            Tempo = tempo,
            Pace = pace,
            DensityShape = densityShape,
            ProminentTraits = topTraits.Count > 0 ? topTraits : null,
            KeyHighlights = highlights.Count > 0 ? highlights : null,
            DanCourses = cleanedDans is { Count: > 0 } ? cleanedDans : null
        };
    }

    private static string? FormatHighlightSection(double? sampleTimeSec, double durationSec)
        => sampleTimeSec.HasValue && durationSec > 1.0
            ? Ma2ChartParser.FormatSongSection(sampleTimeSec.Value, durationSec)
            : null;

    private static string BuildTempoLabel(double effBpm, Ma2ChartFeatureSummary? ma2, bool hasSignificantBpmChange)
    {
        if (effBpm <= 0) return "未知BPM";

        var band = effBpm switch
        {
            < 110 => "低速",
            < 140 => "中低速",
            < 175 => "中速",
            < 200 => "偏高速",
            < 225 => "高速",
            _     => "超高速"
        };

        if (hasSignificantBpmChange && ma2 is not null)
        {
            return $"带变速 / 主{FormatBpm(ma2.MainBpm)} BPM ({FormatBpm(ma2.MinBpm)}~{FormatBpm(ma2.MaxBpm)})";
        }

        return $"{band} / {FormatBpm(effBpm)} BPM";
    }

    private static string? BuildPaceLabel(
        Ma2ChartFeatureSummary? ma2,
        long totalNotes,
        double ds,
        double touchPct,
        double slidePct,
        double holdPct)
    {
        var compModifiers = new List<string>(2);
        if (touchPct >= 14.0) compModifiers.Add("Touch偏多");
        if (slidePct >= 15.0) compModifiers.Add("滑条偏多");
        else if (holdPct >= 14.0) compModifiers.Add("长条偏多");

        if (ma2 is { MeanNps: > 0 })
        {
            var mean = ma2.MeanNps;
            var peak = ma2.PeakDensityNps;
            var ratio = ma2.PeakToMeanRatio;

            var core = mean switch
            {
                >= 9.0 when ratio >= 1.75 => "高密度且含强爆发段",
                >= 9.0                    => "持续高密度体力向",
                >= 7.0 when ratio >= 1.75 => "中高密度且含强爆发段",
                >= 7.0                    => "中高密度",
                >= 5.0 when ratio >= 1.85 => "整体中等密度、局部高爆发",
                >= 5.0                    => "整体中等密度",
                _ when ratio >= 2.0 && peak >= 9.0 => "整体偏疏但含局部高爆发段",
                _                         => "整体偏疏/节奏舒缓"
            };

            return compModifiers.Count > 0 ? $"{core}，{string.Join("、", compModifiers)}" : core;
        }

        if (totalNotes <= 0) return null;

        string volumeCore;
        if (ds >= 12.5)
        {
            volumeCore = totalNotes switch
            {
                >= 1050 => "超高物量",
                >= 850  => "高物量",
                < 650   => "物量偏少",
                _       => "中等物量"
            };
        }
        else
        {
            volumeCore = totalNotes switch
            {
                >= 650 => "同定数物量偏多",
                <= 300 => "物量较少",
                _      => "中等物量"
            };
        }

        if (compModifiers.Count == 0) return volumeCore;
        var connector = volumeCore is "物量偏少" or "物量较少" ? "但" : "，";
        return $"{volumeCore}{connector}{string.Join("、", compModifiers)}";
    }

    private static string? BuildDensityShape(Ma2ChartFeatureSummary? ma2)
    {
        if (ma2 is null || ma2.MeanNps <= 0) return null;

        var parts = new List<string>(2);
        var secs = ma2.SectionNps;
        var isEndingKill = false;

        if (secs is { Length: 5 })
        {
            var maxIdx = 0;
            for (var i = 1; i < 5; i++)
            {
                if (secs[i] > secs[maxIdx]) maxIdx = i;
            }

            var maxSecNps = secs[maxIdx];
            var endingNps = secs[4];

            if ((ma2.EndingToMeanRatio >= 1.25 && endingNps >= 6.0 && (maxIdx == 4 || endingNps >= maxSecNps * 0.88)) ||
                (ma2.EndingToMeanRatio >= 1.15 && ma2.EndingBreakSharePct >= 35.0 && ma2.TotalBreakCount >= 10 && endingNps >= 5.5))
            {
                isEndingKill = true;
                parts.Add("后半段/尾杀密集");
            }
            else if (maxIdx is 0 or 1 && maxSecNps >= ma2.MeanNps * 1.25 && maxSecNps >= endingNps * 1.20 && maxSecNps >= 6.0)
            {
                parts.Add(maxIdx == 0 ? "前难型（开头偏密）" : "前难型（前段偏密）");
            }
            else if (maxIdx == 2 && maxSecNps >= ma2.MeanNps * 1.25 && maxSecNps >= endingNps * 1.15 && maxSecNps >= 6.0)
            {
                parts.Add("中段发力密集");
            }
        }

        if ((ma2.PeakToMeanRatio >= 1.75 && ma2.PeakDensityNps >= 10.0) ||
            (ma2.PeakToMeanRatio >= 2.0 && ma2.PeakDensityNps >= 8.0))
        {
            var sec = FormatHighlightSection(ma2.PeakSampleTimeSec, ma2.DurationSec);
            parts.Add(sec is not null ? $"含高爆发段（{sec}集中）" : "含局部高爆发段");
        }
        else if (!isEndingKill && ma2.MeanNps >= 8.2 && ma2.PeakToMeanRatio <= 1.65)
        {
            parts.Add("持续耐力体力向（全程强度平稳）");
        }

        return parts.Count > 0 ? string.Join("；", parts) : null;
    }

    private static string FormatBpm(double bpm)
        => Math.Abs(bpm - Math.Round(bpm)) < 0.05
            ? Math.Round(bpm).ToString("0", CultureInfo.InvariantCulture)
            : bpm.ToString("0.#", CultureInfo.InvariantCulture);
}
