using System.Globalization;
using System.IO.Compression;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using Flurl.Http;
using Marisa.Plugin.Shared.Util;
using Marisa.Plugin.Shared.Util.SongDb;

namespace Marisa.Plugin.Shared.Chunithm.DataFetcher;

public class AllNetBasedNetDataFetcher(SongDb<ChunithmSong> songDb, string shortname, string host, string keyChipId, string accessCode) : DataFetcher(songDb)
{
    private string? _serverUri;
    private string Host { get; } = host;
    private string KeyChipId { get; } = keyChipId;
    private string ServerUri => _serverUri ??= GetServerUri(KeyChipId).Result;

    // 目标身份由构造时的 accessCode 决定（插件按查询目标的绑定建 fetcher），这里不再看 ResolvedPlayer
    public override async Task<ChunithmRating> GetRating(ResolvedPlayer player)
    {
        var aimeId = GetAimeId();
        var scores = await GetScores(aimeId);

        var songList = GetSongList();
        var versionMap = songList.ToDictionary(s => s.Id, s => s.Version);
        var newest = await ResolveNewestVersionsAsync(songList);

        var div = scores.Values
            .GroupBy(x => newest.Contains(NormalizeVersion(versionMap.GetValueOrDefault(x.Id, ""))))
            .ToList();

        var userData = await (await $"{ServerUri}ChuniServlet/GetUserDataApi".PostJsonAsync(new
        {
            userId = $"{aimeId}"
        })).GetJsonAsync();

        return new ChunithmRating
        {
            Username   = (string)userData.userData.userName,
            DataSource = shortname,
            Records = new Records
            {
                Best = div.FirstOrDefault(x => !x.Key)?.OrderByDescending(x => x.Rating).Take(30).ToArray() ?? [],
                Recent = div.FirstOrDefault(x => x.Key)?.OrderByDescending(x => x.Rating).Take(20).ToArray() ?? []
            }
        };
    }

    public override async Task<Dictionary<(long Id, int LevelIdx), ChunithmScore>> GetScores(ResolvedPlayer player)
    {
        var aimeId = GetAimeId();
        return await GetScores(aimeId);
    }

    public bool Test(string accessCode)
    {
        return AccessCodeToAimeId(accessCode, KeyChipId) > 0;
    }

    private async Task<Dictionary<(long Id, int LevelIdx), ChunithmScore>> GetScores(int aimeId)
    {
        var musicRep = await $"{ServerUri}ChuniServlet/GetUserMusicApi".PostJsonAsync(new
        {
            userId    = $"{aimeId}",
            maxCount  = "2147483647",
            nextIndex = "0"
        });

        var musicData = await musicRep.GetJsonAsync();

        var res = new List<MusicData>();

        foreach (var list in musicData.userMusicList)
        {
            foreach (var data in list.userMusicDetailList)
            {
                res.Add(new MusicData(
                    int.Parse(data.musicId),
                    int.Parse(data.level),
                    int.Parse(data.scoreMax),
                    bool.Parse(data.isFullCombo),
                    bool.Parse(data.isAllJustice),
                    int.Parse(data.fullChain))
                );
            }
        }

        var ret = new Dictionary<(long Id, int LevelIndex), ChunithmScore>();

        foreach (var data in res)
        {
            var exist = SongDb.SongIndexer.TryGetValue(data.Id, out var song);

            if (!exist || song == null) continue;
            if (data.Index < 0 || data.Index >= song.Levels.Count) continue;

            ret[(data.Id, data.Index)] = BuildScore(song, data.Index, data.Score, data.Fc, data.Aj, data.FullChain);
        }

        return ret;
    }

    public static ChunithmScore BuildScore(
        ChunithmSong song,
        int levelIndex,
        int score,
        bool isFullCombo,
        bool isAllJustice,
        int fullChain)
    {
        var fc = score >= ChunithmScore.AchievementMax
            ? "alljusticecritical"
            : isAllJustice
                ? "alljustice"
                : isFullCombo
                    ? "fullcombo"
                    : "";

        var chain = fullChain switch
        {
            >= 2 => "fullchain2",
            1    => "fullchain",
            _    => ""
        };

        return new ChunithmScore
        {
            Id          = song.Id,
            Achievement = score,
            Fc          = fc,
            FullChain   = chain,
            Level       = song.Levels[levelIndex],
            LevelIndex  = levelIndex,
            LevelLabel  = song.DiffNames[levelIndex],
            Title       = song.Title,
            Constant    = (decimal)song.Constants[levelIndex]
        };
    }

    public static async Task<HashSet<string>> ResolveNewestVersionsAsync(IReadOnlyList<ChunithmSong> songList)
    {
        try
        {
            var official = await FetchLatestVersions();
            if (official.Count > 0) return official;
        }
        catch
        {
            // 版本接口不可用时，只从区服曲库或其快照推断。
        }

        return ResolveNewestVersionsFallback(songList);
    }

    public static HashSet<string> ResolveNewestVersionsFallback(IEnumerable<ChunithmSong> songList)
    {
        // 本地谱面只证明资源存在。没有区服信息时保留空的新曲池。
        var ordered = VersionOrderHelper.BuildVersionList(songList.Where(s => !s.IsLocalResource), s => s.Version, s => s.Id);
        if (ordered.Length == 0) return new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        return new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            NormalizeVersion(ordered[^1])
        };
    }

    private record MusicData(int Id, int Index, int Score, bool Fc, bool Aj, int FullChain);

    private record RecentData(int Id, int Index, int Score);

    #region Helper

    private int GetAimeId()
    {
        var aimeId = AccessCodeToAimeId(accessCode, KeyChipId);

        if (aimeId < 0) throw new InvalidDataException("该卡尚未在该服务器注册");

        return aimeId;
    }

    private async Task<string> GetServerUri(string keyChipId)
    {
        var data = $"game_id=SDHD&ver=2.20&serial={keyChipId}";

        byte[] compressedData;

        // 将字符串转换为字节数组
        var originalBytes = Encoding.UTF8.GetBytes(data);

        using (var compressedStream = new MemoryStream())
        {
            await using (var zLibStream = new ZLibStream(compressedStream, CompressionMode.Compress))
            {
                zLibStream.Write(originalBytes, 0, originalBytes.Length);
            }

            compressedData = compressedStream.ToArray();
        }

        var postData = Convert.ToBase64String(compressedData);

        var resp     = await $"http://{Host}/sys/servlet/PowerOn".PostStringAsync(postData);
        var respData = await resp.GetStringAsync();

        try
        {
            return respData.Split('&').First(x => x.StartsWith("uri")).Split('=', 2)[1];
        }
        catch (Exception)
        {
            throw new InvalidDataException("机台PowerOn请求失败，目标服务器可能宕机");
        }
    }

    private int AccessCodeToAimeId(string accessCode, string keyChipId)
    {
        var bytes    = GenerateRequestBytes(accessCode, keyChipId);
        var outBytes = new byte[48];

        var ip = Dns.GetHostAddresses(new Uri(ServerUri).Host)[0];
        using (var client = new TcpClient())
        {
            client.Connect(ip, 22345);
            using (var stream = client.GetStream())
            {
                client.Client.NoDelay = true;
                stream.Write(bytes, 0, bytes.Length);

                _ = client.GetStream().Read(outBytes, 0, outBytes.Length);

                client.GetStream().Close();
                client.Close();
            }
        }

        return DecryptResponse(outBytes);
    }

    private static byte[] GenerateRequestBytes(string accessCode, string keyChipId)
    {
        accessCode = accessCode.Replace("-", "");

        if (accessCode.Length != 20) throw new InvalidDataException("Access code length must be 20");

        var aes = Aes.Create();

        aes.Key     = AsciiToBytes(Key);
        aes.IV      = new byte[16];
        aes.Mode    = CipherMode.ECB;
        aes.Padding = PaddingMode.None;

        // keyChipId to hex
        var kc = ToHex(AsciiToBytes(keyChipId.Replace("-", ""))).PadLeft(30, '0');

        var request = HexToBytes($"3ea1ab150f003000000153444844000005{kc}{accessCode}000000000000");

        var encryptedBytes = new byte[48];
        aes.CreateEncryptor().TransformBlock(request, 0, request.Length, encryptedBytes, 0);

        return encryptedBytes;
    }

    private static int DecryptResponse(byte[] bytes)
    {
        var aes = Aes.Create();

        aes.Key     = AsciiToBytes(Key);
        aes.IV      = new byte[16];
        aes.Mode    = CipherMode.ECB;
        aes.Padding = PaddingMode.None;

        var decryptedBytes = new byte[bytes.Length];

        aes.CreateDecryptor().TransformBlock(bytes, 0, bytes.Length, decryptedBytes, 0);

        var idHex = ToHex(decryptedBytes[32..45].Reverse().ToArray());

        return int.TryParse(idHex, NumberStyles.HexNumber, null, out var id) ? id : -1;
    }

    private static string ToHex(IEnumerable<byte> bytes)
    {
        return bytes.Select(b => b.ToString("X2")).Aggregate((x, y) => x + y);
    }

    private static byte[] AsciiToBytes(string str)
    {
        var bytes = new byte[str.Length];

        for (var i = 0; i < str.Length; i++)
        {
            bytes[i] = (byte)str[i];
        }

        return bytes;
    }

    private static byte[] HexToBytes(string hex)
    {
        var bytes = new byte[hex.Length / 2];

        for (var i = 0; i < hex.Length; i += 2)
        {
            bytes[i / 2] = byte.Parse(hex.Substring(i, 2), NumberStyles.HexNumber);
        }

        return bytes;
    }

    private const string Key = "Copyright(C)SEGA";

    #endregion
}
