namespace MaiPlay.Core;

/// <summary>跨多个节拍重排动作后，用搜索时的谱面分段核对最终判定。</summary>
internal static class TechniqueVerification
{
    // 不能移走仍负责带判其它触区的动作，也不能从一条连续扫中间抽走一拍。
    internal static bool SelfContained(HandPlan plan, IReadOnlySet<int> ids) =>
        !plan.Diagnostics!.CoveredDemands.Any(c => !ids.Contains(c.DemandId) && c.ActionDemandIds.Any(ids.Contains)) &&
        !plan.Strokes.Any(s => s.SweepFromNoteId is { } from && ids.Contains(from) != ids.Contains(s.NoteId));

    // 局部方案只接入第一次落手到最后一次抬手。前后离屏移动由原谱相邻动作决定，
    // 移交给另一手后，原手可以只重连空档，也可以整条撤下。
    internal static HandTrack[]? Join(HandPlan plan, IReadOnlySet<int> ids,
        Func<HandSide, IReadOnlyList<HandFrame>?> framesFor, HumanMotionModel model)
    {
        var tracks = new List<HandTrack>();
        foreach (var hand in new[] { HandSide.Left, HandSide.Right })
        {
            var track = plan.Replay.TrackFor(hand);
            var frames = framesFor(hand);
            var old = plan.Strokes.Where(s => s.Hand == hand && ids.Contains(s.NoteId)).ToArray();
            if (frames is not { Count: > 0 } && old.Length == 0)
            {
                if (track != null) tracks.Add(track);
                continue;
            }

            HandFrame[] contact = [];
            if (frames is { Count: > 0 })
            {
                var first = 0;
                var last = frames.Count - 1;
                while (first < frames.Count && frames[first].Contacts.Count == 0) first++;
                while (last > first && frames[last - 1].Contacts.Count == 0) last--;
                if (first >= last || frames[last].Contacts.Count != 0) return null;
                contact = frames.Skip(first).Take(last - first + 1).ToArray();
            }

            var keep = plan.Strokes.Where(s => s.Hand == hand && !ids.Contains(s.NoteId)).ToArray();
            if (keep.Length == 0)
            {
                if (contact.Length > 0) tracks.Add(new(hand, contact));
                continue;
            }
            var joined = FanSweep.Join(track, keep, old, contact, model);
            if (joined == null) return null;
            tracks.Add(joined);
        }
        return tracks.ToArray();
    }

    internal static bool LessOverlap(HandPlan plan, HandPlan proposal, double start, double end)
    {
        var before = PlayerMotion.ForReplay(plan.Replay);
        var after = PlayerMotion.ForReplay(proposal.Replay);
        var gain = 0;
        for (var i = (long)Math.Ceiling(start * PlaybackSession.LogicHz); i <= end * PlaybackSession.LogicHz; i++)
        {
            var t = i * PlaybackSession.LogicStep;
            if (PlayerMotion.Overlap(before.At(t))) gain++;
            if (PlayerMotion.Overlap(after.At(t))) gain--;
        }
        return gain > 0;
    }

    // 本地验证只能说明动作可行。替换后整谱重放，目标音符须全部判为 Critical Perfect，其他音符只允许保持原判或提升为 Critical Perfect。
    internal static HandPlan? Replace(HandPlan plan, HandTrack[] tracks, IReadOnlyList<PlannedStroke> added,
        HumanMotionModel model, CancellationToken token, IReadOnlySet<int>? affected = null,
        Func<IReadOnlyList<SlideTrace>, bool>? acceptTrace = null, IReadOnlySet<int>? replaced = null,
        IReadOnlyList<CoveredDemand>? covered = null)
    {
        var ids = added.Select(s => s.NoteId).ToHashSet();
        // 覆盖和交接可以让原动作消失。仍要求这些音符由新轨迹通过实际判定。
        if (replaced != null) ids.UnionWith(replaced);
        var strokes = plan.Strokes.Where(s => !ids.Contains(s.NoteId)).Concat(added).OrderBy(s => s.Start).ToArray();
        var movement = model.Analyze(tracks, strokes);
        if (!movement.SatisfiesMotionConstraints) return null;

        var replay = new HandReplay(tracks, plan.Replay);
        var (results, achievement, dx) = PlanVerification.Replay(plan.Chart, replay, token, out var trace);
        if (acceptTrace != null && !acceptTrace(trace)) return null;
        var old = plan.Results.ToDictionary(e => e.Note.Id, e => e.Grade);
        if (results.Length != old.Count || achievement < plan.Achievement || dx < plan.DXScore) return null;
        var failed = new HashSet<int>();
        foreach (var e in results)
        {
            if (e.Grade == AchievementGrade.Perfect) continue;
            if (ids.Contains(e.Note.Id) || affected?.Contains(e.Note.Id) == true || e.Grade != old[e.Note.Id]) return null;
            failed.Add(e.Note.Id);
        }

        var diagnostics = plan.Diagnostics!;
        var usage = new Dictionary<string, int>(diagnostics.TechniqueUsage);
        foreach (var s in plan.Strokes.Where(s => ids.Contains(s.NoteId)))
        {
            if (!usage.TryGetValue(s.Method, out var count)) continue;
            if (count == 1) usage.Remove(s.Method);
            else usage[s.Method] = count - 1;
        }
        foreach (var s in added) usage[s.Method] = usage.GetValueOrDefault(s.Method) + 1;
        var connections = diagnostics.SlideConnections;
        if (connections.Any(link => ids.Contains(link.PreviousId) || ids.Contains(link.NextId)))
            connections = SlideConnections.Measure(plan.Chart, tracks, strokes, model.Geometry);
        var remaining = diagnostics.CoveredDemands.Where(c => !ids.Contains(c.DemandId));
        return plan with
        {
            Tracks = tracks, Replay = replay, Strokes = strokes, Results = results, Achievement = achievement,
            DXScore = dx, Gaps = plan.Gaps.Where(g => failed.Contains(g.NoteId)).ToArray(),
            Diagnostics = diagnostics with
            {
                Movement = movement, TechniqueUsage = usage, SlideConnections = connections,
                Patterns = failed.Count == plan.ErrorCount ? diagnostics.Patterns : Patterns(plan.Chart, results, token),
                CoveredDemands = covered is { Count: > 0 }
                    ? remaining.Concat(covered).OrderBy(c => c.DemandId).ToArray()
                    : remaining.ToArray()
            }
        };
    }

    internal static IReadOnlyList<PatternOutcome> Patterns(Chart chart, IReadOnlyList<PlaybackEvent> results,
        CancellationToken token)
    {
        var demands = GameplayDemandCompiler.Compile(chart, token);
        var failed = results.Where(e => e.Grade != AchievementGrade.Perfect).Select(e => e.Note.Id).ToHashSet();
        return PatternAnalyzer.Analyze(demands).GroupBy(p => p.Kind)
            .Select(g => new PatternOutcome(g.Key, g.Count(), g.Count(p => p.Demands.All(d => !failed.Contains(d.Id)))))
            .ToArray();
    }
}
