#pragma warning disable CS8618

namespace Marisa.Configuration;

public class MaiMaiConfiguration
{
    public string ResourcePath { get; set; }
    public string TempPath { get; set; }
    public string BeatMapPath { get; set; }

    public MaiMaiSecret Secret { get; set; }

    /// <summary>
    ///     舞萌 DX CiRCLE（2026/12/16）起 AP / AP+ 单曲 Rating +1 开关。
    ///     默认 false 保持现行评级公式不变；切换时在 config.yaml 的 maimai 节点配置 enableApRatingBonus: true 即可生效。
    /// </summary>
    public bool EnableApRatingBonus { get; set; } = false;

    /// <summary>
    ///     舞萌 DX 2027（CiRCLE，2026/12/16）起 B15 改为双版本池（舞萌DX 2026 / PRiSM PLUS + 舞萌DX 2027 / CiRCLE）。
    ///     开启后即使上游 music_data 尚未同步 PRiSM PLUS 的 is_new 标记，本地也确保双版本均计入 B15。
    /// </summary>
    public bool EnableDualVersionB15 { get; set; } = false;
}
