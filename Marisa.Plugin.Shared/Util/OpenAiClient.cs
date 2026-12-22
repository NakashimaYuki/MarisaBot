using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using Flurl.Http;
using Marisa.Configuration;
using Marisa.Database;
using Marisa.Database.Entity;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using NLog;

namespace Marisa.Plugin.Shared.Util;

public readonly record struct ChatImage(string MimeType, string Base64Data);

public readonly record struct ChatTurn(string Role, string Content, IReadOnlyList<ChatImage>? Images = null);

public sealed record GeminiFunctionTool(
    string Name,
    string Description,
    JObject ParametersSchema,
    Func<JObject, CancellationToken, Task<JObject>> Handler,
    bool IsTerminal = false);

public sealed record GeminiFunctionCall(
    string? Id,
    string Name,
    JObject Args);

public sealed record GeminiSseTurnResult(
    string OutputText,
    IReadOnlyList<GeminiFunctionCall> FunctionCalls,
    JObject? ModelContent,
    JToken? UsageMetadata,
    string? StopReason);

public sealed record GeminiUsageTotals(
    int PromptTokens,
    int CandidatesTokens,
    int TotalTokens,
    int? ThoughtsTokens,
    bool HasUsage);

public sealed record GeminiImageResult(
    string? ImageBase64,
    string? MimeType,
    string? Text,
    string? StopReason,
    GeminiUsageTotals Usage);

public sealed record GeminiChatExecutionResult(
    string Output,
    GeminiUsageTotals Usage,
    int ToolRounds,
    string RequestedModel,
    string ActualModel,
    bool UsedFallback,
    string FallbackModel);

public readonly record struct CircuitBreakerAttempt(bool Allowed, bool IsProbe);

public enum CircuitBreakerState
{
    Closed,
    Open,
    HalfOpen
}

public sealed class GeminiModelCircuitBreaker(
    TimeProvider? timeProvider = null,
    int failureThreshold = 2,
    TimeSpan? failureWindow = null,
    TimeSpan? openDuration = null)
{
    private sealed class ModelEntry
    {
        public Queue<DateTimeOffset> FailureTimestamps { get; } = new();
        public DateTimeOffset? OpenUntilUtc { get; set; }
        public bool ProbeInFlight { get; set; }
    }

    private readonly TimeProvider _timeProvider = timeProvider ?? TimeProvider.System;
    private readonly int _failureThreshold = Math.Max(1, failureThreshold);
    private readonly TimeSpan _failureWindow = failureWindow ?? TimeSpan.FromMinutes(2);
    private readonly TimeSpan _openDuration = openDuration ?? TimeSpan.FromMinutes(3);
    private readonly object _gate = new();
    private readonly Dictionary<string, ModelEntry> _entries = new(StringComparer.OrdinalIgnoreCase);

    public CircuitBreakerState GetState(string model)
    {
        var key = OpenAiClient.NormalizeGeminiModelName(model);
        var now = _timeProvider.GetUtcNow();
        lock (_gate)
        {
            if (!_entries.TryGetValue(key, out var entry) || entry.OpenUntilUtc is null)
            {
                return CircuitBreakerState.Closed;
            }

            return now < entry.OpenUntilUtc.Value
                ? CircuitBreakerState.Open
                : CircuitBreakerState.HalfOpen;
        }
    }

    public CircuitBreakerAttempt TryAcquireAttempt(string model)
    {
        var key = OpenAiClient.NormalizeGeminiModelName(model);
        var now = _timeProvider.GetUtcNow();

        lock (_gate)
        {
            if (!_entries.TryGetValue(key, out var entry) || entry.OpenUntilUtc is null)
            {
                return new CircuitBreakerAttempt(Allowed: true, IsProbe: false);
            }

            if (now < entry.OpenUntilUtc.Value)
            {
                return new CircuitBreakerAttempt(Allowed: false, IsProbe: false);
            }

            if (entry.ProbeInFlight)
            {
                return new CircuitBreakerAttempt(Allowed: false, IsProbe: false);
            }

            entry.ProbeInFlight = true;
            return new CircuitBreakerAttempt(Allowed: true, IsProbe: true);
        }
    }

    public void RecordSuccess(string model)
    {
        var key = OpenAiClient.NormalizeGeminiModelName(model);
        lock (_gate)
        {
            if (!_entries.TryGetValue(key, out var entry)) return;
            entry.FailureTimestamps.Clear();
            entry.OpenUntilUtc = null;
            entry.ProbeInFlight = false;
        }
    }

    public void RecordFailure(string model)
    {
        var key = OpenAiClient.NormalizeGeminiModelName(model);
        var now = _timeProvider.GetUtcNow();

        lock (_gate)
        {
            if (!_entries.TryGetValue(key, out var entry))
            {
                entry = new ModelEntry();
                _entries[key] = entry;
            }

            if (entry.ProbeInFlight)
            {
                entry.ProbeInFlight = false;
                entry.FailureTimestamps.Clear();
                entry.OpenUntilUtc = now + _openDuration;
                return;
            }

            if (entry.OpenUntilUtc is not null && now < entry.OpenUntilUtc.Value)
            {
                return;
            }

            var cutoff = now - _failureWindow;
            while (entry.FailureTimestamps.Count > 0 && entry.FailureTimestamps.Peek() < cutoff)
            {
                entry.FailureTimestamps.Dequeue();
            }

            entry.FailureTimestamps.Enqueue(now);
            if (entry.FailureTimestamps.Count >= _failureThreshold)
            {
                entry.FailureTimestamps.Clear();
                entry.OpenUntilUtc = now + _openDuration;
            }
        }
    }

    public void ReleaseProbe(string model)
    {
        var key = OpenAiClient.NormalizeGeminiModelName(model);
        lock (_gate)
        {
            if (_entries.TryGetValue(key, out var entry))
            {
                entry.ProbeInFlight = false;
            }
        }
    }

    public void Reset()
    {
        lock (_gate)
        {
            _entries.Clear();
        }
    }
}

public class OpenAiClient
{
    public const int PrimaryWithFallbackHeaderTimeoutSeconds = 15;
    public const int DefaultSseChunkIdleTimeoutSeconds = 20;

    private static readonly Logger Logger = LogManager.GetCurrentClassLogger();
    private static readonly FlurlClient GeminiClient = CreateGeminiClient();
    private static readonly TimeSpan UsagePruneInterval = TimeSpan.FromHours(6);
    private static long _lastUsagePruneTicks;

    public static readonly GeminiModelCircuitBreaker DefaultCircuitBreaker = new();
    public static readonly OpenAiClient Default = new OpenAiClient();

    public static string NormalizeGeminiModelName(string model)
    {
        var trimmed = (model ?? string.Empty).Trim();
        return trimmed.StartsWith("models/", StringComparison.OrdinalIgnoreCase)
            ? trimmed["models/".Length..]
            : trimmed;
    }

    public static IReadOnlyList<string> ResolveGeminiModelChain(string primaryModel, IEnumerable<string>? fallbackModels)
    {
        var result = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void TryAdd(string? raw)
        {
            var normalized = NormalizeGeminiModelName(raw ?? string.Empty);
            if (string.IsNullOrWhiteSpace(normalized)) return;
            if (seen.Add(normalized))
            {
                result.Add(normalized);
            }
        }

        TryAdd(primaryModel);
        if (fallbackModels is not null)
        {
            foreach (var fallback in fallbackModels)
            {
                TryAdd(fallback);
            }
        }

        return result;
    }

    public static IPAddress[] OrderAddressesIpv4First(IPAddress[] addresses, Random? shuffleRandom = null)
    {
        var ipv4 = addresses.Where(a => a.AddressFamily == AddressFamily.InterNetwork).ToArray();
        var other = addresses.Where(a => a.AddressFamily != AddressFamily.InterNetwork).ToArray();

        if (shuffleRandom is not null)
        {
            shuffleRandom.Shuffle(ipv4);
            shuffleRandom.Shuffle(other);
        }

        var result = new IPAddress[ipv4.Length + other.Length];
        ipv4.CopyTo(result, 0);
        other.CopyTo(result, ipv4.Length);
        return result;
    }

    private static FlurlClient CreateGeminiClient()
    {
        var handler = new SocketsHttpHandler
        {
            PooledConnectionLifetime = TimeSpan.FromMinutes(2),
            PooledConnectionIdleTimeout = TimeSpan.FromSeconds(60),
            ConnectCallback = ConnectIpv4FirstAsync
        };

        var httpClient = new HttpClient(handler)
        {
            Timeout = Timeout.InfiniteTimeSpan
        };

        return new FlurlClient(httpClient);
    }

    private static async ValueTask<Stream> ConnectIpv4FirstAsync(SocketsHttpConnectionContext context, CancellationToken ct)
    {
        var dnsAddresses = await Dns.GetHostAddressesAsync(context.DnsEndPoint.Host, ct);
        var addresses = OrderAddressesIpv4First(dnsAddresses, Random.Shared);
        Exception? lastError = null;

        foreach (var address in addresses)
        {
            var socket = new Socket(address.AddressFamily, SocketType.Stream, ProtocolType.Tcp)
            {
                NoDelay = true
            };

            var sw = Stopwatch.StartNew();
            try
            {
                using var connectCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                connectCts.CancelAfter(TimeSpan.FromSeconds(5));
                await socket.ConnectAsync(address, context.DnsEndPoint.Port, connectCts.Token);
                sw.Stop();
                Logger.Debug("Gemini TCP connected to {0}:{1} in {2}ms", address, context.DnsEndPoint.Port, sw.ElapsedMilliseconds);
                return new NetworkStream(socket, ownsSocket: true);
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                sw.Stop();
                Logger.Warn("Gemini TCP connect to {0}:{1} failed in {2}ms ({3}: {4})", address, context.DnsEndPoint.Port, sw.ElapsedMilliseconds, ex.GetType().Name, ex.Message);
                lastError = ex;
                socket.Dispose();
            }
        }

        throw lastError ?? new SocketException((int)SocketError.HostUnreachable);
    }

    public static bool IsGeminiEndpoint(string? endpoint)
        => Uri.TryCreate(endpoint, UriKind.Absolute, out var uri)
           && uri.Host.Equals("generativelanguage.googleapis.com", StringComparison.OrdinalIgnoreCase);

    public static string BuildGeminiGenerateContentUrl(string endpoint, string model)
    {
        var baseUrl = endpoint.TrimEnd('/');
        if (baseUrl.EndsWith("/openai", StringComparison.OrdinalIgnoreCase))
            baseUrl = baseUrl[..^"/openai".Length];

        var modelName = model.StartsWith("models/", StringComparison.OrdinalIgnoreCase)
            ? model["models/".Length..]
            : model;

        return $"{baseUrl}/models/{modelName}:generateContent";
    }

    public static string BuildGeminiStreamGenerateContentUrl(string endpoint, string model)
    {
        var baseUrl = endpoint.TrimEnd('/');
        if (baseUrl.EndsWith("/openai", StringComparison.OrdinalIgnoreCase))
            baseUrl = baseUrl[..^"/openai".Length];

        var modelName = model.StartsWith("models/", StringComparison.OrdinalIgnoreCase)
            ? model["models/".Length..]
            : model;

        return $"{baseUrl}/models/{modelName}:streamGenerateContent?alt=sse";
    }

    public static JObject BuildGeminiRequest(string systemPrompt, string userMessage, ThinkingMode thinking, bool enableWebSearch)
        => BuildGeminiRequest(systemPrompt, [new ChatTurn("user", userMessage)], thinking, enableWebSearch, functionTools: null);

    public static JObject BuildGeminiRequest(string systemPrompt, IReadOnlyList<ChatTurn> history, ThinkingMode thinking, bool enableWebSearch)
        => BuildGeminiRequest(systemPrompt, history, thinking, enableWebSearch, functionTools: null);

    public static JObject BuildGeminiRequest(
        string systemPrompt,
        IReadOnlyList<ChatTurn> history,
        ThinkingMode thinking,
        bool enableWebSearch,
        IReadOnlyList<GeminiFunctionTool>? functionTools)
    {
        var contents = new JArray();
        foreach (var turn in history)
        {
            var role = turn.Role.Equals("assistant", StringComparison.OrdinalIgnoreCase) ||
                       turn.Role.Equals("model", StringComparison.OrdinalIgnoreCase)
                ? "model"
                : "user";

            var parts = new JArray();
            if (!string.IsNullOrEmpty(turn.Content))
            {
                parts.Add(new JObject { ["text"] = turn.Content });
            }

            if (turn.Images is { Count: > 0 })
            {
                foreach (var img in turn.Images)
                {
                    parts.Add(new JObject
                    {
                        ["inlineData"] = new JObject
                        {
                            ["mimeType"] = img.MimeType,
                            ["data"] = img.Base64Data
                        }
                    });
                }
            }

            if (parts.Count == 0)
            {
                parts.Add(new JObject { ["text"] = string.Empty });
            }

            contents.Add(new JObject
            {
                ["role"] = role,
                ["parts"] = parts
            });
        }

        var request = new JObject
        {
            ["contents"] = contents
        };

        if (!string.IsNullOrWhiteSpace(systemPrompt))
        {
            request["systemInstruction"] = new JObject
            {
                ["parts"] = new JArray { new JObject { ["text"] = systemPrompt } }
            };
        }

        var hasFunctionTools = functionTools is { Count: > 0 };
        if (hasFunctionTools || enableWebSearch)
        {
            var tools = new JArray();
            if (hasFunctionTools)
            {
                var declarations = new JArray();
                foreach (var tool in functionTools!)
                {
                    declarations.Add(new JObject
                    {
                        ["name"] = tool.Name,
                        ["description"] = tool.Description,
                        ["parameters"] = tool.ParametersSchema.DeepClone()
                    });
                }

                tools.Add(new JObject { ["functionDeclarations"] = declarations });
            }

            if (enableWebSearch)
            {
                tools.Add(new JObject { ["google_search"] = new JObject() });
            }

            request["tools"] = tools;

            if (hasFunctionTools && enableWebSearch)
            {
                // Gemini 4 requires includeServerSideToolInvocations when mixing built-in google_search with functionDeclarations.
                request["toolConfig"] = new JObject
                {
                    ["includeServerSideToolInvocations"] = true
                };
            }
        }

        var thinkingLevel = thinking switch
        {
            ThinkingMode.Disabled => "LOW",
            ThinkingMode.Low      => "LOW",
            ThinkingMode.Medium   => "MEDIUM",
            ThinkingMode.High     => "HIGH",
            ThinkingMode.Max      => "HIGH",
            ThinkingMode.XHigh    => "HIGH",
            _                     => null
        };

        if (thinkingLevel is not null)
        {
            request["generationConfig"] = new JObject
            {
                ["thinkingConfig"] = new JObject
                {
                    ["thinkingLevel"] = thinkingLevel
                }
            };
        }

        return request;
    }

    public static string ExtractGeminiOutput(JObject root)
    {
        var parts = root["candidates"]?[0]?["content"]?["parts"] as JArray;
        if (parts is null || parts.Count == 0)
        {
            var blockReason = root["promptFeedback"]?["blockReason"]?.Value<string>()
                              ?? root["candidates"]?[0]?["finishReason"]?.Value<string>();
            throw new InvalidOperationException(
                string.IsNullOrWhiteSpace(blockReason)
                    ? "Gemini API returned empty response"
                    : $"Gemini API returned empty response ({blockReason})");
        }

        var text = string.Concat(parts
            .Where(p => p["thought"]?.Value<bool>() != true)
            .Select(p => p["text"]?.Value<string>())
            .Where(t => !string.IsNullOrEmpty(t)))
            .Trim();

        if (string.IsNullOrEmpty(text))
            throw new InvalidOperationException("Gemini API returned empty response");

        return text;
    }

    public Task<string> ChatAsync(
        string systemPrompt,
        string userMessage,
        string? model = null,
        string? userId = null,
        long? auditUserId = null,
        ThinkingMode thinking = ThinkingMode.Default,
        bool enableWebSearch = false,
        CancellationToken cancellationToken = default,
        IReadOnlyList<GeminiFunctionTool>? functionTools = null)
        => ChatAsync(systemPrompt, [new ChatTurn("user", userMessage)], model, userId, auditUserId, thinking, enableWebSearch, cancellationToken, functionTools);

    public async Task<string> ChatAsync(
        string systemPrompt,
        IReadOnlyList<ChatTurn> history,
        string? model = null,
        string? userId = null,
        long? auditUserId = null,
        ThinkingMode thinking = ThinkingMode.Default,
        bool enableWebSearch = false,
        CancellationToken cancellationToken = default,
        IReadOnlyList<GeminiFunctionTool>? functionTools = null)
    {
        var cfg = ConfigurationManager.Configuration.OpenAi;
        model ??= cfg.Model;

        if (IsGeminiEndpoint(cfg.Endpoint))
        {
            return await ChatGeminiAsync(cfg, systemPrompt, history, model, auditUserId ?? 0, thinking, enableWebSearch, functionTools, cancellationToken);
        }

        userId ??= Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(systemPrompt)));

        var messages = new List<object>(history.Count + 1);
        if (!string.IsNullOrWhiteSpace(systemPrompt))
        {
            messages.Add(new { role = "system", content = systemPrompt });
        }

        foreach (var turn in history)
        {
            messages.Add(new { role = turn.Role, content = turn.Content });
        }

        var (thinkType, effort) = GetThinkingParams();

        object request = (thinkType, effort) switch
        {
            (null, _)     => new { model, messages, user_id = userId },
            (_,    null)  => new { model, messages, thinking = new { type = thinkType }, user_id = userId },
            _             => new { model, messages, thinking = new { type = thinkType }, reasoning_effort = effort, user_id = userId },
        };

        var sw = Stopwatch.StartNew();
        var response = await $"{cfg.Endpoint.TrimEnd('/')}/chat/completions"
            .WithHeader("Authorization", $"Bearer {cfg.ApiKey}")
            .PostJsonAsync(request, cancellationToken);

        var json = JObject.Parse(await response.GetStringAsync());
        sw.Stop();

        var output = json["choices"]?[0]?["message"]?["content"]?.Value<string>()?.Trim()
                     ?? throw new InvalidOperationException("OpenAI API returned empty response");

        var latestUserPrompt = GetLatestUserPrompt(history);
        var usage = json["usage"];
        if (usage is not null)
        {
            RecordUsageEntry(
                model,
                systemPrompt,
                latestUserPrompt,
                output,
                auditUserId ?? 0,
                usage["prompt_tokens"]?.Value<int>() ?? 0,
                usage["completion_tokens"]?.Value<int>() ?? 0,
                usage["total_tokens"]?.Value<int>() ?? 0,
                usage["completion_tokens_details"]?["reasoning_tokens"]?.Value<int>(),
                sw.ElapsedMilliseconds,
                usedFallback: false,
                fallbackModel: string.Empty);
        }

        return output;

        (string? thinkType, string? effort) GetThinkingParams() => thinking switch
        {
            ThinkingMode.Disabled => ("disabled", null),
            ThinkingMode.Low     => ("enabled", "low"),
            ThinkingMode.Medium  => ("enabled", "medium"),
            ThinkingMode.High    => ("enabled", "high"),
            ThinkingMode.Max     => ("enabled", "max"),
            ThinkingMode.XHigh   => ("enabled", "xhigh"),
            _ => (null, null)
        };
    }

    public static async Task<GeminiSseTurnResult> ReadGeminiSseTurnAsync(
        Stream stream,
        CancellationToken cancellationToken = default,
        TimeSpan? chunkIdleTimeout = null)
    {
        var outputBuilder = new StringBuilder();
        var modelParts = new JArray();
        var functionCalls = new List<GeminiFunctionCall>();
        JToken? usageMetadata = null;
        string? lastReason = null;
        var idleTimeout = chunkIdleTimeout ?? TimeSpan.FromSeconds(DefaultSseChunkIdleTimeoutSeconds);
        var enforceIdleTimeout = idleTimeout > TimeSpan.Zero && idleTimeout != Timeout.InfiniteTimeSpan;

        using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: false, leaveOpen: true);
        while (true)
        {
            string? line;
            if (enforceIdleTimeout)
            {
                using var lineCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                lineCts.CancelAfter(idleTimeout);
                try
                {
                    line = await reader.ReadLineAsync(lineCts.Token);
                }
                catch (OperationCanceledException ex) when (!cancellationToken.IsCancellationRequested)
                {
                    throw new TimeoutException(
                        $"Gemini SSE stream idle timed out after {(int)Math.Ceiling(idleTimeout.TotalMilliseconds)}ms without receiving data",
                        ex);
                }
            }
            else
            {
                line = await reader.ReadLineAsync(cancellationToken);
            }

            if (line is null) break;
            if (!line.StartsWith("data:", StringComparison.Ordinal)) continue;

            var data = line["data:".Length..].Trim();
            if (string.IsNullOrEmpty(data) || data == "[DONE]") continue;

            JObject chunk;
            try
            {
                chunk = JObject.Parse(data);
            }
            catch (JsonException ex)
            {
                var preview = data.Length > 120 ? data[..120] + "..." : data;
                Logger.Warn("Skipping malformed Gemini SSE chunk ({0}): {1}", ex.Message, preview);
                continue;
            }

            if (chunk["usageMetadata"] is { } usage)
            {
                usageMetadata = usage;
            }

            var blockReason = chunk["promptFeedback"]?["blockReason"]?.Value<string>()
                              ?? chunk["candidates"]?[0]?["finishReason"]?.Value<string>();
            if (!string.IsNullOrWhiteSpace(blockReason))
            {
                lastReason = blockReason;
            }

            if (chunk["candidates"]?[0]?["content"]?["parts"] is JArray parts)
            {
                foreach (var part in parts)
                {
                    modelParts.Add(part.DeepClone());

                    if (part["functionCall"] is JObject fc)
                    {
                        var fcName = fc["name"]?.Value<string>();
                        if (!string.IsNullOrWhiteSpace(fcName))
                        {
                            var fcId = fc["id"]?.Value<string>();
                            var fcArgs = fc["args"] is JObject argsObj ? (JObject)argsObj.DeepClone() : new JObject();
                            functionCalls.Add(new GeminiFunctionCall(fcId, fcName, fcArgs));
                        }
                        continue;
                    }

                    if (part["thought"]?.Value<bool>() == true) continue;
                    var text = part["text"]?.Value<string>();
                    if (!string.IsNullOrEmpty(text))
                    {
                        outputBuilder.Append(text);
                    }
                }
            }
        }

        var modelContent = modelParts.Count > 0
            ? new JObject
            {
                ["role"] = "model",
                ["parts"] = modelParts
            }
            : null;

        return new GeminiSseTurnResult(
            outputBuilder.ToString().Trim(),
            functionCalls,
            modelContent,
            usageMetadata,
            lastReason);
    }

    public static async Task<(string Output, JToken? UsageMetadata)> ReadGeminiSseResponseAsync(
        Stream stream,
        CancellationToken cancellationToken = default)
    {
        var turn = await ReadGeminiSseTurnAsync(stream, cancellationToken);
        if (string.IsNullOrEmpty(turn.OutputText))
        {
            throw new InvalidOperationException(
                string.IsNullOrWhiteSpace(turn.StopReason)
                    ? "Gemini API returned empty response"
                    : $"Gemini API returned empty response ({turn.StopReason})");
        }

        return (turn.OutputText, turn.UsageMetadata);
    }

    public static async Task<(string Output, GeminiUsageTotals Usage, int ToolRounds)> ExecuteGeminiToolLoopAsync(
        JObject initialRequest,
        IReadOnlyList<GeminiFunctionTool>? functionTools,
        Func<JObject, CancellationToken, Task<GeminiSseTurnResult>> sendTurnAsync,
        int maxToolRounds = 6,
        int maxToolResponseChars = 12000,
        CancellationToken cancellationToken = default)
    {
        var request = (JObject)initialRequest.DeepClone();
        var toolMap = functionTools is { Count: > 0 }
            ? functionTools.ToDictionary(t => t.Name, StringComparer.Ordinal)
            : null;

        var totalPrompt = 0;
        var totalCandidates = 0;
        var totalTokens = 0;
        int? totalThoughts = null;
        var hasUsage = false;
        var toolRounds = 0;

        for (var round = 0; round <= maxToolRounds; round++)
        {
            var turn = await sendTurnAsync(request, cancellationToken);
            if (turn.UsageMetadata is { } usage)
            {
                hasUsage = true;
                totalPrompt += usage["promptTokenCount"]?.Value<int>() ?? 0;
                totalCandidates += usage["candidatesTokenCount"]?.Value<int>() ?? 0;
                totalTokens += usage["totalTokenCount"]?.Value<int>() ?? 0;
                if (usage["thoughtsTokenCount"]?.Value<int?>() is { } thoughts)
                {
                    totalThoughts = (totalThoughts ?? 0) + thoughts;
                }
            }

            if (toolMap is null || turn.FunctionCalls.Count == 0)
            {
                if (string.IsNullOrEmpty(turn.OutputText))
                {
                    throw new InvalidOperationException(
                        string.IsNullOrWhiteSpace(turn.StopReason)
                            ? "Gemini API returned empty response"
                            : $"Gemini API returned empty response ({turn.StopReason})");
                }

                return (
                    turn.OutputText,
                    new GeminiUsageTotals(totalPrompt, totalCandidates, totalTokens, totalThoughts, hasUsage),
                    toolRounds);
            }

            toolRounds++;
            var contents = (JArray)(request["contents"] ??= new JArray());
            if (turn.ModelContent is not null)
            {
                contents.Add(turn.ModelContent.DeepClone());
            }
            else
            {
                var fallbackParts = new JArray();
                foreach (var call in turn.FunctionCalls)
                {
                    var fcObj = new JObject
                    {
                        ["name"] = call.Name,
                        ["args"] = call.Args.DeepClone()
                    };
                    if (!string.IsNullOrEmpty(call.Id)) fcObj["id"] = call.Id;
                    fallbackParts.Add(new JObject { ["functionCall"] = fcObj });
                }

                contents.Add(new JObject { ["role"] = "model", ["parts"] = fallbackParts });
            }

            var responseParts = new JArray();
            string? shortCircuitOutput = null;
            foreach (var call in turn.FunctionCalls)
            {
                var toolSw = Stopwatch.StartNew();
                JObject resultObj;
                GeminiFunctionTool? matchedTool = null;
                if (!toolMap.TryGetValue(call.Name, out matchedTool))
                {
                    Logger.Warn("Gemini requested unknown tool {0}", call.Name);
                    resultObj = new JObject { ["error"] = $"Unknown tool: {call.Name}" };
                }
                else
                {
                    try
                    {
                        resultObj = await matchedTool.Handler(call.Args, cancellationToken) ?? new JObject();
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        Logger.Warn("Gemini tool {0} failed ({1}: {2})", call.Name, ex.GetType().Name, ex.Message);
                        resultObj = new JObject { ["error"] = $"Tool failed: {ex.Message}" };
                    }
                }

                toolSw.Stop();
                var serialized = resultObj.ToString(Formatting.None);
                Logger.Info("Gemini tool round {0}: {1}({2}) -> {3} chars in {4}ms",
                    toolRounds,
                    call.Name,
                    call.Args.ToString(Formatting.None),
                    serialized.Length,
                    toolSw.ElapsedMilliseconds);

                if (matchedTool is { IsTerminal: true } && resultObj["shortCircuit"]?.Value<bool>() == true)
                {
                    shortCircuitOutput = resultObj["terminalOutput"]?.Value<string>() ?? string.Empty;
                    break;
                }

                if (serialized.Length > maxToolResponseChars)
                {
                    resultObj = new JObject
                    {
                        ["truncated"] = true,
                        ["preview"] = serialized[..maxToolResponseChars]
                    };
                }

                var frObj = new JObject
                {
                    ["name"] = call.Name,
                    ["response"] = new JObject { ["result"] = resultObj }
                };
                if (!string.IsNullOrEmpty(call.Id))
                {
                    frObj["id"] = call.Id;
                }

                responseParts.Add(new JObject { ["functionResponse"] = frObj });
            }

            if (shortCircuitOutput is not null)
            {
                return (
                    shortCircuitOutput,
                    new GeminiUsageTotals(totalPrompt, totalCandidates, totalTokens, totalThoughts, hasUsage),
                    toolRounds);
            }

            contents.Add(new JObject
            {
                ["role"] = "user",
                ["parts"] = responseParts
            });

            if (toolRounds >= maxToolRounds)
            {
                if (responseParts.Count > 0 &&
                    responseParts[responseParts.Count - 1]?["functionResponse"]?["response"]?["result"] is JObject lastRes)
                {
                    lastRes["_roundLimitNotice"] = "已达本轮工具调用次数上限，工具将暂时关闭，请直接基于已查到的信息作答，切勿说工具掉线或连不上。";
                }
                StripFunctionDeclarations(request);
            }
        }

        throw new InvalidOperationException("Gemini tool loop exceeded maximum rounds");
    }

    private static void StripFunctionDeclarations(JObject request)
    {
        if (request["tools"] is JArray tools)
        {
            for (var i = tools.Count - 1; i >= 0; i--)
            {
                if (tools[i] is JObject toolObj && toolObj["functionDeclarations"] is not null)
                {
                    tools.RemoveAt(i);
                }
            }

            if (tools.Count == 0)
            {
                request.Remove("tools");
            }
        }

        request.Remove("toolConfig");
    }

    public static async Task<GeminiChatExecutionResult> ExecuteGeminiChatWithFallbackAsync(
        JObject initialRequest,
        string primaryModel,
        IReadOnlyList<string>? fallbackModels,
        IReadOnlyList<GeminiFunctionTool>? functionTools,
        Func<string, JObject, int, bool, CancellationToken, Task<GeminiSseTurnResult>> sendTurnForModelAsync,
        GeminiModelCircuitBreaker? circuitBreaker = null,
        int maxToolRounds = 6,
        int maxToolResponseChars = 12000,
        CancellationToken cancellationToken = default)
    {
        var modelChain = ResolveGeminiModelChain(primaryModel, fallbackModels);
        if (modelChain.Count == 0)
        {
            throw new ArgumentException("Primary Gemini model cannot be empty", nameof(primaryModel));
        }

        var breaker = circuitBreaker ?? DefaultCircuitBreaker;
        var primaryNormalized = modelChain[0];
        var actualModel = primaryNormalized;
        var usedFallback = false;
        var fallbackModel = string.Empty;
        var lockedStartIndex = 0;

        async Task<GeminiSseTurnResult> SendTurnWithCascadeAsync(JObject requestForRound, CancellationToken ct)
        {
            Exception? lastTransientError = null;

            for (var i = lockedStartIndex; i < modelChain.Count; i++)
            {
                var candidate = modelChain[i];
                var hasNextFallback = i < modelChain.Count - 1;

                var decision = new CircuitBreakerAttempt(Allowed: true, IsProbe: false);
                if (hasNextFallback)
                {
                    decision = breaker.TryAcquireAttempt(candidate);
                    if (!decision.Allowed)
                    {
                        Logger.Info(
                            "Gemini model {0} circuit is open; skipping directly to fallback {1}",
                            candidate,
                            modelChain[i + 1]);
                        continue;
                    }
                }

                var headerTimeoutSeconds = GetGeminiHeaderTimeoutSeconds(attempt: 1, hasFallback: hasNextFallback);
                var recordedOutcome = false;
                try
                {
                    var turn = await sendTurnForModelAsync(candidate, requestForRound, headerTimeoutSeconds, hasNextFallback, ct);
                    breaker.RecordSuccess(candidate);
                    recordedOutcome = true;

                    actualModel = candidate;
                    if (!candidate.Equals(primaryNormalized, StringComparison.OrdinalIgnoreCase))
                    {
                        usedFallback = true;
                        fallbackModel = candidate;
                        lockedStartIndex = i;
                    }

                    return turn;
                }
                catch (Exception ex) when (!ct.IsCancellationRequested && IsTransientGeminiFailure(ex))
                {
                    breaker.RecordFailure(candidate);
                    recordedOutcome = true;
                    lastTransientError = ex;

                    if (hasNextFallback)
                    {
                        Logger.Warn(
                            "Gemini model {0} failed transiently ({1}: {2}); falling back to {3} while preserving tool loop state",
                            candidate,
                            ex.GetType().Name,
                            ex.Message,
                            modelChain[i + 1]);
                        continue;
                    }

                    throw;
                }
                finally
                {
                    if (!recordedOutcome && decision.IsProbe)
                    {
                        breaker.ReleaseProbe(candidate);
                    }
                }
            }

            throw lastTransientError ?? new InvalidOperationException("All configured Gemini models failed unexpectedly");
        }

        var (output, usage, toolRounds) = await ExecuteGeminiToolLoopAsync(
            initialRequest,
            functionTools,
            SendTurnWithCascadeAsync,
            maxToolRounds: maxToolRounds,
            maxToolResponseChars: maxToolResponseChars,
            cancellationToken: cancellationToken);

        return new GeminiChatExecutionResult(
            output,
            usage,
            toolRounds,
            primaryNormalized,
            actualModel,
            usedFallback,
            fallbackModel);
    }

    private static async Task<string> ChatGeminiAsync(
        OpenAIConfiguration cfg,
        string systemPrompt,
        IReadOnlyList<ChatTurn> history,
        string model,
        long auditUserId,
        ThinkingMode thinking,
        bool enableWebSearch,
        IReadOnlyList<GeminiFunctionTool>? functionTools,
        CancellationToken cancellationToken)
    {
        var sw = Stopwatch.StartNew();
        var initialRequest = BuildGeminiRequest(systemPrompt, history, thinking, enableWebSearch, functionTools);

        var execution = await ExecuteGeminiChatWithFallbackAsync(
            initialRequest,
            model,
            cfg.FallbackModels,
            functionTools,
            (candidateModel, req, _, hasNextFallback, ct) =>
            {
                var url = BuildGeminiStreamGenerateContentUrl(cfg.Endpoint, candidateModel);
                return SendGeminiSseTurnWithRetryAsync(url, cfg.ApiKey, req, hasNextFallback, ct);
            },
            cancellationToken: cancellationToken);

        sw.Stop();

        if (execution.ToolRounds > 0 || execution.UsedFallback)
        {
            Logger.Info(
                "Gemini completed reply (requested={0}, actual={1}, usedFallback={2}, toolRounds={3}, elapsed={4}ms)",
                execution.RequestedModel,
                execution.ActualModel,
                execution.UsedFallback,
                execution.ToolRounds,
                sw.ElapsedMilliseconds);
        }

        if (execution.Usage.HasUsage)
        {
            RecordUsageEntry(
                execution.RequestedModel,
                systemPrompt,
                GetLatestUserPrompt(history),
                execution.Output,
                auditUserId,
                execution.Usage.PromptTokens,
                execution.Usage.CandidatesTokens,
                execution.Usage.TotalTokens,
                execution.Usage.ThoughtsTokens,
                sw.ElapsedMilliseconds,
                execution.UsedFallback,
                execution.FallbackModel);
        }

        return execution.Output;
    }

    private static async Task<GeminiSseTurnResult> SendGeminiSseTurnWithRetryAsync(
        string url,
        string apiKey,
        JObject request,
        bool hasNextFallback,
        CancellationToken cancellationToken)
    {
        var payload = request.ToString(Formatting.None);

        var maxAttempts = hasNextFallback ? 1 : 2;
        var streamReadTimeoutSeconds = hasNextFallback ? 60 : 90;

        for (var attempt = 1; attempt <= maxAttempts; attempt++)
        {
            var headerTimeoutSeconds = GetGeminiHeaderTimeoutSeconds(attempt, hasNextFallback);
            var sw = Stopwatch.StartNew();
            var stage = "headers";
            try
            {
                using var headerCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                headerCts.CancelAfter(TimeSpan.FromSeconds(headerTimeoutSeconds));

                var req = GeminiClient.Request(url)
                    .WithTimeout(headerTimeoutSeconds)
                    .WithHeader("x-goog-api-key", apiKey);

                if (attempt > 1)
                {
                    req = req.WithHeader("Connection", "close");
                }

                using var content = new StringContent(payload, Encoding.UTF8, "application/json");
                using var response = await req.SendAsync(
                    HttpMethod.Post,
                    content,
                    headerCts.Token,
                    HttpCompletionOption.ResponseHeadersRead);

                var headersMs = sw.ElapsedMilliseconds;
                stage = "stream";

                using var streamCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                streamCts.CancelAfter(TimeSpan.FromSeconds(streamReadTimeoutSeconds));

                await using var stream = await response.GetStreamAsync();
                var turn = await ReadGeminiSseTurnAsync(
                    stream,
                    streamCts.Token,
                    TimeSpan.FromSeconds(DefaultSseChunkIdleTimeoutSeconds));

                sw.Stop();
                Logger.Debug("Gemini stream succeeded on attempt {0}/{1} (headers={2}ms, total={3}ms, toolCalls={4})",
                    attempt, maxAttempts, headersMs, sw.ElapsedMilliseconds, turn.FunctionCalls.Count);

                return turn;
            }
            catch (OperationCanceledException ex) when (!cancellationToken.IsCancellationRequested)
            {
                sw.Stop();
                var timeoutEx = new TimeoutException($"Gemini stream timed out at {stage} after {sw.ElapsedMilliseconds}ms", ex);
                if (attempt < maxAttempts)
                {
                    Logger.Warn("Gemini attempt {0}/{1} timed out at {2} after {3}ms; retrying on fresh connection", attempt, maxAttempts, stage, sw.ElapsedMilliseconds);
                    await Task.Delay(500, cancellationToken);
                    continue;
                }

                Logger.Warn("Gemini attempt {0}/{1} timed out at {2} after {3}ms; giving up", attempt, maxAttempts, stage, sw.ElapsedMilliseconds);
                throw timeoutEx;
            }
            catch (Exception ex) when (attempt < maxAttempts && IsTransientGeminiFailure(ex) && !cancellationToken.IsCancellationRequested)
            {
                sw.Stop();
                var status = ex is FlurlHttpException fhe ? (fhe.StatusCode?.ToString() ?? "none") : "none";
                Logger.Warn(
                    "Gemini attempt {0}/{1} failed at {2} after {3}ms (status={4}, err={5}: {6}, inner={7}: {8}); retrying",
                    attempt,
                    maxAttempts,
                    stage,
                    sw.ElapsedMilliseconds,
                    status,
                    ex.GetType().Name,
                    ex.Message,
                    ex.InnerException?.GetType().Name ?? "none",
                    ex.InnerException?.Message ?? "none");
                await Task.Delay(500, cancellationToken);
            }
            catch (Exception ex)
            {
                sw.Stop();
                var status = ex is FlurlHttpException fhe ? (fhe.StatusCode?.ToString() ?? "none") : "none";
                Logger.Warn(
                    "Gemini attempt {0}/{1} failed at {2} after {3}ms (status={4}, err={5}: {6}, inner={7}: {8})",
                    attempt,
                    maxAttempts,
                    stage,
                    sw.ElapsedMilliseconds,
                    status,
                    ex.GetType().Name,
                    ex.Message,
                    ex.InnerException?.GetType().Name ?? "none",
                    ex.InnerException?.Message ?? "none");
                throw;
            }
        }

        throw new InvalidOperationException("Gemini request failed unexpectedly");
    }

    public static JObject BuildGeminiImageRequest(
        string systemPrompt,
        string prompt,
        IReadOnlyList<ChatImage>? referenceImages = null,
        string? aspectRatio = null,
        string imageSize = "1K")
    {
        var parts = new JArray();
        if (referenceImages is { Count: > 0 })
        {
            foreach (var img in referenceImages)
            {
                parts.Add(new JObject
                {
                    ["inlineData"] = new JObject
                    {
                        ["mimeType"] = img.MimeType,
                        ["data"] = img.Base64Data
                    }
                });
            }
        }

        parts.Add(new JObject { ["text"] = prompt });

        var imageConfig = new JObject();
        if (!string.IsNullOrWhiteSpace(imageSize))
        {
            imageConfig["imageSize"] = imageSize;
        }

        if (!string.IsNullOrWhiteSpace(aspectRatio))
        {
            imageConfig["aspectRatio"] = aspectRatio;
        }

        var generationConfig = new JObject
        {
            ["responseModalities"] = new JArray("TEXT", "IMAGE")
        };
        if (imageConfig.Count > 0)
        {
            generationConfig["imageConfig"] = imageConfig;
        }

        var request = new JObject
        {
            ["contents"] = new JArray
            {
                new JObject
                {
                    ["role"] = "user",
                    ["parts"] = parts
                }
            },
            ["generationConfig"] = generationConfig
        };

        if (!string.IsNullOrWhiteSpace(systemPrompt))
        {
            request["systemInstruction"] = new JObject
            {
                ["parts"] = new JArray { new JObject { ["text"] = systemPrompt } }
            };
        }

        return request;
    }

    public static GeminiImageResult ParseGeminiImageResponse(JObject root)
    {
        var stopReason = root["promptFeedback"]?["blockReason"]?.Value<string>()
                         ?? root["candidates"]?[0]?["finishReason"]?.Value<string>();

        string? imageBase64 = null;
        string? mimeType = null;
        var textBuilder = new StringBuilder();

        if (root["candidates"]?[0]?["content"]?["parts"] is JArray parts)
        {
            foreach (var part in parts)
            {
                if (part["thought"]?.Value<bool>() == true) continue;

                if (imageBase64 is null && part["inlineData"] is JObject inlineData)
                {
                    var data = inlineData["data"]?.Value<string>();
                    if (!string.IsNullOrWhiteSpace(data))
                    {
                        imageBase64 = data;
                        mimeType = inlineData["mimeType"]?.Value<string>() ?? "image/jpeg";
                        continue;
                    }
                }

                var text = part["text"]?.Value<string>();
                if (!string.IsNullOrEmpty(text))
                {
                    textBuilder.Append(text);
                }
            }
        }

        var usageNode = root["usageMetadata"];
        var usage = usageNode is not null
            ? new GeminiUsageTotals(
                usageNode["promptTokenCount"]?.Value<int>() ?? 0,
                usageNode["candidatesTokenCount"]?.Value<int>() ?? 0,
                usageNode["totalTokenCount"]?.Value<int>() ?? 0,
                usageNode["thoughtsTokenCount"]?.Value<int?>(),
                HasUsage: true)
            : new GeminiUsageTotals(0, 0, 0, null, HasUsage: false);

        var textOut = textBuilder.ToString().Trim();
        return new GeminiImageResult(
            imageBase64,
            mimeType,
            string.IsNullOrEmpty(textOut) ? null : textOut,
            stopReason,
            usage);
    }

    public async Task<GeminiImageResult> GenerateImageAsync(
        string systemPrompt,
        string prompt,
        IReadOnlyList<ChatImage>? referenceImages = null,
        string? aspectRatio = null,
        string? model = null,
        long? auditUserId = null,
        CancellationToken cancellationToken = default)
    {
        var cfg = ConfigurationManager.Configuration.OpenAi;
        if (!IsGeminiEndpoint(cfg.Endpoint))
        {
            throw new InvalidOperationException("当前未配置 Gemini API 端点，无法调用画图功能");
        }

        var resolvedModel = string.IsNullOrWhiteSpace(model)
            ? (string.IsNullOrWhiteSpace(cfg.ImageModel) ? "gemini-nano-banana-3" : cfg.ImageModel)
            : model;

        var url = BuildGeminiGenerateContentUrl(cfg.Endpoint, resolvedModel);
        var payload = BuildGeminiImageRequest(systemPrompt, prompt, referenceImages, aspectRatio, imageSize: "1K")
            .ToString(Formatting.None);

        const int maxAttempts = 2;

        for (var attempt = 1; attempt <= maxAttempts; attempt++)
        {
            var timeoutSeconds = attempt == 1 ? 60 : 90;
            var sw = Stopwatch.StartNew();
            try
            {
                using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                cts.CancelAfter(TimeSpan.FromSeconds(timeoutSeconds));

                var req = GeminiClient.Request(url)
                    .WithTimeout(timeoutSeconds)
                    .WithHeader("x-goog-api-key", cfg.ApiKey);

                if (attempt > 1)
                {
                    req = req.WithHeader("Connection", "close");
                }

                using var content = new StringContent(payload, Encoding.UTF8, "application/json");
                using var response = await req.SendAsync(HttpMethod.Post, content, cts.Token);
                var body = await response.GetStringAsync();
                var result = ParseGeminiImageResponse(JObject.Parse(body));

                sw.Stop();
                Logger.Info("Gemini image generation succeeded on attempt {0}/{1} (model={2}, elapsed={3}ms, hasImage={4}, refImages={5})",
                    attempt, maxAttempts, resolvedModel, sw.ElapsedMilliseconds, result.ImageBase64 is not null, referenceImages?.Count ?? 0);

                if (result.Usage.HasUsage)
                {
                    RecordUsageEntry(
                        resolvedModel,
                        systemPrompt,
                        prompt,
                        result.ImageBase64 is not null
                            ? $"[IMAGE:{result.MimeType} {result.ImageBase64.Length} b64 chars]" + (result.Text is not null ? $" {result.Text}" : "")
                            : (result.Text ?? $"[NO_IMAGE:{result.StopReason ?? "UNKNOWN"}]"),
                        auditUserId ?? 0,
                        result.Usage.PromptTokens,
                        result.Usage.CandidatesTokens,
                        result.Usage.TotalTokens,
                        result.Usage.ThoughtsTokens,
                        sw.ElapsedMilliseconds,
                        usedFallback: false,
                        fallbackModel: string.Empty);
                }

                return result;
            }
            catch (OperationCanceledException ex) when (!cancellationToken.IsCancellationRequested)
            {
                sw.Stop();
                var timeoutEx = new TimeoutException($"Gemini image generation timed out after {sw.ElapsedMilliseconds}ms", ex);
                if (attempt < maxAttempts)
                {
                    Logger.Warn("Gemini image attempt {0}/{1} timed out after {2}ms; retrying", attempt, maxAttempts, sw.ElapsedMilliseconds);
                    await Task.Delay(500, cancellationToken);
                    continue;
                }

                throw timeoutEx;
            }
            catch (Exception ex) when (attempt < maxAttempts && IsTransientGeminiFailure(ex) && !cancellationToken.IsCancellationRequested)
            {
                sw.Stop();
                Logger.Warn("Gemini image attempt {0}/{1} failed transiently after {2}ms ({3}: {4}); retrying",
                    attempt, maxAttempts, sw.ElapsedMilliseconds, ex.GetType().Name, ex.Message);
                await Task.Delay(500, cancellationToken);
            }
        }

        throw new InvalidOperationException("Gemini image generation failed unexpectedly");
    }

    public static int GetGeminiHeaderTimeoutSeconds(int attempt)
        => attempt <= 1 ? 25 : 50;

    public static int GetGeminiHeaderTimeoutSeconds(int attempt, bool hasFallback)
        => hasFallback ? PrimaryWithFallbackHeaderTimeoutSeconds : GetGeminiHeaderTimeoutSeconds(attempt);

    public static bool IsTransientGeminiFailure(Exception ex)
        => ex switch
        {
            FlurlHttpTimeoutException => true,
            FlurlHttpException fhe => fhe.StatusCode is null or 429 or 500 or 502 or 503 or 504,
            HttpRequestException hre => hre.StatusCode is null
                                        or HttpStatusCode.TooManyRequests
                                        or HttpStatusCode.InternalServerError
                                        or HttpStatusCode.BadGateway
                                        or HttpStatusCode.ServiceUnavailable
                                        or HttpStatusCode.GatewayTimeout,
            TimeoutException => true,
            IOException => true,
            _ => false
        };

    private static string GetLatestUserPrompt(IReadOnlyList<ChatTurn> history)
    {
        for (var i = history.Count - 1; i >= 0; i--)
        {
            if (history[i].Role.Equals("user", StringComparison.OrdinalIgnoreCase))
                return history[i].Content;
        }

        return history.Count > 0 ? history[^1].Content : string.Empty;
    }

    private static void RecordUsageEntry(
        string usedModel,
        string prompt,
        string userPrompt,
        string output,
        long uid,
        int promptTokens,
        int completionTokens,
        int totalTokens,
        int? reasoningTokens,
        long durationMs = 0,
        bool usedFallback = false,
        string? fallbackModel = null)
    {
        var nowUtc = DateTimeOffset.UtcNow;
        var shouldPrune = ShouldRunUsagePrune(nowUtc);

        using var realm = BotDbContext.OpenRealm();
        realm.Write(() =>
        {
            realm.AddWithAutoId(new OpenAiUsageRecord
            {
                UserId           = uid,
                Model            = usedModel ?? string.Empty,
                PromptHash       = OpenAiUsageRecord.ComputePromptHash(prompt),
                UserPrompt       = OpenAiUsageRecord.TruncatePreview(userPrompt),
                Output           = OpenAiUsageRecord.TruncatePreview(output),
                PromptTokens     = promptTokens,
                CompletionTokens = completionTokens,
                TotalTokens      = totalTokens,
                ReasoningTokens  = reasoningTokens,
                DurationMs       = Math.Max(0, durationMs),
                UsedFallback     = usedFallback,
                FallbackModel    = fallbackModel ?? string.Empty,
                Timestamp        = nowUtc,
            });

            if (shouldPrune)
            {
                BotDbContext.PruneExpiredOpenAiUsageRecords(realm, nowUtc);
            }
        });
    }

    private static bool ShouldRunUsagePrune(DateTimeOffset nowUtc)
    {
        var nowTicks = nowUtc.UtcTicks;
        var prevTicks = Interlocked.Read(ref _lastUsagePruneTicks);
        if (prevTicks != 0 && nowTicks - prevTicks < UsagePruneInterval.Ticks)
        {
            return false;
        }

        return Interlocked.CompareExchange(ref _lastUsagePruneTicks, nowTicks, prevTicks) == prevTicks;
    }
}
