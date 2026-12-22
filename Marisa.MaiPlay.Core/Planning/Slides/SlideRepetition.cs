using static MaiPlay.Core.ContactTrajectoryCompiler;

namespace MaiPlay.Core;

// 同位复打正好落在起滑拍时，沿起点 A 区入滑，保留一个按下沿。
internal static class SlideRepetition
{
    internal static HandPlan Improve(HandPlan plan, HumanMotionModel model, CancellationToken token)
    {
        if (plan.IsSolved) return plan;
        var slides = plan.Chart.Notes.Where(n => n.SlidePath is { IsWifi: false }).OrderBy(n => n.SlideStartTime).ToArray();
        foreach (var group in slides.GroupBy(n => n.StartPosition))
        {
            var rows = group.GroupBy(n => Math.Round(n.SlideStartTime, 7)).Select(g => g.ToArray()).ToArray();
            ChartNote? Head(int index) => plan.Chart.Notes.FirstOrDefault(t => t.Kind == NoteKind.Tap &&
                t.StartPosition == group.Key && Math.Abs(t.Time - rows[index][0].SlideStartTime) < 1e-7);
            for (var i = 0; i < rows.Length; i++)
            {
                if (Head(i) == null) continue;
                var first = i;
                while (i + 1 < rows.Length && rows[i].All(n =>
                    n.EndTime <= rows[i + 1][0].SlideStartTime + 1e-7 &&
                    rows[i + 1][0].SlideStartTime - n.EndTime <= n.Duration + 1e-7) && Head(i + 1) != null) i++;
                var run = rows[first..(i + 1)].SelectMany(r => r).ToArray();
                var heads = Enumerable.Range(first, i - first + 1).Select(k => Head(k)!).ToArray();
                var ids = run.Concat(heads).Select(n => n.Id).ToHashSet();
                if (!plan.Errors.Any(e => ids.Contains(e.Note.Id)) || !TechniqueVerification.SelfContained(plan, ids) ||
                    plan.Diagnostics!.SlideConnections.Any(c => ids.Contains(c.PreviousId) || ids.Contains(c.NextId))) continue;
                token.ThrowIfCancellationRequested();
                var strokes = new List<PlannedStroke>();
                var coverage = new List<CoveredDemand>();
                var left = new List<HandFrame>();
                var right = new List<HandFrame>();
                var origin = SlidePath.ButtonPosition(group.Key);
                var axis = new ChartPoint(-origin.Y, origin.X);
                double Side(ChartNote n)
                {
                    var p = n.SlidePath!.PointAt(.5);
                    return p.X * axis.X + p.Y * axis.Y;
                }
                if (run.Length == heads.Length && run.Length >= 2 && run.All(n => n.SlidePath!.Segments is [{ Shape: "-" }]) &&
                    run.Zip(run.Skip(1)).All(pair => Side(pair.First) * Side(pair.Second) < 0))
                {
                    // 交替扇形直星。收尾后给同手回到起点留出路程，末条可以完整送出。
                    var firstHand = run[0].SlidePath!.PointAt(1).X < run[1].SlidePath!.PointAt(1).X
                        ? HandSide.Left : HandSide.Right;
                    for (var j = 0; j < run.Length; j++)
                    {
                        var n = run[j];
                        var hand = j % 2 == 0 ? firstHand : firstHand == HandSide.Left ? HandSide.Right : HandSide.Left;
                        // 两拍内要划出再回到起点，预留半拍换向，两程平分余下时间。
                        var duration = j == run.Length - 1 ? n.Duration : n.Duration * .75;
                        Draw(n, hand, SlidePoints(n, duration));
                        coverage.Add(new(heads[j].Id, [n.Id]));
                    }
                }
                else if (run.Length == 3 && heads.Length == 2 && rows[first].Length == 2 &&
                    run[0].SlidePath!.Segments is [{ Shape: "<" or ">" }] &&
                    run[1].SlidePath!.Segments is [{ Shape: "<" or ">" }] && Side(run[0]) * Side(run[1]) < 0 &&
                    run[2].SlidePath!.Segments is [{ Shape: "-" }])
                {
                    // 分叉在起点两侧同步打开，下一拍由空出来的一手回到起点下拉。
                    var gap = Math.Max(model.HandBodyRadiusMillimeters / model.Geometry.JudgementRadiusMillimeters,
                        PalmRadius * Math.Sqrt(2));
                    foreach (var n in rows[first])
                    {
                        var sign = Math.Sign(Side(n));
                        var points = SlidePoints(n, n.Duration);
                        for (var j = 0; j < points.Length; j++)
                        {
                            var p = points[j].Position;
                            var offset = sign * Math.Max(0, gap - sign * (p.X * axis.X + p.Y * axis.Y));
                            points[j] = points[j] with { Position = new(p.X + offset * axis.X, p.Y + offset * axis.Y) };
                        }
                        Draw(n, sign * axis.X < 0 ? HandSide.Left : HandSide.Right, points);
                    }
                    var line = run[2];
                    Draw(line, origin.X < 0 ? HandSide.Left : HandSide.Right, SlidePoints(line, line.Duration));
                    coverage.Add(new(heads[0].Id, [run[0].Id, run[1].Id]));
                    coverage.Add(new(heads[1].Id, [line.Id]));
                }
                else continue;
                if (left.Count == 0 || right.Count == 0 ||
                    left.Zip(left.Skip(1)).Any(p => p.First.Time >= p.Second.Time) ||
                    right.Zip(right.Skip(1)).Any(p => p.First.Time >= p.Second.Time)) continue;
                var tracks = TechniqueVerification.Join(plan, ids, h => h == HandSide.Left ? left : right, model);
                if (tracks != null)
                    plan = TechniqueVerification.Replace(plan, tracks, strokes, model, token, replaced: ids, covered: coverage) ?? plan;

                void Draw(ChartNote n, HandSide hand, ContactPoint[] points)
                {
                    (hand == HandSide.Left ? left : right).AddRange(ContactFrames(points, InputChannel.Touch, 0));
                    strokes.Add(new(n.Id, hand, points[0].Time, points[^1].Time, InputChannel.Touch, HandTechnique.Slide)
                        { Method = "slide-repetition" });
                }
            }
        }
        return plan;
    }
}
