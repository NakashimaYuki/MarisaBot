using System.Diagnostics.CodeAnalysis;
using System.Net;
using System.Text.RegularExpressions;
using Marisa.BotDriver.DI.Message;
using Marisa.Database;
using Marisa.Database.Entity.Plugin.Chunithm;
using Marisa.Plugin.Shared.Chunithm;
using Marisa.Plugin.Shared.Chunithm.DataFetcher;
using Marisa.Plugin.Shared.Dialog;
using Marisa.Plugin.Shared.DivingFish;
using Marisa.Plugin.Shared.Lxns;
using Marisa.Plugin.Shared.Util;
using Marisa.Plugin.Shared.Util.Cacheable;
using Marisa.Plugin.Shared.Util.SongDb;

namespace Marisa.Plugin.Chunithm;

[SuppressMessage("ReSharper", "UnusedMember.Local")]
public partial class Chunithm
{
    #region 绑定

    private static readonly string[] BindFetchers =
    [
        "DivingFish",
        "Louis",
        "lxns",
        "RinNET",
        "Aqua",
        "其它基于AllNet/Aqua/Chusan的服务"
    ];

    private static bool IsLxnsOAuthConfigured()
    {
        try
        {
            return !string.IsNullOrWhiteSpace(ConfigurationManager.Configuration.Lxns.Oauth.ClientId);
        }
        catch (MissingConfigurationException)
        {
            return false;
        }
    }

    public static bool TryParseBindServerIndex(string input, out int index)
    {
        var trimmed = input.Trim();
        if (int.TryParse(trimmed, out var parsed) && parsed >= 0 && parsed < BindFetchers.Length)
        {
            index = parsed;
            return true;
        }

        index = trimmed.ToLowerInvariant() switch
        {
            "水鱼" or "divingfish" or "diving-fish" or "df" => 0,
            "louis" or "路易"                               => 1,
            "落雪" or "lxns" or "lx"                        => 2,
            "rinnet" or "rin"                               => 3,
            "aqua"                                          => 4,
            "allnet" or "chusan" or "其它" or "其他"         => 5,
            _                                               => -1
        };

        return index >= 0;
    }

    [MarisaPluginDoc("绑定某个查分器", "可直接跟 `水鱼` / `落雪` 等一步直达")]
    [MarisaPluginCommand("bind", "绑定")]
    [MarisaPluginTrigger(nameof(MarisaPluginTrigger.PlainTextTrigger))]
    private async Task<MarisaPluginTaskState> Bind(Message message, TimeProvider timeProvider, IServiceProvider services)
    {
        var fetchers = BindFetchers;
        var botDriver = services.GetService(typeof(BotDriver.BotDriver)) as BotDriver.BotDriver;
        var senderProvider = services.GetService(typeof(MessageSenderProvider)) as MessageSenderProvider;

        var stat   = 0;
        var server = "";
        string? oauthVerifier = null;
        DivingFishDeviceBindingSession? deviceBinding = null;

        MarisaPluginTaskState DoBind(Message msg, string srv)
        {
            using var realm = BotDbContext.OpenRealm();
            var bind = realm.All<ChunithmBind>().FirstOrDefault(x => x.UId == msg.Sender.Id);
            realm.Write(() =>
            {
                if (bind == null)
                {
                    realm.AddWithAutoId(new ChunithmBind(msg.Sender.Id, srv));
                }
                else
                {
                    bind.ServerName = srv;
                    bind.AccessCode = "";
                }
            });
            return MarisaPluginTaskState.CompletedTask;
        }

        async Task<(bool Delivered, bool ViaPrivateChat, Message TargetContext)> TryDeliverOAuthLinkAsync(
            Message triggerMsg,
            string sensitiveText,
            string providerLabel,
            string directCommand)
        {
            if (triggerMsg.Type != MessageType.GroupMessage)
            {
                triggerMsg.Reply(MessageChain.FromSensitiveText(sensitiveText));
                return (true, false, triggerMsg);
            }

            // P0-3 fail-closed: 群聊严禁裸发 OAuth 外链；仅对已加好友私聊发送，非好友引导群临时会话
            if (botDriver is not null && senderProvider is not null && await botDriver.IsFriendAsync(triggerMsg.Sender.Id))
            {
                await senderProvider.Send(
                    MessageChain.FromSensitiveText(sensitiveText),
                    MessageType.FriendMessage,
                    triggerMsg.Sender.Id,
                    null);
                triggerMsg.Reply($"为保护隐私，{providerLabel}授权链接已通过私聊发送给你，请前往私聊查看并完成绑定。");

                var privateMsg = new Message(new MessageChain(new MessageDataNudge(0, 0)), senderProvider)
                {
                    Type = MessageType.FriendMessage,
                    Sender = triggerMsg.Sender,
                    GroupInfo = null
                };
                return (true, true, privateMsg);
            }

            triggerMsg.Reply(
                $"为防止在群聊中暴露个人授权链接，请点击我的头像发起「群临时会话」（或添加好友后私聊），发送「{directCommand}」完成{providerLabel}绑定。");
            return (false, false, triggerMsg);
        }

        async Task<MarisaPluginTaskState> StartSelectedServerAsync(Message triggerMsg, int idx, bool alreadyInDialog)
        {
            if (idx == 2)
            {
                if (!IsLxnsOAuthConfigured())
                {
                    triggerMsg.Reply("落雪 OAuth 尚未配置，暂时无法绑定落雪查分器，请联系机器人管理员处理。");
                    return MarisaPluginTaskState.CompletedTask;
                }

                // 已有有效 Token → 跳过 OAuth
                try
                {
                    if (await GetDataFetcher("lxns", null).TestOAuthToken(triggerMsg.Sender.Id))
                    {
                        triggerMsg.Reply("Lxns OAuth 绑定成功！(已授权，跳过认证)");
                        return DoBind(triggerMsg, fetchers[idx]);
                    }
                }
                catch (Exception e)
                {
                    triggerMsg.Reply($"落雪 OAuth 暂不可用：{UserFriendlyErrorFormatter.Format(e, "chu")}");
                    return MarisaPluginTaskState.CompletedTask;
                }

                // lxns OAuth 流程
                var (verifier, challenge) = LxnsOAuth.GeneratePkcePair();
                var state = Guid.NewGuid().ToString("N")[..8];
                var url = LxnsOAuth.GetAuthorizationUrl(challenge, state);
                var shortUrl = ShortUrlStore.CreateDisplayUrl(url);
                var linkText = $"请打开以下链接授权：\n{shortUrl}\n\n授权成功后复制并发送显示的验证码（形如XXXX-XXXX-XXXX）";

                var (delivered, viaPrivate, targetCtx) = await TryDeliverOAuthLinkAsync(
                    triggerMsg, linkText, "落雪", "chu bind 落雪");
                if (!delivered)
                {
                    return MarisaPluginTaskState.CompletedTask;
                }

                oauthVerifier = verifier;
                stat = 10;

                var oauthKey = (targetCtx.GroupInfo?.Id, targetCtx.Sender.Id);
                if (viaPrivate || !alreadyInDialog)
                {
                    DialogManager.RemoveDialog(oauthKey);
                    DialogManager.TryAddDialog(oauthKey, HandleBindingMessage, this);
                }

                // 10 分钟超时自动清理（校验 handler 引用，避免误杀新会话）
                _ = Task.Delay(TimeSpan.FromMinutes(10), timeProvider).ContinueWith(_ =>
                    DialogManager.RemoveDialog(oauthKey, HandleBindingMessage));

                return viaPrivate || !alreadyInDialog
                    ? MarisaPluginTaskState.CompletedTask
                    : MarisaPluginTaskState.ToBeContinued;
            }

            if (idx == 0 && DivingFishOAuth.IsConfigured)
            {
                try
                {
                    if (await GetDataFetcher("DivingFish", null).TestOAuthToken(triggerMsg.Sender.Id))
                    {
                        triggerMsg.Reply("DivingFish OAuth 绑定成功！（已有有效授权）");
                        return DoBind(triggerMsg, fetchers[idx]);
                    }
                }
                catch (Exception e)
                {
                    triggerMsg.Reply($"水鱼 OAuth 暂不可用：{UserFriendlyErrorFormatter.Format(e, "chu")}");
                    return MarisaPluginTaskState.CompletedTask;
                }

                if (!DivingFishOAuth.CanUseDeviceCode)
                {
                    triggerMsg.Reply("水鱼 OAuth 设备码授权未就绪，请联系机器人管理员检查配置。");
                    return MarisaPluginTaskState.CompletedTask;
                }

                // P0-3 fail-closed: 群聊非好友在发起设备码请求前直接引导群临时会话，避免无谓消耗设备码
                if (triggerMsg.Type == MessageType.GroupMessage &&
                    (botDriver is null || senderProvider is null || !await botDriver.IsFriendAsync(triggerMsg.Sender.Id)))
                {
                    triggerMsg.Reply(
                        "为防止在群聊中暴露个人授权链接，请点击我的头像发起「群临时会话」（或添加好友后私聊），发送「chu bind 水鱼」完成水鱼绑定。");
                    return MarisaPluginTaskState.CompletedTask;
                }

                var device = await DivingFishOAuth.StartDeviceAuthorization(
                    "chunithm",
                    DeviceBindingLabel(triggerMsg.Sender.Id));
                var linkText =
                    $"请打开水鱼授权链接完成绑定（{device.ExpiresIn / 60} 分钟内有效）：\n{device.VerificationUriComplete}\n\n用户码：{device.UserCode}";

                var (delivered, viaPrivate, targetCtx) = await TryDeliverOAuthLinkAsync(
                    triggerMsg, linkText, "水鱼", "chu bind 水鱼");
                if (!delivered)
                {
                    return MarisaPluginTaskState.CompletedTask;
                }

                stat = 30;
                var sessionKey = (targetCtx.GroupInfo?.Id, targetCtx.Sender.Id);
                if (viaPrivate || !alreadyInDialog)
                {
                    DialogManager.RemoveDialog(sessionKey);
                    DialogManager.TryAddDialog(sessionKey, HandleBindingMessage, this);
                }

                deviceBinding = new DivingFishDeviceBindingSession(targetCtx, "chunithm", HandleBindingMessage, timeProvider,
                    qq => GetDataFetcher("DivingFish", null).TestOAuthToken(qq));
                _ = deviceBinding.RunAsync(device);

                return viaPrivate || !alreadyInDialog
                    ? MarisaPluginTaskState.CompletedTask
                    : MarisaPluginTaskState.ToBeContinued;
            }

            if (idx is 0 or 1)
            {
                triggerMsg.Reply("好了");
                return DoBind(triggerMsg, fetchers[idx]);
            }

            if (idx == fetchers.Length - 1)
            {
                triggerMsg.Reply("给出服务器的地址，即你填写在segatools.ini的[dns]中default的值");
                stat = 1;
            }
            else
            {
                server = fetchers[idx];
                triggerMsg.Reply("给出你Aime卡的Access Code，即Aime卡背面的值或你填写在aime.txt中的值");
                stat = 2;
            }

            if (!alreadyInDialog)
            {
                DialogManager.TryAddDialog((triggerMsg.GroupInfo?.Id, triggerMsg.Sender.Id), HandleBindingMessage, this);
                return MarisaPluginTaskState.CompletedTask;
            }

            return MarisaPluginTaskState.ToBeContinued;
        }

        // 支持一步直达：`chu bind 水鱼` / `chu bind 落雪` 等
        var directArg = message.Command.Trim().ToString();
        if (!string.IsNullOrEmpty(directArg))
        {
            if (TryParseBindServerIndex(directArg, out var directIdx))
            {
                return await StartSelectedServerAsync(message, directIdx, alreadyInDialog: false);
            }

            message.Reply("未识别的查分器名称，可选：水鱼 / 落雪 / Louis / RinNET / Aqua，或直接发送「chu bind」查看序号列表。");
            return MarisaPluginTaskState.CompletedTask;
        }

        message.Reply("请选择查分器（序号或名称，如 水鱼 / 落雪）：\n\n" + string.Join('\n', fetchers
            .Select((x, i) => (x, i))
            .Select(x => $"{x.i}. {x.x}"))
        );

        DialogManager.TryAddDialog((message.GroupInfo?.Id, message.Sender.Id), HandleBindingMessage, this);
        return MarisaPluginTaskState.CompletedTask;

        async Task<MarisaPluginTaskState> HandleBindingMessage(Message next)
        {
            switch (stat)
            {
                case 0:
                {
                    if (!TryParseBindServerIndex(next.Command.ToString(), out var idx))
                    {
                        next.Reply("错误的序号，会话已关闭");
                        return MarisaPluginTaskState.CompletedTask;
                    }

                    return await StartSelectedServerAsync(next, idx, alreadyInDialog: true);
                }
                case 1:
                {
                    var host = next.Command.Trim();
                    try
                    {
                        var hostStr = host.ToString();
                        if (Dns.GetHostAddresses(hostStr).Length != 0)
                        {
                            server = hostStr;
                            next.Reply("给出你Aime卡的Access Code，即Aime卡背面的值或你填写在aime.txt中的值");
                            stat = 2;
                            return MarisaPluginTaskState.ToBeContinued;
                        }
                    }
                    catch (ArgumentException) {}

                    next.Reply($"无效的服务器地址{host}，会话已关闭");
                    return MarisaPluginTaskState.CompletedTask;
                }
                case 2:
                {
                    var accessCode = next.Command.Replace("-", "").Trim().ToString();

                    if (accessCode.Length != 20)
                    {
                        next.Reply($"无效的Access Code: {accessCode}，长度应为20");
                        return MarisaPluginTaskState.CompletedTask;
                    }

                    using var realm = BotDbContext.OpenRealm();

                    var bind = realm.All<ChunithmBind>().FirstOrDefault(x => x.UId == next.Sender.Id)
                            ?? new ChunithmBind(next.Sender.Id, server, accessCode);

                    var fetcher = GetDataFetcher(server, accessCode);

                    if (fetcher is not AllNetBasedNetDataFetcher allNetFetcher || !allNetFetcher.Test(accessCode))
                    {
                        next.Reply($"该Access Code尚未在{server}中绑定");
                        return MarisaPluginTaskState.CompletedTask;
                    }

                    realm.Write(() =>
                    {
                        bind.ServerName = server;
                        bind.AccessCode = accessCode;
                        realm.InsertOrUpdateByUid(bind);
                    });

                    next.Reply("好了");

                    return MarisaPluginTaskState.CompletedTask;
                }
                case 10:
                {
                    var codeInput = next.Command.Trim().ToString();
                    if (!Regex.IsMatch(codeInput, @"^[A-Za-z0-9]{4}-[A-Za-z0-9]{4}-[A-Za-z0-9]{4}$"))
                    {
                        next.Reply("验证码格式错误，会话已关闭");
                        return MarisaPluginTaskState.CompletedTask;
                    }
                    try
                    {
                        var token = await LxnsOAuth.ExchangeCode(codeInput, oauthVerifier!);
                        LxnsTokenStore.SaveToken(next.Sender.Id, token.AccessToken, token.RefreshToken,
                            (int)(token.ExpiresAt - DateTime.UtcNow).TotalSeconds);

                        // 授权刚完成也要实测一次：令牌能被玩家接口接受才算绑定成功
                        if (!await GetDataFetcher("lxns", null).TestOAuthToken(next.Sender.Id))
                        {
                            next.Reply("Lxns OAuth 授权已完成，但令牌验证未通过，请重新授权");
                            return MarisaPluginTaskState.CompletedTask;
                        }

                        next.Reply("Lxns OAuth 绑定成功！");
                        return DoBind(next, "lxns");
                    }
                    catch (Exception e)
                    {
                        next.Reply($"绑定失败：{UserFriendlyErrorFormatter.Format(e, "chu")}");
                        return MarisaPluginTaskState.CompletedTask;
                    }
                }
                case 30:
                    return await deviceBinding!.Confirm(next);
            }

            return MarisaPluginTaskState.CompletedTask;
        }
    }

    #endregion

    #region 搜歌

    /// <summary>
    ///     谱面预览
    /// </summary>
    [MarisaPluginDoc("谱面**预览**", "`歌曲名` 或 `歌曲别名` 或 `歌曲id`")]
    [MarisaPluginCommand("preview", "view", "谱面", "预览")]
    private async Task<MarisaPluginTaskState> PreviewSong(Message message)
    {
        var songName     = message.Command.Trim();
        var searchResult = SongDb.SearchSong(songName);

        var song = await SongDb.MultiPageSelectResult(searchResult, message, false, true);
        if (song == null)
        {
            return MarisaPluginTaskState.CompletedTask;
        }

        message.Reply($"哪个？\n\n{string.Join('\n', song.Levels
            .Select((l, i) =>
                $"{i}. [{song.DiffNames[i]}] {l}{(string.IsNullOrEmpty(song.ChartName[i]) ? " 无数据" : "")}"
            ).ToList())
        }");

        var previewStartedAt = DateTime.UtcNow;
        await DialogManager.AddDialogAsync((message.GroupInfo?.Id, message.Sender.Id), next =>
        {
            if (DateTime.UtcNow - previewStartedAt > TimeSpan.FromMinutes(2))
            {
                return Task.FromResult(MarisaPluginTaskState.Canceled);
            }

            var command = next.Command.Trim();

            if (!int.TryParse(command.Span, out var levelIdx) || levelIdx < 0 || levelIdx >= song.Levels.Count)
            {
                next.Reply("错误的选择，请选择前面的编号。会话已关闭");
                return Task.FromResult(MarisaPluginTaskState.Canceled);
            }

            if (string.IsNullOrEmpty(song.ChartName[levelIdx]))
            {
                next.Reply("暂无该难度的数据");
                return Task.FromResult(MarisaPluginTaskState.CompletedTask);
            }

            var chartName = song.ChartName[levelIdx];
            var cacheName = Path.Join(ResourceManager.TempPath, $"Preview-{chartName}.b64");
            var img = new CacheableText(cacheName, () =>
            {
                var ctx = new WebContext();
                ctx.Put("chart", File.ReadAllText(
                    Path.Join(ResourceManager.ResourcePath, "chart", chartName + ".c2s")
                ));
                return WebApi.ChunithmPreview(ctx.Id).Result;
            });

            message.Reply(
                new MessageDataText($"[{song.DiffNames[levelIdx]}] {song.Title}"),
                MessageDataImage.FromBase64(img.Value)
            );

            return Task.FromResult(MarisaPluginTaskState.CompletedTask);
        }, this);

        return MarisaPluginTaskState.CompletedTask;
    }

    #endregion

    #region 汇总 / summary

    [MarisaPluginDoc("获取成绩汇总，支持一行多条件（如 `chu sum 14+ --!sss+`、`chu sum ver verse 术力口 --!aj`）或子命令 base/genre/version/level/op",
        "通用筛选后缀：` --op` ` --aj` ` --fc` ` --ajc` ` --ss` ` --ss+` ` --sss` ` --sss+`，`!` 取反")]
    [MarisaPluginCommand("summary", "sum")]
    private async Task<MarisaPluginTaskState> Summary(Message message)
    {
        var raw = message.Command.Trim().ToString();
        if (string.IsNullOrWhiteSpace(raw))
        {
            message.Reply("用法：chu sum 14+ --!sss+ / chu sum ver verse 术力口 --!aj，或子命令 base / genre / version / level / op");
            return MarisaPluginTaskState.CompletedTask;
        }

        return await ExecuteOneLineSummaryAsync(message, raw);
    }

    private async Task<MarisaPluginTaskState> ExecuteOneLineSummaryAsync(Message message, string rawCommand)
    {
        var player = ResolvePlayer(message);
        var fetcher = player.Fetcher;
        var songList = fetcher.GetSongList();

        if (!TryParseOneLineSummary(rawCommand, songList, out var query, out var error) || query is null)
        {
            message.Reply(error ?? "错误的命令格式");
            return MarisaPluginTaskState.CompletedTask;
        }

        var scores = await fetcher.GetScores(player);
        _ = TrySaveChunithmPlayerSnapshotAsync(player, scores, store: SnapshotStore, timeProvider: Stage3TimeProvider);

        var groupedSong = SelectOneLineSummaryCharts(query, songList, scores);
        if (groupedSong.Count == 0)
        {
            message.Reply("没有符合条件的谱面");
            return MarisaPluginTaskState.CompletedTask;
        }

        var im = await ChunithmDraw.DrawGroupedSong(groupedSong, scores, query.Sort, query.DisplayTitle);
        var sentId = await message.ReplyWithIdAsync(MessageChain.FromImageB64(im));
        if (sentId is { } id)
        {
            CardSnapshotStore.Record(
                message.Location,
                id,
                BuildSummaryCardSnapshot(
                    query.DisplayTitle,
                    groupedSong,
                    scores,
                    player.Qq,
                    ResolvePlayerDisplayName(message, player),
                    Stage3TimeProvider.GetUtcNow()));
        }

        return MarisaPluginTaskState.CompletedTask;
    }

    [MarisaPluginDoc("获取某定数的成绩汇总", "`定数1`-`定数2` 或 `定数`，可加筛选后缀")]
    [MarisaPluginSubCommand(nameof(Summary))]
    [MarisaPluginCommand("base", "b")]
    [MarisaPluginTrigger(typeof(Chunithm), nameof(SummaryBaseTrigger))]
    private async Task<MarisaPluginTaskState> SummaryBase(Message message)
    {
        var rawCmd         = message.Command.Trim().ToString();
        var cmd            = rawCmd;
        var (sort, filter) = ParseSummaryFlags(ref cmd);

        var constants = cmd.Split('-').Select(x =>
        {
            var res = double.TryParse(x.Trim(), out var c);
            return res ? c : -1;
        }).ToList();

        if (constants.Count is > 2 or < 1 || constants.Any(c => c < 1) || constants.Any(c => c > 16))
        {
            if (!string.IsNullOrWhiteSpace(rawCmd) &&
                TryParseOneLineSummary(rawCmd, SongDb.SongList, out _, out _))
            {
                return await ExecuteOneLineSummaryAsync(message, rawCmd);
            }

            message.Reply("错误的命令格式");
            return MarisaPluginTaskState.CompletedTask;
        }

        if (constants.Count == 1)
        {
            constants.Add(constants[0]);
        }

        // 太大的话画图会失败，所以给判断一下
        if (constants[1] - constants[0] > 2)
        {
            message.Reply("过大的跨度，最多是2");
            return MarisaPluginTaskState.CompletedTask;
        }

        var player  = ResolvePlayer(message);
        var fetcher = player.Fetcher;

        var scores = await fetcher.GetScores(player);
        _ = TrySaveChunithmPlayerSnapshotAsync(player, scores, store: SnapshotStore, timeProvider: Stage3TimeProvider);

        var groupedSong = fetcher.GetSongList()
            .Select(song => song.Constants
                .Select((constant, i) => (constant, i, song)))
            .SelectMany(s => s)
            .Where(x => x.constant >= constants[0] && x.constant <= constants[1])
            .FilterCharts(filter, scores)
            .OrderByDescending(x => x.constant)
            .GroupBy(x => x.constant.ToString("F1"))
            .ToList();

        if (filter != ChunithmChartFilter.None && groupedSong.Count == 0)
        {
            message.Reply("没有符合条件的谱面");
            return MarisaPluginTaskState.CompletedTask;
        }

        var range = constants[0] == constants[1] ? $"{constants[0]:F1}" : $"{constants[0]:F1}-{constants[1]:F1}";
        var title = SummaryTitle("base", range, filter);
        var im    = await ChunithmDraw.DrawGroupedSong(groupedSong, scores, sort, title);

        var sentId = await message.ReplyWithIdAsync(MessageChain.FromImageB64(im));
        if (sentId is { } id)
        {
            CardSnapshotStore.Record(
                message.Location,
                id,
                BuildSummaryCardSnapshot(title, groupedSong, scores, player.Qq, ResolvePlayerDisplayName(message, player), Stage3TimeProvider.GetUtcNow()));
        }

        return MarisaPluginTaskState.CompletedTask;
    }

    [MarisaPluginDoc("获取类别的成绩汇总", "`类别`，可加筛选后缀")]
    [MarisaPluginSubCommand(nameof(Summary))]
    [MarisaPluginCommand("genre", "type", "g")]
    [MarisaPluginTrigger(typeof(Chunithm), nameof(SummaryGenreTrigger))]
    private async Task<MarisaPluginTaskState> SummaryGenre(Message message)
    {
        var rawCmd         = message.Command.Trim().ToString();
        var cmd            = rawCmd;
        var (sort, filter) = ParseSummaryFlags(ref cmd);

        var player  = ResolvePlayer(message);
        var fetcher = player.Fetcher;
        var songList = fetcher.GetSongList();
        var genres = songList.Select(song => song.Genre).Distinct().ToArray();
        var genre = genres.FirstOrDefault(p =>
            cmd.Equals(p, StringComparison.OrdinalIgnoreCase));

        if (genre == null)
        {
            if (!string.IsNullOrWhiteSpace(cmd) && TryParseOneLineSummary(rawCmd, songList, out _, out _))
            {
                return await ExecuteOneLineSummaryAsync(message, rawCmd);
            }

            message.Reply("可用的类别有：\n" + string.Join('\n', genres));
            return MarisaPluginTaskState.CompletedTask;
        }

        var scores = await fetcher.GetScores(player);
        _ = TrySaveChunithmPlayerSnapshotAsync(player, scores, store: SnapshotStore, timeProvider: Stage3TimeProvider);

        var groupedSong = songList
            .Where(song => song.Genre == genre)
            .Select(song => song.Constants
                .Select((constant, i) => (constant, i, song)))
            .SelectMany(s => s)
            .Where(data => data.i >= 3 && data.song.Constants[data.i] > 0)
            .FilterCharts(filter, scores)
            .OrderByDescending(x => x.constant)
            .GroupBy(x => x.song.Levels[x.i])
            .ToList();

        if (filter != ChunithmChartFilter.None && groupedSong.Count == 0)
        {
            message.Reply("没有符合条件的谱面");
            return MarisaPluginTaskState.CompletedTask;
        }

        var title = SummaryTitle("genre", genre, filter);
        var im = await ChunithmDraw.DrawGroupedSong(groupedSong, scores, sort, title);

        var sentId = await message.ReplyWithIdAsync(MessageChain.FromImageB64(im));
        if (sentId is { } id)
        {
            CardSnapshotStore.Record(
                message.Location,
                id,
                BuildSummaryCardSnapshot(title, groupedSong, scores, player.Qq, ResolvePlayerDisplayName(message, player), Stage3TimeProvider.GetUtcNow()));
        }

        return MarisaPluginTaskState.CompletedTask;
    }

    [MarisaPluginDoc("获取版本的成绩汇总", "留空交互选择版本，或直接跟版本/类别/筛选条件一行直达（如 `chu sum ver verse 术力口 --!aj`）")]
    [MarisaPluginSubCommand(nameof(Summary))]
    [MarisaPluginCommand("version", "ver", "v")]
    [MarisaPluginTrigger(typeof(Chunithm), nameof(SummaryVersionTrigger))]
    private async Task<MarisaPluginTaskState> SummaryVersion(Message message)
    {
        var rawCmd         = message.Command.Trim().ToString();
        var cmd            = rawCmd;
        var (sort, filter) = ParseSummaryFlags(ref cmd);

        if (!string.IsNullOrWhiteSpace(cmd))
        {
            return await ExecuteOneLineSummaryAsync(message, rawCmd);
        }

        var player  = ResolvePlayer(message);
        var fetcher = player.Fetcher;
        var songList = fetcher.GetSongList();

        var versions = VersionOrderHelper.BuildVersionList(songList, song => song.Version, song => song.Id);

        if (versions.Length == 0)
        {
            message.Reply("暂无可用版本数据");
            return MarisaPluginTaskState.CompletedTask;
        }

        message.Reply("请选择版本（序号）：\n\n" + string.Join('\n', versions
            .Select((version, index) => $"{index}. {version}"))
        );

        var verStartedAt = DateTime.UtcNow;
        await DialogManager.AddDialogAsync((message.GroupInfo?.Id, message.Sender.Id), async next =>
        {
            if (DateTime.UtcNow - verStartedAt > TimeSpan.FromMinutes(2))
            {
                return MarisaPluginTaskState.Canceled;
            }

            var command = next.Command.Trim();

            if (!int.TryParse(command.Span, out var index) || index < 0 || index >= versions.Length)
            {
                next.Reply("错误的序号，会话已关闭");
                return MarisaPluginTaskState.Canceled;
            }

            await ReplyVersionSummary(next, versions[index]);

            return MarisaPluginTaskState.CompletedTask;
        }, this);

        return MarisaPluginTaskState.CompletedTask;

        async Task ReplyVersionSummary(Message replyMessage, string version)
        {
            var scores = await fetcher.GetScores(player);
            _ = TrySaveChunithmPlayerSnapshotAsync(player, scores, store: SnapshotStore, timeProvider: Stage3TimeProvider);

            var groupedSong = songList
                .Where(song => song.Version.Equals(version, StringComparison.OrdinalIgnoreCase))
                .Select(song => song.Constants
                    .Select((constant, i) => (constant, i, song)))
                .SelectMany(s => s)
                .Where(data => data.i >= 3 && data.song.Constants[data.i] > 0)
                .FilterCharts(filter, scores)
                .OrderByDescending(x => x.constant)
                .GroupBy(x => x.song.Levels[x.i])
                .ToList();

            if (filter != ChunithmChartFilter.None && groupedSong.Count == 0)
            {
                replyMessage.Reply("没有符合条件的谱面");
                return;
            }

            var title = SummaryTitle("version", version, filter);
            var im = await ChunithmDraw.DrawGroupedSong(groupedSong, scores, sort, title);

            var sentId = await replyMessage.ReplyWithIdAsync(MessageChain.FromImageB64(im));
            if (sentId is { } id)
            {
                CardSnapshotStore.Record(
                    replyMessage.Location,
                    id,
                    BuildSummaryCardSnapshot(title, groupedSong, scores, player.Qq, ResolvePlayerDisplayName(message, player), Stage3TimeProvider.GetUtcNow()));
            }
        }
    }

    [MarisaPluginDoc("获取某个难度的成绩汇总", "`难度`，可加筛选后缀")]
    [MarisaPluginSubCommand(nameof(Summary))]
    [MarisaPluginCommand("level", "lv")]
    [MarisaPluginTrigger(typeof(Chunithm), nameof(SummaryLevelTrigger))]
    private async Task<MarisaPluginTaskState> SummaryLevel(Message message)
    {
        var rawCmd         = message.Command.Trim().ToString();
        var cmd            = rawCmd;
        var (sort, filter) = ParseSummaryFlags(ref cmd);
        var lv             = cmd;

        if (!LevelRegex().IsMatch(lv))
        {
            if (!string.IsNullOrWhiteSpace(rawCmd) &&
                TryParseOneLineSummary(rawCmd, SongDb.SongList, out _, out _))
            {
                return await ExecuteOneLineSummaryAsync(message, rawCmd);
            }

            message.Reply("错误的命令格式");
            return MarisaPluginTaskState.CompletedTask;
        }

        const int maxLv = 15;
        var       lvNr  = lv.EndsWith('+') ? lv[..^1] : lv;
        if (!int.TryParse(lvNr, out var i) || i is < 1 or > maxLv)
        {
            message.Reply("错误的命令格式");
            return MarisaPluginTaskState.CompletedTask;
        }

        var player  = ResolvePlayer(message);
        var fetcher = player.Fetcher;
        var scores  = await fetcher.GetScores(player);
        _ = TrySaveChunithmPlayerSnapshotAsync(player, scores, store: SnapshotStore, timeProvider: Stage3TimeProvider);

        var groupedSong = fetcher.GetSongList()
            .Select(song => song.Constants
                .Select((constant, i) => (constant, i, song)))
            .SelectMany(s => s)
            .Where(data => data.song.Levels[data.i] == lv)
            .FilterCharts(filter, scores)
            .OrderByDescending(x => x.constant)
            .GroupBy(x => x.constant.ToString("F1"))
            .ToList();

        if (filter != ChunithmChartFilter.None && groupedSong.Count == 0)
        {
            message.Reply("没有符合条件的谱面");
            return MarisaPluginTaskState.CompletedTask;
        }

        var title = SummaryTitle("level", lv, filter);
        var im = await ChunithmDraw.DrawGroupedSong(groupedSong, scores, sort, title);

        var sentId = await message.ReplyWithIdAsync(MessageChain.FromImageB64(im));
        if (sentId is { } id)
        {
            CardSnapshotStore.Record(
                message.Location,
                id,
                BuildSummaryCardSnapshot(title, groupedSong, scores, player.Qq, ResolvePlayerDisplayName(message, player), Stage3TimeProvider.GetUtcNow()));
        }

        return MarisaPluginTaskState.CompletedTask;
    }

    [MarisaPluginDoc("获取OverPower的统计")]
    [MarisaPluginSubCommand(nameof(Summary))]
    [MarisaPluginCommand("overpower", "op")]
    [MarisaPluginTrigger(typeof(Chunithm), nameof(SummaryOverPowerTrigger))]
    private async Task<MarisaPluginTaskState> SummaryOverPower(Message message)
    {
        var player  = ResolvePlayer(message);
        var fetcher = player.Fetcher;
        var scores  = await fetcher.GetScores(player);
        _ = TrySaveChunithmPlayerSnapshotAsync(player, scores, store: SnapshotStore, timeProvider: Stage3TimeProvider);

        var songs = fetcher.GetSongList()
            .Select(song => song.Constants
                .Select((constant, i) => (constant, i, song)))
            .SelectMany(s => s)
            .Where(x => x.song.DiffNames[x.i] != ChunithmSong.LevelLabel[5])
            .ToList();

        var ctx = new WebContext();
        ctx.Put("OverPowerScores", scores);
        ctx.Put("OverPowerSongs", songs);

        var img = await WebApi.ChunithmOverPowerAll(ctx.Id);
        var sentId = await message.ReplyWithIdAsync(MessageChain.FromImageB64(img));
        if (sentId is { } id)
        {
            CardSnapshotStore.Record(
                message.Location,
                id,
                BuildOpCardSnapshot("全曲总览", songs, scores, player.Qq, ResolvePlayerDisplayName(message, player), Stage3TimeProvider.GetUtcNow()));
        }

        return MarisaPluginTaskState.CompletedTask;
    }

    #endregion

    #region ChuOp

    private static double LevelToNumber(string level)
    {
        if (level.EndsWith('+')) return double.Parse(level.TrimEnd('+')) + 0.5;
        return double.Parse(level);
    }

    [MarisaPluginDoc("获取OverPower统计，子命令: howto / base / genre / level / version / border")]
    [MarisaPluginCommand("op")]
    private static async Task<MarisaPluginTaskState> ChuOp(Message message)
    {
        message.Reply("子命令: howto / base / genre / level / version / border");
        return await Task.FromResult(MarisaPluginTaskState.CompletedTask);
    }

    [MarisaPluginDoc("分析当前 OverPower 距离下一底板（银/金/白金/彩/彩·极）的推进计划", "`查分器的账号名` 或 `@某人` 或 `留空`")]
    [MarisaPluginSubCommand(nameof(ChuOp))]
    [MarisaPluginCommand("howto", "推进", "底板")]
    [MarisaPluginTrigger(typeof(Chunithm), nameof(ChuOpHowToTrigger))]
    private async Task<MarisaPluginTaskState> ChuOpHowTo(Message message)
    {
        var player = ResolvePlayer(message, allowUsername: true);
        var fetcher = player.Fetcher;

        var rating = await fetcher.GetRating(player);
        rating.IsB50 = true;
        var scores = await fetcher.GetScores(player);
        var currentRating = rating.Rating;

        if (player.Username is null && player.Qq > 0 && scores.Count > 0)
        {
            _ = TrySaveChunithmPlayerSnapshotAsync(player, scores, currentRating, SnapshotStore, Stage3TimeProvider);
        }

        var songs = fetcher.GetSongList();
        var report = ChunithmOpHowTo.Analyze(songs, scores, currentRating);
        var displayName = !string.IsNullOrWhiteSpace(rating.Username)
            ? rating.Username.Trim()
            : ResolvePlayerDisplayName(message, player);
        var effectiveQq = player.Username is null && player.Qq > 0 ? player.Qq : (long?)null;
        var dataSource = !string.IsNullOrWhiteSpace(rating.DataSource)
            ? rating.DataSource
            : InferSourceName(fetcher);

        var img = await ChunithmDraw.DrawOpHowTo(displayName, report, effectiveQq, dataSource);
        var sentId = await message.ReplyWithIdAsync(MessageChain.FromImageB64(img));
        if (sentId is { } id)
        {
            CardSnapshotStore.Record(
                message.Location,
                id,
                BuildOpHowToCardSnapshot(report, effectiveQq, displayName, player.Username, Stage3TimeProvider.GetUtcNow()));
        }

        return MarisaPluginTaskState.CompletedTask;
    }

    [MarisaPluginDoc("获取全曲 OverPower 分数线", "彩虹/白金/金线")]
    [MarisaPluginSubCommand(nameof(ChuOp))]
    [MarisaPluginCommand("border", "分数线")]
    [MarisaPluginTrigger(typeof(Chunithm), nameof(ChuOpBorderTrigger))]
    private static MarisaPluginTaskState ChuOpBorder(Message message)
    {
        var songs = LxnsDataFetcher.GetSharedSongList();

        double maxLevelSum = 0;
        var songCount = 0;

        foreach (var song in songs)
        {
            // 取 BAS/ADV/EXP/MAS/ULT 中的最高定数, 排除 WORLD'S END
            var maxConst = 0d;
            for (var i = 0; i < song.Constants.Count; i++)
            {
                if (song.DiffNames[i] == ChunithmSong.LevelLabel[5]) continue;

                maxConst = Math.Max(maxConst, song.Constants[i]);
            }

            // 排除定数 < 9.0 的数据
            if (maxConst < 9.0) continue;

            maxLevelSum += maxConst;
            songCount++;
        }

        var overPower = maxLevelSum * 5 + songCount * 15;
        var rainbow = Math.Ceiling(overPower * 0.995 * 100) / 100;
        var platinum = Math.Ceiling(overPower * 0.99 * 100) / 100;
        var gold = Math.Ceiling(overPower * 0.975 * 100) / 100;
        var opCeil = Math.Ceiling(overPower * 100) / 100;

        message.Reply(
            $"歌曲数量    : {songCount}\n" +
            $"最大OP      : {opCeil:F2}\n" +
            $"彩虹底板    : {rainbow:F2}\n" +
            $"白金底板    : {platinum:F2}\n" +
            $"黄金底板    : {gold:F2}"
        );

        return MarisaPluginTaskState.CompletedTask;
    }

    [MarisaPluginDoc("获取OverPower统计 (按定数范围)", "`定数1`-`定数2` 如 12.5-13.2，可加 ` --op` 只看 op 对象谱面")]
    [MarisaPluginSubCommand(nameof(ChuOp))]
    [MarisaPluginCommand("base", "b")]
    [MarisaPluginTrigger(typeof(Chunithm), nameof(ChuOpBaseTrigger))]
    private async Task<MarisaPluginTaskState> ChuOpBase(Message message)
    {
        var cmd    = message.Command.Trim().ToString();
        var filter = StripFlag(ref cmd, "--op") ? ChunithmChartFilter.OverPower : ChunithmChartFilter.None;

        if (string.IsNullOrWhiteSpace(cmd))
        {
            message.Reply("请输入定数范围，如 12.5-13.2 或单个定数 15.2");
            return MarisaPluginTaskState.CompletedTask;
        }

        double a, b;
        if (cmd.Contains('-'))
        {
            var parts = cmd.Split('-');
            if (parts.Length != 2 || !double.TryParse(parts[0].Trim(), out a) || !double.TryParse(parts[1].Trim(), out b))
            {
                message.Reply("格式错误，请使用 定数1-定数2，如 12.5-13.2");
                return MarisaPluginTaskState.CompletedTask;
            }
        }
        else if (double.TryParse(cmd.Trim(), out a))
        {
            b = a;
        }
        else
        {
            message.Reply("格式错误，请使用 定数1-定数2 或单个定数");
            return MarisaPluginTaskState.CompletedTask;
        }

        if (a > b) (a, b) = (b, a);

        var player  = ResolvePlayer(message);
        var fetcher = player.Fetcher;
        var scores  = await fetcher.GetScores(player);
        _ = TrySaveChunithmPlayerSnapshotAsync(player, scores);

        var songs = fetcher.GetSongList()
            .Select(song => song.Constants
                .Select((constant, i) => (constant, i, song)))
            .SelectMany(s => s)
            .Where(x => x.constant >= a && x.constant <= b)
            .FilterCharts(filter, scores)
            .ToList();

        if (filter != ChunithmChartFilter.None && songs.Count == 0)
        {
            message.Reply("没有符合条件的谱面");
            return MarisaPluginTaskState.CompletedTask;
        }

        var ctx = new WebContext();
        ctx.Put("OverPowerScores", scores);
        ctx.Put("OverPowerSongs", songs);

        var img = await WebApi.ChunithmOpBase(ctx.Id);
        var sentId = await message.ReplyWithIdAsync(MessageChain.FromImageB64(img));
        if (sentId is { } id)
        {
            var rangeLabel = Math.Abs(a - b) < 1e-6 ? $"定数 {a:F1}" : $"定数 {a:F1}-{b:F1}";
            if (filter != ChunithmChartFilter.None) rangeLabel += " OP对象";
            BotCardSnapshotStore.Default.Record(
                message.Location,
                id,
                BuildOpCardSnapshot(rangeLabel, songs, scores, player.Qq, ResolvePlayerDisplayName(message, player), DateTimeOffset.UtcNow));
        }

        return MarisaPluginTaskState.CompletedTask;
    }

    [MarisaPluginDoc("获取OverPower统计 (按类别分组)")]
    [MarisaPluginSubCommand(nameof(ChuOp))]
    [MarisaPluginCommand("genre", "type", "g")]
    [MarisaPluginTrigger(typeof(Chunithm), nameof(ChuOpGenreTrigger))]
    private async Task<MarisaPluginTaskState> ChuOpGenre(Message message)
    {
        var player  = ResolvePlayer(message);
        var fetcher = player.Fetcher;
        var scores  = await fetcher.GetScores(player);
        _ = TrySaveChunithmPlayerSnapshotAsync(player, scores);

        var songs = fetcher.GetSongList()
            .Select(song => song.Constants
                .Select((constant, i) => (constant, i, song)))
            .SelectMany(s => s)
            .Where(x => x.song.DiffNames[x.i] != ChunithmSong.LevelLabel[5])
            .ToList();

        var ctx = new WebContext();
        ctx.Put("OverPowerScores", scores);
        ctx.Put("OverPowerSongs", songs);

        var img = await WebApi.ChunithmOpGenre(ctx.Id);
        var sentId = await message.ReplyWithIdAsync(MessageChain.FromImageB64(img));
        if (sentId is { } id)
        {
            BotCardSnapshotStore.Default.Record(
                message.Location,
                id,
                BuildOpCardSnapshot("按类别", songs, scores, player.Qq, ResolvePlayerDisplayName(message, player), DateTimeOffset.UtcNow));
        }

        return MarisaPluginTaskState.CompletedTask;
    }

    [MarisaPluginDoc("获取OverPower统计 (按难度范围)", "`难度1`-`难度2` 如 13-14+，可加 ` --op` 只看 op 对象谱面")]
    [MarisaPluginSubCommand(nameof(ChuOp))]
    [MarisaPluginCommand("level", "lv")]
    [MarisaPluginTrigger(typeof(Chunithm), nameof(ChuOpLevelTrigger))]
    private async Task<MarisaPluginTaskState> ChuOpLevel(Message message)
    {
        var cmd    = message.Command.Trim().ToString();
        var filter = StripFlag(ref cmd, "--op") ? ChunithmChartFilter.OverPower : ChunithmChartFilter.None;

        if (string.IsNullOrWhiteSpace(cmd))
        {
            cmd = "10-15+";
        }

        var parts = cmd.Split('-');
        if (parts.Length != 2)
        {
            message.Reply("格式错误，请使用 难度1-难度2，如 13-14+");
            return MarisaPluginTaskState.CompletedTask;
        }

        double a, b;
        try { a = LevelToNumber(parts[0].Trim()); b = LevelToNumber(parts[1].Trim()); }
        catch { message.Reply("格式错误，请使用 难度1-难度2，如 13-14+"); return MarisaPluginTaskState.CompletedTask; }

        if (a > b) (a, b) = (b, a);

        var player  = ResolvePlayer(message);
        var fetcher = player.Fetcher;
        var scores  = await fetcher.GetScores(player);
        _ = TrySaveChunithmPlayerSnapshotAsync(player, scores);

        var songs = fetcher.GetSongList()
            .Select(song => song.Constants
                .Select((constant, i) => (constant, i, song)))
            .SelectMany(s => s)
            .Where(x =>
            {
                if (x.song.DiffNames[x.i] == ChunithmSong.LevelLabel[5]) return false;
                var lv = LevelToNumber(x.song.Levels[x.i]);
                return lv >= a && lv <= b;
            })
            .FilterCharts(filter, scores)
            .ToList();

        if (filter != ChunithmChartFilter.None && songs.Count == 0)
        {
            message.Reply("没有符合条件的谱面");
            return MarisaPluginTaskState.CompletedTask;
        }

        var ctx = new WebContext();
        ctx.Put("OverPowerScores", scores);
        ctx.Put("OverPowerSongs", songs);

        var img = await WebApi.ChunithmOpLevel(ctx.Id);
        var sentId = await message.ReplyWithIdAsync(MessageChain.FromImageB64(img));
        if (sentId is { } id)
        {
            var lvLabel = $"难度 {cmd}";
            if (filter != ChunithmChartFilter.None) lvLabel += " OP对象";
            BotCardSnapshotStore.Default.Record(
                message.Location,
                id,
                BuildOpCardSnapshot(lvLabel, songs, scores, player.Qq, ResolvePlayerDisplayName(message, player), DateTimeOffset.UtcNow));
        }

        return MarisaPluginTaskState.CompletedTask;
    }

    [MarisaPluginDoc("获取OverPower统计 (按版本分组)")]
    [MarisaPluginSubCommand(nameof(ChuOp))]
    [MarisaPluginCommand("version", "ver", "v")]
    [MarisaPluginTrigger(typeof(Chunithm), nameof(ChuOpVersionTrigger))]
    private async Task<MarisaPluginTaskState> ChuOpVersion(Message message)
    {
        var player  = ResolvePlayer(message);
        var fetcher = player.Fetcher;
        var scores  = await fetcher.GetScores(player);
        _ = TrySaveChunithmPlayerSnapshotAsync(player, scores);

        var songs = fetcher.GetSongList()
            .Select(song => song.Constants
                .Select((constant, i) => (constant, i, song)))
            .SelectMany(s => s)
            .Where(x => x.song.DiffNames[x.i] != ChunithmSong.LevelLabel[5])
            .ToList();

        var ctx = new WebContext();
        ctx.Put("OverPowerScores", scores);
        ctx.Put("OverPowerSongs", songs);

        var img = await WebApi.ChunithmOpVersion(ctx.Id);
        var sentId = await message.ReplyWithIdAsync(MessageChain.FromImageB64(img));
        if (sentId is { } id)
        {
            BotCardSnapshotStore.Default.Record(
                message.Location,
                id,
                BuildOpCardSnapshot("按版本", songs, scores, player.Qq, ResolvePlayerDisplayName(message, player), DateTimeOffset.UtcNow));
        }

        return MarisaPluginTaskState.CompletedTask;
    }

    #endregion

    #region 查分

    /// <summary>
    ///     b30
    /// </summary>
    [MarisaPluginDoc("查询 b30", "`查分器的账号名` 或 `@某人` 或 `留空`")]
    [MarisaPluginCommand("b30", "查分")]
    private async Task<MarisaPluginTaskState> B30(Message message)
    {
        var (ret, player, rating) = await GetRatingImgWithMetaAsync(message);

        var sentId = await message.ReplyWithIdAsync(ret);
        if (sentId is { } id)
        {
            CardSnapshotStore.Record(
                message.Location,
                id,
                BuildB50CardSnapshot(rating, player.Qq, player.Username, Stage3TimeProvider.GetUtcNow()));
        }

        return MarisaPluginTaskState.CompletedTask;
    }

    [MarisaPluginDoc("b30的汇总情况，具体的试一试命令就知道了（懒）")]
    [MarisaPluginSubCommand(nameof(B30))]
    [MarisaPluginCommand("sum")]
    private async Task<MarisaPluginTaskState> B30Sum(Message message)
    {
        var rating = await GetRating(message);

        var bSum = rating.Records.Best.Sum(x => x.Rating) * 100;

        message.Reply($"{rating.Username} ({rating.Rating})\n\n推分剩余: 0.{30 - bSum % 30:00}");

        return MarisaPluginTaskState.CompletedTask;
    }

    /// <summary>
    ///     b50
    /// </summary>
    [MarisaPluginDoc("查询 b50", "`查分器的账号名` 或 `@某人` 或 `留空`")]
    [MarisaPluginCommand("b50")]
    private async Task<MarisaPluginTaskState> B50(Message message)
    {
        var (ret, player, rating) = await GetRatingImgWithMetaAsync(message, true);

        var sentId = await message.ReplyWithIdAsync(ret);
        if (sentId is { } id)
        {
            CardSnapshotStore.Record(
                message.Location,
                id,
                BuildB50CardSnapshot(rating, player.Qq, player.Username, Stage3TimeProvider.GetUtcNow()));
        }

        return MarisaPluginTaskState.CompletedTask;
    }

    [MarisaPluginDoc("b50的汇总情况，具体的试一试命令就知道了（懒）")]
    [MarisaPluginSubCommand(nameof(B50))]
    [MarisaPluginCommand("sum")]
    private async Task<MarisaPluginTaskState> B50Sum(Message message)
    {
        var rating = await GetRating(message, true);

        var bSum = rating.Records.Best.Sum(x => x.Rating) * 100;
        var rSum = rating.Records.Recent.Sum(x => x.Rating) * 100;

        message.Reply($"{rating.Username} ({rating.Rating})\nOld : {rating.B30}\nNew: {rating.R20}\n\n" +
                      $"推分剩余: 0.{50 - (bSum + rSum) % 50:00}\nOld 推分剩余: 0.{30 - bSum % 30:00}\nNew 推分剩余: 0.{20 - rSum % 20:00}");

        return MarisaPluginTaskState.CompletedTask;
    }

    [MarisaPluginDoc("只统计 ALL JUSTICE（含 AJC）的 b50", "`查分器的账号名` 或 `@某人` 或 `留空`")]
    [MarisaPluginCommand("aj50")]
    private Task<MarisaPluginTaskState> Aj50(Message message) =>
        FilteredBest(message, "AJ b50", score => score.IsAllJustice, true);

    [MarisaPluginDoc("只统计 ALL JUSTICE（含 AJC）的 b30", "`查分器的账号名` 或 `@某人` 或 `留空`")]
    [MarisaPluginCommand("aj30")]
    private Task<MarisaPluginTaskState> Aj30(Message message) =>
        FilteredBest(message, "AJ b30", score => score.IsAllJustice, false);

    [MarisaPluginDoc("只统计 AJC（1010000）的 b50", "`查分器的账号名` 或 `@某人` 或 `留空`")]
    [MarisaPluginCommand("ajc50")]
    private Task<MarisaPluginTaskState> Ajc50(Message message) =>
        FilteredBest(message, "AJC b50", score => score.IsAllJusticeCritical, true);

    [MarisaPluginDoc("只统计 AJC（1010000）的 b30", "`查分器的账号名` 或 `@某人` 或 `留空`")]
    [MarisaPluginCommand("ajc30")]
    private Task<MarisaPluginTaskState> Ajc30(Message message) =>
        FilteredBest(message, "AJC b30", score => score.IsAllJusticeCritical, false);

    [MarisaPluginDoc("按评级/灯/难度/定数/版本/类别自由筛选 b50 或 b30", "如 `sss+ b50`、`ult 14+ b50`、`aj b50`、`verse b50`")]
    [MarisaPluginTrigger(typeof(Chunithm), nameof(FreeFilteredBestTrigger))]
    private async Task<MarisaPluginTaskState> FreeFilteredBest(Message message)
    {
        if (!TryParseFreeFilteredBest(message.Command, SongDb.SongList, out var query) || query is null)
        {
            return MarisaPluginTaskState.NoResponse;
        }

        var playerMsg = query.TargetUsername is not null
            ? message with { Command = query.TargetUsername.AsMemory() }
            : message with { Command = ReadOnlyMemory<char>.Empty };
        var player = ResolvePlayer(playerMsg, allowUsername: query.TargetUsername is not null);
        var catalog = player.Fetcher.GetSongList();

        // 若 fetcher 歌单包含更多在线曲目，重新解析范围以确保新版本/曲目完全覆盖
        if (TryParseFreeFilteredBest(message.Command, catalog, out var catalogQuery) && catalogQuery is not null)
        {
            query = catalogQuery;
        }

        var predicate = BuildFreeFilteredBestPredicate(query, catalog);

        Func<IReadOnlyList<ChunithmSong>, HashSet<string>, bool>? shouldMergeSingleSide = null;
        if (query.IsB50 && query.Scope is not null)
        {
            var effectiveScope = query.HasExplicitDifficulty
                ? query.Scope
                : query.Scope with { LevelIndexes = [0, 1, 2, 3, 4] };
            shouldMergeSingleSide = (songs, newest) =>
            {
                var scopedSongs = ChunithmVersusScope.SelectCharts(effectiveScope, songs)
                    .Select(c => c.Song)
                    .DistinctBy(s => s.Id)
                    .ToList();
                if (scopedSongs.Count == 0) return false;
                var hasNew = scopedSongs.Any(s => newest.Contains(DataFetcher.NormalizeVersion(s.Version)));
                var hasOld = scopedSongs.Any(s => !newest.Contains(DataFetcher.NormalizeVersion(s.Version)));
                return hasNew ^ hasOld;
            };
        }

        return await FilteredBestInternalAsync(message, player, query.DisplayLabel, predicate, query.IsB50, shouldMergeSingleSide);
    }

    /// <summary>
    ///     b30/b50 的筛选版：筛出满足条件的谱面再取前 N，走同一套成绩图。
    /// </summary>
    private Task<MarisaPluginTaskState> FilteredBest(
        Message message,
        string label,
        Func<ChunithmScore, bool> predicate,
        bool b50
    )
    {
        var player = ResolvePlayer(message, allowUsername: true);
        return FilteredBestInternalAsync(message, player, label, predicate, b50, shouldMergeSingleSide: null);
    }

    private async Task<MarisaPluginTaskState> FilteredBestInternalAsync(
        Message message,
        ResolvedPlayer player,
        string label,
        Func<ChunithmScore, bool> predicate,
        bool b50,
        Func<IReadOnlyList<ChunithmSong>, HashSet<string>, bool>? shouldMergeSingleSide)
    {
        var (rating, opSummary, merged) = await GetFilteredBestWithMetaAsync(player, predicate, b50, shouldMergeSingleSide);

        var count = rating.Records.Best.Length + rating.Records.Recent.Length;
        if (count == 0)
        {
            message.Reply($"没有符合条件的成绩（{label}）。");
            return MarisaPluginTaskState.CompletedTask;
        }

        rating.Title = $"{label} · {count} 首";
        var effectiveQq = player.Username is null && player.Qq > 0 ? player.Qq : (long?)null;

        var img = await ChunithmDraw.DrawBestScores(
            rating,
            b50,
            qq: effectiveQq,
            opSummary: opSummary,
            filteredTitle: rating.Title,
            merged: merged);

        var sentId = await message.ReplyWithIdAsync(MessageChain.FromImageB64(img));
        if (sentId is { } id)
        {
            CardSnapshotStore.Record(
                message.Location,
                id,
                BuildB50CardSnapshot(rating, player.Qq, player.Username, Stage3TimeProvider.GetUtcNow()));
        }

        return MarisaPluginTaskState.CompletedTask;
    }

    [MarisaPluginDoc("查询某首歌各个难度的个人成绩", "`歌曲名` 或 `歌曲别名` 或 `歌曲id`")]
    [MarisaPluginCommand("info", "信息")]
    private async Task<MarisaPluginTaskState> SongInfo(Message message)
    {
        var atTarget = GetFirstEffectiveAtTarget(message);
        var (player, error) = ResolveScorePlayer(message, atTarget ?? message.Sender.Id, "chu info");
        if (player is null)
        {
            message.Reply(error!);
            return MarisaPluginTaskState.CompletedTask;
        }

        var song = await SongDb.MultiPageSelectResult(SongDb.SearchSong(message.Command.Trim()), message, false, true);
        if (song is null) return MarisaPluginTaskState.CompletedTask;

        var cnSong = (await LxnsDataFetcher.GetSharedSongListAsync()).FirstOrDefault(x => x.Id == song.Id);
        if (cnSong is null)
        {
            message.Reply($"国服暂未收录「{song.Title}」");
            return MarisaPluginTaskState.CompletedTask;
        }

        var data = await player.Fetcher.GetBattleData(player, [cnSong.Id, ..ChunithmVersusCatalog.WorldsEndCharts([cnSong]).Keys]);
        message.Reply(MessageDataImage.FromBase64(await ChunithmDraw.DrawSongScore(ChunithmSongScore.Build(cnSong, data))));
        return MarisaPluginTaskState.CompletedTask;
    }

    #endregion

    #region 分数线 / 容错率

    /// <summary>
    ///     分数线：输出指定定数的 Rating 与 OverPower 关键节点表（纯文本，无 Markdown）
    /// </summary>
    [MarisaPluginDoc("给出定数对应的 Rating 与 OverPower 关键分数线", "`歌曲定数`（如 14.5）")]
    [MarisaPluginCommand("line", "分数线")]
    private static MarisaPluginTaskState RatingLine(Message message)
    {
        if (ChunithmLineCalculator.TryCalculate(message.Command.ToString(), out var table) && table is not null)
        {
            message.Reply(table.FormatReplyText());
            return MarisaPluginTaskState.CompletedTask;
        }

        message.Reply($"参数应为 {ChunithmLineCalculator.MinConstant:F1}～{ChunithmLineCalculator.MaxConstant:F1} 之间的定数（例如：chu line 14.5）");
        return MarisaPluginTaskState.CompletedTask;
    }

    [MarisaPluginDoc("计算某首歌曲的容错率", "`歌名`")]
    [MarisaPluginCommand("tolerance", "tol", "容错率")]
    protected async Task<MarisaPluginTaskState> FaultTolerance(Message message)
    {
        var songName     = message.Command.Trim();
        var searchResult = SongDb.SearchSong(songName);

        var song = await SongDb.MultiPageSelectResult(searchResult, message, false, true);
        if (song == null)
        {
            return MarisaPluginTaskState.CompletedTask;
        }

        message.Reply($"序号和预期达成率？\n\n{string.Join('\n', song.Levels
            .Select((l, i) =>
                $"{i}. [{song.DiffNames[i]}] {l}{(song.MaxCombo[i] == 0 ? " 无数据" : "")}"
            ).ToList())
        }");

        var tolStartedAt = DateTime.UtcNow;
        await DialogManager.AddDialogAsync((message.GroupInfo?.Id, message.Sender.Id), next =>
        {
            if (DateTime.UtcNow - tolStartedAt > TimeSpan.FromMinutes(2))
            {
                return Task.FromResult(MarisaPluginTaskState.Canceled);
            }

            var command = next.Command.Trim();

            // 第一位是idx，后面是预期达成率
            if (command.Length == 0 || !int.TryParse(command[..1].Span, out var levelIdx) || levelIdx < 0 || levelIdx >= song.Levels.Count)
            {
                next.Reply("错误的选择，请选择前面的编号。会话已关闭");
                return Task.FromResult(MarisaPluginTaskState.Canceled);
            }
            if (song.MaxCombo[levelIdx] == 0)
            {
                next.Reply("暂无该难度的数据");
                return Task.FromResult(MarisaPluginTaskState.CompletedTask);
            }

            var parseSuccess = int.TryParse(command[1..].Trim().Span, out var achievement);
            if (!parseSuccess)
            {
                next.Reply("错误的达成率格式，会话已关闭");
                return Task.FromResult(MarisaPluginTaskState.CompletedTask);
            }
            if (achievement is > 101_0000 or < 0)
            {
                next.Reply("达成率应在 0 到 1010000 之间哦，会话已关闭");
                return Task.FromResult(MarisaPluginTaskState.CompletedTask);
            }

            var maxCombo  = song.MaxCombo[levelIdx];
            var tolerance = 101_0000 - achievement;
            var noteScore = 101_0000.0m / maxCombo;

            var greenScore = 50.0m / 101 * noteScore;
            var v绿减分       = noteScore - greenScore;
            var v小p减分      = 1.0m / 101 * noteScore;

            var greenCount     = (int)(tolerance / v绿减分);
            var grayCount      = (int)(tolerance / noteScore);
            var greenRemaining = tolerance - greenCount * v绿减分;
            var grayRemaining  = tolerance - grayCount * noteScore;

            next.Reply(
                new MessageDataText($"[{song.Levels[levelIdx]}] {song.Title} => {achievement}\n"),
                new MessageDataText($"至多绿 {greenCount} 个 + {(int)(greenRemaining / v小p减分)} 小\n"),
                new MessageDataText($"至多灰 {grayCount} 个 + {(int)(grayRemaining / v小p减分)} 小\n"),
                new MessageDataText($"每个绿减 {v绿减分:F2}，每个灰减 {noteScore:F2}，每小减 {v小p减分:F2}")
            );

            return Task.FromResult(MarisaPluginTaskState.CompletedTask);
        }, this);

        return MarisaPluginTaskState.CompletedTask;
    }

    [GeneratedRegex(@"^[0-9]+\+?$")]
    private static partial Regex LevelRegex();

    #endregion
}
