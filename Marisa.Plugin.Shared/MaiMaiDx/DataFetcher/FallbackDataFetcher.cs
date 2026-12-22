using System.Net;
using System.Net.Sockets;
using System.Runtime.ExceptionServices;
using Flurl.Http;
using Marisa.Plugin.Shared.Util;
using NLog;

namespace Marisa.Plugin.Shared.MaiMaiDx.DataFetcher;

/// <summary>
///     Result of a controlled prober fetch with optional transient failover.
///     When <see cref="UsedFallback" /> is <c>true</c>, callers MUST NOT write or overwrite
///     <see cref="PlayerSnapshotStore" /> with the fallback payload.
/// </summary>
public sealed record FallbackFetchResult<T>(
    T Value,
    ProberSource PrimarySource,
    ProberSource ActualSource,
    bool UsedFallback,
    string? FallbackNotice);

/// <summary>
///     Controlled DivingFish &lt;-&gt; Lxns failover wrapper.
///     Fails over ONLY on transient failures (timeouts, 429, 500/502/503/504, network errors) and NEVER
///     swallows 400/401/403/404 errors so unbound, privacy, and revoked OAuth states remain explicit.
/// </summary>
public static class FallbackDataFetcher
{
    public const int StaleRatingDropThreshold = 50;

    private static readonly Logger Logger = LogManager.GetCurrentClassLogger();

    public static ProberSource InferSource(DataFetcher? fetcher) => fetcher switch
    {
        DivingFishDataFetcher => ProberSource.DivingFish,
        LxnsDataFetcher => ProberSource.Lxns,
        _ => ProberSource.Unknown
    };

    public static string SourceDisplayName(ProberSource source) => source switch
    {
        ProberSource.DivingFish => "水鱼",
        ProberSource.Lxns => "落雪",
        ProberSource.Wahlap => "华立 NET",
        ProberSource.MaiScoreHub => "MSH 传分服务",
        _ => "查分器"
    };

    /// <summary>
    ///     Returns <c>true</c> only for transient transport/availability failures eligible for failover:
    ///     <see cref="TimeoutException" />, <see cref="FlurlHttpTimeoutException" />, non-caller-cancelled
    ///     <see cref="TaskCanceledException" />, HTTP 429/500/502/503/504, or network <see cref="HttpRequestException" />.
    ///     Explicitly returns <c>false</c> for HTTP 400/401/403/404 and auth/binding/privacy errors.
    /// </summary>
    public static bool IsTransientFailure(Exception exception, CancellationToken callerCancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(exception);

        if (exception is AggregateException agg && agg.InnerExceptions.Count == 1)
        {
            return IsTransientFailure(agg.InnerExceptions[0], callerCancellationToken);
        }

        if (exception is OperationCanceledException)
        {
            // Caller-initiated cancellation is never a transient prober failure.
            return exception is TaskCanceledException && !callerCancellationToken.IsCancellationRequested;
        }

        if (exception is TimeoutException or FlurlHttpTimeoutException)
        {
            return true;
        }

        if (exception is ProberFailureException proberEx)
        {
            if (proberEx.StatusCode is { } status)
            {
                if (IsNonFailoverStatusCode((int)status)) return false;
                if (IsTransientStatusCode((int)status)) return true;
            }

            return proberEx.Kind switch
            {
                ProberFailureKind.NotBound
                    or ProberFailureKind.AuthExpired
                    or ProberFailureKind.ForbiddenOrPrivate
                    or ProberFailureKind.BadRequest
                    or ProberFailureKind.NotFound
                    or ProberFailureKind.DevTokenInvalid
                    or ProberFailureKind.LegacyApiDeprecated
                    or ProberFailureKind.InvalidResponse => false,
                ProberFailureKind.Timeout
                    or ProberFailureKind.RateLimited
                    or ProberFailureKind.ServiceUnavailable
                    or ProberFailureKind.NetworkError => true,
                _ => false
            };
        }

        if (exception is FlurlParsingException)
        {
            return false;
        }

        if (exception is FlurlHttpException flurlEx)
        {
            if (flurlEx.StatusCode is { } code)
            {
                if (IsNonFailoverStatusCode(code)) return false;
                return IsTransientStatusCode(code);
            }

            if (flurlEx.InnerException is not null)
            {
                return IsTransientFailure(flurlEx.InnerException, callerCancellationToken);
            }

            return true;
        }

        if (exception is HttpRequestException httpEx)
        {
            if (httpEx.StatusCode is { } status)
            {
                var code = (int)status;
                if (IsNonFailoverStatusCode(code)) return false;
                return IsTransientStatusCode(code);
            }

            // HttpRequestException without an HTTP status code represents a transport/network failure.
            return true;
        }

        if (exception is SocketException)
        {
            return true;
        }

        return false;
    }

    public static async Task<FallbackFetchResult<T>> ExecuteWithFallbackAsync<T>(
        ProberSource primarySource,
        Func<CancellationToken, Task<T>> primaryFetch,
        ProberSource fallbackSource,
        Func<CancellationToken, Task<T>>? fallbackFetch,
        int? lastKnownRating = null,
        Func<T, int?>? ratingSelector = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(primaryFetch);

        ExceptionDispatchInfo primaryError;
        try
        {
            var value = await primaryFetch(cancellationToken).ConfigureAwait(false);
            return new FallbackFetchResult<T>(
                Value: value,
                PrimarySource: primarySource,
                ActualSource: primarySource,
                UsedFallback: false,
                FallbackNotice: null);
        }
        catch (Exception ex) when (fallbackFetch is not null && IsTransientFailure(ex, cancellationToken))
        {
            primaryError = ExceptionDispatchInfo.Capture(ex);
            Logger.Warn(
                "Primary prober {0} failed transiently ({1}: {2}); attempting controlled failover to {3}.",
                primarySource,
                ex.GetType().Name,
                ex.Message,
                fallbackSource);
        }

        try
        {
            var fallbackValue = await fallbackFetch!(cancellationToken).ConfigureAwait(false);
            var fallbackRating = ratingSelector?.Invoke(fallbackValue);
            var notice = BuildFallbackNotice(primarySource, fallbackSource, lastKnownRating, fallbackRating);

            return new FallbackFetchResult<T>(
                Value: fallbackValue,
                PrimarySource: primarySource,
                ActualSource: fallbackSource,
                UsedFallback: true,
                FallbackNotice: notice);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception fallbackEx)
        {
            Logger.Warn(
                "Fallback prober {0} also failed ({1}: {2}); rethrowing original primary error from {3}.",
                fallbackSource,
                fallbackEx.GetType().Name,
                fallbackEx.Message,
                primarySource);
            primaryError.Throw();
            throw; // unreachable
        }
    }

    public static Task<FallbackFetchResult<DxRating>> GetRatingWithFallbackAsync(
        ResolvedPlayer primaryPlayer,
        DataFetcher? fallbackFetcher,
        ProberSource? primarySource = null,
        ProberSource? fallbackSource = null,
        int? lastKnownRating = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(primaryPlayer);
        var resolvedPrimarySource = primarySource ?? InferSource(primaryPlayer.Fetcher);
        var resolvedFallbackSource = fallbackSource ?? InferSource(fallbackFetcher);

        // Lxns does not support username-only lookup; skip fallback when querying by DivingFish username.
        var canUseFallback = fallbackFetcher is not null &&
                             !(resolvedFallbackSource == ProberSource.Lxns && !string.IsNullOrWhiteSpace(primaryPlayer.Username));

        Func<CancellationToken, Task<DxRating>>? fallbackCall = canUseFallback
            ? _ => fallbackFetcher!.GetRating(primaryPlayer with { Fetcher = fallbackFetcher })
            : null;

        return ExecuteWithFallbackAsync(
            primarySource: resolvedPrimarySource,
            primaryFetch: _ => primaryPlayer.Fetcher.GetRating(primaryPlayer),
            fallbackSource: resolvedFallbackSource,
            fallbackFetch: fallbackCall,
            lastKnownRating: lastKnownRating,
            ratingSelector: rating => rating.Rating,
            cancellationToken: cancellationToken);
    }

    public static Task<FallbackFetchResult<(string? Nickname, Dictionary<(long Id, int LevelIdx), SongScore> Scores)>>
        GetScoresWithFallbackAsync(
            ResolvedPlayer primaryPlayer,
            DataFetcher? fallbackFetcher,
            ProberSource? primarySource = null,
            ProberSource? fallbackSource = null,
            int? lastKnownRating = null,
            Func<(string? Nickname, Dictionary<(long Id, int LevelIdx), SongScore> Scores), int?>? ratingSelector = null,
            CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(primaryPlayer);
        var resolvedPrimarySource = primarySource ?? InferSource(primaryPlayer.Fetcher);
        var resolvedFallbackSource = fallbackSource ?? InferSource(fallbackFetcher);

        var canUseFallback = fallbackFetcher is not null &&
                             !(resolvedFallbackSource == ProberSource.Lxns && !string.IsNullOrWhiteSpace(primaryPlayer.Username));

        Func<CancellationToken, Task<(string? Nickname, Dictionary<(long Id, int LevelIdx), SongScore> Scores)>>? fallbackCall =
            canUseFallback
                ? _ => fallbackFetcher!.GetScores(primaryPlayer with { Fetcher = fallbackFetcher })
                : null;

        return ExecuteWithFallbackAsync(
            primarySource: resolvedPrimarySource,
            primaryFetch: _ => primaryPlayer.Fetcher.GetScores(primaryPlayer),
            fallbackSource: resolvedFallbackSource,
            fallbackFetch: fallbackCall,
            lastKnownRating: lastKnownRating,
            ratingSelector: ratingSelector,
            cancellationToken: cancellationToken);
    }

    public static string BuildFallbackNotice(
        ProberSource primarySource,
        ProberSource fallbackSource,
        int? lastKnownRating = null,
        int? fallbackRating = null)
    {
        var primaryName = SourceDisplayName(primarySource);
        var fallbackName = SourceDisplayName(fallbackSource);
        var baseNotice = $"{primaryName}暂时不可用，已临时切换至{fallbackName}（本次不更新出勤快照）";

        if (lastKnownRating is { } known &&
            fallbackRating is { } actual &&
            known - actual >= StaleRatingDropThreshold)
        {
            return $"{baseNotice}；注意：{fallbackName}数据可能不是最新（Rating {actual}，较上次记录 {known} 低 {known - actual}）";
        }

        return baseNotice;
    }

    private static bool IsNonFailoverStatusCode(int statusCode) =>
        statusCode is 400 or 401 or 403 or 404;

    private static bool IsTransientStatusCode(int statusCode) =>
        statusCode is 429 or 500 or 502 or 503 or 504;
}
