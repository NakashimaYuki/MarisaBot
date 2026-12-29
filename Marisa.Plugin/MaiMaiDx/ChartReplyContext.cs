using System.Globalization;
using System.Text.RegularExpressions;
using Marisa.Plugin.Shared.MaiMaiDx;
using Newtonsoft.Json.Linq;
using Marisa.Plugin.Shared.Util;

namespace Marisa.Plugin.MaiMaiDx;

// Only immutable identifiers cross requests. Neither documents nor tool delegates enter the reply cache.
public sealed class ChartReplyContext
{
    internal sealed record Reference(ChartKey Key, string Hash, Ma2PatternPlan Plan, string Id);
    internal sealed record Continuation(bool Find, string Arguments, string Session, DateTimeOffset Expires,
        ChartKey? Key = null, string? Hash = null, int Offset = 0, EvidenceCursor? Search = null);
    private sealed record Snapshot(ChartKey? Key, string? Hash, string Query, string Intent, bool Denied,
        Dictionary<string, Reference> References, Dictionary<string, Continuation> Cursors, DateTimeOffset Expires);
    private static readonly LinkedList<(long Location, long Message)> Order = [];
    private static readonly Dictionary<(long Location, long Message),
        (Snapshot Data, LinkedListNode<(long Location, long Message)> Node)> Replies = [];
    private readonly Snapshot? _quoted;
    private readonly Dictionary<Ma2ChartCatalog, Ma2CatalogSnapshot> _catalogs = [];
    internal Ma2CatalogSnapshot Capture(Ma2ChartCatalog catalog)
    {
        if (!_catalogs.TryGetValue(catalog, out var snapshot))
            _catalogs.Add(catalog, snapshot = catalog.Capture());
        return snapshot;
    }
    internal readonly Dictionary<string, Reference> References = new(StringComparer.Ordinal);
    internal readonly Dictionary<string, Continuation> Cursors = new(StringComparer.Ordinal);
    internal string Session { get; } = Guid.NewGuid().ToString("N");
    public ChartKey? SelectedChart { get; private set; }
    public string? SourceHash { get; private set; }
    public string Intent { get; }
    public List<PatternEvidence> Evidence { get; } = [];
    public IReadOnlyList<PatternEvidence> Supplemental { get; internal set; } = [];
    public CoverageInfo? Coverage { get; private set; }
    private string _query = "";
    private readonly List<string> _requiredFacts = [];
    private sealed record Observation(string? Status, bool Incomplete, bool UnverifiedHands, bool SinglePage);
    private readonly List<Observation> _observations = [];
    private string? _qualitative;
    private Ma2PatternPlan? _plan;
    private bool _terminal;
    internal bool QualitativeOnly => Regex.IsMatch(Intent, "手感|难点|打起来") &&
        !Regex.IsMatch(Intent, "统计|多少|几条|定数|转化率|绝赞|数字|拟合|排名|手序|速度|节奏|时值|怎么打|比较|推荐|对比|练习|出图|画");

    internal JObject Observe(JObject result, bool hands = false)
    {
        var status = (string?)result["status"];
        var validation = result["validation"] as JObject ?? result["verification"] as JObject;
        bool incomplete = status is "building" or "partial" or "unsupported" or "stale" or "unavailable" or
            "invalid" or "not_found" or "ambiguous" || (int?)result["coverage"]?["unknown"] > 0;
        bool unverified = validation != null
            ? (string?)validation["tier"] != "Verified240Hz" || (bool?)validation["timedOut"] == true ||
              validation["gapIds"] is JArray { Count: > 0 } || (string?)validation["basis"] == "manual"
            : hands && (bool?)result["alreadyRendered"] != true;
        _observations.Add(new(status, incomplete, unverified, (int?)validation?["pages"] > 1));
        return result;
    }

    internal void RememberProfile(JObject detail, JObject args)
    {
        if (!QualitativeOnly || detail["charts"] is not JArray charts) return;
        var level = Intent.Contains("白谱") ? 4 : Intent.Contains("红谱") ? 2 : 3;
        if ((string?)args["query"] is { Length: > 0 } query &&
            PlateData.TryStripDifficultyAffix(query.AsMemory(), out var inferred, out _)) level = inferred;
        var profile = charts.ElementAtOrDefault(level)?["chartProfile"];
        if (profile == null) return;
        var highlights = profile["keyHighlights"]?.Values<string>().ToArray();
        var traits = profile["prominentTraits"]?.Values<string>().Take(2).ToArray();
        if (highlights is { Length: > 0 }) _qualitative = string.Join("，", highlights) + "。";
        else if (traits is { Length: > 0 }) _qualitative = $"主要留意{string.Join("和", traits)}。";
        else if (profile["pace"] != null) _qualitative = profile["pace"] + "。";
    }
    internal bool SpinQuestion => Regex.IsMatch(Intent, @"(?:非匀速|不匀速|变速|加减速).{0,6}圈|圈.{0,12}(变速|速度变化|加减速|非匀速)");
    internal string? SpeedSelector => SpinQuestion ? "变速圈" : Intent.Contains("加速圈") ? "加速圈" :
        Intent.Contains("减速圈") ? "减速圈" : null;
    internal bool All => Regex.IsMatch(Intent, "所有|全部|每一|整首|全曲");
    private bool SingleFact(Ma2Document doc, string view, string? chartTitle)
    {
        var prompt = Intent;
        if (Challenge)
        {
            if (!Regex.IsMatch(prompt[(_quoted!.Intent.Length + 1)..], @"^(?:不对[，, ]*)?(?:说错了吧|漏了收圈吧|再核对一下|确定吗|真的没有吗)[？?。！!]*$"))
                return false;
            prompt = _quoted.Intent;
        }
        var query = JObject.Parse(_query);
        var id = doc.Key.SongId.ToString(CultureInfo.InvariantCulture);
        string? title = (string?)query["query"];
        var subjects = new[] { id, id + "/" + doc.Key.DiffIdx, chartTitle, title }
            .Where(s => !string.IsNullOrWhiteSpace(s) && !Regex.IsMatch(s, @"[，,。？！?!、\n]"))
            .Select(s => Regex.Escape(Regex.Replace(s!, @"\s+", "")));
        var prefix = @"^(?:请|帮我)?(?:查一下|查查|查|找一下|找)?(?:(?:" + string.Join("|", subjects) +
            @")(?:紫谱|白谱|红谱)?(?:里面|里|中|的)?)?";
        var fact = view == "slides"
            ? @"(?:这颗|这个|这条)?(?:星星?|滑条)(?:要|需要)?(?:等多久|等几分|滑多久|多长|多快|时值是多少)"
            : @"(?:所有|全部|全曲|整首)?(?:非匀速|不匀速|变速|加减速)(?:转)?圈(?:的速度变化|在哪(?:里)?|有哪些|有几处|有几个|是什么时候|怎么变速)?";
        return Regex.IsMatch(Regex.Replace(prompt, @"\s+", ""), prefix + fact + @"[？?。！!]*$",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    }

    internal bool Challenge => _quoted != null && Regex.IsMatch(Intent, "错|漏|不对|确定|胡说|复查|再看|明明|再核|质疑|瞎说|扯|真的|没有吗");

    public ChartReplyContext(string prompt = "", long location = 0, long? quotedMessage = null)
    {
        lock (Replies)
        {
            Expire();
            if (quotedMessage.HasValue && Replies.TryGetValue((location, quotedMessage.Value), out var found))
            {
                var previous = found.Data;
                _quoted = previous;
                foreach (var pair in previous.References) References[pair.Key] = pair.Value;
                foreach (var pair in previous.Cursors) Cursors[pair.Key] = pair.Value;
            }
        }
        Intent = prompt;
        if (Challenge) Intent = _quoted!.Intent + "\n" + prompt;
    }

    private static void Expire()
    {
        var now = DateTimeOffset.UtcNow;
        while (Order.First is { } first && Replies[first.Value].Data.Expires <= now)
        {
            Replies.Remove(first.Value);
            Order.RemoveFirst();
        }
    }

    public void Record(long location, long message, string? sent = null)
    {
        lock (Replies)
        {
            Expire();
            var key = (location, message);
            Snapshot? data = _quoted;
            if (SelectedChart != null || References.Count > 0 || Cursors.Count > 0)
            {
                bool denied = sent != null && Regex.IsMatch(sent, "全谱匀速|没有|没找到|没变速|都是匀速|全程匀速");
                data = new(SelectedChart ?? _quoted?.Key, SourceHash ?? _quoted?.Hash,
                    _query.Length > 0 ? _query : _quoted?.Query ?? "", Intent, denied,
                    References.TakeLast(128).ToDictionary(), Cursors.TakeLast(16).ToDictionary(),
                    DateTimeOffset.UtcNow.AddHours(6));
            }
            if (data == null) return;
            if (Replies.Remove(key, out var existing)) Order.Remove(existing.Node);
            Replies.Add(key, (data with { Expires = DateTimeOffset.UtcNow.AddHours(6) }, Order.AddLast(key)));
            while (Replies.Count > 256)
            {
                Replies.Remove(Order.First!.Value);
                Order.RemoveFirst();
            }
        }
    }

    public string? QuotedHint()
    {
        if (_quoted == null) return null;
        var key = _quoted.Key is { } selected ? MaiMaiChartInspectionTools.Key(selected) : "";
        var ids = _quoted.References.Where(pair => _quoted.Key == null ||
                pair.Value.Key == _quoted.Key && pair.Value.Hash == _quoted.Hash)
            .GroupBy(p => p.Value.Id).Take(12).Select(g => g.Last().Key);
        return $"引用谱面 chart_key={key}，上轮 evidence_id 按顺序为 {string.Join("、", ids)}。请按需复查，不要输出内部编号。";
    }

    public async Task<JObject?> ReviewQuotedAsync(IEnumerable<GeminiFunctionTool> tools, CancellationToken ct = default)
    {
        if (Recheck() is not { } args || tools.FirstOrDefault(t => t.Name == MaiMaiChartInspectionTools.InspectName) is not { } inspect)
            return null;
        return await inspect.Handler(args, ct);
    }

    private JObject? Recheck()
    {
        if (!Challenge || _quoted?.Key is not { } key || _quoted.Query.Length == 0) return null;
        var query = JObject.Parse(_quoted.Query);
        if ((string?)query["evidence_id"] is { } id && References.TryGetValue(id, out var reference) &&
            reference.Hash == _quoted.Hash && !SpinQuestion)
        {
            if ((string?)query["view"] == "hands") query["view"] = "frames";
            return query;
        }
        foreach (var field in new[] { "query", "song_id", "side", "level_index", "evidence_id" }) query.Remove(field);
        query["chart_key"] = MaiMaiChartInspectionTools.Key(key);
        if (query["view"]?.ToString() == "hands") query["view"] = "frames";
        if (SpinQuestion)
        {
            query.Remove("passage");
            query.Remove("where");
            query.Remove("channel");
            query["view"] = "matches";
            query["preset"] = "spin_family";
        }
        return query;
    }

    internal void Select(Ma2Document doc, JObject args, CoverageInfo coverage, Ma2PatternPlan? plan,
        IReadOnlyList<PatternEvidence> hits)
    {
        SelectedChart = doc.Key;
        SourceHash = doc.SourceHash;
        _query = args.ToString(Newtonsoft.Json.Formatting.None);
        Coverage = coverage;
        _plan = plan;
        Evidence.Clear();
        Evidence.AddRange(hits);
        if (plan == null) return;
        if (plan.Preset == PatternPreset.SpinFamily)
            foreach (var alias in References.Keys.Where(k => k.StartsWith('S')).ToList()) References.Remove(alias);
        for (int i = 0; i < hits.Count; i++)
        {
            var hit = hits[i];
            var reference = new Reference(doc.Key, doc.SourceHash, plan, hit.EvidenceId);
            References[hit.EvidenceId] = reference;
            if (plan.Preset == PatternPreset.SpinFamily) References[$"S{i + 1}"] = reference;
        }
    }

    internal void Answer(JObject result, Ma2Document doc, string view, IReadOnlyList<SlideTrack>? tracks = null)
    {
        if (Coverage?.Complete != true || QualitativeOnly) return;
        string? facts = null;
        if (SpinQuestion && view == "matches" && _plan?.Preset == PatternPreset.SpinFamily &&
            (string?)result["plan"] == _plan.Version && Coverage.StartTick == 0 && Coverage.EndTick == doc.LastTick &&
            Coverage.Eligible == 1 && Coverage.Verified == 1 && Coverage.Total == Evidence.Count &&
            (Evidence.Count == 0
                ? (string?)result["status"] == "no_match" && (string?)result["coverage"]?["scan"] == "complete"
                : Evidence.All(e => e.PlanVersion == _plan.Version && e.Chart == doc.Key && e.SourceHash == doc.SourceHash)))
        {
            facts = Evidence.Count == 0 ? "按整圈、圈接扫和独立变速扫这几个条件没找到。"
                : string.Join("\n", Evidence.Select(e => SpinText(doc, e)));
        }
        else if (view == "slides" && tracks is [{ Segments.Length: 1 } track] &&
            Regex.IsMatch(Intent, "(星|滑).*(等|多久|时值|多长|毫秒|几分|多快)"))
        {
            var s = track.Root;
            facts = $"{At(doc, s.WrittenTick)}的{s.StartButton}号星等{s.WaitMs:0.##}毫秒，" +
                $"滑到{s.EndButton}号用{s.ShootMs:0.##}毫秒。";
        }
        if (facts == null) return;
        if (Challenge)
        {
            bool corrected = _quoted!.Denied && (Evidence.Any(e => e.Transitions.Any(t => Math.Abs(t.SpeedRatio - 1) > 1e-7))
                || tracks?.Count == 1);
            facts = (corrected ? "刚才我说错了，重新核过原谱了。\n" : "我又查了原谱和前后几组。\n") + facts;
        }
        if (!_requiredFacts.Contains(facts)) _requiredFacts.Add(facts);
        if (!SingleFact(doc, view, (string?)result["chart"]?["title"]) || _observations.Count != 0) return;
        _terminal = true;
        result["shortCircuit"] = true;
        result["terminalOutput"] = facts;
        if (System.Text.Encoding.UTF8.GetByteCount(result.ToString(Newtonsoft.Json.Formatting.None)) > 3000)
        {
            // A terminal answer goes straight to the sender. The model never receives a cut preview.
            result["items"] = new JArray();
            result["coverage"]!["page_complete"] = false;
            result.Remove("units");
            if (System.Text.Encoding.UTF8.GetByteCount(facts) > 2000)
                result["terminalOutput"] = Messages(facts).First();
        }
    }

    public IEnumerable<string> Messages(string reply)
    {
        if (_requiredFacts.Count == 0 || reply.Length <= 700) { yield return reply; yield break; }
        var parts = new List<string>();
        var batch = "";
        foreach (var line in reply.Split('\n'))
        {
            if (batch.Length > 0 && batch.Length + line.Length > 700)
            {
                parts.Add(batch);
                batch = "";
            }
            batch += (batch.Length == 0 ? "" : "\n") + line;
        }
        parts.Add(batch);
        for (int i = 0; i < parts.Count; i++) yield return $"第{i + 1}/{parts.Count}段\n{parts[i]}";
    }

    public string Finish(string text)
    {
        if (_observations.Count == 0 && _requiredFacts.Count == 0 && _qualitative == null) return text;
        foreach (var fact in _requiredFacts) text = text.Replace(fact, "", StringComparison.Ordinal);
        if (_terminal && (_observations.Count == 1 || Challenge &&
            _observations.All(o => !o.Incomplete && !o.UnverifiedHands && !o.SinglePage))) text = "";
        text = PlainText(text);
        var limits = new List<string>();
        var denial = Regex.IsMatch(text, "没有|不存在|全谱匀速|找不到|没找到|全程匀速|全库都没|没变速|都是匀速|全都没有|不含|未发现|未命中|只有这些");
        if (denial)
        {
            if (_observations.Any(o => o.Status == "building")) limits.Add("谱库还在建索引，现在没法确定全库有哪些。");
            else if (_observations.Any(o => o.Incomplete)) limits.Add("这次没查全，还不能确定。");
            else if (_observations.Any(o => o.Status == "no_match")) limits.Add("按这次的范围和条件没找到，其他形态还不能排除。");
        }
        if (_observations.Any(o => o.UnverifiedHands) &&
            Regex.IsMatch(text, @"左|右|验证|已解|交替|换手|双手|单手|(?<![A-Za-z])[LRB]+(?![A-Za-z])"))
            limits.Add("这段只核到了原谱时间轴，左右手还没验证完整。");
        if (_observations.Any(o => o.SinglePage) && Regex.IsMatch(text, "整段|全段|全谱|全部|全程|整首|整篇|每一页") &&
            Regex.IsMatch(text, "验证|核实|通过|可行|无误|确认|能打|没问题|已解"))
            limits.Add("目前只查了这一页，整段手序还没验证完。");
        if (QualitativeOnly && Regex.IsMatch(text, @"\d|拟合|转化率|防蹭|绝赞数|NPS|antiRub|百分之|命中率|统计"))
            limits.Add(_qualitative ?? "这次还没有足够的谱面信息判断手感。");
        if (limits.Count > 0) text = string.Join("\n", limits);
        return PlainText(string.Join("\n", _requiredFacts.Append(text)));
    }

    private static string PlainText(string text)
    {
        text = Regex.Replace(text, @"!?\[([^\]\r\n]*)\]\((?:[^()\r\n]|\([^()\r\n]*\))*\)", "$1");
        text = Regex.Replace(text, @"(?m)^[ \t]*(?:>[ \t]*)*(?:(?:#{1,6}|[-*+])[ \t]+|\d+(?:[)）、]|[.](?!\d))[ \t]*)?", "");
        return Regex.Replace(text, @"[*~\x60_]+", "").Trim();
    }

    internal static string Keys(Ma2Document d, HitFrame frame) => string.Join("+",
        d.Timeline.HeadsAt(frame).Where(h => !h.IsTouch).Select(h => d.KeyName(h) + (h.IsBreak ? "b" : "") +
            (h.IsEx ? "x" : "") + (h.Kind == Ma2EventKind.Hold ? "h" : h.Kind == Ma2EventKind.Star ? "☆" : "")));

    internal static string At(Ma2Document d, long tick) =>
        TimeSpan.FromMilliseconds(Math.Round(d.Clock.TickToMs(tick))).ToString(@"m\:ss\.fff", CultureInfo.InvariantCulture);

    private static string SpinText(Ma2Document d, PatternEvidence hit)
    {
        var g = hit.Geometry[0];
        var last = hit.Geometry[^1];
        var dir = g.Direction > 0 ? "顺时针" : "逆时针";
        var kind = last.Width == 2 ? "双押扫" : last.Width > 2 ? "多押扫" : "扫键";
        var core = g.StepCount >= 8 ? $"{dir}{g.StepCount / 8d:0.##}圈" : kind;
        var first = hit.Rhythm[0];
        string start = $"{At(d, g.StartTick)} {core}，{first.Division:0.##}分";
        if (hit.Join is { Kind: JoinKind.Separated or JoinKind.Continuous } join)
        {
            var gap = join.GapTicks * 4 == d.Header.Resolution ? "隔一拍" : $"隔{join.GapMs:0.#}毫秒";
            string follow = join.Kind == JoinKind.Separated ? $"收完{gap}才接" : "紧接";
            start += $"，{follow}{hit.Rhythm.First(r => r.FirstEdge >= g.StepCount).Division:0.##}分{kind}";
        }
        foreach (var t in hit.Transitions)
        {
            var frame = d.Frames.First(f => f.AbsTick == t.PivotTick);
            var keys = string.Join("+", d.Timeline.HeadsAt(frame).Where(h => !h.IsTouch).Select(d.KeyName));
            if (frame.DistinctButtonCount == 2 && d.Timeline.HeadsAt(frame).Count(h => h.IsBreak) == 2) keys += "双绝赞";
            var speed = Math.Abs(t.SpeedRatio - 1) < 1e-7 ? "实际等速" : t.SpeedRatio > 1 ? "加速" : "减速";
            var pivot = hit.Join?.Kind == JoinKind.Shared && g.EndTick == t.PivotTick ? $"直接接{kind}，" : "开始";
            start += $"，{At(d, t.PivotTick)}到{keys}{pivot}{speed}，" +
                $"{d.Header.Resolution / (double)t.FromDt:0.##}分→{d.Header.Resolution / (double)t.ToDt:0.##}分" +
                $"（每组{t.FromMs:0.#}→{t.ToMs:0.#}毫秒）";
        }
        return start + "。";
    }

    internal static JObject QualitativeProfile(Ma2ConciseChartProfile profile, Ma2Document? doc)
    {
        var result = JObject.FromObject(profile);
        result["tempo"] = profile.Tempo.Split(" / ")[0];
        if (doc == null) return result;
        var traits = new HashSet<string>();
        var highlights = new HashSet<string>();
        var spin = Ma2Matcher.MatchChart(doc, new(PatternPreset.SpinFamily));
        foreach (var e in spin.Items)
        {
            if (e.Geometry[0].StepCount >= 8) traits.Add("长转圈");
            if (e.Geometry.Any(g => g.Width == 2)) traits.Add("双押扫键");
            foreach (var t in e.Transitions.Where(t => Math.Abs(t.SpeedRatio - 1) > 1e-7))
            {
                var part = t.PivotTick > doc.LastTick * .85 ? "尾段" : t.PivotTick > doc.LastTick * .5 ? "后半" : "前半";
                var kind = e.Join?.Kind == JoinKind.Shared && e.Geometry[0].EndTick == t.PivotTick ? "收圈接扫" :
                    e.Geometry[^1].Width == 2 ? "双押扫" : "扫键";
                highlights.Add(part + kind + (t.SpeedRatio > 1 ? "加速" : "放慢"));
            }
        }
        foreach (var (p, label) in new[] { (PatternPreset.Trill, "交互"), (PatternPreset.Jack, "纵连"),
            (PatternPreset.ChordStream, "连续多押"), (PatternPreset.HoldLock, "长条压手"),
            (PatternPreset.ChainSlide, "一笔画"), (PatternPreset.TouchRun, "连续触屏") })
            if (Ma2Matcher.MatchChart(doc, new(p)).Items.Length >= 3) traits.Add(label);
        result.Remove("prominentTraits");
        result.Remove("keyHighlights");
        if (traits.Count > 0) result["prominentTraits"] = new JArray(traits);
        if (highlights.Count > 0) result["keyHighlights"] = new JArray(highlights.Take(3));
        return result;
    }
}
