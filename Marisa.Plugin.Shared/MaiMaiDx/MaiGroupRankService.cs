using System.Globalization;
using Marisa.Plugin.Shared.Util.SongDb;
using Newtonsoft.Json.Linq;

namespace Marisa.Plugin.Shared.MaiMaiDx;

public sealed record MaiGroupRankParsedArgs(
    string SongQuery,
    string SortMode,
    int Page,
    bool HasExplicitPage);

public sealed record MaiGroupRankSongResolution(
    IReadOnlyList<MaiMaiSong> Songs,
    int? RequestedLevelIndex,
    string SortMode,
    int Page,
    bool HasExplicitPage,
    string NormalizedSongQuery);

public sealed record MaiGroupRankDist(
    int Sssp,
    int Sss,
    int Ssp,
    int Ss,
    int Other);

public sealed record MaiGroupRankFcDist(
    int None,
    int Fc,
    int Fcp,
    int Ap,
    int App);

public sealed record MaiGroupRankStats(
    int PlayedCount,
    double ApRate,
    double FcRate,
    int AvgDxScore,
    long MaxDxScore,
    double StdDev,
    double AvgAchievement,
    MaiGroupRankDist RankDist,
    MaiGroupRankFcDist FcDist);

public sealed record MaiGroupRankEntry(
    int Rank,
    long Qq,
    string Nickname,
    string AvatarUrl,
    int Rating,
    double Achievement,
    int Ach10000,
    int DxScore,
    long MaxDxScore,
    int DxStar,
    string Fc,
    string Fs,
    string Rate,
    bool IsSelf);

public sealed record MaiGroupRankPage(
    long SongId,
    string Title,
    string ChartType,
    int LevelIndex,
    string LevelLabel,
    double Ds,
    string VersionLogo,
    string VersionName,
    string SortMode,
    int Page,
    int PageCount,
    int PageSize,
    int TotalRanked,
    int TotalMembers,
    bool RequesterJoined,
    string? Theme,
    IReadOnlyList<MaiGroupRankEntry> Entries,
    MaiGroupRankEntry? SelfEntry,
    MaiGroupRankStats Stats)
{
    public JObject ToJsonPayload() => MaiGroupRankService.BuildPayload(this);
}

public sealed class MaiGroupRankBoard
{
    public long SongId { get; }
    public string Title { get; }
    public string ChartType { get; }
    public int LevelIndex { get; }
    public string LevelLabel { get; }
    public string LevelNameZh { get; }
    public double Ds { get; }
    public string VersionLogo { get; }
    public string VersionName { get; }
    public string SortMode { get; }
    public int PageSize { get; }
    public int PageCount { get; }
    public int TotalRanked => AllEntries.Count;
    public int TotalMembers { get; }
    public bool RequesterJoined { get; }
    public long RequesterQq { get; }
    public string? Theme { get; }
    public IReadOnlyList<MaiGroupRankEntry> AllEntries { get; }
    public MaiGroupRankStats Stats { get; }

    internal MaiGroupRankBoard(
        long songId,
        string title,
        string chartType,
        int levelIndex,
        string levelLabel,
        string levelNameZh,
        double ds,
        string versionLogo,
        string versionName,
        string sortMode,
        int pageSize,
        int totalMembers,
        bool requesterJoined,
        long requesterQq,
        string? theme,
        IReadOnlyList<MaiGroupRankEntry> allEntries,
        MaiGroupRankStats stats)
    {
        SongId = songId;
        Title = title;
        ChartType = chartType;
        LevelIndex = levelIndex;
        LevelLabel = levelLabel;
        LevelNameZh = levelNameZh;
        Ds = ds;
        VersionLogo = versionLogo;
        VersionName = versionName;
        SortMode = sortMode;
        PageSize = pageSize;
        PageCount = Math.Max(1, (int)Math.Ceiling(allEntries.Count / (double)pageSize));
        TotalMembers = totalMembers;
        RequesterJoined = requesterJoined;
        RequesterQq = requesterQq;
        Theme = theme;
        AllEntries = allEntries;
        Stats = stats;
    }

    public MaiGroupRankPage GetPage(int requestedPage = 1)
    {
        var page = Math.Clamp(requestedPage, 1, PageCount);
        var startIndex = (page - 1) * PageSize;
        var entries = AllEntries.Skip(startIndex).Take(PageSize).ToList();

        MaiGroupRankEntry? selfEntry = null;
        if (RequesterQq > 0 && !entries.Any(static e => e.IsSelf))
        {
            selfEntry = AllEntries.FirstOrDefault(static e => e.IsSelf);
        }

        return new MaiGroupRankPage(
            SongId: SongId,
            Title: Title,
            ChartType: ChartType,
            LevelIndex: LevelIndex,
            LevelLabel: LevelLabel,
            Ds: Ds,
            VersionLogo: VersionLogo,
            VersionName: VersionName,
            SortMode: SortMode,
            Page: page,
            PageCount: PageCount,
            PageSize: PageSize,
            TotalRanked: TotalRanked,
            TotalMembers: TotalMembers,
            RequesterJoined: RequesterJoined,
            Theme: Theme,
            Entries: entries,
            SelfEntry: selfEntry,
            Stats: Stats);
    }

    public JObject ToPagePayload(int requestedPage = 1) => GetPage(requestedPage).ToJsonPayload();
}

public static class MaiGroupRankService
{
    public const string SortModeAchievement = "achievement";
    public const string SortModeDx = "dx";
    public const int DefaultPageSize = 10;
    public const int DefaultMaxSnapshotConcurrency = 8;
    public const string DefaultNickname = "玩家";
    public const string FallbackVersionLogo = "/assets/maimai/version/maimaidx.png";

    private static readonly (char Color, int LevelIdx)[] SingleColorLevels =
    [
        ('绿', 0),
        ('黄', 1),
        ('红', 2),
        ('紫', 3),
        ('白', 4)
    ];

    private static readonly Dictionary<string, int> VersionLogoCodes = new(StringComparer.OrdinalIgnoreCase)
    {
        ["maimai"] = 100,
        ["maimai PLUS"] = 110,
        ["maimai GreeN"] = 120,
        ["maimai GreeN PLUS"] = 130,
        ["maimai ORANGE"] = 140,
        ["maimai ORANGE PLUS"] = 150,
        ["maimai PiNK"] = 160,
        ["maimai PiNK PLUS"] = 170,
        ["maimai MURASAKi"] = 180,
        ["maimai MURASAKi PLUS"] = 185,
        ["maimai MiLK"] = 190,
        ["MiLK PLUS"] = 195,
        ["maimai MiLK PLUS"] = 195,
        ["maimai FiNALE"] = 199,
        ["maimai でらっくす"] = 200,
        ["maimai でらっくす PLUS"] = 210,
        ["maimai でらっくす Splash"] = 214,
        ["maimai でらっくす Splash PLUS"] = 215,
        ["maimai でらっくす UNiVERSE"] = 220,
        ["maimai でらっくす UNiVERSE PLUS"] = 225,
        ["maimai でらっくす FESTiVAL"] = 230,
        ["maimai でらっくす FESTiVAL PLUS"] = 235,
        ["maimai でらっくす BUDDiES"] = 240,
        ["maimai でらっくす BUDDiES PLUS"] = 245,
        ["maimai でらっくす PRiSM"] = 250,
        ["maimai でらっくす PRiSM PLUS"] = 255,
        ["maimai でらっくす CiRCLE"] = 260,
        ["maimai でらっくす CiRCLE PLUS"] = 260,
        ["maimai でらっくす MAGiCAL"] = 270
    };

    public static MaiGroupRankParsedArgs ParseQueryArgs(ReadOnlyMemory<char> rawArgs)
    {
        var remaining = rawArgs.Trim();
        var sortMode = SortModeAchievement;
        var page = 1;
        var hasExplicitPage = false;
        var hasDxFlag = false;

        while (!remaining.IsEmpty)
        {
            var changed = false;

            if (!hasExplicitPage &&
                TrySplitTrailingToken(remaining, out var beforeTail, out var tailToken) &&
                TryParsePageToken(tailToken.Span, out var parsedPage))
            {
                page = parsedPage;
                hasExplicitPage = true;
                remaining = beforeTail;
                changed = true;
                continue;
            }

            if (!hasDxFlag &&
                TrySplitTrailingToken(remaining, out var beforeDxTail, out var dxTail) &&
                IsDxSortToken(dxTail.Span))
            {
                sortMode = SortModeDx;
                hasDxFlag = true;
                remaining = beforeDxTail;
                changed = true;
                continue;
            }

            if (!hasDxFlag &&
                TrySplitLeadingToken(remaining, out var dxHead, out var afterDxHead) &&
                IsDxSortToken(dxHead.Span))
            {
                sortMode = SortModeDx;
                hasDxFlag = true;
                remaining = afterDxHead;
                changed = true;
            }

            if (!changed) break;
        }

        return new MaiGroupRankParsedArgs(
            SongQuery: remaining.ToString(),
            SortMode: sortMode,
            Page: page,
            HasExplicitPage: hasExplicitPage);
    }

    public static MaiGroupRankSongResolution ResolveSongQuery(
        SongDb<MaiMaiSong> songDb,
        ReadOnlyMemory<char> rawArgs)
    {
        ArgumentNullException.ThrowIfNull(songDb);
        var parsed = ParseQueryArgs(rawArgs);
        return ResolveSongQuery(songDb, parsed);
    }

    public static MaiGroupRankSongResolution ResolveSongQuery(
        SongDb<MaiMaiSong> songDb,
        MaiGroupRankParsedArgs parsed)
    {
        ArgumentNullException.ThrowIfNull(songDb);
        ArgumentNullException.ThrowIfNull(parsed);

        var query = parsed.SongQuery.Trim();
        if (query.Length == 0)
        {
            return new MaiGroupRankSongResolution(
                Songs: [],
                RequestedLevelIndex: null,
                SortMode: NormalizeSortMode(parsed.SortMode),
                Page: Math.Max(1, parsed.Page),
                HasExplicitPage: parsed.HasExplicitPage,
                NormalizedSongQuery: string.Empty);
        }

        var queryMem = query.AsMemory();
        var songs = SearchDistinct(songDb, queryMem);
        int? requestedLevelIndex = null;
        var resolvedQuery = query;

        if (songs.Count == 0 && PlateData.TryStripDifficultyAffix(queryMem, out var affixLevelIdx, out var rest))
        {
            var strippedSongs = SearchDistinct(songDb, rest);
            if (strippedSongs.Count > 0)
            {
                songs = strippedSongs;
                requestedLevelIndex = affixLevelIdx;
                resolvedQuery = rest.ToString();
            }
        }

        // Handles titles starting with a color character followed by a matching trailing difficulty token
        // (e.g. "白金ディスコ 白"), where TryStripDifficultyAffix strips the leading char first.
        if (songs.Count == 0 &&
            TrySplitTrailingToken(queryMem, out var beforeTrailingDiff, out var trailingToken) &&
            !beforeTrailingDiff.IsEmpty &&
            TryParseStandaloneDifficulty(trailingToken.Span, out var trailingLevelIdx))
        {
            var strippedSongs = SearchDistinct(songDb, beforeTrailingDiff);
            if (strippedSongs.Count > 0)
            {
                songs = strippedSongs;
                requestedLevelIndex = trailingLevelIdx;
                resolvedQuery = beforeTrailingDiff.ToString();
            }
        }

        return new MaiGroupRankSongResolution(
            Songs: songs,
            RequestedLevelIndex: requestedLevelIndex,
            SortMode: NormalizeSortMode(parsed.SortMode),
            Page: Math.Max(1, parsed.Page),
            HasExplicitPage: parsed.HasExplicitPage,
            NormalizedSongQuery: resolvedQuery);
    }

    public static bool TryParseStandaloneDifficulty(ReadOnlySpan<char> token, out int levelIndex)
    {
        var trimmed = token.Trim();
        if (trimmed.IsEmpty)
        {
            levelIndex = -1;
            return false;
        }

        if (trimmed.Length == 1)
        {
            foreach (var (color, idx) in SingleColorLevels)
            {
                if (trimmed[0] == color)
                {
                    levelIndex = idx;
                    return true;
                }
            }
        }

        if (PlateData.DifficultyAliasMap.TryGetValue(trimmed.ToString(), out var mapped))
        {
            levelIndex = mapped;
            return true;
        }

        levelIndex = -1;
        return false;
    }

    public static bool TryResolveLevelIndex(MaiMaiSong song, int? requestedLevelIndex, out int resolvedLevelIndex)
    {
        ArgumentNullException.ThrowIfNull(song);

        var chartCount = song.Charts.Count;
        if (chartCount <= 0)
        {
            resolvedLevelIndex = -1;
            return false;
        }

        if (requestedLevelIndex.HasValue)
        {
            var idx = requestedLevelIndex.Value;
            if (idx < 0 || idx >= chartCount)
            {
                resolvedLevelIndex = -1;
                return false;
            }

            resolvedLevelIndex = idx;
            return true;
        }

        resolvedLevelIndex = chartCount >= 4 ? 3 : chartCount - 1;
        return true;
    }

    public static string ResolveVersionLogo(string? versionFrom)
    {
        if (string.IsNullOrWhiteSpace(versionFrom)) return FallbackVersionLogo;

        var normalized = PlateData.NormalizeVersionFrom(versionFrom);
        if (VersionLogoCodes.TryGetValue(normalized, out var code))
        {
            return $"/assets/maimai/version/Ver{code}.png";
        }

        return FallbackVersionLogo;
    }

    public static string BuildAvatarUrl(long qq) => $"https://q1.qlogo.cn/g?b=qq&nk={qq}&s=100";

    public static string ResolveDisplayNickname(string? nickname) =>
        string.IsNullOrWhiteSpace(nickname) ? DefaultNickname : nickname.Trim();

    public static string NormalizeSortMode(string? sortMode) =>
        string.Equals(sortMode?.Trim(), SortModeDx, StringComparison.OrdinalIgnoreCase)
            ? SortModeDx
            : SortModeAchievement;

    public static async Task<MaiGroupRankBoard> BuildLeaderboardAsync(
        long groupId,
        MaiMaiSong song,
        int levelIndex,
        string sortMode = SortModeAchievement,
        long requesterQq = 0,
        MaiGroupRankStore? groupRankStore = null,
        PlayerSnapshotStore? snapshotStore = null,
        string? theme = null,
        int pageSize = DefaultPageSize,
        int maxConcurrency = DefaultMaxSnapshotConcurrency,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(song);

        var resolvedGroupStore = groupRankStore ?? MaiGroupRankStore.Default;
        var resolvedSnapshotStore = snapshotStore ?? PlayerSnapshotStore.Default;

        var activeMembers = await resolvedGroupStore
            .GetActiveMembersAsync(groupId, cancellationToken)
            .ConfigureAwait(false);

        if (activeMembers.Count == 0)
        {
            return ComputeLeaderboard(
                song,
                levelIndex,
                memberSnapshots: [],
                sortMode: sortMode,
                requesterQq: requesterQq,
                theme: theme,
                pageSize: pageSize);
        }

        using var throttle = new SemaphoreSlim(Math.Max(1, maxConcurrency));
        var loadTasks = activeMembers.Select(async member =>
        {
            await throttle.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                var snapshot = await resolvedSnapshotStore
                    .TryLoadAsync("maimai", member.Qq, cancellationToken)
                    .ConfigureAwait(false);
                return (Member: member, Snapshot: snapshot);
            }
            finally
            {
                throttle.Release();
            }
        }).ToArray();

        var loaded = await Task.WhenAll(loadTasks).ConfigureAwait(false);

        return ComputeLeaderboard(
            song,
            levelIndex,
            memberSnapshots: loaded,
            sortMode: sortMode,
            requesterQq: requesterQq,
            theme: theme,
            pageSize: pageSize);
    }

    public static MaiGroupRankBoard ComputeLeaderboard(
        MaiMaiSong song,
        int levelIndex,
        IReadOnlyList<(MaiGroupRankMember Member, PlayerSnapshotDocument? Snapshot)> memberSnapshots,
        string sortMode = SortModeAchievement,
        long requesterQq = 0,
        string? theme = null,
        int pageSize = DefaultPageSize)
    {
        ArgumentNullException.ThrowIfNull(song);
        ArgumentNullException.ThrowIfNull(memberSnapshots);
        if (levelIndex < 0 || levelIndex >= song.Charts.Count)
        {
            throw new ArgumentOutOfRangeException(nameof(levelIndex), $"Chart index {levelIndex} is out of range for song {song.Id}.");
        }

        var effectivePageSize = Math.Max(1, pageSize);
        var normalizedSortMode = NormalizeSortMode(sortMode);
        var maxDxScore = song.Charts[levelIndex].Notes.Sum() * 3L;
        var ds = levelIndex < song.Constants.Count ? song.Constants[levelIndex] : 0.0;
        var chartType = string.Equals(song.Type?.Trim(), "DX", StringComparison.OrdinalIgnoreCase) ? "DX" : "SD";
        var isUtage = song.Id > 100000;
        var levelLabel = isUtage
            ? "宴"
            : (levelIndex < MaiMaiSong.LevelNameAll.Count ? MaiMaiSong.LevelNameAll[levelIndex] : "");
        var levelNameZh = isUtage
            ? "宴"
            : (levelIndex < MaiMaiSong.LevelNameZh.Count ? MaiMaiSong.LevelNameZh[levelIndex] : "");
        var versionName = !string.IsNullOrWhiteSpace(song.Info?.From)
            ? song.Info.From.Trim()
            : (song.Version ?? "").Trim();
        var versionLogo = ResolveVersionLogo(versionName);
        var normalizedTheme = NormalizeTheme(theme);

        var totalMembers = 0;
        var requesterJoined = false;
        var candidates = new List<RawRankCandidate>();

        foreach (var (member, snapshot) in memberSnapshots)
        {
            if (member is null || !member.Active) continue;

            totalMembers++;
            if (requesterQq > 0 && member.Qq == requesterQq)
            {
                requesterJoined = true;
            }

            if (snapshot is null || snapshot.Entries is not { Count: > 0 }) continue;

            var matched = FindBestChartEntry(snapshot.Entries, song.Id, levelIndex);
            if (!matched.HasValue) continue;

            var entry = matched.Value;
            if (entry.Ach10000 <= 0 && entry.DxScore <= 0) continue;

            candidates.Add(new RawRankCandidate(
                Qq: member.Qq,
                Nickname: ResolveDisplayNickname(member.Nickname),
                Rating: Math.Max(0, snapshot.Rating),
                Ach10000: entry.Ach10000,
                DxScore: entry.DxScore,
                FcByte: entry.FcByte,
                FsByte: entry.FsByte));
        }

        candidates.Sort(normalizedSortMode == SortModeDx ? CompareDxFirst : CompareAchievementFirst);

        var rankedEntries = new List<MaiGroupRankEntry>(candidates.Count);
        for (var i = 0; i < candidates.Count; i++)
        {
            var c = candidates[i];
            var ach = Math.Round(c.Ach10000 / 10000.0, 4, MidpointRounding.AwayFromZero);
            var dxStar = Math.Clamp(PlateData.DxScoreStar(c.DxScore, maxDxScore), 0, 5);
            var fc = PlayerSnapshotStore.DecodeFc(c.FcByte);
            var fs = PlayerSnapshotStore.DecodeFs(c.FsByte);
            var rate = SongScore.CalcRank(c.Ach10000 / 10000.0);

            rankedEntries.Add(new MaiGroupRankEntry(
                Rank: i + 1,
                Qq: c.Qq,
                Nickname: c.Nickname,
                AvatarUrl: BuildAvatarUrl(c.Qq),
                Rating: c.Rating,
                Achievement: ach,
                Ach10000: c.Ach10000,
                DxScore: c.DxScore,
                MaxDxScore: maxDxScore,
                DxStar: dxStar,
                Fc: fc,
                Fs: fs,
                Rate: rate,
                IsSelf: requesterQq > 0 && c.Qq == requesterQq));
        }

        var stats = ComputeStats(candidates, maxDxScore);

        return new MaiGroupRankBoard(
            songId: song.Id,
            title: song.Title,
            chartType: chartType,
            levelIndex: levelIndex,
            levelLabel: levelLabel,
            levelNameZh: levelNameZh,
            ds: ds,
            versionLogo: versionLogo,
            versionName: versionName,
            sortMode: normalizedSortMode,
            pageSize: effectivePageSize,
            totalMembers: totalMembers,
            requesterJoined: requesterJoined,
            requesterQq: requesterQq,
            theme: normalizedTheme,
            allEntries: rankedEntries,
            stats: stats);
    }

    public static JObject BuildPayload(MaiGroupRankPage page)
    {
        ArgumentNullException.ThrowIfNull(page);

        var entriesArray = new JArray();
        foreach (var entry in page.Entries)
        {
            entriesArray.Add(BuildEntryPayload(entry));
        }

        var payload = new JObject
        {
            ["songId"] = page.SongId,
            ["title"] = page.Title,
            ["chartType"] = page.ChartType,
            ["levelIndex"] = page.LevelIndex,
            ["levelLabel"] = page.LevelLabel,
            ["ds"] = page.Ds,
            ["versionLogo"] = page.VersionLogo,
            ["versionName"] = page.VersionName,
            ["sortMode"] = page.SortMode,
            ["page"] = page.Page,
            ["pageCount"] = page.PageCount,
            ["pageSize"] = page.PageSize,
            ["totalRanked"] = page.TotalRanked,
            ["totalMembers"] = page.TotalMembers,
            ["requesterJoined"] = page.RequesterJoined,
            ["entries"] = entriesArray,
            ["selfEntry"] = page.SelfEntry is null ? JValue.CreateNull() : BuildEntryPayload(page.SelfEntry),
            ["stats"] = new JObject
            {
                ["playedCount"] = page.Stats.PlayedCount,
                ["apRate"] = page.Stats.ApRate,
                ["fcRate"] = page.Stats.FcRate,
                ["avgDxScore"] = page.Stats.AvgDxScore,
                ["maxDxScore"] = page.Stats.MaxDxScore,
                ["stdDev"] = page.Stats.StdDev,
                ["avgAchievement"] = page.Stats.AvgAchievement,
                ["rankDist"] = new JObject
                {
                    ["sssp"] = page.Stats.RankDist.Sssp,
                    ["sss"] = page.Stats.RankDist.Sss,
                    ["ssp"] = page.Stats.RankDist.Ssp,
                    ["ss"] = page.Stats.RankDist.Ss,
                    ["other"] = page.Stats.RankDist.Other
                },
                ["fcDist"] = new JObject
                {
                    ["none"] = page.Stats.FcDist.None,
                    ["fc"] = page.Stats.FcDist.Fc,
                    ["fcp"] = page.Stats.FcDist.Fcp,
                    ["ap"] = page.Stats.FcDist.Ap,
                    ["app"] = page.Stats.FcDist.App
                }
            }
        };

        if (!string.IsNullOrWhiteSpace(page.Theme))
        {
            payload["theme"] = page.Theme;
        }

        return payload;
    }

    private static JObject BuildEntryPayload(MaiGroupRankEntry entry) => new()
    {
        ["rank"] = entry.Rank,
        ["nickname"] = entry.Nickname,
        ["avatarUrl"] = entry.AvatarUrl,
        ["rating"] = entry.Rating,
        ["achievement"] = entry.Achievement,
        ["dxScore"] = entry.DxScore,
        ["maxDxScore"] = entry.MaxDxScore,
        ["dxStar"] = entry.DxStar,
        ["fc"] = entry.Fc,
        ["fs"] = entry.Fs,
        ["rate"] = entry.Rate,
        ["isSelf"] = entry.IsSelf
    };

    private static MaiGroupRankStats ComputeStats(IReadOnlyList<RawRankCandidate> candidates, long maxDxScore)
    {
        var n = candidates.Count;
        if (n == 0)
        {
            return new MaiGroupRankStats(
                PlayedCount: 0,
                ApRate: 0.0,
                FcRate: 0.0,
                AvgDxScore: 0,
                MaxDxScore: maxDxScore,
                StdDev: 0.0,
                AvgAchievement: 0.0,
                RankDist: new MaiGroupRankDist(0, 0, 0, 0, 0),
                FcDist: new MaiGroupRankFcDist(0, 0, 0, 0, 0));
        }

        int sssp = 0, sss = 0, ssp = 0, ss = 0, other = 0;
        int none = 0, fc = 0, fcp = 0, ap = 0, app = 0;
        double achSum = 0.0;
        long dxSum = 0;

        foreach (var c in candidates)
        {
            achSum += c.Ach10000 / 10000.0;
            dxSum += c.DxScore;

            if (c.Ach10000 >= 1005000) sssp++;
            else if (c.Ach10000 >= 1000000) sss++;
            else if (c.Ach10000 >= 995000) ssp++;
            else if (c.Ach10000 >= 990000) ss++;
            else other++;

            switch (c.FcByte)
            {
                case 1: fc++; break;
                case 2: fcp++; break;
                case 3: ap++; break;
                case 4: app++; break;
                default: none++; break;
            }
        }

        var meanAch = achSum / n;
        var stdDev = 0.0;
        if (n > 1)
        {
            var varianceSum = 0.0;
            foreach (var c in candidates)
            {
                var diff = c.Ach10000 / 10000.0 - meanAch;
                varianceSum += diff * diff;
            }

            stdDev = Math.Round(Math.Sqrt(varianceSum / n), 2, MidpointRounding.AwayFromZero);
        }

        var avgAchievement = Math.Round(meanAch, 4, MidpointRounding.AwayFromZero);
        var avgDxScore = (int)Math.Round(dxSum / (double)n, MidpointRounding.AwayFromZero);
        var apRate = Math.Round((ap + app) * 100.0 / n, 1, MidpointRounding.AwayFromZero);
        var fcRate = Math.Round((fc + fcp + ap + app) * 100.0 / n, 1, MidpointRounding.AwayFromZero);

        return new MaiGroupRankStats(
            PlayedCount: n,
            ApRate: apRate,
            FcRate: fcRate,
            AvgDxScore: avgDxScore,
            MaxDxScore: maxDxScore,
            StdDev: stdDev,
            AvgAchievement: avgAchievement,
            RankDist: new MaiGroupRankDist(sssp, sss, ssp, ss, other),
            FcDist: new MaiGroupRankFcDist(none, fc, fcp, ap, app));
    }

    private static CompactChartSnapshotEntry? FindBestChartEntry(
        IReadOnlyList<CompactChartSnapshotEntry> entries,
        long songId,
        int levelIndex)
    {
        CompactChartSnapshotEntry? best = null;
        foreach (var entry in entries)
        {
            if (entry.SongId != songId || entry.LevelIdx != levelIndex) continue;

            if (!best.HasValue || IsBetterEntry(entry, best.Value))
            {
                best = entry;
            }
        }

        return best;
    }

    private static bool IsBetterEntry(CompactChartSnapshotEntry candidate, CompactChartSnapshotEntry existing)
    {
        if (candidate.Ach10000 != existing.Ach10000) return candidate.Ach10000 > existing.Ach10000;
        if (candidate.DxScore != existing.DxScore) return candidate.DxScore > existing.DxScore;
        if (candidate.FcByte != existing.FcByte) return candidate.FcByte > existing.FcByte;
        return candidate.FsByte > existing.FsByte;
    }

    private static int CompareAchievementFirst(RawRankCandidate a, RawRankCandidate b)
    {
        var cmp = b.Ach10000.CompareTo(a.Ach10000);
        if (cmp != 0) return cmp;
        cmp = b.DxScore.CompareTo(a.DxScore);
        if (cmp != 0) return cmp;
        cmp = b.Rating.CompareTo(a.Rating);
        if (cmp != 0) return cmp;
        return a.Qq.CompareTo(b.Qq);
    }

    private static int CompareDxFirst(RawRankCandidate a, RawRankCandidate b)
    {
        var cmp = b.DxScore.CompareTo(a.DxScore);
        if (cmp != 0) return cmp;
        cmp = b.Ach10000.CompareTo(a.Ach10000);
        if (cmp != 0) return cmp;
        cmp = b.Rating.CompareTo(a.Rating);
        if (cmp != 0) return cmp;
        return a.Qq.CompareTo(b.Qq);
    }

    private static List<MaiMaiSong> SearchDistinct(SongDb<MaiMaiSong> songDb, ReadOnlyMemory<char> query)
    {
        if (query.IsWhiteSpace()) return [];
        return songDb.SearchSong(query).DistinctBy(static s => s.Id).ToList();
    }

    private static bool TrySplitLeadingToken(
        ReadOnlyMemory<char> input,
        out ReadOnlyMemory<char> head,
        out ReadOnlyMemory<char> rest)
    {
        var trimmed = input.Trim();
        if (trimmed.IsEmpty)
        {
            head = default;
            rest = default;
            return false;
        }

        var span = trimmed.Span;
        var wsIdx = -1;
        for (var i = 0; i < span.Length; i++)
        {
            if (char.IsWhiteSpace(span[i]))
            {
                wsIdx = i;
                break;
            }
        }

        if (wsIdx < 0)
        {
            head = trimmed;
            rest = ReadOnlyMemory<char>.Empty;
            return true;
        }

        head = trimmed[..wsIdx];
        rest = trimmed[wsIdx..].TrimStart();
        return true;
    }

    private static bool TrySplitTrailingToken(
        ReadOnlyMemory<char> input,
        out ReadOnlyMemory<char> rest,
        out ReadOnlyMemory<char> tail)
    {
        var trimmed = input.Trim();
        if (trimmed.IsEmpty)
        {
            rest = default;
            tail = default;
            return false;
        }

        var span = trimmed.Span;
        var wsIdx = -1;
        for (var i = span.Length - 1; i >= 0; i--)
        {
            if (char.IsWhiteSpace(span[i]))
            {
                wsIdx = i;
                break;
            }
        }

        if (wsIdx < 0)
        {
            rest = ReadOnlyMemory<char>.Empty;
            tail = trimmed;
            return true;
        }

        rest = trimmed[..wsIdx].TrimEnd();
        tail = trimmed[(wsIdx + 1)..];
        return true;
    }

    private static bool IsDxSortToken(ReadOnlySpan<char> token) =>
        token.Equals("dx", StringComparison.OrdinalIgnoreCase) ||
        token.Equals("dx分", StringComparison.OrdinalIgnoreCase);

    private static bool TryParsePageToken(ReadOnlySpan<char> token, out int page)
    {
        page = 0;
        if (token.Length < 2) return false;

        if (token[0] is 'p' or 'P')
        {
            return TryParsePositiveInt(token[1..], out page);
        }

        if (token.Length >= 3 && token[0] == '第' && token[^1] == '页')
        {
            return TryParsePositiveInt(token[1..^1], out page);
        }

        return false;
    }

    private static bool TryParsePositiveInt(ReadOnlySpan<char> digits, out int value)
    {
        value = 0;
        if (digits.IsEmpty) return false;
        foreach (var ch in digits)
        {
            if (!char.IsAsciiDigit(ch)) return false;
        }

        return int.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out value) && value >= 1;
    }

    private static string? NormalizeTheme(string? theme)
    {
        if (string.IsNullOrWhiteSpace(theme)) return null;
        var trimmed = theme.Trim();
        if (trimmed.Equals(B50ThemeStore.RandomThemeId, StringComparison.OrdinalIgnoreCase)) return null;
        return trimmed.ToLowerInvariant();
    }

    private readonly record struct RawRankCandidate(
        long Qq,
        string Nickname,
        int Rating,
        int Ach10000,
        int DxScore,
        byte FcByte,
        byte FsByte);
}
