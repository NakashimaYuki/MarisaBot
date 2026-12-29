using System.Dynamic;
using System.Net;
using System.Text.Json;
using Flurl.Http;
using Marisa.Configuration;
using Marisa.Plugin.Shared.Interface;
using Marisa.Plugin.Shared.Lxns;
using Marisa.Plugin.Shared.Util.SongDb;
using Newtonsoft.Json;
using Newtonsoft.Json.Converters;
using NLog;

namespace Marisa.Plugin.Shared.Chunithm.DataFetcher;

public class LxnsDataFetcher(SongDb<ChunithmSong> songDb) : DataFetcher(songDb), ICanReset
{
    private static readonly Logger Logger = LogManager.GetCurrentClassLogger();
    private const string BaseUrl = "https://maimai.lxns.net/api/v0/chunithm";
    private const string NotBoundHint = "[Lxns] 请先使用 bind → 选择 lxns 完成 OAuth 授权后再试";
    private const string SharedSongListUrl = "https://maimai.lxns.net/api/v0/chunithm/song/list?notes=true";
    private const string SnapshotFileName = "lxns_chunithm_song_list_snapshot.json";
    private static readonly SemaphoreSlim SongListGate = new(1, 1);
    private static List<ChunithmSong>? _songList;

    public static List<ChunithmSong> GetSharedSongList()
    {
        if (Volatile.Read(ref _songList) is { } cached) return cached;
        return GetSharedSongListAsync().GetAwaiter().GetResult();
    }

    public static async Task<List<ChunithmSong>> GetSharedSongListAsync(CancellationToken cancellationToken = default)
    {
        if (Volatile.Read(ref _songList) is { } cached) return cached;

        await SongListGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (Volatile.Read(ref _songList) is { } doubleChecked) return doubleChecked;

            try
            {
                var rawJson = await SharedSongListUrl
                    .WithTimeout(TimeSpan.FromSeconds(15))
                    .GetStringAsync(cancellationToken: cancellationToken)
                    .ConfigureAwait(false);

                var songs = ParseSharedSongListJson(rawJson);
                if (songs.Count > 0)
                {
                    TrySaveSongListSnapshot(rawJson);
                    Volatile.Write(ref _songList, songs);
                    return songs;
                }

                Logger.Warn("Lxns Chunithm song list returned 0 songs; attempting local snapshot fallback.");
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                Logger.Warn(ex, "Failed to fetch Chunithm shared song list from Lxns; attempting local disk snapshot fallback.");
            }

            if (TryLoadSongListSnapshot(out var snapshotSongs))
            {
                Volatile.Write(ref _songList, snapshotSongs);
                return snapshotSongs;
            }

            if (TryLoadLocalSongInfoFallback(out var localSongs))
            {
                Logger.Warn("Loaded {0} Chunithm songs from local SongInfo.json fallback because Lxns and snapshot were unavailable.", localSongs.Count);
                Volatile.Write(ref _songList, localSongs);
                return localSongs;
            }

            throw new HttpRequestException("[Lxns] 无法获取中二节奏曲库（在线接口、本地快照与离线曲库均不可用）");
        }
        finally
        {
            SongListGate.Release();
        }
    }

    public static string? GetSnapshotFilePath()
    {
        var tempPath = ConfigurationManager.TryGetConfiguration()?.Chunithm.TempPath;
        return string.IsNullOrWhiteSpace(tempPath) ? null : Path.Join(tempPath, SnapshotFileName);
    }

    private static void TrySaveSongListSnapshot(string rawJson)
    {
        try
        {
            var path = GetSnapshotFilePath();
            if (string.IsNullOrWhiteSpace(path)) return;

            var dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

            var tmp = $"{path}.{Guid.NewGuid():N}.tmp";
            File.WriteAllText(tmp, rawJson);
            File.Move(tmp, path, overwrite: true);
        }
        catch (Exception ex)
        {
            Logger.Warn(ex, "Failed to save Chunithm shared song list disk snapshot.");
        }
    }

    private static bool TryLoadSongListSnapshot(out List<ChunithmSong> songs)
    {
        songs = [];
        try
        {
            var path = GetSnapshotFilePath();
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return false;

            var rawJson = File.ReadAllText(path);
            var parsed = ParseSharedSongListJson(rawJson);
            if (parsed.Count == 0) return false;

            Logger.Info("Loaded {0} Chunithm songs from local Lxns disk snapshot: {1}", parsed.Count, path);
            songs = parsed;
            return true;
        }
        catch (Exception ex)
        {
            Logger.Warn(ex, "Failed to read Chunithm shared song list disk snapshot.");
            return false;
        }
    }

    private static bool TryLoadLocalSongInfoFallback(out List<ChunithmSong> songs)
    {
        songs = [];
        try
        {
            var resPath = ConfigurationManager.TryGetConfiguration()?.Chunithm.ResourcePath;
            if (string.IsNullOrWhiteSpace(resPath)) return false;

            var songInfoPath = Path.Join(resPath, "SongInfo.json");
            if (!File.Exists(songInfoPath)) return false;

            var data = JsonConvert.DeserializeObject<ExpandoObject[]>(File.ReadAllText(songInfoPath)) as dynamic[];
            if (data is null || data.Length == 0) return false;

            songs = data.Select(d => new ChunithmSong(d, ChunithmSong.DataSource.LocalResource))
                .Where(s => !DeletedSongs.Contains(s.Id))
                .ToList();
            return songs.Count > 0;
        }
        catch (Exception ex)
        {
            Logger.Warn(ex, "Failed to read local Chunithm SongInfo.json fallback.");
            return false;
        }
    }

    internal static List<ChunithmSong> ParseSharedSongListJson(string rawJson)
    {
        dynamic? response = JsonConvert.DeserializeObject<ExpandoObject>(rawJson, new ExpandoObjectConverter());
        if (response is null) return [];

        var versionMap = new Dictionary<int, string>();
        foreach (var v in response.versions)
        {
            versionMap[(int)v.version] = (string)v.title;
        }

        var allSongs = ((IEnumerable<dynamic>)response.songs).ToList();

        var normalData = new List<dynamic>();
        var weSongData = new List<dynamic>();
        var weOriginIds = new List<int>();

        foreach (var song in allSongs)
        {
            if (song.difficulties.Count > 0 && song.difficulties[0].difficulty == 5)
            {
                weSongData.Add(song);
                weOriginIds.Add((int)song.difficulties[0].origin_id);
            }
            else
            {
                normalData.Add(song);
            }
        }

        var songs = normalData
            .Select(x => new ChunithmSong(x, ChunithmSong.DataSource.Lxns))
            .Where(x => !DeletedSongs.Contains(x.Id))
            .ToList();

        for (var i = 0; i < weSongData.Count; i++)
        {
            var weSong = weSongData[i];
            var originId = weOriginIds[i];

            var parent = songs.FirstOrDefault(s => s.Id == originId);
            if (parent == null)
            {
                dynamic weOnly = new ExpandoObject();
                weOnly.Id = (long)originId;
                weOnly.Title = (string)weSong.title;
                weOnly.Artist = (string)weSong.artist;
                weOnly.Genre = (string)weSong.genre;
                weOnly.Version = weSong.version.ToString();
                weOnly.Beatmaps = Array.Empty<object>();
                songs.Add(parent = new ChunithmSong(weOnly));
            }

            var weChart = weSong.difficulties[0];
            long totalNotes = 0;
            if (weChart is IDictionary<string, object?> chartDict &&
                chartDict.TryGetValue("notes", out var notesObj) &&
                notesObj is IDictionary<string, object?> notesDict &&
                notesDict.TryGetValue("total", out var totalObj) &&
                totalObj is not null)
            {
                totalNotes = Convert.ToInt64(totalObj);
            }

            parent.AddDifficulty(
                level: (string)weChart.kanji,
                constant: (double)weChart.level_value,
                charter: (string)weChart.note_designer,
                diffName: ChunithmSong.LevelLabel[5],
                maxCombo: totalNotes,
                chartName: weSong.id.ToString(),
                bpm: weSong.bpm.ToString()
            );
        }

        foreach (var song in songs)
        {
            if (int.TryParse(song.Version, out var versionId) && versionMap.TryGetValue(versionId, out var versionName))
            {
                song.Version = versionName;
            }
        }

        return songs;
    }

    public override List<ChunithmSong> GetSongList()
    {
        return GetSharedSongList();
    }

    protected virtual Task<List<ChunithmSong>> GetSongListAsync() =>
        GetType() == typeof(LxnsDataFetcher) ? GetSharedSongListAsync() : Task.FromResult(GetSongList());

    /// <summary>
    ///     B30/N20：本人用本人 OAuth 票据，他人用 bot 的 dev token 查公开数据（落雪没有按账号名的接口）。
    /// </summary>
    public override async Task<ChunithmRating> GetRating(ResolvedPlayer player)
    {
        if (player.IsSelf)
        {
            var scores   = await GetScoresViaOAuth(player.Qq);
            var nickname = await GetNicknameViaOAuth(player.Qq);
            var songs    = await GetSongListAsync();
            return BuildRating(scores, nickname, await FetchLatestVersions(), songs);
        }

        return await FetchScores(player.Qq);
    }

    /// <summary>完整成绩：用该 QQ 自己的落雪 OAuth 票据读，dev token 的公共查询读不到全量。</summary>
    public override async Task<Dictionary<(long Id, int LevelIdx), ChunithmScore>> GetScores(ResolvedPlayer player)
    {
        return await GetScoresViaOAuth(player.Qq);
    }

    public override async Task<ChunithmBattleData> GetBattleData(ResolvedPlayer player, IReadOnlyCollection<long>? songIds = null)
    {
        var scores = await GetScoreRecordsViaOAuth(player.Qq, forBattle: true);
        var nickname = await GetNicknameViaOAuth(player.Qq);
        return new ChunithmBattleData(nickname,
            ChunithmVersusCatalog.NormalizeScores(scores, await GetSongListAsync()));
    }

    private async Task<Dictionary<(long Id, int LevelIdx), ChunithmScore>> GetScoresViaOAuth(long qq)
    {
        var records = await GetScoreRecordsViaOAuth(qq);
        var result = new Dictionary<(long Id, int LevelIdx), ChunithmScore>();
        foreach (var score in records) result[(score.Id, (int)score.LevelIndex)] = score;
        return result;
    }

    private async Task<IReadOnlyList<ChunithmScore>> GetScoreRecordsViaOAuth(long qq, bool forBattle = false)
    {
        using var response = await SendOAuthGetWithOneRetryAsync(qq, oauthToken =>
            "https://maimai.lxns.net/api/v0/user/chunithm/player/scores"
                .WithOAuthBearerToken(oauthToken.AccessToken)
                .AllowAnyHttpStatus()
                .GetAsync());

        await EnsureOAuthSuccessAsync(response);

        var jsonString = await response.GetStringAsync();
        using var doc = JsonDocument.Parse(jsonString);
        var root = doc.RootElement.TryGetProperty("data", out var data) ? data : doc.RootElement;

        // 可能嵌套在 "scores" 键内
        if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("scores", out var scArr))
            root = scArr;

        var lxnsSongs = forBattle ? new List<ChunithmSong>() : await GetSongListAsync();
        var lxnsSongById = lxnsSongs.ToDictionary(s => s.Id, s => s);
        var lxnsSongByTitle = lxnsSongs.DistinctBy(s => s.Title).ToDictionary(s => s.Title, s => s);

        var result = new List<ChunithmScore>();
        foreach (var s in root.EnumerateArray())
        {
            var lvlIdx = s.TryGetProperty("level_index", out var li) ? li.GetInt32() : -1;
            if (forBattle && lvlIdx < 0) throw new InvalidDataException("落雪完整成绩响应缺少有效难度，无法进行对战");
            if (lvlIdx < 0) continue;
            if (forBattle && (!s.TryGetProperty("score", out var battleScore) || !battleScore.TryGetInt32(out _)))
                throw new InvalidDataException("落雪完整成绩响应缺少整数 score，无法进行对战");

            var score = new ChunithmScore
            {
                Id = s.GetProperty("id").GetInt32(),
                Title = s.GetProperty("song_name").GetString() ?? "",
                LevelIndex = lvlIdx,
                Level = s.TryGetProperty("level", out var lv) ? lv.GetString() ?? "" : "",
                Achievement = s.TryGetProperty("score", out var ach) ? ach.GetInt32() : 0,
                Fc = s.TryGetProperty("full_combo", out var fc) ? fc.GetString() ?? "" : "",
                FullChain = s.TryGetProperty("full_chain", out var chain) ? chain.GetString() ?? "" : "",
                Constant = 0
            };
            if (forBattle && s.TryGetProperty("level_label", out var label))
                score.LevelLabel = label.GetString() ?? "";
            if (forBattle && s.TryGetProperty("clear", out var clear) && clear.ValueKind == JsonValueKind.String)
                score.Clear = clear.GetString();

            var song = forBattle ? null : FindMatchingSong(score, SongDb, lxnsSongById, lxnsSongByTitle);
            if (song != null)
            {
                score.Id = song.Id;
                if (lvlIdx >= 0 && lvlIdx < song.Constants.Count)
                    score.Constant = (decimal)song.Constants[lvlIdx];
            }

            result.Add(forBattle ? ChunithmBattleCompletion.FromLxns(score) : score);
        }

        return result;
    }

    private static async Task<LxnsToken> GetRequiredOAuthToken(long qq)
    {
        LxnsToken? token;
        try
        {
            token = await LxnsTokenStore.GetValidToken(qq);
        }
        catch (LxnsOAuthException e) when (e.IsPermanentTokenRejection)
        {
            throw new HttpRequestException(
                "[Lxns] OAuth 授权已失效，请重新使用 bind → 选择 lxns 完成授权",
                e,
                e.StatusCode);
        }
        catch (HttpRequestException e) when (e.StatusCode == HttpStatusCode.Unauthorized)
        {
            throw new HttpRequestException(
                "[Lxns] OAuth 授权已失效，请重新使用 bind → 选择 lxns 完成授权",
                e,
                e.StatusCode);
        }
        catch (HttpRequestException e)
        {
            throw new HttpRequestException(
                "[Lxns] 落雪服务暂不可用，请稍后再试",
                e,
                e.StatusCode);
        }
        catch (FlurlHttpException e)
        {
            throw new HttpRequestException(
                "[Lxns] 落雪服务暂不可用，请稍后再试",
                e,
                e.StatusCode is int code ? (HttpStatusCode)code : null);
        }

        return token ?? throw new HttpRequestException(NotBoundHint);
    }

    private static async Task<IFlurlResponse> SendOAuthGetWithOneRetryAsync(
        long qq,
        Func<LxnsToken, Task<IFlurlResponse>> send)
    {
        for (var attempt = 0; attempt < 2; attempt++)
        {
            var token = await GetRequiredOAuthToken(qq);
            var response = await send(token);
            if (response.StatusCode != (int)HttpStatusCode.Unauthorized) return response;

            LxnsTokenStore.RemoveToken(qq);
            if (attempt == 0)
            {
                Logger.Info(
                    "Lxns Chunithm OAuth request returned 401 for qq={0}; cleared cached access token and retrying once.",
                    LxnsTokenStore.MaskQq(qq));
                response.Dispose();
                continue;
            }

            return response;
        }

        throw new InvalidOperationException("Lxns OAuth retry loop exited unexpectedly");
    }

    private static async Task EnsureOAuthSuccessAsync(IFlurlResponse response)
    {
        if (response.StatusCode is >= 200 and < 300) return;

        var statusCode = (HttpStatusCode)response.StatusCode;
        if (response.StatusCode is 429 or >= 500)
        {
            throw new HttpRequestException(
                $"[Lxns OAuth] 落雪服务暂不可用（HTTP {response.StatusCode}）",
                null,
                statusCode);
        }

        var errorBody = await response.GetStringAsync();
        throw new HttpRequestException(
            $"[Lxns OAuth] {response.StatusCode}: {ReadErrorMessage(errorBody)}",
            null,
            statusCode);
    }

    /// <summary>
    ///     bind 时实测令牌是否可读：本地存有票据不代表服务端仍接受它（可能已被撤销），
    ///     只有玩家接口返回 2xx/404 才算授权有效；401 时丢票重拉一次，403 不清票直接返回 false。
    /// </summary>
    public override async Task<bool> TestOAuthToken(long qq)
    {
        for (var attempt = 0; attempt < 2; attempt++)
        {
            LxnsToken? token;
            try
            {
                token = await LxnsTokenStore.GetValidToken(qq);
            }
            catch (LxnsOAuthException e) when (e.IsPermanentTokenRejection)
            {
                return false;
            }
            catch (HttpRequestException e) when (e.StatusCode == HttpStatusCode.Unauthorized)
            {
                return false;
            }
            catch (HttpRequestException e)
            {
                throw new HttpRequestException("落雪服务器繁忙，请稍后再试", e, e.StatusCode);
            }
            catch (FlurlHttpException e)
            {
                throw new HttpRequestException(
                    "落雪服务器繁忙，请稍后再试",
                    e,
                    e.StatusCode is int code ? (HttpStatusCode)code : null);
            }

            if (token == null) return false;

            using var response = await "https://maimai.lxns.net/api/v0/user/chunithm/player"
                .WithOAuthBearerToken(token.AccessToken)
                .AllowAnyHttpStatus()
                .GetAsync();

            if (response.StatusCode == (int)HttpStatusCode.Unauthorized)
            {
                LxnsTokenStore.RemoveToken(qq);
                if (attempt == 0)
                {
                    Logger.Info(
                        "Lxns Chunithm TestOAuthToken returned 401 for qq={0}; cleared cached access token and retrying once.",
                        LxnsTokenStore.MaskQq(qq));
                }
                continue;
            }

            if (response.StatusCode == (int)HttpStatusCode.Forbidden) return false;
            if (response.StatusCode is 429 or >= 500)
                throw new HttpRequestException("落雪服务器繁忙，请稍后再试", null, (HttpStatusCode)response.StatusCode);
            if (response.StatusCode is 400)
                throw new HttpRequestException("落雪授权验证失败（HTTP 400）", null, HttpStatusCode.BadRequest);
            if (response.StatusCode is >= 400 and not 404)
                throw new HttpRequestException($"落雪授权验证失败（HTTP {response.StatusCode}）", null, (HttpStatusCode)response.StatusCode);

            // 2xx；404 表示授权有效，只是尚未在落雪绑定该游戏账号
            return true;
        }

        return false;
    }

    private async Task<string> GetNicknameViaOAuth(long qq)
    {
        using var response = await SendOAuthGetWithOneRetryAsync(qq, token =>
            "https://maimai.lxns.net/api/v0/user/chunithm/player"
                .WithOAuthBearerToken(token.AccessToken)
                .AllowAnyHttpStatus()
                .GetAsync());

        await EnsureOAuthSuccessAsync(response);

        using var doc = JsonDocument.Parse(await response.GetStringAsync());
        var root = doc.RootElement.TryGetProperty("data", out var data) ? data : doc.RootElement;
        return root.TryGetProperty("name", out var name) && name.ValueKind == JsonValueKind.String
            ? name.GetString() ?? ""
            : root.TryGetProperty("nickname", out var nickname) && nickname.ValueKind == JsonValueKind.String
                ? nickname.GetString() ?? ""
                : "";
    }

    private ChunithmRating BuildRating(Dictionary<(long Id, int LevelIdx), ChunithmScore> scores, string nickname, HashSet<string> newest) =>
        BuildRating(scores, nickname, newest, GetSongList());

    private static ChunithmRating BuildRating(
        Dictionary<(long Id, int LevelIdx), ChunithmScore> scores,
        string nickname,
        HashSet<string> newest,
        IReadOnlyList<ChunithmSong> songList)
    {
        var versionMap = songList.ToDictionary(x => x.Id, x => x.Version);
        var groups = scores.Values
            .Where(x => versionMap.ContainsKey(x.Id))
            .GroupBy(x => newest.Contains(NormalizeVersion(versionMap[x.Id])));

        return new ChunithmRating
        {
            DataSource = "Lxns",
            Username = nickname,
            Records = new Records
            {
                Best = groups.FirstOrDefault(x => !x.Key)?
                           .OrderByDescending(x => x.Rating).Take(30).ToArray() ?? [],
                Recent = groups.FirstOrDefault(x => x.Key)?
                             .OrderByDescending(x => x.Rating).Take(20).ToArray() ?? []
            }
        };
    }

    private static string ReadErrorMessage(string body)
    {
        if (string.IsNullOrWhiteSpace(body)) return "Unknown error";

        try
        {
            using var doc = JsonDocument.Parse(body);
            return doc.RootElement.ValueKind == JsonValueKind.Object
                   && doc.RootElement.TryGetProperty("message", out var message)
                   && message.ValueKind == JsonValueKind.String
                ? message.GetString() ?? "Unknown error"
                : "Unknown error";
        }
        catch
        {
            return "Unknown error";
        }
    }

    /// <summary>他人的公开 B30/N20：dev token 按 QQ 查，要求对方已注册落雪且公开成绩。</summary>
    private async Task<ChunithmRating> FetchScores(long qq)
    {
        var playerResponse = await $"{BaseUrl}/player/qq/{qq}"
            .WithHeader("Authorization", ConfigurationManager.Configuration.Lxns.DevToken)
            .AllowHttpStatus("400,401,403,404")
            .GetAsync();

        if (playerResponse.StatusCode is 400 or 401 or 403 or 404)
        {
            var body = await playerResponse.GetStringAsync();
            throw new HttpRequestException(ProberError.Lxns(playerResponse.StatusCode, body));
        }

        var playerJson = await playerResponse.GetStringAsync();
        using var playerDoc = JsonDocument.Parse(playerJson);
        var data = playerDoc.RootElement.GetProperty("data");
        var friendCode = data.GetProperty("friend_code").GetInt64().ToString();
        var playerName = data.GetProperty("name").GetString() ?? "";

        var response = await $"{BaseUrl}/player/{friendCode}/bests"
            .WithHeader("Authorization", ConfigurationManager.Configuration.Lxns.DevToken)
            .AllowHttpStatus("400,401,403,404")
            .GetAsync();

        if (response.StatusCode is 400 or 401 or 403 or 404)
        {
            var body = await response.GetStringAsync();
            throw new HttpRequestException(ProberError.Lxns(response.StatusCode, body));
        }

        var jsonString = await response.GetStringAsync();
        using var doc = JsonDocument.Parse(jsonString);
        var root = doc.RootElement;

        var responseData = root.TryGetProperty("data", out var dataElement) ? dataElement : root;

        // 获取 Lxns 的歌曲列表用于匹配
        var lxnsSongs = await GetSongListAsync();
        var lxnsSongById = lxnsSongs.ToDictionary(s => s.Id, s => s);
        var lxnsSongByTitle = lxnsSongs.DistinctBy(s => s.Title).ToDictionary(s => s.Title, s => s);

        var bestScores = responseData.TryGetProperty("bests", out var bests)
            ? ParseScores(bests, SongDb, lxnsSongById, lxnsSongByTitle)
            : [];
        var recentScores = responseData.TryGetProperty("new_bests", out var newBests)
            ? ParseScores(newBests, SongDb, lxnsSongById, lxnsSongByTitle)
            : [];

        return new ChunithmRating
        {
            DataSource = "Lxns",
            Username = playerName,
            Records = new Records
            {
                Best = bestScores.OrderByDescending(x => x.Rating).Take(30).ToArray(),
                Recent = recentScores.OrderByDescending(x => x.Rating).Take(20).ToArray()
            }
        };
    }

    private static List<ChunithmScore> ParseScores(JsonElement scoresElement, SongDb<ChunithmSong> songDb, Dictionary<long, ChunithmSong> lxnsSongById, Dictionary<string, ChunithmSong> lxnsSongByTitle)
    {
        var scores = new List<ChunithmScore>();
        foreach (var s in scoresElement.EnumerateArray())
        {
            var score = new ChunithmScore
            {
                Id = s.GetProperty("id").GetInt32(),
                Title = s.GetProperty("song_name").GetString() ?? "",
                LevelIndex = s.GetProperty("level_index").GetInt32(),
                Level = s.GetProperty("level").GetString() ?? "",
                Achievement = s.GetProperty("score").GetInt32(),
                Fc = s.TryGetProperty("full_combo", out var fc) ? fc.GetString() ?? "" : "",
                Constant = 0
            };

            // 匹配歌曲
            var song = FindMatchingSong(score, songDb, lxnsSongById, lxnsSongByTitle);

            if (song != null)
            {
                score.Id = song.Id;
                var levelIdx = (int)score.LevelIndex;
                if (levelIdx >= 0 && levelIdx < song.Constants.Count)
                {
                    score.Constant = (decimal)song.Constants[levelIdx];
                }
            }

            // 不管有没有匹配到歌曲都添加（避免数据消失）
            scores.Add(score);
        }
        return scores;
    }

    private static ChunithmSong? FindMatchingSong(ChunithmScore score, SongDb<ChunithmSong> songDb, Dictionary<long, ChunithmSong> lxnsSongById, Dictionary<string, ChunithmSong> lxnsSongByTitle)
    {
        // 从 Lxns 歌曲列表按 ID 查找
        if (lxnsSongById.TryGetValue(score.Id, out var song))
        {
            return song;
        }

        // 从 Lxns 歌曲列表按标题查找
        if (lxnsSongByTitle.TryGetValue(score.Title, out song))
        {
            return song;
        }

        // 从本地 SongDb 按 ID 查找
        if (songDb.SongIndexer.TryGetValue(score.Id, out song))
        {
            return song;
        }

        // 从本地 SongDb 按标题查找
        song = songDb.SongList.FirstOrDefault(x => x.Title.Equals(score.Title, StringComparison.OrdinalIgnoreCase));
        if (song != null)
        {
            return song;
        }

        return null;
    }

    public void Reset()
    {
        Volatile.Write(ref _songList, null);
        ResetLatestVersionsCache();
    }
}
