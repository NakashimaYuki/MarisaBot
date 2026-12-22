namespace MaiPlay.Core;

public enum ChartMirror { None, Vertical, Horizontal, Both }

public static class ChartMirroring
{
    public static Chart Mirror(this Chart chart, ChartMirror mode)
    {
        if (mode == ChartMirror.None) return chart;
        // 以 1～8 为下标。D/E 从正上方开始编号，比按键和 A/B 偏半格。
        var (buttons, gaps) = mode switch
        {
            ChartMirror.Vertical => ("43218765", "54321876"),
            ChartMirror.Horizontal => ("87654321", "18765432"),
            ChartMirror.Both => ("56781234", "56781234"),
            _ => throw new ArgumentOutOfRangeException(nameof(mode))
        };
        int Key(int position) => buttons[position - 1] - '0';

        // Simai 的 < > 表示屏幕上的左右方向，起点换到下半圈时顺逆时针含义也会换。
        string Shape(string shape) => (mode, shape) switch
        {
            (ChartMirror.Horizontal or ChartMirror.Both, "<") => ">",
            (ChartMirror.Horizontal or ChartMirror.Both, ">") => "<",
            (ChartMirror.Both, _) => shape,
            (_, "p") => "q", (_, "q") => "p",
            (_, "pp") => "qq", (_, "qq") => "pp",
            (_, "s") => "z", (_, "z") => "s",
            _ => shape
        };

        SlidePath Path(SlidePath path) => new(
            path.Segments.Select(s => new SlideSegment(Shape(s.Shape), Key(s.Start), Key(s.End),
                s.Via == 0 ? 0 : Key(s.Via))).ToArray(),
            path.SegmentWeights.Select(weight => (double?)weight).ToArray());

        ChartNote Transform(ChartNote note)
        {
            if (note.TouchArea == "C") return note;
            if (note.TouchArea is [var group, var digit])
            {
                var position = (group is 'D' or 'E' ? gaps : buttons)[digit - '1'] - '0';
                return note with { StartPosition = position, EndPosition = position, TouchArea = $"{group}{position}" };
            }
            return note with
            {
                StartPosition = Key(note.StartPosition), EndPosition = Key(note.EndPosition),
                SlidePath = note.SlidePath is { } path ? Path(path) : null
            };
        }

        // 保留原文、音符编号和时间，手顺搜索与回放都读取变换后的结构化位置。
        return chart with { Notes = chart.Notes.Select(Transform).ToArray() };
    }
}
