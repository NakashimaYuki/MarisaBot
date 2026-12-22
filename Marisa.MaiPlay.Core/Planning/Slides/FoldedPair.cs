using static MaiPlay.Core.ContactTrajectoryCompiler;

namespace MaiPlay.Core;

// 反向双轨在同一折点汇合。手各守原侧，借另一手回程带走后半段，再连续接入下一对轨道。
internal static class FoldedPair
{
    private const double Epsilon = 1e-8;

    internal static HandPlan Improve(HandPlan plan, HumanMotionModel model, CancellationToken token)
    {
        foreach (var error in plan.Errors)
        {
            var n = error.Note;
            if (n.SlidePath?.Segments is not [{ Shape: "V" }] || !plan.Errors.Any(e => e.Note.Id == n.Id)) continue;
            var first = Pair(n.SlideStartTime);
            if (first.Length != 2 || !Reverse(first)) continue;
            var second = Pair(n.EndTime);
            if (second.Length != 2) continue;
            var repeat = Reverse(second);
            if (!repeat && !MeetingArcs(second)) continue;
            if (second[0].StartPosition != first[0].StartPosition || second[1].StartPosition != first[1].StartPosition) continue;
            token.ThrowIfCancellationRequested();
            var hands = new Dictionary<HandSide, HandFrame[]>();
            var strokes = new List<PlannedStroke>();
            for (var side = 0; side < 2; side++)
            {
                var hand = side == 0 ? HandSide.Left : HandSide.Right;
                var a = first[side];
                var b = second[side];
                var start = SlidePath.ButtonPosition(a.StartPosition);
                var before = plan.Strokes.LastOrDefault(s => s.Hand == hand && s.Start < a.SlideStartTime + Pulse);
                var travel = (CabinetGeometry.ButtonRadius - 1) * model.Geometry.JudgementRadiusMillimeters /
                    model.PreferredSpeedMillimetersPerSecond;
                var begin = Math.Max(a.SlideStartTime, (before?.End ?? a.SlideStartTime) + travel);
                var points = new List<ContactPoint> { new(begin, start) };
                var clearance = model.HandBodyRadiusMillimeters / model.Geometry.JudgementRadiusMillimeters;
                void Turn(ChartNote slide)
                {
                    var via = SlidePath.ButtonPosition(slide.SlidePath!.Segments[0].Via);
                    var bend = ChartPoint.Lerp(via, start, clearance);
                    points.Add(new(slide.SlideStartTime + slide.Duration / 2, bend));
                    points.Add(new(slide.EndTime, start));
                }
                if (begin >= a.SlideStartTime + a.Duration / 2) break;
                Turn(a);
                if (repeat) Turn(b);
                else
                {
                    var path = b.SlidePath!;
                    var partner = second[1 - side].SlidePath!;
                    var pivot = .5 * (1 - Math.PI / 2 / path.Length);
                    var stop = pivot - Math.Sqrt(2) * clearance / path.Length;
                    // 两条等长反向弧在半程前相遇。两手在交点前折返，再顺另一条弧走完。
                    // 共用末区时让一手晚到两个手掌直径的行程，防止两掌同时压到终点。
                    var extra = side == 0 ? 4 * clearance * b.Duration / path.Length : 0;
                    var count = (int)Math.Ceiling(b.Duration * PlaybackSession.LogicHz);
                    for (var k = 1; k <= count; k++)
                    {
                        var t = (double)k / count;
                        var pos = t < 2 * pivot ? path.PointAt(Math.Min(stop, pivot - Math.Abs(t - pivot))) :
                            partner.PointAt(t);
                        points.Add(new(b.SlideStartTime + t * (b.Duration + extra), pos));
                    }
                }
                hands.Add(hand, ContactFrames(points.ToArray(), InputChannel.Touch, 0));
                strokes.Add(new(a.Id, hand, begin, a.EndTime, InputChannel.Touch, HandTechnique.Slide) { Method = "folded-pair" });
                strokes.Add(new(b.Id, hand, a.EndTime, points[^1].Time, InputChannel.Touch, HandTechnique.Slide) { Method = "folded-pair" });
            }
            if (hands.Count != 2) continue;
            var ids = strokes.Select(s => s.NoteId).ToHashSet();
            var tracks = TechniqueVerification.Join(plan, ids, h => hands[h], model);
            if (tracks != null) plan = TechniqueVerification.Replace(plan, tracks, strokes, model, token) ?? plan;
        }
        return plan;

        ChartNote[] Pair(double start) => plan.Chart.Notes.Where(n => n.Kind == NoteKind.Slide &&
                Math.Abs(n.SlideStartTime - start) < Epsilon)
            .OrderBy(n => SlidePath.ButtonPosition(n.StartPosition).X).ToArray();

        static bool Reverse(ChartNote[] pair) =>
            pair[0].SlidePath!.Segments is [{ Shape: "V" } a] && pair[1].SlidePath!.Segments is [{ Shape: "V" } b] &&
            a.Via == b.Via && a.Start == b.End && a.End == b.Start && Math.Abs(a.Start - b.Start) == 4 &&
            Math.Abs(pair[0].Duration - pair[1].Duration) < Epsilon;

        static bool MeetingArcs(ChartNote[] pair) =>
            pair[0].SlidePath!.Segments is [{ Shape: "<" or ">" }] && pair[1].SlidePath!.Segments is [{ Shape: "<" or ">" }] &&
            pair[0].EndPosition == pair[1].EndPosition && pair[0].SlidePath!.Length > Math.PI &&
            Math.Abs(pair[0].SlidePath!.Length - pair[1].SlidePath!.Length) < Epsilon &&
            Math.Abs(pair[0].Duration - pair[1].Duration) < Epsilon;
    }
}
