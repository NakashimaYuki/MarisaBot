using System.Collections.Immutable;
using System.Numerics;
using System.Security.Cryptography;
using System.Text;

namespace Marisa.Plugin.Shared.MaiMaiDx;

public sealed class Ma2Matcher
{
    private sealed class LimitExceededException : Exception;
    private int _candidates, _combinations;
    private long _candidateFrames;
    private readonly Ma2Document _doc;
    private readonly CancellationToken _cancel;
    private readonly Dictionary<PatternChannel, int[]> _views = [];
    private ImmutableArray<GeometryRun> _sweeps = [];
    private int R => _doc.Header.Resolution;
    private ImmutableArray<HitFrame> Frames => _doc.Frames;
    private HitFrame Frame(int index) => Frames[index];

    private sealed record Part(PatternOp Op, long Start, long End, int[] Indices, int Direction = 0,
        Landing Landing = Landing.Exact, int Stride = 1, int Lane = -1, int[]? Ids = null,
        SlideTrack? Track = null, double? Metric = null, int? ProvenDepth = null, int? MatchedNotes = null)
    {
        public int Steps => Math.Max(0, Indices.Length - 1);
    }

    private sealed record Match(Part[] Parts, PatternJoin? Join = null, EntryEdge? Entry = null);

    private Ma2Matcher(Ma2Document doc, CancellationToken cancellation)
    {
        _doc = doc;
        _cancel = cancellation;
    }

    public static byte Rotate(byte mask, int step)
    {
        var n = step & 7;
        return (byte)((mask << n) | (mask >> (8 - n)));
    }

    public static Ma2MatchResult MatchChart(Ma2Document doc, Ma2PatternPlan plan, CancellationToken cancellation = default)
        => new Ma2Matcher(doc, cancellation).Run(plan);

    internal static int CountPreset(Ma2Document doc, PatternPreset preset, CancellationToken cancellation)
    {
        var coverage = new Ma2Matcher(doc, cancellation).Run(new(preset), true).Coverage;
        cancellation.ThrowIfCancellationRequested();
        return coverage.Complete ? coverage.Total : -1;
    }

    private Ma2MatchResult Run(Ma2PatternPlan plan, bool countOnly = false)
    {
        var errors = plan.Validate();
        var spin = plan.Preset == PatternPreset.SpinFamily;
        var steps = errors.Length > 0 || spin ? [] : plan.Steps(R);
        var domain = spin ? "外键整圈、相接扫和独立变速扫≥3步" : plan.Version;
        var required = Ma2Domain.Tempo | Ma2Domain.Meter;
        if (spin || steps.Any(s => s.Op is not (PatternOp.Bpm or PatternOp.Meter))) required |= Ma2Domain.Heads;
        if (steps.Any(s => s.Op is PatternOp.Slide or PatternOp.BreakRatio ||
            s.Tests?.Any(t => t.Field == NumericField.Concurrent) == true)) required |= Ma2Domain.Slides;
        var parsed = !_doc.Diagnostics.Any(d => (d.Affects & required) != 0 && AffectsQuery(d, plan, steps));
        var diagnostics = _doc.Diagnostics.AddRange(errors.Select(e => new ChartDiagnostic("invalid_plan", 0, e)));
        var hits = new Dictionary<string, Match>();
        var scanned = errors.Length == 0;
        long frameReferences = 0;
        if (scanned)
        {
            try
            {
                _cancel.ThrowIfCancellationRequested();
                foreach (var match in spin ? Spins() : Execute(steps, plan.Preset))
                {
                    _cancel.ThrowIfCancellationRequested();
                    foreach (var part in match.Parts) frameReferences += part.Indices.Length;
                    if (hits.Count >= Ma2PatternPlan.MaxEvidence || frameReferences > Ma2PatternPlan.MaxReferences)
                        throw new LimitExceededException();
                    var identity = string.Join(";", match.Parts.Select(p =>
                        $"{p.Op}/{p.Start}/{p.End}/{p.Direction}/{p.Stride}/{p.Lane}/{p.Landing}/{p.Track?.Root.EventId}/{p.Ids?.FirstOrDefault()}/{string.Join(',', p.Indices)}"));
                    hits.TryAdd(identity, match);
                }
            }
            catch (LimitExceededException)
            {
                scanned = false;
                hits.Clear();
                diagnostics = diagnostics.Add(new("complexity_limit", 0, Ma2PatternPlan.ComplexityLimit));
            }
            catch (OperationCanceledException)
            {
                scanned = false;
                diagnostics = diagnostics.Add(new("cancelled", 0, "Incomplete chart scan"));
            }
        }
        var complete = parsed && scanned;
        int total = plan.CountsNotes ? hits.Values.Sum(h => h.Parts[0].MatchedNotes!.Value) : hits.Count;
        var coverage = new CoverageInfo(0, spin && Frames.Length > 0 ? Frames[^1].AbsTick : _doc.LastTick, Frames.Length,
            domain, total, errors.Length == 0 || errors.Contains(Ma2PatternPlan.ComplexityLimit), scanned, parsed, 1, complete ? 1 : 0, 0, complete ? 0 : 1);
        if (countOnly) return new(coverage, [], diagnostics);
        var prefix = hits.Count == 0 ? "" : $"{_doc.Key}/{_doc.SourceHash}/{plan.Version}/{plan.Identity}/";
        var items = hits.OrderBy(x => x.Value.Parts.Min(p => p.Start)).ThenBy(x => x.Value.Parts.Max(p => p.End))
            .TakeWhile(_ => !_cancel.IsCancellationRequested)
            .Select(x => Evidence(x.Value, Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(prefix + x.Key)))[..24],
                plan.Version, coverage, diagnostics));
        var evidence = items.ToImmutableArray();
        if (evidence.Length != hits.Count)
        {
            coverage = coverage with { RangeComplete = false, Verified = 0, Unknown = 1, Total = plan.CountsNotes ? evidence.Sum(e => e.MatchedNotes!.Value) : evidence.Length };
            diagnostics = diagnostics.Add(new("cancelled", 0, "Incomplete evidence"));
            evidence = [.. evidence.Select(e => e with { Coverage = coverage, Diagnostics = diagnostics })];
        }
        return new(coverage, evidence, diagnostics)
        {
            Sweeps = _sweeps, MatchedNotes = plan.CountsNotes ? coverage.Total : null
        };
    }

    // Missing star IDs and non-unique CN edges do not erase the written slide bodies.
    // Segment predicates and the existence of CN markers are decidable without choosing
    // a parent. Generic track inspection and head-dependent predicates stay conservative.
    private bool AffectsQuery(ChartDiagnostic diagnostic, Ma2PatternPlan plan, PatternStep[] steps)
    {
        if (diagnostic.Code is not ("missing_head" or "multiple_heads" or "ambiguous_predecessor")) return true;
        if (plan.Preset is PatternPreset.Wifi or PatternPreset.Thunder or PatternPreset.ChainSlide or
            PatternPreset.CustomWait or PatternPreset.Slide16_1 or PatternPreset.FastSlide or PatternPreset.AntiRub or
            PatternPreset.BreakSlide or PatternPreset.FakeBreakRatio) return false;
        if (steps.Any(s => s.Link is not (null or PatternLink.DuringWait or PatternLink.SameChart))) return true;
        foreach (var step in steps.Where(s => s.Op == PatternOp.Slide))
        {
            if (step.Flags == null && step.Tests == null && step.Shape == null ||
                step.Flags?.Any(f => f is not (PatternFlag.BodyBreak or PatternFlag.Branch or PatternFlag.CustomWait
                    or PatternFlag.SameKey or PatternFlag.PathCross)) == true) return true;
            if (step.Tests?.Any(t => t.Field == NumericField.ChainDepth) != true) continue;
            var at = _doc.Tracks.Segments.First(s => _doc.Events[s.EventId].SourceLine == diagnostic.SourceLine);
            foreach (var t in _doc.Tracks.Slides)
            {
                if (step.Has(PatternFlag.Branch) && t.BranchCount < 2 || step.Has(PatternFlag.BodyBreak) && !t.Root.IsBreak)
                    continue;
                if (t.Root.EventId == at.EventId || t.EndTick == at.WrittenTick &&
                    t.Segments[^1].EndButton == at.StartButton && Continuations(t).Length == 0) return true;
            }
        }
        return false;
    }

    // At a many-to-many join, every valid one-to-one assignment has the same depth
    // and end only if the sets balance and *all* continuations agree. Keep the union
    // of candidate IDs, never invent a predecessor or pair using file order.
    private SlideTrack[] Continuations(SlideTrack track)
    {
        var end = track.Segments[^1];
        var tails = _doc.Tracks.Slides.Where(t => t.Root.IsChain && t.Root.WrittenTick == end.EndTick &&
            t.Root.StartButton == end.EndButton).ToArray();
        if (tails.Length < 2 || tails.Any(t => t.EndTick != tails[0].EndTick || t.ChainDepth != tails[0].ChainDepth))
            return [];
        var parents = _doc.Tracks.Segments.Count(s => s.EndTick == end.EndTick && s.EndButton == end.EndButton &&
            s.WrittenTick < s.EndTick);
        return parents == tails.Length ? tails : [];
    }

    private int[] View(PatternChannel channel)
    {
        if (!_views.TryGetValue(channel, out var indices))
            _views[channel] = indices = [.. Enumerable.Range(0, Frames.Length).Where(i => channel switch
            {
                PatternChannel.Buttons => Frame(i).ButtonMask != 0,
                PatternChannel.Touch => Frame(i).TouchMask != 0,
                _ => true
            })];
        return indices;
    }

    private IEnumerable<Ma2Event> Heads(int index, PatternChannel channel = PatternChannel.All) =>
        _doc.Timeline.HeadsAt(Frame(index)).Where(e => channel == PatternChannel.All || e.IsTouch == (channel == PatternChannel.Touch));

    private Part Move(PatternOp op, int[] indices, int direction = 0, Landing landing = Landing.Exact, int stride = 1, int lane = -1)
        => new(op, Frame(indices[0]).AbsTick, Frame(indices[^1]).AbsTick, indices, direction, landing, stride, lane);

    private IEnumerable<Match> Execute(PatternStep[] steps, PatternPreset? preset)
    {
        foreach (var branch in steps.GroupBy(x => x.Branch))
        {
            var chain = branch.ToArray();
            var candidates = chain.Select(s => s is { Op: PatternOp.Frame, Link: PatternLink.DuringWait }
                ? Array.Empty<Part>() : Candidates(s, preset).Where(p =>
                {
                    _cancel.ThrowIfCancellationRequested();
                    _candidateFrames += p.Indices.Length;
                    if (++_candidates > Ma2PatternPlan.MaxCandidates || _candidateFrames > Ma2PatternPlan.MaxReferences)
                        throw new LimitExceededException();
                    return Accept(p, s);
                }).ToArray()).ToArray();
            if (chain.Skip(1).All(s => s.Link == PatternLink.SameChart) && candidates.All(c => c.Length > 0))
            {
                long product = 1;
                foreach (var set in candidates)
                    if ((product *= set.Length) > Ma2PatternPlan.MaxCombinations) throw new LimitExceededException();
            }
            foreach (var first in candidates[0])
            foreach (var match in Join(1, new([first]))) yield return match;

            IEnumerable<Match> Join(int i, Match current)
            {
                _cancel.ThrowIfCancellationRequested();
                if (i == chain.Length) { yield return current; yield break; }
                var left = current.Parts[^1];
                var step = chain[i];
                if (step.Link == PatternLink.Without)
                {
                    if (!candidates[i].Any(p => CheckLink(left, p, step)))
                        foreach (var result in Join(i + 1, current)) yield return result;
                    yield break;
                }
                var right = step is { Op: PatternOp.Frame, Link: PatternLink.DuringWait }
                    ? WaitFrames(left, step) : candidates[i];
                foreach (var p in right)
                {
                    if (!CheckLink(left, p, step)) continue;
                    var join = step.Link == PatternLink.Shared ? new PatternJoin(JoinKind.Shared, 0, 0, left.Landing) : current.Join;
                    foreach (var result in Join(i + 1, new([.. current.Parts, p], join, current.Entry))) yield return result;
                }
            }
        }

        bool CheckLink(Part left, Part right, PatternStep step)
        {
            _cancel.ThrowIfCancellationRequested();
            if (++_combinations > Ma2PatternPlan.MaxCombinations) throw new LimitExceededException();
            return Linked(left, right, step);
        }

        // An open wait interval is usually only a few frames wide. Keep the same
        // channel, predicate and join checks as a full frame scan.
        IEnumerable<Part> WaitFrames(Part left, PatternStep step)
        {
            var slide = left.Track!.Root;
            for (int j = FirstFrameAfter(slide.WrittenTick); j < Frames.Length && Frame(j).AbsTick < slide.LaunchTick; j++)
            {
                if (step.Source == PatternChannel.Buttons && Frame(j).ButtonMask == 0 ||
                    step.Source == PatternChannel.Touch && Frame(j).TouchMask == 0) continue;
                var p = Move(PatternOp.Frame, [j]);
                if (Accept(p, step)) yield return p;
            }
        }
    }

    private bool Linked(Part a, Part b, PatternStep step)
    {
        if (step.Dir == PatternDir.Same && a.Direction != b.Direction ||
            step.Dir == PatternDir.Opposite && a.Direction != -b.Direction) return false;
        var gap = b.Start - a.End;
        foreach (var t in step.Tests ?? [])
        {
            if (t.Field == NumericField.GapTicks && !t.Accept(gap) ||
                t.Field == NumericField.GapMs && !t.Accept(_doc.Clock.SpanMs(a.End, gap))) return false;
        }
        return step.Link switch
        {
            PatternLink.SameChart => true,
            PatternLink.Shared => gap == 0 && a.Indices.Length > 0 && b.Indices.Length > 0 && a.Indices[^1] == b.Indices[0],
            PatternLink.Next => gap > 0 && b.Indices.Length > 0 && FirstFrameAfter(a.End) == b.Indices[0],
            PatternLink.Within => gap >= 0,
            PatternLink.Overlap or PatternLink.Without => a.Start < ExclusiveEnd(b) && b.Start < ExclusiveEnd(a),
            PatternLink.DuringWait => a.Track is { } t && b.Start > t.Root.WrittenTick && ExclusiveEnd(b) <= t.Root.LaunchTick,
            PatternLink.DuringShoot => a.Track is { } slide && b.Start >= slide.Root.LaunchTick &&
                ExclusiveEnd(b) <= slide.EndTick && !slide.Segments.Any(s =>
                    s.WaitTicks > 0 && b.Start < s.LaunchTick && ExclusiveEnd(b) > s.WrittenTick),
            _ => false
        };

        static long ExclusiveEnd(Part p) => p.Op is PatternOp.Slide or PatternOp.Hold ? p.End : p.End + 1;
    }

    private int FirstFrameAfter(long tick)
    {
        int lo = 0, hi = Frames.Length;
        while (lo < hi)
        {
            var mid = lo + (hi - lo) / 2;
            if (Frame(mid).AbsTick <= tick) lo = mid + 1;
            else hi = mid;
        }
        return lo;
    }

    private IEnumerable<Part> Candidates(PatternStep s, PatternPreset? preset)
    {
        var view = View(s.Source);
        if (s.Movement)
        {
            var moves = s.Op == PatternOp.Rotate ? Rotations(s, view) : OtherMoves(s, view);
            foreach (var p in moves)
            foreach (var sub in RhythmWindows(p, s)) yield return sub;
            yield break;
        }
        switch (s.Op)
        {
            case PatternOp.Frame:
                foreach (var i in view)
                {
                    var frame = Move(s.Op, [i]);
                    yield return preset is PatternPreset.TrueBreak or PatternPreset.ExBreak
                        ? frame with { MatchedNotes = Heads(i).Count(h => !h.IsTouch && h.IsBreak && h.IsEx == (preset == PatternPreset.ExBreak)) }
                        : frame;
                }
                break;
            case PatternOp.Hold:
                foreach (var h in _doc.Tracks.Intervals.Items)
                {
                    if (h.Kind is not (IntervalKind.HoldInterval or IntervalKind.TouchHoldInterval)) continue;
                    var e = _doc.Events[h.EventId];
                    if (s.Source != PatternChannel.All && (s.Source == PatternChannel.Touch) != e.IsTouch) continue;
                    var index = FirstFrameAfter(h.StartTick - 1);
                    yield return new(s.Op, h.StartTick, h.EndTick, [index], Ids: [h.EventId]);
                }
                break;
            case PatternOp.Slide:
                foreach (var track in SlideCandidates(s, preset))
                {
                    var root = track.Root;
                    if (s.Shape != null && s.Shape != root.Shape) continue;
                    var i = FirstFrameAfter(root.WrittenTick - 1);
                    int[] ids = [.. track.Segments.Select(x => x.EventId)];
                    if (root.HeadId is int id) ids = [id, .. ids];
                    var end = track.EndTick;
                    int? depth = null;
                    if (s.Tests?.Any(t => t.Field == NumericField.ChainDepth) == true &&
                        _doc.Diagnostics.Any(d => d.Code == "ambiguous_predecessor") && Continuations(track) is { Length: > 0 } tails)
                    {
                        depth = track.ChainDepth + tails[0].Segments.Length;
                        end = tails[0].EndTick;
                        ids = [.. ids, .. tails.SelectMany(t => t.Segments).Select(x => x.EventId)];
                    }
                    yield return new(s.Op, root.WrittenTick, end,
                        i < Frames.Length && Frame(i).AbsTick == root.WrittenTick ? [i] : [], Ids: ids, Track: track, ProvenDepth: depth,
                        MatchedNotes: preset == PatternPreset.BreakSlide ? 1 : null);
                }
                break;
            case PatternOp.Bpm:
                foreach (var p in preset == PatternPreset.BpmChange ? _doc.Clock.BpmChanges : _doc.Clock.EffectiveBpms)
                    yield return new(s.Op, p.AbsTick, p.AbsTick, [], Ids: [.. p.EventIds], Metric: (double)p.Value);
                break;
            case PatternOp.Meter:
                foreach (var p in preset == PatternPreset.MeterChange ? _doc.Clock.MeterChanges : _doc.Clock.EffectiveMeters)
                    yield return new(s.Op, p.AbsTick, p.AbsTick, [], Ids: [.. p.EventIds]);
                break;
            case PatternOp.BreakRatio:
                // Same denominator as the legacy scoring projection. No breaks means an undefined ratio.
                var score = Ma2ChartCatalog.ProjectScore(_doc);
                if (score.TotalBreakCount > 0)
                    yield return new(s.Op, 0, _doc.LastTick, [], Ids: [.. _doc.Events.Where(e => e.IsBreak).Select(e => e.EventId)],
                        Metric: (score.ExBreakCount + score.BreakSlideCount) / (double)score.TotalBreakCount);
                break;
            case PatternOp.Density:
                // One-second rolling head count, anchored at each onset. Ending searches the final fifth.
                Part? peak = null;
                int count = 0;
                for (int lo = 0, hi = 0; lo < view.Length; lo++)
                {
                    _cancel.ThrowIfCancellationRequested();
                    var start = Frame(view[lo]);
                    if (preset == PatternPreset.Ending && start.TimeMs < Frame(view[^1]).TimeMs * .8) continue;
                    hi = Math.Max(lo, hi);
                    while (hi < view.Length && Frame(view[hi]).TimeMs < start.TimeMs + 1000)
                        count += CountHeads(view[hi++]);
                    if (preset == null || peak == null || peak.Metric < count)
                    {
                        var part = Move(s.Op, view[lo..hi]) with { Metric = count };
                        if (preset == null) yield return part;
                        else peak = part;
                    }
                    count -= CountHeads(view[lo]);
                }
                if (peak != null) yield return peak;
                break;

                int CountHeads(int index) => s.Source == PatternChannel.All ? Frame(index).HeadCount : Heads(index, s.Source).Count();
        }
    }

    private IEnumerable<SlideTrack> SlideCandidates(PatternStep step, PatternPreset? preset)
    {
        // The default unit is a branch. A shape or duration constraint can also address
        // individual CN segments. Keep each predecessor ID so it can be followed back.
        var inspectSegments = step.Shape != null || preset is PatternPreset.Slide16_1 or PatternPreset.FastSlide ||
            step.Has(PatternFlag.BodyBreak) || step.Tests?.Any(t => t.Field is
                NumericField.ShootMs or NumericField.ShootTicks) == true;
        foreach (var track in _doc.Tracks.Slides)
        {
            yield return track;
            if (!inspectSegments) continue;
            foreach (var segment in track.Segments.Skip(1))
                yield return new([segment], track.BranchCount);
        }
    }

    private bool EdgeAllowed(int from, int to, PatternStep step)
    {
        var a = Frame(from);
        var b = Frame(to);
        var dt = b.AbsTick - a.AbsTick;
        if (dt > (step.MaxDt ?? (step.Op == PatternOp.Sequence ? int.MaxValue : R / 8))) return false;
        if (step.Has(PatternFlag.HighDiv) && dt > R / 24) return false;
        foreach (var t in step.Tests ?? [])
            if (t.Field == NumericField.Dt && !t.Accept(dt) || t.Field == NumericField.Ms && !t.Accept(b.TimeMs - a.TimeMs))
                return false;
        return true;
    }

    private IEnumerable<Part> Rotations(PatternStep step, int[] v)
    {
        var min = step.MinSteps ?? 1;
        foreach (var dir in new[] { 1, -1 })
        {
            if (dir == 1 && step.Dir == PatternDir.Ccw || dir == -1 && step.Dir == PatternDir.Cw) continue;
            var stride = dir * step.Stride;
            if (step.Landing == Landing.Lane)
            {
                // In a co-rotating coordinate system each possible lane has a fixed bit.
                // Two directions x eight independent runs, never skipping a competing start.
                for (var bit = 0; bit < 8; bit++)
                {
                    var start = -1;
                    for (var i = 0; i <= v.Length; i++)
                    {
                        if ((i & 255) == 0) _cancel.ThrowIfCancellationRequested();
                        var lane = (bit + i * stride) & 7;
                        var on = i < v.Length && (Frame(v[i]).ButtonMask & (1 << lane)) != 0 && WidthOk(v[i], step);
                        if (start >= 0 && (!on || !EdgeAllowed(v[i - 1], v[i], step)))
                        {
                            if (i - 1 - start >= min)
                                yield return Move(step.Op, v[start..i], dir, Landing.Lane, step.Stride, (bit + start * stride) & 7);
                            start = -1;
                        }
                        if (on && start == -1) start = i;
                    }
                }
                continue;
            }
            var first = 0;
            for (var i = 1; i <= v.Length; i++)
            {
                if ((i & 255) == 0) _cancel.ThrowIfCancellationRequested();
                var relation = i < v.Length && WidthOk(v[i - 1], step) && EdgeAllowed(v[i - 1], v[i], step)
                    ? Relation(Frame(v[i - 1]).ButtonMask, Frame(v[i]).ButtonMask, stride) : null;
                if (relation == Landing.Exact) continue;
                var landing = step.Landing ?? Landing.Exact;
                var end = landing == Landing.Exact ? i - 1 : i;
                if ((landing == Landing.Exact || landing == relation) && end - first >= min)
                    yield return Move(step.Op, v[first..(end + 1)], dir, landing, step.Stride);
                first = i;
            }
        }
    }

    private static Landing? Relation(byte a, byte b, int stride)
    {
        if (a == 0 || b == 0) return null;
        var predicted = Rotate(a, stride);
        if (predicted == b) return Landing.Exact;
        if ((predicted & b) == predicted) return Landing.Expand;
        if ((predicted & b) == b) return Landing.Contract;
        return null;
    }

    private bool WidthOk(int i, PatternStep s)
    {
        var f = Frame(i);
        if (s.Width != null && s.Width != f.DistinctButtonCount) return false;
        foreach (var t in s.Tests ?? [])
            if (t.Field == NumericField.Width && !t.Accept(f.DistinctButtonCount)
                || t.Field == NumericField.Heads && !t.Accept(f.HeadCount)
                || t.Field == NumericField.Bpm && !t.Accept((double)_doc.Clock.BpmAt(f.AbsTick))) return false;
        return true;
    }

    private IEnumerable<Part> OtherMoves(PatternStep s, int[] v)
    {
        var min = s.MinSteps ?? (s.Op is PatternOp.Trill or PatternOp.Anchor ? 2 : 1);
        bool Allowed(int i) => WidthOk(v[i], s) && (i == 0 || EdgeAllowed(v[i - 1], v[i], s));
        if (s.Op == PatternOp.Sequence)
        {
            var groups = s.Groups!.Select(g => g.Split('+').Order().ToArray()).ToArray();
            for (var i = 0; i + groups.Length <= v.Length; i++)
            {
                if ((i & 255) == 0) _cancel.ThrowIfCancellationRequested();
                if (Enumerable.Range(0, groups.Length).All(j => (j == 0 || Allowed(i + j)) &&
                    Heads(v[i + j], s.Source).Select(_doc.KeyName).Distinct().Order().SequenceEqual(groups[j])))
                    yield return Move(s.Op, v[i..(i + groups.Length)]);
            }
            yield break;
        }
        if (s.Op == PatternOp.Fan)
        {
            for (var i = 0; i < v.Length; i++)
            {
                var start = Frame(v[i]);
                if (start.DistinctButtonCount != 1) continue;
                var j = i;
                while (j + 1 < v.Length && j - i < 4 && Allowed(j + 1))
                {
                    var k = j + 1 - i;
                    if (Frame(v[j + 1]).ButtonMask != (Rotate(start.ButtonMask, k) | Rotate(start.ButtonMask, -k))) break;
                    j++;
                }
                if (j - i >= min) yield return Move(s.Op, v[i..(j + 1)]);
            }
            yield break;
        }

        // The anchor key may remain in a chord or recur on every other frame.
        if (s.Op == PatternOp.Anchor)
        {
            for (var key = 0; key < 8; key++)
            {
                var bit = 1 << key;
                foreach (var period in new[] { 1, 2 })
                for (var i = 0; i + 2 < v.Length; i++)
                {
                    if ((i & 255) == 0) _cancel.ThrowIfCancellationRequested();
                    if ((Frame(v[i]).ButtonMask & bit) == 0) continue;
                    var j = i;
                    while (j + 1 < v.Length && Allowed(j + 1) &&
                        ((Frame(v[j + 1]).ButtonMask & bit) != 0) == ((j + 1 - i) % period == 0)) j++;
                    if (j - i >= min && v[i..(j + 1)].Select(x => Frame(x).ButtonMask).Distinct().Count() > 1)
                        yield return Move(s.Op, v[i..(j + 1)]);
                    i = Math.Max(i, j - 1);
                }
            }
            yield break;
        }
        int first = 0;
        for (var i = 1; i <= v.Length; i++)
        {
            if ((i & 255) == 0) _cancel.ThrowIfCancellationRequested();
            var ok = i < v.Length && Allowed(i) && WidthOk(v[i - 1], s);
            var restart = i;
            if (ok)
            {
                var equal = Same(v[i - 1], v[i]);
                switch (s.Op)
                {
                    case PatternOp.Trill:
                        ok = !equal && (i - first == 1 || Same(v[i - 2], v[i]));
                        if (!ok && !equal) restart--;
                        break;
                    case PatternOp.Jack: ok = equal; break;
                    case PatternOp.TouchRun:
                        ok = Frame(v[i]).TouchMask != 0 || Frame(v[i - 1]).TouchMask != 0;
                        if (ok && s.Has(PatternFlag.Inward)) ok = Inward(v[i - 1], v[i], s.Source);
                        break;
                }
            }
            if (ok) continue;
            if (i - 1 - first >= min) yield return Move(s.Op, v[first..i]);
            first = restart;
        }
        yield break;

        bool Same(int a, int b) =>
            (s.Source == PatternChannel.Touch || Frame(a).ButtonMask == Frame(b).ButtonMask)
            && (s.Source == PatternChannel.Buttons || Frame(a).TouchMask == Frame(b).TouchMask);
    }

    private bool Inward(int from, int to, PatternChannel channel)
    {
        var a = Heads(from, channel).Select(_doc.KeyName).Distinct().ToArray();
        var b = Heads(to, channel).Select(_doc.KeyName).Distinct().ToArray();
        if (a.Length != 1 || b.Length != 1) return false;
        var u = Ma2SlideGeometry.Polar(a[0]);
        var v = Ma2SlideGeometry.Polar(b[0]);
        return v.Radius + 1e-8 < u.Radius && (v.Radius == 0 || Math.Cos(u.Angle - v.Angle) >= Math.Cos(Math.PI / 4) - 1e-8);
    }

    private IEnumerable<Part> RhythmWindows(Part part, PatternStep s)
    {
        if (s.Divs == null) { yield return part; yield break; }
        var runs = Encode(Edges(part));
        for (var i = 0; i + s.Divs.Length <= runs.Length; i++)
        {
            if (!Enumerable.Range(0, s.Divs.Length).All(k =>
                runs[i + k].WrittenFraction == new Rational(1, s.Divs[k]))) continue;
            var start = runs[i].FirstEdge;
            var last = runs[i + s.Divs.Length - 1];
            var end = last.FirstEdge + last.StepCount;
            if (s.Reps is { } reps)
            {
                if (reps.Length == 1)
                {
                    for (var from = start; reps[0] <= end - from; from++)
                        if (CanEnd(from + reps[0])) yield return Cut(from, from + reps[0]);
                    continue;
                }
                if (!Enumerable.Range(0, reps.Length).All(k =>
                    k == 0 || k == reps.Length - 1 ? runs[i + k].StepCount >= reps[k] : runs[i + k].StepCount == reps[k])) continue;
                start += runs[i].StepCount - reps[0];
                end = last.FirstEdge + reps[^1];
            }
            if (CanEnd(end)) yield return Cut(start, end);
        }
        yield break;

        bool CanEnd(int end) => part.Landing is not (Landing.Expand or Landing.Contract) || end == part.Steps;
        Part Cut(int from, int to) => Move(part.Op, part.Indices[from..(to + 1)], part.Direction, part.Landing, part.Stride,
            part.Lane < 0 ? -1 : (part.Lane + from * part.Direction * part.Stride) & 7);
    }

    private bool Accept(Part part, PatternStep s)
    {
        _cancel.ThrowIfCancellationRequested();
        if (part.Steps < (s.MinSteps ?? 0)) return false;
        var count = part.Indices.Length - (part.Landing is Landing.Expand or Landing.Contract ? 1 : 0);
        if (part.Indices.Take(count).Any(i => !WidthOk(i, s))) return false;
        if (s.Width != null && count == 0) return false;
        var track = part.Track;
        var root = track?.Root;
        foreach (var test in s.Tests ?? [])
        {
            if (test.Field is NumericField.Dt or NumericField.Ms or NumericField.GapMs or NumericField.GapTicks) continue;
            if (test.Field is NumericField.Heads or NumericField.Width or NumericField.Bpm && count > 0) continue;
            double? value = test.Field switch
            {
                NumericField.Steps => part.Steps,
                NumericField.Bpm => (double)_doc.Clock.BpmAt(part.Start),
                NumericField.WaitTicks => root?.WaitTicks, NumericField.WaitMs => root?.WaitMs,
                NumericField.ShootTicks => root?.ShootTicks, NumericField.ShootMs => root?.ShootMs,
                NumericField.HoldTicks => part.End - part.Start, NumericField.HoldMs => _doc.Clock.SpanMs(part.Start, part.End - part.Start),
                NumericField.Branches => track?.BranchCount, NumericField.ChainDepth => part.ProvenDepth ?? track?.ChainDepth,
                NumericField.Concurrent => _doc.Tracks.Intervals.At(root?.LaunchTick ?? part.Start)
                    .Count(x => x.Kind != IntervalKind.SlideWaiting),
                NumericField.Density or NumericField.Ratio => part.Metric,
                _ => null
            };
            if (value == null || !test.Accept(value.Value)) return false;
        }
        if (s.Flags != null)
        {
            var required = new List<PatternFlag>();
            foreach (var flag in s.Flags)
            {
                switch (flag)
                {
                    case PatternFlag.Chain: if (track!.ChainDepth == 0 && !root!.IsChain) return false; break;
                    case PatternFlag.Branch: if (track!.BranchCount < 2) return false; break;
                    case PatternFlag.HeadBreak: if (root!.HeadId is not int h || !_doc.Events[h].IsBreak) return false; break;
                    case PatternFlag.BodyBreak: if (!root!.IsBreak) return false; break;
                    case PatternFlag.CustomWait: if (root!.IsChain || root.WaitTicks * 4L == R) return false; break;
                    case PatternFlag.SameKey: if (!_doc.Tracks.DuringWait(root!).Any(x => x.SameKey)) return false; break;
                    case PatternFlag.PathCross: if (!_doc.Tracks.DuringWait(root!).Any(x => x.PathCross)) return false; break;
                    case PatternFlag.HoldLock:
                        if (FirstFrameAfter(part.Start) is var i && (i >= Frames.Length || Frame(i).AbsTick >= part.End)) return false;
                        break;
                    case PatternFlag.Each:
                        if (!part.Indices.Any(j => Frame(j).DistinctButtonCount + Frame(j).DistinctTouchCount >= 2)) return false;
                        break;
                    case PatternFlag.Inward or PatternFlag.HighDiv: break;
                    default: required.Add(flag); break;
                }
            }
            if (required.Count > 0)
            {
                var notes = part.Ids?.Select(i => _doc.Events[i]) ?? part.Indices.SelectMany(i => Heads(i, s.Source));
                if (!notes.Any(e => required.All(f => NoteFlag(e, f)))) return false;
            }
        }
        if (s.Speed == null && s.Phase == null) return true;
        var edges = Edges(part);
        var signs = new List<int>();
        var offBeat = false;
        for (var j = 1; j < edges.Length; j++)
        {
            var a = edges[j - 1];
            var b = edges[j];
            var delta = s.Axis == SpeedAxis.Ticks ? a.DeltaTicks - b.DeltaTicks : a.DeltaMs - b.DeltaMs;
            if (Math.Abs(delta) < 1e-7) continue;
            signs.Add(Math.Sign(delta));
            offBeat |= !OnBeat(Frame(b.FromFrame).AbsTick);
        }
        var speed = s.Speed switch
        {
            SpeedMode.Up => signs.Contains(1) && !signs.Contains(-1),
            SpeedMode.Down => signs.Contains(-1) && !signs.Contains(1),
            SpeedMode.Mixed => signs.Contains(1) && signs.Contains(-1),
            SpeedMode.Even => signs.Count == 0, SpeedMode.Change => signs.Count > 0, _ => true
        };
        return speed && (s.Phase switch
        {
            PatternPhase.OnStart => OnBeat(part.Start), PatternPhase.OffStart => !OnBeat(part.Start),
            PatternPhase.OffChange => offBeat,
            PatternPhase.NonFull => Encode(edges).Any(r => r.StepCount % 8 != 0),
            _ => true
        });
    }

    private bool OnBeat(long tick) => _doc.Clock.Position(tick).BeatOffset.Numerator == 0;

    private static bool NoteFlag(Ma2Event e, PatternFlag flag) => flag switch
    {
        PatternFlag.Tap => e.Kind == Ma2EventKind.Tap, PatternFlag.Star => e.Kind == Ma2EventKind.Star,
        PatternFlag.Ex => e.IsEx, PatternFlag.Break => e.IsBreak, PatternFlag.Plain => !e.IsBreak && !e.IsEx,
        PatternFlag.TrueBreak => e.IsHead && !e.IsTouch && e.IsBreak && !e.IsEx,
        PatternFlag.ExBreak => e.IsHead && !e.IsTouch && e.IsBreak && e.IsEx,
        PatternFlag.Hold => e.Kind == Ma2EventKind.Hold, PatternFlag.Touch => e.Kind == Ma2EventKind.Touch,
        PatternFlag.TouchHold => e.Kind == Ma2EventKind.TouchHold, PatternFlag.Firework => e.Flags.HasFlag(Ma2EventFlags.Firework),
        _ => false
    };

    private IEnumerable<Match> Spins()
    {
        var view = View(PatternChannel.Buttons);
        var positions = view.Select((frame, pos) => (frame, pos)).ToDictionary(x => x.frame, x => x.pos);
        var exact = Rotations(new(PatternOp.Rotate, MinSteps: 3), view).OrderBy(p => p.Start).ToList();
        _sweeps = [.. exact.Select(Geometry)];
        var starts = exact.ToDictionary(p => (p.Indices[0], p.Direction));
        var attached = new HashSet<Part>();
        var covered = new List<(int Direction, long Start, long End)>();
        foreach (var raw in exact)
        {
            if (attached.Contains(raw)) continue;
            var start = positions[raw.Indices[0]];
            var end = positions[raw.Indices[^1]];
            var direction = raw.Direction;
            var next = end + 1;
            var gap = next < view.Length ? At(next).AbsTick - raw.End : long.MaxValue;
            var relation = next < view.Length ? Relation(At(end).ButtonMask, At(next).ButtonMask, direction) : null;
            var shared = gap <= R / 8 && relation is Landing.Expand or Landing.Contract;
            Part? sweep = null;
            if (gap <= R / 4 && relation != null)
                starts.TryGetValue((view[next], direction), out sweep);

            // Keep the last trill movement as context, not an extra turn of the on-beat body.
            var trill = end - start >= 9 && start >= 3 && At(start).ButtonMask == At(start - 2).ButtonMask
                && At(start - 1).ButtonMask == At(start - 3).ButtonMask
                && At(start - 1).ButtonMask == At(start + 1).ButtonMask
                && OnBeat(At(start + 1).AbsTick)
                && At(start + 1).AbsTick - At(start).AbsTick != At(start + 2).AbsTick - At(start + 1).AbsTick;
            if (trill) start++;
            if (shared && sweep != null && gap != At(end).AbsTick - At(end - 1).AbsTick
                && gap == At(next + 1).AbsTick - At(next).AbsTick && end - start >= 8)
                shared = false;
            var core = Move(PatternOp.Rotate, view[start..(end + (shared ? 2 : 1))], direction,
                shared ? relation!.Value : Landing.Exact);
            EntryEdge? entry = null;
            if (start > 0 && core.Steps >= 8)
            {
                var contextStart = trill ? start - 4 : start - 1;
                entry = new(_doc.Timeline.Edge(view[start - 1], view[start]), trill,
                    [.. view[contextStart..start].SelectMany(i => Heads(i)).Select(e => e.EventId)]);
            }
            Match match;
            if (core.Steps >= 8 && sweep != null)
            {
                var join = shared ? JoinKind.Shared : gap <= R / 8 ? JoinKind.Continuous : JoinKind.Separated;
                attached.Add(sweep);
                match = new([core, sweep], new(join, sweep.Start - core.End,
                    _doc.Clock.SpanMs(core.End, sweep.Start - core.End), relation!.Value), entry);
            }
            else
            {
                if (core.Steps < 8 && !Changes(Edges(core)).Any()) continue;
                match = new([core], Entry: entry);
            }
            covered.Add((direction, raw.Start, match.Parts[^1].End));
            yield return match;
        }
        // A complete lane can survive a change of accompaniment that breaks whole-group rotation.
        foreach (var p in Rotations(new(PatternOp.Rotate, Landing: Landing.Lane, MinSteps: 8), view))
            if (!covered.Any(c => c.Direction == p.Direction && c.Start <= p.Start && c.End >= p.End))
                yield return new([p]);

        HitFrame At(int pos) => Frame(view[pos]);
    }

    private HitEdge[] Edges(Part p)
    {
        if (p.Op == PatternOp.Density) return [];
        var edges = new HitEdge[p.Steps];
        for (var i = 0; i < edges.Length; i++)
        {
            var from = p.Indices[i];
            var to = p.Indices[i + 1];
            edges[i] = to == from + 1 ? _doc.Timeline.Edges[from] : _doc.Timeline.Edge(from, to);
        }
        return edges;
    }

    private RhythmRun[] Encode(HitEdge[] edges, int offset = 0)
    {
        var runs = new List<RhythmRun>();
        for (var start = 0; start < edges.Length;)
        {
            var e = edges[start];
            var end = start + 1;
            var min = e.DeltaMs;
            var max = min;
            while (end < edges.Length && edges[end].DeltaTicks == e.DeltaTicks)
            {
                min = Math.Min(min, edges[end].DeltaMs);
                max = Math.Max(max, edges[end].DeltaMs);
                end++;
            }
            runs.Add(new(offset + start, end - start, e.DeltaTicks, min, max, new(e.DeltaTicks, R),
                _doc.Clock.BpmAt(Frame(e.FromFrame).AbsTick)));
            start = end;
        }
        return [.. runs];
    }

    private IEnumerable<Transition> Changes(HitEdge[] edges)
    {
        for (var i = 1; i < edges.Length; i++)
        {
            var a = edges[i - 1];
            var b = edges[i];
            if (a.ToFrame != b.FromFrame) continue;
            var ticks = a.DeltaTicks != b.DeltaTicks;
            var actual = Math.Abs(a.DeltaMs - b.DeltaMs) > 1e-7;
            if (!ticks && !actual) continue;
            var sameTempo = Math.Abs(a.DeltaMs / a.DeltaTicks - b.DeltaMs / b.DeltaTicks) < 1e-7;
            var cause = !ticks ? ChangeCause.Bpm : !actual ? ChangeCause.Cancelled :
                sameTempo ? ChangeCause.Subdivision : ChangeCause.Combined;
            var pivot = Frame(a.ToFrame).AbsTick;
            yield return new(pivot, a.DeltaTicks, b.DeltaTicks, a.DeltaMs, b.DeltaMs, a.DeltaMs / b.DeltaMs,
                cause, OnBeat(pivot), (a.Flags | b.Flags).HasFlag(EdgeFlags.Width),
                (a.Flags | b.Flags).HasFlag(EdgeFlags.Meter));
        }
    }

    private GeometryRun Geometry(Part p)
    {
        var masks = p.Indices.Select(i => Frame(i).ButtonMask).ToArray();
        var companions = new List<byte>();
        var opposite = p.Direction != 0 && p.Steps > 0;
        byte lanes = 255, reverse = 255;
        for (var i = 0; i < masks.Length; i++)
        {
            var movement = i * p.Direction * p.Stride;
            lanes &= Rotate(masks[i], -movement);
            reverse &= Rotate(masks[i], movement);
            if (p.Lane >= 0) companions.Add((byte)(masks[i] & ~(1 << ((p.Lane + movement) & 7))));
            else if (i > 0 && Relation(masks[i - 1], masks[i], -p.Direction * p.Stride) !=
                     (i == p.Steps ? p.Landing : Landing.Exact)) opposite = false;
        }
        if (p.Lane >= 0) opposite = reverse != 0;
        return new(p.Op, p.Start, p.End, p.Steps, p.Direction, masks.Length == 0 ? 0 : BitOperations.PopCount(masks[0]),
            p.Landing, p.Stride, [.. p.Indices], [.. companions], p.Direction != 0 && !opposite,
            opposite || p.Lane >= 0 && BitOperations.PopCount(lanes) > 1);
    }

    private PatternEvidence Evidence(Match match, string id, string version, CoverageInfo coverage,
        ImmutableArray<ChartDiagnostic> diagnostics)
    {
        var ids = new SortedSet<int>();
        var runs = new List<RhythmRun>();
        var allEdges = new List<HitEdge>();
        foreach (var p in match.Parts)
        {
            foreach (var index in p.Indices)
                foreach (var e in Heads(index)) ids.Add(e.EventId);
            if (p.Ids != null) ids.UnionWith(p.Ids);
            if (p.Track != null)
                ids.UnionWith(_doc.Tracks.DuringWait(p.Track.Root).Select(x => x.Head.EventId));
            var edges = Edges(p);
            if (match.Join?.Kind == JoinKind.Continuous && p != match.Parts[0])
                edges = [_doc.Timeline.Edge(match.Parts[0].Indices[^1], p.Indices[0]), .. edges];
            runs.AddRange(Encode(edges, allEdges.Count));
            allEdges.AddRange(edges);
        }
        var tracks = match.Parts.Select(p => p.Track).OfType<SlideTrack>().ToList();
        if (tracks.Count == 0 && ids.Any(i => _doc.Events[i].Kind == Ma2EventKind.Star))
        {
            foreach (var track in _doc.Tracks.Slides)
            {
                if (track.Root.HeadId is not int head || !ids.Contains(head)) continue;
                tracks.Add(track);
                ids.Add(track.Root.EventId);
            }
        }
        var start = match.Parts.Min(p => p.Start);
        var end = match.Parts.Max(p => p.End);
        return new(id, _doc.Key, version, start, end,
            [.. ids], [.. runs], [.. match.Parts.Select(Geometry)], [.. Changes([.. allEdges])],
            coverage, diagnostics, match.Join, match.Entry, match.Parts[0].Metric, _doc.SourceHash)
        {
            MatchedNotes = match.Parts[0].MatchedNotes,
            Edges = [.. allEdges],
            SlideTracks = [.. tracks],
            Occupancy = [.. _doc.Tracks.Intervals.Overlapping(start, end + 1)]
        };
    }
}
