using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Marisa.Plugin.Shared.MaiMaiDx;
using NUnit.Framework;

namespace Marisa.Plugin.Test;

[TestFixture, Category("Ma2Corpus"), NonParallelizable]
public class Ma2CorpusTest
{
    private string _temp = null!;

    [SetUp]
    public void SetUp() => _temp = Directory.CreateTempSubdirectory("ma2-corpus-index-").FullName;

    [TearDown]
    public void Clean() => Directory.Delete(_temp, true);

    private static readonly Dictionary<string, Ma2PatternPlan> Plans = MakePlans();
    private static Dictionary<string, Ma2PatternPlan> MakePlans()
    {
        var plans = Enum.GetValues<PatternPreset>().Select(p => new Ma2PatternPlan(p)).ToDictionary(x => x.Version);
        plans.Add("shared", Ma2IncidentTest.Strict);
        plans.Add("accelerate", new(Where: [new(PatternOp.Rotate, Width: 2, MinSteps: 4, Divs: [16, 24], Speed: SpeedMode.Up)]));
        plans.Add("interleave", new(Where: [
            new(PatternOp.Slide, Tests: [new(NumericField.ShootTicks, Comparison.Eq, 24)]),
            new(PatternOp.Frame, Link: PatternLink.DuringWait, Channel: PatternChannel.Buttons)]));
        plans.Add("inward", new(Where: [new(PatternOp.TouchRun, Channel: PatternChannel.All, Flags: [PatternFlag.Inward],
            Divs: [96], MinSteps: 2, Tests: [new(NumericField.Bpm, Comparison.Le, 110)])]));
        plans.Add("branch", new(Where: [new(PatternOp.Slide, Flags: [PatternFlag.BodyBreak, PatternFlag.Branch],
            Tests: [new(NumericField.Branches, Comparison.Ge, 2), new(NumericField.ChainDepth, Comparison.Ge, 1)])]));
        return plans;
    }

    [Test]
    public async Task AllPhysicalCharts()
    {
        var source = TestContext.Parameters["ChartRoot"] ?? @"E:\Tools\maimai-charts";
        Assert.That(File.Exists(Path.Combine(source, "manifest.json")), Is.True);
        var catalog = new Ma2ChartCatalog(source, _temp);
        using var reader = catalog.Index;
        var baseline = GC.GetTotalMemory(true);
        long peak = baseline, rss = Environment.WorkingSet, peakRss = rss;
        using var sampler = new Timer(_ =>
        {
            peak = Math.Max(peak, GC.GetTotalMemory(false));
            peakRss = Math.Max(peakRss, Environment.WorkingSet);
        }, null, 0, 20);
        var sw = Stopwatch.StartNew();
        var build = await reader.StartAsync();
        sw.Stop();
        await sampler.DisposeAsync();
        Assert.That(build.Status, Is.EqualTo(EvidenceStatus.Ok), build.Error);
        using var lease = reader.Acquire()!;
        long bytes = Directory.EnumerateFiles(Path.Combine(_temp, lease.Generation), "*", SearchOption.AllDirectories)
            .Sum(file => new FileInfo(file).Length);
        const double mib = 1024 * 1024;
        TestContext.Progress.WriteLine($"cold={sw.Elapsed.TotalMilliseconds:F1}ms disk={bytes / mib:F2}MiB " +
            $"managed_delta={(GC.GetTotalMemory(true) - baseline) / mib:F2}MiB managed_peak={(peak - baseline) / mib:F2}MiB " +
            $"working_set_peak_delta={(peakRss - rss) / mib:F2}MiB");
        var keys = lease.Charts.Select(m => m.Key).ToArray();
        TestContext.Progress.WriteLine(string.Join(", ", keys.SelectMany(leaseKey => lease.Diagnostics(leaseKey))
            .GroupBy(d => d.Code).Select(g => $"{g.Key}={g.Count()}")));
        Assert.That((build.Parsed, build.Unknown, keys.Length), Is.EqualTo((7445, 0, 7445)));
        Assert.That(keys, Is.EquivalentTo(catalog.ChartKeys));
        // Verify physical identity independently of the shared manifest resolver.
        var physical = Directory.EnumerateFiles(Path.Combine(source, "charts"), "*.ma2", SearchOption.AllDirectories)
            .Select(p => Path.GetRelativePath(source, p).Replace('\\', '/')).ToHashSet(StringComparer.Ordinal);
        Assert.That(keys.Select(k => k.RelativeFile), Is.EquivalentTo(physical));
        foreach (var k in keys)
        {
            string suffix = k.Side switch { BuddySide.Left => "_L", BuddySide.Right => "_R", _ => "" };
            Assert.That(Path.GetFileName(k.RelativeFile), Is.EqualTo($"{k.SongId}_{k.DiffIdx:D2}{suffix}.ma2"));
        }
        var pairs = keys.Where(k => k.Side != BuddySide.Solo).GroupBy(k => (k.SongId, k.DiffIdx)).ToArray();
        Assert.That(pairs.Length, Is.EqualTo(25));
        Assert.That(pairs.All(g => g.Select(k => k.Side).Order().SequenceEqual(new[] { BuddySide.Left, BuddySide.Right })), Is.True);
        Assert.That(pairs.Any(g => g.Key == (110281, 0)), Is.True);
        Benchmark(lease);
        Differential(catalog, lease, keys);
        sw.Restart();
        var warm = await reader.StartAsync();
        TestContext.Progress.WriteLine($"warm_with_content_recheck={sw.Elapsed.TotalMilliseconds:F1}ms");
        Assert.That((warm.Generation, warm.Reused, warm.Parsed), Is.EqualTo((lease.Generation, 7445, 0)));
    }

    private static void Differential(Ma2ChartCatalog catalog, Ma2IndexLease lease, ChartKey[] keys)
    {
        var failures = new ConcurrentQueue<string>();
        var hashes = new ConcurrentDictionary<ChartKey, string>();
        var reference = Plans.ToDictionary(pair => pair.Key, _ => new ConcurrentDictionary<ChartKey, (int Count, string Digest)>());
        var sw = Stopwatch.StartNew();
        Parallel.ForEach(keys, new ParallelOptions { MaxDegreeOfParallelism = 2 }, key =>
        {
            var doc = catalog.LoadDocument(key) ?? throw new InvalidDataException(key.RelativeFile);
            hashes[key] = doc.SourceHash;
            var oracle = new Ma2ReferenceScanner(doc);
            foreach (var (name, plan) in Plans)
            {
                var expected = oracle.Scan(name, plan.Preset).Order(StringComparer.Ordinal).ToArray();
                var direct = Ma2Matcher.MatchChart(doc, plan);
                if (!direct.Coverage.Complete)
                    failures.Enqueue($"{name} {key.RelativeFile} direct partial: {string.Join(',', doc.Diagnostics.Select(d => d.Code).Distinct())}");
                var actual = direct.Items.Select(Ma2ReferenceScanner.Actual).Order(StringComparer.Ordinal).ToArray();
                if (!expected.SequenceEqual(actual) || direct.Items.Any(e => e.Chart != key || e.SourceHash != doc.SourceHash))
                    failures.Enqueue($"{name} {key.RelativeFile} oracle={expected.Length} direct={actual.Length} " +
                        $"missing={expected.Except(actual).FirstOrDefault()} extra={actual.Except(expected).FirstOrDefault()}");
                var count = oracle.Count(plan.Preset, expected.Length);
                if (direct.Coverage.Total != count)
                    failures.Enqueue($"{name} {key.RelativeFile} count={direct.Coverage.Total} expected={count}");
                if (expected.Length != 0) reference[name][key] = (count, Digest(expected));
            }
        });
        TestContext.Progress.WriteLine($"oracle + direct {sw.Elapsed.TotalSeconds:F1}s failures={failures.Count}");
        foreach (var group in failures.GroupBy(f => f.Split(' ')[0]))
            TestContext.Progress.WriteLine($"{group.Key} mismatches={group.Count()} {group.First()}");
        Assert.That(failures.Count, Is.Zero, string.Join("\n", failures.Take(3)));

        int charts = 0, evidence = 0, verified = 0, skipped = 0, unknown = 0;
        var samples = new HashSet<(long, int, int, long)>();
        var buddies = new HashSet<ChartKey>();
        foreach (var (name, plan) in Plans)
        {
            var expected = reference[name];
            var seen = new HashSet<ChartKey>();
            sw.Restart();
            var result = lease.Scan(plan, hit =>
            {
                var key = hit.Chart.Key;
                if (!seen.Add(key) || !expected.TryGetValue(key, out var value) || hit.Count != value.Count ||
                    hit.Evidence.Any(e => e.Chart != key || e.SourceHash != hashes[key]) ||
                    Digest(hit.Evidence.Select(Ma2ReferenceScanner.Actual).Order(StringComparer.Ordinal)) != value.Digest)
                    Assert.Fail($"Index evidence mismatch {name} {key}");
                if (plan.Preset == PatternPreset.Peak && key.Side != BuddySide.Solo) buddies.Add(key);
                foreach (var e in hit.Evidence)
                {
                    if (plan.Preset == PatternPreset.SpinFamily && e.Join?.Kind == JoinKind.Shared)
                        foreach (var t in e.Transitions.Where(t => t.PivotTick == e.Geometry[0].EndTick))
                            samples.Add((key.SongId, key.DiffIdx, e.Geometry[0].Direction, t.PivotTick));
                    if (name == "shared") Assert.That((key.SongId, key.DiffIdx, e.Geometry[0].EndTick), Is.EqualTo((592L, 3, 66L * 384 + 288)));
                }
            });
            var c = result.Coverage;
            TestContext.Progress.WriteLine($"{name} charts={seen.Count} evidence={c.Total} verified={c.Verified} skipped={c.SkippedByProof} unknown={c.Unknown} export={sw.Elapsed.TotalMilliseconds:F1}ms");
            Assert.That(seen.SetEquals(expected.Keys), Is.True, $"{name} missing {expected.Keys.Except(seen).FirstOrDefault()}");
            Assert.That((result.Complete, c.Eligible, c.Verified + c.SkippedByProof + c.Unknown, c.Unknown),
                Is.EqualTo((true, 7445, 7445, 0)), name);
            Assert.That((result.MatchedCharts, c.Total), Is.EqualTo((expected.Count, expected.Values.Sum(v => v.Count))));
            // The public page may use materialized per-preset counts. Validate those
            // separately from the streaming call, which always runs the full matcher.
            var page = lease.Search(plan, timeout: Timeout.InfiniteTimeSpan);
            Assert.That((page.Complete, page.MatchedCharts, page.Coverage.Total), Is.EqualTo((true, seen.Count, c.Total)), name);
            var ordered = expected.OrderByDescending(kv => kv.Value.Count).ThenBy(kv => kv.Key.SongId)
                .ThenBy(kv => kv.Key.DiffIdx).ThenBy(kv => kv.Key.Side).ThenBy(kv => kv.Key.RelativeFile, StringComparer.Ordinal);
            Assert.That(page.Items.Select(x => x.Chart.Key), Is.EqualTo(ordered.Take(10).Select(kv => kv.Key)), name);
            foreach (var hit in page.Items)
                Assert.That(Digest(hit.Evidence.Select(Ma2ReferenceScanner.Actual).Order(StringComparer.Ordinal)),
                    Is.EqualTo(expected[hit.Chart.Key].Digest));
            charts += seen.Count;
            evidence += c.Total;
            verified += c.Verified;
            skipped += c.SkippedByProof;
            unknown += c.Unknown;
        }
        Assert.That(reference["shared"].Count, Is.EqualTo(1));
        Assert.That(reference["accelerate"].Keys.Any(k => k.SongId == 592 && k.DiffIdx == 3), Is.True);
        Assert.That(samples, Does.Contain((458L, 3, 1, 5L * 384)));
        Assert.That(samples, Does.Contain((100220L, 0, -1, 42L * 384 + 192)));
        Assert.That(samples, Does.Contain((100220L, 0, 1, 46L * 384 + 192)));
        Assert.That(buddies, Is.EquivalentTo(keys.Where(k => k.Side != BuddySide.Solo)));
        TestContext.Progress.WriteLine($"plans={Plans.Count} eligible={keys.Length * Plans.Count} verified={verified} skipped={skipped} " +
            $"unknown={unknown} charts={charts} evidence={evidence} missing=0 wrong_key_or_side=0 inconsistent=0");

        static string Digest(IEnumerable<string> rows) =>
            Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join('\n', rows))));
    }

    private static void Benchmark(Ma2IndexLease lease)
    {
        foreach (string name in new[] { "sweep@1", "spin_family@1", "wifi@1", "shared", "accelerate", "interleave", "inward", "branch" })
        {
            var timer = Stopwatch.StartNew();
            var result = lease.Search(Plans[name], timeout: Timeout.InfiniteTimeSpan);
            double first = timer.Elapsed.TotalMilliseconds;
            var times = new List<double>();
            Assert.That(result.Complete, Is.True, name + " unknown=" + result.Coverage.Unknown);
            for (int i = 0; i < 20; i++)
            {
                timer.Restart();
                var hot = lease.Search(Plans[name], timeout: Timeout.InfiniteTimeSpan);
                times.Add(timer.Elapsed.TotalMilliseconds);
                Assert.That(hot.MatchedCharts, Is.EqualTo(result.MatchedCharts));
            }
            TestContext.Progress.WriteLine($"{name} first={first:F2}ms hot_p95={times.Order().ElementAt(18):F2}ms " +
                $"hits={result.MatchedCharts} unknown={result.Coverage.Unknown} verified={result.Coverage.Verified}");
        }
    }
}
