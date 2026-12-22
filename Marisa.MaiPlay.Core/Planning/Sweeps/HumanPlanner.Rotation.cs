using static MaiPlay.Core.ContactTrajectoryCompiler;

namespace MaiPlay.Core;

public static partial class HumanPlanner
{
    // A 区多边形并非严格旋转对称。取八区中心的平均半径，使连续转圈不随扇区抖动。
    private static readonly double ScreenRadius = Enumerable.Range(1, 8)
        .Average(i => TouchCentre($"A{i}").DistanceTo(default));

    // 四指沿切线排开，让最外侧指腹刚好贴到传感器画布外沿。
    private static readonly double RimRadius = Fingers(new(1, 0), InputChannel.Touch)
        .Min(f => Math.Sqrt(Math.Pow(1 - f.Radius, 2) - f.Offset.Y * f.Offset.Y));

    // 保留原采样相位和扫尾减速。整条弧统一外移，不能逐键变径。
    private static HandPlan MoveSweepsToRim(HandPlan plan, HumanMotionModel model, CancellationToken token)
    {
        foreach (var lane in plan.Strokes.GroupBy(s => s.Hand))
        {
            var strokes = lane.OrderBy(s => s.Start).ToArray();
            for (var i = 0; i < strokes.Length; i++)
            {
                if (!ScreenKey(strokes[i])) continue;
                var first = i;
                while (i + 1 < strokes.Length && strokes[i + 1].SweepFromNoteId == strokes[i].NoteId &&
                       ScreenKey(strokes[i + 1])) i++;
                if (first == i) continue;
                token.ThrowIfCancellationRequested();
                var run = strokes[first..(i + 1)];
                var ids = run.Select(s => s.NoteId).ToHashSet();
                if (!TechniqueVerification.SelfContained(plan, ids)) continue;
                var start = run[0].Start;
                var end = run[^1].End;
                var arc = plan.Replay.TrackFor(lane.Key)!.Frames.Where(f => f.Time >= start && f.Time <= end).ToArray();
                // 绕过另一只手的内切弧、变半径接力和其他手型保留各自的避让空间。
                if (arc.Length < 2 || arc[0].Time != start || arc[^1].Time != end ||
                    arc.Any(f => Math.Abs(f.Position.DistanceTo(default) - ScreenRadius) > Epsilon) ||
                    arc.SkipLast(1).Any(f => f.Contacts is not [{ RigidGroup: "fingers" }, _, _, _])) continue;
                var key = plan.Chart.Notes[run[^1].NoteId].StartPosition;
                var direction = Math.Sign(PatternAnalyzer.ButtonStep(plan.Chart.Notes[run[^2].NoteId].StartPosition, key));
                if (direction == 0) continue;
                foreach (var moved in RimArcs(arc, key, direction, model))
                {
                    var tracks = TechniqueVerification.Join(plan, ids, hand => hand == lane.Key ? moved : null, model);
                    if (tracks == null || TechniqueVerification.Replace(plan, tracks, run, model, token) is not { } proposal ||
                        TechniqueVerification.LessOverlap(proposal, plan, start - model.PreferredStrikeIntervalSeconds,
                            end + model.PreferredStrikeIntervalSeconds)) continue;
                    plan = proposal;
                    break;
                }
            }
        }
        return plan;

        bool ScreenKey(PlannedStroke stroke) => stroke is { Channel: InputChannel.Touch, Technique: HandTechnique.Rotation } &&
            plan.Chart.Notes[stroke.NoteId].Kind is NoteKind.Tap or NoteKind.Hold;
    }

    private static IEnumerable<HandFrame[]> RimArcs(HandFrame[] arc, int key, int direction, HumanMotionModel model)
    {
        var radius = RimRadius;
        for (var j = 1; j < arc.Length; j++)
        {
            var from = arc[j - 1];
            var to = arc[j];
            var angle = Math.Min(RotationAngle(from.Position, to.Position, 1), RotationAngle(from.Position, to.Position, -1));
            if (angle > Epsilon) radius = Math.Min(radius, (to.Time - from.Time) *
                model.MaxSpeedMillimetersPerSecond / (angle * model.Geometry.JudgementRadiusMillimeters));
        }
        if (radius <= ScreenRadius + Epsilon) yield break;
        // 半径变大后四指张角缩小。以末区的实际触发边界校准整条弧，避免停在 D 区。
        var oldEntry = ScreenEntry(key, direction, ScreenRadius);
        var entry = ScreenEntry(key, direction, radius);
        var offset = Math.Atan2(entry.Y, entry.X) - Math.Atan2(oldEntry.Y, oldEntry.X);
        // 若领头指入区时两臂相撞，再让四指中线送到同一位置，整段仍保持原角速度。
        var reach = arc[0].Contacts.Max(c => c.Offset.DistanceTo(default));
        foreach (var phase in new[] { offset, offset + direction * reach / radius })
        {
            var moved = new HandFrame[arc.Length];
            for (var j = 0; j < arc.Length; j++)
            {
                var p = arc[j].Position;
                var point = SlidePath.Polar(Math.Atan2(p.Y, p.X) + phase, radius);
                moved[j] = new(arc[j].Time, point, j == arc.Length - 1 ? [] : Fingers(point, InputChannel.Touch));
            }
            yield return moved;
        }
    }

    private static double SweepRadius(InputChannel channel, ChartPoint point) =>
        channel == InputChannel.Button ? CabinetGeometry.ButtonRadius : point.DistanceTo(default);

    // 高速双扫可能和前一列共用一条连续弧。保留原分手和时机，将相连的两列一起缩到 A 区。
    private static HandPlan FastPairedSweeps(HandPlan plan, HumanMotionModel model, CancellationToken token)
    {
        var notes = plan.Chart.Notes;
        var beats = plan.Strokes.GroupBy(s => notes[s.NoteId].Time).OrderBy(g => g.Key).ToArray();
        var outerStep = MinimumOuterStep(model);
        for (int i = 0; i < beats.Length; i++)
        {
            var start = i;
            while (i + 1 < beats.Length && beats[i + 1].Key - beats[i].Key < HumanMotionModel.FastSweepIntervalSeconds / 2)
                i++;
            if (i - start < 2) continue;
            var group = beats[start..(i + 1)];
            // 按原谱拍距判断。外键方案即使靠错开早晚窗勉强可达，也优先缩短扫动半径。
            if (group.Zip(group.Skip(1)).Count(p => p.Second.Key - p.First.Key < outerStep &&
                p.First.Count() == 2 && p.Second.Count() == 2 && p.Second.All(s => s.SweepFromNoteId != null)) < 2) continue;
            var moves = group.SelectMany(g => g).ToArray();
            if (moves.Any(s => s.Channel != InputChannel.Button || notes[s.NoteId].Kind is not (NoteKind.Tap or NoteKind.Hold))) continue;
            var ids = moves.Select(s => s.NoteId).ToHashSet();
            if (!TechniqueVerification.SelfContained(plan, ids)) continue;
            var added = new List<PlannedStroke>();
            var paths = new Dictionary<HandSide, List<HandFrame>>();
            foreach (var lane in moves.GroupBy(s => s.Hand))
            {
                var strokes = lane.ToArray();
                var frames = paths[lane.Key] = [];
                for (var k = 0; k < strokes.Length;)
                {
                    var first = k++;
                    while (k < strokes.Length && strokes[k].SweepFromNoteId == strokes[k - 1].NoteId) k++;
                    if (k - first < 3) break;
                    var run = strokes[first..k].Select(s => notes[s.NoteId] with { Time = s.Start }).ToArray();
                    var direction = PatternAnalyzer.ButtonStep(run[0].StartPosition, run[1].StartPosition);
                    if (Math.Abs(direction) != 1 || run.Zip(run.Skip(1)).Any(p =>
                        PatternAnalyzer.ButtonStep(p.First.StartPosition, p.Second.StartPosition) != direction)) break;
                    var arc = ScreenSweep(run, run.Length, direction, lane.Key, added, "screen-rotation")!;
                    // 进入末区后继续送到区心，长条原地保持到原定松手时刻。
                    SettleSweep(arc, added, run[^1], strokes[k - 1].End);
                    frames.AddRange(arc);
                }
            }
            if (paths.Count != 2 || added.Count != moves.Length) continue;
            var tracks = TechniqueVerification.Join(plan, ids, hand => paths[hand], model);
            if (tracks != null) plan = TechniqueVerification.Replace(plan, tracks, added, model, token) ?? plan;
        }
        return plan;
    }

    private static void SettleSweep(List<HandFrame> arc, List<PlannedStroke> added, ChartNote tail, double end)
    {
        var centre = SlidePath.ButtonPosition(tail.StartPosition, ScreenRadius);
        arc[^1] = new(end, centre, []);
        if (end > tail.Time + Pulse)
            arc.Insert(arc.Count - 1, new(tail.Time + Pulse, centre, Fingers(centre, InputChannel.Touch)));
        added[^1] = added[^1] with { End = end };
    }

    private static void SweepArc(Span<HandFrame> frames, ChartPoint from, double start, HandFrame target,
        int direction, InputChannel channel)
    {
        var count = frames.Length;
        var angle = Math.Atan2(from.Y, from.X);
        var sweep = RotationAngle(from, target.Position, direction);
        var radius = SweepRadius(channel, from);
        var targetRadius = SweepRadius(channel, target.Position);
        for (var i = 0; i < count; i++)
        {
            var point = SlidePath.Polar(angle + direction * sweep * i / count,
                radius + (targetRadius - radius) * i / count);
            // 外圈只在经过键心时下压，键缝上仍保持原手型与连续弧线。
            // 以同样的步长处理沿途空键，不能直接跳过它们的输入。
            var step = Math.PI / 4;
            var distance = sweep * i / count;
            var nearest = Math.Round(distance / step) * step;
            frames[i] = new(start + (target.Time - start) * i / count, point, Fingers(point, channel))
            {
                ButtonGlide = channel == InputChannel.Button &&
                    (nearest >= sweep - Epsilon || Math.Abs(distance - nearest) > step / 8)
            };
        }
    }

    // 短扫和主搜索使用同一条键心到键心的弧线。
    internal static HandFrame[] ShortSweep(params ChartNote[] lane)
    {
        var direction = PatternAnalyzer.ButtonStep(lane[0].StartPosition, lane[1].StartPosition);
        var from = SlidePath.ButtonPosition(lane[0].StartPosition, CabinetGeometry.ButtonRadius);
        var frames = new List<HandFrame>();
        for (var i = 1; i < lane.Length; i++)
        {
            var start = lane[i - 1].Time;
            var centre = SlidePath.ButtonPosition(lane[i].StartPosition, CabinetGeometry.ButtonRadius);
            var arc = new HandFrame[Math.Max(2, (int)Math.Ceiling((lane[i].Time - start) * PlaybackSession.LogicHz))];
            SweepArc(arc, from, start, new(lane[i].Time, centre, []), direction, InputChannel.Button);
            frames.AddRange(arc);
            from = centre;
        }
        var last = lane[^1];
        frames.Add(new(last.Time, from, Fingers(from, InputChannel.Button)));
        frames.Add(new(last.Time + Pulse, from, []));
        return frames.ToArray();
    }

    private static ChartPoint ScreenEntry(int key, int direction, double radius)
    {
        var target = SlidePath.ButtonPosition(key);
        var centre = Math.Atan2(target.Y, target.X);
        var area = $"A{key}";
        var low = 0d;
        var high = Math.PI / 4;
        for (var i = 0; i < 24; i++)
        {
            var offset = (low + high) / 2;
            var p = SlidePath.Polar(centre - direction * offset, radius);
            if (Fingers(p, InputChannel.Touch).Any(f => ContactMapper.AreasAt(InputChannel.Touch,
                    new(p.X + f.Offset.X, p.Y + f.Offset.Y), f.Radius).Contains(area))) low = offset;
            else high = offset;
        }
        return SlidePath.Polar(centre - direction * (low - .001), radius);
    }

    private static double MinimumOuterStep(HumanMotionModel model) =>
        CabinetGeometry.ButtonRadius * Math.PI / 4 * model.Geometry.JudgementRadiusMillimeters /
        model.MaxSpeedMillimetersPerSecond;

    private static double OuterStepWithClearance(HumanMotionModel model) =>
        (CabinetGeometry.ButtonFaceRadius * Math.PI / 4 * model.Geometry.JudgementRadiusMillimeters +
         model.HandBodyRadiusMillimeters) / model.MaxSpeedMillimetersPerSecond;

    // 高速双扫若在前几拍就用完了允许的延后量，最后一拍会赶不上。
    // 从末拍按弧长倒推每对外键最晚可达的时刻，另留普通候选独立调整两列。
    private static double?[]? PairedSweepTiming(PatternSegment pattern, HumanMotionModel model)
    {
        var notes = pattern.Demands;
        var shifts = new double?[notes.Count];
        var stepTime = MinimumOuterStep(model);
        var latest = RefinedOffsets.Max();
        var offset = latest;
        shifts[^1] = shifts[^2] = offset;
        for (var i = notes.Count - 4; i >= notes.Count % 2; i -= 2)
        {
            int Steps(int j) => Math.Abs(PatternAnalyzer.ButtonStep(notes[j].Note.StartPosition, notes[j + 2].Note.StartPosition));
            var limit = offset + notes[i + 2].Start - notes[i].Start - Math.Max(Steps(i), Steps(i + 1)) * stepTime;
            offset = Math.Min(latest, limit);
            if (offset < RefinedOffsets.Min() - Epsilon) return null;
            shifts[i] = shifts[i + 1] = offset;
        }
        return shifts.Any(s => s < latest) ? shifts : null;
    }

    // 整圈按实际键帽弧长估算，另留一个手部半径的余量给键缝阻力和起伏。
    // 这项假设只影响是否尝试内屏。保留原外键候选，实际速度、接触、误触另行核验。
    // 在同一长段中按每步速度找加速点，避免开头的慢圈掩盖后段。
    private static IEnumerable<(TechniqueCandidate Choice, Motion?[]? Screen, double?[]? Timing)> RotationChoices(
        PatternSegment pattern, IReadOnlyList<TechniqueCandidate> choices, HumanMotionModel model, IReadOnlyList<State> beam,
        PatternSegment? next)
    {
        foreach (var choice in choices) yield return (choice, null, null);
        var notes = pattern.Demands;
        // 双押一边是上条扫线的终点，另一边已是下一条的起点。两手要能在同一拍各自沿弧移动。
        if (pattern.Kind is PatternKind.ChordSweep or PatternKind.HoldSweep &&
            Math.Abs(notes[1].Start - notes[0].Start) < Epsilon)
        {
            foreach (var choice in choices.Where(c => c.SweepDirections != null))
            {
                var partner = notes[1];
                var hand = choice.Hands[1];
                foreach (var direction in beam.Select(s => hand == HandSide.Left ? s.Left : s.Right)
                    .Where(a => a is { Continues: true, Channel: InputChannel.Button } &&
                        PatternAnalyzer.ButtonStep(a.Note.StartPosition, partner.Note.StartPosition) == a.Direction &&
                        CanContinueSweep(a, partner, a.Direction, partner.Start))
                    .Select(a => a!.Direction).Distinct())
                {
                    var directions = choice.SweepDirections!.ToArray();
                    directions[1] = direction;
                    yield return (choice with { SweepDirections = directions }, null, null);
                }
            }
        }
        if (pattern.Kind == PatternKind.ChordStream && PairedSweepTiming(pattern, model) is { } timing)
            foreach (var choice in choices.Where(c => c.SweepDirections != null))
                yield return (choice, null, timing);
        // 双扫收在一颗长按上，另一列还要同向转圈。提前从内屏起扫，避免到交界处才换面。
        if (pattern.Kind == PatternKind.ChordStream &&
            next is { Kind: PatternKind.Rotation or PatternKind.Stair, Demands.Count: >= 8 } &&
            pattern.Direction == next.Direction && pattern.SecondDirection == next.Direction)
        {
            var (held, last) = notes[^1].Note.Kind == NoteKind.Hold
                ? (notes[^1], notes.Count - 2) : (notes[^2], notes.Count - 1);
            if (held.Note.Kind != NoteKind.Hold || !PassesHold(next, held.Note.StartPosition, held.End) ||
                next.Start - notes[last].Start > HumanMotionModel.FastSweepIntervalSeconds + Epsilon ||
                PatternAnalyzer.ButtonStep(notes[last].Note.StartPosition, next.Demands[0].Note.StartPosition) != next.Direction ||
                InsideRadius(model) is not { } innerRadius) yield break;
            var moving = new Motion?[notes.Count];
            for (var i = last; i >= notes.Count % 2; i -= 2)
            {
                if (notes[i].Note.Kind != NoteKind.Tap) yield break;
                moving[i] = ScreenStep(notes[i], next.Direction, model, innerRadius, entering: i < 2 + notes.Count % 2);
            }
            foreach (var choice in choices.Where(c => c.SweepDirections != null))
                yield return (choice, moving, null);
            yield break;
        }
        if (pattern.Kind is not (PatternKind.Rotation or PatternKind.Stair) || notes.Count < 3) yield break;
        // 每步都略快于外键上限时，固定的几档时移无法给连续四键分摊余量。
        // 让整串的中点落在正拍上，沿键弧按最短可达时间逐步展开。首尾仍须在原有的 Critical Perfect 判定窗内。
        var minimum = MinimumOuterStep(model);
        if (notes.Zip(notes.Skip(1)).All(p => p.Second.Start - p.First.Start < minimum &&
            PatternAnalyzer.ButtonStep(p.First.Note.StartPosition, p.Second.Note.StartPosition) == pattern.Direction))
        {
            var span = (notes.Count - 1) * minimum;
            var begin = (notes[0].Start + notes[^1].Start - span) / 2;
            var offsets = notes.Select((n, i) => (double?)(begin + minimum * i - n.Start)).ToArray();
            if (offsets.All(o => Math.Abs(o!.Value) <= HeadJudgements.TapCriticalWindow - PlaybackSession.LogicStep))
                foreach (var choice in choices.Where(c => c.SweepDirection != 0 && c.Hands.All(h => h == c.Hands[0])))
                    yield return (choice, null, offsets);
        }
        var limit = OuterStepWithClearance(model);
        // 普通连续楼梯也优先平扫。跨空键和紧接长按、滑轨的段落仍按原衔接余量切换。
        var fast = Math.Min(HumanMotionModel.FastSweepIntervalSeconds, model.PreferredStrikeIntervalSeconds / 2);
        var freeArc = notes.All(d => d.Note is { Kind: NoteKind.Tap, IsStar: false }) &&
            notes.Zip(notes.Skip(1)).All(pair =>
                PatternAnalyzer.ButtonStep(pair.First.Note.StartPosition, pair.Second.Note.StartPosition) == pattern.Direction) &&
            (next == null || next.Start - notes[^1].Start > fast ||
                next.Demands.All(d => d.Note is { Kind: NoteKind.Tap, IsStar: false }));
        if (freeArc) limit = Math.Max(limit, fast);
        // 另一手在外键定轴时，从其内侧跨过空缺的扇区，整段同手走同一半径。
        bool AroundHold(Action? held) => held is { Note.Kind: NoteKind.Hold, Channel: InputChannel.Button } &&
            PassesHold(pattern, held.Note.StartPosition, held.End);
        if (notes.Count >= 8 && beam.Any(s => AroundHold(s.Left) || AroundHold(s.Right)) && InsideRadius(model) is { } radius)
        {
            var inside = notes.Select(n => ScreenStep(n, pattern.Direction, model, radius)).ToArray();
            foreach (var hand in new[] { HandSide.Left, HandSide.Right })
                yield return (new("inside-hold", Enumerable.Repeat<HandSide?>(hand, notes.Count).ToArray(),
                    pattern.Direction), inside, null);
        }
        var screen = new Motion?[notes.Count];
        for (var first = 0; first < notes.Count;)
        {
            var end = first + 1;
            while (end < notes.Count)
            {
                // 同向扫动可途经一颗空键。按实际跨过的扇区数估算速度，经过中间区的接触仍逐帧判定。
                var steps = PatternAnalyzer.ButtonStep(notes[end - 1].Note.StartPosition,
                    notes[end].Note.StartPosition) * pattern.Direction;
                if (steps is not (1 or 2) || notes[end].Start - notes[end - 1].Start > steps * limit + Epsilon) break;
                end++;
            }
            var outside = (end - first - 1) * CabinetGeometry.ButtonRadius * Math.PI / 4 *
                model.Geometry.JudgementRadiusMillimeters;
            if (end - first >= 8 || end - first >= 3 &&
                (freeArc || outside > (notes[end - 1].Start - notes[first].Start + 2 * HeadJudgements.TapCriticalWindow) *
                model.MaxSpeedMillimetersPerSecond))
                for (var i = first; i < end; i++)
                    screen[i] = ScreenStep(notes[i], pattern.Direction, model);
            first = end;
        }
        if (screen.All(m => m is null)) yield break;

        // 慢圈按半圈接力，入屏时可交给空手，也可以原手抬起再落。保留原候选给进退受限的段落。
        foreach (var hand in new[] { HandSide.Left, HandSide.Right })
            foreach (var swap in screen.All(m => m is not null) ? new[] { false } : [false, true])
            {
                var hands = notes.Select((d, i) => (HandSide?)(screen[i] is not null ? hand :
                    (d.Note.StartPosition <= 4) != swap ? HandSide.Right : HandSide.Left)).ToArray();
                yield return (new(swap ? "relay-crossed" : "relay", hands, pattern.Direction), screen, null);
            }
    }

    private static bool PassesHold(PatternSegment pattern, int key, double end) =>
        end > pattern.Start && pattern.Demands.Zip(pattern.Demands.Skip(1)).Any(pair =>
            pair.First.Start < end &&
            PatternAnalyzer.ButtonStep(pair.First.Note.StartPosition, key) == pattern.Direction &&
            PatternAnalyzer.ButtonStep(key, pair.Second.Note.StartPosition) == pattern.Direction);

    private static double? InsideRadius(HumanMotionModel model)
    {
        var radius = Math.Min(ScreenRadius, CabinetGeometry.ButtonRadius -
            2 * model.HandBodyRadiusMillimeters / model.Geometry.JudgementRadiusMillimeters);
        return radius > 0 && Enumerable.Range(1, 8).All(i => ContactMapper.AreasAt(InputChannel.Touch,
            SlidePath.ButtonPosition(i, radius), 0).Contains($"A{i}")) ? radius : null;
    }

    private static Motion ScreenStep(GameplayDemand demand, int direction, HumanMotionModel model,
        double? radius = null, bool entering = false)
    {
        // 双扫首拍从扇区中线入屏，避免提前压到另一列稍后才会扫到的邻区。
        var p = entering ? SlidePath.ButtonPosition(demand.Note.StartPosition, radius ?? ScreenRadius)
            : ScreenEntry(demand.Note.StartPosition, direction, radius ?? ScreenRadius);
        var t = demand.Start;
        return Prepare([new(t, p, Fingers(p, InputChannel.Touch)), new(t + Pulse, p, [])], model)
            with { Technique = "screen-rotation" };
    }

    // 入屏前决定整个动作的相位。每颗键独立改时会产生瞬时急停与再加速。
    private static List<double> InheritRotationShift(List<double> offsets, State state, HandSide hand)
    {
        offsets.Clear();
        if ((hand == HandSide.Left ? state.Left : state.Right) is { Channel: InputChannel.Touch } before)
            offsets.Add(before.Start - before.Note.Time);
        return offsets;
    }
}
