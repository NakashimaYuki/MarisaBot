using static MaiPlay.Core.ContactTrajectoryCompiler;

namespace MaiPlay.Core;

/// <summary>两列 E 区向两侧展开时，顺着同一条弧线把外圈按键一起扫走。</summary>
internal static class TouchSweep
{
    internal static HandPlan Improve(HandPlan plan, HumanMotionModel model, CancellationToken token)
    {
        if (!plan.Errors.Any(e => e.Note.Kind is NoteKind.Tap or NoteKind.Touch)) return plan;
        var rows = plan.Chart.Notes.Where(n => n.Kind != NoteKind.Slide).GroupBy(n => n.Time)
            .OrderBy(g => g.Key).Select(g => g.ToArray()).ToArray();
        static int E(ChartNote n) => n.TouchArea[1] - '0';
        static bool Pair(ChartNote[] row) => row.Count(n => n is { Kind: NoteKind.Touch, TouchArea: ['E', _] }) == 2 &&
            row.Count(n => n is { Kind: NoteKind.Tap, IsStar: false }) == row.Length - 2 && row.Length is 3 or 4;

        for (var i = 0; i + 1 < rows.Length; i++)
        {
            if (!Pair(rows[i])) continue;
            var first = rows[i].Where(n => n.Kind == NoteKind.Touch).ToArray();
            var step = PatternAnalyzer.ButtonStep(E(first[0]), E(first[1]));
            if (Math.Abs(step) != 1) continue;
            var clockwise = E(first[step > 0 ? 1 : 0]);
            var backward = E(first[step > 0 ? 0 : 1]);
            var lanes = new[] { new List<ChartNote>(), new List<ChartNote>() };
            var covered = new List<CoveredDemand>();
            var end = i;
            for (; end < rows.Length && Pair(rows[end]); end++)
            {
                var row = rows[end];
                if (end > i && row[0].Time - rows[end - 1][0].Time > HumanMotionModel.FastSweepIntervalSeconds) break;
                var plus = row.FirstOrDefault(n => n.Kind == NoteKind.Touch && E(n) == clockwise);
                var minus = row.FirstOrDefault(n => n.Kind == NoteKind.Touch && E(n) == backward);
                if (plus == null || minus == null) break;
                // E 位于两键之间。顺时针扫入同号 A 区，逆时针扫入前一 A 区，末拍可共用一键。
                var previous = (backward + 6) % 8 + 1;
                var taps = row.Where(n => n.Kind == NoteKind.Tap).ToArray();
                if (!taps.Select(n => n.StartPosition).ToHashSet().SetEquals([clockwise, previous])) break;
                lanes[0].Add(plus);
                lanes[1].Add(minus);
                foreach (var n in taps) covered.Add(new(n.Id, [n.StartPosition == clockwise ? plus.Id : minus.Id]));
                if (clockwise == previous) { end++; break; }
                clockwise = clockwise % 8 + 1;
                backward = previous;
            }
            if (end - i < 2) continue;
            var ids = rows[i..end].SelectMany(r => r).Select(n => n.Id).ToHashSet();
            if (!plan.Errors.Any(e => ids.Contains(e.Note.Id))) continue;
            token.ThrowIfCancellationRequested();
            // 收尾双长按与扫键一起分手，避免沿用原先分别追 Tap、Touch 后留下的反手。
            var holds = end < rows.Length && rows[end].Length == 2 && rows[end].All(n => n is { Kind: NoteKind.Hold, Duration: > 0 }) &&
                rows[end][0].Time - rows[end - 1][0].Time is > Pulse &&
                rows[end][0].Time - rows[end - 1][0].Time <= model.PreferredStrikeIntervalSeconds * 2
                ? rows[end].OrderBy(n => SlidePath.ButtonPosition(n.StartPosition).X).ToArray() : [];
            ids.UnionWith(holds.Select(n => n.Id));
            if (plan.Diagnostics!.CoveredDemands.Any(c => !ids.Contains(c.DemandId) && c.ActionDemandIds.Any(ids.Contains)) ||
                plan.Strokes.Any(s => s.SweepFromNoteId is { } prev && ids.Contains(s.NoteId) != ids.Contains(prev))) continue;
            var actions = new List<PlannedStroke>();
            var hands = new Dictionary<HandSide, HandFrame[]>();
            var rightFirst = lanes[0].Sum(n => SlidePath.TouchPosition(n.TouchArea).X) >=
                lanes[1].Sum(n => SlidePath.TouchPosition(n.TouchArea).X);
            for (var lane = 0; lane < 2; lane++)
            {
                var hand = (lane == 0) == rightFirst ? HandSide.Right : HandSide.Left;
                var path = lanes[lane];
                var points = new List<ContactPoint>();
                for (var j = 0; j < path.Count; j++)
                {
                    var n = path[j];
                    var axis = SlidePath.TouchPosition(n.TouchArea);
                    var length = axis.DistanceTo(default);
                    // 手掌沿半径展开，掌根经过 E 区，指端扫过 A 区。
                    var radial = new ChartPoint(axis.X / length, axis.Y / length);
                    var radius = (length + SlidePath.TouchPosition("A1").DistanceTo(default)) / 2;
                    points.Add(new(n.Time, new(radial.X * radius, radial.Y * radius), radial));
                    actions.Add(new(n.Id, hand, n.Time, j + 1 < path.Count ? path[j + 1].Time : n.Time + Pulse,
                        InputChannel.Touch, HandTechnique.Rotation)
                        { SweepFromNoteId = j == 0 ? null : path[j - 1].Id, Method = "touch-sweep" });
                }
                points.Add(points[^1] with { Time = points[^1].Time + Pulse });
                var frames = ContactFrames(points.ToArray(), InputChannel.Touch, 0);
                if (holds.Length == 2)
                {
                    var hold = holds[hand == HandSide.Left ? 0 : 1];
                    var at = SlidePath.ButtonPosition(hold.StartPosition, CabinetGeometry.ButtonRadius);
                    var release = hold.EndTime - Math.Min(.04, hold.Duration * .1);
                    frames = [.. frames, new(hold.Time, at, Fingers(at, InputChannel.Button)), new(release, at, [])];
                    actions.Add(new(hold.Id, hand, hold.Time, release, InputChannel.Button) { Method = "touch-sweep-hold" });
                }
                hands.Add(hand, frames);
            }
            var tracks = TechniqueVerification.Join(plan, ids, h => hands[h], model);
            if (tracks != null)
                plan = TechniqueVerification.Replace(plan, tracks, actions, model, token, replaced: ids, covered: covered) ?? plan;
            i = end - 1;
        }
        return plan;
    }
}
