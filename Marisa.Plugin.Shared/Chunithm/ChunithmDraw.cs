namespace Marisa.Plugin.Shared.Chunithm;

using Marisa.Plugin.Shared.Versus;
using Newtonsoft.Json.Linq;

public static class ChunithmDraw
{
    public static Task<string> DrawVersus(ChunithmVersusBatch.SingleData data) =>
        WebApi.ChunithmVersus(new WebContext(new { chuVersus = data }).Id);

    public static Task<string> DrawVersusBatch(ChunithmVersusBatch batch, int page) =>
        WebApi.ChunithmVersusBatch(new WebContext(new { chuVersusBatch = batch.GetPage(page) }).Id);

    public static Task<string> DrawVersusMulti(ChunithmVersusMulti result, int round, IReadOnlyList<VersusStanding> standings) =>
        WebApi.ChunithmVersusMulti(new WebContext(new { chuVersusMulti = result.GetSingle(round, standings) }).Id);

    public static Task<string> DrawVersusMultiBatch(ChunithmVersusMulti result, int page, int round, IReadOnlyList<VersusStanding> standings) =>
        WebApi.ChunithmVersusMultiBatch(new WebContext(new { chuVersusMultiBatch = result.GetPage(page, round, standings) }).Id);

    public static Task<string> DrawSongScore(ChunithmSongScore.PageData data) =>
        WebApi.ChunithmSongScore(new WebContext(new { chuSongScore = data }).Id);

    public static JObject BuildBestScoresPayload(
        ChunithmRating rating,
        long? qq = null,
        ChunithmPlayerOpSummary? opSummary = null,
        string? filteredTitle = null,
        bool merged = false,
        string? avatarUrl = null)
    {
        var payload = JObject.FromObject(rating);

        if (qq is > 0)
        {
            payload["qq"] = qq.Value;
        }

        if (!string.IsNullOrWhiteSpace(avatarUrl))
        {
            payload["avatarUrl"] = avatarUrl.Trim();
        }

        var effectiveTitle = !string.IsNullOrWhiteSpace(filteredTitle)
            ? filteredTitle.Trim()
            : rating.Title?.Trim();
        if (!string.IsNullOrWhiteSpace(effectiveTitle))
        {
            payload["filtered_title"] = effectiveTitle;
            payload["title"] = effectiveTitle;
        }

        if (merged)
        {
            payload["merged"] = true;
        }

        if (opSummary is { MaxOp: > 0 })
        {
            payload["op_summary"] = new JObject
            {
                ["current_op"] = opSummary.CurrentOp,
                ["max_op"] = opSummary.MaxOp,
                ["op_percent"] = opSummary.OpPercent,
                ["current_tier"] = opSummary.CurrentTier is null
                    ? JValue.CreateNull()
                    : new JValue(opSummary.CurrentTier.Name),
                ["next_tier"] = opSummary.NextTier is null
                    ? JValue.CreateNull()
                    : new JValue(opSummary.NextTier.Name),
                ["next_tier_op_percent"] = opSummary.NextTier?.RequiredOpPercent is { } reqPct
                    ? new JValue(reqPct)
                    : JValue.CreateNull(),
                ["op_to_next_tier"] = opSummary.NextTier is not null
                    ? new JValue(opSummary.OpToNextTier)
                    : JValue.CreateNull(),
                ["missing_rank_charts"] = opSummary.NextTier is not null
                    ? new JValue(opSummary.MissingRankChartsToNextTier)
                    : JValue.CreateNull(),
                ["next_tier_min_rank"] = opSummary.NextTier is not null
                    ? new JValue(opSummary.NextTier.RequiredMinRank)
                    : JValue.CreateNull()
            };
        }

        return payload;
    }

    public static Task<string> DrawBestScores(
        ChunithmRating rating,
        bool b50,
        long? qq = null,
        ChunithmPlayerOpSummary? opSummary = null,
        string? filteredTitle = null,
        bool merged = false,
        string? avatarUrl = null)
    {
        var payload = BuildBestScoresPayload(rating, qq, opSummary, filteredTitle, merged, avatarUrl);
        var ctx = new WebContext();
        ctx.Put("rating", payload);
        return WebApi.ChunithmBest(ctx.Id, b50);
    }

    public static JObject BuildOpHowToPayload(
        string nickname,
        ChunithmOpHowToReport report,
        long? qq = null,
        string? dataSource = null,
        string? avatarUrl = null)
    {
        return new JObject
        {
            ["nickname"] = string.IsNullOrWhiteSpace(nickname) ? "CHUNITHM Player" : nickname.Trim(),
            ["qq"] = qq is > 0 ? new JValue(qq.Value) : JValue.CreateNull(),
            ["avatarUrl"] = string.IsNullOrWhiteSpace(avatarUrl) ? JValue.CreateNull() : new JValue(avatarUrl.Trim()),
            ["dataSource"] = string.IsNullOrWhiteSpace(dataSource) ? JValue.CreateNull() : new JValue(dataSource.Trim()),
            ["currentRating"] = report.CurrentRating,
            ["currentOp"] = report.CurrentOp,
            ["maxOp"] = report.MaxOp,
            ["opPercent"] = report.OpPercent,
            ["totalMuCharts"] = report.TotalMuCharts,
            ["totalOpSongs"] = report.ActiveSongCount,
            ["minRankAchieved"] = report.MinRankAchieved,
            ["rankCounts"] = new JObject
            {
                ["s"] = report.RankCounts.S,
                ["sp"] = report.RankCounts.SPlus,
                ["ss"] = report.RankCounts.Ss,
                ["ssp"] = report.RankCounts.SsPlus,
                ["sss"] = report.RankCounts.Sss,
                ["sssp"] = report.RankCounts.SssPlus,
                ["fc"] = report.RankCounts.Fc,
                ["aj"] = report.RankCounts.Aj,
                ["ajc"] = report.RankCounts.Ajc
            },
            ["achievedTiers"] = new JArray(report.AchievedTiers.Select(SerializePossessionTier)),
            ["nextTier"] = report.NextTier is null ? JValue.CreateNull() : SerializeNextTier(report.NextTier),
            ["remainingUnachievedTiers"] = new JArray(report.RemainingUnachievedTiers.Select(SerializePossessionTier))
        };
    }

    public static Task<string> DrawOpHowTo(
        string nickname,
        ChunithmOpHowToReport report,
        long? qq = null,
        string? dataSource = null,
        string? avatarUrl = null)
    {
        var payload = BuildOpHowToPayload(nickname, report, qq, dataSource, avatarUrl);
        return WebApi.ChunithmOpHowTo(new WebContext(new { opHowTo = payload }).Id);
    }

    public static async Task<string> DrawGroupedSong(
        IEnumerable<IGrouping<string, (double Constant, int LevelIdx, ChunithmSong Song)>> groupedSong,
        IReadOnlyDictionary<(long SongId, int LevelIdx), ChunithmScore> scores,
        string sort = "",
        string title = "")
    {
        var ctx = new WebContext();
        ctx.Put("GroupedSongs", groupedSong.Select(x => new { x.Key, x }).ToArray());
        ctx.Put("Scores", scores);
        ctx.Put("Title", title);

        return await WebApi.ChunithmSummary(ctx.Id, sort);
    }

    private static JObject SerializePossessionTier(ChunithmPossessionTier tier) => new()
    {
        ["key"] = tier.Key,
        ["name"] = tier.Name,
        ["shortName"] = tier.ShortBadge,
        ["requiredRating"] = tier.RequiredRating,
        ["ratingNote"] = tier.RatingNote is null ? JValue.CreateNull() : new JValue(tier.RatingNote),
        ["requiredRank"] = tier.RequiredMinRank,
        ["requiredMinScore"] = tier.RequiredMinScore,
        ["requiredOpPercent"] = tier.RequiredOpPercent.HasValue
            ? new JValue(tier.RequiredOpPercent.Value)
            : JValue.CreateNull(),
        ["conditionSummary"] = tier.BriefCondition
    };

    private static JObject SerializeNextTier(ChunithmNextTierPlan plan) => new()
    {
        ["tier"] = SerializePossessionTier(plan.Tier),
        ["ratingMet"] = plan.RatingMet,
        ["requiredRating"] = plan.RequiredRating,
        ["ratingGap"] = plan.RatingGap,
        ["ratingAdvisory"] = plan.IsRatingAdvisory,
        ["missingRankChartCount"] = plan.MissingRankChartCount,
        ["sampleMissingCharts"] = new JArray(plan.SampleMissingCharts.Select(c => new JObject
        {
            ["songId"] = c.SongId,
            ["title"] = c.Title,
            ["levelIndex"] = c.LevelIdx,
            ["levelLabel"] = c.LevelName,
            ["constant"] = c.Constant,
            ["score"] = c.Score,
            ["rank"] = ChunithmOpHowTo.FormatRankDisplay(c.Score)
        })),
        ["targetOpPercent"] = plan.TargetOpPercent.HasValue
            ? new JValue(plan.TargetOpPercent.Value)
            : JValue.CreateNull(),
        ["targetOpValue"] = plan.HasOpRequirement
            ? new JValue(plan.TargetOpValue)
            : JValue.CreateNull(),
        ["opNeeded"] = plan.OpNeeded,
        ["opMet"] = plan.OpMet,
        ["minAjcCharts"] = plan.MinAjcCharts,
        ["maxAjcCharts"] = plan.MaxAjcCharts,
        ["canReachWithoutAjc"] = plan.CanReachWithoutAjc,
        ["minAjCharts"] = plan.MinAjCharts ?? 0,
        ["maxAjCharts"] = plan.MaxAjCharts ?? 0
    };
}
