using System.Runtime.InteropServices;

namespace MaiPlay.Core;

public static partial class HumanPlanner
{
    // 每轮独占工作区。候选按缺口数、成本和生成次序排列，保留同分时的稳定顺序。
    private sealed class BeamPruning(int width, PreparedSearch search)
    {
        private readonly record struct Layout(int? Left, int LeftDirection, int LeftBranch, bool LeftFull,
            int? Right, int RightDirection, int RightBranch, bool RightFull);
        private readonly record struct Ranked(State State, double Cost, int Order);
        private readonly List<Ranked> _ranked = [];
        private readonly List<Ranked> _unique = [];
        private readonly List<Ranked> _selected = [];
        private readonly List<Ranked> _earliest = [];
        private readonly HashSet<(ActionKey, ActionKey, bool)> _seen = [];
        private readonly Dictionary<Layout, (Ranked Left, Ranked Right)> _layouts = [];
        private readonly HashSet<State> _included = new(ReferenceEqualityComparer.Instance);

        private static int Compare(Ranked a, Ranked b)
        {
            var skipped = a.State.Skipped.CompareTo(b.State.Skipped);
            if (skipped != 0) return skipped;
            var cost = a.Cost.CompareTo(b.Cost);
            return cost != 0 ? cost : a.Order.CompareTo(b.Order);
        }

        public List<State> Select(List<State> states)
        {
            if (states.Count <= 1) return states;
            _ranked.Clear();
            _unique.Clear();
            _selected.Clear();
            _earliest.Clear();
            _seen.Clear();
            _layouts.Clear();
            _included.Clear();
            var minimum = int.MaxValue;
            foreach (var s in states) minimum = Math.Min(minimum, s.Skipped);
            // 有足够多的不同布局与时机时，带额外缺口的候选无需计算前瞻。
            Rank(states, minimum, true);
            // 合并打法时常只有一组已剪枝候选。宽度足够且没有同分时，布局优先级
            // 不会改变入选集合或排序，只需按原排名去重。同分仍走完整的稳定排序。
            if (_ranked.Count == states.Count && states.Count <= width && !HasTies())
            {
                var ordered = new List<State>(states.Count);
                foreach (var row in _ranked)
                {
                    var s = row.State;
                    if (_seen.Add((new(s.Left), new(s.Right), s.Crossed))) ordered.Add(s);
                }
                return ordered;
            }
            foreach (var row in _ranked)
            {
                var s = row.State;
                if (!_seen.Add((new(s.Left), new(s.Right), s.Crossed))) continue;
                _unique.Add(row);
                var l = s.Left;
                var r = s.Right;
                var layout = new Layout(l?.DemandId, l?.Direction ?? 0, l?.Branch ?? 0, l?.FullSlide ?? false,
                    r?.DemandId, r?.Direction ?? 0, r?.Branch ?? 0, r?.FullSlide ?? false);
                ref var pair = ref CollectionsMarshal.GetValueRefOrAddDefault(_layouts, layout, out var exists);
                if (!exists)
                {
                    pair = (row, row);
                    Select(row);
                    if (_selected.Count == width) break;
                }
                else
                {
                    if (l?.End < pair.Left.State.Left?.End) pair.Left = row;
                    if (r?.End < pair.Right.State.Right?.End) pair.Right = row;
                }
            }
            if (_selected.Count < width)
            {
                // 同一布局还要保留两只手分别最早释放的状态，避免把长按后唯一可行的衔接剪掉。
                foreach (var (left, right) in _layouts.Values)
                {
                    _earliest.Add(left with { Order = _earliest.Count });
                    _earliest.Add(right with { Order = _earliest.Count });
                }
                _earliest.Sort(Compare);
                foreach (var row in _earliest)
                {
                    Select(row);
                    if (_selected.Count == width) break;
                }
            }
            if (_selected.Count < width)
            {
                // 第一遍已按稳定顺序去重。保留 seen，让额外缺口的候选也沿用相同的去重条件。
                foreach (var row in _unique)
                {
                    Select(row);
                    if (_selected.Count == width) break;
                }
                if (_selected.Count < width && _ranked.Count < states.Count)
                {
                    _ranked.Clear();
                    Rank(states, minimum, false);
                    Fill();
                }
            }
            _selected.Sort(Compare);
            var result = new List<State>(_selected.Count);
            foreach (var row in _selected) result.Add(row.State);
            return result;
        }

        private void Select(Ranked row)
        {
            if (_included.Add(row.State)) _selected.Add(row with { Order = _selected.Count });
        }

        private bool HasTies()
        {
            for (var i = 1; i < _ranked.Count; i++)
                if (_ranked[i].Cost.CompareTo(_ranked[i - 1].Cost) == 0) return true;
            return false;
        }

        private void Fill()
        {
            foreach (var row in _ranked)
            {
                var s = row.State;
                if (!_seen.Add((new(s.Left), new(s.Right), s.Crossed))) continue;
                Select(row);
                if (_selected.Count == width) break;
            }
        }

        private void Rank(List<State> states, int minimum, bool first)
        {
            foreach (var s in states)
                if ((s.Skipped == minimum) == first)
                    _ranked.Add(new(s, s.Cost + TailLookahead(s, search, search.Model), _ranked.Count));
            _ranked.Sort(Compare);
        }
    }

    // 只用于剪枝，不累加到动作成本；后续动作到来后仍按实际轨迹计算。
    private static double TailLookahead(State state, PreparedSearch prepared, HumanMotionModel model)
    {
        if (prepared.ChainTails.Count == 0) return 0;
        var active = state.Left is { } a && prepared.ChainTails.ContainsKey(a.DemandId) ? a : null;
        if (state.Right is { } b && (active == null || b.Start > active.Start) &&
            prepared.ChainTails.ContainsKey(b.DemandId)) active = b;
        if (active is null) return 0;
        var tail = prepared.ChainTails[active.DemandId];
        var groups = prepared.TailInputs[tail.Id];
        if (groups.Length == 0) return 0;
        var progress = Math.Max(state.Left?.Start ?? double.NegativeInfinity, state.Right?.Start ?? double.NegativeInfinity);
        (ChartPoint Position, double Time) Exit(HandSide hand)
        {
            var action = hand == HandSide.Left ? state.Left : state.Right;
            if (action == active && active.DemandId != tail.Id)
                return (tail.SlidePath!.PointAt(1), tail.EndTime);
            return (action?.Last ?? Rest(hand), action?.End ?? 0);
        }
        var left = Exit(HandSide.Left);
        var right = Exit(HandSide.Right);
        double Cost((ChartPoint Position, double Time) from, GameplayDemand demand)
        {
            var to = demand.Channel == InputChannel.Button ? SlidePath.ButtonPosition(demand.Note.StartPosition, CabinetGeometry.ButtonRadius)
                : ContactTrajectoryCompiler.TouchCentre(demand.Note.TouchArea);
            var distance = model.Geometry.DistanceMillimeters(from.Position, to);
            var duration = Math.Max(PlaybackSession.LogicStep, demand.Start - from.Time);
            var excess = Math.Max(0, distance / duration / model.PreferredSpeedMillimetersPerSecond - 1);
            return .15 * Math.Pow(distance / model.Geometry.JudgementRadiusMillimeters, 2) / Math.Min(duration, 1) + .15 * excess * excess;
        }
        var total = 0d;
        foreach (var group in groups)
        {
            var first = group[0];
            if (first.Start <= progress + Epsilon) continue;
            if (group.Length >= 2)
                total += Math.Min(Cost(left, first) + Cost(right, group[1]), Cost(right, first) + Cost(left, group[1]));
            else total += Math.Min(Cost(left, first), Cost(right, first));
        }
        return total;
    }
}
