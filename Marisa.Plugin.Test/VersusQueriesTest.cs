using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Marisa.BotDriver.DI.Message;
using Marisa.BotDriver.Entity.Message;
using Marisa.BotDriver.Entity.MessageData;
using Marisa.BotDriver.Entity.MessageSender;
using Marisa.Plugin.Shared.MaiMaiDx;
using Marisa.Plugin.Shared.Util.SongDb;
using Marisa.Plugin.Shared.Versus;
using NUnit.Framework;
using SixLabors.ImageSharp;

namespace Marisa.Plugin.Test;

[TestFixture]
public class VersusQueriesTest
{
    [TestCase("BASIC", 1)]
    [TestCase("白金ディスコ", 2)]
    public void CompleteSongTitleWinsBeforeDifficultySyntax(string input, long songId)
    {
        var songs = Songs("BASIC", "白金ディスコ");
        var result = VersusQueries.ResolveSongQuery(songs, input,
            _ => throw new AssertionException("完整歌名不应进入难度解析"),
            _ => throw new AssertionException("完整歌名不应剥离难度前后缀"));

        Assert.Multiple(() =>
        {
            Assert.That(result.Songs.Select(song => song.Id), Is.EqualTo(new[] { songId }));
            Assert.That(result.LevelIndex, Is.EqualTo(3));
            Assert.That(result.Random, Is.False);
        });
    }

    [TestCase("BSC", 0)]
    [TestCase("adv", 1)]
    [TestCase("EXP", 2)]
    [TestCase("MST", 3)]
    [TestCase("ReMAS", 4)]
    public void DifficultyAbbreviationsSelectRandomAtTheirActualLevel(string input, int level)
    {
        var result = Resolve(Songs("Night"), input);
        Assert.Multiple(() =>
        {
            Assert.That(result.Songs, Is.Empty);
            Assert.That(result.LevelIndex, Is.EqualTo(level));
            Assert.That(result.Random, Is.True);
        });
    }

    [Test]
    public void ExactSongAfterAffixWinsBeforeWholeQueryFuzzyMatch()
    {
        var songs = Songs("Night", "EXPERT Night Remix");
        Assert.That(songs.SearchSong("EXPERT Night".AsMemory()).Select(song => song.Id), Is.EqualTo(new[] { 2L }));

        var result = Resolve(songs, "EXPERT Night");
        Assert.Multiple(() =>
        {
            Assert.That(result.Songs.Select(song => song.Id), Is.EqualTo(new[] { 1L }));
            Assert.That(result.LevelIndex, Is.EqualTo(2));
            Assert.That(result.Random, Is.False);
        });
    }

    [Test]
    public void WholeQueryFuzzyMatchWinsBeforeStrippedQueryFuzzyMatch()
    {
        var songs = Songs("白fragment poem", "fragment shadow");
        Assert.That(songs.SearchSong("fragment".AsMemory()), Has.Count.EqualTo(2));

        var result = Resolve(songs, "白fragment");
        Assert.Multiple(() =>
        {
            Assert.That(result.Songs.Select(song => song.Id), Is.EqualTo(new[] { 1L }));
            Assert.That(result.LevelIndex, Is.EqualTo(3));
            Assert.That(result.Random, Is.False);
        });
    }

    [Test]
    public void StrippedFuzzyMatchKeepsDifficultyWhenWholeQueryHasNoMatch()
    {
        var songs = Songs("fragment shadow");
        Assert.That(songs.SearchSong("白shadow".AsMemory()), Is.Empty);

        var result = Resolve(songs, "白shadow");
        Assert.That(result.Songs.Select(song => song.Id), Is.EqualTo(new[] { 1L }));
        Assert.That(result.LevelIndex, Is.EqualTo(4));
    }

    [Test]
    public void BlankQueryAndMissingSongStayDistinct()
    {
        var songs = Songs("Night");
        Assert.That(songs.SearchSong("".AsMemory()), Has.Count.EqualTo(1));
        var blank = Resolve(songs, " \t　");
        var missing = Resolve(songs, "unknown-song");

        Assert.Multiple(() =>
        {
            Assert.That(blank.Songs, Is.Empty);
            Assert.That(blank.LevelIndex, Is.EqualTo(3));
            Assert.That(blank.Random, Is.True);
            Assert.That(missing.Songs, Is.Empty);
            Assert.That(missing.LevelIndex, Is.EqualTo(3));
            Assert.That(missing.Random, Is.False);
        });
    }

    [TestCase("")]
    [TestCase("0 invalid-scope")]
    [TestCase("21")]
    [TestCase("-1")]
    [TestCase("+1")]
    [TestCase("１")]
    [TestCase("١")]
    [TestCase("99999999999999999999999")]
    public void InvalidCountRepliesBeforeResolvingDifficultyOrScope(string command)
    {
        var (message, queue) = Message(command);
        var result = VersusQueries.ParseRandom<int>(message, "test vs n 5 [范围]", 20,
            _ => throw new AssertionException("数量无效时不应解析难度"),
            _ => throw new AssertionException("数量无效时不应选择谱面"),
            _ => throw new AssertionException("数量无效时不应解析范围"),
            _ => throw new AssertionException("数量错误应优先回复"));

        Assert.That(result, Is.Null);
        Assert.That(Replies(queue), Is.EqualTo(new[] { "N 须为 1～20 的整数，用法：test vs n 5 [范围]" }));
    }

    [TestCase("1", 1)]
    [TestCase("20", 20)]
    [TestCase(" 0001　", 1)]
    public void ValidAsciiCountWithoutQueryUsesMaster(string command, int expectedCount)
    {
        var (message, queue) = Message(command);
        var result = VersusQueries.ParseRandom<int>(message, "usage", 20,
            _ => throw new AssertionException("空查询应直接使用 MASTER"),
            level => new[] { level },
            _ => throw new AssertionException("空查询不应进入范围解析"),
            query => $"invalid: {query}");

        Assert.Multiple(() =>
        {
            Assert.That(result, Is.Not.Null);
            Assert.That(result!.Count, Is.EqualTo(expectedCount));
            Assert.That(result.Query, Is.Empty);
            Assert.That(result.Charts, Is.EqualTo(new[] { 3 }));
            Assert.That(Replies(queue), Is.Empty);
        });
    }

    [TestCase("1BSC", "BSC", 0)]
    [TestCase("2 exp", "exp", 2)]
    [TestCase("3 白谱", "白谱", 4)]
    public void RandomDifficultyQuerySkipsScopeParsing(string command, string query, int level)
    {
        var (message, queue) = Message(command);
        var result = VersusQueries.ParseRandom<int>(message, "usage", 20, Difficulty,
            selectedLevel => new[] { selectedLevel },
            _ => throw new AssertionException("难度词不应进入范围解析"),
            invalid => $"invalid: {invalid}");

        Assert.That(result!.Query, Is.EqualTo(query));
        Assert.That(result.Charts, Is.EqualTo(new[] { level }));
        Assert.That(Replies(queue), Is.Empty);
    }

    [Test]
    public void ValidScopePreservesChartsAndOrderForBothSelectionModes()
    {
        var charts = new[] { 42, 7 };
        var (randomMessage, randomQueue) = Message(" 2　valid-scope ");
        var (batchMessage, batchQueue) = Message("  valid-scope　");
        var parsedQueries = new List<string>();

        var random = VersusQueries.ParseRandom<int>(randomMessage, "usage", 20, Difficulty,
            _ => throw new AssertionException("范围查询不应选择难度谱面"), ParseScope, query => $"invalid: {query}");
        var batch = VersusQueries.ParseBatch(batchMessage, ParseScope);

        Assert.Multiple(() =>
        {
            Assert.That(random!.Count, Is.EqualTo(2));
            Assert.That(random.Query, Is.EqualTo("valid-scope"));
            Assert.That(random.Charts, Is.SameAs(charts));
            Assert.That(batch!.Query, Is.EqualTo("valid-scope"));
            Assert.That(batch.SortLabel, Is.EqualTo("歌曲 ID 升序"));
            Assert.That(batch.Charts, Is.SameAs(charts));
            Assert.That(parsedQueries, Is.EqualTo(new[] { "valid-scope", "valid-scope" }));
            Assert.That(Replies(randomQueue), Is.Empty);
            Assert.That(Replies(batchQueue), Is.Empty);
        });
        return;

        (VersusScopeSelection<int>? Scope, string? Error) ParseScope(string query)
        {
            parsedQueries.Add(query);
            return (new(charts, "歌曲 ID 升序"), "应忽略成功解析附带的错误文本");
        }
    }

    [Test]
    public void ValidEmptyScopeIsRejectedForBothRandomAndBatch()
    {
        var (randomMessage, randomQueue) = Message("2 empty-scope");
        var (batchMessage, batchQueue) = Message("  empty-scope  ");
        var random = VersusQueries.ParseRandom<int>(randomMessage, "usage", 20, Difficulty,
            _ => throw new AssertionException("范围查询不应选择难度谱面"), EmptyScope, query => $"invalid: {query}");
        var batch = VersusQueries.ParseBatch(batchMessage, EmptyScope);

        Assert.Multiple(() =>
        {
            Assert.That(random, Is.Null);
            Assert.That(Replies(randomQueue), Is.EqualTo(new[] { "没有找到 empty-scope 对应的谱面" }));
            Assert.That(batch, Is.Null);
            Assert.That(Replies(batchQueue), Is.EqualTo(new[] { "没有找到 empty-scope 对应的谱面" }));
        });
        return;

        static (VersusScopeSelection<int>? Scope, string? Error) EmptyScope(string _) => (new([], "sort"), null);
    }

    [TestCase("t+pazolite n 10", "10 t+pazolite")]
    [TestCase("t+pazolite n10", "10 t+pazolite")]
    [TestCase("DECO*27 14+ n 5", "5 DECO*27 14+")]
    [TestCase("Team Grimoire N 5", "5 Team Grimoire")]
    [TestCase("天界区域5 n 3", "3 天界区域5")]
    [TestCase("万花筒　n5", "5 万花筒")]
    [TestCase("t+pazolite n 0", "0 t+pazolite")]
    public void TryRewriteSuffixRandomRewritesTrailingCountAndPreservesScope(string input, string expected)
    {
        Assert.That(VersusQueries.TryRewriteSuffixRandom(input, out var rewritten), Is.True, input);
        Assert.That(rewritten, Is.EqualTo(expected));
    }

    [TestCase("")]
    [TestCase("   ")]
    [TestCase("n 10")]
    [TestCase("n10")]
    [TestCase("n3")]
    [TestCase("season2")]
    [TestCase("t+pazolite n")]
    [TestCase("t+pazolite n -5")]
    [TestCase("t+pazolite n １")]
    public void TryRewriteSuffixRandomRejectsPrefixAndNonSuffixInputs(string input)
    {
        Assert.That(VersusQueries.TryRewriteSuffixRandom(input, out var rewritten), Is.False, input);
        Assert.That(rewritten, Is.Empty);
    }

    [Test]
    public void BatchTriggerGuardsCompactSongAliasesWhileKeepingSpacedAndCompactScopes()
    {
        var scopeCalls = new List<string>();
        bool ValidCompactScope(string s)
        {
            scopeCalls.Add(s);
            return s is "14+" or "彩代" or "aka";
        }

        Assert.Multiple(() =>
        {
            Assert.That(VersusCommands.BatchTrigger(Message("b").Message, ValidCompactScope), Is.True);
            Assert.That(VersusCommands.BatchTrigger(Message("b t+pazolite").Message, ValidCompactScope), Is.True);
            Assert.That(VersusCommands.BatchTrigger(Message("B 削除").Message, ValidCompactScope), Is.True);
            Assert.That(VersusCommands.BatchTrigger(Message("b14+").Message, ValidCompactScope), Is.True);
            Assert.That(VersusCommands.BatchTrigger(Message("b彩代").Message, ValidCompactScope), Is.True);
            Assert.That(VersusCommands.BatchTrigger(Message("baka").Message, ValidCompactScope, q => q == "baka"), Is.False);
            Assert.That(VersusCommands.BatchTrigger(Message("break").Message, ValidCompactScope, _ => false), Is.False);
            Assert.That(VersusCommands.BatchTrigger(Message("black rose").Message, ValidCompactScope, _ => false), Is.False);
            Assert.That(VersusCommands.BatchTrigger(Message("t+pazolite").Message, ValidCompactScope), Is.False);
            Assert.That(scopeCalls, Does.Not.Contain("+pazolite"));
            Assert.That(scopeCalls, Does.Not.Contain("aka"));
        });
    }

    [Test]
    public async System.Threading.Tasks.Task BattleRandomUsesQueryInBadgeAndRoutesSuffixRandomInSingleAndRoom()
    {
        (string Title, string Version, string Sort, int Count)? batchReply = null;
        (VersusRoomPlan<int> Plan, VersusRoomPresentation Presentation)? roomOpened = null;
        var fetchCalled = false;

        var battle = new VersusBattle<int, int>
        {
            CommandPrefix = "mai",
            MatchScope = _ => true,
            ResolvePlayer = (_, qq) => (new VersusPlayerBinding<int>(qq, () =>
            {
                fetchCalled = true;
                return System.Threading.Tasks.Task.FromResult(new VersusFetchResult<int>(
                    new(qq, $"p{qq}", new Dictionary<(long, int), int> { [(1, 3)] = 100, [(2, 3)] = 99 }), null));
            }), null),
            IsOpponentBindingError = _ => false,
            SelectSingle = _ => throw new AssertionException("suffix n 不应进入 SelectSingle"),
            ParseRandom = (msg, usage) => VersusQueries.ParseRandom<int>(
                msg, usage, 20, Difficulty, _ => [1, 2],
                q => q == "empty-scope"
                    ? (new([], "定数降序"), null)
                    : (new([1, 2], "定数降序"), null),
                q => $"invalid: {q}"),
            ParseBatch = msg => VersusQueries.ParseBatch<int>(msg, _ => (new([1, 2], "定数降序"), null)),
            ChartKey = id => (id, 3),
            VersionOf = charts => charts.Count > 0 ? "maimai でらっくす PRiSM PLUS" : string.Empty,
            ReplySingle = (_, _, _, _) => throw new AssertionException("不应调用单曲回复"),
            ReplyBatch = (_, title, version, sort, charts, _, _) =>
            {
                batchReply = (title, version, sort, charts.Count);
                return System.Threading.Tasks.Task.CompletedTask;
            },
            OpenRoom = (_, _, plan, presentation) => roomOpened = (plan, presentation)
        };

        // 1. 2P suffix `<scope> n <count>` -> routes to Random and puts query + version on badge
        await battle.Single(GroupMessage("t+pazolite n 2", atTarget: 2));
        Assert.Multiple(() =>
        {
            Assert.That(batchReply, Is.Not.Null);
            Assert.That(batchReply!.Value.Title, Is.EqualTo("t+pazolite 随机 2 首"));
            Assert.That(batchReply.Value.Version, Is.EqualTo("maimai でらっくす PRiSM PLUS"));
            Assert.That(batchReply.Value.Sort, Is.EqualTo("随机"));
            Assert.That(batchReply.Value.Count, Is.EqualTo(2));
        });

        // 2. 2P bare prefix `n 2` (empty query) keeps default random badge text
        batchReply = null;
        await battle.Random(GroupMessage("2", atTarget: 2));
        Assert.That(batchReply!.Value.Title, Is.EqualTo("随机 2 首共同谱面"));

        // 3. Room suffix `<scope> n <count>` -> routes to RandomRoom
        await battle.SingleRoom(GroupMessage("万花筒 n 5", atTarget: 2), botQq: 999);
        Assert.Multiple(() =>
        {
            Assert.That(roomOpened, Is.Not.Null);
            Assert.That(roomOpened!.Value.Plan.Title, Is.EqualTo("万花筒 随机 5 首"));
            Assert.That(roomOpened.Value.Plan.PickCount, Is.EqualTo(5));
            Assert.That(roomOpened.Value.Presentation.View, Is.EqualTo(VersusRoomView.Batch));
        });

        // 4. Empty scope in suffix `n` fails fast before fetching player scores
        fetchCalled = false;
        var (emptyMsg, emptyQueue) = GroupMessageWithQueue("empty-scope n 3", atTarget: 2);
        await battle.Single(emptyMsg);
        Assert.Multiple(() =>
        {
            Assert.That(fetchCalled, Is.False);
            Assert.That(Replies(emptyQueue), Is.EqualTo(new[] { "没有找到 empty-scope 对应的谱面" }));
        });
    }

    [Test]
    public void InvalidScopeUsesRandomErrorFormatterAndBatchScopeError()
    {
        var (randomMessage, randomQueue) = Message("2 unknown scope");
        var (batchMessage, batchQueue) = Message(" unknown scope ");
        var random = VersusQueries.ParseRandom<int>(randomMessage, "usage", 20, Difficulty,
            _ => throw new AssertionException("无效范围不应选择难度谱面"), InvalidScope, query => $"无法解析难度或完成表范围：{query}");
        var batch = VersusQueries.ParseBatch(batchMessage, InvalidScope);

        Assert.Multiple(() =>
        {
            Assert.That(random, Is.Null);
            Assert.That(Replies(randomQueue), Is.EqualTo(new[] { "无法解析难度或完成表范围：unknown scope" }));
            Assert.That(batch, Is.Null);
            Assert.That(Replies(batchQueue), Is.EqualTo(new[] { "范围解析的详细错误：unknown scope" }));
        });
        return;

        static (VersusScopeSelection<int>? Scope, string? Error) InvalidScope(string query) =>
            (null, $"范围解析的详细错误：{query}");
    }

    private static (List<QuerySong> Songs, int LevelIndex, bool Random) Resolve(SongDb<QuerySong> songs, string input) =>
        VersusQueries.ResolveSongQuery(songs, input, Difficulty, StripAffix);

    private static int? Difficulty(string query) =>
        PlateData.DifficultyAliasMap.TryGetValue(query, out var level) ? level : null;

    private static (int Level, ReadOnlyMemory<char> Remaining)? StripAffix(ReadOnlyMemory<char> query) =>
        PlateData.TryStripDifficultyAffix(query, out var level, out var rest) ? (level, rest) : null;

    private static SongDb<QuerySong> Songs(params string[] titles)
    {
        var catalog = titles.Select((title, index) => new QuerySong { Id = index + 1, Title = title }).ToList();
        var songs = new SongDb<QuerySong>("unused.tsv", "unused.tsv", () => catalog);
        var aliases = catalog.ToDictionary(song => song.Title.AsMemory(),
            song => new List<ReadOnlyMemory<char>> { song.Title.AsMemory() });
        typeof(SongDb<QuerySong>).GetField("_songAlias", BindingFlags.NonPublic | BindingFlags.Instance)!
            .SetValue(songs, aliases);
        return songs;
    }

    private static (Message Message, MessageQueueProvider Queue) Message(string command)
    {
        var queue = new MessageQueueProvider();
        var message = new Message(new MessageSenderProvider(queue), new MessageDataId(1, 1), new MessageDataText(command))
        {
            Type = MessageType.FriendMessage,
            Sender = new SenderInfo(100, "tester"),
            Command = command.AsMemory()
        };
        return (message, queue);
    }

    private static Message GroupMessage(string command, long atTarget) =>
        GroupMessageWithQueue(command, atTarget).Message;

    private static (Message Message, MessageQueueProvider Queue) GroupMessageWithQueue(string command, long atTarget)
    {
        var queue = new MessageQueueProvider();
        var message = new Message(new MessageSenderProvider(queue), new MessageDataId(1, 1),
            new MessageDataText(command), new MessageDataAt(atTarget))
        {
            Type = MessageType.GroupMessage,
            GroupInfo = new GroupInfo(1000, "group", null),
            Sender = new SenderInfo(1, "self"),
            Command = command.AsMemory()
        };
        return (message, queue);
    }

    private static string[] Replies(MessageQueueProvider queue)
    {
        var replies = new List<string>();
        while (queue.SendQueue.Reader.TryRead(out var reply)) replies.Add(reply.MessageChain.Text);
        return replies.ToArray();
    }

    private sealed class QuerySong : Song
    {
        public override string MaxLevel() => throw new NotSupportedException();
        public override string GetImage() => throw new NotSupportedException();
        public override Image GetCover() => throw new NotSupportedException();
    }
}
