using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Dynamic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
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
using Marisa.Plugin.MaiMaiDx;
using Marisa.Plugin.Shared.MaiMaiDx;
using Marisa.Plugin.Shared.MaiMaiDx.DataFetcher;
using Marisa.Plugin.Shared.Util;
using Marisa.Plugin.Shared.Util.SongDb;
using Marisa.Plugin.Shared.Versus;
using Microsoft.Extensions.DependencyInjection;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using MaiMaiDxPlugin = Marisa.Plugin.MaiMaiDx.MaiMaiDx;

namespace Marisa.Plugin.Test;

[TestFixture]
[NonParallelizable]
public class Stage2MaiWiringTest
{
    private static readonly FieldInfo[] DispatcherCaches =
    [
        typeof(MessageDispatcher).GetField("_plugins", BindingFlags.Static | BindingFlags.NonPublic)!,
        typeof(MessageDispatcher).GetField("_commands", BindingFlags.Static | BindingFlags.NonPublic)!,
        typeof(MessageDispatcher).GetField("_subCommands", BindingFlags.Static | BindingFlags.NonPublic)!
    ];

    private static readonly Type KadaiViewType =
        typeof(MaiMaiDxPlugin).GetNestedType("KadaiView", BindingFlags.NonPublic)!;

    private static void SetInternalProp(MaiMaiDxPlugin plugin, string name, object? value) =>
        typeof(MaiMaiDxPlugin).GetProperty(name, BindingFlags.NonPublic | BindingFlags.Instance)!.SetValue(plugin, value);

    private static T GetInternalProp<T>(MaiMaiDxPlugin plugin, string name) =>
        (T)typeof(MaiMaiDxPlugin).GetProperty(name, BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(plugin)!;

    private static void ClearActiveInstance() =>
        typeof(MaiMaiDxPlugin).GetMethod("ClearActiveInstanceForTest", BindingFlags.NonPublic | BindingFlags.Static)!.Invoke(null, null);

    private static Task InvokeSendPostSyncSessionReportAsync(MaiMaiDxPlugin plugin, Message msg, long qq, string receipt) =>
        (Task)typeof(MaiMaiDxPlugin).GetMethod("SendPostSyncSessionReportAsync", BindingFlags.NonPublic | BindingFlags.Instance)!
            .Invoke(plugin, [msg, qq, receipt])!;

    private static void SetLoadKadaiOverride(MaiMaiDxPlugin plugin, Func<long, IEnumerable<object>> provider)
    {
        var listType = typeof(List<>).MakeGenericType(KadaiViewType);
        var funcType = typeof(Func<,>).MakeGenericType(typeof(long), listType);
        var qqParam = System.Linq.Expressions.Expression.Parameter(typeof(long), "qq");
        var helperMethod = typeof(Stage2MaiWiringTest).GetMethod(nameof(ConvertKadaiList), BindingFlags.NonPublic | BindingFlags.Static)!
            .MakeGenericMethod(KadaiViewType);
        var call = System.Linq.Expressions.Expression.Call(
            helperMethod,
            System.Linq.Expressions.Expression.Invoke(System.Linq.Expressions.Expression.Constant(provider), qqParam));
        var del = System.Linq.Expressions.Expression.Lambda(funcType, call, qqParam).Compile();
        SetInternalProp(plugin, "LoadKadaiOverride", del);
    }

    private static List<T> ConvertKadaiList<T>(IEnumerable<object> items) => items.Cast<T>().ToList();

    private static object CreateKadaiView(
        KadaiGoal goal,
        string filter,
        IReadOnlyList<(long Id, int LevelIdx)> charts,
        IReadOnlyList<(long Id, int LevelIdx)> recent,
        long assignerId,
        string assignerName,
        DateTimeOffset createdAt) =>
        Activator.CreateInstance(KadaiViewType, goal, filter, charts, recent, assignerId, assignerName, createdAt)!;

    private Flurl.Http.Testing.HttpTest _http = null!;
    private string _testRoot = null!;
    private string _sourceConfig = null!;
    private object?[] _savedDispatcherCaches = null!;
    private bool _savedDisableWebApi;

    [SetUp]
    public void SetUp()
    {
        _testRoot = Path.Combine(Path.GetTempPath(), nameof(Stage2MaiWiringTest), Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_testRoot);
        _sourceConfig = Path.GetFullPath(Path.Combine(TestContext.CurrentContext.TestDirectory, "../../../..", "Marisa.StartUp/config.yaml"));
        _savedDispatcherCaches = DispatcherCaches.Select(f => f.GetValue(null)).ToArray();
        _savedDisableWebApi = WebApi.DisableWebApi;
        WebApi.DisableWebApi = true;

        WriteIsolatedConfig();
        _http = new Flurl.Http.Testing.HttpTest();
        var file = Path.Combine(ConfigurationManager.Configuration.MaiMai.ResourcePath, "SongInfo.json");
        _http.ForCallsTo("*/music_data").RespondWith(File.ReadAllText(file));
    }

    [TearDown]
    public void TearDown()
    {
        _http?.Dispose();
        WebApi.DisableWebApi = _savedDisableWebApi;
        ClearActiveInstance();
        MaiMaiPlayerScoreCache.Default.Clear();
        BotCardSnapshotStore.Default.Clear();

        for (var i = 0; i < DispatcherCaches.Length; i++)
            DispatcherCaches[i].SetValue(null, _savedDispatcherCaches[i]);

        ConfigurationManager.SetConfigFilePath(_sourceConfig);
        if (Directory.Exists(_testRoot))
        {
            Directory.Delete(_testRoot, true);
        }
    }

    #region 1. B50 Self-Selected Theme (mai 背景 / mai bg)

    [Test]
    public async Task B50Theme_RoutesCommands_PersistsInIsolatedStore_AndAvoidsPrefixCollisions()
    {
        var plugin = CreateConfiguredPlugin(out var themeStore, out _, out _);
        await using var harness = CreateHarness(plugin);
        const long qq = 100001;

        // Set via Chinese alias
        await harness.DispatchAsync(CreateMessage(harness.Sender, "mai 背景 极光", qq, groupId: 20001));
        Assert.That(themeStore.GetUserTheme(qq), Is.EqualTo("aurora"));
        Assert.That(harness.Sent[^1].MessageChain.Text, Does.Contain("极光"));

        // Set via bg + CiRCLE alias
        await harness.DispatchAsync(CreateMessage(harness.Sender, "mai bg 圆环", qq, groupId: 20001));
        Assert.That(themeStore.GetUserTheme(qq), Is.EqualTo("circle"));
        Assert.That(harness.Sent[^1].MessageChain.Text, Does.Contain("CiRCLE"));
        Assert.That(harness.Sent[^1].MessageChain.Text, Does.Contain("任意 B50 指令"));
        Assert.That(harness.Sent[^1].MessageChain.Text, Does.Not.Contain("真绝赞50"));

        // Unknown theme gives hint without overwriting saved theme
        await harness.DispatchAsync(CreateMessage(harness.Sender, "mai 背景 不存在的主题xyz", qq, groupId: 20001));
        Assert.That(themeStore.GetUserTheme(qq), Is.EqualTo("circle"));
        Assert.That(harness.Sent[^1].MessageChain.Text, Does.Contain("未识别"));

        // No-arg gallery renders image + usage hint with current theme highlighted
        var beforeCount = harness.Sent.Count;
        await harness.DispatchAsync(CreateMessage(harness.Sender, "mai 背景", qq, groupId: 20001));
        Assert.That(harness.Sent.Count, Is.EqualTo(beforeCount + 1));
        Assert.That(harness.Sent[^1].MessageChain.Messages.OfType<MessageDataImage>().Count(), Is.EqualTo(1));
        Assert.That(harness.Sent[^1].MessageChain.Text, Does.Contain("当前 B50 背景：CiRCLE"));

        // Reset to random
        await harness.DispatchAsync(CreateMessage(harness.Sender, "mai 背景 随机", qq, groupId: 20001));
        Assert.That(themeStore.GetUserTheme(qq), Is.Null);
        Assert.That(harness.Sent[^1].MessageChain.Text, Does.Contain("默认「随机」"));
        Assert.That(harness.Sent[^1].MessageChain.Text, Does.Contain("任意 B50 指令"));

        // Ensure bgm / bg50 do NOT collide with B50Theme
        var bgmHits = harness.Dispatcher.Dispatch(CreateMessage(harness.Sender, "mai bgm", qq, groupId: 20001)).ToList();
        var bg50Hits = harness.Dispatcher.Dispatch(CreateMessage(harness.Sender, "mai bg50", qq, groupId: 20001)).ToList();
        Assert.Multiple(() =>
        {
            Assert.That(bgmHits.Any(h => h.Method.Name == "B50Theme"), Is.False);
            Assert.That(bg50Hits.Any(h => h.Method.Name == "B50Theme"), Is.False);
            Assert.That(harness.Driver.EmojiCalls, Is.Empty, "Native mai commands must not send emoji ack");
        });
    }

    [Test]
    public void MaiMaiDraw_Payloads_MatchFrontendContracts()
    {
        var score = CreateScore(11400, 3, 101.0000, 14.5, fc: "app", fs: "fsdp", dxScore: 2800, title: "Test Song");
        var b50 = new DxRating
        {
            Nickname = "Alice",
            OldScores = [score],
            NewScores = []
        };

        var bestCircle = MaiMaiDraw.BuildBestScoresPayload(b50, "circle");
        var bestRandom = MaiMaiDraw.BuildBestScoresPayload(b50, "random");
        var gallery = MaiMaiDraw.BuildB50ThemeGalleryPayload("Alice", "circle", [11400, 11401]);

        Assert.Multiple(() =>
        {
            Assert.That((string?)bestCircle["theme"], Is.EqualTo("circle"));
            Assert.That(bestRandom["theme"], Is.Null);
            Assert.That((string?)gallery["nickname"], Is.EqualTo("Alice"));
            Assert.That((string?)gallery["current_theme"], Is.EqualTo("circle"));
            Assert.That((gallery["sample_covers"] as JArray)?.Count, Is.EqualTo(2));
        });

        var diff = new MaiMaiSessionDiff(
            PreviousRating: 16124,
            CurrentRating: 16158,
            DeltaRating: 34,
            B35Rating: 11328,
            B15Rating: 4830,
            NewB50Entries:
            [
                new MaiMaiB50DiffEntry(11805, "New Song", 3, 14.6, true, true, null, 100.5421, null, 328, 14, "ap", "fsd", 2900, 3000, 4)
            ],
            ImprovedB50Entries: [],
            OtherHighlightImprovements: Enumerable.Range(1, 8).Select(i =>
                new MaiMaiHighlightImprovement(800 + i, $"Song {i}", 3, 13.7, 100.0, 101.0, "ap", "app", "", "fsdp", 2000, 2900, "AP+")).ToList(),
            ChangedChartCount: 14,
            IsBaseline: false,
            IsCircuitBroken: false,
            CircuitBreakReason: null,
            PreviousCapturedAtUtc: new DateTimeOffset(2026, 6, 1, 8, 0, 0, TimeSpan.Zero),
            CurrentCapturedAtUtc: new DateTimeOffset(2026, 6, 2, 10, 0, 0, TimeSpan.Zero));

        var report = MaiMaiDraw.BuildSessionReportPayload(
            "Alice",
            100001,
            "水鱼",
            diff,
            [new SessionReportClearedKadai("SSS+ 课题", "Bob", 100002, [new SessionReportClearedSong(11746, "Goal Song", 3, 100.6845)])]);

        Assert.Multiple(() =>
        {
            Assert.That((string?)report["nickname"], Is.EqualTo("Alice"));
            Assert.That((int?)report["deltaRating"], Is.EqualTo(34));
            Assert.That((report["b50Entries"] as JArray)?.Count, Is.EqualTo(1));
            Assert.That((report["otherHighlights"] as JArray)?.Count, Is.EqualTo(6));
            Assert.That((int?)report["moreHighlightCount"], Is.EqualTo(2));
            Assert.That((string?)report["otherHighlights"]?[0]?["badge"], Is.EqualTo("NEW AP+"));
            Assert.That((string?)report["otherHighlights"]?[0]?["badgeKind"], Is.EqualTo("app"));
            Assert.That((report["clearedKadais"] as JArray)?.Count, Is.EqualTo(1));
            Assert.That((string?)report["clearedKadais"]?[0]?["assignerQq"], Is.EqualTo("100002"));
        });
    }

    [Test]
    public void WebApi_ResolveRenderViewportWidth_Prevents1PxStripAndClampsSafely()
    {
        Assert.Multiple(() =>
        {
            Assert.That(WebApi.ResolveRenderViewportWidth(0), Is.EqualTo(1280));
            Assert.That(WebApi.ResolveRenderViewportWidth(1), Is.EqualTo(1280));
            Assert.That(WebApi.ResolveRenderViewportWidth(50), Is.EqualTo(1280));
            Assert.That(WebApi.ResolveRenderViewportWidth(960), Is.EqualTo(960));
            Assert.That(WebApi.ResolveRenderViewportWidth(1200), Is.EqualTo(1200));
            Assert.That(WebApi.ResolveRenderViewportWidth(2204), Is.EqualTo(2204));
            Assert.That(WebApi.ResolveRenderViewportWidth(99999), Is.EqualTo(4096));
        });
    }

    #endregion

    #region 2. TrueBreak50 Trigger Isolation, Payload & BotCardSnapshot

    [Test]
    public void TrueBreak50_CommandRouting_DoesNotHijackB50OrFilteredBest()
    {
        var plugin = CreateConfiguredPlugin(out _, out _, out _);
        using var harness = CreateHarness(plugin);
        const long qq = 100002;

        var b50Methods = harness.Dispatcher.Dispatch(CreateMessage(harness.Sender, "mai b50", qq, 20002))
            .Select(x => x.Method.Name).ToList();
        var tb50Methods = harness.Dispatcher.Dispatch(CreateMessage(harness.Sender, "mai 真绝赞50", qq, 20002))
            .Select(x => x.Method.Name).ToList();
        var tbb50Methods = harness.Dispatcher.Dispatch(CreateMessage(harness.Sender, "mai 真绝赞b50", qq, 20002))
            .Select(x => x.Method.Name).ToList();
        var filteredMethods = harness.Dispatcher.Dispatch(CreateMessage(harness.Sender, "mai ap50", qq, 20002))
            .Select(x => x.Method.Name).ToList();

        Assert.Multiple(() =>
        {
            Assert.That(b50Methods, Is.EqualTo(new[] { "B50" }));
            Assert.That(tb50Methods, Is.EqualTo(new[] { "TrueBreak50" }));
            Assert.That(tbb50Methods, Is.EqualTo(new[] { "TrueBreak50" }));
            Assert.That(filteredMethods, Is.EqualTo(new[] { "FilteredBest" }));
        });
    }

    [Test]
    public async Task TrueBreak50_CalculatesRendersAndRecordsBotCardSnapshot_WithUserTheme()
    {
        var plugin = CreateConfiguredPlugin(out var themeStore, out _, out var cardStore);
        const long qq = 100003;
        themeStore.SetUserTheme(qq, "circle");

        var songA = plugin.SongDb.SongList.First(s => s.Id < 100000 && s.Charts.Count >= 4 && TrueBreak50Calculator.IsPreFestivalVersion(s.Info?.From ?? s.Version));
        var songB = plugin.SongDb.SongList.First(s => s.Id < 100000 && s.Id != songA.Id && s.Charts.Count >= 4 && TrueBreak50Calculator.IsPreFestivalVersion(s.Info?.From ?? s.Version));

        var scores = new Dictionary<(long Id, int LevelIdx), SongScore>
        {
            [(songA.Id, 3)] = CreateScore(songA.Id, 3, 101.0000, songA.Constants[3], fc: "app", title: songA.Title),
            [(songB.Id, 3)] = CreateScore(songB.Id, 3, 100.9999, songB.Constants[3], fc: "ap", title: songB.Title)
        };

        var fetcher = new FakeDataFetcher(plugin.SongDb, "BreakKing", scores);
        SetInternalProp(plugin, "ResolvePlayerOverride", new Func<Message, bool, ResolvedPlayer>((_, _) => new ResolvedPlayer(qq, null, true, fetcher)));

        // Also validate exact payload structure
        var tbResult = TrueBreak50Calculator.Calculate(scores.Values, plugin.SongDb, catalog: null);
        var payload = MaiMaiDraw.BuildTrueBreak50Payload("BreakKing", 15600, tbResult, themeStore.GetUserTheme(qq));

        await using var harness = CreateHarness(plugin);
        await harness.DispatchAsync(CreateMessage(harness.Sender, "mai 真绝赞50", qq, groupId: 20003));

        Assert.Multiple(() =>
        {
            Assert.That((string?)payload["mode"], Is.EqualTo("true_break"));
            Assert.That((string?)payload["theme"], Is.EqualTo("circle"));
            Assert.That((bool?)payload["merged"], Is.True);
            Assert.That((int?)payload["true_break_meta"]?["all_101_count"], Is.EqualTo(1));
            Assert.That((int?)payload["charts"]?["sd"]?[0]?["true_break_count"], Is.EqualTo(tbResult.Top50[0].TrueBreakCount));
            Assert.That((bool?)payload["charts"]?["sd"]?[0]?["is_fallback_total_break"], Is.True);

            Assert.That(harness.Sent.Count, Is.EqualTo(1));
            Assert.That(harness.SentIds.Count, Is.EqualTo(1));
            var ok = cardStore.TryGet(20003, harness.SentIds[0], out var card);
            Assert.That(ok, Is.True);
            Assert.That(card.Kind, Is.EqualTo(BotCardKind.MaiMaiTrueBreak50));
            Assert.That(card.StructuredSummary, Does.Contain(songA.Title));
            Assert.That(card.StructuredSummary, Does.Not.Contain(songB.Title));
            Assert.That(harness.Driver.EmojiCalls, Is.Empty);
        });
    }

    #endregion

    #region 3. B50 Light Footer, Fallback Failover & Non-Pollution

    [Test]
    public async Task B50_PrimaryWithExternalProgress_AppendsLightFooterInSingleMessage_AndUpdatesSnapshot()
    {
        var baseTime = new DateTimeOffset(2026, 6, 1, 10, 0, 0, TimeSpan.Zero);
        var clock = new FixedClock(baseTime);
        var plugin = CreateConfiguredPlugin(out _, out var snapshotStore, out var cardStore, clock);
        const long qq = 100004;

        var song = plugin.SongDb.SongList.First(s => s.Id < 100000 && s.Charts.Count >= 4 && !s.Info.IsNew);
        var prevScore = CreateScore(song.Id, 3, 99.5000, song.Constants[3], fc: "", title: song.Title);
        var currScore = CreateScore(song.Id, 3, 100.6000, song.Constants[3], fc: "ap", title: song.Title);

        var prevDoc = PlayerSnapshotStore.BuildMaiMaiDocument(qq, [prevScore], prevScore.Rating, baseTime.AddHours(-2), source: "DivingFish");
        await snapshotStore.SaveAsync(prevDoc, forceWrite: true);

        var currScores = new Dictionary<(long Id, int LevelIdx), SongScore> { [(song.Id, 3)] = currScore };
        var currB50 = new DxRating { Nickname = "Alice", OldScores = [currScore], NewScores = [] };
        var fetcher = new FakeDataFetcher(plugin.SongDb, "Alice", currScores, currB50);
        SetInternalProp(plugin, "ResolvePlayerOverride", new Func<Message, bool, ResolvedPlayer>((_, _) => new ResolvedPlayer(qq, null, true, fetcher)));

        await using var harness = CreateHarness(plugin);
        await harness.DispatchAsync(CreateMessage(harness.Sender, "mai b50", qq, groupId: 20004));

        var saved = await snapshotStore.TryLoadAsync("maimai", qq);
        Assert.Multiple(() =>
        {
            Assert.That(harness.Sent.Count, Is.EqualTo(1), "Light footer must be appended to single B50 message, never a second image");
            Assert.That(harness.Sent[0].MessageChain.Text, Does.Contain("较上次快照"));
            Assert.That(harness.Sent[0].MessageChain.Text, Does.Contain($"Rating +{currScore.Rating - prevScore.Rating}"));
            Assert.That(saved, Is.Not.Null);
            Assert.That(saved!.Rating, Is.EqualTo(currScore.Rating));
            Assert.That(cardStore.TryGet(20004, harness.SentIds[0], out var card), Is.True);
            Assert.That(card.Kind, Is.EqualTo(BotCardKind.MaiMaiB50));
            Assert.That(card.StructuredSummary, Does.Contain("Alice"));
            Assert.That(card.Payload, Is.InstanceOf<MaiMaiB50Snapshot>(), "BotCardSnapshot must retain typed MaiMaiB50Snapshot Payload");
        });
    }

    [Test]
    public async Task TrueBreak50_And_B50_ByUsername_RecordTargetUsernameInExtraData_AndB50HitsAllScoresCache()
    {
        var baseTime = new DateTimeOffset(2026, 6, 3, 10, 0, 0, TimeSpan.Zero);
        var plugin = CreateConfiguredPlugin(out _, out var snapshotStore, out var cardStore, new FixedClock(baseTime));
        const long qq = 100009;
        const long groupId = 20009;

        var song = plugin.SongDb.SongList.First(s => s.Id < 100000 && s.Charts.Count >= 4 && !s.Info.IsNew && TrueBreak50Calculator.IsPreFestivalVersion(s.Info?.From ?? s.Version));
        var prevScore = CreateScore(song.Id, 3, 99.0000, song.Constants[3], fc: "", title: song.Title);
        var currScore = CreateScore(song.Id, 3, 101.0000, song.Constants[3], fc: "app", title: song.Title);
        var scores = new Dictionary<(long Id, int LevelIdx), SongScore> { [(song.Id, 3)] = currScore };
        var b50 = new DxRating { Nickname = "UserNick", OldScores = [currScore], NewScores = [] };

        // 1. Username TrueBreak50 & B50 must populate targetUsername and keep OwnerQq null
        var usernameFetcher = new FakeDataFetcher(plugin.SongDb, "UserNick", scores, b50);
        SetInternalProp(plugin, "ResolvePlayerOverride", new Func<Message, bool, ResolvedPlayer>((_, _) =>
            new ResolvedPlayer(qq, "df_user_42", false, usernameFetcher)));

        await using var harness = CreateHarness(plugin);
        await harness.DispatchAsync(CreateMessage(harness.Sender, "mai 真绝赞50 df_user_42", qq, groupId));
        var tbMsgId = harness.SentIds[^1];

        await harness.DispatchAsync(CreateMessage(harness.Sender, "mai b50 df_user_42", qq, groupId));
        var b50MsgId = harness.SentIds[^1];

        // 2. When prevSnapshot.Rating != b50.Rating, stale all_scores cache MUST be invalidated and fresh GetScores MUST be called
        await snapshotStore.SaveAsync(
            PlayerSnapshotStore.BuildMaiMaiDocument(qq, [prevScore], prevScore.Rating, baseTime.AddHours(-1), source: "DivingFish"),
            forceWrite: true);
        await MaiMaiPlayerScoreCache.Default.GetOrFetchPlayerScoresAsync(
            $"qq:{qq}",
            _ => Task.FromResult(new MaiMaiPlayerScoreDataset(
                "UserNick", "DivingFish", "all_scores", qq, null,
                new Dictionary<(long, int), SongScore> { [(song.Id, 3)] = prevScore },
                null, null, null, baseTime)));

        var freshFetcher = new FakeDataFetcher(plugin.SongDb, "UserNick", scores, b50);
        SetInternalProp(plugin, "ResolvePlayerOverride", new Func<Message, bool, ResolvedPlayer>((_, _) =>
            new ResolvedPlayer(qq, null, true, freshFetcher)));

        await harness.DispatchAsync(CreateMessage(harness.Sender, "mai b50", qq, groupId));
        var afterExternalRefresh = await snapshotStore.TryLoadAsync("maimai", qq);

        // 3. When prevSnapshot.Rating == b50.Rating and cached all_scores matches b50.Rating, reuse cache without calling GetScores
        await MaiMaiPlayerScoreCache.Default.GetOrFetchPlayerScoresAsync(
            $"qq:{qq}",
            _ => Task.FromResult(new MaiMaiPlayerScoreDataset(
                "UserNick", "DivingFish", "all_scores", qq, null,
                scores, null, null, null, baseTime)));
        var ratingOnlyFetcher = new FakeDataFetcher(plugin.SongDb, "UserNick", [], b50,
            scoresException: new InvalidOperationException("GetScores must not be called when matching all_scores cache hits"));
        SetInternalProp(plugin, "ResolvePlayerOverride", new Func<Message, bool, ResolvedPlayer>((_, _) =>
            new ResolvedPlayer(qq, null, true, ratingOnlyFetcher)));

        await harness.DispatchAsync(CreateMessage(harness.Sender, "mai b50", qq, groupId));

        // 4. Cold-start ReExport dispatch via SyncTrigger registers active plugin instance
        ClearActiveInstance();
        var reExportHits = harness.Dispatcher.Dispatch(CreateMessage(harness.Sender, "mai 导 重导", qq, groupId)).ToList();
        var resolveActive = typeof(MaiMaiDxPlugin).GetMethod("ResolveActiveSyncInstance", BindingFlags.NonPublic | BindingFlags.Static)!;
        var resolvedActive = resolveActive.Invoke(null, null);

        Assert.Multiple(() =>
        {
            Assert.That(cardStore.TryGet(groupId, tbMsgId, out var tbCard), Is.True);
            Assert.That(tbCard.OwnerQq, Is.Null);
            Assert.That(tbCard.ExtraData?["targetUsername"], Is.EqualTo("df_user_42"));

            Assert.That(cardStore.TryGet(groupId, b50MsgId, out var b50Card), Is.True);
            Assert.That(b50Card.OwnerQq, Is.Null);
            Assert.That(b50Card.ExtraData?["targetUsername"], Is.EqualTo("df_user_42"));
            Assert.That(b50Card.Payload, Is.InstanceOf<MaiMaiB50Snapshot>());

            Assert.That(afterExternalRefresh!.Rating, Is.EqualTo(currScore.Rating));
            Assert.That(afterExternalRefresh.Entries[0].Ach10000, Is.EqualTo(PlayerSnapshotStore.EncodeAchievement(101.0000)));
            Assert.That(harness.Sent[^2].MessageChain.Text, Does.Contain("较上次快照"));

            Assert.That(reExportHits.Any(h => h.Method.Name == "ReExport"), Is.True);
            Assert.That(resolvedActive, Is.SameAs(plugin), "Cold-start mai 导 重导 must register active MaiMaiDx instance via SyncTrigger");
        });
    }

    [Test]
    public async Task B50_TransientPrimaryError_FailsOverAndDoesNotPolluteSnapshotStore()
    {
        var baseTime = new DateTimeOffset(2026, 6, 1, 12, 0, 0, TimeSpan.Zero);
        var plugin = CreateConfiguredPlugin(out _, out var snapshotStore, out _, new FixedClock(baseTime));
        const long qq = 100005;

        var song = plugin.SongDb.SongList.First(s => s.Id < 100000 && s.Charts.Count >= 4 && !s.Info.IsNew);
        var prevScore = CreateScore(song.Id, 3, 100.5000, song.Constants[3], fc: "fc", title: song.Title);
        var staleFallbackScore = CreateScore(song.Id, 3, 97.0000, song.Constants[3], fc: "", title: song.Title);

        var prevDoc = PlayerSnapshotStore.BuildMaiMaiDocument(qq, [prevScore], prevScore.Rating + 100, baseTime.AddHours(-1), source: "DivingFish");
        await snapshotStore.SaveAsync(prevDoc, forceWrite: true);

        var failingPrimary = new FakeDataFetcher(plugin.SongDb, "Alice", [], ratingException: new TimeoutException("primary timed out"));
        var fallbackB50 = new DxRating { Nickname = "Alice", OldScores = [staleFallbackScore], NewScores = [] };
        var fallbackFetcher = new FakeDataFetcher(plugin.SongDb, "Alice", new() { [(song.Id, 3)] = staleFallbackScore }, fallbackB50);

        SetInternalProp(plugin, "ResolvePlayerOverride", new Func<Message, bool, ResolvedPlayer>((_, _) => new ResolvedPlayer(qq, null, true, failingPrimary)));
        SetInternalProp(plugin, "ResolveFallbackFetcherOverride", new Func<ResolvedPlayer, DataFetcher?>(_ => fallbackFetcher));

        await using var harness = CreateHarness(plugin);
        await harness.DispatchAsync(CreateMessage(harness.Sender, "mai b50", qq, groupId: 20005));

        var afterSnapshot = await snapshotStore.TryLoadAsync("maimai", qq);
        Assert.Multiple(() =>
        {
            Assert.That(harness.Sent.Count, Is.EqualTo(1));
            Assert.That(harness.Sent[0].MessageChain.Text, Does.Contain("临时切换"));
            Assert.That(harness.Sent[0].MessageChain.Text, Does.Contain("不更新出勤快照"));
            Assert.That(afterSnapshot!.Rating, Is.EqualTo(prevDoc.Rating), "Fallback data MUST NEVER overwrite PlayerSnapshotStore");
            Assert.That(afterSnapshot.Entries[0].Ach10000, Is.EqualTo(PlayerSnapshotStore.EncodeAchievement(100.5000)));
        });
    }

    #endregion

    #region 4. mai 导 SessionReport + Kadai Auto-Verify + Fallback Non-Pollution

    [Test]
    public async Task PostSyncSessionReport_PrimarySuccess_DiffsAutoVerifiesKadaiMentionsAssignerAndRecordsSnapshot()
    {
        var baseTime = new DateTimeOffset(2026, 6, 2, 10, 0, 0, TimeSpan.Zero);
        var plugin = CreateConfiguredPlugin(out _, out var snapshotStore, out var cardStore, new FixedClock(baseTime));
        const long qq = 100006;
        const long assignerQq = 888001;

        var song = plugin.SongDb.SongList.First(s => s.Id < 100000 && s.Charts.Count >= 4 && !s.Info.IsNew);
        var prevScore = CreateScore(song.Id, 3, 99.2000, song.Constants[3], fc: "", title: song.Title);
        var currScore = CreateScore(song.Id, 3, 100.6500, song.Constants[3], fc: "ap", title: song.Title);

        // Seed cache & previous snapshot
        await MaiMaiPlayerScoreCache.Default.GetOrFetchPlayerScoresAsync(
            $"qq:{qq}",
            _ => Task.FromResult(new MaiMaiPlayerScoreDataset(
                "Alice", "DivingFish", "full", qq, null,
                new Dictionary<(long, int), SongScore> { [(song.Id, 3)] = prevScore },
                null, null, null, baseTime.AddMinutes(-5))));
        await snapshotStore.SaveAsync(
            PlayerSnapshotStore.BuildMaiMaiDocument(qq, [prevScore], prevScore.Rating, baseTime.AddHours(-3), source: "DivingFish"),
            forceWrite: true);

        var clearedGoals = new List<(long Qq, KadaiGoal Goal)>();
        SetLoadKadaiOverride(plugin, _ =>
        [
            CreateKadaiView(
                KadaiGoal.SssPlus,
                "14",
                [(song.Id, 3)],
                [],
                assignerQq,
                "CoachBob",
                baseTime.AddDays(-1))
        ]);
        SetInternalProp(plugin, "MarkKadaiClearedOverride", new Action<long, KadaiGoal>((u, g) => clearedGoals.Add((u, g))));

        var fetcher = new FakeDataFetcher(plugin.SongDb, "Alice", new() { [(song.Id, 3)] = currScore });
        SetInternalProp(plugin, "ResolvePlayerByQqOverride", new Func<long, bool, ResolvedPlayer>((u, isSelf) => new ResolvedPlayer(u, null, isSelf, fetcher)));

        await using var harness = CreateHarness(plugin);
        var msg = CreateMessage(harness.Sender, "mai 导", qq, groupId: 20006);
        await InvokeSendPostSyncSessionReportAsync(plugin, msg, qq, "同步完成：\n水鱼 ✅ 导入 1/1 条");

        var saved = await snapshotStore.TryLoadAsync("maimai", qq);
        Assert.Multiple(() =>
        {
            Assert.That(MaiMaiPlayerScoreCache.Default.TryGetCachedPlayerScores($"qq:{qq}", out _), Is.False, "Cache must be invalidated before post-sync fetch");
            Assert.That(clearedGoals, Is.EqualTo(new[] { (qq, KadaiGoal.SssPlus) }));
            Assert.That(saved!.Rating, Is.EqualTo(currScore.Rating));

            Assert.That(harness.Sent.Count, Is.EqualTo(1));
            var chain = harness.Sent[0].MessageChain;
            Assert.That(chain.Text, Does.Contain("同步完成"));
            Assert.That(chain.Text, Does.Contain("课题自动验收 CLEAR"));
            Assert.That(chain.Messages.OfType<MessageDataAt>().Any(a => a.Target == assignerQq), Is.True, "Must @mention Kadai assigner");

            Assert.That(cardStore.TryGet(20006, harness.SentIds[0], out var card), Is.True);
            Assert.That(card.Kind, Is.EqualTo(BotCardKind.MaiMaiSessionReport));
            Assert.That(card.StructuredSummary, Does.Contain("SSS+"));
        });
    }

    [Test]
    public async Task PostSyncSessionReport_UsedFallback_SkipsSnapshotWriteAndKadaiAutoClear()
    {
        var baseTime = new DateTimeOffset(2026, 6, 2, 11, 0, 0, TimeSpan.Zero);
        var plugin = CreateConfiguredPlugin(out _, out var snapshotStore, out var cardStore, new FixedClock(baseTime));
        const long qq = 100007;
        const long assignerQq = 888002;

        var song = plugin.SongDb.SongList.First(s => s.Id < 100000 && s.Charts.Count >= 4 && !s.Info.IsNew);
        var prevScore = CreateScore(song.Id, 3, 99.0000, song.Constants[3], fc: "", title: song.Title);
        var fallbackScore = CreateScore(song.Id, 3, 100.8000, song.Constants[3], fc: "ap", title: song.Title);

        var prevDoc = PlayerSnapshotStore.BuildMaiMaiDocument(qq, [prevScore], prevScore.Rating, baseTime.AddHours(-2), source: "DivingFish");
        await snapshotStore.SaveAsync(prevDoc, forceWrite: true);

        var clearedGoals = new List<KadaiGoal>();
        SetLoadKadaiOverride(plugin, _ =>
        [
            CreateKadaiView(KadaiGoal.SssPlus, "", [(song.Id, 3)], [], assignerQq, "CoachBob", baseTime.AddDays(-1))
        ]);
        SetInternalProp(plugin, "MarkKadaiClearedOverride", new Action<long, KadaiGoal>((_, g) => clearedGoals.Add(g)));

        var primaryFailing = new FakeDataFetcher(plugin.SongDb, "Alice", [], scoresException: new HttpRequestException("503", null, HttpStatusCode.ServiceUnavailable));
        var fallbackOk = new FakeDataFetcher(plugin.SongDb, "Alice", new() { [(song.Id, 3)] = fallbackScore });

        SetInternalProp(plugin, "ResolvePlayerByQqOverride", new Func<long, bool, ResolvedPlayer>((u, isSelf) => new ResolvedPlayer(u, null, isSelf, primaryFailing)));
        SetInternalProp(plugin, "ResolveFallbackFetcherOverride", new Func<ResolvedPlayer, DataFetcher?>(_ => fallbackOk));

        await using var harness = CreateHarness(plugin);
        var msg = CreateMessage(harness.Sender, "mai 导", qq, groupId: 20007);
        await InvokeSendPostSyncSessionReportAsync(plugin, msg, qq, "同步完成：\n落雪 ✅ 导入 1/1 条");

        var afterSnapshot = await snapshotStore.TryLoadAsync("maimai", qq);
        Assert.Multiple(() =>
        {
            Assert.That(clearedGoals, Is.Empty, "Fallback data MUST NOT auto-clear Kadai");
            Assert.That(afterSnapshot!.Rating, Is.EqualTo(prevDoc.Rating), "Fallback data MUST NOT overwrite PlayerSnapshotStore");
            Assert.That(harness.Sent[0].MessageChain.Messages.OfType<MessageDataAt>(), Is.Empty);
            Assert.That(harness.Sent[0].MessageChain.Text, Does.Contain("临时切换"));
            Assert.That(cardStore.TryGet(20007, harness.SentIds[0], out var card), Is.True);
            Assert.That(card.Kind, Is.EqualTo(BotCardKind.MaiMaiSessionReport));
            Assert.That(card.ExtraData?["usedFallback"], Is.EqualTo("true"));
        });
    }

    #endregion

    #region 5. Universal BotCardSnapshot Recording (Kadai, Plate, ValueAnalysis, Versus)

    [Test]
    public async Task NativeCurveValueAndHowToCommands_RemainAvailableWithFittedData()
    {
        const long qq = 100019, group = 20019;
        var plugin = CreateConfiguredPlugin(out _, out _, out var cards);
        var path = Path.Combine(ConfigurationManager.Configuration.MaiMai.ResourcePath, "difficulty_curves.json");
        using var loaded = new LoadedDifficultyStats(RecommendationDifficultyCatalog.FromJson(File.ReadAllText(path)));
        var song = plugin.SongDb.SongList.Single(s => s.Id == 834);
        var score = CreateScore(song.Id, 3, 100.55, song.Constants[3], title: song.Title);
        var rating = new DxRating { Nickname = "Alice", OldScores = [score], NewScores = [] };
        var fetcher = new FakeDataFetcher(plugin.SongDb, "Alice", new() { [(song.Id, 3)] = score }, rating);
        SetInternalProp(plugin, "ResolvePlayerOverride",
            new Func<Message, bool, ResolvedPlayer>((_, _) => new ResolvedPlayer(qq, null, true, fetcher)));
        await using var harness = CreateHarness(plugin);
        await harness.DispatchAsync(CreateMessage(harness.Sender, "mai 曲线 834", qq, group));
        await harness.DispatchAsync(CreateMessage(harness.Sender, "mai 曲线 定数 14.9", qq, group, 2));
        await harness.DispatchAsync(CreateMessage(harness.Sender, "mai 含金量分析", qq, group, 3));
        Assert.That(harness.Sent.Count, Is.EqualTo(3));
        foreach (var sent in harness.Sent)
            Assert.That(sent.MessageChain.Messages.OfType<MessageDataImage>().Count(), Is.EqualTo(1));
        Assert.That(cards.TryGet(group, harness.SentIds[2], out var card), Is.True);
        Assert.That(card.Kind, Is.EqualTo(BotCardKind.MaiMaiValueAnalysis));
        Assert.That(card.StructuredSummary, Does.Contain("拟合曲线=1").And.Contain("拟合="));

        await harness.DispatchAsync(CreateMessage(harness.Sender, "mai howto 1", qq, group, 4));
        Assert.That(harness.Sent[^1].MessageChain.Text, Does.Contain("无需推分到 1"));
    }

    [Test]
    public async Task Plate_OnlyTruncatesTheImage_AndSnapshotsAllSelectedCharts()
    {
        const string title = "真超檄橙晓桃樱紫堇白雪辉熊爽祭双镜彩丸将完成表";
        const long qq = 100018, group = 20018;
        var plugin = CreateConfiguredPlugin(out _, out _, out var cards);
        var songs = plugin.SongDb.SongList;
        Assert.That(PlateData.TryParse("舞将完成表", [], [], out var mai, out _), Is.True);
        var old = PlateData.SelectCharts(mai!, songs);
        Assert.That(old.Count(p => p.LevelIdx == 3), Is.EqualTo(517));
        Assert.That(old.Count(p => p.LevelIdx == 4), Is.EqualTo(59));
        Assert.That(old.Count, Is.LessThanOrEqualTo(MaiMaiDraw.MaxPlateRenderCharts));

        Assert.That(PlateData.TryParse(title, [], [], out var query, out _), Is.True);
        var pairs = PlateData.SelectCharts(query!, songs);
        var scores = pairs.Where(t => t.Song.Levels[t.LevelIdx] == "13")
            .ToDictionary(t => (t.Song.Id, t.LevelIdx), t => CreateScore(t.Song.Id, t.LevelIdx, 100, t.Constant));
        var fetcher = new FakeDataFetcher(plugin.SongDb, "Alice", scores, new DxRating { Nickname = "Alice" });
        SetInternalProp(plugin, "ResolvePlayerOverride",
            new Func<Message, bool, ResolvedPlayer>((_, _) => new ResolvedPlayer(qq, null, true, fetcher)));
        await using var harness = CreateHarness(plugin);
        await harness.DispatchAsync(CreateMessage(harness.Sender, "mai 舞将完成表", qq, group));
        var normal = harness.Sent.Single().MessageChain.Messages;
        Assert.That(normal.OfType<MessageDataImage>().Count(), Is.EqualTo(1));
        Assert.That(normal.OfType<MessageDataText>(), Is.Empty);

        await harness.DispatchAsync(CreateMessage(harness.Sender, "mai " + title, qq, group, messageId: 2));
        Assert.That(harness.Sent.Count, Is.EqualTo(2));
        var reply = harness.Sent[^1].MessageChain;
        Assert.That(reply.Messages.OfType<MessageDataImage>().Count(), Is.EqualTo(1));
        Assert.That(reply.Messages.OfType<MessageDataText>().Count(), Is.EqualTo(1));
        Assert.That(reply.Text, Does.Contain("已完成 337 / 1188，剩余 851").And.Contain("≥13+ 共 507 张"));
        Assert.That(cards.TryGet(group, harness.SentIds[^1], out var card), Is.True);
        Assert.That(card.Title, Is.EqualTo(title));
        Assert.That(card.ExtraData!["total"], Is.EqualTo("1188"));
        Assert.That(card.ExtraData["done"], Is.EqualTo("337"));
        Assert.That(card.ExtraData["remaining"], Is.EqualTo("851"));
    }

    [Test]
    public async Task CardCommands_RecordBotCardSnapshots_ForKadaiPlateValueAnalysisAndVersus()
    {
        var plugin = CreateConfiguredPlugin(out _, out _, out var cardStore);
        const long qq = 100008;
        const long groupId = 20008;

        var song = plugin.SongDb.SongList.First(s => s.Id < 100000 && s.Charts.Count >= 4 && s.Levels[3] == "14");
        var score = CreateScore(song.Id, 3, 100.5500, song.Constants[3], fc: "fc", title: song.Title);
        var scores = new Dictionary<(long Id, int LevelIdx), SongScore> { [(song.Id, 3)] = score };
        var b50 = new DxRating { Nickname = "Alice", OldScores = [score], NewScores = [] };
        var fetcher = new FakeDataFetcher(plugin.SongDb, "Alice", scores, b50);

        SetInternalProp(plugin, "ResolvePlayerOverride", new Func<Message, bool, ResolvedPlayer>((_, _) => new ResolvedPlayer(qq, null, true, fetcher)));
        SetLoadKadaiOverride(plugin, _ =>
        [
            CreateKadaiView(KadaiGoal.SssPlus, "", [(song.Id, 3)], [], qq, "Alice", DateTimeOffset.UtcNow)
        ]);

        await using var harness = CreateHarness(plugin);

        // 1. KadaiShow
        await harness.DispatchAsync(CreateMessage(harness.Sender, "mai 课题", qq, groupId));
        var kadaiMsgId = harness.SentIds[^1];

        // 2. Plate
        await harness.DispatchAsync(CreateMessage(harness.Sender, "mai 14将完成表", qq, groupId));
        var plateMsgId = harness.SentIds[^1];

        // 3. ValueAnalysis (ensure at least one chart has fitted curve data)
        var curveSong = plugin.SongDb.SongList.FirstOrDefault(s =>
            s.Id < 100000 && s.Charts.Count >= 4 && RecommendationDifficultyCatalog.Default.TryGetPooled(s.Id, 3, out _));
        long? valueMsgId = null;
        if (curveSong is not null)
        {
            var curveScore = CreateScore(curveSong.Id, 3, 100.5500, curveSong.Constants[3], fc: "fc", title: curveSong.Title);
            var curveB50 = new DxRating { Nickname = "Alice", OldScores = [curveScore], NewScores = [] };
            var curveFetcher = new FakeDataFetcher(plugin.SongDb, "Alice", new() { [(curveSong.Id, 3)] = curveScore }, curveB50);
            SetInternalProp(plugin, "ResolvePlayerOverride", new Func<Message, bool, ResolvedPlayer>((_, _) => new ResolvedPlayer(qq, null, true, curveFetcher)));
            await harness.DispatchAsync(CreateMessage(harness.Sender, "mai 含金量分析", qq, groupId));
            valueMsgId = harness.SentIds[^1];
        }

        // 4. VersusSingle + VersusBatch via VersusPaging
        var replySingle = typeof(MaiMaiDxPlugin).GetMethod("ReplyVersusSingle", BindingFlags.NonPublic | BindingFlags.Instance)!;
        var selfPlayer = new VersusPlayer<SongScore>(qq, "Alice", scores);
        var oppPlayer = new VersusPlayer<SongScore>(qq + 1, "Bob", new Dictionary<(long, int), SongScore>());
        await (Task)replySingle.Invoke(plugin, [CreateMessage(harness.Sender, "mai vs", qq, groupId), (song.Constants[3], 3, song), selfPlayer, oppPlayer])!;
        var vsSingleId = harness.SentIds[^1];

        var replyBatch = typeof(MaiMaiDxPlugin).GetMethod("ReplyVersusBatch", BindingFlags.NonPublic | BindingFlags.Instance)!;
        await (Task)replyBatch.Invoke(plugin, [CreateMessage(harness.Sender, "mai vs", qq, groupId), "14 范围", "", "定数降序", new[] { (song.Constants[3], 3, song) }, selfPlayer, oppPlayer])!;
        var vsBatchId = harness.SentIds[^1];

        Assert.Multiple(() =>
        {
            Assert.That(cardStore.TryGet(groupId, kadaiMsgId, out var kadaiCard), Is.True);
            Assert.That(kadaiCard.Kind, Is.EqualTo(BotCardKind.MaiMaiKadai));

            Assert.That(cardStore.TryGet(groupId, plateMsgId, out var plateCard), Is.True);
            Assert.That(plateCard.Kind, Is.EqualTo(BotCardKind.MaiMaiPlate));

            if (valueMsgId.HasValue)
            {
                Assert.That(cardStore.TryGet(groupId, valueMsgId.Value, out var valueCard), Is.True);
                Assert.That(valueCard.Kind, Is.EqualTo(BotCardKind.MaiMaiValueAnalysis));
            }

            Assert.That(cardStore.TryGet(groupId, vsSingleId, out var vsSingleCard), Is.True);
            Assert.That(vsSingleCard.Kind, Is.EqualTo(BotCardKind.MaiMaiVersus));

            Assert.That(cardStore.TryGet(groupId, vsBatchId, out var vsBatchCard), Is.True);
            Assert.That(vsBatchCard.Kind, Is.EqualTo(BotCardKind.MaiMaiVersus));
        });
    }

    #endregion

    #region Helpers

    private MaiMaiDxPlugin CreateConfiguredPlugin(
        out B50ThemeStore themeStore,
        out PlayerSnapshotStore snapshotStore,
        out BotCardSnapshotStore cardStore,
        TimeProvider? clock = null)
    {
        var dataRoot = Path.Combine(_testRoot, "data");
        Directory.CreateDirectory(dataRoot);
        themeStore = new B50ThemeStore(Path.Combine(dataRoot, "prefs", "b50-themes.json"));
        snapshotStore = new PlayerSnapshotStore(dataRoot, timeProvider: clock, writeThrottle: TimeSpan.Zero);
        cardStore = new BotCardSnapshotStore(timeProvider: clock);

        var plugin = new MaiMaiDxPlugin();
        SetInternalProp(plugin, "ThemeStore", themeStore);
        SetInternalProp(plugin, "SnapshotStore", snapshotStore);
        SetInternalProp(plugin, "CardSnapshotStore", cardStore);
        if (clock is not null)
        {
            SetInternalProp(plugin, "Stage2TimeProvider", clock);
        }

        return plugin;
    }

    private void WriteIsolatedConfig()
    {
        var tempDir = Path.Combine(_testRoot, "temp");
        Directory.CreateDirectory(tempDir);
        var resourceDir = Path.GetFullPath(Path.Combine(TestContext.CurrentContext.TestDirectory, "../../../..", "Marisa.Frontend/public/assets"));
        var cfgPath = Path.Combine(_testRoot, "config.yaml");
        var dbPath = Path.Combine(tempDir, "isolated-test.db").Replace("\\", "/");
        var tempEsc = tempDir.Replace("\\", "/");
        var resEsc = resourceDir.Replace("\\", "/");

        File.WriteAllText(cfgPath, $"""
            onebot:
              selfId: '999888777'
            databasePath: '{dbPath}'
            tempPath: '{tempEsc}'
            resourceRoot: '{resEsc}'
            maimai:
              resourcePath: '{resEsc}/maimai'
              tempPath: '{tempEsc}'
            """);
        ConfigurationManager.SetConfigFilePath(cfgPath);
    }

    private static SongScore CreateScore(
        long id,
        int levelIdx,
        double achievement,
        double constant,
        string fc = "",
        string fs = "",
        int dxScore = 2000,
        string title = "Test") =>
        new()
        {
            Id = id,
            LevelIdx = levelIdx,
            Achievement = achievement,
            Constant = constant,
            Fc = fc,
            Fs = fs,
            DxScore = dxScore,
            Title = title,
            Type = id >= 10000 ? "DX" : "SD",
            Level = "14"
        };

    private static Message CreateMessage(MessageSenderProvider sender, string text, long userId, long? groupId, long messageId = 1) =>
        new(new MessageChain(new MessageDataId(messageId, 0), new MessageDataText(text)), sender)
        {
            Sender = new SenderInfo(userId, "Alice"),
            GroupInfo = groupId == null ? null : new GroupInfo(groupId.Value, "group", null),
            Type = groupId == null ? MessageType.FriendMessage : MessageType.GroupMessage
        };

    private TestHarness CreateHarness(MaiMaiDxPlugin plugin)
    {
        foreach (var field in DispatcherCaches) field.SetValue(null, null);

        var services = new ServiceCollection();
        var queue = new MessageQueueProvider();
        var sender = new MessageSenderProvider(queue);
        var dict = new DictionaryProvider();
        services.AddSingleton(queue);
        services.AddSingleton(sender);
        services.AddSingleton(dict);
        services.AddSingleton<TimeProvider>(GetInternalProp<TimeProvider>(plugin, "Stage2TimeProvider"));
        services.AddSingleton<MarisaPluginBase>(plugin);

        var provider = services.BuildServiceProvider();
        var driver = new TestBotDriver(provider, dict, sender, queue);
        var dispatcher = new MessageDispatcher([plugin], provider, dict);
        return new TestHarness(provider, queue, sender, driver, dispatcher);
    }

    private sealed class TestHarness : IAsyncDisposable, IDisposable
    {
        private readonly CancellationTokenSource _cts = new();
        private readonly Task _pumpTask;
        private long _nextMsgId = 50000;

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
                    lock (Sent)
                    {
                        Sent.Add(item);
                        SentIds.Add(id);
                    }

                    item.SentMessageId?.TrySetResult(id);
                }
            }
            catch (OperationCanceledException)
            {
            }
        }

        public async Task DispatchAsync(Message message)
        {
            foreach (var (plugin, method, routed) in Dispatcher.Dispatch(message).ToList())
            {
                if (await Dispatcher.Invoke(plugin, method, routed) == MarisaPluginTaskState.CompletedTask) break;
            }

            // Allow fire-and-forget non-id replies in queue to drain into Sent.
            var spin = 0;
            while (Queue.SendQueue.Reader.Count > 0 && spin++ < 50)
            {
                await Task.Delay(10);
            }
        }

        public void Dispose()
        {
            _cts.Cancel();
            try { _pumpTask.Wait(TimeSpan.FromSeconds(1)); } catch { }
            _cts.Dispose();
            Provider.Dispose();
        }

        public async ValueTask DisposeAsync()
        {
            _cts.Cancel();
            try { await _pumpTask.WaitAsync(TimeSpan.FromSeconds(1)); } catch { }
            _cts.Dispose();
            await Provider.DisposeAsync();
        }
    }

    private sealed class FakeDataFetcher(
        SongDb<MaiMaiSong> songDb,
        string nickname,
        Dictionary<(long Id, int LevelIdx), SongScore> scores,
        DxRating? rating = null,
        Exception? ratingException = null,
        Exception? scoresException = null) : DataFetcher(songDb)
    {
        public override Task<DxRating> GetRating(ResolvedPlayer player)
        {
            if (ratingException is not null) throw ratingException;
            return Task.FromResult(rating ?? new DxRating
            {
                Nickname = nickname,
                OldScores = scores.Values.ToList(),
                NewScores = []
            });
        }

        public override Task<(string? Nickname, Dictionary<(long Id, int LevelIdx), SongScore> Scores)> GetScores(ResolvedPlayer player)
        {
            if (scoresException is not null) throw scoresException;
            return Task.FromResult<(string?, Dictionary<(long, int), SongScore>)>((nickname, scores));
        }
    }

    private sealed class TestBotDriver(
        IServiceProvider serviceProvider,
        DictionaryProvider dict,
        MessageSenderProvider sender,
        MessageQueueProvider queue)
        : BotDriver.BotDriver(serviceProvider, [], dict, sender, queue)
    {
        public List<(long MessageId, string EmojiId, bool Set)> EmojiCalls { get; } = [];

        public override Task SetMessageEmojiLikeAsync(long messageId, string emojiId = DefaultAckEmojiId, bool set = true, CancellationToken cancellationToken = default)
        {
            EmojiCalls.Add((messageId, emojiId, set));
            return Task.CompletedTask;
        }

        protected override Task RecvMessage() => Task.CompletedTask;
        protected override Task SendMessage() => Task.CompletedTask;
    }

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    #endregion
}
