using static MaiPlay.Core.ContactTrajectoryCompiler;

namespace MaiPlay.Core;

/// <summary>沿同一方向跨过相邻触区。外圈 A/D 和内圈 B/E 各走一条连续的圆弧。</summary>
internal static class TouchArc
{
    // 从正上方起每半键为一格。外键、A 和 B 在奇数格，D 和 E 在偶数格。
    private static int Sector(GameplayDemand d) => 2 * (d.Target[^1] - '1') + (d.Target[0] is 'D' or 'E' ? 0 : 1);
    internal static int SectorStep(GameplayDemand a, GameplayDemand b) => (Sector(b) - Sector(a) + 24) % 16 - 8;

    internal static (HandFrame[] Frames, PlannedStroke[] Strokes) Trace(HandSide hand, GameplayDemand[] notes,
        string method, ChartPoint? cluster = null, double? ring = null)
    {
        var strokes = new List<PlannedStroke>();
        var points = new List<ContactPoint>();
        // 掌缘先于掌心触发普通键，给输入采样留一帧。
        var shift = notes.Any(n => n.Note.Kind == NoteKind.Tap && !n.Note.IsEx)
            ? HeadJudgements.TapCriticalWindow - PlaybackSession.LogicStep : 0;
        for (var i = 0; i < notes.Length; i++)
        {
            var n = notes[i];
            var next = i + 1 < notes.Length ? notes[i + 1] : null;
            var start = n.Start + shift;
            var end = next?.Start + shift ?? Math.Max(n.End, start + (cluster == null ? PlaybackSession.LogicStep : Pulse));
            // 沿圆弧连续转动。收在长条上时，最后一格逐渐向外展开，给下一圈的手让位。
            var count = next == null ? 1 : (int)Math.Ceiling((end - start) * PlaybackSession.LogicHz);
            var sector = Sector(n);
            var step = next == null ? 0 : SectorStep(n, next);
            var radius = ring ?? Radius(n);
            var delta = ring.HasValue || next == null ? 0 : Radius(next) - radius;
            for (var j = 0; j < count; j++)
            {
                var t = (double)j / count;
                var point = SlidePath.Polar((sector + step * t - 4) * Math.PI / 8, radius + delta * t);
                if (cluster is { } tip)
                {
                    if (next == null) point = tip;
                    else if (i == notes.Length - 2) point = ChartPoint.Lerp(point, tip, t * t);
                }
                points.Add(new(start + (end - start) * t, point));
            }
            strokes.Add(new(n.Id, hand, start, end, InputChannel.Touch, HandTechnique.Rotation)
            {
                Method = method, SweepFromNoteId = i == 0 ? null : notes[i - 1].Id
            });
        }
        points.Add(points[^1] with { Time = strokes[^1].End });
        return (ContactFrames(points.ToArray(), InputChannel.Touch, 0), strokes.ToArray());
    }

    private static double Radius(GameplayDemand d) => d.Note.Kind switch
    {
        // B、E 两圈的中心距比掌半径略小。掌心保持在 B 圈，用掌缘扫 E，给压在外侧的手腕让位。
        NoteKind.Touch when d.Target[0] is 'A' or 'D' => SlidePath.TouchPosition("A1").DistanceTo(default),
        NoteKind.Touch => SlidePath.TouchPosition("B1").DistanceTo(default),
        NoteKind.Hold => 1,
        _ => SlidePath.TouchPosition("A1").DistanceTo(default)
    };

    // 两串外圈 Touch 隔半个盘面同向推进。允许同一对触区相差一个采样，按较晚一侧同步走弧。
    internal static HandPlan RecoverPairs(HandPlan plan, HumanMotionModel model, CancellationToken token)
    {
        if (!plan.Errors.Any(e => e.Note.Kind == NoteKind.Touch)) return plan;
        var demands = GameplayDemandCompiler.Compile(plan.Chart, token);
        bool Pair(int i) => i + 1 < demands.Count &&
            demands[i + 1].Start - demands[i].Start <= PlaybackSession.LogicStep &&
            demands[i].Note.Kind == NoteKind.Touch && demands[i + 1].Note.Kind == NoteKind.Touch &&
            demands[i].Target[0] is 'A' or 'D' && demands[i + 1].Target[0] == demands[i].Target[0] &&
            Math.Abs(SectorStep(demands[i], demands[i + 1])) == 8;
        for (var i = 0; i < demands.Count; i++)
        {
            if (!Pair(i)) continue;
            var left = new List<GameplayDemand>();
            var right = new List<GameplayDemand>();
            var direction = 0;
            for (var j = i; Pair(j); j += 2)
            {
                var a = demands[j];
                var b = demands[j + 1];
                if (j == i ? TouchCentre(a.Target).X > 0 : Math.Abs(SectorStep(left[^1], a)) > 1) (a, b) = (b, a);
                if (j > i)
                {
                    var step = SectorStep(left[^1], a);
                    if (Math.Abs(step) != 1 || direction != 0 && step != direction ||
                        a.Start - left[^1].Start > HumanMotionModel.FastSweepIntervalSeconds) break;
                    direction = step;
                }
                left.Add(a);
                right.Add(b);
            }
            if (left.Count < 3) continue;
            i += 2 * left.Count - 1;
            var ids = left.Concat(right).Select(n => n.Id).ToHashSet();
            if (!plan.Errors.Any(e => ids.Contains(e.Note.Id)) || !TechniqueVerification.SelfContained(plan, ids)) continue;
            var start = Math.Max(left[0].Start, right[0].Start);
            var interval = Radius(left[0]) * Math.PI / 8 * model.Geometry.JudgementRadiusMillimeters / model.PreparationSpeed;
            foreach (var delay in new[] { Pulse, 2 * Pulse, 0 })
            {
                var strokes = new List<PlannedStroke>();
                var tracks = TechniqueVerification.Join(plan, ids, hand =>
                {
                    var line = hand == HandSide.Left ? left : right;
                    var timed = line.Select((n, k) => n with { Start = start + delay + interval * k }).ToArray();
                    var arc = Trace(hand, timed, "paired-touch-arc");
                    strokes.AddRange(arc.Strokes);
                    return arc.Frames;
                }, model);
                if (tracks == null || TechniqueVerification.Replace(plan, tracks, strokes, model, token) is not { } result)
                    continue;
                plan = result;
                break;
            }
        }
        return plan;
    }

    internal static HandPlan Improve(HandPlan plan, HumanMotionModel model, CancellationToken token)
    {
        if (plan.Chart.Notes.Count(n => n.Kind == NoteKind.Touch) < 3) return plan;
        var rows = GameplayDemandCompiler.Compile(plan.Chart, token).GroupBy(d => d.Start).Select(g => g.ToArray()).ToArray();
        for (var i = 0; i + 2 < rows.Length; i++)
        {
            if (rows[i] is not [var first] || Ring(first) == 0) continue;
            var lane = new List<GameplayDemand> { first };
            var direction = 0;
            var j = i + 1;
            for (; j < rows.Length; j++)
            {
                var row = rows[j];
                if (row[0].Start - lane[^1].Start > model.PreferredStrikeIntervalSeconds + 1e-8 ||
                    row.Any(d => d.Note.Kind != NoteKind.Touch)) break;
                var next = row.Where(d => Ring(d) == Ring(first))
                    .Where(d => Math.Abs(SectorStep(lane[^1], d)) is 1 or 2 && SectorStep(lane[^1], d) * direction >= 0)
                    .MinBy(d => Math.Abs(SectorStep(lane[^1], d)));
                if (next == null) break;
                direction = Math.Sign(SectorStep(lane[^1], next));
                lane.Add(next);
                if (row.Length > 1) break;
            }
            if (lane.Count < 3) continue;
            token.ThrowIfCancellationRequested();
            var last = i + lane.Count - 1;
            var trial = Sweep(plan, lane.ToArray(), rows[last], model, token);
            // 末拍另有不相邻的触区时，先保留原拍的分手，只连扫前面的单列。
            if (trial == null && rows[last].Length > 1 && lane.Count > 3)
                trial = Sweep(plan, lane.Take(lane.Count - 1).ToArray(), rows[last - 1], model, token);
            if (trial != null) plan = trial;
            i = last;
        }
        return plan;

        static int Ring(GameplayDemand d) => d.Note.Kind != NoteKind.Touch ? 0 :
            d.Target[0] switch { 'A' or 'D' => 2, 'B' or 'E' => 1, _ => 0 };
    }

    private static HandPlan? Sweep(HandPlan plan, GameplayDemand[] lane, GameplayDemand[] last,
        HumanMotionModel model, CancellationToken token)
    {
        var ids = lane.Concat(last).Select(n => n.Id).ToHashSet();
        var linked = plan.Diagnostics!.CoveredDemands.Where(c => !ids.Contains(c.DemandId) &&
            c.ActionDemandIds.All(ids.Contains)).Select(c => plan.Chart.Notes[c.DemandId]).ToArray();
        if (linked.Any(n => n.Kind is not (NoteKind.Tap or NoteKind.Touch))) return null;
        ids.UnionWith(linked.Select(n => n.Id));
        if (!TechniqueVerification.SelfContained(plan, ids)) return null;
        var old = plan.Strokes.Where(s => ids.Contains(s.NoteId)).ToArray();
        if (old.Length == lane.Length && old.Skip(1).All(s => s.SweepFromNoteId.HasValue)) return null;
        ChartPoint? cluster = null;
        var covered = new List<CoveredDemand>();
        if (last.Length > 1)
        {
            var centres = last.Select(n => TouchCentre(n.Target)).ToArray();
            cluster = new(centres.Average(p => p.X), centres.Average(p => p.Y));
            var areas = ContactMapper.AreasAt(InputChannel.Touch, cluster.Value, PalmRadius);
            if (last.Any(n => !areas.Contains(n.Target))) return null;
            foreach (var n in last)
                if (n.Id != lane[^1].Id) covered.Add(new(n.Id, [lane[^1].Id]));
        }

        var left = lane.Take(2).Sum(n => SlidePath.TouchPosition(n.Target).X) < 0;
        var radius = Radius(lane[0]);
        // 沿外圈扫过长按时掌心内收，沿内圈扫过 C 锁时外移。两者仍须在实际触区上产生按下边沿。
        var alternate = radius + (lane[0].Target[0] is 'A' or 'D' ? -.75 : .5) * PalmRadius;
        foreach (var r in new[] { radius, alternate })
        {
            var (frames, strokes) = Trace(HandSide.Left, lane, "touch-arc", cluster, r);
            var coverage = new List<CoveredDemand>(covered);
            if (last.Length > 1 || linked.Length > 0)
            {
                var edges = new HandReplay([new(HandSide.Left, frames)]).Events;
                var probe = new DemandCoverageProbe(plan.Chart);
                if (last.Any(n => !probe.IsCoveredByInputs(n.Note, edges)) ||
                    linked.Any(n => !probe.IsCoveredByInputs(n, edges))) continue;
                foreach (var n in linked)
                    coverage.Add(new(n.Id, strokes.Select(s => s.NoteId).ToArray()));
            }
            foreach (var hand in left ? new[] { HandSide.Left, HandSide.Right } : [HandSide.Right, HandSide.Left])
            {
                var tracks = TechniqueVerification.Join(plan, ids, h => h == hand ? frames : null, model);
                if (tracks == null) continue;
                var actions = hand == HandSide.Left ? strokes : strokes.Select(s => s with { Hand = hand }).ToArray();
                var proposal = TechniqueVerification.Replace(plan, tracks, actions, model, token, replaced: ids, covered: coverage);
                if (proposal != null) return proposal;
            }
        }
        return null;
    }
}
