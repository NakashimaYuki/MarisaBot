using static MaiPlay.Core.ContactTrajectoryCompiler;

namespace MaiPlay.Core;

public static partial class HumanPlanner
{
    // 相邻星头和后面的弧星按同一方向逐键错开。起手侧的手沿内屏一笔扫完，
    // 空出来的手接首键复打和下一颗星，不用两手先后沿同一条弧追赶。
    private static HandPlan SweepStarArcs(HandPlan plan, HumanMotionModel model, CancellationToken token)
    {
        var notes = plan.Chart.Notes;
        var taps = notes.Where(n => n.Kind != NoteKind.Slide).OrderBy(n => n.Time).ToArray();
        var arcs = notes.Where(n => n.Kind == NoteKind.Slide).ToLookup(n => n.Time);
        var linked = plan.Diagnostics!.SlideConnections.SelectMany(c => new[] { c.PreviousId, c.NextId }).ToHashSet();
        for (var i = 0; i + 2 < taps.Length; i++)
        {
            if (!taps[i].IsStar || !taps[i + 1].IsStar) continue;
            var step = taps[i + 1].Time - taps[i].Time;
            var direction = PatternAnalyzer.ButtonStep(taps[i].StartPosition, taps[i + 1].StartPosition);
            if (Math.Abs(direction) != 1 || step <= Pulse || step > HumanMotionModel.FastSweepIntervalSeconds) continue;
            var slides = new List<ChartNote>();
            for (var j = i; j < taps.Length; j++)
            {
                var head = taps[j];
                if (!head.IsStar || head.Kind != NoteKind.Tap || arcs[head.Time].ToArray() is not [var arc] ||
                    linked.Contains(arc.Id) || head.StartPosition != arc.StartPosition ||
                    arc.SlidePath?.Segments is not [{ Shape: "<" or ">" or "^" } segment] ||
                    direction != (SlidePath.GetTemplate(segment).Mirror ? -1 : 1)) break;
                if (j > i && (PatternAnalyzer.ButtonStep(taps[j - 1].StartPosition, head.StartPosition) != direction ||
                    PatternAnalyzer.ButtonStep(slides[^1].EndPosition, arc.EndPosition) != direction ||
                    Math.Abs(head.Time - taps[j - 1].Time - step) > PlaybackSession.LogicStep ||
                    Math.Abs(arc.SlideStartTime - slides[^1].SlideStartTime - step) > PlaybackSession.LogicStep ||
                    Math.Abs(arc.EndTime - slides[^1].EndTime - step) > PlaybackSession.LogicStep)) break;
                slides.Add(arc);
            }
            if (slides.Count < 3) continue;
            var heads = taps[i..(i + slides.Count)];
            var first = slides[0];
            var last = slides[^1];
            var hand = first.StartPosition <= 4 ? HandSide.Right : HandSide.Left;
            if (heads[^1].Time >= first.SlideStartTime || last.SlideStartTime >= first.EndTime ||
                (last.StartPosition <= 4) == (first.StartPosition <= 4) ||
                (last.EndPosition <= 4) != (first.StartPosition <= 4)) continue;
            var ids = heads.Concat(slides).Select(n => n.Id).ToHashSet();
            var other = new List<HandFrame>();
            var strokes = new List<PlannedStroke>();
            if (i + heads.Length < taps.Length && taps[i + heads.Length] is { Kind: NoteKind.Tap, IsStar: false } repeat &&
                repeat.StartPosition == first.StartPosition && Math.Abs(repeat.Time - first.SlideStartTime) <= PlaybackSession.LogicStep)
            {
                var key = SlidePath.ButtonPosition(repeat.StartPosition, CabinetGeometry.ButtonRadius);
                other.Add(new(repeat.Time, key, Fingers(key, InputChannel.Button)));
                other.Add(new(repeat.Time + Pulse, key, []));
                ids.Add(repeat.Id);
                strokes.Add(new(repeat.Id, Other(hand), repeat.Time, repeat.Time + Pulse, InputChannel.Button));
            }
            if (!TechniqueVerification.SelfContained(plan, ids)) continue;
            token.ThrowIfCancellationRequested();
            var frames = ScreenSweep(heads, heads.Length, direction, hand, strokes, "star-sweep")!;
            var edge = frames[^2];
            frames.RemoveRange(frames.Count - 2, 2);
            // 星头已经扫过起滑区，把原来等起滑的时间分给继续推弧和离屏回位。
            // 末端仍在 A 区中心接触一帧，每条弧的区队列和尾判都交由整谱回放验证。
            var end = last.EndTime - (first.SlideStartTime - first.Time) / 2;
            var duration = end - PlaybackSession.LogicStep - edge.Time;
            if (duration <= Pulse || duration * PlaybackSession.LogicHz > HandReplay.MaximumSamples) continue;
            var centre = TouchCentre($"A{last.EndPosition}");
            var tail = new HandFrame(end - PlaybackSession.LogicStep, centre, Fingers(centre, InputChannel.Touch));
            var arcFrames = new HandFrame[(int)Math.Ceiling(duration * PlaybackSession.LogicHz)];
            SweepArc(arcFrames, edge.Position, edge.Time, tail, direction, InputChannel.Touch);
            frames.AddRange(arcFrames);
            frames.Add(tail);
            frames.Add(new(end, centre, []));
            strokes.Add(new(first.Id, hand, edge.Time + Pulse, end, InputChannel.Touch, HandTechnique.Slide)
                { Method = "shared-path" });
            var tracks = TechniqueVerification.Join(plan, ids, h => h == hand ? frames : other, model);
            if (tracks == null) continue;
            var covered = slides.Skip(1).Select(s => new CoveredDemand(s.Id, [first.Id])).ToArray();
            var next = TechniqueVerification.Replace(plan, tracks, strokes, model, token, replaced: ids, covered: covered);
            if (next == null || TechniqueVerification.LessOverlap(next, plan,
                    first.Time - PlayerMotion.FocusWindow, last.EndTime + PlayerMotion.FocusWindow)) continue;
            plan = next;
            i += heads.Length - 1;
        }
        return plan;
    }
}
