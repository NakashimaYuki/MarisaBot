using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Flurl.Http;
using Marisa.BotDriver.Plugin;
using Marisa.Plugin.Shared.MaiMaiDx;
using Marisa.Plugin.Shared.MaiMaiDx.DataFetcher;
using Marisa.Plugin.Shared.Util;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using WebContextStore = Marisa.Plugin.Shared.Util.WebContext;

namespace Marisa.StartUp.Controllers;

[ApiController]
[Route("Api/MaiMaiYearSummary/[action]")]
public partial class MaiMaiYearSummaryController : ControllerBase
{
    public const string SessionCookieName = "marisa_ys_session";
    public const string SessionHeaderName = "X-YearSummary-Token";
    public static readonly TimeSpan ExportImageTtl = TimeSpan.FromMinutes(15);
    public const int MaxExportedImages = 60;
    public const int MaxConcurrentRenders = 2;
    public const int MaxRendersPerMinutePerSession = 6;

    private static readonly ConcurrentDictionary<string, byte[]> AssetCache = new(StringComparer.Ordinal);
    private const int MaxCachedAssets = 256;

    private static readonly SemaphoreSlim RenderConcurrencyGate = new(MaxConcurrentRenders, MaxConcurrentRenders);
    private static readonly TimeSpan RenderGateWaitTimeout = TimeSpan.FromSeconds(5);
    private static readonly ConcurrentDictionary<string, Queue<DateTimeOffset>> SessionRenderHistory = new(StringComparer.Ordinal);
    private static readonly ExportedImageLruPool SharedExportPool = new(MaxExportedImages, ExportImageTtl);

    private readonly IEnumerable<MarisaPluginBase> _plugins;
    private readonly YearSummaryStore _store;
    private readonly ExportedImageLruPool _exportPool;
    private readonly Func<Guid, Task<byte[]>> _renderPngAsync;
    private readonly Func<DateTimeOffset> _clock;

    public MaiMaiYearSummaryController(IEnumerable<MarisaPluginBase> plugins)
        : this(plugins, YearSummaryStore.Default, SharedExportPool, WebApi.MaiMaiYearSummaryPng, () => DateTimeOffset.UtcNow)
    {
    }

    internal MaiMaiYearSummaryController(
        IEnumerable<MarisaPluginBase> plugins,
        YearSummaryStore store,
        ExportedImageLruPool exportPool,
        Func<Guid, Task<byte[]>> renderPngAsync,
        Func<DateTimeOffset>? clock = null)
    {
        _plugins = plugins;
        _store = store;
        _exportPool = exportPool;
        _renderPngAsync = renderPngAsync;
        _clock = clock ?? (() => DateTimeOffset.UtcNow);
    }

    public static MaiMaiYearSummaryController CreateForTest(
        YearSummaryStore store,
        Func<Guid, Task<byte[]>>? renderPngAsync = null,
        ExportedImageLruPool? exportPool = null,
        Func<DateTimeOffset>? clock = null)
    {
        return new MaiMaiYearSummaryController(
            [],
            store,
            exportPool ?? new ExportedImageLruPool(MaxExportedImages, ExportImageTtl, clock),
            renderPngAsync ?? WebApi.MaiMaiYearSummaryPng,
            clock);
    }

    [GeneratedRegex(@"^[a-zA-Z0-9._-]{1,120}$")]
    private static partial Regex SafeCoverNameRegex();

    [GeneratedRegex(@"^[a-zA-Z0-9_-]{16,64}$")]
    private static partial Regex SafeExportIdRegex();

    public sealed class ExchangeSessionRequest
    {
        public string? Token { get; set; }
    }

    [HttpPost]
    public IActionResult ExchangeSession([FromBody] ExchangeSessionRequest? request, [FromQuery] string? token = null)
    {
        var resolvedToken = ResolveSessionToken(request?.Token ?? token);
        if (string.IsNullOrWhiteSpace(resolvedToken) ||
            !_store.TryGetSession(resolvedToken, out var session) ||
            session == null)
        {
            ClearSessionCookie();
            return Unauthorized(new { message = "编辑链接已过期或不存在，请在 QQ 重新发送「mai 版本总结 编辑」获取新链接" });
        }

        SetSessionCookie(session.Token);
        if (Response != null)
        {
            Response.Headers.CacheControl = "no-store";
        }

        return Ok(new
        {
            authenticated = true,
            hasSavedDraft = session.HasSavedDraft,
            draft = session.Draft,
            playerScores = session.PlayerScores,
            allPlates = session.AllPlates
        });
    }

    [HttpGet]
    public IActionResult Session([FromQuery] string? token = null)
    {
        var resolvedToken = ResolveSessionToken(token);
        if (string.IsNullOrWhiteSpace(resolvedToken) ||
            !_store.TryGetSession(resolvedToken, out var session) ||
            session == null)
        {
            return NotFound(new { message = "编辑链接已过期或不存在，请在 QQ 重新发送「mai 版本总结 编辑」获取新链接" });
        }

        // Upgrade query/header auth into HttpOnly cookie automatically
        if (!string.IsNullOrWhiteSpace(token) || HasHeaderToken())
        {
            SetSessionCookie(session.Token);
        }

        if (Response != null)
        {
            Response.Headers.CacheControl = "no-store";
        }

        return Ok(new YearSummarySessionPayload
        {
            Token = string.Empty,
            HasSavedDraft = session.HasSavedDraft,
            Draft = session.Draft,
            PlayerScores = session.PlayerScores,
            AllPlates = session.AllPlates
        });
    }

    [HttpPost]
    public IActionResult Save([FromQuery] string? token, [FromBody] YearSummaryDraft draft)
    {
        var resolvedToken = ResolveSessionToken(token);
        if (string.IsNullOrWhiteSpace(resolvedToken))
        {
            return Unauthorized(new { message = "缺少有效的编辑会话，请在 QQ 重新发送「mai 版本总结 编辑」获取新链接" });
        }

        var saved = _store.SaveSessionDraft(resolvedToken, draft);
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
    public async Task<IActionResult> RenderPng([FromBody] RenderPngRequest? request)
    {
        var (png, errorResult) = await RenderAuthorizedPngAsync(request);
        if (errorResult != null)
        {
            return errorResult;
        }

        return File(png!, "image/png", "maimai-dx-2026-summary.png");
    }

    [HttpPost]
    public async Task<IActionResult> ExportPng([FromBody] RenderPngRequest? request)
    {
        var (png, errorResult) = await RenderAuthorizedPngAsync(request);
        if (errorResult != null)
        {
            return errorResult;
        }

        var exportId = GenerateExportId();
        _exportPool.Set(exportId, png!);

        var imagePath = $"/Api/MaiMaiYearSummary/ExportedImage/{exportId}.png";
        return Ok(new
        {
            ok = true,
            imageId = exportId,
            imageUrl = imagePath,
            downloadUrl = $"{imagePath}?download=1",
            expiresInSeconds = (int)ExportImageTtl.TotalSeconds
        });
    }

    [HttpGet("/Api/MaiMaiYearSummary/ExportedImage/{id}.png")]
    [HttpGet]
    public IActionResult ExportedImage(string id, [FromQuery] int download = 0)
    {
        if (string.IsNullOrWhiteSpace(id) || !SafeExportIdRegex().IsMatch(id))
        {
            return BadRequest(new { message = "无效的图片标识" });
        }

        if (!_exportPool.TryGet(id, out var png))
        {
            return NotFound(new { message = "导出图片已过期（有效期 15 分钟），请回到编辑页重新生成" });
        }

        if (Response != null)
        {
            Response.Headers.CacheControl = $"private, max-age={(int)ExportImageTtl.TotalSeconds}";
            Response.Headers["X-Content-Type-Options"] = "nosniff";
        }

        return download == 1
            ? File(png, "image/png", "maimai-dx-2026-summary.png")
            : File(png, "image/png");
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
            var plugin = _plugins.OfType<Marisa.Plugin.MaiMaiDx.MaiMaiDx>().FirstOrDefault();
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

    private async Task<(byte[]? Png, IActionResult? ErrorResult)> RenderAuthorizedPngAsync(RenderPngRequest? request)
    {
        var resolvedToken = ResolveSessionToken(request?.Token);
        if (string.IsNullOrWhiteSpace(resolvedToken) ||
            !_store.TryGetSession(resolvedToken, out var session) ||
            session == null)
        {
            return (null, Unauthorized(new
            {
                message = "需要有效的编辑会话才能生成高清 PNG，请在 QQ 重新发送「mai 版本总结 编辑」获取专属链接"
            }));
        }

        if (!TryConsumeSessionRenderQuota(session.Token))
        {
            return (null, StatusCode(StatusCodes.Status429TooManyRequests, new
            {
                message = "渲染请求过于频繁，请稍候片刻再试"
            }));
        }

        var draft = request?.Draft ?? session.Draft;
        if (draft == null)
        {
            return (null, BadRequest(new { message = "缺少总结数据" }));
        }

        var ct = HttpContext?.RequestAborted ?? CancellationToken.None;
        var acquired = false;
        try
        {
            acquired = await RenderConcurrencyGate.WaitAsync(RenderGateWaitTimeout, ct);
            if (!acquired)
            {
                return (null, StatusCode(StatusCodes.Status429TooManyRequests, new
                {
                    message = "当前生成图片人数较多，请稍后再试"
                }));
            }

            var sanitized = _store.SaveSessionDraft(session.Token, draft) ?? YearSummary2026.SanitizeDraft(draft);
            var context = new WebContextStore(new { summary2026 = YearSummary2026.Serialize(sanitized) });
            var png = await _renderPngAsync(context.Id);
            if (png.Length == 0)
            {
                return (null, StatusCode(StatusCodes.Status503ServiceUnavailable, new { message = "图片渲染服务暂不可用" }));
            }

            return (png, null);
        }
        finally
        {
            if (acquired)
            {
                RenderConcurrencyGate.Release();
            }
        }
    }

    private string? ResolveSessionToken(string? explicitToken)
    {
        if (!string.IsNullOrWhiteSpace(explicitToken))
        {
            return explicitToken.Trim();
        }

        if (Request?.Headers.TryGetValue(SessionHeaderName, out var headerValues) == true)
        {
            var headerToken = headerValues.ToString();
            if (!string.IsNullOrWhiteSpace(headerToken))
            {
                return headerToken.Trim();
            }
        }

        if (Request?.Cookies.TryGetValue(SessionCookieName, out var cookieToken) == true &&
            !string.IsNullOrWhiteSpace(cookieToken))
        {
            return cookieToken.Trim();
        }

        return null;
    }

    private bool HasHeaderToken()
    {
        return Request?.Headers.TryGetValue(SessionHeaderName, out var headerValues) == true &&
               !string.IsNullOrWhiteSpace(headerValues.ToString());
    }

    private void SetSessionCookie(string token)
    {
        if (Response == null) return;

        var isHttps = Request?.IsHttps == true ||
                      string.Equals(Request?.Headers["X-Forwarded-Proto"], "https", StringComparison.OrdinalIgnoreCase);

        Response.Cookies.Append(SessionCookieName, token, new CookieOptions
        {
            HttpOnly = true,
            Secure = isHttps,
            SameSite = SameSiteMode.Lax,
            Path = "/",
            MaxAge = TimeSpan.FromHours(24),
            IsEssential = true
        });
    }

    private void ClearSessionCookie()
    {
        Response?.Cookies.Delete(SessionCookieName, new CookieOptions
        {
            HttpOnly = true,
            SameSite = SameSiteMode.Lax,
            Path = "/"
        });
    }

    private bool TryConsumeSessionRenderQuota(string sessionToken)
    {
        var now = _clock();
        var cutoff = now - TimeSpan.FromMinutes(1);
        var history = SessionRenderHistory.GetOrAdd(sessionToken, _ => new Queue<DateTimeOffset>());

        lock (history)
        {
            while (history.Count > 0 && history.Peek() < cutoff)
            {
                history.Dequeue();
            }

            if (history.Count >= MaxRendersPerMinutePerSession)
            {
                return false;
            }

            history.Enqueue(now);
            return true;
        }
    }

    private static string GenerateExportId()
    {
        var bytes = RandomNumberGenerator.GetBytes(24);
        return Convert.ToBase64String(bytes)
            .Replace('+', '-')
            .Replace('/', '_')
            .TrimEnd('=');
    }

    private IReadOnlyList<MaiMaiSong> GetSongList()
    {
        var plugin = _plugins.OfType<Marisa.Plugin.MaiMaiDx.MaiMaiDx>().FirstOrDefault();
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
            Rating = SongScore.Ra(score.Achievement, constant, score.Fc),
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

public sealed class ExportedImageLruPool
{
    private sealed class Entry
    {
        public required string Id { get; init; }
        public required byte[] Bytes { get; init; }
        public required DateTimeOffset ExpiresAt { get; init; }
    }

    private readonly object _sync = new();
    private readonly Dictionary<string, LinkedListNode<Entry>> _map = new(StringComparer.Ordinal);
    private readonly LinkedList<Entry> _lru = new();
    private readonly int _maxEntries;
    private readonly TimeSpan _ttl;
    private readonly Func<DateTimeOffset> _clock;

    public ExportedImageLruPool(
        int maxEntries = MaiMaiYearSummaryController.MaxExportedImages,
        TimeSpan? ttl = null,
        Func<DateTimeOffset>? clock = null)
    {
        if (maxEntries <= 0) throw new ArgumentOutOfRangeException(nameof(maxEntries));
        _maxEntries = maxEntries;
        _ttl = ttl ?? MaiMaiYearSummaryController.ExportImageTtl;
        _clock = clock ?? (() => DateTimeOffset.UtcNow);
    }

    public void Set(string id, byte[] bytes)
    {
        lock (_sync)
        {
            var now = _clock();
            PurgeExpiredLocked(now);

            if (_map.TryGetValue(id, out var existing))
            {
                RemoveNodeLocked(existing);
            }

            while (_map.Count >= _maxEntries && _lru.Last is not null)
            {
                RemoveNodeLocked(_lru.Last);
            }

            var node = new LinkedListNode<Entry>(new Entry
            {
                Id = id,
                Bytes = bytes,
                ExpiresAt = now + _ttl
            });
            _lru.AddFirst(node);
            _map[id] = node;
        }
    }

    public bool TryGet(string id, out byte[] bytes)
    {
        lock (_sync)
        {
            var now = _clock();
            if (!_map.TryGetValue(id, out var node))
            {
                bytes = [];
                return false;
            }

            if (node.Value.ExpiresAt <= now)
            {
                RemoveNodeLocked(node);
                bytes = [];
                return false;
            }

            if (!ReferenceEquals(_lru.First, node))
            {
                _lru.Remove(node);
                _lru.AddFirst(node);
            }

            bytes = node.Value.Bytes;
            return true;
        }
    }

    private void PurgeExpiredLocked(DateTimeOffset now)
    {
        var current = _lru.Last;
        while (current is not null)
        {
            var prev = current.Previous;
            if (current.Value.ExpiresAt <= now)
            {
                RemoveNodeLocked(current);
            }
            current = prev;
        }
    }

    private void RemoveNodeLocked(LinkedListNode<Entry> node)
    {
        _lru.Remove(node);
        _map.Remove(node.Value.Id);
    }
}
