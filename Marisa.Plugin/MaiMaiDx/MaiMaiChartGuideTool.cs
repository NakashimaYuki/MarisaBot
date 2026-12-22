using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Marisa.Plugin.Shared.MaiMaiDx;
using Marisa.Plugin.Shared.Util;
using Marisa.Plugin.Shared.Util.SongDb;
using Newtonsoft.Json.Linq;
using NLog;

namespace Marisa.Plugin.MaiMaiDx;

public sealed record MaiMaiChartGuideOutcome(
    string? ImageBase64,
    string Title,
    int PanelCount,
    int NoteCount,
    int SlideCount,
    string? ErrorMessage = null,
    string? SongTitle = null,
    string? SongId = null,
    string? Difficulty = null,
    string? Level = null,
    string? ChartType = null,
    double? Bpm = null,
    string? StructuredSummary = null,
    CompiledChartGuideState? CompiledState = null,
    MaiMaiChartGuideSpec? Spec = null)
{
    public bool Succeeded => !string.IsNullOrWhiteSpace(ImageBase64);
}

public sealed class MaiMaiChartGuideCapture
{
    public MaiMaiChartGuideOutcome? Outcome { get; set; }
    public bool Triggered => Outcome is not null;
    public bool Succeeded => Outcome?.Succeeded == true;
}

/// <summary>
///     LLM Function Calling tool (<c>render_maimai_chart_guide</c>) that turns a compact,
///     ThinkingMode.Low-friendly JSON spec into a 2x high-DPI maimai DX tactical chart guide PNG.
/// </summary>
public static partial class MaiMaiChartGuideTool
{
    public const string ToolName = "render_maimai_chart_guide";
    public const int MaxPanels = 4;
    public const int MaxStepsPerPanel = 24;
    public const int MaxSlidesPerPanel = 12;
    public const int MaxTimelineItems = 8;
    public const int MaxTips = 3;
    private const long MaxCoverFileBytes = 2 * 1024 * 1024;

    private static readonly Logger Logger = LogManager.GetCurrentClassLogger();

    private static readonly JObject ParametersSchema = JObject.Parse("""
    {
      "type": "OBJECT",
      "properties": {
        "song_id": { "type": "INTEGER", "description": "曲目数字ID（如 746、11101、834；编译器模式直接从本地 .ma2 真谱求解 240Hz 手序）" },
        "query": { "type": "STRING", "description": "曲名或社区别名（未知 song_id 时填写，如 larva、大风车、白潘、solips）" },
        "level_index": { "type": "INTEGER", "description": "难度索引：0=Basic, 1=Advanced, 2=Expert, 3=Master(默认), 4=Re:Master" },
        "passage": { "type": "STRING", "description": "段落位置：时间点/区间（如 1:18、1:18-1:26）、小节（如 m40-m48）或特征词（尾杀、高潮、转圈、星星、防蹭、绝赞、交互、纵连）" },
        "title": { "type": "STRING", "description": "可选卡片主标题（机厅大白话，省略则自动生成；勿重复难度定数）" },
        "tips": {
          "type": "ARRAY",
          "description": "可选 1~3 句机厅大白话要点提醒（省略则不附额外提示）",
          "items": { "type": "STRING" }
        },
        "hand_overrides": {
          "type": "ARRAY",
          "description": "可选手序微调，每项写 \"目标=手部\"，如 \"p2:s1=L\"、\"p2:s1-s4=R\"、\"#5=L\"、\"panel:2=flip\"、\"all:flip\"（手部填 L/R/B/flip/空）",
          "items": { "type": "STRING" }
        },
        "panel_splits": {
          "type": "ARRAY",
          "description": "可选自定义分盘切点（1起全局音符序号，如 [8, 16]）",
          "items": { "type": "INTEGER" }
        },
        "refine_quoted": { "type": "BOOLEAN", "description": "用户引用了已有手序图要求改手/反手/调分盘或补提示时设 true（保留原段全部真谱音符，仅应用微调）" },
        "reset_overrides": { "type": "BOOLEAN", "description": "配合 refine_quoted 使用：true 恢复 240Hz 初始求解手序" }
      }
    }
    """);

    public static GeminiFunctionTool CreateTool(
        SongDb<MaiMaiSong> songDb,
        Func<Ma2ChartCatalog> chartCatalogProvider,
        MaiMaiChartGuideCapture capture,
        Func<string, int, double, Task<string>>? renderHtmlPngAsync = null,
        BotCardSnapshot? quotedCardSnapshot = null,
        Ma2SolveOptions? solveOptions = null)
    {
        ArgumentNullException.ThrowIfNull(songDb);
        ArgumentNullException.ThrowIfNull(chartCatalogProvider);
        ArgumentNullException.ThrowIfNull(capture);

        var renderer = renderHtmlPngAsync ?? WebApi.RenderHtmlPngBase64;

        return new GeminiFunctionTool(
            ToolName,
            "编译器直出高清舞萌DX手序配图（单轮最多1张）。主路径直接传 song_id/query + level_index + passage（如 1:18、1:18-1:26、尾杀、转圈、绝赞、防蹭、高潮），本地直读 .ma2 真谱并用 240Hz 物理求解器自动计算 L/R 手序、智能分盘并渲染高清图。用户引用已有手序图要求改手/反手/调分盘时设 refine_quoted=true 并传 hand_overrides/panel_splits/tips，保留全部真谱音符生成新图。拿到返回的 panels 步序、手序与验证状态后，严格按返回事实写 2~3 句机厅大白话要点，严禁编造未出现的键位/手法，严禁AI套话，严禁使用 generate_image 画谱面。",
            ParametersSchema,
            async (args, ct) =>
            {
                if (capture.Succeeded && capture.Outcome is { } existing)
                {
                    return new JObject
                    {
                        ["rendered"] = true,
                        ["alreadyRendered"] = true,
                        ["panelCount"] = existing.PanelCount,
                        ["noteCount"] = existing.NoteCount,
                        ["slideCount"] = existing.SlideCount,
                        ["nextStep"] = "本轮配图已生成并将随你的文字一并发送给玩家，请勿重复调用，直接用2到3句机厅大白话讲清最容易打错的要点即可。"
                    };
                }

                args ??= new JObject();

                try
                {
                    var hasManualPanels = HasExplicitManualPanels(args);
                    var refineQuotedFlag = GetBool(args, "refine_quoted", "refineQuoted");
                    var explicitTitle = GetString(args, "title", "heading");
                    var explicitSubtitle = GetString(args, "subtitle", "sub_title");
                    var tipsToken = args["tips"] ?? args["takeaways"];
                    var hasTips = tipsToken is not null && tipsToken.Type != JTokenType.Null;
                    var parsedTips = hasTips ? ParseTips(tipsToken) : null;
                    var handOverrides = ParseHandOverrides(args["hand_overrides"] ?? args["handOverrides"] ?? args["overrides"]);
                    var flipPanels = ParseIntList(args["flip_panels"] ?? args["flipPanels"]);
                    var panelSplits = ParseIntList(args["panel_splits"] ?? args["panelSplits"]);
                    var resetOverrides = GetBool(args, "reset_overrides", "resetOverrides") ?? false;
                    var passage = GetString(args, "passage", "section", "section_selector", "range", "time", "pattern", "keyword");
                    var requestedSongId = GetLong(args, "song_id", "songId", "id");
                    var query = GetString(args, "query", "song", "song_name", "songName", "song_title", "songTitle");

                    var hasQuotedGuidePayload = quotedCardSnapshot?.Kind == BotCardKind.MaiMaiChartGuide
                                                && quotedCardSnapshot.Payload is CompiledChartGuideState or MaiMaiChartGuideSpec;
                    var hasRefinementModifiers = handOverrides.Count > 0 || flipPanels.Count > 0 || panelSplits.Count > 0 || resetOverrides || hasTips;

                    var shouldRefineQuoted = refineQuotedFlag == true
                        || (refineQuotedFlag is null
                            && !hasManualPanels
                            && hasQuotedGuidePayload
                            && hasRefinementModifiers
                            && string.IsNullOrWhiteSpace(passage)
                            && !requestedSongId.HasValue
                            && string.IsNullOrWhiteSpace(query));

                    // Path 1: Quoted-card local refinement (zero note loss)
                    if (shouldRefineQuoted)
                    {
                        if (quotedCardSnapshot?.Payload is CompiledChartGuideState prevState)
                        {
                            var refineReq = new MaiMaiChartGuideRefineRequest
                            {
                                Title = explicitTitle,
                                Subtitle = explicitSubtitle,
                                Tips = parsedTips,
                                HandOverrides = handOverrides.Count > 0 ? handOverrides : null,
                                FlipPanels = flipPanels.Count > 0 ? flipPanels : null,
                                PanelSplits = panelSplits.Count > 0 ? panelSplits : null,
                                ResetOverrides = resetOverrides
                            };

                            var refined = MaiMaiChartGuideCompiler.Refine(prevState, refineReq);
                            return await RenderAndCaptureCompiledAsync(refined, mode: "refined_quoted", capture, renderer, ct);
                        }

                        if (quotedCardSnapshot?.Payload is MaiMaiChartGuideSpec prevSpec)
                        {
                            var refinedSpec = RefineLegacySpec(
                                prevSpec,
                                explicitTitle,
                                explicitSubtitle,
                                parsedTips,
                                handOverrides,
                                flipPanels);
                            return await RenderAndCaptureManualAsync(refinedSpec, capture, renderer, ct, mode: "refined_quoted_legacy");
                        }

                        // No quoted guide payload: if caller also provided song_id/query, fall through to fresh compile.
                        if (!requestedSongId.HasValue && string.IsNullOrWhiteSpace(query) && !hasManualPanels)
                        {
                            return new JObject
                            {
                                ["rendered"] = false,
                                ["error"] = "当前没有可微调的引用手序图卡片，请提供 song_id/query 与 passage 重新生成。"
                            };
                        }
                    }

                    // Path 2: Legacy manual `panels` / `steps` / `slides` backward compatibility
                    if (hasManualPanels)
                    {
                        var parsed = ParseAndEnrichSpec(args, songDb, chartCatalogProvider, out var spec, out var error);
                        if (!parsed || spec is null)
                        {
                            return new JObject
                            {
                                ["rendered"] = false,
                                ["error"] = error ?? "配图参数解析失败，请检查 panels/steps/slides 后重试。"
                            };
                        }

                        return await RenderAndCaptureManualAsync(spec, capture, renderer, ct, mode: "manual");
                    }

                    // Path 3: Primary Stage 4 Compiler-First Mode (.ma2 -> 240Hz MaiPlay.Core -> Spec)
                    var requestedLevelIdx = GetInt(args, "level_index", "levelIndex", "diff_index", "diffIndex");
                    var requestedDiffText = GetString(args, "difficulty", "diff");
                    if (!requestedLevelIdx.HasValue && !string.IsNullOrWhiteSpace(requestedDiffText))
                    {
                        requestedLevelIdx = ParseDifficultyIndex(requestedDiffText);
                    }

                    // Follow-up passage switch while quoting a compiled chart guide (e.g. "那尾杀呢")
                    if (!requestedSongId.HasValue
                        && string.IsNullOrWhiteSpace(query)
                        && quotedCardSnapshot?.Payload is CompiledChartGuideState prevFollowup
                        && !string.IsNullOrWhiteSpace(prevFollowup.SongId)
                        && long.TryParse(prevFollowup.SongId, NumberStyles.Integer, CultureInfo.InvariantCulture, out var inheritedId))
                    {
                        requestedSongId = inheritedId;
                        requestedLevelIdx ??= prevFollowup.LevelIndex;
                    }

                    var (cnSong, mSong, resolvedId, inferredDiff) = ResolveSong(requestedSongId, query, songDb, chartCatalogProvider);
                    if (!resolvedId.HasValue)
                    {
                        return new JObject
                        {
                            ["rendered"] = false,
                            ["error"] = "请提供有效的曲目 song_id 或曲名/别名 query（以及可选 passage 如 1:18 或 尾杀），或引用已有手序图设置 refine_quoted=true。"
                        };
                    }

                    var effectiveLevelIdx = ResolveLevelIndex(requestedLevelIdx, inferredDiff, cnSong, mSong) ?? 3;
                    var explicitLevelRequested = requestedLevelIdx.HasValue || inferredDiff.HasValue;

                    Ma2ParsedChart? parsedChart = null;
                    Ma2ManifestSong? loadedManifestSong = mSong;
                    Ma2ManifestChart? loadedManifestChart = null;
                    Ma2ChartCatalog? catalog = null;
                    try
                    {
                        catalog = chartCatalogProvider();
                    }
                    catch (Exception ex)
                    {
                        Logger.Warn(ex, "Failed to resolve Ma2ChartCatalog for compiler-first chart guide");
                    }

                    if (catalog is { IsAvailable: true })
                    {
                        parsedChart = Ma2ToMaiPlayAdapter.TryLoadChart(
                            catalog,
                            resolvedId.Value,
                            effectiveLevelIdx,
                            out var foundSong,
                            out var foundChart);

                        if (parsedChart is null && !explicitLevelRequested && catalog.SongsById.TryGetValue(resolvedId.Value, out var manifestEntry))
                        {
                            var fallbackDiff = manifestEntry.Charts
                                .Where(c => c.IsEnable && !string.IsNullOrWhiteSpace(c.File))
                                .OrderByDescending(c => c.DiffIdx == 3)
                                .ThenByDescending(c => c.DiffIdx)
                                .FirstOrDefault();
                            if (fallbackDiff is not null)
                            {
                                effectiveLevelIdx = fallbackDiff.DiffIdx;
                                parsedChart = Ma2ToMaiPlayAdapter.TryLoadChart(
                                    catalog,
                                    resolvedId.Value,
                                    effectiveLevelIdx,
                                    out foundSong,
                                    out foundChart);
                            }
                        }

                        if (foundSong is not null) loadedManifestSong = foundSong;
                        loadedManifestChart = foundChart;
                    }

                    var songTitle = cnSong?.Title ?? loadedManifestSong?.Title ?? GetString(args, "song_title", "songTitle");
                    var difficulty = !string.IsNullOrWhiteSpace(requestedDiffText)
                        ? NormalizeDifficultyLabel(requestedDiffText)
                        : DifficultyLabel(effectiveLevelIdx);

                    if (parsedChart is null)
                    {
                        var missing = new JObject
                        {
                            ["rendered"] = false,
                            ["hasLocalMa2"] = false,
                            ["songId"] = resolvedId.Value.ToString(CultureInfo.InvariantCulture),
                            ["difficulty"] = difficulty,
                            ["error"] = $"本地未找到 {songTitle ?? $"ID:{resolvedId.Value}"} ({difficulty}) 的 .ma2 真谱文件，无法自动编译求解，请改用简洁文字说明要点。"
                        };
                        if (!string.IsNullOrWhiteSpace(songTitle)) missing["songTitle"] = songTitle;
                        return missing;
                    }

                    var chartType = GetString(args, "chart_type", "chartType", "type");
                    if (string.IsNullOrWhiteSpace(chartType))
                    {
                        chartType = cnSong?.Type ?? (resolvedId.Value is >= 10000 and < 100000 ? "DX" : "SD");
                    }

                    var levelText = GetString(args, "level", "ds", "constant");
                    if (string.IsNullOrWhiteSpace(levelText))
                    {
                        levelText = ResolveLevelDisplay(cnSong, loadedManifestSong, effectiveLevelIdx);
                    }
                    if (string.IsNullOrWhiteSpace(levelText) && loadedManifestChart is { Level: > 0 })
                    {
                        levelText = $"{loadedManifestChart.Level}.{loadedManifestChart.LevelDecimal}";
                    }

                    var bpm = GetDouble(args, "bpm");
                    if (!bpm.HasValue || bpm.Value <= 0)
                    {
                        bpm = ResolveBpm(cnSong, resolvedId.Value, effectiveLevelIdx, chartCatalogProvider);
                    }

                    var compileReq = new MaiMaiChartGuideCompileRequest
                    {
                        ParsedChart = parsedChart,
                        SongId = resolvedId.Value,
                        SongTitle = songTitle,
                        LevelIndex = effectiveLevelIdx,
                        Difficulty = difficulty,
                        Level = levelText,
                        ChartType = chartType,
                        Bpm = bpm,
                        CoverPath = GetString(args, "cover_path", "coverPath"),
                        PassageSelector = passage,
                        Title = explicitTitle,
                        Subtitle = explicitSubtitle,
                        Tips = parsedTips,
                        HandOverrides = handOverrides.Count > 0 ? handOverrides : null,
                        FlipPanels = flipPanels.Count > 0 ? flipPanels : null,
                        PanelSplits = panelSplits.Count > 0 ? panelSplits : null,
                        SolveOptions = solveOptions
                    };

                    var compiled = await MaiMaiChartGuideCompiler.CompileAsync(compileReq, ct);
                    return await RenderAndCaptureCompiledAsync(compiled, mode: "compiled_ma2", capture, renderer, ct);
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    Logger.Warn(ex, "render_maimai_chart_guide failed");
                    return new JObject
                    {
                        ["rendered"] = false,
                        ["error"] = $"图解渲染异常（{ex.GetType().Name}: {ex.Message}），请直接用简洁文字向玩家说明要点。"
                    };
                }
            },
            IsTerminal: false);
    }

    private static async Task<JObject> RenderAndCaptureCompiledAsync(
        MaiMaiChartGuideCompileResult compiled,
        string mode,
        MaiMaiChartGuideCapture capture,
        Func<string, int, double, Task<string>> renderer,
        CancellationToken ct)
    {
        var spec = compiled.Spec;
        var coverDataUri = TryResolveCoverDataUri(spec.SongId, spec.CoverPath)
                           ?? MaiMaiChartGuideRenderer.TryLoadCoverDataUri(spec.CoverPath, spec.SongId);
        var (html, width) = MaiMaiChartGuideRenderer.Render(spec, coverDataUri);
        ct.ThrowIfCancellationRequested();

        string? pngBase64;
        try
        {
            pngBase64 = await renderer(html, width, 2.0);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            Logger.Warn(ex, "render_maimai_chart_guide PNG render failed after compile; returning compiled fallback data");
            var fallback = BuildCompiledToolResponse(compiled, mode);
            fallback["rendered"] = false;
            fallback["error"] = $"配图渲染异常（{ex.GetType().Name}: {ex.Message}），但真谱已求解完成，请结合上方真实手序用简洁文字回复玩家。";
            return fallback;
        }

        if (string.IsNullOrWhiteSpace(pngBase64))
        {
            var fallback = BuildCompiledToolResponse(compiled, mode);
            fallback["rendered"] = false;
            fallback["error"] = "配图渲染返回空图片（可能无头浏览器暂不可用），但真谱已求解完成，请结合上方真实手序用简洁文字回复玩家。";
            return fallback;
        }

        capture.Outcome = new MaiMaiChartGuideOutcome(
            pngBase64,
            spec.Title,
            compiled.PanelCount,
            compiled.StepCount,
            compiled.SlideCount,
            SongTitle: spec.SongTitle,
            SongId: spec.SongId,
            Difficulty: spec.Difficulty,
            Level: spec.Level,
            ChartType: spec.ChartType,
            Bpm: spec.Bpm,
            StructuredSummary: compiled.StructuredSummary,
            CompiledState: compiled.State,
            Spec: spec);

        return BuildCompiledToolResponse(compiled, mode);
    }

    private static async Task<JObject> RenderAndCaptureManualAsync(
        MaiMaiChartGuideSpec spec,
        MaiMaiChartGuideCapture capture,
        Func<string, int, double, Task<string>> renderer,
        CancellationToken ct,
        string mode)
    {
        var coverDataUri = TryResolveCoverDataUri(spec.SongId, spec.CoverPath)
                           ?? MaiMaiChartGuideRenderer.TryLoadCoverDataUri(spec.CoverPath, spec.SongId);
        var (html, width) = MaiMaiChartGuideRenderer.Render(spec, coverDataUri);
        ct.ThrowIfCancellationRequested();

        var pngBase64 = await renderer(html, width, 2.0);
        if (string.IsNullOrWhiteSpace(pngBase64))
        {
            return new JObject
            {
                ["rendered"] = false,
                ["error"] = "配图渲染返回空图片（可能无头浏览器暂不可用），请改用简洁纯文本直接回答玩家。"
            };
        }

        var panelCount = spec.Panels.Count;
        var noteCount = spec.Panels.Sum(p => p.Steps.Count);
        var slideCount = spec.Panels.Sum(p => p.Slides.Count);
        var structuredSummary = BuildStructuredSummary(spec);

        capture.Outcome = new MaiMaiChartGuideOutcome(
            pngBase64,
            spec.Title,
            panelCount,
            noteCount,
            slideCount,
            SongTitle: spec.SongTitle,
            SongId: spec.SongId,
            Difficulty: spec.Difficulty,
            Level: spec.Level,
            ChartType: spec.ChartType,
            Bpm: spec.Bpm,
            StructuredSummary: structuredSummary,
            Spec: spec);

        var result = new JObject
        {
            ["rendered"] = true,
            ["mode"] = mode,
            ["panelCount"] = panelCount,
            ["noteCount"] = noteCount,
            ["slideCount"] = slideCount,
            ["nextStep"] = "配图已生成并将随你的文字一并发送给玩家。请用2到3句像机厅老玩家聊天一样的大白话讲清最关键的手感或防错点，不要用「口诀：」「顺势」「落手」等套话，也不要重复报图中已画出的每个键位。"
        };
        if (!string.IsNullOrWhiteSpace(spec.SongTitle))
        {
            result["songTitle"] = spec.SongTitle;
        }

        return result;
    }

    public static JObject BuildCompiledToolResponse(MaiMaiChartGuideCompileResult compiled, string mode = "compiled_ma2")
    {
        ArgumentNullException.ThrowIfNull(compiled);

        var verification = compiled.ConfidenceTier switch
        {
            Ma2ConfidenceTier.Verified240Hz => "240Hz验证通过",
            Ma2ConfidenceTier.PartialWithGaps => "局部留白",
            _ => "无损真谱时间轴"
        };

        var slices = MaiMaiChartGuideCompiler.SliceIntoSemanticPanels(
            compiled.State.Notes,
            compiled.State.AppliedPanelSplits);

        var panelsArr = new JArray();
        for (var pIdx = 0; pIdx < slices.Count; pIdx++)
        {
            var sl = slices[pIdx];
            var specPanel = pIdx < compiled.Spec.Panels.Count ? compiled.Spec.Panels[pIdx] : null;
            var stepArr = new JArray();
            for (var sIdx = 0; sIdx < sl.Notes.Count && sIdx < 16; sIdx++)
            {
                var n = sl.Notes[sIdx];
                var hand = string.IsNullOrEmpty(n.EffectiveHand) ? "留白" : n.EffectiveHand;
                var body = n.Kind == "slide"
                    ? (n.SlideNotation ?? $"{n.Key}{n.SlideShape}{n.SlideEndButton}")
                    : $"{n.Key}{(n.IsBreak ? "b" : "")}{(n.IsEx ? "x" : "")}{(n.Kind == "hold" ? "h" : "")}";
                stepArr.Add($"p{pIdx + 1}:s{sIdx + 1}(#{n.GlobalIndex})={body}[{hand}]");
            }
            if (sl.Notes.Count > 16)
            {
                stepArr.Add($"...(+{sl.Notes.Count - 16})");
            }

            var pObj = new JObject
            {
                ["panel"] = pIdx + 1,
                ["title"] = specPanel?.Title ?? $"第 {pIdx + 1} 盘",
                ["range"] = !string.IsNullOrWhiteSpace(specPanel?.Badge)
                    ? specPanel.Badge
                    : (sl.StartMeasure == sl.EndMeasure ? $"m{sl.StartMeasure}" : $"m{sl.StartMeasure}-m{sl.EndMeasure}"),
                ["steps"] = stepArr
            };
            panelsArr.Add(pObj);
        }

        var result = new JObject
        {
            ["rendered"] = true,
            ["mode"] = mode,
            ["title"] = compiled.Spec.Title,
            ["verification"] = verification,
            ["confidenceTier"] = compiled.ConfidenceTier.ToString(),
            ["solverBadge"] = compiled.SolverBadge,
            ["gapCount"] = compiled.GapCount,
            ["panelCount"] = compiled.PanelCount,
            ["noteCount"] = compiled.State.Notes.Count,
            ["stepCount"] = compiled.StepCount,
            ["slideCount"] = compiled.SlideCount,
            ["techniqueTags"] = new JArray(compiled.TechniqueTags),
            ["panels"] = panelsArr,
            ["nextStep"] = "高清手序图将自动随你的回复一起发出。请严格依据上面 panels 的真实键位、L/R 手序和 techniqueTags，用 2~3 句机厅老玩家大白话讲清最容易打错的要点，严禁编造未出现的键位或手法，也不要使用AI套话。"
        };

        if (!string.IsNullOrWhiteSpace(compiled.Spec.SongTitle)) result["songTitle"] = compiled.Spec.SongTitle;
        if (!string.IsNullOrWhiteSpace(compiled.Spec.SongId)) result["songId"] = compiled.Spec.SongId;
        if (!string.IsNullOrWhiteSpace(compiled.Spec.Difficulty)) result["difficulty"] = compiled.Spec.Difficulty;
        if (!string.IsNullOrWhiteSpace(compiled.Spec.Level)) result["level"] = compiled.Spec.Level;
        if (compiled.Spec.Bpm is > 0) result["bpm"] = compiled.Spec.Bpm.Value;
        if (!string.IsNullOrWhiteSpace(compiled.State.PassageRange)) result["passageRange"] = compiled.State.PassageRange;

        if (compiled.ConfidenceTier == Ma2ConfidenceTier.LosslessTimelineOnly)
        {
            result["honestyNote"] = "该段物理冲突极高或求解超时，已诚实降级为无损真谱时间轴（不强标左右手），请如实告知玩家并提醒可按自身习惯拆手或引用此图微调。";
        }
        else if (compiled.GapCount > 0)
        {
            result["honestyNote"] = $"有 {compiled.GapCount} 个音符因物理冲突已诚实留白，请提醒玩家该处可按自身习惯拆手或引用此图改手。";
        }

        return result;
    }

    private static bool HasExplicitManualPanels(JObject? args)
    {
        if (args is null) return false;
        return GetArray(args, "panels", "discs", "boards", "charts") is { Count: > 0 }
               || GetArray(args, "steps", "notes", "buttons") is { Count: > 0 }
               || GetArray(args, "slides", "stars") is { Count: > 0 };
    }

    public static Dictionary<string, string> ParseHandOverrides(JToken? token)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (token is null || token.Type == JTokenType.Null) return result;

        if (token is JObject obj)
        {
            foreach (var prop in obj.Properties())
            {
                if (string.IsNullOrWhiteSpace(prop.Name)) continue;
                var val = prop.Value.Type == JTokenType.Null ? "" : prop.Value.ToString().Trim();
                result[prop.Name.Trim()] = val;
            }
            return result;
        }

        if (token is JArray arr)
        {
            foreach (var item in arr)
            {
                if (item is JObject itemObj)
                {
                    var key = GetString(itemObj, "target", "key", "step", "id", "panel");
                    if (string.IsNullOrWhiteSpace(key)) continue;
                    var val = GetString(itemObj, "hand", "value", "side", "action") ?? "";
                    result[key] = val;
                }
                else if (item.Type == JTokenType.String)
                {
                    ParseOverrideEntryString(item.Value<string>(), result);
                }
            }
            return result;
        }

        if (token.Type == JTokenType.String)
        {
            var raw = token.Value<string>()?.Trim();
            if (string.IsNullOrWhiteSpace(raw)) return result;

            if ((raw.StartsWith('{') && raw.EndsWith('}')) || (raw.StartsWith('[') && raw.EndsWith(']')))
            {
                try
                {
                    return ParseHandOverrides(JToken.Parse(raw));
                }
                catch
                {
                    // Fall through to delimiter parsing
                }
            }

            foreach (var part in raw.Split([',', ';', '；', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                ParseOverrideEntryString(part, result);
            }
        }

        return result;
    }

    private static void ParseOverrideEntryString(string? raw, Dictionary<string, string> target)
    {
        if (string.IsNullOrWhiteSpace(raw)) return;
        var s = raw.Trim();

        // Preferred explicit separators: "p2:s1=L", "panel:2->flip", "p2:s1=>R"
        foreach (var sep in new[] { "=>", "->", "=" })
        {
            var idx = s.IndexOf(sep, StringComparison.Ordinal);
            if (idx > 0)
            {
                var k = s[..idx].Trim();
                var v = s[(idx + sep.Length)..].Trim();
                if (!string.IsNullOrEmpty(k)) target[k] = v;
                return;
            }
        }

        // Shorthand flip token like "all:flip", "panel:2:flip", "p2:flip"
        if (s.EndsWith(":flip", StringComparison.OrdinalIgnoreCase)
            || s.EndsWith(":swap", StringComparison.OrdinalIgnoreCase)
            || s.EndsWith(":mirror", StringComparison.OrdinalIgnoreCase)
            || s.Equals("all:flip", StringComparison.OrdinalIgnoreCase))
        {
            target[s] = "flip";
            return;
        }

        // Trailing colon value like "p2:s1:L" or "panel:2:R"
        var lastColon = s.LastIndexOf(':');
        if (lastColon > 0 && lastColon < s.Length - 1)
        {
            var k = s[..lastColon].Trim();
            var v = s[(lastColon + 1)..].Trim();
            if (!string.IsNullOrEmpty(k))
            {
                target[k] = v;
            }
        }
    }

    private static List<int> ParseIntList(JToken? token)
    {
        var list = new List<int>();
        if (token is null || token.Type == JTokenType.Null) return list;

        if (token is JArray arr)
        {
            foreach (var item in arr)
            {
                if (item.Type == JTokenType.Integer)
                {
                    list.Add(item.Value<int>());
                }
                else if (item.Type == JTokenType.String
                         && int.TryParse(item.Value<string>()?.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var n))
                {
                    list.Add(n);
                }
            }
        }
        else if (token.Type == JTokenType.Integer)
        {
            list.Add(token.Value<int>());
        }
        else if (token.Type == JTokenType.String)
        {
            var raw = token.Value<string>() ?? "";
            foreach (var part in raw.Split([',', ';', ' ', '，'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                if (int.TryParse(part, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n))
                {
                    list.Add(n);
                }
            }
        }

        return list;
    }

    private static MaiMaiChartGuideSpec RefineLegacySpec(
        MaiMaiChartGuideSpec source,
        string? title,
        string? subtitle,
        List<string>? tips,
        Dictionary<string, string> handOverrides,
        List<int> flipPanels)
    {
        var clone = new MaiMaiChartGuideSpec
        {
            Title = !string.IsNullOrWhiteSpace(title) ? ClampText(title.Trim(), 60) : source.Title,
            Subtitle = subtitle is not null
                ? (string.IsNullOrWhiteSpace(subtitle) ? null : ClampText(subtitle.Trim(), 72))
                : source.Subtitle,
            SongTitle = source.SongTitle,
            SongId = source.SongId,
            Difficulty = source.Difficulty,
            LevelIndex = source.LevelIndex,
            Level = source.Level,
            ChartType = source.ChartType,
            Bpm = source.Bpm,
            CoverPath = source.CoverPath,
            SolverBadge = source.SolverBadge,
            TechniqueTags = source.TechniqueTags?.ToList(),
            Timeline = source.Timeline,
            Tips = tips is not null ? tips.Take(MaxTips).ToList() : source.Tips.ToList(),
            Panels = source.Panels.Select(p => new MaiMaiChartGuidePanel
            {
                Title = p.Title,
                Subtitle = p.Subtitle,
                Badge = p.Badge,
                Caption = p.Caption,
                ShowHandPaths = p.ShowHandPaths,
                ShowTouchGrid = p.ShowTouchGrid,
                Steps = p.Steps.Select(s => new MaiMaiChartGuideStep
                {
                    Key = s.Key,
                    Order = s.Order,
                    Hand = s.Hand,
                    Kind = s.Kind,
                    Label = s.Label,
                    Beat = s.Beat,
                    Highlight = s.Highlight,
                    IsBreak = s.IsBreak,
                    IsEx = s.IsEx
                }).ToList(),
                Slides = p.Slides.Select(sl => new MaiMaiChartGuideSlide
                {
                    Notation = sl.Notation,
                    StartKey = sl.StartKey,
                    EndKey = sl.EndKey,
                    Shape = sl.Shape,
                    MidKey = sl.MidKey,
                    Hand = sl.Hand,
                    Timing = sl.Timing,
                    Label = sl.Label,
                    Order = sl.Order,
                    IsEach = sl.IsEach,
                    IsBreak = sl.IsBreak,
                    IsEx = sl.IsEx,
                    HideStarHead = sl.HideStarHead
                }).ToList()
            }).ToList()
        };

        static string FlipHand(string h) => h switch { "L" => "R", "R" => "L", _ => h };
        static void FlipPanel(MaiMaiChartGuidePanel p)
        {
            foreach (var st in p.Steps) st.Hand = FlipHand(st.Hand);
            foreach (var sl in p.Slides) sl.Hand = FlipHand(sl.Hand);
        }

        foreach (var pNum in flipPanels)
        {
            if (pNum >= 1 && pNum <= clone.Panels.Count) FlipPanel(clone.Panels[pNum - 1]);
        }

        foreach (var (rawKey, rawVal) in handOverrides)
        {
            var k = rawKey.Trim().ToLowerInvariant();
            var v = rawVal.Trim().ToLowerInvariant();
            var isFlip = v is "flip" or "swap" or "invert" or "mirror" or "镜像" or "互换" or "反手";

            if (k is "all:flip" || (k == "all" && isFlip))
            {
                foreach (var p in clone.Panels) FlipPanel(p);
                continue;
            }

            if (k.StartsWith("panel:", StringComparison.Ordinal) || (k.StartsWith('p') && !k.Contains('s')))
            {
                var digits = new string(k.Where(char.IsDigit).ToArray());
                if (int.TryParse(digits, out var pNum) && pNum >= 1 && pNum <= clone.Panels.Count)
                {
                    var panel = clone.Panels[pNum - 1];
                    if (isFlip || k.EndsWith(":flip", StringComparison.Ordinal))
                    {
                        FlipPanel(panel);
                    }
                    else
                    {
                        var h = NormalizeHand(rawVal);
                        foreach (var st in panel.Steps) st.Hand = h;
                        foreach (var sl in panel.Slides) sl.Hand = h;
                    }
                }
                continue;
            }

            var psMatch = LegacyPanelStepRegex().Match(k);
            if (psMatch.Success
                && int.TryParse(psMatch.Groups[1].Value, out var pn)
                && int.TryParse(psMatch.Groups[2].Value, out var sn)
                && pn >= 1 && pn <= clone.Panels.Count)
            {
                var panel = clone.Panels[pn - 1];
                if (sn >= 1 && sn <= panel.Steps.Count)
                {
                    panel.Steps[sn - 1].Hand = isFlip ? FlipHand(panel.Steps[sn - 1].Hand) : NormalizeHand(rawVal);
                }
            }
        }

        return clone;
    }

    public static string BuildStructuredSummary(MaiMaiChartGuideSpec spec)
    {
        ArgumentNullException.ThrowIfNull(spec);

        var sb = new StringBuilder(512);
        sb.Append("标题: ").Append(spec.Title);
        if (!string.IsNullOrWhiteSpace(spec.Subtitle))
        {
            sb.Append(" | 副标题: ").Append(spec.Subtitle);
        }

        var metaParts = new List<string>();
        if (!string.IsNullOrWhiteSpace(spec.SongTitle)) metaParts.Add($"曲目: {spec.SongTitle}");
        if (!string.IsNullOrWhiteSpace(spec.SongId)) metaParts.Add($"ID:{spec.SongId}");
        if (!string.IsNullOrWhiteSpace(spec.ChartType)) metaParts.Add(spec.ChartType);
        if (!string.IsNullOrWhiteSpace(spec.Difficulty)) metaParts.Add(spec.Difficulty);
        if (!string.IsNullOrWhiteSpace(spec.Level)) metaParts.Add($"定数/等级:{spec.Level}");
        if (spec.Bpm is > 0) metaParts.Add($"BPM:{spec.Bpm:0.#}");
        if (metaParts.Count > 0)
        {
            sb.AppendLine().Append(string.Join(" | ", metaParts));
        }

        var noteCount = spec.Panels.Sum(p => p.Steps.Count);
        var slideCount = spec.Panels.Sum(p => p.Slides.Count);
        sb.AppendLine().Append($"共 {spec.Panels.Count} 盘, 音符步数 {noteCount}, 滑条 {slideCount}");

        for (var i = 0; i < spec.Panels.Count; i++)
        {
            var p = spec.Panels[i];
            sb.AppendLine().Append($"盘{i + 1}[{p.Title}");
            if (!string.IsNullOrWhiteSpace(p.Badge)) sb.Append($"/{p.Badge}");
            sb.Append("]: ");

            var parts = new List<string>();
            if (p.Steps.Count > 0)
            {
                var stepSummary = string.Join(",", p.Steps.Take(16).Select(s =>
                {
                    var hand = s.Hand is "L" or "R" or "B" ? $"({s.Hand})" : "";
                    var ord = s.Order.HasValue ? $"#{s.Order}" : "";
                    var kindTag = s.Kind is "tap" ? "" : $"/{s.Kind}";
                    return $"{ord}{s.Key}{hand}{kindTag}";
                }));
                if (p.Steps.Count > 16) stepSummary += $"...(+{p.Steps.Count - 16})";
                parts.Add($"步序={stepSummary}");
            }

            if (p.Slides.Count > 0)
            {
                var slideSummary = string.Join(",", p.Slides.Take(8).Select(sl =>
                {
                    var body = !string.IsNullOrWhiteSpace(sl.Notation)
                        ? sl.Notation
                        : $"{sl.StartKey}{sl.Shape}{sl.EndKey}";
                    var hand = sl.Hand is "L" or "R" or "B" ? $"({sl.Hand})" : "";
                    var timing = !string.IsNullOrWhiteSpace(sl.Timing) ? $"[{sl.Timing}]" : "";
                    return $"{body}{hand}{timing}";
                }));
                if (p.Slides.Count > 8) slideSummary += $"...(+{p.Slides.Count - 8})";
                parts.Add($"滑条={slideSummary}");
            }

            if (!string.IsNullOrWhiteSpace(p.Caption))
            {
                parts.Add($"注:{p.Caption}");
            }

            sb.Append(string.Join(" ; ", parts));
        }

        if (spec.Timeline is { Items.Count: > 0 } tl)
        {
            var tlTitle = string.IsNullOrWhiteSpace(tl.Title) ? "时间轴" : tl.Title;
            var tlText = string.Join(" -> ", tl.Items.Take(8).Select(it =>
                string.IsNullOrWhiteSpace(it.Detail) ? $"{it.Time}:{it.Label}" : $"{it.Time}:{it.Label}({it.Detail})"));
            sb.AppendLine().Append($"{tlTitle}: {tlText}");
        }

        if (spec.Tips.Count > 0)
        {
            sb.AppendLine().Append("要点: ").Append(string.Join("；", spec.Tips.Take(MaxTips)));
        }

        return BotCardSnapshotStore.TruncateSummary(sb.ToString(), 3000);
    }

    public static BotCardSnapshot BuildCardSnapshot(
        MaiMaiChartGuideOutcome guide,
        long? requesterQq,
        string? requesterName,
        DateTimeOffset capturedAtUtc)
    {
        ArgumentNullException.ThrowIfNull(guide);

        var summary = !string.IsNullOrWhiteSpace(guide.StructuredSummary)
            ? guide.StructuredSummary
            : $"手序图: {guide.Title} | 曲目: {guide.SongTitle ?? "未知"} | 难度: {guide.Difficulty ?? "未知"} | 面板 {guide.PanelCount}, 步数 {guide.NoteCount}, 滑条 {guide.SlideCount}";

        var extra = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["panelCount"] = guide.PanelCount.ToString(CultureInfo.InvariantCulture),
            ["noteCount"] = guide.NoteCount.ToString(CultureInfo.InvariantCulture),
            ["slideCount"] = guide.SlideCount.ToString(CultureInfo.InvariantCulture)
        };
        if (!string.IsNullOrWhiteSpace(guide.SongTitle)) extra["songTitle"] = guide.SongTitle;
        if (!string.IsNullOrWhiteSpace(guide.SongId)) extra["songId"] = guide.SongId;
        if (!string.IsNullOrWhiteSpace(guide.Difficulty)) extra["difficulty"] = guide.Difficulty;
        if (!string.IsNullOrWhiteSpace(guide.Level)) extra["level"] = guide.Level;
        if (guide.CompiledState is not null)
        {
            extra["confidenceTier"] = guide.CompiledState.ConfidenceTier.ToString();
            extra["solverBadge"] = guide.CompiledState.SolverBadge;
            if (!string.IsNullOrWhiteSpace(guide.CompiledState.PassageRange))
            {
                extra["passageRange"] = guide.CompiledState.PassageRange;
            }
        }

        return new BotCardSnapshot(
            Kind: BotCardKind.MaiMaiChartGuide,
            Game: "maimai",
            OwnerQq: requesterQq is > 0 ? requesterQq : null,
            OwnerName: string.IsNullOrWhiteSpace(requesterName) ? "群友" : requesterName,
            Title: guide.Title,
            StructuredSummary: summary,
            CapturedAtUtc: capturedAtUtc.ToUniversalTime(),
            ExtraData: extra,
            Payload: (object?)guide.CompiledState ?? guide.Spec);
    }

    public static bool ParseAndEnrichSpec(
        JObject? args,
        SongDb<MaiMaiSong>? songDb,
        Func<Ma2ChartCatalog>? chartCatalogProvider,
        out MaiMaiChartGuideSpec? spec,
        out string? error)
    {
        spec = null;
        error = null;

        if (args is null)
        {
            error = "参数对象为空，请提供 title 与 panels。";
            return false;
        }

        // 1. Resolve panels (tolerant aliases + single-panel fallback when top-level steps/slides are provided)
        var rawPanels = GetArray(args, "panels", "discs", "boards", "charts");
        var panels = new List<MaiMaiChartGuidePanel>();

        if (rawPanels is { Count: > 0 })
        {
            foreach (var token in rawPanels.Take(MaxPanels))
            {
                if (token is not JObject panelObj) continue;
                var panel = ParsePanel(panelObj, panels.Count + 1);
                if (panel.Steps.Count > 0 || panel.Slides.Count > 0)
                {
                    panels.Add(panel);
                }
            }
        }
        else if (GetArray(args, "steps", "notes", "buttons") is { Count: > 0 }
                 || GetArray(args, "slides", "stars") is { Count: > 0 })
        {
            var single = ParsePanel(args, 1);
            if (single.Steps.Count > 0 || single.Slides.Count > 0)
            {
                panels.Add(single);
            }
        }

        if (panels.Count == 0)
        {
            error = "至少需要提供 1 个包含有效 steps（键位 1..8 或 Touch）或 slides（simai 记法或起终点）的面板（panels）。";
            return false;
        }

        // 2. Song metadata auto-enrichment from SongDb & Ma2ChartCatalog
        var requestedSongId = GetLong(args, "song_id", "songId", "id");
        var query = GetString(args, "query", "song", "song_name", "songName", "song_title", "songTitle");
        var requestedLevelIdx = GetInt(args, "level_index", "levelIndex", "diff_index", "diffIndex");
        var requestedDiffText = GetString(args, "difficulty", "diff");
        if (!requestedLevelIdx.HasValue && !string.IsNullOrWhiteSpace(requestedDiffText))
        {
            requestedLevelIdx = ParseDifficultyIndex(requestedDiffText);
        }

        var (cnSong, mSong, resolvedId, inferredDiff) = ResolveSong(requestedSongId, query, songDb, chartCatalogProvider);
        var effectiveLevelIdx = ResolveLevelIndex(requestedLevelIdx, inferredDiff, cnSong, mSong);

        string? songTitle = cnSong?.Title ?? mSong?.Title ?? GetString(args, "song_title", "songTitle");
        string? chartType = GetString(args, "chart_type", "chartType", "type");
        if (string.IsNullOrWhiteSpace(chartType) && (cnSong is not null || resolvedId.HasValue))
        {
            chartType = cnSong?.Type ?? (resolvedId is >= 10000 and < 100000 ? "DX" : "SD");
        }

        string? difficulty = null;
        if (!string.IsNullOrWhiteSpace(requestedDiffText))
        {
            difficulty = NormalizeDifficultyLabel(requestedDiffText);
        }
        else if (effectiveLevelIdx.HasValue)
        {
            difficulty = DifficultyLabel(effectiveLevelIdx.Value);
        }

        string? levelText = GetString(args, "level", "ds", "constant");
        if (string.IsNullOrWhiteSpace(levelText))
        {
            levelText = ResolveLevelDisplay(cnSong, mSong, effectiveLevelIdx);
        }

        double? bpm = GetDouble(args, "bpm");
        if (!bpm.HasValue || bpm.Value <= 0)
        {
            bpm = ResolveBpm(cnSong, resolvedId, effectiveLevelIdx, chartCatalogProvider);
        }

        var title = GetString(args, "title", "heading");
        if (string.IsNullOrWhiteSpace(title))
        {
            title = !string.IsNullOrWhiteSpace(songTitle)
                ? $"{songTitle} · 配置手序"
                : (!string.IsNullOrWhiteSpace(panels[0].Title) ? panels[0].Title : "舞萌DX 谱面手序");
        }

        var subtitle = GetString(args, "subtitle", "sub_title", "section");
        var coverPath = GetString(args, "cover_path", "coverPath");
        var timeline = ParseTimeline(args["timeline"] ?? args["rhythm_timeline"]);
        var tips = ParseTips(args["tips"] ?? args["takeaways"]);

        var finalSongId = resolvedId ?? requestedSongId;

        spec = new MaiMaiChartGuideSpec
        {
            Title = ClampText(title, 60),
            Subtitle = string.IsNullOrWhiteSpace(subtitle) ? null : ClampText(subtitle, 72),
            SongTitle = string.IsNullOrWhiteSpace(songTitle) ? null : songTitle,
            SongId = finalSongId?.ToString(CultureInfo.InvariantCulture),
            Difficulty = difficulty,
            LevelIndex = effectiveLevelIdx,
            Level = levelText,
            ChartType = chartType,
            Bpm = bpm is > 0 ? Math.Round(bpm.Value, 1) : null,
            CoverPath = coverPath,
            Panels = panels,
            Timeline = timeline,
            Tips = tips
        };

        return true;
    }

    private static MaiMaiChartGuidePanel ParsePanel(JObject obj, int panelNumber)
    {
        var steps = new List<MaiMaiChartGuideStep>();
        var rawSteps = GetArray(obj, "steps", "notes", "buttons");
        if (rawSteps is not null)
        {
            foreach (var token in rawSteps)
            {
                if (steps.Count >= MaxStepsPerPanel) break;
                var step = ParseStep(token);
                if (step is not null) steps.Add(step);
            }
        }

        var slides = new List<MaiMaiChartGuideSlide>();
        var rawSlides = GetArray(obj, "slides", "stars");
        if (rawSlides is not null)
        {
            foreach (var token in rawSlides)
            {
                if (slides.Count >= MaxSlidesPerPanel) break;
                var slide = ParseSlide(token);
                if (slide is not null) slides.Add(slide);
            }
        }

        var hasTouchStep = steps.Any(s => IsTouchKey(s.Key));
        var showTouchGrid = GetBool(obj, "show_touch_grid", "showTouchGrid") ?? hasTouchStep;
        var showHandPaths = GetBool(obj, "show_hand_paths", "showHandPaths", "show_hand_trails", "showHandTrails");

        var title = GetString(obj, "title", "name", "heading");
        if (string.IsNullOrWhiteSpace(title))
        {
            title = $"步骤 {panelNumber}";
        }

        return new MaiMaiChartGuidePanel
        {
            Title = ClampText(title, 44),
            Subtitle = ClampOptionalText(GetString(obj, "subtitle", "sub_title"), 52),
            Badge = ClampOptionalText(GetString(obj, "badge", "tag"), 20),
            Caption = ClampOptionalText(GetString(obj, "caption", "note", "desc"), 64),
            Steps = steps,
            Slides = slides,
            ShowHandPaths = showHandPaths,
            ShowTouchGrid = showTouchGrid
        };
    }

    private static MaiMaiChartGuideStep? ParseStep(JToken token)
    {
        if (token.Type is JTokenType.String or JTokenType.Integer)
        {
            var rawKeyOnly = token.ToString().Trim();
            if (!TryNormalizeStepKey(rawKeyOnly, out var k, out var inferredKind, out var inferredBreak, out var inferredEx))
                return null;

            return new MaiMaiChartGuideStep
            {
                Key = k,
                Hand = "N",
                Kind = inferredKind,
                IsBreak = inferredBreak,
                IsEx = inferredEx
            };
        }

        if (token is not JObject obj) return null;

        var rawKey = GetString(obj, "key", "button", "pos", "sensor");
        if (string.IsNullOrWhiteSpace(rawKey)) return null;

        if (!TryNormalizeStepKey(rawKey, out var normalizedKey, out var autoKind, out var autoBreak, out var autoEx))
            return null;

        var rawKind = GetString(obj, "kind", "type", "note_type", "noteType");
        var kind = NormalizeStepKind(rawKind, normalizedKey, autoKind);

        var isBreak = GetBool(obj, "is_break", "isBreak", "break") ?? (autoBreak || kind is "break" or "break_star");
        var isEx = GetBool(obj, "is_ex", "isEx", "ex") ?? (autoEx || kind == "ex");
        if (isBreak && kind == "tap") kind = "break";
        if (isBreak && kind == "star") kind = "break_star";
        if (isEx && kind == "tap") kind = "ex";

        var hand = NormalizeHand(GetString(obj, "hand", "side"));
        var order = GetInt(obj, "order", "seq", "index", "num");
        if (order is <= 0) order = null;

        var label = ClampOptionalText(GetString(obj, "label", "tag", "text"), 18);
        var beat = ClampOptionalText(GetString(obj, "beat", "time"), 18);
        var highlight = GetBool(obj, "highlight", "emphasis", "accent") ?? false;

        return new MaiMaiChartGuideStep
        {
            Key = normalizedKey,
            Order = order,
            Hand = hand,
            Kind = kind,
            Label = label,
            Beat = beat,
            Highlight = highlight,
            IsBreak = isBreak,
            IsEx = isEx
        };
    }

    private static MaiMaiChartGuideSlide? ParseSlide(JToken token)
    {
        if (token.Type == JTokenType.String)
        {
            var raw = token.ToString().Trim();
            if (string.IsNullOrWhiteSpace(raw)) return null;
            return new MaiMaiChartGuideSlide
            {
                Notation = raw,
                Hand = "N",
                IsBreak = NotationIndicatesBreak(raw),
                IsEx = NotationIndicatesEx(raw)
            };
        }

        if (token is not JObject obj) return null;

        var notation = GetString(obj, "notation", "simai", "expr", "track", "pattern");
        var startKey = ParseButtonKeyInt(obj, "start", "start_key", "startKey", "from");
        var endKey = ParseButtonKeyInt(obj, "end", "end_key", "endKey", "to");
        var midKey = ParseButtonKeyInt(obj, "mid", "mid_key", "midKey", "via");
        var shape = NormalizeSlideShapeAlias(GetString(obj, "shape", "type", "op"));

        if (string.IsNullOrWhiteSpace(notation) && (!startKey.HasValue || !endKey.HasValue))
        {
            return null;
        }

        var hand = NormalizeHand(GetString(obj, "hand", "side"));
        var timing = ClampOptionalText(GetString(obj, "timing", "duration", "duration_label", "durationLabel", "time"), 28);
        var label = ClampOptionalText(GetString(obj, "label", "tag", "text"), 18);
        var order = GetInt(obj, "order", "seq", "index");
        if (order is <= 0) order = null;

        var isEach = GetBool(obj, "is_each", "isEach", "each") ?? false;
        var isBreak = GetBool(obj, "is_break", "isBreak", "break")
                      ?? (!string.IsNullOrWhiteSpace(notation) && NotationIndicatesBreak(notation));
        var isEx = GetBool(obj, "is_ex", "isEx", "ex")
                   ?? (!string.IsNullOrWhiteSpace(notation) && NotationIndicatesEx(notation));
        var hideHead = GetBool(obj, "hide_star_head", "hideStarHead", "no_head", "noHead") ?? false;

        return new MaiMaiChartGuideSlide
        {
            Notation = string.IsNullOrWhiteSpace(notation) ? null : notation,
            StartKey = startKey,
            EndKey = endKey,
            Shape = shape,
            MidKey = midKey,
            Hand = hand,
            Timing = timing,
            Label = label,
            Order = order,
            IsEach = isEach,
            IsBreak = isBreak,
            IsEx = isEx,
            HideStarHead = hideHead
        };
    }

    private static MaiMaiChartGuideTimeline? ParseTimeline(JToken? token)
    {
        if (token is null || token.Type == JTokenType.Null) return null;

        string? title = null;
        string mode = "auto";
        var items = new List<MaiMaiChartGuideTimelineItem>();

        if (token is JArray bareArray)
        {
            CollectTimelineItems(bareArray, items);
        }
        else if (token is JObject obj)
        {
            title = ClampOptionalText(GetString(obj, "title", "name"), 44);
            var rawMode = GetString(obj, "mode", "style", "type")?.ToLowerInvariant();
            if (rawMode is "segments" or "segment" or "bars" or "rhythm")
            {
                mode = "segments";
            }
            else if (rawMode is "markers" or "marker" or "points" or "ms")
            {
                mode = "markers";
            }

            if (obj["items"] is JArray itemArr)
            {
                CollectTimelineItems(itemArr, items);
            }
            if (obj["segments"] is JArray segArr)
            {
                if (mode == "auto" && items.Count == 0) mode = "segments";
                CollectTimelineItems(segArr, items);
            }
            if (obj["markers"] is JArray markArr)
            {
                if (mode == "auto" && items.Count == 0) mode = "markers";
                CollectTimelineItems(markArr, items);
            }
        }

        if (items.Count == 0) return null;

        return new MaiMaiChartGuideTimeline
        {
            Title = title,
            Mode = mode,
            Items = items
        };
    }

    private static void CollectTimelineItems(JArray array, List<MaiMaiChartGuideTimelineItem> target)
    {
        foreach (var token in array)
        {
            if (target.Count >= MaxTimelineItems) break;
            if (token is not JObject obj) continue;

            var timeMs = GetDouble(obj, "time_ms", "timeMs", "ms");
            var time = GetString(obj, "time", "beat", "at");
            if (string.IsNullOrWhiteSpace(time) && timeMs.HasValue)
            {
                time = $"{Math.Round(timeMs.Value, 1):0.#}ms";
            }

            var label = GetString(obj, "label", "text", "title");
            if (string.IsNullOrWhiteSpace(label) && string.IsNullOrWhiteSpace(time)) continue;

            if (!timeMs.HasValue && !string.IsNullOrWhiteSpace(time))
            {
                var msMatch = MsValueRegex().Match(time);
                if (msMatch.Success && double.TryParse(msMatch.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsedMs))
                {
                    timeMs = parsedMs;
                }
            }

            var rawHand = GetString(obj, "hand", "side");
            var hand = string.IsNullOrWhiteSpace(rawHand) ? null : NormalizeHand(rawHand);
            if (hand == "N") hand = null;

            target.Add(new MaiMaiChartGuideTimelineItem
            {
                Time = ClampText(time ?? "", 24),
                Label = ClampText(label ?? time ?? "", 32),
                Detail = ClampOptionalText(GetString(obj, "detail", "sublabel", "sub_label", "desc", "note"), 32),
                Hand = hand,
                Accent = ClampOptionalText(GetString(obj, "accent", "color"), 16),
                Highlight = GetBool(obj, "highlight", "emphasis") ?? false,
                Weight = GetDouble(obj, "weight", "span"),
                TimeMs = timeMs
            });
        }
    }

    private static List<string> ParseTips(JToken? token)
    {
        var tips = new List<string>();
        if (token is null || token.Type == JTokenType.Null) return tips;

        if (token is JArray arr)
        {
            foreach (var item in arr)
            {
                if (tips.Count >= MaxTips) break;
                var text = item.Type == JTokenType.String ? item.Value<string>()?.Trim() : item.ToString().Trim();
                if (!string.IsNullOrWhiteSpace(text))
                {
                    tips.Add(ClampText(text, 90));
                }
            }
        }
        else if (token.Type == JTokenType.String)
        {
            var raw = token.Value<string>() ?? "";
            foreach (var line in raw.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                if (tips.Count >= MaxTips) break;
                tips.Add(ClampText(line, 90));
            }
        }

        return tips;
    }

    public static string? TryResolveCoverDataUri(string? songId, string? explicitCoverPath = null)
    {
        long? parsedId = null;
        if (!string.IsNullOrWhiteSpace(songId) && long.TryParse(songId.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var id))
        {
            parsedId = id;
        }
        return TryResolveCoverDataUri(parsedId, explicitCoverPath);
    }

    public static string? TryResolveCoverDataUri(long? songId, string? explicitCoverPath = null)
    {
        if (!string.IsNullOrWhiteSpace(explicitCoverPath))
        {
            var direct = TryReadImageAsDataUri(explicitCoverPath);
            if (direct is not null) return direct;
        }

        if (songId is not { } id || id <= 0) return null;

        var candidateIds = new List<long> { id };
        if (id >= 10000)
        {
            var baseId = id % 10000;
            if (baseId > 0 && !candidateIds.Contains(baseId)) candidateIds.Add(baseId);
        }
        else
        {
            candidateIds.Add(id + 10000);
        }

        foreach (var dir in EnumerateCoverDirectories())
        {
            foreach (var cid in candidateIds)
            {
                foreach (var stem in new[] { cid.ToString(CultureInfo.InvariantCulture), cid.ToString("D5", CultureInfo.InvariantCulture) }.Distinct())
                {
                    foreach (var ext in new[] { ".png", ".jpg", ".jpeg", ".webp" })
                    {
                        var path = Path.Combine(dir, stem + ext);
                        var uri = TryReadImageAsDataUri(path);
                        if (uri is not null) return uri;
                    }
                }
            }
        }

        return null;
    }

    private static IEnumerable<string> EnumerateCoverDirectories()
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        static IEnumerable<string> YieldIfExists(string? candidate, HashSet<string> seenSet)
        {
            if (string.IsNullOrWhiteSpace(candidate)) yield break;
            string full;
            try { full = Path.GetFullPath(candidate); }
            catch { yield break; }

            if (seenSet.Add(full) && Directory.Exists(full))
            {
                yield return full;
            }
        }

        foreach (var d in YieldIfExists(Path.Combine(AppContext.BaseDirectory, "wwwroot", "assets", "maimai", "cover"), seen))
            yield return d;

        foreach (var d in YieldIfExists(Path.Combine(Directory.GetCurrentDirectory(), "wwwroot", "assets", "maimai", "cover"), seen))
            yield return d;

        string? resourcePath = null;
        try { resourcePath = ResourceManager.ResourcePath; }
        catch { /* ConfigurationManager may be uninitialized in isolated tests */ }

        if (!string.IsNullOrWhiteSpace(resourcePath))
        {
            foreach (var d in YieldIfExists(Path.Combine(resourcePath, "cover"), seen))
                yield return d;
        }

        // Walk up from BaseDirectory (and CurrentDirectory) for dev/test runs locating Marisa.Frontend or Marisa.StartUp/wwwroot
        foreach (var rootStart in new[] { AppContext.BaseDirectory, Directory.GetCurrentDirectory() }.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var cur = new DirectoryInfo(rootStart);
            for (var depth = 0; depth < 7 && cur is not null; depth++, cur = cur.Parent)
            {
                foreach (var rel in new[]
                         {
                             Path.Combine("wwwroot", "assets", "maimai", "cover"),
                             Path.Combine("Marisa.Frontend", "public", "assets", "maimai", "cover"),
                             Path.Combine("Marisa.Frontend", "dist", "assets", "maimai", "cover")
                         })
                {
                    foreach (var d in YieldIfExists(Path.Combine(cur.FullName, rel), seen))
                        yield return d;
                }
            }
        }
    }

    private static string? TryReadImageAsDataUri(string path)
    {
        try
        {
            if (!File.Exists(path)) return null;
            var info = new FileInfo(path);
            if (info.Length <= 0 || info.Length > MaxCoverFileBytes) return null;

            var ext = Path.GetExtension(path).ToLowerInvariant();
            var mime = ext switch
            {
                ".png" => "image/png",
                ".jpg" or ".jpeg" => "image/jpeg",
                ".webp" => "image/webp",
                _ => null
            };
            if (mime is null) return null;

            var bytes = File.ReadAllBytes(path);
            return $"data:{mime};base64,{Convert.ToBase64String(bytes)}";
        }
        catch
        {
            return null;
        }
    }

    private static (MaiMaiSong? CnSong, Ma2ManifestSong? MSong, long? SongId, int? InferredDiff) ResolveSong(
        long? requestedSongId,
        string? query,
        SongDb<MaiMaiSong>? songDb,
        Func<Ma2ChartCatalog>? chartCatalogProvider)
    {
        Ma2ChartCatalog? catalog = null;
        try
        {
            catalog = chartCatalogProvider?.Invoke();
            if (catalog is { IsAvailable: false }) catalog = null;
        }
        catch
        {
            catalog = null;
        }

        MaiMaiSong? cnSong = null;
        Ma2ManifestSong? mSong = null;
        int? inferredDiff = null;

        if (requestedSongId.HasValue)
        {
            cnSong = songDb?.GetSongById(requestedSongId.Value);
            if (catalog is not null) catalog.SongsById.TryGetValue(requestedSongId.Value, out mSong);
            if (cnSong is not null || mSong is not null)
            {
                return (cnSong, mSong, requestedSongId.Value, null);
            }
        }

        if (!string.IsNullOrWhiteSpace(query))
        {
            if (long.TryParse(query, NumberStyles.Integer, CultureInfo.InvariantCulture, out var numericQuery))
            {
                cnSong = songDb?.GetSongById(numericQuery);
                if (catalog is not null) catalog.SongsById.TryGetValue(numericQuery, out mSong);
                if (cnSong is not null || mSong is not null)
                {
                    return (cnSong, mSong, numericQuery, null);
                }
            }

            if (songDb is not null)
            {
                cnSong = SearchSongDbTolerant(songDb, query, out inferredDiff);
            }

            if (cnSong is not null)
            {
                if (catalog is not null) catalog.SongsById.TryGetValue(cnSong.Id, out mSong);
                return (cnSong, mSong, cnSong.Id, inferredDiff);
            }

            if (catalog is not null)
            {
                var lookupQuery = query;
                if (PlateData.TryStripDifficultyAffix(query.AsMemory(), out var strippedDiff, out var rest)
                    && !rest.IsWhiteSpace())
                {
                    inferredDiff = strippedDiff;
                    lookupQuery = rest.ToString().Trim();
                }

                mSong = catalog.SearchManifestSongs(lookupQuery, limit: 1).FirstOrDefault()
                        ?? SearchManifestDiacriticFolded(catalog, lookupQuery);
                if (mSong is not null)
                {
                    cnSong = songDb?.GetSongById(mSong.Id);
                    return (cnSong, mSong, mSong.Id, inferredDiff);
                }
            }
        }

        return (null, null, requestedSongId, inferredDiff);
    }

    private static MaiMaiSong? SearchSongDbTolerant(SongDb<MaiMaiSong> songDb, string query, out int? inferredDiff)
    {
        inferredDiff = null;

        var exact = songDb.SearchSongExact(query.AsMemory());
        var broad = songDb.SearchSong(query.AsMemory());
        var exactIds = exact.Select(s => s.Id).ToHashSet();
        var merged = exact.Concat(broad).DistinctBy(s => s.Id).ToList();

        if (merged.Count == 0 && PlateData.TryStripDifficultyAffix(query.AsMemory(), out var diffIdx, out var rest))
        {
            var restStr = rest.ToString().Trim();
            if (!string.IsNullOrEmpty(restStr))
            {
                inferredDiff = diffIdx;
                exact = songDb.SearchSongExact(restStr.AsMemory());
                broad = songDb.SearchSong(restStr.AsMemory());
                exactIds = exact.Select(s => s.Id).ToHashSet();
                merged = exact.Concat(broad).DistinctBy(s => s.Id).ToList();
                query = restStr;
            }
        }

        if (merged.Count > 0)
        {
            return merged
                .OrderByDescending(s => exactIds.Contains(s.Id))
                .ThenBy(s => s.Id > 100000 ? 1 : 0)
                .ThenByDescending(s => s.Constants.Count > 0 ? s.Constants.Max() : 0)
                .First();
        }

        // Diacritic/ASCII folded match for songs like GRÄNDIR ("Grandir") and sølips ("solips")
        var foldedQuery = FoldForFuzzyMatch(query);
        if (string.IsNullOrEmpty(foldedQuery)) return null;

        var foldedMatches = songDb.SongList
            .Where(s =>
            {
                var ft = FoldForFuzzyMatch(s.Title);
                return ft.Equals(foldedQuery, StringComparison.Ordinal) || ft.Contains(foldedQuery, StringComparison.Ordinal);
            })
            .OrderByDescending(s => FoldForFuzzyMatch(s.Title).Equals(foldedQuery, StringComparison.Ordinal))
            .ThenBy(s => s.Id > 100000 ? 1 : 0)
            .ThenByDescending(s => s.Constants.Count > 0 ? s.Constants.Max() : 0)
            .ToList();

        return foldedMatches.FirstOrDefault();
    }

    private static Ma2ManifestSong? SearchManifestDiacriticFolded(Ma2ChartCatalog catalog, string query)
    {
        var foldedQuery = FoldForFuzzyMatch(query);
        if (string.IsNullOrEmpty(foldedQuery)) return null;

        return catalog.SongsById.Values
            .Where(s =>
            {
                var ft = FoldForFuzzyMatch(s.Title);
                return ft.Equals(foldedQuery, StringComparison.Ordinal) || ft.Contains(foldedQuery, StringComparison.Ordinal);
            })
            .OrderByDescending(s => FoldForFuzzyMatch(s.Title).Equals(foldedQuery, StringComparison.Ordinal))
            .ThenBy(s => s.IsUtage ? 1 : 0)
            .ThenBy(s => s.Id)
            .FirstOrDefault();
    }

    public static string FoldForFuzzyMatch(string? input)
    {
        if (string.IsNullOrWhiteSpace(input)) return string.Empty;

        var decomposed = input.Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder(decomposed.Length);
        foreach (var ch in decomposed)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(ch) == UnicodeCategory.NonSpacingMark) continue;
            switch (ch)
            {
                case 'ø' or 'Ø': sb.Append('o'); break;
                case 'æ' or 'Æ': sb.Append("ae"); break;
                case 'œ' or 'Œ': sb.Append("oe"); break;
                case 'ß': sb.Append("ss"); break;
                case 'ł' or 'Ł': sb.Append('l'); break;
                case 'đ' or 'Đ': sb.Append('d'); break;
                default:
                    if (char.IsLetterOrDigit(ch))
                    {
                        sb.Append(char.ToLowerInvariant(ch));
                    }
                    break;
            }
        }

        return sb.ToString();
    }

    private static int? ResolveLevelIndex(int? requested, int? inferred, MaiMaiSong? cnSong, Ma2ManifestSong? mSong)
    {
        if (requested is >= 0 and <= 4) return requested;
        if (inferred is >= 0 and <= 4) return inferred;
        if (cnSong is not null && cnSong.Constants.Count > 0)
        {
            return cnSong.Constants.Count > 3 ? 3 : cnSong.Constants.Count - 1;
        }
        if (mSong is not null && mSong.Charts.Count > 0)
        {
            if (mSong.Charts.Any(c => c.DiffIdx == 3 && c.IsEnable)) return 3;
            return mSong.Charts.Where(c => c.IsEnable).Select(c => c.DiffIdx).DefaultIfEmpty(3).Max();
        }
        return null;
    }

    private static string? ResolveLevelDisplay(MaiMaiSong? cnSong, Ma2ManifestSong? mSong, int? levelIdx)
    {
        if (!levelIdx.HasValue) return null;
        var idx = levelIdx.Value;

        if (cnSong is not null && idx >= 0 && idx < cnSong.Constants.Count)
        {
            var ds = cnSong.Constants[idx];
            if (ds > 0) return ds.ToString("F1", CultureInfo.InvariantCulture);
            if (idx < cnSong.Levels.Count && !string.IsNullOrWhiteSpace(cnSong.Levels[idx])) return cnSong.Levels[idx];
        }

        if (mSong is not null)
        {
            var chart = mSong.Charts.FirstOrDefault(c => c.DiffIdx == idx && c.IsEnable);
            if (chart is not null && chart.Level > 0)
            {
                return $"{chart.Level}.{chart.LevelDecimal}";
            }
        }

        return null;
    }

    private static double? ResolveBpm(
        MaiMaiSong? cnSong,
        long? songId,
        int? levelIdx,
        Func<Ma2ChartCatalog>? chartCatalogProvider)
    {
        if (cnSong is { Bpm: > 0 }) return cnSong.Bpm;

        if (songId.HasValue && levelIdx.HasValue && chartCatalogProvider is not null)
        {
            try
            {
                var catalog = chartCatalogProvider();
                if (catalog.IsAvailable && catalog.TryGetFeature(songId.Value, levelIdx.Value, out var feat) && feat.MainBpm > 0)
                {
                    return feat.MainBpm;
                }
            }
            catch
            {
                // Ignore catalog lookup error during metadata enrichment
            }
        }

        return null;
    }

    private static bool TryNormalizeStepKey(
        string raw,
        out string normalizedKey,
        out string autoKind,
        out bool autoBreak,
        out bool autoEx)
    {
        normalizedKey = "";
        autoKind = "tap";
        autoBreak = false;
        autoEx = false;

        var trimmed = raw.Trim();
        if (string.IsNullOrEmpty(trimmed)) return false;

        // Touch sensor: C, C1, C2, A1..A8, B1..B8, D1..D8, E1..E8 (optional h/f suffix)
        var touchMatch = TouchKeyRegex().Match(trimmed);
        if (touchMatch.Success)
        {
            var sensor = touchMatch.Groups[1].Value.ToUpperInvariant();
            if (sensor is "C1" or "C2") sensor = "C";
            var suffix = touchMatch.Groups[2].Value.ToLowerInvariant();
            normalizedKey = sensor;
            autoKind = suffix.Contains('h') ? "touch_hold" : "touch";
            return true;
        }

        // Outer button: 1..8 with optional simai modifiers (b, x, h, $, ^, *)
        var btnMatch = ButtonKeyRegex().Match(trimmed);
        if (btnMatch.Success)
        {
            normalizedKey = btnMatch.Groups[1].Value;
            var suffix = btnMatch.Groups[2].Value.ToLowerInvariant();
            autoBreak = suffix.Contains('b');
            autoEx = suffix.Contains('x');
            if (suffix.Contains('$') || suffix.Contains('*') || suffix.Contains('^'))
            {
                autoKind = autoBreak ? "break_star" : "star";
            }
            else if (suffix.Contains('h'))
            {
                autoKind = "hold";
            }
            else if (autoBreak)
            {
                autoKind = "break";
            }
            else if (autoEx)
            {
                autoKind = "ex";
            }
            else
            {
                autoKind = "tap";
            }

            return true;
        }

        return false;
    }

    private static bool IsTouchKey(string key)
        => !string.IsNullOrEmpty(key) && key[0] is 'A' or 'B' or 'C' or 'D' or 'E';

    private static string NormalizeStepKind(string? rawKind, string key, string autoKind)
    {
        if (string.IsNullOrWhiteSpace(rawKind)) return autoKind;

        var k = rawKind.Trim().ToLowerInvariant().Replace("-", "_").Replace(" ", "_");
        var normalized = k switch
        {
            "tap" or "note" or "normal" => "tap",
            "break" or "b" or "绝赞" => "break",
            "ex" or "protect" or "保护" => "ex",
            "hold" or "h" or "长条" => "hold",
            "star" or "slide_head" or "星星" => "star",
            "break_star" or "breakstar" or "bstar" or "绝赞星" => "break_star",
            "touch" or "t" => "touch",
            "touch_hold" or "touchhold" or "thold" => "touch_hold",
            _ => autoKind
        };

        if (IsTouchKey(key) && normalized == "tap") return "touch";
        return normalized;
    }

    private static string NormalizeHand(string? rawHand)
    {
        if (string.IsNullOrWhiteSpace(rawHand)) return "N";

        return rawHand.Trim().ToLowerInvariant() switch
        {
            "l" or "left" or "左" or "左手" => "L",
            "r" or "right" or "右" or "右手" => "R",
            "b" or "both" or "dual" or "双" or "双手" or "双押" => "B",
            _ => "N"
        };
    }

    private static string? NormalizeSlideShapeAlias(string? rawShape)
    {
        if (string.IsNullOrWhiteSpace(rawShape)) return null;
        var s = rawShape.Trim();
        return s.ToLowerInvariant() switch
        {
            "straight" or "line" => "-",
            "cw" => "SCR",
            "ccw" => "SCL",
            "arc" => "^",
            "thunder" or "lightning" or "闪电" => "s",
            "wifi" or "fan" => "w",
            _ => s
        };
    }

    private static bool NotationIndicatesBreak(string notation)
    {
        // Strip bracketed duration like [16:1] before checking for 'b'
        var withoutBrackets = BracketRegex().Replace(notation, "");
        return withoutBrackets.Contains('b', StringComparison.OrdinalIgnoreCase);
    }

    private static bool NotationIndicatesEx(string notation)
    {
        var withoutBrackets = BracketRegex().Replace(notation, "");
        return withoutBrackets.Contains('x', StringComparison.OrdinalIgnoreCase);
    }

    private static int? ParseDifficultyIndex(string text)
    {
        var t = text.Trim().ToLowerInvariant();
        if (t.Contains("re:") || t.Contains("remas") || t.Contains("re:m") || t == "白") return 4;
        if (t.Contains("mas") || t == "紫") return 3;
        if (t.Contains("exp") || t == "红") return 2;
        if (t.Contains("adv") || t == "黄") return 1;
        if (t.Contains("bas") || t == "绿") return 0;
        return null;
    }

    private static string NormalizeDifficultyLabel(string text)
        => ParseDifficultyIndex(text) is { } idx ? DifficultyLabel(idx) : text.Trim().ToUpperInvariant();

    private static string DifficultyLabel(int levelIndex) => levelIndex switch
    {
        0 => "BASIC",
        1 => "ADVANCED",
        2 => "EXPERT",
        3 => "MASTER",
        4 => "Re:MASTER",
        _ => "MASTER"
    };

    private static int? ParseButtonKeyInt(JObject obj, params string[] keys)
    {
        foreach (var key in keys)
        {
            var token = obj[key];
            if (token is null || token.Type == JTokenType.Null) continue;
            if (token.Type == JTokenType.Integer)
            {
                var val = token.Value<int>();
                if (val is >= 1 and <= 8) return val;
            }
            else if (token.Type == JTokenType.String)
            {
                var str = token.Value<string>()?.Trim();
                if (!string.IsNullOrEmpty(str))
                {
                    var m = ButtonKeyRegex().Match(str);
                    if (m.Success && int.TryParse(m.Groups[1].Value, out var parsed) && parsed is >= 1 and <= 8)
                    {
                        return parsed;
                    }
                }
            }
        }

        return null;
    }

    private static JArray? GetArray(JObject obj, params string[] keys)
    {
        foreach (var k in keys)
        {
            if (obj[k] is JArray arr) return arr;
        }
        return null;
    }

    private static string? GetString(JObject obj, params string[] keys)
    {
        foreach (var k in keys)
        {
            var token = obj[k];
            if (token is null || token.Type is JTokenType.Null or JTokenType.Object or JTokenType.Array) continue;
            var str = token.ToString().Trim();
            if (!string.IsNullOrEmpty(str)) return str;
        }
        return null;
    }

    private static int? GetInt(JObject obj, params string[] keys)
    {
        foreach (var k in keys)
        {
            var token = obj[k];
            if (token is null || token.Type == JTokenType.Null) continue;
            if (token.Type == JTokenType.Integer) return token.Value<int>();
            if (token.Type == JTokenType.Float) return (int)Math.Round(token.Value<double>());
            if (token.Type == JTokenType.String && int.TryParse(token.Value<string>()?.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed))
                return parsed;
        }
        return null;
    }

    private static long? GetLong(JObject obj, params string[] keys)
    {
        foreach (var k in keys)
        {
            var token = obj[k];
            if (token is null || token.Type == JTokenType.Null) continue;
            if (token.Type == JTokenType.Integer) return token.Value<long>();
            if (token.Type == JTokenType.String && long.TryParse(token.Value<string>()?.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed))
                return parsed;
        }
        return null;
    }

    private static double? GetDouble(JObject obj, params string[] keys)
    {
        foreach (var k in keys)
        {
            var token = obj[k];
            if (token is null || token.Type == JTokenType.Null) continue;
            if (token.Type is JTokenType.Integer or JTokenType.Float) return token.Value<double>();
            if (token.Type == JTokenType.String && double.TryParse(token.Value<string>()?.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed))
                return parsed;
        }
        return null;
    }

    private static bool? GetBool(JObject obj, params string[] keys)
    {
        foreach (var k in keys)
        {
            var token = obj[k];
            if (token is null || token.Type == JTokenType.Null) continue;
            if (token.Type == JTokenType.Boolean) return token.Value<bool>();
            if (token.Type == JTokenType.String)
            {
                var s = token.Value<string>()?.Trim().ToLowerInvariant();
                if (s is "true" or "1" or "yes") return true;
                if (s is "false" or "0" or "no") return false;
            }
        }
        return null;
    }

    private static string ClampText(string text, int maxChars)
        => text.Length <= maxChars ? text : text[..maxChars];

    private static string? ClampOptionalText(string? text, int maxChars)
        => string.IsNullOrWhiteSpace(text) ? null : ClampText(text.Trim(), maxChars);

    [GeneratedRegex(@"^([ABDE][1-8]|C[12]?)([hf]*)$", RegexOptions.IgnoreCase)]
    private static partial Regex TouchKeyRegex();

    [GeneratedRegex(@"^([1-8])([bxh\$\^\*]*)(?:\[[^\]]*\])?$", RegexOptions.IgnoreCase)]
    private static partial Regex ButtonKeyRegex();

    [GeneratedRegex(@"\[[^\]]*\]")]
    private static partial Regex BracketRegex();

    [GeneratedRegex(@"^\s*(\d+(?:\.\d+)?)\s*ms\s*$", RegexOptions.IgnoreCase)]
    private static partial Regex MsValueRegex();

    [GeneratedRegex(@"^(?:panel|p)\s*[:_]?\s*(\d{1,2})\s*[:_]\s*s?(\d{1,3})$", RegexOptions.IgnoreCase)]
    private static partial Regex LegacyPanelStepRegex();
}
