using System.Collections.Concurrent;
using System.ComponentModel;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Marisa.BotDriver.DI;
using Marisa.BotDriver.DI.Message;
using Marisa.BotDriver.Entity.Message;
using Marisa.BotDriver.Entity.MessageData;
using Marisa.BotDriver.Entity.MessageSender;
using Marisa.BotDriver.Plugin;
using Marisa.Configuration;
using Microsoft.Extensions.DependencyInjection;
using NLog;

namespace Marisa.Backend.OneBot;

public class OneBotBackend : BotDriver.BotDriver
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = null
    };

    private readonly Logger _logger;
    private readonly DictionaryProvider _dict;
    private readonly OneBotConfiguration _config;
    private readonly ConcurrentDictionary<string, TaskCompletionSource<JsonElement>> _pendingActions = new();
    private readonly SemaphoreSlim _connectLock = new(1, 1);
    private readonly SemaphoreSlim _sendLock = new(1, 1);
    private readonly SemaphoreSlim _friendListLock = new(1, 1);
    private static readonly TimeSpan FriendListCacheTtl = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan FriendListMissRefreshInterval = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan FriendListStaleCutoff = TimeSpan.FromHours(1);
    private static readonly Regex AccessTokenQueryRegex = new(
        @"([?&]access_token=)([^&#]*)",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private readonly Uri _endpoint;
    private readonly string _redactedEndpoint;
    private HashSet<long> _friendIds = [];
    private DateTimeOffset _friendListUpdatedAt = DateTimeOffset.MinValue;
    private ClientWebSocket? _socket;
    private Task? _receiveTask;
    private long _echo;
    private long _selfId;

    public OneBotBackend(
        IServiceProvider serviceProvider,
        IEnumerable<MarisaPluginBase> pluginsAll,
        DictionaryProvider dict,
        MessageSenderProvider messageSenderProvider,
        MessageQueueProvider messageQueueProvider
    ) : base(serviceProvider, pluginsAll, dict, messageSenderProvider, messageQueueProvider)
    {
        _logger   = LogManager.GetCurrentClassLogger();
        _dict     = dict;
        _config   = ConfigurationManager.Configuration.OneBot;
        _endpoint = BuildEndpoint(string.IsNullOrWhiteSpace(_config.Endpoint) ? "ws://127.0.0.1:3001" : _config.Endpoint, _config.Token);
        _redactedEndpoint = RedactEndpoint(_endpoint);

        if (long.TryParse(_config.SelfId, out var selfId))
        {
            SetSelfId(selfId);
        }
    }

    public new static IServiceCollection Config(Type[] types)
    {
        var sc = BotDriver.BotDriver.Config(types);
        sc.AddScoped<BotDriver.BotDriver, OneBotBackend>();
        return sc;
    }

    protected override Task RecvMessage()
    {
        return _receiveTask ?? Task.CompletedTask;
    }

    protected override async Task SendMessage()
    {
        var taskList = new List<Task>();

        try
        {
            while (await MessageQueueProvider.SendQueue.Reader.WaitToReadAsync(ShutdownToken))
            {
                var s = await MessageQueueProvider.SendQueue.Reader.ReadAsync(ShutdownToken);

                taskList.Add(Task.Run(() => SendQueuedMessageSafely(s), ShutdownToken));

                if (taskList.Count < 100) continue;

                await Task.WhenAll(taskList);
                taskList.Clear();
            }
        }
        catch (OperationCanceledException) when (ShutdownToken.IsCancellationRequested)
        {
        }

        await Task.WhenAll(taskList);

        async Task SendQueuedMessageSafely(MessageToSend s)
        {
            long? sentId = null;
            try
            {
                sentId = s.Type switch
                {
                    MessageType.GroupMessage => await SendGroupMessage(s.MessageChain, s.ReceiverId, s.QuoteId),
                    MessageType.FriendMessage => await SendFriendMessage(s.MessageChain, s.ReceiverId, s.QuoteId),
                    MessageType.TempMessage => await SendTempMessage(s.MessageChain, s.ReceiverId, s.GroupId, s.QuoteId),
                    MessageType.StrangerMessage => await SendFriendMessage(s.MessageChain, s.ReceiverId, s.QuoteId),
                    _ => throw new InvalidEnumArgumentException()
                };
            }
            catch (OperationCanceledException) when (ShutdownToken.IsCancellationRequested)
            {
            }
            catch (Exception ex) when (IsUnavailableGroupFailure(s, ex))
            {
                _logger.Warn(ex, $"Skipped sending group message to unavailable group {s.ReceiverId}: {s.MessageChain}");
            }
            catch (Exception ex)
            {
                _logger.Error(ex, $"Failed to send {s.Type} to {DescribeTarget(s)}: {s.MessageChain}");
            }
            finally
            {
                s.SentMessageId?.TrySetResult(sentId);
            }
        }

        async Task<long?> SendGroupMessage(MessageChain message, long target, long? quote = null)
        {
            _logger.Info($"{target} <= {message}");
            var data = await SendAction("send_group_msg", new Dictionary<string, object?>
            {
                ["group_id"] = target.ToString(),
                ["message"] = ConstructSegments(quote, message)
            });
            var id = ReadLong(data, "message_id");
            return id != 0 ? id : null;
        }

        async Task<long?> SendFriendMessage(MessageChain message, long target, long? quote = null)
        {
            _logger.Info($"{target} <- {message}");
            var data = await SendAction("send_private_msg", new Dictionary<string, object?>
            {
                ["user_id"] = target.ToString(),
                ["message"] = ConstructSegments(quote, message)
            });
            var id = ReadLong(data, "message_id");
            return id != 0 ? id : null;
        }

        async Task<long?> SendTempMessage(MessageChain message, long target, long? groupId, long? quote = null)
        {
            _logger.Info($"{target} <-[temp:{groupId}] {message}");

            // OneBot keeps temporary sessions on send_private_msg with an optional group_id context.
            var parameters = new Dictionary<string, object?>
            {
                ["user_id"] = target.ToString(),
                ["message"] = ConstructSegments(quote, message)
            };

            if (groupId is not null)
            {
                parameters["group_id"] = groupId.Value.ToString();
            }

            var data = await SendAction("send_private_msg", parameters);
            var id = ReadLong(data, "message_id");
            return id != 0 ? id : null;
        }
    }

    private static bool IsUnavailableGroupFailure(MessageToSend s, Exception ex)
    {
        if (s.Type != MessageType.GroupMessage || ex is not InvalidOperationException)
        {
            return false;
        }

        return ex.Message.Contains("你已被移出该群", StringComparison.Ordinal) ||
               ex.Message.Contains("群聊不存在", StringComparison.Ordinal) ||
               ex.Message.Contains("\"result\": 110", StringComparison.Ordinal) ||
               ex.Message.Contains("\"result\":110", StringComparison.Ordinal);
    }

    private static string DescribeTarget(MessageToSend s)
    {
        return s.Type switch
        {
            MessageType.TempMessage => $"user {s.ReceiverId} (temp group {s.GroupId?.ToString() ?? "?"})",
            _ => s.ReceiverId.ToString()
        };
    }

    public override async Task Invoke()
    {
        await ConnectWithRetry();
        _receiveTask = Task.Run(ReceiveLoop, ShutdownToken);
        await InitializeSelfInfo();
        await base.Invoke();
    }

    public override async Task<Message?> GetMessageAsync(long messageId, CancellationToken cancellationToken = default)
    {
        try
        {
            var data = await SendAction("get_msg", new Dictionary<string, object?>
            {
                ["message_id"] = messageId.ToString()
            });
            return ConvertMessageEvent(data, isSentBySelf: true, ignoreUnknownSegments: true);
        }
        catch (Exception ex)
        {
            _logger.Warn("Failed to fetch message {0} via OneBot get_msg ({1}: {2})", messageId, ex.GetType().Name, ex.Message);
            return null;
        }
    }

    public override async Task<IReadOnlyList<ForwardedMessageNode>?> GetForwardMessagesAsync(string forwardId, CancellationToken cancellationToken = default)
    {
        try
        {
            var data = await SendAction("get_forward_msg", new Dictionary<string, object?>
            {
                ["id"] = forwardId
            });
            return ParseForwardMessages(data);
        }
        catch (Exception ex)
        {
            _logger.Warn("Failed to fetch forward message {0} via OneBot get_forward_msg ({1}: {2})", forwardId, ex.GetType().Name, ex.Message);
            return null;
        }
    }

    public override async Task<bool> IsFriendAsync(long userId, CancellationToken cancellationToken = default)
    {
        if (userId <= 0) return false;

        var friends = await GetFriendIdsAsync(forceRefresh: false, cancellationToken);
        if (friends.Contains(userId)) return true;

        var age = DateTimeOffset.UtcNow - _friendListUpdatedAt;
        if (_friendListUpdatedAt == DateTimeOffset.MinValue || age >= FriendListMissRefreshInterval)
        {
            friends = await GetFriendIdsAsync(forceRefresh: true, cancellationToken);
            return friends.Contains(userId);
        }

        return false;
    }

    public override async Task<IReadOnlySet<long>> GetFriendIdsAsync(bool forceRefresh = false, CancellationToken cancellationToken = default)
    {
        var now = DateTimeOffset.UtcNow;
        if (!forceRefresh && _friendListUpdatedAt != DateTimeOffset.MinValue && now - _friendListUpdatedAt < FriendListCacheTtl)
        {
            return _friendIds;
        }

        await _friendListLock.WaitAsync(cancellationToken);
        try
        {
            now = DateTimeOffset.UtcNow;
            if (!forceRefresh && _friendListUpdatedAt != DateTimeOffset.MinValue && now - _friendListUpdatedAt < FriendListCacheTtl)
            {
                return _friendIds;
            }

            var data = await SendAction("get_friend_list", new Dictionary<string, object?>());
            _friendIds = ParseFriendList(data);
            _friendListUpdatedAt = DateTimeOffset.UtcNow;
            return _friendIds;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested || ShutdownToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.Warn("Failed to refresh OneBot friend list ({0}: {1})", ex.GetType().Name, RedactTokenInText(ex.Message));
            if (_friendListUpdatedAt != DateTimeOffset.MinValue && DateTimeOffset.UtcNow - _friendListUpdatedAt < FriendListStaleCutoff)
            {
                return _friendIds;
            }

            return new HashSet<long>();
        }
        finally
        {
            _friendListLock.Release();
        }
    }

    public override async Task SetMessageEmojiLikeAsync(long messageId, string emojiId = DefaultAckEmojiId, bool set = true, CancellationToken cancellationToken = default)
    {
        if (messageId == 0 || string.IsNullOrWhiteSpace(emojiId)) return;

        try
        {
            await SendAction("set_msg_emoji_like", new Dictionary<string, object?>
            {
                ["message_id"] = messageId.ToString(),
                ["emoji_id"] = emojiId,
                ["set"] = set
            });
            _logger.Debug("set_msg_emoji_like succeeded for message {0} (emoji={1}, set={2})", messageId, emojiId, set);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested || ShutdownToken.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            _logger.Debug("Ignored set_msg_emoji_like failure for message {0} (emoji={1}, set={2}): {3}: {4}",
                messageId, emojiId, set, ex.GetType().Name, RedactTokenInText(ex.Message));
        }
    }

    public static HashSet<long> ParseFriendList(JsonElement data)
    {
        var result = new HashSet<long>();

        if (data.ValueKind == JsonValueKind.Array)
        {
            Collect(data, result);
            return result;
        }

        if (data.ValueKind == JsonValueKind.Object)
        {
            if (data.TryGetProperty("friends", out var friends) && friends.ValueKind == JsonValueKind.Array)
            {
                Collect(friends, result);
            }
            else if (data.TryGetProperty("list", out var list) && list.ValueKind == JsonValueKind.Array)
            {
                Collect(list, result);
            }
        }

        return result;

        static void Collect(JsonElement array, HashSet<long> target)
        {
            foreach (var item in array.EnumerateArray())
            {
                if (item.ValueKind == JsonValueKind.Object)
                {
                    var uid = ReadLong(item, "user_id");
                    if (uid > 0) target.Add(uid);
                }
                else if (item.ValueKind == JsonValueKind.Number && item.TryGetInt64(out var num) && num > 0)
                {
                    target.Add(num);
                }
                else if (item.ValueKind == JsonValueKind.String && long.TryParse(item.GetString(), out var parsed) && parsed > 0)
                {
                    target.Add(parsed);
                }
            }
        }
    }

    public static IReadOnlyList<ForwardedMessageNode> ParseForwardMessages(JsonElement data)
    {
        if (data.ValueKind == JsonValueKind.Array)
            return ParseForwardNodeArray(data);

        if (data.ValueKind != JsonValueKind.Object)
            return [];

        if (data.TryGetProperty("messages", out var messages) && messages.ValueKind == JsonValueKind.Array)
            return ParseForwardNodeArray(messages);

        if (data.TryGetProperty("message", out var messageArray) && messageArray.ValueKind == JsonValueKind.Array)
            return ParseForwardNodeArray(messageArray);

        return [];
    }

    private static List<ForwardedMessageNode> ParseForwardNodeArray(JsonElement array)
    {
        var result = new List<ForwardedMessageNode>();
        foreach (var item in array.EnumerateArray())
        {
            var parsed = ParseForwardNode(item);
            if (parsed is not null)
            {
                result.Add(parsed);
            }
        }

        return result;
    }

    private static ForwardedMessageNode? ParseForwardNode(JsonElement item)
    {
        if (item.ValueKind != JsonValueKind.Object) return null;

        var payload = ReadString(item, "type") == "node" &&
                      item.TryGetProperty("data", out var nodeData) &&
                      nodeData.ValueKind == JsonValueKind.Object
            ? nodeData
            : item;

        var sender = payload.TryGetProperty("sender", out var senderEl) && senderEl.ValueKind == JsonValueKind.Object
            ? senderEl
            : default;

        var senderId = ReadLong(payload, "user_id");
        if (senderId == 0) senderId = ReadLong(payload, "uin");
        if (senderId == 0 && sender.ValueKind == JsonValueKind.Object) senderId = ReadLong(sender, "user_id");

        var senderName = ReadNonWhiteSpaceString(payload, "nickname")
                         ?? ReadNonWhiteSpaceString(payload, "name")
                         ?? (sender.ValueKind == JsonValueKind.Object
                             ? ReadNonWhiteSpaceString(sender, "card") ?? ReadNonWhiteSpaceString(sender, "nickname")
                             : null)
                         ?? (senderId != 0 ? senderId.ToString() : "群友");

        var unixTime = ReadLong(payload, "time");
        DateTimeOffset? timestamp = unixTime > 0 ? DateTimeOffset.FromUnixTimeSeconds(unixTime) : null;

        var textParts = new List<string>();
        var images = new List<MessageDataImage>();
        var nestedIds = new List<string>();
        var inlineNested = new List<ForwardedMessageNode>();

        JsonElement content = default;
        if (payload.TryGetProperty("content", out var contentProp))
            content = contentProp;
        else if (payload.TryGetProperty("message", out var messageProp))
            content = messageProp;

        if (content.ValueKind == JsonValueKind.String)
        {
            var s = content.GetString();
            if (!string.IsNullOrWhiteSpace(s)) textParts.Add(s.Trim());
        }
        else if (content.ValueKind == JsonValueKind.Array)
        {
            foreach (var seg in content.EnumerateArray())
            {
                if (seg.ValueKind != JsonValueKind.Object) continue;
                var segType = ReadString(seg, "type");
                var segData = seg.TryGetProperty("data", out var sd) && sd.ValueKind == JsonValueKind.Object ? sd : default;

                switch (segType)
                {
                    case "text":
                    {
                        var t = ReadString(segData, "text");
                        if (!string.IsNullOrWhiteSpace(t)) textParts.Add(t.Trim());
                        break;
                    }
                    case "image":
                        images.Add(ConvertImageSegment(segData));
                        break;
                    case "forward":
                    {
                        if (segData.ValueKind == JsonValueKind.Object &&
                            segData.TryGetProperty("content", out var nestedContent) &&
                            nestedContent.ValueKind == JsonValueKind.Array)
                        {
                            inlineNested.AddRange(ParseForwardNodeArray(nestedContent));
                        }
                        else
                        {
                            var nestedId = ReadString(segData, "id");
                            if (!string.IsNullOrWhiteSpace(nestedId)) nestedIds.Add(nestedId);
                        }

                        break;
                    }
                    case "node":
                    {
                        var nestedNode = ParseForwardNode(seg);
                        if (nestedNode is not null) inlineNested.Add(nestedNode);
                        break;
                    }
                    case "at":
                    {
                        var name = ReadNonWhiteSpaceString(segData, "name") ?? ReadNonWhiteSpaceString(segData, "qq");
                        if (!string.IsNullOrWhiteSpace(name)) textParts.Add($"@{name}");
                        break;
                    }
                    case "record":
                        textParts.Add("[语音]");
                        break;
                    case "video":
                        textParts.Add("[视频]");
                        break;
                    case "file":
                    {
                        var fileName = ReadNonWhiteSpaceString(segData, "file") ?? ReadNonWhiteSpaceString(segData, "name");
                        textParts.Add(string.IsNullOrWhiteSpace(fileName) ? "[文件]" : $"[文件:{fileName}]");
                        break;
                    }
                }
            }
        }

        var text = string.Join(' ', textParts).Trim();
        if (string.IsNullOrEmpty(text) && images.Count == 0 && nestedIds.Count == 0 && inlineNested.Count == 0)
            return null;

        return new ForwardedMessageNode(senderName, senderId, timestamp, text, images, nestedIds, inlineNested);
    }

    public override void Stop()
    {
        base.Stop();
        FailPendingActions(new OperationCanceledException("Application is shutting down", ShutdownToken));
        CloseSocket();
    }

    private async Task InitializeSelfInfo()
    {
        try
        {
            var data = await SendAction("get_login_info", new Dictionary<string, object?>());
            var selfId = ReadLong(data, "user_id");
            if (selfId != 0)
            {
                SetSelfId(selfId);
            }
        }
        catch (Exception ex)
        {
            _logger.Warn(ex, "Failed to initialize OneBot login info; set onebot.selfId if @ triggers are needed before the first message");
        }

        _ = Task.Run(async () =>
        {
            try
            {
                await GetFriendIdsAsync(forceRefresh: true, ShutdownToken);
            }
            catch (OperationCanceledException) when (ShutdownToken.IsCancellationRequested)
            {
            }
            catch (Exception ex)
            {
                _logger.Warn("Initial OneBot friend list warm-up failed ({0}: {1})", ex.GetType().Name, RedactTokenInText(ex.Message));
            }
        }, ShutdownToken);
    }

    protected async Task ReceiveLoop()
    {
        while (!ShutdownToken.IsCancellationRequested)
        {
            try
            {
                await ConnectWithRetry();
                var socket = _socket!;
                var json = await ReceiveText(socket);
                if (json is null)
                {
                    CloseSocket();
                    continue;
                }

                using var document = JsonDocument.Parse(json);
                var root = document.RootElement.Clone();

                if (TryCompletePendingAction(root))
                {
                    continue;
                }

                await HandleEvent(root);
            }
            catch (OperationCanceledException) when (ShutdownToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.Error(ex, "OneBot WebSocket receive loop failed; reconnecting in 5 seconds");
                FailPendingActions(ex);
                CloseSocket();
                await Task.Delay(TimeSpan.FromSeconds(5), ShutdownToken);
            }
        }
    }

    protected virtual async Task HandleEvent(JsonElement root)
    {
        if (_selfId == 0)
        {
            var selfId = ReadLong(root, "self_id");
            if (selfId != 0)
            {
                SetSelfId(selfId);
            }
        }

        var postType = ReadString(root, "post_type");

        switch (postType)
        {
            case "message":
            {
                var message = ConvertMessageEvent(root);
                if (message is not null)
                {
                    await MessageQueueProvider.RecvQueue.Writer.WriteAsync(message, ShutdownToken);
                }

                break;
            }
            case "notice" when ReadString(root, "notice_type") == "group_decrease":
                // 查昵称的应答要经接收循环返回，不能在循环里等
                _ = Task.Run(() => EnqueueMemberLeave(root), ShutdownToken);
                break;
            case "notice":
            {
                var message = ConvertNoticeEvent(root);
                if (message is not null)
                {
                    await MessageQueueProvider.RecvQueue.Writer.WriteAsync(message, ShutdownToken);
                }

                break;
            }
            case "request":
            {
                var message = ConvertRequestEvent(root);
                if (message is not null)
                {
                    await MessageQueueProvider.RecvQueue.Writer.WriteAsync(message, ShutdownToken);
                }

                break;
            }
            case "message_sent":
            {
                var message = ConvertMessageEvent(root, isSentBySelf: true);
                if (message is not null)
                {
                    await MessageQueueProvider.RecvQueue.Writer.WriteAsync(message, ShutdownToken);
                }

                break;
            }
            case "meta_event":
            {
                var message = ConvertMetaEvent(root);
                if (message is not null)
                {
                    await MessageQueueProvider.RecvQueue.Writer.WriteAsync(message, ShutdownToken);
                }

                break;
            }
            default:
                if (postType is not null)
                {
                    _logger.Debug($"Not implemented OneBot event: `{root.GetRawText()}`");
                }

                break;
        }
    }

    protected Message? ConvertMessageEvent(JsonElement root, bool isSentBySelf = false, bool ignoreUnknownSegments = true)
    {
        return ParseMessageEvent(root, MessageSenderProvider, _selfId, isSentBySelf, ignoreUnknownSegments, _logger);
    }

    public static Message? ParseMessageEvent(
        JsonElement root,
        MessageSenderProvider messageSenderProvider,
        long selfId = 0,
        bool isSentBySelf = false,
        bool ignoreUnknownSegments = true,
        Logger? logger = null)
    {
        var sender = root.TryGetProperty("sender", out var senderElement) ? senderElement : default;
        var senderId = ReadLong(root, "user_id");
        if (senderId == 0 && sender.ValueKind == JsonValueKind.Object)
        {
            senderId = ReadLong(sender, "user_id");
        }
        if (!isSentBySelf && selfId != 0 && senderId == selfId) return null;

        var messageType = ReadString(root, "message_type");
        if (messageType is not ("group" or "private")) return null;
        var subType = ReadString(root, "sub_type");

        var ds = new List<MessageData>
        {
            new MessageDataId(ReadLong(root, "message_id"), ReadLong(root, "time"))
        };

        if (!root.TryGetProperty("message", out var rawMessage)) return null;

        if (rawMessage.ValueKind == JsonValueKind.String)
        {
            ds.Add(new MessageDataText(rawMessage.GetString() ?? string.Empty));
        }
        else if (rawMessage.ValueKind == JsonValueKind.Array)
        {
            foreach (var segment in rawMessage.EnumerateArray())
            {
                var converted = ConvertSegment(segment);
                if (converted is null)
                {
                    logger?.Debug("Skipped unsupported OneBot segment type: {0}", ReadString(segment, "type") ?? "<unknown>");
                    if (ignoreUnknownSegments) continue;
                    return null;
                }
                if (converted.Type != MessageDataType.Unknown)
                {
                    ds.Add(converted);
                }
            }

            if (ds.Count <= 1) return null;
        }
        else
        {
            return null;
        }

        var senderName = ReadNonWhiteSpaceString(sender, "card")
                         ?? ReadNonWhiteSpaceString(sender, "nickname")
                         ?? string.Empty;
        var role = ReadString(sender, "role") ?? string.Empty;

        var groupId = ReadLong(root, "group_id");
        var targetId = ReadLong(root, "target_id");

        return new Message(messageSenderProvider, ds.ToArray())
        {
            GroupInfo = messageType == "group"
                ? new GroupInfo(groupId, ReadString(root, "group_name") ?? string.Empty, role)
                : null,
            Sender = new SenderInfo(senderId, senderName, Permission: role),
            Type   = messageType == "group" ? MessageType.GroupMessage : PrivateMessageType(subType, targetId)
        };
    }

    // 临时会话 (private.group) 按普通好友消息处理，使 dialog 与私聊指令行为一致。
    private static MessageType PrivateMessageType(string? subType, long targetId)
    {
        return subType switch
        {
            "group" => MessageType.FriendMessage,
            "other" => MessageType.StrangerMessage,
            _ => MessageType.FriendMessage
        };
    }

    private static MessageData? ConvertSegment(JsonElement segment)
    {
        var type = ReadString(segment, "type");
        if (!segment.TryGetProperty("data", out var data)) data = default;

        switch (type)
        {
            case "text":
                return new MessageDataText(ReadString(data, "text") ?? string.Empty);
            case "face":
                return OneBotSegment("face", data, MessageDataType.Face);
            case "image":
                return ConvertImageSegment(data);
            case "record":
                return ConvertRecordSegment(data);
            case "video":
                return OneBotSegment("video", data, MessageDataType.Video);
            case "at":
            {
                var qq = ReadString(data, "qq");
                if (qq == "all") return OneBotSegment("at", data, MessageDataType.AtAll);
                if (!long.TryParse(qq, out var target)) return null;
                var display = ReadNonWhiteSpaceString(data, "name") ?? string.Empty;
                return new MessageDataAt(target, display);
            }
            case "rps":
                return OneBotSegment("rps", data, MessageDataType.Rps);
            case "dice":
                return OneBotSegment("dice", data, MessageDataType.Dice);
            case "shake":
                return OneBotSegment("shake", data, MessageDataType.Shake);
            case "poke":
                return OneBotSegment("poke", data, MessageDataType.Poke);
            case "share":
                return OneBotSegment("share", data, MessageDataType.Share);
            case "contact":
                return OneBotSegment("contact", data, MessageDataType.Contact);
            case "location":
                return OneBotSegment("location", data, MessageDataType.Location);
            case "music":
                return OneBotSegment("music", data, MessageDataType.MusicShare);
            case "reply":
                return OneBotSegment("reply", data, MessageDataType.Quote);
            case "forward":
                return OneBotSegment("forward", data, MessageDataType.Forward);
            case "node":
                return OneBotSegment("node", data, MessageDataType.Node);
            case "json":
                return OneBotSegment("json", data, MessageDataType.Json);
            case "mface":
                return OneBotSegment("mface", data, MessageDataType.MFace);
            case "file":
                return OneBotSegment("file", data, MessageDataType.File);
            case "markdown":
                return OneBotSegment("markdown", data, MessageDataType.Markdown);
            case "lightapp":
                return OneBotSegment("lightapp", data, MessageDataType.LightApp);
            default:
                return null;
        }
    }

    private static MessageDataImage ConvertImageSegment(JsonElement data)
    {
        return new MessageDataImage
        {
            File = ReadString(data, "file"),
            ImageId = ReadString(data, "file_id"),
            Url = ReadString(data, "url"),
            Path = ReadString(data, "path"),
            Name = ReadString(data, "name"),
            Summary = ReadString(data, "summary"),
            SubType = ReadString(data, "sub_type"),
            FileSize = ReadString(data, "file_size"),
            FileUnique = ReadString(data, "file_unique")
        };
    }

    private static MessageDataVoice ConvertRecordSegment(JsonElement data)
    {
        return new MessageDataVoice
        {
            File = ReadString(data, "file"),
            VoiceId = ReadString(data, "file_id"),
            Url = ReadString(data, "url"),
            Path = ReadString(data, "path"),
            Name = ReadString(data, "name"),
            FileSize = ReadString(data, "file_size"),
            FileUnique = ReadString(data, "file_unique")
        };
    }

    private static MessageDataOneBotSegment OneBotSegment(string segmentType, JsonElement data, MessageDataType type)
    {
        return new MessageDataOneBotSegment(segmentType, ToDictionary(data), type);
    }

    private Message? ConvertNoticeEvent(JsonElement root)
    {
        var noticeType = ReadString(root, "notice_type");
        var groupId = ReadLong(root, "group_id");
        var userId = ReadLong(root, "user_id");
        var operatorId = ReadLong(root, "operator_id");

        return noticeType switch
        {
            "group_ban" when IsBotBanNotice(userId) && ReadString(root, "sub_type") == "ban" => GroupNotice(root,
                new MessageDataBotMute(groupId, BotMuteDuration(root)), operatorId),
            "group_ban" when IsBotBanNotice(userId) && ReadString(root, "sub_type") == "lift_ban" => GroupNotice(root,
                new MessageDataBotUnmute(groupId), operatorId),
            "group_increase" => GroupNotice(root, new MessageDataNewMember(userId, groupId,
                ReadString(root, "sub_type") == "approve" || operatorId == 0 ? null : operatorId)),
            "notify" when ReadString(root, "sub_type") == "poke" => PokeNotice(root),
            "bot_online" => new Message(MessageSenderProvider, new MessageDataBotOnline())
            {
                Sender = new SenderInfo(userId, string.Empty),
                Type = MessageType.FriendMessage
            },
            "bot_offline" => new Message(MessageSenderProvider, new MessageDataBotOffline())
            {
                Sender = new SenderInfo(userId, string.Empty),
                Type = MessageType.FriendMessage
            },
            _ => null
        };

        bool IsBotBanNotice(long id) => id == 0 || id == _selfId;

        long? BotMuteDuration(JsonElement data)
        {
            var duration = ReadLong(data, "duration");
            return duration <= 0 ? null : duration;
        }
    }

    private async Task EnqueueMemberLeave(JsonElement root)
    {
        var userId = ReadLong(root, "user_id");
        var operatorId = ReadLong(root, "operator_id");
        long? kicker = ReadString(root, "sub_type") == "leave" || operatorId == 0 || operatorId == userId ? null : operatorId;

        var leave = new MessageDataMemberLeave(userId, await Nickname(), kicker);
        await MessageQueueProvider.RecvQueue.Writer.WriteAsync(GroupNotice(root, leave), ShutdownToken);

        async Task<string> Nickname()
        {
            try
            {
                var data = await SendAction("get_stranger_info", new Dictionary<string, object?>
                {
                    ["user_id"] = userId.ToString()
                });
                return ReadString(data, "nickname") ?? string.Empty;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.Warn(ex, $"Failed to get nickname of {userId}");
                return string.Empty;
            }
        }
    }

    private Message? ConvertRequestEvent(JsonElement root)
    {
        return null;
    }

    private Message? ConvertMetaEvent(JsonElement root)
    {
        if (ReadString(root, "meta_event_type") == "lifecycle" && ReadString(root, "sub_type") is "connect" or "enable")
        {
            return new Message(MessageSenderProvider, new MessageDataBotOnline())
            {
                Sender = new SenderInfo(_selfId, string.Empty),
                Type = MessageType.FriendMessage
            };
        }

        return null;
    }

    private Message GroupNotice(JsonElement root, MessageData data, long? senderId = null)
    {
        var groupId = ReadLong(root, "group_id");
        var userId = senderId ?? ReadLong(root, "user_id");

        return new Message(MessageSenderProvider, data)
        {
            GroupInfo = new GroupInfo(groupId, string.Empty, string.Empty),
            Sender = new SenderInfo(userId, string.Empty),
            Type = MessageType.GroupMessage
        };
    }

    private Message? PokeNotice(JsonElement root)
    {
        var groupId = ReadLong(root, "group_id");
        var userId = ReadLong(root, "user_id");
        var targetId = ReadLong(root, "target_id");

        if (targetId == 0 || userId == 0) return null;

        return new Message(MessageSenderProvider, new MessageDataNudge(targetId, userId))
        {
            GroupInfo = groupId == 0 ? null : new GroupInfo(groupId, string.Empty, string.Empty),
            Sender = new SenderInfo(userId, string.Empty),
            Type = groupId == 0 ? MessageType.FriendMessage : MessageType.GroupMessage
        };
    }

    private static object[] ConstructSegments(long? quote, MessageChain message)
    {
        var segments = new List<object>();

        if (quote is not null)
        {
            segments.Add(Segment("reply", new Dictionary<string, object?>
            {
                ["id"] = quote.Value.ToString()
            }));
        }

        foreach (var m in message.Messages)
        {
            switch (m)
            {
                case MessageDataText text:
                    segments.Add(Segment("text", new Dictionary<string, object?>
                    {
                        ["text"] = text.Text.ToString()
                    }));
                    break;
                case MessageDataImage image:
                    segments.Add(Segment("image", new Dictionary<string, object?>
                    {
                        ["file"] = ImageFile(image),
                        ["name"] = image.Name,
                        ["summary"] = image.Summary,
                        ["sub_type"] = image.SubType
                    }));
                    break;
                case MessageDataVoice voice:
                    segments.Add(Segment("record", new Dictionary<string, object?>
                    {
                        ["file"] = VoiceFile(voice),
                        ["name"] = voice.Name
                    }));
                    break;
                case MessageDataAt at:
                    segments.Add(Segment("at", new Dictionary<string, object?>
                    {
                        ["qq"] = at.Target.ToString()
                    }));
                    break;
                case MessageDataOneBotSegment oneBotSegment:
                    // Pass through exact OneBot segments for types Marisa does not model directly.
                    segments.Add(Segment(oneBotSegment.SegmentType, oneBotSegment.Data));
                    break;
                default:
                    throw new NotImplementedException();
            }
        }

        return segments.ToArray();

        static object Segment(string type, Dictionary<string, object?> data)
        {
            return new Dictionary<string, object?>
            {
                ["type"] = type,
                ["data"] = data.Where(x => x.Value is not null).ToDictionary(x => x.Key, x => x.Value)
            };
        }

        static string ImageFile(MessageDataImage image)
        {
            if (image.Base64 is not null)
            {
                return image.Base64.StartsWith("base64://") || image.Base64.StartsWith("data:")
                    ? image.Base64
                    : $"base64://{image.Base64}";
            }

            return image.File ?? image.Path ?? image.Url ?? throw new InvalidOperationException("Image message has no File, Base64, Path, or Url");
        }

        static string VoiceFile(MessageDataVoice voice)
        {
            if (voice.Base64 is not null)
            {
                return voice.Base64.StartsWith("base64://") || voice.Base64.StartsWith("data:")
                    ? voice.Base64
                    : $"base64://{voice.Base64}";
            }

            return voice.File ?? voice.Path ?? voice.Url ?? throw new InvalidOperationException("Voice message has no File, Base64, Path, or Url");
        }
    }

    protected virtual async Task<JsonElement> SendAction(string action, Dictionary<string, object?> parameters)
    {
        await ConnectWithRetry();

        var echo = Interlocked.Increment(ref _echo).ToString();
        var tcs = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pendingActions[echo] = tcs;

        var request = JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["action"] = action,
            ["params"] = parameters,
            ["echo"] = echo
        }, JsonOptions);

        try
        {
            await SendText(request);
            var response = await tcs.Task.WaitAsync(TimeSpan.FromSeconds(30), ShutdownToken);

            if (ReadString(response, "status") != "ok" || ReadLong(response, "retcode", 0) != 0)
            {
                throw new InvalidOperationException($"OneBot action `{action}` failed: {response.GetRawText()}");
            }

            return response.TryGetProperty("data", out var data) ? data.Clone() : default;
        }
        finally
        {
            _pendingActions.TryRemove(echo, out _);
        }
    }

    private async Task SendText(string text)
    {
        var socket = _socket;
        if (socket is null || socket.State != WebSocketState.Open)
        {
            throw new WebSocketException("OneBot WebSocket is not connected");
        }

        var bytes = Encoding.UTF8.GetBytes(text);
        await _sendLock.WaitAsync(ShutdownToken);
        try
        {
            await socket.SendAsync(new ArraySegment<byte>(bytes), WebSocketMessageType.Text, true, ShutdownToken);
        }
        finally
        {
            _sendLock.Release();
        }
    }

    private async Task<string?> ReceiveText(ClientWebSocket socket)
    {
        var buffer = new byte[8192];
        using var stream = new MemoryStream();
        WebSocketReceiveResult result;

        do
        {
            result = await socket.ReceiveAsync(new ArraySegment<byte>(buffer), ShutdownToken);
            if (result.MessageType == WebSocketMessageType.Close) return null;
            stream.Write(buffer, 0, result.Count);
        } while (!result.EndOfMessage);

        return result.MessageType == WebSocketMessageType.Text
            ? Encoding.UTF8.GetString(stream.ToArray())
            : null;
    }

    private bool TryCompletePendingAction(JsonElement root)
    {
        var echo = ReadString(root, "echo");
        if (echo is null || !_pendingActions.TryRemove(echo, out var tcs)) return false;

        tcs.TrySetResult(root);
        return true;
    }

    private void FailPendingActions(Exception ex)
    {
        foreach (var (echo, tcs) in _pendingActions)
        {
            if (_pendingActions.TryRemove(echo, out _))
            {
                tcs.TrySetException(ex);
            }
        }
    }

    protected async Task ConnectWithRetry()
    {
        await _connectLock.WaitAsync(ShutdownToken);
        try
        {
            if (_socket?.State == WebSocketState.Open) return;

            while (!ShutdownToken.IsCancellationRequested)
            {
                try
                {
                    CloseSocket();

                    var socket = new ClientWebSocket();
                    if (!string.IsNullOrEmpty(_config.Token))
                    {
                        socket.Options.SetRequestHeader("Authorization", $"Bearer {_config.Token}");
                    }

                    await socket.ConnectAsync(_endpoint, ShutdownToken);
                    _socket = socket;
                    _logger.Info($"Connected to OneBot WebSocket: {_redactedEndpoint}");
                    return;
                }
                catch (Exception ex)
                {
                    _logger.Warn("Failed to connect OneBot WebSocket {0} ({1}: {2}); retrying in 5 seconds",
                        _redactedEndpoint, ex.GetType().Name, RedactTokenInText(ex.Message));
                    await Task.Delay(TimeSpan.FromSeconds(5), ShutdownToken);
                }
            }

            throw new OperationCanceledException(ShutdownToken);
        }
        finally
        {
            _connectLock.Release();
        }
    }

    private void CloseSocket()
    {
        try
        {
            _socket?.Abort();
            _socket?.Dispose();
        }
        catch
        {
            // Ignore cleanup failures while reconnecting.
        }
        finally
        {
            _socket = null;
        }
    }

    private void SetSelfId(long selfId)
    {
        _selfId = selfId;
        _dict["QQ"] = selfId;
    }

    private static Uri BuildEndpoint(string endpoint, string? token)
    {
        if (string.IsNullOrEmpty(token)) return new Uri(endpoint);

        var separator = endpoint.Contains('?') ? '&' : '?';
        return new Uri($"{endpoint}{separator}access_token={Uri.EscapeDataString(token)}");
    }

    public static string RedactEndpoint(Uri endpoint)
    {
        return RedactTokenInText(endpoint.ToString());
    }

    public static string RedactTokenInText(string text)
    {
        if (string.IsNullOrEmpty(text)) return text;
        return AccessTokenQueryRegex.Replace(text, "$1***");
    }

    private static string? ReadNonWhiteSpaceString(JsonElement element, string name)
    {
        var value = ReadString(element, name);
        return string.IsNullOrWhiteSpace(value) ? null : value.Trim();
    }

    private static string? ReadString(JsonElement element, string name)
    {
        if (element.ValueKind == JsonValueKind.Undefined || !element.TryGetProperty(name, out var value)) return null;

        return value.ValueKind switch
        {
            JsonValueKind.String => value.GetString(),
            JsonValueKind.Number => value.GetRawText(),
            JsonValueKind.True => "true",
            JsonValueKind.False => "false",
            _ => null
        };
    }

    private static long ReadLong(JsonElement element, string name, long fallback = 0)
    {
        if (element.ValueKind == JsonValueKind.Undefined || !element.TryGetProperty(name, out var value)) return fallback;

        return value.ValueKind switch
        {
            JsonValueKind.Number when value.TryGetInt64(out var number) => number,
            JsonValueKind.String when long.TryParse(value.GetString(), out var number) => number,
            _ => fallback
        };
    }

    private static Dictionary<string, object?> ToDictionary(JsonElement element)
    {
        if (element.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null) return new Dictionary<string, object?>();

        return element.EnumerateObject().ToDictionary(property => property.Name, property => ToObject(property.Value));
    }

    private static object? ToObject(JsonElement element)
    {
        return element.ValueKind switch
        {
            JsonValueKind.Object => ToDictionary(element),
            JsonValueKind.Array => element.EnumerateArray().Select(ToObject).ToArray(),
            JsonValueKind.String => element.GetString(),
            JsonValueKind.Number when element.TryGetInt64(out var value) => value,
            JsonValueKind.Number when element.TryGetDouble(out var value) => value,
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            JsonValueKind.Null => null,
            _ => element.GetRawText()
        };
    }
}
