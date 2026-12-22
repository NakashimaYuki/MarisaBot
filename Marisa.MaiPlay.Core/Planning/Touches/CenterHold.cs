using static MaiPlay.Core.ContactTrajectoryCompiler;

namespace MaiPlay.Core;

/// <summary>掌根守 C，掌缘顺着本侧的 B、E 区滚动。空手专管另一列。</summary>
internal static class CenterHold
{
    internal static HandPlan Improve(HandPlan plan, HumanMotionModel model, CancellationToken token)
    {
        foreach (var note in plan.Chart.Notes.Where(n => n is { Kind: NoteKind.TouchHold, TouchArea: "C" }))
        {
            token.ThrowIfCancellationRequested();
            if (Stationary(plan, note) is not { } anchor) continue;
            var (hold, home, end) = anchor;

            var touches = plan.Chart.Notes.Where(n => n.Kind == NoteKind.Touch && n.Time > hold.Start &&
                n.Time < Math.Min(note.EndTime, hold.End) - PlaybackSession.LogicStep).OrderBy(n => n.Time).ToArray();
            if (touches.Length < 2) continue;
            var ids = touches.Select(n => n.Id).Append(note.Id).ToHashSet();
            if (!TechniqueVerification.SelfContained(plan, ids))
            {
                // 尾拍的同押仍由守手参与时，必须把这一拍整个带入分工。
                touches = [.. touches, .. plan.Chart.Notes.Where(n => n.Kind == NoteKind.Touch &&
                    Math.Abs(n.Time - note.EndTime) < 1e-7 && n.Time < hold.End - PlaybackSession.LogicStep)];
                ids.UnionWith(touches.Select(n => n.Id));
                if (!TechniqueVerification.SelfContained(plan, ids)) continue;
            }
            var side = hold.Hand == HandSide.Right ? 1 : -1;
            var pivot = touches.Where(n => n.TouchArea[0] is 'B' or 'E' &&
                SlidePath.TouchPosition(n.TouchArea).X * side >= -1e-7).ToArray();
            if (pivot.Length == 0 || pivot.Length == touches.Length) continue;
            var other = touches.Except(pivot).ToArray();
            if (Move(plan, hold, home, end, pivot, other, ids, model, token) is { } better)
                plan = better;
        }
        return plan;
    }

    private static (PlannedStroke Hold, HandFrame Home, HandFrame End)? Stationary(HandPlan plan, ChartNote note)
    {
        if (plan.Strokes.FirstOrDefault(s => s.NoteId == note.Id) is not { } hold) return null;
        var segment = plan.Replay.TrackFor(hold.Hand)!.Frames.Where(f => f.Time >= hold.Start && f.Time <= hold.End).ToArray();
        if (segment is not [{ Contacts: [{ Id: "palm", Channel: InputChannel.Touch }] } home, var end] ||
            home.Position != end.Position || end.Contacts.Count != 0) return null;
        return (hold, home, end);
    }

    // 连续转圈时让掌缘贴住 C。一次长按内保持同一支点，离屏后下一次落掌可以换手。
    internal static HandPlan MakeRoom(HandPlan plan, HumanMotionModel model, CancellationToken token,
        double from = double.NegativeInfinity, double until = double.PositiveInfinity,
        Func<IReadOnlyList<SlideTrace>, bool>? acceptTrace = null)
    {
        foreach (var n in plan.Chart.Notes.Where(n => n is { Kind: NoteKind.TouchHold, TouchArea: "C" } &&
            n.Duration > model.PreferredStrikeIntervalSeconds && n.Time < until && n.EndTime > from))
        {
            token.ThrowIfCancellationRequested();
            if (Stationary(plan, n) is not { } anchor) continue;
            var (hold, home, end) = anchor;
            var actions = plan.Strokes.Where(s => s.Hand != hold.Hand && s.Start < hold.End && s.End > hold.Start).ToArray();
            if (actions.Length == 0) continue;
            var begin = hold.Start - model.PreferredStrikeIntervalSeconds;
            var finish = hold.End + model.PreferredStrikeIntervalSeconds;
            var before = Overlaps(PlayerMotion.ForReplay(plan.Replay), begin, finish);
            if (before == 0) continue;

            // 把整个锁手期间的星和夹音一起交换。预划和补尾之间确实抬手时可分别交换。
            var exchange = actions[0].SweepFromNoteId == null && actions.Any(a => a.Technique == HandTechnique.Slide) &&
                !actions.Any(s => plan.Chart.Notes[s.NoteId].Kind is NoteKind.Hold or NoteKind.TouchHold);
            var ids = new HashSet<int> { hold.NoteId };
            HandTrack[]? Join(ChartPoint p, bool swap)
            {
                HandFrame[] placed = [home with { Position = p }, end with { Position = p }];
                return swap ? Exchange(plan, hold, actions, placed, model)
                    : TechniqueVerification.Join(plan, ids, h => h == hold.Hand ? placed : null, model);
            }

            var choices = new List<(ChartPoint Target, bool Swap, int Hits)>();
            foreach (var swap in exchange ? new[] { false, true } : [false])
            {
                var hand = swap ? actions[0].Hand : hold.Hand;
                foreach (var r in new[] { .75, 1.25 })
                foreach (var step in new[] { 3, 2, 0, 1, -1, -2, 4, 5 })
                {
                    token.ThrowIfCancellationRequested();
                    var p = SlidePath.Polar((hand == HandSide.Left ? 6 - step : step) * Math.PI / 6, r * PalmRadius);
                    if (!ContactMapper.AreasAt(InputChannel.Touch, p, PalmRadius).Contains("C") ||
                        Join(p, swap) is not { } tracks || model.AnalyzeCollisions(tracks).Count != 0) continue;
                    var hits = Overlaps(new PlayerMotion(tracks, begin, finish), begin, finish);
                    if (hits < before) choices.Add((p, swap, hits));
                }
            }
            foreach (var (target, swap, _) in choices.OrderBy(c => c.Hits))
            {
                token.ThrowIfCancellationRequested();
                var tracks = Join(target, swap)!;
                PlannedStroke[] added = [hold];
                if (swap)
                {
                    var moved = actions.Select(s => s.NoteId).ToHashSet();
                    added = [hold with { Hand = actions[0].Hand }, .. actions.Select(s => s with { Hand = hold.Hand }),
                        .. plan.Strokes.Where(s => moved.Contains(s.NoteId) && !actions.Contains(s))];
                }
                var trial = TechniqueVerification.Replace(plan, tracks, added, model, token, acceptTrace: acceptTrace);
                if (trial == null || Overlaps(PlayerMotion.ForReplay(trial.Replay), begin, finish) >= before) continue;
                plan = trial;
                break;
            }
        }
        return plan;
    }

    private static int Overlaps(PlayerMotion pose, double start, double end)
    {
        var hits = 0;
        for (var i = (long)Math.Ceiling(start * PlaybackSession.LogicHz); i <= end * PlaybackSession.LogicHz; i++)
            if (PlayerMotion.Overlap(pose.At(i * PlaybackSession.LogicStep))) hits++;
        return hits;
    }

    private static HandTrack[]? Exchange(HandPlan plan, PlannedStroke hold, PlannedStroke[] actions, HandFrame[] anchor,
        HumanMotionModel model)
    {
        var original = plan.Replay.TrackFor(actions[0].Hand)!;
        var path = original.Frames.Where(f => f.Time >= actions[0].Start && f.Time <= actions[^1].End).ToArray();
        if (path.Length < 2 || path[0].Time != actions[0].Start || path[^1].Time != actions[^1].End || path[^1].Contacts.Count != 0)
            return null;
        var pivot = FanSweep.Join(original, plan.Strokes.Where(s => s.Hand == original.Hand && !actions.Contains(s)),
            actions, anchor, model);
        if (pivot == null) return null;
        var mover = FanSweep.Join(plan.Replay.TrackFor(hold.Hand), plan.Strokes.Where(s => s.Hand == hold.Hand && s != hold),
            [hold], path, model);
        if (mover == null) return null;
        return pivot.Hand == HandSide.Left ? [pivot, mover] : [mover, pivot];
    }

    private static HandPlan? Move(HandPlan plan, PlannedStroke hold, HandFrame home, HandFrame end,
        ChartNote[] pivot, ChartNote[] other, HashSet<int> ids, HumanMotionModel model, CancellationToken token)
    {
        var held = new List<HandFrame> { home };
        var reach = model.PreferredStrikeIntervalSeconds / 2;
        foreach (var n in pivot)
        {
            var gap = n.Time - held[^1].Time;
            if (gap < PlaybackSession.LogicStep) return null;
            if (gap > 2 * reach)
            {
                if (held.Count > 1) held.Add(home with { Time = held[^1].Time + reach });
                held.Add(home with { Time = n.Time - reach });
            }
            // B 区只滚过分界，避免掌缘过早压住下一格。E 区要伸远些，掌根仍在 C 内。
            var target = SlidePath.TouchPosition(n.TouchArea);
            var distance = n.TouchArea[0] == 'B' ? .65 * PalmRadius : 1.5 * PalmRadius;
            var point = ChartPoint.Lerp(default, target, distance / target.DistanceTo(default));
            held.Add(home with { Time = n.Time, Position = point });
        }
        if (end.Time - held[^1].Time > reach)
            held.Add(home with { Time = held[^1].Time + reach });
        held.Add(end);
        var local = new HandReplay([new(hold.Hand, held)]).Events;
        var probe = new DemandCoverageProbe(plan.Chart);
        if (local.Where(e => e.Area == "C").ToArray() is not [{ IsDown: true } down, { IsDown: false } up] ||
            down.Source != up.Source || up.Time < hold.End || pivot.Any(n => !probe.IsCoveredByInputs(n, local))) return null;

        var covered = pivot.Select(n => new CoveredDemand(n.Id, [hold.NoteId])).ToList();
        var free = hold.Hand == HandSide.Left ? HandSide.Right : HandSide.Left;
        var actions = new List<PlannedStroke> { hold with { Method = "anchored-touch" } };
        var moving = new List<HandFrame>();
        var rows = other.GroupBy(n => n.Time).Select(g => g.ToArray()).ToArray();
        bool Continues(int i) => i > 0 && i < rows.Length &&
            rows[i][0].Time - rows[i - 1][0].Time <= model.PreferredStrikeIntervalSeconds &&
            rows[i] is [{ TouchArea: ['B', _] } a] && rows[i - 1] is [{ TouchArea: ['B', _] } b] &&
            Math.Abs(PatternAnalyzer.ButtonStep(a.StartPosition, b.StartPosition)) == 1;
        for (var i = 0; i < rows.Length; i++)
        {
            var row = rows[i];
            var n = row[0];
            var points = row.Select(t => SlidePath.TouchPosition(t.TouchArea)).ToArray();
            var p = new ChartPoint(points.Average(t => t.X), points.Average(t => t.Y));
            if (row.Length == 1 && n.TouchArea[0] == 'B')
                p = ChartPoint.Lerp(default, p, 1 + PalmRadius / 2 / p.DistanceTo(default));
            var areas = ContactMapper.AreasAt(InputChannel.Touch, p, PalmRadius);
            if (row.Any(t => !areas.Contains(t.TouchArea)) || moving.Count > 0 && moving[^1].Time >= n.Time) return null;
            covered.AddRange(row.Skip(1).Select(t => new CoveredDemand(t.Id, [n.Id])));
            var next = Continues(i + 1);
            var release = next ? rows[i + 1][0].Time : n.Time + Pulse;
            moving.Add(new(n.Time, p, Contacts(p, InputChannel.Touch, ContactProfile.Palm)));
            if (!next) moving.Add(new(release, p, []));
            actions.Add(new(n.Id, free, n.Time, release, InputChannel.Touch,
                next || Continues(i) ? HandTechnique.Rotation : HandTechnique.Strike)
            {
                Method = "touch-lane", SweepFromNoteId = Continues(i) ? rows[i - 1][0].Id : null
            });
        }

        var inputs = new HandReplay([new(free, moving)]).Events;
        if (other.Any(n => !probe.IsCoveredByInputs(n, inputs))) return null;
        var tracks = TechniqueVerification.Join(plan, ids, h => h == free ? moving : held, model);
        if (tracks == null) return null;
        var trial = TechniqueVerification.Replace(plan, tracks, actions, model, token, replaced: ids, covered: covered);
        return trial != null && (trial.ErrorCount < plan.ErrorCount ||
            TechniqueVerification.LessOverlap(plan, trial, hold.Start - reach, hold.End + reach)) ? trial : null;
    }
}
