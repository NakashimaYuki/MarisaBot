using Marisa.Configuration;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;
using SixLabors.ImageSharp.Processing;

namespace Marisa.Plugin.Shared.Ongeki;

public static class ResourceManager
{
    public static readonly string ResourcePath = ConfigurationManager.Configuration.Ongeki.ResourcePath;
    public static readonly string TempPath = ConfigurationManager.Configuration.Ongeki.TempPath;

    public static Image GetCover(long songId, bool resize = true)
    {
        var coverPath = ResourcePath + "/cover";
        var cp = Path.Join(coverPath, $"{songId}.png");

        if (!File.Exists(cp))
        {
            cp = Path.Join(coverPath, "0.png");
        }

        Image img;
        if (File.Exists(cp))
        {
            try
            {
                img = Image.Load(cp);
            }
            catch
            {
                img = CreatePlaceholderCover();
            }
        }
        else
        {
            img = CreatePlaceholderCover();
        }

        if (resize)
        {
            img.Mutate(i => i.Resize(200, 200));
        }

        return img;
    }

    private static Image CreatePlaceholderCover() => new Image<Rgba32>(200, 200, Color.FromRgb(42, 46, 58));
}
