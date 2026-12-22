namespace MaiPlay.Core;

public sealed record HumanMotionTransition(bool Feasible, double DistanceMillimeters,
    double SpeedMillimetersPerSecond, double Cost, bool Crossed);

/// <summary>Measurements of the generated planar trajectories, not evidence of human playability.</summary>
public sealed record HumanMotionMetrics(double LeftDistanceMillimeters, double RightDistanceMillimeters,
    double PeakSpeedMillimetersPerSecond, int SpeedLimitViolations, int ProjectedCrossingCount,
    double ProjectedCrossingSeconds, int DirectionReversalCount, int? PeakLeftActionsPerSecond,
    int? PeakRightActionsPerSecond)
{
    public double TotalDistanceMillimeters => LeftDistanceMillimeters + RightDistanceMillimeters;
    public HandCollisionAnalysis Collisions { get; init; } = HandCollisionAnalysis.Empty;
    public bool SatisfiesMotionConstraints => SpeedLimitViolations == 0 && Collisions.Count == 0;
}

/// <summary>Configurable search assumptions; speed limits and costs have not been measured on players.</summary>
public sealed class HumanMotionModel
{
    private const double Epsilon = 1e-9;
    public const double DefaultPreferredStrikeIntervalSeconds = .125;
    public const double FastSweepIntervalSeconds = .1;
    internal const double CrossingClearanceCost = 4;

    public CabinetGeometry Geometry { get; }
    public double MaxSpeedMillimetersPerSecond { get; }
    public double PreferredSpeedMillimetersPerSecond { get; }
    public double PreferredStrikeIntervalSeconds { get; }
    public double HandBodyRadiusMillimeters { get; }
    // 预划是一段短促的连续扫动，仍受同一只手的速度上限约束。
    internal double PreparationSpeed => Math.Min(MaxSpeedMillimetersPerSecond, 2 * PreferredSpeedMillimetersPerSecond);

    // 指腹落在外键表面，掌心接触内屏。给转腕和加减速留出空间，同时核对判定平面上的位移。
    internal double ButtonTransferTime(ChartPoint button, ChartPoint screen)
    {
        var distance = Math.Max(Geometry.DistanceMillimeters(button, screen),
            Geometry.DistanceMillimeters(CabinetGeometry.ButtonFace(button), screen) + HandBodyRadiusMillimeters);
        return 1.5 * distance / MaxSpeedMillimetersPerSecond;
    }

    public HumanMotionModel(CabinetGeometry? geometry = null, double? maxSpeedMillimetersPerSecond = null,
        double preferredSpeedMillimetersPerSecond = 1300,
        double preferredStrikeIntervalSeconds = DefaultPreferredStrikeIntervalSeconds,
        double? handBodyRadiusMillimeters = null)
    {
        Geometry = geometry ?? CabinetGeometry.Approximate43Inch;
        // 每秒 30 个判定半径作为未标定的可配置搜索上界。
        var maximumSpeed = maxSpeedMillimetersPerSecond ?? Geometry.JudgementRadiusMillimeters * 30;
        if (!double.IsFinite(maximumSpeed) || maximumSpeed <= 0)
            throw new ArgumentOutOfRangeException(nameof(maxSpeedMillimetersPerSecond));
        if (!double.IsFinite(preferredSpeedMillimetersPerSecond) || preferredSpeedMillimetersPerSecond <= 0 ||
            preferredSpeedMillimetersPerSecond > maximumSpeed)
            throw new ArgumentOutOfRangeException(nameof(preferredSpeedMillimetersPerSecond));
        if (!double.IsFinite(preferredStrikeIntervalSeconds) || preferredStrikeIntervalSeconds <= 0)
            throw new ArgumentOutOfRangeException(nameof(preferredStrikeIntervalSeconds));
        // 手部圆独立于判定接触面；改用指尖接触不会缩小手部占用。
        var bodyRadius = handBodyRadiusMillimeters ?? Geometry.JudgementRadiusMillimeters * .19;
        if (!double.IsFinite(bodyRadius) || bodyRadius <= 0)
            throw new ArgumentOutOfRangeException(nameof(handBodyRadiusMillimeters));
        MaxSpeedMillimetersPerSecond = maximumSpeed;
        PreferredSpeedMillimetersPerSecond = preferredSpeedMillimetersPerSecond;
        PreferredStrikeIntervalSeconds = preferredStrikeIntervalSeconds;
        HandBodyRadiusMillimeters = bodyRadius;
    }

    /// <summary>Soft preference against fast same-hand repeats; the positive cadence interval is measured in seconds.</summary>
    public double RepetitionCost(double intervalSeconds) =>
        intervalSeconds < PreferredStrikeIntervalSeconds - Epsilon ? 3 * PreferredStrikeIntervalSeconds / intervalSeconds : 0;

    public HumanMotionTransition EvaluateTransition(HandSide hand, ChartPoint from, double departureTime,
        ChartPoint to, double arrivalTime, ChartPoint? otherPositionAtArrival = null, double? pathDistanceMillimeters = null,
        double postureWeight = 1)
    {
        var distance = pathDistanceMillimeters ?? Geometry.DistanceMillimeters(from, to);
        var duration = arrivalTime - departureTime;
        var speed = duration > 0 ? distance / duration : double.PositiveInfinity;
        var feasible = duration > 0 && speed <= MaxSpeedMillimetersPerSecond + Epsilon;
        var crossing = otherPositionAtArrival is { } other
            ? (hand == HandSide.Left ? to.X - other.X : other.X - to.X) : 0;
        if (!feasible) return new(false, distance, speed, double.PositiveInfinity, crossing > 0);

        var distanceInRadii = distance / Geometry.JudgementRadiusMillimeters;
        var speedExcess = Math.Max(0, speed / PreferredSpeedMillimetersPerSecond - 1);
        var wrongSide = hand == HandSide.Left ? to.X : -to.X;
        var cost = .15 * distanceInRadii * distanceInRadii / Math.Min(duration, 1) +
            .15 * speedExcess * speedExcess + postureWeight * (.8 * Math.Max(0, wrongSide) + 2 * Math.Max(0, crossing));
        return new(true, distance, speed, cost, crossing > 0);
    }

    // 两条直线轨迹已经裁到共同的离屏时段。只在左右顺序交换的那个时刻比较纵向间距。
    internal bool CrossInFlight(ChartPoint a0, ChartPoint a1, ChartPoint b0, ChartPoint b1)
    {
        var x0 = a0.X - b0.X;
        var x1 = a1.X - b1.X;
        if (x0 * x1 >= 0) return false;
        var t = x0 / (x0 - x1);
        var gap = Math.Abs((a0.Y - b0.Y) * (1 - t) + (a1.Y - b1.Y) * t);
        return gap * Geometry.JudgementRadiusMillimeters < 2 * HandBodyRadiusMillimeters;
    }

    /// <summary>Samples the known path at the requested time; an idle hand stays at its nearest endpoint.</summary>
    public static ChartPoint PositionAt(IReadOnlyList<HandFrame> frames, double time)
    {
        if (frames.Count == 0) throw new ArgumentException("A hand path must contain a frame.", nameof(frames));
        if (time <= frames[0].Time) return frames[0].Position;
        if (time >= frames[^1].Time) return frames[^1].Position;
        var low = 1;
        var high = frames.Count - 1;
        while (low < high)
        {
            var mid = low + (high - low) / 2;
            if (frames[mid].Time < time) low = mid + 1; else high = mid;
        }
        var before = frames[low - 1];
        var after = frames[low];
        return ChartPoint.Lerp(before.Position, after.Position, (time - before.Time) / (after.Time - before.Time));
    }

    public HumanMotionMetrics Analyze(IReadOnlyList<HandTrack> tracks, IReadOnlyList<PlannedStroke>? strokes = null)
    {
        double leftDistance = 0, rightDistance = 0, peakSpeed = 0;
        var speedLimitViolations = 0;
        var directionReversals = 0;
        foreach (var track in tracks)
        {
            ChartPoint? previousDirection = null;
            for (var i = 1; i < track.Frames.Count; i++)
            {
                var before = track.Frames[i - 1];
                var after = track.Frames[i];
                var distance = Geometry.DistanceMillimeters(before.Position, after.Position);
                if (track.Hand == HandSide.Left) leftDistance += distance; else rightDistance += distance;
                var speed = distance / (after.Time - before.Time);
                peakSpeed = Math.Max(peakSpeed, speed);
                if (speed > MaxSpeedMillimetersPerSecond + Epsilon) speedLimitViolations++;
                if (distance <= Epsilon) continue;
                var direction = new ChartPoint(after.Position.X - before.Position.X, after.Position.Y - before.Position.Y);
                if (previousDirection is { } previous &&
                    previous.X * direction.X + previous.Y * direction.Y <
                    -Epsilon * previous.DistanceTo(default) * direction.DistanceTo(default)) directionReversals++;
                previousDirection = direction;
            }
        }
        var (crossingCount, crossingSeconds) = AnalyzeCrossings(tracks);
        return new(leftDistance, rightDistance, peakSpeed, speedLimitViolations, crossingCount, crossingSeconds,
            directionReversals, strokes is null ? null : PeakActions(strokes, HandSide.Left),
            strokes is null ? null : PeakActions(strokes, HandSide.Right))
        {
            Collisions = AnalyzeCollisions(tracks)
        };
    }

    /// <summary>Checks circular hand bodies while both hands contact the cabinet plane, including buttons.</summary>
    public HandCollisionAnalysis AnalyzeCollisions(IReadOnlyList<HandTrack> tracks)
    {
        var left = tracks.FirstOrDefault(t => t.Hand == HandSide.Left)?.Frames;
        var right = tracks.FirstOrDefault(t => t.Hand == HandSide.Right)?.Frames;
        return left is null || right is null
            ? new([], null, null, 2 * HandBodyRadiusMillimeters) : AnalyzeCollisions(left, right);
    }

    /// <summary>Airborne overlap, wrist orientation, forearms and depth are outside this planar approximation.</summary>
    public HandCollisionAnalysis AnalyzeCollisions(IReadOnlyList<HandFrame> left, IReadOnlyList<HandFrame> right,
        double endTime = double.PositiveInfinity) =>
        HandCollisionAnalyzer.Analyze(left, right, Geometry, HandBodyRadiusMillimeters, endTime);

    /// <summary>Stops at the first continuous-time body collision without constructing diagnostic intervals.</summary>
    public bool HasCollision(IReadOnlyList<HandFrame> left, IReadOnlyList<HandFrame> right,
        double endTime = double.PositiveInfinity) =>
        HandCollisionAnalyzer.HasCollision(left, right, Geometry, HandBodyRadiusMillimeters, endTime);

    private static (int Count, double Seconds) AnalyzeCrossings(IReadOnlyList<HandTrack> tracks)
    {
        var left = tracks.FirstOrDefault(t => t.Hand == HandSide.Left)?.Frames;
        var right = tracks.FirstOrDefault(t => t.Hand == HandSide.Right)?.Frames;
        if (left is null || right is null || left.Count == 0 || right.Count == 0) return (0, 0);
        var start = Math.Max(left[0].Time, right[0].Time);
        var end = Math.Max(left[^1].Time, right[^1].Time);
        if (end <= start) return (0, 0);
        var count = 0;
        double seconds = 0, previousEnd = double.NegativeInfinity;
        var separation = PositionAt(left, start).X - PositionAt(right, start).X;
        foreach (var (a, b, l, r) in HandCollisionAnalyzer.Intervals(left, right, end))
        {
            var separationA = separation;
            var separationB = AtEnd(left, l, b) - AtEnd(right, r, b);
            separation = separationB;
            if (separationA <= 0 && separationB <= 0) continue;
            var crossedStart = a;
            var crossedEnd = b;
            if (separationA <= 0 || separationB <= 0)
            {
                var crossingTime = a + (b - a) * -separationA / (separationB - separationA);
                if (separationA <= 0) crossedStart = crossingTime; else crossedEnd = crossingTime;
            }
            if (crossedStart > previousEnd + Epsilon) count++;
            seconds += crossedEnd - crossedStart;
            previousEnd = crossedEnd;
        }
        return (count, seconds);

        static double AtEnd(IReadOnlyList<HandFrame> frames, int index, double time) =>
            time >= frames[^1].Time ? frames[^1].Position.X : HandCollisionAnalyzer.At(frames, index, time).X;
    }

    // A half-open one-second window counts simultaneous shared contacts as one action per hand.
    private static int PeakActions(IReadOnlyList<PlannedStroke> strokes, HandSide hand)
    {
        var times = strokes.Where(s => s.Hand == hand).Select(s => s.Start).Distinct().Order().ToArray();
        var peak = 0;
        var start = 0;
        for (var end = 0; end < times.Length; end++)
        {
            while (times[end] - times[start] >= 1) start++;
            peak = Math.Max(peak, end - start + 1);
        }
        return peak;
    }
}
