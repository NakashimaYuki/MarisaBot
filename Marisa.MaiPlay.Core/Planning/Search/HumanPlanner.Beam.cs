namespace MaiPlay.Core;

public static partial class HumanPlanner
{
    private static HandPlan PlanPass(Chart chart, HumanPlannerOptions options, PreparedSearch prepared,
        IReadOnlyDictionary<int, double?>? shiftHints, CancellationToken cancellationToken,
        IReadOnlySet<int>? strikeOnly = null, bool refineSweepTiming = false, bool includeRecoveryTechniques = false)
    {
        cancellationToken.ThrowIfCancellationRequested();
        foreach (var pass in prepared.Passes)
        {
            if (!ReferenceEquals(pass.Search, prepared) || pass.Refine != refineSweepTiming ||
                pass.Recovery != includeRecoveryTechniques ||
                (pass.StrikeOnly?.Count ?? 0) != (strikeOnly?.Count ?? 0) ||
                (pass.Hints?.Count ?? 0) != (shiftHints?.Count ?? 0)) continue;
            if (strikeOnly is { Count: > 0 } && !strikeOnly.SetEquals(pass.StrikeOnly!)) continue;
            if (shiftHints is { Count: > 0 } && !shiftHints.All(h => pass.Hints!.TryGetValue(h.Key, out var v) && v == h.Value))
                continue;
            return pass.Plan;
        }

        var search = new BeamSearch(chart, prepared, options.BeamWidth, shiftHints, strikeOnly, refineSweepTiming,
            includeRecoveryTechniques, cancellationToken);
        var (beam, beams) = search.Run();
        var best = VerifyCandidates(chart, beam, prepared.Patterns, options, cancellationToken);
        var result = new PassResult(prepared, shiftHints, strikeOnly, refineSweepTiming, includeRecoveryTechniques, best);
        prepared.Passes.Add(result);
        prepared.Previous = (result, beams);
        return best;
    }

    // 一轮搜索独占候选、时移和当前段的覆盖缓存。PreparedSearch 保存可跨轮复用的动作。
    private sealed class BeamSearch(Chart chart, PreparedSearch prepared, int width,
        IReadOnlyDictionary<int, double?>? shiftHints, IReadOnlySet<int>? strikeOnly,
        bool refineSweepTiming, bool includeRecoveryTechniques, CancellationToken cancellationToken)
    {
        private readonly BeamPruning _pruning = new(width, prepared);
        private readonly DemandCoverageProbe _coverageProbe = new(chart);
        private readonly Dictionary<(ActionKey, ActionKey), (IReadOnlyList<InputEvent> Inputs, Dictionary<int, bool> Results)> _coverageCache = [];
        private readonly List<double> _offsets = [];

        public (List<State> Final, List<State>[] Beams) Run()
        {
            var patterns = prepared.Patterns;
            var beam = new List<State> { new(null, null, false, 0, 0, null, null, null) };
            // 时移和禁扫提示只在处理该需求所在配置时读取。保留上一轮各段的完整候选和顺序，
            // 从第一个提示变化的配置重搜。换接触方案、搜索模式或动作集合时从头开始。
            var first = 0;
            List<State>[] beams;
            if (prepared.Previous is { Pass: var last, Beams: var previousBeams } && ReferenceEquals(last.Search, prepared) &&
                last.Refine == refineSweepTiming && last.Recovery == includeRecoveryTechniques)
            {
                beams = previousBeams;
                while (first < patterns.Count && patterns[first].Demands.All(Unchanged)) first++;
                if (first > 0) beam = beams[first - 1];

                bool Unchanged(GameplayDemand d)
                {
                    if ((last.StrikeOnly?.Contains(d.Id) == true) != (strikeOnly?.Contains(d.Id) == true)) return false;
                    // 显式 null 要求按原拍打，缺省则允许尝试不同的时移。
                    if (last.Hints != null && last.Hints.TryGetValue(d.Id, out var start))
                        return shiftHints != null && shiftHints.TryGetValue(d.Id, out var next) && start == next;
                    return shiftHints?.ContainsKey(d.Id) != true;
                }
            }
            else beams = new List<State>[patterns.Count];
            for (var i = first; i < patterns.Count; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                beam = ExpandPattern(i, beam);
                beams[i] = beam;
                _coverageCache.Clear();
                prepared.SweepCache.Clear();
            }
            return (beam, beams);
        }

        private List<State> ExpandPattern(int patternIndex, List<State> beam)
        {
            var patterns = prepared.Patterns;
            var pattern = patterns[patternIndex];
            var alternatives = new List<State>();
            var phrase = prepared.Phrases[patternIndex];
            if (prepared.CompactChords?.Contains(patternIndex) == true)
                AddSharedStrikes(alternatives, beam, prepared, patternIndex);
            var choices = phrase.Candidates(includeRecoveryTechniques);
            foreach (var (technique, inner, timing) in RotationChoices(pattern, choices, prepared.Model, beam,
                         patternIndex + 1 < patterns.Count ? patterns[patternIndex + 1] : null))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (strikeOnly is not null && pattern.Demands.Where((d, i) => strikeOnly.Contains(d.Id) &&
                        (technique.SweepDirections?[i] ?? technique.SweepDirection) != 0).Any()) continue;
                var local = beam;
                if (technique.RequiresSweepContinuation || technique.PreferenceCost != 0)
                {
                    local = new(beam.Count);
                    var cost = technique.PreferenceCost * pattern.Demands.Count;
                    foreach (var state in beam)
                        if (!technique.RequiresSweepContinuation || CanContinueTechnique(state, pattern, technique, shiftHints))
                            local.Add(cost == 0 ? state : state with { Cost = state.Cost + cost });
                }
                if (local.Count == 0) continue;
                for (var i = 0; i < (technique.DemandOrder?.Count ?? pattern.Demands.Count); i++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var index = technique.DemandOrder?[i] ?? i;
                    local = ExpandDemand(local, patternIndex, technique, index, inner, timing?[index]);
                    if (local.Count == 0) break;
                }
                alternatives.AddRange(local);
            }
            return _pruning.Select(alternatives);
        }

        private List<State> ExpandDemand(List<State> local, int patternIndex, TechniqueCandidate technique,
            int index, Motion?[]? inner, double? timing)
        {
            var model = prepared.Model;
            var pattern = prepared.Patterns[patternIndex];
            var demand = pattern.Demands[index];
            var step = prepared.Phrases[patternIndex].Steps[index];
            var direction = technique.SweepDirections?[index] ?? technique.SweepDirection;
            var requiresContinuation = direction != 0 && (technique.RequiresSweepContinuation ||
                index == 1 && pattern.Kind is PatternKind.ChordSweep or PatternKind.HoldSweep &&
                Math.Abs(demand.Start - pattern.Demands[0].Start) < Epsilon);
            var motion = prepared.Motions[demand.Id];
            if (inner?[index] is { } screen)
            {
                motion = [screen];
                var previous = index - (pattern.Kind == PatternKind.ChordStream ? 2 : 1);
                if (previous >= 0 && inner[previous] is not null)
                {
                    step = step with { SweepFrom = pattern.Demands[previous] };
                    requiresContinuation = true;
                }
            }
            else if (direction != 0)
            {
                var key = demand.Id;
                if (!prepared.SweepMotions.TryGetValue(key, out var sweep))
                {
                    sweep = Prepare(SweepFrames(demand), model);
                    prepared.SweepMotions.Add(key, sweep);
                }
                motion = [sweep];
            }
            var motionVariants = MotionVariants(demand, motion, model);
            // 一圈的末拍常和另一只手构成双押。按之前的接触面继续绕弧，不能跳回外键。
            if (inner == null && requiresContinuation && demand.Note.Kind == NoteKind.Tap &&
                local.Any(s => s.Left?.Technique == "screen-rotation" || s.Right?.Technique == "screen-rotation"))
                motionVariants = [.. motionVariants, [ScreenStep(demand, direction, model)]];
            if (prepared.FullSlides.TryGetValue(demand.Id, out var fullSlide))
                motionVariants = [[fullSlide], .. motionVariants];
            if (prepared.ExtraMotions.TryGetValue(demand.Id, out var extra))
                motionVariants = motionVariants.Concat(extra.Select(m => new[] { m })).ToArray();
            var next = new List<State>(local.Count);
            ReadOnlySpan<HandSide> hands = technique.Hands[index] is { } required ? [required] : [HandSide.Left, HandSide.Right];
            foreach (var state in local)
            {
                var assigned = false;
                foreach (var hand in hands)
                foreach (var variant in motionVariants)
                foreach (var shift in variant[0].Technique == "screen-rotation" && requiresContinuation
                             ? InheritRotationShift(_offsets, state, hand)
                             : CandidateShifts(_offsets, demand, variant[0], state, hand, step.Beat, prepared, shiftHints,
                                 refineSweepTiming && direction != 0, timing))
                {
                    var candidate = state;
                    for (var branch = 0; branch < variant.Length; branch++)
                    {
                        var branchHand = branch == 0 ? hand : Other(hand);
                        candidate = Assign(candidate, demand, variant[branch], branchHand, shift,
                            variant[branch].Technique ?? technique.Name, patternIndex, step, direction, branch, requiresContinuation, prepared);
                        if (candidate is null) break;
                    }
                    if (candidate is not null)
                    {
                        next.Add(candidate);
                        assigned = true;
                    }
                }
                // 时机反馈先保留被修正的接触，避免用丢弃 Slide 代替修正其误触。
                if (!requiresContinuation && (shiftHints is null || !shiftHints.ContainsKey(demand.Id)) &&
                    (!assigned || demand.Note.Kind is not (NoteKind.Hold or NoteKind.TouchHold) ||
                        demand.Note.Kind == NoteKind.TouchHold && (HoldingTogether(state.Left, demand.Note) ||
                            HoldingTogether(state.Right, demand.Note))))
                    next.Add(SkipDemand(state, demand, motion.Length, checkCoverage: !assigned ||
                        SharesTail(state.Left, demand.Note) || SharesTail(state.Right, demand.Note)));
            }
            if (next.Count == 0 && requiresContinuation) return next;
            if (next.Count == 0) next.AddRange(local.Select(s => SkipDemand(s, demand, motion.Length)));
            // 高速双列各有自己的提前量。两手都落定后再比较，避免只凭先枚举的半个双押淘汰可衔接的组合。
            var midPair = refineSweepTiming && direction != 0 && step.OpensPair;
            return midPair ? next : _pruning.Select(next);
        }

        private State SkipDemand(State state, GameplayDemand demand, int actions, bool checkCoverage = true)
        {
            if (demand.Note.Kind is NoteKind.TouchHold or NoteKind.Touch)
            {
                var anchor = HoldingTogether(state.Left, demand.Note) ? state.Left :
                    HoldingTogether(state.Right, demand.Note) ? state.Right : null;
                if (anchor != null) return Skip(state, demand, 0) with { Covered = new(demand.Id, [anchor.DemandId]) };
            }
            if (!checkCoverage || demand.Note.Kind is not (NoteKind.Tap or NoteKind.Touch or NoteKind.Slide)) return Skip(state, demand, actions);
            Action? Relevant(Action? action) => action is { Channel: InputChannel.Touch } &&
                action.Start <= demand.End + .3 && action.End >= demand.Start - .3 ? action : null;
            var left = Relevant(state.Left);
            var right = Relevant(state.Right);
            // 同拍 Tap 会先消费同区的触摸边沿，不能再拿同一边沿完成 Touch。
            if (demand.Note.Kind == NoteKind.Tap &&
                (Competes(left) || Competes(right))) return Skip(state, demand, actions);
            bool Competes(Action? active) => active?.Note is { Kind: NoteKind.Touch } touch &&
                Math.Abs(touch.Time - demand.Start) < Epsilon && touch.TouchArea == "A" + demand.Target;
            if (left is null && right is null) return Skip(state, demand, actions);
            // 单手独立落下时，离屏起点不产生输入，也没有另一只手需要在该时刻采样。
            // 相同接触模板可以跨配置和重搜轮次复用。双手和连扫仍保留完整的接近轨迹。
            var single = left is null ? right : right is null ? left : null;
            (IReadOnlyList<InputEvent> Inputs, Dictionary<int, bool> Results) coverage;
            if (single is { Continues: false })
            {
                if (!prepared.SingleCoverage.TryGetValue(single.Contact, out coverage))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    coverage = (new HandReplay([new(single.Hand, single.Frames)]).Events, new());
                    prepared.SingleCoverage.Add(single.Contact, coverage);
                }
            }
            else
            {
                var key = (new ActionKey(left), new ActionKey(right));
                if (!_coverageCache.TryGetValue(key, out coverage))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var tracks = new List<HandTrack>();
                    if (left is not null) tracks.Add(new(HandSide.Left, left.Frames));
                    if (right is not null) tracks.Add(new(HandSide.Right, right.Frames));
                    coverage = (new HandReplay(tracks).Events, new());
                    _coverageCache.Add(key, coverage);
                }
            }
            if (!coverage.Results.TryGetValue(demand.Id, out var covered))
            {
                cancellationToken.ThrowIfCancellationRequested();
                covered = _coverageProbe.IsCoveredByInputs(demand.Note, coverage.Inputs);
                coverage.Results.Add(demand.Id, covered);
            }
            // 已有轨迹顺带完成的需求不增加搜索缺口，最终仍以整曲回放为准。
            return covered ? Skip(state, demand, 0) with
            {
                Covered = new(demand.Id, new[] { left?.DemandId, right?.DemandId }.OfType<int>().ToArray())
            } : Skip(state, demand, actions);
        }

        // 晚出发、同终点同拍收尾的短轨可能正好落在已划长轨上。即使另一手空闲也比较共划，
        // 由实际传感器输入核验，保留独立划法。同起的交叉双轨不属于这种情况。
        private static bool SharesTail(Action? active, ChartNote slide) =>
            active?.Note is { SlidePath.IsWifi: false } previous && slide.SlidePath is { IsWifi: false } &&
            (previous.SlideStartTime < slide.SlideStartTime - Epsilon && previous.EndPosition == slide.EndPosition &&
                Math.Abs(previous.EndTime - slide.EndTime) < Epsilon ||
                active.Technique == "shared-path" && slide.SlideStartTime < active.End);
    }

    private static State Skip(State state, GameplayDemand demand, int actions) =>
        new(state.Left, state.Right, state.Crossed, state.Skipped + actions, state.Cost, state, null, demand);
}
