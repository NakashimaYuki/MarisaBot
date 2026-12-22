using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading.Tasks;
using Flurl.Http;
using Flurl.Http.Testing;
using Marisa.Configuration;
using Marisa.Database;
using Marisa.Database.Entity.Plugin.Chunithm;
using Marisa.Database.Entity.Plugin.DivingFish;
using Marisa.Database.Entity.Plugin.Lxns;
using Marisa.Database.Entity.Plugin.MaiMaiDx;
using Marisa.Plugin.Shared.Lxns;
using Marisa.StartUp;
using NUnit.Framework;

namespace Marisa.Plugin.Test;

[TestFixture]
[NonParallelizable]
public class LxnsTokenStoreTest
{
    private const string RefreshUrl = "https://maimai.lxns.net/api/v0/oauth/token";
    private const long Qq = 1;

    private HttpTest _http = null!;
    private string _testRoot = null!;
    private string _sourceConfig = null!;

    [SetUp]
    public void SetUp()
    {
        _testRoot = Path.Combine(Path.GetTempPath(), nameof(LxnsTokenStoreTest), Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_testRoot);
        _sourceConfig = Path.GetFullPath(Path.Combine(TestContext.CurrentContext.TestDirectory, "../../../..", "Marisa.StartUp/config.yaml"));
        WriteConfig(clientId: "test-client");

        _http = new HttpTest();
    }

    [TearDown]
    public void TearDown()
    {
        _http.Dispose();
        ConfigurationManager.SetConfigFilePath(_sourceConfig);
        if (Directory.Exists(_testRoot))
        {
            Directory.Delete(_testRoot, true);
        }
    }

    [Test]
    public async Task GetValidToken_WhenTokenNotExpired_ReturnsWithoutRefresh()
    {
        // access token 1 小时后过期 → 应直接复用，不触发刷新
        LxnsTokenStore.SaveToken(Qq, "access-1", "refresh-1", 3600);

        var token = await LxnsTokenStore.GetValidToken(Qq);

        Assert.That(token, Is.Not.Null);
        Assert.That(token!.AccessToken, Is.EqualTo("access-1"));
        Assert.That(token.RefreshToken, Is.EqualTo("refresh-1"));
        _http.ShouldNotHaveMadeACall();
    }

    [Test]
    public async Task GetValidToken_WhenNoToken_ReturnsNull()
    {
        Assert.That(await LxnsTokenStore.GetValidToken(999), Is.Null);
    }

    [Test]
    public void GetValidToken_WhenExpired_RefreshFailure_KeepsToken()
    {
        // 刷新遇到服务端错误（非 token 失效）时，旧 token 应被保留，而不是删除
        LxnsTokenStore.SaveToken(Qq, "access-old", "refresh-1", -3600);
        _http.ForCallsTo(RefreshUrl).RespondWithJson(new { message = "server error" }, 500);

        var ex = Assert.ThrowsAsync<HttpRequestException>(() => LxnsTokenStore.GetValidToken(Qq));
        Assert.That(ex!.StatusCode, Is.EqualTo(HttpStatusCode.InternalServerError));

        var after = LxnsTokenStore.GetToken(Qq);
        Assert.That(after, Is.Not.Null, "刷新失败（非 token 失效）不应删除 token");
        Assert.That(after!.RefreshToken, Is.EqualTo("refresh-1"));
    }

    [Test]
    public async Task GetValidToken_ConcurrentRefresh_DoesNotRemoveToken()
    {
        // 模拟并发查询：多个任务同时请求同一 qq 的 token
        LxnsTokenStore.SaveToken(Qq, "access-old", "refresh-1", -3600);
        _http.ForCallsTo(RefreshUrl).RespondWithJson(new { message = "server error" }, 500);

        var tasks = new Task[5];
        for (var i = 0; i < tasks.Length; i++)
        {
            tasks[i] = Task.Run(async () =>
            {
                try
                {
                    await LxnsTokenStore.GetValidToken(Qq);
                }
                catch (Exception)
                {
                    // 刷新失败是预期的；关键是 token 不应被删除
                }
            });
        }

        await Task.WhenAll(tasks);

        var after = LxnsTokenStore.GetToken(Qq);
        Assert.That(after, Is.Not.Null, "并发刷新后 token 不应被删除");
    }

    [Test]
    public async Task GetValidToken_WhenExpired_RefreshesAndPersists()
    {
        LxnsTokenStore.SaveToken(Qq, "access-old", "refresh-old", -3600);
        MockRefresh("access-new", "refresh-new");

        var token = await LxnsTokenStore.GetValidToken(Qq);

        Assert.That(token!.AccessToken, Is.EqualTo("access-new"));
        Assert.That(token.RefreshToken, Is.EqualTo("refresh-new"));

        var stored = LxnsTokenStore.GetToken(Qq);
        Assert.That(stored!.AccessToken, Is.EqualTo("access-new"));

        // 新票已落库：再次取票不再刷新
        Assert.That((await LxnsTokenStore.GetValidToken(Qq))!.AccessToken, Is.EqualTo("access-new"));
        _http.ShouldHaveCalled(RefreshUrl).Times(1);
    }

    [Test]
    public async Task RemoveToken_KeepsRefreshToken_AndNextCallRefreshes()
    {
        LxnsTokenStore.SaveToken(Qq, "access-old", "refresh-1", 3600);

        LxnsTokenStore.RemoveToken(Qq);

        var stored = LxnsTokenStore.GetToken(Qq);
        Assert.That(stored, Is.Not.Null, "丢票不应删除授权");
        Assert.That(stored!.RefreshToken, Is.EqualTo("refresh-1"));

        MockRefresh("access-new", "refresh-new");
        var token = await LxnsTokenStore.GetValidToken(Qq);
        Assert.That(token!.AccessToken, Is.EqualTo("access-new"));
    }

    [Test]
    public void GetValidToken_WhenRefreshRejected_RemovesAuthorization()
    {
        LxnsTokenStore.SaveToken(Qq, "access-old", "refresh-revoked", -3600);
        _http.ForCallsTo(RefreshUrl)
            .RespondWithJson(new { error = "invalid_grant", error_description = "refresh token revoked" }, 401);

        var ex = Assert.ThrowsAsync<LxnsOAuthException>(() => LxnsTokenStore.GetValidToken(Qq));
        Assert.That(ex!.ErrorCode, Is.EqualTo("invalid_grant"));
        Assert.That(ex.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
        Assert.That(ex.IsPermanentTokenRejection, Is.True);

        Assert.That(LxnsTokenStore.GetToken(Qq), Is.Null, "刷新令牌失效应删除授权，要求重新授权");
    }

    [Test]
    public void SaveToken_WhenNewRefreshTokenIsEmpty_PreservesExistingRefreshToken()
    {
        LxnsTokenStore.SaveToken(Qq, "access-1", "refresh-keep", 3600);

        LxnsTokenStore.SaveToken(Qq, "access-2", "", 3600);
        var afterEmpty = LxnsTokenStore.GetToken(Qq);
        Assert.That(afterEmpty, Is.Not.Null);
        Assert.That(afterEmpty!.AccessToken, Is.EqualTo("access-2"));
        Assert.That(afterEmpty.RefreshToken, Is.EqualTo("refresh-keep"));

        LxnsTokenStore.SaveToken(Qq, "access-3", "   ", 3600);
        var afterWhitespace = LxnsTokenStore.GetToken(Qq);
        Assert.That(afterWhitespace, Is.Not.Null);
        Assert.That(afterWhitespace!.AccessToken, Is.EqualTo("access-3"));
        Assert.That(afterWhitespace.RefreshToken, Is.EqualTo("refresh-keep"));
    }

    [Test]
    public async Task KeepAliveRefreshAsync_WhenOlderThan48HoursEvenIfAccessTokenNotExpired_RotatesAndPersists()
    {
        var baseNow = new DateTimeOffset(2026, 12, 14, 0, 0, 0, TimeSpan.Zero);
        // UpdatedAt 在 49 小时前，但 access_token 还有 24 小时才过期
        SeedAuthRow(Qq, "access-unexpired", "refresh-old", updatedAt: baseNow.AddHours(-49), expiresAt: baseNow.AddHours(24));
        MockRefresh("access-rotated", "refresh-rotated", expiresIn: 7200);
        var clock = new FakeTimeProvider(baseNow);

        var status = await LxnsTokenStore.KeepAliveRefreshAsync(Qq, TimeSpan.FromHours(48), clock);

        Assert.That(status, Is.EqualTo(LxnsKeepAliveStatus.Refreshed));
        _http.ShouldHaveCalled(RefreshUrl).Times(1);

        var stored = LxnsTokenStore.GetToken(Qq);
        Assert.That(stored, Is.Not.Null);
        Assert.That(stored!.AccessToken, Is.EqualTo("access-rotated"));
        Assert.That(stored.RefreshToken, Is.EqualTo("refresh-rotated"));

        var snap = LxnsTokenStore.ListAllSnapshots().Single(x => x.Qq == Qq);
        Assert.That(snap.UpdatedAt, Is.EqualTo(baseNow));
    }

    [Test]
    public async Task KeepAliveRefreshAsync_WhenWithin48HoursAndNotExpired_SkipsWithoutRequest()
    {
        var baseNow = new DateTimeOffset(2026, 12, 14, 0, 0, 0, TimeSpan.Zero);
        SeedAuthRow(Qq, "access-fresh", "refresh-1", updatedAt: baseNow.AddHours(-24), expiresAt: baseNow.AddHours(12));
        var clock = new FakeTimeProvider(baseNow);

        var status = await LxnsTokenStore.KeepAliveRefreshAsync(Qq, TimeSpan.FromHours(48), clock);

        Assert.That(status, Is.EqualTo(LxnsKeepAliveStatus.SkippedFresh));
        _http.ShouldNotHaveMadeACall();
    }

    [Test]
    public async Task KeepAliveRefreshAsync_WhenServerErrorOrNetworkErrorOrNonPermanent400_ReturnsTransientErrorAndKeepsAuth()
    {
        var baseNow = new DateTimeOffset(2026, 12, 14, 0, 0, 0, TimeSpan.Zero);
        var clock = new FakeTimeProvider(baseNow);

        // 1) 500 HTML 非 JSON 网关错误
        const long qq500 = 1001;
        SeedAuthRow(qq500, "access-500", "refresh-500", updatedAt: baseNow.AddHours(-60), expiresAt: baseNow.AddHours(10));
        _http.ForCallsTo(RefreshUrl).WithRequestBody("*refresh-500*")
            .RespondWith("<html><body>500 Internal Server Error</body></html>", 500);

        var s500 = await LxnsTokenStore.KeepAliveRefreshAsync(qq500, TimeSpan.FromHours(48), clock);
        Assert.That(s500, Is.EqualTo(LxnsKeepAliveStatus.TransientError));
        Assert.That(LxnsTokenStore.GetToken(qq500)?.RefreshToken, Is.EqualTo("refresh-500"));

        // 2) 非 invalid_grant 的 400 错误
        const long qq400 = 1002;
        SeedAuthRow(qq400, "access-400", "refresh-400", updatedAt: baseNow.AddHours(-60), expiresAt: baseNow.AddHours(10));
        _http.ForCallsTo(RefreshUrl).WithRequestBody("*refresh-400*")
            .RespondWithJson(new { error = "temporarily_unavailable", error_description = "try later" }, 400);

        var s400 = await LxnsTokenStore.KeepAliveRefreshAsync(qq400, TimeSpan.FromHours(48), clock);
        Assert.That(s400, Is.EqualTo(LxnsKeepAliveStatus.TransientError));
        Assert.That(LxnsTokenStore.GetToken(qq400)?.RefreshToken, Is.EqualTo("refresh-400"));

        // 3) 网络超时错误
        const long qqTimeout = 1003;
        SeedAuthRow(qqTimeout, "access-net", "refresh-net", updatedAt: baseNow.AddHours(-60), expiresAt: baseNow.AddHours(10));
        _http.ForCallsTo(RefreshUrl).WithRequestBody("*refresh-net*").SimulateTimeout();

        var sNet = await LxnsTokenStore.KeepAliveRefreshAsync(qqTimeout, TimeSpan.FromHours(48), clock);
        Assert.That(sNet, Is.EqualTo(LxnsKeepAliveStatus.TransientError));
        Assert.That(LxnsTokenStore.GetToken(qqTimeout)?.RefreshToken, Is.EqualTo("refresh-net"));
    }

    [TestCase(400)]
    [TestCase(401)]
    public async Task KeepAliveRefreshAsync_WhenInvalidGrant400Or401_RemovesAuthorization(int statusCode)
    {
        var baseNow = new DateTimeOffset(2026, 12, 14, 0, 0, 0, TimeSpan.Zero);
        var clock = new FakeTimeProvider(baseNow);
        SeedAuthRow(Qq, "access-old", "refresh-revoked", updatedAt: baseNow.AddHours(-72), expiresAt: baseNow.AddHours(10));
        _http.ForCallsTo(RefreshUrl)
            .RespondWithJson(new { error = "invalid_grant", error_description = "refresh token expired" }, statusCode);

        var status = await LxnsTokenStore.KeepAliveRefreshAsync(Qq, TimeSpan.FromHours(48), clock);

        Assert.That(status, Is.EqualTo(LxnsKeepAliveStatus.RevokedRemoved));
        Assert.That(LxnsTokenStore.GetToken(Qq), Is.Null, "invalid_grant 应删除本地授权");
    }

    [Test]
    public async Task Concurrent_GetValidToken_And_KeepAliveRefreshAsync_SameQq_RefreshesOnlyOnce()
    {
        var oldTime = DateTimeOffset.UtcNow.AddHours(-60);
        SeedAuthRow(Qq, "access-old", "refresh-old", updatedAt: oldTime, expiresAt: DateTimeOffset.UtcNow.AddHours(-1));
        MockRefresh("access-new", "refresh-new", expiresIn: 3600);

        var getTasks = Enumerable.Range(0, 4)
            .Select(_ => Task.Run(() => LxnsTokenStore.GetValidToken(Qq)))
            .ToArray();
        var keepAliveTasks = Enumerable.Range(0, 4)
            .Select(_ => Task.Run(() => LxnsTokenStore.KeepAliveRefreshAsync(Qq, TimeSpan.FromHours(48))))
            .ToArray();

        await Task.WhenAll(getTasks.Cast<Task>().Concat(keepAliveTasks));

        _http.ShouldHaveCalled(RefreshUrl).Times(1);
        Assert.That(getTasks.Select(t => t.Result?.AccessToken), Is.All.EqualTo("access-new"));
        var statuses = keepAliveTasks.Select(t => t.Result).ToArray();
        Assert.That(statuses, Is.All.Matches<LxnsKeepAliveStatus>(
            s => s is LxnsKeepAliveStatus.Refreshed or LxnsKeepAliveStatus.SkippedFresh));
        Assert.That(statuses.Count(s => s == LxnsKeepAliveStatus.Refreshed), Is.LessThanOrEqualTo(1));

        var stored = LxnsTokenStore.GetToken(Qq);
        Assert.That(stored!.AccessToken, Is.EqualTo("access-new"));
        Assert.That(stored.RefreshToken, Is.EqualTo("refresh-new"));
    }

    [Test]
    public async Task KeepAliveService_RunSweepOnceAsync_HandlesMixedUsersAndReportsExactStats()
    {
        var baseNow = new DateTimeOffset(2026, 12, 14, 12, 0, 0, TimeSpan.Zero);
        var clock = new FakeTimeProvider(baseNow);

        const long qqFresh = 2001;
        const long qqStale = 2002;
        const long qqRevoked = 2003;
        const long qqTransient = 2004;
        const long qqNoRefresh = 2005;

        SeedAuthRow(qqFresh, "access-fresh", "refresh-fresh", updatedAt: baseNow.AddHours(-12), expiresAt: baseNow.AddHours(24));
        SeedAuthRow(qqStale, "access-stale", "refresh-stale", updatedAt: baseNow.AddHours(-50), expiresAt: baseNow.AddHours(24));
        SeedAuthRow(qqRevoked, "access-revoked", "refresh-revoked", updatedAt: baseNow.AddHours(-50), expiresAt: baseNow.AddHours(24));
        SeedAuthRow(qqTransient, "access-transient", "refresh-transient", updatedAt: baseNow.AddHours(-50), expiresAt: baseNow.AddHours(24));
        SeedAuthRow(qqNoRefresh, "access-only", "", updatedAt: baseNow.AddHours(-50), expiresAt: baseNow.AddHours(24));

        _http.ForCallsTo(RefreshUrl).WithRequestBody("*refresh-stale*").RespondWithJson(new
        {
            access_token = "access-stale-new",
            refresh_token = "refresh-stale-new",
            expires_in = 7200
        });
        _http.ForCallsTo(RefreshUrl).WithRequestBody("*refresh-revoked*")
            .RespondWithJson(new { error = "invalid_grant", error_description = "revoked" }, 400);
        _http.ForCallsTo(RefreshUrl).WithRequestBody("*refresh-transient*")
            .RespondWith("<html>502 Bad Gateway</html>", 502);

        using var service = new LxnsTokenKeepAliveService(
            initialDelay: TimeSpan.Zero,
            sweepInterval: TimeSpan.FromHours(12),
            refreshMinAge: TimeSpan.FromHours(48),
            pacingDelay: TimeSpan.Zero,
            timeProvider: clock);

        var result = await service.RunSweepOnceAsync();

        Assert.Multiple(() =>
        {
            Assert.That(result.SkippedUnconfigured, Is.False);
            Assert.That(result.Total, Is.EqualTo(4), "无 refresh_token 的记录不应计入巡检目标");
            Assert.That(result.Refreshed, Is.EqualTo(1));
            Assert.That(result.Fresh, Is.EqualTo(1));
            Assert.That(result.Revoked, Is.EqualTo(1));
            Assert.That(result.TransientErrors, Is.EqualTo(1));

            Assert.That(LxnsTokenStore.GetToken(qqFresh)?.RefreshToken, Is.EqualTo("refresh-fresh"));
            Assert.That(LxnsTokenStore.GetToken(qqStale)?.AccessToken, Is.EqualTo("access-stale-new"));
            Assert.That(LxnsTokenStore.GetToken(qqStale)?.RefreshToken, Is.EqualTo("refresh-stale-new"));
            Assert.That(LxnsTokenStore.GetToken(qqRevoked), Is.Null);
            Assert.That(LxnsTokenStore.GetToken(qqTransient)?.RefreshToken, Is.EqualTo("refresh-transient"));
        });

        _http.ShouldHaveCalled(RefreshUrl).Times(3);
    }

    [Test]
    public async Task KeepAliveService_RunSweepOnceAsync_WhenClientIdEmpty_SkipsWithoutNetwork()
    {
        WriteConfig(clientId: "");
        SeedAuthRow(Qq, "access-old", "refresh-old", updatedAt: DateTimeOffset.UtcNow.AddHours(-72), expiresAt: DateTimeOffset.UtcNow.AddHours(-1));

        using var service = new LxnsTokenKeepAliveService(
            initialDelay: TimeSpan.Zero,
            pacingDelay: TimeSpan.Zero);

        var result = await service.RunSweepOnceAsync();

        Assert.That(result.SkippedUnconfigured, Is.True);
        Assert.That(result.Total, Is.EqualTo(0));
        _http.ShouldNotHaveMadeACall();
    }

    [Test]
    public void BotDbContext_GetBindingCounts_ReturnsExactCountsOnTempDatabase()
    {
        Assert.That(BotDbContext.DatabasePath, Does.StartWith(_testRoot), "测试必须运行在隔离临时库中，严禁触碰真实 bot.db");
        Assert.That(BotDbContext.GetBindingCounts(), Is.EqualTo((0, 0, 0, 0)));

        using (var realm = BotDbContext.OpenRealm())
        {
            var tr = realm.BeginWrite();
            realm.AddWithAutoId(new MaiMaiDxBind(101, 10001) { ServerName = "Lxns" });
            realm.AddWithAutoId(new MaiMaiDxBind(102, 10002) { ServerName = "DivingFish" });
            realm.AddWithAutoId(new ChunithmBind(201, "Lxns"));
            realm.AddWithAutoId(new DivingFishAuthToken { Qq = 301, Game = "maimai", Sub = "sub-1", Scope = "s", AccessToken = "t1", ExpiresAt = DateTimeOffset.UtcNow.AddHours(1), UpdatedAt = DateTimeOffset.UtcNow });
            realm.AddWithAutoId(new DivingFishAuthToken { Qq = 301, Game = "chunithm", Sub = "sub-2", Scope = "s", AccessToken = "t2", ExpiresAt = DateTimeOffset.UtcNow.AddHours(1), UpdatedAt = DateTimeOffset.UtcNow });
            realm.AddWithAutoId(new DivingFishAuthToken { Qq = 302, Game = "maimai", Sub = "sub-3", Scope = "s", AccessToken = "t3", ExpiresAt = DateTimeOffset.UtcNow.AddHours(1), UpdatedAt = DateTimeOffset.UtcNow });
            realm.AddWithAutoId(new LxnsAuthToken { Qq = 401, AccessToken = "a1", RefreshToken = "r1", ExpiresAt = DateTimeOffset.UtcNow.AddHours(1), UpdatedAt = DateTimeOffset.UtcNow });
            realm.AddWithAutoId(new LxnsAuthToken { Qq = 402, AccessToken = "a2", RefreshToken = "r2", ExpiresAt = DateTimeOffset.UtcNow.AddHours(1), UpdatedAt = DateTimeOffset.UtcNow });
            tr.Commit();
        }

        var counts = BotDbContext.GetBindingCounts();
        Assert.That(counts, Is.EqualTo((MaiMaiBinds: 2, ChunithmBinds: 1, DivingFishTokens: 3, LxnsTokens: 2)));
    }

    private void WriteConfig(string clientId)
    {
        var configPath = Path.Combine(_testRoot, "config.yaml");
        File.WriteAllText(configPath, $$"""
            tempPath: '{{_testRoot}}'
            databasePath: lxns-token-store-test.db
            lxns:
              oauth:
                clientId: '{{clientId}}'
            """);
        ConfigurationManager.SetConfigFilePath(configPath);
    }

    private static void SeedAuthRow(
        long qq,
        string accessToken,
        string refreshToken,
        DateTimeOffset updatedAt,
        DateTimeOffset expiresAt)
    {
        using var realm = BotDbContext.OpenRealm();
        var tr = realm.BeginWrite();
        var row = realm.All<LxnsAuthToken>().FirstOrDefault(x => x.Qq == qq)
                  ?? realm.AddWithAutoId(new LxnsAuthToken { Qq = qq });
        row.AccessToken = accessToken;
        row.RefreshToken = refreshToken;
        row.UpdatedAt = updatedAt;
        row.ExpiresAt = expiresAt;
        tr.Commit();
    }

    private void MockRefresh(string accessToken, string refreshToken, int expiresIn = 3600)
    {
        _http.ForCallsTo(RefreshUrl).RespondWithJson(new
        {
            access_token = accessToken,
            refresh_token = refreshToken,
            expires_in = expiresIn
        });
    }

    private sealed class FakeTimeProvider(DateTimeOffset utcNow) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => utcNow;
    }
}
