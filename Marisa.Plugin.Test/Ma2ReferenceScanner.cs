using System;
using System.Collections.Generic;
using System.Linq;
using Marisa.Plugin.Shared.MaiMaiDx;

namespace Marisa.Plugin.Test;

// Deliberately naive: no candidate masks, cached profiles, matcher helpers, hit edges,
// interval index, or pre-linked tracks. Only the parsed events, clock and whole frames
// are shared. Each result is a canonical multiset member, including source event IDs.
internal sealed class Ma2ReferenceScanner
{
    private readonly Ma2Document _d;
    private readonly int[] _buttons, _all;
    private readonly int _r;
    private readonly Ma2Event[] _slides;
    private readonly List<Branch> _tracks = [];
    private sealed record Branch(Ma2Event[] Parts, int Branches, int? Star);
    private sealed record Run(int Start, int End, int Dir, Landing Landing = Landing.Exact);
    private sealed record Part(long Start, long End, int[] Frames, int Dir = 0, Landing Landing = Landing.Exact,
        int[]? Extra = null, bool Slide = false, bool Density = false);
    private HitFrame F(int i) => _d.Frames[i];
    private HitFrame B(int p) => F(_buttons[p]);
    private long T(int p) => B(p).AbsTick;
    private int Mask(int p) => B(p).ButtonMask;
    private long Dt(int p) => T(p + 1) - T(p);
    private IEnumerable<Ma2Event> Heads(int i) => _d.Timeline.HeadsAt(F(i));

    internal Ma2ReferenceScanner(Ma2Document d)
    {
        _d = d;
        _r = d.Header.Resolution;
        _all = Enumerable.Range(0, d.Frames.Length).ToArray();
        _buttons = _all.Where(i => F(i).ButtonMask != 0).ToArray();
        _slides = d.Events.Where(e => e.Kind == Ma2EventKind.Slide).ToArray();
        var parents = new Dictionary<int, Ma2Event>();
        foreach (var c in _slides.Where(x => x.IsChain))
        {
            var choices = _slides.Where(e => e.DurationTicks > 0 && e.AbsTick + e.DurationTicks == c.AbsTick &&
                d.Slides[e.PayloadIndex].EndButton == c.Button).ToArray();
            if (choices.Length == 1 && _slides.Count(e => e.IsChain && e.AbsTick == c.AbsTick && e.Button == c.Button) == 1)
                parents.Add(c.EventId, choices[0]);
        }
        var stars = d.Events.Where(e => e.Kind == Ma2EventKind.Star).ToArray();
        foreach (var root in _slides.Where(x => !parents.ContainsKey(x.EventId)))
        {
            var parts = new List<Ma2Event> { root };
            while (parents.ContainsValue(parts[^1])) parts.Add(d.Events[parents.Single(x => x.Value == parts[^1]).Key]);
            var heads = stars.Where(s => !root.IsChain && s.AbsTick == root.AbsTick && s.Button == root.Button).ToArray();
            var count = root.IsChain ? 0 : _slides.Count(x => !x.IsChain && root.AbsTick == x.AbsTick && root.Button == x.Button);
            _tracks.Add(new([.. parts], count, heads.Length == 1 ? heads[0].EventId : null));
        }
    }

    // The two paths independently generate these fields. Include exact edge indices,
    // rhythm-run boundaries and extrema, and all pivots including BPM-only changes.
    internal static string Actual(PatternEvidence e) => $"{e.StartTick}-{e.EndTick}:" +
        string.Join(";", e.Geometry.Select(g => $"{g.StartTick}/{g.EndTick}/{g.Direction}/{g.Landing}/{string.Join(',', g.FrameIndices)}")) +
        "|" + string.Join(',', e.EventIds) + "|" +
        string.Join(";", e.Rhythm.Select(r => $"{r.FirstEdge}/{r.StepCount}/{r.DeltaTicks}/{r.WrittenFraction.Numerator}/{r.WrittenFraction.Denominator}/{r.WrittenBpm:G29}/{r.MinMs:R}/{r.MaxMs:R}")) +
        "|" + string.Join(',', e.Transitions.Select(t => t.PivotTick));

    internal int Count(PatternPreset? preset, int groups) => preset switch
    {
        PatternPreset.TrueBreak => _d.Events.Count(e => e.IsHead && !e.IsTouch && e.IsBreak && !e.IsEx),
        PatternPreset.ExBreak => _d.Events.Count(e => e.IsHead && !e.IsTouch && e.IsBreak && e.IsEx),
        PatternPreset.BreakSlide => _slides.Count(e => e.IsBreak),
        _ => groups
    };

    private string Signature(params Part[] parts) => Signature(false, parts);

    private string Signature(bool continuous, params Part[] parts)
    {
        var ids = new HashSet<int>();
        var rhythm = new List<string>();
        var pivots = new List<long>();
        int offset = 0;
        int previous = -1;
        long dt = -1;
        double ms = -1;
        foreach (var p in parts)
        {
            foreach (var index in p.Frames)
                foreach (var h in Heads(index)) ids.Add(h.EventId);
            if (p.Extra != null) ids.UnionWith(p.Extra);
            if (p.Density) continue;
            int[] frames = continuous && previous >= 0 ? [previous, .. p.Frames] : p.Frames;
            for (int i = 0; i + 1 < frames.Length;)
            {
                int first = i;
                var start = F(frames[i]);
                var length = F(frames[i + 1]).AbsTick - start.AbsTick;
                double min = double.MaxValue, max = double.MinValue;
                while (i + 1 < frames.Length && F(frames[i + 1]).AbsTick - F(frames[i]).AbsTick == length)
                {
                    double real = F(frames[i + 1]).TimeMs - F(frames[i]).TimeMs;
                    if (previous == frames[i] && (dt != length || Math.Abs(real - ms) > 1e-7)) pivots.Add(F(frames[i]).AbsTick);
                    previous = frames[++i];
                    dt = length;
                    ms = real;
                    min = Math.Min(min, ms);
                    max = Math.Max(max, ms);
                }
                long a = length, b = _r;
                while (b != 0) (a, b) = (b, a % b);
                rhythm.Add($"{offset}/{i - first}/{length}/{length / a}/{_r / a}/{_d.Clock.BpmAt(start.AbsTick):G29}/{min:R}/{max:R}");
                offset += i - first;
            }
        }
        if (!parts.Any(p => p.Slide))
            foreach (var t in _tracks)
                if (t.Star is int id && ids.Contains(id)) ids.Add(t.Parts[0].EventId);
        return $"{parts.Min(p => p.Start)}-{parts.Max(p => p.End)}:" +
            string.Join(";", parts.Select(p => $"{p.Start}/{p.End}/{p.Dir}/{p.Landing}/{string.Join(',', p.Frames)}")) +
            "|" + string.Join(',', ids.Order()) + "|" + string.Join(';', rhythm) + "|" + string.Join(',', pivots);
    }

    private Part Slice(int[] view, int i, int j) => new(F(view[i]).AbsTick, F(view[j]).AbsTick, view[i..(j + 1)]);
    private Part PartOf(Run r) => new(T(r.Start), T(r.End), _buttons[r.Start..(r.End + 1)], r.Dir, r.Landing);

    private static int Shift(int mask, int by)
    {
        int shifted = 0;
        for (int key = 0; key < 8; key++)
            if ((mask & 1 << key) != 0) shifted |= 1 << ((key + by + 8) % 8);
        return shifted;
    }

    private Landing? LandingAt(int i, int direction)
    {
        var left = Shift(Mask(i), direction);
        var right = Mask(i + 1);
        if (left == right) return Landing.Exact;
        if ((left | right) == right) return Landing.Expand;
        if ((left | right) == left) return Landing.Contract;
        return null;
    }

    private IEnumerable<Run> Sweeps()
    {
        foreach (var dir in new[] { 1, -1 })
        for (int i = 0; i + 3 < _buttons.Length; i++)
        {
            if (i > 0 && Dt(i - 1) <= _r / 8 && Shift(Mask(i - 1), dir) == Mask(i)) continue;
            int j = i;
            while (j + 1 < _buttons.Length && Dt(j) <= _r / 8 && Shift(Mask(j), dir) == Mask(j + 1)) j++;
            if (j >= i + 3) yield return new(i, j, dir);
        }
    }

    private IEnumerable<Run> Lanes()
    {
        for (int i = 0; i + 8 < _buttons.Length; i++)
        for (int key = 0; key < 8; key++)
        {
            if ((Mask(i) & 1 << key) == 0) continue;
            foreach (int d in new[] { 1, -1 })
            {
                bool Present(int pos) => (Mask(pos) & 1 << ((key + d * (pos - i)) & 7)) != 0;
                if (i > 0 && Present(i - 1) && Dt(i - 1) <= _r / 8) continue;
                int j = i;
                while (j + 1 < _buttons.Length && Dt(j) <= _r / 8 && Present(j + 1)) j++;
                if (j - i >= 8) yield return new(i, j, d, Landing.Lane);
            }
        }
    }

    private IEnumerable<string> Spins()
    {
        var sweeps = Sweeps().OrderBy(x => x.Start).ToList();
        var used = new List<Run>();
        var ranges = new List<Run>();
        foreach (var run in sweeps)
        {
            if (used.Contains(run)) continue;
            int a = run.Start, b = run.End;
            if (b - a >= 9 && a >= 3 && Mask(a - 3) == Mask(a - 1) && Mask(a - 2) == Mask(a) &&
                Mask(a - 1) == Mask(a + 1) && _d.Clock.Position(T(a + 1)).BeatOffset.Numerator == 0 &&
                Dt(a) != Dt(a + 1)) a++;
            Landing? change = b + 1 < _buttons.Length && Dt(b) <= _r / 4 ? LandingAt(b, run.Dir) : null;
            var next = change == null ? null : sweeps.Find(s => s.Dir == run.Dir && s.Start == b + 1);
            bool share = change is Landing.Expand or Landing.Contract && Dt(b) <= _r / 8 &&
                !(next != null && b - a >= 8 && Dt(b - 1) != Dt(b) && Dt(b) == Dt(b + 1));
            var body = new Run(a, b + (share ? 1 : 0), run.Dir, share ? change!.Value : Landing.Exact);
            if (body.End - a >= 8 && next != null)
            {
                used.Add(next);
                ranges.Add(run with { End = next.End });
                yield return Signature(!share && Dt(b) <= _r / 8, PartOf(body), PartOf(next));
            }
            else if (body.End - a >= 8 || Enumerable.Range(a + 1, body.End - a - 1).Any(i =>
                Dt(i - 1) != Dt(i) || Math.Abs((B(i).TimeMs - B(i - 1).TimeMs) - (B(i + 1).TimeMs - B(i).TimeMs)) > 1e-7))
            {
                ranges.Add(body with { Start = run.Start });
                yield return Signature(PartOf(body));
            }
        }
        foreach (var lane in Lanes())
            if (!ranges.Any(r => r.Dir == lane.Dir && r.Start <= lane.Start && r.End >= lane.End))
                yield return Signature(PartOf(lane));
    }

    private IEnumerable<string> Shared()
    {
        for (int pivot = 8; pivot + 4 < _buttons.Length; pivot++)
        foreach (int dir in new[] { 1, -1 })
        {
            if (B(pivot).DistinctButtonCount != 2 || LandingAt(pivot - 1, dir) != Landing.Expand) continue;
            bool ok = true;
            for (int k = pivot - 8; k < pivot + 4; k++)
                if (Dt(k) * (k < pivot ? 32 : 16) != _r || B(k).DistinctButtonCount != (k < pivot ? 1 : 2) ||
                    k != pivot - 1 && Shift(Mask(k), dir) != Mask(k + 1)) ok = false;
            if (ok) yield return Signature(PartOf(new(pivot - 8, pivot, dir, Landing.Expand)), PartOf(new(pivot, pivot + 4, dir)));
        }
    }

    private IEnumerable<string> Accelerate()
    {
        foreach (var run in Sweeps().Where(x => B(x.Start).DistinctButtonCount == 2))
        for (int pivot = run.Start + 1; pivot < run.End; pivot++)
        {
            int i = pivot, j = pivot;
            while (i > run.Start && Dt(i - 1) * 16 == _r) i--;
            while (j < run.End && Dt(j) * 24 == _r) j++;
            if (i < pivot && j > pivot && j - i >= 4) yield return Signature(PartOf(new(i, j, run.Dir)));
        }
    }

    private IEnumerable<string> Repeats(PatternPreset preset)
    {
        int period = preset == PatternPreset.Jack ? 1 : 2;
        for (int i = 0; i + period + 1 < _buttons.Length; i++)
        {
            if (period == 2 && Mask(i) == Mask(i + 1)) continue;
            if (i > 0 && Dt(i - 1) <= _r / 8 && Mask(i - 1) == Mask(i + period - 1)) continue;
            int j = i;
            while (j + 1 < _buttons.Length && Dt(j) <= _r / 8 && Mask(j + 1) == Mask(i + (j + 1 - i) % period)) j++;
            if (j - i >= period + 1) yield return Signature(Slice(_buttons, i, j));
        }
    }

    private IEnumerable<string> Anchors()
    {
        var spans = new HashSet<(int, int)>();
        for (int i = 0; i + 2 < _buttons.Length; i++)
        for (int key = 1; key <= 128; key *= 2)
        {
            bool Held(int p) => (Mask(p) & key) != 0;
            if (!Held(i)) continue;
            bool constant = Held(i + 1);
            if (constant && i > 0 && Held(i - 1) && Dt(i - 1) <= _r / 8) continue;
            if (!constant && i > 1 && Held(i - 2) && !Held(i - 1) && Dt(i - 2) <= _r / 8 && Dt(i - 1) <= _r / 8) continue;
            int j = i;
            bool varied = false;
            while (j + 1 < _buttons.Length && Dt(j) <= _r / 8 && Held(j + 1) == (constant || (j + 1 - i) % 2 == 0))
                varied |= Mask(++j) != Mask(i);
            if (varied && j >= i + 2 && spans.Add((i, j))) yield return Signature(Slice(_buttons, i, j));
        }
    }

    private IEnumerable<string> Fans()
    {
        for (int i = 0; i + 2 < _buttons.Length; i++)
        {
            if (B(i).DistinctButtonCount != 1) continue;
            int n = 0;
            for (int k = 1; k <= 4 && i + k < _buttons.Length; k++)
            {
                if (Dt(i + k - 1) > _r / 8 || Mask(i + k) != (Shift(Mask(i), k) | Shift(Mask(i), -k))) break;
                n = k;
            }
            if (n >= 2) yield return Signature(Slice(_buttons, i, i + n));
        }
    }

    private IEnumerable<string> Streams(PatternPreset? preset)
    {
        var view = preset is PatternPreset.Stream or PatternPreset.ChordStream ? _buttons : _all;
        int min = preset switch { PatternPreset.HighDiv => 1, PatternPreset.Stream => 3, _ => 2 };
        for (int i = 0; i + min < view.Length; i++)
        {
            if (!Edge(i)) continue;
            int j = i + 1;
            while (j + 1 < view.Length && Edge(j)) j++;
            if (j - i >= min) yield return Signature(Slice(view, i, j));
            i = j - 1;
        }

        bool Edge(int i)
        {
            var a = F(view[i]);
            var b = F(view[i + 1]);
            long dt = b.AbsTick - a.AbsTick;
            if (dt > _r / 8) return false;
            if (preset == PatternPreset.HighDiv) return dt * 24 <= _r;
            if (preset == PatternPreset.Stream) return true;
            if (preset == PatternPreset.ChordStream) return a.DistinctButtonCount >= 2 && b.DistinctButtonCount >= 2;
            if ((a.TouchMask | b.TouchMask) == 0) return false;
            if (preset == PatternPreset.TouchRun) return true;
            if (dt * 96 != _r || _d.Clock.BpmAt(a.AbsTick) > 110 || _d.Clock.BpmAt(b.AbsTick) > 110) return false;
            var from = Heads(view[i]).Select(_d.KeyName).Distinct().ToArray();
            var to = Heads(view[i + 1]).Select(_d.KeyName).Distinct().ToArray();
            if (from.Length != 1 || to.Length != 1) return false;
            var outer = Ma2SlideGeometry.Polar(from[0]);
            var inner = Ma2SlideGeometry.Polar(to[0]);
            return outer.Radius - inner.Radius > 1e-8 && (inner.Radius == 0 ||
                Math.Acos(Math.Clamp(Math.Cos(outer.Angle - inner.Angle), -1, 1)) <= Math.PI / 4 + 1e-8);
        }
    }

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<Ma2SlideSegmentSpec, HashSet<string>> Paths = new();

    private IEnumerable<string> Slides(string name, PatternPreset? preset)
    {
        foreach (var track in _tracks)
        for (int i = 0; i < track.Parts.Length; i++)
        {
            var e = track.Parts[i];
            var p = _d.Slides[e.PayloadIndex];
            var alternatives = Array.Empty<Ma2Event>();
            if (name == "branch" && e.IsBreak && track.Branches >= 2 && i == 0)
            {
                var end = track.Parts[^1];
                var at = end.AbsTick + end.DurationTicks;
                var button = _d.Slides[end.PayloadIndex].EndButton;
                var arrivals = _slides.Where(x => x.DurationTicks > 0 && x.AbsTick + x.DurationTicks == at &&
                    _d.Slides[x.PayloadIndex].EndButton == button).ToArray();
                var departures = _slides.Where(x => x.IsChain && x.AbsTick == at && x.Button == button).ToArray();
                if (arrivals.Length > 1 && arrivals.Length == departures.Length &&
                    departures.Select(x => x.DurationTicks).Distinct().Count() == 1)
                    alternatives = departures;
            }
            bool keep = preset switch
            {
                PatternPreset.Wifi => p.Shape == "SF_",
                PatternPreset.Thunder => p.Shape is "SSL" or "SSR",
                PatternPreset.ChainSlide => i == 0 && (e.IsChain || track.Parts.Length > 1),
                PatternPreset.CustomWait => !e.IsChain && 4L * p.WaitTicks != _r,
                PatternPreset.Slide16_1 => p.ShootTicks * 16L == _r,
                PatternPreset.FastSlide => _d.Clock.TickToMs(e.AbsTick + e.DurationTicks) -
                    _d.Clock.TickToMs(e.AbsTick + p.WaitTicks) < 100 - 1e-7,
                PatternPreset.AntiRub => i == 0 && p.WaitTicks > 0,
                PatternPreset.BreakSlide => e.IsBreak,
                _ when name == "interleave" => p.ShootTicks == 24,
                _ when name == "branch" => i == 0 && e.IsBreak && track.Branches >= 2 &&
                    (track.Parts.Length > 1 || alternatives.Length > 0),
                _ => throw new ArgumentOutOfRangeException(nameof(name))
            };
            if (!keep) continue;
            var during = _all.Where(k => F(k).AbsTick > e.AbsTick && F(k).AbsTick < e.AbsTick + p.WaitTicks).ToArray();
            if (preset == PatternPreset.AntiRub)
            {
                if (during.Length == 0) continue;
                int? mid = p.Shape switch { "SLL" => (e.Button + 5) % 8 + 1, "SLR" => (e.Button + 1) % 8 + 1, _ => null };
                var sensors = Paths.GetOrAdd(new(e.Button, p.EndButton, p.Shape, mid), static spec =>
                    Ma2SlideGeometry.DerivePaths(spec).SelectMany(path => path.SensorOrder.Take(3)).ToHashSet());
                if (!during.SelectMany(Heads).Any(h => sensors.Contains(h.IsTouch ? _d.KeyName(h) : "A" + h.Button))) continue;
            }
            var events = (i == 0 ? track.Parts : new[] { e }).Select(x => x.EventId).ToList();
            if (track.Star is { } id) events.Add(id);
            events.AddRange(during.SelectMany(Heads).Select(h => h.EventId));
            var last = i == 0 ? track.Parts[^1] : e;
            if (alternatives.Length > 0)
            {
                events.AddRange(alternatives.Select(x => x.EventId));
                last = alternatives[0];
            }
            var part = new Part(e.AbsTick, last.AbsTick + last.DurationTicks, _all.Where(k => F(k).AbsTick == e.AbsTick).ToArray(),
                Extra: [.. events], Slide: true);
            if (name == "interleave")
            {
                foreach (int k in during.Where(k => F(k).ButtonMask != 0))
                    yield return Signature(part, Slice(_all, k, k));
            }
            else yield return Signature(part);
        }
    }

    private IEnumerable<string> Other(PatternPreset preset)
    {
        switch (preset)
        {
            case PatternPreset.MeterChange:
                for (var i = 1; i < _d.Clock.EffectiveMeters.Length; i++)
                {
                    var p = _d.Clock.EffectiveMeters[i];
                    if (p.Value != _d.Clock.EffectiveMeters[i - 1].Value)
                        yield return Signature(new Part(p.AbsTick, p.AbsTick, [], Extra: [.. p.EventIds]));
                }
                break;
            case PatternPreset.BpmChange:
                for (var i = 1; i < _d.Clock.EffectiveBpms.Length; i++)
                {
                    var p = _d.Clock.EffectiveBpms[i];
                    if (p.Value != _d.Clock.EffectiveBpms[i - 1].Value)
                        yield return Signature(new Part(p.AbsTick, p.AbsTick, [], Extra: [.. p.EventIds]));
                }
                break;
            case PatternPreset.HoldLock:
                foreach (var h in _d.Events.Where(e => e.Kind is Ma2EventKind.Hold or Ma2EventKind.TouchHold))
                {
                    var i = Array.FindIndex(_all, k => F(k).AbsTick == h.AbsTick);
                    if (i + 1 < _all.Length && F(i + 1).AbsTick < h.AbsTick + h.DurationTicks)
                        yield return Signature(new Part(h.AbsTick, h.AbsTick + h.DurationTicks, [i]));
                }
                break;
            case PatternPreset.TrueBreak or PatternPreset.ExBreak:
                foreach (int i in _all)
                    if (Heads(i).Any(e => e.IsBreak && !e.IsTouch && e.IsEx == (preset == PatternPreset.ExBreak)))
                        yield return Signature(Slice(_all, i, i));
                break;
            case PatternPreset.FakeBreakRatio:
                if (_d.Events.Any(e => e.IsBreak && !e.IsTouch))
                    yield return Signature(new Part(0, _d.LastTick, [], Extra: [.. _d.Events.Where(e => e.IsBreak).Select(e => e.EventId)]));
                break;
            case PatternPreset.Peak or PatternPreset.Ending:
                int best = 0, start = 0, end = 0;
                foreach (var i in _all)
                {
                    if (preset == PatternPreset.Ending && F(i).TimeMs < F(_all[^1]).TimeMs * .8) continue;
                    int j = i, total = 0;
                    while (j < _all.Length && F(j).TimeMs < F(i).TimeMs + 1000) total += F(j++).HeadCount;
                    if (total > best) (best, start, end) = (total, i, j - 1);
                }
                if (best > 0) yield return Signature(Slice(_all, start, end) with { Density = true });
                break;
            default: throw new ArgumentOutOfRangeException(nameof(preset));
        }
    }

    internal IEnumerable<string> Scan(string name, PatternPreset? preset) => preset switch
    {
        PatternPreset.SpinFamily => Spins(),
        PatternPreset.Rotation => Lanes().Select(x => Signature(PartOf(x))),
        PatternPreset.Sweep => Sweeps().Select(x => Signature(PartOf(x))),
        PatternPreset.Trill or PatternPreset.Jack => Repeats(preset.Value),
        PatternPreset.Anchor => Anchors(),
        PatternPreset.Fan => Fans(),
        PatternPreset.Stream or PatternPreset.ChordStream or PatternPreset.HighDiv or PatternPreset.TouchRun => Streams(preset),
        PatternPreset.Wifi or PatternPreset.Thunder or PatternPreset.CustomWait or PatternPreset.ChainSlide or
            PatternPreset.Slide16_1 or PatternPreset.FastSlide or PatternPreset.AntiRub or PatternPreset.BreakSlide => Slides(name, preset),
        null when name == "shared" => Shared(),
        null when name == "accelerate" => Accelerate(),
        null when name == "inward" => Streams(null),
        null when name is "branch" or "interleave" => Slides(name, null),
        _ => Other(preset!.Value)
    };
}
