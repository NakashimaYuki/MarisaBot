using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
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
using Marisa.Configuration;
using Marisa.Database;
using Marisa.Database.Entity;
using Marisa.Database.Entity.Plugin.Chunithm;
using Marisa.Database.Entity.Plugin.DivingFish;
using Marisa.Database.Entity.Plugin.Lxns;
using Marisa.Database.Entity.Plugin.MaiMaiDx;
using Marisa.Plugin.MaiMaiDx;
using Marisa.Plugin.Shared.MaiMaiDx;
using Marisa.Plugin.Shared.Util;
using Microsoft.Extensions.DependencyInjection;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using Realms;
using Realms.Schema;
using YamlDotNet.Serialization;
using YamlDotNet.Serialization.NamingConventions;

namespace Marisa.Plugin.Test;

public class P0AiResilienceTest
{
    private sealed class FakeTimeProvider(DateTimeOffset startUtc) : TimeProvider
    {
        public DateTimeOffset NowUtc { get; set; } = startUtc;
        public override DateTimeOffset GetUtcNow() => NowUtc;
    }

    private sealed class StallingSseStream(byte[] initialBytes, TimeSpan stallDuration) : Stream
    {
        private int _offset;
        private bool _stalled;

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (_offset < initialBytes.Length)
            {
                var toCopy = Math.Min(buffer.Length, initialBytes.Length - _offset);
                initialBytes.AsMemory(_offset, toCopy).CopyTo(buffer);
                _offset += toCopy;
                return toCopy;
            }

            if (!_stalled)
            {
                _stalled = true;
                await Task.Delay(stallDuration, cancellationToken);
            }

            return 0;
        }
    }

    private sealed class RecordingEmojiBotDriver(
        IServiceProvider serviceProvider,
        MessageSenderProvider senderProvider,
        MessageQueueProvider queueProvider)
        : BotDriver.BotDriver(
            serviceProvider,
            [],
            new DictionaryProvider(),
            senderProvider,
            queueProvider)
    {
        public List<(long MessageId, string EmojiId, bool Set)> EmojiCalls { get; } = [];

        protected override Task RecvMessage() => Task.CompletedTask;
        protected override Task SendMessage() => Task.CompletedTask;

        public override Task SetMessageEmojiLikeAsync(
            long messageId,
            string emojiId = DefaultAckEmojiId,
            bool set = true,
            CancellationToken cancellationToken = default)
        {
            EmojiCalls.Add((messageId, emojiId, set));
            return Task.CompletedTask;
        }
    }

    private string _tempDir = string.Empty;

    [SetUp]
    public void SetUp()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"marisa-p0-ai-test-{Guid.NewGuid():N}");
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

    // ─── 1. OpenAIConfiguration FallbackModels ───

    [Test]
    public void OpenAIConfiguration_Should_Default_FallbackModels_To_Neon_And_Allow_Yaml_Override()
    {
        var defaultCfg = new OpenAIConfiguration { Model = "gemini-4-helium" };
        Assert.That(defaultCfg.FallbackModels, Is.EqualTo(new[] { "gemini-4-neon" }));

        var chainDefault = OpenAiClient.ResolveGeminiModelChain(defaultCfg.Model, defaultCfg.FallbackModels);
        Assert.That(chainDefault, Is.EqualTo(new[] { "gemini-4-helium", "gemini-4-neon" }));

        var deserializer = new DeserializerBuilder()
            .WithNamingConvention(CamelCaseNamingConvention.Instance)
            .Build();

        var yamlWithoutFallback = """
            endpoint: https://generativelanguage.googleapis.com/v1beta
            model: gemini-4-helium
            """;
        var parsedDefault = deserializer.Deserialize<OpenAIConfiguration>(yamlWithoutFallback);
        Assert.That(parsedDefault.FallbackModels, Is.EqualTo(new[] { "gemini-4-neon" }));

        var yamlWithOverride = """
            endpoint: https://generativelanguage.googleapis.com/v1beta
            model: gemini-4-helium
            fallbackModels:
              - gemini-4-neon
              - gemini-2.5-flash
            """;
        var parsedOverride = deserializer.Deserialize<OpenAIConfiguration>(yamlWithOverride);
        Assert.That(parsedOverride.FallbackModels, Is.EqualTo(new[] { "gemini-4-neon", "gemini-2.5-flash" }));

        // Deduplicates models/ prefix and identical primary
        var deduped = OpenAiClient.ResolveGeminiModelChain("models/gemini-4-neon", ["gemini-4-neon", "models/gemini-2.5-flash"]);
        Assert.That(deduped, Is.EqualTo(new[] { "gemini-4-neon", "gemini-2.5-flash" }));
    }

    // ─── 2. Cascading Fallback: 15s Timeout & 429/500/502/503/504 ───

    [Test]
    public async Task ExecuteGeminiChatWithFallbackAsync_Should_Use_15s_HeaderTimeout_And_Switch_To_Hydrogen_On_Timeout()
    {
        Assert.That(OpenAiClient.GetGeminiHeaderTimeoutSeconds(1, hasFallback: true), Is.EqualTo(15));
        Assert.That(OpenAiClient.GetGeminiHeaderTimeoutSeconds(1, hasFallback: false), Is.EqualTo(25));
        Assert.That(OpenAiClient.GetGeminiHeaderTimeoutSeconds(2, hasFallback: false), Is.EqualTo(50));

        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 17, 8, 0, 0, TimeSpan.Zero));
        var breaker = new GeminiModelCircuitBreaker(clock);
        var attempted = new List<(string Model, int HeaderTimeout, bool HasNextFallback)>();

        var initReq = OpenAiClient.BuildGeminiRequest("sys", "你好", ThinkingMode.Low, enableWebSearch: false);
        var result = await OpenAiClient.ExecuteGeminiChatWithFallbackAsync(
            initReq,
            primaryModel: "gemini-4-neon",
            fallbackModels: ["gemini-4-hydrogen"],
            functionTools: null,
            sendTurnForModelAsync: (model, _, headerTimeoutSec, hasNextFallback, _) =>
            {
                attempted.Add((model, headerTimeoutSec, hasNextFallback));
                if (model == "gemini-4-neon")
                {
                    throw new TimeoutException("Gemini stream timed out at headers after 15002ms");
                }

                return Task.FromResult(new GeminiSseTurnResult(
                    "氢模型顶上了！",
                    [],
                    null,
                    JObject.Parse("""{"promptTokenCount":12,"candidatesTokenCount":8,"totalTokenCount":20}"""),
                    "STOP"));
            },
            circuitBreaker: breaker);

        Assert.That(attempted, Is.EqualTo(new[]
        {
            ("gemini-4-neon", 15, true),
            ("gemini-4-hydrogen", 25, false)
        }));
        Assert.That(result.Output, Is.EqualTo("氢模型顶上了！"));
        Assert.That(result.RequestedModel, Is.EqualTo("gemini-4-neon"));
        Assert.That(result.ActualModel, Is.EqualTo("gemini-4-hydrogen"));
        Assert.That(result.UsedFallback, Is.True);
        Assert.That(result.FallbackModel, Is.EqualTo("gemini-4-hydrogen"));
    }

    [TestCase(HttpStatusCode.TooManyRequests)]
    [TestCase(HttpStatusCode.InternalServerError)]
    [TestCase(HttpStatusCode.BadGateway)]
    [TestCase(HttpStatusCode.ServiceUnavailable)]
    [TestCase(HttpStatusCode.GatewayTimeout)]
    public async Task ExecuteGeminiChatWithFallbackAsync_Should_Switch_To_Hydrogen_On_Transient_Http_Errors(HttpStatusCode statusCode)
    {
        var ex = new HttpRequestException($"HTTP {(int)statusCode}", null, statusCode);
        Assert.That(OpenAiClient.IsTransientGeminiFailure(ex), Is.True);

        var breaker = new GeminiModelCircuitBreaker(new FakeTimeProvider(DateTimeOffset.UtcNow));
        var modelsTried = new List<string>();
        var initReq = OpenAiClient.BuildGeminiRequest("sys", "测试降级", ThinkingMode.Low, enableWebSearch: false);

        var result = await OpenAiClient.ExecuteGeminiChatWithFallbackAsync(
            initReq,
            "gemini-4-neon",
            ["gemini-4-hydrogen"],
            functionTools: null,
            sendTurnForModelAsync: (model, _, _, _, _) =>
            {
                modelsTried.Add(model);
                if (model == "gemini-4-neon") throw ex;
                return Task.FromResult(new GeminiSseTurnResult("fallback ok", [], null, null, "STOP"));
            },
            circuitBreaker: breaker);

        Assert.That(modelsTried, Is.EqualTo(new[] { "gemini-4-neon", "gemini-4-hydrogen" }));
        Assert.That(result.Output, Is.EqualTo("fallback ok"));
        Assert.That(result.UsedFallback, Is.True);
        Assert.That(result.FallbackModel, Is.EqualTo("gemini-4-hydrogen"));
    }

    [Test]
    public void ExecuteGeminiChatWithFallbackAsync_Should_Not_Fallback_On_400_BadRequest()
    {
        var badReq = new HttpRequestException("Bad Request", null, HttpStatusCode.BadRequest);
        Assert.That(OpenAiClient.IsTransientGeminiFailure(badReq), Is.False);

        var breaker = new GeminiModelCircuitBreaker(new FakeTimeProvider(DateTimeOffset.UtcNow));
        var modelsTried = new List<string>();
        var initReq = OpenAiClient.BuildGeminiRequest("sys", "bad", ThinkingMode.Low, enableWebSearch: false);

        Assert.ThrowsAsync<HttpRequestException>(() => OpenAiClient.ExecuteGeminiChatWithFallbackAsync(
            initReq,
            "gemini-4-neon",
            ["gemini-4-hydrogen"],
            functionTools: null,
            sendTurnForModelAsync: (model, _, _, _, _) =>
            {
                modelsTried.Add(model);
                throw badReq;
            },
            circuitBreaker: breaker));

        Assert.That(modelsTried, Is.EqualTo(new[] { "gemini-4-neon" }));
    }

    // ─── 3. Tool Loop Preservation Across Fallback ───

    [Test]
    public async Task ExecuteGeminiChatWithFallbackAsync_Should_Preserve_ToolLoop_Contents_And_Results_On_MidLoop_Fallback()
    {
        var breaker = new GeminiModelCircuitBreaker(new FakeTimeProvider(DateTimeOffset.UtcNow));
        var toolExecCount = 0;
        var tool = new GeminiFunctionTool(
            "lookup_rating",
            "查玩家 Rating",
            JObject.Parse("""{"type":"OBJECT","properties":{"name":{"type":"STRING"}}}"""),
            (args, _) =>
            {
                toolExecCount++;
                return Task.FromResult(new JObject
                {
                    ["player"] = args["name"]?.Value<string>() ?? "unknown",
                    ["rating"] = 15680
                });
            });

        var initReq = OpenAiClient.BuildGeminiRequest("sys", [new ChatTurn("user", "查一下小明的 Rating")], ThinkingMode.Low, enableWebSearch: false, [tool]);
        var callSequence = new List<(string Model, int ContentsCount)>();
        JArray? hydrogenReceivedContents = null;

        var result = await OpenAiClient.ExecuteGeminiChatWithFallbackAsync(
            initReq,
            "gemini-4-neon",
            ["gemini-4-hydrogen"],
            [tool],
            sendTurnForModelAsync: (model, req, _, _, _) =>
            {
                var contents = (JArray)req["contents"]!;
                callSequence.Add((model, contents.Count));

                // Round 0 on neon: emit functionCall
                if (model == "gemini-4-neon" && contents.Count == 1)
                {
                    var fcPart = new JObject
                    {
                        ["functionCall"] = new JObject
                        {
                            ["id"] = "call_1",
                            ["name"] = "lookup_rating",
                            ["args"] = new JObject { ["name"] = "小明" }
                        }
                    };
                    var modelContent = new JObject { ["role"] = "model", ["parts"] = new JArray { fcPart } };
                    return Task.FromResult(new GeminiSseTurnResult(
                        "",
                        [new GeminiFunctionCall("call_1", "lookup_rating", new JObject { ["name"] = "小明" })],
                        modelContent,
                        JObject.Parse("""{"promptTokenCount":50,"candidatesTokenCount":15,"totalTokenCount":65}"""),
                        "STOP"));
                }

                // Round 1 on neon: simulate 503 outage -> must switch to hydrogen with tool result preserved!
                if (model == "gemini-4-neon" && contents.Count == 3)
                {
                    throw new HttpRequestException("Service Unavailable", null, HttpStatusCode.ServiceUnavailable);
                }

                // Round 1 on hydrogen: verify all 3 contents entries exist (user -> model fc -> user functionResponse)
                hydrogenReceivedContents = (JArray)contents.DeepClone();
                return Task.FromResult(new GeminiSseTurnResult(
                    "小明的 Rating 是 15680。",
                    [],
                    null,
                    JObject.Parse("""{"promptTokenCount":90,"candidatesTokenCount":12,"totalTokenCount":102}"""),
                    "STOP"));
            },
            circuitBreaker: breaker);

        Assert.That(toolExecCount, Is.EqualTo(1), "工具只应执行一次，切换降级模型不得丢弃或重跑工具");
        Assert.That(callSequence, Is.EqualTo(new[]
        {
            ("gemini-4-neon", 1),
            ("gemini-4-neon", 3),
            ("gemini-4-hydrogen", 3)
        }));
        Assert.That(hydrogenReceivedContents, Is.Not.Null);
        Assert.That(hydrogenReceivedContents!.Count, Is.EqualTo(3));
        Assert.That(hydrogenReceivedContents[0]["role"]?.Value<string>(), Is.EqualTo("user"));
        Assert.That(hydrogenReceivedContents[1]["role"]?.Value<string>(), Is.EqualTo("model"));
        Assert.That(hydrogenReceivedContents[2]["parts"]?[0]?["functionResponse"]?["response"]?["result"]?["rating"]?.Value<int>(), Is.EqualTo(15680));
        Assert.That(result.Output, Is.EqualTo("小明的 Rating 是 15680。"));
        Assert.That(result.ToolRounds, Is.EqualTo(1));
        Assert.That(result.UsedFallback, Is.True);
        Assert.That(result.FallbackModel, Is.EqualTo("gemini-4-hydrogen"));
        Assert.That(result.Usage.TotalTokens, Is.EqualTo(167));
    }

    // ─── 4. Circuit Breaker: 2 Failures in 2 Min -> 3 Min Half-Open ───

    [Test]
    public async Task CircuitBreaker_Should_Open_After_2_Failures_In_2_Minutes_And_Allow_Single_HalfOpen_Probe_After_3_Minutes()
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 17, 9, 0, 0, TimeSpan.Zero));
        var breaker = new GeminiModelCircuitBreaker(clock);
        var initReq = OpenAiClient.BuildGeminiRequest("sys", "ping", ThinkingMode.Low, enableWebSearch: false);

        // Failure #1 at t = 00:00 -> still Closed
        await OpenAiClient.ExecuteGeminiChatWithFallbackAsync(
            initReq, "gemini-4-neon", ["gemini-4-hydrogen"], null,
            (model, _, _, _, _) => model == "gemini-4-neon"
                ? throw new TimeoutException("15s timeout #1")
                : Task.FromResult(new GeminiSseTurnResult("h1", [], null, null, "STOP")),
            breaker);
        Assert.That(breaker.GetState("gemini-4-neon"), Is.EqualTo(CircuitBreakerState.Closed));

        // Failure #2 at t = 01:30 (within 2 minutes) -> trips to Open for 3 minutes (until 04:30)
        clock.NowUtc = clock.NowUtc.AddSeconds(90);
        await OpenAiClient.ExecuteGeminiChatWithFallbackAsync(
            initReq, "gemini-4-neon", ["gemini-4-hydrogen"], null,
            (model, _, _, _, _) => model == "gemini-4-neon"
                ? throw new HttpRequestException("500", null, HttpStatusCode.InternalServerError)
                : Task.FromResult(new GeminiSseTurnResult("h2", [], null, null, "STOP")),
            breaker);
        Assert.That(breaker.GetState("gemini-4-neon"), Is.EqualTo(CircuitBreakerState.Open));

        // At t = 03:00 (inside 3-min open window) -> MUST skip neon directly and hit hydrogen!
        clock.NowUtc = clock.NowUtc.AddSeconds(90);
        var duringOpenModels = new List<string>();
        var duringOpenResult = await OpenAiClient.ExecuteGeminiChatWithFallbackAsync(
            initReq, "gemini-4-neon", ["gemini-4-hydrogen"], null,
            (model, _, _, _, _) =>
            {
                duringOpenModels.Add(model);
                return Task.FromResult(new GeminiSseTurnResult("h-direct", [], null, null, "STOP"));
            },
            breaker);
        Assert.That(duringOpenModels, Is.EqualTo(new[] { "gemini-4-hydrogen" }));
        Assert.That(duringOpenResult.UsedFallback, Is.True);
        Assert.That(duringOpenResult.FallbackModel, Is.EqualTo("gemini-4-hydrogen"));

        // At t = 04:31 (past 3-min cooldown) -> Half-Open: allows ONLY 1 concurrent probe to neon!
        clock.NowUtc = clock.NowUtc.AddSeconds(91);
        Assert.That(breaker.GetState("gemini-4-neon"), Is.EqualTo(CircuitBreakerState.HalfOpen));

        var probeStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseProbe = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var concurrentModels = new List<string>();

        var probeTask = OpenAiClient.ExecuteGeminiChatWithFallbackAsync(
            initReq, "gemini-4-neon", ["gemini-4-hydrogen"], null,
            async (model, _, _, _, _) =>
            {
                if (model == "gemini-4-neon")
                {
                    probeStarted.TrySetResult();
                    await releaseProbe.Task;
                    throw new HttpRequestException("503 during probe", null, HttpStatusCode.ServiceUnavailable);
                }

                return new GeminiSseTurnResult("h-after-probe-fail", [], null, null, "STOP");
            },
            breaker);

        await probeStarted.Task;

        // While probe #1 is in-flight, request #2 MUST NOT also probe neon; it routes straight to hydrogen
        var concurrentResult = await OpenAiClient.ExecuteGeminiChatWithFallbackAsync(
            initReq, "gemini-4-neon", ["gemini-4-hydrogen"], null,
            (model, _, _, _, _) =>
            {
                concurrentModels.Add(model);
                return Task.FromResult(new GeminiSseTurnResult("h-concurrent", [], null, null, "STOP"));
            },
            breaker);
        Assert.That(concurrentModels, Is.EqualTo(new[] { "gemini-4-hydrogen" }));
        Assert.That(concurrentResult.UsedFallback, Is.True);

        // Probe #1 fails -> re-opens circuit for another 3 minutes & gracefully returns fallback result
        releaseProbe.SetResult();
        var probeFailResult = await probeTask;
        Assert.That(probeFailResult.Output, Is.EqualTo("h-after-probe-fail"));
        Assert.That(breaker.GetState("gemini-4-neon"), Is.EqualTo(CircuitBreakerState.Open));

        // After another 3 minutes -> probe #2 succeeds -> circuit closes!
        clock.NowUtc = clock.NowUtc.AddMinutes(3).AddSeconds(1);
        var recoveryResult = await OpenAiClient.ExecuteGeminiChatWithFallbackAsync(
            initReq, "gemini-4-neon", ["gemini-4-hydrogen"], null,
            (model, _, _, _, _) => Task.FromResult(new GeminiSseTurnResult($"ok-from-{model}", [], null, null, "STOP")),
            breaker);
        Assert.That(recoveryResult.Output, Is.EqualTo("ok-from-gemini-4-neon"));
        Assert.That(recoveryResult.UsedFallback, Is.False);
        Assert.That(breaker.GetState("gemini-4-neon"), Is.EqualTo(CircuitBreakerState.Closed));
    }

    [Test]
    public void CircuitBreaker_Should_Not_Trip_When_Failures_Exceed_2_Minute_Window()
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 17, 10, 0, 0, TimeSpan.Zero));
        var breaker = new GeminiModelCircuitBreaker(clock);

        breaker.RecordFailure("gemini-4-neon");
        clock.NowUtc = clock.NowUtc.AddMinutes(2).AddSeconds(5);
        breaker.RecordFailure("gemini-4-neon");

        Assert.That(breaker.GetState("gemini-4-neon"), Is.EqualTo(CircuitBreakerState.Closed));
    }

    // ─── 5. SSE Malformed Chunk Tolerance & Chunk Idle Timeout ───

    [Test]
    public async Task ReadGeminiSseTurnAsync_Should_Skip_Malformed_And_NonJson_Chunks_Without_Crashing()
    {
        var sse = """
        data: {"candidates":[{"content":{"parts":[{"text":"第一段，"}]}}]}

        data: {"candidates":[{"content":{"parts":[{"text":"残缺的JSON
        data: not-json-at-all
        data: 12345
        data: [1, 2, 3]
        data: [DONE]

        data: {"candidates":[{"content":{"parts":[{"text":"第二段。"}]},"finishReason":"STOP"}],"usageMetadata":{"promptTokenCount":10,"candidatesTokenCount":6,"totalTokenCount":16}}

        """;

        await using var stream = new MemoryStream(Encoding.UTF8.GetBytes(sse));
        var turn = await OpenAiClient.ReadGeminiSseTurnAsync(stream);

        Assert.That(turn.OutputText, Is.EqualTo("第一段，第二段。"));
        Assert.That(turn.UsageMetadata?["totalTokenCount"]?.Value<int>(), Is.EqualTo(16));
        Assert.That(turn.StopReason, Is.EqualTo("STOP"));
    }

    [Test]
    public void ReadGeminiSseTurnAsync_Should_Throw_TimeoutException_On_InterChunk_Idle_Stall()
    {
        var firstChunk = Encoding.UTF8.GetBytes("data: {\"candidates\":[{\"content\":{\"parts\":[{\"text\":\"hello\"}]}}]}\n\n");
        using var stallingStream = new StallingSseStream(firstChunk, stallDuration: TimeSpan.FromSeconds(5));

        var ex = Assert.ThrowsAsync<TimeoutException>(() =>
            OpenAiClient.ReadGeminiSseTurnAsync(
                stallingStream,
                cancellationToken: CancellationToken.None,
                chunkIdleTimeout: TimeSpan.FromMilliseconds(120)));

        Assert.That(ex!.Message, Does.Contain("idle timed out"));
    }

    // ─── 6. MarisaChat: InFlightUsers, HistoryTurns=8, No Stranger Image Leak, SystemPrompt, Ack Emoji ───

    [Test]
    public async Task MarisaChat_ExecuteWithInFlightGuardAsync_Should_Block_SameUser_Concurrency_And_Allow_Different_Users()
    {
        var queue = new MessageQueueProvider();
        var sender = new MessageSenderProvider(queue);

        Message MakeUserMsg(long uid, long msgId) => new(new MessageChain(new MessageDataId(msgId, 0), new MessageDataText("hi")), sender)
        {
            Type = MessageType.GroupMessage,
            GroupInfo = new GroupInfo(10001, "g", null),
            Sender = new SenderInfo(uid, $"user-{uid}")
        };

        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var workCount = 0;

        var firstTask = MarisaChat.ExecuteWithInFlightGuardAsync(MakeUserMsg(55501, 1), async () =>
        {
            Interlocked.Increment(ref workCount);
            entered.TrySetResult();
            await release.Task;
            return MarisaPluginTaskState.CompletedTask;
        });

        await entered.Task;

        // Same user concurrent request -> rejected immediately with BusyReplyMessage, work NOT invoked!
        var duplicateState = await MarisaChat.ExecuteWithInFlightGuardAsync(MakeUserMsg(55501, 2), () =>
        {
            Interlocked.Increment(ref workCount);
            return Task.FromResult(MarisaPluginTaskState.CompletedTask);
        });
        Assert.That(duplicateState, Is.EqualTo(MarisaPluginTaskState.CompletedTask));
        Assert.That(workCount, Is.EqualTo(1));
        Assert.That(queue.SendQueue.Reader.TryRead(out var busyReply), Is.True);
        Assert.That(((MessageDataText)busyReply!.MessageChain.Messages.Single()).Text.ToString(), Is.EqualTo(MarisaChat.BusyReplyMessage));

        // Different user proceeds concurrently!
        var otherUserRan = false;
        await MarisaChat.ExecuteWithInFlightGuardAsync(MakeUserMsg(55502, 3), () =>
        {
            otherUserRan = true;
            return Task.FromResult(MarisaPluginTaskState.CompletedTask);
        });
        Assert.That(otherUserRan, Is.True);

        // After first request finishes, same user can run again
        release.SetResult();
        await firstTask;

        var ranAfterRelease = false;
        await MarisaChat.ExecuteWithInFlightGuardAsync(MakeUserMsg(55501, 4), () =>
        {
            ranAfterRelease = true;
            return Task.FromResult(MarisaPluginTaskState.CompletedTask);
        });
        Assert.That(ranAfterRelease, Is.True);
    }

    [Test]
    public void MarisaChatSessionStore_Default_MaxHistoryTurns_Should_Be_8()
    {
        var store = new MarisaChatSessionStore();
        long? parent = null;
        for (var i = 1; i <= 12; i++)
        {
            store.Record(botMessageId: i, parentBotMessageId: parent, location: 100, userPrompt: $"Q{i}", assistantReply: $"A{i}");
            parent = i;
        }

        var turns = store.BuildHistory(parentBotMessageId: 12, location: 100, currentPrompt: "Q13");
        // 8 historical turns (16 user/assistant messages) + 1 current turn = 17 messages
        Assert.That(turns.Count, Is.EqualTo(17));
        Assert.That(turns[0].Content, Is.EqualTo("Q5"));
        Assert.That(turns[^1].Content, Is.EqualTo("Q13"));
    }

    [Test]
    public async Task MarisaChat_BuildReplyTools_Should_Never_Leak_Stranger_RecentImages_To_GenerateImage()
    {
        var provider = new ServiceCollection().BuildServiceProvider();
        var drawCapture = new MarisaDrawToolCapture();
        var guideCapture = new MaiMaiChartGuideCapture();
        var strangerImg = new ChatImage("image/jpeg", "STRANGER_PHOTO");
        var explicitImg = new ChatImage("image/jpeg", "MY_PHOTO");

        IReadOnlyList<ChatImage>? seenRefsWithoutExplicit = null;
        var toolsNoExplicit = MarisaChat.BuildReplyTools(
            provider,
            userId: 77701,
            explicitImages: [],
            recentImages: [strangerImg],
            drawCapture: drawCapture,
            guideCapture: guideCapture,
            endpointOverride: "https://generativelanguage.googleapis.com/v1beta",
            drawQuotaStore: new MarisaDrawQuotaStore(),
            drawImageGenerator: (_, _, refs, _, _, _) =>
            {
                seenRefsWithoutExplicit = refs;
                return Task.FromResult(new GeminiImageResult("OUT_1", "image/jpeg", null, "STOP", new GeminiUsageTotals(10, 10, 20, 0, true)));
            });

        var drawTool1 = toolsNoExplicit.Single(t => t.Name == "generate_image");
        await drawTool1.Handler(new JObject { ["prompt"] = "画一只黑猫", ["use_reference_images"] = true }, CancellationToken.None);
        Assert.That(seenRefsWithoutExplicit, Is.Null, "不得把群里陌生人近期图静默塞给 generate_image");

        // Explicit image attached/quoted by the user IS still passed
        IReadOnlyList<ChatImage>? seenRefsWithExplicit = null;
        var toolsWithExplicit = MarisaChat.BuildReplyTools(
            provider,
            userId: 77702,
            explicitImages: [explicitImg],
            recentImages: [strangerImg],
            drawCapture: new MarisaDrawToolCapture(),
            guideCapture: guideCapture,
            endpointOverride: "https://generativelanguage.googleapis.com/v1beta",
            drawQuotaStore: new MarisaDrawQuotaStore(),
            drawImageGenerator: (_, _, refs, _, _, _) =>
            {
                seenRefsWithExplicit = refs;
                return Task.FromResult(new GeminiImageResult("OUT_2", "image/jpeg", null, "STOP", new GeminiUsageTotals(10, 10, 20, 0, true)));
            });

        var drawTool2 = toolsWithExplicit.Single(t => t.Name == "generate_image");
        await drawTool2.Handler(new JObject { ["prompt"] = "把背景换夜景", ["use_reference_images"] = true }, CancellationToken.None);
        Assert.That(seenRefsWithExplicit?.Count, Is.EqualTo(1));
        Assert.That(seenRefsWithExplicit![0].Base64Data, Is.EqualTo("MY_PHOTO"));
    }

    [Test]
    public void MarisaChat_SystemPrompt_Should_Separate_ObjectiveFacts_And_SubjectiveBanter_While_Keeping_CoreRules()
    {
        var prompt = MarisaChat.SystemPrompt;
        Assert.That(prompt, Does.Contain("客观事实"));
        Assert.That(prompt, Does.Contain("认错"));
        Assert.That(prompt, Does.Contain("踩一捧一"));
        Assert.That(prompt, Does.Contain("DX 2027"));
        Assert.That(prompt, Does.Contain("丸牌"));
        Assert.That(prompt, Does.Contain("廻牌"));
        Assert.That(prompt, Does.Contain("镜牌"));
        Assert.That(prompt, Does.Contain("彩牌"));
        Assert.That(prompt, Does.Contain("apBonusEnabled"));
        Assert.That(prompt, Does.Contain("M63"));
        Assert.That(prompt, Does.Contain("戒掉四件套复读"));
        Assert.That(prompt, Does.Contain("严禁当“数据库报数器”"));
        Assert.That(prompt, Does.Contain("机械报数列表"));
        Assert.That(prompt, Does.Not.Contain("include_stats").And.Not.Contain("query_maimai_difficulty_rank"));
        Assert.That(prompt, Does.Contain("include_break_detail=true"));
        Assert.That(prompt, Does.Contain("严禁串台"));
        Assert.That(prompt, Does.Contain("chartProfile"));
        Assert.That(prompt, Does.Contain("danCourses"));
        Assert.That(prompt, Does.Contain("google_search"));
        Assert.That(prompt, Does.Contain("绝不用单特征极值排行（find_maimai_patterns）硬凑“类似曲”"));
        Assert.That(prompt, Does.Contain("compare_maimai_players"));
        Assert.That(prompt, Does.Not.Contain("trueBreak"));
        Assert.That(prompt, Does.Not.Contain("exBreak"));
        Assert.That(prompt, Does.Not.Contain("breakSlide"));
        Assert.That(prompt, Does.Not.Contain("真绝赞50"));
        Assert.That(prompt, Does.Contain("render_maimai_chart_guide"));
        Assert.That(prompt, Does.Contain("严禁误调 generate_image"));
        Assert.That(prompt, Does.Contain("该话题不便讨论"));
    }

    [Test]
    public async Task MarisaChat_ExecuteWithAckReactionAsync_Should_React_Heart_And_Unset_On_Failure()
    {
        var queue = new MessageQueueProvider();
        var sender = new MessageSenderProvider(queue);
        var sp = new ServiceCollection().BuildServiceProvider();
        var driver = new RecordingEmojiBotDriver(sp, sender, queue);

        var groupMsg = new Message(new MessageChain(new MessageDataId(9001, 0), new MessageDataText("hello")), sender)
        {
            Type = MessageType.GroupMessage,
            GroupInfo = new GroupInfo(123456, "g", null),
            Sender = new SenderInfo(10001, "tester")
        };

        // Success path: sets ❤️ and keeps it
        await MarisaChat.ExecuteWithAckReactionAsync(groupMsg, () => Task.FromResult(MarisaPluginTaskState.CompletedTask));
        Assert.That(driver.EmojiCalls, Is.EqualTo(new[] { (9001L, Message.DefaultAckEmojiId, true) }));

        // Failure path: sets ❤️ then unsets ❤️ (set: false)
        driver.EmojiCalls.Clear();
        Assert.ThrowsAsync<InvalidOperationException>(() =>
            MarisaChat.ExecuteWithAckReactionAsync(groupMsg, () => throw new InvalidOperationException("boom")));
        Assert.That(driver.EmojiCalls, Is.EqualTo(new[]
        {
            (9001L, Message.DefaultAckEmojiId, true),
            (9001L, Message.DefaultAckEmojiId, false)
        }));
    }

    // ─── 7. MaiMaiPlayerScoreCache: SingleFlight & Invalidate(long qq) ───

    [Test]
    public async Task MaiMaiPlayerScoreCache_Should_Deduplicate_Concurrent_Fetches_Via_SingleFlight_And_Invalidate_By_Qq()
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 17, 11, 0, 0, TimeSpan.Zero));
        var cache = new MaiMaiPlayerScoreCache(timeProvider: clock, scoreCacheTtl: TimeSpan.FromMinutes(3));

        var fetchCount = 0;
        var fetchGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        async Task<MaiMaiPlayerScoreDataset> SlowFetch(CancellationToken ct)
        {
            var seq = Interlocked.Increment(ref fetchCount);
            await fetchGate.Task;
            return new MaiMaiPlayerScoreDataset(
                Nickname: $"Player-{seq}",
                Source: "DivingFish",
                Scope: "full",
                TargetQq: 88888,
                TargetUsername: null,
                Scores: new Dictionary<(long, int), SongScore>(),
                PublicOldScores: null,
                PublicNewScores: null,
                PrivacyNote: null,
                FetchedAt: clock.NowUtc);
        }

        // Launch 5 concurrent callers for the same key
        var tasks = Enumerable.Range(0, 5)
            .Select(_ => cache.GetOrFetchPlayerScoresAsync("qq:88888", SlowFetch))
            .ToArray();

        fetchGate.SetResult();
        var results = await Task.WhenAll(tasks);

        Assert.That(fetchCount, Is.EqualTo(1), "SingleFlight 必须把同 key 并发请求合并为 1 次拉取");
        Assert.That(results.All(r => ReferenceEquals(r, results[0])), Is.True);

        // Also cache under a username key that resolves to TargetQq == 88888
        await cache.GetOrFetchPlayerScoresAsync("user:alice_df", _ => Task.FromResult(new MaiMaiPlayerScoreDataset(
            "Alice", "DivingFish", "full", TargetQq: 88888, TargetUsername: "alice_df",
            new Dictionary<(long, int), SongScore>(), null, null, null, clock.NowUtc)));

        Assert.That(cache.TryGetCachedPlayerScores("qq:88888", out _), Is.True);
        Assert.That(cache.TryGetCachedPlayerScores("user:alice_df", out _), Is.True);

        // Invalidate(long qq) must clear both qq:88888 and any entry bound to TargetQq == 88888
        cache.Invalidate(88888);
        Assert.That(cache.TryGetCachedPlayerScores("qq:88888", out _), Is.False);
        Assert.That(cache.TryGetCachedPlayerScores("user:alice_df", out _), Is.False);

        // In-flight fetch invalidated mid-flight must NOT repopulate cache with stale data
        var midFlightEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var midFlightRelease = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var inFlightTask = cache.GetOrFetchPlayerScoresAsync("qq:88888", async _ =>
        {
            midFlightEntered.TrySetResult();
            await midFlightRelease.Task;
            return new MaiMaiPlayerScoreDataset(
                "Stale", "DivingFish", "full", 88888, null,
                new Dictionary<(long, int), SongScore>(), null, null, null, clock.NowUtc);
        });

        await midFlightEntered.Task;
        cache.Invalidate(88888);
        midFlightRelease.SetResult();
        await inFlightTask;

        Assert.That(cache.TryGetCachedPlayerScores("qq:88888", out _), Is.False, "失效前发出的飞行中请求不得回填脏缓存");
    }

    // ─── 8. Realm v9 -> v10 Zero-Loss Migration, 30-Day Pruning & ShouldCompactOnLaunch ───

    [Test]
    public void Realm_Migration_From_V9_To_V10_Should_Preserve_All_Bindings_And_Slim_And_Prune_UsageRecords()
    {
        var dbPath = Path.Combine(_tempDir, "test-bot-migration.db");
        var nowUtc = new DateTimeOffset(2026, 12, 17, 12, 0, 0, TimeSpan.Zero);
        var longSystemPrompt = "SystemPrompt-" + new string('S', 2000);
        var longUserPrompt = new string('U', 450);
        var longOutput = new string('O', 500);

        // Step 1: Build an authentic SchemaVersion = 9 Realm file containing legacy OpenAiUsageRecord + all bind/OAuth tables
        var v9UsageSchema = new ObjectSchema.Builder(nameof(OpenAiUsageRecord), ObjectSchema.ObjectType.RealmObject)
        {
            Property.Primitive(nameof(OpenAiUsageRecord.Id), RealmValueType.Int, isPrimaryKey: true),
            Property.Primitive(nameof(OpenAiUsageRecord.UserId), RealmValueType.Int, indexType: IndexType.General),
            Property.Primitive(nameof(OpenAiUsageRecord.Model), RealmValueType.String, isNullable: true),
            Property.Primitive("SystemPrompt", RealmValueType.String, isNullable: true),
            Property.Primitive(nameof(OpenAiUsageRecord.UserPrompt), RealmValueType.String, isNullable: true),
            Property.Primitive(nameof(OpenAiUsageRecord.Output), RealmValueType.String, isNullable: true),
            Property.Primitive(nameof(OpenAiUsageRecord.PromptTokens), RealmValueType.Int),
            Property.Primitive(nameof(OpenAiUsageRecord.CompletionTokens), RealmValueType.Int),
            Property.Primitive(nameof(OpenAiUsageRecord.TotalTokens), RealmValueType.Int),
            Property.Primitive(nameof(OpenAiUsageRecord.ReasoningTokens), RealmValueType.Int, isNullable: true),
            Property.Primitive(nameof(OpenAiUsageRecord.Timestamp), RealmValueType.Date)
        }.Build();

        var v9MaiMaiBindSchema = new ObjectSchema.Builder(nameof(MaiMaiDxBind), ObjectSchema.ObjectType.RealmObject)
        {
            Property.Primitive(nameof(MaiMaiDxBind.Id), RealmValueType.Int, isPrimaryKey: true),
            Property.Primitive(nameof(MaiMaiDxBind.UId), RealmValueType.Int, indexType: IndexType.General),
            Property.Primitive(nameof(MaiMaiDxBind.AimeId), RealmValueType.Int),
            Property.Primitive(nameof(MaiMaiDxBind.ServerName), RealmValueType.String, isNullable: true),
            Property.Primitive(nameof(MaiMaiDxBind.FriendCode), RealmValueType.String, isNullable: true)
        }.Build();

        var v9ChunithmBindSchema = new ObjectSchema.Builder(nameof(ChunithmBind), ObjectSchema.ObjectType.RealmObject)
        {
            Property.Primitive(nameof(ChunithmBind.Id), RealmValueType.Int, isPrimaryKey: true),
            Property.Primitive(nameof(ChunithmBind.UId), RealmValueType.Int, indexType: IndexType.General),
            Property.Primitive(nameof(ChunithmBind.AccessCode), RealmValueType.String, isNullable: true),
            Property.Primitive(nameof(ChunithmBind.ServerName), RealmValueType.String, isNullable: true)
        }.Build();

        var v9DivingFishSchema = new ObjectSchema.Builder(nameof(DivingFishAuthToken), ObjectSchema.ObjectType.RealmObject)
        {
            Property.Primitive(nameof(DivingFishAuthToken.Id), RealmValueType.Int, isPrimaryKey: true),
            Property.Primitive(nameof(DivingFishAuthToken.Qq), RealmValueType.Int, indexType: IndexType.General),
            Property.Primitive(nameof(DivingFishAuthToken.Game), RealmValueType.String, isNullable: true),
            Property.Primitive(nameof(DivingFishAuthToken.Sub), RealmValueType.String, isNullable: true),
            Property.Primitive(nameof(DivingFishAuthToken.Scope), RealmValueType.String, isNullable: true),
            Property.Primitive(nameof(DivingFishAuthToken.AccessToken), RealmValueType.String, isNullable: true),
            Property.Primitive(nameof(DivingFishAuthToken.ExpiresAt), RealmValueType.Date),
            Property.Primitive(nameof(DivingFishAuthToken.UpdatedAt), RealmValueType.Date)
        }.Build();

        var v9LxnsSchema = new ObjectSchema.Builder(nameof(LxnsAuthToken), ObjectSchema.ObjectType.RealmObject)
        {
            Property.Primitive(nameof(LxnsAuthToken.Id), RealmValueType.Int, isPrimaryKey: true),
            Property.Primitive(nameof(LxnsAuthToken.Qq), RealmValueType.Int, indexType: IndexType.General),
            Property.Primitive(nameof(LxnsAuthToken.AccessToken), RealmValueType.String, isNullable: true),
            Property.Primitive(nameof(LxnsAuthToken.RefreshToken), RealmValueType.String, isNullable: true),
            Property.Primitive(nameof(LxnsAuthToken.ExpiresAt), RealmValueType.Date),
            Property.Primitive(nameof(LxnsAuthToken.UpdatedAt), RealmValueType.Date)
        }.Build();

        var v9Schema = new RealmSchema.Builder
        {
            v9UsageSchema,
            v9MaiMaiBindSchema,
            v9ChunithmBindSchema,
            v9DivingFishSchema,
            v9LxnsSchema
        }.Build();

        var v9Config = new RealmConfiguration(dbPath)
        {
            SchemaVersion = 9,
            Schema = v9Schema
        };

        using (var v9Realm = Realm.GetInstance(v9Config))
        {
            v9Realm.Write(() =>
            {
                var mai = v9Realm.DynamicApi.CreateObject(nameof(MaiMaiDxBind), 1L);
                mai.DynamicApi.Set(nameof(MaiMaiDxBind.UId), 100001L);
                mai.DynamicApi.Set(nameof(MaiMaiDxBind.AimeId), 4242);
                mai.DynamicApi.Set(nameof(MaiMaiDxBind.ServerName), "DivingFish");
                mai.DynamicApi.Set(nameof(MaiMaiDxBind.FriendCode), "1234567890");

                var chu = v9Realm.DynamicApi.CreateObject(nameof(ChunithmBind), 1L);
                chu.DynamicApi.Set(nameof(ChunithmBind.UId), 100002L);
                chu.DynamicApi.Set(nameof(ChunithmBind.ServerName), "Lxns");
                chu.DynamicApi.Set(nameof(ChunithmBind.AccessCode), "AC-TEST");

                var df = v9Realm.DynamicApi.CreateObject(nameof(DivingFishAuthToken), 1L);
                df.DynamicApi.Set(nameof(DivingFishAuthToken.Qq), 100001L);
                df.DynamicApi.Set(nameof(DivingFishAuthToken.Game), "maimai");
                df.DynamicApi.Set(nameof(DivingFishAuthToken.Sub), "sub-1");
                df.DynamicApi.Set(nameof(DivingFishAuthToken.Scope), "records");
                df.DynamicApi.Set(nameof(DivingFishAuthToken.AccessToken), "df-token-test");
                df.DynamicApi.Set(nameof(DivingFishAuthToken.ExpiresAt), nowUtc.AddDays(7));
                df.DynamicApi.Set(nameof(DivingFishAuthToken.UpdatedAt), nowUtc);

                var lxns = v9Realm.DynamicApi.CreateObject(nameof(LxnsAuthToken), 1L);
                lxns.DynamicApi.Set(nameof(LxnsAuthToken.Qq), 100002L);
                lxns.DynamicApi.Set(nameof(LxnsAuthToken.AccessToken), "lxns-access-test");
                lxns.DynamicApi.Set(nameof(LxnsAuthToken.RefreshToken), "lxns-refresh-test");
                lxns.DynamicApi.Set(nameof(LxnsAuthToken.ExpiresAt), nowUtc.AddDays(7));
                lxns.DynamicApi.Set(nameof(LxnsAuthToken.UpdatedAt), nowUtc);

                var recentUsage = v9Realm.DynamicApi.CreateObject(nameof(OpenAiUsageRecord), 1L);
                recentUsage.DynamicApi.Set(nameof(OpenAiUsageRecord.UserId), 100001L);
                recentUsage.DynamicApi.Set(nameof(OpenAiUsageRecord.Model), "gemini-4-neon");
                recentUsage.DynamicApi.Set("SystemPrompt", longSystemPrompt);
                recentUsage.DynamicApi.Set(nameof(OpenAiUsageRecord.UserPrompt), longUserPrompt);
                recentUsage.DynamicApi.Set(nameof(OpenAiUsageRecord.Output), longOutput);
                recentUsage.DynamicApi.Set(nameof(OpenAiUsageRecord.PromptTokens), 100);
                recentUsage.DynamicApi.Set(nameof(OpenAiUsageRecord.CompletionTokens), 50);
                recentUsage.DynamicApi.Set(nameof(OpenAiUsageRecord.TotalTokens), 150);
                recentUsage.DynamicApi.Set(nameof(OpenAiUsageRecord.Timestamp), nowUtc.AddDays(-5));

                var oldUsage = v9Realm.DynamicApi.CreateObject(nameof(OpenAiUsageRecord), 2L);
                oldUsage.DynamicApi.Set(nameof(OpenAiUsageRecord.UserId), 100002L);
                oldUsage.DynamicApi.Set(nameof(OpenAiUsageRecord.Model), "gemini-4-neon");
                oldUsage.DynamicApi.Set("SystemPrompt", "expired-prompt");
                oldUsage.DynamicApi.Set(nameof(OpenAiUsageRecord.UserPrompt), "old prompt");
                oldUsage.DynamicApi.Set(nameof(OpenAiUsageRecord.Output), "old output");
                oldUsage.DynamicApi.Set(nameof(OpenAiUsageRecord.PromptTokens), 10);
                oldUsage.DynamicApi.Set(nameof(OpenAiUsageRecord.CompletionTokens), 5);
                oldUsage.DynamicApi.Set(nameof(OpenAiUsageRecord.TotalTokens), 15);
                oldUsage.DynamicApi.Set(nameof(OpenAiUsageRecord.Timestamp), nowUtc.AddDays(-35));
            });
        }

        // Step 2: Open via BotDbContext.OpenRealm(dbPath) (SchemaVersion = 10 + MigrationCallback)
        using (var v10Realm = BotDbContext.OpenRealm(dbPath))
        {
            // All user bindings & OAuth tokens MUST be preserved with zero data loss!
            var maiBind = v10Realm.All<MaiMaiDxBind>().Single();
            Assert.That(maiBind.UId, Is.EqualTo(100001));
            Assert.That(maiBind.AimeId, Is.EqualTo(4242));
            Assert.That(maiBind.ServerName, Is.EqualTo("DivingFish"));
            Assert.That(maiBind.FriendCode, Is.EqualTo("1234567890"));

            var chuBind = v10Realm.All<ChunithmBind>().Single();
            Assert.That(chuBind.UId, Is.EqualTo(100002));
            Assert.That(chuBind.ServerName, Is.EqualTo("Lxns"));
            Assert.That(chuBind.AccessCode, Is.EqualTo("AC-TEST"));

            var dfToken = v10Realm.All<DivingFishAuthToken>().Single();
            Assert.That(dfToken.Qq, Is.EqualTo(100001));
            Assert.That(dfToken.AccessToken, Is.EqualTo("df-token-test"));

            var lxnsToken = v10Realm.All<LxnsAuthToken>().Single();
            Assert.That(lxnsToken.Qq, Is.EqualTo(100002));
            Assert.That(lxnsToken.RefreshToken, Is.EqualTo("lxns-refresh-test"));

            // Migrated OpenAiUsageRecord slimmed cleanly
            var rec1 = v10Realm.Find<OpenAiUsageRecord>(1L)!;
            Assert.That(rec1.PromptHash, Is.EqualTo(OpenAiUsageRecord.ComputePromptHash(longSystemPrompt)));
            Assert.That(rec1.PromptHash.Length, Is.EqualTo(8));
            Assert.That(rec1.UserPrompt.Length, Is.EqualTo(OpenAiUsageRecord.MaxPreviewChars));
            Assert.That(rec1.Output.Length, Is.EqualTo(OpenAiUsageRecord.MaxPreviewChars));
            Assert.That(rec1.DurationMs, Is.EqualTo(0));
            Assert.That(rec1.UsedFallback, Is.False);
            Assert.That(rec1.FallbackModel, Is.EqualTo(string.Empty));

            // New telemetry record with fallback fields persists cleanly
            v10Realm.Write(() =>
            {
                v10Realm.AddWithAutoId(new OpenAiUsageRecord
                {
                    UserId = 100003,
                    Model = "gemini-4-neon",
                    PromptHash = OpenAiUsageRecord.ComputePromptHash("sys"),
                    UserPrompt = OpenAiUsageRecord.TruncatePreview("hello"),
                    Output = OpenAiUsageRecord.TruncatePreview("world"),
                    PromptTokens = 20,
                    CompletionTokens = 10,
                    TotalTokens = 30,
                    DurationMs = 1850,
                    UsedFallback = true,
                    FallbackModel = "gemini-4-hydrogen",
                    Timestamp = nowUtc
                });
            });

            var rec3 = v10Realm.Find<OpenAiUsageRecord>(3L)!;
            Assert.That(rec3.DurationMs, Is.EqualTo(1850));
            Assert.That(rec3.UsedFallback, Is.True);
            Assert.That(rec3.FallbackModel, Is.EqualTo("gemini-4-hydrogen"));

            // Step 3: 30-day automatic pruning removes only the 35-day-old record
            var pruned = BotDbContext.PruneExpiredOpenAiUsageRecords(v10Realm, nowUtc);
            Assert.That(pruned, Is.EqualTo(1));
            Assert.That(v10Realm.Find<OpenAiUsageRecord>(2L), Is.Null);
            Assert.That(v10Realm.Find<OpenAiUsageRecord>(1L), Is.Not.Null);
            Assert.That(v10Realm.Find<OpenAiUsageRecord>(3L), Is.Not.Null);
        }

        // Step 4: ShouldCompactOnLaunch heuristic
        Assert.That(BotDbContext.ShouldCompactDatabase(20UL * 1024 * 1024, 4UL * 1024 * 1024), Is.True);
        Assert.That(BotDbContext.ShouldCompactDatabase(20UL * 1024 * 1024, 15UL * 1024 * 1024), Is.False);
        Assert.That(BotDbContext.ShouldCompactDatabase(2UL * 1024 * 1024, 100UL * 1024), Is.False);
    }
}
