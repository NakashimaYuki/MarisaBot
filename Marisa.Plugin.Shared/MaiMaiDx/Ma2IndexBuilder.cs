using System.Collections.Immutable;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Marisa.Configuration;

namespace Marisa.Plugin.Shared.MaiMaiDx;

public sealed record Ma2SongIdentity(string Title, string ChartType, string Version, double[] Constants);
public sealed record Ma2IndexHeader(int IndexFormatVersion, int ParserVersion, int ClockVersion, int GeometryVersion,
    int PatternRuleVersion, string ManifestContentHash, string ChartContentHash, string MetadataVersion);
public sealed record Ma2IndexMetadata(ChartKey Key, string Title, string Version, string AddVersion, string CnVersion,
    string Designer, string ChartType, double Ds, double Bpm, bool IsUtage, bool InCn, double ManifestDs, double? CnDs)
{
    public string DsSource => CnDs.HasValue ? "cn" : "manifest";

    public static Ma2IndexMetadata Resolve(ChartKey key, Ma2ManifestSong song, Ma2ManifestChart chart,
        Ma2SongIdentity? identity)
    {
        if (identity != null && (!string.Equals(song.Title.Trim(), identity.Title.Trim(), StringComparison.OrdinalIgnoreCase)
            || (uint)key.DiffIdx >= identity.Constants.Length)) identity = null;
        var type = identity?.ChartType?.ToUpperInvariant() is ("SD" or "DX") and var known ? known : "unknown";
        var manifest = chart.Level + chart.LevelDecimal / 10d;
        double? cn = identity?.Constants[key.DiffIdx] is > 0 and var value && double.IsFinite(value) ? value : null;
        return new(key, song.Title, song.Version, song.AddVersion, identity?.Version ?? "", chart.NotesDesigner ?? "",
            type, cn ?? manifest, song.Bpm, song.IsUtage, identity != null, manifest, cn);
    }
}
public readonly record struct Ma2IndexProfile(int Frames, int Heads, int Touches, int Slides, long LastTick)
{
    // Materialized totals are versioned with the matcher. Evidence is always decoded and
    // matched on demand. Negative counts mean no proof, never a zero.
    internal ImmutableArray<int> Counts { get; init; }
}
internal sealed record Ma2IndexEntry(Ma2IndexMetadata Metadata, string Hash, int Shard, long Offset, int Length,
    byte[] Checksum, ImmutableArray<ChartDiagnostic> Diagnostics, Ma2IndexProfile Profile)
{
    public ChartKey Key => Metadata.Key;
}

public sealed record Ma2BuildResult(EvidenceStatus Status, string? Generation, int Reused, int Parsed, int Unknown,
    string? Error = null);

public sealed class Ma2IndexBuilder(Func<string?> sourceRoot, string? indexRoot = null)
{
    private const int Format = 2, Parser = 2, Clock = 1, Geometry = 1, Rules = 2;
    private const string Marker = ".ma2-generation";
    private const string Owner = "Marisa MA2 snapshot v1";
    private const int ShardSize = 256;
    private static readonly PatternPreset[] Presets = Enum.GetValues<PatternPreset>();
    private static readonly string[] Tables = ["catalog.bin", "postings.bin", "profiles.bin", "diagnostics.json"];
    public Ma2IndexBuilder(string source, string? output = null) : this(() => source, output) { }

    internal static string Hash(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
    internal static string ShardPath(string path, int shard) => Path.Combine(path, "blocks", $"{shard:D2}.bin");

    internal (string Source, string Root) ResolvePaths() =>
        (Path.GetFullPath(sourceRoot() ?? throw new DirectoryNotFoundException()),
            Path.GetFullPath(indexRoot ?? Path.Combine(ConfigurationManager.Configuration.TempPath,
                "maimai", "ma2-index", "v1")));

    internal (Ma2Snapshot Snapshot, Ma2BuildResult Result) Build((string Source, string Root) paths, bool reset,
        Func<IReadOnlyDictionary<long, Ma2SongIdentity>>? metadata, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var (source, root) = paths;
        if (!Directory.Exists(source)) throw new DirectoryNotFoundException();
        if (Inside(source, root) || Inside(root, source)) throw new InvalidOperationException("Overlapping roots");
        GuardPath(root);
        GuardPath(source);
        var manifestPath = SourcePath(source, "manifest.json");
        var manifest = File.ReadAllBytes(manifestPath);
        var songs = Newtonsoft.Json.JsonConvert.DeserializeObject<List<Ma2ManifestSong>>(
            Encoding.UTF8.GetString(manifest).TrimStart('\uFEFF')) ?? throw new InvalidDataException("Invalid manifest");
        var byId = songs.ToDictionary(s => s.Id);
        var charts = Ma2ChartCatalog.ManifestCharts(songs).ToArray();
        var identities = metadata?.Invoke();
        var manifestHash = Hash(manifest);
        var metadataVersion = Hash(JsonSerializer.SerializeToUtf8Bytes(identities?.OrderBy(x => x.Key)));
        token.ThrowIfCancellationRequested();
        Directory.CreateDirectory(root);
        using var writerLock = new FileStream(Path.Combine(root, ".writer"), FileMode.OpenOrCreate, FileAccess.Write, FileShare.None);
        foreach (var path in Directory.EnumerateDirectories(root, ".building-*"))
            if (Guid.TryParseExact(Path.GetFileName(path)[10..], "N", out _)) RemoveOwned(path);
        using var old = TryOpen(root);
        // A verified warm generation needs no scratch copy or posting transposition.
        if (!reset && old != null && old.Header.ManifestContentHash == manifestHash &&
            old.Header.MetadataVersion == metadataVersion && old.Entries.Length == charts.Length &&
            Unchanged(source, old, token))
            return (old.Retain(), new(EvidenceStatus.Ok, old.Generation, charts.Length, 0, 0));
        var previous = old?.Entries.Select((e, i) => (e.Key, i)).ToDictionary(x => x.Key, x => x.i);
        var number = checked(GenerationNumbers(root).DefaultIfEmpty().Max() + 1);
        var generation = $"generation-{number:D3}";
        var destination = Path.Combine(root, generation);
        var temp = Path.Combine(root, $".building-{Guid.NewGuid():N}");
        var pointer = Path.Combine(root, $".CURRENT-{Guid.NewGuid():N}.tmp");
        var entries = new List<Ma2IndexEntry>(charts.Length);
        var postings = new Ma2Postings(charts.Length);
        int reused = 0, parsed = 0;
        Directory.CreateDirectory(temp);
        File.WriteAllText(Path.Combine(temp, Marker), Owner);
        try
        {
            Directory.CreateDirectory(Path.Combine(temp, "blocks"));
            using var aggregate = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            for (var start = 0; start < charts.Length; start += ShardSize)
            {
                int shard = start / ShardSize;
                using var file = new FileStream(ShardPath(temp, shard), FileMode.CreateNew, FileAccess.Write);
                for (int i = start; i < Math.Min(start + ShardSize, charts.Length); i++)
                {
                    token.ThrowIfCancellationRequested();
                    var (key, chart, error) = charts[i];
                    var song = byId[key.SongId];
                    var info = Ma2IndexMetadata.Resolve(key, song, chart, identities?.GetValueOrDefault(key.SongId));
                    byte[] block = [];
                    string hash = "";
                    Ma2IndexProfile profile = default;
                    ImmutableArray<ChartDiagnostic> diagnostics;
                    if (error != null) diagnostics = [error];
                    else
                    {
                        try
                        {
                            var bytes = File.ReadAllBytes(SourcePath(source, key.RelativeFile));
                            hash = Hash(bytes);
                            if (old != null && previous!.TryGetValue(key, out var ordinal) &&
                                old.Entries[ordinal] is { Length: > 0 } cached && cached.Hash == hash)
                            {
                                block = old.Block(cached);
                                postings.Copy(i, old.Postings, ordinal);
                                profile = cached.Profile;
                                diagnostics = cached.Diagnostics;
                                reused++;
                            }
                            else
                            {
                                var doc = Ma2Document.FromBytes(bytes, key);
                                diagnostics = doc.Diagnostics;
                                if (doc.IsUsable)
                                {
                                    block = Ma2IndexBlocks.Encode(doc);
                                    profile = new(doc.Frames.Length, doc.Timeline.Heads.Length, doc.Touches.Length, doc.Slides.Length, doc.LastTick)
                                    {
                                        Counts = [.. Presets.Select(p => Ma2Matcher.CountPreset(doc, p, token))]
                                    };
                                    postings.Index(i, doc);
                                }
                                parsed++;
                            }
                        }
                        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException
                            or ArgumentException or OverflowException or FormatException)
                        {
                            block = [];
                            diagnostics = [new(ex is FileNotFoundException or DirectoryNotFoundException ? "missing_file" : "invalid_chart",
                                0, key.RelativeFile, Ma2Domain.All)];
                        }
                    }
                    aggregate.AppendData(Encoding.UTF8.GetBytes(hash + "\n"));
                    entries.Add(new(info, hash, shard, file.Position, block.Length, SHA256.HashData(block), diagnostics, profile));
                    file.Write(block);
                }
            }
            var header = new Ma2IndexHeader(Format, Parser, Clock, Geometry, Rules, manifestHash,
                Convert.ToHexString(aggregate.GetHashAndReset()), metadataVersion);
            int unknown = entries.Count(x => x.Length == 0);
            WriteTables(temp, entries, header, postings);
            using (var check = Open(temp))
            {
                if (check.Entries.Length != charts.Length || check.Header != header) throw new InvalidDataException();
                foreach (var group in check.Entries.Where(e => e.Length > 0).GroupBy(e => e.Shard))
                {
                    token.ThrowIfCancellationRequested();
                    var e = group.First();
                    var d = Ma2IndexBlocks.Decode(check.Block(e), e);
                    var probe = new Ma2PatternPlan(PatternPreset.Sweep);
                    var candidates = check.Postings.Candidates(probe);
                    var n = check.Ordinal[e.Key];
                    if (d.Frames.Length != e.Profile.Frames || d.Timeline.Heads.Length != e.Profile.Heads ||
                        !Ma2Matcher.MatchChart(d, probe, token).Items.IsEmpty && (candidates[n / 8] & (1 << (n % 8))) == 0)
                        throw new InvalidDataException("MA2 self-check failed");
                }
            }
            token.ThrowIfCancellationRequested();
            Directory.Move(temp, destination);
            var snapshot = Open(destination);
            try
            {
                File.WriteAllText(pointer, generation);
                token.ThrowIfCancellationRequested();
                File.Move(pointer, Path.Combine(root, "CURRENT"), true);
                Cleanup(root);
                return (snapshot, new(EvidenceStatus.Ok, generation, reused, parsed, unknown));
            }
            catch { snapshot.Dispose(); RemoveOwned(destination); throw; }
        }
        finally
        {
            RemoveOwned(temp);
            if (File.Exists(pointer)) File.Delete(pointer);
        }
    }

    internal static string SourcePath(string source, string relativeFile)
    {
        if (Path.IsPathRooted(relativeFile) || relativeFile.Contains(':'))
            throw new InvalidDataException("Invalid source path");
        var path = Path.GetFullPath(Path.Combine(source, relativeFile));
        if (!Inside(source, path)) throw new InvalidDataException("Path outside source");
        GuardPath(path);
        return path;
    }

    private static bool Unchanged(string source, Ma2Snapshot old, CancellationToken token)
    {
        foreach (var e in old.Entries)
        {
            token.ThrowIfCancellationRequested();
            if (e.Length == 0) return false;
            try
            {
                if (Hash(File.ReadAllBytes(SourcePath(source, e.Key.RelativeFile))) != e.Hash) return false;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
            {
                return false; // build records a per-chart diagnostic
            }
        }
        return true;
    }

    private static bool Inside(string parent, string child)
    {
        var relative = Path.GetRelativePath(parent, child);
        return !Path.IsPathRooted(relative) && relative != ".." && !relative.StartsWith(".." + Path.DirectorySeparatorChar);
    }

    private static void GuardPath(string path)
    {
        // Check parents before probing their children, including the source root itself.
        var components = new Stack<string>();
        for (string? p = path; p != null; p = Path.GetDirectoryName(p)) components.Push(p);
        foreach (var p in components)
        {
            try
            {
                if (File.GetAttributes(p).HasFlag(FileAttributes.ReparsePoint))
                    throw new InvalidDataException("Unexpected reparse point");
            }
            catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { break; }
        }
    }

    private static IEnumerable<int> GenerationNumbers(string root) =>
        Directory.EnumerateDirectories(root, "generation-*").Select(p => GenerationNumber(Path.GetFileName(p))).Where(n => n > 0);

    private static int GenerationNumber(string name) =>
        name.StartsWith("generation-", StringComparison.Ordinal) && int.TryParse(name.AsSpan(11), NumberStyles.None,
            CultureInfo.InvariantCulture, out var n) && name == $"generation-{n:D3}" ? n : 0;

    internal static void Cleanup(string root)
    {
        try
        {
            var current = GenerationNumber(File.ReadAllText(Path.Combine(root, "CURRENT")));
            foreach (var n in GenerationNumbers(root).Where(n => n < current &&
                File.Exists(Path.Combine(root, $"generation-{n:D3}", Marker))).OrderDescending().Skip(1))
                RemoveOwned(Path.Combine(root, $"generation-{n:D3}"));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* retry at next publication */ }
    }

    // Each open snapshot holds the marker with FileShare.Read. An exclusive open fails
    // across processes as long as any reader still owns a lease. Never recurse into a tree.
    private static void RemoveOwned(string path)
    {
        try
        {
            if (!Directory.Exists(path) || File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint)) return;
            var marker = Path.Combine(path, Marker);
            if (!File.Exists(marker) || File.GetAttributes(marker).HasFlag(FileAttributes.ReparsePoint)) return;
            using (var pin = new FileStream(marker, FileMode.Open, FileAccess.Read, FileShare.None))
            {
                using var reader = new StreamReader(pin);
                if (reader.ReadToEnd() != Owner) return;
                var blocks = Path.Combine(path, "blocks");
                if (Directory.Exists(blocks))
                {
                    if (File.GetAttributes(blocks).HasFlag(FileAttributes.ReparsePoint)) return;
                    foreach (var file in Directory.EnumerateFiles(blocks, "*.bin"))
                        if (int.TryParse(Path.GetFileNameWithoutExtension(file), out var n) && file == ShardPath(path, n))
                            File.Delete(file);
                    Directory.Delete(blocks);
                }
                foreach (var name in Tables.Append("checksums")) File.Delete(Path.Combine(path, name));
            }
            File.Delete(marker);
            Directory.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* pinned or not owned */ }
    }

    private static IEnumerable<string> Files(string path)
    {
        foreach (var name in Tables) yield return Path.Combine(path, name);
        foreach (var file in Directory.EnumerateFiles(Path.Combine(path, "blocks"), "*.bin").Order(StringComparer.Ordinal))
            yield return file;
    }

    private static string Digest(string path)
    {
        using var file = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(file));
    }

    private static void WriteTables(string path, List<Ma2IndexEntry> entries, Ma2IndexHeader header, Ma2Postings postings)
    {
        using (var table = new BinaryWriter(File.Create(Path.Combine(path, "catalog.bin"))))
        using (var profile = new BinaryWriter(File.Create(Path.Combine(path, "profiles.bin"))))
        {
            table.Write("MA2");
            table.Write(JsonSerializer.Serialize(header));
            table.Write(entries.Count);
            foreach (var e in entries)
            {
                var m = e.Metadata;
                table.Write(e.Key.SongId);
                table.Write(e.Key.DiffIdx);
                table.Write((byte)e.Key.Side);
                table.Write(e.Key.RelativeFile);
                table.Write(m.Title);
                table.Write(m.Version);
                table.Write(m.AddVersion);
                table.Write(m.CnVersion);
                table.Write(m.Designer);
                table.Write(m.ChartType);
                table.Write(m.Ds);
                table.Write(m.Bpm);
                table.Write(m.IsUtage);
                table.Write(m.InCn);
                table.Write(m.ManifestDs);
                table.Write(m.CnDs ?? 0);
                table.Write(e.Hash);
                table.Write(e.Shard);
                table.Write(e.Offset);
                table.Write(e.Length);
                table.Write(e.Checksum);
                profile.Write(e.Profile.Frames);
                profile.Write(e.Profile.Heads);
                profile.Write(e.Profile.Touches);
                profile.Write(e.Profile.Slides);
                profile.Write(e.Profile.LastTick);
                foreach (var preset in Presets)
                    profile.Write(e.Profile.Counts.IsDefault ? -1 : e.Profile.Counts[(int)preset]);
            }
        }
        postings.Save(Path.Combine(path, "postings.bin"));
        using (var log = File.Create(Path.Combine(path, "diagnostics.json")))
            JsonSerializer.Serialize(log, entries.Where(e => !e.Diagnostics.IsEmpty).Select(e => new Issue(e.Key, e.Diagnostics)));
        File.WriteAllLines(Path.Combine(path, "checksums"), Files(path).Select(Digest));
    }

    private sealed record Issue(ChartKey Key, ImmutableArray<ChartDiagnostic> Diagnostics);

    private static Ma2Snapshot? TryOpen(string root)
    {
        try
        {
            var name = File.ReadAllText(Path.Combine(root, "CURRENT"));
            return GenerationNumber(name) > 0 ? Open(Path.Combine(root, name)) : null;
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or JsonException
            or ArgumentException or FormatException or OverflowException)
        {
            return null;
        }
    }

    private static Ma2Snapshot Open(string path)
    {
        GuardPath(path);
        var pin = File.OpenRead(Path.Combine(path, Marker));
        try
        {
            using (var owner = new StreamReader(pin, leaveOpen: true))
                if (owner.ReadToEnd() != Owner) throw new InvalidDataException();
            if (!File.ReadAllLines(Path.Combine(path, "checksums")).SequenceEqual(Files(path).Select(Digest)))
                throw new InvalidDataException("MA2 checksum failure");
            using var table = new BinaryReader(File.OpenRead(Path.Combine(path, "catalog.bin")));
            using var profile = new BinaryReader(File.OpenRead(Path.Combine(path, "profiles.bin")));
            if (table.ReadString() != "MA2" || JsonSerializer.Deserialize<Ma2IndexHeader>(table.ReadString()) is not
                { IndexFormatVersion: Format, ParserVersion: Parser, ClockVersion: Clock, GeometryVersion: Geometry,
                    PatternRuleVersion: Rules } header) throw new InvalidDataException("MA2 version mismatch");
            int count = table.ReadInt32();
            if (count < 0 || count > table.BaseStream.Length / 64) throw new InvalidDataException();
            var postings = Ma2Postings.Load(Path.Combine(path, "postings.bin"), count);
            using var log = File.OpenRead(Path.Combine(path, "diagnostics.json"));
            var diagnostics = JsonSerializer.Deserialize<Issue[]>(log)!.ToDictionary(x => x.Key, x => x.Diagnostics);
            var entries = new Ma2IndexEntry[count];
            long expected = 0, size = 0;
            for (var i = 0; i < count; i++)
            {
                var key = new ChartKey(table.ReadInt64(), table.ReadInt32(), (BuddySide)table.ReadByte(), table.ReadString());
                var metadata = new Ma2IndexMetadata(key, table.ReadString(), table.ReadString(), table.ReadString(),
                    table.ReadString(), table.ReadString(), table.ReadString(), table.ReadDouble(), table.ReadDouble(),
                    table.ReadBoolean(), table.ReadBoolean(), table.ReadDouble(),
                    table.ReadDouble() is > 0 and var ds ? ds : null);
                entries[i] = new(metadata, table.ReadString(), table.ReadInt32(), table.ReadInt64(), table.ReadInt32(),
                    table.ReadBytes(32), diagnostics.GetValueOrDefault(key, []),
                    new(profile.ReadInt32(), profile.ReadInt32(), profile.ReadInt32(), profile.ReadInt32(), profile.ReadInt64())
                    {
                        Counts = [.. Presets.Select(_ => profile.ReadInt32())]
                    });
                var e = entries[i];
                if (i % ShardSize == 0)
                {
                    expected = 0;
                    size = new FileInfo(ShardPath(path, i / ShardSize)).Length;
                }
                if (e.Shard != i / ShardSize || e.Offset != expected || e.Length < 0 || e.Length > size - expected ||
                    e.Checksum.Length != 32) throw new InvalidDataException("Invalid MA2 offset");
                expected += e.Length;
                if ((i + 1 == count || (i + 1) % ShardSize == 0) && expected != size) throw new InvalidDataException();
            }
            if (table.BaseStream.Position != table.BaseStream.Length || profile.BaseStream.Position != profile.BaseStream.Length)
                throw new InvalidDataException("Trailing MA2 records");
            return new(path, header, entries, postings, pin);
        }
        catch { pin.Dispose(); throw; }
    }
}
