namespace MaiPlay.Core;

public enum HandSide { Left, Right }

// 接触部位相对手位记录偏移；同一只手可以同时使用多个部位和输入通道。
public sealed record HandContact(string Id, InputChannel Channel, ChartPoint Offset, double Radius)
{
    // 同组接触先插值共同朝向，再插值局部形状；未指定时保持旧日志的线性偏移。
    public string? RigidGroup { get; init; }
    // 默认时间已经是判定时间。混合击打可为独立触点记录相对外键的输入延迟。
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public double DelaySeconds { get; init; }
}
public sealed record HandFrame(double Time, ChartPoint Position, IReadOnlyList<HandContact> Contacts)
{
    // 指腹仍贴着外圈滑行，但没有压下键帽。旧轨迹未标记时保持原接触语义。
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool ButtonGlide { get; init; }
}
public sealed record HandTrack(HandSide Hand, IReadOnlyList<HandFrame> Frames);
public sealed record HandPose(ChartPoint Position, IReadOnlyList<HandContact> Contacts);

/// <summary>同一份手部轨迹生成实际输入和显示位置，显示开关不参与输入生成。</summary>
public sealed class HandReplay
{
    // 稀疏日志也可能展开成过量采样；导入时限制实际展开工作量。
    public const int MaximumSamples = 1_000_000;
    private readonly Dictionary<HandSide, HandTrack> _tracks;
    private readonly Dictionary<string, HandSide> _sourceHands = new(StringComparer.Ordinal);
    private readonly Dictionary<(HandSide Hand, string Part), (string Name, int Slot, double Delay)> _sources = new();
    public IReadOnlyList<HandSide> Hands { get; }
    public IReadOnlyList<InputEvent> Events { get; }

    private readonly IReadOnlyList<InputEvent> _rawEvents;

    public HandReplay(IReadOnlyList<HandTrack> tracks) : this(tracks, null) { }

    // 规划器拼接动作时保留未改动的帧对象。外部回放仍从完整轨迹生成输入。
    internal HandReplay(IReadOnlyList<HandTrack> tracks, HandReplay? baseline)
    {
        var delays = ValidateAndIndex(tracks);
        _tracks = tracks.ToDictionary(t => t.Hand);
        Hands = _tracks.Keys.Order().ToArray();
        _rawEvents = baseline == null ? GenerateInputs() : UpdateEvents(baseline);
        Events = delays.Count == 0 ? _rawEvents : _rawEvents.Select(e => delays.TryGetValue(e.Source, out var delay)
            ? e with { Time = e.Time + delay } : e).OrderBy(e => e.Time).ToArray();
    }

    public HandSide? HandForSource(string source) => _sourceHands.TryGetValue(source, out var hand) ? hand : null;

    public HandTrack? TrackFor(HandSide hand) => _tracks.GetValueOrDefault(hand);

    public HandPose? PoseAt(HandSide hand, double time)
    {
        if (!_tracks.TryGetValue(hand, out var track)) return null;
        var frames = track.Frames;
        var index = FrameIndexAt(frames, time);
        if (index < 0) return null;
        var before = frames[index];
        if (index == frames.Count - 1) return new(before.Position, before.Contacts);
        var after = frames[index + 1];
        var t = (time - before.Time) / (after.Time - before.Time);
        var position = ChartPoint.Lerp(before.Position, after.Position, t);
        var contacts = before.Contacts.Select(part =>
        {
            var (offset, radius) = ContactGeometryAt(part, before, after, t);
            return part with { Offset = offset, Radius = radius };
        }).ToArray();
        return new(position, contacts);
    }

    internal static int FrameIndexAt(IReadOnlyList<HandFrame> frames, double time)
    {
        var low = 0; var high = frames.Count;
        while (low < high)
        {
            var mid = low + (high - low) / 2;
            if (frames[mid].Time <= time) low = mid + 1; else high = mid;
        }
        return low - 1;
    }

    internal static (ChartPoint Offset, double Radius) ContactGeometryAt(HandContact part, HandFrame before, HandFrame after, double t)
    {
        for (var i = 0; i < after.Contacts.Count; i++)
        {
            var next = after.Contacts[i];
            if (next.Id == part.Id && next.Channel == part.Channel)
            {
                if (t == 0) return (part.Offset, part.Radius);
                if (t == 1) return (next.Offset, next.Radius);
                var offset = ChartPoint.Lerp(part.Offset, next.Offset, t);
                if (part.RigidGroup is { } group && next.RigidGroup == group && part.Offset != next.Offset)
                {
                    double dot = 0, cross = 0;
                    for (var j = 0; j < before.Contacts.Count; j++)
                    {
                        var source = before.Contacts[j];
                        if (source.RigidGroup != group || source.Channel != part.Channel) continue;
                        for (var k = 0; k < after.Contacts.Count; k++)
                        {
                            var target = after.Contacts[k];
                            if (target.Id != source.Id || target.Channel != source.Channel || target.RigidGroup != group) continue;
                            dot += source.Offset.X * target.Offset.X + source.Offset.Y * target.Offset.Y;
                            cross += source.Offset.X * target.Offset.Y - source.Offset.Y * target.Offset.X;
                            break;
                        }
                    }
                    var rotation = Math.Atan2(cross, dot);
                    // 固定手形只发生旋转，不会在半圈转向的中间缩成一个点。
                    var local = ChartPoint.Lerp(part.Offset, Rotate(next.Offset, -rotation), t);
                    offset = Rotate(local, rotation * t);
                }
                return (offset, part.Radius + (next.Radius - part.Radius) * t);
            }
        }
        return (part.Offset, part.Radius);
    }

    private static ChartPoint Rotate(ChartPoint point, double angle)
    {
        var cosine = Math.Cos(angle);
        var sine = Math.Sin(angle);
        return new(point.X * cosine - point.Y * sine, point.X * sine + point.Y * cosine);
    }

    private IReadOnlyList<InputEvent> UpdateEvents(HandReplay baseline)
    {
        if (!Hands.SequenceEqual(baseline.Hands)) return GenerateInputs();
        var from = double.PositiveInfinity;
        var until = double.NegativeInfinity;
        foreach (var hand in Hands)
        {
            var frames = _tracks[hand].Frames;
            var old = baseline._tracks[hand].Frames;
            if (ReferenceEquals(frames, old)) continue;
            var length = Math.Min(frames.Count, old.Count);
            var first = 0;
            while (first < length && ReferenceEquals(frames[first], old[first])) first++;
            if (first == length && frames.Count == old.Count) continue;
            var tail = 0;
            while (tail < length - first && ReferenceEquals(frames[^(tail + 1)], old[^(tail + 1)])) tail++;
            // 新落点会改变上一段的插值，释放也要覆盖到两条轨迹重新一致的位置。
            from = Math.Min(from, first == 0 ? double.NegativeInfinity : frames[first - 1].Time);
            until = Math.Max(until, tail == 0 ? double.PositiveInfinity : frames[^tail].Time);
        }
        if (from > until) return baseline._rawEvents;

        // 一手的关键帧也会触发另一手采样。边界扩展到两手同时离屏，避免切断跨区或长按。
        bool moved;
        do
        {
            moved = false;
            foreach (var track in _tracks.Values)
            {
                var frames = track.Frames;
                var first = FrameIndexAt(frames, Math.BitDecrement(from));
                while (first >= 0 && frames[first].Contacts.Count != 0)
                {
                    from = frames[first--].Time;
                    moved = true;
                }
                var last = FrameIndexAt(frames, until);
                while (last >= 0 && frames[last].Contacts.Count != 0)
                {
                    until = frames[++last].Time;
                    moved = true;
                }
            }
        } while (moved);
        var changed = GenerateInputs(from, until);
        if (double.IsNegativeInfinity(from) && double.IsPositiveInfinity(until)) return changed;
        // 在延迟排序之前拼接，触屏边沿可以跨过本次替换的时间边界。
        var previous = baseline._rawEvents;
        var result = new List<InputEvent>(previous.Count);
        var i = 0;
        while (i < previous.Count && previous[i].Time < from) result.Add(previous[i++]);
        result.AddRange(changed);
        while (i < previous.Count && previous[i].Time <= until) i++;
        while (i < previous.Count) result.Add(previous[i++]);
        return result;
    }

    private readonly record struct Sample(string? Source, InputChannel Channel, ChartPoint Position, double Radius, ulong Areas);

    private List<InputEvent> GenerateInputs(double from = double.NegativeInfinity, double until = double.PositiveInfinity)
    {
        // 两条轨迹的关键帧已升序。与逻辑采样时刻直接归并，同刻仍先释放后按下。
        var tracks = Hands.Select(hand => _tracks[hand]).ToArray();
        var indices = new int[tracks.Length];
        for (var h = 0; h < tracks.Length; h++)
            indices[h] = FrameIndexAt(tracks[h].Frames, Math.BitDecrement(from));
        var moving = false;
        var time = double.NegativeInfinity;
        var result = new List<InputEvent>();
        // 同一只手的触点 id 在一帧内唯一。槽位用于查找，边沿仍按各帧的接触顺序生成。
        var previous = new Sample[_sources.Count];
        var current = new Sample[_sources.Count];
        var previousOrder = new int[_sources.Count];
        var currentOrder = new int[_sources.Count];
        var previousCount = 0;
        while (true)
        {
            var nextTime = double.PositiveInfinity;
            for (var h = 0; h < tracks.Length; h++)
            {
                var frames = tracks[h].Frames;
                var index = indices[h];
                if (index + 1 < frames.Count) nextTime = Math.Min(nextTime, frames[index + 1].Time);
            }
            if (!double.IsFinite(nextTime) || nextTime > until) break;
            // 两手都静止时，逻辑帧不会产生新边沿，仍保留双方的全部关键帧。
            if (moving)
            {
                var tick = (long)Math.Floor(time * PlaybackSession.LogicHz);
                while (tick / (double)PlaybackSession.LogicHz <= time) tick++;
                nextTime = Math.Min(nextTime, tick / (double)PlaybackSession.LogicHz);
            }
            time = nextTime;
            moving = false;
            var count = 0;
            for (var h = 0; h < tracks.Length; h++)
            {
                var hand = tracks[h].Hand;
                var frames = tracks[h].Frames;
                var index = indices[h];
                if (index + 1 < frames.Count && frames[index + 1].Time == time) indices[h] = ++index;
                if (index < 0) continue;
                var before = frames[index];
                var after = index + 1 < frames.Count ? frames[index + 1] : null;
                if (before.Contacts.Count == 0) continue;
                if (after != null && (before.Position != after.Position ||
                    after.Contacts.Count != 0 && !ReferenceEquals(before.Contacts, after.Contacts))) moving = true;
                var t = after is null ? 0 : (time - before.Time) / (after.Time - before.Time);
                var position = after is null ? before.Position : ChartPoint.Lerp(before.Position, after.Position, t);
                for (var i = 0; i < before.Contacts.Count; i++)
                {
                    var part = before.Contacts[i];
                    if (before.ButtonGlide && part.Channel == InputChannel.Button) continue;
                    var source = _sources[(hand, part.Id)];
                    var slot = source.Slot;
                    var (offset, radius) = after is null ? (part.Offset, part.Radius) : ContactGeometryAt(part, before, after, t);
                    var centre = new ChartPoint(position.X + offset.X, position.Y + offset.Y);
                    if (!Finite(centre) || !double.IsFinite(radius) || radius < 0)
                        throw new InvalidDataException("插值后的接触位置和半径必须有限且半径非负。");
                    // 直接保留触区，避免每个逻辑帧为每根手指构造一次中间接触事件。
                    ref readonly var old = ref previous[slot];
                    var areas = old.Source != null && old.Channel == part.Channel && old.Position == centre && old.Radius == radius
                        ? old.Areas : ContactMapper.AreaMaskAt(part.Channel, centre, radius);
                    current[slot] = new(source.Name, part.Channel, centre, radius, areas);
                    currentOrder[count++] = slot;
                }
            }
            foreach (var slot in previousOrder.AsSpan(0, previousCount))
            {
                ref readonly var old = ref previous[slot];
                if (current[slot].Source == null || current[slot].Channel != old.Channel)
                    ContactMapper.AppendChanges(result, time, old.Source!, old.Channel, old.Areas, 0);
            }
            foreach (var slot in currentOrder.AsSpan(0, count))
            {
                ref readonly var contact = ref current[slot];
                var before = previous[slot].Channel == contact.Channel ? previous[slot].Areas : 0;
                ContactMapper.AppendChanges(result, time, contact.Source!, contact.Channel, before, contact.Areas);
            }
            foreach (var slot in previousOrder.AsSpan(0, previousCount)) previous[slot] = default;
            previousCount = count;
            (previousOrder, currentOrder) = (currentOrder, previousOrder);
            (previous, current) = (current, previous);
        }
        return result;
    }

    private static string Source(HandSide hand, string part) => $"hand/{hand}/{part}";

    private Dictionary<string, double> ValidateAndIndex(IReadOnlyList<HandTrack> tracks)
    {
        var delays = new Dictionary<string, double>();
        var hands = new HashSet<HandSide>();
        double samples = 0;
        var parts = new HashSet<string>(StringComparer.Ordinal);
        foreach (var track in tracks)
        {
            if (track is null || !Enum.IsDefined(track.Hand) || !hands.Add(track.Hand))
                throw new InvalidDataException("每只手只能有一条轨迹，hand 必须为 Left 或 Right。");
            if (track.Frames is null || track.Frames.Count < 2)
                throw new InvalidDataException("手部轨迹至少需要起始帧和结束帧。");
            var previous = double.NegativeInfinity;
            foreach (var frame in track.Frames)
            {
                if (frame is null || !double.IsFinite(frame.Time) || frame.Time <= previous ||
                    Math.Abs(frame.Time * PlaybackSession.LogicHz) >= long.MaxValue || !Finite(frame.Position))
                    throw new InvalidDataException("手部帧需要严格递增的有限时间戳和有限坐标。");
                if (frame.Contacts is null) throw new InvalidDataException("手部帧的 contacts 不能为 null；离屏使用空数组。");
                parts.Clear();
                for (var i = 0; i < frame.Contacts.Count; i++)
                {
                    var part = frame.Contacts[i];
                    if (part is null || string.IsNullOrWhiteSpace(part.Id) || !parts.Add(part.Id) ||
                        !Enum.IsDefined(part.Channel) || !Finite(part.Offset) || !double.IsFinite(part.Radius) || part.Radius < 0 ||
                        !double.IsFinite(frame.Position.X + part.Offset.X) || !double.IsFinite(frame.Position.Y + part.Offset.Y))
                        throw new InvalidDataException("接触部位需要唯一 id、有效通道、有限偏移和非负半径。");
                    var key = (track.Hand, part.Id);
                    if (_sources.TryGetValue(key, out var existing))
                    {
                        if (existing.Delay != part.DelaySeconds)
                            throw new InvalidDataException("同一只手的同名触点须使用一致的输入延迟。");
                        continue;
                    }
                    var source = Source(track.Hand, part.Id);
                    if (!double.IsFinite(part.DelaySeconds) || part.DelaySeconds < 0)
                        throw new InvalidDataException("触点输入延迟必须为有限非负秒数。");
                    if (part.DelaySeconds > 0) delays.Add(source, part.DelaySeconds);
                    _sources.Add(key, (source, _sources.Count, part.DelaySeconds));
                    _sourceHands[source] = track.Hand;
                }
                previous = frame.Time;
            }
            if (track.Frames[^1].Contacts.Count != 0)
                throw new InvalidDataException("手部轨迹的最后一帧必须释放全部接触部位。");
            samples += (track.Frames[^1].Time - track.Frames[0].Time) * PlaybackSession.LogicHz + track.Frames.Count + 1;
            if (samples > MaximumSamples) throw new InvalidDataException("手部轨迹展开后的采样数量过多，请缩短回放范围。");
        }
        return delays;
    }

    private static bool Finite(ChartPoint p) => double.IsFinite(p.X) && double.IsFinite(p.Y);
}
