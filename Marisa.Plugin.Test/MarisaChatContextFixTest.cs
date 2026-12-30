using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text.Json;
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
using Microsoft.Extensions.DependencyInjection;
using NUnit.Framework;

namespace Marisa.Plugin.Test;

[TestFixture]
public class MarisaChatContextFixTest
{
    private sealed class FakeTimeProvider(DateTimeOffset initialUtc) : TimeProvider
    {
        public DateTimeOffset NowUtc { get; set; } = initialUtc;
        public override DateTimeOffset GetUtcNow() => NowUtc;
        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
    }

    private ServiceProvider _serviceProvider = null!;

    [SetUp]
    public void SetUp()
    {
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
    }

    private static (ServiceProvider Provider, MessageSenderProvider Sender, MessageDispatcher Dispatcher) CreateDispatcher(params MarisaPluginBase[] plugins)
    {
        foreach (var fieldName in new[] { "_plugins", "_commands", "_subCommands" })
        {
            typeof(MessageDispatcher)
                .GetField(fieldName, BindingFlags.NonPublic | BindingFlags.Static)?
                .SetValue(null, null);
        }

        var queue = new MessageQueueProvider();
        var sender = new MessageSenderProvider(queue);
        var dict = new DictionaryProvider();
        var sp = new ServiceCollection()
            .AddSingleton(dict)
            .AddSingleton(queue)
            .AddSingleton(sender)
            .BuildServiceProvider();

        var ordered = plugins
            .OrderByDescending(p => p.GetType().GetCustomAttribute<MarisaPluginAttribute>(true)?.Priority ?? 0)
            .ToArray();

        return (sp, sender, new MessageDispatcher(ordered, sp, dict));
    }

    private static Message CreateGroupMessage(
        long groupId,
        long senderId,
        string senderName,
        long msgId,
        long? quoteId = null,
        params MessageData[] extraSegments)
    {
        var segments = new List<MessageData> { new MessageDataId(msgId, 0) };
        if (quoteId is { } qid)
        {
            segments.Add(new MessageDataOneBotSegment("reply", new Dictionary<string, object?> { ["id"] = qid.ToString() }, MessageDataType.Quote));
        }
        segments.AddRange(extraSegments);

        var queue = new MessageQueueProvider();
        var sender = new MessageSenderProvider(queue);
        return new Message(new MessageChain(segments.ToArray()), sender)
        {
            Type = MessageType.GroupMessage,
            GroupInfo = new GroupInfo(groupId, "test-group", null),
            Sender = new SenderInfo(senderId, senderName)
        };
    }

    // ─── Bug 1: Translate must not hijack quote-replies to active MarisaChat sessions ───

    [Test]
    public void Translate_Should_Not_Hijack_MarisaChat_QuoteReply_But_Keep_Normal_Translate_Working()
    {
        const long groupId = 10001;
        const long userId = 20001;
        const long botSessionMsgId = 50001;
        const long nonSessionMsgId = 50002;

        var (sp, sender, dispatcher) = CreateDispatcher(new Translate(), new MarisaChat());
        using var _ = sp;

        MarisaChat.Sessions.Record(botSessionMsgId, null, groupId, "这首日文歌叫什么", "叫 テストの曲。");

        // 1. Quote-reply to active MarisaChat session starting with "翻译..." -> MarisaChat.QuoteHandler only
        var quoteTranslatePhrase = new Message(new MessageChain(
            new MessageDataId(50010, 0),
            new MessageDataOneBotSegment("reply", new Dictionary<string, object?> { ["id"] = botSessionMsgId.ToString() }, MessageDataType.Quote),
            new MessageDataText("翻译一下曲名")
        ), sender)
        {
            Type = MessageType.GroupMessage,
            GroupInfo = new GroupInfo(groupId, "test-group", null),
            Sender = new SenderInfo(userId, "小问")
        };

        var phraseMatches = dispatcher.Dispatch(quoteTranslatePhrase).ToList();
        Assert.That(phraseMatches.Count, Is.EqualTo(1));
        Assert.That(phraseMatches[0].Plugin, Is.InstanceOf<MarisaChat>());
        Assert.That(phraseMatches[0].Method.Name, Is.EqualTo("QuoteHandler"));

        // 2. Bare "翻译" quoting active MarisaChat session -> MarisaChat.QuoteHandler only
        var quoteBareTranslate = new Message(new MessageChain(
            new MessageDataId(50011, 0),
            new MessageDataOneBotSegment("reply", new Dictionary<string, object?> { ["id"] = botSessionMsgId.ToString() }, MessageDataType.Quote),
            new MessageDataText("翻译")
        ), sender)
        {
            Type = MessageType.GroupMessage,
            GroupInfo = new GroupInfo(groupId, "test-group", null),
            Sender = new SenderInfo(userId, "小问")
        };

        var bareMatches = dispatcher.Dispatch(quoteBareTranslate).ToList();
        Assert.That(bareMatches.Count, Is.EqualTo(1));
        Assert.That(bareMatches[0].Plugin, Is.InstanceOf<MarisaChat>());
        Assert.That(bareMatches[0].Method.Name, Is.EqualTo("QuoteHandler"));

        // 3. Normal "翻译 <text>" (not quoting a MarisaChat session) -> Translate.Handler
        var normalTranslate = new Message(new MessageChain(
            new MessageDataId(50012, 0),
            new MessageDataText("翻译 hello world")
        ), sender)
        {
            Type = MessageType.GroupMessage,
            GroupInfo = new GroupInfo(groupId, "test-group", null),
            Sender = new SenderInfo(userId, "小问")
        };

        var normalMatches = dispatcher.Dispatch(normalTranslate).ToList();
        Assert.That(normalMatches.Count, Is.EqualTo(1));
        Assert.That(normalMatches[0].Plugin, Is.InstanceOf<Translate>());
        Assert.That(normalMatches[0].Method.Name, Is.EqualTo("Handler"));
        Assert.That(normalMatches[0].Message.Command.ToString(), Is.EqualTo("hello world"));

        // 4. Quoting an ordinary non-session message with "翻译 <text>" -> Translate.Handler
        var quoteNonSession = new Message(new MessageChain(
            new MessageDataId(50013, 0),
            new MessageDataOneBotSegment("reply", new Dictionary<string, object?> { ["id"] = nonSessionMsgId.ToString() }, MessageDataType.Quote),
            new MessageDataText("translate good morning")
        ), sender)
        {
            Type = MessageType.GroupMessage,
            GroupInfo = new GroupInfo(groupId, "test-group", null),
            Sender = new SenderInfo(userId, "小问")
        };

        var nonSessionMatches = dispatcher.Dispatch(quoteNonSession).ToList();
        Assert.That(nonSessionMatches.Count, Is.EqualTo(1));
        Assert.That(nonSessionMatches[0].Plugin, Is.InstanceOf<Translate>());
        Assert.That(nonSessionMatches[0].Message.Command.ToString(), Is.EqualTo("good morning"));

        // 5. TempMessage still supports Translate
        var tempTranslate = new Message(new MessageChain(
            new MessageDataId(50014, 0),
            new MessageDataText("trans testing")
        ), sender)
        {
            Type = MessageType.TempMessage,
            Sender = new SenderInfo(userId, "小问")
        };

        var tempMatches = dispatcher.Dispatch(tempTranslate).ToList();
        Assert.That(tempMatches.Count, Is.EqualTo(1));
        Assert.That(tempMatches[0].Plugin, Is.InstanceOf<Translate>());
    }

    // ─── Bug 2: OneBotBackend empty card fallback & @at display name ───

    [Test]
    public void OneBotBackend_ParseMessageEvent_Should_Fallback_To_Nickname_When_Card_Is_Empty_And_Populate_At_Display()
    {
        var senderProvider = new MessageSenderProvider(new MessageQueueProvider());

        using var emptyCardDoc = JsonDocument.Parse("""
        {
          "post_type": "message",
          "message_type": "group",
          "sub_type": "normal",
          "message_id": 60001,
          "time": 1700000000,
          "user_id": 20001,
          "group_id": 10001,
          "group_name": "测试群",
          "sender": { "card": "", "nickname": "小樱", "role": "member" },
          "message": [
            { "type": "at", "data": { "qq": "20002", "name": "小蓝" } },
            { "type": "at", "data": { "qq": "20003", "name": "   " } },
            { "type": "text", "data": { "text": " 看看这个" } }
          ]
        }
        """);

        var msgEmptyCard = OneBotBackend.ParseMessageEvent(emptyCardDoc.RootElement, senderProvider, selfId: 99999);
        Assert.That(msgEmptyCard, Is.Not.Null);
        Assert.That(msgEmptyCard!.Sender.Name, Is.EqualTo("小樱"));

        var ats = msgEmptyCard.MessageChain!.Messages.OfType<MessageDataAt>().ToList();
        Assert.That(ats.Count, Is.EqualTo(2));
        Assert.That(ats[0].Target, Is.EqualTo(20002));
        Assert.That(ats[0].Display, Is.EqualTo("小蓝"));
        Assert.That(ats[1].Target, Is.EqualTo(20003));
        Assert.That(ats[1].Display, Is.EqualTo(string.Empty));

        using var whitespaceCardDoc = JsonDocument.Parse("""
        {
          "post_type": "message",
          "message_type": "group",
          "sub_type": "normal",
          "message_id": 60002,
          "time": 1700000001,
          "user_id": 20001,
          "group_id": 10001,
          "sender": { "card": "   ", "nickname": "小樱" },
          "message": [ { "type": "text", "data": { "text": "hello" } } ]
        }
        """);

        var msgWhitespaceCard = OneBotBackend.ParseMessageEvent(whitespaceCardDoc.RootElement, senderProvider, selfId: 99999);
        Assert.That(msgWhitespaceCard!.Sender.Name, Is.EqualTo("小樱"));

        using var forwardDoc = JsonDocument.Parse("""
        {
          "messages": [
            {
              "nickname": "",
              "name": "   ",
              "sender": { "user_id": 20004, "card": "", "nickname": "转发小绿" },
              "time": 1700000002,
              "message": [
                { "type": "at", "data": { "qq": "20005", "name": "" } },
                { "type": "text", "data": { "text": "转发内容" } }
              ]
            }
          ]
        }
        """);

        var forwardNodes = OneBotBackend.ParseForwardMessages(forwardDoc.RootElement);
        Assert.That(forwardNodes.Count, Is.EqualTo(1));
        Assert.That(forwardNodes[0].SenderName, Is.EqualTo("转发小绿"));
        Assert.That(forwardNodes[0].Text, Does.Contain("@20005"));
    }

    // ─── Bug 3: @mentioned identity resolution + neutral B50 hint ───

    [Test]
    public async Task MarisaChat_Should_Resolve_Mentioned_Name_From_ContextBuffer_And_Emit_Neutral_Hint()
    {
        const long groupId = 10002;
        const long botQq = 99999;
        const long askerQq = 20001;
        const long targetQq = 20002;
        const long unknownQq = 20003;

        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 20, 12, 0, 0, TimeSpan.Zero));
        var buffer = new MarisaChatContextBuffer(clock);
        var sessions = new MarisaChatSessionStore(clock);

        buffer.Add(new MarisaChatContextBuffer.Entry(70001, groupId, targetQq, "旧昵称", false, "第一句", [], null, clock.NowUtc));
        clock.NowUtc = clock.NowUtc.AddSeconds(5);
        buffer.Add(new MarisaChatContextBuffer.Entry(70002, groupId, targetQq, "小樱", false, "我觉得这个设定很离谱", [], null, clock.NowUtc));

        Assert.That(buffer.TryResolveSenderName(groupId, targetQq, out var resolvedName), Is.True);
        Assert.That(resolvedName, Is.EqualTo("小樱"));
        Assert.That(buffer.TryResolveSenderName(groupId, unknownQq, out _), Is.False);

        // Numeric or empty at.Display resolves from ContextBuffer; unknown falls back to "被@群友"
        var msg = CreateGroupMessage(
            groupId,
            askerQq,
            "提问君",
            msgId: 70003,
            quoteId: null,
            new MessageDataAt(botQq, "魔理沙"),
            new MessageDataText("魔理沙 锐评一下 "),
            new MessageDataAt(targetQq, ""),
            new MessageDataText(" 和 "),
            new MessageDataAt(targetQq, "20002"),
            new MessageDataText(" 还有 "),
            new MessageDataAt(unknownQq, ""),
            new MessageDataText(" 的发言"));

        var injected = MarisaChat.InjectAtPlaceholdersIfNeeded(msg, "锐评一下 的发言", botQq, buffer);
        Assert.Multiple(() =>
        {
            Assert.That(injected, Does.Contain("@小樱"));
            Assert.That(injected, Does.Contain("@被@群友"));
            Assert.That(injected, Does.Not.Contain("20002"));
            Assert.That(injected, Does.Not.Contain("20003"));
        });

        var built = await MarisaChat.BuildTurnsAsync(
            msg,
            injected,
            parentBotMessageId: null,
            _serviceProvider,
            mentionedQqs: [targetQq, unknownQq],
            sessionStore: sessions,
            contextBuffer: buffer,
            timeProvider: clock);

        var promptText = built.Turns[^1].Content;
        Assert.Multiple(() =>
        {
            Assert.That(promptText, Does.Contain("[当前消息@了群友: 小樱、被@群友"));
            Assert.That(promptText, Does.Contain("仅当用户确实在询问其舞萌/中二成绩、B50或牌子时"));
            Assert.That(promptText, Does.Contain("target=\"mentioned\""));
            Assert.That(promptText, Does.Contain("不要拉取 B50"));
            Assert.That(promptText, Does.Not.Contain("20002"));
            Assert.That(promptText, Does.Not.Contain("20003"));
        });
    }

    // ─── Bug 4: Quote-reply continuation preserves pre-turn group chat context ───

    [Test]
    public async Task MarisaChat_QuoteContinuation_Should_Keep_PreTurn_GroupContext_Without_Duplicating_SessionBotReplies()
    {
        const long groupId = 10003;
        const long askerQq = 20001;
        const long targetQq = 20002;
        const long bystanderQq = 20004;
        const long botReply1Id = 80010;
        const long botReply2Id = 80020;
        const long unrelatedBotMsgId = 80005;

        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 20, 14, 0, 0, TimeSpan.Zero));
        var buffer = new MarisaChatContextBuffer(clock);
        var sessions = new MarisaChatSessionStore(clock);

        // Pre-turn messages before Turn 1 bot reply
        buffer.Add(new MarisaChatContextBuffer.Entry(80001, groupId, targetQq, "小樱", false, "我认为双押根本不算交互", [], null, clock.NowUtc));
        clock.NowUtc = clock.NowUtc.AddSeconds(10);
        buffer.Add(new MarisaChatContextBuffer.Entry(unrelatedBotMsgId, groupId, 0, "魔理沙", true, "无关的旧回复", [], null, clock.NowUtc));
        clock.NowUtc = clock.NowUtc.AddSeconds(10);
        buffer.Add(new MarisaChatContextBuffer.Entry(80002, groupId, askerQq, "提问君", false, "@小樱 锐评一下她", [], null, clock.NowUtc));

        // Bot Turn 1 reply recorded in both Sessions and ContextBuffer
        clock.NowUtc = clock.NowUtc.AddSeconds(5);
        sessions.Record(botReply1Id, null, groupId, "锐评一下 @小樱", "小樱的 B50 看起来不错。");
        buffer.Add(new MarisaChatContextBuffer.Entry(botReply1Id, groupId, 0, "魔理沙", true, "小樱的 B50 看起来不错。", [], 80002, clock.NowUtc));

        // Post-turn bystander message
        clock.NowUtc = clock.NowUtc.AddSeconds(10);
        buffer.Add(new MarisaChatContextBuffer.Entry(80011, groupId, bystanderQq, "路人丙", false, "哈哈哈哈跑偏了", [], null, clock.NowUtc));

        // Turn 2 quote-reply continuation within RecentContextWindow
        clock.NowUtc = clock.NowUtc.AddSeconds(10);
        var followUp = CreateGroupMessage(
            groupId,
            askerQq,
            "提问君",
            msgId: 80012,
            quoteId: botReply1Id,
            new MessageDataText("没有我让你解构她的发言"));
        buffer.Add(new MarisaChatContextBuffer.Entry(80012, groupId, askerQq, "提问君", false, "没有我让你解构她的发言", [], botReply1Id, clock.NowUtc));

        var built = await MarisaChat.BuildTurnsAsync(
            followUp,
            "没有我让你解构她的发言",
            parentBotMessageId: botReply1Id,
            _serviceProvider,
            sessionStore: sessions,
            contextBuffer: buffer,
            timeProvider: clock);

        Assert.That(built.Turns.Count, Is.EqualTo(3));
        var followUpPrompt = built.Turns[^1].Content;
        Assert.Multiple(() =>
        {
            Assert.That(followUpPrompt, Does.Contain("[近期群聊记录]"));
            Assert.That(followUpPrompt, Does.Contain("小樱: 我认为双押根本不算交互"), "必须保留首轮之前的群友发言");
            Assert.That(followUpPrompt, Does.Contain("路人丙: 哈哈哈哈跑偏了"), "也应保留期间新发言");
            Assert.That(followUpPrompt, Does.Contain("魔理沙: 无关的旧回复"), "非当前会话链的发言可保留");
            Assert.That(followUpPrompt, Does.Not.Contain("魔理沙: 小樱的 B50 看起来不错。"), "不应重复当前会话链中已进入 BuildHistory 的 Bot 回复");
            Assert.That(followUpPrompt.IndexOf("没有我让你解构她的发言", StringComparison.Ordinal),
                Is.EqualTo(followUpPrompt.LastIndexOf("没有我让你解构她的发言", StringComparison.Ordinal)),
                "currentMsgId 不应重复出现在近期群聊记录中");
            Assert.That(followUpPrompt, Does.Contain("[当前追问] 提问君: 没有我让你解构她的发言"));
        });

        // Turn 3 verifies multi-turn session chain excludes BOTH botReply1Id and botReply2Id
        clock.NowUtc = clock.NowUtc.AddSeconds(10);
        sessions.Record(botReply2Id, botReply1Id, groupId, "没有我让你解构她的发言", "她那句双押不算交互纯属强词夺理。");
        buffer.Add(new MarisaChatContextBuffer.Entry(botReply2Id, groupId, 0, "魔理沙", true, "她那句双押不算交互纯属强词夺理。", [], 80012, clock.NowUtc));

        clock.NowUtc = clock.NowUtc.AddSeconds(10);
        var turn3Msg = CreateGroupMessage(groupId, askerQq, "提问君", msgId: 80021, quoteId: botReply2Id, new MessageDataText("再补一刀"));
        var built3 = await MarisaChat.BuildTurnsAsync(
            turn3Msg,
            "再补一刀",
            parentBotMessageId: botReply2Id,
            _serviceProvider,
            sessionStore: sessions,
            contextBuffer: buffer,
            timeProvider: clock);

        var turn3Prompt = built3.Turns[^1].Content;
        Assert.Multiple(() =>
        {
            Assert.That(turn3Prompt, Does.Contain("小樱: 我认为双押根本不算交互"));
            Assert.That(turn3Prompt, Does.Not.Contain("魔理沙: 小樱的 B50 看起来不错。"));
            Assert.That(turn3Prompt, Does.Not.Contain("魔理沙: 她那句双押不算交互纯属强词夺理。"));
        });

        // Ancient bot message (> 15 min cutoff) must NOT drag in unrelated current chat
        clock.NowUtc = clock.NowUtc.AddMinutes(20);
        buffer.Add(new MarisaChatContextBuffer.Entry(80099, groupId, bystanderQq, "路人丙", false, "二十分钟后在聊午饭吃什么", [], null, clock.NowUtc));

        var ancientQuoteMsg = CreateGroupMessage(groupId, askerQq, "提问君", msgId: 80100, quoteId: botReply1Id, new MessageDataText("考古一下"));
        var builtAncient = await MarisaChat.BuildTurnsAsync(
            ancientQuoteMsg,
            "考古一下",
            parentBotMessageId: botReply1Id,
            _serviceProvider,
            sessionStore: sessions,
            contextBuffer: buffer,
            timeProvider: clock);

        var ancientPrompt = builtAncient.Turns[^1].Content;
        Assert.Multiple(() =>
        {
            Assert.That(ancientPrompt, Does.Not.Contain("[近期群聊记录]"));
            Assert.That(ancientPrompt, Does.Not.Contain("二十分钟后在聊午饭吃什么"));
        });
    }

    // ─── Bug 5: SystemPrompt detox — anti-4-metric boilerplate, anti-bleed, player-voice + search ───

    [Test]
    public void MarisaChat_SystemPrompt_Should_Enforce_AntiBoilerplate_AntiBleed_And_PlayerVoice_Without_TrueBreak_Hype()
    {
        var prompt = MarisaChat.SystemPrompt;
        Assert.Multiple(() =>
        {
            // Detoxed: no global trueBreak/exBreak/breakSlide indoctrination or forced 真绝赞50 mention
            Assert.That(prompt, Does.Not.Contain("trueBreak"));
            Assert.That(prompt, Does.Not.Contain("exBreak"));
            Assert.That(prompt, Does.Not.Contain("breakSlide"));
            Assert.That(prompt, Does.Not.Contain("无保护绝赞"));
            Assert.That(prompt, Does.Not.Contain("真绝赞50"));

            // Keep chart commentary qualitative unless the user asks for exact counts.
            Assert.That(prompt, Does.Contain("戒掉四件套复读"));
            Assert.That(prompt, Does.Contain("严禁当“数据库报数器”"));
            Assert.That(prompt, Does.Contain("防蹭条数/双押占比/滑条数/物量数"));
            Assert.That(prompt, Does.Contain("机械报数列表"));
            Assert.That(prompt, Does.Contain("不要照抄里面的词"));
            Assert.That(prompt, Does.Not.Contain("include_stats").And.Not.Contain("query_maimai_difficulty_rank"));
            Assert.That(prompt, Does.Contain("search_maimai_songs").And.Contain("min_ds").And.Contain("max_ds")
                .And.Contain("google_search 查舞萌玩家社区").And.Contain("严禁编造拟合定数"));
            Assert.That(prompt, Does.Contain("mai 曲线 <歌名>").And.Contain("mai 曲线 定数 <定数>").And.Contain("mai 含金量分析"));
            Assert.That(prompt, Does.Contain("难度排行或社区共识被质疑时，必须重新用 google_search")
                .And.Contain("护短嘴硬到底只适用于玩笑和个人喜好"));
            Assert.That(prompt, Does.Contain("include_break_detail=true"));

            // Casual chat / banter anti-bleed guardrail
            Assert.That(prompt, Does.Contain("严禁串台"));
            Assert.That(prompt, Does.Contain("不要把上一轮查过的谱面数据"));

            // Player-voice chart commentary + google_search for difficulties & similar-chart recommendations + anti-pattern-misuse
            Assert.That(prompt, Does.Contain("chartProfile"));
            Assert.That(prompt, Does.Contain("danCourses"));
            Assert.That(prompt, Does.Contain("google_search"));
            Assert.That(prompt, Does.Contain("推荐类似谱面 / 同类练习曲"));
            Assert.That(prompt, Does.Contain("绝不用单特征极值排行（find_maimai_patterns）硬凑“类似曲”"));
            Assert.That(prompt, Does.Contain("配置不难但吃准度"));

            // Player band comparison principles
            Assert.That(prompt, Does.Contain("compare_maimai_players"));
            Assert.That(prompt, Does.Contain("红/紫/白谱深度"));
            Assert.That(prompt, Does.Contain("不拿单个高定数水曲复读"));
        });
    }
}
