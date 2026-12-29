using System;
using System.Collections.Generic;
using System.Dynamic;
using System.IO;
using System.Linq;
using Marisa.Plugin.Shared.MaiMaiDx;
using Newtonsoft.Json;
using NUnit.Framework;

namespace Marisa.Plugin.Test;

public class MaiMaiDxScopeTest
{
    [TestCase("真", "3")]
    [TestCase("真代", "3")]
    [TestCase("彩", "3")]
    [TestCase("彩代", "3")]
    [TestCase("舞", "3,4")]
    [TestCase("东方", "3,4")]
    [TestCase("宴会场", "0,1,2,3,4")]
    [TestCase("14+", "0,1,2,3,4")]
    [TestCase("14.0", "0,1,2,3,4")]
    [TestCase("彩代14+", "0,1,2,3,4")]
    [TestCase("彩代东方14+EXP/MST", "2,3")]
    [TestCase("彩代红谱-白谱", "2,3,4")]
    [TestCase("彩代14.0-14.5红谱紫谱", "2,3")]
    public void Scope_Uses_Completion_Table_Difficulty_Defaults(string text, string expectedLevels)
    {
        var query = Parse(text);
        Assert.That(string.Join(',', query.LevelIdxes), Is.EqualTo(expectedLevels));
    }

    [Test]
    public void Scope_Accepts_All_Existing_Version_Aliases()
    {
        foreach (var (alias, versions) in PlateData.PlateVersionMap)
        {
            foreach (var text in new[] { alias, alias + "代" })
            {
                var query = Parse(text);
                var plate = query.Selectors.OfType<PlateData.Selector.Plate>().Single();
                Assert.That(plate.Versions, Is.EqualTo(versions), text);
            }
        }
    }

    [TestCase("14.0-14.5")]
    [TestCase("14.0 - 14.5")]
    [TestCase("14.0～14.5")]
    [TestCase("14.0~14.5")]
    [TestCase("14.0至14.5")]
    [TestCase("定数14.0－14.5")]
    public void Scope_Accepts_Constant_Ranges(string text)
    {
        var range = Parse(text).Selectors.OfType<PlateData.Selector.ConstantRange>().Single();
        Assert.That(range.Minimum, Is.EqualTo(14.0));
        Assert.That(range.Maximum, Is.EqualTo(14.5));
    }

    [TestCase("")]
    [TestCase("MASTER")]
    [TestCase("紫谱")]
    [TestCase("EXP/MST")]
    [TestCase("彩代SSS")]
    [TestCase("彩将")]
    [TestCase("彩代unknown")]
    [TestCase("舞真")]
    [TestCase("霸者彩")]
    [TestCase("辉-真")]
    [TestCase("东方舞萌")]
    [TestCase("14+13+")]
    [TestCase("14.0 14.5")]
    [TestCase("14.5-14.0")]
    [TestCase("14.0-14.00")]
    [TestCase("14.0-15")]
    [TestCase("14.0-16.0")]
    [TestCase("14.0-14.5-14.9")]
    [TestCase("NaN")]
    [TestCase("彩代MST-EXP")]
    public void Scope_Rejects_Empty_Difficulty_Only_Or_Malformed_Queries(string text)
    {
        Assert.That(PlateData.TryParseScope(text, out var query, out var error), Is.False, text);
        Assert.That(query, Is.Null);
        Assert.That(error, Is.Not.Null);
    }

    [Test]
    public void Scope_Combines_Version_Genre_Level_Constant_And_Difficulty()
    {
        var query = Parse("彩代舞萌14+14.6-14.9紫谱/白谱");
        var actual = PlateData.SelectScopeCharts(query, Songs());

        Assert.That(actual.Select(x => (x.Song.Id, x.LevelIdx)),
            Is.EqualTo(new[] { (1001L, 3), (1003L, 4) }));
        Assert.That(PlateData.SelectScopeCharts(Parse("彩代东方14+14.0-14.5"), Songs()), Is.Empty);
    }

    [TestCase("彩代", new long[] { 1001, 1002, 1003 })]
    [TestCase("彩代舞萌", new long[] { 1001, 1003 })]
    [TestCase("彩代14+紫谱", new long[] { 1001 })]
    public void Scope_Without_Constant_Sorts_Constant_Descending(string text, long[] expectedIds)
    {
        var actual = PlateData.SelectScopeCharts(Parse(text), Songs());
        Assert.That(actual.Select(x => x.Song.Id), Is.EqualTo(expectedIds));
    }

    [Test]
    public void Scope_With_Constant_Sorts_Id_Then_Difficulty_Ascending()
    {
        var actual = PlateData.SelectScopeCharts(Parse("彩代14.0-14.9"), Songs());
        Assert.That(actual.Select(x => (x.Song.Id, x.LevelIdx)),
            Is.EqualTo(new[] { (1001L, 3), (1001L, 4), (1002L, 3), (1002L, 4), (1003L, 3), (1003L, 4) }));
    }

    [Test]
    public void Scope_Constant_Range_Includes_Endpoints_And_Rejects_Adjacent_Constants()
    {
        var range = Parse("14.0-14.5").Selectors.Single();
        var song = Songs().First();
        Assert.That(PlateData.MatchesSelector(range, 14.0, 3, song), Is.True);
        Assert.That(PlateData.MatchesSelector(range, 14.5, 3, song), Is.True);
        Assert.That(PlateData.MatchesSelector(range, 13.9, 3, song), Is.False);
        Assert.That(PlateData.MatchesSelector(range, 14.6, 3, song), Is.False);
    }

    [Test]
    public void Scope_Reuses_Completion_Table_Revival_Exclusion()
    {
        var songs = new[]
        {
            Song(146, "maimai", "舞萌", 12.0, 13.0),
            Song(1003, "maimai", "舞萌", 12.0, 13.0)
        };
        Assert.That(PlateData.SelectScopeCharts(Parse("真"), songs).Select(x => x.Song.Id),
            Is.EqualTo(new[] { 1003L }));
        Assert.That(PlateData.SelectScopeCharts(Parse("真复活曲"), songs).Select(x => x.Song.Id),
            Is.EqualTo(new[] { 146L, 146L }));
    }

    [Test]
    public void Scope_Decimal_Seven_Point_Three_Is_A_Constant()
    {
        Assert.That(Parse("7.3").Selectors.Single(), Is.TypeOf<PlateData.Selector.Constant>());
        Assert.That(PlateData.TryParse("7.3完成表", [], [], out var completion, out _), Is.True);
        Assert.That(completion!.Selectors.Single(), Is.TypeOf<PlateData.Selector.CharterAlias>());
    }

    [Test]
    public void Scope_With_Known_Names_Accepts_Charter_Alias_And_Resolves_Identities()
    {
        var songs = new[]
        {
            Song(2001, "maimai でらっくす PRiSM PLUS", "舞萌", 14.0, 14.5, charter: "翠楼屋"),
            Song(2002, "maimai でらっくす PRiSM PLUS", "舞萌", 14.1, 14.6, charter: "翡翠マナ"),
            Song(2003, "maimai でらっくす PRiSM PLUS", "舞萌", 14.2, 14.7, charter: "other")
        };
        var charters = songs.SelectMany(s => s.Charters).Distinct().ToArray();

        Assert.That(PlateData.TryParseScope("翠楼屋", charters, [], out var query, out var error), Is.True,
            $"{error?.Kind}/{error?.Detail}");
        var actual = PlateData.SelectScopeCharts(query!, songs);
        Assert.That(actual.Select(x => x.Song.Id).Distinct(), Is.EquivalentTo(new[] { 2001L, 2002L }));
    }

    [TestCase("真彩", new[] { "maimai", "maimai PLUS", "maimai でらっくす PRiSM PLUS" })]
    [TestCase("真超檄", new[] { "maimai", "maimai PLUS", "maimai GreeN", "maimai GreeN PLUS" })]
    [TestCase("真-檄", new[] { "maimai", "maimai PLUS", "maimai GreeN", "maimai GreeN PLUS" })]
    [TestCase("真/超/檄", new[] { "maimai", "maimai PLUS", "maimai GreeN", "maimai GreeN PLUS" })]
    public void Scope_Accepts_Multi_Version_And_Ranges(string text, string[] expectedVersions)
    {
        var query = Parse(text);
        var plate = query.Selectors.OfType<PlateData.Selector.Plate>().Single();
        Assert.Multiple(() =>
        {
            Assert.That(plate.IsSinglePlate, Is.False);
            Assert.That(plate.Versions, Is.EqualTo(expectedVersions));
            Assert.That(query.LevelIdxes, Is.EqualTo(new[] { 3 }));
        });
    }

    [Test]
    public void Scope_Accepts_Artists_Aliases_And_Enforces_Ascii_Boundary_Safety()
    {
        var songs = new[]
        {
            Song(3001, "maimai でらっくす PRiSM PLUS", "舞萌", 14.0, 14.5, artist: "xi", charter: "charterA"),
            Song(3002, "maimai でらっくす PRiSM PLUS", "舞萌", 14.2, 14.7, artist: "Mastermind(xi+nora2r)", charter: "charterA"),
            Song(3003, "maimai でらっくす PRiSM PLUS", "舞萌", 14.3, 14.8, artist: "Dixie Flatline", charter: "Luxizhel"),
            Song(3004, "maimai でらっくす PRiSM PLUS", "舞萌", 14.1, 14.4, artist: "XinG、10lulu", charter: "LuxiHertz"),
            Song(3005, "maimai でらっくす PRiSM PLUS", "舞萌", 14.4, 14.6, artist: "黒魔", charter: "charterB"),
            Song(3006, "maimai でらっくす PRiSM PLUS", "舞萌", 14.5, 14.9, artist: "ろん×黒魔", charter: "charterB"),
            Song(3007, "maimai でらっくす PRiSM PLUS", "舞萌", 14.6, 14.9, artist: "削除", charter: "charterB"),
            Song(3008, "maimai でらっくす PRiSM PLUS", "舞萌", 14.0, 14.4, artist: "かめりあ", charter: "charterB"),
            Song(3009, "maimai でらっくす PRiSM PLUS", "舞萌", 14.2, 14.7, artist: "DECO*27", charter: "charterB"),
            Song(3010, "maimai でらっくす PRiSM PLUS", "舞萌", 13.8, 14.0, artist: "DECO*27 × 堀江晶太", charter: "charterB"),
            Song(100301, "maimai でらっくす PRiSM PLUS", "宴会場", 0.0, 0.0, artist: "t+pazolite", charter: "charterB"),
            Song(3011, "maimai でらっくす PRiSM PLUS", "舞萌", 14.7, 14.9, artist: "t+pazolite", charter: "charterB")
        };
        var charters = songs.SelectMany(s => s.Charters).Distinct().ToArray();
        var artists = songs.Select(s => s.Info.Artist).Distinct().ToArray();

        Assert.Multiple(() =>
        {
            Assert.That(PlateData.TryParseScope("xi", charters, artists, out var xiScope, out _), Is.True);
            Assert.That(PlateData.SelectScopeCharts(xiScope!, songs).Select(x => x.Song.Id).Distinct(),
                Is.EquivalentTo(new[] { 3001L, 3002L }));

            Assert.That(PlateData.TryParseScope("黑魔", charters, artists, out var kuromaSimp, out _), Is.True);
            Assert.That(PlateData.TryParseScope("黒魔", charters, artists, out var kuromaJp, out _), Is.True);
            Assert.That(PlateData.SelectScopeCharts(kuromaSimp!, songs).Select(x => x.Song.Id).Distinct(),
                Is.EquivalentTo(new[] { 3005L, 3006L }));
            Assert.That(PlateData.SelectScopeCharts(kuromaJp!, songs).Select(x => x.Song.Id).Distinct(),
                Is.EquivalentTo(new[] { 3005L, 3006L }));

            Assert.That(PlateData.TryParseScope("Sakuzyo", charters, artists, out var sakuzyoScope, out _), Is.True);
            Assert.That(PlateData.SelectScopeCharts(sakuzyoScope!, songs).Select(x => x.Song.Id).Distinct(),
                Is.EquivalentTo(new[] { 3007L }));

            Assert.That(PlateData.TryParseScope("Camellia", charters, artists, out var camelliaScope, out _), Is.True);
            Assert.That(PlateData.SelectScopeCharts(camelliaScope!, songs).Select(x => x.Song.Id).Distinct(),
                Is.EquivalentTo(new[] { 3008L }));

            Assert.That(PlateData.TryParseScope("DECO*27 14+", charters, artists, out var deco14Plus, out _), Is.True);
            Assert.That(PlateData.SelectScopeCharts(deco14Plus!, songs).Select(x => (x.Song.Id, x.LevelIdx)),
                Is.EqualTo(new[] { (3009L, 4) }));

            Assert.That(PlateData.TryParseScope("t+pazolite 绿谱", charters, artists, out var tpzBasic, out _), Is.True);
            Assert.That(PlateData.SelectScopeCharts(tpzBasic!, songs).Select(x => x.Song.Id),
                Is.EqualTo(new[] { 3011L }), "非宴会场查询必须排除 Utage (Id >= 100000)");

            Assert.That(PlateData.TryParseScope("宴会场", charters, artists, out var utageScope, out _), Is.True);
            Assert.That(PlateData.SelectScopeCharts(utageScope!, songs).Select(x => x.Song.Id).Distinct(),
                Is.EqualTo(new[] { 100301L }));
        });
    }

    [Test]
    public void Scope_Real_Catalog_Verifies_Xi_Boundary_Aliases_MultiVersion_And_Chiho()
    {
        var repoRoot = Path.GetFullPath(Path.Combine(TestContext.CurrentContext.TestDirectory, "..", "..", "..", ".."));
        var assetsDir = Path.Join(repoRoot, "Marisa.Frontend", "public", "assets", "maimai");
        var realSongs = JsonConvert.DeserializeObject<ExpandoObject[]>(
                File.ReadAllText(Path.Join(assetsDir, "SongInfo.json")))!
            .Select(d => new MaiMaiSong(d)).ToArray();
        var charters = realSongs.SelectMany(s => s.Charters)
            .Where(c => !string.IsNullOrWhiteSpace(c) && c != "-" && c != "N/A")
            .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        var artists = realSongs.Select(s => s.Info.Artist)
            .Where(a => !string.IsNullOrWhiteSpace(a))
            .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        var chiho = ChihoData.FromFile(Path.Join(assetsDir, ChihoData.FileName));

        Assert.That(PlateData.TryParseScope("xi", charters, artists, out var xiQuery, out _, chiho), Is.True);
        var xiSongs = PlateData.SelectScopeCharts(xiQuery!, realSongs).Select(x => x.Song).DistinctBy(s => s.Id).ToArray();

        Assert.That(PlateData.TryParseScope("黒魔", charters, artists, out var jpKuroma, out _, chiho), Is.True);
        Assert.That(PlateData.TryParseScope("黑魔", charters, artists, out var cnKuroma, out _, chiho), Is.True);
        var jpKuromaIds = PlateData.SelectScopeCharts(jpKuroma!, realSongs).Select(x => x.Song.Id).Distinct().ToArray();
        var cnKuromaIds = PlateData.SelectScopeCharts(cnKuroma!, realSongs).Select(x => x.Song.Id).Distinct().ToArray();

        Assert.That(PlateData.TryParseScope("Sakuzyo", charters, artists, out var sakuzyoQuery, out _, chiho), Is.True);
        Assert.That(PlateData.TryParseScope("削除", charters, artists, out var sakuzyoJpQuery, out _, chiho), Is.True);
        var sakuzyoIds = PlateData.SelectScopeCharts(sakuzyoQuery!, realSongs).Select(x => x.Song.Id).Distinct().ToArray();
        var sakuzyoJpIds = PlateData.SelectScopeCharts(sakuzyoJpQuery!, realSongs).Select(x => x.Song.Id).Distinct().ToArray();

        Assert.That(PlateData.TryParseScope("Camellia", charters, artists, out var camelliaQuery, out _, chiho), Is.True);
        var camelliaIds = PlateData.SelectScopeCharts(camelliaQuery!, realSongs).Select(x => x.Song.Id).Distinct().ToArray();

        Assert.That(PlateData.TryParseScope("万花筒", charters, artists, out var kscopeQuery, out _, chiho), Is.True);
        Assert.That(PlateData.TryParseScope("天界区域5", charters, artists, out var tenkai5Query, out _, chiho), Is.True);
        Assert.That(PlateData.TryParseScope("真-辉", charters, artists, out var multiRangeQuery, out _, chiho), Is.True);
        Assert.That(PlateData.TryParseScope("7.3", charters, artists, out var sevenPointThreeScope, out _, chiho), Is.True);
        Assert.That(PlateData.TryParseScope("7.3Hz", charters, artists, out var shichimiScope, out _, chiho), Is.True);

        Assert.Multiple(() =>
        {
            Assert.That(xiSongs, Has.Length.EqualTo(8), "xi 应精确命中 8 首曲目");
            Assert.That(xiSongs.Any(s => s.Info.Artist.Contains("Dixie", StringComparison.OrdinalIgnoreCase)), Is.False);
            Assert.That(xiSongs.Any(s => s.Charters.Any(c => c.Contains("Luxi", StringComparison.OrdinalIgnoreCase))), Is.False);
            Assert.That(cnKuromaIds, Is.EquivalentTo(jpKuromaIds));
            Assert.That(jpKuromaIds, Has.Length.EqualTo(5));
            Assert.That(sakuzyoIds, Is.EquivalentTo(sakuzyoJpIds));
            Assert.That(sakuzyoIds.Length, Is.GreaterThanOrEqualTo(10));
            Assert.That(camelliaIds.Length, Is.GreaterThanOrEqualTo(3));
            Assert.That(PlateData.SelectScopeCharts(kscopeQuery!, realSongs), Is.Not.Empty);
            Assert.That(PlateData.SelectScopeCharts(tenkai5Query!, realSongs), Is.Not.Empty);
            Assert.That(PlateData.SelectScopeCharts(multiRangeQuery!, realSongs), Is.Not.Empty);

            // Astra regression #1: 6-arg TryParseScope keeps 7.3 as Constant(7.3) while 7.3Hz resolves charter
            Assert.That(sevenPointThreeScope!.Selectors.Single(), Is.EqualTo(new PlateData.Selector.Constant(7.3)));
            var sevenThreeCharts = PlateData.SelectScopeCharts(sevenPointThreeScope, realSongs);
            Assert.That(sevenThreeCharts, Is.Not.Empty);
            Assert.That(sevenThreeCharts.All(c => Math.Abs(c.Constant - 7.3) < 0.05), Is.True);
            Assert.That(shichimiScope!.Selectors.Single(), Is.TypeOf<PlateData.Selector.Charter>());
            Assert.That(PlateData.SelectScopeCharts(shichimiScope, realSongs), Is.Not.Empty);

            // Astra regression #2: standalone score threshold tokens must be rejected in 6-arg TryParseScope
            foreach (var invalidWithThreshold in new[] { "13+神", "彩将", "14+舞舞" })
            {
                Assert.That(PlateData.TryParseScope(invalidWithThreshold, charters, artists, out var badQ, out var badErr, chiho),
                    Is.False, $"6-arg TryParseScope must reject threshold token query '{invalidWithThreshold}'");
                Assert.That(badQ, Is.Null);
                Assert.That(badErr, Is.Not.Null);
            }
        });
    }

    private static PlateData.Query Parse(string text)
    {
        Assert.That(PlateData.TryParseScope(text, out var query, out var error), Is.True,
            $"{text}: {error?.Kind}/{error?.Detail}");
        return query!;
    }

    private static IReadOnlyList<MaiMaiSong> Songs() =>
    [
        Song(1003, "maimai でらっくす PRiSM PLUS", "舞萌", 14.0, 14.7),
        Song(1001, "maimai でらっくす PRiSM PLUS", "舞萌", 14.9, 14.0),
        Song(1002, "maimai でらっくす PRiSM PLUS", "东方Project", 14.5, 14.7),
        Song(900, "maimai でらっくす PRiSM", "舞萌", 14.8, 14.7)
    ];

    private static MaiMaiSong Song(
        long id, string version, string genre, double master, double remaster,
        string artist = "artist", string charter = "charter")
    {
        dynamic data = new ExpandoObject();
        data.id = id.ToString();
        data.title = $"song-{id}";
        data.type = "DX";
        dynamic info = new ExpandoObject();
        info.title = data.title;
        info.artist = artist;
        info.genre = genre;
        info.bpm = 120;
        info.release_date = "2026-01-01";
        info.from = version;
        info.is_new = false;
        data.basic_info = info;
        var constants = new[] { 1.0, 6.0, 13.0, master, remaster };
        data.ds = constants;
        data.level = constants.Select(c => $"{Math.Floor(c)}{(c % 1 >= 0.6 ? "+" : "")}").ToArray();
        data.charts = constants.Select(_ =>
        {
            dynamic chart = new ExpandoObject();
            chart.notes = new long[] { 100, 10, 10, 10, 10 };
            chart.charter = charter;
            return chart;
        }).ToArray();
        return new MaiMaiSong(data);
    }
}
