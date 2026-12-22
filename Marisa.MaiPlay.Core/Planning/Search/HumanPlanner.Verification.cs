namespace MaiPlay.Core;

public static partial class HumanPlanner
{
    private static HandPlan VerifyCandidates(Chart chart, IReadOnlyList<State> beam, IReadOnlyList<PatternSegment> patterns,
        HumanPlannerOptions options, CancellationToken cancellationToken)
    {
        var model = options.MotionModel;
        HandPlan? best = null;
        foreach (var state in beam.Take(options.VerificationCandidates))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (best is { IsSolved: true } && state.Cost >= best.Diagnostics!.MovementCost) continue;
            var plan = Verify(chart, state, patterns, model, cancellationToken, best?.Replay, true, out var retimed);
            // 提前收手可能改变另一条轨的判定。未解时保留这一分工未经调整的轨迹参与比较。
            if (retimed && !plan.IsSolved)
            {
                var original = Verify(chart, state, patterns, model, cancellationToken, plan.Replay, false, out _);
                if (Better(original, plan)) plan = original;
            }
            if (best is null || Better(plan, best)) best = plan;
        }
        return best!;
    }

    private static HandPlan Verify(Chart chart, State state, IReadOnlyList<PatternSegment> patterns,
        HumanMotionModel model, CancellationToken token, HandReplay? baseline, bool allowTransfers, out bool retimed)
    {
        var actions = new List<Action>();
        var skipped = new List<GameplayDemand>();
        var covered = new List<CoveredDemand>();
        for (var node = state; node is not null; node = node.Parent)
        {
            if (node.Added is { } added) actions.Add(added);
            if (node.Gap is { } gap) skipped.Add(gap);
            if (node.Covered is { } coverage) covered.Add(coverage);
        }
        actions.Reverse();
        var tracks = BuildTracks(actions, allowTransfers ? model : null, out var releases);
        retimed = releases.Count > 0;
        // 同一轮的候选常共享前半段关键帧。只重建变化区间的输入，判定仍从头完整回放。
        var replay = new HandReplay(tracks, baseline);
        var (results, achievement, dxScore) = PlanVerification.Replay(chart, replay, token);
        var failed = results.Where(e => e.Grade != AchievementGrade.Perfect).Select(e => e.Note.Id).ToHashSet();
        var strokes = actions.Select(a => new PlannedStroke(a.DemandId, a.Hand, a.Start, releases.GetValueOrDefault(a.DemandId, a.End), a.Channel,
            a.Direction != 0 ? HandTechnique.Rotation : a.Note.Kind == NoteKind.Slide ? HandTechnique.Slide : HandTechnique.Strike)
            { SweepFromNoteId = a.SweepFromNoteId, Method = a.Technique, FullPath = a.FullPath }).OrderBy(a => a.Start).ToArray();
        return new(chart, tracks, replay, strokes, results, achievement, dxScore,
            skipped.Where(d => failed.Contains(d.Id)).DistinctBy(d => d.Id).OrderBy(d => d.Start)
                .Select(d => new HandPlanGap(d.Id, d.Start, d.End, "占手或移动约束下未找到可衔接的动作。")).ToArray())
        {
            Diagnostics = new(model.Analyze(tracks, strokes), state.Cost,
                patterns.GroupBy(p => p.Kind).Select(g => new PatternOutcome(g.Key, g.Count(),
                    g.Count(p => p.Demands.All(d => !failed.Contains(d.Id))))).ToArray(),
                actions.GroupBy(a => a.Technique).ToDictionary(g => g.Key, g => g.Count()))
            {
                SlideConnections = SlideConnections.Measure(chart, tracks, strokes, model.Geometry),
                CoveredDemands = covered.Where(c => !failed.Contains(c.DemandId)).OrderBy(c => c.DemandId).ToArray()
            }
        };
    }

    private static HandTrack[] BuildTracks(IReadOnlyList<Action> actions, HumanMotionModel? model,
        out Dictionary<int, double> releases)
    {
        releases = new();
        var tracks = new List<HandTrack>();
        foreach (var hand in new[] { HandSide.Left, HandSide.Right })
        {
            var ordered = actions.Where(a => a.Hand == hand).ToArray();
            if (ordered.Length == 0) continue;
            var frames = new List<HandFrame>();
            for (var i = 0; i < ordered.Length; i++)
            {
                var action = ordered[i];
                // 起点不动，缩短上一个动作给换面留时间。同步记录实际释放，后续统一核验整段轨迹。
                if (model is not null && i > 0 && TransferRelease(ordered[i - 1], action, model) is { } lift)
                {
                    var previous = ordered[i - 1];
                    releases[previous.DemandId] = lift;
                    var scale = (lift - previous.Start) / (previous.End - previous.Start);
                    frames[^1] = frames[^1] with { Time = lift };
                    for (var j = frames.Count - 2; j >= 0 && frames[j].Time > previous.Start; j--)
                        frames[j] = frames[j] with { Time = previous.Start + (frames[j].Time - previous.Start) * scale };
                    frames.AddRange(action.Contact);
                    continue;
                }
                // 连续扫键从上一键的接触帧开始，替换那一键原定的抬手。
                while (frames.Count > 0 && frames[^1].Time >= action.Frames[0].Time - Epsilon) frames.RemoveAt(frames.Count - 1);
                frames.AddRange(action.Frames);
            }
            frames.Add(new(frames[^1].Time + .25, frames[^1].Position, []));
            tracks.Add(new(hand, frames));
        }
        return tracks.ToArray();
    }

    private static bool Better(HandPlan candidate, HandPlan before)
    {
        var a = candidate.Diagnostics!;
        var b = before.Diagnostics!;
        if (a.Movement.Collisions.Count != b.Movement.Collisions.Count) return a.Movement.Collisions.Count < b.Movement.Collisions.Count;
        if (a.Movement.SpeedLimitViolations != b.Movement.SpeedLimitViolations) return a.Movement.SpeedLimitViolations < b.Movement.SpeedLimitViolations;
        var errors = candidate.ErrorCount.CompareTo(before.ErrorCount);
        if (errors != 0) return errors < 0;
        if (candidate.Achievement != before.Achievement) return candidate.Achievement > before.Achievement;
        if (candidate.Gaps.Count != before.Gaps.Count) return candidate.Gaps.Count < before.Gaps.Count;
        return a.MovementCost < b.MovementCost;
    }
}
