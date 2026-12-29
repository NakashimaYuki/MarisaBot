using System;
using System.Linq;
using Marisa.Plugin.Shared.MaiMaiDx;
using NUnit.Framework;

namespace Marisa.Plugin.Test;

[Category("Ma2Offline")]
public class Ma2PatternPlanTest
{
    [Test]
    public void AllPresetsHaveVersionedExecutableDefinitions()
    {
        var doc = Ma2Document.Parse("TAP 0 0 0\nTAP 0 12 1");
        foreach (var preset in Enum.GetValues<PatternPreset>())
        {
            var plan = new Ma2PatternPlan(preset);
            Assert.That(plan.Validate(), Is.Empty);
            Assert.That(plan.Version, Does.EndWith("@1"));
            Assert.That(Ma2Matcher.MatchChart(doc, plan).Coverage.Complete, Is.True, preset.ToString());
        }
        Assert.That(new Ma2PatternPlan(PatternPreset.SpinFamily).Version, Is.EqualTo("spin_family@1"));
        Assert.That(Ma2PatternPlan.TryParse("""{"preset":"slide_16_1"}""", out var slide, out _), Is.True);
        Assert.That(slide!.Preset, Is.EqualTo(PatternPreset.Slide16_1));
    }

    [Test]
    public void TypedStepsRoundTripBothBranches()
    {
        const string json = """
            {"where":[
                {"op":"slide","shape":"SI_","flags":["body_break","branch"],"tests":[{"field":"chain_depth","cmp":"ge","value":1}]},
                {"op":"frame","link":"during_wait","channel":"buttons"},
                {"op":"touch_run","branch":2,"flags":["inward"],"divs":[96],"min_steps":2,"channel":"all"}
            ]}
            """;
        Assert.That(Ma2PatternPlan.TryParse(json, out var plan, out var errors), Is.True, string.Join(", ", errors));
        Assert.That(plan!.Where![0].Tests!.Single().Field, Is.EqualTo(NumericField.ChainDepth));
        Assert.That(plan.Where[1].Link, Is.EqualTo(PatternLink.DuringWait));
        Assert.That(plan.Where[2].Branch, Is.EqualTo(2));
    }

    [TestCase("""{}""")]
    [TestCase("""{"preset":"unknown"}""")]
    [TestCase("""{"preset":"spin_family","where":[{"op":"frame"}]}""")]
    [TestCase("""{"where":[]}""")]
    [TestCase("""{"where":[{}]}""")]
    [TestCase("""{"where":[{"op":"tap"}]}""")]
    [TestCase("""{"where":[{"op":"rotate","branch":4}]}""")]
    [TestCase("""{"where":[{"op":"rotate","width":9}]}""")]
    [TestCase("""{"where":[{"op":"rotate","link":"next"}]}""")]
    [TestCase("""{"where":[{"op":"rotate","dir":"same"}]}""")]
    [TestCase("""{"where":[{"op":"rotate","nr":1}]}""")]
    [TestCase("""{"where":[{"op":"frame"},{"op":"frame"}]}""")]
    [TestCase("""{"where":[{"op":"rotate","reps":[8]}]}""")]
    [TestCase("""{"where":[{"op":"rotate","divs":[32,16],"reps":[4]}]}""")]
    [TestCase("""{"where":[{"op":"sequence","groups":["1+9"]}]}""")]
    [TestCase("""{"where":[{"op":"frame"},{"op":"frame","link":"during_wait"}]}""")]
    [TestCase("""{"where":[{"op":"slide","shape":"invalid"}]}""")]
    [TestCase("""{"where":[{"op":"frame","tests":[{"field":"shoot_ms","cmp":"ge","value":0}]}]}""")]
    [TestCase("""{"where":[{"op":"hold","tests":[{"field":"hold_ms","value":0}]}]}""")]
    [TestCase("""{"where":[{"op":"rotate","flags":["chain"]}]}""")]
    public void RejectInvalidPlans(string json)
    {
        Assert.That(Ma2PatternPlan.TryParse(json, out var plan, out var errors), Is.False);
        Assert.That(plan, Is.Null);
        Assert.That(errors, Is.Not.Empty);
    }

    [Test]
    public void InvalidQueryIsNotAZeroMatch()
    {
        var result = Ma2Matcher.MatchChart(Ma2Document.Parse("TAP 0 0 1"), new(PatternPreset.Fan, []));
        Assert.That(result.Status, Is.EqualTo(EvidenceStatus.Invalid));
        Assert.That(result.Coverage.Complete, Is.False);
    }
}
