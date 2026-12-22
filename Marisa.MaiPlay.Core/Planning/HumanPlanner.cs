namespace MaiPlay.Core;

public sealed record HumanPlannerOptions
{
    // 掐键时内屏相对外键的响应差，按两帧估算。零值关闭掐键。
    public double PinchDelaySeconds { get; init; } = 2d / 60;
    public int BeamWidth { get; init; } = 64;
    public int VerificationCandidates { get; init; } = 4;
    public HumanMotionModel MotionModel { get; init; } = new();
}

/// <summary>在同一次搜索中组合各段打法，最终成绩由完整输入回放决定。</summary>
public static partial class HumanPlanner
{
    private const double Epsilon = 1e-8;

    public static HandPlan Plan(Chart chart, CancellationToken cancellationToken = default) =>
        Plan(chart, new HumanPlannerOptions(), cancellationToken);

    public static HandPlan Plan(Chart chart, HumanPlannerOptions options, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (!double.IsFinite(options.PinchDelaySeconds) || options.PinchDelaySeconds < 0)
            throw new ArgumentOutOfRangeException(nameof(options), "内屏相对延迟必须为有限非负秒数。");
        if (options.BeamWidth < 1 || options.VerificationCandidates < 1)
            throw new ArgumentOutOfRangeException(nameof(options), "搜索宽度和核验候选数必须为正数。");
        ArgumentNullException.ThrowIfNull(options.MotionModel);
        cancellationToken.ThrowIfCancellationRequested();
        var plan = PlanAdaptive(chart, options, cancellationToken);
        plan = CenterHold.Improve(plan, options.MotionModel, cancellationToken);
        plan = TouchArc.Improve(plan, options.MotionModel, cancellationToken);
        plan = TouchLines.Improve(plan, options.MotionModel, cancellationToken);
        plan = RepeatSideSweeps(plan, options.MotionModel, cancellationToken);
        plan = SlideExchange.RelaySweeps(plan, options.MotionModel, cancellationToken);
        plan = PalmAlternation.Improve(plan, options.MotionModel, cancellationToken);
        plan = StrikeAlternation.Improve(plan, options.MotionModel, cancellationToken);
        plan = SlidePickup.FromHold(plan, options.MotionModel, cancellationToken);
        plan = SlideFinish.AlignStarts(plan, options.MotionModel, cancellationToken);
        plan = SlideExchange.KeepRepeatedStarts(plan, options.MotionModel, cancellationToken);
        plan = HoldExchange.Improve(plan, options.MotionModel, cancellationToken);
        plan = CenterHold.MakeRoom(plan, options.MotionModel, cancellationToken);
        plan = PinchStrike.Improve(plan, options.MotionModel, options.PinchDelaySeconds, cancellationToken);
        plan = PalmTrill.Improve(plan, options.MotionModel, options.PinchDelaySeconds, cancellationToken);
        plan = FastPairedSweeps(plan, options.MotionModel, cancellationToken);
        plan = ContinuousRotations(plan, options.MotionModel, cancellationToken);
        plan = RelayButtonSweeps(plan, options.MotionModel, cancellationToken);
        plan = PalmGroups.Improve(plan, options.MotionModel, cancellationToken);
        plan = WifiExit.CompleteRims(plan, options.MotionModel, cancellationToken);
        plan = SlideFingers.Improve(plan, options.MotionModel, cancellationToken);
        plan = PalmGroups.AlignTaps(plan, options.MotionModel, cancellationToken);
        plan = MoveSweepsToRim(plan, options.MotionModel, cancellationToken);
        plan = SweepStarArcs(plan, options.MotionModel, cancellationToken);
        plan = SlowSlide.PrepareCircles(plan, options.MotionModel, cancellationToken);
        if (!plan.IsSolved)
        {
            plan = ImproveConvergingSweep(plan, options.MotionModel, cancellationToken, recoverShared: true);
            plan = RecoverSweeps(plan, options.MotionModel, cancellationToken);
            plan = TouchArc.RecoverPairs(plan, options.MotionModel, cancellationToken);
            plan = SlideRepetition.Improve(plan, options.MotionModel, cancellationToken);
            plan = SharedSlides.RecoverCircles(plan, options.MotionModel, cancellationToken);
        }
        plan = LoopSlides.SeparateLoops(plan, options.MotionModel, cancellationToken);
        plan = UnwindPairedSweeps(plan, options.MotionModel, cancellationToken);
        plan = HandPreparation.Improve(plan, options.MotionModel, cancellationToken);
        plan = SlideFinish.AdvanceSlides(plan, options.MotionModel, cancellationToken);
        plan = SymmetricSlides.Improve(plan, options.MotionModel, cancellationToken);
        plan = SlideFinish.AdvanceSlides(plan, options.MotionModel, cancellationToken, catchUp: true);
        plan = SlideFinish.CentreScreenSweeps(plan, options.MotionModel, cancellationToken);
        return HandPreparation.ClearReturns(plan, options.MotionModel, cancellationToken);
    }

    private static HandPlan PlanRoute(Chart chart, HumanPlannerOptions options, CancellationToken cancellationToken, bool quick)
    {
        var plan = Search(chart, options, cancellationToken, quick);
        plan = FanSweep.Improve(plan, options.MotionModel, cancellationToken);
        plan = AnchoredTouch.Improve(plan, options.MotionModel, cancellationToken);
        plan = WifiExit.Improve(plan, options.MotionModel, cancellationToken);
        plan = FoldedPair.Improve(plan, options.MotionModel, cancellationToken);
        plan = PairedSlides.Improve(plan, options.MotionModel, cancellationToken);
        plan = SlideExchange.Improve(plan, options.MotionModel, cancellationToken);
        plan = SlidePickup.Improve(plan, options.MotionModel, cancellationToken);
        plan = SlideClearance.Improve(plan, options.MotionModel, cancellationToken);
        plan = LoopSlides.Improve(plan, options.MotionModel, cancellationToken);
        plan = SharedSlides.Improve(plan, options.MotionModel, cancellationToken);
        plan = SlideRecovery.Improve(plan, options.MotionModel, cancellationToken);
        plan = SlideFinish.Improve(plan, options.MotionModel, cancellationToken);
        plan = LockedSweep.Improve(plan, options.MotionModel, cancellationToken);
        plan = FinishSweep(plan, options.MotionModel, cancellationToken);
        plan = TouchSweep.Improve(plan, options.MotionModel, cancellationToken);
        plan = ImproveConvergingSweep(plan, options.MotionModel, cancellationToken);
        plan = StrikeRecovery.Improve(plan, options.MotionModel, cancellationToken);
        return SlowSlide.Improve(plan, options.MotionModel, cancellationToken);
    }

    private static HandSide Other(HandSide hand) => hand == HandSide.Left ? HandSide.Right : HandSide.Left;
    private static ChartPoint Rest(HandSide hand) => new(hand == HandSide.Left ? -.5 : .5, .5);
    private static ChartPoint Ring(double angle) => new(CabinetGeometry.ButtonRadius * Math.Cos(angle), CabinetGeometry.ButtonRadius * Math.Sin(angle));
    private static double RotationAngle(ChartPoint from, ChartPoint to, int direction) =>
        ((Math.Atan2(to.Y, to.X) - Math.Atan2(from.Y, from.X)) * direction + 2 * Math.PI) % (2 * Math.PI);
}
