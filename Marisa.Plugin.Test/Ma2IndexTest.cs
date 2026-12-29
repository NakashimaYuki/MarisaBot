using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Marisa.Plugin.Shared.MaiMaiDx;
using NUnit.Framework;

namespace Marisa.Plugin.Test;

[TestFixture, Category("Ma2Offline")]
public class Ma2IndexTest
{
    private string _temp = null!, _source = null!, _index = null!;
    private Ma2ChartCatalog _catalog = null!;
    private const string Yes = "RESOLUTION 480\nTAP 0 0 0\nTAP 0 15 1\nTAP 0 30 2\nTAP 0 45 3";
    private const string No = "RESOLUTION 480\nTAP 0 0 0\nTAP 0 15 1\nTAP 0 30 2\nTAP 0 45 4";
    private static Ma2PatternPlan Sweep => new(PatternPreset.Sweep);
    private static Ma2PatternPlan Strict => new(Where: [new(PatternOp.Rotate, Divs: [32], Reps: [3])]);
    private Ma2IndexReader Index => _catalog.Index;
    private string Current => Path.Combine(_index, File.ReadAllText(Path.Combine(_index, "CURRENT")));
    private string Manifest => Path.Combine(_source, "manifest.json");

    [SetUp]
    public void Init()
    {
        _temp = Directory.CreateTempSubdirectory("ma2-index-test-").FullName;
        _source = Directory.CreateDirectory(Path.Combine(_temp, "source")).FullName;
        _index = Path.Combine(_temp, "index");
        _catalog = new(_source, _index);
        Write("a.ma2", Yes);
        Write("b.ma2", No);
        List("a.ma2", "b.ma2");
    }

    [TearDown]
    public async Task Clean()
    {
        if (Index.CurrentBuild != null) await Index.CurrentBuild;
        Index.Dispose();
        Directory.Delete(_temp, true);
    }

    private void Write(string name, string contents) => File.WriteAllText(Path.Combine(_source, name), contents);
    private void List(params string[] names) => File.WriteAllText(Manifest, Newtonsoft.Json.JsonConvert.SerializeObject(
        names.Select((file, i) => new { id = i + 1, title = "song", bpm = 150, version = "v1", isUtage = i > 0,
            charts = new[] { new { file, level = 12, levelDecimal = 5, diffIdx = 3 } } })));

    private async Task<Ma2BuildResult> Build()
    {
        var result = await Index.StartAsync();
        Assert.That(result.Status, Is.EqualTo(EvidenceStatus.Ok), result.Error);
        return result;
    }

    private async Task<Ma2BuildResult> Reset()
    {
        _catalog.Reset();
        var result = await Index.CurrentBuild!;
        Assert.That(result.Status, Is.EqualTo(EvidenceStatus.Ok), result.Error);
        return result;
    }

    [Test]
    public async Task HashIsAuthoritativeEvenAtUnchangedLengthAndTimestamp()
    {
        var first = await Build();
        var at = File.GetLastWriteTimeUtc(Manifest);
        var t = File.GetLastWriteTimeUtc(Path.Combine(_source, "b.ma2"));
        Assert.That(Index.Search(Strict).MatchedCharts, Is.EqualTo(1));
        Write("b.ma2", Yes);
        File.SetLastWriteTimeUtc(Path.Combine(_source, "b.ma2"), t);
        var update = await Reset();
        Assert.That(File.GetLastWriteTimeUtc(Manifest), Is.EqualTo(at));
        Assert.That((first.Parsed, update.Reused, update.Parsed), Is.EqualTo((2, 1, 1)));
        Assert.That(Index.Search(Strict).MatchedCharts, Is.EqualTo(2));
        List("a.ma2");
        Assert.That((await Reset()).Reused, Is.EqualTo(1));
        Assert.That(Index.Search(Strict).Coverage.Eligible, Is.EqualTo(1));
        Assert.That(Directory.GetFiles(_source).Length, Is.EqualTo(3));
    }

    [TestCase(null, "missing_file")]
    [TestCase("TAP bad", "invalid_record")]
    [TestCase("", "invalid_chart")]
    public async Task UnknownCannotProveAbsence(string? invalid, string diagnostic)
    {
        if (invalid == null) File.Delete(Path.Combine(_source, "b.ma2"));
        else Write("b.ma2", invalid);
        Assert.That((await Build()).Unknown, Is.EqualTo(1));
        using var lease = Index.Acquire()!;
        Assert.That(lease.Diagnostics(lease.Charts.Last().Key).Select(x => x.Code), Does.Contain(diagnostic));
        Assert.That(Index.Search(Sweep).MatchedCharts, Is.EqualTo(1));
        var negative = Index.Search(new(PatternPreset.Wifi));
        Assert.That((negative.Status, negative.Complete, negative.Coverage.Unknown, negative.Coverage.SkippedByProof),
            Is.EqualTo((EvidenceStatus.Partial, false, 1, 1)));
        Write("b.ma2", Yes);
        Assert.That((await Reset()).Parsed, Is.EqualTo(1));
        Assert.That(Index.Search(new(PatternPreset.Wifi)).Status, Is.EqualTo(EvidenceStatus.NoMatch));
    }

    [Test]
    public async Task BuddySidesAreDistinctAcrossReplacement()
    {
        Write("x_L.ma2", Yes);
        File.WriteAllText(Manifest, """[{"id":2,"charts":[{"file":"x_L.ma2","buddySide":"L"}]}]""");
        await Build();
        Write("x_R.ma2", No);
        File.WriteAllText(Manifest, """
            [{"id":2,"charts":[{"file":"x_L.ma2","buddySide":"L"},{"file":"x_R.ma2","buddySide":"R"}]}]
            """);
        Assert.That((await Reset()).Reused, Is.EqualTo(1));
        Assert.That(Index.Search(Sweep, new(Side: BuddySide.Right)).Status, Is.EqualTo(EvidenceStatus.NoMatch));
        Assert.That(Index.Search(Sweep, new(Side: BuddySide.Left)).MatchedCharts, Is.EqualTo(1));
        Write("x_R.ma2", Yes);
        Assert.That((await Reset()).Parsed, Is.EqualTo(1));
        Assert.That(Index.Search(Sweep).Items.Select(x => x.Chart.Key.Side), Is.EqualTo(new[] { BuddySide.Left, BuddySide.Right }));
        Assert.That(_catalog.LoadDocument(2, 0), Is.Null);
        Assert.That(_catalog.LoadDocument(2, 0, BuddySide.Right)!.Key.RelativeFile, Is.EqualTo("x_R.ma2"));
    }

    [Test]
    public async Task ColdBuildIsNonBlockingAndMetadataCannotBeGuessed()
    {
        using var ready = new ManualResetEventSlim();
        using var proceed = new ManualResetEventSlim();
        var build = Index.StartAsync(() =>
        {
            ready.Set();
            proceed.Wait(TimeSpan.FromSeconds(10));
            return new Dictionary<long, Ma2SongIdentity>
            {
                [1] = new("song", "DX", "cn1", [1, 2, 3, 13.7]),
                [2] = new("another song", "SD", "cn1", [1, 2, 3, 13.7])
            };
        });
        try
        {
            Assert.That(ready.Wait(TimeSpan.FromSeconds(5)), Is.True);
            Assert.That(Index.Search(Sweep).Status, Is.EqualTo(EvidenceStatus.Building));
            Assert.That(_catalog.LoadDocument(1, 3)!.Frames.Length, Is.EqualTo(4));
        }
        finally { proceed.Set(); }
        Assert.That((await build).Status, Is.EqualTo(EvidenceStatus.Ok));
        var filter = new Ma2SearchFilter("cn", "cn1", 13.7, 13.7, 3, false, "dx", BuddySide.Solo, 150, 150);
        Assert.That(Index.Search(Sweep, filter).MatchedCharts, Is.EqualTo(1));
        Assert.That(Index.Search(Sweep, filter with { MinBpm = 151, MaxBpm = null }).Coverage.Eligible, Is.Zero);
        Assert.That(Index.Search(Sweep, new(ChartType: "unknown")).Coverage.Eligible, Is.EqualTo(1));
        Assert.That(Index.Search(Sweep, new(ChartType: "SD")).Coverage.Eligible, Is.Zero);
        Assert.That(Index.Search(Sweep, new(Version: "v1", IncludeUtage: false)).Coverage.Eligible, Is.EqualTo(1));
        Assert.That(Index.Search(Sweep, new(MinDs: 14, MaxDs: 1)).Status, Is.EqualTo(EvidenceStatus.Invalid));
    }

    [Test]
    public async Task PinnedSnapshotAndCursorSurviveOnlyTheirOwnGeneration()
    {
        Write("b.ma2", Yes);
        await Build();
        var old = Current;
        using var lease = Index.Acquire()!;
        var page = Index.Search(Sweep, limit: 1, session: "one");
        Assert.That(page.Next, Is.Not.Null);
        Assert.That(Index.Search(Sweep, cursor: page.Next, session: "two").Status, Is.EqualTo(EvidenceStatus.Stale));
        Write("a.ma2", No);
        var pending = Reset();
        Assert.That(lease.Search(Sweep).MatchedCharts, Is.EqualTo(2));
        await pending;
        await Reset();
        Assert.That(Directory.Exists(old), Is.True);
        Assert.That(Index.Search(Sweep, cursor: page.Next, session: "one").Status, Is.EqualTo(EvidenceStatus.Stale));
        Assert.That(lease.Search(Sweep, cursor: page.Next, session: "one").Items.Single().Chart.Key.SongId, Is.EqualTo(2));
        Assert.That(lease.LoadDocument(lease.Charts.First().Key)!.Frames[^1].ButtonMask, Is.EqualTo(8));
        lease.Dispose();
        Assert.That(Directory.Exists(old), Is.False);
        Assert.That(Directory.GetDirectories(_index, "generation-*").Length, Is.EqualTo(2));
        Assert.That(Index.Search(Sweep).MatchedCharts, Is.EqualTo(1));
    }

    [Test]
    public async Task WarmOpenChecksActualBytesAndCancellationNeverPublishesHalfAShard()
    {
        await Build();
        Write("a.ma2", No);
        var next = await Build();
        Assert.That((next.Reused, next.Parsed), Is.EqualTo((1, 1)));
        Assert.That(Index.Search(Sweep).Status, Is.EqualTo(EvidenceStatus.NoMatch));
        string published = Current;
        Write("a.ma2", string.Join('\n', Enumerable.Range(0, 15000).Select(i => $"TAP 0 {i * 24} {i % 8}")));
        using var cancel = new CancellationTokenSource();
        using var watcher = new FileSystemWatcher(_index, ".building-*") { NotifyFilter = NotifyFilters.DirectoryName };
        watcher.Created += (_, _) => cancel.Cancel();
        watcher.EnableRaisingEvents = true;
        var interrupted = await Index.StartAsync(cancellation: cancel.Token);
        Assert.That(interrupted.Error, Is.EqualTo(nameof(OperationCanceledException)));
        Assert.That(Current, Is.EqualTo(published));
        Assert.That(Directory.GetDirectories(_index, ".building-*"), Is.Empty);
        Write("a.ma2", Yes);
        Assert.That((await Reset()).Parsed, Is.EqualTo(1));
        Assert.That(Index.Search(Sweep).MatchedCharts, Is.EqualTo(1));
    }

    [Test]
    public async Task CancelledBuildAndOrphanedScratchDoNotPublishOrDeleteForeignDirectories()
    {
        await Build();
        var previous = Current;
        var scratch = Directory.CreateDirectory(Path.Combine(_index, $".building-{Guid.NewGuid():N}")).FullName;
        File.Copy(Path.Combine(previous, ".ma2-generation"), Path.Combine(scratch, ".ma2-generation"));
        var foreign = Directory.CreateDirectory(Path.Combine(_index, "generation-005")).FullName;
        File.WriteAllText(Path.Combine(foreign, "catalog.bin"), "foreign");
        using var cancel = new CancellationTokenSource();
        cancel.Cancel();
        Assert.That((await Index.StartAsync(cancellation: cancel.Token)).Status, Is.EqualTo(EvidenceStatus.Unavailable));
        Assert.That(Current, Is.EqualTo(previous));
        Assert.That(Index.Search(Sweep).Complete, Is.True);
        await Reset();
        await Reset();
        Assert.That(Directory.Exists(scratch), Is.False);
        Assert.That(File.ReadAllText(Path.Combine(foreign, "catalog.bin")), Is.EqualTo("foreign"));
    }

    [TestCase("catalog.bin")]
    [TestCase("profiles.bin")]
    [TestCase("blocks/00.bin")]
    [TestCase("postings.bin")]
    public async Task CorruptionIsNeverReused(string file)
    {
        await Build();
        var path = Current;
        File.WriteAllBytes(Path.Combine(path, file), [1, 2, 3]);
        var result = await Reset();
        Assert.That((result.Parsed, result.Reused), Is.EqualTo((2, 0)));
        Assert.That(Current, Is.Not.EqualTo(path));
        Assert.That(Index.Search(Strict).MatchedCharts, Is.EqualTo(1));
        Assert.That((await Build()).Generation, Is.EqualTo(result.Generation));
    }

    [Test]
    public async Task ReadOnlyOrOverlappingDestinationStillAllowsDirectInspection()
    {
        File.WriteAllText(_index, "blocked");
        Assert.That((await Index.StartAsync()).Status, Is.EqualTo(EvidenceStatus.Unavailable));
        Assert.That(Index.Search(Sweep).Status, Is.EqualTo(EvidenceStatus.Unavailable));
        Assert.That(_catalog.LoadDocument(1, 3), Is.Not.Null);
        using var other = new Ma2IndexReader(new Ma2IndexBuilder(_source, Path.Combine(_source, "index")));
        Assert.That((await other.StartAsync()).Status, Is.EqualTo(EvidenceStatus.Unavailable));
        Assert.That(Directory.GetDirectories(_source), Is.Empty);
    }

    [Test]
    public async Task NormalizedSlideDurationAndLiteralTicksUseDifferentPostings()
    {
        Write("a.ma2", "RESOLUTION 480\nSTR 0 0 0\nSI_ 0 0 0 120 30 4");
        Write("b.ma2", "RESOLUTION 480\nSTR 0 0 0\nSI_ 0 0 0 120 24 4");
        await Build();
        var normalized = Index.Search(new(PatternPreset.Slide16_1));
        var literal = Index.Search(new(Where: [new(PatternOp.Slide,
            Tests: [new(NumericField.ShootTicks, Comparison.Eq, 24)])]));
        Assert.That(normalized.Items.Single().Chart.Key.SongId, Is.EqualTo(1));
        Assert.That(literal.Items.Single().Chart.Key.SongId, Is.EqualTo(2));
    }

    [Test]
    public void ChainDepthRequiresAgreementAcrossAssignments()
    {
        const string body = "STR 0 0 0\nBRSI_ 0 0 0 48 48 4\nBRSI_ 0 0 0 48 48 4\nCNSI_ 0 96 4 0 48 0\n";
        var query = new Ma2PatternPlan(Where: [new(PatternOp.Slide, Flags: [PatternFlag.Branch, PatternFlag.BodyBreak],
            Tests: [new(NumericField.ChainDepth, Comparison.Ge, 1)])]);
        var balanced = Ma2Document.Parse(body + "CNSI_ 0 96 4 0 48 2");
        var hits = Ma2Matcher.MatchChart(balanced, query);
        Assert.That((hits.Status, hits.Items.Length), Is.EqualTo((EvidenceStatus.Ok, 2)));
        Assert.That(hits.Items.All(x => x.EventIds.Contains(3) && x.EventIds.Contains(4) && x.EndTick == 144), Is.True);
        Assert.That(balanced.Tracks.Segments.All(s => s.PredecessorId == null), Is.True);
        foreach (var tail in new[] { "", "CNSI_ 0 96 4 0 24 2" })
            Assert.That(Ma2Matcher.MatchChart(Ma2Document.Parse(body + tail), query).Status, Is.EqualTo(EvidenceStatus.Partial));
    }

    [Test]
    public async Task TimeoutFallbackWithoutAndDisjunctionHaveHonestCoverage()
    {
        Write("a.ma2", Yes + "\nTTP 0 10 2 B 0 M1");
        await Build();
        var timeout = Index.Search(Sweep, timeout: TimeSpan.Zero);
        Assert.That((timeout.Status, timeout.Complete, timeout.Coverage.Verified, timeout.Coverage.Unknown),
            Is.EqualTo((EvidenceStatus.Partial, false, 0, 2)));
        Assert.That(timeout.Next, Is.Not.Null);
        Assert.That(Index.Search(Sweep, cursor: timeout.Next).Status, Is.EqualTo(EvidenceStatus.Ok));
        Assert.That(Index.Search(Strict, cursor: timeout.Next).Status, Is.EqualTo(EvidenceStatus.Stale));
        var fallback = Index.Search(new(Where: [new(PatternOp.Frame)]));
        Assert.That((fallback.Coverage.Verified, fallback.Coverage.SkippedByProof), Is.EqualTo((2, 0)));
        var query = new Ma2PatternPlan(Where: [
            new(PatternOp.Rotate, MinSteps: 3, Divs: [32]),
            new(PatternOp.Slide, Link: PatternLink.Without),
            new(PatternOp.Slide, Branch: 2, Shape: "SF_")]);
        Assert.That(Index.Search(query).MatchedCharts, Is.EqualTo(1));
        Assert.That(Index.Search(Sweep, cancellation: new CancellationToken(true)).Status, Is.EqualTo(EvidenceStatus.Partial));
        Assert.That(Index.Search(new()).Status, Is.EqualTo(EvidenceStatus.Invalid));
    }

    [Test]
    public async Task SchedulingCapturesPathsAndDisposeDrainsWork()
    {
        var root = _source;
        var thread = Environment.CurrentManagedThreadId;
        int resolverThread = 0;
        var reader = new Ma2IndexReader(new Ma2IndexBuilder(() =>
        {
            resolverThread = Environment.CurrentManagedThreadId;
            return root;
        }, _index));
        var job = reader.StartAsync();
        root = _index;
        Assert.That(resolverThread, Is.EqualTo(thread));
        Assert.That((await job).Status, Is.EqualTo(EvidenceStatus.Ok));
        reader.Reset();
        reader.Dispose();
        Assert.That(reader.CurrentBuild!.IsCompleted, Is.True);
    }

    [Test]
    public async Task ResetCannotMixDocumentMetadataOrSourceLines()
    {
        string second = Directory.CreateDirectory(Path.Combine(_temp, "second")).FullName;
        File.WriteAllText(Path.Combine(second, "manifest.json"), File.ReadAllText(Manifest).Replace("song", "other"));
        File.WriteAllText(Path.Combine(second, "a.ma2"), No);
        string current = _source;
        var catalog = new Ma2ChartCatalog(() => current, _index);
        var pinned = catalog.Capture();
        var old = pinned.LoadDocument(1, 3)!;
        current = second;
        await Task.Run(catalog.Reset);
        Assert.That(catalog.Capture().SongsById[1].Title, Is.EqualTo("other"));
        Assert.That(catalog.LoadDocument(1, 3)!.SourceHash, Is.Not.EqualTo(old.SourceHash));
        Assert.That(pinned.SongsById[1].Title, Is.EqualTo("song"));
        Assert.That(pinned.SourceLines(old)!.Last(), Does.EndWith("3"));
        Assert.That(catalog.SourceLines(old), Is.Null);
        Parallel.For(0, 64, i =>
        {
            current = i % 2 == 0 ? _source : second;
            catalog.Reset();
            var snap = catalog.Capture();
            Assert.That(snap.LoadDocument(1, 3)!.SourceHash == old.SourceHash, Is.EqualTo(snap.SongsById[1].Title == "song"));
        });
    }

    [TestCase("")]
    [TestCase("VERSION 1\nBPM 0 0 120\nMET 0 0 4 4")]
    [TestCase("TAP ?")]
    [TestCase("bad bytes")]
    public async Task NoPlayableEventsOrInvalidUtf8CannotProveAbsence(string source)
    {
        if (source == "bad bytes")
            File.WriteAllBytes(Path.Combine(_source, "a.ma2"), [.. System.Text.Encoding.UTF8.GetBytes(Yes + "\n"), 0xff]);
        else Write("a.ma2", source);
        var doc = _catalog.LoadDocument(1, 3)!;
        var direct = Ma2Matcher.MatchChart(doc, Sweep);
        Assert.That((direct.Status, direct.Coverage.Unknown), Is.EqualTo((EvidenceStatus.Partial, 1)));
        Assert.That((await Build()).Unknown, Is.EqualTo(1));
        var indexed = Index.Search(Sweep);
        Assert.That((indexed.Status, indexed.Coverage.Unknown), Is.EqualTo((EvidenceStatus.Partial, 1)));
        Assert.That(_catalog.Score(1, 3), Is.Null);
    }

    [Test]
    public async Task DamagedBlockAdvancesCursorFallsBackAndRebuilds()
    {
        Write("a.ma2", Yes.Replace("TAP", "BRTAP"));
        Write("b.ma2", Yes);
        var first = await Build();
        using var lease = Index.Acquire()!;
        var path = Path.Combine(Current, "blocks", "00.bin");
        var bytes = File.ReadAllBytes(path);
        bytes[0] ^= 1;
        File.WriteAllBytes(path, bytes);
        var damaged = lease.Search(Sweep, limit: 1);
        Assert.That(damaged.Status, Is.EqualTo(EvidenceStatus.Partial));
        Assert.That(damaged.Coverage.Unknown, Is.EqualTo(1));
        Assert.That(damaged.Next!.Offset, Is.EqualTo(1));
        var negative = lease.Search(new(PatternPreset.Wifi));
        Assert.That((negative.Status, negative.Coverage.Unknown), Is.EqualTo((EvidenceStatus.Partial, 1)));
        var next = lease.Search(Sweep, limit: 1, cursor: damaged.Next);
        Assert.That(next.Items.Single().Chart.Key.SongId, Is.EqualTo(2));
        Assert.That(next.Next, Is.Null);
        Assert.That(next.Coverage.Unknown, Is.EqualTo(1));
        var recovered = await Index.CurrentBuild!;
        Assert.That(recovered.Status, Is.EqualTo(EvidenceStatus.Ok));
        Assert.That(recovered.Generation, Is.Not.EqualTo(first.Generation));
        File.WriteAllBytes(Path.Combine(Current, "blocks", "00.bin"), []);
        Assert.That(_catalog.Score(1, 3)!.TrueBreakCount, Is.EqualTo(4));
        Assert.That((await Index.CurrentBuild!).Generation, Is.Not.EqualTo(recovered.Generation));
    }

    [Test]
    public async Task BreakRankCountsNotesAcrossSimultaneousHeadsAndBodies()
    {
        Write("a.ma2", "BRTAP 0 0 1\nBRTAP 0 0 2\nBXTAP 0 12 1\nBXTAP 0 12 2\nSTR 0 24 0\nBRSI_ 0 24 0 24 24 4\nBRSI_ 0 24 0 24 24 4");
        await Build();
        using var lease = Index.Acquire()!;
        Assert.That(lease.Header.PatternRuleVersion, Is.GreaterThanOrEqualTo(2));
        foreach (var preset in new[] { PatternPreset.TrueBreak, PatternPreset.ExBreak, PatternPreset.BreakSlide })
        {
            var hit = lease.Search(new(preset)).Items.Single();
            Assert.That((hit.MatchedGroups, hit.MatchedNotes, hit.OrderValue), Is.EqualTo((1, 2, 2d)));
        }
    }

    [Test]
    public async Task TraversalNeverEntersCatalogOrIndex()
    {
        File.WriteAllText(Path.Combine(_temp, "outside.ma2"), Yes);
        List("../outside.ma2", "b.ma2");
        Assert.That(_catalog.LoadDocument(1, 3), Is.Null);
        Assert.That(_catalog.SourceLines(Ma2Document.Parse(Yes, new(1, 3, BuddySide.Solo, "../outside.ma2"))), Is.Null);
        Assert.That((await Build()).Unknown, Is.EqualTo(1));
        Assert.That(Index.Search(Sweep).Coverage.Unknown, Is.EqualTo(1));
    }
}
