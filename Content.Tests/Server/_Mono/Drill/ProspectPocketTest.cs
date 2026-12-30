using System.Collections.Generic;
using System.Numerics;
using Content.Server._Mono.Drill;
using Content.Shared.Mining;
using NUnit.Framework;
using Robust.Shared.GameObjects;
using Robust.Shared.Maths;
using Robust.Shared.Prototypes;

namespace Content.Tests.Server._Mono.Drill;

[TestFixture]
public sealed class ProspectPocketTest
{
    private static ProspectRock Rock(int id) => new(new EntityUid(id), new Vector2(0.5f, id - 1.5f));

    private static ProspectPocket Pocket() => new(new EntityUid(1),
        [Rock(2), Rock(3), Rock(4), Rock(5)], [Rock(6), Rock(7)], "NFOreSteel");

    private static ProspectableAsteroidComponent Settings() => new() { MinDepth = 4, MaxDepth = 6, MaxVeins = 3, MaxOffsets = 2 };

    [Test]
    public void ActiveRoutesReserveTheirStepsVeinsAndFlanks()
    {
        var asteroid = Settings();
        var pocket = Pocket();
        pocket.Flanks.Add(Rock(8));
        asteroid.Pockets = [pocket];
        Assert.That(asteroid.Reserved(Rock(2)), Is.True);
        Assert.That(asteroid.Reserved(Rock(4)), Is.True);
        Assert.That(asteroid.Reserved(Rock(6)), Is.True);
        Assert.That(asteroid.Reserved(Rock(8)), Is.True);
        Assert.That(asteroid.Reserved(Rock(9)), Is.False);
        pocket.Collapse();
        Assert.That(asteroid.Reserved(Rock(6)), Is.False);
        Assert.That(asteroid.Reserved(Rock(8)), Is.False);
    }

    [Test]
    public void OreBesideANotchIsExposedEvenWhenItIsntOutermost()
    {
        var rim = new ProspectRim();
        var tile = new Vector2i(0, 0);
        foreach (var x in new[] { -1, 0, 2 })
            rim.Add(new ProspectRock(new EntityUid(x + 5), new Vector2(x + 0.5f, 0.5f)));
        rim.Add(new ProspectRock(new EntityUid(8), new Vector2(0.5f, -0.5f)));
        rim.Add(new ProspectRock(new EntityUid(9), new Vector2(0.5f, 1.5f)));
        Assert.That(rim.Enclosed(tile), Is.False);
        rim.Add(new ProspectRock(new EntityUid(10), new Vector2(1.5f, 0.5f)));
        Assert.That(rim.Enclosed(tile), Is.True);
        rim.Clear();
        Assert.That(rim.Enclosed(tile), Is.False);
    }

    [Test]
    public void LaserInterleavesDirectionsBeforeRepeatingASweep()
    {
        var laser = new LaserProspectorComponent { Range = 8, ScanRays = 12 };
        var offsets = new HashSet<float>();
        for (var i = 0; i < 5; i++)
        {
            var (rays, offset) = laser.NextSweep();
            Assert.That(rays, Is.EqualTo(12));
            Assert.That(offsets.Add(offset), Is.True);
            Assert.That(offset, Is.EqualTo(i / 5f));
        }
        Assert.That(laser.NextSweep().Offset, Is.Zero);
    }

    [Test]
    public void RimSpreadsEntriesAndSkipsInteriorRocks()
    {
        var rim = new ProspectRim();
        var pockets = new List<ProspectPocket>();
        for (var x = 0; x < 5; x++)
        for (var y = 0; y < 5; y++)
            rim.Add(new ProspectRock(new EntityUid(2 + x * 5 + y), new Vector2(x + 0.5f, y + 0.5f)));
        rim.Prepare();
        var origin = new Vector2(2.5f, -1f);
        Assert.That(rim.TryNext(pockets, origin, out var first), Is.True);
        Assert.That(first.Rock.Position, Is.EqualTo(new Vector2(2.5f, 0.5f)));
        Assert.That(first.Inward, Is.EqualTo(new Vector2i(0, 1)));
        pockets.Add(new ProspectPocket(new EntityUid(1), [first.Rock], [Rock(29)], "NFOreCoal"));
        Assert.That(rim.TryNext(pockets, origin, out var second), Is.True);
        Assert.That(second.Rock.Position.Y, Is.EqualTo(4.5f));
        var count = 2;
        while (rim.TryNext(pockets, origin, out var edge))
        {
            var outside = edge.Rock.Position - edge.Inward;
            Assert.That(outside.X < 0 || outside.Y < 0 || outside.X >= 5 || outside.Y >= 5, Is.True);
            count++;
        }
        Assert.That(count, Is.EqualTo(20));
        rim.Clear();
        rim.Prepare();
        Assert.That(rim.TryNext(pockets, origin, out _), Is.False);
    }

    [Test]
    public void BarrenFirstFaceStillFindsAnEntryOnTheFarSide()
    {
        var rim = new ProspectRim();
        var cells = new Dictionary<Vector2i, ProspectCell>();
        for (var y = 0; y <= 9; y++)
        {
            var rock = Rock(y + 2);
            rim.Add(rock);
            cells[rock.Position.Floored()] = new ProspectCell(rock, y == 3 ? "NFOreCoal" : null);
        }
        foreach (var x in new[] { -1, 1 })
        {
            var wall = new ProspectRock(new EntityUid(15 + x), new Vector2(x + 0.5f, 3.5f));
            rim.Add(wall);
            cells[wall.Position.Floored()] = new ProspectCell(wall, null);
        }
        rim.Prepare();
        Assert.That(rim.Enclosed(new Vector2i(0, 3)), Is.True);
        ProspectCell? At(Vector2i tile) => cells.TryGetValue(tile, out var cell) ? cell : null;
        var origin = new Vector2(0.5f, -2f);
        var settings = Settings();
        var grid = new EntityUid(1);
        Assert.That(ProspectPocket.Find(grid, Rock(2), origin, settings, At), Is.Null);
        var pockets = new List<ProspectPocket>();
        while (rim.TryNext(pockets, origin, out var edge))
        {
            if (ProspectPocket.Find(grid, edge.Rock, edge.Rock.Position - edge.Inward, settings, At) is { } pocket)
                pockets.Add(pocket);
        }
        Assert.That(pockets, Has.Count.EqualTo(1));
        Assert.That(pockets[0].Support, Is.EqualTo(Rock(11)));
    }

    [TestCase(1, 1)]
    [TestCase(-1, -1)]
    [TestCase(1, -1)]
    [TestCase(-1, 1)]
    public void OffsetsFollowSolidRockAndStopPiercingAtCorners(int first, int second)
    {
        var cells = new Dictionary<Vector2i, ProspectCell>();
        var end = first + second;
        Vector2i[] route = [new(0, 0), new(0, 1), new(first, 1), new(first, 2), new(first, 3), new(end, 3), new(end, 4)];
        for (var i = 0; i < route.Length; i++)
        {
            var rock = new ProspectRock(new EntityUid(i + 2), (Vector2) route[i] + new Vector2(0.5f));
            cells[route[i]] = new ProspectCell(rock, null);
        }
        cells[new Vector2i(end, 5)] = new(new ProspectRock(new EntityUid(10), new Vector2(end + 0.5f, 5.5f)), "NFOreCoal");
        ProspectCell? At(Vector2i tile) => cells.TryGetValue(tile, out var cell) ? cell : null;
        var settings = Settings();
        var origin = new Vector2(0.5f, -10);
        var pocket = ProspectPocket.Find(new EntityUid(1), Rock(2), origin, settings, At);
        Assert.That(pocket, Is.Not.Null);
        Assert.That(pocket!.Steps.Length, Is.EqualTo(route.Length));
        for (var i = 0; i < route.Length; i++)
        {
            Assert.That(pocket.Support.Position.Floored(), Is.EqualTo(route[i]));
            Assert.That(pocket.StopsPiercing(pocket.Support.Uid), Is.EqualTo(i is 1 or 2 or 4 or 5 or 6));
            Assert.That(pocket.Gather(pocket.Support.Uid, new EntityUid(11), true), Is.True);
            Assert.That(pocket.TrySettle(out _), Is.True);
        }
        Assert.That(pocket.Spent, Is.True);
        settings.MaxOffsets = 1;
        Assert.That(ProspectPocket.Find(new EntityUid(1), Rock(2), origin, settings, At), Is.Null);
    }

    [Test]
    public void BendsLeaveDrillClearanceAndNeitherStepsNorVeinsCountAsFlanks()
    {
        var cells = new Dictionary<Vector2i, ProspectCell>();
        for (var x = -2; x <= 3; x++)
        for (var y = 0; y <= 4; y++)
        {
            var rock = new ProspectRock(new EntityUid(10 + cells.Count), new Vector2(x + 0.5f, y + 0.5f));
            cells[new Vector2i(x, y)] = new ProspectCell(rock, null);
        }
        ProspectRock At(int x, int y) => cells[new Vector2i(x, y)].Rock;
        var pocket = new ProspectPocket(new EntityUid(1), [At(0, 0), At(0, 1), At(1, 1), At(1, 2), At(1, 3)], [At(1, 4)], "NFOreCoal");
        pocket.FindFlanks(new Vector2i(0, 1), cells);
        Assert.That(pocket.Flanks, Does.Contain(At(-2, 1)));
        Assert.That(pocket.Flanks, Does.Contain(At(3, 1)));
        Assert.That(pocket.Flanks, Does.Not.Contain(At(2, 1)));
        Assert.That(pocket.Flanks, Is.Unique);
        foreach (var flank in pocket.Flanks)
        foreach (var step in pocket.Steps)
            Assert.That(Vector2.DistanceSquared(flank.Position, step.Position), Is.GreaterThan(2));
    }

    [TestCase(1)]
    [TestCase(2)]
    [TestCase(3)]
    public void AllRoutesTogetherPayTwiceTheAsteroidIncludingTheirOrdinaryOre(int count)
    {
        var output = new Dictionary<ProtoId<OrePrototype>, (int Bundle, float Mean)>
        {
            ["NFOreSteel"] = (5, 15), ["NFOreCoal"] = (5, 15),
        };
        var pockets = new List<ProspectPocket> { Pocket() };
        if (count > 1)
            pockets.Add(new ProspectPocket(new EntityUid(1), [Rock(8), Rock(9), Rock(10), Rock(11), Rock(12)], [Rock(13)], "NFOreCoal"));
        if (count > 2)
            pockets.Add(new ProspectPocket(new EntityUid(1), [Rock(14), Rock(15), Rock(16), Rock(17)], [Rock(18), Rock(19), Rock(20)], "NFOreSteel"));

        const float total = 742.5f;
        var ordinary = count * 47.5f;
        ProspectPocket.Allocate(pockets, total, ordinary, 2f, output);
        var paid = ordinary;
        foreach (var pocket in pockets)
        {
            for (var i = 0; i < pocket.Veins.Length; i++)
                paid += pocket.BonusForVein(i) * output[pocket.Ore].Bundle;
        }
        Assert.That(paid, Is.EqualTo(total * 2f).Within(2.5f));
        if (count > 1)
        {
            Assert.That(pockets[1].BonusBundles, Is.GreaterThan(pockets[0].BonusBundles));
            var reward = pockets[1].BonusBundles;
            pockets[0].Collapse();
            Assert.That(pockets[1].BonusBundles, Is.EqualTo(reward));
        }
    }

    [TestCase(3, 12, 4)]
    [TestCase(1, 12, 12)]
    [TestCase(3, 24, 8)]
    [TestCase(1, 24, 24)]
    public void ShipHitsBuildUpBeforeRockBreaks(int power, int hardness, int hits)
    {
        var work = new RockWork();
        for (var i = 0; i < hits; i++)
        {
            Assert.That(work.Stage(hardness), Is.EqualTo(4 * i / hits));
            Assert.That(work.Hit(power, hardness), Is.EqualTo(i == hits - 1));
        }
    }

    [Test]
    public void ToolsCanFinishTheSameRockWithoutDamagingItsNeighbor()
    {
        var first = new RockWork();
        var second = new RockWork();
        Assert.That(first.Hit(3, 12), Is.False);
        for (var i = 0; i < 8; i++)
            Assert.That(first.Hit(1, 12), Is.False);
        Assert.That(second.Stage(12), Is.Zero);
        Assert.That(first.Hit(3, 12), Is.True);
    }

    [TestCase(false)]
    [TestCase(true)]
    public void ChippingAVeinSpoilsEvenAPendingCut(bool pending)
    {
        var pocket = Pocket();
        var tool = new EntityUid(8);
        Assert.That(pocket.Chip(pocket.Support.Uid, true), Is.True);
        if (pending)
            Assert.That(pocket.Gather(pocket.Support.Uid, tool), Is.True);
        Assert.That(pocket.Chip(pocket.Veins[1].Uid, true), Is.False);
        Assert.That(pocket.Gather(pocket.Support.Uid, tool), Is.False);
        Assert.That(pocket.TrySettle(out _), Is.False);
        Assert.That(pocket.Collapsed, Is.True);
    }

    [TestCase(1)]
    [TestCase(-1)]
    public void CrackCanTurnAlongTheSameMineral(int side)
    {
        var cells = new Dictionary<Vector2i, ProspectCell>();
        for (var i = 1; i < 4; i++)
            cells[new Vector2i(0, i)] = new(Rock(i + 2), null);
        cells[new Vector2i(0, 4)] = new(Rock(6), "NFOreSteel");
        cells[new Vector2i(0, 5)] = new(Rock(7), "NFOreCoal");
        cells[new Vector2i(side, 4)] = new(new ProspectRock(new EntityUid(8), new Vector2(0.5f + side, 4.5f)), "NFOreSteel");
        var pocket = ProspectPocket.Find(new EntityUid(1), Rock(2), new Vector2(0.5f, -10), Settings(),
            tile => cells.TryGetValue(tile, out var vein) ? vein : null);
        Assert.That(pocket!.Steps, Has.Length.EqualTo(4));
        Assert.That(pocket.Veins, Has.Length.EqualTo(2));
        Assert.That(pocket.Veins[1].Uid, Is.EqualTo(new EntityUid(8)));
    }

    [Test]
    public void ConcentrationUsesAllRockAndResetsBetweenAsteroids()
    {
        var sample = new ProspectSample();
        Assert.That(sample.Concentration("iron"), Is.Zero);
        sample.Add("iron");
        sample.Add(null);
        sample.Add("coal");
        sample.Add("iron");
        Assert.That(sample.Concentration("iron"), Is.EqualTo(0.5f));
        Assert.That(sample.Concentration("coal"), Is.EqualTo(0.25f));
        Assert.That(sample.Concentration("gold"), Is.Zero);
        sample.Reset();
        sample.Add("coal");
        Assert.That(sample.Concentration("iron"), Is.Zero);
        Assert.That(sample.Concentration("gold"), Is.Zero);
    }

    [TestCase(0, 1)]
    [TestCase(0, -1)]
    [TestCase(1, 0)]
    [TestCase(-1, 0)]
    public void DeepestIntactGroupFollowsTheFaceAndStopsAtConfiguredLimits(int x, int y)
    {
        var direction = new Vector2i(x, y);
        var support = new ProspectRock(new EntityUid(2), new Vector2(-3.5f, 6.5f));
        var origin = support.Position - (Vector2) direction * 12;
        var cells = new Dictionary<Vector2i, ProspectCell>();
        for (var i = 1; i <= 10; i++)
        {
            var position = support.Position + (Vector2) direction * i;
            cells.Add(position.Floored(), new ProspectCell(new ProspectRock(new EntityUid(i + 2), position), "NFOreSteel"));
        }
        ProspectCell? At(Vector2i tile) => cells.TryGetValue(tile, out var ore) ? ore : null;
        var pocket = ProspectPocket.Find(new EntityUid(1), support, origin, Settings(), At);
        Assert.That(pocket, Is.Not.Null);
        Assert.That(pocket!.Support, Is.EqualTo(support));
        Assert.That(pocket.Steps, Has.Length.EqualTo(6));
        Assert.That(pocket.Veins, Has.Length.EqualTo(3));
        Assert.That(pocket.Veins[0].Uid, Is.EqualTo(new EntityUid(8)));
        cells.Remove(support.Position.Floored() + direction * 2);
        Assert.That(ProspectPocket.Find(new EntityUid(1), support, origin, Settings(), At), Is.Null);
    }

    [TestCase(0)]
    [TestCase(1)]
    public void ExposedVeinCannotRegisterAsBuriedOnTheSameFace(int index)
    {
        var pocket = Pocket();
        Assert.That(pocket.BuriedOn([pocket.Support]), Is.True);
        Assert.That(pocket.BuriedOn([pocket.Support, pocket.Veins[index]]), Is.False);
        Assert.That(pocket.BuriedOn([pocket.Veins[index]]), Is.False);
        Assert.That(pocket.BuriedOn([]), Is.False);
        pocket.Invalidate();
        Assert.That(pocket.BuriedOn([pocket.Support]), Is.False);
    }

    [TestCase(false)]
    [TestCase(true)]
    public void MiningWeaponMustBeOnTheSurveyingShip(bool hasDrill)
    {
        var ship = new EntityUid(5);
        var drill = new EntityUid(6);
        var gun = new EntityUid(7);
        var survey = new ActiveSurveyComponent { Ship = ship, Drill = hasDrill ? drill : null };
        Assert.That(survey.CanCut(ship, gun, weapon: true), Is.True);
        Assert.That(survey.CanCut(new EntityUid(8), gun, weapon: true), Is.False);
        Assert.That(survey.CanCut(ship, gun, weapon: false), Is.False);
        Assert.That(survey.CanCut(ship, drill, weapon: false), Is.EqualTo(hasDrill));
    }

    [TestCase(true)]
    [TestCase(false)]
    public void OnlyLastCutPaysAndOnlyOnce(bool ship)
    {
        var pocket = Pocket();
        var tool = new EntityUid(10);
        for (var i = 0; i < pocket.Steps.Length; i++)
        {
            var support = pocket.Steps[i];
            Assert.That(pocket.Index, Is.EqualTo(i));
            Assert.That(pocket.Gather(support.Uid, tool, ship), Is.True);
            Assert.That(pocket.TrySettle(out var cutter), Is.True);
            Assert.That(cutter, Is.EqualTo(tool));
            Assert.That(pocket.Spent, Is.EqualTo(i == pocket.Steps.Length - 1));
            Assert.That(pocket.Collapsed, Is.False);
            Assert.That(pocket.TrySettle(out _), Is.False);
        }
        Assert.That(pocket.Gather(pocket.Support.Uid, tool, ship), Is.False);
    }

    [TestCase(true)]
    [TestCase(false)]
    public void ShipCanOvercutOneStepInEitherOrder(bool frontFirst)
    {
        var pocket = Pocket();
        var tool = new EntityUid(10);
        var front = pocket.Support.Uid;
        var next = pocket.Steps[1].Uid;
        if (frontFirst)
            Assert.That(pocket.Gather(front, tool, true), Is.True);
        Assert.That(pocket.Chip(next, true), Is.False);
        Assert.That(pocket.Gather(next, tool, true), Is.False);
        Assert.That(pocket.NextCleared, Is.True);
        Assert.That(pocket.Cleared(next), Is.True);
        if (!frontFirst)
            Assert.That(pocket.Gather(front, tool, true), Is.True);
        Assert.That(pocket.TrySettle(out _), Is.True);
        Assert.That(pocket.Index, Is.EqualTo(2));
        Assert.That(pocket.Cleared(front), Is.True);
        Assert.That(pocket.Cleared(next), Is.True);
        Assert.That(pocket.Spent, Is.False);
    }

    [TestCase(false)]
    [TestCase(true)]
    public void PiercingStopsWhenTheNextRockIsGoneOrWouldBeOre(bool overcut)
    {
        var pocket = Pocket();
        var gun = new EntityUid(10);
        Assert.That(pocket.StopsPiercing(pocket.Support.Uid), Is.False);
        if (overcut)
            pocket.Gather(pocket.Steps[1].Uid, gun, true);
        else
        {
            for (var i = 1; i < pocket.Steps.Length; i++)
            {
                pocket.Gather(pocket.Support.Uid, gun, true);
                Assert.That(pocket.TrySettle(out _), Is.True);
            }
        }

        Assert.That(pocket.StopsPiercing(pocket.Support.Uid), Is.True);
        Assert.That(pocket.StopsPiercing(pocket.Veins[0].Uid), Is.False);
        pocket.Collapse();
        Assert.That(pocket.StopsPiercing(pocket.Support.Uid), Is.False);
    }

    [TestCase(false)]
    [TestCase(true)]
    public void LastShipOvercutCanClearRockButNeverOre(bool chipVein)
    {
        var pocket = Pocket();
        var tool = new EntityUid(10);
        for (var i = 0; i < pocket.Steps.Length - 2; i++)
        {
            Assert.That(pocket.Gather(pocket.Support.Uid, tool, true), Is.True);
            Assert.That(pocket.TrySettle(out _), Is.True);
        }

        Assert.That(pocket.Gather(pocket.Steps[^1].Uid, tool, true), Is.False);
        Assert.That(pocket.Spent, Is.False);
        Assert.That(pocket.Gather(pocket.Support.Uid, tool, true), Is.True);
        if (chipVein)
            pocket.Chip(pocket.Veins[0].Uid, true);

        Assert.That(pocket.TrySettle(out _), Is.EqualTo(!chipVein));
        Assert.That(pocket.Collapsed, Is.EqualTo(chipVein));
        Assert.That(pocket.Spent, Is.True);
        Assert.That(pocket.TrySettle(out _), Is.False);
    }

    [TestCase(false, 1)]
    [TestCase(false, 2)]
    [TestCase(true, 2)]
    [TestCase(true, 3)]
    public void CuttingTooFarAheadRuinsThePocket(bool ship, int step)
    {
        var pocket = Pocket();
        Assert.That(pocket.Chip(pocket.Steps[step].Uid, ship), Is.False);
        Assert.That(pocket.Collapsed, Is.True);
        Assert.That(pocket.Gather(pocket.Support.Uid, new EntityUid(9), ship), Is.False);
        Assert.That(pocket.TrySettle(out _), Is.False);
    }

    [TestCase(0, true)]
    [TestCase(0, false)]
    [TestCase(1, true)]
    [TestCase(1, false)]
    public void SweepNeverPays(int vein, bool supportFirst)
    {
        var pocket = Pocket();
        var drill = new EntityUid(10);
        if (supportFirst)
            pocket.Gather(pocket.Support.Uid, drill, true);
        pocket.Gather(pocket.Veins[vein].Uid, drill, true);
        if (!supportFirst)
            pocket.Gather(pocket.Support.Uid, drill, true);
        Assert.That(pocket.TrySettle(out _), Is.False);
        Assert.That(pocket.Collapsed, Is.True);
    }

    [TestCase(0)]
    [TestCase(1)]
    public void TwoCuttersCannotShareACleanCut(int vein)
    {
        var pocket = Pocket();
        Assert.That(pocket.Gather(pocket.Support.Uid, new EntityUid(8)), Is.True);
        Assert.That(pocket.Gather(pocket.Veins[vein].Uid, new EntityUid(9)), Is.False);
        Assert.That(pocket.TrySettle(out _), Is.False);
    }

    [Test]
    public void OtherToolOrLostRockCancelsPendingCut()
    {
        var pocket = Pocket();
        var drill = new EntityUid(8);
        pocket.Gather(pocket.Support.Uid, drill);
        pocket.Gather(pocket.Veins[0].Uid, null);
        Assert.That(pocket.TrySettle(out _), Is.False);
        pocket = Pocket();
        pocket.Gather(pocket.Support.Uid, drill);
        pocket.Invalidate();
        Assert.That(pocket.TrySettle(out _), Is.False);
    }

    [Test]
    public void UnsurveyedSupportCannotBeReclaimed()
    {
        var pocket = Pocket();
        Assert.That(pocket.Gather(pocket.Support.Uid, null), Is.False);
        Assert.That(pocket.Gather(pocket.Support.Uid, new EntityUid(8)), Is.False);
        Assert.That(pocket.TrySettle(out _), Is.False);
    }
}
