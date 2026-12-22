namespace MaiPlay.Core;

/// <summary>用局部回放检查候选动作，最终成绩仍以整谱判定为准。</summary>
internal sealed class DemandCoverageProbe(Chart source)
{
    public bool IsCovered(ChartNote note, IReadOnlyList<HandTrack> tracks) =>
        tracks.Count != 0 && IsCoveredByInputs(note, new HandReplay(tracks).Events);

    public bool IsCoveredByInputs(ChartNote note, IEnumerable<InputEvent> inputs)
    {
        if (note.Kind is not (NoteKind.Tap or NoteKind.Touch or NoteKind.TouchHold or NoteKind.Slide)) return false;

        // 平移整数个逻辑采样周期，保留判定相位并避免从整首谱面的起点重放。
        var origin = Math.Floor(note.Time * PlaybackSession.LogicHz) / PlaybackSession.LogicHz;
        var localNote = note with { Id = 0, Time = note.Time - origin, SlideStartTime = note.SlideStartTime - origin };
        var chart = source with { Notes = [localNote], Duration = localNote.EndTime };
        var session = new PlaybackSession(chart, PlayMode.Algorithm,
            inputs.Select(input => input with { Time = input.Time - origin }));
        session.Advance(session.FinishTime);
        return session.GetResult(localNote)?.Grade == AchievementGrade.Perfect;
    }

    // 同拍 Touch 可能成组结算，也可能和按键共用边沿。一起回放，保留原时间轴的采样相位。
    public bool IsCoveredTogether(IEnumerable<ChartNote> group, IReadOnlyList<InputEvent> inputs)
    {
        var notes = group.Select((note, i) => note with { Id = i }).ToArray();
        var chart = source with { Notes = notes, Duration = notes.Max(n => n.EndTime) };
        var session = new PlaybackSession(chart, PlayMode.Algorithm, inputs);
        session.Advance(session.FinishTime);
        return notes.All(n => session.GetResult(n)?.Grade == AchievementGrade.Perfect);
    }
}
