using Content.Shared.Actions;
using Content.Shared.Climbing.Components;
using Content.Shared.Climbing.Events;
using Content.Shared._DV.Abilities;
using Content.Shared.Maps;
using Content.Shared.Movement.Systems;
using Content.Shared.Physics;
using Robust.Server.GameObjects;
using Robust.Shared.Physics;
using Robust.Shared.Physics.Systems;

namespace Content.Server._DV.Abilities;

public sealed partial class CrawlUnderObjectsSystem : SharedCrawlUnderObjectsSystem
{
    [Dependency] private AppearanceSystem _appearance = default!;
    [Dependency] private SharedActionsSystem _actionsSystem = default!;
    [Dependency] private MovementSpeedModifierSystem _movespeed = default!;
    [Dependency] private SharedPhysicsSystem _physics = default!;
    [Dependency] private TurfSystem _turf = default!;

    public override void Initialize()
    {
        base.Initialize();

        SubscribeLocalEvent<CrawlUnderObjectsComponent, ComponentInit>(OnInit);
        SubscribeLocalEvent<CrawlUnderObjectsComponent, ComponentShutdown>(OnShutdown); // Mono
        SubscribeLocalEvent<CrawlUnderObjectsComponent, ToggleCrawlingStateEvent>(OnAbilityToggle);
        SubscribeLocalEvent<CrawlUnderObjectsComponent, AttemptClimbEvent>(OnAttemptClimb);
        SubscribeLocalEvent<CrawlUnderObjectsComponent, RefreshMovementSpeedModifiersEvent>(OnRefreshMovespeed);
    }

    private bool IsOnCollidingTile(EntityUid uid)
    {
        var xform = Transform(uid);
        var tile = _turf.GetTileRef(xform.Coordinates);
        if (tile == null)
            return false;

        return _turf.IsTileBlocked(tile.Value, CollisionGroup.MobMask);
    }

    private void OnInit(EntityUid uid, CrawlUnderObjectsComponent component, ComponentInit args)
    {
        if (component.ToggleHideAction != null)
            return;

        _actionsSystem.AddAction(uid, ref component.ToggleHideAction, component.ActionProto);
    }

    // Mono
    private bool EnableSneakMode(EntityUid uid, CrawlUnderObjectsComponent component)
    {
        if (component.Enabled
            || (TryComp<ClimbingComponent>(uid, out var climbing)
                && climbing.IsClimbing == true))
            return false;

        component.Enabled = true;
        Dirty(uid, component);

        if (TryComp(uid, out FixturesComponent? fixtureComponent))
        {
            foreach (var (key, fixture) in fixtureComponent.Fixtures)
            {
                if (!fixture.Hard)
                    continue;

                var newMask = (fixture.CollisionMask
                    & (int)~CollisionGroup.HighImpassable
                    & (int)~CollisionGroup.MidImpassable)
                    | (int)CollisionGroup.InteractImpassable;
                if (fixture.CollisionMask == newMask)
                    continue;

                component.ChangedFixtures.Add((key, fixture.CollisionMask));
                _physics.SetCollisionMask(uid,
                    key,
                    fixture,
                    newMask,
                    manager: fixtureComponent);
            }
        }
        RaiseLocalEvent(uid, new CrawlingUpdatedEvent(component.Enabled));
        return true;
    }

    // Mono
    private void OnShutdown(Entity<CrawlUnderObjectsComponent> ent, ref ComponentShutdown args)
    {
        if (args.LifeStage >= EntityLifeStage.Terminating || !ent.Comp.Enabled)
            return;

        DisableSneakMode(ent, ent.Comp, force: true);
        _appearance.SetData(ent, SneakMode.Enabled, false);
        _movespeed.RefreshMovementSpeedModifiers(ent);
    }

    // Mono
    private bool DisableSneakMode(EntityUid uid, CrawlUnderObjectsComponent component, bool force = false)
    {
        if (!component.Enabled || !force && (IsOnCollidingTile(uid) ||
            TryComp<ClimbingComponent>(uid, out var climbing) && climbing.IsClimbing))
            return false;

        component.Enabled = false;
        Dirty(uid, component);

        // Restore normal collision masks
        if (TryComp(uid, out FixturesComponent? fixtureComponent))
            foreach (var (key, originalMask) in component.ChangedFixtures)
                if (fixtureComponent.Fixtures.TryGetValue(key, out var fixture) && fixture.Hard)
                    _physics.SetCollisionMask(uid, key, fixture, originalMask, fixtureComponent);

        component.ChangedFixtures.Clear();
        RaiseLocalEvent(uid, new CrawlingUpdatedEvent(component.Enabled));
        return true;
    }

    private void OnAbilityToggle(EntityUid uid,
        CrawlUnderObjectsComponent component,
        ToggleCrawlingStateEvent args)
    {
        if (args.Handled)
            return;

        bool result;

        if (component.Enabled)
            result = DisableSneakMode(uid, component);
        else
            result = EnableSneakMode(uid, component);

        if (TryComp<AppearanceComponent>(uid, out var app))
            _appearance.SetData(uid, SneakMode.Enabled, component.Enabled, app);

        _movespeed.RefreshMovementSpeedModifiers(uid);

        args.Handled = result;
    }

    private void OnAttemptClimb(EntityUid uid,
        CrawlUnderObjectsComponent component,
        AttemptClimbEvent args)
    {
        if (component.Enabled == true)
            args.Cancelled = true;
    }

    private void OnRefreshMovespeed(EntityUid uid, CrawlUnderObjectsComponent component, RefreshMovementSpeedModifiersEvent args)
    {
        if (component.Enabled)
            args.ModifySpeed(component.SneakSpeedModifier, component.SneakSpeedModifier);
    }
}
