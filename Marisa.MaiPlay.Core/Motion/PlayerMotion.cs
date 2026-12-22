using System.Numerics;
using System.Runtime.CompilerServices;

namespace MaiPlay.Core;

/// <summary>操作面板以判定圈中心为轴向后倾斜。倾角为侧视图估算值。</summary>
internal static class PanelSpace
{
    private const float Tilt = 12 * MathF.PI / 180;
    private static readonly Matrix4x4 Rotation = Matrix4x4.CreateRotationX(-Tilt);
    public static Vector3 World(Vector3 local) => Vector3.Transform(local, Rotation);
    public static Vector3 Local(Vector3 world) => Vector3.Transform(world, Matrix4x4.Transpose(Rotation));
    public static readonly Vector3 Normal = World(Vector3.UnitZ);
}

internal readonly record struct ArmPose(Vector3 Shoulder, Vector3 Elbow, Vector3 Wrist, Vector3 Palm)
{
    internal const float ContactDepth = .085f, LiftHeight = .32f;
    internal const float FingerLength = .219f, FingerRadius = 2.45f, ButtonLift = .025f;
    public float Button { get; init; }
    public float ScreenFingers { get; init; }
    public float ParallelPalms { get; init; }
    public float HandProximity { get; init; }
    public Vector3 ShoulderAxis { get; init; } = Vector3.UnitX;
    public Vector3 PalmAxis { get; init; }
    public FingerTargets Targets { get; init; }
    public float Relaxation { get; init; }
    public float FingerDrop => float.Lerp(.032f, ContactDepth + ButtonLift - FingerRadius * PlayerMotion.Unit, Button)
        - ScreenFingers * ButtonLift;
    public static float Lift(float depth) => Math.Clamp((depth - ContactDepth) / LiftHeight, 0, 1);

    public Vector3 FingerDirection
    {
        get
        {
            var hand = Palm - Wrist;
            var n = PanelSpace.Normal;
            var depth = Vector3.Dot(Palm, n) - Button * ButtonLift;
            // 落掌时指尖沿着面板，抬起后顺着手腕向前放松。
            return Vector3.Normalize(hand - n * Vector3.Dot(hand, n) * (1 - .8f * Lift(depth)));
        }
    }
}

// 掐键只描述整只手的形状。内外落点确定虎口的方向和跨度，离开面板时一同跟随手腕。
internal readonly record struct PinchGrip(ChartPoint Key, ChartPoint Glass, bool Reverse, float Weight);

// XYZ 是指腹在面板上的目标，W 是由自然手型过渡到该落点的权重。
internal readonly record struct FingerTargets(Vector4 Thumb, Vector4 Index, Vector4 Middle, Vector4 Ring, Vector4 Little)
{
    public float Inward { get; init; }
    public float PalmPair { get; init; }
    public float Slide { get; init; }
    public PinchGrip Grip { get; init; }
    public static FingerTargets From(HandFrame frame)
    {
        var group = frame.Contacts[0].RigidGroup;
        var result = new FingerTargets { Inward = group == "spread-inward" ? 1 : 0, PalmPair = group == "palm-pair" ? 1 : 0 };
        if (frame.Contacts is [var first, _, _, var last, { Id: "outer-thumb" or "pinch-thumb" } thumb])
        {
            var reverse = thumb.Id == "outer-thumb";
            var offset = reverse ? ChartPoint.Lerp(first.Offset, last.Offset, .5) : thumb.Offset;
            var glass = new ChartPoint(frame.Position.X + offset.X, frame.Position.Y + offset.Y);
            return result with { Grip = new(CabinetGeometry.ButtonFace(frame.Position), glass, reverse, 1) };
        }
        foreach (var c in frame.Contacts)
        {
            if (c.RigidGroup is not ("spread" or "spread-inward" or "slide-tips")) continue;
            var point = new Vector3((float)(frame.Position.X + c.Offset.X), (float)-(frame.Position.Y + c.Offset.Y),
                (float)c.Radius);
            var pad = new Vector4(PanelSpace.World(point), 1);
            result = c.Id switch
            {
                "thumb" => result with { Thumb = pad },
                "index" or "finger1" => result with { Index = pad },
                "middle" or "finger2" => result with { Middle = pad },
                "finger3" => result with { Ring = pad },
                "finger4" => result with { Little = pad },
                _ => result
            };
        }
        return group == "slide-tips" && result.Index.W > 0 && result.Middle.W > 0
            ? result with { Slide = 1 } : result;
    }
}

internal readonly record struct PlayerPose(Vector3 Chest, Vector3 Hip, ArmPose Left, ArmPose Right)
{
    public Quaternion Torso { get; init; } = Quaternion.Identity;
    public float HeadRetraction { get; init; }
    public Quaternion Pelvis { get; init; } = Quaternion.Identity;
}

/// <summary>世界坐标以判定半径为单位，Y 向上，Z 从机台指向玩家。所有取样只依赖谱面时间。</summary>
internal sealed partial class PlayerMotion
{
    internal const float Unit = .0137f;
    internal const float ShoulderY = -5.06f + (468 - 134) * Unit;
    internal const float StanceDepth = 2.63f;
    internal const float ArmSegment = 1.34f;
    internal const double ApproachTime = .28;
    internal const float PalmLength = .264f;
    private const float ReachBeforeLean = 2 * ArmSegment - .06f;
    private const float ReachBeforeShoulder = 2 * ArmSegment - .02f;
    private const int AvoidanceHz = PlaybackSession.LogicHz / 4;
    private const float WristWidth = 22 * Unit, ElbowWidth = 42 * Unit;
    private readonly HandPath _left, _right;

    // 候选复核与播放器共享整条回放的避让结果。局部试解不进入缓存。
    private static readonly ConditionalWeakTable<HandReplay, PlayerMotion> Motions = new();
    internal static PlayerMotion ForReplay(HandReplay replay) => Motions.GetValue(replay, static r => new(r));

    public PlayerMotion(HandReplay replay) : this(replay.TrackFor(HandSide.Left), replay.TrackFor(HandSide.Right),
        double.NegativeInfinity, double.PositiveInfinity) { }

    // 候选排序只求局部的避让。保留原轨的入场、出场和采样相位，最后用整条回放复核。
    internal PlayerMotion(IReadOnlyList<HandTrack> tracks, double from, double until) :
        this(tracks.FirstOrDefault(t => t.Hand == HandSide.Left), tracks.FirstOrDefault(t => t.Hand == HandSide.Right),
            from - FocusWindow, until + FocusWindow) { }

    private PlayerMotion(HandTrack? leftTrack, HandTrack? rightTrack, double from, double until)
    {
        _left = new(leftTrack, -1);
        _right = new(rightTrack, 1);
        if (leftTrack == null || rightTrack == null)
        {
            if (leftTrack != null || rightTrack != null)
                PlanClearance([leftTrack == null ? _right : _left], from, until);
            return;
        }

        // 两手空档在时间上不相交时，任一空档的采样都读不到另一段的避让结果。
        // 每段内部仍先让时间充裕的一侧退开，相同长度保持左手在先。
        var flights = FlightGroups(from, until);
        ForEachFlight(flights, PlanRetreat);
        PlanClearance(_left.First < _right.First ? [_left, _right] : [_right, _left], from, until);
        ClearFlights(flights);
    }

    private List<Gap[]> FlightGroups(double from, double until)
    {
        var groups = new List<Gap[]>();
        var current = new List<Gap>();
        var last = double.NegativeInfinity;
        foreach (var gap in _left.Gaps.Concat(_right.Gaps).Where(g => g.CanMove && g.End >= from && g.Start <= until)
                     .OrderBy(g => g.Start))
        {
            if (gap.Start >= last && current.Count > 0) Flush();
            last = Math.Max(last, gap.End);
            current.Add(gap);
        }
        if (current.Count > 0) Flush();
        return groups;

        void Flush()
        {
            groups.Add(current.OrderByDescending(g => g.End - g.Start).ThenBy(g => g.Hand == _left ? 0 : 1).ToArray());
            current.Clear();
        }
    }

    private static void ForEachFlight(List<Gap[]> groups, Action<Gap> action)
    {
        void Run(Gap[] group)
        {
            foreach (var gap in group) action(gap);
        }
        if (groups.Count < 2) groups.ForEach(Run);
        else Parallel.ForEach(groups, Run);
    }

    private void PlanRetreat(Gap gap)
    {
        var other = gap.Hand == _left ? _right : _left;
        var start = Math.Max(gap.Start, other.First);
        var end = Math.Min(gap.End, other.Settled);
        if (start >= end) return;

        var samples = (int)Math.Ceiling((end - start) * AvoidanceHz);
        int lift = 0, half = 0, full = 0, up = 0, down = 0, outside = 0;
        for (var i = 0; i < samples; i++)
        {
            var time = start + (i + .5) * (end - start) / samples;
            var left = _left.At(time, out var leftButton);
            var right = _right.At(time, out var rightButton);
            var a = gap.Hand == _left ? gap.Retreat(time, left, Vector3.One) : left;
            var b = gap.Hand == _right ? gap.Retreat(time, right, Vector3.One) : right;
            const float clearance = 2 * (PalmLength + 21 * PlayerMotion.Unit);
            if (right.X - left.X > clearance && b.X - a.X > clearance) continue;

            var focus = FocusAt(time);
            bool Hits(Vector3 l, Vector3 r) => Overlap(Pose(focus.Center, l, r, leftButton, rightButton));
            var original = Hits(left, right);
            lift += Score(Hits(left with { Z = a.Z }, right with { Z = b.Z }));
            half += Score(Hits((left + a) / 2, (right + b) / 2));
            full += Score(Hits(a, b));
            // 掌缘擦过另一只手时，朝自己一侧让出指宽，比整只手退回身体前方更快。
            var outwards = gap.Outward(time);
            outside += Score(gap.Hand == _left ? Hits(left + outwards, right) : Hits(left, right + outwards));
            // 空档不够来回时，可沿面板向上或向下绕开另一只手，方向整段固定。
            if (!gap.CanArc) continue;
            var offset = gap.Arc(time) * Vector3.UnitY;
            up += Score(gap.Hand == _left ? Hits(left + offset, right) : Hits(left, right + offset));
            down += Score(gap.Hand == _left ? Hits(left - offset, right) : Hits(left, right - offset));
            // 移除一帧旧冲突不足以抵消在另一处制造的冲突。
            int Score(bool collision) => collision == original ? 0 : collision ? -2 : 1;
        }
        var best = Math.Max(lift, Math.Max(half, full));
        if (outside > 0 && outside >= Math.Max(best, Math.Max(up, down))) gap.StepAside = true;
        else if (Math.Max(up, down) > Math.Max(best, 0)) gap.Vertical = up > down ? 1 : -1;
        else if (best > 0) gap.Amount = best == lift ? Vector3.UnitZ : best == half ? new(.5f) : Vector3.One;
    }

    public PlayerPose At(double time)
    {
        var focus = FocusAt(time);
        var pose = Pose(focus.Center, _left.At(time, out var leftButton), _right.At(time, out var rightButton), leftButton, rightButton);
        return Apply(Attach(pose, focus, time, fingers: true), ClearanceAt(time));
    }

    // 以同一时间轴上的独立落手和屏上行程估计繁忙程度。长按、加密关键帧都不会增加击打次数。
    private const int FocusHz = 24, FilterRadius = 4;
    internal const double FocusWindow = (3 * FilterRadius + 1d) / FocusHz;

    private readonly record struct Focus(Vector3 Center, float Reach, float Turn, float Height, float Support, float Cross, float Effort);
    private Focus FocusAt(double time)
    {
        var left = _left.FocusAt(time);
        var right = _right.FocusAt(time);
        var l = Math.Max(0, left.X);
        var r = Math.Max(0, -right.X);
        var turn = l - r;
        var reach = Math.Clamp(Math.Max(Math.Max(l, r), Math.Max(left.Y, right.Y) * .7f), 0, 1);
        var height = right.Y - left.Y;
        var support = left.X + right.X - (right.X - left.X) * Math.Clamp(height, -1, 1);
        // 零星落手只为远端留小幅前倾，密集段才让胸髋随连续出张一起转动。
        var effort = float.Lerp(.10f * reach, 1, Smooth((left.W + right.W - 4.5f) / 6.5f));
        var center = (AsVector3(left) + AsVector3(right)) * (.5f * effort);
        return new(center, reach, turn * effort, height * effort, support * effort, Math.Min(l, r), effort);
    }

    private static Vector3 AsVector3(Vector4 value) => new(value.X, value.Y, value.Z);

    private static PlayerPose Apply(PlayerPose pose, Vector4 adjust) => pose with
    {
        Left = Adjust(pose.Left, -1, adjust.X, adjust.Y),
        Right = Adjust(pose.Right, 1, adjust.Z, adjust.W)
    };

    private PlayerPose Attach(PlayerPose pose, Focus target, double time, bool fingers = false)
    {
        var (focus, reach, turn, height, support, cross, effort) = target;
        // 脚下站位不变，髋部小幅跟随。出张手的肩向机台送出，保留正对屏幕的视野。
        const float spine = 173 * Unit;
        var shift = Math.Clamp(focus.X * .32f + turn * .09f + support * .05f, -.35f, .35f);
        var hip = new Vector3(shift * .32f, ShoulderY + .18f - spine + .07f * focus.Y - .03f * reach * effort, StanceDepth);
        var lean = new Vector3(shift - hip.X, 0, -.12f - (.055f + .135f * effort) * reach);
        lean.Y = MathF.Sqrt(spine * spine - lean.LengthSquared());
        var chest = hip + lean;
        var up = lean / spine;
        var tilt = Quaternion.Normalize(new Quaternion(Vector3.Cross(Vector3.UnitY, up), 1 + up.Y));
        var yaw = -.22f * Math.Clamp(turn + .18f * support, -1, 1);
        var torso = tilt * Quaternion.CreateFromYawPitchRoll(yaw, 0, height * .032f);
        var pelvis = Quaternion.CreateFromAxisAngle(Vector3.UnitY, yaw * .3f);
        var center = chest - Vector3.Transform(Vector3.UnitZ, torso) * .37f;
        var axis = Vector3.Transform(Vector3.UnitX, torso);
        // 双掌并排时，完整指长可能超出避碰用的近似体。给模型保留并掌的朝向余量。
        var spacing = PanelSpace.Local(pose.Right.Palm - pose.Left.Palm);
        var proximity = Smooth((2 * (PalmLength + ArmPose.FingerLength) - spacing.Length()) / PalmLength);
        var parallel = Smooth(spacing.X / PalmLength) * proximity * Smooth(1 - Math.Abs(spacing.Y) / PalmLength)
            * (1 - Math.Max(pose.Left.Button, pose.Right.Button));
        ArmPose Place(ArmPose arm, int side)
        {
            var shoulder = center + axis * (side * 1.04f);
            var path = side < 0 ? _left : _right;
            return arm with
            {
                Shoulder = shoulder, ShoulderAxis = axis, PalmAxis = path.PalmAxisAt(time),
                ScreenFingers = fingers ? path.ScreenFingersAt(time) : 0,
                ParallelPalms = parallel,
                HandProximity = proximity,
                Targets = fingers ? path.TargetsAt(time) : default,
                Relaxation = fingers ? path.RelaxationAt(time) : 0
            };
        }
        return new(chest, hip, Place(pose.Left, -1), Place(pose.Right, 1))
        {
            Torso = torso, Pelvis = pelvis, HeadRetraction = .27f * Smooth(cross)
        };
    }

    private static PlayerPose Pose(Vector3 focus, Vector3 left, Vector3 right, float leftButton, float rightButton)
    {
        var neutral = new Vector3(0, PlayerMotion.ShoulderY + .18f, StanceDepth - .12f);
        var chest = neutral + new Vector3(focus.X * .55f, focus.Y * .22f, 0);
        var hip = new Vector3(chest.X * .42f, chest.Y - 173 * PlayerMotion.Unit, StanceDepth);

        // 远端和交叉动作先向机台倾身，避免直接拉长手臂。
        var (lp, lw) = Hand(left, -1, leftButton);
        var (rp, rw) = Hand(right, 1, rightButton);
        chest.Z = Math.Clamp(Math.Min(Reach(lw, -1), Reach(rw, 1)), StanceDepth - .53f, chest.Z);
        return new(chest, hip, Solve(lp, lw, -1) with { Button = leftButton }, Solve(rp, rw, 1) with { Button = rightButton });

        Vector3 Shoulder(int side, float button = 0) => Vector3.Lerp(chest, neutral, button) + new Vector3(side * 1.04f, 0, -.37f);
        float Reach(Vector3 wrist, int side)
        {
            var delta = Shoulder(side) - wrist;
            return wrist.Z + .37f + MathF.Sqrt(Math.Max(0, ReachBeforeLean * ReachBeforeLean - delta.X * delta.X - delta.Y * delta.Y));
        }
        (Vector3 Palm, Vector3 Wrist) Hand(Vector3 local, int side, float button)
        {
            // 先估算肘位，再沿前臂方向放置手腕。悬空时自然伸展，接触时手掌逐渐贴向面板。
            var palm = PanelSpace.World(local);
            var guide = Vector3.Normalize(new Vector3((local.X - side * 1.2f) * .72f,
                Math.Max(.4f, .86f + local.Y * .4f), 0));
            var estimate = PanelSpace.World(local + .18f * Vector3.UnitZ - .19f * guide);
            // 键上手型以自然站位定向，避免另一只手或躯干的晃动拖动已按住的手。
            var elbow = Elbow(Shoulder(side, button), estimate, side);
            var approach = PanelSpace.Local(Vector3.Normalize(palm - elbow));
            float lift = ArmPose.Lift(local.Z);
            var direction = approach + guide * float.Lerp(.95f, .35f, lift);
            // 低位交叉时也保留朝上的分量，避免指尖与面板垂直导致掌背翻转。
            direction.Y = Math.Max(direction.Y, .25f);
            direction.Z = Math.Min(direction.Z, -.32f);
            // 外键坐标表示指腹中心。沿手指在面板上的方向反推掌心，低位键也保留手腕朝向。
            if (button > 0)
            {
                var tangent = Vector3.Normalize(direction with { Z = 0 });
                palm += button * (ArmPose.ButtonLift * PanelSpace.Normal - ArmPose.FingerLength * PanelSpace.World(tangent));
            }
            return (palm, palm - PanelSpace.World(Vector3.Normalize(direction)) * PalmLength);
        }
        static Vector3 Elbow(Vector3 shoulder, Vector3 wrist, int side) =>
            Bend(shoulder, wrist, new(side * 1.15f, -.8f, -.32f), ArmSegment);

        ArmPose Solve(Vector3 palm, Vector3 wrist, int side)
        {
            var shoulder = Shoulder(side);
            // 跨屏时肩部向前内收，肘部绕开更宽的腹部。
            float excess = Math.Max(0, Vector3.Distance(shoulder, wrist) - ReachBeforeShoulder);
            shoulder += Vector3.Normalize(wrist - shoulder) * Math.Min(excess, .55f);
            return new(shoulder, Elbow(shoulder, wrist, side), wrist, palm);
        }
    }

    // 两段等长骨骼，关节位于垂直于首尾连线的圆上。超出可达范围时优先保留手位。
    internal static Vector3 Bend(Vector3 start, Vector3 end, Vector3 pole, float length)
    {
        var axis = end - start;
        var middle = (start + end) * .5f;
        var radiusSquared = length * length - axis.LengthSquared() * .25f;
        if (radiusSquared <= 0) return middle;
        if (axis.LengthSquared() < 1e-8f) return start + Vector3.Normalize(pole) * length;
        axis = Vector3.Normalize(axis);
        var bend = pole - Vector3.Dot(pole, axis) * axis;
        if (bend.LengthSquared() < 1e-6f)
            bend = Vector3.Cross(axis, Math.Abs(axis.X) < .8f ? Vector3.UnitX : Vector3.UnitY);
        return middle + Vector3.Normalize(bend) * MathF.Sqrt(radiusSquared);
    }

    private sealed class Gap(HandPath hand, double start, double end, double distance, double speed, double reserve)
    {
        public HandPath Hand => hand;
        public double Start => start;
        public double End => end;
        public bool CanMove => double.IsFinite(_returnTime) && _returnTime > 0;
        // 错开一只手腕的距离至少需要两段缓动。时间够回正时优先回到身体同侧。
        public bool CanArc => (end - start) * speed >= 3 * WristWidth && end - start < 2 * _returnTime;
        private readonly double _returnTime = speed > 0 ? 1.5 * distance / speed : 0;
        public Vector3 Amount { get; set; }
        public int Vertical { get; set; }
        public bool StepAside { get; set; }
        public Vector3 Offset { get; set; }
        public Vector3 Divert(double time, Vector3 point)
        {
            var duration = Math.Max(.075, 1.5 * Offset.Length() / reserve);
            var p = point + Excursion(time, duration) * Offset;
            p.Z = Math.Max(p.Z, float.Lerp(ArmPose.ContactDepth, point.Z, .2f));
            return p;
        }

        public Vector3 Outward(double time)
        {
            const float width = 8 * Unit;
            return Vector3.UnitX * (Math.Sign(hand.Rest.X) * width * Excursion(time, 1.5 * width / speed));
        }

        public float Arc(double time) => ElbowWidth * Excursion(time, 1.5 * ElbowWidth / speed);

        public Vector3 Retreat(double time, Vector3 palm, Vector3 fraction)
        {
            var amount = fraction * Excursion(time, _returnTime);
            return palm * (Vector3.One - amount) + hand.Rest * amount;
        }

        private float Excursion(double time, double duration)
        {
            // 时间不足时缩短退让距离，保持进出速度连续。
            var travel = Math.Min(duration, (end - start) / 2);
            return (float)(travel / duration) * Smooth(Math.Min(time - start, end - time) / travel);
        }
    }

    internal static double Ease(double t, double ramp)
    {
        // 速度从 0 按抛物线升至巡航速度，减速段对称。积分归一化后峰速为均速 / (1 - 2r/3)。
        if (t <= 0 || t >= 1) return Math.Clamp(t, 0, 1);
        var u = Math.Min(t, 1 - t);
        var distance = u < ramp ? u * (u / ramp) * (1 - u / (3 * ramp)) : u - ramp / 3;
        var progress = distance / (1 - 2 * ramp / 3);
        return t <= .5 ? progress : 1 - progress;
    }

    private static float Smooth(double value)
    {
        var t = (float)Math.Clamp(value, 0, 1);
        return t * t * (3 - 2 * t);
    }

    private sealed class HandPath
    {
        private readonly HandTrack? _track;
        public Vector3 Rest { get; }
        public double First => _track!.Frames[0].Time;
        public double Last => _track!.Frames[^1].Time;
        private readonly double _recover = double.PositiveInfinity;
        public double Settled { get; }
        public List<Gap> Gaps { get; } = [];
        private readonly List<double> _edges = [];
        private readonly List<double> _contactTimes = [];
        private readonly List<bool> _buttons = [];
        private readonly List<bool> _pads = [];
        private readonly List<bool> _screenFingers = [];
        private readonly Dictionary<int, FingerTargets> _targets = new();
        private readonly List<double> _presses = [];
        private readonly List<Vector3> _palms = [];
        private const double LiftTime = .095;
        private readonly Vector4[] _focus = [];

        public HandPath(HandTrack? track, int side)
        {
            _track = track;
            Rest = new(side * .77f, -.64f, .62f);
            if (track is null) return;
            var model = new HumanMotionModel();
            var speed = model.PreferredSpeedMillimetersPerSecond / model.Geometry.JudgementRadiusMillimeters;
            var rest = new ChartPoint(Rest.X, -Rest.Y);
            var maximum = model.MaxSpeedMillimetersPerSecond / model.Geometry.JudgementRadiusMillimeters;
            var frames = track.Frames;
            Settled = Last;
            for (var i = 0; i < frames.Count; i++)
            {
                var frame = frames[i];
                var active = frame.Contacts.Count > 0;
                if (!active && _edges.Count % 2 == 0) continue;
                // 离屏沿用释放前的手型。外部轨迹也允许在相邻帧直接切换触屏和外键。
                _contactTimes.Add(frame.Time);
                _buttons.Add(active ? frame.Contacts.Any(c => c.Channel == InputChannel.Button) : _buttons[^1]);
                _screenFingers.Add(active ? !_buttons[^1] && frame.Contacts[0].RigidGroup == "fingers" : _screenFingers[^1]);
                _pads.Add(active ? _buttons[^1] || _screenFingers[^1] || frame.Contacts[0].RigidGroup == "slide-tips" : _pads[^1]);
                var targets = active ? FingerTargets.From(frame) : _targets.GetValueOrDefault(_contactTimes.Count - 2);
                if (targets != default) _targets.Add(_contactTimes.Count - 1, targets);
                if (active && frame.Contacts[0].RigidGroup is "spread" or "spread-inward" && _edges.Count % 2 == 1 &&
                    frame.Contacts.Any(c => !frames[i - 1].Contacts.Any(p => p.Id == c.Id)))
                    _presses.Add(frame.Time);
                // 横掌可以先由掌缘落下。仅一侧有偏移时也能确定长轴，轴的两个方向等价。
                var palm = active ? Vector3.Zero : _palms[^1];
                if (active)
                    foreach (var part in frame.Contacts)
                        if (part is { Channel: InputChannel.Touch, RigidGroup: "palm" or "palm-pair" } && part.Offset != default)
                        {
                            var (sin, cos) = Math.SinCos(Math.Atan2(-part.Offset.Y, part.Offset.X));
                            palm = PanelSpace.World(new((float)cos, (float)sin, 0));
                            // 落掌时沿前臂来向选定指尖所在端，连拍时保持朝向连续。
                            var guide = PanelSpace.World(new((float)frame.Position.X - side * 1.2f, 1, 0));
                            // 下沿斜掌的指端朝上，随同侧爬升，避免按肩膀所在侧选成向下的掌端。
                            if (frame.Position.Y > 0 && Math.Abs(sin) >= .5 - 1e-8)
                                guide = PanelSpace.World(Vector3.UnitY);
                            // 持续接触要守住原来的掌缘。重新落掌时优先选顺着前臂的方向，
                            // 只有两种朝向都相近才沿用前一拍，避免连续换向后反折手腕。
                            if (_palms.Count > 0 && _palms[^1] != default &&
                                (_edges.Count % 2 == 1 || frame.Time - _contactTimes[^2] < 2 * LiftTime &&
                                    Math.Abs(Vector3.Dot(guide, palm)) < .25f))
                                guide = _palms[^1];
                            if (Vector3.Dot(guide, palm) < 0) palm = -palm;
                            break;
                        }
                _palms.Add(palm);
                if (active && _edges.Count % 2 == 1) continue;
                _edges.Add(frame.Time);
                if (frame.Contacts.Count > 0) continue;

                var distance = frame.Position.DistanceTo(rest);
                var available = maximum;
                for (var j = i + 1; j < frames.Count; j++)
                {
                    var a = frames[j - 1];
                    var b = frames[j];
                    distance = Math.Max(distance, b.Position.DistanceTo(rest));
                    available = Math.Min(available, maximum - a.Position.DistanceTo(b.Position) / (b.Time - a.Time));
                    if (b.Contacts.Count > 0) break;
                    i = j;
                }
                double end;
                if (i + 1 < frames.Count) end = frames[i + 1].Time;
                else
                {
                    // 收尾不能让伸到对侧的手永远留在那里。接完日志中的全部离屏轨迹，再放松到站姿。
                    _recover = Math.Max(Last, frame.Time + 2 * model.PreferredStrikeIntervalSeconds);
                    var tail = frames[^1].Position;
                    var remaining = new ChartPoint(Math.Clamp(tail.X, -2, 2), Math.Clamp(tail.Y, -2, 2)).DistanceTo(rest);
                    end = Settled = _recover + Math.Max(LiftTime, 1.5 * remaining / speed);
                }
                // smoothstep 的峰值导数为 1.5。只使用原轨迹剩余的平面速度余量。
                distance = Math.Sqrt(distance * distance + Math.Pow(Rest.Z - ArmPose.ContactDepth, 2));
                Gaps.Add(new(this, frame.Time, end, distance, Math.Min(available, speed), Math.Min(available, speed * 2)));
            }
            _focus = BuildFocus(frames);
        }

        private Vector4[] BuildFocus(IReadOnlyList<HandFrame> frames)
        {
            // 平滑窗口在两侧各补一段，静止端点无需逐帧延长。每条手轨单独建表，避免为两手之间的空白分配内存。
            var samples = new Vector4[(int)Math.Ceiling((Last - First + 2 * FocusWindow) * FocusHz) + 1];
            var origin = First - FocusWindow;
            for (var i = 0; i < samples.Length; i++)
            {
                var p = At(origin + (double)i / FocusHz, out _, false);
                samples[i] = new(p.X, p.Y, 0, 0);
            }
            for (var i = 0; i < frames.Count; i++)
            {
                var frame = frames[i];
                var t = (frame.Time - origin) * FocusHz;
                if (i == 0 || frames[i - 1].Contacts.Count == 0)
                {
                    if (frame.Contacts.Count != 0) samples[(int)Math.Round(t)].W += FocusHz;
                    continue;
                }
                var previous = frames[i - 1];
                var distance = previous.Position.DistanceTo(frame.Position);
                if (distance == 0) continue;
                var start = (previous.Time - origin) * FocusHz;
                var amount = distance * FocusHz / (t - start);
                for (var j = (int)start; j < t; j++)
                    samples[j].W += (float)(amount * (Math.Min(t, j + 1) - Math.Max(start, j)));
            }

            // 三次等宽滑动平均，跨拍保持转身，前瞻与收势对称，随机拖动时与顺播一致。
            var work = new Vector4[samples.Length];
            for (var pass = 0; pass < 3; pass++)
            {
                var total = Vector4.Zero;
                for (var j = -FilterRadius; j < FilterRadius; j++) total += samples[Math.Max(0, j)];
                for (var j = 0; j < samples.Length; j++)
                {
                    total += samples[Math.Min(j + FilterRadius, samples.Length - 1)];
                    work[j] = total / (2 * FilterRadius + 1);
                    total -= samples[Math.Max(0, j - FilterRadius)];
                }
                (work, samples) = (samples, work);
            }
            return samples;
        }

        public Vector4 FocusAt(double time)
        {
            if (_focus.Length == 0) return new(Rest, 0);
            var at = Math.Clamp((time - First + FocusWindow) * FocusHz, 0, _focus.Length - 1);
            var i = (int)at;
            return i == _focus.Length - 1 ? _focus[i] : Vector4.Lerp(_focus[i], _focus[i + 1], (float)(at - i));
        }

        public Vector3 PalmAxisAt(double time)
        {
            var index = _contactTimes.BinarySearch(time);
            if (index >= 0) return _palms[index];
            var next = ~index;
            var from = next > 0 ? _palms[next - 1] : Vector3.Zero;
            var to = next < _palms.Count ? _palms[next] : Vector3.Zero;
            if (from == default && to == default) return default;
            var since = next == 0 ? double.PositiveInfinity : time - _contactTimes[next - 1];
            var until = next == _palms.Count ? double.PositiveInfinity : _contactTimes[next] - time;
            // 连拍时直接换掌形，长空档则先放松、接近下一拍时再张开。
            var inContact = (~_edges.BinarySearch(time) & 1) != 0;
            if (inContact || since + until < 2 * LiftTime)
                return Vector3.Lerp(from, to, Smooth(since / (since + until)));
            return from * Smooth(1 - since / LiftTime) + to * Smooth(1 - until / LiftTime);
        }

        // 换手型只在抬手靠近最高点时进行，半程之前完成预备，最后半程整手下落。
        private static float GripWeight(double away, double gap) =>
            Smooth(2 - 2 * away / Math.Min(LiftTime, gap / 2));

        // 离屏高度只决定回弹行程。两拍之间必须有完整收手、再准备的时间才松指。
        public float RelaxationAt(double time)
        {
            var index = _edges.BinarySearch(time);
            if (index >= 0 || (~index & 1) != 0) return 0;
            var next = ~index;
            var since = next == 0 ? double.PositiveInfinity : time - _edges[next - 1];
            var until = next == _edges.Count ? double.PositiveInfinity : _edges[next] - time;
            return Smooth((Math.Min(since, until) - LiftTime) / (2 * LiftTime));
        }

        public FingerTargets TargetsAt(double time)
        {
            if (_targets.Count == 0) return default;
            var index = _contactTimes.BinarySearch(time);
            if (index >= 0)
            {
                var current = _targets.GetValueOrDefault(index);
                return current.Inward == 0 ? current : ReleaseFingers(current, index, 0);
            }
            var next = ~index;
            var from = _targets.GetValueOrDefault(next - 1);
            var to = _targets.GetValueOrDefault(next);
            if (from == default && to == default) return default;
            var since = next == 0 ? double.PositiveInfinity : time - _contactTimes[next - 1];
            var until = next == _contactTimes.Count ? double.PositiveInfinity : _contactTimes[next] - time;
            var gap = (~_edges.BinarySearch(time) & 1) == 0;
            // 滑星时和判定器共用刚性插值。直接对两个世界坐标做线性插值会让转腕时指距缩短。
            if (!gap && from.Slide > 0 && to.Slide > 0)
            {
                var frames = _track!.Frames;
                var i = HandReplay.FrameIndexAt(frames, time);
                var a = frames[i];
                var b = frames[i + 1];
                var t = since / (since + until);
                var p = ChartPoint.Lerp(a.Position, b.Position, t);
                var pair = from;
                foreach (var c in a.Contacts)
                {
                    var (offset, radius) = HandReplay.ContactGeometryAt(c, a, b, t);
                    var pad = new Vector4(PanelSpace.World(new((float)(p.X + offset.X), -(float)(p.Y + offset.Y), (float)radius)), 1);
                    if (c.Id == "index") pair = pair with { Index = pad };
                    if (c.Id == "middle") pair = pair with { Middle = pad };
                }
                return pair;
            }
            var grip = since < until ? from.Grip : to.Grip;
            if (from.Grip.Weight > 0 && to.Grip.Weight > 0 && from.Grip.Reverse == to.Grip.Reverse &&
                since + until < 2 * LiftTime)
            {
                // 同手连掐保持虎口张开。移到下一键时沿手路转腕，不在空中收指再伸指。
                var t = Smooth(since / (since + until));
                grip = new(ChartPoint.Lerp(from.Grip.Key, to.Grip.Key, t),
                    ChartPoint.Lerp(from.Grip.Glass, to.Grip.Glass, t), from.Grip.Reverse, 1);
            }
            else if (gap && grip.Weight > 0)
                grip = grip with { Weight = GripWeight(Math.Min(since, until), since + until) };

            Vector4 Blend(Vector4 a, Vector4 b)
            {
                if (gap)
                {
                    var rise = Math.Min(LiftTime, (since + until) / 2);
                    return since < until ? a with { W = a.W * Smooth(1 - since / rise) }
                        : b with { W = b.W * Smooth(1 - until / rise) };
                }
                if (a.W == 0) return b with { W = b.W * Smooth(1 - until / Math.Min(LiftTime, since + until)) };
                if (b.W == 0) return from.Inward > 0 && to.Inward > 0 ? a :
                    a with { W = Smooth(1 - since / Math.Min(LiftTime, since + until)) };
                return Vector4.Lerp(a, b, (float)(since / (since + until)));
            }
            var result = new FingerTargets(Blend(from.Thumb, to.Thumb), Blend(from.Index, to.Index), Blend(from.Middle, to.Middle),
                Blend(from.Ring, to.Ring), Blend(from.Little, to.Little))
                {
                    Grip = grip,
                    PalmPair = from.PalmPair > 0 && to.PalmPair > 0 && since + until < 2 * LiftTime
                        ? 1 : Blend(new(0, 0, 0, from.PalmPair), new(0, 0, 0, to.PalmPair)).W,
                    Slide = Blend(new(0, 0, 0, from.Slide), new(0, 0, 0, to.Slide)).W,
                    Inward = Blend(new(0, 0, 0, from.Inward), new(0, 0, 0, to.Inward)).W
                };
            return !gap && from.Inward > 0 ? ReleaseFingers(result, next - 1, since) : result;
        }

        // 交接中先压稳新支点。旧指从释放那一刻才开始收起，不能提前离开仍在按住的区域。
        private FingerTargets ReleaseFingers(FingerTargets pose, int index, double since)
        {
            if (since >= LiftTime || !_targets.TryGetValue(index - 1, out var old) || old.Inward == 0)
                return pose;
            var weight = Smooth(1 - since / LiftTime);
            Vector4 Release(Vector4 before, Vector4 now) => now.W == 0 && before.W > 0 ? before with { W = weight } : now;
            return pose with
            {
                Thumb = Release(old.Thumb, pose.Thumb), Index = Release(old.Index, pose.Index),
                Middle = Release(old.Middle, pose.Middle), Ring = Release(old.Ring, pose.Ring),
                Little = Release(old.Little, pose.Little)
            };
        }

        public float ScreenFingersAt(double time) => ContactWeight(time, _contactTimes.BinarySearch(time), _screenFingers);

        private float ContactWeight(double time, int index, List<bool> states)
        {
            if (index >= 0) return states[index] ? 1 : 0;
            var next = ~index;
            var from = next > 0 && states[next - 1];
            var to = next < states.Count && states[next];
            if (from == to) return from ? 1 : 0;
            var since = next == 0 ? double.PositiveInfinity : time - _contactTimes[next - 1];
            var until = next == states.Count ? double.PositiveInfinity : _contactTimes[next] - time;
            var away = from ? since : until;
            if (_targets.GetValueOrDefault(from ? next - 1 : next).Grip.Weight > 0)
                return GripWeight(away, since + until);
            // 换面时指腹和掌心一起缓动。空档越短，加减速段越短，尽量用足离屏的时间。
            var travel = Math.Min(since + until, LiftTime);
            return (float)Ease(1 - away / travel, .5 * travel / LiftTime);
        }

        public Vector3 At(double time, out float button, bool retreat = true)
        {
            button = 0;
            if (_track is null) return Rest;
            var frames = _track.Frames;
            var approach = Smooth((time - frames[0].Time) / ApproachTime + 1);
            if (approach == 0) return Rest;
            var point = HumanMotionModel.PositionAt(frames, time);
            var index = _edges.BinarySearch(time);
            Gap? gap = null;
            var lift = 0f;
            if (index < 0 && (~index % 2) == 0)
            {
                var next = ~index;
                if (retreat && next > 0) gap = Gaps[next / 2 - 1];
                var since = next == 0 ? double.PositiveInfinity : time - _edges[next - 1];
                var until = next == _edges.Count ? double.PositiveInfinity : _edges[next] - time;
                // 短间隙缩短抬手行程，最高点竖向速度归零后再落下。
                var rise = Math.Min(LiftTime, (since + until) / 2);
                lift = ArmPose.LiftHeight * Smooth(rise / LiftTime) * Smooth(Math.Min(since, until) / rise);
            }
            // 已落下的指腹保持原位，下一指按下前掌心微抬再落回。
            var press = _presses.BinarySearch(time);
            if (press < 0 && ~press < _presses.Count)
            {
                var remaining = _presses[~press] - time;
                lift += .016f * Smooth(1 - Math.Abs(remaining / LiftTime - 1));
            }
            var contactIndex = _contactTimes.BinarySearch(time);
            button = ContactWeight(time, contactIndex, _pads) * approach;
            var outer = ContactWeight(time, contactIndex, _buttons) * approach;
            var scale = float.Lerp(1, (float)(CabinetGeometry.ButtonFaceRadius / CabinetGeometry.ButtonRadius), outer);
            // 外部日志可以包含远离机台的坐标，仅在显示时限制到场景范围。
            var palm = new Vector3(Math.Clamp((float)point.X * scale, -2, 2),
                -Math.Clamp((float)point.Y * scale, -2, 2), ArmPose.ContactDepth + lift);
            if (time > _recover) palm = Vector3.Lerp(palm, Rest, Smooth((time - _recover) / (Settled - _recover)));
            if (gap != null && gap.Offset != default) return gap.Divert(time, palm);
            if (gap is { StepAside: true }) return palm + gap.Outward(time);
            if (gap is not null && gap.Vertical != 0)
                return palm + Vector3.UnitY * (gap.Arc(time) * gap.Vertical);
            if (gap is not null && gap.Amount != Vector3.Zero)
                return gap.Retreat(time, palm, gap.Amount);
            return Vector3.Lerp(Rest, palm, approach);
        }
    }
}
