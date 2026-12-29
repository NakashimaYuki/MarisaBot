using System.Text.Json;
using System.Text.Json.Serialization;

namespace Marisa.Plugin.Shared.MaiMaiDx;

public enum PatternPreset
{
    SpinFamily, Rotation, Sweep, Trill, Jack, Anchor, Stream, ChordStream, HoldLock, Fan, TouchRun,
    Wifi, Thunder, ChainSlide, CustomWait, Slide16_1, FastSlide, AntiRub, BpmChange, MeterChange,
    HighDiv, Peak, Ending, TrueBreak, ExBreak, BreakSlide, FakeBreakRatio
}
public enum PatternOp { Rotate, Fan, Sequence, Stream, Trill, Jack, Anchor, Frame, Hold, Slide, TouchRun, Bpm, Meter, Density, BreakRatio }
public enum PatternLink { SameChart, Shared, Next, Within, Overlap, DuringWait, DuringShoot, Without }
public enum PatternChannel { Buttons, Touch, All }
public enum PatternDir { Cw, Ccw, Same, Opposite }
public enum Landing { Exact, Expand, Contract, Lane }
public enum SpeedAxis { Ticks, Ms }
public enum SpeedMode { Up, Down, Change, Even, Mixed }
public enum PatternPhase { OffStart, OffChange, OnStart, NonFull }
public enum PatternFlag
{
    Tap, Star, Break, Ex, Plain, Hold, Touch, TouchHold, Firework, Chain, HeadBreak, BodyBreak,
    SameKey, PathCross, Inward, Each, CustomWait, Branch, HoldLock, HighDiv, TrueBreak, ExBreak
}
public enum NumericField
{
    Dt, Ms, Steps, Width, Heads, GapTicks, GapMs, Bpm, WaitTicks, WaitMs, ShootTicks, ShootMs,
    HoldTicks, HoldMs, Branches, ChainDepth, Concurrent, Density, Ratio
}
public enum Comparison { Eq, Lt, Le, Gt, Ge }

public sealed record NumericTest([property: JsonRequired] NumericField Field, [property: JsonRequired] Comparison Cmp,
    [property: JsonRequired] double Value)
{
    public bool Accept(double actual)
    {
        var equal = Math.Abs(actual - Value) < 1e-7;
        return Cmp switch
        {
            Comparison.Eq => equal, Comparison.Lt => !equal && actual < Value, Comparison.Le => equal || actual < Value,
            Comparison.Gt => !equal && actual > Value, Comparison.Ge => equal || actual > Value, _ => false
        };
    }
}

public sealed record PatternStep(
    [property: JsonRequired] PatternOp Op, int Branch = 1, PatternLink? Link = null, PatternChannel? Channel = null,
    PatternDir? Dir = null, int? Width = null, Landing? Landing = null, int? MinSteps = null, int? MaxDt = null,
    SpeedAxis? Axis = null, SpeedMode? Speed = null, PatternPhase? Phase = null, int[]? Divs = null, int[]? Reps = null,
    string[]? Groups = null, string? Shape = null, PatternFlag[]? Flags = null, NumericTest[]? Tests = null,
    int Stride = 1)
{
    internal bool Has(PatternFlag flag) => Flags?.Contains(flag) == true;
    internal bool Movement => Op is PatternOp.Rotate or PatternOp.Fan or PatternOp.Sequence or PatternOp.Stream
        or PatternOp.Trill or PatternOp.Jack or PatternOp.Anchor or PatternOp.TouchRun;

    internal PatternChannel Source => Channel ?? Op switch
    {
        PatternOp.TouchRun => PatternChannel.Touch,
        PatternOp.Frame or PatternOp.Sequence or PatternOp.Hold or PatternOp.Density => PatternChannel.All,
        _ => PatternChannel.Buttons
    };
}

public sealed record Ma2PatternPlan(PatternPreset? Preset = null, PatternStep[]? Where = null)
{
    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.SnakeCaseLower, allowIntegerValues: false) }
    };

    public string Version => Preset switch
    {
        null => "where@1", PatternPreset.Slide16_1 => "slide_16_1@1",
        _ => JsonNamingPolicy.SnakeCaseLower.ConvertName(Preset.ToString()!) + "@1"
    };

    internal string Identity => JsonSerializer.Serialize(this, Json);

    public static bool TryParse(string json, out Ma2PatternPlan? plan, out string[] errors)
    {
        plan = null;
        try
        {
            using var input = JsonDocument.Parse(json);
            var root = input.RootElement;
            if (root.ValueKind != JsonValueKind.Object || root.EnumerateObject().Count() != 1)
                throw new JsonException("Exactly one of preset or where is required");
            plan = root.TryGetProperty("preset", out var value) && value.GetString() == "slide_16_1"
                ? new(PatternPreset.Slide16_1) : JsonSerializer.Deserialize<Ma2PatternPlan>(json, Json);
            errors = plan?.Validate() ?? ["empty plan"];
            if (errors.Length == 0) return true;
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
            errors = [ex.Message];
        }
        plan = null;
        return false;
    }

    internal const int MaxCandidates = 16384;
    internal const int MaxCombinations = 262144;
    internal const int MaxEvidence = 4096;
    internal const int MaxReferences = 262144;
    public const string ComplexityLimit = "Pattern complexity limit exceeded";
    [JsonIgnore] public bool CountsNotes => Preset is PatternPreset.TrueBreak or PatternPreset.ExBreak or PatternPreset.BreakSlide;

    public string[] Validate()
    {
        if ((Preset != null) == (Where != null)) return ["Specify exactly one of preset or where"];
        if (Preset is { } preset) return Enum.IsDefined(preset) ? [] : ["Unknown preset"];
        if (Where is not { Length: >= 1 and <= 8 }) return ["where requires 1..8 steps"];
        if (Where.Any(s => s?.Tests?.Length > 32 || s?.Flags?.Length > 32 ||
                s?.Reps?.Length > 16 || s?.Reps?.Sum(x => (long)Math.Max(0, x)) > 4096) ||
            Where.Where(s => s?.Link == PatternLink.SameChart).GroupBy(s => s.Branch).Any(g => g.Count() > 2))
            return [ComplexityLimit];
        var errors = new List<string>();
        var last = new Dictionary<int, PatternStep>();
        for (var i = 0; i < Where.Length; i++)
        {
            var step = Where[i];
            if (step is null) { Error("missing step"); continue; }
            var first = !last.TryGetValue(step.Branch, out var prev);
            if (!Enum.IsDefined(step.Op) || !Valid(step.Link) || !Valid(step.Dir) || !Valid(step.Channel) ||
                !Valid(step.Speed) || !Valid(step.Axis) || !Valid(step.Phase) || !Valid(step.Landing)) Error("invalid enum");
            if (step.Branch is < 1 or > 3 || first != (step.Link == null)) Error("invalid branch/link");
            if (step.Width is < 1 or > 8 || step.MinSteps <= 0 || step.MaxDt <= 0 ||
                step.Stride is < 1 or > 7) Error("invalid width, stride or step limit");
            if (step.Op != PatternOp.Rotate && (step.Dir != null || step.Landing != null || step.Stride != 1))
                Error("dir, landing and stride require rotate");
            if (step.Dir is PatternDir.Same or PatternDir.Opposite && prev?.Op != PatternOp.Rotate)
                Error("relative direction requires previous rotation");
            if (step.Link is PatternLink.DuringWait or PatternLink.DuringShoot && prev?.Op != PatternOp.Slide)
                Error("during requires a slide");
            if (step.Link == PatternLink.Within && step.Tests?.Any(t => t?.Field is NumericField.GapMs or NumericField.GapTicks
                && t.Cmp is Comparison.Eq or Comparison.Le or Comparison.Lt) != true) Error("within requires bounded gap");
            if (!step.Movement && (step.Divs != null || step.MinSteps != null || step.MaxDt != null || step.Axis != null ||
                step.Speed != null || step.Phase != null)) Error("rhythm requires movement");
            if (step.Divs is { } d && (d.Length is < 1 or > 16 || d.Any(x => x <= 0))) Error("invalid divs");
            if (step.Reps is { } r && (r.Length != step.Divs?.Length || r.Any(x => x <= 0))) Error("invalid reps");
            if (step.Groups != null && step.Op != PatternOp.Sequence || step.Op == PatternOp.Sequence &&
                (step.Groups is not { Length: >= 1 and <= 64 } || !step.Groups.All(ValidGroup))) Error("invalid sequence groups");
            if (step.Shape != null && (step.Op != PatternOp.Slide || !Ma2SlideGeometry.AllOfficialShapes.Contains(step.Shape)))
                Error("invalid slide shape");
            if (step.Channel == PatternChannel.Touch && (step.Width != null || step.Op is PatternOp.Rotate or PatternOp.Fan))
                Error("touch channel cannot specify outer keys");
            if (step.Width != null && step.Op is PatternOp.Bpm or PatternOp.Meter or PatternOp.BreakRatio)
                Error("width requires a frame");
            if (step.Op == PatternOp.Anchor && step.Channel == PatternChannel.Touch)
                Error("anchor requires buttons");
            if (step.Landing == Landing.Expand && step.Width == 8 || step.Landing == Landing.Contract && step.Width == 1)
                Error("incompatible landing width");
            if (step.Channel == PatternChannel.Buttons && step.Op == PatternOp.TouchRun) Error("touch_run requires touch or all");
            if (step.Channel != null && step.Op is PatternOp.Slide or PatternOp.Bpm or PatternOp.Meter or PatternOp.BreakRatio)
                Error("unsupported channel");
            if (step.Flags is { Length: < 1 or > 16 } || step.Tests is { Length: < 1 or > 8 }) Error("invalid flags/tests size");
            if (step.Has(PatternFlag.Plain) && (step.Has(PatternFlag.Ex) || step.Has(PatternFlag.Break)
                || step.Has(PatternFlag.TrueBreak) || step.Has(PatternFlag.ExBreak))
                || step.Has(PatternFlag.TrueBreak) && (step.Has(PatternFlag.ExBreak) || step.Has(PatternFlag.Ex))
                || step.Flags?.Distinct().Count(f => f is PatternFlag.Tap or PatternFlag.Hold or PatternFlag.Star
                    or PatternFlag.Touch or PatternFlag.TouchHold) > 1) Error("conflicting flags");
            foreach (var flag in step.Flags ?? [])
            {
                var valid = flag switch
                {
                    PatternFlag.Chain or PatternFlag.HeadBreak or PatternFlag.BodyBreak or PatternFlag.CustomWait
                        or PatternFlag.Branch or PatternFlag.SameKey or PatternFlag.PathCross => step.Op == PatternOp.Slide,
                    PatternFlag.HoldLock => step.Op == PatternOp.Hold,
                    PatternFlag.Inward => step.Op == PatternOp.TouchRun,
                    PatternFlag.HighDiv => step.Movement,
                    _ => Enum.IsDefined(flag) && step.Op is not (PatternOp.Bpm or PatternOp.Meter or PatternOp.BreakRatio)
                };
                if (!valid) Error($"invalid flag {flag}");
            }
            foreach (var t in step.Tests ?? [])
            {
                if (t is null || !double.IsFinite(t.Value) || !Enum.IsDefined(t.Cmp)) { Error("invalid test"); continue; }
                var valid = t.Field switch
                {
                    NumericField.Dt or NumericField.Ms or NumericField.Steps => step.Movement,
                    NumericField.GapTicks or NumericField.GapMs => !first,
                    NumericField.WaitTicks or NumericField.WaitMs or NumericField.ShootTicks or NumericField.ShootMs
                        or NumericField.Branches or NumericField.ChainDepth => step.Op == PatternOp.Slide,
                    NumericField.HoldTicks or NumericField.HoldMs => step.Op == PatternOp.Hold,
                    NumericField.Ratio => step.Op == PatternOp.BreakRatio,
                    NumericField.Density => step.Op == PatternOp.Density,
                    NumericField.Width or NumericField.Heads => step.Op is not (PatternOp.Bpm or PatternOp.Meter or PatternOp.BreakRatio),
                    NumericField.Concurrent or NumericField.Bpm => true,
                    _ => false
                };
                if (!valid) Error($"invalid test field {t.Field}");
            }
            if (step.Link != PatternLink.Without) last[step.Branch] = step;

            void Error(string error) => errors.Add($"where[{i}] {error}");
        }
        return [.. errors];

        static bool Valid<T>(T? value) where T : struct, Enum => !value.HasValue || Enum.IsDefined(value.Value);
        static bool ValidGroup(string? group) => !string.IsNullOrEmpty(group) && group.Split('+').All(
            k => k is "C" or [>= '1' and <= '8'] or ['A' or 'B' or 'D' or 'E', >= '1' and <= '8']);
    }

    internal PatternStep[] Steps(int resolution) => Preset switch
    {
        null => Where!,
        PatternPreset.Rotation => [new(PatternOp.Rotate, MinSteps: 8, Landing: Landing.Lane)],
        PatternPreset.Sweep => [new(PatternOp.Rotate, MinSteps: 3)],
        PatternPreset.Trill => [new(PatternOp.Trill, MinSteps: 3)],
        PatternPreset.Jack => [new(PatternOp.Jack, MinSteps: 2)],
        PatternPreset.Anchor => [new(PatternOp.Anchor, MinSteps: 2)],
        PatternPreset.Stream => [new(PatternOp.Stream, MinSteps: 3)],
        PatternPreset.ChordStream => [new(PatternOp.Stream, MinSteps: 2, Tests: [new(NumericField.Width, Comparison.Ge, 2)])],
        PatternPreset.HoldLock => [new(PatternOp.Hold, Flags: [PatternFlag.HoldLock])],
        PatternPreset.Fan => [new(PatternOp.Fan, MinSteps: 2)],
        PatternPreset.TouchRun => [new(PatternOp.TouchRun, Channel: PatternChannel.All, MinSteps: 2)],
        PatternPreset.Wifi => [new(PatternOp.Slide, Shape: "SF_")],
        PatternPreset.Thunder => [new(PatternOp.Slide, Shape: "SSL"), new(PatternOp.Slide, 2, Shape: "SSR")],
        PatternPreset.ChainSlide => [new(PatternOp.Slide, Flags: [PatternFlag.Chain])],
        PatternPreset.CustomWait => [new(PatternOp.Slide, Flags: [PatternFlag.CustomWait])],
        PatternPreset.Slide16_1 => [new(PatternOp.Slide, Tests: [new(NumericField.ShootTicks, Comparison.Eq, resolution / 16d)])],
        PatternPreset.FastSlide => [new(PatternOp.Slide, Tests: [new(NumericField.ShootMs, Comparison.Lt, 100)])],
        PatternPreset.AntiRub => [new(PatternOp.Slide, Flags: [PatternFlag.SameKey]), new(PatternOp.Slide, 2, Flags: [PatternFlag.PathCross])],
        PatternPreset.BpmChange => [new(PatternOp.Bpm)],
        PatternPreset.MeterChange => [new(PatternOp.Meter)],
        PatternPreset.HighDiv => [new(PatternOp.Stream, Channel: PatternChannel.All, Flags: [PatternFlag.HighDiv])],
        PatternPreset.Peak or PatternPreset.Ending => [new(PatternOp.Density)],
        PatternPreset.TrueBreak => [new(PatternOp.Frame, Flags: [PatternFlag.TrueBreak])],
        PatternPreset.ExBreak => [new(PatternOp.Frame, Flags: [PatternFlag.ExBreak])],
        PatternPreset.BreakSlide => [new(PatternOp.Slide, Flags: [PatternFlag.BodyBreak])],
        PatternPreset.FakeBreakRatio => [new(PatternOp.BreakRatio)],
        _ => throw new InvalidOperationException("Composite preset")
    };
}
