using System;
using System.Collections.Generic;
using System.Dynamic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Marisa.Plugin.Chunithm;
using Marisa.Plugin.MaiMaiDx;
using Marisa.Plugin.Shared.Chunithm;
using Marisa.Plugin.Shared.Chunithm.DataFetcher;
using Marisa.Plugin.Shared.Util;
using Marisa.Plugin.Shared.Util.SongDb;
using Microsoft.Extensions.DependencyInjection;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using NUnit.Framework;

namespace Marisa.Plugin.Test;

public class Stage3ChuniAiToolsTest
{
    private sealed class FakeTimeProvider(DateTimeOffset startUtc) : TimeProvider
    {
        public DateTimeOffset NowUtc { get; set; } = startUtc;
        public override DateTimeOffset GetUtcNow() => NowUtc;
        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
    }

    private string _tempDir = "";

    [SetUp]
    public void SetUp()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"marisa-stage3-chuni-ai-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
    }

    [TearDown]
    public void TearDown()
    {
        if (Directory.Exists(_tempDir))
        {
            try { Directory.Delete(_tempDir, recursive: true); } catch { }
        }
    }

    private static ChunithmSong MakeSong(
        long id,
        string title,
        string artist,
        string genre,
        string version,
        double masDs,
        double? ultDs = null,
        long masCombo = 2000,
        string masCharter = "翠楼屋",
        string bpm = "200")
    {
        var masLevel = FormatLevel(masDs);
        var beatmaps = new List<object>
        {
            new { Constant = 4.0, Charter = "-", LevelStr = "4", LevelName = "BASIC", ChartName = "", Bpm = bpm, MaxCombo = 300L },
            new { Constant = 8.5, Charter = "-", LevelStr = "8+", LevelName = "ADVANCED", ChartName = "", Bpm = bpm, MaxCombo = 600L },
            new { Constant = 12.5, Charter = "EXP_CHARTER", LevelStr = "12+", LevelName = "EXPERT", ChartName = "", Bpm = bpm, MaxCombo = 1200L },
            new { Constant = masDs, Charter = masCharter, LevelStr = masLevel, LevelName = "MASTER", ChartName = "", Bpm = bpm, MaxCombo = masCombo }
        };

        if (ultDs.HasValue)
        {
            beatmaps.Add(new
            {
                Constant = ultDs.Value,
                Charter = "ULT_CHARTER",
                LevelStr = FormatLevel(ultDs.Value),
                LevelName = "ULTIMA",
                ChartName = "",
                Bpm = bpm,
                MaxCombo = masCombo > 0 ? masCombo + 400 : 0L
            });
        }

        var obj = new
        {
            Id = id,
            Title = title,
            Artist = artist,
            Genre = genre,
            Version = version,
            Beatmaps = beatmaps
        };

        dynamic dyn = JsonConvert.DeserializeObject<ExpandoObject>(JsonConvert.SerializeObject(obj))!;
        return new ChunithmSong(dyn);
    }

    private static string FormatLevel(double ds)
    {
        var whole = (int)Math.Floor(ds);
        var dec = (int)Math.Round((ds - whole) * 10);
        return dec >= 5 ? $"{whole}+" : whole.ToString(CultureInfo.InvariantCulture);
    }

    private static ChunithmScore MakeScore(
        long id,
        string title,
        int levelIdx,
        decimal ds,
        int ach,
        string fc = "")
    {
        var diff = levelIdx >= 0 && levelIdx < ChunithmSong.LevelLabel.Count
            ? ChunithmSong.LevelLabel[levelIdx]
            : "MASTER";
        return new ChunithmScore
        {
            Id = id,
            Title = title,
            LevelIndex = levelIdx,
            LevelLabel = diff,
            Level = FormatLevel((double)ds),
            Constant = ds,
            Achievement = ach,
            Fc = fc
        };
    }

    private SongDb<ChunithmSong> BuildSampleSongDb(List<ChunithmSong> songs, string aliasTsv = "")
    {
        var aliasPath = Path.Combine(_tempDir, $"aliases-{Guid.NewGuid():N}.tsv");
        File.WriteAllText(aliasPath, aliasTsv, Encoding.UTF8);
        return new SongDb<ChunithmSong>(
            aliasPath,
            Path.Combine(_tempDir, $"tmp-aliases-{Guid.NewGuid():N}.tsv"),
            () => songs);
    }

    // ─── 1. search_chunithm_songs: Alias, Artist, ID, Filters, Limit & Tolerance ───

    [Test]
    public void SearchChunithmSongs_Should_Support_Alias_Artist_Id_Filters_Tolerance_And_Limit()
    {
        var songs = new List<ChunithmSong>
        {
            MakeSong(101, "Titania", "xi", "ORIGINAL", "CHUNITHM NEW", masDs: 15.0, ultDs: 15.3, masCombo: 2400, masCharter: "翠楼屋", bpm: "200"),
            MakeSong(102, "祈 -我ら神祖と共に歩む者なり-", "光吉猛修 VS 穴山大輔", "ORIGINAL", "CHUNITHM SUN", masDs: 15.4, masCombo: 3000, masCharter: "祈谱师", bpm: "195"),
            MakeSong(103, "千本桜", "黒うさP", "niconico", "CHUNITHM LUMINOUS PLUS", masDs: 13.7, ultDs: 14.7, masCombo: 1600, masCharter: "-", bpm: "154"),
            MakeSong(104, "Bad Apple!!", "Alstroemeria Records", "東方Project", "CHUNITHM X-VERSE", masDs: 14.2, masCombo: 0, masCharter: "", bpm: "138"),
            MakeSong(105, "Halcyon", "xi", "VARIETY", "CHUNITHM VERSE", masDs: 14.6, masCombo: 2000, masCharter: "小鸟游", bpm: "191")
        };

        var songDb = BuildSampleSongDb(
            songs,
            "Titania\t提坦\t泰坦\n祈 -我ら神祖と共に歩む者なり-\t祈\t神祖\n");

        var tools = new ChunithmChatTools(songDb);

        // 1. Alias lookup + tolerance check (SSS = floor(2500 * 2400 / 10000) = 600, SSS+ = floor(1000 * 2400 / 10000) = 240)
        var byAlias = tools.SearchSongs(new JObject { ["query"] = "提坦" });
        Assert.That(byAlias["total_matched"]?.Value<int>(), Is.EqualTo(1));
        var titania = (JObject)byAlias["songs"]![0]!;
        Assert.That(titania["song_id"]?.Value<long>(), Is.EqualTo(101));
        Assert.That(titania["bpm"]?.Value<long>(), Is.EqualTo(200));
        var masChart = titania["charts"]!.Cast<JObject>().Single(c => c["diff"]?.Value<string>() == "MAS");
        Assert.That(masChart["constant"]?.Value<double>(), Is.EqualTo(15.0));
        Assert.That(masChart["max_combo"]?.Value<long>(), Is.EqualTo(2400));
        Assert.That(masChart["charter"]?.Value<string>(), Is.EqualTo("翠楼屋"));
        Assert.That(masChart["tolerance_sss_justice"]?.Value<int>(), Is.EqualTo(600));
        Assert.That(masChart["tolerance_sssp_justice"]?.Value<int>(), Is.EqualTo(240));

        // 2. Artist lookup ("xi" -> Titania + Halcyon)
        var byArtist = tools.SearchSongs(new JObject { ["query"] = "xi" });
        Assert.That(byArtist["total_matched"]?.Value<int>(), Is.EqualTo(2));
        var artistIds = byArtist["songs"]!.Select(s => s["song_id"]!.Value<long>()).ToArray();
        Assert.That(artistIds, Is.EqualTo(new[] { 101L, 105L }));

        // 3. Difficulty prefix in query ("ULT 提坦")
        var byPrefixed = tools.SearchSongs(new JObject { ["query"] = "ULT 提坦" });
        Assert.That(byPrefixed["inferred_difficulty"]?.Value<string>(), Is.EqualTo("ULT"));
        Assert.That(byPrefixed["songs"]![0]!["charts"]!.Count(), Is.EqualTo(1));
        Assert.That(byPrefixed["songs"]![0]!["charts"]![0]!["diff"]?.Value<string>(), Is.EqualTo("ULT"));
        Assert.That(byPrefixed["songs"]![0]!["charts"]![0]!["constant"]?.Value<double>(), Is.EqualTo(15.3));

        // 4. Genre alias ("术力口") + Version ("LUMINOUS+") + Difficulty ("ULT")
        var byGenreVerDiff = tools.SearchSongs(new JObject
        {
            ["genre"] = "术力口",
            ["version"] = "LUMINOUS+",
            ["difficulty"] = "ULT"
        });
        Assert.That(byGenreVerDiff["total_matched"]?.Value<int>(), Is.EqualTo(1));
        Assert.That(byGenreVerDiff["songs"]![0]!["song_id"]?.Value<long>(), Is.EqualTo(103));
        Assert.That(byGenreVerDiff["songs"]![0]!["charts"]![0]!["constant"]?.Value<double>(), Is.EqualTo(14.7));

        // 5. Missing max_combo & empty charter gracefully omitted (Bad Apple!!)
        var byTouhou = tools.SearchSongs(new JObject { ["genre"] = "东方", ["difficulty"] = "MAS" });
        Assert.That(byTouhou["total_matched"]?.Value<int>(), Is.EqualTo(1));
        var badAppleMas = (JObject)byTouhou["songs"]![0]!["charts"]![0]!;
        Assert.That(badAppleMas["max_combo"], Is.Null);
        Assert.That(badAppleMas["tolerance_sss_justice"], Is.Null);
        Assert.That(badAppleMas["charter"], Is.Null);

        // 6. Constant range + level filter + limit clamp
        var byConstRange = tools.SearchSongs(new JObject
        {
            ["min_constant"] = 14.5,
            ["max_constant"] = 15.5,
            ["limit"] = 2
        });
        Assert.That(byConstRange["total_matched"]?.Value<int>(), Is.EqualTo(4));
        Assert.That(byConstRange["returned"]?.Value<int>(), Is.EqualTo(2));

        var byLevel = tools.SearchSongs(new JObject { ["level"] = "14+" });
        var levelIds = byLevel["songs"]!.Select(s => s["song_id"]!.Value<long>()).OrderBy(x => x).ToArray();
        Assert.That(levelIds, Is.EqualTo(new[] { 103L, 105L }));
    }

    [Test]
    public void SearchChunithmSongs_Should_Clamp_Limit_Default8_Max20()
    {
        var songs = Enumerable.Range(1, 30)
            .Select(i => MakeSong(1000 + i, $"Song {i}", "Artist", "ORIGINAL", "CHUNITHM NEW", masDs: 14.0 + (i % 10) * 0.1))
            .ToList();
        var tools = new ChunithmChatTools(BuildSampleSongDb(songs));

        var defaultRes = tools.SearchSongs(new JObject());
        Assert.That(defaultRes["total_matched"]?.Value<int>(), Is.EqualTo(30));
        Assert.That(defaultRes["returned"]?.Value<int>(), Is.EqualTo(8));

        var maxRes = tools.SearchSongs(new JObject { ["limit"] = 999 });
        Assert.That(maxRes["returned"]?.Value<int>(), Is.EqualTo(20));
    }

    // ─── 2. get_player_chunithm_scores: summary (compact size & OP gap) vs full filtering ───

    [Test]
    public async Task GetPlayerChunithmScores_Summary_Should_Be_Compact_And_Include_OpGap_From_ChunithmOverPower()
    {
        // Build 35 old songs + 20 new songs (55 active OP songs total) to test realistic B30+N20 payload size!
        var songs = new List<ChunithmSong>();
        var scores = new Dictionary<(long SongId, int LevelIdx), ChunithmScore>();

        for (var i = 1; i <= 35; i++)
        {
            var ds = 14.5 + (i % 5) * 0.1;
            var song = MakeSong(2000 + i, $"OldTrack{i:00}", "Composer", "ORIGINAL", "CHUNITHM SUN", masDs: ds);
            songs.Add(song);
            var isAjc = i <= 5;
            var isAj = i <= 25;
            var ach = isAjc ? 1_010_000 : isAj ? 1_009_400 : 1_008_800;
            var fc = isAjc ? "alljusticecritical" : isAj ? "alljustice" : "fullcombo";
            scores[(song.Id, 3)] = MakeScore(song.Id, song.Title, 3, (decimal)ds, ach, fc);
        }

        for (var i = 1; i <= 20; i++)
        {
            var ds = 14.4 + (i % 5) * 0.1;
            var song = MakeSong(3000 + i, $"NewTrack{i:00}", "Composer", "ORIGINAL", "CHUNITHM X-VERSE", masDs: ds);
            songs.Add(song);
            // Leave one song at S (985,000) so player reaches Gold (S + >=97.5%) and has Platinum as NextTier!
            var ach = i == 20 ? 985_000 : 1_009_200;
            var fc = i == 20 ? "" : "alljustice";
            scores[(song.Id, 3)] = MakeScore(song.Id, song.Title, 3, (decimal)ds, ach, fc);
        }

        var songDb = BuildSampleSongDb(songs);
        var cache = new ChunithmPlayerScoreCache();
        var ctx = new ChunithmPlayerContext(SenderQq: 100001, MentionedQqs: []);

        var tools = new ChunithmChatTools(
            songDb,
            ctx,
            cache,
            scoreFetcher: (target, _) => Task.FromResult(new ChunithmPlayerScoreDataset(
                Nickname: "AliceChu",
                Source: "Lxns",
                Scope: "all_scores",
                TargetQq: target.Qq,
                TargetUsername: target.Username,
                Scores: scores)),
            latestVersionsProvider: _ => Task.FromResult<IReadOnlySet<string>>(
                new HashSet<string>(["CHUNITHM XVERSE"], StringComparer.OrdinalIgnoreCase)));

        var summary = await tools.GetPlayerScoresAsync(new JObject { ["target"] = "self" });

        Assert.That(summary["found"]?.Value<bool>(), Is.True);
        Assert.That(summary["detail_level"]?.Value<string>(), Is.EqualTo("summary"));
        Assert.That(summary["nickname"]?.Value<string>(), Is.EqualTo("AliceChu"));
        Assert.That(summary["source"]?.Value<string>(), Is.EqualTo("Lxns"));
        Assert.That(summary["total_played"]?.Value<int>(), Is.EqualTo(55));

        // B30 top 10 + N20 top 5
        Assert.That(summary["b30_top10"]!.Count(), Is.EqualTo(10));
        Assert.That(summary["n20_top5"]!.Count(), Is.EqualTo(5));
        Assert.That(summary["rating"]!["b30_count"]?.Value<int>(), Is.EqualTo(30));
        Assert.That(summary["rating"]!["n20_count"]?.Value<int>(), Is.EqualTo(20));

        // Rank & FC counts (25 old AJ + 19 new AJ = 44 AJ) + stats_note present in summary
        Assert.That(summary["stats_note"]?.Value<string>(), Does.Contain("aj已含AJC"));
        Assert.That(summary["counts"]!["ajc"]?.Value<int>(), Is.EqualTo(5));
        Assert.That(summary["counts"]!["aj"]?.Value<int>(), Is.EqualTo(44));
        Assert.That(summary["counts"]!["fc"]?.Value<int>(), Is.EqualTo(54));
        Assert.That(summary["counts"]!["sss"]?.Value<int>(), Is.EqualTo(54));

        // Verify OP fields match ChunithmOverPower.ComputePlayerOpSummary verbatim
        var totalRating = summary["rating"]!["total"]!.Value<decimal>();
        var expectedOp = ChunithmOverPower.ComputePlayerOpSummary(songs, scores, totalRating);
        var opObj = (JObject)summary["op"]!;
        Assert.That(opObj["current"]?.Value<double>(), Is.EqualTo(Math.Round(expectedOp.CurrentOp, 2)));
        Assert.That(opObj["max"]?.Value<double>(), Is.EqualTo(Math.Round(expectedOp.MaxOp, 2)));
        Assert.That(opObj["percent"]?.Value<double>(), Is.EqualTo(Math.Round(expectedOp.OpPercent, 2)));
        Assert.That(opObj["current_tier"]?.Value<string>(), Does.Contain("金底板"));
        Assert.That(opObj["next_tier"]?.Value<string>(), Does.Contain("白金底板"));
        Assert.That(opObj["op_gap"]?.Value<double>(), Is.EqualTo(Math.Round(expectedOp.OpToNextTier, 2)));
        Assert.That(opObj["missing_rank_charts"]?.Value<int>(), Is.EqualTo(1));

        // Verify compact JSON payload budget (~1.0-1.8 KB, well under 2.5k tokens even combined with MaiMai)
        var compactJsonBytes = Encoding.UTF8.GetByteCount(summary.ToString(Formatting.None));
        Assert.That(compactJsonBytes, Is.LessThan(2048), $"Summary JSON should stay compact (~1.0-1.5KB), got {compactJsonBytes} bytes");
    }

    [Test]
    public async Task GetPlayerChunithmScores_FullMode_Should_Filter_And_Sort_Correctly()
    {
        var songs = new List<ChunithmSong>
        {
            MakeSong(101, "Titania", "xi", "ORIGINAL", "CHUNITHM NEW", masDs: 15.0, ultDs: 15.3),
            MakeSong(102, "祈 -我ら神祖と共に歩む者なり-", "光吉", "ORIGINAL", "CHUNITHM SUN", masDs: 15.4),
            MakeSong(103, "Halcyon", "xi", "VARIETY", "CHUNITHM VERSE", masDs: 14.6)
        };
        var scores = new Dictionary<(long SongId, int LevelIdx), ChunithmScore>
        {
            [(101, 3)] = MakeScore(101, "Titania", 3, 15.0m, 1_010_000, "alljusticecritical"),
            [(101, 4)] = MakeScore(101, "Titania", 4, 15.3m, 1_008_500, "alljustice"),
            [(102, 3)] = MakeScore(102, "祈 -我ら神祖と共に歩む者なり-", 3, 15.4m, 1_006_200, "fullcombo"),
            [(103, 3)] = MakeScore(103, "Halcyon", 3, 14.6m, 1_003_000, "")
        };

        var songDb = BuildSampleSongDb(songs, "Titania\t提坦\n");
        var tools = new ChunithmChatTools(
            songDb,
            new ChunithmPlayerContext(SenderQq: 200001, MentionedQqs: []),
            new ChunithmPlayerScoreCache(),
            scoreFetcher: (_, _) => Task.FromResult(new ChunithmPlayerScoreDataset(
                "Tester", "DivingFish", "all_scores", 200001, null, scores)));

        // Filter: min_constant=15.0, fc="aj" -> Titania MAS (AJC) + Titania ULT (AJ)
        var resAj = await tools.GetPlayerScoresAsync(new JObject
        {
            ["target"] = "self",
            ["detail_level"] = "full",
            ["min_constant"] = 15.0,
            ["fc"] = "aj"
        });
        Assert.That(resAj["found"]?.Value<bool>(), Is.True);
        Assert.That(resAj["detail_level"]?.Value<string>(), Is.EqualTo("full"));
        Assert.That(resAj["total_matched"]?.Value<int>(), Is.EqualTo(2));
        var first = (JObject)resAj["scores"]![0]!;
        Assert.That(first["song_id"]?.Value<long>(), Is.EqualTo(101));
        Assert.That(first["diff"]?.Value<string>(), Is.EqualTo("ULT"));
        Assert.That(first["rank"]?.Value<string>(), Is.EqualTo("SSS"));
        Assert.That(first["fc"]?.Value<string>(), Is.EqualTo("AJ"));
        Assert.That(first["op"]?.Value<double>(), Is.GreaterThan(85.0));

        // Filter: fc="none" -> Halcyon only
        var resNone = await tools.GetPlayerScoresAsync(new JObject
        {
            ["target"] = "self",
            ["detail_level"] = "full",
            ["fc"] = "none"
        });
        Assert.That(resNone["total_matched"]?.Value<int>(), Is.EqualTo(1));
        Assert.That(resNone["scores"]![0]!["title"]?.Value<string>(), Is.EqualTo("Halcyon"));

        // Filter: query by alias + min_score
        var resAlias = await tools.GetPlayerScoresAsync(new JObject
        {
            ["target"] = "self",
            ["detail_level"] = "full",
            ["query"] = "提坦",
            ["min_score"] = 1_009_000
        });
        Assert.That(resAlias["total_matched"]?.Value<int>(), Is.EqualTo(1));
        Assert.That(resAlias["scores"]![0]!["fc"]?.Value<string>(), Is.EqualTo("AJC"));
    }

    // ─── 3. SingleFlight Caching, TTL & User Invalidation ───

    [Test]
    public async Task ChunithmPlayerScoreCache_Should_Deduplicate_Concurrent_Fetches_Via_SingleFlight_And_Respect_Ttl_And_Invalidation()
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 18, 8, 0, 0, TimeSpan.Zero));
        var cache = new ChunithmPlayerScoreCache(timeProvider: clock, ttl: TimeSpan.FromMinutes(3));
        var songs = new List<ChunithmSong> { MakeSong(101, "Titania", "xi", "ORIGINAL", "CHUNITHM NEW", masDs: 15.0) };
        var songDb = BuildSampleSongDb(songs);

        var fetchCount = 0;
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var tools = new ChunithmChatTools(
            songDb,
            new ChunithmPlayerContext(SenderQq: 300001, MentionedQqs: []),
            cache,
            scoreFetcher: async (target, _) =>
            {
                Interlocked.Increment(ref fetchCount);
                await gate.Task;
                return new ChunithmPlayerScoreDataset(
                    "CachedPlayer", "Lxns", "all_scores", target.Qq, target.Username,
                    new Dictionary<(long, int), ChunithmScore>
                    {
                        [(101, 3)] = MakeScore(101, "Titania", 3, 15.0m, 1_009_000, "alljustice")
                    });
            },
            latestVersionsProvider: _ => Task.FromResult<IReadOnlySet<string>>(new HashSet<string>()));

        // 5 concurrent tool invocations -> SingleFlight merges into 1 upstream fetch!
        var concurrentTasks = Enumerable.Range(0, 5)
            .Select(_ => tools.GetPlayerScoresAsync(new JObject { ["target"] = "self" }))
            .ToArray();
        gate.SetResult();
        var results = await Task.WhenAll(concurrentTasks);

        Assert.That(fetchCount, Is.EqualTo(1));
        Assert.That(results.All(r => r["found"]?.Value<bool>() == true), Is.True);

        // Repeat within 3 minutes -> hits cache (still 1 fetch)
        clock.NowUtc = clock.NowUtc.AddMinutes(2);
        await tools.GetPlayerScoresAsync(new JObject { ["target"] = "self", ["detail_level"] = "full" });
        Assert.That(fetchCount, Is.EqualTo(1));

        // User invalidation clears cached entry -> next call refetches
        cache.Invalidate(300001);
        await tools.GetPlayerScoresAsync(new JObject { ["target"] = "self" });
        Assert.That(fetchCount, Is.EqualTo(2));

        // Past 3-minute TTL -> expires and refetches
        clock.NowUtc = clock.NowUtc.AddMinutes(3).AddSeconds(5);
        await tools.GetPlayerScoresAsync(new JObject { ["target"] = "self" });
        Assert.That(fetchCount, Is.EqualTo(3));
    }

    // ─── 4. Target Resolution (self / mentioned / quoted Chunithm card / username / unbound error) ───

    [TestCase(BotCardKind.ChunithmB50)]
    [TestCase(BotCardKind.ChunithmOp)]
    [TestCase(BotCardKind.ChunithmVersus)]
    [TestCase(BotCardKind.ChunithmSummary)]
    public async Task TargetResolution_Should_Resolve_All_Four_Quoted_Chunithm_Card_Kinds(BotCardKind cardKind)
    {
        var songs = new List<ChunithmSong> { MakeSong(101, "Titania", "xi", "ORIGINAL", "CHUNITHM NEW", masDs: 15.0) };
        var songDb = BuildSampleSongDb(songs);
        var fetched = new List<ChunithmPlayerTarget>();

        var quotedCard = new BotCardSnapshot(
            Kind: cardKind,
            Game: "chunithm",
            OwnerQq: 400002,
            OwnerName: "中二佬",
            Title: "中二卡片",
            StructuredSummary: "summary",
            CapturedAtUtc: DateTimeOffset.UtcNow);

        var tools = new ChunithmChatTools(
            songDb,
            new ChunithmPlayerContext(SenderQq: 400001, MentionedQqs: [400003], QuotedCardSnapshot: quotedCard),
            new ChunithmPlayerScoreCache(),
            scoreFetcher: (target, _) =>
            {
                fetched.Add(target);
                return Task.FromResult(new ChunithmPlayerScoreDataset(
                    "Owner", "Lxns", "all_scores", target.Qq, target.Username,
                    new Dictionary<(long, int), ChunithmScore>()));
            },
            latestVersionsProvider: _ => Task.FromResult<IReadOnlySet<string>>(new HashSet<string>()));

        var res = await tools.GetPlayerScoresAsync(new JObject { ["target"] = "quoted" });
        Assert.That(res["found"]?.Value<bool>(), Is.True);
        Assert.That(res["target_resolved"]?.Value<string>(), Is.EqualTo("quoted"));
        Assert.That(fetched[^1].Qq, Is.EqualTo(400002));
    }

    [Test]
    public async Task TargetResolution_Should_Handle_Self_Mentioned_Username_MaiMaiCardIgnore_And_UnboundErrors()
    {
        var songs = new List<ChunithmSong> { MakeSong(101, "Titania", "xi", "ORIGINAL", "CHUNITHM NEW", masDs: 15.0) };
        var songDb = BuildSampleSongDb(songs);
        var fetched = new List<ChunithmPlayerTarget>();

        Task<ChunithmPlayerScoreDataset> OkFetcher(ChunithmPlayerTarget target, CancellationToken _)
        {
            fetched.Add(target);
            return Task.FromResult(new ChunithmPlayerScoreDataset(
                target.Username ?? $"QQ-{target.Qq}", "DivingFish", "all_scores", target.Qq, target.Username,
                new Dictionary<(long, int), ChunithmScore>()));
        }

        // 1. Quoted MaiMai card is ignored -> auto resolves to mentioned QQ (500002); explicit "quoted" fails cleanly
        var maimaiCard = new BotCardSnapshot(
            BotCardKind.MaiMaiB50, "maimai", 500099, "舞萌佬", "舞萌B50", "summary", DateTimeOffset.UtcNow);
        var tools1 = new ChunithmChatTools(
            songDb,
            new ChunithmPlayerContext(SenderQq: 500001, MentionedQqs: [500002], QuotedCardSnapshot: maimaiCard),
            new ChunithmPlayerScoreCache(),
            scoreFetcher: OkFetcher,
            latestVersionsProvider: _ => Task.FromResult<IReadOnlySet<string>>(new HashSet<string>()));

        var autoRes = await tools1.GetPlayerScoresAsync(new JObject());
        Assert.That(autoRes["found"]?.Value<bool>(), Is.True);
        Assert.That(autoRes["target_resolved"]?.Value<string>(), Is.EqualTo("mentioned"));
        Assert.That(fetched[^1].Qq, Is.EqualTo(500002));

        var quotedErr = await tools1.GetPlayerScoresAsync(new JObject { ["target"] = "quoted" });
        Assert.That(quotedErr["found"]?.Value<bool>(), Is.False);
        Assert.That(quotedErr["error"]?.Value<string>(), Does.Contain("中二节奏"));

        // 2. Explicit username string passed via `target`
        var userRes = await tools1.GetPlayerScoresAsync(new JObject { ["target"] = "laplaze_df" });
        Assert.That(userRes["found"]?.Value<bool>(), Is.True);
        Assert.That(userRes["target_resolved"]?.Value<string>(), Is.EqualTo("username"));
        Assert.That(fetched[^1].Username, Is.EqualTo("laplaze_df"));

        // 3. Unbound / 403 privacy exception never throws raw exception — returns clean Chinese error
        var failingTools = new ChunithmChatTools(
            songDb,
            new ChunithmPlayerContext(SenderQq: 500001, MentionedQqs: []),
            new ChunithmPlayerScoreCache(),
            scoreFetcher: (_, _) => throw new HttpRequestException("403 隐私设置未公开", null, HttpStatusCode.Forbidden));

        var errRes = await failingTools.GetPlayerScoresAsync(new JObject { ["target"] = "self" });
        Assert.That(errRes["found"]?.Value<bool>(), Is.False);
        Assert.That(errRes["error"]?.Value<string>(), Is.Not.Null.And.Not.Empty);
        Assert.That(errRes["error"]?.Value<string>(), Does.Contain("公开").Or.Contain("绑定"));
    }

    // ─── 5. MarisaChat.BuildReplyTools Wiring ───

    [Test]
    public async Task MarisaChat_BuildReplyTools_Should_Register_Both_Chunithm_Tools_And_Preserve_SystemPrompt()
    {
        var songs = new List<ChunithmSong>
        {
            MakeSong(101, "Titania", "xi", "ORIGINAL", "CHUNITHM NEW", masDs: 15.0)
        };
        var chuniSongDb = BuildSampleSongDb(songs, "Titania\t提坦\n");

        var services = new ServiceCollection();
        services.AddSingleton(chuniSongDb);
        using var provider = services.BuildServiceProvider();

        var tools = MarisaChat.BuildReplyTools(
            provider,
            userId: 600001,
            explicitImages: [],
            recentImages: [],
            drawCapture: new MarisaDrawToolCapture(),
            guideCapture: new MaiMaiChartGuideCapture(),
            endpointOverride: "https://generativelanguage.googleapis.com/v1beta",
            chuniPlayerScoreCache: new ChunithmPlayerScoreCache(),
            chuniPlayerScoreFetcher: (target, _) => Task.FromResult(new ChunithmPlayerScoreDataset(
                "DualPlayer", "Lxns", "all_scores", target.Qq, target.Username,
                new Dictionary<(long, int), ChunithmScore>
                {
                    [(101, 3)] = MakeScore(101, "Titania", 3, 15.0m, 1_009_500, "alljustice")
                })));

        var toolNames = tools.Select(t => t.Name).ToList();
        Assert.That(toolNames, Does.Contain("search_chunithm_songs"));
        Assert.That(toolNames, Does.Contain("get_player_chunithm_scores"));
        Assert.That(toolNames, Does.Contain("generate_image"));

        // Smoke-invoke both registered tools through GeminiFunctionTool.Handler
        var searchTool = tools.Single(t => t.Name == "search_chunithm_songs");
        var searchOut = await searchTool.Handler(new JObject { ["query"] = "提坦" }, CancellationToken.None);
        Assert.That(searchOut["total_matched"]?.Value<int>(), Is.EqualTo(1));

        var playerTool = tools.Single(t => t.Name == "get_player_chunithm_scores");
        var playerOut = await playerTool.Handler(new JObject { ["target"] = "self", ["detail_level"] = "full" }, CancellationToken.None);
        Assert.That(playerOut["found"]?.Value<bool>(), Is.True);
        Assert.That(playerOut["nickname"]?.Value<string>(), Is.EqualTo("DualPlayer"));

        // Verify SystemPrompt mentions both new tools
        Assert.That(MarisaChat.SystemPrompt, Does.Contain("search_chunithm_songs"));
        Assert.That(MarisaChat.SystemPrompt, Does.Contain("get_player_chunithm_scores"));
    }

    // ─── 6. Non-Self Privacy / OAuth Boundary & B50 Rating Calculation ───

    private sealed class SpyLxnsFetcher(SongDb<ChunithmSong> songDb, ChunithmRating publicRating)
        : LxnsDataFetcher(songDb)
    {
        public override List<ChunithmSong> GetSongList() => SongDb.SongList;

        public int GetRatingCalls { get; private set; }
        public int GetScoresCalls { get; private set; }
        public int GetBattleDataCalls { get; private set; }

        public override Task<ChunithmRating> GetRating(ResolvedPlayer player)
        {
            GetRatingCalls++;
            return Task.FromResult(publicRating);
        }

        public override Task<Dictionary<(long Id, int LevelIdx), ChunithmScore>> GetScores(ResolvedPlayer player)
        {
            GetScoresCalls++;
            throw new AssertionException("Must NOT invoke GetScores (private OAuth) for non-self player!");
        }

        public override Task<ChunithmBattleData> GetBattleData(ResolvedPlayer player, IReadOnlyCollection<long>? songIds = null)
        {
            GetBattleDataCalls++;
            throw new AssertionException("Must NOT invoke GetBattleData (private OAuth) for non-self player!");
        }
    }

    private sealed class SpyDivingFishFetcher(SongDb<ChunithmSong> songDb, ChunithmRating publicRating)
        : DivingFishDataFetcher(songDb)
    {
        public override List<ChunithmSong> GetSongList() => SongDb.SongList;

        public int GetRatingCalls { get; private set; }
        public int GetScoresCalls { get; private set; }
        public int GetBattleDataCalls { get; private set; }

        public override Task<ChunithmRating> GetRating(ResolvedPlayer player)
        {
            GetRatingCalls++;
            return Task.FromResult(publicRating);
        }

        public override Task<Dictionary<(long Id, int LevelIdx), ChunithmScore>> GetScores(ResolvedPlayer player)
        {
            GetScoresCalls++;
            throw new AssertionException("Must NOT invoke GetScores (private OAuth) for non-self player!");
        }

        public override Task<ChunithmBattleData> GetBattleData(ResolvedPlayer player, IReadOnlyCollection<long>? songIds = null)
        {
            GetBattleDataCalls++;
            throw new AssertionException("Must NOT invoke GetBattleData (private OAuth) for non-self player!");
        }
    }

    private sealed class SpyNonOAuthFetcher(
        SongDb<ChunithmSong> songDb,
        ChunithmRating rating,
        Dictionary<(long Id, int LevelIdx), ChunithmScore> allScores)
        : DataFetcher(songDb)
    {
        public override Task<ChunithmRating> GetRating(ResolvedPlayer player) => Task.FromResult(rating);
        public override Task<Dictionary<(long Id, int LevelIdx), ChunithmScore>> GetScores(ResolvedPlayer player) => Task.FromResult(allScores);
    }

    [Test]
    public async Task FetchDatasetFromResolvedPlayer_Should_Enforce_NonSelf_OAuth_Privacy_And_Set_IsB50_Correctly()
    {
        var songs = new List<ChunithmSong>
        {
            MakeSong(101, "Titania", "xi", "ORIGINAL", "CHUNITHM NEW", masDs: 15.0),
            MakeSong(102, "Halcyon", "xi", "VARIETY", "CHUNITHM X-VERSE", masDs: 14.6)
        };
        var songDb = BuildSampleSongDb(songs);

        // Build a ChunithmRating with IsB50 == false initially (as returned by Lxns/DivingFish GetRating), containing both B30 & N20
        var best30 = Enumerable.Range(0, 30).Select(_ => MakeScore(101, "Titania", 3, 15.0m, 1_009_000, "alljustice")).ToArray();
        var new20 = Enumerable.Range(0, 20).Select(_ => MakeScore(102, "Halcyon", 3, 14.6m, 1_007_500, "fullcombo")).ToArray();
        var expectedB50Rating = Math.Round((best30.Sum(s => s.Rating) + new20.Sum(s => s.Rating)) / 50m, 2, MidpointRounding.ToZero);

        var lxnsRating = new ChunithmRating
        {
            IsB50 = false,
            DataSource = "Lxns",
            Username = "OtherLxns",
            Records = new Records { Best = best30, Recent = new20 }
        };
        var spyLxns = new SpyLxnsFetcher(songDb, lxnsRating);
        var otherTarget = new ChunithmPlayerTarget(Qq: 700002, Username: null, IsSelf: false, ResolvedKind: "mentioned");
        var otherLxnsPlayer = new ResolvedPlayer(700002, null, IsSelf: false, spyLxns);

        var lxnsDataset = await ChunithmChatTools.FetchDatasetFromResolvedPlayerAsync(
            otherLxnsPlayer, "Lxns", otherTarget, songDb,
            _ => Task.FromResult<IReadOnlySet<string>>(new HashSet<string>()),
            isDivingFishOAuthConfigured: true,
            CancellationToken.None);

        Assert.That(spyLxns.GetRatingCalls, Is.EqualTo(1));
        Assert.That(spyLxns.GetScoresCalls, Is.EqualTo(0));
        Assert.That(spyLxns.GetBattleDataCalls, Is.EqualTo(0));
        Assert.That(lxnsDataset.Scope, Is.EqualTo("b50_only"));
        Assert.That(lxnsDataset.RatingOverride, Is.EqualTo(expectedB50Rating));
        Assert.That(lxnsDataset.PrivacyNote, Does.Contain("隐私"));

        // DivingFish with OAuth configured + non-self -> must ALSO use public GetRating only
        var dfRating = new ChunithmRating
        {
            IsB50 = false,
            DataSource = "DivingFish",
            Username = "OtherDF",
            Records = new Records { Best = best30, Recent = new20 }
        };
        var spyDf = new SpyDivingFishFetcher(songDb, dfRating);
        var otherDfPlayer = new ResolvedPlayer(700002, null, IsSelf: false, spyDf);

        var dfDataset = await ChunithmChatTools.FetchDatasetFromResolvedPlayerAsync(
            otherDfPlayer, "DivingFish", otherTarget, songDb,
            _ => Task.FromResult<IReadOnlySet<string>>(new HashSet<string>()),
            isDivingFishOAuthConfigured: true,
            CancellationToken.None);

        Assert.That(spyDf.GetRatingCalls, Is.EqualTo(1));
        Assert.That(spyDf.GetScoresCalls, Is.EqualTo(0));
        Assert.That(spyDf.GetBattleDataCalls, Is.EqualTo(0));
        Assert.That(dfDataset.Scope, Is.EqualTo("b50_only"));
        Assert.That(dfDataset.RatingOverride, Is.EqualTo(expectedB50Rating));

        // Non-OAuth fetcher returning GetRating with IsB50 == false + non-empty Recent -> must set IsB50 = true so RatingOverride is B50, not B30!
        var louisRating = new ChunithmRating
        {
            IsB50 = false,
            DataSource = "Louis",
            Username = "LouisPlayer",
            Records = new Records { Best = best30, Recent = new20 }
        };
        var allScores = new Dictionary<(long, int), ChunithmScore>
        {
            [(101, 3)] = best30[0],
            [(102, 3)] = new20[0]
        };
        var spyNonOAuth = new SpyNonOAuthFetcher(songDb, louisRating, allScores);
        var louisDataset = await ChunithmChatTools.FetchDatasetFromResolvedPlayerAsync(
            new ResolvedPlayer(700001, null, IsSelf: true, spyNonOAuth), "Louis",
            new ChunithmPlayerTarget(700001, null, IsSelf: true, "self"), songDb,
            _ => Task.FromResult<IReadOnlySet<string>>(new HashSet<string>()),
            isDivingFishOAuthConfigured: false,
            CancellationToken.None);

        Assert.That(louisDataset.Scope, Is.EqualTo("all_scores"));
        Assert.That(louisDataset.RatingOverride, Is.EqualTo(expectedB50Rating));
    }
}
