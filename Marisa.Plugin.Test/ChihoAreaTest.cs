using System;
using System.Collections.Generic;
using System.Dynamic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Marisa.Plugin.Shared.MaiMaiDx;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using NUnit.Framework;

namespace Marisa.Plugin.Test;

public class ChihoAreaTest
{
    private static readonly string Frontend = Path.GetFullPath(Path.Combine(
        TestContext.CurrentContext.TestDirectory, "..", "..", "..", "..", "Marisa.Frontend"));
    private static readonly string AssetsDir = Path.Join(Frontend, "public", "assets", "maimai");

    private static readonly Lazy<(ChihoData Chiho, MaiMaiSong[] Songs, string[] Charters, string[] Artists)> Catalog =
        new(LoadRealAssets);

    private static (ChihoData Chiho, MaiMaiSong[] Songs, string[] Charters, string[] Artists) LoadRealAssets()
    {
        var chiho = ChihoData.FromFile(Path.Join(AssetsDir, ChihoData.FileName));
        var songs = JsonConvert.DeserializeObject<ExpandoObject[]>(File.ReadAllText(Path.Join(AssetsDir, "SongInfo.json")))!
            .Select(d => new MaiMaiSong(d)).ToArray();
        var charters = songs.SelectMany(s => s.Charters)
            .Where(c => !string.IsNullOrWhiteSpace(c) && c != "N/A")
            .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        var artists = songs.Select(s => s.Info.Artist)
            .Where(a => !string.IsNullOrWhiteSpace(a))
            .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        return (chiho, songs, charters, artists);
    }

    [Test]
    public void MissingOrEmptyJsonFallsBackSafelyToEmptyCatalog()
    {
        Assert.Multiple(() =>
        {
            Assert.That(ChihoData.FromFile(Path.Combine(Path.GetTempPath(), $"missing-{Guid.NewGuid():N}.json")).Areas, Is.Empty);
            Assert.That(ChihoData.FromJson("").Areas, Is.Empty);
            Assert.That(ChihoData.FromJson("{}").Areas, Is.Empty);
            Assert.That(ChihoData.Empty.TryMatchExact("万花筒", out _), Is.False);
            Assert.That(ChihoData.Empty.TryFindLongestMatch("天界区域5", out _, out _, out _), Is.False);
        });
    }

    [Test]
    public void RealChihoAssetLoadsAllFourTiersAndCuratedKaleidxscopeSongs()
    {
        var (chiho, songs, _, _) = Catalog.Value;
        Assert.Multiple(() =>
        {
            Assert.That(chiho.Areas.Count, Is.GreaterThanOrEqualTo(150));
            Assert.That(chiho.Areas.Any(a => a.Kind == "chiho"), Is.True);
            Assert.That(chiho.Areas.Any(a => a.Kind == "series"), Is.True);
            Assert.That(chiho.Areas.Count(a => a.Kind == "overworld"), Is.EqualTo(7));
            Assert.That(chiho.Areas.Any(a => a.Id == "special:kaleidxscope"), Is.True);
        });

        Assert.That(chiho.TryMatchExact("万花筒", out var kscope), Is.True);
        Assert.That(kscope!.SongIds, Has.Count.EqualTo(10));
        Assert.That(kscope.SongIds, Does.Contain(1819L), "AFTER PANDORA (SD ID 1819) must be included in KALEIDXSCOPE");

        // All 10 songs are valid IDs (most present in local SongInfo snapshot; remaining live DX/PRiSM+)
        var matchedInLocal = songs.Count(s => kscope.SongIds.Contains(s.Id));
        Assert.That(matchedInLocal, Is.GreaterThanOrEqualTo(5));
    }

    [Test]
    public void RealKaleidxscopeSongsHaveExactGatesFramesAndIcons()
    {
        var chiho = Catalog.Value.Chiho;
        var rewards = new Dictionary<long, (string Gate, int Frame, int Icon)>
        {
            [1819]  = ("prism", 550303, 559504),
            [11740] = ("blue", 500102, 509502),
            [11745] = ("white", 500202, 509503),
            [11749] = ("purple", 500302, 509504),
            [11753] = ("black", 500402, 509505),
            [11809] = ("yellow", 550102, 559501),
            [11814] = ("red", 550202, 559502),
            [11818] = ("prism", 550302, 559503),
            [11820] = ("prism", 550305, 559505),
            [11821] = ("prism", 550307, 559505)
        };

        var hidden = chiho.Areas.Single(a => a.Id == "special:kaleidxscope").SongIds;
        Assert.That(hidden, Is.EquivalentTo(rewards.Keys));
        Assert.Multiple(() =>
        {
            foreach (var (id, reward) in rewards)
                Assert.That(chiho.GetSongPrestige(id),
                    Is.EqualTo(new ChihoData.SongPrestigeInfo("kaleidxscope", "KALEIDXSCOPE",
                        reward.Gate, reward.Frame, reward.Icon)), $"Song {id}");
        });
    }

    [Test]
    public void PrestigePngsExactlyMatchCatalogAndChallengeArtwork()
    {
        var (chiho, songs, _, _) = Catalog.Value;
        var expected = new HashSet<string>(StringComparer.Ordinal);
        foreach (var id in chiho.Areas.Single(a => a.Id == "special:kaleidxscope").SongIds)
        {
            var prestige = chiho.GetSongPrestige(id)!;
            expected.Add($"UI_Frame_{prestige.FrameId}.png");
            expected.Add($"UI_Icon_{prestige.IconId}.png");
        }

        // 10 个奖励框共用 9 枚徽章（11820、11821 都使用 559505）。
        Assert.That(expected, Has.Count.EqualTo(19));
        var pandora = songs.Where(s => chiho.GetSongPrestige(s.Id)?.Tier == "pandora_boxxx").ToArray();
        Assert.That(pandora.Select(s => s.Id), Is.EquivalentTo(new long[] { 799, 803, 812, 820, 825, 833, 834 }));
        foreach (var song in pandora)
        {
            var fid = chiho.GetSongPrestige(song.Id)!.FrameId;
            expected.Add(song.Id == 825 ? $"UI_Frame_{fid}_pv.png" : $"UI_Frame_{fid}.png");
        }

        var fixedArtwork = new[]
        {
            "UI_CHS_Icon_PerfectChallenge.png", "UI_KLD_ChangeScreen_pandora_icon.png",
            "UI_Frame_825_pv.png", "UI_Frame_11663_pv.png"
        };
        var component = File.ReadAllText(Path.Join(Frontend, "src", "components", "maimai", "MaiSong.vue"));
        var referenced = Regex.Matches(component, @"/assets/maimai/prestige/(UI_\w+\.png)")
            .Select(match => match.Groups[1].Value).Distinct(StringComparer.Ordinal);
        Assert.That(referenced, Is.EquivalentTo(fixedArtwork).Using<string>(StringComparer.Ordinal.Equals));
        expected.UnionWith(fixedArtwork);
        Assert.That(expected, Has.Count.EqualTo(29));

        // Windows 的 File.Exists 不区分大小写，按实际目录项逐字比较，并拒绝子目录中的孤立素材。
        var dir = Path.Join(AssetsDir, "prestige");
        var actual = Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories)
            .Where(path => Path.GetExtension(path).Equals(".png", StringComparison.OrdinalIgnoreCase))
            .Select(path => Path.GetRelativePath(dir, path));
        Assert.That(actual, Is.EquivalentTo(expected).Using<string>(StringComparer.Ordinal.Equals));
    }

    [Test]
    public void RealPerfectChallengesHaveUniqueSourcesAndNoKaleidxscopeOverlap()
    {
        var chiho = Catalog.Value.Chiho;
        var hidden = chiho.Areas.Single(a => a.Id == "special:kaleidxscope").SongIds;
        var challenges = chiho.Areas.Where(a => a.Kind == "chiho")
            .SelectMany(a => a.ChallengeSongIds.Select(id => (Id: id, a.DisplayName))).ToArray();
        var ids = challenges.Select(c => c.Id).ToArray();

        Assert.Multiple(() =>
        {
            Assert.That(ids, Has.Length.EqualTo(53));
            Assert.That(ids, Is.Unique);
            Assert.That(ids.Intersect(hidden), Is.Empty);
            foreach (var (id, name) in challenges)
            {
                Assert.That(name, Is.Not.Empty);
                Assert.That(chiho.GetSongPrestige(id),
                    Is.EqualTo(new ChihoData.SongPrestigeInfo("perfect_challenge", name)), $"Song {id}");
            }
            Assert.That(chiho.GetSongPrestige(11311)?.AreaName, Is.EqualTo("7sRef区域"));
            Assert.That(chiho.GetSongPrestige(11302)?.AreaName, Is.EqualTo("天界区域4"));
            Assert.That(chiho.GetSongPrestige(11102), Is.Null);
            Assert.That(chiho.GetSongPrestige(834)?.Tier, Is.EqualTo("pandora_boxxx"));
            Assert.That(chiho.GetSongPrestige(8), Is.Null);
        });
    }

    [Test]
    public void PrestigeUsesCatalogMembershipThenTierAndOrdinalAreaIdWithoutChangingAreaMatches()
    {
        var chiho = ChihoData.FromJson("""
            {"areas":[
              {"id":"chiho:z","kind":"chiho","cnName":"后区域","challengeSongIds":[41,42,11740,799,834,11663,100018]},
              {"id":"chiho:a","kind":"chiho","cnName":"先区域","songIds":[43],"challengeSongIds":[41,42]},
              {"id":"series:x","kind":"series","challengeSongIds":[43]},
              {"id":"special:kaleidxscope","kind":"special","songIds":[41,799]}
            ]}
            """);

        Assert.That(chiho.TryMatchExact("先区域", out var area), Is.True);
        Assert.Multiple(() =>
        {
            Assert.That(area!.SongIds, Is.EquivalentTo(new[] { 43L }));
            Assert.That(chiho.Areas.Last().ChallengeSongIds, Is.Empty);
            Assert.That(chiho.GetSongPrestige(41),
                Is.EqualTo(new ChihoData.SongPrestigeInfo("kaleidxscope", "KALEIDXSCOPE", "prism", 550305, 559505)));
            Assert.That(chiho.GetSongPrestige(42), Is.EqualTo(new ChihoData.SongPrestigeInfo("perfect_challenge", "先区域")));
            Assert.That(chiho.GetSongPrestige(11740), Is.EqualTo(new ChihoData.SongPrestigeInfo("perfect_challenge", "后区域")));
            // 固定曲目优先于挑战曲，万花筒区域成员优先于固定曲目。宴谱始终排除。
            Assert.That(chiho.GetSongPrestige(799)?.Tier, Is.EqualTo("kaleidxscope"));
            Assert.That(chiho.GetSongPrestige(834)?.Tier, Is.EqualTo("pandora_boxxx"));
            Assert.That(chiho.GetSongPrestige(11663)?.Tier, Is.EqualTo("tsunagite"));
            Assert.That(chiho.GetSongPrestige(100018), Is.Null);
            Assert.That(chiho.GetSongPrestige(43), Is.Null);
            Assert.That(ChihoData.Empty.GetSongPrestige(11740), Is.Null);
        });
    }

    [TestCase(11740L, "kaleidxscope", "KALEIDXSCOPE", "blue", 500102, 509502)]
    [TestCase(799L, "pandora_boxxx", "PANDORA BOXXX", "pandora_green", 250709, null)]
    [TestCase(803L, "pandora_boxxx", "PANDORA BOXXX", "pandora_blue", 250711, null)]
    [TestCase(812L, "pandora_boxxx", "PANDORA BOXXX", "pandora_pink", 250712, null)]
    [TestCase(820L, "pandora_boxxx", "PANDORA BOXXX", "pandora_murasaki", 250713, null)]
    [TestCase(825L, "pandora_boxxx", "PANDORA BOXXX", "pandora_milk", 825, null)]
    [TestCase(833L, "pandora_boxxx", "PANDORA BOXXX", "pandora_orange", 250715, null)]
    [TestCase(834L, "pandora_boxxx", "PANDORA BOXXX", "pandora_last", 250717, null)]
    [TestCase(11663L, "tsunagite", "KING OF PERFORMAI", "kop5", 11663, null)]
    [TestCase(11311L, "perfect_challenge", "7sRef区域", null, null, null)]
    [TestCase(11102L, null, null, null, null, null)]
    [TestCase(100018L, null, null, null, null, null)]
    public void MaiMaiSongPayloadSerializesPrestige(long id, string? tier, string? areaName, string? gateKey,
        int? frameId, int? iconId)
    {
        var (chiho, songs, _, _) = Catalog.Value;
        var song = songs.Single(s => s.Id == id);
        var payload = JObject.FromObject(song.BuildSongDataPayload(chiho));
        var expected = tier is null
            ? JValue.CreateNull()
            : JToken.FromObject(new { Tier = tier, AreaName = areaName, GateKey = gateKey, FrameId = frameId, IconId = iconId });

        Assert.Multiple(() =>
        {
            var prestige = tier is null ? null : new ChihoData.SongPrestigeInfo(tier, areaName, gateKey, frameId, iconId);
            Assert.That(chiho.GetSongPrestige(id), Is.EqualTo(prestige));
            Assert.That(JToken.DeepEquals(payload["Prestige"], expected), Is.True, $"Song {id}: {payload["Prestige"]}");
            Assert.That(payload["Charts"]!.Count(), Is.EqualTo(song.Levels.Count));
            Assert.That(payload["Charts"]![0]!["MaxDx"]!.Value<long>(), Is.EqualTo(song.Charts[0].Notes.Sum() * 3));
            Assert.That(JObject.FromObject(song.BuildSongDataPayload(ChihoData.Empty))["Prestige"]!.Type, Is.EqualTo(JTokenType.Null));
        });
    }

    [TestCase("天界区域5完成表",       "chiho:250003", "天界区域5")]
    [TestCase("天界5区域完成表",       "chiho:250003", "天界区域5")]
    [TestCase("天界ちほー5完成表",     "chiho:250003", "天界区域5")]
    [TestCase("天界5ちほー完成表",     "chiho:250003", "天界区域5")]
    [TestCase("青春区域完成表",        "overworld:youth", "青春区域")]
    [TestCase("青春区域1完成表",       "chiho:2",      "青春区域1")]
    [TestCase("青春ちほー完成表",      "chiho:2",      "青春区域1")]
    [TestCase("启程区域完成表",        "overworld:beginning", "启程区域")]
    [TestCase("启程区域1完成表",       "chiho:1",      "启程区域1")]
    [TestCase("起始区域完成表",        "overworld:beginning", "启程区域")]
    [TestCase("起始区域1完成表",       "chiho:1",      "启程区域1")]
    [TestCase("起始系列完成表",        "series:启程",  "启程系列")]
    [TestCase("黑蔷薇区域完成表",      "overworld:black_rose", "黑蔷薇区域")]
    [TestCase("BLACK ROSE区域完成表",  "overworld:black_rose", "黑蔷薇区域")]
    [TestCase("黒薔薇区域完成表",      "overworld:black_rose", "黑蔷薇区域")]
    [TestCase("黑蔷薇区域1完成表",     "chiho:7",      "黑蔷薇区域1")]
    [TestCase("Phigros区域完成表",     "chiho:550060", "Phigros区域")]
    [TestCase("10周年纪念区域完成表",  "chiho:250007", "10周年纪念区域")]
    [TestCase("三色区域完成表",        "chiho:600001", "三色区域")]
    [TestCase("三色区域2完成表",       "chiho:650001", "三色区域2")]
    [TestCase("三色系列完成表",        "series:三色",  "三色系列")]
    [TestCase("天界系列完成表",        "series:天界",  "天界系列")]
    [TestCase("天界系列区域完成表",    "series:天界",  "天界系列")]
    [TestCase("大都会系列完成表",      "series:大都会", "大都会系列")]
    [TestCase("神様エリア完成表",      "overworld:god", "神明区域")]
    [TestCase("白之门完成表",          "overworld:god", "神明区域")]
    [TestCase("黑之门完成表",          "overworld:apocalypse", "终末区域")]
    [TestCase("黒之门完成表",          "overworld:apocalypse", "终末区域")]
    [TestCase("世界树区域完成表",      "overworld:world_tree", "世界树区域")]
    [TestCase("棱镜区域完成表",        "overworld:prism", "棱镜区域")]
    [TestCase("万花筒大将完成表",      "special:kaleidxscope", "万花筒")]
    [TestCase("KALEIDXSCOPE神完成表",  "special:kaleidxscope", "万花筒")]
    [TestCase("kaleidxscope完成表",    "special:kaleidxscope", "万花筒")]
    [TestCase("7sRef完成表",           "series:7sRef", "7sRef系列")]
    [TestCase("7sRef区域2完成表",      "chiho:250004", "7sRef区域2")]
    public void PlateMode_ParsesChihoSeriesOverworldAndSpecialAreas(string raw, string expectedId, string expectedDisplay)
    {
        var (chiho, _, charters, artists) = Catalog.Value;
        var ok = PlateData.TryParse(raw, charters, artists, out var query, out var err, chiho);

        Assert.Multiple(() =>
        {
            Assert.That(ok, Is.True, $"{raw}: {err?.Kind}/{err?.Detail}");
            var area = query!.Selectors.Single() as PlateData.Selector.Area;
            Assert.That(area, Is.Not.Null, raw);
            Assert.That(area!.AreaId, Is.EqualTo(expectedId), raw);
            Assert.That(area.DisplayName, Is.EqualTo(expectedDisplay), raw);
            Assert.That(area.SongIds, Is.Not.Empty, raw);
            Assert.That(query.LevelIdxes, Is.EqualTo(new[] { 3, 4 }), "Area defaults to MASTER + Re:MASTER");
            Assert.That(PlateData.NamePlateImage(query), Is.Null);
        });
    }

    [Test]
    public void AtomicPreExtractNames_PreventsAllFourCollisionClasses()
    {
        var (chiho, _, charters, artists) = Catalog.Value;

        // 1. Artist-named areas (DECO*27区域) vs bare artist (DECO*27)
        Assert.That(PlateData.TryParse("DECO*27区域神完成表", charters, artists, out var decoArea, out _, chiho), Is.True);
        Assert.That(PlateData.TryParse("DECO*27神完成表", charters, artists, out var decoArtist, out _, chiho), Is.True);

        // 2. Trailing-digit areas (天界区域5, 大都会区域10) don't leak digits into Level
        Assert.That(PlateData.TryParse("天界区域5 14+将完成表", charters, artists, out var tenkaiLevel, out _, chiho), Is.True);
        Assert.That(PlateData.TryParse("天界区域14+完成表", charters, artists, out var tenkaiNoSpaceLevel, out _, chiho), Is.True);
        Assert.That(PlateData.TryParse("天界区域5星完成表", charters, artists, out var tenkaiFiveStar, out _, chiho), Is.True);
        Assert.That(PlateData.TryParse("天界区域5 5星完成表", charters, artists, out var tenkai5FiveStar, out _, chiho), Is.True);

        // 3. Version-kanji areas (七彩区域, 宇宙空间站区域, 白之门) don't trigger Plate
        Assert.That(PlateData.TryParse("七彩区域神完成表", charters, artists, out var nanairo, out _, chiho), Is.True);
        Assert.That(PlateData.TryParse("宇宙空间站区域神完成表", charters, artists, out var space, out _, chiho), Is.True);
        Assert.That(PlateData.TryParse("白之门神完成表", charters, artists, out var whiteGate, out _, chiho), Is.True);

        // 4. Genre-token areas (東方Project区域, 音击区域8) don't trigger Genre or Level
        Assert.That(PlateData.TryParse("東方Project区域神完成表", charters, artists, out var touhouArea, out _, chiho), Is.True);
        Assert.That(PlateData.TryParse("音击区域8神完成表", charters, artists, out var ongekiArea, out _, chiho), Is.True);

        Assert.Multiple(() =>
        {
            Assert.That(decoArea!.Selectors.Single(), Is.InstanceOf<PlateData.Selector.Area>());
            Assert.That(decoArtist!.Selectors.Single(), Is.EqualTo(new PlateData.Selector.Artist("DECO*27")));

            Assert.That(tenkaiLevel!.Selectors.OfType<PlateData.Selector.Area>().Single().DisplayName, Is.EqualTo("天界区域5"));
            Assert.That(tenkaiLevel.Selectors.OfType<PlateData.Selector.Level>().Single().Label, Is.EqualTo("14+"));
            Assert.That(tenkaiLevel.LevelIdxes, Is.EqualTo(new[] { 0, 1, 2, 3, 4 }));

            Assert.That(tenkaiNoSpaceLevel!.Selectors.OfType<PlateData.Selector.Area>().Single().DisplayName, Is.EqualTo("天界区域"));
            Assert.That(tenkaiNoSpaceLevel.Selectors.OfType<PlateData.Selector.Level>().Single().Label, Is.EqualTo("14+"));

            Assert.That(tenkaiFiveStar!.Selectors.OfType<PlateData.Selector.Area>().Single().DisplayName, Is.EqualTo("天界区域"));
            Assert.That(tenkaiFiveStar.Threshold, Is.EqualTo(new PlateData.Threshold(PlateData.Dimension.DxScore, 5, "5★")));

            Assert.That(tenkai5FiveStar!.Selectors.OfType<PlateData.Selector.Area>().Single().DisplayName, Is.EqualTo("天界区域5"));
            Assert.That(tenkai5FiveStar.Threshold, Is.EqualTo(new PlateData.Threshold(PlateData.Dimension.DxScore, 5, "5★")));

            Assert.That(nanairo!.Selectors.Single(), Is.InstanceOf<PlateData.Selector.Area>());
            Assert.That(space!.Selectors.Single(), Is.InstanceOf<PlateData.Selector.Area>());
            Assert.That(whiteGate!.Selectors.Single(), Is.InstanceOf<PlateData.Selector.Area>());
            Assert.That(touhouArea!.Selectors.Single(), Is.InstanceOf<PlateData.Selector.Area>());
            Assert.That(ongekiArea!.Selectors.Single(), Is.InstanceOf<PlateData.Selector.Area>());
        });
    }

    [Test]
    public void AreaSelector_ComposesWithDifficultyAndRejectsMultipleAreas()
    {
        var (chiho, songs, charters, artists) = Catalog.Value;

        Assert.That(PlateData.TryParse("神様エリア 紫谱神完成表", charters, artists, out var q, out _, chiho), Is.True);
        var selected = PlateData.SelectCharts(q!, songs);
        Assert.Multiple(() =>
        {
            Assert.That(q!.Selectors.Single(), Is.InstanceOf<PlateData.Selector.Area>());
            Assert.That(q.LevelIdxes, Is.EqualTo(new[] { 3 }));
            Assert.That(q.Threshold.DisplayName, Is.EqualTo("AP"));
            Assert.That(selected, Is.Not.Empty);
            var area = (PlateData.Selector.Area)q.Selectors.Single();
            Assert.That(selected.All(c => area.SongIds.Contains(c.Song.Id) && c.LevelIdx == 3), Is.True);
        });

        Assert.That(PlateData.TryParse("天界区域5 青春区域完成表", charters, artists, out _, out var err1, chiho), Is.False);
        Assert.That(err1!.Kind, Is.EqualTo(PlateData.ErrorKind.ConflictingSelector));
        Assert.That(err1.Detail, Is.EqualTo("区域"));

        Assert.That(PlateData.TryParse("万花筒 白之门完成表", charters, artists, out _, out var err2, chiho), Is.False);
        Assert.That(err2!.Kind, Is.EqualTo(PlateData.ErrorKind.ConflictingSelector));
        Assert.That(err2.Detail, Is.EqualTo("区域"));
    }

    [Test]
    public void AreaWorksInScopeBestFilterAndTryMatchAreaOnly()
    {
        var (chiho, songs, charters, artists) = Catalog.Value;

        Assert.Multiple(() =>
        {
            Assert.That(PlateData.TryMatchAreaOnly("万花筒", out var kscopeArea, chiho), Is.True);
            Assert.That(kscopeArea!.AreaId, Is.EqualTo("special:kaleidxscope"));

            Assert.That(PlateData.TryMatchAreaOnly("天界5区域", out var tenkai5, chiho), Is.True);
            Assert.That(tenkai5!.DisplayName, Is.EqualTo("天界区域5"));

            Assert.That(PlateData.TryMatchAreaOnly("DECO*27", out _, chiho), Is.False,
                "bare artist without 区域 suffix must not match TryMatchAreaOnly");
            Assert.That(PlateData.TryMatchAreaOnly("天界区域5 14+", out _, chiho), Is.False,
                "compound query must not match TryMatchAreaOnly");

            Assert.That(PlateData.TryParseScope("天界区域5", charters, artists, out var scopeQ, out _, chiho), Is.True);
            Assert.That(PlateData.SelectScopeCharts(scopeQ!, songs), Is.Not.Empty);

            Assert.That(PlateData.TryParseScope("万花筒 紫谱", charters, artists, out var kscopeScope, out _, chiho), Is.True);
            Assert.That(kscopeScope!.Selectors.Single(), Is.InstanceOf<PlateData.Selector.Area>());
            Assert.That(kscopeScope.LevelIdxes, Is.EqualTo(new[] { 3 }));

            Assert.That(PlateData.TryParseBest("天界系列ap50", charters, artists, out var bestQ, chiho), Is.True);
            Assert.That(bestQ!.Selectors.Single(), Is.InstanceOf<PlateData.Selector.Area>());

            Assert.That(PlateData.TryParseFilter("万花筒", charters, artists, out var filterQ, chiho), Is.True);
            Assert.That(filterQ!.Selectors.Single(), Is.InstanceOf<PlateData.Selector.Area>());
        });
    }

    [Test]
    public void FullwidthAtSignAreaNameMatchesInBothPlateAndScopeModes()
    {
        var (chiho, _, charters, artists) = Catalog.Value;

        Assert.Multiple(() =>
        {
            Assert.That(PlateData.TryMatchAreaOnly("cosMo＠暴走P区域", out var exactArea, chiho), Is.True);
            Assert.That(exactArea!.DisplayName, Is.EqualTo("cosMo@暴走P区域"));

            Assert.That(PlateData.TryParse("cosMo＠暴走P区域神完成表", charters, artists, out var plateQ, out var plateErr, chiho), Is.True, $"{plateErr}");
            var plateArea = plateQ!.Selectors.Single() as PlateData.Selector.Area;
            Assert.That(plateArea, Is.Not.Null);
            Assert.That(plateArea!.DisplayName, Is.EqualTo("cosMo@暴走P区域"));
            Assert.That(plateQ.Threshold.DisplayName, Is.EqualTo("AP"));

            Assert.That(PlateData.TryParseScope("cosMo＠暴走P区域", charters, artists, out var scopeQ, out var scopeErr, chiho), Is.True, $"{scopeErr}");
            var scopeArea = scopeQ!.Selectors.Single() as PlateData.Selector.Area;
            Assert.That(scopeArea, Is.Not.Null);
            Assert.That(scopeArea!.DisplayName, Is.EqualTo("cosMo@暴走P区域"));
        });
    }

    [Test]
    public void RealChihoAsset_HasNoDaQuYuNamesAndKeepsQiShiCompatAliases()
    {
        var repoRoot = Path.GetFullPath(Path.Combine(TestContext.CurrentContext.TestDirectory, "..", "..", "..", ".."));
        var jsonPath = Path.Join(repoRoot, "Marisa.Frontend", "public", "assets", "maimai", ChihoData.FileName);
        var rawJson = File.ReadAllText(jsonPath);
        var (chiho, _, _, _) = Catalog.Value;

        var overworldNames = chiho.Areas
            .Where(a => a.Kind == "overworld")
            .Select(a => a.CnName)
            .ToArray();

        Assert.Multiple(() =>
        {
            Assert.That(rawJson, Does.Not.Contain("大区域"), "chiho_areas.json must not contain any '大区域' naming");
            Assert.That(overworldNames, Is.EquivalentTo(new[]
            {
                "青春区域", "神明区域", "黑蔷薇区域", "终末区域", "启程区域", "世界树区域", "棱镜区域"
            }));

            foreach (var removed in new[]
                     {
                         "万花筒大区域", "青春大区域", "神明大区域", "黑蔷薇大区域",
                         "终末大区域", "启程大区域", "起始大区域", "世界树大区域", "棱镜大区域"
                     })
            {
                Assert.That(chiho.TryMatchExact(removed, out _), Is.False, $"{removed} must no longer exist");
            }

            Assert.That(chiho.TryMatchExact("起始区域", out var qiShiOverworld), Is.True);
            Assert.That(qiShiOverworld!.Id, Is.EqualTo("overworld:beginning"));
            Assert.That(qiShiOverworld.DisplayName, Is.EqualTo("启程区域"));

            Assert.That(chiho.TryMatchExact("起始区域1", out var qiShi1), Is.True);
            Assert.That(qiShi1!.Id, Is.EqualTo("chiho:1"));
            Assert.That(qiShi1.DisplayName, Is.EqualTo("启程区域1"));

            Assert.That(chiho.TryMatchExact("起始区域2", out var qiShi2), Is.True);
            Assert.That(qiShi2!.Id, Is.EqualTo("chiho:50001"));
            Assert.That(qiShi2.DisplayName, Is.EqualTo("启程区域2"));

            Assert.That(chiho.TryMatchExact("起始系列", out var qiShiSeries), Is.True);
            Assert.That(qiShiSeries!.Id, Is.EqualTo("series:启程"));
            Assert.That(qiShiSeries.DisplayName, Is.EqualTo("启程系列"));
        });
    }

    [Test]
    public void InMemoryChihoCatalogWorksDeterministically()
    {
        var custom = ChihoData.FromAreas([
            new ChihoData.AreaEntry(
                Id: "chiho:test1",
                Kind: "chiho",
                CnName: "测试区域3",
                JpName: "テストちほー3",
                Aliases: [],
                AllowSuffixFree: false,
                SongIds: new HashSet<long> { 42, 99 })
        ]);

        Assert.That(PlateData.TryParse("测试3区域神完成表", [], [], out var q, out _, custom), Is.True);
        var area = q!.Selectors.Single() as PlateData.Selector.Area;
        Assert.Multiple(() =>
        {
            Assert.That(area, Is.Not.Null);
            Assert.That(area!.AreaId, Is.EqualTo("chiho:test1"));
            Assert.That(area.SongIds, Is.EquivalentTo(new[] { 42L, 99L }));
            Assert.That(q.Threshold.DisplayName, Is.EqualTo("AP"));
        });
    }
}
