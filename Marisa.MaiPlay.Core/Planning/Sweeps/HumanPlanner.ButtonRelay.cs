using static MaiPlay.Core.ContactTrajectoryCompiler;

namespace MaiPlay.Core;

public static partial class HumanPlanner
{
    // 相向三扫在中线附近会连成一条更长的楼梯。按两侧对称的节拍恢复分组。
    private static HandPlan RelayButtonSweeps(HandPlan plan, HumanMotionModel model, CancellationToken token)
    {
        var notes = plan.Chart.Notes;
        var taps = notes.Where(n => n.Kind != NoteKind.Slide).OrderBy(n => n.Time).ToArray();
        var fast = HumanMotionModel.FastSweepIntervalSeconds;
        int Step(ChartNote a, ChartNote b) => PatternAnalyzer.ButtonStep(a.StartPosition, b.StartPosition);
        HandSide Side(ChartNote n) => n.StartPosition <= 4 ? HandSide.Right : HandSide.Left;
        for (var i = 0; i + 5 < taps.Length; i++)
        {
            var step = taps[i + 1].Time - taps[i].Time;
            if (step <= 0 || step > fast || i > 0 && taps[i - 1].Time == taps[i].Time ||
                i + 6 < taps.Length && taps[i + 6].Time == taps[i + 5].Time) continue;
            var direction = Step(taps[i], taps[i + 1]);
            if (Math.Abs(direction) != 1 || Step(taps[i + 1], taps[i + 2]) != direction) continue;
            var pair = taps[i..(i + 6)];
            if (pair.Any(n => n is not { Kind: NoteKind.Tap, IsStar: false }) ||
                pair.Zip(pair.Skip(1)).Any(p => Math.Abs(p.Second.Time - p.First.Time - step) > PlaybackSession.LogicStep) ||
                pair.Take(3).Zip(pair.Skip(3)).Any(p => p.First.StartPosition + p.Second.StartPosition != 9)) continue;
            // 一串中至少有两键在负责手一侧。已有两条完整扫线时不重排时机。
            var hand = Side(pair[1]);
            var ids = pair.Select(n => n.Id).ToHashSet();
            var old = plan.Strokes.Where(s => ids.Contains(s.NoteId)).ToArray();
            if (old.Length == pair.Length && old.All(s => s.Channel == InputChannel.Button) &&
                old.Count(s => s.SweepFromNoteId != null) < 4)
                plan = TryButtonRelay(plan, [pair[..3], pair[3..]], hand, model, token) ?? plan;
            i += 5;
        }

        // 跨侧长扫接双押时，若一只手包办了两侧，另一只手可以先扫本侧，再回接双押。
        var beats = plan.Strokes.Where(s => notes[s.NoteId].Kind != NoteKind.Slide).ToLookup(s => notes[s.NoteId].Time);
        foreach (var lane in plan.Strokes.GroupBy(s => s.Hand))
        {
            var strokes = lane.ToArray();
            for (var i = 0; i < strokes.Length; i++)
            {
                var first = i;
                while (i + 1 < strokes.Length && strokes[i + 1].SweepFromNoteId == strokes[i].NoteId) i++;
                if (i - first < 5 || strokes[first].SweepFromNoteId != null) continue;
                var line = strokes[first..(i + 1)].Select(s => notes[s.NoteId]).ToArray();
                var split = Array.FindIndex(line, n => Side(n) == lane.Key);
                if (split < 3 || line.Length - split < 3 || line.Skip(split).Any(n => Side(n) != lane.Key) ||
                    line.Any(n => n.Kind != NoteKind.Tap) || line.SkipLast(1).Any(n => beats[n.Time].Count() != 1) ||
                    beats[line[^1].Time].Where(s => s.Hand != lane.Key).ToArray() is not [var partner] ||
                    Side(notes[partner.NoteId]) == lane.Key || partner.Channel != InputChannel.Button ||
                    strokes[first..(i + 1)].Any(s => s.Channel != InputChannel.Button)) continue;
                var direction = Step(line[0], line[1]);
                if (Math.Abs(direction) != 1 || line.Zip(line.Skip(1)).Any(p =>
                        Step(p.First, p.Second) != direction || p.Second.Time - p.First.Time > fast)) continue;
                plan = TryButtonRelay(plan, [line[..split], line[split..]], Other(lane.Key), model, token) ?? plan;
            }
        }
        return RelayFromChords(plan, model, token);
    }

    // 一手扫到双押，另一手已在下一串的起键。按拍追到下一个双押，连同后续接力一起换手。
    private static HandPlan RelayFromChords(HandPlan plan, HumanMotionModel model, CancellationToken token)
    {
        var rows = plan.Chart.Notes.Where(n => n.Kind != NoteKind.Slide).GroupBy(n => n.Time)
            .OrderBy(g => g.Key).Select(g => g.ToArray()).ToArray();
        bool Buttons(int i) => i < rows.Length && rows[i].Length <= 2 &&
            rows[i].All(n => n is { Kind: NoteKind.Tap, IsStar: false });
        int Step(ChartNote a, ChartNote b) => PatternAnalyzer.ButtonStep(a.StartPosition, b.StartPosition);
        for (var i = 0; i + 2 < rows.Length; i++)
        {
            if (!Buttons(i) || rows[i].Length != 2 || rows[i + 1].Length != 1 || !Buttons(i + 1)) continue;
            var beat = rows[i + 1][0].Time - rows[i][0].Time;
            if (beat > HumanMotionModel.FastSweepIntervalSeconds + Epsilon) continue;
            var chord = plan.Strokes.Where(s => s.NoteId == rows[i][0].Id || s.NoteId == rows[i][1].Id).ToArray();
            if (chord.Length != 2 || chord.Any(s => s.Channel != InputChannel.Button) ||
                chord.Where(s => s.SweepFromNoteId != null).ToArray() is not [var tail]) continue;
            var head = chord.First(s => s != tail);
            if (head.Hand == tail.Hand || !plan.Strokes.Any(s => s.NoteId == rows[i + 1][0].Id &&
                s.Hand == tail.Hand && s.SweepFromNoteId == null)) continue;
            token.ThrowIfCancellationRequested();
            var lines = new List<ChartNote[]>();
            var next = plan.Chart.Notes[head.NoteId];
            var row = i;
            while (Buttons(row + 1) && rows[row + 1].Length == 1)
            {
                var direction = Step(next, rows[row + 1][0]);
                if (Math.Abs(direction) != 1) break;
                var line = new List<ChartNote> { next };
                while (Buttons(row + line.Count) && Math.Abs(rows[row + line.Count][0].Time - line[^1].Time - beat) <= PlaybackSession.LogicStep &&
                       rows[row + line.Count].FirstOrDefault(n => Step(line[^1], n) == direction) is { } key)
                {
                    line.Add(key);
                    if (rows[row + line.Count - 1].Length == 2) break;
                }
                if (line.Count < 3) break;
                lines.Add(line.ToArray());
                row += line.Count - 1;
                if (rows[row].Length != 2) break;
                next = rows[row].First(n => n != line[^1]);
            }
            if (lines.Count == 0) continue;
            // 末扫后紧接交互，空手先落在交互的起键，避免扫尾的手急停折返。
            bool Single(int j) => Buttons(j) && rows[j].Length == 1 &&
                Math.Abs(rows[j][0].Time - rows[j - 1][0].Time - beat) <= PlaybackSession.LogicStep;
            ChartNote? exit = null;
            if (rows[row].Length == 1 && Single(row + 1) && Single(row + 2) && Single(row + 3) &&
                rows[row + 1][0].StartPosition == rows[row + 3][0].StartPosition &&
                Math.Abs(Step(rows[row + 1][0], rows[row + 2][0])) == 1)
                exit = rows[row + 1][0];
            var trial = TryButtonRelay(plan, lines, head.Hand, model, token, exit);
            if (trial == null && exit != null) trial = TryButtonRelay(plan, lines, head.Hand, model, token);
            if (trial == null) continue;
            plan = trial;
            i = row - 1;
        }
        return plan;
    }

    private static HandPlan? TryButtonRelay(HandPlan plan, IReadOnlyList<ChartNote[]> lines, HandSide hand,
        HumanMotionModel model, CancellationToken token, ChartNote? exit = null)
    {
        token.ThrowIfCancellationRequested();
        var ids = lines.SelectMany(l => l).Select(n => n.Id).ToHashSet();
        if (exit != null) ids.Add(exit.Id);
        if (!TechniqueVerification.SelfContained(plan, ids) ||
            plan.Strokes.Count(s => ids.Contains(s.NoteId) && s.Channel == InputChannel.Button) != ids.Count) return null;
        var added = new List<PlannedStroke>();
        var left = new List<HandFrame>();
        var right = new List<HandFrame>();
        foreach (var line in lines)
        {
            (hand == HandSide.Left ? left : right).AddRange(ShortSweep(line));
            for (var j = 0; j < line.Length; j++)
                added.Add(new(line[j].Id, hand, line[j].Time, line[j].Time + Pulse, InputChannel.Button,
                    HandTechnique.Rotation) { Method = "sweep-relay", SweepFromNoteId = j == 0 ? null : line[j - 1].Id });
            hand = Other(hand);
        }
        if (exit != null)
        {
            var point = SlidePath.ButtonPosition(exit.StartPosition, CabinetGeometry.ButtonRadius);
            var frames = hand == HandSide.Left ? left : right;
            frames.Add(new(exit.Time, point, Fingers(point, InputChannel.Button)));
            frames.Add(new(exit.Time + Pulse, point, []));
            added.Add(new(exit.Id, hand, exit.Time, exit.Time + Pulse, InputChannel.Button));
        }
        var tracks = TechniqueVerification.Join(plan, ids, h => h == HandSide.Left ? left : right, model);
        if (tracks == null || TechniqueVerification.Replace(plan, tracks, added, model, token) is not { } trial ||
            TechniqueVerification.LessOverlap(trial, plan, added[0].Start - model.PreferredStrikeIntervalSeconds,
                added[^1].End + model.PreferredStrikeIntervalSeconds)) return null;
        return trial;
    }
}
