namespace MaiPlay.Core;

/// <summary>比较两手交换长按与配套动作后的站位，保留连续接触和整条星的分段。</summary>
internal static class HoldExchange
{
    internal static HandPlan Improve(HandPlan plan, HumanMotionModel model, CancellationToken token)
    {
        var notes = plan.Chart.Notes;
        var handled = new HashSet<int>();
        var cadence = model.PreferredStrikeIntervalSeconds;
        foreach (var n in notes.Where(n => n.Kind is NoteKind.TouchHold or NoteKind.Hold && n.Duration > cadence))
        {
            token.ThrowIfCancellationRequested();
            if (handled.Contains(n.Id) || plan.Strokes.FirstOrDefault(s => s.NoteId == n.Id) is not
                { Technique: HandTechnique.Strike } anchor) continue;
            var other = plan.Strokes.Where(s => s.Hand != anchor.Hand && s.Start < anchor.End && s.End > anchor.Start).ToArray();
            var center = n.TouchArea == "C" && other.Any(s => s.Technique is HandTechnique.Slide or HandTechnique.Rotation);
            var paired = other.FirstOrDefault(s => notes[s.NoteId].Kind is NoteKind.TouchHold or NoteKind.Hold &&
                Math.Min(anchor.End, s.End) - Math.Max(anchor.Start, s.Start) >= cadence);
            // 长条接同侧的下一根时，两次长按之间的空隙常由前一根尾拍决定。
            var relay = n.Kind == NoteKind.Hold && other.Length >= 2 &&
                other.All(s => notes[s.NoteId].Kind == NoteKind.Tap &&
                    notes[s.NoteId].StartPosition == notes[other[0].NoteId].StartPosition) &&
                plan.Strokes.Any(s => s.Hand != anchor.Hand && notes[s.NoteId].Kind == NoteKind.Hold &&
                    Math.Abs(notes[s.NoteId].EndTime - n.Time) < 1e-7);
            if (!center && paired == null && !relay) continue;
            if (paired != null || relay)
            {
                var at = paired == null ? other[0].Start :
                    (Math.Min(anchor.End, paired.End) + Math.Max(anchor.Start, paired.Start)) / 2;
                if (HumanMotionModel.PositionAt(plan.Replay.TrackFor(HandSide.Left)!.Frames, at).X <=
                    HumanMotionModel.PositionAt(plan.Replay.TrackFor(HandSide.Right)!.Frames, at).X) continue;
            }

            // 补尾和重按不可只换前半。把相互重叠的动作一起取出，两端都在离屏空档接回原轨。
            var first = anchor.Start;
            var last = anchor.End;
            var ids = new HashSet<int>();
            PlannedStroke[] group;
            while (true)
            {
                group = plan.Strokes.Where(s => s.Start < last && s.End > first || ids.Contains(s.NoteId)).ToArray();
                var count = ids.Count;
                ids.UnionWith(group.Select(s => s.NoteId));
                var begin = group.Min(s => s.Start);
                var end = group.Max(s => s.End);
                if (count == ids.Count && first == begin && last == end) break;
                first = begin;
                last = end;
            }
            // 连续换锁时，中间一对看起来交叉，整体对调却会让前后两对都反手。
            if (paired != null && group.Count(s => notes[s.NoteId].Kind is NoteKind.Hold or NoteKind.TouchHold) > 2)
                continue;
            // 整掌带到的其它触区仍由同一动作负责，只禁止把连续扫拆到两只手上。
            if (plan.Strokes.Any(s => s.SweepFromNoteId is { } from && ids.Contains(from) != ids.Contains(s.NoteId))) continue;
            handled.UnionWith(ids);
            var candidate = Exchange(plan, group, ids, model, token);
            if (candidate == null) continue;
            // 双手分别守在左右时，优先消除整段反手。转圈则按实际前臂、手腕和掌面距离比较。
            if ((paired != null || relay) && candidate.Diagnostics!.Movement.ProjectedCrossingSeconds <
                plan.Diagnostics!.Movement.ProjectedCrossingSeconds ||
                center && TechniqueVerification.LessOverlap(plan, candidate, first - cadence, last + cadence))
                plan = candidate;
        }
        return plan;
    }

    private static HandPlan? Exchange(HandPlan plan, PlannedStroke[] group, HashSet<int> ids, HumanMotionModel model,
        CancellationToken token)
    {
        var tracks = new Dictionary<HandSide, HandFrame[]>();
        var actions = new List<PlannedStroke>();
        foreach (var track in plan.Tracks)
        {
            var hand = track.Hand == HandSide.Left ? HandSide.Right : HandSide.Left;
            var swap = group.Where(s => s.Hand == track.Hand).Select(s => s with { Hand = hand }).ToArray();
            var part = track.Frames.Where(f => f.Time >= swap[0].Start && f.Time <= swap[^1].End).ToArray();
            if (part.Length < 2 || part[0].Time != swap[0].Start || part[^1].Time != swap[^1].End ||
                part[^1].Contacts.Count > 0) return null;
            // 进入长按前仍有一拍时，允许在原先的头判窗口内落得稍晚，不能瞬移或改变上一拍。
            if (plan.Chart.Notes[swap[0].NoteId].Kind is NoteKind.TouchHold or NoteKind.Hold &&
                part[1].Time == swap[0].End && plan.Strokes.LastOrDefault(s => s.Hand == hand &&
                    s.End <= swap[0].Start && !ids.Contains(s.NoteId)) is { } previous)
            {
                var from = HumanMotionModel.PositionAt(plan.Replay.TrackFor(hand)!.Frames, previous.End);
                var travel = model.Geometry.DistanceMillimeters(from, part[0].Position) / model.MaxSpeedMillimetersPerSecond;
                var latest = plan.Chart.Notes[swap[0].NoteId].Time + HeadJudgements.TapCriticalWindow - PlaybackSession.LogicStep;
                var flight = Math.Max(PlaybackSession.LogicStep,
                    Math.Clamp(latest - previous.End, travel * (1 + 1e-8), 1.5 * travel));
                var depart = previous.End;
                if (swap[0].Start - flight < depart && previous is { Technique: HandTechnique.Strike, SweepFromNoteId: null } &&
                    plan.Chart.Notes[previous.NoteId] is { Kind: NoteKind.Hold } lead &&
                    !plan.Diagnostics!.CoveredDemands.Any(c => c.ActionDemandIds.Contains(lead.Id)))
                {
                    var prior = plan.Replay.TrackFor(hand)!.Frames.Where(f => f.Time >= previous.Start && f.Time <= previous.End).ToArray();
                    var release = Math.Max(swap[0].Start - flight, lead.EndTime - Math.Min(model.PreferredStrikeIntervalSeconds, .1 * lead.Duration));
                    if (prior.Length == 2 && release < depart && release > previous.Start)
                    {
                        depart = release;
                        ids.Add(lead.Id);
                        actions.Add(previous with { End = release });
                        part = [prior[0], prior[1] with { Time = release }, .. part];
                    }
                }
                var start = Math.Max(swap[0].Start, depart + flight);
                if (start >= swap[0].End) return null;
                var index = Array.FindIndex(part, f => f.Time == swap[0].Start);
                part[index] = part[index] with { Time = start };
                swap[0] = swap[0] with { Start = start };
            }
            tracks.Add(hand, part);
            actions.AddRange(swap);
        }
        var joined = TechniqueVerification.Join(plan, ids, h => tracks[h], model);
        return joined == null ? null : TechniqueVerification.Replace(plan, joined, actions, model, token);
    }
}
