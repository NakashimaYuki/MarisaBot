using System;
using System.Collections.Generic;
using System.Dynamic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Marisa.BotDriver.DI.Message;
using Marisa.BotDriver.Entity.Message;
using Marisa.BotDriver.Entity.MessageData;
using Marisa.BotDriver.Entity.MessageSender;
using Marisa.Plugin.MaiMaiDx;
using Marisa.Plugin.Shared.MaiMaiDx;
using Marisa.Plugin.Shared.Util;
using Marisa.Plugin.Shared.Util.SongDb;
using Microsoft.Extensions.DependencyInjection;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using NUnit.Framework;

namespace Marisa.Plugin.Test;

[TestFixture]
public class Stage4AiGuideTest
{
    private sealed class FakeTimeProvider(DateTimeOffset startUtc) : TimeProvider
    {
        public DateTimeOffset NowUtc { get; set; } = startUtc;
        public override DateTimeOffset GetUtcNow() => NowUtc;
        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
    }

    private string _tempDir = "";

    [SetUp]
    public void SetUp()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"marisa-s4-ai-guide-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
        MarisaChat.Sessions.Clear();
        MarisaChat.ContextBuffer.Clear();
    }

    [TearDown]
    public void TearDown()
    {
        MarisaChat.Sessions.Clear();
        MarisaChat.ContextBuffer.Clear();
        if (Directory.Exists(_tempDir))
        {
            try { Directory.Delete(_tempDir, recursive: true); } catch { }
        }
    }

    private static MaiMaiSong MakeSong(
        long id,
        string title,
        string type,
        double bpm,
        double[] constants)
    {
        var levels = constants.Select(c =>
        {
            var whole = (int)Math.Floor(c);
            var dec = (int)Math.Round((c - whole) * 10);
            return dec >= 6 ? $"{whole}+" : whole.ToString(CultureInfo.InvariantCulture);
        }).ToArray();

        var obj = new
        {
            id = id.ToString(CultureInfo.InvariantCulture),
            title,
            type,
            ds = constants,
            level = levels,
            charts = constants.Select(_ => new { charter = "TEST", notes = new long[] { 300, 20, 40, 10 } }).ToArray(),
            basic_info = new
            {
                title,
                artist = "Composer",
                genre = "舞萌",
                bpm = (long)Math.Round(bpm),
                release_date = "2025-01-01",
                from = "maimai でらっくす",
                is_new = false
            }
        };

        dynamic dyn = JsonConvert.DeserializeObject<ExpandoObject>(JsonConvert.SerializeObject(obj))!;
        return new MaiMaiSong(dyn);
    }

    private SongDb<MaiMaiSong> CreateFixtureSongDb()
    {
        var aliasPath = Path.Combine(_tempDir, "aliases.tsv");
        File.WriteAllText(aliasPath, "GRÄNDIR\t大风车\tgrandir\nlarva\t毛毛虫\n", Encoding.UTF8);

        return new SongDb<MaiMaiSong>(
            aliasPath,
            Path.Combine(_tempDir, "tmp-aliases.tsv"),
            () =>
            [
                MakeSong(11101, "GRÄNDIR", "DX", 170, [6.0, 9.5, 13.0, 14.3]),
                MakeSong(746, "larva", "SD", 202, [7.0, 9.9, 12.9, 14.8])
            ]);
    }

    /// <summary>
    ///     Builds an isolated local <see cref="Ma2ChartCatalog" /> in <see cref="_tempDir" />
    ///     with a realistic synthetic multi-measure <c>.ma2</c> chart (spin + slides + breaks + ending)
    ///     so tests never depend on or mutate real disk data.
    /// </summary>
    private Ma2ChartCatalog CreateIsolatedMa2Catalog()
    {
        var ma2Root = Path.Combine(_tempDir, "ma2-root");
        var chartsDir = Path.Combine(ma2Root, "charts");
        Directory.CreateDirectory(chartsDir);

        // 24-note chart spanning measures 0..10 @ 170 BPM:
        // - Measures 0..1: warm-up alternating taps
        // - Measures 2..4: clean 1-2-3-4-5-6-7-8 clockwise spin + break + straight/arc slides (2+ semantic panels)
        // - Measures 6..9: ending dense taps + each pairs ("尾杀")
        var ma2 = """
        VERSION	0.00.00	1.04.00
        BPM_DEF	170.000	170.000	170.000	170.000
        MET_DEF	4	4
        RESOLUTION	384
        BPM	0	0	170.000
        MET	0	0	4	4
        NMTAP	0	0	0
        NMTAP	0	192	7
        NMTAP	1	0	1
        NMTAP	1	192	6
        NMTAP	2	0	0
        NMTAP	2	48	1
        NMTAP	2	96	2
        NMTAP	2	144	3
        NMTAP	2	192	4
        NMTAP	2	240	5
        NMTAP	2	288	6
        NMTAP	2	336	7
        BRTAP	3	0	0
        NMTAP	3	96	3
        NMSTR	3	192	0
        NMSI_	3	192	0	96	96	4
        NMTAP	4	0	6
        NMTAP	4	96	1
        NMSTR	4	192	7
        NMSCL	4	192	7	96	96	3
        BRTAP	5	0	2
        BRTAP	5	0	5
        NMTAP	6	0	0
        NMTAP	6	96	7
        NMTAP	6	192	1
        NMTAP	6	288	6
        BRTAP	7	0	2
        BRTAP	7	96	5
        BRTAP	7	192	3
        BRTAP	7	288	4
        NMTAP	8	0	0
        NMTAP	8	0	7
        NMTAP	8	96	1
        NMTAP	8	96	6
        BRTAP	8	192	2
        BRTAP	8	192	5
        BRTAP	8	288	3
        BRTAP	8	288	4
        """;

        File.WriteAllText(Path.Combine(chartsDir, "11101_03.ma2"), ma2, Encoding.UTF8);

        var manifest = new[]
        {
            new
            {
                id = 11101L,
                title = "GRÄNDIR",
                artist = "削除",
                bpm = 170.0,
                isUtage = false,
                charts = new[]
                {
                    new
                    {
                        diffIdx = 3,
                        isEnable = true,
                        file = "charts/11101_03.ma2",
                        level = 14,
                        levelDecimal = 3
                    }
                }
            }
        };

        File.WriteAllText(Path.Combine(ma2Root, "manifest.json"), JsonConvert.SerializeObject(manifest), Encoding.UTF8);
        return new Ma2ChartCatalog(ma2Root);
    }

    private static Message CreateGroupMessage(
        long groupId,
        long senderId,
        string senderName,
        string text,
        long msgId,
        long? quoteId = null)
    {
        var parts = new List<MessageData> { new MessageDataId(msgId, 0) };
        if (quoteId.HasValue)
        {
            parts.Add(new MessageDataOneBotSegment(
                "reply",
                new Dictionary<string, object?> { ["id"] = quoteId.Value },
                MessageDataType.Quote));
        }

        if (!string.IsNullOrEmpty(text))
        {
            parts.Add(new MessageDataText(text));
        }

        var queue = new MessageQueueProvider();
        var sender = new MessageSenderProvider(queue);
        return new Message(new MessageChain(parts.ToArray()), sender)
        {
            Type = MessageType.GroupMessage,
            GroupInfo = new GroupInfo(groupId, "test-group", null),
            Sender = new SenderInfo(senderId, senderName)
        };
    }

    // ─── 1. Slimmed Compiler-First Schema & Gemini v1beta Compliance ───

    [Test]
    public void ToolSchema_Should_Be_Slimmed_CompilerFirst_And_GeminiV1BetaSafe()
    {
        var songDb = CreateFixtureSongDb();
        var catalog = CreateIsolatedMa2Catalog();
        var capture = new MaiMaiChartGuideCapture();
        var tool = MaiMaiChartGuideTool.CreateTool(
            songDb,
            () => catalog,
            capture,
            renderHtmlPngAsync: (_, _, _) => Task.FromResult("RkFLRQ=="));

        Assert.That(tool.Description, Does.Not.Contain("沙盒").And.Not.Contain("短链"));

        var schemaJson = tool.ParametersSchema.ToString(Formatting.None);
        // Legacy manual schema was ~6,300 chars; Stage 4 compiler-first schema must be ~70%+ smaller!
        Assert.That(schemaJson.Length, Is.LessThan(2200), $"Expected slimmed schema (<2200 chars), got {schemaJson.Length}");

        var props = (JObject)tool.ParametersSchema["properties"]!;
        foreach (var expectedKey in new[]
                 {
                     "song_id", "query", "level_index", "passage",
                     "title", "tips", "hand_overrides", "panel_splits",
                     "refine_quoted", "reset_overrides"
                 })
        {
            Assert.That(props[expectedKey], Is.Not.Null, $"Missing primary Stage 4 property: {expectedKey}");
        }

        Assert.That(tool.ParametersSchema["required"], Is.Null, "Compiler-first & refine_quoted paths require no rigid required[] fields");

        // Gemini v1beta rejects any OBJECT node without non-empty properties!
        static void AssertValidGeminiObjectNodes(JToken node, string path)
        {
            if (node is JObject obj)
            {
                if (string.Equals(obj["type"]?.Value<string>(), "OBJECT", StringComparison.OrdinalIgnoreCase))
                {
                    var objProps = obj["properties"] as JObject;
                    Assert.That(objProps, Is.Not.Null.And.Not.Empty, $"Gemini v1beta forbids empty OBJECT at {path}");
                }

                foreach (var prop in obj.Properties())
                {
                    AssertValidGeminiObjectNodes(prop.Value, $"{path}.{prop.Name}");
                }
            }
            else if (node is JArray arr)
            {
                for (var i = 0; i < arr.Count; i++)
                {
                    AssertValidGeminiObjectNodes(arr[i], $"{path}[{i}]");
                }
            }
        }

        AssertValidGeminiObjectNodes(tool.ParametersSchema, "render_maimai_chart_guide.parameters");

        // Also validate pure-text get_maimai_chart_simai schema with new passage & include_hand_order parameters
        var chatTools = new MaiMaiChatTools(songDb, chartCatalog: catalog).BuildTools();
        var simaiTool = chatTools.Single(t => t.Name == "get_maimai_chart_simai");
        var simaiProps = (JObject)simaiTool.ParametersSchema["properties"]!;
        Assert.That(simaiProps["passage"]?["type"]?.Value<string>(), Is.EqualTo("STRING"));
        Assert.That(simaiProps["include_hand_order"]?["type"]?.Value<string>(), Is.EqualTo("BOOLEAN"));
        AssertValidGeminiObjectNodes(simaiTool.ParametersSchema, "get_maimai_chart_simai.parameters");
    }

    // ─── 2. Compiler-First Mode (.ma2 -> MaiPlay.Core 240Hz -> PNG + CompiledState) ───

    [Test]
    public async Task CompilerFirst_Should_Compile_LocalMa2_SolveHands_And_Return_Compact_Facts()
    {
        var songDb = CreateFixtureSongDb();
        var catalog = CreateIsolatedMa2Catalog();
        var capture = new MaiMaiChartGuideCapture();

        string? capturedHtml = null;
        var tool = MaiMaiChartGuideTool.CreateTool(
            songDb,
            () => catalog,
            capture,
            renderHtmlPngAsync: (html, width, scale) =>
            {
                capturedHtml = html;
                Assert.That(width, Is.GreaterThanOrEqualTo(720));
                Assert.That(scale, Is.EqualTo(2.0));
                return Task.FromResult("Q09NUElMRURfUE5H");
            });

        // Invoke with slim compiler-first args (using alias "大风车" + keyword "转圈", zero manual panels!)
        var res = await tool.Handler(JObject.Parse("""
        {
          "query": "大风车",
          "passage": "转圈",
          "tips": ["顺时针转圈按半圈接力，别左右硬交叉"]
        }
        """), CancellationToken.None);

        Assert.That(res["rendered"]?.Value<bool>(), Is.True, res.ToString());
        Assert.That(res["mode"]?.Value<string>(), Is.EqualTo("compiled_ma2"));
        Assert.That(res["songTitle"]?.Value<string>(), Is.EqualTo("GRÄNDIR"));
        Assert.That(res["songId"]?.Value<string>(), Is.EqualTo("11101"));
        Assert.That(res["difficulty"]?.Value<string>(), Is.EqualTo("MASTER"));
        Assert.That(res["verification"]?.Value<string>(), Is.EqualTo("240Hz验证通过"));
        Assert.That(res["confidenceTier"]?.Value<string>(), Is.EqualTo(nameof(Ma2ConfidenceTier.Verified240Hz)));
        Assert.That(res["sandbox_url"], Is.Null);
        Assert.That(res["nextStep"]?.Value<string>(), Does.Not.Contain("沙盒").And.Not.Contain("链接"));

        // Verify compact JSON returns real compiled panels & p1:s1(#1)=key[hand] step descriptors
        var panels = res["panels"] as JArray;
        Assert.That(panels, Is.Not.Null.And.Not.Empty);
        var allStepTokens = panels!
            .SelectMany(p => ((JArray)p["steps"]!).Select(t => t.Value<string>()!))
            .ToList();
        Assert.That(allStepTokens, Is.Not.Empty);
        Assert.That(allStepTokens[0], Does.StartWith("p1:s1(#1)="));
        Assert.That(allStepTokens.Any(s => s.Contains("[L]") || s.Contains("[R]")), Is.True,
            "240Hz MaiPlay.Core solver must assign concrete L/R hands");

        // Verify outcome carries CompiledState and Spec (with zero sandbox residue)
        Assert.That(capture.Succeeded, Is.True);
        var outcome = capture.Outcome!;
        Assert.That(outcome.CompiledState, Is.Not.Null);
        Assert.That(outcome.CompiledState!.Notes.Count, Is.GreaterThanOrEqualTo(8));
        Assert.That(outcome.Spec, Is.Not.Null);

        // Verify rendered HTML includes song metadata and NO sandbox footer
        Assert.That(capturedHtml, Is.Not.Null);
        Assert.That(WebUtility.HtmlDecode(capturedHtml!), Does.Contain("GRÄNDIR"));
        Assert.That(capturedHtml!, Does.Not.Contain("chart-sandbox"));
    }

    // ─── 3. Quoted-Card Local Refinement + BotCardSnapshot Roundtrip (Zero Note Loss!) ───

    [Test]
    public async Task QuotedRefinement_Should_FlipPanel2_PreserveAllNotes_And_Roundtrip_BotCardSnapshot()
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 19, 5, 30, 0, TimeSpan.Zero));
        var cardStore = new BotCardSnapshotStore(timeProvider: clock);
        var scoreCache = new MaiMaiPlayerScoreCache(timeProvider: clock, cardSnapshotStore: cardStore);
        var songDb = CreateFixtureSongDb();
        var catalog = CreateIsolatedMa2Catalog();

        var services = new ServiceCollection();
        services.AddSingleton(songDb);
        using var provider = services.BuildServiceProvider();

        // Turn 1: Compile a multi-panel passage (custom panel split at note #8 guarantees >= 2 panels!)
        var capture1 = new MaiMaiChartGuideCapture();
        var tools1 = MarisaChat.BuildReplyTools(
            provider,
            userId: 500001,
            explicitImages: [],
            recentImages: [],
            drawCapture: new MarisaDrawToolCapture(),
            guideCapture: capture1,
            endpointOverride: "https://generativelanguage.googleapis.com/v1beta",
            chartCatalogProvider: () => catalog,
            renderHtmlPngAsync: (_, _, _) => Task.FromResult("UE5HX1Yx"));

        var guideTool1 = tools1.Single(t => t.Name == MaiMaiChartGuideTool.ToolName);
        var res1 = await guideTool1.Handler(JObject.Parse("""
        {
          "song_id": 11101,
          "level_index": 3,
          "passage": "0:02-0:10",
          "panel_splits": [8]
        }
        """), CancellationToken.None);

        Assert.That(res1["rendered"]?.Value<bool>(), Is.True, res1.ToString());
        Assert.That(capture1.Outcome, Is.Not.Null);
        var outcome1 = capture1.Outcome!;
        var state1 = outcome1.CompiledState!;
        var origNoteCount = state1.Notes.Count;
        Assert.That(outcome1.PanelCount, Is.EqualTo(2));
        Assert.That(origNoteCount, Is.GreaterThan(8));

        var origSlices = MaiMaiChartGuideCompiler.SliceIntoSemanticPanels(state1.Notes, state1.AppliedPanelSplits);
        var origPanel2Hands = origSlices[1].Notes.Select(n => n.EffectiveHand).ToList();
        Assert.That(origPanel2Hands.Any(h => h is "L" or "R"), Is.True);

        // Record BotCardSnapshot via MarisaChat.RecordSentReplyCardSnapshots
        const long groupId = 800101;
        const long guideMsgId = 91001;
        MarisaChat.RecordSentReplyCardSnapshots(
            groupId,
            guideMsgId,
            quotedCardSnapshot: null,
            guideOutcome: outcome1,
            requesterQq: 500001,
            requesterName: "大风车玩家",
            cardSnapshotStore: cardStore,
            timeProvider: clock);

        Assert.That(cardStore.TryGet(groupId, guideMsgId, out var recordedSnap), Is.True);
        Assert.That(recordedSnap.Kind, Is.EqualTo(BotCardKind.MaiMaiChartGuide));
        Assert.That(recordedSnap.Payload, Is.TypeOf<CompiledChartGuideState>());
        Assert.That(recordedSnap.ExtraData?.ContainsKey("sandboxUrl") ?? false, Is.False);
        Assert.That(recordedSnap.ExtraData?.ContainsKey("sandboxShortId") ?? false, Is.False);
        Assert.That(recordedSnap.StructuredSummary, Does.Contain("p1:s1(#1)="));

        // Turn 2: User quotes the guide card ("@魔理沙 把第2盘改成反手，第1盘第1步改左手")
        var quoteMsg = CreateGroupMessage(groupId, 500001, "大风车玩家", "把第2盘改成反手，第1盘第1步改左手", msgId: 91002, quoteId: guideMsgId);
        var built = await MarisaChat.BuildTurnsAsync(
            quoteMsg,
            "把第2盘改成反手，第1盘第1步改左手",
            parentBotMessageId: null,
            provider,
            playerScoreCache: scoreCache,
            cardSnapshotStore: cardStore);

        Assert.That(built.QuotedCardSnapshot, Is.Not.Null);
        Assert.That(built.QuotedCardSnapshot!.Payload, Is.TypeOf<CompiledChartGuideState>());
        Assert.That(built.ExplicitImages, Is.Empty, "命中手序图快照不应重复送压缩图给视觉模型");
        Assert.That(built.Turns[^1].Content, Does.Contain("[引用卡片结构化数据: kind=MaiMaiChartGuide"));
        Assert.That(built.Turns[^1].Content, Does.Contain("p1:s1(#1)="));
        Assert.That(built.Turns[^1].Content, Does.Contain("refine_quoted=true"));

        // Wire quotedCardSnapshot through MarisaChat.BuildReplyTools into render_maimai_chart_guide
        var capture2 = new MaiMaiChartGuideCapture();
        var playerCtx2 = new MaiMaiPlayerContext(
            SenderQq: 500001,
            MentionedQqs: [],
            CurrentUserPrompt: "把第2盘改成反手，第1盘第1步改左手",
            QuotedCardSnapshot: built.QuotedCardSnapshot);

        var tools2 = MarisaChat.BuildReplyTools(
            provider,
            userId: 500001,
            explicitImages: [],
            recentImages: [],
            drawCapture: new MarisaDrawToolCapture(),
            guideCapture: capture2,
            endpointOverride: "https://generativelanguage.googleapis.com/v1beta",
            chartCatalogProvider: () => catalog,
            renderHtmlPngAsync: (_, _, _) => Task.FromResult("UE5HX1Yy"),
            playerContext: playerCtx2);

        var guideTool2 = tools2.Single(t => t.Name == MaiMaiChartGuideTool.ToolName);
        var res2 = await guideTool2.Handler(JObject.Parse("""
        {
          "refine_quoted": true,
          "hand_overrides": {
            "panel:2": "flip",
            "p1:s1": "L"
          },
          "tips": ["第2盘已镜像反手"]
        }
        """), CancellationToken.None);

        Assert.That(res2["rendered"]?.Value<bool>(), Is.True, res2.ToString());
        Assert.That(res2["mode"]?.Value<string>(), Is.EqualTo("refined_quoted"));
        Assert.That(capture2.Outcome, Is.Not.Null);

        var outcome2 = capture2.Outcome!;
        var state2 = outcome2.CompiledState!;
        Assert.That(state2.Notes.Count, Is.EqualTo(origNoteCount), "Quoted refinement MUST preserve 100% of .ma2 notes!");

        // Verify panel 2 hands were flipped L<->R and p1:s1 forced to L
        var newSlices = MaiMaiChartGuideCompiler.SliceIntoSemanticPanels(state2.Notes, state2.AppliedPanelSplits);
        Assert.That(newSlices[0].Notes[0].EffectiveHand, Is.EqualTo("L"));

        var expectedFlippedPanel2 = origPanel2Hands
            .Select(h => h switch { "L" => "R", "R" => "L", _ => h })
            .ToList();
        var actualPanel2Hands = newSlices[1].Notes.Select(n => n.EffectiveHand).ToList();
        Assert.That(actualPanel2Hands, Is.EqualTo(expectedFlippedPanel2));

        // Verify original cached state1 was NOT mutated
        var checkOrigPanel2 = MaiMaiChartGuideCompiler.SliceIntoSemanticPanels(state1.Notes, state1.AppliedPanelSplits)[1]
            .Notes.Select(n => n.EffectiveHand).ToList();
        Assert.That(checkOrigPanel2, Is.EqualTo(origPanel2Hands));

        // Verify implicit auto-refinement when fallback model omits refine_quoted=true but provides hand_overrides array
        var capture3 = new MaiMaiChartGuideCapture();
        var tool3 = MaiMaiChartGuideTool.CreateTool(
            songDb,
            () => catalog,
            capture3,
            renderHtmlPngAsync: (_, _, _) => Task.FromResult("UE5HX1Yz"),
            quotedCardSnapshot: built.QuotedCardSnapshot);

        var res3 = await tool3.Handler(JObject.Parse("""
        {
          "hand_overrides": ["panel:2=flip"]
        }
        """), CancellationToken.None);
        Assert.That(res3["rendered"]?.Value<bool>(), Is.True, res3.ToString());
        Assert.That(res3["mode"]?.Value<string>(), Is.EqualTo("refined_quoted"));
        Assert.That(capture3.Outcome!.CompiledState!.Notes.Count, Is.EqualTo(origNoteCount));

        // Verify follow-up passage switch while quoting a card ("那尾杀呢" without repeating song_id/query)
        var capture4 = new MaiMaiChartGuideCapture();
        var tool4 = MaiMaiChartGuideTool.CreateTool(
            songDb,
            () => catalog,
            capture4,
            renderHtmlPngAsync: (_, _, _) => Task.FromResult("UE5HX1Y0"),
            quotedCardSnapshot: built.QuotedCardSnapshot);

        var res4 = await tool4.Handler(JObject.Parse("""
        {
          "passage": "尾杀"
        }
        """), CancellationToken.None);
        Assert.That(res4["rendered"]?.Value<bool>(), Is.True, res4.ToString());
        Assert.That(res4["mode"]?.Value<string>(), Is.EqualTo("compiled_ma2"));
        Assert.That(res4["songId"]?.Value<string>(), Is.EqualTo("11101"));
    }

    // ─── 4. Non-Gemini Uncoupling, Clean Reply Chain, Dual-Channel SystemPrompt & Legacy Manual Compatibility ───

    [Test]
    public async Task MarisaChat_Should_Mount_GuideTool_On_NonGemini_Format_CleanReplyChain_And_Keep_Legacy_Panels_Compatible()
    {
        var songDb = CreateFixtureSongDb();
        var catalog = CreateIsolatedMa2Catalog();
        var services = new ServiceCollection();
        services.AddSingleton(songDb);
        using var provider = services.BuildServiceProvider();

        // 1. Non-Gemini endpoint with SongDb: render_maimai_chart_guide AND get_maimai_chart_simai ARE mounted, generate_image remains Gemini-only
        var nonGeminiTools = MarisaChat.BuildReplyTools(
            provider,
            userId: 600001,
            explicitImages: [],
            recentImages: [],
            drawCapture: new MarisaDrawToolCapture(),
            guideCapture: new MaiMaiChartGuideCapture(),
            endpointOverride: "https://api.openai.com/v1",
            chartCatalogProvider: () => catalog,
            renderHtmlPngAsync: (_, _, _) => Task.FromResult("T0s="));

        Assert.That(nonGeminiTools.Select(t => t.Name), Does.Contain(MaiMaiChartGuideTool.ToolName));
        Assert.That(nonGeminiTools.Select(t => t.Name), Does.Contain("get_maimai_chart_simai"));
        Assert.That(nonGeminiTools.Select(t => t.Name), Does.Not.Contain("generate_image"));

        // 2. BuildGuideReplyMessageChain attaches ONLY image + optional clean reply (zero sandbox suffix!)
        var outcome = new MaiMaiChartGuideOutcome("iVBORw0KGgo=", "GRÄNDIR · 转圈手序", 2, 16, 2);

        var chainWithReply = MarisaChat.BuildGuideReplyMessageChain(outcome, "前四键右手扫，后四键左手接。");
        Assert.That(chainWithReply.Messages.Count, Is.EqualTo(2));
        Assert.That(chainWithReply.Messages[0], Is.InstanceOf<MessageDataImage>());
        var text1 = ((MessageDataText)chainWithReply.Messages[1]).Text.ToString();
        Assert.That(text1, Is.EqualTo("\n前四键右手扫，后四键左手接。"));
        Assert.That(text1, Does.Not.Contain("动态慢放沙盒"));

        // Empty LLM text attaches ONLY the image
        var chainNoReply = MarisaChat.BuildGuideReplyMessageChain(outcome, "   ");
        Assert.That(chainNoReply.Messages.Count, Is.EqualTo(1));
        Assert.That(chainNoReply.Messages[0], Is.InstanceOf<MessageDataImage>());

        // SystemPrompt documents BOTH channels cleanly with zero sandbox/link wording
        Assert.That(MarisaChat.SystemPrompt, Does.Contain("get_maimai_chart_simai"));
        Assert.That(MarisaChat.SystemPrompt, Does.Contain("handOrderAnalysis"));
        Assert.That(MarisaChat.SystemPrompt, Does.Contain("render_maimai_chart_guide"));
        Assert.That(MarisaChat.SystemPrompt, Does.Contain("refine_quoted=true"));
        Assert.That(MarisaChat.SystemPrompt, Does.Not.Contain("沙盒"));
        Assert.That(MarisaChat.SystemPrompt, Does.Not.Contain("复述链接"));

        // 3. Legacy manual `panels` path remains 100% compatible
        var manualCapture = new MaiMaiChartGuideCapture();
        var manualTool = MaiMaiChartGuideTool.CreateTool(
            songDb,
            () => catalog,
            manualCapture,
            renderHtmlPngAsync: (_, _, _) => Task.FromResult("TUFOVUFM"));

        var manualRes = await manualTool.Handler(JObject.Parse("""
        {
          "title": "larva · 等号防蹭",
          "song_id": 746,
          "panels": [
            {
              "title": "先拍后划",
              "steps": [
                { "key": "3b", "order": 1, "hand": "L" },
                { "key": "7b", "order": 1, "hand": "R" }
              ],
              "slides": [
                { "notation": "3b-6[16:1]", "hand": "L", "order": 1 }
              ]
            }
          ]
        }
        """), CancellationToken.None);

        Assert.That(manualRes["rendered"]?.Value<bool>(), Is.True);
        Assert.That(manualRes["mode"]?.Value<string>(), Is.EqualTo("manual"));
        Assert.That(manualCapture.Outcome?.Spec, Is.Not.Null);

        // Quoting a legacy manual card with Spec payload also supports refine_quoted hand flips!
        var legacySnap = MaiMaiChartGuideTool.BuildCardSnapshot(manualCapture.Outcome!, 600001, "老玩家", DateTimeOffset.UtcNow);
        Assert.That(legacySnap.Payload, Is.TypeOf<MaiMaiChartGuideSpec>());

        var refinedManualCapture = new MaiMaiChartGuideCapture();
        var refinedManualTool = MaiMaiChartGuideTool.CreateTool(
            songDb,
            () => catalog,
            refinedManualCapture,
            renderHtmlPngAsync: (_, _, _) => Task.FromResult("TUFOVUFMX1Yy"),
            quotedCardSnapshot: legacySnap);

        var refinedManualRes = await refinedManualTool.Handler(JObject.Parse("""
        {
          "refine_quoted": true,
          "hand_overrides": ["panel:1=flip"]
        }
        """), CancellationToken.None);

        Assert.That(refinedManualRes["rendered"]?.Value<bool>(), Is.True);
        Assert.That(refinedManualCapture.Outcome!.Spec!.Panels[0].Steps[0].Hand, Is.EqualTo("R"));
        Assert.That(refinedManualCapture.Outcome.Spec.Panels[0].Steps[1].Hand, Is.EqualTo("L"));
        Assert.That(refinedManualCapture.Outcome.Spec.Panels[0].Slides[0].Hand, Is.EqualTo("R"));
    }

    // ─── 5. Resilience: Missing .ma2, Throwing Renderer Preserves Solved Panels, Timeout Fallback & Override Parsing ───

    [Test]
    public async Task CompilerFirst_Should_Degrade_Gracefully_On_MissingMa2_RendererFailure_And_Timeout()
    {
        var songDb = CreateFixtureSongDb();
        var catalog = CreateIsolatedMa2Catalog();

        // 1. Missing local .ma2 for larva (746 not in isolated catalog) -> clean error, no crash
        var missingCapture = new MaiMaiChartGuideCapture();
        var missingTool = MaiMaiChartGuideTool.CreateTool(
            songDb,
            () => catalog,
            missingCapture,
            renderHtmlPngAsync: (_, _, _) => Task.FromResult("UE5H"));

        var missingRes = await missingTool.Handler(JObject.Parse("""{"song_id": 746, "passage": "防蹭"}"""), CancellationToken.None);
        Assert.That(missingRes["rendered"]?.Value<bool>(), Is.False);
        Assert.That(missingRes["hasLocalMa2"]?.Value<bool>(), Is.False);
        Assert.That(missingCapture.Succeeded, Is.False);

        // 2. Renderer throws after compile -> still returns solved panels cleanly without sandbox residue!
        var boomCapture = new MaiMaiChartGuideCapture();
        var boomTool = MaiMaiChartGuideTool.CreateTool(
            songDb,
            () => catalog,
            boomCapture,
            renderHtmlPngAsync: (_, _, _) => throw new TimeoutException("chrome crashed"));

        var boomRes = await boomTool.Handler(JObject.Parse("""{"song_id": 11101, "passage": "转圈"}"""), CancellationToken.None);
        Assert.That(boomRes["rendered"]?.Value<bool>(), Is.False);
        Assert.That(boomRes["error"]?.Value<string>(), Does.Contain("chrome crashed").And.Not.Contain("sandbox_url"));
        Assert.That(boomRes["sandbox_url"], Is.Null);
        Assert.That(boomRes["panels"], Is.Not.Null.And.Not.Empty);
        Assert.That(boomCapture.Succeeded, Is.False);

        // 3. Solver timeout -> honest LosslessTimelineOnly fallback with honestyNote (zero sandbox mention)
        var timeoutCapture = new MaiMaiChartGuideCapture();
        var timeoutTool = MaiMaiChartGuideTool.CreateTool(
            songDb,
            () => catalog,
            timeoutCapture,
            renderHtmlPngAsync: (_, _, _) => Task.FromResult("TE9TU0xFU1M="),
            solveOptions: new Ma2SolveOptions
            {
                Timeout = TimeSpan.FromMilliseconds(80),
                CustomPlanner = (_, _, ct) =>
                {
                    ct.WaitHandle.WaitOne(TimeSpan.FromSeconds(3));
                    ct.ThrowIfCancellationRequested();
                    throw new TimeoutException("slow");
                }
            });

        var timeoutRes = await timeoutTool.Handler(JObject.Parse("""{"song_id": 11101, "passage": "转圈"}"""), CancellationToken.None);
        Assert.That(timeoutRes["rendered"]?.Value<bool>(), Is.True);
        Assert.That(timeoutRes["verification"]?.Value<string>(), Is.EqualTo("无损真谱时间轴"));
        Assert.That(timeoutRes["honestyNote"]?.Value<string>(), Does.Contain("无损真谱时间轴").And.Not.Contain("沙盒"));
        Assert.That(timeoutCapture.Outcome?.CompiledState?.ConfidenceTier, Is.EqualTo(Ma2ConfidenceTier.LosslessTimelineOnly));

        // 4. ParseHandOverrides accepts JObject, JArray strings, JArray objects, and raw string formats
        var fromObj = MaiMaiChartGuideTool.ParseHandOverrides(JObject.Parse("""{"p2:s1":"L","panel:2":"flip"}"""));
        Assert.That(fromObj["p2:s1"], Is.EqualTo("L"));
        Assert.That(fromObj["panel:2"], Is.EqualTo("flip"));

        var fromArr = MaiMaiChartGuideTool.ParseHandOverrides(JArray.Parse("""["p2:s1=L","panel:2->flip","all:flip"]"""));
        Assert.That(fromArr["p2:s1"], Is.EqualTo("L"));
        Assert.That(fromArr["panel:2"], Is.EqualTo("flip"));
        Assert.That(fromArr["all:flip"], Is.EqualTo("flip"));

        var fromObjArr = MaiMaiChartGuideTool.ParseHandOverrides(JArray.Parse("""[{"target":"p1:s2","hand":"R"}]"""));
        Assert.That(fromObjArr["p1:s2"], Is.EqualTo("R"));
    }

    // ─── 6. Pure-Text @魔理沙 Channel: get_maimai_chart_simai + 240Hz handOrderAnalysis ───

    [Test]
    public async Task PureTextChartSimai_WithPassage_Should_Return_240Hz_HandOrderAnalysis_Timestamps_Slides_And_AlignedSimai()
    {
        var songDb = CreateFixtureSongDb();
        var catalog = CreateIsolatedMa2Catalog();
        var services = new ServiceCollection();
        services.AddSingleton(songDb);
        using var provider = services.BuildServiceProvider();

        // Wire through MarisaChat.BuildReplyTools to verify live @魔理沙 pure-text channel integration
        var tools = MarisaChat.BuildReplyTools(
            provider,
            userId: 700001,
            explicitImages: [],
            recentImages: [],
            drawCapture: new MarisaDrawToolCapture(),
            guideCapture: new MaiMaiChartGuideCapture(),
            endpointOverride: "https://generativelanguage.googleapis.com/v1beta",
            chartCatalogProvider: () => catalog);

        var simaiTool = tools.Single(t => t.Name == "get_maimai_chart_simai");

        // 1. Keyword passage ("转圈") -> solved 240Hz L/R hand orders + aligned simai + exact timestamps
        var spinRes = await simaiTool.Handler(JObject.Parse("""
        {
          "query": "大风车",
          "passage": "转圈"
        }
        """), CancellationToken.None);

        Assert.That(spinRes["found"]?.Value<bool>(), Is.True, spinRes.ToString());
        Assert.That(spinRes["songId"]?.Value<long>(), Is.EqualTo(11101));
        Assert.That(spinRes["sliceInfo"]?.Value<string>(), Does.Contain("passage '转圈'"));
        Assert.That(((JArray)spinRes["simai"]!).Count, Is.GreaterThan(0));

        var analysis = spinRes["handOrderAnalysis"] as JObject;
        Assert.That(analysis, Is.Not.Null, "Pure-text passage query must attach 240Hz handOrderAnalysis");
        Assert.That(analysis!["verification"]?.Value<string>(), Is.EqualTo("240Hz验证通过"));
        Assert.That(analysis["confidenceTier"]?.Value<string>(), Is.EqualTo(nameof(Ma2ConfidenceTier.Verified240Hz)));
        Assert.That(analysis["solverBadge"]?.Value<string>(), Is.Not.Null.And.Not.Empty);
        Assert.That(analysis["gapCount"]?.Value<int>(), Is.EqualTo(0));
        Assert.That(analysis["solvedNoteCount"]?.Value<int>(), Is.GreaterThanOrEqualTo(8));
        Assert.That(analysis["totalTargetNotes"]?.Value<int>(), Is.EqualTo(analysis["solvedNoteCount"]?.Value<int>()));
        Assert.That(analysis["localBpm"]?.Value<double>(), Is.EqualTo(170.0).Within(0.1));
        Assert.That(analysis["passageRange"]?.Value<string>(), Is.Not.Null.And.Not.Empty);
        Assert.That(analysis["techniqueTags"], Is.InstanceOf<JArray>());
        Assert.That(analysis["honestyNote"], Is.Null);

        var panels = analysis["panels"] as JArray;
        Assert.That(panels, Is.Not.Null.And.Not.Empty);
        var stepTokens = panels!
            .SelectMany(p => ((JArray)p["steps"]!).Select(t => t.Value<string>()!))
            .ToList();
        Assert.That(stepTokens, Is.Not.Empty);
        Assert.That(stepTokens[0], Does.Contain("p1:s1(#1)@"));
        Assert.That(stepTokens.Any(s => s.Contains("[L]") || s.Contains("[R]")), Is.True,
            "Pure-text handOrderAnalysis must expose real 240Hz solved L/R hands");

        // 2. Time range passage spanning slides ("0:03-0:08" covers bars 2..5 including NMSI_ and NMSCL slides)
        var slideRes = await simaiTool.Handler(JObject.Parse("""
        {
          "song_id": 11101,
          "level_index": 3,
          "passage": "0:03-0:08"
        }
        """), CancellationToken.None);

        Assert.That(slideRes["found"]?.Value<bool>(), Is.True, slideRes.ToString());
        var slideAnalysis = slideRes["handOrderAnalysis"] as JObject;
        Assert.That(slideAnalysis, Is.Not.Null);
        var slides = slideAnalysis!["slides"] as JArray;
        Assert.That(slides, Is.Not.Null.And.Count.GreaterThanOrEqualTo(2), "Passage 0:03-0:08 must include the 2 slides from bars 3-4");
        foreach (JObject sl in slides!)
        {
            Assert.That(sl["notation"]?.Value<string>(), Is.Not.Null.And.Not.Empty);
            Assert.That(sl["time"]?.Value<string>(), Does.Match(@"^\d+:\d{2}(?:\.\d)?$"));
            Assert.That(sl["headHand"]?.Value<string>(), Is.AnyOf("L", "R"));
            Assert.That(sl["slideHand"]?.Value<string>(), Is.AnyOf("L", "R"));
            Assert.That(sl["waitMs"]?.Value<double>(), Is.GreaterThan(0));
            Assert.That(sl["shootMs"]?.Value<double>(), Is.GreaterThan(0));
        }

        // 3. Explicit include_hand_order=false skips 240Hz solving while STILL aligning simai bars to passage
        var noSolveRes = await simaiTool.Handler(JObject.Parse("""
        {
          "song_id": 11101,
          "level_index": 3,
          "passage": "0:03-0:08",
          "include_hand_order": false
        }
        """), CancellationToken.None);

        Assert.That(noSolveRes["found"]?.Value<bool>(), Is.True);
        Assert.That(noSolveRes["handOrderAnalysis"], Is.Null);
        Assert.That(noSolveRes["sliceInfo"]?.Value<string>(), Does.Contain("passage '0:03-0:08'"));
        Assert.That(((JArray)noSolveRes["simai"]!).Count, Is.GreaterThan(0));
    }

    [Test]
    public async Task PureTextChartSimai_Should_Degrade_Honestly_On_SolverTimeout_Without_Hallucinating_Hands()
    {
        var songDb = CreateFixtureSongDb();
        var catalog = CreateIsolatedMa2Catalog();
        var services = new ServiceCollection();
        services.AddSingleton(songDb);
        using var provider = services.BuildServiceProvider();

        var slowSolveOptions = new Ma2SolveOptions
        {
            Timeout = TimeSpan.FromMilliseconds(80),
            CustomPlanner = (_, _, ct) =>
            {
                ct.WaitHandle.WaitOne(TimeSpan.FromSeconds(3));
                ct.ThrowIfCancellationRequested();
                throw new TimeoutException("forced timeout");
            }
        };

        var tools = MarisaChat.BuildReplyTools(
            provider,
            userId: 700002,
            explicitImages: [],
            recentImages: [],
            drawCapture: new MarisaDrawToolCapture(),
            guideCapture: new MaiMaiChartGuideCapture(),
            endpointOverride: "https://generativelanguage.googleapis.com/v1beta",
            chartCatalogProvider: () => catalog,
            chartSolveOptions: slowSolveOptions);

        var simaiTool = tools.Single(t => t.Name == "get_maimai_chart_simai");
        var res = await simaiTool.Handler(JObject.Parse("""
        {
          "song_id": 11101,
          "level_index": 3,
          "passage": "转圈"
        }
        """), CancellationToken.None);

        Assert.That(res["found"]?.Value<bool>(), Is.True, res.ToString());
        Assert.That(((JArray)res["simai"]!).Count, Is.GreaterThan(0), "Raw simai must still be returned on solver timeout");

        var analysis = res["handOrderAnalysis"] as JObject;
        Assert.That(analysis, Is.Not.Null);
        Assert.That(analysis!["verification"]?.Value<string>(), Is.EqualTo("无损真谱时间轴"));
        Assert.That(analysis["confidenceTier"]?.Value<string>(), Is.EqualTo(nameof(Ma2ConfidenceTier.LosslessTimelineOnly)));
        Assert.That(analysis["honestyNote"]?.Value<string>(), Does.Contain("严禁瞎编未验证手序"));

        var stepTokens = ((JArray)analysis["panels"]!)
            .SelectMany(p => ((JArray)p["steps"]!).Select(t => t.Value<string>()!))
            .ToList();
        Assert.That(stepTokens, Is.Not.Empty);
        Assert.That(stepTokens.Any(s => s.Contains("[L]") || s.Contains("[R]")), Is.False,
            "On timeout/LosslessTimelineOnly, pure-text handOrderAnalysis must NOT fabricate L/R hands");
        Assert.That(stepTokens.All(s => s.Contains("[留白]") || s.StartsWith("...(+")), Is.True);
    }
}
