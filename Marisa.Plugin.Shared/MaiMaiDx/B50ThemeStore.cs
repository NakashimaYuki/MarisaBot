using System.Text;
using Marisa.Plugin.Shared.Util;
using Newtonsoft.Json;
using NLog;

namespace Marisa.Plugin.Shared.MaiMaiDx;

/// <summary>
///     Metadata for a B50 background theme matching CSS class <c>theme-&lt;Id&gt;</c> in <c>b50_themes.pcss</c>.
/// </summary>
public sealed record B50ThemeInfo(
    string Id,
    string DisplayName,
    string Category,
    IReadOnlyList<string> Aliases,
    bool IsDark = false);

/// <summary>
///     Atomic JSON persistence for per-user MaiMai B50 background theme preferences at
///     <c>{DataRoot}\prefs\b50-themes.json</c> (never touches Realm <c>bot.db</c>).
/// </summary>
public sealed class B50ThemeStore
{
    public const string RandomThemeId = "random";

    private static readonly Logger Logger = LogManager.GetCurrentClassLogger();
    private static readonly Encoding Utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);

    public static B50ThemeInfo RandomTheme { get; } = new(
        Id: RandomThemeId,
        DisplayName: "随机",
        Category: "默认",
        Aliases: ["random", "rand", "default", "reset", "clear", "none", "随机", "默认", "重置", "清除", "取消"],
        IsDark: false);

    /// <summary>
    ///     Canonical 26 B50 themes (DX 2027 <c>circle</c> + 25 themes from <c>b50_themes.pcss</c>).
    /// </summary>
    public static IReadOnlyList<B50ThemeInfo> AllThemes { get; } =
    [
        new("circle", "CiRCLE", "限定", ["circle", "圆环", "dx2027", "2027", "丸", "廻"], IsDark: true),
        new("dots", "波点", "明亮", ["dots", "dot", "波点", "点点", "波点云"]),
        new("rainbow", "彩虹", "明亮", ["rainbow", "彩虹", "粉彩"]),
        new("prism", "棱镜", "明亮", ["prism", "棱镜", "光束"]),
        new("holo", "全息", "明亮", ["holo", "holographic", "全息", "珠光", "镭射"]),
        new("candy", "糖果", "明亮", ["candy", "糖果", "条纹"]),
        new("sakura", "樱花", "自然", ["sakura", "cherry", "樱花", "樱", "花瓣"]),
        new("matcha", "抹茶", "自然", ["matcha", "抹茶", "绿茶"]),
        new("lemon", "柠檬", "自然", ["lemon", "柠檬", "苏打", "柠檬苏打"]),
        new("ocean", "海洋", "自然", ["ocean", "sea", "海洋", "大海", "深海"]),
        new("snow", "初雪", "自然", ["snow", "初雪", "雪", "雪花", "冰雪"]),
        new("sunset", "晚霞", "自然", ["sunset", "晚霞", "日落", "夕阳", "黄昏"]),
        new("maple", "红叶", "自然", ["maple", "红叶", "枫叶", "秋叶"]),
        new("honey", "蜂巢", "纹理", ["honey", "honeycomb", "蜂巢", "蜂蜜"]),
        new("watercolor", "水彩", "纹理", ["watercolor", "watercolour", "水彩", "彩绘"]),
        new("plaid", "格纹", "纹理", ["plaid", "tartan", "格纹", "格子", "苏格兰格"]),
        new("night", "星夜", "深色", ["night", "starry", "星夜", "星空", "夜空"], IsDark: true),
        new("aurora", "极光", "深色", ["aurora", "极光", "北极光"], IsDark: true),
        new("cyber", "赛博", "深色", ["cyber", "cyberpunk", "赛博", "赛博朋克", "霓虹"], IsDark: true),
        new("vapor", "蒸汽波", "深色", ["vapor", "vaporwave", "蒸汽波"], IsDark: true),
        new("gold", "金箔", "质感", ["gold", "golden", "金箔", "金色", "金属金"]),
        new("seigaiha", "青海波", "和风", ["seigaiha", "青海波", "和风", "波纹"], IsDark: true),
        new("bauhaus", "包豪斯", "艺术", ["bauhaus", "包豪斯", "几何"]),
        new("collage", "拼贴", "特色", ["collage", "拼贴", "曲绘拼贴", "曲绘"]),
        new("claude", "Claude", "品牌", ["claude", "anthropic", "克劳德", "陶土"]),
        new("chatgpt", "ChatGPT", "品牌", ["chatgpt", "gpt", "openai"])
    ];

    private static readonly Dictionary<string, B50ThemeInfo> ThemesById = BuildThemesById();
    private static readonly Dictionary<string, B50ThemeInfo> AliasLookup = BuildAliasLookup();

    public static B50ThemeStore Default { get; } = new();

    private readonly string _storagePath;
    private readonly object _gate = new();
    private Dictionary<long, string> _userThemes = new();
    private bool _loaded;

    public B50ThemeStore(string? storagePath = null, Func<string>? dataRootResolver = null)
    {
        if (!string.IsNullOrWhiteSpace(storagePath))
        {
            _storagePath = Path.GetFullPath(storagePath.Trim());
        }
        else
        {
            var dataRoot = dataRootResolver?.Invoke();
            if (string.IsNullOrWhiteSpace(dataRoot))
            {
                dataRoot = PlayerSnapshotStore.ResolveDefaultDataRoot();
            }

            _storagePath = Path.Combine(Path.GetFullPath(dataRoot.Trim()), "prefs", "b50-themes.json");
        }
    }

    public string StoragePath => _storagePath;

    public static bool IsValidThemeId(string? themeId) =>
        !string.IsNullOrWhiteSpace(themeId) && ThemesById.ContainsKey(themeId.Trim());

    public static B50ThemeInfo? GetThemeById(string? themeId)
    {
        if (string.IsNullOrWhiteSpace(themeId)) return null;
        var trimmed = themeId.Trim();
        if (trimmed.Equals(RandomThemeId, StringComparison.OrdinalIgnoreCase)) return RandomTheme;
        return ThemesById.TryGetValue(trimmed, out var info) ? info : null;
    }

    /// <summary>
    ///     Resolves a user-supplied Chinese or English theme name/alias (including optional <c>theme-</c> prefix)
    ///     to its canonical <see cref="B50ThemeInfo" /> (including <see cref="RandomTheme" />).
    ///     Returns <c>null</c> when unrecognized.
    /// </summary>
    public static B50ThemeInfo? ResolveTheme(string? input)
    {
        if (string.IsNullOrWhiteSpace(input)) return null;

        var normalized = NormalizeToken(input);
        if (normalized.Length == 0) return null;

        if (AliasLookup.TryGetValue(normalized, out var found))
        {
            return found;
        }

        if (normalized.StartsWith("theme", StringComparison.Ordinal) && normalized.Length > 5)
        {
            var withoutPrefix = normalized[5..];
            if (AliasLookup.TryGetValue(withoutPrefix, out found))
            {
                return found;
            }
        }

        return null;
    }

    /// <summary>
    ///     Returns the user's saved theme ID (e.g. <c>"circle"</c>), or <c>null</c> when unset / random.
    /// </summary>
    public string? GetUserTheme(long qq)
    {
        lock (_gate)
        {
            EnsureLoadedLocked();
            return _userThemes.TryGetValue(qq, out var themeId) && ThemesById.ContainsKey(themeId)
                ? themeId
                : null;
        }
    }

    /// <summary>
    ///     Sets or clears the user's preferred B50 theme. Passing <c>null</c>, empty string, or any
    ///     <c>random</c>/<c>随机</c> alias resets to random and returns <c>null</c>.
    ///     Throws <see cref="ArgumentException" /> if <paramref name="themeIdOrAlias" /> is unrecognized.
    /// </summary>
    public string? SetUserTheme(long qq, string? themeIdOrAlias)
    {
        if (!TrySetUserTheme(qq, themeIdOrAlias, out var applied))
        {
            throw new ArgumentException($"未知的 B50 背景主题：{themeIdOrAlias}", nameof(themeIdOrAlias));
        }

        return applied;
    }

    public bool TrySetUserTheme(long qq, string? themeIdOrAlias, out string? appliedThemeId)
    {
        if (qq <= 0) throw new ArgumentOutOfRangeException(nameof(qq), "QQ must be positive.");

        if (string.IsNullOrWhiteSpace(themeIdOrAlias))
        {
            lock (_gate)
            {
                EnsureLoadedLocked();
                if (_userThemes.Remove(qq))
                {
                    PersistLocked();
                }
            }

            appliedThemeId = null;
            return true;
        }

        var resolved = ResolveTheme(themeIdOrAlias);
        if (resolved is null)
        {
            appliedThemeId = null;
            return false;
        }

        lock (_gate)
        {
            EnsureLoadedLocked();
            if (resolved.Id == RandomThemeId)
            {
                if (_userThemes.Remove(qq))
                {
                    PersistLocked();
                }

                appliedThemeId = null;
                return true;
            }

            _userThemes[qq] = resolved.Id;
            PersistLocked();
            appliedThemeId = resolved.Id;
            return true;
        }
    }

    public IReadOnlyDictionary<long, string> GetAllUserThemes()
    {
        lock (_gate)
        {
            EnsureLoadedLocked();
            return new Dictionary<long, string>(_userThemes);
        }
    }

    private void EnsureLoadedLocked()
    {
        if (_loaded) return;
        _loaded = true;

        if (!File.Exists(_storagePath)) return;

        try
        {
            var json = File.ReadAllText(_storagePath, Utf8NoBom);
            var raw = JsonConvert.DeserializeObject<Dictionary<string, string>>(json);
            if (raw is null) return;

            var loaded = new Dictionary<long, string>();
            foreach (var (key, value) in raw)
            {
                if (long.TryParse(key, out var qq) &&
                    qq > 0 &&
                    !string.IsNullOrWhiteSpace(value) &&
                    ThemesById.TryGetValue(value.Trim(), out var theme))
                {
                    loaded[qq] = theme.Id;
                }
            }

            _userThemes = loaded;
        }
        catch (Exception ex)
        {
            Logger.Warn("Failed to load B50 theme preferences from {0} ({1}: {2})", _storagePath, ex.GetType().Name, ex.Message);
        }
    }

    private void PersistLocked()
    {
        var dir = Path.GetDirectoryName(_storagePath);
        if (!string.IsNullOrWhiteSpace(dir))
        {
            Directory.CreateDirectory(dir);
        }

        var tmpPath = $"{_storagePath}.{Guid.NewGuid():N}.tmp";
        try
        {
            var serializable = _userThemes
                .OrderBy(kv => kv.Key)
                .ToDictionary(kv => kv.Key.ToString(), kv => kv.Value);
            var json = JsonConvert.SerializeObject(serializable, Formatting.Indented);
            File.WriteAllText(tmpPath, json, Utf8NoBom);
            File.Move(tmpPath, _storagePath, overwrite: true);
        }
        catch
        {
            try
            {
                if (File.Exists(tmpPath)) File.Delete(tmpPath);
            }
            catch
            {
                // Best-effort cleanup of temp file.
            }

            throw;
        }
    }

    private static Dictionary<string, B50ThemeInfo> BuildThemesById()
    {
        var map = new Dictionary<string, B50ThemeInfo>(StringComparer.OrdinalIgnoreCase);
        foreach (var theme in AllThemes)
        {
            map[theme.Id] = theme;
        }

        return map;
    }

    private static Dictionary<string, B50ThemeInfo> BuildAliasLookup()
    {
        var map = new Dictionary<string, B50ThemeInfo>(StringComparer.OrdinalIgnoreCase);

        void Register(B50ThemeInfo info)
        {
            map[NormalizeToken(info.Id)] = info;
            map[NormalizeToken(info.DisplayName)] = info;
            foreach (var alias in info.Aliases)
            {
                var token = NormalizeToken(alias);
                if (token.Length > 0)
                {
                    map[token] = info;
                }
            }
        }

        Register(RandomTheme);
        foreach (var theme in AllThemes)
        {
            Register(theme);
        }

        return map;
    }

    private static string NormalizeToken(string input)
    {
        var sb = new StringBuilder(input.Length);
        foreach (var ch in input.Trim())
        {
            if (char.IsWhiteSpace(ch) || ch is '-' or '_' or '·') continue;
            sb.Append(char.ToLowerInvariant(ch));
        }

        return sb.ToString();
    }
}
