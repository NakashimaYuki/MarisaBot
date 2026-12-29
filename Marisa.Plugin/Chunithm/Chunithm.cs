using System.Diagnostics.CodeAnalysis;
using System.Dynamic;
using System.Globalization;
using Marisa.Database.Entity.Plugin.Chunithm;
using Marisa.Plugin.Shared.Chunithm;
using Marisa.Plugin.Shared.Chunithm.DataFetcher;
using Marisa.Plugin.Shared.Interface;
using Marisa.Plugin.Shared.Util;
using Marisa.Plugin.Shared.Util.SongDb;
using Marisa.Plugin.Shared.Util.SongGuessMaker;
using Newtonsoft.Json;
using NLog;

namespace Marisa.Plugin.Chunithm;

[MarisaPlugin(PluginPriority.Chunithm)]
[MarisaPluginDoc("音游 Chunithm 的相关功能")]
[MarisaPluginCommand("chunithm", "chu", "中二")]
[SuppressMessage("ReSharper", "UnusedMember.Local")]
public partial class Chunithm :
    MarisaPluginBase,
    IHandleCommonException,
    ICanReset,
    ICanBattleWithOthers,
    IMarisaPluginWithHelp,
    IMarisaPluginWithRetrieve<ChunithmSong>,
    IMarisaPluginWithCoverGuess<ChunithmSong, ChunithmGuess>
{
    private static readonly Logger Logger = LogManager.GetCurrentClassLogger();

    public Chunithm()
    {
        SongDb = new SongDb<ChunithmSong>(
            ResourceManager.ResourcePath + "/aliases.tsv",
            ResourceManager.TempPath + "/ChunithmSongAliasTemp.txt",
            LoadMergedSongList
        );

        SongGuessMaker = new SongGuessMaker<ChunithmSong, ChunithmGuess>(SongDb);
    }

    private static List<ChunithmSong> LoadMergedSongList()
    {
        var localSongs = LoadLocalSongInfo(Path.Join(ResourceManager.ResourcePath, "SongInfo.json"));

        IReadOnlyList<ChunithmSong> onlineSongs = [];
        try
        {
            onlineSongs = LxnsDataFetcher.GetSharedSongList();
        }
        catch (Exception ex)
        {
            Logger.Warn(ex, "Chunithm.SongDb failed to load shared Lxns song list; falling back to local SongInfo.json.");
        }

        return MergeSongLists(onlineSongs, localSongs);
    }

    internal static List<ChunithmSong> LoadLocalSongInfo(string songInfoPath)
    {
        if (!File.Exists(songInfoPath)) return [];

        try
        {
            var data = JsonConvert.DeserializeObject<ExpandoObject[]>(File.ReadAllText(songInfoPath)) as dynamic[];
            return data?.Select(d => new ChunithmSong(d, ChunithmSong.DataSource.LocalResource)).ToList() ?? [];
        }
        catch (Exception ex)
        {
            Logger.Warn(ex, "Failed to read local Chunithm SongInfo.json at {0}", songInfoPath);
            return [];
        }
    }

    /// <summary>
    ///     融合在线共享曲库（Lxns + 磁盘快照兜底）与本地 SongInfo.json：
    ///     以在线曲库为真源（补齐国服新曲与最新定数），并用本地 SongInfo.json 补充 .c2s 谱面路径与缺失的 MaxCombo，
    ///     同时保留仅存于本地的曲目，不修改在线缓存对象本身。
    /// </summary>
    public static List<ChunithmSong> MergeSongLists(
        IReadOnlyList<ChunithmSong> onlineSongs,
        IReadOnlyList<ChunithmSong> localSongs)
    {
        if (onlineSongs.Count == 0) return localSongs.ToList();

        var localById = new Dictionary<long, ChunithmSong>(localSongs.Count);
        var localByTitle = new Dictionary<string, ChunithmSong>(StringComparer.OrdinalIgnoreCase);
        foreach (var local in localSongs)
        {
            localById.TryAdd(local.Id, local);
            if (!string.IsNullOrWhiteSpace(local.Title))
            {
                localByTitle.TryAdd(local.Title, local);
            }
        }

        var merged = new List<ChunithmSong>(onlineSongs.Count + 64);
        var seenIds = new HashSet<long>(onlineSongs.Count);

        foreach (var online in onlineSongs)
        {
            if (!seenIds.Add(online.Id)) continue;

            localById.TryGetValue(online.Id, out var local);
            if (local is null && !string.IsNullOrWhiteSpace(online.Title))
            {
                localByTitle.TryGetValue(online.Title, out local);
            }

            merged.Add(online.IsLocalResource ? online : CloneWithLocalMetadata(online, local));
        }

        foreach (var local in localSongs)
        {
            if (seenIds.Add(local.Id))
            {
                merged.Add(local);
            }
        }

        return merged;
    }

    private static ChunithmSong CloneWithLocalMetadata(ChunithmSong online, ChunithmSong? local)
    {
        var beatmaps = new List<ExpandoObject>(online.Constants.Count);
        for (var i = 0; i < online.Constants.Count; i++)
        {
            var diffName = i < online.DiffNames.Count ? online.DiffNames[i] : "";
            var levelStr = i < online.Levels.Count ? online.Levels[i] : "";
            var charter  = i < online.Charters.Count ? online.Charters[i] : "";
            var chartName = i < online.ChartName.Count ? online.ChartName[i] : "";
            var maxCombo  = i < online.MaxCombo.Count ? online.MaxCombo[i] : 0L;
            var bpmStr = FormatBpmString(online, i);

            if (local is not null && !string.Equals(diffName, ChunithmSong.LevelLabel[5], StringComparison.OrdinalIgnoreCase))
            {
                var localIdx = FindMatchingDifficultyIndex(local, diffName, i);
                if (localIdx >= 0)
                {
                    if (string.IsNullOrEmpty(chartName) && localIdx < local.ChartName.Count)
                    {
                        chartName = local.ChartName[localIdx];
                    }
                    if (maxCombo <= 0 && localIdx < local.MaxCombo.Count)
                    {
                        maxCombo = local.MaxCombo[localIdx];
                    }
                    if (string.IsNullOrEmpty(bpmStr))
                    {
                        bpmStr = FormatBpmString(local, localIdx);
                    }
                }
            }

            dynamic bm = new ExpandoObject();
            bm.Constant  = online.Constants[i];
            bm.Charter   = charter;
            bm.LevelStr  = levelStr;
            bm.LevelName = diffName;
            bm.ChartName = chartName;
            bm.Bpm       = bpmStr;
            bm.MaxCombo  = maxCombo;
            beatmaps.Add(bm);
        }

        dynamic obj = new ExpandoObject();
        obj.Id       = online.Id;
        obj.Title    = online.Title;
        obj.Artist   = online.Artist;
        obj.Genre    = online.Genre;
        obj.Version  = online.Version;
        obj.Beatmaps = beatmaps;
        return new ChunithmSong(obj);
    }

    private static int FindMatchingDifficultyIndex(ChunithmSong local, string diffName, int fallbackIndex)
    {
        if (!string.IsNullOrEmpty(diffName))
        {
            for (var j = 0; j < local.DiffNames.Count; j++)
            {
                if (string.Equals(local.DiffNames[j], diffName, StringComparison.OrdinalIgnoreCase))
                {
                    return j;
                }
            }
        }

        return fallbackIndex >= 0 && fallbackIndex < local.DiffNames.Count ? fallbackIndex : -1;
    }

    private static string FormatBpmString(ChunithmSong song, int index)
    {
        if (index < 0 || index >= song.BpmList.Count) return "";
        var bpms = song.BpmList[index];
        if (bpms.Count == 0) return "";
        return string.Join(" - ", bpms.Select(b => b.ToString(CultureInfo.InvariantCulture)));
    }

    public void Reset()
    {
        SongDb.Reset();
        // 共享歌单缓存是 LxnsDataFetcher 的 static _songList（DivingFish 也走它），必须清；
        new LxnsDataFetcher(SongDb).Reset();
        new DivingFishDataFetcher(SongDb).Reset();
        new LouisDataFetcher(SongDb).Reset();
    }

    public SongGuessMaker<ChunithmSong, ChunithmGuess> SongGuessMaker { get; }

    public SongDb<ChunithmSong> SongDb { get; }

    public override Task ExceptionHandler(Exception exception, Message message)
    {
        if (CommonExceptionHandler.TryHandleCommonException(exception, message))
        {
            return Task.CompletedTask;
        }

        if (UserFriendlyErrorFormatter.TryFormat(exception, "chu", out var userMessage))
        {
            message.Reply(userMessage);
            return Task.CompletedTask;
        }

        return base.ExceptionHandler(exception, message);
    }
}
