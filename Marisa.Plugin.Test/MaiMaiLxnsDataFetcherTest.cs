using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Threading.Tasks;
using Flurl.Http.Testing;
using Marisa.Configuration;
using Marisa.Plugin.Shared.Lxns;
using Marisa.Plugin.Shared.MaiMaiDx;
using Marisa.Plugin.Shared.MaiMaiDx.DataFetcher;
using Marisa.Plugin.Shared.Util.SongDb;
using NUnit.Framework;

namespace Marisa.Plugin.Test;

[TestFixture]
[NonParallelizable]
public class MaiMaiLxnsDataFetcherTest
{
    private const string RefreshUrl = "https://maimai.lxns.net/api/v0/oauth/token";
    private const string ScoresUrl = "https://maimai.lxns.net/api/v0/user/maimai/player/scores";
    private const string PlayerUrl = "https://maimai.lxns.net/api/v0/user/maimai/player";
    private const string TrendUrl = "https://maimai.lxns.net/api/v0/user/maimai/player/trend*";
    private const long Qq = 61001;

    private string _testRoot = null!;
    private string _sourceConfig = null!;
    private HttpTest _http = null!;

    [SetUp]
    public void SetUp()
    {
        _testRoot = Path.Combine(Path.GetTempPath(), nameof(MaiMaiLxnsDataFetcherTest), Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_testRoot);
        _sourceConfig = Path.GetFullPath(Path.Combine(TestContext.CurrentContext.TestDirectory, "../../../..", "Marisa.StartUp/config.yaml"));
        var configPath = Path.Combine(_testRoot, "config.yaml");
        File.WriteAllText(configPath, $$"""
            tempPath: '{{_testRoot}}'
            databasePath: maimai-lxns-test.db
            lxns:
              devToken: test-dev-token
              oauth:
                clientId: test-client
            """);
        ConfigurationManager.SetConfigFilePath(configPath);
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
    public async Task GetScores_When401_RefreshesTokenRetriesOnceAndSucceeds()
    {
        LxnsTokenStore.SaveToken(Qq, "access-stale", "refresh-1", 3600);

        _http.ForCallsTo(ScoresUrl).WithHeader("Authorization", "Bearer access-stale")
            .RespondWithJson(new { message = "token expired" }, 401);
        _http.ForCallsTo(RefreshUrl).RespondWithJson(new
        {
            access_token = "access-fresh",
            refresh_token = "refresh-2",
            expires_in = 3600
        });
        _http.ForCallsTo(ScoresUrl).WithHeader("Authorization", "Bearer access-fresh")
            .RespondWithJson(new
            {
                data = new[]
                {
                    new { id = 100, type = "standard", song_name = "song-100", level_index = 3, level = "14", achievements = 100.5 }
                }
            });
        _http.ForCallsTo(PlayerUrl).WithHeader("Authorization", "Bearer access-fresh")
            .RespondWithJson(new { data = new { name = "maimai-player" } });

        var fetcher = CreateFetcher();
        var (nickname, scores) = await fetcher.GetScores(new ResolvedPlayer(Qq, null, true, fetcher));

        Assert.That(nickname, Is.EqualTo("maimai-player"));
        Assert.That(scores, Has.Count.EqualTo(1));
        Assert.That(scores[(100L, 3)].Achievement, Is.EqualTo(100.5));
        _http.ShouldHaveCalled(RefreshUrl).Times(1);
        _http.ShouldHaveCalled(ScoresUrl).Times(2);

        var stored = LxnsTokenStore.GetToken(Qq);
        Assert.That(stored!.AccessToken, Is.EqualTo("access-fresh"));
        Assert.That(stored.RefreshToken, Is.EqualTo("refresh-2"));
    }

    [Test]
    public async Task GetScores_And_TestOAuthToken_When403_DoNotClearTokenOrRetry()
    {
        LxnsTokenStore.SaveToken(Qq, "access-valid", "refresh-1", 3600);

        _http.ForCallsTo(ScoresUrl).RespondWithJson(new { message = "forbidden" }, 403);
        _http.ForCallsTo(PlayerUrl).RespondWithJson(new { message = "forbidden" }, 403);

        var fetcher = CreateFetcher();
        var ex = Assert.CatchAsync<HttpRequestException>(
            () => fetcher.GetScores(new ResolvedPlayer(Qq, null, true, fetcher)));

        Assert.That(ex!.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
        _http.ShouldHaveCalled(ScoresUrl).Times(1);
        _http.ShouldNotHaveCalled(RefreshUrl);
        Assert.That(LxnsTokenStore.GetToken(Qq)?.AccessToken, Is.EqualTo("access-valid"));

        var ok = await fetcher.TestOAuthToken(Qq);
        Assert.That(ok, Is.False);
        _http.ShouldHaveCalled(PlayerUrl).Times(1);
        _http.ShouldNotHaveCalled(RefreshUrl);
        Assert.That(LxnsTokenStore.GetToken(Qq)?.AccessToken, Is.EqualTo("access-valid"));
    }

    [Test]
    public void GetScores_WhenNonJsonErrorBody_DoesNotThrowJsonException()
    {
        LxnsTokenStore.SaveToken(Qq, "access-valid", "refresh-1", 3600);
        _http.ForCallsTo(ScoresUrl).RespondWith("<html><body>Bad Gateway</body></html>", 400);

        var fetcher = CreateFetcher();
        var ex = Assert.CatchAsync<HttpRequestException>(
            () => fetcher.GetScores(new ResolvedPlayer(Qq, null, true, fetcher)));

        Assert.That(ex!.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
        Assert.That(ex.Message, Does.Contain("Unknown error"));
    }

    [Test]
    public void GetScores_When5xxOnApiOrRefresh_DoesNotMisreportAuthExpiredAndKeepsToken()
    {
        var fetcher = CreateFetcher();

        // 1) API 502 HTML
        LxnsTokenStore.SaveToken(Qq, "access-valid", "refresh-1", 3600);
        _http.ForCallsTo(ScoresUrl).RespondWith("<html>502 Bad Gateway</html>", 502);

        var apiEx = Assert.CatchAsync<HttpRequestException>(
            () => fetcher.GetScores(new ResolvedPlayer(Qq, null, true, fetcher)));
        Assert.That(apiEx!.StatusCode, Is.EqualTo(HttpStatusCode.BadGateway));
        Assert.That(apiEx.Message, Does.Not.Contain("授权已失效"));
        Assert.That(apiEx.Message, Does.Contain("暂不可用"));
        Assert.That(LxnsTokenStore.GetToken(Qq)?.RefreshToken, Is.EqualTo("refresh-1"));

        // 2) Refresh 500
        LxnsTokenStore.SaveToken(Qq, "access-expired", "refresh-1", -600);
        _http.ForCallsTo(RefreshUrl).RespondWith("<html>500 Internal Server Error</html>", 500);

        var refreshEx = Assert.CatchAsync<HttpRequestException>(
            () => fetcher.GetScores(new ResolvedPlayer(Qq, null, true, fetcher)));
        Assert.That(refreshEx!.Message, Does.Not.Contain("授权已失效"));
        Assert.That(refreshEx.Message, Does.Contain("暂不可用"));
        Assert.That(LxnsTokenStore.GetToken(Qq)?.RefreshToken, Is.EqualTo("refresh-1"));
    }

    [Test]
    public void GetScores_WhenRefreshRejectedInvalidGrant_ReportsAuthExpiredAndRemovesAuth()
    {
        var fetcher = CreateFetcher();
        LxnsTokenStore.SaveToken(Qq, "access-expired", "refresh-revoked", -600);
        _http.ForCallsTo(RefreshUrl)
            .RespondWithJson(new { error = "invalid_grant", error_description = "revoked" }, 400);

        var revokedEx = Assert.CatchAsync<HttpRequestException>(
            () => fetcher.GetScores(new ResolvedPlayer(Qq, null, true, fetcher)));
        Assert.That(revokedEx!.Message, Does.Contain("授权已失效"));
        Assert.That(LxnsTokenStore.GetToken(Qq), Is.Null);
    }

    [Test]
    public async Task YearSummaryFetcher_When401_RefreshesAndRetriesOnce_When403_KeepsToken()
    {
        // 401 -> 自动刷新重试成功
        LxnsTokenStore.SaveToken(Qq, "access-stale", "refresh-1", 3600);
        _http.ForCallsTo(PlayerUrl).WithHeader("Authorization", "Bearer access-stale")
            .RespondWithJson(new { message = "expired" }, 401);
        _http.ForCallsTo(RefreshUrl).RespondWithJson(new
        {
            access_token = "access-fresh",
            refresh_token = "refresh-2",
            expires_in = 3600
        });
        _http.ForCallsTo(PlayerUrl).WithHeader("Authorization", "Bearer access-fresh")
            .RespondWithJson(new { data = new { name = "ys-player", rating = 15200 } });
        _http.ForCallsTo(TrendUrl).WithHeader("Authorization", "Bearer access-fresh")
            .RespondWithJson(new { data = Array.Empty<object>() });

        var (profile, _) = await LxnsYearSummaryFetcher.TryFetchForQqAsync(Qq);
        Assert.That(profile, Is.Not.Null);
        Assert.That(profile!.Nickname, Is.EqualTo("ys-player"));
        _http.ShouldHaveCalled(RefreshUrl).Times(1);

        // 403 -> 不清票不重试，安全回落
        const long qq403 = 61002;
        LxnsTokenStore.SaveToken(qq403, "access-403", "refresh-403", 3600);
        _http.ForCallsTo(PlayerUrl).WithHeader("Authorization", "Bearer access-403")
            .RespondWithJson(new { message = "forbidden" }, 403);
        _http.ForCallsTo($"https://maimai.lxns.net/api/v0/maimai/player/qq/{qq403}")
            .RespondWithJson(new { message = "not found" }, 404);

        var (profile403, _) = await LxnsYearSummaryFetcher.TryFetchForQqAsync(qq403);
        Assert.That(profile403, Is.Null);
        Assert.That(LxnsTokenStore.GetToken(qq403)?.AccessToken, Is.EqualTo("access-403"));
        _http.ShouldHaveCalled(RefreshUrl).Times(1);
    }

    private static LxnsDataFetcher CreateFetcher() =>
        new(new SongDb<MaiMaiSong>("", "", () => new List<MaiMaiSong>()));
}
