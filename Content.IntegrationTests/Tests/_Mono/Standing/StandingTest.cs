using System;
using System.Linq;
using Content.IntegrationTests.Tests.Movement;
using Content.Shared.Input;
using Content.Shared.Movement.Components;
using Content.Shared.Movement.Systems;
using Content.Shared.Standing;
using Content.Shared.Stunnable;
using Robust.Shared.GameObjects;
using Robust.Shared.Physics;

namespace Content.IntegrationTests.Tests._Mono.Standing;

public sealed class StandingTest : MovementTest
{
    [Test]
    public async Task InterruptedRecoveryRestoresMovement()
    {
        var movement = Comp<MovementSpeedModifierComponent>(Player);
        var standing = Comp<StandingStateComponent>(Player);
        var speed = movement.SprintSpeedModifier;
        var friction = movement.Friction;
        var item = await PlaceInHands("Crowbar");

        await PressKey(ContentKeyFunctions.ToggleStanding);
        await RunSeconds(0.6f);
        Assert.That(standing.CurrentState, Is.EqualTo(StandingState.Lying));
        Assert.That(Hands.ActiveHandEntity, Is.EqualTo(SEntMan.GetEntity(item)));
        Assert.That(movement.SprintSpeedModifier, Is.Zero);
        await Drop();
        var crawlSpeed = movement.SprintSpeedModifier;
        Assert.That(crawlSpeed, Is.GreaterThan(0).And.LessThan(speed));

        await PressKey(ContentKeyFunctions.ToggleStanding);
        Assert.That(standing.CurrentState, Is.EqualTo(StandingState.GettingUp));
        await PressKey(ContentKeyFunctions.ToggleStanding);
        await RunSeconds(1.6f);
        Assert.That(standing.CurrentState, Is.EqualTo(StandingState.Lying));

        await PlaceInHands("Crowbar");
        await PressKey(ContentKeyFunctions.ToggleStanding);
        await Server.WaitAssertion(() =>
        {
            Assert.That(SEntMan.System<SharedStunSystem>().TryParalyze(SPlayer, TimeSpan.FromSeconds(1), true));
        });
        Assert.That(Hands.ActiveHandEntity, Is.Null);
        Assert.That(standing.CurrentState, Is.EqualTo(StandingState.Lying));
        await RunSeconds(2.8f);
        Assert.That(standing.CurrentState, Is.EqualTo(StandingState.Standing));
        var expected = new RefreshMovementSpeedModifiersEvent();
        await Server.WaitPost(() => SEntMan.EventBus.RaiseLocalEvent(SPlayer, expected));
        Assert.That(movement.SprintSpeedModifier, Is.EqualTo(expected.SprintSpeedModifier).And.GreaterThan(crawlSpeed));
        Assert.That(movement.Friction, Is.EqualTo(friction));
    }

    [Test]
    public async Task TableBlocksStandingUntilClear()
    {
        var fixtures = Comp<FixturesComponent>(Player).Fixtures;
        var masks = fixtures.ToDictionary(pair => pair.Key, pair => pair.Value.CollisionMask);
        var standing = Comp<StandingStateComponent>(Player);
        await PressKey(ContentKeyFunctions.ToggleStanding);
        await RunSeconds(0.6f);
        Assert.That(standing.ChangedFixtures, Is.Not.Empty);
        var table = await SpawnEntity("Table", SEntMan.GetCoordinates(PlayerCoords));
        await PressKey(ContentKeyFunctions.ToggleStanding);
        await RunSeconds(1.6f);
        Assert.That(standing.CurrentState, Is.EqualTo(StandingState.Lying));
        await Delete(table);
        await PressKey(ContentKeyFunctions.ToggleStanding);
        await RunSeconds(1.6f);
        Assert.That(standing.CurrentState, Is.EqualTo(StandingState.Standing));
        Assert.That(standing.ChangedFixtures, Is.Empty);
        foreach (var (key, mask) in masks)
            Assert.That(fixtures[key].CollisionMask, Is.EqualTo(mask));
    }
}
