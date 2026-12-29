using System;
using System.Collections.Generic;
using System.Dynamic;
using System.IO;
using System.Linq;
using Marisa.Plugin.Shared.MaiMaiDx;
using Newtonsoft.Json;
using NUnit.Framework;

namespace Marisa.Plugin.Test;

public class ChihoAreaTest
{
    private static readonly Lazy<(ChihoData Chiho, MaiMaiSong[] Songs, string[] Charters, string[] Artists)> Catalog =
        new(LoadRealAssets);

    private static (ChihoData Chiho, MaiMaiSong[] Songs, string[] Charters, string[] Artists) LoadRealAssets()
    {
        var repoRoot = Path.GetFullPath(Path.Combine(TestContext.CurrentContext.TestDirectory, "..", "..", "..", ".."));
        var assetsDir = Path.Join(repoRoot, "Marisa.Frontend", "public", "assets", "maimai");
        var chiho = ChihoData.FromFile(Path.Join(assetsDir, ChihoData.FileName));
        var songs = JsonConvert.DeserializeObject<ExpandoObject[]>(File.ReadAllText(Path.Join(assetsDir, "SongInfo.json")))!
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

    [TestCase("天界区域5完成表",       "chiho:250003", "天界区域5")]
    [TestCase("天界5区域完成表",       "chiho:250003", "天界区域5")]
    [TestCase("天界ちほー5完成表",     "chiho:250003", "天界区域5")]
    [TestCase("天界5ちほー完成表",     "chiho:250003", "天界区域5")]
    [TestCase("青春区域完成表",        "chiho:2",      "青春区域")]
    [TestCase("青春ちほー完成表",      "chiho:2",      "青春区域")]
    [TestCase("Phigros区域完成表",     "chiho:name:Phigros区域", "Phigros区域")]
    [TestCase("10周年纪念区域完成表",  "chiho:250007", "10周年纪念区域")]
    [TestCase("天界系列完成表",        "series:天界",  "天界系列")]
    [TestCase("天界系列区域完成表",    "series:天界",  "天界系列")]
    [TestCase("大都会系列完成表",      "series:大都会", "大都会系列")]
    [TestCase("神様エリア完成表",      "overworld:god", "神明大区域")]
    [TestCase("白之门完成表",          "overworld:god", "神明大区域")]
    [TestCase("黑之门完成表",          "overworld:apocalypse", "终末大区域")]
    [TestCase("黒之门完成表",          "overworld:apocalypse", "终末大区域")]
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
