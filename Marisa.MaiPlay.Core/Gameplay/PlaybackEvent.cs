namespace MaiPlay.Core;

public enum PlayMode { AutoPlay, Algorithm }
public enum NoteState { Pending, Active, Perfect, Miss, Great, Good }
public enum PlaybackEventKind { Started, Perfect, Miss, Great, Good, Held, Released }

public sealed record PlaybackEvent(PlaybackEventKind Kind, ChartNote Note, double Time)
{
    public AchievementGrade Grade { get; init; } = Kind == PlaybackEventKind.Miss ? AchievementGrade.Miss : AchievementGrade.Perfect;
    public double? DifferenceSeconds { get; init; }
    public string TimingKind { get; init; } = "ideal";
    public string Reason { get; init; } = "";
    public bool IsFinal => Kind is PlaybackEventKind.Perfect or PlaybackEventKind.Great or PlaybackEventKind.Good or PlaybackEventKind.Miss;
    public bool IsFast => DifferenceSeconds < 0;
    public bool IsLate => !IsFast && Grade is not (AchievementGrade.Perfect or AchievementGrade.Miss or AchievementGrade.TooFast);

    public static PlaybackEventKind KindFor(AchievementGrade grade) => grade switch
    {
        AchievementGrade.Miss or AchievementGrade.TooFast => PlaybackEventKind.Miss,
        AchievementGrade.FastGood or AchievementGrade.LateGood => PlaybackEventKind.Good,
        AchievementGrade.FastGreat or AchievementGrade.FastGreat2nd or AchievementGrade.FastGreat3rd or
            AchievementGrade.LateGreat or AchievementGrade.LateGreat2nd or AchievementGrade.LateGreat3rd => PlaybackEventKind.Great,
        _ => PlaybackEventKind.Perfect
    };
}
