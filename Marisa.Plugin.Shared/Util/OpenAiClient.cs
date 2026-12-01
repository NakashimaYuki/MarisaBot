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

public class OpenAiClient
{
    private static readonly Logger Logger = LogManager.GetCurrentClassLogger();
    private static readonly FlurlClient GeminiClient = CreateGeminiClient();

    public static readonly OpenAiClient Default = new OpenAiClient();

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
        => BuildGeminiRequest(systemPrompt, [new ChatTurn("user", userMessage)], thinking, enableWebSearch);

    public static JObject BuildGeminiRequest(string systemPrompt, IReadOnlyList<ChatTurn> history, ThinkingMode thinking, bool enableWebSearch)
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

        if (enableWebSearch)
        {
            request["tools"] = new JArray
            {
                new JObject { ["google_search"] = new JObject() }
            };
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
        CancellationToken cancellationToken = default)
        => ChatAsync(systemPrompt, [new ChatTurn("user", userMessage)], model, userId, auditUserId, thinking, enableWebSearch, cancellationToken);

    public async Task<string> ChatAsync(
        string systemPrompt,
        IReadOnlyList<ChatTurn> history,
        string? model = null,
        string? userId = null,
        long? auditUserId = null,
        ThinkingMode thinking = ThinkingMode.Default,
        bool enableWebSearch = false,
        CancellationToken cancellationToken = default)
    {
        var cfg = ConfigurationManager.Configuration.OpenAi;
        model ??= cfg.Model;

        if (IsGeminiEndpoint(cfg.Endpoint))
        {
            return await ChatGeminiAsync(cfg, systemPrompt, history, model, auditUserId ?? 0, thinking, enableWebSearch, cancellationToken);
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

        var response = await $"{cfg.Endpoint.TrimEnd('/')}/chat/completions"
            .WithHeader("Authorization", $"Bearer {cfg.ApiKey}")
            .PostJsonAsync(request, cancellationToken);

        var json = JObject.Parse(await response.GetStringAsync());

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
                usage["completion_tokens_details"]?["reasoning_tokens"]?.Value<int>());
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

    public static async Task<(string Output, JToken? UsageMetadata)> ReadGeminiSseResponseAsync(
        Stream stream,
        CancellationToken cancellationToken = default)
    {
        var outputBuilder = new StringBuilder();
        JToken? usageMetadata = null;
        string? lastReason = null;

        using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: false, leaveOpen: true);
        while (true)
        {
            var line = await reader.ReadLineAsync(cancellationToken);
            if (line is null) break;
            if (!line.StartsWith("data:", StringComparison.Ordinal)) continue;

            var data = line["data:".Length..].Trim();
            if (string.IsNullOrEmpty(data) || data == "[DONE]") continue;

            var chunk = JObject.Parse(data);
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
                    if (part["thought"]?.Value<bool>() == true) continue;
                    var text = part["text"]?.Value<string>();
                    if (!string.IsNullOrEmpty(text))
                    {
                        outputBuilder.Append(text);
                    }
                }
            }
        }

        var output = outputBuilder.ToString().Trim();
        if (string.IsNullOrEmpty(output))
        {
            throw new InvalidOperationException(
                string.IsNullOrWhiteSpace(lastReason)
                    ? "Gemini API returned empty response"
                    : $"Gemini API returned empty response ({lastReason})");
        }

        return (output, usageMetadata);
    }

    private static async Task<string> ChatGeminiAsync(
        OpenAIConfiguration cfg,
        string systemPrompt,
        IReadOnlyList<ChatTurn> history,
        string model,
        long auditUserId,
        ThinkingMode thinking,
        bool enableWebSearch,
        CancellationToken cancellationToken)
    {
        var url = BuildGeminiStreamGenerateContentUrl(cfg.Endpoint, model);
        var payload = BuildGeminiRequest(systemPrompt, history, thinking, enableWebSearch).ToString(Formatting.None);

        const int maxAttempts = 2;
        const int streamReadTimeoutSeconds = 30;

        for (var attempt = 1; attempt <= maxAttempts; attempt++)
        {
            var headerTimeoutSeconds = GetGeminiHeaderTimeoutSeconds(attempt);
            var sw = Stopwatch.StartNew();
            var stage = "headers";
            try
            {
                using var headerCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                headerCts.CancelAfter(TimeSpan.FromSeconds(headerTimeoutSeconds));

                var req = GeminiClient.Request(url)
                    .WithTimeout(headerTimeoutSeconds)
                    .WithHeader("x-goog-api-key", cfg.ApiKey);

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
                var (output, usage) = await ReadGeminiSseResponseAsync(stream, streamCts.Token);

                sw.Stop();
                Logger.Debug("Gemini stream succeeded on attempt {0}/{1} (headers={2}ms, total={3}ms)", attempt, maxAttempts, headersMs, sw.ElapsedMilliseconds);

                if (usage is not null)
                {
                    RecordUsageEntry(
                        model,
                        systemPrompt,
                        GetLatestUserPrompt(history),
                        output,
                        auditUserId,
                        usage["promptTokenCount"]?.Value<int>() ?? 0,
                        usage["candidatesTokenCount"]?.Value<int>() ?? 0,
                        usage["totalTokenCount"]?.Value<int>() ?? 0,
                        usage["thoughtsTokenCount"]?.Value<int>());
                }

                return output;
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

    public static int GetGeminiHeaderTimeoutSeconds(int attempt)
        => attempt <= 1 ? 25 : 50;

    public static bool IsTransientGeminiFailure(Exception ex)
        => ex switch
        {
            FlurlHttpTimeoutException => true,
            FlurlHttpException fhe => fhe.StatusCode is null or 502 or 503 or 504,
            TimeoutException => true,
            HttpRequestException => true,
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
        int? reasoningTokens)
    {
        using var realm = BotDbContext.OpenRealm();
        realm.Write(() =>
        {
            realm.AddWithAutoId(new OpenAiUsageRecord
            {
                UserId           = uid,
                Model            = usedModel,
                SystemPrompt     = prompt,
                UserPrompt       = userPrompt,
                Output           = output,
                PromptTokens     = promptTokens,
                CompletionTokens = completionTokens,
                TotalTokens      = totalTokens,
                ReasoningTokens  = reasoningTokens,
                Timestamp        = DateTimeOffset.UtcNow,
            });
        });
    }
}
