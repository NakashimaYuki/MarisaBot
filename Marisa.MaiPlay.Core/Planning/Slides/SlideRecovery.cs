using static MaiPlay.Core.ContactTrajectoryCompiler;

namespace MaiPlay.Core;

/// <summary>复打和错位滑轨共用一段空档时，从上一次松手到下一次落键重新分配时间。</summary>
internal static class SlideRecovery
{
    private const double Tick = PlaybackSession.LogicStep;
    private const double Epsilon = 1e-8;

    internal static HandPlan Improve(HandPlan plan, HumanMotionModel model, CancellationToken token)
    {
        foreach (var error in plan.Errors)
        {
            var slide = error.Note;
            if (slide.SlidePath is not { Segments: [{ Shape: "-" }] } ||
                plan.Strokes.Any(s => s.NoteId == slide.Id) ||
                !plan.Gaps.Any(g => g.NoteId == slide.Id) ||
                plan.Diagnostics!.SlideConnections.Any(c => c.PreviousId == slide.Id || c.NextId == slide.Id)) continue;
            token.ThrowIfCancellationRequested();
            plan = FillGap(plan, slide, model, token) ?? plan;
        }
        return plan;
    }

    // 先找能走完全程的空档。星头已被前一划带过或必须让给复打时，试从可跳区之后接入。
    private static HandPlan? FillGap(HandPlan plan, ChartNote slide, HumanMotionModel model, CancellationToken token)
    {
        var path = slide.SlidePath!;
        var probe = new DemandCoverageProbe(plan.Chart);
        var speed = model.MaxSpeedMillimetersPerSecond / model.Geometry.JudgementRadiusMillimeters;
        double Travel(ChartPoint p, ChartPoint q) => Math.Max(Tick, p.DistanceTo(q) / speed + Epsilon);
        var candidates = new List<(HandTrack Track, PlannedStroke[] Keep, HandFrame[] Frames, double Cost)>();
        foreach (var track in plan.Tracks)
        {
            var keep = plan.Strokes.Where(s => s.Hand == track.Hand).ToArray();
            var limit = slide.EndTime + HeadJudgements.EarlyInputWindow;
            var earliest = Math.Max(slide.Time, slide.SlideStartTime - HeadJudgements.EarlyInputWindow);
            for (var i = 1; i < keep.Length; i++)
            {
                var prev = keep[i - 1];
                var next = keep[i];
                if (prev.End > limit) break;
                if (next.Start < earliest || next.SweepFromNoteId != null || next.Start - prev.End < 3 * Tick) continue;
                var from = HumanMotionModel.PositionAt(track.Frames, prev.End);
                var to = HumanMotionModel.PositionAt(track.Frames, next.Start);
                var endPoint = path.PointAt(1);
                var latest = Math.Min(limit, next.Start - Travel(endPoint, to));
                foreach (var fraction in new[] { 0d, .25, .5 })
                {
                    var startPoint = path.PointAt(fraction);
                    var enter = Math.Max(earliest, prev.End + Travel(from, startPoint));
                    var minimum = Travel(startPoint, endPoint);
                    if (latest - enter < minimum) continue;
                    var duration = Math.Clamp(slide.Duration * (1 - fraction), minimum, latest - enter);
                    var last = Math.Max(enter, latest - duration);
                    var start = Math.Clamp(slide.EndTime - duration, enter, last);
                    foreach (var t in new[] { start, enter, last }.Distinct())
                    {
                        var frames = ContactFrames([new(t, startPoint), new(t + duration, endPoint)], InputChannel.Touch, 0);
                        var cost = fraction * slide.Duration + Math.Abs(t + duration - slide.EndTime) + minimum / duration * Tick;
                        candidates.Add((track, keep, frames, cost));
                    }
                }
            }
        }
        foreach (var (track, keep, frames, _) in candidates.OrderBy(c => c.Cost))
        {
            token.ThrowIfCancellationRequested();
            if (!probe.IsCovered(slide, [new(track.Hand, frames)])) continue;
            if (FanSweep.Join(track, keep, [], frames, model) is not { } joined) continue;
            var stroke = new PlannedStroke(slide.Id, track.Hand, frames[0].Time, frames[^1].Time,
                InputChannel.Touch, HandTechnique.Slide) { Method = "slide-gap" };
            if (TechniqueVerification.Replace(plan, plan.Tracks.Select(t => t == track ? joined : t).ToArray(),
                [stroke], model, token) is { } result) return result;
        }
        return null;
    }
}
