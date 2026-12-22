using static MaiPlay.Core.ContactTrajectoryCompiler;

namespace MaiPlay.Core;

/// <summary>按原谱的节拍分配固定轴和游走手。轴上穿过的同键也保留拍序。</summary>
internal static class StrikeRhythm
{
    internal static HandPlan Improve(HandPlan plan, HumanMotionModel model, CancellationToken token)
    {
        var interval = model.PreferredStrikeIntervalSeconds;
        var strikes = plan.Strokes.Where(s => s is { Technique: HandTechnique.Strike, Channel: InputChannel.Button } &&
                plan.Chart.Notes[s.NoteId] is { Kind: NoteKind.Tap, IsStar: false })
            .ToDictionary(s => s.NoteId);
        var rows = plan.Chart.Notes.Where(n => n.Kind != NoteKind.Slide).GroupBy(n => n.Time)
            .OrderBy(g => g.Key).Select(g => g.ToArray()).ToArray();
        bool Plain(int i) => i < rows.Length && rows[i].Length <= 2 && rows[i].All(n => strikes.ContainsKey(n.Id));
        bool Single(int i) => Plain(i) && rows[i].Length == 1;
        double Gap(int i) => rows[i][0].Time - rows[i - 1][0].Time;
        int Key(int i) => rows[i][0].StartPosition;
        bool OnBeat(int i, double step) => Math.Abs(Gap(i) - step) <= PlaybackSession.LogicStep;
        bool Triangle(int i, double step) => Single(i) && Single(i + 1) && Single(i + 2) &&
            OnBeat(i + 1, step) && OnBeat(i + 2, step) && Key(i) == Key(i + 2) &&
            Math.Abs(PatternAnalyzer.ButtonStep(Key(i), Key(i + 1))) == 1;
        bool NearbyChord(int i, int key) => Plain(i) && rows[i].Length == 2 &&
            rows[i].All(n => Math.Abs(PatternAnalyzer.ButtonStep(key, n.StartPosition)) <= 1);

        for (var i = 0; i + 2 < rows.Length; i++)
        {
            if (!Plain(i) || !Plain(i + 1)) continue;
            var step = Gap(i + 1);
            if (step >= interval)
            {
                // 每拍都有同一个键，另一手只补双押。双列纵连不能据此强行对调左右。
                if (step > 2 * interval || rows[i].Length == 1 && rows[i + 1].Length == 1) continue;
                var anchor = rows[i].FirstOrDefault(a => rows[i + 1].Any(b => a.StartPosition == b.StartPosition));
                if (anchor == null) continue;
                var end = i + 2;
                while (Plain(end) && OnBeat(end, step) && rows[end].Any(n => n.StartPosition == anchor.StartPosition)) end++;
                var section = rows[i..end];
                if (section.Count(r => r.Length == 2) < 2 || !section.Any(r => r.Length == 1)) continue;
                var run = section.SelectMany(r => r).Select(n => strikes[n.Id]).ToArray();
                bool Fixed(PlannedStroke s) => plan.Chart.Notes[s.NoteId].StartPosition == anchor.StartPosition;
                var hand = run.Where(Fixed).GroupBy(s => s.Hand).MaxBy(g => g.Count())!.Key;
                Apply(run, run.Select(s => Fixed(s) ? hand : Other(hand)).ToArray(), "fixed-beat");
                i = end - 1;
                continue;
            }

            if (!Single(i) || !Single(i + 1) || step * 2 < interval) continue;
            var key = Key(i);
            // 等拍三角整组交互。换边时上一组打间拍的手接下一组首拍，给两手各留两拍移位。
            if ((i == 0 || Gap(i) >= interval) && Triangle(i, step))
            {
                var end = i + 3;
                while (Triangle(end, step) && OnBeat(end, step)) end += 3;
                if (end == rows.Length || Gap(end) >= interval)
                {
                    var run = rows[i..end].Select(r => strikes[r[0].Id]).ToArray();
                    if (run.Chunk(3).Any(g => g.All(s => s.Hand == g[0].Hand)))
                    {
                        var first = run[0].Hand;
                        var original = plan;
                        Apply(run, run.Select((_, k) => k % 2 == 0 ? first : Other(first)).ToArray(), "alternating-triangle");
                        if (plan != original && TechniqueVerification.LessOverlap(plan, original,
                            run[0].Start - PlayerMotion.FocusWindow, run[^1].End + PlayerMotion.FocusWindow))
                            plan = original;
                        i = end - 1;
                        continue;
                    }
                }
            }
            // 连续换位的二连。每组内同手，组间绕手，让上一手有三拍移到下一个落点。
            if (step <= HumanMotionModel.FastSweepIntervalSeconds && Key(i + 1) == key &&
                (i == 0 || !Single(i - 1) || Key(i - 1) != key || !OnBeat(i, step)))
            {
                var end = i + 2;
                while (Single(end) && Single(end + 1) && OnBeat(end, step) && OnBeat(end + 1, step) &&
                    Key(end) != Key(end - 1) && Key(end) == Key(end + 1) &&
                    !(Single(end + 2) && OnBeat(end + 2, step) && Key(end + 2) == Key(end))) end += 2;
                if (end - i >= 6)
                {
                    var pairs = rows[i..end].Select(r => strikes[r[0].Id]).ToArray();
                    var first = pairs[0].Hand;
                    Apply(pairs, pairs.Select((_, k) => k % 4 < 2 ? first : Other(first)).ToArray(), "alternating-pairs");
                    i = end - 1;
                    continue;
                }
            }
            var last = i;
            while (Single(last + 1) && Single(last + 2) && OnBeat(last + 1, step) && OnBeat(last + 2, step)
                && Key(last + 2) == key) last += 2;
            // 至少三次回到同一轴，且游走列有换键。纯纵连和普通两键交互另算。
            if (last - i >= 6 && Enumerable.Range(0, (last - i) / 2).Select(k => Key(i + 1 + k * 2)).Distinct().Count() > 1)
            {
                var axis = rows[i..(last + 1)].Select(r => strikes[r[0].Id]).ToArray();
                var moving = axis.Where((_, k) => k % 2 == 1).First(s => plan.Chart.Notes[s.NoteId].StartPosition != key);
                var x = SlidePath.ButtonPosition(plan.Chart.Notes[moving.NoteId].StartPosition).X;
                var dx = x - SlidePath.ButtonPosition(key).X;
                var fixedHand = Math.Abs(dx) < 1e-8 ? axis[0].Hand : dx > 0 ? HandSide.Left : HandSide.Right;
                // 同键过轴时保留起手。慢星中间可以借手，起划和收尾仍属于原手。
                if (axis[0].Hand != moving.Hand) fixedHand = axis[0].Hand;
                // 同侧上下相邻两键横坐标相同。上手守轴，下手沿下半圈游走，避免远侧手臂横挡屏幕。
                var anchorPoint = SlidePath.ButtonPosition(key);
                if (Math.Abs(dx) < 1e-8 && anchorPoint.Y < 0)
                    fixedHand = anchorPoint.X < 0 ? HandSide.Left : HandSide.Right;
                var free = Other(fixedHand);
                // 逐个间拍避开预划和补尾，允许在一次占手结束后重新加入，保持原来的奇偶相位。
                var busy = plan.Strokes.Where(s => s.Hand == free && s.Technique == HandTechnique.Slide &&
                    s.End >= axis[0].Start && s.Start <= axis[^1].End).ToArray();
                var start = 0;
                for (var k = 1; k <= axis.Length; k += 2)
                {
                    if (k < axis.Length && !busy.Any(s => s.End + PlaybackSession.LogicStep >= axis[k].Start &&
                        s.Start - PlaybackSession.LogicStep <= axis[k].End)) continue;
                    // 至少连续接两个间拍，避免为了单次补拍在星头附近来回抢手。
                    if (k - start >= 5)
                    {
                        var available = axis[start..k];
                        Apply(available, available.Select((_, j) => j % 2 == 0 ? fixedHand : free).ToArray(), "alternating-axis");
                    }
                    start = k + 1;
                }
                i = last;
                continue;
            }

            // 短促独立纵连，两手至少各打两次。紧接另一列时不借手。
            if (step > HumanMotionModel.FastSweepIntervalSeconds || Key(i + 1) != key ||
                i > 0 && Gap(i) < interval && !NearbyChord(i - 1, key)) continue;
            var stop = i + 2;
            while (Single(stop) && Key(stop) == key && OnBeat(stop, step)) stop++;
            if (stop - i < 4 || stop < rows.Length && Gap(stop) < interval && !NearbyChord(stop, key)) continue;
            var jack = rows[i..stop].Select(r => strikes[r[0].Id]).ToArray();
            Apply(jack, jack.Select((_, k) => k % 2 == 0 ? jack[0].Hand : Other(jack[0].Hand)).ToArray(), "isolated-jack");
            i = stop - 1;
        }
        return plan;

        void Apply(PlannedStroke[] run, HandSide[] hands, string method)
        {
            if (run.Select(s => s.Hand).SequenceEqual(hands)) return;
            token.ThrowIfCancellationRequested();
            var ids = run.Select(s => s.NoteId).ToHashSet();
            if (!TechniqueVerification.SelfContained(plan, ids)) return;
            var shared = run.Select((s, i) => (Key: plan.Chart.Notes[s.NoteId].StartPosition, Hand: hands[i]))
                .GroupBy(x => x.Key).Where(g => g.Any(x => x.Hand != g.First().Hand)).Select(g => g.Key).ToHashSet();
            var left = new List<HandFrame>();
            var right = new List<HandFrame>();
            var actions = new PlannedStroke[run.Length];
            for (var k = 0; k < run.Length; k++)
            {
                var n = plan.Chart.Notes[run[k].NoteId];
                var hand = hands[k];
                var frames = hand == HandSide.Left ? left : right;
                var p = SlidePath.ButtonPosition(n.StartPosition, CabinetGeometry.ButtonRadius);
                var (position, fingers) = shared.Contains(n.StartPosition) ? StrikeAlternation.SplitLanding(n.StartPosition, hand)
                    : (p, Fingers(p, InputChannel.Button));
                frames.Add(new(n.Time, position, fingers));
                frames.Add(new(n.Time + Pulse, position, []));
                actions[k] = new(n.Id, hand, n.Time, n.Time + Pulse, InputChannel.Button) { Method = method };
            }
            var tracks = TechniqueVerification.Join(plan, ids, h => h == HandSide.Left ? left : right, model);
            if (tracks != null) plan = TechniqueVerification.Replace(plan, tracks, actions, model, token) ?? plan;
        }
    }

    private static HandSide Other(HandSide hand) => hand == HandSide.Left ? HandSide.Right : HandSide.Left;
}
