using static MaiPlay.Core.ContactTrajectoryCompiler;

namespace MaiPlay.Core;

public static partial class HumanPlanner
{
    // 相邻长按可用横掌同压。另一手守外键时，同拍的普通 Touch 也可一掌覆盖。
    // 朝向取自区域中心连线。每个支点都要在整个按压时段内保持有效。
    private static void AddHoldClusters(Chart chart, HumanMotionModel model, Dictionary<int, Motion[]> alternatives)
    {
        var buttons = chart.Notes.Where(n => n.Kind == NoteKind.Hold).Select(n => n.Time).ToHashSet();
        foreach (var group in chart.Notes.Where(n => n.Kind == NoteKind.TouchHold ||
                     n.Kind == NoteKind.Touch && buttons.Contains(n.Time)).GroupBy(n => (n.Time, n.Kind)))
        {
            var targets = group.ToArray();
            if (targets.Length < 2) continue;
            var choices = new Dictionary<int, List<Motion>>();
            foreach (var (mid, palm, covered) in PalmGroups.Placements(targets))
            {
                var end = Math.Max(group.Key.Time + Pulse, covered.Max(n => n.EndTime));
                var motion = Prepare([new(group.Key.Time, mid, palm), new(end, mid, [])], model)
                    with { Profile = ContactProfile.Palm, Technique = group.Key.Kind == NoteKind.Touch ? "cluster-touch" : "cluster-hold" };
                foreach (var n in covered)
                {
                    if (!choices.TryGetValue(n.Id, out var list)) choices[n.Id] = list = [];
                    list.Add(motion);
                }
            }
            foreach (var (id, motions) in choices) alternatives[id] = motions.ToArray();
        }
    }

    private static bool HoldingTogether(Action? action, ChartNote note) =>
        action is { Technique: "cluster-hold" or "cluster-touch" } && action.Note.Kind == note.Kind &&
        action.Note.Time == note.Time &&
        action.End >= note.EndTime - Epsilon && action.Contact[0].Contacts.Any(c =>
            ContactMapper.AreasAt(c.Channel, new(action.Last.X + c.Offset.X, action.Last.Y + c.Offset.Y), c.Radius)
                .Contains(note.TouchArea));
}
