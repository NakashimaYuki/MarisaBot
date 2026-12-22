using static MaiPlay.Core.ContactTrajectoryCompiler;

namespace MaiPlay.Core;

/// <summary>两条长轨迎面相遇时，两手分别向外抬起，在原来一侧接住另一条轨的后半段。</summary>
internal static class SlideExchange
{
    // 同起点直星连续复打时，打星头的手在同位复打后继续划，另一手负责两次伴奏。
    // 以相邻组已经稳定的分工为准，避免只在中间一组把两手对调。
    internal static HandPlan KeepRepeatedStarts(HandPlan plan, HumanMotionModel model, CancellationToken token)
    {
        var notes = plan.Chart.Notes;
        var taps = notes.Where(n => n.Kind != NoteKind.Slide).OrderBy(n => n.Time).ToArray();
        var slides = notes.Where(n => n.SlidePath?.Segments is [{ Shape: "-" }]).ToLookup(n => n.Time);
        var linked = plan.Diagnostics!.SlideConnections.SelectMany(c => new[] { c.PreviousId, c.NextId }).ToHashSet();
        var rows = new Dictionary<int, ChartNote>();
        for (var i = 0; i + 3 < taps.Length; i++)
        {
            var head = taps[i];
            if (!head.IsStar || slides[head.Time].ToArray() is not [var slide] || linked.Contains(slide.Id) ||
                head.StartPosition != slide.StartPosition || taps[i + 2].StartPosition != head.StartPosition ||
                taps[i + 1].StartPosition != taps[i + 3].StartPosition ||
                (head.StartPosition <= 4) == (taps[i + 1].StartPosition <= 4)) continue;
            var step = (slide.SlideStartTime - head.Time) / 2;
            if (step <= 0 || slide.Duration > 2 * step + PlaybackSession.LogicStep ||
                taps[i..(i + 4)].Where((n, k) => n.Kind != NoteKind.Tap || k > 0 && n.IsStar ||
                    Math.Abs(n.Time - head.Time - k * step) > PlaybackSession.LogicStep).Any()) continue;
            rows.Add(i, slide);
        }
        foreach (var (i, slide) in rows)
        {
            var hand = slide.StartPosition <= 4 ? HandSide.Right : HandSide.Left;
            var other = hand == HandSide.Right ? HandSide.Left : HandSide.Right;
            bool Continues(int j) => rows.TryGetValue(j, out var adjacent) &&
                adjacent.StartPosition == slide.StartPosition &&
                Math.Abs(adjacent.Time - slide.Time - (j - i) * (slide.SlideStartTime - slide.Time) / 2) <= PlaybackSession.LogicStep &&
                plan.Strokes.Any(s => s.NoteId == adjacent.Id && s.Hand == hand);
            if (!Continues(i - 4) && !Continues(i + 4)) continue;
            var ids = taps[i..(i + 4)].Append(slide).Select(n => n.Id).ToHashSet();
            var old = plan.Strokes.Where(s => ids.Contains(s.NoteId)).ToArray();
            if (old.Length != ids.Count || old.DistinctBy(s => s.NoteId).Count() != ids.Count ||
                old.Any(s => s.SweepFromNoteId != null || (s.NoteId == slide.Id ?
                    s is not { Technique: HandTechnique.Slide, Method: "free" } :
                    s is not { Channel: InputChannel.Button, Technique: HandTechnique.Strike })) ||
                !TechniqueVerification.SelfContained(plan, ids)) continue;
            HandSide Assigned(PlannedStroke s) => notes[s.NoteId].StartPosition == slide.StartPosition ? hand : other;
            if (old.All(s => s.Hand == Assigned(s))) continue;
            token.ThrowIfCancellationRequested();
            // 只移交完整的落手和抬手。复打与起滑重叠、另一手仍被占用时保留原打法。
            var paths = new Dictionary<HandSide, List<HandFrame>> { [hand] = [], [other] = [] };
            bool Transfer(PlannedStroke stroke)
            {
                var path = paths[Assigned(stroke)];
                if (path.Count > 0 && stroke.Start - path[^1].Time < PlaybackSession.LogicStep) return false;
                var frames = plan.Replay.TrackFor(stroke.Hand)!.Frames;
                var start = HandReplay.FrameIndexAt(frames, stroke.Start);
                var end = HandReplay.FrameIndexAt(frames, stroke.End);
                if (start < 0 || end <= start || frames[start].Time != stroke.Start || frames[end].Time != stroke.End ||
                    frames[start].Contacts.Count == 0 || frames[end].Contacts.Count != 0) return false;
                for (var j = start; j <= end; j++) path.Add(frames[j]);
                return true;
            }
            if (!old.All(Transfer)) continue;
            var tracks = TechniqueVerification.Join(plan, ids, h => paths[h], model);
            var added = old.Select(s => s with { Hand = Assigned(s) }).ToArray();
            if (tracks == null || TechniqueVerification.Replace(plan, tracks, added, model, token) is not { } candidate) continue;
            if (candidate.Diagnostics!.Movement.ProjectedCrossingSeconds <= plan.Diagnostics!.Movement.ProjectedCrossingSeconds &&
                !TechniqueVerification.LessOverlap(candidate, plan, slide.Time - PlayerMotion.FocusWindow,
                    slide.EndTime + PlayerMotion.FocusWindow)) plan = candidate;
        }
        return plan;
    }

    // 弧星的尾端正好指向重复扫的起键。星头打完可换手，让靠近第一串的手起扫，划星手接第二串。
    internal static HandPlan RelaySweeps(HandPlan plan, HumanMotionModel model, CancellationToken token)
    {
        var notes = plan.Chart.Notes;
        var taps = notes.Where(n => n.Kind != NoteKind.Slide).OrderBy(n => n.Time).ToArray();
        var index = 0;
        foreach (var star in notes.OrderBy(n => n.SlideStartTime).Where(n => n.SlidePath?.Segments is [{ Shape: "<" or ">" or "^" }]))
        {
            while (index < taps.Length && taps[index].Time < star.SlideStartTime - 1e-8) index++;
            var i = index;
            if (i == taps.Length || Math.Abs(taps[i].Time - star.SlideStartTime) > 1e-8) continue;
            int Step(int a, int b) => PatternAnalyzer.ButtonStep(a, b);
            var direction = Step(star.EndPosition, taps[i].StartPosition);
            var clockwise = !SlidePath.GetTemplate(star.SlidePath!.Segments[0]).Mirror;
            if (direction != (clockwise ? 1 : -1)) continue;
            var j = i + 1;
            while (j < taps.Length && Step(taps[j - 1].StartPosition, taps[j].StartPosition) == direction &&
                taps[j].Time > taps[j - 1].Time) j++;
            var width = j - i;
            if (width is < 3 or > 4 || j + width + 1 >= taps.Length) continue;
            var a = taps[i..j];
            var b = taps[j..(j + width)];
            if (!a.Select(n => n.StartPosition).SequenceEqual(b.Select(n => n.StartPosition))) continue;
            var chord = taps[(j + width)..(j + width + 2)];
            if (chord[0].Time != chord[1].Time || !chord.Any(n => n.StartPosition == a[0].StartPosition)) continue;
            var last = chord.FirstOrDefault(n => Step(b[^1].StartPosition, n.StartPosition) == direction);
            if (last == null) continue;
            var partner = chord.Single(n => n != last);
            b = [.. b, last];
            var run = a.Concat(b).ToArray();
            if (partner.Kind != NoteKind.Tap || run.Any(n => n.Kind != NoteKind.Tap) ||
                run.Zip(run.Skip(1)).Any(p => p.Second.Time <= p.First.Time ||
                    p.Second.Time - p.First.Time > HumanMotionModel.FastSweepIntervalSeconds)) continue;
            var side = a.Sum(n => SlidePath.ButtonPosition(n.StartPosition).X);
            var first = side > 0 ? HandSide.Right : HandSide.Left;
            var slider = first == HandSide.Left ? HandSide.Right : HandSide.Left;
            if (Math.Abs(side) < 1e-8 || plan.Strokes.Where(s => s.NoteId == star.Id).ToArray() is not [var old] ||
                old.Hand == slider || plan.Diagnostics!.SlideConnections.Any(c => c.PreviousId == star.Id || c.NextId == star.Id))
                continue;
            var ids = run.Select(n => n.Id).Append(star.Id).Append(partner.Id).ToHashSet();
            if (!TechniqueVerification.SelfContained(plan, ids)) continue;
            token.ThrowIfCancellationRequested();
            var arc = ContactFrames(SlidePoints(star, star.Duration),
                InputChannel.Touch, 0, ContactProfile.Fingertips);
            if (arc[^1].Time + PlaybackSession.LogicStep >= b[0].Time) continue;
            var button = SlidePath.ButtonPosition(partner.StartPosition, CabinetGeometry.ButtonRadius);
            HandFrame[] sweep = [.. HumanPlanner.ShortSweep(a),
                new(partner.Time, button, Fingers(button, InputChannel.Button)),
                new(partner.Time + Pulse, button, [])];
            HandFrame[] follow = [.. arc, .. HumanPlanner.ShortSweep(b)];
            var tracks = TechniqueVerification.Join(plan, ids, h => h == first ? sweep : follow, model);
            if (tracks == null) continue;
            var strokes = new List<PlannedStroke>
            {
                old with { Hand = slider, Start = arc[0].Time, End = arc[^1].Time, FullPath = null, Method = "slide-relay" },
                new(partner.Id, first, partner.Time, sweep[^1].Time, InputChannel.Button)
            };
            void Lane(ChartNote[] lane, HandSide hand)
            {
                for (var k = 0; k < lane.Length; k++)
                    strokes.Add(new(lane[k].Id, hand, lane[k].Time, lane[k].Time + Pulse,
                        InputChannel.Button, HandTechnique.Rotation)
                        { Method = "sweep-relay", SweepFromNoteId = k == 0 ? null : lane[k - 1].Id });
            }
            Lane(a, first);
            Lane(b, slider);
            plan = TechniqueVerification.Replace(plan, tracks, strokes, model, token) ?? plan;
        }
        return plan;
    }

    internal static HandPlan Improve(HandPlan original, HumanMotionModel model, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (original.Diagnostics?.Movement is not { SatisfiesMotionConstraints: true, ProjectedCrossingSeconds: > 0 })
            return original;

        // 只拆分各自由一只手独立完成的单段轨，保留一笔画、分支和已有接力。
        var linked = original.Diagnostics.SlideConnections.SelectMany(c => new[] { c.PreviousId, c.NextId }).ToHashSet();
        var slides = original.Strokes.Where(s => s.Technique == HandTechnique.Slide && !linked.Contains(s.NoteId)
                && original.Chart.Notes[s.NoteId].SlidePath is { IsWifi: false, Segments.Count: 1 })
            .GroupBy(s => s.NoteId).Where(g => g.Count() == 1).Select(g => g.Single()).ToArray();
        var left = slides.Where(s => s.Hand == HandSide.Left).ToArray();
        var right = slides.Where(s => s.Hand == HandSide.Right).ToArray();
        var plan = original;
        int i = 0, j = 0;
        while (i < left.Length && j < right.Length)
        {
            token.ThrowIfCancellationRequested();
            var a = left[i];
            var b = right[j];
            var start = Math.Max(a.Start, b.Start);
            var end = Math.Min(a.End, b.End);
            if (end - start >= 2 * model.Geometry.JudgementRadiusMillimeters / model.PreferredSpeedMillimetersPerSecond &&
                TryExchange(plan, a, b, start, end, model, token) is { } improved)
            {
                plan = improved;
                i++;
                j++;
            }
            else if (a.End < b.End) i++;
            else j++;
        }
        return plan;
    }

    private static HandPlan? TryExchange(HandPlan plan, PlannedStroke a, PlannedStroke b, double start,
        double end, HumanMotionModel model, CancellationToken token)
    {
        var left = plan.Replay.TrackFor(a.Hand)!;
        var right = plan.Replay.TrackFor(b.Hand)!;
        var diameter = 2 * model.HandBodyRadiusMillimeters / model.Geometry.JudgementRadiusMillimeters;
        var relay = a.Method == "shared-path" && b.Method == "shared-path";
        var candidate = relay ? ArcRelay(plan, a, b, model) : FindWindow(left, right, start, end, diameter);
        if (candidate is not { } window) return null;
        var (lift, land) = window;
        var leftRelease = ReleaseIndex(left, a, Math.Max(a.End, b.End));
        var rightRelease = ReleaseIndex(right, b, Math.Max(a.End, b.End));
        if (leftRelease < 0 || rightRelease < 0) return null;

        if (Splice(left, right, leftRelease, rightRelease, -1) is not { } newLeft ||
            Splice(right, left, rightRelease, leftRelease, 1) is not { } newRight) return null;
        HandTrack[] tracks = [newLeft, newRight];
        var strokes = plan.Strokes.Select(s => s == a || s == b ? s with { End = lift, FullPath = null } : s)
            .Append(a with { Hand = b.Hand, Start = land, FullPath = null }).Append(b with { Hand = a.Hand, Start = land, FullPath = null })
            .OrderBy(s => s.Start).ToArray();
        var motion = model.Analyze(tracks, strokes);
        var diagnostics = plan.Diagnostics!;
        if (!motion.SatisfiesMotionConstraints ||
            !relay && motion.ProjectedCrossingSeconds >= diagnostics.Movement.ProjectedCrossingSeconds) return null;

        var replay = new HandReplay(tracks, plan.Replay);
        var (results, achievement, dxScore) = PlanVerification.Replay(plan.Chart, replay, token);
        var grades = plan.Results.ToDictionary(e => e.Note.Id, e => e.Grade);
        if (achievement < plan.Achievement || dxScore < plan.DXScore || results.Length != grades.Count ||
            results.Any(e => !grades.TryGetValue(e.Note.Id, out var grade) || grade != e.Grade)) return null;

        if (relay)
        {
            // 双手换轨可能把交叉移到末尾。只接受整个动作的三维干涉减少的换手。
            var before = PlayerMotion.ForReplay(plan.Replay);
            var after = PlayerMotion.ForReplay(replay);
            var gain = 0;
            for (var i = (int)(lift * PlaybackSession.LogicHz); i < end * PlaybackSession.LogicHz; i++)
            {
                if (PlayerMotion.Overlap(before.At(i * PlaybackSession.LogicStep))) gain++;
                if (PlayerMotion.Overlap(after.At(i * PlaybackSession.LogicStep))) gain--;
            }
            if (gain <= 0) return null;
        }
        var usage = new Dictionary<string, int>(diagnostics.TechniqueUsage);
        usage["slide-exchange"] = usage.GetValueOrDefault("slide-exchange") + 2;
        return plan with
        {
            Tracks = tracks, Replay = replay, Strokes = strokes, Results = results, Achievement = achievement,
            DXScore = dxScore, Diagnostics = diagnostics with { Movement = motion, TechniqueUsage = usage }
        };

        HandTrack? Splice(HandTrack own, HandTrack other, int release, int otherRelease, int side)
        {
            var from = HumanMotionModel.PositionAt(own.Frames, lift);
            var to = plan.Replay.PoseAt(other.Hand, land)!;
            var middle = ChartPoint.Lerp(from, to.Position, .5);
            var control = middle with { X = middle.X + side * diameter };
            if (relay)
            {
                var gap = from.DistanceTo(to.Position);
                if (gap < diameter) return null;
                // 保留上手在上、下手在下的顺序。否则在离屏回位中间仍会发生一次穿臂。
                var dx = to.Position.X - from.X;
                var dy = to.Position.Y - from.Y;
                var scale = Math.CopySign(diameter / gap, -dx * dy);
                control = new(middle.X - dy * scale, middle.Y + dx * scale);
            }
            // 二次曲线的最大速度出现在端点。
            var distance = Math.Max(model.Geometry.DistanceMillimeters(from, control),
                model.Geometry.DistanceMillimeters(control, to.Position));
            if (2 * distance > (land - lift) * (relay ? model.MaxSpeedMillimetersPerSecond : model.PreferredSpeedMillimetersPerSecond)) return null;
            var frames = own.Frames.TakeWhile(f => f.Time < lift).ToList();
            int count = (int)Math.Ceiling((land - lift) * PlaybackSession.LogicHz);
            for (var k = 0; k < count; k++)
            {
                var t = k / (double)count;
                var point = ChartPoint.Lerp(ChartPoint.Lerp(from, control, t), ChartPoint.Lerp(control, to.Position, t), t);
                frames.Add(new(lift + (land - lift) * t, point, []));
            }
            frames.Add(new(land, to.Position, to.Contacts));
            frames.AddRange(other.Frames.Take(otherRelease + 1).SkipWhile(f => f.Time <= land));
            // 等到下一次原定出发时刻，从新的轨尾接回本手原有动作。
            var departure = own.Frames[release + 1].Time;
            if (relay && release + 2 < own.Frames.Count)
            {
                var next = own.Frames[release + 2];
                var travel = model.Geometry.DistanceMillimeters(frames[^1].Position, next.Position) /
                    model.PreferredSpeedMillimetersPerSecond;
                departure = Math.Min(departure, next.Time - travel);
            }
            if (departure > frames[^1].Time) frames.Add(new(departure, frames[^1].Position, []));
            frames.AddRange(own.Frames.Skip(release + 2));
            return new(own.Hand, frames);
        }
    }

    // 同速环绕且互换起终点的两组长弧，短弧结束时两手刚好各到对方原位。
    // 这时可同时抬起、回到同侧接走剩余部分。轨迹本身持续推进，接回时不能倒退。
    private static (double Lift, double Land)? ArcRelay(HandPlan plan, PlannedStroke a, PlannedStroke b,
        HumanMotionModel model)
    {
        var l = plan.Chart.Notes[a.NoteId];
        var r = plan.Chart.Notes[b.NoteId];
        if (l.StartPosition != r.EndPosition || r.StartPosition != l.EndPosition ||
            Math.Abs(a.Start - b.Start) > PlaybackSession.LogicStep ||
            Math.Abs(l.Duration - r.Duration) > PlaybackSession.LogicStep ||
            l.SlidePath!.Segments[0].Shape is not ("<" or ">" or "^") ||
            r.SlidePath!.Segments[0].Shape is not ("<" or ">" or "^")) return null;
        var at = a.Start + l.Duration;
        var speed = Math.Sqrt(model.PreferredSpeedMillimetersPerSecond * model.MaxSpeedMillimetersPerSecond);
        var time = (model.Geometry.DistanceMillimeters(l.SlidePath.PointAt(1), r.SlidePath.PointAt(1)) +
            2 * model.HandBodyRadiusMillimeters) / speed;
        if (time >= l.Duration || at + time >= Math.Min(a.End, b.End)) return null;
        return (at - time / 2, at + time / 2);
    }

    private static int ReleaseIndex(HandTrack track, PlannedStroke stroke, double lastEnd)
    {
        var frames = track.Frames;
        for (var i = 0; i + 1 < frames.Count; i++)
        {
            if (frames[i].Time < stroke.Start || frames[i].Contacts.Count != 0) continue;
            return frames[i].Time == stroke.End && frames[i + 1].Time > lastEnd &&
                frames[i + 1].Contacts.Count == 0 ? i : -1;
        }
        return -1;
    }

    private static (double Lift, double Land)? FindWindow(HandTrack left, HandTrack right, double start,
        double end, double diameter)
    {
        // 用避碰后的真实手心位置查找唯一一次由正序到反序的交会。抬手与落手都留足一个掌宽。
        double lift = start, land = end;
        var crossed = false;
        for (var tick = (long)Math.Ceiling(start * PlaybackSession.LogicHz); tick < end * PlaybackSession.LogicHz; tick++)
        {
            var time = tick / (double)PlaybackSession.LogicHz;
            var l = HumanMotionModel.PositionAt(left.Frames, time);
            var r = HumanMotionModel.PositionAt(right.Frames, time);
            var delta = l.X - r.X;
            if (delta <= -diameter) lift = time;
            if (delta > 0 && !crossed)
            {
                if (Math.Abs(l.Y - r.Y) > Math.Sqrt(2) * diameter) return null;
                crossed = true;
            }
            if (crossed && delta <= 0) return null;
            if (delta >= diameter && land == end) land = time;
        }
        // 两条轨都须迎面运动，且交接前后各自的跟轨时间均长于离屏时间。
        if (lift - start < land - lift || end - land < land - lift ||
            HumanMotionModel.PositionAt(left.Frames, lift).X >= HumanMotionModel.PositionAt(left.Frames, land).X ||
            HumanMotionModel.PositionAt(right.Frames, lift).X <= HumanMotionModel.PositionAt(right.Frames, land).X)
            return null;
        return (lift, land);
    }
}
