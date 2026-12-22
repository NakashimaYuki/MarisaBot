using static MaiPlay.Core.ContactTrajectoryCompiler;

namespace MaiPlay.Core;

/// <summary>双轨在屏内相遇时交接后半段；另一手长按时让划手绕过支点。</summary>
internal static class SlideClearance
{
    internal static HandPlan Improve(HandPlan plan, HumanMotionModel model, CancellationToken token)
    {
        bool Linked(int id) => plan.Diagnostics!.SlideConnections.Any(c => c.PreviousId == id || c.NextId == id);
        var mirrors = plan.Chart.Notes.Where(n => n.SlidePath?.Segments is [{ Shape: "s" or "z" or "pp" or "qq" }])
            .GroupBy(n => (n.StartPosition, End: Math.Round(n.EndTime, 7)));
        foreach (var group in mirrors)
        {
            if (group.Count() != 2 || group.Any(n => Linked(n.Id))) continue;
            var a = group.First();
            var b = group.Last();
            var shapes = (a.SlidePath!.Segments[0].Shape, b.SlidePath!.Segments[0].Shape);
            var loops = shapes is ("pp", "qq") or ("qq", "pp");
            if (loops)
            {
                // 两圈关于起点半径镜像，手只需各走本侧。错拍和已拆段的轨迹保留原解。
                if (Math.Abs(a.SlideStartTime - b.SlideStartTime) > 1e-7 ||
                    (a.EndPosition + b.EndPosition - 2 * a.StartPosition) % 8 != 0 ||
                    plan.Strokes.Count(s => s.NoteId == a.Id || s.NoteId == b.Id) > 2) continue;
            }
            else if (shapes is not (("s", "z") or ("z", "s")) || a.EndPosition != b.EndPosition) continue;
            // 提前入滑也可能抢走第二颗星头。两条滑轨本身全判时仍要检查头判。
            bool Affected(ChartNote n) => group.Any(s => n.Id == s.Id ||
                n is { Kind: NoteKind.Tap, IsStar: true } && n.Time == s.Time && n.StartPosition == s.StartPosition);
            var failed = plan.Errors.Any(e => Affected(e.Note));
            if (!failed && !loops) continue;
            token.ThrowIfCancellationRequested();
            if (Mirror(plan, a, b, loops, model, token) is { } proposal &&
                (failed || TechniqueVerification.LessOverlap(plan, proposal, a.Time, a.EndTime)))
                plan = proposal;
        }
        foreach (var error in plan.Errors)
        {
            var note = error.Note;
            if (note.SlidePath is not { IsWifi: false }) continue;
            token.ThrowIfCancellationRequested();
            if (!plan.Gaps.Any(g => g.NoteId == note.Id) || plan.Strokes.Any(s => s.NoteId == note.Id)) continue;
            if (Linked(note.Id))
            {
                plan = Uncross(plan, note, model, token) ?? plan;
                continue;
            }
            var overlaps = plan.Strokes.Where(s => s.Start < note.EndTime && s.End > note.SlideStartTime).Take(2).ToArray();
            if (overlaps is not [var old]) continue;
            var partner = plan.Chart.Notes[old.NoteId];
            var pair = partner.SlidePath is { IsWifi: false };
            if (pair)
            {
                if (Math.Abs(note.EndTime - partner.EndTime) > PlaybackSession.LogicStep ||
                    plan.Strokes.Count(s => s.NoteId == partner.Id) != 1 || Linked(partner.Id)) continue;
            }
            else if (partner.Kind is not (NoteKind.Hold or NoteKind.TouchHold) ||
                old.Start > note.SlideStartTime || old.End < note.EndTime) continue;

            var hand = old.Hand == HandSide.Right ? HandSide.Left : HandSide.Right;
            var moving = ContactFrames(SlidePoints(note, note.Duration), InputChannel.Touch, 0);
            var fixedTrack = plan.Replay.TrackFor(old.Hand)!;
            var obstacle = pair ? ContactFrames(SlidePoints(partner, partner.Duration), InputChannel.Touch, 0) :
                fixedTrack.Frames.Where(f => f.Time >= old.Start && f.Time <= old.End).ToArray();
            var collisions = model.AnalyzeCollisions(moving, obstacle);
            if (collisions.Intervals.Count == 0) continue;

            // 预留斜掌的横向空间。实体半径、触摸半径和最终连续碰撞检查不变。
            var gap = Math.Sqrt(2) * collisions.RequiredSeparationMillimeters / model.Geometry.JudgementRadiusMillimeters;
            var sign = hand == HandSide.Left ? -1 : 1;
            var at = collisions.Intervals[0].ClosestTime;
            var start = Math.Max(note.SlideStartTime, partner.SlideStartTime);
            if (pair && (at <= start || at >= Math.Min(note.EndTime, partner.EndTime))) continue;
            var first = pair ? Exchange(moving, obstacle, at, sign, gap) :
                Bypass(moving, obstacle, collisions.Intervals, sign, gap);
            var second = pair ? Exchange(obstacle, moving, at, -sign, gap) : obstacle;
            if (model.HasCollision(first, second)) continue;

            // 同尾的独立慢双轨才尝试清前段。留出约一判定半径的尾段，
            // 两手同时收回。连接段、不同步的尾拍和长按绕行保持连续。
            if (pair && note.SlidePath.Segments.Count == 1 && partner.SlidePath!.Segments.Count == 1 &&
                !note.IsHeadless && !partner.IsHeadless)
            {
                var radiusTime = model.Geometry.JudgementRadiusMillimeters / model.PreferredSpeedMillimetersPerSecond;
                var rate = radiusTime * Math.Max(note.SlidePath.Length / note.Duration, partner.SlidePath.Length / partner.Duration);
                var resume = note.EndTime - radiusTime / rate;
                var slack = 6 * radiusTime + model.PreferredStrikeIntervalSeconds;
                if (rate <= .5 && resume > at && resume < Math.Min(note.EndTime, partner.EndTime) &&
                    (resume - start) * (1 - rate) >= slack &&
                    TryRoute(rate, resume) is { } prepared)
                {
                    plan = prepared;
                    continue;
                }
            }
            plan = TryRoute() ?? plan;

            HandPlan? TryRoute(double rate = 1, double resume = double.PositiveInfinity)
            {
                var assigned = new List<PlannedStroke>();
                double Early(double time) => time <= start ? time : start + rate * (time - start);
                HandFrame[] Route(HandFrame[] path, HandSide side, int beginId, int endId)
                {
                    var begin = new PlannedStroke(beginId, side, path[0].Time, path[^1].Time, InputChannel.Touch,
                        HandTechnique.Slide) { Method = "slide-clearance" };
                    if (!pair)
                    {
                        assigned.Add(begin);
                        return path;
                    }
                    assigned.Add(begin with { End = Early(at) });
                    var finish = begin with { Start = Early(at), NoteId = endId };
                    if (rate == 1)
                    {
                        assigned.Add(finish);
                        return path;
                    }

                    var cut = Array.FindIndex(path, f => f.Time >= resume);
                    var prefix = path[..(cut + 1)].Select(f => f with { Time = Early(f.Time) }).ToArray();
                    prefix[^1] = prefix[^1] with { Contacts = [] };
                    assigned.Add(finish with { End = prefix[^1].Time, Method = "slide-prepare" });
                    assigned.Add(finish with { Start = path[cut].Time, Method = "slide-resume" });
                    return [.. prefix, .. path[cut..]];
                }

                var a = FanSweep.Join(plan.Replay.TrackFor(hand), plan.Strokes.Where(s => s.Hand == hand), [],
                    Route(first, hand, note.Id, old.NoteId), model);
                if (a == null) return null;
                var b = pair ? FanSweep.Join(fixedTrack, plan.Strokes.Where(s => s.Hand == old.Hand && s != old),
                    [old], Route(second, old.Hand, old.NoteId, note.Id), model) : fixedTrack;
                if (b == null) return null;
                bool Waiting(IReadOnlyList<SlideTrace> trace) => assigned.Where(s => s.Method == "slide-resume").All(s =>
                    trace.LastOrDefault(t => t.NoteId == s.NoteId && t.Time < s.Start)?.RemainingAreas is 1 or 2 &&
                    trace.FirstOrDefault(t => t.NoteId == s.NoteId && t.RemainingAreas == 0)?.Time <= s.End + PlaybackSession.LogicStep);
                return TechniqueVerification.Replace(plan, hand == HandSide.Left ? [a, b] : [b, a], assigned, model,
                    token, acceptTrace: rate < 1 ? Waiting : null);
            }
        }
        return plan;
    }

    // 纵向已有距离 y 时，g - y²/(2g) 是圆弧 sqrt(g²-y²) 的平滑上界。
    // 交接后各取对方的轨迹，横向只补不足的那半份，让两手留在各自一边。
    private static HandFrame[] Exchange(HandFrame[] path, HandFrame[] partner, double at, int sign, double gap) =>
        path.Select(f =>
        {
            var p = f.Position;
            var q = HumanMotionModel.PositionAt(partner, f.Time);
            if (f.Time > at) (p, q) = (q, p);
            var y = q.Y - p.Y;
            var space = Math.Max(0, gap - y * y / (2 * gap));
            var offset = Math.Max(0, space - sign * (p.X - q.X)) / 2;
            return f with { Position = new(p.X + sign * offset, p.Y) };
        }).ToArray();

    // 长按不移动。根据划手进出冲突区的方向，沿更靠本手一侧的法线绕开。
    private static HandFrame[] Bypass(HandFrame[] path, HandFrame[] anchor,
        IReadOnlyList<HandCollisionInterval> conflicts, int sign, double gap)
    {
        var result = path.ToArray();
        foreach (var hit in conflicts)
        {
            var from = HumanMotionModel.PositionAt(path, hit.StartTime);
            var to = HumanMotionModel.PositionAt(path, hit.EndTime);
            var length = from.DistanceTo(to);
            if (length < 1e-8) continue;
            var normal = new ChartPoint((from.Y - to.Y) / length, (to.X - from.X) / length);
            if (sign * normal.X < 0) normal = new(-normal.X, -normal.Y);
            var margin = hit.EndTime - hit.StartTime;
            for (var i = 0; i < result.Length; i++)
            {
                var frame = result[i];
                if (frame.Time < hit.StartTime - margin || frame.Time > hit.EndTime + margin) continue;
                var p = frame.Position;
                var q = HumanMotionModel.PositionAt(anchor, frame.Time);
                var cross = (p.X - q.X) * normal.Y - (p.Y - q.Y) * normal.X;
                var along = (p.X - q.X) * normal.X + (p.Y - q.Y) * normal.Y;
                var offset = Math.Max(0, gap - cross * cross / (2 * gap) - along);
                result[i] = frame with { Position = new(p.X + normal.X * offset, p.Y + normal.Y * offset) };
            }
        }
        return result;
    }

    // 双手在交会处各留在原侧。S/Z 按原拍折返，镜像双圈按偏好速度一起入滑。
    private static HandPlan? Mirror(HandPlan plan, ChartNote a, ChartNote b, bool loops, HumanMotionModel model, CancellationToken token)
    {
        var p = a.SlidePath!;
        var q = b.SlidePath!;
        var start = Math.Max(a.SlideStartTime, b.SlideStartTime);
        var end = Math.Min(a.EndTime, b.EndTime);
        if (loops) start = Math.Max(start, end - p.Length * model.Geometry.JudgementRadiusMillimeters /
            model.PreferredSpeedMillimetersPerSecond);
        var count = (int)Math.Ceiling((end - start) * PlaybackSession.LogicHz);
        if (count < 2) return null;
        var radial = SlidePath.ButtonPosition(a.StartPosition);
        var side = new ChartPoint(Math.Abs(radial.Y), -radial.X * Math.Sign(radial.Y));
        // 两掌相向时拇指会越过掌心碰撞圆，离屏等拍和接轨也要留足指端空间。
        var gap = Math.Max(PalmHalfLength, model.HandBodyRadiusMillimeters / model.Geometry.JudgementRadiusMillimeters);
        var left = new HandFrame[count + 1];
        var right = new HandFrame[count + 1];
        for (var i = 0; i <= count; i++)
        {
            var t = (double)i / count;
            var u = loops ? p.PointAtDistance(t) : p.PointAt(t);
            var v = loops ? q.PointAtDistance(t) : q.PointAt(t);
            var mid = ChartPoint.Lerp(u, v, .5);
            var width = Math.Max(gap, u.DistanceTo(v) / 2);
            HandFrame Frame(int sign)
            {
                var point = new ChartPoint(mid.X + sign * width * side.X, mid.Y + sign * width * side.Y);
                return new(start + t * (end - start), point, i == count ? [] :
                    Contacts(point, InputChannel.Touch, ContactProfile.Palm));
            }
            left[i] = Frame(-1);
            right[i] = Frame(1);
        }
        var tracks = TechniqueVerification.Join(plan, new HashSet<int> { a.Id, b.Id },
            h => h == HandSide.Left ? left : right, model);
        if (tracks == null) return null;
        var first = loops ? p.PointAtDistance(.5) : p.PointAt(.25);
        if (first.X * side.X + first.Y * side.Y > 0) (a, b) = (b, a);
        var method = loops ? "mirror-loops" : "fold-across";
        return TechniqueVerification.Replace(plan, tracks, [
            new(a.Id, HandSide.Left, start, end, InputChannel.Touch, HandTechnique.Slide) { Method = method },
            new(b.Id, HandSide.Right, start, end, InputChannel.Touch, HandTechnique.Slide) { Method = method }
        ], model, token);
    }

    // 前一对弧线已经把两手带到对侧。保留各自的落点，用分开的两条近直线回到本侧。
    private static HandPlan? Uncross(HandPlan plan, ChartNote note, HumanMotionModel model, CancellationToken token)
    {
        var notes = plan.Chart.Notes;
        var pair = plan.Diagnostics!.SlideConnections.Where(c => Math.Abs(c.Time - note.SlideStartTime) < 1e-7)
            .Select(c => (Before: notes[c.PreviousId], After: notes[c.NextId])).OrderBy(c =>
                SlidePath.ButtonPosition(c.Before.StartPosition).X).ToArray();
        if (pair.Length != 2 || !pair.Any(c => c.After == note) ||
            pair.Any(c => c.Before.SlidePath!.Segments is not [{ Shape: ">" or "<" }] ||
                c.After.SlidePath!.Segments is not [{ Shape: "-" }] || c.Before.StartPosition != c.After.EndPosition) ||
            pair[0].After.StartPosition != pair[1].After.EndPosition ||
            Math.Abs(pair[0].After.EndTime - pair[1].After.EndTime) > 1e-7) return null;
        var ids = pair.SelectMany(c => new[] { c.Before.Id, c.After.Id }).ToHashSet();
        var actions = new List<PlannedStroke>();
        var sides = new Dictionary<HandSide, HandFrame[]>();
        var gap = Math.Sqrt(2) * model.HandBodyRadiusMillimeters / model.Geometry.JudgementRadiusMillimeters;
        foreach (var (before, after) in pair)
        {
            var hand = before == pair[0].Before ? HandSide.Left : HandSide.Right;
            var prev = plan.Strokes.FirstOrDefault(s => s.NoteId == before.Id && s.Hand == hand);
            if (prev == null) return null;
            var offset = prev.Start - before.SlideStartTime;
            var middle = prev.Start + before.Duration;
            var first = SlidePoints(before, before.Duration).SkipLast(1).Select(p => p with { Time = p.Time + offset });
            var axis = SlidePath.ButtonPosition(after.StartPosition);
            var count = Math.Max(2, (int)Math.Ceiling(after.Duration * PlaybackSession.LogicHz));
            var last = Enumerable.Range(0, count + 1).Select(i =>
            {
                var t = (double)i / count;
                var v = after.SlidePath!.PointAtDistance(t);
                var delta = gap * Math.Sin(t * Math.PI);
                return new ContactPoint(middle + after.Duration * t, new(v.X - axis.Y * delta, v.Y + axis.X * delta));
            });
            sides[hand] = ContactFrames(first.Concat(last).ToArray(), InputChannel.Touch, 0);
            actions.Add(prev with { End = middle, FullPath = null });
            actions.Add(new(after.Id, hand, middle, middle + after.Duration, InputChannel.Touch, HandTechnique.Slide)
                { Method = "uncross" });
        }
        var tracks = TechniqueVerification.Join(plan, ids, h => sides[h], model);
        return tracks == null ? null : TechniqueVerification.Replace(plan, tracks, actions, model, token);
    }
}
