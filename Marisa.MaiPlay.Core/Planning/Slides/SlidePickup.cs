using static MaiPlay.Core.ContactTrajectoryCompiler;

namespace MaiPlay.Core;

/// <summary>起滑触摸抢走同位外键时，给复打留出时间，再由复打手或原划手带走滑轨。</summary>
internal static class SlidePickup
{
    internal static HandPlan Improve(HandPlan plan, HumanMotionModel model, CancellationToken token)
    {
        if (plan.IsDxScoreMax) return plan;
        var errors = PlannerTimingFeedback.EarlyButtonContacts(plan).GroupBy(e => e.Action.NoteId);
        foreach (var group in errors)
        {
            token.ThrowIfCancellationRequested();
            var slide = plan.Chart.Notes[group.Key];
            var head = group.FirstOrDefault(e => e.Button.Kind == NoteKind.Tap &&
                e.Button.StartPosition == slide.StartPosition).Button;
            if (head is null || !plan.Errors.Any(e => e.Note.Id == head.Id)) continue;
            var diagnostics = plan.Diagnostics!;
            if (diagnostics.SlideConnections.Any(c => c.PreviousId == slide.Id || c.NextId == slide.Id) ||
                diagnostics.CoveredDemands.Any(c => c.ActionDemandIds.Contains(slide.Id))) continue;
            var old = group.First().Action;
            var strike = plan.Strokes.FirstOrDefault(s => s.NoteId == head.Id && s.Channel == InputChannel.Button);
            if (strike == null || plan.Strokes.Count(s => s.NoteId == slide.Id) != 1) continue;

            var original = plan.Replay.TrackFor(old.Hand)!;
            var path = original.Frames.Where(f => f.Time >= old.Start && f.Time <= old.End).ToArray();
            if (path.Length < 2 || path[0].Time != old.Start || path[^1].Time != old.End ||
                path[^1].Contacts.Count != 0) continue;
            var affected = group.Select(e => e.Button.Id).ToHashSet();
            foreach (var hand in new[] { strike.Hand, old.Hand }.Distinct())
            {
                if (TryPickup(plan, old, path, hand, strike, model, token, affected) is not { } result) continue;
                plan = result;
                break;
            }
        }
        return plan;
    }

    // 起点的外键还在长按时，空手可以从内侧接走星，省去守手在几毫秒内从指腹切到掌心的动作。
    internal static HandPlan FromHold(HandPlan plan, HumanMotionModel model, CancellationToken token)
    {
        var notes = plan.Chart.Notes;
        var holds = notes.Where(n => n.Kind == NoteKind.Hold).ToLookup(n => n.StartPosition);
        var diagnostics = plan.Diagnostics!;
        foreach (var note in notes.Where(n => n.SlidePath is { IsWifi: false }))
        {
            var held = holds[note.StartPosition].FirstOrDefault(h => h.Time < note.SlideStartTime &&
                h.EndTime > note.SlideStartTime + PlaybackSession.LogicStep);
            if (held == null || plan.Strokes.Where(s => s.NoteId == held.Id).ToArray() is not
                [{ Channel: InputChannel.Button, Technique: HandTechnique.Strike, SweepFromNoteId: null } guard] ||
                plan.Strokes.Where(s => s.NoteId == note.Id).ToArray() is not [{ Technique: HandTechnique.Slide } old] ||
                old.Start <= note.SlideStartTime + PlaybackSession.LogicStep ||
                diagnostics.SlideConnections.Any(c => c.PreviousId == note.Id || c.NextId == note.Id)) continue;
            token.ThrowIfCancellationRequested();
            var ids = new HashSet<int> { held.Id, note.Id };
            if (!TechniqueVerification.SelfContained(plan, ids)) continue;
            var home = plan.Replay.TrackFor(guard.Hand)!.Frames.Where(f => f.Time >= guard.Start && f.Time <= guard.End).ToArray();
            if (home is not [var down, var up] || down.Position != up.Position || up.Contacts.Count != 0) continue;
            var hand = guard.Hand == HandSide.Left ? HandSide.Right : HandSide.Left;
            var hold = guard with { End = held.EndTime };
            var slide = old with { Hand = hand, Start = note.SlideStartTime, End = note.EndTime, FullPath = null,
                Method = "slide-pickup" };
            var points = SlidePoints(note, note.Duration);
            var radius = down.Position.DistanceTo(default) -
                2 * model.HandBodyRadiusMillimeters / model.Geometry.JudgementRadiusMillimeters;
            if (radius <= 0) continue;
            // 只在起点附近往内收。离开守手一掌宽后回到谱面轨道，不缩小手的碰撞半径。
            var start = points[0].Position;
            for (var i = 0; i < points.Length; i++)
            {
                var point = points[i];
                var away = point.Position.DistanceTo(start);
                var scale = Math.Min(1, radius + (1 - radius) * away * away);
                points[i] = point with { Position = ChartPoint.Lerp(default, point.Position, scale) };
            }
            points[^1] = points[^1] with { Time = slide.End };
            var entry = ContactFrames(points, InputChannel.Touch, 0);
            var tracks = TechniqueVerification.Join(plan, ids, h => h == guard.Hand ?
                [down, up with { Time = hold.End }] : entry, model);
            if (tracks != null && TechniqueVerification.Replace(plan, tracks, [hold, slide], model, token) is { } result)
                plan = result;
        }
        return plan;
    }

    private static HandPlan? TryPickup(HandPlan plan, PlannedStroke old, HandFrame[] path, HandSide hand,
        PlannedStroke strike, HumanMotionModel model, CancellationToken token, IReadOnlySet<int> affected)
    {
        var track = plan.Replay.TrackFor(hand)!;
        var keep = plan.Strokes.Where(s => s.Hand == hand && s.NoteId != old.NoteId).ToArray();
        var before = keep.LastOrDefault(s => s.End <= strike.End);
        var next = keep.FirstOrDefault(s => s.Start >= strike.End);
        // 先给下一动作留足离屏位移时间。末端与后续 A 区相邻时，一起核验它们的按下时刻。
        double Travel(ChartPoint a, ChartPoint b, double speed) => Math.Max(1,
            Math.Ceiling(model.Geometry.DistanceMillimeters(a, b) / speed * PlaybackSession.LogicHz)) * PlaybackSession.LogicStep;
        var separate = hand != strike.Hand;
        var start = separate ? plan.Chart.Notes[strike.NoteId].Time + PlaybackSession.LogicStep :
            strike.End + PlaybackSession.LogicStep;
        HandFrame? wait = null;
        if (before != null)
        {
            var from = HumanMotionModel.PositionAt(track.Frames, before.End);
            // 两手同位时，外键手先准备，内屏手留在上一个落点，等到必须出发时再进场。
            var travel = Travel(from, path[0].Position, separate ?
                model.MaxSpeedMillimetersPerSecond : model.PreferredSpeedMillimetersPerSecond);
            start = Math.Max(start, before.End + travel);
            if (separate && start - travel >= before.End + PlaybackSession.LogicStep)
                wait = new(start - travel, from, []);
        }
        var end = start + (old.End - old.Start);
        if (next != null)
        {
            var to = HumanMotionModel.PositionAt(track.Frames, next.Start);
            var limit = next.Start - Travel(path[^1].Position, to, model.MaxSpeedMillimetersPerSecond);
            end = affected.Contains(next.NoteId) ? limit : Math.Min(end, limit);
        }
        if (end <= start + PlaybackSession.LogicStep) return null;
        var scale = (end - start) / (old.End - old.Start);
        var frames = path.Select(f => f with { Time = start + (f.Time - old.Start) * scale }).ToArray();
        frames[^1] = frames[^1] with { Time = end };
        if (wait != null) frames = [wait, .. frames];
        var pickup = FanSweep.Join(track, keep, hand == old.Hand ? [old] : [], frames, model);
        if (pickup == null) return null;
        var other = plan.Tracks.SingleOrDefault(t => t.Hand != hand);
        if (other == null) return null;
        if (old.Hand != hand)
        {
            // 原手留在前一拍附近，等到需要出发再直达下一拍。
            var remaining = plan.Strokes.Where(s => s.Hand == old.Hand && s.NoteId != old.NoteId).ToArray();
            var last = remaining.LastOrDefault(s => s.End <= old.Start);
            if (last == null) return null;
            var rest = HumanMotionModel.PositionAt(other.Frames, last.End);
            other = FanSweep.Join(other, remaining, [old], [new(old.Start, rest, [])], model);
            if (other == null) return null;
        }
        HandTrack[] tracks = hand == HandSide.Left ? [pickup, other] : [other, pickup];
        var added = old with { Hand = hand, Start = start, End = end, Method = "slide-pickup" };
        return TechniqueVerification.Replace(plan, tracks, [added], model, token, affected);
    }
}
