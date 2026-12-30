using System.Collections.Frozen;
using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Marisa.Configuration;
using NLog;

namespace Marisa.Plugin.Shared.MaiMaiDx;

/// <summary>
///     舞萌 DX 游戏内区域（ちほー / 系列 / 扉门区域 / 万花筒）静态曲目映射表。
///     从 <c>chiho_areas.json</c> 加载（与 <c>dan_courses.json</c> 同目录），文件缺失时安全回退为空表。
/// </summary>
public sealed class ChihoData
{
    public const string FileName = "chiho_areas.json";

    private static readonly Logger Logger = LogManager.GetCurrentClassLogger();

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    private static readonly Regex NumberedAreaSuffixPattern = new(
        @"^(?<base>.+?)(?<suffix>区域|ちほー|エリア)(?<num>\d+)$",
        RegexOptions.Compiled);

    private static readonly Regex NumberBeforeAreaSuffixPattern = new(
        @"^(?<base>.+?)(?<num>\d+)(?<suffix>区域|ちほー|エリア)$",
        RegexOptions.Compiled);

    private static Lazy<ChihoData> _default = CreateLazy();

    private readonly Dictionary<string, AreaEntry> _exactMap;
    private readonly (string Token, AreaEntry Area)[] _tokensLongestFirst;
    private readonly Dictionary<long, SongPrestigeInfo> _songPrestige = new();

    private static readonly (long SongId, string GateKey, int FrameId)[] PandoraFrames =
    [
        (799, "pandora_green",    250709),
        (803, "pandora_blue",     250711),
        (812, "pandora_pink",     250712),
        (820, "pandora_murasaki", 250713),
        (825, "pandora_milk",     250714),
        (833, "pandora_orange",   250715),
        (834, "pandora_last",     250717)
    ];

    public sealed record SongPrestigeInfo(
        string Tier,
        string? AreaName = null,
        string? GateKey = null,
        int? FrameId = null,
        int? IconId = null);

    public sealed record AreaEntry(
        string Id,
        string Kind,
        string CnName,
        string? JpName,
        IReadOnlyList<string> Aliases,
        bool AllowSuffixFree,
        IReadOnlySet<long> SongIds,
        int? MapId = null,
        bool? IsCollabo = null,
        string? SeriesKey = null,
        string? OverworldKey = null)
    {
        public IReadOnlySet<long> ChallengeSongIds { get; init; } = FrozenSet<long>.Empty;

        public string DisplayName => !string.IsNullOrWhiteSpace(CnName)
            ? CnName
            : !string.IsNullOrWhiteSpace(JpName)
                ? JpName!
                : Id;
    }

    public static ChihoData Empty { get; } = new([]);

    public static ChihoData Default => Volatile.Read(ref _default).Value;

    public static void Reset() => Volatile.Write(ref _default, CreateLazy());

    public IReadOnlyList<AreaEntry> Areas { get; }

    public int TokenCount => _tokensLongestFirst.Length;

    private ChihoData(IReadOnlyList<AreaEntry> areas)
    {
        Areas = areas;

        var exact = new Dictionary<string, AreaEntry>(StringComparer.OrdinalIgnoreCase);
        var orderedAreas = areas
            .OrderBy(a => KindPriority(a.Kind))
            .ThenBy(a => a.Id, StringComparer.Ordinal)
            .ToArray();

        // 仅有有效区域时启用固定曲目。按优先级首次命中即保留，不向区域 SongIds 添加成员。
        foreach (var area in orderedAreas.Where(a => a.Id == "special:kaleidxscope"))
        {
            foreach (var id in area.SongIds)
                _songPrestige.TryAdd(id, KaleidxscopePrestige(id));
        }

        if (orderedAreas.Length > 0)
        {
            foreach (var (id, gateKey, frame) in PandoraFrames)
                _songPrestige.TryAdd(id, new SongPrestigeInfo("pandora_boxxx", "PANDORA BOXXX", gateKey, frame));
            _songPrestige.TryAdd(11663, new SongPrestigeInfo("tsunagite", "KING OF PERFORMAI", "kop5", 11663));
        }

        foreach (var area in orderedAreas)
        {
            // 多个区域的挑战曲重复时，按区域 Id 的 Ordinal 顺序取首个来源。
            if (area.Kind == "chiho" && area.Id != "special:kaleidxscope")
            {
                foreach (var id in area.ChallengeSongIds)
                    _songPrestige.TryAdd(id, new SongPrestigeInfo("perfect_challenge", area.DisplayName));
            }

            foreach (var token in ExpandQueryableTokens(area))
            {
                exact.TryAdd(token, area);
            }
        }

        _exactMap = exact;
        _tokensLongestFirst = exact
            .Select(kv => (Token: kv.Key, Area: kv.Value))
            .OrderByDescending(x => x.Token.Length)
            .ThenBy(x => x.Token, StringComparer.Ordinal)
            .ToArray();
    }

    public SongPrestigeInfo? GetSongPrestige(long songId) =>
        songId > 100000 ? null : _songPrestige.GetValueOrDefault(songId);

    private static SongPrestigeInfo KaleidxscopePrestige(long songId)
    {
        // 各门的全难度奖励框和课程徽章。新收录曲默认使用 Xaleid◆scopiX 的 PRiSM 组合。
        var (gate, frame, icon) = songId switch
        {
            11740 => ("blue",   500102, 509502),
            11745 => ("white",  500202, 509503),
            11749 => ("purple", 500302, 509504),
            11753 => ("black",  500402, 509505),
            11809 => ("yellow", 550102, 559501),
            11814 => ("red",    550202, 559502),
            11818 => ("prism",  550302, 559503),
            1819  => ("prism",  550303, 559504),
            11821 => ("prism",  550307, 559505),
            _     => ("prism",  550305, 559505) // 11820
        };
        return new SongPrestigeInfo("kaleidxscope", "KALEIDXSCOPE", gate, frame, icon);
    }

    public static ChihoData FromAreas(IEnumerable<AreaEntry> areas) =>
        new(areas.Where(a => a is not null && !string.IsNullOrWhiteSpace(a.Id)).ToArray());

    public static ChihoData FromFile(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return Empty;
        return FromJson(File.ReadAllText(path));
    }

    public static ChihoData FromJson(string json)
    {
        if (string.IsNullOrWhiteSpace(json)) return Empty;

        var doc = JsonSerializer.Deserialize<ChihoDocument>(json, JsonOptions);
        if (doc?.Areas is null || doc.Areas.Count == 0) return Empty;

        var list = new List<AreaEntry>(doc.Areas.Count);
        foreach (var item in doc.Areas)
        {
            if (item is null || string.IsNullOrWhiteSpace(item.Id)) continue;
            var songIds = item.SongIds is { Count: > 0 }
                ? new HashSet<long>(item.SongIds)
                : new HashSet<long>();
            var aliases = item.Aliases is { Count: > 0 }
                ? item.Aliases.Where(a => !string.IsNullOrWhiteSpace(a)).Select(a => a.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).ToArray()
                : Array.Empty<string>();

            list.Add(new AreaEntry(
                Id: item.Id.Trim(),
                Kind: string.IsNullOrWhiteSpace(item.Kind) ? "chiho" : item.Kind.Trim(),
                CnName: item.CnName?.Trim() ?? string.Empty,
                JpName: string.IsNullOrWhiteSpace(item.JpName) ? null : item.JpName.Trim(),
                Aliases: aliases,
                AllowSuffixFree: item.AllowSuffixFree,
                SongIds: songIds,
                MapId: item.MapId,
                IsCollabo: item.IsCollabo,
                SeriesKey: string.IsNullOrWhiteSpace(item.SeriesKey) ? null : item.SeriesKey.Trim(),
                OverworldKey: string.IsNullOrWhiteSpace(item.OverworldKey) ? null : item.OverworldKey.Trim())
            {
                ChallengeSongIds = item.ChallengeSongIds?.ToFrozenSet() ?? FrozenSet<long>.Empty
            });
        }

        return new ChihoData(list);
    }

    /// <summary>整串精确匹配一个区域名称或别名（支持「天界5区域」→「天界区域5」等写法归一）。</summary>
    public bool TryMatchExact(string input, [NotNullWhen(true)] out AreaEntry? area)
    {
        area = null;
        if (string.IsNullOrWhiteSpace(input) || _exactMap.Count == 0) return false;

        var trimmed = input.Trim();
        if (_exactMap.TryGetValue(trimmed, out area)) return true;

        var folded = NormalizeKanji(trimmed);
        if (!string.Equals(folded, trimmed, StringComparison.Ordinal) && _exactMap.TryGetValue(folded, out area))
            return true;

        var normalized = NormalizeNumberBeforeSuffix(folded);
        if (!string.Equals(normalized, folded, StringComparison.Ordinal) && _exactMap.TryGetValue(normalized, out area))
            return true;

        return false;
    }

    /// <summary>
    ///     在输入串中查找最长（同长度取最靠右）的合法区域 token，遵守 ASCII 与尾随数字边界，
    ///     避免吞掉相邻等级/定数/星档（如「天界区域14+」「天界区域5星」）或英文词片段。
    /// </summary>
    public bool TryFindLongestMatch(
        string input,
        out int start,
        out int length,
        [NotNullWhen(true)] out AreaEntry? area) =>
        TryFindLongestMatch(input, ReadOnlySpan<bool>.Empty, out start, out length, out area);

    public bool TryFindLongestMatch(
        string input,
        ReadOnlySpan<bool> excluded,
        out int start,
        out int length,
        [NotNullWhen(true)] out AreaEntry? area)
    {
        start = -1;
        length = 0;
        area = null;
        if (string.IsNullOrEmpty(input) || _tokensLongestFirst.Length == 0) return false;

        // NormalizeKanji 做 1:1 字符替换（黑→黒、＠→@），保持与原文完全相同的下标与长度。
        var normalizedInput = NormalizeKanji(input);

        var bestStart = -1;
        var bestLen = 0;
        AreaEntry? bestArea = null;

        foreach (var (token, entry) in _tokensLongestFirst)
        {
            if (token.Length < bestLen) break;
            if (token.Length > normalizedInput.Length) continue;

            var at = normalizedInput.LastIndexOf(token, StringComparison.OrdinalIgnoreCase);
            while (at >= 0)
            {
                if (!OverlapsExcluded(excluded, at, token.Length)
                    && HasValidAreaBoundaries(normalizedInput, at, token.Length))
                {
                    if (token.Length > bestLen || (token.Length == bestLen && at > bestStart))
                    {
                        bestStart = at;
                        bestLen = token.Length;
                        bestArea = entry;
                    }
                    break;
                }

                if (at == 0) break;
                at = normalizedInput.LastIndexOf(token, at - 1, StringComparison.OrdinalIgnoreCase);
            }
        }

        if (bestStart < 0 || bestArea is null) return false;

        start = bestStart;
        length = bestLen;
        area = bestArea;
        return true;
    }

    private static bool OverlapsExcluded(ReadOnlySpan<bool> excluded, int start, int length)
    {
        if (excluded.IsEmpty) return false;
        var end = Math.Min(start + length, excluded.Length);
        for (var i = start; i < end; i++)
        {
            if (excluded[i]) return true;
        }
        return false;
    }

    private static bool HasValidAreaBoundaries(string input, int start, int length)
    {
        if (length <= 0) return false;
        var first = input[start];
        var last = input[start + length - 1];
        var end = start + length;

        // 左侧为 ASCII 字母或数字时，不能紧贴另一个 ASCII 字母/数字（防 147sRef / foo7sRef）。
        if (IsAsciiAlnum(first) && start > 0 && IsAsciiAlnum(input[start - 1]))
            return false;

        // 右侧为 ASCII 字母时，不能紧贴另一个 ASCII 字母（允许 7sRef14+ / 7sRef神，拦 7sRefx）。
        if (IsAsciiLetter(last) && end < input.Length && IsAsciiLetter(input[end]))
            return false;

        // 右侧为 ASCII 数字时（如 天界区域1 / 天界区域5），不能紧贴数字、+、.、星、*，
        // 避免「天界区域14+」被误切为「天界区域1 + 4+」或「天界区域5星」被误切为「天界区域5 + 星」。
        if (char.IsAsciiDigit(last) && end < input.Length)
        {
            var next = input[end];
            if (char.IsAsciiDigit(next) || next is '+' or '.' or '星' or '*')
                return false;
        }

        return true;
    }

    private static IEnumerable<string> ExpandQueryableTokens(AreaEntry area)
    {
        var raw = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (!string.IsNullOrWhiteSpace(area.CnName)) raw.Add(area.CnName.Trim());
        if (!string.IsNullOrWhiteSpace(area.JpName)) raw.Add(area.JpName.Trim());
        foreach (var alias in area.Aliases)
        {
            if (!string.IsNullOrWhiteSpace(alias)) raw.Add(alias.Trim());
        }

        var expanded = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var token in raw)
        {
            if (!IsSafeQueryableToken(token, area.AllowSuffixFree)) continue;
            AddWithVariants(token, area, expanded);
        }

        return expanded;
    }

    private static void AddWithVariants(string token, AreaEntry area, HashSet<string> target)
    {
        void TryAdd(string value)
        {
            if (string.IsNullOrWhiteSpace(value)) return;
            var trimmed = value.Trim();
            if (!IsSafeQueryableToken(trimmed, area.AllowSuffixFree)) return;
            target.Add(trimmed);
            var folded = NormalizeKanji(trimmed);
            if (!string.Equals(folded, trimmed, StringComparison.Ordinal)) target.Add(folded);
            var simp = folded.Replace('黒', '黑');
            if (!string.Equals(simp, trimmed, StringComparison.Ordinal)) target.Add(simp);
        }

        TryAdd(token);

        var mNum = NumberedAreaSuffixPattern.Match(token);
        if (mNum.Success)
        {
            var baseName = mNum.Groups["base"].Value;
            var suffix = mNum.Groups["suffix"].Value;
            var num = mNum.Groups["num"].Value;
            TryAdd($"{baseName}{num}{suffix}");
            if (suffix == "区域")
            {
                TryAdd($"{baseName}ちほー{num}");
                TryAdd($"{baseName}{num}ちほー");
            }
            else if (suffix == "ちほー")
            {
                TryAdd($"{baseName}区域{num}");
                TryAdd($"{baseName}{num}区域");
            }
        }
        else if (token.EndsWith("区域", StringComparison.Ordinal) && token.Length > 2 && area.Kind == "chiho")
        {
            TryAdd(token[..^2] + "ちほー");
        }
        else if (token.EndsWith("ちほー", StringComparison.Ordinal) && token.Length > 3 && area.Kind == "chiho")
        {
            TryAdd(token[..^3] + "区域");
        }
        else if (token.EndsWith("系列", StringComparison.Ordinal) && token.Length > 2 && area.Kind == "series")
        {
            TryAdd(token + "区域");
        }
    }

    private static bool IsSafeQueryableToken(string token, bool allowSuffixFree)
    {
        if (string.IsNullOrWhiteSpace(token)) return false;
        if (allowSuffixFree) return true;

        return token.Contains("区域", StringComparison.Ordinal)
               || token.Contains("ちほー", StringComparison.Ordinal)
               || token.Contains("エリア", StringComparison.Ordinal)
               || token.Contains("系列", StringComparison.Ordinal)
               || token.Contains("シリーズ", StringComparison.Ordinal)
               || token.Contains("之门", StringComparison.Ordinal)
               || token.Contains("の扉", StringComparison.Ordinal)
               || token.Contains("之扉", StringComparison.Ordinal)
               || token.EndsWith("门", StringComparison.Ordinal)
               || token.EndsWith("Area", StringComparison.OrdinalIgnoreCase);
    }

    private static string NormalizeKanji(string value) =>
        value.Replace('黑', '黒').Replace('＠', '@');

    private static string NormalizeNumberBeforeSuffix(string value)
    {
        var m = NumberBeforeAreaSuffixPattern.Match(value);
        return m.Success
            ? $"{m.Groups["base"].Value}{m.Groups["suffix"].Value}{m.Groups["num"].Value}"
            : value;
    }

    private static int KindPriority(string kind) => kind switch
    {
        "special"   => 0,
        "overworld" => 1,
        "chiho"     => 2,
        "series"    => 3,
        _           => 4,
    };

    private static bool IsAsciiLetter(char c) => c is >= 'a' and <= 'z' or >= 'A' and <= 'Z';
    private static bool IsAsciiAlnum(char c) => IsAsciiLetter(c) || char.IsAsciiDigit(c);

    private static Lazy<ChihoData> CreateLazy() =>
        new(LoadDefault, LazyThreadSafetyMode.ExecutionAndPublication);

    private static ChihoData LoadDefault()
    {
        foreach (var path in CandidateAssetPaths())
        {
            try
            {
                if (File.Exists(path))
                {
                    return FromFile(path);
                }
            }
            catch (Exception e)
            {
                Logger.Warn(e, "Failed to load maimai chiho area data from {Path}", path);
            }
        }

        return Empty;
    }

    private static IEnumerable<string> CandidateAssetPaths()
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        string? TryAddPath(string? dir)
        {
            if (string.IsNullOrWhiteSpace(dir)) return null;
            var full = Path.GetFullPath(Path.Join(dir, FileName));
            return seen.Add(full) ? full : null;
        }

        string? resourcePath = null;
        try { resourcePath = ResourceManager.ResourcePath; } catch { /* ignore in isolated test hosts */ }
        if (TryAddPath(resourcePath) is { } p1) yield return p1;

        string? configPath = null;
        try { configPath = ConfigurationManager.Configuration?.MaiMai?.ResourcePath; } catch { /* ignore */ }
        if (TryAddPath(configPath) is { } p2) yield return p2;

        // 测试或未配置 resourcePath 时，沿目录上溯寻找前端静态资源目录
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        for (var depth = 0; depth < 7 && dir is not null; depth++, dir = dir.Parent)
        {
            var frontendAssets = Path.Join(dir.FullName, "Marisa.Frontend", "public", "assets", "maimai");
            if (TryAddPath(frontendAssets) is { } p3) yield return p3;
        }
    }

    private sealed class ChihoDocument
    {
        [JsonPropertyName("schemaVersion")]
        public int SchemaVersion { get; set; }

        [JsonPropertyName("areas")]
        public List<ChihoAreaDto>? Areas { get; set; }
    }

    private sealed class ChihoAreaDto
    {
        [JsonPropertyName("id")]
        public string? Id { get; set; }

        [JsonPropertyName("mapId")]
        public int? MapId { get; set; }

        [JsonPropertyName("kind")]
        public string? Kind { get; set; }

        [JsonPropertyName("cnName")]
        public string? CnName { get; set; }

        [JsonPropertyName("jpName")]
        public string? JpName { get; set; }

        [JsonPropertyName("aliases")]
        public List<string>? Aliases { get; set; }

        [JsonPropertyName("allowSuffixFree")]
        public bool AllowSuffixFree { get; set; }

        [JsonPropertyName("isCollabo")]
        public bool? IsCollabo { get; set; }

        [JsonPropertyName("seriesKey")]
        public string? SeriesKey { get; set; }

        [JsonPropertyName("overworldKey")]
        public string? OverworldKey { get; set; }

        [JsonPropertyName("songIds")]
        public List<long>? SongIds { get; set; }

        [JsonPropertyName("challengeSongIds")]
        public List<long>? ChallengeSongIds { get; set; }
    }
}
