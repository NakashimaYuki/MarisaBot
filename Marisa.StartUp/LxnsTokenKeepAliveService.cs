using Marisa.Configuration;
using Marisa.Plugin.Shared.Lxns;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using NLog;

namespace Marisa.StartUp;

public sealed record LxnsKeepAliveSweepResult(
    int Total,
    int Refreshed,
    int Fresh,
    int Revoked,
    int TransientErrors,
    bool SkippedUnconfigured = false);

public sealed class LxnsTokenKeepAliveService : BackgroundService
{
    public static readonly TimeSpan DefaultInitialDelay = TimeSpan.FromMinutes(2);
    public static readonly TimeSpan DefaultSweepInterval = TimeSpan.FromHours(12);
    public static readonly TimeSpan DefaultRefreshMinAge = TimeSpan.FromHours(48);
    public static readonly TimeSpan DefaultPacingDelay = TimeSpan.FromSeconds(1);

    private static readonly Logger Logger = LogManager.GetCurrentClassLogger();

    private readonly TimeSpan _initialDelay;
    private readonly TimeSpan _sweepInterval;
    private readonly TimeSpan _refreshMinAge;
    private readonly TimeSpan _pacingDelay;
    private readonly TimeProvider _timeProvider;

    [ActivatorUtilitiesConstructor]
    public LxnsTokenKeepAliveService()
        : this(null, null, null, null, null)
    {
    }

    public LxnsTokenKeepAliveService(
        TimeSpan? initialDelay = null,
        TimeSpan? sweepInterval = null,
        TimeSpan? refreshMinAge = null,
        TimeSpan? pacingDelay = null,
        TimeProvider? timeProvider = null)
    {
        _initialDelay = initialDelay ?? DefaultInitialDelay;
        _sweepInterval = sweepInterval ?? DefaultSweepInterval;
        _refreshMinAge = refreshMinAge ?? DefaultRefreshMinAge;
        _pacingDelay = pacingDelay ?? DefaultPacingDelay;
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    public async Task<LxnsKeepAliveSweepResult> RunSweepOnceAsync(CancellationToken cancellationToken = default)
    {
        if (!IsLxnsOauthConfigured())
        {
            Logger.Debug("Lxns OAuth keep-alive sweep skipped: lxns.oauth.clientId is empty.");
            return new LxnsKeepAliveSweepResult(0, 0, 0, 0, 0, SkippedUnconfigured: true);
        }

        var targets = LxnsTokenStore.ListAllSnapshots()
            .Where(static snap => snap.HasRefreshToken)
            .ToList();

        var refreshed = 0;
        var fresh = 0;
        var revoked = 0;
        var transientErrors = 0;

        for (var i = 0; i < targets.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var snap = targets[i];
            var triggeredNetwork = false;

            try
            {
                var status = await LxnsTokenStore.KeepAliveRefreshAsync(
                    snap.Qq,
                    _refreshMinAge,
                    _timeProvider,
                    cancellationToken);

                switch (status)
                {
                    case LxnsKeepAliveStatus.Refreshed:
                        refreshed++;
                        triggeredNetwork = true;
                        break;
                    case LxnsKeepAliveStatus.SkippedFresh:
                        fresh++;
                        break;
                    case LxnsKeepAliveStatus.RevokedRemoved:
                        revoked++;
                        triggeredNetwork = true;
                        break;
                    case LxnsKeepAliveStatus.TransientError:
                        transientErrors++;
                        triggeredNetwork = true;
                        break;
                    case LxnsKeepAliveStatus.Missing:
                        break;
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                transientErrors++;
                triggeredNetwork = true;
                Logger.Warn("Lxns OAuth keep-alive sweep item failed with unexpected {0}.", ex.GetType().Name);
            }

            if (triggeredNetwork && i < targets.Count - 1 && _pacingDelay > TimeSpan.Zero)
            {
                await Task.Delay(_pacingDelay, _timeProvider, cancellationToken);
            }
        }

        var result = new LxnsKeepAliveSweepResult(
            Total: targets.Count,
            Refreshed: refreshed,
            Fresh: fresh,
            Revoked: revoked,
            TransientErrors: transientErrors);

        Logger.Info(
            "Lxns OAuth keep-alive sweep finished: total={0}, refreshed={1}, fresh={2}, revoked={3}, transientErrors={4}",
            result.Total,
            result.Refreshed,
            result.Fresh,
            result.Revoked,
            result.TransientErrors);

        return result;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            if (_initialDelay > TimeSpan.Zero)
            {
                await Task.Delay(_initialDelay, _timeProvider, stoppingToken);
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
                    Logger.Warn("Lxns OAuth keep-alive background loop caught unexpected {0}.", ex.GetType().Name);
                }

                if (_sweepInterval <= TimeSpan.Zero)
                {
                    break;
                }

                await Task.Delay(_sweepInterval, _timeProvider, stoppingToken);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Normal graceful shutdown
        }
    }

    private static bool IsLxnsOauthConfigured()
    {
        try
        {
            var config = ConfigurationManager.TryGetConfiguration();
            return !string.IsNullOrWhiteSpace(config?.Lxns?.Oauth?.ClientId);
        }
        catch (MissingConfigurationException)
        {
            return false;
        }
    }
}
