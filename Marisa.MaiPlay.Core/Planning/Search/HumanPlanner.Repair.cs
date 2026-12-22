namespace MaiPlay.Core;

public static partial class HumanPlanner
{
    private static HandPlan PlanAdaptive(Chart chart, HumanPlannerOptions options, CancellationToken token)
    {
        const int quickWidth = 12;
        if (chart.Notes.Count <= options.BeamWidth || options.BeamWidth <= quickWidth)
            return PlanRoute(chart, options, token, false);

        var quick = options with { BeamWidth = quickWidth, VerificationCandidates = 1 };
        var plan = PlanRoute(chart, quick, token, true);
        if (plan.IsSolved) return plan;
        // 局部重搜的累计音符量达到一次整谱时，转回完整搜索。原分支仍可参与最终比较。
        var budget = chart.Notes.Count;
        var visited = new List<int[]>();
        var margin = 2 * HeadJudgements.EarlyInputWindow;
        while (plan.ErrorCount != 0)
        {
            foreach (var section in Sections(plan, options.MotionModel, margin))
            {
                token.ThrowIfCancellationRequested();
                var ids = section.Select(n => n.Id).ToArray();
                if (visited.Any(previous => previous.AsSpan().SequenceEqual(ids))) continue;
                if (section.Length >= budget) return FullSearch();
                budget -= section.Length;
                visited.Add(ids);
                var notes = section.Select((n, i) => n with { Id = i }).ToArray();
                var part = chart with { Notes = notes, Duration = notes.Max(n => n.EndTime) };
                var replacement = PlanRoute(part, options, token, false);
                if (!replacement.IsSolved) continue;
                plan = JoinSection(plan, section, replacement, options.MotionModel, token) ?? plan;
                if (plan.IsSolved) return plan;
            }
            // 需要更早的引导或更晚的回手时按几何级数增加上下文，避免逐拍重复试算。
            margin *= 4;
        }
        return FullSearch();

        HandPlan FullSearch()
        {
            var full = PlanRoute(chart, options, token, false);
            return Better(plan, full) ? plan : full;
        }
    }

    private static IEnumerable<ChartNote[]> Sections(HandPlan plan, HumanMotionModel model, double margin)
    {
        // 把谱面覆盖时间和实际动作取并集。不能在扫键、长按或两条滑轨的接缝中间切开。
        var notes = plan.Chart.Notes;
        var start = notes.Select(n => n.Kind == NoteKind.Slide ? n.SlideStartTime : n.Time).ToArray();
        var end = notes.Select(n => n.EndTime).ToArray();
        foreach (var s in plan.Strokes)
        {
            start[s.NoteId] = Math.Min(start[s.NoteId], s.Start);
            end[s.NoteId] = Math.Max(end[s.NoteId], s.End);
            if (s.SweepFromNoteId is { } from) end[from] = Math.Max(end[from], s.Start);
        }
        foreach (var c in plan.Diagnostics!.CoveredDemands)
            foreach (var id in c.ActionDemandIds)
            {
                start[c.DemandId] = Math.Min(start[c.DemandId], start[id]);
                end[c.DemandId] = Math.Max(end[c.DemandId], end[id]);
            }
        var order = notes.OrderBy(n => start[n.Id]).ToArray();
        var clearance = 2 * CabinetGeometry.ButtonRadius * model.Geometry.JudgementRadiusMillimeters /
            model.MaxSpeedMillimetersPerSecond;
        var cuts = new List<int> { 0 };
        var last = double.NegativeInfinity;
        for (var i = 0; i < order.Length; i++)
        {
            var id = order[i].Id;
            if (i > 0 && start[id] - last >= clearance) cuts.Add(i);
            last = Math.Max(last, end[id]);
        }
        cuts.Add(order.Length);

        var fromIndex = -1;
        var toIndex = -1;
        foreach (var error in plan.Errors.OrderBy(e => start[e.Note.Id]))
        {
            // 失误前后保留完整判定窗，避免只重排被抢判的键，留下更早的触发源。
            var left = cuts.Last(i => i == 0 || i < order.Length && start[order[i].Id] <= start[error.Note.Id] - margin);
            var right = cuts.First(i => i == order.Length || start[order[i].Id] >= end[error.Note.Id] + margin);
            if (fromIndex >= 0 && left >= toIndex)
            {
                yield return order[fromIndex..toIndex].OrderBy(n => n.Id).ToArray();
                fromIndex = -1;
            }
            if (fromIndex < 0) fromIndex = left;
            toIndex = Math.Max(toIndex, right);
        }
        if (fromIndex >= 0) yield return order[fromIndex..toIndex].OrderBy(n => n.Id).ToArray();
    }

    private static HandPlan? JoinSection(HandPlan plan, ChartNote[] section, HandPlan part, HumanMotionModel model,
        CancellationToken token)
    {
        var ids = section.Select(n => n.Id).ToHashSet();
        var tracks = TechniqueVerification.Join(plan, ids, hand => part.Replay.TrackFor(hand)?.Frames, model);
        if (tracks == null) return null;
        int Id(int id) => section[id].Id;
        var strokes = part.Strokes.Select(s => s with { NoteId = Id(s.NoteId),
            SweepFromNoteId = s.SweepFromNoteId is { } from ? Id(from) : null }).ToArray();
        var covered = part.Diagnostics!.CoveredDemands.Select(c =>
            new CoveredDemand(Id(c.DemandId), c.ActionDemandIds.Select(Id).ToArray())).ToArray();
        return TechniqueVerification.Replace(plan, tracks, strokes, model, token, replaced: ids, covered: covered);
    }
}
