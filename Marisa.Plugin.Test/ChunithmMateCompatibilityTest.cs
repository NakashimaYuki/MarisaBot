using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using Flurl.Http.Testing;
using Marisa.Plugin.Chunithm;
using Marisa.Plugin.Shared.Chunithm;
using Marisa.Plugin.Shared.Chunithm.DataFetcher;
using Marisa.Plugin.Shared.Interface;
using Marisa.Plugin.Shared.MaiMaiDx;
using Marisa.Plugin.Shared.Util;
using Marisa.Plugin.Shared.Util.SongDb;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using static Marisa.Plugin.Test.ChunithmVersusModelTest;
using Chu = Marisa.Plugin.Chunithm.Chunithm;
using Guess = Marisa.Plugin.Game.Game;

namespace Marisa.Plugin.Test;

[NonParallelizable]
public class ChunithmMateCompatibilityTest
{
    private List<ChunithmSong> _local = null!;

    [OneTimeSetUp]
    public void LoadCatalog()
    {
        var file = Path.Combine(TestContext.CurrentContext.TestDirectory, "../../../..",
            "Marisa.Frontend/public/assets/chunithm/SongInfo.json");
        _local = Chu.LoadLocalSongInfo(file);
        Assert.That(_local, Has.Count.EqualTo(1723));
    }

    [Test]
    public void Friberg_AllStandardSongsRecognizeTheirOwnVersion()
    {
        var songs = _local.Where(s => s.DiffNames.Contains("MASTER")).ToList();
        Assert.That(songs, Has.Count.EqualTo(1713));
        var wrong = songs.Where(s => (string?)JObject.FromObject(Guess.CompareRow(s, s))["Version"]!["Status"] != "correct");
        Assert.That(wrong.Select(s => s.Id), Is.Empty);
    }

    [TestCase("CHUNITHM X-VERSE", " chunithm  xverse ", "X-VERSE", "correct", "")]
    [TestCase("CHUNITHM X-VERSE-X", "CHUNITHM XVERSEX", "X-VERSE-X", "correct", "")]
    [TestCase("CHUNITHM XVERSE", "CHUNITHM X-VERSE-X", "XVERSE", "near", "→")]
    [TestCase("CHUNITHM X-VERSE-X", "CHUNITHM MATE", "X-VERSE-X", "near", "→")]
    [TestCase("CHUNITHM MATE", "CHUNITHM X-VERSE", "MATE", "near", "←")]
    [TestCase("CHUNITHM VERSE", "CHUNITHM MATE", "VERSE", "wrong", "→")]
    [TestCase("CHUNITHM UNKNOWN", "CHUNITHM MATE", "UNKNOWN", "wrong", "")]
    public void Friberg_UsesChronologyAndPreservesDisplay(string guess, string answer, string label, string status, string arrow)
    {
        var result = JObject.FromObject(Guess.CompareVersion(guess, answer));
        Assert.That(((string?)result["Value"], (string?)result["Status"], (string?)result["Arrow"]),
            Is.EqualTo((label, status, arrow)));
    }

    [TestCase("XVERSE", "CHUNITHM X-VERSE", 76)]
    [TestCase("X-VERSE", "CHUNITHM X-VERSE", 76)]
    [TestCase("XVERSEX", "CHUNITHM X-VERSE-X", 106)]
    [TestCase("x-verse-x", "CHUNITHM X-VERSE-X", 106)]
    [TestCase("mate", "CHUNITHM MATE", 82)]
    public void SongVersion_MatchesBothSpellingsAndNegation(string query, string expected, int count)
    {
        var matches = Constraint<ChunithmSong>("version=" + query);
        var excludes = Constraint<ChunithmSong>("version!=" + query);
        var selected = _local.Where(matches).ToList();
        Assert.That(selected, Has.Count.EqualTo(count));
        Assert.That(selected.Select(s => s.Version), Is.All.EqualTo(expected));
        Assert.That(_local.All(s => matches(s) != excludes(s)), Is.True);
        Assert.That(matches(Song(1, version: expected.Replace("-", ""))), Is.True);
    }

    [Test]
    public void OtherGamesRetainSubstringAndHyphenSemantics()
    {
        var sample = Song(1, version: "game X-VERSE-X");
        Assert.That(Constraint<MaiMaiSong>("version=X-VERSE")(sample), Is.True);
        Assert.That(Constraint<MaiMaiSong>("version=XVERSE")(sample), Is.False);
    }

    private static Func<Song, bool> Constraint<T>(string query) where T : Song
    {
        const BindingFlags flags = BindingFlags.NonPublic | BindingFlags.Static;
        var type = typeof(IMarisaPluginWithRetrieve<T>);
        var expressions = type.GetMethod("GetExpressions", flags)!.Invoke(null, [query.AsMemory()]);
        return (Func<Song, bool>)type.GetMethod("GetConstraint", flags)!.Invoke(null, [null, expressions])!;
    }

    [Test]
    public void MixedCatalog_UsesOneBucketPerVersionEvenWithReversedIds()
    {
        var mixed = new[]
        {
            Song(1, version: "CHUNITHM MATE"), Song(2, version: "CHUNITHM XVERSEX"),
            Song(3, version: "CHUNITHM X-VERSE-X"), Song(4, version: "CHUNITHM X-VERSE"),
            Song(5, version: "chunithm  xverse"), Song(6, version: "CHUNITHM VERSE")
        };
        var versions = VersionOrderHelper.BuildVersionList(mixed, s => s.Version, s => s.Id);
        Assert.That(versions, Is.EqualTo(new[] { "CHUNITHM VERSE", "CHUNITHM X-VERSE", "CHUNITHM XVERSEX", "CHUNITHM MATE" }));
        Assert.That(versions.Select(v => mixed.Count(s => DataFetcher.NormalizeVersion(s.Version) == DataFetcher.NormalizeVersion(v))),
            Is.EqualTo(new[] { 1, 2, 2, 1 }));
    }

    [TestCase(false, false)]
    [TestCase(true, false)]
    [TestCase(true, true)]
    public async Task ChatOp_UsesPlayerCatalogForFullAndPublicScores(bool isSelf, bool unavailable)
    {
        var national = NationalSongs();
        var merged = Chu.MergeSongLists(national, _local);
        var db = new SongDb<ChunithmSong>("", "", () => merged);
        using var cached = UseNationalSongs(unavailable ? [] : national);
        var fetcher = new FixedFetcher(db);
        var tools = new ChunithmChatTools(db, new ChunithmPlayerContext(1, isSelf ? [] : [2]), new(),
            (target, ct) => ChunithmChatTools.FetchDatasetFromResolvedPlayerAsync(
                new ResolvedPlayer(target.Qq!.Value, null, target.IsSelf, fetcher), "Lxns", target, db,
                _ => Task.FromResult<IReadOnlySet<string>>(new HashSet<string> { "CHUNITHM XVERSE" }), false, ct));

        var localOp = ChunithmOverPower.ComputePlayerOpSummary(_local, null, 0);
        var control = ChunithmOverPower.ComputePlayerOpSummary(merged, null, 0);
        var nationalOp = ChunithmOpHowTo.Analyze(national, null, 0);
        Assert.That((localOp.MaxOp, localOp.TotalMuCharts), Is.EqualTo((142610.5, 1827)));
        Assert.That(merged.Any(s => s.Id == 3005), Is.True);
        Assert.That(control.MaxOp, Is.GreaterThan(nationalOp.MaxOp));
        Assert.That((nationalOp.MaxOp, nationalOp.TotalMuCharts), Is.EqualTo((172.5, 3)));

        var summary = await tools.GetPlayerScoresAsync(new JObject());
        Assert.That((string?)summary["scope"], Is.EqualTo(isSelf ? "all_scores" : "b50_only"));
        Assert.That((double?)summary["op"]!["max"], Is.EqualTo(nationalOp.MaxOp));
        Assert.That((int?)summary["op"]!["missing_rank_charts"], Is.EqualTo(2));
        Assert.That((int?)summary["rating"]!["n20_count"], Is.EqualTo(1));
    }

    [Test]
    public async Task ChatOp_PrefersFetcherBeforeReadingLocalResources()
    {
        using var cached = UseNationalSongs(NationalSongs());
        var db = new SongDb<ChunithmSong>("", "", () => throw new AssertionException("Unexpected resource fallback"));
        var player = new ResolvedPlayer(1, null, true, new FixedFetcher(db));
        var data = await ChunithmChatTools.FetchDatasetFromResolvedPlayerAsync(player, "Lxns",
            new(1, null, true, "self"), db, _ => Task.FromResult<IReadOnlySet<string>>(new HashSet<string>()),
            false, default);
        Assert.That(data.Catalog.Select(s => s.Id), Is.EquivalentTo(new long[] { 24, 242, 2816 }));
    }

    [Test]
    public async Task AllNet_UsesOfficialVersionsThenNationalCatalogAndNeverInfersFromLocalResources()
    {
        var national = NationalSongs();
        var merged = Chu.MergeSongLists(national, _local);
        using var cached = UseNationalSongs(national);
        var db = new SongDb<ChunithmSong>("", "", () => merged);
        var reset = new LxnsDataFetcher(db);
        var allNet = new AllNetBasedNetDataFetcher(db, "", "", "", "");
        Assert.That(allNet.GetSongList().Select(s => s.Id), Is.EquivalentTo(national.Select(s => s.Id)));
        Assert.That(DataFetcher.StatisticsCatalog(_local), Is.SameAs(_local));
        Assert.That(AllNetBasedNetDataFetcher.ResolveNewestVersionsFallback(merged), Is.EquivalentTo(new[] { "CHUNITHM XVERSE" }));
        Assert.That(AllNetBasedNetDataFetcher.ResolveNewestVersionsFallback(_local), Is.Empty);
        Assert.That(AllNetBasedNetDataFetcher.ResolveNewestVersionsFallback([Song(1, version: "CHUNITHM MATE")]),
            Is.EquivalentTo(new[] { "CHUNITHM MATE" }));

        using var http = new HttpTest();
        http.RespondWith("unavailable", 503).RespondWithJson(new { version = new[] { "CHUNITHM X-VERSE-X" } });
        reset.Reset();
        try
        {
            var outage = await AllNetBasedNetDataFetcher.ResolveNewestVersionsAsync(merged);
            Assert.That(outage, Is.EquivalentTo(new[] { "CHUNITHM XVERSE" }));
            var official = await AllNetBasedNetDataFetcher.ResolveNewestVersionsAsync(merged);
            Assert.That(official, Is.EquivalentTo(new[] { "CHUNITHM XVERSEX" }));
        }
        finally { reset.Reset(); }
    }

    private static List<ChunithmSong> NationalSongs() =>
    [
        Song(24, names: ["BASIC", "ADVANCED", "EXPERT", "MASTER"]),
        Song(242, version: "CHUNITHM PLUS", names: ["WORLD'S END"]),
        Song(2816, version: "CHUNITHM XVERSE")
    ];

    private sealed class FixedFetcher(SongDb<ChunithmSong> db) : LxnsDataFetcher(db)
    {
        public override Task<ChunithmBattleData> GetBattleData(ResolvedPlayer player, IReadOnlyCollection<long>? songIds = null) =>
            Task.FromResult(new ChunithmBattleData("test", new() { [(2816, 3)] = Score(2816, 3, 1_010_000) }));

        public override Task<ChunithmRating> GetRating(ResolvedPlayer player) =>
            Task.FromResult(new ChunithmRating { Records = new Records { Recent = [Score(2816, 3, 1_010_000)] } });
    }
}
