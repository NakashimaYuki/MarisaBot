namespace MaiPlay.Core;

public static partial class HumanPlanner
{
    // 回放中提前触发的外键、被滑轨代打的复打，优先尝试让前一组轨道在早窗前收手。
    private static HandPlan? PlanGuidedPassages(Chart chart, IReadOnlyList<GameplayDemand> demands,
        HumanPlannerOptions options, PreparedSearch prepared, HandPlan initial, CancellationToken token)
    {
        var affected = PlannerTimingFeedback.EarlyButtonContacts(initial)
            .Select(t => (Slide: t.Action.NoteId, Button: t.Button))
            .Concat(initial.Diagnostics!.CoveredDemands.SelectMany(c =>
                c.ActionDemandIds.Select(id => (Slide: id, Button: chart.Notes[c.DemandId]))))
            .Where(t => (t.Button.Kind is NoteKind.Tap or NoteKind.Hold) &&
                chart.Notes[t.Slide].Kind == NoteKind.Slide && prepared.Continuity.GetValueOrDefault(t.Slide).Lead != null)
            .ToLookup(t => chart.Notes[t.Slide].SlideStartTime, t => t.Button);
        if (affected.Count == 0) return null;

        var timed = new Dictionary<int, Motion[]>(prepared.Motions);
        var strikes = new HashSet<int>();
        var targets = new HashSet<int>();
        foreach (var slide in demands)
        {
            if (slide.Note.Kind != NoteKind.Slide || !affected.Contains(slide.Start) ||
                prepared.ChainTails.ContainsKey(slide.Id) || prepared.Continuity.GetValueOrDefault(slide.Id).Lead is not { } lead)
                continue;
            token.ThrowIfCancellationRequested();
            // 同刻的引导滑轨一起规划。最迟在下一键早窗前的最后一个逻辑帧离开触屏。
            var buttons = affected[slide.Start];
            var deadline = PlannerTimingFeedback.LastTickBeforeEarlyWindow(buttons.Min(n => n.Time));
            var fit = FitPassage(chart, slide.Note, prepared.Motions[lead.Id][0], prepared.Motions[slide.Id][0],
                deadline, options.MotionModel);
            if (fit is not { } passage) continue;
            timed[lead.Id] = [passage.Strike];
            timed[slide.Id] = [passage.Slide];
            strikes.Add(lead.Id);
            targets.UnionWith(buttons.Select(n => n.Id));
        }
        if (strikes.Count == 0) return null;
        var candidate = PlanPass(chart, options, prepared with { Motions = timed, TimedStrikes = strikes }, null, token);
        if (!initial.IsSolved) return candidate;
        // 既有方案已全判时，只为恢复这组被代打的外键动作而改动手顺。
        HashSet<int> Explicit(HandPlan plan) => plan.Strokes
            .Where(s => s.Channel == InputChannel.Button && targets.Contains(s.NoteId))
            .Select(s => s.NoteId).ToHashSet();
        return candidate.IsSolved && Explicit(candidate).IsProperSupersetOf(Explicit(initial)) ? candidate : null;
    }

    private static double? TransferRelease(Action previous, Action next, HumanMotionModel model)
    {
        if (previous.Channel == next.Channel || Math.Abs(next.ApproachTime - previous.End) > Epsilon)
            return null;
        // 只动独立点按或单轨。长按、连续扫动、双手同划和一笔画的接缝保持原时序。
        var strike = previous.Channel == InputChannel.Button;
        if (strike && (previous.Note.Kind != NoteKind.Tap || previous.Direction != 0)) return null;
        if (!strike && (previous.Note.Kind != NoteKind.Slide || previous.Note.SlidePath!.IsWifi ||
            previous.FullSlide || previous.ContinuesSlide || next.Continues)) return null;
        var face = CabinetGeometry.ButtonFace(strike ? previous.Last : next.Contact[0].Position);
        var screen = strike ? next.Contact[0].Position : previous.Last;
        // 指腹击键和掌心触屏之间，用手部圆半径预留手型变化所需的行程。
        var travel = (model.Geometry.DistanceMillimeters(face, screen) + model.HandBodyRadiusMillimeters) /
            model.MaxSpeedMillimetersPerSecond;
        var lift = next.Start - travel;
        if (strike) lift = Math.Max(lift, previous.Start + ContactTrajectoryCompiler.Pulse / 2);
        if (lift >= previous.End - Epsilon || lift <= previous.Start + Epsilon) return null;
        if (!strike)
        {
            var scale = (lift - previous.Start) / (previous.End - previous.Start);
            var path = previous.Contact;
            for (var i = 1; i < path.Length; i++)
                if (model.Geometry.DistanceMillimeters(path[i - 1].Position, path[i].Position) >
                    (path[i].Time - path[i - 1].Time) * scale * model.MaxSpeedMillimetersPerSecond + Epsilon)
                    return null;
        }
        return lift;
    }

    private static (Motion Strike, Motion Slide)? FitPassage(Chart chart, ChartNote note, Motion strike, Motion slide,
        double deadline, HumanMotionModel model)
    {
        var down = strike.Frames[0];
        var up = strike.Frames[^1];
        var position = CabinetGeometry.ButtonFace(up.Position);
        Motion? Fit(Motion path, double end) =>
            FitSlide(position, end - HeadJudgements.TapCriticalWindow, path, deadline, model);
        if (Fit(slide, up.Time) is { } original) return (strike, original);

        // 收紧弧线仍须通过原轨道的判定队列。缩短按键停留只在常规接法来不及时尝试。
        Motion? inset = null;
        if (ContactTrajectoryCompiler.CreateInsetSlideMotion(chart, note, slide.Profile) is { } inside)
        {
            inset = PrepareMotion(inside, model);
            if (Fit(inset, up.Time) is { } full) return (strike, full);
        }
        var lift = (down.Time + up.Time) / 2;
        var pulse = strike with { Frames = [down, up with { Time = lift }] };
        if (Fit(slide, lift) is { } quick) return (pulse, quick);
        if (inset is not null && Fit(inset, lift) is { } shortInset) return (pulse, shortInset);

        // 最后尝试向内让出一掌宽。入屏路程随之变长，仍需核对整段的速度。
        var radius = 1 - 2 * model.HandBodyRadiusMillimeters / model.Geometry.JudgementRadiusMillimeters;
        if (radius > 0 && ContactTrajectoryCompiler.CreateInsetSlideMotion(chart, note, slide.Profile, radius) is { } inner &&
            Fit(PrepareMotion(inner, model), lift) is { } tight)
            return (pulse, tight);
        return null;
    }

    private static Motion? FitSlide(ChartPoint from, double release, Motion motion, double deadline, HumanMotionModel model)
    {
        var frames = motion.Frames;
        var start = frames[0].Time;
        var duration = frames[^1].Time - start;
        var budget = deadline - release;
        if (!motion.Feasible || budget <= PlaybackSession.LogicStep || duration <= 0) return null;
        var entry = model.Geometry.DistanceMillimeters(from, frames[0].Position);
        var peak = frames.Zip(frames.Skip(1), (a, b) =>
            model.Geometry.DistanceMillimeters(a.Position, b.Position) / (b.Time - a.Time)).Max();
        // 等比例压缩时，移动和划动的峰速相等可使全段所需的最高速度最低。
        var approach = entry == 0 ? PlaybackSession.LogicStep :
            Math.Max(PlaybackSession.LogicStep, budget * entry / (entry + peak * duration));
        if (entry > approach * model.MaxSpeedMillimetersPerSecond + Epsilon) return null;
        var scale = (budget - approach) / duration;
        if (scale >= 1) return motion with { ReleaseBy = deadline };
        var retimed = Prepare(frames.Select(f => f with { Time = start + (f.Time - start) * scale }).ToArray(), model);
        return retimed.Feasible ? retimed with { Profile = motion.Profile, ReleaseBy = deadline } : null;
    }
}
