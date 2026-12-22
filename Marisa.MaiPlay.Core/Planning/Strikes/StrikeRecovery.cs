using static MaiPlay.Core.ContactTrajectoryCompiler;

namespace MaiPlay.Core;

// 按真实按下边沿和前后占手检查漏掉的头判。每个改法都替换整段动作并重放整谱。
internal static class StrikeRecovery
{
    private const double Epsilon = 1e-8;
    private sealed record Route(HandSide Hand, HandFrame[] Frames, PlannedStroke[] Strokes);

    internal static HandPlan Improve(HandPlan plan, HumanMotionModel model, CancellationToken token)
    {
        plan = HoldPosture.Improve(plan, model, token);
        var original = plan;
        foreach (var error in plan.Errors)
        {
            token.ThrowIfCancellationRequested();
            var note = error.Note;
            if (note.Kind == NoteKind.Slide || plan != original && !plan.Errors.Any(e => e.Note.Id == note.Id)) continue;
            plan = note.Kind switch
            {
                NoteKind.TouchHold => CombineHolds(plan, note, model, token),
                NoteKind.Hold => SweepIntoHolds(plan, note, model, token),
                NoteKind.Tap when error.DifferenceSeconds < 0 =>
                    AlignTail(plan, error, model, token) ?? ReturnToStart(plan, error, model, token) ??
                    AvoidEarlyStrike(plan, error, model, token),
                NoteKind.Touch => AvoidMask(plan, note, model, token),
                NoteKind.Tap => RingExit(plan, note, model, token),
                _ => null
            } ?? plan;
        }
        return plan;
    }

    private static HandPlan? Replace(HandPlan plan, HumanMotionModel model, CancellationToken token, params Route[] routes)
    {
        if (routes.Any(r => r.Frames.Zip(r.Frames.Skip(1)).Any(p => p.First.Time >= p.Second.Time))) return null;
        var strokes = routes.SelectMany(r => r.Strokes).ToArray();
        var ids = strokes.Select(s => s.NoteId).ToHashSet();
        var tracks = TechniqueVerification.Join(plan, ids, h => routes.FirstOrDefault(r => r.Hand == h)?.Frames, model);
        return tracks == null ? null : TechniqueVerification.Replace(plan, tracks, strokes, model, token);
    }

    // 末区和下一颗键重合时，按实际进入 A 区的时刻对齐头判。保留完整出手路径，
    // 把原本留给同手重复敲键的时间用来送完滑轨。
    private static HandPlan? AlignTail(HandPlan plan, PlaybackEvent error, HumanMotionModel model, CancellationToken token)
    {
        var strike = plan.Strokes.FirstOrDefault(s => s.NoteId == error.Note.Id && s.Channel == InputChannel.Button &&
            s.Technique == HandTechnique.Strike);
        if (strike == null) return null;
        var slide = plan.Strokes.LastOrDefault(s => s.Hand == strike.Hand && s.Start < strike.Start);
        if (slide?.Technique != HandTechnique.Slide || slide.End > strike.Start ||
            error.Time <= slide.Start || error.Time >= slide.End ||
            plan.Chart.Notes[slide.NoteId].EndPosition != error.Note.StartPosition ||
            plan.Strokes.Any(s => s.SweepFromNoteId == strike.NoteId)) return null;
        if (!PlannerTimingFeedback.EarlyButtonContacts(plan, [error]).Any(e => e.Action == slide)) return null;
        var track = plan.Replay.TrackFor(slide.Hand)!;
        var path = track.Frames.Where(f => f.Time >= slide.Start && f.Time <= slide.End).ToArray();
        if (path.Length < 2 || path[0].Time != slide.Start || path[^1].Time != slide.End ||
            path[^1].Contacts.Count != 0) return null;
        var scale = Math.Min((error.Note.Time - slide.Start) / (error.Time - slide.Start),
            (strike.End - slide.Start) / (slide.End - slide.Start));
        var timed = path.Select(f => f with { Time = slide.Start + (f.Time - slide.Start) * scale }).ToArray();
        var replacement = track with { Frames = [.. track.Frames.TakeWhile(f => f.Time < slide.Start), .. timed,
            .. track.Frames.SkipWhile(f => f.Time <= strike.End)] };
        return TechniqueVerification.Replace(plan, plan.Tracks.Select(t => t == track ? replacement : t).ToArray(),
            [slide with { End = timed[^1].Time }], model, token, replaced: new HashSet<int> { strike.NoteId },
            covered: [new(strike.NoteId, [slide.NoteId])]);
    }

    // 同区 EX 头提前被滑轨带走时，原定的按键会抢掉下一颗。保留两次击打，收起划轨手的掌面。
    private static HandPlan? AvoidEarlyStrike(HandPlan plan, PlaybackEvent error, HumanMotionModel model, CancellationToken token)
    {
        var lead = plan.Results.Where(r => r.Note.Kind == NoteKind.Tap && r.Note.IsEx &&
                r.Note.StartPosition == error.Note.StartPosition && r.Note.Time < error.Note.Time &&
                Math.Abs(error.Time - r.Note.Time) <= HeadJudgements.EarlyInputWindow)
            .MaxBy(r => r.Note.Time);
        if (lead == null) return null;
        foreach (var (slide, _, _) in PlannerTimingFeedback.EarlyButtonContacts(plan, [lead]))
        {
            var track = plan.Replay.TrackFor(slide.Hand)!;
            var path = track.Frames.Where(f => f.Time >= slide.Start && f.Time <= slide.End).ToArray();
            if (path.Length < 2 || path[0].Time != slide.Start || path[^1].Time != slide.End ||
                path[0].Contacts.Count != 1 || path[^1].Contacts.Count != 0) continue;
            var points = path.Select(f => new ContactPoint(f.Time, f.Position)).ToArray();
            var fingers = ContactFrames(points, InputChannel.Touch, 0, ContactProfile.Fingertips);
            var result = TechniqueVerification.Replace(plan, plan.Tracks.Select(t => t != track ? t :
                t with { Frames = [.. t.Frames.TakeWhile(f => f.Time < slide.Start), .. fingers,
                    .. t.Frames.SkipWhile(f => f.Time <= slide.End)] }).ToArray(), [slide], model, token, new HashSet<int> { error.Note.Id });
            if (result != null) return result;
        }
        return null;
    }

    // 横掌压住邻区时，另一手落下也没有新的按下边沿。保持掌心和长按时长，只收窄手形。
    private static HandPlan? AvoidMask(HandPlan plan, ChartNote touch, HumanMotionModel model, CancellationToken token)
    {
        foreach (var hold in plan.Strokes.Where(s => plan.Chart.Notes[s.NoteId].Kind == NoteKind.TouchHold &&
            s.Start < touch.Time && s.End > touch.Time))
        {
            var track = plan.Replay.TrackFor(hold.Hand)!;
            var first = track.Frames.FirstOrDefault(f => f.Time == hold.Start);
            if (first == null || first.Contacts.Count < 2 || !first.Contacts.Any(c =>
                ContactMapper.AreasAt(c.Channel, new(first.Position.X + c.Offset.X, first.Position.Y + c.Offset.Y),
                    c.Radius).Contains(touch.TouchArea))) continue;
            var contact = Contacts(first.Position, InputChannel.Touch, ContactProfile.Palm);
            var replacement = track with { Frames = track.Frames.Select(f =>
                f == first ? f with { Contacts = contact } : f).ToArray() };
            var result = TechniqueVerification.Replace(plan, plan.Tracks.Select(t => t == track ? replacement : t).ToArray(),
                [hold], model, token, new HashSet<int> { touch.Id });
            if (result != null) return result;
        }
        return null;
    }

    // 同时收尾、分批出现的长按按左右分区。先按第一处，下一处出现时同掌展开，保住旧区的持续输入。
    private static HandPlan? CombineHolds(HandPlan plan, ChartNote note, HumanMotionModel model, CancellationToken token)
    {
        var holds = plan.Chart.Notes.Where(n => n.Kind == NoteKind.TouchHold && Math.Abs(n.EndTime - note.EndTime) < Epsilon)
            .OrderBy(n => TouchCentre(n.TouchArea).X).ToArray();
        if (holds.Length < 3) return null;
        var release = plan.Strokes.Where(s => holds.Any(n => n.Id == s.NoteId)).Select(s => s.End).DefaultIfEmpty(note.EndTime).Min();
        if (holds.Length > 4)
        {
            // 长按逐个亮起时，在同一手掌范围内依次落指，已经压住的指尖不抬起。
            var fingers = Fingers(default, InputChannel.Touch);
            if (RelayCenter(plan, holds, fingers, release, model, token) is { } relay) return relay;
            for (var split = Math.Max(1, holds.Length - fingers.Length); split <= Math.Min(fingers.Length, holds.Length - 1); split++)
            {
                var left = Spread(holds[..split], HandSide.Left, fingers, release);
                var right = Spread(holds[split..], HandSide.Right, fingers, release);
                if (left != null && right != null && Replace(plan, model, token, left, right) is { } result) return result;
            }
            return null;
        }
        Route? Press(ChartNote[] group, HandSide hand)
        {
            var ordered = group.OrderBy(n => n.Time).ToArray();
            var first = ordered[0];
            var last = ordered[^1];
            if (release <= last.Time) return null;
            var origin = TouchCentre(first.TouchArea);
            var target = TouchCentre(last.TouchArea);
            var distance = origin.DistanceTo(target);
            if (distance > 2 * PalmHalfLength || group.Length > 1 && distance < Epsilon) return null;
            var mid = ChartPoint.Lerp(origin, target, .5);
            var frames = new List<ContactPoint>();
            if (distance > Epsilon)
            {
                var axis = new ChartPoint((target.X - origin.X) / distance, (target.Y - origin.Y) / distance);
                var travel = model.Geometry.DistanceMillimeters(origin, mid) / model.PreferredSpeedMillimetersPerSecond;
                if (last.Time > first.Time) frames.Add(new(first.Time, origin));
                if (last.Time - travel > first.Time + Epsilon) frames.Add(new(last.Time - travel, origin));
                frames.Add(new(last.Time, mid, axis));
            }
            else frames.Add(new(first.Time, origin));
            frames.Add(new(release, mid));
            return new(hand, ContactFrames(frames.ToArray(), InputChannel.Touch, 0),
                group.Select(n => new PlannedStroke(n.Id, hand, n.Time, release, InputChannel.Touch)
                    { Method = "staggered-hold" }).ToArray());
        }
        for (var split = holds.Length - 2; split <= 2; split++)
        {
            var left = Press(holds[..split], HandSide.Left);
            var right = Press(holds[split..], HandSide.Right);
            if (left != null && right != null && Replace(plan, model, token, left, right) is { } result) return result;
        }
        return null;
    }

    // C 与单侧内圈同时起按，两手先各守一区。先铺满的一手接住 C，另一手再向外展开。
    private static HandPlan? RelayCenter(HandPlan plan, ChartNote[] holds, HandContact[] tips, double release,
        HumanMotionModel model, CancellationToken token)
    {
        var center = holds.FirstOrDefault(n => n.TouchArea == "C");
        if (center == null || holds.Select(n => n.TouchArea).Distinct().Count() != holds.Length) return null;
        var left = holds.Where(n => n.TouchArea is "B5" or "B6" or "B7").OrderBy(n => n.Time).ToArray();
        var right = holds.Where(n => n.TouchArea is "B2" or "B3" or "B4").OrderBy(n => n.Time).ToArray();
        if (left.Length + right.Length + 1 != holds.Length || left.Length == 0 || right.Length == 0) return null;
        var startsRight = right[0].Time < left[0].Time;
        var (early, late) = startsRight ? (right, left) : (left, right);
        if (early[0].Time != center.Time || early[^1].Time <= center.Time || early[^1].Time >= late[0].Time)
            return null;

        var receiving = startsRight ? HandSide.Right : HandSide.Left;
        var starting = startsRight ? HandSide.Left : HandSide.Right;
        var join = early[^1].Time;
        var take = Spread([.. early, center with { Time = join, Duration = center.EndTime - join }], receiving, tips, release);
        var give = Spread([center, .. late], starting, tips, release);
        if (take == null || give == null) return null;

        // 两个来源短暂重叠。等第一根新手指落稳才松开 C，换支点期间掌心不离屏。
        var at = give.Frames[1];
        var lift = at.Time + Math.Min(.05, (give.Frames[2].Time - at.Time) / 2);
        var digit = give.Frames[0].Contacts.Single().Id;
        var frames = give.Frames.Take(2).Append(at with { Time = lift }).Concat(give.Frames.Skip(2))
            .Select(f => f.Time < lift ? f : f with { Contacts = f.Contacts.Where(c => c.Id != digit).ToArray() });
        give = give with
        {
            Frames = frames.ToArray(),
            Strokes = give.Strokes.Select(s => s.NoteId == center.Id ? s with { End = lift, Method = "hold-relay" } : s).ToArray()
        };
        take = take with
        {
            Strokes = take.Strokes.Select(s => s.NoteId == center.Id ? s with { Method = "hold-relay" } : s).ToArray()
        };
        return Replace(plan, model, token, give, take);
    }

    private static Route? Spread(ChartNote[] notes, HandSide hand, HandContact[] tips, double release)
    {
        var ordered = notes.OrderBy(n => n.Time).ToArray();
        if (release <= ordered[^1].Time) return null;
        var targets = ordered.Select(n => TouchCentre(n.TouchArea)).ToArray();
        var centre = new ChartPoint(targets.Average(p => p.X), targets.Average(p => p.Y));
        // 内圈下半弧横腕相对，拇指向下，小指向上。落点在各区靠内一侧，
        // 中指可以伸到 C，其余指腹不用越过已按下的手指。
        var side = hand == HandSide.Left ? -1 : 1;
        (string Digit, ChartPoint Pad) Inward(string area) => area switch
        {
            "C" => ("finger2", new(side * .150, .058)),
            "B2" when side > 0 => ("finger4", new(.303, -.106)),
            "B7" when side < 0 => ("finger4", new(-.303, -.106)),
            "B3" when side > 0 => ("finger1", new(.298, .158)),
            "B6" when side < 0 => ("finger1", new(-.298, .158)),
            "B4" when side > 0 => ("thumb", new(.206, .296)),
            "B5" when side < 0 => ("thumb", new(-.206, .296)),
            _ => default
        };
        var pads = ordered.Select(n => Inward(n.TouchArea)).ToArray();
        var inward = pads.All(p => p.Digit != null);
        if (inward) centre = new(side * .417, .045);
        // 其他手型的中心区用拇指，其余落点按从掌内到掌外排列，出音顺序不决定指序。
        var order = Enumerable.Range(0, ordered.Length).Where(i => ordered[i].TouchArea != "C")
            .OrderBy(i => targets[i].Y).ThenBy(i => side * targets[i].X)
            .ToArray();
        var contacts = new List<HandContact>();
        var frames = new List<HandFrame>();
        for (var i = 0; i < ordered.Length; i++)
        {
            var p = inward ? pads[i].Pad : targets[i];
            // 指腹可以落在区内靠掌心的一侧，避免为追逐传感区中心过度伸指。
            var reach = centre.DistanceTo(p);
            if (!inward && reach > .2)
            {
                var closer = ChartPoint.Lerp(centre, p, .2 / reach);
                if (ContactMapper.AreasAt(InputChannel.Touch, closer, tips[i].Radius) is [var area] &&
                    area == ordered[i].TouchArea) p = closer;
            }
            var offset = new ChartPoint(p.X - centre.X, p.Y - centre.Y);
            if (p.DistanceTo(centre) + tips[i].Radius > PalmHalfLength ||
                contacts.Any(c => c.Offset.DistanceTo(offset) < c.Radius + tips[i].Radius)) return null;
            var digit = inward ? pads[i].Digit :
                ordered[i].TouchArea == "C" ? "thumb" : tips[Array.IndexOf(order, i)].Id;
            contacts.Add(tips[i] with { Id = digit, Offset = offset, RigidGroup = inward ? "spread-inward" : "spread" });
            if (i + 1 == ordered.Length || ordered[i + 1].Time != ordered[i].Time)
                frames.Add(new(ordered[i].Time, centre, contacts.ToArray()));
        }
        frames.Add(new(release, centre, []));
        return new(hand, frames.ToArray(), ordered.Select(n => new PlannedStroke(n.Id, hand, n.Time, release,
            InputChannel.Touch) { Method = "spread-hold" }).ToArray());
    }

    // 一列快速 Touch 带向外圈长按，同手掠过，直接在末端 A 区按住。相互重叠的两列一起分手。
    private static HandPlan? SweepIntoHolds(HandPlan plan, ChartNote note, HumanMotionModel model, CancellationToken token)
    {
        var holds = plan.Chart.Notes.Where(n => n.Kind == NoteKind.Hold && n.Duration > 0 &&
            n.Time >= note.Time && n.Time < note.EndTime).ToArray();
        if (holds.Length is not (1 or 2)) return null;
        var routes = new List<Route>();
        foreach (var hold in holds)
        {
            var touches = plan.Chart.Notes.Take(hold.Id).Reverse().TakeWhile(n =>
                n.Kind == NoteKind.Touch && n.Time >= hold.Time - HeadJudgements.EarlyInputWindow).Reverse().ToArray();
            if (touches.Length < 2 || touches[^1].Time >= hold.Time ||
                touches.Zip(touches.Skip(1)).Any(pair => pair.First.Time >= pair.Second.Time)) return null;
            var end = hold.EndTime - Math.Min(.04, hold.Duration * .1);
            var anchor = TouchCentre("A" + hold.StartPosition);
            var hand = anchor.X < 0 ? HandSide.Left : HandSide.Right;
            if (routes.Any(r => r.Hand == hand) || end <= hold.Time) return null;
            var points = touches.Select(t => new ContactPoint(t.Time, TouchCentre(t.TouchArea))).ToList();
            points.Add(new(hold.Time, anchor));
            points.Add(new(end, anchor));
            var steps = touches.Append(hold).Select((n, i) =>
                new PlannedStroke(n.Id, hand, n.Time, points[i + 1].Time, InputChannel.Touch)
                { Method = "touch-into-hold" }).ToArray();
            routes.Add(new(hand, ContactFrames(points.ToArray(), InputChannel.Touch, 0), steps));
        }
        return Replace(plan, model, token, routes.ToArray());
    }

    // A/D 交界的连续双押可以用一掌顺着外圈扫。让同一手越过末组接到后面的相邻键。
    private static HandPlan? RingExit(HandPlan plan, ChartNote note, HumanMotionModel model, CancellationToken token)
    {
        var notes = plan.Chart.Notes;
        var first = note.Id;
        while (first > 0 && notes[first - 1].Kind == NoteKind.Tap &&
            notes[first].Time > notes[first - 1].Time && notes[first].Time - notes[first - 1].Time <= HumanMotionModel.FastSweepIntervalSeconds)
            first--;
        if (first == 0 || notes[first - 1].Kind != NoteKind.Touch) return null;
        var runs = notes.Take(first).Reverse()
            .TakeWhile(n => n.Kind == NoteKind.Touch && n.TouchArea is ['A' or 'D', _])
            .GroupBy(n => n.Time).Select(g => g.OrderBy(n => n.TouchArea[0]).ToArray()).ToArray();
        var beats = runs.TakeWhile(g => g.Length == 2 && g[0].TouchArea[0] == 'A' && g[1].TouchArea[0] == 'D')
            .Reverse().ToArray();
        if (beats.Length < 2 || notes[first].Time - beats[^1][0].Time > HumanMotionModel.FastSweepIntervalSeconds) return null;
        var entries = beats.Select(g => g[0]).Concat(notes.Skip(first).Take(note.Id - first + 1)).ToArray();
        static int Key(ChartNote n) => n.Kind == NoteKind.Touch ? n.TouchArea[1] - '0' : n.StartPosition;
        var direction = PatternAnalyzer.ButtonStep(Key(entries[0]), Key(entries[1]));
        if (Math.Abs(direction) != 1 || entries.Zip(entries.Skip(1)).Any(pair =>
                PatternAnalyzer.ButtonStep(Key(pair.First), Key(pair.Second)) != direction ||
                pair.Second.Time - pair.First.Time > HumanMotionModel.FastSweepIntervalSeconds) ||
            beats.Any(g => PatternAnalyzer.ButtonStep(Key(g[0]), Key(g[1])) != (direction > 0 ? 1 : 0))) return null;
        var targets = new List<(ChartNote Note, double Time)>();
        if (runs.Length > beats.Length && runs[beats.Length] is [var lead] && lead.TouchArea[0] == 'D' &&
            entries[0].Time - lead.Time <= HumanMotionModel.FastSweepIntervalSeconds &&
            PatternAnalyzer.ButtonStep(Key(lead), Key(beats[0][1])) == direction)
            targets.Add((lead, lead.Time));
        for (var i = 0; i < entries.Length; i++)
        {
            targets.Add((entries[i], entries[i].Time));
            if (i < beats.Length) targets.Add((beats[i][1], (entries[i].Time + entries[i + 1].Time) / 2));
        }
        var points = targets.Select(p => new ContactPoint(p.Time,
            TouchCentre(p.Note.Kind == NoteKind.Touch ? p.Note.TouchArea : "A" + p.Note.StartPosition))).ToList();
        points.Add(points[^1] with { Time = note.Time + Pulse });
        var frames = ContactFrames(points.ToArray(), InputChannel.Touch, 0);
        foreach (var hand in new[] { HandSide.Right, HandSide.Left })
        {
            var steps = targets.Select((t, i) => new PlannedStroke(t.Note.Id, hand, t.Time, points[i + 1].Time,
                InputChannel.Touch, HandTechnique.Rotation)
                { SweepFromNoteId = i > 0 ? targets[i - 1].Note.Id : null, Method = "touch-ring" }).ToArray();
            if (Replace(plan, model, token, new Route(hand, frames, steps)) is { } result) return result;
        }
        return null;
    }

    // 一条直星的出口马上成为双押，另一头又要在原位起滑。提早收起直星，
    // 划手折回原侧接复打和后续滑轨，另一手从侧面接出口键。
    private static HandPlan? ReturnToStart(HandPlan plan, PlaybackEvent error, HumanMotionModel model, CancellationToken token)
    {
        var at = error.Note.Time;
        foreach (var (early, _, _) in PlannerTimingFeedback.EarlyButtonContacts(plan, [error]))
        {
            var line = plan.Chart.Notes[early.NoteId];
            if (line.SlidePath?.Segments is not [{ Shape: "-" }] || line.EndPosition != error.Note.StartPosition) continue;
            var origin = line.StartPosition;
            var partner = plan.Chart.Notes.FirstOrDefault(n => n.Kind == NoteKind.Tap &&
                n.StartPosition == origin && Math.Abs(n.Time - at) < Epsilon);
            var next = plan.Chart.Notes.FirstOrDefault(n => n.SlidePath is { IsWifi: false } &&
                n.StartPosition == origin && Math.Abs(n.SlideStartTime - at) < Epsilon);
            if (partner == null || next == null) continue;
            var ids = new HashSet<int> { line.Id, error.Note.Id, partner.Id, next.Id };
            if (plan.Diagnostics!.SlideConnections.Any(c => ids.Contains(c.PreviousId) || ids.Contains(c.NextId)) ||
                plan.Strokes.Any(s => s.SweepFromNoteId is { } prev && (ids.Contains(s.NoteId) || ids.Contains(prev)))) continue;
            var returning = early.Hand;
            var other = returning == HandSide.Left ? HandSide.Right : HandSide.Left;
            var before = plan.Strokes.Where(s => s.Hand == returning && s.End <= early.Start).MaxBy(s => s.End);
            if (before == null) continue;
            var from = HumanMotionModel.PositionAt(plan.Replay.TrackFor(returning)!.Frames, before.End);
            var p = line.SlidePath.PointAt(0);
            var q = line.SlidePath.PointAt(1);
            var lift = PlannerTimingFeedback.LastTickBeforeEarlyWindow(at);
            // 外键指腹换到内屏掌心时，也给手型变化留出一段移动时间。
            var approach = model.Geometry.DistanceMillimeters(from, p) + model.HandBodyRadiusMillimeters;
            var share = approach / (approach + model.Geometry.DistanceMillimeters(p, q));
            var enter = Math.Max(line.SlideStartTime, before.End + Math.Max(PlaybackSession.LogicStep, (lift - before.End) * share));
            if (lift - enter <= PlaybackSession.LogicStep) continue;
            var pull = plan.Strokes.FirstOrDefault(s => s.NoteId == next.Id);
            if (pull == null || pull.Start <= at + Pulse) continue;
            var after = plan.Replay.TrackFor(pull.Hand)!.Frames.Where(f => f.Time >= pull.Start && f.Time <= pull.End).ToArray();
            if (after.Length < 2 || after[^1].Contacts.Count != 0) continue;
            HandFrame[] Tap(ChartNote n)
            {
                var pos = SlidePath.ButtonPosition(n.StartPosition, CabinetGeometry.ButtonRadius);
                return [new(at, pos, Fingers(pos, InputChannel.Button)), new(at + Pulse, pos, [])];
            }
            var sweep = ContactFrames([new(enter, p), new(lift, q)], InputChannel.Touch, 0);
            var tracks = TechniqueVerification.Join(plan, ids, h => h == returning
                ? [.. sweep, .. Tap(partner), .. after] : Tap(error.Note), model);
            if (tracks == null) continue;
            if (TechniqueVerification.Replace(plan, tracks, [
                early with { Start = enter, End = lift, FullPath = null, Method = "short-exit" },
                new(partner.Id, returning, at, at + Pulse, InputChannel.Button),
                new(error.Note.Id, other, at, at + Pulse, InputChannel.Button),
                pull with { Hand = returning }
            ], model, token) is { } solved) return solved;
        }
        return null;
    }
}
