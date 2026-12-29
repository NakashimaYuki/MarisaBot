using System.Text;
using System.Text.Json;
using Marisa.Plugin.Shared.MaiMaiDx;
using Marisa.Plugin.Shared.Util;
using Marisa.Plugin.Shared.Util.SongDb;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using static Marisa.Plugin.Shared.MaiMaiDx.MaiMaiChartGuideCompiler;
using static Marisa.Plugin.MaiMaiDx.ChartReplyContext;

namespace Marisa.Plugin.MaiMaiDx;

public sealed class MaiMaiChartInspectionTools(SongDb<MaiMaiSong> songs, Ma2ChartCatalog catalog,
    ChartReplyContext context, Ma2SolveOptions? solve = null)
{
    public const string InspectName = "inspect_maimai_chart", FindName = "find_maimai_patterns";
    private static readonly string[] Presets = Enum.GetValues<PatternPreset>()
        .Select(p => new Ma2PatternPlan(p).Version.Split('@')[0]).ToArray();
    private static readonly JObject InspectSchema = Schema(false), SearchSchema = Schema(true);

    public IEnumerable<GeminiFunctionTool> BuildTools()
    {
        yield return new(InspectName, "单谱查证，song_id/query(默认紫谱)、chart_key、evidence_id 或单独 cursor。非匀速圈和圈接扫用 spin_family。matches 选 preset 或 where。时间/区间、b66:288-b67:0、m40-m48 用 passage。仅手序用 hands。",
            InspectSchema, InspectAsync, IsTerminal: true);
        yield return new(FindName, "全谱库找配置，preset 或 where 二选一，续页只传 cursor。默认 manifest 含宴，国服练习用 cn 且排除宴。仅按明确条件回答，partial/building 不可否定。",
            SearchSchema, async (args, ct) => context.Observe(await Execute(args, true, ct)));
    }

    private static JObject Schema(bool find)
    {
        static JObject Field(string type) => new() { ["type"] = type };
        static JObject Choice(params string[] values) => new() { ["type"] = "STRING", ["enum"] = new JArray(values) };
        static JObject ListOf(JObject item) => new() { ["type"] = "ARRAY", ["items"] = item };
        static JObject Obj(JObject props) => new() { ["type"] = "OBJECT", ["properties"] = props };
        var step = new JObject();
        foreach (var k in "op link channel dir landing axis speed phase shape".Split()) step[k] = Field("STRING");
        foreach (var k in "branch width min_steps max_dt".Split()) step[k] = Field("INTEGER");
        foreach (var k in new[] { "divs", "reps" }) step[k] = ListOf(Field("INTEGER"));
        foreach (var k in new[] { "groups", "flags" }) step[k] = ListOf(Field("STRING"));
        step["tests"] = ListOf(Obj(new() { ["field"] = Field("STRING"), ["cmp"] = Choice("eq","lt","le","gt","ge"), ["value"] = Field("NUMBER") }));
        var fields = new JObject
        {
            ["level_index"] = Field("INTEGER"), ["side"] = Choice("solo", "L", "R"),
            ["preset"] = Choice(Presets), ["where"] = ListOf(Obj(step)),
            ["limit"] = Field("INTEGER"), ["cursor"] = Field("STRING")
        };
        if (find)
        {
            fields["version"] = Field("STRING");
            fields["include_utage"] = Field("BOOLEAN");
            fields["scope"] = Choice("manifest", "cn");
            fields["chart_type"] = Choice("SD", "DX", "unknown");
            fields["order"] = Choice("count", "steps", "fastest_slide", "peak_density", "ratio", "first");
            foreach (var k in "min_bpm max_bpm min_ds max_ds".Split()) fields[k] = Field("NUMBER");
        }
        else
        {
            fields["song_id"] = Field("INTEGER");
            foreach (var k in "query chart_key passage evidence_id".Split()) fields[k] = Field("STRING");
            fields["channel"] = Choice("buttons", "touch", "all");
            fields["view"] = Choice("overview", "matches", "frames", "clock", "slides", "simai", "source", "hands");
        }
        return Obj(fields);
    }

    internal static bool Valid(JToken arg, JToken schema) => (string?)schema["type"] switch
    {
        "OBJECT" => arg is JObject obj && obj.Properties().All(p =>
            schema["properties"]?[p.Name] is { } property && Valid(p.Value, property)),
        "ARRAY" => arg is JArray a && a.Count > 0 && a.All(v => Valid(v, schema["items"]!)),
        "BOOLEAN" => arg.Type == JTokenType.Boolean,
        "NUMBER" => arg.Type is JTokenType.Integer or JTokenType.Float && double.IsFinite((double)arg),
        "INTEGER" => arg.Type == JTokenType.Integer && long.TryParse(arg.ToString(), out _),
        "STRING" => arg.Type == JTokenType.String && !string.IsNullOrWhiteSpace((string?)arg)
            && (schema["enum"] is not JArray choices || choices.Values<string>().Contains(arg.ToString())),
        _ => false
    };

    internal static string Status(EvidenceStatus s) => JsonNamingPolicy.SnakeCaseLower.ConvertName(s.ToString());
    internal static JObject Problem(EvidenceStatus status, string message) => new()
    {
        ["status"] = Status(status), ["items"] = new JArray(), ["diagnostics"] = new JArray(message)
    };
    internal static string Key(ChartKey key) => $"{key.SongId}/{key.DiffIdx}/{Side(key.Side)}";
    private static string Side(BuddySide side) => side switch { BuddySide.Left => "L", BuddySide.Right => "R", _ => "solo" };
    private static BuddySide? ParseSide(JObject a) => (string?)a["side"] switch
        { "L" => BuddySide.Left, "R" => BuddySide.Right, "solo" => BuddySide.Solo, _ => null };

    internal JObject? Resolve(Ma2CatalogSnapshot snapshot, JObject args, CancellationToken ct, out Ma2Document doc, out PatternEvidence? evidence)
    {
        doc = null!;
        evidence = null;
        if (new[] { "song_id", "query", "chart_key", "evidence_id" }.Count(args.ContainsKey) != 1 ||
            (args["evidence_id"] != null || args["chart_key"] != null) && (args["side"] != null || args["level_index"] != null)
            || args["evidence_id"] != null && args["passage"] != null || (long?)args["song_id"] < 1 ||
            (long?)args["level_index"] is < 0 or > int.MaxValue)
            return Problem(EvidenceStatus.Invalid, "只选一种谱面身份，证据已绑定范围");
        if (!snapshot.IsAvailable) return Problem(EvidenceStatus.Unavailable, "本地谱库不可用");
        if ((string?)args["evidence_id"] is { } id)
        {
            if (!context.References.TryGetValue(id, out var reference) ||
                snapshot.LoadDocument(reference.Key) is not { } current || current.SourceHash != reference.Hash)
                return Problem(EvidenceStatus.Stale, "证据已过期，请重新查谱");
            var matched = Ma2Matcher.MatchChart(current, reference.Plan, ct);
            if (!matched.Coverage.Complete) return Problem(EvidenceStatus.Partial, "证据尚未核对完整");
            evidence = matched.Items.FirstOrDefault(e => e.EvidenceId == reference.Id);
            if (evidence == null) return Problem(EvidenceStatus.Stale, "原谱证据已变化");
            doc = current;
            return null;
        }

        IEnumerable<ChartKey> candidates = snapshot.ChartKeys;
        if ((string?)args["chart_key"] is { } key)
            candidates = candidates.Where(k => Key(k) == key);
        else
        {
            int? diff = (int?)args["level_index"];
            var side = ParseSide(args);
            var ids = new HashSet<long>();
            if ((long?)args["song_id"] is { } songId) ids.Add(songId);
            else
            {
                var q = ((string)args["query"]!).Trim();
                void Exact()
                {
                    ids.UnionWith(songs.SearchSongExact(q.AsMemory()).Select(s => s.Id));
                    ids.UnionWith(snapshot.SongsById.Values.Where(s =>
                        s.Title.Equals(q, StringComparison.OrdinalIgnoreCase)).Select(s => s.Id));
                    if (long.TryParse(q, out var byId) && snapshot.SongsById.ContainsKey(byId)) ids.Add(byId);
                }
                Exact();
                if (ids.Count == 0 && PlateData.TryStripDifficultyAffix(q.AsMemory(), out var inferred, out var rest))
                {
                    q = rest.ToString().Trim();
                    if (q.Length == 0 || diff.HasValue && diff != inferred) return Problem(EvidenceStatus.Invalid, "难度冲突或缺曲名");
                    diff = inferred;
                    Exact();
                }
                if (ids.Count == 0)
                {
                    ids.UnionWith(songs.SearchSong(q.AsMemory()).Select(s => s.Id));
                    ids.UnionWith(snapshot.SongsById.Values.Where(s => s.Title.Contains(q, StringComparison.OrdinalIgnoreCase)).Select(s => s.Id));
                }
                if (ids.Count > 1)
                    return Ambiguous(ids.Select(i => new { song_id = i, title = songs.GetSongById(i)?.Title ??
                        snapshot.SongsById.GetValueOrDefault(i)?.Title, type = ChartType(i) }));
            }
            candidates = candidates.Where(k => ids.Contains(k.SongId) && k.DiffIdx == (diff ?? 3) && (side == null || k.Side == side));
        }
        var choices = candidates.ToArray();
        if (choices.Length > 1)
            return Ambiguous(choices.Select(k => new { chart_key = Key(k), side = Side(k.Side), type = Metadata(snapshot, k).ChartType }));
        if (choices.Length == 0 || snapshot.LoadDocument(choices[0]) is not { } selected)
            return Problem(EvidenceStatus.NotFound, "没有找到对应原谱，请确认曲名、难度和侧别");
        doc = selected;
        return null;

        string ChartType(long id) => snapshot.Charts.Keys.FirstOrDefault(k => k.SongId == id) is { RelativeFile: not null } key
            ? Metadata(snapshot, key).ChartType : "unknown";

        static JObject Ambiguous(IEnumerable<object> choices)
        {
            var answer = Problem(EvidenceStatus.Ambiguous, "有多张候选谱，请先确认");
            answer["candidates"] = JArray.FromObject(choices.Take(10));
            return answer;
        }
    }

    internal Ma2IndexMetadata Metadata(Ma2CatalogSnapshot snapshot, ChartKey key)
    {
        var identities = songs.SongList.Where(s => s.Id == key.SongId).Take(2).ToList();
        var cn = identities.Count == 1 ? identities[0] : null;
        return Ma2IndexMetadata.Resolve(key, snapshot.SongsById[key.SongId], snapshot.Charts[key],
            cn == null ? null : new(cn.Title, cn.Type ?? "", cn.Version, [.. cn.Constants]));
    }

    public async Task<JObject> InspectAsync(JObject args, CancellationToken ct = default) =>
        context.Observe(await Execute(args, false, ct), hands: (string?)args?["view"] == "hands");

    private async Task<JObject> Execute(JObject args, bool find, CancellationToken ct)
    {
        var invalid = Problem(EvidenceStatus.Invalid, "核对参数、预设、组合条件和查询范围，续页只能传 cursor");
        try
        {
            if (args == null) return invalid;
            // A legacy narrow choice is meaningful only as a repair for an explicit broader question.
            if (!find && context.SpinQuestion && (string?)args["preset"] == "accel_spin" && args["where"] == null)
            {
                args = (JObject)args.DeepClone();
                args.Remove("preset");
                args["where"] = JArray.Parse("""[{"op":"rotate","width":1,"min_steps":8,"speed":"up"}]""");
            }
            if (!Valid(args, find ? SearchSchema : InspectSchema)) return invalid;
            Continuation? page = null;
            if ((string?)args["cursor"] is { } cursor)
            {
                if (args.Count != 1) return invalid;
                if (!context.Cursors.TryGetValue(cursor, out page) || page.Find != find || page.Expires <= DateTimeOffset.UtcNow)
                    return Problem(EvidenceStatus.Stale, "游标已过期，请重新查询");
                args = JObject.Parse(page.Arguments);
            }

            var spec = new JObject(args.Properties().Where(p => p.Name is "where" or "preset"));
            Ma2PatternPlan? plan = null;
            if (spec.Count > 0 && !Ma2PatternPlan.TryParse(spec.ToString(Formatting.None), out plan, out var errors))
                return errors.Contains(Ma2PatternPlan.ComplexityLimit)
                    ? Problem(EvidenceStatus.Unsupported, "查询组合过多，请缩小条件") : invalid;
            int limit = (int?)args["limit"] ?? (find ? 10 : 12);
            if (limit < 1 || limit > (find ? 20 : 64) || (long?)args["level_index"] is < 0 or > int.MaxValue) return invalid;
            if (find) return plan == null ? invalid : Search(args, plan, page, limit, ct);

            string view = (string?)args["view"] ?? (plan != null ? "matches" : args["evidence_id"] != null ? "frames" : "overview");
            if ((view == "matches") != (plan != null) || args["channel"] != null && view != "frames"
                || view == "hands" && args["passage"] == null && args["evidence_id"] == null) return invalid;
            using var budget = CancellationTokenSource.CreateLinkedTokenSource(ct);
            budget.CancelAfter(TimeSpan.FromMilliseconds(800));
            var snapshot = context.Capture(catalog);
            if (Resolve(snapshot, args, budget.Token, out var doc, out var evidence) is { } error) return error;
            if (doc.Diagnostics.Any(d => d.Code is "invalid_chart" or "invalid_encoding"))
                return Problem(EvidenceStatus.Unavailable, "原谱损坏或缺少有效事件");
            if (page != null && (page.Hash != doc.SourceHash || page.Key != doc.Key)) return Problem(EvidenceStatus.Stale, "谱面已变化");
            bool family = context.SpinQuestion && evidence == null && (view == "overview" ||
                view == "matches" && (plan?.Preset is PatternPreset.SpinFamily or PatternPreset.Rotation or PatternPreset.Sweep
                    || plan?.Where?.Any(p => p.Op == PatternOp.Rotate) == true));
            var range = evidence != null ? new TickRange(evidence.StartTick, evidence.EndTick, evidence.PlanVersion)
                : ResolveRange(doc, (string?)args["passage"], budget.Token);
            if (budget.IsCancellationRequested) return Problem(EvidenceStatus.Partial, "单谱查询已超时或取消");
            if (range.Status == EvidenceStatus.NoMatch)
            {
                var empty = new CoverageInfo(0, doc.LastTick, doc.Frames.Length, range.Label, 0,
                    true, true, true, 1, 1, 0, 0);
                var miss = Envelope(empty.Status, range.Label, empty);
                miss["chart"] = new JObject { ["key"] = Key(doc.Key), ["sha"] = doc.SourceHash[..12] };
                miss["coverage"]!["page_complete"] = true;
                miss["diagnostics"] = new JArray("按该段落条件没找到，不能排除其他配置");
                context.Select(doc, args, empty, null, []);
                return miss;
            }
            if (range.Status != EvidenceStatus.Ok) return Problem(range.Status, "未能按该条件定位段落");
            if (range.Start > doc.LastTick || range.End < range.Start)
                return Problem(EvidenceStatus.NotFound, "时间范围内没有原谱事件");
            if (family)
            {
                if (context.All) range = ResolveRange(doc, null);
                if (plan != null && plan.Preset != PatternPreset.SpinFamily)
                {
                    var narrow = Ma2Matcher.MatchChart(doc, plan, budget.Token);
                    if (!narrow.Coverage.Complete) return Problem(EvidenceStatus.Partial, "原条件未能查全，请缩小范围");
                    context.Supplemental = narrow.Items;
                    foreach (var item in narrow.Items)
                        context.References[item.EvidenceId] = new(doc.Key, doc.SourceHash, plan, item.EvidenceId);
                }
                view = "matches";
                plan = new(PatternPreset.SpinFamily);
                args = (JObject)args.DeepClone();
                args.Remove("where");
                args["view"] = view;
                args["preset"] = "spin_family";
                if (range.Start == 0 && range.End == doc.LastTick) args.Remove("passage");
            }
            return await Inspect(snapshot, doc, args, view, plan, range, evidence, page, limit, view == "matches" ? budget.Token : ct);
        }
        catch (Exception e) when (e is OverflowException or FormatException or ArgumentException or InvalidCastException)
        {
            return invalid;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            return Problem(EvidenceStatus.Unavailable, "原谱或索引读取失败");
        }
    }

    private static JObject Envelope(EvidenceStatus status, string plan, CoverageInfo c) => new()
    {
        ["status"] = Status(status), ["plan"] = plan,
        ["coverage"] = new JObject
        {
            ["domain"] = c.Domain, ["scan"] = c.Complete ? "complete" : "partial", ["total"] = c.Total,
            ["eligible"] = c.Eligible, ["verified"] = c.Verified, ["skippedByProof"] = c.SkippedByProof,
            ["unknown"] = c.Unknown, ["page_complete"] = false
        },
        ["items"] = new JArray(), ["diagnostics"] = new JArray(), ["next"] = null
    };

    private JObject Search(JObject args, Ma2PatternPlan plan, Continuation? page, int limit, CancellationToken ct)
    {
        var filter = new Ma2SearchFilter((string?)args["scope"] ?? "manifest", (string?)args["version"],
            (double?)args["min_ds"], (double?)args["max_ds"], (int?)args["level_index"],
            (bool?)args["include_utage"] ?? true, (string?)args["chart_type"], ParseSide(args),
            (double?)args["min_bpm"], (double?)args["max_bpm"], (string?)args["order"] ?? "count");
        if (filter.MinBpm > filter.MaxBpm || filter.MinDs > filter.MaxDs) return Problem(EvidenceStatus.Invalid, "筛选上下界颠倒");
        var session = page?.Session ?? context.Session;
        var search = catalog.Index.Search(plan, filter, limit, page?.Search, session, cancellation: ct);
        var result = Envelope(search.Status, plan.Version, search.Coverage);
        result["scope"] = filter.Scope;
        result["order"] = filter.Order;
        result["matchedCharts"] = search.MatchedCharts;
        if (search.Status is not (EvidenceStatus.Ok or EvidenceStatus.NoMatch))
            result["diagnostics"] = new JArray("索引或扫描未完成，不能否定全库");
        if (search.Status == EvidenceStatus.Unsupported)
            result["diagnostics"] = new JArray("候选组合或证据过多，请缩小条件");
        if (search.Status == EvidenceStatus.NoMatch)
            result["diagnostics"] = new JArray("按本次筛选和配置条件没找到，不能排除其他形态");
        var rows = search.Items.Select(hit =>
        {
            var c = hit.Chart;
            var first = filter.Order switch
            {
                "steps" => hit.Evidence.MaxBy(h => h.Edges.Length)!,
                "fastest_slide" => hit.Evidence.MinBy(h => h.SlideTracks.SelectMany(t => t.Segments)
                    .Select(s => s.ShootMs).DefaultIfEmpty(double.PositiveInfinity).Min())!,
                _ => hit.Evidence[0]
            };
            context.References[first.EvidenceId] = new(c.Key, first.SourceHash, plan, first.EvidenceId);
            return new JObject
            {
                ["chart_key"] = Key(c.Key), ["title"] = c.Title, ["type"] = c.ChartType, ["ds"] = c.Ds,
                ["dsSource"] = c.DsSource, ["manifestDs"] = c.ManifestDs, ["cnDs"] = c.CnDs,
                ["matchedGroups"] = hit.MatchedGroups, ["matchedNotes"] = hit.MatchedNotes,
                ["count"] = hit.Count, ["evidence_id"] = first.EvidenceId, ["tick"] = first.StartTick,
                ["value"] = hit.OrderValue is double number ? Math.Round(number, 5) : null
            };
        });
        var sent = Pack(result, rows, limit);
        if (sent < 0) return result;
        var next = sent < search.Items.Length && search.PageStart is { } start
            ? start with { Offset = search.Items[sent].Offset } : search.Next;
        if (next != null) Continue(result, new(true, args.ToString(Formatting.None), session, next.Expires, Search: next));
        else result["coverage"]!["page_complete"] = search.Complete;
        return result;
    }

    private void Continue(JObject result, Continuation page)
    {
        var token = Guid.NewGuid().ToString("N");
        context.Cursors[token] = page;
        result["next"] = token;
    }

    private static int Pack(JObject result, IEnumerable<JToken> rows, int limit)
    {
        var items = (JArray)result["items"]!;
        int bytes = Encoding.UTF8.GetByteCount(result.ToString(Formatting.None)) + 48;
        int estimate = bytes / 2;
        foreach (var row in rows.Take(limit))
        {
            string json = row.ToString(Formatting.None);
            bytes += Encoding.UTF8.GetByteCount(json) + 1;
            estimate += json.Sum(c => c > 127 ? 3 : char.IsLetterOrDigit(c) ? 1 : 2) / 3;
            if (bytes > 3000 || estimate > 1500)
            {
                if (items.Count != 0) break;
                result["status"] = "unsupported";
                result["diagnostics"] = new JArray("单组证据超出页容量，请缩小范围或按帧检视");
                return -1;
            }
            items.Add(row);
        }
        return items.Count;
    }

    private async Task<JObject> Inspect(Ma2CatalogSnapshot snapshot, Ma2Document doc, JObject args, string view, Ma2PatternPlan? plan, TickRange range,
        PatternEvidence? evidence, Continuation? page, int limit, CancellationToken ct)
    {
        var first = range.Start;
        var last = range.End;
        bool In(long t) => t >= first && t <= last;
        var key = doc.Key;
        var song = Metadata(snapshot, key);
        int r = doc.Header.Resolution;
        var meter = doc.Clock.EffectiveMeters.Last(m => m.AbsTick <= first).Value;
        var chart = new JObject
        {
            ["key"] = Key(key), ["title"] = song.Title, ["type"] = song.ChartType,
            ["ds"] = song.Ds, ["dsSource"] = song.DsSource, ["cnDs"] = song.CnDs, ["manifestDs"] = song.ManifestDs,
            ["level_index"] = key.DiffIdx, ["sha"] = doc.SourceHash[..12], ["R"] = r,
            ["bpm"] = doc.Clock.BpmAt(first), ["meter"] = $"{meter.Numerator}/{meter.Denominator}"
        };
        var frames = doc.Frames.Where(f => In(f.AbsTick)).ToArray();
        var affected = view switch
        {
            "clock" => Ma2Domain.Tempo | Ma2Domain.Meter,
            "frames" => Ma2Domain.Heads | Ma2Domain.Tempo | Ma2Domain.Meter,
            _ => Ma2Domain.All
        };
        bool parsed = !doc.Diagnostics.Any(d => (d.Affects & affected) != 0);
        var coverage = new CoverageInfo(first, last, frames.Length, view, 0, true, true, parsed, 1, parsed ? 1 : 0, 0, parsed ? 0 : 1);
        IReadOnlyList<PatternEvidence> hits = [];
        SlideTrack[]? tracks = null;
        IEnumerable<JToken> rows;
        int total, offset = page?.Offset ?? 0;
        string? units = null;
        JObject? verification = null;
        switch (view)
        {
            case "matches":
                var match = Ma2Matcher.MatchChart(doc, plan!, ct);
                if (match.Diagnostics.Any(d => d.Code == "complexity_limit"))
                    return Problem(EvidenceStatus.Unsupported, "候选组合或证据过多，请缩小条件");
                hits = match.Items.Where(e => e.StartTick <= last && e.EndTick >= first).ToArray();
                coverage = match.Coverage with { StartTick = first, EndTick = last, Groups = frames.Length };
                total = hits.Count;
                units = "tick闭区间，sec谱面秒，runs=[间隔tick,步数,几分,毫秒/组(最小,最大)]，gap=[tick,毫秒]，+同时 b绝赞 h长条 ☆星头";
                rows = hits.Select((h, i) => MatchRow(doc, h, i)).SelectMany(MatchUnits);
                break;
            case "frames":
                string? channel = (string?)args["channel"];
                var filtered = frames.Where(f => channel == "touch" ? f.TouchMask != 0 : channel != "buttons" || f.ButtonMask != 0).ToArray();
                total = filtered.Length;
                units = "heads=[事件ID,键,种类,属性,持续tick]，同一组同时打";
                rows = filtered.Select(f => new JObject
                {
                    ["tick"] = f.AbsTick, ["at"] = At(doc, f.AbsTick), ["bpm"] = doc.Clock.BpmAt(f.AbsTick),
                    ["heads"] = new JArray(doc.Timeline.HeadsAt(f).Select(h =>
                        new JArray(h.EventId, doc.KeyName(h), h.Kind.ToString(), h.Flags.ToString(), h.DurationTicks)))
                });
                break;
            case "source":
                var source = snapshot.SourceLines(doc);
                if (source == null) return Problem(EvidenceStatus.Stale, "谱面已变化");
                var groups = doc.Events.Where(e => In(e.AbsTick)).GroupBy(e => e.AbsTick).OrderBy(g => g.Key).ToArray();
                total = groups.Length;
                rows = groups.Select(g => new JObject
                {
                    ["tick"] = g.Key, ["lines"] = new JArray(g.Select(e => new JArray(e.SourceLine, source[e.SourceLine - 1])))
                });
                break;
            case "clock":
                var ticks = doc.Clock.EffectiveBpms.Select(p => p.AbsTick).Concat(doc.Clock.EffectiveMeters.Select(p => p.AbsTick))
                    .Append(first).Where(In).Distinct().Order().ToArray();
                total = ticks.Length;
                rows = ticks.Select(t =>
                {
                    var pos = doc.Clock.Position(t);
                    var m = doc.Clock.EffectiveMeters.Last(p => p.AbsTick <= t).Value;
                    return new JObject { ["tick"] = t, ["at"] = At(doc, t), ["measure"] = pos.Measure, ["beat"] = pos.Beat,
                        ["bpm"] = doc.Clock.BpmAt(t), ["meter"] = $"{m.Numerator}/{m.Denominator}" };
                });
                break;
            case "slides":
                tracks = doc.Tracks.Slides.Where(t => t.Root.WrittenTick <= last && t.EndTick >= first &&
                    (evidence?.SlideTracks.Length is not > 0 || evidence.SlideTracks.Any(e => t.Segments.Any(s => s.EventId == e.Root.EventId)))).ToArray();
                total = tracks.Length;
                units = "每个分支 segments=[事件ID,形状,起键,终键,等待tick,滑行tick,等待ms,滑行ms,绝赞]";
                rows = tracks.Select(t => SlideRow(doc, t));
                break;
            case "simai":
                if (last / r - first / r > 10000) return Problem(EvidenceStatus.Unsupported, "请分段读取简谱");
                var lines = Ma2ChartParser.RenderSimaiRange(Ma2ChartParser.Project(doc), (int)(first / r),
                    (int)(last / r), 0, first, last).Lines;
                total = lines.Count;
                rows = lines.Select(l => new JValue(l));
                break;
            case "hands":
                var parsedChart = Ma2ToMaiPlayAdapter.FromDocument(doc);
                var selection = evidence == null ? SelectRange(parsedChart, range) : Ma2ToMaiPlayAdapter.SelectEvidence(parsedChart, evidence);
                var pages = Paginate(parsedChart, selection);
                total = pages.Count;
                rows = [];
                if (total > 0)
                {
                    if (offset >= pages.Count) return Problem(EvidenceStatus.Stale, "手序页已失效");
                    var solved = await Ma2ToMaiPlayAdapter.SolvePassageAsync(parsedChart, pages[offset], solve, ct);
                    var compiled = CompileFromSolved(solved, new() { Document = doc, Evidence = evidence, LevelIndex = key.DiffIdx });
                    verification = MaiMaiChartGuideTool.Verification(compiled.State);
                    units = "本页音符=[tick,键或滑条,手,星头手,原事件ID]；空白未验证，不得补手";
                    rows = [new JArray(compiled.State.Notes.Select(n =>
                        new JArray(n.AbsTick, n.SlideNotation ?? n.Key, n.EffectiveHand, n.EffectiveHeadHand ?? "", new JArray(n.EventIds))))];
                }
                break;
            default:
                total = 1;
                rows = [new JObject { ["groups"] = frames.Length, ["slides"] = doc.Tracks.Slides.Count(t => In(t.Root.WrittenTick)),
                    ["bpmChanges"] = doc.Clock.BpmChanges.Count(t => In(t.AbsTick)), ["meterChanges"] = doc.Clock.MeterChanges.Count(t => In(t.AbsTick)),
                    ["from"] = At(doc, first), ["to"] = At(doc, last) }];
                break;
        }
        coverage = coverage with { Total = plan?.CountsNotes == true ? hits.Sum(h => h.MatchedNotes ?? 0) : total };
        if (evidence != null)
        {
            args = (JObject)args.DeepClone();
            args["evidence_id"] = evidence.EvidenceId;
        }
        context.Select(doc, args, coverage, plan, hits);
        var result = Envelope(coverage.Status, plan?.Version ?? view, coverage);
        if (coverage.Status == EvidenceStatus.NoMatch)
            result["diagnostics"] = new JArray("只表示按当前范围和条件没找到，不能排除其他形态");
        result["chart"] = chart;
        if (plan?.CountsNotes == true)
        {
            result["matchedGroups"] = hits.Select(e => e.StartTick).Distinct().Count();
            result["matchedNotes"] = coverage.Total;
        }
        if (context.Challenge && view == "matches")
        {
            var focus = hits.SelectMany(e => e.Transitions).FirstOrDefault()?.PivotTick;
            if (focus.HasValue)
                result["adjacent"] = new JArray(doc.Frames.Where(f => Math.Abs(f.AbsTick - focus.Value) <= r / 8)
                    .Select(f => new JArray(f.AbsTick, Keys(doc, f))));
        }
        result["coverage"]!["range"] = new JArray(first, last);
        result["coverage"]!["groups"] = frames.Length;
        if (units != null) result["units"] = units;
        if (verification != null)
        {
            result["verification"] = verification;
            if ((string?)verification["tier"] != "Verified240Hz") result["status"] = "partial";
        }
        if (!coverage.Complete) result["diagnostics"] = new JArray(doc.Diagnostics.Select(d => d.Code).Distinct().Take(6));
        var window = (view == "hands" ? rows : rows.Skip(offset)).Take(limit + 1).ToArray();
        int n = Pack(result, window, limit);
        if (n < 0) return result;
        if (view == "hands" ? offset + n < total : n < window.Length)
            Continue(result, new(false, args.ToString(Formatting.None), context.Session, page?.Expires ?? DateTimeOffset.UtcNow.AddMinutes(10),
                key, doc.SourceHash, offset + n));
        else result["coverage"]!["page_complete"] = coverage.Complete;
        context.Answer(result, doc, view, tracks);
        return result;
    }

    private static JObject SlideRow(Ma2Document doc, SlideTrack track) => new()
    {
        ["at"] = At(doc, track.Root.WrittenTick), ["head"] = track.Root.HeadId, ["branches"] = track.BranchCount,
        ["segments"] = new JArray(track.Segments.Select(s => new JArray(s.EventId, s.Shape, s.StartButton, s.EndButton,
            s.WaitTicks, s.ShootTicks, Math.Round(s.WaitMs, 2), Math.Round(s.ShootMs, 2), s.IsBreak)))
    };

    // A long movement may contain hundreds of changes. Page complete runs and branches,
    // retaining the same evidence ID and source range on every continuation.
    private static IEnumerable<JToken> MatchUnits(JObject row)
    {
        if (Encoding.UTF8.GetByteCount(row.ToString(Formatting.None)) <= 1850)
        {
            yield return row;
            yield break;
        }
        foreach (var field in new[] { "parts", "runs", "changes", "slides" })
        {
            if (row[field] is not JArray values) continue;
            for (int i = 0; i < values.Count; i++)
                yield return new JObject
                {
                    ["evidence_id"] = row["evidence_id"], ["tick"] = row["tick"],
                    ["part"] = i + 1, ["of"] = values.Count, [field] = new JArray(values[i].DeepClone())
                };
        }
    }

    private static JObject MatchRow(Ma2Document d, PatternEvidence hit, int index)
    {
        double Sec(long tick) => Math.Round(d.Clock.TickToMs(tick) / 1000, 3);
        var row = new JObject
        {
            ["evidence_id"] = hit.EvidenceId, ["tick"] = new JArray(hit.StartTick, hit.EndTick),
            ["sec"] = new JArray(Sec(hit.StartTick), Sec(hit.EndTick))
        };
        if (hit.Metric != null) row["metric"] = hit.Metric;
        if (hit.EventIds.Length > 0)
        {
            var lines = hit.Source(d).Select(e => e.SourceLine).ToArray();
            row["lines"] = $"{lines.Min()}-{lines.Max()}";
        }
        if (hit.Rhythm.Length > 0)
            row["runs"] = new JArray(hit.Rhythm.Select(r =>
            {
                var a = new JArray(r.DeltaTicks, r.StepCount, Math.Round(r.Division, 3), Math.Round(r.MinMs, 2));
                if (r.MaxMs - r.MinMs > .001) a.Add(Math.Round(r.MaxMs, 2));
                return a;
            }));
        if (hit.Transitions.Length > 0)
            row["changes"] = new JArray(hit.Transitions.Select(t => new JArray(Sec(t.PivotTick),
                Keys(d, d.Frames.First(f => f.AbsTick == t.PivotTick)), Math.Round(t.SpeedRatio, 4))));
        if (hit.PlanVersion != "spin_family@1")
        {
            if (hit.SlideTracks.Length > 0) row["slides"] = new JArray(hit.SlideTracks.Select(t => SlideRow(d, t)));
            row["parts"] = new JArray(hit.Geometry.Select(g => new JArray(g.Op.ToString(), g.StartTick, g.EndTick, g.Direction, g.Width)));
            if (hit.EventIds.Length <= 12) row["events"] = new JArray(hit.EventIds);
            return row;
        }
        var core = hit.Geometry[0];
        var last = hit.Geometry[^1];
        string Group(int i) => Keys(d, d.Frames[i]);
        row["id"] = $"S{index + 1}";
        row["dir"] = core.Direction > 0 ? "顺" : "逆";
        if (hit.Entry is { } entry)
            row["entry"] = $"{Group(entry.Edge.FromFrame)}→{Group(entry.Edge.ToFrame)} 隔{entry.Edge.DeltaTicks}" +
                (entry.TrillTail ? " 前为交互" : "");
        if (core.StepCount >= 8)
            row["core"] = $"{Group(core.FrameIndices[0])}起{core.StepCount / 8d:0.##}圈收{Group(core.FrameIndices[^1])}";
        if (hit.Join is { } join)
        {
            row["join"] = join.Kind == JoinKind.Shared ? "共享落点" :
                join.GapTicks * 4 == d.Header.Resolution ? "隔一拍" : join.Kind.ToString();
            row["gap"] = new JArray(join.GapTicks, Math.Round(join.GapMs, 2));
            row["join_sec"] = new JArray(Sec(core.EndTick), Sec(last.StartTick));
        }
        if (last != core || core.StepCount < 8)
            row["sweep"] = last.FrameIndices.Length <= 32 ? string.Join(" ", last.FrameIndices.Select(Group))
                : $"{last.StepCount}步，起{Group(last.FrameIndices[0])}收{Group(last.FrameIndices[^1])}，逐组用frames";
        return row;
    }
}
