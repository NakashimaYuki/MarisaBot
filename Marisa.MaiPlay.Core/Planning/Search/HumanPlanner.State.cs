namespace MaiPlay.Core;

public static partial class HumanPlanner
{
    private readonly record struct SweepKey(ChartPoint From, double Departure, HandFrame[] Contact,
        double Start, int Direction, InputChannel Channel);
    private sealed record Action(int DemandId, ChartNote Note, HandSide Hand, InputChannel Channel,
        HandFrame[] Contact, ChartPoint ApproachPosition, double ApproachTime, int? SweepFromNoteId,
        double Start, double End, string Technique, int Pattern, int Direction, int Branch, ContactProfile Profile)
    {
        public bool Continues => SweepFromNoteId.HasValue;
        public bool ContinuesSlide { get; init; }
        public bool FullSlide { get; init; }
        public bool GuidedStrike { get; init; }
        public ContactPoint[]? FullPath { get; init; }
        public Dictionary<SweepKey, HandFrame[]>? SweepCache { get; init; }
        private HandFrame[]? _frames;
        public ChartPoint Last => Contact[^1].Position;
        // 剪枝只需要时位与成本；后续衔接或实际回放用到时才展开轨迹。
        public HandFrame[] Frames => _frames ??= BuildFrames();
        public HandFrame[] CollisionFrames => Continues ? Frames : Contact;

        public ChartPoint PositionAt(double time)
        {
            if (time >= Start) return HumanMotionModel.PositionAt(Contact, time);
            if (time <= ApproachTime) return ApproachPosition;
            return Continues ? HumanMotionModel.PositionAt(Frames, time) :
                ChartPoint.Lerp(ApproachPosition, Contact[0].Position, (time - ApproachTime) / (Start - ApproachTime));
        }

        private HandFrame[] BuildFrames()
        {
            if (ContinuesSlide) return Contact;
            if (SweepCache is null) return [new(ApproachTime, ApproachPosition, []), .. Contact];
            // 同一段扫弧可由不同的前驱分工到达，展开后只读共享。
            var key = new SweepKey(ApproachPosition, ApproachTime, Contact, Start, Direction, Channel);
            if (SweepCache.TryGetValue(key, out var cached)) return cached;
            var count = Math.Max(2, (int)Math.Ceiling((Start - ApproachTime) * PlaybackSession.LogicHz));
            var frames = new HandFrame[count + Contact.Length];
            SweepArc(frames.AsSpan(0, count), ApproachPosition, ApproachTime, Contact[0], Direction, Channel);
            Contact.CopyTo(frames, count);
            return SweepCache[key] = frames;
        }
    }

    private sealed record State(Action? Left, Action? Right, bool Crossed, int Skipped, double Cost,
        State? Parent, Action? Added, GameplayDemand? Gap)
    {
        public CoveredDemand? Covered { get; init; }
    }

    private sealed record Motion(HandFrame[] Frames, double Cost, bool Feasible,
        ContactProfile Profile = ContactProfile.Fingertips, bool FullSlide = false, double? ReleaseBy = null, string? Technique = null,
        ContactPoint[]? FullPath = null);

    // 剪枝只比较参与后续衔接的字段，避免复制两个包含大量可空值的宽键。
    private readonly struct ActionKey(Action? action) : IEquatable<ActionKey>
    {
        private readonly Action? _action = action;
        private static ChartPoint Approach(Action a) => a.Continues
            && a.Channel == InputChannel.Button ? Ring(Math.Atan2(a.ApproachPosition.Y, a.ApproachPosition.X)) : a.ApproachPosition;
        public bool Equals(ActionKey other)
        {
            var a = _action;
            var b = other._action;
            return ReferenceEquals(a, b) || a != null && b != null && ReferenceEquals(a.Contact, b.Contact) &&
                a.DemandId == b.DemandId && a.Start == b.Start && a.End == b.End && a.Direction == b.Direction &&
                a.Pattern == b.Pattern && a.Branch == b.Branch && a.ApproachTime == b.ApproachTime &&
                a.Profile == b.Profile && a.FullSlide == b.FullSlide && a.ContinuesSlide == b.ContinuesSlide &&
                a.GuidedStrike == b.GuidedStrike && Approach(a) == Approach(b);
        }
        public override bool Equals(object? obj) => obj is ActionKey other && Equals(other);
        public override int GetHashCode() => _action is { } a ? HashCode.Combine(a.Contact, a.ApproachTime, a.Direction) : 0;
    }

    private sealed record PassResult(PreparedSearch Search, IReadOnlyDictionary<int, double?>? Hints,
        IReadOnlySet<int>? StrikeOnly, bool Refine, bool Recovery, HandPlan Plan);
    private sealed record PreparedSearch(Dictionary<int, Motion[]> Motions, IReadOnlyList<PatternSegment> Patterns,
        HumanMotionModel Model, IReadOnlyDictionary<int, HandContinuity> Continuity)
    {
        public List<PassResult> Passes { get; } = [];
        public (PassResult Pass, List<State>[] Beams)? Previous { get; set; }
        public IReadOnlySet<int>? CompactChords { get; init; }
        public IReadOnlySet<int>? TimedStrikes { get; init; }
        public TechniquePhrase[] Phrases { get; } = Patterns.Select(p => new TechniquePhrase(p, Model, Continuity)).ToArray();
        public Dictionary<int, Motion> SweepMotions { get; } = new();
        public Dictionary<int, double[]> ButtonTimes { get; } = Patterns.SelectMany(p => p.Demands)
            .Where(d => d.Channel == InputChannel.Button).GroupBy(d => d.Note.StartPosition)
            .ToDictionary(g => g.Key, g => g.Select(d => d.Start).Order().ToArray());
        public Dictionary<(HandFrame[] From, HandFrame[] To), bool> SweepInterference { get; } = new();
        public Dictionary<SweepKey, HandFrame[]> SweepCache { get; } = new();
        public Dictionary<(HandFrame[] Frames, double Shift), HandFrame[]> ShiftedContacts { get; } = new();
        public Dictionary<HandFrame[], (IReadOnlyList<InputEvent> Inputs, Dictionary<int, bool> Results)> SingleCoverage { get; } = new();
        public Dictionary<int, Motion> FullSlides { get; init; } = new();
        public Dictionary<int, int> PreviousSlide { get; init; } = new();
        public Dictionary<int, ChartNote> ChainTails { get; init; } = new();
        public Dictionary<int, GameplayDemand[][]> TailInputs { get; init; } = new();
        public Dictionary<int, Motion[]> ExtraMotions { get; init; } = new();
    }
}
