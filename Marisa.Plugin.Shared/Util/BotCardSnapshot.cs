namespace Marisa.Plugin.Shared.Util;

/// <summary>
///     Identifies the kind of rendered card / structured bot output captured for follow-up quote/chat inspection.
/// </summary>
public enum BotCardKind
{
    MaiMaiB50,
    MaiMaiTrueBreak50,
    MaiMaiSessionReport,
    MaiMaiVersus,
    MaiMaiKadai,
    MaiMaiPlate,
    MaiMaiValueAnalysis,
    MaiMaiChartGuide,
    ChunithmB50,
    ChunithmOp,
    ChunithmVersus,
    ChunithmSummary
}

/// <summary>
///     Compact, LLM-friendly structured snapshot of a bot card reply.
/// </summary>
public sealed record BotCardSnapshot(
    BotCardKind Kind,
    string Game,
    long? OwnerQq,
    string OwnerName,
    string Title,
    string StructuredSummary,
    DateTimeOffset CapturedAtUtc,
    IReadOnlyDictionary<string, string>? ExtraData = null,
    object? Payload = null);

/// <summary>
///     Thread-safe in-memory TTL + LRU cache mapping <c>(Location, BotMessageId)</c> to <see cref="BotCardSnapshot" />,
///     plus reverse session reply linking (<c>(Location, SessionReplyMessageId) -&gt; BotCardSnapshot</c>).
/// </summary>
public sealed class BotCardSnapshotStore
{
    public const int DefaultMaxSummaryChars = 4096;
    public const int DefaultMaxEntries = 300;
    public const int DefaultMaxReplyLinks = 600;
    public static readonly TimeSpan DefaultTtl = TimeSpan.FromDays(7);

    public static BotCardSnapshotStore Default { get; } = new();

    private readonly TimeProvider _timeProvider;
    private readonly TimeSpan _ttl;
    private readonly int _maxEntries;
    private readonly int _maxReplyLinks;
    private readonly int _maxSummaryChars;

    private readonly object _gate = new();
    private readonly Dictionary<(long Location, long MessageId), CacheEntry> _entries = new();
    private readonly LinkedList<(long Location, long MessageId)> _lruOrder = new();
    private readonly Dictionary<(long Location, long MessageId), ReplyLinkEntry> _replyLinks = new();
    private readonly LinkedList<(long Location, long MessageId)> _replyLinkOrder = new();

    private sealed class CacheEntry(
        BotCardSnapshot snapshot,
        DateTimeOffset recordedAtUtc,
        LinkedListNode<(long Location, long MessageId)> node)
    {
        public BotCardSnapshot Snapshot { get; set; } = snapshot;
        public DateTimeOffset RecordedAtUtc { get; set; } = recordedAtUtc;
        public LinkedListNode<(long Location, long MessageId)> Node { get; } = node;
    }

    private sealed class ReplyLinkEntry(
        BotCardSnapshot snapshot,
        DateTimeOffset linkedAtUtc,
        LinkedListNode<(long Location, long MessageId)> node)
    {
        public BotCardSnapshot Snapshot { get; set; } = snapshot;
        public DateTimeOffset LinkedAtUtc { get; set; } = linkedAtUtc;
        public LinkedListNode<(long Location, long MessageId)> Node { get; } = node;
    }

    public BotCardSnapshotStore(
        TimeProvider? timeProvider = null,
        TimeSpan? ttl = null,
        int maxEntries = DefaultMaxEntries,
        int maxReplyLinks = DefaultMaxReplyLinks,
        int maxSummaryChars = DefaultMaxSummaryChars)
    {
        _timeProvider = timeProvider ?? TimeProvider.System;
        _ttl = ttl ?? DefaultTtl;
        _maxEntries = Math.Max(1, maxEntries);
        _maxReplyLinks = Math.Max(1, maxReplyLinks);
        _maxSummaryChars = Math.Max(64, maxSummaryChars);
    }

    public int Count
    {
        get
        {
            lock (_gate) return _entries.Count;
        }
    }

    public int ReplyLinkCount
    {
        get
        {
            lock (_gate) return _replyLinks.Count;
        }
    }

    public static string TruncateSummary(string? summary, int maxChars = DefaultMaxSummaryChars)
    {
        if (string.IsNullOrEmpty(summary)) return "";
        if (summary.Length <= maxChars) return summary;
        const string suffix = "…[truncated]";
        var take = Math.Max(0, maxChars - suffix.Length);
        return string.Concat(summary.AsSpan(0, take), suffix);
    }

    public void Record(long location, long botMessageId, BotCardSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        var now = _timeProvider.GetUtcNow();
        var normalized = NormalizeSnapshot(snapshot, now);
        var key = (location, botMessageId);

        lock (_gate)
        {
            if (_entries.TryGetValue(key, out var existing))
            {
                existing.Snapshot = normalized;
                existing.RecordedAtUtc = now;
                MoveToBackLocked(_lruOrder, existing.Node);
            }
            else
            {
                var node = _lruOrder.AddLast(key);
                _entries[key] = new CacheEntry(normalized, now, node);
            }

            PruneEntriesLocked(now);
        }
    }

    /// <summary>
    ///     Looks up a card snapshot by <c>(location, messageId)</c>, checking direct card records first
    ///     and then linked session replies.
    /// </summary>
    public bool TryGet(long location, long botMessageId, out BotCardSnapshot snapshot)
    {
        var now = _timeProvider.GetUtcNow();
        var key = (location, botMessageId);

        lock (_gate)
        {
            if (TryGetDirectLocked(key, now, out snapshot))
            {
                return true;
            }

            if (TryGetByReplyLocked(key, now, out snapshot))
            {
                return true;
            }

            snapshot = null!;
            return false;
        }
    }

    /// <summary>
    ///     Looks up only direct card records (ignoring session reply links).
    /// </summary>
    public bool TryGetDirect(long location, long botMessageId, out BotCardSnapshot snapshot)
    {
        var now = _timeProvider.GetUtcNow();
        lock (_gate)
        {
            return TryGetDirectLocked((location, botMessageId), now, out snapshot);
        }
    }

    /// <summary>
    ///     Links a follow-up bot reply message ID to an existing parent card snapshot recorded under
    ///     <c>(location, parentBotMessageId)</c> (or itself linked to one).
    /// </summary>
    public bool LinkReplyToSnapshot(long location, long sessionReplyMessageId, long parentBotMessageId)
    {
        var now = _timeProvider.GetUtcNow();
        var parentKey = (location, parentBotMessageId);

        lock (_gate)
        {
            if (!TryGetDirectLocked(parentKey, now, out var parentSnapshot) &&
                !TryGetByReplyLocked(parentKey, now, out parentSnapshot))
            {
                return false;
            }

            LinkReplyLocked((location, sessionReplyMessageId), parentSnapshot, now);
            return true;
        }
    }

    /// <summary>
    ///     Links a follow-up bot reply message ID directly to a known <see cref="BotCardSnapshot" />.
    /// </summary>
    public void LinkReplyToSnapshot(long location, long sessionReplyMessageId, BotCardSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        var now = _timeProvider.GetUtcNow();
        var normalized = NormalizeSnapshot(snapshot, now);

        lock (_gate)
        {
            LinkReplyLocked((location, sessionReplyMessageId), normalized, now);
        }
    }

    public bool TryGetByReply(long location, long sessionReplyMessageId, out BotCardSnapshot snapshot)
    {
        var now = _timeProvider.GetUtcNow();
        lock (_gate)
        {
            return TryGetByReplyLocked((location, sessionReplyMessageId), now, out snapshot);
        }
    }

    public bool Remove(long location, long botMessageId)
    {
        var key = (location, botMessageId);
        lock (_gate)
        {
            var removed = false;
            if (_entries.Remove(key, out var entry))
            {
                _lruOrder.Remove(entry.Node);
                removed = true;
            }

            if (_replyLinks.Remove(key, out var link))
            {
                _replyLinkOrder.Remove(link.Node);
                removed = true;
            }

            return removed;
        }
    }

    public void Clear()
    {
        lock (_gate)
        {
            _entries.Clear();
            _lruOrder.Clear();
            _replyLinks.Clear();
            _replyLinkOrder.Clear();
        }
    }

    private BotCardSnapshot NormalizeSnapshot(BotCardSnapshot snapshot, DateTimeOffset now)
    {
        var capturedAt = snapshot.CapturedAtUtc == default ? now : snapshot.CapturedAtUtc.ToUniversalTime();
        var summary = TruncateSummary(snapshot.StructuredSummary, _maxSummaryChars);

        if (capturedAt == snapshot.CapturedAtUtc && ReferenceEquals(summary, snapshot.StructuredSummary))
        {
            return snapshot;
        }

        return snapshot with
        {
            CapturedAtUtc = capturedAt,
            StructuredSummary = summary
        };
    }

    private bool TryGetDirectLocked((long Location, long MessageId) key, DateTimeOffset now, out BotCardSnapshot snapshot)
    {
        if (!_entries.TryGetValue(key, out var entry))
        {
            snapshot = null!;
            return false;
        }

        if (IsExpired(entry.RecordedAtUtc, entry.Snapshot.CapturedAtUtc, now))
        {
            _entries.Remove(key);
            _lruOrder.Remove(entry.Node);
            snapshot = null!;
            return false;
        }

        MoveToBackLocked(_lruOrder, entry.Node);
        snapshot = entry.Snapshot;
        return true;
    }

    private bool TryGetByReplyLocked((long Location, long MessageId) key, DateTimeOffset now, out BotCardSnapshot snapshot)
    {
        if (!_replyLinks.TryGetValue(key, out var link))
        {
            snapshot = null!;
            return false;
        }

        if (IsExpired(link.LinkedAtUtc, link.Snapshot.CapturedAtUtc, now))
        {
            _replyLinks.Remove(key);
            _replyLinkOrder.Remove(link.Node);
            snapshot = null!;
            return false;
        }

        MoveToBackLocked(_replyLinkOrder, link.Node);
        snapshot = link.Snapshot;
        return true;
    }

    private void LinkReplyLocked((long Location, long MessageId) replyKey, BotCardSnapshot snapshot, DateTimeOffset now)
    {
        if (_replyLinks.TryGetValue(replyKey, out var existing))
        {
            existing.Snapshot = snapshot;
            existing.LinkedAtUtc = now;
            MoveToBackLocked(_replyLinkOrder, existing.Node);
        }
        else
        {
            var node = _replyLinkOrder.AddLast(replyKey);
            _replyLinks[replyKey] = new ReplyLinkEntry(snapshot, now, node);
        }

        PruneReplyLinksLocked(now);
    }

    private bool IsExpired(DateTimeOffset recordedAtUtc, DateTimeOffset capturedAtUtc, DateTimeOffset now) =>
        now - recordedAtUtc > _ttl || now - capturedAtUtc > _ttl;

    private void PruneEntriesLocked(DateTimeOffset now)
    {
        var node = _lruOrder.First;
        while (node is not null)
        {
            var next = node.Next;
            var key = node.Value;
            if (_entries.TryGetValue(key, out var entry) && IsExpired(entry.RecordedAtUtc, entry.Snapshot.CapturedAtUtc, now))
            {
                _entries.Remove(key);
                _lruOrder.Remove(node);
            }
            node = next;
        }

        while (_entries.Count > _maxEntries && _lruOrder.First is { } oldest)
        {
            _entries.Remove(oldest.Value);
            _lruOrder.RemoveFirst();
        }
    }

    private void PruneReplyLinksLocked(DateTimeOffset now)
    {
        var node = _replyLinkOrder.First;
        while (node is not null)
        {
            var next = node.Next;
            var key = node.Value;
            if (_replyLinks.TryGetValue(key, out var link) && IsExpired(link.LinkedAtUtc, link.Snapshot.CapturedAtUtc, now))
            {
                _replyLinks.Remove(key);
                _replyLinkOrder.Remove(node);
            }
            node = next;
        }

        while (_replyLinks.Count > _maxReplyLinks && _replyLinkOrder.First is { } oldest)
        {
            _replyLinks.Remove(oldest.Value);
            _replyLinkOrder.RemoveFirst();
        }
    }

    private static void MoveToBackLocked(
        LinkedList<(long Location, long MessageId)> list,
        LinkedListNode<(long Location, long MessageId)> node)
    {
        if (ReferenceEquals(list.Last, node)) return;
        list.Remove(node);
        list.AddLast(node);
    }
}
