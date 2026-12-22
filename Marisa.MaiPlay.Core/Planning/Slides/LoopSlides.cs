using static MaiPlay.Core.ContactTrajectoryCompiler;

namespace MaiPlay.Core;

/// <summary>同尾时刻的双回环。两手从两边清掉交会处，离屏等拍后再沿两侧收尾。</summary>
internal static class LoopSlides
{
    internal static HandPlan Improve(HandPlan plan, HumanMotionModel model, CancellationToken token)
    {
        var linked = plan.Diagnostics!.SlideConnections.SelectMany(c => new[] { c.PreviousId, c.NextId }).ToHashSet();
        var groups = plan.Chart.Notes.Where(n => n.SlidePath?.Segments.Any(s => s.Shape is "pp" or "qq") == true)
            .GroupBy(n => Math.Round(n.EndTime, 7));
        foreach (var group in groups)
        {
            if (group.Count() != 2 || group.Any(n => linked.Contains(n.Id))) continue;
            var a = group.First();
            var b = group.Last();
            var p = a.SlidePath!;
            var q = b.SlidePath!;
            if (p.Segments.Count == 1 && q.Segments.Count == 1 &&
                p.Segments[0].Shape != q.Segments[0].Shape &&
                Math.Abs(a.StartPosition - b.StartPosition) == 4 && a.EndPosition == b.EndPosition)
            {
                token.ThrowIfCancellationRequested();
                plan = CommonLoop(plan, a, b, model, token) ?? plan;
                continue;
            }
            if (!plan.Errors.Any(e => group.Contains(e.Note))) continue;
            var ring = p.Segments is [{ Shape: "pp" or "qq" }, { Shape: ">" or "<" } s] && s.Start == s.End &&
                q.Segments is [{ Shape: "pp" or "qq" }, { Shape: ">" or "<" } t] && t.Start == t.End &&
                s.Start == t.Start && s.Shape != t.Shape;
            var opposite = p.Segments.Count == 1 && q.Segments.Count == 1 && p.Segments[0].Shape == q.Segments[0].Shape &&
                Math.Abs(a.StartPosition - b.StartPosition) == 4 && Math.Abs(a.EndPosition - b.EndPosition) == 4;
            if (!ring && !opposite)
            {
                plan = Fork(plan, a, b, model, token) ?? plan;
                continue;
            }
            token.ThrowIfCancellationRequested();
            plan = Prepare(plan, a, b, ring, model, token) ?? plan;
        }
        return plan;
    }

    // 同向对径回环在圆心附近相遇两次。沿两个环心的连线分侧，掌缘经过中间的判定区。
    internal static HandPlan SeparateLoops(HandPlan plan, HumanMotionModel model, CancellationToken token)
    {
        var groups = plan.Chart.Notes.Where(n => n.SlidePath?.Segments is [{ Shape: "pp" or "qq" }])
            .GroupBy(n => Math.Round(n.EndTime, 7));
        foreach (var group in groups)
        {
            if (group.ToArray() is not [var a, var b] ||
                a.SlidePath!.Segments[0].Shape != b.SlidePath!.Segments[0].Shape ||
                Math.Abs(a.StartPosition - b.StartPosition) != 4 || Math.Abs(a.EndPosition - b.EndPosition) != 4 ||
                plan.Diagnostics!.SlideConnections.Any(c => group.Any(n => n.Id == c.PreviousId || n.Id == c.NextId))) continue;
            token.ThrowIfCancellationRequested();
            var failed = plan.Errors.Any(e => group.Contains(e.Note));
            plan = ParallelLoops(plan, a, b, failed, model, token) ?? plan;
        }
        return plan;
    }

    private static HandPlan? ParallelLoops(HandPlan plan, ChartNote a, ChartNote b, bool failed,
        HumanMotionModel model, CancellationToken token)
    {
        var ids = new HashSet<int> { a.Id, b.Id };
        if (!TechniqueVerification.SelfContained(plan, ids)) return null;
        var old = plan.Strokes.Where(s => ids.Contains(s.NoteId)).ToArray();
        if (old.Length > 2) return null;
        var start = Math.Max(a.SlideStartTime, b.SlideStartTime);
        var end = Math.Min(a.EndTime, b.EndTime);
        if (end - start <= PlaybackSession.LogicStep) return null;
        var from = Math.Min(start, old.Select(s => s.Start).DefaultIfEmpty(start).Min()) - PlayerMotion.FocusWindow;
        var until = end + PlayerMotion.FocusWindow;
        var count = (int)Math.Ceiling((end - start) * PlaybackSession.LogicHz);
        if (!failed)
        {
            var motion = PlayerMotion.ForReplay(plan.Replay);
            if (!Enumerable.Range((int)Math.Ceiling(start * PlaybackSession.LogicHz), count)
                .Any(i => PlayerMotion.Overlap(motion.At(i * PlaybackSession.LogicStep)))) return null;
        }
        var gap = Math.Max(model.HandBodyRadiusMillimeters / model.Geometry.JudgementRadiusMillimeters,
            (SlidePath.TouchPosition("B1").DistanceTo(default) + PalmRadius) / 2);
        if (SlidePath.ButtonPosition(a.StartPosition).X > 0) (a, b) = (b, a);
        var strokes = new List<PlannedStroke>();
        var tracks = TechniqueVerification.Join(plan, ids, hand =>
        {
            var note = hand == HandSide.Left ? a : b;
            var path = note.SlidePath!;
            var mid = path.PointAtDistance(.5);
            var axis = SlidePath.Polar(Math.Atan2(mid.Y, mid.X), 1);
            var points = new ContactPoint[count + 1];
            for (var i = 0; i <= count; i++)
            {
                var p = path.PointAtDistance((double)i / count);
                var shift = Math.Max(0, gap - p.X * axis.X - p.Y * axis.Y);
                points[i] = new(start + (end - start) * i / count, new(p.X + shift * axis.X, p.Y + shift * axis.Y));
            }
            strokes.Add(new(note.Id, hand, start, end, InputChannel.Touch, HandTechnique.Slide) { Method = "parallel-loops" });
            return ContactFrames(points, InputChannel.Touch, 0);
        }, model);
        if (tracks == null || TechniqueVerification.Replace(plan, tracks, strokes, model, token) is not { } proposal)
            return null;
        return failed || TechniqueVerification.LessOverlap(plan, proposal, from, until) ? proposal : null;
    }

    // 对径起滑、同尾的 pp/qq。两手清入口，一手先离开，让另一掌画完共用环，最后分侧收拢。
    private static HandPlan? CommonLoop(HandPlan plan, ChartNote a, ChartNote b, HumanMotionModel model,
        CancellationToken token)
    {
        var ids = new HashSet<int> { a.Id, b.Id };
        if (plan.Strokes.Count(s => ids.Contains(s.NoteId)) != 2 ||
            plan.Diagnostics!.CoveredDemands.Any(c => ids.Contains(c.DemandId) || c.ActionDemandIds.Any(ids.Contains))) return null;
        var start = Math.Max(a.SlideStartTime, b.SlideStartTime);
        var radiusTime = model.Geometry.JudgementRadiusMillimeters / model.PreferredSpeedMillimetersPerSecond;
        var tip = SlidePath.ButtonPosition(a.EndPosition);
        var axis = new ChartPoint(Math.Abs(tip.Y), -tip.X * Math.Sign(tip.Y));
        var gap = Math.Max(PalmHalfLength, model.HandBodyRadiusMillimeters / model.Geometry.JudgementRadiusMillimeters);
        var table = SlideJudgeTables.Get(SlidePath.GetTemplate(a.SlidePath!.Segments[0]).Name);
        var finish = a.EndTime - Math.Min(a.Duration, b.Duration) * table.TailConstant + PalmRadius * radiusTime;
        var resume = finish - radiusTime;
        if (resume - start < (Math.Max(a.SlidePath.Length, b.SlidePath!.Length) - 1) * radiusTime +
            model.PreferredStrikeIntervalSeconds) return null;
        var left = SlidePath.ButtonPosition(a.StartPosition).X < 0 ? a : b;
        var right = a == left ? b : a;
        foreach (var lead in new[] { a, b })
        {
            var actions = new List<PlannedStroke>();
            HandFrame[] Frames(HandSide hand)
            {
                var note = hand == HandSide.Left ? left : right;
                var path = note.SlidePath!;
                // 辅助手只走到 B 圈，主手留最后一个半径给补尾。
                var length = note == lead ? path.Length - 1 : 1 - SlidePath.TouchPosition("B1").DistanceTo(default);
                var duration = length * radiusTime;
                var count = Math.Max(2, (int)Math.Ceiling(duration * PlaybackSession.LogicHz));
                var arc = Enumerable.Range(0, count + 1).Select(i => new ContactPoint(start + duration * i / count,
                    path.PointAtDistance(length * i / (path.Length * count)))).ToArray();
                var offset = hand == HandSide.Left ? -gap : gap;
                var end = new ChartPoint(tip.X + axis.X * offset, tip.Y + axis.Y * offset);
                var tail = ContactFrames([new(resume, path.PointAtDistance(1 - 1 / path.Length)), new(finish, end)],
                    InputChannel.Touch, 0);
                actions.Add(new(note.Id, hand, start, start + duration, InputChannel.Touch, HandTechnique.Slide)
                    { Method = "slide-prepare" });
                actions.Add(new(note.Id, hand, resume, finish, InputChannel.Touch, HandTechnique.Slide)
                    { Method = "slide-resume" });
                return [.. ContactFrames(arc, InputChannel.Touch, 0), .. tail];
            }
            var tracks = TechniqueVerification.Join(plan, ids, Frames, model);
            if (tracks == null) continue;
            bool Waiting(IReadOnlyList<SlideTrace> trace) => ids.All(id =>
                trace.LastOrDefault(t => t.NoteId == id && t.Time < resume)?.RemainingAreas is 1 or 2);
            var result = TechniqueVerification.Replace(plan, tracks, actions, model, token, acceptTrace: Waiting);
            if (result != null && TechniqueVerification.LessOverlap(plan, result, Math.Min(a.Time, b.Time), a.EndTime))
                return result;
        }
        return null;
    }

    private static HandPlan? Prepare(HandPlan plan, ChartNote a, ChartNote b, bool ring, HumanMotionModel model,
        CancellationToken token)
    {
        var p = a.SlidePath!;
        var q = b.SlidePath!;
        var at = Math.Max(a.SlideStartTime, b.SlideStartTime);
        var radiusTime = model.Geometry.JudgementRadiusMillimeters / model.PreferredSpeedMillimetersPerSecond;
        var length = Math.Max(p.Length, q.Length);
        var duration = length * radiusTime;
        var free = a.EndTime - at - duration;
        if (free < model.PreferredStrikeIntervalSeconds) return null;
        // 同尾整圈在半圈处换手，反向分开的回环留一判定半径的尾巴。
        var cut = ring ? p.DistanceProgress((1 + p.SegmentWeights[0]) / 2) : 1 - 1 / length;
        if (cut <= 0 || cut >= 1) return null;
        var start = ring ? at : at + free / 2;
        var resume = a.EndTime - duration * (1 - cut);
        var direction = SlidePath.ButtonPosition(a.EndPosition);
        var axis = ring ? new ChartPoint(Math.Abs(direction.Y), -direction.X * Math.Sign(direction.Y)) : new(1, 0);
        // 两掌相向时拇指会越过掌心碰撞圆，离屏等拍和接轨也要留足指端空间。
        var clearance = Math.Max(PalmHalfLength, model.HandBodyRadiusMillimeters / model.Geometry.JudgementRadiusMillimeters);
        double Side(ChartPoint v) => v.X * axis.X + v.Y * axis.Y;
        var swap = Side(p.PointAt(0)) > Side(q.PointAt(0));
        if (swap) (p, q) = (q, p);
        var left = new List<HandFrame>();
        var right = new List<HandFrame>();
        var actions = new List<PlannedStroke>();
        Draw(0, cut, start, "slide-prepare");
        Draw(cut, 1, resume, "slide-resume");
        var ids = new HashSet<int> { a.Id, b.Id };
        var tracks = TechniqueVerification.Join(plan, ids, h => h == HandSide.Left ? left : right, model);
        if (tracks == null) return null;
        return TechniqueVerification.Replace(plan, tracks, actions, model, token, acceptTrace: trace =>
            ids.All(id => trace.Any(e => e.NoteId == id && e.RemainingAreas == 0 &&
                e.Segment == p.Segments.Count - 1 && e.Time >= resume)));

        void Draw(double first, double last, double time, string method)
        {
            var span = (last - first) * duration;
            var count = Math.Max(2, (int)Math.Ceiling(span * PlaybackSession.LogicHz));
            for (var i = 0; i <= count; i++)
            {
                var progress = first + (last - first) * i / count;
                var x = p.PointAtDistance(progress);
                var y = q.PointAtDistance(progress);
                // 独立掌面保持实体间距。整圈交会时留在原侧接另一条弧，分离的异侧尾段可以出张。
                if (ring && Side(x) > Side(y)) (x, y) = (y, x);
                var shift = !ring && progress > .5 ? 0 : Math.Max(0, clearance - (Side(y) - Side(x)) / 2);
                var now = time + span * i / count;
                HandFrame Frame(ChartPoint v, int side)
                {
                    var pt = new ChartPoint(v.X + side * shift * axis.X, v.Y + side * shift * axis.Y);
                    return new(now, pt, i == count ? [] : Contacts(pt, InputChannel.Touch, ContactProfile.Palm));
                }
                left.Add(Frame(x, -1));
                right.Add(Frame(y, 1));
            }
            actions.Add(new(swap ? b.Id : a.Id, HandSide.Left, time, time + span, InputChannel.Touch,
                HandTechnique.Slide) { Method = method });
            actions.Add(new(swap ? a.Id : b.Id, HandSide.Right, time, time + span, InputChannel.Touch,
                HandTechnique.Slide) { Method = method });
        }
    }

    // 两条星共用同一条直径再分向两侧。一手先走完共同段，空手接起点 Touch，
    // 返程经过中心时带过 C。分支已让出两掌宽度，另一手才从自己这一侧入滑。
    private static HandPlan? Fork(HandPlan plan, ChartNote a, ChartNote b, HumanMotionModel model, CancellationToken token)
    {
        var p = a.SlidePath!;
        var q = b.SlidePath!;
        if (p.Segments is not [{ Shape: "-" } head, { Shape: "pp" or "qq" } u] ||
            q.Segments is not [var common, { Shape: "pp" or "qq" } v] || head != common || u.Shape == v.Shape ||
            Math.Abs(head.Start - head.End) != 4 || Math.Abs(a.SlideStartTime - b.SlideStartTime) > 1e-7) return null;
        var touches = plan.Chart.Notes.Where(n => n.Kind == NoteKind.Touch &&
            n.Time >= a.SlideStartTime && n.Time < a.EndTime).ToArray();
        if (touches is not [var lead, { TouchArea: "C" } center] || lead.TouchArea != $"A{head.Start}") return null;

        var live = SlidePath.ButtonPosition(a.EndPosition).X > SlidePath.ButtonPosition(b.EndPosition).X ? a : b;
        var other = a == live ? b : a;
        var active = SlidePath.ButtonPosition(head.End).X > 0 ? HandSide.Right : HandSide.Left;
        if (active == HandSide.Left) (live, other) = (other, live);
        var helper = active == HandSide.Right ? HandSide.Left : HandSide.Right;
        var main = live.SlidePath!;
        var branch = other.SlidePath!;
        var count = (int)Math.Ceiling(live.Duration * PlaybackSession.LogicHz);
        if (count < 2) return null;
        var turn = main.DistanceProgress(main.SegmentWeights[0]);
        var middle = Enumerable.Range(1, count).Select(i => turn + (1 - turn) * i / count)
            .MinBy(t => main.PointAtDistance(t).DistanceTo(default));
        var travel = main.Length * model.Geometry.JudgementRadiusMillimeters / model.PreferredSpeedMillimetersPerSecond;
        var arrive = live.SlideStartTime + turn * travel;
        if (arrive >= center.Time || middle >= 1) return null;
        // 直径走完后候拍，避免慢慢回移让掌缘在早窗之前就压住 C。
        var depart = Math.Max(arrive, center.Time - (middle - turn) * travel);

        var front = new List<HandFrame>();
        var side = new List<HandFrame>();
        var spot = TouchCentre(lead.TouchArea);
        side.Add(new(lead.Time, spot, Contacts(spot, InputChannel.Touch, ContactProfile.Palm)));
        side.Add(new(lead.Time + Pulse, spot, []));
        var join = 0d;
        for (var i = 0; i <= count; i++)
        {
            var time = live.SlideStartTime + live.Duration * i / count;
            var t = time < arrive ? turn * (time - live.SlideStartTime) / (arrive - live.SlideStartTime)
                : time < depart ? turn
                : time < center.Time ? turn + (middle - turn) * (time - depart) / (center.Time - depart)
                : middle + (1 - middle) * (time - center.Time) / (live.EndTime - center.Time);
            var x = main.PointAtDistance(t);
            var y = branch.PointAtDistance(t);
            HandFrame Frame(ChartPoint pos) => new(time, pos, i == count ? [] :
                Contacts(pos, InputChannel.Touch, ContactProfile.Palm));
            front.Add(Frame(x));
            if (side.Count == 2)
            {
                if (time <= Math.Max(center.Time, lead.Time + Pulse) ||
                    model.Geometry.DistanceMillimeters(x, y) < 2 * Math.Max(model.HandBodyRadiusMillimeters,
                        PalmHalfLength * model.Geometry.JudgementRadiusMillimeters)) continue;
                join = time;
            }
            side.Add(Frame(y));
        }
        if (side.Count < 4) return null;
        var ids = new HashSet<int> { a.Id, b.Id, lead.Id, center.Id };
        var tracks = TechniqueVerification.Join(plan, ids, h => h == active ? front : side, model);
        if (tracks == null) return null;
        return TechniqueVerification.Replace(plan, tracks, [
            new(live.Id, active, front[0].Time, front[^1].Time, InputChannel.Touch, HandTechnique.Slide) { Method = "fork-lead" },
            new(lead.Id, helper, lead.Time, lead.Time + Pulse, InputChannel.Touch) { Method = "fork-touch" },
            new(other.Id, helper, join, side[^1].Time, InputChannel.Touch, HandTechnique.Slide) { Method = "fork-join" }
        ], model, token, replaced: ids, covered: [new(center.Id, [live.Id])]);
    }
}
