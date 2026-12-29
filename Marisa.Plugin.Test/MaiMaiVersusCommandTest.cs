using System;
using System.Collections.Generic;
using System.Dynamic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using Marisa.BotDriver.DI.Message;
using Marisa.BotDriver.Entity.Message;
using Marisa.BotDriver.Entity.MessageData;
using Marisa.BotDriver.Entity.MessageSender;
using Marisa.Plugin.Shared.Dialog;
using Marisa.Plugin.Shared.Interface;
using Marisa.Plugin.Shared.MaiMaiDx;
using Marisa.Plugin.Shared.Util.SongDb;
using Marisa.Plugin.Shared.Versus;
using Newtonsoft.Json;
using NUnit.Framework;
using MaiBattleChart = (double Constant, int LevelIdx, Marisa.Plugin.Shared.MaiMaiDx.MaiMaiSong Song);

namespace Marisa.Plugin.Test;

public class MaiMaiVersusCommandTest
{
    [TestCase("")]
    [TestCase("   ")]
    [TestCase("\t　")]
    public void EmptyQueryRequestsRandomInsteadOfCatalogSelection(string input)
    {
        var db = Songs();
        Assert.That(db.SearchSong("".AsMemory()), Has.Count.EqualTo(4));
        var query = Resolve(db, input);
        Assert.Multiple(() =>
        {
            Assert.That(query.Random, Is.True);
            Assert.That(query.Songs, Is.Empty);
            Assert.That(query.LevelIndex, Is.EqualTo(3));
        });
    }

    [TestCase("22", 22, 3)]
    [TestCase("id22", 22, 3)]
    [TestCase("In Chaos", 22, 3)]
    [TestCase("in chaos", 22, 3)]
    [TestCase("CHAOS", 22, 3)]
    [TestCase("紫谱 chaos", 22, 3)]
    [TestCase("chaos EXPERT", 22, 2)]
    [TestCase("白金", 23, 3)]
    [TestCase("紫谱 白金", 23, 3)]
    public void ExactSongAliasesIdsAndDifficultyAffixesStaySingleSong(string text, long id, int level)
    {
        var query = Resolve(Songs(), text);
        Assert.That(query.Random, Is.False);
        Assert.That(query.LevelIndex, Is.EqualTo(level));
        Assert.That(query.Songs.Select(song => song.Id), Is.EqualTo(new[] { id }));
    }

    [TestCase("彩虹", 25)]
    [TestCase("Chao", 22)]
    public void FuzzySearchStillFindsSongs(string text, long id)
    {
        Assert.That(Resolve(Songs(), text).Songs.Select(song => song.Id), Is.EqualTo(new[] { id }));
    }

    [TestCase("brued", "IMBRUED:FLUX")]
    [TestCase("BRUED:", "IMBRUED:FLUX")]
    [TestCase("IMBRUED:FLUX", "IMBRUED:FLUX")]
    [TestCase("BLACKBOX", "World's end BLACKBOX")]
    [TestCase("blackbox", "World's end BLACKBOX")]
    [TestCase("World's end BLACKBOX", "World's end BLACKBOX")]
    public void ReportedVersusKeywordsFindTheirSongs(string query, string title)
    {
        var db = Songs((title, title));
        db.SongList.Add(Song(1002, title));
        var selection = Resolve(db, query);
        Assert.Multiple(() =>
        {
            Assert.That(selection.Random, Is.False);
            Assert.That(selection.Songs.Select(song => song.Title), Is.EqualTo(new[] { title }));
        });
    }

    [Test]
    public void NumericTitleAndAliasStaySongsWhenNoSuchIdExists()
    {
        var db = Songs(("14", "In Chaos"));
        Assert.That(Resolve(db, "14").Songs.Single().Id, Is.EqualTo(22));
        db.SongList.Add(Song(1001, "13"));
        Assert.That(Resolve(db, "13").Songs.Single().Id, Is.EqualTo(1001));
    }

    [TestCase("MASTER", 3)]
    [TestCase("EXPERT", 2)]
    [TestCase("白谱", 4)]
    public void DifficultyAloneRequestsRandomNotAllCharts(string text, int expected)
    {
        var query = Resolve(Songs(), text);
        Assert.That(query.Random, Is.True);
        Assert.That(query.LevelIndex, Is.EqualTo(expected));
    }

    [Test]
    public async Task RandomCandidatesRequireBothPlayersSameDifficultyAndAnExistingChart()
    {
        var db = Songs();
        var missingLevel = Song(26, "missing level");
        missingLevel.Levels.RemoveAt(3);
        var missingConstant = Song(27, "missing constant");
        missingConstant.Constants.RemoveAt(3);
        var missingChart = Song(28, "missing chart");
        missingChart.Charts.RemoveAt(3);
        db.SongList.AddRange([missingLevel, missingConstant, missingChart]);
        var plugin = (MaiMaiDx.MaiMaiDx)RuntimeHelpers.GetUninitializedObject(typeof(MaiMaiDx.MaiMaiDx));
        typeof(MaiMaiDx.MaiMaiDx).GetField("<SongDb>k__BackingField", BindingFlags.NonPublic | BindingFlags.Instance)!
            .SetValue(plugin, db);
        var adapter = (VersusBattle<SongScore, MaiBattleChart>)((ICanBattleWithOthers)plugin).Battle;
        var left = new Dictionary<(long, int), SongScore>
        {
            [(22, 3)] = new(), [(23, 3)] = new(), [(24, 2)] = new(), [(25, 4)] = new(),
            [(26, 3)] = new(), [(27, 3)] = new(), [(28, 3)] = new()
        };
        var right = new Dictionary<(long, int), SongScore>
        {
            [(22, 3)] = new(), [(24, 3)] = new(), [(25, 4)] = new(),
            [(26, 3)] = new(), [(27, 3)] = new(), [(28, 3)] = new()
        };
        var candidates = await Compare("MASTER", right);
        var missingDifficulty = await Compare("白谱", right);
        var unplayedOpponent = await Compare("MASTER", new Dictionary<(long, int), SongScore>());
        Assert.Multiple(() =>
        {
            Assert.That(candidates, Is.EqualTo(new[] { 22L }));
            Assert.That(missingDifficulty, Is.Empty);
            Assert.That(unplayedOpponent, Is.Empty);
        });
        return;

        async Task<long[]> Compare(string difficulty, IReadOnlyDictionary<(long, int), SongScore> opponent)
        {
            var rendered = new List<long>();
            var battle = new VersusBattle<SongScore, MaiBattleChart>
            {
                CommandPrefix = adapter.CommandPrefix,
                MatchScope = adapter.CanParseScope,
                ResolvePlayer = (_, qq) => (new VersusPlayerBinding<SongScore>(qq, () => Task.FromResult(
                    new VersusFetchResult<SongScore>(new(qq, $"p{qq}", qq == 1 ? left : opponent), null))), null),
                IsOpponentBindingError = adapter.IsOpponentBindingError,
                SelectSingle = adapter.SelectSingle,
                ParseRandom = adapter.ParseRandom,
                ParseBatch = adapter.ParseBatch,
                ChartKey = adapter.ChartKey,
                VersionOf = adapter.VersionOf,
                ReplySingle = (_, chart, _, _) =>
                {
                    rendered.Add(chart.Song.Id);
                    return Task.CompletedTask;
                },
                ReplyBatch = (_, _, _, _, _, _, _) => throw new NotSupportedException(),
                OpenRoom = (_, _, _, _) => throw new NotSupportedException()
            };
            var queue = new MessageQueueProvider();
            var message = new Message(new MessageSenderProvider(queue), new MessageDataId(1, 1),
                new MessageDataText(difficulty), new MessageDataAt(2))
            {
                Sender = new SenderInfo(1, "self"),
                GroupInfo = new GroupInfo(1, "group", null),
                Type = MessageType.GroupMessage
            };
            await battle.Single(message);
            return rendered.ToArray();
        }
    }

    [Test]
    public async Task BareQueryFiveTierPrecedence_ProtectsExactSongsAndRoutesComposersAndAreasBeforeFuzzy()
    {
        var (plugin, db) = CreateRealMaiPlugin();
        var adapter = (VersusBattle<SongScore, MaiBattleChart>)((ICanBattleWithOthers)plugin).Battle;

        // Tier 2: exact song title/alias beats artist/charter/plate
        // Note: Destr0yer has both SD (1051) and DX (11051), so SelectSingle opens a song-ID picker dialog.
        var (sakuzyoMsg, sakuzyoQueue) = GroupMessageWithQueue("削除", groupId: 771001, senderId: 771001);
        var sakuzyoTask = adapter.SelectSingle(sakuzyoMsg);
        string? sakuzyoPickerText = null;
        if (!sakuzyoTask.IsCompleted && DialogManager.TryGetDialog((771001L, 771001L), out var picker))
        {
            while (sakuzyoQueue.SendQueue.Reader.TryRead(out var prompt)) sakuzyoPickerText += prompt.MessageChain.Text;
            var pickMsg = PlainGroupMessage("11051", groupId: 771001, senderId: 771001);
            await picker!(pickMsg);
            DialogManager.RemoveDialog((771001L, 771001L));
        }
        var sakuzyoBare = await sakuzyoTask;
        var maiBare = await adapter.SelectSingle(GroupMessage("舞"));
        var pandoraBare = await adapter.SelectSingle(GroupMessage("PANDORA PARADOXXX"));

        // Tier 3: unambiguous multi-song exact Artist / ArtistAlias / Area beats fuzzy song search
        var usaoBare = await adapter.SelectSingle(GroupMessage("USAO"));
        var usaoMaster = await adapter.SelectSingle(GroupMessage("USAO 紫谱"));
        var xiBare = await adapter.SelectSingle(GroupMessage("xi"));
        var kuromaJpBare = await adapter.SelectSingle(GroupMessage("黒魔"));
        var kuromaCnBare = await adapter.SelectSingle(GroupMessage("黑魔"));
        var sakuzyoAliasBare = await adapter.SelectSingle(GroupMessage("Sakuzyo"));
        var camelliaBare = await adapter.SelectSingle(GroupMessage("Camellia"));
        var tpzBare = await adapter.SelectSingle(GroupMessage("t+pazolite"));
        var kscopeBare = await adapter.SelectSingle(GroupMessage("万花筒"));
        var tenkai5Bare = await adapter.SelectSingle(GroupMessage("天界区域5"));

        // Tier 5: fallback scope when song search returns 0 (compound filters, multi-version, 1-song artist)
        var tpzMaster = await adapter.SelectSingle(GroupMessage("t+pazolite 紫谱"));
        var multiVerBare = await adapter.SelectSingle(GroupMessage("真超檄"));
        var pLightBare = await adapter.SelectSingle(GroupMessage("P*Light"));

        Assert.Multiple(() =>
        {
            Assert.That(sakuzyoPickerText, Does.Contain("Destr0yer"));
            Assert.That(sakuzyoBare, Is.Not.Null);
            Assert.That(sakuzyoBare!.IsBatch, Is.False);
            Assert.That(sakuzyoBare.Charts.Single().Song.Title, Is.EqualTo("Destr0yer"));

            Assert.That(maiBare, Is.Not.Null);
            Assert.That(maiBare!.IsBatch, Is.False);
            Assert.That(maiBare.Charts.Single().Song.Title, Is.EqualTo("踊"));

            Assert.That(pandoraBare, Is.Not.Null);
            Assert.That(pandoraBare!.IsBatch, Is.False);
            Assert.That(pandoraBare.Charts.Single().Song.Title, Is.EqualTo("PANDORA PARADOXXX"));

            Assert.That(usaoBare, Is.Not.Null);
            Assert.That(usaoBare!.IsBatch, Is.True);
            Assert.That(usaoBare.Charts.All(c => PlateData.MatchArtist(c.Song.Info.Artist, "USAO", bounded: true)), Is.True);
            Assert.That(usaoBare.Charts.Any(c => c.Song.Title == "Arty Party"), Is.False);

            Assert.That(usaoMaster, Is.Not.Null);
            Assert.That(usaoMaster!.IsBatch, Is.True);
            Assert.That(usaoMaster.Charts.All(c => c.LevelIdx == 3 && PlateData.MatchArtist(c.Song.Info.Artist, "USAO", bounded: true)), Is.True);

            Assert.That(xiBare, Is.Not.Null);
            Assert.That(xiBare!.IsBatch, Is.True);
            var xiDistinctSongs = xiBare.Charts.Select(c => c.Song).DistinctBy(s => s.Id).ToArray();
            Assert.That(xiDistinctSongs, Has.Length.EqualTo(8));
            Assert.That(xiDistinctSongs.Any(s => s.Info.Artist.Contains("Dixie", StringComparison.OrdinalIgnoreCase)), Is.False);
            Assert.That(xiDistinctSongs.Any(s => s.Charters.Any(ch => ch.Contains("Luxi", StringComparison.OrdinalIgnoreCase))), Is.False);

            Assert.That(kuromaJpBare!.IsBatch, Is.True);
            Assert.That(kuromaCnBare!.IsBatch, Is.True);
            Assert.That(kuromaCnBare.Charts.Select(c => c.Song.Id).Distinct(),
                Is.EquivalentTo(kuromaJpBare.Charts.Select(c => c.Song.Id).Distinct()));

            Assert.That(sakuzyoAliasBare!.IsBatch, Is.True);
            Assert.That(sakuzyoAliasBare.Charts.Select(c => c.Song.Id).Distinct().Count(), Is.GreaterThanOrEqualTo(10));

            Assert.That(camelliaBare!.IsBatch, Is.True);
            Assert.That(camelliaBare.Charts.Select(c => c.Song.Id).Distinct().Count(), Is.GreaterThanOrEqualTo(3));

            Assert.That(tpzBare!.IsBatch, Is.True);
            Assert.That(tpzBare.Charts.All(c => c.Song.Id < 100000), Is.True);

            Assert.That(kscopeBare!.IsBatch, Is.True);
            Assert.That(tenkai5Bare!.IsBatch, Is.True);

            Assert.That(tpzMaster!.IsBatch, Is.True);
            Assert.That(tpzMaster.Charts.All(c => c.LevelIdx == 3), Is.True);

            Assert.That(multiVerBare!.IsBatch, Is.True);
            Assert.That(pLightBare, Is.Not.Null);
            Assert.That(pLightBare!.Charts.All(c => PlateData.MatchArtist(c.Song.Info.Artist, "P*Light", bounded: true)), Is.True);
        });
        db.Reset();
    }

    [Test]
    public async Task SuffixRandomAndBatch_SupportComposerAreaMultiVersionAndShowScopeBadge()
    {
        var (plugin, db) = CreateRealMaiPlugin();
        var adapter = (VersusBattle<SongScore, MaiBattleChart>)((ICanBattleWithOthers)plugin).Battle;
        var allScores = db.SongList
            .Where(s => s.Id < 100000)
            .SelectMany(s => s.Constants.Select((_, lvl) => ((s.Id, lvl), new SongScore { Id = s.Id, LevelIdx = lvl, Achievement = 100.0 })))
            .ToDictionary(x => x.Item1, x => x.Item2);

        (string Title, string Version, string Sort, IReadOnlyList<MaiBattleChart> Charts)? lastBatch = null;
        var battle = new VersusBattle<SongScore, MaiBattleChart>
        {
            CommandPrefix = adapter.CommandPrefix,
            MatchScope = adapter.CanParseScope,
            MatchCompactScope = adapter.CanParseCompactScope,
            IsExactSong = adapter.MatchesExactSong,
            ResolvePlayer = (_, qq) => (new VersusPlayerBinding<SongScore>(qq, () => Task.FromResult(
                new VersusFetchResult<SongScore>(new(qq, $"p{qq}", allScores), null))), null),
            IsOpponentBindingError = adapter.IsOpponentBindingError,
            SelectSingle = adapter.SelectSingle,
            ParseRandom = adapter.ParseRandom,
            ParseBatch = adapter.ParseBatch,
            ChartKey = adapter.ChartKey,
            VersionOf = adapter.VersionOf,
            ReplySingle = (_, _, _, _) => throw new AssertionException("预期走批量/随机回复"),
            ReplyBatch = (_, title, version, sort, charts, _, _) =>
            {
                lastBatch = (title, version, sort, charts);
                return Task.CompletedTask;
            },
            OpenRoom = (_, _, _, _) => throw new NotSupportedException()
        };

        await battle.Single(GroupMessage("t+pazolite n 10"));
        var tpzRandom = lastBatch!.Value;

        lastBatch = null;
        await battle.Single(GroupMessage("DECO*27 13 n 5"));
        var decoRandom = lastBatch!.Value;

        lastBatch = null;
        await battle.Single(GroupMessage("t+pazolite 14+ n 5"));
        var tpz14PlusRandom = lastBatch!.Value;

        lastBatch = null;
        var (decoEmptyMsg, decoEmptyQueue) = GroupMessageWithQueue("DECO*27 14+ n 5");
        await battle.Single(decoEmptyMsg);
        var decoEmptyReplies = new List<string>();
        while (decoEmptyQueue.SendQueue.Reader.TryRead(out var r)) decoEmptyReplies.Add(r.MessageChain.Text);

        lastBatch = null;
        await battle.Single(GroupMessage("削除 n 5"));
        var sakuzyoRandom = lastBatch!.Value;

        lastBatch = null;
        await battle.Batch(GroupMessage("削除"));
        var sakuzyoBatch = lastBatch!.Value;

        lastBatch = null;
        await battle.Single(GroupMessage("天界区域5 n 3"));
        var tenkai5Random = lastBatch!.Value;

        lastBatch = null;
        await battle.Single(GroupMessage("真超檄 n 5"));
        var multiVerRandom = lastBatch!.Value;

        lastBatch = null;
        await battle.Single(GroupMessage("真-辉 n 10"));
        var multiRangeRandom = lastBatch!.Value;

        lastBatch = null;
        await battle.Single(GroupMessage("彩代 n 3"));
        var singleVerRandom = lastBatch!.Value;

        Assert.Multiple(() =>
        {
            Assert.That(tpzRandom.Title, Is.EqualTo($"t+pazolite 随机 {tpzRandom.Charts.Count} 首"));
            Assert.That(tpzRandom.Charts, Has.Count.EqualTo(10));
            Assert.That(tpzRandom.Sort, Is.EqualTo("随机"));
            Assert.That(tpzRandom.Charts.All(c => PlateData.MatchArtist(c.Song.Info.Artist, "t+pazolite", bounded: true)), Is.True);

            Assert.That(decoRandom.Title, Is.EqualTo($"DECO*27 13 随机 {decoRandom.Charts.Count} 首"));
            Assert.That(decoRandom.Charts, Has.Count.EqualTo(5));
            Assert.That(decoRandom.Charts.All(c =>
                PlateData.MatchArtist(c.Song.Info.Artist, "DECO*27", bounded: true) && c.Song.Levels[c.LevelIdx] == "13"), Is.True);

            Assert.That(tpz14PlusRandom.Title, Is.EqualTo($"t+pazolite 14+ 随机 {tpz14PlusRandom.Charts.Count} 首"));
            Assert.That(tpz14PlusRandom.Charts, Is.Not.Empty);
            Assert.That(tpz14PlusRandom.Charts.All(c =>
                PlateData.MatchArtist(c.Song.Info.Artist, "t+pazolite", bounded: true) && c.Song.Levels[c.LevelIdx] == "14+"), Is.True);

            Assert.That(decoEmptyReplies, Is.EqualTo(new[] { "没有找到 DECO*27 14+ 对应的谱面" }),
                "DECO*27 14+ parses validly and fails fast when 0 charts match");

            Assert.That(sakuzyoRandom.Title, Is.EqualTo($"削除 随机 {sakuzyoRandom.Charts.Count} 首"));
            Assert.That(sakuzyoRandom.Charts, Has.Count.EqualTo(5));
            Assert.That(sakuzyoRandom.Charts.All(c => PlateData.MatchArtist(c.Song.Info.Artist, "削除", bounded: true)), Is.True);

            Assert.That(sakuzyoBatch.Title, Is.EqualTo("削除"));
            Assert.That(sakuzyoBatch.Charts.Select(c => c.Song.Id).Distinct().Count(), Is.GreaterThanOrEqualTo(10));

            Assert.That(tenkai5Random.Title, Is.EqualTo($"天界区域5 随机 {tenkai5Random.Charts.Count} 首"));
            Assert.That(tenkai5Random.Charts, Has.Count.EqualTo(3));

            Assert.That(multiVerRandom.Title, Is.EqualTo("真超檄 随机 5 首"));
            Assert.That(multiVerRandom.Charts, Has.Count.EqualTo(5));

            Assert.That(multiRangeRandom.Title, Is.EqualTo("真-辉 随机 10 首"));
            Assert.That(multiRangeRandom.Charts, Has.Count.EqualTo(10));

            Assert.That(singleVerRandom.Title, Is.EqualTo("彩代 随机 3 首"));
            Assert.That(singleVerRandom.Version, Is.EqualTo("maimai でらっくす PRiSM PLUS"));
        });
        db.Reset();
    }

    [Test]
    public void BatchTrigger_DoesNotHijackBPrefixSongsWhileAllowingSpacedAndCompactScopes()
    {
        var (plugin, db) = CreateRealMaiPlugin();
        var iface = (ICanBattleWithOthers)plugin;

        string[] songQueries = ["baka", "bang", "break", "black rose", "bms", "bell", "bug", "bus", "brued", "blackbox"];
        string[] batchQueries = ["b t+pazolite", "b 削除", "b 翠楼屋", "b USAO", "b14+", "b彩代", "b万花筒", "b天界区域5", "b真超檄"];

        Assert.Multiple(() =>
        {
            foreach (var q in songQueries)
                Assert.That(iface.VersusBatchTrigger(GroupMessage(q), null!), Is.False, $"song '{q}' must not be hijacked by BatchTrigger");
            foreach (var q in batchQueries)
                Assert.That(iface.VersusBatchTrigger(GroupMessage(q), null!), Is.True, $"batch '{q}' must trigger BatchTrigger");
        });
        db.Reset();
    }

    [Test]
    public async Task AstraRegressions_Constant73_ThresholdRejection_And_BasicRandomExcludesUtage()
    {
        var (plugin, db) = CreateRealMaiPlugin();
        var iface = (ICanBattleWithOthers)plugin;
        var adapter = (VersusBattle<SongScore, MaiBattleChart>)iface.Battle;

        // Include ALL scores (even Utage Id >= 100000!) to ensure VersusLevelCharts filters Utage out itself
        var allScoresIncludingUtage = db.SongList
            .SelectMany(s => s.Constants.Select((_, lvl) => ((s.Id, lvl), new SongScore { Id = s.Id, LevelIdx = lvl, Achievement = 100.0 })))
            .ToDictionary(x => x.Item1, x => x.Item2);

        (string Title, IReadOnlyList<MaiBattleChart> Charts)? lastBatch = null;
        var battle = new VersusBattle<SongScore, MaiBattleChart>
        {
            CommandPrefix = adapter.CommandPrefix,
            MatchScope = adapter.CanParseScope,
            MatchCompactScope = adapter.CanParseCompactScope,
            IsExactSong = adapter.MatchesExactSong,
            ResolvePlayer = (_, qq) => (new VersusPlayerBinding<SongScore>(qq, () => Task.FromResult(
                new VersusFetchResult<SongScore>(new(qq, $"p{qq}", allScoresIncludingUtage), null))), null),
            IsOpponentBindingError = adapter.IsOpponentBindingError,
            SelectSingle = adapter.SelectSingle,
            ParseRandom = adapter.ParseRandom,
            ParseBatch = adapter.ParseBatch,
            ChartKey = adapter.ChartKey,
            VersionOf = adapter.VersionOf,
            ReplySingle = (_, _, _, _) => throw new AssertionException("预期走批量/随机回复"),
            ReplyBatch = (_, title, _, _, charts, _, _) =>
            {
                lastBatch = (title, charts);
                return Task.CompletedTask;
            },
            OpenRoom = (_, _, _, _) => throw new NotSupportedException()
        };

        // (a) b7.3 & n 5 7.3 stay Constant(7.3), NOT CharterAlias(7.3 -> シチミヘルツ 14.7)
        Assert.That(iface.VersusBatchTrigger(GroupMessage("b7.3"), null!), Is.True);
        await battle.Batch(GroupMessage("7.3"));
        var batch73 = lastBatch!.Value;

        lastBatch = null;
        await battle.Random(GroupMessage("5 7.3"));
        var random73 = lastBatch!.Value;

        // (b) 13+神 / 彩将 / 14+舞舞 rejected on ParseBatch (no partial artist/charter leak)
        var rejected1 = adapter.ParseBatch(GroupMessage("13+神"));
        var rejected2 = adapter.ParseBatch(GroupMessage("彩将"));
        var rejected3 = adapter.ParseBatch(GroupMessage("14+舞舞"));

        // (c) 绿谱 n 5 and bare 绿谱 exclude Utage (Id >= 100000)
        var basicSingleSelection = await adapter.SelectSingle(GroupMessage("绿谱"));
        var basicRandomParsed = adapter.ParseRandom(GroupMessage("5 绿谱"), "usage");
        lastBatch = null;
        await battle.Single(GroupMessage("绿谱 n 5"));
        var basicSuffixRandom = lastBatch!.Value;

        // (d) Fullwidth ＠ in Chiho area works in maivs suffix random
        lastBatch = null;
        await battle.Single(GroupMessage("cosMo＠暴走P区域 n 5"));
        var fullwidthAtArea = lastBatch!.Value;

        Assert.Multiple(() =>
        {
            Assert.That(batch73.Charts, Is.Not.Empty);
            Assert.That(batch73.Charts.All(c => Math.Abs(c.Constant - 7.3) < 0.05), Is.True,
                "b7.3 must return constant 7.3 charts, not シチミヘルツ");

            Assert.That(random73.Title, Is.EqualTo("7.3 随机 5 首"));
            Assert.That(random73.Charts, Has.Count.EqualTo(5));
            Assert.That(random73.Charts.All(c => Math.Abs(c.Constant - 7.3) < 0.05), Is.True,
                "n 5 7.3 must return constant 7.3 charts");

            Assert.That(rejected1, Is.Null, "13+神 must be rejected");
            Assert.That(rejected2, Is.Null, "彩将 must be rejected");
            Assert.That(rejected3, Is.Null, "14+舞舞 must be rejected");

            Assert.That(basicSingleSelection, Is.Not.Null);
            Assert.That(basicSingleSelection!.Random, Is.True);
            Assert.That(basicSingleSelection.Charts, Is.Not.Empty);
            Assert.That(basicSingleSelection.Charts.All(c => c.Song.Id < 100000 && c.LevelIdx == 0), Is.True,
                "bare 绿谱 random pool must exclude Utage (Id >= 100000)");

            Assert.That(basicRandomParsed, Is.Not.Null);
            Assert.That(basicRandomParsed!.Charts.All(c => c.Song.Id < 100000 && c.LevelIdx == 0), Is.True,
                "n 5 绿谱 pool must exclude Utage (Id >= 100000)");

            Assert.That(basicSuffixRandom.Title, Is.EqualTo("绿谱 随机 5 首"));
            Assert.That(basicSuffixRandom.Charts, Has.Count.EqualTo(5));
            Assert.That(basicSuffixRandom.Charts.All(c => c.Song.Id < 100000 && c.LevelIdx == 0), Is.True,
                "绿谱 n 5 picked charts must exclude Utage (Id >= 100000)");

            Assert.That(fullwidthAtArea.Title, Is.EqualTo($"cosMo＠暴走P区域 随机 {fullwidthAtArea.Charts.Count} 首"));
            Assert.That(fullwidthAtArea.Charts, Is.Not.Empty);
        });
        db.Reset();
    }

    private static (MaiMaiDx.MaiMaiDx Plugin, SongDb<MaiMaiSong> Db) CreateRealMaiPlugin()
    {
        var repoRoot = Path.GetFullPath(Path.Combine(TestContext.CurrentContext.TestDirectory, "..", "..", "..", ".."));
        var assetsDir = Path.Join(repoRoot, "Marisa.Frontend", "public", "assets", "maimai");
        var songs = JsonConvert.DeserializeObject<ExpandoObject[]>(
                File.ReadAllText(Path.Join(assetsDir, "SongInfo.json")))!
            .Select(d => new MaiMaiSong(d)).ToList();
        var db = new SongDb<MaiMaiSong>(
            Path.Join(assetsDir, "aliases.tsv"),
            Path.Join(assetsDir, "nonexistent_temp_aliases.txt"),
            () => songs);
        var plugin = (MaiMaiDx.MaiMaiDx)RuntimeHelpers.GetUninitializedObject(typeof(MaiMaiDx.MaiMaiDx));
        typeof(MaiMaiDx.MaiMaiDx).GetField("<SongDb>k__BackingField", BindingFlags.NonPublic | BindingFlags.Instance)!
            .SetValue(plugin, db);
        return (plugin, db);
    }

    private static Message GroupMessage(string command) =>
        GroupMessageWithQueue(command).Message;

    private static Message PlainGroupMessage(string command, long groupId = 1, long senderId = 1)
    {
        var queue = new MessageQueueProvider();
        return new Message(new MessageSenderProvider(queue), new MessageDataId(1, 1), new MessageDataText(command))
        {
            Sender = new SenderInfo(senderId, "self"),
            GroupInfo = new GroupInfo(groupId, "group", null),
            Type = MessageType.GroupMessage,
            Command = command.AsMemory()
        };
    }

    private static (Message Message, MessageQueueProvider Queue) GroupMessageWithQueue(
        string command, long groupId = 1, long senderId = 1)
    {
        var queue = new MessageQueueProvider();
        var message = new Message(new MessageSenderProvider(queue), new MessageDataId(1, 1),
            new MessageDataText(command), new MessageDataAt(2))
        {
            Sender = new SenderInfo(senderId, "self"),
            GroupInfo = new GroupInfo(groupId, "group", null),
            Type = MessageType.GroupMessage,
            Command = command.AsMemory()
        };
        return (message, queue);
    }

    private static (List<MaiMaiSong> Songs, int LevelIndex, bool Random)
        Resolve(SongDb<MaiMaiSong> db, string input) =>
        ((List<MaiMaiSong>, int, bool))typeof(MaiMaiDx.MaiMaiDx)
            .GetMethod("ResolveVersusQuery", BindingFlags.NonPublic | BindingFlags.Static)!.Invoke(null, [db, input])!;

    private static SongDb<MaiMaiSong> Songs(params (string Alias, string Title)[] extra)
    {
        var catalog = new List<MaiMaiSong>
        {
            Song(22, "In Chaos"), Song(23, "白金ディスコ"), Song(24, "MASTERPIECE"), Song(25, "彩虹物语")
        };
        var db = new SongDb<MaiMaiSong>("unused.tsv", "unused.tsv", () => catalog);
        var aliases = catalog.Select(song => (Alias: song.Title, song.Title))
            .Concat(new[] { ("chaos", "In Chaos"), ("白金", "白金ディスコ"), ("真名别名", "In Chaos"), ("14plus", "In Chaos") })
            .Concat(extra).ToDictionary(x => x.Item1.AsMemory(), x => new List<ReadOnlyMemory<char>> { x.Item2.AsMemory() });
        typeof(SongDb<MaiMaiSong>).GetField("_songAlias", BindingFlags.NonPublic | BindingFlags.Instance)!.SetValue(db, aliases);
        return db;
    }

    internal static MaiMaiSong Song(long id, string title)
    {
        dynamic data = new ExpandoObject();
        data.id = id.ToString(); data.title = title; data.type = "DX";
        dynamic info = new ExpandoObject();
        info.artist = "artist"; info.genre = "舞萌"; info.bpm = 120;
        info.from = "maimai でらっくす PRiSM PLUS"; info.is_new = false;
        info.title = title; info.release_date = "2026-01-01";
        data.basic_info = info;
        data.ds = new[] { 3.0, 7.0, 12.0, 14.0 };
        data.level = new[] { "3", "7", "12", "14" };
        data.charts = Enumerable.Range(0, 4).Select(_ =>
        {
            dynamic chart = new ExpandoObject();
            chart.notes = new long[] { 100, 10, 10, 10, 10 }; chart.charter = "-";
            return chart;
        }).ToArray();
        return new MaiMaiSong(data);
    }
}
