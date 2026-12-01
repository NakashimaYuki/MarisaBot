using System.Net;
using System.Net.Sockets;
using Marisa.BotDriver.Entity.MessageData;
using NLog;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.Formats.Jpeg;
using SixLabors.ImageSharp.Processing;

namespace Marisa.Plugin.Shared.Util;

public static class ChatImageLoader
{
    private const int MaxDownloadBytes = 10 * 1024 * 1024;
    private const int MaxDimension = 1280;
    private const int JpegQuality = 82;

    private static readonly Logger Logger = LogManager.GetCurrentClassLogger();
    private static readonly HttpClient DownloadClient = CreateDownloadClient();

    private static HttpClient CreateDownloadClient()
    {
        var handler = new SocketsHttpHandler
        {
            PooledConnectionLifetime = TimeSpan.FromMinutes(2),
            ConnectTimeout = TimeSpan.FromSeconds(5)
        };
        return new HttpClient(handler)
        {
            Timeout = TimeSpan.FromSeconds(8)
        };
    }

    public static bool IsSticker(MessageDataImage image)
    {
        if (string.Equals(image.SubType, "1", StringComparison.Ordinal)) return true;
        if (image.Summary is not null &&
            (image.Summary.Contains("动画表情", StringComparison.Ordinal) ||
             image.Summary.Contains("表情", StringComparison.Ordinal)))
        {
            return true;
        }

        return false;
    }

    public static ChatImage? NormalizeImageBytes(byte[] rawBytes)
    {
        if (rawBytes.Length == 0 || rawBytes.Length > MaxDownloadBytes) return null;

        try
        {
            using var image = Image.Load(rawBytes);
            if (image.Width > MaxDimension || image.Height > MaxDimension)
            {
                image.Mutate(x => x.Resize(new ResizeOptions
                {
                    Mode = ResizeMode.Max,
                    Size = new Size(MaxDimension, MaxDimension)
                }));
            }

            using var output = new MemoryStream();
            image.SaveAsJpeg(output, new JpegEncoder { Quality = JpegQuality });
            return new ChatImage("image/jpeg", Convert.ToBase64String(output.ToArray()));
        }
        catch (Exception ex)
        {
            Logger.Warn("Failed to decode/compress chat image ({0}: {1})", ex.GetType().Name, ex.Message);
            return null;
        }
    }

    public static async Task<ChatImage?> LoadAsync(MessageDataImage image, CancellationToken cancellationToken = default)
    {
        try
        {
            byte[]? raw = null;

            if (!string.IsNullOrWhiteSpace(image.Base64))
            {
                raw = Convert.FromBase64String(image.Base64);
            }
            else if (!string.IsNullOrWhiteSpace(image.Path) && File.Exists(image.Path))
            {
                var info = new FileInfo(image.Path);
                if (info.Length <= MaxDownloadBytes)
                {
                    raw = await File.ReadAllBytesAsync(image.Path, cancellationToken);
                }
            }

            if (raw is null && !string.IsNullOrWhiteSpace(image.Url) && Uri.TryCreate(image.Url, UriKind.Absolute, out _))
            {
                raw = await DownloadBytesAsync(image.Url, cancellationToken);
            }

            return raw is null ? null : NormalizeImageBytes(raw);
        }
        catch (Exception ex)
        {
            Logger.Warn("Failed to load chat image (url={0}, err={1}: {2})", image.Url ?? "none", ex.GetType().Name, ex.Message);
            return null;
        }
    }

    private static async Task<byte[]?> DownloadBytesAsync(string url, CancellationToken cancellationToken)
    {
        using var response = await DownloadClient.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        if (!response.IsSuccessStatusCode) return null;

        if (response.Content.Headers.ContentLength > MaxDownloadBytes) return null;

        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        using var buffer = new MemoryStream();
        var chunk = new byte[8192];
        int read;
        while ((read = await stream.ReadAsync(chunk, cancellationToken)) > 0)
        {
            if (buffer.Length + read > MaxDownloadBytes) return null;
            buffer.Write(chunk, 0, read);
        }

        return buffer.ToArray();
    }
}
