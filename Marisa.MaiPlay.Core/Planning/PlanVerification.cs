namespace MaiPlay.Core;

internal static class PlanVerification
{
    internal static (PlaybackEvent[] Results, decimal Achievement, int DXScore) Replay(
        Chart chart, HandReplay replay, CancellationToken token) => Replay(chart, replay, token, out _);

    internal static (PlaybackEvent[] Results, decimal Achievement, int DXScore) Replay(
        Chart chart, HandReplay replay, CancellationToken token, out IReadOnlyList<SlideTrace> trace)
    {
        var session = new PlaybackSession(chart, PlayMode.Algorithm, replay.Events);
        var results = new List<PlaybackEvent>();
        for (var time = Math.Min(0, chart.Notes.Select(n => n.Time).DefaultIfEmpty(0).Min() - 1); time < session.FinishTime; time += 1)
        {
            token.ThrowIfCancellationRequested();
            results.AddRange(session.Advance(time).Where(e => e.IsFinal));
        }
        token.ThrowIfCancellationRequested();
        results.AddRange(session.Advance(session.FinishTime + .1).Where(e => e.IsFinal));
        trace = session.SlideTrace;
        return (results.ToArray(), session.Achievement.Percentage, session.DXScore);
    }
}
