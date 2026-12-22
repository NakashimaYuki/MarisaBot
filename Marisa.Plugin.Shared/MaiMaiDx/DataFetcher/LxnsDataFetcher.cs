using System.Net;
using System.Text.Json;
using Flurl.Http;
using Marisa.Configuration;
using Marisa.Plugin.Shared.Lxns;
using Marisa.Plugin.Shared.Util.SongDb;
using NLog;

namespace Marisa.Plugin.Shared.MaiMaiDx.DataFetcher;

public class LxnsDataFetcher(SongDb<MaiMaiSong> songDb) : DataFetcher(songDb)
{
    private static readonly Logger Logger = LogManager.GetCurrentClassLogger();
    private const string BaseUrl = "https://maimai.lxns.net/api/v0/maimai";

    /// <summary>没有可用 OAuth 授权时的提示。vs 的本地预检也用这句，保证预检与取数失败时口径一致。</summary>
    public const string NotBoundHint = "未绑定落雪查分器，请先发送「mai bind 落雪」完成 OAuth 授权后再试";

    /// <summary>
    ///     B50：本人用本人 OAuth 票据，他人用 bot 的 dev token 查公开数据（落雪没有按账号名的接口）。
    /// </summary>
    public override async Task<DxRating> GetRating(ResolvedPlayer player)
    {
        if (player.IsSelf)
        {
            var scores   = await GetScoresViaOAuth(player.Qq);
            var nickname = await GetNicknameViaOAuth(player.Qq);
            return BuildRating(scores, nickname);
        }

        return await FetchScores(player.Qq);
    }

    /// <summary>
    ///     完整成绩：用该 QQ 自己的落雪 OAuth 票据读，不走 bot 的 dev token 公共查询——
    ///     后者要求对方公开成绩、QQ 已关联落雪，会让同一对玩家两个方向的可用性不一致。
    /// </summary>
    public override async Task<(string? Nickname, Dictionary<(long Id, int LevelIdx), SongScore> Scores)>
        GetScores(ResolvedPlayer player)
    {
        var scores   = await GetScoresViaOAuth(player.Qq);
        var nickname = await GetNicknameViaOAuth(player.Qq);

        return (nickname, scores);
    }

    private async Task<Dictionary<(long Id, int LevelIdx), SongScore>> GetScoresViaOAuth(long qq)
    {
        using var response = await SendOAuthGetWithOneRetryAsync(qq, oauthToken =>
            "https://maimai.lxns.net/api/v0/user/maimai/player/scores"
                .WithOAuthBearerToken(oauthToken.AccessToken)
                .AllowAnyHttpStatus()
                .GetAsync());

        await EnsureOAuthSuccessAsync(response);

        var jsonString = await response.GetStringAsync();
        using var doc = ParseJsonOrThrow(jsonString, (HttpStatusCode)response.StatusCode, isOAuth: true);
        var root = doc.RootElement.TryGetProperty("data", out var data) ? data : doc.RootElement;

        if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("scores", out var scArr))
            root = scArr;

        if (root.ValueKind != JsonValueKind.Array)
        {
            throw new ProberFailureException(
                ProberSource.Lxns,
                ProberFailureKind.InvalidResponse,
                "[Lxns OAuth] 落雪返回了异常成绩结构，请稍后重试",
                (HttpStatusCode)response.StatusCode,
                isOAuth: true);
        }

        var result = new Dictionary<(long Id, int LevelIdx), SongScore>();
        foreach (var s in root.EnumerateArray())
        {
            var lvlIdx = s.TryGetProperty("level_index", out var li) ? li.GetInt32() : -1;
            if (lvlIdx < 0) continue;

            var rawId = s.GetProperty("id").GetInt32();
            var type = s.TryGetProperty("type", out var tp) ? tp.GetString() ?? "standard" : "standard";
            var songId = type == "dx" ? int.Parse("1" + rawId.ToString().PadLeft(4, '0')) : rawId;

            var score = new SongScore
            {
                Id = songId,
                Title = s.TryGetProperty("song_name", out var sn) ? sn.GetString() ?? "" : "",
                LevelIdx = lvlIdx,
                Level = s.TryGetProperty("level", out var lv) ? lv.GetString() ?? "" : "",
                Achievement = s.TryGetProperty("achievements", out var ach) ? ach.GetDouble() : 0,
                DxScore = s.TryGetProperty("dx_score", out var dx) ? dx.GetInt32() : 0,
                Fc = s.TryGetProperty("fc", out var fc) ? fc.GetString() ?? "" : "",
                Fs = s.TryGetProperty("fs", out var fs) ? fs.GetString() ?? "" : "",
                Type = type == "standard" ? "SD" : "DX",
                Constant = 0
            };

            if (SongDb.SongIndexer.TryGetValue(score.Id, out var song) &&
                score.LevelIdx >= 0 && score.LevelIdx < song.Constants.Count)
            {
                score.Constant = song.Constants[score.LevelIdx];
            }

            result[(songId, lvlIdx)] = score;
        }

        return result;
    }

    /// <summary>
    ///     本人和他人一样：用对方自己的 OAuth 票据读完整成绩再筛这一首。昵称也一并拿到，
    ///     不走 dev token 的公共单曲接口——那条路要求对方公开成绩、QQ 已关联落雪。
    /// </summary>
    public override async Task<(string? Nickname, Dictionary<int, SongScore> Scores)> GetSongScore(ResolvedPlayer player, MaiMaiSong song)
    {
        var oauthScores = await GetScoresViaOAuth(player.Qq);
        var nickname    = await GetNicknameViaOAuth(player.Qq);

        return (nickname, oauthScores
            .Where(x => x.Key.Id == song.Id)
            .ToDictionary(x => x.Key.LevelIdx, x => x.Value));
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
            throw new ProberFailureException(
                ProberSource.Lxns,
                ProberFailureKind.AuthExpired,
                "[Lxns] OAuth 授权已失效，请重新发送「mai bind 落雪」完成授权",
                e.StatusCode,
                isOAuth: true,
                innerException: e);
        }
        catch (HttpRequestException e) when (e.StatusCode == HttpStatusCode.Unauthorized)
        {
            throw new ProberFailureException(
                ProberSource.Lxns,
                ProberFailureKind.AuthExpired,
                "[Lxns] OAuth 授权已失效，请重新发送「mai bind 落雪」完成授权",
                e.StatusCode,
                isOAuth: true,
                innerException: e);
        }
        catch (HttpRequestException e)
        {
            var kind = e.StatusCode == HttpStatusCode.TooManyRequests
                ? ProberFailureKind.RateLimited
                : ProberFailureKind.ServiceUnavailable;
            throw new ProberFailureException(
                ProberSource.Lxns,
                kind,
                "[Lxns] 落雪服务暂不可用，请稍后再试",
                e.StatusCode,
                isOAuth: true,
                innerException: e);
        }
        catch (FlurlHttpException e)
        {
            var code = e.StatusCode is int status ? (HttpStatusCode)status : (HttpStatusCode?)null;
            var kind = e is FlurlHttpTimeoutException
                ? ProberFailureKind.Timeout
                : code == HttpStatusCode.TooManyRequests
                    ? ProberFailureKind.RateLimited
                    : ProberFailureKind.ServiceUnavailable;
            throw new ProberFailureException(
                ProberSource.Lxns,
                kind,
                "[Lxns] 落雪服务暂不可用，请稍后再试",
                code,
                isOAuth: true,
                innerException: e);
        }

        return token ?? throw new ProberFailureException(
            ProberSource.Lxns,
            ProberFailureKind.NotBound,
            NotBoundHint,
            isOAuth: true);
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
                    "Lxns MaiMai OAuth request returned 401 for qq={0}; cleared cached access token and retrying once.",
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
            throw new ProberFailureException(
                ProberSource.Lxns,
                response.StatusCode == 429 ? ProberFailureKind.RateLimited : ProberFailureKind.ServiceUnavailable,
                $"[Lxns OAuth] 落雪服务暂不可用（HTTP {response.StatusCode}）",
                statusCode,
                isOAuth: true);
        }

        var errorBody = await response.GetStringAsync();
        var detail = ReadErrorMessage(errorBody);
        var kind = response.StatusCode switch
        {
            400 => ProberFailureKind.BadRequest,
            401 => ProberFailureKind.AuthExpired,
            403 => ProberFailureKind.ForbiddenOrPrivate,
            404 => ProberFailureKind.NotFound,
            _   => ProberFailureKind.Unknown
        };
        throw new ProberFailureException(
            ProberSource.Lxns,
            kind,
            $"[Lxns OAuth] {response.StatusCode}: {detail}",
            statusCode,
            isOAuth: true,
            rawDetail: detail);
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
                throw new ProberFailureException(
                    ProberSource.Lxns,
                    e.StatusCode == HttpStatusCode.TooManyRequests ? ProberFailureKind.RateLimited : ProberFailureKind.ServiceUnavailable,
                    "落雪服务器繁忙，请稍后再试",
                    e.StatusCode,
                    isOAuth: true,
                    innerException: e);
            }
            catch (FlurlHttpException e)
            {
                var code = e.StatusCode is int status ? (HttpStatusCode)status : (HttpStatusCode?)null;
                throw new ProberFailureException(
                    ProberSource.Lxns,
                    e is FlurlHttpTimeoutException ? ProberFailureKind.Timeout : ProberFailureKind.ServiceUnavailable,
                    "落雪服务器繁忙，请稍后再试",
                    code,
                    isOAuth: true,
                    innerException: e);
            }

            if (token == null) return false;

            using var response = await "https://maimai.lxns.net/api/v0/user/maimai/player"
                .WithOAuthBearerToken(token.AccessToken)
                .AllowAnyHttpStatus()
                .GetAsync();

            if (response.StatusCode == (int)HttpStatusCode.Unauthorized)
            {
                LxnsTokenStore.RemoveToken(qq);
                if (attempt == 0)
                {
                    Logger.Info(
                        "Lxns MaiMai TestOAuthToken returned 401 for qq={0}; cleared cached access token and retrying once.",
                        LxnsTokenStore.MaskQq(qq));
                }
                continue;
            }

            if (response.StatusCode == (int)HttpStatusCode.Forbidden) return false;
            if (response.StatusCode is 429 or >= 500)
                throw new ProberFailureException(
                    ProberSource.Lxns,
                    response.StatusCode == 429 ? ProberFailureKind.RateLimited : ProberFailureKind.ServiceUnavailable,
                    "落雪服务器繁忙，请稍后再试",
                    (HttpStatusCode)response.StatusCode,
                    isOAuth: true);
            if (response.StatusCode is 400)
                throw new ProberFailureException(
                    ProberSource.Lxns,
                    ProberFailureKind.BadRequest,
                    "落雪授权验证失败（HTTP 400）",
                    HttpStatusCode.BadRequest,
                    isOAuth: true);
            if (response.StatusCode is >= 400 and not 404)
                throw new ProberFailureException(
                    ProberSource.Lxns,
                    ProberFailureKind.Unknown,
                    $"落雪授权验证失败（HTTP {response.StatusCode}）",
                    (HttpStatusCode)response.StatusCode,
                    isOAuth: true);

            // 2xx；404 表示授权有效，只是尚未在落雪绑定该游戏账号
            return true;
        }

        return false;
    }

    private async Task<string> GetNicknameViaOAuth(long qq)
    {
        using var response = await SendOAuthGetWithOneRetryAsync(qq, token =>
            "https://maimai.lxns.net/api/v0/user/maimai/player"
                .WithOAuthBearerToken(token.AccessToken)
                .AllowAnyHttpStatus()
                .GetAsync());

        await EnsureOAuthSuccessAsync(response);

        using var doc = ParseJsonOrThrow(await response.GetStringAsync(), (HttpStatusCode)response.StatusCode, isOAuth: true);
        var root = doc.RootElement.TryGetProperty("data", out var data) ? data : doc.RootElement;
        return root.TryGetProperty("name", out var name) && name.ValueKind == JsonValueKind.String
            ? name.GetString() ?? ""
            : root.TryGetProperty("nickname", out var nickname) && nickname.ValueKind == JsonValueKind.String
                ? nickname.GetString() ?? ""
                : "";
    }

    private DxRating BuildRating(Dictionary<(long Id, int LevelIdx), SongScore> scores, string nickname)
    {
        var groups = scores.Values
            .Where(x => x.Id <= 100000 && SongDb.SongIndexer.ContainsKey(x.Id))
            .GroupBy(x => SongDb.SongIndexer[x.Id].Info.IsNew)
            .ToList();

        return new DxRating
        {
            Nickname = nickname,
            OldScores = TopScores(groups.FirstOrDefault(x => !x.Key), DivingFishDataFetcher.OldScoreLimit),
            NewScores = TopScores(groups.FirstOrDefault(x => x.Key), DivingFishDataFetcher.NewScoreLimit)
        };

        static List<SongScore> TopScores(IEnumerable<SongScore>? source, int limit) => source?
            .OrderByDescending(x => x.Rating)
            .ThenByDescending(x => x.Id)
            .Take(limit)
            .ToList() ?? [];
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

    private async Task<DxRating> FetchScores(long qq)
    {
        var playerResponse = await $"{BaseUrl}/player/qq/{qq}"
            .WithHeader("Authorization", ConfigurationManager.Configuration.Lxns.DevToken)
            .AllowAnyHttpStatus()
            .GetAsync();

        if (playerResponse.StatusCode >= 400)
        {
            var body = await playerResponse.GetStringAsync();
            throw BuildPublicFailure(playerResponse.StatusCode, body);
        }

        var playerJson = await playerResponse.GetStringAsync();
        using var playerDoc = ParseJsonOrThrow(playerJson, (HttpStatusCode)playerResponse.StatusCode, isOAuth: false);
        if (!playerDoc.RootElement.TryGetProperty("data", out var data) ||
            data.ValueKind != JsonValueKind.Object ||
            !data.TryGetProperty("friend_code", out var friendCodeEl) ||
            !friendCodeEl.TryGetInt64(out var friendCodeNum))
        {
            throw new ProberFailureException(
                ProberSource.Lxns,
                ProberFailureKind.InvalidResponse,
                "[Lxns] 落雪返回的玩家数据结构异常，请稍后重试",
                (HttpStatusCode)playerResponse.StatusCode,
                isOAuth: false);
        }

        var friendCode = friendCodeNum.ToString();
        var playerName = data.TryGetProperty("name", out var nameEl) && nameEl.ValueKind == JsonValueKind.String
            ? nameEl.GetString() ?? ""
            : "";

        var response = await $"{BaseUrl}/player/{friendCode}/bests"
            .WithHeader("Authorization", ConfigurationManager.Configuration.Lxns.DevToken)
            .AllowAnyHttpStatus()
            .GetAsync();

        if (response.StatusCode >= 400)
        {
            var body = await response.GetStringAsync();
            throw BuildPublicFailure(response.StatusCode, body);
        }

        var jsonString = await response.GetStringAsync();
        using var doc = ParseJsonOrThrow(jsonString, (HttpStatusCode)response.StatusCode, isOAuth: false);
        var root = doc.RootElement;

        var responseData = root.TryGetProperty("data", out var dataElement) ? dataElement : root;

        var standardScores = responseData.TryGetProperty("standard", out var standard) && standard.ValueKind == JsonValueKind.Array
            ? ParseScores(standard, SongDb)
                .OrderByDescending(x => x.Rating)
                .ThenByDescending(x => x.Id)
                .ToList()
            : new List<SongScore>();
        var dxScores = responseData.TryGetProperty("dx", out var dx) && dx.ValueKind == JsonValueKind.Array
            ? ParseScores(dx, SongDb)
                .OrderByDescending(x => x.Rating)
                .ThenByDescending(x => x.Id)
                .ToList()
            : new List<SongScore>();

        return new DxRating
        {
            Nickname = playerName,
            OldScores = standardScores,
            NewScores = dxScores
        };
    }

    private static ProberFailureException BuildPublicFailure(int statusCode, string body)
    {
        var message = ProberError.Lxns(statusCode, body);
        var kind = statusCode switch
        {
            400    => ProberFailureKind.BadRequest,
            401    => ProberFailureKind.DevTokenInvalid,
            403    => ProberFailureKind.ForbiddenOrPrivate,
            404    => ProberFailureKind.NotFound,
            429    => ProberFailureKind.RateLimited,
            >= 500 => ProberFailureKind.ServiceUnavailable,
            _      => ProberFailureKind.Unknown
        };
        return new ProberFailureException(
            ProberSource.Lxns,
            kind,
            message,
            (HttpStatusCode)statusCode,
            isOAuth: false,
            rawDetail: ReadErrorMessage(body));
    }

    private static JsonDocument ParseJsonOrThrow(string body, HttpStatusCode statusCode, bool isOAuth)
    {
        try
        {
            return JsonDocument.Parse(body);
        }
        catch (JsonException e)
        {
            throw new ProberFailureException(
                ProberSource.Lxns,
                ProberFailureKind.InvalidResponse,
                "[Lxns] 落雪返回了非 JSON 响应，请稍后重试",
                statusCode,
                isOAuth: isOAuth,
                innerException: e);
        }
    }

    private static List<SongScore> ParseScores(JsonElement scoresElement, SongDb<MaiMaiSong> songDb)
    {
        var scores = new List<SongScore>();
        foreach (var s in scoresElement.EnumerateArray())
        {
            var rawId = s.GetProperty("id").GetInt32();
            var type = s.GetProperty("type").GetString();

            int songId = rawId;
            if (type == "dx")
            {
                songId = int.Parse("1" + rawId.ToString().PadLeft(4, '0'));
            }

            var score = new SongScore
            {
                Id = songId,
                Title = s.GetProperty("song_name").GetString() ?? "",
                LevelIdx = s.GetProperty("level_index").GetInt32(),
                Level = s.GetProperty("level").GetString() ?? "",
                Achievement = s.GetProperty("achievements").GetDouble(),
                DxScore = s.TryGetProperty("dx_score", out var dx) ? dx.GetInt32() : 0,
                Fc = s.TryGetProperty("fc", out var fc) ? fc.GetString() ?? "" : "",
                Fs = s.TryGetProperty("fs", out var fs) ? fs.GetString() ?? "" : "",
                Type = type == "standard" ? "SD" : "DX",
                Constant = 0
            };

            // 匹配歌曲并设置 Constant 值
            if (songDb.SongIndexer.TryGetValue(score.Id, out var song) && 
                score.LevelIdx >= 0 && score.LevelIdx < song.Constants.Count)
            {
                score.Constant = song.Constants[score.LevelIdx];
            }

            scores.Add(score);
        }
        return scores;
    }
}
