using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Marisa.BotDriver.DI.Message;
using Marisa.Configuration;
using Marisa.Database;
using Marisa.Plugin.Shared.Dialog;
using Marisa.Plugin.Shared.DivingFish;
using Marisa.Plugin.Shared.Lxns;
using Marisa.Plugin.Shared.Interface;
using MaiBattleChart = (double Constant, int LevelIdx, Marisa.Plugin.Shared.MaiMaiDx.MaiMaiSong Song);
using Marisa.Plugin.Shared.MaiMaiDx;
using Marisa.Plugin.Shared.MaiMaiDx.DataFetcher;
using Marisa.Plugin.Shared.Versus;
using Marisa.Plugin.Shared.Util.Cacheable;
using Marisa.Plugin.Shared.Util.SongDb;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Marisa.Plugin.MaiMaiDx;

public partial class MaiMaiDx
{
    private IReadOnlyDictionary<long, Ma2SongIdentity> IndexSongIdentities() =>
        SongDb.SongList.GroupBy(s => s.Id).Where(g => g.Count() == 1).Select(g => g.Single())
            .ToDictionary(s => s.Id, s => new Ma2SongIdentity(s.Title, s.Type?.ToUpperInvariant() switch
            {
                "SD" => "SD", "DX" => "DX", _ => "unknown"
            }, s.Version, [.. s.Constants]));

    internal static string ChartSide(ChartKey key) => key.Side switch
    {
        BuddySide.Left => "L", BuddySide.Right => "R", BuddySide.Solo => "solo", _ => "unknown"
    };

    private async Task<MessageChain> RenderBest(DxRating b50, string? theme = null)
    {
        foreach (var score in b50.OldScores.Concat(b50.NewScores))
        {
            var song = SongDb.GetSongById(score.Id);
            score.MaxDx = song != null && score.LevelIdx < song.Charts.Count ? song.Charts[score.LevelIdx].Notes.Sum() * 3 : 0;
        }

        return MessageChain.FromImageB64(await MaiMaiDraw.DrawBestScores(b50, theme));
    }

    private const int MaxVersusRandomCount = MaiVersusBatch.DefaultPageSize;

    private VersusBattle? _battle;

    VersusBattle ICanBattleWithOthers.Battle => _battle ??= new VersusBattle<SongScore, MaiBattleChart>
    {
        CommandPrefix = "mai",
        MatchScope = query => ParseVersusScopeQuery(query).Scope is not null,
        MatchCompactScope = query => PlateData.TryParseScope(query, out _, out _),
        IsExactSong = query => SongDb.SearchSongExact(query.AsMemory()).Count > 0,
        ResolvePlayer = ResolveBattlePlayer,
        IsOpponentBindingError = IsOpponentBindingError,
        SelectSingle = SelectVersusSingle,
        ParseRandom = (message, usage) => VersusQueries.ParseRandom(message, usage, MaxVersusRandomCount,
            DifficultyOf, VersusLevelCharts, ParseVersusScopeQuery,
            query => $"无法解析难度或完成表范围：{query}"),
        ParseBatch = message => VersusQueries.ParseBatch(message, ParseVersusScopeQuery),
        ChartKey = chart => (chart.Song.Id, chart.LevelIdx),
        VersionOf = charts => VersusVersion(charts),
        ReplySingle = ReplyVersusSingle,
        ReplyBatch = ReplyVersusBatch,
        OpenRoom = OpenVersusRoom
    };

    private (VersusPlayerBinding<SongScore>? Player, string? Error) ResolveBattlePlayer(Message message, long qq)
    {
        var (player, error) = ResolveVersusPlayer(message, qq);
        return player is null ? (null, error) : (new(qq, () => FetchBattleData(player)), null);
    }

    private static async Task<VersusFetchResult<SongScore>> FetchBattleData(ResolvedPlayer player)
    {
        try
        {
            var (nickname, scores) = await player.Fetcher.GetScores(player);
            return new(new VersusPlayer<SongScore>(player.Qq, nickname ?? $"QQ {player.Qq}", scores), null);
        }
        catch (HttpRequestException e)
        {
            return new(null, UserFriendlyErrorFormatter.Format(e, "mai"));
        }
    }

    private async Task<VersusSingleSelection<MaiBattleChart>?> SelectVersusSingle(Message message)
    {
        var query = message.Command.Trim().ToString();

        // 1 & 2. 空查询 / 纯难度词 -> 随机单曲；精确 ID / 歌名 / 别名（含难度前后缀剥离）-> 单曲对战
        if (VersusQueries.ResolveExactSongQuery(SongDb, query, DifficultyOf, StripBattleDifficulty) is { } exact)
        {
            if (exact.Random)
            {
                var levelName = MaiMaiSong.LevelNameZh[exact.LevelIndex];
                return new(VersusLevelCharts(exact.LevelIndex), true,
                    exact.LevelIndex == 3 ? "随机单曲" : $"随机单曲（{levelName}谱）", string.Empty);
            }

            return await SelectVersusSingleSong(message, exact.Songs, exact.LevelIndex);
        }

        // 3. 无歧义裸范围（显式区域，或匹配 ≥2 首歌曲的精确曲师/曲师别名）优先于模糊搜歌
        if (TrySelectBareScopeBeforeFuzzy(message, query, out var bareSelection))
            return bareSelection;

        // 4. 模糊搜歌（整串优先，再剥离难度前后缀）-> 单曲对战
        var (fuzzySongs, fuzzyLevel) = VersusQueries.ResolveFuzzySongQuery(SongDb, query, StripBattleDifficulty);
        if (fuzzySongs.Count > 0)
            return await SelectVersusSingleSong(message, fuzzySongs, fuzzyLevel);

        // 5. 搜歌无结果时回落通用范围解析（单曲曲师、部分曲师名、谱师、多版本、复合条件如 "t+pazolite 紫谱" 等）
        if (ParseVersusScopeQuery(query).Scope is { } fallbackScope)
        {
            if (fallbackScope.Charts.Count == 0)
            {
                message.Reply($"没有找到 {query} 对应的谱面");
                return null;
            }
            return new(fallbackScope.Charts, false, query, VersusVersion(fallbackScope.Charts), fallbackScope.SortLabel);
        }

        _ = await SongDb.MultiPageSelectResult([], message, false, true);
        return null;
    }

    private async Task<VersusSingleSelection<MaiBattleChart>?> SelectVersusSingleSong(
        Message message, List<MaiMaiSong> songs, int level)
    {
        var song = await SongDb.MultiPageSelectResult(songs, message, false, true);
        if (song is null) return null;

        var levelName = MaiMaiSong.LevelNameZh[level];
        if (level >= song.Levels.Count)
        {
            message.Reply($"该歌曲没有{levelName}谱");
            return null;
        }
        return new([(song.Constants[level], level, song)], false, $"{song.Title}（{levelName}谱）", song.Version);
    }

    private bool TrySelectBareScopeBeforeFuzzy(
        Message message, string query, out VersusSingleSelection<MaiBattleChart>? selection)
    {
        selection = null;
        var (_, artists) = ChartersAndArtists();
        if (!TryMatchBareScopeTarget(query, artists, out var isArea, out var target))
            return false;

        var (scope, _) = ParseVersusScopeQuery(query);
        if (scope is null) return false;

        if (!isArea)
        {
            var baseScope = target == query ? scope : ParseVersusScopeQuery(target).Scope;
            var distinctSongs = baseScope?.Charts.Select(c => c.Song.Id).Distinct().Count() ?? 0;
            // 含正则元字符的精确曲师（如 P*Light）即便仅 1 首也优先命中曲师，防止落入模糊搜索被 UserRegex 误匹 *Light* 歌曲。
            var hasRegexMeta = target.IndexOfAny(['*', '+', '?', '(', ')', '[', ']']) >= 0;
            if (distinctSongs < 2 && !(distinctSongs == 1 && hasRegexMeta))
                return false;
        }

        if (scope.Charts.Count == 0)
        {
            message.Reply($"没有找到 {query} 对应的谱面");
            return true;
        }

        selection = new(scope.Charts, false, query, VersusVersion(scope.Charts), scope.SortLabel);
        return true;
    }

    private static bool TryMatchBareScopeTarget(
        string query, IReadOnlyCollection<string> artists, out bool isArea, out string target)
    {
        if (PlateData.TryMatchAreaOnly(query, out _))
        {
            isArea = true;
            target = query;
            return true;
        }

        if (PlateData.TryMatchExactArtistOrAlias(query, artists, out _))
        {
            isArea = false;
            target = query;
            return true;
        }

        if (TryStripExplicitDifficultyAffix(query, out var remaining))
        {
            if (PlateData.TryMatchAreaOnly(remaining, out _))
            {
                isArea = true;
                target = remaining;
                return true;
            }

            if (PlateData.TryMatchExactArtistOrAlias(remaining, artists, out _))
            {
                isArea = false;
                target = remaining;
                return true;
            }
        }

        isArea = false;
        target = string.Empty;
        return false;
    }

    /// <summary>仅剥离显式难度别名（不含单字色名，避免与「白」「紫」等版本代字歧义）。</summary>
    private static bool TryStripExplicitDifficultyAffix(string input, out string remaining)
    {
        remaining = string.Empty;
        if (PlateData.DifficultyAliasMap.ContainsKey(input)) return false;

        foreach (var token in PlateData.DifficultyAliasMap.Keys.OrderByDescending(k => k.Length))
        {
            if (input.Length <= token.Length) continue;
            var needBoundary = token.Any(char.IsAsciiLetter);

            if (input.StartsWith(token, StringComparison.OrdinalIgnoreCase)
                && !(needBoundary && char.IsAsciiLetter(input[token.Length])))
            {
                var rest = input[token.Length..].Trim();
                if (rest.Length > 0)
                {
                    remaining = rest;
                    return true;
                }
            }

            if (input.EndsWith(token, StringComparison.OrdinalIgnoreCase)
                && !(needBoundary && char.IsAsciiLetter(input[input.Length - token.Length - 1])))
            {
                var rest = input[..^token.Length].Trim();
                if (rest.Length > 0)
                {
                    remaining = rest;
                    return true;
                }
            }
        }

        return false;
    }

    private async Task ReplyVersusSingle(Message message, MaiBattleChart chart,
        VersusPlayer<SongScore> self, VersusPlayer<SongScore> opponent)
    {
        var song = chart.Song;
        var levelIdx = chart.LevelIdx;
        var selfScore = self.Scores.GetValueOrDefault((song.Id, levelIdx));
        var opponentScore = opponent.Scores.GetValueOrDefault((song.Id, levelIdx));
        var winnerIndex = VersusRules.Compare(selfScore?.Achievement, opponentScore?.Achievement) switch
        {
            "left" => 0,
            "right" => 1,
            _ => -1
        };
        var context = new WebContext(new
        {
            versus = new
            {
                Song = new { song.Id, song.Title, song.Type, song.Info.Artist, song.Info.Genre, song.Info.Bpm, song.Info.From, song.Info.IsNew },
                LevelIndex = levelIdx,
                Level = song.Levels[levelIdx],
                Constant = song.Constants[levelIdx],
                MaxDx = song.Charts[levelIdx].Notes.Sum() * 3,
                Players = new[]
                {
                    new { Nickname = self.Name, Played = selfScore != null, Score = ProjectScore(selfScore) },
                    new { Nickname = opponent.Name, Played = opponentScore != null, Score = ProjectScore(opponentScore) }
                },
                WinnerIndex = winnerIndex
            }
        });
        var img = await WebApi.MaiMaiVersus(context.Id);
        var sentId = await message.ReplyWithIdAsync(MessageChain.FromImageB64(img));
        RecordVersusSingleSnapshot(message, sentId, song, levelIdx, self, opponent, selfScore, opponentScore, winnerIndex);
        return;

        object? ProjectScore(SongScore? score) => score == null ? null : new
        {
            score.Achievement,
            Rank = SongScore.CalcRank(score.Achievement),
            Rating = song.Ra(levelIdx, score.Achievement, score.Fc),
            score.DxScore,
            score.Fc,
            score.Fs
        };
    }

    private async Task ReplyVersusBatch(Message message, string title, string version, string sort,
        IReadOnlyList<MaiBattleChart> charts, VersusPlayer<SongScore> self, VersusPlayer<SongScore> opponent)
    {
        var batch = new MaiVersusBatch(title, version, sort, charts,
            new MaiVersusBatch.Player(self.Name, self.Scores), new MaiVersusBatch.Player(opponent.Name, opponent.Scores));
        await ReplyPagesWithCallback(message, batch.PageCount, page => MaiMaiDraw.DrawVersusBatch(batch, page),
            onSent: sentId => RecordVersusBatchSnapshot(message, sentId, batch, self.Qq));
    }

    private static (List<MaiMaiSong> Songs, int LevelIndex, bool Random)
        ResolveVersusQuery(SongDb<MaiMaiSong> songs, string input) =>
        VersusQueries.ResolveSongQuery(songs, input, DifficultyOf, StripBattleDifficulty);

    private static int? DifficultyOf(string query) =>
        PlateData.DifficultyAliasMap.TryGetValue(query, out var level) ? level : null;

    private static (int Level, ReadOnlyMemory<char> Remaining)? StripBattleDifficulty(ReadOnlyMemory<char> input) =>
        PlateData.TryStripDifficultyAffix(input, out var level, out var rest) ? (level, rest) : null;

    private (VersusScopeSelection<MaiBattleChart>? Scope, string? Error) ParseVersusScopeQuery(string query)
    {
        var (charters, artists) = ChartersAndArtists();
        if (!PlateData.TryParseScope(query, charters, artists, out var scope, out _))
            return (null, $"无法解析完成表范围：{query}");
        var charts = PlateData.SelectScopeCharts(scope, SongDb.SongList);
        var sortLabel = scope.Selectors.Any(x => x is PlateData.Selector.Constant or PlateData.Selector.ConstantRange)
            ? "歌曲 ID 升序" : "定数降序";
        return (new(charts, sortLabel), null);
    }

    private async Task ReplyPages(Message message, int pageCount, Func<int, Task<string>> render)
    {
        var firstPage = await render(1);
        message.Reply(MessageChain.FromImageB64(firstPage));
        if (pageCount == 1) return;

        var key = (message.GroupInfo?.Id, message.Sender.Id);
        if (!DialogManager.TryAddDialog(key, HandlePage, this)) return;

        async Task<MarisaPluginTaskState> HandlePage(Message next)
        {
            if (!next.IsPlainText()) return MarisaPluginTaskState.Canceled;

            var command = next.Command.Trim().ToString();
            if (command.Length < 2 || command[0] is not ('p' or 'P') ||
                !int.TryParse(command[1..], out var page) || page < 1 || page > pageCount)
            {
                return MarisaPluginTaskState.Canceled;
            }

            var image = page == 1 ? firstPage : await render(page);
            next.Reply(MessageChain.FromImageB64(image));
            return MarisaPluginTaskState.ToBeContinued;
        }
    }

    private Task ReplyPagesWithCallback(Message message, int pageCount, Func<int, Task<string>> render, Action<long>? onSent) =>
        VersusPaging.ReplyPages(this, message, pageCount, render, onSent);

    private List<(double Constant, int LevelIdx, MaiMaiSong Song)> VersusLevelCharts(int levelIdx) =>
        SongDb.SongList
            .Where(song => song.Id < 100000 && song.Levels.Count > levelIdx && song.Constants.Count > levelIdx && song.Charts.Count > levelIdx)
            .Select(song => (song.Constants[levelIdx], levelIdx, song))
            .ToList();

    /// <summary>范围内只有一个版本时返回该版本，卡片据此显示版本 logo。</summary>
    private static string VersusVersion(IEnumerable<(double Constant, int LevelIdx, MaiMaiSong Song)> charts)
    {
        var versions = charts.Select(x => x.Song.Version).Distinct().Take(2).ToArray();
        return versions.Length == 1 ? versions[0] : string.Empty;
    }

    private void OpenVersusRoom(Message message, (long[] Joined, long[] Unbound) members,
        VersusRoomPlan<MaiBattleChart> plan, VersusRoomPresentation presentation)
    {
        VersusRoomSession.OpenRendered<SongScore, MaiBattleChart, MaiVersusMulti>(
            this, message, members, plan,
            chart => (chart.Song.Id, chart.LevelIdx), chart => chart.Constant, ResolveBattlePlayer,
            (charts, players) => new MaiVersusMulti(plan.Title, presentation.Version, charts,
                players.Select(p => new MaiVersusMulti.Player(p.Qq, p.Name, p.Scores)).ToArray()),
            result => result.ForRoom(),
            (result, round, standings) => MaiMaiDraw.DrawVersusMulti(result, round, ProjectStandings(standings)),
            (result, page, round, standings) => MaiMaiDraw.DrawVersusMultiBatch(result, page, round, ProjectStandings(standings)),
            result => result.PageCount, presentation.View,
            onRoundSent: (next, result, round, standings, sentId) =>
                RecordVersusMultiSnapshot(next, sentId, result, round, standings));
        return;

        static IReadOnlyList<MaiVersusMulti.Standing> ProjectStandings(IReadOnlyList<VersusStanding> standings) =>
            standings.Select(s => new MaiVersusMulti.Standing(s.Name, s.Wins, s.Matchups, s.Rounds, s.Left)).ToArray();
    }

    private static string DeviceBindingLabel(long qq)
    {
        var value = qq.ToString();
        return value.Length > 4 ? $"QQ {value[..2]}****{value[^2..]}" : $"QQ {value}";
    }

    private string[]? _versions;

    private string[] Versions => _versions ??= BuildVersionList(SongDb.SongList);

    private void ResetCaches()
    {
        _versions = null;
        ResetCurveDataHash();
    }

    private static string[] BuildVersionList(IReadOnlyList<MaiMaiSong> songs)
    {
        return VersionOrderHelper.BuildVersionList(songs, song => song.Version, song => song.Id);
    }

    private static string[]? ResolveSummaryVersions(string input, IReadOnlyList<string> versions)
    {
        var key = input.Trim();
        var direct = versions.FirstOrDefault(v => PlateData.VersionMatches(key, v));
        if (direct != null) return [direct];

        if (!PlateData.PlateVersionMap.TryGetValue(key, out var mapped))
        {
            return null;
        }

        var selected = mapped
            .Select(version => versions.FirstOrDefault(v => PlateData.VersionMatches(version, v)))
            .OfType<string>()
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        return selected.Length == 0 ? null : selected;
    }

    private static IReadOnlyList<(double Constant, int LevelIdx, MaiMaiSong Song)> SelectVersionSummaryCharts(
        IReadOnlyList<MaiMaiSong> songs, IReadOnlyCollection<string> versions)
    {
        return songs
            .Where(song => versions.Contains(song.Version, StringComparer.OrdinalIgnoreCase))
            .SelectMany(song => song.Constants.Select((constant, i) => (Constant: constant, LevelIdx: i, Song: song)))
            .Where(chart => chart.LevelIdx == 3)
            .OrderByDescending(chart => chart.Constant)
            .ToArray();
    }

    #region 等级/定数解析

    /// <summary>严格解析等级（纯数字可带尾加号，禁符号/空白/前导零；加号等级最高 14+），
    /// 输出规范串。宽松的 int.TryParse 会放行 "+13"/"013"/"13 +" 这类写法。</summary>
    private static bool TryParseLevel(string value, out string level)
    {
        level = "";
        var plus = value.EndsWith('+');
        var core = plus ? value[..^1] : value;

        if (core.Length is 0 or > 2 || !core.All(char.IsAsciiDigit) || core[0] == '0') return false;

        var lv = int.Parse(core);
        if (lv < 1 || lv > (plus ? 14 : 15)) return false;

        level = plus ? $"{lv}+" : $"{lv}";
        return true;
    }

    /// <summary>严格解析定数（X 或 X.X，一位小数，禁符号/千分位/NaN）。宽松的 double.TryParse
    /// 会放行 "NaN"（穿过范围比较）、"14.75"（被格式化静默取整）、zh-CN 下的 "1,4"（千分位）。</summary>
    private static bool TryParseConstant(string value, out double constant)
    {
        constant = 0;
        var dot = value.IndexOf('.');
        var ip  = dot < 0 ? value : value[..dot];
        var fp  = dot < 0 ? "0" : value[(dot + 1)..];

        if (ip.Length is 0 or > 2 || !ip.All(char.IsAsciiDigit) || ip[0] == '0') return false;
        if (fp.Length != 1 || !char.IsAsciiDigit(fp[0])) return false;

        constant = int.Parse(ip) + (fp[0] - '0') / 10.0;
        return constant is >= 1 and <= 15;
    }

    /// <summary>难度曲线数据的版本哈希：直接读取本地 difficulty_curves.json，支持 Reset 热刷新。</summary>
    private static Lazy<string> _curveDataHash = CreateCurveDataHashLazy();

    private static Lazy<string> CreateCurveDataHashLazy() =>
        new(() => RecommendationDifficultyCatalog.ComputeLocalDataHash(), LazyThreadSafetyMode.ExecutionAndPublication);

    private static string CurveDataHashValue => Volatile.Read(ref _curveDataHash).Value;

    internal static void ResetCurveDataHash() => Volatile.Write(ref _curveDataHash, CreateCurveDataHashLazy());

    #endregion

    #region value analysis

    private static bool TryParseValueAnalysisCommand(
        ReadOnlyMemory<char> command,
        out MaiValueAnalysisMode mode,
        out MaiValueAnalysisFilter filter)
    {
        mode = default;
        filter = MaiValueAnalysisFilter.Empty;
        var input = command.ToString().Trim();

        const string goldSuffix = "含金量分析";
        const string waterLongSuffix = "含水量分析";
        const string waterSuffix = "水分分析";
        string filterToken;
        if (input.EndsWith(goldSuffix, StringComparison.OrdinalIgnoreCase))
        {
            mode        = MaiValueAnalysisMode.Gold;
            filterToken = input[..^goldSuffix.Length].Trim();
        }
        else if (input.EndsWith(waterLongSuffix, StringComparison.OrdinalIgnoreCase))
        {
            mode        = MaiValueAnalysisMode.Water;
            filterToken = input[..^waterLongSuffix.Length].Trim();
        }
        else if (input.EndsWith(waterSuffix, StringComparison.OrdinalIgnoreCase))
        {
            mode        = MaiValueAnalysisMode.Water;
            filterToken = input[..^waterSuffix.Length].Trim();
        }
        else
        {
            return false;
        }

        return filterToken.Length == 0 || MaiValueAnalysisFilters.TryParse(filterToken, out filter);
    }

    private static bool FilteredValueAnalysisTrigger(Message message, IServiceProvider _serviceProvider)
    {
        return TryParseValueAnalysisCommand(message.Command, out _, out var filter) && !filter.IsEmpty;
    }

    private async Task<MarisaPluginTaskState> ValueAnalysis(
        Message message,
        MaiValueAnalysisMode mode,
        MaiValueAnalysisFilter filter)
    {
        var player  = ResolvePlayer(message);
        var rating  = await player.Fetcher.GetRating(player);
        var engine  = new MaiValueAnalysisEngine(SongDb.SongList);
        IReadOnlyList<SongScore> scores;
        string scope;
        if (filter.IsEmpty)
        {
            scores = rating.OldScores.Concat(rating.NewScores).ToList();
            scope  = "B50";
        }
        else
        {
            scores = engine.FilterScores((await player.Fetcher.GetScores(player)).Scores.Values, filter);
            scope  = MaiValueAnalysisFilters.Scope(filter);
        }

        if (scores.Count == 0)
        {
            message.Reply(filter.IsEmpty ? "当前 B50 中没有可分析的成绩" : "没有符合筛选条件的成绩");
            return MarisaPluginTaskState.CompletedTask;
        }

        var fallback = engine.RequiresFallback(scores)
            ? await DivingFishChartStatsProvider.Default.GetAsync()
            : DivingFishChartStatsCatalog.Empty;
        var data = engine.Build(
            rating.Nickname,
            rating.Rating,
            scope,
            scores,
            mode,
            fallback);

        if (data.AnalyzedCount == 0)
        {
            message.Reply("这些成绩目前都没有可用的拟合定数");
            return MarisaPluginTaskState.CompletedTask;
        }

        var context = new WebContext(new { analysis = data });
        var img = await WebApi.MaiMaiValueAnalysis(context.Id);
        var sentId = await message.ReplyWithIdAsync(MessageChain.FromImageB64(img));
        RecordValueAnalysisSnapshot(message, sentId, player, data);
        return MarisaPluginTaskState.CompletedTask;
    }

    #endregion

    #region 条件 b50

    private (List<string> Charters, List<string> Artists) ChartersAndArtists() =>
    (
        SongDb.SongList
            .SelectMany(s => s.Charters)
            .Where(c => !string.IsNullOrWhiteSpace(c) && c != "-" && c != "N/A")
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList(),
        SongDb.SongList
            .Select(s => s.Info.Artist)
            .Where(a => !string.IsNullOrWhiteSpace(a))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList()
    );

    private bool TryParseFilteredBest(ReadOnlyMemory<char> command, [NotNullWhen(true)] out PlateData.Query? query)
    {
        query = null;
        var trimmed = command.Trim().ToString();
        if (trimmed.StartsWith("真绝赞", StringComparison.OrdinalIgnoreCase)) return false;
        if (!command.EndsWith(PlateData.BestCommandSuffix)) return false;

        var (charters, artists) = ChartersAndArtists();
        return PlateData.TryParseBest(command.ToString(), charters, artists, out query);
    }

    private static bool B50ThemeTrigger(Message message, IServiceProvider _)
    {
        var text = message.Command.Trim().ToString();
        if (text.StartsWith("背景", StringComparison.Ordinal)) return true;
        if (text.StartsWith("bg", StringComparison.OrdinalIgnoreCase))
        {
            return text.Length == 2 || char.IsWhiteSpace(text[2]);
        }

        return false;
    }

    private bool FilteredBestTrigger(Message message, IServiceProvider _serviceProvider) =>
        TryParseFilteredBest(message.Command, out _);

    private bool SyncTrigger(Message message, IServiceProvider _)
    {
        RegisterActiveInstance();
        CurrentSyncPlugin.Value = this;
        return message.MessageChain!.Messages.All(m => m.Type is MessageDataType.Text or MessageDataType.Id or MessageDataType.Image);
    }

    private static DxRating BuildFilteredBest(
        PlateData.Query query,
        IReadOnlyList<(double Constant, int LevelIdx, MaiMaiSong Song)> charts,
        Dictionary<(long Id, int LevelIdx), SongScore> scores,
        string? nickname,
        string title)
    {
        var reached = charts
            .Where(chart => scores.TryGetValue((chart.Song.Id, chart.LevelIdx), out var score) && Reached(score, chart.Song, chart.LevelIdx))
            .Select(chart => (chart.Song.Info.IsNew, Score: scores[(chart.Song.Id, chart.LevelIdx)]))
            .ToList();
        var merged = charts.All(chart => chart.Song.Info.IsNew) || charts.All(chart => !chart.Song.Info.IsNew);

        return new DxRating
        {
            Nickname  = nickname!,
            Title     = title,
            Merged    = merged,
            OldScores = merged
                ? Top(reached, DivingFishDataFetcher.OldScoreLimit + DivingFishDataFetcher.NewScoreLimit)
                : Top(reached.Where(x => !x.IsNew), DivingFishDataFetcher.OldScoreLimit),
            NewScores = merged ? [] : Top(reached.Where(x => x.IsNew), DivingFishDataFetcher.NewScoreLimit)
        };

        bool Reached(SongScore score, MaiMaiSong song, int levelIdx) => query.Threshold.Dim == PlateData.Dimension.DxScore
            ? levelIdx < song.Charts.Count
              && PlateData.DxScoreStar(score.DxScore, song.Charts[levelIdx].Notes.Sum() * 3) >= query.Threshold.Level
            : PlateData.LevelOf(query.Threshold.Dim, score) >= query.Threshold.Level;

        static List<SongScore> Top(IEnumerable<(bool IsNew, SongScore Score)> source, int limit) => source
            .Select(x => x.Score)
            .OrderByDescending(score => score.Rating)
            .ThenByDescending(score => score.Id)
            .Take(limit)
            .ToList();
    }

    #endregion

    #region 课题

    private static readonly System.Text.RegularExpressions.Regex KadaiCommandRegex = new(
        @"^\s*(SSS\+|SSS|AP\+|AP|五星)\s*课题(.*)$",
        System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.Singleline,
        TimeSpan.FromSeconds(1));

    internal sealed record KadaiView(
        KadaiGoal Goal,
        string Filter,
        IReadOnlyList<(long Id, int LevelIdx)> Charts,
        IReadOnlyList<(long Id, int LevelIdx)> Recent,
        long AssignerId,
        string AssignerName,
        DateTimeOffset CreatedAt);

    private bool KadaiTrigger(Message message, IServiceProvider _serviceProvider) => TryParseKadaiCommand(message.Command, out _, out _);

    private static bool TryParseKadaiCommand(ReadOnlyMemory<char> command, out KadaiGoal goal, out string filter)
    {
        goal   = default;
        filter = string.Empty;

        var match = KadaiCommandRegex.Match(command.ToString());
        if (!match.Success || !KadaiGoals.TryParse(match.Groups[1].Value, out goal)) return false;

        filter = match.Groups[2].Value.Trim();
        return true;
    }

    private static List<KadaiView> LoadKadai(long qq)
    {
        using var realm = BotDbContext.OpenRealm();

        return realm.All<Marisa.Database.Entity.Plugin.MaiMaiDx.MaiMaiDxKadai>().Where(x => x.UId == qq).ToList()
            .Where(x => KadaiGoals.TryParse(x.Goal, out _))
            .Select(x =>
            {
                KadaiGoals.TryParse(x.Goal, out var goal);
                return new KadaiView(goal, x.Filter, ParseCharts(x.Charts), ParseCharts(x.Recent), x.AssignerId, x.AssignerName, x.CreatedAt);
            })
            .OrderBy(x => x.Goal)
            .ToList();

        static List<(long, int)> ParseCharts(string text) => text
            .Split(',', StringSplitOptions.RemoveEmptyEntries)
            .Select(x => x.Split(':'))
            .Select(x => (long.Parse(x[0]), int.Parse(x[1])))
            .ToList();
    }

    private static KadaiView SaveKadai(
        long qq, KadaiGoal goal, string filter, IEnumerable<KadaiPicker.Chart> charts,
        IReadOnlyList<(long Id, int LevelIdx)> recent, long assignerId, string assignerName)
    {
        var view = new KadaiView(goal, filter, charts.Select(c => (c.SongId, c.LevelIdx)).ToList(), recent, assignerId, assignerName, DateTimeOffset.Now);
        var goalName = goal.Name();

        using var realm = BotDbContext.OpenRealm();
        realm.Write(() =>
        {
            var row = realm.All<Marisa.Database.Entity.Plugin.MaiMaiDx.MaiMaiDxKadai>().FirstOrDefault(x => x.UId == qq && x.Goal == goalName)
                   ?? realm.AddWithAutoId(new Marisa.Database.Entity.Plugin.MaiMaiDx.MaiMaiDxKadai { UId = qq, Goal = goalName });

            row.Filter       = filter;
            row.Charts       = string.Join(',', view.Charts.Select(c => $"{c.Id}:{c.LevelIdx}"));
            row.Recent       = string.Join(',', view.Recent.Select(c => $"{c.Id}:{c.LevelIdx}"));
            row.AssignerId   = assignerId;
            row.AssignerName = assignerName;
            row.CreatedAt    = view.CreatedAt;
        });

        return view;
    }

    private bool KadaiFinished(KadaiView row, Dictionary<(long Id, int LevelIdx), SongScore> scores) => row.Charts.All(c =>
        SongDb.GetSongById(c.Id) is { } song && c.LevelIdx < song.Charts.Count &&
        row.Goal.Reached(scores.GetValueOrDefault(c), song.Charts[c.LevelIdx].Notes.Sum() * 3));

    /// <summary>按玩家已达成的谱面出三首课题；filter 只限定出题范围，玩家水平按全部成绩算。</summary>
    private async Task<(string? Nickname, Dictionary<(long Id, int LevelIdx), SongScore> Scores, KadaiPicker.Result? Result, string? Error)>
        PickKadai(ResolvedPlayer player, KadaiGoal goal, string filter, IReadOnlySet<(long, int)> exclude)
    {
        var songs = SongDb.SongList.Where(song => song.Id <= 100000).ToList();
        var inScope = songs.SelectMany(song => song.Constants.Select((_, levelIdx) => (Song: song, LevelIdx: levelIdx)));

        if (filter.Length > 0)
        {
            var (charters, artists) = ChartersAndArtists();
            if (!PlateData.TryParseFilter(filter, charters, artists, out var query))
            {
                return (null, [], null, $"看不懂筛选条件「{filter}」");
            }

            inScope = PlateData.SelectCharts(query, songs).Select(x => (x.Song, x.LevelIdx));
        }

        var (nickname, scores) = await player.Fetcher.GetScores(player);
        var fitted  = await DivingFishChartStatsProvider.Default.GetAsync();
        var catalog = KadaiDifficultyCatalog.Default;
        var rating  = BestRating();

        var rated = songs
            .SelectMany(song => song.Constants.Select((constant, levelIdx) => (Song: song, LevelIdx: levelIdx, Constant: constant)))
            .Select(x => (x.Constant, Score: scores.GetValueOrDefault((x.Song.Id, x.LevelIdx)), Difficulty: Difficulty(x.Song, x.LevelIdx),
                Reached: goal.Reached(scores.GetValueOrDefault((x.Song.Id, x.LevelIdx)), MaxDx(x.Song, x.LevelIdx))))
            .Where(x => x.Difficulty.HasValue)
            .ToList();
        var reached = rated.Where(x => x.Reached).Select(x => x.Difficulty!.Value).ToList();
        var cap = KadaiPicker.ConstantCap(rated.Where(x => x.Score != null).Select(x => (x.Constant, x.Reached)));

        var candidates = inScope
            .Where(x => !exclude.Contains((x.Song.Id, x.LevelIdx)))
            .Where(x => cap == null || KadaiPicker.Bucket(x.Song.Constants[x.LevelIdx]) is var b && b <= cap && b >= cap - KadaiPicker.FloorBelowCap)
            .Select(x => (x.Song, x.LevelIdx, Score: scores.GetValueOrDefault((x.Song.Id, x.LevelIdx))))
            .Where(x => !goal.Reached(x.Score, MaxDx(x.Song, x.LevelIdx)))
            .Select(x => Difficulty(x.Song, x.LevelIdx) is { } d
                ? new KadaiPicker.Chart(x.Song.Id, x.LevelIdx, d, catalog.RateAt(x.Song.Id, x.LevelIdx, goal, rating), x.Score)
                : null)
            .OfType<KadaiPicker.Chart>()
            .ToList();

        var result = KadaiPicker.Pick(reached, candidates, Random.Shared);
        return result != null
            ? (nickname, scores, result, null)
            : (nickname, scores, null, filter.Length > 0 ? "筛选范围内未完成的谱面不足三首" : $"未{goal.Name()}的谱面不足三首");

        static long MaxDx(MaiMaiSong song, int levelIdx) => levelIdx < song.Charts.Count ? song.Charts[levelIdx].Notes.Sum() * 3 : 0;

        double? Difficulty(MaiMaiSong song, int levelIdx) =>
            catalog.TryGetDifficulty(song.Id, levelIdx, goal, song.Constants[levelIdx], fitted.TryGet(song.Id, levelIdx, out var fit) ? fit : null, out var d) ? d : null;

        int BestRating()
        {
            var rated = scores.Values
                .Where(s => s.Id <= 100000)
                .Select(s => (s.Rating, IsNew: SongDb.GetSongById(s.Id)?.Info.IsNew ?? false))
                .ToList();
            return rated.Where(x => !x.IsNew).Select(x => x.Rating).OrderDescending().Take(DivingFishDataFetcher.OldScoreLimit).Sum()
                 + rated.Where(x => x.IsNew).Select(x => x.Rating).OrderDescending().Take(DivingFishDataFetcher.NewScoreLimit).Sum();
        }
    }

    private async Task<MessageChain> RenderKadai(
        long qq, string? nickname, Dictionary<(long Id, int LevelIdx), SongScore> scores, IReadOnlyList<KadaiView> rows, bool coldStart)
    {
        var context = new WebContext(new
        {
            kadai = new
            {
                Nickname  = nickname ?? string.Empty,
                ColdStart = coldStart,
                Items = rows.Select(row => new
                {
                    Goal = row.Goal.Name(),
                    row.Filter,
                    Assigner = row.AssignerId == qq ? null : row.AssignerName,
                    row.CreatedAt,
                    Charts = row.Charts.Select(c => Chart(c.Id, c.LevelIdx, row.Goal)).OfType<object>().ToList()
                })
            }
        });

        return MessageChain.FromImageB64(await WebApi.MaiMaiKadai(context.Id));

        object? Chart(long id, int levelIdx, KadaiGoal goal)
        {
            var song = SongDb.GetSongById(id);
            if (song == null || levelIdx >= song.Levels.Count) return null;

            var score = scores.GetValueOrDefault((id, levelIdx));
            var maxDx = levelIdx < song.Charts.Count ? song.Charts[levelIdx].Notes.Sum() * 3 : 0;

            return new
            {
                song.Id, song.Title, song.Type,
                LevelIndex  = levelIdx,
                Level       = song.Levels[levelIdx],
                Constant    = song.Constants[levelIdx],
                Played      = score != null,
                Achievement = score?.Achievement,
                Rank        = score?.Rank,
                Fc          = score?.Fc,
                Fs          = score?.Fs,
                DxScore     = score?.DxScore,
                MaxDx       = maxDx,
                Done        = goal.Reached(score, maxDx),
            };
        }
    }

    #endregion

    #region recommend

    private MaiMaiRecommendationEngine CreateRecommendationEngine()
    {
        return new MaiMaiRecommendationEngine(SongDb.SongList);
    }

    #endregion

    #region data fetcher

    /// <summary>
    ///     解析查询目标：@ 优先，其次命令文本（仅当调用方允许把它当账号名时），否则发送者自己；
    ///     并按该 QQ 的本地绑定选定查分器。只查本地库，不发网络请求，fetcher 不再自己从消息里反推目标。
    /// </summary>
    private static long GetBotSelfId() =>
        long.TryParse(ConfigurationManager.TryGetConfiguration()?.OneBot?.SelfId, out var id) ? id : 0L;

    private ResolvedPlayer ResolvePlayer(Message message, bool allowUsername = false)
    {
        if (ResolvePlayerOverride is { } overrideResolver)
        {
            return overrideResolver(message, allowUsername);
        }

        var botQq = GetBotSelfId();
        var atTargets = message.EffectiveAtTargets(botQq);
        long? atQq = atTargets.Count > 0 ? atTargets[0] : null;

        // 账号名查询只有水鱼有公开接口；账号名不代表本人，一律拿不到 OAuth 票据
        if (atQq is null && allowUsername && !message.Command.IsWhiteSpace())
        {
            return new ResolvedPlayer(message.Sender.Id, message.Command.Trim().ToString(), false,
                GetDataFetcher(DataFetcherType.DivingFish));
        }

        var qq = atQq ?? message.Sender.Id;

        return new ResolvedPlayer(qq, null, qq == message.Sender.Id, GetDataFetcher(qq));
    }

    /// <summary>
    ///     vs 的一方：对手必然来自 @。要求能读到对方的完整成绩——华立不支持 vs，
    ///     水鱼/落雪都要求本地存有该 QQ 的 OAuth 授权。只查绑定表与票据表，不发网络请求。
    /// </summary>
    private (ResolvedPlayer? Player, string? Error) ResolveVersusPlayer(Message message, long qq)
    {
        var server = ServerOf(qq);

        switch (server)
        {
            // 落雪只有 OAuth 一条取数路径
            case "lxns" when LxnsTokenStore.GetToken(qq) is null:
                return (null, LxnsDataFetcher.NotBoundHint);
            case "lxns":
                return (new ResolvedPlayer(qq, null, qq == message.Sender.Id, GetDataFetcher(server)), null);

            // 水鱼：配置了 OAuth 就必须有授权；未配置时走 bot 的 dev token，不依赖用户票据
            case "DivingFish" or null when DivingFishOAuth.IsConfigured && DivingFishTokenStore.GetToken(qq, "maimai") is null:
                return (null, DivingFishDataFetcher.NotBoundHint);
            case "DivingFish" or null:
                return (new ResolvedPlayer(qq, null, qq == message.Sender.Id, GetDataFetcher(DataFetcherType.DivingFish)), null);

            // 华立等旧绑定不支持 vs（bind 早已不提供华立）
            default:
                return (null, "该查分器不支持 vs，请先发送「mai bind」改绑水鱼或落雪");
        }
    }

    /// <summary>该 QQ 绑定的查分器名；没绑定记录时为空。</summary>
    private static string? ServerOf(long qq)
    {
        using var realm = BotDbContext.OpenRealm();

        return realm.All<Marisa.Database.Entity.Plugin.MaiMaiDx.MaiMaiDxBind>()
            .FirstOrDefault(x => x.UId == qq)?.ServerName;
    }

    /// <summary>按绑定选查分器：未绑定时按水鱼处理，认不出的绑定名按华立处理（历史数据的兜底）。</summary>
    private DataFetcher GetDataFetcher(long qq)
    {
        var server = ServerOf(qq);

        return server is null ? GetDataFetcher(DataFetcherType.DivingFish) : GetDataFetcher(server);
    }

    private DataFetcher GetDataFetcher(string server) => server switch
    {
        "lxns" => GetDataFetcher(DataFetcherType.Lxns),
        "DivingFish" => GetDataFetcher(DataFetcherType.DivingFish),
        _ => GetDataFetcher(DataFetcherType.Wahlap),
    };

    /// <summary>授权类错误（对手没绑定，或票据已失效）：要 @ 对手本人，原文里已写明怎么重新绑定。</summary>
    private static bool IsOpponentBindingError(string error) =>
        error.Contains("OAuth", StringComparison.OrdinalIgnoreCase) ||
        error.Contains("未绑定", StringComparison.Ordinal) ||
        error.Contains("授权已失效", StringComparison.Ordinal) ||
        error.Contains("mai bind", StringComparison.OrdinalIgnoreCase);

    private readonly Dictionary<DataFetcherType, DataFetcher> _dataFetchers = new();

    private DataFetcher GetDataFetcher(DataFetcherType type)
    {
        if (_dataFetchers.TryGetValue(type, out var fetcher)) return fetcher;

        return _dataFetchers[type] = type switch
        {
            DataFetcherType.DivingFish => new DivingFishDataFetcher(SongDb),
            DataFetcherType.Wahlap     => new AllNetDataFetcher(SongDb),
            DataFetcherType.Lxns       => new LxnsDataFetcher(SongDb),
            _                          => throw new ArgumentOutOfRangeException(nameof(type), type, null)
        };
    }

    private enum DataFetcherType
    {
        DivingFish,
        Wahlap,
        Lxns
    }

    #endregion

    #region year summary 2026

    private sealed record YearSummarySnapshot(
        YearSummaryPlayerProfile Profile,
        YearSummaryTimeline Timeline,
        YearSummaryPlateTotals? PlateTotals,
        List<YearSummaryScoreOption> ScoreOptions,
        List<YearSummaryPlateCatalogItem> AllPlates);

    private async Task<YearSummarySnapshot> BuildYearSummarySnapshotAsync(long qq)
    {
        var server = ServerOf(qq);
        var profile = new YearSummaryPlayerProfile { Source = "manual" };
        var timeline = new YearSummaryTimeline();
        Dictionary<(long Id, int LevelIdx), SongScore>? scores = null;

        if (server == "lxns")
        {
            var (lxnsProfile, lxnsTimeline) = await LxnsYearSummaryFetcher.TryFetchForQqAsync(qq);
            if (lxnsProfile != null)
            {
                profile = lxnsProfile;
                timeline = lxnsTimeline;
            }

            try
            {
                var fetcher = GetDataFetcher(DataFetcherType.Lxns);
                var player = new ResolvedPlayer(qq, null, true, fetcher);
                var (nick, fetchedScores) = await fetcher.GetScores(player);
                scores = fetchedScores;
                if (string.IsNullOrWhiteSpace(profile.Nickname) && !string.IsNullOrWhiteSpace(nick))
                {
                    profile.Nickname = nick;
                    profile.Source = "lxns";
                }
            }
            catch
            {
            }
        }
        else
        {
            try
            {
                var fetcher = GetDataFetcher(DataFetcherType.DivingFish);
                var player = new ResolvedPlayer(qq, null, true, fetcher);
                var (nick, fetchedScores) = await fetcher.GetScores(player);
                scores = fetchedScores;
                profile.Source = "divingfish";
                profile.Nickname = nick ?? "";
            }
            catch
            {
            }
        }

        if (profile.CurrentRating <= 0 && scores is { Count: > 0 })
        {
            profile.CurrentRating = CalculateB50Rating(scores);
            timeline.EndRating ??= profile.CurrentRating > 0 ? profile.CurrentRating : null;
        }

        var localCatalog = CircleCatalogService.Default.LoadLocalIfPresent();
        var (allPlates, totals) = YearSummaryPlateCatalog.Evaluate(SongDb.SongList, scores, localCatalog?.Plates);
        var scoreOptions = BuildScoreOptions(scores);

        return new YearSummarySnapshot(
            profile,
            timeline,
            scores is { Count: > 0 } ? totals : null,
            scoreOptions,
            allPlates);

        int CalculateB50Rating(Dictionary<(long Id, int LevelIdx), SongScore> map)
        {
            var rated = map.Values
                .Where(s => s.Id <= 100000 && SongDb.SongIndexer.TryGetValue(s.Id, out _))
                .Select(s =>
                {
                    var song = SongDb.SongIndexer[s.Id];
                    var constant = s.Constant > 0 ? s.Constant : (s.LevelIdx < song.Constants.Count ? song.Constants[s.LevelIdx] : 0);
                    return (song.Info.IsNew, Rating: SongScore.Ra(s.Achievement, constant, s.Fc));
                })
                .ToList();
            return rated.Where(x => !x.IsNew).Select(x => x.Rating).OrderDescending().Take(DivingFishDataFetcher.OldScoreLimit).Sum()
                 + rated.Where(x => x.IsNew).Select(x => x.Rating).OrderDescending().Take(DivingFishDataFetcher.NewScoreLimit).Sum();
        }

        List<YearSummaryScoreOption> BuildScoreOptions(Dictionary<(long Id, int LevelIdx), SongScore>? map)
        {
            if (map == null || map.Count == 0) return [];
            var result = new List<YearSummaryScoreOption>(map.Count);
            foreach (var s in map.Values)
            {
                if (s.Id > 100000) continue;
                SongDb.SongIndexer.TryGetValue(s.Id, out var song);
                var constant = s.Constant > 0
                    ? s.Constant
                    : song != null && s.LevelIdx >= 0 && s.LevelIdx < song.Constants.Count
                        ? song.Constants[s.LevelIdx]
                        : 0;
                var maxDx = song != null && s.LevelIdx >= 0 && s.LevelIdx < song.Charts.Count
                    ? song.Charts[s.LevelIdx].Notes.Sum() * 3L
                    : s.MaxDx;
                var level = !string.IsNullOrWhiteSpace(s.Level)
                    ? s.Level
                    : song != null && s.LevelIdx >= 0 && s.LevelIdx < song.Levels.Count
                        ? song.Levels[s.LevelIdx]
                        : "";
                result.Add(new YearSummaryScoreOption
                {
                    SongId = s.Id,
                    Title = !string.IsNullOrWhiteSpace(s.Title) ? s.Title : song?.Title ?? "",
                    Type = string.IsNullOrWhiteSpace(s.Type) ? song?.Type ?? "DX" : s.Type,
                    LevelIndex = s.LevelIdx,
                    Level = level,
                    Constant = constant,
                    Achievement = s.Achievement,
                    Rank = SongScore.CalcRank(s.Achievement),
                    Rating = SongScore.Ra(s.Achievement, constant, s.Fc),
                    DxScore = s.DxScore,
                    MaxDx = maxDx,
                    Fc = s.Fc ?? "",
                    Fs = s.Fs ?? ""
                });
            }
            return result.OrderByDescending(x => x.Rating).ThenByDescending(x => x.Achievement).ToList();
        }
    }

    #endregion

    #region label helpers

    // diving-fish fc/fs 字段 → 可读标记。fs 的 fsd/fsdp 是 FDX/FDX+ 的老命名。
    private static string FcLabel(string? fc) => fc switch
    {
        "app" => "AP+",
        "ap" => "AP",
        "fcp" => "FC+",
        "fc" => "FC",
        _ => ""
    };

    private static string FsLabel(string? fs) => fs switch
    {
        "fsdp" => "FDX+",
        "fsd" => "FDX",
        "fsp" => "FS+",
        "fs" => "FS",
        "sync" => "SYNC",
        _ => ""
    };

    #endregion

    #region P0-3 敏感链接分流投递

    private static async Task<(bool CanDeliver, bool DeliverViaFriendDm, MessageSenderProvider? Sender)> CheckSensitiveDeliveryAsync(
        Message message,
        IServiceProvider? serviceProvider)
    {
        if (message.Type != MessageType.GroupMessage)
        {
            return (true, false, null);
        }

        var driver = serviceProvider?.GetService(typeof(Marisa.BotDriver.BotDriver)) as Marisa.BotDriver.BotDriver;
        var sender = serviceProvider?.GetService(typeof(MessageSenderProvider)) as MessageSenderProvider;
        if (driver is null || sender is null)
        {
            return (false, false, null);
        }

        var isFriend = await driver.IsFriendAsync(message.Sender.Id);
        return isFriend ? (true, true, sender) : (false, false, null);
    }

    private static async Task<bool> DeliverSensitiveLinkAsync(
        Message message,
        IServiceProvider? serviceProvider,
        string sensitiveText,
        string groupSentNotice,
        string groupTempChatGuide)
    {
        var (canDeliver, viaFriendDm, sender) = await CheckSensitiveDeliveryAsync(message, serviceProvider);
        if (!canDeliver)
        {
            message.Reply(groupTempChatGuide);
            return false;
        }

        if (viaFriendDm)
        {
            await sender!.Send(
                MessageChain.FromSensitiveText(sensitiveText),
                MessageType.FriendMessage,
                message.Sender.Id,
                null);
            message.Reply(groupSentNotice);
            return true;
        }

        message.Reply(MessageChain.FromSensitiveText(sensitiveText));
        return true;
    }

    #endregion

    #region P0-5 MSH JWT 加密持久化

    private static readonly object MshJwtStoreGate = new();
    private static readonly byte[] MshJwtMagic = "MSH1"u8.ToArray();
    private static string? _mshJwtLoadedPath;

    /// <summary>仅供单元测试覆盖持久化路径；生产环境保持 null。</summary>
    internal static string? MshJwtStoragePathOverride { get; set; }

    internal static void ResetMshJwtLoadedStateForTest()
    {
        lock (MshJwtStoreGate)
        {
            _mshJwtLoadedPath = null;
        }
    }

    internal static bool TryGetMshJwt(long qq, out string jwt)
    {
        EnsureMshJwtLoaded();
        return MshJwt.TryGetValue(qq, out jwt!);
    }

    internal static void SaveMshJwt(long qq, string jwt)
    {
        EnsureMshJwtLoaded();
        MshJwt[qq] = jwt;
        PersistMshJwtStore();
    }

    internal static void RemoveMshJwt(long qq)
    {
        EnsureMshJwtLoaded();
        if (MshJwt.TryRemove(qq, out _))
        {
            PersistMshJwtStore();
        }
    }

    private static string? ResolveMshJwtStoragePath()
    {
        if (!string.IsNullOrWhiteSpace(MshJwtStoragePathOverride)) return MshJwtStoragePathOverride;

        var dbPath = ConfigurationManager.TryGetConfiguration()?.DatabasePath;
        if (string.IsNullOrWhiteSpace(dbPath)) return null;
        var dbDir = Path.GetDirectoryName(dbPath);
        return string.IsNullOrWhiteSpace(dbDir) ? null : Path.Combine(dbDir, "msh-jwt.enc");
    }

    private static void EnsureMshJwtLoaded()
    {
        var path = ResolveMshJwtStoragePath();
        if (string.IsNullOrWhiteSpace(path)) return;

        lock (MshJwtStoreGate)
        {
            if (string.Equals(_mshJwtLoadedPath, path, StringComparison.OrdinalIgnoreCase)) return;
            _mshJwtLoadedPath = path;

            if (!File.Exists(path)) return;

            try
            {
                var blob = File.ReadAllBytes(path);
                var plainJson = DecryptMshPayload(blob, path);
                if (plainJson is null) return;

                var map = JsonConvert.DeserializeObject<Dictionary<long, string>>(plainJson);
                if (map is null) return;

                foreach (var (uid, token) in map)
                {
                    if (!string.IsNullOrWhiteSpace(token))
                    {
                        MshJwt.TryAdd(uid, token);
                    }
                }
            }
            catch
            {
                // 解密或读取失败时静默忽略，等待用户重新登录覆盖
            }
        }
    }

    private static void PersistMshJwtStore()
    {
        var path = ResolveMshJwtStoragePath();
        if (string.IsNullOrWhiteSpace(path)) return;

        lock (MshJwtStoreGate)
        {
            try
            {
                var dir = Path.GetDirectoryName(path);
                if (!string.IsNullOrWhiteSpace(dir)) Directory.CreateDirectory(dir);

                var snapshot = MshJwt.ToDictionary(kv => kv.Key, kv => kv.Value);
                var json = JsonConvert.SerializeObject(snapshot, Formatting.None);
                var encrypted = EncryptMshPayload(json, path);

                var tmpPath = $"{path}.{Guid.NewGuid():N}.tmp";
                File.WriteAllBytes(tmpPath, encrypted);
                File.Move(tmpPath, path, overwrite: true);
                _mshJwtLoadedPath = path;
            }
            catch
            {
                // 持久化失败不中断当前同步流程
            }
        }
    }

    private static byte[] EncryptMshPayload(string plaintext, string storagePath)
    {
        var key = GetOrCreateMshKey(storagePath);
        var plainBytes = Encoding.UTF8.GetBytes(plaintext);
        var nonce = RandomNumberGenerator.GetBytes(12);
        var cipher = new byte[plainBytes.Length];
        var tag = new byte[16];

        using (var aes = new AesGcm(key, 16))
        {
            aes.Encrypt(nonce, plainBytes, cipher, tag, MshJwtMagic);
        }

        var output = new byte[MshJwtMagic.Length + nonce.Length + tag.Length + cipher.Length];
        Buffer.BlockCopy(MshJwtMagic, 0, output, 0, MshJwtMagic.Length);
        Buffer.BlockCopy(nonce, 0, output, MshJwtMagic.Length, nonce.Length);
        Buffer.BlockCopy(tag, 0, output, MshJwtMagic.Length + nonce.Length, tag.Length);
        Buffer.BlockCopy(cipher, 0, output, MshJwtMagic.Length + nonce.Length + tag.Length, cipher.Length);
        return output;
    }

    private static string? DecryptMshPayload(byte[] blob, string storagePath)
    {
        const int headerLength = 4 + 12 + 16;
        if (blob.Length < headerLength) return null;
        if (!blob.AsSpan(0, 4).SequenceEqual(MshJwtMagic)) return null;

        var key = GetOrCreateMshKey(storagePath);
        var nonce = blob.AsSpan(4, 12);
        var tag = blob.AsSpan(16, 16);
        var cipher = blob.AsSpan(headerLength);
        var plain = new byte[cipher.Length];

        using var aes = new AesGcm(key, 16);
        aes.Decrypt(nonce, cipher, tag, plain, MshJwtMagic);
        return Encoding.UTF8.GetString(plain);
    }

    private static byte[] GetOrCreateMshKey(string storagePath)
    {
        var keyPath = storagePath + ".key";
        if (File.Exists(keyPath))
        {
            var raw = File.ReadAllBytes(keyPath);
            var unwrapped = UnprotectKeyBytes(raw);
            if (unwrapped is { Length: 32 }) return unwrapped;
        }

        var newKey = RandomNumberGenerator.GetBytes(32);
        var protectedBytes = ProtectKeyBytes(newKey);
        var dir = Path.GetDirectoryName(keyPath);
        if (!string.IsNullOrWhiteSpace(dir)) Directory.CreateDirectory(dir);
        var tmpKey = $"{keyPath}.{Guid.NewGuid():N}.tmp";
        File.WriteAllBytes(tmpKey, protectedBytes);
        File.Move(tmpKey, keyPath, overwrite: true);
        return newKey;
    }

    private static byte[] ProtectKeyBytes(byte[] key)
    {
        if (OperatingSystem.IsWindows() && TryDpapiProtect(key, out var dpapiBytes))
        {
            var framed = new byte[4 + dpapiBytes.Length];
            "DP01"u8.CopyTo(framed);
            Buffer.BlockCopy(dpapiBytes, 0, framed, 4, dpapiBytes.Length);
            return framed;
        }

        var machineMask = DeriveMachineMask();
        var masked = new byte[4 + key.Length];
        "MK01"u8.CopyTo(masked);
        for (var i = 0; i < key.Length; i++) masked[4 + i] = (byte)(key[i] ^ machineMask[i]);
        return masked;
    }

    private static byte[]? UnprotectKeyBytes(byte[] raw)
    {
        if (raw.Length < 4) return null;
        if (raw.AsSpan(0, 4).SequenceEqual("DP01"u8))
        {
            return OperatingSystem.IsWindows() && TryDpapiUnprotect(raw[4..], out var key) ? key : null;
        }

        if (raw.AsSpan(0, 4).SequenceEqual("MK01"u8) && raw.Length == 36)
        {
            var machineMask = DeriveMachineMask();
            var key = new byte[32];
            for (var i = 0; i < 32; i++) key[i] = (byte)(raw[4 + i] ^ machineMask[i]);
            return key;
        }

        return null;
    }

    private static byte[] DeriveMachineMask() =>
        SHA256.HashData(Encoding.UTF8.GetBytes($"MarisaBot-MSH-Key-v1|{Environment.MachineName}|{Environment.UserName}"));

    [StructLayout(LayoutKind.Sequential)]
    private struct DataBlob
    {
        public int CbData;
        public nint PbData;
    }

    [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CryptProtectData(
        ref DataBlob pDataIn,
        string? szDataDescr,
        nint pOptionalEntropy,
        nint pvReserved,
        nint pPromptStruct,
        int dwFlags,
        out DataBlob pDataOut);

    [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CryptUnprotectData(
        ref DataBlob pDataIn,
        nint ppszDataDescr,
        nint pOptionalEntropy,
        nint pvReserved,
        nint pPromptStruct,
        int dwFlags,
        out DataBlob pDataOut);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern nint LocalFree(nint hMem);

    private static bool TryDpapiProtect(byte[] input, out byte[] output)
    {
        output = [];
        var inHandle = GCHandle.Alloc(input, GCHandleType.Pinned);
        var outBlob = default(DataBlob);
        try
        {
            var inBlob = new DataBlob { CbData = input.Length, PbData = inHandle.AddrOfPinnedObject() };
            const int cryptProtectUiForbidden = 0x1;
            if (!CryptProtectData(ref inBlob, null, nint.Zero, nint.Zero, nint.Zero, cryptProtectUiForbidden, out outBlob))
            {
                return false;
            }

            output = new byte[outBlob.CbData];
            Marshal.Copy(outBlob.PbData, output, 0, outBlob.CbData);
            return true;
        }
        catch
        {
            return false;
        }
        finally
        {
            inHandle.Free();
            if (outBlob.PbData != nint.Zero) LocalFree(outBlob.PbData);
        }
    }

    private static bool TryDpapiUnprotect(byte[] input, out byte[] output)
    {
        output = [];
        var inHandle = GCHandle.Alloc(input, GCHandleType.Pinned);
        var outBlob = default(DataBlob);
        try
        {
            var inBlob = new DataBlob { CbData = input.Length, PbData = inHandle.AddrOfPinnedObject() };
            const int cryptProtectUiForbidden = 0x1;
            if (!CryptUnprotectData(ref inBlob, nint.Zero, nint.Zero, nint.Zero, nint.Zero, cryptProtectUiForbidden, out outBlob))
            {
                return false;
            }

            output = new byte[outBlob.CbData];
            Marshal.Copy(outBlob.PbData, output, 0, outBlob.CbData);
            return true;
        }
        catch
        {
            return false;
        }
        finally
        {
            inHandle.Free();
            if (outBlob.PbData != nint.Zero) LocalFree(outBlob.PbData);
        }
    }

    #endregion

    #region Stage 2 状态存储、降级回退、出勤战报与卡片快照

    private static readonly AsyncLocal<MaiMaiDx?> CurrentSyncPlugin = new();
    private static MaiMaiDx? _activeInstance;

    internal PlayerSnapshotStore SnapshotStore { get; set; } = PlayerSnapshotStore.Default;
    internal B50ThemeStore ThemeStore { get; set; } = B50ThemeStore.Default;
    internal BotCardSnapshotStore CardSnapshotStore { get; set; } = BotCardSnapshotStore.Default;
    internal MaiGroupRankStore GroupRankStore { get; set; } = MaiGroupRankStore.Default;
    internal Func<JObject, Task<string>>? RenderGroupRankOverride { get; set; }
    internal Ma2ChartCatalog? Ma2CatalogOverride { get; set; }
    internal TimeProvider Stage2TimeProvider { get; set; } = TimeProvider.System;

    internal Func<Message, bool, ResolvedPlayer>? ResolvePlayerOverride { get; set; }
    internal Func<long, bool, ResolvedPlayer>? ResolvePlayerByQqOverride { get; set; }
    internal Func<ResolvedPlayer, DataFetcher?>? ResolveFallbackFetcherOverride { get; set; }
    internal Func<long, List<KadaiView>>? LoadKadaiOverride { get; set; }
    internal Action<long, KadaiGoal>? MarkKadaiClearedOverride { get; set; }

    internal static void ClearActiveInstanceForTest() => Volatile.Write(ref _activeInstance, null);

    private void RegisterActiveInstance() => Volatile.Write(ref _activeInstance, this);

    private static MaiMaiDx? ResolveActiveSyncInstance()
    {
        var candidate = CurrentSyncPlugin.Value ?? Volatile.Read(ref _activeInstance);
        return candidate?.SongDb is not null ? candidate : null;
    }

    private ResolvedPlayer ResolvePlayerByQq(long qq, bool isSelf)
    {
        if (ResolvePlayerByQqOverride is { } overrideResolver)
        {
            return overrideResolver(qq, isSelf);
        }

        return new ResolvedPlayer(qq, null, isSelf, GetDataFetcher(qq));
    }

    private DataFetcher? ResolveFallbackFetcher(ResolvedPlayer player)
    {
        if (ResolveFallbackFetcherOverride is { } overrideResolver)
        {
            return overrideResolver(player);
        }

        if (player.Fetcher is DivingFishDataFetcher)
        {
            if (string.IsNullOrWhiteSpace(player.Username) &&
                player.Qq > 0 &&
                LxnsTokenStore.GetToken(player.Qq) is not null)
            {
                return GetDataFetcher(DataFetcherType.Lxns);
            }

            return null;
        }

        if (player.Fetcher is LxnsDataFetcher)
        {
            return GetDataFetcher(DataFetcherType.DivingFish);
        }

        return null;
    }

    private List<KadaiView> LoadKadaiForUser(long qq) =>
        LoadKadaiOverride is { } ov ? ov(qq) : LoadKadai(qq);

    private void MarkKadaiClearedForUser(long qq, KadaiGoal goal)
    {
        if (MarkKadaiClearedOverride is { } ov)
        {
            ov(qq, goal);
            return;
        }

        var goalName = goal.Name();
        using var realm = BotDbContext.OpenRealm();
        realm.Write(() =>
        {
            var rows = realm.All<Marisa.Database.Entity.Plugin.MaiMaiDx.MaiMaiDxKadai>()
                .Where(x => x.UId == qq && x.Goal == goalName)
                .ToList();
            foreach (var row in rows)
            {
                realm.Remove(row);
            }
        });
    }

    private DxRating BuildStandardB50FromScores(
        string? nickname,
        IReadOnlyDictionary<(long Id, int LevelIdx), SongScore> scores)
    {
        var oldCandidates = new List<SongScore>();
        var newCandidates = new List<SongScore>();

        foreach (var score in scores.Values)
        {
            if (score.Id >= 100000) continue;
            var song = SongDb.GetSongById(score.Id);
            if (song is null) continue;
            if (score.LevelIdx < 0 || score.LevelIdx >= song.Constants.Count) continue;

            if (score.Constant <= 0)
            {
                score.Constant = song.Constants[score.LevelIdx];
            }

            if (song.Info.IsNew)
            {
                newCandidates.Add(score);
            }
            else
            {
                oldCandidates.Add(score);
            }
        }

        var oldTop = oldCandidates
            .OrderByDescending(s => s.Rating)
            .ThenByDescending(s => s.Id)
            .Take(DivingFishDataFetcher.OldScoreLimit)
            .ToList();
        var newTop = newCandidates
            .OrderByDescending(s => s.Rating)
            .ThenByDescending(s => s.Id)
            .Take(DivingFishDataFetcher.NewScoreLimit)
            .ToList();

        return new DxRating
        {
            Nickname = nickname ?? "",
            OldScores = oldTop,
            NewScores = newTop
        };
    }

    private int CalculateB50RatingFromScores(IReadOnlyDictionary<(long Id, int LevelIdx), SongScore> scores) =>
        BuildStandardB50FromScores("", scores).Rating;

    private List<SessionReportClearedKadai> VerifyAndClearActiveKadais(
        long qq,
        Dictionary<(long Id, int LevelIdx), SongScore> scores)
    {
        var cleared = new List<SessionReportClearedKadai>();
        List<KadaiView> rows;
        try
        {
            rows = LoadKadaiForUser(qq);
        }
        catch
        {
            return cleared;
        }

        foreach (var row in rows)
        {
            if (!KadaiFinished(row, scores)) continue;

            try
            {
                MarkKadaiClearedForUser(qq, row.Goal);
            }
            catch
            {
                // Keep best-effort so report still renders cleanly.
            }

            var clearedSongs = new List<SessionReportClearedSong>();
            foreach (var (songId, levelIdx) in row.Charts)
            {
                var song = SongDb.GetSongById(songId);
                var sc = scores.GetValueOrDefault((songId, levelIdx));
                clearedSongs.Add(new SessionReportClearedSong(
                    SongId: songId,
                    Title: song?.Title ?? sc?.Title ?? $"ID:{songId}",
                    LevelIdx: levelIdx,
                    Achievement: sc?.Achievement ?? 0));
            }

            var title = string.IsNullOrWhiteSpace(row.Filter)
                ? $"{row.Goal.Name()} 课题"
                : $"{row.Goal.Name()} 课题（{row.Filter}）";

            cleared.Add(new SessionReportClearedKadai(
                KadaiTitle: title,
                AssignerName: row.AssignerId == qq || string.IsNullOrWhiteSpace(row.AssignerName)
                    ? (row.AssignerId == qq ? "自己" : $"QQ {row.AssignerId}")
                    : row.AssignerName,
                AssignerQq: row.AssignerId,
                ClearedSongs: clearedSongs));
        }

        return cleared;
    }

    internal async Task SendPostSyncSessionReportAsync(Message message, long qq, string exportReceipt)
    {
        if (SongDb is null)
        {
            message.Reply(exportReceipt);
            return;
        }

        MaiMaiPlayerScoreCache.Default.Invalidate(qq);

        var snapshotStore = SnapshotStore ?? PlayerSnapshotStore.Default;
        var nowUtc = (Stage2TimeProvider ?? TimeProvider.System).GetUtcNow();

        PlayerSnapshotDocument? prevSnapshot = null;
        try
        {
            if (qq > 0)
            {
                prevSnapshot = await snapshotStore.TryLoadAsync("maimai", qq);
            }
        }
        catch
        {
            prevSnapshot = null;
        }

        FallbackFetchResult<(string? Nickname, Dictionary<(long Id, int LevelIdx), SongScore> Scores)> fetchResult;
        try
        {
            var player = ResolvePlayerByQq(qq, isSelf: true);
            fetchResult = await FallbackDataFetcher.GetScoresWithFallbackAsync(
                player,
                ResolveFallbackFetcher(player),
                lastKnownRating: prevSnapshot?.Rating,
                ratingSelector: data => CalculateB50RatingFromScores(data.Scores));
        }
        catch
        {
            message.Reply(exportReceipt);
            return;
        }

        var (nickname, scores) = fetchResult.Value;
        var displayName = string.IsNullOrWhiteSpace(nickname)
            ? (string.IsNullOrWhiteSpace(message.Sender.Name) ? $"QQ {qq}" : message.Sender.Name)
            : nickname;
        var currentB50 = BuildStandardB50FromScores(displayName, scores);

        MaiMaiSessionDiff diff;
        List<SessionReportClearedKadai> clearedKadais;

        if (fetchResult.UsedFallback)
        {
            // Redline: fallback data MUST NOT write PlayerSnapshotStore or trigger diff/Kadai clears.
            var b35Rating = currentB50.OldScores.Sum(s => s.Rating);
            var b15Rating = currentB50.NewScores.Sum(s => s.Rating);
            diff = new MaiMaiSessionDiff(
                PreviousRating: currentB50.Rating,
                CurrentRating: currentB50.Rating,
                DeltaRating: 0,
                B35Rating: b35Rating,
                B15Rating: b15Rating,
                NewB50Entries: [],
                ImprovedB50Entries: [],
                OtherHighlightImprovements: [],
                ChangedChartCount: 0,
                IsBaseline: false,
                IsCircuitBroken: false,
                CircuitBreakReason: null,
                PreviousCapturedAtUtc: null,
                CurrentCapturedAtUtc: nowUtc);
            clearedKadais = [];
        }
        else
        {
            diff = PlayerSnapshotStore.ComputeMaiMaiDiff(prevSnapshot, scores, currentB50, SongDb, nowUtc);
            clearedKadais = VerifyAndClearActiveKadais(qq, scores);

            if (qq > 0)
            {
                var sourceKey = SourceKeyFromProber(fetchResult.ActualSource);
                var doc = PlayerSnapshotStore.BuildMaiMaiDocument(qq, scores.Values, currentB50.Rating, nowUtc, source: sourceKey);
                try
                {
                    await snapshotStore.SaveAsync(doc, forceWrite: true);
                }
                catch
                {
                    // Never block reply on snapshot disk IO failure.
                }

                await TryTouchGroupRankNicknameAsync(message, qq, nickname);
            }
        }

        var sourceDisplay = FallbackDataFetcher.SourceDisplayName(fetchResult.ActualSource);
        string? reportImg = null;
        try
        {
            reportImg = await MaiMaiDraw.DrawSessionReport(
                nickname: displayName,
                qq: qq,
                sourceDisplayName: sourceDisplay,
                diff: diff,
                clearedKadais: clearedKadais,
                songsById: SongDb.SongIndexer,
                usedFallback: fetchResult.UsedFallback,
                fallbackNotice: fetchResult.FallbackNotice);
        }
        catch
        {
            reportImg = null;
        }

        var parts = new List<MessageData>();
        if (!string.IsNullOrEmpty(reportImg))
        {
            parts.Add(MessageDataImage.FromBase64(reportImg));
        }

        var textPrefix = parts.Count > 0 ? "\n" : "";
        parts.Add(new MessageDataText($"{textPrefix}{exportReceipt}"));

        if (fetchResult.UsedFallback && !string.IsNullOrWhiteSpace(fetchResult.FallbackNotice))
        {
            parts.Add(new MessageDataText($"\n⚠ {fetchResult.FallbackNotice}"));
        }

        if (clearedKadais.Count > 0)
        {
            parts.Add(new MessageDataText("\n🎉 课题自动验收 CLEAR："));
            var mentionedAssigners = new HashSet<long>();
            foreach (var k in clearedKadais)
            {
                if (k.AssignerQq > 0 && k.AssignerQq != qq && mentionedAssigners.Add(k.AssignerQq))
                {
                    parts.Add(new MessageDataText(" "));
                    parts.Add(new MessageDataAt(k.AssignerQq));
                }
            }

            var titles = string.Join("、", clearedKadais.Select(k => $"「{k.KadaiTitle}」"));
            parts.Add(new MessageDataText($" {titles} 已全部达标！"));
        }

        var sentId = await message.ReplyWithIdAsync(new MessageChain(parts.ToArray()));
        RecordSessionReportSnapshot(message, sentId, qq, displayName, sourceDisplay, diff, clearedKadais, fetchResult.UsedFallback);
    }

    internal async Task<string?> TryBuildB50LightFooterAndSaveSnapshotAsync(
        ResolvedPlayer player,
        DxRating b50,
        PlayerSnapshotDocument? prevSnapshot,
        ProberSource actualSource,
        bool usedFallback)
    {
        if (usedFallback || !string.IsNullOrWhiteSpace(player.Username) || player.Qq <= 0)
        {
            return null;
        }

        var nowUtc = Stage2TimeProvider.GetUtcNow();
        Dictionary<(long Id, int LevelIdx), SongScore>? fullScores = null;

        var ratingChangedExternally = prevSnapshot is not null && prevSnapshot.Rating != b50.Rating;
        if (ratingChangedExternally)
        {
            // External sync changed rating since last snapshot; invalidate any stale chat score cache before fetching fresh scores.
            MaiMaiPlayerScoreCache.Default.Invalidate(player.Qq);
        }
        else if (MaiMaiPlayerScoreCache.Default.TryGetCachedPlayerScores($"qq:{player.Qq}", out var cached) &&
                 (cached.Scope.Equals("all_scores", StringComparison.OrdinalIgnoreCase) ||
                  cached.Scope.Equals("full", StringComparison.OrdinalIgnoreCase)) &&
                 cached.Scores.Count > 0 &&
                 CalculateB50RatingFromScores(cached.Scores) == b50.Rating)
        {
            fullScores = cached.Scores.ToDictionary(kv => kv.Key, kv => kv.Value);
        }

        if (fullScores is null && (prevSnapshot is null || ratingChangedExternally))
        {
            try
            {
                var (_, fetched) = await player.Fetcher.GetScores(player);
                if (fetched.Count > 0)
                {
                    fullScores = fetched;
                }
            }
            catch
            {
                fullScores = null;
            }
        }

        if (fullScores is { Count: > 0 })
        {
            var diff = PlayerSnapshotStore.ComputeMaiMaiDiff(prevSnapshot, fullScores, b50, SongDb, nowUtc);
            List<SessionReportClearedKadai> clearedKadais = [];
            if (!diff.IsBaseline && !diff.IsCircuitBroken)
            {
                clearedKadais = VerifyAndClearActiveKadais(player.Qq, fullScores);
            }

            try
            {
                var doc = PlayerSnapshotStore.BuildMaiMaiDocument(
                    player.Qq,
                    fullScores.Values,
                    b50.Rating,
                    nowUtc,
                    source: SourceKeyFromProber(actualSource));
                await SnapshotStore.SaveAsync(doc, forceWrite: false);
            }
            catch
            {
                // Best-effort snapshot write.
            }

            if (diff.IsBaseline || diff.IsCircuitBroken)
            {
                return null;
            }

            var highlights = new List<string>();
            if (diff.DeltaRating > 0)
            {
                highlights.Add($"Rating +{diff.DeltaRating} ({diff.PreviousRating}→{diff.CurrentRating})");
            }

            if (diff.NewB50Entries.Count > 0)
            {
                highlights.Add($"B50 新进 {diff.NewB50Entries.Count} 首");
            }
            else if (diff.ImprovedB50Entries.Count > 0)
            {
                highlights.Add($"B50 刷新 {diff.ImprovedB50Entries.Count} 首");
            }

            if (clearedKadais.Count > 0)
            {
                highlights.Add($"课题 {string.Join("/", clearedKadais.Select(k => k.KadaiTitle))} CLEAR");
            }

            return highlights.Count > 0 ? $"✨ 较上次快照：{string.Join(" · ", highlights)}" : null;
        }

        if (prevSnapshot is not null &&
            b50.Rating > prevSnapshot.Rating &&
            nowUtc - prevSnapshot.CapturedAtUtc <= PlayerSnapshotStore.DefaultComebackGapThreshold)
        {
            var delta = b50.Rating - prevSnapshot.Rating;
            return $"✨ 较上次快照：Rating +{delta} ({prevSnapshot.Rating}→{b50.Rating})";
        }

        return null;
    }

    private static string SourceKeyFromProber(ProberSource source) => source switch
    {
        ProberSource.Lxns => "lxns",
        ProberSource.Wahlap => "Wahlap",
        _ => "DivingFish"
    };

    private static string DiffShortLabel(int levelIdx) => levelIdx switch
    {
        0 => "BSC",
        1 => "ADV",
        2 => "EXP",
        3 => "MAS",
        4 => "Re:M",
        _ => $"Lv{levelIdx}"
    };

    private void RecordTrueBreak50Snapshot(
        Message message,
        long? sentMessageId,
        ResolvedPlayer player,
        string nickname,
        string source,
        TrueBreak50Result result)
    {
        if (sentMessageId is not { } msgId) return;

        var normalizedUsername = string.IsNullOrWhiteSpace(player.Username) ? null : player.Username.Trim();
        var ownerQq = normalizedUsername is null ? (long?)player.Qq : null;
        var sb = new StringBuilder();
        sb.AppendLine($"玩家: {nickname} | 来源: {source} | 真绝赞 50");
        sb.AppendLine($"Top50 真绝赞总计: {result.Top50TrueBreakTotal} (入选 {result.Top50.Count} 首)");
        sb.AppendLine($"全号 101.0000% 非宴谱: {result.Total101ChartCount} 首 | 全号总真绝赞: {result.All101TrueBreakTotal}");
        if (result.SkippedMissingMa2Count > 0)
        {
            sb.AppendLine($"缺 .ma2 未计入: {result.SkippedMissingMa2Count} 首");
        }

        sb.AppendLine("前列谱面:");
        foreach (var e in result.Top50.Take(15))
        {
            var mark = e.IsFallbackTotalBreak ? "*" : "";
            sb.AppendLine($"#{e.Rank} {e.Song.Title} [{DiffShortLabel(e.Score.LevelIdx)} {e.Constant:F1}] 真绝赞={e.TrueBreakCount}{mark} (总绝赞={e.TotalBreakCount})");
        }

        var extra = new Dictionary<string, string>
        {
            ["source"] = source,
            ["top50Total"] = result.Top50TrueBreakTotal.ToString(),
            ["all101Count"] = result.Total101ChartCount.ToString(),
            ["all101Total"] = result.All101TrueBreakTotal.ToString()
        };
        if (normalizedUsername is not null)
        {
            extra["targetUsername"] = normalizedUsername;
        }

        CardSnapshotStore.Record(message.Location, msgId, new BotCardSnapshot(
            Kind: BotCardKind.MaiMaiTrueBreak50,
            Game: "maimai",
            OwnerQq: ownerQq,
            OwnerName: nickname,
            Title: "真绝赞 50",
            StructuredSummary: sb.ToString().TrimEnd(),
            CapturedAtUtc: Stage2TimeProvider.GetUtcNow(),
            ExtraData: extra));
    }

    private void RecordSessionReportSnapshot(
        Message message,
        long? sentMessageId,
        long qq,
        string nickname,
        string sourceDisplay,
        MaiMaiSessionDiff diff,
        IReadOnlyList<SessionReportClearedKadai> clearedKadais,
        bool usedFallback)
    {
        if (sentMessageId is not { } msgId) return;

        var sb = new StringBuilder();
        sb.AppendLine($"玩家: {nickname} | 来源: {sourceDisplay} | 出勤战报");
        sb.AppendLine($"Rating: {diff.PreviousRating} -> {diff.CurrentRating} (Δ{(diff.DeltaRating >= 0 ? "+" : "")}{diff.DeltaRating}; B35={diff.B35Rating}, B15={diff.B15Rating}) | 变动谱面: {diff.ChangedChartCount}");
        if (diff.IsBaseline) sb.AppendLine("状态: 首次建档基线");
        if (diff.IsCircuitBroken) sb.AppendLine($"状态: 熔断折叠 ({diff.CircuitBreakReason})");
        if (usedFallback) sb.AppendLine("状态: 降级数据源读取（未写入快照）");

        var b50Changed = diff.NewB50Entries.Concat(diff.ImprovedB50Entries).Take(8).ToList();
        if (b50Changed.Count > 0)
        {
            sb.AppendLine("B50变动:");
            foreach (var e in b50Changed)
            {
                var tag = e.IsNewEntry ? "NEW" : "UP";
                var prevStr = e.PreviousAchievement.HasValue ? $"{e.PreviousAchievement.Value:F4}%->" : "";
                sb.AppendLine($"- [{tag}] {e.Title} [{DiffShortLabel(e.LevelIdx)} {e.Constant:F1}] {prevStr}{e.CurrentAchievement:F4}% Ra={e.CurrentRating}(+{e.DeltaRating})");
            }
        }

        if (diff.OtherHighlightImprovements.Count > 0)
        {
            sb.AppendLine("其他突破:");
            foreach (var h in diff.OtherHighlightImprovements.Take(6))
            {
                sb.AppendLine($"- [{h.Reason}] {h.Title} [{DiffShortLabel(h.LevelIdx)} {h.Constant:F1}] {h.CurrentAchievement:F4}%");
            }
        }

        if (clearedKadais.Count > 0)
        {
            sb.AppendLine("自动验收课题 CLEAR: " + string.Join("、", clearedKadais.Select(k => $"{k.KadaiTitle}(布置人:{k.AssignerName})")));
        }

        CardSnapshotStore.Record(message.Location, msgId, new BotCardSnapshot(
            Kind: BotCardKind.MaiMaiSessionReport,
            Game: "maimai",
            OwnerQq: qq > 0 ? qq : null,
            OwnerName: nickname,
            Title: "舞萌出勤战报",
            StructuredSummary: sb.ToString().TrimEnd(),
            CapturedAtUtc: Stage2TimeProvider.GetUtcNow(),
            ExtraData: new Dictionary<string, string>
            {
                ["currRating"] = diff.CurrentRating.ToString(),
                ["deltaRating"] = diff.DeltaRating.ToString(),
                ["changedCharts"] = diff.ChangedChartCount.ToString(),
                ["usedFallback"] = usedFallback ? "true" : "false"
            }));
    }

    private void RecordVersusSingleSnapshot(
        Message message,
        long? sentMessageId,
        MaiMaiSong song,
        int levelIdx,
        VersusPlayer<SongScore> self,
        VersusPlayer<SongScore> opponent,
        SongScore? selfScore,
        SongScore? opponentScore,
        int winnerIndex)
    {
        if (sentMessageId is not { } msgId) return;

        var winnerText = winnerIndex == 0 ? self.Name : winnerIndex == 1 ? opponent.Name : "平局/未分胜负";
        var selfText = selfScore is null ? "未游玩" : $"{selfScore.Achievement:F4}% {FcLabel(selfScore.Fc)} DX={selfScore.DxScore}";
        var oppText = opponentScore is null ? "未游玩" : $"{opponentScore.Achievement:F4}% {FcLabel(opponentScore.Fc)} DX={opponentScore.DxScore}";
        var summary =
            $"单曲对战: {song.Title} [{DiffShortLabel(levelIdx)} {song.Constants[levelIdx]:F1}]\n" +
            $"{self.Name}: {selfText}\n" +
            $"{opponent.Name}: {oppText}\n" +
            $"胜者: {winnerText}";

        CardSnapshotStore.Record(message.Location, msgId, new BotCardSnapshot(
            Kind: BotCardKind.MaiMaiVersus,
            Game: "maimai",
            OwnerQq: self.Qq,
            OwnerName: $"{self.Name} vs {opponent.Name}",
            Title: $"单曲对战 {song.Title}",
            StructuredSummary: summary,
            CapturedAtUtc: Stage2TimeProvider.GetUtcNow(),
            ExtraData: new Dictionary<string, string>
            {
                ["songId"] = song.Id.ToString(CultureInfo.InvariantCulture),
                ["levelIdx"] = levelIdx.ToString(CultureInfo.InvariantCulture)
            }));
    }

    private void RecordVersusBatchSnapshot(
        Message message,
        long sentMessageId,
        MaiVersusBatch batch,
        long ownerQq)
    {
        var leftName = batch.Players[0].Name;
        var rightName = batch.Players[1].Name;
        var s = batch.Summary;
        var sb = new StringBuilder();
        sb.AppendLine($"批量对战: {batch.Scope} ({batch.TotalCharts} 首)");
        sb.AppendLine($"{leftName} {s.LeftWins} 胜 - {rightName} {s.RightWins} 胜 | 平局 {s.Draws} | 均未玩 {s.Unplayed}");
        var page1 = batch.GetPage(1);
        foreach (var row in page1.Rows.Take(8))
        {
            var l = row.Left.Achievement.HasValue ? $"{row.Left.Achievement.Value:F4}%" : "-";
            var r = row.Right.Achievement.HasValue ? $"{row.Right.Achievement.Value:F4}%" : "-";
            sb.AppendLine($"- {row.Title} [{DiffShortLabel(row.LevelIndex)} {row.Constant:F1}] {leftName}:{l} vs {rightName}:{r}");
        }

        CardSnapshotStore.Record(message.Location, sentMessageId, new BotCardSnapshot(
            Kind: BotCardKind.MaiMaiVersus,
            Game: "maimai",
            OwnerQq: ownerQq,
            OwnerName: $"{leftName} vs {rightName}",
            Title: $"批量对战 {batch.Scope}",
            StructuredSummary: sb.ToString().TrimEnd(),
            CapturedAtUtc: Stage2TimeProvider.GetUtcNow()));
    }

    private void RecordVersusMultiSnapshot(
        Message message,
        long sentMessageId,
        MaiVersusMulti result,
        int round,
        IReadOnlyList<VersusStanding> standings)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"多人对战: {result.Title}{(round > 0 ? $" 第{round}轮" : "")} ({result.Rows.Count} 首)");
        for (var i = 0; i < result.Players.Count; i++)
        {
            sb.AppendLine($"- {result.Players[i].Name}: {result.Totals[i].Points:0.#}/{result.Totals[i].Matchups} 胜点");
        }

        if (standings.Count > 0)
        {
            sb.AppendLine("总榜: " + string.Join(", ", standings.Select(st => $"{st.Name} {st.Wins:0.#}/{st.Matchups}")));
        }

        CardSnapshotStore.Record(message.Location, sentMessageId, new BotCardSnapshot(
            Kind: BotCardKind.MaiMaiVersus,
            Game: "maimai",
            OwnerQq: message.Sender.Id,
            OwnerName: string.Join(" / ", result.Players.Select(p => p.Name)),
            Title: $"多人对战 {result.Title}",
            StructuredSummary: sb.ToString().TrimEnd(),
            CapturedAtUtc: Stage2TimeProvider.GetUtcNow()));
    }

    private void RecordKadaiSnapshot(
        Message message,
        long? sentMessageId,
        long ownerQq,
        string? nickname,
        Dictionary<(long Id, int LevelIdx), SongScore> scores,
        IReadOnlyList<KadaiView> rows)
    {
        if (sentMessageId is not { } msgId) return;

        var ownerName = string.IsNullOrWhiteSpace(nickname) ? $"QQ {ownerQq}" : nickname;
        var sb = new StringBuilder();
        sb.AppendLine($"玩家: {ownerName} | 舞萌课题 ({rows.Count} 项)");
        foreach (var row in rows)
        {
            var assigner = row.AssignerId == ownerQq ? "自出" : row.AssignerName;
            var filter = string.IsNullOrWhiteSpace(row.Filter) ? "" : $" [{row.Filter}]";
            sb.AppendLine($"目标: {row.Goal.Name()}{filter} (布置人: {assigner})");
            foreach (var (id, levelIdx) in row.Charts)
            {
                var song = SongDb.GetSongById(id);
                var sc = scores.GetValueOrDefault((id, levelIdx));
                var maxDx = song != null && levelIdx < song.Charts.Count ? song.Charts[levelIdx].Notes.Sum() * 3 : 0;
                var done = row.Goal.Reached(sc, maxDx) ? "已达成" : "未达成";
                var ach = sc is null ? "未玩" : $"{sc.Achievement:F4}%";
                sb.AppendLine($"  - {song?.Title ?? $"ID:{id}"} [{DiffShortLabel(levelIdx)}] {ach} ({done})");
            }
        }

        CardSnapshotStore.Record(message.Location, msgId, new BotCardSnapshot(
            Kind: BotCardKind.MaiMaiKadai,
            Game: "maimai",
            OwnerQq: ownerQq,
            OwnerName: ownerName,
            Title: rows.Count == 1 ? $"{rows[0].Goal.Name()}课题" : "舞萌课题",
            StructuredSummary: sb.ToString().TrimEnd(),
            CapturedAtUtc: Stage2TimeProvider.GetUtcNow()));
    }

    private void RecordPlateSnapshot(
        Message message,
        long? sentMessageId,
        ResolvedPlayer player,
        string? nickname,
        string title,
        PlateData.Query query,
        IReadOnlyList<(double Constant, int LevelIdx, MaiMaiSong Song)> pairs,
        IReadOnlyDictionary<(long Id, int LevelIdx), SongScore> scores)
    {
        if (sentMessageId is not { } msgId) return;

        var doneCount = 0;
        var remaining = new List<(double Constant, int LevelIdx, MaiMaiSong Song, SongScore? Score)>();
        foreach (var p in pairs)
        {
            var sc = scores.GetValueOrDefault((p.Song.Id, p.LevelIdx));
            bool reached;
            if (query.Threshold.Dim == PlateData.Dimension.DxScore)
            {
                var maxDx = p.LevelIdx < p.Song.Charts.Count ? p.Song.Charts[p.LevelIdx].Notes.Sum() * 3L : 0L;
                reached = sc != null && PlateData.DxScoreStar(sc.DxScore, maxDx) >= query.Threshold.Level;
            }
            else
            {
                reached = sc != null && PlateData.LevelOf(query.Threshold.Dim, sc) >= query.Threshold.Level;
            }

            if (reached) doneCount++;
            else remaining.Add((p.Constant, p.LevelIdx, p.Song, sc));
        }

        var ownerName = string.IsNullOrWhiteSpace(nickname) ? $"QQ {player.Qq}" : nickname;
        var sb = new StringBuilder();
        sb.AppendLine($"玩家: {ownerName} | 完成表: {title} (目标: {query.Threshold.DisplayName})");
        sb.AppendLine($"进度: {doneCount}/{pairs.Count} (剩余 {remaining.Count} 首)");
        if (remaining.Count > 0)
        {
            sb.AppendLine("剩余高定数谱面:");
            foreach (var r in remaining.OrderByDescending(x => x.Constant).Take(12))
            {
                var ach = r.Score is null ? "未玩" : $"{r.Score.Achievement:F4}%";
                sb.AppendLine($"- {r.Song.Title} [{DiffShortLabel(r.LevelIdx)} {r.Constant:F1}] 当前={ach}");
            }
        }

        var plateExtra = new Dictionary<string, string>
        {
            ["done"] = doneCount.ToString(),
            ["total"] = pairs.Count.ToString(),
            ["remaining"] = remaining.Count.ToString()
        };
        if (!string.IsNullOrWhiteSpace(player.Username))
        {
            plateExtra["targetUsername"] = player.Username.Trim();
        }

        CardSnapshotStore.Record(message.Location, msgId, new BotCardSnapshot(
            Kind: BotCardKind.MaiMaiPlate,
            Game: "maimai",
            OwnerQq: string.IsNullOrWhiteSpace(player.Username) ? player.Qq : null,
            OwnerName: ownerName,
            Title: title,
            StructuredSummary: sb.ToString().TrimEnd(),
            CapturedAtUtc: Stage2TimeProvider.GetUtcNow(),
            ExtraData: plateExtra));
    }

    private void RecordValueAnalysisSnapshot(
        Message message,
        long? sentMessageId,
        ResolvedPlayer player,
        MaiValueAnalysisCardData data)
    {
        if (sentMessageId is not { } msgId) return;

        var modeName = data.Mode == "gold" ? "含金量分析" : "含水量分析";
        var sb = new StringBuilder();
        sb.AppendLine($"玩家: {data.Nickname} (Rating {data.PlayerRating}) | {modeName} ({data.Scope})");
        sb.AppendLine($"样本: {data.AnalyzedCount}/{data.SelectedCount} (拟合曲线={data.CurveCount}, 水鱼统计={data.DivingFishCount}, 缺失={data.MissingCount})");
        if (data.Statistics is { } st)
        {
            sb.AppendLine($"偏差统计(拟合-官方): 均值={st.Mean:+0.000;-0.000;0.000}, 中位数={st.Median:+0.000;-0.000;0.000}, 范围=[{st.Minimum:+0.00;-0.00;0.00}, {st.Maximum:+0.00;-0.00;0.00}]");
        }

        sb.AppendLine("Top 谱面:");
        foreach (var item in data.TopCharts.Take(10))
        {
            sb.AppendLine($"- {item.Title} [{DiffShortLabel(item.LevelIndex)}] 官方={item.OfficialConstant:F1} 拟合={item.FittedConstant:F2} 偏差={item.Deviation:+0.00;-0.00;0.00} ({item.Achievement:F4}%)");
        }

        var valueExtra = new Dictionary<string, string>
        {
            ["mode"] = data.Mode,
            ["scope"] = data.Scope,
            ["analyzed"] = data.AnalyzedCount.ToString()
        };
        if (!string.IsNullOrWhiteSpace(player.Username))
        {
            valueExtra["targetUsername"] = player.Username.Trim();
        }

        CardSnapshotStore.Record(message.Location, msgId, new BotCardSnapshot(
            Kind: BotCardKind.MaiMaiValueAnalysis,
            Game: "maimai",
            OwnerQq: string.IsNullOrWhiteSpace(player.Username) ? player.Qq : null,
            OwnerName: data.Nickname,
            Title: $"{modeName} ({data.Scope})",
            StructuredSummary: sb.ToString().TrimEnd(),
            CapturedAtUtc: Stage2TimeProvider.GetUtcNow(),
            ExtraData: valueExtra));
    }

    #endregion

    #region 单曲群排行辅助

    private static bool GroupRankTrigger(Message message, IServiceProvider _)
    {
        var text = message.Command.Trim();
        return MatchesGroupRankPrefix(text, "群排行")
            || MatchesGroupRankPrefix(text, "排行")
            || MatchesGroupRankPrefix(text, "rank");
    }

    private static bool KickGroupRankTrigger(Message message, IServiceProvider _) =>
        MatchesGroupRankPrefix(message.Command.Trim(), "踢出群榜");

    private static bool RestoreGroupRankTrigger(Message message, IServiceProvider _) =>
        MatchesGroupRankPrefix(message.Command.Trim(), "恢复群榜");

    private static bool MatchesGroupRankPrefix(ReadOnlyMemory<char> text, string prefix)
    {
        var span = text.Span;
        if (!span.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return false;
        return span.Length == prefix.Length || char.IsWhiteSpace(span[prefix.Length]);
    }

    private static bool IsGroupAdminOrOwner(Message message)
    {
        var perm = message.Sender.Permission;
        return string.Equals(perm, "owner", StringComparison.OrdinalIgnoreCase)
            || string.Equals(perm, "admin", StringComparison.OrdinalIgnoreCase);
    }

    private ResolvedPlayer ResolveSelfPlayer(Message message)
    {
        if (ResolvePlayerOverride is { } overrideResolver)
        {
            return overrideResolver(message, false);
        }

        return ResolvePlayerByQq(message.Sender.Id, isSelf: true);
    }

    private static string ResolveGroupDisplayName(Message message, string? fallbackNickname = null)
    {
        if (!string.IsNullOrWhiteSpace(message.Sender.Name))
        {
            return message.Sender.Name.Trim();
        }

        if (!string.IsNullOrWhiteSpace(fallbackNickname))
        {
            return fallbackNickname.Trim();
        }

        return MaiGroupRankService.DefaultNickname;
    }

    private async Task TryTouchGroupRankNicknameAsync(Message message, long qq, string? fallbackNickname = null)
    {
        if (message.Type != MessageType.GroupMessage || message.GroupInfo is null || qq <= 0)
        {
            return;
        }

        string? displayName;
        if (qq == message.Sender.Id)
        {
            displayName = !string.IsNullOrWhiteSpace(message.Sender.Name)
                ? message.Sender.Name.Trim()
                : (!string.IsNullOrWhiteSpace(fallbackNickname) ? fallbackNickname.Trim() : null);
        }
        else
        {
            displayName = !string.IsNullOrWhiteSpace(fallbackNickname) ? fallbackNickname.Trim() : null;
        }

        if (string.IsNullOrWhiteSpace(displayName))
        {
            return;
        }

        try
        {
            await (GroupRankStore ?? MaiGroupRankStore.Default)
                .TouchNicknameAsync(message.GroupInfo.Id, qq, displayName);
        }
        catch
        {
            // Never disrupt B50/sync/group-rank flow on nickname refresh failure.
        }
    }

    private Task<string> RenderGroupRankAsync(JObject payload) =>
        RenderGroupRankOverride is { } overrideRenderer
            ? overrideRenderer(payload)
            : MaiMaiDraw.DrawGroupRank(payload);

    private bool TryResolveQuotedSongFromCard(Message message, [NotNullWhen(true)] out MaiMaiSong? song, out int? levelIdx)
    {
        song = null;
        levelIdx = null;

        if (message.QuoteId is not { } quoteId) return false;
        var cardStore = CardSnapshotStore ?? BotCardSnapshotStore.Default;
        if (!cardStore.TryGet(message.Location, quoteId, out var card)) return false;
        if (!string.Equals(card.Game, "maimai", StringComparison.OrdinalIgnoreCase)) return false;

        if (card.ExtraData is not null)
        {
            if (TryGetExtraValue(card.ExtraData, out var songIdRaw, "songId", "song_id") &&
                long.TryParse(songIdRaw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var sid))
            {
                song = SongDb.GetSongById(sid);
            }

            if (TryGetExtraValue(card.ExtraData, out var lvlRaw, "levelIdx", "levelIndex", "level_index") &&
                int.TryParse(lvlRaw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsedLvl) &&
                parsedLvl is >= 0 and <= 4)
            {
                levelIdx = parsedLvl;
            }
            else if (TryGetExtraValue(card.ExtraData, out var diffRaw, "difficulty") &&
                     MaiGroupRankService.TryParseStandaloneDifficulty(diffRaw.AsSpan(), out var parsedDiff))
            {
                levelIdx = parsedDiff;
            }
        }

        if (song is null && card.Payload is CompiledChartGuideState guideState)
        {
            if (long.TryParse(guideState.SongId, NumberStyles.Integer, CultureInfo.InvariantCulture, out var guideSid) && guideSid > 0)
            {
                song = SongDb.GetSongById(guideSid);
            }
            else if (!string.IsNullOrWhiteSpace(guideState.SongTitle))
            {
                song = FindUniqueSongByTitle(guideState.SongTitle);
            }

            if (levelIdx is null && guideState.LevelIndex is >= 0 and <= 4)
            {
                levelIdx = guideState.LevelIndex;
            }
        }

        if (song is null && card.ExtraData is not null &&
            TryGetExtraValue(card.ExtraData, out var songTitleRaw, "songTitle", "song_title"))
        {
            song = FindUniqueSongByTitle(songTitleRaw);
        }

        if (song is null && !string.IsNullOrWhiteSpace(card.Title))
        {
            var title = card.Title.Trim();
            const string versusPrefix = "单曲对战 ";
            if (title.StartsWith(versusPrefix, StringComparison.Ordinal))
            {
                title = title[versusPrefix.Length..].Trim();
            }

            song = FindUniqueSongByTitle(title);
        }

        return song is not null;
    }

    private MaiMaiSong? FindUniqueSongByTitle(string? title)
    {
        if (string.IsNullOrWhiteSpace(title)) return null;

        var trimmed = title.Trim();
        var exact = SongDb.SongList
            .Where(s => string.Equals(s.Title, trimmed, StringComparison.OrdinalIgnoreCase))
            .ToList();
        if (exact.Count == 1) return exact[0];

        var searched = SongDb.SearchSong(trimmed.AsMemory());
        return searched.Count == 1 ? searched[0] : null;
    }

    private static bool TryGetExtraValue(
        IReadOnlyDictionary<string, string> extra,
        [NotNullWhen(true)] out string? value,
        params string[] keys)
    {
        foreach (var key in keys)
        {
            if (extra.TryGetValue(key, out var direct) && !string.IsNullOrWhiteSpace(direct))
            {
                value = direct.Trim();
                return true;
            }

            foreach (var kv in extra)
            {
                if (string.Equals(kv.Key, key, StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(kv.Value))
                {
                    value = kv.Value.Trim();
                    return true;
                }
            }
        }

        value = null;
        return false;
    }

    private async Task ReplyGroupRankPagesAsync(
        Message message,
        int initialPage,
        int pageCount,
        Func<int, Task<string>> render)
    {
        var currentPage = Math.Clamp(initialPage, 1, Math.Max(1, pageCount));
        var renderedCache = new Dictionary<int, string>();

        var firstImage = await render(currentPage);
        renderedCache[currentPage] = firstImage;
        await message.ReplyWithIdAsync(MessageChain.FromImageB64(firstImage));

        if (pageCount <= 1) return;

        var key = (message.GroupInfo?.Id, message.Sender.Id);
        var timeProvider = Stage2TimeProvider ?? TimeProvider.System;
        var lastActiveAt = timeProvider.GetUtcNow();

        async Task<MarisaPluginTaskState> HandlePage(Message next)
        {
            if (timeProvider.GetUtcNow() - lastActiveAt > TimeSpan.FromMinutes(5))
            {
                return MarisaPluginTaskState.Canceled;
            }

            if (!next.IsPlainText()) return MarisaPluginTaskState.Canceled;

            var command = next.Command.Trim().ToString();
            if (!TryParseGroupRankPageTurn(command, currentPage, pageCount, out var targetPage, out var boundaryHint))
            {
                return MarisaPluginTaskState.Canceled;
            }

            lastActiveAt = timeProvider.GetUtcNow();
            if (boundaryHint is not null)
            {
                next.Reply(boundaryHint);
                return MarisaPluginTaskState.ToBeContinued;
            }

            if (!renderedCache.TryGetValue(targetPage, out var image))
            {
                image = await render(targetPage);
                renderedCache[targetPage] = image;
            }

            currentPage = targetPage;
            await next.ReplyWithIdAsync(MessageChain.FromImageB64(image));
            return MarisaPluginTaskState.ToBeContinued;
        }

        if (!DialogManager.TryAddDialog(key, HandlePage, this))
        {
            await Task.Yield();
            DialogManager.TryAddDialog(key, HandlePage, this);
        }
    }

    private static bool TryParseGroupRankPageTurn(
        string command,
        int currentPage,
        int pageCount,
        out int targetPage,
        out string? boundaryHint)
    {
        targetPage = 0;
        boundaryHint = null;
        if (string.IsNullOrWhiteSpace(command)) return false;

        var trimmed = command.Trim();
        if (trimmed is "下一页" or "下页")
        {
            if (currentPage >= pageCount)
            {
                boundaryHint = $"已经是最后一页了（第 {currentPage}/{pageCount} 页）";
                return true;
            }

            targetPage = currentPage + 1;
            return true;
        }

        if (trimmed is "上一页" or "上页")
        {
            if (currentPage <= 1)
            {
                boundaryHint = $"已经是第一页了（第 1/{pageCount} 页）";
                return true;
            }

            targetPage = currentPage - 1;
            return true;
        }

        if (trimmed.Length >= 2 && trimmed[0] is 'p' or 'P')
        {
            var numPart = trimmed[1..].Trim();
            if (numPart.Length > 0 && numPart.All(char.IsAsciiDigit) &&
                int.TryParse(numPart, NumberStyles.None, CultureInfo.InvariantCulture, out var parsedP) &&
                parsedP >= 1 && parsedP <= pageCount)
            {
                targetPage = parsedP;
                return true;
            }

            return false;
        }

        if (trimmed.Length >= 3 && trimmed[0] == '第' && trimmed[^1] == '页')
        {
            var numPart = trimmed[1..^1].Trim();
            if (numPart.Length > 0 && numPart.All(char.IsAsciiDigit) &&
                int.TryParse(numPart, NumberStyles.None, CultureInfo.InvariantCulture, out var parsedCn) &&
                parsedCn >= 1 && parsedCn <= pageCount)
            {
                targetPage = parsedCn;
                return true;
            }
        }

        return false;
    }

    #endregion
}
