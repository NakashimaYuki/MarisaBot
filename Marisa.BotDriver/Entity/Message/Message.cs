using Marisa.BotDriver.DI.Message;
using Marisa.BotDriver.Entity.MessageData;
using Marisa.BotDriver.Entity.MessageSender;

namespace Marisa.BotDriver.Entity.Message;

public record Message
{
    public const string DefaultAckEmojiId = BotDriver.DefaultAckEmojiId;

    private readonly MessageSenderProvider _sender;

    public readonly MessageChain? MessageChain;

    public ReadOnlyMemory<char> Command;
    // Info
    public GroupInfo? GroupInfo;
    public SenderInfo Sender = new(-1, "");

    // Control
    public MessageType Type;

    private Message(ReadOnlyMemory<char> command)
    {
        Command = command;
        _sender = null!;
    }

    public Message(MessageChain chain, MessageSenderProvider sender) : this(chain.Text.Trim().AsMemory())
    {
        MessageChain = chain;
        _sender      = sender;
    }

    public Message(MessageSenderProvider sender, params MessageData.MessageData[] md)
        : this(new MessageChain(md), sender)
    {
    }

    public MessageDataId MessageId =>
        (MessageChain?.Messages.FirstOrDefault(m => m.Type == MessageDataType.Id) as MessageDataId)!;

    public long? QuoteId
    {
        get
        {
            var quote = MessageChain?.Messages.FirstOrDefault(m => m.Type == MessageDataType.Quote) as MessageDataOneBotSegment;
            if (quote is null || !quote.Data.TryGetValue("id", out var raw) || raw is null) return null;

            return raw switch
            {
                long l => l,
                int i => i,
                string s when long.TryParse(s, out var parsed) => parsed,
                _ => long.TryParse(raw.ToString(), out var fallback) ? fallback : null
            };
        }
    }

    public string? ForwardId
    {
        get
        {
            var forward = MessageChain?.Messages.FirstOrDefault(m => m.Type == MessageDataType.Forward) as MessageDataOneBotSegment;
            if (forward is null) return null;

            if (forward.Data.TryGetValue("id", out var raw) && raw is not null)
            {
                var id = raw.ToString();
                if (!string.IsNullOrWhiteSpace(id)) return id;
            }

            return null;
        }
    }

    /// <summary>
    ///     消息在哪，群或者私聊
    /// </summary>
    public long Location => Type switch
    {
        MessageType.GroupMessage    => GroupInfo!.Id,
        MessageType.FriendMessage   => Sender.Id,
        MessageType.TempMessage     => Sender.Id,
        MessageType.StrangerMessage => Sender.Id,
        _                           => throw new ArgumentOutOfRangeException()
    };

    /// <summary>
    ///     判断消息是否 AT 某人
    /// </summary>
    /// <param name="target"></param>
    /// <returns></returns>
    public bool IsAt(long target)
    {
        return MessageChain?.Messages.Any(m => m.Type == MessageDataType.At && (m as MessageDataAt)!.Target == target) ?? false;
    }

    public IEnumerable<long> At()
    {
        return MessageChain?.Messages
            .Where(m => m.Type == MessageDataType.At)
            .Select(m => (m as MessageDataAt)!.Target)
            ?? [];
    }

    /// <summary>
    ///     获取消息中除 Bot 自身外的所有 @ 目标 QQ（去重保序）。
    /// </summary>
    public IReadOnlyList<long> EffectiveAtTargets(long botQq)
    {
        return MessageChain?.EffectiveAtTargets(botQq) ?? [];
    }

    /// <summary>
    ///     判断是否是纯文本消息
    /// </summary>
    /// <returns></returns>
    public bool IsPlainText()
    {
        return MessageChain!.Messages.All(m => m.Type is MessageDataType.Text or MessageDataType.Id) && // 确保所有消息都是纯文本
               MessageChain!.Messages.Any(m => m.Type == MessageDataType.Text);                         // 确保至少存在一条数据
    }

    public override string ToString()
    {
        return GroupInfo == null
            ? $"[{Type}] {Sender.Name} ({Sender.Id}) => {MessageChain}"
            : $"[{Type}] {Sender.Name} ({Sender.Id}) -> {GroupInfo?.Name ?? "Unknown"} ({GroupInfo?.Id ?? 0}) => {MessageChain}";
    }

    #region Reply

    /// <summary>
    ///     通过接收到的消息发送复杂消息到接收处
    /// </summary>
    public void Reply(MessageChain message, bool quote = true)
    {
        _sender.Reply(message, this, quote && MessageChain!.CanBeReferenced).Wait();
    }

    public void Reply(MessageData.MessageData message, bool quote = true)
    {
        _sender.Reply(message, this, quote && MessageChain!.CanBeReferenced).Wait();
    }

    public void Reply(params MessageData.MessageData[] messages)
    {
        _sender.Reply(new MessageChain(messages), this, MessageChain!.CanBeReferenced).Wait();
    }

    public void Send(params MessageData.MessageData[] messages)
    {
        _sender.Reply(new MessageChain(messages), this, false).Wait();
    }

    /// <summary>
    ///     通过接收到的消息发送纯文本消息到接收处
    /// </summary>
    public void Reply(string text, bool quote = true)
    {
        Reply(MessageChain.FromText(text), quote);
    }

    public Task<long?> ReplyWithIdAsync(MessageChain message, bool quote = true)
    {
        return _sender.ReplyWithIdAsync(message, this, quote && MessageChain!.CanBeReferenced);
    }

    public Task<long?> ReplyWithIdAsync(string text, bool quote = true)
    {
        return _sender.ReplyWithIdAsync(text, this, quote && MessageChain!.CanBeReferenced);
    }

    /// <summary>
    ///     对群聊消息贴/取消回应表情（NapCat set_msg_emoji_like）。
    ///     私聊或无有效 message_id 时自动跳过；内部静默消化一切异常，绝不阻断主流程。
    /// </summary>
    public Task ReactEmojiAsync(string emojiId = DefaultAckEmojiId, bool set = true, CancellationToken cancellationToken = default)
        => ReactEmojiToMessageAsync(TryGetMessageId(), emojiId, set, cancellationToken);

    /// <summary>
    ///     对指定群聊消息 ID 贴/取消回应表情（NapCat set_msg_emoji_like）。
    ///     私聊或目标消息 ID 无效时自动跳过；内部静默消化一切异常，绝不阻断主流程。
    /// </summary>
    public async Task ReactEmojiToMessageAsync(long targetMessageId, string emojiId = DefaultAckEmojiId, bool set = true, CancellationToken cancellationToken = default)
    {
        if (Type != MessageType.GroupMessage || _sender is null || targetMessageId == 0 || string.IsNullOrWhiteSpace(emojiId))
        {
            return;
        }

        try
        {
            await _sender.SetMessageEmojiLikeAsync(targetMessageId, emojiId, set, cancellationToken);
        }
        catch
        {
            // 静默兜底
        }
    }

    /// <summary>
    ///     延迟贴「已收到」回应表情：超过 <paramref name="delayMs"/> 毫秒仍未 Dispose 时贴表情；
    ///     在延迟到期前 Dispose 则取消发送，绝不抛异常。
    /// </summary>
    public IDisposable BeginDelayedAckReaction(int delayMs = 1500, string emojiId = DefaultAckEmojiId, bool removeOnDispose = false)
    {
        if (Type != MessageType.GroupMessage || _sender is null || string.IsNullOrWhiteSpace(emojiId) || TryGetMessageId() == 0)
        {
            return NoOpDisposable.Instance;
        }

        return new DelayedEmojiReactionScope(this, Math.Max(0, delayMs), emojiId, removeOnDispose);
    }

    private long TryGetMessageId()
    {
        return (MessageChain?.Messages.FirstOrDefault(m => m.Type == MessageDataType.Id) as MessageDataId)?.Id ?? 0;
    }

    private sealed class NoOpDisposable : IDisposable
    {
        public static readonly NoOpDisposable Instance = new();
        public void Dispose() { }
    }

    private sealed class DelayedEmojiReactionScope : IDisposable
    {
        private readonly Message _message;
        private readonly string _emojiId;
        private readonly bool _removeOnDispose;
        private readonly CancellationTokenSource _cts = new();
        private int _disposed;
        private int _reacted;

        public DelayedEmojiReactionScope(Message message, int delayMs, string emojiId, bool removeOnDispose)
        {
            _message = message;
            _emojiId = emojiId;
            _removeOnDispose = removeOnDispose;

            _ = RunAsync(delayMs);
        }

        private async Task RunAsync(int delayMs)
        {
            try
            {
                if (delayMs > 0)
                {
                    await Task.Delay(delayMs, _cts.Token);
                }

                if (Volatile.Read(ref _disposed) != 0 || _cts.IsCancellationRequested)
                {
                    return;
                }

                if (Interlocked.CompareExchange(ref _reacted, 1, 0) == 0)
                {
                    await _message.ReactEmojiAsync(_emojiId, set: true, _cts.Token);
                }
            }
            catch
            {
                // 取消或发送异常全部静默消化
            }
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
            {
                return;
            }

            try
            {
                _cts.Cancel();
            }
            catch
            {
            }
            finally
            {
                _cts.Dispose();
            }

            if (_removeOnDispose && Volatile.Read(ref _reacted) != 0)
            {
                _ = _message.ReactEmojiAsync(_emojiId, set: false);
            }
        }
    }

    #endregion
}
