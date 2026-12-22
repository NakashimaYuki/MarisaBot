using System;
using System.Security.Cryptography;
using System.Text;
using Realms;

namespace Marisa.Database.Entity;

public partial class OpenAiUsageRecord : IRealmObject, IHaveId
{
    public const int MaxPreviewChars = 300;
    public const int PromptHashLength = 8;

    [PrimaryKey]
    public long Id { get; set; }

    [Indexed]
    public long UserId { get; set; }

    public string Model { get; set; } = string.Empty;

    public string PromptHash { get; set; } = string.Empty;

    public string UserPrompt { get; set; } = string.Empty;

    public string Output { get; set; } = string.Empty;

    public int PromptTokens { get; set; }

    public int CompletionTokens { get; set; }

    public int TotalTokens { get; set; }

    public int? ReasoningTokens { get; set; }

    public long DurationMs { get; set; }

    public bool UsedFallback { get; set; }

    public string FallbackModel { get; set; } = string.Empty;

    [Indexed]
    public DateTimeOffset Timestamp { get; set; }

    public static string ComputePromptHash(string prompt)
    {
        if (string.IsNullOrEmpty(prompt))
        {
            return string.Empty;
        }

        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(prompt));
        return Convert.ToHexString(hash)[..PromptHashLength].ToLowerInvariant();
    }

    public static string TruncatePreview(string text, int maxChars = MaxPreviewChars)
    {
        if (string.IsNullOrEmpty(text))
        {
            return string.Empty;
        }

        var trimmed = text.Trim();
        if (trimmed.Length <= maxChars)
        {
            return trimmed;
        }

        if (maxChars <= 3)
        {
            return trimmed[..Math.Max(0, maxChars)];
        }

        return trimmed[..(maxChars - 3)] + "...";
    }
}
