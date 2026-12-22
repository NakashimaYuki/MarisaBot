using System.Text;

namespace Marisa.Plugin.Shared.Chunithm;

/// <summary>所有活跃 M/U 谱面的累计评级与达成状况计数。</summary>
public sealed record ChunithmOpRankCounts(
    int Played,
    int S,
    int SPlus,
    int Ss,
    int SsPlus,
    int Sss,
    int SssPlus,
    int Fc,
    int Aj,
    int Ajc);

/// <summary>尚未达到下一底板最低评级要求的 M/U 谱面样例。</summary>
public sealed record ChunithmMissingRankChart(
    long SongId,
    string Title,
    int LevelIdx,
    string LevelName,
    int Score,
    double Constant,
    int ScoreGap);

/// <summary>Section 3：下一个可达成底板的详细推进计划（遵循 LaplaZe 4 条计算规则）。</summary>
public sealed record ChunithmNextTierPlan(
    ChunithmPossessionTier Tier,
    bool RatingMet,
    decimal RequiredRating,
    decimal RatingGap,
    bool IsRatingAdvisory,
    string? RatingNote,
    int MissingRankChartCount,
    IReadOnlyList<ChunithmMissingRankChart> SampleMissingCharts,
    bool HasOpRequirement,
    bool OpMet,
    double? TargetOpPercent,
    double TargetOpValue,
    double OpNeeded,
    int MinAjcCharts,
    int MaxAjcCharts,
    bool CanReachWithoutAjc,
    int? MinAjCharts,
    int? MaxAjCharts);

/// <summary>
///     <c>chu op howto</c> 4 段式分析报告：
///     1. 玩家当前 OP 与 M/U 完成度状态；
///     2. 已达成底板条件（简略）；
///     3. 下一个可达成的底板条件（详细）；
///     4. 其余未达成的底板条件（简略）。
/// </summary>
public sealed record ChunithmOpHowToReport(
    double CurrentOp,
    double MaxOp,
    double OpPercent,
    decimal CurrentRating,
    int ActiveSongCount,
    int TotalMuCharts,
    int MinScoreAchieved,
    string MinRankAchieved,
    ChunithmOpRankCounts RankCounts,
    IReadOnlyList<ChunithmPossessionTier> AchievedTiers,
    ChunithmNextTierPlan? NextTier,
    IReadOnlyList<ChunithmPossessionTier> RemainingUnachievedTiers)
{
    /// <summary>用于 <c>BotCardSnapshot</c> 与纯文本摘要的结构化文本（无 Markdown）。</summary>
    public string FormatSummaryText()
    {
        var sb = new StringBuilder(512);
        sb.Append($"当前 OP: {CurrentOp:F2} / {MaxOp:F2} ({OpPercent:F2}%) | Rating: {CurrentRating:F2} | M/U 谱面: {TotalMuCharts} 张 (最低评级: {MinRankAchieved})");
        sb.AppendLine()
          .Append($"M/U 完成度: 已游玩 {RankCounts.Played}/{TotalMuCharts} | S:{RankCounts.S} S+:{RankCounts.SPlus} SS:{RankCounts.Ss} SS+:{RankCounts.SsPlus} SSS:{RankCounts.Sss} SSS+:{RankCounts.SssPlus} | FC:{RankCounts.Fc} AJ:{RankCounts.Aj} AJC:{RankCounts.Ajc}");

        if (AchievedTiers.Count == 0)
        {
            sb.AppendLine().Append("已达成底板: 暂无");
        }
        else
        {
            sb.AppendLine().Append("已达成底板: ")
              .Append(string.Join("、", AchievedTiers.Select(t => $"{t.Name}({t.ShortBadge})")));
        }

        if (NextTier is null)
        {
            sb.AppendLine().Append("全部 5 档底板已达成！");
            return sb.ToString();
        }

        var ratingText = NextTier.RatingMet
            ? $"Rating ≥ {NextTier.RequiredRating:F2} (已达标)"
            : $"Rating 还差 {NextTier.RatingGap:F2} (目标 {NextTier.RequiredRating:F2})";
        if (NextTier.IsRatingAdvisory && !string.IsNullOrWhiteSpace(NextTier.RatingNote))
        {
            ratingText += $" [{NextTier.RatingNote}]";
        }

        sb.AppendLine().Append($"下一目标: {NextTier.Tier.Name}({NextTier.Tier.ShortBadge}) | {ratingText}");

        if (NextTier.MissingRankChartCount == 0)
        {
            sb.AppendLine().Append($"成绩提升需求: 全部 M/U 谱面已达成 {NextTier.Tier.RequiredMinRank}");
        }
        else
        {
            var samples = string.Join("", NextTier.SampleMissingCharts.Select(c => $"「{c.Title}」"));
            var suffix = NextTier.MissingRankChartCount > NextTier.SampleMissingCharts.Count
                ? $"等 {NextTier.MissingRankChartCount} 张谱面"
                : $"共 {NextTier.MissingRankChartCount} 张谱面";
            sb.AppendLine().Append($"成绩提升需求: 还需要把{samples}{suffix}的成绩提高到 {NextTier.Tier.RequiredMinRank}");
        }

        if (NextTier.HasOpRequirement)
        {
            if (NextTier.OpMet)
            {
                sb.AppendLine().Append($"OP 提升需求: 已达标 (目标 {NextTier.TargetOpValue:F2} / {NextTier.TargetOpPercent:F2}%)");
            }
            else
            {
                var nonAjcText = NextTier.CanReachWithoutAjc
                    ? $"不 AJC（约 AJ）至少 {NextTier.MinAjCharts} 张、至多 {NextTier.MaxAjCharts} 张"
                    : "仅靠不 AJC 无法达到，需要部分 AJC";
                sb.AppendLine()
                  .Append($"OP 提升需求: 目标 {NextTier.TargetOpValue:F2} ({NextTier.TargetOpPercent:F2}%)，还差 {NextTier.OpNeeded:F2} OP；AJC 至少 {NextTier.MinAjcCharts} 张、至多 {NextTier.MaxAjcCharts} 张；{nonAjcText}");
            }
        }

        if (RemainingUnachievedTiers.Count > 0)
        {
            sb.AppendLine().Append("其余未达成底板: ")
              .Append(string.Join("；", RemainingUnachievedTiers.Select(t => $"{t.Name}({t.BriefCondition})")));
        }

        return sb.ToString();
    }
}

/// <summary>
///     CHUNITHM <c>chu op howto</c> 底板推进分析引擎（严格实现 LaplaZe 4 段式规格与 4 条规则）。
/// </summary>
public static class ChunithmOpHowTo
{
    private const int SampleMissingLimit = 3;

    public static ChunithmOpHowToReport Analyze(
        IEnumerable<ChunithmSong>? songs,
        IReadOnlyDictionary<(long Id, int LevelIdx), ChunithmScore>? scores,
        decimal currentRating)
    {
        var scoreMap = scores ?? EmptyScoreMap;
        var activeSongs = ChunithmOverPower.GetActiveOpSongs(songs);

        var songStates = new List<SongOpState>(activeSongs.Count);
        var muChartStates = new List<MuChartState>(activeSongs.Count);

        var played = 0;
        var sCount = 0;
        var sPlusCount = 0;
        var ssCount = 0;
        var ssPlusCount = 0;
        var sssCount = 0;
        var sssPlusCount = 0;
        var fcCount = 0;
        var ajCount = 0;
        var ajcCount = 0;

        foreach (var song in activeSongs)
        {
            var stdCharts = ChunithmOverPower.GetPlayableStandardCharts(song);
            var muCharts = stdCharts.Where(c => c.LevelIndex is 3 or 4).ToList();
            if (muCharts.Count == 0) continue;

            // Rule 4 (同曲多谱面): 最大 OP 按该曲可游玩 M/U 最高定数算，当前 OP 按该曲所有已游玩谱面最高 OP 算
            var maxMuConstant = muCharts.Max(c => c.Constant);
            var songMaxOp = ChunithmOverPower.CalcMaxOverPower(maxMuConstant);

            var currSongOp = 0.0;
            foreach (var chart in stdCharts)
            {
                if (scoreMap.TryGetValue((song.Id, chart.LevelIndex), out var sc) && sc.Achievement > 0)
                {
                    var op = ChunithmOverPower.CalcOverPower(sc, chart.Constant);
                    if (op > currSongOp) currSongOp = op;
                }
            }

            var songMuStates = new List<MuChartState>(muCharts.Count);
            foreach (var mu in muCharts)
            {
                scoreMap.TryGetValue((song.Id, mu.LevelIndex), out var sc);
                var achievement = sc is { Achievement: > 0 } ? sc.Achievement : 0;

                if (achievement > 0) played++;
                if (achievement >= 975_000) sCount++;
                if (achievement >= 990_000) sPlusCount++;
                if (achievement >= 1_000_000) ssCount++;
                if (achievement >= 1_005_000) ssPlusCount++;
                if (achievement >= 1_007_500) sssCount++;
                if (achievement >= 1_009_000) sssPlusCount++;
                if (sc is { Achievement: > 0, IsFullCombo: true }) fcCount++;
                if (sc is { Achievement: > 0, IsAllJustice: true }) ajCount++;
                if (sc is { Achievement: > 0, IsAllJusticeCritical: true }) ajcCount++;

                var muState = new MuChartState(
                    SongId: song.Id,
                    Title: song.Title,
                    LevelIdx: mu.LevelIndex,
                    LevelName: mu.LevelName,
                    Constant: mu.Constant,
                    Score: achievement);
                songMuStates.Add(muState);
                muChartStates.Add(muState);
            }

            songStates.Add(new SongOpState(
                SongId: song.Id,
                MaxOp: songMaxOp,
                CurrentOp: currSongOp,
                MuCharts: songMuStates));
        }

        var currentOp = songStates.Sum(s => s.CurrentOp);
        var maxOp = songStates.Sum(s => s.MaxOp);
        var opPercent = maxOp > 0 ? currentOp / maxOp * 100.0 : 0.0;
        var totalMuCharts = muChartStates.Count;
        var minScore = totalMuCharts > 0 ? muChartStates.Min(c => c.Score) : 0;
        var minRank = FormatRankDisplay(minScore);

        var rankCounts = new ChunithmOpRankCounts(
            Played: played,
            S: sCount,
            SPlus: sPlusCount,
            Ss: ssCount,
            SsPlus: ssPlusCount,
            Sss: sssCount,
            SssPlus: sssPlusCount,
            Fc: fcCount,
            Aj: ajCount,
            Ajc: ajcCount);

        var allMuScores = muChartStates.Select(c => c.Score).ToArray();
        var achieved = new List<ChunithmPossessionTier>();
        ChunithmPossessionTier? nextTierDef = null;
        var remaining = new List<ChunithmPossessionTier>();

        foreach (var tier in ChunithmOverPower.PossessionTiers)
        {
            if (nextTierDef is null && ChunithmOverPower.IsTierAchieved(tier, currentRating, currentOp, maxOp, allMuScores))
            {
                achieved.Add(tier);
            }
            else if (nextTierDef is null)
            {
                nextTierDef = tier;
            }
            else
            {
                remaining.Add(tier);
            }
        }

        var nextPlan = nextTierDef is null
            ? null
            : BuildNextTierPlan(nextTierDef, currentRating, currentOp, maxOp, songStates, muChartStates);

        return new ChunithmOpHowToReport(
            CurrentOp: currentOp,
            MaxOp: maxOp,
            OpPercent: opPercent,
            CurrentRating: currentRating,
            ActiveSongCount: songStates.Count,
            TotalMuCharts: totalMuCharts,
            MinScoreAchieved: minScore,
            MinRankAchieved: minRank,
            RankCounts: rankCounts,
            AchievedTiers: achieved,
            NextTier: nextPlan,
            RemainingUnachievedTiers: remaining);
    }

    private static ChunithmNextTierPlan BuildNextTierPlan(
        ChunithmPossessionTier tier,
        decimal currentRating,
        double currentOp,
        double maxOp,
        IReadOnlyList<SongOpState> songStates,
        IReadOnlyList<MuChartState> muChartStates)
    {
        var ratingMet = currentRating >= tier.RequiredRating;
        var ratingGap = Math.Max(0m, tier.RequiredRating - currentRating);

        // (1) 成绩提升需求：筛选低于最低分数线的 M/U 谱面，按离目标最近（分差升序）→ 定数升序 → ID 升序取前 3 个样例
        var missingCharts = muChartStates
            .Where(c => c.Score < tier.RequiredMinScore)
            .OrderBy(c => tier.RequiredMinScore - c.Score)
            .ThenBy(c => c.Constant)
            .ThenBy(c => c.SongId)
            .ThenBy(c => c.LevelIdx)
            .ToList();

        var missingCount = missingCharts.Count;
        var samples = missingCharts
            .Take(SampleMissingLimit)
            .Select(c => new ChunithmMissingRankChart(
                SongId: c.SongId,
                Title: c.Title,
                LevelIdx: c.LevelIdx,
                LevelName: c.LevelName,
                Score: c.Score,
                Constant: c.Constant,
                ScoreGap: tier.RequiredMinScore - c.Score))
            .ToList();

        // (2) OP 提升需求
        var hasOpReq = tier.RequiredOpPercent.HasValue;
        var targetOpValue = hasOpReq && maxOp > 0
            ? maxOp * tier.RequiredOpPercent!.Value / 100.0
            : 0.0;
        var rawOpNeeded = hasOpReq ? targetOpValue - currentOp : 0.0;
        var opMet = !hasOpReq || rawOpNeeded <= ChunithmOverPower.Epsilon;
        var opNeeded = opMet ? 0.0 : rawOpNeeded;

        if (!hasOpReq || opMet)
        {
            return new ChunithmNextTierPlan(
                Tier: tier,
                RatingMet: ratingMet,
                RequiredRating: tier.RequiredRating,
                RatingGap: ratingGap,
                IsRatingAdvisory: tier.IsRatingAdvisory,
                RatingNote: tier.RatingNote,
                MissingRankChartCount: missingCount,
                SampleMissingCharts: samples,
                HasOpRequirement: hasOpReq,
                OpMet: opMet,
                TargetOpPercent: tier.RequiredOpPercent,
                TargetOpValue: targetOpValue,
                OpNeeded: opNeeded,
                MinAjcCharts: 0,
                MaxAjcCharts: 0,
                CanReachWithoutAjc: true,
                MinAjCharts: 0,
                MaxAjCharts: 0);
        }

        // Step A (供 Rule 2 & Rule 3 共用)：将所有未达最低评级的 M/U 谱面先模拟补分到 exact targetRankMinScore（无 FC 加成）
        var patchedSongIds = new HashSet<long>();
        var simSongOps = new double[songStates.Count];
        var simTotalOp = 0.0;

        for (var i = 0; i < songStates.Count; i++)
        {
            var s = songStates[i];
            var simOp = s.CurrentOp;
            foreach (var mu in s.MuCharts)
            {
                if (mu.Score < tier.RequiredMinScore)
                {
                    patchedSongIds.Add(s.SongId);
                    var patchedOp = ChunithmOverPower.CalcOverPower(mu.Constant, tier.RequiredMinScore, fc: null);
                    if (patchedOp > simOp) simOp = patchedOp;
                }
            }

            simSongOps[i] = simOp;
            simTotalOp += simOp;
        }

        // Rule 1 + Rule 2：AJC 路线（无扣减，ceiling = songMaxOp）
        var (canReachAjc, minAjc, maxAjc) = ComputeRouteCounts(
            songStates,
            simSongOps,
            patchedSongIds,
            missingCount,
            targetOpValue,
            opNeeded,
            simTotalOp,
            ceilingDeduction: 0.0);

        // Rule 3：不 AJC（约 AJ）路线（每曲上限扣 0.25 OP）
        var (canReachAj, minAj, maxAj) = ComputeRouteCounts(
            songStates,
            simSongOps,
            patchedSongIds,
            missingCount,
            targetOpValue,
            opNeeded,
            simTotalOp,
            ceilingDeduction: ChunithmOverPower.AjcMinusAjBonus);

        return new ChunithmNextTierPlan(
            Tier: tier,
            RatingMet: ratingMet,
            RequiredRating: tier.RequiredRating,
            RatingGap: ratingGap,
            IsRatingAdvisory: tier.IsRatingAdvisory,
            RatingNote: tier.RatingNote,
            MissingRankChartCount: missingCount,
            SampleMissingCharts: samples,
            HasOpRequirement: true,
            OpMet: false,
            TargetOpPercent: tier.RequiredOpPercent,
            TargetOpValue: targetOpValue,
            OpNeeded: opNeeded,
            MinAjcCharts: canReachAjc ? minAjc : songStates.Count,
            MaxAjcCharts: canReachAjc ? maxAjc : Math.Max(missingCount, songStates.Count),
            CanReachWithoutAjc: canReachAj,
            MinAjCharts: canReachAj ? minAj : null,
            MaxAjCharts: canReachAj ? maxAj : null);
    }

    private static (bool CanReach, int MinCharts, int MaxCharts) ComputeRouteCounts(
        IReadOnlyList<SongOpState> songStates,
        double[] simSongOps,
        HashSet<long> patchedSongIds,
        int missingRankChartCount,
        double targetOpValue,
        double opNeeded,
        double simTotalOp,
        double ceilingDeduction)
    {
        // Rule 1（「至少」）：按每曲可达增益降序累加，最终取 Math.Max(rawMin, missingRankChartCount)
        var gains = new List<double>(songStates.Count);
        var totalHeadroom = 0.0;

        for (var i = 0; i < songStates.Count; i++)
        {
            var s = songStates[i];
            var ceiling = Math.Max(0.0, s.MaxOp - ceilingDeduction);
            var gain = Math.Max(0.0, ceiling - s.CurrentOp);
            if (gain > ChunithmOverPower.Epsilon)
            {
                gains.Add(gain);
                totalHeadroom += gain;
            }
        }

        if (totalHeadroom + ChunithmOverPower.Epsilon < opNeeded)
        {
            return (false, 0, 0);
        }

        gains.Sort((a, b) => b.CompareTo(a));
        var acc = 0.0;
        var rawMin = 0;
        foreach (var g in gains)
        {
            acc += g;
            rawMin++;
            if (acc + ChunithmOverPower.Epsilon >= opNeeded) break;
        }

        var minCharts = Math.Max(rawMin, missingRankChartCount);

        // Rule 2（「至多」）：Step A 补分后若仍不足，按 postPatchGain 升序累加，已补分曲目不重复计数
        var remDeficit = targetOpValue - simTotalOp;
        if (remDeficit <= ChunithmOverPower.Epsilon)
        {
            return (true, minCharts, missingRankChartCount);
        }

        var postPatchCandidates = new List<(double Gain, bool AlreadyPatched, long SongId)>(songStates.Count);
        for (var i = 0; i < songStates.Count; i++)
        {
            var s = songStates[i];
            var ceiling = Math.Max(0.0, s.MaxOp - ceilingDeduction);
            var postGain = Math.Max(0.0, ceiling - simSongOps[i]);
            if (postGain > ChunithmOverPower.Epsilon)
            {
                postPatchCandidates.Add((postGain, patchedSongIds.Contains(s.SongId), s.SongId));
            }
        }

        // 升序（最差情况：先拿增益最小的曲目）；同增益时未补分曲目优先以保证上界保守且确定
        postPatchCandidates.Sort((a, b) =>
        {
            var cmp = a.Gain.CompareTo(b.Gain);
            if (cmp != 0) return cmp;
            cmp = (a.AlreadyPatched ? 1 : 0).CompareTo(b.AlreadyPatched ? 1 : 0);
            if (cmp != 0) return cmp;
            return a.SongId.CompareTo(b.SongId);
        });

        var newlyTouched = 0;
        foreach (var candidate in postPatchCandidates)
        {
            remDeficit -= candidate.Gain;
            if (!candidate.AlreadyPatched) newlyTouched++;
            if (remDeficit <= ChunithmOverPower.Epsilon) break;
        }

        var maxCharts = missingRankChartCount + newlyTouched;
        return (true, minCharts, maxCharts);
    }

    internal static string FormatRankDisplay(int achievement) => achievement switch
    {
        <= 0 => "NP",
        >= ChunithmScore.RankSssp => "SSS+",
        >= ChunithmScore.RankSss => "SSS",
        >= ChunithmScore.RankSsp => "SS+",
        >= ChunithmScore.RankSs => "SS",
        >= 990_000 => "S+",
        >= 975_000 => "S",
        >= 950_000 => "AAA",
        >= 925_000 => "AA",
        >= 900_000 => "A",
        >= 800_000 => "BBB",
        >= 700_000 => "BB",
        >= 600_000 => "B",
        >= 500_000 => "C",
        _ => "D"
    };

    private sealed record MuChartState(
        long SongId,
        string Title,
        int LevelIdx,
        string LevelName,
        double Constant,
        int Score);

    private sealed record SongOpState(
        long SongId,
        double MaxOp,
        double CurrentOp,
        IReadOnlyList<MuChartState> MuCharts);

    private static readonly IReadOnlyDictionary<(long Id, int LevelIdx), ChunithmScore> EmptyScoreMap =
        new Dictionary<(long Id, int LevelIdx), ChunithmScore>();
}
