using System;
using System.Collections.Generic;
using System.Dynamic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Marisa.BotDriver;
using Marisa.BotDriver.DI;
using Marisa.BotDriver.DI.Message;
using Marisa.BotDriver.Entity.Message;
using Marisa.BotDriver.Entity.MessageData;
using Marisa.BotDriver.Entity.MessageSender;
using Marisa.BotDriver.Plugin;
using Marisa.BotDriver.Plugin.Attributes;
using Marisa.BotDriver.Plugin.Trigger;
using Marisa.Configuration;
using Marisa.Plugin.MaiMaiDx;
using Marisa.Plugin.Shared.Dialog;
using Marisa.Plugin.Shared.MaiMaiDx;
using Marisa.Plugin.Shared.MaiMaiDx.DataFetcher;
using Marisa.Plugin.Shared.Util;
using Marisa.Plugin.Shared.Util.SongDb;
using Microsoft.Extensions.DependencyInjection;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using MaiMaiDxPlugin = Marisa.Plugin.MaiMaiDx.MaiMaiDx;

namespace Marisa.Plugin.Test;

[TestFixture]
[NonParallelizable]
public class MaiGroupRankTest
{
    private const long BotSelfQq = 999888777L;

    private static readonly FieldInfo[] DispatcherCaches =
    [
        typeof(MessageDispatcher).GetField("_plugins", BindingFlags.Static | BindingFlags.NonPublic)!,
        typeof(MessageDispatcher).GetField("_commands", BindingFlags.Static | BindingFlags.NonPublic)!,
        typeof(MessageDispatcher).GetField("_subCommands", BindingFlags.Static | BindingFlags.NonPublic)!
    ];

    private string _testRoot = null!;
    private string _sourceConfig = null!;
    private object?[] _savedDispatcherCaches = null!;
    private bool _savedDisableWebApi;
    private bool? _savedApBonusOverride;
    private readonly List<SongDb<MaiMaiSong>> _createdSongDbs = [];
    private readonly List<(long? GroupId, long? UserId)> _trackedDialogKeys = [];

    [SetUp]
    public void SetUp()
    {
        _testRoot = Path.Combine(Path.GetTempPath(), nameof(MaiGroupRankTest), Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_testRoot);
        _sourceConfig = Path.GetFullPath(Path.Combine(TestContext.CurrentContext.TestDirectory, "../../../..", "Marisa.StartUp/config.yaml"));
        _savedDispatcherCaches = DispatcherCaches.Select(f => f.GetValue(null)).ToArray();
        _savedDisableWebApi = WebApi.DisableWebApi;
        _savedApBonusOverride = SongScore.ApRatingBonusOverride;

        WebApi.DisableWebApi = true;
        SongScore.ApRatingBonusOverride = false;
        MaiMaiPlayerScoreCache.Default.Clear();
        BotCardSnapshotStore.Default.Clear();

        WriteIsolatedConfig();
    }

    [TearDown]
    public void TearDown()
    {
        foreach (var key in _trackedDialogKeys)
        {
            DialogManager.RemoveDialog(key);
        }
        _trackedDialogKeys.Clear();

        foreach (var db in _createdSongDbs)
        {
            db.Reset();
        }
        _createdSongDbs.Clear();

        WebApi.DisableWebApi = _savedDisableWebApi;
        SongScore.ApRatingBonusOverride = _savedApBonusOverride;
        ClearActiveInstance();
        MaiMaiPlayerScoreCache.Default.Clear();
        BotCardSnapshotStore.Default.Clear();

        for (var i = 0; i < DispatcherCaches.Length; i++)
        {
            DispatcherCaches[i].SetValue(null, _savedDispatcherCaches[i]);
        }

        ConfigurationManager.SetConfigFilePath(_sourceConfig);
        if (Directory.Exists(_testRoot))
        {
            try
            {
                Directory.Delete(_testRoot, recursive: true);
            }
            catch
            {
                // Best-effort cleanup of temp directory.
            }
        }
    }

    #region 1. Explicit Membership & Store Isolation (MaiGroupRankStore)

    [Test]
    public async Task Store_JoinUpdateLeaveRejoin_PersistsAtomically_AndSupportsRejoin()
    {
        var t0 = new DateTimeOffset(2026, 6, 1, 10, 0, 0, TimeSpan.Zero);
        var clock = new FakeTimeProvider(t0);
        var store = new MaiGroupRankStore(Path.Combine(_testRoot, "store-data"), clock);
        const long groupId = 900001;
        const long qq = 1000001;

        var firstJoin = await store.JoinAsync(groupId, qq, "  玩家甲\n测试  ");
        var filePath = store.GetGroupFilePath(groupId);
        var leftoverTmp = Directory.GetFiles(Path.GetDirectoryName(filePath)!, "*.tmp");

        Assert.Multiple(() =>
        {
            Assert.That(firstJoin.Joined, Is.True);
            Assert.That(firstJoin.IsNewMember, Is.True);
            Assert.That(firstJoin.IsBanned, Is.False);
            Assert.That(firstJoin.Member, Is.Not.Null);
            Assert.That(firstJoin.Member!.Nickname, Is.EqualTo("玩家甲 测试"));
            Assert.That(firstJoin.Member.JoinedAtUtc, Is.EqualTo(t0));
            Assert.That(File.Exists(filePath), Is.True);
            Assert.That(leftoverTmp, Is.Empty);
        });

        // Re-join updates nickname and timestamp; empty nickname preserves previous nickname.
        clock.Advance(TimeSpan.FromMinutes(10));
        var secondJoin = await store.JoinAsync(groupId, qq, "玩家甲改名");
        clock.Advance(TimeSpan.FromMinutes(5));
        var emptyNickJoin = await store.JoinAsync(groupId, qq, "   ");

        Assert.Multiple(() =>
        {
            Assert.That(secondJoin.Joined, Is.True);
            Assert.That(secondJoin.IsNewMember, Is.False);
            Assert.That(secondJoin.Member!.Nickname, Is.EqualTo("玩家甲改名"));
            Assert.That(secondJoin.Member.JoinedAtUtc, Is.EqualTo(t0.AddMinutes(10)));

            Assert.That(emptyNickJoin.Joined, Is.True);
            Assert.That(emptyNickJoin.IsNewMember, Is.False);
            Assert.That(emptyNickJoin.Member!.Nickname, Is.EqualTo("玩家甲改名"));
            Assert.That(emptyNickJoin.Member.JoinedAtUtc, Is.EqualTo(t0.AddMinutes(15)));
        });

        // Leave removes member; leaving again reports not-a-member.
        var leave = await store.LeaveAsync(groupId, qq);
        var leaveAgain = await store.LeaveAsync(groupId, qq);
        Assert.Multiple(() =>
        {
            Assert.That(leave.Left, Is.True);
            Assert.That(leave.WasMember, Is.True);
            Assert.That(leave.IsBanned, Is.False);
            Assert.That(leaveAgain.Left, Is.False);
            Assert.That(leaveAgain.WasMember, Is.False);
            Assert.That(leaveAgain.IsBanned, Is.False);
        });
        Assert.That(await store.IsActiveMemberAsync(groupId, qq), Is.False);
        Assert.That(await store.GetActiveMembersAsync(groupId), Is.Empty);

        // Voluntary leave allows immediate rejoin.
        clock.Advance(TimeSpan.FromMinutes(1));
        var rejoin = await store.JoinAsync(groupId, qq, "回归玩家甲");
        Assert.Multiple(() =>
        {
            Assert.That(rejoin.Joined, Is.True);
            Assert.That(rejoin.IsNewMember, Is.True);
            Assert.That(rejoin.IsBanned, Is.False);
            Assert.That(rejoin.Member!.Nickname, Is.EqualTo("回归玩家甲"));
        });
        Assert.That(await store.IsActiveMemberAsync(groupId, qq), Is.True);
    }

    [Test]
    public async Task Store_KickBlocksSelfRejoin_LeaveDoesNotUnban_AndRestoreRemovesBanWithoutAutoJoin()
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 6, 1, 12, 0, 0, TimeSpan.Zero));
        var store = new MaiGroupRankStore(Path.Combine(_testRoot, "store-kick"), clock);
        const long groupId = 900002;
        const long memberQq = 1000010;
        const long nonMemberQq = 1000011;

        await store.JoinAsync(groupId, memberQq, "活跃成员");

        // Kick active member -> banned, removed from active list.
        var kick = await store.KickAsync(groupId, memberQq);
        var kickAgain = await store.KickAsync(groupId, memberQq);
        Assert.Multiple(() =>
        {
            Assert.That(kick.Kicked, Is.True);
            Assert.That(kick.WasActiveMember, Is.True);
            Assert.That(kick.AlreadyBanned, Is.False);
            Assert.That(kick.Member.Banned, Is.True);
            Assert.That(kick.Member.Active, Is.False);

            Assert.That(kickAgain.Kicked, Is.False);
            Assert.That(kickAgain.AlreadyBanned, Is.True);
        });
        Assert.That(await store.IsActiveMemberAsync(groupId, memberQq), Is.False);
        Assert.That(await store.IsBannedAsync(groupId, memberQq), Is.True);
        Assert.That(await store.GetActiveMembersAsync(groupId), Is.Empty);

        // Self-rejoin must be rejected while banned.
        var blockedJoin = await store.JoinAsync(groupId, memberQq, "企图重加");
        Assert.Multiple(() =>
        {
            Assert.That(blockedJoin.Joined, Is.False);
            Assert.That(blockedJoin.IsNewMember, Is.False);
            Assert.That(blockedJoin.IsBanned, Is.True);
        });

        // Self-leave must NOT unban the kicked user.
        var leaveWhileBanned = await store.LeaveAsync(groupId, memberQq);
        Assert.Multiple(() =>
        {
            Assert.That(leaveWhileBanned.Left, Is.False);
            Assert.That(leaveWhileBanned.WasMember, Is.False);
            Assert.That(leaveWhileBanned.IsBanned, Is.True);
        });
        Assert.That(await store.IsBannedAsync(groupId, memberQq), Is.True);

        // Pre-banning a user who has not joined yet also blocks future JoinAsync.
        var preKick = await store.KickAsync(groupId, nonMemberQq);
        var preBlockedJoin = await store.JoinAsync(groupId, nonMemberQq, "未入榜被踢");
        Assert.Multiple(() =>
        {
            Assert.That(preKick.Kicked, Is.True);
            Assert.That(preKick.WasActiveMember, Is.False);
            Assert.That(preBlockedJoin.Joined, Is.False);
            Assert.That(preBlockedJoin.IsBanned, Is.True);
        });

        // Restore removes ban without silently auto-joining; user can explicitly JoinAsync afterwards.
        var restore = await store.RestoreAsync(groupId, memberQq);
        var restoreNotBanned = await store.RestoreAsync(groupId, memberQq);
        Assert.Multiple(() =>
        {
            Assert.That(restore.Unbanned, Is.True);
            Assert.That(restore.WasBanned, Is.True);
            Assert.That(restore.IsCurrentlyActive, Is.False);

            Assert.That(restoreNotBanned.Unbanned, Is.False);
            Assert.That(restoreNotBanned.WasBanned, Is.False);
            Assert.That(restoreNotBanned.IsCurrentlyActive, Is.False);
        });
        Assert.That(await store.IsBannedAsync(groupId, memberQq), Is.False);
        Assert.That(await store.IsActiveMemberAsync(groupId, memberQq), Is.False);

        var rejoinAfterRestore = await store.JoinAsync(groupId, memberQq, "解封回归");
        Assert.Multiple(() =>
        {
            Assert.That(rejoinAfterRestore.Joined, Is.True);
            Assert.That(rejoinAfterRestore.IsNewMember, Is.True);
            Assert.That(rejoinAfterRestore.IsBanned, Is.False);
        });

        // Restoring an already active member reports IsCurrentlyActive = true.
        var restoreActive = await store.RestoreAsync(groupId, memberQq);
        Assert.Multiple(() =>
        {
            Assert.That(restoreActive.Unbanned, Is.False);
            Assert.That(restoreActive.WasBanned, Is.False);
            Assert.That(restoreActive.IsCurrentlyActive, Is.True);
        });
    }

    [Test]
    public async Task Store_TouchNickname_NeverAutoJoins_AndIgnoresBannedUsers()
    {
        var store = new MaiGroupRankStore(Path.Combine(_testRoot, "store-touch"));
        const long emptyGroupId = 900003;
        const long activeGroupId = 900004;
        const long strangerQq = 1000020;
        const long joinedQq = 1000021;
        const long bannedQq = 1000022;

        // Touch on a group with no file must not create any file or auto-join.
        var touchedEmpty = await store.TouchNicknameAsync(emptyGroupId, strangerQq, "路人甲");
        Assert.Multiple(() =>
        {
            Assert.That(touchedEmpty, Is.False);
            Assert.That(File.Exists(store.GetGroupFilePath(emptyGroupId)), Is.False);
        });
        Assert.That(await store.IsActiveMemberAsync(emptyGroupId, strangerQq), Is.False);

        // Setup activeGroupId with one active and one banned user.
        await store.JoinAsync(activeGroupId, joinedQq, "旧昵称");
        await store.JoinAsync(activeGroupId, bannedQq, "被踢昵称");
        await store.KickAsync(activeGroupId, bannedQq);

        // Touch for stranger in existing group -> strictly no-op.
        var touchedStranger = await store.TouchNicknameAsync(activeGroupId, strangerQq, "潜伏路人");
        // Touch for banned user -> strictly no-op.
        var touchedBanned = await store.TouchNicknameAsync(activeGroupId, bannedQq, "企图改名");
        // Touch for active user with same nickname -> false (no unnecessary write).
        var touchedSame = await store.TouchNicknameAsync(activeGroupId, joinedQq, "旧昵称");
        // Touch for active user with whitespace -> false.
        var touchedBlank = await store.TouchNicknameAsync(activeGroupId, joinedQq, "   ");
        // Touch for active user with new nickname -> true and persisted.
        var touchedUpdated = await store.TouchNicknameAsync(activeGroupId, joinedQq, "新昵称");

        var activeMembers = await store.GetActiveMembersAsync(activeGroupId);
        var bannedRecord = await store.GetMemberAsync(activeGroupId, bannedQq);

        Assert.Multiple(() =>
        {
            Assert.That(touchedStranger, Is.False);
            Assert.That(touchedBanned, Is.False);
            Assert.That(touchedSame, Is.False);
            Assert.That(touchedBlank, Is.False);
            Assert.That(touchedUpdated, Is.True);
            Assert.That(activeMembers.Count, Is.EqualTo(1));
            Assert.That(activeMembers[0].Qq, Is.EqualTo(joinedQq));
            Assert.That(activeMembers[0].Nickname, Is.EqualTo("新昵称"));
            Assert.That(bannedRecord!.Nickname, Is.EqualTo("被踢昵称"));
            Assert.That(bannedRecord.Banned, Is.True);
        });
    }

    [Test]
    public async Task Store_ConcurrentJoinsOnSameGroup_PreserveAllMembers()
    {
        var store = new MaiGroupRankStore(Path.Combine(_testRoot, "store-concurrent"));
        const long groupId = 900005;

        var tasks = Enumerable.Range(1, 20)
            .Select(i => store.JoinAsync(groupId, 1000100L + i, $"并发玩家{i:D2}"))
            .ToArray();

        var results = await Task.WhenAll(tasks);
        var active = await store.GetActiveMembersAsync(groupId);

        Assert.Multiple(() =>
        {
            Assert.That(results.All(r => r.Joined && r.IsNewMember), Is.True);
            Assert.That(active.Count, Is.EqualTo(20));
            Assert.That(active.Select(m => m.Qq).ToArray(), Is.EqualTo(Enumerable.Range(1, 20).Select(i => 1000100L + i).ToArray()));
        });
    }

    #endregion

    #region 2. Command Parsing, Difficulty & Version Logo (MaiGroupRankService)

    [Test]
    public void ParseQueryArgs_HandlesSortPageAndPreservesNumericSongId()
    {
        var p1 = MaiGroupRankService.ParseQueryArgs("gdp 紫".AsMemory());
        var p2 = MaiGroupRankService.ParseQueryArgs("gdp 白 dx".AsMemory());
        var p3 = MaiGroupRankService.ParseQueryArgs("dx gdp 白".AsMemory());
        var p4 = MaiGroupRankService.ParseQueryArgs("gdp 紫 p2".AsMemory());
        var p5 = MaiGroupRankService.ParseQueryArgs("gdp 紫 第2页".AsMemory());
        var p6 = MaiGroupRankService.ParseQueryArgs("gdp 紫 P3 dx分".AsMemory());
        var p7 = MaiGroupRankService.ParseQueryArgs("834".AsMemory());
        var p8 = MaiGroupRankService.ParseQueryArgs("834 p2".AsMemory());

        Assert.Multiple(() =>
        {
            Assert.That(p1, Is.EqualTo(new MaiGroupRankParsedArgs("gdp 紫", "achievement", 1, false)));
            Assert.That(p2, Is.EqualTo(new MaiGroupRankParsedArgs("gdp 白", "dx", 1, false)));
            Assert.That(p3, Is.EqualTo(new MaiGroupRankParsedArgs("gdp 白", "dx", 1, false)));
            Assert.That(p4, Is.EqualTo(new MaiGroupRankParsedArgs("gdp 紫", "achievement", 2, true)));
            Assert.That(p5, Is.EqualTo(new MaiGroupRankParsedArgs("gdp 紫", "achievement", 2, true)));
            Assert.That(p6, Is.EqualTo(new MaiGroupRankParsedArgs("gdp 紫", "dx", 3, true)));
            Assert.That(p7, Is.EqualTo(new MaiGroupRankParsedArgs("834", "achievement", 1, false)));
            Assert.That(p8, Is.EqualTo(new MaiGroupRankParsedArgs("834", "achievement", 2, true)));
        });
    }

    [Test]
    public void ResolveSongQuery_HandlesDifficultyAffixesAndProtectsColorPrefixedTitles()
    {
        var gdp = MakeSong(227, "Garakuta Doll Play", "SD", "maimai GreeN", false, [6.0, 9.0, 12.5, 14.2, 14.4]);
        var hakkin = MakeSong(355, "白金ディスコ", "SD", "maimai PLUS", false, [4.0, 7.0, 9.7, 12.6, 13.4]);
        var pandora = MakeSong(834, "PANDORA PARADOXXX", "SD", "maimai FiNALE", false, [7.0, 10.5, 13.7, 14.9, 15.0]);
        var fourChart = MakeSong(11400, "FourChart Song", "DX", "maimai でらっくす PRiSM", true, [5.0, 8.0, 11.5, 13.8]);

        var songDb = BuildSongDb(
            [gdp, hakkin, pandora, fourChart],
            "Garakuta Doll Play\tgdp\t垃圾曲\nPANDORA PARADOXXX\t潘多拉\n");

        var rGdpZi = MaiGroupRankService.ResolveSongQuery(songDb, "gdp 紫".AsMemory());
        var rZiGdp = MaiGroupRankService.ResolveSongQuery(songDb, "紫 gdp".AsMemory());
        var rGdpMas = MaiGroupRankService.ResolveSongQuery(songDb, "gdp mas".AsMemory());
        var rGdpBaiDx = MaiGroupRankService.ResolveSongQuery(songDb, "gdp 白 dx".AsMemory());
        var rGdpZiP2 = MaiGroupRankService.ResolveSongQuery(songDb, "gdp 紫 p2".AsMemory());
        var rGdpZiCnP2 = MaiGroupRankService.ResolveSongQuery(songDb, "gdp 紫 第2页".AsMemory());
        var rHakkinBare = MaiGroupRankService.ResolveSongQuery(songDb, "白金ディスコ".AsMemory());
        var rHakkinBai = MaiGroupRankService.ResolveSongQuery(songDb, "白金ディスコ 白".AsMemory());
        var rHakkinZi = MaiGroupRankService.ResolveSongQuery(songDb, "白金ディスコ 紫".AsMemory());
        var rNumericId = MaiGroupRankService.ResolveSongQuery(songDb, "834".AsMemory());
        var rOmitDiff = MaiGroupRankService.ResolveSongQuery(songDb, "gdp".AsMemory());

        Assert.Multiple(() =>
        {
            Assert.That(rGdpZi.Songs.Select(s => s.Id), Is.EqualTo(new[] { 227L }));
            Assert.That(rGdpZi.RequestedLevelIndex, Is.EqualTo(3));
            Assert.That(rGdpZi.SortMode, Is.EqualTo("achievement"));

            Assert.That(rZiGdp.Songs.Select(s => s.Id), Is.EqualTo(new[] { 227L }));
            Assert.That(rZiGdp.RequestedLevelIndex, Is.EqualTo(3));

            Assert.That(rGdpMas.Songs.Select(s => s.Id), Is.EqualTo(new[] { 227L }));
            Assert.That(rGdpMas.RequestedLevelIndex, Is.EqualTo(3));

            Assert.That(rGdpBaiDx.Songs.Select(s => s.Id), Is.EqualTo(new[] { 227L }));
            Assert.That(rGdpBaiDx.RequestedLevelIndex, Is.EqualTo(4));
            Assert.That(rGdpBaiDx.SortMode, Is.EqualTo("dx"));

            Assert.That(rGdpZiP2.Songs.Select(s => s.Id), Is.EqualTo(new[] { 227L }));
            Assert.That(rGdpZiP2.RequestedLevelIndex, Is.EqualTo(3));
            Assert.That(rGdpZiP2.Page, Is.EqualTo(2));
            Assert.That(rGdpZiP2.HasExplicitPage, Is.True);

            Assert.That(rGdpZiCnP2.Songs.Select(s => s.Id), Is.EqualTo(new[] { 227L }));
            Assert.That(rGdpZiCnP2.RequestedLevelIndex, Is.EqualTo(3));
            Assert.That(rGdpZiCnP2.Page, Is.EqualTo(2));
            Assert.That(rGdpZiCnP2.HasExplicitPage, Is.True);

            // "白金ディスコ" must NOT be stripped into "白" + "金ディスコ".
            Assert.That(rHakkinBare.Songs.Select(s => s.Id), Is.EqualTo(new[] { 355L }));
            Assert.That(rHakkinBare.RequestedLevelIndex, Is.Null);

            // "白金ディスコ 白" and "白金ディスコ 紫" must match title + trailing difficulty.
            Assert.That(rHakkinBai.Songs.Select(s => s.Id), Is.EqualTo(new[] { 355L }));
            Assert.That(rHakkinBai.RequestedLevelIndex, Is.EqualTo(4));
            Assert.That(rHakkinZi.Songs.Select(s => s.Id), Is.EqualTo(new[] { 355L }));
            Assert.That(rHakkinZi.RequestedLevelIndex, Is.EqualTo(3));

            // Pure numeric ID is preserved and not swallowed as page number.
            Assert.That(rNumericId.Songs.Select(s => s.Id), Is.EqualTo(new[] { 834L }));
            Assert.That(rNumericId.Page, Is.EqualTo(1));
            Assert.That(rNumericId.HasExplicitPage, Is.False);

            // Omitting difficulty leaves RequestedLevelIndex null -> defaults to Master (3).
            Assert.That(rOmitDiff.Songs.Select(s => s.Id), Is.EqualTo(new[] { 227L }));
            Assert.That(rOmitDiff.RequestedLevelIndex, Is.Null);
        });
    }

    [Test]
    public void TryResolveLevelIndex_DefaultsToMasterOrHighest_AndRejectsMissingDifficulty()
    {
        var fiveCharts = MakeSong(227, "Garakuta Doll Play", "SD", "maimai GreeN", false, [6.0, 9.0, 12.5, 14.2, 14.4]);
        var fourCharts = MakeSong(11400, "No Remaster Song", "DX", "maimai でらっくす PRiSM", true, [5.0, 8.0, 11.5, 13.8]);
        var utageOneChart = MakeSong(100101, "[協] Utage Chart", "SD", "maimai でらっくす BUDDiES", false, [14.0]);

        Assert.Multiple(() =>
        {
            Assert.That(MaiGroupRankService.TryResolveLevelIndex(fiveCharts, null, out var defFive), Is.True);
            Assert.That(defFive, Is.EqualTo(3));

            Assert.That(MaiGroupRankService.TryResolveLevelIndex(fiveCharts, 4, out var remFive), Is.True);
            Assert.That(remFive, Is.EqualTo(4));

            Assert.That(MaiGroupRankService.TryResolveLevelIndex(fourCharts, null, out var defFour), Is.True);
            Assert.That(defFour, Is.EqualTo(3));

            Assert.That(MaiGroupRankService.TryResolveLevelIndex(fourCharts, 4, out _), Is.False);
            Assert.That(MaiGroupRankService.TryResolveLevelIndex(fourCharts, -1, out _), Is.False);

            Assert.That(MaiGroupRankService.TryResolveLevelIndex(utageOneChart, null, out var defUtage), Is.True);
            Assert.That(defUtage, Is.EqualTo(0));
            Assert.That(MaiGroupRankService.TryResolveLevelIndex(utageOneChart, 3, out _), Is.False);
        });
    }

    [Test]
    public void ResolveVersionLogo_MapsKnownVersions_AndFallsBackSafely()
    {
        Assert.Multiple(() =>
        {
            Assert.That(MaiGroupRankService.ResolveVersionLogo("maimai GreeN"), Is.EqualTo("/assets/maimai/version/Ver120.png"));
            Assert.That(MaiGroupRankService.ResolveVersionLogo("maimai FiNALE"), Is.EqualTo("/assets/maimai/version/Ver199.png"));
            Assert.That(MaiGroupRankService.ResolveVersionLogo("maimai でらっくす PRiSM PLUS"), Is.EqualTo("/assets/maimai/version/Ver255.png"));
            Assert.That(MaiGroupRankService.ResolveVersionLogo("maimai でらっくす CiRCLE"), Is.EqualTo("/assets/maimai/version/Ver260.png"));
            Assert.That(MaiGroupRankService.ResolveVersionLogo("未知版本 XYZ"), Is.EqualTo(MaiGroupRankService.FallbackVersionLogo));
            Assert.That(MaiGroupRankService.ResolveVersionLogo(null), Is.EqualTo(MaiGroupRankService.FallbackVersionLogo));
        });
    }

    #endregion

    #region 3. Ranking, Tie-Breaking, Statistics, Paging & Payload Contract

    [Test]
    public void ComputeLeaderboard_SortsByAchievementWithTieBreakers_AndSupportsDxSortMode()
    {
        var song = MakeSong(227, "Garakuta Doll Play", "SD", "maimai GreeN", false,
            [6.0, 9.0, 12.5, 14.2, 14.4],
            notes:
            [
                [100, 10, 10, 10],
                [200, 20, 20, 20],
                [400, 30, 30, 30],
                [700, 50, 77, 50], // sum = 877 -> maxDxScore = 2631
                [750, 60, 80, 60]
            ]);

        var members = new List<(MaiGroupRankMember, PlayerSnapshotDocument?)>
        {
            // Tied at 100.8000%, lower DX score -> should rank below Qq 1000002 in achievement mode, but higher DX tie test below.
            (MakeMember(1000001, "低DX同分"), MakeSnapshot(1000001, 16000, MakeScore(song, 3, 100.8000, "ap", "fsd", 2400))),
            // Tied at 100.8000%, higher DX score -> rank #1 in achievement mode!
            (MakeMember(1000002, "高DX同分"), MakeSnapshot(1000002, 15500, MakeScore(song, 3, 100.8000, "ap", "fs", 2520))),
            // Lower achievement (100.4000%), highest DX score (2580) -> #1 in dx mode, #5 in achievement mode.
            (MakeMember(1000003, "高DX低达成"), MakeSnapshot(1000003, 15900, MakeScore(song, 3, 100.4000, "fc", "sync", 2580))),
            // Tied at 100.8000% and DX 2400, higher Rating (16200) -> ahead of Qq 1000001.
            (MakeMember(1000004, "高Rating决胜"), MakeSnapshot(1000004, 16200, MakeScore(song, 3, 100.8000, "ap", "", 2400))),
            // Tied at 100.8000%, DX 2400, Rating 16000, smaller QQ (1000000) -> ahead of Qq 1000001.
            (MakeMember(1000000, "小QQ决胜"), MakeSnapshot(1000000, 16000, MakeScore(song, 3, 100.8000, "ap", "", 2400))),
            // Zero-score record -> skipped as unplayed, still counted in TotalMembers.
            (MakeMember(1000005, "零分未玩"), MakeSnapshot(1000005, 15000, MakeScore(song, 3, 0.0, "", "", 0))),
            // No snapshot -> skipped as unplayed, still counted in TotalMembers.
            (MakeMember(1000006, "无快照成员"), null),
            // Banned member -> excluded from both TotalMembers and rankings even if passed in.
            (MakeMember(1000007, "已封禁成员", banned: true), MakeSnapshot(1000007, 16500, MakeScore(song, 3, 101.0000, "app", "fsdp", 2631)))
        };

        var achBoard = MaiGroupRankService.ComputeLeaderboard(song, 3, members, MaiGroupRankService.SortModeAchievement, requesterQq: 1000001);
        var dxBoard = MaiGroupRankService.ComputeLeaderboard(song, 3, members, MaiGroupRankService.SortModeDx, requesterQq: 1000001);

        Assert.Multiple(() =>
        {
            Assert.That(achBoard.TotalMembers, Is.EqualTo(7));
            Assert.That(achBoard.TotalRanked, Is.EqualTo(5));
            Assert.That(achBoard.AllEntries.Select(e => e.Qq).ToArray(),
                Is.EqualTo(new[] { 1000002L, 1000004L, 1000000L, 1000001L, 1000003L }));
            Assert.That(achBoard.AllEntries.Select(e => e.Rank).ToArray(),
                Is.EqualTo(new[] { 1, 2, 3, 4, 5 }));

            Assert.That(dxBoard.SortMode, Is.EqualTo("dx"));
            Assert.That(dxBoard.AllEntries.Select(e => e.Qq).ToArray(),
                Is.EqualTo(new[] { 1000003L, 1000002L, 1000004L, 1000000L, 1000001L }));
            Assert.That(dxBoard.AllEntries[0].DxScore, Is.EqualTo(2580));
            Assert.That(dxBoard.AllEntries[0].MaxDxScore, Is.EqualTo(2631));
        });
    }

    [Test]
    public void ComputeLeaderboard_Statistics_MatchesExactHandCalculatedPrecision()
    {
        // Notes sum = 1000 -> maxDxScore = 3000.
        var song = MakeSong(227, "Stats Precision Song", "DX", "maimai でらっくす PRiSM PLUS", true,
            [6.0, 9.0, 12.0, 14.0],
            notes:
            [
                [100, 0, 0, 0, 0],
                [200, 0, 0, 0, 0],
                [300, 0, 0, 0, 0],
                [600, 100, 150, 50, 100] // sum = 1000 -> maxDx = 3000
            ]);

        // 8 players covering EVERY rankDist boundary and EVERY fcDist bucket:
        // 1: 101.0000 (sssp), app (4), dx 2910 (97% -> 5 star)
        // 2: 100.5000 (sssp), ap  (3), dx 2850 (95% -> 4 star)
        // 3: 100.4999 (sss),  fcp (2), dx 2790 (93% -> 3 star)
        // 4: 100.0000 (sss),  fc  (1), dx 2700 (90% -> 2 star)
        // 5:  99.9999 (ssp),  none(0), dx 2550 (85% -> 1 star)
        // 6:  99.5000 (ssp),  none(0), dx 2549 (<85% -> 0 star)
        // 7:  99.4999 (ss),   none(0), dx 2400
        // 8:  98.9999 (other),none(0), dx 2100
        double[] achs = [101.0000, 100.5000, 100.4999, 100.0000, 99.9999, 99.5000, 99.4999, 98.9999];
        string[] fcs = ["app", "ap", "fcp", "fc", "", "", "", ""];
        string[] fss = ["fsdp", "fsd", "fsp", "fs", "sync", "", "", ""];
        int[] dxs = [2910, 2850, 2790, 2700, 2550, 2549, 2400, 2100];

        var members = Enumerable.Range(0, 8).Select(i =>
        {
            var qq = 1000200L + i;
            return (MakeMember(qq, $"统计玩家{i + 1}"), (PlayerSnapshotDocument?)MakeSnapshot(qq, 15000 + i * 100, MakeScore(song, 3, achs[i], fcs[i], fss[i], dxs[i])));
        }).ToList();

        var board = MaiGroupRankService.ComputeLeaderboard(song, 3, members);
        var stats = board.Stats;

        var expectedMean = achs.Average();
        var expectedStdDev = Math.Round(Math.Sqrt(achs.Select(a => (a - expectedMean) * (a - expectedMean)).Average()), 2, MidpointRounding.AwayFromZero);
        var expectedAvgAch = Math.Round(expectedMean, 4, MidpointRounding.AwayFromZero);
        var expectedAvgDx = (int)Math.Round(dxs.Average(), MidpointRounding.AwayFromZero);

        Assert.Multiple(() =>
        {
            Assert.That(stats.PlayedCount, Is.EqualTo(8));
            Assert.That(stats.MaxDxScore, Is.EqualTo(3000));
            Assert.That(stats.ApRate, Is.EqualTo(25.0)); // (1 ap + 1 app) / 8 * 100 = 25.0%
            Assert.That(stats.FcRate, Is.EqualTo(50.0)); // (1 fc + 1 fcp + 1 ap + 1 app) / 8 * 100 = 50.0%
            Assert.That(stats.AvgDxScore, Is.EqualTo(expectedAvgDx));
            Assert.That(stats.AvgAchievement, Is.EqualTo(expectedAvgAch));
            Assert.That(stats.StdDev, Is.EqualTo(expectedStdDev));

            Assert.That(stats.RankDist.Sssp, Is.EqualTo(2));
            Assert.That(stats.RankDist.Sss, Is.EqualTo(2));
            Assert.That(stats.RankDist.Ssp, Is.EqualTo(2));
            Assert.That(stats.RankDist.Ss, Is.EqualTo(1));
            Assert.That(stats.RankDist.Other, Is.EqualTo(1));

            Assert.That(stats.FcDist.App, Is.EqualTo(1));
            Assert.That(stats.FcDist.Ap, Is.EqualTo(1));
            Assert.That(stats.FcDist.Fcp, Is.EqualTo(1));
            Assert.That(stats.FcDist.Fc, Is.EqualTo(1));
            Assert.That(stats.FcDist.None, Is.EqualTo(4));

            // Verify dxStar & rate on individual entries.
            Assert.That(board.AllEntries.Select(e => e.DxStar).ToArray(),
                Is.EqualTo(dxs.Select(d => Math.Clamp(PlateData.DxScoreStar(d, 3000), 0, 5)).ToArray()));
            Assert.That(board.AllEntries[0].Rate, Is.EqualTo("sssp"));
            Assert.That(board.AllEntries[2].Rate, Is.EqualTo("sss"));
            Assert.That(board.AllEntries[4].Rate, Is.EqualTo("ssp"));
            Assert.That(board.AllEntries[6].Rate, Is.EqualTo("ss"));
            Assert.That(board.AllEntries[7].Rate, Is.EqualTo("sp"));
        });

        // Single-player stdDev must be 0.0.
        var singleBoard = MaiGroupRankService.ComputeLeaderboard(song, 3, [members[0]]);
        Assert.Multiple(() =>
        {
            Assert.That(singleBoard.Stats.PlayedCount, Is.EqualTo(1));
            Assert.That(singleBoard.Stats.StdDev, Is.EqualTo(0.0));
            Assert.That(singleBoard.Stats.ApRate, Is.EqualTo(100.0));
            Assert.That(singleBoard.Stats.FcRate, Is.EqualTo(100.0));
        });
    }

    [Test]
    public void ComputeLeaderboard_Top10Paging_SelfEntryVisibility_AndPrivacyPayloadContract()
    {
        var song = MakeSong(227, "Garakuta Doll Play", "SD", "maimai GreeN", false, [6.0, 9.0, 12.5, 14.2, 14.4]);

        // 15 ranked players (rank 1..15) + 1 joined unplayed member -> 16 total members, 2 pages (10 + 5).
        var members = new List<(MaiGroupRankMember, PlayerSnapshotDocument?)>();
        for (var i = 1; i <= 15; i++)
        {
            var qq = 1000300L + i;
            var nick = i == 13 ? "   " : $"群友{i:D2}"; // Rank #13 intentionally has blank nickname to verify "玩家" fallback.
            var ach = 101.0000 - (i - 1) * 0.05;
            members.Add((MakeMember(qq, nick), MakeSnapshot(qq, 16000 - i * 20, MakeScore(song, 3, ach, i <= 3 ? "ap" : "fc", "fs", 2600 - i * 10))));
        }
        const long unplayedMemberQq = 1000399L;
        const long unjoinedSpectatorQq = 1000999L;
        members.Add((MakeMember(unplayedMemberQq, "未打过成员"), null));

        // Case A: Requester is rank #13 -> on page 1, selfEntry appears pinned at bottom; on page 2, selfEntry is null and row #13 has isSelf=true.
        var boardRank13 = MaiGroupRankService.ComputeLeaderboard(song, 3, members, requesterQq: 1000313L, theme: "circle");
        var page1 = boardRank13.GetPage(1);
        var page2 = boardRank13.GetPage(2);
        var pageClampedHigh = boardRank13.GetPage(99);
        var pageClampedLow = boardRank13.GetPage(0);

        Assert.Multiple(() =>
        {
            Assert.That(boardRank13.TotalMembers, Is.EqualTo(16));
            Assert.That(boardRank13.TotalRanked, Is.EqualTo(15));
            Assert.That(boardRank13.PageCount, Is.EqualTo(2));
            Assert.That(boardRank13.RequesterJoined, Is.True);

            Assert.That(page1.Page, Is.EqualTo(1));
            Assert.That(page1.Entries.Count, Is.EqualTo(10));
            Assert.That(page1.Entries.Select(e => e.Rank).ToArray(), Is.EqualTo(Enumerable.Range(1, 10).ToArray()));
            Assert.That(page1.Entries.Any(e => e.IsSelf), Is.False);
            Assert.That(page1.SelfEntry, Is.Not.Null);
            Assert.That(page1.SelfEntry!.Rank, Is.EqualTo(13));
            Assert.That(page1.SelfEntry.IsSelf, Is.True);
            Assert.That(page1.SelfEntry.Nickname, Is.EqualTo("玩家"));
            Assert.That(page1.SelfEntry.Nickname, Does.Not.Contain("1000313"));

            Assert.That(page2.Page, Is.EqualTo(2));
            Assert.That(page2.Entries.Count, Is.EqualTo(5));
            Assert.That(page2.Entries.Select(e => e.Rank).ToArray(), Is.EqualTo(Enumerable.Range(11, 5).ToArray()));
            Assert.That(page2.SelfEntry, Is.Null);
            Assert.That(page2.Entries.Single(e => e.Rank == 13).IsSelf, Is.True);
            Assert.That(page2.Entries.Count(e => e.IsSelf), Is.EqualTo(1));

            Assert.That(pageClampedHigh.Page, Is.EqualTo(2));
            Assert.That(pageClampedLow.Page, Is.EqualTo(1));
        });

        // Case B: Requester is rank #3 -> on page 1 selfEntry is null (row #3 has isSelf=true); on page 2 selfEntry appears (rank #3).
        var boardRank3 = MaiGroupRankService.ComputeLeaderboard(song, 3, members, requesterQq: 1000303L, theme: "random");
        Assert.Multiple(() =>
        {
            Assert.That(boardRank3.GetPage(1).SelfEntry, Is.Null);
            Assert.That(boardRank3.GetPage(1).Entries.Single(e => e.Rank == 3).IsSelf, Is.True);
            Assert.That(boardRank3.GetPage(2).SelfEntry, Is.Not.Null);
            Assert.That(boardRank3.GetPage(2).SelfEntry!.Rank, Is.EqualTo(3));
            Assert.That(boardRank3.GetPage(2).SelfEntry!.IsSelf, Is.True);
        });

        // Case C: Requester is joined but has not played -> requesterJoined=true, selfEntry=null, no isSelf rows.
        var boardUnplayed = MaiGroupRankService.ComputeLeaderboard(song, 3, members, requesterQq: unplayedMemberQq);
        Assert.Multiple(() =>
        {
            Assert.That(boardUnplayed.RequesterJoined, Is.True);
            Assert.That(boardUnplayed.GetPage(1).SelfEntry, Is.Null);
            Assert.That(boardUnplayed.GetPage(1).Entries.Any(e => e.IsSelf), Is.False);
        });

        // Case D: Requester is NOT joined -> requesterJoined=false, selfEntry=null, no isSelf rows.
        var boardSpectator = MaiGroupRankService.ComputeLeaderboard(song, 3, members, requesterQq: unjoinedSpectatorQq);
        Assert.Multiple(() =>
        {
            Assert.That(boardSpectator.RequesterJoined, Is.False);
            Assert.That(boardSpectator.GetPage(1).SelfEntry, Is.Null);
            Assert.That(boardSpectator.GetPage(1).Entries.Any(e => e.IsSelf), Is.False);
        });

        // Verify JSON payload contract & privacy invariants.
        var payloadWithTheme = boardRank13.ToPagePayload(1);
        var payloadRandomTheme = boardRank3.ToPagePayload(1);

        Assert.Multiple(() =>
        {
            Assert.That((string?)payloadWithTheme["theme"], Is.EqualTo("circle"));
            Assert.That(payloadRandomTheme["theme"], Is.Null);
            Assert.That((long?)payloadWithTheme["songId"], Is.EqualTo(227L));
            Assert.That((string?)payloadWithTheme["chartType"], Is.EqualTo("SD"));
            Assert.That((string?)payloadWithTheme["levelLabel"], Is.EqualTo("Master"));
            Assert.That((int?)payloadWithTheme["pageSize"], Is.EqualTo(10));
            Assert.That((bool?)payloadWithTheme["requesterJoined"], Is.True);
            Assert.That(payloadWithTheme["selfEntry"]?.Type, Is.EqualTo(JTokenType.Object));
            Assert.That(payloadRandomTheme["selfEntry"]?.Type, Is.EqualTo(JTokenType.Null));
        });

        // Verify NO entry exposes raw QQ field, NO nickname contains QQ digits, and NO date/update keys exist anywhere in payload.
        var allPropertyNames = CollectPropertyNames(payloadWithTheme);
        var forbiddenKeys = new[]
        {
            "qq", "userId", "uid", "updatedAt", "updatedAtUtc", "capturedAt", "capturedAtUtc",
            "joinedAt", "joinedAtUtc", "date", "updateDate", "lastUpdated", "timestamp"
        };
        foreach (var forbidden in forbiddenKeys)
        {
            Assert.That(allPropertyNames.Any(k => k.Equals(forbidden, StringComparison.OrdinalIgnoreCase)), Is.False,
                $"Payload must not expose forbidden field '{forbidden}'.");
        }

        var allEntryTokens = ((JArray)payloadWithTheme["entries"]!)
            .Cast<JObject>()
            .Append((JObject)payloadWithTheme["selfEntry"]!);
        foreach (var entryObj in allEntryTokens)
        {
            var nick = (string)entryObj["nickname"]!;
            Assert.That(nick, Does.Not.Match(@"10003\d\d"), "Nickname must never contain raw QQ number.");
            Assert.That((string?)entryObj["avatarUrl"], Does.StartWith("https://q1.qlogo.cn/g?b=qq&nk="));
        }
    }

    [Test]
    public async Task BuildLeaderboardAsync_IntegratesIsolatedGroupRankStoreAndPlayerSnapshotStore()
    {
        var dataRoot = Path.Combine(_testRoot, "service-e2e");
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 6, 2, 8, 0, 0, TimeSpan.Zero));
        var groupStore = new MaiGroupRankStore(dataRoot, clock);
        var snapshotStore = new PlayerSnapshotStore(dataRoot, clock, writeThrottle: TimeSpan.Zero);

        const long groupId = 900010;
        var song = MakeSong(227, "Garakuta Doll Play", "SD", "maimai GreeN", false, [6.0, 9.0, 12.5, 14.2, 14.4]);

        await groupStore.JoinAsync(groupId, 1000401, "榜单第一");
        await groupStore.JoinAsync(groupId, 1000402, "榜单第二");
        await groupStore.JoinAsync(groupId, 1000403, "被踢选手");
        await groupStore.KickAsync(groupId, 1000403);

        await snapshotStore.SaveAsync(MakeSnapshot(1000401, 16100, MakeScore(song, 3, 100.9500, "app", "fsdp", 2580)), forceWrite: true);
        await snapshotStore.SaveAsync(MakeSnapshot(1000402, 15800, MakeScore(song, 3, 100.4000, "fc", "fs", 2400)), forceWrite: true);
        await snapshotStore.SaveAsync(MakeSnapshot(1000403, 16500, MakeScore(song, 3, 101.0000, "app", "fsdp", 2631)), forceWrite: true);

        var board = await MaiGroupRankService.BuildLeaderboardAsync(
            groupId: groupId,
            song: song,
            levelIndex: 3,
            sortMode: MaiGroupRankService.SortModeAchievement,
            requesterQq: 1000402,
            groupRankStore: groupStore,
            snapshotStore: snapshotStore);

        Assert.Multiple(() =>
        {
            Assert.That(board.TotalMembers, Is.EqualTo(2));
            Assert.That(board.TotalRanked, Is.EqualTo(2));
            Assert.That(board.AllEntries.Select(e => e.Qq).ToArray(), Is.EqualTo(new[] { 1000401L, 1000402L }));
            Assert.That(board.AllEntries[1].IsSelf, Is.True);
        });
    }

    #endregion

    #region 4. Plugin Command Wiring, Permissions & Paging Dialog End-to-End

    [Test]
    public async Task Commands_RejectPrivateChat_AndPreventPrefixCollisionsOrEmojiAck()
    {
        var plugin = CreateConfiguredPlugin(out _, out _, out _, out var groupStore, out _);
        await using var harness = CreateHarness(plugin);
        const long userQq = 1000501;
        const long groupId = 900020;

        // All 5 group-rank commands reject private chat cleanly.
        string[] privateCommands =
        [
            "mai 群排行 gdp",
            "mai 加入群榜",
            "mai 退出群榜",
            "mai 踢出群榜",
            "mai 恢复群榜"
        ];

        foreach (var cmd in privateCommands)
        {
            await harness.DispatchAsync(CreateMessage(harness.Sender, cmd, userQq, groupId: null));
            Assert.That(harness.Sent[^1].MessageChain.Text, Does.Contain("仅支持在群聊中使用"), $"Command '{cmd}' must reject private chat.");
        }

        // Prefix collision guards: ranking / rank50 / 排行榜 must NOT trigger GroupRank.
        var rankingHits = harness.Dispatcher.Dispatch(CreateMessage(harness.Sender, "mai ranking", userQq, groupId)).Select(x => x.Method.Name).ToList();
        var rank50Hits = harness.Dispatcher.Dispatch(CreateMessage(harness.Sender, "mai rank50", userQq, groupId)).Select(x => x.Method.Name).ToList();
        var boardHits = harness.Dispatcher.Dispatch(CreateMessage(harness.Sender, "mai 排行榜", userQq, groupId)).Select(x => x.Method.Name).ToList();
        var exactRankHits = harness.Dispatcher.Dispatch(CreateMessage(harness.Sender, "mai rank gdp", userQq, groupId)).Select(x => x.Method.Name).ToList();

        Assert.Multiple(() =>
        {
            Assert.That(rankingHits, Does.Not.Contain("GroupRank"));
            Assert.That(rank50Hits, Does.Not.Contain("GroupRank"));
            Assert.That(boardHits, Does.Not.Contain("GroupRank"));
            Assert.That(exactRankHits, Does.Contain("GroupRank"));
            Assert.That(harness.Driver.EmojiCalls, Is.Empty, "Native mai commands must not send emoji ack");
        });
        Assert.That(await groupStore.GetActiveMembersAsync(groupId), Is.Empty);
    }

    [Test]
    public async Task JoinLeaveKickRestore_EnforcesPermissionsSelfOnlyAndBanLifecycle()
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 6, 3, 9, 0, 0, TimeSpan.Zero));
        var plugin = CreateConfiguredPlugin(out _, out var snapshotStore, out _, out var groupStore, out _, clock);
        const long groupId = 900021;
        const long playerQq = 1000510;
        const long normalMemberQq = 1000511;
        const long adminQq = 1000512;
        const long ownerQq = 1000513;

        var song = plugin.SongDb.GetSongById(227)!;
        var scores = new Dictionary<(long Id, int LevelIdx), SongScore>
        {
            [(song.Id, 3)] = MakeScore(song, 3, 100.7500, "ap", "fsd", 2500)
        };
        var fetcher = new FakeDataFetcher(plugin.SongDb, "ProberNick", scores);
        SetInternalProp(plugin, "ResolvePlayerOverride", new Func<Message, bool, ResolvedPlayer>((msg, _) =>
            new ResolvedPlayer(msg.Sender.Id, null, true, fetcher)));

        await using var harness = CreateHarness(plugin);

        // 1. Join on behalf of someone else (@other) is rejected.
        await harness.DispatchAsync(CreateMessageWithAt(harness.Sender, "mai 加入群榜 ", normalMemberQq, groupId, targetQq: playerQq, senderName: "路人"));
        Assert.That(harness.Sent[^1].MessageChain.Text, Does.Contain("不支持代他人操作"));
        Assert.That(await groupStore.IsActiveMemberAsync(groupId, playerQq), Is.False);

        // 2. Self join syncs snapshot and adds to groupStore.
        await harness.DispatchAsync(CreateMessage(harness.Sender, "mai 加入群榜", playerQq, groupId, senderName: "小舞萌"));
        Assert.Multiple(() =>
        {
            Assert.That(harness.Sent[^1].MessageChain.Text, Does.Contain("已加入本群舞萌群排行"));
            Assert.That(harness.Sent[^1].MessageChain.Text, Does.Contain("已同步 1 张谱面成绩"));
        });
        Assert.That(await groupStore.IsActiveMemberAsync(groupId, playerQq), Is.True);
        var savedSnap = await snapshotStore.TryLoadAsync("maimai", playerQq);
        Assert.That(savedSnap, Is.Not.Null);
        Assert.That(savedSnap!.Entries.Any(e => e.SongId == song.Id && e.LevelIdx == 3), Is.True);

        // 3. Normal member cannot Kick or Restore.
        await harness.DispatchAsync(CreateMessageWithAt(harness.Sender, "mai 踢出群榜 ", normalMemberQq, groupId, targetQq: playerQq, permission: "member"));
        Assert.That(harness.Sent[^1].MessageChain.Text, Does.Contain("仅群主或管理员"));
        Assert.That(await groupStore.IsActiveMemberAsync(groupId, playerQq), Is.True);

        await harness.DispatchAsync(CreateMessageWithAt(harness.Sender, "mai 恢复群榜 ", normalMemberQq, groupId, targetQq: playerQq, permission: null));
        Assert.That(harness.Sent[^1].MessageChain.Text, Does.Contain("仅群主或管理员"));

        // 4. Admin kicks player -> player removed & blocked from self re-join.
        await harness.DispatchAsync(CreateMessageWithAt(harness.Sender, "mai 踢出群榜 ", adminQq, groupId, targetQq: playerQq, permission: "admin"));
        Assert.That(harness.Sent[^1].MessageChain.Text, Does.Contain("移出本群舞萌群排行并禁止自助重加"));
        Assert.That(await groupStore.IsBannedAsync(groupId, playerQq), Is.True);
        Assert.That(await groupStore.IsActiveMemberAsync(groupId, playerQq), Is.False);

        await harness.DispatchAsync(CreateMessage(harness.Sender, "mai 加入群榜", playerQq, groupId, senderName: "小舞萌"));
        Assert.That(harness.Sent[^1].MessageChain.Text, Does.Contain("已被本群管理员移出"));
        Assert.That(await groupStore.IsActiveMemberAsync(groupId, playerQq), Is.False);

        // 5. Owner restores player -> ban cleared, still not silently active until explicit rejoin.
        await harness.DispatchAsync(CreateMessageWithAt(harness.Sender, "mai 恢复群榜 ", ownerQq, groupId, targetQq: playerQq, permission: "owner"));
        Assert.That(harness.Sent[^1].MessageChain.Text, Does.Contain("舞萌群排行权限"));
        Assert.That(await groupStore.IsBannedAsync(groupId, playerQq), Is.False);
        Assert.That(await groupStore.IsActiveMemberAsync(groupId, playerQq), Is.False);

        // 6. Player can explicitly rejoin, then voluntarily leave and rejoin again.
        await harness.DispatchAsync(CreateMessage(harness.Sender, "mai 加入群榜", playerQq, groupId, senderName: "回归舞萌"));
        Assert.That(await groupStore.IsActiveMemberAsync(groupId, playerQq), Is.True);

        await harness.DispatchAsync(CreateMessage(harness.Sender, "mai 退出群榜", playerQq, groupId, senderName: "回归舞萌"));
        Assert.That(harness.Sent[^1].MessageChain.Text, Does.Contain("已退出本群舞萌群排行"));
        Assert.That(await groupStore.IsActiveMemberAsync(groupId, playerQq), Is.False);

        await harness.DispatchAsync(CreateMessage(harness.Sender, "mai 加入群榜", playerQq, groupId, senderName: "二次回归"));
        Assert.That(await groupStore.IsActiveMemberAsync(groupId, playerQq), Is.True);
        Assert.That(harness.Driver.EmojiCalls, Is.Empty);
    }

    [Test]
    public async Task GroupRank_HandlesZeroMembers_ZeroPlayed_MissingDifficulty_AndQuotedCard()
    {
        var plugin = CreateConfiguredPlugin(out _, out var snapshotStore, out var cardStore, out var groupStore, out var capturedPayloads);
        const long groupId = 900022;
        const long memberQq = 1000520;
        const long viewerQq = 1000521;

        var fourChartSong = plugin.SongDb.GetSongById(11400)!;
        await using var harness = CreateHarness(plugin);

        // 1. Missing difficulty (request Re:Master on a 4-chart song) -> clear error prompt.
        await harness.DispatchAsync(CreateMessage(harness.Sender, $"mai 群排行 {fourChartSong.Id} 白", viewerQq, groupId));
        Assert.That(harness.Sent[^1].MessageChain.Text, Does.Contain("没有 Re:Master（白谱）难度"));
        Assert.That(capturedPayloads, Is.Empty);

        // 2. Zero joined members -> prompt to join.
        await harness.DispatchAsync(CreateMessage(harness.Sender, $"mai 群排行 {fourChartSong.Id}", viewerQq, groupId));
        Assert.That(harness.Sent[^1].MessageChain.Text, Does.Contain("本群还没有人加入舞萌群排行"));
        Assert.That(harness.Sent[^1].MessageChain.Text, Does.Contain("mai 加入群榜"));
        Assert.That(capturedPayloads, Is.Empty);

        // 3. Member joined, but 0 members have a score on this chart -> prompt.
        await groupStore.JoinAsync(groupId, memberQq, "有榜无分");
        await harness.DispatchAsync(CreateMessage(harness.Sender, $"mai 群排行 {fourChartSong.Id}", viewerQq, groupId));
        Assert.That(harness.Sent[^1].MessageChain.Text, Does.Contain("暂未记录"));
        Assert.That(harness.Sent[^1].MessageChain.Text, Does.Contain(fourChartSong.Title));
        Assert.That(capturedPayloads, Is.Empty);

        // 4. Quoted BotCardSnapshot allows no-arg `mai 群排行` to resolve the quoted song.
        await snapshotStore.SaveAsync(MakeSnapshot(memberQq, 15600, MakeScore(fourChartSong, 3, 100.6200, "ap", "fs", 2420)), forceWrite: true);
        const long quotedMsgId = 777001;
        cardStore.Record(groupId, quotedMsgId, new BotCardSnapshot(
            Kind: BotCardKind.MaiMaiChartGuide,
            Game: "maimai",
            OwnerQq: null,
            OwnerName: "",
            Title: fourChartSong.Title,
            StructuredSummary: "Song info",
            CapturedAtUtc: DateTimeOffset.UtcNow,
            ExtraData: new Dictionary<string, string>
            {
                ["songId"] = fourChartSong.Id.ToString(CultureInfo.InvariantCulture),
                ["levelIdx"] = "3"
            }));

        await harness.DispatchAsync(CreateQuotedMessage(harness.Sender, "mai 群排行", viewerQq, groupId, quotedMsgId));
        Assert.Multiple(() =>
        {
            Assert.That(capturedPayloads.Count, Is.EqualTo(1));
            Assert.That((long?)capturedPayloads[0]["songId"], Is.EqualTo(fourChartSong.Id));
            Assert.That((int?)capturedPayloads[0]["levelIndex"], Is.EqualTo(3));
            Assert.That(harness.Sent[^1].MessageChain.Messages.OfType<MessageDataImage>().Count(), Is.EqualTo(1));
        });
    }

    [Test]
    public async Task GroupRank_UnjoinedSpectator_RendersWithoutAutoJoin_AndJoinedUserTouchesNicknameAndTheme()
    {
        var plugin = CreateConfiguredPlugin(out var themeStore, out var snapshotStore, out _, out var groupStore, out var capturedPayloads);
        const long groupId = 900023;
        const long memberQq = 1000530;
        const long spectatorQq = 1000531;

        var song = plugin.SongDb.GetSongById(227)!;
        await groupStore.JoinAsync(groupId, memberQq, "旧群名片");
        await snapshotStore.SaveAsync(MakeSnapshot(memberQq, 15900, MakeScore(song, 3, 100.8123, "ap", "fsd", 2510)), forceWrite: true);
        themeStore.SetUserTheme(memberQq, "circle");

        await using var harness = CreateHarness(plugin);

        // 1. Unjoined spectator views leaderboard via alias (`mai 群排行 gdp 紫`) -> gets image with requesterJoined=false, and is NOT auto-joined.
        await harness.DispatchAsync(CreateMessage(harness.Sender, "mai 群排行 gdp 紫", spectatorQq, groupId, senderName: "纯围观群众"));
        Assert.Multiple(() =>
        {
            Assert.That(capturedPayloads.Count, Is.EqualTo(1));
            Assert.That((bool?)capturedPayloads[0]["requesterJoined"], Is.False);
            Assert.That(capturedPayloads[0]["selfEntry"]?.Type, Is.EqualTo(JTokenType.Null));
            Assert.That(harness.Sent[^1].MessageChain.Messages.OfType<MessageDataImage>().Count(), Is.EqualTo(1));
        });
        Assert.That(await groupStore.IsActiveMemberAsync(groupId, spectatorQq), Is.False,
            "Viewing leaderboard as an unjoined spectator must NEVER silently auto-join.");

        // 2. Joined member views leaderboard with updated group card -> nickname refreshed & user theme applied.
        await harness.DispatchAsync(CreateMessage(harness.Sender, $"mai 群排行 {song.Id}", memberQq, groupId, senderName: "新群名片"));
        var updatedMember = await groupStore.GetMemberAsync(groupId, memberQq);
        Assert.Multiple(() =>
        {
            Assert.That(capturedPayloads.Count, Is.EqualTo(2));
            Assert.That((bool?)capturedPayloads[1]["requesterJoined"], Is.True);
            Assert.That((string?)capturedPayloads[1]["theme"], Is.EqualTo("circle"));
            Assert.That((string?)capturedPayloads[1]["entries"]?[0]?["nickname"], Is.EqualTo("新群名片"));
            Assert.That((bool?)capturedPayloads[1]["entries"]?[0]?["isSelf"], Is.True);
            Assert.That(updatedMember!.Nickname, Is.EqualTo("新群名片"));
        });
    }

    [Test]
    public async Task GroupRank_PagingDialog_RespondsToP2AndCancelsCleanlyOnNormalChat()
    {
        var plugin = CreateConfiguredPlugin(out _, out var snapshotStore, out _, out var groupStore, out var capturedPayloads);
        const long groupId = 900024;
        const long requesterQq = 1000613; // Rank #13 out of 15 -> page 1 shows selfEntry, page 2 shows in entries.
        _trackedDialogKeys.Add((groupId, requesterQq));

        var song = plugin.SongDb.GetSongById(227)!;
        for (var i = 1; i <= 15; i++)
        {
            var qq = 1000600L + i;
            await groupStore.JoinAsync(groupId, qq, $"排位选手{i:D2}");
            var ach = 101.0000 - (i - 1) * 0.04;
            await snapshotStore.SaveAsync(MakeSnapshot(qq, 16000 - i * 10, MakeScore(song, 3, ach, "fc", "fs", 2500 - i * 10)), forceWrite: true);
        }

        var chatSpy = new ChatPassThroughSpyPlugin();
        await using var harness = CreateHarness(plugin, includeDialog: true, extraPlugins: [chatSpy]);

        // 1. Initial query renders page 1 (10 rows + selfEntry #13) and registers paging dialog.
        await harness.DispatchAsync(CreateMessage(harness.Sender, $"mai 群排行 {song.Id}", requesterQq, groupId, senderName: "排位选手13"));
        Assert.Multiple(() =>
        {
            Assert.That(capturedPayloads.Count, Is.EqualTo(1));
            Assert.That((int?)capturedPayloads[0]["page"], Is.EqualTo(1));
            Assert.That((int?)capturedPayloads[0]["pageCount"], Is.EqualTo(2));
            Assert.That((capturedPayloads[0]["entries"] as JArray)?.Count, Is.EqualTo(10));
            Assert.That((int?)capturedPayloads[0]["selfEntry"]?["rank"], Is.EqualTo(13));
            Assert.That(DialogManager.ContainsDialog((groupId, requesterQq)), Is.True);
        });

        // 2. Reply "p2" turns to page 2 (5 rows, selfEntry null) and keeps dialog active.
        var sentBeforeP2 = harness.Sent.Count;
        await harness.DispatchAsync(CreateMessage(harness.Sender, "p2", requesterQq, groupId, senderName: "排位选手13"));
        Assert.Multiple(() =>
        {
            Assert.That(capturedPayloads.Count, Is.EqualTo(2));
            Assert.That((int?)capturedPayloads[1]["page"], Is.EqualTo(2));
            Assert.That((capturedPayloads[1]["entries"] as JArray)?.Count, Is.EqualTo(5));
            Assert.That(capturedPayloads[1]["selfEntry"]?.Type, Is.EqualTo(JTokenType.Null));
            Assert.That(harness.Sent.Count, Is.EqualTo(sentBeforeP2 + 1));
            Assert.That(harness.Sent[^1].MessageChain.Messages.OfType<MessageDataImage>().Count(), Is.EqualTo(1));
            Assert.That(DialogManager.ContainsDialog((groupId, requesterQq)), Is.True);
            Assert.That(chatSpy.SeenTexts, Is.Empty, "Valid page turn must be consumed by Dialog and not leak to chat.");
        });

        // 3. Reply "上一页" returns cached page 1 without invoking RenderGroupRankOverride again.
        var sentBeforePrev = harness.Sent.Count;
        await harness.DispatchAsync(CreateMessage(harness.Sender, "上一页", requesterQq, groupId, senderName: "排位选手13"));
        Assert.Multiple(() =>
        {
            Assert.That(capturedPayloads.Count, Is.EqualTo(2), "Page 1 image should be served from renderedCache.");
            Assert.That(harness.Sent.Count, Is.EqualTo(sentBeforePrev + 1));
            Assert.That(harness.Sent[^1].MessageChain.Messages.OfType<MessageDataImage>().Count(), Is.EqualTo(1));
            Assert.That(DialogManager.ContainsDialog((groupId, requesterQq)), Is.True);
        });

        // 4. Reply "上一页" on page 1 gives boundary hint while keeping dialog open.
        await harness.DispatchAsync(CreateMessage(harness.Sender, "上一页", requesterQq, groupId, senderName: "排位选手13"));
        Assert.Multiple(() =>
        {
            Assert.That(harness.Sent[^1].MessageChain.Text, Does.Contain("已经是第一页了"));
            Assert.That(DialogManager.ContainsDialog((groupId, requesterQq)), Is.True);
        });

        // 5. Non-paging normal chat message automatically cancels dialog without replying AND flows through to downstream plugins.
        var sentBeforeChat = harness.Sent.Count;
        await harness.DispatchAsync(CreateMessage(harness.Sender, "今天晚上去机厅吗", requesterQq, groupId, senderName: "排位选手13"));
        Assert.Multiple(() =>
        {
            Assert.That(DialogManager.ContainsDialog((groupId, requesterQq)), Is.False);
            Assert.That(harness.Sent.Count, Is.EqualTo(sentBeforeChat), "Canceling paging on normal chat must emit no noise reply.");
            Assert.That(chatSpy.SeenTexts, Does.Contain("今天晚上去机厅吗"), "Normal chat must pass through unimpeded.");
        });

        // 6. Explicit initial page `p2` renders page 2 immediately and still supports turning back to `p1`.
        await harness.DispatchAsync(CreateMessage(harness.Sender, $"mai 群排行 {song.Id} p2", requesterQq, groupId, senderName: "排位选手13"));
        Assert.Multiple(() =>
        {
            Assert.That(capturedPayloads.Count, Is.EqualTo(3));
            Assert.That((int?)capturedPayloads[2]["page"], Is.EqualTo(2));
            Assert.That(DialogManager.ContainsDialog((groupId, requesterQq)), Is.True);
        });

        await harness.DispatchAsync(CreateMessage(harness.Sender, "p1", requesterQq, groupId, senderName: "排位选手13"));
        Assert.Multiple(() =>
        {
            Assert.That(capturedPayloads.Count, Is.EqualTo(4));
            Assert.That((int?)capturedPayloads[3]["page"], Is.EqualTo(1));
            Assert.That(DialogManager.ContainsDialog((groupId, requesterQq)), Is.True);
        });
    }

    [Test]
    public async Task B50_TouchNickname_NeverAutoJoinsUnjoined_AndUpdateGroupRankBypassesCache()
    {
        var nowUtc = DateTimeOffset.UtcNow;
        var clock = new FakeTimeProvider(nowUtc);
        var plugin = CreateConfiguredPlugin(out _, out _, out _, out var groupStore, out _, clock);
        const long groupId = 900025;
        const long joinedQq = 1000701;
        const long unjoinedQq = 1000702;

        var song = plugin.SongDb.GetSongById(227)!;
        var scores = new Dictionary<(long Id, int LevelIdx), SongScore>
        {
            [(song.Id, 3)] = MakeScore(song, 3, 100.6500, "ap", "fs", 2480)
        };
        var fetcher = new FakeDataFetcher(plugin.SongDb, "B50Nick", scores);
        SetInternalProp(plugin, "ResolvePlayerOverride", new Func<Message, bool, ResolvedPlayer>((msg, _) =>
            new ResolvedPlayer(msg.Sender.Id, null, true, fetcher)));

        await groupStore.JoinAsync(groupId, joinedQq, "旧群昵称");

        await using var harness = CreateHarness(plugin);

        // 1. Unjoined user runs `mai b50` in group -> MUST NOT silently auto-join group rank.
        await harness.DispatchAsync(CreateMessage(harness.Sender, "mai b50", unjoinedQq, groupId, senderName: "未入榜B50玩家"));
        Assert.That(await groupStore.IsActiveMemberAsync(groupId, unjoinedQq), Is.False,
            "Running mai b50 must NEVER silently auto-join an unjoined user.");

        // 2. Joined user runs `mai b50` in group -> group nickname refreshed via TouchNicknameAsync.
        await harness.DispatchAsync(CreateMessage(harness.Sender, "mai b50", joinedQq, groupId, senderName: "新群昵称B50"));
        var refreshed = await groupStore.GetMemberAsync(groupId, joinedQq);
        Assert.That(refreshed!.Nickname, Is.EqualTo("新群昵称B50"));

        // 3. Seed fresh 5-min score cache for joinedQq: `mai 加入群榜` reuses cache, while `mai 更新群榜` forces refetch.
        await MaiMaiPlayerScoreCache.Default.GetOrFetchPlayerScoresAsync(
            $"qq:{joinedQq}",
            _ => Task.FromResult(new MaiMaiPlayerScoreDataset(
                Nickname: "CachedNick",
                Source: "DivingFish",
                Scope: "all_scores",
                TargetQq: joinedQq,
                TargetUsername: null,
                Scores: scores,
                PublicOldScores: null,
                PublicNewScores: null,
                PrivacyNote: null,
                FetchedAt: nowUtc)));
        var callsBeforeJoin = fetcher.ScoreCalls;

        await harness.DispatchAsync(CreateMessage(harness.Sender, "mai 加入群榜", joinedQq, groupId, senderName: "缓存入榜"));
        Assert.That(fetcher.ScoreCalls, Is.EqualTo(callsBeforeJoin), "Fresh all_scores cache should be reused by `mai 加入群榜`.");

        await harness.DispatchAsync(CreateMessage(harness.Sender, "mai 更新群榜", joinedQq, groupId, senderName: "强制刷新"));
        Assert.That(fetcher.ScoreCalls, Is.EqualTo(callsBeforeJoin + 1), "`mai 更新群榜` should bypass cache and fetch latest scores.");
    }

    #endregion

    #region Helpers

    private static void SetInternalProp(MaiMaiDxPlugin plugin, string name, object? value) =>
        typeof(MaiMaiDxPlugin).GetProperty(name, BindingFlags.NonPublic | BindingFlags.Instance)!.SetValue(plugin, value);

    private static T GetInternalProp<T>(MaiMaiDxPlugin plugin, string name) =>
        (T)typeof(MaiMaiDxPlugin).GetProperty(name, BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(plugin)!;

    private static void ClearActiveInstance() =>
        typeof(MaiMaiDxPlugin).GetMethod("ClearActiveInstanceForTest", BindingFlags.NonPublic | BindingFlags.Static)!.Invoke(null, null);

    private MaiMaiDxPlugin CreateConfiguredPlugin(
        out B50ThemeStore themeStore,
        out PlayerSnapshotStore snapshotStore,
        out BotCardSnapshotStore cardStore,
        out MaiGroupRankStore groupStore,
        out List<JObject> capturedPayloads,
        TimeProvider? clock = null)
    {
        var dataRoot = Path.Combine(_testRoot, "data", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dataRoot);
        themeStore = new B50ThemeStore(Path.Combine(dataRoot, "prefs", "b50-themes.json"));
        snapshotStore = new PlayerSnapshotStore(dataRoot, timeProvider: clock, writeThrottle: TimeSpan.Zero);
        cardStore = new BotCardSnapshotStore(timeProvider: clock);
        groupStore = new MaiGroupRankStore(dataRoot, timeProvider: clock);

        var payloads = new List<JObject>();
        capturedPayloads = payloads;

        var plugin = new MaiMaiDxPlugin();
        var isolatedSongDb = BuildSongDb(
            [
                MakeSong(227, "Garakuta Doll Play", "SD", "maimai GreeN", false, [6.0, 9.0, 12.5, 14.2, 14.4]),
                MakeSong(355, "白金ディスコ", "SD", "maimai PLUS", false, [4.0, 7.0, 9.7, 12.6, 13.4]),
                MakeSong(834, "PANDORA PARADOXXX", "SD", "maimai FiNALE", false, [7.0, 10.5, 13.7, 14.9, 15.0]),
                MakeSong(11400, "FourChart Song", "DX", "maimai でらっくす PRiSM", true, [5.0, 8.0, 11.5, 13.8])
            ],
            "Garakuta Doll Play\tgdp\t垃圾曲\nPANDORA PARADOXXX\t潘多拉\n");
        typeof(MaiMaiDxPlugin).GetField("<SongDb>k__BackingField", BindingFlags.NonPublic | BindingFlags.Instance)!
            .SetValue(plugin, isolatedSongDb);

        SetInternalProp(plugin, "ThemeStore", themeStore);
        SetInternalProp(plugin, "SnapshotStore", snapshotStore);
        SetInternalProp(plugin, "CardSnapshotStore", cardStore);
        SetInternalProp(plugin, "GroupRankStore", groupStore);
        SetInternalProp(plugin, "ResolveFallbackFetcherOverride", new Func<ResolvedPlayer, DataFetcher?>(_ => null));
        SetInternalProp(plugin, "RenderGroupRankOverride", new Func<JObject, Task<string>>(payload =>
        {
            payloads.Add((JObject)payload.DeepClone());
            return Task.FromResult("ZmFrZS1ncm91cC1yYW5rLWpwZWc=");
        }));

        if (clock is not null)
        {
            SetInternalProp(plugin, "Stage2TimeProvider", clock);
        }

        return plugin;
    }

    private void WriteIsolatedConfig()
    {
        var tempDir = Path.Combine(_testRoot, "temp");
        var resourceDir = Path.Combine(_testRoot, "resource");
        var maiResDir = Path.Combine(resourceDir, "MaiMaiDx");
        Directory.CreateDirectory(tempDir);
        Directory.CreateDirectory(maiResDir);
        File.WriteAllText(Path.Combine(maiResDir, "aliases.tsv"), "Garakuta Doll Play\tgdp\n");

        var cfgPath = Path.Combine(_testRoot, "config.yaml");
        var dbPath = Path.Combine(tempDir, "isolated-group-rank-test.db").Replace("\\", "/");
        var tempEsc = tempDir.Replace("\\", "/");
        var resEsc = resourceDir.Replace("\\", "/");

        File.WriteAllText(cfgPath, $"""
            onebot:
              selfId: '{BotSelfQq}'
            databasePath: '{dbPath}'
            tempPath: '{tempEsc}'
            resourceRoot: '{resEsc}'
            maimai:
              resourcePath: '{resEsc}/MaiMaiDx'
              tempPath: '{tempEsc}'
            """);
        ConfigurationManager.SetConfigFilePath(cfgPath);
    }

    private SongDb<MaiMaiSong> BuildSongDb(List<MaiMaiSong> songs, string aliasTsv = "")
    {
        var aliasPath = Path.Combine(_testRoot, $"alias-{Guid.NewGuid():N}.tsv");
        var tempAliasPath = Path.Combine(_testRoot, $"temp-alias-{Guid.NewGuid():N}.tsv");
        File.WriteAllText(aliasPath, aliasTsv);
        var db = new SongDb<MaiMaiSong>(aliasPath, tempAliasPath, () => songs);
        _createdSongDbs.Add(db);
        return db;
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
        int dxScore = 2000) =>
        new()
        {
            Id = song.Id,
            Title = song.Title,
            Type = song.Type,
            LevelIdx = levelIdx,
            Level = levelIdx < song.Levels.Count ? song.Levels[levelIdx] : "14",
            Constant = levelIdx < song.Constants.Count ? song.Constants[levelIdx] : 14.0,
            Achievement = achievement,
            Fc = fc,
            Fs = fs,
            DxScore = dxScore,
            MaxDx = levelIdx < song.Charts.Count ? song.Charts[levelIdx].Notes.Sum() * 3L : 2500L
        };

    private static MaiGroupRankMember MakeMember(long qq, string nickname, bool banned = false) =>
        new()
        {
            Qq = qq,
            Nickname = nickname,
            JoinedAtUtc = new DateTimeOffset(2026, 6, 1, 0, 0, 0, TimeSpan.Zero),
            Banned = banned,
            BannedAtUtc = banned ? new DateTimeOffset(2026, 6, 1, 1, 0, 0, TimeSpan.Zero) : null
        };

    private static PlayerSnapshotDocument MakeSnapshot(long qq, int rating, params SongScore[] scores) =>
        PlayerSnapshotStore.BuildMaiMaiDocument(qq, scores, rating, new DateTimeOffset(2026, 6, 1, 0, 0, 0, TimeSpan.Zero), "Test");

    private static HashSet<string> CollectPropertyNames(JToken root)
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        Collect(root, names);
        return names;

        static void Collect(JToken token, HashSet<string> acc)
        {
            if (token is JObject obj)
            {
                foreach (var prop in obj.Properties())
                {
                    acc.Add(prop.Name);
                    Collect(prop.Value, acc);
                }
            }
            else if (token is JArray arr)
            {
                foreach (var item in arr)
                {
                    Collect(item, acc);
                }
            }
        }
    }

    private static Message CreateMessage(
        MessageSenderProvider sender,
        string text,
        long userId,
        long? groupId,
        string senderName = "测试玩家",
        string? permission = null,
        long messageId = 1) =>
        new(new MessageChain(new MessageDataId(messageId, 0), new MessageDataText(text)), sender)
        {
            Sender = new SenderInfo(userId, senderName, Permission: permission),
            GroupInfo = groupId == null ? null : new GroupInfo(groupId.Value, "测试群", null),
            Type = groupId == null ? MessageType.FriendMessage : MessageType.GroupMessage
        };

    private static Message CreateMessageWithAt(
        MessageSenderProvider sender,
        string text,
        long userId,
        long? groupId,
        long targetQq,
        string senderName = "测试玩家",
        string? permission = null,
        long messageId = 1) =>
        new(new MessageChain(new MessageDataId(messageId, 0), new MessageDataText(text), new MessageDataAt(targetQq)), sender)
        {
            Sender = new SenderInfo(userId, senderName, Permission: permission),
            GroupInfo = groupId == null ? null : new GroupInfo(groupId.Value, "测试群", null),
            Type = groupId == null ? MessageType.FriendMessage : MessageType.GroupMessage
        };

    private static Message CreateQuotedMessage(
        MessageSenderProvider sender,
        string text,
        long userId,
        long groupId,
        long quotedMsgId,
        string senderName = "测试玩家",
        long messageId = 2)
    {
        var quoteSeg = new MessageDataOneBotSegment(
            "reply",
            new Dictionary<string, object?> { ["id"] = quotedMsgId },
            MessageDataType.Quote);

        return new Message(new MessageChain(new MessageDataId(messageId, 0), quoteSeg, new MessageDataText(text)), sender)
        {
            Sender = new SenderInfo(userId, senderName),
            GroupInfo = new GroupInfo(groupId, "测试群", null),
            Type = MessageType.GroupMessage
        };
    }

    private TestHarness CreateHarness(
        MaiMaiDxPlugin plugin,
        bool includeDialog = false,
        IEnumerable<MarisaPluginBase>? extraPlugins = null)
    {
        foreach (var field in DispatcherCaches) field.SetValue(null, null);

        var plugins = new List<MarisaPluginBase>();
        if (includeDialog)
        {
            plugins.Add(new Dialog());
        }
        plugins.Add(plugin);
        if (extraPlugins is not null)
        {
            plugins.AddRange(extraPlugins);
        }

        var services = new ServiceCollection();
        var queue = new MessageQueueProvider();
        var sender = new MessageSenderProvider(queue);
        var dict = new DictionaryProvider();
        services.AddSingleton(queue);
        services.AddSingleton(sender);
        services.AddSingleton(dict);
        services.AddSingleton<TimeProvider>(GetInternalProp<TimeProvider>(plugin, "Stage2TimeProvider"));
        foreach (var p in plugins)
        {
            services.AddSingleton(typeof(MarisaPluginBase), p);
        }

        var provider = services.BuildServiceProvider();
        var driver = new TestBotDriver(provider, dict, sender, queue);
        var dispatcher = new MessageDispatcher(plugins, provider, dict);
        return new TestHarness(provider, queue, sender, driver, dispatcher);
    }

    [MarisaPluginNoDoc]
    [MarisaPlugin(0)]
    [MarisaPluginCommand(MessageType.GroupMessage | MessageType.FriendMessage)]
    private sealed class ChatPassThroughSpyPlugin : MarisaPluginBase
    {
        public List<string> SeenTexts { get; } = [];

        [MarisaPluginCommand]
        private Task<MarisaPluginTaskState> Capture(Message message)
        {
            SeenTexts.Add(message.Command.Trim().ToString());
            return Task.FromResult(MarisaPluginTaskState.NoResponse);
        }
    }

    private sealed class TestHarness : IAsyncDisposable, IDisposable
    {
        private readonly CancellationTokenSource _cts = new();
        private readonly Task _pumpTask;
        private long _nextMsgId = 60000;

        public ServiceProvider Provider { get; }
        public MessageQueueProvider Queue { get; }
        public MessageSenderProvider Sender { get; }
        public TestBotDriver Driver { get; }
        public MessageDispatcher Dispatcher { get; }
        public List<MessageToSend> Sent { get; } = [];
        public List<long> SentIds { get; } = [];

        public TestHarness(
            ServiceProvider provider,
            MessageQueueProvider queue,
            MessageSenderProvider sender,
            TestBotDriver driver,
            MessageDispatcher dispatcher)
        {
            Provider = provider;
            Queue = queue;
            Sender = sender;
            Driver = driver;
            Dispatcher = dispatcher;
            _pumpTask = Task.Run(PumpAsync);
        }

        private async Task PumpAsync()
        {
            try
            {
                await foreach (var item in Queue.SendQueue.Reader.ReadAllAsync(_cts.Token))
                {
                    var id = Interlocked.Increment(ref _nextMsgId);
                    lock (Sent)
                    {
                        Sent.Add(item);
                        SentIds.Add(id);
                    }

                    item.SentMessageId?.TrySetResult(id);
                }
            }
            catch (OperationCanceledException)
            {
            }
        }

        public async Task DispatchAsync(Message message)
        {
            foreach (var (plugin, method, routed) in Dispatcher.Dispatch(message).ToList())
            {
                if (await Dispatcher.Invoke(plugin, method, routed) == MarisaPluginTaskState.CompletedTask) break;
            }

            var spin = 0;
            while (Queue.SendQueue.Reader.Count > 0 && spin++ < 50)
            {
                await Task.Delay(10);
            }
        }

        public void Dispose()
        {
            _cts.Cancel();
            try { _pumpTask.Wait(TimeSpan.FromSeconds(1)); } catch { }
            _cts.Dispose();
            Provider.Dispose();
        }

        public async ValueTask DisposeAsync()
        {
            _cts.Cancel();
            try { await _pumpTask.WaitAsync(TimeSpan.FromSeconds(1)); } catch { }
            _cts.Dispose();
            await Provider.DisposeAsync();
        }
    }

    private sealed class FakeDataFetcher(
        SongDb<MaiMaiSong> songDb,
        string nickname,
        Dictionary<(long Id, int LevelIdx), SongScore> scores) : DataFetcher(songDb)
    {
        public int ScoreCalls { get; private set; }

        public override Task<DxRating> GetRating(ResolvedPlayer player) =>
            Task.FromResult(new DxRating
            {
                Nickname = nickname,
                OldScores = scores.Values.ToList(),
                NewScores = []
            });

        public override Task<(string? Nickname, Dictionary<(long Id, int LevelIdx), SongScore> Scores)> GetScores(ResolvedPlayer player)
        {
            ScoreCalls++;
            return Task.FromResult<(string?, Dictionary<(long, int), SongScore>)>((nickname, scores));
        }
    }

    private sealed class TestBotDriver(
        IServiceProvider serviceProvider,
        DictionaryProvider dict,
        MessageSenderProvider sender,
        MessageQueueProvider queue)
        : BotDriver.BotDriver(serviceProvider, [], dict, sender, queue)
    {
        public List<(long MessageId, string EmojiId, bool Set)> EmojiCalls { get; } = [];

        public override Task SetMessageEmojiLikeAsync(long messageId, string emojiId = DefaultAckEmojiId, bool set = true, CancellationToken cancellationToken = default)
        {
            EmojiCalls.Add((messageId, emojiId, set));
            return Task.CompletedTask;
        }

        protected override Task RecvMessage() => Task.CompletedTask;
        protected override Task SendMessage() => Task.CompletedTask;
    }

    private sealed class FakeTimeProvider(DateTimeOffset startUtc) : TimeProvider
    {
        public DateTimeOffset NowUtc { get; set; } = startUtc;
        public override DateTimeOffset GetUtcNow() => NowUtc;
        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
        public void Advance(TimeSpan delta) => NowUtc = NowUtc.Add(delta);
    }

    #endregion
}
