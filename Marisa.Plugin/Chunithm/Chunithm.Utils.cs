using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;
using Marisa.Database;
using Marisa.Database.Entity.Plugin.Chunithm;
using Marisa.Plugin.Shared.Chunithm;
using Marisa.Plugin.Shared.Chunithm.DataFetcher;
using Marisa.Plugin.Shared.Dialog;
using Marisa.Plugin.Shared.DivingFish;
using Marisa.Plugin.Shared.Interface;
using Marisa.Plugin.Shared.Lxns;
using Marisa.Plugin.Shared.Util;
using Marisa.Plugin.Shared.Util.SongDb;
using Marisa.Plugin.Shared.Versus;

namespace Marisa.Plugin.Chunithm;

public partial class Chunithm
{
    private VersusBattle? _battle;

    internal Func<Message, bool, ResolvedPlayer>? ResolvePlayerOverride { get; set; }
    internal Func<Task<HashSet<string>>>? FetchLatestVersionsOverride { get; set; }
    internal BotCardSnapshotStore CardSnapshotStore { get; set; } = BotCardSnapshotStore.Default;
    internal PlayerSnapshotStore SnapshotStore { get; set; } = PlayerSnapshotStore.Default;
    internal TimeProvider Stage3TimeProvider { get; set; } = TimeProvider.System;

    VersusBattle ICanBattleWithOthers.Battle => _battle ??= new VersusBattle<ChunithmScore, ChunithmVersusChart>
    {
        CommandPrefix = "chu",
        ResolvePlayer = ResolveBattlePlayer,
        IsOpponentBindingError = error => error.Contains("OAuth", StringComparison.OrdinalIgnoreCase) ||
                                          error.Contains("绑定", StringComparison.Ordinal),
        SelectSingle = SelectVersusSingle,
        ParseRandom = ParseVersusRandom,
        ParseBatch = ParseVersusScope,
        MatchScope = query => ChunithmVersusScope.TryParse(query, SongDb.SongList, out _, out _),
        ChartKey = chart => chart.ScoreKey,
        VersionOf = VersusVersion,
        ReplySingle = async (message, chart, self, opponent) =>
        {
            var single = ChunithmVersusBatch.GetSingle(chart, self, opponent);
            var img = await ChunithmDraw.DrawVersus(single);
            var sentId = await message.ReplyWithIdAsync(MessageChain.FromImageB64(img));
            if (sentId is { } id)
            {
                BotCardSnapshotStore.Default.Record(
                    message.Location,
                    id,
                    BuildVersusSingleCardSnapshot(single, self.Qq, DateTimeOffset.UtcNow));
            }
        },
        ReplyBatch = async (message, title, version, sortLabel, charts, self, opponent) =>
        {
            var batch = new ChunithmVersusBatch(title, version, sortLabel, charts, self, opponent);
            await ReplyChunithmVersusPagesAsync(
                message,
                batch.PageCount,
                page => ChunithmDraw.DrawVersusBatch(batch, page),
                page => BuildVersusBatchCardSnapshot(batch, page, self.Qq, DateTimeOffset.UtcNow));
        },
        OpenRoom = OpenVersusRoom
    };

    private (VersusPlayerBinding<ChunithmScore>? Player, string? Error) ResolveBattlePlayer(Message message, long qq)
    {
        var (player, error) = ResolveVersusPlayer(message, qq);
        return (player is null ? null : new VersusPlayerBinding<ChunithmScore>(qq, () => FetchBattleData(player)), error);
    }

    private (ResolvedPlayer? Player, string? Error) ResolveVersusPlayer(Message message, long qq) =>
        ResolveScorePlayer(message, qq, "chu vs");

    private (ResolvedPlayer? Player, string? Error) ResolveScorePlayer(Message message, long qq, string command)
    {
        using var realm = BotDbContext.OpenRealm();
        var server = realm.All<ChunithmBind>().FirstOrDefault(x => x.UId == qq)?.ServerName;
        switch (server)
        {
            case "lxns" when LxnsTokenStore.GetToken(qq) is null:
                return (null, "请先使用 chu bind 选择 lxns 完成 OAuth 授权");
            case "lxns":
                return (new ResolvedPlayer(qq, null, qq == message.Sender.Id, GetDataFetcher("lxns", null)), null);
            case "DivingFish" or null when DivingFishOAuth.IsConfigured && DivingFishTokenStore.GetToken(qq, "chunithm") is null:
                return (null, "请先使用 chu bind 选择水鱼完成 OAuth 授权");
            case "DivingFish" or null:
                return (new ResolvedPlayer(qq, null, qq == message.Sender.Id, GetDataFetcher("DivingFish", null)), null);
            default:
                return (null, $"{command} 暂仅支持水鱼和落雪，请使用 chu bind 改绑");
        }
    }

    private static async Task<VersusFetchResult<ChunithmScore>> FetchBattleData(ResolvedPlayer player)
    {
        try
        {
            var data = await player.Fetcher.GetBattleData(player);
            if (player.Username is null && player.Qq > 0 && data.Scores.Count > 0)
            {
                _ = TrySaveChunithmPlayerSnapshotAsync(player, data.Scores);
            }
            return new VersusFetchResult<ChunithmScore>(new VersusPlayer<ChunithmScore>(player.Qq,
                string.IsNullOrWhiteSpace(data.Nickname) ? $"QQ {player.Qq}" : data.Nickname, data.Scores), null);
        }
        catch (HttpRequestException e)
        {
            return new VersusFetchResult<ChunithmScore>(null, UserFriendlyErrorFormatter.Format(e, "chu"));
        }
    }

    private static (List<ChunithmSong> Songs, int LevelIndex, bool Random) ResolveVersusQuery(SongDb<ChunithmSong> songs, string input)
        => VersusQueries.ResolveSongQuery(songs, input,
            query => ChunithmVersusScope.TryParseDifficulty(query, out var difficulty) ? difficulty : null,
            query => ChunithmVersusScope.TryStripDifficultyAffix(query, out var level, out var rest) ? (level, rest) : null);

    private static IReadOnlyList<ChunithmVersusChart> VersusLevelCharts(int level) => level == 5
        ? ChunithmVersusCatalog.WorldsEndCharts(LxnsDataFetcher.GetSharedSongList()).Values.ToArray()
        : ChunithmVersusCatalog.StandardCharts(LxnsDataFetcher.GetSharedSongList()).Where(x => x.LevelIndex == level).ToArray();

    private async Task<VersusSingleSelection<ChunithmVersusChart>?> SelectVersusSingle(Message message)
    {
        var selection = ResolveVersusQuery(SongDb, message.Command.Trim().ToString());
        var levelName = ChunithmSong.LevelLabel[selection.LevelIndex];
        if (selection.Random)
        {
            var randomCharts = VersusLevelCharts(selection.LevelIndex);
            var title = selection.LevelIndex == 3 ? "随机单曲" : $"随机单曲（{levelName}）";
            return new VersusSingleSelection<ChunithmVersusChart>(randomCharts, true, title, VersusVersion(randomCharts));
        }

        var song = await SongDb.MultiPageSelectResult(selection.Songs, message, false, true);
        if (song is null) return null;
        var cnSong = LxnsDataFetcher.GetSharedSongList().FirstOrDefault(x => x.Id == song.Id);
        IReadOnlyList<ChunithmVersusChart> charts = cnSong is null ? []
            : selection.LevelIndex == 5 ? ChunithmVersusCatalog.WorldsEndCharts([cnSong]).Values.OrderBy(x => x.ScoreKey.Id).ToArray()
            : ChunithmVersusCatalog.FindChart(cnSong, selection.LevelIndex) is { } chart ? [chart] : [];
        if (charts.Count == 0)
        {
            message.Reply($"国服暂未收录「{song.Title}」的 {levelName} 谱面");
            return null;
        }

        return new VersusSingleSelection<ChunithmVersusChart>(charts, false, $"{song.Title}（{levelName}）", VersusVersion(charts), "歌曲 ID 升序");
    }

    private VersusRandomSelection<ChunithmVersusChart>? ParseVersusRandom(Message message, string usage)
        => VersusQueries.ParseRandom(message, usage, 20,
            query => ChunithmVersusScope.TryParseDifficulty(query, out var difficulty) ? difficulty : null,
            VersusLevelCharts, ParseVersusScopeQuery,
            query => $"无法解析难度或范围：{query}；支持 BASIC～ULTIMA");

    private VersusBatchSelection<ChunithmVersusChart>? ParseVersusScope(Message message)
        => VersusQueries.ParseBatch(message, ParseVersusScopeQuery);

    private static (VersusScopeSelection<ChunithmVersusChart>? Scope, string? Error) ParseVersusScopeQuery(string query)
    {
        var songs = LxnsDataFetcher.GetSharedSongList();
        if (!ChunithmVersusScope.TryParse(query, songs, out var scope, out var error) || scope is null)
            return (null, error ?? $"无法解析范围：{query}");

        return (new VersusScopeSelection<ChunithmVersusChart>(
            ChunithmVersusScope.SelectCharts(scope, songs), scope.SortLabel), null);
    }

    private static string VersusVersion(IEnumerable<ChunithmVersusChart> charts)
    {
        var versions = charts.Select(x => x.Song.Version).Distinct(StringComparer.OrdinalIgnoreCase).Take(2).ToArray();
        return versions.Length == 1 ? versions[0] : string.Empty;
    }

    private void OpenVersusRoom(Message message, (long[] Joined, long[] Unbound) members,
        VersusRoomPlan<ChunithmVersusChart> plan, VersusRoomPresentation presentation)
    {
        VersusRoomSession.Open<ChunithmScore, ChunithmVersusChart, ChunithmVersusMulti>(
            this,
            message,
            members,
            plan,
            chart => chart.ScoreKey,
            chart => chart.Constant,
            (next, qq) => ResolveBattlePlayer(next, qq).Error,
            async (next, qq) =>
            {
                var (player, error) = ResolveBattlePlayer(next, qq);
                return player is null ? new VersusFetchResult<ChunithmScore>(null, error) : await player.Fetch();
            },
            (charts, players) => new ChunithmVersusMulti(plan.Title, presentation.Version, charts, players),
            result => result.ForRoom(),
            async (next, result, round, standings) =>
            {
                if (presentation.View == VersusRoomView.SingleSong)
                {
                    var img = await ChunithmDraw.DrawVersusMulti(result, round, standings);
                    var sentId = await next.ReplyWithIdAsync(MessageChain.FromImageB64(img));
                    if (sentId is { } id)
                    {
                        BotCardSnapshotStore.Default.Record(
                            next.Location,
                            id,
                            BuildVersusMultiCardSnapshot(result, page: 1, round, standings, isSingle: true, next.Sender.Id, DateTimeOffset.UtcNow));
                    }
                    return;
                }

                await ReplyChunithmVersusPagesAsync(
                    next,
                    result.PageCount,
                    page => ChunithmDraw.DrawVersusMultiBatch(result, page, round, standings),
                    page => BuildVersusMultiCardSnapshot(result, page, round, standings, isSingle: false, next.Sender.Id, DateTimeOffset.UtcNow));
            });
    }

    private async Task ReplyChunithmVersusPagesAsync(
        Message message,
        int pageCount,
        Func<int, Task<string>> render,
        Func<int, BotCardSnapshot> buildSnapshot)
    {
        var firstPage = await render(1);
        var firstId = await message.ReplyWithIdAsync(MessageChain.FromImageB64(firstPage));
        if (firstId is { } id1)
        {
            BotCardSnapshotStore.Default.Record(message.Location, id1, buildSnapshot(1));
        }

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
            var pageMsgId = await next.ReplyWithIdAsync(MessageChain.FromImageB64(image));
            if (pageMsgId is { } idN)
            {
                BotCardSnapshotStore.Default.Record(next.Location, idN, buildSnapshot(page));
            }

            return MarisaPluginTaskState.ToBeContinued;
        }
    }

    private static string DeviceBindingLabel(long qq)
    {
        var value = qq.ToString();
        return value.Length > 4 ? $"QQ {value[..2]}****{value[^2..]}" : $"QQ {value}";
    }

    private DataFetcher GetDataFetcher(string name, string? accessCode)
    {
        try
        {
            return name switch
            {
                "DivingFish" => new DivingFishDataFetcher(SongDb),
                "Louis"      => new LouisDataFetcher(SongDb),
                "lxns"       => new LxnsDataFetcher(SongDb),
                "RinNET" => new AllNetBasedNetDataFetcher(SongDb, "RinNET", "aqua.naominet.live",
                    ConfigurationManager.Configuration.Chunithm.RinNetKeyChip, accessCode!),
                "Aqua" => new AllNetBasedNetDataFetcher(SongDb, "Aqua", "aqua.msm.moe",
                    ConfigurationManager.Configuration.Chunithm.AllNetKeyChip, accessCode!),
                _ => Dns.GetHostAddresses(name).Length != 0
                    ? new AllNetBasedNetDataFetcher(SongDb, name, name,
                        ConfigurationManager.Configuration.Chunithm.AllNetKeyChip, accessCode!)
                    : throw new InvalidDataException("无效的服务器名：" + name)
            };
        }
        catch (Exception e) when (e is SocketException or ArgumentException)
        {
            throw new InvalidDataException("无效的服务器名：" + name);
        }
    }

    private static long GetBotSelfId() =>
        long.TryParse(ConfigurationManager.TryGetConfiguration()?.OneBot?.SelfId, out var id) ? id : 0L;

    internal static long? GetFirstEffectiveAtTarget(Message message)
    {
        var targets = message.EffectiveAtTargets(GetBotSelfId());
        return targets.Count > 0 ? targets[0] : null;
    }

    /// <summary>
    ///     解析查询目标：有效 @（自动过滤 @Bot 自身）优先，其次命令文本（仅当调用方允许把它当账号名时），否则发送者自己；
    ///     并按该 QQ 的本地绑定选定查分器。只查本地库，不发网络请求，fetcher 不再自己从消息里反推目标。
    /// </summary>
    private ResolvedPlayer ResolvePlayer(Message message, bool allowUsername = false)
    {
        if (ResolvePlayerOverride is not null)
        {
            return ResolvePlayerOverride(message, allowUsername);
        }

        var atTarget = GetFirstEffectiveAtTarget(message);

        // 账号名查询只有水鱼有公开接口（Louis 也支持按账号名查，但没启用）；账号名不代表本人，拿不到本人票据
        if (atTarget is null && allowUsername && !message.Command.IsWhiteSpace())
        {
            return new ResolvedPlayer(message.Sender.Id, message.Command.Trim().ToString(), false,
                GetDataFetcher("DivingFish", null));
        }

        var qq = atTarget ?? message.Sender.Id;

        return new ResolvedPlayer(qq, null, qq == message.Sender.Id, GetDataFetcher(qq));
    }

    /// <summary>按绑定选查分器：没绑定记录时按水鱼处理。</summary>
    private DataFetcher GetDataFetcher(long qq)
    {
        using var realm = BotDbContext.OpenRealm();

        var bind = realm.All<ChunithmBind>().FirstOrDefault(x => x.UId == qq);

        return bind == null ? GetDataFetcher("DivingFish", null) : GetDataFetcher(bind.ServerName, bind.AccessCode);
    }

    private async Task<(ResolvedPlayer Player, ChunithmRating Rating)> GetRatingWithPlayerAsync(Message message, bool b50 = false)
    {
        var player = ResolvePlayer(message, allowUsername: true);

        var rating = await player.Fetcher.GetRating(player);

        if (b50)
        {
            rating.IsB50 = true;
            return (player, rating);
        }

        // B30: 合并 best+recent，兜底避免查分器数据未合并
        var allScores = rating.Records.Best
            .Concat(rating.Records.Recent)
            .GroupBy(x => new { x.Id, x.LevelIndex })
            .Select(g => g.OrderByDescending(x => x.Achievement).First())
            .OrderByDescending(x => x.Rating)
            .Take(30)
            .ToArray();
        rating.Records.Best = allScores;
        rating.Records.Recent = [];
        rating.IsB50 = false;
        return (player, rating);
    }

    private async Task<ChunithmRating> GetRating(Message message, bool b50 = false)
        => (await GetRatingWithPlayerAsync(message, b50)).Rating;

    private async Task<(MessageChain Chain, ResolvedPlayer Player, ChunithmRating Rating)> GetRatingImgWithMetaAsync(Message message, bool b50 = false)
    {
        var (player, rating) = await GetRatingWithPlayerAsync(message, b50);
        var effectiveQq = player.Username is null && player.Qq > 0 ? player.Qq : (long?)null;
        var opSummary = await TryComputeBestScoresOpSummaryAsync(player, rating);

        var chain = MessageChain.FromImageB64(await ChunithmDraw.DrawBestScores(
            rating,
            b50,
            qq: effectiveQq,
            opSummary: opSummary,
            filteredTitle: rating.Title));
        return (chain, player, rating);
    }

    private async Task<MessageChain> GetRatingImg(Message message, bool b50 = false)
        => (await GetRatingImgWithMetaAsync(message, b50)).Chain;

    private async Task<ChunithmPlayerOpSummary?> TryComputeBestScoresOpSummaryAsync(
        ResolvedPlayer player,
        ChunithmRating rating,
        IReadOnlyDictionary<(long Id, int LevelIdx), ChunithmScore>? preloadedScores = null)
    {
        try
        {
            var songs = player.Fetcher.GetSongList();
            if (songs.Count == 0) return null;

            IReadOnlyDictionary<(long Id, int LevelIdx), ChunithmScore>? fullScores = preloadedScores;
            var canFetchFullScores = player.IsSelf ||
                                     (player.Fetcher is not LxnsDataFetcher &&
                                      !(player.Fetcher is DivingFishDataFetcher && DivingFishOAuth.IsConfigured));
            if (fullScores is null && canFetchFullScores)
            {
                try
                {
                    var fetched = await player.Fetcher.GetScores(player);
                    if (fetched.Count > 0)
                    {
                        fullScores = fetched;
                        if (player.Username is null && player.Qq > 0)
                        {
                            _ = TrySaveChunithmPlayerSnapshotAsync(
                                player,
                                fetched,
                                rating.Rating,
                                SnapshotStore,
                                Stage3TimeProvider);
                        }
                    }
                }
                catch (Exception ex)
                {
                    Logger.Debug(ex, "Skipping full-score OP summary fetch for BestScores; checking snapshot fallback.");
                }
            }

            if (fullScores is null && player.IsSelf && player.Username is null && player.Qq > 0)
            {
                var snap = await SnapshotStore.TryLoadAsync("chunithm", player.Qq).ConfigureAwait(false);
                if (snap is { Entries.Count: > 0 })
                {
                    fullScores = ReconstructScoresFromSnapshot(snap, songs);
                }
            }

            if (fullScores is { Count: > 0 })
            {
                return ChunithmOverPower.ComputePlayerOpSummary(songs, fullScores, rating.Rating);
            }

            return null;
        }
        catch (Exception ex)
        {
            Logger.Debug(ex, "Failed to compute OP summary for BestScores.");
            return null;
        }
    }

    public static Dictionary<(long Id, int LevelIdx), ChunithmScore> ReconstructScoresFromSnapshot(
        PlayerSnapshotDocument snap,
        IReadOnlyList<ChunithmSong> songs)
    {
        var songsById = new Dictionary<long, ChunithmSong>(songs.Count);
        foreach (var s in songs)
        {
            songsById.TryAdd(s.Id, s);
        }

        var result = new Dictionary<(long Id, int LevelIdx), ChunithmScore>(snap.Entries.Count);
        foreach (var entry in snap.Entries)
        {
            if (entry.Ach10000 <= 0) continue;

            var fc = entry.FcByte switch
            {
                4 => "alljusticecritical",
                3 => "alljustice",
                1 => "fullcombo",
                _ => ""
            };

            var constant = 0m;
            var title = "";
            var level = "";
            if (songsById.TryGetValue(entry.SongId, out var song))
            {
                title = song.Title;
                if (entry.LevelIdx >= 0 && entry.LevelIdx < song.Constants.Count)
                {
                    constant = (decimal)song.Constants[entry.LevelIdx];
                }
                if (entry.LevelIdx >= 0 && entry.LevelIdx < song.Levels.Count)
                {
                    level = song.Levels[entry.LevelIdx];
                }
            }

            result[(entry.SongId, entry.LevelIdx)] = new ChunithmScore
            {
                Id = entry.SongId,
                LevelIndex = entry.LevelIdx,
                LevelLabel = FormatChuDiff(entry.LevelIdx),
                Level = level,
                Title = title,
                Constant = constant,
                Achievement = entry.Ach10000,
                Fc = fc
            };
        }

        return result;
    }

    /// <summary>
    ///     b30/b50 的筛选版：先拉全量成绩，挑出满足 <paramref name="predicate" /> 的谱面，
    ///     再按曲目版本分成「旧 / 新」两组。b50 取旧 30 + 新 20（单侧版本范围自动合并前 50），b30 合并后按 rating 取前 30。
    /// </summary>
    private async Task<(ChunithmRating Rating, ChunithmPlayerOpSummary? OpSummary, bool Merged)> GetFilteredBestWithMetaAsync(
        ResolvedPlayer player,
        Func<ChunithmScore, bool> predicate,
        bool b50,
        Func<IReadOnlyList<ChunithmSong>, HashSet<string>, bool>? shouldMergeSingleSide = null
    )
    {
        var fetcher  = player.Fetcher;
        var rating   = await fetcher.GetRating(player);
        var scores   = await fetcher.GetScores(player);
        var songs    = fetcher.GetSongList();

        var realRating = rating.Records.Recent.Length > 0
            ? new ChunithmRating { IsB50 = true, Records = rating.Records }.Rating
            : rating.Rating;

        if (player.Username is null && player.Qq > 0 && scores.Count > 0)
        {
            _ = TrySaveChunithmPlayerSnapshotAsync(player, scores, realRating, SnapshotStore, Stage3TimeProvider);
        }

        var opSummary = songs.Count > 0
            ? ChunithmOverPower.ComputePlayerOpSummary(songs, scores, realRating)
            : null;

        var newest   = await (FetchLatestVersionsOverride?.Invoke() ?? DataFetcher.FetchLatestVersions());
        var versions = songs.GroupBy(song => song.Id).ToDictionary(g => g.Key, g => g.First().Version);

        var groups = scores.Values
            .Where(predicate)
            .GroupBy(score => newest.Contains(DataFetcher.NormalizeVersion(versions.GetValueOrDefault(score.Id, ""))))
            .ToList();

        var oldScores = groups.FirstOrDefault(g => !g.Key)?.OrderByDescending(s => s.Rating).ToArray() ?? [];
        var newScores = groups.FirstOrDefault(g => g.Key)?.OrderByDescending(s => s.Rating).ToArray() ?? [];

        var merged = b50 && shouldMergeSingleSide is not null && shouldMergeSingleSide(songs, newest);

        rating.IsB50 = b50;
        if (merged)
        {
            rating.Records = new Records
            {
                Best   = oldScores.Concat(newScores).OrderByDescending(s => s.Rating).Take(50).ToArray(),
                Recent = []
            };
        }
        else if (b50)
        {
            rating.Records = new Records
            {
                Best   = oldScores.Take(30).ToArray(),
                Recent = newScores.Take(20).ToArray()
            };
        }
        else
        {
            rating.Records = new Records
            {
                Best   = oldScores.Concat(newScores).OrderByDescending(s => s.Rating).Take(30).ToArray(),
                Recent = []
            };
        }

        return (rating, opSummary, merged);
    }

    #region 汇总查询的排序与筛选后缀

    private static string ParseSortFlag(ref string cmd)
    {
        if (cmd.EndsWith(" -d")) { cmd = cmd[..^3]; return "desc"; }
        if (cmd.EndsWith(" -a")) { cmd = cmd[..^3]; return "asc"; }
        return "";
    }

    private static readonly (string Flag, ChunithmChartFilter Filter)[] ChartFilterFlags =
    [
        ("--op",    ChunithmChartFilter.OverPower),
        ("--aj",    ChunithmChartFilter.AllJustice),
        ("--fc",    ChunithmChartFilter.FullCombo),
        ("--ajc",   ChunithmChartFilter.AllJusticeCritical),
        ("--ss",    ChunithmChartFilter.Ss),
        ("--ss+",   ChunithmChartFilter.SsPlus),
        ("--sss",   ChunithmChartFilter.Sss),
        ("--sss+",  ChunithmChartFilter.SssPlus),
        ("--!aj",   ChunithmChartFilter.NotAllJustice),
        ("--!fc",   ChunithmChartFilter.NotFullCombo),
        ("--!ajc",  ChunithmChartFilter.NotAllJusticeCritical),
        ("--!ss",   ChunithmChartFilter.NotSs),
        ("--!ss+",  ChunithmChartFilter.NotSsPlus),
        ("--!sss",  ChunithmChartFilter.NotSss),
        ("--!sss+", ChunithmChartFilter.NotSssPlus)
    ];

    /// <summary>剥掉末尾的单个后缀，整个命令只有后缀时也算。</summary>
    private static bool StripFlag(ref string cmd, string flag)
    {
        if (cmd.Equals(flag, StringComparison.Ordinal))
        {
            cmd = "";

            return true;
        }

        if (!cmd.EndsWith(" " + flag, StringComparison.Ordinal)) return false;

        cmd = cmd[..^(flag.Length + 1)];

        return true;
    }

    /// <summary>剥掉末尾的谱面筛选后缀，可以叠加。</summary>
    private static ChunithmChartFilter ParseChartFilterFlag(ref string cmd)
    {
        var filter = ChunithmChartFilter.None;

        while (true)
        {
            var stripped = false;

            foreach (var (flag, value) in ChartFilterFlags)
            {
                if (!StripFlag(ref cmd, flag)) continue;

                filter  |= value;
                stripped =  true;

                break;
            }

            if (!stripped) return filter;
        }
    }

    /// <summary>同时解析排序与谱面筛选后缀，两类后缀的先后顺序随意。</summary>
    private static (string Sort, ChunithmChartFilter Filter) ParseSummaryFlags(ref string cmd)
    {
        var sort    = "";
        var filter  = ChunithmChartFilter.None;
        var changed = true;

        while (changed)
        {
            var before = cmd;

            var current = ParseSortFlag(ref cmd);
            if (current.Length > 0) sort = current;

            filter |= ParseChartFilterFlag(ref cmd);

            changed = cmd.Length != before.Length;
        }

        return (sort, filter);
    }

    #endregion

    #region 汇总图的标题

    private static readonly string[] ComboRankNames = ["FC", "AJ", "AJC"];
    private static readonly string[] ScoreRankNames = ["SS", "SS+", "SSS", "SSS+"];

    private static readonly ChunithmChartFilter[] ComboFlags =
        [ChunithmChartFilter.FullCombo, ChunithmChartFilter.AllJustice, ChunithmChartFilter.AllJusticeCritical];

    private static readonly ChunithmChartFilter[] NotComboFlags =
        [ChunithmChartFilter.NotFullCombo, ChunithmChartFilter.NotAllJustice, ChunithmChartFilter.NotAllJusticeCritical];

    private static readonly ChunithmChartFilter[] ScoreFlags =
        [ChunithmChartFilter.Ss, ChunithmChartFilter.SsPlus, ChunithmChartFilter.Sss, ChunithmChartFilter.SssPlus];

    private static readonly ChunithmChartFilter[] NotScoreFlags =
        [ChunithmChartFilter.NotSs, ChunithmChartFilter.NotSsPlus, ChunithmChartFilter.NotSss, ChunithmChartFilter.NotSssPlus];

    /// <summary>汇总图顶部的标题：类别 参数 筛选条件 完成表，没有筛选条件时省掉那一段。</summary>
    private static string SummaryTitle(string category, string argument, ChunithmChartFilter filter)
    {
        var parts = new List<string> { category, argument };

        if (DescribeChartFilter(filter) is { Length: > 0 } filterText) parts.Add(filterText);

        parts.Add("完成表");

        return string.Join(' ', parts);
    }

    /// <summary>把筛选后缀归纳成一句话，只保留有信息量的部分：冗余的取最严格的那个，区间写成 A~B。</summary>
    private static string DescribeChartFilter(ChunithmChartFilter filter)
    {
        var parts = new List<string>();

        if ((filter & ChunithmChartFilter.OverPower) != 0) parts.Add("OP对象");

        if (DescribeRankSpan(filter, ComboFlags, NotComboFlags, ComboRankNames) is { Length: > 0 } combo) parts.Add(combo);
        if (DescribeRankSpan(filter, ScoreFlags, NotScoreFlags, ScoreRankNames) is { Length: > 0 } span) parts.Add(span);

        return string.Concat(parts);
    }

    /// <summary>
    ///     把一组「≥ 某档」的正向后缀和「&lt; 某档」的取反后缀归纳成区间：
    ///     `SS`（仅 SS）/ `SS~SSS+`（SS 及以上）/ `SS~SSS`（SS 到 SSS）/ `未SS`（没到 SS）。
    /// </summary>
    private static string DescribeRankSpan(
        ChunithmChartFilter filter,
        IReadOnlyList<ChunithmChartFilter> yes,
        IReadOnlyList<ChunithmChartFilter> no,
        IReadOnlyList<string> names)
    {
        var lower = -1;
        for (var i = 0; i < names.Count; i++)
        {
            if ((filter & yes[i]) != 0) lower = i;
        }

        var exclusive = int.MaxValue;
        for (var i = 0; i < names.Count; i++)
        {
            if ((filter & no[i]) != 0) exclusive = i;
        }

        var top   = names.Count - 1;
        var upper = exclusive - 1;

        if (lower >= 0)
        {
            if (exclusive == int.MaxValue) return lower == top ? names[top] : $"{names[lower]}~{names[top]}";
            if (upper < lower) return "无";

            return upper == lower ? names[lower] : $"{names[lower]}~{names[upper]}";
        }

        return exclusive == int.MaxValue ? "" : $"未{names[exclusive]}";
    }

    #endregion

    #region BotCardSnapshot & 紧凑玩家成绩快照

    internal static string ResolvePlayerDisplayName(Message message, ResolvedPlayer player)
    {
        if (!string.IsNullOrWhiteSpace(player.Username)) return player.Username.Trim();
        if (player.IsSelf && !string.IsNullOrWhiteSpace(message.Sender.Name)) return message.Sender.Name.Trim();

        if (message.MessageChain is not null)
        {
            foreach (var at in message.MessageChain.Messages.OfType<MessageDataAt>())
            {
                if (at.Target == player.Qq && !string.IsNullOrWhiteSpace(at.Display))
                {
                    return at.Display.Trim().TrimStart('@');
                }
            }
        }

        return $"QQ {player.Qq}";
    }

    private static string InferSourceName(DataFetcher fetcher) => fetcher switch
    {
        LxnsDataFetcher => "Lxns",
        DivingFishDataFetcher => "DivingFish",
        LouisDataFetcher => "Louis",
        _ => fetcher.GetType().Name.Replace("DataFetcher", "", StringComparison.Ordinal)
    };

    public static double CalcOverPowerS(double constant, int score)
    {
        if (score < 500_000) return 0;

        if (score < 800_000)
        {
            if (constant <= 5.0) return 0;
            var cells = Math.Floor((score - 500_000) / (6000.0 / (constant - 5.0)));
            return (0.0 * 5.0 + cells * 0.05) * 200.0;
        }
        if (score < 900_000)
        {
            if (constant <= 5.0) return 0;
            var cells = Math.Floor((score - 800_000) / (2000.0 / (constant - 5.0)));
            return (((constant - 5.0) / 2.0) * 5.0 + cells * 0.05) * 200.0;
        }
        if (score < 975_000)
        {
            var cells = Math.Floor((score - 900_000) / 150.0);
            return ((constant - 5.0) * 5.0 + cells * 0.05) * 200.0;
        }
        if (score < 1_000_000)
        {
            var cells = Math.Floor((score - 975_000) / 250.0);
            return (constant * 5.0 + cells * 0.05) * 200.0;
        }
        if (score < 1_005_000)
        {
            var cells = Math.Floor((score - 1_000_000) / 10.0);
            return ((constant + 1.0) * 5.0 + cells * 0.005) * 200.0;
        }
        if (score < 1_007_500)
        {
            var cells = Math.Floor((score - 1_005_000) / 5.0);
            return ((constant + 1.5) * 5.0 + cells * 0.005) * 200.0;
        }

        var topCells = Math.Floor((Math.Min(score, ChunithmScore.AchievementMax) - 1_007_500) / (10.0 / 3.0));
        return ((constant + 2.0) * 5.0 + topCells * 0.005) * 200.0;
    }

    public static double CalcOverPower(ChunithmScore? score, double constant)
    {
        if (score is null || score.Achievement <= 0) return 0;
        var opS = CalcOverPowerS(constant, score.Achievement);
        var opR = 0.0;
        if (score.IsFullCombo) opR = 100.0;
        if (score.IsAllJustice) opR = 200.0;
        if (score.IsAllJusticeCritical) opR = 250.0;
        return (opS + opR) / 200.0;
    }

    public static double CalcMaxOverPower(double constant)
        => (CalcOverPowerS(constant, ChunithmScore.AchievementMax) + 250.0) / 200.0;

    private static string FormatChuScoreBadge(ChunithmScore sc)
    {
        if (sc.IsAllJusticeCritical) return "AJC";
        if (sc.IsAllJustice) return "AJ";
        if (sc.IsFullCombo) return "FC";
        return "";
    }

    private static string FormatChuDiff(long levelIdx, string? label = null)
    {
        if (!string.IsNullOrWhiteSpace(label)) return label;
        return levelIdx >= 0 && levelIdx < ChunithmSong.LevelLabel.Count
            ? ChunithmSong.LevelLabel[(int)levelIdx]
            : $"Lv{levelIdx}";
    }

    public static BotCardSnapshot BuildB50CardSnapshot(
        ChunithmRating rating,
        long? ownerQq,
        string? targetUsername,
        DateTimeOffset capturedAtUtc)
    {
        var normalizedUser = string.IsNullOrWhiteSpace(targetUsername) ? null : targetUsername.Trim();
        var effectiveQq = normalizedUser is not null ? null : (ownerQq is > 0 ? ownerQq : null);
        var ownerName = !string.IsNullOrWhiteSpace(rating.Username)
            ? rating.Username.Trim()
            : (normalizedUser ?? (effectiveQq?.ToString(CultureInfo.InvariantCulture) ?? "未知玩家"));

        var title = !string.IsNullOrWhiteSpace(rating.Title)
            ? $"中二节奏 {rating.Title.Trim()}"
            : (rating.IsB50 ? "中二节奏 B50" : "中二节奏 B30");

        var best = rating.Records.Best ?? [];
        var recent = rating.Records.Recent ?? [];
        var bestAj = best.Count(s => s.IsAllJustice);
        var bestAjc = best.Count(s => s.IsAllJusticeCritical);
        var recentAj = recent.Count(s => s.IsAllJustice);
        var recentAjc = recent.Count(s => s.IsAllJusticeCritical);

        var sb = new StringBuilder(768);
        sb.Append($"玩家: {ownerName} | 来源: {(string.IsNullOrWhiteSpace(rating.DataSource) ? "未知" : rating.DataSource)} | 卡片: {title}");
        if (rating.IsB50)
        {
            sb.AppendLine()
              .Append($"Rating: {rating.Rating:F2} | B30均分: {rating.B30:F2} ({best.Length}首, AJ:{bestAj}/AJC:{bestAjc}) | N20均分: {rating.R20:F2} ({recent.Length}首, AJ:{recentAj}/AJC:{recentAjc})");
        }
        else
        {
            sb.AppendLine()
              .Append($"Rating: {rating.Rating:F2} | B30均分: {rating.B30:F2} ({best.Length}首, AJ:{bestAj}/AJC:{bestAjc})");
        }

        if (best.Length > 0)
        {
            var bMin = best.Min(s => s.Rating);
            var bMax = best.Max(s => s.Rating);
            sb.Append($" | B30范围: {bMin:F2}~{bMax:F2}");
            sb.AppendLine().Append("B30前列: ").Append(string.Join("；", best.Take(8).Select(FormatCompactChuScore)));
            if (best.Length > 10)
            {
                sb.AppendLine().Append("B30地板: ").Append(string.Join("；", best.Skip(Math.Max(8, best.Length - 3)).Select(FormatCompactChuScore)));
            }
        }

        if (rating.IsB50 && recent.Length > 0)
        {
            sb.AppendLine().Append("N20前列: ").Append(string.Join("；", recent.Take(6).Select(FormatCompactChuScore)));
        }

        var extra = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["rating"] = rating.Rating.ToString("F2", CultureInfo.InvariantCulture),
            ["isB50"] = rating.IsB50 ? "true" : "false"
        };
        if (!string.IsNullOrWhiteSpace(rating.DataSource)) extra["source"] = rating.DataSource;
        if (!string.IsNullOrWhiteSpace(normalizedUser)) extra["targetUsername"] = normalizedUser;

        return new BotCardSnapshot(
            Kind: BotCardKind.ChunithmB50,
            Game: "chunithm",
            OwnerQq: effectiveQq,
            OwnerName: ownerName,
            Title: title,
            StructuredSummary: sb.ToString(),
            CapturedAtUtc: capturedAtUtc.ToUniversalTime(),
            ExtraData: extra);
    }

    private static string FormatCompactChuScore(ChunithmScore sc)
    {
        var badge = FormatChuScoreBadge(sc);
        var badgePart = string.IsNullOrEmpty(badge) ? "" : $"[{badge}]";
        return $"{sc.Title}({FormatChuDiff(sc.LevelIndex, sc.LevelLabel)} {sc.Constant:F1}) {sc.Achievement} Ra:{sc.Rating:F2}{badgePart}";
    }

    public static BotCardSnapshot BuildOpCardSnapshot(
        string scopeLabel,
        IReadOnlyList<(double Constant, int LevelIdx, ChunithmSong Song)> charts,
        IReadOnlyDictionary<(long Id, int LevelIdx), ChunithmScore> scores,
        long? ownerQq,
        string ownerName,
        DateTimeOffset capturedAtUtc)
    {
        // Aggregate per song matching Chunithm OP rules (op_common.ts):
        // each song's max OP uses its highest constant in the slice, and current OP uses its highest-OP chart in the slice.
        var perSong = new Dictionary<long, (ChunithmSong Song, double MaxDs, int MaxDsLevelIdx, double BestOp, int BestLevelIdx, ChunithmScore? BestScore)>();

        foreach (var (constant, levelIdx, song) in charts)
        {
            if (constant <= 0) continue;
            scores.TryGetValue((song.Id, levelIdx), out var sc);
            var op = sc is not null && sc.Achievement > 0 ? CalcOverPower(sc, constant) : 0.0;

            if (!perSong.TryGetValue(song.Id, out var cur))
            {
                perSong[song.Id] = (song, constant, levelIdx, op, levelIdx, sc is { Achievement: > 0 } ? sc : null);
            }
            else
            {
                var maxDs = constant > cur.MaxDs ? constant : cur.MaxDs;
                var maxDsIdx = constant > cur.MaxDs ? levelIdx : cur.MaxDsLevelIdx;
                if (sc is { Achievement: > 0 } && (cur.BestScore is null || op > cur.BestOp))
                {
                    perSong[song.Id] = (song, maxDs, maxDsIdx, op, levelIdx, sc);
                }
                else
                {
                    perSong[song.Id] = cur with { MaxDs = maxDs, MaxDsLevelIdx = maxDsIdx };
                }
            }
        }

        var totalSongs = perSong.Count;
        var played = 0;
        var sss = 0;
        var sssp = 0;
        var fc = 0;
        var aj = 0;
        var ajc = 0;
        var curOpSum = 0.0;
        var maxOpSum = 0.0;

        var gaps = new List<(string Title, string Diff, double Ds, int Ach, double CurOp, double MaxOp, double Gap)>();
        var highlights = new List<(string Title, string Diff, double Ds, int Ach, double CurOp, string Badge)>();

        foreach (var (_, entry) in perSong)
        {
            var maxOp = CalcMaxOverPower(entry.MaxDs);
            maxOpSum += maxOp;
            var displayIdx = entry.BestScore is not null ? entry.BestLevelIdx : entry.MaxDsLevelIdx;
            var diff = displayIdx >= 0 && displayIdx < entry.Song.DiffNames.Count
                ? entry.Song.DiffNames[displayIdx]
                : FormatChuDiff(displayIdx);

            if (entry.BestScore is { } sc)
            {
                played++;
                if (sc.Achievement >= ChunithmScore.RankSss) sss++;
                if (sc.Achievement >= ChunithmScore.RankSssp) sssp++;
                if (sc.IsFullCombo) fc++;
                if (sc.IsAllJustice) aj++;
                if (sc.IsAllJusticeCritical) ajc++;

                curOpSum += entry.BestOp;
                var gap = Math.Max(0, maxOp - entry.BestOp);
                if (gap > 0.01)
                {
                    gaps.Add((entry.Song.Title, diff, entry.MaxDs, sc.Achievement, entry.BestOp, maxOp, gap));
                }
                highlights.Add((entry.Song.Title, diff, entry.MaxDs, sc.Achievement, entry.BestOp, FormatChuScoreBadge(sc)));
            }
            else
            {
                gaps.Add((entry.Song.Title, diff, entry.MaxDs, 0, 0, maxOp, maxOp));
            }
        }

        var pct = maxOpSum > 0 ? curOpSum / maxOpSum * 100.0 : 0.0;
        var sb = new StringBuilder(640);
        sb.Append($"玩家: {ownerName} | 范围: {scopeLabel}");
        sb.AppendLine()
          .Append($"OP: {curOpSum:F2} / {maxOpSum:F2} ({pct:F2}%, 距理论差 {Math.Max(0, maxOpSum - curOpSum):F2})");
        sb.AppendLine()
          .Append($"曲目: {totalSongs} 首 (已打 {played}, 未打 {totalSongs - played}) | SSS+:{sssp} SSS:{sss} | AJC:{ajc} AJ:{aj} FC:{fc}");

        if (highlights.Count > 0)
        {
            sb.AppendLine().Append("高OP代表: ").Append(string.Join("；",
                highlights.OrderByDescending(x => x.CurOp).ThenByDescending(x => x.Ds).Take(5)
                    .Select(x => $"{x.Title}({x.Diff} {x.Ds:F1}) {x.Ach} OP:{x.CurOp:F2}{(string.IsNullOrEmpty(x.Badge) ? "" : $"[{x.Badge}]")}")));
        }

        if (gaps.Count > 0)
        {
            sb.AppendLine().Append("OP可提空间最大: ").Append(string.Join("；",
                gaps.OrderByDescending(x => x.Gap).ThenByDescending(x => x.Ds).Take(5)
                    .Select(x => $"{x.Title}({x.Diff} {x.Ds:F1}) {(x.Ach > 0 ? x.Ach.ToString(CultureInfo.InvariantCulture) : "未打")} 差{x.Gap:F2}")));
        }

        return new BotCardSnapshot(
            Kind: BotCardKind.ChunithmOp,
            Game: "chunithm",
            OwnerQq: ownerQq is > 0 ? ownerQq : null,
            OwnerName: ownerName,
            Title: $"中二节奏 OP统计 ({scopeLabel})",
            StructuredSummary: sb.ToString(),
            CapturedAtUtc: capturedAtUtc.ToUniversalTime(),
            ExtraData: new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["scope"] = scopeLabel,
                ["currentOp"] = curOpSum.ToString("F2", CultureInfo.InvariantCulture),
                ["maxOp"] = maxOpSum.ToString("F2", CultureInfo.InvariantCulture),
                ["opPct"] = pct.ToString("F2", CultureInfo.InvariantCulture)
            });
    }

    public static BotCardSnapshot BuildOpHowToCardSnapshot(
        ChunithmOpHowToReport report,
        long? ownerQq,
        string ownerName,
        string? targetUsername,
        DateTimeOffset capturedAtUtc)
    {
        var normalizedUser = string.IsNullOrWhiteSpace(targetUsername) ? null : targetUsername.Trim();
        var effectiveQq = normalizedUser is not null ? null : (ownerQq is > 0 ? ownerQq : null);
        var displayName = string.IsNullOrWhiteSpace(ownerName)
            ? (normalizedUser ?? (effectiveQq?.ToString(CultureInfo.InvariantCulture) ?? "未知玩家"))
            : ownerName.Trim();

        var extra = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["scope"] = "op-howto",
            ["currentOp"] = report.CurrentOp.ToString("F2", CultureInfo.InvariantCulture),
            ["maxOp"] = report.MaxOp.ToString("F2", CultureInfo.InvariantCulture),
            ["opPct"] = report.OpPercent.ToString("F2", CultureInfo.InvariantCulture),
            ["rating"] = report.CurrentRating.ToString("F2", CultureInfo.InvariantCulture)
        };
        if (report.AchievedTiers.Count > 0)
        {
            extra["currentTier"] = report.AchievedTiers[^1].Name;
        }
        if (report.NextTier is not null)
        {
            extra["nextTier"] = report.NextTier.Tier.Name;
            extra["opNeeded"] = report.NextTier.OpNeeded.ToString("F2", CultureInfo.InvariantCulture);
            extra["missingRankCharts"] = report.NextTier.MissingRankChartCount.ToString(CultureInfo.InvariantCulture);
        }
        if (!string.IsNullOrWhiteSpace(normalizedUser))
        {
            extra["targetUsername"] = normalizedUser;
        }

        return new BotCardSnapshot(
            Kind: BotCardKind.ChunithmOp,
            Game: "chunithm",
            OwnerQq: effectiveQq,
            OwnerName: displayName,
            Title: "中二节奏 OP 底板推进指南",
            StructuredSummary: $"玩家: {displayName}\n{report.FormatSummaryText()}",
            CapturedAtUtc: capturedAtUtc.ToUniversalTime(),
            ExtraData: extra);
    }

    public static BotCardSnapshot BuildSummaryCardSnapshot(
        string summaryTitle,
        IReadOnlyList<IGrouping<string, (double Constant, int LevelIdx, ChunithmSong Song)>> grouped,
        IReadOnlyDictionary<(long Id, int LevelIdx), ChunithmScore> scores,
        long? ownerQq,
        string ownerName,
        DateTimeOffset capturedAtUtc)
    {
        var allCharts = grouped.SelectMany(g => g).ToList();
        var total = allCharts.Count;
        var played = 0;
        var ss = 0;
        var ssp = 0;
        var sss = 0;
        var sssp = 0;
        var fc = 0;
        var aj = 0;
        var ajc = 0;
        long scoreSum = 0;

        var topScored = new List<(string Title, string Diff, double Ds, int Ach, string Badge)>();
        var lowOrUnplayed = new List<(string Title, string Diff, double Ds, int Ach)>();

        foreach (var (constant, levelIdx, song) in allCharts)
        {
            var diff = levelIdx >= 0 && levelIdx < song.DiffNames.Count ? song.DiffNames[levelIdx] : FormatChuDiff(levelIdx);
            if (scores.TryGetValue((song.Id, levelIdx), out var sc) && sc.Achievement > 0)
            {
                played++;
                scoreSum += sc.Achievement;
                if (sc.Achievement >= ChunithmScore.RankSs) ss++;
                if (sc.Achievement >= ChunithmScore.RankSsp) ssp++;
                if (sc.Achievement >= ChunithmScore.RankSss) sss++;
                if (sc.Achievement >= ChunithmScore.RankSssp) sssp++;
                if (sc.IsFullCombo) fc++;
                if (sc.IsAllJustice) aj++;
                if (sc.IsAllJusticeCritical) ajc++;

                topScored.Add((song.Title, diff, constant, sc.Achievement, FormatChuScoreBadge(sc)));
                if (sc.Achievement < ChunithmScore.RankSss)
                {
                    lowOrUnplayed.Add((song.Title, diff, constant, sc.Achievement));
                }
            }
            else
            {
                lowOrUnplayed.Add((song.Title, diff, constant, 0));
            }
        }

        var avgScore = played > 0 ? scoreSum / played : 0;
        var sb = new StringBuilder(640);
        sb.Append($"玩家: {ownerName} | 完成表: {summaryTitle}");
        sb.AppendLine()
          .Append($"谱面: {total} 张 (已打 {played}, 未打 {total - played}, 均分 {avgScore})");
        sb.AppendLine()
          .Append($"评级: SSS+:{sssp} SSS:{sss} SS+:{ssp} SS:{ss} | 灯: AJC:{ajc} AJ:{aj} FC:{fc}");

        if (grouped.Count > 0)
        {
            var grpText = string.Join("；", grouped.Take(8).Select(g =>
            {
                var gList = g.ToList();
                var gPlayed = gList.Count(x => scores.TryGetValue((x.Song.Id, x.LevelIdx), out var s) && s.Achievement > 0);
                var gSss = gList.Count(x => scores.TryGetValue((x.Song.Id, x.LevelIdx), out var s) && s.Achievement >= ChunithmScore.RankSss);
                var gAj = gList.Count(x => scores.TryGetValue((x.Song.Id, x.LevelIdx), out var s) && s.IsAllJustice);
                return $"{g.Key}({gPlayed}/{gList.Count}, SSS:{gSss}, AJ:{gAj})";
            }));
            sb.AppendLine().Append("分组进度: ").Append(grpText);
        }

        if (topScored.Count > 0)
        {
            sb.AppendLine().Append("高分代表: ").Append(string.Join("；",
                topScored.OrderByDescending(x => x.Ach).ThenByDescending(x => x.Ds).Take(5)
                    .Select(x => $"{x.Title}({x.Diff} {x.Ds:F1}) {x.Ach}{(string.IsNullOrEmpty(x.Badge) ? "" : $"[{x.Badge}]")}")));
        }

        if (lowOrUnplayed.Count > 0)
        {
            sb.AppendLine().Append("未SSS/未打缺口: ").Append(string.Join("；",
                lowOrUnplayed.OrderByDescending(x => x.Ds).ThenBy(x => x.Ach).Take(5)
                    .Select(x => $"{x.Title}({x.Diff} {x.Ds:F1}) {(x.Ach > 0 ? x.Ach.ToString(CultureInfo.InvariantCulture) : "未打")}")));
        }

        return new BotCardSnapshot(
            Kind: BotCardKind.ChunithmSummary,
            Game: "chunithm",
            OwnerQq: ownerQq is > 0 ? ownerQq : null,
            OwnerName: ownerName,
            Title: $"中二节奏 {summaryTitle}",
            StructuredSummary: sb.ToString(),
            CapturedAtUtc: capturedAtUtc.ToUniversalTime(),
            ExtraData: new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["totalCharts"] = total.ToString(CultureInfo.InvariantCulture),
                ["playedCharts"] = played.ToString(CultureInfo.InvariantCulture),
                ["sssCount"] = sss.ToString(CultureInfo.InvariantCulture),
                ["ajCount"] = aj.ToString(CultureInfo.InvariantCulture)
            });
    }

    public static BotCardSnapshot BuildVersusSingleCardSnapshot(
        ChunithmVersusBatch.SingleData data,
        long? ownerQq,
        DateTimeOffset capturedAtUtc)
    {
        var p0 = data.Players.Count > 0 ? data.Players[0] : null;
        var p1 = data.Players.Count > 1 ? data.Players[1] : null;
        var winner = data.WinnerIndex switch
        {
            0 => p0?.Name ?? "左方",
            1 => p1?.Name ?? "右方",
            _ => "平局/未分胜负"
        };

        string FormatSide(ChunithmVersusBatch.SinglePlayer? p)
        {
            if (p is null) return "未知";
            if (!p.Played || p.Score.Score is null) return $"{p.Name}: 未游玩";
            var fcPart = string.IsNullOrWhiteSpace(p.Score.FullCombo) ? "" : $"[{p.Score.FullCombo}]";
            var raPart = p.Score.Rating.HasValue ? $" Ra:{p.Score.Rating.Value:F2}" : "";
            return $"{p.Name}: {p.Score.Score.Value}({p.Score.Rank?.ToUpperInvariant()}){raPart}{fcPart}";
        }

        var diffText = p0?.Score.Score is { } s0 && p1?.Score.Score is { } s1
            ? $" | 分差: {Math.Abs(s0 - s1)}"
            : "";

        var summary = $"单曲对战: {data.Song.Title} ({data.LevelName} {data.Constant:F1})\n" +
                      $"{FormatSide(p0)} VS {FormatSide(p1)}\n" +
                      $"胜者: {winner}{diffText}";

        return new BotCardSnapshot(
            Kind: BotCardKind.ChunithmVersus,
            Game: "chunithm",
            OwnerQq: ownerQq is > 0 ? ownerQq : null,
            OwnerName: p0?.Name ?? "玩家",
            Title: $"中二对战 · {data.Song.Title}",
            StructuredSummary: summary,
            CapturedAtUtc: capturedAtUtc.ToUniversalTime());
    }

    public static BotCardSnapshot BuildVersusBatchCardSnapshot(
        ChunithmVersusBatch batch,
        int page,
        long? ownerQq,
        DateTimeOffset capturedAtUtc)
    {
        var pageData = batch.GetPage(page);
        var leftName = pageData.Players.Count > 0 ? pageData.Players[0].Name : "左方";
        var rightName = pageData.Players.Count > 1 ? pageData.Players[1].Name : "右方";
        var s = pageData.Summary;

        var sb = new StringBuilder(640);
        sb.Append($"中二批量对战: {pageData.Scope} (第 {pageData.Page}/{batch.PageCount} 页, 共 {pageData.TotalCharts} 谱)");
        sb.AppendLine()
          .Append($"{leftName} vs {rightName} | 战绩: {leftName} 胜 {s.LeftWins}, {rightName} 胜 {s.RightWins}, 平 {s.Draws}, 双未打 {s.Unplayed}");

        if (pageData.Rows.Count > 0)
        {
            sb.AppendLine().Append("本页曲目: ").Append(string.Join("；", pageData.Rows.Take(10).Select(r =>
            {
                var lStr = r.Left.Score?.ToString(CultureInfo.InvariantCulture) ?? "未打";
                var rStr = r.Right.Score?.ToString(CultureInfo.InvariantCulture) ?? "未打";
                return $"{r.Title}({r.LevelName} {r.Constant:F1}) {lStr} vs {rStr} [{r.Outcome}]";
            })));
        }

        return new BotCardSnapshot(
            Kind: BotCardKind.ChunithmVersus,
            Game: "chunithm",
            OwnerQq: ownerQq is > 0 ? ownerQq : null,
            OwnerName: leftName,
            Title: $"中二对战 · {pageData.Scope}",
            StructuredSummary: sb.ToString(),
            CapturedAtUtc: capturedAtUtc.ToUniversalTime());
    }

    public static BotCardSnapshot BuildVersusMultiCardSnapshot(
        ChunithmVersusMulti multi,
        int page,
        int round,
        IReadOnlyList<VersusStanding> standings,
        bool isSingle,
        long? ownerQq,
        DateTimeOffset capturedAtUtc)
    {
        var sb = new StringBuilder(640);
        var roundLabel = round > 0 ? $" 第{round}轮" : "";
        sb.Append($"中二多人对战: {multi.Title}{roundLabel} ({multi.Players.Count}人, 共 {multi.Rows.Count} 谱)");

        var pageData = isSingle ? null : multi.GetPage(page, round, standings);
        if (isSingle)
        {
            var single = multi.GetSingle(round, standings);
            sb.AppendLine().Append($"曲目: {single.Chart.Song.Title} ({single.Chart.LevelName} {single.Chart.Constant:F1})");
            sb.AppendLine().Append("排名: ").Append(string.Join("；", single.Players.Select(p =>
                $"#{p.Place?.ToString(CultureInfo.InvariantCulture) ?? "-"} {p.Name} {(p.Score.Score?.ToString(CultureInfo.InvariantCulture) ?? "未打")}")));
        }
        else if (pageData is not null)
        {
            sb.AppendLine().Append("本轮积分: ").Append(string.Join("；", pageData.Players.Select(p =>
                $"#{p.Place} {p.Name} {p.Points:0.#}分")));
            if (pageData.Rows.Count > 0)
            {
                sb.AppendLine().Append($"第{pageData.Page}/{multi.PageCount}页曲目: ").Append(string.Join("；",
                    pageData.Rows.Take(8).Select(r => $"{r.Song.Title}({r.LevelName} {r.Constant:F1})")));
            }
        }

        return new BotCardSnapshot(
            Kind: BotCardKind.ChunithmVersus,
            Game: "chunithm",
            OwnerQq: ownerQq is > 0 ? ownerQq : null,
            OwnerName: multi.Players.Count > 0 ? multi.Players[0].Name : "房间玩家",
            Title: $"中二多人对战 · {multi.Title}",
            StructuredSummary: sb.ToString(),
            CapturedAtUtc: capturedAtUtc.ToUniversalTime());
    }

    public static PlayerSnapshotDocument BuildChunithmSnapshotDocument(
        long qq,
        IReadOnlyDictionary<(long Id, int LevelIdx), ChunithmScore> scores,
        DateTimeOffset capturedAtUtc,
        string? source = null,
        decimal? ratingOverride = null)
    {
        ArgumentNullException.ThrowIfNull(scores);

        var entries = new List<CompactChartSnapshotEntry>(scores.Count);
        foreach (var ((songId, levelIdx), sc) in scores)
        {
            byte fcByte = sc.IsAllJusticeCritical ? (byte)4 : sc.IsAllJustice ? (byte)3 : sc.IsFullCombo ? (byte)1 : (byte)0;
            byte fsByte = sc.FullChain.Equals("fullchain2", StringComparison.OrdinalIgnoreCase)
                ? (byte)2
                : sc.FullChain.Equals("fullchain", StringComparison.OrdinalIgnoreCase) ? (byte)1 : (byte)0;
            var chartRa100 = (int)Math.Round(sc.Rating * 100m, MidpointRounding.AwayFromZero);

            entries.Add(new CompactChartSnapshotEntry(
                SongId: songId,
                LevelIdx: levelIdx,
                Ach10000: sc.Achievement,
                DxScore: chartRa100,
                FcByte: fcByte,
                FsByte: fsByte));
        }

        entries.Sort((a, b) =>
        {
            var cmp = a.SongId.CompareTo(b.SongId);
            return cmp != 0 ? cmp : a.LevelIdx.CompareTo(b.LevelIdx);
        });

        decimal computedRating;
        if (ratingOverride.HasValue && ratingOverride.Value > 0)
        {
            computedRating = ratingOverride.Value;
        }
        else
        {
            var top30 = scores.Values
                .Where(s => s.LevelIndex != 5 && s.Rating > 0)
                .OrderByDescending(s => s.Rating)
                .Take(30)
                .Sum(s => s.Rating);
            computedRating = Math.Round(top30 / 30m, 2, MidpointRounding.ToZero);
        }

        return new PlayerSnapshotDocument
        {
            Version = 1,
            Game = "chunithm",
            Qq = qq,
            CapturedAtUtc = capturedAtUtc.ToUniversalTime(),
            Rating = (int)Math.Round(computedRating * 100m, MidpointRounding.AwayFromZero),
            Source = source,
            Entries = entries
        };
    }

    public static async Task<bool> TrySaveChunithmPlayerSnapshotAsync(
        ResolvedPlayer player,
        IReadOnlyDictionary<(long Id, int LevelIdx), ChunithmScore> scores,
        decimal? ratingOverride = null,
        PlayerSnapshotStore? store = null,
        TimeProvider? timeProvider = null,
        bool forceWrite = false)
    {
        if (player.Username is not null || player.Qq <= 0 || scores.Count == 0)
        {
            return false;
        }

        try
        {
            var effectiveStore = store ?? PlayerSnapshotStore.Default;
            var now = (timeProvider ?? TimeProvider.System).GetUtcNow();
            var doc = BuildChunithmSnapshotDocument(
                player.Qq,
                scores,
                now,
                source: InferSourceName(player.Fetcher),
                ratingOverride: ratingOverride);
            return await effectiveStore.SaveAsync(doc, forceWrite: forceWrite).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            Logger.Warn("Failed to persist compact Chunithm snapshot for QQ {0} ({1}: {2})", player.Qq, ex.GetType().Name, ex.Message);
            return false;
        }
    }

    #endregion

    #region Stage 3: 自由筛选 B50、一行多条件 chu sum 与子命令词边界触发器

    public sealed record ChunithmFreeFilteredBestQuery(
        bool IsB50,
        ChunithmChartFilter ChartFilter,
        int? MinScoreOverride,
        ChunithmVersusScope.Query? Scope,
        bool HasExplicitDifficulty,
        string DisplayLabel,
        string? TargetUsername);

    public sealed record ChunithmOneLineSummaryQuery(
        string Sort,
        ChunithmChartFilter Filter,
        ChunithmVersusScope.Query Scope,
        bool HasExplicitDifficulty,
        IReadOnlyList<int> EffectiveLevelIndexes,
        string DisplayTitle,
        bool GroupByConstant);

    private static readonly (string Token, ChunithmChartFilter Filter, int? MinScore, string Label)[] FreeFilterScoreTokens =
    [
        ("--!sss+", ChunithmChartFilter.NotSssPlus, null, "未SSS+"),
        ("--!sss",  ChunithmChartFilter.NotSss,     null, "未SSS"),
        ("--!ss+",  ChunithmChartFilter.NotSsPlus,  null, "未SS+"),
        ("--!ss",   ChunithmChartFilter.NotSs,      null, "未SS"),
        ("--!ajc",  ChunithmChartFilter.NotAllJusticeCritical, null, "未AJC"),
        ("--!aj",   ChunithmChartFilter.NotAllJustice, null, "未AJ"),
        ("--!fc",   ChunithmChartFilter.NotFullCombo, null, "未FC"),
        ("--sss+",  ChunithmChartFilter.SssPlus,    null, "SSS+"),
        ("--sss",   ChunithmChartFilter.Sss,        null, "SSS"),
        ("--ss+",   ChunithmChartFilter.SsPlus,     null, "SS+"),
        ("--ss",    ChunithmChartFilter.Ss,         null, "SS"),
        ("--ajc",   ChunithmChartFilter.AllJusticeCritical, null, "AJC"),
        ("--aj",    ChunithmChartFilter.AllJustice, null, "AJ"),
        ("--fc",    ChunithmChartFilter.FullCombo,  null, "FC"),
        ("--op",    ChunithmChartFilter.OverPower,  null, "OP对象"),
        ("sss+",    ChunithmChartFilter.SssPlus,    null, "SSS+"),
        ("sssp",    ChunithmChartFilter.SssPlus,    null, "SSS+"),
        ("sss",     ChunithmChartFilter.Sss,        null, "SSS"),
        ("ss+",     ChunithmChartFilter.SsPlus,     null, "SS+"),
        ("ssp",     ChunithmChartFilter.SsPlus,     null, "SS+"),
        ("ss",      ChunithmChartFilter.Ss,         null, "SS"),
        ("s+",      ChunithmChartFilter.None,       990_000, "S+"),
        ("sp",      ChunithmChartFilter.None,       990_000, "S+"),
        ("ajc",     ChunithmChartFilter.AllJusticeCritical, null, "AJC"),
        ("aj",      ChunithmChartFilter.AllJustice, null, "AJ"),
        ("fc",      ChunithmChartFilter.FullCombo,  null, "FC")
    ];

    private static readonly Regex FreeFilteredBestRegex = new(
        @"^(?<cond>.+?)\s*(?<mode>b50|b30)(?:\s+(?<user>\S+))?$",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex ScopeHelperKeywordRegex = new(
        @"(?<![A-Za-z0-9_])(?:version|ver|genre|type|level|lv|base)(?=\s+\S)",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly string[] InlineSummaryFlagOrder =
        ChartFilterFlags.Select(x => x.Flag).OrderByDescending(f => f.Length).ToArray();

    internal static bool StartsWithCommandToken(
        ReadOnlyMemory<char> command,
        bool allowDigitBoundary,
        params string[] prefixes)
    {
        var span = command.Span.TrimStart();
        foreach (var prefix in prefixes)
        {
            if (!span.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) continue;
            if (span.Length == prefix.Length) return true;
            var next = span[prefix.Length];
            if (char.IsWhiteSpace(next)) return true;
            if (allowDigitBoundary && char.IsDigit(next)) return true;
        }

        return false;
    }

    private bool SummaryBaseTrigger(Message message, IServiceProvider _) =>
        StartsWithCommandToken(message.Command, allowDigitBoundary: true, "base", "b");

    private bool SummaryGenreTrigger(Message message, IServiceProvider _) =>
        StartsWithCommandToken(message.Command, allowDigitBoundary: false, "genre", "type", "g");

    private bool SummaryVersionTrigger(Message message, IServiceProvider _) =>
        StartsWithCommandToken(message.Command, allowDigitBoundary: false, "version", "ver", "v");

    private bool SummaryLevelTrigger(Message message, IServiceProvider _) =>
        StartsWithCommandToken(message.Command, allowDigitBoundary: true, "level", "lv");

    private bool SummaryOverPowerTrigger(Message message, IServiceProvider _) =>
        StartsWithCommandToken(message.Command, allowDigitBoundary: false, "overpower", "op");

    private bool ChuOpHowToTrigger(Message message, IServiceProvider _) =>
        StartsWithCommandToken(message.Command, allowDigitBoundary: false, "howto", "推进", "底板");

    private bool ChuOpBorderTrigger(Message message, IServiceProvider _) =>
        StartsWithCommandToken(message.Command, allowDigitBoundary: false, "border", "分数线");

    private bool ChuOpBaseTrigger(Message message, IServiceProvider _) =>
        StartsWithCommandToken(message.Command, allowDigitBoundary: true, "base", "b");

    private bool ChuOpGenreTrigger(Message message, IServiceProvider _) =>
        StartsWithCommandToken(message.Command, allowDigitBoundary: false, "genre", "type", "g");

    private bool ChuOpLevelTrigger(Message message, IServiceProvider _) =>
        StartsWithCommandToken(message.Command, allowDigitBoundary: true, "level", "lv");

    private bool ChuOpVersionTrigger(Message message, IServiceProvider _) =>
        StartsWithCommandToken(message.Command, allowDigitBoundary: false, "version", "ver", "v");

    private bool FreeFilteredBestTrigger(Message message, IServiceProvider _serviceProvider) =>
        TryParseFreeFilteredBest(message.Command, SongDb.SongList, out _);

    private static bool HasExplicitDifficultyToken(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return false;

        foreach (var alias in ChunithmVersusScope.DifficultyAliases.Keys.OrderByDescending(k => k.Length))
        {
            var isAsciiStart = alias[0] is >= 'a' and <= 'z' or >= 'A' and <= 'Z';
            var isAsciiEnd = alias[^1] is >= 'a' and <= 'z' or >= 'A' and <= 'Z';
            var pattern = (isAsciiStart ? @"(?<![A-Za-z])" : "") +
                          Regex.Escape(alias) +
                          (isAsciiEnd ? @"(?![A-Za-z])" : "");
            if (Regex.IsMatch(text, pattern, RegexOptions.IgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private static bool TryStripToken(ref string text, string token)
    {
        var pattern = @"(?<![A-Za-z0-9+!_-])" + Regex.Escape(token) + @"(?![A-Za-z0-9+_-])";
        var match = Regex.Match(text, pattern, RegexOptions.IgnoreCase);
        if (!match.Success) return false;

        text = (text[..match.Index] + " " + text[(match.Index + match.Length)..]).Trim();
        return true;
    }

    public static bool TryParseFreeFilteredBest(
        ReadOnlyMemory<char> command,
        IReadOnlyList<ChunithmSong> catalog,
        out ChunithmFreeFilteredBestQuery? query)
    {
        query = null;
        var text = command.Trim().ToString();
        if (string.IsNullOrWhiteSpace(text)) return false;

        var m = FreeFilteredBestRegex.Match(text);
        if (!m.Success) return false;

        var cond = m.Groups["cond"].Value.Trim();
        if (string.IsNullOrWhiteSpace(cond)) return false;

        var isB50 = m.Groups["mode"].Value.Equals("b50", StringComparison.OrdinalIgnoreCase);
        var user = m.Groups["user"].Success ? m.Groups["user"].Value.Trim() : null;
        if (string.IsNullOrWhiteSpace(user)) user = null;

        var remaining = cond;
        var filter = ChunithmChartFilter.None;
        int? minScore = null;
        var scoreLabels = new List<string>();

        var changed = true;
        while (changed)
        {
            changed = false;
            foreach (var (token, flag, minSc, label) in FreeFilterScoreTokens)
            {
                if (!TryStripToken(ref remaining, token)) continue;

                filter |= flag;
                if (minSc.HasValue)
                {
                    minScore = minScore.HasValue ? Math.Max(minScore.Value, minSc.Value) : minSc.Value;
                }
                if (!scoreLabels.Contains(label, StringComparer.Ordinal))
                {
                    scoreLabels.Add(label);
                }

                changed = true;
                break;
            }
        }

        remaining = ScopeHelperKeywordRegex.Replace(remaining, " ").Trim();

        ChunithmVersusScope.Query? scope = null;
        var hasExplicitDifficulty = false;
        if (remaining.Length > 0)
        {
            hasExplicitDifficulty = HasExplicitDifficultyToken(remaining);
            if (!ChunithmVersusScope.TryParse(remaining, catalog, out scope, out _) || scope is null)
            {
                return false;
            }
        }

        if (filter == ChunithmChartFilter.None && !minScore.HasValue && scope is null)
        {
            return false;
        }

        var parts = new List<string>();
        if (scope is not null)
        {
            var scopeText = DescribeVersusScope(scope, hasExplicitDifficulty);
            if (!string.IsNullOrWhiteSpace(scopeText)) parts.Add(scopeText);
        }

        if (scoreLabels.Count > 0)
        {
            parts.Add(string.Join(' ', scoreLabels));
        }

        parts.Add(isB50 ? "b50" : "b30");

        query = new ChunithmFreeFilteredBestQuery(
            IsB50: isB50,
            ChartFilter: filter,
            MinScoreOverride: minScore,
            Scope: scope,
            HasExplicitDifficulty: hasExplicitDifficulty,
            DisplayLabel: string.Join(' ', parts),
            TargetUsername: user);
        return true;
    }

    public static Func<ChunithmScore, bool> BuildFreeFilteredBestPredicate(
        ChunithmFreeFilteredBestQuery query,
        IReadOnlyList<ChunithmSong> catalog)
    {
        HashSet<(long Id, int LevelIdx)>? allowedCharts = null;
        if (query.Scope is not null)
        {
            var effectiveScope = query.HasExplicitDifficulty
                ? query.Scope
                : query.Scope with { LevelIndexes = [0, 1, 2, 3, 4] };
            allowedCharts = ChunithmVersusScope.SelectCharts(effectiveScope, catalog)
                .Select(c => (c.Id, c.LevelIndex))
                .ToHashSet();
        }

        HashSet<(long Id, int LevelIdx)>? opObjectKeys = null;
        if ((query.ChartFilter & ChunithmChartFilter.OverPower) != 0)
        {
            opObjectKeys = [];
            foreach (var song in catalog)
            {
                var idx = song.OpObjectIndex();
                if (idx >= 0 && idx < song.DiffNames.Count)
                {
                    var levelIdx = ChunithmVersusCatalog.DifficultyIndex(song.DiffNames[idx]);
                    if (levelIdx is < 0 or > 4 && idx is >= 0 and <= 4)
                    {
                        levelIdx = idx;
                    }
                    if (levelIdx is >= 0 and <= 4)
                    {
                        opObjectKeys.Add((song.Id, levelIdx));
                    }
                }
            }
        }

        return score =>
        {
            if (score.LevelIndex == 5) return false;
            if (allowedCharts is not null && !allowedCharts.Contains((score.Id, (int)score.LevelIndex))) return false;
            if (opObjectKeys is not null && !opObjectKeys.Contains((score.Id, (int)score.LevelIndex))) return false;
            if (query.MinScoreOverride.HasValue && score.Achievement < query.MinScoreOverride.Value) return false;
            if (!ChunithmChartFilterExtensions.MatchesScore(query.ChartFilter, score)) return false;
            return true;
        };
    }

    public static bool TryParseOneLineSummary(
        string input,
        IReadOnlyList<ChunithmSong> catalog,
        out ChunithmOneLineSummaryQuery? query,
        out string? error)
    {
        query = null;
        error = null;

        var remaining = (input ?? "").Trim();
        if (string.IsNullOrWhiteSpace(remaining))
        {
            error = "请输入汇总条件，例如：chu sum 14+ --!sss+ 或 chu sum ver verse 术力口 --!aj";
            return false;
        }

        var sort = "";
        var filter = ChunithmChartFilter.None;

        var changed = true;
        while (changed)
        {
            changed = false;

            if (TryStripToken(ref remaining, "-d"))
            {
                sort = "desc";
                changed = true;
                continue;
            }

            if (TryStripToken(ref remaining, "-a"))
            {
                sort = "asc";
                changed = true;
                continue;
            }

            foreach (var flag in InlineSummaryFlagOrder)
            {
                if (!TryStripToken(ref remaining, flag)) continue;
                var value = ChartFilterFlags.First(x => x.Flag.Equals(flag, StringComparison.OrdinalIgnoreCase)).Filter;
                filter |= value;
                changed = true;
                break;
            }
        }

        remaining = ScopeHelperKeywordRegex.Replace(remaining, " ").Trim();
        if (string.IsNullOrWhiteSpace(remaining))
        {
            error = "请提供版本、类别、等级或定数范围（如：chu sum 14+ --!sss+ 或 chu sum ver verse 术力口 --!aj）";
            return false;
        }

        var hasExplicitDifficulty = HasExplicitDifficultyToken(remaining);
        if (!ChunithmVersusScope.TryParse(remaining, catalog, out var scope, out var scopeError) || scope is null)
        {
            error = scopeError ?? $"无法解析汇总条件：{remaining}";
            return false;
        }

        if (scope.MinimumConstant.HasValue &&
            scope.SelectedVersion is null &&
            scope.Genres.Count == 0 &&
            !hasExplicitDifficulty &&
            scope.MaximumConstant!.Value - scope.MinimumConstant.Value > 2.0 + 1e-6)
        {
            error = "过大的跨度，最多是2";
            return false;
        }

        int[] effectiveLevels = hasExplicitDifficulty
            ? scope.LevelIndexes.ToArray()
            : scope.MinimumLevel is not null || scope.MinimumConstant.HasValue
                ? [0, 1, 2, 3, 4]
                : [3, 4];

        var groupByConstant = scope.MinimumConstant.HasValue ||
                              (scope.MinimumLevel is not null &&
                               string.Equals(scope.MinimumLevel, scope.MaximumLevel, StringComparison.OrdinalIgnoreCase));

        var scopeLabel = DescribeVersusScope(scope, hasExplicitDifficulty);
        var titleParts = new List<string> { scopeLabel };
        if (DescribeChartFilter(filter) is { Length: > 0 } filterText)
        {
            titleParts.Add(filterText);
        }
        titleParts.Add("完成表");

        query = new ChunithmOneLineSummaryQuery(
            Sort: sort,
            Filter: filter,
            Scope: scope,
            HasExplicitDifficulty: hasExplicitDifficulty,
            EffectiveLevelIndexes: effectiveLevels,
            DisplayTitle: string.Join(' ', titleParts),
            GroupByConstant: groupByConstant);
        return true;
    }

    public static List<IGrouping<string, (double Constant, int LevelIdx, ChunithmSong Song)>> SelectOneLineSummaryCharts(
        ChunithmOneLineSummaryQuery query,
        IReadOnlyList<ChunithmSong> songs,
        IReadOnlyDictionary<(long Id, int LevelIdx), ChunithmScore> scores)
    {
        var effectiveScope = query.Scope with { LevelIndexes = query.EffectiveLevelIndexes };
        var matched = ChunithmVersusScope.SelectCharts(effectiveScope, songs)
            .Where(c => c.Constant > 0)
            .Select(c => (c.Constant, c.LevelIndex, c.Song))
            .FilterCharts(query.Filter, scores)
            .OrderByDescending(x => x.constant)
            .ThenBy(x => x.song.Id)
            .ThenBy(x => x.i);

        return query.GroupByConstant
            ? matched.GroupBy(x => x.constant.ToString("F1", CultureInfo.InvariantCulture)).ToList()
            : matched.GroupBy(x => ResolveChartLevelLabel(x.song, x.i)).ToList();
    }

    private static string ResolveChartLevelLabel(ChunithmSong song, int levelIdx)
    {
        if (levelIdx >= 0 && levelIdx < song.Levels.Count && !string.IsNullOrWhiteSpace(song.Levels[levelIdx]))
        {
            return song.Levels[levelIdx];
        }

        var chart = ChunithmOverPower.GetPlayableStandardCharts(song)
            .FirstOrDefault(c => c.LevelIndex == levelIdx);
        return chart?.Level ?? "";
    }

    private static string DescribeVersusScope(ChunithmVersusScope.Query scope, bool hasExplicitDifficulty)
    {
        var parts = new List<string>();
        if (!string.IsNullOrWhiteSpace(scope.SelectedVersion))
        {
            parts.Add(scope.SelectedVersion);
        }

        if (scope.Genres.Count > 0)
        {
            parts.Add(string.Join('/', scope.Genres));
        }

        if (hasExplicitDifficulty && scope.LevelIndexes.Count > 0)
        {
            parts.Add(string.Join('/', scope.LevelIndexes.Select(i => i switch
            {
                0 => "BAS",
                1 => "ADV",
                2 => "EXP",
                3 => "MAS",
                4 => "ULT",
                _ => FormatChuDiff(i)
            })));
        }

        if (scope.MinimumConstant.HasValue)
        {
            var lo = scope.MinimumConstant.Value;
            var hi = scope.MaximumConstant!.Value;
            parts.Add(Math.Abs(lo - hi) < 1e-6
                ? lo.ToString("F1", CultureInfo.InvariantCulture)
                : $"{lo.ToString("F1", CultureInfo.InvariantCulture)}-{hi.ToString("F1", CultureInfo.InvariantCulture)}");
        }
        else if (!string.IsNullOrWhiteSpace(scope.MinimumLevel))
        {
            parts.Add(string.Equals(scope.MinimumLevel, scope.MaximumLevel, StringComparison.OrdinalIgnoreCase)
                ? scope.MinimumLevel
                : $"{scope.MinimumLevel}-{scope.MaximumLevel}");
        }

        return string.Join(' ', parts);
    }

    #endregion
}

/// <summary>汇总类指令末尾的谱面筛选后缀，可以叠加。</summary>
[Flags]
public enum ChunithmChartFilter
{
    None                  = 0,
    OverPower             = 1 << 0,
    FullCombo             = 1 << 1,
    AllJustice            = 1 << 2,
    AllJusticeCritical    = 1 << 3,
    Ss                    = 1 << 4,
    SsPlus                = 1 << 5,
    Sss                   = 1 << 6,
    SssPlus               = 1 << 7,
    NotFullCombo          = 1 << 8,
    NotAllJustice         = 1 << 9,
    NotAllJusticeCritical = 1 << 10,
    NotSs                 = 1 << 11,
    NotSsPlus             = 1 << 12,
    NotSss                = 1 << 13,
    NotSssPlus            = 1 << 14
}

public static class ChunithmChartFilterExtensions
{
    /// <summary>与成绩有关的后缀，AJC ⊂ AJ ⊂ FC，SS ⊂ SS+ ⊂ SSS ⊂ SSS+。</summary>
    private static readonly (ChunithmChartFilter Yes, ChunithmChartFilter No, Func<ChunithmScore, bool> Test)[]
        AchievementTests =
        [
            (ChunithmChartFilter.FullCombo, ChunithmChartFilter.NotFullCombo,
                score => score.IsFullCombo),
            (ChunithmChartFilter.AllJustice, ChunithmChartFilter.NotAllJustice,
                score => score.IsAllJustice),
            (ChunithmChartFilter.AllJusticeCritical, ChunithmChartFilter.NotAllJusticeCritical,
                score => score.IsAllJusticeCritical),
            (ChunithmChartFilter.Ss, ChunithmChartFilter.NotSs,
                score => score.Achievement >= ChunithmScore.RankSs),
            (ChunithmChartFilter.SsPlus, ChunithmChartFilter.NotSsPlus,
                score => score.Achievement >= ChunithmScore.RankSsp),
            (ChunithmChartFilter.Sss, ChunithmChartFilter.NotSss,
                score => score.Achievement >= ChunithmScore.RankSss),
            (ChunithmChartFilter.SssPlus, ChunithmChartFilter.NotSssPlus,
                score => score.Achievement >= ChunithmScore.RankSssp)
        ];

    private static readonly ChunithmChartFilter AchievementFilters =
        AchievementTests.Aggregate(ChunithmChartFilter.None, (all, test) => all | test.Yes | test.No);

    /// <summary>按 op 对象谱面与成绩状态筛选谱面。</summary>
    public static IEnumerable<(double constant, int i, ChunithmSong song)> FilterCharts(
        this IEnumerable<(double constant, int i, ChunithmSong song)> charts,
        ChunithmChartFilter filter,
        IReadOnlyDictionary<(long Id, int LevelIdx), ChunithmScore> scores)
    {
        if ((filter & ChunithmChartFilter.OverPower) != 0)
        {
            charts = charts.Where(x => x.i == x.song.OpObjectIndex());
        }

        if ((filter & AchievementFilters) == 0) return charts;

        return charts.Where(x => Matches(filter, scores.GetValueOrDefault((x.song.Id, x.i))));
    }

    /// <summary>每个后缀都要成立，所以取反也能和正向叠加，没游玩的谱面只有取反会保留。</summary>
    public static bool MatchesScore(ChunithmChartFilter filter, ChunithmScore? score)
    {
        foreach (var (yes, no, test) in AchievementTests)
        {
            if ((filter & yes) != 0 && (score is null || !test(score))) return false;
            if ((filter & no) != 0 && score is not null && test(score)) return false;
        }

        return true;
    }

    private static bool Matches(ChunithmChartFilter filter, ChunithmScore? score) =>
        MatchesScore(filter, score);
}
