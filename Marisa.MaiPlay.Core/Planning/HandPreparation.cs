namespace MaiPlay.Core;

/// <summary>分手和接触确定后，利用离屏的余量回正或提前移到下一拍上方。</summary>
internal static partial class HandPreparation
{
    private sealed record Change(HandSide Hand, int Release, int Next, double Start, double End, HandFrame[] Air, bool Detour = false);

    internal static HandPlan Improve(HandPlan plan, HumanMotionModel model, CancellationToken token,
        (double Start, double End)? contact = null)
    {
        var before = plan.Tracks.Count == 2 ? PlayerMotion.ForReplay(plan.Replay) : null;
        var changes = new List<Change>();
        foreach (var track in plan.Tracks)
        {
            token.ThrowIfCancellationRequested();
            var frames = track.Frames;
            for (var i = 1; i < frames.Count; i++)
            {
                if (frames[i].Contacts.Count != 0 || frames[i - 1].Contacts.Count == 0) continue;
                var next = i + 1;
                while (next < frames.Count && frames[next].Contacts.Count == 0) next++;
                // 局部换轨时只重接新动作前后的离屏段，保留其余已经核验的回位。
                if ((contact is null || frames[i].Time == contact.Value.End ||
                     next < frames.Count && frames[next].Time == contact.Value.Start) &&
                    Prepare(track, i, next, model, before) is { } change) changes.Add(change);
                i = next - 1;
            }
        }
        if (changes.Count == 0) return plan;

        while (changes.Count > 0)
        {
            token.ThrowIfCancellationRequested();
            var tracks = plan.Tracks.Select(t => Apply(t, changes)).ToArray();
            if (tracks.Sum(t => (t.Frames[^1].Time - t.Frames[0].Time) * PlaybackSession.LogicHz +
                t.Frames.Count + 1) > HandReplay.MaximumSamples) return plan;
            var replay = new HandReplay(tracks);
            // 离屏不参与输入。逐事件相同才能沿用整谱判定。
            if (!replay.Events.SequenceEqual(plan.Replay.Events)) return plan;
            if (before != null)
            {
                var after = PlayerMotion.ForReplay(replay);
                // 各段只读取同一对完整姿态。并行检查后按原顺序撤销新增穿臂的区间，再核验组合。
                var conflicts = new bool[changes.Count];
                Parallel.For(0, changes.Count, new ParallelOptions { CancellationToken = token },
                    i => conflicts[i] = Interferes(changes[i], before, after));
                var retry = false;
                for (var i = changes.Count - 1; i >= 0; i--)
                {
                    if (!conflicts[i]) continue;
                    var c = changes[i];
                    // 绕行不合适时仍可按原计划直达下一拍。
                    if (c.Detour && Prepare(plan.Replay.TrackFor(c.Hand)!, c.Release, c.Next, model) is { } direct)
                        changes[i] = direct;
                    else
                        changes.RemoveAt(i);
                    retry = true;
                }
                if (retry) continue;
            }
            var movement = model.Analyze(tracks, plan.Strokes);
            if (!movement.SatisfiesMotionConstraints) return plan;
            return plan with { Tracks = tracks, Replay = replay, Diagnostics = plan.Diagnostics! with { Movement = movement } };
        }
        return plan;
    }

    private static bool HitsSlide(PlayerMotion motion, HandSide hand, double start, double end)
    {
        for (var tick = (long)Math.Ceiling(start * PlaybackSession.LogicHz); tick < end * PlaybackSession.LogicHz; tick++)
        {
            var pose = motion.At(tick * PlaybackSession.LogicStep);
            var other = hand == HandSide.Left ? pose.Right : pose.Left;
            if (other.Targets.Slide == 1 && PlayerMotion.Overlap(pose)) return true;
        }
        return false;
    }

    private static bool Interferes(Change c, PlayerMotion before, PlayerMotion after)
    {
        // 绕行也会影响前后几拍的转身。
        var margin = c.Detour ? PlayerMotion.FocusWindow : 1d / 10;
        var improved = false;
        for (var i = (long)Math.Ceiling((c.Start - margin) * PlaybackSession.LogicHz); i < (c.End + margin) * PlaybackSession.LogicHz; i++)
        {
            var time = i / (double)PlaybackSession.LogicHz;
            var hit = PlayerMotion.Overlap(after.At(time));
            if (!hit && !c.Detour) continue;
            var was = PlayerMotion.Overlap(before.At(time));
            if (hit && !was) return true;
            improved |= was && !hit && time >= c.Start && time < c.End;
        }
        return c.Detour && !improved;
    }

    // 在两次已知接触之间插入动作时，仅重建这一段离屏的加减速和回位。
    internal static HandFrame[] Flight(HandSide hand, HandFrame last, HandFrame release,
        IReadOnlyList<HandFrame> destination, int next, HumanMotionModel model) =>
        Prepare(new(hand, [last, release, .. destination.Skip(next).Take(2)]), 1, 2, model)?.Air ?? [];

    private static Change? Prepare(HandTrack track, int i, int next, HumanMotionModel model, PlayerMotion? before = null)
    {
        var frames = track.Frames;
        var release = frames[i];
        var from = release.Position;
        var start = release.Time;
        var landing = next < frames.Count ? frames[next] : null;
        var cadence = model.PreferredStrikeIntervalSeconds;
        var rest = new ChartPoint(track.Hand == HandSide.Left ? -.77 : .77, .64);
        var gap = (landing?.Time ?? double.PositiveInfinity) - start;
        if (gap <= PlaybackSession.LogicStep) return null;

        // 平滑起停的峰速为均速的 1.5 倍。够往返、放松和提前就位时才回正。
        double Travel(ChartPoint a, ChartPoint b) => Math.Max(cadence,
            1.5 * model.Geometry.DistanceMillimeters(a, b) / model.PreferredSpeedMillimetersPerSecond);
        var recover = Travel(from, rest);
        var home = landing == null || gap >= recover + Travel(rest, landing.Position) + 3 * cadence;
        var target = home ? rest : landing!.Position;
        var exit = Velocity(frames[i - 1], release);
        var entry = landing != null && next + 1 < frames.Count ? Velocity(landing, frames[next + 1]) : default;
        var travel = !home && entry != default ? gap : Math.Min(gap, Travel(from, target));
        if (travel * PlaybackSession.LogicHz > HandReplay.MaximumSamples) return null;
        // 为相邻采样点相减的舍入误差留出相对余量。
        var speedRatio = model.Geometry.DistanceMillimeters(from, target) / (travel * model.MaxSpeedMillimetersPerSecond) * (1 + 1e-9);
        if (!home && (from == target && exit == default && entry == default || speedRatio >= 1)) return null;

        // 双滑出口可能先原地等候再沿直线分多帧接键。保留有意安排的绕行、折返和换轨。
        // 原有帧时刻也可能参与另一只手的接触采样。
        var times = new SortedSet<double>();
        var to = landing?.Position ?? from;
        var remaining = from.DistanceTo(to);
        for (var j = i + 1; j < next; j++)
        {
            var p = frames[j].Position;
            var distance = p.DistanceTo(to);
            if (frames[j - 1].Position.DistanceTo(p) + distance > remaining + 1e-8) return null;
            remaining = distance;
            times.Add(frames[j].Time);
        }
        var end = landing?.Time ?? start + travel;
        var prepare = home && landing != null ? Travel(rest, landing.Position) : 0;
        var depart = end - (entry == default ? cadence : 0) - prepare;
        // 跨到另一侧划完后，空档足够时试从身体同侧下方回手，绕开另一只正在横划的手。
        var detour = false;
        if (before != null && !home && from.X * rest.X < 0 && gap >= 2 * cadence && landing != null)
        {
            var via = new ChartPoint(rest.X, 1);
            var distance = Math.Max(from.DistanceTo(via), via.DistanceTo(to));
            if (3 * distance * model.Geometry.JudgementRadiusMillimeters <= gap * model.MaxSpeedMillimetersPerSecond)
            {
                detour = true;
                target = rest = via;
                travel = prepare = gap / 2;
                depart = start + travel;
            }
        }
        // 空手跨到对侧按键，若途中撞上正在划星的前臂，从下方绕过一只手长。
        // 用足离屏时间，弧线两端的偏移和速度均为零。
        var dip = before != null && !home && from.X * rest.X > 0 && to.X * rest.X < 0 &&
            frames[i - 1].Contacts[0].Channel == InputChannel.Button && landing!.Contacts[0].Channel == InputChannel.Button &&
            HitsSlide(before, track.Hand, start, end);
        if (dip) travel = gap;
        // 快速换位也要加减速。速度余量不足以走完整条三次曲线时，只缩短两端的加减速段。
        var ramp = detour || dip ? .5 : Math.Min(.5, 1.5 * (1 - speedRatio));
        Sample(start, travel);
        if (prepare > 0) Sample(depart, prepare);
        var air = new HandFrame[times.Count];
        // 滑条末端沿原切线抬手，接下一条扫线时也提前转向。先保留完整切向速度，
        // 在关键帧上逐段核对速度上限，余量不足才减小惯性。
        var carry = exit == default && entry == default ? 0d : 1d;
        var shorterRamp = false;
        while (true)
        {
            var previous = release;
            var index = 0;
            foreach (var time in times)
            {
                var p = prepare > 0 && time >= depart
                    ? ChartPoint.Lerp(rest, landing!.Position, PlayerMotion.Ease((time - depart) / prepare, .5))
                    : ChartPoint.Lerp(from, target, PlayerMotion.Ease((time - start) / travel, shorterRamp ? ramp / 2 : ramp));
                if (dip)
                {
                    var u = (time - start) / gap;
                    var weight = 4 * u * (1 - u);
                    p = new(p.X, p.Y + (PlayerMotion.PalmLength + ArmPose.FingerLength) * weight * weight);
                }
                if (carry > 0)
                {
                    p = Glide(p, exit, time - start, travel);
                    if (landing != null) p = Glide(p, entry, end - time, prepare > 0 ? prepare : travel, -1);
                }
                var frame = new HandFrame(time, p, []);
                if (!Reachable(previous, frame)) break;
                air[index++] = previous = frame;
            }
            if (index == air.Length && (landing == null || Reachable(previous, landing)))
                return new(track.Hand, i, next, start, end, air, detour || dip);
            if (carry == 0) return dip ? Prepare(track, i, next, model) : null;
            // 贴边短扫回位时，收势和下一次起扫的切向速度可能叠在回程峰速上。
            // 缩短加减速段、降低回程峰速，尽量保留抬手时的切向移动。
            if (carry < 1 && !shorterRamp && frames[i - 1].Contacts is [{ Channel: InputChannel.Touch, RigidGroup: "fingers" }, ..] &&
                landing?.Contacts is [{ Channel: InputChannel.Touch, RigidGroup: "fingers" }, ..])
            {
                shorterRamp = true;
                continue;
            }
            shorterRamp = false;
            carry = carry == 1 ? .5 : 0;
        }

        bool Reachable(HandFrame a, HandFrame b) => model.Geometry.DistanceMillimeters(a.Position, b.Position) <=
            (b.Time - a.Time) * model.MaxSpeedMillimetersPerSecond;

        static ChartPoint Velocity(HandFrame a, HandFrame b) => new((b.Position.X - a.Position.X) / (b.Time - a.Time),
            (b.Position.Y - a.Position.Y) / (b.Time - a.Time));

        ChartPoint Glide(ChartPoint point, ChartPoint velocity, double elapsed, double duration, int sign = 1)
        {
            if (velocity == default || elapsed >= duration) return point;
            // Hermite 切向项 u(1-u)² 的最大值为 4/27。余势最多再送出一个掌宽的一半。
            var distance = model.HandBodyRadiusMillimeters / model.Geometry.JudgementRadiusMillimeters;
            duration = Math.Min(duration, 27 * distance / (4 * velocity.DistanceTo(default)));
            if (elapsed >= duration) return point;
            var weight = sign * carry * elapsed * Math.Pow(1 - elapsed / duration, 2);
            return new(point.X + velocity.X * weight, point.Y + velocity.Y * weight);
        }

        // 只在回放原有的 240 Hz 采样格上补帧。等待段由端点插值即可。
        void Sample(double begin, double duration)
        {
            const int hz = PlaybackSession.LogicHz;
            var first = (long)Math.Floor(begin * hz);
            var last = (long)Math.Ceiling((begin + duration) * hz);
            for (var k = first; k < last; k += 2) Add(k);
            Add(last);
            void Add(long tick)
            {
                var t = tick / (double)hz;
                if (t > start && (landing == null || t < end)) times.Add(t);
            }
        }
    }
}
