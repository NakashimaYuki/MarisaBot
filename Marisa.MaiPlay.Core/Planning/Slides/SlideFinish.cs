using static MaiPlay.Core.ContactTrajectoryCompiler;

namespace MaiPlay.Core;

/// <summary>按实际换位行程安排起滑，判定后沿原轨道送手到尾端。</summary>
internal static class SlideFinish
{
    private const double Epsilon = 1e-8;
    private sealed record Change(PlannedStroke Stroke, double From, double Until, HandFrame[] Frames)
    {
        public PlannedStroke? Lead { get; init; }
        public double? Departure { get; init; }
        public double? OriginalHit { get; init; }
        public bool CheckCrossing { get; init; }
        public bool CheckClearance { get; init; }
    }

    internal static HandPlan Improve(HandPlan plan, HumanMotionModel model, CancellationToken token)
    {
        var failed = plan.Errors.Select(e => e.Note.Id).ToHashSet();
        var extensions = new List<Change>();
        foreach (var track in plan.Tracks)
        {
            var strokes = plan.Strokes.Where(s => s.Hand == track.Hand).ToArray();
            var index = 0;
            for (var i = 0; i < strokes.Length; i++)
            {
                var s = strokes[i];
                if (s.FullPath == null || failed.Contains(s.NoteId)) continue;
                token.ThrowIfCancellationRequested();
                while (index < track.Frames.Count && track.Frames[index].Time < s.Start) index++;
                var next = i + 1 < strokes.Length ? strokes[i + 1] : null;
                if (Extend(track.Frames, index, s, next, model) is { } extension) extensions.Add(extension);
            }
        }

        // 大多数尾段可一次通过。撞尾、抢判或两手相碰时按时间分开验证，保留不受影响的收尾。
        extensions.Sort((a, b) => a.Stroke.Start.CompareTo(b.Stroke.Start));
        if (extensions.Count == 0) return plan;
        return Apply(plan, extensions.Select(e => new[] { e }).ToList(), model, token);
    }

    // 分工与补尾已确定后，逐条收掉普通滑轨入口处多余的等待，同拍双星必须一起验证。
    internal static HandPlan AlignStarts(HandPlan plan, HumanMotionModel model, CancellationToken token)
    {
        var notes = plan.Chart.Notes;
        var linked = plan.Diagnostics!.SlideConnections.SelectMany(c => new[] { c.PreviousId, c.NextId }).ToHashSet();
        foreach (var c in plan.Diagnostics.CoveredDemands) linked.UnionWith(c.ActionDemandIds);
        var slides = notes.Where(n => n.Kind == NoteKind.Slide).GroupBy(n => Math.Round(n.SlideStartTime, 7));
        var actions = plan.Strokes.Where(s => s.Technique == HandTechnique.Slide).ToLookup(s => s.NoteId);
        var changes = new Dictionary<PlannedStroke, Change>();
        foreach (var track in plan.Tracks)
        {
            var frames = track.Frames;
            var strokes = plan.Strokes.Where(s => s.Hand == track.Hand).ToArray();
            var first = 0;
            for (var i = 1; i < strokes.Length; i++)
            {
                var s = strokes[i];
                if (s is not { Technique: HandTechnique.Slide, Method: "free" or "paired-slide" } ||
                    linked.Contains(s.NoteId)) continue;
                var note = notes[s.NoteId];
                if (s.Start - note.SlideStartTime < PlaybackSession.LogicStep ||
                    !note.SlidePath!.IsWifi && actions[s.NoteId].Count() != 1) continue;
                var previous = strokes[i - 1];
                while (first < frames.Count && frames[first].Time < previous.End) first++;
                if (first >= frames.Count || frames[first].Time != previous.End || frames[first].Contacts.Count != 0) continue;
                var hit = first + 1;
                while (hit < frames.Count && frames[hit].Contacts.Count == 0 && frames[hit].Position == frames[first].Position) hit++;
                if (hit >= frames.Count || frames[hit].Time != s.Start) continue;
                var last = hit + 1;
                while (last < frames.Count && frames[last].Contacts.Count != 0) last++;
                if (last >= frames.Count || frames[last].Time != s.End) continue;
                var from = frames[first].Position;
                var to = frames[hit].Position;
                var travel = previous.Channel == InputChannel.Button ? model.ButtonTransferTime(from, to)
                    : 1.5 * model.Geometry.DistanceMillimeters(from, to) / model.MaxSpeedMillimetersPerSecond;
                var flight = Math.Max(PlaybackSession.LogicStep, travel);
                var release = previous.End;
                var down = previous.Start;
                if (previous is { Technique: HandTechnique.Strike, Channel: InputChannel.Button, SweepFromNoteId: null } &&
                    notes[previous.NoteId] is { Kind: NoteKind.Tap } tap && tap.StartPosition == note.StartPosition &&
                    Math.Abs(tap.Time - note.SlideStartTime) < Epsilon && first > 0 && frames[first - 1].Time == previous.Start &&
                    !linked.Contains(previous.NoteId))
                {
                    // 同位复打只需一次明确边沿。上一拍已松开时，尽量在正拍击键，随后立即换面。
                    if (first == 1 || frames[first - 2].Time < tap.Time - PlaybackSession.LogicStep)
                        down = Math.Min(previous.Start, tap.Time);
                    release = Math.Min(release, down + Pulse / 2);
                }
                var start = Math.Max(note.SlideStartTime, release + flight);
                if (s.Start - start < PlaybackSession.LogicStep) continue;
                var shorter = release < previous.End;
                var lead = shorter ? previous with { Start = down, End = release } : null;
                var until = last + 1 < frames.Count ? frames[last + 1].Time : double.PositiveInfinity;
                var path = frames.Skip(hit).Take(last - hit + 1);
                changes.Add(s, new(s with { Start = start, FullPath = null }, frames[shorter ? first - 1 : first + 1].Time,
                    until, shorter ? [frames[first - 1] with { Time = down }, frames[first] with { Time = release }, .. path] : [.. path])
                {
                    Lead = lead, Departure = release
                });
            }
        }
        var batches = new List<Change[]>();
        foreach (var group in slides.OrderBy(g => g.Key))
        {
            // 一颗 Wi-Fi 有两只手的接触。按动作分组，任一手没空都保留原来的同步时刻。
            var row = group.SelectMany(n => actions[n.Id]).ToArray();
            if (row.Length is < 1 or > 2 || row.Length == 2 && row[0].Hand == row[1].Hand ||
                group.Any(n => !actions[n.Id].Any()) || row.Any(s => !changes.ContainsKey(s))) continue;
            var ready = row.Max(s => changes[s].Stroke.Start);
            if (row.Any(s => s.Start - ready < PlaybackSession.LogicStep)) continue;
            batches.Add(row.Select(s =>
            {
                var entry = changes[s];
                // 入口提前，短轨尽量放慢到原谱时长。预判后收手的轨道不向后侵占下一拍。
                var end = Math.Clamp(notes[s.NoteId].EndTime, ready + (s.End - s.Start), s.End);
                var scale = (end - ready) / (s.End - s.Start);
                var frames = entry.Frames.Select(f => f.Time < s.Start ? f : f with
                {
                    Time = f.Time == s.End ? end : ready + (f.Time - s.Start) * scale
                }).ToArray();
                return entry with { Stroke = entry.Stroke with { Start = ready, End = end }, Frames = frames };
            }).ToArray());
        }
        var aligned = Apply(plan, batches, model, token);
        return FinishStrikes(aligned, model, token);
    }

    // 换面复打和双指接触都可能推迟入尾区。按最终判定偏差倒推速度，
    // 目标提前一帧，最多省下八分之一的划动时间。保留起滑、路径和判定后的送手。
    internal static HandPlan AdvanceSlides(HandPlan plan, HumanMotionModel model, CancellationToken token, bool catchUp = false)
    {
        var linked = plan.Diagnostics!.SlideConnections.SelectMany(c => new[] { c.PreviousId, c.NextId }).ToHashSet();
        foreach (var c in plan.Diagnostics.CoveredDemands) linked.UnionWith(c.ActionDemandIds);
        var strokes = plan.Strokes.ToLookup(s => s.NoteId);
        var results = plan.Results.ToDictionary(r => r.Note.Id);
        var batches = new List<Change[]>();
        foreach (var group in plan.Chart.Notes.Where(n => n.Kind == NoteKind.Slide)
                     .GroupBy(n => Math.Round(n.SlideStartTime, 7)))
        {
            var slides = group.ToArray();
            if (slides.Length > 2 || slides.Any(n => linked.Contains(n.Id) || n.SlidePath!.IsWifi ||
                strokes[n.Id].Count() != 1)) continue;
            var row = slides.Select(n => strokes[n.Id].Single()).ToArray();
            if (row.Any(s => s.Technique != HandTechnique.Slide ||
                s.Method is not ("free" or "two-finger-slide" or "paired-slide"))) continue;
            // 同拍双星使用相同的速度倍率，不把原先同步的手拆开。
            var fraction = 1d / 8;
            foreach (var s in row)
            {
                var hit = results[s.NoteId];
                if (hit is not { Grade: AchievementGrade.Perfect, DifferenceSeconds: { } late } ||
                    hit.Time <= s.Start || hit.Time > s.End + PlaybackSession.LogicStep)
                {
                    fraction = 0;
                    break;
                }
                fraction = Math.Min(fraction, (late + 1d / 60) / (hit.Time - s.Start));
            }
            if (catchUp)
            {
                if (fraction > 0 && row.All(s => results[s.NoteId].DifferenceSeconds > PlaybackSession.LogicStep) &&
                    CatchUp(plan, row, results, linked, model) is { } adjusted) batches.Add(adjusted);
                continue;
            }
            if (row.Any(s => (s.End - s.Start) * fraction < PlaybackSession.LogicStep)) continue;
            var changes = new List<Change>();
            foreach (var s in row)
            {
                var frames = plan.Replay.TrackFor(s.Hand)!.Frames;
                var first = HandReplay.FrameIndexAt(frames, s.Start);
                var last = HandReplay.FrameIndexAt(frames, s.End);
                if (first < 0 || last <= first || frames[first].Time != s.Start ||
                    frames[last].Time != s.End || frames[last].Contacts.Count != 0) break;
                var path = new HandFrame[last - first + 1];
                for (var i = first; i <= last; i++)
                {
                    var f = frames[i];
                    path[i - first] = f with { Time = f.Time - (f.Time - s.Start) * fraction };
                }
                if (Enumerable.Range(1, path.Length - 1).Any(i =>
                    model.Geometry.DistanceMillimeters(path[i - 1].Position, path[i].Position) >
                    (path[i].Time - path[i - 1].Time) * model.MaxSpeedMillimetersPerSecond)) break;
                var until = last + 1 < frames.Count ? frames[last + 1].Time : double.PositiveInfinity;
                // 提前离屏也会影响前后几拍的转身和抬腕。
                changes.Add(new(s with { End = path[^1].Time, FullPath = null }, s.Start, until, path)
                    { OriginalHit = results[s.NoteId].Time });
            }
            if (changes.Count == row.Length) batches.Add(changes.ToArray());
        }
        return Apply(plan, batches, model, token);
    }

    private sealed record Entry(PlannedStroke Stroke, IReadOnlyList<HandFrame> Frames, int First, int Last,
        int From, PlannedStroke? Lead, List<HandFrame> Approach, double Ready, double[] Minimum);

    // 完整回放仍偏晚时，优先收掉复打后的等待。按每段行程扣除不可压缩的时间，
    // 剩余余量至少保留一半给加减速。两手用相同的提前量和时长比例。
    private static Change[]? CatchUp(HandPlan plan, PlannedStroke[] row, Dictionary<int, PlaybackEvent> results,
        HashSet<int> linked, HumanMotionModel model)
    {
        var entries = new List<Entry>();
        foreach (var s in row)
        {
            var frames = plan.Replay.TrackFor(s.Hand)!.Frames;
            var first = HandReplay.FrameIndexAt(frames, s.Start);
            var last = HandReplay.FrameIndexAt(frames, s.End);
            if (first < 0 || last <= first || frames[first].Time != s.Start ||
                frames[last].Time != s.End || frames[last].Contacts.Count != 0) return null;
            var minimum = new double[last - first + 1];
            for (var i = first + 1; i <= last; i++)
                minimum[i - first] = minimum[i - first - 1] +
                    model.Geometry.DistanceMillimeters(frames[i - 1].Position, frames[i].Position) /
                    model.MaxSpeedMillimetersPerSecond;
            var entry = new Entry(s, frames, first, last, first, null, [], s.Start, minimum);
            entries.Add(Restrike(plan, entry, linked, model));
        }
        var advance = entries.Min(e => e.Stroke.Start - e.Ready);
        var fraction = entries.Min(e =>
        {
            var duration = e.Stroke.End - e.Stroke.Start;
            var lag = results[e.Stroke.NoteId].DifferenceSeconds!.Value - advance;
            if (lag <= 1d / 60) return 0;
            return Math.Min(.25, Math.Min(lag + 1d / 60, (duration - e.Minimum[^1]) / 2) / duration);
        });
        var changes = new List<Change>();
        foreach (var (s, frames, first, last, from, lead, path, _, minimum) in entries)
        {
            var duration = s.End - s.Start;
            if (advance + duration * fraction < PlaybackSession.LogicStep) return null;
            var ratio = fraction > 0 ? duration * fraction / (duration - minimum[^1]) : 0;
            var start = s.Start - advance;
            var slide = new HandFrame[minimum.Length];
            for (var i = first; i <= last; i++)
            {
                var elapsed = frames[i].Time - s.Start;
                slide[i - first] = frames[i] with { Time = start + elapsed - (elapsed - minimum[i - first]) * ratio };
            }
            if (advance == 0) path.Clear();
            else path.AddRange(HandPreparation.Flight(s.Hand, path[^2], path[^1], slide, 0, model));
            path.AddRange(slide);
            var until = last + 1 < frames.Count ? frames[last + 1].Time : double.PositiveInfinity;
            var replaceAt = frames[advance == 0 ? first : from].Time;
            changes.Add(new(s with { Start = start, End = slide[^1].Time, FullPath = null }, replaceAt, until, path.ToArray())
            {
                Lead = advance == 0 ? null : lead, Departure = Math.Min(replaceAt, path[0].Time),
                OriginalHit = results[s.NoteId].Time, CheckCrossing = true
            });
        }
        return changes.ToArray();
    }

    private static Entry Restrike(HandPlan plan, Entry entry, HashSet<int> linked, HumanMotionModel model)
    {
        var s = entry.Stroke;
        var note = plan.Chart.Notes[s.NoteId];
        var previous = plan.Strokes.LastOrDefault(p => p.Hand == s.Hand && p.End <= s.Start);
        if (previous is not { Technique: HandTechnique.Strike, Channel: InputChannel.Button, SweepFromNoteId: null } ||
            plan.Chart.Notes[previous.NoteId] is not { Kind: NoteKind.Tap } tap || tap.StartPosition != note.StartPosition ||
            Math.Abs(tap.Time - note.SlideStartTime) > Epsilon || linked.Contains(previous.NoteId)) return entry;
        var frames = entry.Frames;
        var key = HandReplay.FrameIndexAt(frames, previous.Start);
        if (key < 0 || key + 1 >= entry.First || frames[key].Time != previous.Start ||
            frames[key + 1].Time != previous.End || frames[key + 1].Position != frames[key].Position) return entry;
        var ready = tap.Time + model.ButtonTransferTime(frames[key].Position, frames[entry.First].Position);
        if (ready + PlaybackSession.LogicStep > s.Start) return entry;
        var down = tap.Time - Pulse / 2;
        var release = key - 1;
        while (release > 0 && frames[release - 1].Contacts.Count == 0) release--;
        var approach = new List<HandFrame>();
        if (release >= 0)
        {
            // 保留上一拍的离屏曲线，前移落键时刻时不能把回程压到超速。
            var origin = frames[release].Time;
            if (origin + PlaybackSession.LogicStep >= down) return entry;
            var scale = (down - origin) / (previous.Start - origin);
            for (var i = release + 1; i <= key; i++)
            {
                if (model.Geometry.DistanceMillimeters(frames[i - 1].Position, frames[i].Position) >
                    (frames[i].Time - frames[i - 1].Time) * scale * model.MaxSpeedMillimetersPerSecond) return entry;
                if (i < key) approach.Add(frames[i] with { Time = origin + (frames[i].Time - origin) * scale });
            }
        }
        approach.Add(frames[key] with { Time = down });
        approach.Add(frames[key + 1] with { Time = tap.Time });
        return entry with { From = release + 1, Lead = previous with { Start = down, End = tap.Time },
            Approach = approach, Ready = ready };
    }

    // 分手确定后再安排扫尾和换面。只有末拍仍停在入口时才补弧，不覆盖已有的收势。
    private static HandPlan FinishStrikes(HandPlan plan, HumanMotionModel model, CancellationToken token)
    {
        var changes = new List<Change[]>();
        foreach (var track in plan.Tracks)
        {
            var frames = track.Frames;
            var i = 1;
            var actions = plan.Strokes.Where(s => s.Hand == track.Hand).ToArray();
            for (var k = 0; k < actions.Length; k++)
            {
                var strike = actions[k];
                var next = k + 1 < actions.Length ? actions[k + 1] : null;
                if (strike.Channel != InputChannel.Button && strike.SweepFromNoteId == null ||
                    next?.SweepFromNoteId != null ||
                    plan.Diagnostics!.CoveredDemands.Any(c => c.ActionDemandIds.Contains(strike.NoteId))) continue;
                while (i < frames.Count && frames[i].Time < strike.End) i++;
                if (i >= frames.Count || frames[i].Time != strike.End || frames[i].Contacts.Count > 0 ||
                    frames[i - 1].Time != strike.Start || frames[i - 1].Position != frames[i].Position) continue;
                var j = i + 1;
                while (j < frames.Count && frames[j].Contacts.Count == 0 && frames[j].Position == frames[i].Position) j++;
                if (next == null ? j != frames.Count :
                    j >= frames.Count || frames[j].Time != next.Start || frames[j].Contacts.Count == 0) continue;
                if (strike.SweepFromNoteId != null && i >= 2 &&
                    plan.Chart.Notes[strike.NoteId] is { Kind: NoteKind.Tap } key &&
                    SweepExit(strike, key, frames[i - 2], frames[i - 1], next == null ? null : frames[j], model) is { } exit)
                {
                    changes.Add([exit]);
                    continue;
                }
                if (strike.Channel != InputChannel.Button || strike.Technique != HandTechnique.Strike ||
                    next is not { Channel: InputChannel.Touch, Technique: HandTechnique.Slide }) continue;
                var release = next.Start - model.ButtonTransferTime(frames[i].Position, frames[j].Position);
                release = Math.Max(release, strike.Start + Pulse / 2);
                var note = plan.Chart.Notes[strike.NoteId];
                // 短长按也须真正守住。只借用尾部至多一次点按的时间，保留完整的头判。
                if (note.Kind == NoteKind.Hold)
                    release = Math.Max(release, note.EndTime - Math.Min(Pulse, note.Duration * .15));
                if (release >= strike.End - Epsilon) continue;
                changes.Add([new(strike with { End = release }, strike.End, next.Start,
                    [frames[i] with { Time = release }]) { Departure = release }]);
            }
        }
        return Apply(plan, changes, model, token);
    }

    // 扫到最后一键的入口时仍有角速度。键帽上收至键心，内屏则让余速带入离屏回程。
    private static Change? SweepExit(PlannedStroke stroke, ChartNote key, HandFrame previous, HandFrame edge,
        HandFrame? next, HumanMotionModel model)
    {
        if (previous.Contacts.Count == 0 || next != null && next.Time <= stroke.End) return null;
        var (b, speed, remaining) = SweepAngles(previous, edge, SlidePath.ButtonPosition(key.StartPosition));
        if (remaining * speed <= 0 || Math.Abs(remaining) > Math.PI / 4) return null;
        if (stroke.Channel == InputChannel.Touch)
            return ScreenSweepExit(stroke, edge, next, b, speed, remaining, model);
        if (next == null) return null;
        var end = stroke.End;
        if (next.Contacts[0].Channel == InputChannel.Touch)
            end = Math.Min(end, Math.Max(stroke.Start + Pulse / 2,
                next.Time - model.ButtonTransferTime(edge.Position, next.Position)));
        if (end <= stroke.Start) return null;
        var duration = end - stroke.Start;
        // 角速度按 1-u² 衰减。若已接近键心，提前收住，避免指尖抢到下一键。
        var arc = Math.CopySign(Math.Min(Math.Abs(remaining), 2 * Math.Abs(speed) * duration / 3), remaining);
        var count = (int)Math.Ceiling(duration * PlaybackSession.LogicHz);
        var points = new ContactPoint[count + 1];
        for (var k = 0; k <= count; k++)
        {
            var u = (double)k / count;
            var angle = b + arc * u * (1.5 - .5 * u * u);
            points[k] = new(k == count ? end : stroke.Start + u * duration,
                k == 0 ? edge.Position : SlidePath.Polar(angle, CabinetGeometry.ButtonRadius));
        }
        var frames = ContactFrames(points, InputChannel.Button, 0, ContactProfile.Fingertips);
        if (model.Geometry.DistanceMillimeters(frames[^1].Position, next.Position) >
            (next.Time - end) * model.MaxSpeedMillimetersPerSecond) return null;
        return new(stroke with { End = end }, stroke.Start, next.Time, frames);
    }

    private static Change? ScreenSweepExit(PlannedStroke stroke, HandFrame edge, HandFrame? next,
        double angle, double speed, double remaining, HumanMotionModel model)
    {
        if (edge.Contacts is not [{ RigidGroup: "fingers" }, _, _, _]) return null;
        var radius = edge.Position.DistanceTo(default);
        var radiusMm = radius * model.Geometry.JudgementRadiusMillimeters;
        // 顺势多送一个逻辑帧的路程，最多半个手部半径。保持原扫动半径，避免擦到相邻区。
        var extra = Math.Min(Math.Abs(speed) * PlaybackSession.LogicStep, model.HandBodyRadiusMillimeters / (2 * radiusMm));
        // 角速度按 1 - 0.6u² 衰减，平均为入区的 80%。松手后由 HandPreparation 继续沿切线滑出。
        var duration = (Math.Abs(remaining) + extra) / (.8 * Math.Abs(speed));
        var until = next?.Time ?? double.PositiveInfinity;
        if (next != null)
        {
            // 为回程的加减速留出时间。赶拍时少送一段，不移动下一拍。
            var target = SlidePath.Polar(angle + .8 * speed * duration, radius);
            var travel = model.Geometry.DistanceMillimeters(target, next.Position) / model.MaxSpeedMillimetersPerSecond;
            duration = Math.Min(duration, until - stroke.Start - Math.Max(PlaybackSession.LogicStep, 1.5 * travel));
        }
        if (duration < PlaybackSession.LogicStep) return null;
        var frames = ScreenSweepArc(edge, angle, speed, duration, radius, radius);
        frames[^1] = frames[^1] with { Contacts = [] };
        return new(stroke with { End = frames[^1].Time }, stroke.Start, until, frames.ToArray());
    }

    private static (double Angle, double Speed, double Remaining) SweepAngles(HandFrame previous, HandFrame edge, ChartPoint centre)
    {
        static double Angle(ChartPoint point) => Math.Atan2(point.Y, point.X);
        var angle = Angle(edge.Position);
        var speed = Math.IEEERemainder(angle - Angle(previous.Position), Math.Tau) / (edge.Time - previous.Time);
        return (angle, speed, Math.IEEERemainder(Angle(centre) - angle, Math.Tau));
    }

    private static List<HandFrame> ScreenSweepArc(HandFrame edge, double angle, double speed, double duration,
        double radius, double targetRadius, double entryCorrection = 0)
    {
        var count = (int)Math.Ceiling(duration * PlaybackSession.LogicHz);
        var frames = new List<HandFrame>(count + 1) { edge };
        for (var k = 1; k <= count; k++)
        {
            var u = (double)k / count;
            var r = radius + (targetRadius - radius) * u * u * (3 - 2 * u);
            var p = SlidePath.Polar(angle + duration * u * (speed * (1 - .2 * u * u) +
                entryCorrection * (1 - u) * (1 - u)), r);
            frames.Add(new(edge.Time + duration * u, p, Fingers(p, InputChannel.Touch)));
        }
        return frames;
    }

    // 换面和贴边都会改变扫尾半径。保留原来的入区和分手，只在余量足够时把最后一次接触送到区心。
    internal static HandPlan CentreScreenSweeps(HandPlan plan, HumanMotionModel model, CancellationToken token)
    {
        var changes = new List<Change[]>();
        var continued = plan.Strokes.Select(s => s.SweepFromNoteId).ToHashSet();
        foreach (var track in plan.Tracks)
        {
            var frames = track.Frames;
            foreach (var stroke in plan.Strokes.Where(s => s.Hand == track.Hand && s.Channel == InputChannel.Touch &&
                         s.SweepFromNoteId != null && !continued.Contains(s.NoteId) && s.Technique == HandTechnique.Rotation))
            {
                // 外键向内扫同位 A 区的纵连只有径向运动，不属于相邻键转圈。
                if (plan.Chart.Notes[stroke.NoteId] is not { Kind: NoteKind.Tap or NoteKind.Hold, Duration: 0 } key ||
                    Math.Abs(PatternAnalyzer.ButtonStep(plan.Chart.Notes[stroke.SweepFromNoteId!.Value].StartPosition,
                        key.StartPosition)) != 1 ||
                    plan.Diagnostics!.CoveredDemands.Any(c => c.ActionDemandIds.Contains(stroke.NoteId))) continue;
                var first = HandReplay.FrameIndexAt(frames, stroke.Start);
                var last = HandReplay.FrameIndexAt(frames, stroke.End);
                if (first <= 0 || last <= first || frames[first].Time != stroke.Start || frames[last].Time != stroke.End ||
                    frames[last].Contacts.Count != 0 || frames[first - 1].Contacts is not [{ Channel: InputChannel.Touch }, ..]) continue;
                var edge = frames[first];
                var radius = edge.Position.DistanceTo(default);
                // 保留变半径绕行和已经换手型的扫尾。
                if (frames.Skip(first).Take(last - first).Any(f => f.Contacts is not [{ RigidGroup: "fingers" }, _, _, _] ||
                        Math.Abs(f.Position.DistanceTo(default) - radius) > Epsilon)) continue;
                var centre = TouchCentre($"A{key.StartPosition}");
                var (angle, speed, remaining) = SweepAngles(frames[first - 1], edge, centre);
                if (Math.Abs(speed) < Epsilon || remaining * speed <= 0 || Math.Abs(remaining) > Math.PI / 4) continue;

                // 径向平滑起停，角速度按 1 - 0.6u² 衰减。末帧贴住区心，再沿切线松手。
                var duration = Math.Max(remaining / (.8 * speed),
                    1.5 * model.Geometry.DistanceMillimeters(edge.Position, centre) / model.MaxSpeedMillimetersPerSecond);
                // 用足原扫尾的接触时间，以免提前松手打乱另一手的避让。
                duration = Math.Max(duration, stroke.End - stroke.Start - PlaybackSession.LogicStep);
                if (duration * PlaybackSession.LogicHz > HandReplay.MaximumSamples) continue;
                // 用 u(1-u)² 接回入区角速度，不改变终点和离屏速度。修正量不超过 0.6 倍时全程减速。
                var entrySpeed = speed;
                speed = remaining / (.8 * duration);
                var correction = speed * Math.Clamp(entrySpeed / speed - 1, 0, .6);
                var end = stroke.Start + duration + PlaybackSession.LogicStep;
                var targetRadius = centre.DistanceTo(default);
                var release = SlidePath.Polar(angle + remaining + .4 * speed * PlaybackSession.LogicStep, targetRadius);
                var next = last + 1;
                while (next < frames.Count && frames[next].Contacts.Count == 0) next++;
                var until = next < frames.Count ? frames[next].Time : double.PositiveInfinity;
                if (next < frames.Count && until - end < Math.Max(PlaybackSession.LogicStep,
                        1.5 * model.Geometry.DistanceMillimeters(release, frames[next].Position) / model.MaxSpeedMillimetersPerSecond)) continue;
                var tail = ScreenSweepArc(edge, angle, speed, duration, radius, targetRadius, correction);
                tail.Add(new(end, release, []));
                tail.AddRange(HandPreparation.Flight(track.Hand, tail[^2], tail[^1], frames, next, model));
                changes.Add([new(stroke with { End = end }, stroke.Start, until, tail.ToArray()) { CheckClearance = true }]);
            }
        }
        return Apply(plan, changes, model, token);
    }

    private static Change? Extend(IReadOnlyList<HandFrame> frames, int first, PlannedStroke s,
        PlannedStroke? next, HumanMotionModel model)
    {
        var path = s.FullPath!;
        if (first + 1 >= frames.Count || frames[first].Time != s.Start || next?.SweepFromNoteId != null) return null;
        var last = first + 1;
        while (last < frames.Count && frames[last].Time < s.End) last++;
        if (last >= frames.Count || frames[last].Time != s.End || frames[last].Contacts.Count != 0 ||
            frames[last].Position.DistanceTo(path[^1].Position) < Epsilon) return null;
        var profile = frames[first].Contacts.Count == 1 ? ContactProfile.Palm : ContactProfile.Fingertips;
        // 搜索可能平移或等比伸缩了起滑时刻与速度。判定前的采样全部保留。
        var scale = (frames[first + 1].Time - s.Start) / (path[1].Time - path[0].Time);
        var full = ContactFrames(path, InputChannel.Touch, 0, profile);
        var tail = last - first;
        if (tail >= full.Length) return null;
        var naturalEnd = s.Start + (path[^1].Time - path[0].Time) * scale;
        var end = naturalEnd;
        var until = next?.Start ?? double.PositiveInfinity;
        var departure = end;
        if (next != null)
        {
            var j = last + 1;
            while (j < frames.Count && frames[j].Time < until)
                if (frames[j++].Contacts.Count > 0) return null;
            if (j >= frames.Count || frames[j].Time != until) return null;
            var distance = model.Geometry.DistanceMillimeters(path[^1].Position, frames[j].Position);
            if (next.Channel == InputChannel.Button)
            {
                // 按键要送到键面并从掌面换成指腹，和搜索时的换面预算一致。
                var face = CabinetGeometry.ButtonFace(frames[j].Position);
                distance = Math.Max(distance, model.Geometry.DistanceMillimeters(path[^1].Position, face)
                    + model.HandBodyRadiusMillimeters);
            }
            end = Math.Min(end, until - Math.Max(PlaybackSession.LogicStep, distance / model.MaxSpeedMillimetersPerSecond));
            departure = until - Math.Max(PlaybackSession.LogicStep, distance / model.PreferredSpeedMillimetersPerSecond);
        }
        if (end <= s.End + Epsilon) return null;
        var previous = frames[last - 1];
        var stretch = (end - previous.Time) / (naturalEnd - previous.Time);
        var follow = new List<HandFrame>();
        for (var i = tail; i < full.Length; i++)
        {
            var time = i == full.Length - 1 ? end :
                previous.Time + (path[i].Time - path[tail - 1].Time) * scale * stretch;
            var before = follow.Count == 0 ? previous : follow[^1];
            if (model.Geometry.DistanceMillimeters(before.Position, full[i].Position) >
                (time - before.Time) * model.MaxSpeedMillimetersPerSecond) return null;
            follow.Add(full[i] with { Time = time });
        }
        if (next == null || departure > end + Epsilon)
            follow.Add(follow[^1] with { Time = next == null ? end + .25 : departure });
        return new(s with { End = end, FullPath = null }, s.End, until, follow.ToArray());
    }

    private static HandPlan Apply(HandPlan plan, List<Change[]> batch, HumanMotionModel model, CancellationToken token)
    {
        if (batch.Count == 0) return plan;
        token.ThrowIfCancellationRequested();
        var changes = batch.SelectMany(g => g).OrderBy(c => c.From).ToArray();
        var tracks = plan.Tracks.Select(t =>
        {
            var frames = new List<HandFrame>();
            var i = 0;
            foreach (var e in changes.Where(x => x.Stroke.Hand == t.Hand))
            {
                while (i < t.Frames.Count && t.Frames[i].Time < e.From) frames.Add(t.Frames[i++]);
                while (i < t.Frames.Count && t.Frames[i].Time < e.Until) i++;
                frames.AddRange(e.Frames);
            }
            frames.AddRange(t.Frames.Skip(i));
            return new HandTrack(t.Hand, frames);
        }).ToArray();
        if (TechniqueVerification.Replace(plan, tracks, changes.SelectMany(e => e.Lead is { } lead ? new[] { lead, e.Stroke } : [e.Stroke]).ToArray(), model, token) is { } result)
        {
            // 错峰双星有时靠另一只手顺带末区。提速若失去带判，实际尾判反而会晚。
            if (changes.Any(e => e.OriginalHit.HasValue))
            {
                var hits = result.Results.ToDictionary(r => r.Note.Id, r => r.Time);
                var earlier = batch.Where(group => group.All(e =>
                    e.OriginalHit is not { } hit || hits[e.Stroke.NoteId] <= hit)).ToList();
                if (earlier.Count != batch.Count) return Apply(plan, earlier, model, token);
            }
            if (tracks.Length < 2) return result;
            // 离屏时另一只手可以退让，单看接触圆无法判断前臂相交。用实际播放器的
            // 手腕、前臂和手指近似体，比较送手到下一次落手期间的占用时间。
            var original = PlayerMotion.ForReplay(plan.Replay);
            var proposed = PlayerMotion.ForReplay(result.Replay);
            var finish = tracks.Max(t => t.Frames[^1].Time);
            static bool Crossed(HandReplay replay, double time) =>
                HumanMotionModel.PositionAt(replay.TrackFor(HandSide.Left)!.Frames, time).X >
                HumanMotionModel.PositionAt(replay.TrackFor(HandSide.Right)!.Frames, time).X;
            var safe = batch.Where(entries => entries.All(e =>
            {
                var delta = 0;
                var strict = e.OriginalHit.HasValue || e.CheckClearance;
                var margin = strict ? PlayerMotion.FocusWindow : 0;
                var start = (long)Math.Floor(((e.Departure ?? e.Stroke.Start) - margin) * PlaybackSession.LogicHz);
                var stop = Math.Min(finish, e.Until + margin) * PlaybackSession.LogicHz;
                for (var i = start; i < stop; i++)
                {
                    var time = i * PlaybackSession.LogicStep;
                    if (strict)
                    {
                        if (e.CheckCrossing && Crossed(result.Replay, time) && !Crossed(plan.Replay, time)) return false;
                        if (PlayerMotion.Overlap(proposed.At(time)) && !PlayerMotion.Overlap(original.At(time))) return false;
                        continue;
                    }
                    if (PlayerMotion.Overlap(proposed.At(time))) delta++;
                    if (PlayerMotion.Overlap(original.At(time))) delta--;
                }
                return delta <= 0;
            })).ToList();
            if (safe.Count == batch.Count) return result;
            // 相邻扫尾的姿态检查窗口可能重叠，拆开复核，避免一处干涉连带丢掉另一处。
            if (batch.Count == 1 || !changes[0].CheckClearance) return Apply(plan, safe, model, token);
        }
        if (batch.Count == 1) return plan;
        var mid = batch.Count / 2;
        return Apply(Apply(plan, batch[..mid], model, token), batch[mid..], model, token);
    }
}
