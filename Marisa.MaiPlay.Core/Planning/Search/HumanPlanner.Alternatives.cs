using static MaiPlay.Core.ContactTrajectoryCompiler;

namespace MaiPlay.Core;

public static partial class HumanPlanner
{
    // 一次动作能否兼顾多颗音符，取决于实际接触时空和判定队列。保留原手顺作为对照。
    private static HandPlan TrySharedContacts(Chart chart, HumanPlannerOptions options, PreparedSearch prepared,
        HandPlan original, CancellationToken token)
    {
        var failures = original.Errors.Select(e => e.Note.Id).ToHashSet();
        var chords = Enumerable.Range(0, prepared.Patterns.Count).Where(i =>
            prepared.Patterns[i].Kind == PatternKind.Chord &&
            prepared.Patterns[i].Demands.Any(d => failures.Contains(d.Id))).ToHashSet();
        var variants = new Dictionary<int, Motion[]>();
        var probe = new DemandCoverageProbe(chart);
        foreach (var error in original.Errors)
        {
            token.ThrowIfCancellationRequested();
            var slide = error.Note;
            if (slide.SlidePath is not { IsWifi: false } || prepared.ChainTails.ContainsKey(slide.Id)) continue;
            var alternatives = SkipAreaFrames(slide).Select(frames => Prepare(frames, prepared.Model))
                .Where(m => m.Feasible && probe.IsCovered(slide, [new(HandSide.Left, m.Frames)]))
                .Select(m => m with { Technique = "skip-area", Profile = ContactProfile.Palm }).ToArray();
            if (alternatives.Length > 0) variants[slide.Id] = alternatives;
        }
        if (variants.Count == 0 && chords.Count == 0) return original;
        foreach (var (id, paths) in prepared.ExtraMotions)
            variants[id] = variants.TryGetValue(id, out var extra) ? [.. paths, .. extra] : paths;
        var pass = prepared with { ExtraMotions = variants, CompactChords = chords };
        var trial = PlanPass(chart, options, pass, null, token);
        if (!Better(trial, original) || trial.DXScore < original.DXScore || trial.Achievement < original.Achievement ||
            trial.Errors.Any(e => !failures.Contains(e.Note.Id))) return original;
        return trial;
    }

    // 不限轨型。后出的轨道必须在重叠时间内沿同一方向跟随前一条，才能把手继续留在屏上。
    private static Dictionary<int, Motion[]> SharedPaths(Chart chart, HashSet<int> linked, HumanMotionModel model,
        CancellationToken token)
    {
        var slides = chart.Notes.Where(n => n.SlidePath is { IsWifi: false } && !linked.Contains(n.Id))
            .OrderBy(n => n.SlideStartTime).ToArray();
        var paths = new Dictionary<int, Motion[]>();
        for (var i = 0; i < slides.Length; i++)
        {
            token.ThrowIfCancellationRequested();
            if (SharedPath(slides, i, model) is { } motion) paths[slides[i].Id] = [motion];
        }
        return paths;
    }

    private static Motion? SharedPath(ChartNote[] slides, int index, HumanMotionModel model)
    {
        var first = slides[index];
        var last = first;
        var path = new List<ChartNote> { first };
        for (var i = index + 1; i < slides.Length && slides[i].SlideStartTime < last.EndTime - Epsilon; i++)
        {
            var next = slides[i];
            // 同起同速的多条星也能共用前半程。仍须在整个重叠区间上匹配，分叉不合并。
            if (next.SlideStartTime < last.SlideStartTime - Epsilon || next.EndTime <= last.EndTime + Epsilon) continue;
            var overlap = last.EndTime - next.SlideStartTime;
            if (overlap < PlaybackSession.LogicStep) continue;
            var steps = Math.Max(2, (int)Math.Ceiling(overlap * PlaybackSession.LogicHz));
            var match = true;
            for (var j = 0; j <= steps; j++)
            {
                var t = next.SlideStartTime + j * overlap / steps;
                if (At(last, t).DistanceTo(At(next, t)) <= PalmRadius) continue;
                match = false;
                break;
            }
            if (!match) continue;
            path.Add(next);
            last = next;
        }
        if (path.Count == 1) return null;
        var duration = last.EndTime - first.SlideStartTime;
        var count = (int)Math.Ceiling(duration * PlaybackSession.LogicHz);
        var points = new ContactPoint[count + 1];
        var current = 0;
        for (var i = 0; i <= count; i++)
        {
            var t = first.SlideStartTime + duration * i / count;
            while (current + 1 < path.Count && t > path[current].EndTime) current++;
            points[i] = new(t, At(path[current], t));
        }
        var motion = Prepare(ContactFrames(points, InputChannel.Touch, 0), model);
        return motion.Feasible ? motion with { Technique = "shared-path", Profile = ContactProfile.Palm, FullSlide = true } : null;

        static ChartPoint At(ChartNote n, double t) => n.SlidePath!.PointAt((t - n.SlideStartTime) / n.Duration);
    }

    private static void AddSharedStrikes(List<State> alternatives, List<State> beam, PreparedSearch search, int pattern)
    {
        var demands = search.Patterns[pattern].Demands;
        if (demands.Count != 2) return;
        var a = demands[0];
        var b = demands[1];
        if (b.Note.Kind == NoteKind.Tap && a.Note.Kind != NoteKind.Tap) (a, b) = (b, a);
        foreach (var strike in SharedStrikes(a.Note, b.Note))
        {
            var motion = Prepare(strike.Frames, search.Model);
            foreach (var state in beam)
            foreach (var hand in new[] { HandSide.Left, HandSide.Right })
            foreach (var shift in Shifts(a, false))
            {
                var candidate = Assign(state, a with { Channel = strike.Channel }, motion, hand, shift, strike.Name,
                    pattern, default, 0, 0, false, search);
                if (candidate is null) continue;
                alternatives.Add(candidate with { Cost = candidate.Cost + 1, Covered = new(b.Id, [a.Id]) });
            }
        }
    }
}
