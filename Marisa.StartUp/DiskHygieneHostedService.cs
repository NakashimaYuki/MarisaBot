using Marisa.Configuration;
using Marisa.Database;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using NLog;
using Realms;

namespace Marisa.StartUp;

public sealed class DiskHygieneOptions
{
    public IReadOnlyList<string> TempDirectories { get; init; } = [];
    public IReadOnlyList<string> SysTempDirectories { get; init; } = [];
    public IReadOnlyList<string> LogDirectories { get; init; } = [];
    public string BackupDirectory { get; init; } = Path.Combine(@"E:\MarisaBot-data", "backups");
    public TimeSpan B64Retention { get; init; } = TimeSpan.FromDays(14);
    public TimeSpan SysTempRetention { get; init; } = TimeSpan.FromHours(24);
    public TimeSpan LogRetention { get; init; } = TimeSpan.FromDays(14);
    public TimeSpan BackupRetention { get; init; } = TimeSpan.FromDays(14);
    public int MinBackupsToKeep { get; init; } = 3;
    public TimeSpan InitialDelay { get; init; } = TimeSpan.FromMinutes(3);
    public TimeSpan SweepInterval { get; init; } = TimeSpan.FromHours(6);

    public static DiskHygieneOptions CreateDefault(string? dataRoot, string baseDirectory, string? configuredTempPath = null)
    {
        var tempDirs = new List<string>();
        var sysTempDirs = new List<string>();
        var logDirs = new List<string>();

        static void AddUnique(List<string> list, string? path)
        {
            if (string.IsNullOrWhiteSpace(path))
            {
                return;
            }

            var full = Path.GetFullPath(path);
            if (!list.Any(existing => string.Equals(existing, full, StringComparison.OrdinalIgnoreCase)))
            {
                list.Add(full);
            }
        }

        if (!string.IsNullOrWhiteSpace(configuredTempPath))
        {
            AddUnique(tempDirs, configuredTempPath);
            AddUnique(sysTempDirs, Path.Combine(configuredTempPath, "sys-temp"));
        }

        if (!string.IsNullOrWhiteSpace(dataRoot))
        {
            var dataTemp = Path.Combine(dataRoot, "temp");
            AddUnique(tempDirs, dataTemp);
            AddUnique(sysTempDirs, Path.Combine(dataTemp, "sys-temp"));
            AddUnique(logDirs, Path.Combine(dataRoot, "logs"));
        }

        AddUnique(logDirs, Path.Combine(baseDirectory, "logs"));

        var backupRoot = !string.IsNullOrWhiteSpace(dataRoot)
            ? dataRoot
            : @"E:\MarisaBot-data";

        return new DiskHygieneOptions
        {
            TempDirectories = tempDirs,
            SysTempDirectories = sysTempDirs,
            LogDirectories = logDirs,
            BackupDirectory = Path.Combine(backupRoot, "backups")
        };
    }
}

public sealed record DiskHygieneSweepResult(
    int DeletedB64Files,
    int DeletedWebContextFiles,
    int DeletedSysTempItems,
    int DeletedLogFiles,
    long FreedBytes,
    bool BackupCreated,
    bool BackupSkippedRecent,
    int PrunedBackups);

public sealed class DiskHygieneHostedService : BackgroundService
{
    private static readonly Logger Logger = LogManager.GetCurrentClassLogger();

    private readonly DiskHygieneOptions _options;
    private readonly TimeProvider _timeProvider;
    private readonly Action<string>? _realmBackupWriter;
    private readonly object _stateLock = new();

    private DateTimeOffset? _lastSweepUtc;
    private DateTimeOffset? _lastBackupUtc;
    private string _lastBackupStatus = "pending";

    [ActivatorUtilitiesConstructor]
    public DiskHygieneHostedService(DiskHygieneOptions options)
        : this(options, null, null)
    {
    }

    public DiskHygieneHostedService(
        DiskHygieneOptions options,
        TimeProvider? timeProvider = null,
        Action<string>? realmBackupWriter = null)
    {
        _options = options;
        _timeProvider = timeProvider ?? TimeProvider.System;
        _realmBackupWriter = realmBackupWriter;
    }

    public (DateTimeOffset? LastSweepUtc, DateTimeOffset? LastBackupUtc, string LastBackupStatus) GetStatusSnapshot()
    {
        lock (_stateLock)
        {
            return (_lastSweepUtc, _lastBackupUtc, _lastBackupStatus);
        }
    }

    public async Task<DiskHygieneSweepResult> RunSweepOnceAsync(CancellationToken cancellationToken = default)
    {
        var nowUtc = _timeProvider.GetUtcNow();
        var b64Cutoff = nowUtc - _options.B64Retention;
        var sysTempCutoff = nowUtc - _options.SysTempRetention;
        var logCutoff = nowUtc - _options.LogRetention;

        var deletedB64 = 0;
        var deletedWebContext = 0;
        var deletedSysTemp = 0;
        var deletedLogs = 0;
        long freedBytes = 0;

        foreach (var tempDir in _options.TempDirectories)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var (b64Count, b64Bytes) = DeleteExpiredFiles(tempDir, "*.b64", b64Cutoff, cancellationToken);
            deletedB64 += b64Count;
            freedBytes += b64Bytes;

            var webContextDir = Path.Combine(tempDir, "WebContextHistory");
            var (wcCount, wcBytes) = DeleteExpiredFiles(webContextDir, "*", b64Cutoff, cancellationToken);
            deletedWebContext += wcCount;
            freedBytes += wcBytes;
        }

        foreach (var sysTempDir in _options.SysTempDirectories)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var (stCount, stBytes) = DeleteExpiredDirectoryEntries(sysTempDir, sysTempCutoff, cancellationToken);
            deletedSysTemp += stCount;
            freedBytes += stBytes;
        }

        foreach (var logDir in _options.LogDirectories)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var (logCount, logBytes) = DeleteExpiredFiles(logDir, "*.log", logCutoff, cancellationToken);
            deletedLogs += logCount;
            freedBytes += logBytes;
        }

        var (backupCreated, backupSkippedRecent, prunedBackups) =
            await Task.Run(() => RunDailyRealmBackup(nowUtc, cancellationToken), cancellationToken);

        lock (_stateLock)
        {
            _lastSweepUtc = nowUtc;
        }

        var result = new DiskHygieneSweepResult(
            DeletedB64Files: deletedB64,
            DeletedWebContextFiles: deletedWebContext,
            DeletedSysTempItems: deletedSysTemp,
            DeletedLogFiles: deletedLogs,
            FreedBytes: freedBytes,
            BackupCreated: backupCreated,
            BackupSkippedRecent: backupSkippedRecent,
            PrunedBackups: prunedBackups);

        Logger.Info(
            "Disk hygiene sweep finished: b64={0}, webContext={1}, sysTemp={2}, logs={3}, freed={4:F2} MB, backupCreated={5}, backupSkippedRecent={6}, prunedBackups={7}",
            result.DeletedB64Files,
            result.DeletedWebContextFiles,
            result.DeletedSysTempItems,
            result.DeletedLogFiles,
            result.FreedBytes / (1024.0 * 1024.0),
            result.BackupCreated,
            result.BackupSkippedRecent,
            result.PrunedBackups);

        return result;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            if (_options.InitialDelay > TimeSpan.Zero)
            {
                await Task.Delay(_options.InitialDelay, _timeProvider, stoppingToken);
            }

            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    await RunSweepOnceAsync(stoppingToken);
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    break;
                }
                catch (Exception ex)
                {
                    Logger.Warn(ex, "Disk hygiene background sweep failed unexpectedly; will retry on next cycle.");
                }

                if (_options.SweepInterval <= TimeSpan.Zero)
                {
                    break;
                }

                await Task.Delay(_options.SweepInterval, _timeProvider, stoppingToken);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Normal graceful shutdown.
        }
    }

    private (bool BackupCreated, bool BackupSkippedRecent, int PrunedBackups) RunDailyRealmBackup(
        DateTimeOffset nowUtc,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (string.IsNullOrWhiteSpace(_options.BackupDirectory))
        {
            return (false, true, 0);
        }

        try
        {
            Directory.CreateDirectory(_options.BackupDirectory);
            CleanupStaleTempBackups(_options.BackupDirectory);

            var localDateStamp = nowUtc.ToLocalTime().ToString("yyyyMMdd");
            var todayPrefix = $"bot-{localDateStamp}";
            var existingToday = Directory.EnumerateFiles(_options.BackupDirectory, $"{todayPrefix}*.db.bak", SearchOption.TopDirectoryOnly)
                .Select(path => new FileInfo(path))
                .Where(info => info.Exists && info.Length > 0)
                .OrderByDescending(info => info.LastWriteTimeUtc)
                .FirstOrDefault();

            if (existingToday is not null)
            {
                lock (_stateLock)
                {
                    _lastBackupUtc ??= new DateTimeOffset(existingToday.LastWriteTimeUtc, TimeSpan.Zero);
                    _lastBackupStatus = "ok";
                }

                var prunedExisting = PruneExpiredBackups(_options.BackupDirectory, nowUtc);
                return (false, true, prunedExisting);
            }

            var targetName = $"bot-{localDateStamp}.db.bak";
            var targetPath = Path.Combine(_options.BackupDirectory, targetName);
            var tempPath = Path.Combine(_options.BackupDirectory, $"{targetName}.{Guid.NewGuid():N}.tmp");

            try
            {
                if (_realmBackupWriter is not null)
                {
                    _realmBackupWriter(tempPath);
                }
                else
                {
                    WriteRealmHotCopy(tempPath);
                }

                var writtenInfo = new FileInfo(tempPath);
                if (!writtenInfo.Exists || writtenInfo.Length == 0)
                {
                    throw new IOException("Realm WriteCopy produced an empty backup file.");
                }

                File.Move(tempPath, targetPath, overwrite: true);
            }
            catch
            {
                TryDeleteFile(tempPath);
                throw;
            }

            lock (_stateLock)
            {
                _lastBackupUtc = nowUtc;
                _lastBackupStatus = "ok";
            }

            var pruned = PruneExpiredBackups(_options.BackupDirectory, nowUtc);
            Logger.Info("Created daily Realm WriteCopy hot backup '{0}' (pruned={1}).", targetName, pruned);
            return (true, false, pruned);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            lock (_stateLock)
            {
                _lastBackupStatus = "failed";
            }

            Logger.Warn(ex, "Daily Realm WriteCopy hot backup failed.");
            return (false, false, 0);
        }
    }

    private static void WriteRealmHotCopy(string destinationPath)
    {
        // Only run if configuration is available and database exists.
        if (ConfigurationManager.TryGetConfiguration() is null)
        {
            throw new InvalidOperationException("Configuration is not available for Realm backup.");
        }

        using var realm = BotDbContext.OpenRealm();
        var backupConfig = new RealmConfiguration(destinationPath)
        {
            SchemaVersion = realm.Config.SchemaVersion
        };
        realm.WriteCopy(backupConfig);
    }

    private int PruneExpiredBackups(string backupDirectory, DateTimeOffset nowUtc)
    {
        var cutoff = nowUtc - _options.BackupRetention;
        var backups = Directory.EnumerateFiles(backupDirectory, "bot-*.db.bak", SearchOption.TopDirectoryOnly)
            .Select(path => new FileInfo(path))
            .Where(info => info.Exists)
            .OrderByDescending(info => info.LastWriteTimeUtc)
            .ToList();

        var pruned = 0;
        for (var i = _options.MinBackupsToKeep; i < backups.Count; i++)
        {
            var file = backups[i];
            if (file.LastWriteTimeUtc >= cutoff.UtcDateTime)
            {
                continue;
            }

            if (TryDeleteFile(file.FullName))
            {
                pruned++;
            }
        }

        return pruned;
    }

    private static void CleanupStaleTempBackups(string backupDirectory)
    {
        foreach (var tmp in Directory.EnumerateFiles(backupDirectory, "bot-*.tmp", SearchOption.TopDirectoryOnly))
        {
            TryDeleteFile(tmp);
        }
    }

    private static (int Count, long FreedBytes) DeleteExpiredFiles(
        string rootDir,
        string searchPattern,
        DateTimeOffset cutoffUtc,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(rootDir) || !Directory.Exists(rootDir))
        {
            return (0, 0);
        }

        var count = 0;
        long bytes = 0;

        IEnumerable<string> files;
        try
        {
            files = Directory.EnumerateFiles(rootDir, searchPattern, SearchOption.AllDirectories);
        }
        catch
        {
            return (0, 0);
        }

        foreach (var filePath in files)
        {
            cancellationToken.ThrowIfCancellationRequested();

            try
            {
                var fileName = Path.GetFileName(filePath);
                // Hard guardrail: never delete database or lock files under any circumstance.
                if (fileName.StartsWith("bot.db", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var info = new FileInfo(filePath);
                if (!info.Exists || info.LastWriteTimeUtc >= cutoffUtc.UtcDateTime)
                {
                    continue;
                }

                var len = info.Length;
                info.Delete();
                count++;
                bytes += len;
            }
            catch
            {
                // Skip locked or concurrently deleted files.
            }
        }

        return (count, bytes);
    }

    private static (int Count, long FreedBytes) DeleteExpiredDirectoryEntries(
        string rootDir,
        DateTimeOffset cutoffUtc,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(rootDir) || !Directory.Exists(rootDir))
        {
            return (0, 0);
        }

        var count = 0;
        long bytes = 0;

        IEnumerable<string> entries;
        try
        {
            entries = Directory.EnumerateFileSystemEntries(rootDir);
        }
        catch
        {
            return (0, 0);
        }

        foreach (var entryPath in entries)
        {
            cancellationToken.ThrowIfCancellationRequested();

            try
            {
                if (Directory.Exists(entryPath))
                {
                    var dirInfo = new DirectoryInfo(entryPath);
                    if (dirInfo.LastWriteTimeUtc >= cutoffUtc.UtcDateTime)
                    {
                        continue;
                    }

                    var dirBytes = MeasureDirectorySizeSafe(entryPath);
                    dirInfo.Delete(recursive: true);
                    count++;
                    bytes += dirBytes;
                }
                else if (File.Exists(entryPath))
                {
                    var fileInfo = new FileInfo(entryPath);
                    if (fileInfo.LastWriteTimeUtc >= cutoffUtc.UtcDateTime)
                    {
                        continue;
                    }

                    var len = fileInfo.Length;
                    fileInfo.Delete();
                    count++;
                    bytes += len;
                }
            }
            catch
            {
                // Active headless browser profiles or locked files are expected; skip safely.
            }
        }

        return (count, bytes);
    }

    private static long MeasureDirectorySizeSafe(string dirPath)
    {
        long total = 0;
        try
        {
            foreach (var file in Directory.EnumerateFiles(dirPath, "*", SearchOption.AllDirectories))
            {
                try
                {
                    total += new FileInfo(file).Length;
                }
                catch
                {
                    // Ignore unreadable entries.
                }
            }
        }
        catch
        {
            // Ignore enumeration errors.
        }

        return total;
    }

    private static bool TryDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
                return true;
            }
        }
        catch
        {
            // Ignore cleanup failure on locked/missing file.
        }

        return false;
    }
}
