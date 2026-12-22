using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Web;
using Flurl.Http;
using Marisa.Configuration;

namespace Marisa.Plugin.Shared.Lxns;

public static class LxnsOAuth
{
    private const string OAuthBaseUrl = "https://maimai.lxns.net/api/v0/oauth";
    private const string AuthPageUrl = "https://maimai.lxns.net/oauth/authorize";

    private static string ClientId => ConfigurationManager.Configuration.Lxns.Oauth.ClientId;

    // ── PKCE ──

    public static (string Verifier, string Challenge) GeneratePkcePair()
    {
        var bytes = new byte[32];
        RandomNumberGenerator.Fill(bytes);
        var verifier = Base64UrlEncode(bytes);
        var challenge = Base64UrlEncode(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));
        return (verifier, challenge);
    }

    private static string Base64UrlEncode(byte[] data)
    {
        return Convert.ToBase64String(data)
            .TrimEnd('=')
            .Replace('+', '-')
            .Replace('/', '_');
    }

    // ── 授权 URL ──

    public static string GetAuthorizationUrl(string codeChallenge, string state)
    {
        // 无回调模式: 填写应用信息中的回调地址, redirect_uri 必填但授权后不跳转而是显示码
        return $"{AuthPageUrl}?client_id={ClientId}&response_type=code&redirect_uri=urn:ietf:wg:oauth:2.0:oob&code_challenge={codeChallenge}&code_challenge_method=S256&state={HttpUtility.UrlEncode(state)}&scope=read_player";
    }

    // ── Token 交换 ──

    public static async Task<LxnsToken> ExchangeCode(
        string code,
        string codeVerifier,
        CancellationToken cancellationToken = default)
    {
        return await PostTokenRequestAsync(
            new
            {
                grant_type = "authorization_code",
                client_id = ClientId,
                redirect_uri = "urn:ietf:wg:oauth:2.0:oob",
                code,
                code_verifier = codeVerifier
            },
            fallbackRefreshToken: null,
            cancellationToken);
    }

    // ── Token 刷新 ──

    public static async Task<LxnsToken> RefreshToken(
        string refreshToken,
        CancellationToken cancellationToken = default)
    {
        return await PostTokenRequestAsync(
            new
            {
                grant_type = "refresh_token",
                client_id = ClientId,
                refresh_token = refreshToken
            },
            fallbackRefreshToken: refreshToken,
            cancellationToken);
    }

    private static async Task<LxnsToken> PostTokenRequestAsync(
        object payload,
        string? fallbackRefreshToken,
        CancellationToken cancellationToken)
    {
        IFlurlResponse response;
        try
        {
            response = await $"{OAuthBaseUrl}/token"
                .AllowAnyHttpStatus()
                .PostJsonAsync(payload, cancellationToken: cancellationToken);
        }
        catch (FlurlHttpException) when (cancellationToken.IsCancellationRequested)
        {
            cancellationToken.ThrowIfCancellationRequested();
            throw;
        }

        using (response)
        {
            var statusCode = (HttpStatusCode)response.StatusCode;
            var body = await response.GetStringAsync();
            return ParseTokenResponse(body, statusCode, fallbackRefreshToken);
        }
    }

    private static LxnsToken ParseTokenResponse(
        string body,
        HttpStatusCode statusCode,
        string? fallbackRefreshToken)
    {
        var isSuccess = (int)statusCode is >= 200 and < 300;
        JsonDocument? doc = null;
        try
        {
            if (!string.IsNullOrWhiteSpace(body))
            {
                doc = JsonDocument.Parse(body);
            }
        }
        catch (JsonException)
        {
            // 非 JSON 响应体（如网关 HTML 502/400）安全降级，不抛 JsonException
        }

        using (doc)
        {
            if (doc is { RootElement.ValueKind: JsonValueKind.Object })
            {
                var root = doc.RootElement;

                // 错误响应 (新 OAuth 标准格式)
                if (TryReadNonEmptyString(root, "error", out var errorCode))
                {
                    var desc = TryReadNonEmptyString(root, "error_description", out var ed)
                        ? ed
                        : errorCode;
                    throw new LxnsOAuthException(
                        errorCode,
                        $"[Lxns OAuth] {errorCode}: {desc}",
                        statusCode);
                }

                if (!isSuccess)
                {
                    var detail = TryReadNonEmptyString(root, "message", out var msg)
                        ? Truncate(msg, 200)
                        : $"HTTP {(int)statusCode}";
                    throw new HttpRequestException(
                        $"[Lxns OAuth] HTTP {(int)statusCode}: {detail}",
                        inner: null,
                        statusCode: statusCode);
                }

                // 优先读取顶层 fields (OAuth 2.0 标准), 回退 data 包装 (旧格式, 即将废弃)
                if (!root.TryGetProperty("access_token", out _) &&
                    root.TryGetProperty("data", out var d) &&
                    d.ValueKind == JsonValueKind.Object)
                {
                    root = d;
                }

                if (!TryReadNonEmptyString(root, "access_token", out var accessToken))
                {
                    throw new HttpRequestException(
                        "[Lxns OAuth] 令牌响应缺少有效 access_token",
                        inner: null,
                        statusCode: statusCode);
                }

                if (!TryReadExpiresIn(root, out var expiresIn))
                {
                    throw new HttpRequestException(
                        "[Lxns OAuth] 令牌响应缺少有效 expires_in",
                        inner: null,
                        statusCode: statusCode);
                }

                var refreshToken = TryReadNonEmptyString(root, "refresh_token", out var rt)
                    ? rt
                    : fallbackRefreshToken ?? "";

                return new LxnsToken
                {
                    AccessToken = accessToken,
                    RefreshToken = refreshToken,
                    ExpiresAt = DateTime.UtcNow.AddSeconds(expiresIn)
                };
            }

            if (!isSuccess)
            {
                throw new HttpRequestException(
                    $"[Lxns OAuth] HTTP {(int)statusCode}: 服务返回非 JSON 响应",
                    inner: null,
                    statusCode: statusCode);
            }

            throw new HttpRequestException(
                "[Lxns OAuth] 令牌响应不是有效 JSON 对象",
                inner: null,
                statusCode: statusCode);
        }
    }

    private static bool TryReadNonEmptyString(JsonElement root, string propertyName, out string value)
    {
        if (root.TryGetProperty(propertyName, out var el) && el.ValueKind == JsonValueKind.String)
        {
            var raw = el.GetString()?.Trim();
            if (!string.IsNullOrEmpty(raw))
            {
                value = raw;
                return true;
            }
        }

        value = "";
        return false;
    }

    private static bool TryReadExpiresIn(JsonElement root, out int expiresIn)
    {
        expiresIn = 0;
        if (!root.TryGetProperty("expires_in", out var value)) return false;

        if (value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out expiresIn))
        {
            return true;
        }

        if (value.ValueKind == JsonValueKind.String && int.TryParse(value.GetString(), out expiresIn))
        {
            return true;
        }

        return false;
    }

    private static string Truncate(string text, int maxLength)
    {
        return text.Length <= maxLength ? text : text[..maxLength];
    }
}

public sealed class LxnsOAuthException(string errorCode, string message, HttpStatusCode statusCode)
    : HttpRequestException(message, null, statusCode)
{
    public string ErrorCode { get; } = errorCode;

    public bool IsPermanentTokenRejection =>
        StatusCode == HttpStatusCode.Unauthorized ||
        string.Equals(ErrorCode, "invalid_grant", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(ErrorCode, "invalid_token", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(ErrorCode, "unauthorized_client", StringComparison.OrdinalIgnoreCase);
}

public class LxnsToken
{
    public string AccessToken { get; set; } = "";
    public string RefreshToken { get; set; } = "";
    public DateTime ExpiresAt { get; set; }

    public bool IsExpired => DateTime.UtcNow >= ExpiresAt;
}
