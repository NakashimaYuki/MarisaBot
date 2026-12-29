using System;
using System.Collections.Generic;
using System.Dynamic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Flurl.Http;
using Flurl.Http.Testing;
using Marisa.BotDriver;
using Marisa.BotDriver.DI;
using Marisa.BotDriver.DI.Message;
using Marisa.BotDriver.Entity.Message;
using Marisa.BotDriver.Entity.MessageData;
using Marisa.BotDriver.Entity.MessageSender;
using Marisa.BotDriver.Plugin;
using Marisa.Configuration;
using Marisa.Plugin.Shared.Chunithm;
using Marisa.Plugin.Shared.Chunithm.DataFetcher;
using Marisa.Plugin.Shared.Dialog;
using Marisa.Plugin.Shared.MaiMaiDx;
using Marisa.Plugin.Shared.Util.SongDb;
using Microsoft.Extensions.DependencyInjection;
using Newtonsoft.Json;
using NUnit.Framework;

namespace Marisa.Plugin.Test;

[TestFixture]
[NonParallelizable]
public class P0ChuniAndMa2Test
{
    private string _tempDir = "";
    private string _sourceConfig = "";
    private object?[]? _savedDispatcherCaches;
    private static readonly FieldInfo[] DispatcherCacheFields =
    [
        typeof(MessageDispatcher).GetField("_plugins", BindingFlags.Static | BindingFlags.NonPublic)!,
        typeof(MessageDispatcher).GetField("_commands", BindingFlags.Static | BindingFlags.NonPublic)!,
        typeof(MessageDispatcher).GetField("_subCommands", BindingFlags.Static | BindingFlags.NonPublic)!
    ];

    [SetUp]
    public void SetUp()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"marisa-p0-chuni-ma2-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
        _sourceConfig = Path.GetFullPath(Path.Combine(TestContext.CurrentContext.TestDirectory, "../../../..", "Marisa.StartUp/config.yaml"));
        _savedDispatcherCaches = DispatcherCacheFields.Select(f => f.GetValue(null)).ToArray();
    }

    [TearDown]
    public void TearDown()
    {
        if (_savedDispatcherCaches is not null)
        {
            for (var i = 0; i < DispatcherCacheFields.Length; i++)
            {
                DispatcherCacheFields[i].SetValue(null, _savedDispatcherCaches[i]);
            }
            _savedDispatcherCaches = null;
        }

        try
        {
            ConfigurationManager.SetConfigFilePath(_sourceConfig);
        }
        catch
        {
            // Ignore cleanup errors
        }

        if (Directory.Exists(_tempDir))
        {
            try { Directory.Delete(_tempDir, recursive: true); } catch { }
        }
    }

    #region P0-6 ChunithmScore / AllNet / Shared SongList / Merge / Cover

    [Test]
    public void ChunithmScore_IsFullCombo_Includes_AJC_Without_Fabricating_From_FullChain()
    {
        var ajcWithoutFc = new ChunithmScore { Achievement = 1_010_000, Fc = "" };
        var ajcWithFullChainOnly = new ChunithmScore { Achievement = 1_010_000, Fc = "fullchain2" };
        var nonFcWithFullChain = new ChunithmScore { Achievement = 990_000, Fc = "fullchain" };

        Assert.Multiple(() =>
        {
            Assert.That(ajcWithoutFc.IsAllJusticeCritical, Is.True);
            Assert.That(ajcWithoutFc.IsAllJustice, Is.True);
            Assert.That(ajcWithoutFc.IsFullCombo, Is.True);

            Assert.That(ajcWithFullChainOnly.IsFullCombo, Is.True);
            Assert.That(nonFcWithFullChain.IsFullCombo, Is.False);
            Assert.That(nonFcWithFullChain.FullChain, Is.EqualTo("fullchain"));
        });
    }

    [Test]
    public void AllNet_BuildScore_Preserves_FullCombo_Alongside_FullChain()
    {
        var song = MakeChuniSong(101, "Test Song", "CHUNITHM VERSE");

        var fcAndChain = AllNetBasedNetDataFetcher.BuildScore(song, 0, 1_005_000, isFullCombo: true, isAllJustice: false, fullChain: 1);
        var ajAndChain2 = AllNetBasedNetDataFetcher.BuildScore(song, 0, 1_009_500, isFullCombo: true, isAllJustice: true, fullChain: 2);
        var ajcAndChain2 = AllNetBasedNetDataFetcher.BuildScore(song, 0, 1_010_000, isFullCombo: true, isAllJustice: true, fullChain: 2);

        Assert.Multiple(() =>
        {
            Assert.That(fcAndChain.Fc, Is.EqualTo("fullcombo"));
            Assert.That(fcAndChain.FullChain, Is.EqualTo("fullchain"));
            Assert.That(fcAndChain.IsFullCombo, Is.True);

            Assert.That(ajAndChain2.Fc, Is.EqualTo("alljustice"));
            Assert.That(ajAndChain2.FullChain, Is.EqualTo("fullchain2"));
            Assert.That(ajAndChain2.IsAllJustice, Is.True);
            Assert.That(ajAndChain2.IsFullCombo, Is.True);

            Assert.That(ajcAndChain2.Fc, Is.EqualTo("alljusticecritical"));
            Assert.That(ajcAndChain2.FullChain, Is.EqualTo("fullchain2"));
            Assert.That(ajcAndChain2.IsAllJusticeCritical, Is.True);
        });
    }

    [Test]
    public void AllNet_NewestVersionFallback_Uses_Chronological_SongId_Order_Not_Lexicographical()
    {
        // "CHUNITHM Z-OLD" is lexicographically greater than "CHUNITHM ALPHA-NEW",
        // but ALPHA-NEW has much newer (higher) song IDs.
        var songs = new[]
        {
            MakeChuniSong(100, "old-1", "CHUNITHM Z-OLD"),
            MakeChuniSong(110, "old-2", "CHUNITHM Z-OLD"),
            MakeChuniSong(2500, "new-1", "CHUNITHM ALPHA-NEW"),
            MakeChuniSong(2550, "new-2", "CHUNITHM ALPHA-NEW")
        };

        var newest = AllNetBasedNetDataFetcher.ResolveNewestVersionsFallback(songs);

        Assert.That(newest, Does.Contain("CHUNITHM ALPHANEW"));
        Assert.That(newest, Does.Not.Contain("CHUNITHM ZOLD"));
    }

    [Test]
    public async Task LxnsSharedSongList_Deduplicates_Concurrent_Calls_And_Falls_Back_To_Disk_Snapshot()
    {
        UseTempConfig();
        using var reset = ChunithmVersusModelTest.UseNationalSongs(null);
        using var http = new HttpTest();

        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var callCount = 0;
        http.Settings.BeforeCallAsync = async _ =>
        {
            Interlocked.Increment(ref callCount);
            await gate.Task;
        };

        http.ForCallsTo("https://maimai.lxns.net/api/v0/chunithm/song/list*")
            .RespondWithJson(new
            {
                versions = new[] { new { version = 20000, title = "CHUNITHM X-VERSE" } },
                songs = new[]
                {
                    new
                    {
                        id = 2999,
                        title = "CN New Song",
                        artist = "Composer",
                        genre = "ORIGINAL",
                        version = 20000,
                        bpm = 195,
                        difficulties = new[]
                        {
                            new { difficulty = 0, level = "4", level_value = 4.0, note_designer = "-", notes = new { total = 300 } },
                            new { difficulty = 1, level = "8", level_value = 8.0, note_designer = "-", notes = new { total = 600 } },
                            new { difficulty = 2, level = "12", level_value = 12.2, note_designer = "-", notes = new { total = 1200 } },
                            new { difficulty = 3, level = "14+", level_value = 14.8, note_designer = "Charter", notes = new { total = 2400 } }
                        }
                    }
                }
            });

        // Fire 8 concurrent requests; SemaphoreSlim should serialize them into a single HTTP request
        var tasks = Enumerable.Range(0, 8).Select(_ => LxnsDataFetcher.GetSharedSongListAsync()).ToArray();
        gate.SetResult();
        var results = await Task.WhenAll(tasks);

        Assert.That(callCount, Is.EqualTo(1), "SemaphoreSlim 应合并并发曲库请求，只发 1 次 HTTP");
        Assert.That(results.All(r => r.Count == 1 && r[0].Id == 2999 && r[0].Version == "CHUNITHM X-VERSE"), Is.True);

        var snapshotPath = LxnsDataFetcher.GetSnapshotFilePath();
        Assert.That(snapshotPath, Is.Not.Null);
        Assert.That(File.Exists(snapshotPath!), Is.True, "成功后应落盘本地快照");

        // Now clear in-memory cache and simulate Lxns 503 outage; must fall back to local disk snapshot!
        using var reset2 = ChunithmVersusModelTest.UseNationalSongs(null);
        using var httpOutage = new HttpTest();
        httpOutage.ForCallsTo("https://maimai.lxns.net/api/v0/chunithm/song/list*").RespondWith("unavailable", 503);

        var fallbackSongs = await LxnsDataFetcher.GetSharedSongListAsync();
        Assert.That(fallbackSongs, Has.Count.EqualTo(1));
        Assert.That(fallbackSongs[0].Id, Is.EqualTo(2999));
        Assert.That(fallbackSongs[0].Title, Is.EqualTo("CN New Song"));
    }

    [Test]
    public void Chunithm_MergeSongLists_Fuses_Online_NewSongs_And_Local_C2s_ChartPaths()
    {
        var onlineExisting = MakeChuniSong(100, "Shared Song", "CHUNITHM VERSE", constant: 14.6, chartName: "", maxCombo: 1800);
        var onlineNew = MakeChuniSong(2999, "Brand New CN Song", "CHUNITHM X-VERSE", constant: 14.9, chartName: "", maxCombo: 2200);
        var localExisting = MakeChuniSong(100, "Shared Song", "CHUNITHM OLD", constant: 14.4, chartName: "0100_03", maxCombo: 1700);
        var localOnly = MakeChuniSong(500, "Local Preview Only", "CHUNITHM OLD", constant: 13.5, chartName: "0500_03", maxCombo: 1500);

        var merged = Chunithm.Chunithm.MergeSongLists([onlineExisting, onlineNew], [localExisting, localOnly]);

        Assert.Multiple(() =>
        {
            Assert.That(merged.Select(s => s.Id), Is.EqualTo(new[] { 100L, 2999L, 500L }));

            var s100 = merged.Single(s => s.Id == 100);
            Assert.That(s100.Constants[0], Is.EqualTo(14.6), "应采用在线最新定数");
            Assert.That(s100.Version, Is.EqualTo("CHUNITHM VERSE"), "应采用在线最新版本");
            Assert.That(s100.ChartName[0], Is.EqualTo("0100_03"), "应从本地 SongInfo.json 补充 .c2s 路径");
            Assert.That(onlineExisting.ChartName[0], Is.Empty, "合并克隆不得原地污染在线共享缓存对象");

            var s2999 = merged.Single(s => s.Id == 2999);
            Assert.That(s2999.Title, Is.EqualTo("Brand New CN Song"), "国服新曲可直接在 SongDb 中搜到");
            Assert.That(s2999.MaxCombo[0], Is.EqualTo(2200));

            Assert.That(merged.Any(s => s.Id == 500), Is.True, "本地独有旧曲应保留");
        });
    }

    [Test]
    public void Chunithm_ResourceManager_GetCover_FallsBack_Gracefully_When_Missing()
    {
        var coverDir = Path.Combine(_tempDir, "empty-covers");
        Directory.CreateDirectory(coverDir);

        using var placeholder = Shared.Chunithm.ResourceManager.GetCoverFromDirectory(coverDir, 999999, resize: true);
        Assert.Multiple(() =>
        {
            Assert.That(placeholder, Is.Not.Null);
            Assert.That(placeholder.Width, Is.EqualTo(200));
            Assert.That(placeholder.Height, Is.EqualTo(200));
        });
    }

    #endregion

    #region P0-3 / P0-4 / P0-6 / P0-9 Chunithm Bind, @Bot, Profanity, Friendly Errors

    [TestCase("0", 0)]
    [TestCase("水鱼", 0)]
    [TestCase("DivingFish", 0)]
    [TestCase("df", 0)]
    [TestCase("1", 1)]
    [TestCase("louis", 1)]
    [TestCase("2", 2)]
    [TestCase("落雪", 2)]
    [TestCase("lxns", 2)]
    [TestCase("3", 3)]
    [TestCase("RinNET", 3)]
    [TestCase("4", 4)]
    [TestCase("Aqua", 4)]
    [TestCase("5", 5)]
    public void Chunithm_Bind_Parses_Direct_Aliases_And_Indices(string input, int expectedIdx)
    {
        Assert.That(Chunithm.Chunithm.TryParseBindServerIndex(input, out var idx), Is.True);
        Assert.That(idx, Is.EqualTo(expectedIdx));
    }

    [Test]
    public async Task Chunithm_Bind_Lxns_Without_OAuthConfig_DoesNot_Ask_For_AccessCode()
    {
        UseTempConfig(lxnsClientId: "");
        var (dispatcher, queue, sender, provider) = CreateChunithmDispatcher();
        const long userId = 71001;

        try
        {
            // One-step `chu bind 落雪` when Lxns OAuth is unconfigured
            var msg = MakeGroupMessage(sender, "chu bind 落雪", userId, groupId: 8801);
            await DispatchAll(dispatcher, msg);

            var replies = DrainReplies(queue);
            Assert.That(replies, Has.Count.EqualTo(1));
            Assert.That(replies[0].Text, Does.Contain("落雪 OAuth 尚未配置"));
            Assert.That(replies[0].Text, Does.Not.Contain("Access Code"));
            Assert.That(DialogManager.ContainsDialog((8801, userId)), Is.False, "不应落入 Access Code 对话状态");
        }
        finally
        {
            DialogManager.RemoveDialog((8801, userId));
            provider.Dispose();
        }
    }

    [Test]
    public async Task Chunithm_Bind_Lxns_InGroup_SendsOAuthLinkDirectly_ForBothNonFriendAndFriend()
    {
        UseTempConfig(lxnsClientId: "test-lxns-client");
        const long nonFriendUser = 71002;
        const long friendUser = 71003;
        const long groupId = 8802;

        // 1) Non-friend in group: sends OAuth link directly in group and opens group dialog
        {
            var (dispatcher, queue, sender, provider) = CreateChunithmDispatcher();
            try
            {
                await DispatchAll(dispatcher, MakeGroupMessage(sender, "chu bind 落雪", nonFriendUser, groupId));
                var sent = DrainRawMessages(queue);
                Assert.That(sent, Has.Count.EqualTo(1));
                Assert.That(sent[0].Type, Is.EqualTo(MessageType.GroupMessage));
                Assert.That(sent[0].MessageChain.RedactFromLogs, Is.True);
                Assert.That(sent[0].MessageChain.Text, Does.Contain("请打开以下链接授权"));
                Assert.That(DialogManager.ContainsDialog((groupId, nonFriendUser)), Is.True);
            }
            finally
            {
                DialogManager.RemoveDialog((groupId, nonFriendUser));
                provider.Dispose();
            }
        }

        // 2) Friend in group: also sends OAuth link directly in group without splitting to private chat
        {
            var (dispatcher, queue, sender, provider) = CreateChunithmDispatcher(friendIds: [friendUser]);
            try
            {
                await DispatchAll(dispatcher, MakeGroupMessage(sender, "chu bind 落雪", friendUser, groupId));
                var sent = DrainRawMessages(queue);
                Assert.That(sent, Has.Count.EqualTo(1));
                Assert.That(sent[0].Type, Is.EqualTo(MessageType.GroupMessage));
                Assert.That(sent[0].MessageChain.RedactFromLogs, Is.True);
                Assert.That(sent[0].MessageChain.Text, Does.Contain("请打开以下链接授权"));
                Assert.That(DialogManager.ContainsDialog((groupId, friendUser)), Is.True);
            }
            finally
            {
                DialogManager.RemoveDialog((groupId, friendUser));
                provider.Dispose();
            }
        }
    }

    [Test]
    public void Chunithm_ResolvePlayer_Ignores_BotSelfAt_And_Picks_Real_Target()
    {
        UseTempConfig(selfId: "123456");
        var plugin = new Chunithm.Chunithm();
        var method = typeof(Chunithm.Chunithm).GetMethod("ResolvePlayer", BindingFlags.NonPublic | BindingFlags.Instance)!;

        // Only @Bot -> resolves to sender (self)
        var onlyBotAt = new Message(new MessageChain(new MessageDataAt(123456), new MessageDataText("")), null!)
        {
            Sender = new SenderInfo(50001, "me"),
            Command = "".AsMemory()
        };
        var selfResolved = (ResolvedPlayer)method.Invoke(plugin, [onlyBotAt, true])!;
        Assert.That(selfResolved.Qq, Is.EqualTo(50001));
        Assert.That(selfResolved.IsSelf, Is.True);

        // @Bot + @Other -> resolves to Other
        var botAndOtherAt = new Message(
            new MessageChain(new MessageDataAt(123456), new MessageDataAt(50002), new MessageDataText("")), null!)
        {
            Sender = new SenderInfo(50001, "me"),
            Command = "".AsMemory()
        };
        var otherResolved = (ResolvedPlayer)method.Invoke(plugin, [botAndOtherAt, true])!;
        Assert.That(otherResolved.Qq, Is.EqualTo(50002));
        Assert.That(otherResolved.IsSelf, Is.False);
    }

    [Test]
    public async Task Chunithm_ExceptionHandler_Uses_UserFriendlyErrorFormatter_With_Chu_Prefix()
    {
        UseTempConfig();
        var plugin = new Chunithm.Chunithm();
        var queue = new MessageQueueProvider();
        var sender = new MessageSenderProvider(queue);
        var msg = MakeGroupMessage(sender, "chu b50", 60001, 9001);

        await plugin.ExceptionHandler(new HttpRequestException("未绑定水鱼查分器，请先使用 bind 命令完成绑定"), msg);
        await plugin.ExceptionHandler(new TimeoutException("request timed out"), msg);

        var replies = DrainReplies(queue);
        Assert.That(replies, Has.Count.EqualTo(2));
        Assert.That(replies[0].Text, Does.Contain("chu bind"));
        Assert.That(replies[1].Text, Does.Contain("超时").And.Not.EqualTo("Timeout"));
    }

    [Test]
    public void Chunithm_MessageHandler_Contains_No_Profanity()
    {
        var handlerPath = Path.GetFullPath(Path.Combine(
            TestContext.CurrentContext.TestDirectory, "../../../..",
            "Marisa.Plugin", "Chunithm", "Chunithm.MessageHandler.cs"));
        var source = File.ReadAllText(handlerPath);
        Assert.That(source, Does.Not.Contain("你查**呢"));
    }

    #endregion

    #region P0-7 Ma2ChartCatalog AntiRub / Jack / SampleTimeSec / Reset / v6 Cache

    [Test]
    public void Ma2_AntiRub_Splits_SameKey_And_PathCross_And_Eliminates_Unrelated_Button_FalsePositives()
    {
        // Bar 1: Straight diametric slide 1-5 with unrelated taps on buttons 3, 6, 7 during wait window -> FALSE POSITIVE MUST BE 0!
        // Bar 2: Straight slide 3-6 with SAME-KEY tap on button 3 during wait -> SameKeyAntiRubCount = 1
        // Bar 3: CW rim arc 1>5 (SCR) with tap on button 2 (first segment) during wait -> PathCrossAntiRubCount = 1
        // Bar 4: Straight diametric slide 1-5 with interior Touch B1 during wait -> PathCrossAntiRubCount = 1
        var ma2 = """
        VERSION	0.00.00	1.04.00
        BPM_DEF	180.000	180.000	180.000	180.000
        RESOLUTION	384
        BPM	0	0	180.000
        NMSTR	1	0	0
        NMSI_	1	0	0	96	48	4
        NMTAP	1	24	2
        NMTAP	1	48	5
        NMTAP	1	72	6
        NMSTR	2	0	2
        NMSI_	2	0	2	96	48	5
        NMTAP	2	48	2
        NMSTR	3	0	0
        NMSCR	3	0	0	96	96	4
        NMTAP	3	48	1
        NMSTR	4	0	0
        NMSI_	4	0	0	96	48	4
        NMTTP	4	48	0	B	0	M1
        """;

        var chart = Ma2ChartParser.Parse(ma2);
        var f = Ma2ChartParser.ExtractFeatures(88801, 3, "test_antirub.ma2", false, chart);

        Assert.Multiple(() =>
        {
            Assert.That(f.SameKeyAntiRubCount, Is.EqualTo(1), "仅 Bar 2 存在等待窗口内同起点键再拍");
            Assert.That(f.PathCrossAntiRubCount, Is.EqualTo(2), "Bar 3 (SCR 经 2号键) 与 Bar 4 (SI_ 经 B1 触控) 为首段路径穿插");
            Assert.That(f.AntiRubSlideCount, Is.EqualTo(3), "Bar 1 无关按键绝不误报为防蹭");
            Assert.That(f.FirstAntiRubBar, Is.EqualTo(2));
            Assert.That(Ma2ChartParser.FindPatternBars(chart, f, "anti_rub"), Is.EqualTo(new[] { 2, 3, 4 }));
            Assert.That(Ma2ChartParser.FindPatternBars(chart, f, "same_key_anti_rub"), Is.EqualTo(new[] { 2 }));
            Assert.That(Ma2ChartParser.FindPatternBars(chart, f, "path_cross_anti_rub"), Is.EqualTo(new[] { 3, 4 }));
        });
    }

    [Test]
    public void Ma2_LongestJack_DoesNot_Misclassify_190Bpm_16th_Trill_While_Keeping_True_Jacks()
    {
        // Bar 1: 190 BPM 16th alternating trill 1-2-1-2-1-2-1-2-1-2 (same-key gap is 157.9ms <= 165ms!) -> MUST NOT be flagged as jack!
        var trillOnlyMa2 = """
        VERSION	0.00.00	1.04.00
        BPM_DEF	190.000	190.000	190.000	190.000
        RESOLUTION	384
        BPM	0	0	190.000
        TAP	1	0	0
        TAP	1	24	1
        TAP	1	48	0
        TAP	1	72	1
        TAP	1	96	0
        TAP	1	120	1
        TAP	1	144	0
        TAP	1	168	1
        TAP	1	192	0
        TAP	1	216	1
        """;

        var trillChart = Ma2ChartParser.Parse(trillOnlyMa2);
        var trillGeom = Ma2ChartParser.AnalyzeGeometricPatterns(trillChart);
        Assert.Multiple(() =>
        {
            Assert.That(trillGeom.LongestFastTrillLength, Is.EqualTo(10));
            Assert.That(trillGeom.LongestJackLength, Is.EqualTo(0), "190 BPM 16分双键交互不得被误判为单键纵连");
            Assert.That(trillGeom.JackBars, Is.Empty);
        });

        // Genuine 5-note single-button jack on button 4 at 180 BPM (8th notes = 166.7ms? use 12th = 111.1ms)
        var trueJackMa2 = """
        VERSION	0.00.00	1.04.00
        BPM_DEF	180.000	180.000	180.000	180.000
        RESOLUTION	384
        BPM	0	0	180.000
        TAP	5	0	3
        TAP	5	32	3
        TAP	5	64	3
        TAP	5	96	3
        TAP	5	128	3
        """;

        var jackChart = Ma2ChartParser.Parse(trueJackMa2);
        var jackGeom = Ma2ChartParser.AnalyzeGeometricPatterns(jackChart);
        Assert.Multiple(() =>
        {
            Assert.That(jackGeom.LongestJackLength, Is.EqualTo(5));
            Assert.That(jackGeom.LongestJackBar, Is.EqualTo(5));
        });
    }

    [Test]
    public void Ma2_SampleTimeSec_Computes_Exact_TickToMs_On_BpmChanging_Chart()
    {
        // Bars 0..9 @ 100 BPM -> 10 bars * 2.4s/bar = 24.0s
        // Bars 10..40 @ 200 BPM -> 1.2s/bar; MainBpm = 200 BPM
        // 16:1 slide at Bar 20:0 -> true time = 24.0 + 10 * 1.2 = 36.0s (naive MainBpm formula would miscalculate 24.0s!)
        var ma2 = """
        VERSION	0.00.00	1.04.00
        BPM_DEF	100.000	100.000	200.000	100.000
        RESOLUTION	384
        BPM	0	0	100.000
        BPM	10	0	200.000
        NMSTR	20	0	0
        NMSI_	20	0	0	96	24	4
        NMTAP	40	0	0
        """;

        var chart = Ma2ChartParser.Parse(ma2);
        var f = Ma2ChartParser.ExtractFeatures(88802, 3, "test_bpm.ma2", false, chart);

        Assert.Multiple(() =>
        {
            Assert.That(f.MainBpm, Is.EqualTo(200.0));
            Assert.That(f.FirstSlide16_1Bar, Is.EqualTo(20));
            Assert.That(f.FirstSlide16_1TimeSec, Is.EqualTo(36.0).Within(0.1));
            Assert.That(f.GetSampleTimeSec("slide_16_1"), Is.EqualTo(36.0).Within(0.1));
            Assert.That(f.SampleTimeSec, Is.Not.Null);
            Assert.That(f.SampleTimeSec!["slide_16_1"], Is.EqualTo(36.0).Within(0.1));
        });
    }

    [Test]
    public async Task Ma2ChartCatalog_Cleans_Owned_Generations_And_Supports_Reset_HotReload()
    {
        var chartsRoot = Path.Combine(_tempDir, "ma2-root");
        var chartDir = Path.Combine(chartsRoot, "charts", "100");
        Directory.CreateDirectory(chartDir);

        File.WriteAllText(Path.Combine(chartDir, "100_03.ma2"), """
        VERSION	0.00.00	1.04.00
        BPM_DEF	160.000	160.000	160.000	160.000
        RESOLUTION	384
        BPM	0	0	160.000
        NMTAP	1	0	0
        """);

        // Pre-populate legacy v4 & v5 caches
        var v4Path = Path.Combine(chartsRoot, "chart_features_v4.json");
        var v5Path = Path.Combine(chartsRoot, "chart_features_v5.json");
        File.WriteAllText(v4Path, "{}");
        File.WriteAllText(v5Path, "{}");

        var manifestPath = Path.Combine(chartsRoot, "manifest.json");
        File.WriteAllText(manifestPath, """
        [
          {
            "id": 100, "title": "Song A", "artist": "Art", "bpm": 160, "addVersion": "DX", "isUtage": false,
            "charts": [{ "diffIdx": 3, "file": "charts/100/100_03.ma2", "format": "ma2", "level": 13, "levelDecimal": 5, "notesDesigner": "A", "isEnable": true }]
          }
        ]
        """);

        var index = Path.Combine(_tempDir, "index");
        var catalog = new Ma2ChartCatalog(chartsRoot, index);
        using var reader = catalog.Index;
        var first = await reader.StartAsync();
        Assert.That(first.Parsed, Is.EqualTo(1));
        var unrelated = Path.Combine(index, "generation-000", "other.txt");
        Directory.CreateDirectory(Path.GetDirectoryName(unrelated)!);
        File.WriteAllText(unrelated, "external");

        // Add a second song and bump manifest mtime, then Reset() to verify hot reload
        var chartDir2 = Path.Combine(chartsRoot, "charts", "200");
        Directory.CreateDirectory(chartDir2);
        File.WriteAllText(Path.Combine(chartDir2, "200_03.ma2"), """
        VERSION	0.00.00	1.04.00
        BPM_DEF	180.000	180.000	180.000	180.000
        RESOLUTION	384
        BPM	0	0	180.000
        NMTAP	2	0	1
        """);
        File.WriteAllText(manifestPath, """
        [
          {
            "id": 100, "title": "Song A", "artist": "Art", "bpm": 160, "addVersion": "DX", "isUtage": false,
            "charts": [{ "diffIdx": 3, "file": "charts/100/100_03.ma2", "format": "ma2", "level": 13, "levelDecimal": 5, "notesDesigner": "A", "isEnable": true }]
          },
          {
            "id": 200, "title": "Song B", "artist": "Art", "bpm": 180, "addVersion": "DX", "isUtage": false,
            "charts": [{ "diffIdx": 3, "file": "charts/200/200_03.ma2", "format": "ma2", "level": 14, "levelDecimal": 0, "notesDesigner": "B", "isEnable": true }]
          }
        ]
        """);
        File.SetLastWriteTimeUtc(manifestPath, DateTime.UtcNow.AddSeconds(5));

        catalog.Reset();
        await reader.CurrentBuild!;
        Assert.That(catalog.ChartKeys, Has.Count.EqualTo(2));
        catalog.Reset();
        await reader.CurrentBuild!;
        Assert.That(Directory.Exists(Path.Combine(index, first.Generation!)), Is.False);
        Assert.That(File.ReadAllText(unrelated), Is.EqualTo("external"));
        Assert.That(File.ReadAllText(v4Path), Is.EqualTo("{}"));
        Assert.That(File.ReadAllText(v5Path), Is.EqualTo("{}"));
        Assert.That(catalog.TryGetFeature(200, 3, out _), Is.True);
    }

    #endregion

    #region Helpers

    private void UseTempConfig(string lxnsClientId = "", string selfId = "")
    {
        var configPath = Path.Combine(_tempDir, $"config-{Guid.NewGuid():N}.yaml");
        File.WriteAllText(configPath, $$"""
            tempPath: '{{_tempDir}}'
            databasePath: p0-chuni-test.db
            onebot:
              selfId: '{{selfId}}'
            lxns:
              oauth:
                clientId: '{{lxnsClientId}}'
            """);
        ConfigurationManager.SetConfigFilePath(configPath);
    }

    private static ChunithmSong MakeChuniSong(
        long id,
        string title,
        string version,
        double constant = 14.0,
        string chartName = "",
        long maxCombo = 1000)
    {
        dynamic song = new ExpandoObject();
        song.Id = id;
        song.Title = title;
        song.Artist = "Artist";
        song.Genre = "ORIGINAL";
        song.Version = version;

        dynamic bm = new ExpandoObject();
        bm.Constant = constant;
        bm.Charter = "Charter";
        bm.LevelStr = "14";
        bm.LevelName = "MASTER";
        bm.ChartName = chartName;
        bm.Bpm = "180";
        bm.MaxCombo = maxCombo;

        song.Beatmaps = new[] { bm };
        return new ChunithmSong(song);
    }

    private static (MessageDispatcher Dispatcher, MessageQueueProvider Queue, MessageSenderProvider Sender, ServiceProvider Provider)
        CreateChunithmDispatcher(long[]? friendIds = null)
    {
        var sc = new ServiceCollection()
            .AddSingleton<TimeProvider>(TimeProvider.System)
            .AddSingleton<MessageQueueProvider>()
            .AddSingleton<MessageSenderProvider>();

        var dict = new DictionaryProvider();
        if (friendIds is not null)
        {
            sc.AddSingleton<BotDriver.BotDriver>(sp => new StubFriendBotDriver(
                sp,
                [],
                dict,
                sp.GetRequiredService<MessageSenderProvider>(),
                sp.GetRequiredService<MessageQueueProvider>(),
                friendIds));
        }

        var provider = sc.BuildServiceProvider();
        var queue = provider.GetRequiredService<MessageQueueProvider>();
        var sender = provider.GetRequiredService<MessageSenderProvider>();

        // Reset MessageDispatcher static caches for clean isolated test dispatch
        foreach (var name in new[] { "_plugins", "_commands", "_subCommands" })
        {
            typeof(MessageDispatcher).GetField(name, BindingFlags.Static | BindingFlags.NonPublic)?.SetValue(null, null);
        }

        var dispatcher = new MessageDispatcher([new Plugin.Dialog(), new Chunithm.Chunithm()], provider, dict);
        return (dispatcher, queue, sender, provider);
    }

    private static Message MakeGroupMessage(MessageSenderProvider sender, string text, long userId, long groupId) =>
        new(new MessageChain(new MessageDataId(1, 1), new MessageDataText(text)), sender)
        {
            Type = MessageType.GroupMessage,
            Sender = new SenderInfo(userId, "tester"),
            GroupInfo = new GroupInfo(groupId, "group", null),
            Command = text.AsMemory()
        };

    private static async Task DispatchAll(MessageDispatcher dispatcher, Message message)
    {
        foreach (var (plugin, method, subMsg) in dispatcher.Dispatch(message))
        {
            var state = await dispatcher.Invoke(plugin, method, subMsg);
            if (state == MarisaPluginTaskState.CompletedTask) break;
        }
    }

    private static List<MessageChain> DrainReplies(MessageQueueProvider queue)
    {
        var list = new List<MessageChain>();
        while (queue.SendQueue.Reader.TryRead(out var item)) list.Add(item.MessageChain);
        return list;
    }

    private static List<MessageToSend> DrainRawMessages(MessageQueueProvider queue)
    {
        var list = new List<MessageToSend>();
        while (queue.SendQueue.Reader.TryRead(out var item)) list.Add(item);
        return list;
    }

    private sealed class StubFriendBotDriver(
        IServiceProvider sp,
        IEnumerable<MarisaPluginBase> plugins,
        DictionaryProvider dict,
        MessageSenderProvider sender,
        MessageQueueProvider queue,
        long[] friendIds) : BotDriver.BotDriver(sp, plugins, dict, sender, queue)
    {
        private readonly HashSet<long> _friends = [.. friendIds];

        public override Task<bool> IsFriendAsync(long userId, CancellationToken cancellationToken = default) =>
            Task.FromResult(_friends.Contains(userId));

        protected override Task RecvMessage() => Task.CompletedTask;
        protected override Task SendMessage() => Task.CompletedTask;
    }

    #endregion
}
