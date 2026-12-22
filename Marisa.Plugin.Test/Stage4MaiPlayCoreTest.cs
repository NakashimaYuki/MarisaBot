using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using MaiPlay.Core;
using NUnit.Framework;

namespace Marisa.Plugin.Test;

[TestFixture]
public class Stage4MaiPlayCoreTest
{
    private sealed class ChartBuilder
    {
        private readonly List<ChartNote> _notes = new();

        public int AddTap(double time, int pos, bool isBreak = false, bool isEx = false, bool isEach = false, bool isStar = false)
        {
            var id = _notes.Count;
            _notes.Add(new ChartNote
            {
                Id = id,
                Kind = NoteKind.Tap,
                Time = time,
                StartPosition = pos,
                EndPosition = pos,
                IsBreak = isBreak,
                IsEx = isEx,
                IsEach = isEach,
                IsStar = isStar,
                Source = pos.ToString()
            });
            return id;
        }

        public int AddHold(double time, double duration, int pos, bool isBreak = false, bool isEx = false, bool isEach = false)
        {
            var id = _notes.Count;
            _notes.Add(new ChartNote
            {
                Id = id,
                Kind = NoteKind.Hold,
                Time = time,
                Duration = duration,
                StartPosition = pos,
                EndPosition = pos,
                IsBreak = isBreak,
                IsEx = isEx,
                IsEach = isEach,
                Source = $"{pos}h"
            });
            return id;
        }

        public (int HeadId, int SlideId) AddStarSlide(
            double headTime,
            double waitSeconds,
            double slideDurationSeconds,
            IReadOnlyList<SlideSegment> segments,
            IReadOnlyList<double?>? segmentDurations = null,
            bool isHeadBreak = false,
            bool isSlideBreak = false,
            bool isEachHead = false,
            bool isEachSlide = false)
        {
            var durations = segmentDurations ?? BuildDefaultDurations(segments.Count, slideDurationSeconds);
            var path = new SlidePath(segments, durations);
            var startPos = segments[0].Start;
            var endPos = segments[^1].End;

            var headId = _notes.Count;
            _notes.Add(new ChartNote
            {
                Id = headId,
                Kind = NoteKind.Tap,
                Time = headTime,
                StartPosition = startPos,
                EndPosition = startPos,
                IsStar = true,
                IsBreak = isHeadBreak,
                IsEach = isEachHead,
                StarRotateSpeed = NoteMotion.StarRotateSpeed(slideDurationSeconds, path.TimingUnits),
                Source = $"{startPos}*"
            });

            var slideId = _notes.Count;
            _notes.Add(new ChartNote
            {
                Id = slideId,
                Kind = NoteKind.Slide,
                Time = headTime,
                SlideStartTime = headTime + waitSeconds,
                Duration = slideDurationSeconds,
                StartPosition = startPos,
                EndPosition = endPos,
                IsBreak = isSlideBreak,
                IsEach = isEachSlide,
                SlidePath = path,
                Source = $"{startPos}{segments[0].Shape}{endPos}"
            });

            return (headId, slideId);
        }

        public int AddTouch(double time, string area, bool isEach = false, bool isFirework = false)
        {
            var id = _notes.Count;
            var pos = area.Length >= 2 && area[0] != 'C' ? area[1] - '0' : 1;
            _notes.Add(new ChartNote
            {
                Id = id,
                Kind = NoteKind.Touch,
                Time = time,
                StartPosition = pos,
                EndPosition = pos,
                TouchArea = area,
                IsEach = isEach,
                IsFirework = isFirework,
                Source = area
            });
            return id;
        }

        public int AddTouchHold(double time, double duration, string area = "C", bool isFirework = false)
        {
            var id = _notes.Count;
            var pos = area.Length >= 2 && area[0] != 'C' ? area[1] - '0' : 1;
            _notes.Add(new ChartNote
            {
                Id = id,
                Kind = NoteKind.TouchHold,
                Time = time,
                Duration = duration,
                StartPosition = pos,
                EndPosition = pos,
                TouchArea = area,
                IsFirework = isFirework,
                Source = $"{area}h"
            });
            return id;
        }

        public Chart Build(string title = "SyntheticTestChart", double bpm = 150)
        {
            var ordered = _notes
                .OrderBy(n => n.Time)
                .ThenBy(n => n.Id)
                .Select((n, idx) => n with { Id = idx })
                .ToArray();
            var duration = ordered.Length == 0 ? 0 : ordered.Max(n => n.EndTime) + 0.5;
            return new Chart(title, "UnitTest", "Synthetic", 5, "14", ordered, duration)
            {
                BpmRange = (bpm, bpm)
            };
        }

        private static IReadOnlyList<double?> BuildDefaultDurations(int segmentCount, double totalDuration)
        {
            var result = new double?[segmentCount];
            result[segmentCount - 1] = totalDuration;
            return result;
        }
    }

    [Test]
    public void ProgrammaticChart_TapHoldSlidesTouchAndRotation_SolvesCleanly()
    {
        var builder = new ChartBuilder();
        var t = 1.0;

        // 1. Opening Taps (single + Break + Ex + Each pair)
        builder.AddTap(t, 1, isBreak: true);
        t += 0.25;
        builder.AddTap(t, 8, isEx: true);
        t += 0.25;
        builder.AddTap(t, 2, isEach: true);
        builder.AddTap(t, 7, isEach: true);
        t += 0.35;

        // 2. Hold + opposite tap
        builder.AddHold(t, 0.50, 2);
        builder.AddTap(t + 0.25, 6);
        t += 0.80;

        // 3. Straight Slide (1-5)
        builder.AddStarSlide(t, 0.40, 0.45, new[] { new SlideSegment("-", 1, 5) });
        t += 1.15;

        // 4. Curve Slide (3>7 CW arc; button 3 is lower half so '<' is CW, '>' is CCW; use '^' or '<')
        builder.AddStarSlide(t, 0.40, 0.55, new[] { new SlideSegment("<", 3, 7) });
        t += 1.25;

        // 5. Wifi Slide (1w5)
        var (_, wifiOrigId) = builder.AddStarSlide(t, 0.40, 0.55, new[] { new SlideSegment("w", 1, 5) });
        t += 1.30;

        // 6. Touch notes (B4, B5 each + C TouchHold)
        builder.AddTouch(t, "B4", isEach: true);
        builder.AddTouch(t, "B5", isEach: true);
        t += 0.35;
        builder.AddTouchHold(t, 0.40, "C", isFirework: true);
        t += 0.75;

        // 7. Continuous 1-2-3-4-5-6-7-8 rotation (fast 70ms per key)
        for (var key = 1; key <= 8; key++)
        {
            builder.AddTap(t, key);
            t += 0.070;
        }

        var chart = builder.Build("Stage4MixedProgrammatic");
        var wifiNote = chart.Notes.Single(n => n.Kind == NoteKind.Slide && n.SlidePath is { IsWifi: true });
        Assert.That(wifiOrigId, Is.GreaterThanOrEqualTo(0));

        var plan = HumanPlanner.Plan(chart);

        Assert.That(plan, Is.Not.Null);
        Assert.That(plan.IsExecutable, Is.True, $"Expected IsExecutable=true; gaps={plan.Gaps.Count}, errors={plan.Errors.Count}");
        Assert.That(plan.IsSolved, Is.True, $"Expected IsSolved=true; achievement={plan.Achievement}, errors={plan.Errors.Count}");
        Assert.That(plan.IsAp, Is.True);
        Assert.That(plan.IsDxScoreMax, Is.True);
        Assert.That(plan.Gaps, Is.Empty);
        Assert.That(plan.Errors, Is.Empty);
        Assert.That(plan.Achievement, Is.GreaterThanOrEqualTo(100m));

        // Verify strokes assign valid L/R hands and cover every note (directly or via CoveredDemands)
        var strokesByNote = plan.Strokes.GroupBy(s => s.NoteId).ToDictionary(g => g.Key, g => g.ToArray());
        var coveredIds = plan.Diagnostics?.CoveredDemands.Select(c => c.DemandId).ToHashSet() ?? new HashSet<int>();
        foreach (var note in chart.Notes)
        {
            Assert.That(strokesByNote.ContainsKey(note.Id) || coveredIds.Contains(note.Id), Is.True,
                $"Note {note.Id} ({note.Kind} @ {note.Time:F3}s) has neither stroke nor covered demand.");
            if (strokesByNote.TryGetValue(note.Id, out var noteStrokes))
            {
                foreach (var s in noteStrokes)
                    Assert.That(s.Hand, Is.EqualTo(HandSide.Left).Or.EqualTo(HandSide.Right));
            }
        }

        // Wifi slide should use both Left and Right hands
        var wifiStrokes = strokesByNote[wifiNote.Id];
        Assert.That(wifiStrokes.Select(s => s.Hand).Distinct().Count(), Is.EqualTo(2),
            "Wifi slide should be executed by both Left and Right hands.");

        // Verify HandTrack keyframes (strictly increasing timestamps, finite positions, release at end)
        Assert.That(plan.Tracks.Count, Is.EqualTo(2));
        foreach (var track in plan.Tracks)
        {
            Assert.That(track.Frames.Count, Is.GreaterThanOrEqualTo(2));
            for (var i = 0; i < track.Frames.Count; i++)
            {
                var frame = track.Frames[i];
                Assert.That(double.IsFinite(frame.Time), Is.True);
                Assert.That(double.IsFinite(frame.Position.X) && double.IsFinite(frame.Position.Y), Is.True);
                if (i > 0)
                    Assert.That(frame.Time, Is.GreaterThan(track.Frames[i - 1].Time));
            }
            Assert.That(track.Frames[^1].Contacts, Is.Empty, "Final frame must release all contacts.");
        }

        // Verify HandReplay.PoseAt sampling across timeline
        var midTime = 1.0 + (t - 1.0) * 0.5;
        var leftPose = plan.Replay.PoseAt(HandSide.Left, midTime);
        var rightPose = plan.Replay.PoseAt(HandSide.Right, midTime);
        Assert.That(leftPose, Is.Not.Null);
        Assert.That(rightPose, Is.Not.Null);
        Assert.That(double.IsFinite(leftPose!.Position.X) && double.IsFinite(leftPose.Position.Y), Is.True);
        Assert.That(double.IsFinite(rightPose!.Position.X) && double.IsFinite(rightPose.Position.Y), Is.True);

        // Verify Diagnostics and 240Hz PlanVerification replay parity
        Assert.That(plan.Diagnostics, Is.Not.Null);
        Assert.That(plan.Diagnostics!.Movement.SatisfiesMotionConstraints, Is.True);
        Assert.That(plan.Diagnostics.Movement.Collisions.Count, Is.EqualTo(0));
        Assert.That(plan.Diagnostics.Movement.SpeedLimitViolations, Is.EqualTo(0));
        Assert.That(plan.Diagnostics.Patterns, Is.Not.Empty);
        Assert.That(plan.Diagnostics.TechniqueUsage, Is.Not.Empty);

        var (replayResults, replayAchievement, replayDxScore) = PlanVerification.Replay(chart, plan.Replay, CancellationToken.None);
        Assert.That(replayResults.Length, Is.EqualTo(chart.Notes.Count));
        Assert.That(replayAchievement, Is.EqualTo(plan.Achievement));
        Assert.That(replayDxScore, Is.EqualTo(plan.DXScore));
        Assert.That(replayResults.All(r => r.Grade == AchievementGrade.Perfect), Is.True);
    }

    [Test]
    public void ProgrammaticChart_ContinuousRotation12345678_SolvesWithValidHands()
    {
        var builder = new ChartBuilder();
        var t = 1.0;

        // Fast 1-2-3-4-5-6-7-8-1 continuous clockwise rotation at 50ms intervals (300 BPM 16ths)
        int[] keys = { 1, 2, 3, 4, 5, 6, 7, 8, 1 };
        foreach (var k in keys)
        {
            builder.AddTap(t, k);
            t += 0.050;
        }

        var chart = builder.Build("Rotation12345678");
        var plan = HumanPlanner.Plan(chart);

        Assert.That(plan.IsExecutable, Is.True);
        Assert.That(plan.IsSolved, Is.True);
        Assert.That(plan.Strokes.Count, Is.EqualTo(keys.Length));
        Assert.That(plan.Diagnostics!.Patterns.Any(p => p.Kind == PatternKind.Rotation && p.Solved == p.Detected), Is.True,
            "Expected PatternAnalyzer to detect and solve a Rotation pattern.");
        Assert.That(plan.Strokes.Any(s => s.Technique == HandTechnique.Rotation || s.SweepFromNoteId.HasValue), Is.True,
            "Expected fast 1-8 rotation to use continuous sweep/rotation technique.");
    }

    [Test]
    public void ProgrammaticChart_AllSlideShapesAndChainedSegments_ConstructAndSolve()
    {
        // Verify all 13 official Slide shapes + chained 2-segment slide can be constructed programmatically
        var shapeCases = new (string Label, SlideSegment[] Segments)[]
        {
            ("SI_ straight", new[] { new SlideSegment("-", 1, 5) }),
            ("SCR CW arc from upper", new[] { new SlideSegment(">", 1, 5) }),
            ("SCL CCW arc from upper", new[] { new SlideSegment("<", 1, 5) }),
            ("SCR CW arc from lower", new[] { new SlideSegment("<", 4, 8) }),
            ("SCL CCW arc from lower", new[] { new SlideSegment(">", 4, 8) }),
            ("Short arc ^", new[] { new SlideSegment("^", 1, 3) }),
            ("SV_ center V", new[] { new SlideSegment("v", 1, 6) }),
            ("SGL grand-V CCW", new[] { new SlideSegment("V", 1, 4, Via: 7) }),
            ("SGR grand-V CW", new[] { new SlideSegment("V", 1, 6, Via: 3) }),
            ("SUL loop p", new[] { new SlideSegment("p", 1, 5) }),
            ("SUR loop q", new[] { new SlideSegment("q", 1, 5) }),
            ("SLL grand loop pp", new[] { new SlideSegment("pp", 1, 5) }),
            ("SLR grand loop qq", new[] { new SlideSegment("qq", 1, 5) }),
            ("SXL thunderbolt s", new[] { new SlideSegment("s", 1, 5) }),
            ("SXR thunderbolt z", new[] { new SlideSegment("z", 1, 5) }),
            ("SWF wifi w", new[] { new SlideSegment("w", 1, 5) }),
            ("Chained 2-seg", new[] { new SlideSegment("-", 1, 5), new SlideSegment("<", 5, 1) }),
        };

        var builder = new ChartBuilder();
        var t = 1.0;
        foreach (var (label, segs) in shapeCases)
        {
            var durations = new double?[segs.Length];
            durations[^1] = 0.45;
            var path = new SlidePath(segs, durations);

            var startPt = path.PointAt(0);
            var endPt = path.PointAt(1);
            Assert.That(startPt.DistanceTo(SlidePath.ButtonPosition(segs[0].Start)), Is.LessThan(1e-6), $"{label} start mismatch");
            Assert.That(endPt.DistanceTo(SlidePath.ButtonPosition(segs[^1].End)), Is.LessThan(1e-6), $"{label} end mismatch");
            Assert.That(path.Length, Is.GreaterThan(0.1), $"{label} length invalid");
            Assert.That(path.IsWifi, Is.EqualTo(segs.Length == 1 && segs[0].Shape == "w"), $"{label} IsWifi mismatch");

            builder.AddStarSlide(t, 0.35, 0.45, segs, durations);
            t += 1.10;
        }

        var chart = builder.Build("AllSlideShapes");
        var plan = HumanPlanner.Plan(chart);

        Assert.That(plan.IsExecutable, Is.True, $"gaps={plan.Gaps.Count}, errors={plan.Errors.Count}");
        Assert.That(plan.IsSolved, Is.True, $"achievement={plan.Achievement}");
    }

    [Test]
    public void FastSliceLatency_TwentyEightNoteMixedSlice_SolvesUnderOneSecond()
    {
        // Warm up JIT and static geometry/judge tables (mirroring long-lived bot process)
        var warmup = new ChartBuilder();
        warmup.AddTap(1.0, 1);
        warmup.AddTouch(1.25, "C");
        warmup.AddStarSlide(1.5, 0.30, 0.35, new[] { new SlideSegment("-", 1, 5) });
        warmup.AddStarSlide(2.3, 0.30, 0.35, new[] { new SlideSegment("w", 2, 6) });
        var warmPlan = HumanPlanner.Plan(warmup.Build("Warmup"));
        Assert.That(warmPlan.IsSolved, Is.True);

        // Construct a realistic 28-note mixed slice (taps, each pairs, hold, straight/curve/wifi slides, touches, 8-key spin)
        var builder = new ChartBuilder();
        var t = 1.0;

        // 8 alternating taps (8 notes)
        int[] alt = { 1, 8, 2, 7, 3, 6, 4, 5 };
        foreach (var k in alt)
        {
            builder.AddTap(t, k);
            t += 0.125;
        }

        // 2 each pairs (4 notes, total 12)
        builder.AddTap(t, 1, isEach: true);
        builder.AddTap(t, 8, isEach: true);
        t += 0.25;
        builder.AddTap(t, 3, isEach: true);
        builder.AddTap(t, 6, isEach: true);
        t += 0.25;

        // 1 hold + 1 counter tap (2 notes, total 14)
        builder.AddHold(t, 0.40, 2);
        builder.AddTap(t + 0.20, 7);
        t += 0.55;

        // 2 star+slides: straight + curve (4 notes, total 18)
        builder.AddStarSlide(t, 0.35, 0.40, new[] { new SlideSegment("-", 1, 5) });
        t += 0.90;
        builder.AddStarSlide(t, 0.35, 0.45, new[] { new SlideSegment(">", 8, 4) });
        t += 0.95;

        // 2 touches (2 notes, total 20)
        builder.AddTouch(t, "B1");
        t += 0.15;
        builder.AddTouch(t, "C");
        t += 0.25;

        // 8-key continuous rotation (8 notes, total 28 — within 20-40 note slice target)
        for (var k = 1; k <= 8; k++)
        {
            builder.AddTap(t, k);
            t += 0.065;
        }

        var slice = builder.Build("FastSlice28Notes");
        Assert.That(slice.Notes.Count, Is.InRange(20, 40));

        var sw = Stopwatch.StartNew();
        var plan = HumanPlanner.Plan(slice);
        sw.Stop();

        TestContext.Out.WriteLine($"{slice.Notes.Count}-note mixed slice solved in {sw.ElapsedMilliseconds} ms (IsSolved={plan.IsSolved}, IsExecutable={plan.IsExecutable})");
        Assert.That(plan.IsExecutable, Is.True);
        Assert.That(plan.IsSolved, Is.True);
        Assert.That(sw.ElapsedMilliseconds, Is.LessThan(1000),
            $"Expected {slice.Notes.Count}-note slice solve latency < 1000ms, actual={sw.ElapsedMilliseconds}ms");
    }

    [Test]
    public void HumanPlanner_RespectsCancellationToken()
    {
        var builder = new ChartBuilder();
        builder.AddTap(1.0, 1);
        builder.AddTap(1.25, 8);
        var chart = builder.Build("CancelCheck");

        using var cts = new CancellationTokenSource();
        cts.Cancel();

        Assert.Throws<OperationCanceledException>(() => HumanPlanner.Plan(chart, cts.Token));
    }

    [Test]
    public void Net8Compat_PlayerMotionAndInputLog_WorkCleanly()
    {
        // 1. Exercise PlayerMotion clearance / retreat / focus (our .NET 8 Vector3/Vector4 shims)
        var builder = new ChartBuilder();
        builder.AddTap(1.0, 1, isEach: true);
        builder.AddTap(1.0, 8, isEach: true);
        builder.AddTap(1.25, 3);
        builder.AddTap(1.40, 6);
        builder.AddStarSlide(1.65, 0.35, 0.45, new[] { new SlideSegment("-", 2, 6) });
        var chart = builder.Build("PlayerMotionCheck");

        var plan = HumanPlanner.Plan(chart);
        Assert.That(plan.IsSolved, Is.True);

        var motion = new PlayerMotion(plan.Replay);
        foreach (var sampleTime in new[] { 0.9, 1.0, 1.25, 1.8, 2.2 })
        {
            var pose = motion.At(sampleTime);
            Assert.That(float.IsFinite(pose.Chest.X) && float.IsFinite(pose.Chest.Y) && float.IsFinite(pose.Chest.Z), Is.True);
            Assert.That(float.IsFinite(pose.Left.Palm.X) && float.IsFinite(pose.Left.Palm.Y) && float.IsFinite(pose.Left.Palm.Z), Is.True);
            Assert.That(float.IsFinite(pose.Right.Palm.X) && float.IsFinite(pose.Right.Palm.Y) && float.IsFinite(pose.Right.Palm.Z), Is.True);
        }

        // 2. Exercise InputLog.Load with our .NET 8 required-constructor-parameter modifier
        var tempDir = Path.Combine(Path.GetTempPath(), $"stage4-maiplay-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            var validPath = Path.Combine(tempDir, "valid.json");
            var validJson = $$"""
            {
              "ruleVersion": "{{InputLog.CurrentRuleVersion}}",
              "events": [
                { "time": 1.0, "channel": "Button", "area": "1", "isDown": true },
                { "time": 1.05, "channel": "Button", "area": "1", "isDown": false }
              ]
            }
            """;
            File.WriteAllText(validPath, validJson);
            var loaded = InputLog.Load(validPath);
            Assert.That(loaded.Events.Count, Is.EqualTo(2));
            Assert.That(loaded.Events[0].Source, Is.EqualTo("log"));

            var missingRequiredPath = Path.Combine(tempDir, "missing-required.json");
            var missingRequiredJson = $$"""
            {
              "ruleVersion": "{{InputLog.CurrentRuleVersion}}",
              "events": [
                { "time": 1.0, "channel": "Button", "isDown": true }
              ]
            }
            """;
            File.WriteAllText(missingRequiredPath, missingRequiredJson);
            Assert.Throws<JsonException>(() => InputLog.Load(missingRequiredPath));
        }
        finally
        {
            try { Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }
}
