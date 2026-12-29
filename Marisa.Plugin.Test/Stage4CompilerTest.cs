using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using MaiPlay.Core;
using Marisa.Plugin.Shared.MaiMaiDx;
using Marisa.Plugin.Shared.Util;
using NUnit.Framework;

namespace Marisa.Plugin.Test;

[TestFixture]
public class Stage4CompilerTest
{
    // -------------------------------------------------------------------------
    // 1. .ma2 Parsing: BPM Changes, MET Changes, Beat Coordinates & All 13 Slides
    // -------------------------------------------------------------------------

    [Test]
    public void ParseMa2_Should_Handle_BpmChanges_MetChanges_AllNotes_And_All13OfficialSlides()
    {
        var ma2 = """
        VERSION	0.00.00	1.04.00
        BPM_DEF	150.000	150.000	200.000	150.000
        MET_DEF	4	4
        RESOLUTION	384
        BPM	0	0	150.000
        BPM	2	0	200.000
        MET	0	0	4	4
        MET	1	0	4	6
        MET	2	192	4	4
        NMTAP	0	0	0
        BRTAP	0	96	1
        EXTAP	0	192	2
        BXTAP	0	288	3
        NMHLD	1	0	4	96
        BRHLD	1	96	5	96
        EXHLD	1	192	6	96
        XHO	1	288	7	96
        NMTTP	2	0	0	C	1	M1
        NMTHO	2	96	2	96	B	0	M1
        NMSTR	2	192	0
        NMSI_	2	192	0	96	48	4
        CNSI_	2	336	4	0	48	7
        NMSTR	3	0	0
        NMSCL	3	0	0	96	96	5
        NMSTR	3	96	0
        NMSCR	3	96	0	96	96	3
        NMSTR	3	192	0
        NMSV_	3	192	0	96	96	2
        NMSTR	3	288	0
        NMSLL	3	288	0	96	96	2
        NMSTR	4	0	7
        NMSLR	4	0	7	96	96	5
        NMSTR	4	96	0
        NMSUL	4	96	0	96	96	4
        NMSTR	4	192	0
        NMSUR	4	192	0	96	96	4
        NMSTR	4	288	0
        NMSXL	4	288	0	96	96	0
        NMSTR	5	0	0
        NMSXR	5	0	0	96	96	0
        NMSTR	5	96	0
        NMSSL	5	96	0	96	96	4
        NMSTR	5	192	0
        NMSSR	5	192	0	96	96	4
        BRSTR	5	288	0
        BRSF_	5	288	0	96	48	4
        NMSTR	6	0	3
        """;

        var parsed = Ma2ToMaiPlayAdapter.ParseMa2(ma2);

        // Verify BPM change timing math:
        // Bar 0..2 = 768 ticks @ 150 BPM -> 8 beats * 400ms = 3200ms
        Assert.That(parsed.TickToMs(0), Is.EqualTo(0.0).Within(0.01));
        Assert.That(parsed.TickToMs(384), Is.EqualTo(1600.0).Within(0.05));
        Assert.That(parsed.TickToMs(768), Is.EqualTo(3200.0).Within(0.05));
        // Bar 2:96 -> +96 ticks @ 200 BPM = +300ms -> 3500ms!
        Assert.That(parsed.TickToMs(768 + 96), Is.EqualTo(3500.0).Within(0.05));
        Assert.That(parsed.MinBpm, Is.EqualTo(150.0).Within(0.01));
        Assert.That(parsed.MaxBpm, Is.EqualTo(200.0).Within(0.01));

        // Verify MET 4/4 -> 6/4 (576 ticks: bar 1:0 .. bar 2:192) -> 4/4 measure boundaries!
        Assert.That(parsed.Measures.Count, Is.GreaterThanOrEqualTo(4));
        Assert.That(parsed.Measures[0].StartTick, Is.EqualTo(0));
        Assert.That(parsed.Measures[0].EndTick, Is.EqualTo(384));
        Assert.That(parsed.Measures[1].StartTick, Is.EqualTo(384));
        Assert.That(parsed.Measures[1].EndTick, Is.EqualTo(384 + 576)); // 960 = bar 2 tick 192!
        Assert.That(parsed.Measures[1].Numerator, Is.EqualTo(6));
        Assert.That(parsed.Measures[1].Denominator, Is.EqualTo(4));
        Assert.That(parsed.Measures[2].StartTick, Is.EqualTo(960));
        Assert.That(parsed.Measures[2].EndTick, Is.EqualTo(960 + 384));

        // Verify 1-based Beat coordinates on Bar 0 taps (ticks 0, 96, 192, 288 -> beats 1, 2, 3, 4)
        var bar0Taps = parsed.Notes.Where(n => n.Measure == 0 && n.Kind == "tap").ToList();
        Assert.That(bar0Taps.Select(n => n.Beat).ToArray(), Is.EqualTo(new[] { 1, 2, 3, 4 }));

        // Verify every note type present
        Assert.That(parsed.Notes.Count(n => n.Kind == "tap"), Is.EqualTo(4));
        Assert.That(parsed.Notes.Count(n => n.Kind == "hold"), Is.EqualTo(4));
        Assert.That(parsed.Notes.Count(n => n.Kind == "touch"), Is.EqualTo(1));
        Assert.That(parsed.Notes.Count(n => n.Kind == "touch_hold"), Is.EqualTo(1));
        Assert.That(parsed.Notes.Count(n => n.Kind == "star"), Is.EqualTo(1)); // slide-less star at bar 6:0

        // Verify all 13 official slide shapes parsed + compound chain merged
        var slides = parsed.Notes.Where(n => n.Kind == "slide").ToList();
        Assert.That(slides.Count, Is.EqualTo(13));
        var shapes = slides.Select(s => s.SlideShape).Distinct().ToHashSet();
        foreach (var expected in new[] { "SI_", "SCL", "SCR", "SV_", "SLL", "SLR", "SUL", "SUR", "SXL", "SXR", "SSL", "SSR", "SF_" })
        {
            Assert.That(shapes.Contains(expected), Is.True, $"Missing official shape {expected}");
        }

        // First slide should be a 2-segment compound chain: 1-5-8
        var chainSlide = slides[0];
        Assert.That(chainSlide.SlideSegments, Is.Not.Null);
        Assert.That(chainSlide.SlideSegments!.Count, Is.EqualTo(2));
        Assert.That(chainSlide.Button, Is.EqualTo(1));
        Assert.That(chainSlide.SlideEndButton, Is.EqualTo(8));
        Assert.That(chainSlide.SlideNotation, Does.Contain("1-5-8"));

        // Verify EVERY ONE of the 13 slides maps cleanly into a valid MaiPlay.Core.SlidePath (zero exceptions!)
        foreach (var sl in slides)
        {
            var path = Ma2ToMaiPlayAdapter.BuildMaiPlaySlidePath(sl);
            Assert.That(path, Is.Not.Null, $"SlidePath null for {sl.SlideShape}");
            Assert.That(path.Length, Is.GreaterThan(0.1), $"SlidePath length invalid for {sl.SlideShape}");
            if (sl.SlideShape == "SF_")
            {
                Assert.That(path.IsWifi, Is.True);
                Assert.That(path.Branches.Count, Is.EqualTo(3));
            }
        }
    }

    [Test]
    public void Fix1_NormalizeMeterPair_Should_Handle_Swapped_2_4_And_Standard_4_2_And_12_11_Without_Inflation()
    {
        // Reproduces real 10288_03.ma2 ("MET 9 0 2 4" -> "MET 9 192 4 4") AND 10030_03.ma2 ("MET 13 0 4 2" -> "MET 13 192 4 4")
        // AND 11451_03.ma2 ("MET 26 0 12 11" -> 352 ticks per bar)
        var ma2 = """
        VERSION	0.00.00	1.04.00
        BPM_DEF	150.000	150.000	150.000	150.000
        MET_DEF	4	4
        RESOLUTION	384
        BPM	0	0	150.000
        MET	0	0	4	4
        MET	2	0	2	4
        MET	2	192	4	4
        MET	4	192	4	2
        MET	5	0	4	4
        MET	6	0	12	11
        MET	7	320	4	4
        NMTAP	0	0	0
        NMTAP	2	0	1
        NMTAP	2	96	2
        NMTAP	2	192	3
        NMTAP	4	192	4
        NMTAP	5	0	5
        NMTAP	6	0	6
        NMTAP	8	0	7
        """;

        var parsed = Ma2ToMaiPlayAdapter.ParseMa2(ma2);

        // Measure 2 starts at bar 2 tick 0 (768) with "MET 2 0 2 4" -> MUST be 192 ticks (2/4), NEVER inflated to 768 ticks!
        var m2 = parsed.Measures[2];
        Assert.That(m2.StartTick, Is.EqualTo(2 * 384));
        Assert.That(m2.EndTick, Is.EqualTo(2 * 384 + 192));
        Assert.That(m2.Numerator, Is.EqualTo(2));
        Assert.That(m2.Denominator, Is.EqualTo(4));

        // Measure 3 starts at bar 2 tick 192 (960) with 4/4 (384 ticks -> 1344), Measure 4: 1344..1728 (bar 4 tick 192)
        // Measure 5 starts at bar 4 tick 192 (1728) with "MET 4 192 4 2" -> MUST be 192 ticks (2/4) ending at bar 5 tick 0 (1920)!
        var m5 = parsed.Measures.Single(m => m.StartTick == 4 * 384 + 192);
        Assert.That(m5.EndTick, Is.EqualTo(5 * 384));
        Assert.That(m5.Numerator, Is.EqualTo(2));
        Assert.That(m5.Denominator, Is.EqualTo(4));

        // Measure starting at bar 6 tick 0 with "MET 6 0 12 11" -> 352 ticks (11/12)
        var m11_12 = parsed.Measures.Single(m => m.StartTick == 6 * 384);
        Assert.That(m11_12.EndTick - m11_12.StartTick, Is.EqualTo(352));
        Assert.That(m11_12.Numerator, Is.EqualTo(11));
        Assert.That(m11_12.Denominator, Is.EqualTo(12));

        // Verify GetMeasureAtTick & GetMeasureAtMs roundtrip
        Assert.That(parsed.GetMeasureAtTick(2 * 384 + 96), Is.EqualTo(m2.MeasureIndex));
        Assert.That(parsed.GetMeasureAtMs(parsed.TickToMs(2 * 384 + 96)), Is.EqualTo(m2.MeasureIndex));
        Assert.That(parsed.GetBeatAtTick(2 * 384 + 0), Is.EqualTo(1));
        Assert.That(parsed.GetBeatAtTick(2 * 384 + 96), Is.EqualTo(2));
    }

    [Test]
    public void BuildSafeMaiPlaySegment_Should_Map_SlideAliases_And_UpperLowerArcDirections()
    {
        // Upper half (start=1): SCR is CW -> ">", SCL is CCW -> "<"
        var cwUpper = Ma2ToMaiPlayAdapter.BuildSafeMaiPlaySegment(1, 4, "SCR");
        var ccwUpper = Ma2ToMaiPlayAdapter.BuildSafeMaiPlaySegment(1, 6, "SCL");
        Assert.That(cwUpper.Shape, Is.EqualTo(">"));
        Assert.That(ccwUpper.Shape, Is.EqualTo("<"));

        // Lower half (start=4): SCR is CW -> "<", SCL is CCW -> ">"
        var cwLower = Ma2ToMaiPlayAdapter.BuildSafeMaiPlaySegment(4, 7, "SCR");
        var ccwLower = Ma2ToMaiPlayAdapter.BuildSafeMaiPlaySegment(4, 1, "SCL");
        Assert.That(cwLower.Shape, Is.EqualTo("<"));
        Assert.That(ccwLower.Shape, Is.EqualTo(">"));

        // Aliases SGL/SGR (Grand-V) and SWF (WiFi) map safely to V/V/w, while SSL/SSR map to s/z, SXL/SXR to pp/qq
        var sgl = Ma2ToMaiPlayAdapter.BuildSafeMaiPlaySegment(1, 3, "SGL");
        var sgr = Ma2ToMaiPlayAdapter.BuildSafeMaiPlaySegment(8, 6, "SGR");
        Assert.That(sgl.Shape, Is.EqualTo("V"));
        Assert.That(sgl.Via, Is.EqualTo(7));
        Assert.That(sgr.Shape, Is.EqualTo("V"));
        Assert.That(sgr.Via, Is.EqualTo(2));
        Assert.That(Ma2ToMaiPlayAdapter.BuildSafeMaiPlaySegment(1, 5, "SSL").Shape, Is.EqualTo("s"));
        Assert.That(Ma2ToMaiPlayAdapter.BuildSafeMaiPlaySegment(1, 5, "SSR").Shape, Is.EqualTo("z"));
        Assert.That(Ma2ToMaiPlayAdapter.BuildSafeMaiPlaySegment(1, 5, "SXL").Shape, Is.EqualTo("pp"));
        Assert.That(Ma2ToMaiPlayAdapter.BuildSafeMaiPlaySegment(1, 5, "SXR").Shape, Is.EqualTo("qq"));
        Assert.That(Ma2ToMaiPlayAdapter.BuildSafeMaiPlaySegment(1, 5, "SWF").Shape, Is.EqualTo("w"));

        foreach (var seg in new[] { cwUpper, ccwUpper, cwLower, ccwLower, sgl, sgr })
        {
            var path = new SlidePath([seg], [0.5]);
            Assert.That(path.Length, Is.GreaterThan(0.2));
        }
    }

    // -------------------------------------------------------------------------
    // 2. Smart Passage Selector (Time Range / Measure / Feature Keywords)
    // -------------------------------------------------------------------------

    [Test]
    public void SelectPassage_Should_Handle_TimeRanges_Measures_And_FeatureKeywords()
    {
        var chart = Ma2ToMaiPlayAdapter.ParseMa2(BuildMultiSectionSyntheticMa2());

        // Time range: 0:16 - 0:24 (bars 10..15 at 150 BPM, 1.6s/bar)
        var byRange = Ma2ToMaiPlayAdapter.SelectPassage(chart, "0:16-0:24");
        Assert.That(byRange.MatchedRule, Is.EqualTo("time_range"));
        Assert.That(byRange.StartMs, Is.InRange(15_000, 17_000));
        Assert.That(byRange.EndMs, Is.GreaterThanOrEqualTo(20_000));
        Assert.That(byRange.Notes.Count, Is.GreaterThan(0));

        // Single timestamp: 0:16 (right on bar 10 spin notes) + empty-gap timestamp 0:25 snaps to nearest notes
        var byPoint = Ma2ToMaiPlayAdapter.SelectPassage(chart, "0:16");
        Assert.That(byPoint.MatchedRule, Is.EqualTo("time_point"));
        Assert.That(byPoint.StartMs, Is.LessThanOrEqualTo(16_500));
        Assert.That(byPoint.EndMs, Is.GreaterThanOrEqualTo(16_500));
        Assert.That(byPoint.Notes.Count, Is.GreaterThan(0));

        var byGapPoint = Ma2ToMaiPlayAdapter.SelectPassage(chart, "0:25");
        Assert.That(byGapPoint.Notes.Count, Is.GreaterThan(0), "Empty gap timestamp should gracefully snap to nearest notes");

        // Measure range: m10-m14 & #10 & 第10小节
        var byMeasureRange = Ma2ToMaiPlayAdapter.SelectPassage(chart, "m10-m14");
        Assert.That(byMeasureRange.MatchedRule, Is.EqualTo("measure_range"));
        Assert.That(byMeasureRange.StartMeasure, Is.InRange(10, 11));
        Assert.That(byMeasureRange.EndMeasure, Is.InRange(13, 15));

        var bySingleMeasureZh = Ma2ToMaiPlayAdapter.SelectPassage(chart, "第10小节");
        Assert.That(bySingleMeasureZh.MatchedRule, Is.EqualTo("measure_single"));
        Assert.That(bySingleMeasureZh.StartMeasure, Is.EqualTo(10));

        // Keyword: 转圈 (located around bars 10..11)
        var bySpin = Ma2ToMaiPlayAdapter.SelectPassage(chart, "转圈");
        Assert.That(bySpin.MatchedRule, Is.EqualTo("keyword:转圈"));
        Assert.That(bySpin.StartMeasure, Is.InRange(9, 11));

        // Keyword: 绝赞 (break cluster located at bars 20..21)
        var byBreak = Ma2ToMaiPlayAdapter.SelectPassage(chart, "绝赞");
        Assert.That(byBreak.MatchedRule, Is.EqualTo("keyword:绝赞"));
        Assert.That(byBreak.Notes.Count(n => n.IsBreak), Is.GreaterThanOrEqualTo(4));

        // Keyword: 尾杀 (dense ending cluster at bars 34..37)
        var byEnding = Ma2ToMaiPlayAdapter.SelectPassage(chart, "尾杀");
        Assert.That(byEnding.MatchedRule, Is.EqualTo("keyword:尾杀"));
        Assert.That(byEnding.StartMeasure, Is.GreaterThanOrEqualTo(26));
    }

    // -------------------------------------------------------------------------
    // 3. Fix #1 & Verbatim MaiPlay.Core Rotation: Beat Coordinates, Local BPM, Start Alignment & Accurate Rotation Tags
    // -------------------------------------------------------------------------

    [Test]
    public async Task Fix1AndRotationTag_SyntheticTsunagiteBar28_Should_EmitBeatCoords_LocalBpm_And_SingleHandSpinTag()
    {
        var parsed = Ma2ToMaiPlayAdapter.ParseMa2(BuildSyntheticTsunagiteHalfTimeMa2());

        // MainBpm is 177.6 (bars 38..85), while bar 28 is charted half-time at 88.8 BPM!
        Assert.That(parsed.MainBpm, Is.EqualTo(177.6).Within(0.1));
        Assert.That(parsed.GetBpmAtTick(28L * 384), Is.EqualTo(88.8).Within(0.1));

        // Explicit single measure m28-m28 covers all 4 beats (ticks 0..383)
        var compileFullBar = await MaiMaiChartGuideCompiler.CompileAsync(new MaiMaiChartGuideCompileRequest
        {
            ParsedChart = parsed,
            SongId = 11663,
            SongTitle = "系ぎて",
            LevelIndex = 4,
            Level = "15.0",
            PassageSelector = "m28-m28"
        });

        Assert.Multiple(() =>
        {
            // Fix #1: NEVER emit redundant m28-m28! Show beat-level coordinates + tenth-second titles + local BPM 88.8
            Assert.That(compileFullBar.State.PassageRange, Does.Not.Contain("m28-m28"));
            Assert.That(compileFullBar.State.PassageRange, Does.Contain("m28.1-m28.2"));
            Assert.That(compileFullBar.State.Pages, Is.GreaterThan(1));
            Assert.That(compileFullBar.State.NextGroup, Is.Not.Empty);
            Assert.That(compileFullBar.Spec.Subtitle, Does.Not.Contain("m28-m28"));
            Assert.That(compileFullBar.Spec.Bpm, Is.EqualTo(88.8).Within(0.1), "Passage local BPM must reflect 88.8 rather than 177.6 MainBpm");
            Assert.That(compileFullBar.Spec.Panels.All(p => p.Badge is not null && p.Badge.StartsWith("m28.")), Is.True,
                $"Expected beat-level badges m28.x on all panels, got: {string.Join(", ", compileFullBar.Spec.Panels.Select(p => p.Badge))}");
            Assert.That(compileFullBar.Spec.Panels.Any(p => Regex.IsMatch(p.Title, @"\d+:\d{2}\.\d")), Is.True,
                "Expected tenth-second timestamps on panel titles within same measure");
            Assert.That(compileFullBar.StructuredSummary, Does.Not.Contain("m28-m28"));

            // Verbatim MaiPlay.Core 240Hz solve: preserves authentic single-hand spin + opposite-hand partner strikes
            Assert.That(compileFullBar.ConfidenceTier, Is.EqualTo(Ma2ConfidenceTier.Verified240Hz));
            Assert.That(compileFullBar.GapCount, Is.EqualTo(0));
            var solvedNotes = compileFullBar.SolvedPassage!.SolvedNotes;
            Assert.That(solvedNotes.Any(n => n.Hand == "L"), Is.True);
            Assert.That(solvedNotes.Any(n => n.Hand == "R"), Is.True);

            // Fix #3: ZERO slides in bar 28 -> MUST NOT emit phantom 单手双星; single-hand spin emits 单手转圈 (NOT 接力转圈)!
            Assert.That(compileFullBar.TechniqueTags, Does.Not.Contain("单手双星"));
            Assert.That(compileFullBar.TechniqueTags, Does.Not.Contain("防蹭让位"));
            Assert.That(compileFullBar.TechniqueTags, Does.Not.Contain("慢星换手"));
            Assert.That(compileFullBar.TechniqueTags, Does.Not.Contain("一笔画"));
            Assert.That(compileFullBar.TechniqueTags, Does.Contain("单手转圈"));
            Assert.That(compileFullBar.TechniqueTags, Does.Not.Contain("接力转圈"),
                "Single-hand continuous spin must emit 单手转圈 rather than 接力转圈");
        });

        // Verify start alignment when requesting a mid-beat timestamp inside bar 28 Beat 1 (tick 56)
        var midBeat1Ms = parsed.TickToMs(28L * 384 + 56);
        var midBeatSelector = $"{(int)(midBeat1Ms / 60000)}:{(midBeat1Ms % 60000) / 1000.0:00.0}";
        var alignedSelection = Ma2ToMaiPlayAdapter.SelectPassage(parsed, midBeatSelector);
        Assert.That(alignedSelection.Notes[0].Tick % 96, Is.EqualTo(0),
            $"Mid-spin timestamp {midBeatSelector} should align cleanly to beat boundary instead of tick {alignedSelection.Notes[0].Tick}");
    }

    // -------------------------------------------------------------------------
    // 4. Fix #3: Strict Target-Window Technique Tags (Zero Warmup / Bar-Level Leakage!)
    // -------------------------------------------------------------------------

    [Test]
    public async Task Fix3_ExtractTechniqueTags_Should_Never_Leak_WarmupSlides_Or_PhantomTags_Into_SlideFree_Target()
    {
        // Warmup bars 1..2 have 2 concurrent same-hand slides + anti-rub tap + chained slide + touch note.
        // Target bars 4..5 have ONLY plain alternating taps (ZERO slides, ZERO holds, ZERO touches!).
        var ma2 = """
        VERSION	0.00.00	1.04.00
        BPM_DEF	150.000	150.000	150.000	150.000
        MET_DEF	4	4
        RESOLUTION	384
        BPM	0	0	150.000
        NMSTR	1	0	0
        NMSI_	1	0	0	96	96	4
        CNSI_	1	192	4	0	96	7
        NMSTR	1	0	1
        NMSI_	1	0	1	96	96	5
        NMTAP	1	48	0
        NMTTP	1	288	0	C	0	M1
        NMHLD	2	0	2	192
        NMTAP	4	0	0
        NMTAP	4	96	7
        NMTAP	4	192	1
        NMTAP	4	288	6
        NMTAP	5	0	2
        NMTAP	5	96	5
        NMTAP	5	192	3
        NMTAP	5	288	4
        """;

        var result = await MaiMaiChartGuideCompiler.CompileAsync(new MaiMaiChartGuideCompileRequest
        {
            RawMa2Text = ma2,
            SongTitle = "WarmupLeakGuard",
            PassageSelector = "m4-m5",
            SolveOptions = new Ma2SolveOptions { WarmupSeconds = 5.0, Timeout = TimeSpan.FromSeconds(5) }
        });

        Assert.Multiple(() =>
        {
            Assert.That(result.SlideCount, Is.EqualTo(0));
            Assert.That(result.State.Notes.All(n => n.Kind == "tap"), Is.True);
            Assert.That(result.TechniqueTags, Does.Not.Contain("单手双星"));
            Assert.That(result.TechniqueTags, Does.Not.Contain("防蹭让位"));
            Assert.That(result.TechniqueTags, Does.Not.Contain("慢星换手"));
            Assert.That(result.TechniqueTags, Does.Not.Contain("一笔画"));
            Assert.That(result.TechniqueTags, Does.Not.Contain("长按换手"));
            Assert.That(result.TechniqueTags, Does.Not.Contain("内外籼米"));
            Assert.That(result.TechniqueTags, Does.Not.Contain("内屏连划"));
            Assert.That(result.Spec.Timeline, Is.Null, "No slides in displayed notes -> Timeline must stay null");
        });
    }

    // -------------------------------------------------------------------------
    // 5. End-to-End Ma2ToMaiPlayAdapter + HumanPlanner Solve + Warmup Exclusion
    // -------------------------------------------------------------------------

    [Test]
    public async Task SolvePassageAsync_Should_Solve_With_WarmupPrefix_Excluded()
    {
        var ma2 = """
        VERSION	0.00.00	1.04.00
        BPM_DEF	150.000	150.000	150.000	150.000
        MET_DEF	4	4
        RESOLUTION	384
        BPM	0	0	150.000
        NMTAP	1	0	0
        NMTAP	1	192	7
        NMTAP	2	0	1
        NMTAP	2	192	6
        NMTAP	3	0	0
        NMTAP	3	96	7
        BRTAP	3	192	1
        BRTAP	3	192	6
        NMHLD	3	288	2	96
        NMTTP	3	288	0	C	0	M1
        NMSTR	4	96	0
        NMSI_	4	96	0	96	96	4
        NMTAP	4	288	0
        NMTAP	4	336	1
        NMTAP	5	0	2
        NMTAP	5	48	3
        NMTAP	5	96	4
        NMTAP	5	144	5
        NMTAP	5	192	6
        NMTAP	5	240	7
        """;

        var parsed = Ma2ToMaiPlayAdapter.ParseMa2(ma2);
        var selection = Ma2ToMaiPlayAdapter.SelectPassage(parsed, "m3-m5");

        var slice = Ma2ToMaiPlayAdapter.BuildMaiPlaySlice(parsed, selection, warmupSeconds: 2.5);
        Assert.That(slice.Chart.Notes.Count, Is.GreaterThan(selection.Notes.Count), "Warmup notes should be included in MaiPlay slice");
        Assert.That(selection.Notes.All(n => n.Measure >= 3), Is.True, "Selection must exclude warmup bars 1..2");

        var solved = await Ma2ToMaiPlayAdapter.SolvePassageAsync(parsed, selection, new Ma2SolveOptions
        {
            Timeout = TimeSpan.FromSeconds(5),
            WarmupSeconds = 2.5
        });

        Assert.Multiple(() =>
        {
            Assert.That(solved.TimedOut, Is.False);
            Assert.That(solved.SolvedNotes.Count, Is.EqualTo(selection.Notes.Count));
            Assert.That(solved.ConfidenceTier, Is.Not.EqualTo(Ma2ConfidenceTier.LosslessTimelineOnly));
            Assert.That(solved.SolvedNoteCount, Is.GreaterThan(0));
            Assert.That(solved.SolvedNotes.Any(n => n.Hand == "L"), Is.True, "Expected Left hand assignments");
            Assert.That(solved.SolvedNotes.Any(n => n.Hand == "R"), Is.True, "Expected Right hand assignments");
            Assert.That(solved.TechniqueTags, Does.Contain("内外籼米"));
            Assert.That(solved.TechniqueTags, Does.Not.Contain("单手双星"), "Only 1 slide exists in m3-m5!");
        });
    }

    [Test]
    public async Task CompileAsync_Should_Solve_Larva_Bar92_RealMa2Snippet_And_RenderHtml()
    {
        // Authentic larva Master bar 92 anti-rub snippet (202 BPM)
        var larvaSnippet = """
        VERSION	0.00.00	1.03.00
        BPM_DEF	202.000	202.000	202.000	202.000
        MET_DEF	4	4
        RESOLUTION	384
        BPM	0	0	202.000
        TAP	91	192	0
        TAP	91	288	7
        BST	92	192	2
        SI_	92	192	2	96	24	5
        BST	92	192	6
        SI_	92	192	6	96	24	1
        BRK	92	264	2
        BRK	92	264	6
        BST	92	336	0
        SSL	92	336	0	96	72	4
        BRK	92	336	4
        BRK	93	96	7
        """;

        var result = await MaiMaiChartGuideCompiler.CompileAsync(new MaiMaiChartGuideCompileRequest
        {
            RawMa2Text = larvaSnippet,
            SongId = 746,
            SongTitle = "larva",
            LevelIndex = 3,
            Level = "14.8",
            ChartType = "SD",
            PassageSelector = "m92-m93",
            Tips = ["拍完第一组3/7先抬手，别提前蹭到等号星"]
        });

        Assert.Multiple(() =>
        {
            Assert.That(result.PanelCount, Is.InRange(1, 4));
            Assert.That(result.SlideCount, Is.GreaterThanOrEqualTo(3));
            Assert.That(result.Spec.Panels.All(p => p.Slides.Count <= 2), Is.True,
                $"Expected <= 2 slides per panel, got [{string.Join(",", result.Spec.Panels.Select(p => p.Slides.Count))}]");
            Assert.That(result.Spec.SolverBadge, Is.Not.Null.And.Not.Empty);
            Assert.That(result.TechniqueTags, Does.Contain("防蹭让位"));
            Assert.That(result.StructuredSummary, Does.Contain("larva"));
        });

        var html = MaiMaiChartGuideRenderer.RenderHtmlWithSkin(result.Spec, coverDataUri: null, noteSkinDirectory: null);
        var decodedHtml = System.Net.WebUtility.HtmlDecode(html);
        Assert.That(decodedHtml, Does.Contain(result.Spec.SolverBadge!));
        Assert.That(decodedHtml, Does.Contain("防蹭让位"));
    }

    // -------------------------------------------------------------------------
    // 6. Real Disk .ma2 Verification (系ぎて 11663_04 / QZKago 799_03 / larva 746_03 / MET 10288 & 10030)
    // -------------------------------------------------------------------------

    [Test]
    public async Task RealDiskMa2_Should_Pass_AllFourFixes_On_Tsunagite_QZKago_Larva_And_MetCharts()
    {
        var chartsRoot = Environment.GetEnvironmentVariable("MARISA_TEST_CHARTS_ROOT");
        if (string.IsNullOrWhiteSpace(chartsRoot) || !Directory.Exists(chartsRoot))
        {
            Assert.Pass("MARISA_TEST_CHARTS_ROOT not set; skipped gracefully.");
            return;
        }

        var tsunagitePath = Path.Combine(chartsRoot, "charts", "11663", "11663_04.ma2");
        var qzkagoPath = Path.Combine(chartsRoot, "charts", "799", "799_03.ma2");
        var larvaPath = Path.Combine(chartsRoot, "charts", "746", "746_03.ma2");
        var met10288Path = Path.Combine(chartsRoot, "charts", "10288", "10288_03.ma2");
        var met10030Path = Path.Combine(chartsRoot, "charts", "10030", "10030_03.ma2");

        if (!File.Exists(tsunagitePath) || !File.Exists(qzkagoPath) || !File.Exists(larvaPath))
        {
            Assert.Pass("Local real .ma2 archive not present in this environment; skipped gracefully.");
            return;
        }

        // A. Real MET charts: 10288_03.ma2 ("MET 9 0 2 4" + "MET 9 192 4 4") & 10030_03.ma2 ("MET 13 0 4 2" + "MET 13 192 4 4")
        if (File.Exists(met10288Path))
        {
            var p10288 = Ma2ToMaiPlayAdapter.ParseMa2(File.ReadAllText(met10288Path));
            var m9 = p10288.Measures[9];
            Assert.That(m9.EndTick - m9.StartTick, Is.EqualTo(192), "10288_03.ma2 bar 9 (MET 9 0 2 4) must be 192 ticks, NOT 768!");
        }
        if (File.Exists(met10030Path))
        {
            var p10030 = Ma2ToMaiPlayAdapter.ParseMa2(File.ReadAllText(met10030Path));
            var m13 = p10030.Measures[13];
            Assert.That(m13.EndTick - m13.StartTick, Is.EqualTo(192), "10030_03.ma2 bar 13 (MET 13 0 4 2) must be 192 ticks!");
        }

        // B. 系ぎて Re:MASTER 15.0 (11663_04.ma2) bar 28: verbatim MaiPlay.Core 240Hz solve + Fix #1/#3/#4A
        var tsunagiteRaw = File.ReadAllText(tsunagitePath);
        var tsunagiteBar28 = await MaiMaiChartGuideCompiler.CompileAsync(new MaiMaiChartGuideCompileRequest
        {
            RawMa2Text = tsunagiteRaw,
            SongId = 11663,
            SongTitle = "系ぎて",
            LevelIndex = 4,
            Level = "15.0",
            ChartType = "DX",
            PassageSelector = "m28-m28",
            SolveOptions = new Ma2SolveOptions { Timeout = TimeSpan.FromSeconds(6) }
        });

        var tSolved = tsunagiteBar28.SolvedPassage!;
        Assert.Multiple(() =>
        {
            Assert.That(tSolved.TimedOut, Is.False);
            Assert.That(tsunagiteBar28.ConfidenceTier, Is.EqualTo(Ma2ConfidenceTier.Verified240Hz));
            Assert.That(tsunagiteBar28.GapCount, Is.EqualTo(0));
            Assert.That(tsunagiteBar28.State.PassageRange, Does.Not.Contain("m28-m28"));
            Assert.That(tsunagiteBar28.State.PassageRange, Does.Contain("m28.1-m28.2"));
            Assert.That(tsunagiteBar28.State.Pages, Is.GreaterThan(1));
            Assert.That(tsunagiteBar28.State.NextGroup, Is.Not.Empty);
            Assert.That(tsunagiteBar28.Spec.Bpm, Is.EqualTo(88.8).Within(0.1));
            Assert.That(tsunagiteBar28.Spec.Panels.All(p => p.Badge is not null && p.Badge.StartsWith("m28.")), Is.True);
            Assert.That(tSolved.SolvedNotes.Any(n => n.Hand == "L"), Is.True);
            Assert.That(tSolved.SolvedNotes.Any(n => n.Hand == "R"), Is.True);
            Assert.That(tsunagiteBar28.TechniqueTags, Does.Contain("单手转圈"));
            Assert.That(tsunagiteBar28.TechniqueTags, Does.Not.Contain("接力转圈"), "Single-hand spin must NOT be mislabeled 接力转圈");
            Assert.That(tsunagiteBar28.TechniqueTags, Does.Not.Contain("单手双星"), "系ぎて bar 28 has 0 slides!");
        });

        // Also check keyword/time selection on 系ぎて ("1:17")
        var tsunagiteAt117 = await MaiMaiChartGuideCompiler.CompileAsync(new MaiMaiChartGuideCompileRequest
        {
            RawMa2Text = tsunagiteRaw,
            SongId = 11663,
            SongTitle = "系ぎて",
            LevelIndex = 4,
            Level = "15.0",
            PassageSelector = "1:17",
            SolveOptions = new Ma2SolveOptions { Timeout = TimeSpan.FromSeconds(6) }
        });
        Assert.Multiple(() =>
        {
            Assert.That(tsunagiteAt117.SolvedPassage!.TimedOut, Is.False);
            Assert.That(tsunagiteAt117.ConfidenceTier, Is.EqualTo(Ma2ConfidenceTier.Verified240Hz));
            Assert.That(tsunagiteAt117.State.Notes.Count, Is.InRange(14, 26));
            Assert.That(tsunagiteAt117.State.PassageRange, Does.Not.Contain("m28-m28"));
            Assert.That(tsunagiteAt117.TechniqueTags, Does.Contain("单手转圈"));
            Assert.That(tsunagiteAt117.TechniqueTags, Does.Not.Contain("单手双星"));
        });

        // C. QZKago Requiem MASTER (799_03.ma2) "星星" & "2:00": airy 4~6 steps, <= 2 slides per panel!
        var qzRaw = File.ReadAllText(qzkagoPath);
        foreach (var sel in new[] { "星星", "2:00" })
        {
            var qzResult = await MaiMaiChartGuideCompiler.CompileAsync(new MaiMaiChartGuideCompileRequest
            {
                RawMa2Text = qzRaw,
                SongId = 799,
                SongTitle = "QZKago Requiem",
                LevelIndex = 3,
                Level = "14.9",
                ChartType = "SD",
                PassageSelector = sel,
                SolveOptions = new Ma2SolveOptions { Timeout = TimeSpan.FromSeconds(6) }
            });

            Assert.Multiple(() =>
            {
                Assert.That(qzResult.SolvedPassage!.TimedOut, Is.False, $"QZKago '{sel}' timed out");
                Assert.That(qzResult.PanelCount, Is.InRange(2, 4), $"QZKago '{sel}' panel count");
                Assert.That(qzResult.State.Notes.Count, Is.LessThanOrEqualTo(26), $"QZKago '{sel}' note cap");
                Assert.That(qzResult.Spec.Panels.All(p => p.Slides.Count <= 2), Is.True,
                    $"QZKago '{sel}' must keep <= 2 slides/panel, got [{string.Join(",", qzResult.Spec.Panels.Select(p => p.Slides.Count))}]");
                Assert.That(qzResult.Spec.Panels.All(p => p.Steps.Count + p.Slides.Count <= 9), Is.True,
                    $"QZKago '{sel}' panels too dense: [{string.Join(",", qzResult.Spec.Panels.Select(p => p.Steps.Count + p.Slides.Count))}]");
            });
        }

        // D. larva MASTER (746_03.ma2) "防蹭"
        var larvaResult = await MaiMaiChartGuideCompiler.CompileAsync(new MaiMaiChartGuideCompileRequest
        {
            RawMa2Text = File.ReadAllText(larvaPath),
            SongId = 746,
            SongTitle = "larva",
            LevelIndex = 3,
            Level = "14.8",
            ChartType = "SD",
            PassageSelector = "防蹭",
            SolveOptions = new Ma2SolveOptions { Timeout = TimeSpan.FromSeconds(6) }
        });

        Assert.Multiple(() =>
        {
            Assert.That(larvaResult.SolvedPassage!.TimedOut, Is.False);
            Assert.That(larvaResult.ConfidenceTier, Is.Not.EqualTo(Ma2ConfidenceTier.LosslessTimelineOnly));
            Assert.That(larvaResult.PanelCount, Is.InRange(2, 4));
            Assert.That(larvaResult.TechniqueTags, Does.Contain("防蹭让位"));
            Assert.That(larvaResult.Spec.Panels.All(p => p.Slides.Count <= 2), Is.True,
                $"larva '防蹭' must keep <= 2 slides/panel, got [{string.Join(",", larvaResult.Spec.Panels.Select(p => p.Slides.Count))}]");
        });
    }

    // -------------------------------------------------------------------------
    // 7. Fix #4A: Semantic 4~6 Step Panel Slicing (Rotation <= 8 Intact & <= 2 Slides/Panel)
    // -------------------------------------------------------------------------

    [Test]
    public void Fix4A_SliceIntoSemanticPanels_Should_Keep_8KeyRotation_Intact_And_Cap_Slides_To_2_Per_Panel()
    {
        // Case 1: 23 notes: 5 intro taps + 8-key CW rotation + 10 outro taps -> 4 panels [5, 8, 5, 5]
        var notes = new List<CompiledGuideNoteState>();
        var idx = 1;
        double t = 0;

        for (var i = 0; i < 5; i++)
        {
            var btn = i % 2 == 0 ? 1 : 8;
            notes.Add(MakeNoteState(idx++, "tap", i * 48, 0, t, btn, i % 2 == 0 ? "R" : "L", beat: (i / 2) + 1));
            t += 220;
        }

        t += 300;
        var spinStartGlobalIdx = idx;
        for (var k = 1; k <= 8; k++)
        {
            notes.Add(MakeNoteState(idx++, "tap", 500 + k * 24, 1, t, k, k <= 4 ? "R" : "L", beat: 1));
            t += 80;
        }
        var spinEndGlobalIdx = idx - 1;

        t += 340;
        for (var i = 0; i < 10; i++)
        {
            var btn = (i % 4) + 2;
            notes.Add(MakeNoteState(idx++, "tap", 1000 + i * 48, 2 + i / 5, t, btn, i % 2 == 0 ? "L" : "R", beat: (i % 4) + 1));
            t += 200;
        }

        var slices = MaiMaiChartGuideCompiler.SliceIntoSemanticPanels(notes, maxPanels: 4);

        Assert.That(slices.Count, Is.EqualTo(4));
        var spinPanels = slices
            .Where(sl => sl.Notes.Any(n => n.GlobalIndex >= spinStartGlobalIdx && n.GlobalIndex <= spinEndGlobalIdx))
            .ToList();
        Assert.That(spinPanels.Count, Is.EqualTo(1), "8-key rotation must NEVER be split across two panels!");
        Assert.That(spinPanels[0].Notes.Count(n => n.GlobalIndex >= spinStartGlobalIdx && n.GlobalIndex <= spinEndGlobalIdx), Is.EqualTo(8));
        foreach (var sl in slices)
        {
            if (sl == spinPanels[0])
                Assert.That(sl.Notes.Count, Is.InRange(8, 8));
            else
                Assert.That(sl.Notes.Count, Is.InRange(4, 6), $"Non-rotation panel {sl.PanelIndex + 1} had {sl.Notes.Count} notes (expected 4..6)");
        }

        // Case 2: Dense slide cluster with 6 slides + 6 interleaved taps (overlapping wait windows) -> NEVER > 2 slides per panel!
        var slideStorm = new List<CompiledGuideNoteState>();
        var sIdx = 1;
        for (var b = 0; b < 6; b++)
        {
            var baseMs = b * 240.0;
            slideStorm.Add(new CompiledGuideNoteState(
                GlobalIndex: sIdx++,
                Kind: "slide",
                AbsTick: b * 96,
                Measure: b / 4,
                RelativeTimeMs: baseMs,
                RelativeEndMs: baseMs + 480.0,
                Key: ((b % 8) + 1).ToString(),
                Button: (b % 8) + 1,
                TouchArea: null,
                IsBreak: false,
                IsEx: false,
                IsEach: false,
                HasFirework: false,
                SolvedHand: b % 2 == 0 ? "R" : "L",
                SolvedHeadHand: b % 2 == 0 ? "R" : "L",
                EffectiveHand: b % 2 == 0 ? "R" : "L",
                EffectiveHeadHand: b % 2 == 0 ? "R" : "L",
                IsGap: false,
                SlideStartMs: baseMs + 240.0,
                SlideEndMs: baseMs + 480.0,
                SlideEndButton: ((b + 4) % 8) + 1,
                SlideShape: "SI_",
                SlideNotation: $"{(b % 8) + 1}-{((b + 4) % 8) + 1}[4:1]",
                Beat: (b % 4) + 1));
            slideStorm.Add(MakeNoteState(sIdx++, "tap", b * 96 + 48, b / 4, baseMs + 120.0, ((b + 2) % 8) + 1, b % 2 == 0 ? "L" : "R", beat: (b % 4) + 1));
        }

        var slideSlices = MaiMaiChartGuideCompiler.SliceIntoSemanticPanels(slideStorm, maxPanels: 4);
        Assert.That(slideSlices.Count, Is.InRange(3, 4));
        foreach (var sl in slideSlices)
        {
            var slideCnt = sl.Notes.Count(n => n.Kind == "slide");
            Assert.That(slideCnt, Is.LessThanOrEqualTo(2), $"Panel {sl.PanelIndex + 1} had {slideCnt} slides (must be <= 2)");
            Assert.That(sl.Notes.Count, Is.InRange(2, 6));
        }
    }

    // -------------------------------------------------------------------------
    // 8. HandOverrides, FlipPanelHands, PanelSplits & Quoted-Card Refinement
    // -------------------------------------------------------------------------

    [Test]
    public async Task Refine_HandOverrides_And_FlipPanelHands_Should_Update_Hands_And_Preserve_AllNotes()
    {
        var ma2 = BuildTwoPanelSyntheticMa2();

        var initial = await MaiMaiChartGuideCompiler.CompileAsync(new MaiMaiChartGuideCompileRequest
        {
            RawMa2Text = ma2,
            SongId = 11101,
            SongTitle = "TestChart",
            LevelIndex = 3,
            PassageSelector = "m1-m4"
        });

        Assert.That(initial.PanelCount, Is.GreaterThanOrEqualTo(2));
        var totalNotes = initial.State.Notes.Count;

        // Snapshot into BotCardSnapshot.Payload (simulating quote-reply roundtrip)
        var snapshot = new BotCardSnapshot(
            Kind: BotCardKind.MaiMaiChartGuide,
            Game: "maimai",
            OwnerQq: 123456,
            OwnerName: "Tester",
            Title: initial.Spec.Title,
            StructuredSummary: initial.StructuredSummary,
            CapturedAtUtc: DateTimeOffset.UtcNow,
            Payload: initial.State);

        var retrievedState = snapshot.Payload as CompiledChartGuideState;
        Assert.That(retrievedState, Is.Not.Null);

        var beforeSlices = MaiMaiChartGuideCompiler.SliceIntoSemanticPanels(retrievedState!.Notes);
        var p1HandsBefore = beforeSlices[0].Notes.Select(n => n.EffectiveHand).ToArray();
        var p2HandsBefore = beforeSlices[1].Notes.Select(n => n.EffectiveHand).ToArray();

        // Flip Panel 2 hands via 2-arg FlipPanelHands
        var flipped = MaiMaiChartGuideCompiler.FlipPanelHands(retrievedState, panelNumber1Based: 2);
        var afterFlipSlices = MaiMaiChartGuideCompiler.SliceIntoSemanticPanels(flipped.State.Notes);

        Assert.Multiple(() =>
        {
            Assert.That(flipped.State.Notes.Count, Is.EqualTo(totalNotes), "FlipPanelHands must preserve 100% of notes");
            Assert.That(afterFlipSlices[0].Notes.Select(n => n.EffectiveHand).ToArray(), Is.EqualTo(p1HandsBefore),
                "Panel 1 hands must stay untouched when flipping panel 2");
            for (var i = 0; i < p2HandsBefore.Length; i++)
            {
                var expected = p2HandsBefore[i] switch { "L" => "R", "R" => "L", var other => other };
                Assert.That(afterFlipSlices[1].Notes[i].EffectiveHand, Is.EqualTo(expected), $"Panel 2 note {i + 1} did not flip");
            }
        });

        // Apply explicit step overrides + custom panel split + new tips via Refine
        var refined = MaiMaiChartGuideCompiler.Refine(flipped.State, new MaiMaiChartGuideRefineRequest
        {
            HandOverrides = new Dictionary<string, string>
            {
                ["p1:s1"] = "L",
                ["#2"] = "R",
                ["#3"] = ""
            },
            PanelSplits = [6, 12],
            Tips = ["第1盘起手改左手更顺"]
        });

        Assert.Multiple(() =>
        {
            Assert.That(refined.State.Notes.Count, Is.EqualTo(totalNotes));
            Assert.That(refined.State.Notes[0].EffectiveHand, Is.EqualTo("L"));
            Assert.That(refined.State.Notes[1].EffectiveHand, Is.EqualTo("R"));
            Assert.That(refined.State.Notes[2].EffectiveHand, Is.EqualTo(""));
            Assert.That(refined.Spec.Tips, Does.Contain("第1盘起手改左手更顺"));
            Assert.That(refined.PanelCount, Is.EqualTo(3));
        });

        // Regression (#118): FlipPanels + HandOverrides precedence (step override MUST win over FlipPanels!)
        var flipPlusOverride = MaiMaiChartGuideCompiler.Refine(initial.State, new MaiMaiChartGuideRefineRequest
        {
            FlipPanels = [2],
            HandOverrides = new Dictionary<string, string> { ["p2:s1"] = "L" }
        });
        var flipPlusSlices = MaiMaiChartGuideCompiler.SliceIntoSemanticPanels(flipPlusOverride.State.Notes);
        Assert.Multiple(() =>
        {
            Assert.That(flipPlusSlices[1].Notes[0].EffectiveHand, Is.EqualTo("L"),
                "Explicit step HandOverride p2:s1='L' must take precedence over FlipPanels=[2]");
            for (var i = 1; i < p2HandsBefore.Length; i++)
            {
                var expected = p2HandsBefore[i] switch { "L" => "R", "R" => "L", var other => other };
                Assert.That(flipPlusSlices[1].Notes[i].EffectiveHand, Is.EqualTo(expected));
            }
        });

        // Regression (#118): ResetOverrides restores original solved hands & clears AppliedHandOverrides
        var resetAfterFlip = MaiMaiChartGuideCompiler.Refine(flipped.State, new MaiMaiChartGuideRefineRequest
        {
            ResetOverrides = true
        });
        Assert.Multiple(() =>
        {
            Assert.That(resetAfterFlip.State.AppliedHandOverrides.Count, Is.EqualTo(0));
            var resetSlices = MaiMaiChartGuideCompiler.SliceIntoSemanticPanels(resetAfterFlip.State.Notes);
            Assert.That(resetSlices[1].Notes.Select(n => n.EffectiveHand).ToArray(), Is.EqualTo(p2HandsBefore));
        });

        // A manifest ID alone does not establish the chart type.
        var manifestDx = new Ma2ManifestSong { Id = 11379, Title = "sølips" };
        var fromManifest = MaiMaiChartGuideCompiler.CompileFromSolved(
            initial.SolvedPassage!,
            new MaiMaiChartGuideCompileRequest { SongId = null, ChartType = null },
            manifestSong: manifestDx);
        Assert.That(fromManifest.State.ChartType, Is.EqualTo("unknown"));
    }

    // -------------------------------------------------------------------------
    // 9. Strict Timeout & Error Graceful Fallback (NEVER Freeze Bot Thread!)
    // -------------------------------------------------------------------------

    [Test]
    public async Task SolvePassageAsync_Should_Timeout_Gracefully_And_Fallback_To_LosslessTimeline()
    {
        var parsed = Ma2ToMaiPlayAdapter.ParseMa2(BuildTwoPanelSyntheticMa2());
        var selection = Ma2ToMaiPlayAdapter.SelectPassage(parsed, "m1-m4");

        var tokenObservedCancelled = new ManualResetEventSlim(false);
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var timedOutResult = await Ma2ToMaiPlayAdapter.SolvePassageAsync(parsed, selection, new Ma2SolveOptions
        {
            Timeout = TimeSpan.FromMilliseconds(120),
            CustomPlanner = (_, _, ct) =>
            {
                var deadline = DateTime.UtcNow.AddSeconds(5);
                while (DateTime.UtcNow < deadline)
                {
                    if (ct.IsCancellationRequested)
                    {
                        tokenObservedCancelled.Set();
                        ct.ThrowIfCancellationRequested();
                    }
                    Thread.Sleep(15);
                }
                throw new InvalidOperationException("Should have timed out");
            }
        });
        sw.Stop();

        Assert.Multiple(() =>
        {
            Assert.That(sw.ElapsedMilliseconds, Is.LessThan(1500), "Timeout guard must abort promptly");
            Assert.That(tokenObservedCancelled.Wait(500), Is.True, "Timeout guard must signal planner CancellationToken");
            Assert.That(timedOutResult.TimedOut, Is.True);
            Assert.That(timedOutResult.ConfidenceTier, Is.EqualTo(Ma2ConfidenceTier.LosslessTimelineOnly));
            Assert.That(timedOutResult.SolverBadge, Is.EqualTo("无损真谱时间轴"));
            Assert.That(timedOutResult.SolvedNotes.Count, Is.EqualTo(selection.Notes.Count), "Fallback must stay lossless");
            Assert.That(timedOutResult.SolvedNotes.All(n => n.Hand == "" && n.IsGap), Is.True, "All hands must be honestly blanked on fallback");
        });

        // Also test an uncooperative solver that ignores CT past WaitAsync
        var uncooperativeFinished = new ManualResetEventSlim(false);
        var uncooperativeSawCancel = false;
        Exception? lateTokenException = null;
        var hardTimedOut = await Ma2ToMaiPlayAdapter.SolvePassageAsync(parsed, selection, new Ma2SolveOptions
        {
            Timeout = TimeSpan.FromMilliseconds(80),
            CustomPlanner = (_, _, ct) =>
            {
                try
                {
                    Thread.Sleep(450);
                    uncooperativeSawCancel = ct.IsCancellationRequested;
                }
                catch (Exception ex)
                {
                    lateTokenException = ex;
                }
                finally
                {
                    uncooperativeFinished.Set();
                }
                throw new OperationCanceledException(ct);
            }
        });

        Assert.Multiple(() =>
        {
            Assert.That(hardTimedOut.TimedOut, Is.True);
            Assert.That(uncooperativeFinished.Wait(1500), Is.True);
            Assert.That(lateTokenException, Is.Null, "CTS must not be disposed while background solver still checks token");
            Assert.That(uncooperativeSawCancel, Is.True, "Uncooperative solver must still see cancelled token after WaitAsync timeout");
        });

        // Also test exception fallback
        var errorResult = await Ma2ToMaiPlayAdapter.SolvePassageAsync(parsed, selection, new Ma2SolveOptions
        {
            Timeout = TimeSpan.FromSeconds(2),
            CustomPlanner = (_, _, _) => throw new InvalidOperationException("Simulated solver crash")
        });

        Assert.Multiple(() =>
        {
            Assert.That(errorResult.TimedOut, Is.False);
            Assert.That(errorResult.ConfidenceTier, Is.EqualTo(Ma2ConfidenceTier.LosslessTimelineOnly));
            Assert.That(errorResult.SolvedNotes.Count, Is.EqualTo(selection.Notes.Count));
            Assert.That(errorResult.FallbackReason, Does.Contain("求解异常").And.Not.Contain("Simulated solver crash"));
        });
    }

    // -------------------------------------------------------------------------
    // Helpers
    // -------------------------------------------------------------------------

    private static CompiledGuideNoteState MakeNoteState(
        int globalIdx,
        string kind,
        long absTick,
        int measure,
        double timeMs,
        int button,
        string hand,
        int beat = 1) =>
        new(
            GlobalIndex: globalIdx,
            Kind: kind,
            AbsTick: absTick,
            Measure: measure,
            RelativeTimeMs: timeMs,
            RelativeEndMs: timeMs,
            Key: button.ToString(),
            Button: button,
            TouchArea: null,
            IsBreak: false,
            IsEx: false,
            IsEach: false,
            HasFirework: false,
            SolvedHand: hand,
            SolvedHeadHand: null,
            EffectiveHand: hand,
            EffectiveHeadHand: null,
            IsGap: false,
            Beat: beat);

    private static string BuildSyntheticTsunagiteHalfTimeMa2()
    {
        var sb = new StringBuilder();
        sb.AppendLine("VERSION\t0.00.00\t1.04.00");
        sb.AppendLine("BPM_DEF\t88.800\t88.800\t177.600\t88.800");
        sb.AppendLine("MET_DEF\t4\t4");
        sb.AppendLine("RESOLUTION\t384");
        sb.AppendLine("BPM\t0\t0\t88.800");
        sb.AppendLine("BPM\t38\t0\t177.600");
        sb.AppendLine("MET\t0\t0\t4\t4");
        // Light lead-in at bar 27
        sb.AppendLine("NMTAP\t27\t192\t0");
        sb.AppendLine("NMTAP\t27\t288\t6");
        // Authentic bar 28 structure: 4 beats of 12-note CCW spin + flipping 4b/4h and 8b/8h partners
        for (var beat = 0; beat < 4; beat++)
        {
            var baseTick = beat * 96;
            var partnerPos = beat % 2 == 0 ? 3 : 7; // 0-based: 3 -> btn 4, 7 -> btn 8
            var spinStartPos = beat % 2 == 0 ? 7 : 3;
            sb.AppendLine($"BRTAP\t28\t{baseTick}\t{partnerPos}");
            sb.AppendLine($"NMTAP\t28\t{baseTick}\t{spinStartPos}");
            sb.AppendLine($"NMHLD\t28\t{baseTick + 12}\t{partnerPos}\t0");
            for (var step = 1; step < 12; step++)
            {
                var pos = ((spinStartPos - step) % 8 + 8) % 8;
                sb.AppendLine($"NMTAP\t28\t{baseTick + step * 8}\t{pos}");
            }
        }
        // Main BPM 177.6 section (bars 38..85) so MainBpm = 177.6 while bar 28 local BPM = 88.8
        sb.AppendLine("NMTAP\t38\t0\t0");
        sb.AppendLine("NMTAP\t85\t0\t7");
        return sb.ToString();
    }

    private static string BuildTwoPanelSyntheticMa2()
    {
        var sb = new StringBuilder();
        sb.AppendLine("VERSION\t0.00.00\t1.04.00");
        sb.AppendLine("BPM_DEF\t150.000\t150.000\t150.000\t150.000");
        sb.AppendLine("MET_DEF\t4\t4");
        sb.AppendLine("RESOLUTION\t384");
        sb.AppendLine("BPM\t0\t0\t150.000");
        // 18 alternating taps across bars 1..4
        var seq = new[] { 0, 7, 1, 6, 2, 5, 3, 4, 0, 7, 1, 6, 2, 5, 3, 4, 0, 7 };
        for (var i = 0; i < seq.Length; i++)
        {
            var bar = 1 + i / 6;
            var tick = (i % 6) * 64;
            sb.AppendLine($"NMTAP\t{bar}\t{tick}\t{seq[i]}");
        }
        return sb.ToString();
    }

    private static string BuildMultiSectionSyntheticMa2()
    {
        var sb = new StringBuilder();
        sb.AppendLine("VERSION\t0.00.00\t1.04.00");
        sb.AppendLine("BPM_DEF\t150.000\t150.000\t150.000\t150.000");
        sb.AppendLine("MET_DEF\t4\t4");
        sb.AppendLine("RESOLUTION\t384");
        sb.AppendLine("BPM\t0\t0\t150.000");

        // Bars 1..3: light intro
        sb.AppendLine("NMTAP\t1\t0\t0");
        sb.AppendLine("NMTAP\t2\t0\t7");
        sb.AppendLine("NMTAP\t3\t0\t1");

        // Bars 10..11: clear 12-key CW spin (转圈)
        for (var k = 0; k < 12; k++)
        {
            var abs = 10 * 384 + k * 24;
            sb.AppendLine($"NMTAP\t{abs / 384}\t{abs % 384}\t{k % 8}");
        }

        // Bars 20..21: break cluster (绝赞)
        for (var k = 0; k < 8; k++)
        {
            var abs = 20 * 384 + k * 48;
            sb.AppendLine($"BRTAP\t{abs / 384}\t{abs % 384}\t{(k % 2 == 0 ? 1 : 6)}");
        }

        // Bars 34..37: dense ending (尾杀)
        for (var k = 0; k < 24; k++)
        {
            var abs = 34 * 384 + k * 48;
            sb.AppendLine($"NMTAP\t{abs / 384}\t{abs % 384}\t{(k % 2 == 0 ? 0 : 7)}");
            if (k % 4 == 0)
            {
                sb.AppendLine($"BRTAP\t{abs / 384}\t{abs % 384}\t{(k % 8 == 0 ? 2 : 5)}");
            }
        }

        return sb.ToString();
    }

    [Test, Category("Ma2Offline")]
    public async Task WarmupRecoversHoldDeferredLaunchAndChainOrDeclinesOverBudget()
    {
        var doc = Ma2Document.Parse("""
            BPM_DEF 120
            BPM 0 0 120
            RESOLUTION 384
            HLD 0 0 4 2400
            STR 1 0 0
            SI_ 1 0 0 1920 96 4
            STR 2 0 1
            SI_ 2 0 1 96 960 5
            CNSI_ 4 288 5 0 768 1
            TAP 5 288 7
            """);
        var parsed = Ma2ToMaiPlayAdapter.FromDocument(doc);
        var range = MaiMaiChartGuideCompiler.ResolveRange(doc, "b5:288-b5:288");
        var selection = MaiMaiChartGuideCompiler.SelectRange(parsed, range);
        var slice = Ma2ToMaiPlayAdapter.BuildMaiPlaySlice(parsed, selection, .1);
        Assert.That(slice.OriginChartMs, Is.Zero);
        Assert.That(slice.NoteIdMap.Values.Count(x => x.IsSlideBody), Is.EqualTo(2));
        Assert.That(parsed.Notes.Any(n => n.SlideSegments?.Count == 2), Is.True);
        var called = false;
        var lossless = await Ma2ToMaiPlayAdapter.SolvePassageAsync(parsed, selection, new()
        {
            MaxPrefixSeconds = 2, CustomPlanner = (_, _, _) => { called = true; throw new InvalidOperationException(); }
        });
        Assert.That(called, Is.False);
        Assert.That(lossless.ConfidenceTier, Is.EqualTo(Ma2ConfidenceTier.LosslessTimelineOnly));
        Assert.That(lossless.FallbackReason, Does.Contain("预算"));
        Assert.That(lossless.SolvedNotes.Single().IsGap, Is.True);
    }
}
