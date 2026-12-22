using Marisa.Configuration;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;
using SixLabors.ImageSharp.Processing;

namespace Marisa.Plugin.Shared.Chunithm;

public static class ResourceManager
{
    public static readonly string ResourcePath = ConfigurationManager.Configuration.Chunithm.ResourcePath;
    public static readonly string TempPath = ConfigurationManager.Configuration.Chunithm.TempPath;

    public static Image GetCover(long songId, bool resize = true)
    {
        return GetCoverFromDirectory(Path.Join(ResourcePath, "cover"), songId, resize);
    }

    public static Image GetCoverFromDirectory(string coverPath, long songId, bool resize = true)
    {
        string? resolvedPath = ResolveCoverPath(coverPath, songId);

        Image img;
        if (resolvedPath is not null)
        {
            try
            {
                img = Image.Load(resolvedPath);
            }
            catch
            {
                img = CreateFallbackCover();
            }
        }
        else
        {
            img = CreateFallbackCover();
        }

        if (resize && (img.Width != 200 || img.Height != 200))
        {
            img.Mutate(i => i.Resize(200, 200));
        }

        return img;
    }

    private static string? ResolveCoverPath(string coverPath, long songId)
    {
        string[] candidates =
        [
            Path.Join(coverPath, $"{songId}.png"),
            Path.Join(coverPath, $"{songId}.jpg"),
            Path.Join(coverPath, $"{songId}.jpeg"),
            Path.Join(coverPath, "0.png"),
            Path.Join(coverPath, "0.jpg"),
            Path.Join(coverPath, "default.png")
        ];

        foreach (var candidate in candidates)
        {
            if (File.Exists(candidate)) return candidate;
        }

        return null;
    }

    private static Image CreateFallbackCover() => new Image<Rgba32>(200, 200, Color.ParseHex("#1E293B"));
}
