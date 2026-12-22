using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using Marisa.Database.Entity;
using Marisa.Database.Entity.Plugin.Chunithm;
using Marisa.Database.Entity.Plugin.DivingFish;
using Marisa.Database.Entity.Plugin.Lxns;
using Marisa.Database.Entity.Plugin.MaiMaiDx;
using Marisa.Configuration;
using Realms;

namespace Marisa.Database;

public static class BotDbContext
{
    public const ulong CurrentSchemaVersion = 10;
    public static readonly TimeSpan UsageRecordRetention = TimeSpan.FromDays(30);

    public static string DatabasePath => ConfigurationManager.Configuration.DatabasePath;

    public static RealmConfiguration CreateConfiguration(string databasePath)
    {
        return new RealmConfiguration(databasePath)
        {
            SchemaVersion = CurrentSchemaVersion,
            MigrationCallback = MigrateRealm,
            ShouldCompactOnLaunch = ShouldCompactDatabase,
        };
    }

    public static Realm OpenRealm() => OpenRealm(DatabasePath);

    public static Realm OpenRealm(string databasePath)
    {
        var dbDirectory = Path.GetDirectoryName(databasePath);

        if (!string.IsNullOrWhiteSpace(dbDirectory))
        {
            Directory.CreateDirectory(dbDirectory);
        }

        return Realm.GetInstance(CreateConfiguration(databasePath));
    }

    public static void EnsureCreated()
    {
        using var realm = OpenRealm();
        PruneExpiredOpenAiUsageRecords(realm);
    }

    public static bool ShouldCompactDatabase(ulong totalBytes, ulong usedBytes)
    {
        const ulong minCompactBytes = 4UL * 1024 * 1024;
        return totalBytes >= minCompactBytes && usedBytes < totalBytes / 2;
    }

    public static int PruneExpiredOpenAiUsageRecords(
        Realm realm,
        DateTimeOffset? nowUtc = null,
        TimeSpan? retention = null)
    {
        var cutoff = (nowUtc ?? DateTimeOffset.UtcNow) - (retention ?? UsageRecordRetention);
        var expired = realm.All<OpenAiUsageRecord>()
            .Where(r => r.Timestamp < cutoff)
            .ToList();

        if (expired.Count == 0)
        {
            return 0;
        }

        if (realm.IsInTransaction)
        {
            foreach (var item in expired)
            {
                realm.Remove(item);
            }
        }
        else
        {
            realm.Write(() =>
            {
                foreach (var item in expired)
                {
                    realm.Remove(item);
                }
            });
        }

        return expired.Count;
    }

    private static void MigrateRealm(Migration migration, ulong oldSchemaVersion)
    {
        if (oldSchemaVersion >= CurrentSchemaVersion)
        {
            return;
        }

        if (oldSchemaVersion < 10 &&
            migration.OldRealm.Schema.TryFindObjectSchema(nameof(OpenAiUsageRecord), out var oldUsageSchema))
        {
            var hasOldSystemPrompt = oldUsageSchema.TryFindProperty("SystemPrompt", out _);
            var oldSystemPrompts = new Dictionary<long, string>();

            if (hasOldSystemPrompt)
            {
                foreach (var oldObj in migration.OldRealm.DynamicApi.All(nameof(OpenAiUsageRecord)))
                {
                    var id = oldObj.DynamicApi.Get<long>(nameof(OpenAiUsageRecord.Id));
                    var sysPrompt = oldObj.DynamicApi.Get<string>("SystemPrompt") ?? string.Empty;
                    oldSystemPrompts[id] = sysPrompt;
                }
            }

            foreach (var record in migration.NewRealm.All<OpenAiUsageRecord>())
            {
                if (string.IsNullOrEmpty(record.PromptHash) &&
                    oldSystemPrompts.TryGetValue(record.Id, out var oldSysPrompt))
                {
                    record.PromptHash = OpenAiUsageRecord.ComputePromptHash(oldSysPrompt);
                }

                record.PromptHash ??= string.Empty;
                record.Model ??= string.Empty;
                record.UserPrompt = OpenAiUsageRecord.TruncatePreview(record.UserPrompt);
                record.Output = OpenAiUsageRecord.TruncatePreview(record.Output);
                record.FallbackModel ??= string.Empty;
            }
        }
    }

    public static (int MaiMaiBinds, int ChunithmBinds, int DivingFishTokens, int LxnsTokens) GetBindingCounts()
    {
        using var realm = OpenRealm();
        return (
            realm.All<MaiMaiDxBind>().Count(),
            realm.All<ChunithmBind>().Count(),
            realm.All<DivingFishAuthToken>().Count(),
            realm.All<LxnsAuthToken>().Count()
        );
    }

    public static long NextId<T>(Realm realm) where T : class, IRealmObject, IHaveId
    {
        return (realm.All<T>()
            .OrderByDescending(t => t.Id)
            .FirstOrDefault()?.Id ?? 0L) + 1;
    }
}

public static class RealmExt
{
    public static T AddWithAutoId<T>(this Realm realm, T value) where T : class, IHaveId, IRealmObject
    {
        if (value.Id == 0)
        {
            value.Id = BotDbContext.NextId<T>(realm);
        }

        return realm.Add(value);
    }

    public static T FirstOrDefaultByUid<T>(this Realm realm, long uid) where T : class, IHaveId, IHaveUId, IRealmObject
    {
        return realm.All<T>().FirstOrDefault(t => t.UId == uid);
    }

    public static T InsertOrUpdateByUid<T>(this Realm realm, T value) where T : class, IHaveId, IHaveUId, IRealmObject
    {
        var existing = realm.FirstOrDefaultByUid<T>(value.UId);

        if (existing is null)
        {
            return realm.AddWithAutoId(value);
        }

        CopyWritableProperties(value, existing);
        return existing;
    }

    private static void CopyWritableProperties<T>(T source, T target)
    {
        foreach (var property in RealmEntityCache<T>.WritableProperties)
        {
            property.SetValue(target, property.GetValue(source));
        }
    }

    private static class RealmEntityCache<T>
    {
        public static readonly PropertyInfo[] WritableProperties = typeof(T)
            .GetProperties()
            .Where(x => x.CanRead && x.CanWrite && x.Name != nameof(IHaveId.Id))
            .ToArray();
    }
}
