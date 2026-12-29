namespace Marisa.Plugin.Shared.MaiMaiDx;

// 4096 transposed bitmaps. Hash collisions can only add candidates. A bit's absence
// is usable as proof only for the same channel, time units and geometry as the plan.
internal sealed class Ma2Postings(int count)
{
    public const int Rows = 4096;
    private const int Touch = 1, Hold = 2, Slide = 3, BreakSlide = 4, Chain = 5, Branch = 6,
        CustomWait = 7, ShortSlide = 8, FastSlide = 9, Bpm = 10, Meter = 11, HighDiv = 12,
        Spin = 13, Lane = 14, Expand = 15, Contract = 16, SameKey = 17, PathCross = 18,
        BranchBreak = 19, Width = 20, Shape = 32, Flag = 64, Exact = 96, ByWidth = 128,
        Fraction = 256, Shoot = 3072, WithButton = 3584;
    private static readonly string[] Shapes = [.. Ma2SlideGeometry.AllOfficialShapes];
    private readonly int _stride = (count + 7) / 8;
    private readonly byte[] _bits = new byte[Rows * ((count + 7) / 8)];

    private bool Has(int row, int i) => (_bits[row * _stride + i / 8] & (1 << (i % 8))) != 0;
    private void Mark(int row, int i) => _bits[row * _stride + i / 8] |= (byte)(1 << (i % 8));

    public void Copy(int i, Ma2Postings old, int ordinal)
    {
        for (var row = 0; row < Rows; row++)
            if (old.Has(row, ordinal)) Mark(row, i);
    }

    public void Save(string path) => File.WriteAllBytes(path, _bits);
    public static Ma2Postings Load(string path, int count)
    {
        var postings = new Ma2Postings(count);
        using var stream = File.OpenRead(path);
        if (stream.Length != postings._bits.Length) throw new InvalidDataException("Invalid postings size");
        stream.ReadExactly(postings._bits);
        return postings;
    }

    private static int Rhythm(PatternChannel channel, Rational dt, int width = 0)
    {
        var hash = unchecked((ulong)dt.Numerator * 0x9e3779b1 + (ulong)dt.Denominator * 0x85ebca77 +
            (uint)channel * 719u + (uint)width * 173u);
        return Fraction + (int)(hash % (Shoot - Fraction));
    }

    public void Index(int i, Ma2Document d)
    {
        var resolution = d.Header.Resolution;
        if (!d.Clock.BpmChanges.IsEmpty) Mark(Bpm, i);
        if (!d.Clock.MeterChanges.IsEmpty) Mark(Meter, i);
        foreach (var e in d.Events)
        {
            if (e.IsTouch) Mark(Touch, i);
            if (e.Kind is Ma2EventKind.Hold or Ma2EventKind.TouchHold) Mark(Hold, i);
            if (e.IsHead && !e.IsTouch && e.IsBreak) Mark(Flag + (int)(e.IsEx ? PatternFlag.ExBreak : PatternFlag.TrueBreak), i);
            if (e.Kind == Ma2EventKind.TouchHold) Mark(Flag + (int)PatternFlag.TouchHold, i);
        }
        foreach (var t in d.Tracks.Slides)
        {
            Mark(Slide, i);
            if (t.BranchCount >= 2) Mark(Branch, i);
            foreach (var s in t.Segments)
            {
                Mark(Shape + Array.IndexOf(Shapes, s.Shape), i);
                if (s.IsBreak) Mark(BreakSlide, i);
                if (s.IsBreak && t.BranchCount >= 2) Mark(BranchBreak, i);
                if (s.IsChain) Mark(Chain, i);
                if (!s.IsChain && s.WaitTicks * 4L != resolution) Mark(CustomWait, i);
                if (s.ShootTicks * 16L == resolution) Mark(ShortSlide, i);
                Mark(Shoot + s.ShootTicks % (WithButton - Shoot), i);
                if (s.ShootMs < 100) Mark(FastSlide, i);
                foreach (var h in d.Tracks.DuringWait(s))
                {
                    if (!h.Head.IsTouch) Mark(WithButton + s.ShootTicks % (Rows - WithButton), i);
                    if (h.SameKey) Mark(SameKey, i);
                    if (h.PathCross) Mark(PathCross, i);
                }
            }
        }

        HitFrame? all = null, touch = null, buttons = null;
        int cw = 0, ccw = 0;
        // Propagate all eight possible starting lanes together (including companions).
        Span<byte> lanes = stackalloc byte[16];
        lanes.Clear();
        foreach (var f in d.Frames)
        {
            if (f.ButtonMask != 0) Mark(Width + f.DistinctButtonCount, i);
            AddRhythm(PatternChannel.All, all, f);
            all = f;
            if (f.TouchMask != 0)
            {
                AddRhythm(PatternChannel.Touch, touch, f);
                touch = f;
            }
            if (f.ButtonMask == 0) continue;
            AddRhythm(PatternChannel.Buttons, buttons, f);
            if (buttons is { } prev)
            {
                var dt = f.AbsTick - prev.AbsTick;
                var near = dt <= resolution / 8;
                cw = Rotation(prev, f, 1, cw, near);
                ccw = Rotation(prev, f, -1, ccw, near);
                for (var j = 7; j >= 0; j--)
                {
                    lanes[j] = Next(j, 1, lanes, prev, f, near);
                    lanes[8 + j] = Next(j, -1, lanes[8..], prev, f, near);
                }
                if ((lanes[7] | lanes[15]) != 0) { Mark(Lane, i); Mark(Spin, i); }
            }
            buttons = f;
        }
        return;

        static byte Next(int j, int dir, Span<byte> masks, HitFrame a, HitFrame b, bool near) =>
            near ? (byte)(Ma2Matcher.Rotate(j == 0 ? a.ButtonMask : masks[j - 1], dir) & b.ButtonMask) : (byte)0;

        void AddRhythm(PatternChannel channel, HitFrame? a, HitFrame b)
        {
            if (a is not { } frame) return;
            var dt = b.AbsTick - frame.AbsTick;
            Mark(Rhythm(channel, new(dt, resolution)), i);
            if (dt <= resolution / 24) Mark(HighDiv, i);
        }

        int Rotation(HitFrame a, HitFrame b, int dir, int run, bool near)
        {
            var predicted = Ma2Matcher.Rotate(a.ButtonMask, dir);
            if (predicted != b.ButtonMask)
            {
                if ((predicted & b.ButtonMask) == predicted) Mark(Expand, i);
                if ((predicted & b.ButtonMask) == b.ButtonMask) Mark(Contract, i);
                return 0;
            }
            var width = a.DistinctButtonCount;
            Mark(Rhythm(PatternChannel.Buttons, new(b.AbsTick - a.AbsTick, resolution), width), i);
            if (!near) return 0;
            var n = Math.Min(8, run + 1);
            Mark(Exact + n, i);
            Mark(ByWidth + width * 9 + n, i);
            if (n >= 3) Mark(Spin, i);
            return n;
        }
    }

    public byte[] Candidates(Ma2PatternPlan plan)
    {
        var union = new byte[_stride];
        if (plan.Preset == PatternPreset.SpinFamily)
        {
            Array.Copy(_bits, Spin * _stride, union, 0, _stride);
            return union;
        }
        // Steps' resolution-dependent numeric literals are never used to prune here.
        foreach (var branch in plan.Steps(1).GroupBy(s => s.Branch))
        {
            var mask = new byte[_stride];
            Array.Fill(mask, byte.MaxValue);
            var chain = branch.ToArray();
            for (var i = 0; i < chain.Length; i++)
            {
                if (chain[i].Link == PatternLink.Without) continue;
                bool needsButton = i + 1 < chain.Length && chain[i + 1] is
                    { Op: PatternOp.Frame, Link: PatternLink.DuringWait, Source: PatternChannel.Buttons };
                foreach (var row in Required(chain[i], plan.Preset, needsButton))
                    for (var b = 0; b < _stride; b++) mask[b] &= _bits[row * _stride + b];
            }
            for (var b = 0; b < _stride; b++) union[b] |= mask[b];
        }
        return union;
    }

    private static IEnumerable<int> Required(PatternStep step, PatternPreset? preset, bool needsButton)
    {
        switch (preset)
        {
            case PatternPreset.Slide16_1: yield return ShortSlide; break;
            case PatternPreset.FastSlide: yield return FastSlide; break;
            case PatternPreset.MeterChange: yield return Meter; break;
            case PatternPreset.BpmChange: yield return Bpm; break;
            case PatternPreset.HighDiv: yield return HighDiv; break;
        }
        if (step.Width is int w) yield return Width + w;
        if (step.Op == PatternOp.TouchRun) yield return Touch;
        if (step.Op == PatternOp.Hold) yield return Hold;
        if (step.Op == PatternOp.Slide) yield return Slide;
        if (step.Has(PatternFlag.Branch) && step.Has(PatternFlag.BodyBreak)) yield return BranchBreak;
        foreach (var test in step.Tests ?? [])
            if (preset == null && test is { Field: NumericField.ShootTicks, Cmp: Comparison.Eq, Value: >= 0 and <= int.MaxValue })
                yield return (needsButton ? WithButton : Shoot) + (int)Math.Round(test.Value) % (WithButton - Shoot);
        if (step.Shape != null) yield return Shape + Array.IndexOf(Shapes, step.Shape);
        foreach (var flag in step.Flags ?? [])
        {
            switch (flag)
            {
                case PatternFlag.Chain: yield return Chain; break;
                case PatternFlag.BodyBreak: yield return BreakSlide; break;
                case PatternFlag.CustomWait: yield return CustomWait; break;
                case PatternFlag.Branch: yield return Branch; break;
                case PatternFlag.SameKey: yield return SameKey; break;
                case PatternFlag.PathCross: yield return PathCross; break;
                case PatternFlag.TrueBreak or PatternFlag.ExBreak or PatternFlag.TouchHold:
                    yield return Flag + (int)flag; break;
            }
        }
        foreach (var division in step.Divs ?? []) yield return Rhythm(step.Source, new(1, division));
        if (step.Op != PatternOp.Rotate || step.Stride != 1 || step.Source != PatternChannel.Buttons) yield break;
        var min = step.MinSteps ?? 1;
        if (step.Landing == Landing.Lane)
        {
            if (min >= 8 && step.MaxDt == null) yield return Lane;
            yield break;
        }
        if (step.Landing is Landing.Expand or Landing.Contract)
        {
            yield return step.Landing == Landing.Expand ? Expand : Contract;
            min--; // final edge changes width, and need not be an exact rotation
        }
        else if (step.Width is int width)
            foreach (var div in step.Divs ?? []) yield return Rhythm(step.Source, new(1, div), width);
        if (min > 0 && step.MaxDt == null)
            yield return (step.Width is int k ? ByWidth + k * 9 : Exact) + Math.Min(8, min);
    }
}
