using System.Collections.Concurrent;
using System.Text.RegularExpressions;
using Flurl.Http;
using Marisa.BotDriver.Plugin;
using Marisa.Plugin.Shared.MaiMaiDx;
using Marisa.Plugin.Shared.MaiMaiDx.DataFetcher;
using Marisa.Plugin.Shared.Util;
using Microsoft.AspNetCore.Mvc;
using WebContextStore = Marisa.Plugin.Shared.Util.WebContext;

namespace Marisa.StartUp.Controllers;

[ApiController]
[Route("Api/MaiMaiYearSummary/[action]")]
public partial class MaiMaiYearSummaryController(IEnumerable<MarisaPluginBase> plugins) : ControllerBase
{
    private static readonly ConcurrentDictionary<string, byte[]> AssetCache = new(StringComparer.Ordinal);
    private const int MaxCachedAssets = 256;

    [GeneratedRegex(@"^[a-zA-Z0-9._-]{1,120}$")]
    private static partial Regex SafeCoverNameRegex();

    [HttpGet]
    public IActionResult Session([FromQuery] string token)
    {
        if (!YearSummaryStore.Default.TryGetSession(token, out var session) || session == null)
        {
            return NotFound(new { message = "编辑链接已过期或不存在，请在 QQ 重新发送「mai 版本总结 编辑」获取新链接" });
        }

        return Ok(new YearSummarySessionPayload
        {
            Token = session.Token,
            HasSavedDraft = session.HasSavedDraft,
            Draft = session.Draft,
            PlayerScores = session.PlayerScores,
            AllPlates = session.AllPlates
        });
    }

    [HttpPost]
    public IActionResult Save([FromQuery] string token, [FromBody] YearSummaryDraft draft)
    {
        var saved = YearSummaryStore.Default.SaveSessionDraft(token, draft);
        if (saved == null)
        {
            return NotFound(new { message = "编辑会话已过期，请在 QQ 重新发送「mai 版本总结 编辑」获取新链接" });
        }

        return Ok(new { ok = true, draft = saved });
    }

    public sealed class RenderPngRequest
    {
        public string? Token { get; set; }
        public YearSummaryDraft? Draft { get; set; }
    }

    [HttpPost]
    public async Task<IActionResult> RenderPng([FromBody] RenderPngRequest request)
    {
        YearSummaryDraft? draft = request.Draft;
        if (draft == null && !string.IsNullOrWhiteSpace(request.Token) &&
            YearSummaryStore.Default.TryGetSession(request.Token, out var session))
        {
            draft = session?.Draft;
        }

        if (draft == null)
        {
            return BadRequest(new { message = "缺少总结数据" });
        }

        var sanitized = !string.IsNullOrWhiteSpace(request.Token)
            ? YearSummaryStore.Default.SaveSessionDraft(request.Token, draft) ?? YearSummary2026.SanitizeDraft(draft)
            : YearSummary2026.SanitizeDraft(draft);

        var context = new WebContextStore(new { summary2026 = YearSummary2026.Serialize(sanitized) });
        var png = await WebApi.MaiMaiYearSummaryPng(context.Id);
        if (png.Length == 0)
        {
            return StatusCode(503, new { message = "图片渲染服务暂不可用" });
        }

        return File(png, "image/png", "maimai-dx-2026-summary.png");
    }

    [HttpGet]
    public async Task<IActionResult> Catalog()
    {
        var songs = GetSongList();
        var catalog = await CircleCatalogService.Default.GetCatalogAsync(songs);
        Response.Headers.CacheControl = "public, max-age=600";
        return Ok(catalog);
    }

    [HttpGet]
    public async Task<IActionResult> GuestLookup([FromQuery] string source, [FromQuery] string query)
    {
        if (string.IsNullOrWhiteSpace(query))
        {
            return BadRequest(new { message = "请输入落雪好友码或水鱼用户名" });
        }

        var trimmed = query.Trim();
        if (string.Equals(source, "lxns", StringComparison.OrdinalIgnoreCase))
        {
            var (profile, timeline) = await LxnsYearSummaryFetcher.TryFetchByFriendCodeAsync(trimmed);
            if (profile == null)
            {
                return NotFound(new { message = "未查询到该落雪好友码，请确认好友码正确或已开启公开查询" });
            }

            return Ok(new { profile, timeline });
        }

        if (string.Equals(source, "divingfish", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(source, "df", StringComparison.OrdinalIgnoreCase))
        {
            var plugin = plugins.OfType<Marisa.Plugin.MaiMaiDx.MaiMaiDx>().FirstOrDefault();
            if (plugin == null) return StatusCode(503, new { message = "舞萌插件未就绪" });

            try
            {
                var fetcher = new DivingFishDataFetcher(plugin.SongDb);
                var player = new ResolvedPlayer(0, trimmed, false, fetcher);
                var b50 = await fetcher.GetRating(player);
                var totalRating = b50.OldScores.Concat(b50.NewScores).Sum(s => s.Rating);
                var profile = new YearSummaryPlayerProfile
                {
                    Source = "divingfish",
                    Nickname = b50.Nickname ?? trimmed,
                    CurrentRating = totalRating
                };
                var scores = b50.OldScores.Concat(b50.NewScores)
                    .OrderByDescending(s => s.Rating)
                    .Select(s => ToScoreOption(s, plugin.SongDb.GetSongById(s.Id)))
                    .ToList();
                var timeline = new YearSummaryTimeline
                {
                    StartDate = YearSummary2026.StartDate,
                    EndDate = YearSummary2026.EndDate,
                    EndRating = totalRating > 0 ? totalRating : null
                };
                return Ok(new { profile, timeline, scores });
            }
            catch (Exception e)
            {
                return BadRequest(new { message = $"水鱼查询失败：{e.Message}" });
            }
        }

        return BadRequest(new { message = "不支持的查分器类型" });
    }

    [HttpGet]
    public async Task<IActionResult> Asset([FromQuery] string kind, [FromQuery] int id)
    {
        if (id <= 0 || id > 99999999) return BadRequest();
        var normalizedKind = kind?.ToLowerInvariant();
        if (normalizedKind is not ("icon" or "plate" or "frame" or "jacket")) return BadRequest();

        var cacheKey = $"lxns:{normalizedKind}:{id}";
        var bytes = await GetOrFetchBytesAsync(cacheKey, $"https://assets2.lxns.net/maimai/{normalizedKind}/{id}.png");
        if (bytes == null) return NotFound();

        Response.Headers.CacheControl = "public, max-age=86400";
        return File(bytes, "image/png");
    }

    [HttpGet]
    public async Task<IActionResult> ExternalCover([FromQuery] string name)
    {
        if (string.IsNullOrWhiteSpace(name) || !SafeCoverNameRegex().IsMatch(name) || name.Contains("..", StringComparison.Ordinal))
        {
            return BadRequest();
        }

        var cacheKey = $"dp4p:{name}";
        var bytes = await GetOrFetchBytesAsync(cacheKey, $"https://dp4p6x0xfi5o9.cloudfront.net/maimai/img/cover/{name}");
        if (bytes == null) return NotFound();

        Response.Headers.CacheControl = "public, max-age=86400";
        var contentType = name.EndsWith(".jpg", StringComparison.OrdinalIgnoreCase) ||
                          name.EndsWith(".jpeg", StringComparison.OrdinalIgnoreCase)
            ? "image/jpeg"
            : "image/png";
        return File(bytes, contentType);
    }

    private IReadOnlyList<MaiMaiSong> GetSongList()
    {
        var plugin = plugins.OfType<Marisa.Plugin.MaiMaiDx.MaiMaiDx>().FirstOrDefault();
        return plugin?.SongDb.SongList ?? [];
    }

    private static YearSummaryScoreOption ToScoreOption(SongScore score, MaiMaiSong? song)
    {
        var maxDx = song != null && score.LevelIdx >= 0 && score.LevelIdx < song.Charts.Count
            ? song.Charts[score.LevelIdx].Notes.Sum() * 3L
            : score.MaxDx;
        var constant = score.Constant > 0
            ? score.Constant
            : song != null && score.LevelIdx >= 0 && score.LevelIdx < song.Constants.Count
                ? song.Constants[score.LevelIdx]
                : 0;
        var level = !string.IsNullOrWhiteSpace(score.Level)
            ? score.Level
            : song != null && score.LevelIdx >= 0 && score.LevelIdx < song.Levels.Count
                ? song.Levels[score.LevelIdx]
                : "";
        return new YearSummaryScoreOption
        {
            SongId = score.Id,
            Title = !string.IsNullOrWhiteSpace(score.Title) ? score.Title : song?.Title ?? "",
            Type = string.IsNullOrWhiteSpace(score.Type) ? song?.Type ?? "DX" : score.Type,
            LevelIndex = score.LevelIdx,
            Level = level,
            Constant = constant,
            Achievement = score.Achievement,
            Rank = SongScore.CalcRank(score.Achievement),
            Rating = SongScore.Ra(score.Achievement, constant),
            DxScore = score.DxScore,
            MaxDx = maxDx,
            Fc = score.Fc ?? "",
            Fs = score.Fs ?? ""
        };
    }

    private static async Task<byte[]?> GetOrFetchBytesAsync(string key, string url)
    {
        if (AssetCache.TryGetValue(key, out var cached)) return cached;

        try
        {
            var resp = await url
                .WithHeader("User-Agent", "MarisaBot/1.0")
                .WithTimeout(12)
                .AllowAnyHttpStatus()
                .GetAsync();
            if (resp.StatusCode is < 200 or >= 300) return null;

            var bytes = await resp.GetBytesAsync();
            if (bytes.Length == 0 || bytes.Length > 8 * 1024 * 1024) return null;

            if (AssetCache.Count >= MaxCachedAssets) AssetCache.Clear();
            AssetCache[key] = bytes;
            return bytes;
        }
        catch
        {
            return null;
        }
    }
}
