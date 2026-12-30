using System;
using System.Collections.Generic;
using System.Dynamic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Newtonsoft.Json.Linq;
using Marisa.Plugin.Shared.MaiMaiDx;
using NUnit.Framework;

namespace Marisa.Plugin.Test;

public class MaiMaiDxPlateDataTest
{
    // 含合作名义"サファ太 vs 翠楼屋"，验证 substring 命中。"rintaro soma" 同时进 charters + artists
    // (见下) 用于 CharterOrArtist union case。
    private static readonly IReadOnlyCollection<string> Charters =
    [
        "翠楼屋", "サファ太 vs 翠楼屋", "Jack", "はっぴー", "ロシェ@ペンギン", "rioN", "rintaro soma",
        "超七味星人", "隅田川星人", // 名字含版本代字（超=GreeN / 星=UNiVERSE），验证反查保护
        "Revo@LC",                 // 别名"Revo"是它的子串，验证 CharterAlias 反查保护
        "JAQ", "Jack & Licorice Gunjyo", "群青リコリス", // Jack/群青リコリス 未设别名（可打），验证解析正确
        "某S氏", "舞舞10年ズ（チャンとはっぴー）",
    ];

    // 含合作名义"sasakure.UK x DECO*27"，验证 substring 命中；"HIMEHINA" 验证纯 artist 单边命中。
    private static readonly IReadOnlyCollection<string> Artists =
    [
        "DECO*27", "sasakure.UK x DECO*27", "HIMEHINA", "rintaro soma", "Various Artists",
        "A-One", "SAMBA MASTER 佐藤", "Sta",
    ];

    private static PlateData.Query MustParse(string raw)
    {
        var ok = PlateData.TryParse(raw, Charters, Artists, out var query, out var error);
        Assert.That(ok, Is.True, $"parse failed for '{raw}': {error?.Kind}/{error?.Detail}");
        return query!;
    }

    private static PlateData.ParseError MustFail(string raw)
    {
        var ok = PlateData.TryParse(raw, Charters, Artists, out _, out var error);
        Assert.That(ok, Is.False, $"parse unexpectedly succeeded for '{raw}'");
        return error!;
    }

    private static (IReadOnlyCollection<string> Charters, IReadOnlyCollection<string> Artists) LoadKnownNames()
    {
        var repositoryRoot = Directory.GetParent(Environment.CurrentDirectory)!.Parent!.Parent!.Parent!.ToString();
        var path = Path.Join(repositoryRoot, "Marisa.Frontend", "public", "assets", "maimai", "SongInfo.json");
        using var document = JsonDocument.Parse(File.ReadAllText(path));

        var charters = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var artists = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var song in document.RootElement.EnumerateArray())
        {
            var basicInfo = song.GetProperty("basic_info");
            var artist = basicInfo.GetProperty("artist").GetString();
            if (!string.IsNullOrWhiteSpace(artist)) artists.Add(artist);

            foreach (var chart in song.GetProperty("charts").EnumerateArray())
            {
                var charter = chart.GetProperty("charter").GetString();
                if (!string.IsNullOrWhiteSpace(charter) && charter != "-") charters.Add(charter);
            }
        }

        return (charters, artists);
    }

    private static MaiMaiSong CreateSong(long id, string version)
    {
        dynamic song = new ExpandoObject();
        song.id = id.ToString();
        song.title = $"song-{id}";
        song.type = "SD";

        dynamic basicInfo = new ExpandoObject();
        basicInfo.title = $"song-{id}";
        basicInfo.artist = "artist";
        basicInfo.genre = "genre";
        basicInfo.bpm = 120;
        basicInfo.release_date = "2024-01-01";
        basicInfo.from = version;
        basicInfo.is_new = false;
        song.basic_info = basicInfo;

        song.ds = new[] { 3.0, 7.0, 10.0, 12.0, 13.0 };
        song.level = new[] { "3", "7", "10", "12", "13" };
        song.charts = Enumerable.Range(0, 5).Select(_ =>
        {
            dynamic chart = new ExpandoObject();
            chart.notes = new long[] { 100, 10, 10, 0 };
            chart.charter = "-";
            return chart;
        }).ToArray();

        return new MaiMaiSong(song);
    }

    [TestCase(602)]
    [TestCase(MaiMaiDraw.MaxPlateRenderCharts)]
    public void PlateWithinLimit_KeepsEveryChartAndOriginalTitle(int count)
    {
        var pairs = Enumerable.Range(1, count).Select(i => (12.0, 3, CreateSong(i, "maimai"))).ToArray();
        const string title = "舞将完成表";
        var (payload, companion) = MaiMaiDraw.BuildPlateProgressPayload(MustParse(title), pairs, [],
            new Dictionary<(long, int), SongScore>(), title);
        Assert.That(payload.Title, Is.EqualTo(title));
        Assert.That(companion, Is.Null);
        Assert.That(JArray.FromObject(payload.GroupedSongs).Single()["x"]!.Count(), Is.EqualTo(count));
    }

    [Test]
    public void HugePlate_KeepsOnlyContiguousWholeLevels_AndReportsAll1226Charts()
    {
        const string title = "真超檄橙晓桃樱紫堇白雪辉熊爽祭双镜彩丸将完成表";
        var query = MustParse(title);
        var levels = new[] { ("15", 15.0, 2), ("14+", 14.8, 66), ("14", 14.1, 152),
            ("13+", 13.7, 300), ("13", 13.1, 346), ("12+", 12.7, 290), ("9", 9.0, 70) };
        var id = 20000;
        var pairs = levels.SelectMany(g => Enumerable.Range(0, g.Item3).Select(i =>
        {
            var song = CreateSong(++id, "maimai");
            song.Levels[3] = g.Item1;
            song.Constants[3] = g.Item2 + (i % 2) / 10.0;
            return (Constant: song.Constants[3], LevelIdx: 3, Song: song);
        })).ToArray();
        var scores = pairs.ToDictionary(p => (p.Song.Id, 3), p => new SongScore
        {
            Achievement = p.Song.Id % 2 == 0 ? 100 : 99.9999
        });
        scores[(pairs[0].Song.Id, 4)] = new SongScore { Achievement = 101 };
        var (payload, companion) = MaiMaiDraw.BuildPlateProgressPayload(query, pairs.Reverse().ToArray(), [], scores, title);
        var groups = JArray.FromObject(payload.GroupedSongs);
        Assert.That(groups.Select(g => (string?)g["Key"]), Is.EqualTo(new[] { "15", "14+", "14", "13+" }));
        Assert.That(groups.Select(g => g["x"]!.Count()), Is.EqualTo(new[] { 2, 66, 152, 300 }));
        var kept = pairs.Take(520).OrderByDescending(t => t.Constant).ThenBy(t => t.Song.Id).ToList();
        Assert.That(groups.SelectMany(g => g["x"]!).Select(t => (long)t["Item3"]!["Id"]!),
            Is.EqualTo(kept.Select(t => t.Song.Id)));
        Assert.That(payload.Scores.Keys, Is.EquivalentTo(kept.Select(t => (t.Song.Id, 3))));
        Assert.That(payload.Scores.Count, Is.LessThanOrEqualTo(MaiMaiDraw.MaxPlateRenderCharts));
        Assert.That(payload.Title, Is.EqualTo(title + "（≥13+）"));
        Assert.That(companion, Does.Contain("已完成 613 / 1226，剩余 613").And.Contain("≥13+ 共 520 张")
            .And.Contain("mai 真-辉13完成表"));
    }

    [Test]
    public void OversizedHighestLevel_CutsByConstantThenSongAndDifficulty()
    {
        const string title = "舞将完成表";
        var songs = Enumerable.Range(1, 321).Select(i => CreateSong(i, "maimai")).ToList();
        foreach (var song in songs) song.Levels[3] = song.Levels[4] = "13";
        var pairs = songs.SelectMany(song => new[] { 4, 3 }.Select(idx =>
            (Constant: song.Id % 2 == 0 ? 13.5 : 13.0, LevelIdx: idx, Song: song))).ToArray();
        var (payload, companion) = MaiMaiDraw.BuildPlateProgressPayload(MustParse(title), pairs, [],
            new Dictionary<(long, int), SongScore>(), title);
        var group = JArray.FromObject(payload.GroupedSongs).Single();
        var charts = group["x"]!.Select(t => ((double)t["Item1"]!, (long)t["Item3"]!["Id"]!, (int)t["Item2"]!));
        Assert.That(charts, Is.EqualTo(pairs.OrderByDescending(t => t.Constant)
            .ThenBy(t => t.Song.Id).ThenBy(t => t.LevelIdx).Take(620).Select(t => (t.Constant, t.Song.Id, t.LevelIdx))));
        Assert.That(payload.Title, Is.EqualTo(title + "（高定数前620张）"));
        Assert.That(companion, Does.Contain("已完成 0 / 642，剩余 642").And.Contain("高定数前 620 张"));
    }

    [Test]
    public void ExplicitLevel_UsesConstantGroupsAndCountsDxScoreFromChartNotes()
    {
        const string title = "13完成表";
        var query = MustParse(title) with { Threshold = new(PlateData.Dimension.DxScore, 4, "4★") };
        var pairs = Enumerable.Range(1, 630).Select(i => (i <= 600 ? 13.5 : 13.4, 4, CreateSong(i, "maimai"))).ToArray();
        var scores = new Dictionary<(long, int), SongScore>
        {
            [(1, 4)] = new() { DxScore = 342 }, // 95% of 120 notes x 3
            [(2, 4)] = new() { DxScore = 341 },
            [(630, 4)] = new() { DxScore = 360 },
            [(1, 3)] = new() { DxScore = 360 }
        };
        var (payload, companion) = MaiMaiDraw.BuildPlateProgressPayload(query, pairs, [], scores, title);
        var json = JObject.FromObject(payload);
        Assert.That((string?)json["GroupedSongs"]![0]!["Key"], Is.EqualTo("13.5"));
        Assert.That((long)json["GroupedSongs"]![0]!["x"]![0]!["Item3"]!["MaxDx"]!, Is.EqualTo(360));
        Assert.That(((JObject)json["Scores"]!).Properties().Select(p => p.Name),
            Is.EquivalentTo(new[] { "(1, 4)", "(2, 4)" }));
        Assert.That(companion, Does.Contain("已完成 2 / 630，剩余 628").And.Contain("≥13.5 共 600 张"));
    }

    [TestCase(PlateData.Dimension.Fc, 3, "ap", "fcp")]
    [TestCase(PlateData.Dimension.Fs, 4, "fdx", "fsp")]
    public void PlateCompletion_UsesOrdinalAndRejectsMissingScores(PlateData.Dimension dim, int level, string pass, string fail)
    {
        var song = CreateSong(1, "maimai");
        var threshold = new PlateData.Threshold(dim, level, "");
        Assert.That(PlateData.IsSatisfied(threshold, new SongScore { Fc = pass, Fs = pass }, song, 3), Is.True);
        Assert.That(PlateData.IsSatisfied(threshold, new SongScore { Fc = fail, Fs = fail }, song, 3), Is.False);
        Assert.That(PlateData.IsSatisfied(threshold, null, song, 3), Is.False);
    }

    [TestCase("真大将完成表",   "真",        13)]
    [TestCase("真将完成表",     "真",        12)]
    [TestCase("真代SSS+完成表", "真",        13)]
    [TestCase("真代SSS完成表",  "真",        12)]
    [TestCase("真SSS完成表",    "真",        12)]
    [TestCase("真sss完成表",    "真",        12)]
    public void ParsesPlateAchievement(string raw, string kanji, int level)
    {
        var query = MustParse(raw);
        Assert.That(query.Selectors.Single(), Is.InstanceOf<PlateData.Selector.Plate>());
        var plate = (PlateData.Selector.Plate)query.Selectors.Single();
        Assert.That(plate.Kanji, Is.EqualTo(kanji));
        Assert.That(query.Threshold.Dim, Is.EqualTo(PlateData.Dimension.Achievement));
        Assert.That(query.Threshold.Level, Is.EqualTo(level));
    }

    [TestCase("熊将完成表",   new[] { "maimai でらっくす" })]
    [TestCase("华将完成表",   new[] { "maimai でらっくす" })] // 简体华
    [TestCase("華将完成表",   new[] { "maimai でらっくす" })] // 繁体華
    [TestCase("镜将完成表",   new[] { "maimai でらっくす PRiSM" })] // 简体镜
    [TestCase("鏡将完成表",   new[] { "maimai でらっくす PRiSM" })]
    [TestCase("彩将完成表",   new[] { "maimai でらっくす PRiSM PLUS" })]
    [TestCase("丸将完成表",   new[] { "maimai でらっくす CiRCLE", "maimai でらっくす CiRCLE PLUS" })]
    [TestCase("廻将完成表",   new[] { "maimai でらっくす CiRCLE", "maimai でらっくす CiRCLE PLUS" })]
    [TestCase("回将完成表",   new[] { "maimai でらっくす CiRCLE", "maimai でらっくす CiRCLE PLUS" })]
    [TestCase("辉将完成表",   new[] { "maimai FiNALE" })]    // 简体辉
    [TestCase("輝将完成表",   new[] { "maimai FiNALE" })]
    [TestCase("真将完成表",   new[] { "maimai", "maimai PLUS" })] // 真双 from
    public void PlateMapsToCorrectVersions(string raw, string[] expected)
    {
        var query = MustParse(raw);
        var plate = (PlateData.Selector.Plate)query.Selectors.Single();
        Assert.That(plate.Versions, Is.EquivalentTo(expected));
    }

    [Test]
    public void FinaleAndEarlierPlateMapsToOldVersions()
    {
        var query = MustParse("舞将完成表");
        var plate = query.Selectors.OfType<PlateData.Selector.Plate>().Single();

        Assert.That(plate.Kanji, Is.EqualTo("舞"));
        Assert.That(plate.Scope, Is.EqualTo(PlateData.PlateScope.FinaleAndEarlier));
        Assert.That(plate.Versions, Is.EqualTo(new[]
        {
            "maimai",
            "maimai PLUS",
            "maimai GreeN",
            "maimai GreeN PLUS",
            "maimai ORANGE",
            "maimai ORANGE PLUS",
            "maimai PiNK",
            "maimai PiNK PLUS",
            "maimai MURASAKi",
            "maimai MURASAKi PLUS",
            "maimai MiLK",
            "MiLK PLUS",
            "maimai FiNALE",
        }));
    }

    [TestCase("翠楼屋将完成表",     "翠楼屋", 12)]
    [TestCase("Jack神完成表",       "Jack",   3)]    // Fc=ap
    [TestCase("rioN大将完成表",     "rioN",   13)]
    [TestCase("はっぴー理论值完成表", "はっぴー", 4)]   // Fc=app
    public void ParsesCharter(string raw, string charter, int level)
    {
        var query = MustParse(raw);
        Assert.That(query.Selectors.Single(), Is.InstanceOf<PlateData.Selector.Charter>());
        var c = (PlateData.Selector.Charter)query.Selectors.Single();
        Assert.That(c.Name, Is.EqualTo(charter));
        Assert.That(query.Threshold.Level, Is.EqualTo(level));
    }

    [TestCase("某S氏")]
    [TestCase("舞舞10年ズ")]
    public void ReservedThresholdTokenInsideCharterNameIsNotStripped(string charter)
    {
        var query = MustParse($"{charter}完成表");

        Assert.That(query.Selectors.Single(), Is.InstanceOf<PlateData.Selector.Charter>());
        Assert.That(((PlateData.Selector.Charter)query.Selectors.Single()).Name, Is.EqualTo(charter));
        Assert.That(query.Threshold.DisplayName, Is.EqualTo("SSS"));
    }

    [TestCase("A-One")]
    [TestCase("SAMBA MASTER 佐藤")]
    public void ReservedTokenInsideArtistNameIsNotStripped(string artist)
    {
        var query = MustParse($"{artist}完成表");

        Assert.That(query.Selectors.Single(), Is.InstanceOf<PlateData.Selector.Artist>());
        Assert.That(((PlateData.Selector.Artist)query.Selectors.Single()).Name, Is.EqualTo(artist));
        Assert.That(query.Threshold.DisplayName, Is.EqualTo("SSS"));
    }

    [TestCase("某S氏S完成表")]
    [TestCase("S某S氏完成表")]
    public void ExplicitRankOutsideCharterNameStillParses(string raw)
    {
        var query = MustParse(raw);

        Assert.That(((PlateData.Selector.Charter)query.Selectors.Single()).Name, Is.EqualTo("某S氏"));
        Assert.That(query.Threshold.DisplayName, Is.EqualTo("S"));
    }

    [TestCase("某S氏MST完成表")]
    [TestCase("MST某S氏完成表")]
    public void ExplicitDifficultyOutsideCharterNameStillParses(string raw)
    {
        var query = MustParse(raw);

        Assert.That(((PlateData.Selector.Charter)query.Selectors.Single()).Name, Is.EqualTo("某S氏"));
        Assert.That(query.LevelIdxes, Is.EqualTo(new[] { 3 }));
    }

    [Test]
    public void KnownNamesSurviveReservedTokenParsingAloneAndWithFields()
    {
        var (charters, artists) = LoadKnownNames();
        var failures = new List<string>();

        foreach (var name in charters.Concat(artists).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            Check($"{name}完成表", name, "SSS", PlateData.DefaultLevelIdxes);
            Check($"神{name}完成表", name, "AP", PlateData.DefaultLevelIdxes);
            Check($"{name}神完成表", name, "AP", PlateData.DefaultLevelIdxes);
            Check($"MST{name}完成表", name, "SSS", [3]);
            Check($"{name}MST完成表", name, "SSS", [3]);
            Check($"红谱/紫谱 {name}完成表", name, "SSS", [2, 3]);
            Check($"{name} EXP/Re:MASTER完成表", name, "SSS", [2, 4]);
        }

        Assert.That(failures, Is.Empty, string.Join(Environment.NewLine, failures));

        void Check(string raw, string expectedName, string threshold, IReadOnlyList<int> levelIdxes)
        {
            var ok = PlateData.TryParse(raw, charters, artists, out var query, out var error);
            var charterHit = charters.Concat(PlateData.CharterIdentityMap.Keys)
                .Any(name => name.Contains(expectedName, StringComparison.OrdinalIgnoreCase));
            var artistHit = artists.Any(name => name.Contains(expectedName, StringComparison.OrdinalIgnoreCase));
            var expectedType = charterHit && artistHit ? typeof(PlateData.Selector.CharterOrArtist)
                : charterHit ? typeof(PlateData.Selector.Charter) : typeof(PlateData.Selector.Artist);
            var nameSelectors = query?.Selectors.Where(x => x is
                PlateData.Selector.Charter or PlateData.Selector.Artist or PlateData.Selector.CharterOrArtist).ToList();
            if (!ok || nameSelectors is not { Count: 1 } || nameSelectors[0].Display != expectedName ||
                nameSelectors[0].GetType() != expectedType ||
                query!.Selectors.Count != 1 || query.Threshold.DisplayName != threshold ||
                !query.LevelIdxes.SequenceEqual(levelIdxes))
            {
                failures.Add($"{raw} => {error?.Kind}/{error?.Detail}; " +
                             $"selectors={string.Join(',', query?.Selectors.Select(x => $"{x.GetType().Name}:{x.Display}") ?? [])}; " +
                             $"threshold={query?.Threshold.DisplayName}; levels={string.Join(',', query?.LevelIdxes ?? [])}");
            }
        }
    }

    [TestCase("术力口将完成表",  "niconico & VOCALOID")]
    [TestCase("V家舞舞完成表",   "niconico & VOCALOID")]
    [TestCase("v家将完成表",     "niconico & VOCALOID")]
    [TestCase("nico将完成表",    "niconico & VOCALOID")]
    [TestCase("nico&vocaloid完成表", "niconico & VOCALOID")]
    [TestCase("niconico&vocaloid完成表", "niconico & VOCALOID")]
    [TestCase("niconico＆vocaloid完成表", "niconico & VOCALOID")]
    [TestCase("niconico与vocaloid完成表", "niconico & VOCALOID")]
    [TestCase("东方神完成表",    "东方Project")]
    [TestCase("东方project神完成表", "东方Project")]
    [TestCase("東方project神完成表", "东方Project")]
    [TestCase("touhou神完成表",  "东方Project")]
    [TestCase("击中极完成表",    "音击&中二节奏")]
    [TestCase("音击中二完成表",  "音击&中二节奏")]
    [TestCase("音击&中二完成表", "音击&中二节奏")]
    [TestCase("音击＆中二完成表", "音击&中二节奏")]
    [TestCase("音击/中二完成表", "音击&中二节奏")]
    [TestCase("音击与中二完成表", "音击&中二节奏")]
    [TestCase("音击和中二完成表", "音击&中二节奏")]
    [TestCase("音击中二节奏完成表", "音击&中二节奏")]
    [TestCase("音击&中二节奏完成表", "音击&中二节奏")]
    [TestCase("中二音击完成表",  "音击&中二节奏")]
    [TestCase("オンゲキ＆CHUNITHM完成表", "音击&中二节奏")]
    [TestCase("オンゲキ&CHUNITHM完成表", "音击&中二节奏")]
    [TestCase("ongeki&chunithm完成表", "音击&中二节奏")]
    [TestCase("流行将完成表",    "流行&动漫")]
    [TestCase("动漫将完成表",    "流行&动漫")]
    [TestCase("流行动漫大将完成表", "流行&动漫")]
    [TestCase("流行&动漫完成表", "流行&动漫")]
    [TestCase("流行＆动漫完成表", "流行&动漫")]
    [TestCase("流行/动漫完成表", "流行&动漫")]
    [TestCase("流行与动漫完成表", "流行&动漫")]
    [TestCase("流行和动漫完成表", "流行&动漫")]
    [TestCase("pops&anime完成表", "流行&动漫")]
    [TestCase("pops＆anime完成表", "流行&动漫")]
    [TestCase("其他SSS+完成表",   "其他游戏")]
    [TestCase("其他游戏将完成表", "其他游戏")]
    [TestCase("游戏将完成表",     "其他游戏")]
    [TestCase("variety将完成表",  "其他游戏")]
    [TestCase("其他品种将完成表", "其他游戏")]
    [TestCase("宴会场FC完成表",   "宴会場")]
    [TestCase("宴谱FC完成表",     "宴会場")]
    [TestCase("utage将完成表",    "宴会場")]
    [TestCase("舞萌将完成表",     "舞萌")]
    [TestCase("舞萌dx将完成表",   "舞萌")]
    [TestCase("maimai将完成表",   "舞萌")]
    [TestCase("原创将完成表",     "舞萌")]
    [TestCase("东方Project将完成表", "东方Project")] // 全名直传
    public void ParsesGenre(string raw, string fullName)
    {
        var query = MustParse(raw);
        Assert.That(query.Selectors.Single(), Is.InstanceOf<PlateData.Selector.Genre>());
        var g = (PlateData.Selector.Genre)query.Selectors.Single();
        Assert.That(g.FullName, Is.EqualTo(fullName));
    }

    [TestCase("音击中二13.9神完成表", "音击&中二节奏", 13.9, "AP")]
    [TestCase("音击&中二13.9神完成表", "音击&中二节奏", 13.9, "AP")]
    [TestCase("音击 中二 13.9神完成表", "音击&中二节奏", 13.9, "AP")]
    [TestCase("流行 动漫 14.2将完成表", "流行&动漫", 14.2, "SSS")]
    [TestCase("niconico vocaloid 13.5神完成表", "niconico & VOCALOID", 13.5, "AP")]
    public void CompoundAndSameGenreAliasesParseWithoutDuplicateGenreConflict(
        string raw, string expectedGenre, double expectedConstant, string expectedThreshold)
    {
        var query = MustParse(raw);
        Assert.Multiple(() =>
        {
            Assert.That(query.Selectors, Has.Exactly(2).Items);
            Assert.That(query.Selectors.OfType<PlateData.Selector.Genre>().Single().FullName, Is.EqualTo(expectedGenre));
            Assert.That(query.Selectors.OfType<PlateData.Selector.Constant>().Single().Value, Is.EqualTo(expectedConstant).Within(0.001));
            Assert.That(query.Threshold.DisplayName, Is.EqualTo(expectedThreshold));
            Assert.That(query.LevelIdxes, Is.EqualTo(new[] { 0, 1, 2, 3, 4 }));
        });
    }

    [TestCase("舞萌完成表")]
    [TestCase("舞萌dx完成表")]
    [TestCase("maimai完成表")]
    public void MaimaiGenreAliasesDoNotCollideWithWuPlate(string raw)
    {
        var query = MustParse(raw);
        Assert.Multiple(() =>
        {
            Assert.That(query.Selectors, Has.None.InstanceOf<PlateData.Selector.Plate>());
            Assert.That(query.Selectors.OfType<PlateData.Selector.Genre>().Single().FullName, Is.EqualTo("舞萌"));
            Assert.That(query.LevelIdxes, Is.EqualTo(new[] { 3, 4 }));
        });
    }

    [Test]
    public void UtageAliasDefaultsToAllDifficultiesAndDoesNotCollideWithArtistTag()
    {
        var okUtage = PlateData.TryParse("utage完成表", Charters, [.. Artists, "TAG"], out var utageQuery, out var utageErr);
        var okTag = PlateData.TryParse("TAG完成表", Charters, [.. Artists, "TAG"], out var tagQuery, out var tagErr);

        Assert.Multiple(() =>
        {
            Assert.That(okUtage, Is.True, $"utage failed: {utageErr}");
            Assert.That(utageQuery!.Selectors.OfType<PlateData.Selector.Genre>().Single().FullName, Is.EqualTo("宴会場"));
            Assert.That(utageQuery.LevelIdxes, Is.EqualTo(new[] { 0, 1, 2, 3, 4 }));

            Assert.That(okTag, Is.True, $"TAG failed: {tagErr}");
            Assert.That(tagQuery!.Selectors.OfType<PlateData.Selector.Artist>().Single().Name, Is.EqualTo("TAG"));
        });
    }

    [TestCase("nicolas完成表", "nicolas")]
    [TestCase("outage完成表", "outage")]
    [TestCase("maimaier完成表", "maimaier")]
    [TestCase("varietys完成表", "varietys")]
    public void AsciiGenreAliasesRespectWordBoundariesForUnknownNames(string raw, string expectedCharter)
    {
        var query = MustParse(raw);
        Assert.Multiple(() =>
        {
            Assert.That(query.Selectors, Has.None.InstanceOf<PlateData.Selector.Genre>());
            Assert.That(query.Selectors.OfType<PlateData.Selector.Charter>().Single().Name, Is.EqualTo(expectedCharter));
        });
    }

    [TestCase("东方舞萌完成表")]
    [TestCase("音击中二东方完成表")]
    [TestCase("流行动漫V家完成表")]
    [TestCase("其他游戏舞萌完成表")]
    public void Conflict_DistinctGenresStillReturnConflictingCategoryError(string raw)
    {
        var err = MustFail(raw);
        Assert.That(err.Kind, Is.EqualTo(PlateData.ErrorKind.ConflictingSelector));
        Assert.That(err.Detail, Is.EqualTo("类别"));
    }

    [TestCase("丸将完成表",   "丸")]
    [TestCase("丸代神完成表", "丸")]
    [TestCase("廻将完成表",   "廻")]
    [TestCase("廻代神完成表", "廻")]
    [TestCase("回将完成表",   "回")]
    [TestCase("回代神完成表", "回")]
    public void ParsesCirclePlateWithOptionalDaiSuffix(string raw, string kanji)
    {
        var plate = MustParse(raw).Selectors.OfType<PlateData.Selector.Plate>().Single();
        Assert.That(plate.Kanji, Is.EqualTo(kanji));
        Assert.That(plate.Versions, Is.EqualTo(new[] { "maimai でらっくす CiRCLE", "maimai でらっくす CiRCLE PLUS" }));
    }

    [TestCase("丸")]
    [TestCase("廻")]
    [TestCase("回")]
    public void CirclePlateAliasesSelectCombinedDx2027AndExcludeMagicalSongs(string kanji)
    {
        var songs = new[]
        {
            CreateSong(90001, "maimai でらっくす CiRCLE"),
            CreateSong(90002, "maimai でらっくす CiRCLE PLUS"),
            CreateSong(90003, "maimai でらっくす MAGiCAL")
        };
        var query = MustParse($"{kanji}神完成表");
        Assert.That(PlateData.SelectCharts(query, songs).Select(x => (x.Song.Id, x.LevelIdx)),
            Is.EqualTo(new[] { (90001L, 3), (90002L, 3) }));
        Assert.That(PlateData.PlateVersionMap.Values.SelectMany(x => x),
            Does.Not.Contain("maimai でらっくす MAGiCAL"));
    }

    [Test]
    public void DoesNotStripDaiForCharter()
    {
        // "翠楼屋代" 不能被剥成"翠楼屋" — "代"后缀仅对版本代字生效。
        // charter 阶段总是接受，于是 selector 落到 Charter("翠楼屋代")，handler 在
        // SelectChartsForQuery 里 substring 找不到任何含"翠楼屋代"的真 charter 名，
        // 报 "没有找到歌曲"。这里只验证解析层。
        var query = MustParse("翠楼屋代将完成表");
        Assert.That(query.Selectors.Single(), Is.InstanceOf<PlateData.Selector.Charter>());
        Assert.That(((PlateData.Selector.Charter)query.Selectors.Single()).Name, Is.EqualTo("翠楼屋代"));
    }

    [Test]
    public void AcceptsArbitraryCharterStringAsCharter()
    {
        // "张顺飞" 不存在 — 但因为不是代字也不是 genre alias，按规则当 charter 接受。
        // 真不真存在由 SelectChartsForQuery 里的 substring 匹配决定（找不到时 handler 报 0 首）。
        var query = MustParse("张顺飞将完成表");
        Assert.That(query.Selectors.Single(), Is.InstanceOf<PlateData.Selector.Charter>());
        Assert.That(((PlateData.Selector.Charter)query.Selectors.Single()).Name, Is.EqualTo("张顺飞"));
    }

    [Test]
    public void RejectsNotPlateCommand()
    {
        Assert.That(MustFail("真将").Kind, Is.EqualTo(PlateData.ErrorKind.NotPlateCommand));
        Assert.That(MustFail("hello world").Kind, Is.EqualTo(PlateData.ErrorKind.NotPlateCommand));
    }

    [Test]
    public void RejectsEmptyQuery()
    {
        Assert.That(MustFail("完成表").Kind, Is.EqualTo(PlateData.ErrorKind.EmptyQuery));
        Assert.That(MustFail("  完成表  ").Kind, Is.EqualTo(PlateData.ErrorKind.EmptyQuery));
    }

    // ──────────────────────────────────────────────────────────────────────
    // 缺省 fallback：阈值未指定时默认 SSS（"将"）。难度未指定时，
    // 版本代字查询默认 MASTER；其它查询默认 MASTER + Re:MASTER。
    // ──────────────────────────────────────────────────────────────────────

    [TestCase("真完成表",   "真",   12)]   // selector=Plate, default SSS + MASTER
    [TestCase("真代完成表", "真",   12)]   // 含可选"代"
    [TestCase("熊完成表",   "熊",   12)]
    public void DefaultsToSssWhenThresholdMissingForPlate(string raw, string kanji, int level)
    {
        var q = MustParse(raw);
        Assert.That(q.Selectors.Single(), Is.InstanceOf<PlateData.Selector.Plate>());
        Assert.That(((PlateData.Selector.Plate)q.Selectors.Single()).Kanji, Is.EqualTo(kanji));
        Assert.That(q.Threshold.Dim, Is.EqualTo(PlateData.Dimension.Achievement));
        Assert.That(q.Threshold.Level, Is.EqualTo(level));
        Assert.That(q.Threshold.DisplayName, Is.EqualTo("SSS"));
        Assert.That(q.LevelIdxes, Is.EquivalentTo(new[] {3}));
    }

    [TestCase("舞完成表")]
    [TestCase("舞代完成表")]
    public void FinaleAndEarlierPlateDefaultsToMasterRemaster(string raw)
    {
        var q = MustParse(raw);
        Assert.That(q.Selectors.OfType<PlateData.Selector.Plate>().Single().Scope,
            Is.EqualTo(PlateData.PlateScope.FinaleAndEarlier));
        Assert.That(q.Threshold.DisplayName, Is.EqualTo("SSS"));
        Assert.That(q.LevelIdxes, Is.EquivalentTo(new[] {3, 4}));
    }

    [Test]
    public void FinaleAndEarlierPlateExplicitDifficultyKept()
    {
        var q = MustParse("舞红谱完成表");
        Assert.That(q.LevelIdxes, Is.EquivalentTo(new[] {2}));
    }

    [TestCase(144, "maimai PLUS")]  // air's gravity
    [TestCase(240, "maimai GreeN")] // Beat of getting entangled
    [TestCase(261, "maimai GreeN")] // Death Scythe
    [TestCase(108, "maimai PLUS")]  // YA･DA･YO [Reborn]
    public void FinaleAndEarlierPlateExcludesRemasterOutsideWhitelist(long songId, string version)
    {
        var plate = MustParse("舞完成表").Selectors.OfType<PlateData.Selector.Plate>().Single();
        var song = CreateSong(songId, version);

        Assert.That(PlateData.MatchPlate(plate, song, 4), Is.False);
        Assert.That(PlateData.MatchPlate(plate, song, 3), Is.True);
    }

    [TestCase(17,  "maimai")]        // Future
    [TestCase(204, "maimai GreeN")]  // ナイト・オブ・ナイツ
    [TestCase(838, "maimai FiNALE")] // 最終鬼畜妹フランドール・S
    public void FinaleAndEarlierPlateKeepsWhitelistedRemaster(long songId, string version)
    {
        var plate = MustParse("舞完成表").Selectors.OfType<PlateData.Selector.Plate>().Single();
        var song = CreateSong(songId, version);

        Assert.That(PlateData.MatchPlate(plate, song, 4), Is.True);
    }

    [Test]
    public void NormalVersionPlateDoesNotApplyFinaleAndEarlierRemasterExclusion()
    {
        var plate = MustParse("真完成表").Selectors.OfType<PlateData.Selector.Plate>().Single();
        var song = CreateSong(144, "maimai PLUS");

        Assert.That(PlateData.MatchPlate(plate, song, 4), Is.True);
    }

    // ──────────────────────────────────────────────────────────────────────
    // 霸者：特例牌子——舞系同款歌曲（旧框），固定要求全曲达成率 ≥ 80%（A）。
    // ──────────────────────────────────────────────────────────────────────

    [Test]
    public void AllOldVersionsClearPlateImpliesAThreshold()
    {
        var q = MustParse("霸者完成表");
        var plate = q.Selectors.OfType<PlateData.Selector.Plate>().Single();
        Assert.That(plate.Kanji, Is.EqualTo("霸者"));
        Assert.That(plate.Scope, Is.EqualTo(PlateData.PlateScope.FinaleAndEarlier));
        // 与「舞」系同范围（旧框）
        var wuVersions = MustParse("舞完成表").Selectors.OfType<PlateData.Selector.Plate>().Single().Versions;
        Assert.That(plate.Versions, Is.EqualTo(wuVersions));
        // 固定要求全曲达成率 ≥ A（80%）
        Assert.That(q.Threshold.Dim, Is.EqualTo(PlateData.Dimension.Achievement));
        Assert.That(q.Threshold.Level, Is.EqualTo(5));
        Assert.That(q.Threshold.DisplayName, Is.EqualTo("A"));
        // FinaleAndEarlier scope → 默认 MASTER + Re:MASTER
        Assert.That(q.LevelIdxes, Is.EquivalentTo(new[] {3, 4}));
    }

    [Test]
    public void AllOldVersionsClearPlateKeepsThresholdWithExplicitDifficulty()
    {
        var q = MustParse("霸者红谱完成表");
        Assert.That(q.Selectors.OfType<PlateData.Selector.Plate>().Single().Kanji, Is.EqualTo("霸者"));
        Assert.That(q.Threshold.DisplayName, Is.EqualTo("A"));
        Assert.That(q.LevelIdxes, Is.EquivalentTo(new[] {2}));
    }

    [Test]
    public void AllOldVersionsClearPlateRemasterAndRevivalHandling()
    {
        var plate = MustParse("霸者完成表").Selectors.OfType<PlateData.Selector.Plate>().Single();

        // 白名单内 Re:MASTER 计入（最終鬼畜妹フランドール・S 838）
        Assert.That(PlateData.MatchPlate(plate, CreateSong(838, "maimai FiNALE"), 4), Is.True);
        // 白名单外 Re:MASTER 不计入，但 MASTER 计入（air's gravity 144）
        Assert.That(PlateData.MatchPlate(plate, CreateSong(144, "maimai PLUS"), 4), Is.False);
        Assert.That(PlateData.MatchPlate(plate, CreateSong(144, "maimai PLUS"), 3), Is.True);
        // 复活曲整曲排除（ヒバナ 792）
        Assert.That(PlateData.MatchPlate(plate, CreateSong(792, "maimai FiNALE"), 3), Is.False);
    }

    // 复活曲：国服删后复活的歌不计入任何版本完成牌（所有难度，含「舞」）。
    [TestCase("白", 688,   "maimai MiLK")]      // 麒麟
    [TestCase("真", 146,   "maimai PLUS")]      // 39
    [TestCase("熊", 10146, "maimai でらっくす")]  // 39（DX 谱）
    [TestCase("菫", 853,   "maimai MURASAKi PLUS")] // 前前前世
    public void RevivalSongExcludedFromItsVersionPlate(string plateKanji, long songId, string version)
    {
        var plate = MustParse($"{plateKanji}完成表").Selectors.OfType<PlateData.Selector.Plate>().Single();
        var song = CreateSong(songId, version);

        Assert.That(PlateData.MatchPlate(plate, song, 3), Is.False);
        Assert.That(PlateData.MatchPlate(plate, song, 0), Is.False);
    }

    // 复活曲在「舞」牌同样整曲排除——含原本在 Re:MASTER 白名单里的 ヒバナ/妄想感傷代償連盟。
    [TestCase(792, "maimai FiNALE")] // ヒバナ
    [TestCase(731, "MiLK PLUS")]     // 妄想感傷代償連盟
    [TestCase(688, "maimai MiLK")]   // 麒麟
    public void RevivalSongExcludedFromFinaleAndEarlierPlate(long songId, string version)
    {
        var plate = MustParse("舞完成表").Selectors.OfType<PlateData.Selector.Plate>().Single();
        var song = CreateSong(songId, version);

        Assert.That(PlateData.MatchPlate(plate, song, 3), Is.False);
        Assert.That(PlateData.MatchPlate(plate, song, 4), Is.False);
    }

    // 「首发缺席→后补」类（按难度档表现不一致）暂不收录，仍计入对应版本牌。
    [TestCase("橙", 382, "maimai ORANGE")] // おこちゃま戦争
    [TestCase("白", 711, "maimai MiLK")]   // 拝啓ドッペルゲンガー
    public void LaunchAbsentSongStillCountsForPlate(string plateKanji, long songId, string version)
    {
        var plate = MustParse($"{plateKanji}完成表").Selectors.OfType<PlateData.Selector.Plate>().Single();
        var song = CreateSong(songId, version);

        Assert.That(PlateData.MatchPlate(plate, song, 3), Is.True);
    }

    // 魔理沙は…(201)：国服姓名框上线前因合规原因本地临时下架、上线当版复活、日亚服从未删——实测仍计入超牌，不入排除集。
    [Test]
    public void CnLocalCensorRevivalStillCountsForPlate()
    {
        var plate = MustParse("超完成表").Selectors.OfType<PlateData.Selector.Plate>().Single();
        var song = CreateSong(201, "maimai GreeN");

        Assert.That(PlateData.MatchPlate(plate, song, 3), Is.True);
        Assert.That(PlateData.MatchPlate(plate, song, 0), Is.True);
    }

    // ──────────────────────────────────────────────────────────────────────
    // 复活曲：虚拟类别。独立查 = 全部复活曲；与版本代字组合 = 首发自该版本的复活曲。
    // ──────────────────────────────────────────────────────────────────────

    [Test]
    public void RevivalGenreParsesStandalone()
    {
        var q = MustParse("复活曲完成表");
        Assert.That(q.Selectors.Single(), Is.InstanceOf<PlateData.Selector.Revival>());
        Assert.That(q.Threshold.DisplayName, Is.EqualTo("SSS"));          // 默认阈值
        Assert.That(q.LevelIdxes, Is.EquivalentTo(new[] {3, 4}));         // 类别默认 MASTER + Re:MASTER
    }

    [Test]
    public void RevivalGenreParsesWithThreshold()
    {
        var q = MustParse("复活曲神完成表");
        Assert.That(q.Selectors.Single(), Is.InstanceOf<PlateData.Selector.Revival>());
        Assert.That(q.Threshold.Dim, Is.EqualTo(PlateData.Dimension.Fc));
        Assert.That(q.Threshold.DisplayName, Is.EqualTo("AP"));           // 神
    }

    [Test]
    public void RevivalGenreCombinesWithVersionPlate()
    {
        // 真代复活曲 = Plate(真) ∩ Revival；难度默认仍是类别的 [3,4]（不被版本牌的单 MASTER 覆盖）。
        var q = MustParse("真代复活曲完成表");
        Assert.That(q.Selectors, Has.Exactly(2).Items);
        Assert.That(q.Selectors.OfType<PlateData.Selector.Plate>().Single().Kanji, Is.EqualTo("真"));
        Assert.That(q.Selectors.OfType<PlateData.Selector.Revival>().Any(), Is.True);
        Assert.That(q.LevelIdxes, Is.EquivalentTo(new[] {3, 4}));
    }

    [Test]
    public void IsRevivalSongChecksList()
    {
        Assert.That(PlateData.IsRevivalSong(146), Is.True);    // 39（SD）
        Assert.That(PlateData.IsRevivalSong(10146), Is.True);  // 39（DX）
        Assert.That(PlateData.IsRevivalSong(44), Is.True);     // ハッピーシンセサイザ
        Assert.That(PlateData.IsRevivalSong(204), Is.False);   // 非复活曲
    }

    // 「真代复活曲」= 首发自 maimai/maimai PLUS 的复活曲：含 39(SD,146) 与 快乐合成器(44)，不含 39(DX,10146)。
    [Test]
    public void RevivalGenreWithPlateFiltersByOriginVersion()
    {
        var plate = MustParse("真完成表").Selectors.OfType<PlateData.Selector.Plate>().Single();

        // 查询带复活曲 → 绕过排除，按首发版本筛
        Assert.That(PlateData.MatchPlate(plate, CreateSong(146, "maimai PLUS"), 3, includeRevival: true), Is.True);          // 39 SD
        Assert.That(PlateData.MatchPlate(plate, CreateSong(44,  "maimai PLUS"), 3, includeRevival: true), Is.True);          // 快乐合成器
        Assert.That(PlateData.MatchPlate(plate, CreateSong(10146, "maimai でらっくす"), 3, includeRevival: true), Is.False); // 39 DX：版本不属真

        // 普通真牌（不带复活曲）→ 复活曲仍整曲排除
        Assert.That(PlateData.MatchPlate(plate, CreateSong(146, "maimai PLUS"), 3, includeRevival: false), Is.False);
    }

    [Test]
    public void DefaultsToSssWhenThresholdMissingForCharter()
    {
        var q = MustParse("翠楼屋完成表");
        Assert.That(q.Selectors.Single(), Is.InstanceOf<PlateData.Selector.Charter>());
        Assert.That(((PlateData.Selector.Charter)q.Selectors.Single()).Name, Is.EqualTo("翠楼屋"));
        Assert.That(q.Threshold.DisplayName, Is.EqualTo("SSS"));
        // 难度未指定 → 默认 MASTER + Re:MASTER
        Assert.That(q.LevelIdxes, Is.EquivalentTo(new[] {3, 4}));
    }

    [Test]
    public void DefaultsToSssWhenThresholdMissingForCharterWithDifficulty()
    {
        // 阈值缺省 + 难度显式给：threshold=SSS / LevelIdxes=[EXPERT]
        var q = MustParse("翠楼屋红谱完成表");
        Assert.That(q.Selectors.Single(), Is.InstanceOf<PlateData.Selector.Charter>());
        Assert.That(q.Threshold.DisplayName, Is.EqualTo("SSS"));
        Assert.That(q.LevelIdxes, Is.EquivalentTo(new[] {2}));
    }

    // 注：以前 RejectsUnknownThreshold 测 "真完成表" 应该报 UnknownThreshold。改默认 fallback 后
    // 该输入合法 → Plate(真) + SSS + MASTER（见 DefaultsToSssWhenThresholdMissingForPlate）。
    // ErrorKind.UnknownThreshold 整个 enum value 已从 PlateData 移除（dead code）。

    [Test]
    public void LongestThresholdMatchPicksDaiJiang()
    {
        // "真大将完成表" 应取"大将"(SSS+)而非"将"(SSS)
        var query = MustParse("真大将完成表");
        Assert.That(query.Threshold.Level, Is.EqualTo(13)); // SSS+
        Assert.That(query.Threshold.DisplayName, Is.EqualTo("SSS+"));
    }

    [Test]
    public void LongestThresholdMatchPicksFdxPlus()
    {
        var query = MustParse("熊FDX+完成表");
        Assert.That(query.Threshold.Dim, Is.EqualTo(PlateData.Dimension.Fs));
        Assert.That(query.Threshold.Level, Is.EqualTo(5));
        Assert.That(query.Threshold.DisplayName, Is.EqualTo("FDX+"));
    }

    [TestCase(101.0, 13)] // SSS+
    [TestCase(100.5, 13)] // SSS+ 边界
    [TestCase(100.0, 12)] // SSS
    [TestCase(99.9999, 11)] // SS+
    [TestCase(0.0, 0)]      // D
    public void AchievementLevelBoundaries(double ach, int expected)
    {
        Assert.That(PlateData.AchievementLevel(ach), Is.EqualTo(expected));
    }

    [TestCase("",     0)]
    [TestCase("fc",   1)]
    [TestCase("fcp",  2)]
    [TestCase("ap",   3)]
    [TestCase("app",  4)]
    [TestCase("xxx",  0)]
    public void FcLevelMapping(string fc, int expected)
    {
        Assert.That(PlateData.FcLevel(fc), Is.EqualTo(expected));
    }

    [TestCase("",     0)]
    [TestCase("sync", 1)]
    [TestCase("fs",   2)]
    [TestCase("fsp",  3)]
    [TestCase("fdx",  4)]
    [TestCase("fdxp", 5)]
    public void FsLevelMapping(string fs, int expected)
    {
        Assert.That(PlateData.FsLevel(fs), Is.EqualTo(expected));
    }

    [TestCase("真代SSS+紫谱完成表",    3)]
    [TestCase("真代SSS+MASTER完成表",  3)]
    [TestCase("真代SSS+MST完成表",     3)]
    [TestCase("真代SSS+红谱完成表",    2)]
    [TestCase("真代SSS+EXPERT完成表",  2)]
    [TestCase("真代SSS+EXP完成表",     2)]
    [TestCase("真代SSS+expert完成表",  2)]   // case-insensitive
    [TestCase("熊AP+黄谱完成表",       1)]
    [TestCase("熊AP+ADVANCED完成表",   1)]
    [TestCase("熊AP+ADV完成表",        1)]
    [TestCase("鏡神绿谱完成表",        0)]
    [TestCase("鏡神BASIC完成表",       0)]
    [TestCase("鏡神BSC完成表",         0)]
    public void DifficultyAliasParsing(string raw, int expectedLevelIdx)
    {
        var query = MustParse(raw);
        Assert.That(query.LevelIdxes, Is.EquivalentTo(new[] {expectedLevelIdx}));
    }

    [Test]
    public void DifficultySingleKanjiNotAccepted()
    {
        // 单字"红"不在 difficulty alias map（避免跟未来代字冲突，要写就写"红谱"或"EXPERT"）。
        // multi-selector 解析下，"真代SSS+红完成表" 剥阈值后剩"真代红"
        //   → "真代" 作 Plate(真), 单字"红"作 Charter（catch-all，handler 找不到含"红"的谱师报 0 首）。
        // 含版本代字，未显式指定难度时默认 MASTER。
        var q = MustParse("真代SSS+红完成表");
        Assert.That(q.LevelIdxes, Is.EquivalentTo(new[] {3}), "single '红' must not be parsed as difficulty");
        Assert.That(q.Threshold.DisplayName, Is.EqualTo("SSS+"));
        Assert.That(q.Selectors, Has.Exactly(2).Items);
        Assert.That(q.Selectors.OfType<PlateData.Selector.Plate>().Single().Kanji, Is.EqualTo("真"));
        Assert.That(q.Selectors.OfType<PlateData.Selector.Charter>().Single().Name, Is.EqualTo("红"));
    }

    [TestCase("真代神白谱完成表", 4)]
    [TestCase("真代神Re:MASTER完成表", 4)]
    [TestCase("熊代将re:master完成表", 4)]
    public void RemasterDifficultyParsing(string raw, int expectedLevelIdx)
    {
        Assert.That(MustParse(raw).LevelIdxes, Is.EquivalentTo(new[] {expectedLevelIdx}));
    }

    [TestCase("真代13红谱/紫谱理论值完成表")]
    [TestCase("红谱/紫谱理论值真代13完成表")]
    [TestCase("理论值13真代红谱/紫谱完成表")]
    public void MultiDifficulty_UserCommandParsesExactQuery(string raw)
    {
        var q = MustParse(raw);

        Assert.That(q.Selectors, Has.Exactly(2).Items);
        Assert.That(q.Selectors.OfType<PlateData.Selector.Plate>().Single().Kanji, Is.EqualTo("真"));
        Assert.That(q.Selectors.OfType<PlateData.Selector.Level>().Single().Label, Is.EqualTo("13"));
        Assert.That(q.Threshold.Dim, Is.EqualTo(PlateData.Dimension.Fc));
        Assert.That(q.Threshold.Level, Is.EqualTo(4));
        Assert.That(q.Threshold.DisplayName, Is.EqualTo("AP+"));
        Assert.That(q.LevelIdxes, Is.EqualTo(new[] {2, 3}), "difficulty OR set must be canonical and sorted");
    }

    [TestCase("真13+红谱/紫谱完成表")]
    [TestCase("真红谱/紫谱13+完成表")]
    public void MultiDifficulty_LevelPlusIsNotTreatedAsAListConnector(string raw)
    {
        var q = MustParse(raw);

        Assert.That(q.Selectors.OfType<PlateData.Selector.Plate>().Single().Kanji, Is.EqualTo("真"));
        Assert.That(q.Selectors.OfType<PlateData.Selector.Level>().Single().Label, Is.EqualTo("13+"));
        Assert.That(q.LevelIdxes, Is.EqualTo(new[] {2, 3}));
    }

    [TestCase("真红谱/紫谱完成表",     new[] {2, 3})]
    [TestCase("真红谱或紫谱完成表",    new[] {2, 3})]
    [TestCase("真红谱、紫谱完成表",    new[] {2, 3})]
    [TestCase("真红谱／紫谱完成表",    new[] {2, 3})]
    [TestCase("真红谱 紫谱完成表",     new[] {2, 3})]
    [TestCase("真红谱紫谱完成表",      new[] {2, 3})]
    [TestCase("真EXP/MST完成表",       new[] {2, 3})]
    [TestCase("真exp 或 mst完成表",    new[] {2, 3})]
    [TestCase("真EXPERT/紫谱/ReMAS完成表", new[] {2, 3, 4})]
    public void MultiDifficulty_ListsAcceptSupportedConnectorsAndAliases(string raw, int[] expected)
    {
        Assert.That(MustParse(raw).LevelIdxes, Is.EqualTo(expected));
    }

    [TestCase("真红-紫谱完成表",          new[] {2, 3})]
    [TestCase("真红-白谱完成表",          new[] {2, 3, 4})]
    [TestCase("真红谱-白谱完成表",        new[] {2, 3, 4})]
    [TestCase("真红谱 - 白谱完成表",      new[] {2, 3, 4})]
    [TestCase("真EXP-MST完成表",           new[] {2, 3})]
    [TestCase("真红谱－白谱完成表",        new[] {2, 3, 4})]
    [TestCase("真黄-紫谱/白谱完成表",      new[] {1, 2, 3, 4})]
    [TestCase("真绿-白谱完成表",           new[] {0, 1, 2, 3, 4})]
    public void MultiDifficulty_RangesAreInclusiveAndComposeWithLists(string raw, int[] expected)
    {
        Assert.That(MustParse(raw).LevelIdxes, Is.EqualTo(expected));
    }

    [TestCase("真紫谱/红谱完成表",                  new[] {2, 3})]
    [TestCase("真白谱/红谱/MST/BSC完成表",          new[] {0, 2, 3, 4})]
    [TestCase("真MST/MASTER/紫谱/EXP/EXPERT完成表", new[] {2, 3})]
    [TestCase("真Re:MASTER/白谱/ReMAS完成表",       new[] {4})]
    public void MultiDifficulty_IsSortedAndDeduplicatesAliases(string raw, int[] expected)
    {
        Assert.That(MustParse(raw).LevelIdxes, Is.EqualTo(expected));
    }

    [Test]
    public void MultiDifficulty_LongestMatchProtectsRemaster()
    {
        var q = MustParse("真Re:MASTER/MASTER完成表");

        Assert.That(q.LevelIdxes, Is.EqualTo(new[] {3, 4}));
        Assert.That(q.Selectors, Has.Exactly(1).InstanceOf<PlateData.Selector.Plate>());
    }

    [TestCase("真M红谱ST完成表", "MST")]
    [TestCase("真EX红谱PERT完成表", "EXPERT")]
    public void MultiDifficulty_RemovalDoesNotSynthesizeAnotherDifficultyToken(string raw, string remainder)
    {
        var q = MustParse(raw);

        Assert.That(q.LevelIdxes, Is.EqualTo(new[] {2}));
        Assert.That(q.Selectors.OfType<PlateData.Selector.Plate>().Single().Kanji, Is.EqualTo("真"));
        Assert.That(q.Selectors.OfType<PlateData.Selector.Charter>().Single().Name, Is.EqualTo(remainder));
    }

    [Test]
    public void MultiDifficulty_AdjacentAsciiWordsAreNotSplitIntoDifficultyTokens()
    {
        var q = MustParse("真EXPERTMASTER完成表");

        Assert.That(q.LevelIdxes, Is.EqualTo(new[] {3}), "plate default must remain when no bounded token exists");
        Assert.That(q.Selectors.OfType<PlateData.Selector.Plate>().Single().Kanji, Is.EqualTo("真"));
        Assert.That(q.Selectors.OfType<PlateData.Selector.Charter>().Single().Name, Is.EqualTo("EXPERTMASTER"));
    }

    [TestCase("真红谱/紫谱完成表",       new[] {2, 3})]
    [TestCase("13红谱/紫谱完成表",      new[] {2, 3})]
    [TestCase("14.6红谱/紫谱完成表",    new[] {2, 3})]
    [TestCase("宴会场红谱/白谱完成表",  new[] {2, 4})]
    [TestCase("复活曲红谱/白谱完成表",  new[] {2, 4})]
    [TestCase("舞绿谱/白谱完成表",      new[] {0, 4})]
    [TestCase("霸者红谱/紫谱完成表",    new[] {2, 3})]
    public void MultiDifficulty_ExplicitSetOverridesEveryImplicitDefault(string raw, int[] expected)
    {
        Assert.That(MustParse(raw).LevelIdxes, Is.EqualTo(expected));
    }

    [Test]
    public void MultiDifficulty_PreservesSelectorAndSpecialThresholdInteractions()
    {
        var level = MustParse("13红谱/紫谱完成表");
        Assert.That(level.Selectors.Single(), Is.InstanceOf<PlateData.Selector.Level>());

        var constant = MustParse("14.6红谱/紫谱完成表");
        Assert.That(constant.Selectors.Single(), Is.InstanceOf<PlateData.Selector.Constant>());

        var banquet = MustParse("宴会场红谱/白谱完成表");
        Assert.That(banquet.Selectors.OfType<PlateData.Selector.Genre>().Single().FullName, Is.EqualTo("宴会場"));

        var revival = MustParse("复活曲红谱/白谱完成表");
        Assert.That(revival.Selectors.Single(), Is.InstanceOf<PlateData.Selector.Revival>());

        var finale = MustParse("舞绿谱/白谱完成表");
        Assert.That(finale.Selectors.OfType<PlateData.Selector.Plate>().Single().Scope,
            Is.EqualTo(PlateData.PlateScope.FinaleAndEarlier));

        var allClear = MustParse("霸者红谱/紫谱完成表");
        Assert.That(allClear.Selectors.OfType<PlateData.Selector.Plate>().Single().Kanji, Is.EqualTo("霸者"));
        Assert.That(allClear.Threshold.DisplayName, Is.EqualTo("A"));
    }

    [TestCase("真完成表",      new[] {3})]
    [TestCase("13完成表",      new[] {0, 1, 2, 3, 4})]
    [TestCase("14.6完成表",    new[] {0, 1, 2, 3, 4})]
    [TestCase("宴会场完成表",  new[] {0, 1, 2, 3, 4})]
    [TestCase("复活曲完成表",  new[] {3, 4})]
    [TestCase("舞完成表",      new[] {3, 4})]
    [TestCase("霸者完成表",    new[] {3, 4})]
    public void MultiDifficulty_FeatureLeavesExistingDefaultsUnchanged(string raw, int[] expected)
    {
        Assert.That(MustParse(raw).LevelIdxes, Is.EqualTo(expected));
    }

    [TestCase("真白谱-红谱完成表")]
    [TestCase("真MST-EXP完成表")]
    [TestCase("真红谱/完成表")]
    [TestCase("真/红谱完成表")]
    [TestCase("真红谱或完成表")]
    [TestCase("真红谱、完成表")]
    [TestCase("真红谱－完成表")]
    [TestCase("真红谱//紫谱完成表")]
    [TestCase("真红谱/或紫谱完成表")]
    [TestCase("真红谱--紫谱完成表")]
    [TestCase("真红谱-紫谱-白谱完成表")]
    [TestCase("真红谱+紫谱完成表")]
    [TestCase("真红谱,紫谱完成表")]
    [TestCase("真红谱，紫谱完成表")]
    [TestCase("真红/紫谱完成表")]
    [TestCase("真红谱/紫完成表")]
    [TestCase("真红谱/UNKNOWN完成表")]
    public void MultiDifficulty_RejectsDescendingDanglingAndMalformedExpressions(string raw)
    {
        var error = MustFail(raw);

        Assert.That(error.Kind, Is.EqualTo(PlateData.ErrorKind.InvalidDifficulty));
        Assert.That(error.Detail, Is.Not.Null.And.Not.Empty);
    }

    [Test]
    public void MultiDifficulty_ValidExpressionStillRequiresAScopeSelector()
    {
        Assert.That(MustFail("红谱/紫谱完成表").Kind, Is.EqualTo(PlateData.ErrorKind.UnknownSelector));
    }

    [TestCase("紫红谱完成表", "紫", 2)]
    [TestCase("紫白谱完成表", "紫", 4)]
    [TestCase("白红谱完成表", "白", 2)]
    [TestCase("白紫谱完成表", "白", 3)]
    public void MultiDifficulty_ConcatenatedPlateKanjiAndDifficultyKeepLegacyMeaning(
        string raw, string plateKanji, int expectedLevelIdx)
    {
        var q = MustParse(raw);

        Assert.That(q.Selectors.Single(), Is.InstanceOf<PlateData.Selector.Plate>());
        Assert.That(q.Selectors.OfType<PlateData.Selector.Plate>().Single().Kanji, Is.EqualTo(plateKanji));
        Assert.That(q.LevelIdxes, Is.EqualTo(new[] {expectedLevelIdx}));
    }

    [TestCase("真绿完成表", "绿")]
    [TestCase("真黄完成表", "黄")]
    [TestCase("真红完成表", "红")]
    public void MultiDifficulty_BareColorsOutsideRangesRemainCharterText(string raw, string charter)
    {
        var q = MustParse(raw);

        Assert.That(q.LevelIdxes, Is.EqualTo(new[] {3}));
        Assert.That(q.Selectors.OfType<PlateData.Selector.Charter>().Single().Name, Is.EqualTo(charter));
    }

    [TestCase("红谱/白谱 SAMBA MASTER 佐藤完成表", "SAMBA MASTER 佐藤", new[] {2, 4})]
    [TestCase("ちょむP <advanced mix> EXP/MST完成表", "ちょむP <advanced mix>", new[] {2, 3})]
    public void MultiDifficulty_ExternalExpressionDoesNotSplitReservedWordsInsideKnownNames(
        string raw, string expectedArtist, int[] expectedLevelIdxes)
    {
        var (charters, artists) = LoadKnownNames();
        var ok = PlateData.TryParse(raw, charters, artists, out var q, out var error);

        Assert.That(ok, Is.True, $"parse failed for '{raw}': {error?.Kind}/{error?.Detail}");
        Assert.That(q!.Selectors.Single(), Is.InstanceOf<PlateData.Selector.Artist>());
        Assert.That(q.Selectors.OfType<PlateData.Selector.Artist>().Single().Name, Is.EqualTo(expectedArtist));
        Assert.That(q.LevelIdxes, Is.EqualTo(expectedLevelIdxes));
    }

    // ──────────────────────────────────────────────────────────────────────
    // 字段位置可任意互换 — 用户原话：「这里面的条件字段应该是可以随意互换位置的」
    // ──────────────────────────────────────────────────────────────────────

    /// <summary>各种字段顺序排列都应解析成 plate=真 + threshold=SSS + difficulty=EXPERT。</summary>
    [TestCase("真EXPERT将完成表")]   // difficulty 在 threshold 前
    [TestCase("真代EXPERT将完成表")] // 同上 + 含"代"
    [TestCase("真将EXPERT完成表")]   // threshold 在 difficulty 前
    [TestCase("真代将EXPERT完成表")] // 同上 + 含"代"
    [TestCase("EXPERT真将完成表")]   // difficulty 在最前
    [TestCase("将真EXPERT完成表")]   // threshold 在最前
    public void FieldOrderIsCommutative_PlateExpertJiang(string raw)
    {
        var q = MustParse(raw);
        Assert.That(q.Selectors.Single(), Is.InstanceOf<PlateData.Selector.Plate>(), "should resolve to Plate(真)");
        Assert.That(((PlateData.Selector.Plate)q.Selectors.Single()).Kanji, Is.EqualTo("真"));
        Assert.That(q.Threshold.DisplayName, Is.EqualTo("SSS"));
        Assert.That(q.LevelIdxes, Is.EquivalentTo(new[] {2}));    // EXPERT
    }

    /// <summary>白谱（Re:MASTER）放在中间或前面都能识别。</summary>
    [TestCase("真神白谱完成表")]
    [TestCase("真白谱神完成表")]
    [TestCase("白谱真神完成表")]
    public void FieldOrderIsCommutative_PlateShinWhitePu(string raw)
    {
        var q = MustParse(raw);
        Assert.That(((PlateData.Selector.Plate)q.Selectors.Single()).Kanji, Is.EqualTo("真"));
        Assert.That(q.Threshold.DisplayName, Is.EqualTo("AP"));  // 神
        Assert.That(q.LevelIdxes, Is.EquivalentTo(new[] {4}));     // 白谱 = Re:MASTER
    }

    // ──────────────────────────────────────────────────────────────────────
    // Artist (作曲家) — substring 匹配；纯 artist 单边命中应解析为 Artist。
    // ──────────────────────────────────────────────────────────────────────

    [TestCase("HIMEHINA神完成表",        "HIMEHINA",   3)]   // Fc=AP / 默认 master+remaster
    [TestCase("HIMEHINA舞舞完成表",      "HIMEHINA",   4)]   // Fs=FDX / 默认
    [TestCase("HIMEHINA完成表",          "HIMEHINA",  12)]   // 默认 SSS / 默认
    public void ParsesArtistWhenOnlyArtistMatches(string raw, string artist, int level)
    {
        var q = MustParse(raw);
        Assert.That(q.Selectors.Single(), Is.InstanceOf<PlateData.Selector.Artist>(), $"expected Artist for '{raw}'");
        Assert.That(((PlateData.Selector.Artist)q.Selectors.Single()).Name, Is.EqualTo(artist));
        Assert.That(q.Threshold.Level, Is.EqualTo(level));
        Assert.That(q.LevelIdxes, Is.EquivalentTo(new[] {3, 4}));
    }

    [Test]
    public void ParsesArtistViaCollabSubstring()
    {
        // "DECO*27" 不在 charters 列表，但 artists 列表里有 "sasakure.UK x DECO*27" —— substring 命中
        var q = MustParse("DECO*27将完成表");
        Assert.That(q.Selectors.Single(), Is.InstanceOf<PlateData.Selector.Artist>());
        Assert.That(((PlateData.Selector.Artist)q.Selectors.Single()).Name, Is.EqualTo("DECO*27"));
    }

    [Test]
    public void ParsesArtistViaCollabSubstringSasakure()
    {
        // 验证 substring 方向：用户输 collab 名义里的部分 ("sasakure.UK")，应命中 Artist
        var q = MustParse("sasakure.UK将完成表");
        Assert.That(q.Selectors.Single(), Is.InstanceOf<PlateData.Selector.Artist>());
        Assert.That(((PlateData.Selector.Artist)q.Selectors.Single()).Name, Is.EqualTo("sasakure.UK"));
    }

    // ──────────────────────────────────────────────────────────────────────
    // CharterOrArtist union — selector 同时是某 charter substring 和某 artist substring 时
    // ──────────────────────────────────────────────────────────────────────

    [Test]
    public void ParsesCharterOrArtistWhenBothMatch()
    {
        // "rintaro soma" 在 Charters 和 Artists 列表里都有 → Selector 应合并为 CharterOrArtist，
        // handler 按 OR 筛 (谱师维度命中 ∪ 作曲家维度命中)。
        var q = MustParse("rintaro soma将完成表");
        Assert.That(q.Selectors.Single(), Is.InstanceOf<PlateData.Selector.CharterOrArtist>(),
            "rintaro soma 同时是已知谱师和作曲家，应解析为 CharterOrArtist union");
        Assert.That(((PlateData.Selector.CharterOrArtist)q.Selectors.Single()).Name, Is.EqualTo("rintaro soma"));
        Assert.That(q.Threshold.DisplayName, Is.EqualTo("SSS"));
        Assert.That(q.LevelIdxes, Is.EquivalentTo(new[] {3, 4}));
    }

    [Test]
    public void ParsesCharterOrArtistViaSubstring()
    {
        // 输 substring "rintaro" 仍应命中 union（charter "rintaro soma" 含 + artist "rintaro soma" 含）。
        var q = MustParse("rintaro完成表");
        Assert.That(q.Selectors.Single(), Is.InstanceOf<PlateData.Selector.CharterOrArtist>());
        Assert.That(((PlateData.Selector.CharterOrArtist)q.Selectors.Single()).Name, Is.EqualTo("rintaro"));
    }

    // ──────────────────────────────────────────────────────────────────────
    // Charter precise — 输入是 collab 名义的 substring 时仍能命中 Charter
    // ──────────────────────────────────────────────────────────────────────

    [Test]
    public void ParsesCharterViaCollabSubstring()
    {
        // "サファ太" 不在 charters 列表直接条目，但 "サファ太 vs 翠楼屋" 含它 — substring 命中
        // 且 artists 列表里没含 → 单边 Charter (不是 CharterOrArtist)
        var q = MustParse("サファ太将完成表");
        Assert.That(q.Selectors.Single(), Is.InstanceOf<PlateData.Selector.Charter>());
        Assert.That(((PlateData.Selector.Charter)q.Selectors.Single()).Name, Is.EqualTo("サファ太"));
    }

    // ──────────────────────────────────────────────────────────────────────
    // Level / Constant selector
    // ──────────────────────────────────────────────────────────────────────

    [Test]
    public void ParsesLevelLabel()
    {
        // "14+神完成表" → Selector.Level("14+") + Fc=AP + 指定等级 → 全难度 [0,1,2,3,4]
        var q = MustParse("14+神完成表");
        Assert.That(q.Selectors.Single(), Is.InstanceOf<PlateData.Selector.Level>());
        Assert.That(((PlateData.Selector.Level)q.Selectors.Single()).Label, Is.EqualTo("14+"));
        Assert.That(q.Threshold.Dim, Is.EqualTo(PlateData.Dimension.Fc));
        Assert.That(q.Threshold.Level, Is.EqualTo(3));
        Assert.That(q.LevelIdxes, Is.EquivalentTo(new[] {0, 1, 2, 3, 4}));
    }

    [Test]
    public void ParsesConstant()
    {
        // "14.9FDX完成表" → Selector.Constant(14.9) + Fs=FDX + 指定定数 → 全难度 [0,1,2,3,4]
        var q = MustParse("14.9FDX完成表");
        Assert.That(q.Selectors.Single(), Is.InstanceOf<PlateData.Selector.Constant>());
        Assert.That(((PlateData.Selector.Constant)q.Selectors.Single()).Value, Is.EqualTo(14.9).Within(0.001));
        Assert.That(q.Threshold.Dim, Is.EqualTo(PlateData.Dimension.Fs));
        Assert.That(q.Threshold.Level, Is.EqualTo(4));
        Assert.That(q.LevelIdxes, Is.EquivalentTo(new[] {0, 1, 2, 3, 4}));
    }

    // ──────────────────────────────────────────────────────────────────────
    // Multi-selector (AND 合取)
    // ──────────────────────────────────────────────────────────────────────

    [Test]
    public void MultiSelector_PlateAndLevel()
    {
        // "镜代13+AP完成表" → Plate(镜) ∩ Level("13+") + Fc=AP；指定等级 → 全难度 [0,1,2,3,4]
        var q = MustParse("镜代13+AP完成表");
        Assert.That(q.Selectors, Has.Exactly(2).Items);
        Assert.That(q.Selectors.OfType<PlateData.Selector.Plate>().Single().Kanji, Is.EqualTo("镜"));
        Assert.That(q.Selectors.OfType<PlateData.Selector.Level>().Single().Label, Is.EqualTo("13+"));
        Assert.That(q.Threshold.DisplayName, Is.EqualTo("AP"));
        Assert.That(q.LevelIdxes, Is.EquivalentTo(new[] {0, 1, 2, 3, 4}));
    }

    [Test]
    public void MultiSelector_PlateLevelExplicitDifficulty()
    {
        // 显式写难度时以难度 token 为准：镜代 紫谱(MASTER) 13+ → 仅 [MASTER]，覆盖「含等级 → 全难度」默认
        var q = MustParse("镜代紫谱13+完成表");
        Assert.That(q.Selectors.OfType<PlateData.Selector.Plate>().Single().Kanji, Is.EqualTo("镜"));
        Assert.That(q.Selectors.OfType<PlateData.Selector.Level>().Single().Label, Is.EqualTo("13+"));
        Assert.That(q.LevelIdxes, Is.EquivalentTo(new[] {3}));
    }

    [Test]
    public void MultiSelector_PlateAndGenre()
    {
        // "镜代V家将完成表" → Plate(镜) ∩ Genre("niconico & VOCALOID") + SSS
        var q = MustParse("镜代V家将完成表");
        Assert.That(q.Selectors, Has.Exactly(2).Items);
        Assert.That(q.Selectors.OfType<PlateData.Selector.Plate>().Single().Kanji, Is.EqualTo("镜"));
        Assert.That(q.Selectors.OfType<PlateData.Selector.Genre>().Single().FullName, Is.EqualTo("niconico & VOCALOID"));
        Assert.That(q.Threshold.DisplayName, Is.EqualTo("SSS"));
        Assert.That(q.LevelIdxes, Is.EquivalentTo(new[] {3}));
    }

    [Test]
    public void MultiSelector_PlateAndConstant()
    {
        // "镜代14.6神完成表" → Plate(镜) ∩ Constant(14.6) + AP；指定定数 → 全难度 [0,1,2,3,4]
        var q = MustParse("镜代14.6神完成表");
        Assert.That(q.Selectors, Has.Exactly(2).Items);
        Assert.That(q.Selectors.OfType<PlateData.Selector.Plate>().Single().Kanji, Is.EqualTo("镜"));
        Assert.That(q.Selectors.OfType<PlateData.Selector.Constant>().Single().Value, Is.EqualTo(14.6).Within(0.001));
        Assert.That(q.Threshold.DisplayName, Is.EqualTo("AP"));
        Assert.That(q.LevelIdxes, Is.EquivalentTo(new[] {0, 1, 2, 3, 4}));
    }

    [Test]
    public void MultiSelector_LevelAndCharter()
    {
        // "14+翠楼屋将完成表" → Level("14+") ∩ Charter("翠楼屋")
        var q = MustParse("14+翠楼屋将完成表");
        Assert.That(q.Selectors, Has.Exactly(2).Items);
        Assert.That(q.Selectors.OfType<PlateData.Selector.Level>().Single().Label, Is.EqualTo("14+"));
        Assert.That(q.Selectors.OfType<PlateData.Selector.Charter>().Single().Name, Is.EqualTo("翠楼屋"));
    }

    [Test]
    public void MultiSelector_GenreAndCharter()
    {
        // "V家翠楼屋将完成表" → Genre(niconico) ∩ Charter("翠楼屋")
        var q = MustParse("V家翠楼屋将完成表");
        Assert.That(q.Selectors, Has.Exactly(2).Items);
        Assert.That(q.Selectors.OfType<PlateData.Selector.Genre>().Single().FullName, Is.EqualTo("niconico & VOCALOID"));
        Assert.That(q.Selectors.OfType<PlateData.Selector.Charter>().Single().Name, Is.EqualTo("翠楼屋"));
    }

    [Test]
    public void MultiSelector_ThreeWayPlateLevelGenre()
    {
        // "镜代13+V家将完成表" → 3 个 selector AND
        var q = MustParse("镜代13+V家将完成表");
        Assert.That(q.Selectors, Has.Exactly(3).Items);
        Assert.That(q.Selectors.OfType<PlateData.Selector.Plate>().Single().Kanji, Is.EqualTo("镜"));
        Assert.That(q.Selectors.OfType<PlateData.Selector.Level>().Single().Label, Is.EqualTo("13+"));
        Assert.That(q.Selectors.OfType<PlateData.Selector.Genre>().Single().FullName, Is.EqualTo("niconico & VOCALOID"));
        Assert.That(q.LevelIdxes, Is.EquivalentTo(new[] {0, 1, 2, 3, 4}));   // 含 Level → 全难度
    }

    [TestCase("镜代13+AP完成表")]
    [TestCase("AP镜代13+完成表")]
    [TestCase("13+AP镜代完成表")]
    [TestCase("13+镜代AP完成表")]
    [TestCase("AP13+镜代完成表")]
    public void MultiSelector_OrderIndependent(string raw)
    {
        // 多 selector + 阈值/难度的字段顺序应不影响解析结果（rightmost match + iterative strip）
        var q = MustParse(raw);
        Assert.That(q.Selectors, Has.Exactly(2).Items);
        Assert.That(q.Selectors.OfType<PlateData.Selector.Plate>().Single().Kanji, Is.EqualTo("镜"));
        Assert.That(q.Selectors.OfType<PlateData.Selector.Level>().Single().Label, Is.EqualTo("13+"));
        Assert.That(q.Threshold.DisplayName, Is.EqualTo("AP"));
        Assert.That(q.LevelIdxes, Is.EquivalentTo(new[] {0, 1, 2, 3, 4}));   // 含 Level → 全难度
    }

    // ──────────────────────────────────────────────────────────────────────
    // 同类 selector 冲突 → ConflictingSelector
    // ──────────────────────────────────────────────────────────────────────

    [TestCase("舞真完成表")]
    [TestCase("霸者彩完成表")]
    [TestCase("舞-熊完成表")]
    [TestCase("真-舞完成表")]
    [TestCase("霸者-彩完成表")]
    [TestCase("舞 彩完成表")]
    public void Conflict_MetaPlateCannotCombineWithOtherVersionsOrRanges(string raw)
    {
        var err = MustFail(raw);
        Assert.That(err.Kind, Is.EqualTo(PlateData.ErrorKind.InvalidVersion));
        Assert.That(err.Detail, Is.Not.Null.And.Not.Empty);
    }

    // ──────────────────────────────────────────────────────────────────────
    // 多版本 / 版本区间（Wave B #58）
    // ──────────────────────────────────────────────────────────────────────

    [TestCase("镜代真完成表",     new[] { "maimai", "maimai PLUS", "maimai でらっくす PRiSM" })]
    [TestCase("真超檄神完成表",   new[] { "maimai", "maimai PLUS", "maimai GreeN", "maimai GreeN PLUS" })]
    [TestCase("真超檄代完成表",   new[] { "maimai", "maimai PLUS", "maimai GreeN", "maimai GreeN PLUS" })]
    [TestCase("真/超/檄完成表",   new[] { "maimai", "maimai PLUS", "maimai GreeN", "maimai GreeN PLUS" })]
    [TestCase("真、超、檄完成表", new[] { "maimai", "maimai PLUS", "maimai GreeN", "maimai GreeN PLUS" })]
    [TestCase("真／超／檄完成表", new[] { "maimai", "maimai PLUS", "maimai GreeN", "maimai GreeN PLUS" })]
    [TestCase("真代超代完成表",   new[] { "maimai", "maimai PLUS", "maimai GreeN" })]
    [TestCase("真 超神完成表",    new[] { "maimai", "maimai PLUS", "maimai GreeN" })]
    [TestCase("真-橙/熊完成表",   new[] { "maimai", "maimai PLUS", "maimai GreeN", "maimai GreeN PLUS", "maimai ORANGE", "maimai でらっくす" })]
    [TestCase("紫-白完成表",      new[] { "maimai MURASAKi", "maimai MURASAKi PLUS", "maimai MiLK" })]
    [TestCase("超-熊完成表",      new[] { "maimai GreeN", "maimai GreeN PLUS", "maimai ORANGE", "maimai ORANGE PLUS", "maimai PiNK", "maimai PiNK PLUS", "maimai MURASAKi", "maimai MURASAKi PLUS", "maimai MiLK", "MiLK PLUS", "maimai FiNALE", "maimai でらっくす" })]
    [TestCase("真~橙完成表",      new[] { "maimai", "maimai PLUS", "maimai GreeN", "maimai GreeN PLUS", "maimai ORANGE" })]
    [TestCase("真～橙完成表",     new[] { "maimai", "maimai PLUS", "maimai GreeN", "maimai GreeN PLUS", "maimai ORANGE" })]
    [TestCase("真至橙完成表",     new[] { "maimai", "maimai PLUS", "maimai GreeN", "maimai GreeN PLUS", "maimai ORANGE" })]
    [TestCase("真－橙完成表",     new[] { "maimai", "maimai PLUS", "maimai GreeN", "maimai GreeN PLUS", "maimai ORANGE" })]
    [TestCase("真-橙 熊-爽完成表", new[] { "maimai", "maimai PLUS", "maimai GreeN", "maimai GreeN PLUS", "maimai ORANGE", "maimai でらっくす", "maimai でらっくす Splash" })]
    [TestCase("真-真神完成表",    new[] { "maimai", "maimai PLUS" })]
    [TestCase("真真神完成表",     new[] { "maimai", "maimai PLUS" })]
    [TestCase("熊华神完成表",     new[] { "maimai でらっくす" })]
    public void MultiVersion_ParsesConsecutiveDelimitedAndRanges(string raw, string[] expectedVersions)
    {
        var q = MustParse(raw);
        var plate = q.Selectors.OfType<PlateData.Selector.Plate>().Single();
        Assert.Multiple(() =>
        {
            Assert.That(q.Selectors, Has.Count.EqualTo(1));
            Assert.That(plate.IsSinglePlate, Is.False);
            Assert.That(plate.Scope, Is.EqualTo(PlateData.PlateScope.VersionGroup));
            Assert.That(plate.Versions, Is.EqualTo(expectedVersions));
            Assert.That(q.LevelIdxes, Is.EqualTo(new[] { 3 }), "multi-version defaults to MASTER only");
            Assert.That(PlateData.NamePlateImage(q), Is.Null, "multi-version must never emit a nameplate image");
        });
    }

    [Test]
    public void MultiVersion_ShinToKiCoversAllFinaleAndEarlierVersionsWithoutNameplateOrJingleBellExclusion()
    {
        var q = MustParse("真-辉神完成表");
        var plate = q.Selectors.OfType<PlateData.Selector.Plate>().Single();
        var wuVersions = MustParse("舞完成表").Selectors.OfType<PlateData.Selector.Plate>().Single().Versions;

        Assert.Multiple(() =>
        {
            Assert.That(plate.IsSinglePlate, Is.False);
            Assert.That(plate.Scope, Is.EqualTo(PlateData.PlateScope.VersionGroup));
            Assert.That(plate.Versions, Is.EqualTo(wuVersions));
            Assert.That(q.Threshold.DisplayName, Is.EqualTo("AP"));
            Assert.That(q.LevelIdxes, Is.EqualTo(new[] { 3 }));
            Assert.That(PlateData.NamePlateImage(q), Is.Null);
            Assert.That(PlateData.IsPlateExcludedSong(q, CreateSong(70, "maimai")), Is.False,
                "multi-version keeps SD JingleBell (70)");
            Assert.That(PlateData.MatchPlate(plate, CreateSong(146, "maimai PLUS"), 3), Is.False,
                "multi-version still excludes revival songs");
        });
    }

    [TestCase("辉-真完成表")]
    [TestCase("华-熊完成表")]
    [TestCase("彩-熊完成表")]
    [TestCase("廻-丸完成表")]
    [TestCase("真-超-檄完成表")]
    [TestCase("真--辉完成表")]
    [TestCase("真//超完成表")]
    [TestCase("真/-超完成表")]
    [TestCase("真+超完成表")]
    [TestCase("真-完成表")]
    [TestCase("-真完成表")]
    [TestCase("真/完成表")]
    [TestCase("/真完成表")]
    [TestCase("真至完成表")]
    public void MultiVersion_RejectsReversedChainedDoubledAndMalformedExpressions(string raw)
    {
        var err = MustFail(raw);
        Assert.Multiple(() =>
        {
            Assert.That(err.Kind, Is.EqualTo(PlateData.ErrorKind.InvalidVersion), raw);
            Assert.That(err.Detail, Is.Not.Null.And.Not.Empty, raw);
        });
    }

    [TestCase("真超宴谱完成表",     "宴会場", new[] { "maimai", "maimai PLUS", "maimai GreeN" })]
    [TestCase("真超檄宴会场完成表", "宴会場", new[] { "maimai", "maimai PLUS", "maimai GreeN", "maimai GreeN PLUS" })]
    [TestCase("真超檄舞萌完成表",   "舞萌",   new[] { "maimai", "maimai PLUS", "maimai GreeN", "maimai GreeN PLUS" })]
    public void MultiVersion_GenreIsExtractedBeforePlateSoUtageAndMaimaiAreNeverStolen(
        string raw, string expectedGenre, string[] expectedVersions)
    {
        var q = MustParse(raw);
        Assert.Multiple(() =>
        {
            Assert.That(q.Selectors, Has.Count.EqualTo(2));
            Assert.That(q.Selectors.OfType<PlateData.Selector.Genre>().Single().FullName, Is.EqualTo(expectedGenre));
            var plate = q.Selectors.OfType<PlateData.Selector.Plate>().Single();
            Assert.That(plate.IsSinglePlate, Is.False);
            Assert.That(plate.Versions, Is.EqualTo(expectedVersions));
        });
    }

    [Test]
    public void MultiVersion_SaiKaDoesNotGetHijackedByArtistSubstringWhileFullArtistNameSurvives()
    {
        var (charters, artists) = LoadKnownNames();

        var okPlate = PlateData.TryParse("彩華神完成表", charters, artists, out var plateQuery, out var plateErr);
        var okArtist = PlateData.TryParse("早乙女 彩華神完成表", charters, artists, out var artistQuery, out var artistErr);

        Assert.Multiple(() =>
        {
            Assert.That(okPlate, Is.True, $"彩華神 failed: {plateErr}");
            var plate = plateQuery!.Selectors.Single() as PlateData.Selector.Plate;
            Assert.That(plate, Is.Not.Null, "彩華神 must parse as multi-version Plate, not Artist");
            Assert.That(plate!.IsSinglePlate, Is.False);
            Assert.That(plate.Versions, Is.EqualTo(new[] { "maimai でらっくす", "maimai でらっくす PRiSM PLUS" }));
            Assert.That(plateQuery.Threshold.DisplayName, Is.EqualTo("AP"));

            Assert.That(okArtist, Is.True, $"早乙女 彩華神 failed: {artistErr}");
            Assert.That(artistQuery!.Selectors.Single(), Is.EqualTo(new PlateData.Selector.Artist("早乙女 彩華")));
            Assert.That(artistQuery.Threshold.DisplayName, Is.EqualTo("AP"));
        });
    }

    [TestCase("真-辉紫-白谱完成表",     new[] { 3, 4 })]
    [TestCase("真-紫 紫谱完成表",       new[] { 3 })]
    [TestCase("红谱 真-辉 白谱完成表",   new[] { 2, 4 })]
    [TestCase("真-辉红谱/紫谱完成表",   new[] { 2, 3 })]
    [TestCase("真13+超完成表",          new[] { 0, 1, 2, 3, 4 })]
    [TestCase("真-辉复活曲完成表",      new[] { 3, 4 })]
    public void MultiVersion_ComposesWithDifficultyLevelAndRevival(string raw, int[] expectedLevels)
    {
        var q = MustParse(raw);
        Assert.Multiple(() =>
        {
            Assert.That(q.Selectors.OfType<PlateData.Selector.Plate>().Single().IsSinglePlate, Is.False);
            Assert.That(q.LevelIdxes, Is.EqualTo(expectedLevels));
        });
    }

    [Test]
    public void MultiVersion_PurpleDashWhiteWithoutPuIsVersionRangeWhileWithPuIsDifficultyRange()
    {
        var versionRange = MustParse("紫-白完成表");
        var diffWithPlate = MustParse("真紫-白谱完成表");

        Assert.Multiple(() =>
        {
            var vp = versionRange.Selectors.OfType<PlateData.Selector.Plate>().Single();
            Assert.That(vp.IsSinglePlate, Is.False);
            Assert.That(vp.Versions, Is.EqualTo(new[] { "maimai MURASAKi", "maimai MURASAKi PLUS", "maimai MiLK" }));
            Assert.That(versionRange.LevelIdxes, Is.EqualTo(new[] { 3 }));

            var dp = diffWithPlate.Selectors.OfType<PlateData.Selector.Plate>().Single();
            Assert.That(dp.IsSinglePlate, Is.True);
            Assert.That(dp.Kanji, Is.EqualTo("真"));
            Assert.That(diffWithPlate.LevelIdxes, Is.EqualTo(new[] { 3, 4 }));
        });
    }

    // ──────────────────────────────────────────────────────────────────────
    // MatchArtist 边界安全 + ArtistAliasMap + 6 参 TryParseScope + Utage 过滤（Wave B #57）
    // ──────────────────────────────────────────────────────────────────────

    [TestCase("xi", "xi", true)]
    [TestCase("Mastermind(xi+nora2r)", "xi", true)]
    [TestCase("Dixie Flatline", "xi", false)]
    [TestCase("XinG、10lulu", "xi", false)]
    [TestCase("セブンスヘブンMAXION", "xi", false)]
    [TestCase("cosMo@暴走P", "cosMo", true)]
    [TestCase("cosMo＠暴走P", "cosMo", true)]
    [TestCase("cosMo＠暴走P", "cosMo@暴走P", true)]
    [TestCase("Cosmograph", "cosMo", false)]
    [TestCase("Sta", "Sta", true)]
    [TestCase("Sta feat. b", "Sta", true)]
    [TestCase("★STAR GUiTAR [cover]", "Sta", false)]
    [TestCase("Orangestar", "Sta", false)]
    [TestCase("TAG", "TAG", true)]
    [TestCase("FANTAGIRAFF", "TAG", false)]
    [TestCase("Eve / 初音ミク", "Eve", true)]
    [TestCase("7EVENDAYS⇔HOLIDAYS", "Eve", false)]
    [TestCase("pan", "pan", true)]
    [TestCase("MECHANiCAL PANDA", "pan", false)]
    [TestCase("DECO*27 × 堀江晶太", "DECO*27", true)]
    [TestCase("t+pazolite vs かねこちはる", "t+pazolite", true)]
    [TestCase("黒魔", "黑魔", true)]
    [TestCase("ろん×黒魔", "黑魔", true)]
    [TestCase("削除", "Sakuzyo", true)]
    [TestCase("削除 feat. Nikki Simmons", "sakuzyo", true)]
    [TestCase("かめりあ", "Camellia", true)]
    [TestCase("owl＊tree Remixed by Camellia", "かめりあ", true)]
    [TestCase("かめりあ feat. ななひら", "山茶花", true)]
    [TestCase("森羅万象", "森罗万象", true)]
    [TestCase("暁Records", "晓Records", true)]
    [TestCase("t+pazolite", "tpz", true)]
    public void MatchArtist_EnforcesAsciiAlnumBoundariesAndSupportsAliasesAndShinjitai(
        string songArtist, string query, bool expected)
    {
        Assert.That(PlateData.MatchArtist(songArtist, query, bounded: true), Is.EqualTo(expected));
    }

    [Test]
    public void ArtistAliasesAndShinjitaiWorkInBothPlateAndScopeModes()
    {
        var (_, realArtists) = LoadKnownNames();
        var (realCharters, _) = LoadKnownNames();

        foreach (var alias in new[] { "黑魔", "Sakuzyo", "Camellia", "森罗万象" })
        {
            var plateOk = PlateData.TryParse($"{alias}神完成表", realCharters, realArtists, out var pq, out var pe);
            var scopeOk = PlateData.TryParseScope(alias, realCharters, realArtists, out var sq, out var se);

            Assert.Multiple(() =>
            {
                Assert.That(plateOk, Is.True, $"Plate {alias}: {pe}");
                Assert.That(pq!.Selectors.Single(), Is.InstanceOf<PlateData.Selector.Artist>(), $"Plate {alias}");
                Assert.That(scopeOk, Is.True, $"Scope {alias}: {se}");
                var scopeArtist = sq!.Selectors.Single() as PlateData.Selector.Artist;
                Assert.That(scopeArtist, Is.Not.Null, $"Scope {alias}");
                Assert.That(scopeArtist!.Bounded, Is.True);
            });
        }
    }

    [Test]
    public void TryParseScopeSixArg_XiMatchesOnlyRealXiSongsWithZeroLuxizhelOrDixieFalsePositives()
    {
        var repositoryRoot = Directory.GetParent(Environment.CurrentDirectory)!.Parent!.Parent!.Parent!.ToString();
        var path = Path.Join(repositoryRoot, "Marisa.Frontend", "public", "assets", "maimai", "SongInfo.json");
        var songs = Newtonsoft.Json.JsonConvert.DeserializeObject<ExpandoObject[]>(File.ReadAllText(path))!
            .Select(d => new MaiMaiSong(d)).ToArray();
        var charters = songs.SelectMany(s => s.Charters).Where(c => !string.IsNullOrWhiteSpace(c) && c != "N/A").Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        var artists = songs.Select(s => s.Info.Artist).Where(a => !string.IsNullOrWhiteSpace(a)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();

        Assert.That(PlateData.TryParseScope("xi", charters, artists, out var xiQuery, out var err), Is.True, $"{err}");
        var xiCharts = PlateData.SelectScopeCharts(xiQuery!, songs);
        var xiSongIds = xiCharts.Select(c => c.Song.Id).Distinct().ToArray();

        Assert.Multiple(() =>
        {
            Assert.That(xiQuery!.Selectors.Single(), Is.EqualTo(new PlateData.Selector.Artist("xi", Bounded: true)),
                "xi must NOT bleed into Luxizhel CharterOrArtist in Scope mode");
            Assert.That(xiSongIds, Has.Length.EqualTo(8), "xi has exactly 8 songs (7 solo + Mastermind(xi+nora2r))");
            Assert.That(xiCharts.All(c => c.Song.Id < 100000), Is.True, "Utage must be excluded");
            Assert.That(xiCharts.Any(c => c.Song.Info.Artist.Contains("Dixie", StringComparison.OrdinalIgnoreCase)), Is.False);
            Assert.That(xiCharts.Any(c => c.Song.Info.Artist.Contains("XinG", StringComparison.OrdinalIgnoreCase)), Is.False);
            Assert.That(xiCharts.Any(c => c.Song.Info.Artist.Contains("MAXION", StringComparison.OrdinalIgnoreCase)), Is.False);
        });

        // cosMo / Sta boundary check in Scope mode
        Assert.That(PlateData.TryParseScope("cosMo", charters, artists, out var cosMoQuery, out _), Is.True);
        var cosMoCharts = PlateData.SelectScopeCharts(cosMoQuery!, songs);
        Assert.That(cosMoCharts.Any(c => c.Song.Info.Artist.Contains("Cosmograph", StringComparison.OrdinalIgnoreCase)), Is.False);
        Assert.That(cosMoCharts, Is.Not.Empty);

        Assert.That(PlateData.TryParseScope("Sta", charters, artists, out var staQuery, out _), Is.True);
        var staCharts = PlateData.SelectScopeCharts(staQuery!, songs);
        Assert.That(staQuery!.Selectors.Single(), Is.EqualTo(new PlateData.Selector.Artist("Sta", Bounded: true)));
        Assert.That(staCharts.All(c => PlateData.MatchArtist(c.Song.Info.Artist, "Sta", bounded: true)), Is.True);
    }

    [Test]
    public void TryMatchExactArtistOrAlias_ResolvesExactAndAliasesWithoutMatchingPartials()
    {
        var (_, realArtists) = LoadKnownNames();

        Assert.Multiple(() =>
        {
            Assert.That(PlateData.TryMatchExactArtistOrAlias("USAO", realArtists, out var usao), Is.True);
            Assert.That(usao, Is.EqualTo("USAO"));

            Assert.That(PlateData.TryMatchExactArtistOrAlias("usao", realArtists, out var usaoLower), Is.True);
            Assert.That(usaoLower, Is.EqualTo("USAO"));

            Assert.That(PlateData.TryMatchExactArtistOrAlias("黑魔", realArtists, out var kuro), Is.True);
            Assert.That(kuro, Is.EqualTo("黒魔"));

            Assert.That(PlateData.TryMatchExactArtistOrAlias("Sakuzyo", realArtists, out var sakuzyo), Is.True);
            Assert.That(sakuzyo, Is.EqualTo("削除"));

            Assert.That(PlateData.TryMatchExactArtistOrAlias("Camellia", realArtists, out var camellia), Is.True);
            Assert.That(camellia, Is.EqualTo("かめりあ"));

            Assert.That(PlateData.TryMatchExactArtistOrAlias("xi", realArtists, out var xi), Is.True);
            Assert.That(xi, Is.EqualTo("xi"));

            Assert.That(PlateData.TryMatchExactArtistOrAlias("cosMo", realArtists, out _), Is.False,
                "partial composer prefix must return false for exact-match helper");
            Assert.That(PlateData.TryMatchExactArtistOrAlias("not_an_artist", realArtists, out _), Is.False);
        });
    }

    [Test]
    public void SelectScopeCharts_ExcludesUtageUnlessExplicitBanquetGenre()
    {
        var normalSong = CreateSong(11001, "maimai でらっくす BUDDiES");
        normalSong.Info.Artist = "t+pazolite";
        normalSong.Info.Genre = "舞萌";

        var utageSong = CreateSong(100123, "maimai でらっくす BUDDiES");
        utageSong.Info.Artist = "t+pazolite";
        utageSong.Info.Genre = "宴会場";

        Assert.That(PlateData.TryParseScope("t+pazolite 绿谱", [], ["t+pazolite"], out var scopeNoUtage, out _), Is.True);
        Assert.That(PlateData.SelectScopeCharts(scopeNoUtage!, [normalSong, utageSong]).Select(c => c.Song.Id),
            Is.EqualTo(new[] { 11001L }));

        Assert.That(PlateData.TryParseScope("t+pazolite 宴会场", [], ["t+pazolite"], out var scopeWithUtage, out _), Is.True);
        Assert.That(PlateData.SelectScopeCharts(scopeWithUtage!, [normalSong, utageSong]).Select(c => c.Song.Id).Distinct(),
            Is.EqualTo(new[] { 100123L }));
    }

    [Test]
    public void SelectCharts_ExcludesUtageInBasicCompletionTablesUnlessExplicitBanquetGenre()
    {
        var normalPrism = CreateSong(11701, "maimai でらっくす PRiSM");
        normalPrism.Info.Genre = "舞萌";
        var utagePrism = CreateSong(110121, "maimai でらっくす PRiSM");
        utagePrism.Info.Genre = "宴会場";
        var utagePrismPlus = CreateSong(110150, "maimai でらっくす PRiSM PLUS");
        utagePrismPlus.Info.Genre = "宴会場";

        var songs = new[] { normalPrism, utagePrism, utagePrismPlus };

        var basicPlate = MustParse("镜彩绿谱完成表");
        Assert.That(PlateData.SelectCharts(basicPlate, songs).Select(c => c.Song.Id),
            Is.EqualTo(new[] { 11701L }), "BASIC plate table must exclude Utage charts (Id >= 100000)");

        var explicitUtage = MustParse("镜彩宴会场绿谱完成表");
        Assert.That(PlateData.SelectCharts(explicitUtage, songs).Select(c => c.Song.Id),
            Is.EquivalentTo(new[] { 110121L, 110150L }), "explicit 宴会场 must include Utage charts");
    }

    [Test]
    public void TryParseScopeSixArg_KeepsSevenPointThreeAsConstantAndRejectsScoreThresholds()
    {
        var (realCharters, realArtists) = LoadKnownNames();

        Assert.Multiple(() =>
        {
            Assert.That(PlateData.TryParseScope("7.3", realCharters, realArtists, out var q73, out var e73), Is.True, $"{e73}");
            Assert.That(q73!.Selectors.Single(), Is.EqualTo(new PlateData.Selector.Constant(7.3)),
                "6-arg TryParseScope('7.3') must resolve to Constant(7.3), matching 3-arg compact scope");

            Assert.That(PlateData.TryParseScope("7.3Hz", realCharters, realArtists, out var qHz, out var eHz), Is.True, $"{eHz}");
            Assert.That(qHz!.Selectors.Single(), Is.EqualTo(new PlateData.Selector.Charter("7.3Hz", Bounded: true)));

            // 7.3完成表 in Plate mode remains CharterAlias
            Assert.That(PlateData.TryParse("7.3完成表", realCharters, realArtists, out var plate73, out _), Is.True);
            Assert.That(plate73!.Selectors.Single(), Is.InstanceOf<PlateData.Selector.CharterAlias>());

            // Standalone score threshold tokens must be rejected in 6-arg TryParseScope (not matched as artist/charter fragments)
            foreach (var bad in new[] { "13+神", "14+舞舞", "彩将", "真SSS", "13+大将", "14+AP", "14+5星", "14+六星" })
            {
                Assert.That(PlateData.TryParseScope(bad, realCharters, realArtists, out _, out var badErr), Is.False,
                    $"6-arg TryParseScope must reject threshold-bearing query '{bad}'");
                Assert.That(badErr, Is.Not.Null, bad);
            }

            // Full real names containing threshold substrings still work in 6-arg Scope
            Assert.That(PlateData.TryParseScope("舞舞10年ズ", realCharters, realArtists, out var qMaimai10, out _), Is.True);
            Assert.That(qMaimai10!.Selectors.Single(), Is.InstanceOf<PlateData.Selector.Charter>());
        });
    }

    [Test]
    public void Conflict_TwoLevels()
    {
        var err = MustFail("13+15完成表");
        Assert.That(err.Kind, Is.EqualTo(PlateData.ErrorKind.ConflictingSelector));
        Assert.That(err.Detail, Is.EqualTo("难度或定数"));
    }

    [Test]
    public void Conflict_LevelAndConstant()
    {
        // Constant 已隐含 Level；二者同给视作冲突
        var err = MustFail("13+14.6完成表");
        Assert.That(err.Kind, Is.EqualTo(PlateData.ErrorKind.ConflictingSelector));
        Assert.That(err.Detail, Is.EqualTo("难度或定数"));
    }

    [Test]
    public void Conflict_TwoGenres()
    {
        var err = MustFail("V家东方完成表");
        Assert.That(err.Kind, Is.EqualTo(PlateData.ErrorKind.ConflictingSelector));
        Assert.That(err.Detail, Is.EqualTo("类别"));
    }

    // ──────────────────────────────────────────────────────────────────────
    // 宴会場 special-case：宴谱只有 1-2 个低 idx 谱面（没有 MASTER+Re:MASTER），
    // 默认 LevelIdxes=[3,4] 会全过滤光。Genre("宴会場") + 用户未给难度 → 默认全难度。
    // ──────────────────────────────────────────────────────────────────────

    [TestCase("宴会场完成表",   "宴会場")]
    [TestCase("宴谱完成表",     "宴会場")]
    public void BanquetGenreDefaultsToAllDifficulties(string raw, string fullName)
    {
        var q = MustParse(raw);
        Assert.That(q.Selectors.Single(), Is.InstanceOf<PlateData.Selector.Genre>());
        Assert.That(((PlateData.Selector.Genre)q.Selectors.Single()).FullName, Is.EqualTo(fullName));
        Assert.That(q.LevelIdxes, Is.EquivalentTo(new[] {0, 1, 2, 3, 4}),
            "宴会場 Genre 用户未给难度时默认应扩为全难度");
    }

    [Test]
    public void BanquetGenreExplicitDifficultyKept()
    {
        // 用户显式给 BASIC → LevelIdxes 仍是 [0]，不被特殊扩展
        var q = MustParse("宴会场BASIC完成表");
        Assert.That(q.LevelIdxes, Is.EquivalentTo(new[] {0}));
    }

    [Test]
    public void NonBanquetGenreKeepsDefaultMasterRemaster()
    {
        // 其他 Genre（如 V家）默认仍是 [3,4]；只 宴会場 特殊扩展
        var q = MustParse("V家完成表");
        Assert.That(q.LevelIdxes, Is.EquivalentTo(new[] {3, 4}));
    }

    [Test]
    public void PlateSelectorOverridesBanquetDefaultDifficulties()
    {
        var q = MustParse("宴代宴会场完成表");
        Assert.That(q.Selectors.OfType<PlateData.Selector.Plate>().Single().Kanji, Is.EqualTo("宴"));
        Assert.That(q.Selectors.OfType<PlateData.Selector.Genre>().Single().FullName, Is.EqualTo("宴会場"));
        Assert.That(q.LevelIdxes, Is.EquivalentTo(new[] {3}));
    }

    // ──────────────────────────────────────────────────────────────────────
    // DxScore 维度 — 5 个星档 threshold（1星-5星，对应 max DX 的 85/90/93/95/97%）
    // ──────────────────────────────────────────────────────────────────────

    [TestCase("镜代5星完成表",   "镜",   5)]
    [TestCase("镜代五星完成表", "镜",   5)]
    [TestCase("镜代4星完成表",   "镜",   4)]
    [TestCase("镜代四星完成表", "镜",   4)]
    [TestCase("镜代3星完成表",   "镜",   3)]
    [TestCase("镜代2星完成表",   "镜",   2)]
    [TestCase("镜代1星完成表",   "镜",   1)]
    [TestCase("镜代一星完成表", "镜",   1)]
    [TestCase("真1*完成表",     "真",   1)]
    [TestCase("真2*完成表",     "真",   2)]
    [TestCase("真3*完成表",     "真",   3)]
    [TestCase("真4*完成表",     "真",   4)]
    [TestCase("真5*完成表",     "真",   5)]
    [TestCase("镜代1*完成表",   "镜",   1)]
    [TestCase("镜代5*完成表",   "镜",   5)]
    public void ParsesDxScoreStar(string raw, string kanji, int level)
    {
        var q = MustParse(raw);
        Assert.That(q.Selectors.Single(), Is.InstanceOf<PlateData.Selector.Plate>());
        Assert.That(((PlateData.Selector.Plate)q.Selectors.Single()).Kanji, Is.EqualTo(kanji));
        Assert.That(q.Threshold.Dim, Is.EqualTo(PlateData.Dimension.DxScore));
        Assert.That(q.Threshold.Level, Is.EqualTo(level));
        Assert.That(q.Threshold.DisplayName, Is.EqualTo($"{level}★"));
    }

    [Test]
    public void DxScoreStar_WithLevel_MultiSelector()
    {
        // multi-selector: Plate(镜) ∩ Level("14+") + DxScore=5；指定等级 → 全难度 [0,1,2,3,4]
        var q = MustParse("镜代14+5星完成表");
        Assert.That(q.Selectors, Has.Exactly(2).Items);
        Assert.That(q.Selectors.OfType<PlateData.Selector.Plate>().Single().Kanji, Is.EqualTo("镜"));
        Assert.That(q.Selectors.OfType<PlateData.Selector.Level>().Single().Label, Is.EqualTo("14+"));
        Assert.That(q.Threshold.Dim, Is.EqualTo(PlateData.Dimension.DxScore));
        Assert.That(q.Threshold.Level, Is.EqualTo(5));
        Assert.That(q.LevelIdxes, Is.EquivalentTo(new[] {0, 1, 2, 3, 4}));
    }

    [Test]
    public void DxScoreStar_PlateDefaultsToMaster()
    {
        var q = MustParse("镜代5星完成表");
        Assert.That(q.LevelIdxes, Is.EquivalentTo(new[] {3}));
    }

    [Test]
    public void DxScoreStar_ExplicitDifficulty()
    {
        var q = MustParse("镜代5星红谱完成表");
        Assert.That(q.LevelIdxes, Is.EquivalentTo(new[] {2}));
        Assert.That(q.Threshold.Level, Is.EqualTo(5));
    }

    // ──────────────────────────────────────────────────────────────────────
    // 1* / 2* 简写与 digit-boundary 处理：11星完成表、91星完成表、星1星完成表
    // ──────────────────────────────────────────────────────────────────────

    [Test]
    public void StarShorthand_1Star_Asterisk()
    {
        // "1*" 等价于 "1星"
        var q = MustParse("真1*完成表");
        Assert.That(q.Selectors.OfType<PlateData.Selector.Plate>().Single().Kanji, Is.EqualTo("真"));
        Assert.That(q.Threshold.Dim, Is.EqualTo(PlateData.Dimension.DxScore));
        Assert.That(q.Threshold.Level, Is.EqualTo(1));
    }

    [TestCase("11星完成表",     null, "1",   1, 1,     "1★")]
    [TestCase("21星完成表",     null, "2",   1, 1,     "1★")]
    [TestCase("91星完成表",     null, "9",   1, 1,     "1★")]
    [TestCase("11*完成表",      null, "1",   1, 1,     "1★")]
    [TestCase("星1星完成表",     "星", null, 1, 1,     "1★")]
    [TestCase("星1*完成表",      "星", null, 1, 1,     "1★")]
    [TestCase("11星1星完成表",   "星", "11", 1, 1,     "1★")]
    [TestCase("星111*完成表",    "星", "11", 1, 1,     "1★")]
    [TestCase("星11*完成表",     "星", "1",  1, 1,     "1★")]
    [TestCase("11星SSS完成表",   "星", "11", 0, 12,    "SSS")]
    public void LevelOrPlate_WithStarThreshold(
        string raw, string? plateKanji, string? levelLabel,
        int starLevel, int thresholdLevel, string thresholdDisplay)
    {
        var q = MustParse(raw);

        Assert.That(q.Threshold.Dim,
            Is.EqualTo(starLevel > 0 ? PlateData.Dimension.DxScore : PlateData.Dimension.Achievement));
        Assert.That(q.Threshold.Level, Is.EqualTo(thresholdLevel));
        Assert.That(q.Threshold.DisplayName, Is.EqualTo(thresholdDisplay));

        var selectorCount = (plateKanji != null ? 1 : 0) + (levelLabel != null ? 1 : 0);
        Assert.That(q.Selectors, Has.Exactly(selectorCount).Items);

        if (plateKanji != null)
            Assert.That(q.Selectors.OfType<PlateData.Selector.Plate>().Single().Kanji, Is.EqualTo(plateKanji));
        if (levelLabel != null)
            Assert.That(q.Selectors.OfType<PlateData.Selector.Level>().Single().Label, Is.EqualTo(levelLabel));
    }

    // DxScoreStar helper integer math 验证（边界 85/90/93/95/97/99%）
    [TestCase(0,    1000, 0)]
    [TestCase(849,  1000, 0)]
    [TestCase(850,  1000, 1)]   // 85.0% 边界
    [TestCase(899,  1000, 1)]
    [TestCase(900,  1000, 2)]   // 90.0%
    [TestCase(929,  1000, 2)]
    [TestCase(930,  1000, 3)]   // 93.0%
    [TestCase(949,  1000, 3)]
    [TestCase(950,  1000, 4)]   // 95.0%
    [TestCase(969,  1000, 4)]
    [TestCase(970,  1000, 5)]   // 97.0%
    [TestCase(989,  1000, 5)]
    [TestCase(990,  1000, 6)]   // 99.0%
    [TestCase(1000, 1000, 6)]
    [TestCase(2969, 2999, 5)]   // 98.999…%
    [TestCase(2970, 3000, 6)]
    [TestCase(266,  288,  2)]   // True Love Song BASIC, TamakoZz 实际样本 92.36% → 2★
    [TestCase(100,  0,    0)]   // maxDx=0 兜底
    public void DxScoreStarHelper_Boundaries(int dxScore, int maxDx, int expected)
    {
        Assert.That(PlateData.DxScoreStar(dxScore, maxDx), Is.EqualTo(expected));
    }

    // 反查保护：谱师名里恰好含版本代字时（"超七味星人"含超/星、"隅田川星人"含星），整名当 charter，不被切成 Plate + 残名。覆盖全名与半截名。
    [TestCase("隅田川星人将完成表", "隅田川星人")]
    [TestCase("隅田川星人完成表",   "隅田川星人")]
    [TestCase("超七味星人完成表",   "超七味星人")]
    [TestCase("超七味完成表",       "超七味")]
    public void ProtectsCharterNameContainingPlateKanji(string raw, string charter)
    {
        var query = MustParse(raw);
        Assert.That(query.Selectors, Has.None.InstanceOf<PlateData.Selector.Plate>());
        Assert.That(query.Selectors.Single(), Is.InstanceOf<PlateData.Selector.Charter>());
        Assert.That(((PlateData.Selector.Charter)query.Selectors.Single()).Name, Is.EqualTo(charter));
    }

    // 只给一个版本代字字时（即便 mock 里存在含该字的谱师），length == 代字长度，length 判据短路保护，仍当版本。
    [TestCase("超将完成表", "超")]
    [TestCase("星将完成表", "星")]
    public void StillTreatsBarePlateKanjiAsVersion(string raw, string kanji)
    {
        var query = MustParse(raw);
        Assert.That(query.Selectors.Single(), Is.InstanceOf<PlateData.Selector.Plate>());
        Assert.That(((PlateData.Selector.Plate)query.Selectors.Single()).Kanji, Is.EqualTo(kanji));
    }

    // 多轮 strip 后保护仍生效：先 strip Level(14)，剩"超七味星人"再触发反查保护，与 Level selector 共存。
    [Test]
    public void ProtectsCharterNameAlongsideLevelToken()
    {
        var query = MustParse("超七味星人14完成表");
        Assert.That(query.Selectors, Has.None.InstanceOf<PlateData.Selector.Plate>());
        Assert.That(query.Selectors.OfType<PlateData.Selector.Charter>().Single().Name, Is.EqualTo("超七味星人"));
        Assert.That(query.Selectors.OfType<PlateData.Selector.Level>().Single().Label, Is.EqualTo("14"));
    }

    // ──────────────────────────────────────────────────────────────────────
    // 谱师别名（CharterAlias）：中文 / 罗马音别名 → 一组 canonical 谱师 substring（OR 命中）。
    // 别名内容是静态表，与 knownCharters 无关，故这些用例不依赖上面的 Charters fixture。
    // ──────────────────────────────────────────────────────────────────────

    [TestCase("沙发太完成表",   "沙发太", "サファ太")]
    [TestCase("沙发太将完成表", "沙发太", "サファ太")]
    [TestCase("企鹅完成表",     "企鹅",   "ペンギン")]
    [TestCase("柠檬神完成表",   "柠檬",   "じゃこレモン")]
    [TestCase("二大爷完成表",   "二大爷", "ニャイン")]
    [TestCase("maistar神完成表", "maistar", "mai-Star")]
    public void ParsesCharterAlias(string raw, string input, string expectedName)
    {
        var q = MustParse(raw);
        Assert.That(q.Selectors.Single(), Is.InstanceOf<PlateData.Selector.CharterAlias>());
        var ca = (PlateData.Selector.CharterAlias)q.Selectors.Single();
        Assert.That(ca.Input, Is.EqualTo(input));
        Assert.That(ca.Names, Has.Member(expectedName));
    }

    [Test]
    public void CharterAliasMergesAlterEgos()
    {
        // "沙发太" 合并本名 + 高难马甲；"哈皮" 合并 はっぴー + 緑風 犬三郎。
        var sa = (PlateData.Selector.CharterAlias)MustParse("沙发太完成表").Selectors.Single();
        Assert.That(sa.Names, Is.SupersetOf(new[] { "サファ太", "-ZONE- SaFaRi" }));

        var happy = (PlateData.Selector.CharterAlias)MustParse("哈皮完成表").Selectors.Single();
        Assert.That(happy.Names, Is.SupersetOf(new[] { "はっぴー", "緑風 犬三郎" }));
    }

    [Test]
    public void CharterAliasCarriesExclusions()
    {
        // 「小鸟游」带反向排除：含「小鳥遊」却属 サファ太 的致敬独谱要剔除（匹配层用）。
        var ca = (PlateData.Selector.CharterAlias)MustParse("小鸟游完成表").Selectors.Single();
        Assert.That(ca.Names, Has.Member("Phoenix"));
        Assert.That(ca.Exclude, Has.Member("サファ太 respects for 小鳥遊さん"));
    }

    [TestCase("华火职人完成表", "华火职人")] // 别名含版本代字「华」(= 熊華 でらっくす)
    [TestCase("桃子猫完成表",   "桃子猫")]   // 别名含版本代字「桃」(= PiNK)
    public void CharterAliasContainingPlateKanjiBeatsPlate(string raw, string input)
    {
        // 别名作为更长 token 靠长度压过单字代字，不被切成 Plate + 残字。
        var q = MustParse(raw);
        Assert.That(q.Selectors, Has.None.InstanceOf<PlateData.Selector.Plate>());
        Assert.That(q.Selectors.OfType<PlateData.Selector.CharterAlias>().Single().Input, Is.EqualTo(input));
    }

    [Test]
    public void CharterAliasSevenThreeBeatsConstant()
    {
        // "7.3" 与定数 7.3 同形，按谱师别名优先。
        var q = MustParse("7.3完成表");
        Assert.That(q.Selectors, Has.None.InstanceOf<PlateData.Selector.Constant>());
        Assert.That(q.Selectors.OfType<PlateData.Selector.CharterAlias>().Single().Names, Has.Member("シチミヘルツ"));
    }

    [Test]
    public void RealConstantStillParsesWhenNotAnAlias()
    {
        // 非别名的定数照常解析（回归：别名优先只影响 "7.3"）。
        var q = MustParse("14.6完成表");
        Assert.That(q.Selectors.Single(), Is.InstanceOf<PlateData.Selector.Constant>());
        Assert.That(((PlateData.Selector.Constant)q.Selectors.Single()).Value, Is.EqualTo(14.6).Within(0.001));
    }

    [Test]
    public void CharterAliasCombinesWithVersionPlate()
    {
        // "真桃子猫将完成表" → Plate(真) ∩ CharterAlias(桃子猫)；「桃」不被当版本。
        var q = MustParse("真桃子猫将完成表");
        Assert.That(q.Selectors, Has.Exactly(2).Items);
        Assert.That(q.Selectors.OfType<PlateData.Selector.Plate>().Single().Kanji, Is.EqualTo("真"));
        Assert.That(q.Selectors.OfType<PlateData.Selector.CharterAlias>().Single().Input, Is.EqualTo("桃子猫"));
        Assert.That(q.Threshold.DisplayName, Is.EqualTo("SSS"));
    }

    [Test]
    public void CharterAliasYieldsToRealCharterNameItIsSubstringOf()
    {
        // 别名 "Revo" 是真名 "Revo@LC" 的子串：用户输完整真名时反查保护让整段走 precise Charter，
        // 不切成 CharterAlias("Revo") + 残段。
        var q = MustParse("Revo@LC完成表");
        Assert.That(q.Selectors, Has.None.InstanceOf<PlateData.Selector.CharterAlias>());
        Assert.That(((PlateData.Selector.Charter)q.Selectors.Single()).Name, Is.EqualTo("Revo@LC"));
    }

    // ──────────────────────────────────────────────────────────────────────
    // 「定数」前缀：强制定数解析，与同形谱师别名「7.3」消歧。
    // ──────────────────────────────────────────────────────────────────────

    [TestCase("定数7.3完成表")]
    public void ConstantPrefixForcesConstantOverAlias(string raw)
    {
        var q = MustParse(raw);
        Assert.That(q.Selectors, Has.None.InstanceOf<PlateData.Selector.CharterAlias>());
        Assert.That(((PlateData.Selector.Constant)q.Selectors.Single()).Value, Is.EqualTo(7.3).Within(0.001));
    }

    [Test]
    public void ConstantPrefixWorksForOrdinaryConstants()
    {
        // 普通定数加前缀也可（一般无需，但不应报错）。
        var q = MustParse("定数14.6神完成表");
        Assert.That(((PlateData.Selector.Constant)q.Selectors.Single()).Value, Is.EqualTo(14.6).Within(0.001));
        Assert.That(q.Threshold.DisplayName, Is.EqualTo("AP"));
    }

    [Test]
    public void BareSevenThreeStillResolvesToCharterAliasNotConstant()
    {
        // 回归：无前缀的「7.3」仍按谱师别名（别名优先于同形定数）。
        var q = MustParse("7.3完成表");
        Assert.That(q.Selectors, Has.None.InstanceOf<PlateData.Selector.Constant>());
        Assert.That(q.Selectors.Single(), Is.InstanceOf<PlateData.Selector.CharterAlias>());
    }

    // Jack / 群青リコリス 未设别名（本身可打）。验证其相关署名仍正确解析为 Charter。
    [Test]
    public void JaqParsesAsCharterNotThresholdA()
    {
        // 「JAQ」是 Jack 变体署名；中间「A」不能被当 Achievement 阈值剥成「JQ」。
        var q = MustParse("JAQ完成表");
        Assert.That(q.Selectors.Single(), Is.InstanceOf<PlateData.Selector.Charter>());
        Assert.That(((PlateData.Selector.Charter)q.Selectors.Single()).Name, Is.EqualTo("JAQ"));
        Assert.That(q.Threshold.DisplayName, Is.EqualTo("SSS")); // 默认阈值，未误吞 A
    }

    [Test]
    public void JackResolvesAsCharterAndMatchesCollab()
    {
        // 打「Jack」按 Charter 解析（小写 a/c 不被当阈值），substring 命中合作署名「Jack & Licorice Gunjyo」。
        var q = MustParse("Jack完成表");
        Assert.That(q.Selectors.Single(), Is.InstanceOf<PlateData.Selector.Charter>());
        var c = (PlateData.Selector.Charter)q.Selectors.Single();
        Assert.That(c.Name, Is.EqualTo("Jack"));
        Assert.That(Charters.Any(x => x.Contains(c.Name)), Is.True); // 含 "Jack & Licorice Gunjyo"
    }

    [Test]
    public void GunjyoTypeableResolvesAsCharter()
    {
        // 群青リコリス 未设别名但可打：直接打名字按 Charter 解析（不被代字/别名误吞）。
        var q = MustParse("群青リコリス完成表");
        Assert.That(q.Selectors.Single(), Is.InstanceOf<PlateData.Selector.Charter>());
        Assert.That(((PlateData.Selector.Charter)q.Selectors.Single()).Name, Is.EqualTo("群青リコリス"));
    }

    // ──────────────────────────────────────────────────────────────────────
    // 谱师身份并集（CharterIdentityMap + MatchCharter）：精确输入某身份名时按人级并集匹配，
    // 使真名查询与别名查询同集。解析层不感知（selector 类型不变）。
    // ──────────────────────────────────────────────────────────────────────

    // 同一人的不同身份互相带出（含合作署名）；大小写不敏感。
    [TestCase("The ALiEN",  "隅田川星人",     true)]
    [TestCase("The ALiEN",  "隅田川華火大会", true)]
    [TestCase("the alien",  "隅田川星人",     true)]
    [TestCase("隅田川星人", "The ALiEN",      true)]
    [TestCase("隅田川星人", "The ALiEN vs. Phoenix", true)]
    [TestCase("翠楼屋",     "翡翠マナ",       true)]
    [TestCase("翡翠マナ",   "翠楼屋",         true)]
    [TestCase("Phoenix",    "小鳥遊さん",     true)]
    [TestCase("BELiZHEL",   "Luxizhel",       true)]
    [TestCase("ロシェ＠ペンギン", "ロシェ@ペンギン", true)]           // 全角＠身份（实际署名写法），与半角同人
    [TestCase("チャン@DP皆伝", "舞舞10年ズ ～ファイナル～", true)]   // 短子串「舞舞10年ズ」覆盖两种合作署名
    [TestCase("はっぴー",       "舞舞10年ズ ～ファイナル～", true)]
    // 合作名义不是身份：精确打合作名义仍只查该署名。
    [TestCase("七味星人",   "隅田川星人",     false)]
    [TestCase("七味星人",   "超七味星人",     true)]  // substring 命中，非身份并集
    // 非身份输入退化为单一 substring。
    [TestCase("Jack",       "Jack & Licorice Gunjyo", true)]
    [TestCase("Jack",       "隅田川星人",     false)]
    public void MatchCharterUnifiesIdentitiesOfSamePerson(string input, string signed, bool expected)
    {
        Assert.That(PlateData.MatchCharter(signed, input), Is.EqualTo(expected));
    }

    [Test]
    public void MatchCharterAppliesExcludeToIdentityQueries()
    {
        // 「サファ太 respects for 小鳥遊さん」是 サファ太 的致敬独谱：身份查询（小鳥遊/Phoenix）要剔除，
        // 但按 サファ太 身份查询要命中。
        const string respects = "サファ太 respects for 小鳥遊さん";
        Assert.That(PlateData.MatchCharter(respects, "小鳥遊"),  Is.False);
        Assert.That(PlateData.MatchCharter(respects, "Phoenix"), Is.False);
        Assert.That(PlateData.MatchCharter(respects, "サファ太"), Is.True);
    }

    [Test]
    public void CharterIdentityMapIsConsistent()
    {
        // 每个身份名必须与其名义组相关（身份是某名义的 substring 或反之），防止身份挂错组。
        foreach (var (identity, (names, _)) in PlateData.CharterIdentityMap)
        {
            Assert.That(names.Any(n =>
                    n.Contains(identity, StringComparison.OrdinalIgnoreCase)
                    || identity.Contains(n, StringComparison.OrdinalIgnoreCase)),
                Is.True, $"身份「{identity}」与其名义组无关联");
        }
    }

    [Test]
    public void IdentityQueryKeepsCharterSelectorType()
    {
        // 身份并集只在匹配层生效，解析层契约不变：真名输入仍是普通 Charter selector。
        var q = MustParse("翠楼屋将完成表");
        Assert.That(q.Selectors.Single(), Is.InstanceOf<PlateData.Selector.Charter>());
    }

    // 别名/定数 token 嵌在真名里时不参与竞争：与等级组合的真名查询不被切开（否则静默丢同人署名）。
    [TestCase("隅田川星人14完成表", "隅田川星人")] // 「隅田川星人」内嵌别名 key「隅田川」
    [TestCase("7.3Hz 14完成表",     "7.3Hz")]     // 「7.3Hz」内嵌别名/定数同形 token「7.3」
    public void IdentityNameEmbeddingAliasKeySurvivesComboQuery(string raw, string charter)
    {
        var q = MustParse(raw);
        Assert.That(q.Selectors.OfType<PlateData.Selector.Charter>().Single().Name, Is.EqualTo(charter));
        Assert.That(q.Selectors.OfType<PlateData.Selector.Level>().Single().Label, Is.EqualTo("14"));
    }

    [Test]
    public void AliasComboWithLevelStillParsesAsAlias()
    {
        // 别名不嵌在任何真名里时，组合查询照常走别名（回归）。
        var q = MustParse("川哥14完成表");
        Assert.That(q.Selectors.OfType<PlateData.Selector.CharterAlias>().Single().Input, Is.EqualTo("川哥"));
        Assert.That(q.Selectors.OfType<PlateData.Selector.Level>().Single().Label, Is.EqualTo("14"));
    }

    // ---- 游戏内成就姓名框贴图映射 ----

    [TestCase("樱将完成表", "UI_Plate_006125.png")]    // 简体代字同样命中
    [TestCase("櫻将完成表", "UI_Plate_006125.png")]
    [TestCase("櫻SSS完成表", "UI_Plate_006125.png")]   // 按 (Dim, Level) 判，不看用户敲的别名
    [TestCase("超极完成表", "UI_Plate_006104.png")]
    [TestCase("真极完成表", "UI_Plate_006101.png")]    // 真系只占 6101-6103 三号
    [TestCase("真神完成表", "UI_Plate_006102.png")]
    [TestCase("真舞舞完成表", "UI_Plate_006103.png")]
    [TestCase("霸者完成表", "UI_Plate_006148.png")]    // 固有阈值 A
    [TestCase("舞舞舞完成表", "UI_Plate_006152.png")]  // 舞系 + 舞舞
    [TestCase("熊极完成表", "UI_Plate_055101.png")]    // DX 时代块内后四位是 5101（编号体系例外）
    [TestCase("熊舞舞完成表", "UI_Plate_055104.png")]
    [TestCase("华神完成表", "UI_Plate_109103.png")]
    [TestCase("镜将完成表", "UI_Plate_559102.png")]
    [TestCase("彩将完成表", "UI_Plate_609102.png")]
    [TestCase("彩舞舞完成表", "UI_Plate_609104.png")]
    [TestCase("丸极完成表", "UI_Plate_659101.png")]
    [TestCase("丸将完成表", "UI_Plate_659102.png")]
    [TestCase("丸神完成表", "UI_Plate_659103.png")]
    [TestCase("丸舞舞完成表", "UI_Plate_659104.png")]
    [TestCase("廻极完成表", "UI_Plate_709101.png")]
    [TestCase("廻将完成表", "UI_Plate_709102.png")]
    [TestCase("廻神完成表", "UI_Plate_709103.png")]
    [TestCase("廻舞舞完成表", "UI_Plate_709104.png")]
    [TestCase("回极完成表",   "UI_Plate_709101.png")]
    [TestCase("回将完成表",   "UI_Plate_709102.png")]
    [TestCase("回神完成表",   "UI_Plate_709103.png")]
    [TestCase("回舞舞完成表", "UI_Plate_709104.png")]
    public void NamePlateImageResolves(string raw, string expected)
    {
        Assert.That(PlateData.NamePlateImage(MustParse(raw)), Is.EqualTo(expected));
    }

    [TestCase("真将完成表")]      // 真系历来无「将」
    [TestCase("樱大将完成表")]    // 大将(SSS+)没有对应姓名框
    [TestCase("霸者神完成表")]    // 覆盖固有阈值后不再是「霸者」姓名框
    [TestCase("镜代V家将完成表")] // 多 selector 不出牌
    [TestCase("翠楼屋将完成表")]  // 非版本代字查询
    public void NamePlateImageAbsent(string raw)
    {
        Assert.That(PlateData.NamePlateImage(MustParse(raw)), Is.Null);
    }

    // ──────────────────────────────────────────────────────────────────────
    // ジングルベル(SD, 70)：圣诞期间限定出身，游戏内三个真牌（真極/真神/真舞舞）的
    // 条件历来不含它；真将不存在、舞/霸者与其余查询照常计入。
    // ──────────────────────────────────────────────────────────────────────

    [TestCase("真极完成表")]
    [TestCase("真神完成表")]
    [TestCase("真舞舞完成表")]
    [TestCase("真极红谱完成表")]  // 显示牌子的难度子视图同样排除
    public void JingleBellExcludedFromRealShinPlates(string raw)
    {
        Assert.That(PlateData.IsPlateExcludedSong(MustParse(raw), CreateSong(70, "maimai")), Is.True);
    }

    [TestCase("真将完成表")]   // 真将不是真实存在的牌子
    [TestCase("真完成表")]     // 默认阈值=将
    [TestCase("舞极完成表")]   // 舞系计入
    [TestCase("舞舞舞完成表")]
    [TestCase("霸者完成表")]
    public void JingleBellKeptOutsideRealShinPlates(string raw)
    {
        Assert.That(PlateData.IsPlateExcludedSong(MustParse(raw), CreateSong(70, "maimai")), Is.False);
    }

    [Test]
    public void ShinPlateExclusionOnlyTargetsJingleBell()
    {
        Assert.That(PlateData.IsPlateExcludedSong(MustParse("真极完成表"), CreateSong(17, "maimai")), Is.False);
    }

    // ──────────────────────────────────────────────────────────────────────
    // 姓名框实际条件谱面
    // ──────────────────────────────────────────────────────────────────────

    [TestCase("樱将完成表")]
    [TestCase("樱将红谱完成表")]
    public void NamePlateChartsCoverBasicToMaster(string raw)
    {
        var charts = PlateData.NamePlateCharts(MustParse(raw), [CreateSong(500, "maimai PiNK PLUS"), CreateSong(501, "maimai PiNK")]);
        Assert.That(charts.Select(c => (c.Song.Id, c.LevelIdx)), Is.EquivalentTo(new[] { (500L, 0), (500L, 1), (500L, 2), (500L, 3) }));
    }

    [TestCase("舞将完成表")]
    [TestCase("霸者完成表")]
    public void NamePlateChartsKeepWhitelistedRemaster(string raw)
    {
        var charts = PlateData.NamePlateCharts(MustParse(raw), [CreateSong(17, "maimai"), CreateSong(18, "maimai")]);
        Assert.That(charts.Where(c => c.LevelIdx == 4).Select(c => c.Song.Id), Is.EquivalentTo(new[] { 17L }));
        Assert.That(charts.Count(c => c.LevelIdx < 4), Is.EqualTo(8));
    }

    [TestCase("双将完成表", 100018, "maimai でらっくす BUDDiES")] // 宴谱
    [TestCase("真极完成表", 70, "maimai")]                        // ジングルベル
    [TestCase("樱大将完成表", 500, "maimai PiNK PLUS")]           // 无对应姓名框
    public void NamePlateChartsExcluded(string raw, long id, string version)
    {
        Assert.That(PlateData.NamePlateCharts(MustParse(raw), [CreateSong(id, version)]), Is.Empty);
    }

    // ──────────────────────────────────────────────────────────────────────
    // 难度别名剥离（curve 等按曲命令的可选难度字段，句首/句尾均可、空格可省略）。
    // 纯语法层测试：「白金ディスコ」这类以色字开头的真实歌名由调用方保护——handler
    // 整串优先搜歌，仅无结果时才用剥离结果重搜。
    // ──────────────────────────────────────────────────────────────────────

    [TestCase("白谱 系ぎて",       4, "系ぎて")]
    [TestCase("系ぎて 白谱",       4, "系ぎて")]  // 难度字段可在曲名后
    [TestCase("系ぎて白谱",        4, "系ぎて")]
    [TestCase("紫谱潘",            3, "潘")]      // 空格可省略
    [TestCase("紫潘",              3, "潘")]      // 单字色名免空格
    [TestCase("潘紫",              3, "潘")]
    [TestCase("红谱11663",         2, "11663")]   // 歌曲 id 同样可接
    [TestCase("11663 红谱",        2, "11663")]
    [TestCase("mst 潘",            3, "潘")]      // 大小写不敏感
    [TestCase("MAS潘",             3, "潘")]      // 社区惯用缩写；最长优先保证不抢 MASTER
    [TestCase("Re:MASTER 系ぎて",  4, "系ぎて")]
    [TestCase("潘 remas",          4, "潘")]      // 免冒号缩写，后缀同样可用
    [TestCase("ReMASTER系ぎて",    4, "系ぎて")]
    [TestCase("EXP1",              2, "1")]       // ASCII token 后随数字满足词边界
    [TestCase("白金ディスコ",      4, "金ディスコ")] // 语法层会剥；整串优先搜歌保证实际按歌名处理
    public void DifficultyAffixStrips(string input, int idx, string rest)
    {
        var ok = PlateData.TryStripDifficultyAffix(input.AsMemory(), out var levelIdx, out var remaining);
        Assert.That(ok, Is.True);
        Assert.That(levelIdx, Is.EqualTo(idx));
        Assert.That(remaining.ToString(), Is.EqualTo(rest));
    }

    [TestCase("MASTERPIECE")]  // ASCII token 后随字母不算前缀
    [TestCase("TRUEMASTER")]   // 句尾 token 前是字母同样不算
    [TestCase("紫谱")]         // 剥离后为空：整串按歌名
    [TestCase("白")]
    [TestCase("系ぎて")]
    public void DifficultyAffixLeavesSongQueryIntact(string input)
    {
        var ok = PlateData.TryStripDifficultyAffix(input.AsMemory(), out _, out var remaining);
        Assert.That(ok, Is.False);
        Assert.That(remaining.ToString(), Is.EqualTo(input));
    }

    // 宽松变体（容错率对话等无歌名混杂的上下文）：单字免空格、接受首字母、剩余可为空。
    [TestCase("紫100.5",        3, "100.5")]
    [TestCase("m100",           3, "100")]
    [TestCase("r99.5",          4, "99.5")]
    [TestCase("MAS100",         3, "100")]
    [TestCase("Re:Master 100",  4, "100")]
    [TestCase("绿谱100",        0, "100")]
    [TestCase("master",         3, "")]     // 剩余为空由达成率解析处理
    public void LooseDifficultyPrefixStrips(string input, int idx, string rest)
    {
        var ok = PlateData.TryStripDifficultyPrefixLoose(input.AsMemory(), out var levelIdx, out var remaining);
        Assert.That(ok, Is.True);
        Assert.That(levelIdx, Is.EqualTo(idx));
        Assert.That(remaining.ToString(), Is.EqualTo(rest));
    }

    [TestCase("100.5")]
    [TestCase("x100")]
    [TestCase("")]
    public void LooseDifficultyPrefixRejectsNonDifficulty(string input)
    {
        Assert.That(PlateData.TryStripDifficultyPrefixLoose(input.AsMemory(), out _, out _), Is.False);
    }

    private static PlateData.Query MustParseBest(string raw)
    {
        Assert.That(PlateData.TryParseBest(raw, Charters, Artists, out var query), Is.True, raw);
        return query!;
    }

    [TestCase("ap50",      PlateData.Dimension.Fc,          3)]
    [TestCase("AP b50",    PlateData.Dimension.Fc,          3)]
    [TestCase("apb50",     PlateData.Dimension.Fc,          3)]
    [TestCase("ap 50",     PlateData.Dimension.Fc,          3)]
    [TestCase("AP+50",     PlateData.Dimension.Fc,          4)]
    [TestCase("理论值50",  PlateData.Dimension.Fc,          4)]
    [TestCase("fc+b50",    PlateData.Dimension.Fc,          2)]
    [TestCase("sss+50",    PlateData.Dimension.Achievement, 13)]
    [TestCase("FDX+ B50",  PlateData.Dimension.Fs,          5)]
    [TestCase("五星50",    PlateData.Dimension.DxScore,     5)]
    [TestCase("六星50",    PlateData.Dimension.DxScore,     6)]
    [TestCase("6星b50",    PlateData.Dimension.DxScore,     6)]
    [TestCase("6*50",      PlateData.Dimension.DxScore,     6)]
    public void BestParsesThresholdOnlyAsAllCharts(string raw, PlateData.Dimension dim, int level)
    {
        var query = MustParseBest(raw);
        Assert.Multiple(() =>
        {
            Assert.That(query.Selectors, Is.Empty);
            Assert.That(query.Threshold.Dim, Is.EqualTo(dim));
            Assert.That(query.Threshold.Level, Is.EqualTo(level));
            Assert.That(query.LevelIdxes, Is.EqualTo(new[] { 0, 1, 2, 3, 4 }));
        });
    }

    [TestCase("bb50",     2)]
    [TestCase("B b50",    2)]
    [TestCase("bbb50",    3)]
    [TestCase("BBB b50",  4)]
    [TestCase("bbbb50",   4)]
    public void BestStripsB50BeforeReadingBRanks(string raw, int level)
    {
        var query = MustParseBest(raw);
        Assert.That((query.Threshold.Dim, query.Threshold.Level), Is.EqualTo((PlateData.Dimension.Achievement, level)));
    }

    [TestCase("b50")]
    [TestCase("B50")]
    [TestCase("b 50")]
    [TestCase(" b50 ")]
    [TestCase("50")]
    [TestCase("ap")]
    [TestCase("将50")]
    [TestCase("大将b50")]
    [TestCase("真将50")]
    [TestCase("极50")]
    [TestCase("神50")]
    [TestCase("舞将50")]
    [TestCase("ap 六星50")]
    [TestCase("info In Chaos50")]
    [TestCase("line 250")]
    public void BestRejectsPlainB50PlateOnlyWordsAndUnknownText(string raw)
    {
        Assert.That(PlateData.TryParseBest(raw, Charters, Artists, out _), Is.False);
    }

    [Test]
    public void BestWithoutThresholdAcceptsAnyScoreAndAllDifficulties()
    {
        var query = MustParseBest("真代50");
        Assert.Multiple(() =>
        {
            Assert.That(query.Selectors.Single(), Is.InstanceOf<PlateData.Selector.Plate>());
            Assert.That(query.Threshold.Level, Is.Zero);
            Assert.That(query.LevelIdxes, Is.EqualTo(new[] { 0, 1, 2, 3, 4 }));
        });
    }

    [TestCase("Jack ap50",    typeof(PlateData.Selector.Charter))]
    [TestCase("DECO*27 50",   typeof(PlateData.Selector.Artist))]
    [TestCase("rintaro soma 50", typeof(PlateData.Selector.CharterOrArtist))]
    [TestCase("沙发太50",     typeof(PlateData.Selector.CharterAlias))]
    public void BestAcceptsCompleteNamesAndAliases(string raw, Type selector)
    {
        Assert.That(MustParseBest(raw).Selectors.Single(), Is.InstanceOf(selector));
    }

    [TestCase("东方50",            "东方Project")]
    [TestCase("東方50",            "东方Project")]
    [TestCase("東方Project b50",   "东方Project")]
    [TestCase("VOCALOID50",        "niconico & VOCALOID")]
    [TestCase("vocaloid ap50",     "niconico & VOCALOID")]
    [TestCase("v家50",             "niconico & VOCALOID")]
    [TestCase("niconico50",        "niconico & VOCALOID")]
    [TestCase("ボカロ50",          "niconico & VOCALOID")]
    [TestCase("中二50",            "音击&中二节奏")]
    public void BestAcceptsGenreAliasesInAnyCase(string raw, string genre)
    {
        Assert.That(((PlateData.Selector.Genre)MustParseBest(raw).Selectors.Single()).FullName, Is.EqualTo(genre));
    }

    [TestCase("東方完成表",   "东方Project")]
    [TestCase("vocaloid完成表", "niconico & VOCALOID")]
    public void PlateAcceptsTraditionalAndLowercaseGenreAliases(string raw, string genre)
    {
        Assert.That(((PlateData.Selector.Genre)MustParse(raw).Selectors.Single()).FullName, Is.EqualTo(genre));
    }

    [TestCase("Jac ap50")]
    [TestCase("sasakure 50")]
    [TestCase("舞舞50")]
    [TestCase("SAMBA 50")]
    public void BestRejectsPartialNamesThatPlateWouldAccept(string raw)
    {
        Assert.That(PlateData.TryParseBest(raw, Charters, Artists, out _), Is.False);
    }

    [Test]
    public void BestIgnoresPlateImpliedThreshold()
    {
        var query = MustParseBest("霸者50");
        Assert.That(query.Threshold.Level, Is.Zero);
    }

    [Test]
    public void BestCombinesScopesDifficultiesAndThreshold()
    {
        var query = MustParseBest("翠楼屋 14+ 紫谱/白谱 六星b50");
        Assert.Multiple(() =>
        {
            Assert.That(query.Selectors.OfType<PlateData.Selector.Charter>().Single().Name, Is.EqualTo("翠楼屋"));
            Assert.That(query.Selectors.OfType<PlateData.Selector.Level>().Single().Label, Is.EqualTo("14+"));
            Assert.That(query.LevelIdxes, Is.EqualTo(new[] { 3, 4 }));
            Assert.That(query.Threshold, Is.EqualTo(new PlateData.Threshold(PlateData.Dimension.DxScore, 6, "6★")));
        });
    }

    [Test]
    public void PlateStillRejectsSixStarsAndKeepsPlateWords()
    {
        Assert.Multiple(() =>
        {
            Assert.That(MustParse("真将完成表").Threshold.Level, Is.EqualTo(12));
            Assert.That(MustParse("14+完成表").Threshold, Is.EqualTo(PlateData.DefaultThreshold));
            Assert.That(MustParse("14+ 5星完成表").Threshold.Level, Is.EqualTo(5));
            Assert.That(MustParse("14+ 六星完成表").Threshold.Dim, Is.Not.EqualTo(PlateData.Dimension.DxScore));
        });
    }
}
