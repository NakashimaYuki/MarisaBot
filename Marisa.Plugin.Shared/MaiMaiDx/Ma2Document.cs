using System.Collections.Immutable;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace Marisa.Plugin.Shared.MaiMaiDx;

public enum BuddySide : byte { Solo, Left, Right }
public readonly record struct ChartKey(long SongId, int DiffIdx, BuddySide Side, string RelativeFile);

[Flags]
public enum Ma2Domain { None = 0, Heads = 1, Slides = 2, Tempo = 4, Meter = 8, All = 15 }
public sealed record ChartDiagnostic(string Code, int SourceLine, string Detail, Ma2Domain Affects = Ma2Domain.None);

public enum Ma2EventKind : byte { Tap, Hold, Star, Touch, TouchHold, Slide, Bpm, Meter, Clock, Effect, Unknown }
[Flags]
public enum Ma2EventFlags : byte { None = 0, Break = 1, Ex = 2, Chain = 4, Firework = 8 }

// Position is zero-based, as written. Player-facing keys are one-based.
public readonly record struct Ma2Event(int EventId, int SourceLine, long AbsTick, int RawBar, int RawTick,
    Ma2EventKind Kind, byte Position, Ma2EventFlags Flags, int DurationTicks, int PayloadIndex)
{
    public int Button => Position + 1;
    public bool IsHead => Kind <= Ma2EventKind.TouchHold;
    public bool IsTouch => Kind is Ma2EventKind.Touch or Ma2EventKind.TouchHold;
    public bool IsBreak => Flags.HasFlag(Ma2EventFlags.Break);
    public bool IsEx => Flags.HasFlag(Ma2EventFlags.Ex);
    public bool IsChain => Flags.HasFlag(Ma2EventFlags.Chain);
}

public readonly record struct SlidePayload(string Shape, int EndButton, int WaitTicks, int ShootTicks);
public readonly record struct TouchPayload(string Group, string Sensor, bool Firework, string? Size)
{
    public ulong Mask => Group == "C" ? 1UL : 1UL << (8 * "ABDE".IndexOf(Group, StringComparison.Ordinal) + Sensor[1] - '0');
}
public sealed record ExtPayload(int SourceLine, string Opcode, ImmutableArray<string> Values);
public sealed record Ma2Header(string? Version, int Resolution, decimal DefaultBpm, MeterSignature DefaultMeter,
    int? ClockDefinition, string? GeneratedBy, ImmutableArray<ExtPayload> Fields, ImmutableDictionary<string, long> Statistics);

public sealed class Ma2Document
{
    public ChartKey Key { get; }
    public string SourceHash { get; }
    public Ma2Header Header { get; }
    public ImmutableArray<Ma2Event> Events { get; }
    public ImmutableArray<SlidePayload> Slides { get; }
    public ImmutableArray<TouchPayload> Touches { get; }
    public ImmutableArray<ExtPayload> Extensions { get; }
    public ImmutableArray<ChartDiagnostic> Diagnostics { get; }
    public bool IsUsable => !Diagnostics.Any(d => d.Affects == Ma2Domain.All);
    public Ma2Timeline Timeline { get; }
    public Ma2ClockTimeline Clock => Timeline.Clock;
    public ImmutableArray<HitFrame> Frames => Timeline.Frames;
    public Ma2Tracks Tracks { get; }
    public long LastTick { get; }

    public static Ma2Document Parse(string text, ChartKey key = default) =>
        new(text, key, SHA256.HashData(Encoding.UTF8.GetBytes(text)));

    internal static Ma2Document Read(string path, ChartKey key) => FromBytes(File.ReadAllBytes(path), key);

    internal static Ma2Document FromBytes(byte[] bytes, ChartKey key)
    {
        var hash = SHA256.HashData(bytes);
        try { return new(new UTF8Encoding(false, true).GetString(bytes), key, hash); }
        catch (DecoderFallbackException) { return new("", key, hash, invalidEncoding: true); }
    }

    // Rehydrate a checked binary block without reparsing MA2 or re-linking slide branches.
    internal Ma2Document(ChartKey key, string hash, Ma2Header header, ImmutableArray<Ma2Event> events,
        ImmutableArray<SlidePayload> slides, ImmutableArray<TouchPayload> touches, ImmutableArray<ExtPayload> extensions,
        ImmutableArray<ChartDiagnostic> diagnostics, Ma2Timeline timeline, ImmutableArray<SlideTrack> tracks,
        ImmutableArray<Ma2Interval> intervals)
    {
        Key = key;
        SourceHash = hash;
        Header = header;
        Events = events;
        Slides = slides;
        Touches = touches;
        Extensions = extensions;
        Diagnostics = diagnostics;
        Timeline = timeline;
        Tracks = new(this, tracks, intervals);
        LastTick = events.Select(e => e.AbsTick + e.DurationTicks).DefaultIfEmpty().Max();
    }

    public string KeyName(Ma2Event e) => e.IsTouch ? Touches[e.PayloadIndex].Sensor : e.Button.ToString(CultureInfo.InvariantCulture);

    private Ma2Document(string text, ChartKey key, byte[] hash, bool invalidEncoding = false)
    {
        Key = key;
        SourceHash = Convert.ToHexString(hash).ToLowerInvariant();
        var diagnostics = new List<ChartDiagnostic>();
        var fields = new List<ExtPayload>();
        var stats = new Dictionary<string, long>();
        var events = new List<Ma2Event>();
        var slides = new List<SlidePayload>();
        var touches = new List<TouchPayload>();
        var extensions = new List<ExtPayload>();
        var resolution = 384;
        var bpm = 120m;
        var meter = new MeterSignature(4, 4);
        int? clock = null;
        string? version = null, generator = null;
        using var reader = new StringReader(text.TrimStart('\uFEFF'));
        var lineNumber = 0;
        while (reader.ReadLine() is { } line)
        {
            lineNumber++;
            var a = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (a.Length == 0) continue;
            var op = a[0].ToUpperInvariant();
            var domain = op switch
            {
                "BPM_DEF" or "BPM" => Ma2Domain.Tempo,
                "MET_DEF" or "MET" => Ma2Domain.Meter,
                "CLK_DEF" or "CLK" or "SEF" or "VERSION" or "GENERATED_BY" => Ma2Domain.None,
                _ => Ma2Domain.All
            };
            try
            {
                if (op is "RESOLUTION" or "BPM_DEF" or "MET_DEF" or "CLK_DEF" or "GENERATED_BY" or "VERSION"
                    or "FES_MODE" or "COMPATIBLE_CODE")
                {
                    var field = Extension();
                    if (fields.Any(x => x.Opcode == op && !x.Values.SequenceEqual(field.Values)))
                        diagnostics.Add(new("conflicting_header", lineNumber, op, domain));
                    fields.Add(field);
                    switch (op)
                    {
                        case "RESOLUTION": resolution = Integer(1, 1); break;
                        case "BPM_DEF": bpm = ParseBpm(a[1]); break;
                        case "MET_DEF": meter = MeterSignature.Normalize(Integer(1, 1), Integer(2, 1)); break;
                        case "CLK_DEF": clock = Integer(1); break; // Zero is valid with explicit CLK marks.
                        case "VERSION": version = field.Values.LastOrDefault(); break;
                        case "GENERATED_BY": generator = string.Join(" ", field.Values); break;
                    }
                    continue;
                }
                if (op.StartsWith("T_REC_", StringComparison.Ordinal) || op.StartsWith("T_NUM_", StringComparison.Ordinal) ||
                    op.StartsWith("T_JUDGE_", StringComparison.Ordinal) || op.StartsWith("TTM_", StringComparison.Ordinal))
                {
                    domain = Ma2Domain.None;
                    var value = long.Parse(a[1], CultureInfo.InvariantCulture);
                    if (!stats.TryAdd(op, value) && stats[op] != value)
                        diagnostics.Add(new("conflicting_stat", lineNumber, op));
                    continue;
                }

                var (code, flags) = Decode(op);
                var kind = code switch
                {
                    "TAP" => Ma2EventKind.Tap, "STR" => Ma2EventKind.Star, "HLD" => Ma2EventKind.Hold,
                    "TTP" => Ma2EventKind.Touch, "THO" => Ma2EventKind.TouchHold,
                    "BPM" => Ma2EventKind.Bpm, "MET" => Ma2EventKind.Meter,
                    "CLK" => Ma2EventKind.Clock, "SEF" => Ma2EventKind.Effect,
                    _ when Ma2SlideGeometry.AllOfficialShapes.Contains(code) => Ma2EventKind.Slide,
                    _ => Ma2EventKind.Unknown
                };
                if (kind == Ma2EventKind.Unknown || (kind != Ma2EventKind.Slide && flags.HasFlag(Ma2EventFlags.Chain))
                    || (kind >= Ma2EventKind.Bpm && code != op))
                {
                    extensions.Add(Extension());
                    diagnostics.Add(new("unknown_opcode", lineNumber, op, Ma2Domain.Heads | Ma2Domain.Slides));
                    continue;
                }

                var bar = Integer(1);
                var tick = Integer(2);
                int pos = 0, duration = 0, index = -1;
                if (kind <= Ma2EventKind.Slide) pos = Integer(3, 0, 7);
                if (kind is Ma2EventKind.Hold or Ma2EventKind.TouchHold) duration = Integer(4);
                if (kind is Ma2EventKind.Touch or Ma2EventKind.TouchHold)
                {
                    var i = kind == Ma2EventKind.Touch ? 4 : 5;
                    var group = a[i].ToUpperInvariant();
                    if (group is not ("A" or "B" or "C" or "D" or "E")) throw new FormatException();
                    var firework = Integer(i + 1, 0, 1) == 1;
                    if (firework) flags |= Ma2EventFlags.Firework;
                    index = touches.Count;
                    touches.Add(new(group, group == "C" ? group : group + (pos + 1), firework, a.ElementAtOrDefault(i + 2)));
                }
                else if (kind == Ma2EventKind.Slide)
                {
                    domain = Ma2Domain.Slides;
                    var wait = Integer(4);
                    var shoot = Integer(5);
                    duration = checked(wait + shoot);
                    index = slides.Count;
                    slides.Add(new(code, Integer(6, 0, 7) + 1, wait, shoot));
                }
                else if (kind >= Ma2EventKind.Bpm)
                {
                    if (kind == Ma2EventKind.Bpm) ParseBpm(a[3]);
                    if (kind == Ma2EventKind.Meter) { Integer(3, 1); Integer(4, 1); }
                    if (kind == Ma2EventKind.Effect) Integer(3);
                    index = extensions.Count;
                    extensions.Add(Extension());
                }
                events.Add(new(events.Count, lineNumber, 0, bar, tick, kind, (byte)pos, flags, duration, index));
            }
            catch (Exception ex) when (ex is IndexOutOfRangeException or FormatException or OverflowException)
            {
                extensions.Add(Extension());
                diagnostics.Add(new("invalid_record", lineNumber, op, domain));
            }

            ExtPayload Extension() => new(lineNumber, op, [.. a.Skip(1)]);
            int Integer(int i, int min = 0, int max = int.MaxValue)
            {
                var n = int.Parse(a[i], CultureInfo.InvariantCulture);
                return n >= min && n <= max ? n : throw new FormatException();
            }
        }

        if (invalidEncoding || text.Contains('\uFFFD') || text.Contains('\0'))
            diagnostics.Add(new("invalid_encoding", 0, "UTF-8", Ma2Domain.All));
        if (!events.Any(e => e.IsHead || e.Kind == Ma2EventKind.Slide))
            diagnostics.Add(new("invalid_chart", 0, "No playable events", Ma2Domain.All));
        if (diagnostics.Any(d => d.Code is "invalid_record" or "unknown_opcode") &&
            !diagnostics.Any(d => d.Affects == Ma2Domain.All))
            diagnostics.Add(new("incomplete_chart", 0, "Unreadable source records", Ma2Domain.All));
        if (version == null) diagnostics.Add(new("missing_version", 0, "VERSION"));
        Header = new(version, resolution, bpm, meter, clock, generator, [.. fields], stats.ToImmutableDictionary());
        Events = [.. events.Select(e => e with { AbsTick = checked((long)e.RawBar * resolution + e.RawTick) })];
        Slides = [.. slides];
        Touches = [.. touches];
        Extensions = [.. extensions];
        LastTick = Events.Select(e => e.AbsTick + e.DurationTicks).DefaultIfEmpty().Max();
        Timeline = new(this, diagnostics);
        Tracks = new(this, diagnostics);
        Diagnostics = [.. diagnostics];
    }

    internal static decimal ParseBpm(string s) =>
        decimal.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) && value > 0
            ? value : throw new FormatException();

    private static (string, Ma2EventFlags) Decode(string op)
    {
        const Ma2EventFlags br = Ma2EventFlags.Break, ex = Ma2EventFlags.Ex, cn = Ma2EventFlags.Chain;
        var flags = op.Length == 5 ? op[..2] switch
        {
            "BR" => br, "EX" => ex, "BX" => br | ex, "CN" => cn, "BC" => br | cn, _ => Ma2EventFlags.None
        } : Ma2EventFlags.None;
        if (flags != 0 || op.Length == 5 && op.StartsWith("NM", StringComparison.Ordinal))
        {
            var body = op[2..];
            if (body is not ("SGL" or "SGR" or "SWF")) return (body, flags);
            op = body;
        }
        return op switch
        {
            "BRK" => ("TAP", br), "XTP" => ("TAP", ex), "BXT" => ("TAP", br | ex),
            "XHO" => ("HLD", ex), "BRH" => ("HLD", br), "BXH" => ("HLD", br | ex),
            "BST" => ("STR", br), "XST" => ("STR", ex), "BXS" => ("STR", br | ex),
            "SGL" => ("SLL", flags), "SGR" => ("SLR", flags), "SWF" => ("SF_", flags),
            _ => (op, flags)
        };
    }
}
