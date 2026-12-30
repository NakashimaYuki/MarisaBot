namespace Marisa.Plugin.Shared.MaiMaiDx;

/// <summary>
///     完成表（plate progress）所用的数据表 + 命令解析。
///     支持版本代字、谱师、类别、作曲家、难度 label、定数等选择条件。
/// </summary>
public static class PlateData
{
    public const string CommandSuffix = "完成表";
    public const string BestCommandSuffix = "50";
    private const string OptionalDaiSuffix = "代";
    private const string RevivalGenreToken = "复活曲";

    /// <summary>
    ///     歌曲范围为「旧框（FiNALE 及之前）」的牌子：舞将/舞极/舞神/舞舞舞 与 霸者。
    ///     都覆盖同一批旧版本歌曲，均需打 Re:MASTER（走 <see cref="FinaleAndEarlierRemasterEntries"/> 白名单）。
    ///     舞系的成绩要求由命令里写的档位决定；霸者是特例，固定要求全曲达成率 ≥ 80%（A）。
    /// </summary>
    private static readonly HashSet<string> FinaleAndEarlierPlateKanji = ["舞", "霸者"];

    public enum Dimension { Achievement, Fc, Fs, DxScore }

    public enum PlateScope { VersionGroup, FinaleAndEarlier }

    /// <summary>
    ///     阈值定义。用 ordinal value 比较：score 的对应字段 ≥ Level 即视作达标。
    /// </summary>
    public sealed record Threshold(Dimension Dim, int Level, string DisplayName);

    /// <summary>
    ///     查询范围条件；多个条件取交集。
    /// </summary>
    public abstract record Selector(string Display)
    {
        /// <summary>
        ///     版本。Versions 是 diving-fish basic_info.from 字段值集合。
        ///     ImpliedThreshold：特例牌子（如霸者）固定自带的成绩要求；用户未显式给阈值时启用。
        ///     IsSinglePlate：单一版本牌子为 true，多版本/版本区间为 false（不出游戏内姓名框）。
        /// </summary>
        public sealed record Plate(
            string Kanji,
            string[] Versions,
            PlateScope Scope = PlateScope.VersionGroup,
            Threshold? ImpliedThreshold = null,
            bool IsSinglePlate = true) : Selector(Kanji);

        /// <summary>游戏内区域（ちほー / 系列 / 七大区域 / 万花筒）。SongIds 为该区域包含的歌曲 ID 集合。</summary>
        public sealed record Area(string AreaId, string DisplayName, IReadOnlySet<long> SongIds) : Selector(DisplayName);

        /// <summary>谱师。Name 与 song.Charters[i] 匹配（Scope 模式下执行 ASCII 边界安全匹配）。</summary>
        public sealed record Charter(string Name, bool Bounded = false) : Selector(Name);

        /// <summary>
        ///     谱师别名：用户输中文 / 罗马音别名 → 一组 canonical 谱师 substring，与 song.Charters[i] 做 OR substring 匹配。
        ///     一个别名映射多个 substring，用于合并同一谱师的本名、高难马甲与合作名义
        ///     （如「沙发太」同时覆盖 サファ太 与马甲 -ZONE- SaFaRi）。Input 是用户输入的别名（用于显示）。
        ///     Exclude：尽管含某 Name substring、但不属于本人的署名（如「サファ太 respects for 小鳥遊さん」
        ///     含「小鳥遊」却是 サファ太 的致敬独谱），命中 Exclude 的 chart 不计入。
        /// </summary>
        public sealed record CharterAlias(IReadOnlyList<string> Names, IReadOnlyList<string> Exclude, string Input) : Selector(Input);

        /// <summary>类别。FullName 与 song.Info.Genre 精确匹配；Alias 是用户输入的别名（用于显示）。</summary>
        public sealed record Genre(string FullName, string Alias) : Selector(Alias);

        /// <summary>
        ///     复活曲集合（虚拟类别，匹配 <see cref="RevivalSongIds"/> 里的歌）。
        ///     与版本代字组合时表示「首发自该版本的复活曲」——此时版本牌的复活曲排除被绕过。
        /// </summary>
        public sealed record Revival() : Selector(RevivalGenreToken);

        /// <summary>作曲家。Name 与 song.Info.Artist 匹配（song-level；支持 ArtistAliasMap 与黑→黒归一；Scope 模式执行 ASCII 边界安全匹配）。</summary>
        public sealed record Artist(string Name, bool Bounded = false) : Selector(Name);

        /// <summary>
        ///     谱师 ∪ 作曲家：当 Name 同时命中某 charter 与某 artist 时使用
        ///     （例如 "rintaro soma" 既写谱又作曲）。handler 按 OR 筛 — 谱师维度命中或作曲家维度命中均收录。
        /// </summary>
        public sealed record CharterOrArtist(string Name, bool Bounded = false) : Selector(Name);

        /// <summary>难度 label：用户输 "13" / "13+" 这种游戏内显示难度，匹 song.Levels[i] 精确相等。</summary>
        public sealed record Level(string Label) : Selector(Label);

        /// <summary>定数：用户输 "13.5" / "14.7" 这种小数（必含小数点），匹 song.Constants[i]。</summary>
        public sealed record Constant(double Value) : Selector(Value.ToString("F1"));

        public sealed record ConstantRange(double Minimum, double Maximum)
            : Selector($"{Minimum:F1} - {Maximum:F1}");
    }

    /// <summary>
    ///     完整查询：一组 Selectors（AND 合取——所有 selector 都命中的 chart 才入选）+ 阈值 + 难度。
    /// </summary>
    public sealed record Query(IReadOnlyList<Selector> Selectors, Threshold Threshold, IReadOnlyList<int> LevelIdxes);

    /// <summary>非版本查询的默认难度：MASTER + Re:MASTER。</summary>
    public static readonly IReadOnlyList<int> DefaultLevelIdxes = [3, 4];

    private static readonly IReadOnlyList<int> DefaultPlateLevelIdxes = [3];

    /// <summary>默认阈值（"将"=SSS）。用户未指定阈值时自动应用。</summary>
    public static readonly Threshold DefaultThreshold = new(Dimension.Achievement, 12, "SSS");

    public enum ErrorKind { NotPlateCommand, EmptyQuery, UnknownSelector, ConflictingSelector, InvalidDifficulty, InvalidVersion }

    public sealed record ParseError(ErrorKind Kind, string? Detail = null);

    /// <summary>Achievement 段位顺序值。0=D，13=SSS+。</summary>
    public static int AchievementLevel(double achievement) => achievement switch
    {
        >= 100.5 => 13, // SSS+
        >= 100   => 12, // SSS
        >= 99.5  => 11, // SS+
        >= 99    => 10, // SS
        >= 98    => 9,  // S+
        >= 97    => 8,  // S
        >= 94    => 7,  // AAA
        >= 90    => 6,  // AA
        >= 80    => 5,  // A
        >= 75    => 4,  // BBB
        >= 70    => 3,  // BB
        >= 60    => 2,  // B
        >= 50    => 1,  // C
        _        => 0,  // D
    };

    /// <summary>Fc 字段顺序值。0=空，4=app(AP+)。</summary>
    public static int FcLevel(string? fc) => fc switch
    {
        "fc"  => 1,
        "fcp" => 2,
        "ap"  => 3,
        "app" => 4,
        _     => 0,
    };

    /// <summary>
    ///     Fs 字段顺序值。0=空，5=FDX+。sync 是 maimai でらっくす 早期成就，比 fs 还低。
    ///     diving-fish API 用 "fsd"/"fsdp" (FDX/FDX+) 命名；AllNet 内部也是 fsd/fsdp；
    ///     旧别名 "fdx"/"fdxp" 仍接受以防 fixture / 第三方源用旧命名。
    /// </summary>
    public static int FsLevel(string? fs) => fs switch
    {
        "sync"          => 1,
        "fs"            => 2,
        "fsp"           => 3,
        "fsd" or "fdx"  => 4,
        "fsdp" or "fdxp" => 5,
        _               => 0,
    };

    /// <summary>
    ///     DX Score 星档（官方 1★-5★，对应 max DX 的 85/90/93/95/97%；6★ 为社区用法，99%）。
    ///     用整数运算避免浮点误差：dxScore * 100 ≥ maxDx * pct 等价于 dxScore / maxDx ≥ pct/100。
    ///     注意：maimai でらっくす BUDDiES 官方 plate marker 也只到 5★，icon asset 只有这 5 档。
    ///     maxDx 接 long 是因为生产代码用 song.Charts[i].Notes.Sum() * 3 自然推 long
    ///     （Notes 是 List long）；call site 不用手动 cast。
    /// </summary>
    public static int DxScoreStar(int dxScore, long maxDx)
    {
        if (maxDx <= 0) return 0;
        var hundred = dxScore * 100L;
        if (hundred >= maxDx * 99L) return 6;
        if (hundred >= maxDx * 97L) return 5;
        if (hundred >= maxDx * 95L) return 4;
        if (hundred >= maxDx * 93L) return 3;
        if (hundred >= maxDx * 90L) return 2;
        if (hundred >= maxDx * 85L) return 1;
        return 0;
    }

    /// <summary>
    ///     给定 score 字段值，返回该 score 在指定维度上的 ordinal。
    ///     DxScore 维度需要 chart maxDx 才能算（不只看 score 字段），所以这个 helper 不处理；
    ///     调用方用 <see cref="DxScoreStar"/> 单独算。
    /// </summary>
    public static int LevelOf(Dimension dim, SongScore score) => dim switch
    {
        Dimension.Achievement => AchievementLevel(score.Achievement),
        Dimension.Fc          => FcLevel(score.Fc),
        Dimension.Fs          => FsLevel(score.Fs),
        _                     => 0,
    };

    public static bool IsSatisfied(Threshold threshold, SongScore? score, MaiMaiSong song, int levelIdx)
    {
        if (score is null) return false;
        if (threshold.Dim != Dimension.DxScore) return LevelOf(threshold.Dim, score) >= threshold.Level;

        var maxDx = levelIdx < song.Charts.Count ? song.Charts[levelIdx].Notes.Sum() * 3L : 0L;
        return DxScoreStar(score.DxScore, maxDx) >= threshold.Level;
    }

    private static readonly string[] FinaleAndEarlierVersions =
    [
        "maimai",
        "maimai PLUS",
        "maimai GreeN",
        "maimai GreeN PLUS",
        "maimai ORANGE",
        "maimai ORANGE PLUS",
        "maimai PiNK",
        "maimai PiNK PLUS",
        "maimai MURASAKi",
        "maimai MURASAKi PLUS",
        "maimai MiLK",
        "MiLK PLUS",
        "maimai FiNALE",
    ];

    // diving-fish 只有歌曲级发布日期；「舞/霸者」的 Re:MASTER 采用白名单，避免后续 DX 时代追加旧曲白谱时自动误计入。
    // 注：原列入的 39(146)/妄想感傷代償連盟(731)/ヒバナ(792) 是复活曲，已移至 RevivalSongEntries 整曲排除。
    private static readonly (long Id, string Title)[] FinaleAndEarlierRemasterEntries =
    [
        (17,  "Future"),
        (22,  "In Chaos"),
        (23,  "Crush On You"),
        (24,  "Sun Dance"),
        (58,  "Endless World"),
        (61,  "Beat Of Mind"),
        (62,  "檄！帝国華撃団(改)"),
        (65,  "ZIGG-ZAGG"),
        (66,  "ワールズエンド・ダンスホール"),
        (70,  "ジングルベル"),
        (71,  "マトリョシカ"),
        (80,  "City Escape: Act1"),
        (81,  "Rooftop Run: Act1"),
        (100, "Tell Your World"),
        (107, "ロミオとシンデレラ"),
        (143, "Fragrance"),
        (145, "Starlight Disco"),
        (198, "カゲロウデイズ"),
        (200, "Bad Apple!! feat nomico"),
        (204, "ナイト・オブ・ナイツ"),
        (226, "Blew Moon"),
        (227, "Garakuta Doll Play"),
        (247, "Danza zandA"),
        (255, "Burning Hearts ～炎のANGEL～"),
        (256, "いーあるふぁんくらぶ"),
        (265, "Save This World νMIX"),
        (266, "Living Universe"),
        (282, "からくりピエロ"),
        (295, "緋色のDance"),
        (296, "明星ロケット"),
        (299, "ロストワンの号哭"),
        (301, "患部で止まってすぐ溶ける～狂気の優曇華院"),
        (310, "エピクロスの虹はもう見えない"),
        (312, "ってゐ！ ～えいえんてゐVer～"),
        (365, "ガラテアの螺旋"),
        (414, "若い力 -SEGA HARD GIRLS MIX-"),
        (496, "AMAZING MIGHTYYYY!!!!"),
        (513, "だんだん早くなる"),
        (532, "洗脳"),
        (589, "Panopticon"),
        (741, "インビジブル"),
        (756, "CYBER Sparks"),
        (759, "サドマミホリック"),
        (763, "はやくそれになりたい！"),
        (777, "花と、雪と、ドラムンベース。"),
        (793, "ロキ"),
        (799, "QZKago Requiem"),
        (803, "Schwarzschild"),
        (806, "ナイトメア☆パーティーナイト"),
        (809, "結ンデ開イテ羅刹ト骸"),
        (812, "Alea jacta est!"),
        (816, "クレイジークレイジーダンサーズ"),
        (818, "隠然"),
        (820, "FFT"),
        (825, "雷切-RAIKIRI-"),
        (830, "立ち入り禁止"),
        (833, "the EmpErroR"),
        (834, "PANDORA PARADOXXX"),
        (838, "最終鬼畜妹フランドール・S"),
    ];

    private static readonly HashSet<long> FinaleAndEarlierRemasterSongIds =
        FinaleAndEarlierRemasterEntries.Select(e => e.Id).ToHashSet();

    /// <summary>
    ///     复活曲：曾从国服删除、后又重新上线的歌。游戏不会把复活曲重新计入版本完成牌（姓名框），
    ///     完成表同样整曲排除（所有难度，含「舞」）。来源：RemyWiki 舞萌DX 各版本(China)「Revived Songs」段
    ///     ∩ diving-fish 现役曲库。仅收录在国服「删除→复活」过的；「首发缺席→后补」类（おこちゃま戦争 382 /
    ///     拝啓ドッペルゲンガー 711）按难度档表现不一致，暂不收录。
    ///     另：魔理沙は大変なものを盗んでいきました(201) 虽国服删过又复活，但属姓名框系统上线（2021）前因合规原因
    ///     的本地临时下架（非全系列删除、日亚服从未删、于姓名框上线当版复活），实测仍计入超牌，故不收录。
    /// </summary>
    private static readonly (long Id, string Title)[] RevivalSongEntries =
    [
        (44,    "ハッピーシンセサイザ"),
        (146,   "39"),
        (185,   "＊ハロー、プラネット。"),
        (189,   "弱虫モンブラン"),
        (281,   "ダブルラリアット"),
        (341,   "二息歩行"),
        (419,   "ストリーミングハート"),
        (451,   "頓珍漢の宴"),
        (455,   "Counselor"),
        (460,   "閃鋼のブリューナク"),
        (524,   "Hand in Hand"),
        (687,   "共感覚おばけ"),
        (688,   "麒麟"),
        (712,   "ミラクル・ショッピング"),
        (731,   "妄想感傷代償連盟"),
        (792,   "ヒバナ"),
        (853,   "前前前世"),
        (10146, "39"),
        (11213, "Arty Party"),
        (11253, "おジャ魔女カーニバル!!"),
        (11267, "ディカディズム"),
    ];

    private static readonly HashSet<long> RevivalSongIds =
        RevivalSongEntries.Select(e => e.Id).ToHashSet();

    public static bool IsRevivalSong(long songId) => RevivalSongIds.Contains(songId);

    /// <summary>
    ///     ジングルベル(SD, 70)出身是圣诞期间限定（ORANGE PLUS 起才常驻），游戏内三个真牌
    ///     （真極/真神/真舞舞）的条件历来不含它；舞/霸者则计入。仅当查询就是显示真实牌子的
    ///     真代完成表（<see cref="NamePlateImage"/> 命中）时整曲排除。
    /// </summary>
    private const long JingleBellSdSongId = 70;

    public static bool IsPlateExcludedSong(Query query, MaiMaiSong song) =>
        song.Id == JingleBellSdSongId
        && query.Selectors is [Selector.Plate { Kanji: "真", IsSinglePlate: true }]
        && NamePlateImage(query) != null;

    /// <summary>
    ///     26 代时间顺序表（0..25，不含合集牌 舞/霸者）。
    ///     7 组繁简异体共享相同 rank，多版本/版本区间按此表从旧到新展开并去重。
    /// </summary>
    public static readonly IReadOnlyList<(int Rank, string CanonicalKanji, string[] Aliases, string[] Versions)> VersionChronology =
    [
        (0,  "真", ["真"],        ["maimai", "maimai PLUS"]),
        (1,  "超", ["超"],        ["maimai GreeN"]),
        (2,  "檄", ["檄"],        ["maimai GreeN PLUS"]),
        (3,  "橙", ["橙"],        ["maimai ORANGE"]),
        (4,  "暁", ["暁", "晓"],  ["maimai ORANGE PLUS"]),
        (5,  "桃", ["桃"],        ["maimai PiNK"]),
        (6,  "櫻", ["櫻", "樱"],  ["maimai PiNK PLUS"]),
        (7,  "紫", ["紫"],        ["maimai MURASAKi"]),
        (8,  "菫", ["菫", "堇"],  ["maimai MURASAKi PLUS"]),
        (9,  "白", ["白"],        ["maimai MiLK"]),
        (10, "雪", ["雪"],        ["MiLK PLUS"]),
        (11, "輝", ["輝", "辉"],  ["maimai FiNALE"]),
        (12, "熊", ["熊"],        ["maimai でらっくす"]),
        (13, "華", ["華", "华"],  ["maimai でらっくす"]),
        (14, "爽", ["爽"],        ["maimai でらっくす Splash"]),
        (15, "煌", ["煌"],        ["maimai でらっくす Splash"]),
        (16, "宙", ["宙"],        ["maimai でらっくす UNiVERSE"]),
        (17, "星", ["星"],        ["maimai でらっくす UNiVERSE"]),
        (18, "祭", ["祭"],        ["maimai でらっくす FESTiVAL"]),
        (19, "祝", ["祝"],        ["maimai でらっくす FESTiVAL"]),
        (20, "双", ["双"],        ["maimai でらっくす BUDDiES"]),
        (21, "宴", ["宴"],        ["maimai でらっくす BUDDiES"]),
        (22, "鏡", ["鏡", "镜"],  ["maimai でらっくす PRiSM"]),
        (23, "彩", ["彩"],        ["maimai でらっくす PRiSM PLUS"]),
        (24, "丸", ["丸"],        ["maimai でらっくす CiRCLE", "maimai でらっくす CiRCLE PLUS"]),
        (25, "廻", ["廻", "回"],  ["maimai でらっくす CiRCLE", "maimai でらっくす CiRCLE PLUS"]),
    ];

    private static readonly Dictionary<char, int> OrderedPlateRankMap = BuildOrderedPlateRankMap();

    private static Dictionary<char, int> BuildOrderedPlateRankMap()
    {
        var map = new Dictionary<char, int>();
        foreach (var (rank, _, aliases, _) in VersionChronology)
            foreach (var alias in aliases)
                map[alias[0]] = rank;
        return map;
    }

    /// <summary>
    ///     代字 → diving-fish 版本字符串集合。
    ///     繁简体/异体差异（暁/晓 櫻/樱 菫/堇 輝/辉 華/华 鏡/镜 廻/回）双向都收录指向同一个版本集合。
    ///     真：两个 from 字段都查（旧版 PLUS 在 diving-fish 是独立条目）。
    ///     熊/華、爽/煌、宙/星、祭/祝、双/宴：DX 时代 PLUS 已被 diving-fish 合并到主版本下，
    ///     所以两个代字都映射到同一个 from 字符串。
    ///     特例：国服 舞萌DX 2025 为 BUDDiES PLUS + PRiSM，但全曲打完仅给鏡/镜牌（from="maimai でらっくす PRiSM"）；
    ///     舞萌DX 2026 为仅含 PRiSM PLUS 的短版本，打完仅给彩牌（from="maimai でらっくす PRiSM PLUS"）。
    ///     丸/廻(回)：国服 舞萌DX 2027 为 CiRCLE + CiRCLE PLUS 合并版本，打完同时获得丸、廻两枚牌子，
    ///     两代字均映射到 CiRCLE / CiRCLE PLUS 同一版本集合。
    /// </summary>
    public static readonly Dictionary<string, string[]> PlateVersionMap = new()
    {
        ["舞"]   = FinaleAndEarlierVersions,
        ["霸者"] = FinaleAndEarlierVersions, // 特例：舞系同款歌曲（旧框），固定要求全曲达成率 ≥ 80%（A）
        ["真"]   = ["maimai", "maimai PLUS"],
        ["超"] = ["maimai GreeN"],
        ["檄"] = ["maimai GreeN PLUS"],
        ["橙"] = ["maimai ORANGE"],
        ["暁"] = ["maimai ORANGE PLUS"],
        ["晓"] = ["maimai ORANGE PLUS"],
        ["桃"] = ["maimai PiNK"],
        ["櫻"] = ["maimai PiNK PLUS"],
        ["樱"] = ["maimai PiNK PLUS"],
        ["紫"] = ["maimai MURASAKi"],
        ["菫"] = ["maimai MURASAKi PLUS"],
        ["堇"] = ["maimai MURASAKi PLUS"],
        ["白"] = ["maimai MiLK"],
        ["雪"] = ["MiLK PLUS"],
        ["輝"] = ["maimai FiNALE"],
        ["辉"] = ["maimai FiNALE"],
        ["熊"] = ["maimai でらっくす"],
        ["華"] = ["maimai でらっくす"],
        ["华"] = ["maimai でらっくす"],
        ["爽"] = ["maimai でらっくす Splash"],
        ["煌"] = ["maimai でらっくす Splash"],
        ["宙"] = ["maimai でらっくす UNiVERSE"],
        ["星"] = ["maimai でらっくす UNiVERSE"],
        ["祭"] = ["maimai でらっくす FESTiVAL"],
        ["祝"] = ["maimai でらっくす FESTiVAL"],
        ["双"] = ["maimai でらっくす BUDDiES"],
        ["宴"] = ["maimai でらっくす BUDDiES"],
        ["鏡"] = ["maimai でらっくす PRiSM"],
        ["镜"] = ["maimai でらっくす PRiSM"],
        ["彩"] = ["maimai でらっくす PRiSM PLUS"],
        ["丸"] = ["maimai でらっくす CiRCLE", "maimai でらっくす CiRCLE PLUS"],
        ["廻"] = ["maimai でらっくす CiRCLE", "maimai でらっくす CiRCLE PLUS"],
        ["回"] = ["maimai でらっくす CiRCLE", "maimai でらっくす CiRCLE PLUS"],
    };

    /// <summary>
    ///     牌名本身就固定了成绩要求的特例牌子（命令里不用、也不能再写档位）。
    ///     霸者：舞系同款歌曲，全曲达成率 ≥ 80%（A）。
    /// </summary>
    private static readonly Dictionary<string, Threshold> NamedPlateImpliedThreshold = new()
    {
        ["霸者"] = new(Dimension.Achievement, 5, "A"),
    };

    /// <summary>
    ///     游戏内成就姓名框贴图：版本代字 → 该版「極」牌贴图 id。極/将/神/舞舞 为连续 4 号。
    ///     真系历来无「将」且只占 6101-6103 三号，在 <see cref="NamePlateImage"/> 里单独处理。
    /// </summary>
    private static readonly Dictionary<string, int> NamePlateKiwamiId = new()
    {
        ["超"] = 6104, ["檄"] = 6108, ["橙"] = 6112, ["暁"] = 6116, ["晓"] = 6116,
        ["桃"] = 6120, ["櫻"] = 6124, ["樱"] = 6124, ["紫"] = 6128, ["菫"] = 6132, ["堇"] = 6132,
        ["白"] = 6136, ["雪"] = 6140, ["輝"] = 6144, ["辉"] = 6144, ["舞"] = 6149,
        ["熊"] = 55101, ["華"] = 109101, ["华"] = 109101, ["爽"] = 159101, ["煌"] = 209101,
        ["宙"] = 259101, ["星"] = 309101, ["祭"] = 359101, ["祝"] = 409101,
        ["双"] = 459101, ["宴"] = 509101, ["鏡"] = 559101, ["镜"] = 559101, ["彩"] = 609101,
        ["丸"] = 659101, ["廻"] = 709101, ["回"] = 709101,
    };

    /// <summary>
    ///     查询对应的游戏内姓名框贴图文件名；无对应姓名框时为 null。
    ///     仅当查询恰为「单个版本代字 + 極/将/神/舞舞 之一的阈值」时命中；霸者用其固有阈值（A）。
    /// </summary>
    public static string? NamePlateImage(Query query)
    {
        if (query.Selectors is not [Selector.Plate { IsSinglePlate: true } plate]) return null;

        var (dim, level) = (query.Threshold.Dim, query.Threshold.Level);

        if (plate.Kanji == "霸者")
        {
            return dim == Dimension.Achievement && level == 5 ? PlateImageName(6148) : null;
        }

        var offset = (dim, level) switch
        {
            (Dimension.Fc, 1)           => 0, // 極 = FC
            (Dimension.Achievement, 12) => 1, // 将 = SSS
            (Dimension.Fc, 3)           => 2, // 神 = AP
            (Dimension.Fs, 4)           => 3, // 舞舞 = FDX
            _                           => -1,
        };
        if (offset < 0) return null;

        if (plate.Kanji == "真")
        {
            return offset switch
            {
                0 => PlateImageName(6101),
                2 => PlateImageName(6102),
                3 => PlateImageName(6103),
                _ => null,
            };
        }

        return NamePlateKiwamiId.TryGetValue(plate.Kanji, out var kiwami) ? PlateImageName(kiwami + offset) : null;
    }

    private static string PlateImageName(int id) => $"UI_Plate_{id:D6}.png";

    /// <summary>姓名框实际条件下的全难度谱面（舞/霸者含白名单 Re:MASTER，不含宴谱）；无对应姓名框时为空。</summary>
    public static IReadOnlyList<(double Constant, int LevelIdx, MaiMaiSong Song)> NamePlateCharts(
        Query query,
        IEnumerable<MaiMaiSong> songs)
    {
        if (NamePlateImage(query) == null) return [];

        var plate = (Selector.Plate)query.Selectors[0];
        int[] levelIdxes = plate.Scope == PlateScope.FinaleAndEarlier ? [0, 1, 2, 3, 4] : [0, 1, 2, 3];
        return SelectCharts(query with { LevelIdxes = levelIdxes }, songs.Where(song => song.Id < 100000));
    }

    /// <summary>
    ///     国服中文版本名 → diving-fish 标准版本名别名映射。
    ///     用于兼容部分曲库/数据源将 basic_info.from 写作「舞萌DX 2026」「舞萌DX 2027」的情况，
    ///     同时保持 <see cref="PlateVersionMap" /> 的既有标准值集合不变。
    /// </summary>
    public static readonly Dictionary<string, string> VersionFromAliasMap = new(StringComparer.OrdinalIgnoreCase)
    {
        ["舞萌DX 2026"] = "maimai でらっくす PRiSM PLUS",
        ["舞萌DX2026"]  = "maimai でらっくす PRiSM PLUS",
        ["舞萌DX 2027"] = "maimai でらっくす CiRCLE",
        ["舞萌DX2027"]  = "maimai でらっくす CiRCLE",
    };

    public static string NormalizeVersionFrom(string? version)
    {
        if (string.IsNullOrWhiteSpace(version)) return string.Empty;
        var trimmed = version.Trim();
        return VersionFromAliasMap.TryGetValue(trimmed, out var canonical) ? canonical : trimmed;
    }

    public static bool VersionMatches(string expectedVersion, string? candidateVersion)
    {
        if (string.IsNullOrWhiteSpace(candidateVersion)) return false;
        return string.Equals(
            NormalizeVersionFrom(expectedVersion),
            NormalizeVersionFrom(candidateVersion),
            StringComparison.OrdinalIgnoreCase);
    }

    public static bool MatchPlate(Selector.Plate plate, MaiMaiSong song, int levelIdx, bool includeRevival = false)
    {
        if (!plate.Versions.Any(v => VersionMatches(v, song.Version)))
        {
            return false;
        }

        // 复活曲不计入任何版本完成牌（含「舞/霸者」），整曲排除。
        // 例外：查询里带「复活曲」selector 时（如「真复活曲」），意图是筛该版本首发的复活曲，故不排除。
        if (!includeRevival && RevivalSongIds.Contains(song.Id))
        {
            return false;
        }

        return plate.Scope != PlateScope.FinaleAndEarlier
               || IsFinaleAndEarlierChart(song.Id, levelIdx);
    }

    public static bool IsFinaleAndEarlierChart(long songId, int levelIdx) =>
        levelIdx != 4 || FinaleAndEarlierRemasterSongIds.Contains(songId);

    /// <summary>类别别名 → diving-fish basic_info.genre 实际值。</summary>
    public static readonly Dictionary<string, string> GenreAliasMap = new(StringComparer.OrdinalIgnoreCase)
    {
        // niconico & VOCALOID
        ["niconico&VOCALOID"]   = "niconico & VOCALOID",
        ["niconico＆VOCALOID"]  = "niconico & VOCALOID",
        ["niconico ＆ VOCALOID"] = "niconico & VOCALOID",
        ["niconico/VOCALOID"]   = "niconico & VOCALOID",
        ["niconico／VOCALOID"]  = "niconico & VOCALOID",
        ["niconico与VOCALOID"]  = "niconico & VOCALOID",
        ["niconico和VOCALOID"]  = "niconico & VOCALOID",
        ["nico&VOCALOID"]       = "niconico & VOCALOID",
        ["nico＆VOCALOID"]      = "niconico & VOCALOID",
        ["nico & VOCALOID"]     = "niconico & VOCALOID",
        ["nico/VOCALOID"]       = "niconico & VOCALOID",
        ["nico与VOCALOID"]      = "niconico & VOCALOID",
        ["nico和VOCALOID"]      = "niconico & VOCALOID",
        ["niconico&ボカロ"]     = "niconico & VOCALOID",
        ["niconico＆ボカロ"]    = "niconico & VOCALOID",
        ["niconico&V家"]        = "niconico & VOCALOID",
        ["niconico＆V家"]       = "niconico & VOCALOID",
        ["术力口&V家"]          = "niconico & VOCALOID",
        ["V家&术力口"]          = "niconico & VOCALOID",
        ["术力口"]              = "niconico & VOCALOID",
        ["V家"]                 = "niconico & VOCALOID",
        ["VOCALOID"]            = "niconico & VOCALOID",
        ["niconico"]            = "niconico & VOCALOID",
        ["nico"]                = "niconico & VOCALOID",
        ["ボカロ"]              = "niconico & VOCALOID",

        // 东方Project
        ["東方Project"]         = "东方Project",
        ["东方"]                = "东方Project",
        ["東方"]                = "东方Project",
        ["touhou"]              = "东方Project",

        // 音击&中二节奏（组合写法优先走 longest-match，避免拆成「音击」+「中二」触发类别冲突）
        ["音击＆中二节奏"]      = "音击&中二节奏",
        ["音击 & 中二节奏"]     = "音击&中二节奏",
        ["音击 ＆ 中二节奏"]    = "音击&中二节奏",
        ["音击/中二节奏"]       = "音击&中二节奏",
        ["音击／中二节奏"]      = "音击&中二节奏",
        ["音击与中二节奏"]      = "音击&中二节奏",
        ["音击和中二节奏"]      = "音击&中二节奏",
        ["音击中二节奏"]        = "音击&中二节奏",
        ["音击&中二"]           = "音击&中二节奏",
        ["音击＆中二"]          = "音击&中二节奏",
        ["音击 & 中二"]         = "音击&中二节奏",
        ["音击 ＆ 中二"]        = "音击&中二节奏",
        ["音击/中二"]           = "音击&中二节奏",
        ["音击／中二"]          = "音击&中二节奏",
        ["音击 / 中二"]         = "音击&中二节奏",
        ["音击与中二"]          = "音击&中二节奏",
        ["音击和中二"]          = "音击&中二节奏",
        ["音击中二"]            = "音击&中二节奏",
        ["中二&音击"]           = "音击&中二节奏",
        ["中二＆音击"]          = "音击&中二节奏",
        ["中二/音击"]           = "音击&中二节奏",
        ["中二与音击"]          = "音击&中二节奏",
        ["中二和音击"]          = "音击&中二节奏",
        ["中二音击"]            = "音击&中二节奏",
        ["中二节奏"]            = "音击&中二节奏",
        ["オンゲキ＆CHUNITHM"]  = "音击&中二节奏",
        ["オンゲキ&CHUNITHM"]   = "音击&中二节奏",
        ["オンゲキ ＆ CHUNITHM"] = "音击&中二节奏",
        ["オンゲキ & CHUNITHM"] = "音击&中二节奏",
        ["オンゲキ＆チュウニズム"] = "音击&中二节奏",
        ["オンゲキ&チュウニズム"] = "音击&中二节奏",
        ["オンゲキ"]            = "音击&中二节奏",
        ["チュウニズム"]        = "音击&中二节奏",
        ["ongeki&chunithm"]     = "音击&中二节奏",
        ["ongeki＆chunithm"]    = "音击&中二节奏",
        ["ongeki & chunithm"]   = "音击&中二节奏",
        ["ongeki/chunithm"]     = "音击&中二节奏",
        ["ongeki"]              = "音击&中二节奏",
        ["chunithm"]            = "音击&中二节奏",
        ["击中"]                = "音击&中二节奏",
        ["音击"]                = "音击&中二节奏",
        ["中二"]                = "音击&中二节奏",

        // 流行&动漫
        ["流行＆动漫"]          = "流行&动漫",
        ["流行 & 动漫"]         = "流行&动漫",
        ["流行 ＆ 动漫"]        = "流行&动漫",
        ["流行/动漫"]           = "流行&动漫",
        ["流行／动漫"]          = "流行&动漫",
        ["流行 / 动漫"]         = "流行&动漫",
        ["流行与动漫"]          = "流行&动漫",
        ["流行和动漫"]          = "流行&动漫",
        ["流行动漫"]            = "流行&动漫",
        ["动漫&流行"]           = "流行&动漫",
        ["动漫＆流行"]          = "流行&动漫",
        ["动漫/流行"]           = "流行&动漫",
        ["动漫与流行"]          = "流行&动漫",
        ["动漫和流行"]          = "流行&动漫",
        ["动漫流行"]            = "流行&动漫",
        ["pops&anime"]          = "流行&动漫",
        ["pops＆anime"]         = "流行&动漫",
        ["pops & anime"]        = "流行&动漫",
        ["pops ＆ anime"]       = "流行&动漫",
        ["pops/anime"]          = "流行&动漫",
        ["POPS＆アニメ"]        = "流行&动漫",
        ["POPS&アニメ"]         = "流行&动漫",
        ["流行"]                = "流行&动漫",
        ["动漫"]                = "流行&动漫",

        // 其他游戏
        ["游戏&バラエティ"]     = "其他游戏",
        ["ゲーム＆バラエティ"]  = "其他游戏",
        ["ゲーム&バラエティ"]   = "其他游戏",
        ["游戏&杂项"]           = "其他游戏",
        ["游戏＆杂项"]          = "其他游戏",
        ["其他品种"]            = "其他游戏",
        ["其他"]                = "其他游戏",
        ["游戏"]                = "其他游戏",
        ["variety"]             = "其他游戏",

        // 宴会場
        ["宴会场"]              = "宴会場",
        ["宴谱"]                = "宴会場",
        ["utage"]               = "宴会場",

        // 舞萌
        ["舞萌DX"]              = "舞萌",
        ["舞萌 DX"]             = "舞萌",
        ["舞萌"]                = "舞萌",
        ["原创"]                = "舞萌",
        ["maimaiDX"]            = "舞萌",
        ["maimai DX"]           = "舞萌",
        ["maimai"]              = "舞萌",
    };

    private static readonly string[] DistinctGenreFullNames =
        GenreAliasMap.Values.Distinct(StringComparer.Ordinal).ToArray();

    private static readonly string[] AllGenreFieldTokens =
        GenreAliasMap.Keys.Concat(DistinctGenreFullNames).Append(RevivalGenreToken)
            .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();

    /// <summary>
    ///     谱师别名 → 一组 canonical 谱师 substring（与 song.Charters[i] 做 OR substring 匹配）。
    ///     纯假名 / 难打的日文谱师名，给中文意译、昵称、罗马音、繁简等别名。值是多个 substring：
    ///     合并同一谱师的本名、高难马甲、合作名义——substring 一侧用 OrdinalIgnoreCase，
    ///     故大小写不敏感，且合作名义（"X vs サファ太"）会一并命中。别名内容由群友提供。
    ///     注：「7.3」与定数 7.3 同形，裸「7.3」按谱师别名；定数 7.3 用「定数7.3」消歧。
    /// </summary>
    public static readonly Dictionary<string, string[]> CharterAliasMap = new()
    {
        ["哈皮"]       = ["はっぴー", "緑風 犬三郎", "原田ひろゆき", "シチミッピー", "鳩ホルぴー", "いぬっくまとボコっくま", "たかなっぴー", "Luxiいぬ", "“H”ack", "“H”ack underground", "PANDORA PARADOXXX", "Sukiyaki vs Happy", "舞舞10年ズ"],
        ["沙发太"]     = ["サファ太", "さふぁた", "Safari", "-ZONE- SaFaRi", "-ZONE-Phoenix", "Safata", "ボコ太", "鳩サファzhel", "サぴぴぴぴちネファ太太太太コ", "ﾚよ†ょ／∪ヽ”┠  (十,3､了ﾅﾆ", "PANDORA BOXXX", "Ruby", "project raputa", "Safazhel"],
        ["maistar"]    = ["mai-Star"],
        ["小鸟游"]     = ["小鳥遊", "Phoenix", "たかなっぴー", "Anomaly Labyrinth", "ネコトリサーカス団"],
        ["谱面-100号"] = ["譜面-100号"],
        ["谱面100号"]  = ["譜面-100号"],
        ["100号"]      = ["譜面-100号"],
        ["鸠"]         = ["鳩ホルダー", "The Dove", "鳩ホルぴー", "鳩サファzhel"],
        ["鸽子"]       = ["鳩ホルダー", "The Dove", "鳩ホルぴー", "鳩サファzhel"],
        ["企鹅"]       = ["ペンギン", "ものくロシェ"],
        ["泸溪河"]     = ["Luxizhel", "BELiZHEL", "Luxiいぬ", "鳩サファzhel", "LuxiHertz", "Safazhel"],
        ["二大爷"]     = ["ニャイン"],
        ["7.3"]        = ["シチミヘルツ", "7.3", "Safata.Hz", "Safata.GHz", "超七味星人", "七味星人", "小鳥遊チミ", "シチミッピー", "あまくちヘルツ", "しちみりこりす", "SHICHIMI☆CAT", "Hz-R.Arrow", "LuxiHertz"],
        ["隅田川"]     = ["隅田川星人", "The ALiEN", "超七味星人", "七味星人", "隅田川華火大会", "はっぴー星人"],
        ["川哥"]       = ["隅田川星人", "The ALiEN", "超七味星人", "七味星人", "隅田川華火大会", "はっぴー星人"],
        ["华火职人"]   = ["華火職人", "7.3連発華火", "ﾚよ†ょ／∪ヽ”┠  (十,3､了ﾅﾆ", "“Carpe diem” ＊ HAN∀BI", "隅田川華火大会"],
        ["桃子猫"]     = ["ぴちネコ", "ロシアンブラック", "BLaCK rOSE dIsEASe pATiENT", "サぴぴぴぴちネファ太太太太コ", "チェシャ猫とハートのジャック", "SHICHIMI☆CAT", "ネコトリサーカス団", "R-blacX of JacQ", "SAFARi☆CAT"],
        ["阿玛莉莉丝"] = ["アマリリス"],
        ["柠檬"]       = ["じゃこレモン", "僕の檸檬本当上手"],
        ["DP皆传"]     = ["チャン@DP皆伝", "Garakuta Scramble!", "舞舞10年ズ"],
        ["科技厨房"]   = ["Techno Kitchen"],
        ["Revo"]       = ["Revo@LC"],
        ["蟹棒君"]     = ["カマボコ", "ボコ太", "いぬっくまとボコっくま"],
        ["蟹棒男"]     = ["カマボコ", "ボコ太", "いぬっくまとボコっくま"],
        ["寿喜烧"]     = ["すきやき", "Sukiyaki vs Happy"],
        ["叠返"]       = ["畳返し"],
        ["红箭"]       = ["Redarrow", "red phoenix", "Hz-R.Arrow"],
        ["甜口姜"]     = ["あまくちジンジャー", "あまくちヘルツ", "EL DiABLO"],
        ["habakiri"]   = ["アミノハバキリ"],
        ["hbkr"]       = ["アミノハバキリ"],
        ["melonpop"]   = ["メロンポップ", "ずんだポップ"],
    };

    /// <summary>
    ///     谱师别名的反向排除：某署名虽含别名的 Name substring，却不属于该谱师，命中即排除。
    ///     如「サファ太 respects for 小鳥遊さん」含「小鳥遊」却是 サファ太 的致敬独谱，不计入「小鸟游」。
    /// </summary>
    public static readonly Dictionary<string, string[]> CharterAliasExclude = new()
    {
        ["小鸟游"] = ["サファ太 respects for 小鳥遊さん"],
    };

    /// <summary>
    ///     谱师身份名（本名/独立马甲）→ 该谱师全部名义 + 反向排除，仅匹配层使用（解析层不感知）。
    ///     合作名义（七味星人、鳩サファzhel 等）不收——精确打合作名义仍只查该署名。
    /// </summary>
    public static readonly Dictionary<string, (string[] Names, string[] Exclude)> CharterIdentityMap = BuildCharterIdentityMap();

    private static Dictionary<string, (string[] Names, string[] Exclude)> BuildCharterIdentityMap()
    {
        // (别名 key, 身份名列表)。无中文别名的谱师（翠楼屋），名义组即身份列表。
        (string AliasKey, string[] Identities)[] groups =
        [
            ("哈皮",     ["はっぴー", "緑風 犬三郎", "原田ひろゆき", "“H”ack", "“H”ack underground", "PANDORA PARADOXXX"]),
            ("沙发太",   ["サファ太", "さふぁた", "Safari", "-ZONE- SaFaRi", "Safata", "PANDORA BOXXX", "Ruby", "project raputa"]),
            ("小鸟游",   ["小鳥遊", "小鳥遊さん", "Phoenix", "Anomaly Labyrinth"]),
            ("鸠",       ["鳩ホルダー", "The Dove"]),
            ("企鹅",     ["ペンギン", "ロシェ@ペンギン", "ロシェ＠ペンギン"]),
            ("泸溪河",   ["Luxizhel", "BELiZHEL"]),
            ("7.3",      ["シチミヘルツ", "7.3Hz", "7.3GHz"]),
            ("隅田川",   ["隅田川星人", "The ALiEN"]),
            ("华火职人", ["華火職人", "“Carpe diem” ＊ HAN∀BI"]),
            ("桃子猫",   ["ぴちネコ", "ロシアンブラック", "BLaCK rOSE dIsEASe pATiENT"]),
            ("柠檬",     ["じゃこレモン", "僕の檸檬本当上手"]),
            ("DP皆传",   ["チャン@DP皆伝", "Garakuta Scramble!"]),
            ("蟹棒君",   ["カマボコ", "カマボコ君"]),
            ("寿喜烧",   ["すきやき", "すきやき奉行"]),
            ("红箭",     ["Redarrow"]),
            ("甜口姜",   ["あまくちジンジャー", "EL DiABLO"]),
            ("melonpop", ["メロンポップ", "ずんだポップ"]),
            ("翠楼屋",   ["翠楼屋", "翡翠マナ"]),
        ];

        var map = new Dictionary<string, (string[], string[])>(StringComparer.OrdinalIgnoreCase);
        foreach (var (aliasKey, identities) in groups)
        {
            var names   = CharterAliasMap.GetValueOrDefault(aliasKey) ?? identities;
            var exclude = CharterAliasExclude.GetValueOrDefault(aliasKey, []);
            foreach (var identity in identities) map.Add(identity, (names, exclude));
        }
        return map;
    }

    /// <summary>
    ///     精确 Charter 的匹配谓词：输入恰为某身份名（忽略大小写）时按该人全部名义并集（含反向排除）匹配，
    ///     使真名查询与别名查询结果一致；否则按单一匹配（<paramref name="bounded"/> 为 true 时执行 ASCII 字母数字边界保护）。
    /// </summary>
    public static bool MatchCharter(string signedCharter, string input, bool bounded = false) =>
        CharterIdentityMap.TryGetValue(input, out var person)
            ? MatchCharter(signedCharter, person.Names, person.Exclude)
            : bounded
                ? IsBoundedNameMatch(signedCharter, input)
                : signedCharter.Contains(input, StringComparison.OrdinalIgnoreCase);

    /// <summary>名义组 OR 命中且不落 Exclude。CharterAlias selector 与身份查询共用。</summary>
    public static bool MatchCharter(string signedCharter, IReadOnlyList<string> names, IReadOnlyList<string> exclude) =>
        names.Any(n => signedCharter.Contains(n, StringComparison.OrdinalIgnoreCase))
        && !exclude.Any(x => signedCharter.Contains(x, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    ///     曲师别名表（简繁/罗马音/常用译名 → 曲库中实际曲师名集合）。
    ///     例如「黑魔」→「黒魔」、「Sakuzyo」→「削除」、「Camellia」↔「かめりあ」。
    /// </summary>
    public static readonly Dictionary<string, string[]> ArtistAliasMap = new(StringComparer.OrdinalIgnoreCase)
    {
        ["黑魔"]     = ["黒魔"],
        ["Sakuzyo"]  = ["削除", "Sakuzyo"],
        ["Camellia"] = ["かめりあ", "Camellia"],
        ["かめりあ"] = ["かめりあ", "Camellia"],
        ["山茶花"]   = ["かめりあ", "Camellia"],
        ["森罗万象"] = ["森羅万象"],
        ["晓Records"] = ["暁Records"],
        ["tpz"]      = ["t+pazolite"],
    };

    /// <summary>曲师文本轻量规范化：简体「黑」→ 日文新字体「黒」，全角「＠」→「@」。</summary>
    public static string NormalizeArtistText(string? text)
    {
        if (string.IsNullOrEmpty(text)) return string.Empty;
        return text.Replace('黑', '黒').Replace('＠', '@');
    }

    /// <summary>
    ///     ASCII 字母/数字边界安全匹配：仅当 needle 首尾为 ASCII 字母/数字时，要求对应外侧不能紧贴 ASCII 字母/数字。
    ///     保留全部合作名义（A vs B、feat.、×、(xi+nora2r)、cosMo@暴走P、DECO*27 × ...），
    ///     消除短 ASCII 曲师/谱师名的子串误命中（xi 不再误匹配 Dixie Flatline / Luxizhel / XinG / MAXION）。
    /// </summary>
    public static bool IsBoundedNameMatch(string haystack, string needle)
    {
        if (string.IsNullOrEmpty(haystack) || string.IsNullOrEmpty(needle)) return false;

        var checkLeft = IsAsciiAlnum(needle[0]);
        var checkRight = IsAsciiAlnum(needle[^1]);
        var at = haystack.IndexOf(needle, StringComparison.OrdinalIgnoreCase);
        while (at >= 0)
        {
            var leftOk = !checkLeft || at == 0 || !IsAsciiAlnum(haystack[at - 1]);
            var rightOk = !checkRight || at + needle.Length == haystack.Length || !IsAsciiAlnum(haystack[at + needle.Length]);
            if (leftOk && rightOk) return true;
            at = haystack.IndexOf(needle, at + 1, StringComparison.OrdinalIgnoreCase);
        }
        return false;
    }

    /// <summary>
    ///     曲师匹配谓词：支持 <see cref="ArtistAliasMap"/> 展开与 <see cref="NormalizeArtistText"/>（黑→黒、＠→@）。
    ///     <paramref name="bounded"/> 默认为 true（ASCII 字母数字边界安全匹配，适用于 maivs 等范围筛选）；
    ///     传统完成表模式可传 false 维持原 substring 语义。
    /// </summary>
    public static bool MatchArtist(string? songArtist, string input, bool bounded = true)
    {
        if (string.IsNullOrWhiteSpace(songArtist) || string.IsNullOrWhiteSpace(input)) return false;

        var trimmedInput = input.Trim();
        var normalizedArtist = NormalizeArtistText(songArtist);
        var normalizedInput = NormalizeArtistText(trimmedInput);

        if (ArtistAliasMap.TryGetValue(trimmedInput, out var targets)
            || (!string.Equals(normalizedInput, trimmedInput, StringComparison.Ordinal)
                && ArtistAliasMap.TryGetValue(normalizedInput, out targets)))
        {
            return targets.Any(target => MatchSingle(normalizedArtist, NormalizeArtistText(target), bounded));
        }

        return MatchSingle(normalizedArtist, normalizedInput, bounded);

        static bool MatchSingle(string haystack, string needle, bool useBoundary) =>
            useBoundary
                ? IsBoundedNameMatch(haystack, needle)
                : haystack.Contains(needle, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    ///     供 maivs 裸查询判别：输入是否精确匹配某已知曲师（忽略大小写及黑→黒/＠→@归一）或 <see cref="ArtistAliasMap"/> 别名。
    ///     不匹配部分前缀（如 "cosMo" 留给通用范围解析），保护歌名优先逻辑。
    /// </summary>
    public static bool TryMatchExactArtistOrAlias(
        string query,
        IEnumerable<string> knownArtists,
        out string canonicalArtist)
    {
        canonicalArtist = string.Empty;
        if (string.IsNullOrWhiteSpace(query)) return false;

        var trimmed = query.Trim();
        var normalized = NormalizeArtistText(trimmed);
        var artistList = knownArtists as IReadOnlyCollection<string> ?? knownArtists.ToArray();
        if (artistList.Count == 0) return false;

        if (ArtistAliasMap.TryGetValue(trimmed, out var targets)
            || (!string.Equals(normalized, trimmed, StringComparison.Ordinal)
                && ArtistAliasMap.TryGetValue(normalized, out targets)))
        {
            if (targets.Any(target => artistList.Any(a => MatchArtist(a, target, bounded: true))))
            {
                canonicalArtist = targets[0];
                return true;
            }
        }

        foreach (var artist in artistList)
        {
            if (string.IsNullOrWhiteSpace(artist)) continue;
            if (artist.Equals(trimmed, StringComparison.OrdinalIgnoreCase)
                || NormalizeArtistText(artist).Equals(normalized, StringComparison.OrdinalIgnoreCase))
            {
                canonicalArtist = artist;
                return true;
            }
        }

        return false;
    }

    /// <summary>
    ///     供 maivs 裸查询判别：输入整串是否精确命中一个游戏内区域（ちほー / 系列 / 七大区域 / 万花筒）。
    /// </summary>
    public static bool TryMatchAreaOnly(
        string query,
        [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out Selector.Area? area,
        ChihoData? chihoData = null)
    {
        area = null;
        var data = chihoData ?? ChihoData.Default;
        if (!data.TryMatchExact(query, out var entry)) return false;

        area = new Selector.Area(entry.Id, entry.DisplayName, entry.SongIds);
        return true;
    }

    /// <summary>
    ///     阈值表。第一项是用户输入的字符串（中文别名 + ASCII rank/fc/fs 缩写），第二项是阈值定义。
    ///     字符串后缀匹配走 longest match，所以排序时 longer-first。
    /// </summary>
    private static readonly (string Token, Threshold Threshold)[] ThresholdEntries =
    [
        // 中文别名（用户最常用）
        ("大将",   new(Dimension.Achievement, 13, "SSS+")),
        ("将",     new(Dimension.Achievement, 12, "SSS")),
        ("理论值", new(Dimension.Fc,           4, "AP+")),
        ("舞舞",   new(Dimension.Fs,           4, "FDX")),
        ("极",     new(Dimension.Fc,           1, "FC")),
        ("神",     new(Dimension.Fc,           3, "AP")),

        // Achievement rank 全集
        ("SSS+", new(Dimension.Achievement, 13, "SSS+")),
        ("SSS",  new(Dimension.Achievement, 12, "SSS")),
        ("SS+",  new(Dimension.Achievement, 11, "SS+")),
        ("SS",   new(Dimension.Achievement, 10, "SS")),
        ("S+",   new(Dimension.Achievement,  9, "S+")),
        ("S",    new(Dimension.Achievement,  8, "S")),
        ("AAA",  new(Dimension.Achievement,  7, "AAA")),
        ("AA",   new(Dimension.Achievement,  6, "AA")),
        ("A",    new(Dimension.Achievement,  5, "A")),
        ("BBB",  new(Dimension.Achievement,  4, "BBB")),
        ("BB",   new(Dimension.Achievement,  3, "BB")),
        ("B",    new(Dimension.Achievement,  2, "B")),
        ("C",    new(Dimension.Achievement,  1, "C")),
        ("D",    new(Dimension.Achievement,  0, "D")),

        // Fc 段
        ("FC+", new(Dimension.Fc, 2, "FC+")),
        ("FC",  new(Dimension.Fc, 1, "FC")),
        ("AP+", new(Dimension.Fc, 4, "AP+")),
        ("AP",  new(Dimension.Fc, 3, "AP")),

        // Fs 段
        ("FDX+", new(Dimension.Fs, 5, "FDX+")),
        ("FDX",  new(Dimension.Fs, 4, "FDX")),
        ("FS+",  new(Dimension.Fs, 3, "FS+")),
        ("FS",   new(Dimension.Fs, 2, "FS")),

        // DxScore 星档 1-5★（85/90/93/95/97% × max DX）— 中文 + ASCII 数字两套写法
        ("一星", new(Dimension.DxScore, 1, "1★")),
        ("二星", new(Dimension.DxScore, 2, "2★")),
        ("三星", new(Dimension.DxScore, 3, "3★")),
        ("四星", new(Dimension.DxScore, 4, "4★")),
        ("五星", new(Dimension.DxScore, 5, "5★")),
        ("1星",  new(Dimension.DxScore, 1, "1★")),
        ("2星",  new(Dimension.DxScore, 2, "2★")),
        ("3星",  new(Dimension.DxScore, 3, "3★")),
        ("4星",  new(Dimension.DxScore, 4, "4★")),
        ("5星",  new(Dimension.DxScore, 5, "5★")),
        ("1*",   new(Dimension.DxScore, 1, "1★")),
        ("2*",   new(Dimension.DxScore, 2, "2★")),
        ("3*",   new(Dimension.DxScore, 3, "3★")),
        ("4*",   new(Dimension.DxScore, 4, "4★")),
        ("5*",   new(Dimension.DxScore, 5, "5★")),
    ];

    private static readonly (string Token, Threshold Threshold)[] BestThresholdEntries =
    [
        .. ThresholdEntries.Where(t => t.Token is not ("将" or "大将" or "极" or "神" or "舞舞")),
        ("六星", new(Dimension.DxScore, 6, "6★")),
        ("6星",  new(Dimension.DxScore, 6, "6★")),
        ("6*",   new(Dimension.DxScore, 6, "6★")),
    ];

    private static readonly Threshold AnyScoreThreshold = new(Dimension.Achievement, 0, "D");

    /// <summary>
    ///     难度别名表。**故意不收单字**（绿/黄/红/紫/白），因为这些字跟代字（紫=MURASAKi、白=MiLK）
    ///     或者用户预期的别名会冲突。要写中文必须双字"绿谱/黄谱/红谱/紫谱/白谱"
    ///     单字色名仅在句首/句尾剥离或「红-白谱」这类闭区间中接受。
    ///     Re:MASTER 是合法的 difficulty（用户显式指定时才走），但不是所有歌都有该难度。
    /// </summary>
    public static readonly Dictionary<string, int> DifficultyAliasMap = new(StringComparer.OrdinalIgnoreCase)
    {
        ["BASIC"]     = 0, ["BSC"] = 0, ["绿谱"] = 0,
        ["ADVANCED"]  = 1, ["ADV"] = 1, ["黄谱"] = 1,
        ["EXPERT"]    = 2, ["EXP"] = 2, ["红谱"] = 2,
        ["MASTER"]    = 3, ["MST"] = 3, ["MAS"] = 3, ["紫谱"] = 3,
        ["Re:MASTER"] = 4, ["ReMASTER"] = 4, ["ReMAS"] = 4, ["白谱"] = 4,
    };

    private static readonly (string Token, int LevelIdx)[] DifficultyEntriesLongestFirst =
        DifficultyAliasMap.Select(kv => (kv.Key, kv.Value))
            .OrderByDescending(t => t.Key.Length).ToArray();

    /// <summary>单字色名不进 <see cref="DifficultyAliasMap"/>，避免与版本代字冲突。</summary>
    private static readonly (char Color, int LevelIdx)[] SingleColorEntries =
        [('绿', 0), ('黄', 1), ('红', 2), ('紫', 3), ('白', 4)];

    /// <summary>
    ///     从查询串句首或句尾剥离难度别名（「白谱 歌名」「歌名 白谱」「紫歌名」「歌名紫」，
    ///     空格均可省略）。纯语法层，不判断剩余部分像不像歌名——调用方须整串优先：先按完整
    ///     输入搜歌，无结果时才用剥离结果重搜（「白金ディスコ」这类以色字开头的歌名靠整串
    ///     匹配保护）。含 ASCII 字母的 token 保留词边界规则（紧邻字符不能是 ASCII 字母，
    ///     防止吞掉 MASTERPIECE 这类歌名）；剥离后剩余部分为空时不算匹配。
    /// </summary>
    public static bool TryStripDifficultyAffix(ReadOnlyMemory<char> input, out int levelIdx, out ReadOnlyMemory<char> rest)
    {
        levelIdx = -1;
        rest     = input;

        // 整串恰为难度词（「紫谱」单独出现）不算查询，防单字路径把「谱」当歌名
        if (DifficultyAliasMap.ContainsKey(input.ToString())) return false;

        foreach (var (token, idx) in DifficultyEntriesLongestFirst)
        {
            if (input.Length <= token.Length) continue;

            var needBoundary = token.Any(IsAsciiLetter);

            if (input.Span.StartsWith(token, StringComparison.OrdinalIgnoreCase)
                && !(needBoundary && IsAsciiLetter(input.Span[token.Length])))
            {
                var remaining = input[token.Length..].Trim();
                if (!remaining.IsEmpty)
                {
                    levelIdx = idx;
                    rest     = remaining;
                    return true;
                }
            }

            if (input.Span.EndsWith(token, StringComparison.OrdinalIgnoreCase)
                && !(needBoundary && IsAsciiLetter(input.Span[input.Length - token.Length - 1])))
            {
                var remaining = input[..^token.Length].Trim();
                if (!remaining.IsEmpty)
                {
                    levelIdx = idx;
                    rest     = remaining;
                    return true;
                }
            }
        }

        foreach (var (color, idx) in SingleColorEntries)
        {
            if (input.Length < 2) break;

            if (input.Span[0] == color)
            {
                var remaining = input[1..].Trim();
                if (!remaining.IsEmpty)
                {
                    levelIdx = idx;
                    rest     = remaining;
                    return true;
                }
            }

            if (input.Span[^1] == color)
            {
                var remaining = input[..^1].Trim();
                if (!remaining.IsEmpty)
                {
                    levelIdx = idx;
                    rest     = remaining;
                    return true;
                }
            }
        }

        return false;
    }

    /// <summary>
    ///     对话上下文（消息内无歌名混杂，如容错率的难度询问）的宽松难度前缀：
    ///     词表同 <see cref="TryStripDifficultyAffix"/> 但仅句首匹配，额外接受难度全名
    ///     首字母（B/A/E/M/R），且剩余部分可为空。
    /// </summary>
    public static bool TryStripDifficultyPrefixLoose(ReadOnlyMemory<char> input, out int levelIdx, out ReadOnlyMemory<char> rest)
    {
        foreach (var (token, idx) in DifficultyEntriesLongestFirst)
        {
            if (!input.Span.StartsWith(token, StringComparison.OrdinalIgnoreCase)) continue;
            if (token.Any(IsAsciiLetter) && input.Length > token.Length && IsAsciiLetter(input.Span[token.Length])) continue;

            levelIdx = idx;
            rest     = input[token.Length..].Trim();
            return true;
        }

        if (!input.IsEmpty)
        {
            var head = input.Span[0];
            var ci   = Array.FindIndex(SingleColorEntries, e => e.Color == head);

            levelIdx = ci >= 0 ? SingleColorEntries[ci].LevelIdx : "BAEMR".IndexOf(char.ToUpperInvariant(head));
            if (levelIdx >= 0)
            {
                rest = input[1..].Trim();
                return true;
            }
        }

        levelIdx = -1;
        rest     = input;
        return false;
    }

    /// <summary>
    ///     解析完整命令字符串（剥过 plugin 前缀后的部分）。
    ///     成功返回 (true, query, null)，失败返回 (false, null, error)。
    /// </summary>
    public static bool TryParse(
        string raw,
        IReadOnlyCollection<string> knownCharters,
        IReadOnlyCollection<string> knownArtists,
        [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out Query? query,
        out ParseError? error,
        ChihoData? chihoData = null)
        => TryParseCore(raw, knownCharters, knownArtists, ParseMode.Plate, allowNamesInScope: false, chihoData, out query, out error);

    /// <summary>解析批量范围（旧 3 参重载：不接受成绩阈值或谱师/作曲家，保留 7.3=定数 兼容行为）。</summary>
    public static bool TryParseScope(
        string raw,
        [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out Query? query,
        out ParseError? error)
        => TryParseCore(raw, [], [], ParseMode.Scope, allowNamesInScope: false, chihoData: null, out query, out error);

    /// <summary>
    ///     解析批量范围（支持多版本、区域、边界安全的谱师/作曲家及别名、定数区间，不接受成绩阈值）。
    /// </summary>
    public static bool TryParseScope(
        string raw,
        IEnumerable<string> knownCharters,
        IEnumerable<string> knownArtists,
        [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out Query? query,
        out ParseError? error,
        ChihoData? chihoData = null)
        => TryParseCore(
            raw,
            knownCharters as IReadOnlyCollection<string> ?? knownCharters.ToArray(),
            knownArtists as IReadOnlyCollection<string> ?? knownArtists.ToArray(),
            ParseMode.Scope,
            allowNamesInScope: true,
            chihoData,
            out query,
            out error);

    /// <summary>解析「条件 + 50」或「条件 + b50」；未写成绩条件时不限成绩，未写谱面难度时查全难度。</summary>
    public static bool TryParseBest(
        string raw,
        IReadOnlyCollection<string> knownCharters,
        IReadOnlyCollection<string> knownArtists,
        [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out Query? query,
        ChihoData? chihoData = null)
        => TryParseCore(raw, knownCharters, knownArtists, ParseMode.Best, allowNamesInScope: false, chihoData, out query, out _);

    /// <summary>解析课题等功能的谱面筛选：规则同条件 b50，但没有「50」后缀，也不接受成绩阈值。</summary>
    public static bool TryParseFilter(
        string raw,
        IReadOnlyCollection<string> knownCharters,
        IReadOnlyCollection<string> knownArtists,
        [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out Query? query,
        ChihoData? chihoData = null)
        => TryParseCore(raw, knownCharters, knownArtists, ParseMode.Filter, allowNamesInScope: false, chihoData, out query, out _);

    private enum ParseMode { Plate, Scope, Best, Filter }

    /// <summary>
    ///     含定数条件时按歌曲 ID 升序，否则按定数降序。
    ///     默认排除宴谱（song.Id &gt;= 100000，由 <see cref="SelectCharts"/> 统一执行），除非查询中显式包含 <c>Genre("宴会場")</c>。
    /// </summary>
    public static IReadOnlyList<(double Constant, int LevelIdx, MaiMaiSong Song)> SelectScopeCharts(
        Query query,
        IEnumerable<MaiMaiSong> songs)
    {
        var hasConstant = query.Selectors.Any(s => s is Selector.Constant or Selector.ConstantRange);
        var selected = SelectCharts(query, songs);

        return (hasConstant
                ? selected.OrderBy(x => x.Song.Id).ThenBy(x => x.LevelIdx)
                : selected.OrderByDescending(x => x.Constant).ThenBy(x => x.Song.Id).ThenBy(x => x.LevelIdx))
            .ToArray();
    }

    public static IReadOnlyList<(double Constant, int LevelIdx, MaiMaiSong Song)> SelectCharts(
        Query query,
        IEnumerable<MaiMaiSong> songs)
    {
        var includeRevival = query.Selectors.Any(s => s is Selector.Revival);
        var includeUtage = query.Selectors.Any(s => s is Selector.Genre { FullName: "宴会場" });
        var eligibleSongs = includeUtage ? songs : songs.Where(song => song.Id < 100000);
        return eligibleSongs
            .SelectMany(song => song.Constants.Select((constant, levelIdx) => (Constant: constant, LevelIdx: levelIdx, Song: song)))
            .Where(x => query.LevelIdxes.Contains(x.LevelIdx))
            .Where(x => query.Selectors.All(selector => MatchesSelector(selector, x.Constant, x.LevelIdx, x.Song, includeRevival)))
            .Where(x => !IsPlateExcludedSong(query, x.Song))
            .ToArray();
    }

    public static bool MatchesSelector(
        Selector selector,
        double constant,
        int levelIdx,
        MaiMaiSong song,
        bool includeRevival = false) => selector switch
    {
        Selector.Plate plate => MatchPlate(plate, song, levelIdx, includeRevival),
        Selector.Area area => area.SongIds.Contains(song.Id),
        Selector.Revival => IsRevivalSong(song.Id),
        Selector.Genre genre => string.Equals(song.Info.Genre, genre.FullName, StringComparison.Ordinal),
        Selector.Level level => levelIdx < song.Levels.Count &&
                                string.Equals(song.Levels[levelIdx], level.Label, StringComparison.Ordinal),
        Selector.Constant value => Math.Abs(constant - value.Value) < 0.05,
        Selector.ConstantRange range => constant >= range.Minimum - 0.05 && constant <= range.Maximum + 0.05,
        Selector.Charter charter => levelIdx < song.Charters.Count && MatchCharter(song.Charters[levelIdx], charter.Name, charter.Bounded),
        Selector.CharterAlias alias => levelIdx < song.Charters.Count && MatchCharter(song.Charters[levelIdx], alias.Names, alias.Exclude),
        Selector.Artist artist => MatchArtist(song.Info.Artist, artist.Name, artist.Bounded),
        Selector.CharterOrArtist both =>
            (levelIdx < song.Charters.Count && MatchCharter(song.Charters[levelIdx], both.Name, both.Bounded)) ||
            MatchArtist(song.Info.Artist, both.Name, both.Bounded),
        _ => false
    };

    private static bool TryParseCore(
        string raw,
        IReadOnlyCollection<string> knownCharters,
        IReadOnlyCollection<string> knownArtists,
        ParseMode mode,
        bool allowNamesInScope,
        ChihoData? chihoData,
        out Query? query,
        out ParseError? error)
    {
        query = null;
        error = null;

        var scopeOnly = mode == ParseMode.Scope;
        var enableNames = !scopeOnly || allowNamesInScope;
        var boundedNames = scopeOnly && allowNamesInScope;
        var bestLike = mode is ParseMode.Best or ParseMode.Filter;
        var activeChiho = chihoData ?? ChihoData.Default;
        var trimmed = raw.Trim();

        if ((mode == ParseMode.Plate && !trimmed.EndsWith(CommandSuffix, StringComparison.Ordinal))
            || (mode == ParseMode.Best && !trimmed.EndsWith(BestCommandSuffix, StringComparison.Ordinal)))
        {
            error = new(ErrorKind.NotPlateCommand);
            return false;
        }

        // 「b50」优先整体剥离，单独的「b50」不会被当作 B 评级
        var inner = mode switch
        {
            ParseMode.Plate => trimmed[..^CommandSuffix.Length].Trim(),
            ParseMode.Best => System.Text.RegularExpressions.Regex.Replace(trimmed, @"(?:b\s*)?50$", "",
                System.Text.RegularExpressions.RegexOptions.IgnoreCase).Trim(),
            _ => trimmed
        };

        var thresholdEntries = mode switch
        {
            ParseMode.Plate => ThresholdEntries,
            ParseMode.Best => BestThresholdEntries,
            _ => []
        };

        if (inner.Length == 0)
        {
            error = new(ErrorKind.EmptyQuery);
            return false;
        }

        var selectors = new List<Selector>();
        var removed = new bool[inner.Length];

        // 0a. 游戏内区域（ちほー / 系列 / 七大区域 / 万花筒）：必须在 ExtractNames 之前原子剥离，
        //     避免「DECO*27区域」「天界区域5」「七彩区域」「音击区域9」被拆成曲师/等级/版本/类别。
        var afterArea = inner;
        if (activeChiho.TokenCount > 0)
        {
            while (activeChiho.TryFindLongestMatch(afterArea, removed, out var aStart, out var aLen, out var areaEntry))
            {
                if (selectors.OfType<Selector.Area>().Any())
                {
                    error = new(ErrorKind.ConflictingSelector, "区域");
                    return false;
                }

                selectors.Add(new Selector.Area(areaEntry.Id, areaEntry.DisplayName, areaEntry.SongIds));
                afterArea = MaskToken(afterArea, aStart, aLen);
            }
        }

        // 0b. 已知谱师 / 曲师 / 别名抽取
        var parsePart = enableNames && !string.IsNullOrWhiteSpace(afterArea)
            ? ExtractNames(afterArea)
            : afterArea;

        // 1. 阈值 token —— 字段位置可任意（"真代EXPERT将"=阈值在末尾、"将真EXPERT"=阈值在开头都接受）。
        //    longest-first 顺序遍历表，找 rightmost 满足"边界合法"的出现位置，strip 掉得到剩余字符串。
        //    边界规则：纯 ASCII 字母 token（如 "A"、"AAA"、"FC+"）必须 word boundary（前后不是 ASCII 字母），
        //    否则会把 "HIMEHINA" 里的 "A" 当 threshold；CJK token（将/神/...）不受边界限制。
        //    缺省时回落到 DefaultThreshold（"将"=SSS）。
        Threshold? threshold = null;
        int thresholdAt = -1, thresholdLen = 0;
        foreach (var (token, t) in thresholdEntries.OrderByDescending(t => t.Token.Length))
        {
            var pos = FindBoundedRightmost(parsePart, token);
            if (pos >= 0)
            {
                threshold    = t;
                thresholdAt  = pos;
                thresholdLen = token.Length;
                break;
            }
        }

        // 默认阈值延后到 selector 解析后再定（完整牌名如「霸者」可能自带阈值档）。
        var afterThreshold = thresholdAt >= 0
            ? MaskToken(parsePart, thresholdAt, thresholdLen)
            : parsePart;

        // 2. 难度集合：在原字符串上从左到右扫描一次，避免删除旧 token 后拼出新 token。
        //    列表内是 OR；区间为低到高的闭区间。任意显式集合都覆盖默认难度。
        if (!TryExtractDifficulties(afterThreshold, out var explicitLevelIdxes, out var selectorPart, out var difficultyError))
        {
            error = difficultyError;
            return false;
        }

        var difficultyExplicit = explicitLevelIdxes.Count > 0;
        IReadOnlyList<int> levelIdxes = difficultyExplicit ? explicitLevelIdxes : DefaultLevelIdxes;

        if (!bestLike && string.IsNullOrWhiteSpace(selectorPart) && selectors.Count == 0)
        {
            error = new(ErrorKind.UnknownSelector, inner);
            return false;
        }

        // 3a. 先抽取非版本硬 token（Genre / Revival / CharterAlias / ConstantRange / Constant / Level），
        //     保证「真超宴谱」「真超檄宴会场」「真超舞萌」不会在版本阶段把「宴」「舞」从类别名里偷走。
        var workingPart = selectorPart;

        while (true)
        {
            int matchStart = -1, matchLen = 0;
            Selector? matched = null;

            if (TryFindRightmostGenreInString(workingPart, out var gStart, out var gLen, out var gSel))
            {
                if (gLen > matchLen || (gLen == matchLen && gStart > matchStart))
                { matchStart = gStart; matchLen = gLen; matched = gSel; }
            }

            if (enableNames && TryFindRightmostCharterAliasInString(workingPart, skipConstantShapedAliases: scopeOnly, out var caStart, out var caLen, out var caSel)
                && !TokenEmbeddedInCharterName(workingPart, caStart, caLen, knownCharters))
            {
                if (caLen > matchLen || (caLen == matchLen && caStart > matchStart))
                { matchStart = caStart; matchLen = caLen; matched = caSel; }
            }

            if (TryFindRightmostConstantInString(workingPart, out var cStart, out var cLen, out var cSel)
                && !TokenEmbeddedInCharterName(workingPart, cStart, cLen, knownCharters))
            {
                if (cLen > matchLen || (cLen == matchLen && cStart > matchStart))
                { matchStart = cStart; matchLen = cLen; matched = cSel; }
            }

            if (scopeOnly && TryFindRightmostConstantRangeInString(workingPart,
                    out var crStart, out var crLen, out var crSel))
            {
                if (crLen > matchLen || (crLen == matchLen && crStart > matchStart))
                { matchStart = crStart; matchLen = crLen; matched = crSel; }
            }

            if (TryFindRightmostLevelInString(workingPart, out var lStart, out var lLen, out var lSel))
            {
                if (lLen > matchLen || (lLen == matchLen && lStart > matchStart))
                { matchStart = lStart; matchLen = lLen; matched = lSel; }
            }

            if (TryFindRevivalInString(workingPart, out var rStart, out var rLen, out var rSel))
            {
                if (rLen > matchLen || (rLen == matchLen && rStart > matchStart))
                { matchStart = rStart; matchLen = rLen; matched = rSel; }
            }

            if (matchStart < 0) break;

            // 反查保护：类别/谱师别名若只是某真谱师/曲师名的一部分，否决匹配让整段落到下面。
            // 注意比较 Trim 后的长度：MaskToken 用空格填充已剥离的区间，不应把空格算作更长姓名。
            var trimmedWorking = workingPart.Trim();
            if (matched is Selector.Genre or Selector.CharterAlias
                && trimmedWorking.Length > matchLen
                && (TryResolveCharterPrecise(trimmedWorking, knownCharters, boundedNames, out _)
                    || TryResolveArtist(trimmedWorking, knownArtists, boundedNames, out _)))
            {
                break;
            }

            if (matched is Selector.Genre genre)
            {
                var existingIdx = selectors.FindIndex(s => s is Selector.Genre);
                if (existingIdx >= 0)
                {
                    var existingGenre = (Selector.Genre)selectors[existingIdx];
                    if (!string.Equals(existingGenre.FullName, genre.FullName, StringComparison.Ordinal))
                    {
                        error = new(ErrorKind.ConflictingSelector, "类别");
                        return false;
                    }

                    // 同一类别的拆开/同义写法（如「音击 中二」「流行 动漫」「niconico vocaloid」）
                    // 归并为同一个 canonical 类别，避免误报「类别只能指定一次」；不同类别仍报错。
                    if (!string.Equals(existingGenre.Alias, genre.Alias, StringComparison.OrdinalIgnoreCase))
                    {
                        selectors[existingIdx] = new Selector.Genre(existingGenre.FullName, existingGenre.FullName);
                    }

                    workingPart = MaskToken(workingPart, matchStart, matchLen);
                    continue;
                }
            }
            if ((!scopeOnly && matched is Selector.Level or Selector.Constant
                 && selectors.Any(s => s is Selector.Level or Selector.Constant))
                || (scopeOnly && matched is Selector.Level && selectors.OfType<Selector.Level>().Any())
                || (scopeOnly && matched is Selector.Constant or Selector.ConstantRange
                    && selectors.Any(s => s is Selector.Constant or Selector.ConstantRange)))
            {
                error = new(ErrorKind.ConflictingSelector, "难度或定数");
                return false;
            }

            if (matched is Selector.ConstantRange range && range.Minimum > range.Maximum)
            {
                error = new(ErrorKind.UnknownSelector, range.Display);
                return false;
            }

            selectors.Add(matched!);
            workingPart = MaskToken(workingPart, matchStart, matchLen);
        }

        // 3b. 版本 / 多版本 / 版本区间抽取（在 Genre/Revival/Constant/Level 之后执行）
        if (!string.IsNullOrWhiteSpace(workingPart))
        {
            if (!TryExtractPlates(workingPart, knownCharters, knownArtists, boundedNames,
                    out var plateSelector, out var afterPlate, out var versionError))
            {
                error = versionError;
                return false;
            }

            if (plateSelector is not null)
            {
                selectors.Add(plateSelector);
                workingPart = afterPlate;
            }
        }

        // 残串仅作未知谱师回显，不重新识别拼接出来的 token。
        if (!string.IsNullOrWhiteSpace(workingPart))
        {
            var remainder = new System.Text.StringBuilder(inner.Length);
            for (var i = 0; i < inner.Length; i++)
                if (!removed[i]) remainder.Append(inner[i]);
            var unknownName = remainder.ToString().Trim();
            if (mode != ParseMode.Plate)
            {
                error = new(ErrorKind.UnknownSelector, unknownName);
                return false;
            }
            selectors.Add(new Selector.Charter(unknownName));
        }

        if (!bestLike && selectors.Count == 0)
        {
            // 理论上不会走到（EmptyQuery 在更早被挡），保险兜底
            error = new(ErrorKind.UnknownSelector, inner);
            return false;
        }

        if (!difficultyExplicit)
        {
            if (bestLike || selectors.Any(s => s is Selector.Level or Selector.Constant or Selector.ConstantRange))
            {
                // 指定了等级/定数：该等级/定数的谱面可能分布在任意难度（如 6+ 只在 BASIC/ADVANCED，
                // 13+ 在 EXPERT/MASTER/Re:MASTER），全难度都查——此时版本代字的「仅 MASTER」默认不适用。
                levelIdxes = [0, 1, 2, 3, 4];
            }
            else if (selectors.Any(s => s is Selector.Revival))
            {
                // 复活曲按类别处理：默认 MASTER + Re:MASTER（即便同时带版本代字也不用版本牌的单 MASTER 默认）。
                levelIdxes = DefaultLevelIdxes;
            }
            else if (selectors.OfType<Selector.Plate>().FirstOrDefault() is { } plate)
            {
                levelIdxes = plate.Scope == PlateScope.FinaleAndEarlier
                    ? DefaultLevelIdxes
                    : DefaultPlateLevelIdxes;
            }
            else if (selectors.OfType<Selector.Genre>().Any(g => g.FullName == "宴会場"))
            {
                levelIdxes = [0, 1, 2, 3, 4];
            }
        }

        // 阈值缺省回落：特例牌子（霸者）固定自带的成绩要求优先，否则默认 SSS（将）。
        threshold ??= bestLike
            ? AnyScoreThreshold
            : selectors.OfType<Selector.Plate>()
                .Select(p => p.ImpliedThreshold)
                .FirstOrDefault(t => t is not null) ?? DefaultThreshold;

        query = new Query(selectors, threshold, levelIdxes);
        return true;

        string MaskToken(string source, int start, int length)
        {
            var chars = source.ToCharArray();
            Array.Fill(chars, ' ', start, length);
            Array.Fill(removed, true, start, length);
            return new string(chars);
        }

        bool TryExtractPlates(
            string source,
            IReadOnlyCollection<string> charters,
            IReadOnlyCollection<string> artists,
            bool bounded,
            out Selector.Plate? plateSelector,
            out string remaining,
            out ParseError? parseError)
        {
            plateSelector = null;
            remaining = source;
            parseError = null;

            var trimmedSource = source.Trim();
            if (trimmedSource.Length > 1
                && !TryResolvePlate(trimmedSource, out _)
                && (TryResolveCharterPrecise(trimmedSource, charters, bounded, out _)
                    || TryResolveArtist(trimmedSource, artists, bounded, out _)))
            {
                return true;
            }

            if (!TryScanVersionAtoms(source, out var atoms))
                return true;

            var consume = new bool[source.Length];
            var selectedRanks = new SortedSet<int>();
            var hasRange = false;
            var inRange = false;
            var prevRangeStart = -1;

            // 前导悬挂连接符检查（如「-真」「/真」）
            var leading = source[..atoms[0].Start].TrimEnd();
            if (leading.Length > 0 && IsVersionOperatorChar(leading[^1]))
            {
                parseError = new(ErrorKind.InvalidVersion, "连接符两侧须为有效版本代字（如 真-辉、真/超）");
                return false;
            }

            if (!atoms[0].IsMeta) selectedRanks.Add(atoms[0].Rank);
            MarkConsume(atoms[0].Start, atoms[0].Length);

            for (var k = 1; k < atoms.Count; k++)
            {
                var prev = atoms[k - 1];
                var cur = atoms[k];
                var gapStart = prev.Start + prev.Length;
                var gapLen = cur.Start - gapStart;
                var gap = source.Substring(gapStart, gapLen);
                var trimmedGap = gap.Trim();

                if (trimmedGap.Length == 0)
                {
                    if (prev.IsMeta || cur.IsMeta)
                    {
                        var meta = prev.IsMeta ? prev.Kanji : cur.Kanji;
                        parseError = new(ErrorKind.InvalidVersion, $"「{meta}」是合集牌子，不能与其他版本组合，请改用具体代字（如 真-熊）");
                        return false;
                    }

                    // 紧连或空白隔开：结束上一个区间（若有），并并入多版本
                    inRange = false;
                    selectedRanks.Add(cur.Rank);
                    MarkConsume(cur.Start, cur.Length);
                    continue;
                }

                if (trimmedGap.Length == 1 && IsVersionRangeOp(trimmedGap[0]))
                {
                    if (prev.IsMeta || cur.IsMeta)
                    {
                        var meta = prev.IsMeta ? prev.Kanji : cur.Kanji;
                        parseError = new(ErrorKind.InvalidVersion, $"「{meta}」是合集牌子，不能用于版本区间，请改用具体代字（如 真-熊）");
                        return false;
                    }

                    if (inRange)
                    {
                        var chainSpan = source.Substring(prevRangeStart, cur.Start + cur.Length - prevRangeStart).Trim();
                        parseError = new(ErrorKind.InvalidVersion, $"{chainSpan}（不支持连续区间，请改用如 真-檄 或 真-超/檄）");
                        return false;
                    }

                    if (prev.Rank > cur.Rank)
                    {
                        var span = source.Substring(prev.Start, cur.Start + cur.Length - prev.Start).Trim();
                        parseError = new(ErrorKind.InvalidVersion, $"{span}（区间应按时间从旧到新，如 真-辉）");
                        return false;
                    }

                    for (var r = prev.Rank; r <= cur.Rank; r++) selectedRanks.Add(r);
                    hasRange = true;
                    inRange = true;
                    prevRangeStart = prev.Start;
                    MarkConsume(gapStart, gapLen);
                    MarkConsume(cur.Start, cur.Length);
                    continue;
                }

                if (trimmedGap.Length == 1 && IsVersionListOp(trimmedGap[0]))
                {
                    if (prev.IsMeta || cur.IsMeta)
                    {
                        var meta = prev.IsMeta ? prev.Kanji : cur.Kanji;
                        parseError = new(ErrorKind.InvalidVersion, $"「{meta}」是合集牌子，不能与其他版本组合，请改用具体代字（如 真-熊）");
                        return false;
                    }

                    inRange = false;
                    selectedRanks.Add(cur.Rank);
                    MarkConsume(gapStart, gapLen);
                    MarkConsume(cur.Start, cur.Length);
                    continue;
                }

                if (trimmedGap == "+")
                {
                    parseError = new(ErrorKind.InvalidVersion, "版本间不支持用 + 连接，请连写或用 /、- 连接（如 真超、真-辉）");
                    return false;
                }

                if (IsVersionOperatorChar(trimmedGap[0]) || IsVersionOperatorChar(trimmedGap[^1])
                    || trimmedGap.All(c => IsVersionOperatorChar(c) || c is '+' or ',' or '，' || char.IsWhiteSpace(c)))
                {
                    var badSpan = source.Substring(prev.Start, cur.Start + cur.Length - prev.Start).Trim();
                    parseError = new(ErrorKind.InvalidVersion, $"版本连接符格式错误：{badSpan}");
                    return false;
                }

                // 中间夹了非连接符文本（例如残余未知词）
                if (prev.IsMeta || cur.IsMeta)
                {
                    var meta = prev.IsMeta ? prev.Kanji : cur.Kanji;
                    parseError = new(ErrorKind.InvalidVersion, $"「{meta}」是合集牌子，不能与其他版本组合，请改用具体代字（如 真-熊）");
                    return false;
                }

                inRange = false;
                selectedRanks.Add(cur.Rank);
                MarkConsume(cur.Start, cur.Length);
            }

            // 尾随悬挂连接符检查（如「真-」「真/」「真至」）
            var lastAtom = atoms[^1];
            var trailing = source[(lastAtom.Start + lastAtom.Length)..].TrimStart();
            if (trailing.Length > 0 && IsVersionOperatorChar(trailing[0]))
            {
                parseError = new(ErrorKind.InvalidVersion, "连接符两侧须为有效版本代字（如 真-辉、真/超）");
                return false;
            }

            if (atoms.Count == 1 && !hasRange)
            {
                plateSelector = CreatePlateSelector(atoms[0].Kanji, PlateVersionMap[atoms[0].Kanji]);
            }
            else
            {
                var versions = BuildChronologicalVersions(selectedRanks);
                var display = BuildMultiVersionDisplay(source, atoms, consume);
                plateSelector = new Selector.Plate(display, versions, PlateScope.VersionGroup, ImpliedThreshold: null, IsSinglePlate: false);
            }

            var sb = new System.Text.StringBuilder(source.Length);
            for (var i = 0; i < source.Length; i++)
            {
                if (consume[i])
                {
                    removed[i] = true;
                    sb.Append(' ');
                }
                else
                {
                    sb.Append(source[i]);
                }
            }
            remaining = sb.ToString();
            return true;

            void MarkConsume(int start, int length)
            {
                for (var i = start; i < start + length; i++) consume[i] = true;
            }
        }

        bool TryExtractDifficulties(
            string source,
            out IReadOnlyList<int> explicitLevels,
            out string remaining,
            out ParseError? parseError)
        {
            var levels = new SortedSet<int>();
            var spans = new List<(int Start, int Length)>();

            for (var at = 0; at < source.Length;)
            {
                if (TryMatchDifficultyRange(source, at, out var rangeLength, out var from, out var to))
                {
                    var rangeText = source.Substring(at, rangeLength);
                    if (from > to)
                    {
                        explicitLevels = [];
                        remaining = source;
                        parseError = new(ErrorKind.InvalidDifficulty,
                            $"{rangeText}（区间应从低难度写到高难度）");
                        return false;
                    }

                    for (var levelIdx = from; levelIdx <= to; levelIdx++) levels.Add(levelIdx);
                    spans.Add((at, rangeLength));
                    at += rangeLength;
                    continue;
                }

                if (TryMatchDifficultyToken(source, at, out var tokenLength, out var level, out _))
                {
                    levels.Add(level);
                    spans.Add((at, tokenLength));
                    at += tokenLength;
                    continue;
                }

                at++;
            }

            if (spans.Count == 0)
            {
                explicitLevels = [];
                remaining = source;
                parseError = null;
                return true;
            }

            var remove = new bool[source.Length];
            foreach (var span in spans) MarkRemoved(span.Start, span.Length);

            var leading = source[..spans[0].Start].TrimEnd();
            if (EndsWithDifficultyConnector(leading))
            {
                explicitLevels = [];
                remaining = source;
                parseError = InvalidConnectorError();
                return false;
            }

            for (var i = 1; i < spans.Count; i++)
            {
                var previousEnd = spans[i - 1].Start + spans[i - 1].Length;
                var gapLength = spans[i].Start - previousEnd;
                var gap = source.Substring(previousEnd, gapLength);
                var trimmedGap = gap.Trim();

                if (trimmedGap.Length == 0 || IsDifficultyListConnector(trimmedGap))
                {
                    MarkRemoved(previousEnd, gapLength);
                    continue;
                }

                if (trimmedGap == "+" ||
                    StartsWithDifficultyConnector(trimmedGap) || EndsWithDifficultyConnector(trimmedGap))
                {
                    explicitLevels = [];
                    remaining = source;
                    parseError = InvalidConnectorError();
                    return false;
                }
            }

            var last = spans[^1];
            var trailing = source[(last.Start + last.Length)..].TrimStart();
            if (StartsWithDifficultyConnector(trailing))
            {
                explicitLevels = [];
                remaining = source;
                parseError = InvalidConnectorError();
                return false;
            }

            var builder = new System.Text.StringBuilder(source.Length);
            for (var i = 0; i < source.Length; i++)
            {
                builder.Append(remove[i] ? ' ' : source[i]);
            }

            explicitLevels = levels.ToArray();
            remaining = builder.ToString();
            parseError = null;
            return true;

            void MarkRemoved(int start, int length)
            {
                for (var i = start; i < start + length; i++)
                {
                    remove[i] = true;
                    removed[i] = true;
                }
            }
        }

        bool TryMatchDifficultyRange(
            string source,
            int start,
            out int length,
            out int from,
            out int to)
        {
            length = 0;
            from = -1;
            to = -1;

            var leftLength = 0;
            if (!TryMatchDifficultyToken(source, start, out leftLength, out from, out _))
            {
                var color = SingleColorEntries.FirstOrDefault(entry => entry.Color == source[start]);
                if (color == default) return false;
                leftLength = 1;
                from = color.LevelIdx;
            }

            var hyphenAt = SkipWhitespace(source, start + leftLength);
            if (hyphenAt >= source.Length || source[hyphenAt] is not ('-' or '－')) return false;

            var rightAt = SkipWhitespace(source, hyphenAt + 1);
            if (!TryMatchDifficultyToken(source, rightAt, out var rightLength, out to, out var rightToken)) return false;

            // 单字色名只允许中文缩写区间「红-紫谱」；列表项仍必须是完整 token。
            if (leftLength == 1 && (rightToken.Length != 2 || rightToken[1] != '谱')) return false;

            length = rightAt + rightLength - start;
            return true;
        }

        bool TryMatchDifficultyToken(
            string source,
            int start,
            out int length,
            out int levelIdx,
            out string token)
        {
            foreach (var entry in DifficultyEntriesLongestFirst)
            {
                if (start + entry.Token.Length > source.Length) continue;
                if (!source.AsSpan(start, entry.Token.Length)
                        .Equals(entry.Token.AsSpan(), StringComparison.OrdinalIgnoreCase)) continue;

                if (entry.Token.Any(IsAsciiLetter))
                {
                    var before = start > 0 ? source[start - 1] : '\0';
                    var after = start + entry.Token.Length < source.Length
                        ? source[start + entry.Token.Length]
                        : '\0';
                    if (IsAsciiLetter(before) || IsAsciiLetter(after)) continue;
                }

                length = entry.Token.Length;
                levelIdx = entry.LevelIdx;
                token = entry.Token;
                return true;
            }

            length = 0;
            levelIdx = -1;
            token = string.Empty;
            return false;
        }

        int SkipWhitespace(string source, int start)
        {
            while (start < source.Length && char.IsWhiteSpace(source[start])) start++;
            return start;
        }

        bool IsDifficultyListConnector(string value) => value is "/" or "／" or "、" or "或";

        bool StartsWithDifficultyConnector(string value) =>
            value.StartsWith('/') || value.StartsWith('／') || value.StartsWith('、') ||
            value.StartsWith('或') || value.StartsWith('-') || value.StartsWith('－') ||
            value.StartsWith(',') || value.StartsWith('，');

        bool EndsWithDifficultyConnector(string value) =>
            value.EndsWith('/') || value.EndsWith('／') || value.EndsWith('、') ||
            value.EndsWith('或') || value.EndsWith('-') || value.EndsWith('－') ||
            value.EndsWith(',') || value.EndsWith('，');

        ParseError InvalidConnectorError() =>
            new(ErrorKind.InvalidDifficulty, "连接符两侧必须是谱面难度");

        string ExtractNames(string input)
        {
            var explicitConstants = System.Text.RegularExpressions.Regex.Matches(input, @"定数((?:1[0-5]|[1-9])\.\d)")
                .Where(match => IsCompleteNumberToken(input, match.Groups[1].Index, match.Groups[1].Length))
                .Select(match => (Start: match.Index, Length: match.Length)).ToArray();
            var constantRanges = scopeOnly
                ? System.Text.RegularExpressions.Regex.Matches(input, @"(?:定数)?((?:1[0-5]|[1-9])\.\d)\s*[-－~～至]\s*((?:1[0-5]|[1-9])\.\d)")
                    .Where(match => IsCompleteNumberToken(input, match.Groups[1].Index, match.Groups[1].Length)
                                    && IsCompleteNumberToken(input, match.Groups[2].Index, match.Groups[2].Length))
                    .Select(match => (Start: match.Index, Length: match.Length)).ToArray()
                : [];
            var trimmedInput = input.Trim();
            if (explicitConstants.Length == 0 && constantRanges.Length == 0 && trimmedInput.Length > 0
                && !IsReservedStandaloneToken(trimmedInput) && TryCreateKnownNameSelector(trimmedInput, out var wholeName))
            {
                selectors.Add(wholeName!);
                var leadSpaces = input.Length - input.TrimStart().Length;
                return MaskToken(input, leadSpaces, trimmedInput.Length);
            }

            var activeArtistAliases = ArtistAliasMap.Keys
                .Where(alias => !scopeOnly || knownArtists.Any(a => MatchArtist(a, alias, bounded: true)))
                .ToArray();
            var names = knownCharters.Concat(CharterIdentityMap.Keys).Concat(knownArtists).Concat(activeArtistAliases)
                .Where(name => !string.IsNullOrWhiteSpace(name))
                .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            var starts = new bool[input.Length + 1];
            var ends = new bool[input.Length + 1];
            var aliasStarts = new bool[input.Length + 1];
            var aliasEnds = new bool[input.Length + 1];
            starts[0] = ends[input.Length] = true;
            for (var i = 0; i < input.Length; i++)
                if (char.IsWhiteSpace(input[i]))
                {
                    ends[i] = true;
                    starts[i + 1] = true;
                }

            var candidates = new HashSet<(int Start, int Length, string? Alias)>();
            var completeNames = new HashSet<(int Start, int Length)>();
            var fields = new List<(int Start, int Length)>();
            var difficulties = new List<(int Start, int Length)>();
            foreach (var name in names)
                if (!IsReservedStandaloneToken(name)) AddOccurrences(name, null);
            foreach (var alias in CharterAliasMap.Keys)
            {
                // Scope 模式（maivs）中 7.3 等定数形态别名留给定数解析（b7.3 / n 5 7.3 保持 Constant(7.3)）
                if (scopeOnly && TryResolveConstant(alias, out _)) continue;
                AddOccurrences(alias, alias);
            }

            foreach (var entry in thresholdEntries) AddFieldOccurrences(entry.Token, true);
            foreach (var token in DifficultyAliasMap.Keys) AddFieldOccurrences(token, true, true);
            for (var i = 0; i < input.Length; i++)
                if (TryMatchDifficultyRange(input, i, out var rangeLength, out _, out _))
                    AddFieldBoundary(i, rangeLength);
            var previousEnd = -1;
            foreach (var difficulty in difficulties.OrderBy(d => d.Start).ThenByDescending(d => d.Length))
            {
                if (previousEnd >= 0 && difficulty.Start > previousEnd)
                {
                    var gap = input.Substring(previousEnd, difficulty.Start - previousEnd).Trim();
                    if (gap.All(c => char.IsWhiteSpace(c) || c is '/' or '／' or '、' or '或' or '-' or '－' or ',' or '，' or '+'))
                        AddFieldBoundary(previousEnd, difficulty.Start - previousEnd);
                }
                previousEnd = Math.Max(previousEnd, difficulty.Start + difficulty.Length);
            }
            foreach (var token in PlateVersionMap.Keys)
            {
                AddFieldOccurrences(token, false);
                AddFieldOccurrences(token + OptionalDaiSuffix, false);
            }
            foreach (var (vStart, vLen) in FindMultiVersionFieldSpans(input))
                AddFieldBoundary(vStart, vLen);
            foreach (var token in AllGenreFieldTokens)
                AddGenreFieldOccurrences(token);
            foreach (var (crStart, crLen) in constantRanges)
                AddFieldBoundary(crStart, crLen);
            foreach (var match in System.Text.RegularExpressions.Regex.Matches(input, @"(?:定数)?((?:1[0-5]|[1-9])\.\d)|(1[0-5]|[1-9])\+?").Cast<System.Text.RegularExpressions.Match>())
            {
                var number = match.Groups[1].Success ? match.Groups[1] : match.Groups[2];
                if (IsCompleteNumberToken(input, number.Index, number.Length)) AddFieldBoundary(match.Index, match.Length);
            }

            var foldedInput = NormalizeArtistText(input).ToUpperInvariant();
            var firstChars = Enumerable.Range(0, input.Length).Where(i => starts[i])
                .Select(i => foldedInput[i]).ToHashSet();
            var longest = new int[input.Length];
            var lengths = new int[input.Length + 1];
            foreach (var name in names)
            {
                var foldedName = NormalizeArtistText(name).ToUpperInvariant();
                if (!foldedName.Any(firstChars.Contains)) continue;
                Array.Clear(lengths);
                for (var j = foldedName.Length - 1; j >= 0; j--)
                    for (var i = 0; i < input.Length; i++)
                    {
                        lengths[i] = foldedInput[i] == foldedName[j] ? lengths[i + 1] + 1 : 0;
                        if (starts[i] && lengths[i] > longest[i]) longest[i] = lengths[i];
                    }
            }

            for (var start = 0; start < input.Length; start++)
                if (starts[start])
                {
                    for (var length = longest[start]; length > 0; length--)
                        if (ends[start + length] && AddCandidate(start, length, null)) break;
                }

            var occupied = new bool[input.Length];
            var result = input;
            foreach (var candidate in candidates.OrderByDescending(c => c.Length).ThenByDescending(c => c.Start)
                         .ThenByDescending(c => c.Alias is not null))
            {
                if (Enumerable.Range(candidate.Start, candidate.Length).Any(i => occupied[i])) continue;
                if (candidate.Alias is null && fields.Any(f => f.Start <= candidate.Start &&
                    f.Start + f.Length >= candidate.Start + candidate.Length)) continue;
                if (candidate.Alias is null && candidate.Length < 3 &&
                    !completeNames.Contains((candidate.Start, candidate.Length)) && !HasOnlyFieldsOutside(candidate.Start, candidate.Length)) continue;
                var name = input.Substring(candidate.Start, candidate.Length);
                Selector? selector;
                if (candidate.Alias is { } alias)
                    selector = new Selector.CharterAlias(CharterAliasMap[alias], CharterAliasExclude.GetValueOrDefault(alias, []), name);
                else if (!TryCreateKnownNameSelector(name, out selector)) continue;
                selectors.Add(selector!);
                Array.Fill(occupied, true, candidate.Start, candidate.Length);
                result = MaskToken(result, candidate.Start, candidate.Length);
            }
            return result;

            void AddFieldBoundary(int start, int length)
            {
                ends[start] = true;
                starts[start + length] = true;
                fields.Add((start, length));
            }

            void AddOccurrences(string token, string? alias)
            {
                var searchInput = alias is null ? NormalizeArtistText(input) : input;
                var searchToken = alias is null ? NormalizeArtistText(token) : token;
                for (var at = searchInput.IndexOf(searchToken, StringComparison.OrdinalIgnoreCase); at >= 0;
                     at = searchInput.IndexOf(searchToken, at + 1, StringComparison.OrdinalIgnoreCase))
                    if (AddCandidate(at, searchToken.Length, alias))
                    {
                        starts[at] = true;
                        ends[at + searchToken.Length] = true;
                        if (alias is null)
                            completeNames.Add((at, searchToken.Length));
                        else
                        {
                            aliasStarts[at] = true;
                            aliasEnds[at + searchToken.Length] = true;
                        }
                    }
            }

            bool AddCandidate(int start, int length, string? alias)
            {
                while (length > 0 && char.IsWhiteSpace(input[start])) { start++; length--; }
                while (length > 0 && char.IsWhiteSpace(input[start + length - 1])) length--;
                if (length == 0
                    || explicitConstants.Any(c => c.Start < start + length && c.Start + c.Length > start)
                    || constantRanges.Any(c => c.Start < start + length && c.Start + c.Length > start)) return false;
                if (alias is null && (IsReservedStandaloneToken(input.Substring(start, length)) ||
                    (length == 1 && input[start] is '/' or '／' or '、' or '或' or '-' or '－' or ',' or '，' or '+') ||
                    (start + length < input.Length && input[start + length] == OptionalDaiSuffix[0]))) return false;
                candidates.Add((start, length, alias));
                return true;
            }

            bool HasOnlyFieldsOutside(int start, int length)
            {
                for (var i = 0; i < input.Length; i++)
                {
                    if (occupied[i] || char.IsWhiteSpace(input[i]) || (i >= start && i < start + length)) continue;
                    if (fields.Any(f => i >= f.Start && i < f.Start + f.Length)) continue;
                    if (candidates.Any(c => (c.Alias is not null || completeNames.Contains((c.Start, c.Length))) &&
                        i >= c.Start && i < c.Start + c.Length)) continue;
                    return false;
                }
                return true;
            }

            void AddGenreFieldOccurrences(string token)
            {
                for (var at = input.IndexOf(token, StringComparison.OrdinalIgnoreCase); at >= 0;
                     at = input.IndexOf(token, at + 1, StringComparison.OrdinalIgnoreCase))
                {
                    var leftAsciiBlocked = IsAsciiLetter(input[at]) && at > 0 && IsAsciiLetter(input[at - 1]) && !aliasEnds[at];
                    var rightAsciiBlocked = IsAsciiLetter(input[at + token.Length - 1])
                                            && at + token.Length < input.Length
                                            && IsAsciiLetter(input[at + token.Length])
                                            && !aliasStarts[at + token.Length];
                    if (leftAsciiBlocked || rightAsciiBlocked) continue;
                    AddFieldBoundary(at, token.Length);
                }
            }

            void AddFieldOccurrences(string token, bool bounded, bool difficulty = false)
            {
                for (var at = input.IndexOf(token, StringComparison.OrdinalIgnoreCase); at >= 0;
                     at = input.IndexOf(token, at + 1, StringComparison.OrdinalIgnoreCase))
                {
                    if (bounded && token.Any(IsAsciiLetter) &&
                        ((at > 0 && IsAsciiLetter(input[at - 1])) ||
                         (at + token.Length < input.Length && IsAsciiLetter(input[at + token.Length])))) continue;
                    AddFieldBoundary(at, token.Length);
                    if (difficulty) difficulties.Add((at, token.Length));
                }
            }

            bool TryCreateKnownNameSelector(string name, out Selector? knownNameSelector)
            {
                var charterHit = bestLike
                    ? knownCharters.Concat(CharterIdentityMap.Keys).Any(c => c.Equals(name, StringComparison.OrdinalIgnoreCase))
                    : boundedNames
                        ? knownCharters.Concat(CharterIdentityMap.Keys).Any(c => MatchCharter(c, name, bounded: true))
                        : knownCharters.Concat(CharterIdentityMap.Keys).Any(c => c.Contains(name, StringComparison.OrdinalIgnoreCase));

                bool artistHit;
                if (bestLike)
                {
                    var normalizedName = NormalizeArtistText(name);
                    artistHit = knownArtists.Any(a => NormalizeArtistText(a).Equals(normalizedName, StringComparison.OrdinalIgnoreCase))
                                || (ArtistAliasMap.TryGetValue(name, out var bestTargets)
                                    && knownArtists.Any(a => bestTargets.Any(t => NormalizeArtistText(a).Equals(NormalizeArtistText(t), StringComparison.OrdinalIgnoreCase))));
                }
                else if (boundedNames)
                {
                    artistHit = knownArtists.Any(a => MatchArtist(a, name, bounded: true));
                }
                else
                {
                    artistHit = knownArtists.Any(a => MatchArtist(a, name, bounded: false))
                                || ArtistAliasMap.ContainsKey(name);
                }

                knownNameSelector = charterHit && artistHit
                    ? new Selector.CharterOrArtist(name, Bounded: boundedNames)
                    : charterHit
                        ? new Selector.Charter(name, Bounded: boundedNames)
                        : artistHit
                            ? new Selector.Artist(name, Bounded: boundedNames)
                            : null;
                return knownNameSelector is not null;
            }
        }

        bool IsReservedStandaloneToken(string candidate)
        {
            var reservedThresholds = scopeOnly
                ? ThresholdEntries.Concat(BestThresholdEntries)
                : thresholdEntries;
            if (reservedThresholds.Any(x => x.Token.Equals(candidate, StringComparison.OrdinalIgnoreCase)) ||
                DifficultyAliasMap.ContainsKey(candidate) ||
                (!scopeOnly && CharterAliasMap.Keys.Contains(candidate, StringComparer.OrdinalIgnoreCase)) ||
                (scopeOnly && CharterAliasMap.Keys.Any(k => !TryResolveConstant(k, out _) && k.Equals(candidate, StringComparison.OrdinalIgnoreCase))) ||
                candidate.Equals(RevivalGenreToken, StringComparison.Ordinal) ||
                GenreAliasMap.ContainsKey(candidate) ||
                GenreAliasMap.Values.Contains(candidate, StringComparer.OrdinalIgnoreCase) ||
                TryResolveLevel(candidate, out _) ||
                TryResolveConstant(candidate, out _) ||
                (scopeOnly && TryFindRightmostConstantRangeInString(candidate, out var crS, out var crL, out _)
                 && crS == 0 && crL == candidate.Length))
            {
                return true;
            }

            return TryResolvePlate(candidate, out _);
        }
    }

    private readonly record struct VersionAtom(string Kanji, bool IsMeta, int Rank, int Start, int Length);

    private static bool IsVersionRangeOp(char c) => c is '-' or '－' or '~' or '～' or '至';

    private static bool IsVersionListOp(char c) => c is '/' or '／' or '、';

    private static bool IsVersionOperatorChar(char c) => IsVersionRangeOp(c) || IsVersionListOp(c);

    private static bool TryScanVersionAtoms(string source, out List<VersionAtom> atoms)
    {
        atoms = [];
        for (var i = 0; i < source.Length;)
        {
            if (i + 1 < source.Length && source[i] == '霸' && source[i + 1] == '者')
            {
                var len = i + 2 < source.Length && source[i + 2] == OptionalDaiSuffix[0] ? 3 : 2;
                atoms.Add(new VersionAtom("霸者", IsMeta: true, Rank: -1, Start: i, Length: len));
                i += len;
                continue;
            }

            if (source[i] == '舞')
            {
                var len = i + 1 < source.Length && source[i + 1] == OptionalDaiSuffix[0] ? 2 : 1;
                atoms.Add(new VersionAtom("舞", IsMeta: true, Rank: -1, Start: i, Length: len));
                i += len;
                continue;
            }

            if (OrderedPlateRankMap.TryGetValue(source[i], out var rank))
            {
                var len = i + 1 < source.Length && source[i + 1] == OptionalDaiSuffix[0] ? 2 : 1;
                atoms.Add(new VersionAtom(source[i].ToString(), IsMeta: false, Rank: rank, Start: i, Length: len));
                i += len;
                continue;
            }

            i++;
        }

        return atoms.Count > 0;
    }

    /// <summary>
    ///     扫描输入中所有连续的多版本片段（如「彩華」「真超檄」「真-辉」「真/超/檄」「真代超代」），
    ///     用于 ExtractNames 字段边界注册，防止「彩華神完成表」被曲师名「早乙女 彩華」子串劫持。
    ///     不含合集牌 舞/霸者，从而不影响「舞舞10年ズ」等谱师名。
    /// </summary>
    private static IEnumerable<(int Start, int Length)> FindMultiVersionFieldSpans(string input)
    {
        var i = 0;
        while (i < input.Length)
        {
            if (!OrderedPlateRankMap.ContainsKey(input[i]))
            {
                i++;
                continue;
            }

            var spanStart = i;
            var spanEnd = i + 1;
            if (spanEnd < input.Length && input[spanEnd] == OptionalDaiSuffix[0]) spanEnd++;
            var atomCount = 1;
            var cursor = spanEnd;

            while (cursor < input.Length)
            {
                var wsEnd = cursor;
                while (wsEnd < input.Length && char.IsWhiteSpace(input[wsEnd])) wsEnd++;

                var nextAt = cursor;
                if (wsEnd < input.Length && IsVersionOperatorChar(input[wsEnd]))
                {
                    var afterOp = wsEnd + 1;
                    while (afterOp < input.Length && char.IsWhiteSpace(input[afterOp])) afterOp++;
                    if (afterOp < input.Length && OrderedPlateRankMap.ContainsKey(input[afterOp]))
                    {
                        nextAt = afterOp;
                    }
                    else
                    {
                        break;
                    }
                }
                else if (OrderedPlateRankMap.ContainsKey(input[cursor]))
                {
                    nextAt = cursor;
                }
                else
                {
                    break;
                }

                var nextEnd = nextAt + 1;
                if (nextEnd < input.Length && input[nextEnd] == OptionalDaiSuffix[0]) nextEnd++;
                atomCount++;
                spanEnd = nextEnd;
                cursor = nextEnd;
            }

            if (atomCount >= 2)
            {
                yield return (spanStart, spanEnd - spanStart);
            }

            i = spanEnd;
        }
    }

    private static string[] BuildChronologicalVersions(SortedSet<int> ranks)
    {
        var result = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var rank in ranks)
        {
            foreach (var version in VersionChronology[rank].Versions)
            {
                if (seen.Add(version)) result.Add(version);
            }
        }
        return result.ToArray();
    }

    private static string BuildMultiVersionDisplay(string source, List<VersionAtom> atoms, bool[] consume)
    {
        var segments = new List<string>();
        var idx = 0;
        while (idx < source.Length)
        {
            if (!consume[idx]) { idx++; continue; }
            var segStart = idx;
            while (idx < source.Length && consume[idx]) idx++;
            var seg = source.Substring(segStart, idx - segStart).Trim();
            if (seg.Length > 0) segments.Add(seg);
        }

        if (segments.Count == 1) return segments[0];
        return segments.Count > 1
            ? string.Join("/", segments)
            : string.Concat(atoms.Select(a => a.Kanji));
    }

    /// <summary>
    ///     尝试把整串 selectorPart 解析为单个版本代字或合法多版本/版本区间表达式。
    ///     允许末尾可选「代」后缀（仅对版本代字生效）。
    /// </summary>
    private static bool TryResolvePlate(string selectorPart, out Selector? selector)
    {
        selector = null;
        var raw = selectorPart.Trim();
        if (raw.Length == 0) return false;

        if (PlateVersionMap.TryGetValue(raw, out var versions))
        {
            selector = CreatePlateSelector(raw, versions);
            return true;
        }

        if (raw.EndsWith(OptionalDaiSuffix, StringComparison.Ordinal) && raw.Length > OptionalDaiSuffix.Length)
        {
            var stripped = raw[..^OptionalDaiSuffix.Length];
            if (PlateVersionMap.TryGetValue(stripped, out var versions2))
            {
                selector = CreatePlateSelector(stripped, versions2);
                return true;
            }
        }

        // 多版本 / 版本区间整串校验（不含合集牌 舞/霸者、无剩余非版本字符、无逆序/连环区间）
        if (!TryScanVersionAtoms(raw, out var atoms) || atoms.Count < 2) return false;
        if (atoms[0].Start != 0 || atoms[^1].Start + atoms[^1].Length != raw.Length) return false;
        if (atoms.Any(a => a.IsMeta)) return false;

        var ranks = new SortedSet<int> { atoms[0].Rank };
        var inRange = false;
        for (var k = 1; k < atoms.Count; k++)
        {
            var prev = atoms[k - 1];
            var cur = atoms[k];
            var gap = raw.Substring(prev.Start + prev.Length, cur.Start - (prev.Start + prev.Length)).Trim();
            if (gap.Length == 0)
            {
                inRange = false;
                ranks.Add(cur.Rank);
            }
            else if (gap.Length == 1 && IsVersionRangeOp(gap[0]))
            {
                if (inRange || prev.Rank > cur.Rank) return false;
                for (var r = prev.Rank; r <= cur.Rank; r++) ranks.Add(r);
                inRange = true;
            }
            else if (gap.Length == 1 && IsVersionListOp(gap[0]))
            {
                inRange = false;
                ranks.Add(cur.Rank);
            }
            else
            {
                return false;
            }
        }

        selector = new Selector.Plate(raw, BuildChronologicalVersions(ranks), PlateScope.VersionGroup, ImpliedThreshold: null, IsSinglePlate: false);
        return true;
    }

    /// <summary>
    ///     难度 label：纯整数（1-15）+ 可选 "+" 后缀，匹 song.Levels[i] 精确相等。
    ///     例 "13" / "13+" / "14" — 跨所有难度找出所有该 label 的 chart。
    ///     注意：必须无小数点，否则走 TryResolveConstant；"13.0" 也走 Constant，不当 label。
    /// </summary>
    private static bool TryResolveLevel(string selectorPart, out Selector? selector)
    {
        selector = null;
        if (System.Text.RegularExpressions.Regex.IsMatch(selectorPart, @"^([1-9]|1[0-5])\+?$"))
        {
            selector = new Selector.Level(selectorPart);
            return true;
        }
        return false;
    }

    /// <summary>
    ///     定数：必含小数点，1-15.x 范围，1 位小数（如 "13.5" / "14.7"）。匹 song.Constants[i]。
    /// </summary>
    private static bool TryResolveConstant(string selectorPart, out Selector? selector)
    {
        selector = null;
        if (System.Text.RegularExpressions.Regex.IsMatch(selectorPart, @"^([1-9]|1[0-5])\.\d$")
            && double.TryParse(selectorPart, System.Globalization.CultureInfo.InvariantCulture, out var c))
        {
            selector = new Selector.Constant(c);
            return true;
        }
        return false;
    }

    /// <summary>
    ///     在 haystack 中找 token 的 rightmost 出现位置，要求 word boundary（仅当 token 含 ASCII 字母时）。
    ///     避免 "HIMEHINA" 里的单字母 "A" 被识别为 Achievement A 阈值。
    /// </summary>
    private static int FindBoundedRightmost(string haystack, string token)
    {
        var requireBoundary = token.Any(IsAsciiLetter);
        var at = haystack.LastIndexOf(token, StringComparison.OrdinalIgnoreCase);
        while (at >= 0)
        {
            if (!requireBoundary) return at;

            var before = at > 0 ? haystack[at - 1] : '\0';
            var after  = at + token.Length < haystack.Length ? haystack[at + token.Length] : '\0';
            if (!IsAsciiLetter(before) && !IsAsciiLetter(after)) return at;

            // 该位置边界不合法，往左继续找下一个 occurrence
            if (at == 0) return -1;
            at = haystack.LastIndexOf(token, at - 1, StringComparison.OrdinalIgnoreCase);
        }
        return -1;
    }

    private static bool IsAsciiLetter(char c) => c is >= 'a' and <= 'z' or >= 'A' and <= 'Z';

    private static bool IsAsciiAlnum(char c) => IsAsciiLetter(c) || char.IsAsciiDigit(c);

    /// <summary>
    ///     针对可能混含 ASCII 与 CJK 的 token（如 "V家"、"东方Project"、"nico"、"utage"）做按端点的 ASCII 词边界校验：
    ///     仅当 token 首字符是 ASCII 字母时要求左侧不是 ASCII 字母，仅当尾字符是 ASCII 字母时要求右侧不是 ASCII 字母。
    ///     避免 "nico"/"utage" 误拆无关英文词（如 "nicolas"/"outage"），同时放行 "镜代v家"、"东方Project神" 等自然连写。
    /// </summary>
    private static bool HasValidAsciiEdgeBoundary(string s, int start, int length)
    {
        if (length <= 0) return false;
        if (IsAsciiLetter(s[start]) && start > 0 && IsAsciiLetter(s[start - 1])) return false;
        if (IsAsciiLetter(s[start + length - 1]) && start + length < s.Length && IsAsciiLetter(s[start + length])) return false;
        return true;
    }

    private static int FindBoundedRightmostGenreToken(string haystack, string token)
    {
        var at = haystack.LastIndexOf(token, StringComparison.OrdinalIgnoreCase);
        while (at >= 0)
        {
            if (HasValidAsciiEdgeBoundary(haystack, at, token.Length)) return at;
            if (at == 0) return -1;
            at = haystack.LastIndexOf(token, at - 1, StringComparison.OrdinalIgnoreCase);
        }
        return -1;
    }

    /// <summary>候选 token 区间被 workingPart 内出现的某个更长真谱师名/身份名覆盖时，它是名字的一部分而非 selector。</summary>
    private static bool TokenEmbeddedInCharterName(
        string s, int start, int length, IReadOnlyCollection<string> knownCharters)
    {
        return knownCharters.Concat(CharterIdentityMap.Keys).Any(name =>
        {
            if (name.Length <= length) return false;
            var i = s.IndexOf(name, Math.Max(0, start + length - name.Length), StringComparison.OrdinalIgnoreCase);
            return i >= 0 && i <= start;
        });
    }

    /// <summary>
    ///     精确 charter 匹配：当且仅当 selectorPart 是某个已知 charter 名的 substring 时命中。
    ///     未命中时返回 false，由后续 Artist precise / Charter catch-all 接力。
    ///     目的：在引入 Artist 后避免 charter catch-all 抢走本应识别为 artist 的输入。
    /// </summary>
    private static bool TryResolveCharterPrecise(
        string selectorPart, IReadOnlyCollection<string> knownCharters, bool bounded, out Selector? selector)
    {
        if (knownCharters.Any(c => MatchCharter(c, selectorPart, bounded)))
        {
            selector = new Selector.Charter(selectorPart, Bounded: bounded);
            return true;
        }
        selector = null;
        return false;
    }

    /// <summary>
    ///     精确 artist 匹配：当且仅当 selectorPart 命中已知 artist（或 ArtistAliasMap）时命中。
    ///     必须 precise（不能 catch-all），否则会跟 Charter catch-all 冲突。
    /// </summary>
    private static bool TryResolveArtist(
        string selectorPart, IReadOnlyCollection<string> knownArtists, bool bounded, out Selector? selector)
    {
        if (knownArtists.Any(a => MatchArtist(a, selectorPart, bounded)))
        {
            selector = new Selector.Artist(selectorPart, Bounded: bounded);
            return true;
        }
        selector = null;
        return false;
    }

    private static bool TryResolveGenre(string selectorPart, out Selector? selector)
    {
        selector = null;

        if (GenreAliasMap.TryGetValue(selectorPart, out var fullName))
        {
            selector = new Selector.Genre(fullName, selectorPart);
            return true;
        }

        // genre 全名直接接受
        if (GenreAliasMap.Values.Any(v => v.Equals(selectorPart, StringComparison.Ordinal)))
        {
            selector = new Selector.Genre(selectorPart, selectorPart);
            return true;
        }

        return false;
    }

    // ──────────────────────────────────────────────────────────────────────
    // multi-selector: 在 workingPart 内"任意位置"找一个 token 的 rightmost-longest match。
    // Plate / Genre 直接走表；Level / Constant 走 regex，并要求两侧不是 ASCII 字母
    // （避免吃到 charter / artist 名里的偶然数字，如假想 charter "k14"）。
    // ──────────────────────────────────────────────────────────────────────

    private static Selector.Plate CreatePlateSelector(string kanji, string[] versions) =>
        new(kanji, versions,
            FinaleAndEarlierPlateKanji.Contains(kanji) ? PlateScope.FinaleAndEarlier : PlateScope.VersionGroup,
            NamedPlateImpliedThreshold.GetValueOrDefault(kanji));

    /// <summary>找 workingPart 内最靠右的「复活曲」token。</summary>
    private static bool TryFindRevivalInString(string s, out int start, out int length, out Selector? selector)
    {
        start = -1; length = 0; selector = null;
        var idx = s.LastIndexOf(RevivalGenreToken, StringComparison.Ordinal);
        if (idx < 0) return false;
        start = idx; length = RevivalGenreToken.Length; selector = new Selector.Revival();
        return true;
    }

    /// <summary>
    ///     找 workingPart 内"最佳"Genre alias 或全名匹配。优先级 (length DESC, rightmost) —
    ///     避免 "流行动漫" 被更短的 "动漫" 抢掉位置。
    /// </summary>
    private static bool TryFindRightmostGenreInString(
        string s, out int start, out int length, out Selector? selector)
    {
        start = -1; length = 0; selector = null;

        int bestStart = -1, bestLen = 0;
        Selector? bestSel = null;

        foreach (var (alias, fullName) in GenreAliasMap)
        {
            var idx = FindBoundedRightmostGenreToken(s, alias);
            if (idx < 0) continue;
            if (alias.Length > bestLen || (alias.Length == bestLen && idx > bestStart))
            {
                bestStart = idx; bestLen = alias.Length;
                bestSel = new Selector.Genre(fullName, alias);
            }
        }
        foreach (var fullName in DistinctGenreFullNames)
        {
            var idx = FindBoundedRightmostGenreToken(s, fullName);
            if (idx < 0) continue;
            if (fullName.Length > bestLen || (fullName.Length == bestLen && idx > bestStart))
            {
                bestStart = idx; bestLen = fullName.Length;
                bestSel = new Selector.Genre(fullName, fullName);
            }
        }

        if (bestStart < 0) return false;
        start = bestStart; length = bestLen; selector = bestSel;
        return true;
    }

    /// <summary>
    ///     找 workingPart 内最佳（length DESC, rightmost）谱师别名 key 匹配。
    ///     OrdinalIgnoreCase：别名含 ASCII（maistar / Revo / 7.3）时大小写不敏感。
    /// </summary>
    private static bool TryFindRightmostCharterAliasInString(
        string s, bool skipConstantShapedAliases, out int start, out int length, out Selector? selector)
    {
        start = -1; length = 0; selector = null;

        int bestStart = -1, bestLen = 0;
        string[]? bestNames = null;
        string? bestKey = null;

        foreach (var (alias, names) in CharterAliasMap)
        {
            if (skipConstantShapedAliases && TryResolveConstant(alias, out _)) continue;
            var idx = s.LastIndexOf(alias, StringComparison.OrdinalIgnoreCase);
            if (idx < 0) continue;
            if (alias.Length > bestLen || (alias.Length == bestLen && idx > bestStart))
            {
                bestStart = idx; bestLen = alias.Length; bestNames = names; bestKey = alias;
            }
        }

        if (bestStart < 0) return false;
        start = bestStart; length = bestLen;
        var exclude = CharterAliasExclude.GetValueOrDefault(bestKey!, []);
        selector = new Selector.CharterAlias(bestNames!, exclude, s.Substring(bestStart, bestLen));
        return true;
    }

    /// <summary>
    ///     找 workingPart 内 rightmost Constant（X.Y 格式，1-15.x 范围）。
    ///     两侧不能是 ASCII 字母 / 数字 / 点号，避免吃到 charter/artist 名里的偶然数字（如 "DECO*27"）。
    ///     正则 alternation 顺序 (1[0-5]|[1-9]) 优先匹更长以保证 "14" 不被 "1" 吃。
    /// </summary>
    private static bool TryFindRightmostConstantInString(
        string s, out int start, out int length, out Selector? selector)
    {
        start = -1; length = 0; selector = null;
        // 可选「定数」前缀强制按定数解析，用于与同形谱师别名（如「7.3」）消歧：
        // 「7.3完成表」走别名，「定数7.3完成表」走定数。前缀计入 token 长度，靠 longest-first 压过别名。
        var matches = System.Text.RegularExpressions.Regex.Matches(s, @"(?:定数)?((?:1[0-5]|[1-9])\.\d)");
        for (var i = matches.Count - 1; i >= 0; i--)
        {
            var m   = matches[i];
            var num = m.Groups[1];   // 数字部分（不含前缀）；边界检查只针对数字两侧。
            if (!IsCompleteNumberToken(s, num.Index, num.Length)) continue;
            if (!double.TryParse(num.Value, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var v)) continue;
            start = m.Index; length = m.Length;
            selector = new Selector.Constant(v);
            return true;
        }
        return false;
    }

    private static bool TryFindRightmostConstantRangeInString(
        string s, out int start, out int length, out Selector? selector)
    {
        start = -1;
        length = 0;
        selector = null;
        var matches = System.Text.RegularExpressions.Regex.Matches(s,
            @"(?:定数)?((?:1[0-5]|[1-9])\.\d)\s*[-－~～至]\s*((?:1[0-5]|[1-9])\.\d)");
        for (var i = matches.Count - 1; i >= 0; i--)
        {
            var match = matches[i];
            var minimum = match.Groups[1];
            var maximum = match.Groups[2];
            if (!IsCompleteNumberToken(s, minimum.Index, minimum.Length)
                || !IsCompleteNumberToken(s, maximum.Index, maximum.Length)) continue;

            start = match.Index;
            length = match.Length;
            selector = new Selector.ConstantRange(
                double.Parse(minimum.Value, System.Globalization.CultureInfo.InvariantCulture),
                double.Parse(maximum.Value, System.Globalization.CultureInfo.InvariantCulture));
            return true;
        }

        return false;
    }

    /// <summary>
    ///     找 workingPart 内 rightmost Level（X 或 X+ 格式，1-15）。
    ///     1）两侧不能是 ASCII 字母 / 数字 / 点号；2）右边不能是 ".X"（避免吃 Constant 前缀）。
    /// </summary>
    private static bool TryFindRightmostLevelInString(
        string s, out int start, out int length, out Selector? selector)
    {
        start = -1; length = 0; selector = null;
        var matches = System.Text.RegularExpressions.Regex.Matches(s, @"(1[0-5]|[1-9])\+?");
        for (var i = matches.Count - 1; i >= 0; i--)
        {
            var m = matches[i];
            if (m.Length == 0) continue;
            // 不能是 Constant 前缀（紧跟 ".d"），由 IsCompleteNumberToken 的 dot 检查覆盖。
            if (!IsCompleteNumberToken(s, m.Index, m.Length)) continue;
            start = m.Index; length = m.Length;
            selector = new Selector.Level(m.Value);
            return true;
        }
        return false;
    }

    /// <summary>
    ///     match 两侧（前一个 char、后一个 char）都不是 ASCII 字母、数字或点号 —
    ///     即整个数字 token 完整呈现于该匹配位置，没被更长的数字串截断。
    /// </summary>
    private static bool IsCompleteNumberToken(string s, int idx, int len)
    {
        var before = idx > 0 ? s[idx - 1] : '\0';
        var after  = idx + len < s.Length ? s[idx + len] : '\0';
        return !IsAsciiLetterOrDigitOrDot(before) && !IsAsciiLetterOrDigitOrDot(after);
    }

    private static bool IsAsciiLetterOrDigitOrDot(char c)
        => IsAsciiLetter(c) || (c >= '0' && c <= '9') || c == '.';
}
