# 第三方组件与归属声明（Marisa.MaiPlay.Core）

本目录 `Marisa.MaiPlay.Core` 移植自上游项目 **Rvosy/MaiPlay**（https://github.com/Rvosy/MaiPlay ，提交 `4ef328e38ad539f49a5b79998f59cd0ed5e021e3`）的纯算法核心库 `src/MaiPlay.Core`。

- **许可证**：GNU General Public License v3.0（GPL-3.0），完整原文见本目录 [`LICENSE`](./LICENSE)。依据 GPLv3 §13 / AGPLv3 §13 条款，本组件与 MarisaBot 的 AGPL-3.0 协议兼容。
- **零外部依赖移植**：本目录仅包含 `src/MaiPlay.Core` 的纯 C# 核心逻辑（谱面模型、滑条几何与判定、240Hz 回放与物理手序规划器），已移除上游 GUI/音频依赖（Avalonia、SkiaSharp、NAudio、NVorbis 等），并适配为 `.NET 8` (`net8.0`) / C# 12 编译目标，未改动任何核心判定或手序物理模型。

---

## 上游归属与历史溯源（摘自 Rvosy/MaiPlay `THIRD-PARTY-NOTICES.md`）

MaiPlay 包含 MajdataPlay 的派生代码与数据，完整源码按 GPL-3.0 提供，原文见 `LICENSE`。对应源码包包含生成后的区表、路径、多边形；构建不需要 Unity。发布包须保留许可、归属和对应源码。

### 上游包含与兼容性参考

- **Rvosy/MaiPlay**（https://github.com/Rvosy/MaiPlay ），提交 `4ef328e38ad539f49a5b79998f59cd0ed5e021e3`，GPL-3.0。提供核心谱面数据模型、物理运动学模型、240Hz 输入回放与 `HumanPlanner` 手序求解器。
- **TeamMajdata/MajdataPlay** 与其贡献者（https://github.com/TeamMajdata/MajdataPlay ），`dev` 提交 `dc19722d602f099131d93b37091624ad30150ad1`，GPL-3.0。直接复用/适配范围包括 `NoteDrop/NoteLongDrop` 与各 Note 的判定分支、`NoteManager` 输入/消费规则、Touch 邻接/群组、41 个标准 Slide 区表与 Wifi、Slide 区状态转移和时间窗、标准 prefab 采样坐标、`TouchSensorMapper` 多边形与计分规则。移除了 Unity 生命周期、池和渲染依赖，保留所需规则与数据；源文件头保留上游归属和固定提交；原始许可证另存 [`licenses/MajdataPlay-GPL-3.0.txt`](./licenses/MajdataPlay-GPL-3.0.txt)。
- **PaperPig/MaimaiData**（https://github.com/PaperPig/MaimaiData ），提交 `30ca1c3cce9069051d7d3a244b6623c0a650aae4`，Apache-2.0。`RatingCalculator` 参考 `ConvertUtils.achievementToRating` 的分档系数和两个达成率边界，改为 decimal 百分比运算；原始许可证另存 [`licenses/MaimaiData-Apache-2.0.txt`](./licenses/MaimaiData-Apache-2.0.txt)。
- **reflektone-games/SimaiSharp**，MIT。上游仅用于独立对照谱面计数和时间，未作为运行依赖，也未复制其源码。
- **AstroDX** 历史 core-dump `4cfd3a3ca7092fc1c910554677076429d6051e65`：上游仅作行为对照，没有复制其源码。
