#pragma warning disable CS8618

namespace Marisa.Configuration;

public class OpenAIConfiguration
{
    private string? _apiKey;

    public string Endpoint { get; set; }

    public string Model { get; set; }

    public List<string> FallbackModels { get; set; } = ["gemini-4-neon"];

    public string ImageModel { get; set; } = "gemini-nano-banana-3";

    public int ImageDailyLimit { get; set; } = 8;

    public int ImageCooldownSeconds { get; set; } = 30;

    public List<long> ImageAdminUsers { get; set; } = [];

    public string ApiKey
    {
        get => ConfigurationManager.RequireString("openai.apiKey", _apiKey);
        set => _apiKey = value;
    }

    internal string? ApiKeyRaw => _apiKey;
}
