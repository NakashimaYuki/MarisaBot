using System;
using System.Collections.Generic;
using System.Dynamic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Marisa.Plugin.MaiMaiDx;
using Marisa.Plugin.Shared.MaiMaiDx;
using Marisa.Plugin.Shared.Util;
using Marisa.Plugin.Shared.Util.SongDb;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using NUnit.Framework;

namespace Marisa.Plugin.Test;

public class Ma2ChartCatalogTest
{
    private string _tempDir = "";

    [SetUp]
    public void SetUp()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"marisa-ma2-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
    }

    [TearDown]
    public void TearDown()
    {
        if (Directory.Exists(_tempDir))
        {
            try { Directory.Delete(_tempDir, recursive: true); } catch {}
        }
    }

    [Test]
    public void Ma2ChartParser_Should_Parse_Larva_Bar92_With_Exact_Simai_And_Ms_Timings()
    {
        var ma2 = """
        VERSION	0.00.00	1.03.00
        BPM_DEF	202.000	202.000	202.000	202.000
        MET_DEF	4	4
        RESOLUTION	384
        BPM	0	0	202.000
        BST	92	192	2
        SI_	92	192	2	96	24	5
        BST	92	192	6
        SI_	92	192	6	96	24	1
        BRK	92	264	2
        BRK	92	264	6
        BST	92	336	0
        SSL	92	336	0	96	72	4
        BRK	92	336	4
        BRK	93	96	7
        """;

        var chart = Ma2ChartParser.Parse(ma2);
        Assert.That(chart.Slides.Count, Is.EqualTo(3));
        Assert.That(chart.Slides[0].ShootTicks, Is.EqualTo(24));
        Assert.That(chart.Slides[0].ShootMs, Is.EqualTo(74.26).Within(0.1));
        Assert.That(chart.Slides[2].Shape, Is.EqualTo("SSL"));
        Assert.That(chart.Slides[2].ShootTicks, Is.EqualTo(72));

        var features = Ma2ChartParser.ExtractFeatures(746, 3, "charts/746/746_03.ma2", false, chart);
        Assert.That(features.Slide16_1Count, Is.EqualTo(2));
        Assert.That(features.FastSlideUnder100msCount, Is.EqualTo(2));
        Assert.That(features.ThunderSlideCount, Is.EqualTo(1));
        Assert.That(features.AntiRubSlideCount, Is.EqualTo(2)); // 92:264 BRK falls strictly inside 92:192..92:288!
        Assert.That(features.FirstSlide16_1Bar, Is.EqualTo(92));

        var (lines, anns) = Ma2ChartParser.RenderSimaiRange(chart, 92, 93);
        Assert.That(lines.Count, Is.EqualTo(2));
        Assert.That(lines[0], Does.Contain("{16}"));
        Assert.That(lines[0], Does.Contain("3b-6[16:1]"));
        Assert.That(lines[0], Does.Contain("7b-2[16:1]"));
        Assert.That(lines[0], Does.Contain("1bs5[16:3]"));
        Assert.That(anns.Any(a => a.Contains("74.3ms")), Is.True);
    }

    [Test]
    public void Ma2ChartParser_Should_Handle_V104_BreakSlides_ChainSlides_BpmChanges_And_Wifi()
    {
        var ma2 = """
        VERSION	0.00.00	1.04.00
        BPM_DEF	150.000	150.000	200.000	150.000
        RESOLUTION	384
        BPM	0	0	150.000
        BPM	2	0	200.000
        NMSTR	1	0	0
        NMSI_	1	0	0	96	48	3
        CNSI_	1	144	3	0	48	6
        BRSTR	2	0	1
        BRSF_	2	0	1	96	24	5
        NMTTP	2	96	0	C	1	M1
        """;

        var chart = Ma2ChartParser.Parse(ma2);
        var f = Ma2ChartParser.ExtractFeatures(11999, 3, "test.ma2", false, chart);

        Assert.That(f.BpmChangeCount, Is.EqualTo(1));
        Assert.That(f.MinBpm, Is.EqualTo(150.0));
        Assert.That(f.MaxBpm, Is.EqualTo(200.0));
        Assert.That(f.ChainSlideCount, Is.EqualTo(1));
        Assert.That(f.BreakSlideCount, Is.EqualTo(1));
        Assert.That(f.WifiSlideCount, Is.EqualTo(1));
        Assert.That(f.Slide16_1Count, Is.EqualTo(1));
        Assert.That(f.FastSlideUnder100msCount, Is.EqualTo(1)); // 24 ticks @ 200 BPM = 75ms <= 100ms

        var (lines, _) = Ma2ChartParser.RenderSimaiRange(chart, 1, 2);
        Assert.That(lines[0], Does.Contain("1-4-7[4:1]")); // chained NMSI_ + CNSI_ merged into 1-4-7!
        Assert.That(lines[1], Does.Contain("2bw6[16:1]b"));
        Assert.That(lines[1], Does.Contain("Cf"));
    }

    [Test]
    public void ChartCatalog_And_Tools_Should_Index_Cache_And_Filter_By_Version_And_Bpm()
    {
        var chartsDir = Path.Combine(_tempDir, "charts");
        Directory.CreateDirectory(Path.Combine(chartsDir, "746"));
        Directory.CreateDirectory(Path.Combine(chartsDir, "400"));

        File.WriteAllText(Path.Combine(chartsDir, "746", "746_03.ma2"), """
        VERSION	0.00.00	1.03.00
        BPM_DEF	202.000	202.000	202.000	202.000
        RESOLUTION	384
        BPM	0	0	202.000
        BST	10	0	2
        SI_	10	0	2	96	24	5
        BST	10	0	6
        SI_	10	0	6	96	24	1
        """);

        File.WriteAllText(Path.Combine(chartsDir, "400", "400_03.ma2"), """
        VERSION	0.00.00	1.03.00
        BPM_DEF	150.000	150.000	150.000	150.000
        RESOLUTION	384
        BPM	0	0	150.000
        STR	5	0	0
        SI_	5	0	0	96	24	4
        STR	5	96	1
        SI_	5	96	1	96	24	5
        STR	5	192	2
        SI_	5	192	2	96	24	6
        """);

        File.WriteAllText(Path.Combine(_tempDir, "manifest.json"), """
        [
          {
            "id": 746, "title": "larva", "artist": "ガリガリさむし", "bpm": 202, "addVersion": "MiLKPLUS", "isUtage": false,
            "charts": [{ "diffIdx": 3, "file": "charts/746/746_03.ma2", "format": "ma2", "level": 14, "levelDecimal": 8, "notesDesigner": "Jack", "isEnable": true }]
          },
          {
            "id": 400, "title": "7thSense", "artist": "t+pazolite", "bpm": 150, "addVersion": "PiNK", "isUtage": false,
            "charts": [{ "diffIdx": 3, "file": "charts/400/400_03.ma2", "format": "ma2", "level": 14, "levelDecimal": 4, "notesDesigner": "Jack", "isEnable": true }]
          }
        ]
        """);

        var catalog = new Ma2ChartCatalog(_tempDir);
        Assert.That(catalog.IsAvailable, Is.True);
        Assert.That(catalog.AllFeatures.Count, Is.EqualTo(2));
        Assert.That(File.Exists(Path.Combine(_tempDir, $"chart_features_v{Ma2ChartCatalog.CacheSchemaVersion}.json")), Is.True);

        // Reload from disk cache cleanly
        var reloaded = new Ma2ChartCatalog(_tempDir);
        Assert.That(reloaded.AllFeatures.Count, Is.EqualTo(2));

        // Wire into MaiMaiChatTools
        var aliasPath = Path.Combine(_tempDir, "aliases.tsv");
        File.WriteAllText(aliasPath, "larva\t毛毛虫\n7thSense\t七感\n");
        var songDb = new SongDb<MaiMaiSong>(aliasPath, Path.Combine(_tempDir, "tmp.tsv"), () =>
        [
            MakeSong(746, "larva", "SD", "ガリガリさむし", 202, "MiLK PLUS", [7.0, 9.9, 12.9, 14.8]),
            MakeSong(400, "7thSense", "SD", "t+pazolite", 150, "maimai PiNK", [7.0, 10.0, 13.0, 14.4])
        ]);

        var tools = new MaiMaiChatTools(songDb, RecommendationDifficultyCatalog.Empty, () => new Dictionary<long, IReadOnlyList<MaiMaiSongTitleEntry>>(), () => [], () => [], reloaded);
        Assert.That(tools.BuildTools().Select(t => t.Name), Does.Contain("get_maimai_chart_simai").And.Contain("query_maimai_chart_patterns"));

        var pink16_1 = tools.QueryChartPatterns(new JObject { ["pattern"] = "slide_16_1", ["version"] = "桃", ["min_bpm"] = 140 });
        Assert.That(pink16_1["items"]?[0]?["songId"]?.Value<long>(), Is.EqualTo(400));
        Assert.That(pink16_1["items"]?[0]?["slide16_1Count"]?.Value<int>(), Is.EqualTo(3));

        var simai = tools.GetChartSimai(new JObject { ["query"] = "毛毛虫", ["pattern"] = "16:1" });
        Assert.That(simai["found"]?.Value<bool>(), Is.True);
        Assert.That(simai["songId"]?.Value<long>(), Is.EqualTo(746));
        Assert.That(string.Join("\n", ((JArray)simai["simai"]!).Select(x => x.Value<string>())), Does.Contain("3b-6[16:1]"));
    }

    [Test]
    public void Ma2ChartParser_And_Tools_Should_Locate_Accelerating_Spin_HighDiv_And_ButtonSequence()
    {
        var ma2 = """
        VERSION	0.00.00	1.03.00
        BPM_DEF	240.000	240.000	240.000	240.000
        MET_DEF	4	4
        RESOLUTION	384
        BPM	0	0	240.000
        TAP	20	0	0
        TAP	20	24	1
        TAP	20	48	2
        TAP	20	72	3
        TAP	20	96	4
        TAP	20	120	5
        TAP	20	144	6
        TAP	20	168	7
        TAP	20	192	0
        TAP	20	216	1
        TAP	20	240	2
        TAP	20	264	3
        TAP	20	288	4
        TAP	20	312	5
        TAP	20	336	6
        TAP	20	360	7
        BRK	63	240	1
        TAP	63	264	0
        TAP	63	288	7
        TAP	63	312	6
        TAP	63	336	5
        TAP	63	360	4
        TAP	64	0	3
        TAP	64	24	2
        TAP	64	48	1
        TAP	64	72	0
        TAP	64	96	7
        TAP	64	112	6
        TAP	64	128	5
        TAP	64	144	4
        TAP	64	160	3
        TAP	64	176	2
        TAP	64	192	6
        TAP	64	224	7
        TAP	64	256	6
        TAP	64	288	7
        TAP	64	320	6
        TAP	64	352	7
        BRK	65	0	6
        BRK	65	32	6
        """;

        var chart = Ma2ChartParser.Parse(ma2);
        var features = Ma2ChartParser.ExtractFeatures(411, 3, "charts/411/411_03.ma2", false, chart);

        var highDiv = Ma2ChartParser.FindHighDivBars(chart);
        Assert.That(highDiv, Does.Contain(64));

        var topDense = Ma2ChartParser.FindTopDenseBars(chart, 3);
        Assert.That(topDense, Does.Contain(20).And.Contain(64));

        // Button sequence search should work even across bar boundaries & {48} simai commas
        Assert.That(Ma2ChartParser.FindPatternBars(chart, features, "7,8,7,8"), Does.Contain(64));
        Assert.That(Ma2ChartParser.FindPatternBars(chart, features, "7878"), Does.Contain(64));
        Assert.That(Ma2ChartParser.FindPatternBars(chart, features, "21876543"), Does.Contain(63));
        Assert.That(Ma2ChartParser.FindPatternBars(chart, features, "high_div"), Does.Contain(64));
        Assert.That(Ma2ChartParser.FindPatternBars(chart, features, "peak"), Does.Contain(20).And.Contain(64));

        // Wire into MaiMaiChatTools to verify beatIntervalMs, handOrderHint, and featureSummary arrays
        var chartsDir = Path.Combine(_tempDir, "charts", "411");
        Directory.CreateDirectory(chartsDir);
        File.WriteAllText(Path.Combine(chartsDir, "411_03.ma2"), ma2);
        File.WriteAllText(Path.Combine(_tempDir, "manifest.json"), """
        [
          {
            "id": 411, "title": "初音ミクの消失", "artist": "cosMo@暴走P", "bpm": 240, "addVersion": "PiNK", "isUtage": false,
            "charts": [{ "diffIdx": 3, "file": "charts/411/411_03.ma2", "format": "ma2", "level": 14, "levelDecimal": 6, "notesDesigner": "某S氏", "isEnable": true }]
          }
        ]
        """);

        var catalog = new Ma2ChartCatalog(_tempDir);
        var aliasPath = Path.Combine(_tempDir, "aliases_411.tsv");
        File.WriteAllText(aliasPath, "初音ミクの消失\t初音未来的消失\t消失\n");
        var songDb = new SongDb<MaiMaiSong>(aliasPath, Path.Combine(_tempDir, "tmp_411.tsv"), () =>
            [MakeSong(411, "初音ミクの消失", "SD", "cosMo@暴走P", 240, "maimai PiNK", [7.0, 10.5, 13.0, 14.6])]);
        var tools = new MaiMaiChatTools(songDb, RecommendationDifficultyCatalog.Empty, () => new Dictionary<long, IReadOnlyList<MaiMaiSongTitleEntry>>(), () => [], () => [], catalog);

        var simai = tools.GetChartSimai(new JObject { ["query"] = "初音未来的消失", ["type"] = "SD", ["level_index"] = 3, ["pattern"] = "7,8,7,8" });
        Assert.That(simai["found"]?.Value<bool>(), Is.True);
        Assert.That(simai["beatIntervalMs"]?["16th"]?.Value<double>(), Is.EqualTo(62.5).Within(0.1));
        Assert.That(simai["beatIntervalMs"]?["24th"]?.Value<double>(), Is.EqualTo(41.7).Within(0.1));
        Assert.That(simai["handOrderHint"]?.Value<string>(), Does.Contain("双手交替"));
        Assert.That(((JArray)simai["featureSummary"]!["highDivBarNumbers"]!).Select(x => x.Value<int>()), Does.Contain(64));
        Assert.That(((JArray)simai["featureSummary"]!["topDenseBarNumbers"]!).Select(x => x.Value<int>()), Does.Contain(20).And.Contain(64));
        Assert.That(simai["featureSummary"]?["bestAccelSpin"]?.Value<string>(), Does.Contain("反拍起手").And.Contain("非整圈").And.Contain("约1:04"));
        Assert.That(simai["featureSummary"]?["bestAccelSpin"]?.Value<string>(), Does.Not.Contain("M63"));
        Assert.That(simai["displayRule"]?.Value<string>(), Does.Contain("时间点"));
        Assert.That(string.Join("\n", ((JArray)simai["simai"]!).Select(x => x.Value<string>())), Does.Contain("[1:04]"));

        // Verify v2 geometric pattern queries (offbeat_accel_spin, accel_spin, FindPatternBars("accel_spin"))
        Assert.That(Ma2ChartParser.FindPatternBars(chart, features, "accel_spin"), Does.Contain(63));
        var offbeatRank = tools.QueryChartPatterns(new JObject { ["pattern"] = "offbeat_accel_spin" });
        Assert.That(offbeatRank["items"]?[0]?["songId"]?.Value<long>(), Is.EqualTo(411L));
        Assert.That(offbeatRank["items"]?[0]?["hasStrictOffbeatAccel"]?.Value<bool>(), Is.True);
        Assert.That(offbeatRank["items"]?[0]?["patternDetail"]?.Value<string>(), Does.Contain("16键 CCW"));
    }

    [Test]
    public void AnalyzeGeometricPatterns_Should_Trim_Preceding_Trill_Tail_And_Detect_Trill_And_Jack()
    {
        // Classic conflict-style 5-4-5 trill leading into an ON-BEAT 1-circle + 2-circle accelerating spin (M10:96)
        // Plus a 10-note 16th trill at M20 and a 6-note 12th jack on button 5 at M30
        var ma2 = """
        VERSION	0.00.00	1.03.00
        BPM_DEF	160.000	160.000	160.000	160.000
        RESOLUTION	384
        BPM	0	0	160.000
        TAP	10	48	4
        TAP	10	72	3
        TAP	10	96	4
        TAP	10	120	5
        TAP	10	144	6
        TAP	10	168	7
        TAP	10	192	0
        TAP	10	216	1
        TAP	10	240	2
        TAP	10	264	3
        TAP	10	288	4
        TAP	10	300	5
        TAP	10	312	6
        TAP	10	324	7
        TAP	10	336	0
        TAP	10	348	1
        TAP	10	360	2
        TAP	10	372	3
        TAP	11	0	4
        TAP	20	0	0
        TAP	20	24	1
        TAP	20	48	0
        TAP	20	72	1
        TAP	20	96	0
        TAP	20	120	1
        TAP	20	144	0
        TAP	20	168	1
        TAP	20	192	0
        TAP	20	216	1
        TAP	30	0	4
        TAP	30	32	4
        TAP	30	64	4
        TAP	30	96	4
        TAP	30	128	4
        TAP	30	160	4
        """;

        var chart = Ma2ChartParser.Parse(ma2);
        var geom = Ma2ChartParser.AnalyzeGeometricPatterns(chart);

        // Preceding '4' at M10:72 is trimmed, leaving clean on-beat 8-step + 8-step spin (not strict offbeat!)
        Assert.That(geom.AccelSpinCount, Is.EqualTo(1));
        Assert.That(geom.HasStrictOffbeatAccelSpin, Is.False);
        Assert.That(geom.OffbeatAccelSpinCount, Is.EqualTo(0));
        Assert.That(geom.BestAccelSpinLength, Is.EqualTo(17));

        // 10-note 1-2 trill at M20
        Assert.That(geom.LongestFastTrillLength, Is.EqualTo(10));
        Assert.That(geom.LongestFastTrillBar, Is.EqualTo(20));

        // 6-note jack on button 5 at M30
        Assert.That(geom.LongestJackLength, Is.EqualTo(6));
        Assert.That(geom.LongestJackBar, Is.EqualTo(30));
    }

    [Test]
    public void Ma2ChartParser_Should_Count_TrueBreak_ExBreak_And_BreakSlide_Across_All_Opcodes()
    {
        var ma2 = """
        VERSION	0.00.00	1.04.00
        BPM_DEF	180.000	180.000	180.000	180.000
        RESOLUTION	384
        BPM	0	0	180.000
        TAP	0	0	0
        NMTAP	0	48	1
        XTP	0	96	2
        EXTAP	0	144	3
        HLD	0	192	4	48
        XHO	0	240	5	48
        STR	0	288	6
        SI_	0	288	6	96	48	2
        XST	0	336	7
        NMSI_	0	336	7	96	48	3
        NMTTP	0	360	0	C	0	M1
        BRK	1	0	0
        BRTAP	1	96	1
        BST	2	0	2
        SI_	2	0	2	96	48	6
        BRSTR	2	192	3
        NMSI_	2	192	3	96	48	7
        BRHLD	3	0	4	96
        BRHLD	3	192	5	96
        BXTAP	4	0	0
        BXTAP	4	96	1
        BXSTR	5	0	2
        NMSI_	5	0	2	96	48	6
        BXHLD	5	192	3	96
        NMSTR	6	0	0
        BRSI_	6	0	0	96	48	4
        NMSTR	6	192	1
        BRSI_	6	192	1	96	48	5
        """;

        var chart = Ma2ChartParser.Parse(ma2);
        var f = Ma2ChartParser.ExtractFeatures(99999, 3, "test_breaks.ma2", false, chart);

        Assert.That(f.PlainBreakTapCount, Is.EqualTo(2));   // BRK + BRTAP
        Assert.That(f.PlainBreakStarCount, Is.EqualTo(2));  // BST + BRSTR
        Assert.That(f.PlainBreakHoldCount, Is.EqualTo(2));  // 2x BRHLD
        Assert.That(f.TrueBreakCount, Is.EqualTo(6));       // 2 + 2 + 2
        Assert.That(f.ExBreakCount, Is.EqualTo(4));         // 2x BXTAP + BXSTR + BXHLD
        Assert.That(f.BreakSlideCount, Is.EqualTo(2));      // 2x BRSI_
        Assert.That(f.TotalBreakCount, Is.EqualTo(12));     // 6 + 4 + 2

        Assert.That(Ma2ChartParser.FindPatternBars(chart, f, "true_break"), Is.EqualTo(new[] { 1, 2, 3 }));
        Assert.That(Ma2ChartParser.FindPatternBars(chart, f, "真绝赞"), Is.EqualTo(new[] { 1, 2, 3 }));
        Assert.That(Ma2ChartParser.FindPatternBars(chart, f, "无保护绝赞"), Is.EqualTo(new[] { 1, 2, 3 }));
        Assert.That(Ma2ChartParser.FindPatternBars(chart, f, "ex_break"), Is.EqualTo(new[] { 4, 5 }));
        Assert.That(Ma2ChartParser.FindPatternBars(chart, f, "保护套绝赞"), Is.EqualTo(new[] { 4, 5 }));
    }

    [Test]
    public void RealCorpus_SpotCheck_TrueBreak_Counts_When_LocalChartsPresent()
    {
        var chartsRoot = Environment.GetEnvironmentVariable("MARISA_TEST_CHARTS_ROOT");
        if (string.IsNullOrWhiteSpace(chartsRoot) || !Directory.Exists(chartsRoot) || !File.Exists(Path.Combine(chartsRoot, "manifest.json")))
        {
            Assert.Ignore("Set MARISA_TEST_CHARTS_ROOT to a local chart corpus to run this spot check.");
        }

        var catalog = new Ma2ChartCatalog(chartsRoot);
        Assert.That(catalog.IsAvailable, Is.True);

        var expected = new (long SongId, int DiffIdx, string Label, int TrueBreak, int TotalBreak)[]
        {
            (11820, 3, "Xaleid◆scopiX MAS", 180, 221),
            (11820, 4, "Xaleid◆scopiX ReM", 196, 222),
            (11713, 3, "QUATTUORUX MAS", 208, 300),
            (11860, 3, "MYTH Re:LEASE MAS", 155, 300),
            (11800, 3, "ピポピポ MAS", 145, 170),
            (11452, 3, "ホシシズク MAS", 3, 64),
            (11692, 4, "INTERNET YAMERO ReM", 79, 200),
            (11461, 2, "#狂った民族２ EXP", 104, 250),
            (11590, 3, "あつすぎの歌 MAS", 159, 242)
        };

        foreach (var (songId, diffIdx, label, expTrue, expTotal) in expected)
        {
            Assert.That(catalog.TryGetFeature(songId, diffIdx, out var f), Is.True, $"Missing feature for {label} ({songId}:{diffIdx})");
            Assert.That(f.TrueBreakCount, Is.EqualTo(expTrue), $"{label} TrueBreakCount");
            Assert.That(f.TotalBreakCount, Is.EqualTo(expTotal), $"{label} TotalBreakCount");
            Assert.That(f.PlainBreakTapCount + f.PlainBreakStarCount + f.PlainBreakHoldCount, Is.EqualTo(f.TrueBreakCount), $"{label} plain sum");
            Assert.That(f.TrueBreakCount + f.ExBreakCount + f.BreakSlideCount, Is.EqualTo(f.TotalBreakCount), $"{label} total sum");
        }
    }

    private static MaiMaiSong MakeSong(long id, string title, string type, string artist, long bpm, string from, double[] constants)
    {
        var obj = new
        {
            id = id.ToString(),
            title,
            type,
            ds = constants,
            level = constants.Select(c => c.ToString("0")).ToArray(),
            charts = constants.Select(_ => new { charter = "Jack", notes = new long[] { 100, 10, 10, 5 } }).ToArray(),
            basic_info = new { title, artist, genre = "舞萌", bpm, release_date = "2020-01-01", from, is_new = false }
        };
        dynamic dyn = JsonConvert.DeserializeObject<ExpandoObject>(JsonConvert.SerializeObject(obj))!;
        return new MaiMaiSong(dyn);
    }

    [Test, Explicit("Requires MARISA_LIVE_CHARTS_DIR, MARISA_LIVE_MAIMAI_RES, and MARISA_LIVE_CONFIG")]
    public async Task LiveSmoke_Real7445Charts_And_Gemini4Neon_SimaiDiscussion()
    {
        var chartsDir = Environment.GetEnvironmentVariable("MARISA_LIVE_CHARTS_DIR");
        var maiRes = Environment.GetEnvironmentVariable("MARISA_LIVE_MAIMAI_RES");
        var cfgPath = Environment.GetEnvironmentVariable("MARISA_LIVE_CONFIG");
        if (string.IsNullOrWhiteSpace(chartsDir) || !Directory.Exists(chartsDir))
            Assert.Ignore("MARISA_LIVE_CHARTS_DIR not set");

        var sw = System.Diagnostics.Stopwatch.StartNew();
        var catalog = new Ma2ChartCatalog(chartsDir);
        Assert.That(catalog.IsAvailable, Is.True);
        var count = catalog.AllFeatures.Count;
        sw.Stop();
        TestContext.Out.WriteLine($"[Real7445] Indexed {count} charts in {sw.ElapsedMilliseconds}ms");
        Assert.That(count, Is.GreaterThan(7000));

        var swReload = System.Diagnostics.Stopwatch.StartNew();
        var cachedCatalog = new Ma2ChartCatalog(chartsDir);
        Assert.That(cachedCatalog.AllFeatures.Count, Is.EqualTo(count));
        swReload.Stop();
        TestContext.Out.WriteLine($"[Real7445] Cache reload: {cachedCatalog.AllFeatures.Count} charts in {swReload.ElapsedMilliseconds}ms");

        var songDb = new SongDb<MaiMaiSong>(
            Path.Combine(maiRes!, "aliases.tsv"),
            Path.Combine(_tempDir, "temp_aliases.tsv"),
            () => JsonConvert.DeserializeObject<ExpandoObject[]>(File.ReadAllText(Path.Combine(maiRes!, "SongInfo.json")))!
                .Select(d => new MaiMaiSong((dynamic)d)).ToList());

        var toolsHost = new MaiMaiChatTools(
            songDb,
            RecommendationDifficultyCatalog.FromJson(File.ReadAllText(Path.Combine(maiRes!, "difficulty_curves.json"))),
            () => new Dictionary<long, IReadOnlyList<MaiMaiSongTitleEntry>>(),
            () => [],
            () => [],
            cachedCatalog);

        // Ground-truth printouts on REAL 7,445 charts
        var larva = toolsHost.GetChartSimai(new JObject { ["query"] = "larva", ["level_index"] = 3, ["pattern"] = "16:1" });
        TestContext.Out.WriteLine("[Real7445 larva 16:1] " + larva["sliceInfo"] + "\n  " +
            string.Join("\n  ", ((JArray)larva["simai"]!).Select(x => x.Value<string>())));

        var pink16 = toolsHost.QueryChartPatterns(new JObject { ["pattern"] = "slide_16_1", ["version"] = "桃", ["min_bpm"] = 140, ["limit"] = 8 });
        TestContext.Out.WriteLine("[Real7445 桃代 >=140BPM 16:1 Top8]:");
        foreach (var it in (JArray)pink16["items"]!)
        {
            TestContext.Out.WriteLine($"  #{it["rank"]} {it["title"]} [{it["diff"]} {it["ds"]}, {it["mainBpm"]}BPM] 16:1={it["slide16_1Count"]}, <=100ms={it["fastSlideUnder100msCount"]}, min={it["minSlideMs"]}ms (bar M{it["sampleBar"]})");
        }

        var fastTop = toolsHost.QueryChartPatterns(new JObject { ["pattern"] = "fast_slide", ["limit"] = 8 });
        TestContext.Out.WriteLine("[Real7445 国服 <=100ms 极速短滑 Top8]:");
        foreach (var it in (JArray)fastTop["items"]!)
        {
            TestContext.Out.WriteLine($"  #{it["rank"]} {it["title"]} [{it["diff"]} {it["ds"]}, {it["mainBpm"]}BPM, {it["version"]}] <=100ms={it["fastSlideUnder100msCount"]}, 16:1={it["slide16_1Count"]}, min={it["minSlideMs"]}ms");
        }

        var offbeatSpins = toolsHost.QueryChartPatterns(new JObject { ["pattern"] = "offbeat_accel_spin", ["limit"] = 15 });
        TestContext.Out.WriteLine($"[Real7445 国服 非正拍/非整圈加速圈 Top15 (total={offbeatSpins["totalMatchedCharts"]})]:");
        foreach (var it in (JArray)offbeatSpins["items"]!)
        {
            TestContext.Out.WriteLine($"  #{it["rank"]} {it["title"]} [{it["type"]} {it["diff"]} {it["ds"]}, {it["mainBpm"]}BPM] strictOffbeat={it["hasStrictOffbeatAccel"]} | {it["patternDetail"]}");
        }

        var trillTop = toolsHost.QueryChartPatterns(new JObject { ["pattern"] = "fast_trill", ["limit"] = 5 });
        TestContext.Out.WriteLine("[Real7445 国服 高速长交互 Top5]:");
        foreach (var it in (JArray)trillTop["items"]!)
        {
            TestContext.Out.WriteLine($"  #{it["rank"]} {it["title"]} [{it["diff"]} {it["ds"]}] | {it["patternDetail"]}");
        }

        var jackTop = toolsHost.QueryChartPatterns(new JObject { ["pattern"] = "jack", ["limit"] = 5 });
        TestContext.Out.WriteLine("[Real7445 国服 高速纵连 Top5]:");
        foreach (var it in (JArray)jackTop["items"]!)
        {
            TestContext.Out.WriteLine($"  #{it["rank"]} {it["title"]} [{it["diff"]} {it["ds"]}] | {it["patternDetail"]}");
        }

        if (string.IsNullOrWhiteSpace(cfgPath) || !File.Exists(cfgPath)) return;

        var cfgRaw = File.ReadAllText(cfgPath);
        var keyMatch = Regex.Match(cfgRaw, @"(?msi)openai:\s*\r?\n(?:[ \t]+[^\r\n]+\r?\n)*?[ \t]+(?:api_?key|token):\s*['""]?([^\s'""#]+)");
        var epMatch = Regex.Match(cfgRaw, @"(?msi)openai:\s*\r?\n(?:[ \t]+[^\r\n]+\r?\n)*?[ \t]+(?:endpoint|base_?url):\s*['""]?([^\s'""#]+)");
        var apiKey = keyMatch.Groups[1].Value;
        var endpoint = epMatch.Success ? epMatch.Groups[1].Value : "https://generativelanguage.googleapis.com/v1beta";
        var sseUrl = OpenAiClient.BuildGeminiStreamGenerateContentUrl(endpoint, "gemini-4-neon");
        var tools = toolsHost.BuildTools();

        using var handler = new SocketsHttpHandler
        {
            ConnectCallback = async (ctx, ct) =>
            {
                var addrs = OpenAiClient.OrderAddressesIpv4First(await System.Net.Dns.GetHostAddressesAsync(ctx.DnsEndPoint.Host, ct));
                var sock = new System.Net.Sockets.Socket(addrs[0].AddressFamily, System.Net.Sockets.SocketType.Stream, System.Net.Sockets.ProtocolType.Tcp) { NoDelay = true };
                await sock.ConnectAsync(addrs[0], ctx.DnsEndPoint.Port, ct);
                return new System.Net.Sockets.NetworkStream(sock, ownsSocket: true);
            }
        };
        using var http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(50) };

        const string sysPrompt =
            "使用纯文本回复，不要使用 Markdown 格式。你正在 QQ 群中回复消息，常规回答简短直接，控制在 1 到 3 句话内；" +
            "涉及舞萌DX具体曲目、谱面配置、星星时值、防蹭、变速或全库找特定配置谱面时，务必直接调用本地舞萌曲库及谱面工具查证后再作答，切勿凭记忆编造；" +
            "讨论谱面具体位置时请用歌曲时间点（如约1:03处、1:28附近）或段落位置（前段/中段/后半段/尾杀）向玩家说明，不要直接报内部小节号（如M63、M104），除非玩家主动询问小节号。";

        foreach (var q in new[]
        {
            "larva等号闪电里等号头和闪电头的间隔16:4，等号似乎是16:1，这个说法对吗",
            "找一下桃代高BPM（140以上）里用了最多16:1短滑星星的3首歌，说明各自有多少个",
            "SD初音未来的消失最难段：从2号键开始转圈（加速圈）然后接78交互接两下绝赞的具体结构、加速点位和节奏",
            "舞萌里还有没有其他的像SD初音未来的消失一样的非正拍加速圈？多找几个"
        })
        {
            var qSw = System.Diagnostics.Stopwatch.StartNew();
            var toolTrace = new List<string>();
            var tracedTools = tools.Select(t => new GeminiFunctionTool(
                t.Name,
                t.Description,
                t.ParametersSchema,
                async (args, ct) =>
                {
                    toolTrace.Add($"{t.Name}({args.ToString(Formatting.None)})");
                    return await t.Handler(args, ct);
                },
                t.IsTerminal)).ToList();
            var initReq = OpenAiClient.BuildGeminiRequest(sysPrompt, [new ChatTurn("user", q)], ThinkingMode.Low, enableWebSearch: true, tracedTools);
            var (reply, usage, rounds) = await OpenAiClient.ExecuteGeminiToolLoopAsync(
                initReq,
                tracedTools,
                async (reqObj, ct) =>
                {
                    using var msg = new HttpRequestMessage(HttpMethod.Post, sseUrl);
                    msg.Headers.Add("x-goog-api-key", apiKey);
                    msg.Content = new StringContent(reqObj.ToString(Formatting.None), Encoding.UTF8, "application/json");
                    using var resp = await http.SendAsync(msg, HttpCompletionOption.ResponseHeadersRead, ct);
                    resp.EnsureSuccessStatusCode();
                    await using var st = await resp.Content.ReadAsStreamAsync(ct);
                    return await OpenAiClient.ReadGeminiSseTurnAsync(st, ct);
                });
            qSw.Stop();
            TestContext.Out.WriteLine($"[LIVE] Q: {q}\n  rounds={rounds}, elapsed={qSw.Elapsed.TotalSeconds:F2}s, totalTokens={usage.TotalTokens}\n  tools={string.Join(" -> ", toolTrace)}\n  A: {reply}");
            Assert.That(rounds, Is.GreaterThanOrEqualTo(1));
            Assert.That(reply, Is.Not.Empty);
            if (q.Contains("从2号键开始转圈"))
            {
                Assert.That(reply, Does.Not.Contain("掉线"));
                Assert.That(reply, Does.Not.Contain("M63").And.Not.Contain("M64"));
                Assert.That(reply, Does.Contain("1:03").Or.Contain("1:04").Or.Contain("1分03").Or.Contain("1分04"));
                Assert.That(reply, Does.Contain("24"));
                Assert.That(reply, Does.Contain("12"));
                Assert.That(reply, Does.Contain("7b").Or.Contain("7号"));
            }
            if (q.Contains("非正拍加速圈"))
            {
                Assert.That(reply, Does.Not.Contain("M71").And.Not.Contain("M73"));
                Assert.That(reply, Does.Contain("FUJIN Rumble").Or.Contain("Oshama").Or.Contain("Ragnarok").Or.Contain("QZKago"));
            }
        }
    }
}
