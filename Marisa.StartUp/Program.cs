
using System.Diagnostics;
using System.IO.Compression;
using System.Net;
using System.Net.WebSockets;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using Marisa.Backend.OneBot;
using Marisa.Configuration;
using Marisa.Database;
using Marisa.Plugin;
using Marisa.Plugin.Shared.Util;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.ResponseCompression;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using NLog.Targets;
using NLog.Web;

namespace Marisa.StartUp;

public static class Program
{
    private const string DefaultDataRoot = @"E:\MarisaBot-data";
    private const string ShutdownTokenHeader = "X-Marisa-Shutdown-Token";
    private const string ShutdownTokenFileName = ".shutdown-token";

    private static readonly FieldInfo? OneBotSocketField =
        typeof(OneBotBackend).GetField("_socket", BindingFlags.Instance | BindingFlags.NonPublic);

    private static async Task Main(string[] args)
    {
        Console.InputEncoding = Encoding.UTF8;
        Console.OutputEncoding = Encoding.UTF8;

        var startedAtUtc = DateTimeOffset.UtcNow;
        var baseDir = AppContext.BaseDirectory;
        var activeSlot = DetectActiveSlot(baseDir);
        var (dataRoot, dataRootMode) = ResolveDataRoot();

        // asp dotnet
        var builder = WebApplication.CreateBuilder(args);
        builder.Host.ConfigureHostOptions(options =>
        {
            options.ShutdownTimeout = TimeSpan.FromSeconds(5);
        });
        builder.Services.AddResponseCompression(options =>
        {
            options.EnableForHttps = true;
            options.Providers.Add<BrotliCompressionProvider>();
            options.Providers.Add<GzipCompressionProvider>();
            options.MimeTypes = ResponseCompressionDefaults.MimeTypes.Concat(
                ["application/javascript", "text/javascript", "application/json", "image/svg+xml"]);
        });
        builder.Services.Configure<BrotliCompressionProviderOptions>(o => o.Level = CompressionLevel.Fastest);
        builder.Services.Configure<GzipCompressionProviderOptions>(o => o.Level = CompressionLevel.Fastest);
        builder.Services.AddControllers();
        builder.Services.AddEndpointsApiExplorer();
        builder.Services.AddSwaggerGen();
        builder.Services.ConfigLogger();
        ConfigureExternalLogDirectory(dataRoot);

        var config = ConfigurationManager.Configuration;
        var diskHygieneOptions = DiskHygieneOptions.CreateDefault(dataRoot, baseDir, config.TempPath);
        builder.Services.AddSingleton(diskHygieneOptions);
        builder.Services.AddSingleton<DiskHygieneHostedService>();
        builder.Services.AddHostedService(sp => sp.GetRequiredService<DiskHygieneHostedService>());
        builder.Services.AddHostedService<LxnsTokenKeepAliveService>();
        foreach (var service in OneBotBackend.Config(Utils.Assembly().GetTypes()))
            builder.Services.Add(service);
        builder.WebHost.UseUrls(config.Web.PrivateBaseUrl);

        // use nLog for logging
        builder.Logging.ClearProviders();
        builder.Logging.SetMinimumLevel(LogLevel.Debug);
        builder.Host.UseNLog();

        var app = builder.Build();
        var botDriver = app.Services.GetRequiredService<BotDriver.BotDriver>();
        var diskHygieneService = app.Services.GetRequiredService<DiskHygieneHostedService>();
        var startupLogger = NLog.LogManager.GetLogger("Marisa.StartUp.Program");

        var databaseReady = false;
        var (maiMaiBinds, chunithmBinds, divingFishTokens, lxnsTokens) = BotDbContext.GetBindingCounts();
        databaseReady = true;
        startupLogger.Info(
            "BotDb ready at '{0}': MaiMaiBind={1}, ChunithmBind={2}, DivingFishOAuth={3}, LxnsOAuth={4}",
            BotDbContext.DatabasePath,
            maiMaiBinds,
            chunithmBinds,
            divingFishTokens,
            lxnsTokens);
        startupLogger.Info(
            "Runtime initialized: slot={0}, dataRootMode={1}",
            activeSlot,
            dataRootMode);

        var shutdownTokenBytes = RandomNumberGenerator.GetBytes(32);
        var shutdownTokenText = Convert.ToHexString(shutdownTokenBytes).ToLowerInvariant();
        var shutdownTokenFilePath = Path.Combine(baseDir, ShutdownTokenFileName);
        WriteShutdownTokenFile(shutdownTokenFilePath, shutdownTokenText, startupLogger);

        var accessLogger = NLog.LogManager.GetLogger("Marisa.StartUp.HttpAccess");
        app.Lifetime.ApplicationStopping.Register(() =>
        {
            startupLogger.Info("Graceful shutdown initiated for slot={0}.", activeSlot);
            botDriver.Stop();
            try
            {
                WebApi.CloseBrowserAsync().WaitAsync(TimeSpan.FromSeconds(2)).GetAwaiter().GetResult();
            }
            catch (TimeoutException)
            {
                startupLogger.Warn("Timed out closing headless browser during shutdown; continuing exit.");
            }
            catch (Exception ex)
            {
                startupLogger.Warn(ex, "Error while closing headless browser during shutdown; continuing exit.");
            }
        });

        app.Use(async (context, next) =>
        {
            var started = Stopwatch.GetTimestamp();
            try
            {
                await next();
            }
            finally
            {
                var path = context.Request.Path.Value ?? string.Empty;
                var elapsedMs = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
                if (path.Equals("/healthz", StringComparison.OrdinalIgnoreCase) &&
                    context.Response.StatusCode == StatusCodes.Status200OK)
                {
                    accessLogger.Debug(
                        "HTTP {0} {1}{2} responded {3} in {4:F1} ms",
                        context.Request.Method,
                        context.Request.PathBase,
                        context.Request.Path,
                        context.Response.StatusCode,
                        elapsedMs);
                }
                else
                {
                    accessLogger.Info(
                        "HTTP {0} {1}{2} responded {3} in {4:F1} ms",
                        context.Request.Method,
                        context.Request.PathBase,
                        context.Request.Path,
                        context.Response.StatusCode,
                        elapsedMs);
                }
            }
        });

        if (app.Environment.IsDevelopment())
        {
            app.UseDeveloperExceptionPage();
        }
        else
        {
            app.UseExceptionHandler(errorApp => errorApp.Run(async context =>
            {
                context.Response.StatusCode  = StatusCodes.Status500InternalServerError;
                context.Response.ContentType = "text/plain; charset=utf-8";
                await context.Response.WriteAsync("Internal Server Error");
            }));
        }

        app.UseResponseCompression();
        app.UseSwagger();
        app.UseSwaggerUI();
        app.MapControllers();

        app.MapGet("/healthz", (HttpContext context) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            var uptimeSeconds = (long)Math.Max(0, (DateTimeOffset.UtcNow - startedAtUtc).TotalSeconds);
            var (oneBotConnected, oneBotState) = GetOneBotConnectionState(botDriver);
            var (lastSweepUtc, lastBackupUtc, lastBackupStatus) = diskHygieneService.GetStatusSnapshot();

            var overallStatus = databaseReady && oneBotConnected
                ? "ok"
                : uptimeSeconds < 15
                    ? "starting"
                    : "degraded";

            return Results.Ok(new
            {
                status = overallStatus,
                slot = activeSlot,
                startedAtUtc,
                uptimeSeconds,
                oneBot = new
                {
                    connected = oneBotConnected,
                    state = oneBotState
                },
                dataRootMode,
                databaseReady,
                hygiene = new
                {
                    lastSweepUtc,
                    lastBackupUtc,
                    lastBackupStatus
                }
            });
        });

        app.MapPost("/internal/shutdown", (HttpContext context, IHostApplicationLifetime lifetime) =>
        {
            context.Response.Headers.CacheControl = "no-store";

            if (!IsDirectLoopbackRequest(context))
            {
                return Results.StatusCode(StatusCodes.Status403Forbidden);
            }

            if (!ValidateShutdownToken(context.Request, shutdownTokenText))
            {
                return Results.StatusCode(StatusCodes.Status401Unauthorized);
            }

            context.Response.OnCompleted(() =>
            {
                _ = Task.Run(() => lifetime.StopApplication());
                return Task.CompletedTask;
            });

            return Results.Ok(new
            {
                status = "stopping",
                slot = activeSlot
            });
        }).ExcludeFromDescription();

        app.UseCors(c => c.AllowAnyOrigin().AllowAnyMethod().AllowAnyHeader());

        var webRootPath = ResolveWebRootPath(dataRoot, builder.Environment.ContentRootPath);
        PhysicalFileProvider? webRootFileProvider = Directory.Exists(webRootPath)
            ? new PhysicalFileProvider(webRootPath)
            : null;

        if (webRootFileProvider is not null)
        {
            app.UseStaticFiles(new StaticFileOptions
            {
                FileProvider = webRootFileProvider,
                RequestPath  = "",
                OnPrepareResponse = ctx =>
                {
                    var path = ctx.Context.Request.Path.Value ?? "";
                    if (path.StartsWith("/assets/maimai/", StringComparison.OrdinalIgnoreCase) ||
                        path.StartsWith("/assets/chunithm/", StringComparison.OrdinalIgnoreCase) ||
                        path.StartsWith("/assets/osu/", StringComparison.OrdinalIgnoreCase) ||
                        path.EndsWith(".woff2", StringComparison.OrdinalIgnoreCase) ||
                        path.EndsWith(".otf", StringComparison.OrdinalIgnoreCase) ||
                        path.EndsWith(".ttf", StringComparison.OrdinalIgnoreCase))
                    {
                        ctx.Context.Response.Headers.CacheControl = "public, max-age=604800";
                    }
                    else if (path.Equals("/index.html", StringComparison.OrdinalIgnoreCase))
                    {
                        ctx.Context.Response.Headers.CacheControl = "no-cache";
                    }
                    else if (path.StartsWith("/assets/", StringComparison.OrdinalIgnoreCase) ||
                             path.StartsWith("/js/", StringComparison.OrdinalIgnoreCase))
                    {
                        ctx.Context.Response.Headers.CacheControl = "public, max-age=300";
                    }
                }
            });
        }

        app.MapGet("/", ctx =>
        {
            ctx.Response.Redirect("/index.html");
            return Task.CompletedTask;
        });
        if (webRootFileProvider is not null)
        {
            app.MapFallbackToFile("index.html", new StaticFileOptions
            {
                FileProvider = webRootFileProvider
            });
        }

        // run
        try
        {
            await Task.WhenAll(
                app.RunAsync(),
                RunBotDriverSafelyAsync(botDriver, app.Lifetime, startupLogger));
        }
        finally
        {
            webRootFileProvider?.Dispose();
            DeleteShutdownTokenFile(shutdownTokenFilePath);
            NLog.LogManager.Shutdown();
        }
    }

    private static async Task RunBotDriverSafelyAsync(
        BotDriver.BotDriver botDriver,
        IHostApplicationLifetime lifetime,
        NLog.Logger logger)
    {
        try
        {
            await botDriver.Invoke();
        }
        catch (OperationCanceledException) when (lifetime.ApplicationStopping.IsCancellationRequested)
        {
            logger.Info("BotDriver stopped cleanly during application shutdown.");
        }
    }

    private static (string? DataRoot, string Mode) ResolveDataRoot()
    {
        var envRoot = Environment.GetEnvironmentVariable("MARISA_DATA_ROOT");
        if (!string.IsNullOrWhiteSpace(envRoot))
        {
            var fullEnv = Path.GetFullPath(envRoot.Trim());
            if (Directory.Exists(fullEnv))
            {
                return (fullEnv, "external-env");
            }
        }

        if (Directory.Exists(DefaultDataRoot))
        {
            return (DefaultDataRoot, "external");
        }

        return (null, "legacy");
    }

    private static string ResolveWebRootPath(string? dataRoot, string contentRootPath)
    {
        if (!string.IsNullOrWhiteSpace(dataRoot))
        {
            var externalWebRoot = Path.Combine(dataRoot, "wwwroot");
            if (File.Exists(Path.Combine(externalWebRoot, "index.html")))
            {
                return externalWebRoot;
            }
        }

        return Path.Combine(contentRootPath, "wwwroot");
    }

    private static void ConfigureExternalLogDirectory(string? dataRoot)
    {
        var nlogConfig = NLog.LogManager.Configuration;
        if (nlogConfig is null)
        {
            return;
        }

        var externalLogsDir = !string.IsNullOrWhiteSpace(dataRoot)
            ? Path.Combine(dataRoot, "logs")
            : null;
        var redirectLogs = externalLogsDir is not null && Directory.Exists(externalLogsDir);

        foreach (var target in nlogConfig.AllTargets.OfType<FileTarget>())
        {
            target.MaxArchiveFiles = 14;
            if (!redirectLogs || externalLogsDir is null)
            {
                continue;
            }

            var current = target.FileName?.ToString();
            if (string.IsNullOrWhiteSpace(current))
            {
                continue;
            }

            const string prefix = "${basedir}/logs/";
            var idx = current.IndexOf(prefix, StringComparison.OrdinalIgnoreCase);
            if (idx >= 0)
            {
                var suffix = current[(idx + prefix.Length)..].Trim('\'', '"');
                var normalizedDir = externalLogsDir.Replace('\\', '/').TrimEnd('/');
                target.FileName = $"{normalizedDir}/{suffix}";
            }
        }

        NLog.LogManager.ReconfigExistingLoggers();
    }

    private static string DetectActiveSlot(string baseDirectory)
    {
        var trimmed = baseDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var leaf = Path.GetFileName(trimmed);
        if (string.Equals(leaf, "slot-a", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(leaf, "slot-b", StringComparison.OrdinalIgnoreCase))
        {
            return leaf.ToLowerInvariant();
        }

        if (trimmed.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}Debug", StringComparison.OrdinalIgnoreCase))
        {
            return "debug";
        }

        if (trimmed.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}Release", StringComparison.OrdinalIgnoreCase))
        {
            return "release";
        }

        return "custom";
    }

    private static (bool Connected, string State) GetOneBotConnectionState(BotDriver.BotDriver botDriver)
    {
        if (botDriver is OneBotBackend oneBot && OneBotSocketField is not null)
        {
            try
            {
                var socket = OneBotSocketField.GetValue(oneBot) as ClientWebSocket;
                if (socket is null)
                {
                    return (false, "Disconnected");
                }

                return (socket.State == WebSocketState.Open, socket.State.ToString());
            }
            catch
            {
                return (false, "Unknown");
            }
        }

        return (false, "Unknown");
    }

    private static bool IsDirectLoopbackRequest(HttpContext context)
    {
        // Reject proxied requests (e.g. traffic arriving via frpc/nginx on 127.0.0.1).
        if (context.Request.Headers.ContainsKey("X-Forwarded-For") ||
            context.Request.Headers.ContainsKey("X-Real-IP") ||
            context.Request.Headers.ContainsKey("Forwarded"))
        {
            return false;
        }

        var remoteIp = context.Connection.RemoteIpAddress;
        if (remoteIp is null)
        {
            return false;
        }

        if (remoteIp.IsIPv4MappedToIPv6)
        {
            remoteIp = remoteIp.MapToIPv4();
        }

        return IPAddress.IsLoopback(remoteIp);
    }

    private static bool ValidateShutdownToken(HttpRequest request, string expectedToken)
    {
        string? provided = null;
        if (request.Headers.TryGetValue(ShutdownTokenHeader, out var headerValues))
        {
            provided = headerValues.ToString().Trim();
        }
        else if (request.Headers.TryGetValue("Authorization", out var authValues))
        {
            var raw = authValues.ToString().Trim();
            const string bearerPrefix = "Bearer ";
            if (raw.StartsWith(bearerPrefix, StringComparison.OrdinalIgnoreCase))
            {
                provided = raw[bearerPrefix.Length..].Trim();
            }
        }

        if (string.IsNullOrEmpty(provided))
        {
            return false;
        }

        var expectedBytes = Encoding.UTF8.GetBytes(expectedToken);
        var providedBytes = Encoding.UTF8.GetBytes(provided);
        return expectedBytes.Length == providedBytes.Length &&
               CryptographicOperations.FixedTimeEquals(expectedBytes, providedBytes);
    }

    private static void WriteShutdownTokenFile(string filePath, string token, NLog.Logger logger)
    {
        try
        {
            File.WriteAllText(filePath, token, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        }
        catch (Exception ex)
        {
            logger.Warn(ex, "Failed to write local shutdown token file.");
        }
    }

    private static void DeleteShutdownTokenFile(string filePath)
    {
        try
        {
            if (File.Exists(filePath))
            {
                File.Delete(filePath);
            }
        }
        catch
        {
            // Ignore cleanup failure on exit.
        }
    }
}
