using System.Runtime.Loader;
using Marisa.Configuration;
using NLog;
using PuppeteerSharp;

namespace Marisa.Plugin.Shared.Util;

public static class WebApi
{
    public const int MaxConcurrentRenders = 3;
    public static readonly TimeSpan RenderTimeout = TimeSpan.FromSeconds(25);
    private static readonly int RenderTimeoutMs = (int)RenderTimeout.TotalMilliseconds;

    private static readonly Logger Logger = LogManager.GetCurrentClassLogger();
    private static readonly SemaphoreSlim BrowserLifecycleLock = new(1, 1);
    private static readonly SemaphoreSlim RenderConcurrencyLock = new(MaxConcurrentRenders, MaxConcurrentRenders);
    private static IBrowser? _browserInner;

    private static string PrivateFrontend => ConfigurationManager.Configuration.Web.PrivateBaseUrl;

    private static string PublicFrontend => ConfigurationManager.Configuration.Web.PublicBaseUrl;

    static WebApi()
    {
        AppDomain.CurrentDomain.ProcessExit += (_, _) => CloseBrowserOnShutdown();
        AssemblyLoadContext.Default.Unloading += _ => CloseBrowserOnShutdown();
    }

    public static bool DisableWebApi { get; set; }

    private static ScreenshotOptions ScreenshotOptions => new()
    {
        FullPage = true,
        Type     = ScreenshotType.Jpeg,
        Quality  = 90
    };

    private static bool IsBrowserHealthy(IBrowser? browser)
    {
        if (browser is null) return false;
        try
        {
            return !browser.IsClosed && browser.IsConnected;
        }
        catch
        {
            return false;
        }
    }

    private static async Task<IBrowser> GetOrCreateBrowserAsync()
    {
        var current = _browserInner;
        if (IsBrowserHealthy(current))
        {
            return current!;
        }

        await BrowserLifecycleLock.WaitAsync();
        try
        {
            if (IsBrowserHealthy(_browserInner))
            {
                return _browserInner!;
            }

            if (_browserInner is not null)
            {
                await DisposeBrowserSafelyAsync(_browserInner);
                _browserInner = null;
            }

            var created = await CreateBrowserAsync();
            created.Disconnected += (_, _) =>
            {
                Logger.Warn("Headless browser disconnected unexpectedly; scheduling recreation.");
                _ = ResetBrowserAsync(created);
            };
            _browserInner = created;
            return created;
        }
        finally
        {
            BrowserLifecycleLock.Release();
        }
    }

    private static async Task<IBrowser> CreateBrowserAsync()
    {
        var browserFetcher = new BrowserFetcher();
        var installed = browserFetcher
            .GetInstalledBrowsers()
            .FirstOrDefault(b => b.Browser == SupportedBrowser.Chrome && File.Exists(b.GetExecutablePath()));

        var executablePath = installed?.GetExecutablePath();
        if (string.IsNullOrWhiteSpace(executablePath))
        {
            var downloaded = await browserFetcher.DownloadAsync();
            executablePath = downloaded.GetExecutablePath();
        }

        return await Puppeteer.LaunchAsync(new LaunchOptions
        {
            Headless       = true,
            ExecutablePath = executablePath,
            Args           = ["--no-first-run"]
        });
    }

    private static async Task ResetBrowserAsync(IBrowser? expectedBrowser)
    {
        IBrowser? toDispose = null;
        await BrowserLifecycleLock.WaitAsync();
        try
        {
            if (expectedBrowser is null || ReferenceEquals(_browserInner, expectedBrowser))
            {
                toDispose = _browserInner;
                _browserInner = null;
            }
        }
        finally
        {
            BrowserLifecycleLock.Release();
        }

        if (toDispose is not null)
        {
            await DisposeBrowserSafelyAsync(toDispose);
        }
    }

    private static async Task DisposeBrowserSafelyAsync(IBrowser browser)
    {
        try
        {
            if (!browser.IsClosed)
            {
                await browser.CloseAsync().WaitAsync(TimeSpan.FromSeconds(3));
            }
        }
        catch
        {
            // Best-effort close for crashed/disconnected browser instances.
        }

        try
        {
            await browser.DisposeAsync();
        }
        catch
        {
            // Ignore secondary dispose errors on dead browser processes.
        }
    }

    public static async Task CloseBrowserAsync()
    {
        await ResetBrowserAsync(null);
    }

    private static void CloseBrowserOnShutdown()
    {
        try
        {
            CloseBrowserAsync().GetAwaiter().GetResult();
        }
        catch
        {
            // Shutdown should not be blocked by browser cleanup errors.
        }
    }

    private static bool IsRecoverableBrowserFailure(Exception ex, IBrowser? browser)
    {
        if (!IsBrowserHealthy(browser))
        {
            return true;
        }

        if (ex is TargetClosedException or ProcessException or ObjectDisposedException)
        {
            return true;
        }

        var message = ex.Message ?? "";
        return message.Contains("Target closed", StringComparison.OrdinalIgnoreCase) ||
               message.Contains("Session closed", StringComparison.OrdinalIgnoreCase) ||
               message.Contains("Connection closed", StringComparison.OrdinalIgnoreCase) ||
               message.Contains("Browser has been closed", StringComparison.OrdinalIgnoreCase) ||
               message.Contains("Protocol error", StringComparison.OrdinalIgnoreCase);
    }

    private static async Task<T> ExecuteRenderWithRecoveryAsync<T>(Func<IBrowser, Task<T>> renderAction)
    {
        await RenderConcurrencyLock.WaitAsync();
        try
        {
            for (var attempt = 0; attempt < 2; attempt++)
            {
                IBrowser? browser = null;
                try
                {
                    browser = await GetOrCreateBrowserAsync();
                    return await renderAction(browser).WaitAsync(RenderTimeout);
                }
                catch (Exception ex) when (attempt == 0 && IsRecoverableBrowserFailure(ex, browser))
                {
                    Logger.Warn(ex, "Headless browser failed or disconnected during render; recreating browser and retrying once.");
                    await ResetBrowserAsync(browser);
                }
                catch (TimeoutException ex)
                {
                    if (!IsBrowserHealthy(browser))
                    {
                        await ResetBrowserAsync(browser);
                    }
                    throw new TimeoutException($"Screenshot render timed out after {RenderTimeout.TotalSeconds:0}s.", ex);
                }
            }

            throw new InvalidOperationException("Render retry loop terminated unexpectedly.");
        }
        finally
        {
            RenderConcurrencyLock.Release();
        }
    }

    private const int DefaultFallbackViewportWidth = 1280;
    private const int MinIntrinsicViewportWidth = 100;
    private const int MaxIntrinsicViewportWidth = 4096;

    private const string IntrinsicFitStyleCss =
        "html, body, #app { width: fit-content !important; height: fit-content !important; margin: 0 !important; }";

    private const string IntrinsicFitBootstrapScript = """
        (() => {
            const apply = () => {
                if (document.getElementById('__marisa_render_fit')) return;
                const style = document.createElement('style');
                style.id = '__marisa_render_fit';
                style.textContent = 'html, body, #app { width: fit-content !important; height: fit-content !important; margin: 0 !important; }';
                (document.head || document.documentElement).appendChild(style);
            };
            if (document.documentElement) apply();
            document.addEventListener('DOMContentLoaded', apply, { once: true });
        })();
        """;

    private const string MeasureIntrinsicWidthScript = """
        () => new Promise(resolve => requestAnimationFrame(() => requestAnimationFrame(() => {
            const app = document.getElementById('app');
            let maxW = Math.max(
                document.body ? (document.body.getBoundingClientRect().width || 0) : 0,
                document.body ? (document.body.scrollWidth || 0) : 0,
                document.documentElement ? (document.documentElement.scrollWidth || 0) : 0,
                app ? (app.getBoundingClientRect().width || 0) : 0,
                app ? (app.scrollWidth || 0) : 0
            );
            if (app) {
                for (const child of Array.from(app.children)) {
                    const rect = child.getBoundingClientRect();
                    maxW = Math.max(maxW, rect.width || 0, child.scrollWidth || 0);
                }
            }
            const width = Math.ceil(maxW);
            resolve(Number.isFinite(width) ? width : 0);
        })))
        """;

    /// <summary>
    ///     Resolves a safe Puppeteer viewport width from measured intrinsic DOM width so headless
    ///     <see cref="RenderUrl" /> never clips a card to a 1px vertical strip when <c>index.html</c>
    ///     uses a mobile-friendly viewport without <c>body.w-fit</c>.
    /// </summary>
    public static int ResolveRenderViewportWidth(int measuredWidth, int fallbackWidth = DefaultFallbackViewportWidth)
    {
        var safeFallback = Math.Clamp(fallbackWidth, MinIntrinsicViewportWidth, MaxIntrinsicViewportWidth);
        if (measuredWidth < MinIntrinsicViewportWidth)
        {
            return safeFallback;
        }

        return Math.Clamp(measuredWidth, MinIntrinsicViewportWidth, MaxIntrinsicViewportWidth);
    }

    private static async Task WaitForFontsReadyAsync(IPage page)
    {
        try
        {
            await page.EvaluateExpressionAsync(
                "document.fonts ? Promise.race([document.fonts.ready, new Promise(r => setTimeout(r, 4000))]) : Promise.resolve()");
        }
        catch (Exception ex)
        {
            Logger.Debug(ex, "Ignoring font readiness wait failure before screenshot.");
        }
    }

    public static async Task<string> RenderUrl(string url)
    {
        if (DisableWebApi)
        {
            return "";
        }

        var privateUrl = CombineUrl(PrivateFrontend, url);

        try
        {
            return await ExecuteRenderWithRecoveryAsync(async browser =>
            {
                await using var page = await browser.NewPageAsync();

                await page.SetViewportAsync(new ViewPortOptions
                {
                    Width = 1, Height = 1
                });

                await page.EvaluateExpressionOnNewDocumentAsync(IntrinsicFitBootstrapScript);

                await page.GoToAsync(privateUrl, new NavigationOptions
                {
                    WaitUntil = [WaitUntilNavigation.Networkidle0, WaitUntilNavigation.Networkidle2, WaitUntilNavigation.Load, WaitUntilNavigation.DOMContentLoaded],
                    Timeout = RenderTimeoutMs
                });

                await page.AddStyleTagAsync(new AddTagOptions { Content = IntrinsicFitStyleCss });
                await WaitForFontsReadyAsync(page);

                var measuredWidth = await page.EvaluateFunctionAsync<int>(MeasureIntrinsicWidthScript);
                var targetWidth = ResolveRenderViewportWidth(measuredWidth);

                await page.SetViewportAsync(new ViewPortOptions
                {
                    Width = targetWidth,
                    Height = 1
                });
                await page.EvaluateFunctionAsync("() => new Promise(r => requestAnimationFrame(() => requestAnimationFrame(r)))");

                return await page.ScreenshotBase64Async(ScreenshotOptions);
            });
        }
        catch (Exception e)
        {
            var publicUrl  = CombineUrl(PublicFrontend, url);
            Logger.Warn(e, "Failed to render screenshot for {0}; public URL fallback is {1}", privateUrl, publicUrl);
            throw new WebRenderFailedException(privateUrl, publicUrl, e);
        }
    }

    public static async Task<byte[]> RenderUrlPng(string url, int viewportWidth = 1080, double deviceScaleFactor = 2)
    {
        if (DisableWebApi)
        {
            return [];
        }

        var privateUrl = CombineUrl(PrivateFrontend, url);

        try
        {
            return await ExecuteRenderWithRecoveryAsync(async browser =>
            {
                await using var page = await browser.NewPageAsync();

                await page.SetViewportAsync(new ViewPortOptions
                {
                    Width = viewportWidth,
                    Height = 1,
                    DeviceScaleFactor = deviceScaleFactor
                });

                await page.GoToAsync(privateUrl, new NavigationOptions
                {
                    WaitUntil = [WaitUntilNavigation.Networkidle0, WaitUntilNavigation.Networkidle2, WaitUntilNavigation.Load, WaitUntilNavigation.DOMContentLoaded],
                    Timeout = RenderTimeoutMs
                });

                await WaitForFontsReadyAsync(page);

                return await page.ScreenshotDataAsync(new ScreenshotOptions
                {
                    FullPage = true,
                    Type = ScreenshotType.Png
                });
            });
        }
        catch (Exception e)
        {
            var publicUrl = CombineUrl(PublicFrontend, url);
            Logger.Warn(e, "Failed to render PNG screenshot for {0}; public URL fallback is {1}", privateUrl, publicUrl);
            throw new WebRenderFailedException(privateUrl, publicUrl, e);
        }
    }

    public static async Task<string> RenderUrlJpegBase64(string url, int viewportWidth = 1080, double deviceScaleFactor = 2, int quality = 92)
    {
        if (DisableWebApi)
        {
            return "";
        }

        var privateUrl = CombineUrl(PrivateFrontend, url);

        try
        {
            return await ExecuteRenderWithRecoveryAsync(async browser =>
            {
                await using var page = await browser.NewPageAsync();

                await page.SetViewportAsync(new ViewPortOptions
                {
                    Width = viewportWidth,
                    Height = 1,
                    DeviceScaleFactor = deviceScaleFactor
                });

                await page.GoToAsync(privateUrl, new NavigationOptions
                {
                    WaitUntil = [WaitUntilNavigation.Networkidle0, WaitUntilNavigation.Networkidle2, WaitUntilNavigation.Load, WaitUntilNavigation.DOMContentLoaded],
                    Timeout = RenderTimeoutMs
                });

                await WaitForFontsReadyAsync(page);

                return await page.ScreenshotBase64Async(new ScreenshotOptions
                {
                    FullPage = true,
                    Type = ScreenshotType.Jpeg,
                    Quality = quality
                });
            });
        }
        catch (Exception e)
        {
            var publicUrl = CombineUrl(PublicFrontend, url);
            Logger.Warn(e, "Failed to render JPEG screenshot for {0}; public URL fallback is {1}", privateUrl, publicUrl);
            throw new WebRenderFailedException(privateUrl, publicUrl, e);
        }
    }

    public static async Task<string> RenderHtmlPngBase64(string html, int width, double scale = 2.0)
    {
        if (DisableWebApi)
        {
            return "";
        }

        if (string.IsNullOrWhiteSpace(html))
        {
            throw new ArgumentException("HTML content cannot be empty.", nameof(html));
        }

        var safeWidth = Math.Clamp(width, 320, 2400);
        var safeScale = Math.Clamp(scale, 1.0, 3.0);

        return await ExecuteRenderWithRecoveryAsync(async browser =>
        {
            await using var page = await browser.NewPageAsync();

            await page.SetViewportAsync(new ViewPortOptions
            {
                Width = safeWidth,
                Height = 200,
                DeviceScaleFactor = safeScale
            });

            await page.SetContentAsync(html, new NavigationOptions
            {
                WaitUntil = [WaitUntilNavigation.Load],
                Timeout = RenderTimeoutMs
            });

            await WaitForFontsReadyAsync(page);

            var cardElement = await page.QuerySelectorAsync("#guide-card");
            if (cardElement is not null)
            {
                return await cardElement.ScreenshotBase64Async(new ElementScreenshotOptions
                {
                    Type = ScreenshotType.Png
                });
            }

            return await page.ScreenshotBase64Async(new ScreenshotOptions
            {
                FullPage = true,
                Type = ScreenshotType.Png
            });
        });
    }

    private static string CombineUrl(string baseUrl, string relativeUrl)
    {
        if (Uri.TryCreate(relativeUrl, UriKind.Absolute, out var absoluteUri))
        {
            return absoluteUri.ToString();
        }

        if (relativeUrl.StartsWith('/'))
        {
            return $"{baseUrl}{relativeUrl}";
        }

        return $"{baseUrl}/{relativeUrl}";
    }

    public static Task<string> HelpCustom(Guid contextId) =>
        RenderUrl("/help?id=" + contextId);

    public static async Task<string> MaiMaiBest(Guid guid)
    {
        return await RenderUrl("/maimai/best?id=" + guid);
    }

    public static Task<string> MaiMaiSessionReport(Guid contextId) =>
        RenderUrlJpegBase64("/maimai/session-report?id=" + contextId, 960, 1.5, 92);

    public static Task<string> MaiMaiB50Themes(Guid contextId) =>
        RenderUrlJpegBase64("/maimai/b50-themes?id=" + contextId, 1200, 1.5, 92);

    public static Task<string> MaiMaiGroupRank(Guid contextId) =>
        RenderUrlJpegBase64("/maimai/group-rank?id=" + contextId, 960, 1.5, 92);

    public static async Task<string> MaiMaiRank(Guid guid)
    {
        return await RenderUrl("/maimai/rank?id=" + guid);
    }

    public static async Task<string> OsuScore(string name, int modeInt, int? bpRank, bool recent, bool fail)
    {
        return await RenderUrl("/osu/score?" + "name=" + name + "&mode=" + modeInt + "&bpRank=" + (bpRank ?? 1) +
                               (recent ? "&recent=" + recent : "") +
                               (fail ? "&fail=" + fail : ""));
    }

    public static async Task<string> OsuRecommend(Guid contextId)
    {
        return await RenderUrl("/osu/recommend?id=" + contextId);
    }

    public static async Task<string> OsuPreview(long beatmapId)
    {
        return await RenderUrl("/osu/preview?id=" + beatmapId);
    }

    public static async Task<string> MaiMaiRecommend(Guid contextId)
    {
        return await RenderUrl("/maimai/recommend?id=" + contextId);
    }

    public static async Task<string> MaiMaiKadai(Guid contextId)
    {
        return await RenderUrl("/maimai/kadai?id=" + contextId);
    }

    public static async Task<string> MaiMaiSummary(Guid contextId)
    {
        return await RenderUrl("/maimai/summary?id=" + contextId);
    }

    public static Task<string> MaiMaiYearSummary(Guid contextId) =>
        RenderUrlJpegBase64("/maimai/year-summary-render?id=" + contextId, 1080, 2, 92);

    public static Task<byte[]> MaiMaiYearSummaryPng(Guid contextId) =>
        RenderUrlPng("/maimai/year-summary-render?id=" + contextId, 1080, 2);

    public static async Task<string> MaiMaiSong(Guid contextId)
    {
        return await RenderUrl("/maimai/song?id=" + contextId);
    }

    public static async Task<string> MaiMaiSongScore(Guid contextId)
    {
        return await RenderUrl("/maimai/song-score?id=" + contextId);
    }

    public static async Task<string> MaiMaiVersus(Guid contextId)
    {
        return await RenderUrl("/maimai/versus?id=" + contextId);
    }

    public static async Task<string> MaiMaiVersusBatch(Guid contextId)
    {
        return await RenderUrl("/maimai/versus-batch?id=" + contextId);
    }

    public static async Task<string> MaiMaiVersusMulti(Guid contextId)
    {
        return await RenderUrl("/maimai/versus-multi?id=" + contextId);
    }

    public static async Task<string> MaiMaiVersusMultiBatch(Guid contextId)
    {
        return await RenderUrl("/maimai/versus-multi-batch?id=" + contextId);
    }

    public static async Task<string> MaiMaiSongTitles(Guid contextId)
    {
        return await RenderUrl("/maimai/song-titles?id=" + contextId);
    }

    public static async Task<string> MaiMaiDifficultyCurve(long songId, int? levelIdx)
    {
        return await RenderUrl("/maimai/difficulty-curve?id=" + songId + (levelIdx == null ? "" : "&idx=" + levelIdx));
    }

    public static async Task<string> MaiMaiDifficultyCurveRank(string kind, string value)
    {
        return await RenderUrl($"/maimai/curve-rank?{kind}={Uri.EscapeDataString(value)}");
    }

    public static async Task<string> MaiMaiValueAnalysis(Guid contextId)
    {
        return await RenderUrl("/maimai/value-analysis?id=" + contextId);
    }

    public static async Task<string> MaiMaiDanCourse(string version, string dani)
    {
        return await RenderUrl("/maimai/dan-course?ver=" + version + "&dani=" + Uri.EscapeDataString(dani));
    }

    public static async Task<string> OngekiSong(int id)
    {
        return await RenderUrl($"/ongeki/song/{id}");
    }

    public static async Task<string> ChunithmSong(Guid id)
    {
        return await RenderUrl("/chunithm/song?id=" + id);
    }

    public static Task<string> ChunithmSongScore(Guid id) => RenderUrl("/chunithm/song-score?id=" + id);

    public static Task<string> ChunithmVersus(Guid id) => RenderUrl("/chunithm/versus?id=" + id);

    public static Task<string> ChunithmVersusBatch(Guid id) => RenderUrl("/chunithm/versus-batch?id=" + id);

    public static Task<string> ChunithmVersusMulti(Guid id) => RenderUrl("/chunithm/versus-multi?id=" + id);

    public static Task<string> ChunithmVersusMultiBatch(Guid id) => RenderUrl("/chunithm/versus-multi-batch?id=" + id);

    public static async Task<string> ChunithmSummary(Guid contextId, string sort = "")
    {
        var url = $"/chunithm/summary?id={contextId}";
        if (!string.IsNullOrWhiteSpace(sort)) url += "&sort=" + sort;
        return await RenderUrl(url);
    }

    public static async Task<string> ChunithmOverPowerAll(Guid contextId)
    {
        return await RenderUrl("/chunithm/overpower?id=" + contextId);
    }

    public static async Task<string> ChunithmOpBase(Guid contextId)
    {
        return await RenderUrl("/chunithm/op-base?id=" + contextId);
    }

    public static async Task<string> ChunithmOpGenre(Guid contextId)
    {
        return await RenderUrl("/chunithm/op-genre?id=" + contextId);
    }

    public static async Task<string> ChunithmOpLevel(Guid contextId)
    {
        return await RenderUrl("/chunithm/op-level?id=" + contextId);
    }

    public static async Task<string> ChunithmOpVersion(Guid contextId)
    {
        return await RenderUrl("/chunithm/op-version?id=" + contextId);
    }

    public static Task<string> ChunithmOpHowTo(Guid contextId) =>
        RenderUrlJpegBase64("/chunithm/op-howto?id=" + contextId, 960, 1.5, 92);

    public static async Task<string> ChunithmPreview(Guid contextId)
    {
        return await RenderUrl("/chunithm/preview?id=" + contextId);
    }

    public static async Task<string> Friberg(Guid contextId)
    {
        return await RenderUrl("/game/friberg?id=" + contextId);
    }

    public static async Task<string> ChunithmBest(Guid contextId, bool b50)
    {
        if (b50)
        {
            return await RenderUrl($"/chunithm/best?id={contextId}&b50=1");
        }
        return await RenderUrl($"/chunithm/best?id={contextId}");
    }
}
