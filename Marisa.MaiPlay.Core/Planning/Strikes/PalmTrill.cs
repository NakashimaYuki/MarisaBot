using static MaiPlay.Core.ContactTrajectoryCompiler;

namespace MaiPlay.Core;

// 超高速相邻交互。外手往返扫键，内手一掌接两音。前面若有二连和相邻键交替，保持同一分工。
internal static class PalmTrill
{
    internal static HandPlan Improve(HandPlan plan, HumanMotionModel model, double delay, CancellationToken token)
    {
        var notes = plan.Chart.Notes.Where(n => n.Kind != NoteKind.Slide).OrderBy(n => n.Time).ToArray();
        bool Single(int i) => notes[i] is { Kind: NoteKind.Tap, IsStar: false } &&
            (i == 0 || notes[i - 1].Time < notes[i].Time) && (i + 1 == notes.Length || notes[i + 1].Time > notes[i].Time);
        int Key(int i) => notes[i].StartPosition;
        bool Adjacent(int i) => Math.Abs(PatternAnalyzer.ButtonStep(Key(i), Key(i + 1))) == 1;
        var interval = model.PreferredStrikeIntervalSeconds;
        for (var i = 0; i + 7 < notes.Length; i++)
        {
            if (!Single(i) || !Single(i + 1) || !Adjacent(i)) continue;
            var step = notes[i + 1].Time - notes[i].Time;
            if (step >= .05 - 1e-8 || 2 * step >= interval) continue;
            bool OnBeat(int k)
            {
                var gap = notes[k].Time - notes[k - 1].Time;
                return Single(k) && gap < .05 - 1e-8 && Math.Abs(gap - step) <= PlaybackSession.LogicStep;
            }
            var end = i + 2;
            while (end < notes.Length && OnBeat(end) && Key(end) == Key(end - 2)) end++;
            if (end - i < 8) continue;
            token.ThrowIfCancellationRequested();
            end -= (end - i) % 4;
            var first = i;
            if (delay > 0 && Math.Abs(step - delay) <= 2 * (HeadJudgements.TapCriticalWindow - PlaybackSession.LogicStep))
                while (first >= 4 && Single(first - 4) && OnBeat(first - 3) && OnBeat(first - 2) &&
                    OnBeat(first - 1) && OnBeat(first) && Key(first - 4) == Key(first - 3) && Adjacent(first - 2))
                    first -= 4;

            // 与对拍同样按整段负荷判断。孤立的短交互继续逐音打，前面同拍速的连续出张计入负荷。
            var span = notes[end - 1].Time - notes[first].Time;
            var deficit = 0d;
            for (var j = first + 2; j < end; j++)
                deficit += interval - (notes[j].Time - notes[j - 2].Time);
            if (span < 4 * interval || deficit < 2 * interval)
            {
                i = end - 1;
                continue;
            }
            var outer = SlidePath.ButtonPosition(Key(first)).X > 0 ? HandSide.Right : HandSide.Left;
            plan = TryPlay(plan, notes[first..end], i - first, outer, model, delay, token) ?? plan;
            i = end - 1;
        }
        return plan;
    }

    private static HandPlan? TryPlay(HandPlan plan, ChartNote[] run, int lead, HandSide outer,
        HumanMotionModel model, double delay, CancellationToken token)
    {
        var ids = run.Select(n => n.Id).ToHashSet();
        if (!TechniqueVerification.SelfContained(plan, ids)) return null;
        var inner = outer == HandSide.Right ? HandSide.Left : HandSide.Right;
        var buttons = new List<HandFrame>();
        var glass = new List<HandFrame>();
        var strokes = new List<PlannedStroke>();
        var covered = new List<CoveredDemand>();
        for (var i = 0; i < run.Length; i += 4)
        {
            if (i < lead)
            {
                if (!PinchStrike.AddPinch(run[i], run[i + 1], outer, buttons, strokes, covered, delay)) return null;
            }
            else if (!PalmAlternation.AddPair(run, i, outer, buttons, strokes, covered, false, 0)) return null;
            if (!PalmAlternation.AddPair(run, i + 2, inner, glass, strokes, covered, true, PalmRadius / 2)) return null;
        }
        var tracks = TechniqueVerification.Join(plan, ids, h => h == outer ? buttons : glass, model);
        return tracks == null ? null : TechniqueVerification.Replace(plan, tracks, strokes, model, token,
            replaced: ids, covered: covered);
    }
}
