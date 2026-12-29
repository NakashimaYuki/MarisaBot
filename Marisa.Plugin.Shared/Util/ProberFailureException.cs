using System.Net;

namespace Marisa.Plugin.Shared.Util;

public enum ProberSource
{
    Unknown,
    DivingFish,
    Lxns,
    Wahlap,
    MaiScoreHub
}

public enum ProberFailureKind
{
    Unknown,
    NotBound,
    AuthExpired,
    ForbiddenOrPrivate,
    BadRequest,
    NotFound,
    RateLimited,
    ServiceUnavailable,
    Timeout,
    InvalidResponse,
    DevTokenInvalid,
    LegacyApiDeprecated,
    NetworkError
}

/// <summary>
///     结构化的查分器 / 传分服务异常。继承自 <see cref="HttpRequestException" /> 以保持
///     对现有 catch(HttpRequestException) 与 StatusCode 读取逻辑的向后兼容。
/// </summary>
public sealed class ProberFailureException : HttpRequestException
{
    public new ProberSource Source { get; }

    public ProberFailureKind Kind { get; }

    public bool IsOAuth { get; }

    public string? RawDetail { get; }

    public ProberFailureException(
        ProberSource source,
        ProberFailureKind kind,
        string message,
        HttpStatusCode? statusCode = null,
        bool isOAuth = false,
        string? rawDetail = null,
        Exception? innerException = null)
        : base(message, innerException, statusCode)
    {
        Source = source;
        Kind = kind;
        IsOAuth = isOAuth;
        RawDetail = rawDetail;
    }

    public string SourceDisplayName => Source switch
    {
        ProberSource.DivingFish  => "水鱼",
        ProberSource.Lxns        => "落雪",
        ProberSource.Wahlap      => "华立 NET",
        ProberSource.MaiScoreHub => "MSH 传分服务",
        _                        => "查分器"
    };
}
