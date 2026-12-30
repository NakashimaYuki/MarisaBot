using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Flurl.Http;
using Marisa.Database;
using Marisa.Database.Entity.Plugin.MaiMaiDx;
using Marisa.Plugin.Shared.Dialog;
using Marisa.Plugin.Shared.DivingFish;
using Marisa.Plugin.Shared.Lxns;
using Marisa.Plugin.Shared.MaiMaiDx;
using Marisa.Plugin.Shared.MaiMaiDx.DataFetcher;
using Marisa.Plugin.Shared.Util.Cacheable;
using Marisa.Plugin.Shared.Util.SongDb;
using SixLabors.ImageSharp.PixelFormats;
using ZXing;
using ZXing.Common;

namespace Marisa.Plugin.MaiMaiDx;

[SuppressMessage("ReSharper", "UnusedMember.Local")]
public partial class MaiMaiDx
{

    #region 搜歌

    [MarisaPluginNoDoc]
    [MarisaPluginCommand(true, "nocover")]
    private async Task<MarisaPluginTaskState> NoCover(Message message)
    {
        var noCover = SongDb.SongList.Where(s => s.NoCover);

        await SongDb.MultiPageSelectResult(noCover.ToList(), message);

        return MarisaPluginTaskState.CompletedTask;
    }

    #endregion

    #region 绑定

    private static bool TryParseBindServerSelection(string input, bool allowLegacyZero, out int serverIndex)
    {
        var normalized = input.Trim();
        switch (normalized.ToLowerInvariant())
        {
            case "1" or "水鱼" or "水鱼查分器" or "divingfish" or "diving-fish" or "df":
                serverIndex = 0;
                return true;
            case "0" when allowLegacyZero:
                serverIndex = 0;
                return true;
            case "2" or "落雪" or "落雪查分器" or "lxns":
                serverIndex = 1;
                return true;
            default:
                serverIndex = -1;
                return false;
        }
    }

    private static bool IsTolerantDeviceConfirm(string input)
    {
        var normalized = input.Trim().TrimEnd('。', '！', '!', '.', '~', '～', '，', ',');
        return normalized.ToLowerInvariant() is
            "收到" or "好的" or "好了" or "好" or "确认" or "完成" or "已授权" or "已确认" or "ok" or "yes";
    }

    [MarisaPluginDoc("绑定查分器（水鱼/落雪），支持一步直达如「mai bind 水鱼」")]
    [MarisaPluginCommand("bind", "绑定")]
    [MarisaPluginTrigger(nameof(MarisaPluginTrigger.PlainTextTrigger))]
    private async Task<MarisaPluginTaskState> Bind(Message message, TimeProvider timeProvider)
    {
        var servers = new[]
        {
            "DivingFish", "lxns",
        };
        var dialogKey = (message.GroupInfo?.Id, message.Sender.Id);

        var stat = 0;
        string? oauthVerifier = null;
        DivingFishDeviceBindingSession? deviceBinding = null;
        CancellationTokenSource? menuTimeoutCts = null;
        var menuStartedAt = timeProvider.GetUtcNow();

        var directArg = message.Command.Trim().ToString();
        if (directArg.Length > 0)
        {
            if (!TryParseBindServerSelection(directArg, allowLegacyZero: true, out var directIdx))
            {
                message.Reply("未识别的查分器名称，请发送「mai bind 水鱼」「mai bind 落雪」或直接发送「mai bind」查看选项。");
                return MarisaPluginTaskState.CompletedTask;
            }

            await StartServerBindingAsync(message, directIdx, registerDialog: true);
            return MarisaPluginTaskState.CompletedTask;
        }

        message.Reply(
            "请选择查分器（回复序号或名称，或直接发送「mai bind 水鱼 / 落雪」）：\n\n" +
            "1. 水鱼查分器（DivingFish）\n" +
            "2. 落雪查分器（Lxns）");

        if (DialogManager.TryAddDialog(dialogKey, HandleBindingMessage, this))
        {
            menuTimeoutCts = new CancellationTokenSource();
            var menuToken = menuTimeoutCts.Token;
            _ = Task.Delay(TimeSpan.FromMinutes(2), timeProvider, menuToken).ContinueWith(_ =>
            {
                if (stat == 0) DialogManager.RemoveDialog(dialogKey, HandleBindingMessage);
            }, CancellationToken.None, TaskContinuationOptions.OnlyOnRanToCompletion, TaskScheduler.Default);
        }

        return MarisaPluginTaskState.CompletedTask;

        void CancelMenuTimeout()
        {
            if (menuTimeoutCts is null) return;
            try
            {
                menuTimeoutCts.Cancel();
            }
            finally
            {
                menuTimeoutCts.Dispose();
                menuTimeoutCts = null;
            }
        }

        MarisaPluginTaskState DoBind(Message msg, string srv)
        {
            using var realm = BotDbContext.OpenRealm();
            var tr = realm.BeginWrite();

            var bind = realm.All<MaiMaiDxBind>().FirstOrDefault(x => x.UId == msg.Sender.Id);
            if (bind == null)
                realm.AddWithAutoId(new MaiMaiDxBind(msg.Sender.Id, 0) { ServerName = srv });
            else
                bind.ServerName = srv;

            tr.Commit();
            return MarisaPluginTaskState.CompletedTask;
        }

        async Task<MarisaPluginTaskState> StartServerBindingAsync(Message replyTarget, int idx, bool registerDialog)
        {
            if (idx == 0 && DivingFishOAuth.IsConfigured)
            {
                try
                {
                    if (await GetDataFetcher(DataFetcherType.DivingFish).TestOAuthToken(replyTarget.Sender.Id))
                    {
                        replyTarget.Reply("水鱼（DivingFish）OAuth 绑定成功！（已有有效授权）");
                        return DoBind(replyTarget, servers[idx]);
                    }
                }
                catch (Exception e)
                {
                    replyTarget.Reply($"水鱼 OAuth 暂不可用：{UserFriendlyErrorFormatter.Format(e, "mai")}");
                    return MarisaPluginTaskState.CompletedTask;
                }

                if (DivingFishOAuth.CanUseDeviceCode)
                {
                    var device = await DivingFishOAuth.StartDeviceAuthorization(
                        "maimai",
                        DeviceBindingLabel(replyTarget.Sender.Id));
                    var sensitiveLink =
                        $"请打开水鱼授权链接完成绑定（{device.ExpiresIn / 60} 分钟内有效）：\n{device.VerificationUriComplete}\n\n用户码：{device.UserCode}";

                    replyTarget.Reply(MessageChain.FromSensitiveText(sensitiveLink));
                    stat = 30;
                    if (registerDialog)
                    {
                        DialogManager.RemoveDialog(dialogKey);
                        DialogManager.TryAddDialog(dialogKey, HandleBindingMessage, this);
                    }

                    deviceBinding = new DivingFishDeviceBindingSession(replyTarget, "maimai", HandleBindingMessage, timeProvider,
                        qq => GetDataFetcher(DataFetcherType.DivingFish).TestOAuthToken(qq));
                    _ = deviceBinding.RunAsync(device);
                    return MarisaPluginTaskState.ToBeContinued;
                }
            }

            if (idx == 1 && !string.IsNullOrWhiteSpace(ConfigurationManager.Configuration.Lxns.Oauth.ClientId))
            {
                // 已有有效 Token → 跳过 OAuth
                try
                {
                    if (await GetDataFetcher(DataFetcherType.Lxns).TestOAuthToken(replyTarget.Sender.Id))
                    {
                        replyTarget.Reply("落雪（Lxns）OAuth 绑定成功！（已有有效授权，跳过认证）");
                        return DoBind(replyTarget, servers[idx]);
                    }
                }
                catch (Exception e)
                {
                    replyTarget.Reply($"落雪 OAuth 暂不可用：{UserFriendlyErrorFormatter.Format(e, "mai")}");
                    return MarisaPluginTaskState.CompletedTask;
                }

                // lxns OAuth 流程：只做 token 获取，绑定写入通过状态机 fall through
                var (verifier, challenge) = LxnsOAuth.GeneratePkcePair();
                var state = Guid.NewGuid().ToString("N")[..8];
                var url = LxnsOAuth.GetAuthorizationUrl(challenge, state);
                var shortUrl = ShortUrlStore.CreateDisplayUrl(url);
                var sensitiveLink =
                    $"请打开以下落雪授权链接完成绑定：\n{shortUrl}\n\n授权成功后复制并发送显示的验证码（形如 XXXX-XXXX-XXXX）";

                replyTarget.Reply(MessageChain.FromSensitiveText(sensitiveLink));
                oauthVerifier = verifier;
                stat = 10;
                if (registerDialog)
                {
                    DialogManager.RemoveDialog(dialogKey);
                    DialogManager.TryAddDialog(dialogKey, HandleBindingMessage, this);
                }

                // 10 分钟超时仅清理当前会话 handler，避免误杀用户之后开启的新会话
                _ = Task.Delay(TimeSpan.FromMinutes(10), timeProvider).ContinueWith(_ =>
                    DialogManager.RemoveDialog(dialogKey, HandleBindingMessage), TaskScheduler.Default);

                return MarisaPluginTaskState.ToBeContinued;
            }

            // 非 OAuth 绑定：统一经由 DoBind 写入
            replyTarget.Reply("绑定成功！");
            return DoBind(replyTarget, servers[idx]);
        }

        async Task<MarisaPluginTaskState> HandleBindingMessage(Message next)
        {
            switch (stat)
            {
                case 0:
                {
                    CancelMenuTimeout();

                    if (timeProvider.GetUtcNow() - menuStartedAt > TimeSpan.FromMinutes(2))
                    {
                        return MarisaPluginTaskState.Canceled;
                    }

                    if (!TryParseBindServerSelection(next.Command.ToString(), allowLegacyZero: true, out var idx))
                    {
                        next.Reply("错误的序号或名称，会话已关闭。可发送「mai bind 水鱼」或「mai bind 落雪」重新绑定。");
                        return MarisaPluginTaskState.CompletedTask;
                    }

                    return await StartServerBindingAsync(next, idx, registerDialog: false);
                }
                case 10:
                {
                    var codeInput = next.Command.Trim().ToString();
                    if (!Regex.IsMatch(codeInput, "^[A-Za-z0-9]{4}-[A-Za-z0-9]{4}-[A-Za-z0-9]{4}$"))
                    {
                        next.Reply("验证码格式错误（应形如 XXXX-XXXX-XXXX），会话已关闭。可发送「mai bind 落雪」重试。");
                        return MarisaPluginTaskState.CompletedTask;
                    }

                    try
                    {
                        var token = await LxnsOAuth.ExchangeCode(codeInput, oauthVerifier!);
                        LxnsTokenStore.SaveToken(next.Sender.Id, token.AccessToken, token.RefreshToken,
                            (int)(token.ExpiresAt - DateTime.UtcNow).TotalSeconds);

                        // 授权刚完成也要实测一次：令牌能被玩家接口接受才算绑定成功
                        if (!await GetDataFetcher(DataFetcherType.Lxns).TestOAuthToken(next.Sender.Id))
                        {
                            next.Reply("落雪 OAuth 授权已完成，但令牌验证未通过，请发送「mai bind 落雪」重新授权。");
                            return MarisaPluginTaskState.CompletedTask;
                        }

                        next.Reply("落雪（Lxns）OAuth 绑定成功！");
                        return DoBind(next, "lxns");
                    }
                    catch (Exception e)
                    {
                        next.Reply($"落雪绑定失败：{UserFriendlyErrorFormatter.Format(e, "mai")}");
                        return MarisaPluginTaskState.CompletedTask;
                    }
                }
                case 30:
                {
                    var confirmMessage = IsTolerantDeviceConfirm(next.Command.ToString())
                        ? next with { Command = "收到".AsMemory() }
                        : next;
                    return await deviceBinding!.Confirm(confirmMessage);
                }
            }

            return MarisaPluginTaskState.CompletedTask;
        }
    }

    #endregion

    #region 推分同步（导）

    private static readonly Regex SyncTokenArg = new(
        @"(?<=^|\s)(?<key>落雪|水鱼|lxns|diving-fish|divingfish|df)[:：\s]+(?<val>\S+)",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    /// <summary>正在后台同步的用户集合，防止同一用户并发发起多个 MSH 任务。</summary>
    private static readonly ConcurrentDictionary<long, byte> Syncing = new();

    private static readonly Regex MaiQrCode = new(@"^SGWCMAID\d{12}[0-9A-Fa-f]{64}$", RegexOptions.Compiled);

    /// <summary>按 QQ 缓存的 MSH 登录凭据，只保存在内存中。</summary>
    private static readonly ConcurrentDictionary<long, string> MshJwt = new();

    [MarisaPluginDoc("把成绩导到查分器(水鱼/落雪)，可附二维码直接从机台取分")]
    [MarisaPluginCommand("传分", "导", "sync")]
    [MarisaPluginTrigger(typeof(MaiMaiDx), nameof(SyncTrigger), MessageType.GroupMessage | MessageType.FriendMessage | MessageType.TempMessage)]
    private async Task<MarisaPluginTaskState> Sync(Message message)
    {
        const string usageText =
            "用法：\n" +
            "mai 导 —— 同步成绩到查分器（首次使用会引导设置）\n" +
            "mai 导 + 二维码图片或二维码内容 —— 从机台取分并同步（首次使用需先用一张二维码登录）\n" +
            "mai 导 重导 —— 把 MSH 中的成绩重新导出到查分器\n" +
            "mai 导 <好友码> —— 绑定/换绑好友码\n" +
            "mai 导 落雪 xxx 水鱼 yyy —— 设置查分器导入令牌（可只填其中一个）\n" +
            "令牌获取方法：\n\n" +
            "水鱼：首页-编辑个人资料-成绩导入Token\n\n" +
            "落雪：账号详情-个人API密钥\n\n" +
            "建议发送令牌后立即「撤回」消息。";

        RegisterActiveInstance();
        CurrentSyncPlugin.Value = this;

        var arg   = message.Command.Trim().ToString();
        var image = message.MessageChain!.Messages.OfType<MessageDataImage>().FirstOrDefault();
        if (MaiQrCode.IsMatch(arg) || (image != null && arg.Length == 0))
        {
            RunInBackground(message, () => RunQrSync(message, arg, image));
            return MarisaPluginTaskState.CompletedTask;
        }

        var qq = message.Sender.Id;

        var (fcArg, lxns, df, junk) = ParseSyncArgs(message.Command.ToString());
        if (junk != null)
        {
            // 解析失败的原文不回显：其中可能包含真实令牌，而 bot 发出的消息用户无法撤回
            message.Reply($"有解析失败的参数（请确认令牌前后有空格分隔）。\n{usageText}");
            return MarisaPluginTaskState.CompletedTask;
        }

        var newTokens = lxns == null && df == null ? ((string? Lxns, string? DivingFish)?)null : (lxns, df);

        // 同步任务可能持续数分钟，期间拒绝新的指令；携带令牌的指令需明确告知未提交，避免用户误以为设置已生效
        if (Syncing.ContainsKey(qq))
        {
            message.Reply(newTokens == null
                ? "已有一个传分任务在进行中，请在该任务结束后再次发送指令。"
                : "已有一个传分任务在进行中，请在该任务结束后再次发送带令牌的指令。");
            return MarisaPluginTaskState.CompletedTask;
        }

        // 已登录 MSH 时直接存令牌并导出现有成绩，不再走 NET 好友流程
        if (fcArg == null && newTokens is { } tokens && TryGetMshJwt(qq, out var jwt))
        {
            RunInBackground(message, async () =>
            {
                var msh = new MaiScoreHubClient();
                AckSyncStarted(message);
                if (!string.IsNullOrWhiteSpace(tokens.Lxns)) await msh.SetTokenAsync(jwt, "lxns", tokens.Lxns);
                if (!string.IsNullOrWhiteSpace(tokens.DivingFish)) await msh.SetTokenAsync(jwt, "diving-fish", tokens.DivingFish);
                await ReplyAfterExportAsync(message, msh, jwt, qq);
            });
            return MarisaPluginTaskState.CompletedTask;
        }

        string? friendCode;
        using (var realm = BotDbContext.OpenRealm())
        {
            friendCode = realm.All<MaiMaiDxBind>().FirstOrDefault(x => x.UId == qq)?.FriendCode;
        }

        // 消息中携带好友码：执行绑定/换绑
        if (fcArg != null)
        {
            PersistFriendCode(qq, fcArg);
            friendCode = fcArg;
        }

        if (!string.IsNullOrWhiteSpace(friendCode))
        {
            StartSync(message, friendCode, newTokens);
            return MarisaPluginTaskState.CompletedTask;
        }

        // 首次使用：通过对话引导完成设置，先收集好友码，必要时再收集令牌。
        // 实现为单个对话的状态机（ToBeContinued 表示继续当前对话）。注意不能在对话 handler 内
        // 对同一 key 再次调用 AddDialogAsync：它会自旋等待 key 释放，而 key 要到 handler 返回
        // 之后才会释放，二者互相等待形成死锁。
        message.Reply(newTokens == null
            ? "「首次传分设置」先发送你的 maimai DX 好友码（NET-好友-你的好友号码，15 位数字）。\n" +
              "发送请求后会有bot账号在NET里加好友，同意后自动传分到水鱼/落雪。"
            : "令牌解析成功，还需要好友码：请发送你的 maimai DX 好友码（NET-好友-你的好友号码，15 位数字）。");

        var pendingTokens = newTokens;
        var startedAt = DateTime.UtcNow;
        string? fc = null;
        await DialogManager.AddDialogAsync((message.GroupInfo?.Id, qq), next =>
        {
            // 闲置超过 10 分钟的引导对话视为已放弃，避免长期驻留——否则用户日后偶然发送的
            // 一串数字会被误认为好友码。返回 Canceled 会移除对话，并把该消息正常转交其它插件处理
            if (DateTime.UtcNow - startedAt > TimeSpan.FromMinutes(10))
            {
                return Task.FromResult(MarisaPluginTaskState.Canceled);
            }

            var input = next.Command.Trim().ToString();

            // 第一步：收集好友码
            if (fc == null)
            {
                if (input.Length != 15 || !input.All(char.IsAsciiDigit))
                {
                    next.Reply("好友码应为 15 位数字，解析失败，已退出设置。可重新发送「mai 导」。");
                    return Task.FromResult(MarisaPluginTaskState.Canceled);
                }

                fc = input;
                PersistFriendCode(next.Sender.Id, fc);
                startedAt = DateTime.UtcNow; // 刷新计时：超时语义为「闲置 10 分钟」，而非从对话创建起算

                if (pendingTokens != null)
                {
                    StartSync(next, fc, pendingTokens);
                    return Task.FromResult(MarisaPluginTaskState.CompletedTask);
                }

                next.Reply(
                    "好友码已绑定。接下来请发送查分器的【导入令牌】（不是账号密码），一行一个，可只填其中一个：\n" +
                    "落雪 xxx\n" +
                    "水鱼 yyy\n" +
                    "令牌获取方法：\n\n" +
                    "水鱼：首页-编辑个人资料-成绩导入Token\n\n" +
                    "落雪：账号详情-个人API密钥\n\n" +
                    "建议发送令牌后立即「撤回」消息。如果不需要设置令牌，请发送「跳过」。");
                return Task.FromResult(MarisaPluginTaskState.ToBeContinued);
            }

            // 第二步：收集令牌（或跳过）
            if (input is "跳过" or "skip")
            {
                StartSync(next, fc, null);
                return Task.FromResult(MarisaPluginTaskState.CompletedTask);
            }

            var (fcExtra, lx, d, leftover) = ParseSyncArgs(input);
            if (lx == null && d == null)
            {
                next.Reply("没有解析到令牌（格式：落雪 xxx / 水鱼 yyy），已退出设置。之后可随时发送「mai 导 落雪 xxx 水鱼 yyy」完成设置。");
                return Task.FromResult(MarisaPluginTaskState.Canceled);
            }

            if (leftover != null || fcExtra != null)
            {
                // 部分解析成功（如「水鱼yyy」缺少空格）时整体拒绝，避免用户误以为两个令牌都已设置；
                // 原文不回显，其中可能包含真实令牌
                next.Reply("部分参数解析失败（请确认令牌前后有空格分隔），已退出设置。可重新发送「mai 导 落雪 xxx 水鱼 yyy」。" +
                           (next.GroupInfo != null ? "建议立即「撤回」含有令牌的消息。" : string.Empty));
                return Task.FromResult(MarisaPluginTaskState.Canceled);
            }

            StartSync(next, fc, (lx, d));
            return Task.FromResult(MarisaPluginTaskState.CompletedTask);
        }, this);

        return MarisaPluginTaskState.CompletedTask;

        // 解析「导」命令的参数：15 位纯数字视为好友码，「落雪/水鱼 xxx」视为对应查分器的导入令牌；
        // 无法解析的部分经 Junk 返回，Junk 非空时应回复用法说明，而不是猜测用户意图
        static (string? Fc, string? Lxns, string? Df, string? Junk) ParseSyncArgs(string args)
        {
            string? lxnsTok = null, dfTok = null;

            var rest = SyncTokenArg.Replace(args, m =>
            {
                var val = m.Groups["val"].Value;
                // 令牌值均为 ASCII；匹配到非 ASCII 值（如「落雪 水鱼 yyy」缺少令牌值）时整段视为解析失败
                if (val.Any(c => c > 127)) return m.Value;

                if (m.Groups["key"].Value.ToLowerInvariant() is "落雪" or "lxns") lxnsTok = val;
                else dfTok = val;
                return " ";
            });

            string? fcVal = null;
            var junkWords = new List<string>();
            foreach (var w in rest.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
            {
                if (fcVal == null && w.Length == 15 && w.All(char.IsAsciiDigit)) fcVal = w;
                else junkWords.Add(w);
            }

            return (fcVal, lxnsTok, dfTok, junkWords.Count == 0 ? null : string.Join(' ', junkWords));
        }

        // 仅持久化好友码；令牌不落库，仅经手转交 MSH
        static void PersistFriendCode(long uid, string code)
        {
            using var realm = BotDbContext.OpenRealm();
            var t = realm.BeginWrite();
            var bind = realm.All<MaiMaiDxBind>().FirstOrDefault(x => x.UId == uid);
            if (bind == null)
            {
                // ServerName 不能留空：空串会被 GetDataFetcher 路由到华立 fetcher，而该用户没有
                // AimeId，查询必定失败；新建记录时默认使用水鱼
                realm.AddWithAutoId(new MaiMaiDxBind(uid, 0) { FriendCode = code, ServerName = "DivingFish" });
            }
            else
            {
                bind.FriendCode = code;
            }

            t.Commit();
        }
    }

    private static void AckSyncStarted(Message message)
    {
        message.Reply("少女祈祷中...");
    }

    private static void ClearSyncAckOnFailure(Message message)
    {
    }

    [MarisaPluginDoc("把 MSH 中的成绩重新导出到查分器")]
    [MarisaPluginSubCommand(nameof(Sync))]
    [MarisaPluginCommand(true, "重导")]
    private static MarisaPluginTaskState ReExport(Message message)
    {
        if (!TryGetMshJwt(message.Sender.Id, out var jwt))
        {
            message.Reply("尚未登录 MSH，请发送「mai 导」并附上二维码。");
            return MarisaPluginTaskState.CompletedTask;
        }

        RunInBackground(message, async () =>
        {
            AckSyncStarted(message);
            await ReplyAfterExportAsync(message, new MaiScoreHubClient(), jwt, message.Sender.Id);
        });
        return MarisaPluginTaskState.CompletedTask;
    }

    private static void StartSync(Message message, string friendCode, (string? Lxns, string? DivingFish)? newTokens)
    {
        if (!Syncing.TryAdd(message.Sender.Id, 0))
        {
            message.Reply(newTokens == null
                ? "已有一个传分任务在进行中，请在该任务结束后再次发送指令。"
                : "已有一个传分任务在进行中，请在该任务结束后再次发送带令牌的指令。");
            return;
        }

        Task.Run(async () =>
        {
            try
            {
                await RunSync(message, friendCode, newTokens);
            }
            catch (Exception e)
            {
                ClearSyncAckOnFailure(message);
                message.Reply($"同步失败：{UserFriendlyErrorFormatter.Format(e, "mai")} {RetryHint(newTokens)}");
            }
            finally
            {
                Syncing.TryRemove(message.Sender.Id, out _);
            }
        });
    }

    /// <summary>失败后的重试提示。令牌不落库，携带令牌的同步失败后需要用户重发令牌。</summary>
    private static string RetryHint((string? Lxns, string? DivingFish)? newTokens) => newTokens == null
        ? "重试「mai 导」即可。"
        : "请重新发送「mai 导 落雪/水鱼 xxx」（失败时令牌可能未被保存）。";

    /// <summary>轮询退避：前 1 分钟每 5 秒（保证状态切换灵敏），随后拉长到 10、20 秒，减轻 MSH 单实例负担。</summary>
    private static int PollDelayMs(TimeSpan waited) =>
        waited < TimeSpan.FromMinutes(1) ? 5000 :
        waited < TimeSpan.FromMinutes(3) ? 10000 : 20000;

    /// <summary>跑一次完整同步：登录 → 轮询 → （可选设令牌）→ 推到所有已配置的查分器。</summary>
    private static async Task RunSync(Message message, string friendCode, (string? Lxns, string? DivingFish)? newTokens)
    {
        var msh = new MaiScoreHubClient();

        var retryHint = RetryHint(newTokens);

        AckSyncStarted(message);

        var login = await CreateLoginRequest();
        var announced = false;
        if (login.FriendRequestSent && !string.IsNullOrEmpty(login.BotFriendCode))
        {
            message.Reply($"已发出好友申请（好友码{login.BotFriendCode}），请尽快到 NET 同意");
            announced = true;
        }

        MaiScoreHubClient.LoginStatusResult? status = null;
        var waitStart = DateTime.UtcNow;
        var deadline = login.DeadlineAt?.UtcDateTime.AddMinutes(1) ?? waitStart.AddMinutes(15);
        var pollFailures = 0;
        var sawAcceptance = login.FriendRequestSent;
        var queuedNotified = false;
        while (DateTime.UtcNow < deadline)
        {
            await Task.Delay(PollDelayMs(DateTime.UtcNow - waitStart));

            try
            {
                status = await msh.LoginStatusAsync(login.JobId);
                pollFailures = 0;
            }
            catch (Exception e)
            {
                if (++pollFailures < 6) continue;

                ClearSyncAckOnFailure(message);
                message.Reply($"同步中断：连续多次查询任务状态失败（{UserFriendlyErrorFormatter.Format(e, "mai")}）。稍后{retryHint}");
                return;
            }

            if (status.FriendRequestSent) sawAcceptance = true;

            if (status.Done || !string.IsNullOrEmpty(status.Token)) break;

            if (status.Status is "failed" or "canceled")
            {
                ClearSyncAckOnFailure(message);
                if (status.DeadlineExceeded)
                {
                    message.Reply(sawAcceptance
                        ? $"同步失败：MSH 好友验证任务已超过服务端截止时间，好友申请虽已发出，但未能及时确认好友关系。稍后{retryHint}"
                        : $"同步失败：MSH 未能在服务端截止前发出好友申请（服务排队超时，与你是否同意无关）。稍后{retryHint}");
                }
                else
                {
                    message.Reply($"同步失败：{status.Message ?? status.Status}。{retryHint}");
                }

                return;
            }

            if (!announced && status.Stage == "wait_acceptance" && !string.IsNullOrEmpty(status.BotFriendCode))
            {
                message.Reply($"已发出好友申请（好友码{status.BotFriendCode}），请尽快到 NET 同意");
                announced = true;
            }

            // 老用户（已是好友）不会触发好友申请提示，任务也常卡在 send_request 排队；私聊场景等待超过 30 秒告知已受理，群聊不刷屏
            if (message.Type != MessageType.GroupMessage && !announced && !queuedNotified && DateTime.UtcNow - waitStart > TimeSpan.FromSeconds(30))
            {
                message.Reply("少女祈祷中...");
                queuedNotified = true;
            }
        }

        if (status == null || (!status.Done && string.IsNullOrEmpty(status.Token)))
        {
            ClearSyncAckOnFailure(message);
            message.Reply(sawAcceptance
                ? $"等待超时（可能未及时同意好友申请）。同意后{retryHint}"
                : $"等待超时（服务繁忙，好友申请仍在排队、未能及时处理，与你是否同意无关）。稍后{retryHint}");
            return;
        }

        // JWT 随登录任务完成（好友关系确认）下发；创建登录任务时的 authToken 仅作回退
        var jwt = !string.IsNullOrEmpty(status.Token) ? status.Token! : login.AuthToken;
        if (string.IsNullOrEmpty(jwt))
        {
            ClearSyncAckOnFailure(message);
            message.Reply("登录完成，但未获取到登录凭据（MSH 的 token 下发方式可能已变更）。请向开发者反馈。");
            return;
        }

        SaveMshJwt(message.Sender.Id, jwt);

        // 一拿到 JWT 即把令牌存入 MSH：抓分等待可能超时，提前提交可避免本次令牌白费、被迫重发令牌
        if (newTokens is { } t)
        {
            if (!string.IsNullOrWhiteSpace(t.Lxns)) await msh.SetTokenAsync(jwt, "lxns", t.Lxns!);
            if (!string.IsNullOrWhiteSpace(t.DivingFish)) await msh.SetTokenAsync(jwt, "diving-fish", t.DivingFish!);
            retryHint = "重试「mai 导」即可。"; // 令牌已存入 MSH，后续失败无需再带令牌重发
        }

        // 第二阶段：创建独立的抓分任务并等待完成。登录任务不再包含抓分，把登录任务号作为
        // 好友关系凭证传入可立即开始抓分。抓分阶段单独计时：第一阶段需等待好友申请送达并被
        // 接受，繁忙时可能已耗去大部分时间，共用截止时间会使抓分预算所剩无几
        MaiScoreHubClient.JobStartResult crawl;
        try
        {
            crawl = await msh.CreateUpdateScoreJobAsync(jwt, login.JobId);
        }
        catch (Exception e)
        {
            ClearSyncAckOnFailure(message);
            message.Reply($"同步失败：创建抓分任务未成功（{UserFriendlyErrorFormatter.Format(e, "mai")}）。{retryHint}");
            return;
        }

        var crawlJobId = crawl.JobId;
        deadline = crawl.DeadlineAt?.UtcDateTime.AddMinutes(1) ?? DateTime.UtcNow.AddMinutes(20);
        var crawlStart = DateTime.UtcNow;

        var crawlDone = false;
        while (DateTime.UtcNow < deadline)
        {
            await Task.Delay(PollDelayMs(DateTime.UtcNow - crawlStart));

            MaiScoreHubClient.JobResult job;
            try
            {
                job = await msh.GetJobAsync(jwt, crawlJobId);
                pollFailures = 0;
            }
            catch (Exception e)
            {
                if (++pollFailures < 6) continue;

                ClearSyncAckOnFailure(message);
                message.Reply($"同步中断：连续多次查询任务状态失败（{UserFriendlyErrorFormatter.Format(e, "mai")}）。稍后{retryHint}");
                return;
            }

            if (job.Status == "completed")
            {
                crawlDone = true;
                break;
            }

            if (job.Status is "failed" or "canceled")
            {
                ClearSyncAckOnFailure(message);
                message.Reply(job.DeadlineExceeded
                    ? $"同步失败：MSH 未能在服务端截止前完成成绩抓取，本次任务已结束。稍后{retryHint}"
                    : $"同步失败：{job.Error ?? job.Status}。{retryHint}");
                return;
            }
        }

        if (!crawlDone)
        {
            ClearSyncAckOnFailure(message);
            message.Reply($"等待超时（服务繁忙，成绩抓取未在限定时间内完成）。稍后{retryHint}");
            return;
        }

        await ReplyAfterExportAsync(message, msh, jwt, message.Sender.Id);

        async Task<MaiScoreHubClient.LoginRequestResult> CreateLoginRequest()
        {
            for (var attempt = 1;; attempt++)
            {
                try
                {
                    return await msh.LoginRequestAsync(friendCode);
                }
                catch (MaiScoreHubApiException e) when (e.IsTransientLoginFailure && attempt < 4)
                {
                    await Task.Delay(5000);
                }
            }
        }
    }

    private static void RunInBackground(Message message, Func<Task> sync)
    {
        if (!Syncing.TryAdd(message.Sender.Id, 0))
        {
            message.Reply("已有一个传分任务在进行中，请在该任务结束后再次发送指令。");
            return;
        }

        Task.Run(async () =>
        {
            try
            {
                await sync();
            }
            catch (FlurlHttpException e) when (e.StatusCode == 401)
            {
                ClearSyncAckOnFailure(message);
                RemoveMshJwt(message.Sender.Id);
                message.Reply("MSH 登录已失效，请重新发送指令。");
            }
            catch (Exception e)
            {
                ClearSyncAckOnFailure(message);
                message.Reply($"同步失败：{UserFriendlyErrorFormatter.Format(e, "mai")}");
            }
            finally
            {
                Syncing.TryRemove(message.Sender.Id, out _);
            }
        });
    }

    /// <summary>二维码同步：未登录时二维码只用于登录 MSH；已登录时用二维码创建机台抓分任务，完成后导出到查分器。</summary>
    private static async Task RunQrSync(Message message, string arg, MessageDataImage? image)
    {
        var qq  = message.Sender.Id;
        var msh = new MaiScoreHubClient();
        TryGetMshJwt(qq, out var jwt);

        var qr = image == null ? arg : DecodeQr(await image.Url!.GetBytesAsync());
        if (qr == null)
        {
            message.Reply("未能识别图片中的二维码，请发送清晰的二维码截图。");
            return;
        }

        AckSyncStarted(message);

        if (jwt == null || await CreateJob(jwt) is not { } jobId)
        {
            SaveMshJwt(qq, await QrLogin());
            message.Reply("MSH 登录成功。二维码只能使用一次，请生成新的二维码，再发送「mai 导」并附上二维码以同步成绩。");
            return;
        }

        var start    = DateTime.UtcNow;
        var failures = 0;
        while (DateTime.UtcNow - start < TimeSpan.FromMinutes(10))
        {
            await Task.Delay(PollDelayMs(DateTime.UtcNow - start));

            MaiScoreHubClient.CabinetJobResult job;
            try
            {
                job      = await msh.GetCabinetJobAsync(jwt, jobId);
                failures = 0;
            }
            catch (Exception e)
            {
                if (++failures < 6) continue;

                ClearSyncAckOnFailure(message);
                message.Reply($"同步中断：连续多次查询任务状态失败（{UserFriendlyErrorFormatter.Format(e, "mai")}）。任务完成后可发送「mai 导 重导」导出成绩。");
                return;
            }

            if (job.Status == "completed")
            {
                await ReplyAfterExportAsync(message, msh, jwt, qq);
                return;
            }

            if (job.Status != "failed") continue;

            ClearSyncAckOnFailure(message);
            if (job.ErrorCode == "CABINET_USER_MISMATCH")
            {
                RemoveMshJwt(qq);
                message.Reply($"同步失败：{job.Error}。已退出当前 MSH 账号，请生成新的二维码重新登录。");
            }
            else
            {
                message.Reply($"同步失败：{job.Error ?? "取分任务失败"}。请生成新的二维码后重试。");
            }

            return;
        }

        ClearSyncAckOnFailure(message);
        message.Reply("等待超时（成绩抓取未在限定时间内完成）。任务完成后可发送「mai 导 重导」导出成绩。");
        return;

        async Task<string?> CreateJob(string token)
        {
            try
            {
                return await msh.CreateCabinetScoreJobAsync(token, qr);
            }
            // 登录失效或账号未绑定机台时二维码尚未被使用，改用它登录
            catch (MaiScoreHubApiException e) when (e.StatusCode == 401 || e.ErrorCode == "CABINET_NOT_BOUND")
            {
                return null;
            }
        }

        async Task<string> QrLogin()
        {
            var login = await msh.QrLoginAsync(qr);
            if (login.Token != null) return login.Token;

            var deadline     = DateTime.UtcNow.AddMinutes(5);
            var pollFailures = 0;
            while (DateTime.UtcNow < deadline)
            {
                await Task.Delay(3000);

                MaiScoreHubClient.QrLoginStatusResult status;
                try
                {
                    status       = await msh.QrLoginStatusAsync(login.AttemptId!);
                    pollFailures = 0;
                }
                catch
                {
                    if (++pollFailures < 6) continue;
                    throw;
                }

                if (status.Token != null) return status.Token;
                if (status.Status == "failed") throw new InvalidOperationException(status.Error ?? "MSH 二维码登录失败");
            }

            throw new TimeoutException("MSH 登录等待超时，请生成新的二维码后重试");
        }

        static string? DecodeQr(byte[] bytes)
        {
            using var img = SixLabors.ImageSharp.Image.Load<Rgba32>(bytes);
            var pixels = new byte[img.Width * img.Height * 4];
            img.CopyPixelDataTo(pixels);

            var reader = new BarcodeReaderGeneric
            {
                Options = new DecodingOptions { PossibleFormats = [BarcodeFormat.QR_CODE], TryHarder = true }
            };
            var text = reader.Decode(pixels, img.Width, img.Height, RGBLuminanceSource.BitmapFormat.RGBA32)?.Text;
            return text != null && MaiQrCode.IsMatch(text) ? text : null;
        }
    }

    /// <summary>把 MSH 当前成绩导出到已配置令牌的查分器，返回回执文本；成功后立即失效玩家成绩缓存。</summary>
    private static async Task<string> ExportToProbers(MaiScoreHubClient msh, string jwt, long qq) =>
        (await ExportToProbersCore(msh, jwt, qq)).Receipt;

    private static async Task<(string Receipt, bool AnySucceeded)> ExportToProbersCore(MaiScoreHubClient msh, string jwt, long qq)
    {
        var profile = await msh.GetProfileAsync(jwt);

        var targets = new List<string>();
        if (profile.HasLxns) targets.Add("lxns");
        if (profile.HasDivingFish) targets.Add("diving-fish");

        if (targets.Count == 0)
        {
            return ("成绩已抓取，但尚未配置任何查分器令牌。发送「mai 导 落雪 xxx 水鱼 yyy」完成设置（可只填其中一个，建议发送令牌后立即「撤回」消息）。", false);
        }

        var sb           = new StringBuilder("同步完成：\n");
        var failed       = false;
        var anySucceeded = false;
        foreach (var p in targets)
        {
            var name = p == "lxns" ? "落雪" : "水鱼";
            try
            {
                // 导出为异步任务，ExportAsync 内部轮询至终态后返回该查分器的回执
                var r = await msh.ExportAsync(jwt, p);

                sb.AppendLine(r.Success ? $"{name} ✅ 导入 {r.Exported}/{r.Scores} 条" : $"{name} ❌ {r.Message ?? "失败"}");
                anySucceeded |= r.Success;
                failed |= !r.Success;
            }
            catch (Exception e)
            {
                sb.AppendLine($"{name} ❌ {UserFriendlyErrorFormatter.Format(e, "mai")}");
                failed = true;
            }
        }

        if (anySucceeded && qq > 0)
        {
            MaiMaiPlayerScoreCache.Default.Invalidate(qq);
        }

        if (failed) sb.AppendLine("可稍后发送「mai 导 重导」重新导出。");

        return (sb.ToString().TrimEnd(), anySucceeded);
    }

    private static async Task ReplyAfterExportAsync(Message message, MaiScoreHubClient msh, string jwt, long qq)
    {
        var (receipt, anySucceeded) = await ExportToProbersCore(msh, jwt, qq);
        if (anySucceeded && ResolveActiveSyncInstance() is { } plugin)
        {
            await plugin.SendPostSyncSessionReportAsync(message, qq, receipt);
            return;
        }

        message.Reply(receipt);
    }

    #endregion

    #region 查分

    /// <summary>
    ///     b35
    /// </summary>
    [MarisaPluginDoc("查询 b35，不论新旧版本", "`查分器的账号名` 或 `@某人` 或 `留空`")]
    [MarisaPluginCommand("b35")]
    private async Task<MarisaPluginTaskState> B35(Message message)
    {
        RegisterActiveInstance();
        var player = ResolvePlayer(message, allowUsername: true);
        var (nickname, all) = await player.Fetcher.GetScores(player);

        // b35 不分新旧版本：全部成绩按 rating 排序取前 35 + 之后 15
        var scores = all
            .Where(kv => kv.Key.Id <= 100000)
            .OrderByDescending(kv => kv.Value.Rating).ThenBy(x => x.Key.Id)
            .Select(x => x.Value)
            .ToList();

        var b35 = new DxRating
        {
            Nickname = nickname ?? string.Empty,
            OldScores = scores.Take(DivingFishDataFetcher.OldScoreLimit).ToList(),
            NewScores = scores.Skip(DivingFishDataFetcher.OldScoreLimit).Take(DivingFishDataFetcher.NewScoreLimit).ToList()
        };

        var theme = ThemeStore.GetUserTheme(player.Qq);
        var sentId = await message.ReplyWithIdAsync(await RenderBest(b35, theme));
        RecordBestSnapshot(message, sentId, player, b35, filterTitleOverride: "b35");

        return MarisaPluginTaskState.CompletedTask;
    }

    /// <summary>
    ///     b50
    /// </summary>
    [MarisaPluginDoc("查询 b50", "`查分器的账号名` 或 `@某人` 或 `留空`")]
    [MarisaPluginCommand("best", "b50", "查分")]
    private async Task<MarisaPluginTaskState> B50(Message message)
    {
        RegisterActiveInstance();
        var player = ResolvePlayer(message, allowUsername: true);

        PlayerSnapshotDocument? prevSnapshot = null;
        if (string.IsNullOrWhiteSpace(player.Username) && player.Qq > 0)
        {
            try
            {
                prevSnapshot = await SnapshotStore.TryLoadAsync("maimai", player.Qq);
            }
            catch
            {
                prevSnapshot = null;
            }
        }

        var fetchResult = await FallbackDataFetcher.GetRatingWithFallbackAsync(
            player,
            ResolveFallbackFetcher(player),
            lastKnownRating: prevSnapshot?.Rating);
        var b50 = fetchResult.Value;
        var theme = ThemeStore.GetUserTheme(player.Qq);
        var imgChain = await RenderBest(b50, theme);

        string? footerLine = null;
        if (fetchResult.UsedFallback)
        {
            // Redline: fallback data MUST NOT write PlayerSnapshotStore or trigger diff/Kadai clears.
            footerLine = string.IsNullOrWhiteSpace(fetchResult.FallbackNotice)
                ? null
                : $"⚠ {fetchResult.FallbackNotice}";
        }
        else
        {
            footerLine = await TryBuildB50LightFooterAndSaveSnapshotAsync(
                player,
                b50,
                prevSnapshot,
                fetchResult.ActualSource,
                usedFallback: false);

            if (string.IsNullOrWhiteSpace(player.Username) && player.IsSelf && player.Qq > 0)
            {
                await TryTouchGroupRankNicknameAsync(message, player.Qq, b50.Nickname);
            }
        }

        var replyChain = string.IsNullOrWhiteSpace(footerLine)
            ? imgChain
            : new MessageChain([.. imgChain.Messages, new MessageDataText($"\n{footerLine}")]);

        var sentId = await message.ReplyWithIdAsync(replyChain);
        RecordBestSnapshot(message, sentId, player, b50, filterTitleOverride: null,
            sourceOverride: fetchResult.UsedFallback ? SourceKeyFromProber(fetchResult.ActualSource) : null);

        return MarisaPluginTaskState.CompletedTask;
    }

    /// <summary>
    ///     B50 背景主题查看与切换（mai 背景 / mai bg）
    /// </summary>
    [MarisaPluginDoc("查看或切换 B50 背景主题（支持 26 款主题与随机）", "[主题名 | 随机]")]
    [MarisaPluginCommand("背景", "bg")]
    [MarisaPluginTrigger(typeof(MaiMaiDx), nameof(B50ThemeTrigger))]
    private async Task<MarisaPluginTaskState> B50Theme(Message message)
    {
        RegisterActiveInstance();
        var qq = message.Sender.Id;
        var arg = message.Command.Trim().ToString();

        if (arg.Length == 0)
        {
            var currentTheme = ThemeStore.GetUserTheme(qq);
            var sampleCovers = SongDb.SongList
                .Where(s => s.Id < 100000 && !s.NoCover)
                .Take(8)
                .Select(s => s.Id)
                .ToList();
            var img = await MaiMaiDraw.DrawB50ThemeGallery(message.Sender.Name, currentTheme, sampleCovers);
            var currentLabel = currentTheme is null
                ? "随机主题"
                : (B50ThemeStore.GetThemeById(currentTheme)?.DisplayName ?? currentTheme);
            message.Reply(
                MessageDataImage.FromBase64(img),
                new MessageDataText(
                    $"\n当前 B50 背景：{currentLabel}\n" +
                    "发送「mai 背景 <主题名>」切换（如「mai 背景 CiRCLE」「mai 背景 极光」），发送「mai 背景 随机」恢复随机轮换。"));
            return MarisaPluginTaskState.CompletedTask;
        }

        var resolved = B50ThemeStore.ResolveTheme(arg);
        if (resolved is null)
        {
            var examples = string.Join("、", B50ThemeStore.AllThemes.Take(10).Select(t => t.DisplayName));
            message.Reply(
                $"未识别的 B50 背景主题「{arg}」。\n" +
                $"常见主题：{examples} 等共 {B50ThemeStore.AllThemes.Count} 款（或「随机」）。\n" +
                "发送「mai 背景」查看全部主题预览图。");
            return MarisaPluginTaskState.CompletedTask;
        }

        if (resolved.Id == B50ThemeStore.RandomThemeId)
        {
            ThemeStore.SetUserTheme(qq, null);
            message.Reply("已将你的 B50 背景恢复为默认「随机」，发送「mai b50」或任意 B50 指令将随机切换主题。");
            return MarisaPluginTaskState.CompletedTask;
        }

        ThemeStore.SetUserTheme(qq, resolved.Id);
        message.Reply(
            $"已将你的 B50 背景切换为「{resolved.DisplayName}」（{resolved.Id}），发送「mai b50」或任意 B50 指令即可生效！\n" +
            "如需恢复默认随机，请发送「mai 背景 随机」。");
        return MarisaPluginTaskState.CompletedTask;
    }

    /// <summary>
    ///     真绝赞 50（非宴谱 101.0000% 谱面按真绝赞数 Top 50）
    /// </summary>
    [MarisaPluginDoc("查询真绝赞 50（非宴谱 101.0000% 谱面按真绝赞数 Top 50）", "`查分器的账号名` 或 `@某人` 或 `留空`")]
    [MarisaPluginCommand("真绝赞50", "真绝赞b50", "真绝赞 50", "真绝赞 b50")]
    private async Task<MarisaPluginTaskState> TrueBreak50(Message message)
    {
        RegisterActiveInstance();
        var player = ResolvePlayer(message, allowUsername: true);

        PlayerSnapshotDocument? prevSnapshot = null;
        if (string.IsNullOrWhiteSpace(player.Username) && player.Qq > 0)
        {
            try
            {
                prevSnapshot = await SnapshotStore.TryLoadAsync("maimai", player.Qq);
            }
            catch
            {
                prevSnapshot = null;
            }
        }

        var fetchResult = await FallbackDataFetcher.GetScoresWithFallbackAsync(
            player,
            ResolveFallbackFetcher(player),
            lastKnownRating: prevSnapshot?.Rating,
            ratingSelector: data => CalculateB50RatingFromScores(data.Scores));

        var (nickname, scores) = fetchResult.Value;
        var displayName = !string.IsNullOrWhiteSpace(nickname)
            ? nickname
            : (!string.IsNullOrWhiteSpace(player.Username) ? player.Username : $"QQ {player.Qq}");
        var result = TrueBreak50Calculator.Calculate(scores.Values, SongDb, Ma2CatalogOverride ?? Ma2ChartCatalog.Default);

        if (result.Top50.Count == 0)
        {
            var emptyText = result.Total101ChartCount == 0
                ? $"{displayName} 暂无 101.0000%（AP+）非宴谱成绩，快去拿下第一首理论值吧！"
                : $"{displayName} 共有 {result.Total101ChartCount} 首 101.0000% 成绩，但暂缺对应 .ma2 谱面数据。";
            if (fetchResult.UsedFallback && !string.IsNullOrWhiteSpace(fetchResult.FallbackNotice))
            {
                emptyText += $"\n⚠ {fetchResult.FallbackNotice}";
            }

            message.Reply(emptyText);
            return MarisaPluginTaskState.CompletedTask;
        }

        var playerRating = CalculateB50RatingFromScores(scores);
        var theme = ThemeStore.GetUserTheme(player.Qq);
        var img = await MaiMaiDraw.DrawTrueBreak50(displayName, playerRating, result, theme);

        var replyChain = fetchResult.UsedFallback && !string.IsNullOrWhiteSpace(fetchResult.FallbackNotice)
            ? new MessageChain(MessageDataImage.FromBase64(img), new MessageDataText($"\n⚠ {fetchResult.FallbackNotice}"))
            : MessageChain.FromImageB64(img);

        var sentId = await message.ReplyWithIdAsync(replyChain);
        RecordTrueBreak50Snapshot(
            message,
            sentId,
            player,
            displayName,
            SourceKeyFromProber(fetchResult.ActualSource),
            result);

        return MarisaPluginTaskState.CompletedTask;
    }

    [MarisaPluginDoc("按成绩/版本/谱师/等级等条件筛选 b50，如`ap50`、`14+ 六星b50`")]
    [MarisaPluginTrigger(typeof(MaiMaiDx), nameof(FilteredBestTrigger))]
    private async Task<MarisaPluginTaskState> FilteredBest(Message message)
    {
        if (!TryParseFilteredBest(message.Command, out var query))
        {
            return MarisaPluginTaskState.NoResponse;
        }

        RegisterActiveInstance();
        var charts = PlateData.SelectCharts(query, SongDb.SongList.Where(song => song.Id <= 100000));

        if (charts.Count == 0)
        {
            message.Reply($"没有找到 {string.Join(" + ", query.Selectors.Select(s => s.Display))} 对应的谱面");
            return MarisaPluginTaskState.CompletedTask;
        }

        var player = ResolvePlayer(message);
        var (nickname, scores) = await player.Fetcher.GetScores(player);
        var b50 = BuildFilteredBest(query, charts, scores, nickname, message.Command.ToString().Trim());

        if (b50.OldScores.Count + b50.NewScores.Count == 0)
        {
            message.Reply("没有符合条件的成绩");
            return MarisaPluginTaskState.CompletedTask;
        }

        var theme = ThemeStore.GetUserTheme(player.Qq);
        var sentId = await message.ReplyWithIdAsync(await RenderBest(b50, theme));
        RecordBestSnapshot(message, sentId, player, b50, filterTitleOverride: b50.Title);

        return MarisaPluginTaskState.CompletedTask;
    }

    private void RecordBestSnapshot(
        Message message,
        long? sentMessageId,
        ResolvedPlayer player,
        DxRating b50,
        string? filterTitleOverride,
        string? sourceOverride = null)
    {
        if (sentMessageId is not { } msgId) return;

        var source = !string.IsNullOrWhiteSpace(sourceOverride)
            ? sourceOverride
            : player.Fetcher switch
            {
                LxnsDataFetcher => "lxns",
                AllNetDataFetcher => "Wahlap",
                _ => "DivingFish"
            };

        var snapshot = MaiMaiB50Snapshot.FromDxRating(
            message.Location,
            msgId,
            player.Qq,
            player.Username,
            source,
            b50,
            SongDb,
            Stage2TimeProvider.GetUtcNow(),
            filterTitleOverride);

        MaiMaiPlayerScoreCache.Default.RecordB50Snapshot(snapshot);
        CardSnapshotStore.Record(message.Location, msgId, snapshot.ToBotCardSnapshot());
    }

    /// <summary>
    ///     供 MarisaChat 玩家成绩工具复用的最小玩家解析入口（只查本地绑定，不发网络请求）。
    /// </summary>
    internal (ResolvedPlayer Player, string Source) ResolvePlayerForChat(
        long senderQq,
        long? targetQq,
        string? username)
    {
        if (!string.IsNullOrWhiteSpace(username))
        {
            return (
                new ResolvedPlayer(senderQq, username.Trim(), false, GetDataFetcher(DataFetcherType.DivingFish)),
                "DivingFish");
        }

        var qq = targetQq ?? senderQq;
        var server = ServerOf(qq);
        var source = string.IsNullOrWhiteSpace(server) ? "DivingFish" : server;
        return (new ResolvedPlayer(qq, null, qq == senderQq, GetDataFetcher(qq)), source);
    }

    [MarisaPluginDoc("支持按评级、等级、谱面难度和官方定数筛选", "无筛选时分析 B50，如`鸟加 14+ 紫谱 14.8`")]
    [MarisaPluginCommand(true, "含金量分析")]
    private Task<MarisaPluginTaskState> GoldValueAnalysis(Message message)
    {
        return ValueAnalysis(message, MaiValueAnalysisMode.Gold, MaiValueAnalysisFilter.Empty);
    }

    [MarisaPluginDoc("支持按评级、等级、谱面难度和官方定数筛选", "无筛选时分析 B50，如`鸟加 14+ 紫谱 14.8`")]
    [MarisaPluginCommand(true, "水分分析", "含水量分析")]
    private Task<MarisaPluginTaskState> WaterValueAnalysis(Message message)
    {
        return ValueAnalysis(message, MaiValueAnalysisMode.Water, MaiValueAnalysisFilter.Empty);
    }

    [MarisaPluginNoDoc]
    [MarisaPluginTrigger(typeof(MaiMaiDx), nameof(FilteredValueAnalysisTrigger),
        MessageType.GroupMessage | MessageType.FriendMessage | MessageType.TempMessage)]
    private async Task<MarisaPluginTaskState> FilteredValueAnalysis(Message message)
    {
        if (!TryParseValueAnalysisCommand(message.Command, out var mode, out var filter) || filter.IsEmpty)
        {
            return MarisaPluginTaskState.NoResponse;
        }

        return await ValueAnalysis(message, mode, filter);
    }

    /// <summary>
    ///     单曲各难度成绩
    /// </summary>
    [MarisaPluginDoc("查询某首歌各个难度的个人成绩", "`歌曲名` 或 `歌曲别名` 或 `歌曲id`")]
    [MarisaPluginCommand("info", "信息")]
    private async Task<MarisaPluginTaskState> SongInfo(Message message)
    {
        var song = await SongDb.MultiPageSelectResult(SongDb.SearchSong(message.Command.Trim()), message, false, true);
        if (song == null) return MarisaPluginTaskState.CompletedTask;

        var context = await BuildSongScoreContext(message, song);
        message.Reply(MessageDataImage.FromBase64(await WebApi.MaiMaiSongScore(context.Id)));

        return MarisaPluginTaskState.CompletedTask;
    }

    /// <summary>
    ///     谱面预览
    /// </summary>
    [MarisaPluginDoc("谱面预览，回复落雪查分器的预览链接","可选难度（如`白谱`，曲名前后皆可）+ `歌曲名` 或 `歌曲别名` 或 `歌曲id`")]
    [MarisaPluginCommand("chart", "谱面", "预览", "preview")]
    private async Task<MarisaPluginTaskState> SongChartPreview(Message message)
    {
        var command = message.Command.Trim();

        var searchResult = SongDb.SearchSong(command);

        int? levelIdx = null;
        if (searchResult.Count == 0 && PlateData.TryStripDifficultyAffix(command, out var idx, out var rest))
        {
            var stripped = SongDb.SearchSong(rest);
            if (stripped.Count != 0)
            {
                levelIdx = idx;
                searchResult = stripped;
            }
        }

        var song = await SongDb.MultiPageSelectResult(searchResult, message, false, true);
        if (song == null) return MarisaPluginTaskState.CompletedTask;

        if (levelIdx >= song.Levels.Count)
        {
            message.Reply($"该谱面没有 {MaiMaiSong.LevelNameAll[levelIdx.Value]} 难度");
            return MarisaPluginTaskState.CompletedTask;
        }

        // 不带难度时 lxns 会打开它数据里的最高难度，部分曲目的 Re:MASTER 只是占位空谱
        var url = $"https://maimai.lxns.net/chart?chart_id={song.Id}&difficulty={levelIdx ?? song.Levels.Count - 1}";
        message.Reply($"[{song.Type}] {song.Title}\n{url}");

        return MarisaPluginTaskState.CompletedTask;
    }

    /// <summary>
    ///     拟合难度曲线
    /// </summary>
    [MarisaPluginDoc("查询谱面的拟合难度曲线", "可选难度（如`白谱`，曲名前后皆可）+ `歌曲名` 或 `歌曲别名` 或 `歌曲id`")]
    [MarisaPluginCommand("curve", "曲线")]
    private async Task<MarisaPluginTaskState> SongDifficultyCurve(Message message)
    {
        var command = message.Command.Trim();

        // 排名查询的英文别名（lv/base 等）不注册为子命令：命令匹配是裸前缀，会吞掉这些字母
        // 开头的歌名查询。改为验证门禁——别名后跟合法等级/定数才当排名，否则整串按歌名处理
        (string Alias, bool IsLevel)[] rankAliases = [("level", true), ("lv", true), ("base", false), ("b", false)];
        foreach (var (alias, isLevel) in rankAliases)
        {
            if (!command.Span.StartsWith(alias, StringComparison.OrdinalIgnoreCase)) continue;

            var value = command[alias.Length..].Trim().ToString();
            if (isLevel && TryParseLevel(value, out var level))
            {
                return ReplyDifficultyCurveRank(message, "level", level);
            }

            if (!isLevel && TryParseConstant(value, out var constant))
            {
                return ReplyDifficultyCurveRank(message, "ds", constant.ToString("0.0"));
            }
        }

        // 整串优先：完整输入能搜到歌就按纯歌名处理（保护「白金ディスコ」这类以色字开头的
        // 歌名），无结果时再尝试剥离句首/句尾的难度字段重搜
        var searchResult = SongDb.SearchSong(command);

        int? levelIdx = null;
        if (searchResult.Count == 0 && PlateData.TryStripDifficultyAffix(command, out var idx, out var rest))
        {
            var stripped = SongDb.SearchSong(rest);
            if (stripped.Count != 0)
            {
                levelIdx = idx;
                searchResult = stripped;
            }
        }

        var song = await SongDb.MultiPageSelectResult(searchResult, message, false, true);
        if (song == null) return MarisaPluginTaskState.CompletedTask;

        if (levelIdx >= song.Charts.Count)
        {
            message.Reply($"该谱面没有 {MaiMaiSong.LevelNameAll[levelIdx.Value]} 难度");
            return MarisaPluginTaskState.CompletedTask;
        }

        message.Reply(MessageDataImage.FromBase64(await WebApi.MaiMaiDifficultyCurve(song.Id, levelIdx)));

        return MarisaPluginTaskState.CompletedTask;
    }

    /// <summary>排名图与玩家无关、只随曲线数据变化：按（查询, 数据版本哈希）落盘缓存，
    /// 数据随前端更新后旧文件名失效（同 MaiMaiSong.GetImage 的带哈希缓存惯例）。</summary>
    private static MarisaPluginTaskState ReplyDifficultyCurveRank(Message message, string kind, string value)
    {
        var path = Path.Join(ResourceManager.TempPath, $"CurveRank.{kind}.{value}.{CurveDataHashValue}.b64");
        message.Reply(MessageDataImage.FromBase64(new CacheableText(path,
            () => WebApi.MaiMaiDifficultyCurveRank(kind, value).Result).Value));
        return MarisaPluginTaskState.CompletedTask;
    }

    [MarisaPluginDoc("某等级全部谱面的拟合难度排名", "`等级`（如`13+`；别名`lv`）")]
    [MarisaPluginSubCommand(nameof(SongDifficultyCurve))]
    [MarisaPluginCommand("等级")]
    private static MarisaPluginTaskState SongDifficultyCurveRankByLevel(Message message)
    {
        if (TryParseLevel(message.Command.Trim().ToString(), out var level))
        {
            return ReplyDifficultyCurveRank(message, "level", level);
        }

        message.Reply("等级应为 1-15，可带加号（如13+）");
        return MarisaPluginTaskState.CompletedTask;
    }

    [MarisaPluginDoc("某定数全部谱面的拟合难度排名", "`定数`（如`14.7`；别名`base`）")]
    [MarisaPluginSubCommand(nameof(SongDifficultyCurve))]
    [MarisaPluginCommand("定数")]
    private static MarisaPluginTaskState SongDifficultyCurveRankByConstant(Message message)
    {
        if (TryParseConstant(message.Command.Trim().ToString(), out var constant))
        {
            return ReplyDifficultyCurveRank(message, "ds", constant.ToString("0.0"));
        }

        message.Reply("定数应为 1.0-15.0（如14.7）");
        return MarisaPluginTaskState.CompletedTask;
    }

    /// <summary>
    ///     段位認定曲目表
    /// </summary>
    [MarisaPluginDoc("查询段位认定的曲目与判定规则", "可选`版本`（缺省国服现行）和`段位名`，顺序不限，如：`prism 十段`、`十段 prism`")]
    [MarisaPluginCommand("dan", "段位表", "段位")]
    private static MarisaPluginTaskState DanCourse(Message message)
    {
        if (!DanData.TryParse(message.Command.ToString(), out var version, out var dani, out var error))
        {
            message.Reply(error!);
            return MarisaPluginTaskState.CompletedTask;
        }

        // 卡片内容全静态，渲染结果按（版本, 段位, 数据指纹）落盘缓存
        var cache = Path.Join(ResourceManager.TempPath, $"DanCourse.{version}.{dani}.{DanData.DataHash}.b64");
        message.Reply(MessageDataImage.FromBase64(
            new CacheableText(cache, () => WebApi.MaiMaiDanCourse(version, dani).Result).Value));

        return MarisaPluginTaskState.CompletedTask;
    }

    /// <summary>
    ///     单曲可解锁称号
    /// </summary>
    [MarisaPluginDoc("查询某首歌可解锁的游戏内称号", "`歌曲名` 或 `歌曲别名` 或 `歌曲id`")]
    [MarisaPluginCommand("称号", "title")]
    private async Task<MarisaPluginTaskState> SongTitles(Message message)
    {
        var song = await SongDb.MultiPageSelectResult(SongDb.SearchSong(message.Command.Trim()), message, false, true);
        if (song == null) return MarisaPluginTaskState.CompletedTask;

        var context = await BuildSongScoreContext(message, song);
        message.Reply(MessageDataImage.FromBase64(await WebApi.MaiMaiSongTitles(context.Id)));

        return MarisaPluginTaskState.CompletedTask;
    }

    /// <summary>
    ///     单曲成绩 WebContext（info 与 称号 共用；称号页用各难度成绩判定达成状态）
    /// </summary>
    private async Task<WebContext> BuildSongScoreContext(Message message, MaiMaiSong song)
    {
        // 只取这一首歌各难度的成绩：各查分器优先走自己的「单曲成绩接口」，避免拉取整个成绩表
        var player = ResolvePlayer(message);
        var (nickname, scores) = await player.Fetcher.GetSongScore(player, song);

        var context = new WebContext();
        context.Put("SongScore", new
        {
            Song = new
            {
                song.Id, song.Title, song.Type,
                song.Info.Artist, song.Info.Genre, song.Info.Bpm, song.Info.From, song.Info.IsNew
            },
            Player = new
            {
                Nickname = nickname ?? string.Empty
            },
            Charts = song.Levels.Select((level, i) =>
            {
                var played = scores.TryGetValue(i, out var sc);
                return new
                {
                    LevelIndex = i,
                    Level = level,
                    Constant = song.Constants[i],
                    Charter = song.Charters[i],
                    MaxDx = song.Charts[i].Notes.Sum() * 3,
                    Played = played,
                    Achievement = played ? sc!.Achievement : (double?)null,
                    Rank = played ? sc!.Rank : null,
                    Ra = played ? sc!.Rating : (int?)null,
                    Fc = played ? sc!.Fc : null,
                    Fs = played ? sc!.Fs : null,
                    DxScore = played ? sc!.DxScore : (int?)null
                };
            }).ToList()
        });

        return context;
    }

    #endregion

    #region 汇总 / summary

    [MarisaPluginDoc("获取成绩汇总，可以`@某人`查他的汇总")]
    [MarisaPluginCommand("summary", "sum")]
    private static async Task<MarisaPluginTaskState> Summary(Message message)
    {
        message.Reply("错误的命令格式");

        return await Task.FromResult(MarisaPluginTaskState.CompletedTask);
    }

    [MarisaPluginDoc("新谱的成绩汇总")]
    [MarisaPluginSubCommand(nameof(Summary))]
    [MarisaPluginCommand("new", "新谱")]
    private async Task<MarisaPluginTaskState> SummaryNew(Message message)
    {
        var player = ResolvePlayer(message);

        // 旧谱的操作和新谱的一样，所以直接复制了，为这两个抽象一层有点不值
        var groupedSong = SongDb.SongList
            .Where(song => song.Info.IsNew)
            .Select(song => song.Constants
                .Select((constant, i) => (constant, i, song)))
            .SelectMany(s => s)
            .Where(data => data.i >= 2)
            .OrderByDescending(x => x.constant)
            .GroupBy(x => x.song.Levels[x.i]);

        var (_, scores) = await player.Fetcher.GetScores(player);

        var im = await MaiMaiDraw.DrawGroupedSong(groupedSong, scores, "新谱");
        message.Reply(MessageDataImage.FromBase64(im));

        return MarisaPluginTaskState.CompletedTask;
    }

    [MarisaPluginDoc("获取某定数的成绩汇总", "`定数1`-`定数2` 或 `定数`")]
    [MarisaPluginSubCommand(nameof(Summary))]
    [MarisaPluginCommand("base", "b")]
    private async Task<MarisaPluginTaskState> SummaryBase(Message message)
    {
        var constants = message.Command.Split('-').Select(x =>
        {
            var res = double.TryParse(x.Trim().Span, out var c);
            return res ? c : -1;
        }).ToList();

        if (constants.Count is > 2 or < 1 || constants.Any(c => c < 1) || constants.Any(c => c > 15))
        {
            message.Reply("错误的命令格式");
        }
        else
        {
            if (constants.Count == 1)
            {
                constants.Add(constants[0]);
            }

            // 太大的话画图会失败，所以给判断一下
            if (constants[1] - constants[0] > 3)
            {
                message.Reply("过大的跨度");
                return MarisaPluginTaskState.CompletedTask;
            }

            var player = ResolvePlayer(message);
            var (_, scores) = await player.Fetcher.GetScores(player);

            var groupedSong = SongDb.SongList
                .Select(song => song.Constants
                    .Select((constant, i) => (constant, i, song)))
                .SelectMany(s => s)
                .Where(x => x.constant >= constants[0] && x.constant <= constants[1])
                .OrderByDescending(x => x.constant)
                .GroupBy(x => x.constant.ToString("F1"));

            var title = constants[0].Equals(constants[1])
                ? constants[0].ToString("F1")
                : $"{constants[0]:F1} - {constants[1]:F1}";

            // 前端渲染下空集就是一张空白图，不再做服务端 EMPTY 兜底。
            var im = await MaiMaiDraw.DrawGroupedSong(groupedSong, scores, title);
            message.Reply(MessageDataImage.FromBase64(im));
        }

        return MarisaPluginTaskState.CompletedTask;
    }

    [MarisaPluginDoc("获取类别的成绩汇总", "`类别`")]
    [MarisaPluginSubCommand(nameof(Summary))]
    [MarisaPluginCommand("genre", "type")]
    private async Task<MarisaPluginTaskState> SummaryGenre(Message message)
    {
        var genres = SongDb.SongList.Select(song => song.Info.Genre).Distinct().ToArray();

        var genre = genres.FirstOrDefault(p =>
            p.Equals(message.Command.Trim(), StringComparison.OrdinalIgnoreCase));

        if (genre == null)
        {
            message.Reply("可用的类别有：\n" + string.Join('\n', genres));
        }
        else
        {
            var player = ResolvePlayer(message);
            var (_, scores) = await player.Fetcher.GetScores(player);

            var groupedSong = SongDb.SongList
                .Where(song => song.Info.Genre == genre)
                .Select(song => song.Constants
                    .Select((constant, i) => (constant, i, song)))
                .SelectMany(s => s)
                .Where(data => data.i >= 2)
                .OrderByDescending(x => x.constant)
                .GroupBy(x => x.song.Levels[x.i]);

            var im = await MaiMaiDraw.DrawGroupedSong(groupedSong, scores, genre);
            message.Reply(MessageDataImage.FromBase64(im));
        }

        return MarisaPluginTaskState.CompletedTask;
    }

    [MarisaPluginDoc("获取版本的成绩汇总，使用对话选择版本")]
    [MarisaPluginSubCommand(nameof(Summary))]
    [MarisaPluginCommand("version", "ver")]
    private async Task<MarisaPluginTaskState> SummaryVersion(Message message)
    {
        var versions = Versions;

        var versionArg = message.Command.Trim().ToString();
        if (versionArg.Length > 0)
        {
            var selectedVersions = ResolveSummaryVersions(versionArg, versions);
            if (selectedVersions == null)
            {
                message.Reply("错误的版本：" + versionArg);
                return MarisaPluginTaskState.CompletedTask;
            }

            await ReplyVersionSummary(message, selectedVersions, selectedVersions.Length == 1 ? selectedVersions[0] : versionArg);
            return MarisaPluginTaskState.CompletedTask;
        }

        if (versions.Length == 0)
        {
            message.Reply("暂无可用版本数据");
            return MarisaPluginTaskState.CompletedTask;
        }

        message.Reply("请选择版本（序号）：\n\n" + string.Join('\n', versions
            .Select((version, index) => $"{index}. {version}"))
        );

        var dialogKey = (message.GroupInfo?.Id, message.Sender.Id);
        var startedAt = DateTime.UtcNow;
        Marisa.Plugin.Shared.Dialog.Dialog.MessageHandler handler = null!;
        handler = async next =>
        {
            if (DateTime.UtcNow - startedAt > TimeSpan.FromMinutes(2))
            {
                return MarisaPluginTaskState.Canceled;
            }

            var command = next.Command.Trim();

            if (!int.TryParse(command.Span, out var index) || index < 0 || index >= versions.Length)
            {
                next.Reply("错误的序号，会话已关闭");
                return MarisaPluginTaskState.Canceled;
            }

            await ReplyVersionSummary(next, [versions[index]], versions[index]);

            return MarisaPluginTaskState.CompletedTask;
        };

        await DialogManager.AddDialogAsync(dialogKey, handler, this);
        _ = Task.Delay(TimeSpan.FromMinutes(2)).ContinueWith(_ =>
            DialogManager.RemoveDialog(dialogKey, handler), TaskScheduler.Default);

        return MarisaPluginTaskState.CompletedTask;

        async Task ReplyVersionSummary(Message replyMessage, IReadOnlyCollection<string> selectedVersions, string title)
        {
            var player = ResolvePlayer(message);
            var (_, scores) = await player.Fetcher.GetScores(player);

            var groupedSong = SelectVersionSummaryCharts(SongDb.SongList, selectedVersions)
                .GroupBy(chart => chart.Song.Levels[chart.LevelIdx]);

            var im = await MaiMaiDraw.DrawGroupedSong(groupedSong, scores, title);
            replyMessage.Reply(MessageDataImage.FromBase64(im));
        }
    }

    [MarisaPluginDoc("获取某个难度的成绩汇总", "`难度`")]
    [MarisaPluginSubCommand(nameof(Summary))]
    [MarisaPluginCommand("level", "lv")]
    private async Task<MarisaPluginTaskState> SummaryLevel(Message message)
    {
        if (!TryParseLevel(message.Command.Trim().ToString(), out var level))
        {
            message.Reply("错误的命令格式");
            return MarisaPluginTaskState.CompletedTask;
        }

        var player = ResolvePlayer(message);
        var (_, scores) = await player.Fetcher.GetScores(player);

        var groupedSong = SongDb.SongList
            .Select(song => song.Constants
                .Select((constant, i) => (constant, i, song)))
            .SelectMany(s => s)
            .Where(data => data.song.Levels[data.i].Equals(level, StringComparison.Ordinal))
            .OrderByDescending(x => x.constant)
            .GroupBy(x => x.constant.ToString("F1"));

        var im = await MaiMaiDraw.DrawGroupedSong(groupedSong, scores, level);
        message.Reply(MessageDataImage.FromBase64(im));

        return MarisaPluginTaskState.CompletedTask;
    }

    private const string PlateUsage =
        "用法：mai <范围><目标成绩><谱面难度>完成表（例：mai 真-辉神完成表、mai 丸/廻将完成表、mai 天界系列完成表、mai 万花筒神完成表），顺序不固定；发送「mai 完成表 帮助」查看完整图解。";

    internal static Func<Guid, Task<string>>? RenderPlateHelpOverride { get; set; }

    public static bool IsPlateHelpRequest(ReadOnlyMemory<char> command)
    {
        var trimmed = command.Trim();
        if (!trimmed.Span.StartsWith(PlateData.CommandSuffix, StringComparison.Ordinal))
        {
            return false;
        }

        var rest = trimmed[PlateData.CommandSuffix.Length..].Trim();
        return rest.IsEmpty
               || rest.Span.Equals("帮助", StringComparison.Ordinal)
               || rest.Span.Equals("help", StringComparison.OrdinalIgnoreCase);
    }

    public static object BuildPlateHelpPayload() => new
    {
        eyebrow = "MARISA BOT · MAIMAI DX",
        title = "舞萌 DX · 完成表使用指南",
        chip = "COMMAND GUIDE",
        subtitle = "命令格式：`mai <范围><目标成绩><谱面难度>完成表` · 字段顺序不固定，末尾可 `@群友` 查他人",
        footer = "多范围条件取**交集**，多谱面难度取**并集** · 发送 `mai 完成表` 或 `mai 完成表 帮助` 可随时查看本图",
        sections = new object[]
        {
            new
            {
                cmd = new[] { "mai ...完成表" },
                doc = "查看指定范围内尚未达到目标成绩的谱面完成进度；支持按单/多版本、游戏区域、类别、谱师、作曲家、等级与定数自由组合筛选。",
                param = "`范围`（必填）+ `目标成绩`（可选）+ `谱面难度`（可选）+ `完成表`",
                sub = new object[]
                {
                    new
                    {
                        cmd = new[] { "范围条件（必填）" },
                        doc = "多个范围条件须**同时满足**（取交集）；不同类别/区域不可混用，同类别名自动合并。",
                        param = (string?)null,
                        sub = new object[]
                        {
                            new
                            {
                                cmd = new[] { "版本 / 多版本" },
                                doc = "`舞` `真` `超` `檄` `橙` `暁/晓` `桃` `櫻/樱` `紫` `菫/堇` `白` `雪` `輝/辉` `熊` `華/华` `爽` `煌` `宙` `星` `祭` `祝` `双` `宴` `鏡/镜` `彩` `丸` `廻/回` `霸者`（可加`代`）；支持连写/分隔/区间如 `真超檄` `真/超/檄` `真-辉` `超-熊`（`舞`/`霸者`不可组合）。",
                                param = (string?)null,
                                sub = Array.Empty<object>()
                            },
                            new
                            {
                                cmd = new[] { "游戏区域（ちほー）" },
                                doc = "支持单体区域（`天界区域5` `天界5区域` `DECO*27区域` `Phigros区域`）、系列聚合（`天界系列` `天界系列区域` `大都会系列`）、扉门区域（`神明区域` `神様エリア` `白之门`）与 `万花筒`（`KALEIDXSCOPE`、`7sRef`）。",
                                param = (string?)null,
                                sub = Array.Empty<object>()
                            },
                            new
                            {
                                cmd = new[] { "曲目类别" },
                                doc = "`音击中二`（`音击&中二` `击中` `ongeki&chunithm`）· `流行动漫`（`流行&动漫` `pops&anime`）· `V家`（`术力口` `nico` `niconico&vocaloid`）· `东方`（`touhou`）· `其他游戏`（`其他` `游戏` `variety`）· `舞萌`（`原创` `舞萌dx` `maimai`）· `宴会场`（`宴谱` `utage`）· `复活曲`",
                                param = (string?)null,
                                sub = Array.Empty<object>()
                            },
                            new
                            {
                                cmd = new[] { "谱师 / 作曲家" },
                                doc = "支持原名、合作名义与常用谱师别名，例如 `翠楼屋`、`沙发太`、`HIMEHINA`、`DECO*27`。",
                                param = (string?)null,
                                sub = Array.Empty<object>()
                            },
                            new
                            {
                                cmd = new[] { "等级 / 定数" },
                                doc = "等级写 `13` `13+` `14` `14+`；定数须写 **1 位小数**，如 `13.9` `14.7`（查定数 7.3 请写 `定数7.3` 与谱师别名消歧）。",
                                param = (string?)null,
                                sub = Array.Empty<object>()
                            }
                        }
                    },
                    new
                    {
                        cmd = new[] { "目标成绩（可选）" },
                        doc = "省略时默认按 **将（SSS）** 计算；特例牌 `霸者` 默认按 **A（80%）** 计算。",
                        param = (string?)null,
                        sub = new object[]
                        {
                            new
                            {
                                cmd = new[] { "牌子档位" },
                                doc = "`将`=SSS · `大将`=SSS+ · `极`=FC · `神`=AP · `理论值`=AP+ · `舞舞`=FDX",
                                param = (string?)null,
                                sub = Array.Empty<object>()
                            },
                            new
                            {
                                cmd = new[] { "直接评级" },
                                doc = "支持 `SSS+` `SSS` `SS+` `SS` `S+` `S` `FC+` `FC` `AP+` `AP` `FDX+` `FDX` `FS+` `FS` 等。",
                                param = (string?)null,
                                sub = Array.Empty<object>()
                            },
                            new
                            {
                                cmd = new[] { "DX 分星档" },
                                doc = "`一星`~`五星`、`1星`~`5星` 或 `1*`~`5*`（85% / 90% / 93% / 95% / 97% DX 分）。",
                                param = (string?)null,
                                sub = Array.Empty<object>()
                            }
                        }
                    },
                    new
                    {
                        cmd = new[] { "谱面难度（可选）" },
                        doc = "多个谱面难度取**并集**（满足任一即可）；显式指定时会覆盖默认难度。",
                        param = (string?)null,
                        sub = new object[]
                        {
                            new
                            {
                                cmd = new[] { "默认难度" },
                                doc = "单/多版本代字默认 **紫谱**；`舞` / 区域 / 类别 / 谱师 / 曲师默认 **紫谱+白谱**；指定等级、定数或仅查 `宴会场` 默认 **全难度**。",
                                param = (string?)null,
                                sub = Array.Empty<object>()
                            },
                            new
                            {
                                cmd = new[] { "单项 / 多项" },
                                doc = "`绿谱/BSC` `黄谱/ADV` `红谱/EXP` `紫谱/MST` `白谱/Re:MASTER`；多项可用 `/` `、` `或` 连接，如 `红谱/紫谱`、`EXP/MST`、`红谱紫谱`。",
                                param = (string?)null,
                                sub = Array.Empty<object>()
                            },
                            new
                            {
                                cmd = new[] { "难度区间" },
                                doc = "用 `-` 表示从低到高闭区间（含两端），如 `红谱-白谱`、`红-紫谱`、`EXP-MST`。",
                                param = (string?)null,
                                sub = Array.Empty<object>()
                            }
                        }
                    },
                    new
                    {
                        cmd = new[] { "常用示例" },
                        doc = "可尝试以下指令（任意指令末尾均可 `@群友` 查对方进度）：",
                        param = (string?)null,
                        sub = new object[]
                        {
                            new
                            {
                                cmd = new[] { "版本与牌子" },
                                doc = "`mai 真完成表` · `mai 真超檄神完成表` · `mai 真-辉神完成表` · `mai 舞将完成表` · `mai 霸者完成表` · `mai 丸神完成表`",
                                param = (string?)null,
                                sub = Array.Empty<object>()
                            },
                            new
                            {
                                cmd = new[] { "区域与万花筒" },
                                doc = "`mai 天界区域5完成表` · `mai 天界系列神完成表` · `mai 神様エリア紫谱神完成表` · `mai 万花筒大将完成表`",
                                param = (string?)null,
                                sub = Array.Empty<object>()
                            },
                            new
                            {
                                cmd = new[] { "类别与定数" },
                                doc = "`mai 音击中二13.9神完成表` · `mai 流行动漫14+大将完成表` · `mai 镜代V家将完成表` · `mai 14+四星完成表`",
                                param = (string?)null,
                                sub = Array.Empty<object>()
                            },
                            new
                            {
                                cmd = new[] { "谱师与多难度" },
                                doc = "`mai 翠楼屋将完成表` · `mai HIMEHINA神完成表` · `mai 真代13红谱/紫谱理论值完成表`",
                                param = (string?)null,
                                sub = Array.Empty<object>()
                            }
                        }
                    }
                }
            }
        }
    };

    private static async Task ReplyPlateHelpAsync(Message message, string? errorLine)
    {
        try
        {
            var context = new WebContext(new { help = BuildPlateHelpPayload() });
            var renderer = RenderPlateHelpOverride ?? WebApi.HelpCustom;
            var imgB64 = await renderer(context.Id);

            if (string.IsNullOrWhiteSpace(errorLine))
            {
                message.Reply(MessageDataImage.FromBase64(imgB64));
            }
            else
            {
                message.Reply(
                    new MessageDataText(errorLine),
                    MessageDataImage.FromBase64(imgB64));
            }
        }
        catch
        {
            var fallback = string.IsNullOrWhiteSpace(errorLine)
                ? PlateUsage
                : $"{errorLine}\n{PlateUsage}";
            message.Reply(fallback);
        }
    }

    public static MarisaPluginTrigger.PluginTrigger PlateTrigger => (message, _) =>
        message.Command.Trim().EndsWith(PlateData.CommandSuffix)
        || IsPlateHelpRequest(message.Command);

    [MarisaPluginDoc("按版本/多版本/区域/谱师/类别/作曲家/等级/定数筛选完成表，支持多谱面难度")]
    [MarisaPluginTrigger(typeof(MaiMaiDx), nameof(PlateTrigger))]
    private async Task<MarisaPluginTaskState> Plate(Message message)
    {
        if (IsPlateHelpRequest(message.Command))
        {
            await ReplyPlateHelpAsync(message, errorLine: null);
            return MarisaPluginTaskState.CompletedTask;
        }

        var raw = message.Command.ToString();
        var (charters, artists) = ChartersAndArtists();

        if (!PlateData.TryParse(raw, charters, artists, out var query, out var error))
        {
            // trigger 已经挡住非"完成表"消息，这里几乎不可能拿到 NotPlateCommand；保险兜底。
            if (error!.Kind == PlateData.ErrorKind.NotPlateCommand)
            {
                return MarisaPluginTaskState.NoResponse;
            }

            await ReplyPlateHelpAsync(
                message,
                errorLine: error.Kind == PlateData.ErrorKind.EmptyQuery ? null : FormatError(error));
            return MarisaPluginTaskState.CompletedTask;
        }

        var pairs = PlateData.SelectCharts(query!, SongDb.SongList);

        if (pairs.Count == 0)
        {
            message.Reply($"没有找到 {string.Join(" + ", query!.Selectors.Select(s => s.Display))} 对应的歌曲");
            return MarisaPluginTaskState.CompletedTask;
        }

        var player = ResolvePlayer(message);
        var (nickname, scores) = await player.Fetcher.GetScores(player);

        // 标题原样使用用户输入的命令文本（含"完成表"）。
        var title = raw.Trim();
        var (payload, companion) = MaiMaiDraw.BuildPlateProgressPayload(
            query!, pairs, PlateData.NamePlateCharts(query!, SongDb.SongList), scores, title);
        var im = await MaiMaiDraw.DrawPlateProgress(payload);
        var reply = companion is null
            ? MessageChain.FromImageB64(im)
            : new MessageChain(MessageDataImage.FromBase64(im), new MessageDataText($"\n{companion}"));
        var sentId = await message.ReplyWithIdAsync(reply);
        RecordPlateSnapshot(message, sentId, player, nickname, title, query!, pairs, scores);

        return MarisaPluginTaskState.CompletedTask;

        static string FormatError(PlateData.ParseError err) => err.Kind switch
        {
            PlateData.ErrorKind.InvalidDifficulty => $"谱面难度格式错误：{err.Detail}",
            PlateData.ErrorKind.InvalidVersion => $"版本格式错误：{err.Detail}",
            PlateData.ErrorKind.UnknownSelector => $"无法识别版本/区域/谱师/类别/作曲家/等级/定数：{err.Detail}",
            PlateData.ErrorKind.EmptyQuery => "'完成表' 前面要写一个版本代字 / 区域 / 谱师名 / 类别 / 作曲家名 / 等级 / 定数",
            PlateData.ErrorKind.ConflictingSelector => $"{err.Detail}只能指定一次",
            _ => "命令格式错误",
        };

    }

    #endregion

    #region 打什么歌

    [MarisaPluginDoc("如何**推分**到目标")]
    [MarisaPluginCommand("howto", "how to")]
    private async Task<MarisaPluginTaskState> HowTo(Message message)
    {
        if (!int.TryParse(message.Command.Span, out var target))
        {
            message.Reply("参数不是数字");
            return MarisaPluginTaskState.CompletedTask;
        }

        var player = ResolvePlayer(message);
        var rating = await player.Fetcher.GetRating(player);

        var result = CreateRecommendationEngine().BuildPlan(rating, target);
        switch (result.Status)
        {
            case MaiMaiRecommendationPlanStatus.AlreadyReached:
                message.Reply($"当前 Rating 已达到 {rating.Rating}，无需推分到 {target}");
                return MarisaPluginTaskState.CompletedTask;
            case MaiMaiRecommendationPlanStatus.Unreachable:
                message.Reply($"按照当前成绩无法规划到 Rating {target}");
                return MarisaPluginTaskState.CompletedTask;
        }

        var context = new WebContext();
        context.Put("recommendation", result.Data);
        message.Reply(MessageDataImage.FromBase64(await WebApi.MaiMaiRecommend(context.Id)));

        return MarisaPluginTaskState.CompletedTask;
    }

    /// <summary>
    ///     mai什么
    /// </summary>
    [MarisaPluginDoc("随机给出一个歌")]
    [MarisaPluginCommand("打什么歌", "打什么", "什么")]
    private MarisaPluginTaskState PlayWhat(Message message)
    {
        message.Reply(MessageDataImage.FromBase64(SongDb.SongList.RandomTake().GetImage()));

        return MarisaPluginTaskState.CompletedTask;
    }

    /// <summary>
    ///     mai什么推分
    /// </summary>
    [MarisaPluginDoc("随机给出至多 4 首打了以后能推分的歌")]
    [MarisaPluginSubCommand(nameof(PlayWhat))]
    [MarisaPluginCommand(true, "推分", "恰分", "上分", "加分")]
    private async Task<MarisaPluginTaskState> PlayWhatToUp(Message message)
    {
        var player = ResolvePlayer(message);
        var rating = await player.Fetcher.GetRating(player);
        var recommend = CreateRecommendationEngine().BuildQuick(rating);

        if (recommend.Items.Count == 0)
        {
            message.Reply("您无分可恰");
        }
        else
        {
            var context = new WebContext();
            context.Put("recommendation", recommend);
            message.Reply(MessageDataImage.FromBase64(await WebApi.MaiMaiRecommend(context.Id)));
        }

        return MarisaPluginTaskState.CompletedTask;
    }

    #endregion

    #region 课题

    [MarisaPluginDoc("布置三首难度递进的课题，可选 SSS/SSS+/AP/AP+/五星，如`AP课题`、`五星课题 14+ @某人`")]
    [MarisaPluginTrigger(typeof(MaiMaiDx), nameof(KadaiTrigger))]
    private async Task<MarisaPluginTaskState> KadaiAssign(Message message)
    {
        if (!TryParseKadaiCommand(message.Command, out var goal, out var filter))
        {
            return MarisaPluginTaskState.NoResponse;
        }

        var player = ResolvePlayer(message);
        var (nickname, scores, picked, error) = await PickKadai(player, goal, filter, new HashSet<(long, int)>());
        if (picked == null)
        {
            message.Reply(error!);
            return MarisaPluginTaskState.CompletedTask;
        }

        // 给别人布置时不覆盖对方进行中的课题，除非是原布置人
        var old = LoadKadai(player.Qq).FirstOrDefault(x => x.Goal == goal);
        if (player.Qq != message.Sender.Id && old != null && old.AssignerId != message.Sender.Id && !KadaiFinished(old, scores))
        {
            message.Reply($"对方已有进行中的{goal.Name()}课题");
            return MarisaPluginTaskState.CompletedTask;
        }

        var row = SaveKadai(player.Qq, goal, filter, picked.Charts, [], message.Sender.Id, message.Sender.Name);
        var sentId = await message.ReplyWithIdAsync(await RenderKadai(player.Qq, nickname, scores, [row], picked.ColdStart));
        RecordKadaiSnapshot(message, sentId, player.Qq, nickname, scores, [row]);

        return MarisaPluginTaskState.CompletedTask;
    }

    [MarisaPluginDoc("查看进行中的课题与完成情况，可以`@某人`")]
    [MarisaPluginCommand("课题")]
    private async Task<MarisaPluginTaskState> KadaiShow(Message message)
    {
        var player = ResolvePlayer(message);
        var rows = LoadKadaiForUser(player.Qq);

        if (rows.Count == 0)
        {
            message.Reply(player.IsSelf ? "还没有课题，发送「mai AP课题」等命令布置一个" : "对方还没有课题");
            return MarisaPluginTaskState.CompletedTask;
        }

        var (nickname, scores) = await player.Fetcher.GetScores(player);
        var sentId = await message.ReplyWithIdAsync(await RenderKadai(player.Qq, nickname, scores, rows, false));
        RecordKadaiSnapshot(message, sentId, player.Qq, nickname, scores, rows);

        return MarisaPluginTaskState.CompletedTask;
    }

    [MarisaPluginDoc("重抽自己进行中的某个课题，沿用原来的筛选条件，如`重抽 AP课题`")]
    [MarisaPluginCommand("重抽")]
    private async Task<MarisaPluginTaskState> KadaiReroll(Message message)
    {
        if (!TryParseKadaiCommand(message.Command, out var goal, out _))
        {
            message.Reply("要重抽哪个课题？如「mai 重抽 AP课题」");
            return MarisaPluginTaskState.CompletedTask;
        }

        var player = ResolvePlayer(message);
        if (!player.IsSelf)
        {
            message.Reply("只能重抽自己的课题");
            return MarisaPluginTaskState.CompletedTask;
        }

        var old = LoadKadaiForUser(player.Qq).FirstOrDefault(x => x.Goal == goal);
        if (old == null)
        {
            message.Reply($"没有进行中的{goal.Name()}课题");
            return MarisaPluginTaskState.CompletedTask;
        }

        // 连同前两次一起排除，避免几首谱面来回出现；范围太窄抽不出时只排除当前三首
        var (nickname, scores, picked, error) = await PickKadai(player, goal, old.Filter, old.Charts.Concat(old.Recent).ToHashSet());
        if (picked == null)
        {
            (nickname, scores, picked, error) = await PickKadai(player, goal, old.Filter, old.Charts.ToHashSet());
        }

        if (picked == null)
        {
            message.Reply(error!);
            return MarisaPluginTaskState.CompletedTask;
        }

        var recent = old.Charts.Concat(old.Recent).Take(6).ToList();
        var saved = SaveKadai(player.Qq, goal, old.Filter, picked.Charts, recent, old.AssignerId, old.AssignerName);
        var sentId = await message.ReplyWithIdAsync(await RenderKadai(player.Qq, nickname, scores, [saved], picked.ColdStart));
        RecordKadaiSnapshot(message, sentId, player.Qq, nickname, scores, [saved]);

        return MarisaPluginTaskState.CompletedTask;
    }

    #endregion

    #region 分数线 / 容错率

    /// <summary>
    ///     分数线，达到某个达成率rating会上升的线
    /// </summary>
    [MarisaPluginDoc("给出定数对应的所有 rating 或 rating 对应的所有定数", "`歌曲定数` 或 `预期rating`")]
    [MarisaPluginCommand("line", "分数线")]
    private static MarisaPluginTaskState RatingLine(Message message)
    {
        var command = message.Command.Trim().ToString();

        // 定数分支走严格解析（一位小数，拒符号/千分位/NaN），预期 rating 分支照旧
        if (TryParseConstant(command, out var constant))
        {
            var a = 96.9999;
            var ret = "达成率 -> Rating";

            while (a < 100.5)
            {
                a = SongScore.NextRa(a, constant);
                var ra = SongScore.Ra(a, constant);
                ret = $"{ret}\n{a:000.0000} -> {ra}";
            }

            message.Reply(ret);
            return MarisaPluginTaskState.CompletedTask;
        }

        if (double.TryParse(command, out var expected))
        {
            switch (expected)
            {
                case > 15:
                {
                    var result = new List<(double Constant, double Achievement)>();
                    var ret = "定数 -> 达成率 -> rating\n";

                    Enumerable.Range(1, 150)
                        .Where(rat =>
                            SongScore.Ra(100.5, rat / 10.0) >= expected && SongScore.Ra(50, rat / 10.0) <= expected)
                        .ToList()
                        .ForEach(rat =>
                        {
                            var a = 49.0;
                            while (a < 100.5)
                            {
                                a = SongScore.NextRa(a, rat / 10.0);
                                var ra = SongScore.Ra(a, rat / 10.0);

                                if (ra != (int)expected) continue;

                                result.Add((rat / 10.0, a));
                                break;
                            }
                        });

                    ret += string.Join('\n',
                        result.Select(x => $"{x.Constant:00.0} -> {x.Achievement:000.0000} -> {(int)expected}"));

                    message.Reply(ret);
                    return MarisaPluginTaskState.CompletedTask;
                }
            }
        }

        message.Reply("参数应为“定数”");
        return MarisaPluginTaskState.CompletedTask;
    }

    [MarisaPluginDoc("计算某首歌曲的容错率", "`歌名`")]
    [MarisaPluginCommand("tolerance", "tol", "容错率")]
    private async Task<MarisaPluginTaskState> FaultTolerance(Message message)
    {
        var songName = message.Command.Trim();
        var searchResult = SongDb.SearchSong(songName);

        var song = await SongDb.MultiPageSelectResult(searchResult, message, false, true);
        if (song == null)
        {
            return MarisaPluginTaskState.CompletedTask;
        }

        message.Reply("难度和预期达成率？");
        var dialogKey = (message.GroupInfo?.Id, message.Sender.Id);
        var startedAt = DateTime.UtcNow;
        Marisa.Plugin.Shared.Dialog.Dialog.MessageHandler handler = null!;
        handler = next =>
        {
            if (DateTime.UtcNow - startedAt > TimeSpan.FromMinutes(2))
            {
                return Task.FromResult(MarisaPluginTaskState.Canceled);
            }

            var command = next.Command.Trim();

            if (!PlateData.TryStripDifficultyPrefixLoose(command, out var levelIdx, out var rest))
            {
                next.Reply("错误的难度格式，会话已关闭。可用难度格式：难度全名、缩写、颜色或全名首字母");
                return Task.FromResult(MarisaPluginTaskState.CompletedTask);
            }

            var parseSuccess = double.TryParse(rest.Span, out var achievement);

            if (!parseSuccess)
            {
                next.Reply("错误的达成率格式，会话已关闭");
                return Task.FromResult(MarisaPluginTaskState.CompletedTask);
            }

            if (achievement is > 101 or < 0)
            {
                next.Reply("达成率应在 0% ~ 101% 之间，会话已关闭");
                return Task.FromResult(MarisaPluginTaskState.CompletedTask);
            }

            if (levelIdx >= song.Charts.Count)
            {
                next.Reply("该谱面没有这个难度，会话已关闭");
                return Task.FromResult(MarisaPluginTaskState.CompletedTask);
            }

            var (x, y) = song.NoteScore(levelIdx);

            var tolerance = x > 0 ? (int)((101 - achievement) / (0.2 * x)) : 0;
            var dxScore = song.Charts[levelIdx].Notes.Sum() * 3;

            var dxScores = new[]
                {
                    0.85, 0.9, 0.93, 0.95, 0.97
                }
                .Select(mul => ((int)Math.Ceiling(dxScore * mul), dxScore - (int)Math.Ceiling(dxScore * mul)))
                .ToArray();

            var breakLine = y > 0 && x > 0
                ? $"绝赞 50 落相当于粉 {0.25 * y / (0.2 * x):F4} 个 TAP，每 50 落减 {0.25 * y:F4}%\n"
                : "该谱面不含绝赞（无绝赞加成）\n";

            next.Reply(
                new MessageDataText($"[{MaiMaiSong.LevelNameAll[levelIdx]}] {song.Title} => {achievement:F4}\n"),
                new MessageDataText($"至多粉 {tolerance} 个 TAP，每个减 {0.2 * x:F4}%\n"),
                new MessageDataText(breakLine),
                new MessageDataText($"\nDX分：{dxScore}\n"),
                new MessageDataText($"★ 最低 {dxScores[0].Item1}(-{dxScores[0].Item2})\n"),
                new MessageDataText($"★★ 最低 {dxScores[1].Item1}(-{dxScores[1].Item2})\n"),
                new MessageDataText($"★★★ 最低 {dxScores[2].Item1}(-{dxScores[2].Item2})\n"),
                new MessageDataText($"★★★★ 最低 {dxScores[3].Item1}(-{dxScores[3].Item2})\n"),
                new MessageDataText($"★★★★★ 最低 {dxScores[4].Item1}(-{dxScores[4].Item2})\n"),
                new MessageDataText("每小DX分减1，每粉DX分减2，否则DX分减3\n"),
                MessageDataImage.FromBase64(MaiMaiDraw.DrawFaultTable(x, y).ToB64())
            );
            return Task.FromResult(MarisaPluginTaskState.CompletedTask);
        };

        await DialogManager.AddDialogAsync(dialogKey, handler, this);
        _ = Task.Delay(TimeSpan.FromMinutes(2)).ContinueWith(_ =>
            DialogManager.RemoveDialog(dialogKey, handler), TaskScheduler.Default);

        return MarisaPluginTaskState.CompletedTask;
    }

    #endregion

    #region 版本总结 / 2026

    [MarisaPluginDoc("舞萌 DX2026 版本总结（推荐绑定落雪）", "[编辑|重置]")]
    [MarisaPluginCommand("版本总结", "2026总结", "2026")]
    private async Task<MarisaPluginTaskState> YearSummary(Message message, IServiceProvider serviceProvider)
    {
        var qq = message.Sender.Id;
        var arg = message.Command.Trim().ToString();

        if (arg.Equals("重置", StringComparison.OrdinalIgnoreCase) ||
            arg.Equals("reset", StringComparison.OrdinalIgnoreCase))
        {
            var removed = YearSummaryStore.Default.DeleteDraft(qq);
            message.Reply(removed
                ? "已清除 DX2026 版本总结草稿，发送「mai 版本总结」可重新获取编辑链接"
                : "当前没有已保存的 DX2026 版本总结草稿");
            return MarisaPluginTaskState.CompletedTask;
        }

        var forceEdit = arg.Equals("编辑", StringComparison.OrdinalIgnoreCase) ||
                        arg.Equals("edit", StringComparison.OrdinalIgnoreCase) ||
                        arg.Equals("填表", StringComparison.OrdinalIgnoreCase) ||
                        arg.Equals("设置", StringComparison.OrdinalIgnoreCase);

        var hasSaved = YearSummaryStore.Default.TryLoadDraft(qq, out var savedDraft) && savedDraft != null;

        // 需要下发含可写 ?token= 的编辑链接时，先做 P0-3 群聊安全检查（非好友群内引导临时会话，避免无谓建 session 或泄露 token）
        if (forceEdit || !hasSaved)
        {
            var (canDeliver, _, _) = await CheckSensitiveDeliveryAsync(message, serviceProvider);
            if (!canDeliver)
            {
                message.Reply(
                    "为保护你的版本总结编辑权限，群聊不直接发送专属编辑链接。\n" +
                    "请点击本 Bot 头像发起「群临时会话」（或添加好友后私聊），再发送「mai 版本总结」获取链接。");
                return MarisaPluginTaskState.CompletedTask;
            }
        }

        var snapshot = await BuildYearSummarySnapshotAsync(qq);

        if (!forceEdit && hasSaved)
        {
            var merged = YearSummary2026.MergeLiveProfileIntoSavedDraft(
                savedDraft!, snapshot.Profile, snapshot.Timeline, snapshot.PlateTotals);
            var context = new WebContext(new { summary2026 = YearSummary2026.Serialize(merged) });
            var img = await WebApi.MaiMaiYearSummary(context.Id);
            message.Reply(
                MessageDataImage.FromBase64(img),
                new MessageDataText("\n发送「mai 版本总结 编辑」可重新打开网页微调"));
            return MarisaPluginTaskState.CompletedTask;
        }

        var initialDraft = hasSaved
            ? YearSummary2026.MergeLiveProfileIntoSavedDraft(savedDraft!, snapshot.Profile, snapshot.Timeline, snapshot.PlateTotals)
            : YearSummary2026.CreateInitialDraft(snapshot.Profile, snapshot.Timeline, snapshot.PlateTotals);

        var session = YearSummaryStore.Default.CreateSession(
            qq, initialDraft, snapshot.ScoreOptions, snapshot.AllPlates, hasSaved);

        var baseUrl = string.IsNullOrWhiteSpace(ConfigurationManager.Configuration.Web?.Public)
            ? ConfigurationManager.Configuration.Web?.PrivateBaseUrl?.TrimEnd('/') ?? "http://localhost"
            : ShortUrlStore.GetPublicBaseUrl().TrimEnd('/');
        var editUrl = $"{baseUrl}/maimai/year-summary?token={session.Token}";

        var lines = new List<string>
        {
            "舞萌 DX2026 版本总结编辑链接（24 小时内有效）：",
            editUrl
        };

        if (snapshot.Profile.Source == "lxns")
        {
            lines.Add("已通过落雪查分器（推荐）自动载入玩家资料与成绩。");
        }
        else
        {
            lines.Add("建议先发送「mai bind 落雪」绑定落雪查分器（推荐），可自动载入头像、姓名框、称号、段位与 Rating 走势；当前仍可在网页中手动完善。");
        }

        lines.Add("编辑完成后可在网页直接导出高清 PNG，或点保存后回群发送「mai 版本总结」出图。");

        await DeliverSensitiveLinkAsync(
            message,
            serviceProvider,
            string.Join("\n", lines),
            groupSentNotice: "舞萌 DX2026 版本总结编辑链接已私聊发送给你，请查收（24 小时内有效）。",
            groupTempChatGuide:
                "为保护你的版本总结编辑权限，群聊不直接发送专属编辑链接。\n" +
                "请点击本 Bot 头像发起「群临时会话」（或添加好友后私聊），再发送「mai 版本总结」获取链接。");

        return MarisaPluginTaskState.CompletedTask;
    }

    #endregion

    #region 单曲群排行

    [MarisaPluginDoc("查询本群舞萌单曲排行（默认 Master，支持 dx 分排序与 pN 翻页）", "<歌名> [难度] [dx] [pN]")]
    [MarisaPluginCommand("群排行", "排行", "rank")]
    [MarisaPluginTrigger(typeof(MaiMaiDx), nameof(GroupRankTrigger),
        MessageType.GroupMessage | MessageType.FriendMessage | MessageType.TempMessage)]
    private async Task<MarisaPluginTaskState> GroupRank(Message message)
    {
        RegisterActiveInstance();

        if (message.Type != MessageType.GroupMessage || message.GroupInfo is null)
        {
            message.Reply("群排行仅支持在群聊中使用");
            return MarisaPluginTaskState.CompletedTask;
        }

        var parsed = MaiGroupRankService.ParseQueryArgs(message.Command);
        MaiMaiSong? song;
        int? requestedLevelIdx;

        if (parsed.SongQuery.Length == 0)
        {
            if (TryResolveQuotedSongFromCard(message, out var quotedSong, out var quotedLevelIdx))
            {
                song = quotedSong;
                requestedLevelIdx = quotedLevelIdx;
            }
            else
            {
                message.Reply("请提供要查询的歌名、别名或歌曲 ID，例如「mai 群排行 gdp 紫」「mai 群排行 gdp 白 dx」");
                return MarisaPluginTaskState.CompletedTask;
            }
        }
        else if (message.QuoteId.HasValue &&
                 MaiGroupRankService.TryParseStandaloneDifficulty(parsed.SongQuery.AsSpan(), out var standaloneDiff) &&
                 TryResolveQuotedSongFromCard(message, out var quotedSongForDiff, out _))
        {
            song = quotedSongForDiff;
            requestedLevelIdx = standaloneDiff;
        }
        else
        {
            var resolution = MaiGroupRankService.ResolveSongQuery(SongDb, parsed);
            song = await SongDb.MultiPageSelectResult(resolution.Songs, message, false, true);
            if (song is null)
            {
                return MarisaPluginTaskState.CompletedTask;
            }

            requestedLevelIdx = resolution.RequestedLevelIndex;
        }

        if (!MaiGroupRankService.TryResolveLevelIndex(song, requestedLevelIdx, out var levelIndex))
        {
            if (requestedLevelIdx is { } req && req >= 0 && req < MaiMaiSong.LevelNameAll.Count)
            {
                message.Reply($"《{song.Title}》没有 {MaiMaiSong.LevelNameAll[req]}（{MaiMaiSong.LevelNameZh[req]}谱）难度");
            }
            else
            {
                message.Reply($"《{song.Title}》暂无可排行的谱面难度");
            }

            return MarisaPluginTaskState.CompletedTask;
        }

        await TryTouchGroupRankNicknameAsync(message, message.Sender.Id);

        var groupStore = GroupRankStore ?? MaiGroupRankStore.Default;
        var snapshotStore = SnapshotStore ?? PlayerSnapshotStore.Default;

        var board = await MaiGroupRankService.BuildLeaderboardAsync(
            groupId: message.GroupInfo.Id,
            song: song,
            levelIndex: levelIndex,
            sortMode: parsed.SortMode,
            requesterQq: message.Sender.Id,
            groupRankStore: groupStore,
            snapshotStore: snapshotStore,
            theme: "circle");

        if (board.TotalMembers == 0)
        {
            message.Reply("本群还没有人加入舞萌群排行，发送「mai 加入群榜」即可加入");
            return MarisaPluginTaskState.CompletedTask;
        }

        if (board.TotalRanked == 0)
        {
            message.Reply($"本群已入榜成员暂未记录《{song.Title}》({board.LevelLabel}) 的成绩");
            return MarisaPluginTaskState.CompletedTask;
        }

        await ReplyGroupRankPagesAsync(
            message,
            initialPage: parsed.Page,
            pageCount: board.PageCount,
            render: page => RenderGroupRankAsync(board.ToPagePayload(page)));

        return MarisaPluginTaskState.CompletedTask;
    }

    [MarisaPluginDoc("加入或更新本群舞萌单曲排行（同步最新全量成绩）")]
    [MarisaPluginCommand(true, "加入群榜", "更新群榜")]
    private async Task<MarisaPluginTaskState> JoinGroupRank(Message message)
    {
        RegisterActiveInstance();

        if (message.Type != MessageType.GroupMessage || message.GroupInfo is null)
        {
            message.Reply("加入群榜仅支持在群聊中使用");
            return MarisaPluginTaskState.CompletedTask;
        }

        if (message.EffectiveAtTargets(GetBotSelfId()).Any(id => id != message.Sender.Id))
        {
            message.Reply("加入群榜需由本人发送「mai 加入群榜」，不支持代他人操作");
            return MarisaPluginTaskState.CompletedTask;
        }

        var groupId = message.GroupInfo.Id;
        var qq = message.Sender.Id;
        var groupStore = GroupRankStore ?? MaiGroupRankStore.Default;

        if (await groupStore.IsBannedAsync(groupId, qq))
        {
            message.Reply("你已被本群管理员移出舞萌群排行，如需重新加入请联系群主或管理员发送「mai 恢复群榜 @你」");
            return MarisaPluginTaskState.CompletedTask;
        }

        var player = ResolveSelfPlayer(message);
        var snapshotStore = SnapshotStore ?? PlayerSnapshotStore.Default;
        var nowUtc = (Stage2TimeProvider ?? TimeProvider.System).GetUtcNow();

        PlayerSnapshotDocument? prevSnapshot = null;
        try
        {
            if (qq > 0)
            {
                prevSnapshot = await snapshotStore.TryLoadAsync("maimai", qq);
            }
        }
        catch
        {
            prevSnapshot = null;
        }

        string? proberNickname;
        Dictionary<(long Id, int LevelIdx), SongScore> scores;
        var usedFallback = false;
        string? fallbackNotice = null;
        string sourceKey;

        var isExplicitRefresh = message.MessageChain?.Text.Contains("更新群榜", StringComparison.Ordinal) == true;
        if (!isExplicitRefresh &&
            MaiMaiPlayerScoreCache.Default.TryGetCachedPlayerScores($"qq:{player.Qq}", out var cached) &&
            (cached.Scope.Equals("all_scores", StringComparison.OrdinalIgnoreCase) ||
             cached.Scope.Equals("full", StringComparison.OrdinalIgnoreCase)) &&
            cached.Scores.Count > 0 &&
            nowUtc - cached.FetchedAt <= TimeSpan.FromMinutes(5))
        {
            proberNickname = cached.Nickname;
            scores = cached.Scores.ToDictionary(kv => kv.Key, kv => kv.Value);
            sourceKey = string.IsNullOrWhiteSpace(cached.Source)
                ? SourceKeyFromProber(FallbackDataFetcher.InferSource(player.Fetcher))
                : cached.Source;
        }
        else
        {
            var fetchResult = await FallbackDataFetcher.GetScoresWithFallbackAsync(
                player,
                ResolveFallbackFetcher(player),
                lastKnownRating: prevSnapshot?.Rating,
                ratingSelector: data => CalculateB50RatingFromScores(data.Scores));

            (proberNickname, scores) = fetchResult.Value;
            usedFallback = fetchResult.UsedFallback;
            fallbackNotice = fetchResult.FallbackNotice;
            sourceKey = SourceKeyFromProber(fetchResult.ActualSource);
        }

        if (!usedFallback && qq > 0)
        {
            var rating = CalculateB50RatingFromScores(scores);
            var doc = PlayerSnapshotStore.BuildMaiMaiDocument(qq, scores.Values, rating, nowUtc, source: sourceKey);
            await snapshotStore.SaveAsync(doc, forceWrite: true);
        }

        var displayName = ResolveGroupDisplayName(message, proberNickname);
        var joinResult = await groupStore.JoinAsync(groupId, qq, displayName);
        if (joinResult.IsBanned)
        {
            message.Reply("你已被本群管理员移出舞萌群排行，如需重新加入请联系群主或管理员发送「mai 恢复群榜 @你」");
            return MarisaPluginTaskState.CompletedTask;
        }

        var chartCount = scores.Count;
        var summary = joinResult.IsNewMember
            ? $"已加入本群舞萌群排行（已同步 {chartCount} 张谱面成绩）"
            : $"已更新本群舞萌群排行成绩（已同步 {chartCount} 张谱面成绩）";
        var hint = usedFallback && !string.IsNullOrWhiteSpace(fallbackNotice)
            ? $"\n⚠ {fallbackNotice}（本次未写入新快照，稍后可发送「mai 更新群榜」同步）\n发送「mai 退出群榜」可随时退出。"
            : "\n发送「mai 群排行 <歌名>」即可查看榜单，发送「mai 退出群榜」可随时退出。";

        message.Reply(summary + hint);
        return MarisaPluginTaskState.CompletedTask;
    }

    [MarisaPluginDoc("退出本群舞萌单曲排行")]
    [MarisaPluginCommand(true, "退出群榜")]
    private async Task<MarisaPluginTaskState> LeaveGroupRank(Message message)
    {
        RegisterActiveInstance();

        if (message.Type != MessageType.GroupMessage || message.GroupInfo is null)
        {
            message.Reply("退出群榜仅支持在群聊中使用");
            return MarisaPluginTaskState.CompletedTask;
        }

        var groupStore = GroupRankStore ?? MaiGroupRankStore.Default;
        var result = await groupStore.LeaveAsync(message.GroupInfo.Id, message.Sender.Id);

        if (result.Left)
        {
            message.Reply("已退出本群舞萌群排行，后续可随时发送「mai 加入群榜」重新加入。");
        }
        else if (result.IsBanned)
        {
            message.Reply("你已被本群管理员移出舞萌群排行，当前不在榜单中。");
        }
        else
        {
            message.Reply("你目前尚未加入本群舞萌群排行。");
        }

        return MarisaPluginTaskState.CompletedTask;
    }

    [MarisaPluginDoc("将成员移出本群舞萌单曲排行并禁止自助重加（仅群主/管理员）", "@某人")]
    [MarisaPluginCommand("踢出群榜")]
    [MarisaPluginTrigger(typeof(MaiMaiDx), nameof(KickGroupRankTrigger),
        MessageType.GroupMessage | MessageType.FriendMessage | MessageType.TempMessage)]
    private async Task<MarisaPluginTaskState> KickGroupRank(Message message)
    {
        RegisterActiveInstance();

        if (message.Type != MessageType.GroupMessage || message.GroupInfo is null)
        {
            message.Reply("踢出群榜仅支持在群聊中使用");
            return MarisaPluginTaskState.CompletedTask;
        }

        if (!IsGroupAdminOrOwner(message))
        {
            message.Reply("仅群主或管理员可以执行「mai 踢出群榜」");
            return MarisaPluginTaskState.CompletedTask;
        }

        var targets = message.EffectiveAtTargets(GetBotSelfId());
        if (targets.Count == 0)
        {
            message.Reply("请 @ 要踢出群榜的成员，例如「mai 踢出群榜 @某人」");
            return MarisaPluginTaskState.CompletedTask;
        }

        var targetQq = targets[0];
        var groupStore = GroupRankStore ?? MaiGroupRankStore.Default;
        var result = await groupStore.KickAsync(message.GroupInfo.Id, targetQq);

        if (result.AlreadyBanned)
        {
            message.Reply("该成员此前已被踢出本群舞萌群排行，如需恢复请发送「mai 恢复群榜 @对方」。");
        }
        else
        {
            message.Reply(
                new MessageDataText("已将"),
                new MessageDataAt(targetQq),
                new MessageDataText("移出本群舞萌群排行并禁止自助重加，如需恢复请发送「mai 恢复群榜 @对方」。"));
        }

        return MarisaPluginTaskState.CompletedTask;
    }

    [MarisaPluginDoc("解除成员的群排行限制，允许其重新加入（仅群主/管理员）", "@某人")]
    [MarisaPluginCommand("恢复群榜")]
    [MarisaPluginTrigger(typeof(MaiMaiDx), nameof(RestoreGroupRankTrigger),
        MessageType.GroupMessage | MessageType.FriendMessage | MessageType.TempMessage)]
    private async Task<MarisaPluginTaskState> RestoreGroupRank(Message message)
    {
        RegisterActiveInstance();

        if (message.Type != MessageType.GroupMessage || message.GroupInfo is null)
        {
            message.Reply("恢复群榜仅支持在群聊中使用");
            return MarisaPluginTaskState.CompletedTask;
        }

        if (!IsGroupAdminOrOwner(message))
        {
            message.Reply("仅群主或管理员可以执行「mai 恢复群榜」");
            return MarisaPluginTaskState.CompletedTask;
        }

        var targets = message.EffectiveAtTargets(GetBotSelfId());
        if (targets.Count == 0)
        {
            message.Reply("请 @ 要恢复群榜权限的成员，例如「mai 恢复群榜 @某人」");
            return MarisaPluginTaskState.CompletedTask;
        }

        var targetQq = targets[0];
        var groupStore = GroupRankStore ?? MaiGroupRankStore.Default;
        var result = await groupStore.RestoreAsync(message.GroupInfo.Id, targetQq);

        if (result.Unbanned)
        {
            message.Reply(
                new MessageDataText("已恢复"),
                new MessageDataAt(targetQq),
                new MessageDataText("的舞萌群排行权限，对方发送「mai 加入群榜」即可重新入榜。"));
        }
        else if (result.IsCurrentlyActive)
        {
            message.Reply("该成员当前已在群榜中且未被限制。");
        }
        else
        {
            message.Reply("该成员未被群榜限制，可直接发送「mai 加入群榜」加入。");
        }

        return MarisaPluginTaskState.CompletedTask;
    }

    #endregion

}
