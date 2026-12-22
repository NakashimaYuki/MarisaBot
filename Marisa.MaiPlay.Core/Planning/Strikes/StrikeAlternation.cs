namespace MaiPlay.Core;

/// <summary>慢星和补尾排定后，密集折返可交给另一手接拍，同键交互则分开两手的落点。</summary>
internal static class StrikeAlternation
{
    internal static HandPlan Improve(HandPlan plan, HumanMotionModel model, CancellationToken token)
    {
        plan = StrikeRhythm.Improve(plan, model, token);
        if (plan.Tracks.Count != 2) return plan;
        var notes = plan.Chart.Notes;
        var strokes = plan.Strokes;
        var paired = notes.Where(n => n.Kind != NoteKind.Slide).GroupBy(n => n.Time)
            .Where(g => g.Count() > 1).Select(g => g.Key).ToHashSet();
        var linked = plan.Diagnostics!.CoveredDemands.SelectMany(c => c.ActionDemandIds).ToHashSet();
        bool Single(PlannedStroke s) => s is { Technique: HandTechnique.Strike, Channel: InputChannel.Button } &&
            notes[s.NoteId] is { Kind: NoteKind.Tap, IsStar: false } n && !paired.Contains(n.Time) && !linked.Contains(s.NoteId);

        bool Follows(PlannedStroke a, PlannedStroke b) =>
            a.Hand == b.Hand && Single(b) && notes[b.NoteId].Time > notes[a.NoteId].Time &&
            notes[b.NoteId].Time - notes[a.NoteId].Time < model.PreferredStrikeIntervalSeconds;
        for (var i = 0; i + 2 < strokes.Count; i++)
        {
            var first = strokes[i];
            if (!Single(first) || !Follows(first, strokes[i + 1]) || !Follows(strokes[i + 1], strokes[i + 2]) ||
                notes[first.NoteId].StartPosition != notes[strokes[i + 2].NoteId].StartPosition ||
                notes[first.NoteId].StartPosition == notes[strokes[i + 1].NoteId].StartPosition) continue;
            token.ThrowIfCancellationRequested();
            // 两端保留原手，不拆相邻动作的衔接。同一手的折返段只试排一次。
            var end = i + 2;
            while (end + 2 < strokes.Count && Follows(strokes[end], strokes[end + 1]) &&
                   Follows(strokes[end + 1], strokes[end + 2])) end += 2;
            var run = strokes.Skip(i).Take(end - i + 1).ToArray();
            plan = Share(plan, run, model, token) ?? plan;
            i = end;
        }
        // 双手各自在同一键上重复起落才分区。三连换键时，过路的一只手按原手序直达下一键。
        strokes = plan.Strokes;
        var limit = model.PreferredStrikeIntervalSeconds;
        for (var i = 0; i + 3 < strokes.Count; i++)
        {
            if (!Single(strokes[i])) continue;
            var key = notes[strokes[i].NoteId].StartPosition;
            var end = i + 1;
            while (end < strokes.Count && Single(strokes[end]) && notes[strokes[end].NoteId].StartPosition == key &&
                   strokes[end].Hand != strokes[end - 1].Hand && strokes[end].Start >= strokes[end - 1].End &&
                   strokes[end].Start - strokes[end - 1].Start <= limit + 1e-8)
                end++;
            if (end - i < 4) continue;
            token.ThrowIfCancellationRequested();
            plan = SplitKey(plan, strokes.Skip(i).Take(end - i).ToArray(), key, model) ?? plan;
            i = end - 1;
        }
        return plan;
    }

    private static HandPlan? SplitKey(HandPlan plan, PlannedStroke[] run, int key, HumanMotionModel model)
    {
        var ids = run.Select(s => s.NoteId).ToHashSet();
        var tracks = TechniqueVerification.Join(plan, ids, Place, model);
        if (tracks == null) return null;
        var movement = model.Analyze(tracks, plan.Strokes);
        if (!movement.SatisfiesMotionConstraints || movement.PeakSpeedMillimetersPerSecond >
            plan.Diagnostics!.Movement.PeakSpeedMillimetersPerSecond + 1e-8) return null;
        // 只换落点。每根手指触发的按下和松开都须与原解逐条相同。
        var replay = new HandReplay(tracks, plan.Replay);
        if (!plan.Replay.Events.SequenceEqual(replay.Events)) return null;
        if (Interferes(plan.Replay, replay, run[0].Start, run[^1].End)) return null;
        return plan with { Tracks = tracks, Replay = replay, Diagnostics = plan.Diagnostics with { Movement = movement } };

        HandFrame[] Place(HandSide hand)
        {
            var (position, fingers) = SplitLanding(key, hand);
            var frames = new List<HandFrame>();
            foreach (var s in run.Where(s => s.Hand == hand))
            {
                frames.Add(new(s.Start, position, fingers));
                frames.Add(new(s.End, position, []));
            }
            return frames.ToArray();
        }
    }

    internal static (ChartPoint Position, HandContact[] Fingers) SplitLanding(int key, HandSide hand)
    {
        var radial = SlidePath.ButtonPosition(key);
        var side = hand == HandSide.Left ? -1 : 1;
        var sign = Math.Sign(radial.Y) * side;
        var tangent = new ChartPoint(sign * radial.Y, -sign * radial.X);
        var fingers = ContactTrajectoryCompiler.Fingers(radial, InputChannel.Button, tangent);
        // 侧键的切线近乎竖直。近手走外沿、远手走内沿，各向键中留半个指距。
        var inset = fingers[0].Offset.DistanceTo(fingers[1].Offset) / 2;
        var shift = CabinetGeometry.ButtonOuterRadius - CabinetGeometry.ButtonRadius - inset;
        var radius = CabinetGeometry.ButtonRadius + side * Math.Sign(radial.X) * shift;
        // 靠本手的一指定位，其余三指沿切线向键中展开。
        var edge = fingers[^1].Offset;
        var position = new ChartPoint(radius * radial.X + 2 * edge.X, radius * radial.Y + 2 * edge.Y);
        for (var i = 0; i < fingers.Length; i++)
        {
            var c = fingers[i];
            fingers[i] = c with { Offset = new(c.Offset.X - edge.X, c.Offset.Y - edge.Y) };
        }
        return (position, fingers);
    }

    private static HandPlan? Share(HandPlan plan, PlannedStroke[] run, HumanMotionModel model, CancellationToken token)
    {
        var hand = run[0].Hand;
        var other = hand == HandSide.Left ? HandSide.Right : HandSide.Left;
        var start = run[0].Start;
        var end = run[^1].End;
        if (plan.Strokes.Any(s => s.Hand == other && s.Start < end && s.End > start)) return null;

        // 只搬移完整的独立按下和松开，不改变时机、手型，也不从连扫里截帧。
        var frames = plan.Replay.TrackFor(hand)!.Frames;
        var index = 0;
        var stay = new List<HandFrame>();
        var move = new List<HandFrame>();
        var added = new PlannedStroke[run.Length];
        for (var i = 0; i < run.Length; i++)
        {
            var s = run[i];
            while (index < frames.Count && frames[index].Time < s.Start) index++;
            if (index + 1 >= frames.Count || frames[index].Time != s.Start || frames[index].Contacts.Count == 0 ||
                frames[index + 1].Time != s.End || frames[index + 1].Contacts.Count != 0) return null;
            var target = i % 2 == 0 ? stay : move;
            target.Add(frames[index]);
            target.Add(frames[index + 1]);
            added[i] = s with { Hand = i % 2 == 0 ? hand : other, Method = "alternate-return" };
        }

        var ids = run.Select(s => s.NoteId).ToHashSet();
        var tracks = TechniqueVerification.Join(plan, ids, h => h == hand ? stay : move, model);
        if (tracks == null || Peak(tracks) >= Peak(plan.Tracks)) return null;
        var candidate = TechniqueVerification.Replace(plan, tracks, added, model, token);
        if (candidate == null || candidate.Diagnostics!.Movement.TotalDistanceMillimeters >
            plan.Diagnostics!.Movement.TotalDistanceMillimeters) return null;
        return Interferes(plan.Replay, candidate.Replay, start, end) ? null : candidate;

        double Peak(IReadOnlyList<HandTrack> pair)
        {
            var peak = 0d;
            foreach (var track in pair)
            for (var i = 1; i < track.Frames.Count; i++)
            {
                var a = track.Frames[i - 1];
                var b = track.Frames[i];
                if (a.Time > end) break;
                if (b.Time < start) continue;
                peak = Math.Max(peak, a.Position.DistanceTo(b.Position) / (b.Time - a.Time));
            }
            return peak;
        }
    }

    private static bool Interferes(HandReplay original, HandReplay candidate, double start, double end)
    {
        var before = PlayerMotion.ForReplay(original);
        var after = PlayerMotion.ForReplay(candidate);
        for (var i = (long)Math.Floor(start * PlaybackSession.LogicHz); i <= end * PlaybackSession.LogicHz; i++)
        {
            var t = i / (double)PlaybackSession.LogicHz;
            if (PlayerMotion.Overlap(after.At(t)) && !PlayerMotion.Overlap(before.At(t))) return true;
        }
        return false;
    }
}
