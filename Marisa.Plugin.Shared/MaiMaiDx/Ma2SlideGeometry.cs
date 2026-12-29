using System.Globalization;
using System.Text;

namespace Marisa.Plugin.Shared.MaiMaiDx;

/// <summary>2D point in SVG coordinate space (+X right, +Y down).</summary>
public readonly record struct Ma2Point(double X, double Y);

/// <summary>Oriented arrow sample along a slide track (AngleDeg: 0 = +X, +90 = +Y).</summary>
public readonly record struct Ma2ArrowSample(double X, double Y, double AngleDeg);

/// <summary>One normalized segment of an official maimai DX slide.</summary>
public sealed record Ma2SlideSegmentSpec(int StartKey, int EndKey, string Shape, int? MidKey = null);

/// <summary>Parsed simai slide track (one star head -> one continuous chain of segments, or one WiFi fan).</summary>
public sealed record Ma2ParsedSlideTrack(
    int StartKey,
    int EndKey,
    IReadOnlyList<Ma2SlideSegmentSpec> Segments,
    bool IsHeadBreak,
    bool IsHeadEx,
    bool IsSlideBreak,
    bool IsWifi,
    string? DurationText,
    string RawNotation);

/// <summary>Render-ready SVG geometry and tangent arrow samples for a slide track.</summary>
public sealed record Ma2SlideRenderTrack(
    int StartKey,
    int EndKey,
    IReadOnlyList<Ma2SlideSegmentSpec> Segments,
    bool IsHeadBreak,
    bool IsHeadEx,
    bool IsSlideBreak,
    bool IsWifi,
    string? DurationText,
    IReadOnlyList<string> SvgPaths,
    string? WifiFanPath,
    IReadOnlyList<Ma2ArrowSample> Arrows,
    Ma2Point LabelAnchor,
    Ma2Point MidPoint,
    double TotalLength);

/// <summary>Smooth quadratic-Bezier hand movement trail between two note positions.</summary>
public sealed record Ma2TrailGeometry(
    string SvgPath,
    Ma2Point Start,
    Ma2Point End,
    Ma2Point ControlPoint,
    double EndAngleDeg,
    double Length);

/// <summary>
///     Official maimai DX dial geometry, Touch sensor coordinates, all 13 official Slide vector paths,
///     fault-tolerant simai slide parser, multi-hit badge offset layout, and hand-trail arc engine.
/// </summary>
public static class Ma2SlideGeometry
{
    public const double DefaultCenterX = 240.0;
    public const double DefaultCenterY = 240.0;
    public const double DefaultRadius = 162.0;

    // Official inner circle ratios relative to judgment ring radius R
    private const double InnerCircleRatio = 0.45;       // p / q (SUL / SUR) centered inner ring
    private const double EccentricOffsetRatio = 0.22;   // pp / qq (SXL / SXR) eccentric center shift
    private const double EccentricRadiusRatio = 0.58;   // pp / qq (SXL / SXR) eccentric circle radius
    private const double EccentricOffsetAngleDeg = 120.0;

    // Touch sensor radial ratios relative to judgment ring radius R
    private const double SensorARatio = 0.84;
    private const double SensorBRatio = 0.45;
    private const double SensorDRatio = 0.84;
    private const double SensorERatio = 0.58;

    private static readonly string[] OfficialShapes =
    [
        "SI_", "SCL", "SCR", "SV_", "SLL", "SLR", "SUL", "SUR", "SXL", "SXR", "SSL", "SSR", "SF_"
    ];

    public static IReadOnlyList<string> AllOfficialShapes => OfficialShapes;

    // Derived in units of the outer ring radius. Sensor order is nearest-centre sampling,
    // not a hardware judgement or a statement about the player's hand.
    public sealed record DerivedPath(int EndButton, double NormalizedLength, IReadOnlyList<Ma2Point> Samples,
        IReadOnlyList<string> SensorOrder)
    {
        public bool Derived => true;
    }

    public static IReadOnlyList<DerivedPath> DerivePaths(Ma2SlideSegmentSpec segment)
    {
        var shape = NormalizeSlideShape(segment.Shape, segment.StartKey, segment.EndKey, segment.MidKey);
        var sensors = GetAllTouchSensors(0, 0, 1);
        if (shape != "SF_") return [Sample(segment)];
        var end = segment.EndKey == segment.StartKey ? NormalizeKey(segment.StartKey + 4) : segment.EndKey;
        return [.. new[] { -1, 0, 1 }.Select(d => Sample(new(segment.StartKey, NormalizeKey(end + d), "SI_")))];

        DerivedPath Sample(Ma2SlideSegmentSpec spec)
        {
            var primitives = BuildSegmentPrimitives(spec, 0, 0, 1);
            var length = primitives.Sum(p => p.Length);
            var steps = Math.Max(1, (int)Math.Ceiling(length * 64));
            var samples = new Ma2Point[steps + 1];
            var order = new List<string>();
            for (var i = 0; i <= steps; i++)
            {
                var point = SampleAlongPrimitives(primitives, length * i / steps).Point;
                samples[i] = point;
                var nearest = sensors.MinBy(s => (s.Point.X - point.X) * (s.Point.X - point.X)
                    + (s.Point.Y - point.Y) * (s.Point.Y - point.Y)).Name;
                if (order.LastOrDefault() != nearest) order.Add(nearest);
            }
            return new(spec.EndKey, length, samples, order);
        }
    }

    public static (double Radius, double Angle) Polar(string key)
    {
        if (!TryGetAnyKeyPoint(key, 0, 0, 1, out var point)) throw new ArgumentException("Unknown key", nameof(key));
        return (Math.Sqrt(point.X * point.X + point.Y * point.Y), Math.Atan2(point.Y, point.X));
    }

    /// <summary>Normalizes any integer button index into 1..8 (cyclic).</summary>
    public static int NormalizeKey(int key)
    {
        var m = (key - 1) % 8;
        return (m < 0 ? m + 8 : m) + 1;
    }

    /// <summary>
    ///     Standard maimai octagonal button angle in degrees (SVG coords: 0° = 3 o'clock, +90° = 6 o'clock).
    ///     Key 1 = -67.5° (top-right), Key 2 = -22.5°, ..., Key 8 = 247.5° / -112.5° (top-left).
    /// </summary>
    public static double GetButtonAngleDeg(int key)
        => -67.5 + (NormalizeKey(key) - 1) * 45.0;

    /// <summary>Exact outer judgment-ring coordinates for button key 1..8.</summary>
    public static Ma2Point GetButtonPoint(int key, double cx = DefaultCenterX, double cy = DefaultCenterY, double r = DefaultRadius)
    {
        var rad = DegToRad(GetButtonAngleDeg(key));
        return new Ma2Point(cx + r * Math.Cos(rad), cy + r * Math.Sin(rad));
    }

    /// <summary>Radial point outside (or inside, if negative extraRadius) button key 1..8.</summary>
    public static Ma2Point GetOuterLabelPoint(
        int key,
        double cx = DefaultCenterX,
        double cy = DefaultCenterY,
        double r = DefaultRadius,
        double extraRadius = 38.0)
    {
        var rad = DegToRad(GetButtonAngleDeg(key));
        var dist = r + extraRadius;
        return new Ma2Point(cx + dist * Math.Cos(rad), cy + dist * Math.Sin(rad));
    }

    /// <summary>
    ///     Resolves official maimai DX Touch sensor coordinates:
    ///     C / C1 / C2 (center), A1..A8 (outer button-aligned), B1..B8 (inner button-aligned),
    ///     D1..D8 (outer between-button, D1 at 12 o'clock), E1..E8 (mid between-button, E1 at 12 o'clock).
    /// </summary>
    public static bool TryGetTouchPoint(
        string? sensor,
        double cx,
        double cy,
        double r,
        out Ma2Point point)
    {
        point = new Ma2Point(cx, cy);
        if (string.IsNullOrWhiteSpace(sensor)) return false;

        var s = sensor.Trim().ToUpperInvariant();
        if (s is "C" or "CF")
        {
            point = new Ma2Point(cx, cy);
            return true;
        }
        if (s == "C1")
        {
            point = new Ma2Point(cx + r * 0.08, cy);
            return true;
        }
        if (s == "C2")
        {
            point = new Ma2Point(cx - r * 0.08, cy);
            return true;
        }

        if (s.Length >= 2 && s[0] is 'A' or 'B' or 'D' or 'E' && s[1] is >= '1' and <= '8')
        {
            var idx = s[1] - '0';
            double angleDeg;
            double ratio;
            switch (s[0])
            {
                case 'A':
                    angleDeg = GetButtonAngleDeg(idx);
                    ratio = SensorARatio;
                    break;
                case 'B':
                    angleDeg = GetButtonAngleDeg(idx);
                    ratio = SensorBRatio;
                    break;
                case 'D':
                    angleDeg = -90.0 + (idx - 1) * 45.0;
                    ratio = SensorDRatio;
                    break;
                default: // 'E'
                    angleDeg = -90.0 + (idx - 1) * 45.0;
                    ratio = SensorERatio;
                    break;
            }

            var rad = DegToRad(angleDeg);
            point = new Ma2Point(cx + r * ratio * Math.Cos(rad), cy + r * ratio * Math.Sin(rad));
            return true;
        }

        return false;
    }

    /// <summary>
    ///     Returns Touch sensor coordinates; gracefully falls back to button 1..8 coordinates if a button string is passed,
    ///     or dial center if unrecognized.
    /// </summary>
    public static Ma2Point GetTouchPoint(
        string? sensor,
        double cx = DefaultCenterX,
        double cy = DefaultCenterY,
        double r = DefaultRadius)
    {
        if (TryGetTouchPoint(sensor, cx, cy, r, out var pt)) return pt;
        if (TryGetAnyKeyPoint(sensor, cx, cy, r, out pt)) return pt;
        return new Ma2Point(cx, cy);
    }

    /// <summary>
    ///     Resolves either a button key ("1".."8", tolerant of suffixes like "3b"/"3x"/"3h")
    ///     or any Touch sensor ("C", "C1", "C2", "A1".."E8").
    /// </summary>
    public static bool TryGetAnyKeyPoint(
        string? keyOrSensor,
        double cx,
        double cy,
        double r,
        out Ma2Point point)
    {
        point = new Ma2Point(cx, cy);
        if (string.IsNullOrWhiteSpace(keyOrSensor)) return false;

        var trimmed = keyOrSensor.Trim();
        if (TryGetTouchPoint(trimmed, cx, cy, r, out point)) return true;

        if (trimmed[0] is >= '1' and <= '8')
        {
            point = GetButtonPoint(trimmed[0] - '0', cx, cy, r);
            return true;
        }

        return false;
    }

    /// <summary>Returns all 33 standard Touch sensor anchor positions (C + A/B/D/E 1..8) for rendering a subtle touch grid.</summary>
    public static IReadOnlyList<(string Name, Ma2Point Point)> GetAllTouchSensors(
        double cx = DefaultCenterX,
        double cy = DefaultCenterY,
        double r = DefaultRadius)
    {
        var list = new List<(string, Ma2Point)>(33)
        {
            ("C", new Ma2Point(cx, cy))
        };

        foreach (var group in new[] { "A", "B", "D", "E" })
        {
            for (var k = 1; k <= 8; k++)
            {
                var name = $"{group}{k}";
                if (TryGetTouchPoint(name, cx, cy, r, out var pt))
                {
                    list.Add((name, pt));
                }
            }
        }

        return list;
    }

    /// <summary>
    ///     Maps any official .ma2 slide opcode (with or without NM/BR/CN prefix), simai slide symbol,
    ///     or readable alias into one of the 13 official .ma2 shape codes:
    ///     SI_, SCL, SCR, SV_, SLL, SLR, SUL, SUR, SXL, SXR, SSL, SSR, SF_.
    ///     Strictly applies the simai button-zone rule for '&lt;' / '&gt;' and shortest-arc rule for '^'.
    /// </summary>
    public static string NormalizeSlideShape(string? rawShape, int startKey, int endKey, int? midKey = null)
    {
        var s = NormalizeKey(startKey);
        var e = NormalizeKey(endKey);
        if (string.IsNullOrWhiteSpace(rawShape)) return "SI_";

        var token = rawShape.Trim();

        // Strip NM/BR/CN opcode prefixes if present (e.g. BRSSL -> SSL, CNSI_ -> SI_)
        if (token.Length == 5)
        {
            var upper5 = token.ToUpperInvariant();
            if (upper5.StartsWith("NM", StringComparison.Ordinal) ||
                upper5.StartsWith("BR", StringComparison.Ordinal) ||
                upper5.StartsWith("CN", StringComparison.Ordinal))
            {
                token = upper5[2..];
            }
        }

        // Exact case-sensitive simai symbols first ('v' vs 'V' differ!)
        switch (token)
        {
            case "-":
                return "SI_";
            case "<":
                // Top half (1,2,7,8): '<' goes left = CCW (SCL); Bottom half (3,4,5,6): '<' goes left = CW (SCR)
                return IsTopHalf(s) ? "SCL" : "SCR";
            case ">":
                // Top half (1,2,7,8): '>' goes right = CW (SCR); Bottom half (3,4,5,6): '>' goes right = CCW (SCL)
                return IsTopHalf(s) ? "SCR" : "SCL";
            case "^":
            {
                var cwSteps = (e - s + 8) % 8;
                return cwSteps is >= 5 and <= 7 ? "SCL" : "SCR";
            }
            case "v":
                return "SV_";
            case "V":
                return ResolveGrandVShape(s, midKey);
            case "p":
                return "SUL";
            case "q":
                return "SUR";
            case "pp":
                return "SXL";
            case "qq":
                return "SXR";
            case "s":
                return "SSL";
            case "z":
                return "SSR";
            case "w":
                return "SF_";
        }

        // Official 3-char opcodes & friendly aliases (case-insensitive)
        var upper = token.ToUpperInvariant();
        return upper switch
        {
            "SI_" or "SI" or "LINE" or "STRAIGHT" => "SI_",
            "SCL" or "CCW" or "ARC_CCW" or "CIRCLE_L" => "SCL",
            "SCR" or "CW" or "ARC_CW" or "CIRCLE_R" => "SCR",
            "ARC" or "SHORT_ARC" => ((e - s + 8) % 8) is >= 5 and <= 7 ? "SCL" : "SCR",
            "SV_" or "SV" or "CENTER_V" => "SV_",
            "SLL" or "GRAND_VL" or "VL" => "SLL",
            "SLR" or "GRAND_VR" or "VR" => "SLR",
            "GRAND_V" => ResolveGrandVShape(s, midKey),
            "SUL" or "LOOP_L" or "P" => "SUL",
            "SUR" or "LOOP_R" or "Q" => "SUR",
            "SXL" or "BIG_P" or "GRAND_P" or "PP" => "SXL",
            "SXR" or "BIG_Q" or "GRAND_Q" or "QQ" => "SXR",
            "SSL" or "THUNDER_L" or "THUNDER_S" or "S" => "SSL",
            "SSR" or "THUNDER_R" or "THUNDER_Z" or "Z" => "SSR",
            "SF_" or "SF" or "WIFI" or "FAN" or "W" => "SF_",
            _ => "SI_"
        };
    }

    /// <summary>
    ///     Fault-tolerant simai slide notation parser.
    ///     Supports standard slides ("3b-6[16:1]", "1bs5[16:3]", "1V35", "1pp5", "1w5", "7-2"),
    ///     one-stroke chains ("1-4-7", "1-5^8[8:1]", "1p5-8"),
    ///     same-head multi-star slides ("5v3*v6", "1b-5[8:1]*-3[8:1]"),
    ///     and slash-separated simultaneous slides ("3b-6[16:1]/7b-2[16:1]").
    /// </summary>
    public static IReadOnlyList<Ma2ParsedSlideTrack> ParseSimaiSlides(string? notation)
    {
        var results = new List<Ma2ParsedSlideTrack>();
        if (string.IsNullOrWhiteSpace(notation)) return results;

        // Split top-level '/' outside '[...]' so simultaneous slide strings parse cleanly
        var clauses = SplitTopLevel(notation, '/');
        foreach (var rawClause in clauses)
        {
            var clause = rawClause.Trim();
            if (clause.Length == 0) continue;

            var pos = 0;
            SkipWhitespace(clause, ref pos);
            if (pos >= clause.Length || clause[pos] is < '1' or > '8') continue;

            var headKey = clause[pos++] - '0';
            var headBreak = false;
            var headEx = false;

            // Head modifiers: b, x, !, ?, $, @
            while (pos < clause.Length)
            {
                var ch = clause[pos];
                if (ch is 'b' or 'B') { headBreak = true; pos++; }
                else if (ch is 'x' or 'X') { headEx = true; pos++; }
                else if (ch is '!' or '?' or '$' or '@' or ' ') { pos++; }
                else break;
            }

            if (pos >= clause.Length) continue;

            // Remaining portion may contain multiple '*' branches sharing the same star head
            var remainder = clause[pos..];
            var branches = SplitTopLevel(remainder, '*');

            foreach (var rawBranch in branches)
            {
                var branch = rawBranch.Trim();
                if (branch.Length == 0) continue;

                var bPos = 0;
                // Tolerate repeated head key right after '*' (e.g. "5v3*5v6")
                if (bPos < branch.Length && branch[bPos] is >= '1' and <= '8' &&
                    bPos + 1 < branch.Length && IsSlideOperatorStart(branch, bPos + 1))
                {
                    bPos++;
                }

                var segments = new List<Ma2SlideSegmentSpec>();
                var durations = new List<string>();
                var curStart = headKey;
                var slideBreak = false;

                while (bPos < branch.Length)
                {
                    SkipWhitespace(branch, ref bPos);
                    if (bPos >= branch.Length) break;

                    // Trailing or mid-chain duration bracket '[16:1]'
                    if (branch[bPos] == '[')
                    {
                        var dur = ReadBracketContent(branch, ref bPos);
                        if (!string.IsNullOrWhiteSpace(dur)) durations.Add(dur);
                        continue;
                    }

                    // Trailing slide break / ex modifiers after segment or duration
                    if (branch[bPos] is 'b' or 'B')
                    {
                        slideBreak = true;
                        bPos++;
                        continue;
                    }
                    if (branch[bPos] is 'x' or 'X' or 'h' or 'H')
                    {
                        bPos++;
                        continue;
                    }

                    if (!TryReadSlideOperator(branch, ref bPos, out var opToken))
                    {
                        // Skip unrecognized character to stay fault-tolerant
                        bPos++;
                        continue;
                    }

                    SkipWhitespace(branch, ref bPos);

                    int? midKey = null;
                    int endKey;

                    if (opToken == "V")
                    {
                        // Grand V: V<mid><end> (e.g., 1V35); tolerate V<end> gracefully as SV_
                        if (bPos + 1 < branch.Length &&
                            branch[bPos] is >= '1' and <= '8' &&
                            branch[bPos + 1] is >= '1' and <= '8')
                        {
                            midKey = branch[bPos++] - '0';
                            endKey = branch[bPos++] - '0';
                        }
                        else if (bPos < branch.Length && branch[bPos] is >= '1' and <= '8')
                        {
                            endKey = branch[bPos++] - '0';
                            opToken = "v";
                        }
                        else
                        {
                            break;
                        }
                    }
                    else
                    {
                        if (bPos < branch.Length && branch[bPos] is >= '1' and <= '8')
                        {
                            endKey = branch[bPos++] - '0';
                        }
                        else if (opToken == "w")
                        {
                            // Tolerate "1w" without explicit opposite key
                            endKey = NormalizeKey(curStart + 4);
                        }
                        else
                        {
                            break;
                        }
                    }

                    var shape = NormalizeSlideShape(opToken, curStart, endKey, midKey);
                    segments.Add(new Ma2SlideSegmentSpec(curStart, endKey, shape, midKey));
                    curStart = endKey;
                }

                if (segments.Count == 0) continue;

                var isWifi = segments.Any(seg => seg.Shape == "SF_");
                var durationText = durations.Count == 0 ? null : string.Join(" + ", durations);
                results.Add(new Ma2ParsedSlideTrack(
                    StartKey: headKey,
                    EndKey: segments[^1].EndKey,
                    Segments: segments,
                    IsHeadBreak: headBreak,
                    IsHeadEx: headEx,
                    IsSlideBreak: slideBreak,
                    IsWifi: isWifi,
                    DurationText: durationText,
                    RawNotation: $"{headKey}{(headBreak ? "b" : "")}{(headEx ? "x" : "")}{branch}"));
            }
        }

        return results;
    }

    /// <summary>Parses a simai slide notation and builds render-ready geometry for every resulting track.</summary>
    public static IReadOnlyList<Ma2SlideRenderTrack> BuildSlideTracksFromNotation(
        string? notation,
        double cx = DefaultCenterX,
        double cy = DefaultCenterY,
        double r = DefaultRadius,
        double arrowSpacing = 32.0)
    {
        var parsed = ParseSimaiSlides(notation);
        var tracks = new List<Ma2SlideRenderTrack>(parsed.Count);
        foreach (var item in parsed)
        {
            tracks.Add(BuildSlideTrack(item, cx, cy, r, arrowSpacing));
        }
        return tracks;
    }

    /// <summary>Builds render-ready SVG path, optional WiFi fan sector, and tangent arrow samples for one parsed track.</summary>
    public static Ma2SlideRenderTrack BuildSlideTrack(
        Ma2ParsedSlideTrack parsed,
        double cx = DefaultCenterX,
        double cy = DefaultCenterY,
        double r = DefaultRadius,
        double arrowSpacing = 32.0)
    {
        if (parsed.Segments.Count == 0)
        {
            var pt = GetButtonPoint(parsed.StartKey, cx, cy, r);
            return new Ma2SlideRenderTrack(
                parsed.StartKey, parsed.EndKey, parsed.Segments,
                parsed.IsHeadBreak, parsed.IsHeadEx, parsed.IsSlideBreak, false,
                parsed.DurationText, Array.Empty<string>(), null,
                Array.Empty<Ma2ArrowSample>(), pt, pt, 0.0);
        }

        // WiFi fan slide (SF_)
        if (parsed.Segments.Count == 1 && parsed.Segments[0].Shape == "SF_")
        {
            return BuildWifiTrack(parsed, cx, cy, r, arrowSpacing);
        }

        var primitives = new List<IPathPrimitive>();
        var segmentEndDistances = new List<double>();
        var cumulativeLen = 0.0;

        foreach (var seg in parsed.Segments)
        {
            var segPrims = BuildSegmentPrimitives(seg, cx, cy, r);
            foreach (var p in segPrims)
            {
                if (p.Length > 1e-4)
                {
                    primitives.Add(p);
                    cumulativeLen += p.Length;
                }
            }
            segmentEndDistances.Add(cumulativeLen);
        }

        if (primitives.Count == 0)
        {
            var pt = GetButtonPoint(parsed.StartKey, cx, cy, r);
            return new Ma2SlideRenderTrack(
                parsed.StartKey, parsed.EndKey, parsed.Segments,
                parsed.IsHeadBreak, parsed.IsHeadEx, parsed.IsSlideBreak, false,
                parsed.DurationText, Array.Empty<string>(), null,
                Array.Empty<Ma2ArrowSample>(), pt, pt, 0.0);
        }

        var svgPath = BuildSvgPathString(primitives);
        var arrows = SampleArrowsAlongPrimitives(primitives, cumulativeLen, arrowSpacing, segmentEndDistances);
        var (midPt, _) = SampleAlongPrimitives(primitives, cumulativeLen * 0.5);
        var labelAnchor = ComputeSafeLabelAnchor(primitives, cumulativeLen, cx, cy, r);

        return new Ma2SlideRenderTrack(
            StartKey: parsed.StartKey,
            EndKey: parsed.EndKey,
            Segments: parsed.Segments,
            IsHeadBreak: parsed.IsHeadBreak,
            IsHeadEx: parsed.IsHeadEx,
            IsSlideBreak: parsed.IsSlideBreak,
            IsWifi: false,
            DurationText: parsed.DurationText,
            SvgPaths: [svgPath],
            WifiFanPath: null,
            Arrows: arrows,
            LabelAnchor: labelAnchor,
            MidPoint: midPt,
            TotalLength: cumulativeLen);
    }

    /// <summary>Direct builder for a single slide segment given start/end/shape (supports all 13 opcodes &amp; simai symbols).</summary>
    public static Ma2SlideRenderTrack BuildSlideTrack(
        int startKey,
        int endKey,
        string shape,
        double cx = DefaultCenterX,
        double cy = DefaultCenterY,
        double r = DefaultRadius,
        int? midKey = null,
        bool isBreak = false,
        bool isEx = false,
        string? durationText = null,
        double arrowSpacing = 32.0)
    {
        var s = NormalizeKey(startKey);
        var e = NormalizeKey(endKey);
        var normShape = NormalizeSlideShape(shape, s, e, midKey);
        var seg = new Ma2SlideSegmentSpec(s, e, normShape, midKey.HasValue ? NormalizeKey(midKey.Value) : null);
        var parsed = new Ma2ParsedSlideTrack(
            StartKey: s,
            EndKey: e,
            Segments: [seg],
            IsHeadBreak: isBreak,
            IsHeadEx: isEx,
            IsSlideBreak: isBreak,
            IsWifi: normShape == "SF_",
            DurationText: durationText,
            RawNotation: $"{s}{normShape}{e}");
        return BuildSlideTrack(parsed, cx, cy, r, arrowSpacing);
    }

    /// <summary>
    ///     Computes non-overlapping badge positions when the same outer button is struck multiple times in one panel
    ///     (e.g. GRÄNDIR "2-1-3-4-1" where button 1 carries ② and ⑤).
    ///     Stays strictly within the button's angular sector so neighboring keys (1/2, 7/8) never overlap or clip.
    /// </summary>
    public static IReadOnlyList<Ma2Point> GetMultiHitOffsets(
        int key,
        int totalCount,
        double cx = DefaultCenterX,
        double cy = DefaultCenterY,
        double r = DefaultRadius,
        double spacing = 42.0)
    {
        if (totalCount <= 0) return Array.Empty<Ma2Point>();

        var basePt = GetButtonPoint(key, cx, cy, r);
        if (totalCount == 1) return [basePt];

        var effSpacing = Math.Max(spacing, 42.0);
        var rad = DegToRad(GetButtonAngleDeg(key));
        // Outward radial unit vector & CW tangential unit vector
        var radX = Math.Cos(rad);
        var radY = Math.Sin(rad);
        var tanX = -radY;
        var tanY = radX;

        // Flip tangent orientation on bottom half (3,4,5,6) so multiple badges always read naturally left-to-right
        if (tanX < -0.1)
        {
            tanX = -tanX;
            tanY = -tanY;
        }

        var result = new List<Ma2Point>(totalCount);

        if (totalCount == 2)
        {
            var half = Math.Max(22.0, effSpacing * 0.524);
            var inward = -8.0;
            result.Add(new Ma2Point(basePt.X - half * tanX + inward * radX, basePt.Y - half * tanY + inward * radY));
            result.Add(new Ma2Point(basePt.X + half * tanX + inward * radX, basePt.Y + half * tanY + inward * radY));
            return result;
        }

        if (totalCount == 3)
        {
            // Compact 2+1 radial formation: stays well inside this button's sector without encroaching on adjacent keys
            var halfOuter = effSpacing * 0.50;
            var outerRadial = -6.0;
            var innerRadial = outerRadial - Math.Max(40.0, effSpacing * 0.952);
            result.Add(new Ma2Point(basePt.X - halfOuter * tanX + outerRadial * radX, basePt.Y - halfOuter * tanY + outerRadial * radY));
            result.Add(new Ma2Point(basePt.X + halfOuter * tanX + outerRadial * radX, basePt.Y + halfOuter * tanY + outerRadial * radY));
            result.Add(new Ma2Point(basePt.X + innerRadial * radX, basePt.Y + innerRadial * radY));
            return result;
        }

        // 4+ hits on same key: strict 2-column inward-stepping grid so tangential footprint never collides with adjacent keys
        var rowStep = effSpacing;
        var colStep = effSpacing;
        var placed = 0;
        var row = 0;
        while (placed < totalCount)
        {
            var remaining = totalCount - placed;
            var cols = Math.Min(2, remaining);
            var radialShift = -6.0 - row * rowStep;
            for (var c = 0; c < cols; c++)
            {
                var tanShift = (c - (cols - 1) * 0.5) * colStep;
                result.Add(new Ma2Point(
                    basePt.X + tanShift * tanX + radialShift * radX,
                    basePt.Y + tanShift * tanY + radialShift * radY));
                placed++;
            }
            row++;
        }

        return result;
    }

    /// <summary>
    ///     Iteratively spreads colliding label anchors (e.g., crossing slides or adjacent labels) while keeping
    ///     every anchor inside a circular safe boundary around (cx, cy).
    /// </summary>
    public static IReadOnlyList<Ma2Point> ResolveLabelCollisions(
        IReadOnlyList<Ma2Point> anchors,
        double minDistance = 42.0,
        double cx = DefaultCenterX,
        double cy = DefaultCenterY,
        double maxRadius = 205.0)
    {
        if (anchors.Count <= 1) return anchors.ToArray();

        var pts = anchors.ToArray();
        var minDistSq = minDistance * minDistance;

        for (var iter = 0; iter < 18; iter++)
        {
            var moved = false;
            for (var i = 0; i < pts.Length; i++)
            {
                for (var j = i + 1; j < pts.Length; j++)
                {
                    var dx = pts[j].X - pts[i].X;
                    var dy = pts[j].Y - pts[i].Y;
                    var distSq = dx * dx + dy * dy;
                    if (distSq >= minDistSq) continue;

                    double nx, ny, dist;
                    if (distSq < 1e-6)
                    {
                        var ang = (i * 1.61803398875 + j * 0.7) * Math.PI;
                        nx = Math.Cos(ang);
                        ny = Math.Sin(ang);
                        dist = 0.0;
                    }
                    else
                    {
                        dist = Math.Sqrt(distSq);
                        nx = dx / dist;
                        ny = dy / dist;
                    }

                    var push = (minDistance - dist) * 0.52;
                    pts[i] = ClampToCircle(new Ma2Point(pts[i].X - nx * push, pts[i].Y - ny * push), cx, cy, maxRadius);
                    pts[j] = ClampToCircle(new Ma2Point(pts[j].X + nx * push, pts[j].Y + ny * push), cx, cy, maxRadius);
                    moved = true;
                }
            }
            if (!moved) break;
        }

        return pts;
    }

    /// <summary>
    ///     Builds a gently curved quadratic-Bezier hand movement trail between consecutive notes of the same hand
    ///     (e.g. L1→L2→L3 or R1→R2→R3), deliberately curving away from straight slide lines to stay readable.
    ///     Trims start and end by trimEnd so the dashed line stops cleanly at note badge rims.
    /// </summary>
    public static Ma2TrailGeometry BuildHandTrailPath(
        Ma2Point from,
        Ma2Point to,
        double cx = DefaultCenterX,
        double cy = DefaultCenterY,
        double r = DefaultRadius,
        bool bendOutward = false,
        double curvature = 0.22,
        double trimEnd = 20.0)
    {
        var dx = to.X - from.X;
        var dy = to.Y - from.Y;
        var chord = Math.Sqrt(dx * dx + dy * dy);

        // Degenerate / same-position consecutive hit (jack): render a compact inward loop
        if (chord < 2.0)
        {
            var toCx = cx - from.X;
            var toCy = cy - from.Y;
            var toCLen = Math.Sqrt(toCx * toCx + toCy * toCy);
            var ux = toCLen > 1e-3 ? toCx / toCLen : 0.0;
            var uy = toCLen > 1e-3 ? toCy / toCLen : 1.0;
            var px = -uy;
            var py = ux;
            var p0 = new Ma2Point(from.X + ux * 16.0 - px * 10.0, from.Y + uy * 16.0 - py * 10.0);
            var p1 = new Ma2Point(from.X + ux * 16.0 + px * 10.0, from.Y + uy * 16.0 + py * 10.0);
            var ctrl = new Ma2Point(from.X + ux * 34.0, from.Y + uy * 34.0);
            var loopAngle = RadToDeg(Math.Atan2(p1.Y - ctrl.Y, p1.X - ctrl.X));
            var loopSvg = $"M {Fmt(p0.X)} {Fmt(p0.Y)} Q {Fmt(ctrl.X)} {Fmt(ctrl.Y)} {Fmt(p1.X)} {Fmt(p1.Y)}";
            return new Ma2TrailGeometry(loopSvg, p0, p1, ctrl, loopAngle, 28.0);
        }

        var midX = (from.X + to.X) * 0.5;
        var midY = (from.Y + to.Y) * 0.5;
        var uxDir = dx / chord;
        var uyDir = dy / chord;

        // Candidate perpendiculars
        var n1x = -uyDir;
        var n1y = uxDir;

        var towardCx = cx - midX;
        var towardCy = cy - midY;
        var dot = n1x * towardCx + n1y * towardCy;

        double nx, ny;
        if (Math.Abs(dot) < 1e-3)
        {
            // Diameter chord passing through dial center: pick deterministic side (bendOutward flips side)
            nx = bendOutward ? -n1x : n1x;
            ny = bendOutward ? -n1y : n1y;
        }
        else
        {
            var inwardX = dot > 0 ? n1x : -n1x;
            var inwardY = dot > 0 ? n1y : -n1y;
            nx = bendOutward ? -inwardX : inwardX;
            ny = bendOutward ? -inwardY : inwardY;
        }

        var bend = Math.Clamp(chord * curvature, 10.0, r * 0.42);
        var q = new Ma2Point(midX + nx * bend, midY + ny * bend);

        var approxLen = ApproximateQuadBezierLength(from, q, to);
        var effTrim = Math.Min(trimEnd, approxLen * 0.28);
        var t0 = approxLen > 1e-3 ? Math.Clamp(effTrim / approxLen, 0.0, 0.35) : 0.0;
        var t1 = approxLen > 1e-3 ? Math.Clamp(1.0 - effTrim / approxLen, 0.65, 1.0) : 1.0;

        var (sPt, subQ, ePt) = SubdivideQuadBezier(from, q, to, t0, t1);
        var endAngleDeg = RadToDeg(Math.Atan2(ePt.Y - subQ.Y, ePt.X - subQ.X));
        var subLen = ApproximateQuadBezierLength(sPt, subQ, ePt);
        var svg = $"M {Fmt(sPt.X)} {Fmt(sPt.Y)} Q {Fmt(subQ.X)} {Fmt(subQ.Y)} {Fmt(ePt.X)} {Fmt(ePt.Y)}";

        return new Ma2TrailGeometry(svg, sPt, ePt, subQ, endAngleDeg, subLen);
    }

    // -------------------------------------------------------------------------
    // Internal 13-shape geometric primitives
    // -------------------------------------------------------------------------

    private static Ma2SlideRenderTrack BuildWifiTrack(
        Ma2ParsedSlideTrack parsed,
        double cx,
        double cy,
        double r,
        double arrowSpacing)
    {
        var seg = parsed.Segments[0];
        var s = NormalizeKey(seg.StartKey);
        var e = NormalizeKey(seg.EndKey);
        if (e == s) e = NormalizeKey(s + 4);

        var eLeft = NormalizeKey(e - 1);
        var eRight = NormalizeKey(e + 1);

        var pStart = GetButtonPoint(s, cx, cy, r);
        var pLeft = GetButtonPoint(eLeft, cx, cy, r);
        var pCenter = GetButtonPoint(e, cx, cy, r);
        var pRight = GetButtonPoint(eRight, cx, cy, r);

        var leftLine = new LinePrimitive(pStart, pLeft);
        var centerLine = new LinePrimitive(pStart, pCenter);
        var rightLine = new LinePrimitive(pStart, pRight);

        var svgPaths = new[]
        {
            $"M {Fmt(pStart.X)} {Fmt(pStart.Y)} L {Fmt(pLeft.X)} {Fmt(pLeft.Y)}",
            $"M {Fmt(pStart.X)} {Fmt(pStart.Y)} L {Fmt(pCenter.X)} {Fmt(pCenter.Y)}",
            $"M {Fmt(pStart.X)} {Fmt(pStart.Y)} L {Fmt(pRight.X)} {Fmt(pRight.Y)}"
        };

        // Fan sector wedge: start -> eLeft -> CW outer arc through e to eRight -> close
        var fanPath = $"M {Fmt(pStart.X)} {Fmt(pStart.Y)} L {Fmt(pLeft.X)} {Fmt(pLeft.Y)} " +
                      $"A {Fmt(r)} {Fmt(r)} 0 0 1 {Fmt(pRight.X)} {Fmt(pRight.Y)} Z";

        var arrows = new List<Ma2ArrowSample>();
        var wifiSpacing = Math.Max(arrowSpacing * 1.12, 34.0);
        arrows.AddRange(SampleArrowsAlongPrimitives([leftLine], leftLine.Length, wifiSpacing, null));
        arrows.AddRange(SampleArrowsAlongPrimitives([centerLine], centerLine.Length, wifiSpacing, null));
        arrows.AddRange(SampleArrowsAlongPrimitives([rightLine], rightLine.Length, wifiSpacing, null));

        var (midPt, _) = centerLine.SampleAt(centerLine.Length * 0.5);
        var (anchorPt, _) = centerLine.SampleAt(centerLine.Length * 0.62);

        return new Ma2SlideRenderTrack(
            StartKey: s,
            EndKey: e,
            Segments: parsed.Segments,
            IsHeadBreak: parsed.IsHeadBreak,
            IsHeadEx: parsed.IsHeadEx,
            IsSlideBreak: parsed.IsSlideBreak,
            IsWifi: true,
            DurationText: parsed.DurationText,
            SvgPaths: svgPaths,
            WifiFanPath: fanPath,
            Arrows: arrows,
            LabelAnchor: anchorPt,
            MidPoint: midPt,
            TotalLength: centerLine.Length);
    }

    private static List<IPathPrimitive> BuildSegmentPrimitives(Ma2SlideSegmentSpec seg, double cx, double cy, double r)
    {
        var s = NormalizeKey(seg.StartKey);
        var e = NormalizeKey(seg.EndKey);
        var shape = NormalizeSlideShape(seg.Shape, s, e, seg.MidKey);
        var pStart = GetButtonPoint(s, cx, cy, r);
        var pEnd = GetButtonPoint(e, cx, cy, r);
        var center = new Ma2Point(cx, cy);

        switch (shape)
        {
            case "SI_":
                return [new LinePrimitive(pStart, pEnd)];

            case "SCL":
            {
                var startRad = DegToRad(GetButtonAngleDeg(s));
                var ccwSteps = (s - e + 8) % 8;
                if (ccwSteps == 0) ccwSteps = 8; // full 360° CCW circle
                var sweep = -ccwSteps * (Math.PI / 4.0);
                return [new ArcPrimitive(center, r, startRad, sweep)];
            }

            case "SCR":
            {
                var startRad = DegToRad(GetButtonAngleDeg(s));
                var cwSteps = (e - s + 8) % 8;
                if (cwSteps == 0) cwSteps = 8; // full 360° CW circle
                var sweep = cwSteps * (Math.PI / 4.0);
                return [new ArcPrimitive(center, r, startRad, sweep)];
            }

            case "SV_":
                return [new LinePrimitive(pStart, center), new LinePrimitive(center, pEnd)];

            case "SLL":
            {
                var mid = seg.MidKey.HasValue ? NormalizeKey(seg.MidKey.Value) : NormalizeKey(s - 2);
                var pMid = GetButtonPoint(mid, cx, cy, r);
                return [new LinePrimitive(pStart, pMid), new LinePrimitive(pMid, pEnd)];
            }

            case "SLR":
            {
                var mid = seg.MidKey.HasValue ? NormalizeKey(seg.MidKey.Value) : NormalizeKey(s + 2);
                var pMid = GetButtonPoint(mid, cx, cy, r);
                return [new LinePrimitive(pStart, pMid), new LinePrimitive(pMid, pEnd)];
            }

            case "SUL":
                return BuildTangentCirclePrimitives(pStart, pEnd, center, r * InnerCircleRatio, clockwise: false);

            case "SUR":
                return BuildTangentCirclePrimitives(pStart, pEnd, center, r * InnerCircleRatio, clockwise: true);

            case "SXL":
            {
                var startRad = DegToRad(GetButtonAngleDeg(s));
                var eccAngle = startRad - DegToRad(EccentricOffsetAngleDeg);
                var eccCenter = new Ma2Point(
                    cx + r * EccentricOffsetRatio * Math.Cos(eccAngle),
                    cy + r * EccentricOffsetRatio * Math.Sin(eccAngle));
                return BuildTangentCirclePrimitives(pStart, pEnd, eccCenter, r * EccentricRadiusRatio, clockwise: false);
            }

            case "SXR":
            {
                var startRad = DegToRad(GetButtonAngleDeg(s));
                var eccAngle = startRad + DegToRad(EccentricOffsetAngleDeg);
                var eccCenter = new Ma2Point(
                    cx + r * EccentricOffsetRatio * Math.Cos(eccAngle),
                    cy + r * EccentricOffsetRatio * Math.Sin(eccAngle));
                return BuildTangentCirclePrimitives(pStart, pEnd, eccCenter, r * EccentricRadiusRatio, clockwise: true);
            }

            case "SSL":
            case "SSR":
                return BuildThunderboltPrimitives(pStart, pEnd, center, r, isLeftS: shape == "SSL");

            default:
                return [new LinePrimitive(pStart, pEnd)];
        }
    }

    private static List<IPathPrimitive> BuildTangentCirclePrimitives(
        Ma2Point pStart,
        Ma2Point pEnd,
        Ma2Point circleCenter,
        double circleRadius,
        bool clockwise)
    {
        var dsX = pStart.X - circleCenter.X;
        var dsY = pStart.Y - circleCenter.Y;
        var ls = Math.Sqrt(dsX * dsX + dsY * dsY);

        var deX = pEnd.X - circleCenter.X;
        var deY = pEnd.Y - circleCenter.Y;
        var le = Math.Sqrt(deX * deX + deY * deY);

        if (ls < 1e-3 || le < 1e-3)
        {
            return [new LinePrimitive(pStart, pEnd)];
        }

        var rEff = Math.Min(circleRadius, Math.Min(ls, le) * 0.96);
        var psiS = Math.Atan2(dsY, dsX);
        var psiE = Math.Atan2(deY, deX);
        var alphaS = Math.Acos(Math.Clamp(rEff / ls, -1.0, 1.0));
        var alphaE = Math.Acos(Math.Clamp(rEff / le, -1.0, 1.0));

        double phi1, phi2, sweep;
        if (clockwise)
        {
            // CW (SUR / SXR): increasing angle in SVG coords
            phi1 = psiS + alphaS;
            phi2 = psiE - alphaE;
            sweep = NormalizePositiveSweep(phi2 - phi1);
        }
        else
        {
            // CCW (SUL / SXL): decreasing angle in SVG coords
            phi1 = psiS - alphaS;
            phi2 = psiE + alphaE;
            sweep = NormalizeNegativeSweep(phi2 - phi1);
        }

        var t1 = new Ma2Point(circleCenter.X + rEff * Math.Cos(phi1), circleCenter.Y + rEff * Math.Sin(phi1));
        var t2 = new Ma2Point(circleCenter.X + rEff * Math.Cos(phi2), circleCenter.Y + rEff * Math.Sin(phi2));

        return
        [
            new LinePrimitive(pStart, t1),
            new ArcPrimitive(circleCenter, rEff, phi1, sweep),
            new LinePrimitive(t2, pEnd)
        ];
    }

    private static List<IPathPrimitive> BuildThunderboltPrimitives(
        Ma2Point pStart,
        Ma2Point pEnd,
        Ma2Point center,
        double r,
        bool isLeftS)
    {
        var dx = pEnd.X - pStart.X;
        var dy = pEnd.Y - pStart.Y;
        var chord = Math.Sqrt(dx * dx + dy * dy);

        double ux, uy, halfL;
        Ma2Point mid;
        if (chord < 1e-3)
        {
            // Degenerate start==end fallback along diameter through center
            var vx = center.X - pStart.X;
            var vy = center.Y - pStart.Y;
            var vl = Math.Sqrt(vx * vx + vy * vy);
            ux = vl > 1e-3 ? vx / vl : 0.0;
            uy = vl > 1e-3 ? vy / vl : 1.0;
            halfL = r;
            mid = center;
        }
        else
        {
            ux = dx / chord;
            uy = dy / chord;
            halfL = chord * 0.5;
            mid = new Ma2Point((pStart.X + pEnd.X) * 0.5, (pStart.Y + pEnd.Y) * 0.5);
        }

        // CCW perpendicular to chord direction (e.g. for 1->5 down-left, nCcw points upper-left toward button 7)
        var nCcwX = -uy;
        var nCcwY = ux;
        var side = isLeftS ? 1.0 : -1.0;

        // Sharp ~75° lightning bolt passing symmetrically through midpoint (center for opposite buttons)
        var axial = 0.14 * halfL;
        var lateral = 0.50 * halfL;

        var v1 = new Ma2Point(
            mid.X - axial * ux + side * lateral * nCcwX,
            mid.Y - axial * uy + side * lateral * nCcwY);
        var v2 = new Ma2Point(
            mid.X + axial * ux - side * lateral * nCcwX,
            mid.Y + axial * uy - side * lateral * nCcwY);

        return
        [
            new LinePrimitive(pStart, v1),
            new LinePrimitive(v1, v2),
            new LinePrimitive(v2, pEnd)
        ];
    }

    // -------------------------------------------------------------------------
    // SVG emission, arrow sampling & label anchor selection
    // -------------------------------------------------------------------------

    private static string BuildSvgPathString(IReadOnlyList<IPathPrimitive> primitives)
    {
        var sb = new StringBuilder(128);
        var start = primitives[0].Start;
        sb.Append("M ").Append(Fmt(start.X)).Append(' ').Append(Fmt(start.Y));
        foreach (var prim in primitives)
        {
            prim.AppendSvgCommand(sb);
        }
        return sb.ToString();
    }

    private static List<Ma2ArrowSample> SampleArrowsAlongPrimitives(
        IReadOnlyList<IPathPrimitive> primitives,
        double totalLen,
        double spacing,
        IReadOnlyList<double>? cornerDistances)
    {
        var arrows = new List<Ma2ArrowSample>();
        if (primitives.Count == 0 || totalLen < 4.0) return arrows;

        var safeSpacing = Math.Clamp(spacing, 14.0, 96.0);
        var startMargin = Math.Min(30.0, totalLen * 0.22);
        var endMargin = Math.Min(22.0, totalLen * 0.16);
        var usable = totalLen - startMargin - endMargin;

        if (usable <= 8.0)
        {
            var (pt, ang) = SampleAlongPrimitives(primitives, totalLen * 0.52);
            arrows.Add(new Ma2ArrowSample(pt.X, pt.Y, ang));
            return arrows;
        }

        var count = Math.Clamp((int)Math.Floor(usable / safeSpacing) + 1, 2, 24);
        var step = count > 1 ? usable / (count - 1) : 0.0;

        // Collect internal primitive corner boundaries to avoid placing a crooked arrow directly on a V/Z vertex
        var internalJoints = new List<double>();
        var acc = 0.0;
        for (var i = 0; i < primitives.Count - 1; i++)
        {
            acc += primitives[i].Length;
            if (primitives[i] is LinePrimitive && primitives[i + 1] is LinePrimitive)
            {
                internalJoints.Add(acc);
            }
        }
        if (cornerDistances is not null)
        {
            for (var i = 0; i < cornerDistances.Count - 1; i++)
            {
                internalJoints.Add(cornerDistances[i]);
            }
        }

        for (var i = 0; i < count; i++)
        {
            var d = startMargin + i * step;
            foreach (var joint in internalJoints)
            {
                if (Math.Abs(d - joint) < 7.0)
                {
                    d = d <= joint ? Math.Max(startMargin * 0.5, joint - 8.5) : Math.Min(totalLen - endMargin * 0.5, joint + 8.5);
                    break;
                }
            }

            var (pt, ang) = SampleAlongPrimitives(primitives, d);
            arrows.Add(new Ma2ArrowSample(pt.X, pt.Y, ang));
        }

        return arrows;
    }

    private static (Ma2Point Point, double AngleDeg) SampleAlongPrimitives(IReadOnlyList<IPathPrimitive> primitives, double distance)
    {
        if (distance <= 0.0) return primitives[0].SampleAt(0.0);

        var remaining = distance;
        for (var i = 0; i < primitives.Count; i++)
        {
            var prim = primitives[i];
            if (remaining <= prim.Length || i == primitives.Count - 1)
            {
                return prim.SampleAt(Math.Clamp(remaining, 0.0, prim.Length));
            }
            remaining -= prim.Length;
        }

        var last = primitives[^1];
        return last.SampleAt(last.Length);
    }

    private static Ma2Point ComputeSafeLabelAnchor(
        IReadOnlyList<IPathPrimitive> primitives,
        double totalLen,
        double cx,
        double cy,
        double r)
    {
        // Sample at 36% of total length so opposite crossing slides (e.g. 3-6 & 7-2 & 1s5) separate naturally instead of stacking at (cx,cy)
        var (pt, angDeg) = SampleAlongPrimitives(primitives, totalLen * 0.36);
        var rad = DegToRad(angDeg);
        var nx = -Math.Sin(rad);
        var ny = Math.Cos(rad);

        // Nudge perpendicular away from dial center for extra breathing room
        var awayX = pt.X - cx;
        var awayY = pt.Y - cy;
        if (nx * awayX + ny * awayY < 0)
        {
            nx = -nx;
            ny = -ny;
        }

        var candidate = new Ma2Point(pt.X + nx * 16.0, pt.Y + ny * 16.0);
        return ClampToCircle(candidate, cx, cy, r * 1.12);
    }

    // -------------------------------------------------------------------------
    // Helpers & Primitive types
    // -------------------------------------------------------------------------

    private static bool IsTopHalf(int key) => key is 1 or 2 or 7 or 8;

    private static string ResolveGrandVShape(int startKey, int? midKey)
    {
        if (!midKey.HasValue) return "SLR";
        var mid = NormalizeKey(midKey.Value);
        var cwDelta = (mid - startKey + 8) % 8;
        return cwDelta >= 5 ? "SLL" : "SLR";
    }

    private static double NormalizePositiveSweep(double deltaRad)
    {
        var twoPi = Math.PI * 2.0;
        var a = deltaRad % twoPi;
        if (a < 0) a += twoPi;
        if (a < 0.05) a += twoPi;
        return a;
    }

    private static double NormalizeNegativeSweep(double deltaRad)
    {
        var twoPi = Math.PI * 2.0;
        var a = deltaRad % twoPi;
        if (a > 0) a -= twoPi;
        if (a > -0.05) a -= twoPi;
        return a;
    }

    private static Ma2Point ClampToCircle(Ma2Point pt, double cx, double cy, double maxRadius)
    {
        var dx = pt.X - cx;
        var dy = pt.Y - cy;
        var dist = Math.Sqrt(dx * dx + dy * dy);
        if (dist <= maxRadius || dist < 1e-6) return pt;
        var scale = maxRadius / dist;
        return new Ma2Point(cx + dx * scale, cy + dy * scale);
    }

    private static double ApproximateQuadBezierLength(Ma2Point p0, Ma2Point p1, Ma2Point p2)
    {
        const int steps = 16;
        var len = 0.0;
        var prev = p0;
        for (var i = 1; i <= steps; i++)
        {
            var t = (double)i / steps;
            var cur = EvalQuadBezier(p0, p1, p2, t);
            var dx = cur.X - prev.X;
            var dy = cur.Y - prev.Y;
            len += Math.Sqrt(dx * dx + dy * dy);
            prev = cur;
        }
        return len;
    }

    private static Ma2Point EvalQuadBezier(Ma2Point p0, Ma2Point p1, Ma2Point p2, double t)
    {
        var u = 1.0 - t;
        return new Ma2Point(
            u * u * p0.X + 2.0 * u * t * p1.X + t * t * p2.X,
            u * u * p0.Y + 2.0 * u * t * p1.Y + t * t * p2.Y);
    }

    private static (Ma2Point Start, Ma2Point Control, Ma2Point End) SubdivideQuadBezier(
        Ma2Point p0,
        Ma2Point p1,
        Ma2Point p2,
        double t0,
        double t1)
    {
        // Step 1: trim [0, 1] -> [t0, 1]
        var a0 = EvalQuadBezier(p0, p1, p2, t0);
        var a1 = Lerp(p1, p2, t0);
        var a2 = p2;

        // Step 2: trim [t0, 1] -> [t0, t1]
        var localT = Math.Clamp((t1 - t0) / Math.Max(1e-6, 1.0 - t0), 0.0, 1.0);
        var b0 = a0;
        var b1 = Lerp(a0, a1, localT);
        var b2 = EvalQuadBezier(a0, a1, a2, localT);
        return (b0, b1, b2);
    }

    private static Ma2Point Lerp(Ma2Point a, Ma2Point b, double t)
        => new(a.X + (b.X - a.X) * t, a.Y + (b.Y - a.Y) * t);

    private static List<string> SplitTopLevel(string input, char separator)
    {
        var list = new List<string>();
        var depth = 0;
        var start = 0;
        for (var i = 0; i < input.Length; i++)
        {
            var ch = input[i];
            if (ch == '[') depth++;
            else if (ch == ']' && depth > 0) depth--;
            else if (ch == separator && depth == 0)
            {
                list.Add(input[start..i]);
                start = i + 1;
            }
        }
        list.Add(input[start..]);
        return list;
    }

    private static void SkipWhitespace(string s, ref int pos)
    {
        while (pos < s.Length && char.IsWhiteSpace(s[pos])) pos++;
    }

    private static string ReadBracketContent(string s, ref int pos)
    {
        pos++; // skip '['
        var start = pos;
        while (pos < s.Length && s[pos] != ']') pos++;
        var content = s[start..pos].Trim();
        if (pos < s.Length && s[pos] == ']') pos++;
        return content;
    }

    private static bool IsSlideOperatorStart(string s, int idx)
    {
        if (idx >= s.Length) return false;
        return s[idx] is '-' or '<' or '>' or '^' or 'v' or 'V' or 'p' or 'q' or 's' or 'z' or 'w';
    }

    private static bool TryReadSlideOperator(string s, ref int pos, out string op)
    {
        op = "";
        if (pos >= s.Length) return false;

        if (pos + 1 < s.Length)
        {
            var two = s.Substring(pos, 2);
            if (two is "pp" or "qq")
            {
                op = two;
                pos += 2;
                return true;
            }
        }

        var ch = s[pos];
        if (ch is '-' or '<' or '>' or '^' or 'v' or 'V' or 'p' or 'q' or 's' or 'z' or 'w')
        {
            op = ch.ToString();
            pos++;
            return true;
        }

        return false;
    }

    private static double DegToRad(double deg) => deg * (Math.PI / 180.0);

    private static double RadToDeg(double rad) => rad * (180.0 / Math.PI);

    private static string Fmt(double v)
    {
        if (double.IsNaN(v) || double.IsInfinity(v)) return "0";
        if (Math.Abs(v) < 1e-6) v = 0.0;
        return v.ToString("0.##", CultureInfo.InvariantCulture);
    }

    private interface IPathPrimitive
    {
        double Length { get; }
        Ma2Point Start { get; }
        Ma2Point End { get; }
        (Ma2Point Point, double AngleDeg) SampleAt(double distance);
        void AppendSvgCommand(StringBuilder sb);
    }

    private sealed class LinePrimitive : IPathPrimitive
    {
        public Ma2Point Start { get; }
        public Ma2Point End { get; }
        public double Length { get; }
        private readonly double _angleDeg;

        public LinePrimitive(Ma2Point start, Ma2Point end)
        {
            Start = start;
            End = end;
            var dx = end.X - start.X;
            var dy = end.Y - start.Y;
            Length = Math.Sqrt(dx * dx + dy * dy);
            _angleDeg = Length > 1e-6 ? RadToDeg(Math.Atan2(dy, dx)) : 0.0;
        }

        public (Ma2Point Point, double AngleDeg) SampleAt(double distance)
        {
            var t = Length > 1e-6 ? Math.Clamp(distance / Length, 0.0, 1.0) : 0.0;
            return (new Ma2Point(Start.X + (End.X - Start.X) * t, Start.Y + (End.Y - Start.Y) * t), _angleDeg);
        }

        public void AppendSvgCommand(StringBuilder sb)
            => sb.Append(" L ").Append(Fmt(End.X)).Append(' ').Append(Fmt(End.Y));
    }

    private sealed class ArcPrimitive : IPathPrimitive
    {
        private readonly Ma2Point _center;
        private readonly double _radius;
        private readonly double _startAngleRad;
        private readonly double _sweepAngleRad;

        public double Length { get; }
        public Ma2Point Start { get; }
        public Ma2Point End { get; }

        public ArcPrimitive(Ma2Point center, double radius, double startAngleRad, double sweepAngleRad)
        {
            _center = center;
            _radius = radius;
            _startAngleRad = startAngleRad;
            _sweepAngleRad = sweepAngleRad;
            Length = radius * Math.Abs(sweepAngleRad);
            Start = PointAtAngle(startAngleRad);
            End = PointAtAngle(startAngleRad + sweepAngleRad);
        }

        public (Ma2Point Point, double AngleDeg) SampleAt(double distance)
        {
            var t = Length > 1e-6 ? Math.Clamp(distance / Length, 0.0, 1.0) : 0.0;
            var theta = _startAngleRad + _sweepAngleRad * t;
            var tangentRad = _sweepAngleRad >= 0 ? theta + Math.PI * 0.5 : theta - Math.PI * 0.5;
            return (PointAtAngle(theta), RadToDeg(tangentRad));
        }

        public void AppendSvgCommand(StringBuilder sb)
        {
            var sweepFlag = _sweepAngleRad >= 0 ? 1 : 0;
            // Split arcs > 270° (including full 360° loops) into two halves so SVG never degenerates
            if (Math.Abs(_sweepAngleRad) > Math.PI * 1.5)
            {
                var halfSweep = _sweepAngleRad * 0.5;
                var midPt = PointAtAngle(_startAngleRad + halfSweep);
                var largeArcHalf = Math.Abs(halfSweep) > Math.PI ? 1 : 0;
                sb.Append(" A ").Append(Fmt(_radius)).Append(' ').Append(Fmt(_radius))
                  .Append(" 0 ").Append(largeArcHalf).Append(' ').Append(sweepFlag)
                  .Append(' ').Append(Fmt(midPt.X)).Append(' ').Append(Fmt(midPt.Y));
                sb.Append(" A ").Append(Fmt(_radius)).Append(' ').Append(Fmt(_radius))
                  .Append(" 0 ").Append(largeArcHalf).Append(' ').Append(sweepFlag)
                  .Append(' ').Append(Fmt(End.X)).Append(' ').Append(Fmt(End.Y));
            }
            else
            {
                var largeArc = Math.Abs(_sweepAngleRad) > Math.PI ? 1 : 0;
                sb.Append(" A ").Append(Fmt(_radius)).Append(' ').Append(Fmt(_radius))
                  .Append(" 0 ").Append(largeArc).Append(' ').Append(sweepFlag)
                  .Append(' ').Append(Fmt(End.X)).Append(' ').Append(Fmt(End.Y));
            }
        }

        private Ma2Point PointAtAngle(double theta)
            => new(_center.X + _radius * Math.Cos(theta), _center.Y + _radius * Math.Sin(theta));
    }
}
