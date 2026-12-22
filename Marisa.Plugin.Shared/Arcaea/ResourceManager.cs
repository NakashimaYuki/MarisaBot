using Marisa.Configuration;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;

namespace Marisa.Plugin.Shared.Arcaea
{
    public static class ResourceManager
    {
        public static readonly string ResourcePath = ConfigurationManager.Configuration.Arcaea.ResourcePath;
        public static readonly string TempPath = ConfigurationManager.Configuration.Arcaea.TempPath;

        public static Image GetCover(string? coverName)
        {
            var coverPath = Path.Join(ResourcePath, "cover");

            if (!string.IsNullOrWhiteSpace(coverName))
            {
                var candidate = Path.Join(coverPath, coverName);
                if (File.Exists(candidate))
                {
                    try
                    {
                        return Image.Load(candidate);
                    }
                    catch
                    {
                        // 缺损图片走占位图兜底
                    }
                }
            }

            foreach (var fallbackName in new[] { "0.png", "0.jpg", "default.png", "default.jpg" })
            {
                var fallbackPath = Path.Join(coverPath, fallbackName);
                if (!File.Exists(fallbackPath)) continue;
                try
                {
                    return Image.Load(fallbackPath);
                }
                catch
                {
                }
            }

            return new Image<Rgba32>(512, 512, Color.FromRgb(46, 38, 66));
        }
    }
}
