using static MaiPlay.Core.ContactTrajectoryCompiler;

namespace MaiPlay.Core;

// 每对只算一次落手。第二音必须由延迟后的真实触摸边沿判定。
internal static class PinchStrike
{
    private readonly record struct Pair(ChartNote Button, ChartNote Screen, HandSide Hand);

    internal static HandPlan Improve(HandPlan plan, HumanMotionModel model, double delay, CancellationToken token)
    {
        if (delay == 0) return plan;
        var notes = plan.Chart.Notes.Where(n => n.Kind != NoteKind.Slide).OrderBy(n => n.Time).ToArray();
        // 响应差与拍距的残差须能落在两颗音符的 Critical Perfect 判定窗内。普通纵连仍限每秒超过 20 音。
        bool Fits(double step) => step > 0 && step * 2 < model.PreferredStrikeIntervalSeconds &&
            Math.Abs(step - delay) <= 2 * (HeadJudgements.TapCriticalWindow - PlaybackSession.LogicStep);
        bool Fast(double step) => step < .05 - 1e-8 && Fits(step);
        bool Single(int i) => notes[i] is { Kind: NoteKind.Tap, IsStar: false } &&
            (i == 0 || notes[i - 1].Time < notes[i].Time) && (i + 1 == notes.Length || notes[i + 1].Time > notes[i].Time);
        HandSide Original(ChartNote n) => plan.Strokes.FirstOrDefault(s => s.NoteId == n.Id)?.Hand ?? HandSide.Left;
        var sweeps = plan.Strokes.Where(s => s.Method == "side-sweep").ToDictionary(s => s.NoteId);
        var interval = model.PreferredStrikeIntervalSeconds;
        bool Dense(int i) => Single(i) && notes[i].StartPosition == notes[i - 1].StartPosition &&
            2 * (notes[i].Time - notes[i - 1].Time) < interval;
        for (var i = 0; i + 1 < notes.Length; i++)
        {
            if (!Single(i)) continue;
            if (Dense(i + 1) && (i == 0 || !Single(i - 1) || !Dense(i)))
            {
                var stop = i + 2;
                while (stop < notes.Length && Dense(stop)) stop++;
                // 普通交替已让双手各欠一次完整回弹，或同一手连续扫了至少三串才考虑狗刨。
                var deficit = 0d;
                for (var j = i + 2; j < stop; j++) deficit += interval - (notes[j].Time - notes[j - 2].Time);
                HandSide? rested = null;
                if (stop - i == 4 && i > 0 && notes[i].Time - notes[i - 1].Time < interval &&
                    sweeps.TryGetValue(notes[i - 1].Id, out var sweep))
                {
                    var count = 0;
                    for (var j = i - 1; j >= 0 && sweeps.TryGetValue(notes[j].Id, out var s) && s.Hand == sweep.Hand; j--)
                    {
                        if (notes[j + 1].Time - notes[j].Time > 2 * interval) break;
                        if (!s.SweepFromNoteId.HasValue) count++;
                    }
                    if (count >= 3) rested = Other(sweep.Hand);
                }
                if (rested.HasValue || deficit >= 2 * interval)
                {
                    var run = notes[i..(stop - (stop - i) % 2)];
                    var lead = rested ?? Original(notes[i]);
                    var trial = Scoop(plan, run, lead, delay, model, token) ??
                        Scoop(plan, run, Other(lead), delay, model, token);
                    // 刨不进内屏时，优先由休息手连掐两下，让扫手回位。
                    if (trial == null && rested.HasValue && Fits(run[1].Time - run[0].Time) && Fits(run[3].Time - run[2].Time))
                        trial = Play([new(run[0], run[1], lead), new(run[2], run[3], lead)]);
                    if (trial != null)
                    {
                        plan = trial;
                        i += run.Length - 1;
                        continue;
                    }
                }
            }
            var end = i + 1;
            while (end < notes.Length && Single(end) && notes[end].StartPosition == notes[i].StartPosition &&
                   Fast(notes[end].Time - notes[end - 1].Time)) end++;
            // 奇数尾音留给下一段。孤立两连沿用普通交替，只在高速串中处理短纵连。
            end -= (end - i) % 2;
            if (end == i || end - i == 2 && !(i > 0 && Fast(notes[i].Time - notes[i - 1].Time) ||
                end < notes.Length && Fast(notes[end].Time - notes[end - 1].Time))) continue;
            var first = Original(notes[i]);
            var pairs = new List<Pair>();
            for (var j = i; j < end; j += 2)
                pairs.Add(new(notes[j], notes[j + 1], (j - i) % 4 == 0 ? first : Other(first)));
            var swap = pairs.Select(p => p with { Hand = Other(p.Hand) }).ToList();
            plan = Play(pairs) ?? Play(swap) ?? (pairs.Count == 1
                ? Play(pairs, -2 * PlaybackSession.LogicStep) ?? Play(swap, -2 * PlaybackSession.LogicStep)
                : Play(pairs.Select(p => p with { Hand = first }).ToList())) ?? plan;
            i = end - 1;
        }

        // 双押楼梯的两列同时掐。只替换完整双扫，不能从长按或连续扫中间抽走一拍。
        var rows = notes.GroupBy(n => n.Time).Select(g => g.ToArray()).ToArray();
        bool DoubleTap(int i) => i < rows.Length && rows[i].Length == 2 &&
            rows[i].All(n => n is { Kind: NoteKind.Tap, IsStar: false });
        for (var i = 0; i + 3 < rows.Length; i++)
        {
            if (!DoubleTap(i)) continue;
            var pairs = new List<Pair>();
            var direction = 0;
            for (var j = i; DoubleTap(j) && DoubleTap(j + 1) && Fast(rows[j + 1][0].Time - rows[j][0].Time); j += 2)
            {
                if (j > i && !Fast(rows[j][0].Time - rows[j - 1][0].Time)) break;
                var next = rows[j + 1];
                var a = rows[j][0];
                var b = rows[j][1];
                int Step(ChartNote from, ChartNote to) => PatternAnalyzer.ButtonStep(from.StartPosition, to.StartPosition);
                var k = Step(a, next[0]) == Step(b, next[1]) ? 0 : 1;
                var step = Step(a, next[k]);
                if (Math.Abs(step) != 1 || step != Step(b, next[1 - k]) || Original(a) == Original(b)) break;
                if (direction != 0 && (step != direction ||
                    !rows[j - 1].All(prev => rows[j].Any(n => Step(prev, n) == step)))) break;
                direction = step;
                pairs.Add(new(a, next[k], Original(a)));
                pairs.Add(new(b, next[1 - k], Original(b)));
            }
            if (pairs.Count < 4) continue;
            plan = Play(pairs) ?? plan;
            i += pairs.Count - 1;
        }
        return plan;

        HandPlan? Play(List<Pair> pairs, double shift = 0)
        {
            token.ThrowIfCancellationRequested();
            var ids = pairs.SelectMany(p => new[] { p.Button.Id, p.Screen.Id }).ToHashSet();
            // 双扫改成掐键后，原来顺势扫到的末尾单键需要独立落下。
            var tail = pairs[0].Button.StartPosition != pairs[0].Screen.StartPosition
                ? plan.Strokes.FirstOrDefault(s => s.SweepFromNoteId is { } from && ids.Contains(from) &&
                    !ids.Contains(s.NoteId) && s.Channel == InputChannel.Button &&
                    plan.Chart.Notes[s.NoteId].Kind == NoteKind.Tap && s.Start > pairs[^1].Screen.Time)
                : null;
            if (tail != null) ids.Add(tail.NoteId);
            if (!TechniqueVerification.SelfContained(plan, ids)) return null;
            var strokes = new List<PlannedStroke>();
            var covered = new List<CoveredDemand>();
            var left = new List<HandFrame>();
            var right = new List<HandFrame>();
            foreach (var (a, b, hand) in pairs)
            {
                var frames = hand == HandSide.Left ? left : right;
                if (!AddPinch(a, b, hand, frames, strokes, covered, delay, shift)) return null;
            }
            if (tail != null)
            {
                var frames = tail.Hand == HandSide.Left ? left : right;
                if (frames.Count > 0 && frames[^1].Time >= tail.Start) return null;
                var point = SlidePath.ButtonPosition(plan.Chart.Notes[tail.NoteId].StartPosition, CabinetGeometry.ButtonRadius);
                frames.Add(new(tail.Start, point, Fingers(point, InputChannel.Button)));
                frames.Add(new(tail.End, point, []));
                strokes.Add(new(tail.NoteId, tail.Hand, tail.Start, tail.End, InputChannel.Button));
            }
            var tracks = TechniqueVerification.Join(plan, ids, h => h == HandSide.Left ? left : right, model);
            return tracks == null ? null : TechniqueVerification.Replace(plan, tracks, strokes, model, token,
                replaced: ids, covered: covered);
        }
    }

    internal static bool AddPinch(ChartNote a, ChartNote b, HandSide hand, List<HandFrame> frames,
        List<PlannedStroke> strokes, List<CoveredDemand> covered, double delay, double shift = 0)
    {
        var t = (a.Time + b.Time - delay - PlaybackSession.LogicStep) / 2 + shift;
        if (frames.Count > 0 && frames[^1].Time >= t) return false;
        var step = PatternAnalyzer.ButtonStep(a.StartPosition, b.StartPosition);
        var radial = SlidePath.ButtonPosition(a.StartPosition);
        var edge = step != 0 ? step : (hand == HandSide.Left ? -1 : 1) * Math.Sign(-radial.Y);
        var axis = new ChartPoint(-radial.Y * edge, radial.X * edge);
        // 底部和从下半圈向上爬的楼梯翻腕，拇指压键，四指向上搭入屏内。响应差跟随触屏通道。
        var p = SlidePath.ButtonPosition(a.StartPosition, CabinetGeometry.ButtonRadius);
        p = new(p.X + .07 * axis.X, p.Y + .07 * axis.Y);
        var reverse = a.StartPosition is 4 or 5 || (a.StartPosition, b.StartPosition) is (6, 7) or (3, 2);
        // 同键纵连让两手的拇指分别落在 A 区内侧，留出虎口跨度和另一手的空间。
        // 楼梯需要够到相邻 A 区，沿用靠近外缘的落点。
        var inner = step == 0
            ? new ChartPoint(.81 * radial.X + .085 * axis.X, .81 * radial.Y + .085 * axis.Y)
            : SlidePath.Polar(Math.Atan2(radial.Y, radial.X) + step * (Math.PI / 8 + .18), .96);
        if (CabinetGeometry.ButtonFace(p).DistanceTo(inner) + .035 + .04 > 2 * PalmHalfLength ||
            !ContactMapper.AreasAt(InputChannel.Touch, inner, .04).Contains($"A{b.StartPosition}")) return false;
        var contacts = reverse
            ? Fingers(inner, InputChannel.Touch).Select(c => c with
            {
                Id = "inside-" + c.Id, DelaySeconds = delay, RigidGroup = "pinch-inside",
                Offset = new(inner.X - p.X + c.Offset.X, inner.Y - p.Y + c.Offset.Y)
            }).ToArray()
            : Fingers(p, InputChannel.Button, axis);
        HandContact thumb = reverse ? new("outer-thumb", InputChannel.Button, default, .04) :
            new("pinch-thumb", InputChannel.Touch, new(inner.X - p.X, inner.Y - p.Y), .04) { DelaySeconds = delay };
        frames.Add(new(t, p, [.. contacts, thumb]));
        frames.Add(new(t + Pulse, p, []));
        strokes.Add(new(a.Id, hand, t, t + Pulse, InputChannel.Button) { Method = step == 0 ? "jack-pinch" : "stair-pinch" });
        covered.Add(new(b.Id, [a.Id]));
        return true;
    }

    // 狗刨：一手从键心向同位 A 区连续内扫，另一手接下一对。触屏输入按接触时间另加响应差。
    private static HandPlan? Scoop(HandPlan plan, ChartNote[] run, HandSide lead, double delay,
        HumanMotionModel model, CancellationToken token)
    {
        var ids = run.Select(n => n.Id).ToHashSet();
        if (!TechniqueVerification.SelfContained(plan, ids)) return null;
        var key = run[0].StartPosition;
        var button = SlidePath.ButtonPosition(key, CabinetGeometry.ButtonRadius);
        var glass = SlidePath.ButtonPosition(key, .93);
        var finish = SlidePath.TouchPosition($"A{key}");
        var travel = model.ButtonTransferTime(button, glass);
        var outer = Fingers(button, InputChannel.Button);
        var inner = Fingers(glass, InputChannel.Touch).Select(c => c with
            { Id = "scoop-" + c.Id, DelaySeconds = delay }).ToArray();
        var left = new List<HandFrame>();
        var right = new List<HandFrame>();
        var actions = new List<PlannedStroke>();
        for (var i = 0; i < run.Length; i += 2)
        {
            var a = run[i];
            var b = run[i + 1];
            var hand = i % 4 == 0 ? lead : Other(lead);
            var frames = hand == HandSide.Left ? left : right;
            var move = Math.Max(travel, b.Time - a.Time - delay);
            var late = a.Time + move + delay - b.Time;
            if (late > HeadJudgements.TapCriticalWindow - PlaybackSession.LogicStep) return null;
            var start = a.Time - late / 2;
            var enter = start + move;
            if (frames.Count > 0 && start <= frames[^1].Time + PlaybackSession.LogicStep) return null;
            frames.Add(new(start, button, outer));
            frames.Add(new(enter, glass, inner));
            frames.Add(new(enter + Pulse, finish, []));
            actions.Add(new(a.Id, hand, start, enter, InputChannel.Button, HandTechnique.Rotation) { Method = "jack-scoop" });
            actions.Add(new(b.Id, hand, enter, enter + Pulse, InputChannel.Touch, HandTechnique.Rotation)
                { Method = "jack-scoop", SweepFromNoteId = a.Id });
        }
        var tracks = TechniqueVerification.Join(plan, ids, h => h == HandSide.Left ? left : right, model);
        return tracks == null ? null : TechniqueVerification.Replace(plan, tracks, actions, model, token);
    }

    private static HandSide Other(HandSide hand) => hand == HandSide.Left ? HandSide.Right : HandSide.Left;
}
