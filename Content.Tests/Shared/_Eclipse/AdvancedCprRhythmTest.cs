using Content.Shared._Eclipse.AdvancedHealth;
using NUnit.Framework;

namespace Content.Tests.Shared._Eclipse;

[TestFixture]
public sealed class AdvancedCprRhythmTest
{
    [TestCase(0.50, 120)]
    [TestCase(0.60, 100)]
    [TestCase(0.72, 83)]
    public void DifferentPlayerTemposCount(double period, int rate)
    {
        var rhythm = new AdvancedCprRhythm();
        Assert.That(rhythm.Press(0), Is.True);
        Assert.That(rhythm.Release(0.22), Is.EqualTo(AdvancedCprFeedback.FindTempo));

        for (var i = 1; i <= AdvancedCprRhythm.TargetCompressions; i++)
        {
            Assert.That(rhythm.Press(i * period), Is.True);
            Assert.That(rhythm.Release(i * period + 0.22), Is.EqualTo(AdvancedCprFeedback.Good));
            Assert.That(rhythm.CompressionsPerMinute, Is.EqualTo(rate));
        }
    }

    [TestCase(0.22, 0.35, 0.20, AdvancedCprFeedback.TooFast)]
    [TestCase(0.22, 0.90, 0.20, AdvancedCprFeedback.TooSlow)]
    [TestCase(0.22, 0.60, 0.06, AdvancedCprFeedback.HoldLonger)]
    [TestCase(0.22, 0.60, 0.48, AdvancedCprFeedback.ReleaseSooner)]
    [TestCase(0.42, 0.50, 0.20, AdvancedCprFeedback.ReleaseBetween)]
    public void GivesFeedbackForPaceHoldAndRest(double firstHold, double secondPress, double secondHold,
        AdvancedCprFeedback expected)
    {
        var rhythm = new AdvancedCprRhythm();
        rhythm.Press(0);
        Assert.That(rhythm.Release(firstHold), Is.EqualTo(AdvancedCprFeedback.FindTempo));
        rhythm.Press(secondPress);
        Assert.That(rhythm.Release(secondPress + secondHold), Is.EqualTo(expected));
    }

    [Test]
    public void LearnsFasterPaceAndIgnoresDuplicateTransitions()
    {
        var rhythm = new AdvancedCprRhythm();
        Assert.That(rhythm.Release(0), Is.EqualTo(AdvancedCprFeedback.Ignored));
        Assert.That(rhythm.Press(0), Is.True);
        Assert.That(rhythm.Press(0.12), Is.False);
        Assert.That(rhythm.Release(0.22), Is.EqualTo(AdvancedCprFeedback.FindTempo));
        Assert.That(rhythm.Release(0.44), Is.EqualTo(AdvancedCprFeedback.Ignored));

        rhythm.Press(0.65);
        Assert.That(rhythm.Release(0.87), Is.EqualTo(AdvancedCprFeedback.Good));
        Assert.That(rhythm.CompressionsPerMinute, Is.EqualTo(92));
        rhythm.Press(1.15);
        Assert.That(rhythm.Release(1.37), Is.EqualTo(AdvancedCprFeedback.Good));
        Assert.That(rhythm.CompressionsPerMinute, Is.EqualTo(120));
    }
}
