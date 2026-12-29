using System;
using System.Collections.Generic;
using System.Dynamic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Marisa.BotDriver.Entity.Message;
using Marisa.BotDriver.Entity.MessageData;
using Marisa.Configuration;
using Marisa.Plugin.MaiMaiDx;
using Marisa.Plugin.Shared.MaiMaiDx;
using Marisa.Plugin.Shared.Util;
using Marisa.Plugin.Shared.Util.SongDb;
using Microsoft.Extensions.DependencyInjection;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using NUnit.Framework;

namespace Marisa.Plugin.Test;

public class MaiMaiChartGuideTest
{
    private string _tempDir = "";

    [SetUp]
    public void SetUp()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"marisa-chart-guide-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
    }

    [TearDown]
    public void TearDown()
    {
        if (Directory.Exists(_tempDir))
        {
            try { Directory.Delete(_tempDir, recursive: true); } catch { }
        }
    }

    private static double Hypot(double dx, double dy) => Math.Sqrt(dx * dx + dy * dy);

    private static MaiMaiSong MakeSong(
        long id, string title, string type, string artist, double bpm, string from, double[] constants)
    {
        var levels = constants.Select(c =>
        {
            var whole = (int)Math.Floor(c);
            var dec = (int)Math.Round((c - whole) * 10);
            return dec >= 6 ? $"{whole}+" : whole.ToString(CultureInfo.InvariantCulture);
        }).ToArray();

        var obj = new
        {
            id = id.ToString(CultureInfo.InvariantCulture),
            title,
            type,
            ds = constants,
            level = levels,
            charts = constants.Select(_ => new { charter = "TEST", notes = new long[] { 100, 10, 10, 5 } }).ToArray(),
            basic_info = new
            {
                title,
                artist,
                genre = "舞萌",
                bpm = (long)Math.Round(bpm),
                release_date = "2025-01-01",
                from,
                is_new = false
            }
        };

        dynamic dyn = JsonConvert.DeserializeObject<ExpandoObject>(JsonConvert.SerializeObject(obj))!;
        return new MaiMaiSong(dyn);
    }

    private SongDb<MaiMaiSong> CreateFixtureSongDb()
    {
        var aliasPath = Path.Combine(_tempDir, "aliases.tsv");
        File.WriteAllText(aliasPath, string.Join('\n', new[]
        {
            "GRÄNDIR\t大风车\tgrandir",
            "larva\t毛毛虫",
            "sølips\t所立普斯\tsolips",
            "初音ミクの消失\t初音未来的消失\t消失"
        }));

        return new SongDb<MaiMaiSong>(aliasPath, Path.Combine(_tempDir, "tmp.tsv"), () =>
        [
            MakeSong(11101, "GRÄNDIR", "DX", "削除", 170, "maimai でらっくす", [6.0, 9.5, 13.0, 14.3]),
            MakeSong(746, "larva", "SD", "ガリガリさむし", 202, "MiLK PLUS", [7.0, 9.9, 12.9, 14.8]),
            MakeSong(11379, "sølips", "DX", "rintaro soma", 199, "maimai でらっくす UNiVERSE PLUS", [6.0, 8.5, 13.7, 14.9]),
            MakeSong(411, "初音ミクの消失", "SD", "cosMo＠暴走P", 240, "maimai GreeN", [6.0, 9.5, 11.8, 13.9])
        ]);
    }

    // ─── 1. Geometry: Dial Coordinates, Touch Sensors & All 13 Official Slides ───

    [Test]
    public void ButtonAndTouchCoordinates_Should_Match_Official_Octagonal_Layout()
    {
        Assert.That(Ma2SlideGeometry.GetButtonAngleDeg(1), Is.EqualTo(-67.5).Within(1e-6));
        Assert.That(Ma2SlideGeometry.GetButtonAngleDeg(2), Is.EqualTo(-22.5).Within(1e-6));
        Assert.That(Ma2SlideGeometry.GetButtonAngleDeg(8), Is.EqualTo(247.5).Within(1e-6));

        var p1 = Ma2SlideGeometry.GetButtonPoint(1, 240, 240, 162);
        var p8 = Ma2SlideGeometry.GetButtonPoint(8, 240, 240, 162);
        // Key 1 (top-right) and Key 8 (top-left) must be mirror-symmetric across x=240
        Assert.That(p1.X + p8.X, Is.EqualTo(480.0).Within(1e-4));
        Assert.That(p1.Y, Is.EqualTo(p8.Y).Within(1e-4));
        Assert.That(p1.X, Is.GreaterThan(240.0));
        Assert.That(p1.Y, Is.LessThan(240.0));

        // All 33 Touch sensors
        var allSensors = Ma2SlideGeometry.GetAllTouchSensors(240, 240, 162);
        Assert.That(allSensors.Count, Is.EqualTo(33));

        Assert.That(Ma2SlideGeometry.TryGetTouchPoint("C", 240, 240, 162, out var ptC), Is.True);
        Assert.That(ptC.X, Is.EqualTo(240.0).Within(1e-4));
        Assert.That(ptC.Y, Is.EqualTo(240.0).Within(1e-4));

        Assert.That(Ma2SlideGeometry.TryGetTouchPoint("D1", 240, 240, 162, out var ptD1), Is.True);
        Assert.That(ptD1.X, Is.EqualTo(240.0).Within(1e-4));
        Assert.That(ptD1.Y, Is.LessThan(240.0));

        Assert.That(Ma2SlideGeometry.TryGetTouchPoint("A1", 240, 240, 162, out var ptA1), Is.True);
        Assert.That(Ma2SlideGeometry.TryGetTouchPoint("B1", 240, 240, 162, out var ptB1), Is.True);
        // A1 is farther from center than B1 along the same ray as Key 1
        var distA1 = Hypot(ptA1.X - 240, ptA1.Y - 240);
        var distB1 = Hypot(ptB1.X - 240, ptB1.Y - 240);
        Assert.That(distA1, Is.GreaterThan(distB1));
    }

    [Test]
    public void NormalizeSlideShape_Should_Distinguish_SimaiZoneRule_ShortArc_And_Ma2Opcodes()
    {
        // Top half (1, 2, 7, 8): '<' is CCW (SCL), '>' is CW (SCR)
        foreach (var k in new[] { 1, 2, 7, 8 })
        {
            Assert.That(Ma2SlideGeometry.NormalizeSlideShape("<", k, Ma2SlideGeometry.NormalizeKey(k + 4)), Is.EqualTo("SCL"));
            Assert.That(Ma2SlideGeometry.NormalizeSlideShape(">", k, Ma2SlideGeometry.NormalizeKey(k + 4)), Is.EqualTo("SCR"));
        }

        // Bottom half (3, 4, 5, 6): '<' is CW (SCR), '>' is CCW (SCL)
        foreach (var k in new[] { 3, 4, 5, 6 })
        {
            Assert.That(Ma2SlideGeometry.NormalizeSlideShape("<", k, Ma2SlideGeometry.NormalizeKey(k + 4)), Is.EqualTo("SCR"));
            Assert.That(Ma2SlideGeometry.NormalizeSlideShape(">", k, Ma2SlideGeometry.NormalizeKey(k + 4)), Is.EqualTo("SCL"));
        }

        // '^' picks shortest arc
        Assert.That(Ma2SlideGeometry.NormalizeSlideShape("^", 1, 3), Is.EqualTo("SCR"));
        Assert.That(Ma2SlideGeometry.NormalizeSlideShape("^", 1, 7), Is.EqualTo("SCL"));
        Assert.That(Ma2SlideGeometry.NormalizeSlideShape("^", 5, 8), Is.EqualTo("SCR"));

        // ma2 opcodes SCL/SCR are ALWAYS absolute CCW/CW regardless of start key
        Assert.That(Ma2SlideGeometry.NormalizeSlideShape("SCL", 4, 8), Is.EqualTo("SCL"));
        Assert.That(Ma2SlideGeometry.NormalizeSlideShape("SCR", 4, 8), Is.EqualTo("SCR"));
        Assert.That(Ma2SlideGeometry.NormalizeSlideShape("BRSSL", 1, 5), Is.EqualTo("SSL"));
        Assert.That(Ma2SlideGeometry.NormalizeSlideShape("CNSI_", 1, 4), Is.EqualTo("SI_"));
    }

    [Test]
    public void All13OfficialSlides_Should_Generate_Valid_SvgPaths_And_TangentArrows()
    {
        var cases = new (string Shape, int Start, int End, int? Mid)[]
        {
            ("SI_", 1, 5, null),
            ("SCL", 1, 5, null),
            ("SCR", 1, 5, null),
            ("SV_", 1, 4, null),
            ("SLL", 1, 5, 7),
            ("SLR", 1, 5, 3),
            ("SUL", 1, 5, null),
            ("SUR", 1, 5, null),
            ("SXL", 1, 5, null),
            ("SXR", 1, 5, null),
            ("SSL", 1, 5, null),
            ("SSR", 1, 5, null),
            ("SF_", 1, 5, null)
        };

        Assert.That(cases.Select(c => c.Shape).Distinct().Count(), Is.EqualTo(13));
        Assert.That(Ma2SlideGeometry.AllOfficialShapes.Count, Is.EqualTo(13));

        foreach (var (shape, start, end, mid) in cases)
        {
            var track = Ma2SlideGeometry.BuildSlideTrack(start, end, shape, 240, 240, 162, mid);
            Assert.That(track.Segments.Count, Is.EqualTo(1), $"Shape {shape}");
            Assert.That(track.Segments[0].Shape, Is.EqualTo(shape), $"Shape {shape}");
            Assert.That(track.TotalLength, Is.GreaterThan(100.0), $"Shape {shape} too short");
            Assert.That(track.Arrows.Count, Is.GreaterThanOrEqualTo(2), $"Shape {shape} needs arrows");
            Assert.That(track.SvgPaths.Count, Is.EqualTo(shape == "SF_" ? 3 : 1), $"Shape {shape} track count");
            Assert.That(track.SvgPaths.All(p => p.StartsWith("M ", StringComparison.Ordinal) && !p.Contains("NaN")), Is.True, $"Shape {shape} invalid SVG path");

            if (shape == "SF_")
            {
                Assert.That(track.IsWifi, Is.True);
                Assert.That(track.WifiFanPath, Does.StartWith("M ").And.EndWith("Z"));
            }
            else
            {
                Assert.That(track.IsWifi, Is.False);
            }
        }

        // Verify p/q vs pp/qq produce distinct path lengths and paths
        var pTrack = Ma2SlideGeometry.BuildSlideTrack(1, 5, "p");
        var ppTrack = Ma2SlideGeometry.BuildSlideTrack(1, 5, "pp");
        var qTrack = Ma2SlideGeometry.BuildSlideTrack(1, 5, "q");
        var qqTrack = Ma2SlideGeometry.BuildSlideTrack(1, 5, "qq");
        Assert.That(ppTrack.TotalLength, Is.GreaterThan(pTrack.TotalLength));
        Assert.That(qqTrack.TotalLength, Is.GreaterThan(qTrack.TotalLength));
        Assert.That(pTrack.SvgPaths[0], Is.Not.EqualTo(qTrack.SvgPaths[0]));

        // Verify s/z thunder bolts are distinct mirrored paths
        var sTrack = Ma2SlideGeometry.BuildSlideTrack(1, 5, "s");
        var zTrack = Ma2SlideGeometry.BuildSlideTrack(1, 5, "z");
        Assert.That(sTrack.SvgPaths[0], Is.Not.EqualTo(zTrack.SvgPaths[0]));
        Assert.That(sTrack.TotalLength, Is.EqualTo(zTrack.TotalLength).Within(1.0));
    }

    [Test]
    public void ParseSimaiSlides_Should_Handle_Chains_SameHeadMultiStar_Slash_And_Modifiers()
    {
        // One-stroke chains
        var chain1 = Ma2SlideGeometry.BuildSlideTracksFromNotation("1-4-7[8:1]");
        Assert.That(chain1.Count, Is.EqualTo(1));
        Assert.That(chain1[0].Segments.Select(s => (s.StartKey, s.EndKey, s.Shape)).ToArray(),
            Is.EqualTo(new[] { (1, 4, "SI_"), (4, 7, "SI_") }));
        Assert.That(chain1[0].DurationText, Is.EqualTo("8:1"));

        var chain2 = Ma2SlideGeometry.BuildSlideTracksFromNotation("1p5-8");
        Assert.That(chain2.Count, Is.EqualTo(1));
        Assert.That(chain2[0].Segments.Select(s => s.Shape).ToArray(), Is.EqualTo(new[] { "SUL", "SI_" }));

        // Same-head multi-star (solips bar 25: 5v3*v6)
        var multiStar = Ma2SlideGeometry.BuildSlideTracksFromNotation("5v3*v6[16:6]");
        Assert.That(multiStar.Count, Is.EqualTo(2));
        Assert.That(multiStar[0].StartKey, Is.EqualTo(5));
        Assert.That(multiStar[0].EndKey, Is.EqualTo(3));
        Assert.That(multiStar[1].StartKey, Is.EqualTo(5));
        Assert.That(multiStar[1].EndKey, Is.EqualTo(6));

        // Simultaneous slash-separated larva equal-sign slides + thunder
        var larva = Ma2SlideGeometry.BuildSlideTracksFromNotation("3b-6[16:1]/7b-2[16:1]");
        Assert.That(larva.Count, Is.EqualTo(2));
        Assert.That(larva.All(t => t.IsHeadBreak && t.DurationText == "16:1"), Is.True);

        var thunder = Ma2SlideGeometry.BuildSlideTracksFromNotation("1bs5[16:3]");
        Assert.That(thunder.Count, Is.EqualTo(1));
        Assert.That(thunder[0].IsHeadBreak, Is.True);
        Assert.That(thunder[0].Segments[0].Shape, Is.EqualTo("SSL"));
        Assert.That(thunder[0].DurationText, Is.EqualTo("16:3"));

        // Grand V & WiFi
        var grandV = Ma2SlideGeometry.BuildSlideTracksFromNotation("1V35[8:1]");
        Assert.That(grandV.Count, Is.EqualTo(1));
        Assert.That(grandV[0].Segments[0].Shape, Is.EqualTo("SLR"));
        Assert.That(grandV[0].Segments[0].MidKey, Is.EqualTo(3));

        var wifi = Ma2SlideGeometry.BuildSlideTracksFromNotation("1w5[4:1]b");
        Assert.That(wifi.Count, Is.EqualTo(1));
        Assert.That(wifi[0].IsWifi, Is.True);
        Assert.That(wifi[0].IsSlideBreak, Is.True);
        Assert.That(wifi[0].SvgPaths.Count, Is.EqualTo(3));
    }

    [Test]
    public void MultiHitOffsets_LabelCollisions_And_HandTrails_Should_Stay_NonOverlapping_And_Valid()
    {
        // Grandir 2-1-3-4-1: key 1 hit twice
        var offsets2 = Ma2SlideGeometry.GetMultiHitOffsets(1, 2, 240, 240, 162);
        Assert.That(offsets2.Count, Is.EqualTo(2));
        var dist2 = Hypot(offsets2[0].X - offsets2[1].X, offsets2[0].Y - offsets2[1].Y);
        Assert.That(dist2, Is.GreaterThanOrEqualTo(42.0));

        var offsets3 = Ma2SlideGeometry.GetMultiHitOffsets(4, 3, 240, 240, 162);
        Assert.That(offsets3.Count, Is.EqualTo(3));
        for (var i = 0; i < offsets3.Count; i++)
        {
            for (var j = i + 1; j < offsets3.Count; j++)
            {
                var d = Hypot(offsets3[i].X - offsets3[j].X, offsets3[i].Y - offsets3[j].Y);
                Assert.That(d, Is.GreaterThanOrEqualTo(40.0), $"3-hit badges {i} and {j} too close");
            }
        }

        var offsets5 = Ma2SlideGeometry.GetMultiHitOffsets(5, 5, 240, 240, 162);
        Assert.That(offsets5.Count, Is.EqualTo(5));
        for (var i = 0; i < offsets5.Count; i++)
        {
            for (var j = i + 1; j < offsets5.Count; j++)
            {
                var d = Hypot(offsets5[i].X - offsets5[j].X, offsets5[i].Y - offsets5[j].Y);
                Assert.That(d, Is.GreaterThanOrEqualTo(40.0), $"Multi-hit badges {i} and {j} collided");
            }
        }

        // Colliding label anchors resolved apart
        var colliding = new[]
        {
            new Ma2Point(240, 240),
            new Ma2Point(242, 241),
            new Ma2Point(239, 238)
        };
        var resolved = Ma2SlideGeometry.ResolveLabelCollisions(colliding, minDistance: 40.0);
        for (var i = 0; i < resolved.Count; i++)
        {
            for (var j = i + 1; j < resolved.Count; j++)
            {
                var d = Hypot(resolved[i].X - resolved[j].X, resolved[i].Y - resolved[j].Y);
                Assert.That(d, Is.GreaterThanOrEqualTo(35.0));
            }
        }

        // Curved hand trail + degenerate jack loop
        var p2 = Ma2SlideGeometry.GetButtonPoint(2);
        var p3 = Ma2SlideGeometry.GetButtonPoint(3);
        var trail = Ma2SlideGeometry.BuildHandTrailPath(p2, p3);
        Assert.That(trail.SvgPath, Does.StartWith("M ").And.Contain(" Q "));
        Assert.That(trail.Length, Is.GreaterThan(10.0));

        var jack = Ma2SlideGeometry.BuildHandTrailPath(p2, p2);
        Assert.That(jack.SvgPath, Does.StartWith("M ").And.Contain(" Q "));
    }

    // ─── 2. Renderer: HTML/SVG Output, Escaping, Widths, Timeline Modes & Cover Fallback ───

    [Test]
    public void Renderer_Should_Escape_Html_Render_Both_Timelines_And_Recommend_Widths()
    {
        Assert.That(MaiMaiChartGuideRenderer.RecommendWidth(1), Is.EqualTo(720));
        Assert.That(MaiMaiChartGuideRenderer.RecommendWidth(2), Is.EqualTo(1040));
        Assert.That(MaiMaiChartGuideRenderer.RecommendWidth(3), Is.EqualTo(1040));
        Assert.That(MaiMaiChartGuideRenderer.RecommendWidth(4), Is.EqualTo(1040));

        var spec = new MaiMaiChartGuideSpec
        {
            Title = "GRÄNDIR & sølips <script>alert(\"xss\")</script>",
            Subtitle = "防蹭 & 加速测试",
            SongTitle = "GRÄNDIR",
            Difficulty = "MASTER",
            Level = "14.3",
            ChartType = "DX",
            Bpm = 170,
            Panels =
            [
                new MaiMaiChartGuidePanel
                {
                    Title = "Panel <1>",
                    Steps =
                    [
                        new MaiMaiChartGuideStep { Key = "2", Order = 1, Hand = "R", Kind = "tap", Label = "起手" },
                        new MaiMaiChartGuideStep { Key = "1", Order = 2, Hand = "L", Kind = "star", Label = "星头" },
                        new MaiMaiChartGuideStep { Key = "1", Order = 5, Hand = "R", Kind = "tap", Label = "回顶" }
                    ],
                    Slides =
                    [
                        new MaiMaiChartGuideSlide { Notation = "1-5[12:1]", Hand = "R", Timing = "12:1" }
                    ]
                }
            ],
            Timeline = new MaiMaiChartGuideTimeline
            {
                Title = "加速圈节拍变化",
                Mode = "segments",
                Items =
                [
                    new MaiMaiChartGuideTimelineItem { Time = "16分", Label = "62.5ms", Detail = "2b起手", Weight = 2 },
                    new MaiMaiChartGuideTimelineItem { Time = "24分", Label = "41.7ms", Detail = "8键加速", Highlight = true, Weight = 1.5 },
                    new MaiMaiChartGuideTimelineItem { Time = "12分", Label = "83.3ms", Detail = "78交互", Weight = 1.5 }
                ]
            },
            Tips = ["口诀 <安全> & 清晰"]
        };

        var (html, width) = MaiMaiChartGuideRenderer.Render(spec);
        Assert.That(width, Is.EqualTo(720));
        Assert.That(html, Does.Contain("id=\"guide-card\""));
        var decoded = WebUtility.HtmlDecode(html);
        Assert.That(decoded, Does.Contain("GRÄNDIR"));
        Assert.That(decoded, Does.Contain("sølips"));
        Assert.That(html, Does.Not.Contain("<script>alert("));
        Assert.That(html, Does.Contain("&lt;script&gt;"));
        Assert.That(html, Does.Contain("segments-track"));

        // Switch timeline to markers mode
        spec.Timeline.Mode = "markers";
        spec.Timeline.Items =
        [
            new MaiMaiChartGuideTimelineItem { Time = "0ms", TimeMs = 0, Label = "3b/7b星头" },
            new MaiMaiChartGuideTimelineItem { Time = "223ms", TimeMs = 223, Label = "防蹭拍", Highlight = true },
            new MaiMaiChartGuideTimelineItem { Time = "297ms", TimeMs = 297, Label = "起滑" }
        ];
        var htmlMarkers = MaiMaiChartGuideRenderer.RenderHtml(spec);
        Assert.That(htmlMarkers, Does.Contain("markers-grid"));
        Assert.That(htmlMarkers, Does.Contain("223ms"));

        // Cover data URI fallback test with real minimal PNG file
        var coverFile = Path.Combine(_tempDir, "1101.png");
        byte[] tinyPng = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0x00, 0x00, 0x00, 0x0D];
        File.WriteAllBytes(coverFile, tinyPng);
        var dataUri = MaiMaiChartGuideRenderer.TryLoadCoverDataUri(coverFile);
        Assert.That(dataUri, Does.StartWith("data:image/png;base64,"));
    }

    [Test]
    public void NoteSkin_Should_Load_OfficialAssets_And_Fallback_To_Vector_When_Missing()
    {
        var spec = new MaiMaiChartGuideSpec
        {
            Title = "音符皮肤与降级测试",
            Panels =
            [
                new MaiMaiChartGuidePanel
                {
                    Title = "综合测试盘",
                    Steps =
                    [
                        new MaiMaiChartGuideStep { Key = "1", Order = 1, Hand = "R", Kind = "tap" },
                        new MaiMaiChartGuideStep { Key = "2", Order = 1, Hand = "L", Kind = "break" },
                        new MaiMaiChartGuideStep { Key = "3", Order = 2, Hand = "R", Kind = "hold" },
                        new MaiMaiChartGuideStep { Key = "4", Order = 3, Hand = "L", Kind = "ex" },
                        new MaiMaiChartGuideStep { Key = "C", Order = 4, Hand = "B", Kind = "touch" }
                    ],
                    Slides =
                    [
                        new MaiMaiChartGuideSlide { Notation = "5-1[8:1]", Hand = "R" },
                        new MaiMaiChartGuideSlide { Notation = "5v3*v6", Hand = "B" }
                    ],
                    ShowTouchGrid = true
                }
            ]
        };

        // 1. Missing directory -> graceful vector fallback
        var missingDir = Path.Combine(_tempDir, "no-such-skin-dir");
        Assert.That(MaiMaiChartGuideRenderer.HasNoteSkin(missingDir), Is.False);
        var vectorHtml = MaiMaiChartGuideRenderer.RenderHtmlWithSkin(spec, coverDataUri: null, noteSkinDirectory: missingDir);
        Assert.That(vectorHtml, Does.Contain("data-note-skin=\"vector\""));
        Assert.That(vectorHtml, Does.Contain("<svg"));

        // 2. Synthetic skin directory with core 3 PNGs -> game skin active
        var skinDir = Path.Combine(_tempDir, "fake-skin");
        Directory.CreateDirectory(skinDir);
        byte[] tinyPng = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0x00, 0x00, 0x00, 0x0D];
        foreach (var name in new[] { "tap.png", "tap_each.png", "break.png", "hold.png", "star.png", "star_double.png", "slide.png", "touch.png" })
        {
            File.WriteAllBytes(Path.Combine(skinDir, name), tinyPng);
        }

        Assert.That(MaiMaiChartGuideRenderer.HasNoteSkin(skinDir), Is.True);
        var gameHtml = MaiMaiChartGuideRenderer.RenderHtmlWithSkin(spec, coverDataUri: null, noteSkinDirectory: skinDir);
        Assert.That(gameHtml, Does.Contain("data-note-skin=\"game\""));
        Assert.That(gameHtml, Does.Contain("data:image/png;base64,"));

        // 3. When the default note-skin directory is present, default Render uses game skin
        if (Directory.Exists(MaiMaiChartGuideRenderer.DefaultNoteSkinDirectory))
        {
            Assert.That(MaiMaiChartGuideRenderer.HasNoteSkin(), Is.True);
            var defaultHtml = MaiMaiChartGuideRenderer.RenderHtml(spec);
            Assert.That(defaultHtml, Does.Contain("data-note-skin=\"game\""));
        }
    }

    [Test]
    public void SequentialSameKeySlides_Should_Stay_NormalCyan_And_RadialSteps_Should_Decrease_Monotonically()
    {
        var spec = new MaiMaiChartGuideSpec
        {
            Title = "sølips 黄星与径向纵深校验",
            Panels =
            [
                new MaiMaiChartGuidePanel
                {
                    Title = "5号键顺序单星 + 同拍双V",
                    Slides =
                    [
                        new MaiMaiChartGuideSlide { Notation = "5-3", Hand = "R", Order = 1 },
                        new MaiMaiChartGuideSlide { Notation = "5-7", Hand = "L", Order = 2 },
                        new MaiMaiChartGuideSlide { Notation = "5-2", Hand = "R", Order = 3 },
                        new MaiMaiChartGuideSlide { Notation = "5-8", Hand = "L", Order = 4 },
                        new MaiMaiChartGuideSlide { Notation = "5-1", Hand = "R", Order = 5 },
                        new MaiMaiChartGuideSlide { Notation = "5v3*v6", Hand = "B", Order = 6 }
                    ]
                },
                new MaiMaiChartGuidePanel
                {
                    Title = "2345 3456 4b/7 扫键螺旋",
                    Steps =
                    [
                        new MaiMaiChartGuideStep { Key = "2", Order = 1, Hand = "R", Kind = "tap" },
                        new MaiMaiChartGuideStep { Key = "3", Order = 2, Hand = "R", Kind = "tap" },
                        new MaiMaiChartGuideStep { Key = "4", Order = 3, Hand = "R", Kind = "tap" },
                        new MaiMaiChartGuideStep { Key = "5", Order = 4, Hand = "R", Kind = "tap" },
                        new MaiMaiChartGuideStep { Key = "3", Order = 5, Hand = "L", Kind = "tap" },
                        new MaiMaiChartGuideStep { Key = "4", Order = 6, Hand = "L", Kind = "tap" },
                        new MaiMaiChartGuideStep { Key = "5", Order = 7, Hand = "L", Kind = "tap" },
                        new MaiMaiChartGuideStep { Key = "6", Order = 8, Hand = "L", Kind = "tap" },
                        new MaiMaiChartGuideStep { Key = "4", Order = 9, Hand = "R", Kind = "break" },
                        new MaiMaiChartGuideStep { Key = "7", Order = 9, Hand = "L", Kind = "tap" }
                    ]
                }
            ]
        };

        var html = MaiMaiChartGuideRenderer.RenderHtml(spec);

        // 1. Only 5v3*v6 (2 tracks) should be yellow Each; 5-3..5-1 (5 tracks) must stay normal cyan!
        var normalSlides = Regex.Matches(html, @"data-slide-kind=""normal""").Count;
        var eachSlides = Regex.Matches(html, @"data-slide-kind=""each""").Count;
        Assert.That(normalSlides, Is.EqualTo(5), "Sequential same-start slides 5-3..5-1 must remain normal cyan");
        Assert.That(eachSlides, Is.EqualTo(2), "Only simultaneous 5v3*v6 pair should be yellow Each");

        // 2. Radial approach time axis: outer first (order=1 at R=162), strictly decreasing inward
        var stepMatches = Regex.Matches(html, @"data-step-key=""([^""]+)""\s+data-step-order=""(\d+)""\s+data-step-radius=""([0-9.]+)""");
        Assert.That(stepMatches.Count, Is.EqualTo(10));

        var radiusByOrder = new Dictionary<int, List<double>>();
        foreach (Match m in stepMatches)
        {
            var ord = int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture);
            var rad = double.Parse(m.Groups[3].Value, CultureInfo.InvariantCulture);
            if (!radiusByOrder.TryGetValue(ord, out var list))
            {
                list = [];
                radiusByOrder[ord] = list;
            }
            list.Add(rad);
        }

        Assert.That(radiusByOrder[1][0], Is.InRange(160.0, 175.0), "First step must sit on outer judgment ring");
        for (var o = 2; o <= 9; o++)
        {
            Assert.That(radiusByOrder[o][0], Is.LessThan(radiusByOrder[o - 1][0]), $"Order {o} must be strictly inward of order {o - 1}");
            Assert.That(radiusByOrder[o][0], Is.GreaterThanOrEqualTo(55.0), $"Order {o} must not collapse into dial center");
        }
        // Simultaneous 4b/7 at order=9 must share the exact same radial ring
        Assert.That(radiusByOrder[9].Count, Is.EqualTo(2));
        Assert.That(radiusByOrder[9][0], Is.EqualTo(radiusByOrder[9][1]).Within(0.1));

        // 3. Legend includes radial direction hint when k >= 3
        Assert.That(html, Does.Contain("外先 → 内后"));

        // 4. Tool schema parses slides[].is_each and slides[].order cleanly
        var toolArgs = JObject.Parse("""
        {
          "title": "is_each 解析测试",
          "panels": [{
            "title": "测试",
            "slides": [
              { "notation": "1-5", "order": 1, "hand": "R" },
              { "notation": "2-6", "order": 2, "is_each": true, "hand": "L" }
            ]
          }]
        }
        """);
        Assert.That(MaiMaiChartGuideTool.ParseAndEnrichSpec(toolArgs, CreateFixtureSongDb(), () => new Ma2ChartCatalog(""), out var parsedSpec, out var err), Is.True, err);
        Assert.That(parsedSpec!.Panels[0].Slides[0].Order, Is.EqualTo(1));
        Assert.That(parsedSpec.Panels[0].Slides[0].IsEach, Is.False);
        Assert.That(parsedSpec.Panels[0].Slides[1].Order, Is.EqualTo(2));
        Assert.That(parsedSpec.Panels[0].Slides[1].IsEach, Is.True);
    }

    // ─── 3. MaiMaiChartGuideTool: Fault-Tolerant Parsing, Diacritic Matching, Single-Capture Cap ───

    [Test]
    public async Task MaiMaiChartGuideTool_Should_Enrich_DiacriticSongs_Enforce_Caps_And_Handle_Faults()
    {
        var songDb = CreateFixtureSongDb();

        // Diacritic folding: "Grandir" -> GRÄNDIR (11101), "solips" -> sølips (11379)
        var grandirArgs = JObject.Parse("""
        {
          "title": "Grandir 5连手序",
          "query": "Grandir",
          "steps": [
            { "button": 2, "seq": 1, "side": "右", "label": "起手" },
            { "key": "1", "order": 2, "hand": "左", "type": "star" },
            "3b",
            { "key": "4", "order": 4, "hand": "R" },
            { "key": "1", "order": 5, "hand": "R", "label": "回顶" }
          ],
          "slides": ["1-5[12:1]"],
          "tips": "先拍1键再绕234\n回1起滑不抢拍"
        }
        """);

        Assert.That(MaiMaiChartGuideTool.ParseAndEnrichSpec(grandirArgs, songDb, () => new Ma2ChartCatalog(""), out var gSpec, out var gErr), Is.True, gErr);
        Assert.That(gSpec!.SongId, Is.EqualTo("11101"));
        Assert.That(gSpec.SongTitle, Is.EqualTo("GRÄNDIR"));
        Assert.That(gSpec.Bpm, Is.EqualTo(170.0));
        Assert.That(gSpec.Difficulty, Is.EqualTo("MASTER"));
        Assert.That(gSpec.Panels.Count, Is.EqualTo(1));
        Assert.That(gSpec.Panels[0].Steps.Count, Is.EqualTo(5));
        Assert.That(gSpec.Panels[0].Steps[2].IsBreak, Is.True);
        Assert.That(gSpec.Tips.Count, Is.EqualTo(2));

        var solipsArgs = JObject.Parse("""
        {
          "title": "solips 同头开花星",
          "query": "solips",
          "panels": [{ "title": "5号键开花", "slides": [{ "notation": "5v3*v6", "hand": "B" }] }]
        }
        """);
        Assert.That(MaiMaiChartGuideTool.ParseAndEnrichSpec(solipsArgs, songDb, () => new Ma2ChartCatalog(""), out var sSpec, out var sErr), Is.True, sErr);
        Assert.That(sSpec!.SongId, Is.EqualTo("11379"));
        Assert.That(sSpec.SongTitle, Is.EqualTo("sølips"));

        // Capture cap (max 1 render per turn) + error recovery
        var capture = new MaiMaiChartGuideCapture();
        var renderCalls = 0;
        var tool = MaiMaiChartGuideTool.CreateManualRenderer(
            songDb,
            () => new Ma2ChartCatalog(""),
            capture,
            renderHtmlPngAsync: (html, width, scale) =>
            {
                renderCalls++;
                Assert.That(width, Is.EqualTo(720));
                Assert.That(scale, Is.EqualTo(2.0));
                Assert.That(WebUtility.HtmlDecode(html), Does.Contain("GRÄNDIR"));
                return Task.FromResult("iVBORw0KGgoAAAANSUhEUg==");
            });

        // First: invalid empty args returns rendered=false without crashing or poisoning capture
        var badRes = await tool(new JObject { ["title"] = "空面板" }, CancellationToken.None);
        Assert.That(badRes["rendered"]?.Value<bool>(), Is.False);
        Assert.That(badRes["error"]?.Value<string>(), Is.Not.Empty);
        Assert.That(capture.Succeeded, Is.False);

        // Second: valid render succeeds and captures image
        var okRes = await tool(grandirArgs, CancellationToken.None);
        Assert.That(okRes["rendered"]?.Value<bool>(), Is.True);
        Assert.That(okRes["panelCount"]?.Value<int>(), Is.EqualTo(1));
        Assert.That(okRes["noteCount"]?.Value<int>(), Is.EqualTo(5));
        Assert.That(okRes["slideCount"]?.Value<int>(), Is.EqualTo(1));
        Assert.That(capture.Succeeded, Is.True);
        Assert.That(renderCalls, Is.EqualTo(1));

        // Third: duplicate call in same turn is short-circuited with alreadyRendered=true
        var dupRes = await tool(solipsArgs, CancellationToken.None);
        Assert.That(dupRes["rendered"]?.Value<bool>(), Is.True);
        Assert.That(dupRes["alreadyRendered"]?.Value<bool>(), Is.True);
        Assert.That(renderCalls, Is.EqualTo(1));

        // Fourth: renderer throws -> graceful rendered=false, never crashes chat
        var failCapture = new MaiMaiChartGuideCapture();
        var failTool = MaiMaiChartGuideTool.CreateManualRenderer(
            songDb,
            () => new Ma2ChartCatalog(""),
            failCapture,
            renderHtmlPngAsync: (_, _, _) => throw new InvalidOperationException("chrome boom"));
        var failRes = await failTool(grandirArgs, CancellationToken.None);
        Assert.That(failRes["rendered"]?.Value<bool>(), Is.False);
        Assert.That(failRes["error"]?.Value<string>(), Does.Contain("图解生成失败").And.Not.Contain("chrome boom"));
        Assert.That(failCapture.Succeeded, Is.False);
    }

    // ─── 4. MarisaChat Routing Boundaries & Prompt Guardrails ───

    [Test]
    public void MarisaChat_RoutingBoundaries_And_SystemPrompt_Should_Preserve_All_Rules()
    {
        var emptyProvider = new ServiceCollection().BuildServiceProvider();
        var drawCapture = new MarisaDrawToolCapture();
        var guideCapture = new MaiMaiChartGuideCapture();

        // Without SongDb on Gemini endpoint: draw tool mounted, guide tool NOT mounted
        var noDbTools = MarisaChat.BuildReplyTools(
            emptyProvider, 12345, [], [], drawCapture, guideCapture,
            endpointOverride: "https://generativelanguage.googleapis.com/v1beta");
        Assert.That(noDbTools.Select(t => t.Name), Does.Contain("generate_image"));
        Assert.That(noDbTools.Select(t => t.Name), Does.Not.Contain(MaiMaiChartGuideTool.ToolName));

        // On non-Gemini endpoint: neither draw nor guide tool mounted
        var nonGeminiTools = MarisaChat.BuildReplyTools(
            emptyProvider, 12345, [], [], drawCapture, guideCapture,
            endpointOverride: "https://api.openai.com/v1");
        Assert.That(nonGeminiTools.Select(t => t.Name), Does.Not.Contain(MaiMaiChartGuideTool.ToolName));
        Assert.That(nonGeminiTools.Select(t => t.Name), Does.Not.Contain("generate_image"));

        // Mixed message chain formatting
        var outcome = new MaiMaiChartGuideOutcome("iVBORw0KGgo=", "测试图解", 2, 10, 3);
        var mixed = MarisaChat.BuildGuideReplyMessageChain(outcome, "\n左手打1，右手扫234！");
        Assert.That(mixed.Messages.Count, Is.EqualTo(2));
        Assert.That(mixed.Messages[0], Is.InstanceOf<MessageDataImage>());
        Assert.That(mixed.Messages[1], Is.InstanceOf<MessageDataText>());
        Assert.That(((MessageDataText)mixed.Messages[1]).Text.ToString(), Is.EqualTo("\n左手打1，右手扫234！"));

        // SystemPrompt guardrails: Plan A guide trigger + Plan B non-fence-sitting + safety
        Assert.That(MarisaChat.SystemPrompt, Does.Contain("render_maimai_chart_guide"));
        Assert.That(MarisaChat.SystemPrompt, Does.Contain("inspect_maimai_chart"));
        Assert.That(MarisaChat.SystemPrompt, Does.Contain("严禁误调 generate_image"));
        Assert.That(MarisaChat.SystemPrompt, Does.Contain("踩一捧一"));
        Assert.That(MarisaChat.SystemPrompt, Does.Contain("该话题不便讨论"));
    }

    // ─── 5. Visual QA Real-Chrome 5-PNG Generator (Explicit) ───

    [Test]
    [Explicit("Renders 5 real 2x PNG screenshots via headless Chrome for visual red-team QA.")]
    public async Task Render_Five_Real_Chart_Guide_Pngs_For_Visual_Review()
    {
        var outDir = Environment.GetEnvironmentVariable("MARISA_QA_OUT_DIR");
        if (string.IsNullOrWhiteSpace(outDir))
        {
            outDir = Path.Combine(Path.GetTempPath(), "marisa-chart-guide-qa");
        }
        Directory.CreateDirectory(outDir);

        static async Task SaveSpecPngAsync(string filePath, MaiMaiChartGuideSpec spec)
        {
            var cover = MaiMaiChartGuideTool.TryResolveCoverDataUri(spec.SongId, spec.CoverPath)
                        ?? MaiMaiChartGuideRenderer.TryLoadCoverDataUri(spec.CoverPath, spec.SongId);
            var (html, width) = MaiMaiChartGuideRenderer.Render(spec, cover);
            var b64 = await WebApi.RenderHtmlPngBase64(html, width, 2.0);
            Assert.That(b64, Is.Not.Null.And.Not.Empty, $"Empty PNG for {Path.GetFileName(filePath)}");
            var bytes = Convert.FromBase64String(b64);
            await File.WriteAllBytesAsync(filePath, bytes);
            TestContext.WriteLine($"Saved {filePath} ({bytes.Length:N0} bytes, cssWidth={width})");
        }

        try
        {
            // 1. 13 official Slide shapes + one-stroke chain + WiFi panoramic verification gallery
            var gallerySpec = new MaiMaiChartGuideSpec
            {
                Title = "舞萌 DX 13 种官方 Slide + 一笔画 + WiFi 全景校验",
                Subtitle = "逐项核验直线 / 顺逆外弧 / 圆心V / 大V / p·q·pp·qq / 闪电s·z / WiFi / 一笔画",
                ChartType = "DX",
                Difficulty = "MASTER",
                Level = "14+",
                Panels =
                [
                    new MaiMaiChartGuidePanel
                    {
                        Title = "① 基础轨：直线 / 外弧 / V折",
                        Subtitle = "1-5(SI_) · 2>6(SCR) · 8<4(SCL) · 3v7(SV_)",
                        Badge = "4种基础",
                        Slides =
                        [
                            new MaiMaiChartGuideSlide { Notation = "1-5", Hand = "R", Label = "1-5 直线" },
                            new MaiMaiChartGuideSlide { Notation = "2>6", Hand = "L", Label = "2>6 顺弧" },
                            new MaiMaiChartGuideSlide { Notation = "8<4", Hand = "B", Label = "8<4 逆弧" },
                            new MaiMaiChartGuideSlide { Notation = "3v7", Hand = "R", Label = "3v7 圆心V" }
                        ],
                        ShowHandPaths = false
                    },
                    new MaiMaiChartGuidePanel
                    {
                        Title = "② 大V & 内圆绕圈：V / p / q",
                        Subtitle = "1V35(SLR) · 8V64(SLL) · 2p4(SUL) · 7q5(SUR)",
                        Badge = "大V + p/q",
                        Slides =
                        [
                            new MaiMaiChartGuideSlide { Notation = "1V35", Hand = "R", Label = "1V35 右V" },
                            new MaiMaiChartGuideSlide { Notation = "8V64", Hand = "L", Label = "8V64 左V" },
                            new MaiMaiChartGuideSlide { Notation = "2p4", Hand = "L", Label = "2p4 小逆环" },
                            new MaiMaiChartGuideSlide { Notation = "7q5", Hand = "R", Label = "7q5 小顺环" }
                        ],
                        ShowHandPaths = false
                    },
                    new MaiMaiChartGuidePanel
                    {
                        Title = "③ 偏心大环 & 闪电：pp / qq / s / z",
                        Subtitle = "1pp5(SXL) · 8qq4(SXR) · 1s5(SSL) · 8z4(SSR)",
                        Badge = "大环 + 闪电",
                        Slides =
                        [
                            new MaiMaiChartGuideSlide { Notation = "1pp5", Hand = "L", Label = "1pp5 偏心逆" },
                            new MaiMaiChartGuideSlide { Notation = "8qq4", Hand = "R", Label = "8qq4 偏心顺" },
                            new MaiMaiChartGuideSlide { Notation = "1s5", Hand = "L", Label = "1s5 S闪电" },
                            new MaiMaiChartGuideSlide { Notation = "8z4", Hand = "R", Label = "8z4 Z闪电" }
                        ],
                        ShowHandPaths = false
                    },
                    new MaiMaiChartGuidePanel
                    {
                        Title = "④ WiFi + 一笔画 + Hold/EX/Touch",
                        Subtitle = "1w5(SF_) · 2-5^8 · 6p2-4 · 7h · 3x · C",
                        Badge = "全元素校验",
                        Steps =
                        [
                            new MaiMaiChartGuideStep { Key = "7", Order = 1, Hand = "L", Kind = "hold", Label = "Hold" },
                            new MaiMaiChartGuideStep { Key = "3", Order = 2, Hand = "R", Kind = "ex", Label = "EX" },
                            new MaiMaiChartGuideStep { Key = "C", Order = 3, Hand = "B", Kind = "touch" }
                        ],
                        Slides =
                        [
                            new MaiMaiChartGuideSlide { Notation = "1w5", Hand = "B", Label = "1w5 WiFi", IsBreak = true },
                            new MaiMaiChartGuideSlide { Notation = "2-5^8", Hand = "R", Label = "2-5^8 一笔画" },
                            new MaiMaiChartGuideSlide { Notation = "6p2-4", Hand = "L", Label = "6p2-4 拼接" }
                        ],
                        ShowTouchGrid = true,
                        ShowHandPaths = false
                    }
                ],
                Tips =
                [
                    "校验重点：p/q(小内圆) 与 pp/qq(偏心大内圆) 绕向均为 p/pp=逆时针、q/qq=顺时针。",
                    "校验重点：s/z 闪电三段折线镜像对称；WiFi(w) 面向对侧 3 键展开扇形渐变与 3 轨方向箭头。"
                ]
            };
            await SaveSpecPngAsync(Path.Combine(outDir, "guide-slides-gallery.png"), gallerySpec);

            // 2. GRÄNDIR Master (11101, BPM 170): Bar 55 (1:18) & Bar 59 (1:23)
            var grandirSpec = new MaiMaiChartGuideSpec
            {
                Title = "GRÄNDIR · 约 1:18 / 1:23 五连回顶手序拆解",
                Subtitle = "12分五连绕键 → 回顶键恰好触发 1拍后起滑",
                SongTitle = "GRÄNDIR",
                SongId = "11101",
                Difficulty = "MASTER",
                LevelIndex = 3,
                Level = "14.3",
                ChartType = "DX",
                Bpm = 170,
                Panels =
                [
                    new MaiMaiChartGuidePanel
                    {
                        Title = "约 1:18 · 右手起手 2-1-3-4-1滑",
                        Subtitle = "12分 (117.6ms/键) · ⑤回顶1键即起滑 1-5[12:1]",
                        Badge = "右侧 5连",
                        Caption = "①2(R) → ②1★(L) → ③3(R) → ④4(L) → ⑤1回顶起滑(R)",
                        Steps =
                        [
                            new MaiMaiChartGuideStep { Key = "2", Order = 1, Hand = "R", Kind = "tap", Label = "起手" },
                            new MaiMaiChartGuideStep { Key = "1", Order = 2, Hand = "L", Kind = "star", Label = "星头" },
                            new MaiMaiChartGuideStep { Key = "3", Order = 3, Hand = "R", Kind = "tap" },
                            new MaiMaiChartGuideStep { Key = "4", Order = 4, Hand = "L", Kind = "tap" },
                            new MaiMaiChartGuideStep { Key = "1", Order = 5, Hand = "R", Kind = "tap", Label = "回顶起滑", Highlight = true }
                        ],
                        Slides =
                        [
                            new MaiMaiChartGuideSlide { Notation = "1-5[12:1]", Hand = "R", Timing = "12:1", HideStarHead = true }
                        ],
                        ShowHandPaths = true
                    },
                    new MaiMaiChartGuidePanel
                    {
                        Title = "约 1:23 · 镜像左手起手 7-8-5-4-8滑",
                        Subtitle = "12分 (117.6ms/键) · ⑤回顶8键即起滑 8-4[12:1]",
                        Badge = "左侧镜像",
                        Caption = "①7(L) → ②8★(R) → ③5(L) → ④4(R) → ⑤8回顶起滑(L)",
                        Steps =
                        [
                            new MaiMaiChartGuideStep { Key = "7", Order = 1, Hand = "L", Kind = "tap", Label = "起手" },
                            new MaiMaiChartGuideStep { Key = "8", Order = 2, Hand = "R", Kind = "star", Label = "星头" },
                            new MaiMaiChartGuideStep { Key = "5", Order = 3, Hand = "L", Kind = "tap" },
                            new MaiMaiChartGuideStep { Key = "4", Order = 4, Hand = "R", Kind = "tap" },
                            new MaiMaiChartGuideStep { Key = "8", Order = 5, Hand = "L", Kind = "tap", Label = "回顶起滑", Highlight = true }
                        ],
                        Slides =
                        [
                            new MaiMaiChartGuideSlide { Notation = "8-4[12:1]", Hand = "L", Timing = "12:1", HideStarHead = true }
                        ],
                        ShowHandPaths = true
                    }
                ],
                Tips =
                [
                    "节奏口诀：「二一三四一滑 / 七八五四八滑」，第⑤下回顶 Tap 刚好是星星起滑信号！",
                    "左右手严格交替不换手，回顶拍完顺势往对侧(1→5 / 8→4) 一气滑完，避免提前蹭断。"
                ]
            };
            await SaveSpecPngAsync(Path.Combine(outDir, "guide-grandir.png"), grandirSpec);

            // 3. larva Master (746, BPM 202): Bar 92 (1:50) equal-sign anti-rub + thunder
            var larvaSpec = new MaiMaiChartGuideSpec
            {
                Title = "larva · 约 1:50 交叉等号防蹭 + 闪电绝赞拆解",
                Subtitle = "3b-6[16:1] / 7b-2[16:1] 交叉短滑 + 3b/7b 防蹭拍 + 1bs5[16:3] 闪电",
                SongTitle = "larva",
                SongId = "746",
                Difficulty = "MASTER",
                LevelIndex = 3,
                Level = "14.8",
                ChartType = "SD",
                Bpm = 202,
                Panels =
                [
                    new MaiMaiChartGuidePanel
                    {
                        Title = "① 交叉等号星 + 同键防蹭双绝赞",
                        Subtitle = "3b-6[16:1] (R) & 7b-2[16:1] (L) · 滑行仅 74.3ms",
                        Badge = "极速防蹭",
                        Caption = "先拍 3b/7b 星头 → 等3个16分再拍 3b/7b → 紧接着双划等号",
                        Steps =
                        [
                            new MaiMaiChartGuideStep { Key = "3", Order = 1, Hand = "R", Kind = "break_star", Label = "星头" },
                            new MaiMaiChartGuideStep { Key = "7", Order = 1, Hand = "L", Kind = "break_star", Label = "星头" },
                            new MaiMaiChartGuideStep { Key = "3", Order = 2, Hand = "R", Kind = "break", Label = "防蹭拍", Highlight = true },
                            new MaiMaiChartGuideStep { Key = "7", Order = 2, Hand = "L", Kind = "break", Label = "防蹭拍", Highlight = true }
                        ],
                        Slides =
                        [
                            new MaiMaiChartGuideSlide { Notation = "3b-6[16:1]", Hand = "R", Timing = "16:1·74ms", HideStarHead = true },
                            new MaiMaiChartGuideSlide { Notation = "7b-2[16:1]", Hand = "L", Timing = "16:1·74ms", HideStarHead = true }
                        ],
                        ShowHandPaths = false
                    },
                    new MaiMaiChartGuidePanel
                    {
                        Title = "② 接 1bs5[16:3] 闪电绝赞 + 5b 双押",
                        Subtitle = "右手 1bs5 闪电 (223ms) + 左手 5b 绝赞双押",
                        Badge = "闪电衔接",
                        Caption = "等号滑完 74ms 后立刻上 1b(R)/5b(L) 双押，右手沿 S 闪电下划",
                        Steps =
                        [
                            new MaiMaiChartGuideStep { Key = "1", Order = 3, Hand = "R", Kind = "break_star", Label = "闪电头", Highlight = true },
                            new MaiMaiChartGuideStep { Key = "5", Order = 3, Hand = "L", Kind = "break", Label = "5b双押" },
                            new MaiMaiChartGuideStep { Key = "8", Order = 4, Hand = "L", Kind = "break", Label = "收尾8b" }
                        ],
                        Slides =
                        [
                            new MaiMaiChartGuideSlide { Notation = "1bs5[16:3]", Hand = "R", Timing = "16:3·223ms", Label = "S闪电", HideStarHead = true }
                        ],
                        ShowHandPaths = false
                    }
                ],
                Timeline = new MaiMaiChartGuideTimeline
                {
                    Title = "防蹭毫秒精确时序（BPM 202 · 1个16分 = 74.3ms）",
                    Mode = "markers",
                    Items =
                    [
                        new MaiMaiChartGuideTimelineItem { Time = "0ms", TimeMs = 0, Label = "3b / 7b 星头", Detail = "双绝赞落拍", Hand = "B" },
                        new MaiMaiChartGuideTimelineItem { Time = "+223ms", TimeMs = 223, Label = "3b / 7b 防蹭拍", Detail = "起滑前74ms勿粘屏", Hand = "B", Highlight = true },
                        new MaiMaiChartGuideTimelineItem { Time = "+297ms", TimeMs = 297, Label = "等号起滑", Detail = "3→6 & 7→2 同出", Hand = "R" },
                        new MaiMaiChartGuideTimelineItem { Time = "+371ms", TimeMs = 371, Label = "74ms 极速滑完", Detail = "立刻提手转1b/5b", Hand = "L", Highlight = true },
                        new MaiMaiChartGuideTimelineItem { Time = "+446ms", TimeMs = 446, Label = "1bs5 / 5b", Detail = "闪电双押接力", Hand = "R" }
                    ]
                },
                Tips =
                [
                    "防蹭关键：第①下 3b/7b 拍完立刻悬空，第②下 3b/7b 拍实后顺势贴屏 74ms 极速甩出等号。",
                    "切忌提前贴住 3/7 键滑行，否则会在 223ms 处把防蹭绝赞蹭成 Fast Good/Miss。"
                ]
            };
            await SaveSpecPngAsync(Path.Combine(outDir, "guide-larva.png"), larvaSpec);

            // 4. sølips Master (11379, BPM 199): Bar 25 (0:29) same-head flower + Bar 104-105 (2:01) tail sweep
            var solipsSpec = new MaiMaiChartGuideSpec
            {
                Title = "sølips · 0:29 同头开花星 & 2:01 尾杀扫键拆解",
                Subtitle = "前段 5号键 6连同头开花 + 尾杀 2345 / 3456 交替扫键接 4b/7",
                SongTitle = "sølips",
                SongId = "11379",
                Difficulty = "MASTER",
                LevelIndex = 3,
                Level = "14.9",
                ChartType = "DX",
                Bpm = 199,
                Panels =
                [
                    new MaiMaiChartGuidePanel
                    {
                        Title = "约 0:29 · 5号键同头开花星",
                        Subtitle = "5-3 → 5-7 → 5-2 → 5-8 → 5-1（青）→ 5v3*v6（双黄）",
                        Badge = "5单星+双V",
                        Caption = "前 5 条顺序单星依次外划，最后第 6 下 5v3*v6 双手同划黄星",
                        Slides =
                        [
                            new MaiMaiChartGuideSlide { Notation = "5-3", Hand = "R", Order = 1, HideStarHead = true },
                            new MaiMaiChartGuideSlide { Notation = "5-7", Hand = "L", Order = 2, HideStarHead = true },
                            new MaiMaiChartGuideSlide { Notation = "5-2", Hand = "R", Order = 3, HideStarHead = true },
                            new MaiMaiChartGuideSlide { Notation = "5-8", Hand = "L", Order = 4, HideStarHead = true },
                            new MaiMaiChartGuideSlide { Notation = "5-1", Hand = "R", Order = 5, HideStarHead = true },
                            new MaiMaiChartGuideSlide { Notation = "5v3*v6", Hand = "B", Order = 6, Label = "双V开花" }
                        ],
                        ShowHandPaths = false
                    },
                    new MaiMaiChartGuidePanel
                    {
                        Title = "约 2:01 · 尾杀 2345 / 3456 扫键",
                        Subtitle = "右手 2→3→4→5 · 左手 3→4→5→6 · 双押 4b/7",
                        Badge = "尾杀扫键",
                        Caption = "两段顺时针 16分扫键交替接力，拍准 4b(R)/7(L) 绝赞收尾",
                        Steps =
                        [
                            new MaiMaiChartGuideStep { Key = "2", Order = 1, Hand = "R", Kind = "tap", Label = "R起扫" },
                            new MaiMaiChartGuideStep { Key = "3", Order = 2, Hand = "R", Kind = "tap" },
                            new MaiMaiChartGuideStep { Key = "4", Order = 3, Hand = "R", Kind = "tap" },
                            new MaiMaiChartGuideStep { Key = "5", Order = 4, Hand = "R", Kind = "tap" },
                            new MaiMaiChartGuideStep { Key = "3", Order = 5, Hand = "L", Kind = "tap", Label = "L接扫" },
                            new MaiMaiChartGuideStep { Key = "4", Order = 6, Hand = "L", Kind = "tap" },
                            new MaiMaiChartGuideStep { Key = "5", Order = 7, Hand = "L", Kind = "tap" },
                            new MaiMaiChartGuideStep { Key = "6", Order = 8, Hand = "L", Kind = "tap" },
                            new MaiMaiChartGuideStep { Key = "4", Order = 9, Hand = "R", Kind = "break", Label = "4b绝赞", Highlight = true },
                            new MaiMaiChartGuideStep { Key = "7", Order = 9, Hand = "L", Kind = "tap", Label = "7双押", Highlight = true }
                        ],
                        ShowHandPaths = true
                    }
                ],
                Tips =
                [
                    "0:29 开花星别被放射线晃花眼：死盯 5 号键按 12分节奏交替出轨（右3-左7-右2-左8-右1），最后 5v3*v6 双手合掌再外开。",
                    "2:01 尾杀第一段右手 2345 扫完立刻抬手回 4 键，左手无缝接 3456 顺势落在 7 键与右手 4b 双押。"
                ]
            };
            await SaveSpecPngAsync(Path.Combine(outDir, "guide-solips.png"), solipsSpec);

            // 5. SD 初音ミクの消失 Master (411, BPM 240): Bar 63-65 (1:04) accelerating spin (authentic half-ring relay!)
            var disSpec = new MaiMaiChartGuideSpec
            {
                Title = "初音ミクの消失 (SD) · 1:04 加速圈怎么打",
                SongTitle = "初音ミクの消失",
                SongId = "411",
                Difficulty = "MASTER",
                LevelIndex = 3,
                Level = "13.9",
                ChartType = "SD",
                Bpm = 240,
                Panels =
                [
                    new MaiMaiChartGuidePanel
                    {
                        Title = "半圈接力逆时针转圈",
                        Subtitle = "2b-1-8-7 (右手) → 6-5-4-3 (左手)",
                        Badge = "约1:04 · 16→24分",
                        Steps =
                        [
                            new MaiMaiChartGuideStep { Key = "2", Order = 1, Hand = "R", Kind = "break", Label = "反拍起", Highlight = true },
                            new MaiMaiChartGuideStep { Key = "1", Order = 2, Hand = "R", Kind = "tap" },
                            new MaiMaiChartGuideStep { Key = "8", Order = 3, Hand = "R", Kind = "tap", Label = "2圈切24分", Highlight = true },
                            new MaiMaiChartGuideStep { Key = "7", Order = 4, Hand = "R", Kind = "tap" },
                            new MaiMaiChartGuideStep { Key = "6", Order = 5, Hand = "L", Kind = "tap", Label = "左手接" },
                            new MaiMaiChartGuideStep { Key = "5", Order = 6, Hand = "L", Kind = "tap" },
                            new MaiMaiChartGuideStep { Key = "4", Order = 7, Hand = "L", Kind = "tap" },
                            new MaiMaiChartGuideStep { Key = "3", Order = 8, Hand = "L", Kind = "tap" }
                        ],
                        ShowHandPaths = true
                    },
                    new MaiMaiChartGuidePanel
                    {
                        Title = "出圈降速 7-8 交互接双7b",
                        Subtitle = "7-8-7-8 (12分 83.3ms) → 7b-7b",
                        Badge = "12分",
                        Steps =
                        [
                            new MaiMaiChartGuideStep { Key = "7", Order = 1, Hand = "L", Kind = "tap", Label = "慢一半" },
                            new MaiMaiChartGuideStep { Key = "8", Order = 2, Hand = "R", Kind = "tap" },
                            new MaiMaiChartGuideStep { Key = "7", Order = 3, Hand = "L", Kind = "tap" },
                            new MaiMaiChartGuideStep { Key = "8", Order = 4, Hand = "R", Kind = "tap" },
                            new MaiMaiChartGuideStep { Key = "7", Order = 5, Hand = "L", Kind = "break", Highlight = true },
                            new MaiMaiChartGuideStep { Key = "7", Order = 6, Hand = "R", Kind = "break", Label = "换手拍", Highlight = true }
                        ],
                        ShowHandPaths = true
                    }
                ],
                Timeline = new MaiMaiChartGuideTimeline
                {
                    Title = "加速圈节奏变化 (BPM 240)",
                    Mode = "segments",
                    Items =
                    [
                        new MaiMaiChartGuideTimelineItem { Time = "16分 · 62.5ms", Label = "2b 反拍起圈", Detail = "2b→1→8…→2→1 (10键)", Hand = "R", Weight = 2.2 },
                        new MaiMaiChartGuideTimelineItem { Time = "24分 · 41.7ms", Label = "8号键突然提速", Detail = "8→7→6→5→4→3 (6键)", Hand = "L", Highlight = true, Weight = 1.6 },
                        new MaiMaiChartGuideTimelineItem { Time = "12分 · 83.3ms", Label = "7-8 慢一半接 7b-7b", Detail = "稳住别拍快", Hand = "B", Weight = 2.0 }
                    ]
                },
                Tips =
                [
                    "转圈别一键一换手：右手连扫上半圈 2b-1-8-7、左手接下半圈 6-5-4-3，第二圈踩到 8 号键立刻提速切 24 分。",
                    "扫到 3 号键出来立刻把节奏放慢一半打 12 分 7-8 交互，最后两下 7b 换手拆开拍最稳。"
                ]
            };
            await SaveSpecPngAsync(Path.Combine(outDir, "guide-disappearance.png"), disSpec);
        }
        finally
        {
            await WebApi.CloseBrowserAsync();
        }
    }

    // ─── 6. Live Gemini (gemini-4-neon, ThinkingMode.Low) End-to-End Verification (Explicit) ───

    [Test]
    [Explicit("Calls real gemini-4-neon (ThinkingMode.Low) using MARISA_TEST_CONFIG_PATH and MARISA_TEST_CHARTS_ROOT (read-only).")]
    public async Task Live_Gemini_EndToEnd_Chart_Guide_Test()
    {
        var configPath = Environment.GetEnvironmentVariable("MARISA_TEST_CONFIG_PATH");
        var chartsRoot = Environment.GetEnvironmentVariable("MARISA_TEST_CHARTS_ROOT");
        if (string.IsNullOrWhiteSpace(configPath) || !File.Exists(configPath))
        {
            Assert.Ignore("Set MARISA_TEST_CONFIG_PATH to a valid config.yaml to run this explicit test.");
        }
        if (string.IsNullOrWhiteSpace(chartsRoot) || !Directory.Exists(chartsRoot))
        {
            Assert.Ignore("Set MARISA_TEST_CHARTS_ROOT to a local maimai-charts directory to run this explicit test.");
        }

        // Read OpenAi section from config.yaml read-only in memory (never touch bot.db or mutate config.yaml!)
        var yamlText = await File.ReadAllTextAsync(configPath!, Encoding.UTF8);
        var openAiBlock = ExtractYamlSection(yamlText, "openAi");
        var endpoint = ExtractYamlScalar(openAiBlock, "endpoint");
        var apiKey = ExtractYamlScalar(openAiBlock, "apiKey");
        var model = ExtractYamlScalar(openAiBlock, "model");
        Assert.That(endpoint, Is.Not.Null.And.Not.Empty, "Endpoint not found in config.yaml");
        Assert.That(apiKey, Is.Not.Null.And.Not.Empty, "ApiKey not found in config.yaml");
        Assert.That(model, Is.Not.Null.And.Not.Empty, "Model not found in config.yaml");
        TestContext.WriteLine($"Live Gemini config: model={model}");

        var catalog = new Ma2ChartCatalog(chartsRoot!);
        Assert.That(catalog.IsAvailable, Is.True, "Ma2ChartCatalog failed to load");
        var songDb = CreateFixtureSongDb();

        var outDir = Environment.GetEnvironmentVariable("MARISA_QA_OUT_DIR");
        if (string.IsNullOrWhiteSpace(outDir))
        {
            outDir = Path.Combine(Path.GetTempPath(), "marisa-chart-guide-qa");
        }
        Directory.CreateDirectory(outDir);

        var url = OpenAiClient.BuildGeminiStreamGenerateContentUrl(endpoint!, model!);
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(120) };

        async Task RunScenarioAsync(string label, string userQuestion, string pngFileName)
        {
            var calledTools = new List<string>();
            var guideCapture = new MaiMaiChartGuideCapture();

            var rawMaiTools = new MaiMaiChatTools(
                songDb,
                RecommendationDifficultyCatalog.Empty,
                () => new Dictionary<long, IReadOnlyList<MaiMaiSongTitleEntry>>(),
                () => [],
                () => [],
                catalog).BuildTools();

            var rawGuideTool = MaiMaiChartGuideTool.CreateTool(
                songDb,
                () => catalog,
                guideCapture,
                WebApi.RenderHtmlPngBase64);

            // Wrap handlers to record exact tool call trace
            var wrappedTools = new List<GeminiFunctionTool>();
            foreach (var t in rawMaiTools.Append(rawGuideTool))
            {
                var orig = t;
                wrappedTools.Add(orig with
                {
                    Handler = async (args, ct) =>
                    {
                        calledTools.Add($"{orig.Name}({args.ToString(Formatting.None)})");
                        var res = await orig.Handler(args, ct);
                        TestContext.WriteLine($"[{label}] Tool {orig.Name} -> {res.ToString(Formatting.None)}");
                        return res;
                    }
                });
            }

            var initialReq = OpenAiClient.BuildGeminiRequest(
                MarisaChat.SystemPrompt,
                [new ChatTurn("user", userQuestion)],
                ThinkingMode.Low,
                enableWebSearch: false,
                functionTools: wrappedTools);

            var (output, usage, rounds) = await OpenAiClient.ExecuteGeminiToolLoopAsync(
                initialReq,
                wrappedTools,
                async (req, ct) =>
                {
                    using var msg = new HttpRequestMessage(HttpMethod.Post, url);
                    msg.Headers.Add("x-goog-api-key", apiKey!);
                    msg.Content = new StringContent(req.ToString(Formatting.None), Encoding.UTF8, "application/json");
                    using var resp = await http.SendAsync(msg, HttpCompletionOption.ResponseHeadersRead, ct);
                    if (!resp.IsSuccessStatusCode)
                    {
                        var errBody = await resp.Content.ReadAsStringAsync(ct);
                        throw new InvalidOperationException($"Gemini HTTP {(int)resp.StatusCode}: {errBody}");
                    }
                    await using var stream = await resp.Content.ReadAsStreamAsync(ct);
                    return await OpenAiClient.ReadGeminiSseTurnAsync(stream, ct);
                });

            TestContext.WriteLine($"=== [{label}] rounds={rounds}, tokens={usage.TotalTokens} (thoughts={usage.ThoughtsTokens}) ===");
            TestContext.WriteLine($"Tool trace:\n  " + string.Join("\n  ", calledTools));
            TestContext.WriteLine($"Model Reply:\n{output}");

            Assert.That(calledTools.Any(t => t.StartsWith("inspect_maimai_chart(", StringComparison.Ordinal)), Is.True,
                $"[{label}] Model did not call inspect_maimai_chart first!");
            Assert.That(calledTools.Any(t => t.StartsWith("render_maimai_chart_guide(", StringComparison.Ordinal)), Is.True,
                $"[{label}] Model did not call render_maimai_chart_guide!");
            Assert.That(guideCapture.Succeeded, Is.True, $"[{label}] Guide capture did not produce a valid PNG!");
            Assert.That(output, Is.Not.Null.And.Not.Empty);

            var bytes = Convert.FromBase64String(guideCapture.Outcome!.ImageBase64!);
            var savePath = Path.Combine(outDir, pngFileName);
            await File.WriteAllBytesAsync(savePath, bytes);
            TestContext.WriteLine($"[{label}] Saved Live Gemini PNG -> {savePath} ({bytes.Length:N0} bytes, panels={guideCapture.Outcome.PanelCount}, notes={guideCapture.Outcome.NoteCount}, slides={guideCapture.Outcome.SlideCount})");
        }

        try
        {
            var only = Environment.GetEnvironmentVariable("MARISA_LIVE_SCENARIO");
            if (string.IsNullOrWhiteSpace(only) || only.Contains("grandir", StringComparison.OrdinalIgnoreCase))
            {
                await RunScenarioAsync(
                    "Grandir-5连手序",
                    "Grandir 紫谱 1分18秒和1分23秒那两段5连带星星的手序怎么拆？帮我讲一下",
                    "guide-live-gemini.png");
            }

            if (string.IsNullOrWhiteSpace(only) || only.Contains("larva", StringComparison.OrdinalIgnoreCase))
            {
                await RunScenarioAsync(
                    "larva-等号闪电防蹭",
                    "larva 紫谱 1分50秒那个交叉等号星和后面的闪电绝赞老是蹭断，怎么防蹭？配图讲讲",
                    "guide-live-gemini-larva.png");
            }

            if (string.IsNullOrWhiteSpace(only) || only.Contains("disappearance", StringComparison.OrdinalIgnoreCase))
            {
                await RunScenarioAsync(
                    "初音消失-加速圈",
                    "标准谱初音未来的消失紫谱 1分04秒那个加速转圈怎么打？老是跟不上节奏，配图讲讲手序和变速",
                    "guide-live-gemini-disappearance.png");
            }
        }
        finally
        {
            await WebApi.CloseBrowserAsync();
        }
    }

    private static string ExtractYamlSection(string yaml, string sectionKey)
    {
        var m = Regex.Match(yaml, $@"(?ms)^{Regex.Escape(sectionKey)}\s*:\s*\r?\n((?:[ \t]+[^\r\n]*\r?\n?)*)", RegexOptions.IgnoreCase);
        return m.Success ? m.Groups[1].Value : yaml;
    }

    private static string? ExtractYamlScalar(string yaml, string key)
    {
        var m = Regex.Match(yaml, $@"(?m)^\s*{Regex.Escape(key)}\s*:\s*['""]?([^'""\r\n#]+)['""]?", RegexOptions.IgnoreCase);
        return m.Success ? m.Groups[1].Value.Trim() : null;
    }
}
