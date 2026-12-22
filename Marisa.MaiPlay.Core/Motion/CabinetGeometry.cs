namespace MaiPlay.Core;

/// <summary>
/// An estimated physical scale for the existing chart plane. Contact geometry stays in chart coordinates.
/// The default assumes a 480-pixel judgement radius at 0.49005 mm/pixel; it is not hardware calibration.
/// The imported sensor canvas and approximate outer buttons have not been independently aligned to millimetres.
/// </summary>
public sealed class CabinetGeometry
{
    // 判定与回放使用传感器坐标。立体机台按键帽尺寸另做投影。
    public const double ButtonInnerRadius = 1.04;
    public const double ButtonOuterRadius = 1.20;
    public const double ButtonRadius = (ButtonInnerRadius + ButtonOuterRadius) / 2;

    // 键帽面中心来自当前机台造型估计。触摸区仍按原坐标，外键日志按比例投影。
    public const double ButtonFaceRadius = 1.3165;

    public static ChartPoint ButtonFace(ChartPoint button) =>
        new(button.X * ButtonFaceRadius / ButtonRadius, button.Y * ButtonFaceRadius / ButtonRadius);

    public static CabinetGeometry Approximate43Inch { get; } = new(235.224);

    public double JudgementRadiusMillimeters { get; }

    public CabinetGeometry(double judgementRadiusMillimeters)
    {
        if (!double.IsFinite(judgementRadiusMillimeters) || judgementRadiusMillimeters <= 0)
            throw new ArgumentOutOfRangeException(nameof(judgementRadiusMillimeters));
        JudgementRadiusMillimeters = judgementRadiusMillimeters;
    }

    public ChartPoint ToMillimeters(ChartPoint position) =>
        new(position.X * JudgementRadiusMillimeters, position.Y * JudgementRadiusMillimeters);

    public double DistanceMillimeters(ChartPoint from, ChartPoint to) =>
        from.DistanceTo(to) * JudgementRadiusMillimeters;
}
