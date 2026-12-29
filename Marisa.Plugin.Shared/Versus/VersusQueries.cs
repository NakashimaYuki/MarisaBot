using System.Text.RegularExpressions;
using Marisa.Plugin.Shared.Util.SongDb;

namespace Marisa.Plugin.Shared.Versus;

public sealed record VersusScopeSelection<TChart>(IReadOnlyList<TChart> Charts, string SortLabel);

/// <summary>共享对战查询顺序与数量校验，难度词表和范围语法由游戏提供。</summary>
public static class VersusQueries
{
    private static readonly Regex SuffixRandomRegex = new(
        @"^(?<scope>.+)\s+n\s*(?<count>[0-9]+)$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant,
        TimeSpan.FromSeconds(1));

    /// <summary>将尾部 `<范围> n <数量>`（要求 n 前有空白，支持 `n 10` 与 `n10`）改写为 `<数量> <范围>`。</summary>
    public static bool TryRewriteSuffixRandom(string input, out string rewritten)
    {
        rewritten = string.Empty;
        var trimmed = input.Trim();
        if (trimmed.Length == 0) return false;

        var match = SuffixRandomRegex.Match(trimmed);
        if (!match.Success) return false;

        var scope = match.Groups["scope"].Value.Trim();
        if (scope.Length == 0) return false;

        rewritten = $"{match.Groups["count"].Value} {scope}";
        return true;
    }

    /// <summary>仅解析空查询、纯难度词或精确歌名/别名/ID（含难度前后缀剥离）；未命中返回 null。</summary>
    public static (List<TSong> Songs, int LevelIndex, bool Random)? ResolveExactSongQuery<TSong>(
        SongDb<TSong> songs,
        string input,
        Func<string, int?> difficulty,
        Func<ReadOnlyMemory<char>, (int Level, ReadOnlyMemory<char> Remaining)?> stripAffix)
        where TSong : Song
    {
        var query = input.Trim();
        if (query.Length == 0) return ([], 3, true);

        var exact = songs.SearchSongExact(query.AsMemory());
        if (exact.Count > 0) return (exact, 3, false);
        if (difficulty(query) is { } levelIndex) return ([], levelIndex, true);

        var affix = stripAffix(query.AsMemory());
        if (affix is { } parsed)
        {
            exact = songs.SearchSongExact(parsed.Remaining);
            if (exact.Count > 0) return (exact, parsed.Level, false);
        }

        return null;
    }

    /// <summary>仅执行模糊搜歌（整串优先，再回落剥离难度前后缀后的模糊搜歌）。</summary>
    public static (List<TSong> Songs, int LevelIndex) ResolveFuzzySongQuery<TSong>(
        SongDb<TSong> songs,
        string input,
        Func<ReadOnlyMemory<char>, (int Level, ReadOnlyMemory<char> Remaining)?> stripAffix)
        where TSong : Song
    {
        var query = input.Trim();
        if (query.Length == 0) return ([], 3);

        var fuzzy = songs.SearchSong(query.AsMemory());
        if (fuzzy.Count > 0) return (fuzzy, 3);

        var affix = stripAffix(query.AsMemory());
        return affix is { } fallback
            ? (songs.SearchSong(fallback.Remaining), fallback.Level)
            : ([], 3);
    }

    public static (List<TSong> Songs, int LevelIndex, bool Random) ResolveSongQuery<TSong>(
        SongDb<TSong> songs,
        string input,
        Func<string, int?> difficulty,
        Func<ReadOnlyMemory<char>, (int Level, ReadOnlyMemory<char> Remaining)?> stripAffix)
        where TSong : Song
    {
        if (ResolveExactSongQuery(songs, input, difficulty, stripAffix) is { } exact)
            return exact;

        var (fuzzy, level) = ResolveFuzzySongQuery(songs, input, stripAffix);
        return (fuzzy, level, false);
    }

    /// <summary>解析 `N [难度/范围]`；数量无效或范围为空/无法解析时已回复原因。</summary>
    public static VersusRandomSelection<TChart>? ParseRandom<TChart>(
        Message message,
        string usage,
        int maxCount,
        Func<string, int?> difficulty,
        Func<int, IReadOnlyList<TChart>> levelCharts,
        Func<string, (VersusScopeSelection<TChart>? Scope, string? Error)> parseScope,
        Func<string, string> invalidQuery)
    {
        var command = message.Command.Trim().ToString();
        var digits = command.TakeWhile(char.IsAsciiDigit).Count();
        if (!int.TryParse(command[..digits], out var count) || count < 1 || count > maxCount)
        {
            message.Reply($"N 须为 1～{maxCount} 的整数，用法：{usage}");
            return null;
        }

        var query = command[digits..].Trim();
        if (query.Length == 0) return new(count, query, levelCharts(3));
        if (difficulty(query) is { } levelIndex) return new(count, query, levelCharts(levelIndex));
        if (parseScope(query).Scope is { } scope)
        {
            if (scope.Charts.Count == 0)
            {
                message.Reply($"没有找到 {query} 对应的谱面");
                return null;
            }

            return new(count, query, scope.Charts);
        }

        message.Reply(invalidQuery(query));
        return null;
    }

    /// <summary>解析批量范围，并在获取玩家成绩前拒绝没有谱面的范围。</summary>
    public static VersusBatchSelection<TChart>? ParseBatch<TChart>(
        Message message,
        Func<string, (VersusScopeSelection<TChart>? Scope, string? Error)> parseScope)
    {
        var query = message.Command.Trim().ToString();
        var (scope, error) = parseScope(query);
        if (scope is null)
        {
            message.Reply(error!);
            return null;
        }
        if (scope.Charts.Count == 0)
        {
            message.Reply($"没有找到 {query} 对应的谱面");
            return null;
        }

        return new(query, scope.SortLabel, scope.Charts);
    }
}
