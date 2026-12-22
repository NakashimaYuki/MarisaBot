using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Marisa.BotDriver;
using Marisa.BotDriver.DI;
using Marisa.BotDriver.DI.Message;
using Marisa.BotDriver.Entity.Message;
using Marisa.BotDriver.Entity.MessageData;
using Marisa.BotDriver.Entity.MessageSender;
using Marisa.BotDriver.Plugin;
using Marisa.Plugin.Shared.Dialog;
using Marisa.Plugin.Shared.Util;
using Microsoft.Extensions.DependencyInjection;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;

namespace Marisa.Plugin.Test;

public class OpenAiClientGeminiTest
{
    private sealed class FakeTimeProvider(DateTimeOffset start) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = start;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    [SetUp]
    public void SetUp()
    {
        ResetMessageDispatcherCache();
        MarisaChat.Sessions.Clear();
        MarisaChat.ContextBuffer.Clear();
    }

    [TearDown]
    public void TearDown()
    {
        MarisaChat.Sessions.Clear();
        MarisaChat.ContextBuffer.Clear();
        ResetMessageDispatcherCache();
    }

    private static void ResetMessageDispatcherCache()
    {
        const BindingFlags flags = BindingFlags.Static | BindingFlags.NonPublic;
        typeof(MessageDispatcher).GetField("_plugins", flags)?.SetValue(null, null);
        typeof(MessageDispatcher).GetField("_commands", flags)?.SetValue(null, null);
        typeof(MessageDispatcher).GetField("_subCommands", flags)?.SetValue(null, null);
    }

    [Test]
    public void IsGeminiEndpoint_Should_Match_GoogleApiHost()
    {
        Assert.That(OpenAiClient.IsGeminiEndpoint("https://generativelanguage.googleapis.com/v1beta"), Is.True);
        Assert.That(OpenAiClient.IsGeminiEndpoint("https://generativelanguage.googleapis.com/v1beta/openai"), Is.True);
        Assert.That(OpenAiClient.IsGeminiEndpoint("https://api.openai.com/v1"), Is.False);
        Assert.That(OpenAiClient.IsGeminiEndpoint(null), Is.False);
    }

    [Test]
    public void OrderAddressesIpv4First_Should_Prioritize_Ipv4_Before_Ipv6()
    {
        var input = new[]
        {
            IPAddress.Parse("2001:4860:4842:400::"),
            IPAddress.Parse("2001:4860:4845:400::"),
            IPAddress.Parse("172.217.114.4"),
            IPAddress.Parse("172.217.112.4")
        };

        var ordered = OpenAiClient.OrderAddressesIpv4First(input);

        Assert.That(ordered.Select(a => a.ToString()).ToArray(), Is.EqualTo(new[]
        {
            "172.217.114.4",
            "172.217.112.4",
            "2001:4860:4842:400::",
            "2001:4860:4845:400::"
        }));
    }

    [Test]
    public void BuildGeminiGenerateContentUrl_Should_Normalize_BaseAndModel()
    {
        Assert.That(
            OpenAiClient.BuildGeminiGenerateContentUrl("https://generativelanguage.googleapis.com/v1beta", "gemini-4-neon"),
            Is.EqualTo("https://generativelanguage.googleapis.com/v1beta/models/gemini-4-neon:generateContent")
        );
        Assert.That(
            OpenAiClient.BuildGeminiGenerateContentUrl("https://generativelanguage.googleapis.com/v1beta/openai/", "models/gemini-4-neon"),
            Is.EqualTo("https://generativelanguage.googleapis.com/v1beta/models/gemini-4-neon:generateContent")
        );
        Assert.That(
            OpenAiClient.BuildGeminiStreamGenerateContentUrl("https://generativelanguage.googleapis.com/v1beta", "gemini-4-neon"),
            Is.EqualTo("https://generativelanguage.googleapis.com/v1beta/models/gemini-4-neon:streamGenerateContent?alt=sse")
        );
    }

    [Test]
    public async Task ReadGeminiSseResponseAsync_Should_Concat_NonThought_Chunks_And_Keep_Final_Usage()
    {
        var sse = """
        data: {"candidates":[{"content":{"parts":[{"thought":true,"text":"thinking..."}]}}],"usageMetadata":{"promptTokenCount":10,"candidatesTokenCount":0,"totalTokenCount":20,"thoughtsTokenCount":10}}

        data: {"candidates":[{"content":{"parts":[{"text":"你好，"}]}}],"usageMetadata":{"promptTokenCount":10,"candidatesTokenCount":2,"totalTokenCount":22,"thoughtsTokenCount":10}}

        data: {"candidates":[{"content":{"parts":[{"text":"世界。"}],"role":"model"},"finishReason":"STOP"}],"usageMetadata":{"promptTokenCount":10,"candidatesTokenCount":5,"totalTokenCount":25,"thoughtsTokenCount":10}}

        """;

        await using var stream = new MemoryStream(Encoding.UTF8.GetBytes(sse));
        var (output, usage) = await OpenAiClient.ReadGeminiSseResponseAsync(stream);

        Assert.That(output, Is.EqualTo("你好，世界。"));
        Assert.That(usage?["totalTokenCount"]?.Value<int>(), Is.EqualTo(25));
        Assert.That(usage?["thoughtsTokenCount"]?.Value<int>(), Is.EqualTo(10));
    }

    [Test]
    public void ReadGeminiSseResponseAsync_Should_Throw_When_Stream_Blocked()
    {
        var sse = """
        data: {"promptFeedback":{"blockReason":"SAFETY"}}

        """;

        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(sse));
        var ex = Assert.ThrowsAsync<InvalidOperationException>(() => OpenAiClient.ReadGeminiSseResponseAsync(stream));
        Assert.That(ex!.Message, Does.Contain("SAFETY"));
    }

    [Test]
    public void OrderAddressesIpv4First_WithShuffle_Should_Still_Keep_All_Ipv4_Before_Ipv6()
    {
        var input = new[]
        {
            IPAddress.Parse("2001:4860:4842:400::"),
            IPAddress.Parse("172.217.112.4"),
            IPAddress.Parse("2001:4860:4845:400::"),
            IPAddress.Parse("172.217.114.4"),
            IPAddress.Parse("172.217.116.4")
        };

        var ordered = OpenAiClient.OrderAddressesIpv4First(input, new Random(42));
        Assert.That(ordered.Take(3).All(a => a.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork), Is.True);
        Assert.That(ordered.Skip(3).All(a => a.AddressFamily == System.Net.Sockets.AddressFamily.InterNetworkV6), Is.True);
    }

    [Test]
    public void BuildGeminiRequest_Should_Include_SystemInstruction_Search_And_LowestThinking()
    {
        var req = OpenAiClient.BuildGeminiRequest(
            "使用纯文本回复，不要使用 Markdown 格式。",
            "你好",
            ThinkingMode.Disabled,
            enableWebSearch: true
        );

        Assert.That(req["systemInstruction"]?["parts"]?[0]?["text"]?.Value<string>(), Is.EqualTo("使用纯文本回复，不要使用 Markdown 格式。"));
        Assert.That(req["contents"]?[0]?["parts"]?[0]?["text"]?.Value<string>(), Is.EqualTo("你好"));
        Assert.That(req["tools"]?[0]?["google_search"], Is.Not.Null);
        Assert.That(req["generationConfig"]?["thinkingConfig"]?["thinkingLevel"]?.Value<string>(), Is.EqualTo("LOW"));
    }

    [Test]
    public void BuildGeminiRequest_Should_Map_MultiTurn_History_Roles()
    {
        var req = OpenAiClient.BuildGeminiRequest(
            "system",
            [
                new ChatTurn("user", "推荐三首歌"),
                new ChatTurn("assistant", "1. A 2. B 3. C"),
                new ChatTurn("user", "第二首是谁写的")
            ],
            ThinkingMode.Low,
            enableWebSearch: true
        );

        var contents = (JArray)req["contents"]!;
        Assert.That(contents.Count, Is.EqualTo(3));
        Assert.That(contents[0]["role"]?.Value<string>(), Is.EqualTo("user"));
        Assert.That(contents[1]["role"]?.Value<string>(), Is.EqualTo("model"));
        Assert.That(contents[1]["parts"]?[0]?["text"]?.Value<string>(), Is.EqualTo("1. A 2. B 3. C"));
        Assert.That(contents[2]["role"]?.Value<string>(), Is.EqualTo("user"));
        Assert.That(contents[2]["parts"]?[0]?["text"]?.Value<string>(), Is.EqualTo("第二首是谁写的"));
    }

    [Test]
    public void BuildGeminiRequest_Should_Omit_Optional_Fields_When_Unset()
    {
        var req = OpenAiClient.BuildGeminiRequest("", "hello", ThinkingMode.Default, enableWebSearch: false);

        Assert.That(req["systemInstruction"], Is.Null);
        Assert.That(req["tools"], Is.Null);
        Assert.That(req["generationConfig"], Is.Null);
    }

    [Test]
    public void ExtractGeminiOutput_Should_Skip_Thought_Parts_And_Join_Text()
    {
        var json = JObject.Parse("""
        {
          "candidates": [
            {
              "content": {
                "parts": [
                  { "thought": true, "text": "internal thinking" },
                  { "text": "你好，" },
                  { "text": "魔理沙。" }
                ]
              }
            }
          ]
        }
        """);

        Assert.That(OpenAiClient.ExtractGeminiOutput(json), Is.EqualTo("你好，魔理沙。"));
    }

    [Test]
    public void ExtractGeminiOutput_Should_Throw_When_Blocked()
    {
        var json = JObject.Parse("""
        {
          "promptFeedback": { "blockReason": "SAFETY" }
        }
        """);

        var ex = Assert.Throws<InvalidOperationException>(() => OpenAiClient.ExtractGeminiOutput(json));
        Assert.That(ex!.Message, Does.Contain("SAFETY"));
    }

    [Test]
    public void Message_QuoteId_Should_Parse_OneBot_Reply_Segment()
    {
        var queue = new MessageQueueProvider();
        var sender = new MessageSenderProvider(queue);

        var withStringId = new Message(new MessageChain(
            new MessageDataId(10, 0),
            new MessageDataOneBotSegment("reply", new Dictionary<string, object?> { ["id"] = "987654321" }, MessageDataType.Quote),
            new MessageDataText("追问")
        ), sender);
        Assert.That(withStringId.QuoteId, Is.EqualTo(987654321L));

        var withLongId = new Message(new MessageChain(
            new MessageDataId(11, 0),
            new MessageDataOneBotSegment("reply", new Dictionary<string, object?> { ["id"] = 123456L }, MessageDataType.Quote),
            new MessageDataText("追问")
        ), sender);
        Assert.That(withLongId.QuoteId, Is.EqualTo(123456L));

        var withoutQuote = new Message(new MessageChain(new MessageDataId(12, 0), new MessageDataText("普通消息")), sender);
        Assert.That(withoutQuote.QuoteId, Is.Null);
    }

    [Test]
    public void SessionStore_Should_Support_Branching_Isolation_Expiration_And_Limits()
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 11, 23, 0, 0, 0, TimeSpan.Zero));
        var store = new MarisaChatSessionStore(clock, ttl: TimeSpan.FromHours(1), maxNodes: 3, maxHistoryTurns: 2);

        store.Record(101, null, 1000, "问题1", "回答1");
        store.Record(102, 101, 1000, "A追问", "A回答");
        store.Record(103, 101, 1000, "B从101分叉", "B回答");

        var branchA = store.BuildHistory(102, 1000, "A再追问");
        Assert.That(branchA.Select(t => (t.Role, t.Content)).ToArray(), Is.EqualTo(new[]
        {
            ("user", "问题1"),
            ("assistant", "回答1"),
            ("user", "A追问"),
            ("assistant", "A回答"),
            ("user", "A再追问"),
        }));

        var branchB = store.BuildHistory(103, 1000, "B再追问");
        Assert.That(branchB.Select(t => (t.Role, t.Content)).ToArray(), Is.EqualTo(new[]
        {
            ("user", "问题1"),
            ("assistant", "回答1"),
            ("user", "B从101分叉"),
            ("assistant", "B回答"),
            ("user", "B再追问"),
        }));

        Assert.That(store.Contains(102, 2000), Is.False);

        clock.Now = clock.Now.AddMinutes(30);
        store.Record(104, 102, 1000, "A再追问", "A再回答");
        Assert.That(store.Contains(101, 1000), Is.False);

        clock.Now = clock.Now.AddHours(2);
        Assert.That(store.Contains(104, 1000), Is.False);
    }

    [Test]
    public void SessionStore_Should_Persist_And_Reload_Across_Instances()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"marisa-chat-test-{Guid.NewGuid():N}");
        var path = Path.Combine(tempDir, "marisa-chat-sessions.json");
        try
        {
            var clock = new FakeTimeProvider(new DateTimeOffset(2026, 11, 24, 10, 0, 0, TimeSpan.Zero));
            var writer = new MarisaChatSessionStore(clock, ttl: TimeSpan.FromDays(7), storagePath: path);
            writer.Record(201, null, 100001, "第一句", "回复一");
            writer.Record(202, 201, 100001, "第二句", "回复二");

            Assert.That(File.Exists(path), Is.True);

            var reloaded = new MarisaChatSessionStore(clock, ttl: TimeSpan.FromDays(7), storagePath: path);
            Assert.That(reloaded.Contains(202, 100001), Is.True);
            var history = reloaded.BuildHistory(202, 100001, "第三句");
            Assert.That(history.Select(t => (t.Role, t.Content)).ToArray(), Is.EqualTo(new[]
            {
                ("user", "第一句"),
                ("assistant", "回复一"),
                ("user", "第二句"),
                ("assistant", "回复二"),
                ("user", "第三句"),
            }));

            clock.Now = clock.Now.AddDays(8);
            var expiredReload = new MarisaChatSessionStore(clock, ttl: TimeSpan.FromDays(7), storagePath: path);
            Assert.That(expiredReload.Contains(202, 100001), Is.False);

            File.WriteAllText(path, "{ invalid json");
            var corruptReload = new MarisaChatSessionStore(clock, ttl: TimeSpan.FromDays(7), storagePath: path);
            Assert.That(corruptReload.Contains(202, 100001), Is.False);
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true);
        }
    }

    [Test]
    public void GetGeminiHeaderTimeoutSeconds_Should_Use_FastFirst_And_LongerRetry()
    {
        Assert.That(OpenAiClient.GetGeminiHeaderTimeoutSeconds(1), Is.EqualTo(25));
        Assert.That(OpenAiClient.GetGeminiHeaderTimeoutSeconds(2), Is.EqualTo(50));
    }

    [Test]
    public async Task MarisaChat_Dispatch_Should_Route_Quote_And_Command_Without_DoubleFiring()
    {
        var queue = new MessageQueueProvider();
        var sender = new MessageSenderProvider(queue);
        var plugin = new MarisaChat();
        var sp = new ServiceCollection().BuildServiceProvider();
        var dispatcher = new MessageDispatcher([plugin], sp, new DictionaryProvider());

        MarisaChat.Sessions.Record(500, null, 8888, "首问", "首答");

        var quotedFollowUp = new Message(new MessageChain(
            new MessageDataId(501, 0),
            new MessageDataOneBotSegment("reply", new Dictionary<string, object?> { ["id"] = "500" }, MessageDataType.Quote),
            new MessageDataAt(99999),
            new MessageDataText("魔理沙 接着问")
        ), sender)
        {
            Type = MessageType.GroupMessage,
            GroupInfo = new GroupInfo(8888, "test-group", null),
            Sender = new SenderInfo(12345, "tester")
        };

        var quoteMatches = dispatcher.Dispatch(quotedFollowUp).ToList();
        Assert.That(quoteMatches.Count, Is.EqualTo(1));
        Assert.That(quoteMatches[0].Method.Name, Is.EqualTo("QuoteHandler"));

        var quotedImageOnly = new Message(new MessageChain(
            new MessageDataId(502, 0),
            new MessageDataOneBotSegment("reply", new Dictionary<string, object?> { ["id"] = "500" }, MessageDataType.Quote),
            new MessageDataImage { File = "a.png" }
        ), sender)
        {
            Type = MessageType.GroupMessage,
            GroupInfo = new GroupInfo(8888, "test-group", null),
            Sender = new SenderInfo(12345, "tester")
        };
        var quotedImageMatches = dispatcher.Dispatch(quotedImageOnly).ToList();
        Assert.That(quotedImageMatches.Count, Is.EqualTo(1));
        Assert.That(quotedImageMatches[0].Method.Name, Is.EqualTo("QuoteHandler"));

        var quotedStickerOnly = new Message(new MessageChain(
            new MessageDataId(504, 0),
            new MessageDataOneBotSegment("reply", new Dictionary<string, object?> { ["id"] = "500" }, MessageDataType.Quote),
            new MessageDataImage { File = "meme.gif", SubType = "1" }
        ), sender)
        {
            Type = MessageType.GroupMessage,
            GroupInfo = new GroupInfo(8888, "test-group", null),
            Sender = new SenderInfo(12345, "tester")
        };
        Assert.That(dispatcher.Dispatch(quotedStickerOnly).ToList(), Is.Empty);

        var freshEmpty = new Message(new MessageChain(new MessageDataId(503, 0), new MessageDataText("魔理沙")), sender)
        {
            Type = MessageType.FriendMessage,
            Sender = new SenderInfo(12345, "tester")
        };
        var freshMatches = dispatcher.Dispatch(freshEmpty).ToList();
        Assert.That(freshMatches.Count, Is.EqualTo(1));
        Assert.That(freshMatches[0].Method.Name, Is.EqualTo("CommandHandler"));

        var state = await dispatcher.Invoke(freshMatches[0].Plugin, freshMatches[0].Method, freshMatches[0].Message);
        Assert.That(state, Is.EqualTo(MarisaPluginTaskState.CompletedTask));
        Assert.That(queue.SendQueue.Reader.TryRead(out var reply), Is.True);
        var text = ((MessageDataText)reply!.MessageChain.Messages.Single()).Text.ToString();
        Assert.That(text, Is.EqualTo("请提供要询问的内容"));
    }

    [Test]
    public void BuildGeminiRequest_Should_Emit_InlineData_For_Multimodal_Turns()
    {
        var req = OpenAiClient.BuildGeminiRequest(
            "system",
            [new ChatTurn("user", "这是什么", [new ChatImage("image/jpeg", "QUJD")])],
            ThinkingMode.Low,
            enableWebSearch: true
        );

        var parts = (JArray)req["contents"]![0]!["parts"]!;
        Assert.That(parts.Count, Is.EqualTo(2));
        Assert.That(parts[0]["text"]?.Value<string>(), Is.EqualTo("这是什么"));
        Assert.That(parts[1]["inlineData"]?["mimeType"]?.Value<string>(), Is.EqualTo("image/jpeg"));
        Assert.That(parts[1]["inlineData"]?["data"]?.Value<string>(), Is.EqualTo("QUJD"));
    }

    [Test]
    public void ChatImageLoader_Should_Detect_Stickers_And_Resize_Large_Images()
    {
        Assert.That(ChatImageLoader.IsSticker(new MessageDataImage { SubType = "1" }), Is.True);
        Assert.That(ChatImageLoader.IsSticker(new MessageDataImage { Summary = "[动画表情]" }), Is.True);
        Assert.That(ChatImageLoader.IsSticker(new MessageDataImage { SubType = "0", Summary = "[图片]" }), Is.False);

        using var big = new Image<Rgba32>(2000, 1000);
        using var ms = new MemoryStream();
        big.SaveAsPng(ms);

        var normalized = ChatImageLoader.NormalizeImageBytes(ms.ToArray());
        Assert.That(normalized, Is.Not.Null);
        Assert.That(normalized!.Value.MimeType, Is.EqualTo("image/jpeg"));

        var outBytes = Convert.FromBase64String(normalized.Value.Base64Data);
        using var decoded = Image.Load(outBytes);
        Assert.That(decoded.Width, Is.EqualTo(1280));
        Assert.That(decoded.Height, Is.EqualTo(640));
    }

    [Test]
    public void ContextBuffer_Should_Track_Recent_Messages_And_Filter_Stickers()
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 11, 26, 6, 30, 0, TimeSpan.Zero));
        var buffer = new MarisaChatContextBuffer(clock);

        var regularImg = new MessageDataImage { Url = "https://example.com/chart.png", SubType = "0" };
        var stickerImg = new MessageDataImage { Url = "https://example.com/meme.gif", SubType = "1" };

        buffer.Add(new MarisaChatContextBuffer.Entry(1, 100001, 1001, "群友A", false, "这是一张成绩图", [], null, clock.Now));
        clock.Now = clock.Now.AddSeconds(10);
        buffer.Add(new MarisaChatContextBuffer.Entry(2, 100001, 1001, "群友A", false, "", [regularImg], null, clock.Now));
        clock.Now = clock.Now.AddSeconds(10);
        buffer.Add(new MarisaChatContextBuffer.Entry(3, 100001, 1002, "群友B", false, "", [stickerImg], null, clock.Now));

        var recent = buffer.GetRecent(100001, maxCount: 20, window: TimeSpan.FromMinutes(15));
        Assert.That(recent.Count, Is.EqualTo(3));

        var recentImgs = buffer.GetRecentNonStickerImages(100001, window: TimeSpan.FromMinutes(3), maxImages: 2);
        Assert.That(recentImgs.Count, Is.EqualTo(1));
        Assert.That(recentImgs[0].Image.Url, Is.EqualTo("https://example.com/chart.png"));

        var transcript = MarisaChatContextBuffer.FormatTranscript(recent);
        Assert.That(transcript, Does.Contain("群友A: 这是一张成绩图"));
        Assert.That(transcript, Does.Contain("群友A: [图片]"));
        Assert.That(transcript, Does.Contain("群友B: [表情]"));
    }

    [Test]
    public async Task MarisaChat_AtBot_Should_Respect_ActiveDialog_And_Avoid_DoubleFiring()
    {
        const long botQq = 123456789;
        const long groupId = 100001;

        var queue = new MessageQueueProvider();
        var sender = new MessageSenderProvider(queue);
        var dict = new DictionaryProvider().Add("QQ", botQq);
        var sp = new ServiceCollection().AddSingleton(dict).BuildServiceProvider();
        var observer = new MarisaChatContextObserver();
        var chat = new MarisaChat();
        var dispatcher = new MessageDispatcher([observer, chat], sp, dict);

        var normalAt = new Message(new MessageChain(
            new MessageDataId(601, 0),
            new MessageDataAt(botQq),
            new MessageDataText("今天天气怎么样")
        ), sender)
        {
            Type = MessageType.GroupMessage,
            GroupInfo = new GroupInfo(groupId, "test-group", null),
            Sender = new SenderInfo(12345, "tester")
        };

        var matches = dispatcher.Dispatch(normalAt).ToList();
        Assert.That(matches.Select(m => m.Method.Name).ToArray(), Is.EqualTo(new[] { "Observe", "AtHandler" }));
        Assert.That(await dispatcher.Invoke(matches[0].Plugin, matches[0].Method, matches[0].Message), Is.EqualTo(MarisaPluginTaskState.NoResponse));
        Assert.That(MarisaChat.ContextBuffer.TryGet(groupId, 601, out _), Is.True);

        var bareAt = new Message(new MessageChain(new MessageDataId(602, 0), new MessageDataAt(botQq)), sender)
        {
            Type = MessageType.GroupMessage,
            GroupInfo = new GroupInfo(groupId, "test-group", null),
            Sender = new SenderInfo(12345, "tester")
        };
        Assert.That(dispatcher.Dispatch(bareAt).Select(m => m.Method.Name).ToArray(), Is.EqualTo(new[] { "Observe" }));

        var atWithPrefix = new Message(new MessageChain(
            new MessageDataId(603, 0),
            new MessageDataAt(botQq),
            new MessageDataText("魔理沙 帮我查一下")
        ), sender)
        {
            Type = MessageType.GroupMessage,
            GroupInfo = new GroupInfo(groupId, "test-group", null),
            Sender = new SenderInfo(12345, "tester")
        };
        Assert.That(dispatcher.Dispatch(atWithPrefix).Select(m => m.Method.Name).ToArray(), Is.EqualTo(new[] { "Observe", "CommandHandler" }));

        Marisa.Plugin.Shared.Dialog.Dialog.MessageHandler dummyDialog = _ => Task.FromResult(MarisaPluginTaskState.NoResponse);
        Assert.That(DialogManager.TryAddDialog((groupId, null), dummyDialog, chat), Is.True);
        try
        {
            var atDuringGuessGame = new Message(new MessageChain(
                new MessageDataId(604, 0),
                new MessageDataAt(botQq),
                new MessageDataText("潘多拉")
            ), sender)
            {
                Type = MessageType.GroupMessage,
                GroupInfo = new GroupInfo(groupId, "test-group", null),
                Sender = new SenderInfo(12345, "tester")
            };
            Assert.That(dispatcher.Dispatch(atDuringGuessGame).Select(m => m.Method.Name).ToArray(), Is.EqualTo(new[] { "Observe" }));
        }
        finally
        {
            DialogManager.RemoveDialog((groupId, null), dummyDialog);
        }
    }

    private sealed class FakeForwardBotDriver(Dictionary<string, IReadOnlyList<ForwardedMessageNode>> forwards)
        : BotDriver.BotDriver(
            new ServiceCollection().BuildServiceProvider(),
            [],
            new DictionaryProvider(),
            new MessageSenderProvider(new MessageQueueProvider()),
            new MessageQueueProvider())
    {
        protected override Task RecvMessage() => Task.CompletedTask;
        protected override Task SendMessage() => Task.CompletedTask;

        public override Task<IReadOnlyList<ForwardedMessageNode>?> GetForwardMessagesAsync(string forwardId, CancellationToken cancellationToken = default)
            => Task.FromResult(forwards.TryGetValue(forwardId, out var list) ? list : null);
    }

    [Test]
    public async Task ExpandForwardTranscriptAsync_Should_Expand_Nested_Skip_Stickers_And_Truncate()
    {
        var img1 = new MessageDataImage { Url = "https://example.com/pic1.png", SubType = "0" };
        var sticker = new MessageDataImage { Url = "https://example.com/sticker.gif", SubType = "1" };

        var driver = new FakeForwardBotDriver(new Dictionary<string, IReadOnlyList<ForwardedMessageNode>>
        {
            ["root-1"] =
            [
                new ForwardedMessageNode("小A", 1, null, "外层消息", [img1, sticker], ["child-1"], []),
                new ForwardedMessageNode("小C", 3, null, "外层第二句", [], [], [])
            ],
            ["child-1"] =
            [
                new ForwardedMessageNode("小B", 2, null, "内层消息", [], ["root-1"], [])
            ]
        });

        var (transcript, images) = await MarisaChat.ExpandForwardTranscriptAsync("root-1", driver);
        Assert.That(transcript, Does.Contain("小A: 外层消息 [2张图片] [合并转发]"));
        Assert.That(transcript, Does.Contain("  小B: 内层消息 [合并转发]"));
        Assert.That(transcript, Does.Contain("小C: 外层第二句"));
        Assert.That(images.Count, Is.EqualTo(1));
        Assert.That(images[0].Image.Url, Is.EqualTo("https://example.com/pic1.png"));

        var (limited, _) = await MarisaChat.ExpandForwardTranscriptAsync("root-1", driver, maxNodes: 1);
        Assert.That(limited, Does.Contain("转发记录过长，仅展示前 1 条"));
    }

    [Test]
    public async Task MarisaChatContextObserver_Should_Record_ForwardId_And_Format_Tag()
    {
        var queue = new MessageQueueProvider();
        var sender = new MessageSenderProvider(queue);
        var dict = new DictionaryProvider();
        var sp = new ServiceCollection().AddSingleton(dict).BuildServiceProvider();
        var dispatcher = new MessageDispatcher([new MarisaChatContextObserver()], sp, dict);

        var forwardMsg = new Message(new MessageChain(
            new MessageDataId(701, 0),
            new MessageDataOneBotSegment("forward", new Dictionary<string, object?> { ["id"] = "fwd-xyz" }, MessageDataType.Forward)
        ), sender)
        {
            Type = MessageType.GroupMessage,
            GroupInfo = new GroupInfo(100001, "test-group", null),
            Sender = new SenderInfo(12345, "转发君")
        };

        Assert.That(forwardMsg.ForwardId, Is.EqualTo("fwd-xyz"));

        var matches = dispatcher.Dispatch(forwardMsg).ToList();
        Assert.That(matches.Count, Is.EqualTo(1));
        Assert.That(await dispatcher.Invoke(matches[0].Plugin, matches[0].Method, matches[0].Message), Is.EqualTo(MarisaPluginTaskState.NoResponse));

        Assert.That(MarisaChat.ContextBuffer.TryGet(100001, 701, out var entry), Is.True);
        Assert.That(entry.ForwardId, Is.EqualTo("fwd-xyz"));
        Assert.That(MarisaChatContextBuffer.FormatTranscript([entry]), Does.Contain("转发君: [合并转发]"));
    }
}
