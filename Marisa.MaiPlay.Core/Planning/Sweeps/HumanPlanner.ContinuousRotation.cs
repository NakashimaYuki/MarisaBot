using static MaiPlay.Core.ContactTrajectoryCompiler;

namespace MaiPlay.Core;

public static partial class HumanPlanner
{
    // 先按相邻键追踪主线。双押的另一键和两步之间的独立击打都留给空手。
    private static HandPlan ContinuousRotations(HandPlan plan, HumanMotionModel model, CancellationToken token)
    {
        var rows = plan.Chart.Notes.Where(n => n.Kind != NoteKind.Slide).GroupBy(n => n.Time)
            .OrderBy(g => g.Key).Select(g => g.ToArray()).ToArray();
        // 双扫可以单键起步或合到一键。保留搜索识别出的两条扫线，不能把其中一条改成伴奏单点。
        var paired = PatternAnalyzer.Analyze(GameplayDemandCompiler.Compile(plan.Chart, token))
            .Where(p => p.Kind == PatternKind.ChordStream)
            .SelectMany(p => p.Demands).Select(d => d.Note.Id).ToHashSet();
        var fast = Math.Min(HumanMotionModel.FastSweepIntervalSeconds, model.PreferredStrikeIntervalSeconds / 2);
        var outerStep = OuterStepWithClearance(model);
        for (var start = 0; start < rows.Length; start++)
        {
            if (!Buttons(rows[start])) continue;
            var best = new List<ChartNote>();
            var last = start;
            foreach (var first in rows[start])
            foreach (var direction in new[] { 1, -1 })
            {
                var line = new List<ChartNote> { first };
                var end = start;
                for (var i = start + 1; i < rows.Length && line[^1].Duration <= Pulse; i++)
                {
                    var row = rows[i];
                    if (!Buttons(row) || row[0].Time - line[^1].Time > HumanMotionModel.FastSweepIntervalSeconds + Epsilon)
                        break;
                    var next = row.FirstOrDefault(n =>
                        PatternAnalyzer.ButtonStep(line[^1].StartPosition, n.StartPosition) == direction);
                    if (next == null)
                    {
                        if (row.Length == 2) break;
                        continue;
                    }
                    line.Add(next);
                    end = i;
                }
                if (line.Count > best.Count)
                {
                    best = line;
                    last = end;
                }
            }
            // 不足半圈的短扫由原搜索处理。双列并行交给双扫，不把另一条扫线拆成单点。
            if (best.Count < 5) continue;
            var group = rows[start..(last + 1)];
            if (group.All(r => r.Length == 2)) continue;
            var keys = best.Select(n => n.Id).ToHashSet();
            var partners = group.SelectMany(r => r).Where(n => !keys.Contains(n.Id)).ToArray();
            // 每个途中附带的击打给外键多留一步移动余量。首尾双押不算途中负荷。
            var extra = partners.Count(n => n.Time > best[0].Time && n.Time < best[^1].Time);
            if (best[^1].Time - best[0].Time > (best.Count - 1) * fast + extra * outerStep + Epsilon) continue;
            token.ThrowIfCancellationRequested();
            var updated = TryScreenRotation(plan, best.ToArray(), partners, keys, model, token);
            if (updated == null) continue;
            plan = updated;
            start = last;
        }
        return ContinueScreenSweeps(plan, paired, fast, model, token);

        bool Buttons(ChartNote[] row) => row.Length <= 2 &&
            row.All(n => !paired.Contains(n.Id) && !n.IsStar && n.Kind is NoteKind.Tap or NoteKind.Hold);
    }

    // 分手确定后沿每只手追踪。星头和另一手同拍的 Touch 不应截断正在转的圈。
    private static HandPlan ContinueScreenSweeps(HandPlan plan, HashSet<int> paired, double fast,
        HumanMotionModel model, CancellationToken token)
    {
        var notes = plan.Chart.Notes;
        bool Button(PlannedStroke s) => notes[s.NoteId].Kind is NoteKind.Tap or NoteKind.Hold &&
            !paired.Contains(s.NoteId);
        var screen = plan.Strokes.Where(s => Button(s) && s.Channel == InputChannel.Touch &&
            s.Technique == HandTechnique.Rotation && s.SweepFromNoteId != null)
            .Select(s => notes[s.NoteId].Time).ToList();

        IEnumerable<PlannedStroke[]> Lines(IEnumerable<PlannedStroke> lane)
        {
            var strokes = lane.OrderBy(s => s.Start).ToArray();
            for (var i = 0; i < strokes.Length; i++)
            {
                if (!Button(strokes[i])) continue;
                var first = i;
                var direction = 0;
                while (i + 1 < strokes.Length && Button(strokes[i + 1]))
                {
                    var a = notes[strokes[i].NoteId];
                    var b = notes[strokes[i + 1].NoteId];
                    var step = PatternAnalyzer.ButtonStep(a.StartPosition, b.StartPosition);
                    if (a.Duration > Pulse || a.IsStar || b.Time <= a.Time || b.Time - a.Time > fast + Epsilon ||
                        Math.Abs(step) != 1 || direction != 0 && step != direction) break;
                    direction = step;
                    i++;
                }
                if (i - first >= 2) yield return strokes[first..(i + 1)];
            }
        }

        var lines = plan.Strokes.GroupBy(s => s.Hand).SelectMany(Lines).OrderBy(r => r[0].Start).ToArray();
        // 两手先后从同一键沿同一方向起扫。第二手可能多扫一键，与第一手的星头同时收尾。
        bool RepeatedArc(PlannedStroke[] a, PlannedStroke[] b)
        {
            var gap = notes[b[0].NoteId].Time - notes[a[^1].NoteId].Time;
            return a[0].Hand != b[0].Hand && gap > Epsilon && gap <= fast + Epsilon &&
                notes[a[0].NoteId].StartPosition == notes[b[0].NoteId].StartPosition &&
                notes[a[1].NoteId].StartPosition == notes[b[1].NoteId].StartPosition;
        }

        for (var i = 0; i < lines.Length; i++)
        {
            var run = lines[i];
            if (run.All(s => s.Channel == InputChannel.Touch)) continue;
            var line = run.Select(s => notes[s.NoteId]).ToArray();
            // 同手续扫或紧接上一串的换手、折返。独立外键扫和双扫仍沿用原选择。
            if (!run.Any(s => s.Channel == InputChannel.Touch && s.Technique == HandTechnique.Rotation) &&
                !screen.Any(t => t <= line[0].Time && line[0].Time - t <= fast + Epsilon) &&
                !(i + 1 < lines.Length && RepeatedArc(run, lines[i + 1]))) continue;
            var ids = line.Select(n => n.Id).ToHashSet();
            if (!TechniqueVerification.SelfContained(plan, ids)) continue;
            token.ThrowIfCancellationRequested();
            var next = ScreenRotationPlan(plan, line, null, ids, run[0].Hand, run[^1].End, model, token);
            // 伴奏原有的早晚偏移可能与续扫干涉。仅独立外键单点可回到正拍重新比较分手。
            if (next == null)
            {
                // Slide 与星头共用谱面时间，实际起滑占手由 Join 按轨迹核对。
                var other = plan.Strokes.Where(s => s.Hand != run[0].Hand && notes[s.NoteId].Kind != NoteKind.Slide &&
                    notes[s.NoteId].Time >= line[0].Time && notes[s.NoteId].Time <= line[^1].Time).ToArray();
                if (other.Length == 0 || other.Any(s => !Button(s) || notes[s.NoteId].Kind != NoteKind.Tap ||
                    s.Channel != InputChannel.Button || s.Technique != HandTechnique.Strike)) continue;
                ids.UnionWith(other.Select(s => s.NoteId));
                if (!TechniqueVerification.SelfContained(plan, ids)) continue;
                next = ScreenRotationPlan(plan, line, other.Select(s => notes[s.NoteId]).ToArray(), ids,
                    run[0].Hand, run[^1].End, model, token);
                if (next == null) continue;
            }
            plan = next;
            screen.Add(line[^1].Time);
        }
        return plan;
    }

    private static HandPlan? TryScreenRotation(HandPlan plan, ChartNote[] line, ChartNote[] partners,
        HashSet<int> ids, HumanMotionModel model, CancellationToken token)
    {
        var original = plan.Strokes.Where(s => ids.Contains(s.NoteId)).OrderBy(s => plan.Chart.Notes[s.NoteId].Time).ToArray();
        if (original.Length != line.Length || original.Any(s => s.Channel != InputChannel.Button)) return null;
        var hand = original[0].Hand;
        var reassign = original.Any(s => s.Hand != hand);
        if (reassign)
        {
            // 两手都已有整圈的连续分工时，保留长段接力，避免把多圈负荷集中给一只手。
            var legs = new List<ChartNote[]>();
            for (var i = 0; i < original.Length;)
            {
                var first = i++;
                while (i < original.Length && original[i].Hand == original[first].Hand) i++;
                legs.Add(line[first..i]);
            }
            if (legs.All(l => l.Length >= 3) && legs.Zip(legs.Skip(1)).Any(p => p.First.Length >= 8 && p.Second.Length >= 8))
            {
                foreach (var leg in legs)
                    plan = TryScreenRotation(plan, leg, [], leg.Select(n => n.Id).ToHashSet(), model, token) ?? plan;
                return plan;
            }
            ids.UnionWith(partners.Select(n => n.Id));
            if (partners.Any(n => n.Duration > Pulse)) return null;
        }
        if (!TechniqueVerification.SelfContained(plan, ids)) return null;
        return ScreenRotationPlan(plan, line, reassign ? partners : null, ids, hand, original[^1].End, model, token);
    }

    private static HandPlan? ScreenRotationPlan(HandPlan plan, ChartNote[] line, ChartNote[]? partners,
        HashSet<int> ids, HandSide hand, double end, HumanMotionModel model, CancellationToken token)
    {
        var direction = PatternAnalyzer.ButtonStep(line[0].StartPosition, line[1].StartPosition);
        var taps = new List<HandFrame>();
        if (partners != null)
        {
            foreach (var n in partners)
            {
                if (taps.Count > 0 && taps[^1].Time + PlaybackSession.LogicStep > n.Time) return null;
                var p = SlidePath.ButtonPosition(n.StartPosition, CabinetGeometry.ButtonRadius);
                taps.Add(new(n.Time, p, Fingers(p, InputChannel.Button)));
                taps.Add(new(n.Time + Pulse, p, []));
            }
        }
        var strokes = new List<PlannedStroke>();
        var arc = ScreenSweep(line, line.Length, direction, hand, strokes, "screen-rotation")!;
        if (line[^1].Duration > Pulse) SettleSweep(arc, strokes, line[^1], end);
        if (partners != null)
            strokes.AddRange(partners.Select(n => new PlannedStroke(n.Id, Other(hand), n.Time, n.Time + Pulse, InputChannel.Button)));
        var frames = arc.ToArray();
        var margin = model.PreferredStrikeIntervalSeconds;
        foreach (var path in RimArcs(frames, line[^1].StartPosition, direction, model).Append(frames))
        {
            HandPlan? best = null;
            foreach (var moving in partners != null ? new[] { hand, Other(hand) } : [hand])
            {
                var tracks = TechniqueVerification.Join(plan, ids, h => h == moving ? path : taps, model);
                if (tracks == null) continue;
                var assigned = moving == hand ? strokes : strokes.Select(s => s with { Hand = Other(s.Hand) }).ToList();
                var candidate = TechniqueVerification.Replace(plan, tracks, assigned, model, token);
                if (candidate == null || TechniqueVerification.LessOverlap(candidate, plan,
                    line[0].Time - margin, end + margin)) continue;
                if (best == null || TechniqueVerification.LessOverlap(best, candidate, line[0].Time - margin, end + margin))
                    best = candidate;
            }
            if (best != null) return best;
        }
        return null;
    }
}
