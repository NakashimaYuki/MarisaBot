using System.Collections.Immutable;
using System.Globalization;
using System.Numerics;

namespace Marisa.Plugin.Shared.MaiMaiDx;

public readonly record struct Rational
{
    public long Numerator { get; }
    public long Denominator { get; }
    public double Value => (double)Numerator / Denominator;

    public Rational(long numerator, long denominator)
    {
        if (denominator <= 0) throw new ArgumentOutOfRangeException(nameof(denominator));
        long a = Math.Abs(numerator), b = denominator;
        while (b != 0) (a, b) = (b, a % b);
        Numerator = numerator / a;
        Denominator = denominator / a;
    }
}

public readonly record struct MeterSignature(int Denominator, int Numerator)
{
    public static MeterSignature Normalize(int a, int b)
    {
        if (Standard(a)) return new(a, b);
        if (Standard(b)) return new(b, a);
        return !BitOperations.IsPow2(a) && BitOperations.IsPow2(b) ? new(b, a) : new(a, b);

        static bool Standard(int n) => n is 4 or 8 or 12 or 16 or 24 or 32;
    }
}

public readonly record struct MusicPosition(long AbsTick, long Bar, int Tick, long Measure, int Beat,
    Rational BeatOffset, double TimeMs);
public readonly record struct TempoSegment(long StartTick, long EndTick, decimal Bpm, double StartMs);
public sealed record ClockPoint<T>(long AbsTick, T Value, ImmutableArray<int> EventIds, ImmutableArray<int> SourceLines);

public sealed class Ma2ClockTimeline
{
    public int Resolution { get; }
    public ImmutableArray<ClockPoint<decimal>> RawBpms { get; }
    public ImmutableArray<ClockPoint<decimal>> EffectiveBpms { get; }
    public ImmutableArray<ClockPoint<decimal>> BpmChanges { get; }
    public ImmutableArray<ClockPoint<MeterSignature>> RawMeters { get; }
    public ImmutableArray<ClockPoint<MeterSignature>> EffectiveMeters { get; }
    public ImmutableArray<ClockPoint<MeterSignature>> MeterChanges { get; }
    public ImmutableArray<TempoSegment> Segments { get; }
    private readonly long[] _firstMeasures;

    internal Ma2ClockTimeline(int resolution, ImmutableArray<ClockPoint<decimal>> bpms,
        ImmutableArray<ClockPoint<MeterSignature>> meters, ImmutableArray<ClockPoint<decimal>> effectiveBpms,
        ImmutableArray<ClockPoint<MeterSignature>> effectiveMeters, ImmutableArray<TempoSegment> segments, long[] measures)
    {
        Resolution = resolution;
        RawBpms = bpms;
        RawMeters = meters;
        EffectiveBpms = effectiveBpms;
        EffectiveMeters = effectiveMeters;
        BpmChanges = Changes(EffectiveBpms);
        MeterChanges = Changes(EffectiveMeters);
        Segments = segments;
        _firstMeasures = measures;
    }

    internal long FirstMeasure(int index) => _firstMeasures[index];

    private static ImmutableArray<ClockPoint<T>> Changes<T>(ImmutableArray<ClockPoint<T>> points) =>
        [.. points.Where((p, i) => i > 0 && !EqualityComparer<T>.Default.Equals(p.Value, points[i - 1].Value))];

    internal Ma2ClockTimeline(Ma2Document doc, List<ChartDiagnostic> diagnostics)
    {
        Resolution = doc.Header.Resolution;
        RawBpms = Read(Ma2EventKind.Bpm, a => Ma2Document.ParseBpm(a[2]));
        RawMeters = Read(Ma2EventKind.Meter, a => MeterSignature.Normalize(
            int.Parse(a[2], CultureInfo.InvariantCulture), int.Parse(a[3], CultureInfo.InvariantCulture)));
        EffectiveBpms = Merge(RawBpms, doc.Header.DefaultBpm, Ma2Domain.Tempo);
        EffectiveMeters = Merge(RawMeters, doc.Header.DefaultMeter, Ma2Domain.Meter);
        BpmChanges = Changes(EffectiveBpms);
        MeterChanges = Changes(EffectiveMeters);

        var segments = new TempoSegment[EffectiveBpms.Length];
        double ms = 0;
        for (var i = 0; i < segments.Length; i++)
        {
            var p = EffectiveBpms[i];
            var end = i + 1 == segments.Length ? long.MaxValue : EffectiveBpms[i + 1].AbsTick;
            segments[i] = new(p.AbsTick, end, p.Value, ms);
            if (end != long.MaxValue) ms += Duration(end - p.AbsTick, p.Value);
        }
        Segments = [.. segments];

        // Measure numbers restart a new, possibly truncated, bar at each MET point.
        _firstMeasures = new long[EffectiveMeters.Length];
        for (var i = 1; i < EffectiveMeters.Length; i++)
        {
            var prev = EffectiveMeters[i - 1];
            var elapsed = EffectiveMeters[i].AbsTick - prev.AbsTick;
            var length = (long)Resolution * prev.Value.Numerator;
            _firstMeasures[i] = checked(_firstMeasures[i - 1] +
                (long)(((Int128)elapsed * prev.Value.Denominator + length - 1) / length));
        }
        return;

        ImmutableArray<ClockPoint<T>> Read<T>(Ma2EventKind kind, Func<ImmutableArray<string>, T> parse) =>
            [.. doc.Events.Where(e => e.Kind == kind).Select(e =>
                new ClockPoint<T>(e.AbsTick, parse(doc.Extensions[e.PayloadIndex].Values), [e.EventId], [e.SourceLine]))];

        ImmutableArray<ClockPoint<T>> Merge<T>(ImmutableArray<ClockPoint<T>> raw, T initial, Ma2Domain domain)
        {
            var result = new List<ClockPoint<T>>();
            foreach (var g in raw.OrderBy(x => x.AbsTick).GroupBy(x => x.AbsTick))
            {
                var last = g.Last();
                if (g.Select(x => x.Value).Distinct().Skip(1).Any())
                    diagnostics.Add(new("conflicting_" + domain.ToString().ToLowerInvariant(), last.SourceLines[0],
                        $"tick {g.Key}, lines {string.Join(",", g.SelectMany(x => x.SourceLines))}", domain));
                result.Add(new(g.Key, last.Value, [.. g.SelectMany(x => x.EventIds)], [.. g.SelectMany(x => x.SourceLines)]));
            }
            if (result.Count == 0 || result[0].AbsTick != 0) result.Insert(0, new(0, initial, [], []));
            return [.. result];
        }

    }

    private double Duration(long ticks, decimal bpm) => ticks * 240000d / Resolution / (double)bpm;

    internal static int IndexAt<T>(ImmutableArray<ClockPoint<T>> points, long tick)
    {
        int lo = -1, hi = points.Length;
        while (hi - lo > 1)
        {
            var mid = lo + (hi - lo) / 2;
            if (points[mid].AbsTick <= tick) lo = mid;
            else hi = mid;
        }
        return lo;
    }

    public decimal BpmAt(long tick) => EffectiveBpms[IndexAt(EffectiveBpms, Math.Max(0, tick))].Value;
    public double TickToMs(long tick) => tick <= 0 ? 0 : AtSegment(IndexAt(EffectiveBpms, tick), tick);
    public double SpanMs(long start, long duration) => TickToMs(checked(start + duration)) - TickToMs(start);
    private double AtSegment(int i, long tick) =>
        Segments[i].StartMs + Duration(tick - Segments[i].StartTick, Segments[i].Bpm);

    public Cursor CreateCursor() => new(this);
    public sealed class Cursor(Ma2ClockTimeline clock)
    {
        private int _index;
        public double TickToMs(long tick)
        {
            if (tick <= 0) return 0;
            if (tick < clock.Segments[_index].StartTick) _index = IndexAt(clock.EffectiveBpms, tick);
            while (tick >= clock.Segments[_index].EndTick && _index + 1 < clock.Segments.Length) _index++;
            return clock.AtSegment(_index, tick);
        }
    }

    public MusicPosition Position(long tick)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(tick);
        var i = IndexAt(EffectiveMeters, tick);
        var p = EffectiveMeters[i];
        var beats = (Int128)(tick - p.AbsTick) * p.Value.Denominator;
        var whole = beats / Resolution;
        return new(tick, tick / Resolution, (int)(tick % Resolution),
            checked(_firstMeasures[i] + (long)(whole / p.Value.Numerator)),
            1 + (int)(whole % p.Value.Numerator), new((long)(beats % Resolution), Resolution), TickToMs(tick));
    }

    // First representable integer tick at or after each exact rational boundary.
    public IEnumerable<Ma2MeasureBoundary> Measures(long throughTick)
    {
        for (long tick = 0; tick <= throughTick;)
        {
            var i = IndexAt(EffectiveMeters, tick);
            var p = EffectiveMeters[i];
            var index = Position(tick).Measure;
            var units = (Int128)(index - _firstMeasures[i] + 1) * Resolution * p.Value.Numerator;
            var next = checked(p.AbsTick + (long)((units + p.Value.Denominator - 1) / p.Value.Denominator));
            if (i + 1 < EffectiveMeters.Length) next = Math.Min(next, EffectiveMeters[i + 1].AbsTick);
            yield return new(checked((int)index), tick, next, TickToMs(tick), TickToMs(next),
                p.Value.Numerator, p.Value.Denominator);
            tick = next;
        }
    }
}

public readonly record struct HitFrame(long AbsTick, double TimeMs, byte ButtonMask, ulong TouchMask,
    int FirstHeadIndex, int HeadCount, int DistinctButtonCount, int DistinctTouchCount);

[Flags]
public enum EdgeFlags { None = 0, Bpm = 1, Meter = 2, Width = 4, Clockwise = 8, Counterclockwise = 16,
    Expand = 32, Contract = 64, Touch = 128, Geometry = 256 }
public readonly record struct HitEdge(int FromFrame, int ToFrame, long DeltaTicks, double DeltaMs,
    byte FromMask, byte ToMask, EdgeFlags Flags);

public sealed class Ma2Timeline
{
    public Ma2ClockTimeline Clock { get; }
    public ImmutableArray<Ma2Event> Heads { get; }
    public ImmutableArray<HitFrame> Frames { get; }
    public ImmutableArray<HitEdge> Edges { get; }
    public IEnumerable<Ma2Event> HeadsAt(HitFrame f)
    {
        for (var i = 0; i < f.HeadCount; i++) yield return Heads[f.FirstHeadIndex + i];
    }

    internal Ma2Timeline(Ma2ClockTimeline clock, ImmutableArray<Ma2Event> heads, ImmutableArray<HitFrame> frames,
        ImmutableArray<HitEdge> edges)
    {
        Clock = clock;
        Heads = heads;
        Frames = frames;
        Edges = edges;
    }

    internal Ma2Timeline(Ma2Document doc, List<ChartDiagnostic> diagnostics)
    {
        Clock = new(doc, diagnostics);
        Heads = [.. doc.Events.Where(e => e.IsHead).OrderBy(e => e.AbsTick)];
        var cursor = Clock.CreateCursor();
        var frames = new List<HitFrame>();
        for (var i = 0; i < Heads.Length;)
        {
            var first = i;
            var tick = Heads[i].AbsTick;
            byte buttons = 0;
            ulong touches = 0;
            while (i < Heads.Length && Heads[i].AbsTick == tick)
            {
                var e = Heads[i++];
                if (e.IsTouch) touches |= doc.Touches[e.PayloadIndex].Mask;
                else buttons |= (byte)(1 << e.Position);
            }
            frames.Add(new(tick, cursor.TickToMs(tick), buttons, touches, first, i - first,
                BitOperations.PopCount(buttons), BitOperations.PopCount(touches)));
        }
        Frames = [.. frames];
        Edges = [.. Enumerable.Range(0, Math.Max(0, frames.Count - 1)).Select(i => Edge(i, i + 1))];
    }

    public HitEdge Edge(int from, int to)
    {
        var a = Frames[from];
        var b = Frames[to];
        var flags = EdgeFlags.None;
        if (Crosses(Clock.BpmChanges)) flags |= EdgeFlags.Bpm;
        if (Crosses(Clock.MeterChanges)) flags |= EdgeFlags.Meter;
        if (a.DistinctButtonCount != b.DistinctButtonCount) flags |= EdgeFlags.Width;
        if (a.TouchMask != b.TouchMask) flags |= EdgeFlags.Touch;
        if (a.ButtonMask != b.ButtonMask) flags |= EdgeFlags.Geometry;
        if (a.ButtonMask != 0 && b.ButtonMask != 0)
        {
            Compare(1, EdgeFlags.Clockwise);
            Compare(-1, EdgeFlags.Counterclockwise);
        }
        return new(from, to, b.AbsTick - a.AbsTick, b.TimeMs - a.TimeMs, a.ButtonMask, b.ButtonMask, flags);

        bool Crosses<T>(ImmutableArray<ClockPoint<T>> points)
        {
            var i = Ma2ClockTimeline.IndexAt(points, b.AbsTick);
            return i >= 0 && points[i].AbsTick > a.AbsTick;
        }

        void Compare(int step, EdgeFlags direction)
        {
            var predicted = Ma2Matcher.Rotate(a.ButtonMask, step);
            if (predicted == b.ButtonMask) flags |= direction;
            else if ((predicted & b.ButtonMask) == predicted) flags |= direction | EdgeFlags.Expand;
            else if ((predicted & b.ButtonMask) == b.ButtonMask) flags |= direction | EdgeFlags.Contract;
        }
    }
}
