using System.Linq;
using Content.Server.Destructible;
using Content.Server.Destructible.Thresholds.Behaviors;
using Content.Server.Destructible.Thresholds.Triggers;
using Content.Shared.ActionBlocker;
using Content.Shared.Damage;
using Content.Shared.Destructible;
using Content.Shared.Explosion;
using Content.Shared.FixedPoint;
using Content.Shared.Ghost;
using Content.Shared.IdentityManagement;
using Content.Shared.Interaction;
using Content.Shared.Mind.Components;
using Content.Shared.Mobs.Components;
using Content.Shared.Movement.Events;
using Content.Shared.Verbs;
using Robust.Shared.Containers;
using Robust.Shared.Map;
using Robust.Shared.Spawners;

namespace Content.Server._Mono.ArmoredVehicle;

public sealed partial class ArmoredVehicleSystem
{
    [Dependency] private ActionBlockerSystem _blocker = default!;

    private void InitializeWreck()
    {
        SubscribeLocalEvent<ArmoredVehicleComponent, DestructionEventArgs>(OnDestroyed);
        SubscribeLocalEvent<VehicleWreckComponent, BeforeExplodeEvent>(OnWreckBlast);
        SubscribeLocalEvent<VehicleWreckComponent, InteractHandEvent>(OnRescue);
        SubscribeLocalEvent<VehicleWreckComponent, GetVerbsEvent<AlternativeVerb>>(OnRescueVerbs);
        SubscribeLocalEvent<VehicleWreckComponent, EntityTerminatingEvent>(OnWreckRemoved);
        SubscribeLocalEvent<VehicleWreckHoldComponent, ContainerRelayMovementEntityEvent>(OnEscape);
        SubscribeLocalEvent<VehicleWreckHoldComponent, ContainerIsInsertingAttemptEvent>(OnWreckInsert);
        SubscribeLocalEvent<VehicleWreckHoldComponent, EntRemovedFromContainerMessage>(OnRecovered);
    }

    private void OnDestroyed(Entity<ArmoredVehicleComponent> hull, ref DestructionEventArgs args)
    {
        var xform = Transform(hull);
        if (TerminatingOrDeleted(xform.MapUid))
            return;

        var wreck = SpawnAttachedTo(hull.Comp.Wreck, xform.Coordinates, rotation: xform.LocalRotation);
        if (hull.Comp.Interior is not { } map || TerminatingOrDeleted(map) ||
            !TryComp<VehicleWreckComponent>(wreck, out var storage))
            return;

        var shell = hull.Comp.Shell;
        var crew = new List<EntityUid>();
        CollectCrew(map, crew);
        hull.Comp.Interior = null;
        var hold = _containers.EnsureContainer<Container>(shell, "crew");
        foreach (var occupant in crew)
        {
            _buckle.Unbuckle(occupant, null);
            RemComp<VehicleViewerComponent>(occupant);
            _containers.TryRemoveFromContainer(occupant, force: true);
            if (HasComp<GhostComponent>(occupant) || !_containers.Insert(occupant, hold, force: true))
                _transform.SetCoordinates(occupant, xform.Coordinates);
        }

        if (hold.Count == 0)
        {
            QueueDel(map);
            return;
        }

        _audio.PlayPvs(hull.Comp.CabinBlastSound, shell);
        AddComp<VehicleWreckHoldComponent>(shell).Wreck = wreck;
        storage.Crew = hold;
        var children = Transform(map).ChildEnumerator;
        while (children.MoveNext(out var child))
        {
            if (child != shell)
                QueueDel(child);
        }
    }

    private void CollectCrew(EntityUid parent, List<EntityUid> crew)
    {
        var children = Transform(parent).ChildEnumerator;
        while (children.MoveNext(out var child))
        {
            if (HasComp<MindContainerComponent>(child) && (HasComp<MobStateComponent>(child) || HasComp<GhostComponent>(child)))
                crew.Add(child);
            else
                CollectCrew(child, crew);
        }
    }

    private void OnWreckInsert(Entity<VehicleWreckHoldComponent> hold, ref ContainerIsInsertingAttemptEvent args)
    {
        args.Cancel();
    }

    private void OnWreckBlast(Entity<VehicleWreckComponent> wreck, ref BeforeExplodeEvent args)
    {
        if (wreck.Comp.Crew is not { } crew)
            return;

        foreach (var occupant in crew.ContainedEntities)
        {
            if (!TryLimitGibDamage(occupant, args.Damage, out var capped))
            {
                args.Contents.Add(occupant);
                continue;
            }

            var resistance = new GetExplosionResistanceEvent(args.Id);
            RaiseLocalEvent(occupant, ref resistance);
            _damage.TryChangeDamage(occupant, capped * Math.Clamp(resistance.DamageCoefficient, 0f, 1f),
                ignoreResistances: true, ignoreGlobalModifiers: true, canSever: false,
                originFlag: DamageableSystem.DamageOriginFlag.Explosion);
        }
    }

    private bool TryLimitGibDamage(EntityUid uid, DamageSpecifier damage, out DamageSpecifier capped)
    {
        capped = damage;
        if (!TryComp<DestructibleComponent>(uid, out var destructible) || !TryComp<DamageableComponent>(uid, out var body))
            return false;

        foreach (var threshold in destructible.Thresholds)
        {
            if (threshold.Trigger is not DamageTypeTrigger trigger ||
                !damage.DamageDict.TryGetValue(trigger.DamageType, out var incoming) ||
                !body.Damage.DamageDict.TryGetValue(trigger.DamageType, out var current) ||
                current + incoming < trigger.Damage || !threshold.Behaviors.Any(b => b is GibBehavior))
                continue;

            if (ReferenceEquals(capped, damage))
                capped = new DamageSpecifier(damage);
            capped.DamageDict[trigger.DamageType] = FixedPoint2.Max(0, trigger.Damage - current - FixedPoint2.Epsilon);
        }
        return !ReferenceEquals(capped, damage);
    }

    private void OnRescue(Entity<VehicleWreckComponent> wreck, ref InteractHandEvent args)
    {
        if (!args.Handled && wreck.Comp.Crew?.ContainedEntities is [var first, ..])
            args.Handled = TryRescue(wreck, args.User, first);
    }

    private void OnRescueVerbs(Entity<VehicleWreckComponent> wreck, ref GetVerbsEvent<AlternativeVerb> args)
    {
        var user = args.User;
        if (wreck.Comp.Crew is not { } crew || !args.CanAccess || !args.CanInteract || args.Hands == null ||
            _containers.IsEntityOrParentInContainer(user))
            return;

        foreach (var occupant in crew.ContainedEntities)
        {
            args.Verbs.Add(new AlternativeVerb
            {
                Text = Loc.GetString("armored-vehicle-pull-out", ("name", Identity.Name(occupant, EntityManager, user))),
                Act = () => TryRescue(wreck, user, occupant),
            });
        }
    }

    private bool TryRescue(Entity<VehicleWreckComponent> wreck, EntityUid user, EntityUid occupant)
    {
        if (wreck.Comp.Crew is not { } crew || _containers.IsEntityOrParentInContainer(user) ||
            !_containers.Remove(occupant, crew, destination: Transform(user).Coordinates))
            return false;

        _audio.PlayPvs(wreck.Comp.RescueSound, wreck);
        _pulling.TryStartPull(user, occupant);
        return true;
    }

    private void OnEscape(Entity<VehicleWreckHoldComponent> hold, ref ContainerRelayMovementEntityEvent args)
    {
        var uid = hold.Comp.Wreck;
        if (!_blocker.CanMove(args.Entity) || !TryComp<VehicleWreckComponent>(uid, out var wreck) ||
            wreck.Crew is not { } crew)
            return;

        var parent = Transform(uid).ParentUid;
        foreach (var offset in wreck.EscapeOffsets)
        {
            var exit = _transform.ToMapCoordinates(new EntityCoordinates(uid, offset));
            if (!IsExitClear(uid, exit))
                continue;

            if (_containers.Remove(args.Entity, crew, destination: _transform.ToCoordinates(parent, exit)))
                _audio.PlayPvs(wreck.RescueSound, uid);
            return;
        }
    }

    private void OnRecovered(Entity<VehicleWreckHoldComponent> hold, ref EntRemovedFromContainerMessage args)
    {
        if (args.Container.Count != 0 || !TryComp<VehicleWreckComponent>(hold.Comp.Wreck, out var wreck) ||
            args.Container != wreck.Crew)
            return;

        wreck.Crew = null;
        if (Transform(hold).MapUid is { } map && !TerminatingOrDeleted(map))
            EnsureComp<TimedDespawnComponent>(map);
    }

    private void OnWreckRemoved(Entity<VehicleWreckComponent> wreck, ref EntityTerminatingEvent args)
    {
        if (wreck.Comp.Crew is not { } crew || TerminatingOrDeleted(crew.Owner))
            return;

        if (TerminatingOrDeleted(Transform(wreck).MapUid))
            QueueDel(Transform(crew.Owner).MapUid);
        else
            _containers.EmptyContainer(crew, force: true, destination: Transform(wreck).Coordinates);
    }
}
