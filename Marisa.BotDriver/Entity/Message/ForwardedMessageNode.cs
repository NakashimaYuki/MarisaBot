using Marisa.BotDriver.Entity.MessageData;

namespace Marisa.BotDriver.Entity.Message;

public sealed record ForwardedMessageNode(
    string SenderName,
    long SenderId,
    DateTimeOffset? Timestamp,
    string Text,
    IReadOnlyList<MessageDataImage> Images,
    IReadOnlyList<string> NestedForwardIds,
    IReadOnlyList<ForwardedMessageNode> InlineNestedNodes);
