using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Marisa.Plugin.Shared.MaiMaiDx;
using Marisa.Plugin.Shared.Util;
using Marisa.StartUp.Controllers;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using NUnit.Framework;
using WebContextController = Marisa.StartUp.Controllers.WebContext;
using WebContextStore = Marisa.Plugin.Shared.Util.WebContext;

namespace Marisa.Plugin.Test;

public class P0WebAndRenderTest
{
    [Test]
    public void WebContextController_RejectsGuidEmpty_AndNeverLeaksOtherEntries()
    {
        var pool = new WebContextLruPool();
        var secretId = Guid.NewGuid();
        pool.Set(secretId, "b50", "{\"nickname\":\"secret-user\"}");

        var controller = WebContextController.CreateWithPool(pool);

        var emptyResult = controller.Get(Guid.Empty, "b50");
        var missingNameResult = controller.Get(Guid.Empty, null);

        Assert.That(emptyResult, Is.InstanceOf<BadRequestObjectResult>());
        Assert.That(missingNameResult, Is.InstanceOf<BadRequestObjectResult>());
    }

    [Test]
    public void WebContextController_ServesFromStore_CachesInMemory_AndExpiresAfterTtl()
    {
        var now = new DateTimeOffset(2026, 12, 17, 12, 0, 0, TimeSpan.Zero);
        var pool = new WebContextLruPool(maxEntries: 200, ttl: TimeSpan.FromMinutes(15), clock: () => now);
        var controller = WebContextController.CreateWithPool(pool);

        var ctx = new WebContextStore(new { summary = "hello-p0" });

        // First read pulls from WebContextStore and caches in memory pool
        var first = controller.Get(ctx.Id, "summary") as ContentResult;
        Assert.That(first, Is.Not.Null);
        Assert.That(first!.Content, Is.EqualTo("hello-p0"));

        // Second read within TTL hits in-memory LRU pool (even though WebContextStore removed it)
        now = now.AddMinutes(14);
        var second = controller.Get(ctx.Id, "summary") as ContentResult;
        Assert.That(second, Is.Not.Null);
        Assert.That(second!.Content, Is.EqualTo("hello-p0"));

        // After 15 minutes TTL, entry expires and returns 404
        now = now.AddMinutes(2);
        var expired = controller.Get(ctx.Id, "summary");
        Assert.That(expired, Is.InstanceOf<NotFoundObjectResult>());
    }

    [Test]
    public void WebContextLruPool_EnforcesCapacityAndEvictsLeastRecentlyUsed()
    {
        var now = DateTimeOffset.UtcNow;
        var pool = new WebContextLruPool(maxEntries: 3, ttl: TimeSpan.FromMinutes(15), clock: () => now);

        var id1 = Guid.NewGuid();
        var id2 = Guid.NewGuid();
        var id3 = Guid.NewGuid();
        var id4 = Guid.NewGuid();

        pool.Set(id1, "k", "v1");
        pool.Set(id2, "k", "v2");
        pool.Set(id3, "k", "v3");

        // Touch id1 so id2 becomes least-recently-used
        Assert.That(pool.TryGet(id1, "k", out var v1), Is.True);
        Assert.That(v1, Is.EqualTo("v1"));

        // Adding id4 should evict id2
        pool.Set(id4, "k", "v4");

        Assert.That(pool.Count, Is.EqualTo(3));
        Assert.That(pool.TryGet(id2, "k", out _), Is.False);
        Assert.That(pool.TryGet(id1, "k", out _), Is.True);
        Assert.That(pool.TryGet(id3, "k", out _), Is.True);
        Assert.That(pool.TryGet(id4, "k", out _), Is.True);
    }

    [Test]
    public void WebContextLruPool_IsThreadSafeUnderConcurrentAccess()
    {
        var pool = new WebContextLruPool(maxEntries: 200, ttl: TimeSpan.FromMinutes(15));
        var ids = Enumerable.Range(0, 300).Select(_ => Guid.NewGuid()).ToArray();

        Parallel.For(0, ids.Length, i =>
        {
            pool.Set(ids[i], "item", $"payload-{i}");
            pool.TryGet(ids[i], "item", out _);
        });

        Assert.That(pool.Count, Is.LessThanOrEqualTo(200));
    }

    [Test]
    public async Task RenderPng_WithoutToken_Returns401Unauthorized()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "marisa-p0-ctrl-" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new YearSummaryStore(tempDir);
            var renderCalled = false;
            var controller = MaiMaiYearSummaryController.CreateForTest(
                store,
                renderPngAsync: _ =>
                {
                    renderCalled = true;
                    return Task.FromResult(new byte[] { 1, 2, 3, 4 });
                });
            controller.ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() };

            var result = await controller.RenderPng(new MaiMaiYearSummaryController.RenderPngRequest
            {
                Token = null,
                Draft = new YearSummaryDraft()
            });

            Assert.That(result, Is.InstanceOf<UnauthorizedObjectResult>());
            Assert.That(renderCalled, Is.False);

            var invalidTokenResult = await controller.RenderPng(new MaiMaiYearSummaryController.RenderPngRequest
            {
                Token = "non-existent-token",
                Draft = new YearSummaryDraft()
            });
            Assert.That(invalidTokenResult, Is.InstanceOf<UnauthorizedObjectResult>());
            Assert.That(renderCalled, Is.False);
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
        }
    }

    [Test]
    public async Task ExchangeSession_IssuesHttpOnlyCookie_AndExportPngProduces15MinImageLink()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "marisa-p0-cookie-" + Guid.NewGuid().ToString("N"));
        try
        {
            var now = new DateTimeOffset(2026, 12, 17, 12, 0, 0, TimeSpan.Zero);
            var store = new YearSummaryStore(tempDir);
            var exportPool = new ExportedImageLruPool(maxEntries: 10, ttl: TimeSpan.FromMinutes(15), clock: () => now);
            var fakePng = new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A };

            var draft = YearSummary2026.CreateInitialDraft(
                new YearSummaryPlayerProfile { Nickname = "测试用户", Source = "lxns", CurrentRating = 16000 },
                new YearSummaryTimeline(),
                null);
            var session = store.CreateSession(20000001, draft, [], [], false, TimeSpan.FromHours(1));

            var controller = MaiMaiYearSummaryController.CreateForTest(
                store,
                renderPngAsync: _ => Task.FromResult(fakePng),
                exportPool: exportPool,
                clock: () => now);

            var httpContext = new DefaultHttpContext();
            httpContext.Request.Scheme = "https";
            controller.ControllerContext = new ControllerContext { HttpContext = httpContext };

            // 1. Exchange ?token= for HttpOnly Cookie
            var exchangeResult = controller.ExchangeSession(
                new MaiMaiYearSummaryController.ExchangeSessionRequest { Token = session.Token });
            Assert.That(exchangeResult, Is.InstanceOf<OkObjectResult>());

            var setCookieHeader = httpContext.Response.Headers.SetCookie.ToString();
            Assert.That(setCookieHeader, Does.Contain($"{MaiMaiYearSummaryController.SessionCookieName}={session.Token}"));
            Assert.That(setCookieHeader, Does.Contain("httponly").IgnoreCase);

            // 2. Subsequent requests authenticate purely via Cookie (no query/body token)
            var cookieHttpContext = new DefaultHttpContext();
            cookieHttpContext.Request.Headers.Cookie = $"{MaiMaiYearSummaryController.SessionCookieName}={session.Token}";
            controller.ControllerContext = new ControllerContext { HttpContext = cookieHttpContext };

            var exportResult = await controller.ExportPng(new MaiMaiYearSummaryController.RenderPngRequest
            {
                Token = null,
                Draft = draft
            }) as OkObjectResult;

            Assert.That(exportResult, Is.Not.Null);
            var payload = exportResult!.Value!;
            var imageId = payload.GetType().GetProperty("imageId")?.GetValue(payload) as string;
            var imageUrl = payload.GetType().GetProperty("imageUrl")?.GetValue(payload) as string;
            Assert.That(imageId, Is.Not.Null.And.Not.Empty);
            Assert.That(imageUrl, Does.StartWith("/Api/MaiMaiYearSummary/ExportedImage/").And.EndsWith(".png"));

            // 3. Direct image link returns PNG within 15 minutes
            var imageResult = controller.ExportedImage(imageId!) as FileContentResult;
            Assert.That(imageResult, Is.Not.Null);
            Assert.That(imageResult!.ContentType, Is.EqualTo("image/png"));
            Assert.That(imageResult.FileContents, Is.EqualTo(fakePng));

            // 4. Direct image link expires after 15 minutes
            now = now.AddMinutes(16);
            var expiredImageResult = controller.ExportedImage(imageId!);
            Assert.That(expiredImageResult, Is.InstanceOf<NotFoundObjectResult>());
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
        }
    }

    [Test]
    public void GoController_ExpiredShortLink_ReturnsMobileFriendly404Html()
    {
        var controller = new GoController
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() }
        };

        var result = controller.Index("<script>alert(1)</script>") as ContentResult;

        Assert.That(result, Is.Not.Null);
        Assert.That(result!.StatusCode, Is.EqualTo(StatusCodes.Status404NotFound));
        Assert.That(result.ContentType, Is.EqualTo("text/html; charset=utf-8"));
        Assert.That(result.Content, Does.Contain("viewport"));
        Assert.That(result.Content, Does.Contain("链接已过期"));
        Assert.That(result.Content, Does.Not.Contain("<script>"));
    }

    [Test]
    public async Task RenderPng_RateLimitsExcessiveCallsPerSessionWith429()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "marisa-p0-rl-" + Guid.NewGuid().ToString("N"));
        try
        {
            var now = new DateTimeOffset(2026, 12, 17, 13, 0, 0, TimeSpan.Zero);
            var store = new YearSummaryStore(tempDir);
            var fakePng = new byte[] { 0x89, 0x50, 0x4E, 0x47 };
            var draft = YearSummary2026.CreateInitialDraft(
                new YearSummaryPlayerProfile { Nickname = "限流测试", Source = "lxns", CurrentRating = 15000 },
                new YearSummaryTimeline(),
                null);
            var session = store.CreateSession(20000099, draft, [], [], false, TimeSpan.FromHours(1));

            var controller = MaiMaiYearSummaryController.CreateForTest(
                store,
                renderPngAsync: _ => Task.FromResult(fakePng),
                clock: () => now);
            controller.ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() };

            for (var i = 0; i < MaiMaiYearSummaryController.MaxRendersPerMinutePerSession; i++)
            {
                var ok = await controller.RenderPng(new MaiMaiYearSummaryController.RenderPngRequest
                {
                    Token = session.Token,
                    Draft = draft
                });
                Assert.That(ok, Is.InstanceOf<FileContentResult>());
            }

            var throttled = await controller.RenderPng(new MaiMaiYearSummaryController.RenderPngRequest
            {
                Token = session.Token,
                Draft = draft
            }) as ObjectResult;

            Assert.That(throttled, Is.Not.Null);
            Assert.That(throttled!.StatusCode, Is.EqualTo(StatusCodes.Status429TooManyRequests));
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
        }
    }

    [Test]
    public void WebApi_ExposesExpectedConcurrencyAndTimeoutGuards()
    {
        Assert.That(WebApi.MaxConcurrentRenders, Is.EqualTo(3));
        Assert.That(WebApi.RenderTimeout, Is.EqualTo(TimeSpan.FromSeconds(25)));
    }
}
