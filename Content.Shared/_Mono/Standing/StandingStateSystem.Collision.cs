using Content.Shared._DV.Abilities;
using Content.Shared.Climbing.Components;
using Content.Shared.Climbing.Events;
using Robust.Shared.Physics;
using Robust.Shared.Physics.Dynamics;
using Robust.Shared.Physics.Systems;

namespace Content.Shared.Standing;

public sealed partial class StandingStateSystem
{
    [Dependency] private EntityLookupSystem _lookup = default!;

    private void InitializeCollision()
    {
        SubscribeLocalEvent<StandingStateComponent, StartClimbEvent>(OnStartClimb);
        SubscribeLocalEvent<StandingStateComponent, EndClimbEvent>(OnEndClimb);
        SubscribeLocalEvent<StandingStateComponent, CrawlingUpdatedEvent>(OnSneakChanged);
    }

    private void OnStartClimb(Entity<StandingStateComponent> ent, ref StartClimbEvent args)
    {
        if (ent.Comp.ChangedFixtures.Count == 0 || !TryComp<ClimbingComponent>(ent, out var climbing))
            return;

        foreach (var key in ent.Comp.ChangedFixtures)
            climbing.DisabledFixtureMasks[key] = climbing.DisabledFixtureMasks.GetValueOrDefault(key) | StandingCollisionLayer;

        ent.Comp.ChangedFixtures.Clear();
        Dirty(ent);
        Dirty(ent, climbing);
    }

    private void OnEndClimb(Entity<StandingStateComponent> ent, ref EndClimbEvent args)
    {
        if (!ent.Comp.Standing && DisableStandingCollision(ent))
            Dirty(ent);
    }

    private void OnSneakChanged(Entity<StandingStateComponent> ent, ref CrawlingUpdatedEvent args)
    {
        if (ent.Comp.Standing)
            return;

        if (!args.Enabled)
        {
            if (DisableStandingCollision(ent))
                Dirty(ent);
            return;
        }

        if (ent.Comp.ChangedFixtures.Count == 0 || !TryComp<CrawlUnderObjectsComponent>(ent, out var sneak))
            return;

        for (var i = 0; i < sneak.ChangedFixtures.Count; i++)
        {
            var (key, mask) = sneak.ChangedFixtures[i];
            if (ent.Comp.ChangedFixtures.Remove(key))
                sneak.ChangedFixtures[i] = (key, mask | StandingCollisionLayer);
        }

        Dirty(ent);
    }

    private bool DisableStandingCollision(Entity<StandingStateComponent> ent)
    {
        if (!TryComp<FixturesComponent>(ent, out var fixtures))
            return false;

        var changed = false;
        foreach (var (key, fixture) in fixtures.Fixtures)
        {
            if (!fixture.Hard || (fixture.CollisionMask & StandingCollisionLayer) == 0)
                continue;

            if (!ent.Comp.ChangedFixtures.Contains(key))
                ent.Comp.ChangedFixtures.Add(key);

            _physics.SetCollisionMask(ent, key, fixture, fixture.CollisionMask & ~StandingCollisionLayer, fixtures);
            changed = true;
        }

        return changed;
    }

    private void RestoreStandingCollision(Entity<StandingStateComponent> ent)
    {
        if (TryComp<FixturesComponent>(ent, out var fixtures))
        {
            foreach (var key in ent.Comp.ChangedFixtures)
            {
                if (fixtures.Fixtures.TryGetValue(key, out var fixture) && fixture.Hard)
                    _physics.SetCollisionMask(ent, key, fixture, fixture.CollisionMask | StandingCollisionLayer, fixtures);
            }
        }

        ent.Comp.ChangedFixtures.Clear();
    }

    public bool HasRoomToStand(Entity<StandingStateComponent> ent)
    {
        if (ent.Comp.ChangedFixtures.Count == 0 || !TryComp<FixturesComponent>(ent, out var fixtures))
            return true;

        var xform = Transform(ent);
        var transform = _physics.GetPhysicsTransform(ent, xform);
        var query = new FixtureQueryArgs(new QueryFilter { MaskBits = StandingCollisionLayer }, IgnoreShapeSkin: true);
        foreach (var key in ent.Comp.ChangedFixtures)
        {
            if (!fixtures.Fixtures.TryGetValue(key, out var fixture) || !fixture.Hard)
                continue;

            var state = (ent.Owner, fixture.CollisionMask);
            for (var i = 0; i < fixture.Shape.ChildCount; i++)
            {
                if (!_lookup.ForEachFixtureIntersecting(xform.MapID, fixture.Shape, i, transform, ref state, new StandQuery(), query))
                    return false;
            }
        }

        return true;
    }

    private struct StandQuery : IFixtureQueryCallback<(EntityUid Owner, int Mask)>
    {
        public bool Invoke(ref (EntityUid Owner, int Mask) state, in FixtureProxy fixture)
        {
            return fixture.Entity == state.Owner || (fixture.Fixture.CollisionLayer & state.Mask) != 0;
        }
    }
}
