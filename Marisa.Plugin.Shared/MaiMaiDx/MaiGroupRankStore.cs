using System.Collections.Concurrent;
using System.Text;
using Newtonsoft.Json;
using NLog;

namespace Marisa.Plugin.Shared.MaiMaiDx;

public sealed class MaiGroupRankMember
{
    [JsonProperty("qq")]
    public long Qq { get; set; }

    [JsonProperty("nickname")]
    public string Nickname { get; set; } = "";

    [JsonProperty("joinedAtUtc")]
    public DateTimeOffset JoinedAtUtc { get; set; }

    [JsonProperty("banned")]
    public bool Banned { get; set; }

    [JsonProperty("bannedAtUtc", NullValueHandling = NullValueHandling.Ignore)]
    public DateTimeOffset? BannedAtUtc { get; set; }

    [JsonIgnore]
    public bool Active => !Banned;

    internal MaiGroupRankMember Clone() => new()
    {
        Qq = Qq,
        Nickname = Nickname,
        JoinedAtUtc = JoinedAtUtc,
        Banned = Banned,
        BannedAtUtc = BannedAtUtc
    };
}

public sealed class MaiGroupRankDocument
{
    [JsonProperty("version")]
    public int Version { get; set; } = 1;

    [JsonProperty("groupId")]
    public long GroupId { get; set; }

    [JsonProperty("members")]
    public List<MaiGroupRankMember> Members { get; set; } = [];
}

public sealed record MaiGroupRankJoinResult(
    bool Joined,
    bool IsNewMember,
    bool IsBanned,
    MaiGroupRankMember? Member);

public sealed record MaiGroupRankLeaveResult(
    bool Left,
    bool WasMember,
    bool IsBanned);

public sealed record MaiGroupRankKickResult(
    bool Kicked,
    bool WasActiveMember,
    bool AlreadyBanned,
    MaiGroupRankMember Member);

/// <summary>
///     Result of an admin restore operation. Restoring removes the ban record from the group's blacklist
///     so the user may explicitly opt back in via <see cref="MaiGroupRankStore.JoinAsync" /> without silent auto-join.
/// </summary>
public sealed record MaiGroupRankRestoreResult(
    bool Unbanned,
    bool WasBanned,
    bool IsCurrentlyActive);

/// <summary>
///     External JSON sidecar store for explicit per-group MaiMai leaderboard membership at
///     <c>{DataRoot}\group-rank\maimai\{groupId}.json</c>.
/// </summary>
public sealed class MaiGroupRankStore
{
    private static readonly Logger Logger = LogManager.GetCurrentClassLogger();
    private static readonly Encoding Utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);

    public static MaiGroupRankStore Default { get; } = new();

    private readonly string _dataRoot;
    private readonly TimeProvider _timeProvider;
    private readonly ConcurrentDictionary<long, SemaphoreSlim> _groupLocks = new();

    public MaiGroupRankStore(
        string? dataRoot = null,
        TimeProvider? timeProvider = null)
    {
        _dataRoot = string.IsNullOrWhiteSpace(dataRoot)
            ? PlayerSnapshotStore.ResolveDefaultDataRoot()
            : Path.GetFullPath(dataRoot.Trim());
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    public string DataRoot => _dataRoot;

    public string GetGroupFilePath(long groupId)
    {
        ValidateGroupId(groupId);
        return Path.Combine(_dataRoot, "group-rank", "maimai", $"{groupId}.json");
    }

    public async Task<MaiGroupRankJoinResult> JoinAsync(
        long groupId,
        long qq,
        string? nickname,
        CancellationToken cancellationToken = default)
    {
        ValidateGroupId(groupId);
        ValidateQq(qq);

        var path = GetGroupFilePath(groupId);
        var gate = GetGroupLock(groupId);
        var sanitizedNickname = SanitizeNickname(nickname);

        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var doc = await ReadDocumentUnsafeAsync(path, groupId, cancellationToken).ConfigureAwait(false);
            var existing = FindMember(doc, qq);

            if (existing is not null && existing.Banned)
            {
                return new MaiGroupRankJoinResult(
                    Joined: false,
                    IsNewMember: false,
                    IsBanned: true,
                    Member: existing.Clone());
            }

            var now = _timeProvider.GetUtcNow();
            bool isNew;
            MaiGroupRankMember target;

            if (existing is not null)
            {
                isNew = false;
                if (!string.IsNullOrEmpty(sanitizedNickname))
                {
                    existing.Nickname = sanitizedNickname;
                }

                existing.JoinedAtUtc = now;
                target = existing;
            }
            else
            {
                isNew = true;
                target = new MaiGroupRankMember
                {
                    Qq = qq,
                    Nickname = sanitizedNickname,
                    JoinedAtUtc = now,
                    Banned = false,
                    BannedAtUtc = null
                };
                doc.Members.Add(target);
                doc.Members.Sort(static (a, b) => a.Qq.CompareTo(b.Qq));
            }

            await WriteDocumentAtomicallyUnsafeAsync(path, doc, cancellationToken).ConfigureAwait(false);

            return new MaiGroupRankJoinResult(
                Joined: true,
                IsNewMember: isNew,
                IsBanned: false,
                Member: target.Clone());
        }
        finally
        {
            gate.Release();
        }
    }

    public async Task<MaiGroupRankLeaveResult> LeaveAsync(
        long groupId,
        long qq,
        CancellationToken cancellationToken = default)
    {
        ValidateGroupId(groupId);
        ValidateQq(qq);

        var path = GetGroupFilePath(groupId);
        var gate = GetGroupLock(groupId);

        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!File.Exists(path))
            {
                return new MaiGroupRankLeaveResult(Left: false, WasMember: false, IsBanned: false);
            }

            var doc = await ReadDocumentUnsafeAsync(path, groupId, cancellationToken).ConfigureAwait(false);
            var existing = FindMember(doc, qq);
            if (existing is null)
            {
                return new MaiGroupRankLeaveResult(Left: false, WasMember: false, IsBanned: false);
            }

            if (existing.Banned)
            {
                return new MaiGroupRankLeaveResult(Left: false, WasMember: false, IsBanned: true);
            }

            doc.Members.Remove(existing);
            await WriteDocumentAtomicallyUnsafeAsync(path, doc, cancellationToken).ConfigureAwait(false);
            return new MaiGroupRankLeaveResult(Left: true, WasMember: true, IsBanned: false);
        }
        finally
        {
            gate.Release();
        }
    }

    public async Task<MaiGroupRankKickResult> KickAsync(
        long groupId,
        long qq,
        CancellationToken cancellationToken = default)
    {
        ValidateGroupId(groupId);
        ValidateQq(qq);

        var path = GetGroupFilePath(groupId);
        var gate = GetGroupLock(groupId);

        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var doc = await ReadDocumentUnsafeAsync(path, groupId, cancellationToken).ConfigureAwait(false);
            var existing = FindMember(doc, qq);
            if (existing is not null && existing.Banned)
            {
                return new MaiGroupRankKickResult(
                    Kicked: false,
                    WasActiveMember: false,
                    AlreadyBanned: true,
                    Member: existing.Clone());
            }

            var now = _timeProvider.GetUtcNow();
            bool wasActive;
            MaiGroupRankMember target;

            if (existing is not null)
            {
                wasActive = true;
                existing.Banned = true;
                existing.BannedAtUtc = now;
                target = existing;
            }
            else
            {
                wasActive = false;
                target = new MaiGroupRankMember
                {
                    Qq = qq,
                    Nickname = "",
                    JoinedAtUtc = default,
                    Banned = true,
                    BannedAtUtc = now
                };
                doc.Members.Add(target);
                doc.Members.Sort(static (a, b) => a.Qq.CompareTo(b.Qq));
            }

            await WriteDocumentAtomicallyUnsafeAsync(path, doc, cancellationToken).ConfigureAwait(false);

            return new MaiGroupRankKickResult(
                Kicked: true,
                WasActiveMember: wasActive,
                AlreadyBanned: false,
                Member: target.Clone());
        }
        finally
        {
            gate.Release();
        }
    }

    public async Task<MaiGroupRankRestoreResult> RestoreAsync(
        long groupId,
        long qq,
        CancellationToken cancellationToken = default)
    {
        ValidateGroupId(groupId);
        ValidateQq(qq);

        var path = GetGroupFilePath(groupId);
        var gate = GetGroupLock(groupId);

        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!File.Exists(path))
            {
                return new MaiGroupRankRestoreResult(Unbanned: false, WasBanned: false, IsCurrentlyActive: false);
            }

            var doc = await ReadDocumentUnsafeAsync(path, groupId, cancellationToken).ConfigureAwait(false);
            var existing = FindMember(doc, qq);
            if (existing is null)
            {
                return new MaiGroupRankRestoreResult(Unbanned: false, WasBanned: false, IsCurrentlyActive: false);
            }

            if (!existing.Banned)
            {
                return new MaiGroupRankRestoreResult(Unbanned: false, WasBanned: false, IsCurrentlyActive: true);
            }

            doc.Members.Remove(existing);
            await WriteDocumentAtomicallyUnsafeAsync(path, doc, cancellationToken).ConfigureAwait(false);
            return new MaiGroupRankRestoreResult(Unbanned: true, WasBanned: true, IsCurrentlyActive: false);
        }
        finally
        {
            gate.Release();
        }
    }

    /// <summary>
    ///     Updates the stored display nickname only when <paramref name="qq" /> is already an active, non-banned
    ///     member of <paramref name="groupId" />. Strictly a no-op for non-members and banned users.
    /// </summary>
    public async Task<bool> TouchNicknameAsync(
        long groupId,
        long qq,
        string? nickname,
        CancellationToken cancellationToken = default)
    {
        ValidateGroupId(groupId);
        ValidateQq(qq);

        var sanitizedNickname = SanitizeNickname(nickname);
        if (string.IsNullOrEmpty(sanitizedNickname))
        {
            return false;
        }

        var path = GetGroupFilePath(groupId);
        var gate = GetGroupLock(groupId);

        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!File.Exists(path))
            {
                return false;
            }

            var doc = await ReadDocumentUnsafeAsync(path, groupId, cancellationToken).ConfigureAwait(false);
            var existing = FindMember(doc, qq);
            if (existing is null || existing.Banned)
            {
                return false;
            }

            if (string.Equals(existing.Nickname, sanitizedNickname, StringComparison.Ordinal))
            {
                return false;
            }

            existing.Nickname = sanitizedNickname;
            await WriteDocumentAtomicallyUnsafeAsync(path, doc, cancellationToken).ConfigureAwait(false);
            return true;
        }
        finally
        {
            gate.Release();
        }
    }

    public async Task<IReadOnlyList<MaiGroupRankMember>> GetActiveMembersAsync(
        long groupId,
        CancellationToken cancellationToken = default)
    {
        ValidateGroupId(groupId);

        var path = GetGroupFilePath(groupId);
        var gate = GetGroupLock(groupId);

        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!File.Exists(path))
            {
                return [];
            }

            var doc = await ReadDocumentUnsafeAsync(path, groupId, cancellationToken).ConfigureAwait(false);
            return doc.Members
                .Where(static m => m.Active)
                .OrderBy(static m => m.Qq)
                .Select(static m => m.Clone())
                .ToList();
        }
        finally
        {
            gate.Release();
        }
    }

    public async Task<bool> IsActiveMemberAsync(
        long groupId,
        long qq,
        CancellationToken cancellationToken = default)
    {
        var member = await GetMemberAsync(groupId, qq, cancellationToken).ConfigureAwait(false);
        return member is { Active: true };
    }

    public async Task<bool> IsBannedAsync(
        long groupId,
        long qq,
        CancellationToken cancellationToken = default)
    {
        var member = await GetMemberAsync(groupId, qq, cancellationToken).ConfigureAwait(false);
        return member is { Banned: true };
    }

    public async Task<MaiGroupRankMember?> GetMemberAsync(
        long groupId,
        long qq,
        CancellationToken cancellationToken = default)
    {
        ValidateGroupId(groupId);
        ValidateQq(qq);

        var path = GetGroupFilePath(groupId);
        var gate = GetGroupLock(groupId);

        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!File.Exists(path))
            {
                return null;
            }

            var doc = await ReadDocumentUnsafeAsync(path, groupId, cancellationToken).ConfigureAwait(false);
            return FindMember(doc, qq)?.Clone();
        }
        finally
        {
            gate.Release();
        }
    }

    private SemaphoreSlim GetGroupLock(long groupId) =>
        _groupLocks.GetOrAdd(groupId, static _ => new SemaphoreSlim(1, 1));

    private static MaiGroupRankMember? FindMember(MaiGroupRankDocument doc, long qq) =>
        doc.Members.FirstOrDefault(m => m.Qq == qq);

    private static void ValidateGroupId(long groupId)
    {
        if (groupId <= 0)
            throw new ArgumentOutOfRangeException(nameof(groupId), "Group ID must be positive.");
    }

    private static void ValidateQq(long qq)
    {
        if (qq <= 0)
            throw new ArgumentOutOfRangeException(nameof(qq), "QQ must be positive.");
    }

    private static string SanitizeNickname(string? nickname)
    {
        if (string.IsNullOrWhiteSpace(nickname)) return "";

        var cleaned = nickname
            .Replace("\r", string.Empty, StringComparison.Ordinal)
            .Replace("\n", " ", StringComparison.Ordinal)
            .Replace("\t", " ", StringComparison.Ordinal)
            .Trim();

        return cleaned.Length > 64 ? cleaned[..64].TrimEnd() : cleaned;
    }

    private static async Task<MaiGroupRankDocument> ReadDocumentUnsafeAsync(
        string path,
        long groupId,
        CancellationToken cancellationToken)
    {
        if (!File.Exists(path))
        {
            return new MaiGroupRankDocument { Version = 1, GroupId = groupId };
        }

        try
        {
            var json = await File.ReadAllTextAsync(path, Utf8NoBom, cancellationToken).ConfigureAwait(false);
            var doc = JsonConvert.DeserializeObject<MaiGroupRankDocument>(json);
            if (doc is null)
            {
                return new MaiGroupRankDocument { Version = 1, GroupId = groupId };
            }

            doc.Version = doc.Version <= 0 ? 1 : doc.Version;
            doc.GroupId = groupId;
            doc.Members ??= [];
            return doc;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            Logger.Warn("Failed to read MaiGroupRankStore file {0} ({1}: {2})", path, ex.GetType().Name, ex.Message);
            return new MaiGroupRankDocument { Version = 1, GroupId = groupId };
        }
    }

    private static async Task WriteDocumentAtomicallyUnsafeAsync(
        string path,
        MaiGroupRankDocument document,
        CancellationToken cancellationToken)
    {
        var dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrWhiteSpace(dir))
        {
            Directory.CreateDirectory(dir);
        }

        var tmpPath = $"{path}.{Guid.NewGuid():N}.tmp";
        try
        {
            var json = JsonConvert.SerializeObject(document, Formatting.Indented);
            await File.WriteAllTextAsync(tmpPath, json, Utf8NoBom, cancellationToken).ConfigureAwait(false);
            File.Move(tmpPath, path, overwrite: true);
        }
        catch
        {
            try
            {
                if (File.Exists(tmpPath)) File.Delete(tmpPath);
            }
            catch
            {
                // Best-effort cleanup of temp file.
            }

            throw;
        }
    }
}
