using System.Collections.Concurrent;
using System.Net;
using Flurl.Http;
using Marisa.Database;
using Marisa.Database.Entity.Plugin.Lxns;
using NLog;
using Realms;

namespace Marisa.Plugin.Shared.Lxns;

public sealed record LxnsTokenSnapshot(
    long Qq,
    DateTimeOffset UpdatedAt,
    DateTimeOffset ExpiresAt,
    bool HasRefreshToken);

public enum LxnsKeepAliveStatus
{
    Missing,
    SkippedFresh,
    Refreshed,
    RevokedRemoved,
    TransientError
}

/// <summary>
///     落雪 OAuth 授权与票据存取：持久化在 <see cref="LxnsAuthToken" /> 表中，
///     以 QQ 直接定位（令牌是账号级的，与游戏无关），不依赖游戏绑定状态。
/// </summary>
public static class LxnsTokenStore
{
    private static readonly Logger Logger = LogManager.GetCurrentClassLogger();

    // 每个 qq 一把刷新锁：防止并发刷新用同一 refresh token（lxns 刷新会轮换 token，旧 token 立即失效）
    private static readonly ConcurrentDictionary<long, SemaphoreSlim> RefreshLocks = new();

    public static string MaskQq(long qq)
    {
        var raw = qq.ToString();
        var digits = raw.StartsWith('-') ? raw[1..] : raw;
        if (digits.Length <= 2) return "****";
        if (digits.Length <= 4) return $"{digits[0]}****{digits[^1]}";
        return $"{digits[..2]}****{digits[^2..]}";
    }

    public static void SaveToken(long qq, string accessToken, string refreshToken, int expiresIn)
    {
        SaveTokenInternal(qq, accessToken, refreshToken, expiresIn, DateTimeOffset.UtcNow);
    }

    public static LxnsToken? GetToken(long qq)
    {
        var row = ReadRow(qq);
        return row == null ? null : ToToken(row);
    }

    public static IReadOnlyList<LxnsTokenSnapshot> ListAllSnapshots()
    {
        using var realm = BotDbContext.OpenRealm();
        var snapshots = new List<LxnsTokenSnapshot>();
        foreach (var row in realm.All<LxnsAuthToken>())
        {
            snapshots.Add(new LxnsTokenSnapshot(
                row.Qq,
                row.UpdatedAt,
                row.ExpiresAt,
                !string.IsNullOrWhiteSpace(row.RefreshToken)));
        }

        return snapshots;
    }

    public static async Task<LxnsToken?> GetValidToken(long qq, CancellationToken cancellationToken = default)
    {
        var row = ReadRow(qq);
        if (row == null) return null;

        // access token 未过期（留 60 秒余量）直接复用，避免频繁刷新
        if (IsFresh(row, DateTimeOffset.UtcNow)) return ToToken(row);

        // 同一 qq 的刷新串行化：并发查询时只有一个能 refresh，其余等待后复用新 token
        var refreshLock = RefreshLocks.GetOrAdd(qq, _ => new SemaphoreSlim(1, 1));
        await refreshLock.WaitAsync(cancellationToken);
        try
        {
            // 等待期间可能已被其他请求刷新，先复查
            row = ReadRow(qq);
            if (row == null) return null;
            if (IsFresh(row, DateTimeOffset.UtcNow)) return ToToken(row);

            if (string.IsNullOrWhiteSpace(row.RefreshToken))
            {
                Logger.Warn("Lxns OAuth refresh skipped for qq={0}: missing refresh_token.", MaskQq(qq));
                return null;
            }

            try
            {
                var refreshed = await LxnsOAuth.RefreshToken(row.RefreshToken, cancellationToken);
                var now = DateTimeOffset.UtcNow;
                var expiresIn = (int)Math.Round((refreshed.ExpiresAt - DateTime.UtcNow).TotalSeconds);
                SaveTokenInternal(qq, refreshed.AccessToken, refreshed.RefreshToken, expiresIn, now);
                return refreshed;
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception e) when (IsPermanentTokenRejection(e))
            {
                LogPermanentRejection("refresh", qq, e);
                RemoveAuthorization(qq);
                throw;
            }
            catch (Exception e)
            {
                Logger.Warn("Lxns OAuth refresh failed transiently for qq={0} ({1}); keeping local authorization.",
                    MaskQq(qq), DescribeError(e));
                throw;
            }
        }
        finally
        {
            refreshLock.Release();
        }
    }

    public static async Task<LxnsKeepAliveStatus> KeepAliveRefreshAsync(
        long qq,
        TimeSpan minAge,
        TimeProvider? timeProvider = null,
        CancellationToken cancellationToken = default)
    {
        timeProvider ??= TimeProvider.System;

        var refreshLock = RefreshLocks.GetOrAdd(qq, _ => new SemaphoreSlim(1, 1));
        await refreshLock.WaitAsync(cancellationToken);
        try
        {
            var row = ReadRow(qq);
            if (row == null || string.IsNullOrWhiteSpace(row.RefreshToken))
            {
                return LxnsKeepAliveStatus.Missing;
            }

            var now = timeProvider.GetUtcNow();
            if (now - row.UpdatedAt < minAge && IsFresh(row, now))
            {
                return LxnsKeepAliveStatus.SkippedFresh;
            }

            try
            {
                var refreshed = await LxnsOAuth.RefreshToken(row.RefreshToken, cancellationToken);
                var afterNow = timeProvider.GetUtcNow();
                var expiresIn = (int)Math.Round((refreshed.ExpiresAt - DateTime.UtcNow).TotalSeconds);
                SaveTokenInternal(qq, refreshed.AccessToken, refreshed.RefreshToken, expiresIn, afterNow);
                return LxnsKeepAliveStatus.Refreshed;
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception e) when (IsPermanentTokenRejection(e))
            {
                LogPermanentRejection("keep-alive", qq, e);
                RemoveAuthorization(qq);
                return LxnsKeepAliveStatus.RevokedRemoved;
            }
            catch (Exception e)
            {
                Logger.Warn("Lxns OAuth keep-alive failed transiently for qq={0} ({1}); keeping local authorization.",
                    MaskQq(qq), DescribeError(e));
                return LxnsKeepAliveStatus.TransientError;
            }
        }
        finally
        {
            refreshLock.Release();
        }
    }

    /// <summary>访问令牌被服务端拒绝（401）时调用：只丢票据、保留刷新令牌，下次查询自动刷新。</summary>
    public static void RemoveToken(long qq)
    {
        using var realm = BotDbContext.OpenRealm();
        var tr = realm.BeginWrite();
        var row = Find(realm, qq);
        if (row != null)
        {
            row.AccessToken = "";
            row.ExpiresAt = default;
        }
        tr.Commit();
    }

    private static void SaveTokenInternal(
        long qq,
        string accessToken,
        string refreshToken,
        int expiresIn,
        DateTimeOffset now)
    {
        var expiresAt = now.AddSeconds(expiresIn);
        using var realm = BotDbContext.OpenRealm();
        var tr = realm.BeginWrite();
        var row = Find(realm, qq) ?? realm.AddWithAutoId(new LxnsAuthToken { Qq = qq });
        row.AccessToken = accessToken;
        if (!string.IsNullOrWhiteSpace(refreshToken))
        {
            row.RefreshToken = refreshToken;
        }
        else if (string.IsNullOrWhiteSpace(row.RefreshToken))
        {
            row.RefreshToken = "";
        }

        row.ExpiresAt = expiresAt;
        row.UpdatedAt = now;
        tr.Commit();
    }

    /// <summary>刷新令牌也失效时调用：整行删除，用户需要重新授权。</summary>
    private static void RemoveAuthorization(long qq)
    {
        using var realm = BotDbContext.OpenRealm();
        var tr = realm.BeginWrite();
        var row = Find(realm, qq);
        if (row != null) realm.Remove(row);
        tr.Commit();
    }

    private static bool IsPermanentTokenRejection(Exception e)
    {
        return e is LxnsOAuthException { IsPermanentTokenRejection: true }
            || e is HttpRequestException { StatusCode: HttpStatusCode.Unauthorized };
    }

    private static void LogPermanentRejection(string operation, long qq, Exception e)
    {
        if (e is LxnsOAuthException oauthEx)
        {
            Logger.Warn(
                "Lxns OAuth {0} permanently rejected for qq={1} (status={2}, error={3}); removing local authorization.",
                operation,
                MaskQq(qq),
                (int?)oauthEx.StatusCode,
                oauthEx.ErrorCode);
            return;
        }

        var statusCode = e is HttpRequestException hre ? (int?)hre.StatusCode : null;
        Logger.Warn(
            "Lxns OAuth {0} permanently rejected for qq={1} (status={2}); removing local authorization.",
            operation,
            MaskQq(qq),
            statusCode);
    }

    private static string DescribeError(Exception e)
    {
        return e switch
        {
            LxnsOAuthException oauthEx => $"LxnsOAuthException status={(int?)oauthEx.StatusCode}, error={oauthEx.ErrorCode}",
            HttpRequestException hre => $"HttpRequestException status={(int?)hre.StatusCode}",
            FlurlHttpException fhe => $"FlurlHttpException status={fhe.StatusCode}",
            _ => e.GetType().Name
        };
    }

    private static RowSnapshot? ReadRow(long qq)
    {
        using var realm = BotDbContext.OpenRealm();
        var row = Find(realm, qq);
        return row == null ? null : new RowSnapshot(row.AccessToken, row.RefreshToken, row.ExpiresAt, row.UpdatedAt);
    }

    private static LxnsAuthToken? Find(Realm realm, long qq)
    {
        return realm.All<LxnsAuthToken>().FirstOrDefault(x => x.Qq == qq);
    }

    private static bool IsFresh(RowSnapshot row, DateTimeOffset now)
    {
        return !string.IsNullOrWhiteSpace(row.AccessToken) &&
               row.ExpiresAt > now.AddSeconds(60);
    }

    private static LxnsToken ToToken(RowSnapshot row)
    {
        return new LxnsToken
        {
            AccessToken = row.AccessToken,
            RefreshToken = row.RefreshToken,
            ExpiresAt = row.ExpiresAt.UtcDateTime
        };
    }

    private sealed record RowSnapshot(
        string AccessToken,
        string RefreshToken,
        DateTimeOffset ExpiresAt,
        DateTimeOffset UpdatedAt);
}
