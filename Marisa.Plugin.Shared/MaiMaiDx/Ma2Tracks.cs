using System.Collections.Immutable;

namespace Marisa.Plugin.Shared.MaiMaiDx;

public sealed record SlideSegmentEvidence(int EventId, int? HeadId, int StartButton, int EndButton, string Shape,
    long WrittenTick, long LaunchTick, long EndTick, int WaitTicks, int ShootTicks,
    double WaitMs, double ShootMs, bool IsBreak, bool IsChain, int? PredecessorId)
{
    public Ma2SlideSegmentSpec Spec => new(StartButton, EndButton, Shape, Shape switch
    {
        "SLL" => Ma2SlideGeometry.NormalizeKey(StartButton - 2),
        "SLR" => Ma2SlideGeometry.NormalizeKey(StartButton + 2),
        _ => null
    });
}

public sealed record SlideTrack(ImmutableArray<SlideSegmentEvidence> Segments, int BranchCount)
{
    public SlideSegmentEvidence Root => Segments[0];
    public long EndTick => Segments[^1].EndTick;
    public int ChainDepth => Segments.Length - 1;
}

public enum IntervalKind { HoldInterval, TouchHoldInterval, SlideWaiting, SlideActive }
public readonly record struct Ma2Interval(int EventId, IntervalKind Kind, long StartTick, long EndTick)
{
    public bool Contains(long tick) => tick < EndTick && (Kind == IntervalKind.SlideWaiting ? tick > StartTick : tick >= StartTick);
    public bool Overlaps(long start, long end) => StartTick < end && EndTick > start && start < end && StartTick < EndTick;
}

// Sorted by start, with a prefix maximum so long holds and waits survive window cuts.
public sealed class IntervalIndex
{
    public ImmutableArray<Ma2Interval> Items { get; }
    private readonly long[] _maxEnd;

    internal IntervalIndex(IEnumerable<Ma2Interval> items)
    {
        Items = [.. items.OrderBy(x => x.StartTick)];
        _maxEnd = new long[Items.Length];
        for (var i = 0; i < Items.Length; i++)
            _maxEnd[i] = Math.Max(i == 0 ? 0 : _maxEnd[i - 1], Items[i].EndTick);
    }

    public IEnumerable<Ma2Interval> At(long tick) => Overlapping(tick, checked(tick + 1)).Where(x => x.Contains(tick));

    public IEnumerable<Ma2Interval> Overlapping(long start, long end, IntervalKind? kind = null)
    {
        int lo = 0, hi = Items.Length;
        while (lo < hi)
        {
            var mid = lo + (hi - lo) / 2;
            if (_maxEnd[mid] <= start) lo = mid + 1;
            else hi = mid;
        }
        for (var i = lo; i < Items.Length && Items[i].StartTick < end; i++)
            if ((kind == null || Items[i].Kind == kind) && Items[i].Overlaps(start, end)) yield return Items[i];
    }
}

public sealed record WaitInterference(Ma2Event Head, bool SameKey, bool PathCross);

public sealed class Ma2Tracks
{
    private readonly Ma2Document _doc;
    public ImmutableArray<SlideSegmentEvidence> Segments { get; }
    public ImmutableArray<SlideTrack> Slides { get; }
    public IntervalIndex Intervals { get; }

    internal Ma2Tracks(Ma2Document doc, ImmutableArray<SlideTrack> tracks, ImmutableArray<Ma2Interval> intervals)
    {
        _doc = doc;
        Slides = tracks;
        Intervals = new(intervals);
        Segments = [.. tracks.SelectMany(t => t.Segments).OrderBy(x => x.EventId)];
    }

    internal Ma2Tracks(Ma2Document doc, List<ChartDiagnostic> diagnostics)
    {
        _doc = doc;
        var intervals = new List<Ma2Interval>();
        var stars = doc.Events.Where(e => e.Kind == Ma2EventKind.Star).ToLookup(e => (e.AbsTick, e.Button));
        var segments = new List<SlideSegmentEvidence>();
        foreach (var e in doc.Events)
        {
            if (e.Kind is Ma2EventKind.Hold or Ma2EventKind.TouchHold)
                intervals.Add(new(e.EventId, e.IsTouch ? IntervalKind.TouchHoldInterval : IntervalKind.HoldInterval,
                    e.AbsTick, e.AbsTick + e.DurationTicks));
            if (e.Kind != Ma2EventKind.Slide) continue;
            var p = doc.Slides[e.PayloadIndex];
            var launch = e.AbsTick + p.WaitTicks;
            var end = launch + p.ShootTicks;
            int? head = null;
            if (!e.IsChain)
            {
                var candidates = stars[(e.AbsTick, e.Button)].ToArray();
                if (candidates.Length == 1) head = candidates[0].EventId;
                else Report(candidates.Length == 0 ? "missing_head" : "multiple_heads", e.EventId, candidates.Select(x => x.EventId));
            }
            if (p.WaitTicks > 0) intervals.Add(new(e.EventId, IntervalKind.SlideWaiting, e.AbsTick, launch));
            intervals.Add(new(e.EventId, IntervalKind.SlideActive, launch, end));
            segments.Add(new(e.EventId, head, e.Button, p.EndButton, p.Shape, e.AbsTick, launch, end,
                p.WaitTicks, p.ShootTicks, doc.Clock.SpanMs(e.AbsTick, p.WaitTicks), doc.Clock.SpanMs(launch, p.ShootTicks),
                e.IsBreak, e.IsChain, null));
        }
        Intervals = new(intervals);

        Slides = Connect(segments, Report);
        Segments = [.. Slides.SelectMany(t => t.Segments).OrderBy(x => x.EventId)];
        return;

        void Report(string code, int id, IEnumerable<int> candidates) => diagnostics.Add(new(code,
            doc.Events[id].SourceLine, $"event {id}, candidates [{string.Join(",", candidates)}]", Ma2Domain.Slides));
    }

    internal static ImmutableArray<SlideTrack> Connect(List<SlideSegmentEvidence> segments,
        Action<string, int, IEnumerable<int>>? report = null)
    {
        var ends = segments.Where(s => s.EndTick > s.WrittenTick).ToLookup(s => (s.EndTick, s.EndButton));
        var branches = segments.Where(s => !s.IsChain).ToLookup(s => (s.WrittenTick, s.StartButton));
        var next = new Dictionary<int, SlideSegmentEvidence>();
        var linked = new HashSet<int>();
        foreach (var g in segments.Where(s => s.IsChain).GroupBy(s => (s.WrittenTick, s.StartButton)))
        {
            var parents = ends[g.Key].ToArray();
            if (parents.Length != 1 || g.Count() != 1)
            {
                foreach (var s in g)
                    report?.Invoke(parents.Length switch { 0 => "orphan_chain", 1 => "ambiguous_successor", _ => "ambiguous_predecessor" },
                        s.EventId, parents.Select(x => x.EventId));
                continue;
            }
            var child = g.Single();
            next.Add(parents[0].EventId, child);
            linked.Add(child.EventId);
        }

        var tracks = new List<SlideTrack>();
        foreach (var root in segments.Where(s => !linked.Contains(s.EventId)))
        {
            var path = new List<SlideSegmentEvidence> { root };
            while (next.TryGetValue(path[^1].EventId, out var child))
                path.Add(child with { HeadId = root.HeadId, PredecessorId = path[^1].EventId });
            tracks.Add(new([.. path], root.IsChain ? 0 : branches[(root.WrittenTick, root.StartButton)].Count()));
        }
        return [.. tracks];
    }

    // At most 13 official shapes x 8 starts x 8 ends. Sampling the same geometry per note is costly.
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<Ma2SlideSegmentSpec, HashSet<string>> FirstSensors = new();

    public IEnumerable<WaitInterference> DuringWait(SlideSegmentEvidence slide)
    {
        if (slide.WaitTicks <= 0) yield break;
        var heads = _doc.Timeline.Heads;
        int lo = 0, hi = heads.Length;
        while (lo < hi)
        {
            var mid = lo + (hi - lo) / 2;
            if (heads[mid].AbsTick <= slide.WrittenTick) lo = mid + 1;
            else hi = mid;
        }
        HashSet<string>? first = null;
        for (var i = lo; i < heads.Length && heads[i].AbsTick < slide.LaunchTick; i++)
        {
            var e = heads[i];
            var sensor = e.IsTouch ? _doc.KeyName(e) : "A" + e.Button;
            first ??= FirstSensors.GetOrAdd(slide.Spec, static spec => Ma2SlideGeometry.DerivePaths(spec)
                .SelectMany(p => p.SensorOrder.Skip(1).Take(2)).ToHashSet());
            var same = sensor == "A" + slide.StartButton;
            yield return new(e, same, !same && first.Contains(sensor));
        }
    }
}
