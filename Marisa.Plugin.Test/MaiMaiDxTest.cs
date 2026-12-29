using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Flurl.Http.Testing;
using Marisa.Database;
using Marisa.Database.Entity.Plugin.MaiMaiDx;
using Newtonsoft.Json;
using Marisa.Configuration;
using Marisa.Plugin.Shared.MaiMaiDx;
using Marisa.Plugin.Shared.MaiMaiDx.DataFetcher;
using Marisa.Plugin.Shared.Util.SongDb;
using NUnit.Framework;

namespace Marisa.Plugin.Test;

[NonParallelizable]
public class MaiMaiDxTest
{
    private sealed class LocalAllNet(SongDb<MaiMaiSong> db) : AllNetDataFetcher(db)
    {
        protected override Task<string> FetchNickname(int aimeId) => Task.FromResult("fixture");
    }

    private string _root = null!;
    private HttpTest _http = null!;
    private AllNetDataFetcher _allNet = null!;
    private DivingFishDataFetcher _divingFish = null!;
    private MaiMaiDx.MaiMaiDx _maiMaiDx = null!;
    private SongDb<MaiMaiSong> _songDb = null!;

    [SetUp]
    public void Setup()
    {
        _root = Directory.CreateTempSubdirectory("maimai-plugin-").FullName;
        var configPath = Path.Combine(_root, "fixture.yaml");
        var assets = Path.GetFullPath(Path.Combine(TestContext.CurrentContext.TestDirectory,
            "../../../..", "Marisa.Frontend", "public", "assets"));
        File.WriteAllText(configPath, $$"""
            tempPath: '{{_root}}'
            databasePath: fixture.realm
            resourceRoot: '{{assets}}'
            divingFish:
              devToken: '{{Guid.NewGuid():N}}'
            """);
        ConfigurationManager.SetConfigFilePath(configPath);
        Assert.That(Path.GetFullPath(BotDbContext.DatabasePath), Is.EqualTo(Path.Combine(_root, "fixture.realm")));
        _http = new HttpTest();
        _http.ForCallsTo("*/music_data").RespondWith(File.ReadAllText(Path.Combine(assets, "maimai", "SongInfo.json")));
        _maiMaiDx = new MaiMaiDx.MaiMaiDx();
        _songDb = _maiMaiDx.SongDb;
        _allNet = new LocalAllNet(_songDb);
        _divingFish = new DivingFishDataFetcher(_songDb);
    }


    [TearDown]
    public void Cleanup()
    {
        _http?.Dispose();
        ConfigurationManager.SetConfigFilePath(Path.Combine(TestContext.CurrentContext.TestDirectory, "config.yaml"));
        Directory.Delete(_root, true);
    }

    [Test]
    public void ConstructionDoesNotScheduleIndexBuild()
    {
        Assert.That(Ma2ChartCatalog.Default.Index.CurrentBuild, Is.Null);
        Assert.That(Directory.Exists(Path.Combine(_root, "maimai", "ma2-index")), Is.False);
    }

    [Test]
    public void All_Song_Should_Have_Cover()
    {
        Assert.That(_songDb.SongList, Is.Not.Empty);
        var res = _songDb.SongList.Where(s =>
        {
            var p = Path.Join(ResourceManager.ResourcePath, "cover", s.Id.ToString());
            return !(File.Exists(p + ".jpg") || File.Exists(p + ".png") || File.Exists(p + ".jpeg"));
        });

        Assert.IsEmpty(res);
    }

    [Test]
    public async Task Score_Should_Be_Fetched()
    {
        const long qq = 1;
        using (var realm = BotDbContext.OpenRealm())
            realm.Write(() => realm.Add(new MaiMaiDxBind(qq, 1) { Id = BotDbContext.NextId<MaiMaiDxBind>(realm) }));
        var song = _songDb.SongList.First(s => !s.Info.IsNew && s.Id < 100000 && s.Constants.Count > 3);
        var file = Path.Combine(ConfigurationManager.Configuration.MaiMai.TempPath, "UserMusicData-1.json");
        File.WriteAllText(file, JsonConvert.SerializeObject(new[] { new { song.Id, LevelIndex = 3, Achievement = 100d } }));
        var res = await _allNet.GetRating(new ResolvedPlayer(qq, null, true, _allNet));

        Assert.That(res.Rating > 0);
    }

    [Test]
    public async Task DivingFish_Should_Fetch_Rating_By_Username_When_DevToken_Configured()
    {
        var scores = _songDb.SongList.Where(s => s.Id < 100000 && s.Constants.Count > 3)
            .GroupBy(s => s.Info.IsNew).SelectMany(g => g.Take(40)).Select(s => new
            {
                song_id = s.Id, level_index = 3, achievements = 100d, ds = s.Constants[3], fc = "", fs = ""
            }).ToList();
        _http.ForCallsTo("*/dev/player/records*").RespondWithJson(new { nickname = "fixture", records = scores });
        var res = await _divingFish.GetRating(new ResolvedPlayer(1, "fixture", false, _divingFish));
        _http.ShouldHaveCalled("*/dev/player/records*").WithQueryParam("username", "fixture")
            .WithHeader("Developer-Token", ConfigurationManager.Configuration.DivingFish.DevToken).Times(1);
        Assert.Multiple(() =>
        {
            Assert.That(res.Nickname, Is.Not.Empty);
            Assert.That(res.OldScores, Is.Not.Empty);
            Assert.That(res.Rating, Is.GreaterThan(0));
            Assert.That(res.OldScores.Count, Is.LessThanOrEqualTo(35));
            Assert.That(res.NewScores.Count, Is.LessThanOrEqualTo(15));
            Assert.That(res.OldScores, Is.All.Matches<SongScore>(x => _songDb.SongIndexer[x.Id].Info.IsNew == false));
            Assert.That(res.NewScores, Is.All.Matches<SongScore>(x => _songDb.SongIndexer[x.Id].Info.IsNew));
            Assert.That(res.OldScores, Is.Ordered.Descending.By(nameof(SongScore.Rating)).Then.Descending.By(nameof(SongScore.Id)));
            Assert.That(res.NewScores, Is.Ordered.Descending.By(nameof(SongScore.Rating)).Then.Descending.By(nameof(SongScore.Id)));
        });
    }
}
