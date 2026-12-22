using System;
using System.Collections.Generic;
using System.Dynamic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Threading.Tasks;
using Flurl.Http.Testing;
using Marisa.Configuration;
using Marisa.Plugin.Shared.Chunithm;
using Marisa.Plugin.Shared.Chunithm.DataFetcher;
using Marisa.Plugin.Shared.Lxns;
using Marisa.Plugin.Shared.Util.SongDb;
using NUnit.Framework;

namespace Marisa.Plugin.Test;

[TestFixture]
[NonParallelizable]
public class ChunithmLxnsDataFetcherTest
{
    private const string RefreshUrl = "https://maimai.lxns.net/api/v0/oauth/token";
    private const string ScoresUrl = "https://maimai.lxns.net/api/v0/user/chunithm/player/scores";
    private const string PlayerUrl = "https://maimai.lxns.net/api/v0/user/chunithm/player";
    private const long Qq = 51001;

    private string _testRoot = null!;
    private string _sourceConfig = null!;

    [SetUp]
    public void SetUp()
    {
        _testRoot = Path.Combine(Path.GetTempPath(), nameof(ChunithmLxnsDataFetcherTest), Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_testRoot);
        _sourceConfig = Path.GetFullPath(Path.Combine(TestContext.CurrentContext.TestDirectory, "../../../..", "Marisa.StartUp/config.yaml"));
        var configPath = Path.Combine(_testRoot, "config.yaml");
        File.WriteAllText(configPath, $$"""
            tempPath: '{{_testRoot}}'
            databasePath: chunithm-lxns-test.db
            lxns:
              oauth:
                clientId: test-client
            """);
        ConfigurationManager.SetConfigFilePath(configPath);
    }

    [TearDown]
    public void TearDown()
    {
        ConfigurationManager.SetConfigFilePath(_sourceConfig);
        if (Directory.Exists(_testRoot))
        {
            Directory.Delete(_testRoot, true);
        }
    }

    [Test]
    public void BuildRating_Should_Split_OAuth_Scores_By_Current_Versions()
    {
        var songs = new[]
        {
            CreateSong(1, "old", "CHUNITHM A"),
            CreateSong(2, "new-one", "CHUNITHM B"),
            CreateSong(3, "new-two", "CHUNITHM C")
        };
        var fetcher = new TestLxnsDataFetcher(new SongDb<ChunithmSong>("", "", () => songs.ToList()), songs);
        var scores = new Dictionary<(long Id, int LevelIdx), ChunithmScore>
        {
            [(1, 0)] = CreateScore(1, "old", 1000000),
            [(2, 0)] = CreateScore(2, "new-one", 1000000),
            [(3, 0)] = CreateScore(3, "new-two", 1000000)
        };
        var method = typeof(LxnsDataFetcher).GetMethod("BuildRating", BindingFlags.NonPublic | BindingFlags.Instance);
        var newest = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "CHUNITHM B", "CHUNITHM C" };

        var rating = (ChunithmRating)method!.Invoke(fetcher, [scores, "tester", newest])!;

        Assert.Multiple(() =>
        {
            Assert.That(rating.Username, Is.EqualTo("tester"));
            Assert.That(rating.Records.Best.Select(x => x.Id), Is.EqualTo(new[] { 1L }));
            Assert.That(rating.Records.Recent.Select(x => x.Id), Is.EquivalentTo(new[] { 2L, 3L }));
        });
    }

    [Test]
    public void SharedSongListAttachesWorldsEndByOriginId()
    {
        using var reset = ChunithmVersusModelTest.UseNationalSongs(null);
        using var http = new HttpTest();
        http.RespondWithJson(new
        {
            versions = new[] { new { version = 10000, title = "CHUNITHM" } },
            songs = new[]
            {
                Song(1, "song-1", Enumerable.Range(0, 4).Select(d => (object)new { difficulty = d, level = "14", level_value = 14.0, note_designer = "c", notes = new { total = 1000 } }).ToArray()),
                Song(8020, "song-1", [WorldsEnd(1, "狂")]),
                Song(8030, "we-only", [WorldsEnd(99, "改")])
            }
        });

        var songs = LxnsDataFetcher.GetSharedSongList();
        var song = songs.Single(s => s.Id == 1);
        var weOnly = songs.Single(s => s.Id == 99);
        Assert.Multiple(() =>
        {
            Assert.That(song.DiffNames, Is.EqualTo(new[] { "BASIC", "ADVANCED", "EXPERT", "MASTER", "WORLD'S END" }));
            Assert.That((song.Levels[4], song.ChartName[4], song.MaxCombo[4]), Is.EqualTo(("狂", "8020", 3000L)));
            Assert.That((weOnly.Title, weOnly.Version), Is.EqualTo(("we-only", "CHUNITHM")));
            Assert.That(weOnly.DiffNames, Is.EqualTo(new[] { "WORLD'S END" }));
            Assert.That(ChunithmVersusCatalog.WorldsEndCharts(songs).Keys, Is.EquivalentTo(new long[] { 8020, 8030 }));
            Assert.That(ChunithmVersusCatalog.StandardCharts(songs).Select(chart => chart.Id).Distinct(), Is.EqualTo(new long[] { 1 }));
        });
        return;

        object Song(long id, string title, object[] difficulties) =>
            new { id, title, artist = "artist", genre = "原创", version = 10000, bpm = 200, difficulties };

        object WorldsEnd(long origin, string kanji) =>
            new { difficulty = 5, level = "0", level_value = 0, note_designer = "we", origin_id = origin, kanji, notes = new { total = 3000 } };
    }

    [Test]
    public async Task GetScores_When401_RefreshesTokenRetriesOnceAndSucceeds()
    {
        using var http = new HttpTest();
        LxnsTokenStore.SaveToken(Qq, "access-stale", "refresh-1", 3600);

        http.ForCallsTo(ScoresUrl).WithHeader("Authorization", "Bearer access-stale")
            .RespondWithJson(new { message = "unauthorized" }, 401);
        http.ForCallsTo(RefreshUrl).RespondWithJson(new
        {
            access_token = "access-fresh",
            refresh_token = "refresh-2",
            expires_in = 3600
        });
        http.ForCallsTo(ScoresUrl).WithHeader("Authorization", "Bearer access-fresh")
            .RespondWithJson(new
            {
                data = new[]
                {
                    new { id = 1, song_name = "test-song", level_index = 0, level = "14", score = 1005000 }
                }
            });

        var fetcher = CreateTestFetcher();
        var scores = await fetcher.GetScores(new ResolvedPlayer(Qq, null, true, fetcher));

        Assert.That(scores, Has.Count.EqualTo(1));
        Assert.That(scores[(1L, 0)].Achievement, Is.EqualTo(1005000));
        http.ShouldHaveCalled(RefreshUrl).Times(1);
        http.ShouldHaveCalled(ScoresUrl).Times(2);

        var stored = LxnsTokenStore.GetToken(Qq);
        Assert.That(stored!.AccessToken, Is.EqualTo("access-fresh"));
        Assert.That(stored.RefreshToken, Is.EqualTo("refresh-2"));
    }

    [Test]
    public async Task GetScores_And_TestOAuthToken_When403_DoNotClearTokenOrRetry()
    {
        using var http = new HttpTest();
        LxnsTokenStore.SaveToken(Qq, "access-valid", "refresh-1", 3600);

        http.ForCallsTo(ScoresUrl).RespondWithJson(new { message = "privacy restricted" }, 403);
        http.ForCallsTo(PlayerUrl).RespondWithJson(new { message = "forbidden" }, 403);

        var fetcher = CreateTestFetcher();
        var ex = Assert.ThrowsAsync<HttpRequestException>(
            () => fetcher.GetScores(new ResolvedPlayer(Qq, null, true, fetcher)));

        Assert.That(ex!.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
        http.ShouldHaveCalled(ScoresUrl).Times(1);
        http.ShouldNotHaveCalled(RefreshUrl);

        var afterScores = LxnsTokenStore.GetToken(Qq);
        Assert.That(afterScores, Is.Not.Null);
        Assert.That(afterScores!.AccessToken, Is.EqualTo("access-valid"), "403 绝不能清掉 access_token");
        Assert.That(afterScores.RefreshToken, Is.EqualTo("refresh-1"));

        var testOk = await fetcher.TestOAuthToken(Qq);
        Assert.That(testOk, Is.False);
        http.ShouldHaveCalled(PlayerUrl).Times(1);
        http.ShouldNotHaveCalled(RefreshUrl);
        Assert.That(LxnsTokenStore.GetToken(Qq)?.AccessToken, Is.EqualTo("access-valid"), "TestOAuthToken 遇到 403 也不得清票");
    }

    [Test]
    public void GetScores_WhenNonJsonErrorBody_DoesNotThrowJsonException()
    {
        using var http = new HttpTest();
        LxnsTokenStore.SaveToken(Qq, "access-valid", "refresh-1", 3600);

        http.ForCallsTo(ScoresUrl).RespondWith("<html><body>400 Bad Request</body></html>", 400);

        var fetcher = CreateTestFetcher();
        var ex = Assert.ThrowsAsync<HttpRequestException>(
            () => fetcher.GetScores(new ResolvedPlayer(Qq, null, true, fetcher)));

        Assert.That(ex!.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
        Assert.That(ex.Message, Does.Contain("Unknown error"));
    }

    [Test]
    public void GetScores_When5xxOnApiOrRefresh_DoesNotMisreportAuthExpiredAndKeepsToken()
    {
        using var http = new HttpTest();
        var fetcher = CreateTestFetcher();

        // 1) API 返回 502 HTML
        LxnsTokenStore.SaveToken(Qq, "access-valid", "refresh-1", 3600);
        http.ForCallsTo(ScoresUrl).RespondWith("<html>502 Bad Gateway</html>", 502);

        var apiEx = Assert.ThrowsAsync<HttpRequestException>(
            () => fetcher.GetScores(new ResolvedPlayer(Qq, null, true, fetcher)));
        Assert.That(apiEx!.StatusCode, Is.EqualTo(HttpStatusCode.BadGateway));
        Assert.That(apiEx.Message, Does.Not.Contain("授权已失效"));
        Assert.That(apiEx.Message, Does.Contain("暂不可用"));
        Assert.That(LxnsTokenStore.GetToken(Qq)?.RefreshToken, Is.EqualTo("refresh-1"));

        // 2) 刷新令牌阶段返回 503
        LxnsTokenStore.SaveToken(Qq, "access-expired", "refresh-1", -600);
        http.ForCallsTo(RefreshUrl).RespondWith("<html>503 Service Unavailable</html>", 503);

        var refreshEx = Assert.ThrowsAsync<HttpRequestException>(
            () => fetcher.GetScores(new ResolvedPlayer(Qq, null, true, fetcher)));
        Assert.That(refreshEx!.Message, Does.Not.Contain("授权已失效"));
        Assert.That(refreshEx.Message, Does.Contain("暂不可用"));
        Assert.That(LxnsTokenStore.GetToken(Qq)?.RefreshToken, Is.EqualTo("refresh-1"));
    }

    [Test]
    public async Task TestOAuthToken_When401_RefreshesAndRetriesOnce()
    {
        using var http = new HttpTest();
        LxnsTokenStore.SaveToken(Qq, "access-stale", "refresh-1", 3600);

        http.ForCallsTo(PlayerUrl).WithHeader("Authorization", "Bearer access-stale")
            .RespondWithJson(new { message = "unauthorized" }, 401);
        http.ForCallsTo(RefreshUrl).RespondWithJson(new
        {
            access_token = "access-fresh",
            refresh_token = "refresh-2",
            expires_in = 3600
        });
        http.ForCallsTo(PlayerUrl).WithHeader("Authorization", "Bearer access-fresh")
            .RespondWithJson(new { data = new { name = "player" } }, 200);

        var fetcher = CreateTestFetcher();
        var valid = await fetcher.TestOAuthToken(Qq);

        Assert.That(valid, Is.True);
        http.ShouldHaveCalled(RefreshUrl).Times(1);
        http.ShouldHaveCalled(PlayerUrl).Times(2);
    }

    private static TestLxnsDataFetcher CreateTestFetcher()
    {
        var songs = new[] { CreateSong(1, "test-song", "CHUNITHM A") };
        return new TestLxnsDataFetcher(new SongDb<ChunithmSong>("", "", () => songs.ToList()), songs);
    }

    private static ChunithmSong CreateSong(long id, string title, string version)
    {
        dynamic song = new ExpandoObject();
        song.Id = id;
        song.Title = title;
        song.Artist = "artist";
        song.Genre = "genre";
        song.Version = version;

        dynamic beatmap = new ExpandoObject();
        beatmap.Constant = 14.0;
        beatmap.Charter = "-";
        beatmap.LevelStr = "14";
        beatmap.LevelName = "MASTER";
        beatmap.ChartName = "";
        beatmap.Bpm = "200";
        beatmap.MaxCombo = 1000;
        song.Beatmaps = new[] { beatmap };
        return new ChunithmSong(song);
    }

    private static ChunithmScore CreateScore(long id, string title, int achievement) => new()
    {
        Id = id,
        Title = title,
        LevelIndex = 0,
        Achievement = achievement,
        Constant = 14.0m,
        Level = "14",
        LevelLabel = "MASTER",
        Fc = string.Empty
    };

    private sealed class TestLxnsDataFetcher(
        SongDb<ChunithmSong> songDb,
        IReadOnlyList<ChunithmSong> songs) : LxnsDataFetcher(songDb)
    {
        public override List<ChunithmSong> GetSongList() => songs.ToList();
    }
}
