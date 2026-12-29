using System;
using System.Collections.Generic;
using System.Dynamic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Marisa.BotDriver.DI.Message;
using Marisa.BotDriver.Entity.Message;
using Marisa.BotDriver.Entity.MessageData;
using Marisa.BotDriver.Entity.MessageSender;
using Marisa.Plugin.Chunithm;
using Marisa.Plugin.MaiMaiDx;
using Marisa.Plugin.Shared.Chunithm;
using Marisa.Plugin.Shared.Chunithm.DataFetcher;
using Marisa.Plugin.Shared.MaiMaiDx;
using Marisa.Plugin.Shared.Util;
using Marisa.Plugin.Shared.Util.SongDb;
using Marisa.Plugin.Shared.Versus;
using Microsoft.Extensions.DependencyInjection;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using NUnit.Framework;

namespace Marisa.Plugin.Test;

public class Stage2ChatAndChuniTest
{
    private sealed class FakeTimeProvider(DateTimeOffset startUtc) : TimeProvider
    {
        public DateTimeOffset NowUtc { get; set; } = startUtc;
        public override DateTimeOffset GetUtcNow() => NowUtc;
        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
    }

    private sealed class StubChunithmFetcher(SongDb<ChunithmSong> songDb) : DataFetcher(songDb)
    {
        public override Task<ChunithmRating> GetRating(ResolvedPlayer player) =>
            throw new NotSupportedException();

        public override Task<Dictionary<(long Id, int LevelIdx), ChunithmScore>> GetScores(ResolvedPlayer player) =>
            throw new NotSupportedException();
    }

    private string _tempDir = "";
    private ServiceProvider _serviceProvider = null!;

    [SetUp]
    public void SetUp()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"marisa-stage2-chat-chuni-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
        _serviceProvider = new ServiceCollection().BuildServiceProvider();
        MarisaChat.Sessions.Clear();
        MarisaChat.ContextBuffer.Clear();
    }

    [TearDown]
    public void TearDown()
    {
        MarisaChat.Sessions.Clear();
        MarisaChat.ContextBuffer.Clear();
        _serviceProvider.Dispose();
        if (Directory.Exists(_tempDir))
        {
            try { Directory.Delete(_tempDir, recursive: true); } catch { }
        }
    }

    private static Message CreateGroupMessage(long groupId, long senderId, string senderName, string text, long msgId, long? quoteId = null)
    {
        var parts = new List<MessageData> { new MessageDataId(msgId, 0) };
        if (quoteId.HasValue)
        {
            parts.Add(new MessageDataOneBotSegment("reply", new Dictionary<string, object?> { ["id"] = quoteId.Value }, MessageDataType.Quote));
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

    private static MaiMaiSong MakeMaiSong(long id, string title, string type, double[] constants, bool isNew = false)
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
            charts = constants.Select(_ => new { charter = "TEST", notes = new long[] { 300, 30, 50, 20 } }).ToArray(),
            basic_info = new
            {
                title,
                artist = "Artist",
                genre = "舞萌",
                bpm = 180L,
                release_date = "2025-01-01",
                from = isNew ? "maimai でらっくす PRiSM PLUS" : "maimai FiNALE",
                is_new = isNew
            }
        };

        dynamic dyn = JsonConvert.DeserializeObject<ExpandoObject>(JsonConvert.SerializeObject(obj))!;
        return new MaiMaiSong(dyn);
    }

    private static ChunithmSong MakeChuSong(long id, string title, string genre, string version, double masDs, double? ultDs = null)
    {
        var beatmaps = new List<object>
        {
            new { Constant = 4.0, Charter = "-", LevelStr = "4", LevelName = "BASIC", ChartName = "", Bpm = "180", MaxCombo = 200L },
            new { Constant = 8.0, Charter = "-", LevelStr = "8", LevelName = "ADVANCED", ChartName = "", Bpm = "180", MaxCombo = 400L },
            new { Constant = 12.0, Charter = "EXP", LevelStr = "12", LevelName = "EXPERT", ChartName = "", Bpm = "180", MaxCombo = 800L },
            new { Constant = masDs, Charter = "MAS", LevelStr = masDs >= 14.5 ? "14+" : "14", LevelName = "MASTER", ChartName = "", Bpm = "180", MaxCombo = 1200L }
        };
        if (ultDs.HasValue)
        {
            beatmaps.Add(new { Constant = ultDs.Value, Charter = "ULT", LevelStr = "15", LevelName = "ULTIMA", ChartName = "", Bpm = "180", MaxCombo = 1500L });
        }

        var obj = new
        {
            Id = id,
            Title = title,
            Artist = "Composer",
            Genre = genre,
            Version = version,
            Beatmaps = beatmaps
        };

        dynamic dyn = JsonConvert.DeserializeObject<ExpandoObject>(JsonConvert.SerializeObject(obj))!;
        return new ChunithmSong(dyn);
    }

    private static ChunithmScore MakeChuScore(long id, string title, long levelIdx, string diff, decimal ds, int ach, string fc = "")
        => new()
        {
            Id = id,
            Title = title,
            LevelIndex = levelIdx,
            LevelLabel = diff,
            Level = ds >= 14.5m ? "14+" : "14",
            Constant = ds,
            Achievement = ach,
            Fc = fc
        };

    // ─── 1. Universal BotCardSnapshot Injection Across All Card Kinds ───

    [TestCase(BotCardKind.MaiMaiTrueBreak50, "maimai", "舞萌DX 真绝赞50", "Top50真绝赞合计 1820，榜首系ぎて 68个真绝赞")]
    [TestCase(BotCardKind.MaiMaiSessionReport, "maimai", "出勤战报", "Rating 16124 -> 16158 (+34)，新进B50 2首，自动验收课题1项")]
    [TestCase(BotCardKind.MaiMaiPlate, "maimai", "彩将完成表", "总计 85 谱，已完成 80 谱，剩余 5 谱未SSS")]
    [TestCase(BotCardKind.MaiMaiKadai, "maimai", "舞萌课题", "3首14+课题，目标SSS+，布置人Alice")]
    [TestCase(BotCardKind.MaiMaiValueAnalysis, "maimai", "B50含金量分析", "综合评级S+，14.9占比22%，AP率38%")]
    [TestCase(BotCardKind.MaiMaiVersus, "maimai", "舞萌对战", "Alice vs Bob：12胜 5负 1平")]
    [TestCase(BotCardKind.MaiMaiChartGuide, "maimai", "larva · 等号闪电防蹭", "共2盘，盘1步序3b(L),7b(R)，滑条3b-6[16:1]")]
    [TestCase(BotCardKind.ChunithmB50, "chunithm", "中二节奏 B50", "Rating 16.85 | B30均分 16.92 | N20均分 16.74")]
    [TestCase(BotCardKind.ChunithmOp, "chunithm", "中二节奏 OP统计 (全曲总览)", "OP: 95120.50 / 100000.00 (95.12%)")]
    [TestCase(BotCardKind.ChunithmVersus, "chunithm", "中二对战 · Titania", "Alice 1009500 VS Bob 1008200，胜者Alice")]
    [TestCase(BotCardKind.ChunithmSummary, "chunithm", "中二节奏 base 14.5-15.0 完成表", "谱面 42 张，已打 40，SSS+ 18，AJ 12")]
    public async Task BuildTurnsAsync_Should_Inject_Structured_Context_For_Every_BotCardKind(
        BotCardKind kind,
        string game,
        string title,
        string summary)
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 17, 10, 0, 0, TimeSpan.Zero));
        var cardStore = new BotCardSnapshotStore(timeProvider: clock);
        var scoreCache = new MaiMaiPlayerScoreCache(timeProvider: clock, cardSnapshotStore: cardStore);

        const long groupId = 900101;
        const long cardMsgId = 50001;
        var card = new BotCardSnapshot(
            Kind: kind,
            Game: game,
            OwnerQq: 100002,
            OwnerName: "测试玩家",
            Title: title,
            StructuredSummary: summary,
            CapturedAtUtc: clock.NowUtc);
        cardStore.Record(groupId, cardMsgId, card);

        var msg = CreateGroupMessage(groupId, 100001, "群友A", "锐评一下这张图", msgId: 50002, quoteId: cardMsgId);
        var built = await MarisaChat.BuildTurnsAsync(
            msg,
            "锐评一下这张图",
            parentBotMessageId: null,
            _serviceProvider,
            playerScoreCache: scoreCache,
            cardSnapshotStore: cardStore);

        Assert.That(built.QuotedCardSnapshot, Is.Not.Null);
        Assert.That(built.QuotedCardSnapshot!.Kind, Is.EqualTo(kind));
        Assert.That(built.Turns.Count, Is.EqualTo(1));

        var promptText = built.Turns[0].Content;
        Assert.That(promptText, Does.Contain($"[引用卡片结构化数据: kind={kind}, title={title}, owner=测试玩家]"));
        Assert.That(promptText, Does.Contain(summary));
        Assert.That(built.ExplicitImages, Is.Empty, "命中卡片快照不应再把模糊卡片图塞给视觉模型");
        Assert.That(built.RecentImages, Is.Empty, "命中卡片快照不应拉入群内无关近期图片");
    }

    [Test]
    public async Task BuildTurnsAsync_Should_Preserve_QuotedCard_Across_MultiTurn_Reply_Chain()
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 17, 10, 30, 0, TimeSpan.Zero));
        var cardStore = new BotCardSnapshotStore(timeProvider: clock);
        var scoreCache = new MaiMaiPlayerScoreCache(timeProvider: clock, cardSnapshotStore: cardStore);

        const long groupId = 900202;
        const long cardMsgId = 60001;
        const long botReply1Id = 60010;
        const long botReply2Id = 60020;

        var chuniOp = new BotCardSnapshot(
            Kind: BotCardKind.ChunithmOp,
            Game: "chunithm",
            OwnerQq: 200002,
            OwnerName: "中二佬",
            Title: "中二节奏 OP统计 (定数 14.5-15.0)",
            StructuredSummary: "OP: 3420.50 / 3600.00 (95.01%) | 距理论差 179.50 | 缺口: Titania(MASTER 15.0) 1006500",
            CapturedAtUtc: clock.NowUtc);
        cardStore.Record(groupId, cardMsgId, chuniOp);

        // Turn 1: direct quote of the Chunithm OP card
        var msg1 = CreateGroupMessage(groupId, 200001, "群友B", "帮我锐评一下", msgId: 60002, quoteId: cardMsgId);
        var turn1 = await MarisaChat.BuildTurnsAsync(msg1, "帮我锐评一下", null, _serviceProvider, scoreCache, cardSnapshotStore: cardStore);
        Assert.That(turn1.QuotedCardSnapshot?.Kind, Is.EqualTo(BotCardKind.ChunithmOp));
        Assert.That(turn1.Turns[^1].Content, Does.Contain("3420.50 / 3600.00"));

        // Simulate MarisaChat recording Turn 1 session & linking bot reply -> card snapshot
        MarisaChat.Sessions.Record(botReply1Id, null, groupId, turn1.SessionSummary, "OP 95% 很强，但 Titania 才 1006500 拖后腿了。");
        MarisaChat.RecordSentReplyCardSnapshots(groupId, botReply1Id, turn1.QuotedCardSnapshot, null, 200001, "群友B", cardStore, clock);

        // Turn 2: quote Marisa's reply (parentBotMessageId = botReply1Id)
        var msg2 = CreateGroupMessage(groupId, 200001, "群友B", "那 Titania 能提多少？", msgId: 60011, quoteId: botReply1Id);
        var turn2 = await MarisaChat.BuildTurnsAsync(msg2, "那 Titania 能提多少？", parentBotMessageId: botReply1Id, _serviceProvider, scoreCache, cardSnapshotStore: cardStore);

        Assert.That(turn2.QuotedCardSnapshot, Is.Not.Null);
        Assert.That(turn2.QuotedCardSnapshot!.Kind, Is.EqualTo(BotCardKind.ChunithmOp));
        Assert.That(turn2.Turns.Count, Is.EqualTo(3), "应包含 Turn1 user/assistant + Turn2 user");
        Assert.That(turn2.Turns[^1].Content, Does.Contain("[引用卡片结构化数据: kind=ChunithmOp"));
        Assert.That(turn2.Turns[^1].Content, Does.Contain("Titania(MASTER 15.0) 1006500"));

        // Link Turn 2 reply -> card snapshot, verify Turn 3 still inherits it
        MarisaChat.Sessions.Record(botReply2Id, botReply1Id, groupId, turn2.SessionSummary, "推到 AJC 能涨一大截。");
        MarisaChat.RecordSentReplyCardSnapshots(groupId, botReply2Id, turn2.QuotedCardSnapshot, null, 200001, "群友B", cardStore, clock);

        var msg3 = CreateGroupMessage(groupId, 200001, "群友B", "还有别的缺口吗", msgId: 60021, quoteId: botReply2Id);
        var turn3 = await MarisaChat.BuildTurnsAsync(msg3, "还有别的缺口吗", parentBotMessageId: botReply2Id, _serviceProvider, scoreCache, cardSnapshotStore: cardStore);
        Assert.That(turn3.QuotedCardSnapshot?.Kind, Is.EqualTo(BotCardKind.ChunithmOp));
        Assert.That(turn3.Turns[^1].Content, Does.Contain("3420.50 / 3600.00"));
    }

    [Test]
    public async Task ChartGuideTool_Should_Record_BotCardSnapshot_And_Support_Quoting_Bot_Guide_Reply()
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 17, 11, 0, 0, TimeSpan.Zero));
        var cardStore = new BotCardSnapshotStore(timeProvider: clock);
        var scoreCache = new MaiMaiPlayerScoreCache(timeProvider: clock, cardSnapshotStore: cardStore);

        var aliasPath = Path.Combine(_tempDir, "aliases.tsv");
        File.WriteAllText(aliasPath, "larva\t毛毛虫\n");
        var songDb = new SongDb<MaiMaiSong>(aliasPath, Path.Combine(_tempDir, "tmp_aliases.tsv"), () =>
        [
            MakeMaiSong(746, "larva", "SD", [7.0, 9.9, 12.9, 14.8])
        ]);

        var capture = new MaiMaiChartGuideCapture();
        var tool = MaiMaiChartGuideTool.CreateManualRenderer(
            songDb,
            () => Ma2ChartCatalog.Default,
            capture,
            renderHtmlPngAsync: (_, _, _) => Task.FromResult("RkFLRV9QTkc="));

        var toolResult = await tool(JObject.Parse("""
        {
          "title": "larva · 等号闪电怎么防蹭",
          "song_id": 746,
          "level_index": 3,
          "panels": [
            {
              "title": "先拍第二组再划",
              "badge": "16:1",
              "steps": [
                { "key": "3b", "order": 1, "hand": "L" },
                { "key": "7b", "order": 1, "hand": "R" }
              ],
              "slides": [
                { "notation": "3b-6[16:1]", "hand": "L", "timing": "16:1", "order": 1 }
              ]
            }
          ],
          "tips": ["拍完第一组3/7先抬手别蹭"]
        }
        """), CancellationToken.None);

        Assert.That(toolResult["rendered"]?.Value<bool>(), Is.True);
        Assert.That(capture.Outcome, Is.Not.Null);
        Assert.That(capture.Outcome!.SongTitle, Is.EqualTo("larva"));
        Assert.That(capture.Outcome.Difficulty, Is.EqualTo("MASTER"));
        Assert.That(capture.Outcome.StructuredSummary, Does.Contain("larva"));
        Assert.That(capture.Outcome.StructuredSummary, Does.Contain("3b-6[16:1]"));

        const long groupId = 900303;
        const long guideMsgId = 70001;
        MarisaChat.Sessions.Record(guideMsgId, null, groupId, "毛毛虫等号怎么打", "先抬手别蹭。");
        MarisaChat.RecordSentReplyCardSnapshots(groupId, guideMsgId, null, capture.Outcome, 300001, "提问者", cardStore, clock);

        Assert.That(cardStore.TryGet(groupId, guideMsgId, out var recorded), Is.True);
        Assert.That(recorded.Kind, Is.EqualTo(BotCardKind.MaiMaiChartGuide));
        Assert.That(recorded.StructuredSummary, Does.Contain("先拍第二组再划"));

        // Follow-up quoting Marisa's ChartGuide message (parentBotMessageId = guideMsgId)
        var followUp = CreateGroupMessage(groupId, 300001, "提问者", "那8b是哪只手拍", msgId: 70002, quoteId: guideMsgId);
        var built = await MarisaChat.BuildTurnsAsync(followUp, "那8b是哪只手拍", parentBotMessageId: guideMsgId, _serviceProvider, scoreCache, cardSnapshotStore: cardStore);

        Assert.That(built.QuotedCardSnapshot?.Kind, Is.EqualTo(BotCardKind.MaiMaiChartGuide));
        Assert.That(built.Turns[^1].Content, Does.Contain("[引用卡片结构化数据: kind=MaiMaiChartGuide"));
        Assert.That(built.Turns[^1].Content, Does.Contain("3b-6[16:1]"));
    }

    // ─── 2. MaiMaiPlayerChatTools QuotedCardSnapshot Target Resolution ───

    [Test]
    public async Task MaiMaiPlayerChatTools_Should_Resolve_Quoted_MaiMaiCard_Owner_And_Ignore_Chunithm_Or_ChartGuide()
    {
        var aliasPath = Path.Combine(_tempDir, "mai_aliases.tsv");
        File.WriteAllText(aliasPath, "");
        var songDb = new SongDb<MaiMaiSong>(aliasPath, Path.Combine(_tempDir, "mai_tmp.tsv"), () =>
        [
            MakeMaiSong(834, "PANDORA PARADOXXX", "SD", [7.5, 11.5, 13.9, 14.9, 15.0])
        ]);

        var fetchedTargets = new List<MaiMaiPlayerTarget>();
        Task<MaiMaiPlayerScoreDataset> FakeFetcher(MaiMaiPlayerTarget target, CancellationToken _)
        {
            fetchedTargets.Add(target);
            return Task.FromResult(new MaiMaiPlayerScoreDataset(
                Nickname: $"Player-{target.Qq}",
                Source: "DivingFish",
                Scope: "all_scores",
                TargetQq: target.Qq,
                TargetUsername: target.Username,
                Scores: new Dictionary<(long, int), SongScore>(),
                PublicOldScores: null,
                PublicNewScores: null,
                PrivacyNote: null,
                FetchedAt: DateTimeOffset.UtcNow));
        }

        // 1. Quoted MaiMaiTrueBreak50 card owned by QQ 400002 -> auto resolves to 400002!
        var tb50Card = new BotCardSnapshot(
            BotCardKind.MaiMaiTrueBreak50, "maimai", 400002, "绝赞王", "真绝赞50", "summary", DateTimeOffset.UtcNow);
        var tools1 = new MaiMaiPlayerChatTools(
            songDb,
            new MaiMaiPlayerContext(SenderQq: 400001, MentionedQqs: [], QuotedCardSnapshot: tb50Card),
            cache: new MaiMaiPlayerScoreCache(),
            scoreFetcher: FakeFetcher);
        var res1 = await tools1.GetPlayerB50Async(new JObject { ["target"] = "auto" });
        Assert.That(res1["found"]?.Value<bool>(), Is.True);
        Assert.That(res1["targetResolved"]?.Value<string>(), Is.EqualTo("quoted"));
        Assert.That(fetchedTargets[^1].Qq, Is.EqualTo(400002));

        // 2. Quoted ChunithmB50 card -> auto falls back to sender (400001), quoted returns error
        var chuniCard = new BotCardSnapshot(
            BotCardKind.ChunithmB50, "chunithm", 400002, "中二佬", "中二B50", "summary", DateTimeOffset.UtcNow);
        var tools2 = new MaiMaiPlayerChatTools(
            songDb,
            new MaiMaiPlayerContext(SenderQq: 400001, MentionedQqs: [], QuotedCardSnapshot: chuniCard),
            cache: new MaiMaiPlayerScoreCache(),
            scoreFetcher: FakeFetcher);
        var res2Auto = await tools2.GetPlayerB50Async(new JObject { ["target"] = "auto" });
        Assert.That(res2Auto["targetResolved"]?.Value<string>(), Is.EqualTo("self"));
        Assert.That(fetchedTargets[^1].Qq, Is.EqualTo(400001));

        var res2Quoted = await tools2.GetPlayerB50Async(new JObject { ["target"] = "quoted" });
        Assert.That(res2Quoted["found"]?.Value<bool>(), Is.False);

        // 3. Quoted MaiMaiChartGuide -> does NOT hijack auto target
        var guideCard = new BotCardSnapshot(
            BotCardKind.MaiMaiChartGuide, "maimai", 400002, "提问者", "手序图", "summary", DateTimeOffset.UtcNow);
        var tools3 = new MaiMaiPlayerChatTools(
            songDb,
            new MaiMaiPlayerContext(SenderQq: 400001, MentionedQqs: [], QuotedCardSnapshot: guideCard),
            cache: new MaiMaiPlayerScoreCache(),
            scoreFetcher: FakeFetcher);
        var res3 = await tools3.GetPlayerB50Async(new JObject { ["target"] = "auto" });
        Assert.That(res3["targetResolved"]?.Value<string>(), Is.EqualTo("self"));
        Assert.That(fetchedTargets[^1].Qq, Is.EqualTo(400001));
    }

    // ─── 3. MaiMaiPlayerScoreCache Unified Cache + BotCardSnapshotStore Bridge ───

    [Test]
    public async Task MaiMaiPlayerScoreCache_Should_Bridge_B50Snapshot_To_BotCardStore_And_Use_UnifiedCache()
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 17, 12, 0, 0, TimeSpan.Zero));
        var cardStore = new BotCardSnapshotStore(timeProvider: clock);
        var storageFile = Path.Combine(_tempDir, "b50-snapshots.json");
        var cache = new MaiMaiPlayerScoreCache(
            timeProvider: clock,
            storagePath: storageFile,
            cardSnapshotStore: cardStore);

        var rating = new DxRating
        {
            Nickname = "Alice",
            OldScores =
            [
                new SongScore { Id = 834, Title = "PANDORA PARADOXXX", Type = "SD", LevelIdx = 3, Constant = 14.9, Achievement = 100.5123, Fc = "ap" }
            ],
            NewScores =
            [
                new SongScore { Id = 11820, Title = "Xaleid◆scopiX", Type = "DX", LevelIdx = 3, Constant = 14.9, Achievement = 100.6000, Fc = "app" }
            ]
        };

        var snap = MaiMaiB50Snapshot.FromDxRating(
            location: 88001,
            botMessageId: 91001,
            targetQq: 500001,
            targetUsername: null,
            source: "DivingFish",
            rating: rating,
            songDb: null,
            now: clock.NowUtc);

        cache.RecordSentB50Snapshot(snap);

        // Bridged into BotCardSnapshotStore automatically
        Assert.That(cardStore.TryGet(88001, 91001, out var bridgedCard), Is.True);
        Assert.That(bridgedCard.Kind, Is.EqualTo(BotCardKind.MaiMaiB50));
        Assert.That(bridgedCard.OwnerQq, Is.EqualTo(500001));
        Assert.That(bridgedCard.OwnerName, Is.EqualTo("Alice"));
        Assert.That(bridgedCard.StructuredSummary, Does.Contain("PANDORA PARADOXXX"));
        Assert.That(bridgedCard.Payload, Is.TypeOf<MaiMaiB50Snapshot>());

        // LinkSessionReplyToSnapshot also links inside BotCardSnapshotStore
        cache.LinkSessionReplyToSnapshot(88001, 91002, snap);
        Assert.That(cardStore.TryGetByReply(88001, 91002, out var linkedCard), Is.True);
        Assert.That(linkedCard.Kind, Is.EqualTo(BotCardKind.MaiMaiB50));

        // Unified cache GetOrFetchAsync + Invalidate(qq)
        var calls = 0;
        var d1 = await cache.GetOrFetchAsync("qq:500001", _ =>
        {
            calls++;
            return Task.FromResult(new MaiMaiPlayerScoreDataset(
                "Alice", "DivingFish", "all_scores", 500001, null,
                new Dictionary<(long, int), SongScore>(), null, null, null, clock.NowUtc));
        });
        var d2 = await cache.GetOrFetchAsync("qq:500001", _ =>
        {
            calls++;
            return Task.FromResult(d1);
        });
        Assert.That(calls, Is.EqualTo(1));
        Assert.That(ReferenceEquals(d1, d2), Is.True);

        await cache.GetOrFetchAsync("user:alice_u", _ => Task.FromResult(new MaiMaiPlayerScoreDataset(
            "Alice", "DivingFish", "all_scores", 500001, "alice_u",
            new Dictionary<(long, int), SongScore>(), null, null, null, clock.NowUtc)));

        cache.Invalidate(500001);
        Assert.That(cache.TryGetCachedPlayerScores("qq:500001", out _), Is.False);
        Assert.That(cache.TryGetCachedPlayerScores("user:alice_u", out _), Is.False);
    }

    // ─── 4. Chunithm Card Snapshots & Compact PlayerSnapshotStore Persistence ───

    [Test]
    public async Task Chunithm_Snapshot_Builders_And_Compact_PlayerSnapshot_Should_Work_EndToEnd()
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 17, 13, 0, 0, TimeSpan.Zero));
        var songs = new List<ChunithmSong>
        {
            MakeChuSong(101, "Titania", "ORIGINAL", "NEW", masDs: 15.0, ultDs: 15.3),
            MakeChuSong(102, "祈 -我ら神祖と共に歩む者なり-", "ORIGINAL", "SUN", masDs: 15.4)
        };
        var scores = new Dictionary<(long Id, int LevelIdx), ChunithmScore>
        {
            [(101, 3)] = MakeChuScore(101, "Titania", 3, "MASTER", 15.0m, 1_010_000, "alljusticecritical"),
            [(101, 4)] = MakeChuScore(101, "Titania", 4, "ULTIMA", 15.3m, 1_008_500, "alljustice"),
            [(102, 3)] = MakeChuScore(102, "祈 -我ら神祖と共に歩む者なり-", 3, "MASTER", 15.4m, 1_006_000, "fullcombo")
        };

        // 1. Exact OP formula check: 15.0 AJC == 5 * 15.0 + 15.0 == 90.00
        Assert.That(Chunithm.Chunithm.CalcMaxOverPower(15.0), Is.EqualTo(90.0).Within(1e-6));
        Assert.That(Chunithm.Chunithm.CalcOverPower(scores[(101, 3)], 15.0), Is.EqualTo(90.0).Within(1e-6));

        // 2. ChunithmB50 snapshot
        var rating = new ChunithmRating
        {
            IsB50 = true,
            DataSource = "Lxns",
            Username = "ChuMaster",
            Records = new Records
            {
                Best = [scores[(101, 3)], scores[(101, 4)]],
                Recent = [scores[(102, 3)]]
            }
        };
        var b50Card = Chunithm.Chunithm.BuildB50CardSnapshot(rating, 600001, null, clock.NowUtc);
        Assert.That(b50Card.Kind, Is.EqualTo(BotCardKind.ChunithmB50));
        Assert.That(b50Card.Game, Is.EqualTo("chunithm"));
        Assert.That(b50Card.OwnerQq, Is.EqualTo(600001));
        Assert.That(b50Card.StructuredSummary, Does.Contain("ChuMaster"));
        Assert.That(b50Card.StructuredSummary, Does.Contain("Titania"));

        // Username query clears OwnerQq
        var userB50Card = Chunithm.Chunithm.BuildB50CardSnapshot(rating, 600001, "df_user", clock.NowUtc);
        Assert.That(userB50Card.OwnerQq, Is.Null);
        Assert.That(userB50Card.ExtraData?["targetUsername"], Is.EqualTo("df_user"));

        // 3. ChunithmOp snapshot (deduplicates per song: 2 songs, not 9 difficulty charts!)
        var allCharts = songs
            .SelectMany(song => song.Constants.Select((c, i) => (c, i, song)))
            .ToList();
        var opCard = Chunithm.Chunithm.BuildOpCardSnapshot("全曲总览", allCharts, scores, 600001, "ChuMaster", clock.NowUtc);
        Assert.That(opCard.Kind, Is.EqualTo(BotCardKind.ChunithmOp));
        Assert.That(opCard.StructuredSummary, Does.Contain("曲目: 2 首 (已打 2, 未打 0)"));
        Assert.That(opCard.StructuredSummary, Does.Contain("OP:"));

        // 4. ChunithmSummary snapshot
        var grouped = allCharts
            .Where(x => x.c >= 15.0)
            .GroupBy(x => x.c.ToString("F1", CultureInfo.InvariantCulture))
            .ToList();
        var sumCard = Chunithm.Chunithm.BuildSummaryCardSnapshot("base 15.0-15.4 完成表", grouped, scores, 600001, "ChuMaster", clock.NowUtc);
        Assert.That(sumCard.Kind, Is.EqualTo(BotCardKind.ChunithmSummary));
        Assert.That(sumCard.StructuredSummary, Does.Contain("谱面: 3 张 (已打 3, 未打 0"));
        Assert.That(sumCard.StructuredSummary, Does.Contain("AJC:1"));

        // 5. ChunithmVersus snapshots (Single & Batch)
        var vsChart = ChunithmVersusCatalog.FindChart(songs[0], 3)!;
        var pLeft = new VersusPlayer<ChunithmScore>(600001, "ChuMaster", scores);
        var pRight = new VersusPlayer<ChunithmScore>(600002, "Rival", new Dictionary<(long, int), ChunithmScore>
        {
            [(101, 3)] = MakeChuScore(101, "Titania", 3, "MASTER", 15.0m, 1_008_000, "fullcombo")
        });
        var single = ChunithmVersusBatch.GetSingle(vsChart, pLeft, pRight);
        var vsSingleCard = Chunithm.Chunithm.BuildVersusSingleCardSnapshot(single, 600001, clock.NowUtc);
        Assert.That(vsSingleCard.Kind, Is.EqualTo(BotCardKind.ChunithmVersus));
        Assert.That(vsSingleCard.StructuredSummary, Does.Contain("胜者: ChuMaster"));
        Assert.That(vsSingleCard.StructuredSummary, Does.Contain("分差: 2000"));

        var batch = new ChunithmVersusBatch("15.0", "NEW", "定数降序", [vsChart], pLeft, pRight);
        var vsBatchCard = Chunithm.Chunithm.BuildVersusBatchCardSnapshot(batch, 1, 600001, clock.NowUtc);
        Assert.That(vsBatchCard.Kind, Is.EqualTo(BotCardKind.ChunithmVersus));
        Assert.That(vsBatchCard.StructuredSummary, Does.Contain("ChuMaster 胜 1"));

        // 6. Compact Chunithm PlayerSnapshotStore persistence in isolated temp dir (never touches real E:\MarisaBot-data!)
        var snapshotStore = new PlayerSnapshotStore(dataRoot: _tempDir, timeProvider: clock);
        var aliasPath = Path.Combine(_tempDir, "chu_aliases.tsv");
        File.WriteAllText(aliasPath, "");
        var chuSongDb = new SongDb<ChunithmSong>(aliasPath, Path.Combine(_tempDir, "chu_tmp.tsv"), () => songs);
        var stubFetcher = new StubChunithmFetcher(chuSongDb);

        var boundPlayer = new ResolvedPlayer(600001, null, true, stubFetcher);
        var saved = await Chunithm.Chunithm.TrySaveChunithmPlayerSnapshotAsync(
            boundPlayer, scores, ratingOverride: 17.15m, store: snapshotStore, timeProvider: clock);
        Assert.That(saved, Is.True);

        var loaded = await snapshotStore.TryLoadAsync("chunithm", 600001);
        Assert.That(loaded, Is.Not.Null);
        Assert.That(loaded!.Game, Is.EqualTo("chunithm"));
        Assert.That(loaded.Rating, Is.EqualTo(1715));
        Assert.That(loaded.Entries.Count, Is.EqualTo(3));
        Assert.That(loaded.Entries.Single(e => e.SongId == 101 && e.LevelIdx == 3).Ach10000, Is.EqualTo(1_010_000));
        Assert.That(loaded.Entries.Single(e => e.SongId == 101 && e.LevelIdx == 3).FcByte, Is.EqualTo(4));

        // 5-minute write throttle skips immediate duplicate write
        var savedAgain = await Chunithm.Chunithm.TrySaveChunithmPlayerSnapshotAsync(
            boundPlayer, scores, store: snapshotStore, timeProvider: clock);
        Assert.That(savedAgain, Is.False);

        // Username-only queries never persist QQ snapshots
        var usernamePlayer = new ResolvedPlayer(600001, "someone_else", false, stubFetcher);
        var savedUser = await Chunithm.Chunithm.TrySaveChunithmPlayerSnapshotAsync(
            usernamePlayer, scores, store: snapshotStore, timeProvider: clock, forceWrite: true);
        Assert.That(savedUser, Is.False);
    }
}
