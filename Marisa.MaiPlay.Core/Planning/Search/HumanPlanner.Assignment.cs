using static MaiPlay.Core.ContactTrajectoryCompiler;

namespace MaiPlay.Core;

public static partial class HumanPlanner
{
    private static State? Assign(State state, GameplayDemand demand, Motion motion, HandSide hand, double shift,
        string technique, int pattern, ButtonStep step, int direction, int branch, bool requiresSweepContinuation,
        PreparedSearch prepared, bool liftSweep = false)
    {
        if (!motion.Feasible) return null;
        var model = prepared.Model;
        var before = hand == HandSide.Left ? state.Left : state.Right;
        var other = hand == HandSide.Left ? state.Right : state.Left;
        var start = motion.Frames[0].Time + shift;
        var end = motion.Frames[^1].Time + shift;
        var inChain = prepared.ChainTails.ContainsKey(demand.Id);
        var hasPrevious = prepared.PreviousSlide.TryGetValue(demand.Id, out var previousId);
        var predecessor = hasPrevious ? before?.DemandId == previousId ? before : other?.DemandId == previousId ? other : null : null;
        var continuesSlide = predecessor == before && before is { FullSlide: true } &&
            Math.Abs(start - before.End) < Epsilon && before.Last.DistanceTo(motion.Frames[0].Position) < Epsilon;
        // 接力后再次入场要重新落手，不能从另一手接管前的旧位置补出一条扫动轨迹。
        var channel = direction == 0 ? demand.Channel : motion.Frames[0].Contacts[0].Channel;
        var continues = !liftSweep && !step.StartsSweep && direction != 0 && before is not null && before.Direction == direction &&
            before.Channel == channel && before.Note.StartPosition != demand.Note.StartPosition &&
            (step.SweepFrom is { } previousKey ? before.DemandId == previousKey.Id :
                before.Pattern == pattern || CanContinueSweep(before, demand, direction, start));
        // 单键紧接双扫，按谱面拍距连一次离键采样都放不下时，从刚按下的键心顺势扫入本列。
        if (!liftSweep && !continues && !requiresSweepContinuation && step.Beat.TwoHandChord &&
            channel == InputChannel.Button && direction != 0 &&
            before is { Direction: 0, Channel: InputChannel.Button, Note.Kind: NoteKind.Tap } &&
            demand.Start - before.Note.Time < Pulse + PlaybackSession.LogicStep &&
            PatternAnalyzer.ButtonStep(before.Note.StartPosition, demand.Note.StartPosition) == direction &&
            CanContinueSweep(before, demand, direction, start) && model.Geometry.DistanceMillimeters(before.Last, motion.Frames[0].Position) >
                (start - before.End) * model.MaxSpeedMillimetersPerSecond)
            continues = true;
        if (requiresSweepContinuation && direction != 0 && !continues) return null;
        var contactFrames = motion.Frames;
        var first = contactFrames[0].Position;
        var from = before?.Last ?? Rest(hand);
        var departure = before?.End ?? Math.Min(0, start - 1);
        if (liftSweep && before is { Note.Kind: NoteKind.Tap })
        {
            // 扫过上一键后抬手越过占用区，再接回同向扫动；实际释放帧替换原来的停留尾部。
            departure = before.Start + PlaybackSession.LogicStep;
            from = before.PositionAt(departure);
        }
        var distance = model.Geometry.DistanceMillimeters(from, first);
        if (continuesSlide)
        {
            departure = start;
            distance = 0;
        }
        else if (continues)
        {
            from = before!.Contact[0].Position;
            departure = before.Start;
            var sweep = RotationAngle(from, first, direction);
            var r0 = SweepRadius(channel, from);
            var r1 = SweepRadius(channel, first);
            // 变半径接力按较大半径的切向速度和径向速度合成上界。
            distance = r0 == r1 ? r0 * model.Geometry.JudgementRadiusMillimeters * sweep :
                double.Hypot(Math.Max(r0, r1) * sweep, r1 - r0) * model.Geometry.JudgementRadiusMillimeters;
        }
        else
        {
            if (start - departure < PlaybackSession.LogicStep - Epsilon) return null;
            // 搜索和轨迹生成使用同一段移动时间，空闲时按舒适速度提前出发。
            var travel = Math.Max(PlaybackSession.LogicStep, distance / model.PreferredSpeedMillimetersPerSecond);
            departure = Math.Max(departure, start - travel);
        }
        if (!continuesSlide && (start <= departure || distance > (start - departure) * model.MaxSpeedMillimetersPerSecond + Epsilon)) return null;
        var otherPosition = other is null ? Rest(Other(hand)) : other.PositionAt(start);
        // 空手可以让出空间。真实的同时接触仍要通过下方的轨迹碰撞检测。
        var idleDuringSweep = step.SweepFrom is not null && continues && (other is null || other.End <= start);
        // 扫动带到星头后，站位已付过代价。只有原手原位复打、接滑才沿用连续动作的姿态权重。
        var follows = before is not null && step.Beat.Lead?.Id == before.DemandId &&
            (before.Continues || before.GuidedStrike);
        // 上一条滑轨也可将手带到复打键。先正常计价从滑尾回到按钮，再以实际到达的手起滑。
        var guidedStrike = demand.Note.Kind == NoteKind.Tap && step.Beat.Lead is { } head && before is not null &&
            (follows || before.Note.Kind == NoteKind.Slide && before.Note.EndPosition == demand.Note.StartPosition &&
                Math.Abs(before.Note.SlideStartTime - head.Time) < Epsilon);
        var transition = continuesSlide
            ? new HumanMotionTransition(true, 0, 0, 0, hand == HandSide.Left ? first.X > otherPosition.X : first.X < otherPosition.X)
            : model.EvaluateTransition(hand, from, departure, first, start, idleDuringSweep ? null : otherPosition,
                distance, inChain || follows ? .1 : 1);
        if (!transition.Feasible) return null;
        // 同刻普通双押保留双手；被持续占用时，Touch 可以在窗口内依次击打。
        if (step.Beat.TwoHandChord && before is not null && before.Note.Kind != NoteKind.Slide && demand.Note.Kind != NoteKind.Slide &&
            Math.Abs(before.Note.Time - demand.Note.Time) < Epsilon &&
            !(before.Note.Kind == NoteKind.Touch && demand.Note.Kind == NoteKind.Touch && other is not null &&
              other.Start < demand.Start - .15 && other.End > demand.Start + .15)) return null;
        // 同一模板的时移与分手、前驱状态无关，整轮搜索只生成一次。
        var contact = contactFrames;
        if (shift != 0 && !prepared.ShiftedContacts.TryGetValue((contactFrames, shift), out contact))
        {
            contact = new HandFrame[contactFrames.Length];
            for (var i = 0; i < contact.Length; i++)
                contact[i] = contactFrames[i] with { Time = contactFrames[i].Time + shift };
            prepared.ShiftedContacts.Add((contactFrames, shift), contact);
        }
        // 夹音的时移是分手的一部分，不能在 AlignTaps 里当作独立点按移回原拍。
        if (step.Beat.MixedInterval > 0 && technique == "free" && demand.Note.Kind == NoteKind.Touch)
            technique = "mixed-rhythm";
        var action = new Action(demand.Id, demand.Note, hand, channel, contact, from, departure,
            continues ? before!.DemandId : null,
            start, end, inChain ? continuesSlide ? "one-stroke-continue" : predecessor is not null && predecessor.Hand != hand
                ? "one-stroke-relay" : "one-stroke-entry" : technique, pattern, direction, branch, motion.Profile)
        {
            ContinuesSlide = continuesSlide, FullSlide = motion.FullSlide,
            SweepCache = continues ? prepared.SweepCache : null,
            GuidedStrike = guidedStrike, FullPath = motion.FullPath
        };
        // 连扫抢到后继键或碰到另一只手时，保留抬手越过再落键的候选。
        State? TryLift() => continues && channel == InputChannel.Button && demand.Note.Kind == NoteKind.Tap
            ? Assign(state, demand, motion, hand, shift, technique, pattern, step, direction, branch,
                false, prepared, liftSweep: true) : null;
        if (continues && SweepsFutureButton(before!, action, prepared)) return TryLift();
        // 并扫接单扫时，前手停在键缝上可能还压着后手即将进入的键。优先让前手先放开。
        var masked = channel == InputChannel.Button && other is { Continues: true, Channel: InputChannel.Button,
            Note.Kind: NoteKind.Tap } && other.End > start - PlaybackSession.LogicStep &&
            other.Start < start && other.Note.Time < demand.Start &&
            PatternAnalyzer.ButtonStep(demand.Note.StartPosition, other.Note.StartPosition) == other.Direction &&
            MasksButton(other, demand.Target);
        // 同屏接触的实体冲突先于成本比较。检查已分配的重叠动作，包括被后续动作替换的历史。
        var coveredFrom = double.PositiveInfinity;
        var airCrossing = false;
        for (var node = state; node is not null; node = node.Parent)
        {
            if (node.Added is not { } occupied || occupied.Hand == hand) continue;
            if (occupied.End <= action.ApproachTime + Epsilon) break;
            // 收手和另一手的入场可能跨过多个动作，须检查整个重叠时间段。
            airCrossing = airCrossing || CrossInFlight(action, occupied, model);
            if (occupied.ApproachTime < end - Epsilon &&
                model.HasCollision(action.CollisionFrames, occupied.CollisionFrames, coveredFrom))
                return TryLift();
            coveredFrom = Math.Min(coveredFrom, occupied.ApproachTime);
        }
        var crossingChange = transition.Crossed != state.Crossed ? (inChain ? .015 : .15) : 0;
        var repeatCost = step.StrikeCost(model, demand, start, before?.Note, before?.Start ?? 0,
            before?.Pattern == pattern, continues);
        // 同键守手时，换手要承担额外的对位成本，实际位移和交叉仍由转移计算。
        if (step.Beat.KeepKeyFrom is { } repeatId && other?.Note.Id == repeatId)
            repeatCost += model.RepetitionCost(demand.Start - other.Note.Time);
        // 相邻双押接快速长扫时，远手跨过近手起扫会穿过双押中缝。保留近手沿弧出发的优势。
        if (direction != 0 && !continues && before is { Channel: InputChannel.Button } &&
            other is { Channel: InputChannel.Button } && other.Note.Duration <= Pulse &&
            Math.Abs(before.Note.Time - other.Note.Time) < Epsilon &&
            demand.Start - before.Note.Time <= HumanMotionModel.FastSweepIntervalSeconds &&
            PatternAnalyzer.ButtonStep(before.Note.StartPosition, other.Note.StartPosition) == direction &&
            PatternAnalyzer.ButtonStep(other.Note.StartPosition, demand.Note.StartPosition) == direction)
            repeatCost += HumanMotionModel.CrossingClearanceCost;
        // 接力是初次搜索中的正常候选。有限代价允许后续接键的收益抵消交接操作。
        var seamCost = predecessor is null ? 0 : continuesSlide ? 0 : predecessor.Hand != hand ? .65 : 1.3;
        var turnCost = before is null || continues || continuesSlide ? 0 : ExitTurnCost(before, first, start, model);
        // 两手各留一次让路成本。允许无法顺势回位的段落选择交叉。
        var clearanceCost = airCrossing || masked ? HumanMotionModel.CrossingClearanceCost : 0;
        // 整掌时移会同时带偏多个触区，按偏离的击打时长计价，仍保留错峰落掌的候选。
        var timingCost = motion.Technique is "cluster-hold" or "cluster-touch"
            ? Math.Abs(shift) / Pulse : Math.Abs(shift) * 3;
        if (step.Beat.MixedInterval > 0)
        {
            // 以掌宽计跨过中线的距离。上方跨身容易横挡另一臂，下方仍可借手接远跳。
            var reach = Math.Max(0, hand == HandSide.Left ? first.X : -first.X);
            var widths = reach * model.Geometry.JudgementRadiusMillimeters / (2 * model.HandBodyRadiusMillimeters);
            repeatCost += HumanMotionModel.CrossingClearanceCost * widths * (1 - first.Y / CabinetGeometry.ButtonFaceRadius);
            // 按真实释放到落手的余量比较进屏和出屏，不给换面另设硬上限。
            if (before != null && before.Channel != channel)
            {
                var travel = channel == InputChannel.Touch ? model.ButtonTransferTime(from, first)
                    : model.ButtonTransferTime(first, from);
                repeatCost += Math.Pow(travel / (start - before.End), 2);
            }
            if (channel == InputChannel.Touch)
            {
                // 优先原拍。偏过半拍后，允许靠向邻拍与另一手对齐。
                timingCost = Math.Min(1, 2 * Math.Abs(shift) / step.Beat.MixedInterval);
            }
        }
        var cost = clearanceCost + transition.Cost + motion.Cost + timingCost + crossingChange +
            repeatCost + seamCost + turnCost + (liftSweep ? .25 : 0);
        return new(hand == HandSide.Left ? action : state.Left, hand == HandSide.Right ? action : state.Right,
            transition.Crossed, state.Skipped, state.Cost + cost, state, action, null);
    }

    private static bool MasksButton(Action other, string target)
    {
        foreach (var finger in other.Contact[0].Contacts)
            if (ContactMapper.AreasAt(InputChannel.Button,
                new(other.Last.X + finger.Offset.X, other.Last.Y + finger.Offset.Y), finger.Radius).Contains(target))
                return true;
        return false;
    }

    // 离屏直移段的相对位置是线性的。两手左右换位时的高度差可直接解出。
    // 这里只衡量额外抬手让路的风险，判定接触碰撞仍由独立的硬约束检查。
    private static bool CrossInFlight(Action a, Action b, HumanMotionModel model)
    {
        if (a.Continues || b.Continues || a.ContinuesSlide || b.ContinuesSlide) return false;
        // 同起的双滑可先交换分工来错开实接触，保留两种入场布局供轨迹碰撞检查。
        if (a.Note.Kind == NoteKind.Slide && b.Note.Kind == NoteKind.Slide &&
            Math.Abs(a.Note.SlideStartTime - b.Note.SlideStartTime) < Epsilon) return false;
        var start = Math.Max(a.ApproachTime, b.ApproachTime);
        var end = Math.Min(a.Start, b.Start);
        if (end <= start) return false;
        return model.CrossInFlight(a.PositionAt(start), a.PositionAt(end), b.PositionAt(start), b.PositionAt(end));
    }

    private static double ExitTurnCost(Action before, ChartPoint next, double arrival, HumanMotionModel model)
    {
        var contact = before.Contact;
        if (contact.Length < 2) return 0;
        var a = contact[^2];
        var b = contact[^1];
        var vx = (b.Position.X - a.Position.X) / (b.Time - a.Time);
        var vy = (b.Position.Y - a.Position.Y) / (b.Time - a.Time);
        var dx = next.X - b.Position.X;
        var dy = next.Y - b.Position.Y;
        var speed = Math.Sqrt(vx * vx + vy * vy);
        var distance = Math.Sqrt(dx * dx + dy * dy);
        if (speed < Epsilon || distance < Epsilon) return 0;
        var reversal = Math.Max(0, -(vx * dx + vy * dy) / (speed * distance));
        return .35 * reversal * speed * model.Geometry.JudgementRadiusMillimeters /
            model.PreferredSpeedMillimetersPerSecond / Math.Max(.1, arrival - before.End);
    }

    private static bool CanContinueTechnique(State state, PatternSegment pattern, TechniqueCandidate technique,
        IReadOnlyDictionary<int, double?>? shiftHints)
    {
        for (var i = 0; i < pattern.Demands.Count; i++)
        {
            var direction = technique.SweepDirections?[i] ?? technique.SweepDirection;
            if (direction == 0) continue;
            var demand = pattern.Demands[i];
            var start = shiftHints?.GetValueOrDefault(demand.Id) ?? demand.Start;
            bool Continues(Action? before) => before is not null && before.Direction == direction &&
                CanContinueSweep(before, demand, direction, start);
            if (!Continues(state.Left) && !Continues(state.Right)) return false;
        }
        return true;
    }

    private static bool CanContinueSweep(Action before, GameplayDemand demand, int direction, double start)
    {
        if (before.Note.Kind != NoteKind.Tap || demand.Note.Kind is not (NoteKind.Tap or NoteKind.Hold)) return false;
        var steps = ((demand.Note.StartPosition - before.Note.StartPosition) * direction + 8) % 8;
        return steps is 1 or 2 && start > before.Start &&
            start - before.Start <= HumanMotionModel.FastSweepIntervalSeconds * steps + Epsilon;
    }

    private static bool SweepsFutureButton(Action before, Action action, PreparedSearch prepared)
    {
        var from = before.Note.StartPosition;
        var steps = ((action.Note.StartPosition - from) * action.Direction + 8) % 8;
        if (steps < 2) return false;
        var key = (before.Contact, action.Contact);
        if (prepared.SweepInterference.TryGetValue(key, out var hit)) return hit;
        HandReplay? replay = null;
        for (var i = 1; i < steps; i++)
        {
            var middle = (from - 1 + i * action.Direction + 8) % 8 + 1;
            if (!prepared.ButtonTimes.TryGetValue(middle, out var times)) continue;
            var index = Array.BinarySearch(times, action.Note.Time + Epsilon);
            index = index < 0 ? ~index : index + 1;
            if (index == times.Length) continue;
            var safe = PlannerTimingFeedback.LastTickBeforeEarlyWindow(times[index]);
            if (action.Start <= safe) continue;
            // 四指依次跨过空键，整排手指都应在后续复打的早窗前进入，否则抬手越过。
            replay ??= new HandReplay([new(action.Hand, action.Frames)]);
            var area = middle.ToString();
            if (replay.Events.Any(e => e.IsDown && e.Area == area && e.Time <= action.Start &&
                e.Time > safe + HeadJudgements.BoundaryTolerance))
                return prepared.SweepInterference[key] = true;
        }
        return prepared.SweepInterference[key] = false;
    }
}
