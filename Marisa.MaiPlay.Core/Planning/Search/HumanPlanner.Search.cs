using static MaiPlay.Core.ContactTrajectoryCompiler;

namespace MaiPlay.Core;

public static partial class HumanPlanner
{
    private static HandPlan Search(Chart chart, HumanPlannerOptions options, CancellationToken cancellationToken, bool quick)
    {
        var demands = GameplayDemandCompiler.Compile(chart, cancellationToken);
        var connections = SlideConnections.Analyze(chart);
        var previousSlides = connections.ToDictionary(c => c.NextId, c => c.PreviousId);
        var nextSlides = connections.ToDictionary(c => c.PreviousId, c => c.NextId);
        var chainIds = connections.SelectMany(c => new[] { c.PreviousId, c.NextId }).ToHashSet();
        var notesById = chart.Notes.ToDictionary(n => n.Id);
        var chainTails = chainIds.ToDictionary(id => id, id =>
        {
            while (nextSlides.TryGetValue(id, out var next)) id = next;
            return notesById[id];
        });
        var tailInputs = chainTails.Values.DistinctBy(n => n.Id).ToDictionary(n => n.Id, n => demands
            .Where(d => d.Note.Kind != NoteKind.Slide && d.Start >= n.EndTime - Epsilon)
            .GroupBy(d => Math.Round(d.Start, 7)).Take(2).Select(g => g.ToArray()).ToArray());
        var continuity = HandContinuity.Compile(demands, options.MotionModel.PreferredStrikeIntervalSeconds);
        var sharedPaths = SharedPaths(chart, chainIds, options.MotionModel, cancellationToken);
        var avoidanceNotes = new HashSet<int>();
        // 诊断路线与基础路线从同一初始方案出发，常使用相同的缩掌集合和反馈。
        var contacts = new List<(IReadOnlySet<int> Small, PreparedSearch Prepared)>();
        PreparedSearch PrepareContacts(IReadOnlySet<int> small)
        {
            foreach (var cached in contacts)
                if (small.SetEquals(cached.Small)) return cached.Prepared;
            var motions = CreateMotions(chart, cancellationToken, small).GroupBy(m => m.Note.Id).ToDictionary(g => g.Key,
                g => g.Select(m => PrepareMotion(m, options.MotionModel)).ToArray());
            var fullSlides = chainIds.Count == 0 ? new Dictionary<int, Motion>() :
                CreateMotions(chart with { Notes = chart.Notes.Where(n => chainIds.Contains(n.Id)).ToArray() },
                    cancellationToken, small, chainIds).ToDictionary(m => m.Note.Id,
                    m => Prepare(ContactFrames(m.Points, m.Channel, 0, m.Profile), options.MotionModel)
                        with { Profile = m.Profile, FullSlide = true });
            var extraMotions = new Dictionary<int, Motion[]>(sharedPaths);
            AddHoldClusters(chart, options.MotionModel, extraMotions);
            foreach (var id in avoidanceNotes)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var profile = small.Contains(id) ? ContactProfile.Fingertips : ContactProfile.Palm;
                var alternatives = new List<Motion>();
                if (CreateInsetSlideMotion(chart, notesById[id], profile) is { } inset)
                    alternatives.Add(PrepareMotion(inset, options.MotionModel));
                foreach (var bend in new ChartPoint[] { new(.2, 0), new(-.2, 0), new(0, .2), new(0, -.2) })
                    if (CreateBentSlideMotion(chart, notesById[id], profile, bend, .8) is { } bent)
                        alternatives.Add(PrepareMotion(bent, options.MotionModel));
                if (alternatives.Count != 0)
                    extraMotions[id] = [.. sharedPaths.GetValueOrDefault(id, []), .. alternatives];
            }
            var result = new PreparedSearch(motions, PatternAnalyzer.Analyze(demands, d => d.Note.SlidePath is { IsWifi: true }
                ? Math.Max(d.Start, motions[d.Id][0].Frames[0].Time) : motions[d.Id][0].Frames[0].Time), options.MotionModel, continuity)
            {
                FullSlides = fullSlides, PreviousSlide = previousSlides, ChainTails = chainTails, TailInputs = tailInputs,
                ExtraMotions = extraMotions
            };
            contacts.Add((small, result));
            return result;
        }
        var prepared = PrepareContacts(new HashSet<int>());
        var initial = PlanPass(chart, options, prepared, null, cancellationToken);
        // 优先保留已有的外键分工。试算整段的入场、滑动和离场，失败仍可走普通恢复。
        var timed = PlanGuidedPassages(chart, demands, options, prepared, initial, cancellationToken);
        if (timed is { IsSolved: true }) return timed;
        var diagnosed = Recover(chart, options, prepared, initial, PrepareContacts, true, cancellationToken, quick);
        if (diagnosed.IsSolved) return diagnosed;
        if (quick) return timed is not null && Better(timed, diagnosed) ? timed : diagnosed;

        // 局部改善可能改变下一轮误触来源；基础路线从初始方案独立走完，保留原本可完成的音符。
        var basis = Recover(chart, options, prepared, initial, PrepareContacts, false, cancellationToken);
        var best = basis;
        if (Better(diagnosed, basis) &&
            (diagnosed.Diagnostics!.Movement.SatisfiesMotionConstraints != basis.Diagnostics!.Movement.SatisfiesMotionConstraints ||
             PreservesJudgements(diagnosed, basis)))
            best = diagnosed;
        if (timed is not null && Better(timed, best) && PreservesJudgements(timed, best)) best = timed;
        if (best.IsSolved) return best;
        var trouble = best.Errors.Select(e => e.Note.Kind == NoteKind.Slide ? e.Note.SlideStartTime : e.Note.Time)
            .Concat(best.Gaps.Select(g => g.Time)).ToArray();
        avoidanceNotes.UnionWith(chart.Notes.Where(n => n.Kind == NoteKind.Slide && n.SlidePath is { IsWifi: false } &&
            trouble.Any(t => t >= n.SlideStartTime - .3 && t <= n.EndTime + .3)).Select(n => n.Id));
        if (avoidanceNotes.Count > 0)
        {
            contacts.Clear(); // 绕行增加了可选轨迹，不能复用原动作集合。
            var avoiding = PrepareContacts(new HashSet<int>());
            var alternate = PlanPass(chart, options, avoiding, null, cancellationToken);
            alternate = Recover(chart, options, avoiding, alternate, PrepareContacts, true, cancellationToken);
            if (Better(alternate, best)) best = alternate;
        }
        return best.IsSolved ? best : TrySharedContacts(chart, options, prepared, best, cancellationToken);
    }

    // 已有的 Critical Perfect 不能丢，非 Miss 也不能退到 Miss。
    private static bool PreservesJudgements(HandPlan candidate, HandPlan before)
    {
        static bool IsMiss(PlaybackEvent result) => result.Kind == PlaybackEventKind.Miss ||
            result.Grade is AchievementGrade.Miss or AchievementGrade.TooFast;
        var errors = before.Errors.ToDictionary(e => e.Note.Id);
        return candidate.Errors.All(e => errors.TryGetValue(e.Note.Id, out var old) && (!IsMiss(e) || IsMiss(old)));
    }

    private static HandPlan Recover(Chart chart, HumanPlannerOptions options, PreparedSearch initialPrepared,
        HandPlan initial, Func<IReadOnlySet<int>, PreparedSearch> prepareContacts, bool diagnosticRecovery,
        CancellationToken cancellationToken, bool quick = false)
    {
        var fingertips = new HashSet<int>();
        var prepared = initialPrepared;
        var best = initial;
        var shifts = new Dictionary<int, double?>();
        for (var attempt = 0; attempt < 2 && !best.IsSolved; attempt++)
        {
            var before = best;
            var smaller = new HashSet<int>(fingertips);
            smaller.UnionWith(PlannerTimingFeedback.FingertipCandidates(best));
            if (smaller.Count > fingertips.Count)
            {
                var smallerPrepared = prepareContacts(smaller);
                var adjusted = PlanPass(chart, options, smallerPrepared, shifts, cancellationToken);
                if (Better(adjusted, best) && (adjusted.ErrorCount < best.ErrorCount ||
                    adjusted.Achievement > best.Achievement || adjusted.Gaps.Count < best.Gaps.Count))
                {
                    best = adjusted;
                    fingertips = smaller;
                    prepared = smallerPrepared;
                }
                if (best.IsSolved) break;
            }
            // 快搜只试一次缩掌。局部重搜和完整路线才展开其他时间反馈。
            if (quick) return best;
            var feedback = PlannerTimingFeedback.DelayedContacts(best);
            var earlier = PlannerTimingFeedback.EarlierContacts(best, includeHeadFeedback: diagnosticRecovery);
            if (feedback.Count == 0 && (!diagnosticRecovery || earlier.Count == 0))
            {
                if (ReferenceEquals(before, best)) break;
                continue;
            }
            var accepted = shifts;
            foreach (var timing in new[]
                     {
                         feedback.ToDictionary(kv => kv.Key, kv => (double?)null),
                         earlier.ToDictionary(kv => kv.Key, kv => (double?)kv.Value),
                         feedback.ToDictionary(kv => kv.Key, kv => (double?)kv.Value)
                     })
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (timing.Count == 0) continue;
                var hints = new Dictionary<int, double?>(shifts);
                foreach (var (id, start) in timing) hints[id] = start;
                // 当前最优方案已经核验过这组时机，不再重复搜索整首谱面。
                if (hints.Count == shifts.Count && hints.All(pair =>
                        shifts.TryGetValue(pair.Key, out var previous) && previous == pair.Value)) continue;
                var adjusted = PlanPass(chart, options, prepared, hints, cancellationToken);
                if (!Better(adjusted, best)) continue;
                best = adjusted;
                accepted = hints;
                if (best.IsSolved) break;
            }
            if (ReferenceEquals(before, best)) break;
            shifts = accepted;
        }
        var sweepBase = best;
        var earlySweeps = PlannerTimingFeedback.InterferingSweeps(sweepBase, includeMaskedContacts: false);
        var allInterference = PlannerTimingFeedback.InterferingSweeps(sweepBase);
        var sweepCandidates = earlySweeps.SetEquals(allInterference) ? new[] { earlySweeps } : [earlySweeps, allInterference];
        foreach (var strikeOnly in sweepCandidates)
        {
            // 持续占键约束可能让其他段失去可行解，两组反馈从同一方案分别核验。
            var candidate = sweepBase;
            if (strikeOnly.Count > 0)
            {
                var adjusted = PlanPass(chart, options, prepared, shifts, cancellationToken, strikeOnly);
                if (Better(adjusted, candidate)) candidate = adjusted;
            }
            if (!candidate.IsSolved && candidate.Gaps.Any(g => chart.Notes[g.NoteId].Kind is NoteKind.Tap or NoteKind.Hold &&
                    candidate.Strokes.Any(s => s.Technique == HandTechnique.Rotation &&
                        (diagnosticRecovery || g.Time > s.Start) &&
                        Math.Abs(g.Time - s.Start) <= 2 * HumanMotionModel.FastSweepIntervalSeconds)))
            {
                // 密集扫键的可行时序可能落在原候选之间，保留原方案后再核验更细的采样。
                var adjusted = PlanPass(chart, options, prepared, shifts, cancellationToken, strikeOnly,
                    refineSweepTiming: true, includeRecoveryTechniques: diagnosticRecovery);
                if (Better(adjusted, candidate)) candidate = adjusted;
            }
            if (Better(candidate, best)) best = candidate;
            if (best.IsSolved) break;
        }
        return best;
    }
}
