using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Dynamic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Marisa.BotDriver.Entity.Message;
using Marisa.BotDriver.Entity.MessageData;
using Marisa.BotDriver.Entity.MessageSender;
using Marisa.Configuration;
using Marisa.Plugin.MaiMaiDx;
using Marisa.Plugin.Shared.MaiMaiDx;
using Marisa.Plugin.Shared.Util;
using Marisa.Plugin.Shared.Util.SongDb;
using Microsoft.Extensions.DependencyInjection;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using YamlDotNet.Serialization;
using YamlDotNet.Serialization.NamingConventions;

namespace Marisa.Plugin.Test;

public class MaiMaiPlayerChatToolsTest
{
    private sealed class FakeTimeProvider(DateTimeOffset startUtc) : TimeProvider
    {
        public DateTimeOffset NowUtc { get; set; } = startUtc;
        public override DateTimeOffset GetUtcNow() => NowUtc;
        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
    }

    private string _tempDir = "";
    private bool? _prevApBonusOverride;

    [SetUp]
    public void SetUp()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"marisa-player-tools-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
        _prevApBonusOverride = SongScore.ApRatingBonusOverride;
        SongScore.ApRatingBonusOverride = false;
        MarisaChat.Sessions.Clear();
    }

    [TearDown]
    public void TearDown()
    {
        SongScore.ApRatingBonusOverride = _prevApBonusOverride;
        MarisaChat.Sessions.Clear();
        if (Directory.Exists(_tempDir))
        {
            try { Directory.Delete(_tempDir, recursive: true); } catch { }
        }
    }

    private static MaiMaiSong MakeSong(
        long id,
        string title,
        string type,
        string artist,
        string version,
        bool isNew,
        double[] constants,
        string[]? charters = null,
        long[][]? notes = null)
    {
        var levels = constants.Select(c =>
        {
            if (c <= 0) return "15?";
            var whole = (int)Math.Floor(c);
            var dec = (int)Math.Round((c - whole) * 10);
            return dec >= 6 ? $"{whole}+" : whole.ToString(CultureInfo.InvariantCulture);
        }).ToArray();

        charters ??= constants.Select(_ => "TEST").ToArray();
        notes ??= constants.Select(_ => type == "DX"
            ? new long[] { 300, 30, 50, 20, 20 }
            : new long[] { 300, 30, 50, 20 }).ToArray();

        var obj = new
        {
            id = id.ToString(CultureInfo.InvariantCulture),
            title,
            type,
            ds = constants,
            level = levels,
            charts = constants.Select((_, i) => new { charter = charters[i], notes = notes[i] }).ToArray(),
            basic_info = new
            {
                title,
                artist,
                genre = "舞萌",
                bpm = 180L,
                release_date = "2026-01-01",
                from = version,
                is_new = isNew
            }
        };

        dynamic dyn = JsonConvert.DeserializeObject<ExpandoObject>(JsonConvert.SerializeObject(obj))!;
        return new MaiMaiSong(dyn);
    }

    private static SongScore MakeScore(
        long id,
        int levelIdx,
        double ds,
        double ach,
        string fc = "",
        string fs = "",
        int dxScore = 900,
        string title = "",
        string type = "DX")
    {
        return new SongScore
        {
            Id = id,
            Title = string.IsNullOrEmpty(title) ? $"Song-{id}" : title,
            Type = type,
            LevelIdx = levelIdx,
            Level = "",
            Constant = ds,
            Achievement = ach,
            Fc = fc,
            Fs = fs,
            DxScore = dxScore
        };
    }

    private SongDb<MaiMaiSong> CreateRichFixtureSongDb()
    {
        var aliasPath = Path.Combine(_tempDir, "aliases.tsv");
        File.WriteAllText(aliasPath, string.Join('\n', new[]
        {
            "PANDORA PARADOXXX\t潘多拉\t白潘\t潘",
            "系ぎて\t系\t系红",
            "Xaleid◆scopiX\t万花筒\t大万花筒",
            "FREEDOM DiVE (tpz Overcute Remix)\t大象\t紫大象"
        }));

        var songs = new List<MaiMaiSong>
        {
            // Named iconic old songs
            MakeSong(834, "PANDORA PARADOXXX", "SD", "削除", "maimai FiNALE", false,
                [7.5, 11.5, 13.9, 14.9, 15.0],
                ["-", "-", "某S氏", "某S氏", "maimai TEAM"]),
            MakeSong(11663, "系ぎて", "DX", "rintaro soma", "maimai でらっくす BUDDiES", false,
                [7.0, 11.0, 14.6, 14.9, 15.0],
                ["-", "-", "某S氏", "某S氏", "maimai TEAM"]),

            // PRiSM PLUS (彩) songs for plate gap testing (including revival 853 excluded from 彩将!)
            MakeSong(11820, "Xaleid◆scopiX", "DX", "xi", "maimai でらっくす PRiSM PLUS", true,
                [7.0, 10.7, 13.8, 14.9],
                ["-", "-", "小鳥遊さん", "小鳥遊さん"]),
            MakeSong(11234, "FREEDOM DiVE (tpz Overcute Remix)", "DX", "xi", "maimai でらっくす PRiSM PLUS", true,
                [6.0, 10.0, 13.2, 14.7],
                ["-", "-", "サファ太", "サファ太"]),
            MakeSong(11821, "PRiSM Clear Track", "DX", "SEGA", "maimai でらっくす PRiSM PLUS", true,
                [5.0, 8.5, 12.0, 13.8]),
            MakeSong(11822, "PRiSM Unplayed Track", "DX", "SEGA", "maimai でらっくす PRiSM PLUS", true,
                [5.0, 8.5, 12.2, 14.2]),
            // Revival song in PRiSM PLUS — MUST be excluded by PlateData for 彩将
            MakeSong(853, "前前前世", "SD", "RADWIMPS", "maimai でらっくす PRiSM PLUS", false,
                [4.0, 7.0, 10.0, 12.6]),

            // Utage song (id > 100000) — MUST be excluded from B50 and stats
            MakeSong(100834, "[宴]PANDORA", "SD", "削除", "maimai FiNALE", false, [0.0])
        };

        // 45 additional old songs (ids 2001..2045, ds 13.0..14.4 so 14+ pool stays cleanly isolated)
        for (var i = 1; i <= 45; i++)
        {
            var ds = Math.Round(13.0 + (i % 15) * 0.1, 1);
            songs.Add(MakeSong(2000 + i, $"OldTrack-{i:D2}", "SD", "ArtistOld", "maimai でらっくす FESTiVAL", false,
                [5.0, 8.0, 11.5, ds]));
        }

        // 18 additional new songs (ids 12001..12018, ds 13.0..14.3, non-PRiSM-PLUS so 彩将 plate stays clean)
        for (var i = 1; i <= 18; i++)
        {
            var ds = Math.Round(13.0 + (i % 14) * 0.1, 1);
            songs.Add(MakeSong(12000 + i, $"NewTrack-{i:D2}", "DX", "ArtistNew", "maimai でらっくす PRiSM", true,
                [5.0, 8.0, 11.5, ds]));
        }

        return new SongDb<MaiMaiSong>(aliasPath, Path.Combine(_tempDir, "tmp_aliases.tsv"), () => songs);
    }

    private static Dictionary<(long SongId, int LevelIdx), SongScore> BuildStandardScoreMap(SongDb<MaiMaiSong> songDb)
    {
        var map = new Dictionary<(long SongId, int LevelIdx), SongScore>();

        void Put(long id, int lvl, double ach, string fc = "", string fs = "", int dx = 950)
        {
            var s = songDb.GetSongById(id)!;
            map[(id, lvl)] = MakeScore(id, lvl, s.Constants[lvl], ach, fc, fs, dx, s.Title, s.Type);
        }

        // Iconic songs
        Put(834, 3, 100.3200, "fc", "fs", 1050);     // 白潘紫 14.9, 100.32% (close to SSS+)
        Put(834, 4, 99.9100, "", "", 1020);          // 白潘白 15.0, 99.91% (close to SSS+)
        Put(11663, 2, 100.4100, "fcp", "fsd", 1100); // 红系 14.6, 100.41% (close to SSS+, FDX)
        Put(11663, 3, 100.7500, "app", "fsdp", 1200);// 紫系 14.9, 100.75% AP+ FDX+

        // PRiSM PLUS (彩) songs:
        // 11820 Master = 99.85% (below SSS gap)
        // 11234 Master = 100.55% AP (completed!)
        // 11821 Master = 100.20% (completed!)
        // 11822 Master = unplayed (unplayed gap!)
        Put(11820, 3, 99.8500, "", "sync", 990);
        Put(11234, 3, 100.5500, "ap", "fsd", 1180);
        Put(11821, 3, 100.2000, "fc", "", 1010);

        // Utage score (must be excluded from B50 and stats)
        Put(100834, 0, 101.0000, "app", "fsdp", 1200);

        // 45 old songs -> descending achievements so B35 & #36..#43 bench are deterministic
        for (var i = 1; i <= 45; i++)
        {
            var id = 2000 + i;
            var ach = i <= 10 ? 100.6000 : (i <= 35 ? 100.1000 + i * 0.005 : 99.6000 - (i - 35) * 0.02);
            var fc = i <= 5 ? "ap" : (i <= 12 ? "fcp" : (i <= 25 ? "fc" : ""));
            Put(id, 3, Math.Round(ach, 4), fc, i <= 3 ? "fsd" : "");
        }

        // 18 new songs -> fill B15 + 3 extra new
        for (var i = 1; i <= 18; i++)
        {
            var id = 12000 + i;
            var ach = i <= 8 ? 100.5500 : 100.0500 + i * 0.01;
            var fc = i <= 2 ? "app" : (i <= 6 ? "fc" : "");
            Put(id, 3, Math.Round(ach, 4), fc);
        }

        return map;
    }

    // ─── 1. Snapshot Cache Persistence, Reload, Expiry, LRU & Vision-Skip Integration ───

    [Test]
    public void SnapshotCache_Should_Persist_Reload_Expire_EvictLru_And_Preserve_UsernameTarget()
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 14, 12, 0, 0, TimeSpan.Zero));
        var storagePath = Path.Combine(_tempDir, "maimai-b50-snapshots.json");
        var songDb = CreateRichFixtureSongDb();

        var cache1 = new MaiMaiPlayerScoreCache(
            timeProvider: clock,
            snapshotTtl: TimeSpan.FromDays(7),
            maxSnapshots: 2,
            scoreCacheTtl: TimeSpan.FromMinutes(3),
            storagePath: storagePath);

        var ratingA = new DxRating
        {
            Nickname = "Alice",
            OldScores = [MakeScore(834, 3, 14.9, 100.55, "ap", "fsd", 1100, "PANDORA PARADOXXX", "SD")],
            NewScores = [MakeScore(11234, 3, 14.7, 100.60, "app", "fsdp", 1180, "FREEDOM DiVE (tpz Overcute Remix)", "DX")]
        };
        var snapA = MaiMaiB50Snapshot.FromDxRating(
            location: 10001,
            botMessageId: 5001,
            targetQq: 111111,
            targetUsername: null,
            source: "DivingFish",
            rating: ratingA,
            songDb: songDb,
            now: clock.GetUtcNow());

        // Username-queried filtered B50 (ap50): TargetQq MUST be cleared to null so B isn't misattributed
        var ratingUser = new DxRating
        {
            Nickname = "BobProber",
            Title = "ap50",
            Merged = true,
            OldScores = [MakeScore(11663, 3, 14.9, 100.75, "app", "fsdp", 1200, "系ぎて", "DX")],
            NewScores = []
        };
        var snapUser = MaiMaiB50Snapshot.FromDxRating(
            location: 10001,
            botMessageId: 5002,
            targetQq: 222222,
            targetUsername: "bob_df",
            source: "DivingFish",
            rating: ratingUser,
            songDb: songDb,
            now: clock.GetUtcNow());

        Assert.That(snapUser.TargetQq, Is.Null, "username 查询不得把发起人 QQ 记成图主");
        Assert.That(snapUser.TargetUsername, Is.EqualTo("bob_df"));
        Assert.That(snapUser.IsFiltered, Is.True);
        Assert.That(snapA.Summary.B35Sum, Is.EqualTo(SongScore.Ra(100.55, 14.9)));
        Assert.That(snapA.Summary.B15Sum, Is.EqualTo(SongScore.Ra(100.60, 14.7)));
        Assert.That(snapA.Summary.TotalRa, Is.EqualTo(snapA.Summary.B35Sum + snapA.Summary.B15Sum));
        Assert.That(snapA.Summary.B35ApCount, Is.EqualTo(1));
        Assert.That(snapA.Summary.B15ApCount, Is.EqualTo(1));
        Assert.That(snapA.OldScores[0].MaxDxScore, Is.GreaterThan(0), "MaxDxScore 应从 SongDb 自动补齐");

        cache1.RecordB50Snapshot(snapA);
        clock.NowUtc = clock.NowUtc.AddMinutes(1);
        cache1.RecordB50Snapshot(snapUser);

        Assert.That(File.Exists(storagePath), Is.True);

        // Reload in a brand new cache instance from disk
        var cache2 = new MaiMaiPlayerScoreCache(
            timeProvider: clock,
            snapshotTtl: TimeSpan.FromDays(7),
            maxSnapshots: 2,
            scoreCacheTtl: TimeSpan.FromMinutes(3),
            storagePath: storagePath);

        Assert.That(cache2.TryGetB50Snapshot(10001, 5001, out var loadedA), Is.True);
        Assert.That(loadedA.Nickname, Is.EqualTo("Alice"));
        Assert.That(loadedA.Summary.TotalRa, Is.EqualTo(snapA.Summary.TotalRa));
        Assert.That(cache2.TryGetB50Snapshot(99999, 5001, out _), Is.False, "不同群/会话不得串号");

        // Touch 5001 (makes 5002 the LRU victim), then insert 5003 -> 5002 evicted, 5001 & 5003 kept
        clock.NowUtc = clock.NowUtc.AddMinutes(2);
        Assert.That(cache2.TryGetB50Snapshot(10001, 5001, out _), Is.True);
        var snapC = snapA with { BotMessageId = 5003, Nickname = "Carol", CreatedAt = clock.GetUtcNow() };
        cache2.RecordB50Snapshot(snapC);

        Assert.That(cache2.TryGetB50Snapshot(10001, 5002, out _), Is.False, "LRU 应淘汰最久未访问的 5002");
        Assert.That(cache2.TryGetB50Snapshot(10001, 5001, out _), Is.True);
        Assert.That(cache2.TryGetB50Snapshot(10001, 5003, out _), Is.True);

        // Multi-turn session continuation link
        cache2.LinkSessionReplyToSnapshot(10001, 7001, loadedA);
        Assert.That(cache2.TryGetSessionB50Snapshot(10001, 7001, out var inherited), Is.True);
        Assert.That(inherited.TargetQq, Is.EqualTo(111111));

        // 7-day TTL expiry
        clock.NowUtc = clock.NowUtc.AddDays(8);
        Assert.That(cache2.TryGetB50Snapshot(10001, 5001, out _), Is.False);
        Assert.That(cache2.TryGetSessionB50Snapshot(10001, 7001, out _), Is.False);
    }

    [Test]
    public async Task MarisaChat_BuildTurnsAsync_Should_Inject_B50_Metadata_And_Skip_Blurry_B50_Vision_Image()
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 14, 12, 0, 0, TimeSpan.Zero));
        var cache = new MaiMaiPlayerScoreCache(timeProvider: clock, storagePath: Path.Combine(_tempDir, "snap.json"));
        var songDb = CreateRichFixtureSongDb();

        const long groupId = 88001;
        const long b50MsgId = 60001;
        const long aliceQq = 100001;
        const long bobQq = 200002;
        const long botQq = 999999;

        var ratingAlice = new DxRating
        {
            Nickname = "AlicePlayer",
            OldScores = [MakeScore(834, 3, 14.9, 100.32, "fc", "fs", 1050, "PANDORA PARADOXXX", "SD")],
            NewScores = [MakeScore(11234, 3, 14.7, 100.55, "ap", "fsd", 1180, "FREEDOM DiVE (tpz Overcute Remix)", "DX")]
        };
        var snapshot = MaiMaiB50Snapshot.FromDxRating(
            groupId, b50MsgId, aliceQq, null, "DivingFish", ratingAlice, songDb, clock.GetUtcNow());
        cache.RecordB50Snapshot(snapshot);

        // Seed ContextBuffer with a blurry B50 image at b50MsgId AND a recent group image (both must be skipped!)
        var tinyPngBase64 = "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mNk+A8AAQUBAScY42YAAAAASUVORK5CYII=";
        MarisaChat.ContextBuffer.Add(new MarisaChatContextBuffer.Entry(
            b50MsgId, groupId, 0, "魔理沙", true, "", [MessageDataImage.FromBase64(tinyPngBase64)], null, DateTimeOffset.UtcNow));
        MarisaChat.ContextBuffer.Add(new MarisaChatContextBuffer.Entry(
            b50MsgId + 1, groupId, 300003, "路人", false, "", [MessageDataImage.FromBase64(tinyPngBase64)], null, DateTimeOffset.UtcNow));

        // Bob quotes Alice's B50 image and @Bot + @Carol + @All(0)
        var chain = new MessageChain(
            new MessageDataId(b50MsgId + 2, 1700000000),
            new MessageDataOneBotSegment("reply", new Dictionary<string, object?> { ["id"] = b50MsgId }, MessageDataType.Quote),
            new MessageDataAt(botQq),
            new MessageDataAt(0),
            new MessageDataAt(300003),
            new MessageDataAt(300003),
            new MessageDataText(" 帮我看看他这张B50有什么短板"));

        var message = new Message(chain, null!)
        {
            Type = MessageType.GroupMessage,
            GroupInfo = new GroupInfo(groupId, "TestGroup", null),
            Sender = new SenderInfo(bobQq, "Bob")
        };

        var mentioned = MarisaChat.ExtractMentionedPlayerQqs(message, botQq);
        Assert.That(mentioned, Is.EqualTo(new[] { 300003L }), "应过滤 botQq、@全体(0) 并去重");

        var provider = new ServiceCollection().BuildServiceProvider();
        var built = await MarisaChat.BuildTurnsAsync(
            message,
            "帮我看看他这张B50有什么短板",
            parentBotMessageId: null,
            provider,
            playerScoreCache: cache);

        Assert.That(built.QuotedB50Snapshot, Is.Not.Null);
        Assert.That(built.QuotedB50Snapshot!.TargetQq, Is.EqualTo(aliceQq));
        Assert.That(built.ExplicitImages, Is.Empty, "命中 B50 快照后不得把模糊 B50 压缩图送入视觉通道");
        Assert.That(built.RecentImages, Is.Empty, "命中 B50 快照后也不应自动捞取近期群图");
        Assert.That(built.Turns[^1].Images, Is.Null);
        Assert.That(built.Turns[^1].Content, Does.Contain("[引用的魔理沙B50成绩图精确元数据]"));
        Assert.That(built.Turns[^1].Content, Does.Contain("AlicePlayer"));
        Assert.That(built.Turns[^1].Content, Does.Contain("get_player_maimai_b50"));

        // Follow-up turn replying to Bot's response preserves Alice as QuotedB50Snapshot
        const long botReplyId = 60099;
        cache.LinkSessionReplyToSnapshot(groupId, botReplyId, built.QuotedB50Snapshot!);
        var followUpMsg = new Message(
            new MessageChain(new MessageDataId(botReplyId + 1, 1700000010), new MessageDataText("那他彩将差哪几首？")),
            null!)
        {
            Type = MessageType.GroupMessage,
            GroupInfo = new GroupInfo(groupId, "TestGroup", null),
            Sender = new SenderInfo(bobQq, "Bob")
        };
        var followUpBuilt = await MarisaChat.BuildTurnsAsync(
            followUpMsg, "那他彩将差哪几首？", parentBotMessageId: botReplyId, provider, playerScoreCache: cache);
        Assert.That(followUpBuilt.QuotedB50Snapshot?.TargetQq, Is.EqualTo(aliceQq));
    }

    // ─── 2. get_player_maimai_b50: B35/B15/Bench/Summary & Target Disambiguation ───

    [Test]
    public async Task GetPlayerB50_Should_Return_B35_B15_Bench_Summary_And_Enforce_TargetPriority()
    {
        var songDb = CreateRichFixtureSongDb();
        var aliceScores = BuildStandardScoreMap(songDb);
        var bobScores = new Dictionary<(long, int), SongScore>
        {
            [(834, 3)] = MakeScore(834, 3, 14.9, 98.50, "", "", 800, "PANDORA PARADOXXX", "SD")
        };
        var carolScores = new Dictionary<(long, int), SongScore>
        {
            [(11663, 3)] = MakeScore(11663, 3, 14.9, 100.60, "ap", "fsd", 1150, "系ぎて", "DX")
        };

        const long aliceQq = 100001;
        const long bobQq = 200002;
        const long carolQq = 300003;

        var requestedTargets = new List<MaiMaiPlayerTarget>();
        PlayerScoreFetcherDelegate fetcher = (target, _) =>
        {
            requestedTargets.Add(target);
            if (target.Username == "ext_user")
            {
                return Task.FromResult(new MaiMaiPlayerScoreDataset(
                    "ExtUser", "DivingFish", "b50_only", null, "ext_user",
                    carolScores, [carolScores[(11663, 3)]], [], "公开 B50 范围", DateTimeOffset.UtcNow));
            }
            return target.Qq switch
            {
                aliceQq => Task.FromResult(new MaiMaiPlayerScoreDataset(
                    "Alice", "DivingFish", "all_scores", aliceQq, null, aliceScores, null, null, null, DateTimeOffset.UtcNow)),
                carolQq => Task.FromResult(new MaiMaiPlayerScoreDataset(
                    "Carol", "lxns", "all_scores", carolQq, null, carolScores, null, null, null, DateTimeOffset.UtcNow)),
                _ => Task.FromResult(new MaiMaiPlayerScoreDataset(
                    "Bob", "DivingFish", "all_scores", bobQq, null, bobScores, null, null, null, DateTimeOffset.UtcNow))
            };
        };

        var aliceSnap = MaiMaiB50Snapshot.FromDxRating(
            100, 1, aliceQq, null, "DivingFish",
            new DxRating { Nickname = "Alice", OldScores = [aliceScores[(834, 3)]], NewScores = [aliceScores[(11234, 3)]] },
            songDb, DateTimeOffset.UtcNow);

        // Scenario: Bob (self) quotes Alice's B50 AND mentions Carol -> auto MUST pick quoted (Alice)!
        var ctxQuotedAndMentioned = new MaiMaiPlayerContext(bobQq, [carolQq], aliceSnap);
        var tools = new MaiMaiPlayerChatTools(songDb, ctxQuotedAndMentioned, new MaiMaiPlayerScoreCache(), fetcher);

        var autoRes = await tools.GetPlayerB50Async(new JObject());
        Assert.Multiple(() =>
        {
            Assert.That(autoRes["found"]?.Value<bool>(), Is.True);
            Assert.That(autoRes["targetResolved"]?.Value<string>(), Is.EqualTo("quoted"));
            Assert.That(autoRes["nickname"]?.Value<string>(), Is.EqualTo("Alice"));
            Assert.That(autoRes["scope"]?.Value<string>(), Is.EqualTo("all_scores"));
            Assert.That(((JArray)autoRes["b35"]!).Count, Is.EqualTo(35));
            Assert.That(((JArray)autoRes["b15"]!).Count, Is.EqualTo(15));
            Assert.That(((JArray)autoRes["b35Bench"]!).Count, Is.EqualTo(8));
            Assert.That(autoRes["b35Bench"]?[0]?["rank"]?.Value<int>(), Is.EqualTo(36));
            Assert.That(autoRes["b35Bench"]?[7]?["rank"]?.Value<int>(), Is.EqualTo(43));

            var b35Sum = ((JArray)autoRes["b35"]!).Sum(x => x["ra"]!.Value<int>());
            var b15Sum = ((JArray)autoRes["b15"]!).Sum(x => x["ra"]!.Value<int>());
            Assert.That(autoRes["summary"]?["b35Sum"]?.Value<int>(), Is.EqualTo(b35Sum));
            Assert.That(autoRes["summary"]?["b15Sum"]?.Value<int>(), Is.EqualTo(b15Sum));
            Assert.That(autoRes["summary"]?["totalRa"]?.Value<int>(), Is.EqualTo(b35Sum + b15Sum));
            // Utage 100834 MUST NOT appear in b35/b15 or totalPlayed
            Assert.That(((JArray)autoRes["b35"]!).Any(x => x["songId"]!.Value<long>() == 100834), Is.False);
            Assert.That(autoRes["accountStats"]?["totalPlayed"]?.Value<int>(), Is.EqualTo(aliceScores.Count - 1));
        });

        // Explicit target="self" overrides quoted -> queries Bob
        var selfRes = await tools.GetPlayerB50Async(new JObject { ["target"] = "self" });
        Assert.That(selfRes["nickname"]?.Value<string>(), Is.EqualTo("Bob"));
        Assert.That(selfRes["targetResolved"]?.Value<string>(), Is.EqualTo("self"));

        // Explicit target="mentioned" -> queries Carol
        var mentionedRes = await tools.GetPlayerB50Async(new JObject { ["target"] = "mentioned" });
        Assert.That(mentionedRes["nickname"]?.Value<string>(), Is.EqualTo("Carol"));
        Assert.That(mentionedRes["targetResolved"]?.Value<string>(), Is.EqualTo("mentioned"));

        // Explicit username -> queries ext_user
        var userRes = await tools.GetPlayerB50Async(new JObject { ["username"] = "ext_user" });
        Assert.That(userRes["nickname"]?.Value<string>(), Is.EqualTo("ExtUser"));
        Assert.That(userRes["scope"]?.Value<string>(), Is.EqualTo("b50_only"));

        // No quoted snapshot, with mentioned -> auto picks mentioned (Carol)
        var toolsMentionOnly = new MaiMaiPlayerChatTools(songDb, new MaiMaiPlayerContext(bobQq, [carolQq]), new MaiMaiPlayerScoreCache(), fetcher);
        var mentionAuto = await toolsMentionOnly.GetPlayerB50Async(new JObject());
        Assert.That(mentionAuto["nickname"]?.Value<string>(), Is.EqualTo("Carol"));
        Assert.That(mentionAuto["targetResolved"]?.Value<string>(), Is.EqualTo("mentioned"));

        // Neither quoted nor mentioned -> auto picks self (Bob)
        var toolsSelfOnly = new MaiMaiPlayerChatTools(songDb, new MaiMaiPlayerContext(bobQq, []), new MaiMaiPlayerScoreCache(), fetcher);
        var selfAuto = await toolsSelfOnly.GetPlayerB50Async(new JObject());
        Assert.That(selfAuto["nickname"]?.Value<string>(), Is.EqualTo("Bob"));
        Assert.That(selfAuto["targetResolved"]?.Value<string>(), Is.EqualTo("self"));
    }

    [Test]
    public async Task GetPlayerB50_QuotedFilteredB50_And_FetchFailure_Should_Fallback_To_Snapshot_Gracefully()
    {
        var songDb = CreateRichFixtureSongDb();
        var ap50 = new DxRating
        {
            Nickname = "Alice",
            Title = "ap50",
            Merged = true,
            OldScores = [MakeScore(11663, 3, 14.9, 100.75, "app", "fsdp", 1200, "系ぎて", "DX")],
            NewScores = []
        };
        var snap = MaiMaiB50Snapshot.FromDxRating(
            100, 99, 100001, null, "DivingFish", ap50, songDb, DateTimeOffset.UtcNow);

        PlayerScoreFetcherDelegate failingFetcher = (_, _) =>
            throw new HttpRequestException("水鱼隐私设置拒绝访问", null, HttpStatusCode.Forbidden);

        var tools = new MaiMaiPlayerChatTools(
            songDb,
            new MaiMaiPlayerContext(200002, [], snap),
            new MaiMaiPlayerScoreCache(),
            failingFetcher);

        var res = await tools.GetPlayerB50Async(new JObject());
        Assert.Multiple(() =>
        {
            Assert.That(res["found"]?.Value<bool>(), Is.True);
            Assert.That(res["scope"]?.Value<string>(), Is.EqualTo("b50_only"));
            Assert.That(res["privacyNote"]?.Value<string>(), Does.Contain("优雅回退"));
            Assert.That(res["quotedFilteredB50"]?["filterTitle"]?.Value<string>(), Is.EqualTo("ap50"));
            Assert.That(((JArray)res["b35"]!).Count, Is.EqualTo(1));
        });
    }

    // ─── 3. query_player_maimai_scores: Alias, Plate Gaps, Close-to-SSS+, FC/FS, Privacy & 3-Min Cache ───

    [Test]
    public async Task QueryPlayerScores_Should_Handle_Alias_PlateGaps_CloseToSssp_FcFs_Stats_And_TokenLimit()
    {
        var songDb = CreateRichFixtureSongDb();
        var scores = BuildStandardScoreMap(songDb);
        var dataset = new MaiMaiPlayerScoreDataset(
            "Alice", "DivingFish", "all_scores", 100001, null, scores, null, null, null, DateTimeOffset.UtcNow);

        var tools = new MaiMaiPlayerChatTools(
            songDb,
            new MaiMaiPlayerContext(100001, []),
            new MaiMaiPlayerScoreCache(),
            (_, _) => Task.FromResult(dataset));

        // 1) Alias + difficulty prefix ("白潘" and "红系")
        var byAlias = await tools.QueryPlayerScoresAsync(new JObject { ["query"] = "白潘" });
        Assert.That(byAlias["found"]?.Value<bool>(), Is.True);
        var aliasItems = (JArray)byAlias["items"]!;
        Assert.That(aliasItems.Any(x => x["songId"]!.Value<long>() == 834 && x["levelIndex"]!.Value<int>() == 3 && Math.Abs(x["ach"]!.Value<double>() - 100.32) < 1e-4), Is.True);

        var byPrefix = await tools.QueryPlayerScoresAsync(new JObject { ["query"] = "红系" });
        Assert.That(byPrefix["inferredDifficulty"]?.Value<string>(), Is.EqualTo("Expert"));
        Assert.That(((JArray)byPrefix["items"]!).Count, Is.EqualTo(1));
        Assert.That(byPrefix["items"]?[0]?["songId"]?.Value<long>(), Is.EqualTo(11663));
        Assert.That(byPrefix["items"]?[0]?["ach"]?.Value<double>(), Is.EqualTo(100.41).Within(1e-4));

        // 2) Plate gap detection ("彩将"): PRiSM PLUS has 11820, 11234, 11821, 11822 (853 前前前世 excluded as revival!)
        // Master: 11234 (100.55%) & 11821 (100.20%) done; 11820 (99.85%, below_threshold) & 11822 (unplayed) are gaps!
        var plate = await tools.QueryPlayerScoresAsync(new JObject { ["plate_name"] = "彩将" });
        Assert.Multiple(() =>
        {
            Assert.That(plate["found"]?.Value<bool>(), Is.True);
            Assert.That(plate["plateProgress"]?["totalRequired"]?.Value<int>(), Is.EqualTo(4));
            Assert.That(plate["plateProgress"]?["completed"]?.Value<int>(), Is.EqualTo(2));
            Assert.That(plate["plateProgress"]?["remainingCount"]?.Value<int>(), Is.EqualTo(2));
            Assert.That(plate["plateProgress"]?["belowThresholdCount"]?.Value<int>(), Is.EqualTo(1));
            Assert.That(plate["plateProgress"]?["unplayedCount"]?.Value<int>(), Is.EqualTo(1));

            var gapItems = (JArray)plate["items"]!;
            Assert.That(gapItems.Count, Is.EqualTo(2));
            Assert.That(gapItems[0]["songId"]?.Value<long>(), Is.EqualTo(11820)); // ds 14.9 first
            Assert.That(gapItems[0]["plateStatus"]?.Value<string>(), Is.EqualTo("below_threshold"));
            Assert.That(gapItems[1]["songId"]?.Value<long>(), Is.EqualTo(11822)); // ds 14.2 second
            Assert.That(gapItems[1]["plateStatus"]?.Value<string>(), Is.EqualTo("unplayed"));
            Assert.That(gapItems.Any(x => x["songId"]!.Value<long>() == 853), Is.False, "复活曲前前前世不得出现在彩将缺口中");
            Assert.That(plate["plateProgress"]?["namePlateFullProgress"]?["totalAllDiffs"]?.Value<int>(), Is.EqualTo(16));
        });

        // 3) close_to_sssp on 14+ (ds >= 14.6): auto-excludes >= 100.5% and sorts by ach descending
        // Matches: 红系(11663 E 14.6, 100.41%), 白潘紫(834 M 14.9, 100.32%), 白潘白(834 ReM 15.0, 99.91%), Xaleid(11820 M 14.9, 99.85%)
        // Excludes: 紫系(11663 M 14.9, 100.75%), FREEDOM DiVE(11234 M 14.7, 100.55%)
        var push = await tools.QueryPlayerScoresAsync(new JObject
        {
            ["min_ds"] = 14.6,
            ["min_ach"] = 99.8,
            ["sort_by"] = "close_to_sssp"
        });
        var pushIds = ((JArray)push["items"]!).Select(x => (x["songId"]!.Value<long>(), x["levelIndex"]!.Value<int>())).ToArray();
        Assert.That(pushIds, Is.EqualTo(new[] { (11663L, 2), (834L, 3), (834L, 4), (11820L, 3) }));
        Assert.That(push["items"]?[0]?["gapToSssp"]?.Value<double>(), Is.EqualTo(0.09).Within(1e-4));

        // 4) fc="ap" (includes ap + app), fc="app" (only app), fs="fdx" (maps to fsd/fsdp)
        // Non-utage APs: 11663(app), 11234(ap), Old 1..5(ap x5), New 1..2(app x2) => total 9 AP (3 AP+)
        var apOnly = await tools.QueryPlayerScoresAsync(new JObject { ["fc"] = "ap", ["limit"] = 30 });
        Assert.That(apOnly["totalMatched"]?.Value<int>(), Is.EqualTo(9));
        Assert.That(apOnly["accountStats"]?["apCount"]?.Value<int>(), Is.EqualTo(9));
        Assert.That(apOnly["accountStats"]?["appCount"]?.Value<int>(), Is.EqualTo(3));
        Assert.That(apOnly["statsNote"]?.Value<string>(), Does.Contain("apCount已含AP+"));

        var appOnly = await tools.QueryPlayerScoresAsync(new JObject { ["fc"] = "app", ["limit"] = 30 });
        Assert.That(appOnly["totalMatched"]?.Value<int>(), Is.EqualTo(3));

        var fdxOnly = await tools.QueryPlayerScoresAsync(new JObject { ["fs"] = "fdx", ["limit"] = 30 });
        // fsd/fsdp: 11663 E(fsd), 11663 M(fsdp), 11234 M(fsd), Old 1..3(fsd) => 6
        Assert.That(fdxOnly["totalMatched"]?.Value<int>(), Is.EqualTo(6));

        // 5) Token control: 2000 scores + limit=999 MUST cap items <= 30 (default 15)
        var hugeScores = new Dictionary<(long, int), SongScore>();
        for (var i = 1; i <= 2000; i++)
        {
            hugeScores[(50000 + i, 3)] = MakeScore(50000 + i, 3, 13.5, 99.0 + (i % 100) * 0.01);
        }
        var hugeTools = new MaiMaiPlayerChatTools(
            songDb,
            new MaiMaiPlayerContext(100001, []),
            new MaiMaiPlayerScoreCache(),
            (_, _) => Task.FromResult(new MaiMaiPlayerScoreDataset(
                "Whale", "DivingFish", "all_scores", 100001, null, hugeScores, null, null, null, DateTimeOffset.UtcNow)));

        var defaultLim = await hugeTools.QueryPlayerScoresAsync(new JObject());
        Assert.That(defaultLim["totalMatched"]?.Value<int>(), Is.EqualTo(2000));
        Assert.That(((JArray)defaultLim["items"]!).Count, Is.EqualTo(15));

        var cappedLim = await hugeTools.QueryPlayerScoresAsync(new JObject { ["limit"] = 999 });
        Assert.That(((JArray)cappedLim["items"]!).Count, Is.EqualTo(30));
        Assert.That(cappedLim.ToString(Formatting.None).Length, Is.LessThan(20_000), "单次工具返回必须紧凑防爆 Token");
    }

    [Test]
    public async Task QueryPlayerScores_Should_Degrade_B50Only_And_Respect_3Min_MemoryCache()
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 14, 12, 0, 0, TimeSpan.Zero));
        var cache = new MaiMaiPlayerScoreCache(timeProvider: clock, scoreCacheTtl: TimeSpan.FromMinutes(3));
        var songDb = CreateRichFixtureSongDb();

        var fetchCount = 0;
        var publicOld = new List<SongScore> { MakeScore(834, 3, 14.9, 100.32, "fc", "", 1050, "PANDORA PARADOXXX", "SD") };
        var publicNew = new List<SongScore> { MakeScore(11234, 3, 14.7, 100.55, "ap", "fsd", 1180, "FREEDOM DiVE (tpz Overcute Remix)", "DX") };

        PlayerScoreFetcherDelegate fetcher = (target, _) =>
        {
            fetchCount++;
            var dict = publicOld.Concat(publicNew).ToDictionary(s => (s.Id, s.LevelIdx));
            return Task.FromResult(new MaiMaiPlayerScoreDataset(
                "PrivateUser",
                "DivingFish",
                "b50_only",
                target.Qq,
                target.Username,
                dict,
                publicOld,
                publicNew,
                "该玩家关闭了全成绩隐私，仅返回公开 B50（50首）。",
                clock.GetUtcNow()));
        };

        var tools = new MaiMaiPlayerChatTools(songDb, new MaiMaiPlayerContext(55555, []), cache, fetcher);

        var b50Res = await tools.GetPlayerB50Async(new JObject());
        var plateRes = await tools.QueryPlayerScoresAsync(new JObject { ["plate_name"] = "彩将" });
        var scoreRes = await tools.QueryPlayerScoresAsync(new JObject { ["min_ds"] = 14.0 });

        Assert.Multiple(() =>
        {
            Assert.That(fetchCount, Is.EqualTo(1), "3 分钟内多轮查询必须命中内存缓存防重拉");
            Assert.That(b50Res["scope"]?.Value<string>(), Is.EqualTo("b50_only"));
            Assert.That(b50Res["privacyNote"]?.Value<string>(), Does.Contain("隐私"));
            Assert.That(b50Res["b35Bench"], Is.Null, "b50_only 不应编造门外替补");
            Assert.That(plateRes["scope"]?.Value<string>(), Is.EqualTo("b50_only"));
            Assert.That(plateRes["plateProgress"]?["warning"]?.Value<string>(), Does.Contain("仅供参考"));
            Assert.That(scoreRes["scope"]?.Value<string>(), Is.EqualTo("b50_only"));
        });

        // Advance past 3-minute TTL -> must re-fetch once
        clock.NowUtc = clock.NowUtc.AddMinutes(3).AddSeconds(1);
        await tools.GetPlayerB50Async(new JObject());
        Assert.That(fetchCount, Is.EqualTo(2));
    }

    // ─── 4. 12/16 EnableApRatingBonus Dedicated Tests (Zero Regression + Anti-Double-Bonus + B50 Resort) ───

    [Test]
    public void EnableApRatingBonus_YamlConfig_Should_Default_False_And_Deserialize_True()
    {
        var deserializer = new DeserializerBuilder()
            .WithNamingConvention(CamelCaseNamingConvention.Instance)
            .Build();

        var defaultCfg = deserializer.Deserialize<MaiMaiConfiguration>("resourcePath: res\n");
        Assert.That(defaultCfg.EnableApRatingBonus, Is.False, "默认必须关闭保持 12/14 现行公式");

        var enabledCfg = deserializer.Deserialize<MaiMaiConfiguration>("resourcePath: res\nenableApRatingBonus: true\n");
        Assert.That(enabledCfg.EnableApRatingBonus, Is.True);
    }

    [Test]
    public void EnableApRatingBonus_Should_Apply_Exact_Plus1_Only_To_Ap_And_Never_DoubleBonus_Upstream_Ra()
    {
        // 14.0 @ 100.5% base RA = floor(14.0 * 1.005 * 22.4) = 315
        Assert.That(SongScore.Ra(100.5, 14.0), Is.EqualTo(315));

        // Case A: Switch OFF -> 100% legacy formula
        SongScore.ApRatingBonusOverride = false;
        Assert.Multiple(() =>
        {
            Assert.That(SongScore.Ra(100.5, 14.0, "ap"), Is.EqualTo(315));
            Assert.That(SongScore.Ra(100.5, 14.0, "app"), Is.EqualTo(315));
            Assert.That(SongScore.Ra(100.5, 14.0, "AP+"), Is.EqualTo(315));
            Assert.That(SongScore.Ra(100.5, 14.0, "fc"), Is.EqualTo(315));
            Assert.That(SongScore.Ra(100.5, 14.0, ""), Is.EqualTo(315));
        });

        // Case B: Switch ON -> AP / AP+ exact +1, non-AP unchanged, Utage (ds=0 -> baseRa=0) stays 0
        SongScore.ApRatingBonusOverride = true;
        Assert.Multiple(() =>
        {
            Assert.That(SongScore.Ra(100.5, 14.0, "ap"), Is.EqualTo(316));
            Assert.That(SongScore.Ra(100.5, 14.0, "app"), Is.EqualTo(316));
            Assert.That(SongScore.Ra(100.5, 14.0, " AP "), Is.EqualTo(316));
            Assert.That(SongScore.Ra(100.5, 14.0, "AP+"), Is.EqualTo(316));
            Assert.That(SongScore.Ra(100.5, 14.0, "fcp"), Is.EqualTo(315));
            Assert.That(SongScore.Ra(100.5, 14.0, "fc"), Is.EqualTo(315));
            Assert.That(SongScore.Ra(100.5, 14.0, ""), Is.EqualTo(315));
            Assert.That(SongScore.Ra(100.5, 14.0, null), Is.EqualTo(315));
            Assert.That(SongScore.Ra(101.0, 0.0, "app"), Is.EqualTo(0), "宴谱定数为 0 时绝不可误加成 1");
        });

        // Case C: CRITICAL Anti-Double-Bonus ("防双加 +2")!
        // Simulate upstream DivingFish/Lxns AFTER 12/16 already returning ra=316 (+1 included!) and rating=99999.
        const string upstreamPost1216Json = """
        {
          "nickname": "CiRCLEPlayer",
          "rating": 99999,
          "charts": {
            "sd": [
              { "song_id": 834, "title": "PANDORA", "type": "SD", "level": "14", "level_index": 3, "ds": 14.0, "achievements": 100.5000, "fc": "ap", "fs": "", "dxScore": 1000, "ra": 316 },
              { "song_id": 835, "title": "NON_AP", "type": "SD", "level": "14", "level_index": 3, "ds": 14.0, "achievements": 100.5000, "fc": "fcp", "fs": "", "dxScore": 1000, "ra": 315 }
            ],
            "dx": [
              { "song_id": 11234, "title": "FD", "type": "DX", "level": "14", "level_index": 3, "ds": 14.0, "achievements": 100.8000, "fc": "app", "fs": "fsdp", "dxScore": 1200, "ra": 316 }
            ]
          }
        }
        """;

        var dx = DxRating.FromJson(upstreamPost1216Json);
        SongScore.ApRatingBonusOverride = true;
        Assert.Multiple(() =>
        {
            Assert.That(dx.OldScores[0].Rating, Is.EqualTo(316), "上游已返回 +1 的 316 时，本地绝不能再加一次变成 317！");
            Assert.That(dx.OldScores[1].Rating, Is.EqualTo(315), "非 AP 保持 315");
            Assert.That(dx.NewScores[0].Rating, Is.EqualTo(316), "AP+ 精确 316，绝不是 317");
            Assert.That(dx.Rating, Is.EqualTo(316 + 315 + 316), "DxRating 总分必须忽略上游 rating 并精确等于本地求和");
        });

        SongScore.ApRatingBonusOverride = false;
        Assert.That(dx.OldScores[0].Rating, Is.EqualTo(315), "开关关闭时也忽略上游 316，严格回到旧公式 315");
        Assert.That(dx.Rating, Is.EqualTo(315 * 3));
    }

    [Test]
    public async Task EnableApRatingBonus_Should_Update_B35_B15_Ordering_Bench_Promotion_And_Totals()
    {
        var songDb = CreateRichFixtureSongDb();
        // Build exact 36 old songs:
        // - OldTrack-01..34: ds=14.0, ach=100.55%, fc="" (base RA=315 each)
        // - OldTrack-35:     ds=14.0, ach=100.60%, fc="fcp" (base RA=315, higher ach than 36 so wins tie when bonus=false!)
        // - OldTrack-36:     ds=14.0, ach=100.50%, fc="ap"  (base RA=315, becomes 316 when bonus=true -> jumps to #1 & knocks out OldTrack-01!)
        // Build 2 new songs:
        // - NewTrack-01: ds=14.0, ach=100.65%, fc=""  (315)
        // - NewTrack-02: ds=14.0, ach=100.50%, fc="app" (315 -> 316 when bonus=true -> jumps to #1 in B15!)
        var scores = new Dictionary<(long, int), SongScore>();
        for (var i = 1; i <= 34; i++)
        {
            scores[(2000 + i, 3)] = MakeScore(2000 + i, 3, 14.0, 100.55, "", "", 1000, $"OldTrack-{i:D2}", "SD");
        }
        scores[(2035, 3)] = MakeScore(2035, 3, 14.0, 100.60, "fcp", "", 1000, "OldTrack-35", "SD");
        scores[(2036, 3)] = MakeScore(2036, 3, 14.0, 100.50, "ap", "", 1000, "OldTrack-36", "SD");
        scores[(12001, 3)] = MakeScore(12001, 3, 14.0, 100.65, "", "", 1000, "NewTrack-01", "DX");
        scores[(12002, 3)] = MakeScore(12002, 3, 14.0, 100.50, "app", "", 1000, "NewTrack-02", "DX");

        // Override fixture constants so SongDb matches ds=14.0 cleanly
        var customDb = new SongDb<MaiMaiSong>("", "", () =>
            Enumerable.Range(1, 36).Select(i => MakeSong(2000 + i, $"OldTrack-{i:D2}", "SD", "A", "maimai でらっくす FESTiVAL", false, [5, 8, 11, 14.0]))
            .Concat(Enumerable.Range(1, 2).Select(i => MakeSong(12000 + i, $"NewTrack-{i:D2}", "DX", "A", "maimai でらっくす PRiSM", true, [5, 8, 11, 14.0])))
            .ToList());

        var dataset = new MaiMaiPlayerScoreDataset(
            "Switcher", "DivingFish", "all_scores", 777, null, scores, null, null, null, DateTimeOffset.UtcNow);
        var tools = new MaiMaiPlayerChatTools(customDb, new MaiMaiPlayerContext(777, []), new MaiMaiPlayerScoreCache(), (_, _) => Task.FromResult(dataset));

        // OFF: OldTrack-36 sits on bench (#36); B35 sum = 35 * 315 = 11025; B15 #1 is NewTrack-01 (100.65%)
        SongScore.ApRatingBonusOverride = false;
        var offRes = await tools.GetPlayerB50Async(new JObject());
        Assert.Multiple(() =>
        {
            Assert.That(offRes["apBonusEnabled"]?.Value<bool>(), Is.False);
            Assert.That(offRes["summary"]?["b35Sum"]?.Value<int>(), Is.EqualTo(35 * 315));
            Assert.That(offRes["summary"]?["b15Sum"]?.Value<int>(), Is.EqualTo(2 * 315));
            Assert.That(offRes["b35Bench"]?[0]?["songId"]?.Value<long>(), Is.EqualTo(2036));
            Assert.That(offRes["b15"]?[0]?["songId"]?.Value<long>(), Is.EqualTo(12001));
        });

        // ON: OldTrack-36 (316) jumps to B35 #1, NewTrack-02 (316) jumps to B15 #1, totalRa increases by exactly +2!
        SongScore.ApRatingBonusOverride = true;
        var onRes = await tools.GetPlayerB50Async(new JObject());
        Assert.Multiple(() =>
        {
            Assert.That(onRes["apBonusEnabled"]?.Value<bool>(), Is.True);
            Assert.That(onRes["b35"]?[0]?["songId"]?.Value<long>(), Is.EqualTo(2036));
            Assert.That(onRes["b35"]?[0]?["ra"]?.Value<int>(), Is.EqualTo(316));
            Assert.That(onRes["b15"]?[0]?["songId"]?.Value<long>(), Is.EqualTo(12002));
            Assert.That(onRes["b15"]?[0]?["ra"]?.Value<int>(), Is.EqualTo(316));
            Assert.That(onRes["summary"]?["b35Sum"]?.Value<int>(), Is.EqualTo(35 * 315 + 1));
            Assert.That(onRes["summary"]?["b15Sum"]?.Value<int>(), Is.EqualTo(2 * 315 + 1));
            Assert.That(onRes["summary"]?["totalRa"]?.Value<int>(), Is.EqualTo(37 * 315 + 2));
        });
    }

    // ─── 5. Live Gemini 4 Neon (ThinkingMode.Low) End-to-End Verification ───

    [Test, Explicit("Requires MARISA_LIVE_MAIMAI_RES and MARISA_LIVE_CONFIG env vars")]
    public async Task LiveE2E_Gemini4Neon_LowThinking_Should_Call_PlayerTools_And_Answer_Accurately()
    {
        var maiRes = Environment.GetEnvironmentVariable("MARISA_LIVE_MAIMAI_RES");
        var cfgPath = Environment.GetEnvironmentVariable("MARISA_LIVE_CONFIG");
        if (string.IsNullOrWhiteSpace(maiRes) || !Directory.Exists(maiRes))
            Assert.Ignore("MARISA_LIVE_MAIMAI_RES not set");
        if (string.IsNullOrWhiteSpace(cfgPath) || !File.Exists(cfgPath))
            Assert.Ignore("MARISA_LIVE_CONFIG not set");

        // Load real CN SongDb (read-only, zero bot.db access)
        var songDb = new SongDb<MaiMaiSong>(
            Path.Combine(maiRes, "aliases.tsv"),
            Path.Combine(_tempDir, "tmp_live_aliases.tsv"),
            () =>
            {
                var arr = JsonConvert.DeserializeObject<ExpandoObject[]>(
                    File.ReadAllText(Path.Combine(maiRes, "SongInfo.json")))!;
                return arr.Select(d => new MaiMaiSong((dynamic)d)).ToList();
            });

        // Build a realistic full-account score fixture on real songs with deterministic ground truth:
        // - All 彩将 (PRiSM PLUS Master) charts >= 100.5% EXCEPT exactly 2 controlled gaps!
        // - Exactly 3 controlled 14+ charts in 99.80%..100.49% (easy push to SSS+)!
        // - Exact controlled total AP count across the whole account!
        var scores = new Dictionary<(long SongId, int LevelIdx), SongScore>();

        void PutScore(MaiMaiSong song, int lvl, double ach, string fc = "", string fs = "")
        {
            var maxDx = lvl < song.Charts.Count ? song.Charts[lvl].Notes.Sum() * 3 : 3000;
            scores[(song.Id, lvl)] = new SongScore
            {
                Id = song.Id,
                Title = song.Title,
                Type = song.Type,
                LevelIdx = lvl,
                Level = lvl < song.Levels.Count ? song.Levels[lvl] : "",
                Constant = song.Constants[lvl],
                Achievement = ach,
                Fc = fc,
                Fs = fs,
                DxScore = (int)(maxDx * 0.94),
                MaxDx = maxDx
            };
        }

        // 1) Populate 彩将 charts from real PlateData so only 2 exact Master charts remain un-SSS'd!
        PlateData.TryParse("彩将完成表", [], [], out var caiJiangQuery, out _);
        Assert.That(caiJiangQuery, Is.Not.Null);
        var caiJiangMasters = PlateData.SelectCharts(caiJiangQuery!, songDb.SongList.Where(s => s.Id <= 100000))
            .OrderByDescending(c => c.Constant)
            .ThenBy(c => c.Song.Id)
            .ToList();
        Assert.That(caiJiangMasters.Count, Is.GreaterThanOrEqualTo(10));

        // Leave top-2 highest-constant 彩将 Master charts as gaps (1 below SSS at 99.62%, 1 unplayed!)
        var gap1 = caiJiangMasters[0];
        var gap2 = caiJiangMasters[1];
        PutScore(gap1.Song, gap1.LevelIdx, 99.6200, "fc"); // below SSS!
        // gap2 intentionally unplayed!
        for (var i = 2; i < caiJiangMasters.Count; i++)
        {
            var c = caiJiangMasters[i];
            // Make first 5 AP so we have known APs; rest plain SSS+ (100.60%)
            PutScore(c.Song, c.LevelIdx, 100.6000, i < 7 ? "ap" : "fc");
        }

        // 2) Populate 35+ old charts:
        //    - Exactly 3 controlled 14+ (ds >= 14.6) charts in 99.80%..100.49% (AND they will also be the clearest B50 SSS+ push targets!)
        var oldMaster14Plus = songDb.SongList
            .Where(s => s.Id <= 100000 && !s.Info.IsNew && s.Constants.Count > 3 && s.Constants[3] >= 14.6 && s.Constants[3] <= 14.9)
            .OrderByDescending(s => s.Constants[3])
            .ThenBy(s => s.Id)
            .Take(6)
            .ToList();
        Assert.That(oldMaster14Plus.Count, Is.GreaterThanOrEqualTo(3));

        var push1 = oldMaster14Plus[0]; // 100.45% (gap 0.05%)
        var push2 = oldMaster14Plus[1]; // 100.38% (gap 0.12%)
        var push3 = oldMaster14Plus[2]; // 100.21% (gap 0.29%)
        PutScore(push1, 3, 100.4500, "fcp");
        PutScore(push2, 3, 100.3800, "fc");
        PutScore(push3, 3, 100.2100, "");

        // Fill remaining 37 old charts (14.2..14.5 so they don't collide with 14+ 99.8..100.49%)
        var oldFillers = songDb.SongList
            .Where(s => s.Id <= 100000 && !s.Info.IsNew && s.Constants.Count > 3
                        && s.Constants[3] >= 14.2 && s.Constants[3] <= 14.5
                        && !scores.ContainsKey((s.Id, 3)))
            .OrderByDescending(s => s.Constants[3])
            .ThenBy(s => s.Id)
            .Take(38)
            .ToList();
        for (var i = 0; i < oldFillers.Count; i++)
        {
            // First 7 AP (incl. 2 AP+), rest 100.65% FC
            var fc = i < 2 ? "app" : (i < 7 ? "ap" : "fc");
            PutScore(oldFillers[i], 3, 100.6500, fc);
        }

        // Exact ground-truth AP count across whole fixture: 5 (from 彩将) + 7 (from oldFillers) = 12 AP!
        var expectedApCount = scores.Values.Count(s => PlateData.FcLevel(s.Fc) >= 3);
        Assert.That(expectedApCount, Is.EqualTo(12));

        // Build quoted B50 snapshot for Scenario 1
        var oldTop35 = scores.Values
            .Where(s => !(songDb.GetSongById(s.Id)?.Info.IsNew ?? false))
            .OrderByDescending(s => s.Rating).ThenByDescending(s => s.Achievement).Take(35).ToList();
        var newTop15 = scores.Values
            .Where(s => songDb.GetSongById(s.Id)?.Info.IsNew ?? false)
            .OrderByDescending(s => s.Rating).ThenByDescending(s => s.Achievement).Take(15).ToList();
        var quotedSnapshot = MaiMaiB50Snapshot.FromDxRating(
            10001, 88801, 100001, null, "DivingFish",
            new DxRating { Nickname = "TestMaster", OldScores = oldTop35, NewScores = newTop15 },
            songDb, DateTimeOffset.UtcNow);

        var dataset = new MaiMaiPlayerScoreDataset(
            "TestMaster", "DivingFish", "all_scores", 100001, null, scores, null, null, null, DateTimeOffset.UtcNow);

        // Read API key & endpoint from config.yaml (read-only)
        var cfgRaw = File.ReadAllText(cfgPath);
        var keyMatch = Regex.Match(cfgRaw, @"(?msi)openai:\s*\r?\n(?:[ \t]+[^\r\n]+\r?\n)*?[ \t]+(?:api_?key|token):\s*['""]?([^\s'""#]+)");
        var epMatch = Regex.Match(cfgRaw, @"(?msi)openai:\s*\r?\n(?:[ \t]+[^\r\n]+\r?\n)*?[ \t]+(?:endpoint|base_?url):\s*['""]?([^\s'""#]+)");
        Assert.That(keyMatch.Success, Is.True, "No openai key found in config.yaml");

        var apiKey = keyMatch.Groups[1].Value;
        var endpoint = epMatch.Success ? epMatch.Groups[1].Value : "https://generativelanguage.googleapis.com/v1beta";
        var sseUrl = OpenAiClient.BuildGeminiStreamGenerateContentUrl(endpoint, "gemini-4-neon");

        using var handler = new SocketsHttpHandler
        {
            ConnectCallback = async (ctx, ct) =>
            {
                var addrs = OpenAiClient.OrderAddressesIpv4First(await Dns.GetHostAddressesAsync(ctx.DnsEndPoint.Host, ct));
                var sock = new Socket(addrs[0].AddressFamily, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
                await sock.ConnectAsync(addrs[0], ctx.DnsEndPoint.Port, ct);
                return new NetworkStream(sock, ownsSocket: true);
            }
        };
        using var http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(60) };

        var knowledgeTools = new MaiMaiChatTools(songDb).BuildTools();

        async Task<(string Reply, int Rounds, List<string> CalledTools)> RunLivePrompt(
            string userTurnText,
            MaiMaiB50Snapshot? snapshotForCtx)
        {
            var calledTools = new List<string>();
            var playerTools = new MaiMaiPlayerChatTools(
                songDb,
                new MaiMaiPlayerContext(100001, [], snapshotForCtx),
                new MaiMaiPlayerScoreCache(),
                (_, _) => Task.FromResult(dataset)).BuildTools();

            var wrappedTools = knowledgeTools.Concat(playerTools).Select(t => new GeminiFunctionTool(
                t.Name,
                t.Description,
                t.ParametersSchema,
                async (args, ct) =>
                {
                    calledTools.Add($"{t.Name}({args.ToString(Formatting.None)})");
                    return await t.Handler(args, ct);
                })).ToList();

            var initReq = OpenAiClient.BuildGeminiRequest(
                MarisaChat.SystemPrompt,
                [new ChatTurn("user", userTurnText)],
                ThinkingMode.Low,
                enableWebSearch: true,
                wrappedTools);

            var sw = Stopwatch.StartNew();
            var (reply, usage, rounds) = await OpenAiClient.ExecuteGeminiToolLoopAsync(
                initReq,
                wrappedTools,
                async (reqObj, ct) =>
                {
                    using var msg = new HttpRequestMessage(HttpMethod.Post, sseUrl);
                    msg.Headers.Add("x-goog-api-key", apiKey);
                    msg.Content = new StringContent(reqObj.ToString(Formatting.None), Encoding.UTF8, "application/json");
                    using var resp = await http.SendAsync(msg, HttpCompletionOption.ResponseHeadersRead, ct);
                    resp.EnsureSuccessStatusCode();
                    await using var st = await resp.Content.ReadAsStreamAsync(ct);
                    return await OpenAiClient.ReadGeminiSseTurnAsync(st, ct);
                });
            sw.Stop();

            TestContext.Out.WriteLine($"[LIVE E2E] rounds={rounds}, elapsed={sw.Elapsed.TotalSeconds:F2}s, tokens={usage.TotalTokens}");
            TestContext.Out.WriteLine($"  Tools: {string.Join(" ; ", calledTools)}");
            TestContext.Out.WriteLine($"  Reply: {reply}");
            return (reply, rounds, calledTools);
        }

        TestContext.Out.WriteLine($"GroundTruth: push3=[{push1.Title}(100.45%), {push2.Title}(100.38%), {push3.Title}(100.21%)], AP={expectedApCount}, 彩将gaps=[{gap1.Song.Title}(99.62%), {gap2.Song.Title}(未打)]");

        // Prompt 1: Quoted B50 weakness & 3 easiest SSS+ push recommendations
        var q1Text = $"[引用的魔理沙B50成绩图精确元数据]\n{quotedSnapshot.FormatPromptMetadata()}\n\n[当前提问] TestMaster: 帮我看看这张B50有什么短板，推荐3张最容易推分上鸟加的";
        var (r1, rounds1, calls1) = await RunLivePrompt(q1Text, quotedSnapshot);
        Assert.Multiple(() =>
        {
            Assert.That(rounds1, Is.GreaterThanOrEqualTo(1));
            Assert.That(calls1.Any(c => c.StartsWith("get_player_maimai_b50") || c.StartsWith("query_player_maimai_scores")), Is.True);
            Assert.That(r1, Does.Contain(push1.Title).IgnoreCase);
            Assert.That(r1, Does.Contain(push2.Title).IgnoreCase);
            Assert.That(r1, Does.Contain(push3.Title).IgnoreCase);
        });

        // Prompt 2: All-scores 14+ close to SSS+ (99.8%~100.49%) + total AP count
        var (r2, rounds2, calls2) = await RunLivePrompt(
            "[当前提问] TestMaster: 我全成绩里有哪些14+差一点上鸟加（99.8%到100.49%）？另外我全曲库一共有多少个AP？",
            snapshotForCtx: null);
        Assert.Multiple(() =>
        {
            Assert.That(rounds2, Is.GreaterThanOrEqualTo(1));
            Assert.That(calls2.Any(c => c.StartsWith("query_player_maimai_scores")), Is.True);
            Assert.That(r2, Does.Contain(push1.Title).IgnoreCase);
            Assert.That(r2, Does.Contain(push2.Title).IgnoreCase);
            Assert.That(r2, Does.Contain(push3.Title).IgnoreCase);
            Assert.That(r2, Does.Contain("12"), "全曲库精确 AP 总数应为 12（含 AP+）");
        });

        // Prompt 3: 彩将 plate gaps
        var (r3, rounds3, calls3) = await RunLivePrompt(
            "[当前提问] TestMaster: 我彩将还差哪几首没鸟？",
            snapshotForCtx: null);
        Assert.Multiple(() =>
        {
            Assert.That(rounds3, Is.GreaterThanOrEqualTo(1));
            Assert.That(calls3.Any(c => c.StartsWith("query_player_maimai_scores")), Is.True);
            Assert.That(r3, Does.Contain(gap1.Song.Title).IgnoreCase);
            Assert.That(r3, Does.Contain(gap2.Song.Title).IgnoreCase);
        });
    }

    [Test]
    public async Task QueryPlayerScores_ShouldSortByTrueBreak_AndAttachBreakAndFittingMetadata()
    {
        var chartDir = Path.Combine(_tempDir, "charts");
        Directory.CreateDirectory(chartDir);

        // Song 11001 (DX2024): 25 total breaks, but 20 EX + 2 BreakSlide -> only 3 true breaks
        var ma2FakeHeavy = """
            RESOLUTION	384
            BPM_DEF	180.000
            BPM	0	0	180.000
            BRTAP	1	0	0
            BRSTR	1	96	1
            BRHLD	1	192	2	96
            BXTAP	2	0	0
            BXTAP	2	24	1
            BXTAP	2	48	2
            BXTAP	2	72	3
            BXTAP	2	96	4
            BXTAP	2	120	5
            BXTAP	2	144	6
            BXTAP	2	168	7
            BXTAP	2	192	0
            BXTAP	2	216	1
            BXTAP	2	240	2
            BXTAP	2	264	3
            BXTAP	2	288	4
            BXTAP	2	312	5
            BXTAP	2	336	6
            BXTAP	2	360	7
            BXSTR	3	0	0
            BXSTR	3	96	1
            BXHLD	3	192	2	96
            BXHLD	3	288	3	96
            BRSI_	4	0	0	96	96	4
            BRSI_	4	192	1	96	96	5
            """;

        // Song 11002 (DX2025): 12 total breaks = 10 true (6 Tap + 2 Star + 2 Hold) + 1 EX + 1 BreakSlide
        var ma2TrueHeavy = """
            RESOLUTION	384
            BPM_DEF	200.000
            BPM	0	0	200.000
            BRTAP	1	0	0
            BRTAP	1	48	1
            BRTAP	1	96	2
            BRTAP	1	144	3
            BRTAP	1	192	4
            BRTAP	1	240	5
            BRSTR	2	0	0
            BRSTR	2	96	1
            BRHLD	2	192	2	96
            BRHLD	2	288	3	96
            BXTAP	3	0	4
            BRSI_	3	192	5	96	96	1
            """;

        File.WriteAllText(Path.Combine(chartDir, "11001_03.ma2"), ma2FakeHeavy);
        File.WriteAllText(Path.Combine(chartDir, "11002_03.ma2"), ma2TrueHeavy);

        var manifestJson = JsonConvert.SerializeObject(new[]
        {
            new
            {
                id = 11001L, title = "FakeBreakHeaven", artist = "A", bpm = 180.0, genre = "舞萌",
                version = "24500", addVersion = "BUDDiES PLUS", isUtage = false,
                charts = new[] { new { diffIdx = 3, file = "11001_03.ma2", format = "ma2", level = 13, levelDecimal = 5, notesDesigner = "T", isEnable = true } }
            },
            new
            {
                id = 11002L, title = "TrueBreakBoss", artist = "B", bpm = 200.0, genre = "舞萌",
                version = "25500", addVersion = "PRiSM", isUtage = false,
                charts = new[] { new { diffIdx = 3, file = "11002_03.ma2", format = "ma2", level = 14, levelDecimal = 0, notesDesigner = "T", isEnable = true } }
            }
        });
        File.WriteAllText(Path.Combine(chartDir, "manifest.json"), manifestJson);

        var chartCatalog = new Ma2ChartCatalog(chartDir);

        // Song 500 (pre-FESTiVAL SD, absent from ma2 catalog -> fallback 100% true break = 8)
        var sFake = MakeSong(11001, "FakeBreakHeaven", "DX", "A", "舞萌DX 2024", false, [7.0, 9.0, 12.0, 13.5],
            notes: [[100, 10, 10, 10, 5], [100, 10, 10, 10, 5], [200, 20, 20, 10, 10], [500, 30, 40, 20, 25]]);
        var sTrue = MakeSong(11002, "TrueBreakBoss", "DX", "B", "舞萌DX 2025", false, [7.0, 9.0, 12.0, 14.0],
            notes: [[100, 10, 10, 10, 5], [100, 10, 10, 10, 5], [200, 20, 20, 10, 10], [800, 40, 60, 30, 12]]);
        var sPreFes = MakeSong(500, "ClassicTrueBreak", "SD", "C", "maimai FiNALE", false, [6.0, 8.0, 11.0, 13.8],
            notes: [[100, 10, 10, 5], [100, 10, 10, 5], [200, 20, 20, 5], [600, 30, 50, 8]]);
        var sNonApp = MakeSong(11003, "Not101Chart", "DX", "D", "maimai FiNALE", false, [6.0, 8.0, 11.0, 14.5],
            notes: [[100, 10, 10, 10, 5], [100, 10, 10, 10, 5], [200, 20, 20, 10, 5], [900, 50, 70, 20, 99]]);

        var aliasPath = Path.Combine(_tempDir, "break_aliases.tsv");
        File.WriteAllText(aliasPath, "");
        var db = new SongDb<MaiMaiSong>(
            aliasPath,
            Path.Combine(_tempDir, "break_tmp_aliases.tsv"),
            () => [sFake, sTrue, sPreFes, sNonApp]);

        var scores = new Dictionary<(long, int), SongScore>
        {
            [(11001, 3)] = MakeScore(11001, 3, 13.5, 101.0000, "app", "fdx"),
            [(11002, 3)] = MakeScore(11002, 3, 14.0, 101.0000, "app", "fs"),
            [(500, 3)] = MakeScore(500, 3, 13.8, 101.0000, "app", ""),
            [(11003, 3)] = MakeScore(11003, 3, 14.5, 100.8500, "ap", "")
        };
        var dataset = new MaiMaiPlayerScoreDataset(
            "Test101Player",
            "all_scores",
            "diving_fish_dev",
            123456,
            null,
            scores,
            null,
            null,
            null,
            DateTimeOffset.UtcNow);

        var diffCatalog = RecommendationDifficultyCatalog.FromJson("""
        {
          "11001": { "charts": [{ "li": 3, "ds": 13.5, "kind": "fitted_ds", "pooled": -0.20, "badge": { "rank": 10, "of": 50, "ap_rate_pct": 28.5 } }] },
          "11002": { "charts": [{ "li": 3, "ds": 14.0, "kind": "fitted_ds", "pooled": 0.22, "badge": { "rank": 1, "of": 50, "ap_rate_pct": 9.4 } }] },
          "500":   { "charts": [{ "li": 3, "ds": 13.8, "kind": "fitted_ds", "pooled": 0.35, "badge": { "rank": 2, "of": 50, "ap_rate_pct": 11.2 } }] }
        }
        """);

        var tools = new MaiMaiPlayerChatTools(
            db,
            new MaiMaiPlayerContext(123456, []),
            new MaiMaiPlayerScoreCache(),
            (_, _) => Task.FromResult(dataset),
            chartCatalog: chartCatalog,
            difficultyCatalog: diffCatalog);

        // 1. 101% sorted by true_break_desc: TrueBreakBoss (10) > ClassicTrueBreak (8) > FakeBreakHeaven (3)
        //    (Not101Chart with 99 breaks must be excluded by min_ach=101)
        var byTrueBreak = await tools.QueryPlayerScoresAsync(new JObject
        {
            ["min_ach"] = 101.0,
            ["sort_by"] = "true_break_desc",
            ["limit"] = 10
        });
        var tbItems = (JArray)byTrueBreak["items"]!;
        Assert.Multiple(() =>
        {
            Assert.That(byTrueBreak["totalMatched"]!.Value<int>(), Is.EqualTo(3));
            Assert.That(tbItems.Count, Is.EqualTo(3));
            Assert.That(tbItems[0]!["songId"]!.Value<long>(), Is.EqualTo(11002));
            Assert.That(tbItems[0]!["trueBreak"]!.Value<int>(), Is.EqualTo(10));
            Assert.That(tbItems[0]!["totalBreak"]!.Value<int>(), Is.EqualTo(12));
            Assert.That(tbItems[0]!["exBreak"]!.Value<int>(), Is.EqualTo(1));
            Assert.That(tbItems[0]!["breakSlide"]!.Value<int>(), Is.EqualTo(1));
            Assert.That(tbItems[0]!["fittedDs"]!.Value<double>(), Is.EqualTo(14.22));
            Assert.That(tbItems[0]!["ssspToApRatePct"]!.Value<double>(), Is.EqualTo(9.4));

            Assert.That(tbItems[1]!["songId"]!.Value<long>(), Is.EqualTo(500));
            Assert.That(tbItems[1]!["trueBreak"]!.Value<int>(), Is.EqualTo(8));
            Assert.That(tbItems[1]!["trueBreakRatioPct"]!.Value<double>(), Is.EqualTo(100.0));

            Assert.That(tbItems[2]!["songId"]!.Value<long>(), Is.EqualTo(11001));
            Assert.That(tbItems[2]!["trueBreak"]!.Value<int>(), Is.EqualTo(3));
            Assert.That(tbItems[2]!["totalBreak"]!.Value<int>(), Is.EqualTo(25));
            Assert.That(tbItems[2]!["exBreak"]!.Value<int>(), Is.EqualTo(20));
            Assert.That(tbItems[2]!["breakSlide"]!.Value<int>(), Is.EqualTo(2));
        });

        // 2. 101% sorted by break_desc: FakeBreakHeaven (25) > TrueBreakBoss (12) > ClassicTrueBreak (8)
        var byTotalBreak = await tools.QueryPlayerScoresAsync(new JObject
        {
            ["fc"] = "app",
            ["sort_by"] = "break_desc",
            ["limit"] = 10
        });
        var brkItems = (JArray)byTotalBreak["items"]!;
        Assert.That(brkItems[0]!["songId"]!.Value<long>(), Is.EqualTo(11001));
        Assert.That(brkItems[1]!["songId"]!.Value<long>(), Is.EqualTo(11002));

        // 3. 101% sorted by ex_break_desc: FakeBreakHeaven (20) > TrueBreakBoss (1)
        var byExBreak = await tools.QueryPlayerScoresAsync(new JObject
        {
            ["fc"] = "app",
            ["sort_by"] = "ex_break_desc",
            ["limit"] = 10
        });
        var exItems = (JArray)byExBreak["items"]!;
        Assert.That(exItems.Count, Is.EqualTo(2));
        Assert.That(exItems[0]!["songId"]!.Value<long>(), Is.EqualTo(11001));
        Assert.That(exItems[1]!["songId"]!.Value<long>(), Is.EqualTo(11002));

        // 4. 101% sorted by ap_hardest: TrueBreakBoss (9.4%) > ClassicTrueBreak (11.2%) > FakeBreakHeaven (28.5%)
        var byApHardest = await tools.QueryPlayerScoresAsync(new JObject
        {
            ["fc"] = "app",
            ["sort_by"] = "ap_hardest",
            ["limit"] = 10
        });
        var apItems = (JArray)byApHardest["items"]!;
        Assert.That(apItems[0]!["songId"]!.Value<long>(), Is.EqualTo(11002));
        Assert.That(apItems[1]!["songId"]!.Value<long>(), Is.EqualTo(500));
        Assert.That(apItems[2]!["songId"]!.Value<long>(), Is.EqualTo(11001));
    }

    [Test]
    public async Task ResolveTarget_ShouldBlockBledUsernameFromHistory_AndPreserveAtMentionPlaceholder()
    {
        var db = CreateRichFixtureSongDb();
        var fetchedTargets = new List<MaiMaiPlayerTarget>();

        Task<MaiMaiPlayerScoreDataset> FakeFetcher(MaiMaiPlayerTarget target, CancellationToken _)
        {
            fetchedTargets.Add(target);
            var label = target.Username ?? $"QQ-{target.Qq}";
            return Task.FromResult(new MaiMaiPlayerScoreDataset(
                label,
                "all_scores",
                "diving_fish_dev",
                target.Qq,
                target.Username,
                BuildStandardScoreMap(db),
                null,
                null,
                null,
                DateTimeOffset.UtcNow));
        }

        // Case 1: Exact reproduction — user @'d player 888888, LLM bled "akashi_" from recent group chat history
        var ctxAtBleed = new MaiMaiPlayerContext(
            SenderQq: 203497,
            MentionedQqs: [888888],
            QuotedB50Snapshot: null,
            CurrentUserPrompt: "深入研究 @被@群友 这个人尽可能多的谱面成绩，告诉我他的弱点",
            IsQuoteContinuation: false);
        var toolsAtBleed = new MaiMaiPlayerChatTools(db, ctxAtBleed, new MaiMaiPlayerScoreCache(), FakeFetcher);
        var resAtBleed = await toolsAtBleed.GetPlayerB50Async(new JObject { ["username"] = "akashi_" });
        Assert.Multiple(() =>
        {
            Assert.That(resAtBleed["found"]!.Value<bool>(), Is.True);
            Assert.That(resAtBleed["targetResolved"]!.Value<string>(), Is.EqualTo("mentioned"));
            Assert.That(fetchedTargets[^1].Qq, Is.EqualTo(888888));
            Assert.That(fetchedTargets[^1].Username, Is.Null);
        });

        // Case 2: Brand-new self query ("查我的成绩"), LLM bled "akashi_" from recent group chat history -> fall back to self
        var ctxSelfBleed = new MaiMaiPlayerContext(
            SenderQq: 203497,
            MentionedQqs: [],
            QuotedB50Snapshot: null,
            CurrentUserPrompt: "查一下我的B50",
            IsQuoteContinuation: false);
        var toolsSelfBleed = new MaiMaiPlayerChatTools(db, ctxSelfBleed, new MaiMaiPlayerScoreCache(), FakeFetcher);
        var resSelfBleed = await toolsSelfBleed.GetPlayerB50Async(new JObject { ["username"] = "akashi_" });
        Assert.Multiple(() =>
        {
            Assert.That(resSelfBleed["targetResolved"]!.Value<string>(), Is.EqualTo("self"));
            Assert.That(fetchedTargets[^1].Qq, Is.EqualTo(203497));
            Assert.That(fetchedTargets[^1].Username, Is.Null);
        });

        // Case 3: User explicitly typed "akashi_" in current prompt -> honor username
        var ctxExplicitUser = new MaiMaiPlayerContext(
            SenderQq: 203497,
            MentionedQqs: [],
            QuotedB50Snapshot: null,
            CurrentUserPrompt: "帮我查水鱼号 akashi_ 的B50",
            IsQuoteContinuation: false);
        var toolsExplicitUser = new MaiMaiPlayerChatTools(db, ctxExplicitUser, new MaiMaiPlayerScoreCache(), FakeFetcher);
        var resExplicitUser = await toolsExplicitUser.GetPlayerB50Async(new JObject { ["username"] = "akashi_" });
        Assert.Multiple(() =>
        {
            Assert.That(resExplicitUser["targetResolved"]!.Value<string>(), Is.EqualTo("username"));
            Assert.That(fetchedTargets[^1].Username, Is.EqualTo("akashi_"));
        });

        // Case 4: Quote-reply continuation (no @, no quoted B50) -> still allows username from earlier turn
        var ctxFollowUp = new MaiMaiPlayerContext(
            SenderQq: 203497,
            MentionedQqs: [],
            QuotedB50Snapshot: null,
            CurrentUserPrompt: "他14+怎么样",
            IsQuoteContinuation: true);
        var toolsFollowUp = new MaiMaiPlayerChatTools(db, ctxFollowUp, new MaiMaiPlayerScoreCache(), FakeFetcher);
        var resFollowUp = await toolsFollowUp.GetPlayerB50Async(new JObject { ["username"] = "akashi_" });
        Assert.Multiple(() =>
        {
            Assert.That(resFollowUp["targetResolved"]!.Value<string>(), Is.EqualTo("username"));
            Assert.That(fetchedTargets[^1].Username, Is.EqualTo("akashi_"));
        });

        // Case 5: InjectAtPlaceholdersIfNeeded preserves non-bot @ mention while ignoring @bot
        var msg = new Message(
            new MessageChain(
                new MessageDataId(1, 0),
                new MessageDataAt(999999, "Bot"),
                new MessageDataText("魔理沙 深入研究 "),
                new MessageDataAt(888888, ""),
                new MessageDataText(" 这个人尽可能多的谱面成绩")),
            null!);
        var injected = MarisaChat.InjectAtPlaceholdersIfNeeded(msg, "深入研究  这个人尽可能多的谱面成绩", botQq: 999999);
        Assert.Multiple(() =>
        {
            Assert.That(injected, Does.Contain("@被@群友"));
            Assert.That(injected, Does.Not.StartWith("魔理沙"));
            Assert.That(injected, Does.Not.Contain("Bot"));
        });
    }

    [Test]
    public async Task DualVersionB15_ShouldIncludeBothPrismPlusAndCircleInB15_OnlyWhenEnabled()
    {
        var prevDual = MaiMaiSongInfo.DualVersionB15Override;
        try
        {
            var prismOld = MakeSong(11500, "PRiSM Old", "DX", "A", "maimai でらっくす PRiSM", isNew: false, [7.0, 9.0, 12.0, 14.0]);
            var prismPlus = MakeSong(11820, "PRiSM Plus Track", "DX", "B", "maimai でらっくす PRiSM PLUS", isNew: false, [7.0, 9.0, 12.0, 14.5]);
            var circleNew = MakeSong(12010, "CiRCLE Track", "DX", "C", "maimai でらっくす CiRCLE", isNew: true, [7.0, 9.0, 12.0, 14.6]);

            var aliasPath = Path.Combine(_tempDir, "dual_b15_aliases.tsv");
            File.WriteAllText(aliasPath, "");
            var db = new SongDb<MaiMaiSong>(aliasPath, Path.Combine(_tempDir, "dual_b15_tmp.tsv"), () => [prismOld, prismPlus, circleNew]);

            var scores = new Dictionary<(long, int), SongScore>
            {
                [(11500, 3)] = MakeScore(11500, 3, 14.0, 100.5000, "ap"),
                [(11820, 3)] = MakeScore(11820, 3, 14.5, 100.5000, "ap"),
                [(12010, 3)] = MakeScore(12010, 3, 14.6, 100.5000, "ap"),
            };
            var dataset = new MaiMaiPlayerScoreDataset(
                "DualB15Tester", "all_scores", "diving_fish_dev", 123456, null, scores, null, null, null, DateTimeOffset.UtcNow);

            // Disabled: only is_new=true (CiRCLE) is in B15; PRiSM PLUS stays in B35
            MaiMaiSongInfo.DualVersionB15Override = false;
            Assert.Multiple(() =>
            {
                Assert.That(prismOld.Info.IsNew, Is.False);
                Assert.That(prismPlus.Info.IsNew, Is.False);
                Assert.That(circleNew.Info.IsNew, Is.True);
            });

            var toolsOff = new MaiMaiPlayerChatTools(db, new MaiMaiPlayerContext(123456, []), new MaiMaiPlayerScoreCache(), (_, _) => Task.FromResult(dataset));
            var b50Off = await toolsOff.GetPlayerB50Async(new JObject());
            Assert.Multiple(() =>
            {
                Assert.That(b50Off["dualVersionB15Enabled"]!.Value<bool>(), Is.False);
                Assert.That(((JArray)b50Off["b15"]!).Count, Is.EqualTo(1));
                Assert.That(((JArray)b50Off["b35"]!).Count, Is.EqualTo(2));
            });

            // Enabled: BOTH PRiSM PLUS (DX2026) and CiRCLE (DX2027) go into B15; PRiSM stays in B35
            MaiMaiSongInfo.DualVersionB15Override = true;
            Assert.Multiple(() =>
            {
                Assert.That(prismOld.Info.IsNew, Is.False);
                Assert.That(prismPlus.Info.IsNew, Is.True);
                Assert.That(circleNew.Info.IsNew, Is.True);
            });

            var toolsOn = new MaiMaiPlayerChatTools(db, new MaiMaiPlayerContext(123456, []), new MaiMaiPlayerScoreCache(), (_, _) => Task.FromResult(dataset));
            var b50On = await toolsOn.GetPlayerB50Async(new JObject());
            Assert.Multiple(() =>
            {
                Assert.That(b50On["dualVersionB15Enabled"]!.Value<bool>(), Is.True);
                Assert.That(((JArray)b50On["b15"]!).Count, Is.EqualTo(2));
                Assert.That(((JArray)b50On["b35"]!).Count, Is.EqualTo(1));
            });
        }
        finally
        {
            MaiMaiSongInfo.DualVersionB15Override = prevDual;
        }
    }
}
