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
using Marisa.Plugin.Shared.MaiMaiDx;
using Marisa.Plugin.Shared.Util;
using Marisa.Plugin.Shared.Util.SongDb;
using Microsoft.Extensions.DependencyInjection;
using Newtonsoft.Json;
using NUnit.Framework;
using MaiMaiDxPlugin = Marisa.Plugin.MaiMaiDx.MaiMaiDx;

namespace Marisa.Plugin.Test;

[TestFixture]
[NonParallelizable]
public class PlateHelpReplyTest
{
    private static readonly FieldInfo[] DispatcherCaches =
    [
        typeof(MessageDispatcher).GetField("_plugins", BindingFlags.Static | BindingFlags.NonPublic)!,
        typeof(MessageDispatcher).GetField("_commands", BindingFlags.Static | BindingFlags.NonPublic)!,
        typeof(MessageDispatcher).GetField("_subCommands", BindingFlags.Static | BindingFlags.NonPublic)!
    ];

    private static readonly PropertyInfo RenderPlateHelpOverrideProp =
        typeof(MaiMaiDxPlugin).GetProperty("RenderPlateHelpOverride", BindingFlags.Static | BindingFlags.NonPublic)!;

    private static void SetRenderPlateHelpOverride(Func<Guid, Task<string>>? fn) =>
        RenderPlateHelpOverrideProp.SetValue(null, fn);

    private string _testRoot = null!;
    private string _sourceConfig = null!;
    private object?[] _savedDispatcherCaches = null!;
    private bool _savedDisableWebApi;

    [SetUp]
    public void SetUp()
    {
        _testRoot = Path.Combine(Path.GetTempPath(), nameof(PlateHelpReplyTest), Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_testRoot);
        _sourceConfig = Path.GetFullPath(Path.Combine(TestContext.CurrentContext.TestDirectory, "../../../..", "Marisa.StartUp/config.yaml"));
        _savedDispatcherCaches = DispatcherCaches.Select(f => f.GetValue(null)).ToArray();
        _savedDisableWebApi = WebApi.DisableWebApi;
        WebApi.DisableWebApi = true;
        SetRenderPlateHelpOverride(null);

        WriteIsolatedConfig();
    }

    [TearDown]
    public void TearDown()
    {
        SetRenderPlateHelpOverride(null);
        WebApi.DisableWebApi = _savedDisableWebApi;

        for (var i = 0; i < DispatcherCaches.Length; i++)
            DispatcherCaches[i].SetValue(null, _savedDispatcherCaches[i]);

        ConfigurationManager.SetConfigFilePath(_sourceConfig);
        if (Directory.Exists(_testRoot))
        {
            Directory.Delete(_testRoot, true);
        }
    }

    [TestCase("mai 完成表")]
    [TestCase("mai 完成表 帮助")]
    [TestCase("mai 完成表 help")]
    [TestCase("mai 完成表帮助")]
    [TestCase("mai 完成表HELP")]
    public async Task BareOrExplicitHelpCommand_RendersHelpImage_AndNeverDumpsPlainTextWall(string command)
    {
        Guid capturedContextId = Guid.Empty;
        SetRenderPlateHelpOverride(id =>
        {
            capturedContextId = id;
            return Task.FromResult("ZmFrZS1oZWxwLWltYWdl");
        });

        var (provider, queue, sender, driver, dispatcher) = CreateHarness();
        await using var _ = provider;

        await DispatchAsync(dispatcher, CreateMessage(sender, command, 10001, groupId: 20001));
        var sent = DrainSent(queue);

        Assert.Multiple(() =>
        {
            Assert.That(sent, Has.Count.EqualTo(1), command);
            Assert.That(capturedContextId, Is.Not.EqualTo(Guid.Empty), "must populate WebContext for /help?id=...");
            Assert.That(sent[0].MessageChain.Messages.OfType<MessageDataImage>().Count(), Is.EqualTo(1), command);
            Assert.That(sent[0].MessageChain.Text.Trim(), Is.Empty, "help command should reply with clean image only");
            Assert.That(driver.EmojiCalls, Is.Empty, "native mai command must never add emoji reactions");
        });

        // Verify the stored WebContext JSON payload conforms to Help.vue custom payload contract
        var stored = WebContext.Get(capturedContextId, "help");
        var json = JsonConvert.SerializeObject(stored);
        Assert.Multiple(() =>
        {
            Assert.That(json, Does.Contain("舞萌 DX · 完成表使用指南"));
            Assert.That(json, Does.Contain("音击中二"));
            Assert.That(json, Does.Contain("丸"));
            Assert.That(json, Does.Contain("廻"));
            Assert.That(json, Does.Contain("真超檄"));
            Assert.That(json, Does.Contain("真-辉"));
            Assert.That(json, Does.Contain("天界区域5"));
            Assert.That(json, Does.Contain("天界系列"));
            Assert.That(json, Does.Contain("扉门区域"));
            Assert.That(json, Does.Contain("神明区域"));
            Assert.That(json, Does.Not.Contain("大区域"));
            Assert.That(json, Does.Contain("万花筒"));
            Assert.That(json, Does.Contain("\"sections\""));
            Assert.That(json, Does.Contain("可尝试以下指令"));
            Assert.That(json, Does.Not.Contain("可直接复制"));
            Assert.That(json, Does.Contain("多范围条件取**交集**"));
            Assert.That(json, Does.Not.Contain("提示："));
        });
    }

    [TestCase("mai 东方舞萌完成表", "类别只能指定一次")]
    [TestCase("mai 13+15完成表", "难度或定数只能指定一次")]
    [TestCase("mai 真红谱//紫谱完成表", "谱面难度格式错误")]
    [TestCase("mai 辉-真完成表", "版本格式错误")]
    [TestCase("mai 舞-熊完成表", "版本格式错误")]
    [TestCase("mai 真-超-檄完成表", "版本格式错误")]
    [TestCase("mai 天界区域5 青春区域完成表", "区域只能指定一次")]
    public async Task SyntaxError_RepliesWithShortOneLineErrorAndRenderedHelpImage(string command, string expectedError)
    {
        var renderCalls = 0;
        SetRenderPlateHelpOverride(_ =>
        {
            renderCalls++;
            return Task.FromResult("ZmFrZS1lcnJvci1oZWxwLWltYWdl");
        });

        var (provider, queue, sender, driver, dispatcher) = CreateHarness();
        await using var _ = provider;

        await DispatchAsync(dispatcher, CreateMessage(sender, command, 10002, groupId: 20001));
        var sent = DrainSent(queue);

        Assert.Multiple(() =>
        {
            Assert.That(sent, Has.Count.EqualTo(1));
            Assert.That(renderCalls, Is.EqualTo(1));
            Assert.That(sent[0].MessageChain.Messages.OfType<MessageDataImage>().Count(), Is.EqualTo(1));
            Assert.That(sent[0].MessageChain.Text, Does.Contain(expectedError));
            Assert.That(sent[0].MessageChain.Text.Split('\n').Length, Is.LessThanOrEqualTo(2),
                "error text must stay concise 1 line, never a 40-line usage wall");
            Assert.That(sent[0].MessageChain.Text.Length, Is.LessThan(120));
            Assert.That(driver.EmojiCalls, Is.Empty);
        });
    }

    [Test]
    public async Task RenderFailure_FallsBackToShortHint_NeverDumps40LineWall()
    {
        SetRenderPlateHelpOverride(_ =>
            throw new WebRenderFailedException("http://127.0.0.1:14311/help?id=test", "https://example.invalid/help", new Exception("chrome unavailable")));

        var (provider, queue, sender, _, dispatcher) = CreateHarness();
        await using var _ = provider;

        await DispatchAsync(dispatcher, CreateMessage(sender, "mai 东方舞萌完成表", 10003, groupId: 20001));
        var sent = DrainSent(queue);

        Assert.Multiple(() =>
        {
            Assert.That(sent, Has.Count.EqualTo(1));
            Assert.That(sent[0].MessageChain.Messages.OfType<MessageDataImage>().Count(), Is.EqualTo(0));
            Assert.That(sent[0].MessageChain.Text, Does.Contain("类别只能指定一次"));
            Assert.That(sent[0].MessageChain.Text.Split('\n').Length, Is.LessThanOrEqualTo(3),
                "fallback must be a brief 1-2 line hint, never a 40-line wall");
            Assert.That(sent[0].MessageChain.Text.Length, Is.LessThan(260));
        });
    }

    [Test]
    public async Task DisableWebApi_HandlesHelpImageReplyWithoutLaunchingChrome()
    {
        WebApi.DisableWebApi = true;
        SetRenderPlateHelpOverride(null);

        var (provider, queue, sender, _, dispatcher) = CreateHarness();
        await using var _ = provider;

        await DispatchAsync(dispatcher, CreateMessage(sender, "mai 完成表", 10004, groupId: 20001));
        var sent = DrainSent(queue);

        Assert.Multiple(() =>
        {
            Assert.That(sent, Has.Count.EqualTo(1));
            Assert.That(sent[0].MessageChain.Messages.OfType<MessageDataImage>().Count(), Is.EqualTo(1));
            Assert.That(sent[0].MessageChain.Text.Trim(), Is.Empty);
        });
    }

    [Test]
    public async Task OngekiChunithmCompoundQuery_ParsesWithoutCategoryConflictError()
    {
        var (provider, queue, sender, _, dispatcher) = CreateHarness([
            CreateSong(77001, "音击&中二节奏", 13.9, "maimai でらっくす PRiSM")
        ]);
        await using var _ = provider;

        // No song matches 14.9 in our minimal test catalog -> confirms parsing SUCCEEDED and reached chart lookup
        // (and did NOT fail with "类别只能指定一次"!)
        await DispatchAsync(dispatcher, CreateMessage(sender, "mai 音击中二14.9神完成表", 10005, groupId: 20001));
        var sent = DrainSent(queue);

        Assert.Multiple(() =>
        {
            Assert.That(sent, Has.Count.EqualTo(1));
            Assert.That(sent[0].MessageChain.Text, Does.Not.Contain("类别只能指定一次"));
            Assert.That(sent[0].MessageChain.Text, Does.Contain("没有找到"));
            Assert.That(sent[0].MessageChain.Text, Does.Contain("音击中二"));
        });
    }

    [Test]
    public void PlateTrigger_DoesNotHijackUnrelatedTextStartingWithPlateKeyword()
    {
        Assert.Multiple(() =>
        {
            Assert.That(MaiMaiDxPlugin.IsPlateHelpRequest("完成表".AsMemory()), Is.True);
            Assert.That(MaiMaiDxPlugin.IsPlateHelpRequest("完成表 帮助".AsMemory()), Is.True);
            Assert.That(MaiMaiDxPlugin.IsPlateHelpRequest("完成表 help".AsMemory()), Is.True);
            Assert.That(MaiMaiDxPlugin.IsPlateHelpRequest("完成表 随便聊聊".AsMemory()), Is.False);
            Assert.That(MaiMaiDxPlugin.IsPlateHelpRequest("b50".AsMemory()), Is.False);
        });
    }

    private void WriteIsolatedConfig()
    {
        var maimaiResDir = Path.Combine(_testRoot, "maimai");
        Directory.CreateDirectory(maimaiResDir);
        File.WriteAllText(Path.Combine(maimaiResDir, "aliases.tsv"), "");
        var configPath = Path.Combine(_testRoot, "config.yaml");
        File.WriteAllText(configPath, $$"""
            onebot:
              selfId: '999888777'
            tempPath: '{{_testRoot}}'
            resourceRoot: '{{_testRoot}}'
            databasePath: plate-help-reply-test.db
            maimai:
              resourcePath: '{{maimaiResDir}}'
              tempPath: '{{_testRoot}}'
            web:
              public: https://bot.example.invalid
              private: http://127.0.0.1:14311
            """);
        ConfigurationManager.SetConfigFilePath(configPath);
    }

    private (ServiceProvider Provider, MessageQueueProvider Queue, MessageSenderProvider Sender, StubBotDriver Driver, MessageDispatcher Dispatcher)
        CreateHarness(List<MaiMaiSong>? overrideSongs = null)
    {
        foreach (var field in DispatcherCaches) field.SetValue(null, null);
        var services = new ServiceCollection()
            .AddSingleton<TimeProvider>(TimeProvider.System)
            .AddSingleton<MessageQueueProvider>()
            .AddSingleton<MessageSenderProvider>()
            .AddSingleton<DictionaryProvider>();
        services.AddSingleton<StubBotDriver>(sp => new StubBotDriver(
            sp,
            sp.GetRequiredService<DictionaryProvider>(),
            sp.GetRequiredService<MessageSenderProvider>(),
            sp.GetRequiredService<MessageQueueProvider>()));
        services.AddSingleton<BotDriver.BotDriver>(sp => sp.GetRequiredService<StubBotDriver>());
        var provider = services.BuildServiceProvider();
        var driver = provider.GetRequiredService<StubBotDriver>();
        var queue = provider.GetRequiredService<MessageQueueProvider>();
        var sender = provider.GetRequiredService<MessageSenderProvider>();
        var maiPlugin = new MaiMaiDxPlugin();
        var aliasPath = Path.Combine(_testRoot, "maimai", "aliases.tsv");
        var tempAliasPath = Path.Combine(_testRoot, "MaiMaiSongAliasTemp.txt");
        var songDbField = typeof(MaiMaiDxPlugin).GetField("<SongDb>k__BackingField", BindingFlags.Instance | BindingFlags.NonPublic)!;
        songDbField.SetValue(maiPlugin, new SongDb<MaiMaiSong>(aliasPath, tempAliasPath, () => overrideSongs ?? []));
        var dispatcher = new MessageDispatcher([maiPlugin], provider, new DictionaryProvider());
        return (provider, queue, sender, driver, dispatcher);
    }

    private static async Task DispatchAsync(MessageDispatcher dispatcher, Message message)
    {
        foreach (var (plugin, method, routed) in dispatcher.Dispatch(message))
        {
            if (await dispatcher.Invoke(plugin, method, routed) == MarisaPluginTaskState.CompletedTask) break;
        }
    }

    private static Message CreateMessage(MessageSenderProvider sender, string text, long userId, long? groupId) =>
        new(new MessageChain(new MessageDataId(1, 0), new MessageDataText(text)), sender)
        {
            Sender = new SenderInfo(userId, "tester"),
            GroupInfo = groupId == null ? null : new GroupInfo(groupId.Value, "group", null),
            Type = groupId == null ? MessageType.FriendMessage : MessageType.GroupMessage
        };

    private static List<MessageToSend> DrainSent(MessageQueueProvider queue)
    {
        var list = new List<MessageToSend>();
        while (queue.SendQueue.Reader.TryRead(out var item)) list.Add(item);
        return list;
    }

    private static MaiMaiSong CreateSong(long id, string genre, double masterConstant, string version)
    {
        dynamic song = new ExpandoObject();
        song.id = id.ToString();
        song.title = $"song-{id}";
        song.type = "DX";
        dynamic basicInfo = new ExpandoObject();
        basicInfo.title = song.title;
        basicInfo.artist = "artist";
        basicInfo.genre = genre;
        basicInfo.bpm = 160;
        basicInfo.release_date = "2025-01-01";
        basicInfo.from = version;
        basicInfo.is_new = false;
        song.basic_info = basicInfo;
        song.ds = new[] { 4.0, 7.0, 10.0, masterConstant };
        song.level = new[] { "4", "7", "10", "13+" };
        song.charts = Enumerable.Range(0, 4).Select(_ =>
        {
            dynamic chart = new ExpandoObject();
            chart.notes = new long[] { 100, 10, 10, 5 };
            chart.charter = "charter";
            return chart;
        }).ToArray();
        return new MaiMaiSong(song);
    }

    private sealed class StubBotDriver(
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
}
