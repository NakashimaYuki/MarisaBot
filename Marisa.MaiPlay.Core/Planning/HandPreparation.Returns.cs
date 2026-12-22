namespace MaiPlay.Core;

internal static partial class HandPreparation
{
    // 两拍之间仍穿过另一条手臂时，在原接触之间补一条平滑侧弧。整曲复核不能新增任何重叠帧。
    internal static HandPlan ClearReturns(HandPlan plan, HumanMotionModel model, CancellationToken token)
    {
        if (plan.Tracks.Count != 2) return plan;
        var before = PlayerMotion.ForReplay(plan.Replay);
        var changes = new List<Change>();
        foreach (var track in plan.Tracks)
        {
            var frames = track.Frames;
            token.ThrowIfCancellationRequested();
            for (var i = 1; i < frames.Count; i++)
            {
                if (frames[i].Contacts.Count > 0 || frames[i - 1].Contacts.Count == 0) continue;
                var next = i + 1;
                while (next < frames.Count && frames[next].Contacts.Count == 0) next++;
                if (next == frames.Count) break;
                var start = frames[i].Time;
                var end = frames[next].Time;
                // 长空档仍按原计划回正，不能为躲一帧而把整段休息改成长距离缓移。
                if (end - start < 2 * PlaybackSession.LogicStep || end - start > PlayerMotion.FocusWindow) continue;
                for (var tick = (long)Math.Ceiling(start * PlaybackSession.LogicHz); tick * PlaybackSession.LogicStep < end; tick++)
                {
                    if (!PlayerMotion.Overlap(before.At(tick * PlaybackSession.LogicStep))) continue;
                    token.ThrowIfCancellationRequested();
                    var change = new Change(track.Hand, i, next, start, end, [], true);
                    if (TryArc(change, track) is { } improved) changes.Add(improved);
                    break;
                }
                i = next - 1;
            }
        }
        if (changes.Count == 0) return plan;
        var tracks = plan.Tracks.Select(track => Apply(track, changes)).ToArray();
        var movement = model.Analyze(tracks, plan.Strokes);
        if (!movement.SatisfiesMotionConstraints || movement.ProjectedCrossingSeconds >
            plan.Diagnostics!.Movement.ProjectedCrossingSeconds + PlaybackSession.LogicStep) return plan;
        if (tracks.Sum(t => (t.Frames[^1].Time - t.Frames[0].Time) * PlaybackSession.LogicHz +
            t.Frames.Count + 1) > HandReplay.MaximumSamples) return plan;
        var replay = new HandReplay(tracks, plan.Replay);
        if (!replay.Events.SequenceEqual(plan.Replay.Events)) return plan;
        var after = PlayerMotion.ForReplay(replay);
        if (changes.Any(c => Interferes(c, before, after))) return plan;
        var begin = tracks.Min(t => t.Frames[0].Time);
        var until = tracks.Max(t => t.Frames[^1].Time);
        for (var tick = (long)Math.Ceiling(begin * PlaybackSession.LogicHz); tick * PlaybackSession.LogicStep < until; tick++)
        {
            var t = tick * PlaybackSession.LogicStep;
            if (PlayerMotion.Overlap(after.At(t)) && !PlayerMotion.Overlap(before.At(t))) return plan;
        }
        return plan with { Tracks = tracks, Replay = replay, Diagnostics = plan.Diagnostics with { Movement = movement } };

        Change? TryArc(Change c, HandTrack track)
        {
            var a = track.Frames[c.Release];
            var b = track.Frames[c.Next];
            var span = c.End - c.Start;
            var max = model.MaxSpeedMillimetersPerSecond / model.Geometry.JudgementRadiusMillimeters;
            var room = span * max - a.Position.DistanceTo(b.Position);
            var radius = model.HandBodyRadiusMillimeters / model.Geometry.JudgementRadiusMillimeters;
            if (room < radius) return null;
            var side = track.Hand == HandSide.Left ? -1 : 1;
            Change? best = null;
            var remaining = int.MaxValue;
            foreach (var size in new[] { radius, PlayerMotion.PalmLength + ArmPose.FingerLength })
            foreach (var offset in new ChartPoint[] { new(side, 0), new(0, 1), new(0, -1), new(-side, 0) })
            {
                var air = new List<HandFrame>();
                var previous = a;
                var valid = true;
                for (var tick = (long)Math.Floor(c.Start * PlaybackSession.LogicHz) + 1; tick * PlaybackSession.LogicStep < c.End; tick++)
                {
                    var time = tick * PlaybackSession.LogicStep;
                    if (time <= c.Start) continue;
                    var u = (time - c.Start) / span;
                    var p = ChartPoint.Lerp(a.Position, b.Position, PlayerMotion.Ease(u, .5));
                    var weight = 16 * u * u * (1 - u) * (1 - u) * size;
                    var point = new ChartPoint(p.X + offset.X * weight, p.Y + offset.Y * weight);
                    if (point.DistanceTo(previous.Position) > max * (time - previous.Time)) { valid = false; break; }
                    air.Add(previous = new(time, point, []));
                }
                if (!valid || b.Position.DistanceTo(previous.Position) > max * (c.End - previous.Time)) continue;
                var trial = c with { Air = air.ToArray() };
                var candidate = plan.Tracks.Select(t => t == track ? Apply(t, [trial]) : t).ToArray();
                var local = new PlayerMotion(candidate, c.Start - PlayerMotion.FocusWindow, c.End + PlayerMotion.FocusWindow);
                if (Interferes(trial, before, local)) continue;
                var hits = 0;
                for (var tick = (long)Math.Ceiling(c.Start * PlaybackSession.LogicHz); tick < c.End * PlaybackSession.LogicHz; tick++)
                    if (PlayerMotion.Overlap(local.At(tick * PlaybackSession.LogicStep))) hits++;
                if (hits >= remaining) continue;
                var motion = model.Analyze(candidate, plan.Strokes);
                if (!motion.SatisfiesMotionConstraints || motion.ProjectedCrossingSeconds >
                    plan.Diagnostics!.Movement.ProjectedCrossingSeconds + PlaybackSession.LogicStep) continue;
                if (hits == 0) return trial;
                best = trial;
                remaining = hits;
            }
            return best;
        }
    }

    private static HandTrack Apply(HandTrack track, List<Change> changes)
    {
        var frames = new List<HandFrame>();
        var index = 0;
        foreach (var c in changes.Where(c => c.Hand == track.Hand))
        {
            while (index <= c.Release) frames.Add(track.Frames[index++]);
            frames.AddRange(c.Air);
            index = c.Next;
        }
        frames.AddRange(track.Frames.Skip(index));
        return new(track.Hand, frames);
    }
}
