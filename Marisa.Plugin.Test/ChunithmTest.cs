using System;
using System.IO;
using Flurl.Http.Testing;
using Marisa.Plugin.Shared.Chunithm;
using Marisa.Plugin.Shared.Chunithm.DataFetcher;
using Marisa.Configuration;
using Marisa.Plugin.Shared.Util.SongDb;
using NUnit.Framework;

namespace Marisa.Plugin.Test;

public class ChunithmTest
{
    private Chunithm.Chunithm _chunithm = null!;
    private SongDb<ChunithmSong> _songDb = null!;
    private HttpTest? _offline;

    [SetUp]
    public void SetUp()
    {
        var configPath = Path.Join(Directory.GetParent(Environment.CurrentDirectory)!.Parent!.Parent!.Parent!.ToString(), "Marisa.StartUp", "config.yaml");
        ConfigurationManager.SetConfigFilePath(configPath);

        _chunithm = new Chunithm.Chunithm();
        _songDb   = _chunithm.SongDb;

        if (TestContext.Parameters.Get("ChunithmOffline", false))
        {
            _offline = new HttpTest();
            var chart = new { enabled = true, constant = 14.0, charter = "-", level = "14" };
            _offline.ForCallsTo("*/chunithm/song-list").RespondWithJson(new[]
            {
                new
                {
                    musicID = 2816, title = "Fixture", artist = "Test", genre = "ORIGINAL", from = "CHUNITHM XVERSE",
                    charts = new { basic = chart, advanced = chart, expert = chart, master = chart,
                        ultima = new { enabled = false }, worldsend = new { enabled = false } }
                }
            });
            _offline.ForCallsTo("*/chunithm/filtered-info").RespondWithJson(new[]
            {
                new { musicId = 2816, levelIndex = 3, score = 1_009_000, judgeStatus = "alljustice", chainStatus = "" }
            });
        }
    }

    [Test]
    [TestCase(101_0000, 14.9, 17.05)]
    [TestCase(100_7777, 14.9, 16.92)]
    [TestCase(100_6666, 14.9, 16.73)]
    [TestCase(100_3333, 14.9, 16.23)]
    [TestCase(97_5555, 14.9, 14.92)]
    [TestCase(97_2570, 13.5, 13.35)]
    [TestCase(92_5555, 14.9, 11.93)]
    [TestCase(92_2222, 14.9, 11.67)]
    [TestCase(88_8888, 14.9, 9.34)]
    [TestCase(66_6666, 14.9, 2.74)]
    [TestCase(44_4444, 14.9, 0)]
    public void Rating_Calculator(int ach, decimal constant, double expected)
    {
        var actual = ChunithmSong.Ra(ach, constant);
        Assert.AreEqual(expected, actual);
    }


    [Test]
    [TestCase(14.9, 923456, 923500)]
    [TestCase(14.9, 500000, 500607)]
    [TestCase(14.9, 0, 500607)]
    public void Binary_Search_NextRa(decimal constant, int ach, int nextAch)
    {
        var actual = ChunithmSong.NextRa(ach, constant);
        Assert.AreEqual(nextAch, actual);
    }

    [Test]
    [TestCase(920759985)]
    [TestCase(2661036521)]
    public void Should_Fetch_Scores_From_Louis(long qq)
    {
        var fetcher = new LouisDataFetcher(_songDb);
        Assert.DoesNotThrowAsync(async () =>
        {
            var scores = await fetcher.ReqScores(new
            {
                qq
            });
            if (_offline != null) Assert.That(scores[(2816, 3)].Achievement, Is.EqualTo(1_009_000));
        });
    }

    [TearDown]
    public void TearDown()
    {
        _offline?.Dispose();
        new LouisDataFetcher(_songDb).Reset();
    }

    [Test]
    public void GetSongList_Should_Return_Songs()
    {
        var fetcher = new LouisDataFetcher(_songDb);
        var songs = fetcher.GetSongList();

        Assert.That(songs, Is.Not.Null);
        Assert.That(songs, Is.Not.Empty);

        var first = songs[0];
        Assert.Multiple(() =>
        {
            Assert.That(first.Id, Is.GreaterThan(0));
            Assert.That(first.Title, Is.Not.Empty);
            Assert.That(first.Artist, Is.Not.Empty);
            Assert.That(first.Genre, Is.Not.Empty);
            Assert.That(first.Version, Is.Not.Empty);
            Assert.That(first.Constants, Is.Not.Empty);
            Assert.That(first.Levels, Is.Not.Empty);
            Assert.That(first.DiffNames, Is.Not.Empty);
            Assert.That(first.Constants.Count, Is.EqualTo(first.Levels.Count));
            Assert.That(first.Constants.Count, Is.EqualTo(first.DiffNames.Count));
        });
    }

    [Test]
    public void GetSongList_Should_Cache_Result()
    {
        var fetcher1 = new LouisDataFetcher(_songDb);
        var songs1 = fetcher1.GetSongList();

        var fetcher2 = new LouisDataFetcher(_songDb);
        var songs2 = fetcher2.GetSongList();

        Assert.That(songs2, Is.SameAs(songs1));
    }

    [Test]
    public void GetSongList_Should_Refresh_After_Reset()
    {
        var fetcher = new LouisDataFetcher(_songDb);
        var songs1 = fetcher.GetSongList();

        fetcher.Reset();

        var songs2 = fetcher.GetSongList();
        Assert.That(songs2, Is.Not.SameAs(songs1));
    }
}
