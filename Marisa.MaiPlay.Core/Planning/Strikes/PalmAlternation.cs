using static MaiPlay.Core.ContactTrajectoryCompiler;

namespace MaiPlay.Core;

/// <summary>反向排列的相邻键对，双手交替用内屏大手对拍或外键短扫。</summary>
internal static class PalmAlternation
{
    public static HandPlan Improve(HandPlan plan, HumanMotionModel model, CancellationToken token)
    {
        var notes = plan.Chart.Notes.Where(n => n.Kind != NoteKind.Slide).OrderBy(n => n.Time).ToArray();
        var limit = Math.Min(model.PreferredStrikeIntervalSeconds, HumanMotionModel.FastSweepIntervalSeconds);
        bool Single(int i) => notes[i] is { Kind: NoteKind.Tap, IsStar: false } n &&
            (i == 0 || notes[i - 1].Time < n.Time) && (i + 1 == notes.Length || notes[i + 1].Time > n.Time);
        bool Fast(int i) => notes[i + 1].Time - notes[i].Time <= limit + 1e-8;
        int Step(int i, int j) => PatternAnalyzer.ButtonStep(notes[i].StartPosition, notes[j].StartPosition);
        bool Pair(int i) => i + 1 < notes.Length && Single(i) && Single(i + 1) && Fast(i) && Math.Abs(Step(i, i + 1)) == 1;

        for (var i = 0; i + 7 < notes.Length; i++)
        {
            if (!Pair(i)) continue;
            var end = i + 2;
            // 两掌不能抢同一个区。每只手至少落两次，排除普通的四键楼梯、交互和整圈。
            while (Pair(end) && Fast(end - 1) && Step(end - 2, end - 1) == -Step(end, end + 1) &&
                   Step(end - 1, end) != 0 && Step(end - 2, end) != 0 && Step(end - 1, end + 1) != 0 &&
                   (end == i + 2 || Math.Abs(Step(end - 4, end)) <= 2))
                end += 2;
            if (end - i < 8) continue;
            token.ThrowIfCancellationRequested();
            // 两键间隔足以沿外键短扫时，保留逐键节奏。接上长扫的最后一组不拆。
            var palms = true;
            for (var j = i + 1; j < end && palms; j++)
                palms = 2 * (notes[j].Time - notes[j - 1].Time) < model.PreferredStrikeIntervalSeconds - 1e-8;
            // 即使逐音交替也要积累到双手各少一次完整回弹，才有必要放弃正常的两键短扫。
            var cadenceDeficit = 0d;
            for (var j = i + 2; j < end && palms; j++)
                cadenceDeficit += model.PreferredStrikeIntervalSeconds - (notes[j].Time - notes[j - 2].Time);
            palms &= cadenceDeficit >= 2 * model.PreferredStrikeIntervalSeconds;
            if (palms && !SustainedLoad(plan, notes.AsSpan(i, end - i), model))
            {
                i = end - 1;
                continue;
            }
            if (!palms && plan.Strokes.Any(s => s.SweepFromNoteId == notes[end - 1].Id)) end -= 2;
            if (end - i < 8) continue;
            // 最后一掌后常有一颗收尾键。旧手顺可能从末键连扫过去，须一起重接。
            if (palms && end < notes.Length && Single(end) && Fast(end - 1) && (end + 1 == notes.Length || !Fast(end))) end++;
            var run = notes[i..end];
            plan = (palms ? Play(plan, run, true, model, token, PalmRadius / 2) : null)
                ?? Play(plan, run, palms, model, token) ?? plan;
            i = end - 1;
        }
        return plan;
    }

    // 普通手顺能满分也可能难以持续。按每只手的实际间隔累积复击和移位所差的时间，
    // 扫动中的续键不算再次落手，宽松间隔可以抵消之前的负担。短爆发保留原解。
    private static bool SustainedLoad(HandPlan plan, ReadOnlySpan<ChartNote> run, HumanMotionModel model)
    {
        var interval = model.PreferredStrikeIntervalSeconds;
        var cycle = 4 * interval; // 双手各击两次的恢复余量
        if (run[^1].Time - run[0].Time < cycle) return false;
        var ids = new HashSet<int>();
        foreach (var note in run) ids.Add(note.Id);
        var deficit = 0d;
        foreach (var lane in plan.Strokes.Where(s => ids.Contains(s.NoteId)).GroupBy(s => s.Hand))
        {
            PlannedStroke? previous = null;
            ChartPoint last = default;
            foreach (var stroke in lane.OrderBy(s => s.Start))
            {
                if (plan.Replay.PoseAt(stroke.Hand, stroke.Start) is not { } pose) return false;
                var position = pose.Position;
                if (previous != null)
                {
                    var travel = model.Geometry.DistanceMillimeters(last, position) / model.PreferredSpeedMillimetersPerSecond;
                    var required = Math.Max(stroke.SweepFromNoteId == previous.NoteId ? 0 : interval, travel);
                    deficit += required - (stroke.Start - previous.Start);
                }
                previous = stroke;
                last = position;
            }
        }
        return deficit >= cycle;
    }

    private static HandPlan? Play(HandPlan plan, ChartNote[] run, bool palms, HumanMotionModel model, CancellationToken token,
        double inset = 0)
    {
        var ids = run.Select(n => n.Id).ToHashSet();
        if (plan.Diagnostics!.CoveredDemands.Any(c => !ids.Contains(c.DemandId) && c.ActionDemandIds.Any(ids.Contains)) ||
            plan.Strokes.Any(s => ids.Contains(s.NoteId) && s.SweepFromNoteId is { } prev && !ids.Contains(prev)))
            return null;

        var lanes = new[] { new List<HandFrame>(), new List<HandFrame>() };
        var actions = new List<PlannedStroke>();
        var covered = new List<CoveredDemand>();
        // 先按两列掌心的左右位置分手，保留整串起手顺序。
        var side = run.Take(run.Length / 2 * 2).Select((n, i) =>
            SlidePath.ButtonPosition(n.StartPosition).X * (i % 4 < 2 ? 1 : -1)).Sum();
        var first = side > 0 ? HandSide.Right : HandSide.Left;
        var second = first == HandSide.Left ? HandSide.Right : HandSide.Left;
        for (var i = 0; i + 1 < run.Length; i += 2)
        {
            var lane = i / 2 % 2;
            var frames = lanes[lane];
            var hand = lane == 0 ? first : second;
            if (!AddPair(run, i, hand, frames, actions, covered, palms, inset)) return null;
        }

        if (run.Length % 2 == 1)
        {
            var tail = run[^1];
            var key = SlidePath.ButtonPosition(tail.StartPosition, CabinetGeometry.ButtonRadius);
            var frames = lanes[actions.Count % 2];
            if (frames[^1].Time + PlaybackSession.LogicStep > tail.Time) return null;
            frames.Add(new(tail.Time, key, Fingers(key, InputChannel.Button)));
            frames.Add(new(tail.Time + Pulse, key, []));
            actions.Add(new(tail.Id, actions.Count % 2 == 0 ? first : second, tail.Time, tail.Time + Pulse, InputChannel.Button));
        }
        var tracks = TechniqueVerification.Join(plan, ids, h => lanes[h == first ? 0 : 1], model);
        if (tracks == null) return null;
        return TechniqueVerification.Replace(plan, tracks, actions, model, token, replaced: ids, covered: covered);
    }

    internal static bool AddPair(ChartNote[] run, int i, HandSide hand, List<HandFrame> frames,
        List<PlannedStroke> actions, List<CoveredDemand> covered, bool palms, double inset)
    {
        var a = run[i];
        var b = run[i + 1];
        if (!palms)
        {
            if (b.Time - a.Time < PlaybackSession.LogicStep) return false;
            if (frames.Count > 0 && frames[^1].Time + PlaybackSession.LogicStep > a.Time) return false;
            frames.AddRange(HumanPlanner.ShortSweep(a, b));
            actions.Add(new(a.Id, hand, a.Time, a.Time + Pulse, InputChannel.Button, HandTechnique.Rotation)
                { Method = "paired-short-sweep" });
            actions.Add(new(b.Id, hand, b.Time, b.Time + Pulse, InputChannel.Button, HandTechnique.Rotation)
                { Method = "paired-short-sweep", SweepFromNoteId = a.Id });
            return true;
        }
        var from = SlidePath.ButtonPosition(a.StartPosition);
        var to = SlidePath.ButtonPosition(b.StartPosition);
        // 掌面向内收半个接触半径，给指尖留出离框余量。入掌和压实仍须分别通过整谱判定。
        var centre = ChartPoint.Lerp(ChartPoint.Lerp(from, to, .5), default, inset);
        var distance = from.DistanceTo(to);
        var axis = new ChartPoint((to.X - from.X) / distance, (to.Y - from.Y) / distance);
        // 从下沿向本侧爬升时提前转腕，掌根和指腹仍须同时够到两个 A 区。
        if (Math.Abs(axis.Y) < 1e-8 && centre.Y > 0 && (hand == HandSide.Left ? axis.X < 0 : axis.X > 0))
        {
            for (var j = i + 4; j + 1 < run.Length; j += 4)
            {
                if (run[j].StartPosition == a.StartPosition) continue;
                var next = ChartPoint.Lerp(SlidePath.ButtonPosition(run[j].StartPosition),
                    SlidePath.ButtonPosition(run[j + 1].StartPosition), .5);
                if ((next.X - centre.X) * axis.X > 0 && next.Y < centre.Y)
                    axis = new(axis.X * Math.Cos(Math.PI / 6), -.5);
                break;
            }
        }
        var palm = Contacts(centre, InputChannel.Touch, ContactProfile.Palm, axis);
        for (var j = 0; j < palm.Length; j++) palm[j] = palm[j] with { RigidGroup = "palm-pair" };
        // EX 跟随前键同压。普通二音用掌缘起拍，再在一次点按时长内压实整掌。
        var roll = b.IsEx ? 0 : Math.Min(Pulse, b.Time - a.Time);
        var start = b.IsEx ? a.Time : (a.Time + b.Time - roll) / 2;
        var end = start + roll + Pulse;
        if (frames.Count > 0 && frames[^1].Time + PlaybackSession.LogicStep > start) return false;
        if (roll > 0) frames.Add(new(start, centre, [palm.MinBy(c => c.Offset.X * axis.X + c.Offset.Y * axis.Y)!]));
        frames.Add(new(start + roll, centre, palm));
        frames.Add(new(end, centre, []));
        actions.Add(new(a.Id, hand, start, end, InputChannel.Touch) { Method = "palm-pair" });
        covered.Add(new(b.Id, [a.Id]));
        return true;
    }
}
