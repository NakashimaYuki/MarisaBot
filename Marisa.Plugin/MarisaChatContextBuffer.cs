using System.Text;
using Marisa.Plugin.Shared.Util;

namespace Marisa.Plugin;

public sealed class MarisaChatContextBuffer(
    TimeProvider? timeProvider = null,
    int maxEntriesPerLocation = 50,
    TimeSpan? retention = null)
{
    public sealed record Entry(
        long MessageId,
        long Location,
        long SenderId,
        string SenderName,
        bool IsBot,
        string Text,
        IReadOnlyList<MessageDataImage> Images,
        long? QuoteId,
        DateTimeOffset Timestamp,
        string? ForwardId = null);

    public sealed record RecentImage(
        string SenderName,
        DateTimeOffset Timestamp,
        MessageDataImage Image);

    private readonly TimeProvider _timeProvider = timeProvider ?? TimeProvider.System;
    private readonly TimeSpan _retention = retention ?? TimeSpan.FromMinutes(30);
    private readonly object _gate = new();
    private readonly Dictionary<long, LinkedList<Entry>> _byLocation = new();

    public void Add(Entry entry)
    {
        lock (_gate)
        {
            if (!_byLocation.TryGetValue(entry.Location, out var list))
            {
                list = new LinkedList<Entry>();
                _byLocation[entry.Location] = list;
            }

            if (entry.MessageId != 0)
            {
                for (var node = list.Last; node is not null; node = node.Previous)
                {
                    if (node.Value.MessageId == entry.MessageId) return;
                }
            }

            list.AddLast(entry);
            PruneLocked(list, _timeProvider.GetUtcNow());
        }
    }

    public bool TryGet(long location, long messageId, out Entry entry)
    {
        lock (_gate)
        {
            if (_byLocation.TryGetValue(location, out var list))
            {
                PruneLocked(list, _timeProvider.GetUtcNow());
                for (var node = list.Last; node is not null; node = node.Previous)
                {
                    if (node.Value.MessageId == messageId)
                    {
                        entry = node.Value;
                        return true;
                    }
                }
            }
        }

        entry = null!;
        return false;
    }

    public bool TryResolveSenderName(long location, long senderId, out string name)
    {
        if (senderId > 0)
        {
            lock (_gate)
            {
                if (_byLocation.TryGetValue(location, out var list))
                {
                    PruneLocked(list, _timeProvider.GetUtcNow());
                    for (var node = list.Last; node is not null; node = node.Previous)
                    {
                        var item = node.Value;
                        if (item.IsBot || item.SenderId != senderId) continue;
                        if (!string.IsNullOrWhiteSpace(item.SenderName))
                        {
                            name = item.SenderName.Trim();
                            return true;
                        }
                    }
                }
            }
        }

        name = string.Empty;
        return false;
    }

    public List<Entry> GetRecent(
        long location,
        int maxCount,
        TimeSpan window,
        long? excludeMessageId = null,
        DateTimeOffset? afterUtc = null)
    {
        var now = _timeProvider.GetUtcNow();
        var cutoff = now - window;
        var results = new List<Entry>();

        lock (_gate)
        {
            if (!_byLocation.TryGetValue(location, out var list)) return results;

            PruneLocked(list, now);
            for (var node = list.Last; node is not null && results.Count < maxCount; node = node.Previous)
            {
                var item = node.Value;
                if (item.Timestamp < cutoff) break;
                if (afterUtc is not null && item.Timestamp <= afterUtc.Value) break;
                if (excludeMessageId is not null && item.MessageId == excludeMessageId.Value) continue;
                results.Add(item);
            }
        }

        results.Reverse();
        return results;
    }

    public List<RecentImage> GetRecentNonStickerImages(
        long location,
        TimeSpan window,
        int maxImages,
        long? excludeMessageId = null,
        long? senderId = null)
    {
        var now = _timeProvider.GetUtcNow();
        var cutoff = now - window;
        var collected = new List<RecentImage>();

        lock (_gate)
        {
            if (!_byLocation.TryGetValue(location, out var list)) return collected;

            PruneLocked(list, now);
            for (var node = list.Last; node is not null && collected.Count < maxImages; node = node.Previous)
            {
                var item = node.Value;
                if (item.Timestamp < cutoff) break;
                if (excludeMessageId is not null && item.MessageId == excludeMessageId.Value) continue;
                if (senderId is not null && item.SenderId != senderId.Value) continue;
                if (item.Images.Count == 0) continue;

                for (var i = item.Images.Count - 1; i >= 0 && collected.Count < maxImages; i--)
                {
                    var img = item.Images[i];
                    if (ChatImageLoader.IsSticker(img)) continue;
                    collected.Add(new RecentImage(item.SenderName, item.Timestamp, img));
                }
            }
        }

        collected.Reverse();
        return collected;
    }

    public void Clear()
    {
        lock (_gate)
        {
            _byLocation.Clear();
        }
    }

    public static string FormatTranscript(IReadOnlyList<Entry> entries)
    {
        var sb = new StringBuilder();
        foreach (var entry in entries)
        {
            var localTime = entry.Timestamp.ToLocalTime().ToString("HH:mm");
            var name = string.IsNullOrWhiteSpace(entry.SenderName) ? entry.SenderId.ToString() : entry.SenderName;
            var body = FormatEntryContent(entry.Text, entry.Images, entry.ForwardId);
            if (string.IsNullOrEmpty(body)) continue;

            sb.Append(localTime).Append(' ').Append(name).Append(": ").AppendLine(body);
        }

        return sb.ToString().TrimEnd();
    }

    public static string FormatEntryContent(string text, IReadOnlyList<MessageDataImage> images, string? forwardId = null)
    {
        var parts = new List<string>(3);
        var trimmed = text.Trim();
        if (!string.IsNullOrEmpty(trimmed)) parts.Add(trimmed);

        if (images.Count > 0)
        {
            var imgTag = images.All(ChatImageLoader.IsSticker)
                ? "[表情]"
                : images.Count == 1 ? "[图片]" : $"[{images.Count}张图片]";
            parts.Add(imgTag);
        }

        if (!string.IsNullOrWhiteSpace(forwardId))
        {
            parts.Add("[合并转发]");
        }

        return string.Join(' ', parts);
    }

    private void PruneLocked(LinkedList<Entry> list, DateTimeOffset now)
    {
        var cutoff = now - _retention;
        while (list.First is not null && (list.Count > maxEntriesPerLocation || list.First.Value.Timestamp < cutoff))
        {
            list.RemoveFirst();
        }
    }
}
