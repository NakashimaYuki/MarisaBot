using System;
using System.Linq;
using Marisa.Plugin.Shared.MaiMaiDx;
using NUnit.Framework;

namespace Marisa.Plugin.Test;

[Category("Ma2Offline")]
public class Ma2TimelineTest
{
    [Test]
    public void TempoPrefixIntegratesBothSidesAndMergesDuplicates()
    {
        var doc = Ma2Document.Parse("""
            BPM_DEF 120
            BPM 0 192 240
            BPM 0 96 120
            BPM 0 192 240
            MET 0 144 4 3
            TAP 0 96 7
            BRK 0 288 0
            BRK 0 288 4
            """);
        var clock = doc.Clock;
        Assert.That(clock.RawBpms.Select(p => p.AbsTick), Is.EqualTo(new[] { 192, 96, 192 }));
        Assert.That(clock.EffectiveBpms[^1].SourceLines, Is.EqualTo(new[] { 2, 4 }));
        Assert.That(clock.BpmChanges.Single().AbsTick, Is.EqualTo(192));
        Assert.That(clock.SpanMs(96, 192), Is.EqualTo(750).Within(1e-8));
        var cursor = clock.CreateCursor();
        foreach (var tick in new[] { 0, 1, 95, 96, 191, 192, 193, 384, 12 })
            Assert.That(cursor.TickToMs(tick), Is.EqualTo(clock.TickToMs(tick)).Within(1e-8));
        var edge = doc.Timeline.Edges.Single();
        Assert.That(edge.DeltaMs, Is.EqualTo(750));
        Assert.That(edge.Flags.HasFlag(EdgeFlags.Bpm | EdgeFlags.Meter | EdgeFlags.Expand | EdgeFlags.Width), Is.True);
    }

    [TestCase("BPM 0 0 130\nBPM 0 0 150", "conflicting_tempo")]
    [TestCase("MET 1 0 4 3\nMET 1 0 4 2", "conflicting_meter")]
    [TestCase("NEW_TAP 1 0 4", "unknown_opcode")]
    [TestCase("NMTAP 1 0 8", "invalid_record")]
    [TestCase("THO 0 0 0 -2 C 0 M1", "invalid_record")]
    public void IncompleteSourceCannotProveAbsence(string text, string code)
    {
        var doc = Ma2Document.Parse(text);
        Assert.That(doc.Diagnostics.Select(d => d.Code), Does.Contain(code));
        var result = Ma2Matcher.MatchChart(doc, new(PatternPreset.Rotation));
        Assert.That(result.Status, Is.EqualTo(EvidenceStatus.Partial));
        Assert.That(result.Coverage.Unknown, Is.EqualTo(1));
    }

    [TestCase(4, 3, 4, 3)]
    [TestCase(4, 2, 4, 2)]
    [TestCase(8, 7, 8, 7)]
    [TestCase(12, 11, 12, 11)]
    [TestCase(3, 4, 4, 3)]
    public void MeterCoordinatesDoNotRewriteFileBars(int a, int b, int den, int num)
    {
        var doc = Ma2Document.Parse($"MET 0 100 {a} {b}\nTAP 1 0 0");
        var m = doc.Clock.Measures(500).ToArray();
        Assert.That(m[0].EndTick, Is.EqualTo(100));
        Assert.That((m[1].Denominator, m[1].Numerator), Is.EqualTo((den, num)));
        Assert.That(m[1].EndTick, Is.EqualTo(100 + 384 * num / den));
        Assert.That(doc.Clock.Position(100).Beat, Is.EqualTo(1));
        Assert.That(doc.Frames.Single().AbsTick, Is.EqualTo(384));
        Assert.That(Ma2ToMaiPlayAdapter.FromDocument(doc).Measures[0].EndTick, Is.EqualTo(100));
    }

    [Test]
    public void FractionalMeasuresDoNotDrift()
    {
        var doc = Ma2Document.Parse("MET_DEF 12 11\nTAP 110 0 0\nRESOLUTION 100");
        var clock = doc.Clock;
        Assert.That(clock.Measures(11000).Last().StartTick, Is.EqualTo(11000));
        Assert.That(clock.Position(10999).Measure, Is.EqualTo(119));
        var pos = clock.Position(11000);
        Assert.That((pos.Bar, pos.Measure, pos.Beat), Is.EqualTo((110L, 120L, 1)));
        Assert.That(clock.Position(11001).BeatOffset, Is.EqualTo(new Rational(3, 25)));
    }

    [Test]
    public void Non384WrittenTempoAndEquivalentRemainSeparate()
    {
        var doc = Ma2Document.Parse("RESOLUTION 768\nBPM_DEF 88.8\nTAP 0 0 7\nTAP 0 12 0\nTAP 0 24 1\nTAP 0 36 2");
        var run = Ma2Matcher.MatchChart(doc, new(PatternPreset.Sweep)).Items.Single().Rhythm.Single();
        Assert.That(run.EquivalentDivision(177.6m), Is.EqualTo(32));
        Assert.That(run.WrittenBpm, Is.EqualTo(88.8m));
        Assert.That(run.WrittenFraction, Is.EqualTo(new Rational(1, 64)));
        Assert.That(run.MinMs, Is.EqualTo(42.23).Within(.01));
    }

    [Test]
    public void ScaledSlidesAndHighDivisionsAgreeWithLegacyProjection()
    {
        var doc = Ma2Document.Parse("""
            RESOLUTION 768
            CLK_DEF 0
            CLK 0 96
            STR 0 0 0
            SI_ 0 0 0 192 48 4
            TAP 0 32 1
            """);
        var chart = Ma2ChartParser.Project(doc);
        var feature = Ma2ChartParser.ExtractFeatures(1, 0, "test.ma2", false, chart);
        Assert.That(doc.Header.ClockDefinition, Is.Zero);
        Assert.That(feature.Slide16_1Count, Is.EqualTo(1));
        Assert.That(feature.HighDiv24PlusBars, Is.EqualTo(1));
        Assert.That(feature.CustomWaitSlideCount, Is.Zero);
        Assert.That(Ma2Matcher.MatchChart(doc, new(PatternPreset.Slide16_1)).Items.Length, Is.EqualTo(1));
        Assert.That(Ma2ChartParser.FindPatternBars(chart, feature, "slide_16_1"), Is.EqualTo(new[] { 0 }));
        Assert.That(Ma2ChartParser.FindHighDivBars(chart), Is.EqualTo(new[] { 0 }));
    }

    [Test]
    public void LegacyAndNewOpcodesRetainProvenance()
    {
        var doc = Ma2Document.Parse("""
            VERSION 0 1.04.00
            CLK_DEF 384
            CLK 0 288
            GENERATED_BY sample writer
            SEF 0 1 3
            TAP 0 0 0
            XTP 0 1 1
            BRK 0 2 2
            HLD 0 3 3 1
            XHO 0 4 4 1
            STR 0 5 5
            BST 0 6 6
            XST 0 7 7
            BXTAP 0 8 0
            BRHLD 0 9 1 6
            EXSTR 0 10 2
            NMTHO 0 11 0 96 C 1 M1
            TTP 0 11 3 E 0
            T_REC_ALL 13
            """);
        Assert.That(doc.Diagnostics, Is.Empty);
        Assert.That(doc.Header.GeneratedBy, Is.EqualTo("sample writer"));
        Assert.That(doc.Header.Statistics["T_REC_ALL"], Is.EqualTo(13));
        Assert.That(doc.Extensions.Select(e => e.Opcode), Is.EqualTo(new[] { "CLK", "SEF" }));
        Assert.That(doc.Timeline.Heads.Length, Is.EqualTo(13));
        Assert.That(doc.Touches[0], Is.EqualTo(new TouchPayload("C", "C", true, "M1")));
        Assert.That(doc.Frames[^1].DistinctTouchCount, Is.EqualTo(2));
        Assert.That(doc.Events[doc.Timeline.Heads[0].EventId].SourceLine, Is.EqualTo(6));
        var projection = Ma2ChartCatalog.ProjectScore(doc);
        Assert.That((projection.TrueBreakCount, projection.ExBreakCount), Is.EqualTo((3, 1)));
    }
}
