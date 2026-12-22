using static MaiPlay.Core.ContactTrajectoryCompiler;

namespace MaiPlay.Core;

/// <summary>按住一个感应区时，用同一掌面短距离滚向相邻 Touch，再回到原来的落点。</summary>
internal static class AnchoredTouch
{
    internal static HandPlan Improve(HandPlan plan, HumanMotionModel model, CancellationToken token)
    {
        if (plan.Gaps.Count == 0) return plan;
        foreach (var hold in plan.Strokes.Where(s => plan.Chart.Notes[s.NoteId].Kind == NoteKind.TouchHold))
        {
            token.ThrowIfCancellationRequested();
            var targets = plan.Gaps.Select(g => plan.Chart.Notes[g.NoteId])
                .Where(n => n.Kind == NoteKind.Touch && n.Time > hold.Start && n.Time < hold.End)
                .OrderBy(n => n.Time).ToArray();
            if (targets.Length == 0)
                targets = plan.Gaps.Select(g => plan.Chart.Notes[g.NoteId])
                    .Where(n => n.Kind == NoteKind.TouchHold && n.Time > hold.Start && n.EndTime <= hold.End)
                    .OrderBy(n => n.Time).ToArray();
            if (targets.Length == 0) continue;
            var track = plan.Replay.TrackFor(hold.Hand)!;
            var frames = track.Frames;
            var first = frames.TakeWhile(f => f.Time < hold.Start).Count();
            // 只替换原地保持的掌面，中间已有动作或指尖手形时保留原计划。
            if (first + 1 >= frames.Count || frames[first].Time != hold.Start || frames[first + 1].Time != hold.End ||
                frames[first].Position != frames[first + 1].Position ||
                frames[first].Contacts is not [{ Id: "palm", Channel: InputChannel.Touch } palm]) continue;

            var area = plan.Chart.Notes[hold.NoteId].TouchArea;
            var points = targets[0].Kind == NoteKind.TouchHold
                ? Bridge(frames[first], frames[first + 1], targets, model)
                : Roll(frames[first], frames[first + 1], palm, area, targets, model);
            if (points.Count == 2) continue;
            var local = new HandReplay([new(hold.Hand, points)]).Events;
            var pivot = local.FirstOrDefault(e => e.Area == area && e.IsDown);
            if (pivot == null || local.Any(e => e.Source == pivot.Source && e.Area == area &&
                !e.IsDown && e.Time < hold.End)) continue;
            var probe = new DemandCoverageProbe(plan.Chart);
            var covered = targets.Where(n => probe.IsCoveredByInputs(n, local)).Select(n => n.Id).ToHashSet();
            if (covered.Count == 0) continue;

            var replacement = track with { Frames = [.. frames.Take(first), .. points, .. frames.Skip(first + 2)] };
            var tracks = plan.Tracks.Select(t => t.Hand == hold.Hand ? replacement : t).ToArray();
            if (TechniqueVerification.Replace(plan, tracks, [hold with { Method = "anchored-touch" }],
                model, token, covered) is not { } improved) continue;
            var diagnostics = improved.Diagnostics!;
            var coverage = diagnostics.CoveredDemands.Concat(covered.Select(id => new CoveredDemand(id, [hold.NoteId])))
                .OrderBy(c => c.DemandId).ToArray();
            plan = improved with { Diagnostics = diagnostics with { CoveredDemands = coverage } };
        }
        return plan;
    }

    // 先落掌保持原区，到邻区长按出现时再展开掌面。以原掌根作支点，最长触距沿用横掌。
    private static List<HandFrame> Bridge(HandFrame start, HandFrame end, ChartNote[] targets, HumanMotionModel model)
    {
        var time = targets[0].Time;
        var group = targets.TakeWhile(n => n.Time == time).ToArray();
        var centres = group.Select(n => TouchCentre(n.TouchArea)).ToArray();
        var centre = new ChartPoint(centres.Average(p => p.X), centres.Average(p => p.Y));
        var distance = start.Position.DistanceTo(centre);
        if (distance < PalmRadius) return [start, end];
        var axis = new ChartPoint((centre.X - start.Position.X) / distance, (centre.Y - start.Position.Y) / distance);
        var mid = ChartPoint.Lerp(start.Position, centre, Math.Min(.5, PalmHalfLength / distance));
        var travel = model.Geometry.DistanceMillimeters(start.Position, mid) / model.PreferredSpeedMillimetersPerSecond;
        var release = group.Max(n => n.EndTime);
        if (time - travel <= start.Time || release + travel >= end.Time) return [start, end];
        var open = new HandFrame(time, mid, Contacts(mid, InputChannel.Touch, ContactProfile.Palm, axis));
        return [start, start with { Time = time - travel }, open, open with { Time = release },
            start with { Time = release + travel }, end];
    }

    private static List<HandFrame> Roll(HandFrame start, HandFrame end, HandContact palm, string held,
        ChartNote[] targets, HumanMotionModel model)
    {
        var frames = new List<HandFrame> { start };
        var beats = targets.GroupBy(n => n.Time).ToArray();
        for (var i = 0; i < beats.Length; i++)
        {
            var time = beats[i].Key;
            var next = i + 1 < beats.Length ? beats[i + 1].Key : end.Time;
            var room = Math.Min(model.PreferredStrikeIntervalSeconds,
                Math.Min(time - frames[^1].Time, next - time)) / 2;
            if (room < PlaybackSession.LogicStep ||
                RollTarget(start.Position, palm, held, beats[i].ToArray()) is not { } tip) continue;

            // 每一拍回到原位，给下一拍同区的再次按下留出释放边沿。
            if (time - room > frames[^1].Time) frames.Add(start with { Time = time - room });
            frames.Add(start with { Time = time, Position = tip });
            frames.Add(start with { Time = time + room });
        }
        frames.Add(end);
        return frames;
    }

    private static ChartPoint? RollTarget(ChartPoint home, HandContact palm, string held, ChartNote[] touches)
    {
        var resting = ContactMapper.AreasAt(palm.Channel, home, palm.Radius);
        var centres = touches.Select(n => TouchCentre(n.TouchArea)).ToArray();
        var centre = new ChartPoint(centres.Average(p => p.X), centres.Average(p => p.Y));
        var distance = home.DistanceTo(centre);
        if (distance < 1e-8) return null;
        // 原本已经压住目标区时先反向滚开，回到原位时产生按下边沿。
        var sign = touches.All(n => resting.Contains(n.TouchArea)) ? -1 : 1;
        ChartPoint? best = null;
        var count = 0;
        foreach (var reach in new[] { .5, 1, 1.5, 2 })
        {
            var tip = ChartPoint.Lerp(home, centre, sign * reach * palm.Radius / distance);
            // 起点和最远处的掌面共用同一个支点，直线往返期间该点始终按住长条。
            var pivot = ChartPoint.Lerp(home, tip, .5);
            if (!ContactMapper.AreasAt(palm.Channel, pivot, 0).Contains(held)) continue;
            var areas = ContactMapper.AreasAt(palm.Channel, tip, palm.Radius);
            var hits = touches.Count(n => areas.Contains(n.TouchArea) != resting.Contains(n.TouchArea));
            if (hits <= count) continue;
            best = tip;
            count = hits;
            if (count == touches.Length) break;
        }
        return best;
    }
}
