using static MaiPlay.Core.ContactTrajectoryCompiler;

namespace MaiPlay.Core;

internal static partial class SlowSlide
{
    // 两条队列可以由同一对手势一起推进。按实际共划距离留时间，不要求够走两条完整轨道。
    internal static HandPlan PrepareCircles(HandPlan plan, HumanMotionModel model, CancellationToken token)
    {
        var linked = LinkedSlides(plan);
        var slides = plan.Chart.Notes.Where(n => n.Kind == NoteKind.Slide);
        foreach (var group in slides.GroupBy(n => Math.Round(n.EndTime, 7)))
        {
            if (group.Count() != 2 || group.Any(n => linked.Contains(n.Id) || n.IsHeadless ||
                n.SlidePath!.Segments.Count != 1)) continue;
            var a = group.First();
            var b = group.Last();
            var p = a.SlidePath!.Segments[0];
            var q = b.SlidePath!.Segments[0];
            var start = Math.Max(a.SlideStartTime, b.SlideStartTime);
            var step = PatternAnalyzer.ButtonStep(p.End, q.End);
            var inner = p.Shape is "p" or "q" && q.Shape is "p" or "q" &&
                FullInnerRing(p) && FullInnerRing(q);
            var rim = Math.Abs(step) == 1 && LongArc(p) && LongArc(q) &&
                (p.Start == p.End && q.Start == q.End || p.Start == q.End && q.Start == p.End) &&
                SlidePath.GetTemplate(p).Mirror != SlidePath.GetTemplate(q).Mirror;
            if (!inner && !rim || a.EndPosition == b.EndPosition) continue;

            token.ThrowIfCancellationRequested();
            var ids = new HashSet<int> { a.Id, b.Id };
            var radiusTime = model.Geometry.JudgementRadiusMillimeters / model.PreparationSpeed;
            var left = SlidePath.ButtonPosition(p.End).X < SlidePath.ButtonPosition(q.End).X ? a : b;
            var right = left == a ? b : a;
            var actions = new List<PlannedStroke>();
            var routes = new Dictionary<int, Split>();
            foreach (var hand in new[] { HandSide.Left, HandSide.Right })
            {
                var note = hand == HandSide.Left ? left : right;
                var segment = note.SlidePath!.Segments[0];
                var table = SlideJudgeTables.Get(SlidePath.GetTemplate(segment).Name);
                var judge = note.EndTime - table.TailConstant * note.Duration;
                var split = inner
                    ? PressInner(hand, note, start, judge, radiusTime, p.Shape == q.Shape && note == b)
                    : ReturnOnRim(segment, note == a ? -step : step, start, judge, radiusTime);
                routes.Add(note.Id, split);
                actions.Add(new(note.Id, hand, split.Prefix[0].Time, split.Free, InputChannel.Touch, HandTechnique.Slide)
                    { Method = "slide-prepare" });
                actions.Add(new(note.Id, hand, split.Resume, split.Tail[^1].Time, InputChannel.Touch, HandTechnique.Slide)
                    { Method = "slide-resume" });
            }
            var free = routes.Values.Max(r => r.Free);
            var resume = routes.Values.Min(r => r.Resume);
            if (resume - free < model.PreferredStrikeIntervalSeconds) continue;
            // 两次落手分别接回原轨迹，保留等待期间已有的击打。
            var keep = plan.Strokes.Where(s => !ids.Contains(s.NoteId)).ToArray();
            var tracks = new Dictionary<HandSide, HandTrack>();
            foreach (var prefix in actions.Where(s => s.Method == "slide-prepare"))
            {
                var hand = prefix.Hand;
                var split = routes[prefix.NoteId];
                var old = plan.Strokes.Where(s => ids.Contains(s.NoteId) && s.Hand == hand).ToArray();
                var track = Insert(plan.Replay.TrackFor(hand), hand, keep, old, split.Prefix, model);
                if (track == null || Insert(track, hand, keep.Append(prefix), [], split.Tail, model) is not { } joined)
                    break;
                tracks.Add(hand, joined);
            }
            if (tracks.Count != 2) continue;
            var lastPress = actions.First(s => s.End == free);
            var firstTail = actions.First(s => s.Start == resume);
            Reassign(plan, lastPress, firstTail, [.. keep, .. actions], tracks, actions, model, token);
            if (!TechniqueVerification.SelfContained(plan, actions.Select(s => s.NoteId).ToHashSet())) continue;
            bool Waiting(IReadOnlyList<SlideTrace> trace) => routes.All(pair =>
                pair.Value.WaitsForTail(pair.Key, trace, free) &&
                trace.LastOrDefault(t => t.NoteId == pair.Key && t.Time < resume)?.RemainingAreas == (inner ? 1 : 2));
            plan = Verify(plan, tracks.Values, actions, Math.Min(a.Time, b.Time), a.EndTime, model, token, Waiting) ?? plan;
        }
        return plan;

        static bool FullInnerRing(SlideSegment s) => s.Start == s.End ||
            SlideJudgeTables.Get(SlidePath.GetTemplate(s).Name).Queues[0].Length - 2 >= 8;

        static bool LongArc(SlideSegment s) => s.Shape is "<" or ">" &&
            SlidePath.GetTemplate(s).Name is "circle1" or "circle8";
    }

    // 两掌分居 C 两侧，沿纵向展掌向内短按。同向绕圈时错开一掌的落点时刻，
    // 两掌在屏上有短暂重合，松手后只剩最外面的 A 区。
    private static Split PressInner(HandSide hand, ChartNote note, double start, double judge,
        double radiusTime, bool second)
    {
        var side = hand == HandSide.Left ? -1 : 1;
        var position = new ChartPoint((SlidePath.TouchPosition("B1").DistanceTo(default) + PalmRadius) / 2 * side, 0);
        var down = start + (second ? Pulse : 0);
        var axis = new ChartPoint(0, -1);
        var prefix = ContactFrames([new(down, position, axis), new(down + 2 * Pulse, position, axis)], InputChannel.Touch, 0);
        var tip = SlidePath.TouchPosition("A" + note.EndPosition);
        var edge = ChartPoint.Lerp(tip, default, PalmRadius / tip.DistanceTo(default));
        var tail = ContactFrames([new(judge - 2 * Step, edge), new(judge + PalmRadius * radiusTime, tip)], InputChannel.Touch, 0);
        return new(prefix, tail);
    }

    // 相邻起点的反向长弧。按尾区分手，在各自一侧滑到对面。
    // 互换起尾的长弧和相向起步的整圈都比背向起步的整圈少回一格。
    private static Split ReturnOnRim(SlideSegment segment, int outward, double start, double judge, double radiusTime)
    {
        var radius = SlidePath.TouchPosition("A1").DistanceTo(default);
        var angle = Math.PI / 4;
        var beat = radius * angle * radiusTime;
        var direction = SlidePath.GetTemplate(segment).Mirror ? -1 : 1;
        var back = segment.Start == segment.End && direction == outward ? 2 : 1;
        ChartPoint At(double steps) => SlidePath.Polar((segment.End - 2.5 + outward * steps) * angle, radius);
        var points = new List<ContactPoint>();
        Sweep(0, 3, start);
        Sweep(3, 3 - back, points[^1].Time);
        var prefix = ContactFrames(points.ToArray(), InputChannel.Touch, 0);
        points.Clear();
        Sweep(1, 0, judge - beat);
        return new(prefix, ContactFrames(points.ToArray(), InputChannel.Touch, 0));

        void Sweep(int from, int to, double time)
        {
            // 平滑起停，峰速等于预划速度，折返点切向速度为零。
            var duration = 1.5 * beat * Math.Abs(to - from);
            var count = (int)Math.Ceiling(duration / Step);
            for (var i = points.Count == 0 ? 0 : 1; i <= count; i++)
            {
                var u = (double)i / count;
                points.Add(new(time + duration * u, At(from + (to - from) * u * u * (3 - 2 * u))));
            }
        }
    }
}
