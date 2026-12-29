using Marisa.Plugin.Shared.Util.SongDb;

namespace Marisa.Plugin.Shared.MaiMaiDx;

/// <summary>
///     Single ranked entry in a player's True Break 50 (<c>mai 真绝赞50</c>) table.
/// </summary>
public sealed record TrueBreak50Entry(
    int Rank,
    SongScore Score,
    MaiMaiSong Song,
    MaiMaiSongChart Chart,
    double Constant,
    int TrueBreakCount,
    int TotalBreakCount,
    bool IsFallbackTotalBreak);

/// <summary>
///     Aggregated calculation result for <c>mai 真绝赞50</c>.
/// </summary>
public sealed record TrueBreak50Result(
    IReadOnlyList<TrueBreak50Entry> Top50,
    int Top50TrueBreakTotal,
    int Total101ChartCount,
    int All101TrueBreakTotal,
    int SkippedMissingMa2Count = 0);

/// <summary>
///     Pure calculator for <c>mai 真绝赞50</c>: ranks a player's non-utage 101.0000% (AP+) charts
///     by true break note count (plain break tap/star/hold excluding EX breaks and break slides).
/// </summary>
public static class TrueBreak50Calculator
{
    public const double ApPlusAchievementThreshold = 101.0 - 1e-6;
    public const int DefaultLimit = 50;

    /// <summary>
    ///     All maimai versions released strictly before FESTiVAL (when EX-Break and Break-Slide notes
    ///     were introduced). For these versions, every break note is a true break note, so total break
    ///     count from song metadata is an exact fallback when the <c>.ma2</c> file is unavailable.
    /// </summary>
    private static readonly HashSet<string> PreFestivalVersions = new(StringComparer.OrdinalIgnoreCase)
    {
        "maimai",
        "maimai PLUS",
        "maimai GreeN",
        "maimai GreeN PLUS",
        "maimai ORANGE",
        "maimai ORANGE PLUS",
        "maimai PiNK",
        "maimai PiNK PLUS",
        "maimai MURASAKi",
        "maimai MURASAKi PLUS",
        "maimai MiLK",
        "MiLK PLUS",
        "maimai MiLK PLUS",
        "maimai FiNALE",
        "maimai でらっくす",
        "maimai でらっくす PLUS",
        "舞萌DX",
        "maimai でらっくす Splash",
        "maimai でらっくす Splash PLUS",
        "舞萌DX 2021",
        "maimai でらっくす UNiVERSE",
        "maimai でらっくす UNiVERSE PLUS",
        "舞萌DX 2022"
    };

    public static bool IsPreFestivalVersion(string? version) =>
        !string.IsNullOrWhiteSpace(version) && PreFestivalVersions.Contains(version.Trim());

    /// <summary>
    ///     Extracts the total break note count from a <see cref="MaiMaiSongChart" />.
    ///     In DivingFish metadata, <c>Notes</c> is <c>[tap, hold, slide, break]</c> (SD) or
    ///     <c>[tap, hold, slide, touch, break]</c> (DX), so the last element is always the break count.
    /// </summary>
    public static int GetChartBreakNoteCount(MaiMaiSongChart? chart)
    {
        if (chart is null || chart.Notes.Count < 4) return 0;
        var raw = chart.Notes[^1];
        return raw > 0 ? (int)raw : 0;
    }

    public static TrueBreak50Result Calculate(
        IEnumerable<SongScore> scores,
        SongDb<MaiMaiSong> songDb,
        Ma2ChartCatalog? catalog = null,
        int limit = DefaultLimit)
    {
        ArgumentNullException.ThrowIfNull(scores);
        ArgumentNullException.ThrowIfNull(songDb);

        var snapshot = catalog?.Capture();
        return CalculateCore(scores, songDb.SongIndexer, (id, level) => snapshot?.Score(id, level) is { } score
            ? (score.TrueBreakCount, score.TotalBreakCount) : null, limit,
            (id, level) => snapshot?.ResolveChart(id, level, null, out _) == EvidenceStatus.Ambiguous);
    }

    public static TrueBreak50Result Calculate(
        IEnumerable<SongScore> scores,
        IReadOnlyDictionary<long, MaiMaiSong> songsById,
        Func<long, int, Ma2ChartFeatureSummary?>? featureLookup = null,
        int limit = DefaultLimit)
        => CalculateCore(scores, songsById, (id, level) => featureLookup?.Invoke(id, level) is { } f
            ? (f.TrueBreakCount, f.TotalBreakCount) : null, limit);

    private static TrueBreak50Result CalculateCore(IEnumerable<SongScore> scores,
        IReadOnlyDictionary<long, MaiMaiSong> songsById, Func<long, int, (int TrueBreakCount, int TotalBreakCount)?> featureLookup,
        int limit, Func<long, int, bool>? ambiguous = null)
    {
        ArgumentNullException.ThrowIfNull(scores);
        ArgumentNullException.ThrowIfNull(songsById);

        var maxItems = Math.Max(0, limit);

        // Deduplicate by (SongId, LevelIdx), retaining the highest achievement record.
        var bestByChart = new Dictionary<(long SongId, int LevelIdx), SongScore>();
        foreach (var score in scores)
        {
            if (score is null) continue;
            if (score.Id >= 100000) continue;
            if (score.LevelIdx is < 0 or > 4) continue;
            if (score.Achievement < ApPlusAchievementThreshold) continue;

            var key = (score.Id, score.LevelIdx);
            if (!bestByChart.TryGetValue(key, out var existing) || score.Achievement > existing.Achievement)
            {
                bestByChart[key] = score;
            }
        }

        var candidates = new List<TrueBreak50Entry>(bestByChart.Count);
        var total101ChartCount = 0;
        var skippedMissingMa2Count = 0;

        foreach (var ((songId, levelIdx), score) in bestByChart)
        {
            if (!songsById.TryGetValue(songId, out var song)) continue;
            if (song.Id >= 100000) continue;
            if (levelIdx < 0 || levelIdx >= song.Charts.Count) continue;

            total101ChartCount++;
            var chart = song.Charts[levelIdx];
            var chartBreakNotes = GetChartBreakNoteCount(chart);
            var constant = levelIdx < song.Constants.Count && song.Constants[levelIdx] > 0
                ? song.Constants[levelIdx]
                : score.Constant;

            var counts = featureLookup(song.Id, levelIdx);
            int trueBreakCount;
            int totalBreakCount;
            bool isFallback;

            if (counts is { } feature)
            {
                trueBreakCount = feature.TrueBreakCount;
                totalBreakCount = feature.TotalBreakCount > 0 ? feature.TotalBreakCount : chartBreakNotes;
                isFallback = false;
            }
            else if (ambiguous?.Invoke(songId, levelIdx) != true && IsPreFestivalVersion(song.Info?.From ?? song.Version))
            {
                totalBreakCount = chartBreakNotes;
                trueBreakCount = chartBreakNotes;
                isFallback = true;
            }
            else
            {
                skippedMissingMa2Count++;
                continue;
            }

            candidates.Add(new TrueBreak50Entry(
                Rank: 0,
                Score: score,
                Song: song,
                Chart: chart,
                Constant: constant,
                TrueBreakCount: trueBreakCount,
                TotalBreakCount: totalBreakCount,
                IsFallbackTotalBreak: isFallback));
        }

        var sorted = candidates
            .OrderByDescending(e => e.TrueBreakCount)
            .ThenByDescending(e => e.Constant)
            .ThenBy(e => e.Song.Id)
            .ThenByDescending(e => e.Score.LevelIdx)
            .ToList();

        var all101TrueBreakTotal = sorted.Sum(e => e.TrueBreakCount);

        var topCount = Math.Min(maxItems, sorted.Count);
        var top50 = new List<TrueBreak50Entry>(topCount);
        var top50Total = 0;

        for (var i = 0; i < topCount; i++)
        {
            var ranked = sorted[i] with { Rank = i + 1 };
            top50.Add(ranked);
            top50Total += ranked.TrueBreakCount;
        }

        return new TrueBreak50Result(
            Top50: top50,
            Top50TrueBreakTotal: top50Total,
            Total101ChartCount: total101ChartCount,
            All101TrueBreakTotal: all101TrueBreakTotal,
            SkippedMissingMa2Count: skippedMissingMa2Count);
    }
}
