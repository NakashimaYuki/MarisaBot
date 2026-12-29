using System.Net;
using System.Net.Http.Headers;
using Newtonsoft.Json;
using NLog;

namespace Marisa.Plugin.Shared.MaiMaiDx;

public sealed record DivingFishChartStat(
    long SongId,
    int LevelIndex,
    double FittedDifficulty,
    int? SampleCount = null,
    double? AverageAchievement = null);

public sealed record EffectiveChartDifficulty(
    long SongId,
    int LevelIndex,
    double OfficialConstant,
    double FittedDifficulty,
    double? DeltaDs,
    string Source,
    ChartDifficultySummary? StaticSummary = null,
    DivingFishChartStat? DivingFishStat = null)
{
    public bool IsFromStaticCatalog => string.Equals(Source, "difficulty_curves", StringComparison.Ordinal);
    public bool IsFromDivingFish => string.Equals(Source, "diving_fish_chart_stats", StringComparison.Ordinal);
    public int? SampleCount => StaticSummary?.SampleCount ?? DivingFishStat?.SampleCount;
    public double? AverageAchievement => DivingFishStat?.AverageAchievement;
}

public sealed class DivingFishChartStatsCatalog
{
    public const string StaticDifficultySource = "difficulty_curves";
    public const string DivingFishSource = "diving_fish_chart_stats";

    private readonly Dictionary<(long SongId, int LevelIndex), DivingFishChartStat> _charts;

    private DivingFishChartStatsCatalog(Dictionary<(long SongId, int LevelIndex), DivingFishChartStat> charts)
    {
        _charts = charts;
    }

    public static DivingFishChartStatsCatalog Empty { get; } = new([]);

    public int Count => _charts.Count;

    public static DivingFishChartStatsCatalog FromJson(string json)
    {
        var response = JsonConvert.DeserializeObject<ChartStatsResponse>(json);
        if (response?.Charts == null) return Empty;

        var charts = new Dictionary<(long SongId, int LevelIndex), DivingFishChartStat>();
        foreach (var (songIdText, levels) in response.Charts)
        {
            if (!long.TryParse(songIdText, out var songId) || levels == null) continue;

            for (var levelIndex = 0; levelIndex < levels.Count; levelIndex++)
            {
                var entry = levels[levelIndex];
                var fittedDifficulty = entry?.FittedDifficulty;
                if (fittedDifficulty is not (> 0 and < 20) || !double.IsFinite(fittedDifficulty.Value)) continue;

                int? sampleCount = entry?.Count is { } rawCnt && double.IsFinite(rawCnt) && rawCnt >= 0
                    ? (int)Math.Round(rawCnt, MidpointRounding.AwayFromZero)
                    : null;

                double? avgAchievement = entry?.AverageAchievement is { } rawAvg &&
                                         double.IsFinite(rawAvg) &&
                                         rawAvg is >= 0 and <= 101.5
                    ? rawAvg
                    : null;

                charts[(songId, levelIndex)] = new DivingFishChartStat(
                    songId,
                    levelIndex,
                    fittedDifficulty.Value,
                    sampleCount,
                    avgAchievement);
            }
        }

        return new DivingFishChartStatsCatalog(charts);
    }

    public bool TryGet(long songId, int levelIndex, out double fittedDifficulty)
    {
        if (_charts.TryGetValue((songId, levelIndex), out var stat))
        {
            fittedDifficulty = stat.FittedDifficulty;
            return true;
        }

        fittedDifficulty = 0;
        return false;
    }

    public bool TryGetChartStat(long songId, int levelIndex, out DivingFishChartStat stat)
    {
        return _charts.TryGetValue((songId, levelIndex), out stat!);
    }

    public bool TryGetChartStat(int songId, int levelIndex, out DivingFishChartStat stat)
    {
        return TryGetChartStat((long)songId, levelIndex, out stat);
    }

    public IEnumerable<DivingFishChartStat> GetAllStats() => _charts.Values;

    public bool TryGetEffectiveFittedDs(
        long songId,
        int levelIndex,
        double officialDs,
        RecommendationDifficultyCatalog? staticCatalog,
        out EffectiveChartDifficulty effective)
    {
        return TryResolveEffectiveFittedDs(songId, levelIndex, officialDs, staticCatalog, this, out effective);
    }

    public bool TryGetEffectiveFittedDs(
        int songId,
        int levelIndex,
        double officialDs,
        RecommendationDifficultyCatalog? staticCatalog,
        out EffectiveChartDifficulty effective)
    {
        return TryResolveEffectiveFittedDs((long)songId, levelIndex, officialDs, staticCatalog, this, out effective);
    }

    /// <summary>
    ///     Resolves effective fitted difficulty with static-first precedence:
    ///     1. <see cref="RecommendationDifficultyCatalog" /> (<c>difficulty_curves.json</c>) when <c>FittedDifficulty</c> is present;
    ///     2. <see cref="DivingFishChartStatsCatalog" /> (<c>fit_diff</c>, <c>cnt</c>, <c>avg</c>) fallback for newer or <c>band_pct</c>-only charts.
    /// </summary>
    public static bool TryResolveEffectiveFittedDs(
        long songId,
        int levelIndex,
        double officialDs,
        RecommendationDifficultyCatalog? staticCatalog,
        DivingFishChartStatsCatalog? divingFishCatalog,
        out EffectiveChartDifficulty effective)
    {
        effective = null!;
        ChartDifficultySummary? staticSummary = null;
        if (staticCatalog is not null && staticCatalog.TryGetSummary(songId, levelIndex, out var foundStatic))
        {
            staticSummary = foundStatic;
            if (foundStatic.FittedDifficulty is { } staticFitted && double.IsFinite(staticFitted) && staticFitted > 0)
            {
                var baseDs = officialDs > 0 && double.IsFinite(officialDs) ? officialDs : foundStatic.Constant;
                var delta = foundStatic.PooledDelta.HasValue
                    ? Math.Round(foundStatic.PooledDelta.Value, 3)
                    : (baseDs > 0 ? Math.Round(staticFitted - baseDs, 3) : (double?)null);

                DivingFishChartStat? attachedDf = null;
                if (divingFishCatalog is not null && divingFishCatalog.TryGetChartStat(songId, levelIndex, out var dfStat))
                {
                    attachedDf = dfStat;
                }

                effective = new EffectiveChartDifficulty(
                    songId,
                    levelIndex,
                    baseDs,
                    Math.Round(staticFitted, 3),
                    delta,
                    StaticDifficultySource,
                    foundStatic,
                    attachedDf);
                return true;
            }
        }

        if (divingFishCatalog is not null && divingFishCatalog.TryGetChartStat(songId, levelIndex, out var fallbackStat))
        {
            var baseDs = officialDs > 0 && double.IsFinite(officialDs)
                ? officialDs
                : (staticSummary?.Constant ?? 0);
            var roundedFitted = Math.Round(fallbackStat.FittedDifficulty, 3);
            double? delta = baseDs > 0 ? Math.Round(fallbackStat.FittedDifficulty - baseDs, 3) : null;

            effective = new EffectiveChartDifficulty(
                songId,
                levelIndex,
                baseDs,
                roundedFitted,
                delta,
                DivingFishSource,
                staticSummary,
                fallbackStat);
            return true;
        }

        return false;
    }

    private sealed class ChartStatsResponse
    {
        [JsonProperty("charts")]
        public Dictionary<string, List<ChartStat?>?>? Charts { get; set; }
    }

    private sealed class ChartStat
    {
        [JsonProperty("fit_diff")]
        public double? FittedDifficulty { get; set; }

        [JsonProperty("cnt")]
        public double? Count { get; set; }

        [JsonProperty("avg")]
        public double? AverageAchievement { get; set; }
    }
}

public sealed class DivingFishChartStatsProvider
{
    private const string Endpoint = "https://www.diving-fish.com/api/maimaidxprober/chart_stats";
    private static readonly Logger Logger = LogManager.GetCurrentClassLogger();
    private static readonly HttpClient SharedHttpClient = new() { Timeout = TimeSpan.FromSeconds(30) };
    private static readonly Lazy<DivingFishChartStatsProvider> DefaultProvider =
        new(() => new DivingFishChartStatsProvider(SharedHttpClient));

    private readonly HttpClient? _httpClient;
    private readonly TimeProvider _timeProvider;
    private readonly SemaphoreSlim _refreshLock = new(1, 1);
    private DivingFishChartStatsCatalog? _catalog;
    private DateTimeOffset _expiresAt;
    private EntityTagHeaderValue? _etag;
    private int _backgroundRefreshInFlight;

    public DivingFishChartStatsProvider(HttpClient httpClient, TimeProvider? timeProvider = null)
    {
        _httpClient  = httpClient;
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    private DivingFishChartStatsProvider(DivingFishChartStatsCatalog staticCatalog)
    {
        _httpClient = null;
        _timeProvider = TimeProvider.System;
        _catalog = staticCatalog;
        _expiresAt = DateTimeOffset.MaxValue;
    }

    public static DivingFishChartStatsProvider Default => DefaultProvider.Value;

    /// <summary>Creates a deterministic, offline provider backed by a fixed catalog (never performs network I/O).</summary>
    public static DivingFishChartStatsProvider FromCatalog(DivingFishChartStatsCatalog catalog)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        return new DivingFishChartStatsProvider(catalog);
    }

    /// <summary>Returns the currently cached catalog without blocking or performing network I/O, or <c>null</c> if not yet loaded.</summary>
    public DivingFishChartStatsCatalog? CachedCatalog => Volatile.Read(ref _catalog);

    /// <summary>Returns the currently cached catalog or <see cref="DivingFishChartStatsCatalog.Empty" /> without performing network I/O.</summary>
    public DivingFishChartStatsCatalog GetCachedOrEmpty() => Volatile.Read(ref _catalog) ?? DivingFishChartStatsCatalog.Empty;

    /// <summary>Optionally kicks off a non-blocking background refresh when no fresh catalog is cached.</summary>
    public void TriggerBackgroundRefresh()
    {
        if (_httpClient is null) return;
        var current = Volatile.Read(ref _catalog);
        if (current is not null && _timeProvider.GetUtcNow() < _expiresAt) return;
        if (Interlocked.CompareExchange(ref _backgroundRefreshInFlight, 1, 0) != 0) return;

        _ = Task.Run(async () =>
        {
            try
            {
                await GetAsync(CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                Logger.Debug(ex, "Background refresh of DivingFish chart statistics failed");
            }
            finally
            {
                Interlocked.Exchange(ref _backgroundRefreshInFlight, 0);
            }
        });
    }

    public async Task<DivingFishChartStatsCatalog> GetAsync(CancellationToken cancellationToken = default)
    {
        var now = _timeProvider.GetUtcNow();
        var cached = Volatile.Read(ref _catalog);
        if (cached != null && now < _expiresAt) return cached;
        if (_httpClient is null) return cached ?? DivingFishChartStatsCatalog.Empty;

        await _refreshLock.WaitAsync(cancellationToken);
        try
        {
            now = _timeProvider.GetUtcNow();
            cached = Volatile.Read(ref _catalog);
            if (cached != null && now < _expiresAt) return cached;

            using var request = new HttpRequestMessage(HttpMethod.Get, Endpoint);
            if (_etag != null) request.Headers.IfNoneMatch.Add(_etag);

            using var response = await _httpClient.SendAsync(request, cancellationToken);
            if (response.StatusCode == HttpStatusCode.NotModified && cached != null)
            {
                _expiresAt = now + CacheLifetime(response.Headers.CacheControl);
                return cached;
            }

            response.EnsureSuccessStatusCode();
            var json = await response.Content.ReadAsStringAsync(cancellationToken);
            var catalog = DivingFishChartStatsCatalog.FromJson(json);
            if (catalog.Count == 0)
            {
                throw new InvalidDataException("DivingFish chart_stats returned no fitted difficulty data");
            }

            Volatile.Write(ref _catalog, catalog);
            _etag      = response.Headers.ETag;
            _expiresAt = now + CacheLifetime(response.Headers.CacheControl);
            return catalog;
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            Logger.Warn(exception, "Failed to refresh DivingFish chart statistics; using available cached data");
            var fallback = Volatile.Read(ref _catalog) ?? DivingFishChartStatsCatalog.Empty;
            Volatile.Write(ref _catalog, fallback);
            _expiresAt = now + TimeSpan.FromMinutes(5);
            return fallback;
        }
        finally
        {
            _refreshLock.Release();
        }
    }

    private static TimeSpan CacheLifetime(CacheControlHeaderValue? cacheControl)
    {
        return cacheControl?.MaxAge is { } maxAge && maxAge > TimeSpan.Zero
            ? maxAge
            : TimeSpan.FromDays(1);
    }
}
