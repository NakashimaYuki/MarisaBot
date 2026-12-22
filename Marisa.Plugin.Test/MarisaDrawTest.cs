using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Marisa.BotDriver.DI;
using Marisa.BotDriver.DI.Message;
using Marisa.BotDriver.Entity.Message;
using Marisa.BotDriver.Entity.MessageData;
using Marisa.BotDriver.Entity.MessageSender;
using Marisa.Plugin.Shared.Util;
using Microsoft.Extensions.DependencyInjection;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using NUnit.Framework;

namespace Marisa.Plugin.Test;

public class MarisaDrawTest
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
        _tempDir = Path.Combine(Path.GetTempPath(), $"marisa-draw-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
        MarisaChat.Sessions.Clear();
    }

    [TearDown]
    public void TearDown()
    {
        MarisaChat.Sessions.Clear();
        if (Directory.Exists(_tempDir))
        {
            try { Directory.Delete(_tempDir, recursive: true); } catch {}
        }
    }

    [Test]
    public void BuildGeminiImageRequest_Should_Include_Modalities_ImageConfig_SystemPrompt_And_RefImages()
    {
        var refs = new List<ChatImage> { new("image/jpeg", "QUJD") };
        var req = OpenAiClient.BuildGeminiImageRequest(
            "draw safely",
            "change background to night",
            refs,
            aspectRatio: "16:9",
            imageSize: "1K");

        Assert.That(req["systemInstruction"]?["parts"]?[0]?["text"]?.Value<string>(), Is.EqualTo("draw safely"));
        Assert.That(req["generationConfig"]?["responseModalities"]?.Select(x => x.Value<string>()).ToArray(),
            Is.EqualTo(new[] { "TEXT", "IMAGE" }));
        Assert.That(req["generationConfig"]?["imageConfig"]?["imageSize"]?.Value<string>(), Is.EqualTo("1K"));
        Assert.That(req["generationConfig"]?["imageConfig"]?["aspectRatio"]?.Value<string>(), Is.EqualTo("16:9"));

        var parts = (JArray)req["contents"]![0]!["parts"]!;
        Assert.That(parts.Count, Is.EqualTo(2));
        Assert.That(parts[0]["inlineData"]?["mimeType"]?.Value<string>(), Is.EqualTo("image/jpeg"));
        Assert.That(parts[0]["inlineData"]?["data"]?.Value<string>(), Is.EqualTo("QUJD"));
        Assert.That(parts[1]["text"]?.Value<string>(), Is.EqualTo("change background to night"));
    }

    [Test]
    public void ParseGeminiImageResponse_Should_Extract_Image_Skip_Thoughts_And_Handle_Refusal()
    {
        var okJson = JObject.Parse("""
        {
          "candidates": [{
            "finishReason": "STOP",
            "content": {
              "parts": [
                { "thought": true, "text": "internal sketch plan" },
                { "inlineData": { "mimeType": "image/jpeg", "data": "AAECAw==" } },
                { "text": "画好啦" }
              ]
            }
          }],
          "usageMetadata": {
            "promptTokenCount": 20,
            "candidatesTokenCount": 1120,
            "totalTokenCount": 1800,
            "thoughtsTokenCount": 660
          }
        }
        """);

        var ok = OpenAiClient.ParseGeminiImageResponse(okJson);
        Assert.That(ok.ImageBase64, Is.EqualTo("AAECAw=="));
        Assert.That(ok.MimeType, Is.EqualTo("image/jpeg"));
        Assert.That(ok.Text, Is.EqualTo("画好啦"));
        Assert.That(ok.Usage.HasUsage, Is.True);
        Assert.That(ok.Usage.CandidatesTokens, Is.EqualTo(1120));
        Assert.That(ok.Usage.ThoughtsTokens, Is.EqualTo(660));

        var blockedJson = JObject.Parse("""
        {
          "promptFeedback": { "blockReason": "SAFETY" }
        }
        """);
        var blocked = OpenAiClient.ParseGeminiImageResponse(blockedJson);
        Assert.That(blocked.ImageBase64, Is.Null);
        Assert.That(blocked.StopReason, Is.EqualTo("SAFETY"));
    }

    [Test]
    public void TryExtractDrawBody_Should_Require_WordBoundary_And_Not_Hijack_NormalChat()
    {
        Assert.That(MarisaDraw.TryExtractDrawBody("画图 一只黑猫", out var b1), Is.True);
        Assert.That(b1, Is.EqualTo("一只黑猫"));

        Assert.That(MarisaDraw.TryExtractDrawBody("画图\n一只黑猫", out var b2), Is.True);
        Assert.That(b2, Is.EqualTo("一只黑猫"));

        Assert.That(MarisaDraw.TryExtractDrawBody("画图　一只黑猫", out var b3), Is.True);
        Assert.That(b3, Is.EqualTo("一只黑猫"));

        Assert.That(MarisaDraw.TryExtractDrawBody("画图", out var b4), Is.True);
        Assert.That(b4, Is.EqualTo(""));

        Assert.That(MarisaDraw.TryExtractDrawBody("画图软件哪个好用", out _), Is.False);
        Assert.That(MarisaDraw.TryExtractDrawBody("怎么画图", out _), Is.False);
        Assert.That(MarisaDraw.TryExtractDrawBody("白潘定数多少", out _), Is.False);
    }

    [Test]
    public void IsQuoteReply_Should_Yield_To_Explicit_Draw_Command_When_Quoting_Chat_Session()
    {
        MarisaChat.Sessions.Record(botMessageId: 5001, parentBotMessageId: null, location: 100, "讲个场景", "星空下的魔法森林");

        var queue = new MessageQueueProvider();
        var sender = new MessageSenderProvider(queue);
        var provider = new ServiceCollection().BuildServiceProvider();

        var drawQuoteMsg = new Message(new MessageChain(
            new MessageDataId(5002, 0),
            new MessageDataOneBotSegment("reply", new Dictionary<string, object?> { ["id"] = "5001" }, MessageDataType.Quote),
            new MessageDataText("魔理沙 画图 把这段画出来")
        ), sender)
        {
            Type = MessageType.GroupMessage,
            GroupInfo = new GroupInfo(100, "test", null)
        };

        Assert.That(MarisaDraw.IsExplicitDrawCommand(drawQuoteMsg), Is.True);
        Assert.That(MarisaChat.IsQuoteReply(drawQuoteMsg, provider), Is.False);

        var normalQuoteMsg = new Message(new MessageChain(
            new MessageDataId(5003, 0),
            new MessageDataOneBotSegment("reply", new Dictionary<string, object?> { ["id"] = "5001" }, MessageDataType.Quote),
            new MessageDataText("再展开讲讲")
        ), sender)
        {
            Type = MessageType.GroupMessage,
            GroupInfo = new GroupInfo(100, "test", null)
        };

        Assert.That(MarisaChat.IsQuoteReply(normalQuoteMsg, provider), Is.True);
    }

    [Test]
    public void ParsePromptAndAspectRatio_Should_Handle_Flags_Leading_Trailing_Aliases_And_Preserve_NonRatios()
    {
        Assert.That(MarisaDraw.ParsePromptAndAspectRatio("16:9 赛博朋克东京塔"), Is.EqualTo(("赛博朋克东京塔", "16:9")));
        Assert.That(MarisaDraw.ParsePromptAndAspectRatio("一只戴魔女帽的猫 9：16"), Is.EqualTo(("一只戴魔女帽的猫", "9:16")));
        Assert.That(MarisaDraw.ParsePromptAndAspectRatio("竖图 二次元少女"), Is.EqualTo(("二次元少女", "9:16")));
        Assert.That(MarisaDraw.ParsePromptAndAspectRatio("可爱头像 --ar 1:1 粉色背景"), Is.EqualTo(("可爱头像 粉色背景", "1:1")));
        Assert.That(MarisaDraw.ParsePromptAndAspectRatio("风景画 比例：4:3"), Is.EqualTo(("风景画", "4:3")));
        Assert.That(MarisaDraw.ParsePromptAndAspectRatio("16:9"), Is.EqualTo(("", "16:9")));
        Assert.That(MarisaDraw.ParsePromptAndAspectRatio("时钟指向 3:40 的复古书房"), Is.EqualTo(("时钟指向 3:40 的复古书房", (string?)null)));
        Assert.That(MarisaDraw.ParsePromptAndAspectRatio("画一个横图布局的仪表盘"), Is.EqualTo(("画一个横图布局的仪表盘", (string?)null)));
    }

    [Test]
    public void QuotaStore_Should_Enforce_Cooldown_DailyLimit_MidnightReset_Persistence_And_AdminBypass()
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 9, 10, 0, 0, TimeSpan.Zero));
        var file = Path.Combine(_tempDir, "quota.json");
        var store = new MarisaDrawQuotaStore(clock, storagePath: file);

        // First draw allowed
        Assert.That(store.Check(1001, dailyLimit: 2, cooldownSeconds: 30).Allowed, Is.True);
        store.RecordSuccess(1001);

        // Cooldown enforced immediately
        var cooling = store.Check(1001, dailyLimit: 2, cooldownSeconds: 30);
        Assert.That(cooling.Allowed, Is.False);
        Assert.That(cooling.DenialMessage, Does.Contain("冷却"));

        // After cooldown passes, second draw allowed
        clock.NowUtc = clock.NowUtc.AddSeconds(31);
        Assert.That(store.Check(1001, dailyLimit: 2, cooldownSeconds: 30).Allowed, Is.True);
        store.RecordSuccess(1001);

        // Daily limit hit even after cooldown
        clock.NowUtc = clock.NowUtc.AddMinutes(5);
        var limited = store.Check(1001, dailyLimit: 2, cooldownSeconds: 30);
        Assert.That(limited.Allowed, Is.False);
        Assert.That(limited.DenialMessage, Does.Contain("已用完"));

        // Persisted across restart
        var reloaded = new MarisaDrawQuotaStore(clock, storagePath: file);
        Assert.That(reloaded.Check(1001, dailyLimit: 2, cooldownSeconds: 30).Allowed, Is.False);

        // Admin user bypasses daily limit and cooldown
        Assert.That(reloaded.Check(1001, dailyLimit: 2, cooldownSeconds: 30, adminUsers: [1001L]).Allowed, Is.True);

        // Next calendar day resets daily count
        clock.NowUtc = clock.NowUtc.AddDays(1);
        Assert.That(reloaded.Check(1001, dailyLimit: 2, cooldownSeconds: 30).Allowed, Is.True);
    }

    [Test]
    public void ImageCache_Should_Isolate_Locations_Expire_And_Evict_Oldest()
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 9, 10, 0, 0, TimeSpan.Zero));
        var cache = new MarisaDrawImageCache(clock, ttl: TimeSpan.FromHours(1), maxEntries: 2);

        cache.Add(100, 1, new ChatImage("image/jpeg", "img1"), "p1");
        clock.NowUtc = clock.NowUtc.AddMinutes(1);
        cache.Add(100, 2, new ChatImage("image/jpeg", "img2"), "p2");

        Assert.That(cache.TryGet(100, 1, out var hit1), Is.True);
        Assert.That(hit1.Image.Base64Data, Is.EqualTo("img1"));
        Assert.That(cache.TryGet(999, 1, out _), Is.False);

        // Adding 3rd entry evicts oldest (msg 1)
        clock.NowUtc = clock.NowUtc.AddMinutes(1);
        cache.Add(100, 3, new ChatImage("image/jpeg", "img3"), "p3");
        Assert.That(cache.TryGet(100, 1, out _), Is.False);
        Assert.That(cache.TryGet(100, 2, out _), Is.True);
        Assert.That(cache.TryGet(100, 3, out _), Is.True);

        // TTL expiry
        clock.NowUtc = clock.NowUtc.AddHours(2);
        Assert.That(cache.TryGet(100, 3, out _), Is.False);
    }

    [Test]
    public async Task ChatDrawTool_Should_ShortCircuit_Cap_To_One_Image_And_Respect_RefPriority()
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 9, 10, 0, 0, TimeSpan.Zero));
        var quota = new MarisaDrawQuotaStore(clock);
        var explicitRef = new ChatImage("image/jpeg", "EXPLICIT_IMG");
        var recentRef = new ChatImage("image/jpeg", "RECENT_IMG");

        // 1. Short-circuit & ignore duplicate generate_image calls in the same turn; use_reference_images=false ignores recentGroupImages
        var capture1 = new MarisaDrawToolCapture();
        var genCalls = 0;
        IReadOnlyList<ChatImage>? seenRefs1 = null;
        string? seenRatio1 = null;

        var drawTool1 = MarisaDraw.CreateChatDrawTool(
            userId: 2001,
            explicitReferenceImages: [],
            recentGroupImages: [recentRef],
            capture: capture1,
            quotaStore: quota,
            dailyLimitOverride: 5,
            cooldownSecondsOverride: 0,
            imageGenerator: (_, _, refs, ratio, _, _) =>
            {
                genCalls++;
                seenRefs1 = refs;
                seenRatio1 = ratio;
                return Task.FromResult(new GeminiImageResult("GEN_IMG_1", "image/jpeg", null, "STOP", new GeminiUsageTotals(10, 1120, 1130, 0, true)));
            });

        var initReq = OpenAiClient.BuildGeminiRequest("sys", [new ChatTurn("user", "帮我画两只猫")], ThinkingMode.Low, enableWebSearch: true, [drawTool1]);
        var llmTurns = 0;

        var (_, usage, rounds) = await OpenAiClient.ExecuteGeminiToolLoopAsync(
            initReq,
            [drawTool1],
            (_, _) =>
            {
                llmTurns++;
                return Task.FromResult(new GeminiSseTurnResult(
                    "",
                    [
                        new GeminiFunctionCall("c1", "generate_image", new JObject { ["prompt"] = "一只黑猫", ["aspect_ratio"] = "16:9", ["use_reference_images"] = false }),
                        new GeminiFunctionCall("c2", "generate_image", new JObject { ["prompt"] = "一只白猫", ["aspect_ratio"] = "1:1", ["use_reference_images"] = false })
                    ],
                    null,
                    JObject.Parse("""{"promptTokenCount":120,"candidatesTokenCount":25,"totalTokenCount":200,"thoughtsTokenCount":55}"""),
                    "STOP"));
            });

        Assert.That(llmTurns, Is.EqualTo(1)); // Short-circuited! No Turn 2 sent back to chat model!
        Assert.That(rounds, Is.EqualTo(1));
        Assert.That(genCalls, Is.EqualTo(1)); // Duplicate call capped to 1 image!
        Assert.That(seenRefs1, Is.Null);      // use_reference_images=false did NOT leak recentGroupImages!
        Assert.That(seenRatio1, Is.EqualTo("16:9"));
        Assert.That(capture1.Outcome?.Succeeded, Is.True);
        Assert.That(capture1.Outcome?.ImageBase64, Is.EqualTo("GEN_IMG_1"));
        Assert.That(usage.TotalTokens, Is.EqualTo(200));

        // 2. use_reference_images=true prefers explicitReferenceImages over recentGroupImages
        var capture2 = new MarisaDrawToolCapture();
        IReadOnlyList<ChatImage>? seenRefs2 = null;
        var drawTool2 = MarisaDraw.CreateChatDrawTool(
            userId: 2001,
            explicitReferenceImages: [explicitRef],
            recentGroupImages: [recentRef],
            capture: capture2,
            quotaStore: quota,
            dailyLimitOverride: 5,
            cooldownSecondsOverride: 0,
            imageGenerator: (_, _, refs, _, _, _) =>
            {
                seenRefs2 = refs;
                return Task.FromResult(new GeminiImageResult("GEN_IMG_2", "image/jpeg", null, "STOP", new GeminiUsageTotals(10, 1120, 1130, 0, true)));
            });

        await drawTool2.Handler(new JObject { ["prompt"] = "把帽子改成紫色", ["use_reference_images"] = true }, default);
        Assert.That(seenRefs2?.Count, Is.EqualTo(1));
        Assert.That(seenRefs2![0].Base64Data, Is.EqualTo("EXPLICIT_IMG"));

        // 3. Quota denial short-circuits without calling imageGenerator
        var capture3 = new MarisaDrawToolCapture();
        var deniedCalls = 0;
        var drawTool3 = MarisaDraw.CreateChatDrawTool(
            userId: 2001,
            explicitReferenceImages: [],
            recentGroupImages: [],
            capture: capture3,
            quotaStore: quota,
            dailyLimitOverride: 2, // already used 2 above
            cooldownSecondsOverride: 0,
            imageGenerator: (_, _, _, _, _, _) =>
            {
                deniedCalls++;
                return Task.FromResult(new GeminiImageResult("NOPE", "image/jpeg", null, "STOP", new GeminiUsageTotals(0, 0, 0, null, false)));
            });

        var deniedRes = await drawTool3.Handler(new JObject { ["prompt"] = "再画一张" }, default);
        Assert.That(deniedCalls, Is.EqualTo(0));
        Assert.That(deniedRes["shortCircuit"]?.Value<bool>(), Is.True);
        Assert.That(capture3.Outcome?.Succeeded, Is.False);
        Assert.That(capture3.Outcome?.ErrorMessage, Does.Contain("已用完"));
    }

    [Test, Explicit("Requires MARISA_LIVE_CONFIG env var")]
    public async Task LiveSmoke_Gemini4Neon_Routes_Chat_And_NanoBanana3_Draw_EndToEnd()
    {
        var cfgPath = Environment.GetEnvironmentVariable("MARISA_LIVE_CONFIG");
        if (string.IsNullOrWhiteSpace(cfgPath) || !File.Exists(cfgPath))
            Assert.Ignore("MARISA_LIVE_CONFIG not set");

        var cfgRaw = File.ReadAllText(cfgPath);
        var keyMatch = Regex.Match(cfgRaw, @"(?msi)openai:\s*\r?\n(?:[ \t]+[^\r\n]+\r?\n)*?[ \t]+(?:api_?key|token):\s*['""]?([^\s'""#]+)");
        var epMatch = Regex.Match(cfgRaw, @"(?msi)openai:\s*\r?\n(?:[ \t]+[^\r\n]+\r?\n)*?[ \t]+(?:endpoint|base_?url):\s*['""]?([^\s'""#]+)");
        Assert.That(keyMatch.Success, Is.True);

        var apiKey = keyMatch.Groups[1].Value;
        var endpoint = epMatch.Success ? epMatch.Groups[1].Value : "https://generativelanguage.googleapis.com/v1beta";
        var chatSseUrl = OpenAiClient.BuildGeminiStreamGenerateContentUrl(endpoint, "gemini-4-neon");
        var imgUrl = OpenAiClient.BuildGeminiGenerateContentUrl(endpoint, "gemini-nano-banana-3");

        using var handler = new SocketsHttpHandler
        {
            ConnectCallback = async (ctx, ct) =>
            {
                var addrs = OpenAiClient.OrderAddressesIpv4First(await System.Net.Dns.GetHostAddressesAsync(ctx.DnsEndPoint.Host, ct));
                var sock = new System.Net.Sockets.Socket(addrs[0].AddressFamily, System.Net.Sockets.SocketType.Stream, System.Net.Sockets.ProtocolType.Tcp) { NoDelay = true };
                await sock.ConnectAsync(addrs[0], ctx.DnsEndPoint.Port, ct);
                return new System.Net.Sockets.NetworkStream(sock, ownsSocket: true);
            }
        };
        using var http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(60) };

        async Task<GeminiImageResult> LiveImageGen(string sys, string p, IReadOnlyList<ChatImage>? refs, string? ar, long _, System.Threading.CancellationToken ct)
        {
            var req = OpenAiClient.BuildGeminiImageRequest(sys, p, refs, ar, "1K");
            using var msg = new HttpRequestMessage(HttpMethod.Post, imgUrl);
            msg.Headers.Add("x-goog-api-key", apiKey);
            msg.Content = new StringContent(req.ToString(Formatting.None), Encoding.UTF8, "application/json");
            using var resp = await http.SendAsync(msg, ct);
            resp.EnsureSuccessStatusCode();
            return OpenAiClient.ParseGeminiImageResponse(JObject.Parse(await resp.Content.ReadAsStringAsync(ct)));
        }

        async Task<(string Reply, MarisaDrawToolCapture Capture, int Rounds, int LlmCalls)> RunScenario(
            string userText,
            IReadOnlyList<ChatImage> explicitImgs)
        {
            var capture = new MarisaDrawToolCapture();
            var quota = new MarisaDrawQuotaStore();
            var drawTool = MarisaDraw.CreateChatDrawTool(
                userId: 99999,
                explicitReferenceImages: explicitImgs,
                recentGroupImages: [],
                capture: capture,
                quotaStore: quota,
                dailyLimitOverride: 10,
                cooldownSecondsOverride: 0,
                imageGenerator: LiveImageGen);

            const string sys =
                "使用纯文本回复，不要使用 Markdown 格式。你正在 QQ 群中回复消息，常规回答务必简短直接，控制在 1 到 3 句话内。" +
                "仅当用户明确要求生成、绘制、修改、P图或重绘一张新图片时才调用 generate_image 工具（将画面或修图要求整理为清晰中文，需基于附图、引用图或刚生成的图修改时设 use_reference_images=true）；" +
                "若用户只是闲聊、吐槽、识图、评价图片、问画图软件或索要提示词，严禁调用 generate_image。";

            var turns = new List<ChatTurn> { new("user", userText, explicitImgs.Count > 0 ? explicitImgs : null) };
            var initReq = OpenAiClient.BuildGeminiRequest(sys, turns, ThinkingMode.Low, enableWebSearch: true, [drawTool]);
            var llmCalls = 0;

            var (reply, _, rounds) = await OpenAiClient.ExecuteGeminiToolLoopAsync(
                initReq,
                [drawTool],
                async (reqObj, ct) =>
                {
                    llmCalls++;
                    using var msg = new HttpRequestMessage(HttpMethod.Post, chatSseUrl);
                    msg.Headers.Add("x-goog-api-key", apiKey);
                    msg.Content = new StringContent(reqObj.ToString(Formatting.None), Encoding.UTF8, "application/json");
                    using var resp = await http.SendAsync(msg, HttpCompletionOption.ResponseHeadersRead, ct);
                    resp.EnsureSuccessStatusCode();
                    await using var st = await resp.Content.ReadAsStreamAsync(ct);
                    return await OpenAiClient.ReadGeminiSseTurnAsync(st, ct);
                });

            return (reply, capture, rounds, llmCalls);
        }

        // Scenario A: Asking about drawing software -> MUST NOT trigger generate_image
        var (repA, capA, roundsA, _) = await RunScenario("画图软件哪个对新手最友好？", []);
        TestContext.Out.WriteLine($"[A: Software Q] triggered={capA.Triggered}, rounds={roundsA}, reply={repA}");
        Assert.That(capA.Triggered, Is.False);
        Assert.That(repA, Is.Not.Empty);

        // Scenario B: Natural language draw request WITHOUT "画图" keyword -> MUST trigger & short-circuit in 1 LLM call
        var (repB, capB, roundsB, callsB) = await RunScenario("帮我整一张戴着魔女帽的Q版黑猫头像，正方形的", []);
        TestContext.Out.WriteLine($"[B: Natural T2I] triggered={capB.Triggered}, succeeded={capB.Outcome?.Succeeded}, rounds={roundsB}, llmCalls={callsB}, prompt={capB.Outcome?.Prompt}");
        Assert.That(capB.Outcome?.Succeeded, Is.True);
        Assert.That(callsB, Is.EqualTo(1));

        var generatedImg = new ChatImage(capB.Outcome!.MimeType ?? "image/jpeg", capB.Outcome.ImageBase64!);

        // Scenario C: Laughing/commenting on the generated image -> MUST NOT trigger generate_image
        var (repC, capC, roundsC, _) = await RunScenario("哈哈哈哈这只黑猫的表情也太呆了吧", [generatedImg]);
        TestContext.Out.WriteLine($"[C: Laugh at img] triggered={capC.Triggered}, rounds={roundsC}, reply={repC}");
        Assert.That(capC.Triggered, Is.False);
        Assert.That(repC, Is.Not.Empty);

        // Scenario D: Natural language edit referencing the generated image -> MUST trigger with ref & short-circuit in 1 LLM call
        var (repD, capD, roundsD, callsD) = await RunScenario("把帽子改成紫色，背景换成星空", [generatedImg]);
        TestContext.Out.WriteLine($"[D: Natural Edit] triggered={capD.Triggered}, succeeded={capD.Outcome?.Succeeded}, rounds={roundsD}, llmCalls={callsD}, prompt={capD.Outcome?.Prompt}");
        Assert.That(capD.Outcome?.Succeeded, Is.True);
        Assert.That(callsD, Is.EqualTo(1));
    }

    [Test, Explicit("Requires MARISA_LIVE_CONFIG env var")]
    public async Task LiveSmoke_GenerateAndEditImage_WithNanoBanana3()
    {
        var cfgPath = Environment.GetEnvironmentVariable("MARISA_LIVE_CONFIG");
        if (string.IsNullOrWhiteSpace(cfgPath) || !File.Exists(cfgPath))
            Assert.Ignore("MARISA_LIVE_CONFIG not set");

        var cfgRaw = File.ReadAllText(cfgPath);
        var keyMatch = Regex.Match(cfgRaw, @"(?msi)openai:\s*\r?\n(?:[ \t]+[^\r\n]+\r?\n)*?[ \t]+(?:api_?key|token):\s*['""]?([^\s'""#]+)");
        var epMatch = Regex.Match(cfgRaw, @"(?msi)openai:\s*\r?\n(?:[ \t]+[^\r\n]+\r?\n)*?[ \t]+(?:endpoint|base_?url):\s*['""]?([^\s'""#]+)");
        Assert.That(keyMatch.Success, Is.True);

        var apiKey = keyMatch.Groups[1].Value;
        var endpoint = epMatch.Success ? epMatch.Groups[1].Value : "https://generativelanguage.googleapis.com/v1beta";
        var url = OpenAiClient.BuildGeminiGenerateContentUrl(endpoint, "gemini-nano-banana-3");

        using var handler = new SocketsHttpHandler
        {
            ConnectCallback = async (ctx, ct) =>
            {
                var addrs = OpenAiClient.OrderAddressesIpv4First(await System.Net.Dns.GetHostAddressesAsync(ctx.DnsEndPoint.Host, ct));
                var sock = new System.Net.Sockets.Socket(addrs[0].AddressFamily, System.Net.Sockets.SocketType.Stream, System.Net.Sockets.ProtocolType.Tcp) { NoDelay = true };
                await sock.ConnectAsync(addrs[0], ctx.DnsEndPoint.Port, ct);
                return new System.Net.Sockets.NetworkStream(sock, ownsSocket: true);
            }
        };
        using var http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(60) };

        // 1. Text-to-image 16:9 1K
        var (prompt1, ar1) = MarisaDraw.ParsePromptAndAspectRatio("16:9 一只戴着魔女帽的Q版黑猫坐在发光的星星上，极简可爱插画风");
        var req1 = OpenAiClient.BuildGeminiImageRequest("你是合规的AI绘图助手", prompt1, null, ar1, "1K");
        using var msg1 = new HttpRequestMessage(HttpMethod.Post, url);
        msg1.Headers.Add("x-goog-api-key", apiKey);
        msg1.Content = new StringContent(req1.ToString(Formatting.None), Encoding.UTF8, "application/json");
        using var resp1 = await http.SendAsync(msg1);
        resp1.EnsureSuccessStatusCode();
        var res1 = OpenAiClient.ParseGeminiImageResponse(JObject.Parse(await resp1.Content.ReadAsStringAsync()));
        Assert.That(res1.ImageBase64, Is.Not.Null.And.Not.Empty);
        TestContext.Out.WriteLine($"[LIVE T2I] mime={res1.MimeType}, bytes={Convert.FromBase64String(res1.ImageBase64!).Length}, totalTokens={res1.Usage.TotalTokens}");

        // 2. Multi-turn image edit feeding res1 back
        var req2 = OpenAiClient.BuildGeminiImageRequest(
            "你是合规的AI绘图助手",
            "把魔女帽改成紫色，并在夜空背景里加上一轮弯月",
            [new ChatImage(res1.MimeType ?? "image/jpeg", res1.ImageBase64!)],
            aspectRatio: null,
            imageSize: "1K");
        using var msg2 = new HttpRequestMessage(HttpMethod.Post, url);
        msg2.Headers.Add("x-goog-api-key", apiKey);
        msg2.Content = new StringContent(req2.ToString(Formatting.None), Encoding.UTF8, "application/json");
        using var resp2 = await http.SendAsync(msg2);
        resp2.EnsureSuccessStatusCode();
        var res2 = OpenAiClient.ParseGeminiImageResponse(JObject.Parse(await resp2.Content.ReadAsStringAsync()));
        Assert.That(res2.ImageBase64, Is.Not.Null.And.Not.Empty);
        TestContext.Out.WriteLine($"[LIVE I2I Edit] mime={res2.MimeType}, bytes={Convert.FromBase64String(res2.ImageBase64!).Length}, totalTokens={res2.Usage.TotalTokens}");
    }
}
