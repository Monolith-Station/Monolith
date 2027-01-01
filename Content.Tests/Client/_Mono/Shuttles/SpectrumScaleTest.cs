using System.Numerics;
using Content.Client._Mono.Shuttles.UI;
using Content.Shared._Mono.Drill;
using NUnit.Framework;
using Robust.Shared.GameObjects;

namespace Content.Tests.Client._Mono.Shuttles;

[TestFixture]
public sealed class SpectrumScaleTest
{
    [TestCase(0.001f)]
    [TestCase(0.008f)]
    [TestCase(0.042f)]
    [TestCase(0.148f)]
    [TestCase(0.325f)]
    [TestCase(0.85f)]
    [TestCase(1f)]
    public void AxisMeasuresConcentrationFromZero(float peak)
    {
        var scale = new SpectrumScale(peak);
        var ceiling = scale.Step * scale.Divisions;
        Assert.That(scale.Divisions, Is.InRange(1, 8));
        Assert.That(ceiling, Is.InRange(peak * 100f, 100f));
        Assert.That(scale.Height(0), Is.Zero);
        Assert.That(scale.Height(peak) * ceiling, Is.EqualTo(peak * 100f).Within(0.0001f));
        Assert.That(scale.Height(peak / 2), Is.EqualTo(scale.Height(peak) / 2));
    }

    [TestCase(0.02f, 0.2f)]
    [TestCase(0.3f, 0.1f)]
    public void NeitherChannelGetsAHeightBonus(float surface, float buried)
    {
        var sweep = new SpectrumSweep();
        sweep.Sample(new SurveyReadout
        {
            Surface = [new SurfaceReading("iron", 2, surface)],
            Marks = [new SeamMark([Vector2.One], [Vector2.Zero], "coal", buried)],
        });

        var iron = sweep.Surface[sweep.Bands[0].SurfaceBin];
        var coal = sweep.Buried[sweep.Bands[1].BuriedBin];
        Assert.That(iron / coal, Is.EqualTo(surface / buried).Within(0.0001f));
    }

    [Test]
    public void SharedMineralHasTwoVisiblePeaksWithoutAddingPocketGrades()
    {
        var sweep = new SpectrumSweep();
        sweep.Sample(new SurveyReadout
        {
            Surface = [new SurfaceReading("iron", 3, 0.148f)],
            Marks =
            [
                new SeamMark([Vector2.Zero], [Vector2.UnitX], "iron", 0.148f),
                new SeamMark([Vector2.One], [Vector2.UnitY], "iron", 0.148f),
            ],
        });

        Assert.That(sweep.Bands, Has.Count.EqualTo(1));
        var band = sweep.Bands[0];
        var peak = sweep.Scale.Height(0.148f);
        Assert.That(sweep.Surface[band.SurfaceBin], Is.EqualTo(peak));
        Assert.That(sweep.Buried[band.BuriedBin], Is.EqualTo(peak));
        Assert.That(sweep.Buried[band.SurfaceBin], Is.LessThan(peak));
        Assert.That(sweep.Surface[band.BuriedBin], Is.LessThan(peak));
    }

    [Test]
    public void RemovingStrongestReturnRescalesWithoutMovingOtherBands()
    {
        var sweep = new SpectrumSweep();
        var survey = new SurveyReadout
        {
            Asteroid = new NetEntity(14),
            Surface = [new SurfaceReading("quartz", 1, 0.04f)],
            Marks = [new SeamMark([Vector2.One], [Vector2.Zero], "coal", 0.2f)],
        };
        sweep.Sample(survey);
        var bin = sweep.Bands[0].SurfaceBin;
        var first = sweep.Surface[bin];
        survey.Marks = [];
        sweep.Sample(survey);
        Assert.That(sweep.HasBuried, Is.False);
        Assert.That(sweep.Bands[0].SurfaceBin, Is.EqualTo(bin));
        Assert.That(sweep.Surface[bin], Is.GreaterThan(first));

        sweep.Sample(new SurveyReadout { Status = SurveyStatus.Lost });
        Assert.That(sweep.Bands, Is.Empty);
        Assert.That(sweep.Scale.Divisions, Is.Zero);
        Assert.That(sweep.Scale.Height(0), Is.Zero);
    }
}
