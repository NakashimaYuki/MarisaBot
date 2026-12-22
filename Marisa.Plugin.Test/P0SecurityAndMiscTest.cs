using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Marisa.Backend.OneBot;
using Marisa.BotDriver;
using Marisa.BotDriver.DI;
using Marisa.BotDriver.DI.Message;
using Marisa.BotDriver.Entity.Message;
using Marisa.BotDriver.Entity.MessageData;
using Marisa.BotDriver.Entity.MessageSender;
using Marisa.BotDriver.Plugin;
using Marisa.BotDriver.Plugin.Attributes;
using Marisa.BotDriver.Plugin.Trigger;
using Marisa.Configuration;
using Marisa.Database;
using Marisa.Plugin.Shared.Interface;
using Marisa.Plugin.Shared.Osu;
using Marisa.Plugin.Shared.Util.SongDb;
using Microsoft.Extensions.DependencyInjection;
using NUnit.Framework;
using SixLabors.ImageSharp;
using BlackListEntity = Marisa.Database.Entity.BlackList;
using GamePlugin = Marisa.Plugin.Game.Game;
using OngekiPlugin = Marisa.Plugin.Ongeki.Ongeki;
using OsuPlugin = Marisa.Plugin.Osu.Osu;
using ArcaeaResourceManager = Marisa.Plugin.Shared.Arcaea.ResourceManager;
using OngekiResourceManager = Marisa.Plugin.Shared.Ongeki.ResourceManager;

namespace Marisa.Plugin.Test;

[TestFixture]
[NonParallelizable]
public class P0SecurityAndMiscTest
{
    private const long CommanderQq = 900001;
    private const long NormalUserQq = 900002;
    private const long BotQq = 999888777;

    private string _testRoot = null!;
    private string _sourceConfig = null!;

    [SetUp]
    public void SetUp()
    {
        _testRoot = Path.Combine(Path.GetTempPath(), nameof(P0SecurityAndMiscTest), Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_testRoot);
        Directory.CreateDirectory(Path.Combine(_testRoot, "Guess"));
        Directory.CreateDirectory(Path.Combine(_testRoot, "arcaea", "cover"));
        Directory.CreateDirectory(Path.Combine(_testRoot, "ongeki", "cover"));

        _sourceConfig = Path.GetFullPath(Path.Combine(TestContext.CurrentContext.TestDirectory, "../../../..", "Marisa.StartUp/config.yaml"));
        var configPath = Path.Combine(_testRoot, "config.yaml");
        File.WriteAllText(configPath, $$"""
            tempPath: '{{_testRoot}}'
            databasePath: p0-sec-misc-test.db
            commander:
              - {{CommanderQq}}
            onebot:
              endpoint: ws://127.0.0.1:3001
              token: unit-test-secret-token-xyz
              selfId: '{{BotQq}}'
            game:
              tempPath: '{{_testRoot}}'
            arcaea:
              resourcePath: '{{Path.Combine(_testRoot, "arcaea")}}'
              tempPath: '{{Path.Combine(_testRoot, "arcaea")}}'
            ongeki:
              resourcePath: '{{Path.Combine(_testRoot, "ongeki")}}'
              tempPath: '{{Path.Combine(_testRoot, "ongeki")}}'
            """);

        ConfigurationManager.SetConfigFilePath(configPath);
        ResetMessageDispatcherCache();
        BlackList.ResetCache();
        OsuApi.ResetTokenCacheForTest();
    }

    [TearDown]
    public void TearDown()
    {
        BlackList.ResetCache();
        OsuApi.ResetTokenCacheForTest();
        ResetMessageDispatcherCache();
        ConfigurationManager.SetConfigFilePath(_sourceConfig);

        try
        {
            if (Directory.Exists(_testRoot))
            {
                Directory.Delete(_testRoot, true);
            }
        }
        catch
        {
            // Ignore transient Realm lock on temp directory cleanup
        }
    }

    #region BlackList & Command Security (P0-1)

    [Test]
    public async Task BlackList_BanList_RequiresCommanderAuthorization()
    {
        using (var realm = BotDbContext.OpenRealm())
        {
            realm.Write(() => realm.AddWithAutoId(new BlackListEntity(777001)));
        }

        var sent = await DispatchSequentiallyAsync(
            [typeof(BlackList)],
            (NormalUserQq, 10001, ":ban list"),
            (CommanderQq, 10001, ":ban list"));

        Assert.That(sent, Has.Count.EqualTo(2));
        Assert.That(sent[0].MessageChain.ToString(), Is.EqualTo("你没有资格。"));
        Assert.That(sent[0].MessageChain.ToString(), Does.Not.Contain("777001"));
        Assert.That(sent[1].MessageChain.ToString(), Does.Contain("777001"));
    }

    [Test]
    public async Task BlackList_BanDeduplicates_AndUnBanRemovesAllDuplicateRecords()
    {
        const long targetQq = 888123;

        // Seed legacy duplicate records to verify UnBan clears all of them
        using (var realm = BotDbContext.OpenRealm())
        {
            realm.Write(() =>
            {
                realm.AddWithAutoId(new BlackListEntity(targetQq));
                realm.AddWithAutoId(new BlackListEntity(targetQq));
            });
        }

        await DispatchSequentiallyAsync(
            [typeof(BlackList)],
            (CommanderQq, null, $":ban {targetQq}"),
            (CommanderQq, null, $":unban {targetQq}"),
            (CommanderQq, null, $":ban {targetQq}"),
            (CommanderQq, null, $":ban {targetQq}"));

        using (var realm = BotDbContext.OpenRealm())
        {
            var records = realm.All<BlackListEntity>().Where(b => b.UId == targetQq).ToList();
            Assert.That(records, Has.Count.EqualTo(1), "Ban must deduplicate and UnBan must clear prior duplicates");
        }
    }

    [Test]
    public async Task Command_Shell_IsStrictlyBlockedInGroupChat()
    {
        var shellMethod = typeof(Command).GetMethod("Shell", BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.That(shellMethod, Is.Not.Null);

        var cmdAttr = shellMethod!.GetCustomAttribute<MarisaPluginCommand>();
        Assert.That(cmdAttr, Is.Not.Null);

        var groupMsg = CreateMessage(":cmd shell", CommanderQq, groupId: 123456);
        var strippedGroupMsg = groupMsg with { Command = "shell".AsMemory() };
        Assert.That(cmdAttr!.TryMatch(strippedGroupMsg, out _), Is.False, "Shell command attribute must not match GroupMessage");

        // Defense-in-depth: even direct dispatch in group chat must not start shell
        var sent = await DispatchSequentiallyAsync(
            [typeof(Command)],
            (CommanderQq, 123456, ":cmd shell"));

        Assert.That(sent, Is.Empty, "Group :cmd shell must not trigger or spawn a shell");

        // Direct invocation guard check
        var plugin = new Command();
        var state = (MarisaPluginTaskState)shellMethod!.Invoke(plugin, [strippedGroupMsg])!;
        Assert.That(state, Is.EqualTo(MarisaPluginTaskState.CompletedTask));
    }

    #endregion

    #region Chi Security, Trigger, Isolation & Novelty Weight (P0-4)

    [Test]
    public void Chi_PoolsAndReplies_ContainNoProfanityOrForbiddenTerms()
    {
        string[] bannedTerms =
        [
            "生吃你妈", "傻逼", "sb", "狗屎", "老鼠药", "洁厕灵", "玻璃碴",
            "脑残片", "奥利给", "生化武器", "吃奶", "地沟油", "拖把头"
        ];

        var allItems = Chi.DefaultNormalMeals.Concat(Chi.NoveltyMeals).ToList();
        Assert.That(Chi.DefaultNormalMeals, Is.Not.Empty);
        Assert.That(Chi.NoveltyMeals, Is.Not.Empty);
        Assert.That(Chi.NoveltyProbability, Is.LessThanOrEqualTo(0.05));

        foreach (var item in allItems)
        {
            foreach (var banned in bannedTerms)
            {
                Assert.That(item, Does.Not.Contain(banned).IgnoreCase, $"Meal item '{item}' contains banned term '{banned}'");
            }
        }
    }

    [Test]
    public void Chi_Trigger_RequiresStrongLeadingWordsAndBlocksNormalChat()
    {
        var knownPlaces = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { Chi.DefaultPlaceName, "二食堂" };

        Assert.Multiple(() =>
        {
            Assert.That(Chi.TryParseQuery("吃啥", knownPlaces, out var p1), Is.True);
            Assert.That(p1, Is.Empty);

            Assert.That(Chi.TryParseQuery("中午吃什么", knownPlaces, out var p2), Is.True);
            Assert.That(p2, Is.Empty);

            Assert.That(Chi.TryParseQuery("今天晚上吃啥？", knownPlaces, out var p3), Is.True);
            Assert.That(p3, Is.Empty);

            Assert.That(Chi.TryParseQuery("吃啥 西工大", knownPlaces, out var p4), Is.True);
            Assert.That(p4, Is.EqualTo("西工大"));

            Assert.That(Chi.TryParseQuery("chi 二食堂", knownPlaces, out var p5), Is.True);
            Assert.That(p5, Is.EqualTo("二食堂"));

            Assert.That(Chi.TryParseQuery("西工大吃啥", knownPlaces, out var p6), Is.True);
            Assert.That(p6, Is.EqualTo("西工大"));

            // Normal chat sentences must NOT trigger
            Assert.That(Chi.TryParseQuery("你刚才问他为什么喜欢吃什么", knownPlaces, out _), Is.False);
            Assert.That(Chi.TryParseQuery("小猫平时都吃啥", knownPlaces, out _), Is.False);
            Assert.That(Chi.TryParseQuery("我不知道，明天吃什么", knownPlaces, out _), Is.False);
            Assert.That(Chi.TryParseQuery("昨天那个视频说的是吃什么", knownPlaces, out _), Is.False);
        });
    }

    [Test]
    public void Chi_NoveltyPool_IsCappedAtFivePercent()
    {
        var chi = new Chi();
        var noveltySet = Chi.NoveltyMeals.ToHashSet();
        var rng = new Random(20261217);
        const int draws = 10_000;
        var noveltyHits = 0;

        for (var i = 0; i < draws; i++)
        {
            var picked = chi.PickMeal("g:1001", Chi.DefaultPlaceName, rng);
            if (noveltySet.Contains(picked))
            {
                noveltyHits++;
            }
        }

        var rate = (double)noveltyHits / draws;
        Assert.That(rate, Is.InRange(0.03, 0.065), $"Expected ~5% novelty hit rate, got {rate:P2}");
    }

    [Test]
    public async Task Chi_GroupMenus_AreIsolatedByGroupId_AndRateLimitIsPolite()
    {
        var inputs = new List<(long SenderId, long? GroupId, string Text)>
        {
            // Group A adds a private place and meal
            (NormalUserQq, 10001, "addmeal 群A秘密食堂"),
            (NormalUserQq, 10001, "群A特供红烧肉"),
            // Group A and Group B list places
            (NormalUserQq, 10001, "listplace"),
            (NormalUserQq, 10002, "listplace"),
            // Punctuation validation in addmeal must be polite (not "sb")
            (NormalUserQq, 10002, "addmeal 食堂!@#")
        };

        // Rate limit after 5 queries must be polite (no profanity)
        for (var i = 0; i < 6; i++)
        {
            inputs.Add((900099, 10002, "中午吃什么"));
        }

        var sent = await DispatchSequentiallyAsync([typeof(Dialog), typeof(Chi)], inputs.ToArray());
        var texts = sent.Select(m => m.MessageChain.ToString()).ToList();

        Assert.That(texts.Any(t => t.Contains("群A秘密食堂") && t.Contains("西工大")), Is.True, "Group A should see both its place and default place");
        var groupBList = sent.Where(m => m.ReceiverId == 10002 && m.MessageChain.ToString().StartsWith("现有可用的地点")).Single();
        Assert.That(groupBList.MessageChain.ToString(), Does.Contain("西工大"));
        Assert.That(groupBList.MessageChain.ToString(), Does.Not.Contain("群A秘密食堂"), "Group B must not see Group A's custom place");

        Assert.That(texts.Any(t => t == "sb"), Is.False);
        Assert.That(texts.Any(t => t.Contains("标点符号")), Is.True);
        Assert.That(texts.Any(t => t.Contains("生吃") || t.Contains("傻逼")), Is.False);
        Assert.That(texts.Any(t => t.Contains("5 分钟内问太多次")), Is.True);
    }

    #endregion

    #region Frozen Plugins: Osu, Arcaea, Ongeki (P0-4 / P0-9)

    [Test]
    public void Osu_DangerousPrefixesRemoved_AndZombieCommandsDisabled()
    {
        var cmdAttr = typeof(OsuPlugin).GetCustomAttribute<MarisaPluginCommand>();
        Assert.That(cmdAttr, Is.Not.Null);

        var prefixes = cmdAttr!.Commands.Select(c => c.ToString()).ToArray();
        Assert.Multiple(() =>
        {
            Assert.That(prefixes, Does.Not.Contain("!"));
            Assert.That(prefixes, Does.Not.Contain("！"));
            Assert.That(prefixes, Does.Not.Contain("o"));
            Assert.That(prefixes, Does.Contain("osu"));
            Assert.That(prefixes, Does.Contain("osu!"));
        });

        foreach (var methodName in new[] { "BpCmp", "BpDistribution", "BonusPp" })
        {
            var method = typeof(OsuPlugin).GetMethod(methodName, BindingFlags.Instance | BindingFlags.Static | BindingFlags.NonPublic);
            Assert.That(method, Is.Not.Null, $"Expected method {methodName} to exist");
            Assert.That(method!.GetCustomAttribute<MarisaPluginDisabledAttribute>(), Is.Not.Null, $"{methodName} must be disabled");
        }
    }

    [Test]
    public void Osu_CatchFruitAliases_AndTokenLockConcurrency()
    {
        Assert.Multiple(() =>
        {
            Assert.That(OsuApi.TryParseMode("catch", out var m1, out var c1), Is.True);
            Assert.That(m1, Is.EqualTo(2));
            Assert.That(c1, Is.EqualTo("fruits"));

            Assert.That(OsuApi.TryParseMode("fruit", out var m2, out var c2), Is.True);
            Assert.That(m2, Is.EqualTo(2));
            Assert.That(c2, Is.EqualTo("fruits"));

            Assert.That(OsuApi.TryParseMode("fruits", out var m3, out var c3), Is.True);
            Assert.That(m3, Is.EqualTo(2));
            Assert.That(c3, Is.EqualTo("fruits"));

            Assert.That(OsuCommandParser.Parse("player:catch")?.Mode, Is.EqualTo(2));
            Assert.That(OsuCommandParser.Parse("player:fruit")?.Mode, Is.EqualTo(2));
            Assert.That(OsuCommandParser.Parse("player:fruits")?.Mode, Is.EqualTo(2));
        });
    }

    [Test]
    public async Task OsuApi_GetTokenAsync_SerializesConcurrentRenewals()
    {
        OsuApi.ResetTokenCacheForTest();
        var renewCalls = 0;

        async Task<(string, int)> RenewAsync()
        {
            Interlocked.Increment(ref renewCalls);
            await Task.Delay(50);
            return ("mock-osu-token", 3600);
        }

        var tasks = Enumerable.Range(0, 12).Select(_ => OsuApi.GetTokenAsync(RenewAsync)).ToArray();
        var tokens = await Task.WhenAll(tasks);

        Assert.That(renewCalls, Is.EqualTo(1), "Concurrent callers should trigger only one OAuth token renewal");
        Assert.That(tokens, Is.All.EqualTo("mock-osu-token"));
    }

    [Test]
    public void ArcaeaAndOngeki_ImplementICanReset_AndFallbackWhenCoverMissing()
    {
        Assert.Multiple(() =>
        {
            Assert.That(typeof(ICanReset).IsAssignableFrom(typeof(Arcaea)), Is.True);
            Assert.That(typeof(ICanReset).IsAssignableFrom(typeof(OngekiPlugin)), Is.True);
        });

        using var arcCover = ArcaeaResourceManager.GetCover("__missing_cover_p0__.jpg");
        using var ogkCover = OngekiResourceManager.GetCover(-999999);

        Assert.Multiple(() =>
        {
            Assert.That(arcCover, Is.Not.Null);
            Assert.That(arcCover.Width, Is.GreaterThan(0));
            Assert.That(ogkCover, Is.Not.Null);
            Assert.That(ogkCover.Width, Is.EqualTo(200));
            Assert.That(ogkCover.Height, Is.EqualTo(200));
        });
    }

    #endregion

    #region Game.Guess & Help & Alias (P0-9)

    [Test]
    public void GameGuess_IncludesCiRCLE_DynamicDbRefresh_AndPerUserPendingIsolation()
    {
        // 1. CiRCLE version order
        Assert.That(GamePlugin.MaiVersionOrder, Does.Contain("maimai でらっくす CiRCLE"));
        Assert.That(GamePlugin.MaiVersionOrder, Does.Contain("maimai でらっくす CiRCLE PLUS"));

        var sameVer = GamePlugin.CompareVersion("maimai でらっくす CiRCLE", "maimai でらっくす CiRCLE");
        var statusProp = sameVer.GetType().GetProperty("Status")!;
        var valueProp = sameVer.GetType().GetProperty("Value")!;
        Assert.That(statusProp.GetValue(sameVer), Is.EqualTo("correct"));
        Assert.That(valueProp.GetValue(sameVer), Is.EqualTo("CiRCLE"));

        // 2. Dynamic DB refresh after writing new custom db file
        var dbDir = Path.Combine(_testRoot, "Guess");
        var before = GamePlugin.GetGuessDbNames(dbDir);
        Assert.That(before, Does.Not.Contain("custom-pack"));

        File.WriteAllLines(Path.Combine(dbDir, "custom-pack"), ["Song A", "Song B"]);
        var after = GamePlugin.GetGuessDbNames(dbDir);
        Assert.That(after, Does.Contain("custom-pack"));

        // 3. Per-user pendingList isolation
        var songA1 = new StubSong { Id = 101, Title = "Alpha One" };
        var songA2 = new StubSong { Id = 102, Title = "Alpha Two" };
        var songB1 = new StubSong { Id = 201, Title = "Beta One" };

        var pendingByUser = new Dictionary<long, List<Song>>
        {
            [1001] = [songA1, songA2],
            [1002] = [songB1]
        };

        // Player 1002 sends a non-matching guess -> only clears 1002, never touches 1001
        Assert.That(GamePlugin.TryConsumePendingSelection(pendingByUser, 1002, "new search", out _), Is.False);
        Assert.That(pendingByUser.ContainsKey(1002), Is.False);
        Assert.That(pendingByUser.ContainsKey(1001), Is.True);

        // Player 1001 can still select 102 from their intact pending list
        Assert.That(GamePlugin.TryConsumePendingSelection(pendingByUser, 1001, "102", out var chosen), Is.True);
        Assert.That(chosen?.Id, Is.EqualTo(102));
        Assert.That(pendingByUser.ContainsKey(1001), Is.False);
    }

    [Test]
    public void Help_SupportsPluginArgAndAliases_WithoutHijackingOtherWords()
    {
        var cmdAttr = typeof(Help).GetCustomAttribute<MarisaPluginCommand>();
        Assert.That(cmdAttr, Is.Not.Null);

        var helpMaiMsg = CreateMessage("help mai", NormalUserQq, 10001);
        Assert.That(cmdAttr!.TryMatch(helpMaiMsg, out var after), Is.True);
        Assert.That(after.ToString(), Is.EqualTo("mai"));

        Assert.Multiple(() =>
        {
            Assert.That(Help.HasValidCommandBoundary(CreateMessage("help", NormalUserQq, 10001)), Is.True);
            Assert.That(Help.HasValidCommandBoundary(helpMaiMsg), Is.True);
            Assert.That(Help.HasValidCommandBoundary(CreateMessage("帮助 舞萌", NormalUserQq, 10001)), Is.True);
            Assert.That(Help.HasValidCommandBoundary(CreateMessage("helpful tips", NormalUserQq, 10001)), Is.False);
            Assert.That(Help.HasValidCommandBoundary(CreateMessage("帮助一下我", NormalUserQq, 10001)), Is.False);

            Assert.That(Help.ResolvePluginName("mai"), Is.EqualTo("MaiMaiDx"));
            Assert.That(Help.ResolvePluginName("chu"), Is.EqualTo("Chunithm"));
            Assert.That(Help.ResolvePluginName("ai"), Is.EqualTo("MarisaChat"));
            Assert.That(Help.ResolvePluginName("osu"), Is.EqualTo("Osu"));
            Assert.That(Help.ResolvePluginName("舞萌"), Is.EqualTo("MaiMaiDx"));
            Assert.That(Help.ResolvePluginName("中二"), Is.EqualTo("Chunithm"));
            Assert.That(Help.ResolvePluginName("魔理沙"), Is.EqualTo("MarisaChat"));
            Assert.That(Help.ResolvePluginName("unknown-plugin-xyz"), Is.Null);

            Assert.That(Help.BuildHelpUrl(null), Is.EqualTo("/help"));
            Assert.That(Help.BuildHelpUrl("MaiMaiDx"), Is.EqualTo("/help?plugin=MaiMaiDx"));
        });
    }

    [Test]
    public async Task RetrievePlugin_AliasGetEmptyArg_ReturnsEarlyWithoutDumpingCatalog()
    {
        var searchCalls = 0;
        var stubPlugin = new StubRetrievePlugin(() =>
        {
            searchCalls++;
            return
            [
                new StubSong { Id = 1, Title = "Song One" },
                new StubSong { Id = 2, Title = "Song Two" }
            ];
        });

        var queue = new MessageQueueProvider();
        var sender = new MessageSenderProvider(queue);
        var msg = new Message(new MessageChain(new MessageDataId(1, 1), new MessageDataText("   ")), sender)
        {
            Sender = new SenderInfo(NormalUserQq, "tester"),
            GroupInfo = new GroupInfo(10001, "grp", "member"),
            Type = MessageType.GroupMessage,
            Command = "   ".AsMemory()
        };

        var state = await ((IMarisaPluginWithRetrieve<StubSong>)stubPlugin).SongAliasGet(msg);

        Assert.That(state, Is.EqualTo(MarisaPluginTaskState.CompletedTask));
        Assert.That(searchCalls, Is.EqualTo(0), "Empty alias get must return early without querying SongDb");

        Assert.That(queue.SendQueue.Reader.TryRead(out var reply), Is.True);
        Assert.That(reply!.MessageChain.ToString(), Does.Contain("请提供"));
    }

    #endregion

    #region BotDriver & OneBotBackend: EffectiveAtTargets, Redaction, Unknown Segments, Friend Whitelist, Emoji Like (P0-3 / P0-9 / #176)

    [Test]
    public void Message_EffectiveAtTargets_ExcludesBotAndDeduplicates()
    {
        var chain = new MessageChain(
            new MessageDataId(10, 100),
            new MessageDataAt(BotQq),
            new MessageDataAt(111111),
            new MessageDataAt(222222),
            new MessageDataAt(111111),
            new MessageDataAt(BotQq),
            new MessageDataText("mai b50"));

        var msg = new Message(chain, new MessageSenderProvider(new MessageQueueProvider()));

        Assert.That(chain.EffectiveAtTargets(BotQq), Is.EqualTo(new[] { 111111L, 222222L }));
        Assert.That(msg.EffectiveAtTargets(BotQq), Is.EqualTo(new[] { 111111L, 222222L }));
        Assert.That(msg.EffectiveAtTargets(0), Is.EqualTo(new[] { BotQq, 111111L, 222222L }));
    }

    [Test]
    public void MessageChain_FromSensitiveText_RedactsToString()
    {
        var sensitive = MessageChain.FromSensitiveText("https://example.invalid/year-summary?token=super-secret-value");
        Assert.Multiple(() =>
        {
            Assert.That(sensitive.RedactFromLogs, Is.True);
            Assert.That(sensitive.ToString(), Is.EqualTo("[REDACTED]"));
            Assert.That(sensitive.ToString(), Does.Not.Contain("super-secret-value"));
            Assert.That(sensitive.Text, Does.Contain("super-secret-value"));
        });
    }

    [Test]
    public void OneBotBackend_RedactsAccessTokenInEndpointLogs()
    {
        var uri = new Uri("ws://127.0.0.1:3001/?foo=1&access_token=my-secret-token-123&bar=2");
        var redacted = OneBotBackend.RedactEndpoint(uri);

        Assert.That(redacted, Does.Not.Contain("my-secret-token-123"));
        Assert.That(redacted, Does.Contain("access_token=***"));
        Assert.That(redacted, Does.Contain("foo=1"));
        Assert.That(redacted, Does.Contain("bar=2"));
    }

    [Test]
    public void OneBotBackend_SkipsUnknownSegmentsWithoutSwallowingMessage()
    {
        var backend = CreateFakeOneBotBackend();

        using var mixedDoc = JsonDocument.Parse("""
            {
              "post_type": "message",
              "message_type": "group",
              "sub_type": "normal",
              "message_id": 5566,
              "time": 1700000000,
              "group_id": 10001,
              "user_id": 20002,
              "sender": { "nickname": "alice", "role": "member" },
              "message": [
                { "type": "unknown_qq_bubble", "data": { "foo": "bar" } },
                { "type": "text", "data": { "text": "mai b50" } }
              ]
            }
            """);

        var msg = backend.InvokeConvertMessageEvent(mixedDoc.RootElement);
        Assert.That(msg, Is.Not.Null, "Unknown segment must be skipped instead of dropping the whole message");
        Assert.That(msg!.Command.ToString(), Is.EqualTo("mai b50"));

        using var onlyUnknownDoc = JsonDocument.Parse("""
            {
              "post_type": "message",
              "message_type": "group",
              "sub_type": "normal",
              "message_id": 5567,
              "time": 1700000001,
              "group_id": 10001,
              "user_id": 20002,
              "sender": { "nickname": "alice", "role": "member" },
              "message": [
                { "type": "unknown_only_segment", "data": {} }
              ]
            }
            """);

        var emptyMsg = backend.InvokeConvertMessageEvent(onlyUnknownDoc.RootElement);
        Assert.That(emptyMsg, Is.Null, "Message with zero supported segments should be dropped");
    }

    [Test]
    public async Task OneBotBackend_FriendWhitelist_CachesAndFailsClosed()
    {
        var actionCalls = 0;
        var backend = CreateFakeOneBotBackend((action, _) =>
        {
            if (action == "get_friend_list")
            {
                actionCalls++;
                using var doc = JsonDocument.Parse("""[{"user_id": 10010}, {"user_id": "10020"}]""");
                return Task.FromResult(doc.RootElement.Clone());
            }
            return Task.FromResult(default(JsonElement));
        });

        Assert.That(await backend.IsFriendAsync(10010), Is.True);
        Assert.That(await backend.IsFriendAsync(10020), Is.True);
        Assert.That(actionCalls, Is.EqualTo(1), "Cached friend hits must not re-call get_friend_list");
        Assert.That(await backend.IsFriendAsync(99999), Is.False);

        // Fail-closed test: if get_friend_list throws, IsFriendAsync must return false safely
        var failingBackend = CreateFakeOneBotBackend((_, _) => throw new InvalidOperationException("OneBot offline"));
        Assert.That(await failingBackend.IsFriendAsync(10010), Is.False);
    }

    [Test]
    public async Task OneBotBackend_SetMsgEmojiLike_ConstructsParams_SkipsPrivate_AndSwallowsErrors()
    {
        var recorded = new List<(string Action, Dictionary<string, object?> Params)>();
        var backend = CreateFakeOneBotBackend((action, parameters) =>
        {
            recorded.Add((action, new Dictionary<string, object?>(parameters)));
            return Task.FromResult(default(JsonElement));
        });

        // 1. Group message: ReactEmojiAsync sends set_msg_emoji_like with message_id, emoji_id, set
        var groupMsg = new Message(
            new MessageChain(new MessageDataId(889900, 1700000000), new MessageDataText("mai b50")),
            backend.SenderProvider)
        {
            Type = MessageType.GroupMessage,
            GroupInfo = new GroupInfo(10001, "grp", "member"),
            Sender = new SenderInfo(NormalUserQq, "u")
        };

        await groupMsg.ReactEmojiAsync();
        await groupMsg.ReactEmojiAsync(set: false);

        Assert.That(recorded, Has.Count.EqualTo(2));
        Assert.Multiple(() =>
        {
            Assert.That(recorded[0].Action, Is.EqualTo("set_msg_emoji_like"));
            Assert.That(recorded[0].Params["message_id"], Is.EqualTo("889900"));
            Assert.That(recorded[0].Params["emoji_id"], Is.EqualTo(BotDriver.BotDriver.DefaultAckEmojiId));
            Assert.That(recorded[0].Params["set"], Is.EqualTo(true));

            Assert.That(recorded[1].Action, Is.EqualTo("set_msg_emoji_like"));
            Assert.That(recorded[1].Params["message_id"], Is.EqualTo("889900"));
            Assert.That(recorded[1].Params["emoji_id"], Is.EqualTo("66"));
            Assert.That(recorded[1].Params["set"], Is.EqualTo(false));
        });

        // 2. Private message: automatically skipped
        var privateMsg = new Message(
            new MessageChain(new MessageDataId(889901, 1700000000), new MessageDataText("mai b50")),
            backend.SenderProvider)
        {
            Type = MessageType.FriendMessage,
            Sender = new SenderInfo(NormalUserQq, "u")
        };

        await privateMsg.ReactEmojiAsync();
        Assert.That(recorded, Has.Count.EqualTo(2), "Private message must not invoke set_msg_emoji_like");

        // 3. Delayed ack reaction: cancelled when disposed before delay; fires when delay elapses
        using (groupMsg.BeginDelayedAckReaction(delayMs: 300))
        {
            // Dispose immediately before 300ms
        }
        await Task.Delay(350);
        Assert.That(recorded, Has.Count.EqualTo(2), "Delayed ack cancelled before threshold must not fire");

        using (groupMsg.BeginDelayedAckReaction(delayMs: 30))
        {
            await Task.Delay(120);
        }
        Assert.That(recorded, Has.Count.EqualTo(3), "Delayed ack exceeding threshold must fire set_msg_emoji_like");
        Assert.That(recorded[2].Params["set"], Is.EqualTo(true));

        // 4. Error resilience: NapCat 65001/65002 or socket failure must be silently swallowed
        var errorBackend = CreateFakeOneBotBackend((_, _) =>
            throw new InvalidOperationException("OneBot action `set_msg_emoji_like` failed: {\"retcode\":65001}"));
        var errorGroupMsg = new Message(
            new MessageChain(new MessageDataId(889902, 1700000000), new MessageDataText("hi")),
            errorBackend.SenderProvider)
        {
            Type = MessageType.GroupMessage,
            GroupInfo = new GroupInfo(10001, "grp", "member"),
            Sender = new SenderInfo(NormalUserQq, "u")
        };

        Assert.DoesNotThrowAsync(async () => await errorGroupMsg.ReactEmojiAsync());
    }

    #endregion

    #region Helpers

    private static async Task<List<MessageToSend>> DispatchSequentiallyAsync(
        Type[] pluginTypes,
        params (long SenderId, long? GroupId, string Text)[] messages)
    {
        ResetMessageDispatcherCache();

        var sc = new ServiceCollection()
            .AddSingleton(TimeProvider.System)
            .AddScoped(p => p)
            .AddScoped(p => (ServiceProvider)p)
            .AddScoped<DictionaryProvider>()
            .AddScoped<MessageQueueProvider>()
            .AddScoped<MessageSenderProvider>();

        var orderedPlugins = pluginTypes
            .Where(t => t.GetCustomAttribute<MarisaPluginAttribute>(true) is not null)
            .OrderByDescending(t => t.GetCustomAttribute<MarisaPluginAttribute>(true)!.Priority);

        foreach (var t in orderedPlugins)
        {
            sc.AddScoped(typeof(MarisaPluginBase), t);
        }

        var sp = sc.BuildServiceProvider();
        var dict = sp.GetRequiredService<DictionaryProvider>();
        dict.Add("QQ", BotQq);
        var queue = sp.GetRequiredService<MessageQueueProvider>();
        var sender = sp.GetRequiredService<MessageSenderProvider>();
        var plugins = sp.GetServices<MarisaPluginBase>().ToList();
        var dispatcher = new MessageDispatcher(plugins, sp, dict);

        var msgId = 100;
        foreach (var (senderId, groupId, text) in messages)
        {
            var m = new Message(new MessageChain(new MessageDataId(msgId++, 1700000000), new MessageDataText(text)), sender)
            {
                Sender = new SenderInfo(senderId, "tester"),
                GroupInfo = groupId.HasValue ? new GroupInfo(groupId.Value, "grp", "member") : null,
                Type = groupId.HasValue ? MessageType.GroupMessage : MessageType.FriendMessage
            };

            foreach (var (plugin, method, dispatched) in dispatcher.Dispatch(m))
            {
                var state = await dispatcher.Invoke(plugin, method, dispatched);
                if (state == MarisaPluginTaskState.CompletedTask) break;
            }
        }

        var results = new List<MessageToSend>();
        while (queue.SendQueue.Reader.TryRead(out var item))
        {
            results.Add(item);
        }

        return results;
    }

    private static FakeOneBotBackend CreateFakeOneBotBackend(
        Func<string, Dictionary<string, object?>, Task<JsonElement>>? actionHandler = null)
    {
        var services = new ServiceCollection().BuildServiceProvider();
        var dict = new DictionaryProvider();
        var queue = new MessageQueueProvider();
        var sender = new MessageSenderProvider(queue);
        return new FakeOneBotBackend(services, [], dict, sender, queue, actionHandler);
    }

    private static Message CreateMessage(string text, long senderId, long? groupId)
    {
        var sender = new MessageSenderProvider(new MessageQueueProvider());
        return new Message(new MessageChain(new MessageDataId(1, 1), new MessageDataText(text)), sender)
        {
            Sender = new SenderInfo(senderId, "tester"),
            GroupInfo = groupId.HasValue ? new GroupInfo(groupId.Value, "grp", "member") : null,
            Type = groupId.HasValue ? MessageType.GroupMessage : MessageType.FriendMessage
        };
    }

    private static void ResetMessageDispatcherCache()
    {
        const BindingFlags flags = BindingFlags.Static | BindingFlags.NonPublic;

        typeof(MessageDispatcher).GetField("_plugins", flags)?.SetValue(null, null);
        typeof(MessageDispatcher).GetField("_commands", flags)?.SetValue(null, null);
        typeof(MessageDispatcher).GetField("_subCommands", flags)?.SetValue(null, null);
    }

    private sealed class FakeOneBotBackend(
        IServiceProvider sp,
        IEnumerable<MarisaPluginBase> plugins,
        DictionaryProvider dict,
        MessageSenderProvider sender,
        MessageQueueProvider queue,
        Func<string, Dictionary<string, object?>, Task<JsonElement>>? actionHandler)
        : OneBotBackend(sp, plugins, dict, sender, queue)
    {
        public MessageSenderProvider SenderProvider => MessageSenderProvider;

        public Message? InvokeConvertMessageEvent(JsonElement root, bool isSentBySelf = false)
            => ConvertMessageEvent(root, isSentBySelf);

        protected override Task<JsonElement> SendAction(string action, Dictionary<string, object?> parameters)
        {
            if (actionHandler is not null)
            {
                return actionHandler(action, parameters);
            }

            return Task.FromResult(default(JsonElement));
        }
    }

    private sealed class StubSong : Song
    {
        public override string MaxLevel() => "14";
        public override string GetImage() => string.Empty;
        public override Image GetCover() => throw new NotSupportedException();
    }

    private sealed class StubRetrievePlugin(Func<List<StubSong>> songGen) : IMarisaPluginWithRetrieve<StubSong>
    {
        public SongDb<StubSong> SongDb { get; } = new("nonexistent-alias.tsv", "nonexistent-user-alias.tmp", songGen);
    }

    #endregion
}
