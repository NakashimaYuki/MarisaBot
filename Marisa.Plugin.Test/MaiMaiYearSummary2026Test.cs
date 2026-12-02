using System;
using System.Collections.Generic;
using System.Dynamic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Marisa.Plugin.Shared.MaiMaiDx;
using Newtonsoft.Json;
using NUnit.Framework;

namespace Marisa.Plugin.Test;

public class MaiMaiYearSummary2026Test
{
    [Test]
    public void CreateInitialDraft_UsesFixedDatesAndEmptyHighlightAndAchievedPlates()
    {
        var profile = new YearSummaryPlayerProfile
        {
            Nickname = "示例玩家",
            Source = "lxns",
            CurrentRating = 16367,
            IconId = 550101,
            NamePlateId = 409102
        };
        var timeline = new YearSummaryTimeline
        {
            StartRating = 16234,
            StartRatingDate = "2026-06-16",
            EndRating = 16367,
            EndRatingDate = "2026-11-27"
        };

        var draft = YearSummary2026.CreateInitialDraft(profile, timeline, null);

        Assert.That(draft.HeroFrameId, Is.EqualTo(YearSummary2026.DefaultHeroFrameId));
        Assert.That(draft.Timeline.StartDate, Is.EqualTo("2026-06-11"));
        Assert.That(draft.Timeline.EndDate, Is.EqualTo("2026-12-11"));
        Assert.That(draft.Timeline.PlayCount, Is.Null);
        Assert.That(draft.HighlightSongs, Is.Empty);
        Assert.That(draft.AchievedPlates, Is.Empty);
    }

    [Test]
    public void SanitizeDraft_EnforcesFixedDatesLimitsAndSafeUrls()
    {
        var raw = new YearSummaryDraft
        {
            HeroFrameId = -1,
            Player = new YearSummaryPlayerProfile
            {
                Nickname = new string('A', 60),
                Source = "unknown",
                CurrentRating = 99999,
                TrophyColor = "InvalidColor"
            },
            Timeline = new YearSummaryTimeline
            {
                StartDate = "2020-01-01",
                EndDate = "2030-01-01",
                PlayCount = -5,
                StartRating = 30000,
                EndRating = 16367
            },
            HighlightSongs =
            [
                new() { SongId = 1, Title = "Song 1", Constant = 14.8, Achievement = 100.5263, Tag = new string('评', 40) },
                null,
                new() { SongId = 2, Title = "Song 2", Constant = 14.2, Achievement = 100.1 },
                new() { SongId = 3, Title = "Song 3", Constant = 13.8, Achievement = 99.8 },
                new() { SongId = 4, Title = "Song 4", Constant = 13.5, Achievement = 99.2 },
                new() { SongId = 5, Title = "Overflow", Constant = 13.0, Achievement = 99.0 }
            ],
            AchievedPlates = ["彩极", "彩极", "祝将"],
            Wishlist = new YearSummaryWishlist
            {
                Songs =
                [
                    new() { Title = "W1", CoverUrl = "javascript:alert(1)" },
                    new() { Title = "W2", CoverUrl = "/assets/maimai/summary2026/covers/11905.png" },
                    new() { Title = "W3", CoverUrl = "/Api/MaiMaiYearSummary/ExternalCover?name=abc.png" },
                    new() { Title = "W4", CoverUrl = "https://evil.example/a.png" }
                ],
                Areas =
                [
                    new() { Id = 600051, Name = "蔚蓝档案区域", IconUrl = "https://evil.example/x.png" },
                    new() { Id = 600003, Name = "高天原区域2", IconUrl = "/assets/maimai/summary2026/areas/600003.png" }
                ],
                Message = new string('字', 350),
                TargetPlates = ["彩舞舞", "星舞舞", "祝舞舞", "祭舞舞", "宴舞舞", "双舞舞"]
            }
        };

        var sanitized = YearSummary2026.SanitizeDraft(raw);

        Assert.That(sanitized.HeroFrameId, Is.EqualTo(YearSummary2026.DefaultHeroFrameId));
        Assert.That(sanitized.Player.Nickname.Length, Is.EqualTo(32));
        Assert.That(sanitized.Player.Source, Is.EqualTo("manual"));
        Assert.That(sanitized.Player.CurrentRating, Is.EqualTo(25000));
        Assert.That(sanitized.Player.TrophyColor, Is.EqualTo("Normal"));
        Assert.That(sanitized.Timeline.StartDate, Is.EqualTo("2026-06-11"));
        Assert.That(sanitized.Timeline.EndDate, Is.EqualTo("2026-12-11"));
        Assert.That(sanitized.Timeline.PlayCount, Is.EqualTo(0));
        Assert.That(sanitized.Timeline.StartRating, Is.Null);
        Assert.That(sanitized.HighlightSongs.Count, Is.EqualTo(4));
        Assert.That(sanitized.HighlightSongs[0]!.Tag.Length, Is.EqualTo(24));
        Assert.That(sanitized.HighlightSongs[0]!.Rating, Is.EqualTo(333));
        Assert.That(sanitized.AchievedPlates, Is.EqualTo(new[] { "彩极", "祝将" }));
        Assert.That(sanitized.Wishlist.Songs.Count, Is.EqualTo(3));
        Assert.That(sanitized.Wishlist.Songs[0].CoverUrl, Is.EqualTo(""));
        Assert.That(sanitized.Wishlist.Songs[1].CoverUrl, Is.EqualTo("/assets/maimai/summary2026/covers/11905.png"));
        Assert.That(sanitized.Wishlist.Songs[2].CoverUrl, Is.EqualTo("/Api/MaiMaiYearSummary/ExternalCover?name=abc.png"));
        Assert.That(sanitized.Wishlist.Areas[0].IconUrl, Is.EqualTo(""));
        Assert.That(sanitized.Wishlist.Areas[1].IconUrl, Is.EqualTo("/assets/maimai/summary2026/areas/600003.png"));
        Assert.That(sanitized.Wishlist.Message.Length, Is.EqualTo(300));
        Assert.That(sanitized.Wishlist.TargetPlates.Count, Is.EqualTo(5));
    }

    [Test]
    public void MergeLiveProfileIntoSavedDraft_PreservesUserEditsAndRefreshesProfile()
    {
        var saved = new YearSummaryDraft
        {
            HeroFrameId = 550401,
            Player = new YearSummaryPlayerProfile { Nickname = "旧昵称", Source = "lxns", CurrentRating = 16200 },
            Timeline = new YearSummaryTimeline { PlayCount = 808, StartRating = 16100, EndRating = 16300 },
            AchievedPlates = ["彩极"],
            Wishlist = new YearSummaryWishlist { Message = "下版本继续加油", TargetRating = 16500 }
        };
        var liveProfile = new YearSummaryPlayerProfile
        {
            Nickname = "新昵称",
            Source = "lxns",
            CurrentRating = 16367,
            IconId = 550101,
            TrophyName = "New Trophy",
            TrophyColor = "Gold"
        };
        var liveTimeline = new YearSummaryTimeline
        {
            StartRating = 16050,
            EndRating = 16367,
            TrendPoints =
            [
                new() { Date = "2026-06-15", Rating = 16050 },
                new() { Date = "2026-11-28", Rating = 16367 }
            ]
        };

        var merged = YearSummary2026.MergeLiveProfileIntoSavedDraft(saved, liveProfile, liveTimeline, null);

        Assert.That(merged.HeroFrameId, Is.EqualTo(550401));
        Assert.That(merged.Player.Nickname, Is.EqualTo("新昵称"));
        Assert.That(merged.Player.CurrentRating, Is.EqualTo(16367));
        Assert.That(merged.Player.TrophyName, Is.EqualTo("New Trophy"));
        Assert.That(merged.Timeline.PlayCount, Is.EqualTo(808));
        Assert.That(merged.Timeline.StartRating, Is.EqualTo(16100));
        Assert.That(merged.Timeline.TrendPoints.Count, Is.EqualTo(2));
        Assert.That(merged.AchievedPlates, Is.EqualTo(new[] { "彩极" }));
        Assert.That(merged.Wishlist.Message, Is.EqualTo("下版本继续加油"));
    }

    [Test]
    public void PlateCatalog_EvaluatesCanonical100PlatesAndUnlocksEarnedOnes()
    {
        var song = CreateSyntheticSong(11999, "Test PRiSM PLUS Song", "maimai でらっくす PRiSM PLUS");
        var scores = new Dictionary<(long Id, int LevelIdx), SongScore>
        {
            [(11999, 0)] = new() { Id = 11999, LevelIdx = 0, Achievement = 100.5, Fc = "fc" },
            [(11999, 1)] = new() { Id = 11999, LevelIdx = 1, Achievement = 100.5, Fc = "fc" },
            [(11999, 2)] = new() { Id = 11999, LevelIdx = 2, Achievement = 100.5, Fc = "fc" },
            [(11999, 3)] = new() { Id = 11999, LevelIdx = 3, Achievement = 100.2, Fc = "fc" }
        };

        var (plates, totals) = YearSummaryPlateCatalog.Evaluate([song], scores);

        Assert.That(plates.Count, Is.EqualTo(100));
        Assert.That(plates.Any(p => p.Key == "真将"), Is.False);
        Assert.That(totals.KiwamiTotal, Is.EqualTo(25));
        Assert.That(totals.ShouTotal, Is.EqualTo(24));
        Assert.That(totals.KamiTotal, Is.EqualTo(25));
        Assert.That(totals.MaimaiTotal, Is.EqualTo(25));
        Assert.That(plates.Single(p => p.Key == "彩极").Unlocked, Is.True);
        Assert.That(plates.Single(p => p.Key == "彩将").Unlocked, Is.True);
        Assert.That(plates.Single(p => p.Key == "彩神").Unlocked, Is.False);
        Assert.That(totals.Kiwami, Is.EqualTo(1));
        Assert.That(totals.Shou, Is.EqualTo(1));
    }

    [Test]
    public void Store_SavesLoadsAndExpiresSessionsCorrectly()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "marisa-ys-test-" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new YearSummaryStore(tempDir);
            var draft = YearSummary2026.CreateInitialDraft(
                new YearSummaryPlayerProfile { Nickname = "测试玩家", Source = "lxns", CurrentRating = 16000 },
                new YearSummaryTimeline(),
                null);

            var session = store.CreateSession(10000001, draft, [], [], false, TimeSpan.FromMinutes(10));
            Assert.That(store.TryGetSession(session.Token, out var loadedSession), Is.True);
            Assert.That(loadedSession!.Qq, Is.EqualTo(10000001));

            draft.Timeline.PlayCount = 420;
            draft.AchievedPlates = ["彩极"];
            var saved = store.SaveSessionDraft(session.Token, draft);
            Assert.That(saved, Is.Not.Null);
            Assert.That(store.TryLoadDraft(10000001, out var persisted), Is.True);
            Assert.That(persisted!.Timeline.PlayCount, Is.EqualTo(420));
            Assert.That(persisted.AchievedPlates, Is.EqualTo(new[] { "彩极" }));

            var expired = store.CreateSession(10000001, draft, [], [], true, TimeSpan.FromMilliseconds(-10));
            Assert.That(store.TryGetSession(expired.Token, out _), Is.False);

            Assert.That(store.DeleteDraft(10000001), Is.True);
            Assert.That(store.TryLoadDraft(10000001, out _), Is.False);
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
        }
    }

    [Test]
    public void LxnsTrendParser_FiltersVersionWindowAndExtractsEndpoints()
    {
        const string json = """
        {
          "success": true,
          "data": [
            { "total": 16100, "date": "2026-05-01T12:00:00Z" },
            { "total": 16234, "date": "2026-06-16T08:00:00Z" },
            { "total": 16240, "date": "2026-06-16T18:00:00Z" },
            { "total": 16310, "date": "2026-09-01T10:00:00Z" },
            { "total": 16367, "date": "2026-11-27T10:00:00Z" }
          ]
        }
        """;

        var timeline = LxnsYearSummaryFetcher.BuildTimelineFromTrendJson(json, 16367);

        Assert.That(timeline.StartRating, Is.EqualTo(16240));
        Assert.That(timeline.StartRatingDate, Is.EqualTo("2026-06-16"));
        Assert.That(timeline.EndRating, Is.EqualTo(16367));
        Assert.That(timeline.EndRatingDate, Is.EqualTo("2026-11-27"));
        Assert.That(timeline.TrendPoints.Count, Is.EqualTo(3));
    }

    [Test]
    public async Task CircleCatalogService_LoadsLocalCircleCatalogAndNextVersionPlates()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "marisa-circle-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        var catalogPath = Path.Combine(tempDir, "circle_catalog.json");
        try
        {
            const string json = """
            {
              "schemaVersion": 1,
              "version": "CiRCLE",
              "generatedAt": "2026-12-01",
              "songs": [
                {
                  "id": 11905,
                  "title": "Daredevil Glaive",
                  "artist": "Artifact",
                  "type": "DX",
                  "version": "CiRCLE",
                  "cover": "/assets/maimai/summary2026/covers/11905.png",
                  "charts": [
                    { "levelIndex": 3, "level": "14", "constant": 14.2 }
                  ]
                }
              ],
              "areas": [
                {
                  "id": 600051,
                  "name": "蔚蓝档案区域",
                  "jpName": "ブルーアーカイブちほー",
                  "icon": "/assets/maimai/summary2026/areas/600051.png"
                }
              ],
              "trophies": [
                { "id": 600101, "name": "One for all, All for one", "color": "Rainbow" }
              ],
              "frames": [
                { "id": 600101, "name": "高天原", "image": "/assets/maimai/summary2026/frames/600101.png" }
              ],
              "icons": [
                { "id": 600101, "name": "メノウ", "image": "/assets/maimai/summary2026/icons/600101.png" }
              ],
              "plates": [
                { "key": "丸将", "kanji": "丸", "tier": "将", "image": "/assets/maimai/summary2026/plates/UI_Plate_659102.png" }
              ]
            }
            """;
            await File.WriteAllTextAsync(catalogPath, json);

            var svc = new CircleCatalogService(catalogPath);
            var catalog = await svc.GetCatalogAsync([], allowRemoteFetch: false);

            Assert.That(catalog.HasLocalCircleCatalog, Is.True);
            Assert.That(catalog.CircleSongs.Count, Is.EqualTo(1));
            Assert.That(catalog.CircleSongs[0].Title, Is.EqualTo("Daredevil Glaive"));
            Assert.That(catalog.CircleAreas.Count, Is.EqualTo(1));
            Assert.That(catalog.CircleAreas[0].IconUrl, Is.EqualTo("/assets/maimai/summary2026/areas/600051.png"));
            Assert.That(catalog.Trophies.Single().Name, Is.EqualTo("One for all, All for one"));
            Assert.That(catalog.Frames.Single().Name, Is.EqualTo("高天原"));
            Assert.That(catalog.Icons.Single().Name, Is.EqualTo("メノウ"));
            Assert.That(catalog.AllPlates.Any(p => p.Key == "丸将" && p.IsNextVersion), Is.True);
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
        }
    }

    private static MaiMaiSong CreateSyntheticSong(int id, string title, string version)
    {
        var json = JsonConvert.SerializeObject(new
        {
            id = id.ToString(),
            title,
            type = "DX",
            ds = new[] { 4.0, 7.0, 11.0, 13.8 },
            level = new[] { "4", "7", "11", "13+" },
            cids = new[] { 1, 2, 3, 4 },
            charts = new[]
            {
                new { notes = new[] { 100, 10, 10, 5, 5 }, charter = "-" },
                new { notes = new[] { 200, 20, 20, 10, 10 }, charter = "-" },
                new { notes = new[] { 400, 40, 40, 20, 20 }, charter = "Test" },
                new { notes = new[] { 600, 60, 60, 30, 30 }, charter = "Test" }
            },
            basic_info = new
            {
                title,
                artist = "Test Artist",
                genre = "舞萌",
                bpm = 180,
                release_date = "",
                from = version,
                is_new = true
            }
        });
        dynamic expando = JsonConvert.DeserializeObject<ExpandoObject>(json)!;
        return new MaiMaiSong(expando);
    }
}
