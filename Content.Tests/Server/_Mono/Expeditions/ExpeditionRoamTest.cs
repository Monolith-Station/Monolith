using System;
using System.Numerics;
using Content.Server._Mono.Expeditions;
using Content.Server.NPC.Pathfinding;
using NUnit.Framework;
using Robust.Shared.GameObjects;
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
