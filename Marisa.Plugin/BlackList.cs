using Marisa.BotDriver.DI;
using Marisa.Database;
using Marisa.Database.Entity;
using BlackListEntity = Marisa.Database.Entity.BlackList;

namespace Marisa.Plugin;

[MarisaPluginNoDoc]
[MarisaPlugin(PluginPriority.BlackList)]
[MarisaPluginTrigger(nameof(MarisaPluginTrigger.AlwaysTrueTrigger))]
public class BlackList : MarisaPluginBase
{
    private static readonly object CacheLock = new();
    private static readonly HashSet<long> Cache = new();
    private static bool _cacheInitialized;

    public static void ResetCache()
    {
        lock (CacheLock)
        {
            Cache.Clear();
            _cacheInitialized = false;
        }
    }

    private static void EnsureCacheInitializedLocked()
    {
        if (_cacheInitialized) return;

        using var realm = BotDbContext.OpenRealm();
        foreach (var b in realm.All<BlackListEntity>())
        {
            Cache.Add(b.UId);
        }

        _cacheInitialized = true;
    }

    [MarisaPluginTrigger(nameof(MarisaPluginTrigger.AlwaysTrueTrigger))]
    private static Task<MarisaPluginTaskState> Handler(Message message)
    {
        var u = message.Sender.Id;

        lock (CacheLock)
        {
            EnsureCacheInitializedLocked();
            if (Cache.Contains(u)) return Task.FromResult(MarisaPluginTaskState.CompletedTask);
        }

        return Task.FromResult(MarisaPluginTaskState.NoResponse); // 插件不处理这条消息，等于不ban
    }

    [MarisaPluginCommand(":ban")]
    private static MarisaPluginTaskState Ban(Message message, DictionaryProvider? provider = null)
    {
        var commanders = ConfigurationManager.Configuration.Commander;

        if (!commanders.Contains(message.Sender.Id))
        {
            message.Reply("你没有资格。");
            return MarisaPluginTaskState.CompletedTask;
        }

        if (!TryGetId(message, GetBotQq(provider), out var qq))
        {
            return MarisaPluginTaskState.CompletedTask;
        }

        lock (CacheLock)
        {
            EnsureCacheInitializedLocked();
            using var realm = BotDbContext.OpenRealm();

            var alreadyExists = Cache.Contains(qq) || realm.All<BlackListEntity>().FirstOrDefault(b => b.UId == qq) is not null;
            Cache.Add(qq);

            if (!alreadyExists)
            {
                realm.Write(() => realm.AddWithAutoId(new BlackListEntity(qq)));
            }
        }

        message.Reply("好了");

        return MarisaPluginTaskState.CompletedTask;
    }

    [MarisaPluginCommand(":unban")]
    private static MarisaPluginTaskState UnBan(Message message, DictionaryProvider? provider = null)
    {
        var commanders = ConfigurationManager.Configuration.Commander;

        if (!commanders.Contains(message.Sender.Id))
        {
            message.Reply("你没有资格。");
            return MarisaPluginTaskState.CompletedTask;
        }

        if (!TryGetId(message, GetBotQq(provider), out var qq))
        {
            return MarisaPluginTaskState.CompletedTask;
        }

        var removed = false;
        lock (CacheLock)
        {
            EnsureCacheInitializedLocked();
            using var realm = BotDbContext.OpenRealm();

            var items = realm.All<BlackListEntity>().Where(b => b.UId == qq).ToList();
            if (items.Count > 0)
            {
                removed = true;
                realm.Write(() =>
                {
                    foreach (var item in items)
                    {
                        realm.Remove(item);
                    }
                });
            }

            if (Cache.Remove(qq))
            {
                removed = true;
            }
        }

        message.Reply(removed ? "好了" : "这个人不在黑名单里");

        return MarisaPluginTaskState.CompletedTask;
    }

    [MarisaPluginCommand("list", "ls")]
    [MarisaPluginSubCommand(nameof(Ban))]
    private static MarisaPluginTaskState BanList(Message message)
    {
        var commanders = ConfigurationManager.Configuration.Commander;

        if (!commanders.Contains(message.Sender.Id))
        {
            message.Reply("你没有资格。");
            return MarisaPluginTaskState.CompletedTask;
        }

        List<long> ids;
        lock (CacheLock)
        {
            EnsureCacheInitializedLocked();
            using var realm = BotDbContext.OpenRealm();
            ids = realm.All<BlackListEntity>()
                .ToList()
                .Select(b => b.UId)
                .Distinct()
                .OrderBy(id => id)
                .ToList();
        }

        message.Reply(ids.Count == 0 ? "黑名单为空" : string.Join("\n", ids));
        return MarisaPluginTaskState.CompletedTask;
    }

    private static long GetBotQq(DictionaryProvider? provider)
    {
        if (provider is not null && provider.ContainsKey("QQ"))
        {
            return Convert.ToInt64(provider["QQ"]);
        }

        return 0;
    }

    private static bool TryGetId(Message message, long botQq, out long qq)
    {
        var targets = message.EffectiveAtTargets(botQq);
        if (targets.Count > 0)
        {
            qq = targets[0];
            return true;
        }

        if (long.TryParse(message.Command.Trim().Span, out qq))
        {
            return true;
        }

        message.Reply("错误的命令格式");
        return false;
    }
}
