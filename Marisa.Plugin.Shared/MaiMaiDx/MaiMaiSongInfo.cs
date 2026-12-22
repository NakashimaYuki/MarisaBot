using Marisa.Configuration;

namespace Marisa.Plugin.Shared.MaiMaiDx;

public class MaiMaiSongInfo
{
    /// <summary>
    ///     仅用于单元测试覆盖 config.yaml 的 <see cref="MaiMaiConfiguration.EnableDualVersionB15" />；生产环境保持 null。
    /// </summary>
    public static bool? DualVersionB15Override { get; set; }

    private static readonly HashSet<string> DualB15VersionNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "maimai でらっくす PRiSM PLUS",
        "maimai でらっくす CiRCLE",
        "maimai でらっくす CiRCLE PLUS",
        "舞萌DX 2026",
        "舞萌DX 2027",
    };

    public static bool IsDualVersionB15Enabled =>
        DualVersionB15Override ?? (ConfigurationManager.TryGetConfiguration()?.MaiMai?.EnableDualVersionB15 ?? false);

    public string Title;
    public string Artist;
    public string Genre;
    public long Bpm;
    public string ReleaseDate;
    public string From;

    private bool _isNew;

    public bool IsNew
    {
        get => _isNew || (IsDualVersionB15Enabled && !string.IsNullOrWhiteSpace(From) && DualB15VersionNames.Contains(From.Trim()));
        set => _isNew = value;
    }

    public MaiMaiSongInfo(dynamic data)
    {
        Title       = data.title;
        Title       = Title.Trim();
        Artist      = data.artist;
        Genre       = data.genre;
        Bpm         = data.bpm;
        ReleaseDate = data.release_date;
        From        = data.from;
        _isNew      = data.is_new;
    }
}