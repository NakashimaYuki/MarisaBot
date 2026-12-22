using static MaiPlay.Core.ContactTrajectoryCompiler;

namespace MaiPlay.Core;

/// <summary>从外圈穿过内圈回到另一侧的引导线。连续多笔一起分手，保留每一拍的过区顺序。</summary>
internal static class TouchLines
{
    private sealed record Line(ChartNote[][] Rows, ChartPoint[] Points);

    internal static HandPlan Improve(HandPlan plan, HumanMotionModel model, CancellationToken token)
    {
        if (plan.Chart.Notes.Count(n => n.Kind == NoteKind.Touch) < 4) return plan;
        var rows = plan.Chart.Notes.Where(n => n.Kind != NoteKind.Slide).GroupBy(n => n.Time)
            .OrderBy(g => g.Key).Select(g => g.ToArray()).ToArray();
        var gap = model.PreferredStrikeIntervalSeconds;
        bool Outer(int i) => rows[i].Length <= 2 && rows[i].All(n => n.Kind == NoteKind.Touch && n.TouchArea[0] is 'A' or 'D');
        bool Close(int i) => rows[i][0].Time - rows[i - 1][0].Time <= gap;
        var lines = new List<Line>();
        for (var i = 0; i + 3 < rows.Length; i++)
        {
            if (!Outer(i)) continue;
            var j = i + 1;
            while (j < rows.Length && Close(j) && rows[j] is [{ Kind: NoteKind.Touch } n] && n.TouchArea[0] is 'B' or 'E' or 'C') j++;
            if (j - i < 3 || j == rows.Length || !Close(j) || !Outer(j) || rows[j].Length > 1) continue;
            var section = rows[i..(j + 1)];
            var points = section.Select(r => r.Length == 1 ? TouchCentre(r[0].TouchArea) :
                ChartPoint.Lerp(TouchCentre(r[0].TouchArea), TouchCentre(r[1].TouchArea), .5)).ToArray();
            // 每一步都沿首尾方向前进，允许触区中心偏离直线，但不把绕圈、折返或原地簇当作线。
            var span = points[0].DistanceTo(points[^1]);
            var length = points.Zip(points.Skip(1), (a, b) => a.DistanceTo(b)).Sum();
            if (span <= 2 * PalmHalfLength || length - span > PalmRadius ||
                points.Zip(points.Skip(1)).Any(p => (p.Second.X - p.First.X) * (points[^1].X - points[0].X)
                    + (p.Second.Y - p.First.Y) * (points[^1].Y - points[0].Y) <= 0)) continue;
            if (lines.Count > 0 && rows[i][0].Time - lines[^1].Rows[^1][0].Time > gap)
            {
                plan = Sweep(plan, lines, model, token) ?? plan;
                lines.Clear();
            }
            lines.Add(new(section, points));
            i = j;
        }
        return lines.Count == 0 ? plan : Sweep(plan, lines, model, token) ?? plan;
    }

    private static HandPlan? Sweep(HandPlan plan, List<Line> lines, HumanMotionModel model, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var ids = lines.SelectMany(l => l.Rows).SelectMany(r => r).Select(n => n.Id).ToHashSet();
        if (!TechniqueVerification.SelfContained(plan, ids)) return null;
        var left = new List<HandFrame>();
        var right = new List<HandFrame>();
        var strokes = new List<PlannedStroke>();
        var covered = new List<CoveredDemand>();
        foreach (var (rows, points) in lines)
        {
            var hand = points[0].X < 0 ? HandSide.Left : HandSide.Right;
            var frames = hand == HandSide.Left ? left : right;
            var path = new List<ContactPoint>();
            for (var k = 0; k < rows.Length; k++)
            {
                var n = rows[k][0];
                if (rows[k].Length == 2) covered.Add(new(rows[k][1].Id, [n.Id]));
                path.Add(new(n.Time, points[k]));
                var end = k + 1 < rows.Length ? rows[k + 1][0].Time : n.Time + Pulse;
                strokes.Add(new(n.Id, hand, n.Time, end, InputChannel.Touch, HandTechnique.Rotation)
                    { Method = "touch-line", SweepFromNoteId = k == 0 ? null : rows[k - 1][0].Id });
            }
            path.Add(new(strokes[^1].End, points[^1]));
            frames.AddRange(ContactFrames(path.ToArray(), InputChannel.Touch, 0, ContactProfile.Fingertips));
        }
        var tracks = TechniqueVerification.Join(plan, ids, h => h == HandSide.Left ? left : right, model);
        return tracks == null ? null : TechniqueVerification.Replace(plan, tracks, strokes, model, token, replaced: ids, covered: covered);
    }
}
