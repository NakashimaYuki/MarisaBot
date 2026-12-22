using System.Collections.Concurrent;
using System.Text;
using System.Text.RegularExpressions;
using Marisa.BotDriver.Entity.Message;
using Marisa.BotDriver.Entity.MessageData;
using Marisa.Configuration;
using Marisa.Plugin.Shared.Util;
using Microsoft.Extensions.DependencyInjection;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using NLog;

namespace Marisa.Plugin;

public readonly record struct MarisaDrawQuotaDecision(bool Allowed, string? DenialMessage, int UsedToday, int DailyLimit);

public sealed class MarisaDrawQuotaStore(
    TimeProvider? timeProvider = null,
    string? storagePath = null,
    Func<string?>? storagePathResolver = null)
{
    private sealed class QuotaFileState
    {
        public string Date { get; set; } = "";
        public Dictionary<long, int> DailyCounts { get; set; } = new();
    }

    private static readonly Logger Logger = LogManager.GetCurrentClassLogger();

    private readonly TimeProvider _timeProvider = timeProvider ?? TimeProvider.System;
    private readonly object _gate = new();
    private readonly Dictionary<long, int> _dailyCounts = new();
    private readonly Dictionary<long, DateTimeOffset> _lastSuccessUtc = new();
    private string _currentDate = "";
    private bool _loaded;

    public MarisaDrawQuotaDecision Check(
        long userId,
        int dailyLimit,
        int cooldownSeconds,
        IReadOnlyCollection<long>? adminUsers = null)
    {
        if (adminUsers is not null && adminUsers.Contains(userId))
        {
            return new MarisaDrawQuotaDecision(true, null, 0, dailyLimit);
        }

        var nowUtc = _timeProvider.GetUtcNow();
        var today = GetLocalDateKey(nowUtc);

        lock (_gate)
        {
            EnsureLoadedLocked(today);

            var used = _dailyCounts.GetValueOrDefault(userId);
            if (dailyLimit > 0 && used >= dailyLimit)
            {
                return new MarisaDrawQuotaDecision(
                    false,
                    $"今天画图额度已用完（每人每天限 {dailyLimit} 张），明天再来吧",
                    used,
                    dailyLimit);
            }

            if (cooldownSeconds > 0 && _lastSuccessUtc.TryGetValue(userId, out var last))
            {
                var elapsed = nowUtc - last;
                var cooldown = TimeSpan.FromSeconds(cooldownSeconds);
                if (elapsed < cooldown)
                {
                    var remaining = (int)Math.Ceiling((cooldown - elapsed).TotalSeconds);
                    return new MarisaDrawQuotaDecision(
                        false,
                        $"画图冷却中，请 {Math.Max(1, remaining)} 秒后再试",
                        used,
                        dailyLimit);
                }
            }

            return new MarisaDrawQuotaDecision(true, null, used, dailyLimit);
        }
    }

    public int RecordSuccess(long userId)
    {
        var nowUtc = _timeProvider.GetUtcNow();
        var today = GetLocalDateKey(nowUtc);

        lock (_gate)
        {
            EnsureLoadedLocked(today);

            var next = _dailyCounts.GetValueOrDefault(userId) + 1;
            _dailyCounts[userId] = next;
            _lastSuccessUtc[userId] = nowUtc;
            PersistLocked();
            return next;
        }
    }

    public void Clear()
    {
        lock (_gate)
        {
            _dailyCounts.Clear();
            _lastSuccessUtc.Clear();
            _currentDate = "";
            _loaded = true;
        }
    }

    private string GetLocalDateKey(DateTimeOffset utcNow)
        => TimeZoneInfo.ConvertTime(utcNow, _timeProvider.LocalTimeZone).ToString("yyyy-MM-dd");

    private string? GetStoragePath()
    {
        if (!string.IsNullOrWhiteSpace(storagePath)) return storagePath;
        if (storagePathResolver is null) return null;

        try { return storagePathResolver(); }
        catch { return null; }
    }

    private void EnsureLoadedLocked(string today)
    {
        if (!_loaded)
        {
            _loaded = true;
            _currentDate = today;

            var path = GetStoragePath();
            if (!string.IsNullOrWhiteSpace(path) && File.Exists(path))
            {
                try
                {
                    var state = JsonConvert.DeserializeObject<QuotaFileState>(File.ReadAllText(path));
                    if (state is not null && string.Equals(state.Date, today, StringComparison.Ordinal))
                    {
                        foreach (var (uid, count) in state.DailyCounts)
                        {
                            if (count > 0) _dailyCounts[uid] = count;
                        }
                    }
                }
                catch (Exception ex)
                {
                    Logger.Warn("Failed to load MarisaDraw quota from {0} ({1}: {2})", path, ex.GetType().Name, ex.Message);
                }
            }
        }

        if (!string.Equals(_currentDate, today, StringComparison.Ordinal))
        {
            _currentDate = today;
            _dailyCounts.Clear();
        }
    }

    private void PersistLocked()
    {
        var path = GetStoragePath();
        if (string.IsNullOrWhiteSpace(path)) return;

        try
        {
            var dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrWhiteSpace(dir)) Directory.CreateDirectory(dir);

            var tmp = $"{path}.{Guid.NewGuid():N}.tmp";
            var json = JsonConvert.SerializeObject(new QuotaFileState
            {
                Date = _currentDate,
                DailyCounts = new Dictionary<long, int>(_dailyCounts)
            }, Formatting.None);
            File.WriteAllText(tmp, json);
            File.Move(tmp, path, overwrite: true);
        }
        catch (Exception ex)
        {
            Logger.Warn("Failed to persist MarisaDraw quota to {0} ({1}: {2})", path, ex.GetType().Name, ex.Message);
        }
    }
}

public sealed class MarisaDrawImageCache(
    TimeProvider? timeProvider = null,
    TimeSpan? ttl = null,
    int maxEntries = 80)
{
    public sealed record Entry(
        long BotMessageId,
        long Location,
        ChatImage Image,
        string Prompt,
        DateTimeOffset CreatedAt);

    private readonly TimeProvider _timeProvider = timeProvider ?? TimeProvider.System;
    private readonly TimeSpan _ttl = ttl ?? TimeSpan.FromDays(7);
    private readonly object _gate = new();
    private readonly Dictionary<(long Location, long MessageId), Entry> _entries = new();

    public void Add(long location, long botMessageId, ChatImage image, string prompt)
    {
        var now = _timeProvider.GetUtcNow();
        lock (_gate)
        {
            _entries[(location, botMessageId)] = new Entry(botMessageId, location, image, prompt, now);
            PruneLocked(now);
        }
    }

    public bool TryGet(long location, long botMessageId, out Entry entry)
    {
        var now = _timeProvider.GetUtcNow();
        lock (_gate)
        {
            if (!_entries.TryGetValue((location, botMessageId), out entry!)) return false;
            if (now - entry.CreatedAt > _ttl)
            {
                _entries.Remove((location, botMessageId));
                return false;
            }
            return true;
        }
    }

    public void Clear()
    {
        lock (_gate) _entries.Clear();
    }

    private void PruneLocked(DateTimeOffset now)
    {
        if (_entries.Count <= maxEntries) return;

        var expired = _entries.Where(kv => now - kv.Value.CreatedAt > _ttl).Select(kv => kv.Key).ToList();
        foreach (var k in expired) _entries.Remove(k);

        if (_entries.Count <= maxEntries) return;

        var overflow = _entries.Count - maxEntries;
        var oldest = _entries.OrderBy(kv => kv.Value.CreatedAt).Take(overflow).Select(kv => kv.Key).ToList();
        foreach (var k in oldest) _entries.Remove(k);
    }
}

public sealed record MarisaDrawOutcome(
    string? ImageBase64,
    string? MimeType,
    string Prompt,
    string? ErrorMessage)
{
    public bool Succeeded => !string.IsNullOrWhiteSpace(ImageBase64);
}

public sealed class MarisaDrawToolCapture
{
    public MarisaDrawOutcome? Outcome { get; set; }
    public bool Triggered => Outcome is not null;
}

public static partial class MarisaDraw
{
    private const int MaxReferenceImages = 4;
    private const int MaxPromptChars = 1500;
    private const int MaxQuotedTextChars = 800;
    private const int MaxConcurrentDraws = 3;

    private const string DrawSystemPrompt =
        "你是一个高质量的 AI 绘图与修图助手，服务于 QQ 群聊用户。" +
        "严格遵循用户的画面描述与参考图要求：如果附带了参考图，默认在保持人物、构图与核心特征一致的前提下按要求修改或再创作；文字排版需清晰可读，尽量无乱码。" +
        "严禁生成任何在中国大陆互联网及 QQ 群中违规或可能触发封禁的画面，包括但不限于涉政敏感人物/标志、色情裸露与性暗示、血腥暴力、违法犯罪、赌博诈骗、违禁药品、极端仇恨、自残自杀，以及针对真实人物的恶意伪造/诽谤内容。" +
        "遇到上述违规请求时，拒绝生成图片，仅用一句简短纯文本中文说明不便生成即可，不要说教也不要复述敏感词。";

    private static readonly HashSet<string> SupportedAspectRatios = new(StringComparer.Ordinal)
    {
        "1:1", "16:9", "9:16", "4:3", "3:4", "3:2", "2:3", "4:5", "5:4", "21:9"
    };

    private static readonly Dictionary<string, string> AspectAliases = new(StringComparer.OrdinalIgnoreCase)
    {
        ["横图"] = "16:9",
        ["横屏"] = "16:9",
        ["宽屏"] = "16:9",
        ["竖图"] = "9:16",
        ["竖屏"] = "9:16",
        ["方图"] = "1:1",
        ["正方形"] = "1:1"
    };

    private static readonly ConcurrentDictionary<long, byte> InFlightUsers = new();
    private static readonly SemaphoreSlim ConcurrencyGate = new(MaxConcurrentDraws, MaxConcurrentDraws);

    public static readonly MarisaDrawQuotaStore Quota = new(storagePathResolver: ResolveQuotaStoragePath);
    public static readonly MarisaDrawImageCache ImageCache = new();

    private static string? ResolveQuotaStoragePath()
    {
        var dbDir = Path.GetDirectoryName(ConfigurationManager.Configuration.DatabasePath);
        return string.IsNullOrWhiteSpace(dbDir) ? null : Path.Combine(dbDir, "marisa-draw-quota.json");
    }

    public static bool IsExplicitDrawCommand(Message message)
    {
        var raw = message.Command.Span.TrimStart();
        if (!raw.StartsWith("魔理沙", StringComparison.OrdinalIgnoreCase)) return false;

        var afterPrefix = raw["魔理沙".Length..];
        if (afterPrefix.IsEmpty || !char.IsWhiteSpace(afterPrefix[0])) return false;

        return TryExtractDrawBody(afterPrefix.ToString(), out _);
    }

    /// <summary>
    ///     检查剥离「魔理沙」前缀后的命令是否以独立词「画图」开头，避免误拦「画图软件推荐」等普通问答。
    /// </summary>
    public static bool TryExtractDrawBody(string commandAfterPrefix, out string drawBody)
    {
        drawBody = "";
        var trimmed = commandAfterPrefix.TrimStart();
        if (!trimmed.StartsWith("画图", StringComparison.Ordinal)) return false;

        if (trimmed.Length == 2)
        {
            drawBody = "";
            return true;
        }

        if (!char.IsWhiteSpace(trimmed[2])) return false;

        drawBody = trimmed[2..].Trim();
        return true;
    }

    public static (string CleanPrompt, string? AspectRatio) ParsePromptAndAspectRatio(string rawBody)
    {
        var text = rawBody.Trim();
        if (string.IsNullOrEmpty(text)) return ("", null);

        string? aspectRatio = null;

        // 1. Explicit flag anywhere: --ar 16:9 / -ar 9:16 / 比例 16:9 / 比例:16:9
        text = ExplicitAspectRegex().Replace(text, m =>
        {
            if (aspectRatio is not null) return m.Value;
            var candidate = NormalizeAspectToken(m.Groups[1].Value);
            if (candidate is null) return m.Value;
            aspectRatio = candidate;
            return " ";
        }).Trim();

        // 2. Standalone leading ratio/alias token (e.g., "16:9 赛博朋克夜景" or "竖图 可爱猫娘")
        if (aspectRatio is null)
        {
            var leadingMatch = LeadingTokenRegex().Match(text);
            if (leadingMatch.Success)
            {
                var candidate = NormalizeAspectToken(leadingMatch.Groups[1].Value);
                if (candidate is not null)
                {
                    aspectRatio = candidate;
                    text = text[leadingMatch.Length..].Trim();
                }
            }
        }

        // 3. Standalone trailing ratio/alias token (e.g., "赛博朋克夜景 16:9")
        if (aspectRatio is null)
        {
            var trailingMatch = TrailingTokenRegex().Match(text);
            if (trailingMatch.Success)
            {
                var candidate = NormalizeAspectToken(trailingMatch.Groups[1].Value);
                if (candidate is not null)
                {
                    aspectRatio = candidate;
                    text = text[..trailingMatch.Index].Trim();
                }
            }
        }

        text = MultiSpaceRegex().Replace(text, " ").Trim();
        return (text, aspectRatio);
    }

    private static string? NormalizeAspectToken(string token)
    {
        var cleaned = token.Trim().Replace('：', ':');
        if (SupportedAspectRatios.Contains(cleaned)) return cleaned;
        return AspectAliases.TryGetValue(cleaned, out var mapped) ? mapped : null;
    }

    public delegate Task<GeminiImageResult> ImageGeneratorDelegate(
        string systemPrompt,
        string prompt,
        IReadOnlyList<ChatImage>? referenceImages,
        string? aspectRatio,
        long auditUserId,
        CancellationToken cancellationToken);

    public static async Task<MarisaDrawOutcome> ExecuteDrawCoreAsync(
        long userId,
        string prompt,
        IReadOnlyList<ChatImage>? referenceImages,
        string? aspectRatio,
        MarisaDrawQuotaStore? quotaStore = null,
        int? dailyLimitOverride = null,
        int? cooldownSecondsOverride = null,
        IReadOnlyCollection<long>? adminUsersOverride = null,
        ImageGeneratorDelegate? imageGenerator = null,
        CancellationToken cancellationToken = default)
    {
        var trimmedPrompt = (prompt ?? "").Trim();
        if (string.IsNullOrWhiteSpace(trimmedPrompt))
        {
            return new MarisaDrawOutcome(null, null, "", "请补充想画或想修改的画面描述");
        }

        if (trimmedPrompt.Length > MaxPromptChars)
        {
            return new MarisaDrawOutcome(null, null, trimmedPrompt, $"提示词过长（最多 {MaxPromptChars} 字），请精简后再试");
        }

        var normalizedRatio = string.IsNullOrWhiteSpace(aspectRatio) ? null : NormalizeAspectToken(aspectRatio);

        var cfg = imageGenerator is null ? ConfigurationManager.Configuration.OpenAi : null;
        var dailyLimit = dailyLimitOverride ?? cfg?.ImageDailyLimit ?? 8;
        var cooldownSeconds = cooldownSecondsOverride ?? cfg?.ImageCooldownSeconds ?? 30;
        var adminUsers = adminUsersOverride ?? cfg?.ImageAdminUsers;
        var activeQuota = quotaStore ?? Quota;

        if (!InFlightUsers.TryAdd(userId, 0))
        {
            return new MarisaDrawOutcome(null, null, trimmedPrompt, "你有一张图正在绘制中，请等这一张完成后再试");
        }

        var enteredGate = false;
        try
        {
            var decision = activeQuota.Check(userId, dailyLimit, cooldownSeconds, adminUsers);
            if (!decision.Allowed)
            {
                return new MarisaDrawOutcome(null, null, trimmedPrompt, decision.DenialMessage ?? "当前暂时无法画图，请稍后再试");
            }

            enteredGate = await ConcurrencyGate.WaitAsync(TimeSpan.FromSeconds(15), cancellationToken);
            if (!enteredGate)
            {
                return new MarisaDrawOutcome(null, null, trimmedPrompt, "当前画图排队人数较多，请稍后再试");
            }

            IReadOnlyList<ChatImage>? cappedRefs = referenceImages is { Count: > 0 }
                ? referenceImages.Take(MaxReferenceImages).ToList()
                : null;

            var result = imageGenerator is not null
                ? await imageGenerator(DrawSystemPrompt, trimmedPrompt, cappedRefs, normalizedRatio, userId, cancellationToken)
                : await OpenAiClient.Default.GenerateImageAsync(
                    DrawSystemPrompt,
                    trimmedPrompt,
                    referenceImages: cappedRefs,
                    aspectRatio: normalizedRatio,
                    auditUserId: userId,
                    cancellationToken: cancellationToken);

            if (string.IsNullOrWhiteSpace(result.ImageBase64))
            {
                return new MarisaDrawOutcome(null, null, trimmedPrompt, FormatRefusalMessage(result));
            }

            activeQuota.RecordSuccess(userId);
            var mime = string.IsNullOrWhiteSpace(result.MimeType) ? "image/jpeg" : result.MimeType;
            return new MarisaDrawOutcome(result.ImageBase64, mime, trimmedPrompt, null);
        }
        finally
        {
            if (enteredGate) ConcurrencyGate.Release();
            InFlightUsers.TryRemove(userId, out _);
        }
    }

    public static GeminiFunctionTool CreateChatDrawTool(
        long userId,
        IReadOnlyList<ChatImage> explicitReferenceImages,
        IReadOnlyList<ChatImage> recentGroupImages,
        MarisaDrawToolCapture capture,
        MarisaDrawQuotaStore? quotaStore = null,
        int? dailyLimitOverride = null,
        int? cooldownSecondsOverride = null,
        IReadOnlyCollection<long>? adminUsersOverride = null,
        ImageGeneratorDelegate? imageGenerator = null)
    {
        return new GeminiFunctionTool(
            "generate_image",
            "当且仅当用户明确要求生成、绘制、修改、P图或重绘一张新图片时调用此工具；严禁在用户只是闲聊、吐槽、识图/评价图片、询问画图软件/教程或索要提示词时调用。单次回复最多调用一次。",
            JObject.Parse("""
            {
              "type": "OBJECT",
              "properties": {
                "prompt": { "type": "STRING", "description": "清晰具体的中文画面描述或修图修改指令（请整合群聊上下文与引用信息，补全主体、构图与风格细节）" },
                "aspect_ratio": { "type": "STRING", "description": "可选画幅比例：1:1、16:9、9:16、4:3、3:4、3:2、2:3、4:5、5:4、21:9；改图或用户未要求比例时留空" },
                "use_reference_images": { "type": "BOOLEAN", "description": "是否基于当前附带图、引用图或刚生成的图进行修改/参考（纯文生图填 false；改图、P图或参考原图重绘填 true）" }
              },
              "required": ["prompt"]
            }
            """),
            async (args, ct) =>
            {
                if (capture.Triggered)
                {
                    return new JObject
                    {
                        ["shortCircuit"] = true,
                        ["terminalOutput"] = capture.Outcome?.Succeeded == true
                            ? "[IMAGE_GENERATED]"
                            : (capture.Outcome?.ErrorMessage ?? "未能生成图片")
                    };
                }

                var prompt = args["prompt"]?.Value<string>()?.Trim() ?? "";
                var aspectRatio = args["aspect_ratio"]?.Value<string>()?.Trim();
                var useRefs = args["use_reference_images"]?.Value<bool?>() ?? false;

                IReadOnlyList<ChatImage>? refs = null;
                if (useRefs)
                {
                    if (explicitReferenceImages.Count > 0) refs = explicitReferenceImages;
                    else if (recentGroupImages.Count > 0) refs = recentGroupImages;
                }

                var outcome = await ExecuteDrawCoreAsync(
                    userId,
                    prompt,
                    refs,
                    aspectRatio,
                    quotaStore,
                    dailyLimitOverride,
                    cooldownSecondsOverride,
                    adminUsersOverride,
                    imageGenerator,
                    ct);

                capture.Outcome = outcome;
                return new JObject
                {
                    ["shortCircuit"] = true,
                    ["terminalOutput"] = outcome.Succeeded
                        ? $"[IMAGE_GENERATED] {outcome.Prompt}"
                        : (outcome.ErrorMessage ?? "未能生成图片")
                };
            },
            IsTerminal: true);
    }

    public static void RecordSentDrawMessage(
        Message triggerMessage,
        long sentMessageId,
        long? parentBotMessageId,
        string userPromptSummary,
        string drawPrompt,
        string mimeType,
        string imageBase64)
    {
        ImageCache.Add(triggerMessage.Location, sentMessageId, new ChatImage(mimeType, imageBase64), drawPrompt);
        MarisaChat.Sessions.Record(
            sentMessageId,
            parentBotMessageId,
            triggerMessage.Location,
            userPromptSummary,
            $"[已生成图片] {drawPrompt}");
        MarisaChat.ContextBuffer.Add(new MarisaChatContextBuffer.Entry(
            sentMessageId,
            triggerMessage.Location,
            SenderId: 0,
            SenderName: "魔理沙",
            IsBot: true,
            Text: $"[画图生成] {drawPrompt}",
            Images: [],
            QuoteId: triggerMessage.MessageId?.Id,
            Timestamp: TimeProvider.System.GetUtcNow()));
    }

    public static async Task<MarisaPluginTaskState> HandleAsync(
        Message message,
        string rawBody,
        IServiceProvider serviceProvider)
    {
        var cfg = ConfigurationManager.Configuration.OpenAi;
        var dailyLimit = cfg.ImageDailyLimit;

        var (cleanPrompt, aspectRatio) = ParsePromptAndAspectRatio(rawBody);
        var attachedImages = MarisaChat.ExtractImages(message);
        var hasDirectOrQuotedTarget = attachedImages.Count > 0 || message.QuoteId is not null;

        if (string.IsNullOrWhiteSpace(cleanPrompt))
        {
            var hint = hasDirectOrQuotedTarget
                ? "请补充你想画或想修改的内容，例如：魔理沙 画图 把背景换成赛博朋克夜景"
                : BuildUsageHint(dailyLimit);
            message.Reply(hint);
            return MarisaPluginTaskState.CompletedTask;
        }

        var (refImages, quotedText) = await CollectReferencesAsync(message, attachedImages, serviceProvider);
        var finalPrompt = BuildFinalPrompt(cleanPrompt, quotedText, refImages.Count);

        var outcome = await ExecuteDrawCoreAsync(
            message.Sender.Id,
            finalPrompt,
            refImages.Count > 0 ? refImages : null,
            aspectRatio);

        if (!outcome.Succeeded)
        {
            message.Reply(outcome.ErrorMessage ?? "未能生成图片，请稍后再试");
            return MarisaPluginTaskState.CompletedTask;
        }

        var sentId = await message.ReplyWithIdAsync(
            new MessageChain(MessageDataImage.FromBase64(outcome.ImageBase64!)));

        if (sentId is { } id)
        {
            long? parentId = message.QuoteId is { } qid && MarisaChat.Sessions.Contains(qid, message.Location)
                ? qid
                : null;
            RecordSentDrawMessage(
                message,
                id,
                parentId,
                $"魔理沙 画图 {cleanPrompt}",
                cleanPrompt,
                outcome.MimeType ?? "image/jpeg",
                outcome.ImageBase64!);
        }

        return MarisaPluginTaskState.CompletedTask;
    }

    private static async Task<(List<ChatImage> Images, string? QuotedText)> CollectReferencesAsync(
        Message message,
        List<MessageDataImage> attachedImages,
        IServiceProvider serviceProvider)
    {
        var loaded = new List<ChatImage>();
        string? quotedText = null;

        // 1. Explicitly attached images in the current message
        foreach (var img in attachedImages)
        {
            if (loaded.Count >= MaxReferenceImages) break;
            var chatImg = await ChatImageLoader.LoadAsync(img);
            if (chatImg is { } ok) loaded.Add(ok);
        }

        // 2. Explicitly quoted message (cached Bot draw image first, then OneBot/ContextBuffer quoted image or text)
        if (message.QuoteId is { } quoteId)
        {
            if (ImageCache.TryGet(message.Location, quoteId, out var cached))
            {
                if (loaded.Count < MaxReferenceImages)
                {
                    loaded.Add(cached.Image);
                }
            }
            else
            {
                var quoted = await MarisaChat.ResolveQuotedMessageAsync(message.Location, quoteId, serviceProvider);
                if (quoted is not null)
                {
                    foreach (var img in quoted.Value.Images)
                    {
                        if (loaded.Count >= MaxReferenceImages) break;
                        var chatImg = await ChatImageLoader.LoadAsync(img);
                        if (chatImg is { } ok) loaded.Add(ok);
                    }

                    if (!string.IsNullOrWhiteSpace(quoted.Value.ForwardId) && loaded.Count < MaxReferenceImages)
                    {
                        var expanded = await MarisaChat.ExpandForwardTranscriptAsync(
                            quoted.Value.ForwardId,
                            serviceProvider.GetService<BotDriver.BotDriver>());

                        foreach (var (_, img) in expanded.Images)
                        {
                            if (loaded.Count >= MaxReferenceImages) break;
                            var chatImg = await ChatImageLoader.LoadAsync(img);
                            if (chatImg is { } ok) loaded.Add(ok);
                        }

                        if (loaded.Count == 0 && !string.IsNullOrWhiteSpace(expanded.Transcript))
                        {
                            quotedText = Truncate(expanded.Transcript, MaxQuotedTextChars);
                        }
                    }

                    if (quotedText is null && !string.IsNullOrWhiteSpace(quoted.Value.Text))
                    {
                        quotedText = Truncate(quoted.Value.Text, MaxQuotedTextChars);
                    }
                }
            }
        }

        return (loaded, quotedText);
    }

    internal static string BuildFinalPrompt(string cleanPrompt, string? quotedText, int refImageCount)
    {
        if (string.IsNullOrWhiteSpace(quotedText)) return cleanPrompt;

        var sb = new StringBuilder();
        sb.AppendLine("[参考引用文字]");
        sb.AppendLine(quotedText);
        sb.AppendLine();
        sb.Append(refImageCount > 0 ? "[结合附带图片与以上引用内容按此要求绘图] " : "[结合以上引用内容按此要求绘图] ");
        sb.Append(cleanPrompt);
        return sb.ToString();
    }

    private static string BuildUsageHint(int dailyLimit)
    {
        var limitNote = dailyLimit > 0 ? $"，每人每天限 {dailyLimit} 张" : "";
        return $"用法：魔理沙 画图 <画面描述>（可附带或引用图片改图，支持开头或结尾写 16:9 / 9:16 / 1:1 / 横图 / 竖图 指定比例{limitNote}）";
    }

    private static string FormatRefusalMessage(GeminiImageResult result)
    {
        if (!string.IsNullOrWhiteSpace(result.Text))
        {
            var clean = result.Text.Replace("\r", "").Replace("\n", " ").Trim();
            if (clean.Length > 180) clean = clean[..180] + "...";
            return clean;
        }

        return string.Equals(result.StopReason, "SAFETY", StringComparison.OrdinalIgnoreCase) ||
               string.Equals(result.StopReason, "IMAGE_SAFETY", StringComparison.OrdinalIgnoreCase) ||
               string.Equals(result.StopReason, "PROHIBITED_CONTENT", StringComparison.OrdinalIgnoreCase)
            ? "该画面描述触发了安全限制，请换个合规的描述再试"
            : "未能生成图片，请换一种更具体的描述再试";
    }

    private static string Truncate(string text, int maxChars)
        => text.Length <= maxChars ? text : text[..maxChars] + "...";

    [GeneratedRegex(@"(?:^|\s)(?:--?ar|比例)\s*[:：=]?\s*([0-9]+[:：][0-9]+|横图|横屏|宽屏|竖图|竖屏|方图|正方形)(?=\s|$)", RegexOptions.IgnoreCase)]
    private static partial Regex ExplicitAspectRegex();

    [GeneratedRegex(@"^([0-9]+[:：][0-9]+|横图|横屏|宽屏|竖图|竖屏|方图|正方形)(?=\s+|$)")]
    private static partial Regex LeadingTokenRegex();

    [GeneratedRegex(@"(?<=\s+)([0-9]+[:：][0-9]+|横图|横屏|宽屏|竖图|竖屏|方图|正方形)$")]
    private static partial Regex TrailingTokenRegex();

    [GeneratedRegex(@"\s{2,}")]
    private static partial Regex MultiSpaceRegex();
}
