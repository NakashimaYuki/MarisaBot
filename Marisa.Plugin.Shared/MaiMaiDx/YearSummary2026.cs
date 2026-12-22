using System.Collections.Concurrent;
using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using Flurl.Http;
using Marisa.Configuration;
using Marisa.Plugin.Shared.Lxns;
using NLog;

namespace Marisa.Plugin.Shared.MaiMaiDx;

public static class YearSummary2026
{
    public const string StartDate = "2026-06-11";
    public const string EndDate = "2026-12-11";
    public const double VersionMonths = 6.0;
    public const int DefaultHeroFrameId = 550307;
    public const int MaxHighlightSongs = 4;
    public const int MaxAchievedPlates = 20;
    public const int MaxWishlistSongs = 3;
    public const int MaxWishlistAreas = 3;
    public const int MaxTargetPlates = 5;
    public const int MaxMessageLength = 300;
    public const int MaxTagLength = 24;

    public static readonly IReadOnlyList<YearSummaryHeroPreset> HeroPresets =
    [
        new(550307, "KALEIDXSCOPE -Ref:rain-"),
        new(550401, "プリズムちほー2"),
        new(550306, "KALEIDXSCOPE -PRiSM-"),
        new(550305, "KALEIDXSCOPE -プリズム-")
    ];

    public static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        WriteIndented = false
    };

    public static string Serialize<T>(T value) => JsonSerializer.Serialize(value, JsonOptions);

    public static T? Deserialize<T>(string json) => JsonSerializer.Deserialize<T>(json, JsonOptions);

    public static YearSummaryDraft CreateInitialDraft(
        YearSummaryPlayerProfile profile,
        YearSummaryTimeline timeline,
        YearSummaryPlateTotals? plateTotals)
    {
        return new YearSummaryDraft
        {
            HeroFrameId = DefaultHeroFrameId,
            Player = profile,
            Timeline = new YearSummaryTimeline
            {
                StartDate = StartDate,
                EndDate = EndDate,
                PlayCount = null,
                StartRating = timeline.StartRating,
                StartRatingDate = timeline.StartRatingDate,
                EndRating = timeline.EndRating ?? (profile.CurrentRating > 0 ? profile.CurrentRating : null),
                EndRatingDate = timeline.EndRatingDate,
                TrendPoints = timeline.TrendPoints ?? []
            },
            HighlightSongs = [],
            AchievedPlates = [],
            PlateTotals = plateTotals,
            Wishlist = new YearSummaryWishlist()
        };
    }

    public static YearSummaryDraft SanitizeDraft(YearSummaryDraft? input)
    {
        var draft = input ?? new YearSummaryDraft();
        draft.HeroFrameId = draft.HeroFrameId > 0 ? draft.HeroFrameId : DefaultHeroFrameId;
        draft.Player ??= new YearSummaryPlayerProfile();
        draft.Player.Nickname = TrimMax(draft.Player.Nickname, 32);
        draft.Player.Source = NormalizeSource(draft.Player.Source);
        draft.Player.TrophyName = TrimMax(draft.Player.TrophyName, 80);
        draft.Player.TrophyColor = NormalizeTrophyColor(draft.Player.TrophyColor);
        draft.Player.CurrentRating = Math.Clamp(draft.Player.CurrentRating, 0, 25000);

        draft.Timeline ??= new YearSummaryTimeline();
        draft.Timeline.StartDate = StartDate;
        draft.Timeline.EndDate = EndDate;
        if (draft.Timeline.PlayCount is < 0) draft.Timeline.PlayCount = 0;
        if (draft.Timeline.PlayCount is > 99999) draft.Timeline.PlayCount = 99999;
        if (draft.Timeline.StartRating is < 0 or > 25000) draft.Timeline.StartRating = null;
        if (draft.Timeline.EndRating is < 0 or > 25000) draft.Timeline.EndRating = null;
        draft.Timeline.StartRatingDate = TrimMax(draft.Timeline.StartRatingDate, 32);
        draft.Timeline.EndRatingDate = TrimMax(draft.Timeline.EndRatingDate, 32);
        draft.Timeline.TrendPoints = (draft.Timeline.TrendPoints ?? [])
            .Where(p => p != null && p.Rating is >= 0 and <= 25000 && !string.IsNullOrWhiteSpace(p.Date))
            .Take(120)
            .ToList();

        draft.HighlightSongs = (draft.HighlightSongs ?? [])
            .Take(MaxHighlightSongs)
            .Select(SanitizeHighlightSong)
            .ToList();

        draft.AchievedPlates = (draft.AchievedPlates ?? [])
            .Where(x => !string.IsNullOrWhiteSpace(x))
            .Select(x => x.Trim())
            .Distinct(StringComparer.Ordinal)
            .Take(MaxAchievedPlates)
            .ToList();

        draft.Wishlist ??= new YearSummaryWishlist();
        draft.Wishlist.Songs = (draft.Wishlist.Songs ?? [])
            .Where(s => s != null && !string.IsNullOrWhiteSpace(s.Title))
            .Take(MaxWishlistSongs)
            .Select(s => new YearSummaryWishlistSong
            {
                SongId = s.SongId,
                Title = TrimMax(s.Title, 80),
                Type = NormalizeChartType(s.Type),
                LevelIndex = Math.Clamp(s.LevelIndex, 0, 4),
                Level = TrimMax(s.Level, 10),
                Constant = Math.Clamp(s.Constant, 0, 16),
                CoverUrl = SanitizeAssetUrl(s.CoverUrl),
                Version = TrimMax(s.Version, 40)
            })
            .ToList();

        draft.Wishlist.Areas = (draft.Wishlist.Areas ?? [])
            .Where(a => a != null && !string.IsNullOrWhiteSpace(a.Name))
            .Take(MaxWishlistAreas)
            .Select(a => new YearSummaryWishlistArea
            {
                Id = a.Id,
                Name = TrimMax(a.Name, 60),
                JpName = TrimMax(a.JpName, 60),
                IconUrl = SanitizeAssetUrl(a.IconUrl)
            })
            .ToList();

        if (draft.Wishlist.Trophy != null && string.IsNullOrWhiteSpace(draft.Wishlist.Trophy.Name))
        {
            draft.Wishlist.Trophy = null;
        }
        else if (draft.Wishlist.Trophy != null)
        {
            draft.Wishlist.Trophy = new YearSummaryWishlistTrophy
            {
                Id = draft.Wishlist.Trophy.Id,
                Name = TrimMax(draft.Wishlist.Trophy.Name, 80),
                Color = NormalizeTrophyColor(draft.Wishlist.Trophy.Color),
                Description = TrimMax(draft.Wishlist.Trophy.Description, 160)
            };
        }

        draft.Wishlist.Frame = SanitizeAsset(draft.Wishlist.Frame);
        draft.Wishlist.Icon = SanitizeAsset(draft.Wishlist.Icon);
        draft.Wishlist.Message = TrimMax(draft.Wishlist.Message, MaxMessageLength);
        if (draft.Wishlist.TargetRating is < 0 or > 25000) draft.Wishlist.TargetRating = null;
        draft.Wishlist.TargetPlates = (draft.Wishlist.TargetPlates ?? [])
            .Where(x => !string.IsNullOrWhiteSpace(x))
            .Select(x => x.Trim())
            .Distinct(StringComparer.Ordinal)
            .Take(MaxTargetPlates)
            .ToList();

        return draft;

        static YearSummaryHighlightSong? SanitizeHighlightSong(YearSummaryHighlightSong? song)
        {
            if (song == null || string.IsNullOrWhiteSpace(song.Title)) return null;
            var ach = Math.Clamp(song.Achievement, 0, 101.0);
            var constant = Math.Clamp(song.Constant, 0, 16.0);
            var rating = song.Rating > 0 ? Math.Clamp(song.Rating, 0, 400) : SongScore.Ra(ach, constant, song.Fc);
            return new YearSummaryHighlightSong
            {
                SongId = song.SongId,
                Title = TrimMax(song.Title, 80),
                Type = NormalizeChartType(song.Type),
                LevelIndex = Math.Clamp(song.LevelIndex, 0, 4),
                Level = TrimMax(song.Level, 10),
                Constant = constant,
                Achievement = ach,
                Rank = string.IsNullOrWhiteSpace(song.Rank) ? SongScore.CalcRank(ach) : TrimMax(song.Rank, 12),
                Rating = rating,
                DxScore = Math.Max(0, song.DxScore),
                MaxDx = Math.Max(0, song.MaxDx),
                Fc = TrimMax(song.Fc, 10),
                Fs = TrimMax(song.Fs, 10),
                Tag = TrimMax(song.Tag, MaxTagLength),
                PlayCount = song.PlayCount is > 0 and <= 9999 ? song.PlayCount : null
            };
        }

        static YearSummaryWishlistAsset? SanitizeAsset(YearSummaryWishlistAsset? asset)
        {
            if (asset == null || string.IsNullOrWhiteSpace(asset.Name)) return null;
            return new YearSummaryWishlistAsset
            {
                Id = asset.Id,
                Name = TrimMax(asset.Name, 80),
                ImageUrl = SanitizeAssetUrl(asset.ImageUrl)
            };
        }

        static string TrimMax(string? value, int maxLen)
        {
            if (string.IsNullOrWhiteSpace(value)) return "";
            var trimmed = value.Trim();
            return trimmed.Length <= maxLen ? trimmed : trimmed[..maxLen];
        }

        static string NormalizeSource(string? source) => source?.ToLowerInvariant() switch
        {
            "lxns" => "lxns",
            "divingfish" => "divingfish",
            _ => "manual"
        };

        static string NormalizeChartType(string? type) =>
            string.Equals(type, "SD", StringComparison.OrdinalIgnoreCase) ? "SD" : "DX";

        static string NormalizeTrophyColor(string? color) => color switch
        {
            "Bronze" or "Silver" or "Gold" or "Rainbow" or "Normal" => color,
            _ => "Normal"
        };

        static string SanitizeAssetUrl(string? url)
        {
            if (string.IsNullOrWhiteSpace(url)) return "";
            var trimmed = url.Trim();
            if (trimmed.StartsWith("/assets/", StringComparison.Ordinal) ||
                trimmed.StartsWith("/Api/MaiMaiYearSummary/", StringComparison.Ordinal))
            {
                return trimmed;
            }
            return "";
        }
    }

    public static YearSummaryDraft MergeLiveProfileIntoSavedDraft(
        YearSummaryDraft saved,
        YearSummaryPlayerProfile liveProfile,
        YearSummaryTimeline liveTimeline,
        YearSummaryPlateTotals? liveTotals)
    {
        var merged = Deserialize<YearSummaryDraft>(Serialize(saved)) ?? new YearSummaryDraft();
        if (!string.IsNullOrWhiteSpace(liveProfile.Nickname))
        {
            merged.Player.Nickname = liveProfile.Nickname;
            merged.Player.Source = liveProfile.Source;
        }
        if (liveProfile.CurrentRating > 0) merged.Player.CurrentRating = liveProfile.CurrentRating;
        if (liveProfile.IconId is > 0) merged.Player.IconId = liveProfile.IconId;
        if (liveProfile.NamePlateId is > 0) merged.Player.NamePlateId = liveProfile.NamePlateId;
        if (liveProfile.FrameId is > 0) merged.Player.FrameId = liveProfile.FrameId;
        if (!string.IsNullOrWhiteSpace(liveProfile.TrophyName))
        {
            merged.Player.TrophyName = liveProfile.TrophyName;
            merged.Player.TrophyColor = liveProfile.TrophyColor;
        }
        if (liveProfile.CourseRank is > 0) merged.Player.CourseRank = liveProfile.CourseRank;
        if (liveProfile.ClassRank is > 0) merged.Player.ClassRank = liveProfile.ClassRank;
        if (liveProfile.Star is > 0) merged.Player.Star = liveProfile.Star;

        if (liveTimeline.TrendPoints.Count > 0)
        {
            merged.Timeline.TrendPoints = liveTimeline.TrendPoints;
            if (merged.Timeline.StartRating is null && liveTimeline.StartRating is > 0)
            {
                merged.Timeline.StartRating = liveTimeline.StartRating;
                merged.Timeline.StartRatingDate = liveTimeline.StartRatingDate;
            }
        }
        if (merged.Timeline.EndRating is null && liveProfile.CurrentRating > 0)
        {
            merged.Timeline.EndRating = liveProfile.CurrentRating;
            merged.Timeline.EndRatingDate = liveTimeline.EndRatingDate;
        }
        if (liveTotals != null)
        {
            merged.PlateTotals = liveTotals;
        }

        return SanitizeDraft(merged);
    }
}

public sealed record YearSummaryHeroPreset(int FrameId, string Label);

public sealed class YearSummaryDraft
{
    public int HeroFrameId { get; set; } = YearSummary2026.DefaultHeroFrameId;
    public YearSummaryPlayerProfile Player { get; set; } = new();
    public YearSummaryTimeline Timeline { get; set; } = new();
    public List<YearSummaryHighlightSong?> HighlightSongs { get; set; } = [];
    public List<string> AchievedPlates { get; set; } = [];
    public YearSummaryPlateTotals? PlateTotals { get; set; }
    public YearSummaryWishlist Wishlist { get; set; } = new();
}

public sealed class YearSummaryPlayerProfile
{
    public string Nickname { get; set; } = "";
    public string Source { get; set; } = "manual";
    public int CurrentRating { get; set; }
    public int? IconId { get; set; }
    public int? NamePlateId { get; set; }
    public int? FrameId { get; set; }
    public string TrophyName { get; set; } = "";
    public string TrophyColor { get; set; } = "Normal";
    public int? CourseRank { get; set; }
    public int? ClassRank { get; set; }
    public int? Star { get; set; }
}

public sealed class YearSummaryTimeline
{
    public string StartDate { get; set; } = YearSummary2026.StartDate;
    public string EndDate { get; set; } = YearSummary2026.EndDate;
    public int? PlayCount { get; set; }
    public int? StartRating { get; set; }
    public string StartRatingDate { get; set; } = "";
    public int? EndRating { get; set; }
    public string EndRatingDate { get; set; } = "";
    public List<YearSummaryTrendPoint> TrendPoints { get; set; } = [];
}

public sealed class YearSummaryTrendPoint
{
    public string Date { get; set; } = "";
    public int Rating { get; set; }
}

public sealed class YearSummaryHighlightSong
{
    public long SongId { get; set; }
    public string Title { get; set; } = "";
    public string Type { get; set; } = "DX";
    public int LevelIndex { get; set; } = 3;
    public string Level { get; set; } = "";
    public double Constant { get; set; }
    public double Achievement { get; set; }
    public string Rank { get; set; } = "";
    public int Rating { get; set; }
    public int DxScore { get; set; }
    public long MaxDx { get; set; }
    public string Fc { get; set; } = "";
    public string Fs { get; set; } = "";
    public string Tag { get; set; } = "";
    public int? PlayCount { get; set; }
}

public sealed class YearSummaryPlateTotals
{
    public int Kiwami { get; set; }
    public int KiwamiTotal { get; set; }
    public int Shou { get; set; }
    public int ShouTotal { get; set; }
    public int Kami { get; set; }
    public int KamiTotal { get; set; }
    public int Maimai { get; set; }
    public int MaimaiTotal { get; set; }
    public bool Hasha { get; set; }
}

public sealed class YearSummaryWishlist
{
    public List<YearSummaryWishlistSong> Songs { get; set; } = [];
    public List<YearSummaryWishlistArea> Areas { get; set; } = [];
    public YearSummaryWishlistTrophy? Trophy { get; set; }
    public YearSummaryWishlistAsset? Frame { get; set; }
    public YearSummaryWishlistAsset? Icon { get; set; }
    public string Message { get; set; } = "";
    public int? TargetRating { get; set; }
    public List<string> TargetPlates { get; set; } = [];
}

public sealed class YearSummaryWishlistSong
{
    public long SongId { get; set; }
    public string Title { get; set; } = "";
    public string Type { get; set; } = "DX";
    public int LevelIndex { get; set; } = 3;
    public string Level { get; set; } = "";
    public double Constant { get; set; }
    public string CoverUrl { get; set; } = "";
    public string Version { get; set; } = "CiRCLE";
}

public sealed class YearSummaryWishlistArea
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
    public string JpName { get; set; } = "";
    public string IconUrl { get; set; } = "";
}

public sealed class YearSummaryWishlistTrophy
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
    public string Color { get; set; } = "Normal";
    public string Description { get; set; } = "";
}

public sealed class YearSummaryWishlistAsset
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
    public string ImageUrl { get; set; } = "";
}

public sealed class YearSummaryPlateCatalogItem
{
    public string Key { get; set; } = "";
    public string Kanji { get; set; } = "";
    public string Tier { get; set; } = "";
    public string Image { get; set; } = "";
    public int SortOrder { get; set; }
    public bool Unlocked { get; set; }
    public bool IsNextVersion { get; set; }
}

public sealed class YearSummaryScoreOption
{
    public long SongId { get; set; }
    public string Title { get; set; } = "";
    public string Type { get; set; } = "DX";
    public int LevelIndex { get; set; }
    public string Level { get; set; } = "";
    public double Constant { get; set; }
    public double Achievement { get; set; }
    public string Rank { get; set; } = "";
    public int Rating { get; set; }
    public int DxScore { get; set; }
    public long MaxDx { get; set; }
    public string Fc { get; set; } = "";
    public string Fs { get; set; } = "";
}

public sealed class YearSummarySession
{
    public string Token { get; set; } = "";
    public long Qq { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset ExpiresAt { get; set; }
    public YearSummaryDraft Draft { get; set; } = new();
    public List<YearSummaryScoreOption> PlayerScores { get; set; } = [];
    public List<YearSummaryPlateCatalogItem> AllPlates { get; set; } = [];
    public bool HasSavedDraft { get; set; }
}

public sealed class YearSummarySessionPayload
{
    public string Token { get; set; } = "";
    public bool HasSavedDraft { get; set; }
    public YearSummaryDraft Draft { get; set; } = new();
    public List<YearSummaryScoreOption> PlayerScores { get; set; } = [];
    public List<YearSummaryPlateCatalogItem> AllPlates { get; set; } = [];
    public IReadOnlyList<YearSummaryHeroPreset> HeroPresets { get; set; } = YearSummary2026.HeroPresets;
}

public sealed class YearSummaryCatalogPayload
{
    public bool HasLocalCircleCatalog { get; set; }
    public List<CircleCatalogSong> CircleSongs { get; set; } = [];
    public List<YearSummaryWishlistArea> CircleAreas { get; set; } = [];
    public List<YearSummaryWishlistTrophy> Trophies { get; set; } = [];
    public List<YearSummaryWishlistAsset> Frames { get; set; } = [];
    public List<YearSummaryWishlistAsset> Icons { get; set; } = [];
    public List<YearSummaryPlateCatalogItem> AllPlates { get; set; } = [];
    public List<CnSongSearchItem> CnSongs { get; set; } = [];
    public IReadOnlyList<YearSummaryHeroPreset> HeroPresets { get; set; } = YearSummary2026.HeroPresets;
}

public sealed class CircleCatalogSong
{
    public long Id { get; set; }
    public string Title { get; set; } = "";
    public string Artist { get; set; } = "";
    public string Type { get; set; } = "DX";
    public string Version { get; set; } = "CiRCLE";
    public string Cover { get; set; } = "";
    public List<CircleCatalogChart> Charts { get; set; } = [];
}

public sealed class CircleCatalogChart
{
    public int LevelIndex { get; set; }
    public string Level { get; set; } = "";
    public double Constant { get; set; }
}

public sealed class CnSongSearchItem
{
    public long Id { get; set; }
    public string Title { get; set; } = "";
    public string Type { get; set; } = "DX";
    public string Version { get; set; } = "";
    public List<string> Levels { get; set; } = [];
    public List<double> Constants { get; set; } = [];
    public List<long> MaxDxList { get; set; } = [];
}

public sealed class LocalCircleCatalogFile
{
    public int SchemaVersion { get; set; } = 1;
    public string Version { get; set; } = "CiRCLE";
    public string GeneratedAt { get; set; } = "";
    public List<CircleCatalogSong> Songs { get; set; } = [];
    public List<LocalCircleAreaEntry> Areas { get; set; } = [];
    public List<LocalCircleTrophyEntry> Trophies { get; set; } = [];
    public List<LocalCircleAssetEntry> Frames { get; set; } = [];
    public List<LocalCircleAssetEntry> Icons { get; set; } = [];
    public List<LocalCirclePlateEntry> Plates { get; set; } = [];
}

public sealed class LocalCircleAreaEntry
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
    public string JpName { get; set; } = "";
    public string Icon { get; set; } = "";
}

public sealed class LocalCircleTrophyEntry
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
    public string Color { get; set; } = "Normal";
    public string Description { get; set; } = "";
}

public sealed class LocalCircleAssetEntry
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
    public string Image { get; set; } = "";
}

public sealed class LocalCirclePlateEntry
{
    public string Key { get; set; } = "";
    public string Kanji { get; set; } = "";
    public string Tier { get; set; } = "";
    public string Image { get; set; } = "";
}

public static class YearSummaryPlateCatalog
{
    private static readonly string[] CanonicalKanjis =
    [
        "彩", "镜", "宴", "双", "祝", "祭", "星", "宙", "煌", "爽", "华", "熊",
        "舞", "辉", "雪", "白", "堇", "紫", "樱", "桃", "晓", "橙", "檄", "超", "真"
    ];

    private static readonly (string Tier, PlateData.Threshold Threshold, int TierWeight)[] Tiers =
    [
        ("舞舞", new PlateData.Threshold(PlateData.Dimension.Fs, 4, "FDX"), 0),
        ("神", new PlateData.Threshold(PlateData.Dimension.Fc, 3, "AP"), 1),
        ("将", new PlateData.Threshold(PlateData.Dimension.Achievement, 12, "SSS"), 2),
        ("极", new PlateData.Threshold(PlateData.Dimension.Fc, 1, "FC"), 3)
    ];

    public static (List<YearSummaryPlateCatalogItem> Plates, YearSummaryPlateTotals Totals) Evaluate(
        IReadOnlyList<MaiMaiSong> songs,
        IReadOnlyDictionary<(long Id, int LevelIdx), SongScore>? scores,
        IReadOnlyList<LocalCirclePlateEntry>? nextVersionPlates = null)
    {
        var list = new List<YearSummaryPlateCatalogItem>(105);
        var totals = new YearSummaryPlateTotals
        {
            KiwamiTotal = CanonicalKanjis.Length,
            ShouTotal = CanonicalKanjis.Length - 1,
            KamiTotal = CanonicalKanjis.Length,
            MaimaiTotal = CanonicalKanjis.Length
        };

        var sortIndex = 0;
        foreach (var (tier, threshold, _) in Tiers)
        {
            foreach (var kanji in CanonicalKanjis)
            {
                if (kanji == "真" && tier == "将") continue;
                var selector = BuildPlateSelector(kanji);
                if (selector == null) continue;

                var query = new PlateData.Query([selector], threshold, [0, 1, 2, 3]);
                var image = PlateData.NamePlateImage(query);
                if (image == null) continue;

                var unlocked = scores != null && IsPlateUnlocked(query, songs, scores);
                if (unlocked)
                {
                    switch (tier)
                    {
                        case "极": totals.Kiwami++; break;
                        case "将": totals.Shou++; break;
                        case "神": totals.Kami++; break;
                        case "舞舞": totals.Maimai++; break;
                    }
                }

                list.Add(new YearSummaryPlateCatalogItem
                {
                    Key = kanji + tier,
                    Kanji = kanji,
                    Tier = tier,
                    Image = $"/assets/maimai/pic/plate/{image}",
                    SortOrder = sortIndex++,
                    Unlocked = unlocked
                });
            }
        }

        var hashaSelector = BuildPlateSelector("霸者");
        if (hashaSelector != null)
        {
            var hashaQuery = new PlateData.Query(
                [hashaSelector],
                new PlateData.Threshold(PlateData.Dimension.Achievement, 5, "A"),
                [0, 1, 2, 3, 4]);
            var hashaImage = PlateData.NamePlateImage(hashaQuery);
            if (hashaImage != null)
            {
                var unlocked = scores != null && IsPlateUnlocked(hashaQuery, songs, scores);
                totals.Hasha = unlocked;
                list.Add(new YearSummaryPlateCatalogItem
                {
                    Key = "霸者",
                    Kanji = "霸者",
                    Tier = "霸者",
                    Image = $"/assets/maimai/pic/plate/{hashaImage}",
                    SortOrder = sortIndex++,
                    Unlocked = unlocked
                });
            }
        }

        if (nextVersionPlates != null)
        {
            foreach (var p in nextVersionPlates)
            {
                if (string.IsNullOrWhiteSpace(p.Key) || list.Any(x => x.Key == p.Key)) continue;
                list.Add(new YearSummaryPlateCatalogItem
                {
                    Key = p.Key.Trim(),
                    Kanji = p.Kanji.Trim(),
                    Tier = p.Tier.Trim(),
                    Image = p.Image.Trim(),
                    SortOrder = sortIndex++,
                    Unlocked = false,
                    IsNextVersion = true
                });
            }
        }

        return (list, totals);
    }

    public static List<YearSummaryPlateCatalogItem> BuildStaticCatalog(IReadOnlyList<LocalCirclePlateEntry>? nextVersionPlates = null) =>
        Evaluate([], null, nextVersionPlates).Plates;

    private static PlateData.Selector.Plate? BuildPlateSelector(string kanji)
    {
        if (!PlateData.PlateVersionMap.TryGetValue(kanji, out var versions)) return null;
        var scope = kanji is "舞" or "霸者" ? PlateData.PlateScope.FinaleAndEarlier : PlateData.PlateScope.VersionGroup;
        var implied = kanji == "霸者" ? new PlateData.Threshold(PlateData.Dimension.Achievement, 5, "A") : null;
        return new PlateData.Selector.Plate(kanji, versions, scope, implied);
    }

    private static bool IsPlateUnlocked(
        PlateData.Query query,
        IReadOnlyList<MaiMaiSong> songs,
        IReadOnlyDictionary<(long Id, int LevelIdx), SongScore> scores)
    {
        var charts = PlateData.NamePlateCharts(query, songs);
        if (charts.Count == 0) return false;

        foreach (var (_, levelIdx, song) in charts)
        {
            if (!scores.TryGetValue((song.Id, levelIdx), out var score)) return false;
            if (PlateData.LevelOf(query.Threshold.Dim, score) < query.Threshold.Level) return false;
        }

        return true;
    }
}

public sealed class YearSummaryStore
{
    public static YearSummaryStore Default { get; } = new(() => Path.Combine(ResourceManager.TempPath, "maimai-year-summary-2026"));

    private readonly Func<string> _storageDirResolver;
    private readonly ConcurrentDictionary<string, YearSummarySession> _sessions = new(StringComparer.Ordinal);
    private readonly object _fileLock = new();

    public YearSummaryStore(string storageDirectory)
    {
        _storageDirResolver = () => storageDirectory;
    }

    public YearSummaryStore(Func<string> storageDirResolver)
    {
        _storageDirResolver = storageDirResolver;
    }

    public YearSummarySession CreateSession(
        long qq,
        YearSummaryDraft draft,
        List<YearSummaryScoreOption> playerScores,
        List<YearSummaryPlateCatalogItem> allPlates,
        bool hasSavedDraft,
        TimeSpan? ttl = null)
    {
        PruneExpiredSessions();
        var token = GenerateToken();
        var now = DateTimeOffset.UtcNow;
        var session = new YearSummarySession
        {
            Token = token,
            Qq = qq,
            CreatedAt = now,
            ExpiresAt = now + (ttl ?? TimeSpan.FromHours(24)),
            Draft = YearSummary2026.SanitizeDraft(draft),
            PlayerScores = playerScores,
            AllPlates = allPlates,
            HasSavedDraft = hasSavedDraft
        };
        _sessions[token] = session;
        return session;
    }

    public bool TryGetSession(string token, out YearSummarySession? session)
    {
        session = null;
        if (string.IsNullOrWhiteSpace(token)) return false;
        if (!_sessions.TryGetValue(token, out var existing)) return false;
        if (DateTimeOffset.UtcNow >= existing.ExpiresAt)
        {
            _sessions.TryRemove(token, out _);
            return false;
        }
        session = existing;
        return true;
    }

    public YearSummaryDraft? SaveSessionDraft(string token, YearSummaryDraft incoming)
    {
        if (!TryGetSession(token, out var session) || session == null) return null;
        var sanitized = YearSummary2026.SanitizeDraft(incoming);
        session.Draft = sanitized;
        session.HasSavedDraft = true;
        SaveDraft(session.Qq, sanitized);
        return sanitized;
    }

    public void SaveDraft(long qq, YearSummaryDraft draft)
    {
        var sanitized = YearSummary2026.SanitizeDraft(draft);
        var dir = _storageDirResolver();
        var path = Path.Combine(dir, $"{qq}.json");
        var tempPath = path + ".tmp";
        var json = YearSummary2026.Serialize(sanitized);

        lock (_fileLock)
        {
            Directory.CreateDirectory(dir);
            File.WriteAllText(tempPath, json);
            File.Move(tempPath, path, overwrite: true);
        }
    }

    public bool TryLoadDraft(long qq, out YearSummaryDraft? draft)
    {
        draft = null;
        var path = Path.Combine(_storageDirResolver(), $"{qq}.json");
        lock (_fileLock)
        {
            if (!File.Exists(path)) return false;
            try
            {
                var parsed = YearSummary2026.Deserialize<YearSummaryDraft>(File.ReadAllText(path));
                if (parsed == null) return false;
                draft = YearSummary2026.SanitizeDraft(parsed);
                return true;
            }
            catch
            {
                return false;
            }
        }
    }

    public bool DeleteDraft(long qq)
    {
        var path = Path.Combine(_storageDirResolver(), $"{qq}.json");
        lock (_fileLock)
        {
            if (!File.Exists(path)) return false;
            File.Delete(path);
            return true;
        }
    }

    private void PruneExpiredSessions()
    {
        var now = DateTimeOffset.UtcNow;
        foreach (var kv in _sessions)
        {
            if (now >= kv.Value.ExpiresAt) _sessions.TryRemove(kv.Key, out _);
        }
    }

    private static string GenerateToken()
    {
        var bytes = RandomNumberGenerator.GetBytes(18);
        return Convert.ToBase64String(bytes).Replace('+', '-').Replace('/', '_').TrimEnd('=');
    }
}

public static class LxnsYearSummaryFetcher
{
    private static readonly Logger Logger = LogManager.GetCurrentClassLogger();
    private const string BaseUrl = "https://maimai.lxns.net/api/v0/maimai";
    private const string UserBaseUrl = "https://maimai.lxns.net/api/v0/user/maimai";
    private const int Dx2026Version = 25500;

    public static async Task<(YearSummaryPlayerProfile? Profile, YearSummaryTimeline Timeline)> TryFetchForQqAsync(long qq)
    {
        var oauthProfile = await TryGetOAuthJsonWithOneRetryAsync(qq, $"{UserBaseUrl}/player");
        if (oauthProfile != null)
        {
            var parsed = ParseProfile(oauthProfile.Value);
            var trendDoc = await TryGetOAuthJsonWithOneRetryAsync(qq, $"{UserBaseUrl}/player/trend?version={Dx2026Version}");
            var timeline = BuildTimeline(trendDoc, parsed.CurrentRating);
            return (parsed, timeline);
        }

        var devToken = ConfigurationManager.Configuration.Lxns?.DevToken;
        if (!string.IsNullOrWhiteSpace(devToken))
        {
            var profile = await TryGetJsonAsync($"{BaseUrl}/player/qq/{qq}", devToken: devToken);
            if (profile != null)
            {
                var parsed = ParseProfile(profile.Value);
                var friendCode = ReadLongString(profile.Value, "friend_code");
                JsonElement? trendDoc = null;
                if (!string.IsNullOrEmpty(friendCode))
                {
                    trendDoc = await TryGetJsonAsync($"{BaseUrl}/player/{friendCode}/trend?version={Dx2026Version}", devToken: devToken);
                }
                return (parsed, BuildTimeline(trendDoc, parsed.CurrentRating));
            }
        }

        return (null, new YearSummaryTimeline());
    }

    public static async Task<(YearSummaryPlayerProfile? Profile, YearSummaryTimeline Timeline)> TryFetchByFriendCodeAsync(string friendCode)
    {
        var cleaned = new string(friendCode.Where(char.IsAsciiDigit).ToArray());
        if (cleaned.Length < 6) return (null, new YearSummaryTimeline());

        var devToken = ConfigurationManager.Configuration.Lxns?.DevToken;
        if (string.IsNullOrWhiteSpace(devToken)) return (null, new YearSummaryTimeline());

        var profile = await TryGetJsonAsync($"{BaseUrl}/player/{cleaned}", devToken: devToken);
        if (profile == null) return (null, new YearSummaryTimeline());

        var parsed = ParseProfile(profile.Value);
        var trendDoc = await TryGetJsonAsync($"{BaseUrl}/player/{cleaned}/trend?version={Dx2026Version}", devToken: devToken);
        return (parsed, BuildTimeline(trendDoc, parsed.CurrentRating));
    }

    public static YearSummaryTimeline BuildTimelineFromTrendJson(string trendJson, int currentRating)
    {
        using var doc = JsonDocument.Parse(trendJson);
        var root = doc.RootElement.TryGetProperty("data", out var data) ? data : doc.RootElement;
        return BuildTimeline(root, currentRating);
    }

    private static async Task<JsonElement?> TryGetOAuthJsonWithOneRetryAsync(long qq, string url)
    {
        for (var attempt = 0; attempt < 2; attempt++)
        {
            LxnsToken? token;
            try
            {
                token = await LxnsTokenStore.GetValidToken(qq);
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                Logger.Warn(
                    "Lxns YearSummary OAuth token fetch failed for qq={0} ({1}); falling back.",
                    LxnsTokenStore.MaskQq(qq),
                    e.GetType().Name);
                return null;
            }

            if (token == null) return null;

            try
            {
                using var resp = await url
                    .WithTimeout(12)
                    .AllowAnyHttpStatus()
                    .WithOAuthBearerToken(token.AccessToken)
                    .GetAsync();

                if (resp.StatusCode == (int)HttpStatusCode.Unauthorized)
                {
                    LxnsTokenStore.RemoveToken(qq);
                    if (attempt == 0)
                    {
                        Logger.Info(
                            "Lxns YearSummary OAuth request returned 401 for qq={0}; cleared cached access token and retrying once.",
                            LxnsTokenStore.MaskQq(qq));
                        continue;
                    }

                    return null;
                }

                // 403 及其他非 2xx 不清票、不重试
                if (resp.StatusCode is < 200 or >= 300) return null;

                var body = await resp.GetStringAsync();
                using var doc = JsonDocument.Parse(body);
                var root = doc.RootElement.TryGetProperty("data", out var data) ? data : doc.RootElement;
                return root.Clone();
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                return null;
            }
        }

        return null;
    }

    private static async Task<JsonElement?> TryGetJsonAsync(string url, string? bearer = null, string? devToken = null)
    {
        try
        {
            var req = url.WithTimeout(12).AllowAnyHttpStatus();
            if (!string.IsNullOrWhiteSpace(bearer)) req = req.WithOAuthBearerToken(bearer);
            else if (!string.IsNullOrWhiteSpace(devToken)) req = req.WithHeader("Authorization", devToken);

            using var resp = await req.GetAsync();
            if (resp.StatusCode is < 200 or >= 300) return null;
            var body = await resp.GetStringAsync();
            using var doc = JsonDocument.Parse(body);
            var root = doc.RootElement.TryGetProperty("data", out var data) ? data : doc.RootElement;
            return root.Clone();
        }
        catch
        {
            return null;
        }
    }

    private static YearSummaryPlayerProfile ParseProfile(JsonElement root)
    {
        var profile = new YearSummaryPlayerProfile
        {
            Source = "lxns",
            Nickname = ReadString(root, "name") ?? ReadString(root, "nickname") ?? "",
            CurrentRating = ReadInt(root, "rating") ?? 0,
            CourseRank = ReadInt(root, "course_rank"),
            ClassRank = ReadInt(root, "class_rank"),
            Star = ReadInt(root, "star"),
            IconId = ReadNestedInt(root, "icon", "id"),
            NamePlateId = ReadNestedInt(root, "name_plate", "id"),
            FrameId = ReadNestedInt(root, "frame", "id")
        };

        if (root.TryGetProperty("trophy", out var trophy) && trophy.ValueKind == JsonValueKind.Object)
        {
            profile.TrophyName = ReadString(trophy, "name") ?? "";
            profile.TrophyColor = ReadString(trophy, "color") ?? "Normal";
        }

        return profile;
    }

    private static YearSummaryTimeline BuildTimeline(JsonElement? trendRoot, int currentRating)
    {
        var timeline = new YearSummaryTimeline
        {
            StartDate = YearSummary2026.StartDate,
            EndDate = YearSummary2026.EndDate,
            EndRating = currentRating > 0 ? currentRating : null
        };

        if (trendRoot is not { ValueKind: JsonValueKind.Array } arr) return timeline;

        var rawPoints = new List<(DateTime Date, string DateText, int Rating)>();
        foreach (var item in arr.EnumerateArray())
        {
            var total = ReadInt(item, "total") ?? ReadInt(item, "rating");
            var dateStr = ReadString(item, "date") ?? ReadString(item, "upload_time");
            if (total is not > 0 || string.IsNullOrWhiteSpace(dateStr)) continue;
            if (!DateTimeOffset.TryParse(dateStr, System.Globalization.CultureInfo.InvariantCulture,
                    System.Globalization.DateTimeStyles.AssumeUniversal | System.Globalization.DateTimeStyles.AdjustToUniversal,
                    out var dto)) continue;
            var utcDate = dto.UtcDateTime.Date;
            rawPoints.Add((utcDate, utcDate.ToString("yyyy-MM-dd"), total.Value));
        }

        if (rawPoints.Count == 0) return timeline;

        var ordered = rawPoints
            .GroupBy(p => p.DateText)
            .Select(g => g.Last())
            .OrderBy(p => p.Date)
            .ToList();

        var startCutoff = new DateTime(2026, 6, 11);
        var inVersion = ordered.Where(p => p.Date >= startCutoff).ToList();
        var selected = inVersion.Count > 0 ? inVersion : ordered;

        var first = selected[0];
        var last = selected[^1];
        timeline.StartRating = first.Rating;
        timeline.StartRatingDate = first.DateText;
        timeline.EndRating = currentRating > 0 ? currentRating : last.Rating;
        timeline.EndRatingDate = last.DateText;
        timeline.TrendPoints = Downsample(selected, 40)
            .Select(p => new YearSummaryTrendPoint { Date = p.DateText, Rating = p.Rating })
            .ToList();

        return timeline;

        static List<(DateTime Date, string DateText, int Rating)> Downsample(
            List<(DateTime Date, string DateText, int Rating)> points, int maxPoints)
        {
            if (points.Count <= maxPoints) return points;
            var result = new List<(DateTime, string, int)>(maxPoints);
            var step = (double)(points.Count - 1) / (maxPoints - 1);
            for (var i = 0; i < maxPoints; i++)
            {
                result.Add(points[(int)Math.Round(i * step)]);
            }
            return result;
        }
    }

    private static string? ReadString(JsonElement el, string prop) =>
        el.TryGetProperty(prop, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static string? ReadLongString(JsonElement el, string prop)
    {
        if (!el.TryGetProperty(prop, out var v)) return null;
        return v.ValueKind switch
        {
            JsonValueKind.Number => v.GetInt64().ToString(),
            JsonValueKind.String => v.GetString(),
            _ => null
        };
    }

    private static int? ReadInt(JsonElement el, string prop)
    {
        if (!el.TryGetProperty(prop, out var v)) return null;
        return v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var n) ? n : null;
    }

    private static int? ReadNestedInt(JsonElement el, string objProp, string childProp) =>
        el.TryGetProperty(objProp, out var child) && child.ValueKind == JsonValueKind.Object
            ? ReadInt(child, childProp)
            : null;
}

public sealed class CircleCatalogService
{
    public static CircleCatalogService Default { get; } = new(() => Path.Combine(ResourceManager.ResourcePath, "summary2026", "circle_catalog.json"));

    private static readonly IReadOnlyList<YearSummaryWishlistArea> FallbackCircleAreas =
    [
        new() { Id = 600001, Name = "CiRCLE区域", JpName = "CiRCLEちほー" },
        new() { Id = 600002, Name = "可爱区域2", JpName = "キュートちほー2" },
        new() { Id = 600003, Name = "高天原区域2", JpName = "タカマガハラちほー2" },
        new() { Id = 600004, Name = "7sRef区域5", JpName = "7sRefちほー5" },
        new() { Id = 600051, Name = "蔚蓝档案区域", JpName = "ブルーアーカイブちほー" },
        new() { Id = 600052, Name = "东方Project区域", JpName = "東方Projectちほー" },
        new() { Id = 600053, Name = "世界计划区域", JpName = "プロジェクトセカイちほー" }
    ];

    private readonly Func<string> _localCatalogPathResolver;
    private readonly SemaphoreSlim _remoteLock = new(1, 1);

    private DateTime _cachedLocalMtimeUtc;
    private LocalCircleCatalogFile? _cachedLocal;

    private DateTimeOffset _remoteCachedAt = DateTimeOffset.MinValue;
    private List<CircleCatalogSong> _remoteCircleSongs = [];
    private List<YearSummaryWishlistTrophy> _remoteTrophies = [];
    private List<YearSummaryWishlistAsset> _remoteFrames = [];
    private List<YearSummaryWishlistAsset> _remoteIcons = [];

    public CircleCatalogService(string localCatalogPath)
    {
        _localCatalogPathResolver = () => localCatalogPath;
    }

    public CircleCatalogService(Func<string> localCatalogPathResolver)
    {
        _localCatalogPathResolver = localCatalogPathResolver;
    }

    public async Task<YearSummaryCatalogPayload> GetCatalogAsync(IReadOnlyList<MaiMaiSong> cnSongs, bool allowRemoteFetch = true)
    {
        var local = LoadLocalIfPresent();
        if (allowRemoteFetch)
        {
            await EnsureRemoteCachedAsync(needSongs: local?.Songs is not { Count: > 0 });
        }

        var circleSongs = local?.Songs is { Count: > 0 } ? local.Songs : _remoteCircleSongs;

        var areas = local?.Areas is { Count: > 0 }
            ? local.Areas.Select(a => new YearSummaryWishlistArea
            {
                Id = a.Id,
                Name = a.Name,
                JpName = a.JpName,
                IconUrl = a.Icon
            }).ToList()
            : FallbackCircleAreas.ToList();

        var trophies = MergeById(
            local?.Trophies.Select(t => new YearSummaryWishlistTrophy { Id = t.Id, Name = t.Name, Color = t.Color, Description = t.Description }),
            _remoteTrophies,
            t => t.Id);

        var frames = MergeById(
            local?.Frames.Select(f => new YearSummaryWishlistAsset { Id = f.Id, Name = f.Name, ImageUrl = f.Image }),
            _remoteFrames,
            f => f.Id);

        var icons = MergeById(
            local?.Icons.Select(i => new YearSummaryWishlistAsset { Id = i.Id, Name = i.Name, ImageUrl = i.Image }),
            _remoteIcons,
            i => i.Id);

        var plates = YearSummaryPlateCatalog.BuildStaticCatalog(local?.Plates);

        var cnSongItems = cnSongs
            .Where(s => s.Id < 100000)
            .Select(s => new CnSongSearchItem
            {
                Id = s.Id,
                Title = s.Title,
                Type = s.Type,
                Version = s.Version,
                Levels = s.Levels.ToList(),
                Constants = s.Constants.ToList(),
                MaxDxList = s.Charts.Select(c => c.Notes.Sum() * 3L).ToList()
            })
            .ToList();

        return new YearSummaryCatalogPayload
        {
            HasLocalCircleCatalog = local != null,
            CircleSongs = circleSongs,
            CircleAreas = areas,
            Trophies = trophies,
            Frames = frames,
            Icons = icons,
            AllPlates = plates,
            CnSongs = cnSongItems
        };
    }

    public LocalCircleCatalogFile? LoadLocalIfPresent()
    {
        var path = _localCatalogPathResolver();
        if (!File.Exists(path))
        {
            _cachedLocal = null;
            return null;
        }

        var mtime = File.GetLastWriteTimeUtc(path);
        if (_cachedLocal != null && mtime == _cachedLocalMtimeUtc) return _cachedLocal;

        try
        {
            var parsed = YearSummary2026.Deserialize<LocalCircleCatalogFile>(File.ReadAllText(path));
            _cachedLocal = parsed;
            _cachedLocalMtimeUtc = mtime;
            return parsed;
        }
        catch
        {
            return _cachedLocal;
        }
    }

    private async Task EnsureRemoteCachedAsync(bool needSongs)
    {
        var fresh = DateTimeOffset.UtcNow - _remoteCachedAt < TimeSpan.FromHours(6);
        if (fresh && (!needSongs || _remoteCircleSongs.Count > 0) && _remoteFrames.Count > 0) return;

        await _remoteLock.WaitAsync();
        try
        {
            fresh = DateTimeOffset.UtcNow - _remoteCachedAt < TimeSpan.FromHours(6);
            if (fresh && (!needSongs || _remoteCircleSongs.Count > 0) && _remoteFrames.Count > 0) return;

            var tasks = new List<Task>();
            if (needSongs && _remoteCircleSongs.Count == 0) tasks.Add(FetchRemoteCircleSongsAsync());
            if (_remoteTrophies.Count == 0) tasks.Add(FetchRemoteTrophiesAsync());
            if (_remoteFrames.Count == 0) tasks.Add(FetchRemoteFramesAsync());
            if (_remoteIcons.Count == 0) tasks.Add(FetchRemoteIconsAsync());

            await Task.WhenAll(tasks);
            _remoteCachedAt = DateTimeOffset.UtcNow;
        }
        finally
        {
            _remoteLock.Release();
        }
    }

    private async Task FetchRemoteCircleSongsAsync()
    {
        try
        {
            var body = await "https://dp4p6x0xfi5o9.cloudfront.net/maimai/data.json"
                .WithHeader("User-Agent", "MarisaBot/1.0")
                .WithTimeout(15)
                .GetStringAsync();
            using var doc = JsonDocument.Parse(body);
            if (!doc.RootElement.TryGetProperty("songs", out var songsArr)) return;

            var result = new List<CircleCatalogSong>();
            long fallbackId = 900001;
            foreach (var s in songsArr.EnumerateArray())
            {
                var version = s.TryGetProperty("version", out var v) ? v.GetString() ?? "" : "";
                if (!version.Contains("CiRCLE", StringComparison.OrdinalIgnoreCase)) continue;

                var title = s.TryGetProperty("title", out var t) ? t.GetString() ?? "" : "";
                if (string.IsNullOrWhiteSpace(title)) continue;

                var artist = s.TryGetProperty("artist", out var a) ? a.GetString() ?? "" : "";
                var imageName = s.TryGetProperty("imageName", out var img) ? img.GetString() ?? "" : "";
                var coverUrl = !string.IsNullOrWhiteSpace(imageName)
                    ? $"/Api/MaiMaiYearSummary/ExternalCover?name={Uri.EscapeDataString(imageName)}"
                    : "";

                var dxCharts = new List<CircleCatalogChart>();
                var sdCharts = new List<CircleCatalogChart>();
                if (s.TryGetProperty("sheets", out var sheets) && sheets.ValueKind == JsonValueKind.Array)
                {
                    foreach (var sh in sheets.EnumerateArray())
                    {
                        var shType = sh.TryGetProperty("type", out var tp) ? tp.GetString() ?? "" : "";
                        var diff = sh.TryGetProperty("difficulty", out var df) ? df.GetString() ?? "" : "";
                        var levelIdx = diff switch
                        {
                            "basic" => 0,
                            "advanced" => 1,
                            "expert" => 2,
                            "master" => 3,
                            "remaster" => 4,
                            _ => -1
                        };
                        if (levelIdx < 0) continue;

                        var level = sh.TryGetProperty("level", out var lv) ? lv.GetString() ?? "" : "";
                        var constant = sh.TryGetProperty("internalLevelValue", out var cv) && cv.ValueKind == JsonValueKind.Number
                            ? cv.GetDouble()
                            : 0;
                        var entry = new CircleCatalogChart { LevelIndex = levelIdx, Level = level, Constant = constant };
                        if (shType == "dx") dxCharts.Add(entry);
                        else if (shType == "std") sdCharts.Add(entry);
                    }
                }

                if (dxCharts.Count > 0)
                {
                    result.Add(new CircleCatalogSong
                    {
                        Id = fallbackId++,
                        Title = title,
                        Artist = artist,
                        Type = "DX",
                        Version = version,
                        Cover = coverUrl,
                        Charts = dxCharts.OrderBy(c => c.LevelIndex).ToList()
                    });
                }
                else if (sdCharts.Count > 0)
                {
                    result.Add(new CircleCatalogSong
                    {
                        Id = fallbackId++,
                        Title = title,
                        Artist = artist,
                        Type = "SD",
                        Version = version,
                        Cover = coverUrl,
                        Charts = sdCharts.OrderBy(c => c.LevelIndex).ToList()
                    });
                }
            }

            _remoteCircleSongs = result;
        }
        catch
        {
            // Keep existing cache or empty fallback when offline.
        }
    }

    private async Task FetchRemoteTrophiesAsync()
    {
        try
        {
            var body = await "https://maimai.lxns.net/api/v0/maimai/trophy/list"
                .WithHeader("User-Agent", "MarisaBot/1.0")
                .WithTimeout(12)
                .GetStringAsync();
            using var doc = JsonDocument.Parse(body);
            if (!doc.RootElement.TryGetProperty("trophies", out var arr)) return;

            var list = new List<YearSummaryWishlistTrophy>();
            foreach (var item in arr.EnumerateArray())
            {
                var id = item.TryGetProperty("id", out var iv) && iv.TryGetInt32(out var n) ? n : 0;
                var name = item.TryGetProperty("name", out var nv) ? nv.GetString() ?? "" : "";
                var color = item.TryGetProperty("color", out var cv) ? cv.GetString() ?? "Normal" : "Normal";
                var description = item.TryGetProperty("description", out var dv) ? dv.GetString() ?? "" : "";
                if (id > 0 && !string.IsNullOrWhiteSpace(name))
                {
                    list.Add(new YearSummaryWishlistTrophy { Id = id, Name = name, Color = color, Description = description });
                }
            }
            _remoteTrophies = list;
        }
        catch
        {
        }
    }

    private async Task FetchRemoteFramesAsync()
    {
        try
        {
            var body = await "https://maimai.lxns.net/api/v0/maimai/frame/list"
                .WithHeader("User-Agent", "MarisaBot/1.0")
                .WithTimeout(12)
                .GetStringAsync();
            using var doc = JsonDocument.Parse(body);
            if (!doc.RootElement.TryGetProperty("frames", out var arr)) return;

            var list = new List<YearSummaryWishlistAsset>();
            foreach (var item in arr.EnumerateArray())
            {
                var id = item.TryGetProperty("id", out var iv) && iv.TryGetInt32(out var n) ? n : 0;
                var name = item.TryGetProperty("name", out var nv) ? nv.GetString() ?? "" : "";
                if (id > 0 && !string.IsNullOrWhiteSpace(name))
                {
                    list.Add(new YearSummaryWishlistAsset
                    {
                        Id = id,
                        Name = name,
                        ImageUrl = ""
                    });
                }
            }
            _remoteFrames = list;
        }
        catch
        {
        }
    }

    private async Task FetchRemoteIconsAsync()
    {
        try
        {
            var body = await "https://maimai.lxns.net/api/v0/maimai/icon/list"
                .WithHeader("User-Agent", "MarisaBot/1.0")
                .WithTimeout(12)
                .GetStringAsync();
            using var doc = JsonDocument.Parse(body);
            if (!doc.RootElement.TryGetProperty("icons", out var arr)) return;

            var list = new List<YearSummaryWishlistAsset>();
            foreach (var item in arr.EnumerateArray())
            {
                var id = item.TryGetProperty("id", out var iv) && iv.TryGetInt32(out var n) ? n : 0;
                var name = item.TryGetProperty("name", out var nv) ? nv.GetString() ?? "" : "";
                if (id > 0 && !string.IsNullOrWhiteSpace(name))
                {
                    list.Add(new YearSummaryWishlistAsset
                    {
                        Id = id,
                        Name = name,
                        ImageUrl = ""
                    });
                }
            }
            _remoteIcons = list;
        }
        catch
        {
        }
    }

    private static List<T> MergeById<T>(IEnumerable<T>? primary, IEnumerable<T> secondary, Func<T, int> keySelector)
    {
        var seen = new HashSet<int>();
        var result = new List<T>();
        if (primary != null)
        {
            foreach (var item in primary)
            {
                if (seen.Add(keySelector(item))) result.Add(item);
            }
        }
        foreach (var item in secondary)
        {
            if (seen.Add(keySelector(item))) result.Add(item);
        }
        return result;
    }
}
