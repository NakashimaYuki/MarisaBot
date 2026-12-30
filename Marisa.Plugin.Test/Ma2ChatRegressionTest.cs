using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Marisa.Plugin.MaiMaiDx;
using Marisa.Plugin.Shared.MaiMaiDx;
using Marisa.Plugin.Shared.Util;
using Marisa.Plugin.Shared.Util.SongDb;
using Microsoft.Extensions.DependencyInjection;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using NUnit.Framework;

namespace Marisa.Plugin.Test;

[TestFixture, Category("Ma2Offline"), NonParallelizable]
public class Ma2ChatRegressionTest
{
    private const string Inspect = "inspect_maimai_chart", Find = "find_maimai_patterns";
    private const string Question = "查一下 sakura fubuki 里面所有非匀速圈的速度变化";
    private const string Spin = """{"query":"sakura fubuki","view":"matches","preset":"spin_family"}""";
    private string _root = null!, _source = null!;
    private Ma2ChartCatalog _catalog = null!;
    private ServiceProvider _provider = null!;
    private SongDb<MaiMaiSong> _songs = null!;
    private int _calls;
    private readonly List<JObject> _results = [];
    private MaiMaiChartGuideCapture _guide = null!;
    private int _solves;
    private bool _timeout;

    [SetUp]
    public void Setup()
    {
        _root = Directory.CreateTempSubdirectory("ma2-sse-").FullName;
        _source = Directory.CreateDirectory(Path.Combine(_root, "source")).FullName;
        _catalog = new(_source, Path.Combine(_root, "index"));
        _timeout = false;
        _solves = 0;
        var names = new[] { (592, "Sakura Fubuki"), (9, "Solo"), (12, "Twins"), (10012, "Twins"), (50, "Buddy") };
        var manifest = new List<Ma2ManifestSong>();
        foreach (var (id, title) in names)
        {
            var charts = new List<Ma2ManifestChart>();
            foreach (var side in id == 50 ? new[] { "_L", "_R" } : new[] { "" })
            {
                var file = $"{id}{side}.ma2";
                charts.Add(new() { DiffIdx = 3, File = file, Level = 13, LevelDecimal = 9 });
                File.WriteAllText(Path.Combine(_source, file), id == 592 ? Ma2IncidentTest.Snapshot(592) :
                    "BPM_DEF 175\nRESOLUTION 384\nBPM 0 0 175\nSTR 1 0 0\nSI_ 1 0 0 96 24 4\nTAP 1 96 3\nTAP 1 96 7\nTAP 2 0 1\n");
            }
            manifest.Add(new() { Id = id, Title = title, Bpm = 175, Charts = [.. charts] });
        }
        File.WriteAllText(Path.Combine(_source, "manifest.json"), JsonConvert.SerializeObject(manifest));
        var aliases = Path.Combine(_root, "aliases.tsv");
        File.WriteAllText(aliases, "Solo\t混名\nSakura Fubuki\t混名\t樱吹雪\n");
        _songs = new(aliases, Path.Combine(_root, "extra.tsv"), () => names.Select(s => Ma2ChartCatalogTest.MakeSong(
            s.Item1, s.Item2, s.Item1 >= 10000 ? "DX" : "SD", "fixture", 175, "PiNK", [5, 8, 12, 13.9])).ToList());
        _provider = new ServiceCollection().AddSingleton(_songs).BuildServiceProvider();
    }

    [TearDown]
    public void Clean()
    {
        _catalog.Index.Dispose();
        _provider.Dispose();
        Directory.Delete(_root, true);
    }

    private async Task<string> Chat(ChartReplyContext ctx, string name, string json, string answer = "已按条件核对。",
        Func<JObject, (string Name, JObject Args)>? followUp = null, BotCardSnapshot? quote = null)
    {
        _guide = new();
        _results.Clear();
        _calls = 0;
        var tools = MarisaChat.BuildReplyTools(_provider, 1, [], [], new(), _guide, endpointOverride: "offline",
            chartCatalogProvider: () => _catalog, chartContext: ctx,
            playerContext: new(1, [], CurrentUserPrompt: ctx.Intent, QuotedCardSnapshot: quote),
            renderHtmlPngAsync: (html, _, _) => Task.FromResult(Convert.ToBase64String(Encoding.UTF8.GetBytes(html))),
            chartSolveOptions: new()
            {
                Timeout = TimeSpan.FromMilliseconds(_timeout ? 40 : 4000),
                CustomPlanner = (chart, options, token) =>
                {
                    _solves++;
                    if (_timeout) token.WaitHandle.WaitOne(1500);
                    token.ThrowIfCancellationRequested();
                    return MaiPlay.Core.HumanPlanner.Plan(chart, options, token);
                }
            });
        var turns = new List<ChatTurn> { new("user", ctx.Intent) };
        if (await ctx.ReviewQuotedAsync(tools) is { } review)
            turns.Add(new("user", review.ToString(Formatting.None)));
        var actual = tools.Select(t => t with
        {
            Handler = async (args, ct) =>
            {
                var reply = await t.Handler(args, ct);
                _results.Add(reply);
                return reply;
            }
        }).ToList();
        var request = OpenAiClient.BuildGeminiRequest(MarisaChat.SystemPrompt, turns, ThinkingMode.Low, false, actual);
        var loop = await OpenAiClient.ExecuteGeminiToolLoopAsync(request, actual, async (req, _) =>
        {
            _calls++;
            JObject part;
            if (_calls > 1)
            {
                var response = req["contents"]!.Last!["parts"]![0]!["functionResponse"]!["response"]!["result"];
                Assert.That(JToken.DeepEquals(response, _results[^1]), Is.True, "The SSE tool result must survive without preview truncation");
            }
            if (_calls == 1 || _calls == 2 && followUp != null)
            {
                var call = _calls == 1 ? (name, JObject.Parse(json)) : followUp!(_results[^1]);
                part = new JObject { ["functionCall"] = new JObject { ["name"] = call.Item1, ["args"] = call.Item2 },
                    ["thoughtSignature"] = "fixture" };
            }
            else part = new JObject { ["text"] = answer };
            var data = JsonConvert.SerializeObject(new { candidates = new[] { new { content = new { role = "model", parts = new[] { part } }, finishReason = "STOP" } } });
            await using var stream = new MemoryStream(Encoding.UTF8.GetBytes($"data: {data}\n\n"));
            return await OpenAiClient.ReadGeminiSseTurnAsync(stream);
        });
        Assert.That(_results, Is.Not.Empty);
        return ctx.Finish(loop.Output);
    }

    private JObject Result => _results.Last();

    [Test]
    public async Task SakuraAll()
    {
        var output = await Chat(new(Question), Inspect, Spin, "误答");
        Assert.That(_calls, Is.EqualTo(1));
        Assert.That((bool?)Result["shortCircuit"], Is.True);
        Assert.That(output, Is.EqualTo((string?)Result["terminalOutput"]));
        Assert.That(output, Does.Contain("1:31.543").And.Contain("1+5双绝赞").And.Contain("直接接双押扫，减速")
            .And.Contain("32分→16分").And.Contain("1:53.657").And.Contain("3+7").And.Contain("16分→24分"));
        Assert.That(output.Split("隔一拍").Length, Is.EqualTo(3));
        Assert.That(output, Does.Not.Match(@"[*#_\x60]"));
        Assert.That(Result["items"]!.Select(x => (string?)x["id"]), Is.EqualTo(new[] { "S1", "S2", "S3", "S4" }));
        Assert.That(_solves, Is.Zero);
        Result.Remove("shortCircuit");
        Result.Remove("terminalOutput");
        int bytes = Encoding.UTF8.GetByteCount(Result.ToString(Formatting.None));
        TestContext.Progress.WriteLine($"592/3 spin_family@1: {bytes} UTF-8 bytes");
        Assert.That(bytes, Is.LessThanOrEqualTo(2100));
    }

    [Test]
    public async Task NarrowAcceleration()
    {
        const string narrow = """{"song_id":592,"where":[{"op":"rotate","width":1,"min_steps":8,"max_dt":16,"speed":"up"}]}""";
        await Chat(new("只查单押圈内加速"), Inspect, narrow);
        Assert.That((string?)Result["status"], Is.EqualTo("no_match"));
        var text = await Chat(new(Question), Inspect, narrow, "没有");
        Assert.That((string?)Result["plan"], Is.EqualTo("spin_family@1"));
        Assert.That(text, Does.Contain("减速").And.Contain("加速"));
        var repaired = await Chat(new(Question), Inspect, """{"song_id":592,"preset":"accel_spin"}""");
        Assert.That(repaired, Is.EqualTo(text));
    }

    [Test]
    public async Task QuoteReopensSource()
    {
        var previous = new ChartReplyContext(Question);
        await Chat(previous, Inspect, Spin);
        previous.Record(7, 55, "全谱匀速，没有变速圈");
        Assert.That(new ChartReplyContext("说错了吧", 8, 55).SelectedChart, Is.Null);
        var before = previous.SourceHash;
        File.AppendAllText(Path.Combine(_source, "592.ma2"), "\n");
        var ctx = new ChartReplyContext("不对，漏了收圈吧", 7, 55);
        var reply = await Chat(ctx, Inspect, """{"song_id":592,"view":"source","passage":"b66:276-b66:300"}""", "是你手感的问题");
        Assert.That(Result["items"]![1]!["lines"]!.Count(), Is.EqualTo(2));
        Assert.That(ctx.SourceHash, Is.Not.EqualTo(before));
        Assert.That(reply, Does.Contain("说错了").And.Contain("双绝赞").And.Not.Contain("手感"));
    }

    [Test]
    public async Task Alias()
    {
        await Chat(new("混名是哪张谱"), Inspect, """{"query":"混名"}""");
        Assert.That((string?)Result["status"], Is.EqualTo("ambiguous"));
        Assert.That(Result["candidates"]!.Count(), Is.EqualTo(2));
    }

    [Test]
    public async Task SameTitleAndBuddy()
    {
        foreach (var title in new[] { "Twins", "Buddy" })
        {
            await Chat(new(title), Inspect, new JObject { ["query"] = title }.ToString());
            Assert.That((string?)Result["status"], Is.EqualTo("ambiguous"));
            Assert.That(Result["candidates"]!.Count(), Is.EqualTo(2));
        }
        await Chat(new("左边"), Inspect, """{"song_id":50,"side":"L"}""");
        Assert.That((string?)Result["chart"]?["key"], Is.EqualTo("50/3/L"));
        Assert.That(_catalog.Score(50, 3), Is.Null);
    }

    [Test]
    public async Task Building()
    {
        using var start = new ManualResetEventSlim();
        using var resume = new ManualResetEventSlim();
        var build = _catalog.Index.StartAsync(() =>
        {
            start.Set();
            resume.Wait(TimeSpan.FromSeconds(20));
            return new Dictionary<long, Ma2SongIdentity>();
        });
        try
        {
            Assert.That(start.Wait(TimeSpan.FromSeconds(5)), Is.True);
            await Chat(new("查谱库和单谱"), Find, """{"preset":"spin_family"}""",
                followUp: _ => (Inspect, JObject.Parse(Spin)));
            Assert.That((string?)_results[0]["status"], Is.EqualTo("building"));
            Assert.That((string?)Result["status"], Is.EqualTo("ok"));
        }
        finally { resume.Set(); await build; }
    }

    [Test]
    public async Task NoMatchOnlyWithinPlan()
    {
        var text = await Chat(new("找闪电"), Inspect, """{"song_id":9,"preset":"thunder"}""", "全谱没有任何滑条。");
        Assert.That((string?)Result["status"], Is.EqualTo("no_match"));
        Assert.That((int?)Result["coverage"]?["unknown"], Is.Zero);
        Assert.That((string?)Result["coverage"]?["scan"], Is.EqualTo("complete"));
        Assert.That(text, Does.Contain("范围和条件").And.Not.Contain("没有任何"));
        File.AppendAllText(Path.Combine(_source, "9.ma2"), "\nSI_ bad");
        await Chat(new("找闪电"), Inspect, """{"song_id":9,"preset":"thunder"}""");
        Assert.That((string?)Result["status"], Is.EqualTo("partial"));
    }

    [Test]
    public async Task FrameCursor()
    {
        await Chat(new("看原谱"), Inspect, """{"song_id":592,"view":"frames","passage":"b66:288-b67:0","limit":1}""",
            followUp: r => (Inspect, new JObject { ["cursor"] = r["next"] }));
        Assert.That(_results.Count, Is.EqualTo(2));
        Assert.That(_results.All(r => r["items"]![0]!["heads"]!.Count() == 2), Is.True);
        Assert.That((long?)Result["items"]![0]!["tick"] - (long?)_results[0]["items"]![0]!["tick"], Is.EqualTo(24));
    }

    [Test]
    public async Task HandsPaged()
    {
        await Chat(new("这段怎么打"), Inspect, """{"song_id":592,"view":"hands","passage":"b66:0-b67:0"}""",
            followUp: r => (Inspect, new JObject { ["cursor"] = r["next"] }));
        Assert.That(_results.Count, Is.EqualTo(2));
        var first = _results[0];
        Assert.That((string?)first["verification"]?["scope"], Is.EqualTo("page"));
        Assert.That((int?)first["verification"]?["pages"], Is.EqualTo(2));
        Assert.That((bool?)first["coverage"]?["page_complete"], Is.False);
        Assert.That((int?)Result["verification"]?["page"], Is.EqualTo(2));
        Assert.That((int?)first["verification"]?["targetNotes"] + (int?)Result["verification"]?["targetNotes"], Is.EqualTo(34));
        Assert.That(first["verification"]!["nextGroup"]!.Values<int>(), Is.EquivalentTo(
            Result["items"]![0]!.Take(2).SelectMany(n => n[4]!.Values<int>())));
    }

    [Test]
    public async Task Timeout()
    {
        _timeout = true;
        var output = await Chat(new("怎么打"), Inspect, """{"song_id":9,"view":"hands","passage":"m1-m2"}""", "验证通过，左手接。");
        Assert.That(output, Does.Contain("还没验证").And.Not.Contain("左手接"));
        Assert.That((string?)Result["verification"]?["tier"], Is.EqualTo("LosslessTimelineOnly"));
        Assert.That((bool?)Result["verification"]?["timedOut"], Is.True);
        Assert.That(Result["items"]![0]!.All(n => (string?)n[2] == ""), Is.True);
    }

    [Test]
    public async Task GuideAndRefine()
    {
        var ctx = new ChartReplyContext("画张手序图");
        await Chat(ctx, Inspect, Spin, followUp: r => (MaiMaiChartGuideTool.ToolName,
            new JObject { ["evidence_id"] = r["items"]![3]!["id"] }));
        var state = _guide.Outcome!.CompiledState!;
        Assert.That(state.Notes[0].AbsTick, Is.EqualTo(82 * 384 + 288));
        var snap = MaiMaiChartGuideTool.BuildCardSnapshot(_guide.Outcome, null, null, DateTimeOffset.UtcNow);
        await Chat(new("改成左手"), MaiMaiChartGuideTool.ToolName,
            """{"refine_quoted":true,"hand_overrides":["#1=L"]}""", quote: snap);
        var refined = _guide.Outcome!.CompiledState!;
        Assert.That(refined.Notes[0].EffectiveHand, Is.EqualTo("L"));
        Assert.That(refined.Notes.SelectMany(n => n.EventIds), Is.EqualTo(state.Notes.SelectMany(n => n.EventIds)));
    }

    [Test]
    public async Task QualitativeOnly()
    {
        const string modelReply = "这首紫谱定数13.9，难点在1:31附近的收圈接扫放慢和尾杀双押扫加速，控速和防蹭都很吃手感。";
        var text = await Chat(new("紫谱难点在哪"), "get_maimai_song_detail", """{"song_id":592}""", modelReply);
        var profileData = (JObject)Result["charts"]![3]!["chartProfile"]!;
        var profile = string.Join(" ", profileData.Properties().Where(p => p.Name is not ("danCourses" or "source")).Select(p => p.Value));
        Assert.That(profile, Does.Contain("收圈接扫放慢").And.Contain("双押扫加速").And.Not.Match(@"\d|防蹭|百分比|NPS"));
        Assert.That(Result.ToString(), Does.Not.Match("antiRub|trueBreak|exBreak|fitting"));
        Assert.That(text, Is.EqualTo(modelReply));
        Assert.That(_solves, Is.Zero);
    }

    [Test]
    public async Task UnverifiedHandsDoesNotTriggerOnApproxZuoYou()
    {
        _timeout = true;
        const string approxReply = "这段爆发在1分30秒左右，因为没解出完整手序，建议先看录像熟悉节奏。";
        var output = await Chat(new("怎么打"), Inspect, """{"song_id":9,"view":"hands","passage":"m1-m2"}""", approxReply);
        Assert.That(output, Is.EqualTo(approxReply));
    }

    [Test]
    public async Task StrictContracts_AllPresetsAndNoImplicitSolves()
    {
        var ctx = new ChartReplyContext();
        var tools = new MaiMaiChartInspectionTools(_songs, _catalog, ctx, new()
        {
            CustomPlanner = (_, _, _) => { _solves++; throw new InvalidOperationException(); }
        }).BuildTools().ToDictionary(t => t.Name);
        foreach (var json in new[]
        {
            """{"query":"Solo","song_id":9}""", """{"song_id":9,"side":"left"}""",
            """{"song_id":9,"view":"matches"}""", """{"song_id":9,"view":"hands"}""",
            """{"evidence_id":"bad","level_index":3}""", """{"cursor":"bad","limit":1}""",
            """{"song_id":9,"where":[{"op":"slide"}],"preset":"fast_slide"}""",
            """{"song_id":9,"where":[{"op":"rotate","link":"shared"}]}""",
            """{"song_id":9,"preset":"accel_spin"}""", """{"song_id":9,"passage":"not a time"}""",
            """{"song_id":9,"where":[{"op":"slide","oops":1}]}""",
            """{"song_id":9,"view":"slides","limit":65}""", """{"song_id":9,"pattern":"wifi"}"""
        })
            Assert.That((string?)(await tools[Inspect].Handler(JObject.Parse(json), default))["status"], Is.EqualTo("invalid"), json);
        foreach (var preset in tools[Inspect].ParametersSchema["properties"]!["preset"]!["enum"]!)
        {
            var answer = await tools[Inspect].Handler(new JObject { ["song_id"] = 9, ["preset"] = preset }, default);
            Assert.That((string?)answer["status"], Is.AnyOf("ok", "no_match"), preset.ToString());
        }
        foreach (var view in new[] { "overview", "clock", "frames", "source", "simai", "slides" })
        {
            var answer = await tools[Inspect].Handler(new JObject { ["chart_key"] = "9/3/solo", ["view"] = view }, default);
            Assert.That((string?)answer["status"], Is.EqualTo("ok"));
        }
        var guide = MaiMaiChartGuideTool.CreateTool(_songs, () => _catalog, new());
        var narrow = await guide.Handler(JObject.Parse("""{"song_id":9,"passage":"accel_spin"}"""), default);
        Assert.That((string?)narrow["status"], Is.EqualTo("no_match"));
        var mixed = await guide.Handler(JObject.Parse("""{"song_id":9,"refine_quoted":true}"""), default);
        Assert.That((string?)mixed["status"], Is.EqualTo("invalid"));
        Assert.That(_solves, Is.Zero);
    }

    [Test]
    public async Task CursorAndEvidenceAreBoundToRequestAndSource()
    {
        var ctx = new ChartReplyContext();
        var inspect = new MaiMaiChartInspectionTools(_songs, _catalog, ctx);
        var first = await inspect.InspectAsync(JObject.Parse("""{"song_id":592,"preset":"spin_family","limit":1}"""));
        var cursor = new JObject { ["cursor"] = first["next"] };
        var evidence = new JObject { ["evidence_id"] = first["items"]![0]!["evidence_id"] };
        foreach (var query in new[] { cursor, evidence })
        {
            var stranger = new MaiMaiChartInspectionTools(_songs, _catalog, new());
            Assert.That((string?)(await stranger.InspectAsync(query))["status"], Is.EqualTo("stale"));
        }
        var second = await inspect.InspectAsync(cursor);
        Assert.That((string?)second["items"]?[0]?["id"], Is.EqualTo("S2"));
        File.AppendAllText(Path.Combine(_source, "592.ma2"), "\n");
        foreach (var query in new[] { cursor, evidence })
            Assert.That((string?)(await inspect.InspectAsync(query))["status"], Is.EqualTo("stale"));
    }

    [Test]
    public async Task SingleSlideAndCombination()
    {
        var reply = await Chat(new("这颗星要等多久"), Inspect,
            """{"song_id":9,"view":"slides","passage":"b1:0-b1:120"}""");
        Assert.That(_calls, Is.EqualTo(1));
        Assert.That(reply, Does.Contain("342.86毫秒").And.Contain("85.71毫秒"));
        Assert.That(_solves, Is.Zero);
        await _catalog.Index.StartAsync();
        await Chat(new("全库查短滑"), Find, """
            {"where":[{"op":"slide","tests":[{"field":"shoot_ticks","cmp":"eq","value":24}]}],"order":"fastest_slide","limit":1}
            """, followUp: first => (Find, new JObject { ["cursor"] = first["next"] }));
        Assert.That((string?)Result["status"], Is.EqualTo("ok"));
        Assert.That((string?)Result["items"]?[0]?["chart_key"], Is.Not.EqualTo((string?)_results[0]["items"]?[0]?["chart_key"]));
    }

    [Test]
    public async Task ReplyFifoPreservesNewestAfterThreeHundredMessages()
    {
        var ctx = new ChartReplyContext(Question);
        await Chat(ctx, Inspect, Spin);
        for (int i = 1; i <= 300; i++)
        {
            ctx.Record(2, i);
            Assert.That(new ChartReplyContext("", 2, i).QuotedHint(), Is.Not.Null);
        }
        Assert.That(new ChartReplyContext("", 2, 44).QuotedHint(), Is.Null);
        Assert.That(new ChartReplyContext("", 2, 45).QuotedHint(), Is.Not.Null);
        ctx.Record(2, 45);
        ctx.Record(2, 301);
        Assert.That(new ChartReplyContext("", 2, 45).QuotedHint(), Is.Not.Null);
        Assert.That(new ChartReplyContext("", 2, 46).QuotedHint(), Is.Null);
    }

    [TestCase("592 的变速圈你觉得难吗")]
    [TestCase("变速圈在哪，谱师是谁")]
    public async Task MixedIntentKeepsSecondAnswerAndRemovesMarkdown(string question)
    {
        var reply = await Chat(new(question), Inspect, Spin, "> 1. **[补充回答](reference)**\n2) 练习建议");
        Assert.That(_calls, Is.EqualTo(2));
        Assert.That(Result["shortCircuit"], Is.Null);
        Assert.That(reply, Does.Contain("1:31.543").And.Contain("补充回答\n练习建议").And.Not.Contain("reference"));
        Assert.That(reply, Does.Not.Match(@"[\[\]>*]|\d[.)] "));
    }

    [Test]
    public async Task SpinDenialRequiresActualFamilyPlanAndFullCoverage()
    {
        foreach (var args in new[] { """{"song_id":9,"preset":"thunder"}""",
            """{"song_id":9,"preset":"spin_family","passage":"b1:0-b1:96"}""" })
        {
            await Chat(new("变速圈在哪"), Inspect, args);
            Assert.That(Result["shortCircuit"], Is.Null);
            Assert.That(Result["terminalOutput"], Is.Null);
        }
        await Chat(new("变速圈在哪"), Inspect, """{"song_id":9,"preset":"spin_family"}""");
        Assert.That((bool?)Result["shortCircuit"], Is.True);
        Assert.That((string?)Result["terminalOutput"], Does.Contain("按整圈"));
    }

    [Test]
    public async Task SpinFactsDoNotOverrideSseHandTimeout()
    {
        _timeout = true;
        var text = await Chat(new("592 的变速圈在哪，怎么打"), Inspect, Spin, "> 1. **验证通过**，左手接，右手扫。",
            followUp: r => (Inspect, new JObject { ["view"] = "hands", ["evidence_id"] = r["items"]![2]!["id"] }));
        Assert.That(_calls, Is.EqualTo(3));
        Assert.That((bool?)Result["verification"]?["timedOut"], Is.True);
        Assert.That(text, Does.Contain("1:31.543").And.Contain("还没验证").And.Not.Contain("左手接").And.Not.Contain("验证通过"));
    }

    [Test]
    public async Task EarlierUnverifiedPageAndIncompleteCoverageSurviveLaterSuccess()
    {
        var ctx = new ChartReplyContext("变速圈在哪，手序怎么打");
        ctx.Observe(JObject.Parse("""{"status":"partial","validation":{"tier":"PartialWithGaps","pages":2}}"""));
        var text = await Chat(ctx, Inspect, Spin, "全谱没有别的，整段验证通过，右手接。");
        Assert.That(text, Does.Contain("1:31.543").And.Contain("没查全").And.Contain("这一页").And.Not.Contain("右手接"));
    }

    [Test]
    public async Task OverBudgetAndEmptyChartsCannotYieldNegativeProof()
    {
        var text = await Chat(new("看配置"), Inspect, """
            {"song_id":592,"where":[{"op":"frame"},{"op":"frame","link":"same_chart"},{"op":"frame","link":"same_chart"}]}
            """, "完全没有。");
        Assert.That((string?)Result["status"], Is.AnyOf("unsupported", "partial"));
        Assert.That(text, Does.Contain("没查全"));
        File.WriteAllText(Path.Combine(_source, "9.ma2"), "");
        await Chat(new("变速圈在哪"), Inspect, """{"song_id":9,"preset":"spin_family"}""");
        Assert.That((string?)Result["status"], Is.EqualTo("unavailable"));
        Assert.That(Result["shortCircuit"], Is.Null);
    }

    [Test]
    public async Task CatalogAndDirectMetadataUseSameSourceWithoutIdInference()
    {
        var manifest = Path.Combine(_source, "manifest.json");
        var list = JArray.Parse(File.ReadAllText(manifest));
        list[0]!["charts"]![0]!["levelDecimal"] = 2;
        list[1]!["title"] = "Unlinked";
        File.WriteAllText(manifest, list.ToString());
        await _catalog.Index.StartAsync(() => _songs.SongList.ToDictionary(s => s.Id,
            s => new Ma2SongIdentity(s.Title, s.Type, s.Version, [.. s.Constants])));
        using var lease = _catalog.Index.Acquire()!;
        foreach (var id in new[] { 592, 9 })
        {
            var chart = lease.Charts.Single(c => c.Key.SongId == id);
            await Chat(new("查定数"), Inspect, new JObject { ["song_id"] = id }.ToString());
            Assert.That((double)Result["chart"]!["ds"]!, Is.EqualTo(chart.Ds));
            Assert.That((string?)Result["chart"]!["type"], Is.EqualTo(chart.ChartType));
            Assert.That(chart.DsSource, Is.EqualTo(id == 592 ? "cn" : "manifest"));
            Assert.That(chart.ChartType, Is.EqualTo(id == 592 ? "SD" : "unknown"));
            if (id == 592) Assert.That((chart.CnDs, chart.ManifestDs), Is.EqualTo((13.9, 13.2)));
        }
    }

    [TestCase("panels")]
    [TestCase("steps")]
    [TestCase("slides")]
    public async Task RegisteredGuideRejectsUndeclaredManualArguments(string field)
    {
        await Chat(new("出图"), MaiMaiChartGuideTool.ToolName,
            new JObject { ["song_id"] = 9, [field] = new JArray(new JObject { ["key"] = "1", ["hand"] = "L" }) }.ToString());
        Assert.That((string?)Result["status"], Is.EqualTo("invalid"));
        Assert.That(_guide.Outcome, Is.Null);
        Assert.That(_solves, Is.Zero);
    }

    [Test]
    public async Task SpeedGuideRejectsUniformControlEvenByEvidenceId()
    {
        var reply = await Chat(new("给我画变速圈的手序"), Inspect, Spin,
            followUp: r => (MaiMaiChartGuideTool.ToolName, new JObject { ["evidence_id"] = r["items"]![0]!["id"] }));
        Assert.That((string?)Result["status"], Is.EqualTo("no_match"), reply);
        Assert.That(_solves, Is.Zero);
        Assert.That(_guide.Outcome, Is.Null);
    }

    [Test]
    public async Task ResetBetweenToolCallsKeepsOriginalManifestWithinReply()
    {
        var ctx = new ChartReplyContext();
        var before = new MaiMaiChartInspectionTools(_songs, _catalog, ctx);
        var args = JObject.Parse("""{"song_id":9}""");
        var response = await before.InspectAsync(args);
        var manifest = Path.Combine(_source, "manifest.json");
        File.WriteAllText(manifest, File.ReadAllText(manifest).Replace("Solo", "Renamed"));
        _catalog.Reset();
        var after = new MaiMaiChartInspectionTools(_songs, _catalog, ctx);
        Assert.That((string?)(await after.InspectAsync(args))["chart"]?["title"], Is.EqualTo((string?)response["chart"]?["title"]));
        var fresh = new MaiMaiChartInspectionTools(_songs, _catalog, new());
        Assert.That((string?)(await fresh.InspectAsync(args))["chart"]?["title"], Is.EqualTo("Renamed"));
    }
}
