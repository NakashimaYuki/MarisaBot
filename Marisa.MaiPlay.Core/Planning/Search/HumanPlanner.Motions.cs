using static MaiPlay.Core.ContactTrajectoryCompiler;

namespace MaiPlay.Core;

public static partial class HumanPlanner
{
    private static readonly double[] RefinedOffsets = [0, -.00625, .00625, -.0125, .0125];
    private static readonly double[] TouchOffsets = [0, -.025, .025, -.075, .075, -.125, .125];
    private static readonly double[] SlideOffsets = [0, -.06, .06, -.12, .12];
    private static readonly double[] ButtonOffsets = [0, -.0125, .0125];

    private static double[] Shifts(GameplayDemand demand, bool refineSweepTiming)
    {
        if (refineSweepTiming) return RefinedOffsets;
        return demand.Note.Kind switch
        {
            NoteKind.Touch or NoteKind.TouchHold => TouchOffsets,
            NoteKind.Slide => SlideOffsets,
            _ => ButtonOffsets
        };
    }

    private static List<double> CandidateShifts(List<double> offsets, GameplayDemand demand, Motion motion,
        State state, HandSide hand,
        HandContinuity beat, PreparedSearch prepared, IReadOnlyDictionary<int, double?>? hints, bool refineSweepTiming,
        double? pairedShift)
    {
        offsets.Clear();
        if (pairedShift is { } scheduled && hints?.ContainsKey(demand.Id) != true)
        {
            offsets.Add(scheduled);
            return offsets;
        }
        var shifts = hints is not null && hints.TryGetValue(demand.Id, out var requested)
            ? new[] { requested is { } start ? start - motion.Frames[0].Time : 0 }
            : Shifts(demand, refineSweepTiming);
        if (motion.ReleaseBy is { } deadline)
        {
            // 只有整段候选约束复打和起滑同手。按真实释放时刻二次核对，不能抢占按键。
            var strike = hand == HandSide.Left ? state.Left : state.Right;
            if (strike is null || strike.DemandId != beat.Lead?.Id) return offsets;
            var distance = prepared.Model.Geometry.DistanceMillimeters(CabinetGeometry.ButtonFace(strike.Last), motion.Frames[0].Position);
            var travelTime = Math.Max(PlaybackSession.LogicStep, distance / prepared.Model.PreferredSpeedMillimetersPerSecond);
            var first = Math.Max(shifts.Min(), strike.End + travelTime - motion.Frames[0].Time);
            var latest = Math.Min(shifts.Max(), deadline - motion.Frames[^1].Time);
            if (latest >= shifts.Min() && strike.End + Math.Max(PlaybackSession.LogicStep,
                    distance / prepared.Model.MaxSpeedMillimetersPerSecond) <= motion.Frames[0].Time + latest + Epsilon)
                offsets.Add(Math.Min(first, latest));
            return offsets;
        }
        if (prepared.TimedStrikes?.Contains(demand.Id) == true)
            offsets.Add(-HeadJudgements.TapCriticalWindow);
        foreach (var shift in shifts)
        {
            // 同位外键还没到时，提前摸 A 会把这一次触摸边沿交给外键，Touch 自身反而没输入。
            if (shift < 0 && demand.Note.Kind == NoteKind.Touch && demand.Note.TouchArea is ['A', var key] &&
                prepared.ButtonTimes.TryGetValue(key - '0', out var buttons) &&
                ButtonInWindow(buttons, demand.Start + shift, demand.Start - Epsilon)) continue;
            offsets.Add(shift);
        }
        // 同位按键释放后，补入以舒适速度贴到滑轨的时刻，保留原采样范围和显式反馈。
        if (demand.Note.Kind == NoteKind.Slide && beat.Lead is { } origin &&
            (hand == HandSide.Left ? state.Left : state.Right) is { GuidedStrike: true } lead && origin.Id == lead.DemandId)
        {
            var model = prepared.Model;
            var travel = model.Geometry.DistanceMillimeters(lead.Last, motion.Frames[0].Position) / model.PreferredSpeedMillimetersPerSecond;
            var offset = lead.End + Math.Max(PlaybackSession.LogicStep, travel) - motion.Frames[0].Time;
            if (offset > shifts.Min() && offset < shifts.Max() && !HasShift(shifts, offset))
                offsets.Add(offset);
        }
        if (!prepared.PreviousSlide.TryGetValue(demand.Id, out var previousId)) return offsets;
        var before = state.Left?.DemandId == previousId ? state.Left : state.Right?.DemandId == previousId ? state.Right : null;
        if (before is not { FullSlide: true }) return offsets;
        // 判定反馈可产生采样档位之外的时移，后轨仍可继承当前划手的真实出口时刻。
        var inherited = before.End - motion.Frames[0].Time;
        if (!HasShift(shifts, inherited)) offsets.Add(inherited);
        return offsets;

        static bool HasShift(double[] shifts, double value)
        {
            foreach (var shift in shifts)
                if (Math.Abs(shift - value) < Epsilon) return true;
            return false;
        }

        static bool ButtonInWindow(double[] times, double start, double end)
        {
            foreach (var time in times)
            {
                if (time >= end) break;
                if (time > start) return true;
            }
            return false;
        }
    }

    private static Motion Prepare(HandFrame[] frames, HumanMotionModel model)
    {
        double cost = 0;
        for (var i = 1; i < frames.Length; i++)
        {
            var distance = model.Geometry.DistanceMillimeters(frames[i - 1].Position, frames[i].Position);
            var time = frames[i].Time - frames[i - 1].Time;
            if (time <= 0 || distance > time * model.MaxSpeedMillimetersPerSecond + Epsilon)
                return new(frames, 0, false);
            cost += distance / 1000 + distance * distance / (time * model.PreferredSpeedMillimetersPerSecond * model.PreferredSpeedMillimetersPerSecond);
        }
        return new(frames, cost, true);
    }

    private static Motion PrepareMotion(ContactMotion motion, HumanMotionModel model)
    {
        var frames = ContactFrames(motion.Points, motion.Channel, 0, motion.Profile);
        var prepared = Prepare(frames, model) with { Profile = motion.Profile, FullPath = motion.FullPath };
        if (prepared.Feasible || motion.Note.Kind != NoteKind.Slide || motion.Note.SlidePath!.IsWifi) return prepared;
        var peak = frames.Zip(frames.Skip(1), (a, b) =>
            model.Geometry.DistanceMillimeters(a.Position, b.Position) / (b.Time - a.Time)).Max();
        var scale = peak / model.MaxSpeedMillimetersPerSecond * 1.001;
        // 短轨道可以在已有的时机搜索范围内延长，整曲判定仍须实际通过。
        if ((frames[^1].Time - frames[0].Time) * (scale - 1) > .12) return prepared;
        return Prepare(frames.Select(f => f with { Time = frames[0].Time + (f.Time - frames[0].Time) * scale }).ToArray(), model)
            with { Profile = motion.Profile, FullPath = motion.FullPath };
    }

    private static Motion[][] MotionVariants(GameplayDemand demand, Motion[] original, HumanMotionModel model)
    {
        if (demand.Note.SlidePath is { IsWifi: true })
        {
            // 延后双手入屏时仍保留末区时刻，避免为等待扫尾而把整条轨道拖晚。
            return new[] { 0d, .06, .12, .18, .24 }.Select(delay => original.Select(m =>
            {
                var start = m.Frames[0].Time;
                var end = m.Frames[^1].Time;
                if (end - start <= delay + PlaybackSession.LogicStep) return m with { Feasible = false };
                return Prepare(m.Frames.Select(f => f with { Time = f.Time + delay * (end - f.Time) / (end - start) }).ToArray(), model)
                    with { Profile = m.Profile };
            }).ToArray()).ToArray();
        }
        if (demand.Note.Kind is not (NoteKind.Hold or NoteKind.TouchHold)) return [original];
        var frames = original[0].Frames;
        var end = Math.Max(frames[0].Time + .025, frames[^1].Time - .04);
        if (end >= frames[^1].Time - Epsilon) return [original];
        var shortened = Prepare(frames.Where(f => f.Time < end - Epsilon)
            .Append(new(end, HumanMotionModel.PositionAt(frames, end), [])).ToArray(), model);
        // 提前释放只是候选，头尾宽限和持续比例仍由原判定器核验。
        return [original, [shortened with { Cost = shortened.Cost + .1, Profile = original[0].Profile }]];
    }

    private static HandFrame[] SweepFrames(GameplayDemand demand)
    {
        var point = SlidePath.ButtonPosition(demand.Note.StartPosition, CabinetGeometry.ButtonRadius);
        var end = demand.Note.Kind == NoteKind.Hold
            ? Math.Max(demand.Start + Pulse, demand.End - Math.Min(.04, demand.Note.Duration * .1)) : demand.Start + Pulse;
        return [new(demand.Start, point, Fingers(point, InputChannel.Button)), new(end, point, [])];
    }
}
