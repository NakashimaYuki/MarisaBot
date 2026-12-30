using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Dynamic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Flurl.Http;
using Flurl.Http.Testing;
using Marisa.BotDriver;
using Marisa.BotDriver.DI;
using Marisa.BotDriver.DI.Message;
using Marisa.BotDriver.Entity.Message;
using Marisa.BotDriver.Entity.MessageData;
using Marisa.BotDriver.Entity.MessageSender;
using Marisa.BotDriver.Plugin;
using Marisa.Configuration;
using Marisa.Plugin.MaiMaiDx;
using Marisa.Plugin.Shared.Dialog;
using Marisa.Plugin.Shared.DivingFish;
using Marisa.Plugin.Shared.Lxns;
using Marisa.Plugin.Shared.MaiMaiDx;
using Marisa.Plugin.Shared.MaiMaiDx.DataFetcher;
using Marisa.Plugin.Shared.Util;
using Marisa.Plugin.Shared.Util.SongDb;
using Microsoft.Extensions.DependencyInjection;
using NUnit.Framework;
using DialogHandler = Marisa.Plugin.Shared.Dialog.Dialog.MessageHandler;
using MaiMaiDxPlugin = Marisa.Plugin.MaiMaiDx.MaiMaiDx;

namespace Marisa.Plugin.Test;

[TestFixture]
[NonParallelizable]
public class P0MaiMaiCoreTest
{
    private static readonly FieldInfo[] DispatcherCaches =
    [
        typeof(MessageDispatcher).GetField("_plugins", BindingFlags.Static | BindingFlags.NonPublic)!,
        typeof(MessageDispatcher).GetField("_commands", BindingFlags.Static | BindingFlags.NonPublic)!,
        typeof(MessageDispatcher).GetField("_subCommands", BindingFlags.Static | BindingFlags.NonPublic)!
    ];

    private static readonly PropertyInfo MshJwtStoragePathProp =
        typeof(MaiMaiDxPlugin).GetProperty("MshJwtStoragePathOverride", BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo ResetMshJwtLoadedMethod =
        typeof(MaiMaiDxPlugin).GetMethod("ResetMshJwtLoadedStateForTest", BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo SaveMshJwtMethod =
        typeof(MaiMaiDxPlugin).GetMethod("SaveMshJwt", BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo TryGetMshJwtMethod =
        typeof(MaiMaiDxPlugin).GetMethod("TryGetMshJwt", BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo RemoveMshJwtMethod =
        typeof(MaiMaiDxPlugin).GetMethod("RemoveMshJwt", BindingFlags.NonPublic | BindingFlags.Static)!;

    private static void SetMshJwtStoragePath(string? path) => MshJwtStoragePathProp.SetValue(null, path);
    private static void ResetMshJwtLoaded() => ResetMshJwtLoadedMethod.Invoke(null, null);
    private static void SaveMshJwt(long qq, string jwt) => SaveMshJwtMethod.Invoke(null, [qq, jwt]);
    private static void RemoveMshJwt(long qq) => RemoveMshJwtMethod.Invoke(null, [qq]);

    private static bool TryGetMshJwt(long qq, out string jwt)
    {
        object?[] args = [qq, null];
        var ok = (bool)TryGetMshJwtMethod.Invoke(null, args)!;
        jwt = (string?)args[1] ?? "";
        return ok;
    }

    private string _testRoot = null!;
    private string _sourceConfig = null!;
    private object?[] _savedDispatcherCaches = null!;

    [SetUp]
    public void SetUp()
    {
        _testRoot = Path.Combine(Path.GetTempPath(), nameof(P0MaiMaiCoreTest), Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_testRoot);
        _sourceConfig = Path.GetFullPath(Path.Combine(TestContext.CurrentContext.TestDirectory, "../../../..", "Marisa.StartUp/config.yaml"));
        _savedDispatcherCaches = DispatcherCaches.Select(f => f.GetValue(null)).ToArray();

        WriteConfig(botQq: 999888777, divingFishOAuth: true, lxnsOAuth: true);
    }

    [TearDown]
    public void TearDown()
    {
        MaiMaiSongInfo.DualVersionB15Override = null;
        SongScore.ApRatingBonusOverride = null;
        SetMshJwtStoragePath(null);
        ResetMshJwtLoaded();
        MaiMaiPlayerScoreCache.Default.Clear();

        for (var i = 0; i < DispatcherCaches.Length; i++)
            DispatcherCaches[i].SetValue(null, _savedDispatcherCaches[i]);

        ConfigurationManager.SetConfigFilePath(_sourceConfig);
        if (Directory.Exists(_testRoot))
        {
            Directory.Delete(_testRoot, true);
        }
    }

    #region P0-9 UserFriendlyErrorFormatter & ProberFailureException

    [Test]
    public void UserFriendlyErrorFormatter_EliminatesEnglishTimeoutForbiddenAndBareUrl()
    {
        var timeoutMsg = UserFriendlyErrorFormatter.Format(new TimeoutException("Timeout"), "mai");
        var renderMsg = UserFriendlyErrorFormatter.Format(
            new WebRenderFailedException("http://127.0.0.1:14311/a", "https://public.example/a", new Exception("boom")),
            "mai");
        var forbiddenMsg = UserFriendlyErrorFormatter.Format(
            new ProberFailureException(ProberSource.DivingFish, ProberFailureKind.ForbiddenOrPrivate, "403 forbidden", HttpStatusCode.Forbidden),
            "mai");
        var notBoundMsg = UserFriendlyErrorFormatter.Format(
            new ProberFailureException(ProberSource.Lxns, ProberFailureKind.NotBound, "请先 bind", HttpStatusCode.BadRequest, isOAuth: true),
            "chu");

        Assert.Multiple(() =>
        {
            Assert.That(timeoutMsg, Does.Contain("超时"));
            Assert.That(timeoutMsg, Does.Not.Contain("Timeout"));
            Assert.That(renderMsg, Does.Contain("渲染"));
            Assert.That(renderMsg, Does.Not.Contain("https://public.example/a"));
            Assert.That(forbiddenMsg, Does.Not.Contain("403 forbidden"));
            Assert.That(notBoundMsg, Does.Contain("chu bind 落雪"));
        });
    }

    [Test]
    public void UserFriendlyErrorFormatter_Lxns400_ProvidesFourCaseSelfServiceGuide()
    {
        var ex = new ProberFailureException(
            ProberSource.Lxns,
            ProberFailureKind.BadRequest,
            "[Lxns OAuth] 400: Unknown error",
            HttpStatusCode.BadRequest,
            isOAuth: true);

        var maiGuide = UserFriendlyErrorFormatter.Format(ex, "mai");
        var chuGuide = UserFriendlyErrorFormatter.Format(ex, "chu");

        Assert.Multiple(() =>
        {
            Assert.That(maiGuide, Does.Contain("1."));
            Assert.That(maiGuide, Does.Contain("2."));
            Assert.That(maiGuide, Does.Contain("3."));
            Assert.That(maiGuide, Does.Contain("4."));
            Assert.That(maiGuide, Does.Contain("mai bind 落雪"));
            Assert.That(maiGuide, Does.Not.Contain("Unknown error"));
            Assert.That(chuGuide, Does.Contain("chu bind 落雪"));
        });
    }

    [Test]
    public void UserFriendlyErrorFormatter_NormalizeBindHint_AddsPrefixToBareBind()
    {
        Assert.Multiple(() =>
        {
            Assert.That(UserFriendlyErrorFormatter.NormalizeBindHint("请先使用 bind 命令绑定", "mai"),
                Is.EqualTo("请先使用 mai bind 命令绑定"));
            Assert.That(UserFriendlyErrorFormatter.NormalizeBindHint("[Lxns] 请先 bind 再试", "chu"),
                Is.EqualTo("请先 chu bind 再试"));
            Assert.That(UserFriendlyErrorFormatter.NormalizeBindHint("请发送「mai bind 落雪」", "mai"),
                Is.EqualTo("请发送「mai bind 落雪」"));
        });
    }

    [Test]
    public async Task MaiMaiDx_ExceptionHandler_ReplacesBareUrlAndEnglishErrors()
    {
        var queue = new MessageQueueProvider();
        var sender = new MessageSenderProvider(queue);
        var message = CreateMessage(sender, "mai b50", 12345, groupId: null);
        var plugin = new MaiMaiDxPlugin();

        await plugin.ExceptionHandler(
            new WebRenderFailedException("http://127.0.0.1:14311/b50", "https://example.invalid/b50", new Exception("err")),
            message);

        Assert.That(queue.SendQueue.Reader.TryRead(out var sent), Is.True);
        Assert.That(sent!.MessageChain.Text, Does.Not.Contain("https://example.invalid/b50"));
        Assert.That(sent.MessageChain.Text, Does.Contain("渲染"));
    }

    #endregion

    #region P0-5 MaiMaiSong 0-Break, PlateData 2026/2027, ValueAnalysis, PlateUsage, CurveDataHash

    [Test]
    public void MaiMaiSong_NoteScore_ZeroBreaks_DoesNotReturnInfinity()
    {
        var song = CreateSong(5001, isNew: false, version: "maimai", notes: [120, 10, 8, 0]);
        var (tapScore, bonusScore) = song.NoteScore(0);

        Assert.Multiple(() =>
        {
            Assert.That(double.IsFinite(tapScore), Is.True);
            Assert.That(double.IsFinite(bonusScore), Is.True);
            Assert.That(tapScore, Is.GreaterThan(0));
            Assert.That(bonusScore, Is.EqualTo(0.0));
        });
    }

    [Test]
    public void PlateData_MatchesCn2026And2027VersionNames()
    {
        var song2026 = CreateSong(91001, isNew: true, version: "舞萌DX 2026");
        var song2027 = CreateSong(91002, isNew: true, version: "舞萌DX 2027");

        Assert.That(PlateData.TryParse("彩将完成表", [], [], out var q2026, out _), Is.True);
        Assert.That(PlateData.TryParse("丸将完成表", [], [], out var q2027a, out _), Is.True);
        Assert.That(PlateData.TryParse("廻将完成表", [], [], out var q2027b, out _), Is.True);
        Assert.That(PlateData.TryParse("回将完成表", [], [], out var q2027c, out _), Is.True);

        Assert.Multiple(() =>
        {
            Assert.That(PlateData.SelectCharts(q2026!, [song2026, song2027]).Select(c => c.Song.Id), Is.EqualTo(new[] { 91001L }));
            Assert.That(PlateData.SelectCharts(q2027a!, [song2026, song2027]).Select(c => c.Song.Id), Is.EqualTo(new[] { 91002L }));
            Assert.That(PlateData.SelectCharts(q2027b!, [song2026, song2027]).Select(c => c.Song.Id), Is.EqualTo(new[] { 91002L }));
            Assert.That(PlateData.SelectCharts(q2027c!, [song2026, song2027]).Select(c => c.Song.Id), Is.EqualTo(new[] { 91002L }));
        });
    }

    [Test]
    public void ValueAnalysis_RecognizesHanShuiLiangAlias_WithAndWithoutFilter()
    {
        var method = typeof(MaiMaiDxPlugin).GetMethod("TryParseValueAnalysisCommand", BindingFlags.NonPublic | BindingFlags.Static)!;

        object?[] args1 = ["含水量分析".AsMemory(), null, null];
        var ok1 = (bool)method.Invoke(null, args1)!;

        object?[] args2 = ["14+ 含水量分析".AsMemory(), null, null];
        var ok2 = (bool)method.Invoke(null, args2)!;

        Assert.Multiple(() =>
        {
            Assert.That(ok1, Is.True);
            Assert.That(args1[1], Is.EqualTo(MaiValueAnalysisMode.Water));
            Assert.That(((MaiValueAnalysisFilter)args1[2]!).IsEmpty, Is.True);

            Assert.That(ok2, Is.True);
            Assert.That(args2[1], Is.EqualTo(MaiValueAnalysisMode.Water));
            Assert.That(((MaiValueAnalysisFilter)args2[2]!).IsEmpty, Is.False);
        });
    }

    [Test]
    public void PlateUsage_IncludesCircleKanji()
    {
        var usage = (string)typeof(MaiMaiDxPlugin)
            .GetField("PlateUsage", BindingFlags.NonPublic | BindingFlags.Static)!
            .GetRawConstantValue()!;

        Assert.That(usage, Does.Contain("丸"));
        Assert.That(usage, Does.Contain("廻"));
    }

    [Test]
    public void RecommendationDifficultyCatalog_LocalHashAndReset_WorkWithoutHttp()
    {
        var curvesPath = Path.Combine(_testRoot, "difficulty_curves.json");
        File.WriteAllText(curvesPath, """{"100":{"charts":[]}}""");
        var hash1 = RecommendationDifficultyCatalog.ComputeLocalDataHash(curvesPath);

        File.WriteAllText(curvesPath, """{"100":{"charts":[{"li":3,"ds":14.0,"kind":"fitted_ds","curve":[]}]}}""");
        var hash2 = RecommendationDifficultyCatalog.ComputeLocalDataHash(curvesPath);

        RecommendationDifficultyCatalog.Reset();
        var defaultCatalog = RecommendationDifficultyCatalog.Default;

        Assert.Multiple(() =>
        {
            Assert.That(hash1, Has.Length.EqualTo(12));
            Assert.That(hash2, Has.Length.EqualTo(12));
            Assert.That(hash2, Is.Not.EqualTo(hash1));
            Assert.That(defaultCatalog, Is.Not.Null);
        });
    }

    #endregion

    #region P0-5 DivingFishDataFetcher DualB15 / AP+1 Full Records Path

    [Test]
    public async Task DivingFishDataFetcher_DualVersionB15OrApBonus_WithSelfOAuth_SkipsPublicFastPath()
    {
        MaiMaiSongInfo.DualVersionB15Override = true;
        SongScore.ApRatingBonusOverride = true;

        var oldSong = CreateSong(101, isNew: false, version: "maimai でらっくす PRiSM");
        var prismPlusSong = CreateSong(201, isNew: false, version: "maimai でらっくす PRiSM PLUS");
        var songDb = new SongDb<MaiMaiSong>("", "", () => [oldSong, prismPlusSong]);

        var fullRecords = new List<SongScore>
        {
            new() { Id = 101, LevelIdx = 0, Constant = 14.0, Achievement = 100.5, Fc = "ap", Type = "SD", Level = "14", Title = "old" },
            new() { Id = 201, LevelIdx = 0, Constant = 14.0, Achievement = 100.5, Fc = "ap", Type = "SD", Level = "14", Title = "prism-plus" }
        };

        var withOAuth = new DualPathTestDivingFishFetcher(songDb, fullRecords, hasLocalOAuth: true);
        var ratingWithOAuth = await withOAuth.GetRating(new ResolvedPlayer(7777, null, true, withOAuth));

        var withoutOAuth = new DualPathTestDivingFishFetcher(songDb, fullRecords, hasLocalOAuth: false);
        var ratingWithoutOAuth = await withoutOAuth.GetRating(new ResolvedPlayer(7777, null, true, withoutOAuth));

        Assert.Multiple(() =>
        {
            Assert.That(withOAuth.FullRecordsCalled, Is.True, "开启双版本B15/AP+1且本人有OAuth时必须走全量成绩");
            Assert.That(withOAuth.PublicFastPathCalled, Is.False);
            Assert.That(ratingWithOAuth.NewScores.Select(s => s.Id), Is.EqualTo(new[] { 201L }), "PRiSM PLUS 应被归入双版本 B15");
            Assert.That(ratingWithOAuth.NewScores[0].Rating, Is.EqualTo(SongScore.Ra(100.5, 14.0, "ap", enableApBonus: true)));

            Assert.That(withoutOAuth.PublicFastPathCalled, Is.True, "无本地 OAuth 时仍应走公开快路径");
            Assert.That(withoutOAuth.FullRecordsCalled, Is.False);
            Assert.That(ratingWithoutOAuth.Nickname, Is.EqualTo("public-fast"));
        });
    }

    #endregion

    #region P0-5 / P0-6 LxnsDataFetcher & MaiScoreHubClient Non-JSON Protection

    [Test]
    public void LxnsDataFetcher_NonJson200Body_ThrowsProberFailureInvalidResponse()
    {
        const long qq = 88001;
        LxnsTokenStore.SaveToken(qq, "access-valid", "refresh-1", 3600);
        using var http = new HttpTest();
        http.ForCallsTo("https://maimai.lxns.net/api/v0/user/maimai/player/scores")
            .RespondWith("<html>Cloudflare challenge</html>", 200);

        var fetcher = new LxnsDataFetcher(new SongDb<MaiMaiSong>("", "", () => []));
        var ex = Assert.ThrowsAsync<ProberFailureException>(() =>
            fetcher.GetScores(new ResolvedPlayer(qq, null, true, fetcher)));

        Assert.Multiple(() =>
        {
            Assert.That(ex!.Source, Is.EqualTo(ProberSource.Lxns));
            Assert.That(ex.Kind, Is.EqualTo(ProberFailureKind.InvalidResponse));
            Assert.That(UserFriendlyErrorFormatter.Format(ex, "mai"), Does.Contain("异常数据"));
        });
    }

    [Test]
    public async Task MaiScoreHubClient_NonJsonResponses_NeverThrowJsonException()
    {
        using var http = new HttpTest();
        http.ForCallsTo($"{MaiScoreHubClient.BaseUrl}/auth/login-requests/job-1")
            .RespondWith("<html>502 Bad Gateway</html>", 200);
        http.ForCallsTo($"{MaiScoreHubClient.BaseUrl}/me/sync/latest/exports/lxns")
            .RespondWith("<html>Bad Request</html>", 400);

        var client = new MaiScoreHubClient();
        var statusEx = Assert.ThrowsAsync<ProberFailureException>(() => client.LoginStatusAsync("job-1"));
        var exportResult = await client.ExportAsync("jwt", "lxns");

        Assert.Multiple(() =>
        {
            Assert.That(statusEx!.Source, Is.EqualTo(ProberSource.MaiScoreHub));
            Assert.That(statusEx.Kind, Is.EqualTo(ProberFailureKind.InvalidResponse));
            Assert.That(exportResult.Success, Is.False);
            Assert.That(exportResult.Message, Does.Contain("HTTP 400"));
        });
    }

    #endregion

    #region P0-5 MSH JWT Encrypted Persistence & Cache Invalidation & status.BotFriendCode & Group Emoji Ack

    [Test]
    public void MshJwt_EncryptedPersistence_HidesPlaintextAndRestoresAcrossRestart()
    {
        const long qq = 55001;
        const string secretJwt = "eyJhbGciOiJIUzI1NiJ9.super-secret-msh-payload.sig123";
        var encPath = Path.Combine(_testRoot, "msh-jwt.enc");
        SetMshJwtStoragePath(encPath);
        ResetMshJwtLoaded();

        var mshJwtDict = (ConcurrentDictionary<long, string>)typeof(MaiMaiDxPlugin)
            .GetField("MshJwt", BindingFlags.NonPublic | BindingFlags.Static)!.GetValue(null)!;
        mshJwtDict.Clear();

        SaveMshJwt(qq, secretJwt);

        Assert.That(File.Exists(encPath), Is.True);
        var rawText = File.ReadAllText(encPath);
        Assert.That(rawText, Does.Not.Contain(secretJwt), "落盘文件严禁明文保存 MSH JWT");
        Assert.That(rawText, Does.Not.Contain("super-secret-msh-payload"));

        // 模拟进程重启：清空内存字典并重置加载标记
        mshJwtDict.Clear();
        ResetMshJwtLoaded();

        var loaded = TryGetMshJwt(qq, out var restored);
        Assert.Multiple(() =>
        {
            Assert.That(loaded, Is.True);
            Assert.That(restored, Is.EqualTo(secretJwt));
        });

        RemoveMshJwt(qq);
        mshJwtDict.Clear();
        ResetMshJwtLoaded();
        Assert.That(TryGetMshJwt(qq, out _), Is.False);
    }

    [Test]
    public async Task ExportToProbers_InvalidatesMaiMaiPlayerScoreCache_OnSuccess()
    {
        const long qq = 55002;
        var cacheKey = $"qq:{qq}";
        await MaiMaiPlayerScoreCache.Default.GetOrFetchPlayerScoresAsync(
            cacheKey,
            _ => Task.FromResult(new MaiMaiPlayerScoreDataset(
                "tester", "DivingFish", "full", qq, null,
                new Dictionary<(long, int), SongScore>(), null, null, null, DateTimeOffset.UtcNow)));
        Assert.That(MaiMaiPlayerScoreCache.Default.TryGetCachedPlayerScores(cacheKey, out _), Is.True);

        using var http = new HttpTest();
        http.RespondWithJson(new { hasLxnsImportToken = true, hasDivingFishImportToken = false });
        http.RespondWithJson(new
        {
            status = "completed",
            result = new { lxns = new { status = "success", exported = 5, scores = 5 } }
        });

        var exportMethod = typeof(MaiMaiDxPlugin).GetMethod("ExportToProbers", BindingFlags.NonPublic | BindingFlags.Static)!;
        var summary = await (Task<string>)exportMethod.Invoke(null, [new MaiScoreHubClient(), "jwt-token", qq])!;

        Assert.Multiple(() =>
        {
            Assert.That(summary, Does.Contain("落雪 ✅ 导入 5/5 条"));
            Assert.That(MaiMaiPlayerScoreCache.Default.TryGetCachedPlayerScores(cacheKey, out _), Is.False,
                "导分成功后必须立即失效玩家成绩缓存");
        });
    }

    [Test]
    public async Task RunSync_InGroup_DoesNotUseEmojiAck_AndAnnouncesStatusBotFriendCode()
    {
        const long qq = 55003;
        const string expectedBotCode = "123456789012345";
        var encPath = Path.Combine(_testRoot, "msh-sync.enc");
        SetMshJwtStoragePath(encPath);

        using var http = new HttpTest();
        // LoginRequestAsync 返回空 botFriendCode、尚未发出申请
        http.ForCallsTo($"{MaiScoreHubClient.BaseUrl}/auth/login-requests")
            .RespondWithJson(new
            {
                jobId = "login-job-1",
                job = new { status = "queued", stage = "send_request", botUserFriendCode = (string?)null }
            });
        // 第一次轮询进入 wait_acceptance 并返回真正的 status.BotFriendCode；第二次轮询返回 canceled 结束
        http.ForCallsTo($"{MaiScoreHubClient.BaseUrl}/auth/login-requests/login-job-1")
            .RespondWithJson(new
            {
                status = "processing",
                job = new { status = "processing", stage = "wait_acceptance", botUserFriendCode = expectedBotCode }
            })
            .RespondWithJson(new
            {
                status = "canceled",
                job = new { status = "canceled", error = "user canceled" }
            });

        var (provider, queue, sender, driver, _) = CreateHarness();
        await using var _ = provider;
        var message = CreateMessage(sender, "mai 导", qq, groupId: 10001, messageId: 9001);

        var runSync = typeof(MaiMaiDxPlugin).GetMethod("RunSync", BindingFlags.NonPublic | BindingFlags.Static)!;
        await (Task)runSync.Invoke(null, [message, "000000000000000", null])!;

        var replies = DrainReplies(queue);
        Assert.Multiple(() =>
        {
            Assert.That(replies.Any(r => r.Contains("少女祈祷中")), Is.True, "原生 mai 导应保持文字受理提示");
            Assert.That(replies.Any(r => r.Contains($"好友码{expectedBotCode}")), Is.True, "必须回显 status.BotFriendCode 而非空的 login.BotFriendCode");
            Assert.That(driver.EmojiCalls, Is.Empty, "原生 mai 指令不触发贴表情，仅 LLM 调用触发");
        });
    }

    #endregion

    #region P0-3 Sensitive Link Delivery (YearSummary & Bind), P0-9 Bind UX & @Bot Filtering

    [Test]
    public async Task YearSummary_GroupNonFriend_GuidesTempChat_AndNeverLeaksToken()
    {
        var (provider, queue, sender, _, dispatcher) = CreateHarness(isFriend: false);
        await using var _ = provider;

        await DispatchAsync(dispatcher, CreateMessage(sender, "mai 版本总结", 66001, groupId: 20001));
        var sent = DrainSent(queue);

        Assert.Multiple(() =>
        {
            Assert.That(sent, Has.Count.EqualTo(1));
            Assert.That(sent[0].Type, Is.EqualTo(MessageType.GroupMessage));
            Assert.That(sent[0].MessageChain.Text, Does.Contain("群临时会话"));
            Assert.That(sent[0].MessageChain.Text, Does.Not.Contain("?token="));
        });
    }

    [Test]
    public async Task YearSummary_GroupFriend_SendsTokenViaDm_AndTempChatRepliesDirectly()
    {
        // 编辑链接会生成版本快照。提供离线曲库，避免依赖水鱼或临时目录中不存在的 SongInfo.json。
        using var http = new HttpTest();
        var (provider, queue, sender, driver, dispatcher) = CreateHarness(
            isFriend: true, overrideSongs: [CreateSong(8, false, "maimai")]);
        await using var _ = provider;
        driver.FriendIds.Add(66002);

        await DispatchAsync(dispatcher, CreateMessage(sender, "mai 版本总结", 66002, groupId: 20001));
        var sentGroupFriend = DrainSent(queue);

        Assert.Multiple(() =>
        {
            Assert.That(sentGroupFriend, Has.Count.EqualTo(2));
            Assert.That(sentGroupFriend[0].Type, Is.EqualTo(MessageType.FriendMessage));
            Assert.That(sentGroupFriend[0].MessageChain.RedactFromLogs, Is.True);
            Assert.That(sentGroupFriend[0].MessageChain.Text, Does.Contain("?token="));
            Assert.That(sentGroupFriend[1].Type, Is.EqualTo(MessageType.GroupMessage));
            Assert.That(sentGroupFriend[1].MessageChain.Text, Does.Not.Contain("?token="));
            Assert.That(sentGroupFriend[1].MessageChain.Text, Does.Contain("私聊"));
        });

        await DispatchAsync(dispatcher, new Message(
            new MessageChain(new MessageDataId(2, 0), new MessageDataText("mai 版本总结")), sender)
        {
            Type = MessageType.TempMessage,
            Sender = new SenderInfo(66003, "temp-user"),
            GroupInfo = new GroupInfo(20001, "g", null)
        });
        var sentTemp = DrainSent(queue);
        Assert.Multiple(() =>
        {
            Assert.That(sentTemp, Has.Count.EqualTo(1));
            Assert.That(sentTemp[0].Type, Is.EqualTo(MessageType.TempMessage));
            Assert.That(sentTemp[0].MessageChain.RedactFromLogs, Is.True);
            Assert.That(sentTemp[0].MessageChain.Text, Does.Contain("?token="));
        });
    }

    [Test]
    public async Task Bind_OneStepDirect_1BasedMenu_LxnsTimeoutSafe_AndTolerantConfirm()
    {
        using var http = new HttpTest();
        http.ForCallsTo("https://auth.diving-fish.com/.well-known/openid-configuration")
            .RespondWithJson(new
            {
                token_endpoint = "https://auth.diving-fish.com/oauth/token",
                device_authorization_endpoint = "https://auth.diving-fish.com/oauth/device/code"
            });
        http.ForCallsTo("https://auth.diving-fish.com/oauth/device/code")
            .RespondWithJson(new
            {
                device_code = "dev-1",
                user_code = "ABCD-1234",
                verification_uri = "https://auth.diving-fish.com/device",
                verification_uri_complete = "https://auth.diving-fish.com/device?user_code=ABCD-1234",
                expires_in = 600,
                interval = 1
            });
        http.ForCallsTo("https://auth.diving-fish.com/oauth/token").WithRequestBody("*device_code*")
            .RespondWithJson(new
            {
                access_token = "df-token",
                token_type = "Bearer",
                expires_in = 3600,
                scope = "prober.records.read",
                sub = "sub-tolerant"
            });
        http.ForCallsTo("https://www.diving-fish.com/api/maimaidxprober/music_data")
            .RespondWithJson(new[] { CreateRawSongJson(8) });
        http.ForCallsTo("https://www.diving-fish.com/api/maimaidxprober/player/record")
            .RespondWithJson(new { });

        var (provider, queue, sender, _, dispatcher, clock) = CreateHarnessWithClock();
        await using var _ = provider;

        // 1) 1-based 中文菜单
        await DispatchAsync(dispatcher, CreateMessage(sender, "mai bind", 77001, groupId: null));
        var menu = DrainReplies(queue).Single();
        Assert.That(menu, Does.Contain("1. 水鱼查分器"));
        Assert.That(menu, Does.Contain("2. 落雪查分器"));
        DialogManager.RemoveDialog((null, 77001));

        // 2) 一步直达「mai bind 落雪」+ 10 分钟定时不误杀新会话
        await DispatchAsync(dispatcher, CreateMessage(sender, "mai bind 落雪", 77002, groupId: null));
        var lxnsReply = DrainSent(queue).Single();
        Assert.That(lxnsReply.MessageChain.RedactFromLogs, Is.True);
        Assert.That(lxnsReply.MessageChain.Text, Does.Contain("落雪授权链接"));
        Assert.That(DialogManager.ContainsDialog((null, 77002)), Is.True);

        DialogManager.RemoveDialog((null, 77002));
        DialogHandler replacement = _ => Task.FromResult(MarisaPluginTaskState.ToBeContinued);
        Assert.That(DialogManager.TryAddDialog((null, 77002), replacement), Is.True);
        clock.Advance(TimeSpan.FromMinutes(11));
        Assert.That(DialogManager.TryGetDialog((null, 77002), out var stillThere), Is.True);
        Assert.That(stillThere, Is.SameAs(replacement), "旧 10min 定时器不得误杀替换后的新会话");
        DialogManager.RemoveDialog((null, 77002));

        // 3) 一步直达「mai bind 水鱼」+ 宽容确认（如「确认！」）
        await DispatchAsync(dispatcher, CreateMessage(sender, "mai bind 水鱼", 77003, groupId: null));
        var dfLink = DrainSent(queue).Single();
        Assert.That(dfLink.MessageChain.RedactFromLogs, Is.True);
        Assert.That(dfLink.MessageChain.Text, Does.Contain("水鱼授权链接"));

        clock.Advance(TimeSpan.FromSeconds(1));
        Assert.That(DrainReplies(queue).Single(), Does.Contain("回复收到"));

        await DispatchAsync(dispatcher, CreateMessage(sender, "确认！", 77003, groupId: null));
        Assert.That(DrainReplies(queue).Single(), Is.EqualTo("ok"));
        DialogManager.RemoveDialog((null, 77003));
    }

    [Test]
    public void ResolvePlayer_FiltersBotMention_WithEffectiveAtTargets()
    {
        var plugin = new MaiMaiDxPlugin();
        var method = typeof(MaiMaiDxPlugin).GetMethod("ResolvePlayer", BindingFlags.NonPublic | BindingFlags.Instance)!;

        var botOnlyMsg = new Message(
            new MessageChain(new MessageDataAt(999888777), new MessageDataText("b50")),
            null!)
        {
            Sender = new SenderInfo(88001, "self"),
            Command = ReadOnlyMemory<char>.Empty
        };
        var botAndOtherMsg = new Message(
            new MessageChain(new MessageDataAt(999888777), new MessageDataAt(88002), new MessageDataText("b50")),
            null!)
        {
            Sender = new SenderInfo(88001, "self"),
            Command = ReadOnlyMemory<char>.Empty
        };

        var selfResolved = (ResolvedPlayer)method.Invoke(plugin, [botOnlyMsg, true])!;
        var otherResolved = (ResolvedPlayer)method.Invoke(plugin, [botAndOtherMsg, true])!;

        Assert.Multiple(() =>
        {
            Assert.That(selfResolved.Qq, Is.EqualTo(88001));
            Assert.That(selfResolved.IsSelf, Is.True);
            Assert.That(otherResolved.Qq, Is.EqualTo(88002));
            Assert.That(otherResolved.IsSelf, Is.False);
        });
    }

    [Test]
    public async Task FaultTolerance_OutOfRangeAchievement_HasNoProfanity()
    {
        var (provider, queue, sender, _, dispatcher) = CreateHarness(overrideSongs: [CreateSong(8, false, "maimai")]);
        await using var _ = provider;

        await DispatchAsync(dispatcher, CreateMessage(sender, "mai tol song-8", 78001, groupId: null));
        var prompt = DrainReplies(queue).Single();
        Assert.That(prompt, Does.Contain("难度和预期达成率"));

        await DispatchAsync(dispatcher, CreateMessage(sender, "紫 102", 78001, groupId: null));
        var reply = DrainReplies(queue).Single();
        Assert.Multiple(() =>
        {
            Assert.That(reply, Does.Not.Contain("**"));
            Assert.That(reply, Does.Contain("0% ~ 101%"));
        });
        DialogManager.RemoveDialog((null, 78001));
    }

    #endregion

    #region Helpers

    private void WriteConfig(long botQq, bool divingFishOAuth, bool lxnsOAuth)
    {
        var maimaiResDir = Path.Combine(_testRoot, "maimai");
        Directory.CreateDirectory(maimaiResDir);
        File.WriteAllText(Path.Combine(maimaiResDir, "aliases.tsv"), "");
        var configPath = Path.Combine(_testRoot, "config.yaml");
        File.WriteAllText(configPath, $$"""
            onebot:
              selfId: '{{botQq}}'
            tempPath: '{{_testRoot}}'
            resourceRoot: '{{_testRoot}}'
            databasePath: p0-maimai-core-test.db
            maimai:
              resourcePath: '{{maimaiResDir}}'
              tempPath: '{{_testRoot}}'
            divingFish:
              clientId: {{(divingFishOAuth ? "test-df-client" : "")}}
              clientSecret: {{(divingFishOAuth ? "test-df-secret" : "")}}
            lxns:
              devToken: test-lxns-dev
              oauth:
                clientId: {{(lxnsOAuth ? "test-lxns-client" : "")}}
            web:
              public: https://bot.example.invalid
              private: http://127.0.0.1:14311
            """);
        ConfigurationManager.SetConfigFilePath(configPath);
    }

    private (ServiceProvider Provider, MessageQueueProvider Queue, MessageSenderProvider Sender, TestBotDriver Driver, MessageDispatcher Dispatcher)
        CreateHarness(bool isFriend = false, List<MaiMaiSong>? overrideSongs = null)
    {
        var (provider, queue, sender, driver, dispatcher, _) = CreateHarnessWithClock(isFriend, overrideSongs);
        return (provider, queue, sender, driver, dispatcher);
    }

    private (ServiceProvider Provider, MessageQueueProvider Queue, MessageSenderProvider Sender, TestBotDriver Driver, MessageDispatcher Dispatcher, TestManualClock Clock)
        CreateHarnessWithClock(bool isFriend = false, List<MaiMaiSong>? overrideSongs = null)
    {
        foreach (var field in DispatcherCaches) field.SetValue(null, null);
        var clock = new TestManualClock();
        var services = new ServiceCollection()
            .AddSingleton<TimeProvider>(clock)
            .AddSingleton<MessageQueueProvider>()
            .AddSingleton<MessageSenderProvider>()
            .AddSingleton<DictionaryProvider>();
        services.AddSingleton<TestBotDriver>(sp => new TestBotDriver(
            sp,
            sp.GetRequiredService<DictionaryProvider>(),
            sp.GetRequiredService<MessageSenderProvider>(),
            sp.GetRequiredService<MessageQueueProvider>()));
        services.AddSingleton<BotDriver.BotDriver>(sp => sp.GetRequiredService<TestBotDriver>());
        var provider = services.BuildServiceProvider();
        var driver = provider.GetRequiredService<TestBotDriver>();
        driver.DefaultIsFriend = isFriend;
        var queue = provider.GetRequiredService<MessageQueueProvider>();
        var sender = provider.GetRequiredService<MessageSenderProvider>();
        var maiPlugin = new MaiMaiDxPlugin();
        if (overrideSongs is not null)
        {
            var aliasPath = Path.Combine(_testRoot, "maimai", "aliases.tsv");
            var tempAliasPath = Path.Combine(_testRoot, "MaiMaiSongAliasTemp.txt");
            var songDbField = typeof(MaiMaiDxPlugin).GetField("<SongDb>k__BackingField", BindingFlags.Instance | BindingFlags.NonPublic)!;
            songDbField.SetValue(maiPlugin, new SongDb<MaiMaiSong>(aliasPath, tempAliasPath, () => overrideSongs));
        }
        var dispatcher = new MessageDispatcher([new Plugin.Dialog(), maiPlugin], provider, new DictionaryProvider());
        return (provider, queue, sender, driver, dispatcher, clock);
    }

    private static async Task DispatchAsync(MessageDispatcher dispatcher, Message message)
    {
        foreach (var (plugin, method, routed) in dispatcher.Dispatch(message))
        {
            if (await dispatcher.Invoke(plugin, method, routed) == MarisaPluginTaskState.CompletedTask) break;
        }
    }

    private static Message CreateMessage(MessageSenderProvider sender, string text, long userId, long? groupId, long messageId = 1) =>
        new(new MessageChain(new MessageDataId(messageId, 0), new MessageDataText(text)), sender)
        {
            Sender = new SenderInfo(userId, "tester"),
            GroupInfo = groupId == null ? null : new GroupInfo(groupId.Value, "group", null),
            Type = groupId == null ? MessageType.FriendMessage : MessageType.GroupMessage
        };

    private static List<MessageToSend> DrainSent(MessageQueueProvider queue)
    {
        var list = new List<MessageToSend>();
        while (queue.SendQueue.Reader.TryRead(out var item)) list.Add(item);
        return list;
    }

    private static List<string> DrainReplies(MessageQueueProvider queue) =>
        DrainSent(queue).Select(x => x.MessageChain.Text).ToList();

    private static MaiMaiSong CreateSong(long id, bool isNew, string version, long[]? notes = null)
    {
        dynamic song = new ExpandoObject();
        song.id = id.ToString();
        song.title = $"song-{id}";
        song.type = "SD";

        dynamic basicInfo = new ExpandoObject();
        basicInfo.title = $"song-{id}";
        basicInfo.artist = "artist";
        basicInfo.genre = "genre";
        basicInfo.bpm = 140;
        basicInfo.release_date = "2026-01-01";
        basicInfo.from = version;
        basicInfo.is_new = isNew;
        song.basic_info = basicInfo;

        song.ds = new[] { 4.0, 7.0, 10.0, 14.0 };
        song.level = new[] { "4", "7", "10", "14" };
        song.charts = Enumerable.Range(0, 4).Select(_ =>
        {
            dynamic chart = new ExpandoObject();
            chart.notes = notes ?? new long[] { 100, 10, 10, 5 };
            chart.charter = "-";
            return chart;
        }).ToArray();

        return new MaiMaiSong(song);
    }

    private static object CreateRawSongJson(long id) => new
    {
        id = id.ToString(),
        title = "True Love Song",
        type = "SD",
        basic_info = new
        {
            title = "True Love Song",
            artist = "test",
            genre = "test",
            bpm = 120L,
            release_date = "2000-01-01",
            from = "maimai",
            is_new = false
        },
        ds = new[] { 5.0, 7.2, 10.2, 12.4 },
        level = new[] { "5", "7", "10", "12" },
        charts = Enumerable.Range(0, 4).Select(_ => new { notes = new long[] { 63, 23, 8, 2 }, charter = "-" }).ToArray()
    };

    private sealed class DualPathTestDivingFishFetcher(
        SongDb<MaiMaiSong> songDb,
        List<SongScore> fullRecords,
        bool hasLocalOAuth) : DivingFishDataFetcher(songDb)
    {
        public bool PublicFastPathCalled { get; private set; }
        public bool FullRecordsCalled { get; private set; }

        protected override bool OAuthEnabled => true;

        protected override bool HasLocalOAuthAuthorization(long qq) => hasLocalOAuth;

        protected override Task<DivingFishDxRatingResponse> FetchScoresByQq(long qq)
        {
            PublicFastPathCalled = true;
            return Task.FromResult(new DivingFishDxRatingResponse("public-fast", fullRecords, fullRecords, []));
        }

        protected override Task<DivingFishDxRatingResponse> FetchScores(long qq)
        {
            FullRecordsCalled = true;
            return Task.FromResult(new DivingFishDxRatingResponse("full-oauth", fullRecords));
        }
    }

    private sealed class TestBotDriver(
        IServiceProvider serviceProvider,
        DictionaryProvider dict,
        MessageSenderProvider sender,
        MessageQueueProvider queue)
        : BotDriver.BotDriver(serviceProvider, [], dict, sender, queue)
    {
        public bool DefaultIsFriend { get; set; }
        public HashSet<long> FriendIds { get; } = [];
        public List<(long MessageId, string EmojiId, bool Set)> EmojiCalls { get; } = [];

        public override Task<bool> IsFriendAsync(long userId, CancellationToken cancellationToken = default) =>
            Task.FromResult(DefaultIsFriend || FriendIds.Contains(userId));

        public override Task<IReadOnlySet<long>> GetFriendIdsAsync(bool forceRefresh = false, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlySet<long>>(FriendIds.ToHashSet());

        public override Task SetMessageEmojiLikeAsync(long messageId, string emojiId = DefaultAckEmojiId, bool set = true, CancellationToken cancellationToken = default)
        {
            EmojiCalls.Add((messageId, emojiId, set));
            return Task.CompletedTask;
        }

        protected override Task RecvMessage() => Task.CompletedTask;
        protected override Task SendMessage() => Task.CompletedTask;
    }

    private sealed class TestManualClock : TimeProvider
    {
        private readonly List<TestTimer> _timers = [];
        private DateTimeOffset _now = DateTimeOffset.UtcNow;

        public override DateTimeOffset GetUtcNow() { lock (_timers) return _now; }

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            var timer = new TestTimer(this, callback, state);
            timer.Change(dueTime, period);
            return timer;
        }

        public void Advance(TimeSpan by)
        {
            List<TestTimer> due;
            lock (_timers)
            {
                _now += by;
                due = _timers.Where(t => t.Due <= _now).OrderBy(t => t.Due).ToList();
            }

            foreach (var timer in due) timer.Fire();
        }

        private sealed class TestTimer(TestManualClock clock, TimerCallback callback, object? state) : ITimer
        {
            public DateTimeOffset Due { get; private set; }

            public bool Change(TimeSpan dueTime, TimeSpan period)
            {
                lock (clock._timers)
                {
                    Due = dueTime == Timeout.InfiniteTimeSpan ? DateTimeOffset.MaxValue : clock._now + dueTime;
                    if (!clock._timers.Contains(this)) clock._timers.Add(this);
                    return true;
                }
            }

            public void Fire()
            {
                lock (clock._timers)
                {
                    if (!clock._timers.Remove(this)) return;
                }

                callback(state);
            }

            public void Dispose() { lock (clock._timers) clock._timers.Remove(this); }
            public ValueTask DisposeAsync() { Dispose(); return ValueTask.CompletedTask; }
        }
    }

    #endregion
}
