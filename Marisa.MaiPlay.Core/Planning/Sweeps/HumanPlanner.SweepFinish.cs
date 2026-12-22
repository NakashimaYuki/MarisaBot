using static MaiPlay.Core.ContactTrajectoryCompiler;

namespace MaiPlay.Core;

public static partial class HumanPlanner
{
    // 外键连扫的末拍同时出现双押、内点和穿心直星。先扫足最后一键，
    // 再从直星起点推向对侧，经过的内点由真实掌面判定。
    private static HandPlan FinishSweep(HandPlan plan, HumanMotionModel model, CancellationToken token)
    {
        foreach (var error in plan.Errors)
        {
            var key = error.Note;
            if (key.Kind != NoteKind.Tap || plan.Strokes.Any(s => s.NoteId == key.Id)) continue;
            var at = key.Time;
            var notes = plan.Chart.Notes;
            var row = notes.Where(n => n.Kind != NoteKind.Slide && Math.Abs(n.Time - at) < Epsilon).ToArray();
            if (row.Where(n => n.Id != key.Id && n.Kind == NoteKind.Tap).ToArray() is not [var partner]) continue;
            var touches = row.Where(n => n.Kind == NoteKind.Touch).ToArray();
            if (touches.Length == 0) continue;
            var slide = notes.FirstOrDefault(n => n.SlidePath?.Segments is [{ Shape: "-" }] &&
                Math.Abs(n.StartPosition - n.EndPosition) == 4 && Math.Abs(n.SlideStartTime - at) < Epsilon &&
                (n.StartPosition == key.StartPosition || n.StartPosition == partner.StartPosition));
            var other = plan.Strokes.FirstOrDefault(s => s.NoteId == partner.Id);
            if (slide == null || other == null || plan.Diagnostics!.SlideConnections.Any(c =>
                c.PreviousId == slide.Id || c.NextId == slide.Id)) continue;
            var hand = other.Hand == HandSide.Left ? HandSide.Right : HandSide.Left;
            var prev = plan.Strokes.Where(s => s.Hand == hand && s.Start < at && s.Channel == InputChannel.Button)
                .MaxBy(s => s.Start);
            if (prev?.SweepFromNoteId is not { } from || at - prev.Start > HumanMotionModel.FastSweepIntervalSeconds) continue;
            var direction = PatternAnalyzer.ButtonStep(notes[prev.NoteId].StartPosition, key.StartPosition);
            if (Math.Abs(direction) != 1 ||
                PatternAnalyzer.ButtonStep(notes[from].StartPosition, notes[prev.NoteId].StartPosition) != direction) continue;

            var actions = new List<PlannedStroke> { prev };
            while (actions[^1].SweepFromNoteId is { } id) actions.Add(plan.Strokes.First(s => s.NoteId == id));
            var track = plan.Replay.TrackFor(hand)!;
            var frames = track.Frames.Where(f => f.Time >= actions[^1].Start && f.Time < prev.Start).ToList();
            var start = HumanMotionModel.PositionAt(track.Frames, prev.Start);
            var point = SlidePath.ButtonPosition(key.StartPosition, CabinetGeometry.ButtonRadius);
            var travel = RotationAngle(start, point, direction) * CabinetGeometry.ButtonRadius *
                model.Geometry.JudgementRadiusMillimeters / model.MaxSpeedMillimetersPerSecond;
            var hit = Math.Max(at, prev.Start + travel + Epsilon);
            if (hit > at + HeadJudgements.TapCriticalWindow) continue;
            var target = new HandFrame(hit, point, Fingers(point, InputChannel.Button));
            var arc = new HandFrame[(int)Math.Ceiling((hit - prev.Start) * PlaybackSession.LogicHz)];
            SweepArc(arc, start, prev.Start, target, direction, InputChannel.Button);
            frames.AddRange(arc);
            frames.Add(target);
            frames.Add(new(hit + Pulse, point, []));
            var last = new PlannedStroke(key.Id, hand, hit, hit + Pulse, InputChannel.Button, HandTechnique.Rotation)
                { Method = "sweep-finish", SweepFromNoteId = prev.NoteId };
            actions.Add(last);

            var pull = slide.StartPosition == key.StartPosition ? last : other;
            var origin = pull == last ? point : HumanMotionModel.PositionAt(plan.Replay.TrackFor(other.Hand)!.Frames, other.End);
            var enter = pull.End + PlaybackSession.LogicStep + model.Geometry.DistanceMillimeters(origin, slide.SlidePath!.PointAt(0))
                / model.MaxSpeedMillimetersPerSecond;
            var duration = Math.Max(slide.EndTime - enter, slide.SlidePath.Length * model.Geometry.JudgementRadiusMillimeters /
                model.MaxSpeedMillimetersPerSecond + PlaybackSession.LogicStep);
            var end = slide.SlidePath.PointAt(1);
            var path = ContactFrames([new(enter, slide.SlidePath.PointAt(0)), new(enter + duration, end),
                new(enter + duration + PlaybackSession.LogicStep, end)], InputChannel.Touch, 0);
            var second = new List<HandFrame>();
            (pull == last ? frames : second).AddRange(path);
            actions.Add(new(slide.Id, pull.Hand, enter, path[^1].Time, InputChannel.Touch, HandTechnique.Slide)
                { Method = "sweep-through" });
            var ids = actions.Select(s => s.NoteId).Concat(touches.Select(n => n.Id)).ToHashSet();
            var tracks = TechniqueVerification.Join(plan, ids, h => h == hand ? frames : second, model);
            if (tracks == null) continue;
            var covered = touches.Select(n => new CoveredDemand(n.Id, [slide.Id])).ToArray();
            plan = TechniqueVerification.Replace(plan, tracks, actions, model, token, replaced: ids, covered: covered) ?? plan;
        }
        return plan;
    }
}
