using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Marisa.Plugin.Shared.MaiMaiDx;
using NUnit.Framework;

namespace Marisa.Plugin.Test;

public class Ma2IncidentTest
{
    [TestCase(592, 3)]
    [TestCase(799, 4)]
    [TestCase(11820, 3)]
    [TestCase(11781, 3)]
    [TestCase(11142, 3)]
    [TestCase(11663, 4)]
    [Category("Ma2Offline")]
    public void OfflineGold(int song, int diff) =>
        Verify(song, Ma2Document.Parse(Snapshot(song), new(song, diff, BuddySide.Solo, $"charts/{song}/{song}_{diff:D2}.ma2")));

    [TestCase(592, 3)]
    [TestCase(799, 4)]
    [TestCase(11820, 3)]
    [TestCase(11781, 3)]
    [TestCase(11142, 3)]
    [TestCase(11663, 4)]
    [Category("Ma2Corpus")]
    public void CorpusGold(int song, int diff)
    {
        var doc = Corpus().LoadDocument(song, diff);
        Assert.That(doc, Is.Not.Null);
        if (song == 592)
        {
            var breaks = Ma2Matcher.MatchChart(doc!, new(PatternPreset.TrueBreak));
            Assert.That((breaks.MatchedGroups, breaks.MatchedNotes, breaks.Coverage.Total), Is.EqualTo((9, 12, 12)));
            Assert.That(breaks.MatchedNotes, Is.EqualTo(Ma2ChartCatalog.ProjectScore(doc!).TrueBreakCount));
            Assert.That(doc!.SourceHash, Is.EqualTo("b3d115dfed169fe6b030c97eb62ac4e8c2704be3c3dd6ee42f423b5cf50415e9"));
        }
        Verify(song, doc!);
    }

    [Test, Category("Ma2Corpus")]
    public void UniformSpinAndUnlinkedMetadataAreNotGuessed()
    {
        var snapshot = Corpus().Capture();
        var doc = snapshot.LoadDocument(42, 2)!;
        var spin = Ma2Matcher.MatchChart(doc, new(PatternPreset.SpinFamily)).Items.Single();
        Assert.That((spin.StartTick, spin.EndTick), Is.EqualTo((8L * 384, 9L * 384 + 192)));
        foreach (var selector in new[] { "变速圈", "非匀速圈", "加速圈", "减速圈" })
            Assert.That(MaiMaiChartGuideCompiler.ResolveRange(doc, selector).Status, Is.EqualTo(EvidenceStatus.NoMatch));
        var key = snapshot.LoadDocument(592, 1)!.Key;
        var song = snapshot.SongsById[592];
        var chart = snapshot.Charts[key];
        var linked = Ma2IndexMetadata.Resolve(key, song, chart, new(song.Title, "SD", "", [0, 8.3]));
        Assert.That((linked.Ds, linked.ManifestDs, linked.DsSource), Is.EqualTo((8.3, 9d, "cn")));
        var fallback = Ma2IndexMetadata.Resolve(key, song, chart, null);
        Assert.That((fallback.Ds, fallback.DsSource, fallback.ChartType), Is.EqualTo((9d, "manifest", "unknown")));
    }

    [TestCase(825, 4, 1177, 1178)]
    [TestCase(100446, 0, 742, 753)]
    [Category("Ma2Corpus")]
    public void DuplicateBranchesKeepAllSourceLines(int id, int diff, int first, int last)
    {
        var doc = Corpus().LoadDocument(id, diff)!;
        var events = doc.Events.Where(e => e.SourceLine >= first && e.SourceLine <= last).ToArray();
        var chart = Ma2ToMaiPlayAdapter.FromDocument(doc);
        var notes = chart.Notes.Where(n => n.AbsTick == events[0].AbsTick).ToArray();
        var ids = notes.SelectMany(n => n.EventIds).ToHashSet();
        Assert.That(events.All(e => ids.Contains(e.EventId)), Is.True);
        Assert.That(notes.Select(n => n.EventId).Distinct().Count(), Is.EqualTo(notes.Length));
        Assert.That(events.Length, Is.EqualTo(last - first + 1));
        if (id == 100446)
        {
            var simai = Ma2ChartParser.RenderSimaiRange(chart.RawChart, 82, 82, startTick: 82 * 384, endTick: 82 * 384);
            Assert.That(string.Join("", simai.Lines).Split("3$").Length, Is.EqualTo(3));
        }
    }

    private static Ma2ChartCatalog Corpus()
    {
        var root = TestContext.Parameters["ChartRoot"] ?? @"E:\Tools\maimai-charts";
        if (!File.Exists(Path.Combine(root, "manifest.json"))) Assert.Ignore("MA2 corpus missing");
        return new(root);
    }

    private static void Verify(int song, Ma2Document doc)
    {
        Assert.That(doc.Diagnostics.Where(x => x.Affects.HasFlag(Ma2Domain.Heads)), Is.Empty);
        switch (song)
        {
            case 592: Sakura(doc); break;
            case 799:
                var spin = Preset(doc, PatternPreset.SpinFamily).Single(x => x.StartTick == T(80, 288));
                Assert.That(spin.Geometry[0].Direction, Is.EqualTo(-1));
                Assert.That(spin.Geometry[0].StepCount, Is.EqualTo(48));
                Assert.That(spin.Rhythm.Select(r => (r.DeltaTicks, r.StepCount)), Is.EqualTo(new[]
                    { (48L, 6), (32L, 6), (24L, 8), (16L, 12), (12L, 16) }));
                Assert.That(spin.Transitions.Select(t => t.PivotTick), Is.EqualTo(new[] { T(81, 192), T(82), T(82, 192), T(83) }));
                Assert.That(spin.Transitions.All(t => t.OnBeat && t.SpeedRatio > 1), Is.True);
                var star = doc.Tracks.Segments.Single(s => s.WrittenTick == T(83, 192));
                Assert.That(doc.Events[star.HeadId!.Value].IsBreak, Is.True);
                Assert.That(star.WaitTicks, Is.EqualTo(3072));
                Assert.That(star.WaitMs, Is.EqualTo(7470.82).Within(.01));
                Assert.That(star.ShootMs, Is.EqualTo(116.73).Within(.01));
                Assert.That(doc.Tracks.Intervals.At(star.LaunchTick - 1).Any(x => x.EventId == star.EventId), Is.True);
                var guide = Ma2ToMaiPlayAdapter.FromDocument(doc);
                var launch = doc.Clock.TickToMs(star.LaunchTick);
                var slice = Ma2ToMaiPlayAdapter.BuildMaiPlaySlice(guide, new(launch, launch + 100, 0, 0, "", "", "", []));
                Assert.That(slice.OriginChartMs, Is.LessThanOrEqualTo(doc.Clock.TickToMs(star.WrittenTick) + .01));
                Assert.That(slice.NoteIdMap.Values.Any(v => v.IsSlideBody && guide.Notes[v.ParsedNoteIndex].AbsTick == star.WrittenTick), Is.True);
                break;
            case 11820:
                var paths = doc.Tracks.Slides.Where(t => t.Root.WrittenTick == T(2)).ToArray();
                Assert.That(paths.Length, Is.EqualTo(2));
                Assert.That(paths.Select(t => t.Root.HeadId).Distinct().Count(), Is.EqualTo(1));
                var bx = doc.Events[paths[0].Root.HeadId!.Value];
                Assert.That(bx.IsBreak && bx.IsEx, Is.True);
                Assert.That(paths.All(t => t.Root.IsBreak && t.ChainDepth == 2 && t.Segments.Skip(1).All(x => x.IsChain)), Is.True);
                Assert.That(paths.Select(t => t.Root.StartButton + string.Concat(t.Segments.Select(s => s.EndButton))),
                    Is.EquivalentTo(new[] { "1425", "1685" }));
                var fork = Ma2Matcher.MatchChart(doc, new(Where: [new(PatternOp.Slide,
                    Flags: [PatternFlag.BodyBreak, PatternFlag.Branch], Tests:
                    [new(NumericField.Branches, Comparison.Ge, 2), new(NumericField.ChainDepth, Comparison.Ge, 1)])]));
                Assert.That(fork.Items.Where(x => x.StartTick == T(2)).Select(x => x.SlideTracks.Single().Root.EventId),
                    Is.EquivalentTo(paths.Select(t => t.Root.EventId)));
                var fan = Preset(doc, PatternPreset.Fan).Single(e => e.StartTick == T(2));
                Assert.That(fan.Rhythm.Single().StepCount, Is.EqualTo(4));
                Assert.That(fan.Rhythm.Single().MinMs, Is.EqualTo(31.25).Within(.001));
                Assert.That(doc.Clock.BpmAt(T(39)), Is.EqualTo(180));
                Assert.That(doc.Clock.Position(T(39, 288)).Beat, Is.EqualTo(1));
                Assert.That(doc.Clock.EffectiveMeters.Select(m => m.Value.Numerator), Is.EqualTo(new[] { 4, 3, 4 }));
                Assert.That(Preset(doc, PatternPreset.Wifi).Any(e => e.StartTick == T(39, 192) && e.Geometry[0].Width == 2), Is.True);
                break;
            case 11781:
                Assert.That(doc.Clock.RawBpms.Length, Is.EqualTo(56));
                Assert.That(doc.Clock.BpmChanges.Length, Is.EqualTo(55));
                Assert.That(doc.Clock.EffectiveMeters.Select(m => m.Value.Numerator), Is.EqualTo(new[] { 4, 3, 4, 2, 4 }));
                Assert.That(doc.Clock.BpmAt(T(42, 288)), Is.EqualTo(131.5m));
                Assert.That(doc.Clock.Position(T(10, 96)).Measure, Is.Not.EqualTo(10));
                Assert.That(doc.Clock.SpanMs(T(2), 48), Is.EqualTo(291.26).Within(.01));
                Assert.That(doc.Clock.SpanMs(T(2, 48), 48), Is.EqualTo(222.22).Within(.01));
                Assert.That(Preset(doc, PatternPreset.Stream).SelectMany(x => x.Transitions)
                    .Any(x => x.PivotTick == T(2, 48) && x.Cause == ChangeCause.Bpm), Is.True);
                VerifyPages(doc);
                break;
            case 11142:
                CheckSequence(doc, T(25, 216), 6, 37.5, "8", "E1", "B1", "B2");
                CheckSequence(doc, T(26, 288), 16, 100, "1", "7", "2", "6", "3", "5");
                CheckSequence(doc, T(50, 288), 4, 25, "3", "E4", "B4");
                var inward = Ma2Matcher.MatchChart(doc, new(Where: [new(PatternOp.TouchRun, Channel: PatternChannel.All,
                    Flags: [PatternFlag.Inward], Divs: [96], MinSteps: 2, Tests: [new(NumericField.Bpm, Comparison.Le, 110)])]));
                Assert.That(inward.Items.Select(x => x.StartTick), Does.Contain(T(50, 288)));
                Assert.That(inward.Items.Select(x => x.StartTick), Does.Not.Contain(T(50, 352)));
                Assert.That(doc.Timeline.Heads.Where(x => x.AbsTick >= T(50, 352) && x.AbsTick < T(51)).Select(doc.KeyName),
                    Is.EqualTo(new[] { "2", "E3" }));
                var hold = doc.Tracks.Intervals.At(T(51)).Single(x => x.Kind == IntervalKind.TouchHoldInterval);
                Assert.That(doc.KeyName(doc.Events[hold.EventId]), Is.EqualTo("C"));
                Assert.That(doc.Clock.SpanMs(hold.StartTick, hold.EndTick - hold.StartTick), Is.EqualTo(600).Within(.001));
                break;
            case 11663:
                var tick = T(3, 288);
                var slide = doc.Tracks.Segments.Single(x => x.WrittenTick == tick);
                Assert.That(slide.Shape, Is.EqualTo("SCL"));
                Assert.That(doc.Clock.EffectiveBpms.Take(6).Select(x => x.Value),
                    Is.EqualTo(new[] { 88.8m, 78.8m, 88.8m, 78.8m, 68.8m, 88.8m }));
                Assert.That(slide.WaitMs, Is.EqualTo(872.09).Within(.01));
                Assert.That(slide.ShootMs, Is.EqualTo(168.92).Within(.01));
                Assert.That(Preset(doc, PatternPreset.Slide16_1).Any(x => x.StartTick == tick), Is.True);
                Assert.That(Preset(doc, PatternPreset.FastSlide).Any(x => x.StartTick == tick), Is.False);
                CheckSequence(doc, T(4), 6, 42.23, "1", "2", "3", "4");
                var scr = doc.Tracks.Slides.Single(x => x.Root.WrittenTick == T(5, 96));
                Assert.That(doc.Tracks.DuringWait(scr.Root).Select(x => x.Head.Button), Is.EqualTo(new[] { 5, 4, 3 }));
                Assert.That((scr.Segments[1].Shape, scr.Segments[1].WrittenTick), Is.EqualTo(("SCL", T(5, 288))));
                var chains = Ma2Matcher.MatchChart(doc, new(Where: [new(PatternOp.Slide, Shape: "SCL", Flags: [PatternFlag.Chain])]));
                Assert.That(chains.Items.Single(x => x.StartTick == T(5, 288)).SlideTracks.Single().Root.PredecessorId,
                    Is.EqualTo(scr.Root.EventId));
                break;
        }
    }

    private static void CheckSequence(Ma2Document doc, long start, int dt, double ms, params string[] groups)
    {
        var match = Ma2Matcher.MatchChart(doc, new(Where: [new(PatternOp.Sequence, Groups: groups)]))
            .Items.Single(x => x.StartTick == start);
        var run = match.Rhythm.Single();
        Assert.That(run.DeltaTicks, Is.EqualTo(dt));
        Assert.That(run.MinMs, Is.EqualTo(ms).Within(.01));
    }

    private static long T(int bar, int tick = 0) => bar * 384L + tick;
    private static IEnumerable<PatternEvidence> Preset(Ma2Document d, PatternPreset preset) =>
        Ma2Matcher.MatchChart(d, new(preset)).Items;

    private static void Sakura(Ma2Document d)
    {
        Assert.That(d.Key.RelativeFile, Is.EqualTo("charts/592/592_03.ma2"));
        Assert.That(d.Clock.EffectiveBpms.Single().Value, Is.EqualTo(175));
        Assert.That(d.Clock.EffectiveMeters.Single().Value, Is.EqualTo(new MeterSignature(4, 4)));
        Assert.That(d.Frames.Length, Is.EqualTo(498));
        Assert.That(d.Frames[0].AbsTick, Is.EqualTo(384));
        Assert.That(d.Timeline.Edges.Length, Is.EqualTo(497));
        Assert.That(d.Frames.Count(x => x.DistinctButtonCount == 1), Is.EqualTo(371));
        Assert.That(d.Frames.Count(x => x.DistinctButtonCount == 2), Is.EqualTo(127));
        var expected = DeltaVector.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)
            .Select(x => x.Split('x')).SelectMany(a => Enumerable.Repeat(long.Parse(a[0]), a.Length == 1 ? 1 : int.Parse(a[1])));
        Assert.That(d.Timeline.Edges.Select(x => x.DeltaTicks), Is.EqualTo(expected));
        Assert.That(Preset(d, PatternPreset.Sweep).Count(), Is.EqualTo(18));
        var result = Ma2Matcher.MatchChart(d, new(PatternPreset.SpinFamily));
        Assert.That(result.Coverage.Complete, Is.True);
        Assert.That(result.Sweeps.Length, Is.EqualTo(18));
        Assert.That((result.Coverage.Groups, result.Coverage.Total), Is.EqualTo((498, 4)));
        var hits = result.Items;
        Assert.That(hits.Select(h => h.StartTick), Is.EqualTo(new[] { T(16), T(50), T(66), T(82, 288) }));
        Assert.That(hits.Select(h => h.EndTick), Is.EqualTo(new[] { T(17), T(51), T(67), T(83) }));
        Assert.That(hits.Select(h => h.Geometry[0].Direction), Is.EqualTo(new[] { 1, -1, 1, 1 }));
        Assert.That(hits.Select(h => h.Geometry[0].StepCount), Is.EqualTo(new[] { 16, 16, 24, 5 }));
        for (var i = 0; i < 3; i++)
        {
            var hit = hits[i];
            Assert.That(hit.Geometry[0].EndTick, Is.EqualTo(hit.StartTick + (i == 2 ? 288 : 192)));
            Assert.That(hit.Rhythm.Select(x => (x.DeltaTicks, x.StepCount)),
                Is.EqualTo(new[] { (12L, i == 2 ? 24 : 16), (24L, 4) }));
            Assert.That(hit.Join!.GapTicks, Is.EqualTo(i == 2 ? 0 : 96));
            Assert.That(hit.Join.Kind, Is.EqualTo(i == 2 ? JoinKind.Shared : JoinKind.Separated));
            Assert.That(hit.Entry!.TrillTail, Is.EqualTo(i != 2));
            Assert.That(hit.Entry.Edge.DeltaTicks, Is.EqualTo(24));
            Assert.That(hit.Geometry[1].Width, Is.EqualTo(2));
            Assert.That(hit.Geometry[1].StartTick, Is.EqualTo(hit.StartTick + 288));
            if (i < 2) Assert.That(hit.Transitions, Is.Empty);
        }
        var s3 = hits[2];
        Assert.That(s3.Join!.Landing, Is.EqualTo(Landing.Expand));
        Assert.That(s3.Geometry.SelectMany(g => g.FrameIndices).Distinct().Count(), Is.EqualTo(29));
        Assert.That(s3.Rhythm.Sum(r => r.StepCount), Is.EqualTo(28));
        Assert.That(s3.Transitions.Single().PivotTick, Is.EqualTo(T(66, 288)));
        Assert.That(s3.Transitions.Single().SpeedRatio, Is.EqualTo(.5).Within(1e-7));
        Assert.That(s3.Source(d).Select(e => e.SourceLine), Does.Contain(632));
        Assert.That(s3.Source(d).Select(e => e.SourceLine), Does.Contain(641));
        Assert.That(s3.Source(d).Select(e => e.SourceLine), Does.Contain(642));
        Assert.That(s3.SlideTracks.Single().Root.Shape, Is.EqualTo("SUL"));
        Assert.That(s3.Occupancy.Any(x => x.Kind == IntervalKind.HoldInterval && x.EndTick == T(67) + 576), Is.True);
        var firstPage = Ma2Evidence.Page(s3.Rhythm, d.SourceHash, s3.EvidenceId, limit: 1);
        var secondPage = Ma2Evidence.Page(s3.Rhythm, d.SourceHash, s3.EvidenceId, firstPage.Next);
        Assert.That(firstPage.Items.Single().StepCount, Is.EqualTo(secondPage.Items.Single().FirstEdge));
        Assert.That(s3.Edges[23].ToFrame, Is.EqualTo(s3.Edges[24].FromFrame));
        var s4 = hits[3];
        Assert.That(s4.Join, Is.Null);
        Assert.That(s4.Rhythm.Select(r => (r.DeltaTicks, r.StepCount)), Is.EqualTo(new[] { (24L, 2), (16L, 3) }));
        Assert.That(s4.Transitions.Single().PivotTick, Is.EqualTo(T(82, 336)));
        Assert.That(s4.Transitions.Single().SpeedRatio, Is.EqualTo(1.5).Within(1e-7));
        Assert.That(s4.Geometry.Single().FrameIndices.Select(i => d.Frames[i].ButtonMask),
            Is.EqualTo(new[] { 17, 34, 68, 136, 17, 34 }));
        Assert.That(Labels(T(17)), Is.EqualTo("2b+6b"));
        Assert.That(Labels(T(51)), Is.EqualTo("3h+7h"));
        Assert.That(Labels(T(66, 288)), Is.EqualTo("1b+5b"));
        Assert.That(Labels(T(67)), Is.EqualTo("1☆+5h"));
        Assert.That(Labels(T(82, 336)), Is.EqualTo("3+7"));
        Assert.That(Labels(T(83)), Is.EqualTo("2b+6b"));
        Assert.That(Ma2Matcher.MatchChart(d, Strict).Items.Single().StartTick, Is.EqualTo(T(66, 192)));
        var guide = Ma2ToMaiPlayAdapter.FromDocument(d);
        var selected = Ma2ToMaiPlayAdapter.SelectPassage(guide, "变速圈");
        Assert.That(selected.MatchedRule, Is.EqualTo($"evidence:{s3.EvidenceId}"));
        Assert.That(selected.Notes.Select(n => n.AbsTick).Distinct().Count(), Is.EqualTo(29));
        Assert.That(Ma2ToMaiPlayAdapter.SelectPassage(guide, "加速圈").Notes, Is.Empty);
        Assert.That(Ma2ChartParser.FindPatternBars(guide.RawChart, Ma2ChartParser.ExtractFeatures(592, 3,
            d.Key.RelativeFile, false, guide.RawChart), "变速圈"), Is.EqualTo(new[] { 16, 50, 66, 82 }));
        var sweep = Ma2Matcher.MatchChart(d, new(Where: [new(PatternOp.Rotate, Width: 2, Divs: [16, 24],
            Speed: SpeedMode.Up, MinSteps: 4)])).Items.Single();
        Assert.That(sweep.StartTick, Is.EqualTo(s4.StartTick));

        string Labels(long tick) => string.Join("+", d.Timeline.Heads.Where(e => e.AbsTick == tick).Select(e =>
            e.Button + (e.IsBreak ? "b" : e.Kind == Ma2EventKind.Hold ? "h" : e.Kind == Ma2EventKind.Star ? "☆" : "")));
    }

    internal static Ma2PatternPlan Strict => new(Where:
    [
        new(PatternOp.Rotate, Width: 1, Landing: Landing.Expand, Divs: [32], Reps: [8]),
        new(PatternOp.Rotate, Link: PatternLink.Shared, Dir: PatternDir.Same, Width: 2, Divs: [16], Reps: [4])
    ]);

    [TestCase("positive", true)]
    [TestCase("single", false)]
    [TestCase("even", false)]
    [TestCase("broken", false)]
    [TestCase("gap", false)]
    [TestCase("reverse", false)]
    [Category("Ma2Offline")]
    public void StrictSharedPivotControls(string variant, bool expected)
    {
        var lines = Enumerable.Range(0, 24).Select(i => $"TAP 0 {12 * i} {i % 8}").ToList();
        for (var i = 0; i <= 4; i++)
        {
            var tick = 288 + (variant == "gap" ? 96 : 0) + i * (variant == "even" ? 12 : 24);
            var key = variant == "reverse" ? (8 - i) % 8 : i;
            lines.Add($"TAP {tick / 384} {tick % 384} {key}");
            if (variant != "single")
                lines.Add($"TAP {tick / 384} {tick % 384} {(variant == "broken" && i == 2 ? 5 : (key + 4) % 8)}");
        }
        var hit = Ma2Matcher.MatchChart(Ma2Document.Parse(string.Join("\n", lines)), Strict);
        Assert.That(hit.Status, Is.EqualTo(expected ? EvidenceStatus.Ok : EvidenceStatus.NoMatch));
    }

    [Test, Category("Ma2Corpus")]
    public void CorpusBoundaries()
    {
        var cat = Corpus();
        var pairs = cat.ChartKeys.Where(k => k.Side != BuddySide.Solo).GroupBy(k => (k.SongId, k.DiffIdx)).ToList();
        Assert.That(pairs.Count, Is.EqualTo(25));
        Assert.That(cat.Diagnostics, Is.Empty);
        foreach (var pair in pairs)
        {
            Assert.That(pair.Select(k => k.Side), Is.EquivalentTo(new[] { BuddySide.Left, BuddySide.Right }));
            foreach (var key in pair)
            {
                var doc = cat.LoadDocument(key)!;
                Assert.That(doc.Key, Is.EqualTo(key));
                Assert.That(Preset(doc, PatternPreset.Peak).Single().Chart, Is.EqualTo(key));
            }
        }
        Assert.That(cat.LoadDocument(110281, 0), Is.Null);
        Assert.That(cat.ResolveChart(110281, 0, null, out _), Is.EqualTo(EvidenceStatus.Ambiguous));
        Assert.That(cat.LoadDocument(110281, 0, BuddySide.Left)!.SourceHash,
            Is.Not.EqualTo(cat.LoadDocument(110281, 0, BuddySide.Right)!.SourceHash));
        var stars = cat.LoadDocument(100446, 0)!;
        Assert.That(stars.Timeline.Heads.Where(e => e.Kind == Ma2EventKind.Star).GroupBy(e => (e.AbsTick, e.Button))
            .Count(g => g.Count() > 1), Is.GreaterThanOrEqualTo(2));
        Assert.That(cat.LoadDocument(100772, 0)!.Diagnostics.Any(d => d.Code == "missing_version"), Is.True);
        for (var i = 0; i <= 2; i++)
        {
            var duplicate = cat.LoadDocument(556, i)!.Clock;
            Assert.That(duplicate.EffectiveBpms.Single(p => p.AbsTick == T(9, 192)).SourceLines.Length, Is.EqualTo(2));
            Assert.That(duplicate.RawBpms.Length, Is.EqualTo(duplicate.EffectiveBpms.Length + 1));
        }
        var many = cat.LoadDocument(425, 0)!;
        Assert.That(many.Clock.RawBpms.Length, Is.EqualTo(470));
        VerifyPages(many);
        double ms = 0;
        var previous = many.Clock.EffectiveBpms[0];
        foreach (var p in many.Clock.EffectiveBpms)
        {
            ms += (double)(240000m * (p.AbsTick - previous.AbsTick) / previous.Value / 384);
            Assert.That(many.Clock.TickToMs(p.AbsTick), Is.EqualTo(ms).Within(.0001));
            previous = p;
        }
        VerifyJoin(458, 3, T(5), 1, 24, 48);
        VerifyJoin(100220, 0, T(42, 192), -1, 12, 32);
        VerifyJoin(100220, 0, T(46, 192), 1, 12, 32);

        void VerifyJoin(int id, int diff, long tick, int dir, int before, int after)
        {
            var hit = Preset(cat.LoadDocument(id, diff)!, PatternPreset.SpinFamily)
                .Single(e => e.Join?.Kind == JoinKind.Shared && e.Geometry[0].EndTick == tick);
            Assert.That(hit.Geometry[0].Direction, Is.EqualTo(dir));
            Assert.That(hit.Transitions.Any(t => t.PivotTick == tick && t.FromDt == before && t.ToDt == after), Is.True);
        }
    }

    private static void VerifyPages(Ma2Document doc)
    {
        var seen = new List<int>();
        EvidenceCursor? cursor = null;
        do
        {
            var page = Ma2Evidence.Page(doc.Clock.RawBpms, doc.SourceHash, "clock", cursor);
            seen.AddRange(page.Items.SelectMany(x => x.SourceLines));
            cursor = page.Next;
        } while (cursor != null);
        Assert.That(seen, Is.EqualTo(doc.Clock.RawBpms.SelectMany(x => x.SourceLines)));
    }

    [Test, Category("Ma2Corpus")]
    public void FullPhysicalInventoryAndStrictMatches()
    {
        var cat = Corpus();
        Assert.That(cat.ChartKeys.Count, Is.EqualTo(7445));
        int heads = 0, touches = 0, frames = 0, buttons = 0, segments = 0, bpm = 0, met = 0;
        var matches = new List<(long, int, long)>();
        var strict = Strict;
        foreach (var key in cat.ChartKeys)
        {
            var d = cat.LoadDocument(key) ?? throw new AssertionException(key.RelativeFile);
            var problems = d.Diagnostics.Where(x => x.Code is "unknown_opcode" or "invalid_record").ToArray();
            Assert.That(problems, Is.Empty, key.RelativeFile);
            heads += d.Timeline.Heads.Length;
            touches += d.Touches.Length;
            frames += d.Frames.Length;
            buttons += d.Frames.Count(f => f.ButtonMask != 0);
            segments += d.Tracks.Slides.Sum(x => x.Segments.Length);
            bpm += d.Clock.RawBpms.Length;
            met += d.Clock.RawMeters.Length;
            var result = Ma2Matcher.MatchChart(d, strict);
            Assert.That(result.Coverage.Complete, Is.True, key.RelativeFile);
            matches.AddRange(result.Items.Select(x => (key.SongId, key.DiffIdx, x.Geometry[0].EndTick)));
        }
        Assert.That((heads, touches, frames, buttons, segments, bpm, met),
            Is.EqualTo((3035894, 148938, 2330492, 2229219, 309192, 16791, 12705)));
        Assert.That(matches, Is.EqualTo(new[] { (592L, 3, T(66, 288)) }));
    }

    private const string DeltaVector = """
        576 144 816 576 144 816 48x4 24x2 48x7 24x2 48x3 24x2 48x3 24x2 48x3 24x2 48x3 24x2 48x19 24x16
        12x16 96 24x4 48 96 48 96 48 96 48 96 48 24x4 144 48x4 96 24x4 96 48 96
        24x2 96 48x4 24x4 96 24x4 48x3 144 24x4 96 24x8 96 48x3 24x2 96 48x5 192 96x2 144 48x4
        96 24x4 96 48 96 24x2 96 48x4 24x4 96 24x4 48x3 144 24x4 96 24x8 96 48x3 24x2 96
        48x5 16x3 288 24x4 336 384x3 24x2 336 384x2 432 48x3 96x3 48x6 288 48x2 192 240 48x16 24x16 12x16
        96 24x4 144 96 48x2 96 24x12 96 48x2 24x2 48x3 96 24x14 96 48 24x2 48x3 144 48 96x2
        192 96x3 48x4 24x6 48x3 24x2 48 24x2 48x5 24x2 48 24x2 48x2 240 48x2 96 24x14 96 48 24x2
        48x3 144 48 96x2 192 24x10 12x24 24x4 336 384x3 24x2 336 384x2 432 336 384 24x2 336 384 24x2
        336 384x2 336 24x2 16x3
        """;

    // Offline MA2 records, annotated with one-based source ranges.
    internal static string Snapshot(int id) => id switch
    {
        // 592_03.ma2 [(1, 720)]
        592 => """
            VERSION	0.00.00	1.03.00
            FES_MODE	0
            BPM_DEF	175.000	175.000	175.000	175.000
            MET_DEF	4	4
            RESOLUTION	384
            CLK_DEF	384
            COMPATIBLE_CODE	MA2

            BPM	0	0	175.000
            MET	0	0	4	4

            STR	1	0	2
            SCL	1	0	2	96	288	6
            HLD	1	0	5	384
            TAP	2	192	0
            TAP	2	192	1
            STR	2	336	3
            SCR	2	336	3	96	528	2
            HLD	2	336	5	624
            HLD	5	0	2	384
            STR	5	0	5
            SCR	5	0	5	96	288	1
            TAP	6	192	6
            TAP	6	192	7
            HLD	6	336	2	624
            STR	6	336	4
            SCL	6	336	4	96	528	5
            TAP	9	0	0
            TAP	9	48	1
            TAP	9	96	2
            TAP	9	144	2
            TAP	9	192	4
            TAP	9	216	3
            TAP	9	240	4
            TAP	9	288	6
            TAP	9	288	7
            TAP	9	336	1
            TAP	10	0	7
            TAP	10	48	6
            TAP	10	96	5
            TAP	10	144	5
            TAP	10	192	3
            TAP	10	216	4
            TAP	10	240	3
            TAP	10	288	0
            TAP	10	288	1
            TAP	10	336	6
            TAP	11	0	2
            TAP	11	24	3
            TAP	11	48	2
            TAP	11	96	0
            TAP	11	96	1
            TAP	11	144	6
            TAP	11	192	5
            TAP	11	216	4
            TAP	11	240	5
            TAP	11	288	6
            TAP	11	288	7
            TAP	11	336	1
            TAP	12	0	2
            TAP	12	24	3
            TAP	12	48	2
            TAP	12	96	0
            TAP	12	96	1
            TAP	12	144	6
            TAP	12	192	5
            TAP	12	216	4
            TAP	12	240	5
            TAP	12	288	6
            TAP	12	288	7
            TAP	12	336	1
            TAP	13	0	3
            TAP	13	0	7
            TAP	13	48	3
            TAP	13	48	7
            TAP	13	96	2
            TAP	13	96	6
            TAP	13	144	2
            TAP	13	144	6
            TAP	13	192	1
            TAP	13	192	5
            TAP	13	240	1
            TAP	13	240	5
            TAP	13	288	0
            TAP	13	288	4
            TAP	13	336	0
            TAP	13	336	4
            TAP	14	0	1
            TAP	14	0	5
            TAP	14	48	2
            TAP	14	48	6
            TAP	14	96	3
            TAP	14	96	7
            TAP	14	144	0
            TAP	14	144	4
            TAP	14	192	3
            TAP	14	192	7
            TAP	14	240	2
            TAP	14	240	6
            TAP	14	288	1
            TAP	14	288	5
            TAP	14	336	0
            TAP	14	336	4
            TAP	15	0	2
            TAP	15	24	6
            TAP	15	48	0
            TAP	15	72	4
            TAP	15	96	3
            TAP	15	120	7
            TAP	15	144	1
            TAP	15	168	5
            TAP	15	192	2
            TAP	15	216	6
            TAP	15	240	0
            TAP	15	264	4
            TAP	15	288	0
            TAP	15	312	7
            TAP	15	336	0
            TAP	15	360	7
            TAP	16	0	0
            TAP	16	12	1
            TAP	16	24	2
            TAP	16	36	3
            TAP	16	48	4
            TAP	16	60	5
            TAP	16	72	6
            TAP	16	84	7
            TAP	16	96	0
            TAP	16	108	1
            TAP	16	120	2
            TAP	16	132	3
            TAP	16	144	4
            TAP	16	156	5
            TAP	16	168	6
            TAP	16	180	7
            BRK	16	192	0
            TAP	16	288	1
            TAP	16	288	5
            TAP	16	312	2
            TAP	16	312	6
            TAP	16	336	3
            TAP	16	336	7
            TAP	16	360	0
            TAP	16	360	4
            BRK	17	0	1
            BRK	17	0	5
            TAP	17	48	1
            TAP	17	48	5
            TAP	17	144	3
            TAP	17	144	7
            TAP	17	192	3
            TAP	17	192	7
            TAP	17	288	1
            TAP	17	288	5
            TAP	17	336	1
            TAP	17	336	5
            TAP	18	48	2
            TAP	18	48	6
            TAP	18	96	2
            TAP	18	96	6
            TAP	18	192	2
            TAP	18	192	5
            TAP	18	240	7
            TAP	18	264	0
            TAP	18	288	7
            TAP	18	312	0
            HLD	18	336	6	144
            STR	19	96	1
            SI_	19	96	1	96	48	4
            TAP	19	144	0
            TAP	19	144	2
            TAP	19	192	1
            TAP	19	240	6
            HLD	19	288	2	96
            TAP	20	0	4
            TAP	20	24	3
            TAP	20	48	4
            TAP	20	72	3
            STR	20	96	6
            SI_	20	96	6	96	48	2
            TAP	20	192	0
            TAP	20	192	6
            TAP	20	240	0
            TAP	20	336	7
            TAP	20	360	0
            HLD	21	0	6	96
            STR	21	96	1
            SI_	21	96	1	96	48	4
            TAP	21	144	0
            TAP	21	144	2
            TAP	21	192	1
            TAP	21	240	6
            TAP	21	288	0
            TAP	21	312	7
            TAP	21	336	0
            TAP	21	360	7
            HLD	22	0	1	96
            STR	22	96	6
            SI_	22	96	6	96	48	3
            TAP	22	120	7
            TAP	22	144	6
            TAP	22	168	7
            TAP	22	192	6
            TAP	22	240	0
            TAP	22	288	2
            TAP	22	288	3
            TAP	22	336	1
            HLD	22	336	4	144
            STR	23	96	1
            SI_	23	96	1	96	48	4
            TAP	23	120	3
            TAP	23	144	2
            TAP	23	168	4
            TAP	23	192	1
            TAP	23	288	6
            TAP	23	312	4
            TAP	23	336	5
            TAP	23	360	3
            TAP	24	0	4
            TAP	24	24	2
            TAP	24	48	3
            TAP	24	72	1
            STR	24	96	7
            SI_	24	96	7	96	48	3
            TAP	24	192	1
            TAP	24	192	7
            TAP	24	240	1
            TAP	24	288	2
            TAP	24	288	5
            TAP	24	336	0
            TAP	24	360	7
            HLD	25	0	1	96
            STR	25	96	6
            SI_	25	96	6	96	48	3
            TAP	25	144	5
            TAP	25	144	7
            TAP	25	192	6
            TAP	25	240	0
            TAP	25	288	1
            STR	25	336	3
            SI_	25	336	3	96	48	0
            STR	25	336	4
            SI_	25	336	4	96	48	7
            BRK	26	144	6
            STR	26	144	7
            SI_	26	144	7	96	48	2
            STR	26	240	0
            SI_	26	240	0	96	48	5
            BRK	26	240	7
            BRK	26	336	0
            HLD	26	336	1	144
            STR	27	96	6
            SI_	27	96	6	96	48	3
            TAP	27	144	5
            TAP	27	144	7
            TAP	27	192	6
            TAP	27	240	1
            HLD	27	288	5	96
            TAP	28	0	3
            TAP	28	24	4
            TAP	28	48	3
            TAP	28	72	4
            STR	28	96	1
            SI_	28	96	1	96	48	5
            TAP	28	192	1
            TAP	28	192	7
            TAP	28	240	7
            TAP	28	336	0
            TAP	28	360	7
            HLD	29	0	1	96
            STR	29	96	6
            SI_	29	96	6	96	48	3
            TAP	29	144	5
            TAP	29	144	7
            TAP	29	192	6
            TAP	29	240	1
            TAP	29	288	7
            TAP	29	312	0
            TAP	29	336	7
            TAP	29	360	0
            HLD	30	0	6	96
            STR	30	96	1
            SI_	30	96	1	96	48	4
            TAP	30	120	0
            TAP	30	144	1
            TAP	30	168	0
            TAP	30	192	1
            TAP	30	240	7
            TAP	30	288	4
            TAP	30	288	5
            HLD	30	336	3	144
            TAP	30	336	6
            STR	31	96	6
            SI_	31	96	6	96	48	3
            TAP	31	120	4
            TAP	31	144	5
            TAP	31	168	3
            TAP	31	192	6
            TAP	31	288	1
            TAP	31	312	3
            TAP	31	336	2
            TAP	31	360	4
            TAP	32	0	3
            TAP	32	24	5
            TAP	32	48	4
            TAP	32	72	6
            STR	32	96	0
            SI_	32	96	0	96	48	4
            TAP	32	192	0
            TAP	32	192	6
            TAP	32	240	6
            TAP	32	288	2
            TAP	32	288	5
            TAP	32	336	7
            TAP	32	360	0
            HLD	33	0	6	96
            STR	33	96	1
            SI_	33	96	1	96	48	4
            TAP	33	144	0
            TAP	33	144	2
            TAP	33	192	1
            TAP	33	240	7
            TAP	33	288	6
            TAP	33	336	0
            TAP	33	352	1
            TAP	33	368	2
            STR	34	0	3
            SXL	34	0	3	96	144	1
            TAP	34	288	3
            TAP	34	312	4
            TAP	34	336	5
            TAP	34	360	6
            STR	35	0	7
            SUR	35	0	7	96	192	7
            HLD	35	336	0	240
            HLD	35	336	6	240
            STR	36	336	0
            SUL	36	336	0	96	192	0
            HLD	37	336	1	240
            HLD	37	336	7	240
            TAP	38	336	6
            TAP	38	360	5
            STR	39	0	4
            SUL	39	0	4	96	192	4
            HLD	39	336	3	240
            HLD	39	336	5	240
            STR	40	336	3
            SUR	40	336	3	96	192	3
            HLD	41	336	2	240
            HLD	41	336	4	240
            TAP	43	0	0
            TAP	43	48	1
            TAP	43	96	2
            HLD	43	144	1	96
            HLD	43	240	0	96
            HLD	43	336	7	96
            TAP	44	48	5
            TAP	44	96	6
            TAP	44	144	7
            TAP	44	192	0
            TAP	44	240	7
            TAP	44	288	6
            STR	44	336	5
            SXL	44	336	5	96	144	3
            TAP	45	240	1
            TAP	45	288	0
            HLD	45	336	7	144
            HLD	46	144	1	144
            HLD	46	144	6	144
            TAP	47	0	0
            TAP	47	0	4
            TAP	47	48	0
            TAP	47	48	4
            TAP	47	96	1
            TAP	47	96	5
            TAP	47	144	1
            TAP	47	144	5
            TAP	47	192	2
            TAP	47	192	6
            TAP	47	240	2
            TAP	47	240	6
            TAP	47	288	3
            TAP	47	288	7
            TAP	47	336	3
            TAP	47	336	7
            TAP	48	0	2
            TAP	48	0	6
            TAP	48	48	1
            TAP	48	48	5
            TAP	48	96	0
            TAP	48	96	4
            TAP	48	144	3
            TAP	48	144	7
            TAP	48	192	0
            TAP	48	192	4
            TAP	48	240	1
            TAP	48	240	5
            TAP	48	288	2
            TAP	48	288	6
            TAP	48	336	3
            TAP	48	336	7
            TAP	49	0	5
            TAP	49	24	1
            TAP	49	48	7
            TAP	49	72	3
            TAP	49	96	4
            TAP	49	120	0
            TAP	49	144	6
            TAP	49	168	2
            TAP	49	192	5
            TAP	49	216	1
            TAP	49	240	7
            TAP	49	264	3
            TAP	49	288	7
            TAP	49	312	0
            TAP	49	336	7
            TAP	49	360	0
            TAP	50	0	7
            TAP	50	12	6
            TAP	50	24	5
            TAP	50	36	4
            TAP	50	48	3
            TAP	50	60	2
            TAP	50	72	1
            TAP	50	84	0
            TAP	50	96	7
            TAP	50	108	6
            TAP	50	120	5
            TAP	50	132	4
            TAP	50	144	3
            TAP	50	156	2
            TAP	50	168	1
            TAP	50	180	0
            BRK	50	192	7
            TAP	50	288	2
            TAP	50	288	6
            TAP	50	312	1
            TAP	50	312	5
            TAP	50	336	0
            TAP	50	336	4
            TAP	50	360	3
            TAP	50	360	7
            HLD	51	0	2	96
            HLD	51	0	6	96
            TAP	51	144	0
            TAP	51	144	4
            TAP	51	240	0
            TAP	51	240	4
            TAP	51	288	6
            TAP	51	288	7
            HLD	51	336	1	96
            TAP	52	48	0
            TAP	52	72	1
            TAP	52	96	7
            TAP	52	120	1
            TAP	52	144	6
            TAP	52	168	1
            TAP	52	192	5
            TAP	52	216	1
            TAP	52	240	4
            TAP	52	264	1
            TAP	52	288	3
            TAP	52	312	1
            HLD	52	336	2	96
            TAP	53	48	0
            TAP	53	96	1
            TAP	53	96	6
            TAP	53	144	5
            TAP	53	168	4
            TAP	53	192	5
            TAP	53	240	2
            TAP	53	240	3
            TAP	53	288	0
            TAP	53	288	7
            HLD	53	336	6	96
            TAP	54	48	7
            TAP	54	72	6
            TAP	54	96	0
            TAP	54	120	6
            TAP	54	144	1
            TAP	54	168	6
            TAP	54	192	2
            TAP	54	216	6
            TAP	54	240	3
            TAP	54	264	6
            TAP	54	288	4
            TAP	54	312	6
            TAP	54	336	5
            TAP	54	360	6
            HLD	55	0	7	96
            TAP	55	96	5
            TAP	55	144	2
            TAP	55	168	3
            TAP	55	192	2
            TAP	55	240	4
            TAP	55	240	5
            TAP	55	288	0
            TAP	55	288	7
            HLD	55	336	1	144
            TAP	56	96	7
            STR	56	144	0
            SI_	56	144	0	96	48	2
            STR	56	144	6
            SI_	56	144	6	96	48	2
            STR	56	240	0
            SCL	56	240	0	96	48	4
            TAP	56	240	6
            HLD	56	336	6	144
            STR	57	144	1
            SI_	57	144	1	96	48	5
            STR	57	144	7
            SI_	57	144	7	96	48	5
            TAP	57	240	1
            STR	57	240	7
            SCR	57	240	7	96	48	3
            HLD	57	336	1	96
            TAP	58	48	0
            TAP	58	96	2
            TAP	58	96	3
            TAP	58	144	4
            TAP	58	144	5
            TAP	58	192	6
            TAP	58	192	7
            TAP	58	240	1
            TAP	58	264	5
            TAP	58	288	0
            TAP	58	312	4
            TAP	58	336	2
            TAP	58	360	6
            BST	59	0	1
            SI_	59	0	1	96	48	5
            TAP	59	48	0
            TAP	59	48	2
            TAP	59	96	1
            TAP	59	96	7
            TAP	59	144	6
            TAP	59	168	7
            TAP	59	192	6
            TAP	59	240	1
            TAP	59	264	0
            TAP	59	288	1
            TAP	59	336	2
            TAP	59	336	5
            STR	60	0	6
            SI_	60	0	6	96	48	2
            TAP	60	48	5
            TAP	60	48	7
            TAP	60	96	0
            TAP	60	96	6
            TAP	60	144	1
            TAP	60	168	0
            TAP	60	192	1
            TAP	60	240	6
            TAP	60	264	7
            TAP	60	288	6
            TAP	60	336	2
            STR	60	336	5
            SCR	60	336	5	96	48	7
            HLD	61	0	0	192
            STR	61	0	7
            SCR	61	0	7	96	96	2
            HLD	61	240	1	48
            HLD	61	288	2	48
            HLD	61	336	3	96
            TAP	62	48	6
            TAP	62	72	5
            TAP	62	96	0
            TAP	62	120	1
            TAP	62	144	2
            TAP	62	168	3
            TAP	62	192	7
            TAP	62	216	6
            TAP	62	240	5
            TAP	62	264	4
            TAP	62	288	7
            TAP	62	312	0
            TAP	62	336	1
            TAP	62	360	2
            HLD	63	0	6	96
            TAP	63	96	1
            TAP	63	144	3
            TAP	63	168	4
            TAP	63	192	3
            TAP	63	240	5
            TAP	63	240	6
            TAP	63	288	0
            TAP	63	288	7
            HLD	63	336	1	144
            TAP	64	96	7
            STR	64	144	0
            SI_	64	144	0	96	48	2
            STR	64	144	6
            SI_	64	144	6	96	48	2
            STR	64	240	0
            SCL	64	240	0	96	48	4
            TAP	64	240	6
            HLD	64	336	6	144
            TAP	65	144	0
            TAP	65	168	4
            TAP	65	192	2
            TAP	65	216	6
            TAP	65	240	1
            TAP	65	264	5
            TAP	65	288	3
            TAP	65	312	7
            TAP	65	336	1
            TAP	65	360	5
            TAP	66	0	0
            TAP	66	12	1
            TAP	66	24	2
            TAP	66	36	3
            TAP	66	48	4
            TAP	66	60	5
            TAP	66	72	6
            TAP	66	84	7
            TAP	66	96	0
            TAP	66	108	1
            TAP	66	120	2
            TAP	66	132	3
            TAP	66	144	4
            TAP	66	156	5
            TAP	66	168	6
            TAP	66	180	7
            TAP	66	192	0
            TAP	66	204	1
            TAP	66	216	2
            TAP	66	228	3
            TAP	66	240	4
            TAP	66	252	5
            TAP	66	264	6
            TAP	66	276	7
            BRK	66	288	0
            BRK	66	288	4
            TAP	66	312	1
            TAP	66	312	5
            TAP	66	336	2
            TAP	66	336	6
            TAP	66	360	3
            TAP	66	360	7
            STR	67	0	0
            SUL	67	0	0	96	192	0
            HLD	67	0	4	576
            HLD	67	336	6	240
            HLD	68	336	3	624
            STR	68	336	7
            SUR	68	336	7	96	192	7
            HLD	69	336	1	240
            TAP	70	336	0
            TAP	70	360	1
            HLD	71	0	2	576
            STR	71	0	3
            SUR	71	0	3	96	192	3
            HLD	71	336	0	240
            STR	72	336	4
            SUL	72	336	4	96	192	4
            HLD	72	336	5	624
            HLD	73	336	7	240
            STR	75	0	2
            SCR	75	0	2	96	336	7
            STR	75	336	7
            SSR	75	336	7	96	432	3
            TAP	76	336	7
            TAP	76	360	0
            STR	77	0	1
            SCL	77	0	1	96	336	4
            STR	77	336	4
            SSL	77	336	4	96	432	0
            TAP	78	336	3
            TAP	78	360	4
            STR	79	0	5
            SCL	79	0	5	96	336	0
            STR	79	336	0
            SSL	79	336	0	96	384	4
            STR	80	336	6
            SCR	80	336	6	96	384	3
            STR	81	336	3
            SF_	81	336	3	96	192	7
            TAP	82	288	0
            TAP	82	288	4
            TAP	82	312	1
            TAP	82	312	5
            TAP	82	336	2
            TAP	82	336	6
            TAP	82	352	3
            TAP	82	352	7
            TAP	82	368	0
            TAP	82	368	4
            BRK	83	0	1
            BRK	83	0	5

            T_REC_TAP	507
            T_REC_BRK	11
            T_REC_XTP	0
            T_REC_HLD	54
            T_REC_XHO	0
            T_REC_STR	52
            T_REC_BST	1
            T_REC_XST	0
            T_REC_TTP	0
            T_REC_THO	0
            T_REC_SLD	53
            T_REC_ALL	678
            T_NUM_TAP	559
            T_NUM_BRK	12
            T_NUM_HLD	54
            T_NUM_SLD	53
            T_NUM_ALL	678
            T_JUDGE_TAP	571
            T_JUDGE_HLD	231
            T_JUDGE_SLD	53
            T_JUDGE_ALL	855
            TTM_EACHPAIRS	127
            TTM_SCR_TAP	279500
            TTM_SCR_BRK	31200
            TTM_SCR_HLD	54000
            TTM_SCR_SLD	79500
            TTM_SCR_ALL	444200
            TTM_SCR_S	429750
            TTM_SCR_SS	443000
            TTM_RAT_ACV	10027
            """,
        // 799_04.ma2 [(1, 9), (16, 16), (606, 655)]
        799 => """
            VERSION	0.00.00	1.03.00
            FES_MODE	0
            BPM_DEF	257.000	257.000	290.001	257.000
            MET_DEF	4	4
            RESOLUTION	384
            CLK_DEF	384
            COMPATIBLE_CODE	MA2

            BPM	0	0	257.000
            MET	0	0	4	4
            TAP	80	288	7
            TAP	80	336	6
            TAP	81	0	5
            TAP	81	48	4
            TAP	81	96	3
            TAP	81	144	2
            TAP	81	192	1
            TAP	81	224	0
            TAP	81	256	7
            TAP	81	288	6
            TAP	81	320	5
            TAP	81	352	4
            TAP	82	0	3
            TAP	82	24	2
            TAP	82	48	1
            TAP	82	72	0
            TAP	82	96	7
            TAP	82	120	6
            TAP	82	144	5
            TAP	82	168	4
            TAP	82	192	3
            TAP	82	208	2
            TAP	82	224	1
            TAP	82	240	0
            TAP	82	256	7
            TAP	82	272	6
            TAP	82	288	5
            TAP	82	304	4
            TAP	82	320	3
            TAP	82	336	2
            TAP	82	352	1
            TAP	82	368	0
            TAP	83	0	7
            TAP	83	12	6
            TAP	83	24	5
            TAP	83	36	4
            TAP	83	48	3
            TAP	83	60	2
            TAP	83	72	1
            TAP	83	84	0
            TAP	83	96	7
            TAP	83	108	6
            TAP	83	120	5
            TAP	83	132	4
            TAP	83	144	3
            TAP	83	156	2
            TAP	83	168	1
            TAP	83	180	0
            BST	83	192	7
            SI_	83	192	7	3072	48	3
            """,
        // 11820_03.ma2 [(1, 57), (408, 424)]
        11820 => """
            VERSION	0.00.00	1.05.00
            FES_MODE	0
            BPM_DEF	120.000	180.000	240.000	120.000
            MET_DEF	4	4
            RESOLUTION	384
            CLK_DEF	384
            COMPATIBLE_CODE	MA2

            BPM	0	0	120.000
            BPM	11	0	130.000
            BPM	12	0	140.000
            BPM	13	0	150.000
            BPM	14	0	160.000
            BPM	15	0	170.000
            BPM	16	0	180.000
            BPM	17	0	190.000
            BPM	18	0	200.000
            BPM	19	0	210.000
            BPM	20	0	220.000
            BPM	21	0	230.000
            BPM	21	192	240.000
            BPM	39	0	180.000
            BPM	99	288	187.500
            BPM	101	288	195.000
            BPM	103	288	202.500
            BPM	105	288	210.000
            BPM	107	288	217.500
            BPM	109	288	225.000
            BPM	111	288	232.500
            BPM	113	288	240.000
            BPM	115	288	180.000
            BPM	116	288	170.000
            BPM	117	288	160.000
            BPM	118	288	140.000
            BPM	119	288	180.000
            BPM	120	288	180.000
            MET	0	0	4	4
            MET	39	0	4	3
            MET	39	288	4	4
            SEF	119	192	1
            SEF	119	288	3
            SEF	0	0	0

            BXSTR	2	0	0
            BRSI_	2	0	0	96	48	3
            BRSI_	2	0	0	96	48	5
            NMTAP	2	6	1
            NMTAP	2	6	7
            NMTAP	2	12	2
            NMTAP	2	12	6
            NMTAP	2	18	3
            NMTAP	2	18	5
            NMTAP	2	24	4
            CNSI_	2	144	3	0	48	1
            CNSI_	2	144	5	0	48	7
            CNSI_	2	192	1	0	384	4
            CNSI_	2	192	7	0	384	4
            NMTAP	39	0	3
            NMTAP	39	0	4
            NMTAP	39	24	5
            NMTAP	39	48	6
            NMTAP	39	72	7
            NMTAP	39	96	0
            NMTAP	39	96	4
            NMTAP	39	120	3
            NMTAP	39	144	2
            NMTAP	39	168	1
            NMSTR	39	192	0
            NMSF_	39	192	0	96	48	4
            NMTAP	39	192	4
            NMTAP	39	216	5
            NMTAP	39	240	6
            NMTAP	39	264	7
            BRTAP	39	288	0
            """,
        // 11781_03.ma2 [(1, 80)]
        11781 => """
            VERSION	0.00.00	1.04.00
            FES_MODE	0
            BPM_DEF	108.000	148.000	284.000	 79.000
            MET_DEF	4	4
            RESOLUTION	384
            CLK_DEF	384
            COMPATIBLE_CODE	MA2

            BPM	0	0	108.000
            BPM	2	0	103.000
            BPM	2	48	135.000
            BPM	2	96	150.000
            BPM	2	144	155.000
            BPM	2	240	153.000
            BPM	2	288	154.000
            BPM	2	336	179.000
            BPM	3	0	170.000
            BPM	3	48	175.000
            BPM	3	96	170.000
            BPM	3	144	155.000
            BPM	3	192	175.000
            BPM	3	240	190.000
            BPM	3	288	210.000
            BPM	4	0	194.000
            BPM	4	48	206.000
            BPM	4	96	220.000
            BPM	4	192	231.000
            BPM	4	240	235.000
            BPM	4	288	251.000
            BPM	5	0	254.000
            BPM	5	96	255.000
            BPM	5	192	284.000
            BPM	6	0	277.000
            BPM	6	96	261.000
            BPM	6	192	242.000
            BPM	6	288	188.000
            BPM	7	0	149.000
            BPM	7	48	179.000
            BPM	7	96	168.000
            BPM	7	192	119.000
            BPM	7	288	137.000
            BPM	8	0	129.000
            BPM	8	96	119.000
            BPM	8	192	111.000
            BPM	8	288	153.000
            BPM	8	336	115.000
            BPM	9	0	100.000
            BPM	9	96	116.000
            BPM	10	96	148.000
            BPM	42	96	143.000
            BPM	42	192	140.000
            BPM	42	288	131.500
            BPM	43	0	121.000
            BPM	43	96	112.000
            BPM	43	192	 98.000
            BPM	43	288	145.000
            BPM	44	192	130.000
            BPM	44	288	 97.000
            BPM	45	288	170.000
            BPM	82	0	165.000
            BPM	82	96	145.000
            BPM	82	192	105.000
            BPM	82	288	 79.000
            BPM	83	0	 81.000
            MET	0	0	4	4
            MET	2	0	4	3
            MET	10	96	4	4
            MET	43	96	4	2
            MET	43	288	4	4

            BRTAP	1	0	3
            BXTAP	1	0	5
            NMTAP	2	0	5
            NMTAP	2	48	4
            NMTAP	2	96	3
            NMTAP	2	144	4
            NMTAP	2	192	3
            NMTAP	2	240	2
            NMTAP	2	288	5
            NMTAP	2	336	4
            """,
        // 11142_03.ma2 [(1, 10), (364, 367), (385, 390), (750, 758)]
        11142 => """
            VERSION	0.00.00	1.03.00
            FES_MODE	0
            BPM_DEF	100.000	100.000	100.000	100.000
            MET_DEF	4	4
            RESOLUTION	384
            CLK_DEF	384
            COMPATIBLE_CODE	MA2

            BPM	0	0	100.000
            MET	0	0	4	4
            TAP	25	216	7
            TTP	25	222	0	E	0	M1
            TTP	25	228	0	B	0	M1
            TTP	25	234	1	B	0	M1
            TAP	26	288	0
            TAP	26	304	6
            TAP	26	320	1
            TAP	26	336	5
            TAP	26	352	2
            TAP	26	368	4
            TAP	50	288	2
            TTP	50	292	3	E	0	M1
            TTP	50	296	3	B	0	M1
            TAP	50	320	6
            TTP	50	324	7	E	0	M1
            TTP	50	328	7	B	0	M1
            TAP	50	352	1
            TTP	50	356	2	E	0	M1
            THO	51	0	0	96	C	0	M1
            """,
        // 11663_04.ma2 [(1, 59)]
        11663 => """
            VERSION	0.00.00	1.04.00
            FES_MODE	0
            BPM_DEF	 88.800	 88.800	177.600	 38.800
            MET_DEF	4	4
            RESOLUTION	384
            CLK_DEF	384
            COMPATIBLE_CODE	MA2

            BPM	0	0	 88.800
            BPM	1	96	 78.800
            BPM	1	288	 88.800
            BPM	3	192	 78.800
            BPM	3	288	 68.800
            BPM	4	0	 88.800
            BPM	15	288	 78.800
            BPM	16	48	 68.800
            BPM	16	96	 58.800
            BPM	16	120	 48.800
            BPM	16	144	 38.800
            BPM	16	168	 88.800
            BPM	38	0	177.600
            BPM	77	0	 78.800
            BPM	77	192	 58.800
            BPM	78	0	 68.800
            BPM	78	192	 58.800
            BPM	78	288	 48.800
            MET	0	0	4	4
            MET	35	0	4	4

            NMSTR	1	0	7
            NMSCL	1	0	7	96	576	7
            NMTAP	1	3	0
            NMTAP	1	6	1
            NMSTR	3	0	0
            NMSI_	3	0	0	96	96	3
            NMTAP	3	192	5
            NMSTR	3	288	7
            NMSCL	3	288	7	96	24	4
            NMTAP	4	0	0
            NMTAP	4	6	1
            NMTAP	4	12	2
            NMTAP	4	18	3
            NMHLD	4	48	3	192
            NMTAP	4	192	4
            NMTAP	4	240	4
            NMHLD	4	288	2	24
            NMHLD	4	288	5	24
            NMTAP	5	0	5
            NMTAP	5	24	4
            NMTAP	5	48	3
            NMTAP	5	72	2
            NMSTR	5	96	5
            NMSCR	5	96	5	96	96	2
            NMTAP	5	120	4
            NMTAP	5	144	3
            NMTAP	5	168	2
            NMTAP	5	264	3
            NMHLD	5	270	4	66
            CNSCL	5	288	2	0	96	5
            """,
        _ => throw new ArgumentOutOfRangeException(nameof(id))
    };
}
