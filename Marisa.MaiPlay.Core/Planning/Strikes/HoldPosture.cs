using static MaiPlay.Core.ContactTrajectoryCompiler;

namespace MaiPlay.Core;

/// <summary>一手守长按，另一手需要长时间从其前方经过时，比较守键分工和同键面内的错位。</summary>
internal static class HoldPosture
{
    internal static HandPlan Improve(HandPlan plan, HumanMotionModel model, CancellationToken token)
    {
        if (plan.Diagnostics == null) return plan;
        var notes = plan.Chart.Notes;
        var cadence = model.PreferredStrikeIntervalSeconds;
        foreach (var hold in notes.Where(n => n.Kind == NoteKind.Hold && n.Duration > cadence))
        {
            token.ThrowIfCancellationRequested();
            var anchor = plan.Strokes.FirstOrDefault(s => s.NoteId == hold.Id);
            if (anchor is not { Technique: HandTechnique.Strike, Channel: InputChannel.Button }) continue;
            if (anchor.End < hold.EndTime && anchor.SweepFromNoteId == null &&
                UncrossExit(plan, anchor, hold, model, token) is { } exit)
            {
                plan = exit;
                continue;
            }
            if (plan.Diagnostics!.Movement.ProjectedCrossingSeconds <= 0) continue;
            var other = plan.Strokes.Where(s => s.Hand != anchor.Hand && s.Start > anchor.Start &&
                s.Start < anchor.End && notes[s.NoteId].Time > hold.Time).ToArray();
            if (other.Length == 0) continue;
            var first = other[0];
            if (first is not { Technique: HandTechnique.Strike, Channel: InputChannel.Button }) continue;
            var next = notes[first.NoteId];
            var step = PatternAnalyzer.ButtonStep(hold.StartPosition, next.StartPosition);
            var separation = SlidePath.ButtonPosition(hold.StartPosition).X - SlidePath.ButtonPosition(next.StartPosition).X;
            if (Math.Abs(step) != 1) continue;
            var crossed = (anchor.Hand == HandSide.Right ? -separation : separation) >= 1e-7;

            var swap = next.Kind == NoteKind.Tap;
            if (swap)
            {
                // 连打和后续不断掌的扫一起换手，守键手继续压到谱面尾拍。
                if (other.Length < 2 || notes[other[1].NoteId].StartPosition != next.StartPosition) continue;
                var tail = plan.Strokes.Where(s => s.Hand == first.Hand && s.Start >= anchor.End)
                    .TakeWhile(s => s.SweepFromNoteId != null);
                other = [.. other, .. tail];
                if (other.Any(s => s.Channel != InputChannel.Button || notes[s.NoteId].Kind != NoteKind.Tap)) continue;
                // 搜索已把连打和整条扫交给同一只手时，守键手也可按足尾拍。
                if (!crossed)
                {
                    if (anchor.End >= hold.EndTime || !other.Any(s => s.SweepFromNoteId.HasValue)) continue;
                    var full = anchor with { End = hold.EndTime };
                    var press = Press(full, SlidePath.ButtonPosition(hold.StartPosition, CabinetGeometry.ButtonRadius));
                    var extended = TechniqueVerification.Join(plan, new HashSet<int> { hold.Id },
                        h => h == full.Hand ? press : null, model);
                    if (extended != null)
                        plan = TechniqueVerification.Replace(plan, extended, [full], model, token) ?? plan;
                    continue;
                }
            }
            else if (!crossed || next.Kind != NoteKind.Hold || other.Length != 1 ||
                Math.Min(first.End, anchor.End) - first.Start < cadence) continue;

            var ids = other.Select(s => s.NoteId).Append(hold.Id).ToHashSet();
            if (plan.Diagnostics!.CoveredDemands.Any(c => c.ActionDemandIds.Any(ids.Contains)) ||
                plan.Strokes.Any(s => s.SweepFromNoteId is { } from && ids.Contains(from) != ids.Contains(s.NoteId))) continue;
            var hand = swap ? first.Hand : anchor.Hand;
            var held = anchor with { Hand = hand, End = swap ? hold.EndTime : anchor.End };
            HandFrame[] guard, moving;
            if (swap)
            {
                guard = Press(held, SlidePath.ButtonPosition(hold.StartPosition, CabinetGeometry.ButtonRadius));
                moving = plan.Replay.TrackFor(first.Hand)!.Frames
                    .Where(f => f.Time >= first.Start && f.Time <= other[^1].End).ToArray();
            }
            else
            {
                // 长按重叠时保持原分手。先落手的压在键面外半，后落手的偏向远端，
                // 留出完整四指宽度。两手仍在原来的外键接触、按住和释放。
                var p = SlidePath.ButtonPosition(hold.StartPosition);
                var q = SlidePath.ButtonPosition(next.StartPosition);
                var radius = CabinetGeometry.ButtonRadius;
                var spread = Fingers(q, InputChannel.Button).Max(c => c.Offset.DistanceTo(default) + c.Radius);
                var edge = Math.PI / 8 - Math.Asin(spread / radius);
                guard = Press(held, SlidePath.Polar(Math.Atan2(p.Y, p.X) - step * Math.PI / 32,
                    (radius + CabinetGeometry.ButtonOuterRadius) / 2));
                moving = Press(first, SlidePath.Polar(Math.Atan2(q.Y, q.X) + step * edge, radius));
            }
            var tracks = TechniqueVerification.Join(plan, ids, h => h == hand ? guard : moving, model);
            if (tracks == null) continue;
            var strokes = other.Select(s => swap ? s with { Hand = anchor.Hand } : s).Prepend(held).ToArray();
            var trial = TechniqueVerification.Replace(plan, tracks, strokes, model, token);
            if (trial == null || swap && trial.Diagnostics!.Movement.ProjectedCrossingSeconds >=
                plan.Diagnostics.Movement.ProjectedCrossingSeconds) continue;
            var start = anchor.Start - cadence;
            var end = Math.Max(held.End, other[^1].End) + cadence;
            // 交叉仍可上下错开。按双臂姿态比较整段，包含前后收放手的时间。
            if (TechniqueVerification.LessOverlap(plan, trial, start, end))
            {
                plan = trial;
                continue;
            }
            // 换手后，扫尾到达守键旁边的键心可能挤到守键手。整条短扫改走内屏再比较。
            if (!swap || other[^1].SweepFromNoteId == null) continue;
            var firstSweep = Array.FindLastIndex(other, s => s.SweepFromNoteId == null);
            if (firstSweep < 0 || firstSweep + 2 >= other.Length) continue;
            var run = other[firstSweep..].Select(s => notes[s.NoteId]).ToArray();
            var direction = PatternAnalyzer.ButtonStep(run[0].StartPosition, run[1].StartPosition);
            if (Math.Abs(direction) != 1 || run.Zip(run.Skip(1)).Any(pair =>
                PatternAnalyzer.ButtonStep(pair.First.StartPosition, pair.Second.StartPosition) != direction)) continue;
            var revised = strokes.Take(firstSweep + 1).ToList();
            var arc = HumanPlanner.ScreenSweep(run, run.Length, direction, anchor.Hand, revised, "screen-rotation");
            if (arc == null) continue;
            var entry = moving.TakeWhile(f => f.Time < other[firstSweep].Start && f.Time < arc[0].Time).ToArray();
            if (entry.Length > 0 && entry[^1].Contacts.Count != 0) continue;
            moving = [.. entry, .. arc];
            tracks = TechniqueVerification.Join(plan, ids, h => h == hand ? guard : moving, model);
            if (tracks != null && TechniqueVerification.Replace(plan, tracks, revised, model, token) is { } inner &&
                inner.Diagnostics!.Movement.ProjectedCrossingSeconds < plan.Diagnostics.Movement.ProjectedCrossingSeconds &&
                !TechniqueVerification.LessOverlap(inner, plan, start, end)) plan = inner;
        }
        return plan;
    }

    // 长按尾拍接快速双押时，守键手可顺着本侧接下一拍，另一手从对侧起打。
    private static HandPlan? UncrossExit(HandPlan plan, PlannedStroke anchor, ChartNote hold,
        HumanMotionModel model, CancellationToken token)
    {
        var notes = plan.Chart.Notes;
        var run = new List<ChartNote>();
        foreach (var n in notes.Skip(hold.Id + 1))
        {
            if (n.Time < hold.EndTime - 1e-7) continue;
            if (n.Kind != NoteKind.Tap || n.Time - (run.Count == 0 ? hold.EndTime : run[^1].Time) >
                HumanMotionModel.FastSweepIntervalSeconds) break;
            run.Add(n);
        }
        if (run.Count < 4 || Math.Abs(run[0].Time - hold.EndTime) > 1e-7) return null;
        var ids = run.Select(n => n.Id).Append(hold.Id).ToHashSet();
        if (!TechniqueVerification.SelfContained(plan, ids)) return null;
        var full = anchor with { End = hold.EndTime };
        var added = new List<PlannedStroke> { full };
        var lanes = new Dictionary<HandSide, HandFrame[]>();
        foreach (var hand in new[] { HandSide.Left, HandSide.Right })
        {
            var lane = run.Where(n => (n.StartPosition > 4) == (hand == HandSide.Left)).ToArray();
            if (lane.Length < 2 || hand == anchor.Hand && lane[0].Time <= full.End ||
                lane.Zip(lane.Skip(1)).Any(p => p.Second.Time <= p.First.Time ||
                    PatternAnalyzer.ButtonStep(p.First.StartPosition, p.Second.StartPosition) !=
                    (hand == HandSide.Left ? -1 : 1))) return null;
            var frames = HumanPlanner.ShortSweep(lane);
            lanes[hand] = hand == anchor.Hand
                ? [.. Press(full, SlidePath.ButtonPosition(hold.StartPosition, CabinetGeometry.ButtonRadius)), .. frames]
                : frames;
            for (var i = 0; i < lane.Length; i++)
                added.Add(new(lane[i].Id, hand, lane[i].Time, i + 1 < lane.Length ? lane[i + 1].Time : frames[^1].Time,
                    InputChannel.Button, HandTechnique.Rotation)
                    { Method = "converging-sweep", SweepFromNoteId = i == 0 ? null : lane[i - 1].Id });
        }
        var tracks = TechniqueVerification.Join(plan, ids, h => lanes[h], model);
        if (tracks == null) return null;
        var trial = TechniqueVerification.Replace(plan, tracks, added, model, token);
        return trial?.Diagnostics!.Movement.ProjectedCrossingSeconds <= plan.Diagnostics!.Movement.ProjectedCrossingSeconds
            ? trial : null;
    }

    private static HandFrame[] Press(PlannedStroke stroke, ChartPoint target) =>
        [new(stroke.Start, target, Fingers(target, InputChannel.Button)), new(stroke.End, target, [])];
}
