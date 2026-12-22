using System.Dynamic;
using Flurl.Http;
using Marisa.Database.Entity.Plugin.MaiMaiDx;
using Marisa.Plugin.Shared.Interface;
using Marisa.Plugin.Shared.MaiMaiDx;
using Marisa.Plugin.Shared.Util.SongDb;
using Marisa.Plugin.Shared.Util.SongGuessMaker;
using Newtonsoft.Json;

namespace Marisa.Plugin.MaiMaiDx;

[MarisaPluginDoc("音游 maimai DX 的相关功能")]
[MarisaPlugin(PluginPriority.MaiMaiDx)]
[MarisaPluginCommand("maimai", "mai", "舞萌")]
public partial class MaiMaiDx :
    MarisaPluginBase,
    IHandleCommonException,
    ICanReset,
    ICanBattleWithOthers,
    IMarisaPluginWithHelp,
    IMarisaPluginWithRetrieve<MaiMaiSong>,
    IMarisaPluginWithCoverGuess<MaiMaiSong, MaiMaiDxGuess>

{
    public MaiMaiDx()
    {
        SongDb = new SongDb<MaiMaiSong>(
            ResourceManager.ResourcePath + "/aliases.tsv",
            ResourceManager.TempPath + "/MaiMaiSongAliasTemp.txt",
            () =>
            {
                try
                {
                    var data = "https://www.diving-fish.com/api/maimaidxprober/music_data".GetJsonListAsync().Result;

                    return data.Select(d => new MaiMaiSong(d)).ToList();
                }
                catch
                {
                    var data = JsonConvert.DeserializeObject<ExpandoObject[]>(
                        File.ReadAllText(ResourceManager.ResourcePath + "/SongInfo.json")
                    ) as dynamic[];
                    return data!.Select(d => new MaiMaiSong(d)).ToList();
                }
            }
        );

        SongGuessMaker = new SongGuessMaker<MaiMaiSong, MaiMaiDxGuess>(SongDb, song => song.Id <= 100000);
    }

    public void Reset()
    {
        ResetCaches();
        RecommendationDifficultyCatalog.Reset();
        Ma2ChartCatalog.Default.Reset();
        SongDb.Reset();
        _dataFetchers.Clear();
    }

    public SongGuessMaker<MaiMaiSong, MaiMaiDxGuess> SongGuessMaker { get; }


    public SongDb<MaiMaiSong> SongDb { get; }


    public override Task ExceptionHandler(Exception exception, Message message)
    {
        if (UserFriendlyErrorFormatter.TryFormat(exception, "mai", out var friendlyMessage))
        {
            message.Reply(friendlyMessage);
            return Task.CompletedTask;
        }

        if (CommonExceptionHandler.TryHandleCommonException(exception, message))
        {
            return Task.CompletedTask;
        }

        return base.ExceptionHandler(exception, message);
    }
}
