using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Text.RegularExpressions;
using Marisa.Plugin.Shared.MaiMaiDx;
using NUnit.Framework;

namespace Marisa.Plugin.Test;

public class Stage4RendererTest
{
    private string _tempDir = "";

    [SetUp]
    public void SetUp()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"marisa-s4-renderer-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
    }

    [TearDown]
    public void TearDown()
    {
        MaiMaiChartGuideRenderer.DefaultNoteSkinDirectory = null;
        if (Directory.Exists(_tempDir))
        {
            try { Directory.Delete(_tempDir, recursive: true); } catch { }
        }
    }

    /// <summary>
    ///     Creates a minimal valid-magic PNG with unique payload bytes per sprite name so every sprite
    ///     produces a distinct Base64 URI for exact deduplication assertions.
    /// </summary>
    private static Dictionary<string, string> CreateUniqueSkinDirectory(string dir, IEnumerable<string> fileNames)
    {
        Directory.CreateDirectory(dir);
        var uris = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        byte marker = 1;
        foreach (var fileName in fileNames)
        {
            byte[] png =
            [
                0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A,
                0x00, 0x00, 0x00, 0x0D, 0x49, 0x48, 0x44, 0x52,
                marker, (byte)(marker * 7), (byte)(marker ^ 0x5A), 0x42
            ];
            marker++;
            File.WriteAllBytes(Path.Combine(dir, fileName), png);
            uris[fileName] = $"data:image/png;base64,{Convert.ToBase64String(png)}";
        }

        return uris;
    }

    private static int CountOccurrences(string haystack, string needle)
    {
        if (string.IsNullOrEmpty(needle)) return 0;
        var count = 0;
        var idx = 0;
        while ((idx = haystack.IndexOf(needle, idx, StringComparison.Ordinal)) >= 0)
        {
            count++;
            idx += needle.Length;
        }
        return count;
    }

    // ─── Defect 1: Single Global <defs> — Zero 4x Base64 Skin Duplication ───

    [Test]
    public void FourPanelCard_Should_Emit_SingleGlobalDefs_And_EachSkinUriAtMostOnce()
    {
        var skinDir = Path.Combine(_tempDir, "skin-dedup");
        var allFiles = new[]
        {
            "outline.png", "tap.png", "tap_each.png", "tap_ex.png",
            "break.png", "break_ex.png", "hold.png", "hold_each.png", "hold_break.png",
            "star.png", "star_double.png", "star_each.png", "star_break.png",
            "slide.png", "slide_each.png", "slide_break.png",
            "touch.png", "touch_each.png", "touch_hold.png", "touch_panel.png"
        };
        var expectedUris = CreateUniqueSkinDirectory(skinDir, allFiles);

        var coverBytes = new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0xAA, 0xBB, 0xCC, 0xDD };
        var coverDataUri = $"data:image/png;base64,{Convert.ToBase64String(coverBytes)}";

        var panels = new List<MaiMaiChartGuidePanel>();
        for (var i = 1; i <= 4; i++)
        {
            panels.Add(new MaiMaiChartGuidePanel
            {
                Title = $"第 {i} 盘",
                Steps =
                [
                    new MaiMaiChartGuideStep { Key = "1", Order = 1, Hand = "R", Kind = "tap" },
                    new MaiMaiChartGuideStep { Key = "2", Order = 1, Hand = "L", Kind = "break" },
                    new MaiMaiChartGuideStep { Key = "3", Order = 2, Hand = "R", Kind = "hold", IsEx = true },
                    new MaiMaiChartGuideStep { Key = "4", Order = 3, Hand = "L", Kind = "tap", IsEx = true },
                    new MaiMaiChartGuideStep { Key = "C", Order = 4, Hand = "B", Kind = "touch" }
                ],
                Slides =
                [
                    new MaiMaiChartGuideSlide { Notation = "5-1[8:1]", Hand = "R", Order = 5 },
                    new MaiMaiChartGuideSlide { Notation = "6-2[8:1]", Hand = "L", Order = 6, IsBreak = true },
                    new MaiMaiChartGuideSlide { Notation = "7v3*v5", Hand = "B", Order = 7 }
                ],
                ShowTouchGrid = true
            });
        }

        var spec = new MaiMaiChartGuideSpec
        {
            Title = "4盘去重验证",
            Difficulty = "MASTER",
            Level = "14.8",
            Panels = panels
        };

        var html = MaiMaiChartGuideRenderer.RenderHtmlWithSkin(spec, coverDataUri, skinDir);

        Assert.That(html, Does.Contain("data-note-skin=\"game\""));
        Assert.That(html, Does.Contain("id=\"guide-shared-defs\""));
        Assert.That(html, Does.Contain("position:absolute;width:0;height:0"));

        // Exactly ONE <defs> block across the entire 4-panel HTML document
        Assert.That(Regex.Matches(html, @"<defs>").Count, Is.EqualTo(1), "Must have exactly one global <defs> block");

        // Every single skin sprite Base64 URI must appear AT MOST ONCE (even tap_each & break used in legend + 4 panels!)
        foreach (var (fileName, uri) in expectedUris)
        {
            var occurrences = CountOccurrences(html, uri);
            Assert.That(occurrences, Is.LessThanOrEqualTo(1),
                $"Skin sprite '{fileName}' Base64 URI appeared {occurrences} times across a 4-panel card!");
        }

        // Core sprites must be defined once and referenced via <use href="#skin-..."> across all 4 panels
        Assert.That(CountOccurrences(html, expectedUris["outline.png"]), Is.EqualTo(1));
        Assert.That(CountOccurrences(html, expectedUris["tap_each.png"]), Is.EqualTo(1));
        Assert.That(CountOccurrences(html, expectedUris["break.png"]), Is.EqualTo(1));
        Assert.That(CountOccurrences(html, expectedUris["slide.png"]), Is.EqualTo(1));
        Assert.That(CountOccurrences(html, "href=\"#skin-outline\""), Is.EqualTo(4));
        Assert.That(CountOccurrences(html, "href=\"#skin-slide\""), Is.GreaterThanOrEqualTo(4));
        Assert.That(CountOccurrences(html, "href=\"#skin-tap_each\""), Is.GreaterThanOrEqualTo(5),
            "Legend + 4 panels should all reference shared #skin-tap_each");

        // Cover BGA symbol shared across all 4 panels via <use href="#guide-cover-bga"> wrapped in unshifted <g clip-path>
        Assert.That(CountOccurrences(html, "id=\"guide-cover-bga\""), Is.EqualTo(1));
        Assert.That(CountOccurrences(html, "href=\"#guide-cover-bga\""), Is.EqualTo(4));
        Assert.That(CountOccurrences(html, "<g clip-path=\"url(#guide-screen-clip)\">"), Is.EqualTo(4));
        Assert.That(html, Does.Not.Match(@"<use[^>]*href=""#guide-cover-bga""[^>]*clip-path="),
            "clip-path must live on wrapper <g> (not <use x=58 y=58>) so circular clip isn't offset by +58,+58!");
    }

    [Test]
    public void DenseSameKeyJacks_Should_StaggerTangentially_WhileKeepingMonotonicRadialDepth()
    {
        // Dense 12-step QZKago-like pattern: 7-7-1-1-8-8-4-3-2-1-8-8
        var keys = new[] { "7", "7", "1", "1", "8", "8", "4", "3", "2", "1", "8", "8" };
        var steps = new List<MaiMaiChartGuideStep>();
        for (var i = 0; i < keys.Length; i++)
        {
            steps.Add(new MaiMaiChartGuideStep
            {
                Key = keys[i],
                Order = i + 1,
                Hand = i % 2 == 0 ? "L" : "R",
                Kind = "tap"
            });
        }

        var spec = new MaiMaiChartGuideSpec
        {
            Title = "高密同键纵连错位校验",
            Panels = [new MaiMaiChartGuidePanel { Title = "12步纵连", Steps = steps }]
        };

        var html = MaiMaiChartGuideRenderer.RenderHtmlWithSkin(spec, null, "");

        // Extract each step's (key, order, radius, center x, center y) from rendered <g data-step-...> + numeral <text x= y=>
        var stepBlockRegex = new Regex(
            @"<g\s+data-step-key=""(\d)""\s+data-step-order=""(\d+)""\s+data-step-radius=""([0-9.]+)""[^>]*>.*?<text\s+x=""([0-9.-]+)""\s+y=""([0-9.-]+)""[^>]*>\2</text>",
            RegexOptions.Singleline | RegexOptions.CultureInvariant);

        var rendered = stepBlockRegex.Matches(html)
            .Cast<Match>()
            .Select(m => (
                Key: int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture),
                Order: int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture),
                Radius: double.Parse(m.Groups[3].Value, CultureInfo.InvariantCulture),
                X: double.Parse(m.Groups[4].Value, CultureInfo.InvariantCulture),
                Y: double.Parse(m.Groups[5].Value, CultureInfo.InvariantCulture)))
            .ToDictionary(x => x.Order);

        Assert.That(rendered.Count, Is.EqualTo(12));

        // Monotonic radial depth preserved across all 12 steps
        for (var ord = 2; ord <= 12; ord++)
        {
            Assert.That(rendered[ord].Radius, Is.LessThan(rendered[ord - 1].Radius));
        }

        // Every consecutive same-key jack pair (#1-#2 on 7, #3-#4 on 1, #5-#6 on 8, #11-#12 on 8) stays >= 28px apart!
        foreach (var (a, b) in new[] { (1, 2), (3, 4), (5, 6), (11, 12) })
        {
            var dist = double.Hypot(rendered[a].X - rendered[b].X, rendered[a].Y - rendered[b].Y);
            Assert.That(dist, Is.GreaterThanOrEqualTo(28.0),
                $"Consecutive same-key jack #{a}->#{b} on key {rendered[a].Key} was only {dist:F1}px apart (occluded!)");
        }
    }

    // ─── Defect 2: Configurable Skin Path Resolution (No Hardcoded Single Path) ───

    [Test]
    public void SkinPathResolution_Should_Prioritize_Env_DataRoot_BaseDir_And_Fallback_Cleanly()
    {
        var envSkinDir = Path.Combine(_tempDir, "env-skin");
        var dataRoot = Path.Combine(_tempDir, "data-root");
        var dataRootSkin = Path.Combine(dataRoot, "wwwroot", "assets", "maimai", "skins", "note");
        var baseDir = Path.Combine(_tempDir, "slot-a");
        var baseDirSkin = Path.Combine(baseDir, "wwwroot", "assets", "maimai", "skins");
        var emptyDataRoot = Path.Combine(_tempDir, "empty-data-root");
        var emptyBaseDir = Path.Combine(_tempDir, "empty-slot");
        Directory.CreateDirectory(emptyDataRoot);
        Directory.CreateDirectory(emptyBaseDir);

        CreateUniqueSkinDirectory(envSkinDir, ["tap.png", "star.png", "slide.png"]);
        CreateUniqueSkinDirectory(dataRootSkin, ["tap.png", "star.png", "slide.png"]);
        CreateUniqueSkinDirectory(baseDirSkin, ["tap.png", "star.png", "slide.png"]);

        // 1. Dedicated env override beats MARISA_DATA_ROOT and AppContext.BaseDirectory
        var resolvedEnv = MaiMaiChartGuideRenderer.ResolveNoteSkinDirectory(
            dataRootOverride: dataRoot,
            baseDirectoryOverride: baseDir,
            envSkinDirectoryOverride: envSkinDir,
            allowLegacyFallback: false);
        Assert.That(resolvedEnv, Is.EqualTo(Path.GetFullPath(envSkinDir)));

        // 2. MARISA_DATA_ROOT/wwwroot/assets/maimai/skins/... beats AppContext.BaseDirectory
        var resolvedDataRoot = MaiMaiChartGuideRenderer.ResolveNoteSkinDirectory(
            dataRootOverride: dataRoot,
            baseDirectoryOverride: baseDir,
            allowLegacyFallback: false);
        Assert.That(resolvedDataRoot, Is.EqualTo(Path.GetFullPath(dataRootSkin)));

        // 3. When MARISA_DATA_ROOT lacks skins, falls back to AppContext.BaseDirectory (slot-a/slot-b)
        var resolvedBase = MaiMaiChartGuideRenderer.ResolveNoteSkinDirectory(
            dataRootOverride: emptyDataRoot,
            baseDirectoryOverride: baseDir,
            allowLegacyFallback: false);
        Assert.That(resolvedBase, Is.EqualTo(Path.GetFullPath(baseDirSkin)));

        // 4. When neither has skins, returns null -> clean vector fallback
        var resolvedNone = MaiMaiChartGuideRenderer.ResolveNoteSkinDirectory(
            dataRootOverride: emptyDataRoot,
            baseDirectoryOverride: emptyBaseDir,
            allowLegacyFallback: false);
        Assert.That(resolvedNone, Is.Null);

        // 5. Injectable DefaultNoteSkinDirectory override drives RenderHtml & BuildHtml cleanly
        var spec = new MaiMaiChartGuideSpec
        {
            Title = "可配置皮肤路径校验",
            Panels = [new MaiMaiChartGuidePanel { Steps = [new MaiMaiChartGuideStep { Key = "1", Order = 1, Hand = "R" }] }]
        };

        MaiMaiChartGuideRenderer.DefaultNoteSkinDirectory = dataRootSkin;
        Assert.That(MaiMaiChartGuideRenderer.HasNoteSkin(), Is.True);
        var htmlWithOverride = MaiMaiChartGuideRenderer.RenderHtml(spec);
        Assert.That(htmlWithOverride, Does.Contain("data-note-skin=\"game\""));
        Assert.That(MaiMaiChartGuideRenderer.BuildHtml(spec), Is.EqualTo(htmlWithOverride));

        // 6. Empty string override explicitly disables skins -> vector mode
        MaiMaiChartGuideRenderer.DefaultNoteSkinDirectory = "";
        Assert.That(MaiMaiChartGuideRenderer.HasNoteSkin(), Is.False);
        Assert.That(MaiMaiChartGuideRenderer.RenderHtml(spec), Does.Contain("data-note-skin=\"vector\""));

        // 7. No negative caching: populating a previously missing directory succeeds on next load
        var lateDir = Path.Combine(_tempDir, "late-skin");
        Directory.CreateDirectory(lateDir);
        Assert.That(MaiMaiChartGuideRenderer.HasNoteSkin(lateDir), Is.False);
        CreateUniqueSkinDirectory(lateDir, ["tap.png", "star.png", "slide.png"]);
        Assert.That(MaiMaiChartGuideRenderer.HasNoteSkin(lateDir), Is.True);
    }

    // ─── Defect 3: Skin-Mode Slides Show Crisp L/R Hand-Color Glow, Subtle Halo & Single Sleek End Badge ───

    [Test]
    public void SkinModeSlides_Should_Render_LR_HandColorGlow_Halo_And_StartEndBadges()
    {
        var skinDir = Path.Combine(_tempDir, "skin-slide-hand");
        CreateUniqueSkinDirectory(skinDir, ["tap.png", "star.png", "slide.png", "slide_each.png", "slide_break.png"]);

        var spec = new MaiMaiChartGuideSpec
        {
            Title = "皮肤模式滑条分色验证",
            Panels =
            [
                new MaiMaiChartGuidePanel
                {
                    Title = "左右手滑条 + WiFi",
                    Slides =
                    [
                        new MaiMaiChartGuideSlide { Notation = "1-5[8:1]", Hand = "L", Order = 1 },
                        new MaiMaiChartGuideSlide { Notation = "2-6[8:1]", Hand = "R", Order = 2 },
                        new MaiMaiChartGuideSlide { Notation = "8w4[4:1]", Hand = "L", Order = 3 },
                        new MaiMaiChartGuideSlide { Notation = "3-7[8:1]", Hand = "N", Order = 4 }
                    ]
                }
            ]
        };

        var html = MaiMaiChartGuideRenderer.RenderHtmlWithSkin(spec, null, skinDir);

        Assert.That(html, Does.Contain("data-note-skin=\"game\""));

        // Global <defs> contains both L (cyan) and R (orange) slide glow filters
        Assert.That(html, Does.Contain("id=\"skin-slide-glow-l\""));
        Assert.That(html, Does.Contain("flood-color=\"#38BDF8\""));
        Assert.That(html, Does.Contain("id=\"skin-slide-glow-r\""));
        Assert.That(html, Does.Contain("flood-color=\"#FB923C\""));

        // L and R slides have subtle outer hand halos + glow filter wrappers, and ZERO noisy dashed slide-hand-guide lines
        Assert.That(html, Does.Contain("data-slide-hand-halo=\"L\""));
        Assert.That(html, Does.Contain("data-slide-hand-halo=\"R\""));
        Assert.That(html, Does.Contain("opacity=\"0.18\""));
        Assert.That(html, Does.Not.Contain("slide-hand-guide"));
        Assert.That(html, Does.Contain("filter=\"url(#skin-slide-glow-l)\""));
        Assert.That(html, Does.Contain("filter=\"url(#skin-slide-glow-r)\""));

        // Single sleek compact End badge per L/R slide (including WiFi), ZERO redundant Start duplicate badges
        Assert.That(html, Does.Not.Contain("data-slide-badge-pos=\"start\""));
        Assert.That(Regex.Matches(html, @"data-slide-hand-badge=""L""\s+data-slide-badge-pos=""end""").Count, Is.EqualTo(2));
        Assert.That(Regex.Matches(html, @"data-slide-hand-badge=""R""\s+data-slide-badge-pos=""end""").Count, Is.EqualTo(1));
        Assert.That(html, Does.Contain("r=\"9.2\""));
        Assert.That(html, Does.Contain("font-size=\"12.5\""));

        // Neutral slide (3-7, Hand="N") must NOT get a false L/R badge
        Assert.That(html, Does.Not.Contain("data-slide-hand-badge=\"N\""));

        // Visible Star heads already show Order 1..4 on distinct keys -> zero duplicate floating slide order circles
        Assert.That(html, Does.Not.Contain("data-slide-order-badge="));
    }

    // ─── Defect 4A: Star Heads & Hold Notes Follow Order-Based Radial Layering & Painter's Order ───

    [Test]
    public void StarAndHoldNotes_Should_Follow_UnifiedOrderRadialLayering_And_PaintersOrder()
    {
        var spec = new MaiMaiChartGuideSpec
        {
            Title = "星星与长条径向层级校验",
            Panels =
            [
                new MaiMaiChartGuidePanel
                {
                    Title = "Tap → 同键Hold → Star → Hold → 自动Slide星头 → Tap",
                    Steps =
                    [
                        new MaiMaiChartGuideStep { Key = "1", Order = 1, Hand = "R", Kind = "tap" },
                        new MaiMaiChartGuideStep { Key = "1", Order = 2, Hand = "L", Kind = "hold" },
                        new MaiMaiChartGuideStep { Key = "3", Order = 3, Hand = "R", Kind = "star" },
                        new MaiMaiChartGuideStep { Key = "4", Order = 4, Hand = "L", Kind = "hold" },
                        new MaiMaiChartGuideStep { Key = "6", Order = 6, Hand = "L", Kind = "tap" }
                    ],
                    Slides =
                    [
                        new MaiMaiChartGuideSlide { Notation = "3-7[8:1]", Hand = "R", Order = 3 },
                        new MaiMaiChartGuideSlide { Notation = "6-2[8:1]", Hand = "R", Order = 5 }
                    ]
                }
            ]
        };

        var html = MaiMaiChartGuideRenderer.RenderHtmlWithSkin(spec, null, "");

        // Extract every rendered note's order, radius, and position in SVG stream (Painter's order)
        var stepMatches = Regex.Matches(
            html,
            @"data-step-key=""([^""]+)""\s+data-step-order=""(\d+)""\s+data-step-radius=""([0-9.]+)""\s+data-step-kind=""([^""]+)""");
        var starMatches = Regex.Matches(
            html,
            @"data-star-key=""([^""]+)""\s+data-star-order=""(\d+)""\s+data-star-radius=""([0-9.]+)""");

        Assert.That(stepMatches.Count, Is.EqualTo(5), "All 5 explicit steps rendered");
        Assert.That(starMatches.Count, Is.EqualTo(1), "Slide 6-2 at order=5 renders auto star head; slide 3-7 at order=3 is covered by explicit star step");

        var radiusByOrder = new Dictionary<int, double>();
        var svgIndexByOrder = new Dictionary<int, int>();

        foreach (Match m in stepMatches)
        {
            var ord = int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture);
            var rad = double.Parse(m.Groups[3].Value, CultureInfo.InvariantCulture);
            radiusByOrder[ord] = rad;
            svgIndexByOrder[ord] = m.Index;
        }

        foreach (Match m in starMatches)
        {
            var ord = int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture);
            var rad = double.Parse(m.Groups[3].Value, CultureInfo.InvariantCulture);
            Assert.That(m.Groups[1].Value, Is.EqualTo("6"));
            Assert.That(ord, Is.EqualTo(5));
            radiusByOrder[ord] = rad;
            svgIndexByOrder[ord] = m.Index;
        }

        Assert.That(radiusByOrder.Count, Is.EqualTo(6));
        Assert.That(radiusByOrder[1], Is.EqualTo(166.0).Within(0.1), "Order 1 Tap sits on outer judgment ring");

        // Strictly monotonic radial fly-in: r(1) > r(2 Hold!) > r(3 Star!) > r(4 Hold!) > r(5 AutoStar!) > r(6 Tap!)
        for (var ord = 2; ord <= 6; ord++)
        {
            Assert.That(radiusByOrder[ord], Is.LessThan(radiusByOrder[ord - 1]),
                $"Order {ord} (r={radiusByOrder[ord]:F2}) must be strictly inward of Order {ord - 1} (r={radiusByOrder[ord - 1]:F2})");
            Assert.That(radiusByOrder[ord], Is.GreaterThanOrEqualTo(55.0),
                $"Order {ord} must not collapse into center");
        }

        // Specifically verify Hold on Key 1 (Order 2) is NOT pinned to 166.0 and clears Order 1 Tap on Key 1
        Assert.That(radiusByOrder[1] - radiusByOrder[2], Is.GreaterThan(15.0),
            "Same-key Hold at Order 2 must separate cleanly inward from Tap at Order 1");

        // Painter's order: later/inner notes emitted FIRST in SVG so earlier/outer notes paint ON TOP (zero z-fighting!)
        for (var ord = 2; ord <= 6; ord++)
        {
            Assert.That(svgIndexByOrder[ord], Is.LessThan(svgIndexByOrder[ord - 1]),
                $"Inner Order {ord} must appear earlier in SVG than outer Order {ord - 1} for true Painter's order");
        }
    }

    // ─── Defect 4B: Hand Path Continuity From Slide.EndKey (SVG Path Coordinate Verification!) ───

    [Test]
    public void HandPaths_AfterSlide_Should_ContinueFrom_SlideEndKey_NotStartKey()
    {
        var spec = new MaiMaiChartGuideSpec
        {
            Title = "滑条终点手序衔接校验",
            Panels =
            [
                new MaiMaiChartGuidePanel
                {
                    Title = "星头+滑条 & 独立有序滑条 & 拼接一笔画",
                    Steps =
                    [
                        // Right hand: Order 1 Star on Key 1 + Slide 1-5 -> next Order 2 Tap on Key 6 (must start from Key 5!)
                        new MaiMaiChartGuideStep { Key = "1", Order = 1, Hand = "R", Kind = "star" },
                        new MaiMaiChartGuideStep { Key = "6", Order = 2, Hand = "R", Kind = "tap" },
                        // Left hand: Order 1 Tap on Key 8 -> Order 2 standalone Slide 7-3 -> Order 3 Tap on Key 4 (must start from Key 3!)
                        new MaiMaiChartGuideStep { Key = "8", Order = 1, Hand = "L", Kind = "tap" },
                        new MaiMaiChartGuideStep { Key = "4", Order = 3, Hand = "L", Kind = "tap" }
                    ],
                    Slides =
                    [
                        new MaiMaiChartGuideSlide { Notation = "1-5[8:1]", Hand = "R", Order = 1 },
                        new MaiMaiChartGuideSlide { Notation = "7-3[8:1]", Hand = "L", Order = 2 }
                    ],
                    ShowHandPaths = true
                },
                new MaiMaiChartGuidePanel
                {
                    Title = "一笔画链滑 1-4-7 后接 8 键",
                    Steps =
                    [
                        new MaiMaiChartGuideStep { Key = "8", Order = 2, Hand = "R", Kind = "tap" }
                    ],
                    Slides =
                    [
                        new MaiMaiChartGuideSlide { Notation = "1-4-7[8:1]", Hand = "R", Order = 1 }
                    ],
                    ShowHandPaths = true
                }
            ]
        };

        var html = MaiMaiChartGuideRenderer.RenderHtmlWithSkin(spec, null, "");

        var trailRegex = new Regex(
            @"<path\s+class=""hand-trail""\s+data-trail-hand=""([LR])""\s+data-trail-from-key=""([^""]+)""\s+data-trail-to-key=""([^""]+)""\s+data-trail-from-x=""([0-9.-]+)""\s+data-trail-from-y=""([0-9.-]+)""\s+d=""M\s+([0-9.-]+)\s+([0-9.-]+)\s+Q\s+",
            RegexOptions.CultureInvariant);

        var trails = trailRegex.Matches(html).Cast<Match>().ToList();
        Assert.That(trails.Count, Is.GreaterThanOrEqualTo(4), "Expected R(5->6), L(8->7), L(3->4), and chain R(7->8) trails");

        static void AssertTrailStartsAtKey(Match m, int expectedEndKey, int forbiddenStartKey)
        {
            var svgStartX = double.Parse(m.Groups[6].Value, CultureInfo.InvariantCulture);
            var svgStartY = double.Parse(m.Groups[7].Value, CultureInfo.InvariantCulture);
            var originX = double.Parse(m.Groups[4].Value, CultureInfo.InvariantCulture);
            var originY = double.Parse(m.Groups[5].Value, CultureInfo.InvariantCulture);

            var expectedPt = Ma2SlideGeometry.GetButtonPoint(expectedEndKey, 240.0, 240.0, 166.0);
            var forbiddenPt = Ma2SlideGeometry.GetButtonPoint(forbiddenStartKey, 240.0, 240.0, 166.0);

            // Origin point matches Slide.EndKey exactly
            Assert.That(double.Hypot(originX - expectedPt.X, originY - expectedPt.Y), Is.LessThan(0.5),
                $"Trail origin must be exact Slide.EndKey={expectedEndKey}");

            // Actual SVG path M x y starts right on Slide.EndKey's trimmed rim (<= 24px) and far from Slide.StartKey!
            var distToEnd = double.Hypot(svgStartX - expectedPt.X, svgStartY - expectedPt.Y);
            var distToStart = double.Hypot(svgStartX - forbiddenPt.X, svgStartY - forbiddenPt.Y);
            Assert.That(distToEnd, Is.LessThanOrEqualTo(25.0),
                $"SVG trail start ({svgStartX:F1},{svgStartY:F1}) must depart from Slide.EndKey={expectedEndKey} ({expectedPt.X:F1},{expectedPt.Y:F1})");
            Assert.That(distToStart, Is.GreaterThan(150.0),
                $"SVG trail must NOT depart from Slide.StartKey={forbiddenStartKey}");
        }

        // 1. Right hand after Slide 1-5 -> continues from Key 5 to Key 6
        var rAfterSlide = trails.Single(m => m.Groups[1].Value == "R" && m.Groups[3].Value == "6");
        Assert.That(rAfterSlide.Groups[2].Value, Is.EqualTo("5"));
        AssertTrailStartsAtKey(rAfterSlide, expectedEndKey: 5, forbiddenStartKey: 1);

        // 2. Left hand after standalone Slide 7-3 -> continues from Key 3 to Key 4
        var lAfterSlide = trails.Single(m => m.Groups[1].Value == "L" && m.Groups[3].Value == "4");
        Assert.That(lAfterSlide.Groups[2].Value, Is.EqualTo("3"));
        AssertTrailStartsAtKey(lAfterSlide, expectedEndKey: 3, forbiddenStartKey: 7);

        // 3. Chain slide 1-4-7 -> continues from final EndKey 7 to Key 8
        var chainAfterSlide = trails.Single(m => m.Groups[1].Value == "R" && m.Groups[3].Value == "8");
        Assert.That(chainAfterSlide.Groups[2].Value, Is.EqualTo("7"));
        AssertTrailStartsAtKey(chainAfterSlide, expectedEndKey: 7, forbiddenStartKey: 1);
    }

    // ─── Deliverable 5: SolverBadge, TechniqueTags & MaiCardShell Dark Arcade Polish (Zero Sandbox Dead Code) ───

    [Test]
    public void Stage4Metadata_And_DarkArcadeShell_Should_Render_Cleanly_With_Escaping_And_MinFontSize()
    {
        // Confirm SandboxUrl dead property was completely removed from MaiMaiChartGuideSpec
        Assert.That(typeof(MaiMaiChartGuideSpec).GetProperty("SandboxUrl"), Is.Null);

        var spec = new MaiMaiChartGuideSpec
        {
            Title = "sølips · 尾杀验证",
            SongTitle = "sølips",
            Difficulty = "MASTER",
            Level = "14.9",
            ChartType = "DX",
            Bpm = 199,
            SolverBadge = "参考手序 · 240Hz 验证",
            TechniqueTags = ["接力转圈", "防蹭让位", "<script>bad()</script>"],
            Panels =
            [
                new MaiMaiChartGuidePanel
                {
                    Title = "第 1 盘",
                    Steps = [new MaiMaiChartGuideStep { Key = "1", Order = 1, Hand = "R" }]
                }
            ]
        };

        var html = MaiMaiChartGuideRenderer.RenderHtmlWithSkin(spec, null, "");
        var decoded = WebUtility.HtmlDecode(html);

        // Solver badge + technique tags rendered & escaped; zero ChartSandbox dead CSS/markup
        Assert.That(html, Does.Contain("badge-solver-verified"));
        Assert.That(decoded, Does.Contain("参考手序 · 240Hz 验证"));
        Assert.That(decoded, Does.Contain("接力转圈"));
        Assert.That(decoded, Does.Contain("防蹭让位"));
        Assert.That(html, Does.Not.Contain("<script>bad()</script>"));
        Assert.That(html, Does.Contain("&lt;script&gt;bad()&lt;/script&gt;"));
        Assert.That(html, Does.Not.Contain("sandbox-footer"));
        Assert.That(html, Does.Not.Contain("data-sandbox-footer"));

        // MaiCardShell Dark Arcade alignment: difficulty diagonal gradient + scan stripes + ambient glow
        Assert.That(html, Does.Contain("mai-stripe-layer"));
        Assert.That(html, Does.Contain("mai-glow-layer"));
        Assert.That(html, Does.Contain("#2C0B44"));

        // Zero blurry micro-text in CSS: every CSS font-size >= 13px
        var styleMatch = Regex.Match(html, @"<style>(.*?)</style>", RegexOptions.Singleline);
        Assert.That(styleMatch.Success, Is.True);
        foreach (Match fontMatch in Regex.Matches(styleMatch.Groups[1].Value, @"font-size:\s*(\d+(?:\.\d+)?)px"))
        {
            var px = double.Parse(fontMatch.Groups[1].Value, CultureInfo.InvariantCulture);
            Assert.That(px, Is.GreaterThanOrEqualTo(13.0), $"CSS font-size {px}px is below 13px crisp minimum");
        }

        // Verify partial & neutral SolverBadge style variants
        spec.SolverBadge = "参考手序 · 局部留白";
        Assert.That(MaiMaiChartGuideRenderer.RenderHtmlWithSkin(spec, null, ""), Does.Contain("badge-solver-partial"));

        spec.SolverBadge = "无损真谱时间轴";
        Assert.That(MaiMaiChartGuideRenderer.RenderHtmlWithSkin(spec, null, ""), Does.Contain("badge-solver-neutral"));

        // Backward compatibility: omitting all Stage 4 optional fields emits no badge row
        spec.SolverBadge = null;
        spec.TechniqueTags = null;
        var minimalHtml = MaiMaiChartGuideRenderer.RenderHtmlWithSkin(spec, null, "");
        Assert.That(minimalHtml, Does.Not.Contain("class=\"stage4-meta-row\""));
        Assert.That(minimalHtml, Does.Not.Contain("data-solver-badge"));
        Assert.That(minimalHtml, Does.Not.Contain("data-technique-tag"));
    }

    // ─── Decluttering Regression: Routine 8:1/4:1 Timing Boxes Suppressed, Special Callouts & Order Badges Clean ───

    [Test]
    public void SlideCalloutPills_Should_SuppressRoutineTimings_And_KeepExplicitOrUltraFastCalloutsCapped()
    {
        // Panel 1: Routine timing slides (8:1, 4:1, 2:1, 1:1) without explicit labels -> ZERO black callout boxes!
        var routineSpec = new MaiMaiChartGuideSpec
        {
            Title = "常规滑条去噪校验",
            Panels =
            [
                new MaiMaiChartGuidePanel
                {
                    Title = "常规滑条无黑框",
                    Steps =
                    [
                        new MaiMaiChartGuideStep { Key = "1", Order = 1, Hand = "R", Kind = "star" },
                        new MaiMaiChartGuideStep { Key = "6", Order = 2, Hand = "L", Kind = "tap" }
                    ],
                    Slides =
                    [
                        new MaiMaiChartGuideSlide { Notation = "1-5[8:1]", Hand = "R", Timing = "8:1", Order = 1, HideStarHead = true },
                        new MaiMaiChartGuideSlide { Notation = "2-6[4:1]", Hand = "L", Timing = "4:1", Order = 2 },
                        new MaiMaiChartGuideSlide { Notation = "3-7[2:1]", Hand = "R", Timing = "2:1", Order = 3 },
                        new MaiMaiChartGuideSlide { Notation = "4-8[1:1]", Hand = "L", Timing = "1:1", Order = 4 }
                    ],
                    ShowHandPaths = true
                }
            ]
        };

        var routineHtml = MaiMaiChartGuideRenderer.RenderHtmlWithSkin(routineSpec, null, "");
        Assert.That(routineHtml, Does.Not.Contain("data-callout-source=\"slide\""));
        Assert.That(routineHtml, Does.Not.Contain(">8:1<"));
        Assert.That(routineHtml, Does.Not.Contain(">4:1<"));
        Assert.That(routineHtml, Does.Not.Contain(">2:1<"));
        Assert.That(routineHtml, Does.Not.Contain(">1:1<"));

        // Slide 1-5 has an explicit Star step at (1, Order 1) and slides 2..4 have auto Star heads -> ZERO duplicate floating order circles!
        Assert.That(routineHtml, Does.Not.Contain("data-slide-order-badge="));

        // Hand trails remain subtle (stroke-width=2.0, opacity=0.62)
        Assert.That(routineHtml, Does.Contain("stroke-width=\"2.0\""));
        Assert.That(routineHtml, Does.Contain("opacity=\"0.62\""));

        // Panel 2: Explicit labels + ultra-fast 16:1 / <=100ms callouts render cleanly, deduplicated & capped at <= 2 per panel!
        var specialSpec = new MaiMaiChartGuideSpec
        {
            Title = "特殊滑条标签与极速滑条校验",
            Panels =
            [
                new MaiMaiChartGuidePanel
                {
                    Title = "显式标签 + 16:1 极速去重上限",
                    Slides =
                    [
                        new MaiMaiChartGuideSlide { Notation = "3b-6[16:1]", Hand = "R", Timing = "16:1·74ms", Order = 1, HideStarHead = true },
                        new MaiMaiChartGuideSlide { Notation = "7b-2[16:1]", Hand = "L", Timing = "16:1·74ms", Order = 1, HideStarHead = true },
                        new MaiMaiChartGuideSlide { Notation = "1-5[8:1]", Hand = "R", Timing = "8:1", Label = "防蹭", Order = 2, HideStarHead = true },
                        new MaiMaiChartGuideSlide { Notation = "2-6[32:1]", Hand = "L", Timing = "32:1", Order = 3, HideStarHead = true }
                    ]
                },
                new MaiMaiChartGuidePanel
                {
                    Title = "同起点顺序滑条 + <=100ms 提示",
                    Slides =
                    [
                        new MaiMaiChartGuideSlide { Notation = "5-3[8:1]", Hand = "R", Timing = "220ms", Order = 1 },
                        new MaiMaiChartGuideSlide { Notation = "5-7[8:1]", Hand = "L", Timing = "85ms", Order = 2 }
                    ]
                }
            ]
        };

        var specialHtml = MaiMaiChartGuideRenderer.RenderHtmlWithSkin(specialSpec, null, "");
        var decodedSpecial = WebUtility.HtmlDecode(specialHtml);

        // Split by panel <svg> blocks to assert per-panel caps cleanly
        var svgs = Regex.Matches(specialHtml, @"<svg class=""ring-svg"".*?</svg>", RegexOptions.Singleline)
            .Cast<Match>()
            .Select(m => m.Value)
            .ToList();
        Assert.That(svgs.Count, Is.EqualTo(2));

        // Panel 1: deduplicated "16:1·74ms" + explicit "防蹭" (without routine "8:1"), capped at 2 slide pills!
        Assert.That(Regex.Matches(svgs[0], @"data-callout-source=""slide""").Count, Is.EqualTo(2));
        Assert.That(WebUtility.HtmlDecode(svgs[0]), Does.Contain(">防蹭<"));
        Assert.That(WebUtility.HtmlDecode(svgs[0]), Does.Not.Contain("防蹭 8:1"));
        Assert.That(CountOccurrences(WebUtility.HtmlDecode(svgs[0]), ">16:1·74ms<"), Is.EqualTo(1));
        Assert.That(svgs[0], Does.Contain("height=\"24\""));
        Assert.That(svgs[0], Does.Contain("rx=\"6\""));
        Assert.That(svgs[0], Does.Contain("fill-opacity=\"0.88\""));
        Assert.That(svgs[0], Does.Contain("font-size=\"14\""));

        // Panel 1 has HideStarHead=true with NO explicit star steps -> floating order badges render for headless slides
        Assert.That(Regex.Matches(svgs[0], @"data-slide-order-badge=").Count, Is.EqualTo(4));

        // Panel 2: "220ms" suppressed, "85ms" (<=100ms) rendered; shared StartKey=5 emits floating order badges 1 & 2
        Assert.That(Regex.Matches(svgs[1], @"data-callout-source=""slide""").Count, Is.EqualTo(1));
        Assert.That(decodedSpecial, Does.Contain(">85ms<"));
        Assert.That(decodedSpecial, Does.Not.Contain(">220ms<"));
        Assert.That(Regex.Matches(svgs[1], @"data-slide-order-badge=").Count, Is.EqualTo(2));
    }

    // ─── Hold Tail Occlusion Fix: Outer Hold + Inner Same-Key Tap (~44px gap) Staggered & Compacted ───

    [Test]
    public void OuterHold_WithInnerSameKeyTap_Should_StaggerTangentially_And_ClampHoldTail_WithoutOccludingInnerNumeral()
    {
        var skinDir = Path.Combine(_tempDir, "skin-hold-occlusion");
        CreateUniqueSkinDirectory(skinDir, ["tap.png", "break.png", "hold.png", "star.png", "slide.png"]);

        // Exact 系ぎて Panel 4 geometry (3-8h-2-1-8-7-6-5): outer Hold #2 on Key 8 (~r=151.3) + inner Tap #5 on Key 8 (~r=107.2, gap=44.1px)
        var spec = new MaiMaiChartGuideSpec
        {
            Title = "长条尾部防遮挡回归测试",
            Panels =
            [
                new MaiMaiChartGuidePanel
                {
                    Title = "外层Hold + 内层同键Tap (44px 间隔)",
                    Steps =
                    [
                        new MaiMaiChartGuideStep { Key = "3", Order = 1, Hand = "R", Kind = "tap" },
                        new MaiMaiChartGuideStep { Key = "8", Order = 2, Hand = "L", Kind = "hold" },
                        new MaiMaiChartGuideStep { Key = "2", Order = 3, Hand = "R", Kind = "tap" },
                        new MaiMaiChartGuideStep { Key = "1", Order = 4, Hand = "R", Kind = "tap" },
                        new MaiMaiChartGuideStep { Key = "8", Order = 5, Hand = "L", Kind = "tap" },
                        new MaiMaiChartGuideStep { Key = "7", Order = 6, Hand = "L", Kind = "tap" },
                        new MaiMaiChartGuideStep { Key = "6", Order = 7, Hand = "L", Kind = "tap" },
                        new MaiMaiChartGuideStep { Key = "5", Order = 8, Hand = "L", Kind = "tap" }
                    ]
                },
                new MaiMaiChartGuidePanel
                {
                    Title = "对照组：无内层同键音符的常规Hold",
                    Steps =
                    [
                        new MaiMaiChartGuideStep { Key = "4", Order = 1, Hand = "R", Kind = "break" },
                        new MaiMaiChartGuideStep { Key = "4", Order = 2, Hand = "R", Kind = "hold" }
                    ]
                }
            ]
        };

        var html = MaiMaiChartGuideRenderer.RenderHtmlWithSkin(spec, null, skinDir);
        var svgs = Regex.Matches(html, @"<svg class=""ring-svg"".*?</svg>", RegexOptions.Singleline)
            .Cast<Match>()
            .Select(m => m.Value)
            .ToList();
        Assert.That(svgs.Count, Is.EqualTo(2));

        var panel1Svg = svgs[0];
        var stepBlockRegex = new Regex(
            @"<g\s+data-step-key=""(\d)""\s+data-step-order=""(\d+)""\s+data-step-radius=""([0-9.]+)""\s+data-step-kind=""([^""]+)"">(.*?)</g>",
            RegexOptions.Singleline | RegexOptions.CultureInvariant);

        var rendered = new Dictionary<int, (int Key, double Radius, string Kind, double X, double Y, int SvgIndex, string Body)>();
        foreach (Match m in stepBlockRegex.Matches(panel1Svg))
        {
            var key = int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
            var ord = int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture);
            var rad = double.Parse(m.Groups[3].Value, CultureInfo.InvariantCulture);
            var kind = m.Groups[4].Value;
            var body = m.Groups[5].Value;

            var numMatch = Regex.Match(
                body,
                $@"<text\s+x=""([0-9.-]+)""\s+y=""([0-9.-]+)""[^>]*>{ord}</text>",
                RegexOptions.CultureInvariant);
            Assert.That(numMatch.Success, Is.True, $"Missing numeral for order {ord}");
            var x = double.Parse(numMatch.Groups[1].Value, CultureInfo.InvariantCulture);
            var y = double.Parse(numMatch.Groups[2].Value, CultureInfo.InvariantCulture);
            rendered[ord] = (key, rad, kind, x, y, m.Index, body);
        }

        Assert.That(rendered.Count, Is.EqualTo(8));

        // 1. Strict monotonic radial depth & Painter's Order remain 100% intact across all 8 steps
        for (var ord = 2; ord <= 8; ord++)
        {
            Assert.That(rendered[ord].Radius, Is.LessThan(rendered[ord - 1].Radius));
            Assert.That(rendered[ord].SvgIndex, Is.LessThan(rendered[ord - 1].SvgIndex));
        }

        var hold2 = rendered[2];
        var tap5 = rendered[5];
        Assert.That(hold2.Key, Is.EqualTo(8));
        Assert.That(hold2.Kind, Is.EqualTo("hold"));
        Assert.That(tap5.Key, Is.EqualTo(8));
        Assert.That(tap5.Kind, Is.EqualTo("tap"));

        var radialGap = hold2.Radius - tap5.Radius;
        Assert.That(radialGap, Is.InRange(38.0, 52.0), "Repro gap should be ~44px");

        // 2. Tangential stagger separates Hold #2 and inner Tap #5 cleanly sideways (>= 32px lateral, >= 52px Euclidean)
        var key8Rad = Ma2SlideGeometry.GetButtonAngleDeg(8) * Math.PI / 180.0;
        var tanX = -Math.Sin(key8Rad);
        var tanY = Math.Cos(key8Rad);
        var lateralSep = Math.Abs((tap5.X - hold2.X) * tanX + (tap5.Y - hold2.Y) * tanY);
        var centerDist = double.Hypot(tap5.X - hold2.X, tap5.Y - hold2.Y);

        Assert.That(lateralSep, Is.GreaterThanOrEqualTo(32.0),
            $"Outer Hold #2 and inner Tap #5 must stagger tangentially (actual lateral separation={lateralSep:F1}px)");
        Assert.That(centerDist, Is.GreaterThanOrEqualTo(52.0),
            $"Outer Hold #2 and inner Tap #5 centers were only {centerDist:F1}px apart");

        // 3. Outer Hold #2's skin inward tail (0.76 * h) is gently clamped so it stops above Tap #5's radial depth
        var holdUseMatch = Regex.Match(
            hold2.Body,
            @"<use\s+href=""#skin-hold""[^>]*width=""([0-9.]+)""\s+height=""([0-9.]+)""",
            RegexOptions.CultureInvariant);
        Assert.That(holdUseMatch.Success, Is.True);
        var holdHeight = double.Parse(holdUseMatch.Groups[2].Value, CultureInfo.InvariantCulture);
        var inwardTail = holdHeight * 0.76;
        Assert.That(hold2.Radius - inwardTail, Is.GreaterThanOrEqualTo(tap5.Radius - 1.5),
            $"Hold #2 inward tail ({inwardTail:F1}px from r={hold2.Radius:F1}) must not reach past inner Tap #5 (r={tap5.Radius:F1})");

        // 4. Control Hold in Panel 2 (no inner same-key note) keeps its normal full height (> 60px)
        var controlHoldMatch = Regex.Match(
            svgs[1],
            @"<use\s+href=""#skin-hold""[^>]*width=""([0-9.]+)""\s+height=""([0-9.]+)""",
            RegexOptions.CultureInvariant);
        Assert.That(controlHoldMatch.Success, Is.True);
        var controlHoldHeight = double.Parse(controlHoldMatch.Groups[2].Value, CultureInfo.InvariantCulture);
        Assert.That(controlHoldHeight, Is.GreaterThan(60.0), "Control Hold without inner same-key note must stay full size");
    }
}
