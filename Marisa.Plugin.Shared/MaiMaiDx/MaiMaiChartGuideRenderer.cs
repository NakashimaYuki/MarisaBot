using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;

using Marisa.Plugin.Shared.Util;

namespace Marisa.Plugin.Shared.MaiMaiDx;

public sealed class MaiMaiChartGuideSpec
{
    public string Title { get; set; } = "";
    public string? Subtitle { get; set; }
    public string? SongTitle { get; set; }
    public string? SongId { get; set; }
    public string? Difficulty { get; set; }
    public int? LevelIndex { get; set; }
    public string? Level { get; set; }
    public string? ChartType { get; set; }
    public double? Bpm { get; set; }
    public string? CoverPath { get; set; }
    public string? ActualRange { get; set; }
    public int Page { get; set; } = 1;
    public int Pages { get; set; } = 1;
    public string? SolverBadge { get; set; }
    public IReadOnlyList<string>? TechniqueTags { get; set; }
    public List<MaiMaiChartGuidePanel> Panels { get; set; } = [];
    public MaiMaiChartGuideTimeline? Timeline { get; set; }
    public List<string> Tips { get; set; } = [];
}

public sealed class MaiMaiChartGuidePanel
{
    public string Title { get; set; } = "";
    public string? Subtitle { get; set; }
    public string? Badge { get; set; }
    public string? Caption { get; set; }
    public List<MaiMaiChartGuideStep> Steps { get; set; } = [];
    public List<MaiMaiChartGuideSlide> Slides { get; set; } = [];
    public bool? ShowHandPaths { get; set; }
    public bool ShowTouchGrid { get; set; }
}

public sealed class MaiMaiChartGuideStep
{
    public int? EventId { get; set; }
    public string Key { get; set; } = "1";
    public int? Order { get; set; }
    public string Hand { get; set; } = "N";
    public string Kind { get; set; } = "tap";
    public string? Label { get; set; }
    public string? Beat { get; set; }
    public bool Highlight { get; set; }
    public bool IsBreak { get; set; }
    public bool IsEx { get; set; }
}

public sealed class MaiMaiChartGuideSlide
{
    public int? HeadId { get; set; }
    public int[] EventIds { get; set; } = [];
    public string HeadHand { get; set; } = "N";
    public string? Notation { get; set; }
    public int? StartKey { get; set; }
    public int? EndKey { get; set; }
    public string? Shape { get; set; }
    public int? MidKey { get; set; }
    public string Hand { get; set; } = "N";
    public string? Timing { get; set; }
    public string? Label { get; set; }
    public int? Order { get; set; }
    public bool IsEach { get; set; }
    public bool IsBreak { get; set; }
    public bool IsEx { get; set; }
    public bool HideStarHead { get; set; }
}

public sealed class MaiMaiChartGuideTimeline
{
    public string? Title { get; set; }
    public string Mode { get; set; } = "auto";
    public List<MaiMaiChartGuideTimelineItem> Items { get; set; } = [];
    public List<MaiMaiChartGuideTimelineSegment> Segments { get; set; } = [];
    public List<MaiMaiChartGuideTimelineMarker> Markers { get; set; } = [];
}

public sealed class MaiMaiChartGuideTimelineItem
{
    public string Time { get; set; } = "";
    public string Label { get; set; } = "";
    public string? Detail { get; set; }
    public string? Hand { get; set; }
    public string? Accent { get; set; }
    public bool Highlight { get; set; }
    public double? Weight { get; set; }
    public double? TimeMs { get; set; }
}

public sealed class MaiMaiChartGuideTimelineSegment
{
    public string Label { get; set; } = "";
    public string? Sublabel { get; set; }
    public string? Detail { get; set; }
    public string? Hand { get; set; }
    public string? Accent { get; set; }
    public bool Highlight { get; set; }
    public double Weight { get; set; } = 1.0;
}

public sealed class MaiMaiChartGuideTimelineMarker
{
    public double? TimeMs { get; set; }
    public double? Position { get; set; }
    public string Time { get; set; } = "";
    public string Label { get; set; } = "";
    public string? Sublabel { get; set; }
    public string? Hand { get; set; }
    public string? Accent { get; set; }
    public bool Highlight { get; set; }
}

public static class MaiMaiChartGuideRenderer
{
    private const double SvgSize = 480.0;
    private const double CenterX = 240.0;
    private const double CenterY = 240.0;
    private const double RingRadius = 166.0;
    private const double KeyLabelExtraRadius = 46.0;
    private const double OfficialOutlineScaleFactor = 1080.0 / 480.5;
    private const double TightSameKeyRadialThreshold = 34.0;
    private const double HoldOuterTightRadialThreshold = 72.0;
    private const int MaxCoverFileBytes = 10 * 1024 * 1024;
    private const int MaxSkinFileBytes = 2 * 1024 * 1024;

    private static readonly ConcurrentDictionary<string, NoteSkinSet> SkinCache =
        new(StringComparer.OrdinalIgnoreCase);

    public const string SkinDirectoryEnvVar = "MARISA_MAIMAI_SKIN_DIR";
    public const string DataRootEnvVar = "MARISA_DATA_ROOT";

    private static readonly string[] SkinRelativeSubpaths =
    [
        Path.Combine("wwwroot", "assets", "maimai", "skins", "note"),
        Path.Combine("wwwroot", "assets", "maimai", "skins", "maimai-note-skin"),
        Path.Combine("wwwroot", "assets", "maimai", "skins"),
        Path.Combine("assets", "maimai", "skins", "note"),
        Path.Combine("assets", "maimai", "skins", "maimai-note-skin"),
        Path.Combine("assets", "maimai", "skins")
    ];

    private static string? _configuredNoteSkinDirectory;

    private static readonly (string Key, string FileName, int ViewW, int ViewH)[] SkinManifest =
    [
        ("outline", "outline.png", 540, 540),
        ("tap", "tap.png", 180, 180),
        ("tap_each", "tap_each.png", 180, 180),
        ("tap_ex", "tap_ex.png", 180, 180),
        ("break", "break.png", 180, 180),
        ("break_ex", "break_ex.png", 180, 180),
        ("hold", "hold.png", 122, 200),
        ("hold_each", "hold_each.png", 122, 200),
        ("hold_break", "hold_break.png", 122, 200),
        ("hold_ex", "hold_ex.png", 122, 200),
        ("star", "star.png", 180, 180),
        ("star_double", "star_double.png", 180, 180),
        ("star_each", "star_each.png", 180, 180),
        ("star_each_double", "star_each_double.png", 180, 180),
        ("star_break", "star_break.png", 180, 180),
        ("star_break_double", "star_break_double.png", 180, 180),
        ("star_pink", "star_pink.png", 180, 180),
        ("star_ex", "star_ex.png", 180, 180),
        ("slide", "slide.png", 70, 94),
        ("slide_each", "slide_each.png", 70, 94),
        ("slide_break", "slide_break.png", 70, 94),
        ("touch", "touch.png", 180, 180),
        ("touch_each", "touch_each.png", 180, 180),
        ("touch_hold", "touch_hold.png", 180, 180),
        ("touch_panel", "touch_panel.png", 360, 360)
    ];

    private static readonly Regex MillisecondRegex = new(
        @"[+-]?\s*(\d+(?:\.\d+)?)\s*ms",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex ButtonKeyRegex = new(
        @"^\s*([1-8])\s*([bxh]*)\s*$",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex TouchKeyRegex = new(
        @"^\s*(C[12]?|[ABDE][1-8])\s*([hxf]*)\s*$",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex SlideFractionTimingRegex = new(
        @"(?:^|[^\d])(\d+)\s*:\s*(\d+)(?:$|[^\d])",
        RegexOptions.Compiled);

    private static readonly Regex ExplicitSecondsTimingRegex = new(
        @"^\s*#\s*(\d+(?:\.\d+)?)\s*$",
        RegexOptions.Compiled);

    /// <summary>
    ///     Optional explicit override directory containing extracted official maimai DX note PNGs.
    ///     When unset (<see langword="null" />), dynamically resolves via <see cref="ResolveNoteSkinDirectory" />
    ///     (<c>MARISA_MAIMAI_SKIN_DIR</c> -&gt; <c>MARISA_DATA_ROOT\wwwroot\assets\maimai\skins\...</c> -&gt;
    ///     <c>AppContext.BaseDirectory\wwwroot\assets\maimai\skins\...</c>).
    ///     When absent or empty, rendering gracefully falls back to crisp vector shapes.
    /// </summary>
    public static string? DefaultNoteSkinDirectory
    {
        get => _configuredNoteSkinDirectory ?? ResolveNoteSkinDirectory();
        set => _configuredNoteSkinDirectory = value;
    }

    public static void ClearSkinCache() => SkinCache.Clear();

    /// <summary>
    ///     Resolves the official maimai DX note skin directory across blue-green slots, shared external
    ///     <c>MARISA_DATA_ROOT</c>, <c>AppContext.BaseDirectory</c>, and injectable test directories without
    ///     hardcoded absolute machine paths.
    /// </summary>
    public static string? ResolveNoteSkinDirectory(
        string? explicitDirectory = null,
        string? dataRootOverride = null,
        string? baseDirectoryOverride = null,
        string? envSkinDirectoryOverride = null,
        bool allowLegacyFallback = true)
    {
        if (explicitDirectory is not null)
        {
            return string.IsNullOrWhiteSpace(explicitDirectory) ? null : explicitDirectory.Trim();
        }

        var isolated = dataRootOverride is not null ||
                       baseDirectoryOverride is not null ||
                       envSkinDirectoryOverride is not null;

        if (!isolated && _configuredNoteSkinDirectory is not null)
        {
            return string.IsNullOrWhiteSpace(_configuredNoteSkinDirectory)
                ? null
                : _configuredNoteSkinDirectory.Trim();
        }

        var candidates = new List<string>(24);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void AddCandidate(string? dir)
        {
            if (string.IsNullOrWhiteSpace(dir))
            {
                return;
            }

            try
            {
                var full = Path.GetFullPath(dir.Trim());
                if (seen.Add(full))
                {
                    candidates.Add(full);
                }
            }
            catch
            {
                // Ignore malformed paths.
            }
        }

        void AddRootCandidates(string? root)
        {
            if (string.IsNullOrWhiteSpace(root))
            {
                return;
            }

            var trimmed = root.Trim();
            foreach (var rel in SkinRelativeSubpaths)
            {
                AddCandidate(Path.Combine(trimmed, rel));
            }
        }

        // 1. Dedicated skin directory env override
        var envSkinDir = envSkinDirectoryOverride ?? (isolated ? null : Environment.GetEnvironmentVariable(SkinDirectoryEnvVar));
        if (!string.IsNullOrWhiteSpace(envSkinDir))
        {
            AddCandidate(envSkinDir);
            AddRootCandidates(envSkinDir);
        }

        // 2. Shared MARISA_DATA_ROOT (works uniformly across slot-a, slot-b, and E:\MarisaBot-data)
        var dataRoot = dataRootOverride ?? (isolated ? null : Environment.GetEnvironmentVariable(DataRootEnvVar));
        AddRootCandidates(dataRoot);

        // 3. AppContext.BaseDirectory (slot-local wwwroot / test bin output)
        var baseDir = baseDirectoryOverride ?? AppContext.BaseDirectory;
        AddRootCandidates(baseDir);

        // 4. CurrentDirectory & shared fallback data root (only in unisolated runtime discovery)
        if (!isolated)
        {
            var cwd = Environment.CurrentDirectory;
            AddRootCandidates(cwd);
            AddRootCandidates(Path.Combine(cwd, "Marisa.Web"));
            AddRootCandidates(Path.Combine(cwd, "..", "Marisa.Web"));

            AddRootCandidates(PlayerSnapshotStore.DefaultFallbackDataRoot);

            if (allowLegacyFallback)
            {
                foreach (var anchor in new[] { dataRoot, baseDir, cwd, PlayerSnapshotStore.DefaultFallbackDataRoot })
                {
                    if (string.IsNullOrWhiteSpace(anchor))
                    {
                        continue;
                    }

                    try
                    {
                        var driveRoot = Path.GetPathRoot(Path.GetFullPath(anchor.Trim()));
                        if (!string.IsNullOrEmpty(driveRoot))
                        {
                            AddCandidate(Path.Combine(driveRoot, "Tools", "maimai-note-skin"));
                        }
                    }
                    catch
                    {
                        // Ignore invalid anchor paths.
                    }
                }
            }
        }

        foreach (var dir in candidates)
        {
            if (HasCoreSkinFiles(dir))
            {
                return dir;
            }
        }

        return null;
    }

    private static bool HasCoreSkinFiles(string directory)
    {
        try
        {
            return Directory.Exists(directory) &&
                   File.Exists(Path.Combine(directory, "tap.png")) &&
                   File.Exists(Path.Combine(directory, "star.png")) &&
                   File.Exists(Path.Combine(directory, "slide.png"));
        }
        catch
        {
            return false;
        }
    }

    public static bool HasNoteSkin(string? directory = null)
    {
        var resolved = directory is not null ? directory : DefaultNoteSkinDirectory;
        return TryLoadNoteSkin(resolved) is not null;
    }

    public static int RecommendWidth(int panelCount) => panelCount <= 1 ? 720 : 1040;

    public static int RecommendWidth(MaiMaiChartGuideSpec spec)
    {
        ArgumentNullException.ThrowIfNull(spec);
        return RecommendWidth(spec.Panels?.Count ?? 0);
    }

    public static int GetRecommendedWidth(MaiMaiChartGuideSpec spec) => RecommendWidth(spec);

    public static (string Html, int Width) Render(MaiMaiChartGuideSpec spec, string? coverDataUri = null) =>
        RenderWithSkin(spec, coverDataUri, DefaultNoteSkinDirectory);

    public static string RenderHtml(MaiMaiChartGuideSpec spec, string? coverDataUri = null) =>
        RenderHtmlWithSkin(spec, coverDataUri, DefaultNoteSkinDirectory);

    public static string BuildHtml(MaiMaiChartGuideSpec spec, string? coverDataUri = null) =>
        RenderHtml(spec, coverDataUri);

    public static string BuildHtml(MaiMaiChartGuideSpec spec, string? coverDataUri, string? noteSkinDirectory) =>
        RenderHtmlWithSkin(spec, coverDataUri, noteSkinDirectory);

    public static (string Html, int Width) RenderWithSkin(
        MaiMaiChartGuideSpec spec,
        string? coverDataUri,
        string? noteSkinDirectory)
    {
        ArgumentNullException.ThrowIfNull(spec);
        var width = RecommendWidth(spec);
        var html = RenderHtmlWithSkin(spec, coverDataUri, noteSkinDirectory);
        return (html, width);
    }

    public static string RenderHtmlWithSkin(
        MaiMaiChartGuideSpec spec,
        string? coverDataUri,
        string? noteSkinDirectory)
    {
        ArgumentNullException.ThrowIfNull(spec);

        var panels = (spec.Panels ?? []).Take(4).ToList();
        if (panels.Count == 0)
        {
            panels.Add(new MaiMaiChartGuidePanel { Title = "舞萌配置" });
        }

        var skin = TryLoadNoteSkin(noteSkinDirectory);
        var width = RecommendWidth(panels.Count);
        var isSingle = panels.Count == 1;
        var resolvedCover = NormalizeDataUri(coverDataUri)
                            ?? TryLoadCoverDataUri(spec.CoverPath, spec.SongId);

        var diffTheme = ResolveDifficultyStyle(spec.Difficulty, spec.LevelIndex);
        var chartType = NormalizeChartType(spec.ChartType);
        var accentTop = !string.IsNullOrEmpty(diffTheme.Bg) ? diffTheme.Bg : "#38BDF8";

        var usedHands = CollectUsedHandsAndFlags(panels);

        // Collect all shared skin sprites & SVG defs ONCE across the header legend + all 1..4 panels
        var globalUsedSprites = new Dictionary<string, SkinSprite>(StringComparer.Ordinal);
        var defsUsage = new GlobalDefsUsage();

        var headerSb = new StringBuilder(4096);
        AppendHeader(
            headerSb, spec, resolvedCover,
            diffTheme.Label, diffTheme.Bg, diffTheme.Fg, diffTheme.Border,
            chartType, usedHands, isSingle, skin, globalUsedSprites);

        var gridClass = panels.Count switch
        {
            1 => "panels-grid panels-1",
            2 => "panels-grid panels-2",
            3 => "panels-grid panels-3",
            _ => "panels-grid panels-4"
        };

        var panelsSb = new StringBuilder(16384);
        panelsSb.Append("  <main class=\"").Append(gridClass).AppendLine("\">");
        for (var i = 0; i < panels.Count; i++)
        {
            var extraClass = panels.Count == 3 && i == 2 ? " panel-card panel-centered" : " panel-card";
            AppendPanelCard(panelsSb, panels[i], extraClass, skin, resolvedCover, globalUsedSprites, defsUsage);
        }
        panelsSb.AppendLine("  </main>");

        var sb = new StringBuilder(32768);

        sb.AppendLine("<!DOCTYPE html>");
        sb.AppendLine("<html lang=\"zh-CN\">");
        sb.AppendLine("<head>");
        sb.AppendLine("<meta charset=\"utf-8\">");
        sb.AppendLine("<meta name=\"viewport\" content=\"width=device-width, initial-scale=1\">");
        sb.Append("<title>").Append(Escape(string.IsNullOrWhiteSpace(spec.Title) ? "舞萌 DX 手序参考" : spec.Title)).AppendLine("</title>");
        sb.AppendLine("<style>");
        AppendCss(sb, width, isSingle, accentTop, diffTheme);
        sb.AppendLine("</style>");
        sb.AppendLine("</head>");
        sb.AppendLine("<body>");
        sb.Append("<div id=\"guide-card\" data-note-skin=\"").Append(skin is not null ? "game" : "vector").AppendLine("\">");
        sb.AppendLine("  <div class=\"mai-stripe-layer\"></div>");
        sb.AppendLine("  <div class=\"mai-glow-layer\"></div>");
        sb.AppendLine("  <div class=\"top-accent\"></div>");

        // Single global shared <defs> block referenced via <use href="#skin-..."> across header & all 1..4 panels
        AppendGlobalSharedDefs(sb, globalUsedSprites, defsUsage, resolvedCover);

        sb.Append(headerSb);
        sb.Append(panelsSb);

        if (spec.Timeline is not null)
        {
            AppendTimeline(sb, spec.Timeline);
        }

        var tips = (spec.Tips ?? [])
            .Where(t => !string.IsNullOrWhiteSpace(t))
            .Select(t => t.Trim())
            .Take(3)
            .ToList();

        if (tips.Count > 0)
        {
            AppendTips(sb, tips);
        }

        sb.AppendLine("</div>");
        sb.AppendLine("</body>");
        sb.AppendLine("</html>");

        return sb.ToString();
    }

    private static void AppendGlobalSharedDefs(
        StringBuilder sb,
        Dictionary<string, SkinSprite> globalUsedSprites,
        GlobalDefsUsage defsUsage,
        string? coverDataUri)
    {
        sb.AppendLine("  <svg id=\"guide-shared-defs\" style=\"position:absolute;width:0;height:0;overflow:hidden;pointer-events:none\" aria-hidden=\"true\" xmlns=\"http://www.w3.org/2000/svg\">");
        sb.AppendLine("    <defs>");
        sb.AppendLine($"      <clipPath id=\"guide-screen-clip\"><circle cx=\"{Fmt(CenterX)}\" cy=\"{Fmt(CenterY)}\" r=\"182\"/></clipPath>");
        sb.AppendLine("      <radialGradient id=\"guide-vignette\" cx=\"50%\" cy=\"50%\" r=\"50%\">");
        sb.AppendLine("        <stop offset=\"0%\" stop-color=\"#04060B\" stop-opacity=\"0.38\"/>");
        sb.AppendLine("        <stop offset=\"74%\" stop-color=\"#04060B\" stop-opacity=\"0.68\"/>");
        sb.AppendLine("        <stop offset=\"100%\" stop-color=\"#04060B\" stop-opacity=\"0.92\"/>");
        sb.AppendLine("      </radialGradient>");
        sb.AppendLine("      <radialGradient id=\"guide-break\" cx=\"50%\" cy=\"50%\" r=\"50%\">");
        sb.AppendLine("        <stop offset=\"0%\" stop-color=\"#FDE047\" stop-opacity=\"0.42\"/>");
        sb.AppendLine("        <stop offset=\"55%\" stop-color=\"#FF5A36\" stop-opacity=\"0.34\"/>");
        sb.AppendLine("        <stop offset=\"100%\" stop-color=\"#FF5A36\" stop-opacity=\"0\"/>");
        sb.AppendLine("      </radialGradient>");

        if (defsUsage.NeedSlideGlowL)
        {
            sb.AppendLine("      <filter id=\"skin-slide-glow-l\" x=\"-30%\" y=\"-30%\" width=\"160%\" height=\"160%\">");
            sb.AppendLine("        <feDropShadow dx=\"0\" dy=\"0\" stdDeviation=\"3.4\" flood-color=\"#38BDF8\" flood-opacity=\"0.88\"/>");
            sb.AppendLine("      </filter>");
        }

        if (defsUsage.NeedSlideGlowR)
        {
            sb.AppendLine("      <filter id=\"skin-slide-glow-r\" x=\"-30%\" y=\"-30%\" width=\"160%\" height=\"160%\">");
            sb.AppendLine("        <feDropShadow dx=\"0\" dy=\"0\" stdDeviation=\"3.4\" flood-color=\"#FB923C\" flood-opacity=\"0.92\"/>");
            sb.AppendLine("      </filter>");
        }

        if (defsUsage.NeedCoverBga && !string.IsNullOrEmpty(coverDataUri))
        {
            sb.Append("      <symbol id=\"guide-cover-bga\" viewBox=\"0 0 364 364\">");
            sb.Append($"<image href=\"{Escape(coverDataUri)}\" width=\"364\" height=\"364\" preserveAspectRatio=\"xMidYMid slice\"/>");
            sb.AppendLine("</symbol>");
        }

        foreach (var sp in globalUsedSprites.Values)
        {
            sb.Append($"      <symbol id=\"skin-{sp.Key}\" viewBox=\"0 0 {sp.ViewW} {sp.ViewH}\">");
            sb.Append($"<image href=\"{sp.DataUri}\" width=\"{sp.ViewW}\" height=\"{sp.ViewH}\" preserveAspectRatio=\"xMidYMid meet\"/>");
            sb.AppendLine("</symbol>");
        }

        sb.AppendLine("    </defs>");
        sb.AppendLine("  </svg>");
    }

    private static NoteSkinSet? TryLoadNoteSkin(string? directory)
    {
        if (string.IsNullOrWhiteSpace(directory))
        {
            return null;
        }

        string fullDir;
        try
        {
            fullDir = Path.GetFullPath(directory.Trim());
        }
        catch
        {
            return null;
        }

        if (SkinCache.TryGetValue(fullDir, out var cached))
        {
            return cached;
        }

        if (!Directory.Exists(fullDir))
        {
            return null;
        }

        var loaded = LoadNoteSkinFromDisk(fullDir);
        if (loaded is not null)
        {
            SkinCache[fullDir] = loaded;
        }

        return loaded;
    }

    private static NoteSkinSet? LoadNoteSkinFromDisk(string fullDir)
    {
        try
        {
            if (!Directory.Exists(fullDir))
            {
                return null;
            }

            var sprites = new Dictionary<string, SkinSprite>(StringComparer.Ordinal);
            foreach (var (key, fileName, vw, vh) in SkinManifest)
            {
                var path = Path.Combine(fullDir, fileName);
                if (!File.Exists(path))
                {
                    continue;
                }

                var info = new FileInfo(path);
                if (info.Length <= 0 || info.Length > MaxSkinFileBytes)
                {
                    continue;
                }

                var bytes = File.ReadAllBytes(path);
                var mime = DetectImageMime(bytes, path);
                if (mime is null)
                {
                    continue;
                }

                var uri = $"data:{mime};base64,{Convert.ToBase64String(bytes)}";
                sprites[key] = new SkinSprite(key, uri, vw, vh);
            }

            if (!sprites.ContainsKey("tap") || !sprites.ContainsKey("star") || !sprites.ContainsKey("slide"))
            {
                return null;
            }

            return new NoteSkinSet(sprites);
        }
        catch
        {
            return null;
        }
    }

    public static string? TryLoadCoverDataUri(string? coverPath, string? songId = null)
    {
        try
        {
            foreach (var candidate in EnumerateCoverCandidates(coverPath, songId))
            {
                if (!File.Exists(candidate))
                {
                    continue;
                }

                var info = new FileInfo(candidate);
                if (info.Length <= 0 || info.Length > MaxCoverFileBytes)
                {
                    continue;
                }

                var bytes = File.ReadAllBytes(candidate);
                var mime = DetectImageMime(bytes, candidate);
                if (mime is null)
                {
                    continue;
                }

                return $"data:{mime};base64,{Convert.ToBase64String(bytes)}";
            }
        }
        catch
        {
            // Cover loading must never break guide rendering.
        }

        return null;
    }

    private static IEnumerable<string> EnumerateCoverCandidates(string? coverPath, string? songId)
    {
        if (!string.IsNullOrWhiteSpace(coverPath))
        {
            var trimmed = coverPath.Trim();
            yield return trimmed;

            var ext = Path.GetExtension(trimmed);
            if (string.Equals(ext, ".png", StringComparison.OrdinalIgnoreCase))
            {
                yield return Path.ChangeExtension(trimmed, ".jpg");
            }
            else if (string.Equals(ext, ".jpg", StringComparison.OrdinalIgnoreCase) ||
                     string.Equals(ext, ".jpeg", StringComparison.OrdinalIgnoreCase))
            {
                yield return Path.ChangeExtension(trimmed, ".png");
            }
        }

        if (string.IsNullOrWhiteSpace(songId))
        {
            yield break;
        }

        var idDigits = new string(songId.Trim().Where(char.IsDigit).ToArray());
        if (string.IsNullOrEmpty(idDigits))
        {
            yield break;
        }

        var idCandidates = new List<string> { idDigits };
        if (long.TryParse(idDigits, NumberStyles.Integer, CultureInfo.InvariantCulture, out var numericId) &&
            numericId >= 10000)
        {
            var fallback = (numericId % 10000).ToString(CultureInfo.InvariantCulture);
            if (!idCandidates.Contains(fallback))
            {
                idCandidates.Add(fallback);
            }
        }

        var envDataRoot = Environment.GetEnvironmentVariable(DataRootEnvVar);
        var baseDirs = new[]
        {
            envDataRoot,
            PlayerSnapshotStore.DefaultFallbackDataRoot,
            Environment.CurrentDirectory,
            AppContext.BaseDirectory
        }
        .Where(d => !string.IsNullOrWhiteSpace(d))
        .Select(d => d!.Trim())
        .Distinct(StringComparer.OrdinalIgnoreCase);

        var relRoots = new[]
        {
            Path.Combine("wwwroot", "assets", "maimai", "cover"),
            Path.Combine("Marisa.Web", "wwwroot", "assets", "maimai", "cover"),
            Path.Combine("..", "Marisa.Web", "wwwroot", "assets", "maimai", "cover")
        };

        var extensions = new[] { ".png", ".jpg", ".jpeg", ".webp" };

        foreach (var baseDir in baseDirs)
        {
            foreach (var relRoot in relRoots)
            {
                var dir = Path.GetFullPath(Path.Combine(baseDir, relRoot));
                if (!Directory.Exists(dir))
                {
                    continue;
                }

                foreach (var id in idCandidates)
                {
                    foreach (var ext in extensions)
                    {
                        yield return Path.Combine(dir, id + ext);
                    }
                }
            }
        }
    }

    private static string? NormalizeDataUri(string? coverDataUri)
    {
        if (string.IsNullOrWhiteSpace(coverDataUri))
        {
            return null;
        }

        var trimmed = coverDataUri.Trim();
        if (trimmed.StartsWith("data:image/", StringComparison.OrdinalIgnoreCase) &&
            trimmed.Contains(";base64,", StringComparison.OrdinalIgnoreCase))
        {
            return trimmed;
        }

        return null;
    }

    private static string? DetectImageMime(byte[] bytes, string path)
    {
        if (bytes.Length >= 8 &&
            bytes[0] == 0x89 && bytes[1] == 0x50 && bytes[2] == 0x4E && bytes[3] == 0x47)
        {
            return "image/png";
        }

        if (bytes.Length >= 3 &&
            bytes[0] == 0xFF && bytes[1] == 0xD8 && bytes[2] == 0xFF)
        {
            return "image/jpeg";
        }

        if (bytes.Length >= 12 &&
            bytes[0] == 0x52 && bytes[1] == 0x49 && bytes[2] == 0x46 && bytes[3] == 0x46 &&
            bytes[8] == 0x57 && bytes[9] == 0x45 && bytes[10] == 0x42 && bytes[11] == 0x50)
        {
            return "image/webp";
        }

        var ext = Path.GetExtension(path).ToLowerInvariant();
        return ext switch
        {
            ".png" => "image/png",
            ".jpg" or ".jpeg" => "image/jpeg",
            ".webp" => "image/webp",
            _ => null
        };
    }

    private static void AppendCss(StringBuilder sb, int width, bool isSingle, string accentTop, DifficultyTheme diffTheme)
    {
        var titleSize = isSingle ? 30 : 32;
        var svgDisplaySize = isSingle ? 560 : 454;
        var padX = isSingle ? 28 : 28;

        sb.Append($$"""
* {
  box-sizing: border-box;
  margin: 0;
  padding: 0;
}
html, body {
  background: #060309;
  color: #F1F5F9;
  font-family: "PingFang SC", "Hiragino Sans GB", "Microsoft YaHei UI", "Microsoft YaHei", "Noto Sans SC", "Segoe UI", sans-serif;
  -webkit-font-smoothing: antialiased;
  text-rendering: geometricPrecision;
}
#guide-card {
  width: {{width}}px;
  background: linear-gradient(168deg, {{diffTheme.BgStart}} 0%, {{diffTheme.BgEnd}} 58%, #060309 100%);
  padding: 24px {{padX}}px 24px;
  position: relative;
  overflow: hidden;
  border: 1px solid rgba(148, 163, 184, 0.22);
}
.mai-stripe-layer {
  position: absolute;
  inset: 0;
  pointer-events: none;
  z-index: 0;
  background: repeating-linear-gradient(-38deg, rgba(255, 255, 255, 0.024) 0 3px, transparent 3px 26px);
}
.mai-glow-layer {
  position: absolute;
  inset: 0;
  pointer-events: none;
  z-index: 0;
  background: radial-gradient(680px 460px at 14% 4%, {{diffTheme.GlowAccent}}30 0%, transparent 70%),
              radial-gradient(520px 420px at 90% 4%, rgba(56, 189, 248, 0.14) 0%, transparent 70%);
}
.top-accent {
  position: absolute;
  top: 0;
  left: 0;
  right: 0;
  height: 3px;
  z-index: 2;
  background: linear-gradient(90deg, {{accentTop}} 0%, #38BDF8 55%, #FB923C 100%);
}
.header {
  position: relative;
  z-index: 1;
  display: flex;
  align-items: center;
  justify-content: space-between;
  gap: 18px;
  margin-bottom: 16px;
  padding-bottom: 14px;
  border-bottom: 1px solid rgba(148, 163, 184, 0.18);
}
.header-left {
  display: flex;
  align-items: center;
  gap: 16px;
  min-width: 0;
  flex: 1;
}
.cover-frame {
  width: 80px;
  height: 80px;
  border-radius: 12px;
  overflow: hidden;
  flex-shrink: 0;
  border: 1.5px solid rgba(248, 250, 252, 0.22);
  box-shadow: 0 8px 22px rgba(0, 0, 0, 0.55);
  background: #0D111B;
}
.cover-frame img {
  width: 100%;
  height: 100%;
  object-fit: cover;
  display: block;
}
.title-block {
  min-width: 0;
  flex: 1;
}
.main-title {
  font-size: {{titleSize}}px;
  font-weight: 800;
  line-height: 1.22;
  letter-spacing: -0.015em;
  color: #F8FAFC;
  word-break: break-word;
  text-wrap: balance;
}
.subtitle-line {
  margin-top: 4px;
  font-size: 18px;
  font-weight: 500;
  color: #CBD5E1;
  line-height: 1.35;
}
.meta-row {
  display: flex;
  flex-wrap: wrap;
  align-items: center;
  gap: 8px;
  margin-top: 8px;
}
.badge-pill {
  display: inline-flex;
  align-items: center;
  gap: 6px;
  padding: 4px 11px;
  border-radius: 7px;
  font-size: 16px;
  font-weight: 700;
  line-height: 1.2;
  font-variant-numeric: tabular-nums;
  white-space: nowrap;
}
.badge-type-dx {
  background: rgba(56, 189, 248, 0.16);
  color: #7DD3FC;
  border: 1px solid rgba(56, 189, 248, 0.42);
}
.badge-type-sd {
  background: rgba(129, 140, 248, 0.16);
  color: #C7D2FE;
  border: 1px solid rgba(129, 140, 248, 0.42);
}
.badge-bpm {
  background: rgba(148, 163, 184, 0.12);
  color: #E2E8F0;
  border: 1px solid rgba(148, 163, 184, 0.25);
}
.badge-song {
  background: rgba(15, 23, 42, 0.8);
  color: #CBD5E1;
  border: 1px solid rgba(148, 163, 184, 0.22);
  max-width: 340px;
  overflow: hidden;
  text-overflow: ellipsis;
}
.stage4-meta-row {
  display: flex;
  flex-wrap: wrap;
  align-items: center;
  gap: 7px;
  margin-top: 8px;
}
.badge-solver {
  display: inline-flex;
  align-items: center;
  gap: 7px;
  padding: 4px 11px;
  border-radius: 999px;
  font-size: 14px;
  font-weight: 700;
  line-height: 1.25;
  white-space: nowrap;
}
.badge-solver-verified {
  background: rgba(16, 185, 129, 0.18);
  color: #6EE7B7;
  border: 1px solid rgba(52, 211, 153, 0.48);
}
.badge-solver-partial {
  background: rgba(245, 158, 11, 0.18);
  color: #FDE68A;
  border: 1px solid rgba(251, 191, 36, 0.48);
}
.badge-solver-neutral {
  background: rgba(99, 102, 241, 0.20);
  color: #C7D2FE;
  border: 1px solid rgba(129, 140, 248, 0.48);
}
.solver-dot {
  width: 8px;
  height: 8px;
  border-radius: 50%;
  flex-shrink: 0;
}
.tag-technique {
  display: inline-flex;
  align-items: center;
  padding: 4px 10px;
  border-radius: 999px;
  font-size: 14px;
  font-weight: 700;
  line-height: 1.25;
  color: #E2E8F0;
  background: rgba(15, 23, 42, 0.84);
  border: 1px solid rgba(148, 163, 184, 0.30);
  white-space: nowrap;
}
.legend-bar {
  display: flex;
  flex-direction: column;
  align-items: flex-end;
  gap: 7px;
  flex-shrink: 0;
}
.legend-row {
  display: flex;
  align-items: center;
  gap: 8px;
  flex-wrap: wrap;
  justify-content: flex-end;
}
.legend-chip {
  display: inline-flex;
  align-items: center;
  gap: 7px;
  padding: 5px 11px;
  border-radius: 999px;
  background: rgba(10, 14, 25, 0.88);
  border: 1px solid rgba(148, 163, 184, 0.24);
  font-size: 16px;
  font-weight: 700;
  color: #E2E8F0;
  white-space: nowrap;
}
.legend-chip-depth {
  background: rgba(56, 189, 248, 0.12);
  border-color: rgba(56, 189, 248, 0.40);
  color: #BAE6FD;
}
.legend-hand-badge {
  width: 20px;
  height: 20px;
  border-radius: 50%;
  flex-shrink: 0;
  display: inline-flex;
  align-items: center;
  justify-content: center;
  font-size: 13px;
  font-weight: 900;
  color: #FFFFFF;
}
.legend-dot {
  width: 11px;
  height: 11px;
  border-radius: 50%;
  flex-shrink: 0;
}
.legend-dot-break {
  width: 12px;
  height: 12px;
  border-radius: 50%;
  background: #FDE047;
  border: 2.5px solid #FF5A36;
  flex-shrink: 0;
}
.legend-sprite {
  width: 24px;
  height: 24px;
  margin: -4px -3px -4px -4px;
  display: inline-block;
  flex-shrink: 0;
}
.panels-grid {
  position: relative;
  z-index: 1;
  display: grid;
  gap: 16px;
}
.panels-1 {
  grid-template-columns: 1fr;
}
.panels-2, .panels-3, .panels-4 {
  grid-template-columns: repeat(2, minmax(0, 1fr));
}
.panel-card {
  background: rgba(10, 14, 25, 0.88);
  border: 1px solid rgba(148, 163, 184, 0.20);
  border-radius: 16px;
  padding: 14px 14px 12px;
  box-shadow: inset 0 1px 0 rgba(255, 255, 255, 0.06), 0 8px 24px rgba(0, 0, 0, 0.30);
  display: flex;
  flex-direction: column;
  align-items: center;
}
.panel-card.panel-no-caption {
  padding-bottom: 8px;
}
.panel-centered {
  grid-column: 1 / -1;
  width: 484px;
  justify-self: center;
}
.panel-head {
  width: 100%;
  display: flex;
  align-items: flex-start;
  justify-content: space-between;
  gap: 10px;
  margin-bottom: 4px;
  padding: 0 4px;
}
.panel-head.panel-head-compact {
  align-items: center;
  margin-bottom: 2px;
}
.panel-title-wrap {
  min-width: 0;
  flex: 1;
}
.panel-title {
  font-size: 22px;
  font-weight: 800;
  color: #F8FAFC;
  line-height: 1.24;
  word-break: break-word;
  text-wrap: balance;
}
.panel-subtitle {
  margin-top: 3px;
  font-size: 17px;
  font-weight: 600;
  color: #94A3B8;
  line-height: 1.3;
  font-variant-numeric: tabular-nums;
  text-wrap: balance;
}
.panel-badge {
  flex-shrink: 0;
  padding: 4px 11px;
  border-radius: 8px;
  background: rgba(56, 189, 248, 0.13);
  border: 1px solid rgba(56, 189, 248, 0.34);
  color: #7DD3FC;
  font-size: 17px;
  font-weight: 800;
  font-variant-numeric: tabular-nums;
  white-space: nowrap;
}
.ring-wrap {
  width: 100%;
  display: flex;
  justify-content: center;
  align-items: center;
}
.ring-svg {
  width: {{svgDisplaySize}}px;
  height: {{svgDisplaySize}}px;
  max-width: 100%;
  display: block;
}
.panel-caption {
  width: 100%;
  margin-top: 6px;
  padding: 8px 12px;
  border-radius: 10px;
  background: rgba(5, 7, 12, 0.72);
  border: 1px solid rgba(148, 163, 184, 0.13);
  font-size: 17px;
  font-weight: 600;
  color: #CBD5E1;
  text-align: center;
  line-height: 1.38;
  font-variant-numeric: tabular-nums;
  text-wrap: balance;
}
.timeline-box {
  position: relative;
  z-index: 1;
  margin-top: 16px;
  background: rgba(10, 14, 25, 0.88);
  border: 1px solid rgba(148, 163, 184, 0.20);
  border-radius: 14px;
  padding: 14px 18px 15px;
  box-shadow: inset 0 1px 0 rgba(255, 255, 255, 0.05);
}
.timeline-head {
  display: flex;
  align-items: center;
  justify-content: space-between;
  margin-bottom: 12px;
}
.timeline-title {
  font-size: 20px;
  font-weight: 800;
  color: #F8FAFC;
  font-variant-numeric: tabular-nums;
}
.segments-track {
  display: flex;
  align-items: stretch;
  gap: 8px;
}
.seg-item {
  border-radius: 11px;
  padding: 11px 13px;
  border: 1.5px solid var(--seg-border);
  background: var(--seg-bg);
  min-width: 0;
  display: flex;
  flex-direction: column;
  justify-content: center;
}
.seg-item.seg-hi {
  box-shadow: 0 0 0 1px var(--seg-border), 0 0 18px var(--seg-glow);
}
.seg-time {
  font-size: 19px;
  font-weight: 800;
  color: var(--seg-accent);
  font-variant-numeric: tabular-nums;
  line-height: 1.2;
}
.seg-label {
  margin-top: 3px;
  font-size: 18px;
  font-weight: 700;
  color: #F8FAFC;
  line-height: 1.25;
  font-variant-numeric: tabular-nums;
}
.seg-detail {
  margin-top: 3px;
  font-size: 16px;
  font-weight: 500;
  color: #CBD5E1;
  line-height: 1.3;
}
.seg-arrow {
  display: flex;
  align-items: center;
  justify-content: center;
  color: #64748B;
  font-size: 22px;
  font-weight: 800;
  flex-shrink: 0;
  padding: 0 1px;
}
.markers-grid {
  position: relative;
  display: grid;
  gap: 10px;
  padding-top: 8px;
}
.markers-rail {
  position: absolute;
  top: 23px;
  left: 24px;
  right: 24px;
  height: 3px;
  border-radius: 99px;
  background: linear-gradient(90deg, rgba(56, 189, 248, 0.55), rgba(250, 204, 21, 0.55), rgba(251, 146, 60, 0.65));
}
.marker-col {
  position: relative;
  display: flex;
  flex-direction: column;
  align-items: center;
  text-align: center;
  min-width: 0;
}
.marker-dot {
  width: 16px;
  height: 16px;
  border-radius: 50%;
  background: var(--mk-accent);
  border: 3px solid #07090F;
  box-shadow: 0 0 0 2px var(--mk-accent);
  margin-top: 8px;
  z-index: 1;
}
.marker-col.mk-hi .marker-dot {
  width: 18px;
  height: 18px;
  margin-top: 7px;
  box-shadow: 0 0 0 2.5px var(--mk-accent), 0 0 14px var(--mk-glow);
}
.marker-time {
  margin-top: 10px;
  padding: 3px 9px;
  border-radius: 7px;
  background: var(--mk-bg);
  border: 1px solid var(--mk-border);
  color: var(--mk-accent);
  font-size: 18px;
  font-weight: 800;
  font-variant-numeric: tabular-nums;
  white-space: nowrap;
}
.marker-label {
  margin-top: 6px;
  font-size: 18px;
  font-weight: 700;
  color: #F8FAFC;
  line-height: 1.25;
  word-break: break-word;
}
.marker-detail {
  margin-top: 3px;
  font-size: 16px;
  font-weight: 500;
  color: #94A3B8;
  line-height: 1.28;
  word-break: break-word;
}
.tips-box {
  position: relative;
  z-index: 1;
  margin-top: 16px;
  background: rgba(10, 14, 25, 0.88);
  border: 1px solid rgba(148, 163, 184, 0.20);
  border-left: 4px solid #38BDF8;
  border-radius: 14px;
  padding: 13px 18px;
  box-shadow: inset 0 1px 0 rgba(255, 255, 255, 0.05);
  display: flex;
  flex-direction: column;
  gap: 10px;
}
.tip-row {
  display: flex;
  align-items: flex-start;
  gap: 11px;
  font-size: 20px;
  font-weight: 600;
  color: #F1F5F9;
  line-height: 1.42;
  text-wrap: pretty;
}
.tip-num {
  width: 26px;
  height: 26px;
  border-radius: 8px;
  background: rgba(56, 189, 248, 0.16);
  border: 1px solid rgba(56, 189, 248, 0.42);
  color: #7DD3FC;
  font-size: 16px;
  font-weight: 800;
  font-variant-numeric: tabular-nums;
  display: inline-flex;
  align-items: center;
  justify-content: center;
  flex-shrink: 0;
  margin-top: 2px;
}
""");
    }

    private static void AppendHeader(
        StringBuilder sb,
        MaiMaiChartGuideSpec spec,
        string? coverDataUri,
        string? diffLabel,
        string diffBg,
        string diffFg,
        string diffBorder,
        string? chartType,
        UsedFlags used,
        bool isSingle,
        NoteSkinSet? skin,
        Dictionary<string, SkinSprite> globalUsedSprites)
    {
        sb.AppendLine("  <header class=\"header\">");
        sb.AppendLine("    <div class=\"header-left\">");

        if (!string.IsNullOrEmpty(coverDataUri))
        {
            sb.AppendLine("      <div class=\"cover-frame\">");
            sb.Append("        <img src=\"").Append(Escape(coverDataUri)).AppendLine("\" alt=\"cover\">");
            sb.AppendLine("      </div>");
        }

        sb.AppendLine("      <div class=\"title-block\">");
        var mainTitle = string.IsNullOrWhiteSpace(spec.Title)
            ? (string.IsNullOrWhiteSpace(spec.SongTitle) ? "舞萌 DX 手序" : spec.SongTitle.Trim())
            : spec.Title.Trim();
        sb.Append("        <h1 class=\"main-title\">").Append(Escape(mainTitle)).AppendLine("</h1>");

        if (!string.IsNullOrWhiteSpace(spec.Subtitle))
        {
            sb.Append("        <div class=\"subtitle-line\">").Append(Escape(spec.Subtitle.Trim())).AppendLine("</div>");
        }

        var hasMeta = !string.IsNullOrEmpty(diffLabel) ||
                      !string.IsNullOrWhiteSpace(spec.Level) ||
                      !string.IsNullOrEmpty(chartType) ||
                      spec.Bpm is > 0 ||
                      (!string.IsNullOrWhiteSpace(spec.SongTitle) &&
                       !mainTitle.Contains(spec.SongTitle.Trim(), StringComparison.OrdinalIgnoreCase));

        if (hasMeta)
        {
            sb.AppendLine("        <div class=\"meta-row\">");

            if (!string.IsNullOrEmpty(diffLabel) || !string.IsNullOrWhiteSpace(spec.Level))
            {
                var diffText = string.Join(" ", new[] { diffLabel, spec.Level?.Trim() }.Where(s => !string.IsNullOrEmpty(s)));
                sb.Append("          <span class=\"badge-pill\" style=\"background:")
                    .Append(diffBg)
                    .Append(";color:")
                    .Append(diffFg)
                    .Append(";border:1px solid ")
                    .Append(diffBorder)
                    .Append(";\">")
                    .Append(Escape(diffText))
                    .AppendLine("</span>");
            }

            if (!string.IsNullOrEmpty(chartType))
            {
                var typeClass = chartType == "DX" ? "badge-type-dx" : "badge-type-sd";
                sb.Append("          <span class=\"badge-pill ").Append(typeClass).Append("\">")
                    .Append(Escape(chartType)).AppendLine("</span>");
            }

            if (spec.Bpm is > 0)
            {
                var bpmText = Math.Abs(spec.Bpm.Value - Math.Round(spec.Bpm.Value)) < 0.05
                    ? $"BPM {Math.Round(spec.Bpm.Value):0}"
                    : $"BPM {spec.Bpm.Value.ToString("0.#", CultureInfo.InvariantCulture)}";
                sb.Append("          <span class=\"badge-pill badge-bpm\">").Append(Escape(bpmText)).AppendLine("</span>");
            }

            if (!string.IsNullOrWhiteSpace(spec.SongTitle) &&
                !mainTitle.Contains(spec.SongTitle.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                sb.Append("          <span class=\"badge-pill badge-song\">").Append(Escape(spec.SongTitle.Trim())).AppendLine("</span>");
            }

            sb.AppendLine("        </div>");
        }

        var solverBadge = string.IsNullOrWhiteSpace(spec.SolverBadge) ? null : spec.SolverBadge.Trim();
        if (spec.Pages > 1) solverBadge = $"第 {spec.Page}/{spec.Pages} 页 · 仅本页 {solverBadge}";
        if (spec.ActualRange != null && spec.Subtitle != spec.ActualRange)
            solverBadge = $"{spec.ActualRange} · {solverBadge}";
        var techniqueTags = (spec.TechniqueTags ?? [])
            .Where(t => !string.IsNullOrWhiteSpace(t))
            .Select(t => t.Trim())
            .Distinct(StringComparer.Ordinal)
            .Take(6)
            .ToList();

        if (solverBadge is not null || techniqueTags.Count > 0)
        {
            sb.AppendLine("        <div class=\"stage4-meta-row\">");
            if (solverBadge is not null)
            {
                var (solverClass, dotColor) = ResolveSolverBadgeStyle(solverBadge);
                sb.Append("          <span class=\"badge-solver ").Append(solverClass).Append("\" data-solver-badge=\"true\">")
                    .Append("<span class=\"solver-dot\" style=\"background:").Append(dotColor).Append(";\"></span>")
                    .Append(Escape(solverBadge))
                    .AppendLine("</span>");
            }

            foreach (var tag in techniqueTags)
            {
                sb.Append("          <span class=\"tag-technique\" data-technique-tag=\"true\">")
                    .Append(Escape(tag))
                    .AppendLine("</span>");
            }

            sb.AppendLine("        </div>");
        }

        sb.AppendLine("      </div>");
        sb.AppendLine("    </div>");

        if (!isSingle || used.HasLeft || used.HasRight || used.HasEach || used.HasBreak || used.HasRadialDepth)
        {
            sb.AppendLine("    <div class=\"legend-bar\">");
            sb.AppendLine("      <div class=\"legend-row\">");
            if (used.HasLeft || !used.HasAnyHand)
            {
                if (skin is not null)
                {
                    sb.AppendLine("        <span class=\"legend-chip\"><span class=\"legend-hand-badge\" style=\"background:#0284C7;border:1.5px solid #7DD3FC;\">L</span>左手</span>");
                }
                else
                {
                    sb.AppendLine("        <span class=\"legend-chip\"><span class=\"legend-dot\" style=\"background:#38BDF8;\"></span>左手</span>");
                }
            }
            if (used.HasRight || !used.HasAnyHand)
            {
                if (skin is not null)
                {
                    sb.AppendLine("        <span class=\"legend-chip\"><span class=\"legend-hand-badge\" style=\"background:#EA580C;border:1.5px solid #FDBA74;\">R</span>右手</span>");
                }
                else
                {
                    sb.AppendLine("        <span class=\"legend-chip\"><span class=\"legend-dot\" style=\"background:#FB923C;\"></span>右手</span>");
                }
            }
            sb.AppendLine("      </div>");
            if (used.HasEach || used.HasBreak || used.HasRadialDepth)
            {
                sb.AppendLine("      <div class=\"legend-row\">");
                if (used.HasRadialDepth)
                {
                    sb.AppendLine("        <span class=\"legend-chip legend-chip-depth\">外先 → 内后</span>");
                }
                if (used.HasEach)
                {
                    var eachRef = UseSkinSprite(skin, globalUsedSprites, "tap_each", out var eachSp);
                    if (eachRef is not null && eachSp is not null)
                    {
                        sb.Append($"        <span class=\"legend-chip\"><svg class=\"legend-sprite\" viewBox=\"0 0 {eachSp.ViewW} {eachSp.ViewH}\" aria-hidden=\"true\"><use href=\"{eachRef}\" width=\"{eachSp.ViewW}\" height=\"{eachSp.ViewH}\"/></svg>双押</span>");
                        sb.AppendLine();
                    }
                    else
                    {
                        sb.AppendLine("        <span class=\"legend-chip\"><span class=\"legend-dot\" style=\"background:#FACC15;\"></span>双押</span>");
                    }
                }
                if (used.HasBreak)
                {
                    var breakRef = UseSkinSprite(skin, globalUsedSprites, "break", out var breakSp);
                    if (breakRef is not null && breakSp is not null)
                    {
                        sb.Append($"        <span class=\"legend-chip\"><svg class=\"legend-sprite\" viewBox=\"0 0 {breakSp.ViewW} {breakSp.ViewH}\" aria-hidden=\"true\"><use href=\"{breakRef}\" width=\"{breakSp.ViewW}\" height=\"{breakSp.ViewH}\"/></svg>绝赞</span>");
                        sb.AppendLine();
                    }
                    else
                    {
                        sb.AppendLine("        <span class=\"legend-chip\"><span class=\"legend-dot-break\"></span>绝赞</span>");
                    }
                }
                sb.AppendLine("      </div>");
            }
            sb.AppendLine("    </div>");
        }

        sb.AppendLine("  </header>");
    }

    private static (string CssClass, string DotColor) ResolveSolverBadgeStyle(string badge)
    {
        if (badge.Contains("未复验", StringComparison.Ordinal) || badge.Contains("未验证", StringComparison.Ordinal) ||
            badge.Contains("留白", StringComparison.Ordinal) ||
            badge.Contains("局部", StringComparison.Ordinal) ||
            badge.Contains("冲突", StringComparison.Ordinal))
        {
            return ("badge-solver-partial", "#FBBF24");
        }

        if (badge.Contains("240Hz", StringComparison.OrdinalIgnoreCase) ||
            badge.Contains("验证", StringComparison.Ordinal))
        {
            return ("badge-solver-verified", "#34D399");
        }

        return ("badge-solver-neutral", "#818CF8");
    }

    private static void AppendPanelCard(
        StringBuilder sb,
        MaiMaiChartGuidePanel panel,
        string cardClass,
        NoteSkinSet? skin,
        string? coverDataUri,
        Dictionary<string, SkinSprite> globalUsedSprites,
        GlobalDefsUsage defsUsage)
    {
        var hasCaption = !string.IsNullOrWhiteSpace(panel.Caption);
        var fullCardClass = hasCaption ? cardClass.Trim() : $"{cardClass.Trim()} panel-no-caption";
        sb.Append("    <section class=\"").Append(fullCardClass).AppendLine("\">");

        var hasTitle = !string.IsNullOrWhiteSpace(panel.Title);
        var hasSubtitle = !string.IsNullOrWhiteSpace(panel.Subtitle);
        var hasBadge = !string.IsNullOrWhiteSpace(panel.Badge);
        var hasHead = hasTitle || hasSubtitle || hasBadge;
        if (hasHead)
        {
            var headClass = hasSubtitle ? "panel-head" : "panel-head panel-head-compact";
            sb.Append("      <div class=\"").Append(headClass).AppendLine("\">");
            if (hasTitle || hasSubtitle)
            {
                sb.AppendLine("        <div class=\"panel-title-wrap\">");
                if (hasTitle)
                {
                    sb.Append("          <h2 class=\"panel-title\">").Append(Escape(panel.Title.Trim())).AppendLine("</h2>");
                }
                if (hasSubtitle)
                {
                    sb.Append("          <div class=\"panel-subtitle\">").Append(Escape(panel.Subtitle!.Trim())).AppendLine("</div>");
                }
                sb.AppendLine("        </div>");
            }

            if (hasBadge)
            {
                sb.Append("        <span class=\"panel-badge\">").Append(Escape(panel.Badge!.Trim())).AppendLine("</span>");
            }
            sb.AppendLine("      </div>");
        }

        sb.AppendLine("      <div class=\"ring-wrap\">");
        AppendPanelSvg(sb, panel, skin, coverDataUri, globalUsedSprites, defsUsage);
        sb.AppendLine("      </div>");

        if (hasCaption)
        {
            sb.Append("      <div class=\"panel-caption\">").Append(Escape(panel.Caption!.Trim())).AppendLine("</div>");
        }

        sb.AppendLine("    </section>");
    }

    private static void AppendPanelSvg(
        StringBuilder sb,
        MaiMaiChartGuidePanel panel,
        NoteSkinSet? skin,
        string? coverDataUri,
        Dictionary<string, SkinSprite> globalUsedSprites,
        GlobalDefsUsage defsUsage)
    {
        var steps = (panel.Steps ?? []).Take(24).ToList();
        var slides = (panel.Slides ?? []).Take(12).ToList();

        var parsedSteps = ParseSteps(steps);
        var arrowSpacing = skin is not null ? 21.5 : 30.0;
        var resolvedSlides = ResolveSlides(slides, arrowSpacing);

        var showTouchGrid = panel.ShowTouchGrid || parsedSteps.Any(s => s.IsTouch);
        var activeButtons = new HashSet<int>();
        foreach (var s in parsedSteps)
        {
            if (s.ButtonKey is >= 1 and <= 8)
            {
                activeButtons.Add(s.ButtonKey.Value);
            }
        }
        foreach (var sl in resolvedSlides)
        {
            if (sl.Track.StartKey is >= 1 and <= 8) activeButtons.Add(sl.Track.StartKey);
            if (sl.Track.EndKey is >= 1 and <= 8) activeButtons.Add(sl.Track.EndKey);
        }

        var stepOrderCounts = new Dictionary<int, int>();
        foreach (var s in parsedSteps)
        {
            if (s.Order.HasValue)
            {
                stepOrderCounts[s.Order.Value] = stepOrderCounts.GetValueOrDefault(s.Order.Value) + 1;
            }
        }

        // Slide simultaneity & double-star tracking:
        // NEVER infer Each/Double-Star merely because two sequential slides share StartKey!
        // Only same positive Order >= 2 slides, explicit IsEach, or multi-track '*'/'/' notation count as simultaneous Each.
        var slideOrderCounts = new Dictionary<int, int>();
        var slideStartOrderCounts = new Dictionary<(int StartKey, int Order), int>();
        var multiNotationStartKeys = new HashSet<int>();
        var doubleStarOrderKeys = new HashSet<(int StartKey, int Order)>();

        foreach (var sl in resolvedSlides)
        {
            if (sl.Spec.Order is > 0)
            {
                var ord = sl.Spec.Order.Value;
                slideOrderCounts[ord] = slideOrderCounts.GetValueOrDefault(ord) + 1;
                if (sl.Track.StartKey is >= 1 and <= 8)
                {
                    var pair = (sl.Track.StartKey, ord);
                    var cnt = slideStartOrderCounts.GetValueOrDefault(pair) + 1;
                    slideStartOrderCounts[pair] = cnt;
                    if (cnt >= 2)
                    {
                        doubleStarOrderKeys.Add(pair);
                    }
                }
            }

            if (sl.IsSameHeadMultiNotation && sl.Track.StartKey is >= 1 and <= 8)
            {
                multiNotationStartKeys.Add(sl.Track.StartKey);
            }
        }

        // Collect auto-generated slide star heads BEFORE computing radial order depths so Star heads, Holds,
        // and Taps all share ONE unified "外先内后" order->radius mapping and Painter's order!
        var autoStarCandidates = CollectAutoSlideStarHeads(
            parsedSteps, resolvedSlides, slideOrderCounts, doubleStarOrderKeys, multiNotationStartKeys);

        var (orderRadiusMap, densityScale) = ComputeUnifiedRadialLayout(parsedSteps, autoStarCandidates);

        // True arcade "外先内后" radial approach placement for ALL steps (Tap, Break, Ex, Hold, Star)
        var placedSteps = PlaceSteps(parsedSteps, stepOrderCounts, orderRadiusMap, densityScale);
        var placedAutoStars = PlaceAutoSlideStars(autoStarCandidates, orderRadiusMap, densityScale);

        // On dense 10~12 step panels, consecutive same-key jacks can have <34px radial gap; apply clean alternating
        // tangential stagger while preserving strict monotonic RadialRadius so later notes never hide behind earlier ones.
        ApplyTightSameKeyStagger(placedSteps, placedAutoStars);

        var obstacles = new List<RectBox>();
        for (var k = 1; k <= 8; k++)
        {
            var lp = Ma2SlideGeometry.GetOuterLabelPoint(k, CenterX, CenterY, RingRadius, KeyLabelExtraRadius);
            obstacles.Add(RectBox.FromCenter(lp.X, lp.Y, 30, 30));
        }
        foreach (var ps in placedSteps)
        {
            // Hard obstacle covering the full visual note + L/R shoulder badge + >=8px clear margin
            var obsSize = 48.0 * ps.NoteScale + 18.0;
            obstacles.Add(RectBox.FromCenter(ps.Pos.X, ps.Pos.Y, obsSize, obsSize));
        }
        foreach (var star in placedAutoStars)
        {
            var obsSize = 52.0 * star.NoteScale + 16.0;
            obstacles.Add(RectBox.FromCenter(star.Pos.X, star.Pos.Y, obsSize, obsSize));
        }

        var bodySb = new StringBuilder(8192);

        // Layer 1: Authentic pure-black circular arcade screen + dimmed jacket BGA + official white judgment ring
        AppendRingBase(bodySb, showTouchGrid, activeButtons, skin, globalUsedSprites, defsUsage, coverDataUri);

        // Layer 2: Subtle radial approach guide lines from inward notes (Taps, Holds, Stars) straight to outer judgment dot
        AppendRadialApproachLines(bodySb, placedSteps, placedAutoStars);

        // Layer 3: Authentic golden Each connecting arcs at each simultaneous Order's true radial depth
        AppendEachArcs(bodySb, placedSteps, placedAutoStars);

        // Layer 4: Subtle lightweight hand-movement dashed trails along true radial coordinates,
        // continuing from Slide.EndKey after a hand executes a slide!
        var handTrailsByHand = BuildHandTrailEvents(placedSteps, resolvedSlides, orderRadiusMap);
        var shouldShowTrails = panel.ShowHandPaths ??
                               (handTrailsByHand.Left.Count >= 2 || handTrailsByHand.Right.Count >= 2);
        if (shouldShowTrails)
        {
            AppendHandTrails(bodySb, handTrailsByHand);
        }

        // Layer 5: Authentic crystal-clear official Slide chevrons (+ L/R hand-color halo & glow in skin mode) + WiFi
        AppendSlideTracks(bodySb, resolvedSlides, slideOrderCounts, skin, globalUsedSprites, defsUsage);

        // Layer 6+7: Unified Painter's order across ALL Steps (Tap/Hold/Star/Touch) AND auto Slide Star heads:
        // innermost/later notes drawn FIRST, outermost/earliest notes drawn LAST on top (zero z-fighting or inversion!).
        var holdInnerSameKeyGaps = ComputeHoldInnerSameKeyGaps(placedSteps, placedAutoStars);
        var drawQueue = new List<UnifiedNoteRenderItem>(placedSteps.Count + placedAutoStars.Count);
        foreach (var ps in placedSteps)
        {
            drawQueue.Add(UnifiedNoteRenderItem.FromStep(ps));
        }
        foreach (var star in placedAutoStars)
        {
            drawQueue.Add(UnifiedNoteRenderItem.FromAutoStar(star));
        }

        foreach (var item in drawQueue
                     .OrderBy(i => i.RadialRadius)
                     .ThenByDescending(i => i.Order ?? int.MaxValue)
                     .ThenBy(i => i.IsAutoStar ? 0 : 1)
                     .ThenBy(i => i.SortIndex))
        {
            if (item.Step is { } ps)
            {
                var isDoubleStar = IsDoubleStarForStep(ps, doubleStarOrderKeys, multiNotationStartKeys);
                double? innerSameKeyGap = holdInnerSameKeyGaps.TryGetValue(ps.OriginalIndex, out var g) ? g : null;
                var sourceId = steps[ps.OriginalIndex].EventId;
                if (sourceId.HasValue) bodySb.AppendLine($"<g data-event-id=\"{sourceId}\">");
                AppendStepNote(bodySb, ps, isDoubleStar, innerSameKeyGap, skin, globalUsedSprites);
                if (sourceId.HasValue) bodySb.AppendLine("</g>");
            }
            else if (item.AutoStar is { } star)
            {
                var orderAttr = star.Order.HasValue ? star.Order.Value.ToString(CultureInfo.InvariantCulture) : "";
                bodySb.AppendLine($"          <g data-star-key=\"{star.StartKey}\" data-star-order=\"{orderAttr}\" data-star-radius=\"{Fmt(star.RadialRadius)}\">");
                bodySb.AppendLine($"<g data-star-hand=\"{star.Hand}\">");
                AppendStarHead(
                    bodySb, star.Pos, star.Hand, star.IsBreak, star.IsEx, star.Order,
                    isEach: star.IsEach, isDoubleStar: star.IsDoubleStar, noteScale: star.NoteScale,
                    skin: skin, globalUsedSprites: globalUsedSprites);
                bodySb.AppendLine("          </g></g>");
            }
        }

        // Layer 8: Slide sequential order badges (headless / shared-start only) + sleek skin-mode L/R end hand badges
        AppendSlideBadges(bodySb, resolvedSlides, slideOrderCounts, placedSteps, placedAutoStars, skin is not null, obstacles);

        // Layer 9: Collision-free callout pills & slide timing pills
        AppendCalloutPills(bodySb, placedSteps, resolvedSlides, obstacles);

        sb.AppendLine($"        <svg class=\"ring-svg\" viewBox=\"0 0 {Fmt(SvgSize)} {Fmt(SvgSize)}\" xmlns=\"http://www.w3.org/2000/svg\">");
        sb.Append(bodySb);
        sb.AppendLine("        </svg>");
    }

    private static string? UseSkinSprite(
        NoteSkinSet? skin,
        Dictionary<string, SkinSprite> globalUsedSprites,
        string key) => UseSkinSprite(skin, globalUsedSprites, key, out _);

    private static string? UseSkinSprite(
        NoteSkinSet? skin,
        Dictionary<string, SkinSprite> globalUsedSprites,
        string key,
        out SkinSprite? sprite)
    {
        sprite = skin?.TryGet(key);
        if (sprite is null)
        {
            return null;
        }

        globalUsedSprites[key] = sprite;
        return $"#skin-{key}";
    }

    private static void AppendRingBase(
        StringBuilder sb,
        bool showTouchGrid,
        HashSet<int> activeButtons,
        NoteSkinSet? skin,
        Dictionary<string, SkinSprite> globalUsedSprites,
        GlobalDefsUsage defsUsage,
        string? coverDataUri)
    {
        // Sleek arcade cabinet outer circular bezel frame
        sb.AppendLine($"          <circle cx=\"{Fmt(CenterX)}\" cy=\"{Fmt(CenterY)}\" r=\"191\" fill=\"#151B28\" stroke=\"#3A4660\" stroke-width=\"2.2\"/>");
        sb.AppendLine($"          <circle cx=\"{Fmt(CenterX)}\" cy=\"{Fmt(CenterY)}\" r=\"184\" fill=\"#04060B\" stroke=\"rgba(255,255,255,0.14)\" stroke-width=\"1.2\"/>");

        // Dimmed jacket BGA inside the circular screen (shared symbol from global <defs>).
        // Wrap in <g clip-path="..."> so clip-path evaluates in unshifted 0..480 SVG space rather than <use>'s local x/y offset!
        if (!string.IsNullOrEmpty(coverDataUri))
        {
            defsUsage.NeedCoverBga = true;
            sb.AppendLine("          <g clip-path=\"url(#guide-screen-clip)\">");
            sb.AppendLine($"            <use href=\"#guide-cover-bga\" x=\"{Fmt(CenterX - 182)}\" y=\"{Fmt(CenterY - 182)}\" width=\"364\" height=\"364\" opacity=\"0.22\"/>");
            sb.AppendLine("          </g>");
            sb.AppendLine($"          <circle cx=\"{Fmt(CenterX)}\" cy=\"{Fmt(CenterY)}\" r=\"182\" fill=\"url(#guide-vignette)\"/>");
        }

        // Official 33-sensor Touch panel overlay when Touch is active
        if (showTouchGrid)
        {
            var touchPanelRef = UseSkinSprite(skin, globalUsedSprites, "touch_panel");
            if (touchPanelRef is not null)
            {
                var d = RingRadius * 2.0;
                sb.AppendLine($"          <use href=\"{touchPanelRef}\" x=\"{Fmt(CenterX - RingRadius)}\" y=\"{Fmt(CenterY - RingRadius)}\" width=\"{Fmt(d)}\" height=\"{Fmt(d)}\" opacity=\"0.82\"/>");
            }
            else
            {
                sb.AppendLine($"          <circle cx=\"{Fmt(CenterX)}\" cy=\"{Fmt(CenterY)}\" r=\"86\" fill=\"none\" stroke=\"rgba(255,255,255,0.14)\" stroke-width=\"1.2\" stroke-dasharray=\"4 5\"/>");
                sb.AppendLine($"          <circle cx=\"{Fmt(CenterX)}\" cy=\"{Fmt(CenterY)}\" r=\"28\" fill=\"rgba(255,255,255,0.04)\" stroke=\"rgba(255,255,255,0.22)\" stroke-width=\"1.3\"/>");
                foreach (var (name, point) in Ma2SlideGeometry.GetAllTouchSensors(CenterX, CenterY, RingRadius))
                {
                    if (name is "C" or "C1" or "C2")
                    {
                        continue;
                    }
                    sb.AppendLine($"          <circle cx=\"{Fmt(point.X)}\" cy=\"{Fmt(point.Y)}\" r=\"3.0\" fill=\"rgba(255,255,255,0.22)\"/>");
                }
            }
        }

        // Official SEGA white judgment line + 8 luminous white sensor dots
        var outlineRef = UseSkinSprite(skin, globalUsedSprites, "outline");
        if (outlineRef is not null)
        {
            var outlineSize = RingRadius * OfficialOutlineScaleFactor;
            var half = outlineSize / 2.0;
            sb.AppendLine($"          <use href=\"{outlineRef}\" x=\"{Fmt(CenterX - half)}\" y=\"{Fmt(CenterY - half)}\" width=\"{Fmt(outlineSize)}\" height=\"{Fmt(outlineSize)}\" opacity=\"0.96\"/>");
        }
        else
        {
            sb.AppendLine($"          <circle cx=\"{Fmt(CenterX)}\" cy=\"{Fmt(CenterY)}\" r=\"{Fmt(RingRadius)}\" fill=\"none\" stroke=\"rgba(255,255,255,0.88)\" stroke-width=\"2.6\"/>");
            for (var k = 1; k <= 8; k++)
            {
                var pt = Ma2SlideGeometry.GetButtonPoint(k, CenterX, CenterY, RingRadius);
                sb.AppendLine($"          <circle cx=\"{Fmt(pt.X)}\" cy=\"{Fmt(pt.Y)}\" r=\"6.2\" fill=\"#FFFFFF\" stroke=\"rgba(15,23,42,0.75)\" stroke-width=\"1.5\"/>");
            }
        }

        // Clean outer cabinet button numbers 1..8
        for (var k = 1; k <= 8; k++)
        {
            var isActive = activeButtons.Contains(k);
            var lbl = Ma2SlideGeometry.GetOuterLabelPoint(k, CenterX, CenterY, RingRadius, KeyLabelExtraRadius);
            var badgeFill = isActive ? "#1E293B" : "#101624";
            var badgeStroke = isActive ? "#94A3B8" : "#2D384F";
            var textFill = isActive ? "#FFFFFF" : "#8B9BB4";

            sb.AppendLine($"          <circle cx=\"{Fmt(lbl.X)}\" cy=\"{Fmt(lbl.Y)}\" r=\"13.5\" fill=\"{badgeFill}\" stroke=\"{badgeStroke}\" stroke-width=\"1.4\"/>");
            sb.AppendLine($"          <text x=\"{Fmt(lbl.X)}\" y=\"{Fmt(lbl.Y + 0.5)}\" text-anchor=\"middle\" dominant-baseline=\"central\" fill=\"{textFill}\" font-size=\"18\" font-weight=\"800\" style=\"font-variant-numeric:tabular-nums\">{k}</text>");
        }
    }

    /// <summary>
    ///     Draws subtle radial dashed approach guide lines connecting inner-ring notes (Taps, Holds, Stars)
    ///     directly outward to their target judgment dot.
    /// </summary>
    private static void AppendRadialApproachLines(
        StringBuilder sb,
        List<PlacedStep> placedSteps,
        List<PlacedAutoStar> placedAutoStars)
    {
        var innermostByKey = new Dictionary<int, (Ma2Point Pos, double Radius)>();

        foreach (var s in placedSteps)
        {
            if (!s.ButtonKey.HasValue || s.RadialRadius >= RingRadius - 2.0)
            {
                continue;
            }

            var k = s.ButtonKey.Value;
            if (!innermostByKey.TryGetValue(k, out var existing) || s.RadialRadius < existing.Radius)
            {
                innermostByKey[k] = (s.Pos, s.RadialRadius);
            }
        }

        foreach (var star in placedAutoStars)
        {
            if (star.RadialRadius >= RingRadius - 2.0)
            {
                continue;
            }

            var k = star.StartKey;
            if (!innermostByKey.TryGetValue(k, out var existing) || star.RadialRadius < existing.Radius)
            {
                innermostByKey[k] = (star.Pos, star.RadialRadius);
            }
        }

        foreach (var (key, entry) in innermostByKey.OrderBy(kv => kv.Key))
        {
            var innerRayPt = Ma2SlideGeometry.GetButtonPoint(key, CenterX, CenterY, entry.Radius);
            var outerDot = Ma2SlideGeometry.GetButtonPoint(key, CenterX, CenterY, RingRadius);
            sb.AppendLine($"          <line x1=\"{Fmt(innerRayPt.X)}\" y1=\"{Fmt(innerRayPt.Y)}\" x2=\"{Fmt(outerDot.X)}\" y2=\"{Fmt(outerDot.Y)}\" stroke=\"rgba(255,255,255,0.20)\" stroke-width=\"1.3\" stroke-dasharray=\"3 4\" stroke-linecap=\"round\"/>");
        }
    }

    /// <summary>
    ///     Draws authentic maimai DX golden-yellow simultaneous (Each) guide arcs at each simultaneous Order's exact radial depth.
    /// </summary>
    private static void AppendEachArcs(
        StringBuilder sb,
        List<PlacedStep> placedSteps,
        List<PlacedAutoStar> placedAutoStars)
    {
        var nodes = new List<(int Order, int ButtonKey, double RadialRadius)>(placedSteps.Count + placedAutoStars.Count);
        foreach (var s in placedSteps)
        {
            if (s.Order.HasValue && s.ButtonKey.HasValue)
            {
                nodes.Add((s.Order.Value, s.ButtonKey.Value, s.RadialRadius));
            }
        }
        foreach (var star in placedAutoStars)
        {
            if (star.Order.HasValue)
            {
                nodes.Add((star.Order.Value, star.StartKey, star.RadialRadius));
            }
        }

        var simultaneousGroups = nodes
            .GroupBy(n => n.Order)
            .Where(g => g.Select(x => x.ButtonKey).Distinct().Count() >= 2);

        foreach (var group in simultaneousGroups)
        {
            var entries = group
                .GroupBy(x => x.ButtonKey)
                .Select(g => g.First())
                .OrderBy(x => x.ButtonKey)
                .ToList();

            var radius = entries.Average(x => x.RadialRadius);
            if (radius < 20.0)
            {
                continue;
            }

            if (entries.Count == 2)
            {
                AppendSingleEachArc(sb, entries[0].ButtonKey, entries[1].ButtonKey, radius);
            }
            else
            {
                for (var i = 0; i < entries.Count; i++)
                {
                    AppendSingleEachArc(sb, entries[i].ButtonKey, entries[(i + 1) % entries.Count].ButtonKey, radius);
                }
            }
        }
    }

    private static void AppendSingleEachArc(StringBuilder sb, int keyA, int keyB, double radius)
    {
        var cwSteps = (keyB - keyA + 8) % 8;
        if (cwSteps == 0)
        {
            return;
        }

        var startKey = cwSteps <= 4 ? keyA : keyB;
        var endKey = cwSteps <= 4 ? keyB : keyA;

        var p1 = Ma2SlideGeometry.GetButtonPoint(startKey, CenterX, CenterY, radius);
        var p2 = Ma2SlideGeometry.GetButtonPoint(endKey, CenterX, CenterY, radius);

        sb.AppendLine($"          <path d=\"M {Fmt(p1.X)} {Fmt(p1.Y)} A {Fmt(radius)} {Fmt(radius)} 0 0 1 {Fmt(p2.X)} {Fmt(p2.Y)}\" fill=\"none\" stroke=\"#FDE047\" stroke-width=\"3.0\" stroke-linecap=\"round\" opacity=\"0.80\"/>");
    }

    private static (List<HandTrailEvent> Left, List<HandTrailEvent> Right) BuildHandTrailEvents(
        List<PlacedStep> placedSteps,
        List<ResolvedSlide> resolvedSlides,
        Dictionary<int, double> orderRadiusMap)
    {
        return (
            BuildHandTrailEventsForHand("L", placedSteps, resolvedSlides, orderRadiusMap),
            BuildHandTrailEventsForHand("R", placedSteps, resolvedSlides, orderRadiusMap));
    }

    private static List<HandTrailEvent> BuildHandTrailEventsForHand(
        string hand,
        List<PlacedStep> placedSteps,
        List<ResolvedSlide> resolvedSlides,
        Dictionary<int, double> orderRadiusMap)
    {
        var handSteps = placedSteps
            .Where(s => s.Hand == hand && s.Order.HasValue)
            .OrderBy(s => s.Order!.Value)
            .ThenBy(s => s.OriginalIndex)
            .ToList();

        // Map slides to the step that launches them for this hand so the hand exits at Slide.EndKey!
        var slideByStepIndex = new Dictionary<int, ResolvedSlide>();
        var consumedSlides = new HashSet<int>();

        for (var si = 0; si < resolvedSlides.Count; si++)
        {
            var sl = resolvedSlides[si];
            var startKey = sl.Track.StartKey;
            if (startKey is < 1 or > 8)
            {
                continue;
            }

            // Pass 1: Exact Order + StartKey match
            if (sl.Spec.Order is > 0)
            {
                var ord = sl.Spec.Order.Value;
                var candidate = handSteps
                    .Where(s => s.ButtonKey == startKey && s.Order == ord && !slideByStepIndex.ContainsKey(s.OriginalIndex))
                    .Where(s => sl.Hand == hand)
                    .OrderByDescending(s => s.Kind is "star" or "break_star")
                    .FirstOrDefault();

                if (candidate is not null)
                {
                    slideByStepIndex[candidate.OriginalIndex] = sl;
                    consumedSlides.Add(si);
                }
            }
            // Pass 2: Legacy unordered slide with matching Hand -> bind to this hand's matching StartKey step
            else if (sl.Hand == hand)
            {
                var candidate = handSteps
                    .Where(s => s.ButtonKey == startKey && !slideByStepIndex.ContainsKey(s.OriginalIndex))
                    .OrderByDescending(s => s.Kind is "star" or "break_star")
                    .ThenByDescending(s => s.Order ?? 0)
                    .FirstOrDefault();

                if (candidate is not null)
                {
                    slideByStepIndex[candidate.OriginalIndex] = sl;
                    consumedSlides.Add(si);
                }
            }
        }

        var events = new List<HandTrailEvent>(handSteps.Count + resolvedSlides.Count);
        foreach (var ps in handSteps)
        {
            var entryKey = ps.ButtonKey.HasValue
                ? ps.ButtonKey.Value.ToString(CultureInfo.InvariantCulture)
                : (ps.TouchSensor ?? "");

            if (slideByStepIndex.TryGetValue(ps.OriginalIndex, out var attachedSlide))
            {
                var endKey = attachedSlide.Track.EndKey;
                var exitPos = Ma2SlideGeometry.GetButtonPoint(endKey, CenterX, CenterY, RingRadius);
                events.Add(new HandTrailEvent(
                    ps.Order!.Value,
                    ps.OriginalIndex,
                    ps.Pos,
                    exitPos,
                    entryKey,
                    endKey.ToString(CultureInfo.InvariantCulture),
                    IsSlide: true));
            }
            else
            {
                events.Add(new HandTrailEvent(
                    ps.Order!.Value,
                    ps.OriginalIndex,
                    ps.Pos,
                    ps.Pos,
                    entryKey,
                    entryKey,
                    IsSlide: false));
            }
        }

        // Unmatched ordered slides owned by this hand also participate in the hand's trajectory
        for (var si = 0; si < resolvedSlides.Count; si++)
        {
            if (consumedSlides.Contains(si))
            {
                continue;
            }

            var sl = resolvedSlides[si];
            if (sl.Hand != hand || sl.Spec.Order is not > 0)
            {
                continue;
            }

            var ord = sl.Spec.Order.Value;
            var startKey = sl.Track.StartKey;
            var endKey = sl.Track.EndKey;
            if (startKey is < 1 or > 8 || endKey is < 1 or > 8)
            {
                continue;
            }

            var startRadius = orderRadiusMap.GetValueOrDefault(ord, RingRadius);
            var entryPos = Ma2SlideGeometry.GetButtonPoint(startKey, CenterX, CenterY, startRadius);
            var exitPos = Ma2SlideGeometry.GetButtonPoint(endKey, CenterX, CenterY, RingRadius);
            events.Add(new HandTrailEvent(
                ord,
                1000 + si,
                entryPos,
                exitPos,
                startKey.ToString(CultureInfo.InvariantCulture),
                endKey.ToString(CultureInfo.InvariantCulture),
                IsSlide: true));
        }

        return events
            .OrderBy(e => e.Order)
            .ThenBy(e => e.SequenceIndex)
            .ToList();
    }

    private static void AppendHandTrails(
        StringBuilder sb,
        (List<HandTrailEvent> Left, List<HandTrailEvent> Right) handTrails)
    {
        foreach (var (hand, seq) in new[] { ("L", handTrails.Left), ("R", handTrails.Right) })
        {
            if (seq.Count < 2)
            {
                continue;
            }

            var palette = GetHandPalette(hand);
            for (var i = 0; i < seq.Count - 1; i++)
            {
                var prev = seq[i];
                var next = seq[i + 1];
                var from = prev.ExitPos;
                var to = next.EntryPos;
                var dist = double.Hypot(to.X - from.X, to.Y - from.Y);
                if (dist < 22)
                {
                    continue;
                }

                // Smaller curvature for inward radial spiral trails so sweeps look crisp and natural
                var trim = Math.Min(22.0, dist * 0.32);
                var trail = Ma2SlideGeometry.BuildHandTrailPath(
                    from, to, CenterX, CenterY, RingRadius,
                    bendOutward: hand == "R",
                    curvature: 0.16,
                    trimEnd: trim);

                if (string.IsNullOrWhiteSpace(trail.SvgPath))
                {
                    continue;
                }

                sb.AppendLine($"          <path class=\"hand-trail\" data-trail-hand=\"{hand}\" data-trail-from-key=\"{Escape(prev.ExitKey)}\" data-trail-to-key=\"{Escape(next.EntryKey)}\" data-trail-from-x=\"{Fmt(from.X)}\" data-trail-from-y=\"{Fmt(from.Y)}\" d=\"{Escape(trail.SvgPath)}\" fill=\"none\" stroke=\"{palette.Primary}\" stroke-width=\"2.0\" stroke-dasharray=\"6 5\" stroke-linecap=\"round\" opacity=\"0.62\"/>");
                sb.AppendLine($"          <polygon points=\"-4.2,-3.6 5.4,0 -4.2,3.6 -1.5,0\" fill=\"{palette.Primary}\" transform=\"translate({Fmt(trail.End.X)},{Fmt(trail.End.Y)}) rotate({Fmt(trail.EndAngleDeg)})\" opacity=\"0.78\"/>");
            }
        }
    }

    private static void AppendSlideTracks(
        StringBuilder sb,
        List<ResolvedSlide> slides,
        Dictionary<int, int> slideOrderCounts,
        NoteSkinSet? skin,
        Dictionary<string, SkinSprite> globalUsedSprites,
        GlobalDefsUsage defsUsage)
    {
        // Draw normal cyan slides first, then yellow Each slides & Break slides on top so simultaneous stars pop cleanly
        var orderedSlides = slides
            .OrderBy(s => s.IsBreak ? 2 : (IsEachSlide(s, slideOrderCounts) ? 1 : 0))
            .ToList();

        foreach (var sl in orderedSlides)
        {
            var isEach = IsEachSlide(sl, slideOrderCounts);
            var slideKindTag = sl.IsBreak ? "break" : (isEach ? "each" : "normal");

            sb.AppendLine($"          <g data-slide-kind=\"{slideKindTag}\" data-slide-hand=\"{sl.Hand}\" data-slide-start=\"{sl.Track.StartKey}\" data-slide-end=\"{sl.Track.EndKey}\" data-event-ids=\"{string.Join(',', sl.Spec.EventIds)}\" data-head-id=\"{sl.Spec.HeadId}\">");

            if (sl.Track.IsWifi)
            {
                AppendAuthenticWifiBars(sb, sl.Track.StartKey, sl.Track.EndKey, sl.IsBreak, isEach, skin is not null, sl.Hand, defsUsage);
                sb.AppendLine("          </g>");
                continue;
            }

            var slideSpriteKey = sl.IsBreak ? "slide_break" : (isEach ? "slide_each" : "slide");
            var slideSpriteRef = UseSkinSprite(skin, globalUsedSprites, slideSpriteKey);

            if (slideSpriteRef is not null)
            {
                var hasLrHand = sl.Hand is "L" or "R";
                string? glowFilterId = null;
                if (hasLrHand)
                {
                    var palette = GetHandPalette(sl.Hand);
                    if (sl.Hand == "L")
                    {
                        defsUsage.NeedSlideGlowL = true;
                        glowFilterId = "skin-slide-glow-l";
                    }
                    else
                    {
                        defsUsage.NeedSlideGlowR = true;
                        glowFilterId = "skin-slide-glow-r";
                    }

                    // Subtle L/R hand-color outer halo under official chevrons (no noisy dashed guide overlay)
                    foreach (var d in sl.Track.SvgPaths)
                    {
                        if (string.IsNullOrWhiteSpace(d)) continue;
                        var escapedD = Escape(d);
                        sb.AppendLine($"            <path class=\"slide-hand-halo\" data-slide-hand-halo=\"{sl.Hand}\" d=\"{escapedD}\" fill=\"none\" stroke=\"{palette.Primary}\" stroke-width=\"20\" stroke-linecap=\"round\" stroke-linejoin=\"round\" opacity=\"0.18\"/>");
                    }
                }

                // True maimai DX / Majdata chevrons with optional L/R hand outer glow
                const double arrowH = 36.0;
                const double arrowW = arrowH * (70.0 / 94.0);
                if (glowFilterId is not null)
                {
                    sb.AppendLine($"            <g class=\"slide-skin-chevrons\" data-slide-glow=\"{sl.Hand}\" filter=\"url(#{glowFilterId})\">");
                }

                foreach (var arrow in sl.Track.Arrows)
                {
                    var rot = arrow.AngleDeg + 180.0;
                    sb.AppendLine($"            <use href=\"{slideSpriteRef}\" x=\"{Fmt(-arrowW / 2.0)}\" y=\"{Fmt(-arrowH / 2.0)}\" width=\"{Fmt(arrowW)}\" height=\"{Fmt(arrowH)}\" transform=\"translate({Fmt(arrow.X)},{Fmt(arrow.Y)}) rotate({Fmt(rot)})\"/>");
                }

                if (glowFilterId is not null)
                {
                    sb.AppendLine("            </g>");
                }
            }
            else
            {
                var palette = GetHandPalette(sl.Hand);
                var trackColor = sl.IsBreak ? "#FF5A36" : (isEach ? "#FACC15" : palette.Primary);
                foreach (var d in sl.Track.SvgPaths)
                {
                    if (string.IsNullOrWhiteSpace(d)) continue;
                    var escapedD = Escape(d);
                    sb.AppendLine($"            <path d=\"{escapedD}\" fill=\"none\" stroke=\"#04060B\" stroke-width=\"20\" stroke-linecap=\"round\" stroke-linejoin=\"round\" opacity=\"0.82\"/>");
                    sb.AppendLine($"            <path d=\"{escapedD}\" fill=\"none\" stroke=\"{trackColor}\" stroke-width=\"12\" stroke-linecap=\"round\" stroke-linejoin=\"round\" opacity=\"0.28\"/>");
                    sb.AppendLine($"            <path d=\"{escapedD}\" fill=\"none\" stroke=\"{trackColor}\" stroke-width=\"4.8\" stroke-linecap=\"round\" stroke-linejoin=\"round\" opacity=\"0.92\"/>");
                }

                var arrowFill = sl.IsBreak ? "#FFF7ED" : (isEach ? "#FEF9C3" : palette.Bright);
                foreach (var arrow in sl.Track.Arrows)
                {
                    sb.AppendLine($"            <polygon points=\"-5.2,-6.4 7.4,0 -5.2,6.4 -2.0,0\" fill=\"{arrowFill}\" stroke=\"#04060B\" stroke-width=\"1.4\" stroke-linejoin=\"round\" transform=\"translate({Fmt(arrow.X)},{Fmt(arrow.Y)}) rotate({Fmt(arrow.AngleDeg)})\"/>");
                }
            }

            sb.AppendLine("          </g>");
        }
    }

    private static void AppendSlideBadges(
        StringBuilder sb,
        List<ResolvedSlide> slides,
        Dictionary<int, int> slideOrderCounts,
        List<PlacedStep> placedSteps,
        List<PlacedAutoStar> placedAutoStars,
        bool hasSkin,
        List<RectBox> obstacles)
    {
        var badges = new List<SlideBadgeItem>();

        // 1. Sequential slide order badges: ONLY when >= 2 ordered slides exist AND either the slide has no visible
        //    Star/Step head at (StartKey, Order) (HideStarHead=true without an explicit head step) OR multiple ordered
        //    slides share the exact same StartKey (e.g. sølips 0:29). Otherwise the visible Star head already displays Order!
        var orderedTracks = slides.Where(s => s.Spec.Order is > 0).ToList();
        var distinctOrders = orderedTracks.Select(s => s.Spec.Order!.Value).Distinct().Count();
        if (orderedTracks.Count >= 2 && distinctOrders >= 2)
        {
            var orderedCountByStartKey = new Dictionary<int, int>();
            foreach (var sl in orderedTracks)
            {
                if (sl.Track.StartKey is >= 1 and <= 8)
                {
                    orderedCountByStartKey[sl.Track.StartKey] =
                        orderedCountByStartKey.GetValueOrDefault(sl.Track.StartKey) + 1;
                }
            }

            var visibleHeadKeyOrders = new HashSet<(int Key, int Order)>();
            foreach (var s in placedSteps)
            {
                if (s.ButtonKey.HasValue && s.Order.HasValue)
                {
                    visibleHeadKeyOrders.Add((s.ButtonKey.Value, s.Order.Value));
                }
            }
            foreach (var star in placedAutoStars)
            {
                if (star.Order.HasValue)
                {
                    visibleHeadKeyOrders.Add((star.StartKey, star.Order.Value));
                }
            }

            foreach (var sl in orderedTracks)
            {
                var ord = sl.Spec.Order!.Value;
                var sharesStartKey = orderedCountByStartKey.GetValueOrDefault(sl.Track.StartKey) >= 2;
                var hasVisibleHead = visibleHeadKeyOrders.Contains((sl.Track.StartKey, ord));

                if (!sharesStartKey && (!sl.Spec.HideStarHead || hasVisibleHead))
                {
                    continue;
                }

                var arrows = sl.Track.Arrows;
                Ma2Point anchor;
                if (arrows.Count >= 3)
                {
                    var idx = Math.Clamp((int)Math.Round(arrows.Count * 0.54), 1, arrows.Count - 2);
                    anchor = new Ma2Point(arrows[idx].X, arrows[idx].Y);
                }
                else if (arrows.Count > 0)
                {
                    anchor = new Ma2Point(arrows[0].X, arrows[0].Y);
                }
                else
                {
                    anchor = sl.Track.LabelAnchor;
                }

                var isEach = IsEachSlide(sl, slideOrderCounts);
                var border = sl.IsBreak
                    ? "#FF6B35"
                    : (isEach ? "#FACC15" : (sl.Hand == "R" ? "#FB923C" : "#38BDF8"));
                var fg = sl.IsBreak
                    ? "#FED7AA"
                    : (isEach ? "#FEF08A" : (sl.Hand == "R" ? "#FFEDD5" : "#E0F2FE"));
                badges.Add(new SlideBadgeItem(
                    anchor,
                    IsHandBadge: false,
                    Text: ord.ToString(CultureInfo.InvariantCulture),
                    Hand: sl.Hand,
                    PosKind: "order",
                    StartKey: sl.Track.StartKey,
                    EndKey: sl.Track.EndKey,
                    FillColor: "#060A14",
                    BorderColor: border,
                    TextColor: fg));
            }
        }

        // 2. Skin-mode single compact L/R hand badge at the end anchor (no duplicate start badge)
        if (hasSkin)
        {
            foreach (var sl in slides)
            {
                if (sl.Hand is not ("L" or "R"))
                {
                    continue;
                }

                var (fill, border) = sl.Hand == "L"
                    ? ("#0284C7", "#7DD3FC")
                    : ("#EA580C", "#FDBA74");

                Ma2Point endAnchor;
                if (sl.Track.IsWifi)
                {
                    var pStart = Ma2SlideGeometry.GetButtonPoint(sl.Track.StartKey, CenterX, CenterY, RingRadius);
                    var pEnd = Ma2SlideGeometry.GetButtonPoint(sl.Track.EndKey, CenterX, CenterY, RingRadius);
                    endAnchor = new Ma2Point(
                        pStart.X + (pEnd.X - pStart.X) * 0.82,
                        pStart.Y + (pEnd.Y - pStart.Y) * 0.82);
                }
                else if (sl.Track.Arrows.Count > 0)
                {
                    var last = sl.Track.Arrows[^1];
                    endAnchor = new Ma2Point(last.X, last.Y);
                }
                else
                {
                    endAnchor = Ma2SlideGeometry.GetButtonPoint(sl.Track.EndKey, CenterX, CenterY, RingRadius * 0.84);
                }

                badges.Add(new SlideBadgeItem(
                    endAnchor,
                    IsHandBadge: true,
                    Text: sl.Hand,
                    Hand: sl.Hand,
                    PosKind: "end",
                    StartKey: sl.Track.StartKey,
                    EndKey: sl.Track.EndKey,
                    FillColor: fill,
                    BorderColor: border,
                    TextColor: "#FFFFFF"));
            }
        }

        if (badges.Count == 0)
        {
            return;
        }

        // Light repulsion so adjacent slide badges (order + end L/R) never collide with each other or note bodies
        var points = badges.Select(b => b.Pos).ToArray();
        for (var i = 0; i < points.Length; i++)
        {
            var pt = points[i];
            for (var iter = 0; iter < 6; iter++)
            {
                var moved = false;
                foreach (var obs in obstacles)
                {
                    var minClear = Math.Min(obs.W, obs.H) * 0.42 + 16.0;
                    var dx = pt.X - obs.Cx;
                    var dy = pt.Y - obs.Cy;
                    var dist = double.Hypot(dx, dy);
                    if (dist < minClear)
                    {
                        var ux = dist > 0.5 ? dx / dist : (CenterX - obs.Cx) / Math.Max(1.0, double.Hypot(CenterX - obs.Cx, CenterY - obs.Cy));
                        var uy = dist > 0.5 ? dy / dist : (CenterY - obs.Cy) / Math.Max(1.0, double.Hypot(CenterX - obs.Cx, CenterY - obs.Cy));
                        var push = (minClear - dist) * 0.72;
                        pt = new Ma2Point(pt.X + ux * push, pt.Y + uy * push);
                        var rFromCenter = double.Hypot(pt.X - CenterX, pt.Y - CenterY);
                        if (rFromCenter > 158.0)
                        {
                            pt = new Ma2Point(
                                CenterX + (pt.X - CenterX) * (158.0 / rFromCenter),
                                CenterY + (pt.Y - CenterY) * (158.0 / rFromCenter));
                        }
                        moved = true;
                    }
                }
                if (!moved) break;
            }
            points[i] = pt;
        }

        var spread = Ma2SlideGeometry.ResolveLabelCollisions(points, 23.0, CenterX, CenterY, 158.0);
        for (var i = 0; i < badges.Count; i++)
        {
            var pt = i < spread.Count ? spread[i] : badges[i].Pos;
            var b = badges[i];
            var obsSpan = b.IsHandBadge ? 22.0 : 24.0;
            obstacles.Add(RectBox.FromCenter(pt.X, pt.Y, obsSpan, obsSpan));

            if (b.IsHandBadge)
            {
                sb.AppendLine($"          <g class=\"slide-hand-badge\" data-slide-hand-badge=\"{b.Hand}\" data-slide-badge-pos=\"{b.PosKind}\" data-slide-start=\"{b.StartKey}\" data-slide-end=\"{b.EndKey}\">");
                sb.AppendLine($"            <circle cx=\"{Fmt(pt.X)}\" cy=\"{Fmt(pt.Y)}\" r=\"10.8\" fill=\"#04060B\" fill-opacity=\"0.90\"/>");
                sb.AppendLine($"            <circle cx=\"{Fmt(pt.X)}\" cy=\"{Fmt(pt.Y)}\" r=\"9.2\" fill=\"{b.FillColor}\" stroke=\"{b.BorderColor}\" stroke-width=\"1.5\"/>");
                sb.AppendLine($"            <text x=\"{Fmt(pt.X)}\" y=\"{Fmt(pt.Y + 0.4)}\" text-anchor=\"middle\" dominant-baseline=\"central\" fill=\"{b.TextColor}\" font-size=\"12.5\" font-weight=\"900\">{Escape(b.Text)}</text>");
                sb.AppendLine("          </g>");
            }
            else
            {
                sb.AppendLine($"          <g class=\"slide-order-badge\" data-slide-order-badge=\"{Escape(b.Text)}\" data-slide-start=\"{b.StartKey}\" data-slide-end=\"{b.EndKey}\">");
                sb.AppendLine($"            <circle cx=\"{Fmt(pt.X)}\" cy=\"{Fmt(pt.Y)}\" r=\"10.5\" fill=\"#060A14\" fill-opacity=\"0.92\" stroke=\"{b.BorderColor}\" stroke-width=\"1.8\"/>");
                sb.AppendLine($"            <text x=\"{Fmt(pt.X)}\" y=\"{Fmt(pt.Y + 0.5)}\" text-anchor=\"middle\" dominant-baseline=\"central\" fill=\"{b.TextColor}\" font-size=\"13.5\" font-weight=\"900\" style=\"font-variant-numeric:tabular-nums\">{Escape(b.Text)}</text>");
                sb.AppendLine("          </g>");
            }
        }
    }

    private static void AppendAuthenticWifiBars(
        StringBuilder sb,
        int startKey,
        int endKey,
        bool isBreak,
        bool isEach,
        bool hasSkin,
        string hand,
        GlobalDefsUsage defsUsage)
    {
        var pStart = Ma2SlideGeometry.GetButtonPoint(startKey, CenterX, CenterY, RingRadius);
        var leftEndKey = Ma2SlideGeometry.NormalizeKey(endKey - 1);
        var rightEndKey = Ma2SlideGeometry.NormalizeKey(endKey + 1);
        var pLeft = Ma2SlideGeometry.GetButtonPoint(leftEndKey, CenterX, CenterY, RingRadius);
        var pMid = Ma2SlideGeometry.GetButtonPoint(endKey, CenterX, CenterY, RingRadius);
        var pRight = Ma2SlideGeometry.GetButtonPoint(rightEndKey, CenterX, CenterY, RingRadius);

        var (outerGlow, mainColor, coreColor) = (hasSkin, isBreak, isEach) switch
        {
            (_, true, _) => ("#FF3B1F", "#FF7B29", "#FFF3B0"),
            (true, false, true) => ("#EAB308", "#FDE047", "#FEFCE8"),
            (true, false, false) => ("#0284C7", "#22D3EE", "#E0F9FF"),
            _ => (GetHandPalette(hand).Primary, GetHandPalette(hand).Primary, GetHandPalette(hand).Bright)
        };

        var fanPath = $"M {Fmt(pStart.X)} {Fmt(pStart.Y)} L {Fmt(pLeft.X)} {Fmt(pLeft.Y)} L {Fmt(pMid.X)} {Fmt(pMid.Y)} L {Fmt(pRight.X)} {Fmt(pRight.Y)} Z";
        string? glowFilterId = null;
        if (hasSkin && hand is "L" or "R")
        {
            var handPalette = GetHandPalette(hand);
            if (hand == "L")
            {
                defsUsage.NeedSlideGlowL = true;
                glowFilterId = "skin-slide-glow-l";
            }
            else
            {
                defsUsage.NeedSlideGlowR = true;
                glowFilterId = "skin-slide-glow-r";
            }

            sb.AppendLine($"            <path class=\"slide-hand-halo\" data-slide-hand-halo=\"{hand}\" d=\"{fanPath}\" fill=\"{handPalette.Primary}\" fill-opacity=\"0.12\" stroke=\"{handPalette.Primary}\" stroke-width=\"4.5\" stroke-linejoin=\"round\" opacity=\"0.78\"/>");
        }
        else
        {
            sb.AppendLine($"            <path d=\"{fanPath}\" fill=\"{mainColor}\" fill-opacity=\"0.08\"/>");
        }

        if (glowFilterId is not null)
        {
            sb.AppendLine($"            <g class=\"slide-skin-chevrons\" data-slide-glow=\"{hand}\" filter=\"url(#{glowFilterId})\">");
        }

        const int barCount = 10;
        for (var i = 0; i < barCount; i++)
        {
            var t = 0.14 + i * (0.80 / (barCount - 1));
            var ax = pStart.X + (pLeft.X - pStart.X) * t;
            var ay = pStart.Y + (pLeft.Y - pStart.Y) * t;
            var mx = pStart.X + (pMid.X - pStart.X) * t;
            var my = pStart.Y + (pMid.Y - pStart.Y) * t;
            var bx = pStart.X + (pRight.X - pStart.X) * t;
            var by = pStart.Y + (pRight.Y - pStart.Y) * t;

            var dPath = $"M {Fmt(ax)} {Fmt(ay)} L {Fmt(mx)} {Fmt(my)} L {Fmt(bx)} {Fmt(by)}";
            sb.AppendLine($"            <path d=\"{dPath}\" fill=\"none\" stroke=\"#04060B\" stroke-width=\"11.5\" stroke-linecap=\"round\" stroke-linejoin=\"round\" opacity=\"0.85\"/>");
            sb.AppendLine($"            <path d=\"{dPath}\" fill=\"none\" stroke=\"{outerGlow}\" stroke-width=\"8.2\" stroke-linecap=\"round\" stroke-linejoin=\"round\" opacity=\"0.92\"/>");
            sb.AppendLine($"            <path d=\"{dPath}\" fill=\"none\" stroke=\"{mainColor}\" stroke-width=\"5.6\" stroke-linecap=\"round\" stroke-linejoin=\"round\"/>");
            sb.AppendLine($"            <path d=\"{dPath}\" fill=\"none\" stroke=\"{coreColor}\" stroke-width=\"2.4\" stroke-linecap=\"round\" stroke-linejoin=\"round\" opacity=\"0.92\"/>");
        }

        if (glowFilterId is not null)
        {
            sb.AppendLine("            </g>");
        }
    }

    /// <summary>
    ///     True arcade Each rule: a slide is yellow Each ONLY when explicitly marked IsEach,
    ///     created from simultaneous '*'/'/' notation (e.g. 5v3*v6), or sharing the same positive Order with another slide.
    ///     Sequential single slides that merely share the same StartKey (e.g. sølips 5-3, 5-7, 5-2, 5-8, 5-1) MUST stay cyan!
    /// </summary>
    private static bool IsEachSlide(ResolvedSlide sl, Dictionary<int, int> slideOrderCounts) =>
        sl.Spec.IsEach ||
        sl.IsSimultaneous ||
        (sl.Spec.Order is > 0 && slideOrderCounts.GetValueOrDefault(sl.Spec.Order.Value) >= 2);

    private static bool IsDoubleStarForSlide(
        ResolvedSlide sl,
        HashSet<(int StartKey, int Order)> doubleStarOrderKeys,
        HashSet<int> multiNotationStartKeys) =>
        multiNotationStartKeys.Contains(sl.Track.StartKey) ||
        (sl.Spec.Order is > 0 && doubleStarOrderKeys.Contains((sl.Track.StartKey, sl.Spec.Order.Value)));

    private static bool IsDoubleStarForStep(
        PlacedStep ps,
        HashSet<(int StartKey, int Order)> doubleStarOrderKeys,
        HashSet<int> multiNotationStartKeys)
    {
        if (!ps.ButtonKey.HasValue)
        {
            return false;
        }

        var key = ps.ButtonKey.Value;
        if (multiNotationStartKeys.Contains(key))
        {
            return true;
        }

        return ps.Order is > 0 && doubleStarOrderKeys.Contains((key, ps.Order.Value));
    }

    private static void AppendStarHead(
        StringBuilder sb,
        Ma2Point pos,
        string hand,
        bool isBreak,
        bool isEx,
        int? order,
        bool isEach,
        bool isDoubleStar,
        double noteScale,
        NoteSkinSet? skin,
        Dictionary<string, SkinSprite> globalUsedSprites)
    {
        var starKey = (isBreak, isEach, isDoubleStar) switch
        {
            (true, _, true) => "star_break_double",
            (true, _, false) => "star_break",
            (false, true, true) => "star_each_double",
            (false, true, false) => "star_each",
            (false, false, true) => "star_double",
            _ => "star"
        };

        var starRef = UseSkinSprite(skin, globalUsedSprites, starKey)
                      ?? UseSkinSprite(skin, globalUsedSprites, isBreak ? "star_break" : "star");

        if (starRef is not null)
        {
            var size = 80.0 * noteScale;
            var half = size / 2.0;

            if (isEx)
            {
                var exRef = UseSkinSprite(skin, globalUsedSprites, "star_ex");
                if (exRef is not null)
                {
                    sb.AppendLine($"            <use href=\"{exRef}\" x=\"{Fmt(pos.X - half)}\" y=\"{Fmt(pos.Y - half)}\" width=\"{Fmt(size)}\" height=\"{Fmt(size)}\"/>");
                }
            }

            sb.AppendLine($"            <use href=\"{starRef}\" x=\"{Fmt(pos.X - half)}\" y=\"{Fmt(pos.Y - half)}\" width=\"{Fmt(size)}\" height=\"{Fmt(size)}\"/>");
            AppendHollowNoteAnnotations(sb, pos, hand, order, noteScale, noteVisualRadius: size * 0.33);
            return;
        }

        var palette = GetHandPalette(hand);
        var glowR = 27.0 * noteScale;
        var exR = 23.5 * noteScale;
        var outerR = 22.0 * noteScale;
        var innerR = 9.8 * noteScale;

        if (isBreak)
        {
            sb.AppendLine($"            <circle cx=\"{Fmt(pos.X)}\" cy=\"{Fmt(pos.Y)}\" r=\"{Fmt(glowR)}\" fill=\"url(#guide-break)\"/>");
        }
        if (isEx)
        {
            sb.AppendLine($"            <circle cx=\"{Fmt(pos.X)}\" cy=\"{Fmt(pos.Y)}\" r=\"{Fmt(exR)}\" fill=\"none\" stroke=\"#FFFFFF\" stroke-width=\"2.6\" opacity=\"0.88\"/>");
        }

        var starPoints = BuildStarPolygonPoints(pos.X, pos.Y, outerR, innerR, -90);
        var strokeColor = isBreak ? "#FF6B35" : (isEach ? "#FACC15" : palette.Primary);
        var innerStroke = isBreak ? "#FDE047" : palette.Bright;

        sb.AppendLine($"            <polygon points=\"{starPoints}\" fill=\"#04060B\" stroke=\"#04060B\" stroke-width=\"5.6\" stroke-linejoin=\"round\"/>");
        sb.AppendLine($"            <polygon points=\"{starPoints}\" fill=\"#04060B\" stroke=\"{strokeColor}\" stroke-width=\"3.4\" stroke-linejoin=\"round\"/>");

        if (isBreak)
        {
            var innerStar = BuildStarPolygonPoints(pos.X, pos.Y, outerR * 0.72, innerR * 0.71, -90);
            sb.AppendLine($"            <polygon points=\"{innerStar}\" fill=\"none\" stroke=\"{innerStroke}\" stroke-width=\"1.5\" stroke-linejoin=\"round\"/>");
        }

        AppendHollowNoteAnnotations(sb, pos, hand, order, noteScale, noteVisualRadius: outerR);
    }

    private static void AppendStepNote(
        StringBuilder sb,
        PlacedStep ps,
        bool isDoubleStar,
        double? innerSameKeyGap,
        NoteSkinSet? skin,
        Dictionary<string, SkinSprite> globalUsedSprites)
    {
        var palette = GetHandPalette(ps.Hand);
        var x = ps.Pos.X;
        var y = ps.Pos.Y;
        var scale = ps.NoteScale;

        var keyAttr = ps.ButtonKey.HasValue ? ps.ButtonKey.Value.ToString(CultureInfo.InvariantCulture) : (ps.TouchSensor ?? "");
        var orderAttr = ps.Order.HasValue ? ps.Order.Value.ToString(CultureInfo.InvariantCulture) : "";
        sb.AppendLine($"          <g data-step-key=\"{Escape(keyAttr)}\" data-step-order=\"{orderAttr}\" data-step-radius=\"{Fmt(ps.RadialRadius)}\" data-step-kind=\"{Escape(ps.Kind)}\">");

        if (ps.Highlight)
        {
            var hiR = 28.5 * scale;
            sb.AppendLine($"            <circle cx=\"{Fmt(x)}\" cy=\"{Fmt(y)}\" r=\"{Fmt(hiR)}\" fill=\"none\" stroke=\"#FACC15\" stroke-width=\"2.4\" stroke-dasharray=\"5 3.5\" opacity=\"0.92\"/>");
        }

        if (ps.Kind is "star" or "break_star")
        {
            AppendStarHead(
                sb, ps.Pos, ps.Hand, ps.IsBreak || ps.Kind == "break_star", ps.IsEx, ps.Order,
                isEach: ps.IsEach, isDoubleStar: isDoubleStar, noteScale: scale,
                skin: skin, globalUsedSprites: globalUsedSprites);
            sb.AppendLine("          </g>");
            return;
        }

        if (skin is not null)
        {
            if (ps.Kind is "touch" or "touch_hold")
            {
                var touchKey = ps.Kind == "touch_hold"
                    ? "touch_hold"
                    : (ps.IsEach ? "touch_each" : "touch");
                var touchRef = UseSkinSprite(skin, globalUsedSprites, touchKey);
                if (touchRef is not null)
                {
                    var size = 64.0 * scale;
                    var half = size / 2.0;
                    sb.AppendLine($"            <use href=\"{touchRef}\" x=\"{Fmt(x - half)}\" y=\"{Fmt(y - half)}\" width=\"{Fmt(size)}\" height=\"{Fmt(size)}\"/>");
                    AppendHollowNoteAnnotations(sb, ps.Pos, ps.Hand, ps.Order, scale, noteVisualRadius: size * 0.36);
                    sb.AppendLine("          </g>");
                    return;
                }
            }
            else if (ps.Kind == "hold")
            {
                var holdKey = ps.IsBreak ? "hold_break" : (ps.IsEach ? "hold_each" : "hold");
                var holdRef = UseSkinSprite(skin, globalUsedSprites, holdKey);
                if (holdRef is not null)
                {
                    var w = 46.0 * scale;
                    var h = w * (200.0 / 122.0);
                    var maxInwardTail = Math.Max(34.0, ps.RadialRadius - 8.0);
                    if (innerSameKeyGap.HasValue && innerSameKeyGap.Value < HoldOuterTightRadialThreshold)
                    {
                        maxInwardTail = Math.Min(maxInwardTail, Math.Max(40.0, innerSameKeyGap.Value - 1.0));
                    }
                    if (h * 0.76 > maxInwardTail)
                    {
                        h = maxInwardTail / 0.76;
                        w = h * (122.0 / 200.0);
                    }

                    var angle = ps.ButtonKey.HasValue
                        ? Ma2SlideGeometry.GetButtonAngleDeg(ps.ButtonKey.Value) + 90.0
                        : 0.0;
                    var yTop = -h * 0.24;

                    if (ps.IsEx)
                    {
                        var holdExRef = UseSkinSprite(skin, globalUsedSprites, "hold_ex");
                        if (holdExRef is not null)
                        {
                            sb.AppendLine($"            <use href=\"{holdExRef}\" x=\"{Fmt(-w / 2.0)}\" y=\"{Fmt(yTop)}\" width=\"{Fmt(w)}\" height=\"{Fmt(h)}\" transform=\"translate({Fmt(x)},{Fmt(y)}) rotate({Fmt(angle)})\"/>");
                        }
                    }

                    sb.AppendLine($"            <use href=\"{holdRef}\" x=\"{Fmt(-w / 2.0)}\" y=\"{Fmt(yTop)}\" width=\"{Fmt(w)}\" height=\"{Fmt(h)}\" transform=\"translate({Fmt(x)},{Fmt(y)}) rotate({Fmt(angle)})\"/>");
                    AppendHollowNoteAnnotations(sb, ps.Pos, ps.Hand, ps.Order, scale, noteVisualRadius: w * 0.48);
                    sb.AppendLine("          </g>");
                    return;
                }
            }
            else
            {
                var tapKey = ps.IsBreak ? "break" : (ps.IsEach ? "tap_each" : "tap");
                var tapRef = UseSkinSprite(skin, globalUsedSprites, tapKey);
                if (tapRef is not null)
                {
                    // Full-scale hollow Tap / Each / Break / EX scaled with radial perspective
                    var size = 70.0 * scale;
                    var half = size / 2.0;

                    if (ps.IsEx)
                    {
                        var exKey = ps.IsBreak ? "break_ex" : "tap_ex";
                        var exRef = UseSkinSprite(skin, globalUsedSprites, exKey);
                        if (exRef is not null)
                        {
                            sb.AppendLine($"            <use href=\"{exRef}\" x=\"{Fmt(x - half)}\" y=\"{Fmt(y - half)}\" width=\"{Fmt(size)}\" height=\"{Fmt(size)}\"/>");
                        }
                    }

                    sb.AppendLine($"            <use href=\"{tapRef}\" x=\"{Fmt(x - half)}\" y=\"{Fmt(y - half)}\" width=\"{Fmt(size)}\" height=\"{Fmt(size)}\"/>");
                    AppendHollowNoteAnnotations(sb, ps.Pos, ps.Hand, ps.Order, scale, noteVisualRadius: size * 0.33);
                    sb.AppendLine("          </g>");
                    return;
                }
            }
        }

        // Vector fallback when external skin is unavailable
        if (ps.IsBreak)
        {
            var glowR = 27.0 * scale;
            sb.AppendLine($"            <circle cx=\"{Fmt(x)}\" cy=\"{Fmt(y)}\" r=\"{Fmt(glowR)}\" fill=\"url(#guide-break)\"/>");
        }

        if (ps.IsEx)
        {
            var exR = 24.0 * scale;
            sb.AppendLine($"            <circle cx=\"{Fmt(x)}\" cy=\"{Fmt(y)}\" r=\"{Fmt(exR)}\" fill=\"none\" stroke=\"#FFFFFF\" stroke-width=\"2.6\" opacity=\"0.88\"/>");
        }

        if (ps.Kind is "touch" or "touch_hold")
        {
            var touchR = 21.0 * scale;
            var diamond = BuildRegularPolygonPoints(x, y, touchR, 4, -90);
            sb.AppendLine($"            <polygon points=\"{diamond}\" fill=\"#04060B\" stroke=\"#04060B\" stroke-width=\"5\" stroke-linejoin=\"round\"/>");
            sb.AppendLine($"            <polygon points=\"{diamond}\" fill=\"#04060B\" stroke=\"{palette.Primary}\" stroke-width=\"3.5\" stroke-linejoin=\"round\"/>");
            if (ps.Kind == "touch_hold")
            {
                var innerD = BuildRegularPolygonPoints(x, y, touchR * 0.66, 4, -90);
                sb.AppendLine($"            <polygon points=\"{innerD}\" fill=\"none\" stroke=\"{palette.Bright}\" stroke-width=\"1.6\" stroke-linejoin=\"round\"/>");
            }
            AppendHollowNoteAnnotations(sb, ps.Pos, ps.Hand, ps.Order, scale, noteVisualRadius: touchR);
        }
        else if (ps.Kind == "hold")
        {
            var hexR = 21.0 * scale;
            var hex = BuildRegularPolygonPoints(x, y, hexR, 6, -30);
            sb.AppendLine($"            <polygon points=\"{hex}\" fill=\"#04060B\" stroke=\"#04060B\" stroke-width=\"5\" stroke-linejoin=\"round\"/>");
            sb.AppendLine($"            <polygon points=\"{hex}\" fill=\"#04060B\" stroke=\"{(ps.IsBreak ? "#FF5A36" : palette.Primary)}\" stroke-width=\"3.8\" stroke-linejoin=\"round\"/>");
            var innerHex = BuildRegularPolygonPoints(x, y, hexR * 0.69, 6, -30);
            sb.AppendLine($"            <polygon points=\"{innerHex}\" fill=\"none\" stroke=\"{(ps.IsBreak ? "#FDE047" : palette.Bright)}\" stroke-width=\"1.5\" opacity=\"0.75\"/>");
            AppendHollowNoteAnnotations(sb, ps.Pos, ps.Hand, ps.Order, scale, noteVisualRadius: hexR);
        }
        else
        {
            var noteR = 20.0 * scale;
            var breakOuterR = 21.5 * scale;
            var haloR = ps.IsBreak ? breakOuterR + 2.0 : noteR + 2.2;
            sb.AppendLine($"            <circle cx=\"{Fmt(x)}\" cy=\"{Fmt(y)}\" r=\"{Fmt(haloR)}\" fill=\"#04060B\"/>");
            if (ps.IsBreak)
            {
                sb.AppendLine($"            <circle cx=\"{Fmt(x)}\" cy=\"{Fmt(y)}\" r=\"{Fmt(breakOuterR)}\" fill=\"#04060B\" stroke=\"#FF5A36\" stroke-width=\"4.2\"/>");
                sb.AppendLine($"            <circle cx=\"{Fmt(x)}\" cy=\"{Fmt(y)}\" r=\"{Fmt(breakOuterR - 4.8)}\" fill=\"none\" stroke=\"#FDE047\" stroke-width=\"2.0\"/>");
            }
            else
            {
                sb.AppendLine($"            <circle cx=\"{Fmt(x)}\" cy=\"{Fmt(y)}\" r=\"{Fmt(noteR)}\" fill=\"#04060B\" stroke=\"{(ps.IsEach ? "#FACC15" : palette.Primary)}\" stroke-width=\"4.0\"/>");
            }
            AppendHollowNoteAnnotations(sb, ps.Pos, ps.Hand, ps.Order, scale, noteVisualRadius: ps.IsBreak ? breakOuterR : noteR);
        }

        sb.AppendLine("          </g>");
    }

    /// <summary>
    ///     Keeps the official note's hollow center 100% open &amp; transparent (zero opaque blob!):
    ///     - Draws only a clean dark-stroked numeral floating inside the open hollow center;
    ///     - Tucks a tiny sleek L (cyan) / R (orange) micro-badge cleanly on the inward-tangential shoulder
    ///       so it never blocks the hollow ring OR collides with radially trailing notes along the same ray.
    /// </summary>
    private static void AppendHollowNoteAnnotations(
        StringBuilder sb,
        Ma2Point pos,
        string hand,
        int? order,
        double noteScale,
        double noteVisualRadius)
    {
        var hasHand = hand is "L" or "R";
        if (!order.HasValue && !hasHand)
        {
            return;
        }

        if (order.HasValue)
        {
            var textFill = hand switch
            {
                "L" => "#E0F2FE",
                "R" => "#FFEDD5",
                _ => "#FFFFFF"
            };
            var fontSize = Math.Clamp(21.0 * noteScale, 16.5, 21.5);
            sb.AppendLine($"            <text x=\"{Fmt(pos.X)}\" y=\"{Fmt(pos.Y + 0.8)}\" text-anchor=\"middle\" dominant-baseline=\"central\" fill=\"{textFill}\" stroke=\"#04060B\" stroke-width=\"4.8\" stroke-linejoin=\"round\" paint-order=\"stroke\" font-size=\"{Fmt(fontSize)}\" font-weight=\"900\" style=\"font-variant-numeric:tabular-nums\">{order.Value}</text>");
        }

        if (hasHand)
        {
            var (tagFill, tagBorder) = hand == "L"
                ? ("#0284C7", "#7DD3FC")
                : ("#EA580C", "#FDBA74");

            var vx = CenterX - pos.X;
            var vy = CenterY - pos.Y;
            var dist = double.Hypot(vx, vy);
            double bx, by;
            if (dist > 12.0)
            {
                // Rotate inward radial vector by +42° (clockwise shoulder) so radial same-key approach chains stay completely clear!
                var ux = vx / dist;
                var uy = vy / dist;
                const double cosA = 0.743144825; // cos(42°)
                const double sinA = 0.669130606; // sin(42°)
                var sx = ux * cosA - uy * sinA;
                var sy = ux * sinA + uy * cosA;
                var offset = Math.Max(14.5, noteVisualRadius * 0.90);
                bx = pos.X + sx * offset;
                by = pos.Y + sy * offset;
            }
            else
            {
                bx = pos.X + noteVisualRadius * 0.78;
                by = pos.Y - noteVisualRadius * 0.78;
            }

            var tagR = Math.Clamp(9.6 * noteScale, 8.2, 10.0);
            var tagFont = Math.Clamp(13.2 * noteScale, 11.8, 13.8);
            sb.AppendLine($"            <circle cx=\"{Fmt(bx)}\" cy=\"{Fmt(by)}\" r=\"{Fmt(tagR + 1.4)}\" fill=\"#04060B\" opacity=\"0.94\"/>");
            sb.AppendLine($"            <circle cx=\"{Fmt(bx)}\" cy=\"{Fmt(by)}\" r=\"{Fmt(tagR)}\" fill=\"{tagFill}\" stroke=\"{tagBorder}\" stroke-width=\"1.4\"/>");
            sb.AppendLine($"            <text x=\"{Fmt(bx)}\" y=\"{Fmt(by + 0.4)}\" text-anchor=\"middle\" dominant-baseline=\"central\" fill=\"#FFFFFF\" font-size=\"{Fmt(tagFont)}\" font-weight=\"900\">{hand}</text>");
        }
    }

    private static void AppendCalloutPills(
        StringBuilder sb,
        List<PlacedStep> placedSteps,
        List<ResolvedSlide> resolvedSlides,
        List<RectBox> obstacles)
    {
        var items = new List<PillItem>();

        foreach (var ps in placedSteps)
        {
            var text = CombineShortText(ps.Label, ps.Beat);
            if (string.IsNullOrEmpty(text))
            {
                continue;
            }

            var palette = GetHandPalette(ps.Hand);
            var border = ps.Highlight ? "#FACC15" : (ps.IsBreak ? "#FF6B35" : palette.Primary);
            var textColor = ps.Highlight ? "#FEF08A" : palette.Bright;

            var vx = ps.Pos.X - CenterX;
            var vy = ps.Pos.Y - CenterY;
            var dist = double.Hypot(vx, vy);
            double ax, ay;
            if (dist > 30)
            {
                var ux = vx / dist;
                var uy = vy / dist;
                // Place pill slightly inward for outer notes, or tangentially outward for deep inner notes
                var targetR = dist > 110 ? Math.Max(42, dist - 48) : dist + 42;
                ax = CenterX + ux * targetR;
                ay = CenterY + uy * targetR;
            }
            else
            {
                ax = ps.Pos.X;
                ay = ps.Pos.Y - 40;
            }

            var (w, h) = MeasurePill(text);
            items.Add(new PillItem(text, ps.Pos, new Ma2Point(ax, ay), w, h, border, textColor, "#090D18", "step"));
        }

        // Slide callout pills: NEVER emit routine fraction boxes (8:1, 4:1, 2:1, 1:1, etc.) when Label is empty!
        // Only emit when an explicit Label is provided OR Timing explicitly marks an ultra-fast special timing
        // (16:1, 32:1, or <=100ms), deduplicated and capped at 2 slide pills per panel.
        var slidePillCandidates = new List<(bool HasExplicitLabel, string Text, ResolvedSlide Slide)>();
        foreach (var sl in resolvedSlides)
        {
            var labelText = sl.IsPrimaryTrack && !string.IsNullOrWhiteSpace(sl.Spec.Label)
                ? sl.Spec.Label.Trim()
                : null;
            var rawTiming = !string.IsNullOrWhiteSpace(sl.Spec.Timing)
                ? sl.Spec.Timing.Trim()
                : (sl.IsPrimaryTrack ? sl.Track.DurationText?.Trim() : null);
            var timingText = rawTiming?.Trim('[', ']');
            var fastTiming = IsUltraFastSlideTiming(timingText) ? timingText : null;

            string text;
            if (labelText is not null)
            {
                text = CombineShortText(labelText, fastTiming);
            }
            else if (fastTiming is not null)
            {
                text = fastTiming;
            }
            else
            {
                continue;
            }

            if (string.IsNullOrEmpty(text))
            {
                continue;
            }

            slidePillCandidates.Add((labelText is not null, text, sl));
        }

        const int MaxSlidePillsPerPanel = 2;
        var seenSlidePillTexts = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var emittedSlidePills = 0;
        foreach (var candidate in slidePillCandidates.OrderByDescending(c => c.HasExplicitLabel))
        {
            if (emittedSlidePills >= MaxSlidePillsPerPanel)
            {
                break;
            }

            if (!seenSlidePillTexts.Add(candidate.Text))
            {
                continue;
            }

            var sl = candidate.Slide;
            var palette = GetHandPalette(sl.Hand);
            var border = sl.IsBreak ? "#FF6B35" : palette.Primary;
            var textColor = sl.IsBreak ? "#FED7AA" : palette.Bright;
            var (w, h) = MeasurePill(candidate.Text);
            items.Add(new PillItem(candidate.Text, sl.Track.MidPoint, sl.Track.LabelAnchor, w, h, border, textColor, "#090D18", "slide"));
            emittedSlidePills++;
        }

        if (items.Count == 0)
        {
            return;
        }

        // Multi-candidate hard-obstacle-aware placement so pills NEVER cover any note (including radially nested chains)
        var placedPillBoxes = new List<RectBox>(items.Count);
        foreach (var pill in items)
        {
            var bestPos = ChooseBestPillPosition(pill, obstacles, placedPillBoxes);
            pill.CurrentPos = bestPos;
            placedPillBoxes.Add(RectBox.FromCenter(bestPos.X, bestPos.Y, pill.Width + 6.0, pill.Height + 6.0));
        }

        // Final polish pass to eliminate any residual pill-to-pill or obstacle touch
        ResolvePillRectCollisions(items, obstacles);

        foreach (var pill in items)
        {
            var leaderDist = double.Hypot(pill.CurrentPos.X - pill.SourcePos.X, pill.CurrentPos.Y - pill.SourcePos.Y);
            if (leaderDist > 26 && leaderDist < 145)
            {
                sb.AppendLine($"          <line x1=\"{Fmt(pill.SourcePos.X)}\" y1=\"{Fmt(pill.SourcePos.Y)}\" x2=\"{Fmt(pill.CurrentPos.X)}\" y2=\"{Fmt(pill.CurrentPos.Y)}\" stroke=\"{pill.BorderColor}\" stroke-width=\"1.3\" stroke-dasharray=\"3 3\" opacity=\"0.58\"/>");
            }

            var rx = pill.CurrentPos.X - pill.Width / 2.0;
            var ry = pill.CurrentPos.Y - pill.Height / 2.0;

            sb.AppendLine($"          <g class=\"callout-pill\" data-callout-source=\"{pill.SourceKind}\">");
            sb.AppendLine($"            <rect x=\"{Fmt(rx)}\" y=\"{Fmt(ry)}\" width=\"{Fmt(pill.Width)}\" height=\"{Fmt(pill.Height)}\" rx=\"6\" fill=\"{pill.FillColor}\" fill-opacity=\"0.88\" stroke=\"{pill.BorderColor}\" stroke-width=\"1.4\"/>");
            sb.AppendLine($"            <text x=\"{Fmt(pill.CurrentPos.X)}\" y=\"{Fmt(pill.CurrentPos.Y + 0.5)}\" text-anchor=\"middle\" dominant-baseline=\"central\" fill=\"{pill.TextColor}\" font-size=\"14\" font-weight=\"800\" style=\"font-variant-numeric:tabular-nums\">{Escape(pill.Text)}</text>");
            sb.AppendLine("          </g>");
        }
    }

    private static bool IsUltraFastSlideTiming(string? rawTiming)
    {
        if (string.IsNullOrWhiteSpace(rawTiming))
        {
            return false;
        }

        var trimmed = rawTiming.Trim().Trim('[', ']');
        if (string.IsNullOrEmpty(trimmed))
        {
            return false;
        }

        // 1. Explicit millisecond fast callout (<= 100ms, e.g. "74ms", "16:1·74ms", "85ms")
        var ms = TryParseMs(trimmed);
        if (ms is > 0 and <= 100.0)
        {
            return true;
        }

        // 2. Explicit simai #seconds fast callout (<= 0.100s)
        var secMatch = ExplicitSecondsTimingRegex.Match(trimmed);
        if (secMatch.Success &&
            double.TryParse(secMatch.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var sec) &&
            sec is > 0 and <= 0.100)
        {
            return true;
        }

        // 3. Ultra-fast fraction timing: 16:1, 24:1, 32:1, 64:1, etc. (<= 1/16 measure)
        var fracMatch = SlideFractionTimingRegex.Match(trimmed);
        if (fracMatch.Success &&
            int.TryParse(fracMatch.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var denom) &&
            int.TryParse(fracMatch.Groups[2].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var numer) &&
            denom >= 16 &&
            numer > 0 &&
            (double)numer / denom <= (1.0 / 16.0) + 1e-9)
        {
            return true;
        }

        return false;
    }

    private static Ma2Point ChooseBestPillPosition(
        PillItem pill,
        List<RectBox> obstacles,
        List<RectBox> placedPillBoxes)
    {
        var src = pill.SourcePos;
        var baseAng = Math.Atan2(CenterY - src.Y, CenterX - src.X); // points inward toward ring center

        // Try preferred initial anchor first, then 24 radial/tangential candidates across 3 distances, plus open center
        var candidates = new List<Ma2Point>(30)
        {
            ClampPillCenter(pill.CurrentPos, pill.Width, pill.Height)
        };

        var angleOffsetsDeg = new[] { 0.0, 45.0, -45.0, 90.0, -90.0, 135.0, -135.0, 180.0 };
        var distances = new[] { 46.0, 64.0, 84.0 };
        foreach (var d in distances)
        {
            foreach (var deg in angleOffsetsDeg)
            {
                var rad = baseAng + deg * Math.PI / 180.0;
                var cand = new Ma2Point(src.X + Math.Cos(rad) * d, src.Y + Math.Sin(rad) * d);
                candidates.Add(ClampPillCenter(cand, pill.Width, pill.Height));
            }
        }
        candidates.Add(ClampPillCenter(new Ma2Point(CenterX, CenterY), pill.Width, pill.Height));

        var best = candidates[0];
        var bestScore = double.PositiveInfinity;

        foreach (var cand in candidates)
        {
            var score = ScorePillCandidate(cand, pill, obstacles, placedPillBoxes);
            if (score < bestScore)
            {
                bestScore = score;
                best = cand;
            }
        }

        return best;
    }

    private static double ScorePillCandidate(
        Ma2Point cand,
        PillItem pill,
        List<RectBox> obstacles,
        List<RectBox> placedPillBoxes)
    {
        var score = 0.0;

        // 1. Hard penalty for overlapping any note, key number, or slide order badge
        foreach (var obs in obstacles)
        {
            var ox = (pill.Width + obs.W) / 2.0 + 4.0 - Math.Abs(cand.X - obs.Cx);
            var oy = (pill.Height + obs.H) / 2.0 + 4.0 - Math.Abs(cand.Y - obs.Cy);
            if (ox > 0 && oy > 0)
            {
                score += 12000.0 + ox * oy * 12.0;
            }
        }

        // 2. Strong penalty for overlapping any already-placed pill
        foreach (var other in placedPillBoxes)
        {
            var ox = (pill.Width + other.W) / 2.0 + 4.0 - Math.Abs(cand.X - other.Cx);
            var oy = (pill.Height + other.H) / 2.0 + 4.0 - Math.Abs(cand.Y - other.Cy);
            if (ox > 0 && oy > 0)
            {
                score += 9000.0 + ox * oy * 10.0;
            }
        }

        // 3. Distance from anchor (prefer close, clean leader line)
        var distFromSrc = double.Hypot(cand.X - pill.SourcePos.X, cand.Y - pill.SourcePos.Y);
        score += distFromSrc * 0.9;

        // 4. Mild penalty for drifting outside the circular dark screen bezel (r > 176)
        var distFromCenter = double.Hypot(cand.X - CenterX, cand.Y - CenterY);
        if (distFromCenter > 176.0)
        {
            score += (distFromCenter - 176.0) * 6.0;
        }

        return score;
    }

    private static void ResolvePillRectCollisions(List<PillItem> items, List<RectBox> obstacles)
    {
        const double pad = 5.0;
        for (var iter = 0; iter < 20; iter++)
        {
            for (var i = 0; i < items.Count; i++)
            {
                for (var j = i + 1; j < items.Count; j++)
                {
                    var a = items[i];
                    var b = items[j];
                    var dx = b.CurrentPos.X - a.CurrentPos.X;
                    var dy = b.CurrentPos.Y - a.CurrentPos.Y;
                    var ox = (a.Width + b.Width) / 2.0 + pad - Math.Abs(dx);
                    var oy = (a.Height + b.Height) / 2.0 + pad - Math.Abs(dy);

                    if (ox > 0 && oy > 0)
                    {
                        if (oy <= ox)
                        {
                            var dir = dy >= 0 ? 1.0 : -1.0;
                            if (Math.Abs(dy) < 0.01) dir = (i % 2 == 0) ? 1.0 : -1.0;
                            var shift = oy * 0.55;
                            a.CurrentPos = ClampPillCenter(new Ma2Point(a.CurrentPos.X, a.CurrentPos.Y - dir * shift), a.Width, a.Height);
                            b.CurrentPos = ClampPillCenter(new Ma2Point(b.CurrentPos.X, b.CurrentPos.Y + dir * shift), b.Width, b.Height);
                        }
                        else
                        {
                            var dir = dx >= 0 ? 1.0 : -1.0;
                            if (Math.Abs(dx) < 0.01) dir = (i % 2 == 0) ? 1.0 : -1.0;
                            var shift = ox * 0.55;
                            a.CurrentPos = ClampPillCenter(new Ma2Point(a.CurrentPos.X - dir * shift, a.CurrentPos.Y), a.Width, a.Height);
                            b.CurrentPos = ClampPillCenter(new Ma2Point(b.CurrentPos.X + dir * shift, b.CurrentPos.Y), b.Width, b.Height);
                        }
                    }
                }
            }

            foreach (var p in items)
            {
                foreach (var obs in obstacles)
                {
                    var dx = p.CurrentPos.X - obs.Cx;
                    var dy = p.CurrentPos.Y - obs.Cy;
                    var ox = (p.Width + obs.W) / 2.0 + 3.0 - Math.Abs(dx);
                    var oy = (p.Height + obs.H) / 2.0 + 3.0 - Math.Abs(dy);

                    if (ox > 0 && oy > 0)
                    {
                        var pushX = 0.0;
                        var pushY = 0.0;
                        if (oy <= ox)
                        {
                            var dir = Math.Abs(dy) > 0.5 ? Math.Sign(dy) : (obs.Cy > CenterY ? -1.0 : 1.0);
                            pushY = dir * oy * 0.65;
                        }
                        else
                        {
                            var dir = Math.Abs(dx) > 0.5 ? Math.Sign(dx) : (obs.Cx > CenterX ? -1.0 : 1.0);
                            pushX = dir * ox * 0.65;
                        }

                        p.CurrentPos = ClampPillCenter(
                            new Ma2Point(p.CurrentPos.X + pushX, p.CurrentPos.Y + pushY),
                            p.Width, p.Height);
                    }
                }
            }
        }
    }

    private static Ma2Point ClampPillCenter(Ma2Point pt, double width, double height)
    {
        var minX = width / 2.0 + 8.0;
        var maxX = SvgSize - width / 2.0 - 8.0;
        var minY = height / 2.0 + 8.0;
        var maxY = SvgSize - height / 2.0 - 8.0;
        return new Ma2Point(
            Math.Clamp(pt.X, minX, Math.Max(minX, maxX)),
            Math.Clamp(pt.Y, minY, Math.Max(minY, maxY)));
    }

    private static (double Width, double Height) MeasurePill(string text)
    {
        double units = 0;
        foreach (var ch in text)
        {
            if (ch is ' ' or '.' or ':' or '/' or '-' or '+' or '·' or 'i' or 'l' or '1')
            {
                units += 0.45;
            }
            else if (ch > 0x7F)
            {
                units += 1.0;
            }
            else
            {
                units += 0.62;
            }
        }

        var w = Math.Clamp(units * 14.4 + 16.0, 44.0, 176.0);
        return (w, 24.0);
    }

    private static void AppendTimeline(StringBuilder sb, MaiMaiChartGuideTimeline timeline)
    {
        var hasItems = timeline.Items is { Count: > 0 };
        var hasSegments = timeline.Segments is { Count: > 0 };
        var hasMarkers = timeline.Markers is { Count: > 0 };
        if (!hasItems && !hasSegments && !hasMarkers)
        {
            return;
        }

        var normalizedMode = (timeline.Mode ?? "auto").Trim().ToLowerInvariant();
        var renderMarkers = false;
        var entries = new List<TimelineEntry>();

        if (hasItems)
        {
            foreach (var it in timeline.Items.Take(8))
            {
                entries.Add(new TimelineEntry(
                    it.Time?.Trim() ?? "",
                    it.Label?.Trim() ?? "",
                    it.Detail?.Trim(),
                    it.Hand,
                    it.Accent,
                    it.Highlight,
                    it.Weight is > 0 ? it.Weight.Value : 1.0,
                    it.TimeMs ?? TryParseMs(it.Time)));
            }

            if (normalizedMode == "markers")
            {
                renderMarkers = true;
            }
            else if (normalizedMode == "segments")
            {
                renderMarkers = false;
            }
            else
            {
                var msCount = entries.Count(e => e.TimeMs.HasValue);
                var hasCustomWeights = timeline.Items.Any(i => i.Weight is > 0 && Math.Abs(i.Weight.Value - 1.0) > 0.01);
                renderMarkers = msCount >= 2 && !hasCustomWeights;
            }
        }
        else if (normalizedMode == "markers" || (hasMarkers && !hasSegments))
        {
            renderMarkers = true;
            foreach (var mk in timeline.Markers.Take(8))
            {
                var timeLabel = !string.IsNullOrWhiteSpace(mk.Time)
                    ? mk.Time.Trim()
                    : (mk.TimeMs.HasValue ? $"{Math.Round(mk.TimeMs.Value):0}ms" : "");
                entries.Add(new TimelineEntry(
                    timeLabel,
                    mk.Label?.Trim() ?? "",
                    mk.Sublabel?.Trim(),
                    mk.Hand,
                    mk.Accent,
                    mk.Highlight,
                    1.0,
                    mk.TimeMs ?? TryParseMs(mk.Time)));
            }
        }
        else
        {
            renderMarkers = false;
            foreach (var seg in timeline.Segments.Take(8))
            {
                entries.Add(new TimelineEntry(
                    seg.Label?.Trim() ?? "",
                    seg.Sublabel?.Trim() ?? "",
                    seg.Detail?.Trim(),
                    seg.Hand,
                    seg.Accent,
                    seg.Highlight,
                    seg.Weight > 0 ? seg.Weight : 1.0,
                    null));
            }
        }

        if (entries.Count == 0)
        {
            return;
        }

        sb.AppendLine("  <section class=\"timeline-box\">");
        var timelineTitle = string.IsNullOrWhiteSpace(timeline.Title) ? "节奏时间轴" : timeline.Title.Trim();
        sb.AppendLine("    <div class=\"timeline-head\">");
        sb.Append("      <div class=\"timeline-title\">").Append(Escape(timelineTitle)).AppendLine("</div>");
        sb.AppendLine("    </div>");

        if (renderMarkers)
        {
            sb.AppendLine($"    <div class=\"markers-grid\" style=\"grid-template-columns:repeat({entries.Count}, minmax(0, 1fr));\">");
            if (entries.Count >= 2)
            {
                sb.AppendLine("      <div class=\"markers-rail\"></div>");
            }

            foreach (var entry in entries)
            {
                var (accent, bg, border, glow) = ResolveAccentStyle(entry.Accent, entry.Hand, entry.Highlight);
                var hiClass = entry.Highlight ? " mk-hi" : "";
                sb.Append($"      <div class=\"marker-col{hiClass}\" style=\"--mk-accent:{accent};--mk-bg:{bg};--mk-border:{border};--mk-glow:{glow};\">");
                sb.AppendLine();
                sb.AppendLine("        <div class=\"marker-dot\"></div>");
                if (!string.IsNullOrEmpty(entry.Time))
                {
                    sb.Append("        <div class=\"marker-time\">").Append(Escape(entry.Time)).AppendLine("</div>");
                }
                if (!string.IsNullOrEmpty(entry.Label))
                {
                    sb.Append("        <div class=\"marker-label\">").Append(Escape(entry.Label)).AppendLine("</div>");
                }
                if (!string.IsNullOrEmpty(entry.Detail))
                {
                    sb.Append("        <div class=\"marker-detail\">").Append(Escape(entry.Detail)).AppendLine("</div>");
                }
                sb.AppendLine("      </div>");
            }

            sb.AppendLine("    </div>");
        }
        else
        {
            sb.AppendLine("    <div class=\"segments-track\">");
            for (var i = 0; i < entries.Count; i++)
            {
                var entry = entries[i];
                var (accent, bg, border, glow) = ResolveAccentStyle(entry.Accent, entry.Hand, entry.Highlight);
                var hiClass = entry.Highlight ? " seg-hi" : "";
                var flexVal = Math.Clamp(entry.Weight, 0.5, 4.0).ToString("0.##", CultureInfo.InvariantCulture);

                sb.Append($"      <div class=\"seg-item{hiClass}\" style=\"flex:{flexVal} 1 0%;--seg-accent:{accent};--seg-bg:{bg};--seg-border:{border};--seg-glow:{glow};\">");
                sb.AppendLine();
                if (!string.IsNullOrEmpty(entry.Time))
                {
                    sb.Append("        <div class=\"seg-time\">").Append(Escape(entry.Time)).AppendLine("</div>");
                }
                if (!string.IsNullOrEmpty(entry.Label))
                {
                    sb.Append("        <div class=\"seg-label\">").Append(Escape(entry.Label)).AppendLine("</div>");
                }
                if (!string.IsNullOrEmpty(entry.Detail))
                {
                    sb.Append("        <div class=\"seg-detail\">").Append(Escape(entry.Detail)).AppendLine("</div>");
                }
                sb.AppendLine("      </div>");

                if (i < entries.Count - 1)
                {
                    sb.AppendLine("      <div class=\"seg-arrow\">›</div>");
                }
            }
            sb.AppendLine("    </div>");
        }

        sb.AppendLine("  </section>");
    }

    private static void AppendTips(StringBuilder sb, List<string> tips)
    {
        sb.AppendLine("  <footer class=\"tips-box\">");
        for (var i = 0; i < tips.Count; i++)
        {
            sb.AppendLine("    <div class=\"tip-row\">");
            sb.Append("      <span class=\"tip-num\">").Append(i + 1).AppendLine("</span>");
            sb.Append("      <span>").Append(Escape(tips[i])).AppendLine("</span>");
            sb.AppendLine("    </div>");
        }
        sb.AppendLine("  </footer>");
    }

    private static List<ParsedStep> ParseSteps(List<MaiMaiChartGuideStep> rawSteps)
    {
        var result = new List<ParsedStep>(rawSteps.Count);
        for (var i = 0; i < rawSteps.Count; i++)
        {
            var s = rawSteps[i];
            if (s is null) continue;

            var rawKey = (s.Key ?? "1").Trim();
            var kind = NormalizeKind(s.Kind);
            var isBreak = s.IsBreak || kind is "break" or "break_star";
            var isEx = s.IsEx || kind == "ex";

            int? buttonKey = null;
            string? touchSensor = null;

            var btnMatch = ButtonKeyRegex.Match(rawKey);
            if (btnMatch.Success)
            {
                buttonKey = int.Parse(btnMatch.Groups[1].Value, CultureInfo.InvariantCulture);
                var suffix = btnMatch.Groups[2].Value.ToLowerInvariant();
                if (suffix.Contains('b')) isBreak = true;
                if (suffix.Contains('x')) isEx = true;
                if (suffix.Contains('h') && kind == "tap") kind = "hold";
            }
            else
            {
                var touchMatch = TouchKeyRegex.Match(rawKey);
                if (touchMatch.Success)
                {
                    touchSensor = touchMatch.Groups[1].Value.ToUpperInvariant();
                    var suffix = touchMatch.Groups[2].Value.ToLowerInvariant();
                    if (kind is "tap" or "break" or "ex")
                    {
                        kind = suffix.Contains('h') ? "touch_hold" : "touch";
                    }
                    else if (kind == "hold")
                    {
                        kind = "touch_hold";
                    }
                }
                else if (Ma2SlideGeometry.TryGetTouchPoint(rawKey, CenterX, CenterY, RingRadius, out _))
                {
                    touchSensor = rawKey.ToUpperInvariant();
                    if (kind == "tap") kind = "touch";
                }
            }

            if (buttonKey is null && touchSensor is null)
            {
                continue;
            }

            var hand = NormalizeHand(s.Hand);
            var isExplicitBoth = IsExplicitBothHand(s.Hand);
            result.Add(new ParsedStep(
                i,
                buttonKey,
                touchSensor,
                s.Order,
                hand,
                isExplicitBoth,
                kind,
                s.Label?.Trim(),
                s.Beat?.Trim(),
                s.Highlight,
                isBreak,
                isEx));
        }

        return result;
    }

    private static List<AutoStarCandidate> CollectAutoSlideStarHeads(
        List<ParsedStep> parsedSteps,
        List<ResolvedSlide> resolvedSlides,
        Dictionary<int, int> slideOrderCounts,
        HashSet<(int StartKey, int Order)> doubleStarOrderKeys,
        HashSet<int> multiNotationStartKeys)
    {
        var keysCoveredByAnyStep = new HashSet<int>();
        var stepKeyOrders = new HashSet<(int Key, int Order)>();
        var unorderedStarStepKeys = new HashSet<int>();

        foreach (var s in parsedSteps)
        {
            if (!s.ButtonKey.HasValue)
            {
                continue;
            }

            var key = s.ButtonKey.Value;
            keysCoveredByAnyStep.Add(key);
            if (s.Order.HasValue)
            {
                stepKeyOrders.Add((key, s.Order.Value));
            }
            else if (s.Kind is "star" or "break_star")
            {
                unorderedStarStepKeys.Add(key);
            }
        }

        var renderedStarHeads = new HashSet<(int StartKey, int? Order)>();
        var candidates = new List<AutoStarCandidate>();
        var idx = 0;

        // Prefer rendering double/break/each star head if multiple simultaneous slides share (StartKey, Order)
        foreach (var sl in resolvedSlides
                     .OrderByDescending(s => IsDoubleStarForSlide(s, doubleStarOrderKeys, multiNotationStartKeys))
                     .ThenByDescending(s => s.IsBreak)
                     .ThenByDescending(s => IsEachSlide(s, slideOrderCounts)))
        {
            if (sl.Spec.HideStarHead)
            {
                continue;
            }

            var startKey = sl.Track.StartKey;
            if (startKey is < 1 or > 8)
            {
                continue;
            }

            var ord = sl.Spec.Order is > 0 ? sl.Spec.Order : null;
            if (ord.HasValue)
            {
                if (stepKeyOrders.Contains((startKey, ord.Value)) || unorderedStarStepKeys.Contains(startKey))
                {
                    continue;
                }
            }
            else if (keysCoveredByAnyStep.Contains(startKey))
            {
                continue;
            }

            if (!renderedStarHeads.Add((startKey, ord)))
            {
                continue;
            }

            candidates.Add(new AutoStarCandidate(
                SortIndex: idx++,
                StartKey: startKey,
                Order: ord,
                Hand: NormalizeHand(sl.Spec.HeadHand),
                IsBreak: sl.IsBreak,
                IsEx: sl.IsEx,
                IsEach: IsEachSlide(sl, slideOrderCounts),
                IsDoubleStar: IsDoubleStarForSlide(sl, doubleStarOrderKeys, multiNotationStartKeys)));
        }

        return candidates;
    }

    private static (Dictionary<int, double> OrderRadiusMap, double DensityScale) ComputeUnifiedRadialLayout(
        List<ParsedStep> parsedSteps,
        List<AutoStarCandidate> autoStarCandidates)
    {
        var orderedKeyPoints = new List<(int ButtonKey, int Order)>(parsedSteps.Count + autoStarCandidates.Count);
        foreach (var s in parsedSteps)
        {
            if (s.ButtonKey.HasValue && s.Order.HasValue)
            {
                orderedKeyPoints.Add((s.ButtonKey.Value, s.Order.Value));
            }
        }
        foreach (var star in autoStarCandidates)
        {
            if (star.Order.HasValue)
            {
                orderedKeyPoints.Add((star.StartKey, star.Order.Value));
            }
        }

        var distinctOrders = orderedKeyPoints
            .Select(x => x.Order)
            .Distinct()
            .OrderBy(o => o)
            .ToList();

        var orderRadiusMap = ComputeOrderRadii(distinctOrders, orderedKeyPoints);

        // Compute tightest radial distance between any two notes (Tap/Hold/Star) sharing the same button key
        var minSameKeyRadialGap = double.PositiveInfinity;
        foreach (var byKey in orderedKeyPoints.GroupBy(x => x.ButtonKey))
        {
            var radii = byKey
                .Select(x => orderRadiusMap.GetValueOrDefault(x.Order, RingRadius))
                .Distinct()
                .OrderByDescending(r => r)
                .ToList();
            for (var i = 0; i < radii.Count - 1; i++)
            {
                var gap = radii[i] - radii[i + 1];
                if (gap > 0.5 && gap < minSameKeyRadialGap)
                {
                    minSameKeyRadialGap = gap;
                }
            }
        }

        // Extra gentle density squeeze ONLY when consecutive same-key hits are tightly spaced (< 42px)
        var densityScale = minSameKeyRadialGap < 42.0
            ? Math.Clamp((minSameKeyRadialGap - 2.0) / 40.0, 0.80, 1.0)
            : 1.0;

        return (orderRadiusMap, densityScale);
    }

    private static List<PlacedAutoStar> PlaceAutoSlideStars(
        List<AutoStarCandidate> candidates,
        Dictionary<int, double> orderRadiusMap,
        double densityScale)
    {
        var result = new List<PlacedAutoStar>(candidates.Count);
        foreach (var c in candidates)
        {
            var radius = c.Order.HasValue
                ? orderRadiusMap.GetValueOrDefault(c.Order.Value, RingRadius)
                : RingRadius;
            var perspective = 0.80 + 0.20 * (radius / RingRadius);
            var scale = perspective * densityScale;
            var pos = Ma2SlideGeometry.GetButtonPoint(c.StartKey, CenterX, CenterY, radius);

            result.Add(new PlacedAutoStar(
                c.SortIndex,
                c.StartKey,
                pos,
                radius,
                scale,
                c.Order,
                c.Hand,
                c.IsBreak,
                c.IsEx,
                c.IsEach,
                c.IsDoubleStar));
        }

        return result;
    }

    /// <summary>
    ///     Applies clean alternating tangential stagger to tight consecutive same-key jacks (radial gap &lt; 34px)
    ///     and outer-Hold-before-inner-note pairs (radial gap &lt; 72px, since skin-mode Hold tails extend inward)
    ///     while preserving strictly monotonic <see cref="PlacedStep.RadialRadius" /> so no note numeral is occluded
    ///     behind an earlier outer note or Hold tail.
    /// </summary>
    private static void ApplyTightSameKeyStagger(List<PlacedStep> placedSteps, List<PlacedAutoStar> placedAutoStars)
    {
        // Identify multi-hit same-(Key, Order) step groups that already have tangential offsets
        var multiHitStepKeys = placedSteps
            .Where(s => s.ButtonKey.HasValue)
            .GroupBy(s => (s.ButtonKey!.Value, s.Order))
            .Where(g => g.Count() > 1)
            .Select(g => g.Key)
            .ToHashSet();

        var refsByKey = new Dictionary<int, List<(bool IsStep, int ListIndex, double Radius, int Order, bool IsHold)>>();

        for (var i = 0; i < placedSteps.Count; i++)
        {
            var s = placedSteps[i];
            if (!s.ButtonKey.HasValue) continue;
            var key = s.ButtonKey.Value;
            if (multiHitStepKeys.Contains((key, s.Order))) continue;

            if (!refsByKey.TryGetValue(key, out var list))
            {
                list = [];
                refsByKey[key] = list;
            }
            list.Add((true, i, s.RadialRadius, s.Order ?? int.MaxValue, s.Kind == "hold"));
        }

        for (var i = 0; i < placedAutoStars.Count; i++)
        {
            var star = placedAutoStars[i];
            var key = star.StartKey;
            if (!refsByKey.TryGetValue(key, out var list))
            {
                list = [];
                refsByKey[key] = list;
            }
            list.Add((false, i, star.RadialRadius, star.Order ?? int.MaxValue, false));
        }

        foreach (var (key, items) in refsByKey)
        {
            if (items.Count < 2) continue;

            items.Sort((a, b) =>
            {
                var radCmp = b.Radius.CompareTo(a.Radius);
                return radCmp != 0 ? radCmp : a.Order.CompareTo(b.Order);
            });

            var rad = Ma2SlideGeometry.GetButtonAngleDeg(key) * Math.PI / 180.0;
            var tanX = -Math.Sin(rad);
            var tanY = Math.Cos(rad);

            var clusterStart = 0;
            while (clusterStart < items.Count)
            {
                var clusterEnd = clusterStart;
                var minGap = double.PositiveInfinity;
                var hasOuterHoldOverlap = false;
                while (clusterEnd + 1 < items.Count)
                {
                    var outerItem = items[clusterEnd];
                    var innerItem = items[clusterEnd + 1];
                    var gap = outerItem.Radius - innerItem.Radius;
                    var threshold = outerItem.IsHold ? HoldOuterTightRadialThreshold : TightSameKeyRadialThreshold;
                    if (gap >= threshold)
                    {
                        break;
                    }
                    if (outerItem.IsHold)
                    {
                        hasOuterHoldOverlap = true;
                    }
                    if (gap < minGap) minGap = gap;
                    clusterEnd++;
                }

                var clusterLen = clusterEnd - clusterStart + 1;
                if (clusterLen >= 2)
                {
                    var safeGap = double.IsInfinity(minGap) ? 16.0 : Math.Max(0.0, minGap);
                    var neededHalfTan = Math.Sqrt(Math.Max(0.0, TightSameKeyRadialThreshold * TightSameKeyRadialThreshold - safeGap * safeGap)) * 0.54;
                    if (hasOuterHoldOverlap)
                    {
                        // Hold skin tails extend inward along the button ray; enforce clean lateral clearance (~37px total)
                        // so the Hold body never occludes the inner note's numeral or ring.
                        neededHalfTan = Math.Max(neededHalfTan, 18.5);
                    }

                    for (var j = 0; j < clusterLen; j++)
                    {
                        var entry = items[clusterStart + j];
                        var side = (j % 2 == 0) ? -1.0 : 1.0;
                        var maxCap = hasOuterHoldOverlap ? 20.5 : 18.5;
                        var sectorCap = Math.Min(maxCap, Math.Max(11.5, entry.Radius * 0.26));
                        var amp = Math.Clamp(neededHalfTan, 13.5, sectorCap);
                        var dx = tanX * side * amp;
                        var dy = tanY * side * amp;

                        if (entry.IsStep)
                        {
                            var orig = placedSteps[entry.ListIndex];
                            placedSteps[entry.ListIndex] = orig with { Pos = new Ma2Point(orig.Pos.X + dx, orig.Pos.Y + dy) };
                        }
                        else
                        {
                            var orig = placedAutoStars[entry.ListIndex];
                            placedAutoStars[entry.ListIndex] = orig with { Pos = new Ma2Point(orig.Pos.X + dx, orig.Pos.Y + dy) };
                        }
                    }
                }

                clusterStart = clusterEnd + 1;
            }
        }
    }

    private static Dictionary<int, double> ComputeHoldInnerSameKeyGaps(
        List<PlacedStep> placedSteps,
        List<PlacedAutoStar> placedAutoStars)
    {
        var gaps = new Dictionary<int, double>();
        foreach (var hold in placedSteps)
        {
            if (hold.Kind != "hold" || !hold.ButtonKey.HasValue)
            {
                continue;
            }

            var key = hold.ButtonKey.Value;
            var minGap = double.PositiveInfinity;

            foreach (var other in placedSteps)
            {
                if (other.OriginalIndex == hold.OriginalIndex || other.ButtonKey != key)
                {
                    continue;
                }

                var gap = hold.RadialRadius - other.RadialRadius;
                if (gap > 0.5 && gap < minGap)
                {
                    minGap = gap;
                }
            }

            foreach (var star in placedAutoStars)
            {
                if (star.StartKey != key)
                {
                    continue;
                }

                var gap = hold.RadialRadius - star.RadialRadius;
                if (gap > 0.5 && gap < minGap)
                {
                    minGap = gap;
                }
            }

            if (!double.IsInfinity(minGap))
            {
                gaps[hold.OriginalIndex] = minGap;
            }
        }

        return gaps;
    }

    /// <summary>
    ///     Computes true arcade "外先内后" radial approach positions for ALL button note kinds (Tap, Hold, Star):
    ///     - Earliest distinct Order (idx=0) sits on the outer judgment ring (r = 1.00 R);
    ///     - Subsequent Orders approach smoothly along each button's radial ray down to ~0.36 R;
    ///     - Consecutive same-key jacks receive extra radial gap weight so notes stay crisply separated.
    /// </summary>
    private static List<PlacedStep> PlaceSteps(
        List<ParsedStep> parsedSteps,
        Dictionary<int, int> stepOrderCounts,
        Dictionary<int, double> orderRadiusMap,
        double densityScale)
    {
        var placed = new List<PlacedStep>(parsedSteps.Count);
        var positionMap = new Dictionary<int, (Ma2Point Pos, double Radius, double Scale)>();

        // Place outer-button steps grouped by (ButtonKey, Order?) so same-key different-Order uses pure radial depth,
        // and only extreme same-key + same-Order duplicates fall back to tangential offsets.
        var buttonOrderGroups = parsedSteps
            .Where(s => s.ButtonKey.HasValue)
            .GroupBy(s => (Key: s.ButtonKey!.Value, Order: s.Order));

        foreach (var group in buttonOrderGroups)
        {
            var items = group.OrderBy(x => x.OriginalIndex).ToList();
            var key = group.Key.Key;
            var radius = group.Key.Order.HasValue
                ? orderRadiusMap.GetValueOrDefault(group.Key.Order.Value, RingRadius)
                : RingRadius;

            var perspective = 0.80 + 0.20 * (radius / RingRadius);
            var scale = perspective * densityScale;

            if (items.Count == 1)
            {
                var pt = Ma2SlideGeometry.GetButtonPoint(key, CenterX, CenterY, radius);
                positionMap[items[0].OriginalIndex] = (pt, radius, scale);
            }
            else
            {
                var offsets = Ma2SlideGeometry.GetMultiHitOffsets(key, items.Count, CenterX, CenterY, radius);
                var multiScale = Math.Min(scale, items.Count >= 4 ? 0.78 : 0.88);
                for (var i = 0; i < items.Count; i++)
                {
                    var pt = i < offsets.Count
                        ? offsets[i]
                        : Ma2SlideGeometry.GetButtonPoint(key, CenterX, CenterY, radius);
                    positionMap[items[i].OriginalIndex] = (pt, radius, multiScale);
                }
            }
        }

        // Place Touch sensors at their exact screen coordinates
        var touchGroups = parsedSteps
            .Where(s => !s.ButtonKey.HasValue && !string.IsNullOrEmpty(s.TouchSensor))
            .GroupBy(s => s.TouchSensor!, StringComparer.OrdinalIgnoreCase);

        foreach (var group in touchGroups)
        {
            var items = group.OrderBy(x => x.Order ?? int.MaxValue).ThenBy(x => x.OriginalIndex).ToList();
            var basePt = Ma2SlideGeometry.GetTouchPoint(group.Key, CenterX, CenterY, RingRadius);
            var baseRadius = double.Hypot(basePt.X - CenterX, basePt.Y - CenterY);
            if (items.Count == 1)
            {
                positionMap[items[0].OriginalIndex] = (basePt, baseRadius, 1.0);
            }
            else
            {
                for (var i = 0; i < items.Count; i++)
                {
                    var shift = (i - (items.Count - 1) / 2.0) * 38.0;
                    positionMap[items[i].OriginalIndex] = (new Ma2Point(basePt.X + shift, basePt.Y), baseRadius, 0.88);
                }
            }
        }

        foreach (var s in parsedSteps)
        {
            if (!positionMap.TryGetValue(s.OriginalIndex, out var entry))
            {
                continue;
            }

            var isEach = s.IsExplicitBoth || (s.Order.HasValue && stepOrderCounts.GetValueOrDefault(s.Order.Value) >= 2);

            placed.Add(new PlacedStep(
                s.OriginalIndex,
                s.ButtonKey,
                s.TouchSensor,
                entry.Pos,
                entry.Radius,
                entry.Scale,
                s.Order,
                s.Hand,
                isEach,
                s.Kind,
                s.Label,
                s.Beat,
                s.Highlight,
                s.IsBreak,
                s.IsEx));
        }

        return placed;
    }

    private static Dictionary<int, double> ComputeOrderRadii(
        List<int> distinctOrders,
        List<(int ButtonKey, int Order)> orderedKeyPoints)
    {
        var map = new Dictionary<int, double>();
        var k = distinctOrders.Count;
        if (k == 0)
        {
            return map;
        }

        map[distinctOrders[0]] = RingRadius;
        if (k == 1)
        {
            return map;
        }

        // Map each Order to its set of outer button keys to detect consecutive same-key jacks
        var keysByOrder = new Dictionary<int, HashSet<int>>();
        foreach (var (buttonKey, order) in orderedKeyPoints)
        {
            if (!keysByOrder.TryGetValue(order, out var set))
            {
                set = [];
                keysByOrder[order] = set;
            }
            set.Add(buttonKey);
        }

        // Check whether consecutive orders share a button key (jack / anti-rub double tap)
        var weights = new double[k - 1];
        var hasAnyConsecutiveJack = false;
        for (var i = 0; i < k - 1; i++)
        {
            var prevKeys = keysByOrder[distinctOrders[i]];
            var nextKeys = keysByOrder[distinctOrders[i + 1]];
            var isJack = prevKeys.Overlaps(nextKeys);
            if (isJack) hasAnyConsecutiveJack = true;
            weights[i] = isJack ? 2.0 : 1.0;
        }

        // Total radial span budget (ratio of RingRadius):
        // - k=2 with same-key jack (e.g. larva 3b/7b anti-rub): 0.26R (~43px clear separation)
        // - k=2 different keys: 0.14R (~23px subtle natural depth)
        // - k>=3 without jacks: classic (k-1) * Math.Min(0.115, 0.62 / (k-1))
        // - k>=3 with jacks (e.g. 7-8-7-8 + 7b-7b): full 0.64R weighted so jacks get >= 35px radial gap!
        double totalDropRatio;
        if (k == 2)
        {
            totalDropRatio = hasAnyConsecutiveJack ? 0.26 : 0.14;
        }
        else if (hasAnyConsecutiveJack)
        {
            totalDropRatio = Math.Min(0.64, (k - 1) * 0.16);
        }
        else
        {
            var stepDrop = Math.Min(0.115, 0.62 / (k - 1));
            totalDropRatio = (k - 1) * stepDrop;
        }

        var weightSum = weights.Sum();
        var acc = 0.0;
        for (var i = 0; i < k - 1; i++)
        {
            acc += weights[i] / weightSum;
            var ratio = Math.Max(0.36, 1.0 - totalDropRatio * acc);
            map[distinctOrders[i + 1]] = RingRadius * ratio;
        }

        return map;
    }

    private static List<ResolvedSlide> ResolveSlides(List<MaiMaiChartGuideSlide> slides, double arrowSpacing)
    {
        var result = new List<ResolvedSlide>();
        foreach (var sl in slides)
        {
            if (sl is null) continue;
            var hand = NormalizeHand(sl.Hand);
            var isExplicitBoth = IsExplicitBothHand(sl.Hand);

            if (!string.IsNullOrWhiteSpace(sl.Notation))
            {
                try
                {
                    var tracks = Ma2SlideGeometry.BuildSlideTracksFromNotation(
                        sl.Notation.Trim(), CenterX, CenterY, RingRadius, arrowSpacing: arrowSpacing);
                    var multiInNotation = tracks.Count >= 2;
                    var sameHeadMulti = multiInNotation && tracks.Select(t => t.StartKey).Distinct().Count() == 1;
                    for (var idx = 0; idx < tracks.Count; idx++)
                    {
                        var tr = tracks[idx];
                        var isBreak = sl.IsBreak || tr.IsHeadBreak || tr.IsSlideBreak;
                        var isEx = sl.IsEx || tr.IsHeadEx;
                        result.Add(new ResolvedSlide(
                            sl, tr, hand, isBreak, isEx,
                            IsPrimaryTrack: idx == 0,
                            IsSimultaneous: isExplicitBoth || multiInNotation,
                            IsSameHeadMultiNotation: sameHeadMulti));
                    }
                    if (tracks.Count > 0)
                    {
                        continue;
                    }
                }
                catch
                {
                    // Fall back to explicit fields if notation is malformed.
                }
            }

            if (sl.StartKey is >= 1 and <= 8 && sl.EndKey is >= 1 and <= 8)
            {
                try
                {
                    var shape = string.IsNullOrWhiteSpace(sl.Shape) ? "-" : sl.Shape.Trim();
                    var tr = Ma2SlideGeometry.BuildSlideTrack(
                        sl.StartKey.Value,
                        sl.EndKey.Value,
                        shape,
                        CenterX,
                        CenterY,
                        RingRadius,
                        sl.MidKey,
                        sl.IsBreak,
                        sl.IsEx,
                        sl.Timing,
                        arrowSpacing: arrowSpacing);
                    result.Add(new ResolvedSlide(
                        sl, tr, hand,
                        sl.IsBreak || tr.IsHeadBreak || tr.IsSlideBreak,
                        sl.IsEx || tr.IsHeadEx,
                        IsPrimaryTrack: true,
                        IsSimultaneous: isExplicitBoth,
                        IsSameHeadMultiNotation: false));
                }
                catch
                {
                    // Skip unrenderable slide rather than failing the whole card.
                }
            }
        }

        return result;
    }

    private static UsedFlags CollectUsedHandsAndFlags(List<MaiMaiChartGuidePanel> panels)
    {
        bool hasL = false, hasR = false, hasEach = false, hasBreak = false, hasRadialDepth = false;
        foreach (var p in panels)
        {
            var orderCounts = new Dictionary<int, int>();
            var distinctOuterOrders = new HashSet<int>();
            foreach (var s in p.Steps ?? [])
            {
                var h = NormalizeHand(s.Hand);
                if (h == "L") hasL = true;
                else if (h == "R") hasR = true;
                else if (IsExplicitBothHand(s.Hand)) hasEach = true;

                if (s.Order.HasValue)
                {
                    var c = orderCounts.GetValueOrDefault(s.Order.Value) + 1;
                    orderCounts[s.Order.Value] = c;
                    if (c >= 2) hasEach = true;

                    if (!string.IsNullOrWhiteSpace(s.Key) && ButtonKeyRegex.IsMatch(s.Key))
                    {
                        distinctOuterOrders.Add(s.Order.Value);
                    }
                }

                var k = NormalizeKind(s.Kind);
                if (s.IsBreak || k is "break" or "break_star" ||
                    (!string.IsNullOrEmpty(s.Key) && s.Key.Contains('b', StringComparison.OrdinalIgnoreCase)))
                {
                    hasBreak = true;
                }
            }

            var slideOrderCounts = new Dictionary<int, int>();
            foreach (var sl in p.Slides ?? [])
            {
                var h = NormalizeHand(sl.Hand);
                if (h == "L") hasL = true;
                else if (h == "R") hasR = true;
                else if (IsExplicitBothHand(sl.Hand)) hasEach = true;

                if (sl.IsEach) hasEach = true;

                if (sl.Order is > 0)
                {
                    var c = slideOrderCounts.GetValueOrDefault(sl.Order.Value) + 1;
                    slideOrderCounts[sl.Order.Value] = c;
                    if (c >= 2) hasEach = true;
                    if (!sl.HideStarHead)
                    {
                        distinctOuterOrders.Add(sl.Order.Value);
                    }
                }

                if (!string.IsNullOrEmpty(sl.Notation) && (sl.Notation.Contains('*') || sl.Notation.Contains('/')))
                {
                    hasEach = true;
                }

                if (sl.IsBreak ||
                    (!string.IsNullOrEmpty(sl.Notation) && sl.Notation.Contains('b', StringComparison.OrdinalIgnoreCase)))
                {
                    hasBreak = true;
                }
            }

            if (distinctOuterOrders.Count >= 3)
            {
                hasRadialDepth = true;
            }
        }

        return new UsedFlags(hasL, hasR, hasEach, hasBreak, hasRadialDepth);
    }

    private static bool IsExplicitBothHand(string? hand)
    {
        if (string.IsNullOrWhiteSpace(hand))
        {
            return false;
        }

        var h = hand.Trim().ToUpperInvariant();
        return h is "B" or "BOTH" or "双" or "双手" or "双押";
    }

    private static string NormalizeHand(string? hand)
    {
        if (string.IsNullOrWhiteSpace(hand))
        {
            return "N";
        }

        var h = hand.Trim().ToUpperInvariant();
        return h switch
        {
            "L" or "LEFT" or "左" or "左手" => "L",
            "R" or "RIGHT" or "右" or "右手" => "R",
            "B" or "BOTH" or "双" or "双手" or "双押" or "N" or "NEUTRAL" => "N",
            _ => "N"
        };
    }

    private static string NormalizeKind(string? kind)
    {
        if (string.IsNullOrWhiteSpace(kind))
        {
            return "tap";
        }

        return kind.Trim().ToLowerInvariant() switch
        {
            "break" or "b" or "绝赞" => "break",
            "ex" or "x" or "保护" => "ex",
            "hold" or "h" or "长条" => "hold",
            "star" or "s" or "星" or "星星" => "star",
            "break_star" or "breakstar" or "bstar" or "绝赞星" => "break_star",
            "touch" or "t" or "触摸" => "touch",
            "touch_hold" or "touchhold" or "th" => "touch_hold",
            _ => "tap"
        };
    }

    private static string? NormalizeChartType(string? chartType)
    {
        if (string.IsNullOrWhiteSpace(chartType))
        {
            return null;
        }

        var t = chartType.Trim().ToUpperInvariant();
        if (t is "DX" or "DELUXE") return "DX";
        if (t is "SD" or "STANDARD" or "STD") return "SD";
        return t;
    }

    private static DifficultyTheme ResolveDifficultyStyle(string? difficulty, int? levelIndex)
    {
        var key = (difficulty ?? "").Trim().ToUpperInvariant();
        if (string.IsNullOrEmpty(key) && levelIndex.HasValue)
        {
            key = levelIndex.Value switch
            {
                0 => "BASIC",
                1 => "ADVANCED",
                2 => "EXPERT",
                3 => "MASTER",
                4 => "RE:MASTER",
                _ => ""
            };
        }

        // Background gradients & glow accents mirror MarisaBot's MaiCardShell Dark Arcade palette (song_card.ts)
        return key switch
        {
            "BASIC" or "BAS" or "0" or "绿" => new DifficultyTheme("BASIC", "#22BB5B", "#FFFFFF", "#4ADE80", "#123A0A", "#04120A", "#22BB5B"),
            "ADVANCED" or "ADV" or "1" or "黄" => new DifficultyTheme("ADVANCED", "#EA8C1E", "#FFFFFF", "#FBBF24", "#3A2706", "#140D03", "#EA8C1E"),
            "EXPERT" or "EXP" or "2" or "红" => new DifficultyTheme("EXPERT", "#E83E59", "#FFFFFF", "#FB7185", "#3D0D14", "#16060A", "#E83E59"),
            "MASTER" or "MAS" or "3" or "紫" => new DifficultyTheme("MASTER", "#9333EA", "#FFFFFF", "#C084FC", "#2C0B44", "#0E0418", "#9333EA"),
            "RE:MASTER" or "REMASTER" or "REMAS" or "RE" or "4" or "白" => new DifficultyTheme("Re:MASTER", "#E9D5FF", "#3B0764", "#C084FC", "#33204F", "#120A20", "#C084FC"),
            _ when !string.IsNullOrEmpty(key) => new DifficultyTheme(key, "#334155", "#F8FAFC", "#64748B", "#1A2233", "#090D16", "#38BDF8"),
            _ => new DifficultyTheme(null, "#334155", "#F8FAFC", "#64748B", "#1A2233", "#090D16", "#38BDF8")
        };
    }

    private static HandPalette GetHandPalette(string hand) => hand switch
    {
        "L" => new HandPalette("#38BDF8", "#BAE6FD", "#0A2233"),
        "R" => new HandPalette("#FB923C", "#FFEDD5", "#2F170A"),
        _ => new HandPalette("#FACC15", "#FEF9C3", "#2A2107")
    };

    private static (string Accent, string Bg, string Border, string Glow) ResolveAccentStyle(string? accent, string? hand, bool highlight)
    {
        var key = (accent ?? "").Trim().ToLowerInvariant();
        if (string.IsNullOrEmpty(key) && !string.IsNullOrWhiteSpace(hand))
        {
            key = NormalizeHand(hand) switch
            {
                "L" => "cyan",
                "R" => "orange",
                _ => ""
            };
        }

        if (string.IsNullOrEmpty(key) && highlight)
        {
            key = "orange";
        }

        return key switch
        {
            "cyan" or "blue" or "l" => ("#38BDF8", "rgba(56,189,248,0.13)", "rgba(56,189,248,0.48)", "rgba(56,189,248,0.28)"),
            "orange" or "amber" or "r" => ("#FB923C", "rgba(251,146,60,0.14)", "rgba(251,146,60,0.52)", "rgba(251,146,60,0.30)"),
            "red" or "break" or "rose" => ("#FF6B35", "rgba(255,90,54,0.16)", "rgba(255,107,53,0.56)", "rgba(255,90,54,0.34)"),
            "purple" or "violet" => ("#C084FC", "rgba(192,132,252,0.14)", "rgba(192,132,252,0.48)", "rgba(192,132,252,0.28)"),
            "green" or "emerald" => ("#4ADE80", "rgba(74,222,128,0.13)", "rgba(74,222,128,0.46)", "rgba(74,222,128,0.26)"),
            _ => ("#FACC15", "rgba(250,204,21,0.13)", "rgba(250,204,21,0.46)", "rgba(250,204,21,0.26)")
        };
    }

    private static double? TryParseMs(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        var match = MillisecondRegex.Match(text);
        if (match.Success &&
            double.TryParse(match.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var ms))
        {
            return ms;
        }

        return null;
    }

    private static string CombineShortText(string? a, string? b)
    {
        var ta = string.IsNullOrWhiteSpace(a) ? null : a.Trim();
        var tb = string.IsNullOrWhiteSpace(b) ? null : b.Trim();
        if (ta is not null && tb is not null)
        {
            return ta.Contains(tb, StringComparison.OrdinalIgnoreCase) ? ta : $"{ta} {tb}";
        }

        return ta ?? tb ?? "";
    }

    private static string BuildStarPolygonPoints(double cx, double cy, double outerR, double innerR, double startDeg)
    {
        var sb = new StringBuilder();
        for (var i = 0; i < 10; i++)
        {
            var r = (i % 2 == 0) ? outerR : innerR;
            var rad = (startDeg + i * 36.0) * Math.PI / 180.0;
            var x = cx + r * Math.Cos(rad);
            var y = cy + r * Math.Sin(rad);
            if (i > 0) sb.Append(' ');
            sb.Append(Fmt(x)).Append(',').Append(Fmt(y));
        }

        return sb.ToString();
    }

    private static string BuildRegularPolygonPoints(double cx, double cy, double r, int sides, double startDeg)
    {
        var sb = new StringBuilder();
        for (var i = 0; i < sides; i++)
        {
            var rad = (startDeg + i * (360.0 / sides)) * Math.PI / 180.0;
            var x = cx + r * Math.Cos(rad);
            var y = cy + r * Math.Sin(rad);
            if (i > 0) sb.Append(' ');
            sb.Append(Fmt(x)).Append(',').Append(Fmt(y));
        }

        return sb.ToString();
    }

    private static string Fmt(double value) => value.ToString("0.##", CultureInfo.InvariantCulture);

    private static string Escape(string? value) => WebUtility.HtmlEncode(value ?? "");

    private sealed record SkinSprite(string Key, string DataUri, int ViewW, int ViewH);

    private sealed class NoteSkinSet(Dictionary<string, SkinSprite> sprites)
    {
        public SkinSprite? TryGet(string key) => sprites.GetValueOrDefault(key);
    }

    private sealed class GlobalDefsUsage
    {
        public bool NeedCoverBga { get; set; }
        public bool NeedSlideGlowL { get; set; }
        public bool NeedSlideGlowR { get; set; }
    }

    private readonly record struct DifficultyTheme(
        string? Label,
        string Bg,
        string Fg,
        string Border,
        string BgStart,
        string BgEnd,
        string GlowAccent);

    private readonly record struct HandPalette(string Primary, string Bright, string DarkFill);

    private sealed record AutoStarCandidate(
        int SortIndex,
        int StartKey,
        int? Order,
        string Hand,
        bool IsBreak,
        bool IsEx,
        bool IsEach,
        bool IsDoubleStar);

    private sealed record PlacedAutoStar(
        int SortIndex,
        int StartKey,
        Ma2Point Pos,
        double RadialRadius,
        double NoteScale,
        int? Order,
        string Hand,
        bool IsBreak,
        bool IsEx,
        bool IsEach,
        bool IsDoubleStar);

    private readonly record struct UnifiedNoteRenderItem(
        PlacedStep? Step,
        PlacedAutoStar? AutoStar,
        double RadialRadius,
        int? Order,
        bool IsAutoStar,
        int SortIndex)
    {
        public static UnifiedNoteRenderItem FromStep(PlacedStep ps) =>
            new(ps, null, ps.RadialRadius, ps.Order, IsAutoStar: false, ps.OriginalIndex);

        public static UnifiedNoteRenderItem FromAutoStar(PlacedAutoStar star) =>
            new(null, star, star.RadialRadius, star.Order, IsAutoStar: true, star.SortIndex);
    }

    private sealed record HandTrailEvent(
        int Order,
        int SequenceIndex,
        Ma2Point EntryPos,
        Ma2Point ExitPos,
        string EntryKey,
        string ExitKey,
        bool IsSlide);

    private readonly record struct SlideBadgeItem(
        Ma2Point Pos,
        bool IsHandBadge,
        string Text,
        string Hand,
        string PosKind,
        int StartKey,
        int EndKey,
        string FillColor,
        string BorderColor,
        string TextColor);

    private readonly record struct UsedFlags(bool HasLeft, bool HasRight, bool HasEach, bool HasBreak, bool HasRadialDepth)
    {
        public bool HasAnyHand => HasLeft || HasRight;
    }

    private readonly record struct RectBox(double Cx, double Cy, double W, double H)
    {
        public static RectBox FromCenter(double cx, double cy, double w, double h) => new(cx, cy, w, h);
    }

    private sealed record ParsedStep(
        int OriginalIndex,
        int? ButtonKey,
        string? TouchSensor,
        int? Order,
        string Hand,
        bool IsExplicitBoth,
        string Kind,
        string? Label,
        string? Beat,
        bool Highlight,
        bool IsBreak,
        bool IsEx)
    {
        public bool IsTouch => !ButtonKey.HasValue && !string.IsNullOrEmpty(TouchSensor);
    }

    private sealed record PlacedStep(
        int OriginalIndex,
        int? ButtonKey,
        string? TouchSensor,
        Ma2Point Pos,
        double RadialRadius,
        double NoteScale,
        int? Order,
        string Hand,
        bool IsEach,
        string Kind,
        string? Label,
        string? Beat,
        bool Highlight,
        bool IsBreak,
        bool IsEx);

    private sealed record ResolvedSlide(
        MaiMaiChartGuideSlide Spec,
        Ma2SlideRenderTrack Track,
        string Hand,
        bool IsBreak,
        bool IsEx,
        bool IsPrimaryTrack,
        bool IsSimultaneous,
        bool IsSameHeadMultiNotation);

    private sealed class PillItem
    {
        public PillItem(
            string text,
            Ma2Point sourcePos,
            Ma2Point currentPos,
            double width,
            double height,
            string borderColor,
            string textColor,
            string fillColor,
            string sourceKind)
        {
            Text = text;
            SourcePos = sourcePos;
            CurrentPos = currentPos;
            Width = width;
            Height = height;
            BorderColor = borderColor;
            TextColor = textColor;
            FillColor = fillColor;
            SourceKind = sourceKind;
        }

        public string Text { get; }
        public Ma2Point SourcePos { get; }
        public Ma2Point CurrentPos { get; set; }
        public double Width { get; }
        public double Height { get; }
        public string BorderColor { get; }
        public string TextColor { get; }
        public string FillColor { get; }
        public string SourceKind { get; }
    }

    private readonly record struct TimelineEntry(
        string Time,
        string Label,
        string? Detail,
        string? Hand,
        string? Accent,
        bool Highlight,
        double Weight,
        double? TimeMs);
}
