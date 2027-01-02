using System;
using System.Numerics;
using Content.Server._Mono.Expeditions;
using Content.Server.NPC.Pathfinding;
using NUnit.Framework;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;
using Robust.Shared.Maths;

namespace Content.Tests.Server._Mono.Expeditions;

[TestFixture]
public sealed class ExpeditionRoamTest
{
    private static ExpeditionStair Ramp() =>
        new(new EntityUid(1), new EntityUid(2), new EntityUid(3), new Vector2i(148, 55), Vector2i.Left);

    [Test]
    public void PreferTheHallwayToAnotherStopAtTheCryopods()
    {
        var origin = new Vector2(-84.5f, 86.5f);
        var goal = new Vector2(54.5f, 35.5f);
        var pod = new Vector2(-83.5f, 88.5f);
        var exit = new Vector2(-87.5f, 73.5f);
        Assert.That(PathfindingSystem.PatrolScore(origin, exit, goal, null, 4),
            Is.LessThan(PathfindingSystem.PatrolScore(origin, pod, goal, null, 4)));
    }

    [Test]
    public void TransitKeepsTheRouteForStragglersWithoutOrderingAReturn()
    {
        var ramp = Ramp();
        var roam = new ExpeditionRoam(Vector2.Zero, new ExpeditionRoamSettings { TransitRamps = true, StairRange = 14 });
        roam.Transfer = ramp;
        roam.Crossed(ramp, TimeSpan.Zero);
        var later = TimeSpan.FromMinutes(1);
        Assert.That(roam.Route(ramp.From, later), Is.EqualTo(ramp));
        Assert.That(roam.Route(ramp.To, later), Is.Null);
        Assert.That(roam.Home, Is.EqualTo(ramp.Exit));

        var back = ramp.Reverse();
        Assert.That(roam.Backtracks(back), Is.True);
        Assert.That(roam.Backtracks(back with { Tile = back.Tile + Vector2i.Up }), Is.True);
        Assert.That(roam.Backtracks(back with { Tile = back.Tile + Vector2i.Up * 20 }), Is.False);
        roam.Crossed(back, later);
        Assert.That(roam.Route(ramp.From, later), Is.Null);
        Assert.That(roam.Route(ramp.To, later), Is.EqualTo(back));
    }

    [Test]
    public void TransitPreservesTheOperationTarget()
    {
        var ramp = Ramp();
        var target = new Vector2(54.5f, 35.5f);
        var roam = new ExpeditionRoam(target, new ExpeditionRoamSettings { TransitRamps = true })
        {
            ObjectiveFloor = ramp.From,
        };
        roam.Crossed(ramp, TimeSpan.Zero);
        Assert.That(roam.Home, Is.EqualTo(target));
        Assert.That(roam.Route(ramp.To, TimeSpan.FromMinutes(1)), Is.Null);
    }

    [Test]
    public void NarrowPatrolOnlyOnTheObjectiveFloor()
    {
        var ramp = Ramp();
        var now = TimeSpan.FromSeconds(10);
        var roam = new ExpeditionRoam(ramp.Exit, new ExpeditionRoamSettings
        {
            TransitRamps = true,
            StairInterval = TimeSpan.FromSeconds(45),
            Radius = 14,
        }) { ObjectiveFloor = ramp.From, ObjectiveRadius = 8 };
        roam.Crossed(ramp, now);
        Assert.That(roam.CheckStairsAt, Is.EqualTo(now));
        Assert.That(roam.PatrolRadius(ramp.To), Is.EqualTo(14));
        Assert.That(roam.PatrolRadius(ramp.From), Is.EqualTo(8));
    }

    [Test]
    public void ThinGateBetweenSamplesStillBlocksTheLane()
    {
        var gate = new Box2(29.4f, 42f, 29.6f, 43f);
        var sample = new Vector2(29.375f, 42.625f);
        Assert.That(gate.Contains(sample), Is.False);
        Assert.That(gate.Contains(PathfindingSystem.SampleThinFixture(gate, sample)), Is.True);
        var beside = new Vector2(29.125f, 42.625f);
        Assert.That(PathfindingSystem.SampleThinFixture(gate, beside), Is.EqualTo(beside));
        var horizontal = new Box2(29f, 42.4f, 30f, 42.6f);
        Assert.That(horizontal.Contains(PathfindingSystem.SampleThinFixture(horizontal, sample)), Is.True);
    }

    [Test]
    public void RememberTheBlockedStepUntilTheDetourExpires()
    {
        var ramp = Ramp();
        var blocked = new EntityCoordinates(ramp.To, new Vector2(113.5f, 51.5f));
        var alternate = new EntityCoordinates(ramp.To, new Vector2(114.5f, 52.5f));
        var soldier = new ExpeditionSoldierComponent { DetourMemory = TimeSpan.FromSeconds(12) };
        var now = TimeSpan.FromSeconds(5);
        soldier.RememberBlockedStep(blocked, TimeSpan.Zero, now);
        soldier.RememberBlockedStep(alternate, TimeSpan.Zero, now + TimeSpan.FromSeconds(1));
        Assert.That(soldier.BlockedStep(now + TimeSpan.FromSeconds(2)), Is.EqualTo(blocked));
        Assert.That(soldier.BlockedStep(now + soldier.DetourMemory), Is.Null);
        soldier.RememberBlockedStep(alternate, now + soldier.DetourMemory, now + soldier.DetourMemory + TimeSpan.FromSeconds(1));
        Assert.That(soldier.BlockedStep(now + soldier.DetourMemory + TimeSpan.FromSeconds(2)), Is.EqualTo(alternate));
    }

    [Test]
    public void TimedVisitsStillReturnOnce()
    {
        var ramp = Ramp();
        var duration = TimeSpan.FromSeconds(18);
        var roam = new ExpeditionRoam(Vector2.Zero, new ExpeditionRoamSettings { FloorVisit = duration });
        roam.Crossed(ramp, TimeSpan.Zero);
        Assert.That(roam.Route(ramp.To, TimeSpan.Zero), Is.Null);
        Assert.That(roam.Route(ramp.To, duration), Is.EqualTo(ramp.Reverse()));
        roam.Crossed(ramp.Reverse(), duration);
        Assert.That(roam.Route(ramp.From, duration + duration), Is.Null);
    }
}
