using static MaiPlay.Core.ContactTrajectoryCompiler;

namespace MaiPlay.Core;

public static partial class HumanPlanner
{
    // 回程跨过了下一串要打的键。上一串扫完即抬手，从新起键落下，保留前后两串的分工。
    private static HandPlan RecoverSweeps(HandPlan plan, HumanMotionModel model, CancellationToken token)
    {
        foreach (var error in plan.Errors)
        {
            if (error.Note.Kind != NoteKind.Tap || !plan.Errors.Contains(error)) continue;
            token.ThrowIfCancellationRequested();
            if (error.DifferenceSeconds < 0)
            {
                var hit = error.Note.Time + error.DifferenceSeconds.Value;
                foreach (var step in plan.Strokes.Where(s => s.SweepFromNoteId != null && s.Channel == InputChannel.Touch &&
                    s.Start > hit && s.Start < error.Note.Time))
                {
                    var from = plan.Strokes.FirstOrDefault(s => s.Hand == step.Hand && s.NoteId == step.SweepFromNoteId);
                    if (from == null || from.End >= hit || plan.Chart.Notes[step.NoteId].Kind != NoteKind.Tap) continue;
                    var track = plan.Replay.TrackFor(step.Hand)!;
                    var frames = track.Frames.TakeWhile(f => f.Time < from.End).ToList();
                    frames.Add(new(from.End, HumanMotionModel.PositionAt(track.Frames, from.End), []));
                    frames.AddRange(track.Frames.SkipWhile(f => f.Time < step.Start));
                    var tracks = plan.Tracks.Select(t => t == track ? track with { Frames = frames } : t).ToArray();
                    if (TechniqueVerification.Replace(plan, tracks, [step with { SweepFromNoteId = null }],
                        model, token, new HashSet<int> { error.Note.Id }) is not { } lifted) continue;
                    plan = lifted;
                    break;
                }
            }
            else if (plan.Gaps.Any(g => g.NoteId == error.Note.Id))
                plan = RecoverStair(plan, error.Note, model, token) ?? plan;
        }
        return plan;
    }

    // 追回等拍楼梯的漏键。若漏在紧随其后的纵连，留一只手在纵连起点，不让扫手折返。
    private static HandPlan? RecoverStair(HandPlan plan, ChartNote miss, HumanMotionModel model, CancellationToken token)
    {
        var taps = plan.Chart.Notes.Where(n => n.Kind != NoteKind.Slide).OrderBy(n => n.Time).ToArray();
        var at = Array.IndexOf(taps, miss);
        var repeated = at + 1 < taps.Length && taps[at + 1].StartPosition == miss.StartPosition &&
            taps[at + 1].Time - miss.Time <= model.PreferredStrikeIntervalSeconds;
        var last = repeated ? at - 1 : at;
        if (last < 2) return null;
        var direction = PatternAnalyzer.ButtonStep(taps[last - 1].StartPosition, taps[last].StartPosition);
        var beat = taps[last].Time - taps[last - 1].Time;
        if (Math.Abs(direction) != 1 || beat <= PlaybackSession.LogicStep || beat > HumanMotionModel.FastSweepIntervalSeconds) return null;
        var first = last - 1;
        while (first > 0 && Math.Abs(taps[first].Time - taps[first - 1].Time - beat) <= PlaybackSession.LogicStep &&
            PatternAnalyzer.ButtonStep(taps[first - 1].StartPosition, taps[first].StartPosition) == direction) first--;
        if (last - first < 2) return null;
        var end = at;
        while (repeated && end + 1 < taps.Length && taps[end + 1].StartPosition == miss.StartPosition &&
            taps[end + 1].Time - taps[end].Time <= model.PreferredStrikeIntervalSeconds) end++;
        var run = taps[first..(end + 1)];
        var repeats = taps[(last + 1)..(end + 1)];
        if (run.Any(n => n.Kind != NoteKind.Tap || n.IsStar) ||
            repeated && (miss.Time <= taps[last].Time || miss.Time - taps[last].Time > model.PreferredStrikeIntervalSeconds) ||
            repeats.Zip(repeats.Skip(1)).Any(p => p.Second.Time - p.First.Time <= Pulse)) return null;
        var ids = run.Select(n => n.Id).ToHashSet();
        if (!TechniqueVerification.SelfContained(plan, ids)) return null;
        var line = taps[first..(last + 1)];
        var side = line.Sum(n => SlidePath.ButtonPosition(n.StartPosition).X) < 0 ? HandSide.Left : HandSide.Right;
        foreach (var hand in new[] { side, Other(side) })
        {
            var strokes = new List<PlannedStroke>();
            var arc = ScreenSweep(line, line.Length, direction, hand, strokes)!;
            var presses = new List<HandFrame>();
            foreach (var n in repeats)
            {
                var p = SlidePath.ButtonPosition(n.StartPosition, CabinetGeometry.ButtonRadius);
                presses.Add(new(n.Time, p, Fingers(p, InputChannel.Button)));
                presses.Add(new(n.Time + Pulse, p, []));
                strokes.Add(new(n.Id, Other(hand), n.Time, n.Time + Pulse, InputChannel.Button));
            }
            var tracks = TechniqueVerification.Join(plan, ids, h => h == hand ? arc : presses, model);
            if (tracks != null && TechniqueVerification.Replace(plan, tracks, strokes, model, token) is { } result)
                return result;
        }
        return null;
    }
}
