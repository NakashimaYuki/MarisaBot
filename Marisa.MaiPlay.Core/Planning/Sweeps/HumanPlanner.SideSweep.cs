using static MaiPlay.Core.ContactTrajectoryCompiler;

namespace MaiPlay.Core;

public static partial class HumanPlanner
{
    // 同侧短弧反复起扫，允许下一串平移一个键。按谱面识别，避免搜索分段和换手打断整组。
    private static HandPlan RepeatSideSweeps(HandPlan plan, HumanMotionModel model, CancellationToken token)
    {
        var notes = plan.Chart.Notes.Where(n => n.Kind != NoteKind.Slide).OrderBy(n => n.Time).ToArray();
        var fast = Math.Min(HumanMotionModel.FastSweepIntervalSeconds, model.PreferredStrikeIntervalSeconds / 2);
        bool Tap(int i) => i < notes.Length && notes[i] is { Kind: NoteKind.Tap, IsStar: false };
        int Step(int a, int b) => PatternAnalyzer.ButtonStep(notes[a].StartPosition, notes[b].StartPosition);
        int ArcEnd(int start, int direction)
        {
            var end = start + 1;
            while (Tap(end) && notes[end].Time > notes[end - 1].Time &&
                   notes[end].Time - notes[end - 1].Time <= fast + Epsilon &&
                   (end + 1 == notes.Length || notes[end + 1].Time > notes[end].Time) &&
                   Step(end - 1, end) == direction) end++;
            return end;
        }

        for (var i = 0; i + 5 < notes.Length; i++)
        {
            if (!Tap(i) || !Tap(i + 1)) continue;
            var direction = Step(i, i + 1);
            if (Math.Abs(direction) != 1) continue;
            var end = ArcEnd(i, direction);
            var width = end - i;
            if (width is < 3 or > 4) continue; // 单侧至多半圈
            var span = notes[end - 1].Time - notes[i].Time;
            var fastArc = (width - 1) * Math.PI / 4 * CabinetGeometry.ButtonRadius * model.Geometry.JudgementRadiusMillimeters >
                span * model.MaxSpeedMillimetersPerSecond;
            // 高速短弧扫完还要离屏回位。同样节奏重复时，给回程留出两次击打的时间。
            var interval = model.PreferredStrikeIntervalSeconds;
            while (Tap(end) && notes[end].Time > notes[end - 1].Time &&
                   Math.Abs(Step(end - width, end)) <= 1 && ArcEnd(end, direction) - end == width)
            {
                var gap = notes[end].Time - notes[end - 1].Time;
                var nextSpan = notes[end + width - 1].Time - notes[end].Time;
                if (gap > interval + Epsilon && (!fastArc || gap > 2 * interval + Epsilon ||
                    Math.Abs(nextSpan - span) > PlaybackSession.LogicStep)) break;
                end += width;
            }
            if (end == i + width) continue;
            token.ThrowIfCancellationRequested();
            var run = notes[i..end];
            var side = run.Sum(n => SlidePath.ButtonPosition(n.StartPosition).X);
            // 整组左右对称时按第一串的起键侧入手。
            if (Math.Abs(side) < Epsilon) side = SlidePath.ButtonPosition(run[0].StartPosition).X;
            var hand = side > 0 ? HandSide.Right : HandSide.Left;
            var ids = run.Select(n => n.Id).ToHashSet();
            if (!fastArc && !plan.Strokes.Any(s => ids.Contains(s.NoteId) && s.Hand != hand)) continue;
            // 原手顺可能从最后一键跨到对侧的单点。交回空手，不能直接截断后续长扫。
            ChartNote? tail = null;
            if (Tap(end) && plan.Strokes.Any(s => s.NoteId == notes[end].Id &&
                (s.SweepFromNoteId == run[^1].Id || fastArc && s.Hand == hand && s.SweepFromNoteId == null &&
                 s.Start - run[^1].Time < interval && !plan.Strokes.Any(t => t.SweepFromNoteId == s.NoteId))))
            {
                tail = notes[end];
                ids.Add(tail.Id);
            }
            if (!TechniqueVerification.SelfContained(plan, ids)) continue;
            plan = SweepOnOneSide(plan, run, width, direction, hand, tail, ids, model, token) ?? plan;
            i = end - 1;
        }
        return plan;
    }

    private static HandPlan? SweepOnOneSide(HandPlan plan, ChartNote[] run, int width, int direction, HandSide hand,
        ChartNote? tail, HashSet<int> ids, HumanMotionModel model, CancellationToken token)
    {
        var strokes = new List<PlannedStroke>();
        var frames = ScreenSweep(run, width, direction, hand, strokes);
        if (frames == null) return null;
        HandFrame[]? other = null;
        if (tail != null)
        {
            var key = SlidePath.ButtonPosition(tail.StartPosition, CabinetGeometry.ButtonRadius);
            other = [new(tail.Time, key, Fingers(key, InputChannel.Button)), new(tail.Time + Pulse, key, [])];
            strokes.Add(new(tail.Id, hand == HandSide.Left ? HandSide.Right : HandSide.Left,
                tail.Time, tail.Time + Pulse, InputChannel.Button));
        }
        var tracks = TechniqueVerification.Join(plan, ids, h => h == hand ? frames : other, model);
        return tracks == null ? null : TechniqueVerification.Replace(plan, tracks, strokes, model, token);
    }

    internal static List<HandFrame>? ScreenSweep(ChartNote[] run, int width, int direction, HandSide hand,
        List<PlannedStroke> strokes, string method = "side-sweep")
    {
        var frames = new List<HandFrame>();
        for (var i = 0; i < run.Length; i++)
        {
            var note = run[i];
            var first = i % width == 0;
            var p = first ? SlidePath.ButtonPosition(note.StartPosition, ScreenRadius)
                : ScreenEntry(note.StartPosition, direction, ScreenRadius);
            var hit = new HandFrame(note.Time, p, Fingers(p, InputChannel.Touch));
            if (!first)
            {
                var prev = frames[^1];
                var count = Math.Max(2, (int)Math.Ceiling((note.Time - prev.Time) * PlaybackSession.LogicHz));
                var arc = new HandFrame[count];
                SweepArc(arc, prev.Position, prev.Time, hit, direction, InputChannel.Touch);
                frames.AddRange(arc.AsSpan(1));
            }
            frames.Add(hit);
            strokes.Add(new(note.Id, hand, note.Time, note.Time + Pulse, InputChannel.Touch, HandTechnique.Rotation)
                { Method = method, SweepFromNoteId = first ? null : run[i - 1].Id });
            if (i % width != width - 1) continue;
            // 末区触发后离屏回位，回程不能沿原弧反扫。
            if (i + 1 < run.Length && run[i + 1].Time - note.Time < Pulse + PlaybackSession.LogicStep) return null;
            frames.Add(new(note.Time + Pulse, p, []));
        }
        return frames;
    }
}
