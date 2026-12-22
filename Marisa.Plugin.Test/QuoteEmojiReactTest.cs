using System;
using System.Collections.Generic;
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
using Marisa.BotDriver.Plugin.Attributes;
using Microsoft.Extensions.DependencyInjection;
using NUnit.Framework;

namespace Marisa.Plugin.Test;

[TestFixture]
public class QuoteEmojiReactTest
{
    private sealed class RecordingEmojiDriver(
        IServiceProvider serviceProvider,
        MessageSenderProvider sender,
        MessageQueueProvider queue)
        : BotDriver.BotDriver(serviceProvider, [], new DictionaryProvider(), sender, queue)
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

    private sealed class FakeClock(DateTimeOffset initialUtc) : TimeProvider
    {
        private DateTimeOffset _now = initialUtc;
        public override DateTimeOffset GetUtcNow() => _now;
        public void Advance(TimeSpan by) => _now += by;
    }

    [SetUp]
    public void SetUp()
    {
        QuoteEmojiReact.State.Clear();
    }

    [TearDown]
    public void TearDown()
    {
        QuoteEmojiReact.State.Clear();
    }

    private static Message CreateGroupQuoteMessage(
        MessageSenderProvider sender,
        long groupId,
        long senderId,
        long msgId,
        long? quoteId,
        params MessageData[] extraSegments)
    {
        var segments = new List<MessageData> { new MessageDataId(msgId, 0) };
        if (quoteId is { } qid)
        {
            segments.Add(new MessageDataOneBotSegment("reply", new Dictionary<string, object?> { ["id"] = qid.ToString() }, MessageDataType.Quote));
        }
        segments.AddRange(extraSegments);

        return new Message(new MessageChain(segments.ToArray()), sender)
        {
            Type = MessageType.GroupMessage,
            GroupInfo = new GroupInfo(groupId, "test-group", null),
            Sender = new SenderInfo(senderId, "member")
        };
    }

    private static (ServiceProvider Provider, MessageQueueProvider Queue, MessageSenderProvider Sender, RecordingEmojiDriver Driver, MessageDispatcher Dispatcher) CreateDispatcher(params MarisaPluginBase[] plugins)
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
        var sc = new ServiceCollection();
        sc.AddSingleton(dict);
        sc.AddSingleton(queue);
        sc.AddSingleton(sender);
        var sp = sc.BuildServiceProvider();
        var driver = new RecordingEmojiDriver(sp, sender, queue);
        var ordered = plugins
            .OrderByDescending(p => p.GetType().GetCustomAttribute<MarisaPluginAttribute>(true)?.Priority ?? 0)
            .ToArray();
        var dispatcher = new MessageDispatcher(ordered, sp, dict);
        return (sp, queue, sender, driver, dispatcher);
    }

    private static async Task<MarisaPluginTaskState> DispatchOnceAsync(MessageDispatcher dispatcher, Message message)
    {
        var state = MarisaPluginTaskState.NoResponse;
        foreach (var (plugin, method, m2) in dispatcher.Dispatch(message))
        {
            state = await dispatcher.Invoke(plugin, method, m2);
            if (state == MarisaPluginTaskState.CompletedTask)
            {
                break;
            }
        }
        return state;
    }

    [Test]
    public async Task QuoteWithExactTriggerAndAutoAt_ReactsOnceSilently_AndIgnoresSubsequentTriggers()
    {
        var (sp, queue, sender, driver, dispatcher) = CreateDispatcher(new QuoteEmojiReact());
        await using var _ = sp;

        var first = CreateGroupQuoteMessage(
            sender, groupId: 10001, senderId: 20001, msgId: 5001, quoteId: 4001,
            new MessageDataAt(30001), new MessageDataText("  贴他  "));

        var state1 = await DispatchOnceAsync(dispatcher, first);

        // Second trigger on same quoted message from another member must do nothing
        var second = CreateGroupQuoteMessage(
            sender, groupId: 10001, senderId: 20002, msgId: 5002, quoteId: 4001,
            new MessageDataText("贴他"));

        var state2 = await DispatchOnceAsync(dispatcher, second);

        Assert.Multiple(() =>
        {
            Assert.That(state1, Is.EqualTo(MarisaPluginTaskState.CompletedTask));
            Assert.That(state2, Is.EqualTo(MarisaPluginTaskState.CompletedTask));
            Assert.That(driver.EmojiCalls, Is.EqualTo(new[] { (4001L, QuoteEmojiReact.LaughEmojiId, true) }));
            Assert.That(queue.SendQueue.Reader.TryRead(out var _), Is.False, "Should never send any text reply");
        });
    }

    [Test]
    public async Task CongratTrigger_Reacts12951Once_IndependentFromLaughEmojiOnSameMessage()
    {
        var (sp, queue, sender, driver, dispatcher) = CreateDispatcher(new QuoteEmojiReact());
        await using var _ = sp;

        const long quoteId = -555666;
        // User A triggers 贴他 (387)
        var laugh = CreateGroupQuoteMessage(
            sender, groupId: 10001, senderId: 20001, msgId: 6001, quoteId: quoteId,
            new MessageDataAt(30001), new MessageDataText(" 贴他 "));
        await DispatchOnceAsync(dispatcher, laugh);

        // User B triggers 贴祝 (12951) on the SAME message -> allowed once!
        var congrat1 = CreateGroupQuoteMessage(
            sender, groupId: 10001, senderId: 20002, msgId: 6002, quoteId: quoteId,
            new MessageDataAt(30001), new MessageDataText(" 贴祝 "));
        await DispatchOnceAsync(dispatcher, congrat1);

        // User C triggers 贴祝 again on the SAME message -> ignored
        var congrat2 = CreateGroupQuoteMessage(
            sender, groupId: 10001, senderId: 20003, msgId: 6003, quoteId: quoteId,
            new MessageDataText("贴祝"));
        await DispatchOnceAsync(dispatcher, congrat2);

        Assert.Multiple(() =>
        {
            Assert.That(driver.EmojiCalls, Is.EqualTo(new[]
            {
                (quoteId, QuoteEmojiReact.LaughEmojiId, true),
                (quoteId, QuoteEmojiReact.CongratEmojiId, true)
            }));
            Assert.That(queue.SendQueue.Reader.TryRead(out var _), Is.False);
        });
    }

    [Test]
    public void StrictTrigger_RejectsNonExactText_Media_MissingQuote_AndPrivateChat()
    {
        var queue = new MessageQueueProvider();
        var sender = new MessageSenderProvider(queue);

        var cases = new[]
        {
            CreateGroupQuoteMessage(sender, 10001, 20001, 1, 4001, new MessageDataText("贴她")),
            CreateGroupQuoteMessage(sender, 10001, 20001, 2, 4001, new MessageDataText("贴它")),
            CreateGroupQuoteMessage(sender, 10001, 20001, 3, 4001, new MessageDataText("快贴他")),
            CreateGroupQuoteMessage(sender, 10001, 20001, 7, 4001, new MessageDataText("祝他")),
            CreateGroupQuoteMessage(sender, 10001, 20001, 8, 4001, new MessageDataText("贴祝他")),
            CreateGroupQuoteMessage(sender, 10001, 20001, 4, 4001, new MessageDataText("贴他"), MessageDataImage.FromBase64("AAAA")),
            CreateGroupQuoteMessage(sender, 10001, 20001, 5, null, new MessageDataText("贴他")),
            CreateGroupQuoteMessage(sender, 10001, 20001, 9, null, new MessageDataText("贴祝")),
            new Message(new MessageChain(
                new MessageDataId(6, 0),
                new MessageDataOneBotSegment("reply", new Dictionary<string, object?> { ["id"] = "4001" }, MessageDataType.Quote),
                new MessageDataText("贴他")), sender)
            {
                Type = MessageType.FriendMessage,
                Sender = new SenderInfo(20001, "member")
            }
        };

        foreach (var msg in cases)
        {
            Assert.That(QuoteEmojiReact.IsExactQuoteTrigger(msg), Is.False, $"Should reject: {msg.MessageChain?.Text}");
        }
    }

    [Test]
    public void State_EnforcesPerUserCooldownAcrossDifferentTargets_AndOneTimePerTarget()
    {
        var clock = new FakeClock(new DateTimeOffset(2026, 12, 18, 0, 0, 0, TimeSpan.Zero));
        var state = new QuoteEmojiReactState(clock, TimeSpan.FromSeconds(5), maxReactedTargets: 16);

        Assert.That(state.TryAcquire(10001, 4001, 20001), Is.True);
        // Same target from another user is permanently locked (until eviction)
        Assert.That(state.TryAcquire(10001, 4001, 20002), Is.False);
        // Same user on different target within 5s is throttled
        Assert.That(state.TryAcquire(10001, 4002, 20001), Is.False);
        // Different user on different target is allowed immediately
        Assert.That(state.TryAcquire(10001, 4002, 20002), Is.True);
        // After 5s, first user can trigger on a new target
        clock.Advance(TimeSpan.FromSeconds(5));
        Assert.That(state.TryAcquire(10001, 4003, 20001), Is.True);
        // Even after cooldown, already-reacted target remains locked
        Assert.That(state.TryAcquire(10001, 4001, 20001), Is.False);
    }

    [Test]
    public async Task NegativeNapCatQuoteMessageId_AndZeroWidthChars_TriggerAndReactOnce()
    {
        var (sp, queue, sender, driver, dispatcher) = CreateDispatcher(new QuoteEmojiReact());
        await using var _ = sp;

        const long negativeQuoteId = -1428910324;
        var msg = CreateGroupQuoteMessage(
            sender, groupId: 10001, senderId: 20001, msgId: -987654321, quoteId: negativeQuoteId,
            new MessageDataAt(30001), new MessageDataText("\u200B 贴他 "));

        var state = await DispatchOnceAsync(dispatcher, msg);

        Assert.Multiple(() =>
        {
            Assert.That(state, Is.EqualTo(MarisaPluginTaskState.CompletedTask));
            Assert.That(driver.EmojiCalls, Is.EqualTo(new[] { (negativeQuoteId, QuoteEmojiReact.LaughEmojiId, true) }));
            Assert.That(queue.SendQueue.Reader.TryRead(out var _), Is.False);
        });
    }

    [Test]
    public async Task QuotingBotSessionMessageWithExactTrigger_InterceptsBeforeMarisaChat()
    {
        var (sp, queue, sender, driver, dispatcher) = CreateDispatcher(new MarisaChat(), new QuoteEmojiReact());
        await using var _ = sp;

        const long groupId = 10001;
        const long botMsgId = -88888;
        var msg = CreateGroupQuoteMessage(
            sender, groupId, senderId: 20001, msgId: 9001, quoteId: botMsgId,
            new MessageDataAt(99999), new MessageDataText("贴他"));

        var matches = dispatcher.Dispatch(msg).ToList();
        Assert.That(matches, Is.Not.Empty);
        Assert.That(matches[0].Plugin, Is.InstanceOf<QuoteEmojiReact>(), "QuoteEmojiReact must run before MarisaChat");

        var state = await DispatchOnceAsync(dispatcher, msg);

        Assert.Multiple(() =>
        {
            Assert.That(state, Is.EqualTo(MarisaPluginTaskState.CompletedTask));
            Assert.That(driver.EmojiCalls, Is.EqualTo(new[] { (botMsgId, QuoteEmojiReact.LaughEmojiId, true) }));
            Assert.That(queue.SendQueue.Reader.TryRead(out var _), Is.False, "MarisaChat must not reply when QuoteEmojiReact intercepts");
        });
    }
}
