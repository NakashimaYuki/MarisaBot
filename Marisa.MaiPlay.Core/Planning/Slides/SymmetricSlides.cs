using static MaiPlay.Core.ContactTrajectoryCompiler;

namespace MaiPlay.Core;

/// <summary>对称双星分页。按每一对判定区的位置分手，过轴时两手同时接对方的后半段。</summary>
internal static class SymmetricSlides
{
    private const double Epsilon = 1e-7;
    private sealed record Pair(ChartNote A, ChartNote B);

    internal static HandPlan Improve(HandPlan plan, HumanMotionModel model, CancellationToken token)
    {
        var links = plan.Diagnostics!.SlideConnections;
        var incoming = links.Select(c => c.NextId).ToHashSet();
        var next = links.ToDictionary(c => c.PreviousId, c => c.NextId);
        var pairs = plan.Chart.Notes.Where(n => n.Kind == NoteKind.Slide)
            .GroupBy(n => Math.Round(n.SlideStartTime, 7))
            .Where(g => g.Count() == 2 && g.All(n => !n.SlidePath!.IsWifi))
            .Select(g => new Pair(g.First(), g.Last())).ToArray();
        var byId = pairs.SelectMany(p => new[] { (p.A.Id, p), (p.B.Id, p) }).ToDictionary(x => x.Id, x => x.p);
        foreach (var first in pairs)
        {
            if (incoming.Contains(first.A.Id) || incoming.Contains(first.B.Id)) continue;
            token.ThrowIfCancellationRequested();
            // 只整串替换，不拆开单边接出去的一笔画。
            var chain = new List<Pair> { first };
            var last = first;
            while (next.TryGetValue(last.A.Id, out var a) && next.TryGetValue(last.B.Id, out var b) &&
                   byId.TryGetValue(a, out var pair) && (pair.A.Id == b || pair.B.Id == b))
            {
                chain.Add(pair);
                last = pair;
            }
            if (next.ContainsKey(last.A.Id) || next.ContainsKey(last.B.Id)) continue;
            plan = TrySplit(plan, chain, model, token) ?? plan;
        }
        return plan;
    }

    private static HandPlan? TrySplit(HandPlan plan, List<Pair> chain, HumanMotionModel model, CancellationToken token)
    {
        var ids = chain.SelectMany(p => new[] { p.A.Id, p.B.Id }).ToHashSet();
        var old = plan.Strokes.Where(s => ids.Contains(s.NoteId)).ToArray();
        if (old.Any(s => s.Method is not ("free" or "two-finger-slide" or "paired-slide" or
                "one-stroke-entry" or "one-stroke-continue" or "one-stroke-relay")) ||
            old.Select(s => s.NoteId).Distinct().Count() != old.Length ||
            !TechniqueVerification.SelfContained(plan, ids)) return null;

        // 用首对起点确定反射轴。反射后的 A1 决定所有 A/B/D/E 区的映射。
        var mirror = (chain[0].A.StartPosition + chain[0].B.StartPosition - 2) % 8 + 1;
        var normal = mirror == 4 ? new ChartPoint(0, 1) : SlidePath.Polar((mirror > 4 ? mirror - 8 : mirror) * Math.PI / 8, 1);
        double Side(ChartPoint p) => p.X * normal.X + p.Y * normal.Y;
        var gap = Math.Max(model.HandBodyRadiusMillimeters / model.Geometry.JudgementRadiusMillimeters,
            (SlidePath.TouchPosition("B1").DistanceTo(default) + PalmRadius) / 2);
        var right = new List<ContactPoint>();
        var added = new List<PlannedStroke>();
        var meet = false;
        var delayed = chain.Count == 1 && old.Length == 2 &&
            plan.Results.Where(e => ids.Contains(e.Note.Id)).All(e => e.DifferenceSeconds > PlaybackSession.LogicStep);
        var change = old.Length < ids.Count;
        foreach (var (a, b) in chain)
        {
            var side = AppendPair(a, b, mirror, normal, gap, right, ref meet);
            if (side == 0) return null;
            // 已经同拍、分侧完成的双星保留原来选出的收尾。
            var row = old.Where(s => s.NoteId == a.Id || s.NoteId == b.Id).ToArray();
            if (row.Length == 2)
                change |= row[0].Hand == row[1].Hand || Math.Abs(row[0].Start - row[1].Start) >= PlaybackSession.LogicStep ||
                    Math.Abs(row[0].End - row[1].End) >= PlaybackSession.LogicStep ||
                    row.Any(s => plan.Replay.TrackFor(s.Hand)!.Frames.Any(f => f.Time >= s.Start && f.Time <= s.End &&
                        Side(f.Position) * (s.Hand == HandSide.Left ? -1 : 1) < -Epsilon));
            added.Add(new((side < 0 ? a : b).Id, HandSide.Left, a.SlideStartTime, a.EndTime,
                InputChannel.Touch, HandTechnique.Slide) { Method = "symmetric-slide" });
            added.Add(new((side < 0 ? b : a).Id, HandSide.Right, a.SlideStartTime, a.EndTime,
                InputChannel.Touch, HandTechnique.Slide) { Method = "symmetric-slide" });
        }
        if (!meet || !change && !delayed && !plan.Errors.Any(e => ids.Contains(e.Note.Id))) return null;
        var left = right.Select(point =>
        {
            var p = point.Position;
            var shift = 2 * Side(p);
            return new ContactPoint(point.Time, new(p.X - normal.X * shift, p.Y - normal.Y * shift));
        }).ToArray();
        var l = ContactFrames(left, InputChannel.Touch, 0);
        var r = ContactFrames(right.ToArray(), InputChannel.Touch, 0);
        var strikes = new List<PlannedStroke>();
        if (delayed && !FitAfterStrike(plan, added, strikes, l, r, model)) return null;
        if (delayed && !change && strikes.Count == 0) return null;
        AlignTails(plan.Chart, chain, l, r, model);
        var replaced = ids.Concat(strikes.Select(s => s.NoteId)).ToHashSet();
        if (!TechniqueVerification.SelfContained(plan, replaced)) return null;
        HandFrame[] Route(HandSide hand)
        {
            var path = hand == HandSide.Left ? l : r;
            if (strikes.FirstOrDefault(s => s.Hand == hand) is not { } strike) return path;
            var original = plan.Strokes.First(s => s.NoteId == strike.NoteId);
            var pose = plan.Replay.PoseAt(hand, original.Start)!;
            var down = new HandFrame(strike.Start, pose.Position, pose.Contacts);
            var release = new HandFrame(strike.End, pose.Position, []);
            return [down, release, .. HandPreparation.Flight(hand, down, release, path, 0, model), .. path];
        }
        var tracks = TechniqueVerification.Join(plan, replaced, Route, model);
        if (tracks == null || TechniqueVerification.Replace(plan, tracks, [.. strikes, .. added], model, token) is not { } proposal)
            return null;
        if (strikes.Count > 0 && proposal.Results.Where(e => ids.Contains(e.Note.Id)).Any(e =>
                e.Time >= plan.Results.First(oldHit => oldHit.Note.Id == e.Note.Id).Time)) return null;
        // 分页可能让双手在下一拍之前更早交叉。连同前后的离屏移动一起核对。
        var entry = strikes.Count > 0 ? strikes[0].Start : added[0].Start;
        proposal = HandPreparation.Improve(proposal, model, token, (entry, added[^1].End));
        if (proposal.Diagnostics!.Movement.ProjectedCrossingSeconds >
            plan.Diagnostics!.Movement.ProjectedCrossingSeconds + PlaybackSession.LogicStep) return null;
        var before = PlayerMotion.ForReplay(plan.Replay);
        var after = PlayerMotion.ForReplay(proposal.Replay);
        var from = Math.Min(entry, old.Append(added[0]).Min(s => s.Start)) - PlayerMotion.FocusWindow;
        var until = old.Append(added[^1]).Max(s => s.End) + PlayerMotion.FocusWindow;
        for (var i = (long)Math.Floor(from * PlaybackSession.LogicHz); i <= until * PlaybackSession.LogicHz; i++)
        {
            var time = i * PlaybackSession.LogicStep;
            if (PlayerMotion.Overlap(after.At(time)) && !PlayerMotion.Overlap(before.At(time))) return null;
        }
        return proposal;
    }

    // 同拍复打时两掌都要从外键移入屏幕。用实际松键时刻和分侧后的路程排时，
    // 避免慢起步把大部分行程留到星尾。
    private static bool FitAfterStrike(HandPlan plan, List<PlannedStroke> slides, List<PlannedStroke> strikes,
        HandFrame[] left, HandFrame[] right, HumanMotionModel model)
    {
        var start = slides[0].Start;
        foreach (var slide in slides)
        {
            var previous = plan.Strokes.FirstOrDefault(s => s.Hand == slide.Hand &&
                s is { Channel: InputChannel.Button, Technique: HandTechnique.Strike, SweepFromNoteId: null } &&
                plan.Chart.Notes[s.NoteId] is { Kind: NoteKind.Tap } tap &&
                Math.Abs(tap.Time - slide.Start) < Epsilon && tap.StartPosition == plan.Chart.Notes[slide.NoteId].StartPosition);
            if (previous == null) continue;
            strikes.Add(previous with { Start = slide.Start - Pulse / 2, End = slide.Start });
            var from = plan.Replay.PoseAt(slide.Hand, previous.Start)!.Position;
            var to = (slide.Hand == HandSide.Left ? left : right)[0].Position;
            start = Math.Max(start, slide.Start + model.ButtonTransferTime(from, to));
        }
        if (start == slides[0].Start) return true;
        var distances = new double[left.Length];
        for (var i = 1; i < left.Length; i++)
            distances[i] = distances[i - 1] + model.Geometry.DistanceMillimeters(left[i - 1].Position, left[i].Position);
        // 尽量提前一帧收尾，换面后仍留一半速度余量给中途加减速。
        var minimum = distances[^1] / model.MaxSpeedMillimetersPerSecond;
        var available = slides[0].End - start;
        var duration = Math.Max(minimum + PlaybackSession.LogicStep,
            available - Math.Min(1d / 60, (available - minimum) / 2));
        for (var i = 0; i < left.Length; i++)
        {
            var time = start + duration * (distances[i] / distances[^1]);
            if (i > 0 && time <= left[i - 1].Time) return false;
            left[i] = left[i] with { Time = time };
            right[i] = right[i] with { Time = time };
        }
        for (var i = 0; i < slides.Count; i++) slides[i] = slides[i] with { Start = start, End = left[^1].Time };
        return true;
    }

    // 返回第一条星的起手侧。同起点时看第一个分开的判定区。
    private static int AppendPair(ChartNote a, ChartNote b, int mirror, ChartPoint normal, double gap,
        List<ContactPoint> right, ref bool meet)
    {
        var p = a.SlidePath!;
        var q = b.SlidePath!;
        if (Math.Abs(a.EndTime - b.EndTime) > Epsilon || p.Segments.Count != q.Segments.Count) return 0;
        var start = a.SlideStartTime;
        var side = 0;
        for (var j = 0; j < p.Segments.Count; j++)
        {
            if (Math.Abs(p.SegmentWeights[j] - q.SegmentWeights[j]) > Epsilon) return 0;
            var u = Queue(p.Segments[j]);
            var v = Queue(q.Segments[j]);
            if (u.Length != v.Length) return 0;
            var points = new List<ChartPoint>();
            for (var i = 0; i < u.Length; i++)
            {
                if (u[i].Length != v[i].Length ||
                    !u[i].All(area => v[i].Contains(SlideJudgements.Transform(area, mirror, true)))) return 0;
                var positions = u[i].Select(area => SlidePath.TouchPosition(area.ToString())).ToArray();
                var centre = new ChartPoint(positions.Average(x => x.X), positions.Average(x => x.Y));
                var across = centre.X * normal.X + centre.Y * normal.Y;
                if (Math.Abs(across) < Epsilon) meet = true;
                else if (side == 0) side = Math.Sign(across);
                else if (side != Math.Sign(across)) meet = true;
                // 只画右侧。过轴后把对面队列的落点折回本侧，掌缘仍能压住共用区。
                var shift = Math.Max(gap, Math.Abs(across)) - across;
                var point = new ChartPoint(centre.X + normal.X * shift, centre.Y + normal.Y * shift);
                if (points.Count == 0 || points[^1].DistanceTo(point) > Epsilon) points.Add(point);
            }
            var end = j == p.Segments.Count - 1 ? a.EndTime : start + a.Duration * p.SegmentWeights[j];
            if (!Append(right, points, start, end)) return 0;
            start = end;
        }
        return side;
    }

    private static SensorArea[][] Queue(SlideSegment segment)
    {
        var (name, mirror) = SlidePath.GetTemplate(segment);
        return SlideJudgeTables.Get(name).Queues.Single().Select(q => q.Areas.Select(area =>
            SlideJudgements.Transform(area, segment.Start, mirror)).ToArray()).ToArray();
    }

    // 掌缘可能在折返前就带走尾区。根据双手实际尾判共同调整进度，保留起滑和接缝时刻。
    private static void AlignTails(Chart chart, List<Pair> chain, HandFrame[] left, HandFrame[] right, HumanMotionModel model)
    {
        var notes = chain.SelectMany(p => new[] { p.A, p.B }).Select((n, i) => n with { Id = i }).ToArray();
        var replay = new HandReplay([new(HandSide.Left, left), new(HandSide.Right, right)]);
        var session = new PlaybackSession(chart with { Notes = notes, Duration = notes[^1].EndTime },
            PlayMode.Algorithm, replay.Events);
        session.Advance(session.FinishTime);
        var frame = 0;
        for (var i = 0; i < notes.Length; i += 2)
        {
            var note = notes[i];
            var a = session.GetResult(note);
            var b = session.GetResult(notes[i + 1]);
            if (a?.DifferenceSeconds is not { } da || b?.DifferenceSeconds is not { } db) continue;
            var start = i == 0 ? left[0].Time : note.SlideStartTime;
            var end = i + 2 == notes.Length ? left[^1].Time : note.EndTime;
            var duration = end - start;
            var progress = ((a.Time + b.Time) / 2 - start) / duration;
            if (progress <= 0 || progress >= 1) continue;
            // t + k·t·(1−t) 两端不动，最小时间倍率为 1−|k|。按原峰速留足行程时间。
            var first = frame;
            var peak = 0d;
            while (frame + 1 < left.Length && left[frame].Time < end - Epsilon)
            {
                var from = left[frame++];
                var to = left[frame];
                if (from.Time < note.SlideStartTime - Epsilon) continue;
                peak = Math.Max(peak, model.Geometry.DistanceMillimeters(from.Position, to.Position) / (to.Time - from.Time));
            }
            var limit = Math.Max(0, 1 - peak / model.MaxSpeedMillimetersPerSecond);
            if (start > note.SlideStartTime + Epsilon) limit *= .5;
            var shift = -(da + db) / 2 - 1d / 60;
            var k = Math.Clamp(shift / (duration * progress * (1 - progress)), -limit, limit);
            for (var j = first + 1; j < frame; j++)
            {
                var t = (left[j].Time - start) / duration;
                if (t <= Epsilon) continue;
                var time = left[j].Time + k * t * (1 - t) * duration;
                left[j] = left[j] with { Time = time };
                right[j] = right[j] with { Time = time };
            }
        }
    }

    // 按分侧后的实际行程排时。折角两边等距切入二次曲线，接缝减速但不抬手。
    private static bool Append(List<ContactPoint> path, List<ChartPoint> points, double start, double end)
    {
        var count = (int)Math.Ceiling((end - start) * PlaybackSession.LogicHz);
        if (count < 2) return false;
        var distances = new double[points.Count];
        for (var i = 1; i < points.Count; i++)
            distances[i] = distances[i - 1] + points[i - 1].DistanceTo(points[i]);
        if (distances[^1] < Epsilon) return false;
        var j = 0;
        for (var i = path.Count == 0 ? 0 : 1; i <= count; i++)
        {
            var t = (double)i / count;
            var distance = distances[^1] * t * t * (3 - 2 * t);
            while (j + 1 < points.Count && distance >= (distances[j] + distances[j + 1]) / 2) j++;
            var offset = distance - distances[j];
            var before = j == 0 ? 0 : distances[j] - distances[j - 1];
            var after = j == points.Count - 1 ? 0 : distances[j + 1] - distances[j];
            var bend = Math.Min(before, after) / 2;
            var p = points[j];
            if (Math.Abs(offset) < bend)
            {
                var u = .5 + offset / (2 * bend);
                var from = ChartPoint.Lerp(p, points[j - 1], bend / before);
                var to = ChartPoint.Lerp(p, points[j + 1], bend / after);
                p = ChartPoint.Lerp(ChartPoint.Lerp(from, p, u), ChartPoint.Lerp(p, to, u), u);
            }
            else if (offset < 0 && before > 0) p = ChartPoint.Lerp(p, points[j - 1], -offset / before);
            else if (offset > 0 && after > 0) p = ChartPoint.Lerp(p, points[j + 1], offset / after);
            path.Add(new(i == count ? end : start + (end - start) * t, p));
        }
        return true;
    }
}
