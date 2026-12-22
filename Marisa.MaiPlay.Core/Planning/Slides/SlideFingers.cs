namespace MaiPlay.Core;

// 单点 Touch 用按键指型，普通滑星用两指。保留需要宽覆盖的动作。
internal static class SlideFingers
{
    internal static HandPlan Improve(HandPlan plan, HumanMotionModel model, CancellationToken token)
    {
        var shared = plan.Diagnostics!.CoveredDemands.SelectMany(c => c.ActionDemandIds).ToHashSet();
        // Replace 以音符为单位替换动作，不能只替换交接前的半条轨道。
        shared.UnionWith(plan.Strokes.GroupBy(s => s.NoteId).Where(g => g.Count() > 1).Select(g => g.Key));
        shared.UnionWith(plan.Errors.Select(e => e.Note.Id));
        var candidates = plan.Strokes.Where(s => s.Channel == InputChannel.Touch && !shared.Contains(s.NoteId) &&
            (s.Technique switch
            {
                HandTechnique.Slide => plan.Chart.Notes[s.NoteId].SlidePath is { IsWifi: false } &&
                    plan.Replay.PoseAt(s.Hand, s.Start) is { } pose && CanNarrow(pose.Contacts),
                HandTechnique.Strike => plan.Chart.Notes[s.NoteId].Kind == NoteKind.Touch &&
                    plan.Replay.PoseAt(s.Hand, s.Start)?.Contacts is [{ Id: "palm" }],
                _ => false
            })).OrderBy(s => s.Start).ToList();
        // 整批重放，若收窄后丢掉末区或影响相邻音符，只撤销相关时段。
        while (candidates.Count > 0)
        {
            token.ThrowIfCancellationRequested();
            var tracks = plan.Tracks.Select(Change).ToArray();
            var replay = new HandReplay(tracks, plan.Replay);
            var (results, _, _) = PlanVerification.Replay(plan.Chart, replay, token);
            var failed = results.Where(e => e.Grade != AchievementGrade.Perfect &&
                plan.Results.Any(r => r.Note.Id == e.Note.Id && r.Grade != e.Grade)).ToArray();
            if (failed.Length == 0)
                return TechniqueVerification.Replace(plan, tracks,
                    candidates.Select(s => s.Technique == HandTechnique.Slide && s.Method == "free"
                        ? s with { Method = "two-finger-slide" } : s).ToArray(), model, token) ?? plan;
            // 双星或相邻轨道中某一条丢尾，先只还原该轨，不连带撤回同拍的另一手。
            var missed = failed.Select(e => e.Note.Id).ToHashSet();
            if (candidates.RemoveAll(s => missed.Contains(s.NoteId)) > 0) continue;
            if (candidates.RemoveAll(s => failed.Any(e =>
                s.End >= e.Note.Time - HeadJudgements.EarlyInputWindow && s.Start <= e.Note.EndTime + .3)) == 0) break;
        }
        return plan;

        static bool CanNarrow(IReadOnlyList<HandContact> contacts) =>
            contacts is [{ Id: "palm" }] or [{ Channel: InputChannel.Touch, RigidGroup: "fingers" }, _, _, _];

        HandTrack Change(HandTrack track)
        {
            var frames = track.Frames.ToArray();
            var i = 0;
            foreach (var s in candidates.Where(s => s.Hand == track.Hand))
            {
                while (i < frames.Length && frames[i].Time < s.Start) i++;
                for (; i < frames.Length && frames[i].Time < s.End; i++)
                {
                    if (!CanNarrow(frames[i].Contacts)) continue;
                    var p = frames[i].Position;
                    var contacts = s.Technique == HandTechnique.Strike
                        ? ContactTrajectoryCompiler.Fingers(p, InputChannel.Touch)
                        : Pads(track.Hand, p);
                    frames[i] = frames[i] with { Contacts = contacts };
                }
            }
            return track with { Frames = frames };
        }
    }

    // 食指略短，两指连线与掌宽方向有一个固定夹角。腕向取决于伸手位置，
    // 不随滑轨切线急转。两个触点绕原来的轨道中心一起旋转，仍由整曲回放决定是否采用。
    internal const double PadAngle = .13;
    private static HandContact[] Pads(HandSide hand, ChartPoint position)
    {
        var side = hand == HandSide.Left ? -1 : 1;
        var heading = .8 * Math.Atan2(position.X - side * 1.2, Math.Max(.48, 1 - .6 * position.Y));
        var offset = SlidePath.Polar(heading - side * PadAngle, .035 * side);
        return
        [
            new("index", InputChannel.Touch, new(-offset.X, -offset.Y), .035) { RigidGroup = "slide-tips" },
            new("middle", InputChannel.Touch, offset, .035) { RigidGroup = "slide-tips" }
        ];
    }
}
