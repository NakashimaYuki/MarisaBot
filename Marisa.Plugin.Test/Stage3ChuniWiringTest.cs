using System;
using System.Collections.Generic;
using System.Dynamic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Marisa.BotDriver;
using Marisa.BotDriver.DI;
using Marisa.BotDriver.DI.Message;
using Marisa.BotDriver.Entity.Message;
using Marisa.BotDriver.Entity.MessageData;
using Marisa.BotDriver.Entity.MessageSender;
using Marisa.BotDriver.Plugin;
using Marisa.Configuration;
using Marisa.Plugin.Chunithm;
using Marisa.Plugin.Shared.Chunithm;
using Marisa.Plugin.Shared.Chunithm.DataFetcher;
using Marisa.Plugin.Shared.Dialog;
using Marisa.Plugin.Shared.Util;
using Marisa.Plugin.Shared.Util.SongDb;
using Microsoft.Extensions.DependencyInjection;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using ChunithmPlugin = Marisa.Plugin.Chunithm.Chunithm;

namespace Marisa.Plugin.Test;

[TestFixture]
[NonParallelizable]
public class Stage3ChuniWiringTest
{
    private static readonly FieldInfo[] DispatcherCaches =
    [
        typeof(MessageDispatcher).GetField("_plugins", BindingFlags.Static | BindingFlags.NonPublic)!,
        typeof(MessageDispatcher).GetField("_commands", BindingFlags.Static | BindingFlags.NonPublic)!,
        typeof(MessageDispatcher).GetField("_subCommands", BindingFlags.Static | BindingFlags.NonPublic)!
    ];

    private string _testRoot = null!;
    private string _sourceConfig = null!;
    private object?[] _savedDispatcherCaches = null!;
    private bool _savedDisableWebApi;

    [SetUp]
    public void SetUp()
    {
        _testRoot = Path.Combine(Path.GetTempPath(), nameof(Stage3ChuniWiringTest), Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_testRoot);
        _sourceConfig = Path.GetFullPath(Path.Combine(TestContext.CurrentContext.TestDirectory, "../../../..", "Marisa.StartUp/config.yaml"));
        _savedDispatcherCaches = DispatcherCaches.Select(f => f.GetValue(null)).ToArray();
        _savedDisableWebApi = WebApi.DisableWebApi;
        WebApi.DisableWebApi = true;

        WriteIsolatedConfig();
    }

    [TearDown]
    public void TearDown()
    {
        WebApi.DisableWebApi = _savedDisableWebApi;
        BotCardSnapshotStore.Default.Clear();

        for (var i = 0; i < DispatcherCaches.Length; i++)
            DispatcherCaches[i].SetValue(null, _savedDispatcherCaches[i]);

        ConfigurationManager.SetConfigFilePath(_sourceConfig);
        if (Directory.Exists(_testRoot))
        {
            try { Directory.Delete(_testRoot, true); } catch { }
        }
    }

    #region 1. chu op howto Routing, Payload & Snapshot

    [Test]
    public void ChuOpHowTo_RoutesCleanly_WithoutHijackingExistingOpSubcommands()
    {
        var catalog = CreateTestCatalog();
        var plugin = CreatePlugin(catalog, out _, out _);
        using var harness = CreateHarness(plugin);
        const long qq = 300001;
        const long groupId = 400001;

        var howtoMethods = DispatchMethodNames(harness, "chu op howto", qq, groupId);
        var howtoUserMethods = DispatchMethodNames(harness, "chu op howto alice", qq, groupId);
        var howtoCnMethods = DispatchMethodNames(harness, "chu op 推进", qq, groupId);
        var howtoPlateMethods = DispatchMethodNames(harness, "chu op 底板", qq, groupId);

        var opRootMethods = DispatchMethodNames(harness, "chu op", qq, groupId);
        var opLvMethods = DispatchMethodNames(harness, "chu op lv 13-14+", qq, groupId);
        var opVMethods = DispatchMethodNames(harness, "chu op v", qq, groupId);
        var opVerMethods = DispatchMethodNames(harness, "chu op ver", qq, groupId);
        var opGMethods = DispatchMethodNames(harness, "chu op g", qq, groupId);
        var opBMethods = DispatchMethodNames(harness, "chu op b 14.5-15.0", qq, groupId);
        var opBorderMethods = DispatchMethodNames(harness, "chu op border", qq, groupId);

        Assert.Multiple(() =>
        {
            Assert.That(howtoMethods, Is.EqualTo(new[] { "ChuOpHowTo" }));
            Assert.That(howtoUserMethods, Is.EqualTo(new[] { "ChuOpHowTo" }));
            Assert.That(howtoCnMethods, Is.EqualTo(new[] { "ChuOpHowTo" }));
            Assert.That(howtoPlateMethods, Is.EqualTo(new[] { "ChuOpHowTo" }));

            Assert.That(opRootMethods, Is.EqualTo(new[] { "ChuOp" }));
            Assert.That(opLvMethods, Is.EqualTo(new[] { "ChuOpLevel" }));
            Assert.That(opVMethods, Is.EqualTo(new[] { "ChuOpVersion" }));
            Assert.That(opVerMethods, Is.EqualTo(new[] { "ChuOpVersion" }));
            Assert.That(opGMethods, Is.EqualTo(new[] { "ChuOpGenre" }));
            Assert.That(opBMethods, Is.EqualTo(new[] { "ChuOpBase" }));
            Assert.That(opBorderMethods, Is.EqualTo(new[] { "ChuOpBorder" }));
        });
    }

    [Test]
    public async Task ChuOpHowTo_EndToEnd_RendersAndRecordsBotCardSnapshot_WithZeroEmojiAcks()
    {
        var catalog = CreateTestCatalog();
        var plugin = CreatePlugin(catalog, out var cardStore, out _);
        const long qq = 300002;
        const long groupId = 400002;

        var scores = new Dictionary<(long Id, int LevelIdx), ChunithmScore>
        {
            [(101, 3)] = MakeScore(catalog[0], 3, 1_009_500, "alljustice"),
            [(101, 4)] = MakeScore(catalog[0], 4, 985_000, ""),
            [(102, 3)] = MakeScore(catalog[1], 3, 1_010_000, "alljusticecritical"),
            [(103, 3)] = MakeScore(catalog[2], 3, 1_008_000, "fullcombo"),
            [(104, 3)] = MakeScore(catalog[3], 3, 1_007_800, "fullcombo")
        };

        var b50Scores = Enumerable.Range(0, 30).Select(_ => MakeScore(catalog[0], 3, 1_009_500, "alljustice")).ToArray();
        var n20Scores = Enumerable.Range(0, 20).Select(_ => MakeScore(catalog[1], 3, 1_010_000, "alljusticecritical")).ToArray();
        var rating = new ChunithmRating
        {
            Username = "Kirisame",
            DataSource = "Lxns",
            IsB50 = true,
            Records = new Records { Best = b50Scores, Recent = n20Scores }
        };

        var fetcher = new FakeChunithmDataFetcher(plugin.SongDb, catalog, rating, scores);
        SetResolvePlayer(plugin, (_, _) => new ResolvedPlayer(qq, null, true, fetcher));

        await using var harness = CreateHarness(plugin);
        await harness.DispatchAsync(CreateMessage(harness.Sender, "chu op howto", qq, groupId));

        Assert.Multiple(() =>
        {
            Assert.That(harness.Sent, Has.Count.EqualTo(1));
            Assert.That(harness.Sent[0].MessageChain.Messages.OfType<MessageDataImage>().Count(), Is.EqualTo(1));
            Assert.That(harness.Driver.EmojiCalls, Is.Empty, "Native chu commands must never emit emoji ack");

            Assert.That(cardStore.TryGet(groupId, harness.SentIds[0], out var card), Is.True);
            Assert.That(card.Kind, Is.EqualTo(BotCardKind.ChunithmOp));
            Assert.That(card.OwnerQq, Is.EqualTo(qq));
            Assert.That(card.OwnerName, Is.EqualTo("Kirisame"));
            Assert.That(card.StructuredSummary, Does.Contain("当前 OP:"));
            Assert.That(card.StructuredSummary, Does.Contain("下一目标:"));
            Assert.That(card.StructuredSummary, Does.Contain("成绩提升需求:"));
        });

        // Verify OpHowTo payload contract for OpHowTo.vue
        var report = ChunithmOpHowTo.Analyze(catalog, scores, rating.Rating);
        var payload = ChunithmDraw.BuildOpHowToPayload("Kirisame", report, qq, "Lxns");
        Assert.Multiple(() =>
        {
            Assert.That((string?)payload["nickname"], Is.EqualTo("Kirisame"));
            Assert.That((long?)payload["qq"], Is.EqualTo(qq));
            Assert.That((string?)payload["dataSource"], Is.EqualTo("Lxns"));
            Assert.That((int?)payload["totalMuCharts"], Is.EqualTo(report.TotalMuCharts));
            Assert.That((int?)payload["totalOpSongs"], Is.EqualTo(report.ActiveSongCount));
            Assert.That(payload["rankCounts"]?["ajc"]?.Value<int>(), Is.EqualTo(report.RankCounts.Ajc));
            Assert.That(payload["achievedTiers"], Is.InstanceOf<JArray>());
            Assert.That(payload["nextTier"]?["tier"]?["key"]?.Value<string>(), Is.Not.Null.And.Not.Empty);
            Assert.That(payload["nextTier"]?["sampleMissingCharts"], Is.InstanceOf<JArray>());
            Assert.That(payload["remainingUnachievedTiers"], Is.InstanceOf<JArray>());
        });
    }

    #endregion

    #region 2. Free-Filter B50 (chu [条件...] b50 / b30)

    [TestCase("chu sss+ b50", "FreeFilteredBest")]
    [TestCase("chu ult 14+ b50", "FreeFilteredBest")]
    [TestCase("chu aj b50", "FreeFilteredBest")]
    [TestCase("chu verse b50", "FreeFilteredBest")]
    [TestCase("chu mas 14.5-15.0 sss b30", "FreeFilteredBest")]
    [TestCase("chu 术力口 fc b50", "FreeFilteredBest")]
    [TestCase("chu ult 14+ b50 alice", "FreeFilteredBest")]
    [TestCase("chu b50", "B50")]
    [TestCase("chu b30", "B30")]
    [TestCase("chu b50 alice", "B50")]
    [TestCase("chu b50 sum", "B50Sum")]
    [TestCase("chu b30 sum", "B30Sum")]
    [TestCase("chu aj50", "Aj50")]
    [TestCase("chu aj30", "Aj30")]
    [TestCase("chu ajc50", "Ajc50")]
    [TestCase("chu ajc30", "Ajc30")]
    [TestCase("chu op b50", "ChuOpBase")]
    [TestCase("chu info test b50", "SongInfo")]
    public void FreeFilteredBest_Routing_HasZeroCollisionWithExistingCommands(string input, string expectedMethod)
    {
        var catalog = CreateTestCatalog();
        var plugin = CreatePlugin(catalog, out _, out _);
        using var harness = CreateHarness(plugin);

        var methods = DispatchMethodNames(harness, input, 300003, 400003);
        Assert.That(methods, Is.EqualTo(new[] { expectedMethod }), $"Input: {input}");
    }

    [Test]
    public async Task FreeFilteredBest_ParsesFiltersCorrectly_MergesSingleVersionAndRecordsSnapshot()
    {
        var catalog = CreateTestCatalog();
        var plugin = CreatePlugin(catalog, out var cardStore, out _);
        SetInternalProp(plugin, "FetchLatestVersionsOverride", new Func<Task<HashSet<string>>>(() => Task.FromResult(new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            DataFetcher.NormalizeVersion("CHUNITHM X-VERSE")
        })));

        // 1. Verify predicate behavior for ult 14+ b50, sss+ b50, aj b50, verse b50 (includes both MAS & ULT!)
        var allScores = new Dictionary<(long Id, int LevelIdx), ChunithmScore>
        {
            [(101, 3)] = MakeScore(catalog[0], 3, 1_009_200, "alljustice"),          // VERSE, VOCALOID, MAS 14.6 (14+)
            [(101, 4)] = MakeScore(catalog[0], 4, 1_008_000, "fullcombo"),           // VERSE, VOCALOID, ULT 15.1 (15)
            [(102, 3)] = MakeScore(catalog[1], 3, 1_010_000, "alljusticecritical"),  // X-VERSE, ORIGINAL, MAS 14.8 (14+)
            [(103, 3)] = MakeScore(catalog[2], 3, 1_006_000, ""),                    // VERSE, ORIGINAL, MAS 14.3 (14)
            [(104, 4)] = MakeScore(catalog[3], 4, 1_009_500, "alljustice")           // LUMINOUS, 东方, ULT 14.7 (14+)
        };

        Assert.That(ChunithmPlugin.TryParseFreeFilteredBest("ult 14+ b50".AsMemory(), catalog, out var ult14p), Is.True);
        var ult14pPred = ChunithmPlugin.BuildFreeFilteredBestPredicate(ult14p!, catalog);
        var ult14pIds = allScores.Values.Where(ult14pPred).Select(s => (s.Id, s.LevelIndex)).ToArray();

        Assert.That(ChunithmPlugin.TryParseFreeFilteredBest("sss+ b50".AsMemory(), catalog, out var ssspQ), Is.True);
        var ssspPred = ChunithmPlugin.BuildFreeFilteredBestPredicate(ssspQ!, catalog);
        var ssspIds = allScores.Values.Where(ssspPred).Select(s => (s.Id, s.LevelIndex)).ToArray();

        Assert.That(ChunithmPlugin.TryParseFreeFilteredBest("verse b50".AsMemory(), catalog, out var verseQ), Is.True);
        var versePred = ChunithmPlugin.BuildFreeFilteredBestPredicate(verseQ!, catalog);
        var verseIds = allScores.Values.Where(versePred).Select(s => (s.Id, s.LevelIndex)).ToArray();

        Assert.Multiple(() =>
        {
            Assert.That(ult14pIds, Is.EqualTo(new[] { (104L, 4L) }), "ult 14+ must match only ULTIMA 14+");
            Assert.That(ssspIds, Is.EquivalentTo(new[] { (101L, 3L), (102L, 3L), (104L, 4L) }), "sss+ must match >= 1,009,000");
            Assert.That(verseIds, Is.EquivalentTo(new[] { (101L, 3L), (101L, 4L), (103L, 3L) }), "verse b50 without diff must include both MAS & ULT");
        });

        // 2. End-to-end dispatch of `chu verse b50` (single-side version) and verify BotCardSnapshot
        var baseRating = new ChunithmRating
        {
            Username = "Reimu",
            DataSource = "DivingFish",
            IsB50 = true,
            Records = new Records { Best = [allScores[(101, 3)]], Recent = [allScores[(102, 3)]] }
        };
        var fetcher = new FakeChunithmDataFetcher(plugin.SongDb, catalog, baseRating, allScores);
        ResolvedPlayer? capturedPlayer = null;
        SetResolvePlayer(plugin, (msg, allowUser) =>
        {
            Assert.That(allowUser, Is.False, "Filter tokens must not be treated as DivingFish username");
            Assert.That(msg.Command.ToString(), Is.Empty);
            capturedPlayer = new ResolvedPlayer(300004, null, true, fetcher);
            return capturedPlayer;
        });

        await using var harness = CreateHarness(plugin);
        await harness.DispatchAsync(CreateMessage(harness.Sender, "chu verse b50", 300004, 400004));

        Assert.Multiple(() =>
        {
            Assert.That(capturedPlayer, Is.Not.Null);
            Assert.That(harness.Sent, Has.Count.EqualTo(1));
            Assert.That(harness.Driver.EmojiCalls, Is.Empty);
            Assert.That(cardStore.TryGet(400004, harness.SentIds[0], out var card), Is.True);
            Assert.That(card.Kind, Is.EqualTo(BotCardKind.ChunithmB50));
            Assert.That(card.Title, Does.Contain("CHUNITHM VERSE"));
            Assert.That(card.StructuredSummary, Does.Contain("3首"));
        });
    }

    #endregion

    #region 3. One-Line chu sum (No Hijacking, Full-List Render, BotCardSnapshot)

    [TestCase("chu sum lv 14+", "SummaryLevel")]
    [TestCase("chu sum lv 14+ --!aj", "SummaryLevel")]
    [TestCase("chu sum v", "SummaryVersion")]
    [TestCase("chu sum ver", "SummaryVersion")]
    [TestCase("chu sum ver verse 术力口 --!aj", "SummaryVersion")]
    [TestCase("chu sum g", "SummaryGenre")]
    [TestCase("chu sum g ORIGINAL", "SummaryGenre")]
    [TestCase("chu sum b 14.5", "SummaryBase")]
    [TestCase("chu sum op", "SummaryOverPower")]
    [TestCase("chu sum 14+ --!sss+", "Summary")]
    [TestCase("chu sum verse 术力口 --!aj", "Summary")]
    [TestCase("chu sum bas 10", "Summary")]
    public void OneLineSummary_Routing_PreservesExistingSubcommandsAndWordBoundaries(string input, string expectedMethod)
    {
        var catalog = CreateTestCatalog();
        var plugin = CreatePlugin(catalog, out _, out _);
        using var harness = CreateHarness(plugin);

        var methods = DispatchMethodNames(harness, input, 300005, 400005);
        Assert.That(methods, Is.EqualTo(new[] { expectedMethod }), $"Input: {input}");
    }

    [Test]
    public async Task OneLineSummary_ParsesFiltersRendersFullListAndRecordsSnapshot_WhileKeepingVersionDialog()
    {
        var catalog = CreateTestCatalog();
        var plugin = CreatePlugin(catalog, out var cardStore, out _);
        const long qq = 300006;
        const long groupId = 400006;

        var scores = new Dictionary<(long Id, int LevelIdx), ChunithmScore>
        {
            [(101, 3)] = MakeScore(catalog[0], 3, 1_009_200, "alljustice"),          // VERSE, VOCALOID, MAS 14+ (AJ, SSS+)
            [(101, 4)] = MakeScore(catalog[0], 4, 1_008_000, "fullcombo"),           // VERSE, VOCALOID, ULT 15 (not AJ)
            [(102, 3)] = MakeScore(catalog[1], 3, 1_005_500, ""),                    // X-VERSE, ORIGINAL, MAS 14+ (not SSS+)
            [(104, 4)] = MakeScore(catalog[3], 4, 1_009_500, "alljustice")           // LUMINOUS, 东方, ULT 14+ (SSS+)
        };

        // 1. Parse & filter verification
        Assert.That(ChunithmPlugin.TryParseOneLineSummary("ver verse 术力口 --!aj", catalog, out var q1, out var err1), Is.True, err1);
        var g1 = ChunithmPlugin.SelectOneLineSummaryCharts(q1!, catalog, scores).SelectMany(g => g).ToList();

        Assert.That(ChunithmPlugin.TryParseOneLineSummary("14+ --!sss+", catalog, out var q2, out var err2), Is.True, err2);
        var g2 = ChunithmPlugin.SelectOneLineSummaryCharts(q2!, catalog, scores).SelectMany(g => g).ToList();

        Assert.That(ChunithmPlugin.TryParseOneLineSummary("14+", catalog, out var q3, out var err3), Is.True, err3);
        var g3 = ChunithmPlugin.SelectOneLineSummaryCharts(q3!, catalog, scores).SelectMany(g => g).ToList();

        Assert.Multiple(() =>
        {
            // Song 101 (VERSE, VOCALOID) has MAS (AJ -> excluded by --!aj) and ULT (FC -> included!)
            Assert.That(g1.Select(x => (x.Song.Id, x.LevelIdx)), Is.EqualTo(new[] { (101L, 4) }));
            // 14+ charts in catalog: (101,3) SSS+, (102,3) SS+, (104,4) SSS+ -> --!sss+ keeps (102,3)
            Assert.That(g2.Select(x => (x.Song.Id, x.LevelIdx)), Is.EqualTo(new[] { (102L, 3) }));
            // 14+ without flags MUST return FULL list (all 3 charts), NOT pending-only!
            Assert.That(g3.Select(x => (x.Song.Id, x.LevelIdx)), Is.EquivalentTo(new[] { (101L, 3), (102L, 3), (104L, 4) }));
        });

        // 2. End-to-end dispatch: `chu sum ver verse 术力口 --!aj` renders directly without opening dialog & records snapshot
        var rating = new ChunithmRating { Username = "Alice", DataSource = "Lxns", Records = new Records { Best = [], Recent = [] } };
        var fetcher = new FakeChunithmDataFetcher(plugin.SongDb, catalog, rating, scores);
        SetResolvePlayer(plugin, (_, _) => new ResolvedPlayer(qq, null, true, fetcher));

        await using var harness = CreateHarness(plugin);
        await harness.DispatchAsync(CreateMessage(harness.Sender, "chu sum ver verse 术力口 --!aj", qq, groupId));
        var msgId1 = harness.SentIds[^1];

        await harness.DispatchAsync(CreateMessage(harness.Sender, "chu sum 14+ --!sss+", qq, groupId));
        var msgId2 = harness.SentIds[^1];

        // 3. `chu sum v` (no args) still opens interactive version picker dialog!
        await harness.DispatchAsync(CreateMessage(harness.Sender, "chu sum v", qq, groupId));
        var hasDialog = DialogManager.ContainsDialog((groupId, qq));
        DialogManager.RemoveDialog((groupId, qq));

        Assert.Multiple(() =>
        {
            Assert.That(cardStore.TryGet(groupId, msgId1, out var card1), Is.True);
            Assert.That(card1.Kind, Is.EqualTo(BotCardKind.ChunithmSummary));
            Assert.That(card1.Title, Does.Contain("CHUNITHM VERSE"));
            Assert.That(card1.Title, Does.Contain("未AJ"));

            Assert.That(cardStore.TryGet(groupId, msgId2, out var card2), Is.True);
            Assert.That(card2.Kind, Is.EqualTo(BotCardKind.ChunithmSummary));
            Assert.That(card2.Title, Does.Contain("14+"));
            Assert.That(card2.Title, Does.Contain("未SSS+"));

            Assert.That(hasDialog, Is.True, "chu sum v without scope must keep interactive version picker dialog");
            Assert.That(harness.Sent[^1].MessageChain.Text, Does.Contain("请选择版本"));
            Assert.That(harness.Driver.EmojiCalls, Is.Empty);
        });
    }

    #endregion

    #region 4. chu line <定数>

    [Test]
    public async Task RatingLine_ReturnsCleanPlainTextRatingAndOpTable_WithoutMarkdown()
    {
        var catalog = CreateTestCatalog();
        var plugin = CreatePlugin(catalog, out _, out _);
        await using var harness = CreateHarness(plugin);

        await harness.DispatchAsync(CreateMessage(harness.Sender, "chu line 14.5", 300007, 400007));
        var reply = harness.Sent[^1].MessageChain.Text;

        await harness.DispatchAsync(CreateMessage(harness.Sender, "chu line 99", 300007, 400007));
        var errReply = harness.Sent[^1].MessageChain.Text;

        Assert.Multiple(() =>
        {
            Assert.That(reply, Does.Contain("定数 14.5"));
            Assert.That(reply, Does.Contain("SSS+"));
            Assert.That(reply, Does.Contain("AJC"));
            Assert.That(reply, Does.Contain("OP"));
            Assert.That(reply, Does.Not.Contain("**"), "QQ reply must not contain Markdown bold");
            Assert.That(reply, Does.Not.Contain("```"), "QQ reply must not contain Markdown fences");
            Assert.That(reply, Does.Not.Contain("|---"), "QQ reply must not contain Markdown tables");

            Assert.That(errReply, Does.Contain("1.0").And.Contain("16.0"));
            Assert.That(harness.Driver.EmojiCalls, Is.Empty);
        });
    }

    #endregion

    #region 5. Upgraded BestScores Payload Enrichment (qq + op_summary + filtered_title + IsB50)

    [Test]
    public void BestScoresPayload_IncludesQqOpSummaryFilteredTitleAndPreservesB30VsB50()
    {
        var catalog = CreateTestCatalog();
        var scores = new Dictionary<(long Id, int LevelIdx), ChunithmScore>
        {
            [(101, 3)] = MakeScore(catalog[0], 3, 1_009_500, "alljustice"),
            [(101, 4)] = MakeScore(catalog[0], 4, 1_009_000, "fullcombo"),
            [(102, 3)] = MakeScore(catalog[1], 3, 1_010_000, "alljusticecritical"),
            [(103, 3)] = MakeScore(catalog[2], 3, 1_008_000, "fullcombo"),
            [(104, 4)] = MakeScore(catalog[3], 4, 1_008_500, "fullcombo")
        };

        var b50Rating = new ChunithmRating
        {
            Username = "Marisa",
            DataSource = "Lxns",
            IsB50 = true,
            Records = new Records
            {
                Best = [scores[(101, 3)], scores[(103, 3)]],
                Recent = [scores[(102, 3)]]
            }
        };

        var opSummary = ChunithmOverPower.ComputePlayerOpSummary(catalog, scores, 16.50m);
        var b50Payload = ChunithmDraw.BuildBestScoresPayload(
            b50Rating,
            qq: 123456789,
            opSummary: opSummary,
            filteredTitle: "ULT 14+ b50 · 2 首",
            merged: true);

        var b30Rating = new ChunithmRating
        {
            Username = "Marisa",
            DataSource = "DivingFish",
            IsB50 = false,
            Records = new Records
            {
                Best = [scores[(101, 3)]],
                Recent = []
            }
        };
        var b30Payload = ChunithmDraw.BuildBestScoresPayload(b30Rating, qq: null, opSummary: null);

        Assert.Multiple(() =>
        {
            Assert.That((bool?)b50Payload["IsB50"], Is.True);
            Assert.That((long?)b50Payload["qq"], Is.EqualTo(123456789L));
            Assert.That((string?)b50Payload["filtered_title"], Is.EqualTo("ULT 14+ b50 · 2 首"));
            Assert.That((string?)b50Payload["title"], Is.EqualTo("ULT 14+ b50 · 2 首"));
            Assert.That((bool?)b50Payload["merged"], Is.True);

            var opNode = b50Payload["op_summary"] as JObject;
            Assert.That(opNode, Is.Not.Null);
            Assert.That((double?)opNode!["current_op"], Is.EqualTo(opSummary.CurrentOp).Within(1e-6));
            Assert.That((double?)opNode["max_op"], Is.EqualTo(opSummary.MaxOp).Within(1e-6));
            Assert.That((double?)opNode["op_percent"], Is.EqualTo(opSummary.OpPercent).Within(1e-6));
            Assert.That((string?)opNode["next_tier"], Is.EqualTo(opSummary.NextTier?.Name));
            Assert.That((int?)opNode["missing_rank_charts"], Is.EqualTo(opSummary.MissingRankChartsToNextTier));

            Assert.That((bool?)b30Payload["IsB50"], Is.False);
            Assert.That(b30Payload["qq"], Is.Null);
            Assert.That(b30Payload["op_summary"], Is.Null);
        });
    }

    [Test]
    public async Task B50_And_B30_UseSnapshotFallbackWhenFullScoreFetchFails_AndRecordBotCardSnapshots()
    {
        var catalog = CreateTestCatalog();
        var plugin = CreatePlugin(catalog, out var cardStore, out var snapshotStore);
        const long qq = 300008;
        const long groupId = 400008;

        var scores = new Dictionary<(long Id, int LevelIdx), ChunithmScore>
        {
            [(101, 3)] = MakeScore(catalog[0], 3, 1_009_500, "alljustice"),
            [(102, 3)] = MakeScore(catalog[1], 3, 1_010_000, "alljusticecritical")
        };

        var snapDoc = ChunithmPlugin.BuildChunithmSnapshotDocument(qq, scores, DateTimeOffset.UtcNow, source: "Lxns", ratingOverride: 16.20m);
        await snapshotStore.SaveAsync(snapDoc, forceWrite: true);

        // Verify snapshot reconstruction preserves exact achievement & FC
        var reconstructed = ChunithmPlugin.ReconstructScoresFromSnapshot(snapDoc, catalog);
        Assert.Multiple(() =>
        {
            Assert.That(reconstructed[(101, 3)].Achievement, Is.EqualTo(1_009_500));
            Assert.That(reconstructed[(101, 3)].IsAllJustice, Is.True);
            Assert.That(reconstructed[(102, 3)].IsAllJusticeCritical, Is.True);
        });

        var rating = new ChunithmRating
        {
            Username = "SnapUser",
            DataSource = "Lxns",
            Records = new Records { Best = [scores[(101, 3)]], Recent = [scores[(102, 3)]] }
        };
        var failingScoresFetcher = new FakeChunithmDataFetcher(
            plugin.SongDb, catalog, rating, scores,
            scoresException: new InvalidOperationException("No full scores permission"));
        SetResolvePlayer(plugin, (_, _) => new ResolvedPlayer(qq, null, true, failingScoresFetcher));

        await using var harness = CreateHarness(plugin);
        await harness.DispatchAsync(CreateMessage(harness.Sender, "chu b50", qq, groupId));
        var b50Id = harness.SentIds[^1];

        await harness.DispatchAsync(CreateMessage(harness.Sender, "chu b30", qq, groupId));
        var b30Id = harness.SentIds[^1];

        Assert.Multiple(() =>
        {
            Assert.That(cardStore.TryGet(groupId, b50Id, out var b50Card), Is.True);
            Assert.That(b50Card.Kind, Is.EqualTo(BotCardKind.ChunithmB50));
            Assert.That(b50Card.ExtraData?["isB50"], Is.EqualTo("true"));

            Assert.That(cardStore.TryGet(groupId, b30Id, out var b30Card), Is.True);
            Assert.That(b30Card.Kind, Is.EqualTo(BotCardKind.ChunithmB50));
            Assert.That(b30Card.ExtraData?["isB50"], Is.EqualTo("false"));
            Assert.That(harness.Driver.EmojiCalls, Is.Empty);
        });
    }

    #endregion

    #region Helpers

    private static void SetInternalProp(ChunithmPlugin plugin, string name, object? value) =>
        typeof(ChunithmPlugin).GetProperty(name, BindingFlags.NonPublic | BindingFlags.Instance)!.SetValue(plugin, value);

    private static T GetInternalProp<T>(ChunithmPlugin plugin, string name) =>
        (T)typeof(ChunithmPlugin).GetProperty(name, BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(plugin)!;

    private ChunithmPlugin CreatePlugin(
        List<ChunithmSong> catalog,
        out BotCardSnapshotStore cardStore,
        out PlayerSnapshotStore snapshotStore)
    {
        var dataRoot = Path.Combine(_testRoot, "data");
        Directory.CreateDirectory(dataRoot);
        cardStore = new BotCardSnapshotStore();
        snapshotStore = new PlayerSnapshotStore(dataRoot, writeThrottle: TimeSpan.Zero);

        var plugin = (ChunithmPlugin)System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(typeof(ChunithmPlugin));
        typeof(ChunithmPlugin).GetField("<SongDb>k__BackingField", BindingFlags.NonPublic | BindingFlags.Instance)!
            .SetValue(plugin, new SongDb<ChunithmSong>("unused.tsv", "unused.tsv", () => catalog));
        SetInternalProp(plugin, "CardSnapshotStore", cardStore);
        SetInternalProp(plugin, "SnapshotStore", snapshotStore);
        SetInternalProp(plugin, "Stage3TimeProvider", TimeProvider.System);
        return plugin;
    }

    private static void SetResolvePlayer(ChunithmPlugin plugin, Func<Message, bool, ResolvedPlayer> resolver) =>
        SetInternalProp(plugin, "ResolvePlayerOverride", resolver);

    private static List<ChunithmSong> CreateTestCatalog() =>
    [
        MakeSong(101, "Vocaloid Anthem", "niconico & VOCALOID", "CHUNITHM VERSE",
            (4.0, "4", "BASIC"), (8.0, "8", "ADVANCED"), (12.5, "12+", "EXPERT"), (14.6, "14+", "MASTER"), (15.1, "15", "ULTIMA")),
        MakeSong(102, "X-Verse Finale", "ORIGINAL", "CHUNITHM X-VERSE",
            (4.0, "4", "BASIC"), (8.0, "8", "ADVANCED"), (12.8, "12+", "EXPERT"), (14.8, "14+", "MASTER")),
        MakeSong(103, "Verse Classic", "ORIGINAL", "CHUNITHM VERSE",
            (3.0, "3", "BASIC"), (7.0, "7", "ADVANCED"), (11.5, "11+", "EXPERT"), (14.3, "14", "MASTER")),
        MakeSong(104, "Touhou Ultima", "東方Project", "CHUNITHM LUMINOUS",
            (4.0, "4", "BASIC"), (8.0, "8", "ADVANCED"), (12.0, "12", "EXPERT"), (14.2, "14", "MASTER"), (14.7, "14+", "ULTIMA"))
    ];

    private static ChunithmSong MakeSong(
        long id,
        string title,
        string genre,
        string version,
        params (double Constant, string Level, string DiffName)[] diffs)
    {
        dynamic obj = new ExpandoObject();
        obj.Id = id;
        obj.Title = title;
        obj.Artist = "Artist";
        obj.Genre = genre;
        obj.Version = version;
        obj.Beatmaps = diffs.Select(d =>
        {
            dynamic bm = new ExpandoObject();
            bm.Constant = d.Constant;
            bm.Charter = "Charter";
            bm.LevelStr = d.Level;
            bm.LevelName = d.DiffName;
            bm.ChartName = "";
            bm.Bpm = "180";
            bm.MaxCombo = 1500L;
            return bm;
        }).ToArray();
        return new ChunithmSong(obj);
    }

    private static ChunithmScore MakeScore(ChunithmSong song, int levelIdx, int achievement, string fc) => new()
    {
        Id = song.Id,
        Title = song.Title,
        LevelIndex = levelIdx,
        LevelLabel = song.DiffNames[levelIdx],
        Level = song.Levels[levelIdx],
        Constant = (decimal)song.Constants[levelIdx],
        Achievement = achievement,
        Fc = fc
    };

    private static List<string> DispatchMethodNames(TestHarness harness, string text, long userId, long groupId) =>
        harness.Dispatcher.Dispatch(CreateMessage(harness.Sender, text, userId, groupId))
            .Select(x => x.Method.Name)
            .ToList();

    private void WriteIsolatedConfig()
    {
        var tempDir = Path.Combine(_testRoot, "temp");
        Directory.CreateDirectory(tempDir);
        var resourceDir = Path.GetFullPath(Path.Combine(TestContext.CurrentContext.TestDirectory, "../../../..", "Marisa.StartUp/resource"));
        var cfgPath = Path.Combine(_testRoot, "config.yaml");
        var dbPath = Path.Combine(tempDir, "isolated-stage3-chuni.db").Replace("\\", "/");
        var tempEsc = tempDir.Replace("\\", "/");
        var resEsc = resourceDir.Replace("\\", "/");

        File.WriteAllText(cfgPath, $"""
            onebot:
              selfId: '999888777'
            databasePath: '{dbPath}'
            tempPath: '{tempEsc}'
            resourceRoot: '{resEsc}'
            chunithm:
              resourcePath: '{resEsc}/Chunithm'
              tempPath: '{tempEsc}'
            """);
        ConfigurationManager.SetConfigFilePath(cfgPath);
    }

    private static Message CreateMessage(MessageSenderProvider sender, string text, long userId, long? groupId, long messageId = 1) =>
        new(new MessageChain(new MessageDataId(messageId, 0), new MessageDataText(text)), sender)
        {
            Sender = new SenderInfo(userId, "Alice"),
            GroupInfo = groupId == null ? null : new GroupInfo(groupId.Value, "group", null),
            Type = groupId == null ? MessageType.FriendMessage : MessageType.GroupMessage
        };

    private TestHarness CreateHarness(ChunithmPlugin plugin)
    {
        foreach (var field in DispatcherCaches) field.SetValue(null, null);

        var services = new ServiceCollection();
        var queue = new MessageQueueProvider();
        var sender = new MessageSenderProvider(queue);
        var dict = new DictionaryProvider();
        services.AddSingleton(queue);
        services.AddSingleton(sender);
        services.AddSingleton(dict);
        services.AddSingleton<TimeProvider>(GetInternalProp<TimeProvider>(plugin, "Stage3TimeProvider"));
        services.AddSingleton<MarisaPluginBase>(plugin);

        var provider = services.BuildServiceProvider();
        var driver = new TestBotDriver(provider, dict, sender, queue);
        var dispatcher = new MessageDispatcher([plugin], provider, dict);
        return new TestHarness(provider, queue, sender, driver, dispatcher);
    }

    private sealed class FakeChunithmDataFetcher(
        SongDb<ChunithmSong> songDb,
        List<ChunithmSong> songs,
        ChunithmRating rating,
        Dictionary<(long Id, int LevelIdx), ChunithmScore> scores,
        Exception? scoresException = null) : DataFetcher(songDb)
    {
        public override List<ChunithmSong> GetSongList() => songs;

        public override Task<ChunithmRating> GetRating(ResolvedPlayer player) =>
            Task.FromResult(new ChunithmRating
            {
                Username = rating.Username,
                DataSource = rating.DataSource,
                IsB50 = rating.IsB50,
                Title = rating.Title,
                Records = new Records
                {
                    Best = rating.Records.Best.ToArray(),
                    Recent = rating.Records.Recent.ToArray()
                }
            });

        public override Task<Dictionary<(long Id, int LevelIdx), ChunithmScore>> GetScores(ResolvedPlayer player)
        {
            if (scoresException is not null) throw scoresException;
            return Task.FromResult(new Dictionary<(long Id, int LevelIdx), ChunithmScore>(scores));
        }
    }

    private sealed class TestBotDriver(
        IServiceProvider sp,
        DictionaryProvider dict,
        MessageSenderProvider sender,
        MessageQueueProvider queue) : BotDriver.BotDriver(sp, [], dict, sender, queue)
    {
        public List<(long MessageId, string EmojiId)> EmojiCalls { get; } = [];

        public override Task SetMessageEmojiLikeAsync(long messageId, string emojiId, bool set = true, CancellationToken cancellationToken = default)
        {
            EmojiCalls.Add((messageId, emojiId));
            return Task.CompletedTask;
        }

        protected override Task RecvMessage() => Task.CompletedTask;
        protected override Task SendMessage() => Task.CompletedTask;
    }

    private sealed class TestHarness : IAsyncDisposable, IDisposable
    {
        private readonly CancellationTokenSource _cts = new();
        private readonly Task _pumpTask;
        private long _nextMsgId = 60000;

        public ServiceProvider Provider { get; }
        public MessageQueueProvider Queue { get; }
        public MessageSenderProvider Sender { get; }
        public TestBotDriver Driver { get; }
        public MessageDispatcher Dispatcher { get; }
        public List<MessageToSend> Sent { get; } = [];
        public List<long> SentIds { get; } = [];

        public TestHarness(
            ServiceProvider provider,
            MessageQueueProvider queue,
            MessageSenderProvider sender,
            TestBotDriver driver,
            MessageDispatcher dispatcher)
        {
            Provider = provider;
            Queue = queue;
            Sender = sender;
            Driver = driver;
            Dispatcher = dispatcher;
            _pumpTask = Task.Run(PumpAsync);
        }

        private async Task PumpAsync()
        {
            try
            {
                await foreach (var item in Queue.SendQueue.Reader.ReadAllAsync(_cts.Token))
                {
                    var id = Interlocked.Increment(ref _nextMsgId);
                    Sent.Add(item);
                    SentIds.Add(id);
                    item.SentMessageId?.TrySetResult(id);
                }
            }
            catch (OperationCanceledException)
            {
            }
        }

        public async Task DispatchAsync(Message msg)
        {
            foreach (var (plugin, method, subMsg) in Dispatcher.Dispatch(msg))
            {
                var state = await Dispatcher.Invoke(plugin, method, subMsg);
                if (state == MarisaPluginTaskState.CompletedTask) break;
            }
            await Task.Delay(30);
        }

        public void Dispose()
        {
            _cts.Cancel();
            Queue.SendQueue.Writer.TryComplete();
            try { _pumpTask.Wait(1000); } catch { }
            _cts.Dispose();
            Provider.Dispose();
        }

        public async ValueTask DisposeAsync()
        {
            _cts.Cancel();
            Queue.SendQueue.Writer.TryComplete();
            try { await _pumpTask; } catch { }
            _cts.Dispose();
            await Provider.DisposeAsync();
        }
    }

    #endregion
}
