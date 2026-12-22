using static MaiPlay.Core.ContactTrajectoryCompiler;

namespace MaiPlay.Core;

public static partial class HumanPlanner
{
    // 双手沿内屏两侧相向扫动，合拢后抬手接回程双押。扫动中不交换左右手。
    private static HandPlan ImproveConvergingSweep(HandPlan plan, HumanMotionModel model, CancellationToken token,
        bool recoverShared = false)
    {
        var failed = plan.Errors.Where(e => e.Note.Kind == NoteKind.Tap).Select(e => e.Note.Id).ToHashSet();
        if (failed.Count == 0 && !plan.Chart.Notes.Any(n => n.IsEx)) return plan;
        var patterns = PatternAnalyzer.Analyze(GameplayDemandCompiler.Compile(plan.Chart, token));
        for (var i = 0; i < patterns.Count; i++)
        {
            var sweep = patterns[i];
            var run = sweep.Demands;
            if (sweep.Kind != PatternKind.ChordStream || sweep.Direction == sweep.SecondDirection ||
                run.Count % 2 != 0 || run.Any(d => d.Note is not { Kind: NoteKind.Tap, IsStar: false })) continue;

            // 紧接在扫尾的复打需要一起重排，较远的后续动作保留原分手和时刻。
            GameplayDemand[] returns = [];
            if (i + 1 < patterns.Count && patterns[i + 1] is { Kind: PatternKind.Chord, Demands.Count: 2 } next &&
                next.Start - sweep.End >= 2 * PlaybackSession.LogicStep &&
                next.Start - sweep.End <= HumanMotionModel.FastSweepIntervalSeconds + Epsilon &&
                next.Demands.All(c => c.Note is { Kind: NoteKind.Tap, IsStar: false } &&
                    run.Any(d => d.Note.StartPosition == c.Note.StartPosition)))
                returns = next.Demands.OrderBy(d => SlidePath.ButtonPosition(d.Note.StartPosition).X).ToArray();

            var ids = run.Concat(returns).Select(d => d.Id).ToHashSet();
            // 两列汇到同一颗 EX 时，让靠近尾键的一手多扫一格，另一手留在相邻扇区。
            GameplayDemand? shared = null;
            if (recoverShared && i + 1 < patterns.Count && patterns[i + 1].Demands is [{ Note.Kind: NoteKind.Tap, Note.IsEx: true } tip] &&
                (ids.Overlaps(failed) || failed.Contains(tip.Id)) && run.All(d => d.Note.IsEx) &&
                tip.Start - sweep.End <= HumanMotionModel.FastSweepIntervalSeconds &&
                PatternAnalyzer.ButtonStep(run[^2].Note.StartPosition, tip.Note.StartPosition) == sweep.Direction &&
                PatternAnalyzer.ButtonStep(run[^1].Note.StartPosition, tip.Note.StartPosition) == sweep.SecondDirection)
            {
                shared = tip;
                ids.Add(tip.Id);
            }
            if (recoverShared && shared == null) continue;
            var allEx = run.All(d => d.Note.IsEx);
            // 从键心起扫缩短了第一步。其余整键跨度仍超过外键速度上限时，利用 EX 早窗匀速走内屏。
            var fastEx = allEx && (sweep.End - sweep.Start) * model.MaxSpeedMillimetersPerSecond <
                (run.Count / 2 - 1) * Math.PI / 4 * CabinetGeometry.ButtonRadius * model.Geometry.JudgementRadiusMillimeters;
            if (!fastEx && !ids.Overlaps(failed) || !TechniqueVerification.SelfContained(plan, ids)) continue;

            token.ThrowIfCancellationRequested();
            var leftLane = SlidePath.ButtonPosition(run[0].Note.StartPosition).X <
                SlidePath.ButtonPosition(run[1].Note.StartPosition).X ? 0 : 1;
            var strokes = new List<PlannedStroke>();
            HandFrame[] Lane(HandSide hand)
            {
                var side = hand == HandSide.Left ? 0 : 1;
                var lane = side == 0 ? leftLane : 1 - leftLane;
                var direction = lane == 0 ? sweep.Direction : sweep.SecondDirection;
                var line = run.Where((_, index) => index % 2 == lane).ToList();
                if (shared != null && (SlidePath.ButtonPosition(shared.Note.StartPosition).X < 0) == (hand == HandSide.Left))
                    line.Add(shared);
                var finish = line[^1].End;
                var first = SlidePath.ButtonPosition(line[0].Note.StartPosition, ScreenRadius);
                ChartPoint Target(int j) => ScreenEntry(line[j].Note.StartPosition, direction, ScreenRadius);
                var last = Target(line.Count - 1);
                var angle = RotationAngle(first, last, direction);
                var start = sweep.Start;
                // 纯 EX 允许提早入场。按弧长预留舒适移动时间，给早窗边界留一个输入采样。
                if (allEx)
                {
                    var duration = angle * ScreenRadius * model.Geometry.JudgementRadiusMillimeters /
                        model.PreferredSpeedMillimetersPerSecond;
                    start = Math.Clamp(finish - duration, sweep.Start - HeadJudgements.EarlyInputWindow +
                        PlaybackSession.LogicStep, sweep.Start);
                }
                // 第一键从扇区中线起步，后续各键过线即触发。匀速走完整段弧，避免逐键急加速。
                var count = Math.Max(2, (int)Math.Ceiling((finish - start) * PlaybackSession.LogicHz));
                var frames = new HandFrame[count + (returns.Length == 0 ? 2 : 4)];
                SweepArc(frames.AsSpan(0, count), first, start, new(finish, last, []), direction, InputChannel.Touch);
                frames[count] = new(finish, last, Fingers(last, InputChannel.Touch));
                frames[count + 1] = new(finish + PlaybackSession.LogicStep, last, []);
                var time = start;
                for (var j = 0; j < line.Count; j++)
                {
                    var end = j + 1 < line.Count
                        ? start + (finish - start) * RotationAngle(first, Target(j + 1), direction) / angle
                        : frames[count + 1].Time;
                    strokes.Add(new(line[j].Id, hand, time, end, InputChannel.Touch, HandTechnique.Rotation)
                    {
                        Method = "converging-sweep", SweepFromNoteId = j == 0 ? null : line[j - 1].Id
                    });
                    time = end;
                }
                if (returns.Length > 0)
                {
                    var tail = returns[side];
                    var targetKey = SlidePath.ButtonPosition(tail.Note.StartPosition, ScreenRadius);
                    frames[^2] = new(tail.Start, targetKey, Fingers(targetKey, InputChannel.Touch));
                    frames[^1] = new(tail.Start + Pulse, targetKey, []);
                    strokes.Add(new(tail.Id, hand, tail.Start, tail.Start + Pulse, InputChannel.Touch)
                        { Method = "sweep-return" });
                }
                return frames;
            }
            var left = Lane(HandSide.Left);
            var right = Lane(HandSide.Right);
            var joined = TechniqueVerification.Join(plan, ids, hand => hand == HandSide.Left ? left : right, model);
            if (joined != null)
                plan = TechniqueVerification.Replace(plan, joined, strokes, model, token) ?? plan;
        }
        return plan;
    }
}
