using System.Collections.Immutable;

namespace Marisa.Plugin.Shared.MaiMaiDx;

public enum EvidenceStatus { Ok, NoMatch, Ambiguous, Invalid, NotFound, Building, Partial, Stale, Unsupported, Unavailable }
public enum JoinKind { Shared, Continuous, Separated, Unrelated }
public enum ChangeCause { Subdivision, Bpm, Combined, Cancelled }

public sealed record CoverageInfo(long StartTick, long EndTick, int Groups, string Domain, int Total,
    bool DefinitionValid, bool RangeComplete, bool ParseComplete, int Eligible, int Verified, int SkippedByProof, int Unknown)
{
    public bool Complete => DefinitionValid && RangeComplete && ParseComplete && Unknown == 0 &&
        Eligible == Verified + SkippedByProof + Unknown;
    public EvidenceStatus Status => !DefinitionValid ? EvidenceStatus.Invalid : !Complete ? EvidenceStatus.Partial :
        Total == 0 ? EvidenceStatus.NoMatch : EvidenceStatus.Ok;
}

public sealed record RhythmRun(int FirstEdge, int StepCount, long DeltaTicks, double MinMs, double MaxMs,
    Rational WrittenFraction, decimal WrittenBpm)
{
    public double Division => 1d / WrittenFraction.Value;
    public double EquivalentDivision(decimal referenceBpm) => referenceBpm > 0
        ? Division * (double)(WrittenBpm / referenceBpm) : throw new ArgumentOutOfRangeException(nameof(referenceBpm));
}

public sealed record GeometryRun(PatternOp Op, long StartTick, long EndTick, int StepCount, int Direction,
    int Width, Landing Landing, int Stride, ImmutableArray<int> FrameIndices, ImmutableArray<byte> CompanionMasks,
    bool DirectionUnique, bool MultipleAssignments)
{
    public bool CoversWholeGroup => CompanionMasks.All(m => m == 0);
}

public sealed record Transition(long PivotTick, long FromDt, long ToDt, double FromMs, double ToMs, double SpeedRatio,
    ChangeCause Cause, bool OnBeat, bool WidthChanged, bool MeterChanged);
public sealed record PatternJoin(JoinKind Kind, long GapTicks, double GapMs, Landing Landing);
public sealed record EntryEdge(HitEdge Edge, bool TrillTail, ImmutableArray<int> EventIds);

public sealed record PatternEvidence(string EvidenceId, ChartKey Chart, string PlanVersion, long StartTick, long EndTick,
    ImmutableArray<int> EventIds, ImmutableArray<RhythmRun> Rhythm, ImmutableArray<GeometryRun> Geometry,
    ImmutableArray<Transition> Transitions, CoverageInfo Coverage, ImmutableArray<ChartDiagnostic> Diagnostics,
    PatternJoin? Join, EntryEdge? Entry, double? Metric, string SourceHash)
{
    public int? MatchedNotes { get; init; }
    public ImmutableArray<HitEdge> Edges { get; init; } = [];
    public ImmutableArray<SlideTrack> SlideTracks { get; init; } = [];
    public ImmutableArray<Ma2Interval> Occupancy { get; init; } = [];

    public IEnumerable<Ma2Event> Source(Ma2Document document)
    {
        if (document.Key != Chart || document.SourceHash != SourceHash) throw new InvalidOperationException("Stale evidence");
        return EventIds.Select(i => document.Events[i]);
    }
}

public sealed record Ma2MatchResult(CoverageInfo Coverage, ImmutableArray<PatternEvidence> Items,
    ImmutableArray<ChartDiagnostic> Diagnostics)
{
    // All maximal, fixed-width sweeps (including uniform short controls) underlying spin_family.
    public ImmutableArray<GeometryRun> Sweeps { get; init; } = [];
    public int MatchedGroups => Items.Select(e => e.StartTick).Distinct().Count();
    public int? MatchedNotes { get; init; }
    public EvidenceStatus Status => Coverage.Status;
}

// Each item is one complete frame, rhythm run, clock record, track or match.
// A rhythm run's last frame is also the first frame of the next run.
public sealed record EvidenceCursor(string SourceHash, string Generation, string Plan, string Session,
    int Offset, DateTimeOffset Expires);
public sealed record EvidencePage<T>(EvidenceStatus Status, ImmutableArray<T> Items, int Total, EvidenceCursor? Next)
{
    public bool PageComplete => Status == EvidenceStatus.Ok && Next == null;
}

public static class Ma2Evidence
{
    public static EvidencePage<T> Page<T>(IReadOnlyList<T> items, string hash, string plan, EvidenceCursor? cursor = null,
        int limit = 12, string generation = "", string session = "")
    {
        var now = DateTimeOffset.UtcNow;
        if (limit is < 1 or > 64) return new(EvidenceStatus.Invalid, [], items.Count, null);
        if (cursor != null && (cursor.SourceHash != hash || cursor.Generation != generation || cursor.Plan != plan
            || cursor.Session != session || cursor.Expires <= now || cursor.Offset < 0 || cursor.Offset >= items.Count))
            return new(EvidenceStatus.Stale, [], items.Count, null);
        var offset = cursor?.Offset ?? 0;
        var page = ImmutableArray.CreateBuilder<T>();
        while (offset < items.Count && page.Count < limit) page.Add(items[offset++]);
        return new(EvidenceStatus.Ok, page.ToImmutable(), items.Count,
            offset < items.Count ? new(hash, generation, plan, session, offset, cursor?.Expires ?? now.AddMinutes(10)) : null);
    }
}
