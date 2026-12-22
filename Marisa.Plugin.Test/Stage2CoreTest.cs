using System;
using System.Collections.Generic;
using System.Dynamic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using Flurl.Http;
using Marisa.Plugin.Shared.MaiMaiDx;
using Marisa.Plugin.Shared.MaiMaiDx.DataFetcher;
using Marisa.Plugin.Shared.Util;
using Marisa.Plugin.Shared.Util.SongDb;
using Newtonsoft.Json;
using NUnit.Framework;

namespace Marisa.Plugin.Test;

[TestFixture]
public class Stage2CoreTest
{
    private sealed class FakeTimeProvider(DateTimeOffset startUtc) : TimeProvider
    {
        public DateTimeOffset NowUtc { get; set; } = startUtc;
        public override DateTimeOffset GetUtcNow() => NowUtc;
        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
        public void Advance(TimeSpan delta) => NowUtc = NowUtc.Add(delta);
    }

    private sealed class StubDataFetcher(
        SongDb<MaiMaiSong> songDb,
        Func<ResolvedPlayer, Task<DxRating>>? getRating = null,
        Func<ResolvedPlayer, Task<(string? Nickname, Dictionary<(long Id, int LevelIdx), SongScore> Scores)>>? getScores = null)
        : DataFetcher(songDb)
    {
        public int RatingCalls { get; private set; }
        public int ScoreCalls { get; private set; }

        public override Task<DxRating> GetRating(ResolvedPlayer player)
        {
            RatingCalls++;
            return getRating is not null
                ? getRating(player)
                : Task.FromResult(new DxRating { Nickname = "stub", OldScores = [], NewScores = [] });
        }

        public override Task<(string? Nickname, Dictionary<(long Id, int LevelIdx), SongScore> Scores)> GetScores(ResolvedPlayer player)
        {
            ScoreCalls++;
            return getScores is not null
                ? getScores(player)
                : Task.FromResult<(string?, Dictionary<(long, int), SongScore>)>(("stub", new()));
        }
    }

    private string _tempDir = "";
    private bool? _prevApBonusOverride;

    [SetUp]
    public void SetUp()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"marisa-stage2-core-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
        _prevApBonusOverride = SongScore.ApRatingBonusOverride;
        SongScore.ApRatingBonusOverride = false;
    }

    [TearDown]
    public void TearDown()
    {
        SongScore.ApRatingBonusOverride = _prevApBonusOverride;
        if (Directory.Exists(_tempDir))
        {
            try { Directory.Delete(_tempDir, recursive: true); } catch { }
        }
    }

    private static MaiMaiSong MakeSong(
        long id,
        string title,
        string type,
        string fromVersion,
        bool isNew,
        double[] constants,
        long[][]? notes = null)
    {
        var levels = constants.Select(c =>
        {
            if (c <= 0) return "15?";
            var whole = (int)Math.Floor(c);
            var dec = (int)Math.Round((c - whole) * 10);
            return dec >= 6 ? $"{whole}+" : whole.ToString(CultureInfo.InvariantCulture);
        }).ToArray();

        notes ??= constants.Select(_ => type == "DX"
            ? new long[] { 300, 30, 50, 20, 25 }
            : new long[] { 300, 30, 50, 25 }).ToArray();

        var obj = new
        {
            id = id.ToString(CultureInfo.InvariantCulture),
            title,
            type,
            ds = constants,
            level = levels,
            charts = constants.Select((_, i) => new { charter = "TEST", notes = notes[i] }).ToArray(),
            basic_info = new
            {
                title,
                artist = "Test Artist",
                genre = "maimai",
                bpm = 180L,
                release_date = "",
                from = fromVersion,
                is_new = isNew
            }
        };

        dynamic dynamicObj = JsonConvert.DeserializeObject<ExpandoObject>(JsonConvert.SerializeObject(obj))!;
        return new MaiMaiSong(dynamicObj);
    }

    private static SongScore MakeScore(
        MaiMaiSong song,
        int levelIdx,
        double achievement,
        string fc = "",
        string fs = "",
        int dxScore = 1000)
    {
        return new SongScore
        {
            Id = song.Id,
            Title = song.Title,
            Type = song.Type,
            LevelIdx = levelIdx,
            Level = levelIdx < song.Levels.Count ? song.Levels[levelIdx] : "13",
            Constant = levelIdx < song.Constants.Count ? song.Constants[levelIdx] : 13.0,
            Achievement = achievement,
            Fc = fc,
            Fs = fs,
            DxScore = dxScore,
            MaxDx = levelIdx < song.Charts.Count ? song.Charts[levelIdx].Notes.Sum() * 3L : 1500L
        };
    }

    private SongDb<MaiMaiSong> BuildSongDb(List<MaiMaiSong> songs)
    {
        var aliasPath = Path.Combine(_tempDir, $"alias-{Guid.NewGuid():N}.tsv");
        var tempAliasPath = Path.Combine(_tempDir, $"temp-alias-{Guid.NewGuid():N}.tsv");
        File.WriteAllText(aliasPath, "");
        return new SongDb<MaiMaiSong>(aliasPath, tempAliasPath, () => songs);
    }

    // -------------------------------------------------------------------------
    // 1. PlayerSnapshotStore tests
    // -------------------------------------------------------------------------

    [Test]
    public async Task PlayerSnapshotStore_Should_RoundTrip_Gzip_Atomically_And_Enforce_WriteThrottle()
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 6, 1, 12, 0, 0, TimeSpan.Zero));
        var store = new PlayerSnapshotStore(_tempDir, clock, TimeSpan.FromMinutes(5));
        const long testQq = 100001;

        var song = MakeSong(834, "PANDORA PARADOXXX", "SD", "maimai FiNALE", false, [7.0, 10.5, 13.5, 14.9, 15.0]);
        var scores = new[]
        {
            MakeScore(song, 3, 100.7532, fc: "ap", fs: "fsdp", dxScore: 2450),
            MakeScore(song, 4, 99.1234, fc: "fc", fs: "sync", dxScore: 2100)
        };

        var doc1 = PlayerSnapshotStore.BuildMaiMaiDocument(testQq, scores, rating: 15800, clock.GetUtcNow(), "DivingFish");
        var wrote1 = await store.SaveAsync(doc1);
        Assert.That(wrote1, Is.True);

        var expectedPath = store.GetSnapshotPath("maimai", testQq);
        Assert.That(File.Exists(expectedPath), Is.True);

        // Verify file is genuinely gzip compressed (magic bytes 1F 8B) and no leftover .tmp files exist.
        var rawBytes = await File.ReadAllBytesAsync(expectedPath);
        Assert.That(rawBytes.Length, Is.GreaterThan(10));
        Assert.That(rawBytes[0], Is.EqualTo(0x1F));
        Assert.That(rawBytes[1], Is.EqualTo(0x8B));
        var leftoverTmp = Directory.GetFiles(Path.GetDirectoryName(expectedPath)!, "*.tmp");
        Assert.That(leftoverTmp, Is.Empty);

        var loaded1 = await store.TryLoadAsync("maimai", testQq);
        Assert.That(loaded1, Is.Not.Null);
        Assert.That(loaded1!.Rating, Is.EqualTo(15800));
        Assert.That(loaded1.Entries.Count, Is.EqualTo(2));
        Assert.That(loaded1.Entries[0].Ach10000, Is.EqualTo(1007532));
        Assert.That(loaded1.Entries[0].FcByte, Is.EqualTo(3)); // ap
        Assert.That(loaded1.Entries[0].FsByte, Is.EqualTo(5)); // fsdp
        Assert.That(loaded1.Entries[0].DxScore, Is.EqualTo(2450));

        // 2 minutes later: throttled unless forceWrite = true.
        clock.Advance(TimeSpan.FromMinutes(2));
        var doc2 = PlayerSnapshotStore.BuildMaiMaiDocument(testQq, scores, rating: 15820, clock.GetUtcNow(), "DivingFish");
        Assert.That(await store.SaveAsync(doc2, forceWrite: false), Is.False);
        Assert.That((await store.TryLoadAsync("maimai", testQq))!.Rating, Is.EqualTo(15800));

        // forceWrite bypasses throttle (e.g. explicit `mai 导` sync).
        Assert.That(await store.SaveAsync(doc2, forceWrite: true), Is.True);
        Assert.That((await store.TryLoadAsync("maimai", testQq))!.Rating, Is.EqualTo(15820));

        // After 5+ minutes: normal write succeeds again.
        clock.Advance(TimeSpan.FromMinutes(5).Add(TimeSpan.FromSeconds(1)));
        var doc3 = PlayerSnapshotStore.BuildMaiMaiDocument(testQq, scores, rating: 15850, clock.GetUtcNow(), "DivingFish");
        Assert.That(await store.SaveAsync(doc3, forceWrite: false), Is.True);
        Assert.That((await store.TryLoadAsync("maimai", testQq))!.Rating, Is.EqualTo(15850));
    }

    [Test]
    public void PlayerSnapshotStore_ComputeMaiMaiDiff_Should_Handle_Baseline_IncrementalDiff_And_CircuitBreakers()
    {
        var t0 = new DateTimeOffset(2026, 6, 1, 10, 0, 0, TimeSpan.Zero);
        var songs = new List<MaiMaiSong>();
        for (var i = 1; i <= 40; i++)
        {
            songs.Add(MakeSong(i, $"OldSong {i}", "SD", "maimai FiNALE", isNew: false, [7.0, 9.0, 11.0, 13.5]));
        }
        songs.Add(MakeSong(10001, "NewB15 Song A", "DX", "maimai でらっくす PRiSM PLUS", isNew: true, [7.0, 9.5, 12.0, 14.2]));
        songs.Add(MakeSong(10002, "NewB15 Song B", "DX", "maimai でらっくす PRiSM PLUS", isNew: true, [7.0, 9.5, 12.0, 14.0]));
        var songDb = BuildSongDb(songs);

        // Initial scores: 35 old songs at 100.0% + NewB15 Song A at 99.0% + song 36 (outside B35) at 97.0%
        var prevScores = new Dictionary<(long, int), SongScore>();
        for (var i = 1; i <= 35; i++)
        {
            prevScores[(i, 3)] = MakeScore(songs[i - 1], 3, 100.0, fc: "fc");
        }
        prevScores[(36, 3)] = MakeScore(songs[35], 3, 97.0, fc: "");
        prevScores[(10001, 3)] = MakeScore(songs[40], 3, 99.0, fc: "");

        var prevB50 = new DxRating
        {
            Nickname = "Tester",
            OldScores = Enumerable.Range(1, 35).Select(i => prevScores[(i, 3)]).OrderByDescending(s => s.Rating).ToList(),
            NewScores = [prevScores[(10001, 3)]]
        };

        // 1) Cold-start baseline
        var baselineDiff = PlayerSnapshotStore.ComputeMaiMaiDiff(null, prevScores, prevB50, songDb, t0);
        Assert.That(baselineDiff.IsBaseline, Is.True);
        Assert.That(baselineDiff.IsCircuitBroken, Is.False);
        Assert.That(baselineDiff.DeltaRating, Is.EqualTo(0));
        Assert.That(baselineDiff.NewB50Entries, Is.Empty);
        Assert.That(baselineDiff.ImprovedB50Entries, Is.Empty);
        Assert.That(baselineDiff.OtherHighlightImprovements, Is.Empty);

        var prevDoc = PlayerSnapshotStore.BuildMaiMaiDocument(200001, prevScores.Values, prevB50.Rating, t0, "DivingFish");

        // 2) Normal incremental session (+1 day):
        //    - Song 10001 (existing B15) improves 99.0% -> 100.6% (ImprovedB50)
        //    - Song 10002 (new B15) played for first time at 100.5% (NewB50)
        //    - Song 36 (outside B35) gets AP+ at 101.0% on Expert (LevelIdx 2, lower ds so stays outside B35) -> OtherHighlight
        var currScores = new Dictionary<(long, int), SongScore>(prevScores);
        currScores[(10001, 3)] = MakeScore(songs[40], 3, 100.6, fc: "fc");
        currScores[(10002, 3)] = MakeScore(songs[41], 3, 100.5, fc: "ap");
        currScores[(36, 2)] = MakeScore(songs[35], 2, 101.0, fc: "app");

        var currB50 = new DxRating
        {
            Nickname = "Tester",
            OldScores = prevB50.OldScores,
            NewScores = [currScores[(10001, 3)], currScores[(10002, 3)]]
        };

        var t1 = t0.AddDays(1);
        var normalDiff = PlayerSnapshotStore.ComputeMaiMaiDiff(prevDoc, currScores, currB50, songDb, t1);
        Assert.That(normalDiff.IsBaseline, Is.False);
        Assert.That(normalDiff.IsCircuitBroken, Is.False);
        Assert.That(normalDiff.ChangedChartCount, Is.EqualTo(3));
        Assert.That(normalDiff.DeltaRating, Is.GreaterThan(0));
        Assert.That(normalDiff.CurrentRating - normalDiff.PreviousRating, Is.EqualTo(normalDiff.DeltaRating));
        Assert.That(normalDiff.NewB50Entries.Select(e => e.SongId), Is.EquivalentTo(new long[] { 10002 }));
        Assert.That(normalDiff.ImprovedB50Entries.Select(e => e.SongId), Is.EquivalentTo(new long[] { 10001 }));
        Assert.That(normalDiff.OtherHighlightImprovements.Count, Is.EqualTo(1));
        Assert.That(normalDiff.OtherHighlightImprovements[0].SongId, Is.EqualTo(36));
        Assert.That(normalDiff.OtherHighlightImprovements[0].Reason, Is.EqualTo("AP+"));

        // 3) Exact boundary: 14 days (NOT circuit broken) vs 14 days + 1 second (circuit broken)
        var exact14Days = PlayerSnapshotStore.ComputeMaiMaiDiff(prevDoc, currScores, currB50, songDb, t0.AddDays(14));
        Assert.That(exact14Days.IsCircuitBroken, Is.False);

        var over14Days = PlayerSnapshotStore.ComputeMaiMaiDiff(prevDoc, currScores, currB50, songDb, t0.AddDays(14).AddSeconds(1));
        Assert.That(over14Days.IsCircuitBroken, Is.True);
        Assert.That(over14Days.CircuitBreakReason, Does.Contain("14"));
        Assert.That(over14Days.NewB50Entries, Is.Empty);
        Assert.That(over14Days.ImprovedB50Entries, Is.Empty);
        Assert.That(over14Days.OtherHighlightImprovements, Is.Empty);
        Assert.That(over14Days.DeltaRating, Is.EqualTo(normalDiff.DeltaRating));

        // 4) Chart count boundary: 30 changed charts (NOT broken) vs 31 changed charts (circuit broken)
        var thirtyChanged = new Dictionary<(long, int), SongScore>(prevScores);
        for (var i = 1; i <= 30; i++)
        {
            thirtyChanged[(i, 3)] = MakeScore(songs[i - 1], 3, 100.1, fc: "fc");
        }
        var diff30 = PlayerSnapshotStore.ComputeMaiMaiDiff(prevDoc, thirtyChanged, prevB50, songDb, t1);
        Assert.That(diff30.ChangedChartCount, Is.EqualTo(30));
        Assert.That(diff30.IsCircuitBroken, Is.False);

        thirtyChanged[(31, 3)] = MakeScore(songs[30], 3, 100.1, fc: "fc");
        var diff31 = PlayerSnapshotStore.ComputeMaiMaiDiff(prevDoc, thirtyChanged, prevB50, songDb, t1);
        Assert.That(diff31.ChangedChartCount, Is.EqualTo(31));
        Assert.That(diff31.IsCircuitBroken, Is.True);
        Assert.That(diff31.CircuitBreakReason, Does.Contain("31"));
        Assert.That(diff31.NewB50Entries, Is.Empty);
        Assert.That(diff31.ImprovedB50Entries, Is.Empty);

        // 5) Full B35 floor-relative DeltaRating for brand-new B35 entry (must equal currRa - prevB35Floor, NOT currRa)
        var newOldSong = MakeSong(999, "BrandNewOldMaster", "SD", "maimai FiNALE", isNew: false, [7.0, 9.0, 12.0, 14.5]);
        songs.Add(newOldSong);
        var songDbWithNewOld = BuildSongDb(songs);
        var fullB35Scores = new Dictionary<(long, int), SongScore>(prevScores);
        var newOldScore = MakeScore(newOldSong, 3, 100.5, fc: "fc"); // 14.5 * 1.005 * 22.4 = 326
        fullB35Scores[(999, 3)] = newOldScore;

        var prevFloorRa = prevB50.OldScores.Min(s => s.Rating); // 13.5 * 1.000 * 21.6 = 291
        var updatedOldB35 = fullB35Scores.Values
            .Where(s => !songDbWithNewOld.SongIndexer[s.Id].Info.IsNew)
            .OrderByDescending(s => s.Rating)
            .ThenByDescending(s => s.Id)
            .Take(35)
            .ToList();
        var updatedB50 = new DxRating
        {
            Nickname = "Tester",
            OldScores = updatedOldB35,
            NewScores = prevB50.NewScores
        };

        var fullB35Diff = PlayerSnapshotStore.ComputeMaiMaiDiff(prevDoc, fullB35Scores, updatedB50, songDbWithNewOld, t1);
        Assert.That(fullB35Diff.NewB50Entries.Count, Is.EqualTo(1));
        Assert.That(fullB35Diff.NewB50Entries[0].SongId, Is.EqualTo(999));
        Assert.That(fullB35Diff.NewB50Entries[0].PreviousRating, Is.Null);
        Assert.That(fullB35Diff.NewB50Entries[0].CurrentRating, Is.EqualTo(newOldScore.Rating));
        Assert.That(fullB35Diff.NewB50Entries[0].DeltaRating, Is.EqualTo(newOldScore.Rating - prevFloorRa));
        Assert.That(fullB35Diff.DeltaRating, Is.EqualTo(newOldScore.Rating - prevFloorRa));
    }

    // -------------------------------------------------------------------------
    // 2. BotCardSnapshotStore tests
    // -------------------------------------------------------------------------

    [Test]
    public void BotCardSnapshotStore_Should_Support_Ttl_Lru_Truncation_And_ReplyLinking()
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 6, 1, 0, 0, 0, TimeSpan.Zero));
        var store = new BotCardSnapshotStore(clock, ttl: TimeSpan.FromMinutes(30), maxEntries: 2, maxReplyLinks: 4, maxSummaryChars: 120);

        var longSummary = new string('A', 200);
        var snap1 = new BotCardSnapshot(
            BotCardKind.MaiMaiB50, "maimai", 10001, "Alice", "B50", longSummary, clock.GetUtcNow(),
            new Dictionary<string, string> { ["source"] = "DivingFish" });
        var snap2 = new BotCardSnapshot(
            BotCardKind.ChunithmOp, "chunithm", 10002, "Bob", "Chuni OP", "OP 98.5%", clock.GetUtcNow());
        var snap3 = new BotCardSnapshot(
            BotCardKind.MaiMaiTrueBreak50, "maimai", 10003, "Carol", "真绝赞50", "Top50=1234", clock.GetUtcNow());

        store.Record(location: 9001, botMessageId: 101, snap1);
        store.Record(location: 9001, botMessageId: 102, snap2);

        // Truncation check + LRU touch on msg 101 so msg 102 becomes least-recently-used.
        Assert.That(store.TryGet(9001, 101, out var got1), Is.True);
        Assert.That(got1.StructuredSummary.Length, Is.LessThanOrEqualTo(120));
        Assert.That(got1.StructuredSummary, Does.EndWith("…[truncated]"));

        // Recording a 3rd entry evicts LRU (102), keeping 101 and 103.
        store.Record(location: 9001, botMessageId: 103, snap3);
        Assert.That(store.Count, Is.EqualTo(2));
        Assert.That(store.TryGetDirect(9001, 102, out _), Is.False);
        Assert.That(store.TryGetDirect(9001, 101, out _), Is.True);
        Assert.That(store.TryGetDirect(9001, 103, out _), Is.True);

        // Link a follow-up session reply (201) to parent card (103), and chain a 2nd reply (202) to 201!
        Assert.That(store.LinkReplyToSnapshot(9001, sessionReplyMessageId: 201, parentBotMessageId: 103), Is.True);
        Assert.That(store.LinkReplyToSnapshot(9001, sessionReplyMessageId: 202, parentBotMessageId: 201), Is.True);
        Assert.That(store.TryGetByReply(9001, 202, out var chained), Is.True);
        Assert.That(chained.Kind, Is.EqualTo(BotCardKind.MaiMaiTrueBreak50));
        Assert.That(store.TryGet(9001, 202, out var resolvedViaTryGet), Is.True);
        Assert.That(resolvedViaTryGet.OwnerName, Is.EqualTo("Carol"));

        // Expiration check
        clock.Advance(TimeSpan.FromMinutes(31));
        Assert.That(store.TryGet(9001, 103, out _), Is.False);
        Assert.That(store.TryGetByReply(9001, 202, out _), Is.False);
    }

    // -------------------------------------------------------------------------
    // 3. UnifiedPlayerScoreCache tests
    // -------------------------------------------------------------------------

    [Test]
    public async Task UnifiedPlayerScoreCache_Should_Deduplicate_SingleFlight_And_InvalidateByUser()
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 6, 1, 0, 0, 0, TimeSpan.Zero));
        var cache = new UnifiedPlayerScoreCache<(string Game, long Qq), string>(
            userQqExtractor: k => k.Qq,
            ttl: TimeSpan.FromMinutes(3),
            maxEntries: 2,
            timeProvider: clock);

        var fetchCount = 0;
        var gate = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);

        Task<string> FetchAsync(CancellationToken _)
        {
            Interlocked.Increment(ref fetchCount);
            return gate.Task;
        }

        // Launch 8 concurrent callers for the same key -> only 1 upstream fetch executes!
        var tasks = Enumerable.Range(0, 8)
            .Select(_ => cache.GetOrFetchAsync(("maimai", 55555), FetchAsync))
            .ToArray();

        gate.SetResult("payload-v1");
        var results = await Task.WhenAll(tasks);

        Assert.That(fetchCount, Is.EqualTo(1));
        Assert.That(results, Is.All.EqualTo("payload-v1"));

        // Cache hit before TTL
        var hit = await cache.GetOrFetchAsync(("maimai", 55555), _ =>
        {
            Interlocked.Increment(ref fetchCount);
            return Task.FromResult("should-not-run");
        });
        Assert.That(hit, Is.EqualTo("payload-v1"));
        Assert.That(fetchCount, Is.EqualTo(1));

        // Second game for the same user
        await cache.GetOrFetchAsync(("chunithm", 55555), _ => Task.FromResult("chuni-v1"));
        Assert.That(cache.Count, Is.EqualTo(2));

        // InvalidateByUser clears both entries for user 55555
        var removed = cache.InvalidateByUser(55555);
        Assert.That(removed, Is.EqualTo(2));
        Assert.That(cache.Count, Is.EqualTo(0));

        // In-flight invalidation prevents stale fetch result from repopulating cache
        var staleGate = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var inFlightTask = cache.GetOrFetchAsync(("maimai", 77777), _ => staleGate.Task);
        var invDuringFlight = cache.InvalidateByUser(77777);
        Assert.That(invDuringFlight, Is.EqualTo(1));
        staleGate.SetResult("stale-result");
        Assert.That(await inFlightTask, Is.EqualTo("stale-result"));
        Assert.That(cache.TryGet(("maimai", 77777), out _), Is.False);

        // Capacity bound (maxEntries = 2) + TTL expiry
        cache.Set(("maimai", 1), "u1");
        cache.Set(("maimai", 2), "u2");
        cache.Set(("maimai", 3), "u3");
        Assert.That(cache.Count, Is.EqualTo(2));
        Assert.That(cache.TryGet(("maimai", 1), out _), Is.False);

        clock.Advance(TimeSpan.FromMinutes(4));
        Assert.That(cache.TryGet(("maimai", 3), out _), Is.False);
    }

    // -------------------------------------------------------------------------
    // 4. FallbackDataFetcher tests
    // -------------------------------------------------------------------------

    [Test]
    public async Task FallbackDataFetcher_Should_Failover_On_Transient_Errors_And_Warn_On_StaleRating()
    {
        var song = MakeSong(100, "Song", "SD", "maimai FiNALE", false, [10.0, 12.0, 13.0, 14.0]);
        var db = BuildSongDb([song]);

        var fallbackRating = new DxRating
        {
            Nickname = "FallbackNick",
            OldScores = [MakeScore(song, 3, 100.5)], // 14.0 * 1.005 * 22.4 = 315
            NewScores = []
        };

        var transientExceptions = new Exception[]
        {
            new TimeoutException("timed out"),
            new TaskCanceledException("http client timeout"),
            new HttpRequestException("connection reset"),
            new HttpRequestException("rate limited", null, HttpStatusCode.TooManyRequests),
            new HttpRequestException("bad gateway", null, HttpStatusCode.BadGateway),
            new ProberFailureException(ProberSource.DivingFish, ProberFailureKind.ServiceUnavailable, "503", HttpStatusCode.ServiceUnavailable),
            new ProberFailureException(ProberSource.DivingFish, ProberFailureKind.RateLimited, "429", HttpStatusCode.TooManyRequests),
            new SocketException((int)SocketError.ConnectionRefused)
        };

        foreach (var ex in transientExceptions)
        {
            var primary = new StubDataFetcher(db, getRating: _ => Task.FromException<DxRating>(ex));
            var secondary = new StubDataFetcher(db, getRating: _ => Task.FromResult(fallbackRating));
            var player = new ResolvedPlayer(123456, null, true, primary);

            var result = await FallbackDataFetcher.GetRatingWithFallbackAsync(
                player,
                secondary,
                ProberSource.DivingFish,
                ProberSource.Lxns,
                lastKnownRating: fallbackRating.Rating + 60);

            Assert.That(result.UsedFallback, Is.True, $"Expected failover for {ex.GetType().Name}");
            Assert.That(result.PrimarySource, Is.EqualTo(ProberSource.DivingFish));
            Assert.That(result.ActualSource, Is.EqualTo(ProberSource.Lxns));
            Assert.That(result.Value.Nickname, Is.EqualTo("FallbackNick"));
            Assert.That(result.FallbackNotice, Does.Contain("水鱼"));
            Assert.That(result.FallbackNotice, Does.Contain("落雪"));
            Assert.That(result.FallbackNotice, Does.Contain("可能不是最新"));
            Assert.That(secondary.RatingCalls, Is.EqualTo(1));
        }

        // When fallback rating drop is < 50, notice should NOT include stale-data warning.
        var freshNotice = FallbackDataFetcher.BuildFallbackNotice(
            ProberSource.DivingFish, ProberSource.Lxns, lastKnownRating: 15049, fallbackRating: 15000);
        Assert.That(freshNotice, Does.Not.Contain("可能不是最新"));
    }

    [Test]
    public void FallbackDataFetcher_Should_Never_Failover_On_400_401_403_404_Or_CallerCancellation()
    {
        var song = MakeSong(100, "Song", "SD", "maimai FiNALE", false, [10.0, 12.0, 13.0, 14.0]);
        var db = BuildSongDb([song]);

        var nonFailoverExceptions = new Exception[]
        {
            new HttpRequestException("bad request", null, HttpStatusCode.BadRequest),
            new HttpRequestException("unauthorized", null, HttpStatusCode.Unauthorized),
            new HttpRequestException("forbidden", null, HttpStatusCode.Forbidden),
            new HttpRequestException("not found", null, HttpStatusCode.NotFound),
            new ProberFailureException(ProberSource.DivingFish, ProberFailureKind.NotBound, "未绑定", HttpStatusCode.BadRequest),
            new ProberFailureException(ProberSource.DivingFish, ProberFailureKind.AuthExpired, "过期", HttpStatusCode.Unauthorized, isOAuth: true),
            new ProberFailureException(ProberSource.DivingFish, ProberFailureKind.ForbiddenOrPrivate, "隐私", HttpStatusCode.Forbidden),
            new ProberFailureException(ProberSource.Lxns, ProberFailureKind.NotFound, "查无此人", HttpStatusCode.NotFound)
        };

        foreach (var ex in nonFailoverExceptions)
        {
            var primary = new StubDataFetcher(db, getRating: _ => Task.FromException<DxRating>(ex));
            var secondary = new StubDataFetcher(db);
            var player = new ResolvedPlayer(123456, null, true, primary);

            var thrown = Assert.ThrowsAsync(ex.GetType(), async () =>
                await FallbackDataFetcher.GetRatingWithFallbackAsync(
                    player, secondary, ProberSource.DivingFish, ProberSource.Lxns));

            Assert.That(thrown, Is.SameAs(ex));
            Assert.That(secondary.RatingCalls, Is.EqualTo(0), $"Secondary must NOT be called for {ex.Message}");
        }

        // Caller cancellation must NOT trigger failover
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        var cancelEx = new TaskCanceledException("caller cancelled", null, cts.Token);
        Assert.That(FallbackDataFetcher.IsTransientFailure(cancelEx, cts.Token), Is.False);
    }

    // -------------------------------------------------------------------------
    // 5. TrueBreak50Calculator tests
    // -------------------------------------------------------------------------

    [Test]
    public void TrueBreak50Calculator_Should_Filter_FallbackPreFestival_Sort_And_TakeTop50()
    {
        var songs = new List<MaiMaiSong>();
        var features = new Dictionary<(long, int), Ma2ChartFeatureSummary>();
        var scores = new List<SongScore>();

        static Ma2ChartFeatureSummary MakeFeature(long songId, int diffIdx, int trueBreaks, int totalBreaks) =>
            new(songId, diffIdx, $"{songId}_{diffIdx}.ma2", false,
                180, 180, 180, 0, 60, 120, 10, 0, 0, 0, 0, 0, 0, 0, null, 0, 0, 0, 0, 0, 0, 10, 10,
                -1, -1, -1, -1, -1, -1,
                TotalBreakCount: totalBreaks,
                TrueBreakCount: trueBreaks);

        // A. FESTiVAL song WITH .ma2: TotalBreak=40, TrueBreak=18 (must use 18, IsFallback=false)
        var festWithMa2 = MakeSong(11500, "FestWithMa2", "DX", "maimai でらっくす FESTiVAL", false,
            [7.0, 9.0, 12.0, 14.3],
            notes: [[100, 10, 10, 10, 40], [100, 10, 10, 10, 40], [100, 10, 10, 10, 40], [300, 30, 50, 20, 40]]);
        songs.Add(festWithMa2);
        features[(11500, 3)] = MakeFeature(11500, 3, trueBreaks: 18, totalBreaks: 40);
        scores.Add(MakeScore(festWithMa2, 3, 101.0000, fc: "app"));

        // B. Pre-FESTiVAL song WITHOUT .ma2: UNiVERSE -> must fallback to chart.Notes[^1]=35, IsFallback=true
        var preFestNoMa2 = MakeSong(11200, "UniverseNoMa2", "DX", "maimai でらっくす UNiVERSE", false,
            [7.0, 9.0, 12.0, 13.8],
            notes: [[100, 10, 10, 10, 10], [100, 10, 10, 10, 10], [100, 10, 10, 10, 10], [300, 30, 50, 20, 35]]);
        songs.Add(preFestNoMa2);
        scores.Add(MakeScore(preFestNoMa2, 3, 101.0000, fc: "app"));

        // C. FESTiVAL+ song WITHOUT .ma2: PRiSM -> must NOT fallback (skipped from Top50, counted in Total101ChartCount & SkippedMissingMa2Count)
        var prismNoMa2 = MakeSong(11700, "PrismNoMa2", "DX", "maimai でらっくす PRiSM", true,
            [7.0, 9.0, 12.0, 14.5],
            notes: [[100, 10, 10, 10, 50], [100, 10, 10, 10, 50], [100, 10, 10, 10, 50], [300, 30, 50, 20, 80]]);
        songs.Add(prismNoMa2);
        scores.Add(MakeScore(prismNoMa2, 3, 101.0000, fc: "app"));

        // D. Utage song (Id >= 100000) -> MUST be excluded completely
        var utage = MakeSong(100001, "UtageSong", "DX", "maimai でらっくす BUDDiES", false, [0.0], notes: [[500, 50, 50, 50, 100]]);
        songs.Add(utage);
        scores.Add(MakeScore(utage, 0, 101.0000, fc: "app"));

        // E. 100.9999% score (not 101.0%) -> MUST be excluded
        var almostApPlus = MakeSong(500, "Almost101", "SD", "maimai FiNALE", false, [7.0, 9.0, 12.0, 14.0],
            notes: [[100, 10, 10, 99], [100, 10, 10, 99], [100, 10, 10, 99], [300, 30, 50, 99]]);
        songs.Add(almostApPlus);
        scores.Add(MakeScore(almostApPlus, 3, 100.9999, fc: "ap"));

        // F. Tie-breaker songs (same TrueBreakCount=20):
        //    - Song 200 Master (ds 14.0) vs Song 201 Master (ds 14.0) -> 200 before 201 (SongId asc)
        //    - Song 200 Re:Master (ds 14.0) vs Song 200 Master (ds 14.0) -> Re:Master (4) before Master (3) (LevelIdx desc)
        //    - Song 202 Master (ds 14.5) -> before ds 14.0 (Constant desc)
        var tie200 = MakeSong(200, "Tie200", "SD", "maimai FiNALE", false, [7.0, 9.0, 11.0, 14.0, 14.0],
            notes: [[100, 10, 10, 20], [100, 10, 10, 20], [100, 10, 10, 20], [300, 30, 50, 20], [300, 30, 50, 20]]);
        var tie201 = MakeSong(201, "Tie201", "SD", "maimai FiNALE", false, [7.0, 9.0, 11.0, 14.0],
            notes: [[100, 10, 10, 20], [100, 10, 10, 20], [100, 10, 10, 20], [300, 30, 50, 20]]);
        var tie202 = MakeSong(202, "Tie202", "SD", "maimai FiNALE", false, [7.0, 9.0, 11.0, 14.5],
            notes: [[100, 10, 10, 20], [100, 10, 10, 20], [100, 10, 10, 20], [300, 30, 50, 20]]);
        songs.AddRange([tie200, tie201, tie202]);
        scores.Add(MakeScore(tie200, 3, 101.0));
        scores.Add(MakeScore(tie200, 4, 101.0));
        scores.Add(MakeScore(tie201, 3, 101.0));
        scores.Add(MakeScore(tie202, 3, 101.0));

        // G. Add 50 filler pre-FESTiVAL songs with TrueBreakCount=5 so total > 50 and we verify Top50 truncation
        for (var i = 1000; i < 1050; i++)
        {
            var filler = MakeSong(i, $"Filler {i}", "SD", "maimai MiLK", false, [6.0, 8.0, 10.0, 12.0],
                notes: [[100, 10, 10, 5], [100, 10, 10, 5], [100, 10, 10, 5], [200, 20, 20, 5]]);
            songs.Add(filler);
            scores.Add(MakeScore(filler, 3, 101.0));
        }

        var songsById = songs.ToDictionary(s => s.Id);
        var result = TrueBreak50Calculator.Calculate(
            scores,
            songsById,
            (sid, diff) => features.TryGetValue((sid, diff), out var f) ? f : null);

        Assert.That(result.Top50.Count, Is.EqualTo(50));
        Assert.That(result.Total101ChartCount, Is.EqualTo(57)); // 1 fest + 1 univ + 1 prism(skipped) + 4 ties + 50 fillers
        Assert.That(result.SkippedMissingMa2Count, Is.EqualTo(1));

        // Rank 1: pre-FESTiVAL fallback (35 breaks)
        Assert.That(result.Top50[0].Rank, Is.EqualTo(1));
        Assert.That(result.Top50[0].Song.Id, Is.EqualTo(11200));
        Assert.That(result.Top50[0].TrueBreakCount, Is.EqualTo(35));
        Assert.That(result.Top50[0].IsFallbackTotalBreak, Is.True);

        // Ranks 2..5: tie-breakers (all TrueBreakCount=20)
        Assert.That(result.Top50[1].Song.Id, Is.EqualTo(202)); // ds 14.5
        Assert.That(result.Top50[2].Song.Id, Is.EqualTo(200)); // ds 14.0, id 200, levelIdx 4 (Re:Master)
        Assert.That(result.Top50[2].Score.LevelIdx, Is.EqualTo(4));
        Assert.That(result.Top50[3].Song.Id, Is.EqualTo(200)); // ds 14.0, id 200, levelIdx 3 (Master)
        Assert.That(result.Top50[3].Score.LevelIdx, Is.EqualTo(3));
        Assert.That(result.Top50[4].Song.Id, Is.EqualTo(201)); // ds 14.0, id 201

        // Rank 6: FESTiVAL with .ma2 (TrueBreak=18, TotalBreak=40, IsFallback=false)
        Assert.That(result.Top50[5].Song.Id, Is.EqualTo(11500));
        Assert.That(result.Top50[5].TrueBreakCount, Is.EqualTo(18));
        Assert.That(result.Top50[5].TotalBreakCount, Is.EqualTo(40));
        Assert.That(result.Top50[5].IsFallbackTotalBreak, Is.False);

        // Totals: Top50 = 35 + 20*4 + 18 + 5*44 = 353; All101 = 35 + 20*4 + 18 + 5*50 = 383
        Assert.That(result.Top50TrueBreakTotal, Is.EqualTo(353));
        Assert.That(result.All101TrueBreakTotal, Is.EqualTo(383));
        Assert.That(result.Top50.Last().Rank, Is.EqualTo(50));
    }

    [Test]
    public void TrueBreak50Calculator_Should_Integrate_With_Real_Ma2ChartCatalog_And_Exclude_ExBreaks()
    {
        var ma2Root = Path.Combine(_tempDir, "ma2");
        var chartDir = Path.Combine(ma2Root, "charts", "11800");
        Directory.CreateDirectory(chartDir);

        // 2 plain breaks (BRK + BST) + 1 EX break (BXT) + 1 break slide (BRSI_) => TrueBreakCount = 2, TotalBreakCount = 4
        var ma2Text = """
        VERSION	0.00.00	1.04.00
        BPM_DEF	180.000	180.000	180.000	180.000
        RESOLUTION	384
        BPM	0	0	180.000
        BRK	1	0	0
        BST	1	96	1
        BXT	1	192	2
        BRSI_	1	96	1	96	48	5
        """;
        File.WriteAllText(Path.Combine(chartDir, "11800_03.ma2"), ma2Text);

        var manifest = new[]
        {
            new
            {
                id = 11800L,
                title = "RealMa2Song",
                artist = "Artist",
                bpm = 180.0,
                genre = "maimai",
                version = "maimai でらっくす PRiSM",
                addVersion = "PRiSM",
                isUtage = false,
                charts = new[]
                {
                    new { diffIdx = 3, file = "charts/11800/11800_03.ma2", format = "ma2", level = 14, levelDecimal = 5, notesDesigner = "TEST", isEnable = true }
                }
            }
        };
        File.WriteAllText(Path.Combine(ma2Root, "manifest.json"), JsonConvert.SerializeObject(manifest));

        var song = MakeSong(11800, "RealMa2Song", "DX", "maimai でらっくす PRiSM", true,
            [7.0, 9.0, 12.0, 14.5],
            notes: [[100, 10, 10, 10, 4], [100, 10, 10, 10, 4], [100, 10, 10, 10, 4], [300, 30, 50, 20, 4]]);
        var songDb = BuildSongDb([song]);
        var catalog = new Ma2ChartCatalog(ma2Root);

        var result = TrueBreak50Calculator.Calculate([MakeScore(song, 3, 101.0, fc: "app")], songDb, catalog);

        Assert.That(result.Top50.Count, Is.EqualTo(1));
        Assert.That(result.Top50[0].TrueBreakCount, Is.EqualTo(2));
        Assert.That(result.Top50[0].TotalBreakCount, Is.EqualTo(4));
        Assert.That(result.Top50[0].IsFallbackTotalBreak, Is.False);
        Assert.That(result.Top50TrueBreakTotal, Is.EqualTo(2));
        Assert.That(result.All101TrueBreakTotal, Is.EqualTo(2));
    }

    // -------------------------------------------------------------------------
    // 6. B50ThemeStore tests
    // -------------------------------------------------------------------------

    [Test]
    public void B50ThemeStore_Should_Contain_All_26_Themes_Resolve_Aliases_And_Persist_Atomically()
    {
        var expectedIds = new[]
        {
            "circle", "dots", "rainbow", "prism", "holo", "candy", "sakura", "matcha", "lemon", "ocean",
            "snow", "sunset", "maple", "honey", "watercolor", "plaid", "night", "aurora", "cyber", "vapor",
            "gold", "seigaiha", "bauhaus", "collage", "claude", "chatgpt"
        };

        Assert.That(B50ThemeStore.AllThemes.Count, Is.EqualTo(26));
        Assert.That(B50ThemeStore.AllThemes.Select(t => t.Id).ToArray(), Is.EqualTo(expectedIds));

        // Alias resolution (Chinese, English, mixed case, theme- prefix, random)
        Assert.That(B50ThemeStore.ResolveTheme("圆环")?.Id, Is.EqualTo("circle"));
        Assert.That(B50ThemeStore.ResolveTheme("CiRCLE")?.Id, Is.EqualTo("circle"));
        Assert.That(B50ThemeStore.ResolveTheme("theme-circle")?.Id, Is.EqualTo("circle"));
        Assert.That(B50ThemeStore.ResolveTheme("极光")?.Id, Is.EqualTo("aurora"));
        Assert.That(B50ThemeStore.ResolveTheme("蒸汽波")?.Id, Is.EqualTo("vapor"));
        Assert.That(B50ThemeStore.ResolveTheme("Chat GPT")?.Id, Is.EqualTo("chatgpt"));
        Assert.That(B50ThemeStore.ResolveTheme("随机")?.Id, Is.EqualTo(B50ThemeStore.RandomThemeId));
        Assert.That(B50ThemeStore.ResolveTheme("default")?.Id, Is.EqualTo(B50ThemeStore.RandomThemeId));
        Assert.That(B50ThemeStore.ResolveTheme("不存在的主题"), Is.Null);

        // Persistence roundtrip in temp directory
        var storagePath = Path.Combine(_tempDir, "prefs", "b50-themes.json");
        var store1 = new B50ThemeStore(storagePath);

        Assert.That(store1.GetUserTheme(300001), Is.Null);
        Assert.That(store1.SetUserTheme(300001, "圆环"), Is.EqualTo("circle"));
        Assert.That(store1.SetUserTheme(300002, "极光"), Is.EqualTo("aurora"));
        Assert.Throws<ArgumentException>(() => store1.SetUserTheme(300001, "invalid-theme"));
        Assert.That(store1.TrySetUserTheme(300001, "invalid-theme", out _), Is.False);

        // Reload from disk in a fresh instance
        var store2 = new B50ThemeStore(storagePath);
        Assert.That(store2.GetUserTheme(300001), Is.EqualTo("circle"));
        Assert.That(store2.GetUserTheme(300002), Is.EqualTo("aurora"));

        // Resetting to random removes user override and persists cleanly
        Assert.That(store2.SetUserTheme(300001, "随机"), Is.Null);
        Assert.That(store2.GetUserTheme(300001), Is.Null);

        var store3 = new B50ThemeStore(storagePath);
        Assert.That(store3.GetUserTheme(300001), Is.Null);
        Assert.That(store3.GetUserTheme(300002), Is.EqualTo("aurora"));
        Assert.That(Directory.GetFiles(Path.GetDirectoryName(storagePath)!, "*.tmp"), Is.Empty);
    }
}
