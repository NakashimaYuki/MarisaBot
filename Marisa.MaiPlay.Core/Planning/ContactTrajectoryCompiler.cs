using PointFrame = MaiPlay.Core.ContactPoint;

namespace MaiPlay.Core;

internal sealed record ContactPoint(double Time, ChartPoint Position, ChartPoint? ContactAxis = null);
internal enum ContactProfile { Palm, Fingertips }
internal sealed record ContactMotion(ChartNote Note, InputChannel Channel, ContactPoint[] Points,
    ContactProfile Profile = ContactProfile.Palm, ContactPoint[]? FullPath = null);

internal static class ContactTrajectoryCompiler
{
    internal const double Pulse = .025;
    // 以掌面圆近似整掌接触，默认机台比例下直径约 89.4 mm。
    internal const double PalmRadius = .19;
    // 横放手掌用三个等半径圆近似，长约 178.8 mm、宽约 89.4 mm；两手内端相接。
    private const double WifiPalmHalfAxis = .19;
    internal const double PalmHalfLength = PalmRadius + WifiPalmHalfAxis;
    internal static IEnumerable<ContactMotion> CreateMotions(Chart chart, CancellationToken token,
        IReadOnlySet<int>? fingertipNotes = null, IReadOnlySet<int>? fullSlideNotes = null)
    {
        foreach (var note in chart.Notes)
        {
            token.ThrowIfCancellationRequested();
            var profile = note.Kind is NoteKind.Tap or NoteKind.Hold || fingertipNotes?.Contains(note.Id) == true
                ? ContactProfile.Fingertips : ContactProfile.Palm;
            if (note.Kind != NoteKind.Slide)
            {
                var channel = note.Kind is NoteKind.Tap or NoteKind.Hold ? InputChannel.Button : InputChannel.Touch;
                var p = channel == InputChannel.Button ? SlidePath.ButtonPosition(note.StartPosition, CabinetGeometry.ButtonRadius) : TouchCentre(note.TouchArea);
                var end = note.Kind is NoteKind.Hold or NoteKind.TouchHold
                    ? Math.Max(note.Time + Pulse, note.EndTime - Math.Min(.04, note.Duration * .1)) : note.Time + Pulse;
                yield return new(note, channel, [new(note.Time, p), new(end, p)], profile);
                continue;
            }
            if (note.SlidePath!.IsWifi)
            {
                foreach (var points in WifiPoints(note, profile))
                    yield return new(note, InputChannel.Touch, points, profile);
            }
            else
            {
                var points = SlidePoints(note, note.Duration);
                if (fullSlideNotes?.Contains(note.Id) == true)
                {
                    // 连续划动保留名义轨道的头尾，由整段候选核验衔接和判定。
                    yield return new(note, InputChannel.Touch, points, profile);
                    continue;
                }
                points = CalibrateSlidePoints(chart, note, points, profile, out _, out var fullPath);
                yield return new(note, InputChannel.Touch, points, profile, fullPath);
            }
        }
    }

    internal static ContactMotion? CreateInsetSlideMotion(Chart chart, ChartNote note, ContactProfile profile,
        double radialScale = .73) => CreateBentSlideMotion(chart, note, profile, default, radialScale);

    internal static ContactMotion? CreateBentSlideMotion(Chart chart, ChartNote note, ContactProfile profile,
        ChartPoint bend, double radialScale = 1)
    {
        if (note.Kind != NoteKind.Slide || note.SlidePath!.IsWifi) return null;
        if (!double.IsFinite(radialScale) || radialScale <= 0)
            throw new ArgumentOutOfRangeException(nameof(radialScale));
        if (!double.IsFinite(bend.X) || !double.IsFinite(bend.Y))
            throw new ArgumentOutOfRangeException(nameof(bend));
        // 靠内划动给外键长按留出手部空间；接触面不随轨道缩放。
        var nominal = SlidePoints(note, note.Duration);
        var points = nominal.Select((point, i) =>
        {
            // 绕行从入口平滑展开，到名义尾点收回，仍须经过原判定区队列。
            var offset = Math.Sin(Math.PI * i / (nominal.Length - 1));
            return point with { Position = new(point.Position.X * radialScale + bend.X * offset,
                point.Position.Y * radialScale + bend.Y * offset) };
        }).ToArray();
        points = CalibrateSlidePoints(chart, note, points, profile, out var result, out var fullPath);
        return result.Grade == AchievementGrade.Perfect ? new(note, InputChannel.Touch, points, profile, fullPath) : null;
    }

    private static PointFrame[] CalibrateSlidePoints(Chart chart, ChartNote note, PointFrame[] points,
        ContactProfile profile, out PlaybackEvent result, out PointFrame[]? fullPath)
    {
        // 先算判定所需的最短占手时间，分手确定后按下一落点和另一手的余量完成整条轨道。
        fullPath = null;
        result = JudgeSlide(chart, note, points, profile);
        if (result.Grade != AchievementGrade.Perfect && result.DifferenceSeconds is { } difference && result.Time > note.SlideStartTime)
        {
            // 宽接触面可能让慢速轨道过早进入末区，保持起点时刻并调整滑动速度。
            var scale = (result.Time - note.SlideStartTime - difference) / (result.Time - note.SlideStartTime);
            var adjusted = points.Select(p => p with { Time = note.SlideStartTime + (p.Time - note.SlideStartTime) * scale }).ToArray();
            if (scale > 0 && JudgeSlide(chart, note, adjusted, profile) is { Grade: AchievementGrade.Perfect } corrected)
            {
                points = adjusted;
                result = corrected;
            }
        }
        if (result.Grade == AchievementGrade.Perfect && result.Time < points[^1].Time)
        {
            fullPath = points;
            var end = result.Time;
            var after = Array.FindIndex(points, p => p.Time >= end);
            var before = Math.Max(0, after - 1);
            var position = after == before ? points[after].Position : ChartPoint.Lerp(points[before].Position, points[after].Position,
                (end - points[before].Time) / (points[after].Time - points[before].Time));
            // 合并浮点误差内的末点，避免整体平移后两个时间戳重合。
            points = points.Where(p => end - p.Time > 1e-8).Append(new PointFrame(end, position)).ToArray();
        }
        return points;
    }

    private static IEnumerable<PointFrame[]> WifiPoints(ChartNote note, ContactProfile profile)
    {
        var start = Math.Max(note.Time + .05, note.SlideStartTime - .12);
        var end = note.EndTime + .025;
        if (profile == ContactProfile.Fingertips)
        {
            // 仅在防蹭反馈选中缩手后使用分路窄接触；默认横掌保持双手同步直线下滑。
            foreach (var areas in new SensorArea[][]
            {
                [SensorArea.A1, SensorArea.B1, SensorArea.B2, SensorArea.C, SensorArea.B3, SensorArea.B5, SensorArea.A4],
                [SensorArea.A1, SensorArea.B8, SensorArea.B7, SensorArea.A6]
            })
                yield return areas.Select((area, i) => new PointFrame(start + (end - start) * i / (areas.Length - 1),
                    TouchCentre(SlideJudgements.Transform(area, note.StartPosition, false).ToString())))
                    .Append(new PointFrame(end + PlaybackSession.LogicStep, TouchCentre(
                        SlideJudgements.Transform(areas[^1], note.StartPosition, false).ToString()))).ToArray();
            yield break;
        }
        var down = SlidePath.ButtonPosition(note.EndPosition);
        var axis = new ChartPoint(down.Y, -down.X);
        foreach (var side in new[] { -1, 1 }) yield return WifiPalm(down, axis, side, start, end, .35);
    }

    internal static PointFrame[] WifiPalm(ChartPoint down, ChartPoint axis, int side, double start, double end, double reach)
    {
        ChartPoint At(double radial) => new(down.X * radial + axis.X * side * PalmHalfLength,
            down.Y * radial + axis.Y * side * PalmHalfLength);
        // 掌面前缘覆盖中路 B 区和两侧末区，手心沿同一轴移动，横向间距与朝向不变。
        return [new(start, At(-.8), axis), new(end, At(reach), axis),
            new(end + PlaybackSession.LogicStep, At(reach), axis)];
    }

    private static PlaybackEvent JudgeSlide(Chart chart, ChartNote note, PointFrame[] points, ContactProfile profile)
    {
        var track = new HandTrack(HandSide.Left, ContactFrames(points, InputChannel.Touch, 0, profile));
        var replay = new HandReplay([track]);
        var single = chart with { Notes = [note with { Id = 0 }], Duration = note.EndTime + .7 };
        var session = new PlaybackSession(single, PlayMode.Algorithm, replay.Events);
        return session.Advance(note.EndTime + .7).Single(e => e.IsFinal);
    }

    internal static PointFrame[] SlidePoints(ChartNote note, double duration)
    {
        var count = Math.Max(2, (int)Math.Ceiling(duration * PlaybackSession.LogicHz));
        return Enumerable.Range(0, count + 1).Select(i =>
            new PointFrame(note.SlideStartTime + duration * i / count, note.SlidePath!.PointAt((double)i / count))).ToArray();
    }

    internal static ChartPoint TouchCentre(string area)
    {
        var points = ContactMapper.SensorPolygons.Where(p => p.Area.ToString() == area).SelectMany(p => p.Points).ToArray();
        return new(points.Average(p => p.X), points.Average(p => p.Y));
    }

    // 双掌沿屏幕下拉时，随手位从各自肘侧向内斜伸。触点和模型共用长轴。
    internal static PointFrame SweepPalm(double time, ChartPoint position, HandSide hand)
    {
        var side = hand == HandSide.Left ? -1 : 1;
        var angle = Math.Atan2(.72 * (position.X - side * 1.2), 1 - .4 * position.Y);
        return new(time, position, new(Math.Sin(angle), -Math.Cos(angle)));
    }

    internal static HandFrame[] ContactFrames(PointFrame[] points, InputChannel channel, double shift,
        ContactProfile profile = ContactProfile.Palm, bool releaseAtEnd = true)
    {
        var frames = new HandFrame[points.Length];
        ChartPoint? fingerAxis = null;
        for (var i = 0; i < points.Length; i++)
        {
            var point = points[i];
            var axis = point.ContactAxis;
            if (channel == InputChannel.Button || profile == ContactProfile.Fingertips)
            {
                var next = axis ?? FingerAxis(point.Position);
                if (fingerAxis is { } previous)
                {
                    // 圆心附近径向不稳定；沿同一条轴穿过圆心时保留手指身份。
                    if (axis is null && point.Position.DistanceTo(new(0, 0)) < .1) next = previous;
                    else if (previous.X * next.X + previous.Y * next.Y < 0) next = new(-next.X, -next.Y);
                }
                fingerAxis = next;
                axis = next;
            }
            frames[i] = new(point.Time + shift, point.Position,
                releaseAtEnd && i == points.Length - 1 ? [] : Contacts(point.Position, channel, profile, axis));
        }
        return frames;
    }

    internal static HandContact[] Contacts(ChartPoint position, InputChannel channel, ContactProfile profile,
        ChartPoint? axis = null) =>
        channel == InputChannel.Touch && profile == ContactProfile.Palm
            ? axis is { } direction
                ? [new("palm", channel, new(0, 0), PalmRadius) { RigidGroup = "palm" },
                    new("palm1", channel, new(-direction.X * WifiPalmHalfAxis, -direction.Y * WifiPalmHalfAxis), PalmRadius) { RigidGroup = "palm" },
                    new("palm2", channel, new(direction.X * WifiPalmHalfAxis, direction.Y * WifiPalmHalfAxis), PalmRadius) { RigidGroup = "palm" }]
                : [new("palm", channel, new(0, 0), PalmRadius)]
            : Fingers(position, channel, axis);

    internal static HandContact[] Fingers(ChartPoint position, InputChannel channel, ChartPoint? axis = null)
    {
        var direction = axis ?? FingerAxis(position);
        HandContact At(string id, double d) =>
            new(id, channel, new(d * direction.X, d * direction.Y), .035) { RigidGroup = "fingers" };
        return [At("finger1", -.075), At("finger2", -.025), At("finger3", .025), At("finger4", .075)];
    }

    // 从原判定表中选落点。只允许略过标明可跳的区，最后一区始终保留，候选仍过实际判定器。
    internal static IEnumerable<HandFrame[]> SkipAreaFrames(ChartNote slide)
    {
        var path = slide.SlidePath!;
        if (path.IsWifi || path.Segments.Count != 1) yield break;
        var segment = path.Segments[0];
        var (template, mirror) = SlidePath.GetTemplate(segment);
        var queue = SlideJudgeTables.Get(template).Queues.Single();
        if (queue.Length < 2) yield break;
        foreach (var skipFirst in queue[0].Skippable ? new[] { true, false } : [false])
        {
            var points = new List<ContactPoint>();
            var skipped = false;
            for (var i = 0; i < queue.Length; i++)
            {
                if ((i > 0 || skipFirst) && i + 1 < queue.Length && queue[i].Skippable)
                {
                    i++;
                    skipped = true;
                }
                var t = (double)i / (queue.Length - 1);
                var nominal = path.PointAt(t);
                var position = queue[i].Areas.Select(area => TouchCentre(
                    SlideJudgements.Transform(area, segment.Start, mirror).ToString())).MinBy(p => p.DistanceTo(nominal));
                points.Add(new(slide.SlideStartTime + t * slide.Duration, position));
            }
            if (!skipped) continue;
            points.Add(points[^1] with { Time = slide.EndTime + PlaybackSession.LogicStep });
            yield return ContactFrames(points.ToArray(), InputChannel.Touch, 0);
        }
    }

    // 一次压掌只记一条手位轨迹。内屏用既有掌面，内外分触使用两个实际落指点。
    internal static IEnumerable<(string Name, InputChannel Channel, HandFrame[] Frames)> SharedStrikes(
        ChartNote first, ChartNote second)
    {
        if (first.Kind != NoteKind.Tap || second.Kind is not (NoteKind.Tap or NoteKind.Touch)) yield break;
        var a = first.StartPosition;
        var b = second.Kind == NoteKind.Tap ? second.StartPosition :
            second.TouchArea is ['A', >= '1' and <= '8'] ? second.TouchArea[1] - '0' : 0;
        if (b == 0 || Math.Abs(PatternAnalyzer.ButtonStep(a, b)) > 1) yield break;
        var adjacent = a != b;
        if (!adjacent && second.Kind == NoteKind.Tap) yield break;
        HandFrame[] Strike(ChartPoint p, HandContact[] contacts) =>
            [new(first.Time, p, contacts), new(first.Time + Pulse, p, [])];

        var pa = SlidePath.ButtonPosition(a);
        var pb = SlidePath.ButtonPosition(b);
        if (adjacent && second.Kind == NoteKind.Tap)
        {
            var palm = ChartPoint.Lerp(pa, pb, .5);
            var areas = ContactMapper.AreasAt(InputChannel.Touch, palm, PalmRadius);
            if (areas.Contains("A" + a) && areas.Contains("A" + b))
                yield return ("inner-chord", InputChannel.Touch, Strike(palm, Contacts(palm, InputChannel.Touch, ContactProfile.Palm)));
        }
        // 在相邻键缝两侧各取半个扇区的中心，同时检查投影到键帽后的实际跨度。
        foreach (var (outer, inner) in second.Kind == NoteKind.Tap ? new[] { (a, b), (b, a) } : [(a, b)])
        {
            var radial = SlidePath.ButtonPosition(outer);
            var angle = Math.Atan2(radial.Y, radial.X);
            var turn = PatternAnalyzer.ButtonStep(outer, inner) * Math.PI / 16;
            var button = SlidePath.Polar(angle + turn, CabinetGeometry.ButtonRadius);
            var sensor = SlidePath.Polar(angle + 3 * turn, 1 - PalmRadius / 2);
            const double tip = .035;
            if (CabinetGeometry.ButtonFace(button).DistanceTo(sensor) + 2 * tip > 2 * (PalmRadius + WifiPalmHalfAxis) ||
                !ContactMapper.AreasAt(InputChannel.Button, button, tip).Contains(outer.ToString()) ||
                !ContactMapper.AreasAt(InputChannel.Touch, sensor, tip).Contains("A" + inner)) continue;
            var centre = ChartPoint.Lerp(button, sensor, .5);
            yield return ("pinch", outer == a ? InputChannel.Button : InputChannel.Touch, Strike(centre,
                [new("outer", InputChannel.Button, new(button.X - centre.X, button.Y - centre.Y), tip),
                 new("inner", InputChannel.Touch, new(sensor.X - centre.X, sensor.Y - centre.Y), tip)]));
        }
    }

    private static ChartPoint FingerAxis(ChartPoint position)
    {
        var angle = Math.Atan2(position.Y, position.X) + Math.PI / 2;
        return new(Math.Cos(angle), Math.Sin(angle));
    }
}
