using System;
using System.Linq;
using System.Numerics;
using Content.Server._Mono.Shuttles.Systems;
using NUnit.Framework;
using Robust.Shared.Maths;

namespace Content.Tests.Server._Mono.Shuttles;

[TestFixture]
public sealed class HullContactTest
{
    [Test]
    public void SharedNormalFollowsTheFixtureOrder()
    {
        var a = new Vector2(5, -4);
        var b = new Vector2(5, 4);
        var normal = new Vector2(0, -2);
        Assert.That(HullContact.OrientNormal(normal, a, b), Is.EqualTo(Vector2.UnitY));
        Assert.That(HullContact.OrientNormal(normal, b, a), Is.EqualTo(-Vector2.UnitY));
        Assert.That(HullContact.OrientNormal(Vector2.Zero, a, b), Is.EqualTo(Vector2.Zero));
    }

    [Test]
    public void AngularClosingSpeedIgnoresSlidingAndSeparation()
    {
        var a = HullContact.PointVelocity(new Vector2(100, 4), 3, new Vector2(10, 0));
        var b = HullContact.PointVelocity(new Vector2(-100, 4), 1, new Vector2(-5, 0));
        var speed = Vector2.Dot(a - b, Vector2.UnitY);
        Assert.That(speed, Is.EqualTo(35f));
        Assert.That(HullContact.Qualifies(speed, 1, 35, 300), Is.True);
        Assert.That(HullContact.Qualifies(-speed, 1, 35, 300), Is.False);
        Assert.That(HullContact.Qualifies(0, 1, 0, 0), Is.False);
        Assert.That(HullContact.Qualifies(3, 0.01f, 35, 300), Is.True);
        Assert.That(HullContact.Qualifies(3, 1, 35, 300), Is.False);
        Assert.That(HullContact.Qualifies(float.NaN, 1, 35, 300), Is.False);
    }

    [Test]
    public void StaticBodyContributesNoInverseMass()
    {
        var normal = Vector2.UnitX;
        var arm = new Vector2(0, 2);
        var stationary = HullContact.InverseMass(0, 10, arm, normal);
        var centered = HullContact.InverseMass(0.25f, 0.125f, Vector2.Zero, normal);
        var corner = HullContact.InverseMass(0.25f, 0.125f, arm, normal);
        Assert.That(1 / (stationary + centered), Is.EqualTo(4));
        Assert.That(1 / (centered + centered), Is.EqualTo(2));
        Assert.That(corner, Is.EqualTo(0.75f));
        Assert.That(HullContact.Qualifies(100, stationary, 35, 300), Is.False);
    }

    [Test]
    public void SharedSeamStaysInsideEachFixture()
    {
        var left = new Box2(-4, -3, 0, 0);
        var right = new Box2(0, -3, 3, 0);
        Assert.That(HullContact.ContactTile(Vector2.Zero, left, 1), Is.EqualTo(new Vector2i(-1, -1)));
        Assert.That(HullContact.ContactTile(Vector2.Zero, right, 1), Is.EqualTo(new Vector2i(0, -1)));
        Assert.That(HullContact.ContactTile(new Vector2(-4.005f, -1.25f), left, 1), Is.EqualTo(new Vector2i(-4, -2)));
    }

    [Test]
    public void HeavyFacingTakesLessDamageAndSwappingSidesPreservesTransfer()
    {
        var (light, heavy) = HullContact.Transfer(1, 1000, 9000, 0.65f);
        Assert.That(light, Is.GreaterThan(heavy));
        Assert.That(HullContact.Transfer(1, 9000, 1000, 0.65f), Is.EqualTo((heavy, light)));
        Assert.That(HullContact.Transfer(1, 1000, 1000, 0.65f), Is.EqualTo((1000f, 1000f)));
        Assert.That(HullContact.Transfer(1, 0, 0, 0.65f), Is.EqualTo((0f, 0f)));
    }

    [TestCase(0f)]
    [TestCase(0.65f)]
    [TestCase(1f)]
    public void MoreArmorNeverIncreasesIncomingDamage(float bias)
    {
        var previous = HullContact.Transfer(1, 1, 1000, bias);
        foreach (var armor in new[] { 10, 500, 1000, 1100, 2000, 9000, 100000 })
        {
            var next = HullContact.Transfer(1, armor, 1000, bias);
            Assert.That(next.A, Is.LessThanOrEqualTo(previous.A));
            Assert.That(next.B, Is.GreaterThanOrEqualTo(previous.B));
            previous = next;
        }
    }

    [Test]
    public void LatePrimaryKeepsStrongestCompatibleEndpointInAnyOrder()
    {
        var first = new HullContact(default, Vector2.UnitX, default, default, default, default, 30, 5, false, default, default);
        var discarded = first with { TileB = Vector2i.One, Speed = 29 };
        var strongest = first with { TileA = Vector2i.One, Speed = 31 };
        var tied = discarded with { TileB = new Vector2i(2, 0) };
        var weaker = discarded with { Speed = 15 };
        var contacts = new[] { first, discarded, weaker, tied, strongest, strongest };
        var random = new Random(17);
        for (var i = 0; i < 100; i++)
        {
            random.Shuffle(contacts);
            Array.Sort(contacts);
            Assert.That(contacts[0], Is.EqualTo(strongest));
            Assert.That(contacts.First(hit => !contacts[0].SharesTile(hit)), Is.EqualTo(discarded));
        }
    }
}
