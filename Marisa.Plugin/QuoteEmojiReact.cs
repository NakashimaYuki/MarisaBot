using System.Text;
using NLog;

namespace Marisa.Plugin;

public sealed class QuoteEmojiReactState(
    TimeProvider? timeProvider = null,
    TimeSpan? userCooldown = null,
    int maxReactedTargets = 2000)
{
    private readonly TimeProvider _timeProvider = timeProvider ?? TimeProvider.System;
    private readonly TimeSpan _userCooldown = userCooldown ?? TimeSpan.FromSeconds(5);
    private readonly int _maxReactedTargets = Math.Max(16, maxReactedTargets);
    private readonly object _gate = new();
    private readonly HashSet<(long GroupId, long QuoteMessageId, string EmojiId)> _reactedTargets = [];
    private readonly Queue<(long GroupId, long QuoteMessageId, string EmojiId)> _reactedOrder = new();
    private readonly Dictionary<long, DateTimeOffset> _userLastTriggerUtc = new();

    public bool TryAcquire(long groupId, long quoteMessageId, long userId, string emojiId = QuoteEmojiReact.LaughEmojiId)
    {
        if (groupId <= 0 || quoteMessageId == 0 || string.IsNullOrWhiteSpace(emojiId))
        {
            return false;
        }

        var key = (groupId, quoteMessageId, emojiId);
        var now = _timeProvider.GetUtcNow();

        lock (_gate)
        {
            if (_reactedTargets.Contains(key))
            {
                return false;
            }

            if (userId > 0 && _userCooldown > TimeSpan.Zero &&
                _userLastTriggerUtc.TryGetValue(userId, out var last) &&
                now - last < _userCooldown)
            {
                return false;
            }

            _reactedTargets.Add(key);
            _reactedOrder.Enqueue(key);
            while (_reactedOrder.Count > _maxReactedTargets)
            {
                var evicted = _reactedOrder.Dequeue();
                _reactedTargets.Remove(evicted);
            }

            if (userId > 0)
            {
                _userLastTriggerUtc[userId] = now;
                if (_userLastTriggerUtc.Count > 1024)
                {
                    PruneCooldownsLocked(now);
                }
            }

            return true;
        }
    }

    public void Clear()
    {
        lock (_gate)
        {
            _reactedTargets.Clear();
            _reactedOrder.Clear();
            _userLastTriggerUtc.Clear();
        }
    }

    private void PruneCooldownsLocked(DateTimeOffset now)
    {
        var cutoff = now - (_userCooldown > TimeSpan.Zero ? _userCooldown : TimeSpan.FromMinutes(1));
        var stale = _userLastTriggerUtc.Where(kv => kv.Value < cutoff).Select(kv => kv.Key).ToList();
        foreach (var uid in stale)
        {
            _userLastTriggerUtc.Remove(uid);
        }
    }
}

[MarisaPlugin(-5)]
[MarisaPluginDoc("群聊引用任意消息回复「贴他」首贴 /太好笑、回复「贴祝」首贴 ㊗️（每条消息每种表情仅贴一次）")]
[MarisaPluginTrigger(nameof(MarisaPluginTrigger.AlwaysTrueTrigger))]
public class QuoteEmojiReact : MarisaPluginBase
{
    public const string TriggerWord = "贴他";
    public const string LaughEmojiId = "387";
    public const string CongratTriggerWord = "贴祝";
    public const string CongratEmojiId = "12951";

    private static readonly Dictionary<string, string> TriggerEmojiMap = new(StringComparer.Ordinal)
    {
        [TriggerWord]        = LaughEmojiId,
        [CongratTriggerWord] = CongratEmojiId
    };

    private static readonly Logger Logger = LogManager.GetCurrentClassLogger();
    public static readonly QuoteEmojiReactState State = new();

    public static bool IsQuoteReactTrigger(Message message, IServiceProvider serviceProvider)
        => IsExactQuoteTrigger(message);

    public static bool IsExactQuoteTrigger(Message message)
        => TryResolveTriggerEmoji(message, out _, out _);

    public static bool TryResolveTriggerEmoji(Message message, out long quoteId, out string emojiId)
    {
        quoteId = 0;
        emojiId = string.Empty;

        if (message.Type != MessageType.GroupMessage)
        {
            return false;
        }

        if (message.QuoteId is not { } parsedQuoteId || parsedQuoteId == 0)
        {
            return false;
        }

        if (message.MessageChain is null)
        {
            return false;
        }

        var textBuilder = new StringBuilder();
        foreach (var segment in message.MessageChain.Messages)
        {
            switch (segment.Type)
            {
                case MessageDataType.Id:
                case MessageDataType.Quote:
                case MessageDataType.At:
                    continue;
                case MessageDataType.Text when segment is MessageDataText text:
                    textBuilder.Append(text.Text);
                    break;
                default:
                    return false;
            }
        }

        var normalized = NormalizeTriggerText(textBuilder.ToString());
        if (!TriggerEmojiMap.TryGetValue(normalized, out var mappedEmoji))
        {
            return false;
        }

        quoteId = parsedQuoteId;
        emojiId = mappedEmoji;
        return true;
    }

    private static string NormalizeTriggerText(string raw)
    {
        if (string.IsNullOrEmpty(raw)) return string.Empty;
        var sb = new StringBuilder(raw.Length);
        foreach (var ch in raw)
        {
            if (char.IsWhiteSpace(ch) || ch is '\u200B' or '\u200C' or '\u200D' or '\u2060' or '\uFEFF')
            {
                continue;
            }
            sb.Append(ch);
        }
        return sb.ToString();
    }

    [MarisaPluginTrigger(typeof(QuoteEmojiReact), nameof(IsQuoteReactTrigger), MessageType.GroupMessage)]
    private async Task<MarisaPluginTaskState> Handler(Message message)
    {
        var groupId = message.GroupInfo?.Id ?? 0;
        if (TryResolveTriggerEmoji(message, out var quoteId, out var emojiId))
        {
            if (State.TryAcquire(groupId, quoteId, message.Sender.Id, emojiId))
            {
                Logger.Debug("QuoteEmojiReact: applying emoji {0} to quoteId={1}", emojiId, quoteId);
                await message.ReactEmojiToMessageAsync(quoteId, emojiId, set: true);
            }
            else
            {
                Logger.Debug("QuoteEmojiReact: skipped emoji {0} for quoteId={1} (already reacted or user cooldown)", emojiId, quoteId);
            }
        }

        return MarisaPluginTaskState.CompletedTask;
    }
}
