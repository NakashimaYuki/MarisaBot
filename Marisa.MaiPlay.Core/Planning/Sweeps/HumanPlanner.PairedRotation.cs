using static MaiPlay.Core.ContactTrajectoryCompiler;

namespace MaiPlay.Core;

public static partial class HumanPlanner
{
    // 对径同向双扫不能只按起点分左右。让扫程中点的两手打开，避免两臂在交叉后继续同向拧一圈。
    private static HandPlan UnwindPairedSweeps(HandPlan plan, HumanMotionModel model, CancellationToken token)
    {
        var rows = plan.Chart.Notes.Where(n => n.Kind != NoteKind.Slide).GroupBy(n => n.Time)
            .OrderBy(g => g.Key).Select(g => g.ToArray()).ToArray();
        static bool Opposite(ChartNote[] row) => row is [var a, var b] && Math.Abs(a.StartPosition - b.StartPosition) == 4;
        static int Step(ChartNote a, ChartNote b) => PatternAnalyzer.ButtonStep(a.StartPosition, b.StartPosition);
        for (var i = 0; i < rows.Length; i++)
        {
            if (!Opposite(rows[i])) continue;
            var lane = new List<ChartNote>();
            var other = new List<ChartNote>();
            var direction = 0;
            for (var j = i; j < rows.Length && Opposite(rows[j]) &&
                 rows[j].All(n => n is { Kind: NoteKind.Tap, IsStar: false }); j++)
            {
                var row = rows[j];
                var next = row[0];
                if (j > i)
                {
                    if (next.Time - lane[^1].Time > HumanMotionModel.FastSweepIntervalSeconds) break;
                    if (Math.Abs(Step(lane[^1], next)) != 1) next = row[1];
                    var step = Step(lane[^1], next);
                    if (Math.Abs(step) != 1 || direction != 0 && direction != step) break;
                    direction = step;
                }
                lane.Add(next);
                other.Add(next == row[0] ? row[1] : row[0]);
            }
            // 超过一圈需要另找接力点。短于半圈时保留原来的局部分手。
            if (lane.Count < 5) continue;
            var first = i;
            i += lane.Count - 1;
            if (lane.Count > 9) continue;
            var middle = SlidePath.ButtonPosition(lane[0].StartPosition);
            var angle = Math.Atan2(middle.Y, middle.X) + (lane.Count - 1) * direction * Math.PI / 8;
            if (Math.Cos(angle) > 0) (lane, other) = (other, lane);
            var ids = lane.Concat(other).Select(n => n.Id).ToHashSet();
            var old = plan.Strokes.Where(s => ids.Contains(s.NoteId)).ToArray();
            if (old.Length != ids.Count || old.Any(s => s.Channel != InputChannel.Button) ||
                old.Count(s => s.SweepFromNoteId != null) != ids.Count - 2 ||
                old.Any(s => s.NoteId == lane[0].Id && s.Hand == HandSide.Left)) continue;
            token.ThrowIfCancellationRequested();

            // 同位长按引导下一圈。交互的末两键也分别顺着原方向送到长按，松手后原位再起。
            var lead = first;
            if (first > 0 && Opposite(rows[first - 1]) && rows[first - 1].All(n => n.Kind == NoteKind.Hold &&
                (n.StartPosition == lane[0].StartPosition || n.StartPosition == other[0].StartPosition) &&
                lane[0].Time >= n.EndTime + PlaybackSession.LogicStep && lane[0].Time - n.EndTime <= n.Duration))
            {
                lead--;
                // 对径双押沿同一方向接入时，前一对也要顺着原手走，不能在两拍之间横穿盘面。
                if (lead >= 2 && Opposite(rows[lead - 2]) && Opposite(rows[lead - 1]) &&
                    rows[lead][0].Time - rows[lead - 1][0].Time <= 2 * model.PreferredStrikeIntervalSeconds &&
                    rows[lead - 1].All(n => n is { Kind: NoteKind.Hold or NoteKind.Tap, IsStar: false } &&
                        Math.Max(n.EndTime, n.Time + Pulse) < rows[lead][0].Time &&
                        rows[lead].Any(h => Step(n, h) == -direction) &&
                        rows[lead - 2].Any(t => Step(t, n) == -direction &&
                            Math.Abs(n.Time - t.Time - (rows[lead][0].Time - n.Time)) <= PlaybackSession.LogicStep)))
                    lead--;
                else if (lead >= 2 && rows[lead - 2] is [var a] && rows[lead - 1] is [var b] &&
                    a is { Kind: NoteKind.Tap, IsStar: false } && b is { Kind: NoteKind.Tap, IsStar: false } &&
                    b.Time - a.Time <= model.PreferredStrikeIntervalSeconds &&
                    rows[lead][0].Time - b.Time <= model.PreferredStrikeIntervalSeconds &&
                    rows[lead][0].Time - b.Time > Pulse &&
                    Math.Abs(a.StartPosition - b.StartPosition) == 4 &&
                    rows[lead].Any(n => Step(a, n) == -direction)) lead -= 2;
            }
            var approach = rows[lead..first].SelectMany(r => r).ToArray();
            ids.UnionWith(approach.Select(n => n.Id));
            if (!TechniqueVerification.SelfContained(plan, ids)) continue;
            var strokes = new List<PlannedStroke>();
            var tracks = TechniqueVerification.Join(plan, ids, h =>
            {
                var line = h == HandSide.Left ? lane : other;
                var frames = new List<HandFrame>();
                foreach (var n in approach)
                {
                    var step = n.Time == rows[first - 1][0].Time ? 0 : -direction;
                    if (Step(n, line[0]) != step) continue;
                    var point = SlidePath.ButtonPosition(n.StartPosition, CabinetGeometry.ButtonRadius);
                    var end = Math.Max(n.EndTime, n.Time + Pulse);
                    frames.Add(new(n.Time, point, Fingers(point, InputChannel.Button)));
                    frames.Add(new(end, point, []));
                    strokes.Add(new(n.Id, h, n.Time, end, InputChannel.Button));
                }
                frames.AddRange(ScreenSweep(line.ToArray(), line.Count, direction, h, strokes, "paired-rotation")!);
                return frames;
            }, model);
            if (tracks == null || strokes.Count != ids.Count) continue;
            var candidate = TechniqueVerification.Replace(plan, tracks, strokes, model, token);
            if (candidate != null && !TechniqueVerification.LessOverlap(candidate, plan,
                rows[lead][0].Time - PlayerMotion.FocusWindow, lane[^1].Time + PlayerMotion.FocusWindow))
                plan = candidate;
        }
        return plan;
    }
}
