using System.Numerics;

namespace MaiPlay.Core;

internal sealed partial class PlayerMotion
{
    // 每侧两个自由度：抬肘时同时转腕，或将手腕向身前拱起。先选一整段姿势，再对关节参数缓动。
    private static readonly Vector4[] Positions =
    [
        default,
        new(.55f, 0, -.55f, 0), new(-.55f, 0, .55f, 0),
        new(1, 0, -1, 0), new(-1, 0, 1, 0),
        new(0, 1, 0, 0), new(0, 0, 0, 1),
        new(.8f, 1, -.5f, 0), new(-.8f, 1, .5f, 0),
        new(-.5f, 0, .8f, 1), new(.5f, 0, -.8f, 1),
        new(.9f, 0, .6f, 0), new(.6f, 0, .9f, 0),
        new(-1, .65f, -1, .65f), new(-.85f, 0, -.85f, 0),
        new(0, .9f, 0, .9f),
        new(1.35f, 0, 0, .4f), new(0, .4f, 1.35f, 0),
        new(-1.15f, .25f, .2f, 0), new(.2f, 0, -1.15f, .25f),
        new(.35f, 1, 1, 0), new(1, 0, .35f, 1),
        new(-1, 1, -.2f, 0), new(-.2f, 0, -1, 1),
        new(1.3f, .8f, -1.15f, 0), new(-1.15f, 0, 1.3f, .8f)
    ];
    private sealed record Passage(double Start, Vector4[] Angles);
    private readonly List<Passage> _passages = [];

    private void PlanClearance(HandPath[] paths, double begin, double until)
    {
        // 空手还没入场或已收回时仍有实体。分别扫描两条手轨，保留中间可能很长的空白。
        const int padding = 6;
        for (var index = 0; index < paths.Length; index++)
        {
            var start = paths[index].First - .5;
            var end = paths[index].Settled + .5;
            if (index + 1 < paths.Length && paths[index + 1].First - .5 <= end)
                end = Math.Max(end, paths[++index].Settled + .5);
            if (end < begin || start > until) continue;
            if (begin > start) start += Math.Floor((begin - start) * AvoidanceHz) / AvoidanceHz;
            end = Math.Min(end, until);
            var length = (int)Math.Ceiling((end - start) * AvoidanceHz) + 1;
            // 撤手方向已固定。分段扫描时只写自己的风险标记，再按原时间顺序合并交叉区间。
            var risk = new bool[length];
            Parallel.For(0, (length + AvoidanceHz - 1) / AvoidanceHz, part =>
            {
                var stop = Math.Min(length, (part + 1) * AvoidanceHz);
                for (var i = part * AvoidanceHz; i < stop; i++)
                {
                    var time = start + (double)i / AvoidanceHz;
                    var left = _left.At(time, out var lb);
                    var right = _right.At(time, out var rb);
                    if (right.X - left.X >= 2 * (PalmLength + ArmPose.FingerLength + WristWidth)) continue;
                    var focus = FocusAt(time);
                    var pose = Apply(Attach(Pose(focus.Center, left, right, lb, rb), focus, time), default);
                    risk[i] = CloserThan(pose, .06f);
                }
            });
            var first = -1;
            var last = -1;
            var spans = new List<(int First, int Last)>();
            for (var i = 0; i < length; i++)
            {
                if (risk[i])
                {
                    if (first < 0) first = Math.Max(0, i - padding);
                    last = i;
                }
                if (first < 0 || i < last + 2 * padding && i < length - 1) continue;

                spans.Add((first, Math.Min(i, last + padding)));
                first = -1;
            }

            // 每一段独立拟合，按时间写回，保留后续二分定位所需的顺序。
            var passages = new Passage?[spans.Count];
            Parallel.For(0, spans.Count, i =>
            {
                var (beginFrame, endFrame) = spans[i];
                var samples = new List<PlayerPose>(endFrame - beginFrame + 1);
                var from = start + (double)beginFrame / AvoidanceHz;
                for (var j = beginFrame; j <= endFrame; j++)
                {
                    var t = start + (double)j / AvoidanceHz;
                    var focus = FocusAt(t);
                    var basePose = Pose(focus.Center, _left.At(t, out var l), _right.At(t, out var r), l, r);
                    samples.Add(Attach(basePose, focus, t));
                }
                var angles = new Vector4[samples.Count];
                Fit(samples, angles, 0, angles.Length - 1, padding);
                // 长交叉可连续经过上下两个象限。只在确有残余穿入的局部重新比较，保留两端的原始关节角。
                if (angles.Length > 2 * padding + 1)
                {
                    for (var k = 1; k < angles.Length - 1; k++)
                    {
                        var pose = Apply(samples[k], angles[k]);
                        if (!CloserThan(pose, .01f)) continue;
                        var leftEdge = Math.Max(0, k - padding - 1);
                        var rightEdge = Math.Min(angles.Length - 1, k + 2 * padding);
                        Fit(samples, angles, leftEdge, rightEdge, padding);
                        k += padding - 1;
                    }
                }
                if (angles.Any(p => p != default)) passages[i] = new(from, angles);
            });
            foreach (var passage in passages)
                if (passage != null) _passages.Add(passage);
        }
    }

    // 整个交叉区间先保持同一上下关系，比较实际缓动后的姿势，防止逐帧选择的解在插值时互相翻转。
    private static void Fit(List<PlayerPose> samples, Vector4[] angles, int first, int last, int padding)
    {
        var best = float.PositiveInfinity;
        var choice = -1;
        Span<float> weights = stackalloc float[padding];
        for (var i = 0; i < padding; i++) weights[i] = Smooth((double)i / padding);
        for (var j = -1; j < Positions.Length; j++)
        {
            var sum = 0f;
            var peak = 0f;
            var previous = angles[first];
            for (var i = first; i <= last; i++)
            {
                var frame = samples[i];
                var distance = Math.Min(i - first, last - i);
                var p = j < 0 ? angles[i] : distance >= padding ? Positions[j] :
                    Vector4.Lerp(angles[i], Positions[j], weights[distance]);
                var a = Adjust(frame.Left, -1, p.X, p.Y);
                var b = Adjust(frame.Right, 1, p.Z, p.W);
                var overlap = Math.Max(0, .04f - Clearance(a, b));
                sum += overlap * overlap + .0001f * p.LengthSquared() + .003f * Vector4.DistanceSquared(p, previous);
                previous = p;
                peak = Math.Max(peak, overlap);
                if (sum + 2 * peak * peak > best) break;
            }
            var cost = sum + 2 * peak * peak;
            if (cost >= best) continue;
            choice = j;
            best = cost;
            if (best == 0) return;
        }
        if (choice < 0) return;
        for (var i = first; i <= last; i++)
        {
            var distance = Math.Min(i - first, last - i);
            angles[i] = distance >= padding ? Positions[choice] : Vector4.Lerp(angles[i], Positions[choice], weights[distance]);
        }
    }

    // 肘腕调整后仍有交叠时，用空手的速度余量绕行。进出使用同一个弧顶，接触时偏移恒为零。
    private void ClearFlights(List<Gap[]> flights)
    {
        ForEachFlight(flights, ClearFlight);
        Parallel.ForEach(_passages, Refine);
    }

    private void ClearFlight(Gap gap)
    {
        var start = gap.Start;
        var end = gap.End;
        var count = (int)Math.Ceiling((end - start) * 2 * AvoidanceHz);
        if (count < 2) return;
        var leftHand = gap.Hand == _left;
        var pending = false;
        for (var i = 0; i < count; i++)
        {
            var time = start + (i + .5) * (end - start) / count;
            var angle = ClearanceAt(time);
            var left = _left.At(time, out var lb);
            var right = _right.At(time, out var rb);
            if (angle == default && right.X - left.X > 1.3f) continue;
            var focus = FocusAt(time);
            var pose = Apply(Attach(Pose(focus.Center, left, right, lb, rb), focus, time), angle);
            if (CloserThan(pose, .035f)) { pending = true; break; }
        }
        if (!pending) return;

        var best = float.PositiveInfinity;
        var choice = Vector3.Zero;
        foreach (var offset in Offsets)
        {
            var sum = 0f;
            var peak = 0f;
            var direction = leftHand ? offset with { X = -offset.X } : offset;
            gap.Offset = direction;
            for (var i = 0; i < count; i++)
            {
                var time = start + (i + .5) * (end - start) / count;
                var focus = FocusAt(time);
                var arms = Pose(focus.Center, _left.At(time, out var lb), _right.At(time, out var rb), lb, rb);
                var pose = Apply(Attach(arms, focus, time), ClearanceAt(time));
                var penetration = Math.Max(0, .055f - Clearance(pose.Left, pose.Right));
                sum += penetration * penetration + .00045f * offset.LengthSquared();
                peak = Math.Max(peak, penetration);
                if (sum + peak * peak >= best) break;
            }
            if (sum + peak * peak >= best) continue;
            best = sum + peak * peak;
            choice = direction;
        }
        gap.Offset = choice;
    }

    // 空手绕开后重算双肘的相对高度，只在仍有接近的时刻调整附近的一段，保持段首段尾连续。
    private void Refine(Passage passage)
    {
        var angles = passage.Angles;
        const int radius = 6;
        var samples = new List<PlayerPose>(angles.Length);
        for (var i = 0; i < angles.Length; i++)
        {
            var time = passage.Start + (double)i / AvoidanceHz;
            var focus = FocusAt(time);
            var pose = Pose(focus.Center, _left.At(time, out var l), _right.At(time, out var r), l, r);
            samples.Add(Attach(pose, focus, time));
        }
        for (var i = 1; i < angles.Length - 1; i++)
        {
            var pose = Apply(samples[i], angles[i]);
            if (!CloserThan(pose, .035f)) continue;
            var peak = i;
            var margin = .035f;
            for (var j = i; j < Math.Min(i + radius, angles.Length - 1); j++)
            {
                var current = Apply(samples[j], angles[j]);
                var distance = Clearance(current.Left, current.Right);
                if (distance < margin) { margin = distance; peak = j; }
            }
            var start = Math.Max(0, peak - radius);
            var stop = Math.Min(angles.Length - 1, peak + radius);
            Fit(samples, angles, start, stop, radius);
            Relax(samples, angles, start, stop, peak);
            i = Math.Max(i, peak + radius / 2);
        }
    }

    private static void Relax(List<PlayerPose> frames, Vector4[] angles, int first, int last, int peak)
    {
        Span<float> weights = stackalloc float[last - first + 1];
        for (var i = first; i <= last; i++)
            weights[i - first] = Smooth(i <= peak ? (double)(i - first) / (peak - first) : (double)(last - i) / (last - peak));
        // 确有余下的干涉时，可以再抬肘。绕肩腕轴的转角仍小于直角。
        var low = new Vector4(-1.45f, 0, -1.45f, 0);
        var high = new Vector4(1.6f, 1, 1.6f, 1);
        var best = float.PositiveInfinity;
        var delta = Vector4.Zero;
        ReadOnlySpan<Vector4> directions = [default, Vector4.UnitX, -Vector4.UnitX, Vector4.UnitZ, -Vector4.UnitZ,
            Vector4.UnitY, -Vector4.UnitY, Vector4.UnitW, -Vector4.UnitW,
            new(1, 0, -1, 0), new(-1, 0, 1, 0), new(1, 0, 1, 0), new(-1, 0, -1, 0)];
        for (var stride = .55f; stride > .1f; stride *= .5f)
        {
            var origin = delta;
            foreach (var direction in directions)
            {
                var move = origin + stride * direction;
                var sum = 0f;
                var max = 0f;
                var previous = angles[first];
                for (var j = first; j <= last; j++)
                {
                    var p = Vector4.Clamp(angles[j] + move * weights[j - first], low, high);
                    var frame = Apply(frames[j], p);
                    var risk = Math.Max(0, .05f - Clearance(frame.Left, frame.Right));
                    sum += risk * risk + .0001f * p.LengthSquared() + .004f * Vector4.DistanceSquared(previous, p);
                    max = Math.Max(max, risk);
                    previous = p;
                    if (sum + 2 * max * max >= best) break;
                }
                var cost = sum + 2 * max * max;
                if (cost >= best) continue;
                best = cost;
                delta = move;
            }
        }
        for (var j = first; j <= last; j++)
            angles[j] = Vector4.Clamp(angles[j] + delta * weights[j - first], low, high);
    }

    private static readonly Vector3[] Offsets =
    [
        default, new(.26f, 0, 0), new(-.26f, 0, 0), new(0, .30f, 0), new(0, -.30f, 0),
        new(0, 0, .32f), new(0, 0, -.26f), new(0, 0, .65f),
        new(.55f, 0, 0), new(-.55f, 0, 0), new(0, .6f, 0), new(0, -.6f, 0),
        new(.34f, -.36f, .30f), new(.34f, .36f, .30f), new(.44f, 0, -.2f),
        new(0, .44f, -.2f), new(0, -.44f, -.2f), new(.52f, 0, .42f)
    ];

    private Vector4 ClearanceAt(double time)
    {
        var lo = 0;
        var hi = _passages.Count;
        while (lo < hi)
        {
            var mid = (lo + hi) / 2;
            if (_passages[mid].Start <= time) lo = mid + 1;
            else hi = mid;
        }
        if (lo == 0) return default;
        var passage = _passages[lo - 1];
        var frame = (time - passage.Start) * AvoidanceHz;
        if (frame >= passage.Angles.Length - 1) return default;
        var i = (int)frame;
        return Vector4.Lerp(passage.Angles[i], passage.Angles[i + 1], (float)(frame - i));
    }

    private static ArmPose Adjust(ArmPose arm, int side, float roll, float arch)
    {
        var hand = PanelSpace.Local(arm.Palm - arm.Wrist) / PalmLength;
        var heading = MathF.Atan2(hand.X, hand.Y);
        var angle = Math.Clamp(heading - side * roll * .63f, -1.3f, 1.3f);
        var (sin, cos) = MathF.SinCos(angle);
        var slope = float.Lerp(hand.Z, -.82f, arch);
        var direction = PanelSpace.World(new Vector3(sin, cos, 0) * MathF.Sqrt(Math.Max(0, 1 - slope * slope)) + slope * Vector3.UnitZ);
        // 外键绕指腹旋转，内屏绕掌心旋转。任何一帧都不移动实际落点。
        var before = Vector3.Normalize(hand with { Z = 0 });
        var palm = arm.Palm + ArmPose.FingerLength * arm.Button * PanelSpace.World(before - new Vector3(sin, cos, 0));
        var wrist = palm - direction * PalmLength;
        // 肘围绕肩腕连线转动，双臂维持等长。只有接近伸直时，肩才沿出张方向送出。
        var delta = arm.Shoulder - wrist;
        var length = delta.Length();
        var axis = delta / length;
        var pole = new Vector3(side * 1.15f, -.8f, -.32f);
        var outward = Vector3.Normalize(pole - axis * Vector3.Dot(axis, pole));
        var up = side * Vector3.Cross(axis, outward);
        var (raise, spread) = MathF.SinCos(.95f * roll);
        var full = ReachBeforeShoulder - .12f * Math.Abs(roll) - .08f * arch;
        var room = full - length;
        var reach = full - .5f * (room + MathF.Sqrt(room * room + .01f));
        var height = MathF.Sqrt(ArmSegment * ArmSegment - reach * reach / 4);
        var elbow = wrist + axis * (.5f * reach) + height * (spread * outward + raise * up);
        // 按外键时腕角收至 25°，转入触屏时逐渐放宽至 45°，为交叉避让保留活动范围。
        var forearm = (wrist - elbow) / ArmSegment;
        var limit = float.Lerp(.7072f, .9063078f, arm.Button);
        var dot = Vector3.Dot(direction, forearm);
        if (dot < limit)
        {
            var naturalY = PanelSpace.Local(direction).Y;
            direction = limit * forearm + MathF.Sqrt(1 - limit * limit) * Vector3.Normalize(direction - forearm * dot);
            var local = PanelSpace.Local(direction);
            // 横掌的指尖本来就可能低于常规抬腕高度。以进入限位前的方向为界，
            // 否则跨过限位的那一帧会同时抬高掌面、把肩膀向后推。
            local.Y = Math.Max(local.Y, Math.Min(naturalY, .12f - .2f * local.Z));
            local.Z = Math.Min(local.Z, -.09f);
            direction = PanelSpace.World(Vector3.Normalize(local));
            var tangent = Vector3.Normalize(local with { Z = 0 });
            palm = arm.Palm + ArmPose.FingerLength * arm.Button * PanelSpace.World(before - tangent);
            wrist = palm - direction * PalmLength;
            dot = Vector3.Dot(direction, forearm);
            if (dot < limit)
                forearm = limit * direction + MathF.Sqrt(1 - limit * limit) * Vector3.Normalize(forearm - direction * dot);
            elbow = wrist - forearm * ArmSegment;
        }
        var shoulder = elbow + Vector3.Normalize(arm.Shoulder - elbow) * ArmSegment;
        return arm with { Shoulder = shoulder, Palm = palm, Wrist = wrist, Elbow = elbow };
    }

    internal static bool Overlap(PlayerPose pose) => CloserThan(pose, 0);

    private static bool CloserThan(PlayerPose pose, float threshold) =>
        Clearance(pose.Left, pose.Right, threshold) < threshold;

    // 用前臂、腕、掌缘、指尖和拇指的截面估算 DrawArm 的实体间距，最后由独立探针检查三角面。
    private static float Clearance(ArmPose a, ArmPose b, float stopBelow = float.NegativeInfinity)
    {
        Span<Vector4> left = stackalloc Vector4[18], right = stackalloc Vector4[18];
        Points(a, -1, left);
        Points(b, 1, right);
        // 用右臂全部截面球的包围盒排除相距较远的左臂截面。边界留出浮点舍入余量，
        // 可能接近的截面仍按原顺序逐对计算，保留相交时的负间距。
        var min = new Vector3(float.PositiveInfinity);
        var max = new Vector3(float.NegativeInfinity);
        foreach (var r in right)
        {
            var rPos = AsVector3(r);
            min = Vector3.Min(min, rPos - new Vector3(r.W));
            max = Vector3.Max(max, rPos + new Vector3(r.W));
        }
        var margin = .1f;
        foreach (var l in left)
        {
            var lPos = AsVector3(l);
            var outside = Vector3.Max(min - lPos, lPos - max);
            var limit = l.W + .1f + 1e-5f;
            if (outside.X > limit || outside.Y > limit || outside.Z > limit) continue;
            foreach (var r in right)
            {
                var radii = l.W + r.W;
                var dd = Vector3.DistanceSquared(lPos, AsVector3(r));
                if (dd < (radii + margin) * (radii + margin))
                {
                    margin = Math.Min(margin, MathF.Sqrt(dd) - radii);
                    if (margin < stopBelow) return margin;
                }
            }
        }
        return margin;

        static void Points(ArmPose arm, int side, Span<Vector4> points)
        {
            // 腕带到肘下逐渐加粗。弯肘处沿模型的圆角向内收，上臂同样占据空间。
            for (var i = 0; i <= 5; i++)
                points[i] = new(Vector3.Lerp(arm.Wrist, arm.Elbow, i / 6f), (11.75f + 1.6f * i) * Unit);
            var bend = Vector3.Dot(arm.Elbow - arm.Shoulder, arm.Wrist - arm.Elbow) / (ArmSegment * ArmSegment);
            var arc = arm.Elbow + (arm.Shoulder + arm.Wrist - 2 * arm.Elbow) * (.05f + .08f * (1 - bend));
            points[14] = new(arc, 20 * Unit);
            for (var i = 1; i <= 3; i++)
                points[14 + i] = new(Vector3.Lerp(arm.Elbow, arm.Shoulder, .21f * i), (20 + 2 * i) * Unit);
            points[6] = new(Vector3.Lerp(arm.Wrist, arm.Palm, .48f), 9.8f * Unit);
            var fingers = arm.FingerDirection;
            var axis = arm.PalmAxis;
            if (axis != default)
                fingers = Vector3.Normalize(fingers + axis * Vector3.Dot(axis, fingers) * 1.5f);
            var across = side * Vector3.Normalize(Vector3.Cross(fingers, PanelSpace.Normal));
            for (var i = -1; i <= 1; i++)
            {
                points[8 + i] = new(arm.Palm + across * (i * .065f) + fingers * .03f, .104f);
                points[11 + i] = new(arm.Palm + across * (i * (.10f + .055f * axis.Length())) +
                    fingers * .155f - PanelSpace.Normal * arm.FingerDrop * .65f, .077f);
            }
            var thumb = fingers.Y < 0 ? across : -across;
            points[13] = new(arm.Palm + thumb * (.19f + .018f * axis.Length()) + fingers * .035f, .078f);
        }
    }
}
