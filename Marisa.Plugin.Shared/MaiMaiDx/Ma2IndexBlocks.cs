using System.Collections.Immutable;
using System.Numerics;
using System.Text;

namespace Marisa.Plugin.Shared.MaiMaiDx;

// One independently addressable block per physical chart. IDs always refer to source order,
// even when the time-sorted frame/track lists put the events in a different order.
internal static class Ma2IndexBlocks
{
    public static byte[] Encode(Ma2Document d)
    {
        using var buffer = new MemoryStream();
        using var w = new BinaryWriter(buffer, Encoding.UTF8);
        var h = d.Header;
        w.Write(h.Version ?? "");
        Number(h.Resolution);
        w.Write(h.DefaultBpm);
        Meter(h.DefaultMeter);
        Number(h.ClockDefinition ?? -1);
        w.Write(h.GeneratedBy ?? "");
        Extensions(h.Fields);
        Number(h.Statistics.Count);
        foreach (var (key, value) in h.Statistics) { w.Write(key); w.Write(value); }
        Extensions(d.Extensions);
        Number(d.Events.Length);
        foreach (var e in d.Events)
        {
            Number(e.SourceLine);
            Number(e.RawBar);
            Number(e.RawTick);
            w.Write((byte)e.Kind);
            w.Write(e.Position);
            w.Write((byte)e.Flags);
            Number(e.DurationTicks);
            Number(e.PayloadIndex + 1);
        }
        Number(d.Touches.Length);
        foreach (var t in d.Touches)
        {
            w.Write(t.Group);
            w.Write(t.Sensor);
            w.Write(t.Firework);
            w.Write(t.Size ?? "");
        }
        Number(d.Slides.Length);
        foreach (var s in d.Slides)
        {
            w.Write(s.Shape);
            Number(s.EndButton);
            Number(s.WaitTicks);
            Number(s.ShootTicks);
        }

        // ClockBlock retains both the source events and the prefix integrals.
        var clock = d.Clock;
        Points(clock.RawBpms, w.Write);
        Points(clock.RawMeters, Meter);
        Points(clock.EffectiveBpms, w.Write);
        Points(clock.EffectiveMeters, Meter);
        foreach (var s in clock.Segments) w.Write(s.StartMs);
        for (var i = 0; i < clock.EffectiveMeters.Length; i++) w.Write7BitEncodedInt64(clock.FirstMeasure(i));

        // FrameBlock and adjacent geometry. Time in ms is exactly reproducible from the clock.
        Number(d.Timeline.Heads.Length);
        foreach (var e in d.Timeline.Heads) Number(e.EventId);
        Number(d.Frames.Length);
        long previous = 0;
        foreach (var f in d.Frames)
        {
            w.Write7BitEncodedInt64(f.AbsTick - previous);
            previous = f.AbsTick;
            w.Write(f.ButtonMask);
            w.Write7BitEncodedInt64((long)f.TouchMask);
            Number(f.HeadCount);
        }
        foreach (var e in d.Timeline.Edges) Number((int)e.Flags);

        // IntervalBlock and TrackBlock use event references instead of duplicating payloads.
        Number(d.Tracks.Intervals.Items.Length);
        foreach (var i in d.Tracks.Intervals.Items)
        {
            Number(i.EventId);
            w.Write((byte)i.Kind);
        }
        Number(d.Tracks.Slides.Length);
        foreach (var track in d.Tracks.Slides)
        {
            Number(track.BranchCount);
            Number((track.Root.HeadId ?? -1) + 1);
            Number(track.Segments.Length);
            foreach (var s in track.Segments) Number(s.EventId);
        }
        return buffer.ToArray();

        void Number(int n) => w.Write7BitEncodedInt(n);
        void Meter(MeterSignature m) { Number(m.Denominator); Number(m.Numerator); }
        void Extensions(ImmutableArray<ExtPayload> items)
        {
            Number(items.Length);
            foreach (var item in items)
            {
                Number(item.SourceLine);
                w.Write(item.Opcode);
                Number(item.Values.Length);
                foreach (var v in item.Values) w.Write(v);
            }
        }
        void Points<T>(ImmutableArray<ClockPoint<T>> items, Action<T> value)
        {
            Number(items.Length);
            foreach (var point in items)
            {
                w.Write7BitEncodedInt64(point.AbsTick);
                value(point.Value);
                Number(point.EventIds.Length);
                foreach (var id in point.EventIds) Number(id);
            }
        }
    }

    public static Ma2Document Decode(byte[] bytes, Ma2IndexEntry entry)
    {
        using var r = new BinaryReader(new MemoryStream(bytes, false), Encoding.UTF8);
        var version = Optional();
        int resolution = Number();
        var bpm = r.ReadDecimal();
        var meter = Meter();
        var def = Number();
        var generator = Optional();
        var fields = Extensions();
        var stats = ImmutableDictionary.CreateBuilder<string, long>();
        for (var n = Number(); n > 0; n--) stats.Add(r.ReadString(), r.ReadInt64());
        var header = new Ma2Header(version, resolution, bpm, meter, def < 0 ? null : def, generator, fields, stats.ToImmutable());
        var extensions = Extensions();
        var events = ReadMany(i =>
        {
            int line = Number(), bar = Number(), tick = Number();
            return new Ma2Event(i, line, (long)bar * resolution + tick, bar, tick, (Ma2EventKind)r.ReadByte(),
                r.ReadByte(), (Ma2EventFlags)r.ReadByte(), Number(), Number() - 1);
        });
        var touches = ReadMany(_ => new TouchPayload(r.ReadString(), r.ReadString(), r.ReadBoolean(), Optional()));
        var slides = ReadMany(_ => new SlidePayload(r.ReadString(), Number(), Number(), Number()));

        var bpms = Points(r.ReadDecimal);
        var meters = Points(Meter);
        var effective = Points(r.ReadDecimal);
        var signatures = Points(Meter);
        var segments = ImmutableArray.CreateBuilder<TempoSegment>(effective.Length);
        for (var i = 0; i < effective.Length; i++)
            segments.Add(new(effective[i].AbsTick, i + 1 == effective.Length ? long.MaxValue : effective[i + 1].AbsTick,
                effective[i].Value, r.ReadDouble()));
        var measures = new long[signatures.Length];
        for (var i = 0; i < measures.Length; i++) measures[i] = r.Read7BitEncodedInt64();
        var clock = new Ma2ClockTimeline(resolution, bpms, meters, effective, signatures, segments.MoveToImmutable(), measures);
        var cursor = clock.CreateCursor();
        var heads = ReadMany(_ => events[Number()]);
        long tick = 0;
        int first = 0;
        var frames = ReadMany(_ =>
        {
            tick += r.Read7BitEncodedInt64();
            var buttons = r.ReadByte();
            var sensors = (ulong)r.Read7BitEncodedInt64();
            var count = Number();
            var frame = new HitFrame(tick, cursor.TickToMs(tick), buttons, sensors, first, count,
                BitOperations.PopCount(buttons), BitOperations.PopCount(sensors));
            first += count;
            return frame;
        });
        var edges = ImmutableArray.CreateBuilder<HitEdge>(Math.Max(0, frames.Length - 1));
        for (int i = 1; i < frames.Length; i++)
        {
            var a = frames[i - 1];
            var b = frames[i];
            edges.Add(new(i - 1, i, b.AbsTick - a.AbsTick, b.TimeMs - a.TimeMs, a.ButtonMask, b.ButtonMask, (EdgeFlags)Number()));
        }
        var timeline = new Ma2Timeline(clock, heads, frames, edges.MoveToImmutable());
        var intervals = ReadMany(_ =>
        {
            var e = events[Number()];
            var kind = (IntervalKind)r.ReadByte();
            var launch = e.Kind == Ma2EventKind.Slide ? e.AbsTick + slides[e.PayloadIndex].WaitTicks : e.AbsTick;
            return new Ma2Interval(e.EventId, kind, kind == IntervalKind.SlideActive ? launch : e.AbsTick,
                kind == IntervalKind.SlideWaiting ? launch : e.AbsTick + e.DurationTicks);
        });
        var tracks = ReadMany(_ =>
        {
            int branches = Number(), head = Number() - 1;
            int? parent = null;
            var parts = ReadMany(_ =>
            {
                var e = events[Number()];
                var p = slides[e.PayloadIndex];
                var launch = e.AbsTick + p.WaitTicks;
                var s = new SlideSegmentEvidence(e.EventId, head < 0 ? null : head, e.Button, p.EndButton, p.Shape,
                    e.AbsTick, launch, launch + p.ShootTicks, p.WaitTicks, p.ShootTicks,
                    clock.SpanMs(e.AbsTick, p.WaitTicks), clock.SpanMs(launch, p.ShootTicks), e.IsBreak, e.IsChain, parent);
                parent = e.EventId;
                return s;
            });
            return new SlideTrack(parts, branches);
        });
        if (first != heads.Length || r.BaseStream.Position != bytes.Length) throw new InvalidDataException("Bad MA2 block");
        return new(entry.Key, entry.Hash, header, events, slides, touches, extensions, entry.Diagnostics, timeline, tracks, intervals);

        int Number() => r.Read7BitEncodedInt();
        string? Optional() => r.ReadString() is { Length: > 0 } value ? value : null;
        MeterSignature Meter() => new(Number(), Number());
        ImmutableArray<ExtPayload> Extensions() => ReadMany(_ =>
            new ExtPayload(Number(), r.ReadString(), ReadMany(_ => r.ReadString())));
        ImmutableArray<ClockPoint<T>> Points<T>(Func<T> value) => ReadMany(_ =>
        {
            long at = r.Read7BitEncodedInt64();
            T v = value();
            var ids = ReadMany(_ => Number());
            return new ClockPoint<T>(at, v, ids, [.. ids.Select(i => events[i].SourceLine)]);
        });
        ImmutableArray<T> ReadMany<T>(Func<int, T> read)
        {
            var n = Number();
            if ((uint)n > bytes.Length) throw new InvalidDataException("Invalid MA2 block length");
            var items = ImmutableArray.CreateBuilder<T>(n);
            for (var i = 0; i < n; i++) items.Add(read(i));
            return items.MoveToImmutable();
        }
    }
}
