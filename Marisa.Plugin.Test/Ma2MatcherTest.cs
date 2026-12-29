using System;
using System.IO;
using System.Linq;
using System.Threading;
using Marisa.Plugin.Shared.MaiMaiDx;
using NUnit.Framework;

namespace Marisa.Plugin.Test;

[Category("Ma2Offline")]
public class Ma2MatcherTest
{
    private string? _root;

    [TearDown]
    public void TearDown()
    {
        if (_root != null && Directory.Exists(_root)) Directory.Delete(_root, true);
        _root = null;
    }

    private static Ma2Document Keys(params string[] groups) =>
        Ma2Document.Parse(string.Join("\n", groups.SelectMany((keys, i) =>
            keys.Select(k => $"TAP {i / 32} {i % 32 * 12} {k - '1'}"))));

    private static Ma2MatchResult Find(Ma2Document doc, params PatternStep[] where) =>
        Ma2Matcher.MatchChart(doc, new(Where: where));

    [Test]
    public void WholeGroupRotationWidthChangesAndOpposingChoices()
    {
        var doc = Keys("7", "8", "15", "26", "37", "4");
        var parts = Find(doc, new PatternStep(PatternOp.Rotate, Landing: Landing.Expand, Width: 1),
            new(PatternOp.Rotate, Link: PatternLink.Shared, Width: 2, Dir: PatternDir.Same, Landing: Landing.Contract));
        Assert.That(parts.Items.Single().Geometry.Select(g => g.Landing), Is.EqualTo(new[] { Landing.Expand, Landing.Contract }));
        Assert.That(Find(Keys("34", "56", "78"), new PatternStep(PatternOp.Rotate, Stride: 2, MinSteps: 2)).Items.Length, Is.EqualTo(1));
        Assert.That(Find(Keys("34", "56", "78"), new PatternStep(PatternOp.Rotate)).Items, Is.Empty);
        var choices = Find(Keys("1357", "2468", "1357"), new PatternStep(PatternOp.Rotate));
        Assert.That(choices.Items.Length, Is.EqualTo(2));
        Assert.That(choices.Items.All(x => !x.Geometry.Single().DirectionUnique), Is.True);
        Assert.That(Find(Keys("15", "26", "38"), new PatternStep(PatternOp.Rotate, MinSteps: 2)).Items, Is.Empty);
    }

    [Test]
    public void LaneProjectionPreservesAccompanimentAndOverlaps()
    {
        var doc = Keys("1", "25", "36", "47", "8");
        var hits = Find(doc, new PatternStep(PatternOp.Rotate, Landing: Landing.Lane, MinSteps: 3)).Items;
        Assert.That(hits.Select(x => x.StartTick), Is.EqualTo(new[] { 0, 12 }));
        Assert.That(hits[0].Geometry.Single().CompanionMasks, Is.EqualTo(new[] { 0, 16, 32, 64 }));
        Assert.That(hits[1].Geometry.Single().CoversWholeGroup, Is.False);
        Assert.That(hits[0].EventIds.Length, Is.EqualTo(7));
        Assert.That(Find(doc, new PatternStep(PatternOp.Rotate, MinSteps: 3)).Items, Is.Empty);
    }

    [Test]
    public void FanAndTrillAreDistinctFromFullRotation()
    {
        var fan = Keys("1", "28", "37", "46", "5");
        Assert.That(Find(fan, new PatternStep(PatternOp.Fan, MinSteps: 4)).Items.Length, Is.EqualTo(1));
        Assert.That(Find(Keys("1", "28", "36", "46", "5"), new PatternStep(PatternOp.Fan, MinSteps: 4)).Items, Is.Empty);
        var trill = Keys("1", "2", "1", "2", "1", "2", "1", "2", "1");
        Assert.That(Ma2Matcher.MatchChart(trill, new(PatternPreset.Rotation)).Items, Is.Empty);
        Assert.That(Ma2Matcher.MatchChart(trill, new(PatternPreset.Trill)).Items.Single().Geometry[0].StepCount, Is.EqualTo(8));
        Assert.That(Ma2Matcher.MatchChart(Keys("1", "1", "1"), new(PatternPreset.Jack)).Items.Length, Is.EqualTo(1));
        Assert.That(Ma2Matcher.MatchChart(Keys("15", "16", "17"), new(PatternPreset.Anchor)).Items, Is.Not.Empty);
    }

    [TestCase(240, 12, ChangeCause.Bpm, 2d)]
    [TestCase(240, 24, ChangeCause.Cancelled, 1d)]
    [TestCase(120, 24, ChangeCause.Subdivision, .5d)]
    [TestCase(180, 24, ChangeCause.Combined, .75d)]
    public void IndependentSpeedAxes(int bpm, int dt, ChangeCause cause, double ratio)
    {
        var doc = Ma2Document.Parse($"BPM_DEF 120\nBPM 0 12 {bpm}\nTAP 0 0 0\nTAP 0 12 1\nTAP 0 {12 + dt} 2");
        var change = Find(doc, new PatternStep(PatternOp.Rotate)).Items.Single().Transitions.Single();
        Assert.That(change.Cause, Is.EqualTo(cause));
        Assert.That(change.SpeedRatio, Is.EqualTo(ratio).Within(1e-7));
        Assert.That(Find(doc, new PatternStep(PatternOp.Rotate, Speed: SpeedMode.Change)).Items.Any(), Is.EqualTo(ratio != 1));
        Assert.That(Find(doc, new PatternStep(PatternOp.Rotate, Speed: SpeedMode.Change, Axis: SpeedAxis.Ticks)).Items.Any(),
            Is.EqualTo(dt != 12));
    }

    [Test]
    public void ContinuousJoinAndCrossBarSweep()
    {
        var doc = Ma2Document.Parse(string.Join("\n", Enumerable.Range(0, 9).Select(i => $"TAP 0 {288 + i * 12} {i % 8}"))
            + "\nTAP 1 24 1\nTAP 1 24 5\nTAP 1 48 2\nTAP 1 48 6\nTAP 1 72 3\nTAP 1 72 7\nTAP 1 96 4\nTAP 1 96 0");
        var spin = Ma2Matcher.MatchChart(doc, new(PatternPreset.SpinFamily)).Items.Single();
        Assert.That(spin.Join!.Kind, Is.EqualTo(JoinKind.Continuous));
        Assert.That(spin.Join.GapTicks, Is.EqualTo(24));
        Assert.That(spin.Edges.Length, Is.EqualTo(12));
        Assert.That(spin.Edges[8].DeltaTicks, Is.EqualTo(24));
        var transition = spin.Transitions.Single();
        Assert.That((transition.PivotTick, transition.FromDt, transition.ToDt), Is.EqualTo((384L, 12L, 24L)));
        Assert.That(transition.SpeedRatio, Is.EqualTo(0.5).Within(1e-9));
        Assert.That(Find(Ma2Document.Parse("TAP 0 372 7\nTAP 1 0 2"), new PatternStep(PatternOp.Rotate)).Items, Is.Empty);
    }

    [Test]
    public void OpenWaitAndHalfOpenShootExcludeEachOthersEndpoints()
    {
        var d = Ma2Document.Parse("""
            STR 0 0 0
            SCR 0 0 0 96 96 4
            TAP 0 24 0
            TAP 0 48 1
            TAP 0 96 0
            TAP 0 192 0
            """);
        var slide = new PatternStep(PatternOp.Slide, Flags: [PatternFlag.SameKey, PatternFlag.PathCross]);
        var waiting = Find(d, slide, new(PatternOp.Frame, Link: PatternLink.DuringWait, Channel: PatternChannel.Buttons));
        Assert.That(waiting.Items.Select(m => m.Geometry[1].StartTick), Is.EqualTo(new[] { 24, 48 }));
        var shooting = Find(d, slide, new(PatternOp.Frame, Link: PatternLink.DuringShoot));
        Assert.That(shooting.Items.Single().Geometry[1].StartTick, Is.EqualTo(96));
        Assert.That(d.Tracks.Intervals.At(0), Is.Empty);
        Assert.That(d.Tracks.Intervals.At(96).Single().Kind, Is.EqualTo(IntervalKind.SlideActive));
        Assert.That(d.Tracks.Intervals.At(192), Is.Empty);
        var control = Ma2Document.Parse("STR 0 0 0\nSI_ 0 0 0 96 24 4\nTAP 0 96 0");
        Assert.That(Ma2Matcher.MatchChart(control, new(PatternPreset.AntiRub)).Items, Is.Empty);
    }

    [Test]
    public void LinksRespectHoldBoundariesNegativeConstraintsAndOrDeduplication()
    {
        var d = Ma2Document.Parse("HLD 0 0 1 96\nTAP 0 48 2\nBRK 0 96 4");
        var hold = new PatternStep(PatternOp.Hold, Tests: [new(NumericField.HoldMs, Comparison.Eq, 500)]);
        var tap = new PatternStep(PatternOp.Frame, Flags: [PatternFlag.Tap, PatternFlag.Plain]);
        var br = new PatternStep(PatternOp.Frame, Flags: [PatternFlag.Break]);
        Assert.That(Find(d, hold, tap with { Link = PatternLink.Overlap }).Items.Length, Is.EqualTo(1));
        Assert.That(Find(d, hold, br with { Link = PatternLink.Overlap }).Items, Is.Empty);
        Assert.That(Find(d, hold, tap with { Link = PatternLink.Without }).Items, Is.Empty);
        Assert.That(Find(d, hold, br with { Link = PatternLink.Without }).Items.Length, Is.EqualTo(1));
        Assert.That(Find(d, tap, br with { Link = PatternLink.Next }).Items.Length, Is.EqualTo(1));
        Assert.That(Find(d, br, tap with { Link = PatternLink.SameChart }).Items.Length, Is.EqualTo(1));
        Assert.That(Find(d, tap, br with { Link = PatternLink.Within, Tests = [new(NumericField.GapTicks, Comparison.Le, 47)] }).Items, Is.Empty);
        Assert.That(Find(d, tap, tap with { Branch = 2 }, br with { Branch = 3 }).Items.Length, Is.EqualTo(2));
        Assert.That(Ma2Matcher.MatchChart(d, new(PatternPreset.HoldLock)).Items.Length, Is.EqualTo(1));
    }

    [Test]
    public void AmbiguousParentsAndOrphansAreNeverDequeued()
    {
        var d = Ma2Document.Parse("""
            STR 0 0 0
            STR 0 0 0
            SI_ 0 0 0 24 24 4
            SI_ 0 0 1 24 24 4
            CNSI_ 0 48 4 0 24 1
            CNSI_ 1 0 4 0 24 1
            """);
        Assert.That(d.Frames.Single().HeadCount, Is.EqualTo(2));
        Assert.That(d.Frames.Single().DistinctButtonCount, Is.EqualTo(1));
        Assert.That(d.Tracks.Slides.Length, Is.EqualTo(4));
        Assert.That(d.Diagnostics.Select(x => x.Code), Is.SupersetOf(new[]
            { "multiple_heads", "missing_head", "ambiguous_predecessor", "orphan_chain" }));
        Assert.That(Find(d, new PatternStep(PatternOp.Slide)).Status, Is.EqualTo(EvidenceStatus.Partial));
        Assert.That(Find(d, new PatternStep(PatternOp.Rotate)).Status, Is.EqualTo(EvidenceStatus.NoMatch));
    }

    [Test]
    public void AllOfficialPathsAreDerivedAndWifiBranchesStaySeparate()
    {
        foreach (var shape in Ma2SlideGeometry.AllOfficialShapes)
        {
            var paths = Ma2SlideGeometry.DerivePaths(new(1, 5, shape));
            Assert.That(paths.Count, Is.EqualTo(shape == "SF_" ? 3 : 1));
            Assert.That(paths.All(x => x.Derived && x.NormalizedLength > 0 && x.SensorOrder[0] == "A1"
                && x.SensorOrder[^1] == "A" + x.EndButton), Is.True, shape);
        }
    }

    [Test]
    public void SnapshotPagesNeverSplitChordsOrClaimCancelledScans()
    {
        var d = Keys(Enumerable.Repeat("15", 130).ToArray());
        var page = Ma2Evidence.Page(d.Frames, d.SourceHash, "frames", limit: 64);
        Assert.That(page.Items.All(f => f.HeadCount == 2), Is.True);
        Assert.That(page.Next!.Offset, Is.EqualTo(64));
        Assert.That(Ma2Evidence.Page(d.Frames, "changed", "frames", page.Next).Status, Is.EqualTo(EvidenceStatus.Stale));
        Assert.That(Ma2Evidence.Page(d.Frames, d.SourceHash, "frames", page.Next).Items[0], Is.EqualTo(d.Frames[64]));
        Assert.That(Ma2Matcher.MatchChart(d, new(PatternPreset.Fan), new CancellationToken(true)).Status,
            Is.EqualTo(EvidenceStatus.Partial));
    }

    [Test]
    public void ManifestMismatchAndMissingFilesAreNotSilentlySelected()
    {
        _root = Directory.CreateTempSubdirectory("ma2-offline-").FullName;
        File.WriteAllText(Path.Combine(_root, "manifest.json"), """
            [{"id":1,"charts":[{"diffIdx":0,"file":"test_R.ma2","buddySide":"L"},{"diffIdx":1,"file":"missing.ma2"}]}]
            """);
        var catalog = new Ma2ChartCatalog(_root);
        Assert.That(catalog.Diagnostics.Single().Code, Is.EqualTo("side_mismatch"));
        Assert.That(catalog.LoadDocument(1, 0), Is.Null);
        Assert.That(catalog.LoadDocument(1, 1), Is.Null);
        Assert.That(Directory.GetFiles(_root).Length, Is.EqualTo(1));
    }

    [Test]
    public void SameChartCartesianProductIsBoundedBeforeEvidenceAllocation()
    {
        var doc = Keys(Enumerable.Repeat("1", 498).ToArray());
        var frame = new PatternStep(PatternOp.Frame);
        var join = frame with { Link = PatternLink.SameChart };
        Assert.That(Find(Keys("1", "2"), frame, join, join).Items.Length, Is.EqualTo(8));
        var result = Find(doc, frame, join, join);
        Assert.That(result.Status, Is.EqualTo(EvidenceStatus.Partial));
        Assert.That(result.Items, Is.Empty);
        Assert.That(result.Diagnostics.Any(d => d.Code == "complexity_limit"), Is.True);
        Assert.That(Find(doc, frame, join).Coverage.Complete, Is.False);
        Assert.That(new Ma2PatternPlan(Where: [frame, join, join, join]).Validate(), Does.Contain(Ma2PatternPlan.ComplexityLimit));
    }

    [TestCase("变速圈")]
    [TestCase("非匀速圈")]
    [TestCase("加速圈")]
    [TestCase("减速圈")]
    public void UniformRotationCannotServeAsSpeedChange(string selector)
    {
        var doc = Ma2Document.Parse(string.Join("\n", Enumerable.Range(0, 13)
            .Select(i => $"TAP {8 + i / 8} {i % 8 * 48} {i % 8}")));
        Assert.That(Ma2Matcher.MatchChart(doc, new(PatternPreset.SpinFamily)).Items.Single().Transitions, Is.Empty);
        Assert.That(MaiMaiChartGuideCompiler.ResolveRange(doc, selector).Status, Is.EqualTo(EvidenceStatus.NoMatch));
        var selection = Ma2ToMaiPlayAdapter.SelectPassage(Ma2ToMaiPlayAdapter.FromDocument(doc), selector);
        Assert.That(selection.Notes, Is.Empty);
        Assert.That(selection.MatchedRule, Is.EqualTo("no_match"));
    }

    [TestCase(false)]
    [TestCase(true)]
    public void DuplicateSlidesAndStarsRetainTheirSourceIdentity(bool duplicateHead)
    {
        var doc = Ma2Document.Parse("STR 0 0 0\n" + (duplicateHead ? "BRSTR 0 0 0\n" : "") +
            "SSL 0 0 0 96 48 4\nSSL 0 0 0 96 48 4\nTAP 0 192 1\nTAP 0 192 1");
        var chart = Ma2ToMaiPlayAdapter.FromDocument(doc);
        var slides = chart.Notes.Where(n => n.Kind == "slide").ToArray();
        Assert.That(slides.Select(n => n.EventId), Is.EqualTo(doc.Events.Where(e => e.Kind == Ma2EventKind.Slide).Select(e => e.EventId)));
        Assert.That(chart.Notes.SelectMany(n => n.EventIds).Distinct(), Is.EquivalentTo(doc.Events.Select(e => e.EventId)));
        Assert.That(slides.All(n => n.HeadId == (duplicateHead ? (int?)null : 0)), Is.True);
        var selection = MaiMaiChartGuideCompiler.SelectRange(chart, new(0, doc.LastTick, "all"));
        var solved = new Ma2SolvedPassage(chart, selection, chart.Notes.Select(n => new Ma2SolvedNote(n, "R", "L", false)).ToList(),
            Ma2ConfidenceTier.Verified240Hz, "", [], 0, chart.Notes.Count, chart.Notes.Count, 0);
        var compiled = MaiMaiChartGuideCompiler.CompileFromSolved(solved, new());
        Assert.That(compiled.State.Notes.Select(n => n.EventId), Is.EqualTo(chart.Notes.Select(n => n.EventId)));
        Assert.That(compiled.Spec.Panels.SelectMany(p => p.Slides).Select(s => s.EventIds.Last()),
            Is.EquivalentTo(slides.Select(n => n.EventId)));
        var simai = string.Join("", Ma2ChartParser.RenderSimaiRange(chart.RawChart, 0, 0).Lines);
        Assert.That(simai.Count(c => c == '$'), Is.EqualTo(duplicateHead ? 2 : 0));
    }

    [TestCase(true)]
    [TestCase(false)]
    public void StarAndBodyGapsStayIndependentThroughOverrideAndReset(bool headGap)
    {
        var chart = Ma2ToMaiPlayAdapter.ParseMa2("STR 0 0 0\nSI_ 0 0 0 96 24 4");
        var selection = MaiMaiChartGuideCompiler.SelectRange(chart, new(0, 120, "all"));
        var solved = new Ma2SolvedPassage(chart, selection,
            [new(chart.Notes.Single(), headGap ? "R" : "", headGap ? "" : "L", true)],
            Ma2ConfidenceTier.PartialWithGaps, "", [], 1, 0, 1, 0);
        var original = MaiMaiChartGuideCompiler.CompileFromSolved(solved, new());
        var rendered = original.Spec.Panels.Single().Slides.Single();
        Assert.That(rendered.HeadHand, Is.EqualTo(headGap ? "N" : "L"));
        Assert.That(rendered.Hand, Is.EqualTo(headGap ? "R" : "N"));
        var (html, _) = MaiMaiChartGuideRenderer.Render(original.Spec, null);
        Assert.That(html, Does.Contain(headGap ? "data-star-hand=\"N\"" : "data-star-hand=\"L\""));
        var edit = MaiMaiChartGuideCompiler.Refine(original.State, new()
        {
            HandOverrides = new System.Collections.Generic.Dictionary<string, string> { ["#1"] = "L" }
        });
        Assert.That(edit.State.Basis, Is.EqualTo("manual"));
        var restored = MaiMaiChartGuideCompiler.Refine(edit.State, new() { ResetOverrides = true });
        foreach (var item in new[] { original, edit, restored })
        {
            Assert.That(item.State.GapIds, Is.EqualTo(new[] { headGap ? 0 : 1 }));
            Assert.That(item.GapCount, Is.EqualTo(1));
            Assert.That((int?)MaiMaiDx.MaiMaiChartGuideTool.Verification(item.State)["solvedNotes"], Is.Zero);
        }
        Assert.That(restored.State.Notes.Single(), Is.EqualTo(original.State.Notes.Single()));
    }
}
