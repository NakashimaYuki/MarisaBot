using System;
using System.Collections.Generic;
using System.Dynamic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Marisa.Plugin.MaiMaiDx;
using Marisa.Plugin.Shared.MaiMaiDx;
using Marisa.Plugin.Shared.Util;
using Marisa.Plugin.Shared.Util.SongDb;
using Microsoft.Extensions.DependencyInjection;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using NUnit.Framework;

namespace Marisa.Plugin.Test;

public class MaiMaiChatToolsTest
{
    private string _tempDir = "";

    [SetUp]
    public void SetUp()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"marisa-chat-tools-test-{Guid.NewGuid():N}");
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

    private SongDb<MaiMaiSong> CreateFixtureSongDb()
    {
        var aliasPath = Path.Combine(_tempDir, "aliases.tsv");
        var tempAliasPath = Path.Combine(_tempDir, "temp_aliases.tsv");
        File.WriteAllText(aliasPath, string.Join('\n', new[]
        {
            "PANDORA PARADOXXX\t潘多拉\t白潘\t潘",
            "Xaleid◆scopiX\t万花筒\t大万花筒",
            "系ぎて\t系\t系红",
            "FREEDOM DiVE (tpz Overcute Remix)\t大象\t紫大象"
        }));

        List<MaiMaiSong> LoadSongs() =>
        [
            MakeSong(834, "PANDORA PARADOXXX", "SD", "削除", "舞萌", 150, "maimai FiNALE", false,
                ["7+", "11+", "13+", "14+", "15"], [7.5, 11.5, 13.9, 14.9, 15.0],
                ["-", "-", "某S氏", "某S氏", "maimai TEAM"],
                [[100, 10, 10, 5], [300, 30, 30, 10], [600, 50, 100, 30], [850, 60, 150, 50], [1091, 90, 278, 100]]),
            MakeSong(11820, "Xaleid◆scopiX", "DX", "xi", "舞萌", 215, "maimai でらっくす PRiSM PLUS", true,
                ["7", "10+", "13+", "14+"], [7.0, 10.7, 13.8, 14.9],
                ["-", "-", "小鳥遊さん", "小鳥遊さん"],
                [[120, 10, 10, 5, 4], [250, 20, 20, 10, 8], [500, 40, 80, 30, 20], [920, 75, 180, 90, 45]]),
            MakeSong(11663, "系ぎて", "DX", "rintaro soma", "舞萌", 180, "maimai でらっくす BUDDiES", false,
                ["7", "11", "14+", "14+", "15"], [7.0, 11.0, 14.6, 14.9, 15.0],
                ["-", "-", "某S氏", "某S氏", "maimai TEAM"],
                [[100, 10, 10, 5, 4], [200, 20, 20, 10, 8], [600, 40, 90, 20, 30], [800, 50, 120, 40, 40], [1000, 80, 200, 50, 60]]),
            MakeSong(11234, "FREEDOM DiVE (tpz Overcute Remix)", "DX", "xi", "其他游戏", 222, "maimai でらっくす PRiSM PLUS", true,
                ["6", "10", "13", "14+"], [6.0, 10.0, 13.2, 14.7],
                ["-", "-", "サファ太", "サファ太"],
                [[100, 10, 10, 5, 4], [200, 20, 20, 10, 8], [450, 30, 60, 20, 15], [880, 60, 140, 30, 35]]),
            // Revival song in PRiSM PLUS version bucket to verify plate exclusion
            MakeSong(853, "前前前世", "SD", "RADWIMPS", "流行&动漫", 190, "maimai でらっくす PRiSM PLUS", false,
                ["4", "7", "10", "12+"], [4.0, 7.0, 10.0, 12.6],
                ["-", "-", "はっぴー", "はっぴー"],
                [[80, 5, 5, 2], [150, 10, 10, 4], [300, 20, 30, 10], [450, 30, 50, 15]]),
            // Utage chart with huge break count (excluded unless include_utage=true)
            MakeSong(100834, "[宴]PANDORA", "SD", "削除", "宴会場", 150, "maimai FiNALE", false,
                ["15?"], [0.0],
                ["宴"],
                [[500, 50, 100, 500]])
        ];

        return new SongDb<MaiMaiSong>(aliasPath, tempAliasPath, LoadSongs);
    }

    private static MaiMaiSong MakeSong(
        long id, string title, string type, string artist, string genre, long bpm, string from, bool isNew,
        string[] levels, double[] constants, string[] charters, long[][] notes)
    {
        var obj = new
        {
            id = id.ToString(),
            title,
            type,
            ds = constants,
            level = levels,
            charts = charters.Select((c, idx) => new { charter = c, notes = notes[idx] }).ToArray(),
            basic_info = new
            {
                title,
                artist,
                genre,
                bpm,
                release_date = "2026-06-11",
                from,
                is_new = isNew
            }
        };
        dynamic dyn = JsonConvert.DeserializeObject<ExpandoObject>(JsonConvert.SerializeObject(obj))!;
        return new MaiMaiSong(dyn);
    }

    private static RecommendationDifficultyCatalog CreateFixtureDifficultyCatalog()
    {
        var json = """
        {
          "834": {
            "charts": [
              { "li": 3, "ds": 14.9, "kind": "fitted_ds", "pooled": -0.139, "band_pct": 38.2, "n": 38387,
                "score_rank": { "rank": 10, "of": 10 }, "badge": { "rank": 5, "of": 10, "ap_rate_pct": 19.1 } },
              { "li": 4, "ds": 15.0, "kind": "fitted_ds", "pooled": 0.052, "band_pct": 93.4, "n": 61409,
                "score_rank": { "rank": 2, "of": 2 }, "badge": { "rank": 2, "of": 2, "ap_rate_pct": 32.3 } }
            ]
          },
          "11820": {
            "charts": [
              { "li": 3, "ds": 14.9, "kind": "fitted_ds", "pooled": 0.210, "band_pct": 95.0, "n": 25000,
                "score_rank": { "rank": 1, "of": 10 }, "badge": { "rank": 1, "of": 10, "ap_rate_pct": 8.4 } }
            ]
          },
          "11234": {
            "charts": [
              { "li": 2, "ds": 13.2, "kind": "band_pct", "pooled": null, "band_pct": 22.5, "n": 18000,
                "score_rank": { "rank": 12, "of": 40 }, "badge": { "rank": 35, "of": 40, "ap_rate_pct": 52.0 } },
              { "li": 3, "ds": 14.7, "kind": "fitted_ds", "pooled": -0.320, "band_pct": 14.0, "n": 31000,
                "score_rank": { "rank": 18, "of": 20 }, "badge": { "rank": 19, "of": 20, "ap_rate_pct": 44.5 } }
            ]
          }
        }
        """;
        return RecommendationDifficultyCatalog.FromJson(json);
    }

    private MaiMaiChatTools CreateFixtureTools()
    {
        var db = CreateFixtureSongDb();
        var diff = CreateFixtureDifficultyCatalog();
        var titles = new Dictionary<long, IReadOnlyList<MaiMaiSongTitleEntry>>
        {
            [834] =
            [
                new MaiMaiSongTitleEntry(1001, "PANDORA BOXXX", "Rainbow", "MASTER 或 Re:MASTER 达成 ALL PERFECT", 4)
            ]
        };
        var dans = new List<MaiMaiDanCourseEntry>
        {
            new("1.55", 2, "真十段", 20, 100, 10, [0, 1, 2, 5],
            [
                new(834, "PANDORA PARADOXXX", 3, "14+", 14.9, "某S氏", "削除", 150, true),
                new(11820, "Xaleid◆scopiX", 3, "14+", 14.9, "小鳥遊さん", "xi", 215, true)
            ])
        };
        var circleSongs = new List<CircleCatalogSong>
        {
            new()
            {
                Id = 11999,
                Title = "CiRCLE Future Anthem",
                Artist = "SEGA",
                Type = "DX",
                Version = "CiRCLE",
                Charts = [new CircleCatalogChart { LevelIndex = 3, Level = "14+", Constant = 14.8 }]
            }
        };

        return new MaiMaiChatTools(db, diff, () => titles, () => dans, () => circleSongs);
    }

    // ─── Protocol Layer Tests (OpenAiClient Gemini Function Calling) ───

    [Test]
    public void BuildGeminiRequest_Should_Enable_ServerSideToolInvocations_When_Mixing_Search_And_Functions()
    {
        var tool = new GeminiFunctionTool(
            "search_maimai_songs",
            "search songs",
            JObject.Parse("""{"type":"OBJECT","properties":{"query":{"type":"STRING"}}}"""),
            (_, _) => Task.FromResult(new JObject()));

        var mixed = OpenAiClient.BuildGeminiRequest("sys", [new ChatTurn("user", "hi")], ThinkingMode.Low, enableWebSearch: true, [tool]);
        var toolsArr = (JArray)mixed["tools"]!;
        Assert.That(toolsArr.Count, Is.EqualTo(2));
        Assert.That(toolsArr[0]["functionDeclarations"]?[0]?["name"]?.Value<string>(), Is.EqualTo("search_maimai_songs"));
        Assert.That(toolsArr[1]["google_search"], Is.Not.Null);
        Assert.That(mixed["toolConfig"]?["includeServerSideToolInvocations"]?.Value<bool>(), Is.True);

        var fnOnly = OpenAiClient.BuildGeminiRequest("sys", [new ChatTurn("user", "hi")], ThinkingMode.Low, enableWebSearch: false, [tool]);
        Assert.That(((JArray)fnOnly["tools"]!).Count, Is.EqualTo(1));
        Assert.That(fnOnly["toolConfig"], Is.Null);
    }

    [Test]
    public async Task ReadGeminiSseTurnAsync_Should_Parse_FunctionCall_And_Preserve_ThoughtSignature()
    {
        var sse = """
        data: {"candidates":[{"content":{"role":"model","parts":[{"thought":true,"text":"plan"},{"functionCall":{"id":"call_42","name":"search_maimai_songs","args":{"query":"白潘"}},"thoughtSignature":"sig_abc"}]}}],"usageMetadata":{"promptTokenCount":50,"candidatesTokenCount":12,"totalTokenCount":80,"thoughtsTokenCount":18}}

        """;

        await using var stream = new MemoryStream(Encoding.UTF8.GetBytes(sse));
        var turn = await OpenAiClient.ReadGeminiSseTurnAsync(stream);

        Assert.That(turn.FunctionCalls.Count, Is.EqualTo(1));
        Assert.That(turn.FunctionCalls[0].Id, Is.EqualTo("call_42"));
        Assert.That(turn.FunctionCalls[0].Name, Is.EqualTo("search_maimai_songs"));
        Assert.That(turn.FunctionCalls[0].Args["query"]?.Value<string>(), Is.EqualTo("白潘"));
        Assert.That(turn.ModelContent?["parts"]?[1]?["thoughtSignature"]?.Value<string>(), Is.EqualTo("sig_abc"));
        Assert.That(turn.OutputText, Is.Empty);
    }

    [Test]
    public async Task ReadGeminiSseTurnAsync_Should_Ignore_ServerSide_ToolCall_And_Return_Text()
    {
        var sse = """
        data: {"candidates":[{"content":{"role":"model","parts":[{"thoughtSignature":"sig1","toolCall":{"toolType":"GOOGLE_SEARCH_WEB","args":{"queries":["maimai"]}}}]}}]}

        data: {"candidates":[{"content":{"role":"model","parts":[{"thoughtSignature":"sig2","toolResponse":{"result":"ok"}},{"text":"今天舞萌更新了。"}]},"finishReason":"STOP"}]}

        """;

        await using var stream = new MemoryStream(Encoding.UTF8.GetBytes(sse));
        var turn = await OpenAiClient.ReadGeminiSseTurnAsync(stream);

        Assert.That(turn.FunctionCalls, Is.Empty);
        Assert.That(turn.OutputText, Is.EqualTo("今天舞萌更新了。"));
    }

    [Test]
    public async Task ExecuteGeminiToolLoopAsync_Should_Run_MultiRound_Echo_ThoughtSig_And_Sum_Usage()
    {
        var tool = new GeminiFunctionTool(
            "search_maimai_songs",
            "search",
            JObject.Parse("""{"type":"OBJECT"}"""),
            (args, _) => Task.FromResult(new JObject { ["hit"] = args["query"]?.Value<string>(), ["ds"] = 15.0 }));

        var initialReq = OpenAiClient.BuildGeminiRequest("sys", [new ChatTurn("user", "白潘定数多少")], ThinkingMode.Low, true, [tool]);
        var capturedRequests = new List<JObject>();

        var (output, usage, rounds) = await OpenAiClient.ExecuteGeminiToolLoopAsync(
            initialReq,
            [tool],
            (req, _) =>
            {
                capturedRequests.Add((JObject)req.DeepClone());
                if (capturedRequests.Count == 1)
                {
                    var modelContent = JObject.Parse("""
                    {"role":"model","parts":[{"functionCall":{"id":"call_1","name":"search_maimai_songs","args":{"query":"白潘"}},"thoughtSignature":"sig_xyz"}]}
                    """);
                    return Task.FromResult(new GeminiSseTurnResult(
                        "",
                        [new GeminiFunctionCall("call_1", "search_maimai_songs", new JObject { ["query"] = "白潘" })],
                        modelContent,
                        JObject.Parse("""{"promptTokenCount":100,"candidatesTokenCount":10,"totalTokenCount":130,"thoughtsTokenCount":20}"""),
                        "STOP"));
                }

                return Task.FromResult(new GeminiSseTurnResult(
                    "白潘定数是 15.0。",
                    [],
                    null,
                    JObject.Parse("""{"promptTokenCount":160,"candidatesTokenCount":15,"totalTokenCount":185,"thoughtsTokenCount":10}"""),
                    "STOP"));
            });

        Assert.That(output, Is.EqualTo("白潘定数是 15.0。"));
        Assert.That(rounds, Is.EqualTo(1));
        Assert.That(usage.HasUsage, Is.True);
        Assert.That(usage.PromptTokens, Is.EqualTo(260));
        Assert.That(usage.CandidatesTokens, Is.EqualTo(25));
        Assert.That(usage.TotalTokens, Is.EqualTo(315));
        Assert.That(usage.ThoughtsTokens, Is.EqualTo(30));

        var secondContents = (JArray)capturedRequests[1]["contents"]!;
        Assert.That(secondContents.Count, Is.EqualTo(3));
        Assert.That(secondContents[1]["parts"]?[0]?["thoughtSignature"]?.Value<string>(), Is.EqualTo("sig_xyz"));
        Assert.That(secondContents[2]["parts"]?[0]?["functionResponse"]?["id"]?.Value<string>(), Is.EqualTo("call_1"));
        Assert.That(secondContents[2]["parts"]?[0]?["functionResponse"]?["response"]?["result"]?["ds"]?.Value<double>(), Is.EqualTo(15.0));
    }

    [Test]
    public async Task ExecuteGeminiToolLoopAsync_Should_Recover_From_Unknown_Tool_And_Enforce_MaxRounds()
    {
        var failingTool = new GeminiFunctionTool(
            "boom",
            "throws",
            JObject.Parse("""{"type":"OBJECT"}"""),
            (_, _) => throw new InvalidOperationException("db glitch"));

        var initialReq = OpenAiClient.BuildGeminiRequest("sys", [new ChatTurn("user", "test")], ThinkingMode.Low, true, [failingTool]);
        var seenReqs = new List<JObject>();

        var (output, _, rounds) = await OpenAiClient.ExecuteGeminiToolLoopAsync(
            initialReq,
            [failingTool],
            (req, _) =>
            {
                seenReqs.Add((JObject)req.DeepClone());
                if (seenReqs.Count == 1)
                {
                    return Task.FromResult(new GeminiSseTurnResult(
                        "",
                        [
                            new GeminiFunctionCall("c1", "boom", new JObject()),
                            new GeminiFunctionCall("c2", "no_such_tool", new JObject())
                        ],
                        null,
                        null,
                        "STOP"));
                }

                return Task.FromResult(new GeminiSseTurnResult("兜底回复", [], null, null, "STOP"));
            },
            maxToolRounds: 1);

        Assert.That(output, Is.EqualTo("兜底回复"));
        Assert.That(rounds, Is.EqualTo(1));

        var req2 = seenReqs[1];
        // After reaching maxToolRounds=1, functionDeclarations and toolConfig are stripped, while google_search remains
        var tools2 = (JArray)req2["tools"]!;
        Assert.That(tools2.Count, Is.EqualTo(1));
        Assert.That(tools2[0]["google_search"], Is.Not.Null);
        Assert.That(req2["toolConfig"], Is.Null);

        var frParts = (JArray)req2["contents"]![2]!["parts"]!;
        Assert.That(frParts[0]["functionResponse"]?["response"]?["result"]?["error"]?.Value<string>(), Does.Contain("db glitch"));
        Assert.That(frParts[1]["functionResponse"]?["response"]?["result"]?["error"]?.Value<string>(), Does.Contain("Unknown tool"));
        Assert.That(frParts[1]["functionResponse"]?["response"]?["result"]?["_roundLimitNotice"]?.Value<string>(), Does.Contain("工具掉线"));
    }

    // ─── Knowledge Tool Layer Tests (MaiMaiChatTools) ───

    [Test]
    public void SearchSongs_Should_Resolve_Aliases_Charter_Version_And_Circle_Fallback()
    {
        var tools = CreateFixtureTools();

        // Exact community alias
        var byAlias = tools.SearchSongs(new JObject { ["query"] = "白潘" });
        Assert.That(byAlias["songs"]?[0]?["id"]?.Value<long>(), Is.EqualTo(834));

        // Difficulty prefix stripped ("红系")
        var byPrefix = tools.SearchSongs(new JObject { ["query"] = "红系" });
        Assert.That(byPrefix["songs"]?[0]?["id"]?.Value<long>(), Is.EqualTo(11663));
        Assert.That(byPrefix["inferredDifficulty"]?.Value<string>(), Is.EqualTo("Expert(红)"));

        // Version alias ("dx2026" / "彩") + is_new
        var byVersion = tools.SearchSongs(new JObject { ["version"] = "dx2026", ["is_new"] = true, ["min_ds"] = 14.7 });
        var ids = ((JArray)byVersion["songs"]!).Select(x => x["id"]!.Value<long>()).ToArray();
        Assert.That(ids, Is.EqualTo(new[] { 11820L, 11234L }));

        // Charter filter
        var byCharter = tools.SearchSongs(new JObject { ["charter"] = "某S氏", ["min_ds"] = 14.5 });
        Assert.That(byCharter["totalMatched"]?.Value<int>(), Is.EqualTo(2));

        // JPN CiRCLE fallback when CN DB has 0 matches
        var circle = tools.SearchSongs(new JObject { ["query"] = "CiRCLE Future" });
        Assert.That(circle["totalMatched"]?.Value<int>(), Is.EqualTo(0));
        Assert.That(circle["jpnCircleCatalogMatches"]?[0]?["id"]?.Value<long>(), Is.EqualTo(11999));
        Assert.That(circle["jpnCircleCatalogMatches"]?[0]?["inCnDb"]?.Value<bool>(), Is.False);
    }

    [Test]
    public void SearchSongs_Should_Rank_By_Break_TotalNotes_BreakRatio_Bpm_And_Respect_IncludeUtage()
    {
        var tools = CreateFixtureTools();

        // Standard charts only (default include_utage=false): Pandora Re:Master (100 breaks) beats 系ぎて (60) and Xaleid (45)
        var topBreaks = tools.SearchSongs(new JObject { ["sort_by"] = "break_desc", ["limit"] = 3 });
        Assert.That(((JArray)topBreaks["songs"]!).Select(x => x["id"]!.Value<long>()).ToArray(),
            Is.EqualTo(new[] { 834L, 11663L, 11820L }));
        Assert.That(topBreaks["songs"]?[0]?["charts"]?[0]?["notes"]?["break"]?.Value<long>(), Is.EqualTo(100));
        Assert.That(topBreaks["songs"]?[0]?["charts"]?[0]?["notes"]?["breakRatioPct"]?.Value<double>(), Is.GreaterThan(6.0));

        // Including Utage: [宴]PANDORA (500 breaks) takes #1
        var topBreaksUtage = tools.SearchSongs(new JObject { ["sort_by"] = "break_desc", ["include_utage"] = true, ["limit"] = 2 });
        Assert.That(topBreaksUtage["songs"]?[0]?["id"]?.Value<long>(), Is.EqualTo(100834L));
        Assert.That(topBreaksUtage["songs"]?[0]?["isUtage"]?.Value<bool>(), Is.True);
        Assert.That(topBreaksUtage["songs"]?[0]?["charts"]?[0]?["notes"]?["break"]?.Value<long>(), Is.EqualTo(500));

        // Total notes descending: Pandora Re:Master (1559) > 系ぎて Re:Master (1390)
        var topTotal = tools.SearchSongs(new JObject { ["sort_by"] = "total_notes_desc", ["limit"] = 2 });
        Assert.That(topTotal["songs"]?[0]?["id"]?.Value<long>(), Is.EqualTo(834L));
        Assert.That(topTotal["songs"]?[0]?["charts"]?[0]?["notes"]?["total"]?.Value<long>(), Is.EqualTo(1559));

        // Break ascending: 前前前世 Basic (2 breaks)
        var minBreak = tools.SearchSongs(new JObject { ["sort_by"] = "break_asc", ["limit"] = 1 });
        Assert.That(minBreak["songs"]?[0]?["id"]?.Value<long>(), Is.EqualTo(853L));
        Assert.That(minBreak["songs"]?[0]?["charts"]?[0]?["notes"]?["break"]?.Value<long>(), Is.EqualTo(2));

        // BPM ascending: Pandora (150) < 系ぎて (180)
        var minBpm = tools.SearchSongs(new JObject { ["sort_by"] = "bpm_asc", ["limit"] = 2 });
        Assert.That(minBpm["songs"]?[0]?["id"]?.Value<long>(), Is.EqualTo(834L));
    }

    [Test]
    public void GetSongDetail_Should_Omit_Stats_And_BreakBreakdown_ByDefault_And_Surface_ChartProfile_And_DanCourses()
    {
        var tools = CreateFixtureTools();

        // 1. Default call (include_stats=false, include_break_detail=false): clean notes + chartProfile + danCourses, ZERO 4-metric / break hype
        var detail = tools.GetSongDetail(new JObject { ["query"] = "白潘" });

        Assert.That(detail["found"]?.Value<bool>(), Is.True);
        Assert.That(detail["id"]?.Value<long>(), Is.EqualTo(834));
        Assert.That(detail["versionPlates"]?.Select(x => x.Value<string>()), Does.Contain("辉"));
        Assert.That(detail["aliases"]?.Select(x => x.Value<string>()), Does.Contain("潘多拉"));
        Assert.That(detail["danCourses"]?.Select(x => x.Value<string>()), Does.Contain("1.55 真十段 (Master(紫))"));

        var master = detail["charts"]?[3]!;
        Assert.That(master["danCourses"]?.Select(x => x.Value<string>()), Does.Contain("1.55 真十段"));
        Assert.That(master["chartProfile"]?["danCourses"]?.Select(x => x.Value<string>()), Does.Contain("1.55 真十段"));

        var remaster = detail["charts"]?[4]!;
        Assert.That(remaster["ds"]?.Value<double>(), Is.EqualTo(15.0));
        Assert.That(remaster["notes"]?["break"]?.Value<long>(), Is.EqualTo(100));
        Assert.That(remaster["notes"]?["total"]?.Value<long>(), Is.EqualTo(1559));
        Assert.That(remaster["notes"]?["maxDxScore"]?.Value<long>(), Is.EqualTo(4677));
        Assert.That(remaster["notes"]?["breakRatioPct"], Is.Null);
        Assert.That(remaster["notes"]?["trueBreak"], Is.Null);
        Assert.That(remaster["notes"]?["exBreak"], Is.Null);
        Assert.That(remaster["notes"]?["breakSlide"], Is.Null);
        Assert.That(remaster["notes"]?["trueBreakRatioPct"], Is.Null);
        Assert.That(remaster["fitting"], Is.Null);
        Assert.That(remaster["chartProfile"], Is.Not.Null);
        Assert.That(remaster["chartProfile"]?["tempo"]?.Value<string>(), Does.Contain("150 BPM"));

        Assert.That(detail["unlockableTitles"]?[0]?["name"]?.Value<string>(), Is.EqualTo("PANDORA BOXXX"));

        // 2. Explicit include_stats=true returns fitting from static difficulty_curves
        var withStats = tools.GetSongDetail(new JObject { ["query"] = "白潘", ["include_stats"] = true });
        var remasterStats = withStats["charts"]?[4]!;
        Assert.That(remasterStats["fitting"]?["source"]?.Value<string>(), Is.EqualTo(DivingFishChartStatsCatalog.StaticDifficultySource));
        Assert.That(remasterStats["fitting"]?["fittedDs"]?.Value<double>(), Is.EqualTo(15.052).Within(0.001));
        Assert.That(remasterStats["fitting"]?["ssspToApRatePct"]?.Value<double>(), Is.EqualTo(32.3).Within(0.05));
        Assert.That(remasterStats["notes"]?["trueBreak"], Is.Null);
    }

    [Test]
    public void GetSongDetail_Should_Handle_Chuten_And_Sunaneko_DefaultProfile_DanCourses_And_DivingFishFallback()
    {
        var chartsRoot = Path.Combine(_tempDir, "profile-charts");
        Directory.CreateDirectory(Path.Combine(chartsRoot, "charts", "11590"));

        // Synthetic high-density ending-kill .ma2 chart for 宙天 Master (BPM 125, dense 16ths + spins + ending surge)
        var sb = new StringBuilder();
        sb.AppendLine("VERSION\t0.00.00\t1.04.00");
        sb.AppendLine("BPM_DEF\t125.000\t125.000\t125.000\t125.000");
        sb.AppendLine("RESOLUTION\t384");
        sb.AppendLine("BPM\t0\t0\t125.000");
        for (var bar = 1; bar <= 32; bar++)
        {
            var step = bar >= 26 ? 24 : 96; // Ending surge!
            var idx = 0;
            for (var tick = 0; tick < 384; tick += step)
            {
                var btn = idx % 8;
                var op = (bar >= 28 && tick % 96 == 0) ? "BRTAP" : "NMTAP";
                sb.AppendLine($"{op}\t{bar}\t{tick}\t{btn}");
                idx++;
            }
        }
        sb.AppendLine("BXTAP\t29\t0\t0");
        sb.AppendLine("NMSTR\t30\t0\t0");
        sb.AppendLine("BRSI_\t30\t0\t0\t96\t48\t4");

        File.WriteAllText(Path.Combine(chartsRoot, "charts", "11590", "11590_03.ma2"), sb.ToString());
        File.WriteAllText(Path.Combine(chartsRoot, "manifest.json"), """
        [
          {
            "id": 11590, "title": "宙天", "artist": "t+pazolite vs かめりあ", "bpm": 125, "addVersion": "BUDDiES", "isUtage": false,
            "charts": [{ "diffIdx": 3, "file": "charts/11590/11590_03.ma2", "format": "ma2", "level": 14, "levelDecimal": 9, "notesDesigner": "Luxizhel", "isEnable": true }]
          }
        ]
        """);

        var catalog = new Ma2ChartCatalog(chartsRoot);
        var aliasPath = Path.Combine(_tempDir, "profile_aliases.tsv");
        File.WriteAllText(aliasPath, "宙天\t大宙天\nスナネコのうた\t沙猫\n");

        var songDb = new SongDb<MaiMaiSong>(aliasPath, Path.Combine(_tempDir, "profile_tmp.tsv"), () =>
        [
            MakeSong(11590, "宙天", "DX", "t+pazolite vs かめりあ", "舞萌", 125, "maimai でらっくす BUDDiES", false,
                ["7", "11", "13+", "14+"], [7.0, 11.0, 13.7, 14.9],
                ["-", "-", "Luxizhel", "Luxizhel"],
                [[100, 10, 10, 5, 4], [250, 20, 20, 10, 8], [550, 40, 70, 30, 20], [725, 55, 89, 82, 107]]),
            // Newer PRiSM PLUS song NOT in static difficulty_curves.json and NOT in .ma2 catalog
            MakeSong(11888, "スナネコのうた", "DX", "Test Artist", "流行&动漫", 92, "maimai でらっくす PRiSM PLUS", true,
                ["4", "7", "10+", "13+"], [4.0, 7.0, 10.5, 13.7],
                ["-", "-", "CharterA", "CharterB"],
                [[60, 5, 5, 10, 2], [120, 10, 15, 25, 4], [240, 20, 30, 60, 8], [340, 42, 58, 118, 8]])
        ]);

        var staticDiff = RecommendationDifficultyCatalog.FromJson("""
        {
          "11590": {
            "charts": [
              { "li": 3, "ds": 14.9, "kind": "fitted_ds", "pooled": 0.545, "band_pct": 82.9, "n": 16358,
                "score_rank": { "rank": 1, "of": 10 }, "badge": { "rank": 1, "of": 10, "ap_rate_pct": 9.6 } }
            ]
          }
        }
        """);

        var divingFish = DivingFishChartStatsCatalog.FromJson("""
        {
          "charts": {
            "11888": [
              null,
              null,
              { "fit_diff": 10.42, "cnt": 1200, "avg": 99.12 },
              { "fit_diff": 13.94, "cnt": 3456, "avg": 98.45 }
            ]
          }
        }
        """);

        var dans = new List<MaiMaiDanCourseEntry>
        {
            new("1.55", 2, "真皆伝", 22, 100, 10, [0, 1, 2, 5],
                [new(11590, "宙天", 3, "14+", 14.9, "Luxizhel", "t+pazolite vs かめりあ", 125, true)]),
            new("1.60", 2, "真皆伝", 22, 100, 10, [0, 1, 2, 5],
                [new(11590, "宙天", 3, "14+", 14.9, "Luxizhel", "t+pazolite vs かめりあ", 125, true)])
        };

        var tools = new MaiMaiChatTools(
            songDb,
            staticDiff,
            () => new Dictionary<long, IReadOnlyList<MaiMaiSongTitleEntry>>(),
            () => dans,
            () => [],
            catalog,
            divingFishStatsCatalog: divingFish);

        static void AssertNoFourMetricLeak(JObject detailJson)
        {
            var raw = detailJson.ToString(Formatting.None);
            Assert.Multiple(() =>
            {
                Assert.That(raw, Does.Not.Contain("\"fitting\""));
                Assert.That(raw, Does.Not.Contain("\"fittedDs\""));
                Assert.That(raw, Does.Not.Contain("\"deltaDs\""));
                Assert.That(raw, Does.Not.Contain("\"scoreRankInDs\""));
                Assert.That(raw, Does.Not.Contain("\"ssspToApRatePct\""));
                Assert.That(raw, Does.Not.Contain("\"apDifficultyRankInDs\""));
                Assert.That(raw, Does.Not.Contain("\"trueBreak\""));
                Assert.That(raw, Does.Not.Contain("\"exBreak\""));
                Assert.That(raw, Does.Not.Contain("\"breakSlide\""));
                Assert.That(raw, Does.Not.Contain("\"trueBreakRatioPct\""));
                Assert.That(raw, Does.Not.Contain("\"trueBreakDetail\""));
                Assert.That(raw, Does.Not.Contain("\"breakRatioPct\""));
            });
        }

        // 1. Default 宙天: zero 4-metric boilerplate, has ma2 chartProfile + 1.55/1.60 真皆伝 danCourses
        var chutenDefault = tools.GetSongDetail(new JObject { ["query"] = "宙天" });
        AssertNoFourMetricLeak(chutenDefault);
        Assert.That(chutenDefault["danCourses"]?.Select(x => x.Value<string>()),
            Is.EquivalentTo(new[] { "1.55 真皆伝 (Master(紫))", "1.60 真皆伝 (Master(紫))" }));
        var chutenMas = chutenDefault["charts"]?[3]!;
        Assert.That(chutenMas["danCourses"]?.Select(x => x.Value<string>()),
            Is.EquivalentTo(new[] { "1.55 真皆伝", "1.60 真皆伝" }));
        Assert.That(chutenMas["chartProfile"]?["source"]?.Value<string>(), Is.EqualTo("ma2"));
        Assert.That(chutenMas["chartProfile"]?["tempo"]?.Value<string>(), Does.Contain("125 BPM"));
        Assert.That(chutenMas["chartProfile"]?["danCourses"]?.Select(x => x.Value<string>()),
            Is.EquivalentTo(new[] { "1.55 真皆伝", "1.60 真皆伝" }));

        // 2. Default スナネコのうた: zero 4-metric boilerplate, graceful note_composition profile (92 BPM + Touch) + empty danCourses
        var sunanekoDefault = tools.GetSongDetail(new JObject { ["query"] = "スナネコのうた" });
        AssertNoFourMetricLeak(sunanekoDefault);
        Assert.That(((JArray)sunanekoDefault["danCourses"]!).Count, Is.EqualTo(0));
        var sunanekoMas = sunanekoDefault["charts"]?[3]!;
        Assert.That(sunanekoMas["chartProfile"]?["source"]?.Value<string>(), Is.EqualTo("note_composition"));
        Assert.That(sunanekoMas["chartProfile"]?["tempo"]?.Value<string>(), Does.Contain("低速").And.Contain("92 BPM"));
        var traitsText = string.Join(" ", sunanekoMas["chartProfile"]?["prominentTraits"]?.Select(x => x.Value<string>()) ?? []);
        Assert.That(traitsText, Does.Contain("Touch"));
        Assert.That(sunanekoMas["chartProfile"]!.ToString(Formatting.None), Does.Not.Contain("防蹭").And.Not.Contain("%"));
        Assert.That(chutenMas["chartProfile"]!.ToString(Formatting.None), Does.Not.Contain("防蹭").And.Not.Contain("%").And.Not.Contain("NPS"));

        // 3. Opt-in include_stats=true for 宙天 (static difficulty_curves) and スナネコのうた (DivingFish fallback!)
        var chutenStats = tools.GetSongDetail(new JObject { ["query"] = "宙天", ["include_stats"] = true });
        var chutenFit = chutenStats["charts"]?[3]?["fitting"]!;
        Assert.That(chutenFit["source"]?.Value<string>(), Is.EqualTo(DivingFishChartStatsCatalog.StaticDifficultySource));
        Assert.That(chutenFit["fittedDs"]?.Value<double>(), Is.EqualTo(15.445).Within(0.001));
        Assert.That(chutenFit["scoreRankInDs"]?.Value<string>(), Is.EqualTo("1/10"));
        Assert.That(chutenFit["ssspToApRatePct"]?.Value<double>(), Is.EqualTo(9.6).Within(0.05));

        var sunanekoStats = tools.GetSongDetail(new JObject { ["query"] = "スナネコのうた", ["include_stats"] = true });
        var sunanekoFit = sunanekoStats["charts"]?[3]?["fitting"]!;
        Assert.That(sunanekoFit["source"]?.Value<string>(), Is.EqualTo(DivingFishChartStatsCatalog.DivingFishSource));
        Assert.That(sunanekoFit["fittedDs"]?.Value<double>(), Is.EqualTo(13.94).Within(0.001));
        Assert.That(sunanekoFit["deltaDs"]?.Value<double>(), Is.EqualTo(0.24).Within(0.001));
        Assert.That(sunanekoFit["avg"]?.Value<double>(), Is.EqualTo(98.45).Within(0.01));
        Assert.That(sunanekoFit["sampleCount"]?.Value<int>(), Is.EqualTo(3456));

        // 4. Opt-in include_break_detail=true returns .ma2 break breakdown while keeping fitting omitted
        var chutenBreaks = tools.GetSongDetail(new JObject { ["query"] = "宙天", ["include_break_detail"] = true });
        var chutenBreakNotes = chutenBreaks["charts"]?[3]?["notes"]!;
        Assert.That(chutenBreaks["charts"]?[3]?["fitting"], Is.Null);
        Assert.That(chutenBreakNotes["breakRatioPct"], Is.Not.Null);
        Assert.That(chutenBreakNotes["trueBreak"]?.Value<int>(), Is.GreaterThan(0));
        Assert.That(chutenBreakNotes["exBreak"]?.Value<int>(), Is.EqualTo(1));
        Assert.That(chutenBreakNotes["breakSlide"]?.Value<int>(), Is.EqualTo(1));
    }

    [Test]
    public void QueryDifficultyRank_Should_Use_FittedDs_For_13Plus_Boundary_And_Fallback_To_DivingFish()
    {
        var aliasPath = Path.Combine(_tempDir, "rank136_aliases.tsv");
        File.WriteAllText(aliasPath, "");
        var songDb = new SongDb<MaiMaiSong>(aliasPath, Path.Combine(_tempDir, "rank136_tmp.tsv"), () =>
        [
            MakeSong(2001, "StaticSoft136", "DX", "A", "舞萌", 160, "maimai でらっくす BUDDiES", false,
                ["5", "8", "11", "13+"], [5.0, 8.0, 11.0, 13.6],
                ["-", "-", "C", "C"],
                [[80, 5, 5, 5, 2], [150, 10, 10, 10, 4], [300, 20, 30, 20, 8], [600, 40, 80, 40, 20]]),
            MakeSong(2002, "StaticHard136", "DX", "B", "舞萌", 185, "maimai でらっくす BUDDiES", false,
                ["5", "8", "11", "13+"], [5.0, 8.0, 11.0, 13.6],
                ["-", "-", "C", "C"],
                [[80, 5, 5, 5, 2], [150, 10, 10, 10, 4], [300, 20, 30, 20, 8], [650, 40, 80, 40, 20]]),
            MakeSong(2003, "NewPrismUnderrated137", "DX", "C", "舞萌", 175, "maimai でらっくす PRiSM PLUS", true,
                ["5", "8", "11", "13+"], [5.0, 8.0, 11.0, 13.7],
                ["-", "-", "C", "C"],
                [[80, 5, 5, 5, 2], [150, 10, 10, 10, 4], [300, 20, 30, 20, 8], [680, 45, 90, 40, 22]]),
            MakeSong(2004, "LowerBand133", "DX", "D", "舞萌", 150, "maimai でらっくす BUDDiES", false,
                ["5", "8", "11", "13"], [5.0, 8.0, 11.0, 13.3],
                ["-", "-", "C", "C"],
                [[80, 5, 5, 5, 2], [150, 10, 10, 10, 4], [300, 20, 30, 20, 8], [520, 30, 60, 30, 15]])
        ]);

        var staticDiff = RecommendationDifficultyCatalog.FromJson("""
        {
          "2001": { "charts": [{ "li": 3, "ds": 13.6, "kind": "fitted_ds", "pooled": -0.250, "band_pct": 12.0, "n": 12000 }] },
          "2002": { "charts": [{ "li": 3, "ds": 13.6, "kind": "fitted_ds", "pooled": 0.180, "band_pct": 85.0, "n": 11000 }] },
          "2004": { "charts": [{ "li": 3, "ds": 13.3, "kind": "band_pct", "pooled": null, "band_pct": 19.5, "n": 9000 }] }
        }
        """);

        var divingFish = DivingFishChartStatsCatalog.FromJson("""
        {
          "charts": {
            "2001": [null, null, null, { "fit_diff": 14.50, "cnt": 999, "avg": 97.0 }],
            "2003": [null, null, null, { "fit_diff": 14.05, "cnt": 4100, "avg": 98.12 }]
          }
        }
        """);

        var tools = new MaiMaiChatTools(
            songDb,
            staticDiff,
            () => new Dictionary<long, IReadOnlyList<MaiMaiSongTitleEntry>>(),
            () => [],
            () => [],
            divingFishStatsCatalog: divingFish);

        // 13+ (13.6..13.9) MUST use fitted_ds / deltaDs (fixing the old >= 13.7 bug!)
        var underrated13Plus = tools.QueryDifficultyRank(new JObject { ["min_ds"] = 13.6, ["max_ds"] = 13.9, ["mode"] = "underrated" });
        Assert.That(underrated13Plus["metric"]?.Value<string>(), Does.Contain("deltaDs"));
        var uItems = (JArray)underrated13Plus["items"]!;
        Assert.That(uItems.Select(x => x["songId"]!.Value<long>()).ToArray(),
            Is.EqualTo(new[] { 2003L, 2002L, 2001L }));
        // 2003 came from DivingFish fallback (+0.35), while 2001 kept static (-0.25) instead of being overwritten by DivingFish!
        Assert.That(uItems[0]!["source"]?.Value<string>(), Is.EqualTo(DivingFishChartStatsCatalog.DivingFishSource));
        Assert.That(uItems[0]!["fittedDs"]?.Value<double>(), Is.EqualTo(14.05).Within(0.001));
        Assert.That(uItems[0]!["deltaDs"]?.Value<double>(), Is.EqualTo(0.35).Within(0.001));
        Assert.That(uItems[2]!["source"]?.Value<string>(), Is.EqualTo(DivingFishChartStatsCatalog.StaticDifficultySource));
        Assert.That(uItems[2]!["deltaDs"]?.Value<double>(), Is.EqualTo(-0.25).Within(0.001));

        var easiest13Plus = tools.QueryDifficultyRank(new JObject { ["min_ds"] = 13.6, ["max_ds"] = 13.9, ["mode"] = "easiest" });
        Assert.That(easiest13Plus["metric"]?.Value<string>(), Does.Contain("fittedDs"));
        Assert.That(easiest13Plus["items"]?[0]?["songId"]?.Value<long>(), Is.EqualTo(2001L));

        // 13.0..13.5 still uses bandPct
        var lowBand = tools.QueryDifficultyRank(new JObject { ["min_ds"] = 13.0, ["max_ds"] = 13.5, ["mode"] = "easiest" });
        Assert.That(lowBand["metric"]?.Value<string>(), Does.Contain("bandPct"));
        Assert.That(lowBand["items"]?[0]?["songId"]?.Value<long>(), Is.EqualTo(2004L));
    }

    [Test]
    public void QueryDifficultyRank_Should_Rank_Overrated_Underrated_And_ApHardest_Accurately()
    {
        var tools = CreateFixtureTools();

        var overrated = tools.QueryDifficultyRank(new JObject { ["min_ds"] = 14.6, ["max_ds"] = 15.0, ["mode"] = "overrated" });
        Assert.That(overrated["items"]?[0]?["songId"]?.Value<long>(), Is.EqualTo(11234)); // delta -0.320

        var underrated = tools.QueryDifficultyRank(new JObject { ["min_ds"] = 14.6, ["max_ds"] = 15.0, ["mode"] = "underrated" });
        Assert.That(underrated["items"]?[0]?["songId"]?.Value<long>(), Is.EqualTo(11820)); // delta +0.210

        var apHardest = tools.QueryDifficultyRank(new JObject { ["min_ds"] = 14.6, ["max_ds"] = 15.0, ["mode"] = "ap_hardest" });
        Assert.That(apHardest["items"]?[0]?["songId"]?.Value<long>(), Is.EqualTo(11820)); // ap_rate 8.4%

        var lowBand = tools.QueryDifficultyRank(new JObject { ["min_ds"] = 13.0, ["max_ds"] = 13.5, ["mode"] = "easiest" });
        Assert.That(lowBand["items"]?[0]?["songId"]?.Value<long>(), Is.EqualTo(11234));
        Assert.That(lowBand["items"]?[0]?["bandPct"]?.Value<double>(), Is.EqualTo(22.5).Within(0.05));
    }

    [Test]
    public void QueryPlate_Should_Exclude_Revival_Songs_And_Report_Breakdown()
    {
        var tools = CreateFixtureTools();
        var plate = tools.QueryPlate(new JObject { ["plate_name"] = "彩将" });

        Assert.That(plate["found"]?.Value<bool>(), Is.True);
        Assert.That(plate["totalSongs"]?.Value<int>(), Is.EqualTo(2)); // 11820 + 11234 (853 前前前世 excluded!)
        Assert.That(plate["excludedRevivalSongs"]?.Select(x => x.Value<string>()), Does.Contain("前前前世 (ID:853)"));
        Assert.That(plate["topCharts"]?[0]?["songId"]?.Value<long>(), Is.EqualTo(11820));
        Assert.That(plate["topCharts"]?[0]?["fittedDs"], Is.Null, "默认牌子查询不应默认附带 fittedDs");

        var plateWithStats = tools.QueryPlate(new JObject { ["plate_name"] = "彩将", ["include_stats"] = true });
        Assert.That(plateWithStats["topCharts"]?[0]?["fittedDs"]?.Value<double>(), Is.EqualTo(15.11).Within(0.001));
    }

    [Test]
    public void QueryDan_Should_Parse_Version_And_Return_Tracks_And_LifeRules()
    {
        var tools = CreateFixtureTools();
        var dan = tools.QueryDan(new JObject { ["query"] = "彩 真十段" });

        Assert.That(dan["found"]?.Value<bool>(), Is.True);
        Assert.That(dan["version"]?.Value<string>(), Is.EqualTo("1.55"));
        Assert.That(dan["dani"]?.Value<string>(), Is.EqualTo("真十段"));
        Assert.That(dan["life"]?.Value<int>(), Is.EqualTo(100));
        Assert.That(dan["songs"]?[0]?["songId"]?.Value<long>(), Is.EqualTo(834));
        Assert.That(dan["songs"]?[1]?["songId"]?.Value<long>(), Is.EqualTo(11820));
    }

    [Test]
    public void MarisaChat_ResolveChatTools_Should_Return_Null_When_MaiMaiDx_Not_Registered()
    {
        var provider = new ServiceCollection().BuildServiceProvider();
        Assert.That(MarisaChat.ResolveChatTools(provider), Is.Null);
    }

    [Test]
    public void MarisaChat_BuildReplyTools_Should_AutoRegister_CompareMaiMaiPlayers_And_DetoxedSongTools()
    {
        var songDb = CreateFixtureSongDb();
        var provider = new ServiceCollection().AddSingleton(songDb).BuildServiceProvider();
        var emptyCatalog = new Ma2ChartCatalog(Path.Combine(_tempDir, "nonexistent-ma2"));

        var tools = MarisaChat.BuildReplyTools(
            provider,
            userId: 12345,
            explicitImages: [],
            recentImages: [],
            drawCapture: new MarisaDrawToolCapture(),
            guideCapture: new MaiMaiChartGuideCapture(),
            endpointOverride: "https://api.openai.com/v1",
            chartCatalogProvider: () => emptyCatalog);

        var names = tools.Select(t => t.Name).ToArray();
        Assert.Multiple(() =>
        {
            Assert.That(names, Does.Contain("search_maimai_songs"));
            Assert.That(names, Does.Contain("get_maimai_song_detail"));
            Assert.That(names, Does.Contain("query_maimai_difficulty_rank"));
            Assert.That(names, Does.Contain("get_player_maimai_b50"));
            Assert.That(names, Does.Contain("query_player_maimai_scores"));
            Assert.That(names, Does.Contain("compare_maimai_players"));
        });
    }

    private static string BuildSyntheticBreakMa2(
        int plainTap,
        int plainStar,
        int plainHold,
        int exTap,
        int breakSlide,
        int antiRubSlides = 0)
    {
        var sb = new StringBuilder();
        sb.AppendLine("VERSION\t0.00.00\t1.04.00");
        sb.AppendLine("BPM_DEF\t180.000\t180.000\t180.000\t180.000");
        sb.AppendLine("RESOLUTION\t384");
        sb.AppendLine("BPM\t0\t0\t180.000");
        var bar = 1;
        for (var i = 0; i < plainTap; i++)
        {
            sb.AppendLine($"BRTAP\t{bar}\t{(i % 4) * 96}\t{i % 8}");
            if ((i + 1) % 4 == 0) bar++;
        }
        bar = Math.Max(bar + 1, 10);
        for (var i = 0; i < plainStar; i++)
        {
            var t = (i % 2) * 192;
            sb.AppendLine($"BRSTR\t{bar}\t{t}\t{i % 8}");
            sb.AppendLine($"NMSI_\t{bar}\t{t}\t{i % 8}\t96\t48\t{(i + 4) % 8}");
            if ((i + 1) % 2 == 0) bar++;
        }
        bar = Math.Max(bar + 1, 20);
        for (var i = 0; i < plainHold; i++)
        {
            sb.AppendLine($"BRHLD\t{bar}\t{(i % 2) * 192}\t{i % 8}\t96");
            if ((i + 1) % 2 == 0) bar++;
        }
        bar = Math.Max(bar + 1, 30);
        for (var i = 0; i < exTap; i++)
        {
            sb.AppendLine($"BXTAP\t{bar}\t{(i % 4) * 96}\t{i % 8}");
            if ((i + 1) % 4 == 0) bar++;
        }
        bar = Math.Max(bar + 1, 40);
        for (var i = 0; i < breakSlide; i++)
        {
            var t = (i % 2) * 192;
            sb.AppendLine($"NMSTR\t{bar}\t{t}\t{i % 8}");
            sb.AppendLine($"BRSI_\t{bar}\t{t}\t{i % 8}\t96\t48\t{(i + 4) % 8}");
            if ((i + 1) % 2 == 0) bar++;
        }
        bar = Math.Max(bar + 1, 50);
        for (var i = 0; i < antiRubSlides; i++)
        {
            var t = (i % 2) * 192;
            var btn = i % 8;
            sb.AppendLine($"NMSTR\t{bar}\t{t}\t{btn}");
            sb.AppendLine($"NMSI_\t{bar}\t{t}\t{btn}\t96\t48\t{(btn + 4) % 8}");
            // Same-key tap strictly inside slide wait window triggers genuine AntiRubSlideCount without affecting break counts
            sb.AppendLine($"NMTAP\t{bar}\t{t + 48}\t{btn}");
            if ((i + 1) % 2 == 0) bar++;
        }
        return sb.ToString();
    }

    [Test]
    public void BreakBreakdown_Tools_Should_Support_Detail_Simai_SearchSorts_Patterns_And_PreFestivalFallback()
    {
        var chartsRoot = Path.Combine(_tempDir, "break-charts");
        Directory.CreateDirectory(Path.Combine(chartsRoot, "charts", "11820"));
        Directory.CreateDirectory(Path.Combine(chartsRoot, "charts", "11452"));
        Directory.CreateDirectory(Path.Combine(chartsRoot, "charts", "11663"));

        // 11820: 10 tap + 4 star + 4 hold = 18 trueBreak, 5 exBreak, 2 breakSlide => 25 total (72.0% true, 28.0% fake), plus 2 anti-rub slides
        File.WriteAllText(
            Path.Combine(chartsRoot, "charts", "11820", "11820_03.ma2"),
            BuildSyntheticBreakMa2(plainTap: 10, plainStar: 4, plainHold: 4, exTap: 5, breakSlide: 2, antiRubSlides: 2));

        // 11452: 2 tap = 2 trueBreak, 22 exBreak, 6 breakSlide => 30 total (6.7% true, 93.33% fake), plus 1 anti-rub slide
        File.WriteAllText(
            Path.Combine(chartsRoot, "charts", "11452", "11452_03.ma2"),
            BuildSyntheticBreakMa2(plainTap: 2, plainStar: 0, plainHold: 0, exTap: 22, breakSlide: 6, antiRubSlides: 1));

        // 11663: 0 trueBreak, 10 exBreak, 0 breakSlide => 10 total (< 20 fake-ratio threshold, 0 trueBreak for asc!)
        File.WriteAllText(
            Path.Combine(chartsRoot, "charts", "11663", "11663_03.ma2"),
            BuildSyntheticBreakMa2(plainTap: 0, plainStar: 0, plainHold: 0, exTap: 10, breakSlide: 0));

        File.WriteAllText(Path.Combine(chartsRoot, "manifest.json"), """
        [
          {
            "id": 11820, "title": "Xaleid◆scopiX", "artist": "xi", "bpm": 215, "addVersion": "PRiSMPLUS", "isUtage": false,
            "charts": [{ "diffIdx": 3, "file": "charts/11820/11820_03.ma2", "format": "ma2", "level": 14, "levelDecimal": 9, "notesDesigner": "小鳥遊さん", "isEnable": true }]
          },
          {
            "id": 11452, "title": "ホシシズク", "artist": "kz", "bpm": 170, "addVersion": "FESTiVAL", "isUtage": false,
            "charts": [{ "diffIdx": 3, "file": "charts/11452/11452_03.ma2", "format": "ma2", "level": 13, "levelDecimal": 5, "notesDesigner": "Jack", "isEnable": true }]
          },
          {
            "id": 11663, "title": "系ぎて", "artist": "rintaro soma", "bpm": 180, "addVersion": "BUDDiES", "isUtage": false,
            "charts": [{ "diffIdx": 3, "file": "charts/11663/11663_03.ma2", "format": "ma2", "level": 14, "levelDecimal": 9, "notesDesigner": "某S氏", "isEnable": true }]
          }
        ]
        """);

        var catalog = new Ma2ChartCatalog(chartsRoot);
        var aliasPath = Path.Combine(_tempDir, "break_aliases.tsv");
        File.WriteAllText(aliasPath, "Xaleid◆scopiX\t万花筒\n");

        var songDb = new SongDb<MaiMaiSong>(aliasPath, Path.Combine(_tempDir, "break_tmp.tsv"), () =>
        [
            MakeSong(11820, "Xaleid◆scopiX", "DX", "xi", "舞萌", 215, "maimai でらっくす PRiSM PLUS", true,
                ["7", "10+", "13+", "14+"], [7.0, 10.7, 13.8, 14.9],
                ["-", "-", "小鳥遊さん", "小鳥遊さん"],
                [[100, 10, 10, 5, 4], [200, 20, 20, 10, 8], [500, 40, 80, 30, 15], [900, 75, 180, 90, 25]]),
            MakeSong(11452, "ホシシズク", "DX", "kz", "舞萌", 170, "maimai でらっくす FESTiVAL", false,
                ["6", "9", "12", "13+"], [6.0, 9.0, 12.0, 13.5],
                ["-", "-", "Jack", "Jack"],
                [[100, 10, 10, 5, 4], [200, 20, 20, 10, 6], [400, 30, 50, 20, 12], [600, 50, 100, 40, 30]]),
            MakeSong(11663, "系ぎて", "DX", "rintaro soma", "舞萌", 180, "maimai でらっくす BUDDiES", false,
                ["7", "11", "14+", "14+"], [7.0, 11.0, 14.6, 14.9],
                ["-", "-", "某S氏", "某S氏"],
                [[100, 10, 10, 5, 4], [200, 20, 20, 10, 6], [500, 40, 80, 20, 12], [800, 50, 120, 40, 10]]),
            // Not in .ma2 catalog, pre-FESTiVAL (舞萌DX 2022) => fallback 100% trueBreak
            MakeSong(9001, "Early CN Exclusive", "DX", "CN Artist", "舞萌", 160, "舞萌DX 2022", false,
                ["5", "8", "11", "13+"], [5.0, 8.0, 11.0, 13.6],
                ["-", "-", "CN", "CN"],
                [[100, 10, 10, 5, 4], [200, 20, 20, 10, 8], [400, 30, 40, 20, 12], [650, 40, 80, 30, 42]]),
            // Not in .ma2 catalog, FESTiVAL (舞萌DX 2023) => must NOT guess
            MakeSong(11901, "Missing Festival Chart", "DX", "SEGA", "舞萌", 175, "舞萌DX 2023", false,
                ["5", "8", "11", "14"], [5.0, 8.0, 11.0, 14.0],
                ["-", "-", "SEGA", "SEGA"],
                [[100, 10, 10, 5, 4], [200, 20, 20, 10, 8], [400, 30, 40, 20, 12], [700, 50, 90, 30, 50]])
        ]);

        var tools = new MaiMaiChatTools(
            songDb,
            RecommendationDifficultyCatalog.Empty,
            () => new Dictionary<long, IReadOnlyList<MaiMaiSongTitleEntry>>(),
            () => [],
            () => [],
            catalog);

        // 1. GetSongDetail: default omits break breakdown, opt-in include_break_detail=true exposes .ma2 breakdown + trueBreakDetail
        var detailXaleidDefault = tools.GetSongDetail(new JObject { ["song_id"] = 11820 });
        var xNotesDefault = detailXaleidDefault["charts"]?[3]?["notes"]!;
        Assert.That(xNotesDefault["break"]?.Value<long>(), Is.EqualTo(25));
        Assert.That(xNotesDefault["trueBreak"], Is.Null);
        Assert.That(xNotesDefault["exBreak"], Is.Null);
        Assert.That(xNotesDefault["breakSlide"], Is.Null);
        Assert.That(xNotesDefault["trueBreakRatioPct"], Is.Null);
        Assert.That(xNotesDefault["breakRatioPct"], Is.Null);

        var detailXaleid = tools.GetSongDetail(new JObject { ["song_id"] = 11820, ["include_break_detail"] = true });
        var xNotes = detailXaleid["charts"]?[3]?["notes"]!;
        Assert.That(xNotes["trueBreak"]?.Value<int>(), Is.EqualTo(18));
        Assert.That(xNotes["exBreak"]?.Value<int>(), Is.EqualTo(5));
        Assert.That(xNotes["breakSlide"]?.Value<int>(), Is.EqualTo(2));
        Assert.That(xNotes["trueBreakRatioPct"]?.Value<double>(), Is.EqualTo(72.0).Within(0.05));
        Assert.That(xNotes["trueBreakDetail"]?["tap"]?.Value<int>(), Is.EqualTo(10));
        Assert.That(xNotes["trueBreakDetail"]?["star"]?.Value<int>(), Is.EqualTo(4));
        Assert.That(xNotes["trueBreakDetail"]?["hold"]?.Value<int>(), Is.EqualTo(4));

        // 2. GetSongDetail(include_break_detail=true): pre-FESTiVAL fallback vs post-FESTiVAL non-guess
        var detailPreFest = tools.GetSongDetail(new JObject { ["song_id"] = 9001, ["include_break_detail"] = true });
        var pfNotes = detailPreFest["charts"]?[3]?["notes"]!;
        Assert.That(pfNotes["trueBreak"]?.Value<int>(), Is.EqualTo(42));
        Assert.That(pfNotes["exBreak"]?.Value<int>(), Is.EqualTo(0));
        Assert.That(pfNotes["breakSlide"]?.Value<int>(), Is.EqualTo(0));
        Assert.That(pfNotes["trueBreakRatioPct"]?.Value<double>(), Is.EqualTo(100.0));
        Assert.That(pfNotes["trueBreakDetail"], Is.Null);

        var detailFestMissing = tools.GetSongDetail(new JObject { ["song_id"] = 11901, ["include_break_detail"] = true });
        var fmNotes = detailFestMissing["charts"]?[3]?["notes"]!;
        Assert.That(fmNotes["break"]?.Value<long>(), Is.EqualTo(50));
        Assert.That(fmNotes["trueBreak"], Is.Null);

        // 3. GetChartSimai: non-break/non-anti-rub query trims 7 break fields and antiRubSlideCount from featureSummary; explicit queries include them
        var simaiNonBreak = tools.GetChartSimai(new JObject { ["song_id"] = 11820, ["level_index"] = 3, ["pattern"] = "peak" });
        var fsNonBreak = simaiNonBreak["featureSummary"]!;
        Assert.That(fsNonBreak["mainBpm"], Is.Not.Null);
        Assert.That(fsNonBreak["peakDensityNps"], Is.Not.Null);
        Assert.That(fsNonBreak["antiRubSlideCount"], Is.Null, "Non-anti-rub simai query must not leak noisy antiRubSlideCount");
        Assert.That(fsNonBreak["totalBreakCount"], Is.Null);
        Assert.That(fsNonBreak["trueBreakCount"], Is.Null);
        Assert.That(fsNonBreak["plainBreakTapCount"], Is.Null);
        Assert.That(fsNonBreak["plainBreakStarCount"], Is.Null);
        Assert.That(fsNonBreak["plainBreakHoldCount"], Is.Null);
        Assert.That(fsNonBreak["exBreakCount"], Is.Null);
        Assert.That(fsNonBreak["breakSlideCount"], Is.Null);

        var simaiAntiRubPattern = tools.GetChartSimai(new JObject { ["song_id"] = 11820, ["level_index"] = 3, ["pattern"] = "anti_rub" });
        Assert.That(simaiAntiRubPattern["featureSummary"]?["antiRubSlideCount"]?.Value<int>(), Is.EqualTo(2));
        var simaiAntiRubPassage = tools.GetChartSimai(new JObject { ["song_id"] = 11820, ["level_index"] = 3, ["passage"] = "防蹭" });
        Assert.That(simaiAntiRubPassage["featureSummary"]?["antiRubSlideCount"]?.Value<int>(), Is.EqualTo(2));

        var simai = tools.GetChartSimai(new JObject { ["song_id"] = 11820, ["level_index"] = 3, ["pattern"] = "ex_break" });
        var fs = simai["featureSummary"]!;
        Assert.That(fs["totalBreakCount"]?.Value<int>(), Is.EqualTo(25));
        Assert.That(fs["trueBreakCount"]?.Value<int>(), Is.EqualTo(18));
        Assert.That(fs["plainBreakTapCount"]?.Value<int>(), Is.EqualTo(10));
        Assert.That(fs["plainBreakStarCount"]?.Value<int>(), Is.EqualTo(4));
        Assert.That(fs["plainBreakHoldCount"]?.Value<int>(), Is.EqualTo(4));
        Assert.That(fs["exBreakCount"]?.Value<int>(), Is.EqualTo(5));
        Assert.That(fs["breakSlideCount"]?.Value<int>(), Is.EqualTo(2));
        Assert.That(((JArray)simai["matchedBars"]!).Select(x => x.Value<int>()), Does.Contain(30));

        // 4. SearchSongs: true_break_desc, true_break_asc, ex_break_desc, fake_break_ratio_desc, break_desc
        var tbDesc = tools.SearchSongs(new JObject { ["sort_by"] = "true_break_desc", ["level_index"] = 3 });
        Assert.That(((JArray)tbDesc["songs"]!).Select(s => s["id"]!.Value<long>()).ToArray(),
            Is.EqualTo(new[] { 9001L, 11820L, 11452L, 11663L }));
        Assert.That(tbDesc["songs"]?[1]?["charts"]?[0]?["notes"]?["trueBreak"]?.Value<int>(), Is.EqualTo(18));

        var tbAsc = tools.SearchSongs(new JObject { ["sort_by"] = "true_break_asc", ["level_index"] = 3 });
        Assert.That(tbAsc["songs"]?[0]?["id"]?.Value<long>(), Is.EqualTo(11663L));
        Assert.That(tbAsc["songs"]?[0]?["charts"]?[0]?["notes"]?["trueBreak"]?.Value<int>(), Is.EqualTo(0));
        Assert.That(tbAsc["songs"]?[1]?["id"]?.Value<long>(), Is.EqualTo(11452L));

        var exDesc = tools.SearchSongs(new JObject { ["sort_by"] = "ex_break_desc", ["level_index"] = 3 });
        Assert.That(((JArray)exDesc["songs"]!).Select(s => s["id"]!.Value<long>()).ToArray(),
            Is.EqualTo(new[] { 11452L, 11663L, 11820L }));

        var fakeRatioDesc = tools.SearchSongs(new JObject { ["sort_by"] = "fake_break_ratio_desc", ["level_index"] = 3 });
        // 11663 has totalBreak=10 < 20, so filtered out!
        Assert.That(((JArray)fakeRatioDesc["songs"]!).Select(s => s["id"]!.Value<long>()).ToArray(),
            Is.EqualTo(new[] { 11452L, 11820L }));
        Assert.That(fakeRatioDesc["songs"]?[0]?["charts"]?[0]?["notes"]?["trueBreakRatioPct"]?.Value<double>(), Is.EqualTo(6.7).Within(0.1));

        var breakDesc = tools.SearchSongs(new JObject { ["sort_by"] = "break_desc", ["level_index"] = 3 });
        // 11901 (50, no .ma2 & FESTiVAL => null trueBreak), 9001 (42, fallback 42), 11452 (30, 2 trueBreak), 11820 (25, 18 trueBreak)
        Assert.That(breakDesc["songs"]?[0]?["id"]?.Value<long>(), Is.EqualTo(11901L));
        Assert.That(breakDesc["songs"]?[0]?["charts"]?[0]?["notes"]?["trueBreak"], Is.Null);
        Assert.That(breakDesc["songs"]?[2]?["id"]?.Value<long>(), Is.EqualTo(11452L));
        Assert.That(breakDesc["songs"]?[2]?["charts"]?[0]?["notes"]?["trueBreak"]?.Value<int>(), Is.EqualTo(2));
        Assert.That(breakDesc["songs"]?[2]?["charts"]?[0]?["notes"]?["exBreak"]?.Value<int>(), Is.EqualTo(22));
        Assert.That(breakDesc["songs"]?[2]?["charts"]?[0]?["notes"]?["breakSlide"]?.Value<int>(), Is.EqualTo(6));

        // 5. QueryChartPatterns: true_break, ex_break, fake_break_ratio, break_slide
        var patTrue = tools.QueryChartPatterns(new JObject { ["pattern"] = "true_break" });
        Assert.That(((JArray)patTrue["items"]!).Select(x => x["songId"]!.Value<long>()).ToArray(),
            Is.EqualTo(new[] { 11820L, 11452L }));
        Assert.That(patTrue["items"]?[0]?["totalBreakCount"]?.Value<int>(), Is.EqualTo(25));
        Assert.That(patTrue["items"]?[0]?["trueBreakCount"]?.Value<int>(), Is.EqualTo(18));
        Assert.That(patTrue["items"]?[0]?["exBreakCount"]?.Value<int>(), Is.EqualTo(5));
        Assert.That(patTrue["items"]?[0]?["breakSlideCount"]?.Value<int>(), Is.EqualTo(2));
        Assert.That(patTrue["items"]?[0]?["trueBreakRatioPct"]?.Value<double>(), Is.EqualTo(72.0).Within(0.05));

        var patEx = tools.QueryChartPatterns(new JObject { ["pattern"] = "保护套绝赞" });
        Assert.That(((JArray)patEx["items"]!).Select(x => x["songId"]!.Value<long>()).ToArray(),
            Is.EqualTo(new[] { 11452L, 11663L, 11820L }));
        Assert.That(patEx["items"]?[0]?["exBreakCount"]?.Value<int>(), Is.EqualTo(22));

        var patFake = tools.QueryChartPatterns(new JObject { ["pattern"] = "fake_break_ratio" });
        Assert.That(((JArray)patFake["items"]!).Select(x => x["songId"]!.Value<long>()).ToArray(),
            Is.EqualTo(new[] { 11452L, 11820L }));
        Assert.That(patFake["items"]?[0]?["metricValue"]?.Value<double>(), Is.EqualTo(93.33).Within(0.05));
        Assert.That(patFake["items"]?[0]?["trueBreakRatioPct"]?.Value<double>(), Is.EqualTo(6.7).Within(0.05));

        var patBreakSlide = tools.QueryChartPatterns(new JObject { ["pattern"] = "break_slide" });
        Assert.That(patBreakSlide["items"]?[0]?["songId"]?.Value<long>(), Is.EqualTo(11452L));
        Assert.That(patBreakSlide["items"]?[0]?["totalBreakCount"]?.Value<int>(), Is.EqualTo(30));
        Assert.That(patBreakSlide["items"]?[0]?["trueBreakCount"]?.Value<int>(), Is.EqualTo(2));
        Assert.That(patBreakSlide["items"]?[0]?["trueBreakRatioPct"]?.Value<double>(), Is.EqualTo(6.7).Within(0.05));

        // 6. Detoxed tool schemas & SystemPrompt check
        var builtTools = tools.BuildTools().ToDictionary(t => t.Name);
        Assert.That(builtTools["search_maimai_songs"].Description, Does.Not.Contain("无保护绝赞").And.Not.Contain("trueBreak"));
        Assert.That(builtTools["get_maimai_song_detail"].Description,
            Does.Contain("chartProfile")
                .And.Contain("danCourses")
                .And.Contain("google_search")
                .And.Contain("不要照念")
                .And.Not.Contain("无保护绝赞")
                .And.Not.Contain("trueBreak"));
        Assert.That(builtTools["get_maimai_song_detail"].ParametersSchema["properties"]?["include_stats"]?["type"]?.Value<string>(), Is.EqualTo("BOOLEAN"));
        Assert.That(builtTools["get_maimai_song_detail"].ParametersSchema["properties"]?["include_stats"]?["description"]?.Value<string>(), Does.Contain("仅当用户明确追问"));
        Assert.That(builtTools["get_maimai_song_detail"].ParametersSchema["properties"]?["include_break_detail"]?["type"]?.Value<string>(), Is.EqualTo("BOOLEAN"));
        Assert.That(builtTools["get_maimai_song_detail"].ParametersSchema["properties"]?["include_break_detail"]?["description"]?.Value<string>(), Does.Contain("仅当用户明确追问"));

        var patternToolDesc = builtTools["query_maimai_chart_patterns"].Description;
        var patternParamDesc = builtTools["query_maimai_chart_patterns"].ParametersSchema["properties"]?["pattern"]?["description"]?.Value<string>() ?? "";
        Assert.That(patternToolDesc,
            Does.Contain("仅限全库单特征极值/排行榜查询")
                .And.Contain("严禁用于“推荐类似手感的谱面 / 同类练习曲”")
                .And.Contain("google_search")
                .And.Contain("search_maimai_songs")
                .And.Not.Contain("防蹭")
                .And.Not.Contain("无保护绝赞"));
        Assert.That(patternToolDesc.IndexOf("accel_spin", StringComparison.Ordinal), Is.LessThan(patternToolDesc.IndexOf("true_break", StringComparison.Ordinal)));
        Assert.That(patternParamDesc.IndexOf("accel_spin", StringComparison.Ordinal), Is.LessThan(patternParamDesc.IndexOf("true_break", StringComparison.Ordinal)));
        Assert.That(patternParamDesc.IndexOf("peak_density", StringComparison.Ordinal), Is.LessThan(patternParamDesc.IndexOf("true_break", StringComparison.Ordinal)));
        Assert.That(patternParamDesc.IndexOf("peak_density", StringComparison.Ordinal), Is.LessThan(patternParamDesc.IndexOf("anti_rub", StringComparison.Ordinal)));

        // Explicit anti_rub / anti_rub_slide / 防蹭 backend query handling remains intact with real positive matches
        foreach (var antiRubKey in new[] { "anti_rub", "anti_rub_slide", "防蹭" })
        {
            var patAntiRub = tools.QueryChartPatterns(new JObject { ["pattern"] = antiRubKey });
            Assert.That(patAntiRub["found"]?.Value<bool>(), Is.True, antiRubKey);
            Assert.That(patAntiRub["totalMatchedCharts"]?.Value<int>(), Is.EqualTo(2), antiRubKey);
            Assert.That(patAntiRub["items"]?[0]?["songId"]?.Value<long>(), Is.EqualTo(11820L), antiRubKey);
            Assert.That(patAntiRub["items"]?[0]?["metricValue"]?.Value<double>(), Is.EqualTo(2.0), antiRubKey);
            Assert.That(patAntiRub["items"]?[1]?["songId"]?.Value<long>(), Is.EqualTo(11452L), antiRubKey);
            Assert.That(patAntiRub["items"]?[1]?["metricValue"]?.Value<double>(), Is.EqualTo(1.0), antiRubKey);
        }

        Assert.That(builtTools["get_maimai_chart_simai"].ParametersSchema["properties"]?["pattern"]?["description"]?.Value<string>(),
            Does.Contain("true_break").And.Contain("ex_break").And.Not.Contain("无保护绝赞"));
        Assert.That(builtTools["get_maimai_chart_simai"].ParametersSchema["properties"]?["passage"]?["type"]?.Value<string>(),
            Is.EqualTo("STRING"));
        Assert.That(builtTools["get_maimai_chart_simai"].ParametersSchema["properties"]?["include_hand_order"]?["type"]?.Value<string>(),
            Is.EqualTo("BOOLEAN"));

        Assert.That(MarisaChat.SystemPrompt,
            Does.Contain("戒掉四件套复读")
                .And.Contain("数据库报数器")
                .And.Contain("严禁串台")
                .And.Contain("chartProfile")
                .And.Contain("google_search")
                .And.Contain("query_maimai_chart_patterns"));
        Assert.That(MarisaChat.SystemPrompt, Does.Not.Contain("trueBreak").And.Not.Contain("exBreak").And.Not.Contain("breakSlide").And.Not.Contain("无保护绝赞"));

        // 7. Synchronous GetChartSimai wrapper also attaches 240Hz handOrderAnalysis for pattern/passage queries
        var syncAnalysis = simai["handOrderAnalysis"] as JObject;
        Assert.That(syncAnalysis, Is.Not.Null);
        Assert.That(syncAnalysis!["verification"]?.Value<string>(), Is.EqualTo("240Hz验证通过"));
        Assert.That(syncAnalysis["panels"] as JArray, Is.Not.Null.And.Not.Empty);
    }

    [Test, Explicit("Requires MARISA_LIVE_MAIMAI_RES and MARISA_LIVE_CONFIG env vars")]
    public async Task LiveSmoke_RealCatalog_And_Gemini4Neon_EndToEnd()
    {
        var maiRes = Environment.GetEnvironmentVariable("MARISA_LIVE_MAIMAI_RES");
        var cfgPath = Environment.GetEnvironmentVariable("MARISA_LIVE_CONFIG");
        if (string.IsNullOrWhiteSpace(maiRes) || !Directory.Exists(maiRes))
            Assert.Ignore("MARISA_LIVE_MAIMAI_RES not set");

        var songDb = new SongDb<MaiMaiSong>(
            Path.Combine(maiRes, "aliases.tsv"),
            Path.Combine(_tempDir, "temp_aliases.tsv"),
            () =>
            {
                var arr = JsonConvert.DeserializeObject<ExpandoObject[]>(
                    File.ReadAllText(Path.Combine(maiRes, "SongInfo.json")))!;
                return arr.Select(d => new MaiMaiSong((dynamic)d)).ToList();
            });

        var diff = RecommendationDifficultyCatalog.FromJson(File.ReadAllText(Path.Combine(maiRes, "difficulty_curves.json")));
        var rawTitles = JsonConvert.DeserializeObject<Dictionary<string, List<MaiMaiSongTitleEntry>>>(
            File.ReadAllText(Path.Combine(maiRes, "song_titles.json"))) ?? [];
        var titles = rawTitles
            .Where(kv => long.TryParse(kv.Key, out _))
            .ToDictionary(kv => long.Parse(kv.Key), kv => (IReadOnlyList<MaiMaiSongTitleEntry>)kv.Value);
        var dans = JsonConvert.DeserializeObject<List<MaiMaiDanCourseEntry>>(
            File.ReadAllText(Path.Combine(maiRes, "dan_courses.json"))) ?? [];
        var circleSvc = new CircleCatalogService(Path.Combine(maiRes, "summary2026", "circle_catalog.json"));
        var circleSongs = (IReadOnlyList<CircleCatalogSong>?)circleSvc.LoadLocalIfPresent()?.Songs ?? [];

        var host = new MaiMaiChatTools(songDb, diff, () => titles, () => dans, () => circleSongs);

        // 1. Direct real-catalog checks
        var pandora = host.GetSongDetail(new JObject { ["query"] = "白潘" });
        Assert.That(pandora["found"]?.Value<bool>(), Is.True);
        Assert.That(pandora["id"]?.Value<long>(), Is.EqualTo(834));
        TestContext.Out.WriteLine($"[RealDB] 白潘 => id={pandora["id"]}, title={pandora["title"]}, re_ds={pandora["charts"]?[4]?["ds"]}, break={pandora["charts"]?[4]?["notes"]?["break"]}, titles={pandora["unlockableTitlesCount"]}");

        var rank = host.QueryDifficultyRank(new JObject { ["min_ds"] = 14.6, ["max_ds"] = 14.9, ["mode"] = "overrated", ["limit"] = 3 });
        Assert.That(((JArray)rank["items"]!).Count, Is.EqualTo(3));
        TestContext.Out.WriteLine("[RealDB] 14.6-14.9 overrated top3 => " + string.Join(" | ",
            ((JArray)rank["items"]!).Select(x => $"{x["title"]}({x["diff"]} {x["ds"]}, fit={x["fittedDs"]}, d={x["deltaDs"]})")));

        var plate = host.QueryPlate(new JObject { ["plate_name"] = "彩将", ["limit"] = 3 });
        Assert.That(plate["found"]?.Value<bool>(), Is.True);
        TestContext.Out.WriteLine($"[RealDB] 彩将 => songs={plate["totalSongs"]}, charts={plate["totalCharts"]}, excludedRevivals={((JArray)plate["excludedRevivalSongs"]!).Count}");

        var dan = host.QueryDan(new JObject { ["query"] = "真十段" });
        Assert.That(dan["found"]?.Value<bool>(), Is.True);
        TestContext.Out.WriteLine($"[RealDB] 真十段({dan["version"]}) => life={dan["life"]}, tracks=" + string.Join(" / ",
            ((JArray)dan["songs"]!).Select(x => $"{x["title"]}({x["ds"]})")));

        // 2. Live Gemini 4 Neon SSE round-trip through real OpenAiClient.ExecuteGeminiToolLoopAsync
        if (string.IsNullOrWhiteSpace(cfgPath) || !File.Exists(cfgPath)) return;

        var cfgRaw = File.ReadAllText(cfgPath);
        var keyMatch = System.Text.RegularExpressions.Regex.Match(cfgRaw, @"(?msi)openai:\s*\r?\n(?:[ \t]+[^\r\n]+\r?\n)*?[ \t]+(?:api_?key|token):\s*['""]?([^\s'""#]+)");
        var epMatch = System.Text.RegularExpressions.Regex.Match(cfgRaw, @"(?msi)openai:\s*\r?\n(?:[ \t]+[^\r\n]+\r?\n)*?[ \t]+(?:endpoint|base_?url):\s*['""]?([^\s'""#]+)");
        if (!keyMatch.Success) Assert.Fail("No openai key found in config");

        var apiKey = keyMatch.Groups[1].Value;
        var endpoint = epMatch.Success ? epMatch.Groups[1].Value : "https://generativelanguage.googleapis.com/v1beta";
        var sseUrl = OpenAiClient.BuildGeminiStreamGenerateContentUrl(endpoint, "gemini-4-neon");
        var tools = host.BuildTools();

        using var handler = new System.Net.Http.SocketsHttpHandler
        {
            ConnectCallback = async (ctx, ct) =>
            {
                var addrs = OpenAiClient.OrderAddressesIpv4First(await System.Net.Dns.GetHostAddressesAsync(ctx.DnsEndPoint.Host, ct));
                var sock = new System.Net.Sockets.Socket(addrs[0].AddressFamily, System.Net.Sockets.SocketType.Stream, System.Net.Sockets.ProtocolType.Tcp) { NoDelay = true };
                await sock.ConnectAsync(addrs[0], ctx.DnsEndPoint.Port, ct);
                return new System.Net.Sockets.NetworkStream(sock, ownsSocket: true);
            }
        };
        using var http = new System.Net.Http.HttpClient(handler) { Timeout = TimeSpan.FromSeconds(45) };

        const string sysPrompt =
            "使用纯文本回复，不要使用 Markdown 格式。你正在 QQ 群中回复消息，常规回答务必简短直接，控制在 1 到 3 句话内；" +
            "涉及舞萌DX具体曲目、社区别名、定数、谱师、物量、全库之最/排行（如绝赞/总物量/BPM最多或最少、拟合最水/最诈称/最难AP）、牌子、段位或称号等事实时，务必直接调用本地舞萌曲库工具查证或全库排序后再作答，切勿凭记忆编造或只凭印象列举候选。";

        foreach (var q in new[]
        {
            "查一下舞萌绝赞数量最多的三首歌",
            "白潘白谱有几个绝赞，谱师是谁，拟合定数是多少？",
            "14.6到14.9里拟合最水的3首歌是啥？"
        })
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            var initReq = OpenAiClient.BuildGeminiRequest(sysPrompt, [new ChatTurn("user", q)], ThinkingMode.Low, enableWebSearch: true, tools);
            var (reply, usage, rounds) = await OpenAiClient.ExecuteGeminiToolLoopAsync(
                initReq,
                tools,
                async (reqObj, ct) =>
                {
                    using var msg = new System.Net.Http.HttpRequestMessage(System.Net.Http.HttpMethod.Post, sseUrl);
                    msg.Headers.Add("x-goog-api-key", apiKey);
                    msg.Content = new System.Net.Http.StringContent(reqObj.ToString(Formatting.None), Encoding.UTF8, "application/json");
                    using var resp = await http.SendAsync(msg, System.Net.Http.HttpCompletionOption.ResponseHeadersRead, ct);
                    resp.EnsureSuccessStatusCode();
                    await using var st = await resp.Content.ReadAsStreamAsync(ct);
                    return await OpenAiClient.ReadGeminiSseTurnAsync(st, ct);
                });
            sw.Stop();
            TestContext.Out.WriteLine($"[LIVE] Q: {q}\n  rounds={rounds}, elapsed={sw.Elapsed.TotalSeconds:F2}s, totalTokens={usage.TotalTokens}\n  A: {reply}");
            Assert.That(rounds, Is.GreaterThanOrEqualTo(1));
            Assert.That(reply, Is.Not.Empty);
            if (q.Contains("绝赞数量最多"))
            {
                Assert.That(reply, Does.Contain("MYTH").IgnoreCase);
                Assert.That(reply, Does.Contain("QUATTUORUX").IgnoreCase);
                Assert.That(reply, Does.Contain("300"));
                Assert.That(reply, Does.Contain("250"));
            }
        }
    }
}
