using static MaiPlay.Core.ContactTrajectoryCompiler;

namespace MaiPlay.Core;

/// <summary>沿用整谱选出的前后动作，把同起的两条滑轨放在同一时间段内重新分手。</summary>
internal static class PairedSlides
{
    private const double Epsilon = 1e-8;

    private enum RouteKind { Direct, Split, TurnBack }

    private enum Finish { ShortReturn, Close, Separate, Full }

    private sealed record Route(ChartNote Note, HandFrame[] Frames, Finish Ending = Finish.Full, ChartPoint? Axis = null)
    {
        public bool Inward => Ending is Finish.ShortReturn or Finish.Close;
        public double Start => Frames[0].Time;
        public double End => Frames[^1].Time;
        public double Duration => End - Start;
        public Route Narrow() => new(Note, ContactFrames(Frames.Select(f => new ContactPoint(f.Time, f.Position, Axis)).ToArray(),
            InputChannel.Touch, 0, ContactProfile.Fingertips), Ending, Axis);
        public Route Scale(double scale) => new(Note,
            Frames.Select(f => f with { Time = Start + (f.Time - Start) * scale }).ToArray(), Ending, Axis);
    }

    private sealed record Window(HandSide Hand, HandTrack? Track, PlannedStroke? Before, PlannedStroke? After,
        int First, int Last, ChartPoint From, ChartPoint To, ChartPoint Incoming, int? Lead)
    {
        public bool Follows(int id) => Lead is null || Lead == id;
    }

    private static double Clearance(HumanMotionModel model) =>
        Math.Sqrt(2) * model.HandBodyRadiusMillimeters / model.Geometry.JudgementRadiusMillimeters;

    private static bool MeetAtCenter(ChartNote a, ChartNote b, HumanMotionModel model) =>
        Math.Abs(a.Duration - b.Duration) < Epsilon &&
        a.SlidePath!.PointAt(.5).DistanceTo(default) < Clearance(model) &&
        b.SlidePath!.PointAt(.5).DistanceTo(default) < Clearance(model);

    internal static HandPlan Improve(HandPlan plan, HumanMotionModel model, CancellationToken token)
    {
        var linked = plan.Diagnostics!.SlideConnections.SelectMany(c => new[] { c.PreviousId, c.NextId }).ToHashSet();
        var groups = plan.Chart.Notes.Where(n => n.Kind == NoteKind.Slide)
            .GroupBy(n => Math.Round(n.SlideStartTime, 7)).OrderBy(g => g.Key);
        foreach (var group in groups)
        {
            token.ThrowIfCancellationRequested();
            if (group.Count() != 2 || group.Any(n => linked.Contains(n.Id))) continue;
            var a = group.First();
            var b = group.Last();
            if (a.SlidePath!.IsWifi != b.SlidePath!.IsWifi) continue;
            if (a.StartPosition == b.StartPosition && a.SlidePath.Segments.SequenceEqual(b.SlidePath.Segments)) continue;
            var strokes = plan.Strokes.Where(s => s.NoteId == a.Id || s.NoteId == b.Id).ToArray();
            var bothPerfect = !plan.Errors.Any(e => e.Note.Id == a.Id || e.Note.Id == b.Id);
            if (strokes.Length > 2 || strokes.Any(s => s.Method == "shared-path") || a.SlidePath.IsWifi && bothPerfect)
                continue;
            if (OpenArcs(plan, a, b, model, token) is { } opened)
            {
                plan = opened;
                continue;
            }
            if (!bothPerfect && CoverTouches(plan, a, b, model, token) is { } covered)
            {
                plan = covered;
                continue;
            }
            var alreadyPaired = bothPerfect && strokes.Length == 2 && strokes[0].Hand != strokes[1].Hand;
            // 有同拍 Touch 需轮流腾手时，保留已有的双手错峰接法。
            if (alreadyPaired && plan.Chart.Notes.Any(n => n.Kind is NoteKind.Touch or NoteKind.TouchHold &&
                    Math.Abs(n.Time - a.SlideStartTime) < Epsilon)) continue;
            var left = FindWindow(plan, HandSide.Left, a, b, model);
            var right = FindWindow(plan, HandSide.Right, a, b, model);
            if (left is null || right is null) continue;
            if (MissingExit(plan, left, right, a.SlideStartTime, model) is { } exit)
            {
                var repaired = TryPair(plan, exit.Left, exit.Right, a, b, model, token, exit.Strike);
                if (repaired != plan)
                {
                    plan = repaired;
                    continue;
                }
            }

            // 判定全对仍可能少划一条、先后用同一手划完，或在复打后立即跳到对面的起点。
            var keepPair = false;
            if (alreadyPaired)
            {
                // 等长穿心轨需要同时让过中心，错峰起滑会在入弯或折返时挤到另一手。
                var overlap = strokes.Max(s => s.Start) < strokes.Min(s => s.End);
                var aligned = Math.Abs(strokes[0].Start - strokes[1].Start) < PlaybackSession.LogicStep;
                bool Follows(PlannedStroke s) => (s.Hand == HandSide.Left ? left : right).Follows(s.NoteId);
                // 同尾汇合的两条轨若中途无需让过圆心，允许错开收手，避免两掌同时挤向一个尾区。
                var meet = MeetAtCenter(a, b, model);
                if (overlap && !meet && a.EndPosition == b.EndPosition) continue;
                keepPair = overlap && strokes.All(Follows) && (aligned || !meet);
                if (keepPair && !OpposingLines(a, b)) continue;
            }

            plan = TryPair(plan, left, right, a, b, model, token, inwardOnly: keepPair);
        }
        return plan;
    }

    // 同拍的 Touch 可由两条滑轨共同覆盖。只在原配对未解时试排，验证失败保留全部独立动作。
    // 相邻起点向两侧分开的双弧。双掌落在 A 区带掉同拍 Touch，避免先横拍再交叉追星。
    private static HandPlan? OpenArcs(HandPlan plan, ChartNote a, ChartNote b, HumanMotionModel model, CancellationToken token)
    {
        if (a.SlidePath!.Segments is not [{ Shape: "<" or ">" } first] ||
            b.SlidePath!.Segments is not [{ Shape: "<" or ">" } second] || first.Shape == second.Shape ||
            Math.Abs(a.StartPosition - b.StartPosition) is not (1 or 7) ||
            Math.Abs(a.Duration - b.Duration) > Epsilon) return null;
        if (a.SlidePath.PointAt(0).X > b.SlidePath.PointAt(0).X) (a, b) = (b, a);
        if (a.SlidePath.PointAt(.5).X >= b.SlidePath.PointAt(.5).X ||
            a.SlidePath.PointAt(1).X >= b.SlidePath.PointAt(1).X) return null;
        var touches = plan.Chart.Notes.Where(n => n.Kind == NoteKind.Touch &&
            Math.Abs(n.Time - a.SlideStartTime) < Epsilon).ToArray();
        if (touches.Length == 0) return null;
        var ids = touches.Select(n => n.Id).Append(a.Id).Append(b.Id).ToHashSet();
        if (!TechniqueVerification.SelfContained(plan, ids)) return null;

        var duration = Math.Max(a.Duration, model.PreferredStrikeIntervalSeconds);
        var tracks = TechniqueVerification.Join(plan, ids, hand =>
            ContactFrames(SlidePoints(hand == HandSide.Left ? a : b, duration)
                .Select(p => SweepPalm(p.Time, ChartPoint.Lerp(default, p.Position, .81), hand)).ToArray(),
                InputChannel.Touch, 0), model);
        if (tracks == null) return null;
        PlannedStroke Stroke(ChartNote note, HandSide hand) => new(note.Id, hand, note.SlideStartTime,
            note.SlideStartTime + duration, InputChannel.Touch, HandTechnique.Slide) { Method = "paired-slide" };
        var covered = touches.Select(t => new CoveredDemand(t.Id, [a.Id, b.Id])).ToArray();
        return TechniqueVerification.Replace(plan, tracks, [Stroke(a, HandSide.Left), Stroke(b, HandSide.Right)],
            model, token, replaced: ids, covered: covered);
    }

    private static HandPlan? CoverTouches(HandPlan plan, ChartNote a, ChartNote b, HumanMotionModel model, CancellationToken token)
    {
        var touches = plan.Chart.Notes.Where(n => n.Kind == NoteKind.Touch && Math.Abs(n.Time - a.SlideStartTime) < Epsilon)
            .Select(n => n.Id).ToHashSet();
        if (touches.Count == 0) return null;
        if (PullFromChord(plan, a, b, touches, model, token) is { } pulled) return pulled;
        var removed = plan.Strokes.Where(s => touches.Contains(s.NoteId)).ToArray();
        if (removed.Length == 0) return null;
        var trial = plan with { Strokes = plan.Strokes.Except(removed).ToArray() };
        // 同拍 Touch 可能被提前到复打之前。连同其进出动作一起去掉，保留相邻的实际落手。
        var tracks = plan.Tracks.Select(track =>
        {
            var keep = trial.Strokes.Where(s => s.Hand == track.Hand).ToArray();
            var frames = track.Frames;
            foreach (var touch in removed.Where(s => s.Hand == track.Hand))
            {
                var from = keep.Where(s => s.End <= touch.Start).MaxBy(s => s.End);
                var to = keep.Where(s => s.Start >= touch.End).MinBy(s => s.Start);
                frames = frames.Where(f => f.Time <= from?.End || f.Time >= to?.Start).ToArray();
            }
            return new HandTrack(track.Hand, frames);
        }).ToArray();
        if (tracks.Any(t => t.Frames.Count < 2 || t.Frames[^1].Contacts.Count != 0)) return null;
        trial = trial with { Tracks = tracks };
        var left = FindWindow(trial, HandSide.Left, a, b, model);
        var right = FindWindow(trial, HandSide.Right, a, b, model);
        if (left is null || right is null) return null;
        var result = TryPair(plan, left, right, a, b, model, token, touches: touches);
        return result == plan ? null : result;
    }

    // 同拍复打和 Touch 群一起出现时，先在两条轨的起点按键，再就地入屏。逐点分手会占掉复打的手。
    private static HandPlan? PullFromChord(HandPlan plan, ChartNote a, ChartNote b, IReadOnlySet<int> touches,
        HumanMotionModel model, CancellationToken token)
    {
        if (a.StartPosition == b.StartPosition || a.SlidePath!.IsWifi) return null;
        var at = a.SlideStartTime;
        var keys = plan.Chart.Notes.Where(n => n.Kind == NoteKind.Tap && Math.Abs(n.Time - at) < Epsilon &&
            (n.StartPosition == a.StartPosition || n.StartPosition == b.StartPosition)).ToArray();
        if (keys.Length != 2 || keys[0].StartPosition == keys[1].StartPosition) return null;
        var ids = new HashSet<int>(touches) { a.Id, b.Id, keys[0].Id, keys[1].Id };
        var local = new List<HandTrack>();
        var added = new List<PlannedStroke>();
        foreach (var slide in new[] { a, b }.OrderBy(n => SlidePath.ButtonPosition(n.StartPosition).X))
        {
            var hand = local.Count == 0 ? HandSide.Left : HandSide.Right;
            var key = keys.Single(k => k.StartPosition == slide.StartPosition);
            var button = SlidePath.ButtonPosition(key.StartPosition, CabinetGeometry.ButtonRadius);
            // 按照从键帽入屏和沿轨下推的路程分配时间，避免压键后留在原地再超速追尾。
            var path = slide.SlidePath!;
            var reach = CabinetGeometry.ButtonFace(button).DistanceTo(path.PointAt(0));
            var travel = (slide.EndTime - at - Pulse) * reach / (reach + path.Length);
            var start = at + Pulse + Math.Max(PlaybackSession.LogicStep, travel);
            if (start + PlaybackSession.LogicStep >= slide.EndTime) return null;
            var press = ContactFrames([new(at, button), new(at + Pulse, button)], InputChannel.Button, 0);
            var pull = ContactFrames(SlidePoints(slide, slide.EndTime - start), InputChannel.Touch, start - slide.SlideStartTime);
            local.Add(new(hand, [.. press, .. pull]));
            added.Add(new(key.Id, hand, at, at + Pulse, InputChannel.Button) { Method = "paired-slide-button" });
            added.Add(new(slide.Id, hand, start, pull[^1].Time, InputChannel.Touch, HandTechnique.Slide) { Method = "paired-slide" });
        }

        if (!model.Analyze(local).SatisfiesMotionConstraints) return null;
        var notes = plan.Chart.Notes.Where(n => ids.Contains(n.Id));
        if (!new DemandCoverageProbe(plan.Chart).IsCoveredTogether(notes, new HandReplay(local).Events)) return null;
        var tracks = new List<HandTrack>();
        foreach (var t in local)
        {
            var strokes = plan.Strokes.Where(s => s.Hand == t.Hand).ToArray();
            var track = FanSweep.Join(plan.Replay.TrackFor(t.Hand), strokes.Where(s => !ids.Contains(s.NoteId)),
                strokes.Where(s => ids.Contains(s.NoteId)).ToArray(), t.Frames.ToArray(), model);
            if (track == null) return null;
            tracks.Add(track);
        }
        return TechniqueVerification.Replace(plan, tracks.ToArray(), added, model, token, replaced: touches,
            covered: touches.Select(id => new CoveredDemand(id, [a.Id, b.Id])).ToArray());
    }

    private static Window? FindWindow(HandPlan plan, HandSide hand, ChartNote a, ChartNote b, HumanMotionModel model)
    {
        var track = plan.Tracks.FirstOrDefault(t => t.Hand == hand);
        var frames = track?.Frames ?? [];
        var at = a.SlideStartTime;
        PlannedStroke? before = null, after = null;
        foreach (var s in plan.Strokes)
        {
            if (s.Hand != hand || s.NoteId == a.Id || s.NoteId == b.Id) continue;
            var n = plan.Chart.Notes[s.NoteId];
            if ((n.Kind == NoteKind.Slide ? n.SlideStartTime : n.Time) > at + Epsilon)
            {
                after = s;
                break;
            }
            before = s;
        }
        // 连续扫动和长按内部没有可独立替换的离屏区间。
        if (after?.SweepFromNoteId != null || before?.End >= after?.Start) return null;
        var first = 0;
        if (before != null)
        {
            while (first < frames.Count && frames[first].Time < before.End - Epsilon) first++;
            if (first == frames.Count || frames[first].Contacts.Count != 0 ||
                Math.Abs(frames[first].Time - before.End) > Epsilon) return null;
            first++;
        }
        var last = first;
        if (after != null)
        {
            while (last < frames.Count && frames[last].Time < after.Start - Epsilon) last++;
            if (last == frames.Count || Math.Abs(frames[last].Time - after.Start) > Epsilon) return null;
        }
        else last = frames.Count;
        foreach (var s in plan.Strokes.Where(s => s.Hand == hand && (s.NoteId == a.Id || s.NoteId == b.Id)))
            if (s.Start < before?.End || s.End > after?.Start) return null;

        var from = first > 0 ? frames[first - 1].Position : new ChartPoint(hand == HandSide.Left ? -.5 : .5, .5);
        var to = last < frames.Count ? frames[last].Position : from;
        var velocity = default(ChartPoint);
        int? lead = null;
        if (before != null)
        {
            var prev = plan.Chart.Notes[before.NoteId];
            if (before.Channel == InputChannel.Button && a.StartPosition != b.StartPosition)
            {
                foreach (var slide in new[] { a, b })
                    if (prev.StartPosition == slide.StartPosition &&
                        (Math.Abs(prev.Time - at) < Epsilon || prev.IsStar && Math.Abs(prev.Time - slide.Time) < Epsilon))
                        lead = slide.Id;
            }
            // 保留扫入按键或滑尾的切向速度。按住、停顿和离屏等待会逐渐消除惯性。
            for (var i = first - 1; i > 0 && frames[i].Time >= before.Start; i--)
            {
                var p = frames[i - 1];
                var q = frames[i];
                if (q.Position == p.Position) continue;
                var retained = Math.Exp(-(before.End - q.Time) / model.PreferredStrikeIntervalSeconds);
                velocity = ChartPoint.Lerp(default, Velocity(p, q), retained);
                break;
            }
        }
        return new(hand, track, before, after, first, last, from, to, velocity, lead);
    }

    private static ChartPoint Velocity(HandFrame a, HandFrame b) => Velocity(a.Position, b.Position, b.Time - a.Time);
    private static ChartPoint Velocity(ChartPoint a, ChartPoint b, double time) =>
        new((b.X - a.X) / time, (b.Y - a.Y) / time);

    // 后一拍双押可能只分到了一只手。把同伴的落键时刻作为另一只手的目标，先接好按键之后的动作。
    private static (Window Left, Window Right, PlannedStroke Strike)? MissingExit(HandPlan plan,
        Window left, Window right, double at, HumanMotionModel model)
    {
        if (plan.Gaps.Count == 0) return null;
        var next = plan.Chart.Notes.Where(n => n.Kind is NoteKind.Tap or NoteKind.Hold && n.Time > at + Epsilon)
            .MinBy(n => n.Time);
        if (next == null) return null;
        var chord = plan.Chart.Notes.Where(n => n.Kind is NoteKind.Tap or NoteKind.Hold && Math.Abs(n.Time - next.Time) < Epsilon).ToArray();
        if (chord.Length != 2 || chord.Any(n => n.Kind != NoteKind.Tap)) return null;
        foreach (var (free, busy) in new[] { (left, right), (right, left) })
        {
            if (busy.After is not { Channel: InputChannel.Button } mate || chord.All(n => n.Id != mate.NoteId)) continue;
            var missing = chord.Single(n => n.Id != mate.NoteId);
            if (!plan.Gaps.Any(g => g.NoteId == missing.Id) || mate.Start <= free.Before?.End ||
                mate.Start + Pulse + PlaybackSession.LogicStep > free.After?.Start) continue;
            var target = SlidePath.ButtonPosition(missing.StartPosition, CabinetGeometry.ButtonRadius);
            var strike = new PlannedStroke(missing.Id, free.Hand, mate.Start, mate.Start + Pulse, InputChannel.Button);
            var frames = ContactFrames([new(strike.Start, target), new(strike.End, target)],
                InputChannel.Button, 0, ContactProfile.Fingertips);
            var track = Join(free, new(missing, frames), model);
            var last = track.Frames.TakeWhile(f => f.Time < strike.Start).Count();
            var updated = free with { Track = track, Last = last, After = strike, To = target };
            return free.Hand == HandSide.Left ? (updated, right, strike) : (left, updated, strike);
        }
        return null;
    }

    // 按两个滑尾到各自键帽的实际路程预留离屏时间，等比例收短两条轨。
    private static IEnumerable<(Route Left, Route Right)> ExitTimings(Route l, Route r, Window left, Window right,
        HumanMotionModel model, bool chord)
    {
        yield return (l, r);
        if (!chord) yield break;

        (double Balanced, double Latest) Scale(Window window, Route route)
        {
            var available = window.After!.Start - route.Start;
            var reach = model.Geometry.DistanceMillimeters(route.Frames[^1].Position, window.To);
            var length = route.Frames.Zip(route.Frames.Skip(1),
                (p, q) => model.Geometry.DistanceMillimeters(p.Position, q.Position)).Sum();
            double Reserve(double travel) =>
                (available - Math.Max(PlaybackSession.LogicStep, travel) - Epsilon) / route.Duration;
            // 先尝试沿轨和离屏等速，再保留按速度上限计算的最晚收手时刻。
            return (Reserve(available * reach / Math.Max(Epsilon, length + reach)),
                Reserve(reach / model.MaxSpeedMillimetersPerSecond));
        }
        var ls = Scale(left, l);
        var rs = Scale(right, r);
        foreach (var scale in new[] { Math.Min(ls.Balanced, rs.Balanced), Math.Min(ls.Latest, rs.Latest) })
            if (scale < 1 && Math.Min(l.Duration, r.Duration) * scale >= PlaybackSession.LogicStep)
                yield return (l.Scale(scale), r.Scale(scale));
    }

    private static HandPlan TryPair(HandPlan plan, Window left, Window right, ChartNote a, ChartNote b,
        HumanMotionModel model, CancellationToken token, PlannedStroke? exit = null, bool inwardOnly = false, IReadOnlySet<int>? touches = null)
    {
        var candidates = new List<(Route Left, Route Right, bool Pinched, bool Swapped, double Cost)>();
        var deadline = plan.Chart.Notes.Where(n => n.Kind is NoteKind.Tap or NoteKind.Hold &&
                n.Time > a.SlideStartTime + Epsilon).Select(n => PlannerTimingFeedback.LastTickBeforeEarlyWindow(n.Time))
            .DefaultIfEmpty(double.PositiveInfinity).Min();
        var chord = left.After is { Channel: InputChannel.Button } lTap && right.After is { Channel: InputChannel.Button } rTap &&
            Math.Abs(plan.Chart.Notes[lTap.NoteId].Time - plan.Chart.Notes[rTap.NoteId].Time) < Epsilon;
        var routes = InwardRoutes(a, b, model);
        if (!inwardOnly) routes = routes.Concat(Routes(a, b, model, deadline));
        foreach (var (first, second) in routes)
        {
            token.ThrowIfCancellationRequested();
            if (model.HasCollision(first.Frames, second.Frames)) continue;
            var closest = first.Frames.Zip(second.Frames).MinBy(f => f.First.Position.DistanceTo(f.Second.Position));
            // 纵掌的前缘接近时，掌心仍相距一整掌。此时左右反序也会绞臂。
            var near = first.Inward || model.Geometry.DistanceMillimeters(
                closest.First.Position, closest.Second.Position) < 4 * model.HandBodyRadiusMillimeters;
            var xGap = closest.First.Position.X - closest.Second.Position.X;
            foreach (var (one, two, gap) in new[] { (first, second, xGap), (second, first, -xGap) })
            foreach (var (l, r) in ExitTimings(one, two, left, right, model, chord))
            {
                var effort = l.Inward
                    ? Math.Abs(Math.Log(2 * l.Duration / Math.Min(a.Duration, b.Duration)))
                    : Math.Max(l.Note.Duration / l.Duration, r.Note.Duration / r.Duration);
                var cost = Cost(left, l, model) + Cost(right, r, model);
                if (!double.IsFinite(cost)) continue;
                var crossed = l.Frames.Zip(r.Frames, (x, y) =>
                    Math.Max(0, x.Position.X - y.Position.X)).Average();
                // 两掌靠拢时优先避免左右反序，其次让打完星头或复打的手就地起滑。
                var pinched = near && gap > Epsilon;
                var swapped = !left.Follows(l.Note.Id) || !right.Follows(r.Note.Id);
                candidates.Add((l, r, pinched, swapped, cost + 4 * crossed + 2 * effort));
            }
        }
        var probe = new DemandCoverageProbe(plan.Chart);
        var covered = touches?.Select(id => new CoveredDemand(id, [a.Id, b.Id])).ToArray();
        var group = touches == null ? null : plan.Chart.Notes.Where(n => n.Id == a.Id || n.Id == b.Id || touches.Contains(n.Id)).ToArray();
        bool CanPull(IReadOnlyList<InputEvent> inputs) => group == null
            ? probe.IsCoveredByInputs(a, inputs) && probe.IsCoveredByInputs(b, inputs)
            : probe.IsCoveredTogether(group, inputs);
        foreach (var (l, r, _, _, _) in candidates.OrderBy(c => c.Pinched).ThenBy(c => c.Swapped)
                     .ThenBy(c => c.Left.Ending).ThenBy(c => c.Cost))
        {
            token.ThrowIfCancellationRequested();
            HandTrack[] local = [new(HandSide.Left, l.Frames), new(HandSide.Right, r.Frames)];
            var inputs = new HandReplay(local).Events;
            if (!CanPull(inputs)) continue;
            var added = new List<PlannedStroke>();
            foreach (var (route, hand) in new[] { (l, HandSide.Left), (r, HandSide.Right) })
            {
                added.Add(new(route.Note.Id, hand, route.Start, route.End, InputChannel.Touch, HandTechnique.Slide)
                    {
                        Method = route.Ending switch
                        {
                            Finish.ShortReturn => "inward-return",
                            Finish.Close => "inward-release",
                            _ => "paired-slide"
                        }
                    });
                if (route.Note.SlidePath!.IsWifi)
                    added.Add(added[^1] with { NoteId = route.Note == a ? b.Id : a.Id });
            }
            if (exit != null) added.Add(exit with { Method = "paired-slide-exit" });
            HandPlan? Test(Route x, Route y) => TechniqueVerification.Replace(plan,
                [Join(left, x, model), Join(right, y, model)], added, model, token, replaced: touches, covered: covered);
            if (Test(l, r) is { } improved) return improved;

            // 屏上有下一条等待激活的轨时，整掌可能先扫掉它的起判区。尝试让一侧收指，维持手心轨迹和实体宽度。
            if (a.SlidePath!.IsWifi || !plan.Chart.Notes.Any(n => n.Kind == NoteKind.Slide &&
                    n.SlideStartTime > a.SlideStartTime + Epsilon && n.Time <= Math.Max(l.End, r.End))) continue;
            foreach (var (x, y) in new[] { (l.Narrow(), r), (l, r.Narrow()) })
            {
                var narrow = new HandReplay([new(HandSide.Left, x.Frames), new(HandSide.Right, y.Frames)]).Events;
                if (CanPull(narrow) && Test(x, y) is { } safe)
                    return safe;
            }
        }
        return plan;
    }

    private static double Cost(Window window, Route route, HumanMotionModel model)
    {
        var start = route.Frames[0];
        var end = route.Frames[^1];
        var entryTime = start.Time - (window.Before?.End ?? start.Time - 1);
        var exitTime = (window.After?.Start ?? end.Time + 1) - end.Time;
        if (entryTime < PlaybackSession.LogicStep - Epsilon || exitTime < PlaybackSession.LogicStep - Epsilon)
            return double.PositiveInfinity;
        var approach = model.EvaluateTransition(window.Hand, window.From, 0, start.Position, entryTime);
        var leave = model.EvaluateTransition(window.Hand, end.Position, 0, window.To, exitTime);
        if (!approach.Feasible || window.After != null && !leave.Feasible) return double.PositiveInfinity;
        var speed = model.PreferredSpeedMillimetersPerSecond / model.Geometry.JudgementRadiusMillimeters;
        var incoming = Velocity(window.From, start.Position, entryTime);
        var outgoing = Velocity(end.Position, window.To, exitTime);
        var entry = Velocity(start, route.Frames[1]);
        var exit = Velocity(route.Frames[^2], end);
        // 前一动作的动量随着空档衰减。比较方向与速度的变化，避免刚扫到键就掉头横跨。
        double Turn(ChartPoint from, ChartPoint to, double gap) =>
            from.DistanceTo(to) / speed * Math.Exp(-gap / model.PreferredStrikeIntervalSeconds);
        var effort = Turn(window.Incoming, incoming, entryTime) + Turn(incoming, entry, entryTime);
        if (window.After != null) effort += Turn(exit, outgoing, exitTime);
        return approach.Cost + (window.After != null ? leave.Cost : 0) + effort +
            Math.Abs(route.Start - route.Note.SlideStartTime) / Math.Min(route.Note.Duration, model.PreferredStrikeIntervalSeconds) * 3;
    }

    // 离屏动作沿滑轨切线收放。用三次 Hermite 曲线连接前后速度，余量不足时向匀速段靠拢。
    private static void Connect(List<HandFrame> frames, double arrival, ChartPoint to,
        ChartPoint incoming, ChartPoint outgoing, HumanMotionModel model)
    {
        var start = frames[^1];
        var duration = arrival - start.Time;
        var distance = start.Position.DistanceTo(to);
        if (distance <= Epsilon) return;
        var speed = distance / duration;
        var maximum = model.MaxSpeedMillimetersPerSecond / model.Geometry.JudgementRadiusMillimeters;
        var blend = Math.Clamp(maximum / speed - 1, 0, 1);
        ChartPoint Tangent(ChartPoint v) => ChartPoint.Lerp(default, v,
            duration * Math.Min(1, speed / Math.Max(Epsilon, v.DistanceTo(default))));
        var a = Tangent(incoming);
        var b = Tangent(outgoing);
        var steps = (int)Math.Ceiling(duration * PlaybackSession.LogicHz);
        for (var i = 1; i < steps; i++)
        {
            var u = i / (double)steps;
            var point = ChartPoint.Lerp(start.Position, to, u * u * (3 - 2 * u));
            var s = u * (1 - u);
            point = new(point.X + s * ((1 - u) * a.X - u * b.X), point.Y + s * ((1 - u) * a.Y - u * b.Y));
            frames.Add(new(start.Time + duration * u, ChartPoint.Lerp(ChartPoint.Lerp(start.Position, to, u), point, blend), []));
        }
    }

    private static HandTrack Join(Window window, Route route, HumanMotionModel model)
    {
        var original = window.Track?.Frames ?? [];
        var frames = original.Take(window.First).ToList();
        double Travel(ChartPoint a, ChartPoint b) => Math.Max(PlaybackSession.LogicStep,
            model.Geometry.DistanceMillimeters(a, b) / model.PreferredSpeedMillimetersPerSecond);
        var approach = route.Start - Travel(window.From, route.Frames[0].Position);
        if (frames.Count == 0 || frames[^1].Time < approach - Epsilon) frames.Add(new(approach, window.From, []));
        Connect(frames, route.Start, route.Frames[0].Position, approach <= window.Before?.End ? window.Incoming : default,
            Velocity(route.Frames[0], route.Frames[1]), model);
        frames.AddRange(route.Frames);
        var last = frames[^1].Position;
        if (window.After is { } next)
        {
            var departure = next.Start - Travel(last, window.To);
            if (route.End < departure - Epsilon) frames.Add(new(departure, last, []));
            var outgoing = window.Last + 1 < original.Count ? Velocity(original[window.Last], original[window.Last + 1]) : default;
            Connect(frames, next.Start, window.To, departure <= route.End ? Velocity(route.Frames[^2], route.Frames[^1]) : default,
                outgoing, model);
            frames.AddRange(original.Skip(window.Last));
        }
        else frames.Add(new(route.End + .25, last, []));
        return new(window.Hand, frames);
    }

    private static bool OpposingLines(ChartNote a, ChartNote b) =>
        a.SlidePath!.Segments is [{ Shape: "-" }] && b.SlidePath!.Segments is [{ Shape: "-" }] &&
        a.StartPosition == b.EndPosition && b.StartPosition == a.EndPosition;

    // 对向重叠直线共享实际触摸输入。先合拢再向外带到各自的末区，也可纵掌内收直接放手。
    // 两种短动作都必须独立完成两条轨的判定，不能借用下一拍的按键。
    private static IEnumerable<(Route First, Route Second)> InwardRoutes(ChartNote a, ChartNote b, HumanMotionModel model)
    {
        if (!OpposingLines(a, b)) yield break;
        var p = a.SlidePath!.PointAt(0);
        var q = b.SlidePath!.PointAt(0);
        var span = p.DistanceTo(q);
        var radius = model.Geometry.JudgementRadiusMillimeters;
        // 纵放整掌，内端之间各留一个采样的移动余量，不能把两只手心叠在中点。
        var gap = Math.Max(PalmHalfLength, model.HandBodyRadiusMillimeters / radius) +
            PlaybackSession.LogicStep * model.PreferredSpeedMillimetersPerSecond / radius;
        var reach = span / 2 - gap;
        if (reach <= 0) yield break;
        var turn = Math.Max(PalmRadius, Clearance(model));
        var toCenter = span / 2 - turn;
        var tailA = SlidePath.TouchPosition("B" + a.StartPosition);
        var tailB = SlidePath.TouchPosition("B" + b.StartPosition);
        // 先尝试用半段时长完成动作。慢轨若过早进入尾区，可放慢动作，保持路径不变。
        var duration = Math.Min(a.Duration, b.Duration);
        foreach (var travel in new[] { duration / 2, duration })
        foreach (var shift in new[] { 0, .06, -.06, .12, -.12 })
        {
            var start = a.SlideStartTime + shift;
            if (travel < PlaybackSession.LogicStep || start < Math.Max(a.Time, b.Time)) continue;
            // 穿心直线在 C 区两侧折返，向外带回同侧 B 区时用掌缘再次压到 A 区。
            // 掌心不用回到外圈。按实际路程分配往返时间，转向处速度为零。
            if (Math.Abs(a.StartPosition - a.EndPosition) == 4 && turn < tailA.DistanceTo(default))
            {
                Route Brush(ChartNote note, ChartPoint from, ChartPoint to, ChartPoint end)
                {
                    var middle = ChartPoint.Lerp(from, to, toCenter / span);
                    var approach = travel * toCenter / (toCenter + middle.DistanceTo(end));
                    var points = new List<ContactPoint> { new(start, from) };
                    void Move(ChartPoint origin, ChartPoint target, double offset, double dt)
                    {
                        var count = Math.Max(2, (int)Math.Ceiling(dt * PlaybackSession.LogicHz));
                        for (var i = 1; i <= count; i++)
                        {
                            var u = (double)i / count;
                            points.Add(new(start + offset + u * dt, ChartPoint.Lerp(origin, target, u * u * (3 - 2 * u))));
                        }
                    }
                    Move(from, middle, 0, approach);
                    Move(middle, end, approach, travel - approach);
                    return new(note, ContactFrames(points.ToArray(), InputChannel.Touch, 0), Finish.ShortReturn);
                }
                yield return (Brush(a, p, q, tailA), Brush(b, q, p, tailB));
            }

            Route Close(ChartNote note, ChartPoint from, ChartPoint to)
            {
                var axis = new ChartPoint((to.X - from.X) / span, (to.Y - from.Y) / span);
                var end = ChartPoint.Lerp(from, to, reach / span);
                // 合掌末段减速。匀速冲到最里侧会把向内的速度带到离屏段，导致两臂在下一拍前相交。
                var count = Math.Max(2, (int)Math.Ceiling(travel * PlaybackSession.LogicHz));
                var points = new ContactPoint[count + 1];
                for (var i = 0; i <= count; i++)
                {
                    var u = (double)i / count;
                    points[i] = new(start + u * travel, ChartPoint.Lerp(from, end, u + u * u * (1 - u)), axis);
                }
                return new(note, ContactFrames(points, InputChannel.Touch, 0), Finish.Close, axis);
            }
            yield return (Close(a, p, q), Close(b, q, p));
        }
    }

    private static IEnumerable<(Route First, Route Second)> Routes(ChartNote a, ChartNote b, HumanMotionModel model, double deadline)
    {
        var p0 = a.SlidePath!.PointAt(0);
        var q0 = b.SlidePath!.PointAt(0);
        var span = p0.DistanceTo(q0);
        var axis = span > Epsilon ? new ChartPoint((p0.X - q0.X) / span, (p0.Y - q0.Y) / span) : new ChartPoint(1, 0);
        if (a.SlidePath.IsWifi)
        {
            // 相邻双扇形的三路判定同时推进。沿两轨的角平分线横掌下划，避免偏向其中一条。
            if (Math.Abs(a.Duration - b.Duration) > Epsilon ||
                Math.Abs(PatternAnalyzer.ButtonStep(a.StartPosition, b.StartPosition)) != 1) yield break;
            var mid = ChartPoint.Lerp(p0, q0, .5);
            var down = ChartPoint.Lerp(default, mid, -1 / mid.DistanceTo(default));
            foreach (var shift in new[] { 0, -.06, .06, -.12, .12 })
            {
                var start = a.SlideStartTime + shift;
                var end = a.EndTime + Pulse;
                if (start >= end || start < Math.Max(a.Time, b.Time)) continue;
                Route Palm(ChartNote n, int side) => new(n,
                    ContactFrames(WifiPalm(down, axis, side, start, end, .55), InputChannel.Touch, 0));
                yield return (Palm(a, 1), Palm(b, -1));
            }
            yield break;
        }
        var clearance = Clearance(model);
        var count = Math.Max(2, (int)Math.Ceiling(Math.Max(a.Duration, b.Duration) * PlaybackSession.LogicHz));
        var equalDuration = Math.Abs(a.Duration - b.Duration) < Epsilon;
        // 折线常在后半段才穿心。由两轨接近圆心的时刻求接力点，检查折返能否接到对方出口。
        var center = .5;
        if (equalDuration && !MeetAtCenter(a, b, model))
            center = Enumerable.Range(0, count + 1).Select(i => i / (double)count).MinBy(t =>
                a.SlidePath.PointAt(t).DistanceTo(default) + b.SlidePath.PointAt(t).DistanceTo(default));
        var returnAtCenter = equalDuration && center >= .5 &&
            a.SlidePath.PointAt(center).DistanceTo(default) < clearance &&
            b.SlidePath.PointAt(center).DistanceTo(default) < clearance &&
            a.SlidePath.PointAt(2 * center - 1).DistanceTo(b.SlidePath.PointAt(1)) < PalmRadius &&
            b.SlidePath.PointAt(2 * center - 1).DistanceTo(a.SlidePath.PointAt(1)) < PalmRadius;

        // 对向穿心轨的入弯方向可以和起点连线相差很大。沿中心切线留位，避免硬挤回起点轴。
        ChartPoint TurnBack(SlidePath path, double t)
        {
            var point = path.PointAt(Math.Min(t, 2 * center - t));
            if (point.DistanceTo(default) >= clearance) return point;
            var tangent = path.TangentAt(center);
            var offset = clearance + point.X * tangent.X + point.Y * tangent.Y;
            return new(point.X - offset * tangent.X, point.Y - offset * tangent.Y);
        }

        (ChartPoint, ChartPoint) Sample(RouteKind kind, double progress)
        {
            if (kind == RouteKind.TurnBack)
                return (TurnBack(a.SlidePath, progress), TurnBack(b.SlidePath, progress));

            var p = a.SlidePath.PointAt(progress);
            var q = b.SlidePath.PointAt(progress);
            if (kind == RouteKind.Direct) return (p, q);

            // 两手跟随两星的中点。遇到轨道交会时顺着原侧接另一条星，连续转向并留出掌宽。
            var mid = ChartPoint.Lerp(p, q, .5);
            var x = ((p.X - q.X) * axis.X + (p.Y - q.Y) * axis.Y) / 2;
            var half = span / 2;
            var h = half > clearance && Math.Abs(x) < half ?
                Math.Sqrt(clearance * clearance + x * x * (1 - clearance * clearance / (half * half))) :
                Math.Max(clearance, Math.Abs(x));
            // 对向弯轨多次经过起点轴的法线，仅在真正过中心时接手。
            var offset = returnAtCenter ? (center - progress) * a.SlidePath.Length : x;
            var side = Math.Clamp(offset / clearance, -1, 1);
            var delta = new ChartPoint(h * axis.X + (p.X - mid.X - x * axis.X) * side,
                h * axis.Y + (p.Y - mid.Y - x * axis.Y) * side);
            return (new(mid.X + delta.X, mid.Y + delta.Y), new(mid.X - delta.X, mid.Y - delta.Y));
        }

        foreach (var kind in new[] { RouteKind.Direct, RouteKind.Split, RouteKind.TurnBack })
        foreach (var ease in new[] { false, true })
        {
            if (kind == RouteKind.Direct && ease || kind == RouteKind.TurnBack && !returnAtCenter) continue;
            var ca = new ContactPoint[count + 1];
            var cb = new ContactPoint[count + 1];
            var delay = 0d;
            for (var i = 0; i <= count; i++)
            {
                var t = (double)i / count;
                var (p, q) = Sample(kind, ease ? t * t : t);
                if (equalDuration && i > 0)
                {
                    // 两手同步补足该段所需时间。过弯后仍按原速度走，保留后续节拍间隔。
                    var distance = Math.Max(model.Geometry.DistanceMillimeters(ca[i - 1].Position, p),
                        model.Geometry.DistanceMillimeters(cb[i - 1].Position, q));
                    var extra = distance / model.MaxSpeedMillimetersPerSecond - a.Duration / count;
                    if (extra > 0) delay += extra + Epsilon;
                }
                ca[i] = new(a.SlideStartTime + t * a.Duration + delay, p);
                cb[i] = new(b.SlideStartTime + t * b.Duration + delay, q);
            }
            // 起点连线上的投影可能换序，实际轨道仍分居左右。两掌沿原轨始终留得下手宽时，
            // 先各自划到尾点。原轨赶不上前后拍或判定失败时仍可试分页。
            var side = Math.Sign(p0.X - q0.X);
            var diameter = 2 * model.HandBodyRadiusMillimeters / model.Geometry.JudgementRadiusMillimeters;
            var ending = kind == RouteKind.Direct && equalDuration &&
                ca.Zip(cb).All(pair => side * (pair.First.Position.X - pair.Second.Position.X) >= diameter)
                ? Finish.Separate : Finish.Full;
            foreach (var shift in new[] { 0, .06, -.06, .12, -.12 })
            {
                var first = new Route(a, ContactFrames(ca, InputChannel.Touch, shift), ending);
                var second = new Route(b, ContactFrames(cb, InputChannel.Touch, shift), ending);
                yield return (first, second);
                // 有下一拍外键时把收手压到早窗前。速度和判定仍检查实际生成的轨迹。
                var scale = (deadline - first.Start) / Math.Max(first.Duration, second.Duration);
                if (scale * Math.Min(first.Duration, second.Duration) < PlaybackSession.LogicStep || scale >= 1) continue;
                yield return (first.Scale(scale), second.Scale(scale));
            }
        }
    }
}
