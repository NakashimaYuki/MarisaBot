using Newtonsoft.Json.Linq;
using SixLabors.Fonts;
using SixLabors.ImageSharp;

namespace Marisa.Plugin.Shared.MaiMaiDx;

public sealed record SessionReportClearedSong(
    long SongId,
    string Title,
    int LevelIdx,
    double Achievement);

public sealed record SessionReportClearedKadai(
    string KadaiTitle,
    string AssignerName,
    long AssignerQq,
    IReadOnlyList<SessionReportClearedSong> ClearedSongs);

public static class MaiMaiDraw
{
    public static JObject BuildBestScoresPayload(DxRating b50, string? theme = null)
    {
        var payload = JObject.FromObject(b50);
        if (!string.IsNullOrWhiteSpace(theme) &&
            !theme.Trim().Equals(B50ThemeStore.RandomThemeId, StringComparison.OrdinalIgnoreCase))
        {
            payload["theme"] = theme.Trim().ToLowerInvariant();
        }

        return payload;
    }

    public static Task<string> DrawBestScores(DxRating b50, string? theme = null)
    {
        var context = new WebContext(new { b50 = BuildBestScoresPayload(b50, theme) });
        return WebApi.MaiMaiBest(context.Id);
    }

    public static JObject BuildTrueBreak50Payload(
        string nickname,
        int playerRating,
        TrueBreak50Result result,
        string? theme = null)
    {
        var sdScores = new JArray();
        foreach (var entry in result.Top50)
        {
            var score = entry.Score;
            var song = entry.Song;
            var maxDx = score.MaxDx > 0
                ? score.MaxDx
                : (entry.Chart.Notes.Count > 0 ? entry.Chart.Notes.Sum() * 3L : 0L);
            var level = !string.IsNullOrWhiteSpace(score.Level)
                ? score.Level
                : (score.LevelIdx >= 0 && score.LevelIdx < song.Levels.Count ? song.Levels[score.LevelIdx] : "");

            sdScores.Add(new JObject
            {
                ["achievements"] = score.Achievement,
                ["ds"] = entry.Constant,
                ["dxScore"] = score.DxScore,
                ["max_dx"] = maxDx,
                ["fc"] = score.Fc ?? "",
                ["fs"] = score.Fs ?? "",
                ["level"] = level,
                ["level_index"] = score.LevelIdx,
                ["level_label"] = score.LevelIdx >= 0 && score.LevelIdx < MaiMaiSong.LevelNameAll.Count
                    ? MaiMaiSong.LevelNameAll[score.LevelIdx]
                    : "",
                ["ra"] = entry.TrueBreakCount,
                ["rate"] = SongScore.CalcRank(score.Achievement),
                ["id"] = song.Id,
                ["song_id"] = song.Id,
                ["title"] = !string.IsNullOrWhiteSpace(score.Title) ? score.Title : song.Title,
                ["type"] = !string.IsNullOrWhiteSpace(score.Type) ? score.Type : song.Type,
                ["true_break_count"] = entry.TrueBreakCount,
                ["is_fallback_total_break"] = entry.IsFallbackTotalBreak
            });
        }

        var payload = new JObject
        {
            ["nickname"] = nickname ?? "",
            ["rating"] = playerRating,
            ["title"] = "真绝赞 50",
            ["merged"] = true,
            ["mode"] = "true_break",
            ["true_break_meta"] = new JObject
            {
                ["top50_total"] = result.Top50TrueBreakTotal,
                ["all_101_count"] = result.Total101ChartCount,
                ["all_101_total"] = result.All101TrueBreakTotal
            },
            ["charts"] = new JObject
            {
                ["dx"] = new JArray(),
                ["sd"] = sdScores
            }
        };

        if (!string.IsNullOrWhiteSpace(theme) &&
            !theme.Trim().Equals(B50ThemeStore.RandomThemeId, StringComparison.OrdinalIgnoreCase))
        {
            payload["theme"] = theme.Trim().ToLowerInvariant();
        }

        return payload;
    }

    public static Task<string> DrawTrueBreak50(
        string nickname,
        int playerRating,
        TrueBreak50Result result,
        string? theme = null)
    {
        var context = new WebContext(new { b50 = BuildTrueBreak50Payload(nickname, playerRating, result, theme) });
        return WebApi.MaiMaiBest(context.Id);
    }

    public static JObject BuildB50ThemeGalleryPayload(
        string? nickname,
        string? currentThemeId,
        IReadOnlyList<long>? sampleCovers = null)
    {
        var normalizedCurrent = string.IsNullOrWhiteSpace(currentThemeId) ||
                                currentThemeId.Trim().Equals(B50ThemeStore.RandomThemeId, StringComparison.OrdinalIgnoreCase)
            ? null
            : currentThemeId.Trim().ToLowerInvariant();

        var payload = new JObject
        {
            ["nickname"] = nickname ?? "",
            ["current_theme"] = normalizedCurrent is null ? JValue.CreateNull() : new JValue(normalizedCurrent)
        };

        if (sampleCovers is { Count: > 0 })
        {
            payload["sample_covers"] = new JArray(sampleCovers);
        }

        return payload;
    }

    public static Task<string> DrawB50ThemeGallery(
        string? nickname,
        string? currentThemeId,
        IReadOnlyList<long>? sampleCovers = null)
    {
        var context = new WebContext(new { b50Themes = BuildB50ThemeGalleryPayload(nickname, currentThemeId, sampleCovers) });
        return WebApi.MaiMaiB50Themes(context.Id);
    }

    public static Task<string> DrawGroupRank(JObject payload)
    {
        ArgumentNullException.ThrowIfNull(payload);
        var context = new WebContext(new { groupRank = payload });
        return WebApi.MaiMaiGroupRank(context.Id);
    }

    public static JObject BuildSessionReportPayload(
        string nickname,
        long qq,
        string sourceDisplayName,
        MaiMaiSessionDiff diff,
        IReadOnlyList<SessionReportClearedKadai>? clearedKadais = null,
        IReadOnlyDictionary<long, MaiMaiSong>? songsById = null,
        bool usedFallback = false,
        string? fallbackNotice = null,
        string? avatarUrl = null)
    {
        const int maxHighlightItems = 6;

        var b50Entries = new JArray();
        foreach (var entry in diff.NewB50Entries.Concat(diff.ImprovedB50Entries))
        {
            b50Entries.Add(new JObject
            {
                ["songId"] = entry.SongId,
                ["title"] = entry.Title,
                ["levelIdx"] = entry.LevelIdx,
                ["ds"] = entry.Constant,
                ["isNewEntry"] = entry.IsNewEntry,
                ["prevAch"] = entry.PreviousAchievement.HasValue ? new JValue(entry.PreviousAchievement.Value) : JValue.CreateNull(),
                ["currAch"] = entry.CurrentAchievement,
                ["prevRa"] = entry.PreviousRating.HasValue ? new JValue(entry.PreviousRating.Value) : JValue.CreateNull(),
                ["currRa"] = entry.CurrentRating,
                ["deltaRa"] = entry.DeltaRating,
                ["fc"] = entry.Fc ?? "",
                ["fs"] = entry.Fs ?? "",
                ["dxStar"] = entry.DxStar,
                ["isNewB15"] = entry.IsNewB15
            });
        }

        var allHighlights = diff.OtherHighlightImprovements ?? [];
        var otherHighlights = new JArray();
        foreach (var h in allHighlights.Take(maxHighlightItems))
        {
            var dxStar = 0;
            if (songsById is not null &&
                songsById.TryGetValue(h.SongId, out var song) &&
                h.LevelIdx >= 0 && h.LevelIdx < song.Charts.Count)
            {
                var maxDx = song.Charts[h.LevelIdx].Notes.Sum() * 3L;
                dxStar = PlateData.DxScoreStar(h.CurrentDxScore, maxDx);
            }

            var (badge, badgeKind) = MapHighlightBadge(h.Reason);
            otherHighlights.Add(new JObject
            {
                ["songId"] = h.SongId,
                ["title"] = h.Title,
                ["levelIdx"] = h.LevelIdx,
                ["ds"] = h.Constant,
                ["prevAch"] = h.PreviousAchievement.HasValue ? new JValue(h.PreviousAchievement.Value) : JValue.CreateNull(),
                ["currAch"] = h.CurrentAchievement,
                ["fc"] = h.CurrentFc ?? "",
                ["fs"] = h.CurrentFs ?? "",
                ["dxStar"] = dxStar,
                ["badge"] = badge,
                ["badgeKind"] = badgeKind
            });
        }

        var moreHighlightCount = Math.Max(0, allHighlights.Count - maxHighlightItems);

        var kadaisArray = new JArray();
        if (clearedKadais is { Count: > 0 })
        {
            foreach (var k in clearedKadais)
            {
                var songsArr = new JArray();
                foreach (var s in k.ClearedSongs)
                {
                    songsArr.Add(new JObject
                    {
                        ["songId"] = s.SongId,
                        ["title"] = s.Title,
                        ["levelIdx"] = s.LevelIdx,
                        ["ach"] = Math.Round(s.Achievement, 4)
                    });
                }

                kadaisArray.Add(new JObject
                {
                    ["kadaiTitle"] = k.KadaiTitle,
                    ["assignerName"] = k.AssignerName ?? "",
                    ["assignerQq"] = k.AssignerQq.ToString(),
                    ["clearedSongs"] = songsArr
                });
            }
        }

        var syncedLocal = diff.CurrentCapturedAtUtc.ToLocalTime();
        var prevLocal = diff.PreviousCapturedAtUtc?.ToLocalTime();

        return new JObject
        {
            ["nickname"] = nickname ?? "",
            ["qq"] = qq.ToString(),
            ["avatarUrl"] = string.IsNullOrWhiteSpace(avatarUrl) ? JValue.CreateNull() : new JValue(avatarUrl),
            ["source"] = sourceDisplayName ?? "",
            ["syncedAtText"] = syncedLocal.ToString("yyyy-MM-dd HH:mm"),
            ["usedFallback"] = usedFallback,
            ["fallbackNotice"] = string.IsNullOrWhiteSpace(fallbackNotice) ? JValue.CreateNull() : new JValue(fallbackNotice),
            ["prevRating"] = diff.PreviousRating,
            ["currRating"] = diff.CurrentRating,
            ["deltaRating"] = diff.DeltaRating,
            ["b35Rating"] = diff.B35Rating,
            ["b15Rating"] = diff.B15Rating,
            ["changedChartCount"] = diff.ChangedChartCount,
            ["isBaseline"] = diff.IsBaseline,
            ["isCircuitBroken"] = diff.IsCircuitBroken,
            ["circuitBreakReason"] = string.IsNullOrWhiteSpace(diff.CircuitBreakReason) ? JValue.CreateNull() : new JValue(diff.CircuitBreakReason),
            ["prevSyncedAtText"] = prevLocal.HasValue ? new JValue(prevLocal.Value.ToString("MM-dd HH:mm")) : JValue.CreateNull(),
            ["b50Entries"] = b50Entries,
            ["otherHighlights"] = otherHighlights,
            ["moreHighlightCount"] = moreHighlightCount,
            ["clearedKadais"] = kadaisArray
        };
    }

    public static Task<string> DrawSessionReport(
        string nickname,
        long qq,
        string sourceDisplayName,
        MaiMaiSessionDiff diff,
        IReadOnlyList<SessionReportClearedKadai>? clearedKadais = null,
        IReadOnlyDictionary<long, MaiMaiSong>? songsById = null,
        bool usedFallback = false,
        string? fallbackNotice = null,
        string? avatarUrl = null)
    {
        var payload = BuildSessionReportPayload(
            nickname,
            qq,
            sourceDisplayName,
            diff,
            clearedKadais,
            songsById,
            usedFallback,
            fallbackNotice,
            avatarUrl);
        var context = new WebContext(new { sessionReport = payload });
        return WebApi.MaiMaiSessionReport(context.Id);
    }

    private static (string Badge, string BadgeKind) MapHighlightBadge(string? reason) =>
        (reason ?? "").Trim().ToUpperInvariant() switch
        {
            "AP+" => ("NEW AP+", "app"),
            "AP" => ("NEW AP", "ap"),
            "SSS+" => ("NEW SSS+", "sssp"),
            "SSS" => ("NEW SSS", "sss"),
            "FDX+" => ("NEW FDX+", "dx"),
            "FDX" => ("NEW FDX", "dx"),
            "FC+" => ("NEW FC+", "fcp"),
            "FC" => ("NEW FC", "fc"),
            var r when !string.IsNullOrWhiteSpace(r) => (r, "pb"),
            _ => ("PB", "pb")
        };

    public static Task<string> DrawVersusBatch(MaiVersusBatch batch, int page)
    {
        var context = new WebContext(new { versusBatch = batch.GetPage(page) });
        return WebApi.MaiMaiVersusBatch(context.Id);
    }

    public static Task<string> DrawVersusMulti(MaiVersusMulti result, int round, IReadOnlyList<MaiVersusMulti.Standing> standings)
    {
        var context = new WebContext(new { versusMulti = result.GetSingle(round, standings) });
        return WebApi.MaiMaiVersusMulti(context.Id);
    }

    public static Task<string> DrawVersusMultiBatch(
        MaiVersusMulti result, int page, int round, IReadOnlyList<MaiVersusMulti.Standing> standings)
    {
        var context = new WebContext(new { versusMultiBatch = result.GetPage(page, round, standings) });
        return WebApi.MaiMaiVersusMultiBatch(context.Id);
    }

    /// <summary>
    ///     画汇总表（前端渲染）。把 grouped songs + scores 投到 WebContext，让
    ///     Marisa.Frontend 的 /maimai/summary 页面用 Puppeteer 截图。
    /// </summary>
    public static async Task<string> DrawGroupedSong(
        IEnumerable<IGrouping<string, (double Constant, int LevelIdx, MaiMaiSong Song)>> groupedSong,
        IReadOnlyDictionary<(long SongId, int LevelIdx), SongScore> scores,
        string title = "SUMMARY")
    {
        var ctx = new WebContext();
        ctx.Put("GroupedSongs", groupedSong.Select(g => new
        {
            g.Key,
            x = g.Select(t => new { Item1 = t.Constant, Item2 = t.LevelIdx, Item3 = ProjectSong(t.Song, t.LevelIdx) }).ToArray(),
        }).ToArray());
        ctx.Put("Scores", scores);
        ctx.Put("Title", title);
        ctx.Put("Plate", null);
        return await WebApi.MaiMaiSummary(ctx.Id);
    }

    /// <summary>
    ///     把 MaiMaiSong 收窄成 Vue 渲染需要的最小投影：Id（cell key / cover url）、Title、
    ///     MaxDx（DxScore 维度阈值判定）。生产 WebContext payload 之前发的是整个 MaiMaiSong
    ///     对象包括 Charters/Constants/Charts 等大量 Vue 不读的字段，浪费带宽 + 触发 NoCover
    ///     getter 在 fixture-gen 场景下炸 ResourceManager init。
    /// </summary>
    private static object ProjectSong(MaiMaiSong song, int levelIdx) => new
    {
        song.Id,
        song.Title,
        MaxDx = levelIdx < song.Charts.Count ? song.Charts[levelIdx].Notes.Sum() * 3 : 0,
    };

    /// <summary>
    ///     画完成表（plate progress）。复用 /maimai/summary 前端页面 + plate 模式：
    ///     额外传 query 信息（dim/level/displayName/levelIdx），前端按维度筛达成 + 叠印章 + 居中 marker。
    /// </summary>
    public static async Task<string> DrawPlateProgress(
        PlateData.Query query,
        IReadOnlyList<(double Constant, int LevelIdx, MaiMaiSong Song)> pairs,
        IReadOnlyList<(double Constant, int LevelIdx, MaiMaiSong Song)> namePlateCharts,
        IReadOnlyDictionary<(long SongId, int LevelIdx), SongScore> scores,
        string title)
    {
        // 分组策略：
        // - Level selector (输入 "14" / "14+")：按定数 F1 字符串分组（"14.6" / "14.5" / ... / "14.0"），
        //   因为整张表都是同一 lv label，再按 label 分组等于一个大 group，没有可读性。
        // - 其他 selector（版本/谱师/类别/作曲家/定数等）：按 lv label 分组（"15+" / "15" / "14+" / ...），
        //   跨多 lv label 时分块呈现。
        // 任一 selector 是 Level（如 "镜代13+" 含 Level("13+")）就按定数分组。
        var isLevelSelector = query.Selectors.Any(s => s is PlateData.Selector.Level);

        string GroupKey((double Constant, int LevelIdx, MaiMaiSong Song) t) =>
            isLevelSelector
                ? t.Constant.ToString("F1", System.Globalization.CultureInfo.InvariantCulture)
                : t.Song.Levels[t.LevelIdx];

        int GroupSortKey(string key) =>
            isLevelSelector
                ? (int)Math.Round(double.Parse(key, System.Globalization.CultureInfo.InvariantCulture) * 10)
                : LevelSortKey(key);

        var grouped = pairs
            .OrderByDescending(t => t.Constant)
            .GroupBy(GroupKey)
            .OrderByDescending(g => GroupSortKey(g.Key))
            .Select(g => new
            {
                Key = g.Key,
                x = g.Select(t => new { Item1 = t.Constant, Item2 = t.LevelIdx, Item3 = ProjectSong(t.Song, t.LevelIdx) }).ToArray(),
            })
            .ToArray();

        var ctx = new WebContext();
        ctx.Put("GroupedSongs", grouped);
        ctx.Put("Scores", scores);
        ctx.Put("Title", title);
        ctx.Put("Plate", new
        {
            Dim          = query.Threshold.Dim.ToString(),  // "Achievement" / "Fc" / "Fs" / "DxScore"
            Level        = query.Threshold.Level,
            DisplayName  = query.Threshold.DisplayName,
            NamePlateImg = PlateData.NamePlateImage(query),  // 游戏内成就姓名框贴图；无对应时 null
            Difficulties = namePlateCharts.Count == 0 ? null : namePlateCharts
                .GroupBy(t => t.LevelIdx)
                .OrderBy(g => g.Key)
                .Select(g => new
                {
                    LevelIdx = g.Key,
                    Total    = g.Count(),
                    Done     = g.Count(t => scores.TryGetValue((t.Song.Id, t.LevelIdx), out var s) &&
                                            PlateData.LevelOf(query.Threshold.Dim, s) >= query.Threshold.Level),
                })
                .ToArray(),
        });
        return await WebApi.MaiMaiSummary(ctx.Id);
    }

    /// <summary>把 maimai 难度字符串排序成整数（"15"=30, "15+"=31, "14"=28, "14+"=29 ...）。</summary>
    private static int LevelSortKey(string lv)
    {
        var plus    = lv.EndsWith('+');
        var numPart = plus ? lv[..^1] : lv;
        return int.TryParse(numPart, out var n) ? n * 2 + (plus ? 1 : 0) : 0;
    }

    /// <summary>
    ///     画容错率表
    /// </summary>
    /// <param name="tap">单tap分</param>
    /// <param name="bonus">单绝赞bonus总分</param>
    /// <returns></returns>
    public static Image DrawFaultTable(double tap, double bonus)
    {
        var bm = ResourceManager.GetImage("fault-table.png");

        const int hW = 133, cW = 223;
        const int hH = 75,  cH = 75;

        var consolas = ImageDraw.GetFontFamily("Consolas", "Segoe UI", "Arial Unicode MS Font");

        void DrawString(string s, Font f, int x, int y)
        {
            var m        = s.Measure(f);
            var paddingX = (cW * (x == 3 ? 2 : 1) - m.Width) / 2;
            var paddingY = (cH - m.Height) / 2;

            bm.DrawText(s, f, Color.Black, hW + x * cW + paddingX, hH + y * cH + paddingY);
        }

        var fontS = new Font(consolas, 30, FontStyle.Regular);
        var fontL = new Font(consolas, 32, FontStyle.Regular);

        // perfect
        DrawString($"{0.25 * bonus:F4} / {0.5 * bonus:F4}", fontL, 3, 0);
        // great
        DrawString($"{0.2 * tap:F4}", fontL, 0, 1);
        DrawString($"{0.4 * tap:F4}", fontL, 1, 1);
        DrawString($"{0.6 * tap:F4}", fontL, 2, 1);
        DrawString($"{1.0 * tap + 0.6 * bonus:F4} / {2 * tap + 0.6 * bonus:F4} / {2.5 * tap + 0.6 * bonus:F4}", fontS, 3, 1);
        // good
        DrawString($"{0.5 * tap:F4}", fontL, 0, 2);
        DrawString($"{1.0 * tap:F4}", fontL, 1, 2);
        DrawString($"{1.5 * tap:F4}", fontL, 2, 2);
        DrawString($"{3.0 * tap + 0.7 * bonus:F4}", fontL, 3, 2);
        // miss
        DrawString($"{1.0 * tap:F4}", fontL, 0, 3);
        DrawString($"{2.0 * tap:F4}", fontL, 1, 3);
        DrawString($"{3.0 * tap:F4}", fontL, 2, 3);
        DrawString($"{5.0 * tap + 1.0 * bonus:F4}", fontL, 3, 3);

        return bm;
    }

}
