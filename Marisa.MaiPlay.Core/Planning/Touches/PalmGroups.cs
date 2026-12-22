using static MaiPlay.Core.ContactTrajectoryCompiler;

namespace MaiPlay.Core;

internal static class PalmGroups
{
    internal static IEnumerable<(ChartPoint Mid, HandContact[] Palm, ChartNote[] Covered)> Placements(ChartNote[] targets)
    {
        var centres = targets.Select(n => TouchCentre(n.TouchArea)).ToArray();
        for (var i = 0; i < targets.Length; i++)
        for (var j = i + 1; j < targets.Length; j++)
        {
            var a = centres[i];
            var b = centres[j];
            var distance = a.DistanceTo(b);
            if (distance < 1e-8 || distance > 2 * PalmHalfLength) continue;
            var mid = ChartPoint.Lerp(a, b, .5);
            var axis = new ChartPoint((b.X - a.X) / distance, (b.Y - a.Y) / distance);
            var palm = Contacts(mid, InputChannel.Touch, ContactProfile.Palm, axis);
            var areas = palm.SelectMany(c => ContactMapper.AreasAt(c.Channel,
                new(mid.X + c.Offset.X, mid.Y + c.Offset.Y), c.Radius)).ToHashSet();
            var covered = targets.Where(n => areas.Contains(n.TouchArea)).ToArray();
            if (covered.Length < 2) continue;
            yield return (mid, palm, covered);
        }
    }

    // 每拍独立落手。判定窗口重叠并不表示可以把两拍的动作合成一掌。
    internal static HandPlan Improve(HandPlan plan, HumanMotionModel model, CancellationToken token)
    {
        foreach (var beat in plan.Chart.Notes.Where(n => n.Kind is NoteKind.Touch or NoteKind.TouchHold)
                     .GroupBy(n => n.Time))
        {
            token.ThrowIfCancellationRequested();
            var groups = HeadJudgements.ConnectedGroups(beat, n => n.TouchArea)
                .Where(g => g.All(n => n.Kind == NoteKind.Touch)).ToArray();
            // 一掌盖不住整拍时，仍可分别处理两侧的小簇。
            for (var i = 0; i < groups.Length; i++)
            for (var j = groups.Length; j > i; j--)
            {
                if (Stamp(plan, groups[i..j], model, token) is not { } stamped) continue;
                plan = stamped;
                i = j - 1;
                break;
            }
        }
        return SplitSides(plan, model, token);
    }

    // 搜索为宽掌避让预留的时移，换成指尖后可能已不再需要。
    internal static HandPlan AlignTaps(HandPlan plan, HumanMotionModel model, CancellationToken token)
    {
        foreach (var stroke in plan.Strokes)
        {
            var note = plan.Chart.Notes[stroke.NoteId];
            if (note.Kind != NoteKind.Touch || stroke.Method != "free" || stroke.Technique != HandTechnique.Strike ||
                Math.Abs(stroke.Start - note.Time) < PlaybackSession.LogicStep ||
                plan.Replay.PoseAt(stroke.Hand, stroke.Start) is not { Contacts: [{ RigidGroup: "fingers" }, _, _, _] } pose)
                continue;
            token.ThrowIfCancellationRequested();
            var ids = new HashSet<int> { note.Id };
            if (!TechniqueVerification.SelfContained(plan, ids)) continue;
            var end = note.Time + Pulse;
            HandFrame[] frames = [new(note.Time, pose.Position, pose.Contacts), new(end, pose.Position, [])];
            var tracks = TechniqueVerification.Join(plan, ids, h => h == stroke.Hand ? frames : null, model);
            if (tracks != null)
                plan = TechniqueVerification.Replace(plan, tracks, [stroke with { Start = note.Time, End = end }],
                    model, token) ?? plan;
        }
        return plan;
    }

    // 合掌后再分手。以实际落掌位置判断左右，组的代表音有时是正中的 C。
    private static HandPlan SplitSides(HandPlan plan, HumanMotionModel model, CancellationToken token)
    {
        foreach (var chord in plan.Chart.Notes.GroupBy(n => n.Time))
        {
            if (chord.Count() < 2 || chord.Count(n => n.Kind == NoteKind.Tap) != 1 ||
                chord.Any(n => n.Kind is not (NoteKind.Touch or NoteKind.Tap))) continue;
            token.ThrowIfCancellationRequested();
            var ids = chord.Select(n => n.Id).ToHashSet();
            var pair = plan.Strokes.Where(s => ids.Contains(s.NoteId)).OrderBy(s => s.Hand).ToArray();
            if (pair is not [{ Hand: HandSide.Left } left, { Hand: HandSide.Right } right] ||
                left.Channel == right.Channel || pair.Any(s => s.Technique != HandTechnique.Strike) ||
                !TechniqueVerification.SelfContained(plan, ids)) continue;
            if (plan.Replay.PoseAt(left.Hand, left.Start) is not { Position.X: > 0 } ||
                plan.Replay.PoseAt(right.Hand, right.Start) is not { Position.X: < 0 }) continue;

            HandFrame[] Frames(PlannedStroke stroke) => plan.Replay.TrackFor(stroke.Hand)!.Frames
                .Where(f => f.Time >= stroke.Start && f.Time <= stroke.End).ToArray();
            var tracks = TechniqueVerification.Join(plan, ids, h => Frames(h == HandSide.Left ? right : left), model);
            if (tracks != null)
                plan = TechniqueVerification.Replace(plan, tracks, [left with { Hand = HandSide.Right },
                    right with { Hand = HandSide.Left }], model, token, affected: ids) ?? plan;
        }
        return plan;
    }

    private static HandPlan? Stamp(HandPlan plan, ChartNote[][] groups, HumanMotionModel model, CancellationToken token)
    {
        var notes = groups.SelectMany(g => g).ToArray();
        if (notes.Length < 2) return null;
        var ids = notes.Select(n => n.Id).ToHashSet();
        var old = plan.Strokes.Where(s => ids.Contains(s.NoteId)).ToArray();
        if (old.Length < 2 || old.Any(s => s.Technique != HandTechnique.Strike) ||
            !TechniqueVerification.SelfContained(plan, ids)) return null;
        var t = notes[0].Time;
        var centres = notes.Select(n => TouchCentre(n.TouchArea)).ToArray();
        var candidates = Placements(notes).Where(p => groups.All(g => g.Count(p.Covered.Contains) * 2 > g.Length))
            .OrderByDescending(p => p.Covered.Length)
            .ThenBy(p => centres.Sum(p.Mid.DistanceTo));
        foreach (var (mid, palm, hits) in candidates)
        {
            var primary = hits[0].Id;
            var covered = notes.Where(n => n.Id != primary).Select(n => new CoveredDemand(n.Id, [primary])).ToArray();
            HandFrame[] frames = [new(t, mid, palm), new(t + Pulse, mid, [])];
            foreach (var hand in old.Select(s => s.Hand).Distinct().OrderBy(h => h == HandSide.Left ? mid.X : -mid.X))
            {
                var tracks = TechniqueVerification.Join(plan, ids, h => h == hand ? frames : null, model);
                if (tracks == null) continue;
                PlannedStroke strike = new(primary, hand, t, t + Pulse, InputChannel.Touch) { Method = "cluster-touch" };
                var result = TechniqueVerification.Replace(plan, tracks, [strike], model, token, replaced: ids, covered: covered);
                if (result != null) return result;
            }
        }
        return null;
    }
}
