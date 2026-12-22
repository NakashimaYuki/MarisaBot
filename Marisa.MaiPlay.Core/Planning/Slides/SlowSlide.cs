using static MaiPlay.Core.ContactTrajectoryCompiler;

namespace MaiPlay.Core;

/// <summary>按可腾出的时间、实际消区和中间要接的音，比较连续划、延后整划与预划补尾。</summary>
internal static partial class SlowSlide
{
    private const double Step = PlaybackSession.LogicStep;
    private sealed record Split(HandFrame[] Prefix, HandFrame[] Tail)
    {
        public double Free => Prefix[^1].Time;
        public double Resume => Tail[0].Time;
        public HandFrame[] Whole() => [.. Prefix[..^1].Select(f => f with { Time = f.Time + (Resume - Free) }), .. Tail];

        public bool WaitsForTail(int id, IReadOnlyList<SlideTrace> trace, double? sharedEnd = null, PlannedStroke? finish = null)
        {
            var events = trace.Where(t => t.NoteId == id && t.Branch == 0).ToArray();
            if (events.Length == 0) return false;
            var last = events.Max(t => t.Segment);
            events = events.Where(t => t.Segment == last).ToArray();
            return events.LastOrDefault(t => t.Time <= (sharedEnd ?? Free) + 2 * Step)?.RemainingAreas is 1 or 2 &&
                events.FirstOrDefault(t => t.RemainingAreas == 0) is { } done &&
                done.Time >= (finish?.Start ?? Resume) && done.Time <= (finish?.End ?? Tail[^1].Time) + Step;
        }
    }

    private static HashSet<int> LinkedSlides(HandPlan plan)
    {
        var linked = plan.Diagnostics!.SlideConnections.Where(c => c.PreviousHand.HasValue && c.NextHand.HasValue)
            .SelectMany(c => new[] { c.PreviousId, c.NextId }).ToHashSet();
        foreach (var c in plan.Diagnostics.CoveredDemands)
        {
            linked.Add(c.DemandId);
            if (plan.Chart.Notes[c.DemandId].Kind == NoteKind.Slide) linked.UnionWith(c.ActionDemandIds);
        }
        return linked;
    }

    internal static HandPlan Improve(HandPlan plan, HumanMotionModel model, CancellationToken token)
    {
        var linked = LinkedSlides(plan);
        var slides = plan.Chart.Notes.Where(n => n.Kind == NoteKind.Slide).ToArray();
        var natural = model.Geometry.JudgementRadiusMillimeters / model.PreferredSpeedMillimetersPerSecond;
        var radiusTime = model.Geometry.JudgementRadiusMillimeters / model.PreparationSpeed;
        // 往返两个直径、平滑起停（峰速为均速的 1.5 倍），另留一次击打。
        var slack = 6 * radiusTime + model.PreferredStrikeIntervalSeconds;
        bool Eligible(ChartNote n) => !linked.Contains(n.Id) && !n.IsHeadless &&
            n.SlidePath is { IsWifi: false } p && n.Duration >= p.Length * radiusTime + slack &&
            n.Duration >= (p.Segments.Count == 1 ? 2 * p.Length * natural : p.Length * natural + slack);

        // 两条轨道只在头尾短暂碰面时由实际回放检查干涉。共用大段时间的轨道必须整体决策。
        ChartNote[] Together(ChartNote n) => slides.Where(m =>
            Math.Min(n.EndTime, m.EndTime) - Math.Max(n.SlideStartTime, m.SlideStartTime) >= 6 * natural + model.PreferredStrikeIntervalSeconds ||
            m.StartPosition == n.StartPosition && Math.Abs(m.Time - n.Time) < 1e-7).ToArray();
        foreach (var note in slides.Where(Eligible).OrderBy(n => n.SlideStartTime))
        {
            token.ThrowIfCancellationRequested();
            var group = Together(note);
            if (group.Length == 2)
            {
                var other = group.Single(n => n != note);
                if (Together(other).Length != 2) continue;
                var earlier = note.SlideStartTime < other.SlideStartTime ? note : other;
                var separate = Math.Abs(note.SlideStartTime - other.SlideStartTime) >=
                    Math.Max(slack, earlier.SlidePath!.Length * radiusTime + model.PreferredStrikeIntervalSeconds);
                if (!separate)
                {
                    if (group[0] == note && Eligible(other))
                        plan = Pair(plan, note, other, model, radiusTime, slack, token) ?? plan;
                    continue;
                }
                // 第一条已能在第二条起滑前划完前段，分别安排两次补尾，保留各自的末拍。
                if (note != earlier && !plan.Strokes.Any(s => s.NoteId == earlier.Id && s.Method == "slide-prepare")) continue;
            }
            else if (group.Length != 1) continue;
            var old = plan.Strokes.Where(s => s.NoteId == note.Id).ToArray();
            if (old.Length > 1 || old.FirstOrDefault()?.Method is "inward-release" or "inward-return" or "shared-path") continue;
            var start = old.FirstOrDefault()?.Start ?? note.SlideStartTime;
            var travel = note.SlidePath!.Length * radiusTime;
            // 慢直星的末段又打到起点时，给中间的击打留出双手，从最后一次同位落键直接带走整条星。
            if (note.SlidePath.Segments is [{ Shape: "-" }] &&
                PickupAtLastTap(plan, note, travel, model, token) is { } pickup)
            {
                plan = pickup;
                continue;
            }
            // 已有轨道为绕开长按而缩进时，预划仍要沿用该半径。
            var scale = old.Length == 0 ? 1 : plan.Replay.PoseAt(old[0].Hand, start)!.Position.DistanceTo(default);
            if (Math.Abs(scale - 1) < 1e-7) scale = 1;
            // 守 C 时让划手在最后一次折返前先收手，余下两区交给补尾。
            var locked = plan.Chart.Notes.Any(n => n is { Kind: NoteKind.TouchHold, TouchArea: "C" } &&
                n.Time < start + travel && n.EndTime > start);
            IEnumerable<Split> Options(double time)
            {
                var splits = Routes(plan.Chart, note, time, travel, slack, scale);
                return locked ? splits.Reverse() : splits;
            }
            foreach (var route in new[] { note.SlideStartTime, start }.Distinct().SelectMany(Options))
            {
                var split = route;
                var launch = route.Prefix[0].Time;
                if (old.Length == 1)
                {
                    // 另一手的 Touch 若会提前碰末区，等它离开再推进队列。不能把尾判交给中途的夹音。
                    var area = "A" + note.EndPosition;
                    var lift = plan.Replay.Events.LastOrDefault(e => e.Time >= launch && e.Time < route.Resume &&
                        !e.IsDown && e.Channel == InputChannel.Touch && e.Area == area &&
                        plan.Replay.HandForSource(e.Source) != old[0].Hand);
                    if (lift != null && route.Resume - lift.Time - travel >= slack)
                    {
                        var delay = lift.Time + 2 * Step - launch;
                        split = route with { Prefix = route.Prefix.Select(f => f with { Time = f.Time + delay }).ToArray() };
                    }
                }
                var middle = plan.Chart.Notes.Any(n => n.Kind != NoteKind.Slide && n.Time >= split.Free && n.Time < split.Resume);
                // 没有夹音且腾出的时间连回正、再做一次自然划动都不够，维持原本的连续手势。
                if (!middle && split.Resume - split.Free < slack + travel) continue;
                var candidate = Schedule(plan, note, old, split, model, token);
                if (candidate == null) continue;
                plan = candidate;
                break;
            }
        }
        return plan;
    }

    private static HandPlan? PickupAtLastTap(HandPlan plan, ChartNote slide, double travel,
        HumanMotionModel model, CancellationToken token)
    {
        var tap = plan.Chart.Notes.Where(n => n is { Kind: NoteKind.Tap, IsStar: false } &&
            n.Time > slide.SlideStartTime && n.Time < slide.EndTime && n.StartPosition == slide.StartPosition).MaxBy(n => n.Time);
        if (tap == null || plan.Strokes.FirstOrDefault(s => s.NoteId == tap.Id) is not
            { Channel: InputChannel.Button } lead || plan.Strokes.Any(s => s.SweepFromNoteId == tap.Id))
            return null;
        var path = slide.SlidePath!;
        var button = SlidePath.ButtonPosition(tap.StartPosition, CabinetGeometry.ButtonRadius);
        var start = lead.End + model.ButtonTransferTime(button, path.PointAt(0));
        var tail = slide.Duration * SlideJudgeTables.Get(SlidePath.GetTemplate(path.Segments[0]).Name).TailConstant;
        var judge = slide.EndTime - tail;
        if (SlideJudgements.Grade(Math.Clamp(judge, start, start + travel) - judge, tail) != AchievementGrade.Perfect)
            return null;
        var count = (int)Math.Ceiling(travel / Step);
        var points = Enumerable.Range(0, count + 1).Select(i =>
            new ContactPoint(start + i * Step, path.PointAtDistance((double)i / count))).ToArray();
        var frames = ContactFrames(points, InputChannel.Touch, 0, ContactProfile.Fingertips);
        var stroke = new PlannedStroke(slide.Id, lead.Hand, start, frames[^1].Time, InputChannel.Touch,
            HandTechnique.Slide) { Method = "slide-pickup" };
        var ids = new HashSet<int> { slide.Id };
        // 原轨道和末次复打之间可以有同手夹音。先撤掉旧轨，再把完整划动接在复打后。
        var tracks = TechniqueVerification.Join(plan, ids, _ => null, model);
        if (tracks == null) return null;
        var index = Array.FindIndex(tracks, t => t.Hand == lead.Hand);
        if (index < 0 || Insert(tracks[index], lead.Hand, plan.Strokes.Where(s => s.NoteId != slide.Id),
            [], frames, model) is not { } joined) return null;
        tracks[index] = joined;
        return TechniqueVerification.Replace(plan, tracks, [stroke], model, token,
            acceptTrace: trace => trace.FirstOrDefault(t => t.NoteId == slide.Id && t.RemainingAreas == 0)?.Time >= start);
    }

    // 先让短轨走完，再清慢轨的前段。两条轨须一起重判，提前单独评估预划会漏掉这个解。
    private static HandPlan? DeferPrefix(HandPlan plan, Dictionary<HandSide, HandTrack> tracks,
        List<PlannedStroke> keep, PlannedStroke prefix, PlannedStroke tail, Split split,
        HumanMotionModel model, CancellationToken token)
    {
        foreach (var gap in plan.Gaps)
        {
            var note = plan.Chart.Notes[gap.NoteId];
            if (note.SlidePath is not { IsWifi: false, Segments.Count: 1 } || note.IsHeadless ||
                note.SlideStartTime >= prefix.End || note.EndTime <= prefix.Start || note.EndTime >= tail.Start ||
                plan.Diagnostics!.SlideConnections.Any(c => c.PreviousId == note.Id || c.NextId == note.Id)) continue;
            var motion = CreateMotions(plan.Chart with { Notes = [note] }, token).Single();
            var path = ContactFrames(motion.FullPath ?? motion.Points, InputChannel.Touch, 0);
            var shift = path[^1].Time + model.PreferredStrikeIntervalSeconds - prefix.Start;
            if (shift <= 0 || prefix.End + shift >= tail.Start) continue;
            var delayed = split.Prefix.Select(f => f with { Time = f.Time + shift }).ToArray();
            var other = Other(prefix.Hand);
            var booked = keep.Append(tail);
            var first = Insert(tracks.GetValueOrDefault(other), other, booked, [], path, model);
            if (first == null) continue;
            var second = Insert(tracks[prefix.Hand], prefix.Hand, booked, [prefix], delayed, model);
            if (second == null) continue;
            var added = new PlannedStroke[]
            {
                new(note.Id, other, path[0].Time, path[^1].Time, InputChannel.Touch, HandTechnique.Slide)
                    { Method = "slide-gap" },
                prefix with { Start = delayed[0].Time, End = delayed[^1].Time },
                tail
            };
            var adjusted = split with { Prefix = delayed };
            if (TechniqueVerification.Replace(plan, new[] { first, second }.OrderBy(t => t.Hand).ToArray(),
                added, model, token, acceptTrace: trace => adjusted.WaitsForTail(prefix.NoteId, trace)) is { } result)
                return result;
        }
        return null;
    }

    // 两条慢轨可以错开出发。仅在尾判同拍、各有独立划手、前段之后有共同空档时成对尝试。
    private static HandPlan? Pair(HandPlan plan, ChartNote a, ChartNote b, HumanMotionModel model,
        double radiusTime, double slack, CancellationToken token)
    {
        var old = plan.Strokes.Where(s => s.NoteId == a.Id || s.NoteId == b.Id).OrderBy(s => s.NoteId).ToArray();
        if (old.Length != 2 || old[0].Hand == old[1].Hand || old[0].NoteId == old[1].NoteId ||
            old.Any(s => s.Method is "shared-path" or "inward-release" or "inward-return") ||
            Math.Abs(a.EndTime - b.EndTime) > model.PreferredStrikeIntervalSeconds) return null;
        var start = Math.Max(a.SlideStartTime, b.SlideStartTime);
        var end = Math.Min(a.EndTime, b.EndTime);
        if (plan.Chart.Notes.Any(n => n.Kind != NoteKind.Slide && n.Time > start && n.Time < end - Step)) return null;

        foreach (var at in new[] { start, Math.Max(start, old.Max(s => s.Start)) }.Distinct())
        {
            var routes = old.Select(s =>
            {
                var n = plan.Chart.Notes[s.NoteId];
                return Routes(plan.Chart, n, at, n.SlidePath!.Length * radiusTime, slack).ToArray();
            }).ToArray();
            foreach (var left in routes[0])
            foreach (var right in routes[1])
            {
                Split[] splits = [left, right];
                if (Math.Min(left.Resume, right.Resume) - Math.Max(left.Free, right.Free) < slack) continue;
                if (SharedCenter(plan, old, splits, radiusTime, model, token) is { } center) return center;
                if (SharedCircle(plan, old, splits, slack, model, token) is { } shared) return shared;
                if (PreparePair(plan, old, splits, model, token) is { } pair) return pair;
            }
        }
        // 两手在内圈汇合时，单独沿模板加速会撞掌。保留分工时已经找到的让位轨迹。
        foreach (var splits in PairedRoutes(plan, old, model, slack))
            if (PreparePair(plan, old, splits, model, token) is { } pair) return pair;
        return null;
    }

    private static IEnumerable<Split[]> PairedRoutes(HandPlan plan, PlannedStroke[] old, HumanMotionModel model, double slack)
    {
        var paths = old.Select(s => plan.Replay.TrackFor(s.Hand)!.Frames
            .Where(f => f.Time >= s.Start && f.Time <= s.End).ToArray()).ToArray();
        var n = paths[0].Length;
        if (n < 3 || paths[1].Length != n || paths.Any(path => path[^1].Contacts.Count != 0 ||
            path.Take(n - 1).Any(f => f.Contacts is not [{ Channel: InputChannel.Touch }]))) yield break;

        // 每步取两掌较长的行程，共用一条时间轴。独立重定时会抹掉原先的错峰。
        var distance = new double[n];
        for (var i = 0; i < n; i++)
        {
            if (Math.Abs(paths[0][i].Time - paths[1][i].Time) > 1e-7) yield break;
            if (i > 0) distance[i] = distance[i - 1] + Math.Max(
                paths[0][i - 1].Position.DistanceTo(paths[0][i].Position),
                paths[1][i - 1].Position.DistanceTo(paths[1][i].Position));
        }
        var start = paths[0][0].Time;
        // 两掌同步转向时尽量以舒适速度过弯。中间还要留出完整的放手、等待和补尾时间。
        var travel = 1.5 * distance[^1] * model.Geometry.JudgementRadiusMillimeters;
        var budget = (old.Min(s => s.End) - start - slack) / 2;
        var duration = Math.Clamp(budget, travel / model.PreparationSpeed, travel / model.PreferredSpeedMillimetersPerSecond);
        var count = (int)Math.Ceiling(duration / Step);
        if (count < 2 || start + count * Step + slack >= old.Min(s => s.End)) yield break;
        var tracks = new HandTrack[2];
        for (var h = 0; h < 2; h++)
        {
            var frames = new HandFrame[count + 1];
            var k = 1;
            for (var i = 0; i <= count; i++)
            {
                var u = (double)i / count;
                var target = distance[^1] * u * u * (3 - 2 * u);
                while (k < n - 1 && distance[k] <= target) k++;
                var length = distance[k] - distance[k - 1];
                var t = length > 0 ? (target - distance[k - 1]) / length : 1;
                var position = ChartPoint.Lerp(paths[h][k - 1].Position, paths[h][k].Position, t);
                frames[i] = new(start + i * Step, position, i == count ? [] : paths[h][k - 1].Contacts);
            }
            tracks[h] = new(old[h].Hand, frames);
        }
        var notes = old.Select((s, i) => plan.Chart.Notes[s.NoteId] with { Id = i }).ToArray();
        var session = new PlaybackSession(plan.Chart with { Notes = notes }, PlayMode.Algorithm, new HandReplay(tracks).Events);
        session.Advance(start + (count + 2) * Step);
        var cuts = notes.Select(note => Cuts(session, note, tracks[note.Id].Frames.ToArray(), slack).ToArray()).ToArray();
        foreach (var a in cuts[0])
        foreach (var b in cuts[1])
            if (Math.Min(a.Resume, b.Resume) - Math.Max(a.Free, b.Free) >= slack) yield return [a, b];
    }

    private static HandPlan? PreparePair(HandPlan plan, PlannedStroke[] old, Split[] splits, HumanMotionModel model,
        CancellationToken token)
    {
        // 尾区相邻时，先落下的一掌可能提前触发另一尾。用同拍入场的备选保留两掌各自的收尾。
        var earlier = splits.Min(s => s.Resume);
        var later = splits.Max(s => s.Resume);
        var sync = later - earlier is > Step && later - earlier < model.PreferredStrikeIntervalSeconds;
        foreach (var align in sync ? new[] { false, true } : [false])
        {
            var tracks = new List<HandTrack>();
            var strokes = new List<PlannedStroke>();
            var routes = splits.Select(s => align && s.Resume < later
                ? s with { Tail = s.Tail.Select(f => f with { Time = f.Time + (later - s.Resume) }).ToArray() } : s).ToArray();
            for (var i = 0; i < old.Length; i++)
            {
                var s = old[i];
                var split = routes[i];
                var keep = plan.Strokes.Where(p => p != s && p.Hand == s.Hand);
                var track = FanSweep.Join(plan.Replay.TrackFor(s.Hand), keep, [s], [.. split.Prefix, .. split.Tail], model);
                if (track == null) break;
                tracks.Add(track);
                strokes.Add(s with { Start = split.Prefix[0].Time, End = split.Free, FullPath = null, Method = "slide-prepare" });
                strokes.Add(s with { Start = split.Resume, End = split.Tail[^1].Time, FullPath = null, Method = "slide-resume" });
            }
            if (tracks.Count != 2) continue;
            if (Verify(plan, tracks, strokes, Math.Min(old.Min(s => s.Start), routes[0].Prefix[0].Time),
                Math.Max(old.Max(s => s.End), routes.Max(s => s.Tail[^1].Time)), model, token,
                trace => routes[0].WaitsForTail(old[0].NoteId, trace) && routes[1].WaitsForTail(old[1].NoteId, trace)) is { } pair)
                return pair;
        }
        return null;
    }

    // 对向 v 或异侧镜像 S/Z。横掌沿两轨的中线扫过 B、C，离屏后各用本侧手补尾。
    private static HandPlan? SharedCenter(HandPlan plan, PlannedStroke[] old, Split[] splits, double radiusTime,
        HumanMotionModel model, CancellationToken token)
    {
        var a = plan.Chart.Notes[old[0].NoteId];
        var b = plan.Chart.Notes[old[1].NoteId];
        var p = a.SlidePath!;
        var q = b.SlidePath!;
        var shapes = (p.Segments[0].Shape, q.Segments[0].Shape);
        if (shapes == ("v", "v"))
        {
            if (a.StartPosition != b.EndPosition || b.StartPosition != a.EndPosition) return null;
        }
        else if (shapes is not (("s", "z") or ("z", "s")) || a.StartPosition == b.StartPosition) return null;
        var first = Side(splits[0].Tail[^1].Position);
        if (first == Side(splits[1].Tail[^1].Position)) return null;

        // 取进心段两侧的中点确定推掌方向。用既有横掌和 B 圈半径，不扩张触区。
        var middle = ChartPoint.Lerp(p.PointAtDistance(1d / 3), q.PointAtDistance(1d / 3), .5);
        var length = middle.DistanceTo(default);
        if (length < 1e-7) return null;
        var radius = SlidePath.TouchPosition("B1").DistanceTo(default);
        var axis = new ChartPoint(-middle.Y / length, middle.X / length);
        var from = ChartPoint.Lerp(default, middle, radius / length);
        var to = new ChartPoint(-from.X, -from.Y);
        // 掌面已经通过中央，分手后从 B 圈向外补，不让两手在 C 区重新相向落下。
        splits = splits.Select(s => s with { Tail = s.Tail.SkipWhile(f => f.Position.DistanceTo(default) < radius).ToArray() }).ToArray();
        if (splits.Any(s => s.Tail.Length < 2)) return null;
        var start = splits[0].Prefix[0].Time;
        var end = start + 2 * radius * radiusTime;
        if (splits.Min(s => s.Resume) - end < model.PreferredStrikeIntervalSeconds) return null;
        var palm = ContactFrames([new(start, from, axis), new(end, to, axis)], InputChannel.Touch, 0);
        var ids = new HashSet<int> { a.Id, b.Id };
        var index = Side(from) == first ? 0 : 1;
        foreach (var i in new[] { index, 1 - index })
        {
            var hand = i == 0 ? first : Other(first);
            var tracks = TechniqueVerification.Join(plan, ids, h => h == hand
                ? [.. palm, .. splits[i].Tail] : splits[1 - i].Tail, model);
            if (tracks == null) continue;
            var strokes = new List<PlannedStroke>
            {
                new(old[i].NoteId, hand, start, end, InputChannel.Touch, HandTechnique.Slide) { Method = "shared-center" }
            };
            for (var k = 0; k < 2; k++)
                strokes.Add(old[k] with { Hand = k == 0 ? first : Other(first), Start = splits[k].Resume,
                    End = splits[k].Tail[^1].Time, FullPath = null, Method = "slide-resume" });
            var candidate = Verify(plan, tracks, strokes, old.Min(s => s.Start), Math.Max(a.EndTime, b.EndTime),
                model, token, trace =>
                    splits[0].WaitsForTail(a.Id, trace, end) && splits[1].WaitsForTail(b.Id, trace, end));
            if (candidate != null) return candidate;
        }
        return null;
    }

    // 同向的两条对径 p/q 共用内圈。两手各清入口，一手沿圈继续带过另一条的后半圈。
    private static HandPlan? SharedCircle(HandPlan plan, PlannedStroke[] old, Split[] splits, double slack,
        HumanMotionModel model, CancellationToken token)
    {
        var a = plan.Chart.Notes[old[0].NoteId];
        var b = plan.Chart.Notes[old[1].NoteId];
        if (a.SlidePath!.Segments is not [{ Shape: "p" or "q" } first] ||
            b.SlidePath!.Segments is not [var otherSegment] || otherSegment.Shape != first.Shape ||
            Math.Abs(a.StartPosition - b.StartPosition) != 4 || Math.Abs(a.EndPosition - b.EndPosition) != 4) return null;

        var lead = splits[0].Prefix;
        var other = splits[1].Prefix;
        // 找两段弧的接缝，拼出的连续轨迹仍须通过实际速度和消区检查。
        var join = Enumerable.Range(1, other.Length - 2).MinBy(i => lead[^1].Position.DistanceTo(other[i].Position));
        var cut = Array.FindIndex(other, f => f.Position.DistanceTo(default) <= .5);
        if (cut <= 0 || cut >= join) return null;
        HandFrame[] circle = [.. lead[..^1], .. other[join..]];
        var helper = other[..(cut + 1)];
        helper[^1] = helper[^1] with { Contacts = [] };
        var start = lead[0].Time;
        var wait = splits.Min(s => s.Resume) - start - (circle.Length - 1) * Step;
        if (wait < slack) return null;
        var strokes = new List<PlannedStroke>();
        var ids = new HashSet<int> { a.Id, b.Id };
        IReadOnlyList<HandFrame> Frames(HandSide hand)
        {
            var i = Side(lead[0].Position) == hand ? 0 : 1;
            var prefix = (i == 0 ? circle : helper).Select((f, j) => f with { Time = start + j * Step }).ToArray();
            var finish = Side(splits[0].Tail[^1].Position) == hand ? 0 : 1;
            var split = splits[finish];
            strokes.Add(old[i] with { Hand = hand, Start = prefix[0].Time, End = prefix[^1].Time,
                FullPath = null, Method = "slide-prepare" });
            strokes.Add(old[finish] with { Hand = hand, Start = split.Resume, End = split.Tail[^1].Time,
                FullPath = null, Method = "slide-resume" });
            return [.. prefix, .. split.Tail];
        }
        var tracks = TechniqueVerification.Join(plan, ids, Frames, model);
        if (tracks == null) return null;
        var free = start + (circle.Length - 1) * Step;
        return Verify(plan, tracks, strokes, old.Min(s => s.Start), Math.Max(a.EndTime, b.EndTime),
            model, token, trace =>
                splits[0].WaitsForTail(a.Id, trace, free) && splits[1].WaitsForTail(b.Id, trace, free));
    }

    private static IEnumerable<Split> Routes(Chart chart, ChartNote note, double start, double travel, double slack, double scale = 1)
    {
        var path = note.SlidePath!;
        var segment = path.Segments.Count - 1;
        var table = SlideJudgeTables.Get(SlidePath.GetTemplate(path.Segments[segment]).Name);
        if (segment == 0 && table.Queues[0].Length < 4) yield break;

        // 先按快速扫动的速度试划。用掌面实际触区和末区判定偏差确定断点和等待时间。
        var count = Math.Max(2, (int)Math.Ceiling(travel / Step));
        var points = Enumerable.Range(0, count + 1).Select(i =>
            new ContactPoint(start + i * Step, ChartPoint.Lerp(default, path.PointAtDistance((double)i / count), scale))).ToArray();
        var frames = ContactFrames(points, InputChannel.Touch, 0);
        var inputs = new HandReplay([new(HandSide.Left, frames)]).Events;
        var local = note with { Id = 0 };
        var session = new PlaybackSession(chart with { Notes = [local] }, PlayMode.Algorithm, inputs);
        session.Advance(frames[^1].Time + 2 * Step);
        foreach (var split in Cuts(session, local, frames, slack)) yield return split;
    }

    private static IEnumerable<Split> Cuts(PlaybackSession session, ChartNote note, HandFrame[] frames, double slack)
    {
        var hit = session.GetResult(note);
        if (hit?.DifferenceSeconds is not { } error || -error < slack) yield break;
        var count = frames.Length - 1;
        var start = frames[0].Time;
        var segment = note.SlidePath!.Segments.Count - 1;
        var wait = Math.Round(-error / Step) * Step;
        var trace = session.SlideTrace.Where(t => t.NoteId == note.Id && t.Segment == segment && t.Branch == 0).ToArray();
        foreach (var remaining in new[] { 1, 2 })
        {
            // 离屏会再消掉当前按住的一区。取两次推进之间的中点，给掌缘留余量。
            var entry = trace.FirstOrDefault(t => t.RemainingAreas == remaining + 1);
            var exit = trace.FirstOrDefault(t => t.RemainingAreas <= remaining);
            if (entry == null || exit == null) continue;
            var cut = (int)Math.Round(((entry.Time + exit.Time) / 2 - start) / Step);
            if (cut < count / 2 || cut >= count) continue;
            var prefix = frames[..(cut + 1)];
            prefix[^1] = prefix[^1] with { Contacts = [] };
            var tail = frames[cut..].Select(f => f with { Time = f.Time + wait }).ToArray();
            yield return new(prefix, tail);
        }
    }

    private static HandPlan? Schedule(HandPlan plan, ChartNote note, PlannedStroke[] old, Split split,
        HumanMotionModel model, CancellationToken token)
    {
        var first = split.Prefix;
        var tail = split.Tail;
        var preferred = old.FirstOrDefault()?.Hand ?? Side(first[0].Position);
        var lead = plan.Strokes.LastOrDefault(s => s.Start <= first[0].Time &&
            plan.Chart.Notes[s.NoteId] is { Kind: NoteKind.Tap } tap &&
            tap.StartPosition == note.StartPosition && tap.Time >= note.Time && tap.Time <= note.SlideStartTime);
        var entry = lead?.Hand ?? preferred;
        var starts = old.Length == 0 || entry != preferred ? new[] { entry, Other(entry) } : [preferred];
        var keep = plan.Strokes.Where(s => s.NoteId != note.Id).ToList();
        var start = first[0].Time;
        var end = Math.Max(note.EndTime, tail[^1].Time);
        foreach (var hand in starts)
        {
            var originalTracks = plan.Tracks.ToDictionary(t => t.Hand);
            if (hand != preferred && old.Length > 0)
            {
                if (Insert(originalTracks[preferred], preferred, keep, old, [], model) is not { } previous) continue;
                originalTracks[preferred] = previous;
            }
            var track = originalTracks.GetValueOrDefault(hand);
            var replace = hand == preferred ? old : [];
            var stroke = new PlannedStroke(note.Id, hand, start, split.Free, InputChannel.Touch, HandTechnique.Slide)
                { Method = "slide-prepare" };
            // 先预划，只有前段确实占手时才把短划留到最后。
            var prefix = Insert(track, hand, keep, replace, first, model);
            var whole = split.Whole();
            var hits = plan.Chart.Notes.Where(n => n.Kind != NoteKind.Slide &&
                n.Time > start && n.Time < whole[0].Time).ToArray();
            if (prefix == null && hits.Length > 0 && (note.SlidePath!.Length <= 2.000001 || hits.All(n => n.Kind == NoteKind.Touch)) &&
                Insert(track, hand, keep, replace, whole, model) is { } late)
            {
                var close = stroke with { Start = whole[0].Time, End = tail[^1].Time, Method = "slide-late" };
                var revised = new Dictionary<HandSide, HandTrack>(originalTracks);
                revised[hand] = late;
                var assigned = new List<PlannedStroke> { close };
                Reassign(plan, stroke with { End = start }, close, [.. keep, close], revised, assigned, model, token);
                if (Verify(plan, revised.Values, assigned, start, end, model, token,
                    trace => trace.FirstOrDefault(t => t.NoteId == note.Id && t.RemainingAreas == 0)?.Time >= close.Start)
                    is { } deferred) return deferred;
            }

            if (prefix == null) continue;
            // 同一轨迹上再来一颗快星时，最后一次送手可以同时清掉两条尾判。
            foreach (var other in keep.Where(s => s.Technique == HandTechnique.Slide && s.Method == "free" &&
                s.Start > split.Free && s.Start < tail[^1].Time && s.End >= split.Resume - model.PreferredStrikeIntervalSeconds &&
                plan.Chart.Notes[s.NoteId].SlidePath!.Segments[^1] == note.SlidePath!.Segments[^1]))
            {
                if (keep.Count(s => s.NoteId == other.NoteId) != 1) continue;
                var shared = other with { Method = "shared-tail" };
                var tracks = new Dictionary<HandSide, HandTrack>(originalTracks) { [hand] = prefix };
                var added = new List<PlannedStroke> { stroke, shared };
                Reassign(plan, stroke, shared, [.. keep, stroke], tracks, added, model, token);
                if (Verify(plan, tracks.Values, added, start, end, model, token,
                    trace => split.WaitsForTail(note.Id, trace, finish: shared)) is { } both) return both;
            }
            // 看尾段落在哪一侧。腾手后原划手可能已经接了别的键。
            var side = Side(tail[tail.Length / 2].Position);
            foreach (var finish in new[] { side, Other(side) })
            {
                var owner = finish == hand ? prefix : originalTracks.GetValueOrDefault(finish);
                if (Insert(owner, finish, keep.Append(stroke), [], tail, model) is not { } completed) continue;
                var tracks = new Dictionary<HandSide, HandTrack>(originalTracks);
                tracks[hand] = prefix;
                tracks[finish] = completed;
                var close = stroke with { Hand = finish, Start = split.Resume, End = tail[^1].Time, Method = "slide-resume" };
                if (plan.Gaps.Count > 0 &&
                    DeferPrefix(plan, tracks, keep, stroke, close, split, model, token) is { } deferredPair)
                    return deferredPair;
                var assigned = new List<PlannedStroke> { stroke, close };
                var arranged = new Dictionary<HandSide, HandTrack>(tracks);
                Reassign(plan, stroke, close, [.. keep, stroke, close], arranged, assigned, model, token);
                bool Accept(IReadOnlyList<SlideTrace> trace) =>
                    split.WaitsForTail(note.Id, trace) &&
                    !trace.Any(t => t.NoteId == note.Id && t.Time < start && t.Segment == note.SlidePath!.Segments.Count - 1 && t.RemainingAreas <= 2);
                if (assigned.Count > 2 && Verify(plan, arranged.Values, assigned, start, end, model, token,
                    Accept) is { } better) return better;
                if (Verify(plan, tracks.Values, [stroke, close], start, end, model, token,
                    Accept) is { } regular) return regular;
            }
        }
        return null;
    }

    private static HandPlan? Verify(HandPlan plan, IEnumerable<HandTrack> tracks, List<PlannedStroke> added,
        double start, double end, HumanMotionModel model, CancellationToken token,
        Func<IReadOnlyList<SlideTrace>, bool> accept)
    {
        token.ThrowIfCancellationRequested();
        var candidate = TechniqueVerification.Replace(plan, tracks.OrderBy(t => t.Hand).ToArray(),
            added, model, token, acceptTrace: accept);
        if (candidate == null) return null;
        // 把离屏回正也计入比较，避免把停在对侧的旧等待姿势误当成整段穿臂。
        var original = PlayerMotion.ForReplay(plan.Replay);
        bool Interferes(HandReplay replay)
        {
            var proposed = PlayerMotion.ForReplay(replay);
            var delta = 0;
            for (var i = (long)Math.Floor(start / Step); i * Step < end; i++)
            {
                if (PlayerMotion.Overlap(proposed.At(i * Step))) delta++;
                if (PlayerMotion.Overlap(original.At(i * Step))) delta--;
            }
            return delta > 0;
        }
        if (!Interferes(candidate.Replay)) return candidate;
        // 预划腾手后，守 C 和补尾可以重新分工。先连同支点一起试，再决定是否改回连续划。
        var adjusted = CenterHold.MakeRoom(candidate, model, token, start, end, accept);
        if (adjusted != candidate && !Interferes(adjusted.Replay)) return adjusted;
        candidate = adjusted;
        var recovered = HandPreparation.Improve(candidate, model, token);
        return !Interferes(recovered.Replay) ? candidate : null;
    }

    private static HandSide Side(ChartPoint point) => point.X < 0 ? HandSide.Left : HandSide.Right;

    private static HandSide Other(HandSide hand) => hand == HandSide.Left ? HandSide.Right : HandSide.Left;

    private static HandTrack? Insert(HandTrack? track, HandSide hand, IEnumerable<PlannedStroke> keep,
        PlannedStroke[] old, HandFrame[] frames, HumanMotionModel model) =>
        track == null ? new(hand, frames) : FanSweep.Join(track, keep.Where(s => s.Hand == hand), old, frames, model);

    // 中途原来靠滑轨蹭到的键要恢复独立击打。普通单击按同侧就近接，双押按左右重新分配。
    private static void Reassign(HandPlan plan, PlannedStroke first, PlannedStroke tail, List<PlannedStroke> booked,
        Dictionary<HandSide, HandTrack> tracks, List<PlannedStroke> added, HumanMotionModel model, CancellationToken token)
    {
        var hands = new[] { HandSide.Left, HandSide.Right };
        var middle = plan.Chart.Notes.Where(n => n.Kind != NoteKind.Slide &&
            n.Time >= first.End + Step && Math.Max(n.Time + Pulse, n.EndTime) <= tail.Start - Step).ToArray();
        if (middle.Length == 0) return;
        var linked = booked.Select(s => s.SweepFromNoteId).OfType<int>().ToHashSet();
        linked.UnionWith(plan.Diagnostics!.CoveredDemands.SelectMany(c => c.ActionDemandIds));
        var motions = CreateMotions(plan.Chart with { Notes = middle }, token);
        foreach (var beat in motions.GroupBy(m => Math.Round(m.Note.Time, 7)).OrderBy(g => g.Key))
        {
            var hits = beat.OrderBy(m => m.Points[0].Position.X).ToArray();
            if (hits.Length > 2) continue;
            var prior = booked.Where(s => hits.Any(m => m.Note.Id == s.NoteId)).ToArray();
            if (prior.Length > 1 || prior.Any(s => s.Technique != HandTechnique.Strike || linked.Contains(s.NoteId) ||
                s.Method is not "free" && s.Channel != InputChannel.Button)) continue;
            var from = hits[0].Points[0].Position;
            var side = from.X < 0 ? HandSide.Left : HandSide.Right;
            if (hits.Length == 1 && prior.Length > 0 && (prior[0].Hand == side || side != first.Hand ||
                Math.Abs(from.X) <= model.HandBodyRadiusMillimeters / model.Geometry.JudgementRadiusMillimeters))
                continue;
            // 一拍整体试排。原有长按、扫键和其他滑轨均为不可侵占的预约。
            var remaining = booked.Except(prior).ToList();
            var revised = new Dictionary<HandSide, HandTrack>(tracks);
            var changes = new List<PlannedStroke>();
            var feasible = true;
            foreach (var hand in hands)
            {
                var remove = prior.Where(s => s.Hand == hand).ToArray();
                var hit = hits.Length == 2 ? hits[hand == HandSide.Left ? 0 : 1] :
                    hand == (prior.Length == 0 ? first.Hand : side) ? hits[0] : null;
                if (hit == null && remove.Length == 0) continue;
                var frames = hit == null ? [] : ContactFrames(hit.Points, hit.Channel, 0, hit.Profile);
                var track = Insert(tracks.GetValueOrDefault(hand), hand, remaining, remove, frames, model);
                if (track == null)
                {
                    feasible = false;
                    break;
                }
                revised[hand] = track;
                if (hit != null) changes.Add(new(hit.Note.Id, hand, frames[0].Time, frames[^1].Time, hit.Channel)
                    { Method = "slide-gap-strike" });
            }
            if (!feasible) continue;
            foreach (var pair in revised) tracks[pair.Key] = pair.Value;
            booked.RemoveAll(prior.Contains);
            booked.AddRange(changes);
            added.AddRange(changes);
        }
    }
}
