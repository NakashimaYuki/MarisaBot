using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using Flurl.Http;
using Marisa.Plugin.Shared.DivingFish;
using Marisa.Plugin.Shared.Interface;
using Marisa.Plugin.Shared.Lxns;
using Marisa.Plugin.Shared.MaiMaiDx;

namespace Marisa.Plugin.Shared.Util;

/// <summary>
///     统一面向用户的中文友好错误格式化层。
///     消灭英文 Timeout / 403 forbidden / 裸异常 e.Message / 裸降级 URL / 缺前缀的 bind 提示，
///     并为落雪 400 提供四类自助排查引导。
/// </summary>
public static class UserFriendlyErrorFormatter
{
    private static readonly Regex BareBindRegex = new(
        @"(?<![A-Za-z0-9_./\-]|mai\s+|chu\s+|maimai\s+|chunithm\s+)\bbind\b",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex RawProberTagRegex = new(
        @"^\[(?:Lxns(?:\s+OAuth)?|DivingFish(?:\s+OAuth)?)\]\s*",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    public static string Format(Exception exception, string commandPrefix = "mai")
    {
        return TryFormat(exception, commandPrefix, out var message)
            ? message
            : "处理请求时出现了一点问题，请稍后重试。";
    }

    public static bool TryFormat(Exception exception, string commandPrefix, out string userMessage)
    {
        var prefix = NormalizePrefix(commandPrefix);
        var unwrapped = CommonExceptionHandler.UnwrapCommonException(exception);

        switch (unwrapped)
        {
            case WebRenderFailedException:
                userMessage = "图片渲染暂时超时或失败，请稍后重试。";
                return true;

            case NotSupportedException unsupported:
                userMessage = string.IsNullOrWhiteSpace(unsupported.Message)
                    ? "当前暂不支持该操作。"
                    : NormalizeBindHint(unsupported.Message, prefix);
                return true;

            case ProberFailureException pfe:
                userMessage = FormatProberFailure(pfe, prefix);
                return true;

            case LxnsOAuthException loe:
                userMessage = FormatLxnsOAuthException(loe, prefix);
                return true;

            case DivingFishNotBoundException:
                userMessage = $"未绑定水鱼查分器，请先发送「{prefix} bind 水鱼」完成绑定。";
                return true;

            case MaiScoreHubApiException mshEx:
                userMessage = FormatMshException(mshEx, prefix);
                return true;

            case FlurlHttpTimeoutException:
            case TimeoutException:
                userMessage = "请求查分器超时，服务器响应较慢，请稍后再试。";
                return true;

            case FlurlHttpException fhe:
                userMessage = FormatFlurlException(fhe, prefix);
                return true;

            case HttpRequestException hre:
                userMessage = FormatHttpRequestException(hre, prefix);
                return true;

            case JsonException:
            case Newtonsoft.Json.JsonException:
                userMessage = "查分器返回的数据格式异常（可能正在维护），请稍后重试。";
                return true;

            default:
                userMessage = string.Empty;
                return false;
        }
    }

    /// <summary>落雪 400 四类自助排查引导。</summary>
    public static string FormatLxnsBadRequestGuide(string commandPrefix = "mai", bool isOAuth = true)
    {
        var prefix = NormalizePrefix(commandPrefix);
        var title = isOAuth
            ? "落雪 OAuth 请求被拒绝（400），请按以下 4 点自查："
            : "落雪查分器请求异常（400），请按以下 4 点自查：";

        return $"{title}\n" +
               "1. 未绑定游戏账号：请先在落雪官网绑定好友码/游戏账号，并至少同步一次成绩；\n" +
               $"2. 授权失效或范围异常：发送「{prefix} bind 落雪」重新完成 OAuth 授权；\n" +
               "3. 未关联 QQ 或未公开：查询他人时需对方在落雪官网关联 QQ 并开启公开查询；\n" +
               "4. 服务端临时拒绝：若上述均已确认正常，请稍后重试。";
    }

    /// <summary>把缺少插件前缀的裸 bind 补全为「{prefix} bind」。</summary>
    public static string NormalizeBindHint(string text, string commandPrefix = "mai")
    {
        if (string.IsNullOrWhiteSpace(text)) return text;
        var prefix = NormalizePrefix(commandPrefix);
        var cleaned = RawProberTagRegex.Replace(text.Trim(), string.Empty);
        return BareBindRegex.Replace(cleaned, $"{prefix} bind");
    }

    private static string FormatProberFailure(ProberFailureException pfe, string prefix)
    {
        var source = pfe.SourceDisplayName;
        return pfe.Kind switch
        {
            ProberFailureKind.NotBound => pfe.Source switch
            {
                ProberSource.DivingFish => $"未绑定水鱼查分器，或查不到该玩家。请先发送「{prefix} bind 水鱼」完成绑定。",
                ProberSource.Lxns       => $"未绑定落雪查分器，请先发送「{prefix} bind 落雪」完成 OAuth 授权。",
                _                       => $"未绑定{source}，或查不到该玩家。请先发送「{prefix} bind」完成绑定。"
            },
            ProberFailureKind.AuthExpired => pfe.Source switch
            {
                ProberSource.DivingFish  => $"水鱼 OAuth 授权已失效，请重新发送「{prefix} bind 水鱼」完成授权。",
                ProberSource.Lxns        => $"落雪 OAuth 授权已失效，请重新发送「{prefix} bind 落雪」重新授权。",
                ProberSource.MaiScoreHub => $"MSH 登录已失效，请重新发送「{prefix} 导」登录。",
                _                        => $"{source}授权已失效，请重新发送「{prefix} bind」完成绑定。"
            },
            ProberFailureKind.ForbiddenOrPrivate => (pfe.Source, pfe.IsOAuth) switch
            {
                (ProberSource.Lxns, true)       => $"落雪拒绝访问成绩（权限不足或已撤权），请重新发送「{prefix} bind 落雪」授权并检查落雪账号隐私设置。",
                (ProberSource.DivingFish, true) => $"水鱼拒绝访问成绩（授权范围不足或未同意协议），请重新发送「{prefix} bind 水鱼」或检查水鱼账号设置。",
                _                               => "无法读取成绩：对方可能未公开成绩，或尚未完成授权绑定。"
            },
            ProberFailureKind.BadRequest => pfe.Source switch
            {
                ProberSource.Lxns       => FormatLxnsBadRequestGuide(prefix, pfe.IsOAuth),
                ProberSource.DivingFish => $"水鱼查分器拒绝了请求（未查到玩家或参数无效），请确认账号已注册并发送「{prefix} bind 水鱼」绑定。",
                _                       => $"{source}拒绝了本次请求，请检查绑定状态或稍后重试。"
            },
            ProberFailureKind.NotFound => pfe.Source switch
            {
                ProberSource.Lxns   => $"落雪查分器未找到该玩家数据，请确认已在落雪官网绑定游戏账号并同步过成绩（或发送「{prefix} bind 落雪」）。",
                ProberSource.Wahlap => $"未查询到华立 NET 数据（可能网络波动或未绑定），建议发送「{prefix} bind」改绑水鱼或落雪。",
                _                   => $"在{source}未找到对应玩家或成绩记录。"
            },
            ProberFailureKind.RateLimited         => $"{source}查询过于频繁或今日额度已达上限，请稍后再试。",
            ProberFailureKind.ServiceUnavailable  => $"{source}服务暂时不可用或正在维护，请稍后再试。",
            ProberFailureKind.Timeout             => $"连接{source}超时，服务器响应较慢，请稍后重试。",
            ProberFailureKind.InvalidResponse     => $"{source}返回了异常数据（可能正在维护或网关故障），请稍后重试。",
            ProberFailureKind.DevTokenInvalid     => "查分器开发者令牌失效，请联系机器人管理员处理。",
            ProberFailureKind.LegacyApiDeprecated => $"水鱼旧版接口已停用，请发送「{prefix} bind 水鱼」完成 OAuth 绑定，或联系管理员配置。",
            ProberFailureKind.NetworkError        => $"连接{source}失败，网络波动中，请稍后重试。",
            _                                     => $"{source}查询失败，请稍后重试。"
        };
    }

    private static string FormatLxnsOAuthException(LxnsOAuthException loe, string prefix)
    {
        if (loe.IsPermanentTokenRejection)
        {
            return $"落雪 OAuth 授权已失效，请重新发送「{prefix} bind 落雪」完成授权。";
        }

        if (loe.StatusCode == HttpStatusCode.BadRequest)
        {
            return FormatLxnsBadRequestGuide(prefix, isOAuth: true);
        }

        if (loe.StatusCode is HttpStatusCode.TooManyRequests)
        {
            return "落雪授权请求过于频繁，请稍后再试。";
        }

        if (loe.StatusCode is >= HttpStatusCode.InternalServerError)
        {
            return "落雪服务暂时不可用，请稍后再试。";
        }

        return $"落雪授权失败，请稍后重试或重新发送「{prefix} bind 落雪」。";
    }

    private static string FormatMshException(MaiScoreHubApiException mshEx, string prefix)
    {
        if (mshEx.StatusCode == 401)
        {
            return $"MSH 登录已失效，请重新发送「{prefix} 导」重新登录。";
        }

        if (mshEx.StatusCode == 429)
        {
            return "MSH 传分请求过于频繁，请稍后再试。";
        }

        if (mshEx.StatusCode >= 500)
        {
            return "MSH 传分服务当前繁忙或暂不可用，请稍后重试。";
        }

        if (IsSafeLocalizedMessage(mshEx.Message))
        {
            return NormalizeBindHint(mshEx.Message, prefix);
        }

        return "MSH 传分服务请求失败，请稍后重试。";
    }

    private static string FormatFlurlException(FlurlHttpException fhe, string prefix)
    {
        var url = fhe.Call?.Request?.Url?.ToString() ?? string.Empty;
        var source = InferSourceFromUrl(url);
        var sourceName = source switch
        {
            ProberSource.DivingFish  => "水鱼",
            ProberSource.Lxns        => "落雪",
            ProberSource.MaiScoreHub => "MSH 传分服务",
            _                        => "查分器"
        };

        return fhe.StatusCode switch
        {
            400 when source == ProberSource.Lxns => FormatLxnsBadRequestGuide(prefix, isOAuth: url.Contains("/user/", StringComparison.OrdinalIgnoreCase)),
            400 => $"{sourceName}查无此人或请求参数无效，请先发送「{prefix} bind」检查绑定。",
            401 => $"{sourceName}授权已失效，请重新发送「{prefix} bind」完成绑定。",
            403 => $"{sourceName}拒绝访问（对方可能未公开成绩或尚未授权），请发送「{prefix} bind」确认绑定。",
            404 => $"在{sourceName}未找到对应玩家或数据，请确认已同步成绩或发送「{prefix} bind」检查绑定。",
            429 => $"{sourceName}请求过于频繁，请稍后再试。",
            >= 500 => $"{sourceName}服务器暂时异常，请稍后再试。",
            _ => $"连接{sourceName}失败（网络异常），请稍后重试。"
        };
    }

    private static string FormatHttpRequestException(HttpRequestException hre, string prefix)
    {
        var msg = hre.Message ?? string.Empty;
        var isLxns = msg.Contains("Lxns", StringComparison.OrdinalIgnoreCase) || msg.Contains("落雪", StringComparison.Ordinal);

        if (hre.StatusCode == HttpStatusCode.BadRequest && isLxns)
        {
            return FormatLxnsBadRequestGuide(prefix, isOAuth: msg.Contains("OAuth", StringComparison.OrdinalIgnoreCase));
        }

        if (hre.StatusCode == HttpStatusCode.TooManyRequests)
        {
            return "查分器请求过于频繁，请稍后再试。";
        }

        if (hre.StatusCode is >= HttpStatusCode.InternalServerError)
        {
            return isLxns ? "落雪服务暂时不可用，请稍后再试。" : "查分器服务器暂时不可用，请稍后再试。";
        }

        if (IsSafeLocalizedMessage(msg))
        {
            return NormalizeBindHint(msg, prefix);
        }

        return hre.StatusCode switch
        {
            HttpStatusCode.BadRequest   => $"查分器查无此人或参数无效，请先发送「{prefix} bind」检查绑定。",
            HttpStatusCode.Unauthorized => $"查分器授权已失效，请重新发送「{prefix} bind」完成绑定。",
            HttpStatusCode.Forbidden    => $"查分器拒绝访问（对方可能未公开成绩或尚未授权），请发送「{prefix} bind」确认绑定。",
            HttpStatusCode.NotFound     => $"未找到对应玩家或数据，请确认已同步成绩或发送「{prefix} bind」检查绑定。",
            _                           => "连接查分器失败，请稍后重试。"
        };
    }

    private static ProberSource InferSourceFromUrl(string url)
    {
        if (url.Contains("lxns.net", StringComparison.OrdinalIgnoreCase)) return ProberSource.Lxns;
        if (url.Contains("diving-fish.com", StringComparison.OrdinalIgnoreCase)) return ProberSource.DivingFish;
        if (url.Contains("bakapiano.com", StringComparison.OrdinalIgnoreCase)) return ProberSource.MaiScoreHub;
        return ProberSource.Unknown;
    }

    private static bool IsSafeLocalizedMessage(string? message)
    {
        if (string.IsNullOrWhiteSpace(message)) return false;
        if (message.Contains("http://", StringComparison.OrdinalIgnoreCase) ||
            message.Contains("https://", StringComparison.OrdinalIgnoreCase) ||
            message.Contains("Unknown error", StringComparison.OrdinalIgnoreCase) ||
            message.Contains("Exception", StringComparison.OrdinalIgnoreCase) ||
            message.Contains("Call failed", StringComparison.OrdinalIgnoreCase) ||
            message.Contains("status code", StringComparison.OrdinalIgnoreCase) ||
            message.Contains("<html>", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        return message.Any(c => c is >= '\u4e00' and <= '\u9fff');
    }

    private static string NormalizePrefix(string? commandPrefix) =>
        string.IsNullOrWhiteSpace(commandPrefix) ? "mai" : commandPrefix.Trim();
}
