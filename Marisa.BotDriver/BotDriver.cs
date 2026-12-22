using System.Reflection;
using Marisa.BotDriver.DI;
using Marisa.BotDriver.DI.Message;
using Marisa.BotDriver.Entity.Message;
using Marisa.BotDriver.Plugin;
using Marisa.BotDriver.Plugin.Attributes;
using Microsoft.Extensions.DependencyInjection;
using NLog;
using Polly;
using Polly.Timeout;

namespace Marisa.BotDriver;

public abstract class BotDriver
{
    public const string DefaultAckEmojiId = "66";

    private readonly IEnumerable<MarisaPluginBase> _pluginsAll;
    protected readonly MessageSenderProvider MessageSenderProvider;
    protected readonly MessageQueueProvider MessageQueueProvider;
    protected readonly MessageDispatcher MessageDispatcher;
    protected readonly Logger Logger = LogManager.GetCurrentClassLogger();
    private readonly CancellationTokenSource _shutdown = new();

    protected BotDriver(
        IServiceProvider serviceProvider,
        IEnumerable<MarisaPluginBase> pluginsAll,
        DictionaryProvider dict,
        MessageSenderProvider messageSenderProvider,
        MessageQueueProvider messageQueueProvider)
    {
        _pluginsAll = pluginsAll;
        MessageSenderProvider = messageSenderProvider;
        MessageQueueProvider = messageQueueProvider;
        MessageDispatcher = new MessageDispatcher(pluginsAll, serviceProvider, dict);
        MessageSenderProvider.SetEmojiLikeHandler(SetMessageEmojiLikeAsync);
    }

    protected CancellationToken ShutdownToken => _shutdown.Token;

    /// <summary>
    /// 配置依赖注入
    /// </summary>
    /// <param name="types">一堆插件的类型</param>
    /// <returns>ServiceCollection</returns>
    protected static IServiceCollection Config(Type[] types)
    {
        var sc = new ServiceCollection()
            .AddSingleton(TimeProvider.System)
            .AddScoped(p => p)
            .AddScoped(p => (ServiceProvider)p)
            .AddScoped<DictionaryProvider>()
            .AddScoped<MessageQueueProvider>()
            .AddScoped<MessageSenderProvider>();

        var plugins = types
            .Where(t => t.GetCustomAttribute<MarisaPluginAttribute>(true) is not null)
            .Where(t => t.GetCustomAttribute<MarisaPluginDisabledAttribute>(false) is null)
            .OrderByDescending(t => t.GetCustomAttribute<MarisaPluginAttribute>()!.Priority);

        var logger = LogManager.GetCurrentClassLogger();

        foreach (var plugin in plugins)
        {
            logger.Info($"Enabled plugin: `{plugin}`");
            sc.AddScoped(typeof(MarisaPluginBase), plugin);
        }

        return sc;
    }

    /// <summary>
    /// 处理消息的默认实现
    /// </summary>
    /// <exception cref="Exception"></exception>
    protected virtual async Task ProcMessage()
    {
        try
        {
            while (await MessageQueueProvider.RecvQueue.Reader.WaitToReadAsync(ShutdownToken))
            {
                var message = await MessageQueueProvider.RecvQueue.Reader.ReadAsync(ShutdownToken);
                _ = ProcMessageStep(message);
            }
        }
        catch (OperationCanceledException) when (ShutdownToken.IsCancellationRequested)
        {
            return;
        }

        Logger.Fatal("Message processing task exited unexpectedly");
    }

    protected async Task ProcMessageStep(Message message)
    {
        try
        {
            var res = await Policy.TimeoutAsync(TimeSpan.FromMinutes(10), TimeoutStrategy.Pessimistic).ExecuteAndCaptureAsync(async () =>
            {
                Logger.Info("{0}", message.ToString());
                var toInvoke = MessageDispatcher.Dispatch(message);

                foreach (var (plugin, method, m2) in toInvoke)
                {
                    var state = await MessageDispatcher.Invoke(plugin, method, m2);

                    if (state == MarisaPluginTaskState.CompletedTask) break;
                }
            });

            if (res.Outcome != OutcomeType.Failure) return;

            if (res.FinalException is TimeoutRejectedException)
            {
                message.Reply("Cancelled due to timeout (10min)");
                Logger.Error("Handler timed out. Caused by message: {0}", message);
            }
            else
            {
                // 分发/触发匹配阶段（不在 DependencyInjectInvoke 的 try/catch 内）抛出的异常：
                // 记录而非抛回无人 await 的任务，否则会被静默丢弃
                Logger.Error(res.FinalException, "Dispatch failed. Caused by message: {0}", message);
            }
        }
        catch (Exception e)
        {
            // 兜底：本任务是即发即弃的，任何逃逸异常都必须在此消化，避免成为未观测异常
            Logger.Error(e, "Unexpected error while processing message: {0}", message);
        }
    }

    /// <summary>
    /// 从服务器拉取消息并更新接收队列
    /// </summary>
    protected abstract Task RecvMessage();

    /// <summary>
    /// 从接收队列接收消息并发送到服务器
    /// </summary>
    protected abstract Task SendMessage();

    private static readonly IReadOnlySet<long> EmptyFriendIds = new HashSet<long>();

    public virtual Task<Message?> GetMessageAsync(long messageId, CancellationToken cancellationToken = default)
        => Task.FromResult<Message?>(null);

    public virtual Task<IReadOnlyList<ForwardedMessageNode>?> GetForwardMessagesAsync(string forwardId, CancellationToken cancellationToken = default)
        => Task.FromResult<IReadOnlyList<ForwardedMessageNode>?>(null);

    /// <summary>
    ///     查询指定 QQ 是否在 Bot 的好友白名单中。
    ///     仅在明确确认是好友时返回 true；未实现或拉取失败时保守返回 false，防止对非好友主动私发触发风控。
    /// </summary>
    public virtual Task<bool> IsFriendAsync(long userId, CancellationToken cancellationToken = default)
        => Task.FromResult(false);

    /// <summary>
    ///     获取当前缓存的 Bot 好友 QQ 白名单快照；未实现或拉取失败时返回空集合。
    /// </summary>
    public virtual Task<IReadOnlySet<long>> GetFriendIdsAsync(bool forceRefresh = false, CancellationToken cancellationToken = default)
        => Task.FromResult(EmptyFriendIds);

    /// <summary>
    ///     调用 OneBot/NapCat 扩展接口 set_msg_emoji_like 对群消息回应表情。
    ///     默认空实现；覆盖实现应静默消化不支持/风控等异常，绝不阻断主流程。
    /// </summary>
    public virtual Task SetMessageEmojiLikeAsync(long messageId, string emojiId = DefaultAckEmojiId, bool set = true, CancellationToken cancellationToken = default)
        => Task.CompletedTask;

    /// <summary>
    /// 登录
    /// </summary>
    /// <returns></returns>
    public virtual Task Login()
    {
        throw new NotImplementedException();
    }

    /// <summary>
    /// 调用bot的默认实现
    /// </summary>
    public virtual async Task Invoke()
    {
        await Task.WhenAll(
            Task.WhenAll(_pluginsAll.Select(p => p.BackgroundService(ShutdownToken))),
            RecvMessage(), SendMessage(), ProcMessage()
        );
    }

    public virtual void Stop()
    {
        if (_shutdown.IsCancellationRequested)
        {
            return;
        }

        _shutdown.Cancel();
    }
}
