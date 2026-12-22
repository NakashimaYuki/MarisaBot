using System.Globalization;
using System.Text;

namespace Marisa.Plugin.Shared.Chunithm;

/// <summary>单条定数分数线里程碑（评级、分数、Rating、OP 及占该谱面满 OP 百分比）。</summary>
public sealed record ChunithmLineMilestone(
    string Label,
    int Score,
    string? ComboMark,
    decimal Rating,
    double OverPower,
    double OpPercent);

/// <summary>某一定数的 Rating 与 OverPower 关键分数线表。</summary>
public sealed record ChunithmLineTable(
    decimal Constant,
    decimal MaxRating,
    double MaxOverPower,
    IReadOnlyList<ChunithmLineMilestone> Milestones)
{
    /// <summary>生成适用于 QQ 聊天发送的纯文本分数线表（无 Markdown 语法）。</summary>
    public string FormatReplyText()
    {
        var sb = new StringBuilder(384);
        sb.Append(CultureInfo.InvariantCulture, $"定数 {Constant:F1} 分数线（上限 Ra {MaxRating:F2} / 最大 OP {MaxOverPower:F2}）");
        sb.AppendLine().Append("评级   分数        Rating  OP (占比)");

        foreach (var row in Milestones)
        {
            var scoreText = row.Score.ToString("N0", CultureInfo.InvariantCulture);
            sb.AppendLine()
              .Append(CultureInfo.InvariantCulture, $"{row.Label,-6} {scoreText,-11} {row.Rating,6:F2}  {row.OverPower,6:F2} ({row.OpPercent,6:F2}%)");
        }

        sb.AppendLine().Append("注：同分加成 FC +0.50 OP，AJ +1.00 OP，AJC +1.25 OP");
        return sb.ToString();
    }
}

/// <summary>
///     CHUNITHM <c>chu line &lt;定数&gt;</c> 纯计算引擎：
///     输出给定定数在 S / S+ / SS / SS+ / SSS / SSS+ / AJ / AJC 关键节点的 Rating 与 OP。
/// </summary>
public static class ChunithmLineCalculator
{
    public const decimal MinConstant = 1.0m;
    public const decimal MaxConstant = 16.0m;

    private static readonly (string Label, int Score, string? ComboMark)[] MilestoneSpecs =
    [
        ("S",    975_000,   null),
        ("S+",   990_000,   null),
        ("SS",   1_000_000, null),
        ("SS+",  1_005_000, null),
        ("SSS",  1_007_500, null),
        ("SSS+", 1_009_000, null),
        ("AJ",   1_009_000, "alljustice"),
        ("AJC",  1_010_000, "alljusticecritical")
    ];

    public static bool TryCalculate(decimal constant, out ChunithmLineTable? table)
    {
        if (constant < MinConstant || constant > MaxConstant)
        {
            table = null;
            return false;
        }

        table = Calculate(constant);
        return true;
    }

    public static bool TryCalculate(string? input, out ChunithmLineTable? table)
    {
        if (!string.IsNullOrWhiteSpace(input) &&
            decimal.TryParse(input.Trim(), NumberStyles.Number, CultureInfo.InvariantCulture, out var constant))
        {
            return TryCalculate(constant, out table);
        }

        table = null;
        return false;
    }

    public static ChunithmLineTable Calculate(double constant) =>
        Calculate(Convert.ToDecimal(constant, CultureInfo.InvariantCulture));

    public static ChunithmLineTable Calculate(decimal constant)
    {
        if (constant < MinConstant || constant > MaxConstant)
        {
            throw new ArgumentOutOfRangeException(
                nameof(constant),
                constant,
                $"定数应在 {MinConstant:F1} 到 {MaxConstant:F1} 之间");
        }

        var dsDouble = (double)constant;
        var maxOp = ChunithmOverPower.CalcMaxOverPower(dsDouble);
        var maxRa = ChunithmSong.Ra(ChunithmScore.AchievementMax, constant);

        var rows = new List<ChunithmLineMilestone>(MilestoneSpecs.Length);
        foreach (var (label, score, comboMark) in MilestoneSpecs)
        {
            var ra = ChunithmSong.Ra(score, constant);
            var op = ChunithmOverPower.CalcOverPower(dsDouble, score, comboMark);
            var pct = maxOp > 0 ? op / maxOp * 100.0 : 0.0;
            rows.Add(new ChunithmLineMilestone(label, score, comboMark, ra, op, pct));
        }

        return new ChunithmLineTable(constant, maxRa, maxOp, rows);
    }
}
