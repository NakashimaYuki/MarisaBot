using System.Text.RegularExpressions;

namespace Marisa.Plugin.Shared.Chunithm;

/// <summary>CHUNITHM 底板（Possession）档位标识，按门槛从低到高排列。</summary>
public enum ChunithmPossessionTierId
{
    None = 0,
    Silver = 1,
    Gold = 2,
    Platinum = 3,
    Rainbow = 4,
    RainbowExtreme = 5
}

/// <summary>底板（Possession）单档定义。</summary>
public sealed record ChunithmPossessionTier(
    ChunithmPossessionTierId Id,
    string Key,
    string Name,
    string ShortBadge,
    decimal RequiredRating,
    bool IsRatingAdvisory,
    string? RatingNote,
    int RequiredMinScore,
    string RequiredMinRank,
    double? RequiredOpPercent,
    string BriefCondition);

/// <summary>单张参与 OP / 底板统计的可游玩标准谱面。</summary>
public sealed record ChunithmOpChart(
    ChunithmSong Song,
    int ChartIndex,
    int LevelIndex,
    double Constant,
    string Level,
    string LevelName);

/// <summary>玩家全局 OverPower 与底板进度摘要（供 chu op howto、BestScores 顶栏与 AI 工具复用）。</summary>
public sealed record ChunithmPlayerOpSummary(
    double CurrentOp,
    double MaxOp,
    double OpPercent,
    decimal CurrentRating,
    int ActiveSongCount,
    int TotalMuCharts,
    ChunithmPossessionTier? CurrentTier,
    ChunithmPossessionTier? NextTier,
    double OpToNextTier,
    int MissingRankChartsToNextTier);

/// <summary>
///     CHUNITHM OverPower 公式、活跃 OP 曲库过滤与底板（Possession）判定引擎。
///     与前端 <c>Marisa.Frontend/src/components/chunithm/utils/overpower.ts</c> 保持逐段一致。
/// </summary>
public static partial class ChunithmOverPower
{
    /// <summary>FULL COMBO 达成状况加成（+0.50 OP = 100 / 200）。</summary>
    public const double OpRFullCombo = 100.0;

    /// <summary>ALL JUSTICE 达成状况加成（+1.00 OP = 200 / 200）。</summary>
    public const double OpRAllJustice = 200.0;

    /// <summary>满分（AJC）达成状况加成上限（+1.25 OP = 250 / 200）。</summary>
    public const double OpRAllJusticeCritical = 250.0;

    /// <summary>同 <see cref="OpRAllJusticeCritical" />，对应前端 <c>OP_R_MAX</c>。</summary>
    public const double OpRMax = OpRAllJusticeCritical;

    /// <summary>AJC 与非 AJC 的 AJ 达成加成差值（(250 - 200) / 200 = 0.25 OP）。</summary>
    public const double AjcMinusAjBonus = 0.25;

    internal const double Epsilon = 1e-9;

    /// <summary>官方 5 档底板条件（低 → 高）。</summary>
    public static readonly IReadOnlyList<ChunithmPossessionTier> PossessionTiers =
    [
        new ChunithmPossessionTier(
            Id: ChunithmPossessionTierId.Silver,
            Key: "silver",
            Name: "银底板",
            ShortBadge: "銀",
            RequiredRating: 16.00m,
            IsRatingAdvisory: false,
            RatingNote: null,
            RequiredMinScore: 975_000,
            RequiredMinRank: "S",
            RequiredOpPercent: null,
            BriefCondition: "Rating ≥ 16.00 · M/U 全谱面 ≥ S"),
        new ChunithmPossessionTier(
            Id: ChunithmPossessionTierId.Gold,
            Key: "gold",
            Name: "金底板",
            ShortBadge: "金",
            RequiredRating: 16.00m,
            IsRatingAdvisory: false,
            RatingNote: null,
            RequiredMinScore: 975_000,
            RequiredMinRank: "S",
            RequiredOpPercent: 97.50,
            BriefCondition: "Rating ≥ 16.00 · M/U 全谱面 ≥ S · OP ≥ 97.50%"),
        new ChunithmPossessionTier(
            Id: ChunithmPossessionTierId.Platinum,
            Key: "platinum",
            Name: "白金底板",
            ShortBadge: "鉑",
            RequiredRating: 16.00m,
            IsRatingAdvisory: false,
            RatingNote: null,
            RequiredMinScore: 990_000,
            RequiredMinRank: "S+",
            RequiredOpPercent: 99.00,
            BriefCondition: "Rating ≥ 16.00 · M/U 全谱面 ≥ S+ · OP ≥ 99.00%"),
        new ChunithmPossessionTier(
            Id: ChunithmPossessionTierId.Rainbow,
            Key: "rainbow",
            Name: "彩底板",
            ShortBadge: "虹",
            RequiredRating: 16.00m,
            IsRatingAdvisory: false,
            RatingNote: null,
            RequiredMinScore: 1_000_000,
            RequiredMinRank: "SS",
            RequiredOpPercent: 99.50,
            BriefCondition: "Rating ≥ 16.00 · M/U 全谱面 ≥ SS · OP ≥ 99.50%"),
        new ChunithmPossessionTier(
            Id: ChunithmPossessionTierId.RainbowExtreme,
            Key: "rainbow_extreme",
            Name: "彩·极底板",
            ShortBadge: "虹(極)",
            RequiredRating: 17.00m,
            IsRatingAdvisory: true,
            RatingNote: "推定/未公开，实际达标必超17.00",
            RequiredMinScore: 1_007_500,
            RequiredMinRank: "SSS",
            RequiredOpPercent: 99.75,
            BriefCondition: "Rating ≥ 17.00（推定） · M/U 全谱面 ≥ SSS · OP ≥ 99.75%")
    ];

    /// <summary>
    ///     分段分数 OP 基底（未除以 200），与 <c>overpower.ts#getOpS</c> 完全一致。
    /// </summary>
    public static double GetOpS(double constant, int score)
    {
        if (score < 500_000 || constant <= 0) return 0;

        if (score < 800_000)
        {
            if (constant <= 5.0) return 0;
            var cells = Math.Floor((score - 500_000) / (6000.0 / (constant - 5.0)));
            return (0.0 * 5.0 + cells * 0.05) * 200.0;
        }

        if (score < 900_000)
        {
            if (constant <= 5.0) return 0;
            var cells = Math.Floor((score - 800_000) / (2000.0 / (constant - 5.0)));
            return (((constant - 5.0) / 2.0) * 5.0 + cells * 0.05) * 200.0;
        }

        if (score < 975_000)
        {
            var cells = Math.Floor((score - 900_000) / 150.0);
            var raw = ((constant - 5.0) * 5.0 + cells * 0.05) * 200.0;
            return Math.Max(0.0, raw);
        }

        if (score < 1_000_000)
        {
            var cells = Math.Floor((score - 975_000) / 250.0);
            return (constant * 5.0 + cells * 0.05) * 200.0;
        }

        if (score < 1_005_000)
        {
            var cells = Math.Floor((score - 1_000_000) / 10.0);
            return ((constant + 1.0) * 5.0 + cells * 0.005) * 200.0;
        }

        if (score < 1_007_500)
        {
            var cells = Math.Floor((score - 1_005_000) / 5.0);
            return ((constant + 1.5) * 5.0 + cells * 0.005) * 200.0;
        }

        var capped = Math.Min(score, ChunithmScore.AchievementMax);
        var topCells = Math.Floor((capped - 1_007_500) / (10.0 / 3.0));
        return ((constant + 2.0) * 5.0 + topCells * 0.005) * 200.0;
    }

    /// <summary>按定数、分数与达成标记计算单谱面 OverPower。</summary>
    public static double CalcOverPower(double constant, int score, string? fc = null)
    {
        if (score <= 0 || constant <= 0) return 0;

        var opS = GetOpS(constant, score);
        var opR = 0.0;
        var normFc = NormalizeFc(fc);

        if (normFc is "fullcombo" or "alljustice" or "alljusticecritical") opR = OpRFullCombo;
        if (normFc is "alljustice" or "alljusticecritical") opR = OpRAllJustice;
        if (score >= ChunithmScore.AchievementMax) opR = OpRAllJusticeCritical;

        return (opS + opR) / 200.0;
    }

    /// <summary>按成绩对象与指定定数计算 OverPower。</summary>
    public static double CalcOverPower(ChunithmScore? score, double constant)
    {
        if (score is null || score.Achievement <= 0 || constant <= 0) return 0;

        var opS = GetOpS(constant, score.Achievement);
        var opR = 0.0;

        if (score.IsFullCombo) opR = OpRFullCombo;
        if (score.IsAllJustice) opR = OpRAllJustice;
        if (score.IsAllJusticeCritical) opR = OpRAllJusticeCritical;

        return (opS + opR) / 200.0;
    }

    /// <summary>按成绩对象自身定数计算 OverPower。</summary>
    public static double CalcOverPower(ChunithmScore? score) =>
        score is null ? 0 : CalcOverPower(score, (double)score.Constant);

    /// <summary>某定数下可能达到的最高 OverPower（1,010,000 + AJC 加成 = constant * 5 + 15）。</summary>
    public static double CalcMaxOverPower(double constant)
    {
        if (constant <= 0) return 0;
        return (GetOpS(constant, ChunithmScore.AchievementMax) + OpRAllJusticeCritical) / 200.0;
    }

    /// <summary>
    ///     筛选参与 OP 与底板统计的有效歌曲：排除已删曲目与纯 WORLD'S END 曲目，
    ///     仅保留至少含有一张可游玩 MASTER（3）或 ULTIMA（4）谱面（定数 &gt; 0）的歌曲，并按曲目 ID 去重。
    /// </summary>
    public static List<ChunithmSong> GetActiveOpSongs(IEnumerable<ChunithmSong>? songs)
    {
        if (songs is null) return [];

        var seen = new HashSet<long>();
        var result = new List<ChunithmSong>();

        foreach (var song in songs)
        {
            if (song is null) continue;
            if (DataFetcher.DataFetcher.IsDeletedSong(song.Id)) continue;
            if (!seen.Add(song.Id)) continue;

            if (HasMasterOrUltimaChart(song))
            {
                result.Add(song);
            }
        }

        return result;
    }

    /// <summary>获取单曲所有非 WE 的可游玩标准谱面（BASIC~ULTIMA，定数 &gt; 0）。</summary>
    public static List<ChunithmOpChart> GetPlayableStandardCharts(ChunithmSong song)
    {
        var result = new List<ChunithmOpChart>();
        if (song is null) return result;

        var seenLevels = new HashSet<int>();
        for (var i = 0; i < song.Constants.Count; i++)
        {
            var levelIdx = ResolveChartLevelIndex(song, i);
            if (levelIdx is < 0 or > 4) continue;
            if (!seenLevels.Add(levelIdx)) continue;

            var constant = song.Constants[i];
            if (constant <= 0) continue;

            var level = i < song.Levels.Count ? song.Levels[i] : "";
            var levelName = ChunithmSong.LevelLabel[levelIdx];
            result.Add(new ChunithmOpChart(song, i, levelIdx, constant, level, levelName));
        }

        return result;
    }

    /// <summary>获取单曲可游玩的 MASTER（3）与 ULTIMA（4）谱面。</summary>
    public static List<ChunithmOpChart> GetMasterUltimaCharts(ChunithmSong song)
    {
        var result = new List<ChunithmOpChart>();
        if (song is null) return result;

        var seenLevels = new HashSet<int>();
        for (var i = 0; i < song.Constants.Count; i++)
        {
            var levelIdx = ResolveChartLevelIndex(song, i);
            if (levelIdx is not (3 or 4)) continue;
            if (!seenLevels.Add(levelIdx)) continue;

            var constant = song.Constants[i];
            if (constant <= 0) continue;

            var level = i < song.Levels.Count ? song.Levels[i] : "";
            var levelName = ChunithmSong.LevelLabel[levelIdx];
            result.Add(new ChunithmOpChart(song, i, levelIdx, constant, level, levelName));
        }

        return result;
    }

    /// <summary>
    ///     计算玩家全局 OP 汇总与底板进度（供 <c>chu op howto</c>、<c>BestScores.vue</c> 顶栏及 AI 工具共用）。
    /// </summary>
    public static ChunithmPlayerOpSummary ComputePlayerOpSummary(
        IEnumerable<ChunithmSong>? songs,
        IReadOnlyDictionary<(long Id, int LevelIdx), ChunithmScore>? scores,
        decimal currentRating)
    {
        var scoreMap = scores ?? EmptyScoreMap;
        var activeSongs = GetActiveOpSongs(songs);

        var currentOp = 0.0;
        var maxOp = 0.0;
        var muScores = new List<int>();

        foreach (var song in activeSongs)
        {
            var stdCharts = GetPlayableStandardCharts(song);
            var muCharts = stdCharts.Where(c => c.LevelIndex is 3 or 4).ToList();
            if (muCharts.Count == 0) continue;

            var maxMuConstant = muCharts.Max(c => c.Constant);
            maxOp += CalcMaxOverPower(maxMuConstant);

            var bestSongOp = 0.0;
            foreach (var chart in stdCharts)
            {
                if (scoreMap.TryGetValue((song.Id, chart.LevelIndex), out var sc) && sc.Achievement > 0)
                {
                    var op = CalcOverPower(sc, chart.Constant);
                    if (op > bestSongOp) bestSongOp = op;
                }
            }

            currentOp += bestSongOp;

            foreach (var mu in muCharts)
            {
                var achievement = scoreMap.TryGetValue((song.Id, mu.LevelIndex), out var sc) && sc.Achievement > 0
                    ? sc.Achievement
                    : 0;
                muScores.Add(achievement);
            }
        }

        var opPercent = maxOp > 0 ? currentOp / maxOp * 100.0 : 0.0;
        var totalMuCharts = muScores.Count;

        ChunithmPossessionTier? currentTier = null;
        ChunithmPossessionTier? nextTier = null;

        foreach (var tier in PossessionTiers)
        {
            if (IsTierAchieved(tier, currentRating, currentOp, maxOp, muScores))
            {
                currentTier = tier;
            }
            else
            {
                nextTier = tier;
                break;
            }
        }

        var opToNextTier = 0.0;
        var missingRankChartsToNextTier = 0;

        if (nextTier is not null)
        {
            missingRankChartsToNextTier = muScores.Count(s => s < nextTier.RequiredMinScore);
            if (nextTier.RequiredOpPercent is { } targetPct && maxOp > 0)
            {
                var targetOp = maxOp * targetPct / 100.0;
                var gap = targetOp - currentOp;
                opToNextTier = gap > Epsilon ? gap : 0.0;
            }
        }

        return new ChunithmPlayerOpSummary(
            CurrentOp: currentOp,
            MaxOp: maxOp,
            OpPercent: opPercent,
            CurrentRating: currentRating,
            ActiveSongCount: activeSongs.Count,
            TotalMuCharts: totalMuCharts,
            CurrentTier: currentTier,
            NextTier: nextTier,
            OpToNextTier: opToNextTier,
            MissingRankChartsToNextTier: missingRankChartsToNextTier);
    }

    internal static bool IsTierAchieved(
        ChunithmPossessionTier tier,
        decimal currentRating,
        double currentOp,
        double maxOp,
        IReadOnlyList<int> muChartScores)
    {
        if (muChartScores.Count == 0 || maxOp <= 0) return false;
        if (currentRating < tier.RequiredRating) return false;
        if (muChartScores.Any(s => s < tier.RequiredMinScore)) return false;

        if (tier.RequiredOpPercent is { } requiredPct)
        {
            var requiredOp = maxOp * requiredPct / 100.0;
            if (currentOp + Epsilon < requiredOp) return false;
        }

        return true;
    }

    internal static int ResolveChartLevelIndex(ChunithmSong song, int chartIndex)
    {
        if (chartIndex < 0 || chartIndex >= song.Constants.Count) return -1;
        if (song.Constants[chartIndex] <= 0) return -1;

        if (chartIndex < song.DiffNames.Count)
        {
            var diffName = song.DiffNames[chartIndex]?.Trim();
            if (!string.IsNullOrEmpty(diffName))
            {
                var parsed = ChunithmVersusCatalog.DifficultyIndex(diffName);
                if (parsed >= 0) return parsed;

                if (diffName == "?" || diffName.Contains("END", StringComparison.OrdinalIgnoreCase))
                {
                    return 5;
                }

                // DivingFish 源会把难度字符串（如 "14+"）放进 DiffNames；非难度字符串（如 "UNKNOWN"）按无效谱面处理
                if (!NumericLevelRegex().IsMatch(diffName))
                {
                    return -1;
                }
            }
        }

        if (chartIndex < song.Levels.Count && song.Levels[chartIndex]?.Trim() == "?")
        {
            return 5;
        }

        return chartIndex is >= 0 and <= 4 ? chartIndex : -1;
    }

    private static bool HasMasterOrUltimaChart(ChunithmSong song)
    {
        for (var i = 0; i < song.Constants.Count; i++)
        {
            var levelIdx = ResolveChartLevelIndex(song, i);
            if (levelIdx is 3 or 4 && song.Constants[i] > 0) return true;
        }

        return false;
    }

    private static string NormalizeFc(string? fc) => fc?.Trim().ToLowerInvariant() switch
    {
        "fc" or "fullcombo" => "fullcombo",
        "aj" or "alljustice" => "alljustice",
        "ajc" or "alljusticecritical" => "alljusticecritical",
        _ => ""
    };

    private static readonly IReadOnlyDictionary<(long Id, int LevelIdx), ChunithmScore> EmptyScoreMap =
        new Dictionary<(long Id, int LevelIdx), ChunithmScore>();

    [GeneratedRegex(@"^\d+\+?$")]
    private static partial Regex NumericLevelRegex();
}
