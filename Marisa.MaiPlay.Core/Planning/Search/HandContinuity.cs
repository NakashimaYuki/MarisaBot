namespace MaiPlay.Core;

/// <summary>先按名义拍点建立跨段关系。选择哪只手、是否接受引导仍由实际占用和移动决定。</summary>
internal readonly record struct HandContinuity(bool TwoHandChord, double? PreviousPairedTime, ChartNote? Lead,
    int? ReturnFrom = null, int? KeepKeyFrom = null, double MixedInterval = 0)
{
    public static Dictionary<int, HandContinuity> Compile(IReadOnlyList<GameplayDemand> demands,
        double cadence = HumanMotionModel.DefaultPreferredStrikeIntervalSeconds)
    {
        var links = new Dictionary<int, HandContinuity>();
        var buttons = new Dictionary<(double Time, int Position), (ChartNote? Note, int Beat)>();
        var index = 0;
        double? lastPair = null;
        ChartNote? first = null, middle = null;
        var beats = demands.Where(d => d.Note.Kind != NoteKind.Slide).GroupBy(d => d.Start)
            .Select(g => g.Select(d => d.Note).ToArray()).ToArray();
        foreach (var notes in beats)
        {
            index++;
            var pair = notes.Length == 2 && notes.All(n => n.Kind == NoteKind.Tap) &&
                notes[0].StartPosition != notes[1].StartPosition;
            // 配置边界可能切开 A-B-A。只连接两次实际换键，双押、星头和长按都会中断。
            var single = notes is [{ Kind: NoteKind.Tap, IsStar: false } tap] ? tap : null;
            if (first != null && middle != null && single != null &&
                first.StartPosition == single.StartPosition && first.StartPosition != middle.StartPosition)
            {
                links[middle.Id] = links.GetValueOrDefault(middle.Id) with { ReturnFrom = first.Id };
                links[single.Id] = links.GetValueOrDefault(single.Id) with { ReturnFrom = middle.Id };
            }
            (first, middle) = (middle, single);
            foreach (var n in notes)
            {
                if (notes.Length == 2) links[n.Id] = new(true, pair ? lastPair : null, null);
                if (n.Kind != NoteKind.Tap) continue;
                var key = (Math.Round(n.Time, 7), n.StartPosition);
                if (!buttons.TryAdd(key, (n, index))) buttons[key] = default;
            }
            lastPair = pair ? notes[0].Time : null;
        }

        LinkMixedRhythms(beats, cadence, links);

        // 周围还有别的键时，留一手接下一列。孤立纵连照常比较双手交替，
        // 特别快的拍距也保留拆手偏好。按整列看前后，避免只保住头尾几拍。
        for (var i = 0; i < beats.Length; i++)
        {
            if (beats[i] is not [{ Kind: NoteKind.Tap } head]) continue;
            var end = i + 1;
            while (end < beats.Length && beats[end] is [{ Kind: NoteKind.Tap } next] &&
                   next.StartPosition == head.StartPosition && next.Time - beats[end - 1][0].Time <= 2 * cadence) end++;
            if (end == i + 1) continue;
            var busy = i > 0 && head.Time - beats[i - 1][0].Time <= 2 * cadence ||
                       end < beats.Length && beats[end][0].Time - beats[end - 1][0].Time <= 2 * cadence;
            // 前后双押都在纵连的两侧时，两只手各挪一键即可进出。
            // 至少左右各落两次才值得分侧，短复打仍由一手完成。
            bool Beside(ChartNote[] chord) => chord.Length == 2 &&
                chord[0].StartPosition != chord[1].StartPosition &&
                chord.All(n => n.Kind is NoteKind.Tap or NoteKind.Hold &&
                    Math.Abs(PatternAnalyzer.ButtonStep(head.StartPosition, n.StartPosition)) == 1);
            var close = end - i >= 4 && i > 0 && end < beats.Length &&
                Beside(beats[i - 1]) && Beside(beats[end]);
            if (busy && !close)
                for (var k = i + 1; k < end; k++)
                {
                    var n = beats[k][0];
                    var prev = beats[k - 1][0];
                    if (n.Time - prev.Time <= cadence * 2 / 3 + 1e-8) continue;
                    links[n.Id] = links.GetValueOrDefault(n.Id) with { KeepKeyFrom = prev.Id };
                }
            i = end - 1;
        }

        // 引导连接连续两拍的星头和原位复打，再从复打接入滑轨。
        // 中间插入别的拍点时，同键有可能已经属于另一条动作线，不能仅凭键号续接。
        foreach (var d in demands)
        {
            var n = d.Note;
            if (n.Kind != NoteKind.Slide || n.IsHeadless || n.SlidePath is not { IsWifi: false }) continue;
            var star = buttons.GetValueOrDefault((Math.Round(n.Time, 7), n.StartPosition));
            var launch = buttons.GetValueOrDefault((Math.Round(n.SlideStartTime, 7), n.StartPosition));
            if (star.Note is not { IsStar: true, IsDoubleStar: false } || launch.Note is null ||
                launch.Beat != star.Beat + 1) continue;
            links[launch.Note.Id] = links.GetValueOrDefault(launch.Note.Id) with { Lead = star.Note };
            links[n.Id] = new(false, null, launch.Note);
        }
        return links;
    }

    // 单手能逐拍回弹的等距单押中，至少两次从外键进内屏再回外键。
    // 夹音前后各看两拍，把进出内屏时的外键衔接也交给搜索。双押、星头、长按和变拍会断开。
    private static void LinkMixedRhythms(ChartNote[][] beats, double cadence, Dictionary<int, HandContinuity> links)
    {
        bool Single(int i) => beats[i] is [{ Kind: NoteKind.Tap, IsStar: false } or { Kind: NoteKind.Touch }];
        double Gap(int i) => beats[i][0].Time - beats[i - 1][0].Time;
        for (var i = 0; i + 1 < beats.Length; i++)
        {
            if (!Single(i) || !Single(i + 1)) continue;
            var step = Gap(i + 1);
            if (step < cadence - 1e-8 || step > 2 * cadence + 1e-8) continue;
            var end = i + 2;
            while (end < beats.Length && Single(end) && Math.Abs(Gap(end) - step) <= PlaybackSession.LogicStep) end++;
            const int context = 2;
            var previous = -1;
            var last = -1;
            for (var j = i + 1; j < end - 1; j++)
            {
                if (beats[j][0].Kind != NoteKind.Touch || beats[j - 1][0].Kind != NoteKind.Tap) continue;
                var start = j;
                while (j + 1 < end && beats[j + 1][0].Kind == NoteKind.Touch) j++;
                if (j + 1 == end) break;
                // 前后两组的外键衔接有重叠才连起来，长串点按两头的孤立 Touch 不互相影响。
                if (previous >= 0 && start - context <= last + context)
                {
                    for (var k = Math.Max(i, previous - context); k <= Math.Min(end - 1, j + context); k++)
                    {
                        var id = beats[k][0].Id;
                        links[id] = links.GetValueOrDefault(id) with { MixedInterval = step };
                    }
                }
                previous = start;
                last = j;
            }
            // 最后一拍也可能是新节奏的起拍。
            i = end - 2;
        }
    }
}
