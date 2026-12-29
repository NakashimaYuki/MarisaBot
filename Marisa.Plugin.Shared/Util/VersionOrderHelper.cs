using System.Text.RegularExpressions;
using Marisa.Plugin.Shared.Chunithm;

namespace Marisa.Plugin.Shared.Util;

public static class VersionOrderHelper
{
    private static readonly string[] ChuVersionOrder =
    [
        "CHUNITHM", "CHUNITHM PLUS", "CHUNITHM AIR", "CHUNITHM AIR PLUS",
        "CHUNITHM STAR", "CHUNITHM STAR PLUS", "CHUNITHM AMAZON", "CHUNITHM AMAZON PLUS",
        "CHUNITHM CRYSTAL", "CHUNITHM CRYSTAL PLUS", "CHUNITHM PARADISE",
        "CHUNITHM PARADISE LOST", "CHUNITHM NEW!!", "CHUNITHM NEW PLUS!!",
        "CHUNITHM SUN", "CHUNITHM SUN PLUS", "CHUNITHM LUMINOUS", "CHUNITHM LUMINOUS PLUS",
        "CHUNITHM VERSE", "CHUNITHM XVERSE", "CHUNITHM XVERSEX", "CHUNITHM MATE"
    ];

    public static string NormalizeChunithmVersion(string version)
    {
        var name = Regex.Replace(version.Trim(), @"\s+", " ");
        return Regex.Replace(name, " ?- ?", "").ToUpperInvariant();
    }

    public static int ChunithmVersionIndex(string version) =>
        Array.IndexOf(ChuVersionOrder, NormalizeChunithmVersion(version));

    public static string[] BuildVersionList<TSong>(IEnumerable<TSong> songs, Func<TSong, string> versionSelector, Func<TSong, long> idSelector)
    {
        var isChunithm = typeof(TSong) == typeof(ChunithmSong);
        return [.. songs
            .Where(song => !string.IsNullOrWhiteSpace(versionSelector(song)))
            .GroupBy(song => isChunithm ? NormalizeChunithmVersion(versionSelector(song)) : versionSelector(song),
                StringComparer.OrdinalIgnoreCase)
            .Select(group => new VersionGroup(versionSelector(group.First()), [.. group.Select(idSelector).OrderBy(id => id)]))
            .OrderBy(group => SortIndex(group.Name))
            .ThenBy(group => group, VersionGroupComparer.Instance)
            .Select(group => group.Name)];

        int SortIndex(string name)
        {
            var index = isChunithm ? ChunithmVersionIndex(name) : -1;
            return index < 0 ? int.MaxValue : index;
        }
    }

    private sealed record VersionGroup(string Name, long[] OrderedIds)
    {
        public long MajorityId => OrderedIds[(OrderedIds.Length - 1) / 2];

        public double AverageId => OrderedIds.Average(id => (double)id);

        public long MinId => OrderedIds[0];
    }

    private sealed class VersionGroupComparer : IComparer<VersionGroup>
    {
        public static readonly VersionGroupComparer Instance = new();

        public int Compare(VersionGroup? x, VersionGroup? y)
        {
            if (ReferenceEquals(x, y)) return 0;
            if (x is null) return -1;
            if (y is null) return 1;

            var result = x.MajorityId.CompareTo(y.MajorityId);
            if (result != 0) return result;

            result = x.AverageId.CompareTo(y.AverageId);
            if (result != 0) return result;

            result = x.MinId.CompareTo(y.MinId);
            if (result != 0) return result;

            return StringComparer.OrdinalIgnoreCase.Compare(x.Name, y.Name);
        }
    }
}
