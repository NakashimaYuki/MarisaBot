using System.Security.Cryptography;
using System.Text;
using Marisa.Plugin.Shared.Util.Cacheable;
using Marisa.Plugin.Shared.Util.SongDb;
using SixLabors.ImageSharp;

namespace Marisa.Plugin.Shared.MaiMaiDx;

public class MaiMaiSong : Song
{
    public static readonly Color[] LevelColor =
    [
        Color.FromRgb(82, 231, 43),
        Color.FromRgb(255, 168, 1),
        Color.FromRgb(255, 90, 102),
        Color.FromRgb(198, 79, 228),
        Color.FromRgb(219, 170, 255)
    ];

    public static readonly List<string> LevelNameAll =
    [
        "Basic",
        "Advanced",
        "Expert",
        "Master",
        "Re:Master"
    ];

    public static readonly List<string> LevelNameZh =
    [
        "绿",
        "黄",
        "红",
        "紫",
        "白"
    ];
    public readonly List<MaiMaiSongChart> Charts = new();
    public readonly MaiMaiSongInfo Info;
    public readonly string Type;

    public MaiMaiSong(dynamic data)
    {
        Id      = long.Parse(data.id);
        Title   = data.title;
        Title   = Title.Trim();
        Type    = data.type;
        Info    = new MaiMaiSongInfo(data.basic_info);
        Artist  = Info.Artist;
        Bpm     = Info.Bpm;
        Version = Info.From;

        // 宴定数归零
        foreach (var c in data.ds) Constants.Add(Id > 100000 ? 0 : c);

        foreach (var l in data.level)
        {
            Levels.Add(l);
        }

        for (var i = 0; i < Levels.Count; i++)
        {
            DiffNames.Add(LevelNameAll[i]);
        }

        foreach (var c in data.charts)
        {
            Charts.Add(new MaiMaiSongChart(c));

            var charter = c.charter == "-" ? "N/A" : c.charter;
            Charters.Add(charter);
        }
    }

    public bool NoCover =>
        !File.Exists($"{ResourceManager.ResourcePath}/cover/{Id}.jpg") &&
        !File.Exists($"{ResourceManager.ResourcePath}/cover/{Id}.png");

    public int Ra(int idx, double achievement, string? fc = null)
    {
        return SongScore.Ra(achievement, Constants[idx], fc);
    }

    public override string MaxLevel()
    {
        return Levels.Last();
    }

    public (double TapScore, double BonusScore) NoteScore(int levelIdx)
    {
        var notes = Charts[levelIdx].Notes;

        var tap    = notes[0];
        var hold   = notes[1];
        var slide  = notes[2];
        var touch  = Type == "DX" ? notes[3] : 0;
        var @break = notes.Last();

        var totalWeight = tap + 2 * hold + 3 * slide + 5 * @break + touch;
        var x = totalWeight > 0 ? 100.0 / totalWeight : 0.0;
        var y = @break > 0 ? 1.0 / @break : 0.0;
        return (x, y);
    }

    public override Image GetCover()
    {
        return ResourceManager.GetCover(Id, false);
    }

    public object BuildSongDataPayload(ChihoData? chihoData = null)
    {
        var prestige = (chihoData ?? ChihoData.Default).GetSongPrestige(Id);
        return new
        {
            Id, Title, Type,
            Info.Artist, Info.Genre, Info.Bpm, Info.From, Info.IsNew,
            Charts = Levels.Select((level, i) => new
            {
                Level    = level,
                Constant = Constants[i],
                Charter  = Charters[i],
                Notes    = Charts[i].Notes,
                MaxDx    = Charts[i].Notes.Sum() * 3
            }).ToList(),
            Prestige = prestige is null ? (object?)null : new
            {
                prestige.Tier, prestige.AreaName, prestige.GateKey, prestige.FrameId, prestige.IconId
            }
        };
    }

    public override string GetImage()
    {
        // 区域和奖励素材不在歌曲 Hash() 中。仅特殊曲按这些字段失效，并用同一份目录渲染。
        var chihoData = ChihoData.Default;
        var prestige = chihoData.GetSongPrestige(Id);
        var suffix = "capsule-v1";
        if (prestige is not null)
        {
            var label = Encoding.UTF8.GetBytes(
                $"{prestige.AreaName}|{prestige.GateKey}|{prestige.FrameId}|{prestige.IconId}");
            suffix = $"prestige-v2.{prestige.Tier}.{Convert.ToHexString(SHA256.HashData(label))[..16]}";
        }
        var path = Path.Join(ResourceManager.TempPath, $"Detail.{Id}.{Hash()}.{suffix}.b64");
        return new CacheableText(path, () =>
        {
            var ctx = new WebContext();
            ctx.Put("SongData", BuildSongDataPayload(chihoData));
            return WebApi.MaiMaiSong(ctx.Id).Result;
        }).Value;
    }
}
