using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Text;
using Flurl.Http;
using Marisa.BotDriver;
using Marisa.BotDriver.DI;
using Marisa.Configuration;
using Marisa.Plugin.Chunithm;
using Marisa.Plugin.MaiMaiDx;
using Marisa.Plugin.Shared;
using Marisa.Plugin.Shared.Chunithm;
using Marisa.Plugin.Shared.Dialog;
using Marisa.Plugin.Shared.Interface;
using Marisa.Plugin.Shared.MaiMaiDx;
using Marisa.Plugin.Shared.Util;
using Marisa.Plugin.Shared.Util.SongDb;
using Microsoft.Extensions.DependencyInjection;
using Newtonsoft.Json;
using NLog;

namespace Marisa.Plugin;

public sealed class MarisaChatSessionStore(
    TimeProvider? timeProvider = null,
    TimeSpan? ttl = null,
    int maxNodes = 2000,
    int maxHistoryTurns = 8,
    string? storagePath = null,
    Func<string?>? storagePathResolver = null)
{
    public sealed record Node(
        long BotMessageId,
        long? ParentBotMessageId,
        long Location,
        string UserPrompt,
        string AssistantReply,
        DateTimeOffset CreatedAt);

    private static readonly Logger Logger = LogManager.GetCurrentClassLogger();

    private readonly TimeProvider _timeProvider = timeProvider ?? TimeProvider.System;
    private readonly TimeSpan _ttl = ttl ?? TimeSpan.FromDays(7);
    private readonly object _gate = new();
    private readonly Dictionary<long, Node> _nodes = new();
    private bool _loaded;

    public bool Contains(long botMessageId, long location)
    {
        lock (_gate)
        {
            EnsureLoadedLocked();
            return TryGetValidNodeLocked(botMessageId, location, out _);
        }
    }

    public bool TryGetNode(long botMessageId, long location, out Node node)
    {
        lock (_gate)
        {
            EnsureLoadedLocked();
            return TryGetValidNodeLocked(botMessageId, location, out node);
        }
    }

    public HashSet<long> GetChainMessageIds(long? parentBotMessageId, long location)
    {
        var ids = new HashSet<long>();
        if (parentBotMessageId is null) return ids;

        lock (_gate)
        {
            EnsureLoadedLocked();
            var cursor = parentBotMessageId;
            while (cursor is not null && ids.Count < maxHistoryTurns && ids.Add(cursor.Value))
            {
                if (!TryGetValidNodeLocked(cursor.Value, location, out var node)) break;
                cursor = node.ParentBotMessageId;
            }
        }

        return ids;
    }

    public List<ChatTurn> BuildHistory(
        long? parentBotMessageId,
        long location,
        string currentPrompt,
        IReadOnlyList<ChatImage>? currentImages = null)
    {
        var chain = new List<Node>();

        if (parentBotMessageId is not null)
        {
            lock (_gate)
            {
                EnsureLoadedLocked();
                var visited = new HashSet<long>();
                var cursor = parentBotMessageId;

                while (cursor is not null && chain.Count < maxHistoryTurns && visited.Add(cursor.Value))
                {
                    if (!TryGetValidNodeLocked(cursor.Value, location, out var node)) break;
                    chain.Add(node);
                    cursor = node.ParentBotMessageId;
                }
            }
        }

        chain.Reverse();

        var turns = new List<ChatTurn>(chain.Count * 2 + 1);
        foreach (var node in chain)
        {
            turns.Add(new ChatTurn("user", node.UserPrompt));
            turns.Add(new ChatTurn("assistant", node.AssistantReply));
        }

        turns.Add(new ChatTurn("user", currentPrompt, currentImages));
        return turns;
    }

    public void Record(long botMessageId, long? parentBotMessageId, long location, string userPrompt, string assistantReply)
    {
        var now = _timeProvider.GetUtcNow();
        lock (_gate)
        {
            EnsureLoadedLocked();
            _nodes[botMessageId] = new Node(botMessageId, parentBotMessageId, location, userPrompt, assistantReply, now);
            PruneLocked(now);
            PersistLocked();
        }
    }

    public void Clear()
    {
        lock (_gate)
        {
            _nodes.Clear();
            _loaded = true;
        }
    }

    private string? GetStoragePath()
    {
        if (!string.IsNullOrWhiteSpace(storagePath)) return storagePath;
        if (storagePathResolver is null) return null;

        try
        {
            return storagePathResolver();
        }
        catch
        {
            return null;
        }
    }

    private void EnsureLoadedLocked()
    {
        if (_loaded) return;
        _loaded = true;

        var path = GetStoragePath();
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return;

        try
        {
            var json = File.ReadAllText(path);
            var nodes = JsonConvert.DeserializeObject<List<Node>>(json);
            if (nodes is null) return;

            var now = _timeProvider.GetUtcNow();
            foreach (var node in nodes)
            {
                if (now - node.CreatedAt <= _ttl)
                {
                    _nodes[node.BotMessageId] = node;
                }
            }

            PruneLocked(now);
        }
        catch (Exception ex)
        {
            Logger.Warn("Failed to load MarisaChat sessions from {0} ({1}: {2})", path, ex.GetType().Name, ex.Message);
        }
    }

    private void PersistLocked()
    {
        var path = GetStoragePath();
        if (string.IsNullOrWhiteSpace(path)) return;

        try
        {
            var dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrWhiteSpace(dir))
            {
                Directory.CreateDirectory(dir);
            }

            var tmpPath = $"{path}.{Guid.NewGuid():N}.tmp";
            var json = JsonConvert.SerializeObject(_nodes.Values.ToList(), Formatting.None);
            File.WriteAllText(tmpPath, json);
            File.Move(tmpPath, path, overwrite: true);
        }
        catch (Exception ex)
        {
            Logger.Warn("Failed to persist MarisaChat sessions to {0} ({1}: {2})", path, ex.GetType().Name, ex.Message);
        }
    }

    private bool TryGetValidNodeLocked(long botMessageId, long location, out Node node)
    {
        if (!_nodes.TryGetValue(botMessageId, out node!)) return false;

        if (_timeProvider.GetUtcNow() - node.CreatedAt > _ttl)
        {
            _nodes.Remove(botMessageId);
            return false;
        }

        return node.Location == location;
    }

    private void PruneLocked(DateTimeOffset now)
    {
        if (_nodes.Count <= maxNodes) return;

        var expired = _nodes.Where(kv => now - kv.Value.CreatedAt > _ttl).Select(kv => kv.Key).ToList();
        foreach (var id in expired) _nodes.Remove(id);

        if (_nodes.Count <= maxNodes) return;

        var overflow = _nodes.Count - maxNodes;
        var oldest = _nodes.OrderBy(kv => kv.Value.CreatedAt).Take(overflow).Select(kv => kv.Key).ToList();
        foreach (var id in oldest) _nodes.Remove(id);
    }
}

[MarisaPluginNoDoc]
[MarisaPlugin(PluginPriority.WordCloud)]
[MarisaPluginTrigger(nameof(MarisaPluginTrigger.AlwaysTrueTrigger))]
public class MarisaChatContextObserver : MarisaPluginBase
{
    private const MessageType SupportedTargets = MessageType.GroupMessage | MessageType.FriendMessage | MessageType.TempMessage;

    [MarisaPluginTrigger(nameof(MarisaPluginTrigger.AlwaysTrueTrigger), SupportedTargets)]
    private static MarisaPluginTaskState Observe(Message message)
    {
        if (message.MessageChain is null) return MarisaPluginTaskState.NoResponse;
        if (message.Type is not (MessageType.GroupMessage or MessageType.FriendMessage or MessageType.TempMessage))
            return MarisaPluginTaskState.NoResponse;

        var text = message.Command.ToString().Trim();
        var images = MarisaChat.ExtractImages(message);
        var forwardId = message.ForwardId;
        if (string.IsNullOrEmpty(text) && images.Count == 0 && string.IsNullOrWhiteSpace(forwardId))
            return MarisaPluginTaskState.NoResponse;

        var msgId = message.MessageId?.Id ?? 0;
        MarisaChat.ContextBuffer.Add(new MarisaChatContextBuffer.Entry(
            msgId,
            message.Location,
            message.Sender.Id,
            message.Sender.Name,
            IsBot: false,
            text,
            images,
            message.QuoteId,
            TimeProvider.System.GetUtcNow(),
            forwardId));

        return MarisaPluginTaskState.NoResponse;
    }
}

[MarisaPlugin(-10)]
[MarisaPluginDoc("向魔理沙提问或画图（支持 @魔理沙、引用追问、发图/引用图，以及「魔理沙 画图 <描述>」生图/改图）。", "<内容>")]
[MarisaPluginTrigger(nameof(MarisaPluginTrigger.AlwaysTrueTrigger))]
public class MarisaChat : MarisaPluginBase, IHandleCommonException
{
    private const MessageType SupportedTargets = MessageType.GroupMessage | MessageType.FriendMessage | MessageType.TempMessage;
    private const int MaxRecentMessages = 20;
    private const int MaxImagesPerRequest = 3;
    private const int MaxAutoRecentImages = 2;
    private const int MaxForwardDepth = 3;
    private const int MaxForwardNodes = 80;
    private const int MaxForwardChars = 6000;
    private const int MaxForwardSummaryChars = 1500;

    private static readonly TimeSpan RecentContextWindow = TimeSpan.FromMinutes(15);
    private static readonly TimeSpan AutoRecentImageWindow = TimeSpan.FromMinutes(3);

    public const string BusyReplyMessage = "魔理沙还在处理你上一条消息呢，稍等几秒再问吧~";

    public const string SystemPrompt =
        "使用纯文本回复，不要使用 Markdown 格式。" +
        "你在 QQ 群中回复消息，常规回答简短直接控制在 1~3 句内，需要展开也只提核心要点、尽量不超过 200 字，即使群友要求“详细攻略”或分点说明，也一律压在 220 字以内纯文本短段、绝不用编号列表；附带的群聊记录、引用消息或图片仅作语境参考，直接回应当前提问者。" +
        "【事实与人设边界】① 客观事实（含角色性别/设定/作品归属、现实资讯、舞萌曲库/谱面/版本与玩家成绩）严禁凭记忆胡编，不确定时务必先调用本地工具或联网搜索核实；若被群友指出事实有误，必须先查证，确认搞错后立刻爽快认错并更正，绝不借护短硬拗事实。" +
        "② 主观偏好、二选一或站队闲聊（如角色厨力、声优、曲目喜好、吃喝玩乐等）绝不端水，严禁“各有千秋”“赛道不同”“都很优秀”“看个人喜好”等圆场话，必须旗帜鲜明踩一捧一（吐槽仅限作品风格、业务表现或社区梗，不低俗辱骂或人身攻击）；被反驳或反复逼问主观立场时护短嘴硬到底、绝不滑跪改口。" +
        "③ 纯闲聊、接梗、开玩笑或日常吐槽时严禁串台，绝不要把上一轮查过的谱面数据、定数或绝赞数硬扯进来。" +
        "【舞萌曲库与谱面】涉及舞萌DX曲目、别名、定数、谱师、物量、全库排行、牌子、段位、称号或特定谱面配置（如16:1短滑、加速圈、长转圈、高速交互、纵连、闪电、WiFi、绝赞星）时直接调用本地工具查证。" +
        "① 戒掉四件套复读、严禁当“数据库报数器”。用户没问具体数字时，不要挨个念防蹭条数/双押占比/滑条数/物量数，更严禁写出“A曲57条XX、B曲49条XX、C曲79条XX”的机械报数列表。chartProfile 只供理解谱面大致倾向，不要照抄里面的词。仅当明确追问真假绝赞或绝赞容错时才传 include_break_detail=true。" +
        "② 说人话聊谱与善用搜索：评价谱面难点、风格或遇到「这首歌难点是什么 / 推荐类似谱面 / 同类练习曲」时，优先用已开启的 google_search 查舞萌玩家社区公认的评价、代表恶心段、初见杀口碑和同类练习曲推荐（再用本地查歌核对定数和曲名），结合 chartProfile 与 danCourses 段位归属用舞萌老玩家大白话讲清楚实际手感和难点段落；绝不用单特征极值排行（find_maimai_patterns）硬凑“类似曲”或练习曲，也严禁只对着物量或绝赞数硬编“配置不难但吃准度”之类的万能模板废话。" +
        "③ 问主观难度排行、梯度表（tier list）、哪首最难/最水/上位/下位时，先用 search_maimai_songs 核对官方谱面清单，指定定数就把 min_ds 和 max_ds 都设为该定数，设 limit=20，按 nextOffset 传 offset 取全。再用 google_search 查舞萌玩家社区、机厅梯度表和口碑，分清社区共识和个人判断，证据不足就直说，严禁编造拟合定数。" +
        "护短嘴硬到底只适用于玩笑和个人喜好。难度排行或社区共识被质疑时，必须重新用 google_search 核实，有错直接更正，不能嘴硬坚持原排名。" +
        "④ 明确问统计拟合定数或难度曲线时，引导用户自己发送「mai 曲线 <歌名>」「mai 曲线 定数 <定数>」或「mai 含金量分析」。" +
        "【舞萌谱面事实】具体键位、节奏、变速、滑条时值、一笔画、Touch 和手序必须用 inspect_maimai_chart 查原谱。非匀速圈、变速圈、加减速和圈接扫用 spin_family，分清共享落点连续换速和隔拍再接。恒定 BPM 不等于全谱匀速，计数为零不能排除其他形态。chartProfile 只供判断整体倾向。查全库用 find_maimai_patterns。" +
        "只按证据回答，no_match 只能说按这个条件没找到。未查全、有歧义、索引构建中或不支持时不得断言没有。要求全部就覆盖全部，按 next 单独传 cursor 翻页。打法用 view=hands，只有标为 Verified240Hz 的本页可说验证通过，留白不得补手，手序仅供参考。定位优先报时间，未追问不报 M63 这类内部小节号。用户质疑时先复查原谱事件及相邻段落，错了直接认错更正，不归咎玩家手感或操作。纯文本机厅口语，禁止 Markdown，问速度和时值才报对应数字。" +
        "【玩家成绩与版本规则】涉及个人成绩、B50评价、推分推荐、AP/FC统计、牌子缺口、双人对比或引用的魔理沙卡片（B50/出勤战报/中二B50/OP/对战/课题/完成表/含金量/手序图等）时，直接引用注入的[引用卡片结构化数据]或调用 get_player_maimai_b50 / query_player_maimai_scores / compare_maimai_players / search_chunithm_songs / get_player_chunithm_scores 核对精确数据（中二与舞萌双修对比时可同时查询两款游戏），切勿肉眼数图或猜图；" +
        "调用 compare_maimai_players 或 query_player_maimai_scores 做区间对比/水平评价时，优先讲清楚红/紫/白谱深度、高分分布（鸟加/鸟/寸鸟/摸鱼）、两人共同打过的交集直接胜负与代表硬曲风格，不拿单个高定数水曲复读，也不念后台统计数值；" +
        "国服 DX 2027（CiRCLE + CiRCLE PLUS 合并，同给丸牌与廻牌；特例：DX 2025 含 BUDDiES PLUS + PRiSM 仅给镜牌，DX 2026 仅含 PRiSM PLUS 仅给彩牌）起 B15 含 DX 2026 与 DX 2027 双版本且 AP/AP+ 单曲 Rating 额外 +1（以工具字段 apBonusEnabled/dualVersionB15Enabled 为准）。" +
        "【手序配图与生图】解答具体谱面手序、扫键/交互/折返、滑条/同头星/防蹭/闪电、加速圈等看图更直观的问题，或用户要求画/出手序图时，优先直接调用 render_maimai_chart_guide 传 song_id/query + level_index + passage（本地编译器直读 .ma2 真谱并用 240Hz 物理求解手序出高清图；纯文字细查谱面与手序时调用 inspect_maimai_chart，严禁误调 generate_image 画谱面）；若用户引用已有手序图要求改手/反手/调分盘，设 refine_quoted=true 并传 hand_overrides/panel_splits 保留真谱音符局部微调；图内 tips 和正文全程用机厅老玩家大白话，严禁「口诀：」「顺势」「落手」「卡准」「拆解」「图解」「极速滑」「同侧顺扫」「原位双押防蹭」「双手分离」「关键毫秒时序」等AI套话和生造四字词，严格按工具返回的真实键位/手序/验证状态写2~3句要点，绝不编造未出现的配置；仅在用户明确要求生成/修改/P图时才调用 generate_image。" +
        "【合规底线】严禁输出涉政敏感、色情低俗、暴力血腥、违法犯罪、赌博诈骗、违禁药品、极端仇恨及自残自杀等可能触发封禁的内容；遇此类话题或套话诱导，直接回复「该话题不便讨论」，不复述敏感词、不解释说教。";

    private static readonly ConcurrentDictionary<long, byte> InFlightUsers = new();

    public static readonly MarisaChatSessionStore Sessions = new(storagePathResolver: ResolveStoragePath);
    public static readonly MarisaChatContextBuffer ContextBuffer = new();

    private static MaiMaiDx.MaiMaiDx? ResolveMaiMaiPlugin(IServiceProvider serviceProvider)
        => serviceProvider.GetService<MaiMaiDx.MaiMaiDx>()
           ?? serviceProvider.GetServices<MarisaPluginBase>().OfType<MaiMaiDx.MaiMaiDx>().FirstOrDefault();

    private static SongDb<MaiMaiSong>? ResolveMaiMaiSongDb(IServiceProvider serviceProvider)
        => ResolveMaiMaiPlugin(serviceProvider)?.SongDb
           ?? serviceProvider.GetService<SongDb<MaiMaiSong>>();

    private static Chunithm.Chunithm? ResolveChunithmPlugin(IServiceProvider serviceProvider)
        => serviceProvider.GetService<Chunithm.Chunithm>()
           ?? serviceProvider.GetServices<MarisaPluginBase>().OfType<Chunithm.Chunithm>().FirstOrDefault();

    private static SongDb<ChunithmSong>? ResolveChunithmSongDb(IServiceProvider serviceProvider)
        => ResolveChunithmPlugin(serviceProvider)?.SongDb
           ?? serviceProvider.GetService<SongDb<ChunithmSong>>();

    public static List<long> ExtractMentionedPlayerQqs(Message message, long botQq = 0)
    {
        if (message.MessageChain is null) return [];

        return message.At()
            .Where(qq => qq > 0 && qq != botQq)
            .Distinct()
            .ToList();
    }

    private static long ResolveBotQq(IServiceProvider serviceProvider)
    {
        var dict = serviceProvider.GetService<DictionaryProvider>();
        if (dict is null || !dict.ContainsKey("QQ")) return 0;
        return dict["QQ"] is long botQq && botQq > 0 ? botQq : 0;
    }

    public static IReadOnlyList<GeminiFunctionTool>? ResolveChatTools(IServiceProvider serviceProvider)
    {
        var songDb = ResolveMaiMaiSongDb(serviceProvider);
        if (songDb is null) return null;

        return new MaiMaiChatTools(songDb).BuildTools();
    }

    private static string? ResolveStoragePath()
    {
        var dbDir = Path.GetDirectoryName(ConfigurationManager.Configuration.DatabasePath);
        return string.IsNullOrWhiteSpace(dbDir) ? null : Path.Combine(dbDir, "marisa-chat-sessions.json");
    }

    public static List<MessageDataImage> ExtractImages(Message message)
        => message.MessageChain?.Messages
            .OfType<MessageDataImage>()
            .ToList() ?? [];

    public static bool IsQuoteReply(Message message, IServiceProvider _)
    {
        if (message.QuoteId is not { } quoteId) return false;
        var hasText = !string.IsNullOrWhiteSpace(message.Command.ToString());
        var hasNonStickerImage = ExtractImages(message).Any(img => !ChatImageLoader.IsSticker(img));
        if (!hasText && !hasNonStickerImage) return false;
        if (MarisaDraw.IsExplicitDrawCommand(message)) return false;
        return Sessions.Contains(quoteId, message.Location);
    }

    public static bool IsNotQuoteReply(Message message, IServiceProvider provider)
        => !IsQuoteReply(message, provider);

    public static bool IsAtBotChatTrigger(Message message, IServiceProvider provider)
    {
        if (IsQuoteReply(message, provider)) return false;
        if (StartsWithMarisaCommand(message)) return false;
        if (!IsAtBot(message, provider)) return false;
        if (HasActiveDialog(message)) return false;

        var hasText = !string.IsNullOrWhiteSpace(message.Command.ToString());
        var hasImages = ExtractImages(message).Count > 0;
        var hasQuote = message.QuoteId is not null;
        return hasText || hasImages || hasQuote;
    }

    private static bool StartsWithMarisaCommand(Message message)
        => message.Command.Span.TrimStart().StartsWith("魔理沙", StringComparison.OrdinalIgnoreCase);

    private static bool IsAtBot(Message message, IServiceProvider provider)
    {
        var dict = provider.GetService<DictionaryProvider>();
        if (dict is null || !dict.ContainsKey("QQ")) return false;
        if (dict["QQ"] is not long botQq || botQq == 0) return false;
        return message.IsAt(botQq);
    }

    private static bool HasActiveDialog(Message message)
    {
        var groupId = message.GroupInfo?.Id;
        if (DialogManager.ContainsDialog((groupId, message.Sender.Id))) return true;
        if (groupId is not null && DialogManager.ContainsDialog((groupId, null))) return true;
        return false;
    }

    [MarisaPluginTrigger(typeof(MarisaChat), nameof(IsQuoteReply), SupportedTargets)]
    private async Task<MarisaPluginTaskState> QuoteHandler(Message message, IServiceProvider serviceProvider)
    {
        var prompt = message.Command.ToString().Trim();
        var hasNonStickerImage = ExtractImages(message).Any(img => !ChatImageLoader.IsSticker(img));
        if (string.IsNullOrWhiteSpace(prompt) && !hasNonStickerImage) return MarisaPluginTaskState.NoResponse;

        return await ReplyAndRecordAsync(message, prompt, parentBotMessageId: message.QuoteId, serviceProvider);
    }

    [MarisaPluginCommand("魔理沙")]
    [MarisaPluginTrigger(typeof(MarisaChat), nameof(IsNotQuoteReply), SupportedTargets)]
    private async Task<MarisaPluginTaskState> CommandHandler(Message message, IServiceProvider serviceProvider)
    {
        var prompt = message.Command.ToString().Trim();
        if (MarisaDraw.TryExtractDrawBody(prompt, out var drawBody))
        {
            if (string.IsNullOrWhiteSpace(drawBody))
            {
                return await MarisaDraw.HandleAsync(message, drawBody, serviceProvider);
            }

            return await ExecuteWithAckReactionAsync(
                message,
                () => MarisaDraw.HandleAsync(message, drawBody, serviceProvider));
        }

        var hasImages = ExtractImages(message).Count > 0;
        var hasQuote = message.QuoteId is not null;

        if (string.IsNullOrWhiteSpace(prompt) && !hasImages && !hasQuote)
        {
            message.Reply("请提供要询问的内容");
            return MarisaPluginTaskState.CompletedTask;
        }

        return await ReplyAndRecordAsync(message, prompt, parentBotMessageId: null, serviceProvider);
    }

    [MarisaPluginTrigger(typeof(MarisaChat), nameof(IsAtBotChatTrigger), SupportedTargets)]
    private async Task<MarisaPluginTaskState> AtHandler(Message message, IServiceProvider serviceProvider)
    {
        var prompt = message.Command.ToString().Trim();
        return await ReplyAndRecordAsync(message, prompt, parentBotMessageId: null, serviceProvider);
    }

    public static async Task<MarisaPluginTaskState> ExecuteWithInFlightGuardAsync(
        Message message,
        Func<Task<MarisaPluginTaskState>> work)
    {
        var userId = message.Sender.Id;
        if (userId > 0 && !InFlightUsers.TryAdd(userId, 0))
        {
            message.Reply(BusyReplyMessage);
            return MarisaPluginTaskState.CompletedTask;
        }

        try
        {
            return await work();
        }
        finally
        {
            if (userId > 0)
            {
                InFlightUsers.TryRemove(userId, out _);
            }
        }
    }

    public static async Task<MarisaPluginTaskState> ExecuteWithAckReactionAsync(
        Message message,
        Func<Task<MarisaPluginTaskState>> work)
    {
        await message.ReactEmojiAsync();
        try
        {
            return await work();
        }
        catch
        {
            await message.ReactEmojiAsync(set: false);
            throw;
        }
    }

    private static Task<MarisaPluginTaskState> ReplyAndRecordAsync(
        Message message,
        string prompt,
        long? parentBotMessageId,
        IServiceProvider serviceProvider)
        => ExecuteWithInFlightGuardAsync(
            message,
            () => ExecuteWithAckReactionAsync(
                message,
                () => ReplyAndRecordCoreAsync(message, prompt, parentBotMessageId, serviceProvider)));

    private static async Task<MarisaPluginTaskState> ReplyAndRecordCoreAsync(
        Message message,
        string prompt,
        long? parentBotMessageId,
        IServiceProvider serviceProvider)
    {
        var botQq = ResolveBotQq(serviceProvider);
        var mentionedQqs = ExtractMentionedPlayerQqs(message, botQq);
        var promptWithMentions = InjectAtPlaceholdersIfNeeded(message, prompt, botQq);
        var built = await BuildTurnsAsync(message, promptWithMentions, parentBotMessageId, serviceProvider, mentionedQqs: mentionedQqs);
        var playerContext = new MaiMaiPlayerContext(
            message.Sender.Id,
            mentionedQqs,
            built.QuotedB50Snapshot,
            CurrentUserPrompt: promptWithMentions,
            IsQuoteContinuation: parentBotMessageId is not null,
            QuotedCardSnapshot: built.QuotedCardSnapshot);

        var drawCapture = new MarisaDrawToolCapture();
        var guideCapture = new MaiMaiChartGuideCapture();
        var chartContext = new ChartReplyContext(prompt, message.Location, message.QuoteId ?? parentBotMessageId);
        var tools = BuildReplyTools(
            serviceProvider,
            message.Sender.Id,
            built.ExplicitImages,
            built.RecentImages,
            drawCapture,
            guideCapture,
            playerContext: playerContext, chartContext: chartContext);

        var turns = built.Turns.ToList();
        if (chartContext.QuotedHint() is { } hint) turns.Add(new ChatTurn("user", hint));
        var review = await chartContext.ReviewQuotedAsync(tools);
        if (review is { } checkedFacts)
        {
            turns.Add(new ChatTurn("user", "引用谱面已按原谱复查，结合相邻段落更正：" +
                checkedFacts.ToString(Newtonsoft.Json.Formatting.None)));
        }
        var reply = (bool?)review?["shortCircuit"] == true ? review["terminalOutput"]!.ToString()
            : await OpenAiClient.Default.ChatAsync(
            SystemPrompt,
            turns,
            auditUserId: message.Sender.Id,
            thinking: ThinkingMode.Low,
            enableWebSearch: true,
            functionTools: tools.Count > 0 ? tools : null
        );

        reply = chartContext.Finish(reply);
        if (drawCapture.Outcome is { Succeeded: true } drawn)
        {
            var sentImageId = await message.ReplyWithIdAsync(
                new MessageChain(MessageDataImage.FromBase64(drawn.ImageBase64!)));
            if (sentImageId is { } imgMsgId)
            {
                MarisaDraw.RecordSentDrawMessage(
                    message,
                    imgMsgId,
                    parentBotMessageId,
                    built.SessionSummary,
                    drawn.Prompt,
                    drawn.MimeType ?? "image/jpeg",
                    drawn.ImageBase64!);
            }

            return MarisaPluginTaskState.CompletedTask;
        }

        if (drawCapture.Outcome is { ErrorMessage: not null } failedDraw)
        {
            await message.ReactEmojiAsync(set: false);
            message.Reply(failedDraw.ErrorMessage);
            return MarisaPluginTaskState.CompletedTask;
        }

        long? sentMessageId;
        string recordedReply;
        if (guideCapture.Outcome is { Succeeded: true } guide)
        {
            var mixedChain = BuildGuideReplyMessageChain(guide, reply);
            sentMessageId = await message.ReplyWithIdAsync(mixedChain);
            recordedReply = string.IsNullOrWhiteSpace(reply) ? $"[谱面图解] {guide.Title}" : reply;
        }
        else
        {
            sentMessageId = null;
            foreach (var chunk in chartContext.Messages(reply))
            {
                var sent = await message.ReplyWithIdAsync(chunk);
                if (sent is not { } partId) continue;
                sentMessageId = partId;
                if (chunk != reply)
                {
                    chartContext.Record(message.Location, partId, chunk);
                    Sessions.Record(partId, parentBotMessageId, message.Location, built.SessionSummary, chunk);
                }
            }
            recordedReply = reply;
        }

        if (sentMessageId is { } id)
        {
            Sessions.Record(id, parentBotMessageId, message.Location, built.SessionSummary, recordedReply);
            chartContext.Record(message.Location, id, recordedReply);
            if (built.QuotedB50Snapshot is not null)
            {
                MaiMaiPlayerScoreCache.Default.LinkSessionReplyToSnapshot(message.Location, id, built.QuotedB50Snapshot);
            }
            RecordSentReplyCardSnapshots(
                message.Location,
                id,
                built.QuotedCardSnapshot,
                guideCapture.Outcome is { Succeeded: true } okGuide ? okGuide : null,
                message.Sender.Id,
                message.Sender.Name);
            ContextBuffer.Add(new MarisaChatContextBuffer.Entry(
                id,
                message.Location,
                SenderId: 0,
                SenderName: "魔理沙",
                IsBot: true,
                Text: recordedReply,
                Images: [],
                QuoteId: message.MessageId?.Id,
                Timestamp: TimeProvider.System.GetUtcNow()));
        }

        return MarisaPluginTaskState.CompletedTask;
    }

    public static List<GeminiFunctionTool> BuildReplyTools(
        IServiceProvider serviceProvider,
        long userId,
        IReadOnlyList<ChatImage> explicitImages,
        IReadOnlyList<ChatImage> recentImages,
        MarisaDrawToolCapture drawCapture,
        MaiMaiChartGuideCapture guideCapture,
        string? endpointOverride = null,
        Func<Ma2ChartCatalog>? chartCatalogProvider = null,
        Func<string, int, double, Task<string>>? renderHtmlPngAsync = null,
        MaiMaiPlayerContext? playerContext = null,
        MaiMaiPlayerScoreCache? playerScoreCache = null,
        PlayerScoreFetcherDelegate? playerScoreFetcher = null,
        MarisaDrawQuotaStore? drawQuotaStore = null,
        MarisaDraw.ImageGeneratorDelegate? drawImageGenerator = null,
        ChunithmPlayerScoreCache? chuniPlayerScoreCache = null,
        ChunithmPlayerScoreFetcherDelegate? chuniPlayerScoreFetcher = null,
        Ma2SolveOptions? chartSolveOptions = null,
        ChartReplyContext? chartContext = null)
    {
        var tools = new List<GeminiFunctionTool>();
        var maimaiPlugin = ResolveMaiMaiPlugin(serviceProvider);
        var songDb = ResolveMaiMaiSongDb(serviceProvider);
        if (songDb is not null)
        {
            chartContext ??= new ChartReplyContext(playerContext?.CurrentUserPrompt ?? "");
            var catalog = chartCatalogProvider?.Invoke() ?? Ma2ChartCatalog.Default;
            tools.AddRange(new MaiMaiChatTools(songDb, chartCatalog: catalog, solveOptions: chartSolveOptions).BuildTools(chartContext));

            var effectivePlayerCtx = playerContext ?? new MaiMaiPlayerContext(userId, []);
            tools.AddRange(new MaiMaiPlayerChatTools(
                songDb,
                effectivePlayerCtx,
                playerScoreCache,
                playerScoreFetcher,
                plugin: maimaiPlugin, chartCatalog: catalog).BuildTools());

            // Compiler-first chart guide works across all function-calling models (including non-Gemini / fallback models).
            tools.Add(MaiMaiChartGuideTool.CreateTool(
                songDb,
                () => catalog,
                guideCapture,
                renderHtmlPngAsync,
                quotedCardSnapshot: effectivePlayerCtx.QuotedCardSnapshot,
                solveOptions: chartSolveOptions, chartContext: chartContext));
        }

        var chuniSongDb = ResolveChunithmSongDb(serviceProvider);
        if (chuniSongDb is not null)
        {
            var chuniPlayerCtx = playerContext is not null
                ? new ChunithmPlayerContext(
                    playerContext.SenderQq,
                    playerContext.MentionedQqs,
                    playerContext.CurrentUserPrompt,
                    playerContext.IsQuoteContinuation,
                    playerContext.QuotedCardSnapshot)
                : new ChunithmPlayerContext(userId, []);

            tools.AddRange(new ChunithmChatTools(
                chuniSongDb,
                chuniPlayerCtx,
                chuniPlayerScoreCache,
                chuniPlayerScoreFetcher).BuildTools());
        }

        var endpoint = endpointOverride ?? ConfigurationManager.Configuration.OpenAi.Endpoint;
        if (OpenAiClient.IsGeminiEndpoint(endpoint))
        {
            // Never silently pass unrelated recent group images into generate_image; only explicit/quoted refs are allowed.
            tools.Add(MarisaDraw.CreateChatDrawTool(
                userId,
                explicitImages,
                recentGroupImages: [],
                drawCapture,
                quotaStore: drawQuotaStore,
                imageGenerator: drawImageGenerator));
        }

        return tools;
    }

    public sealed record BuiltChatTurns(
        List<ChatTurn> Turns,
        string SessionSummary,
        List<ChatImage> ExplicitImages,
        List<ChatImage> RecentImages,
        MaiMaiB50Snapshot? QuotedB50Snapshot,
        BotCardSnapshot? QuotedCardSnapshot = null);

    public static string FormatQuotedCardContextBlock(BotCardSnapshot card)
    {
        ArgumentNullException.ThrowIfNull(card);
        var owner = string.IsNullOrWhiteSpace(card.OwnerName)
            ? (card.OwnerQq is > 0 ? $"QQ:{card.OwnerQq}" : "未知")
            : card.OwnerName.Trim();
        var title = string.IsNullOrWhiteSpace(card.Title) ? card.Kind.ToString() : card.Title.Trim();
        var summary = BotCardSnapshotStore.TruncateSummary(card.StructuredSummary, BotCardSnapshotStore.DefaultMaxSummaryChars);
        var header = $"[引用卡片结构化数据: kind={card.Kind}, title={title}, owner={owner}]";

        if (card.Kind == BotCardKind.MaiMaiChartGuide)
        {
            var refinementBlock = FormatQuotedChartGuideRefinementBlock(card, summary);
            if (!string.IsNullOrEmpty(refinementBlock))
            {
                return $"{header}\n{summary}\n{refinementBlock}";
            }
        }

        return $"{header}\n{summary}";
    }

    private static string FormatQuotedChartGuideRefinementBlock(BotCardSnapshot card, string existingSummary)
    {
        var sb = new StringBuilder();

        if (card.Payload is CompiledChartGuideState state)
        {
            if (!existingSummary.Contains("p1:s1", StringComparison.OrdinalIgnoreCase) && state.Notes.Count > 0)
            {
                var slices = MaiMaiChartGuideCompiler.SliceIntoSemanticPanels(state.Notes, state.AppliedPanelSplits);
                for (var pIdx = 0; pIdx < slices.Count; pIdx++)
                {
                    var sl = slices[pIdx];
                    var tokens = new List<string>(Math.Min(sl.Notes.Count, 12));
                    for (var sIdx = 0; sIdx < sl.Notes.Count && sIdx < 12; sIdx++)
                    {
                        var n = sl.Notes[sIdx];
                        var hand = string.IsNullOrEmpty(n.EffectiveHand) ? "留白" : n.EffectiveHand;
                        var body = n.Kind == "slide"
                            ? (n.SlideNotation ?? $"{n.Key}{n.SlideShape}{n.SlideEndButton}")
                            : $"{n.Key}{(n.IsBreak ? "b" : "")}{(n.IsEx ? "x" : "")}{(n.Kind == "hold" ? "h" : "")}";
                        tokens.Add($"p{pIdx + 1}:s{sIdx + 1}(#{n.GlobalIndex})={body}[{hand}]");
                    }
                    if (sl.Notes.Count > 12) tokens.Add($"...(+{sl.Notes.Count - 12})");
                    sb.Append($"[步序索引 盘{pIdx + 1}] ").AppendLine(string.Join(", ", tokens));
                }
            }

            sb.Append("[手序图局部微调说明: 已保留本段真谱 .ma2 状态；若用户要求改手/反手/调分盘/补提示，请调用 render_maimai_chart_guide(refine_quoted=true, hand_overrides=[\"panel:2=flip\" 或 \"p2:s1=L\"]) 保留全部音符出新图；若仅追问打法或防蹭要点，直接依据上方步序解答即可]");
            return sb.ToString();
        }

        if (card.Payload is MaiMaiChartGuideSpec spec && spec.Panels.Count > 0)
        {
            if (!existingSummary.Contains("p1:s1", StringComparison.OrdinalIgnoreCase))
            {
                for (var pIdx = 0; pIdx < spec.Panels.Count; pIdx++)
                {
                    var p = spec.Panels[pIdx];
                    if (p.Steps.Count == 0) continue;
                    var tokens = p.Steps.Take(12)
                        .Select((st, sIdx) => $"p{pIdx + 1}:s{sIdx + 1}={st.Key}[{(st.Hand is "L" or "R" or "B" ? st.Hand : "留白")}]");
                    sb.Append($"[步序索引 盘{pIdx + 1}] ").AppendLine(string.Join(", ", tokens));
                }
            }

            sb.Append("[手序图局部微调说明: 若用户要求改手/反手/补提示，可调用 render_maimai_chart_guide(refine_quoted=true, hand_overrides=[...]) 局部微调]");
            return sb.ToString();
        }

        return string.Empty;
    }

    public static void RecordSentReplyCardSnapshots(
        long location,
        long sentMessageId,
        BotCardSnapshot? quotedCardSnapshot,
        MaiMaiChartGuideOutcome? guideOutcome,
        long requesterQq,
        string? requesterName,
        BotCardSnapshotStore? cardSnapshotStore = null,
        TimeProvider? timeProvider = null)
    {
        var store = cardSnapshotStore ?? BotCardSnapshotStore.Default;
        var now = (timeProvider ?? TimeProvider.System).GetUtcNow();

        if (guideOutcome is { Succeeded: true })
        {
            var guideSnapshot = MaiMaiChartGuideTool.BuildCardSnapshot(guideOutcome, requesterQq, requesterName, now);
            store.Record(location, sentMessageId, guideSnapshot);
            return;
        }

        if (quotedCardSnapshot is not null)
        {
            store.LinkReplyToSnapshot(location, sentMessageId, quotedCardSnapshot);
        }
    }

    public static MessageChain BuildGuideReplyMessageChain(MaiMaiChartGuideOutcome guide, string? reply)
    {
        var imagePart = MessageDataImage.FromBase64(guide.ImageBase64!);
        var cleanReply = string.IsNullOrWhiteSpace(reply) ? null : reply.TrimStart('\r', '\n').TrimEnd();
        if (cleanReply is null)
        {
            return new MessageChain(imagePart);
        }

        return new MessageChain(imagePart, new MessageDataText($"\n{cleanReply}"));
    }

    private static bool TryGetMessageLocation(Message message, out long location)
    {
        switch (message.Type)
        {
            case MessageType.GroupMessage when message.GroupInfo is not null:
                location = message.GroupInfo.Id;
                return true;
            case MessageType.FriendMessage:
            case MessageType.TempMessage:
            case MessageType.StrangerMessage:
                location = message.Sender.Id;
                return true;
            default:
                location = 0;
                return false;
        }
    }

    private static string? FindAtDisplay(Message message, long targetQq)
    {
        if (message.MessageChain is null) return null;

        foreach (var seg in message.MessageChain.Messages)
        {
            if (seg is MessageDataAt at && at.Target == targetQq && !string.IsNullOrWhiteSpace(at.Display))
            {
                var cleaned = at.Display.Trim().TrimStart('@').Trim();
                if (!string.IsNullOrEmpty(cleaned) && !cleaned.All(char.IsDigit))
                {
                    return cleaned;
                }
            }
        }

        return null;
    }

    private static string ResolveMentionedDisplayName(
        Message message,
        long targetQq,
        string? explicitDisplay = null,
        MarisaChatContextBuffer? contextBuffer = null)
    {
        if (!string.IsNullOrWhiteSpace(explicitDisplay))
        {
            var cleaned = explicitDisplay.Trim().TrimStart('@').Trim();
            if (!string.IsNullOrEmpty(cleaned) && !cleaned.All(char.IsDigit))
            {
                return cleaned;
            }
        }

        if (TryGetMessageLocation(message, out var location))
        {
            var buffer = contextBuffer ?? ContextBuffer;
            if (buffer.TryResolveSenderName(location, targetQq, out var bufferedName) &&
                !bufferedName.All(char.IsDigit))
            {
                return bufferedName;
            }
        }

        return "被@群友";
    }

    public static string InjectAtPlaceholdersIfNeeded(
        Message message,
        string commandPrompt,
        long botQq = 0,
        MarisaChatContextBuffer? contextBuffer = null)
    {
        if (message.MessageChain is null) return commandPrompt;

        var hasOtherAt = false;
        foreach (var seg in message.MessageChain.Messages)
        {
            if (seg is MessageDataAt at && at.Target > 0 && at.Target != botQq)
            {
                hasOtherAt = true;
                break;
            }
        }

        if (!hasOtherAt) return commandPrompt;

        var sb = new StringBuilder();
        foreach (var seg in message.MessageChain.Messages)
        {
            if (seg is MessageDataText txt)
            {
                sb.Append(txt.Text);
            }
            else if (seg is MessageDataAt at && at.Target > 0 && at.Target != botQq)
            {
                var display = ResolveMentionedDisplayName(message, at.Target, at.Display, contextBuffer);
                sb.Append($" @{display} ");
            }
        }

        var rebuilt = sb.ToString().Trim();
        if (rebuilt.StartsWith("魔理沙", StringComparison.OrdinalIgnoreCase) &&
            !commandPrompt.TrimStart().StartsWith("魔理沙", StringComparison.OrdinalIgnoreCase))
        {
            rebuilt = rebuilt["魔理沙".Length..].Trim();
        }

        return string.IsNullOrWhiteSpace(rebuilt) ? commandPrompt : rebuilt;
    }

    public static Task<BuiltChatTurns> BuildTurnsAsync(
        Message message,
        string prompt,
        long? parentBotMessageId,
        IServiceProvider serviceProvider,
        MaiMaiPlayerScoreCache? playerScoreCache = null,
        IReadOnlyList<long>? mentionedQqs = null,
        BotCardSnapshotStore? cardSnapshotStore = null,
        MarisaChatSessionStore? sessionStore = null,
        MarisaChatContextBuffer? contextBuffer = null,
        TimeProvider? timeProvider = null)
        => BuildTurnsCoreAsync(
            message,
            prompt,
            parentBotMessageId,
            serviceProvider,
            playerScoreCache ?? MaiMaiPlayerScoreCache.Default,
            cardSnapshotStore ?? BotCardSnapshotStore.Default,
            sessionStore ?? Sessions,
            contextBuffer ?? ContextBuffer,
            timeProvider ?? TimeProvider.System,
            mentionedQqs);

    private static async Task<BuiltChatTurns> BuildTurnsCoreAsync(
        Message message,
        string prompt,
        long? parentBotMessageId,
        IServiceProvider serviceProvider,
        MaiMaiPlayerScoreCache scoreCache,
        BotCardSnapshotStore cardStore,
        MarisaChatSessionStore sessionStore,
        MarisaChatContextBuffer contextBuffer,
        TimeProvider timeProvider,
        IReadOnlyList<long>? mentionedQqs = null)
    {
        var currentMsgId = message.MessageId?.Id;
        var senderName = string.IsNullOrWhiteSpace(message.Sender.Name)
            ? message.Sender.Id.ToString()
            : message.Sender.Name;

        var candidateImages = new List<(string Label, MessageDataImage Image, bool IsExplicit)>();
        var preloadedExplicitImages = new List<(string Label, ChatImage Image)>();

        foreach (var img in ExtractImages(message))
        {
            candidateImages.Add(("当前消息附带图片", img, true));
        }

        // When replying directly to a Bot-generated image, feed that cached image into model vision & explicit refs.
        if (parentBotMessageId is { } parentDrawId && MarisaDraw.ImageCache.TryGet(message.Location, parentDrawId, out var cachedDraw))
        {
            preloadedExplicitImages.Add(("被引用的魔理沙生成图片", cachedDraw.Image));
        }

        MaiMaiB50Snapshot? quotedB50Snapshot = null;
        string? quotedB50MetadataBlock = null;
        BotCardSnapshot? quotedCardSnapshot = null;
        string? quotedCardContextBlock = null;
        if (parentBotMessageId is { } parentSessionId)
        {
            if (scoreCache.TryGetSessionB50Snapshot(message.Location, parentSessionId, out var inheritedB50))
            {
                quotedB50Snapshot = inheritedB50;
            }

            if (cardStore.TryGet(message.Location, parentSessionId, out var inheritedCard))
            {
                quotedCardSnapshot = inheritedCard;
                if (quotedB50Snapshot is null && inheritedCard.Payload is MaiMaiB50Snapshot payloadB50)
                {
                    quotedB50Snapshot = payloadB50;
                }

                // Keep structured card context available on follow-up turns (and when quoting a Bot-sent ChartGuide directly).
                if (quotedB50Snapshot is null || inheritedCard.Kind != BotCardKind.MaiMaiB50)
                {
                    quotedCardContextBlock = FormatQuotedCardContextBlock(inheritedCard);
                }
            }
        }

        string? quotedBlock = null;
        string? quotedForwardBlock = null;
        if (parentBotMessageId is null && message.QuoteId is { } quoteId)
        {
            if (MarisaDraw.ImageCache.TryGet(message.Location, quoteId, out var quotedDraw))
            {
                preloadedExplicitImages.Add(("被引用的魔理沙生成图片", quotedDraw.Image));
                quotedBlock = $"魔理沙: [画图生成] {quotedDraw.Prompt}";
            }
            else if (scoreCache.TryGetB50Snapshot(message.Location, quoteId, out var directB50))
            {
                // Hit Bot B50 / FilteredBest snapshot cache: inject structured metadata & skip loading the blurry B50 image into Vision.
                quotedB50Snapshot = directB50;
                quotedB50MetadataBlock = directB50.FormatPromptMetadata();
                quotedCardSnapshot = cardStore.TryGet(message.Location, quoteId, out var directB50Card)
                    ? directB50Card
                    : directB50.ToBotCardSnapshot();
            }
            else if (cardStore.TryGet(message.Location, quoteId, out var directCard))
            {
                // Hit universal BotCardSnapshotStore: inject structured card data & skip loading compressed QQ card image into Vision.
                quotedCardSnapshot = directCard;
                if (directCard.Kind == BotCardKind.MaiMaiB50 && directCard.Payload is MaiMaiB50Snapshot cardB50)
                {
                    quotedB50Snapshot = cardB50;
                    quotedB50MetadataBlock = cardB50.FormatPromptMetadata();
                }
                else
                {
                    quotedCardContextBlock = FormatQuotedCardContextBlock(directCard);
                }
            }
            else
            {
                var quoted = await ResolveQuotedMessageAsync(message.Location, quoteId, serviceProvider, contextBuffer);
                if (quoted is not null)
                {
                    var qName = string.IsNullOrWhiteSpace(quoted.Value.SenderName) ? "群友" : quoted.Value.SenderName;
                    if (!string.IsNullOrWhiteSpace(quoted.Value.ForwardId))
                    {
                        var expanded = await ExpandForwardTranscriptAsync(
                            quoted.Value.ForwardId,
                            serviceProvider.GetService<BotDriver.BotDriver>());

                        if (!string.IsNullOrEmpty(expanded.Transcript))
                        {
                            quotedForwardBlock = expanded.Transcript;
                        }

                        foreach (var (imgSender, img) in expanded.Images)
                        {
                            candidateImages.Add(($"合并转发({imgSender})中的图片", img, true));
                        }
                    }

                    if (quotedForwardBlock is null)
                    {
                        var qContent = MarisaChatContextBuffer.FormatEntryContent(quoted.Value.Text, quoted.Value.Images, quoted.Value.ForwardId);
                        if (!string.IsNullOrEmpty(qContent))
                        {
                            quotedBlock = $"{qName}: {qContent}";
                        }
                    }

                    foreach (var img in quoted.Value.Images)
                    {
                        candidateImages.Add(($"被引用的消息({qName})中的图片", img, true));
                    }
                }
            }
        }

        var includeGroupContext = message.Type == MessageType.GroupMessage;
        if (parentBotMessageId is { } pid && sessionStore.TryGetNode(pid, message.Location, out var parentNode))
        {
            if (timeProvider.GetUtcNow() - parentNode.CreatedAt > RecentContextWindow)
            {
                includeGroupContext = false;
            }
        }

        if (includeGroupContext && candidateImages.Count == 0 && preloadedExplicitImages.Count == 0 && quotedForwardBlock is null && quotedB50MetadataBlock is null && quotedCardContextBlock is null)
        {
            var recentImages = contextBuffer.GetRecentNonStickerImages(
                message.Location,
                AutoRecentImageWindow,
                MaxAutoRecentImages,
                excludeMessageId: currentMsgId);

            foreach (var item in recentImages)
            {
                var name = string.IsNullOrWhiteSpace(item.SenderName) ? "群友" : item.SenderName;
                var time = item.Timestamp.ToLocalTime().ToString("HH:mm");
                candidateImages.Add(($"群内近期图片({time} {name})", item.Image, false));
            }
        }

        var loadedImages = new List<ChatImage>();
        var loadedLabels = new List<string>();
        var explicitLoadedImages = new List<ChatImage>();
        var recentLoadedImages = new List<ChatImage>();

        foreach (var (label, preloaded) in preloadedExplicitImages)
        {
            if (loadedImages.Count >= MaxImagesPerRequest) break;
            loadedImages.Add(preloaded);
            loadedLabels.Add(label);
            explicitLoadedImages.Add(preloaded);
        }

        foreach (var (label, img, isExplicit) in candidateImages)
        {
            if (loadedImages.Count >= MaxImagesPerRequest) break;
            var loaded = await ChatImageLoader.LoadAsync(img);
            if (loaded is { } chatImg)
            {
                loadedImages.Add(chatImg);
                loadedLabels.Add(label);
                if (isExplicit) explicitLoadedImages.Add(chatImg);
                else recentLoadedImages.Add(chatImg);
            }
        }

        var effectivePrompt = string.IsNullOrWhiteSpace(prompt)
            ? (quotedB50MetadataBlock is not null
                ? "请帮我分析一下这张 B50 成绩图。"
                : quotedCardContextBlock is not null
                    ? (quotedCardSnapshot?.Kind == BotCardKind.MaiMaiChartGuide
                        ? "请结合这张手序图的真谱步序和手序帮我讲讲最容易打错的要点。"
                        : "请结合这张卡片的结构化数据帮我分析或锐评一下。")
                    : quotedForwardBlock is not null
                        ? "请总结这段合并转发的聊天记录。"
                        : loadedImages.Count > 0 ? "请看看这些图片并简短说明。" : "请结合引用的内容简短回复。")
            : prompt;

        var effectiveMentioned = mentionedQqs ?? ExtractMentionedPlayerQqs(message, ResolveBotQq(serviceProvider));
        var currentTurnText = BuildCurrentTurnPrompt(
            message,
            senderName,
            effectivePrompt,
            parentBotMessageId,
            includeGroupContext,
            quotedBlock,
            quotedForwardBlock,
            quotedB50MetadataBlock,
            quotedCardContextBlock,
            loadedLabels,
            currentMsgId,
            sessionStore,
            contextBuffer,
            effectiveMentioned);

        string sessionSummary;
        if (quotedB50Snapshot is not null && quotedB50MetadataBlock is not null)
        {
            sessionSummary = $"[引用魔理沙B50成绩图: {quotedB50Snapshot.Nickname} (Rating {quotedB50Snapshot.Summary.TotalRa})] {effectivePrompt}";
        }
        else if (quotedCardSnapshot is not null && quotedCardContextBlock is not null && parentBotMessageId is null)
        {
            sessionSummary = $"[引用魔理沙卡片({quotedCardSnapshot.Kind}): {quotedCardSnapshot.Title} / {quotedCardSnapshot.OwnerName}] {effectivePrompt}";
        }
        else if (quotedForwardBlock is not null)
        {
            var briefForward = quotedForwardBlock.Length > MaxForwardSummaryChars
                ? quotedForwardBlock[..MaxForwardSummaryChars] + "..."
                : quotedForwardBlock;
            sessionSummary = $"[引用合并转发]\n{briefForward}\n[提问] {effectivePrompt}";
        }
        else if (quotedBlock is not null)
        {
            sessionSummary = $"[引用 {quotedBlock}] {effectivePrompt}";
        }
        else
        {
            sessionSummary = effectivePrompt;
        }

        var turns = sessionStore.BuildHistory(
            parentBotMessageId,
            message.Location,
            currentTurnText,
            loadedImages.Count > 0 ? loadedImages : null);

        return new BuiltChatTurns(turns, sessionSummary, explicitLoadedImages, recentLoadedImages, quotedB50Snapshot, quotedCardSnapshot);
    }

    private static string BuildCurrentTurnPrompt(
        Message message,
        string senderName,
        string effectivePrompt,
        long? parentBotMessageId,
        bool includeGroupContext,
        string? quotedBlock,
        string? quotedForwardBlock,
        string? quotedB50MetadataBlock,
        string? quotedCardContextBlock,
        List<string> loadedImageLabels,
        long? currentMsgId,
        MarisaChatSessionStore sessionStore,
        MarisaChatContextBuffer contextBuffer,
        IReadOnlyList<long>? mentionedQqs = null)
    {
        var sb = new StringBuilder();

        if (includeGroupContext)
        {
            List<MarisaChatContextBuffer.Entry> recentEntries;
            if (parentBotMessageId is null)
            {
                recentEntries = contextBuffer.GetRecent(
                    message.Location,
                    MaxRecentMessages,
                    RecentContextWindow,
                    excludeMessageId: currentMsgId);
            }
            else
            {
                var sessionBotMsgIds = sessionStore.GetChainMessageIds(parentBotMessageId, message.Location);
                recentEntries = contextBuffer.GetRecent(
                        message.Location,
                        MaxRecentMessages + sessionBotMsgIds.Count,
                        RecentContextWindow,
                        excludeMessageId: currentMsgId)
                    .Where(e => !(e.IsBot && sessionBotMsgIds.Contains(e.MessageId)))
                    .TakeLast(MaxRecentMessages)
                    .ToList();
            }

            var transcript = MarisaChatContextBuffer.FormatTranscript(recentEntries);
            if (!string.IsNullOrEmpty(transcript))
            {
                sb.AppendLine(parentBotMessageId is null ? "[群聊最近记录]" : "[近期群聊记录]");
                sb.AppendLine(transcript);
                sb.AppendLine();
            }
        }

        if (!string.IsNullOrEmpty(quotedB50MetadataBlock))
        {
            sb.AppendLine("[引用的魔理沙B50成绩图精确元数据]");
            sb.AppendLine(quotedB50MetadataBlock);
            sb.AppendLine();
        }
        else if (!string.IsNullOrEmpty(quotedCardContextBlock))
        {
            sb.AppendLine(quotedCardContextBlock);
            sb.AppendLine();
        }
        else if (!string.IsNullOrEmpty(quotedForwardBlock))
        {
            sb.AppendLine("[引用的合并转发记录]");
            sb.AppendLine(quotedForwardBlock);
            sb.AppendLine();
        }
        else if (!string.IsNullOrEmpty(quotedBlock))
        {
            sb.AppendLine("[引用消息]");
            sb.AppendLine(quotedBlock);
            sb.AppendLine();
        }

        if (loadedImageLabels.Count > 0)
        {
            sb.Append("[附带图片: ").Append(string.Join("；", loadedImageLabels)).AppendLine("]");
        }

        if (mentionedQqs is { Count: > 0 })
        {
            var resolvedNames = mentionedQqs
                .Select(qq => ResolveMentionedDisplayName(message, qq, FindAtDisplay(message, qq), contextBuffer))
                .ToList();
            sb.Append("[当前消息@了群友: ")
              .Append(string.Join("、", resolvedNames))
              .AppendLine("；仅当用户确实在询问其舞萌/中二成绩、B50或牌子时，才调用查分工具（传 target=\"mentioned\" 或默认 target=\"auto\"，严禁传 username 或套用群聊历史里其他群友的水鱼账号名）；若用户在讨论、锐评或解构对方在群里的发言或图片，请直接结合群聊记录回复，不要拉取 B50]");
        }

        if (sb.Length == 0)
        {
            return effectivePrompt;
        }

        sb.Append(parentBotMessageId is null ? "[当前提问] " : "[当前追问] ")
          .Append(senderName)
          .Append(": ")
          .Append(effectivePrompt);

        return sb.ToString();
    }

    internal static async Task<(string SenderName, string Text, List<MessageDataImage> Images, string? ForwardId)?> ResolveQuotedMessageAsync(
        long location,
        long quoteId,
        IServiceProvider serviceProvider,
        MarisaChatContextBuffer? contextBuffer = null)
    {
        var buffer = contextBuffer ?? ContextBuffer;
        if (buffer.TryGet(location, quoteId, out var buffered))
        {
            return (buffered.SenderName, buffered.Text, buffered.Images.ToList(), buffered.ForwardId);
        }

        var driver = serviceProvider.GetService<BotDriver.BotDriver>();
        if (driver is null) return null;

        var fetched = await driver.GetMessageAsync(quoteId);
        if (fetched is null) return null;

        return (fetched.Sender.Name, fetched.Command.ToString().Trim(), ExtractImages(fetched), fetched.ForwardId);
    }

    public static async Task<(string Transcript, List<(string SenderName, MessageDataImage Image)> Images)> ExpandForwardTranscriptAsync(
        string forwardId,
        BotDriver.BotDriver? driver,
        int maxDepth = MaxForwardDepth,
        int maxNodes = MaxForwardNodes,
        int maxChars = MaxForwardChars)
    {
        var images = new List<(string SenderName, MessageDataImage Image)>();
        if (driver is null || string.IsNullOrWhiteSpace(forwardId))
            return (string.Empty, images);

        var sb = new StringBuilder();
        var visited = new HashSet<string>(StringComparer.Ordinal);
        var count = 0;
        var truncated = false;

        async Task AppendNodesAsync(IReadOnlyList<ForwardedMessageNode> nodes, int depth)
        {
            var indent = depth > 0 ? new string(' ', depth * 2) : string.Empty;
            foreach (var node in nodes)
            {
                if (count >= maxNodes || sb.Length >= maxChars)
                {
                    truncated = true;
                    return;
                }

                var sender = string.IsNullOrWhiteSpace(node.SenderName)
                    ? (node.SenderId != 0 ? node.SenderId.ToString() : "群友")
                    : node.SenderName;

                var hasNested = node.NestedForwardIds.Count > 0 || node.InlineNestedNodes.Count > 0;
                var body = MarisaChatContextBuffer.FormatEntryContent(node.Text, node.Images, hasNested ? "nested" : null);
                if (!string.IsNullOrEmpty(body))
                {
                    var timePrefix = node.Timestamp is { } ts ? $"{ts.ToLocalTime():HH:mm} " : string.Empty;
                    var line = $"{indent}{timePrefix}{sender}: {body}";
                    if (sb.Length + line.Length + 1 > maxChars)
                    {
                        var remaining = maxChars - sb.Length;
                        if (remaining > 20)
                        {
                            sb.Append(line[..remaining]);
                        }

                        truncated = true;
                        return;
                    }

                    sb.AppendLine(line);
                    count++;
                }

                foreach (var img in node.Images)
                {
                    if (!ChatImageLoader.IsSticker(img))
                    {
                        images.Add((sender, img));
                    }
                }

                if (hasNested)
                {
                    if (depth + 1 >= maxDepth)
                    {
                        sb.Append(indent).AppendLine("  [嵌套合并转发过深，已省略]");
                        continue;
                    }

                    if (node.InlineNestedNodes.Count > 0)
                    {
                        await AppendNodesAsync(node.InlineNestedNodes, depth + 1);
                    }

                    foreach (var nestedId in node.NestedForwardIds)
                    {
                        if (truncated) return;
                        if (!visited.Add(nestedId)) continue;
                        var nestedNodes = await driver.GetForwardMessagesAsync(nestedId);
                        if (nestedNodes is { Count: > 0 })
                        {
                            await AppendNodesAsync(nestedNodes, depth + 1);
                        }
                    }
                }
            }
        }

        if (visited.Add(forwardId))
        {
            var rootNodes = await driver.GetForwardMessagesAsync(forwardId);
            if (rootNodes is { Count: > 0 })
            {
                await AppendNodesAsync(rootNodes, 0);
            }
        }

        if (truncated)
        {
            sb.Append($"（转发记录过长，仅展示前 {count} 条）");
        }

        return (sb.ToString().TrimEnd(), images);
    }

    public override Task ExceptionHandler(Exception exception, Message message)
    {
        if (CommonExceptionHandler.TryHandleCommonException(exception, message))
        {
            return Task.CompletedTask;
        }

        switch (CommonExceptionHandler.UnwrapCommonException(exception))
        {
            case FlurlHttpTimeoutException:
            case TimeoutException:
                message.Reply("魔理沙请求超时了，请稍后再试");
                break;
            case FlurlHttpException e:
                message.Reply(e.StatusCode is { } code
                    ? $"AI 服务暂时异常（HTTP {code}），请稍后再试"
                    : "AI 服务网络暂时不可用，请稍后再试");
                break;
            default:
                return base.ExceptionHandler(exception, message);
        }

        return Task.CompletedTask;
    }
}
