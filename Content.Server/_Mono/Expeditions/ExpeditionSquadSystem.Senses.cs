using System.Numerics;
using Content.Server.GameTicking;
using Content.Server.Light.Components;
using Content.Server.Salvage;
using Content.Server.Speech;
using Content.Shared.Containers.ItemSlots;
using Content.Shared.Weapons.Ranged.Components;
using Content.Shared.Weapons.Ranged.Events;
using Robust.Shared.Containers;
using Content.Shared.Damage;
using Content.Shared.Doors.Components;
using Content.Shared.Eye.Blinding.Components;
using Content.Shared.Flash.Components;
using Content.Shared.Hands.Components;
using Content.Shared.Light.Components;
using Content.Shared.Light.EntitySystems;
using Content.Shared.NightVision;
using Content.Shared.NPC;
using Content.Shared.NPC.Components;
using Content.Shared.Physics;
using Robust.Shared.Physics.Systems;
using Content.Shared.Overlays;
using Robust.Server.GameObjects;
using Robust.Shared.Audio;
using Robust.Shared.Map;
using Robust.Shared.Player;
using Robust.Shared.Random;

namespace Content.Server._Mono.Expeditions;

[DataDefinition]
public sealed partial class ExpeditionSenses
{
    [DataField(required: true)]
    public float Hearing;

    [DataField]
    public float CounterfireRange;

    [DataField(required: true)]
    public float WalkingRange;

    [DataField(required: true)]
    public float RunningRange;

    [DataField(required: true)]
    public TimeSpan StepMemory;

    [DataField(required: true)]
    public float DoorRangeScale;

    [DataField(required: true)]
    public float InvestigateBeyondDoor;

    [DataField(required: true)]
    public float Uncertainty;

    [DataField(required: true)]
    public float NightRange;

    [DataField(required: true)]
    public float Twilight;

    [DataField(required: true)]
    public float LightRange;

    [DataField(required: true)]
    public TimeSpan LightInterval;
}

public sealed partial class ExpeditionSquadSystem
{
    [Dependency] private MetaDataSystem _meta = default!;
    [Dependency] private SharedNightVisionSystem _nightVision = default!;
    [Dependency] private OccluderSystem _occluders = default!;

    private HashSet<Entity<PointLightComponent>> _lights = new();
    private HashSet<Entity<ExpeditionSoldierComponent>> _hearing = new();

    private float _stepRange;
    private float _counterfireRange;

    internal void HearFootstep(EntityUid actor, TransformComponent xform, bool sprinting, float volume, float maxDistance)
    {
        if (_stepRange <= 0 || xform.GridUid is not { } grid || Count<ExpeditionSoldierComponent>() == 0 ||
            !TryComp<NpcFactionMemberComponent>(actor, out var source))
            return;

        var range = Math.Min(_stepRange, maxDistance * Math.Min(1f, MathF.Pow(10f, volume / 20f)));
        InvestigateSound(actor, source, grid, _transform.GetMapCoordinates(xform), range, sprinting);
    }

    internal int CountSupport(EntityUid uid, ExpeditionSoldierComponent soldier, float range, int limit = int.MaxValue)
    {
        if (soldier.Squad is not { Members.Count: > 1 } squad || Transform(uid).GridUid is not { } grid)
            return 0;

        var now = _timing.CurTime;
        var count = 0;
        foreach (var member in squad.Members)
        {
            if (member == uid || !TryComp<ExpeditionSoldierComponent>(member, out var ally) ||
                ally.DefensiveUntil > now || ally.ReloadEnd > now || ally.Rescue != null ||
                ally.DisengagedUntil > now && (!ally.Contact.IsValid() || ally.Disengaged(ally.LastKnown, now)) ||
                !HasComp<ActiveNPCComponent>(member) || HasComp<ActorComponent>(member) ||
                Transform(member).GridUid != grid || !_mobs.IsAlive(member) || ShouldWithdraw(member, ally))
                continue;

            var gun = _hands.GetActiveItem(member);
            if (gun == null && ExpeditionArmedPrecondition.IsSlung(EntityManager, member, ally))
                gun = ally.SlungGun;
            if (gun is not { } weapon || !HasComp<GunComponent>(weapon) || Blinded(member) ||
                !_examine.InRangeUnOccluded(uid, member, range) || !CanDistinguish(uid, soldier, member) ||
                !_actions.CanAttack(member))
                continue;

            var ammo = new GetAmmoCountEvent();
            RaiseLocalEvent(weapon, ref ammo);
            if (ammo.Count > 0 && ++count >= limit)
                break;
        }
        return count;
    }

    private void OnImpact(EntityUid uid, ExpeditionSoldierComponent soldier, DamageChangedEvent args)
    {
        if (!args.DamageIncreased || !args.InterruptsDoAfters && args.Origin == null && args.ImpactDirection == null)
            return;
        soldier.UnderFireUntil = _timing.CurTime + soldier.ThreatMemory;
        if (soldier.Contact.IsValid() && args.Origin != uid && (args.Origin != null || args.ImpactDirection != null) &&
            TryComp<ExpeditionScavengerComponent>(uid, out var scavenger) && scavenger.Cautious &&
            HasComp<ActiveNPCComponent>(uid) && !HasComp<ActorComponent>(uid) && _mobs.IsAlive(uid) &&
            (ShouldWithdraw(uid, soldier) || CountSupport(uid, soldier, soldier.WithdrawRange, 1) == 0))
            WithdrawScavenger(soldier, scavenger, _timing.CurTime);
        if ((soldier.Assault != null || args.ImpactDirection != null && args.Origin != uid) && Transform(uid).GridUid is { } grid)
        {
            soldier.ExposedAt = _transform.ToCoordinates(grid, _transform.GetMapCoordinates(uid));
            soldier.AvoidUntil = _timing.CurTime + soldier.ManeuverInterval;
            soldier.NextMove = _timing.CurTime;
            if (soldier.Search == ExpeditionSearch.Watch && args.ImpactDirection != null)
            {
                soldier.RecheckAt = _timing.CurTime;
                soldier.SearchSide = 0;
            }
        }
        if (args.ImpactDirection is not { } travel || !float.IsFinite(travel.LengthSquared()) ||
            travel.LengthSquared() <= float.Epsilon || args.Origin == uid || soldier.Senses is not { } senses ||
            soldier.Contact.IsValid() || HasComp<ActorComponent>(uid) || !HasComp<ActiveNPCComponent>(uid) || !_mobs.IsAlive(uid))
            return;

        var now = _timing.CurTime;
        if (soldier.AlertUntil > now && !soldier.HeardOnly)
            return;

        soldier.AlertUntil = now + soldier.ReportLifetime;
        if (soldier.NextTreatment < now + soldier.ThreatMemory)
            soldier.NextTreatment = now + soldier.ThreatMemory;
        if (now < soldier.IncomingUntil)
            return;

        var here = _transform.GetMapCoordinates(uid);
        var direction = -Vector2.Normalize(travel);
        var error = _random.NextFloat(-senses.Uncertainty, senses.Uncertainty);
        var estimate = here.Position + direction * soldier.HoldRange + new Vector2(-direction.Y, direction.X) * error;
        soldier.Pursuit = null;
        soldier.LastKnown = new MapCoordinates(estimate, here.MapId);
        soldier.HeardOnly = true;
        soldier.HeardDoor = null;
        soldier.LastDirection = default;
        soldier.Search = ExpeditionSearch.None;
        if (TryComp<ExpeditionScavengerComponent>(uid, out var raider) && raider.Cautious &&
            !ShouldWithdraw(uid, soldier) && CountSupport(uid, soldier, soldier.WithdrawRange, 1) > 0 &&
            !CarryingSpoils(uid, raider))
            return;

        soldier.IncomingUntil = now + soldier.MoveInterval;
        soldier.DefensiveUntil = now + soldier.ThreatMemory;
    }

    internal void WatchWeapon(ExpeditionSoldierComponent soldier, EntityUid target, bool acquired)
    {
        if (soldier.Assault is not { } assault)
            return;
        var held = TryComp<HandsComponent>(target, out var hands) ? hands.ActiveHandEntity ?? default : default;
        if (acquired)
            soldier.PressUntil = default;
        else if (soldier.ObservedWeapon != held && HasComp<GunComponent>(soldier.ObservedWeapon))
        {
            soldier.NextMove = _timing.CurTime;
            soldier.PressUntil = _timing.CurTime + assault.PushTime;
        }
        soldier.ObservedWeapon = held;
    }

    private void OnMagazineRemoved(EntityUid gun, GunComponent component, EntRemovedFromContainerMessage args)
    {
        if (args.Container.ID != "gun_magazine" || Count<ExpeditionSoldierComponent>() == 0 || TerminatingOrDeleted(gun))
            return;
        var actor = Transform(gun).ParentUid;
        if (!TryComp<HandsComponent>(actor, out var hands) || hands.ActiveHandEntity != gun ||
            !EntityManager.System<ItemSlotsSystem>().TryGetSlot(gun, args.Container.ID, out var slot) ||
            slot.EjectSound is not { } sound)
            return;

        var range = HearingRange(sound);
        if (range <= 0 || !float.IsFinite(range))
            return;
        var origin = _transform.GetMapCoordinates(actor);
        if (origin.MapId == MapId.Nullspace)
            return;
        _hearing.Clear();
        _lookup.GetEntitiesInRange(origin, range, _hearing, LookupFlags.Dynamic | LookupFlags.Approximate);
        foreach (var (uid, soldier) in _hearing)
        {
            if (soldier.Assault is not { } assault || soldier.Contact != actor || soldier.Senses is not { } senses ||
                !HasComp<ActiveNPCComponent>(uid) || HasComp<ActorComponent>(uid) || !_mobs.IsAlive(uid) ||
                !_examine.InRangeUnOccluded(uid, actor, Math.Min(range, senses.Hearing)))
                continue;
            var attempt = new ListenAttemptEvent(actor);
            RaiseLocalEvent(uid, attempt);
            if (attempt.Cancelled)
                continue;
            soldier.NextMove = _timing.CurTime;
            soldier.PressUntil = _timing.CurTime + assault.PushTime;
        }
    }

    internal void HearShot(EntityUid? user, MapCoordinates origin, SoundSpecifier? sound)
    {
        if (user is not { } actor || sound == null || sound.Params.MaxDistance <= 0 ||
            Count<ExpeditionSoldierComponent>() == 0 || !TryComp<NpcFactionMemberComponent>(actor, out var shooter) ||
            Transform(actor) is not { GridUid: { } grid } xform)
            return;

        var watch = _counterfireRange > 0 && HasComp<ActorComponent>(actor) &&
                    EntityManager.System<SalvageSystem>().IsExpeditionMap(xform.MapUid);
        InvestigateSound(actor, shooter, grid, origin, HearingRange(sound), null, watch);
    }

    internal void HearAlarm(EntityUid device, SoundSpecifier? sound)
    {
        if (sound == null || Transform(device) is not { GridUid: { } grid } xform)
            return;

        InvestigateSound(device, null, grid, _transform.GetMapCoordinates(xform), HearingRange(sound), null);
    }

    private static float HearingRange(SoundSpecifier sound)
    {
        return sound.Params.MaxDistance * Math.Min(1f, MathF.Pow(10f, sound.Params.Volume / 20f));
    }

    private void InvestigateSound(EntityUid actor, NpcFactionMemberComponent? source, EntityUid grid,
        MapCoordinates origin, float range, bool? sprinting, bool watch = false)
    {
        if (range <= 0 || !float.IsFinite(range))
            return;

        var now = _timing.CurTime;
        _hearing.Clear();
        var radius = watch ? Math.Max(range, _counterfireRange) : range;
        _lookup.GetEntitiesInRange(origin, radius, _hearing, LookupFlags.Dynamic | LookupFlags.Approximate);
        foreach (var (uid, soldier) in _hearing)
        {
            var busy = soldier.AlertUntil > now || soldier.Contact.IsValid();
            if (uid == actor || soldier.Senses is not { } senses || busy && !watch ||
                !HasComp<ActiveNPCComponent>(uid) || HasComp<ActorComponent>(uid) || !_mobs.IsAlive(uid) ||
                !TryComp<NpcFactionMemberComponent>(uid, out var listener))
                continue;

            if (source == null)
            {
                if (!HasComp<ExpeditionScavengerComponent>(uid))
                    continue;
            }
            else
            {
                var enemies = listener.HostileFactions;
                if (!enemies.Overlaps(source.Factions) || _factions.IsEntityFriendly((uid, listener), (actor, source)) ||
                    _factions.IsIgnored(uid, actor))
                    continue;
            }

            var observer = Transform(uid);
            var hearing = sprinting switch
            {
                true => senses.RunningRange,
                false => senses.WalkingRange,
                null => senses.Hearing,
            };
            var here = _transform.GetMapCoordinates(observer);
            if (watch && senses.CounterfireRange > 0 && origin.InRange(here, senses.CounterfireRange) &&
                !Blinded(uid) && _examine.InRangeUnOccluded(uid, actor, senses.CounterfireRange))
            {
                soldier.CounterfireTarget = actor;
                soldier.CounterfireUntil = now + soldier.ThreatMemory;
            }
            if (busy || observer.GridUid != grid || !origin.InRange(here, Math.Min(hearing, range)))
                continue;

            var direction = origin.Position - here.Position;
            if (direction.LengthSquared() < soldier.StepTolerance * soldier.StepTolerance)
                continue;

            EntityUid? door = null;
            if (sprinting != null && !AudibleStep(here, direction, hearing, senses, out door))
                continue;

            var error = _random.NextFloat(-senses.Uncertainty, senses.Uncertainty);
            var search = origin.Position + Vector2.Normalize(new Vector2(-direction.Y, direction.X)) * error;
            if (door is { } entry)
            {
                var center = _transform.GetWorldPosition(entry);
                var approach = center - here.Position;
                search = approach.LengthSquared() > float.Epsilon
                    ? center + Vector2.Normalize(approach) * senses.InvestigateBeyondDoor
                    : center;
            }
            soldier.Pursuit = null;
            soldier.LastKnown = new MapCoordinates(search, origin.MapId);
            soldier.HeardOnly = true;
            soldier.HeardDoor = door;
            soldier.LastDirection = default;
            soldier.Search = ExpeditionSearch.None;
            soldier.AlertUntil = now + (sprinting == null ? soldier.ReportLifetime : senses.StepMemory);
            ConsiderAvoidance(uid, soldier, now);
        }
    }

    internal EntityUid? FindEntry(EntityUid uid, MapCoordinates contact)
    {
        var here = _transform.GetMapCoordinates(uid);
        var delta = contact.Position - here.Position;
        if (here.MapId != contact.MapId || delta.LengthSquared() <= float.Epsilon || Blinded(uid))
            return null;
        var hit = _rays.CastRayClosest(here.MapId, here.Position, delta,
            new QueryFilter { MaskBits = (int) CollisionGroup.MobMask });
        if (!hit.Hit || !TryComp<DoorComponent>(hit.Results[0].Entity, out var door) ||
            door.State != DoorState.Closed || Transform(hit.Results[0].Entity).GridUid != Transform(uid).GridUid)
            return null;
        return hit.Results[0].Entity;
    }

    internal bool CoverEntry(EntityUid uid, ExpeditionSoldierComponent soldier, EntityUid door)
    {
        if (soldier.Squad is not { } squad || squad.Members.Count < 2 || soldier.Senses is not { } senses)
            return false;

        var center = _transform.GetMapCoordinates(door);
        var here = _transform.GetMapCoordinates(uid);
        var closest = float.MaxValue;
        var opener = uid;
        foreach (var member in squad.Members)
        {
            if (!TryComp<ExpeditionSoldierComponent>(member, out var other) || other.HeardDoor != door ||
                other.AlertUntil <= _timing.CurTime || other.HoldUntil > _timing.CurTime || other.Rescue != null ||
                other.DefensiveUntil > _timing.CurTime || other.ReloadEnd > _timing.CurTime || !HasComp<ActiveNPCComponent>(member) ||
                !_mobs.IsAlive(member) || HasComp<ActorComponent>(member) || ShouldWithdraw(member, other))
                continue;
            var point = _transform.GetMapCoordinates(member);
            var distance = Vector2.DistanceSquared(point.Position, center.Position);
            if (distance >= closest || member != uid &&
                !_occluders.InRangeUnoccluded(here, point, senses.RunningRange, ignoreTouching: false))
                continue;
            closest = distance;
            opener = member;
        }
        return opener != uid;
    }

    private bool AudibleStep(MapCoordinates here, Vector2 direction, float hearing, ExpeditionSenses senses, out EntityUid? door)
    {
        door = null;
        var hits = _rays.CastRay(here.MapId, here.Position, direction,
            new QueryFilter { MaskBits = (int) (CollisionGroup.Impassable | CollisionGroup.HighImpassable) });
        foreach (var hit in hits.Results)
        {
            if (hit.Entity == door)
                continue;
            if (door != null || !HasComp<DoorComponent>(hit.Entity) || direction.Length() > hearing * senses.DoorRangeScale)
                return false;
            door = hit.Entity;
        }
        return true;
    }

    private void ReadyVision(EntityUid uid)
    {
        if (HasComp<ActorComponent>(uid))
            return;

        ReadyHelmet(uid);
        EnableVision(uid, "eyes");
    }

    private void EnableVision(EntityUid uid, string slot)
    {
        if (_inventory.TryGetSlotEntity(uid, slot, out var gear) && TryComp<NightVisionComponent>(gear, out var vision))
            _nightVision.SetEnabled((gear.Value, vision), true, uid);
    }

    private bool HasNightVision(EntityUid uid, string slot)
    {
        return _inventory.TryGetSlotEntity(uid, slot, out var gear) && TryComp<NightVisionComponent>(gear, out var vision) &&
               vision.Enabled;
    }

    internal bool Blinded(EntityUid uid)
    {
        return HasComp<FlashedComponent>(uid) || TryComp<BlindableComponent>(uid, out var sight) && sight.IsBlind;
    }

    internal bool CanDistinguish(EntityUid uid, ExpeditionSoldierComponent soldier, EntityUid target)
    {
        if (Blinded(uid) || Transform(uid).MapID != Transform(target).MapID)
            return false;

        return CanIdentify(uid, soldier, target);
    }

    internal bool CanIdentify(EntityUid uid, ExpeditionSoldierComponent soldier, EntityUid target)
    {
        if (soldier.CounterfireTarget == target && _timing.CurTime < soldier.CounterfireUntil ||
            soldier.Senses is not { } senses || Transform(target).MapUid is not { } map ||
            !TryComp<LightCycleComponent>(map, out var cycle) || !cycle.Enabled)
            return true;

        var position = _transform.GetMapCoordinates(target);
        if (Vector2.DistanceSquared(position.Position, _transform.GetWorldPosition(uid)) <= senses.NightRange * senses.NightRange ||
            HasNightVision(uid, "eyes") || HasNightVision(uid, "head"))
            return true;

        var now = _timing.CurTime;
        if (now < soldier.LightCheck && soldier.LightTarget == target && soldier.LightPosition.InRange(position, soldier.StepTolerance))
            return soldier.Lit;

        soldier.LightCheck = now + senses.LightInterval;
        soldier.LightTarget = target;
        soldier.LightPosition = position;
        var time = EntityManager.System<GameTicker>().RoundDuration() + cycle.Offset - _meta.GetPauseTime(map);
        soldier.Lit = SharedLightCycleSystem.CalculateLightLevel(cycle, (float) time.TotalSeconds) >= senses.Twilight ||
                      IsLit(position, senses);
        return soldier.Lit;
    }

    private bool IsLit(MapCoordinates point, ExpeditionSenses senses)
    {
        if (senses.LightRange <= 0)
            return false;

        _lights.Clear();
        _lookup.GetEntitiesInRange(point, senses.LightRange, _lights, LookupFlags.Approximate | LookupFlags.All);
        foreach (var (uid, light) in _lights)
        {
            if (light.ContainerOccluded || light.Energy <= 0)
                continue;

            var radius = light.Radius;
            if (!light.Enabled)
            {
                if (!TryComp<ExpeditionFlareComponent>(uid, out var flare) ||
                    !TryComp<ExpendableLightComponent>(uid, out var burn) || !burn.Activated)
                    continue;
                radius = flare.LightRadius(burn, radius);
            }
            if (radius <= 0)
                continue;

            var (source, rotation) = _transform.GetWorldPositionRotation(uid);
            source += rotation.RotateVec(light.Offset);
            var strength = light.Energy * (1f - (source - point.Position).LengthSquared() / (radius * radius));
            if (strength >= senses.Twilight && (!light.CastShadows ||
                _occluders.InRangeUnoccluded(new MapCoordinates(source, point.MapId), point, radius, ignoreTouching: false)))
                return true;
        }
        return false;
    }
}
