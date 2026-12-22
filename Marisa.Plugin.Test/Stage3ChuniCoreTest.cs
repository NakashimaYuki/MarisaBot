using System;
using System.Collections.Generic;
using System.Dynamic;
using System.Linq;
using Marisa.Plugin.Shared.Chunithm;
using NUnit.Framework;

namespace Marisa.Plugin.Test;

[TestFixture]
public class Stage3ChuniCoreTest
{
    #region 1. OverPower Formula Parity with overpower.ts & Chunithm.Utils

    [Test]
    public void OverPower_Matches_OverpowerTs_Across_All_Score_Segments_And_Combo_Bonuses()
    {
        Assert.Multiple(() =>
        {
            // Below 500k -> 0
            Assert.That(ChunithmOverPower.GetOpS(14.5, 0), Is.EqualTo(0.0));
            Assert.That(ChunithmOverPower.GetOpS(14.5, 499_999), Is.EqualTo(0.0));
            Assert.That(ChunithmOverPower.CalcOverPower(14.5, 0, "alljustice"), Is.EqualTo(0.0));

            // 500k..800k: c=15.0 -> cellLength = 6000/(15-5) = 600, score=650000 -> 250 cells -> op = 12.50
            Assert.That(ChunithmOverPower.CalcOverPower(15.0, 650_000), Is.EqualTo(12.50).Within(1e-9));

            // 800k..900k: c=15.0 -> opBase = 5, cellLength = 200, score=850000 -> 250 cells -> op = 25 + 12.5 = 37.50
            Assert.That(ChunithmOverPower.CalcOverPower(15.0, 850_000), Is.EqualTo(37.50).Within(1e-9));

            // 900k..975k: c=15.0 -> opBase = 10, cellLength = 150, score=930000 -> 200 cells -> op = 50 + 10 = 60.00
            Assert.That(ChunithmOverPower.CalcOverPower(15.0, 930_000), Is.EqualTo(60.00).Within(1e-9));

            // 975k..1000k: c=14.5 -> S (975k) = 72.50, S+ (990k) = 72.50 + 60*0.05 = 75.50
            Assert.That(ChunithmOverPower.CalcOverPower(14.5, 975_000), Is.EqualTo(72.50).Within(1e-9));
            Assert.That(ChunithmOverPower.CalcOverPower(14.5, 990_000), Is.EqualTo(75.50).Within(1e-9));

            // 1000k..1005k: c=14.5 -> SS (1000k) = 77.50, 1002500 -> 77.50 + 250*0.005 = 78.75
            Assert.That(ChunithmOverPower.CalcOverPower(14.5, 1_000_000), Is.EqualTo(77.50).Within(1e-9));
            Assert.That(ChunithmOverPower.CalcOverPower(14.5, 1_002_500), Is.EqualTo(78.75).Within(1e-9));

            // 1005k..1007.5k: c=14.5 -> SS+ (1005k) = 80.00, 1006000 -> 80.00 + 200*0.005 = 81.00
            Assert.That(ChunithmOverPower.CalcOverPower(14.5, 1_005_000), Is.EqualTo(80.00).Within(1e-9));
            Assert.That(ChunithmOverPower.CalcOverPower(14.5, 1_006_000), Is.EqualTo(81.00).Within(1e-9));

            // >= 1007.5k: c=14.5 -> SSS = 82.50, SSS+ (1009k) = 84.75
            Assert.That(ChunithmOverPower.CalcOverPower(14.5, 1_007_500), Is.EqualTo(82.50).Within(1e-9));
            Assert.That(ChunithmOverPower.CalcOverPower(14.5, 1_009_000), Is.EqualTo(84.75).Within(1e-9));

            // Combo bonuses: FC = +0.50, AJ = +1.00, AJC = +1.25
            var baseSssp = ChunithmOverPower.CalcOverPower(14.5, 1_009_000, null);
            var fcSssp = ChunithmOverPower.CalcOverPower(14.5, 1_009_000, "fullcombo");
            var ajSssp = ChunithmOverPower.CalcOverPower(14.5, 1_009_000, "alljustice");
            var fullChainOnly = ChunithmOverPower.CalcOverPower(14.5, 1_009_000, "fullchain2");
            var ajcNoFcField = ChunithmOverPower.CalcOverPower(14.5, 1_010_000, "");
            var maxOp = ChunithmOverPower.CalcMaxOverPower(14.5);

            Assert.That(fcSssp - baseSssp, Is.EqualTo(0.50).Within(1e-9), "FC 加成应为 +0.50 (100/200)");
            Assert.That(ajSssp - baseSssp, Is.EqualTo(1.00).Within(1e-9), "AJ 加成应为 +1.00 (200/200)");
            Assert.That(fullChainOnly, Is.EqualTo(baseSssp).Within(1e-9), "fullchain 不得虚构 FC 加成");
            Assert.That(ajcNoFcField, Is.EqualTo(87.50).Within(1e-9), "1010000 即使 fc 为空也按 AJC (+1.25) 计");
            Assert.That(maxOp, Is.EqualTo(87.50).Within(1e-9), "CalcMaxOverPower(c) == c*5 + 15");

            // Confirm AJC minus non-AJC AJ bonus == 0.25
            var ajcBonus = ChunithmOverPower.OpRAllJusticeCritical / 200.0;
            var ajBonus = ChunithmOverPower.OpRAllJustice / 200.0;
            Assert.That(ajcBonus - ajBonus, Is.EqualTo(0.25).Within(1e-9));
            Assert.That(ChunithmOverPower.AjcMinusAjBonus, Is.EqualTo(0.25));
        });
    }

    [Test]
    public void OverPower_Matches_Existing_ChunithmUtils_Formulas()
    {
        var constants = new[] { 10.0, 12.7, 13.8, 14.5, 15.4 };
        var scores = new[] { 0, 499_999, 650_000, 850_000, 950_000, 975_000, 990_000, 1_000_000, 1_005_000, 1_007_500, 1_009_000, 1_010_000 };
        var fcs = new[] { "", "fullcombo", "alljustice", "alljusticecritical" };

        Assert.Multiple(() =>
        {
            foreach (var c in constants)
            {
                Assert.That(ChunithmOverPower.CalcMaxOverPower(c), Is.EqualTo(Chunithm.Chunithm.CalcMaxOverPower(c)).Within(1e-9));

                foreach (var s in scores)
                {
                    Assert.That(ChunithmOverPower.GetOpS(c, s), Is.EqualTo(Chunithm.Chunithm.CalcOverPowerS(c, s)).Within(1e-9));
                    foreach (var fc in fcs)
                    {
                        var scoreObj = new ChunithmScore { Id = 1, Constant = (decimal)c, Achievement = s, Fc = fc };
                        Assert.That(
                            ChunithmOverPower.CalcOverPower(scoreObj, c),
                            Is.EqualTo(Chunithm.Chunithm.CalcOverPower(scoreObj, c)).Within(1e-9));
                        Assert.That(
                            ChunithmOverPower.CalcOverPower(c, s, fc),
                            Is.EqualTo(Chunithm.Chunithm.CalcOverPower(scoreObj, c)).Within(1e-9));
                    }
                }
            }
        });
    }

    #endregion

    #region 2. Active OP Song Filtering

    [Test]
    public void GetActiveOpSongs_Filters_Deleted_WorldsEnd_NoMu_And_Duplicates()
    {
        var normalMaster = MakeSong(1001, "Normal Master", ("EXPERT", 11.0), ("MASTER", 14.2));
        var masterUltima = MakeSong(1002, "Master + Ultima", ("MASTER", 14.5), ("ULTIMA", 15.0), ("WORLD'S END", 15.5));
        var deletedSong = MakeSong(156, "Deleted Song", ("MASTER", 14.0)); // 156 is in DataFetcher.DeletedSongs
        var weOnly = MakeSong(1003, "WE Only", ("WORLD'S END", 15.0));
        var noMu = MakeSong(1004, "Exp Only", ("BASIC", 3.0), ("ADVANCED", 7.0), ("EXPERT", 11.5));
        var zeroConstMaster = MakeSong(1005, "Disabled Master", ("EXPERT", 10.0), ("MASTER", 0.0));
        var duplicateNormal = MakeSong(1001, "Normal Master Dup", ("MASTER", 14.2));
        var divingFishStyle = MakeDivingFishSong(1006, "DF Song", [4.0, 7.5, 11.5, 14.4]);

        var active = ChunithmOverPower.GetActiveOpSongs(
        [
            normalMaster, masterUltima, deletedSong, weOnly, noMu, zeroConstMaster, duplicateNormal, divingFishStyle
        ]);

        Assert.Multiple(() =>
        {
            Assert.That(active.Select(s => s.Id), Is.EqualTo(new long[] { 1001, 1002, 1006 }));
            Assert.That(ChunithmOverPower.GetMasterUltimaCharts(masterUltima).Select(c => c.LevelIndex), Is.EqualTo(new[] { 3, 4 }));
            Assert.That(ChunithmOverPower.GetMasterUltimaCharts(divingFishStyle).Select(c => c.LevelIndex), Is.EqualTo(new[] { 3 }));
        });
    }

    #endregion

    #region 3. All 5 Possession Tiers & Rating Check

    [Test]
    public void PossessionTiers_All_Five_Tiers_And_Rating_Gates_Work_Accurately()
    {
        // 10 songs, all MASTER 14.0 -> MaxOp = 85.0 each, TotalMaxOp = 850.0
        var songs = Enumerable.Range(1, 10).Select(i => MakeSong(i, $"Song {i}", ("MASTER", 14.0))).ToList();

        Dictionary<(long, int), ChunithmScore> AllAt(int score, string fc = "") =>
            songs.ToDictionary(
                s => (s.Id, 3),
                s => new ChunithmScore { Id = s.Id, LevelIndex = 3, Constant = 14.0m, Achievement = score, Fc = fc });

        // 0) Below Silver: all S (975k) but Rating 15.99 < 16.00 -> None achieved, NextTier = Silver
        var belowSilver = ChunithmOpHowTo.Analyze(songs, AllAt(975_000), 15.99m);
        Assert.Multiple(() =>
        {
            Assert.That(belowSilver.AchievedTiers, Is.Empty);
            Assert.That(belowSilver.NextTier!.Tier.Id, Is.EqualTo(ChunithmPossessionTierId.Silver));
            Assert.That(belowSilver.NextTier.RatingMet, Is.False);
            Assert.That(belowSilver.NextTier.RatingGap, Is.EqualTo(0.01m));
            Assert.That(belowSilver.NextTier.MissingRankChartCount, Is.EqualTo(0));
            Assert.That(belowSilver.NextTier.HasOpRequirement, Is.False);
            Assert.That(belowSilver.RemainingUnachievedTiers.Select(t => t.Id),
                Is.EqualTo(new[] { ChunithmPossessionTierId.Gold, ChunithmPossessionTierId.Platinum, ChunithmPossessionTierId.Rainbow, ChunithmPossessionTierId.RainbowExtreme }));
        });

        // 1) Silver achieved (Rating 16.00, all S, OP 700/850 = 82.35% < 97.50%) -> NextTier = Gold
        var silver = ChunithmOpHowTo.Analyze(songs, AllAt(975_000), 16.00m);
        Assert.Multiple(() =>
        {
            Assert.That(silver.AchievedTiers.Select(t => t.Id), Is.EqualTo(new[] { ChunithmPossessionTierId.Silver }));
            Assert.That(silver.NextTier!.Tier.Id, Is.EqualTo(ChunithmPossessionTierId.Gold));
            Assert.That(silver.NextTier.RatingMet, Is.True);
            Assert.That(silver.NextTier.MissingRankChartCount, Is.EqualTo(0));
            Assert.That(silver.NextTier.OpMet, Is.False);
        });

        // 2) Gold achieved (Rating 16.20, all >= S, 9 songs AJC 85.0 + 1 song S 70.0 -> 835/850 = 98.24% >= 97.50%, < 99.00% and 1 song < S+)
        var goldScores = AllAt(1_010_000, "alljusticecritical");
        goldScores[(10, 3)] = new ChunithmScore { Id = 10, LevelIndex = 3, Constant = 14.0m, Achievement = 975_000, Fc = "" };
        var gold = ChunithmOpHowTo.Analyze(songs, goldScores, 16.20m);
        Assert.Multiple(() =>
        {
            Assert.That(gold.AchievedTiers.Select(t => t.Id), Is.EqualTo(new[] { ChunithmPossessionTierId.Silver, ChunithmPossessionTierId.Gold }));
            Assert.That(gold.NextTier!.Tier.Id, Is.EqualTo(ChunithmPossessionTierId.Platinum));
            Assert.That(gold.NextTier.MissingRankChartCount, Is.EqualTo(1));
            Assert.That(gold.NextTier.SampleMissingCharts[0].Title, Is.EqualTo("Song 10"));
        });

        // 3) Platinum achieved (Rating 16.50, all >= S+, 9 songs AJC 85.0 + 1 song SS 77.5? Wait: 9*85 + 77.5 = 842.5/850 = 99.12% >= 99.00%, < 99.50%)
        var platScores = AllAt(1_010_000, "alljusticecritical");
        platScores[(10, 3)] = new ChunithmScore { Id = 10, LevelIndex = 3, Constant = 14.0m, Achievement = 995_000, Fc = "" }; // 70 + 80*0.05 = 74.0 -> 839/850 = 98.71% (too low). Use 1,000,000 -> 75.0 -> 840/850 = 98.82%. Use 1,005,000 -> 77.5 -> 842.5/850 = 99.12%!
        platScores[(10, 3)] = new ChunithmScore { Id = 10, LevelIndex = 3, Constant = 14.0m, Achievement = 1_005_000, Fc = "" };
        var plat = ChunithmOpHowTo.Analyze(songs, platScores, 16.50m);
        Assert.Multiple(() =>
        {
            Assert.That(plat.AchievedTiers.Select(t => t.Id),
                Is.EqualTo(new[] { ChunithmPossessionTierId.Silver, ChunithmPossessionTierId.Gold, ChunithmPossessionTierId.Platinum }));
            Assert.That(plat.NextTier!.Tier.Id, Is.EqualTo(ChunithmPossessionTierId.Rainbow));
        });

        // 4) Rainbow achieved (Rating 16.90, all >= SS, all 10 songs AJ 1,009,500 -> 84.0 each? Wait: 1009500 AJ = (14+2)*5 + 600*0.005 + 1.0 = 80 + 3 + 1 = 84.0 -> 840/850 = 98.82%;
        //    use 9 songs AJC (85.0) + 1 song SSS (80.0) = 845/850 = 99.41%; use 9 AJC + 1 SSS+ AJ (83.25) = 848.25/850 = 99.79%!)
        //    With Rating 16.90 (< 17.00): Rainbow is achieved, RainbowExtreme is NOT achieved yet (RatingGap = 0.10, IsRatingAdvisory = true)!
        var rainbowScores = AllAt(1_010_000, "alljusticecritical");
        rainbowScores[(10, 3)] = new ChunithmScore { Id = 10, LevelIndex = 3, Constant = 14.0m, Achievement = 1_009_000, Fc = "alljustice" };
        var rainbow = ChunithmOpHowTo.Analyze(songs, rainbowScores, 16.90m);
        Assert.Multiple(() =>
        {
            Assert.That(rainbow.AchievedTiers.Select(t => t.Id),
                Is.EqualTo(new[] { ChunithmPossessionTierId.Silver, ChunithmPossessionTierId.Gold, ChunithmPossessionTierId.Platinum, ChunithmPossessionTierId.Rainbow }));
            Assert.That(rainbow.NextTier!.Tier.Id, Is.EqualTo(ChunithmPossessionTierId.RainbowExtreme));
            Assert.That(rainbow.NextTier.RatingMet, Is.False);
            Assert.That(rainbow.NextTier.RatingGap, Is.EqualTo(0.10m));
            Assert.That(rainbow.NextTier.IsRatingAdvisory, Is.True);
            Assert.That(rainbow.NextTier.RatingNote, Does.Contain("17.00"));
            Assert.That(rainbow.NextTier.OpMet, Is.True);
            Assert.That(rainbow.RemainingUnachievedTiers, Is.Empty);
        });

        // 5) All 5 achieved (Rating 17.10, same scores with 99.79% OP and all >= SSS) -> NextTier == null!
        var extreme = ChunithmOpHowTo.Analyze(songs, rainbowScores, 17.10m);
        var extremeSummary = ChunithmOverPower.ComputePlayerOpSummary(songs, rainbowScores, 17.10m);
        Assert.Multiple(() =>
        {
            Assert.That(extreme.AchievedTiers, Has.Count.EqualTo(5));
            Assert.That(extreme.NextTier, Is.Null);
            Assert.That(extreme.RemainingUnachievedTiers, Is.Empty);
            Assert.That(extremeSummary.CurrentTier!.Id, Is.EqualTo(ChunithmPossessionTierId.RainbowExtreme));
            Assert.That(extremeSummary.NextTier, Is.Null);
            Assert.That(extremeSummary.OpToNextTier, Is.EqualTo(0.0));
            Assert.That(extremeSummary.MissingRankChartsToNextTier, Is.EqualTo(0));
            Assert.That(extreme.FormatSummaryText(), Does.Contain("全部 5 档底板已达成"));
        });
    }

    #endregion

    #region 4. LaplaZe Rules 1, 2, 3, 4

    [Test]
    public void Rule1_MinAjcCharts_Enforces_MathMax_Floor_Of_MissingRankChartCount()
    {
        // 10 songs of constant 14.0 (MaxOp = 85.0 each, TotalMaxOp = 850.0)
        // Target Platinum: 99.0% = 841.50, all >= S+ (990,000)
        // 7 songs AJC (85.0 * 7 = 595.0)
        // 3 songs at 985,000 no FC -> OP = 70 + 40*0.05 = 72.0 each (216.0)
        // CurrentOp = 811.0 (95.41% -> Silver achieved, NextTier = Gold 97.5% = 828.75 -> wait, let's target Platinum!)
        // For NextTier = Platinum (Gold already met: >= 97.5% = 828.75, all >= S):
        // Use 20 songs (TotalMaxOp = 1700.0, Gold = 1657.5, Platinum = 1683.0):
        // 17 songs AJC = 1445.0
        // 3 songs at 985,000 (no FC, S but < S+) = 72.0 * 3 = 216.0
        // CurrentOp = 1661.0 (97.71% -> Gold achieved! NextTier = Platinum 1683.0, OpNeeded = 22.0)
        // Each missing song has ajcGain = 85.0 - 72.0 = 13.0 -> rawMinAjc = 2 (2 * 13 = 26 >= 22)
        // MissingRankChartCount = 3 -> Rule 1 floor: MinAjcCharts = Math.Max(2, 3) = 3!
        var songs = Enumerable.Range(1, 20).Select(i => MakeSong(i, $"Song {i}", ("MASTER", 14.0))).ToList();
        var scores = new Dictionary<(long, int), ChunithmScore>();
        for (var i = 1; i <= 17; i++)
            scores[(i, 3)] = new ChunithmScore { Id = i, LevelIndex = 3, Constant = 14.0m, Achievement = 1_010_000, Fc = "alljusticecritical" };
        for (var i = 18; i <= 20; i++)
            scores[(i, 3)] = new ChunithmScore { Id = i, LevelIndex = 3, Constant = 14.0m, Achievement = 985_000, Fc = "" };

        var report = ChunithmOpHowTo.Analyze(songs, scores, 16.50m);

        Assert.Multiple(() =>
        {
            Assert.That(report.NextTier!.Tier.Id, Is.EqualTo(ChunithmPossessionTierId.Platinum));
            Assert.That(report.NextTier.MissingRankChartCount, Is.EqualTo(3));
            Assert.That(report.NextTier.OpNeeded, Is.EqualTo(22.0).Within(1e-6));
            Assert.That(report.NextTier.MinAjcCharts, Is.EqualTo(3), "rawMinAjc=2 但缺少 3 张 S+ 谱面，Math.Max(2, 3) 必须为 3");
            Assert.That(report.NextTier.MaxAjcCharts, Is.EqualTo(3), "3 张全部补完并 AJC 足够覆盖，上限亦为 3");
        });
    }

    [Test]
    public void Rule2_MaxAjcCharts_Deduplicates_Patched_Songs_And_Accumulates_Smallest_Gain_First()
    {
        // 11 songs, constant 14.0 (MaxOp = 85.0 each, TotalMaxOp = 935.0)
        // Gold = 911.625, Platinum = 925.65
        // Songs 1..8: AJC (85.0 * 8 = 680.0)
        // Song 9:  980,000 no FC (S, < S+) -> OP = 71.00 (Step A patches to 990,000 -> simOp = 73.00, postPatchAjcGain = 12.00)
        // Song 10: 1,009,000 AJ (>= S+)    -> OP = 83.25 (postPatchAjcGain = 1.75)
        // Song 11: 1,009,500 AJ (>= S+)    -> OP = 84.00 (postPatchAjcGain = 1.00)
        // CurrentOp = 918.25 (98.21% -> Gold achieved! NextTier = Platinum 925.65, OpNeeded = 7.40)
        // Step A: simTotalOp = 920.25, remDeficit = 5.40, patchedCount = 1, patchedSongIds = {9}
        // Step B (ascending postPatchAjcGain):
        //   1. Song 11 (+1.00, unpatched -> newlyTouched=1), rem=4.40
        //   2. Song 10 (+1.75, unpatched -> newlyTouched=2), rem=2.65
        //   3. Song 9  (+12.00, ALREADY PATCHED -> newlyTouched stays 2!), rem=-9.35 <= 0
        // Total MaxAjcCharts = 1 + 2 = 3 (Song 9 NOT double-counted!)
        // Rule 1: Song 9 ajcGain = 14.0 >= 7.40 -> rawMinAjc = 1, MissingRankChartCount = 1 -> MinAjcCharts = 1!
        var songs = Enumerable.Range(1, 11).Select(i => MakeSong(i, $"Track {i}", ("MASTER", 14.0))).ToList();
        var scores = new Dictionary<(long, int), ChunithmScore>();
        for (var i = 1; i <= 8; i++)
            scores[(i, 3)] = new ChunithmScore { Id = i, LevelIndex = 3, Constant = 14.0m, Achievement = 1_010_000, Fc = "alljusticecritical" };
        scores[(9, 3)] = new ChunithmScore { Id = 9, LevelIndex = 3, Constant = 14.0m, Achievement = 980_000, Fc = "" };
        scores[(10, 3)] = new ChunithmScore { Id = 10, LevelIndex = 3, Constant = 14.0m, Achievement = 1_009_000, Fc = "alljustice" };
        scores[(11, 3)] = new ChunithmScore { Id = 11, LevelIndex = 3, Constant = 14.0m, Achievement = 1_009_500, Fc = "alljustice" };

        var report = ChunithmOpHowTo.Analyze(songs, scores, 16.50m);
        var plan = report.NextTier!;

        Assert.Multiple(() =>
        {
            Assert.That(plan.Tier.Id, Is.EqualTo(ChunithmPossessionTierId.Platinum));
            Assert.That(plan.MissingRankChartCount, Is.EqualTo(1));
            Assert.That(plan.OpNeeded, Is.EqualTo(7.40).Within(1e-6));
            Assert.That(plan.MinAjcCharts, Is.EqualTo(1));
            Assert.That(plan.MaxAjcCharts, Is.EqualTo(3), "已补分的 Song 9 在 Step B 再次被累加时不得重复计数");

            // Rule 3 (deduct 0.25 per song -> songMaxNonAjcOp = 84.75):
            // Song 9 ajGain = 84.75 - 71.00 = 13.75 >= 7.40 -> MinAjCharts = 1
            // Post-patch non-AJC gains: Song 11 = 0.75, Song 10 = 1.50, Song 9 = 11.75
            // Step B: Song 11 (+0.75, new=1, rem=4.65), Song 10 (+1.50, new=2, rem=3.15), Song 9 (+11.75, patched, rem<=0) -> MaxAjCharts = 3
            Assert.That(plan.CanReachWithoutAjc, Is.True);
            Assert.That(plan.MinAjCharts, Is.EqualTo(1));
            Assert.That(plan.MaxAjCharts, Is.EqualTo(3));
        });
    }

    [Test]
    public void Rule3_Deducts_025_Per_Song_And_Detects_Unreachable_Without_Ajc()
    {
        // 10 songs, constant 14.0 -> MaxOp = 85.0 each, TotalMaxOp = 850.0
        // RainbowExtreme requires 99.75% = 847.875, all >= SSS (1,007,500), Rating >= 17.00
        // All 10 songs currently at 1,009,000 AJ (OP = 83.25 each -> 832.50 = 97.94% -> Wait, let's make Rainbow achieved first!)
        // Wait: Rainbow requires 99.50% = 845.75!
        // Put 10 songs at 1,009,800 AJ:
        //   GetOpS(14.0, 1009800): cells = floor(2300 / (10/3)) = 690 -> 80 + 690*0.005 = 83.45; + AJ 1.0 = 84.45
        //   10 * 84.45 = 844.50 (99.35% < 99.50%).
        // Put 10 songs at 1,009,900 AJ:
        //   cells = floor(2400 / (10/3)) = 720 -> 80 + 3.60 = 83.60; + AJ 1.0 = 84.60
        //   10 * 84.60 = 846.00 (99.53% >= 99.50% -> Rainbow achieved! < 99.75% = 847.875 -> NextTier = RainbowExtreme!)
        //   OpNeeded = 847.875 - 846.00 = 1.875
        //   AJC headroom per song = 85.00 - 84.60 = 0.40 -> total = 4.00 >= 1.875 -> MinAjcCharts = 5 (5*0.40 = 2.00 >= 1.875), MaxAjcCharts = 5
        //   Non-AJC headroom per song = (85.00 - 0.25) - 84.60 = 0.15 -> total = 1.50 < 1.875 -> UNREACHABLE without AJC!
        var songs = Enumerable.Range(1, 10).Select(i => MakeSong(i, $"Boss {i}", ("MASTER", 14.0))).ToList();
        var scores = songs.ToDictionary(
            s => (s.Id, 3),
            s => new ChunithmScore { Id = s.Id, LevelIndex = 3, Constant = 14.0m, Achievement = 1_009_900, Fc = "alljustice" });

        var report = ChunithmOpHowTo.Analyze(songs, scores, 17.20m);
        var plan = report.NextTier!;

        Assert.Multiple(() =>
        {
            Assert.That(report.AchievedTiers.Select(t => t.Id), Does.Contain(ChunithmPossessionTierId.Rainbow));
            Assert.That(plan.Tier.Id, Is.EqualTo(ChunithmPossessionTierId.RainbowExtreme));
            Assert.That(plan.RatingMet, Is.True);
            Assert.That(plan.MissingRankChartCount, Is.EqualTo(0));
            Assert.That(plan.OpNeeded, Is.EqualTo(1.875).Within(1e-6));
            Assert.That(plan.MinAjcCharts, Is.EqualTo(5));
            Assert.That(plan.MaxAjcCharts, Is.EqualTo(5));
            Assert.That(plan.CanReachWithoutAjc, Is.False, "每曲扣 0.25 后总上限 847.50 < 目标 847.875，不可仅靠不 AJC 达成");
            Assert.That(plan.MinAjCharts, Is.Null);
            Assert.That(plan.MaxAjCharts, Is.Null);
            Assert.That(report.FormatSummaryText(), Does.Contain("仅靠不 AJC 无法达到"));
        });
    }

    [Test]
    public void Rule3_Reachable_Case_Requires_Strictly_More_Charts_Due_To_025_Deduction()
    {
        // 10 songs of constant 14.0 (MaxOp = 85.0 each, TotalMaxOp = 850.0)
        // Rainbow = 99.50% = 845.75 (all >= SS, Rating >= 16.00)
        // Put 7 songs at AJC (85.0 * 7 = 595.0)
        // Put 3 songs at 1,009,600 AJ:
        //   cells = floor(2100 / (10/3)) = 630 -> 80 + 3.15 + 1.0 = 84.15 each -> 252.45
        // Wait: 595 + 252.45 = 847.45 (already > 845.75!). Let's put 6 AJC + 4 at 1,009,000 AJ (83.25 each):
        //   6*85.0 + 4*83.25 = 510 + 333 = 843.00 (99.18% -> Platinum achieved! NextTier = Rainbow 845.75, OpNeeded = 2.75)
        //   Per non-AJC song:
        //     ajcGain = 85.00 - 83.25 = 1.75 -> 2 songs give 3.50 >= 2.75 -> MinAjcCharts = 2, MaxAjcCharts = 2
        //     ajGain  = (85.00 - 0.25) - 83.25 = 1.50 -> 2 songs give 3.00 >= 2.75 (still 2).
        // Make OpNeeded = 3.25: use 5 AJC + 5 at 1,009,000 AJ (83.25 each):
        //   5*85.0 + 5*83.25 = 425 + 416.25 = 841.25 (98.97% < 99.0% Platinum -> use 12 songs!)
        // 12 songs (TotalMaxOp = 1020.0, Platinum = 1009.80, Rainbow = 1014.90):
        //   7 AJC (595.0) + 5 at 1,009,000 AJ (416.25) = 1011.25 (99.14% -> Platinum achieved! NextTier = Rainbow 1014.90)
        //   OpNeeded = 1014.90 - 1011.25 = 3.65? Wait:
        //     AJC: 1.75 * 2 = 3.50 < 3.65, 1.75 * 3 = 5.25 >= 3.65 (3)
        //     AJ:  1.50 * 2 = 3.00 < 3.65, 1.50 * 3 = 4.50 >= 3.65 (3)
        // Make OpNeeded = 3.20!
        //   Use 7 AJC (595.0) + 1 at 1,009,300 AJ (cells=540 -> 80+2.70+1.0=83.70) + 4 at 1,009,000 AJ (333.0) = 1011.70!
        //   OpNeeded = 1014.90 - 1011.70 = 3.20!
        //   AJC gains: [1.75, 1.75, 1.75, 1.75, 1.30] -> 2 * 1.75 = 3.50 >= 3.20 -> MinAjcCharts = 2!
        //   Non-AJC gains (-0.25): [1.50, 1.50, 1.50, 1.50, 1.05] -> 2 * 1.50 = 3.00 < 3.20, 3 * 1.50 = 4.50 >= 3.20 -> MinAjCharts = 3!
        //   MaxAjcCharts (ascending: 1.30 + 1.75 = 3.05 < 3.20, + 1.75 = 4.80) = 3!
        //   MaxAjCharts  (ascending: 1.05 + 1.50 = 2.55 < 3.20, + 1.50 = 4.05) = 3!
        var songs = Enumerable.Range(1, 12).Select(i => MakeSong(i, $"Track {i}", ("MASTER", 14.0))).ToList();
        var scores = new Dictionary<(long, int), ChunithmScore>();
        for (var i = 1; i <= 7; i++)
            scores[(i, 3)] = new ChunithmScore { Id = i, LevelIndex = 3, Constant = 14.0m, Achievement = 1_010_000, Fc = "alljusticecritical" };
        scores[(8, 3)] = new ChunithmScore { Id = 8, LevelIndex = 3, Constant = 14.0m, Achievement = 1_009_300, Fc = "alljustice" };
        for (var i = 9; i <= 12; i++)
            scores[(i, 3)] = new ChunithmScore { Id = i, LevelIndex = 3, Constant = 14.0m, Achievement = 1_009_000, Fc = "alljustice" };

        var report = ChunithmOpHowTo.Analyze(songs, scores, 16.50m);
        var plan = report.NextTier!;

        Assert.Multiple(() =>
        {
            Assert.That(plan.Tier.Id, Is.EqualTo(ChunithmPossessionTierId.Rainbow));
            Assert.That(plan.OpNeeded, Is.EqualTo(3.20).Within(1e-6));
            Assert.That(plan.MinAjcCharts, Is.EqualTo(2));
            Assert.That(plan.MaxAjcCharts, Is.EqualTo(3));
            Assert.That(plan.CanReachWithoutAjc, Is.True);
            Assert.That(plan.MinAjCharts, Is.EqualTo(3), "扣 0.25 后两首最多 +3.00 < 3.20，因此不 AJC 至少需要 3 张而非 2 张");
            Assert.That(plan.MaxAjCharts, Is.EqualTo(3));
        });
    }

    [Test]
    public void EmptyCatalog_And_OpAlreadyMet_Handle_Gracefully()
    {
        var emptyReport = ChunithmOpHowTo.Analyze([], null, 16.50m);
        var emptySummary = ChunithmOverPower.ComputePlayerOpSummary([], null, 16.50m);

        Assert.Multiple(() =>
        {
            Assert.That(emptyReport.CurrentOp, Is.EqualTo(0.0));
            Assert.That(emptyReport.MaxOp, Is.EqualTo(0.0));
            Assert.That(emptyReport.OpPercent, Is.EqualTo(0.0));
            Assert.That(emptyReport.MinRankAchieved, Is.EqualTo("NP"));
            Assert.That(emptyReport.AchievedTiers, Is.Empty);
            Assert.That(emptyReport.NextTier!.Tier.Id, Is.EqualTo(ChunithmPossessionTierId.Silver));
            Assert.That(emptySummary.CurrentTier, Is.Null);
            Assert.That(emptySummary.NextTier!.Id, Is.EqualTo(ChunithmPossessionTierId.Silver));
        });
    }

    [Test]
    public void Rule4_MultiChart_Master_And_Ultima_Uses_MaxConstant_For_MaxOp_And_BestPlayed_For_CurrentOp()
    {
        // Song 1 has EXPERT 11.5, MASTER 14.5 (MaxOp 87.5), ULTIMA 15.0 (MaxOp 90.0), and WE 15.5 (ignored!)
        // Player only played MASTER 14.5 at 1,009,000 AJ (OP = 85.75), ULTIMA unplayed (0)
        // Expected:
        // - ActiveSongCount = 1, TotalMuCharts = 2 (MASTER + ULTIMA)
        // - MaxOp = CalcMaxOverPower(15.0) = 90.0 (NOT 87.5 + 90.0, NOT 15.5!)
        // - CurrentOp = 85.75
        // - MissingRankChartCount for Silver (S = 975,000) = 1 (the unplayed ULTIMA chart!)
        var song = MakeSong(100, "Multi Chart Song",
            ("EXPERT", 11.5),
            ("MASTER", 14.5),
            ("ULTIMA", 15.0),
            ("WORLD'S END", 15.5));

        var scores = new Dictionary<(long, int), ChunithmScore>
        {
            [(100, 3)] = new() { Id = 100, LevelIndex = 3, Constant = 14.5m, Achievement = 1_009_000, Fc = "alljustice" }
        };

        var report = ChunithmOpHowTo.Analyze([song], scores, 16.50m);
        var summary = ChunithmOverPower.ComputePlayerOpSummary([song], scores, 16.50m);

        Assert.Multiple(() =>
        {
            Assert.That(report.ActiveSongCount, Is.EqualTo(1));
            Assert.That(report.TotalMuCharts, Is.EqualTo(2));
            Assert.That(report.MaxOp, Is.EqualTo(90.00).Within(1e-9), "同曲多谱面最大 OP 应取最高可游玩 M/U 定数 15.0，忽略 WE 15.5");
            Assert.That(report.CurrentOp, Is.EqualTo(85.75).Within(1e-9));
            Assert.That(report.MinRankAchieved, Is.EqualTo("NP"), "ULTIMA 未游玩，最低评级应为 NP");
            Assert.That(report.RankCounts.Played, Is.EqualTo(1));
            Assert.That(report.RankCounts.SssPlus, Is.EqualTo(1));
            Assert.That(report.RankCounts.Aj, Is.EqualTo(1));
            Assert.That(report.NextTier!.Tier.Id, Is.EqualTo(ChunithmPossessionTierId.Silver));
            Assert.That(report.NextTier.MissingRankChartCount, Is.EqualTo(1));
            Assert.That(report.NextTier.SampleMissingCharts[0].LevelIdx, Is.EqualTo(4));
            Assert.That(report.NextTier.SampleMissingCharts[0].LevelName, Is.EqualTo("ULTIMA"));

            Assert.That(summary.MaxOp, Is.EqualTo(90.00).Within(1e-9));
            Assert.That(summary.CurrentOp, Is.EqualTo(85.75).Within(1e-9));
            Assert.That(summary.MissingRankChartsToNextTier, Is.EqualTo(1));
        });

        // Now player clears ULTIMA 15.0 at 975,000 (S, OP = 75.00 < MASTER's 85.75) -> CurrentOp stays 85.75, Silver achieved!
        scores[(100, 4)] = new ChunithmScore { Id = 100, LevelIndex = 4, Constant = 15.0m, Achievement = 975_000, Fc = "" };
        var afterUltS = ChunithmOpHowTo.Analyze([song], scores, 16.50m);
        Assert.Multiple(() =>
        {
            Assert.That(afterUltS.CurrentOp, Is.EqualTo(85.75).Within(1e-9), "ULTIMA OP(75.00) 低于 MASTER OP(85.75) 时，曲目当前 OP 保持取最高者");
            Assert.That(afterUltS.MinRankAchieved, Is.EqualTo("S"));
            Assert.That(afterUltS.AchievedTiers.Select(t => t.Id), Is.EqualTo(new[] { ChunithmPossessionTierId.Silver }));
            Assert.That(afterUltS.NextTier!.Tier.Id, Is.EqualTo(ChunithmPossessionTierId.Gold));
        });
    }

    [Test]
    public void SampleMissingCharts_Takes_Top3_Closest_To_Target()
    {
        var songs = Enumerable.Range(1, 5).Select(i => MakeSong(i, $"Song {i}", ("MASTER", 14.0))).ToList();
        var scores = new Dictionary<(long, int), ChunithmScore>
        {
            [(1, 3)] = new() { Id = 1, LevelIndex = 3, Constant = 14.0m, Achievement = 900_000 },
            [(2, 3)] = new() { Id = 2, LevelIndex = 3, Constant = 14.0m, Achievement = 974_500 }, // closest!
            [(3, 3)] = new() { Id = 3, LevelIndex = 3, Constant = 14.0m, Achievement = 970_000 }, // 3rd closest
            [(4, 3)] = new() { Id = 4, LevelIndex = 3, Constant = 14.0m, Achievement = 973_000 }, // 2nd closest
            // Song 5 unplayed (0) -> farthest
        };

        var report = ChunithmOpHowTo.Analyze(songs, scores, 16.50m);
        var plan = report.NextTier!;

        Assert.Multiple(() =>
        {
            Assert.That(plan.MissingRankChartCount, Is.EqualTo(5));
            Assert.That(plan.SampleMissingCharts, Has.Count.EqualTo(3));
            Assert.That(plan.SampleMissingCharts.Select(c => c.SongId), Is.EqualTo(new long[] { 2, 4, 3 }));
            Assert.That(report.FormatSummaryText(), Does.Contain("「Song 2」「Song 4」「Song 3」等 5 张谱面"));
        });
    }

    #endregion

    #region 5. ChunithmLineCalculator

    [Test]
    public void LineCalculator_Computes_Exact_Rating_And_Op_Milestones_For_14_5()
    {
        var table = ChunithmLineCalculator.Calculate(14.5m);
        var byLabel = table.Milestones.ToDictionary(m => m.Label);

        Assert.Multiple(() =>
        {
            Assert.That(table.Constant, Is.EqualTo(14.5m));
            Assert.That(table.MaxRating, Is.EqualTo(16.65m));
            Assert.That(table.MaxOverPower, Is.EqualTo(87.50).Within(1e-9));
            Assert.That(table.Milestones.Select(m => m.Label),
                Is.EqualTo(new[] { "S", "S+", "SS", "SS+", "SSS", "SSS+", "AJ", "AJC" }));

            Assert.That(byLabel["S"].Rating, Is.EqualTo(14.50m));
            Assert.That(byLabel["S"].OverPower, Is.EqualTo(72.50).Within(1e-9));

            Assert.That(byLabel["S+"].Rating, Is.EqualTo(15.10m));
            Assert.That(byLabel["S+"].OverPower, Is.EqualTo(75.50).Within(1e-9));

            Assert.That(byLabel["SS"].Rating, Is.EqualTo(15.50m));
            Assert.That(byLabel["SS"].OverPower, Is.EqualTo(77.50).Within(1e-9));

            Assert.That(byLabel["SS+"].Rating, Is.EqualTo(16.00m));
            Assert.That(byLabel["SS+"].OverPower, Is.EqualTo(80.00).Within(1e-9));

            Assert.That(byLabel["SSS"].Rating, Is.EqualTo(16.50m));
            Assert.That(byLabel["SSS"].OverPower, Is.EqualTo(82.50).Within(1e-9));

            Assert.That(byLabel["SSS+"].Rating, Is.EqualTo(16.65m));
            Assert.That(byLabel["SSS+"].OverPower, Is.EqualTo(84.75).Within(1e-9));

            Assert.That(byLabel["AJ"].Rating, Is.EqualTo(16.65m));
            Assert.That(byLabel["AJ"].OverPower, Is.EqualTo(85.75).Within(1e-9));

            Assert.That(byLabel["AJC"].Rating, Is.EqualTo(16.65m));
            Assert.That(byLabel["AJC"].OverPower, Is.EqualTo(87.50).Within(1e-9));
            Assert.That(byLabel["AJC"].OpPercent, Is.EqualTo(100.0).Within(1e-9));

            var reply = table.FormatReplyText();
            Assert.That(reply, Does.Contain("定数 14.5 分数线"));
            Assert.That(reply, Does.Contain("87.50"));
            Assert.That(reply, Does.Contain("16.65"));
            Assert.That(reply, Does.Not.Contain("**"), "QQ 纯文本回复不得包含 Markdown 语法");
        });
    }

    [Test]
    public void LineCalculator_Validates_Constant_Range_And_String_Parsing()
    {
        Assert.Multiple(() =>
        {
            Assert.That(ChunithmLineCalculator.TryCalculate("14.5", out var valid), Is.True);
            Assert.That(valid, Is.Not.Null);
            Assert.That(valid!.Constant, Is.EqualTo(14.5m));

            Assert.That(ChunithmLineCalculator.TryCalculate("0.5", out _), Is.False);
            Assert.That(ChunithmLineCalculator.TryCalculate("16.5", out _), Is.False);
            Assert.That(ChunithmLineCalculator.TryCalculate("abc", out _), Is.False);
            Assert.That(ChunithmLineCalculator.TryCalculate("", out _), Is.False);
            Assert.Throws<ArgumentOutOfRangeException>(() => ChunithmLineCalculator.Calculate(0.5m));
            Assert.Throws<ArgumentOutOfRangeException>(() => ChunithmLineCalculator.Calculate(17.0m));
        });
    }

    #endregion

    #region Helpers

    private static ChunithmSong MakeSong(long id, string title, params (string DiffName, double Constant)[] charts)
    {
        dynamic obj = new ExpandoObject();
        obj.Id = id;
        obj.Title = title;
        obj.Artist = "Test Artist";
        obj.Genre = "ORIGINAL";
        obj.Version = "CHUNITHM VERSE";
        obj.Beatmaps = Array.Empty<object>();

        var song = new ChunithmSong(obj);
        foreach (var (diffName, constant) in charts)
        {
            song.AddDifficulty(FormatLevel(constant), constant, "Charter", diffName, 1000, "", "180");
        }

        return song;
    }

    private static ChunithmSong MakeDivingFishSong(long id, string title, double[] constants)
    {
        dynamic obj = new ExpandoObject();
        obj.id = id;
        obj.title = title;
        dynamic basicInfo = new ExpandoObject();
        basicInfo.artist = "DF Artist";
        basicInfo.genre = "ORIGINAL";
        basicInfo.from = "CHUNITHM VERSE";
        basicInfo.bpm = 180;
        obj.basic_info = basicInfo;

        var levels = new List<string>();
        var ds = new List<double>();
        var charts = new List<dynamic>();
        foreach (var c in constants)
        {
            levels.Add(FormatLevel(c));
            ds.Add(c);
            dynamic ch = new ExpandoObject();
            ch.charter = "-";
            ch.combo = 1000L;
            charts.Add(ch);
        }

        obj.level = levels;
        obj.ds = ds;
        obj.charts = charts;

        return new ChunithmSong(obj, ChunithmSong.DataSource.DivingFish);
    }

    private static string FormatLevel(double constant)
    {
        if (constant <= 0) return "?";
        var whole = (int)Math.Floor(constant);
        return constant - whole >= 0.5 ? $"{whole}+" : whole.ToString();
    }

    #endregion
}
