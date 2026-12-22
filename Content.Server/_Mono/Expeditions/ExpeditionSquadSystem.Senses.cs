using System.Numerics;
using Content.Server.GameTicking;
using Content.Shared.Eye.Blinding.Components;
using Content.Shared.Flash.Components;
using Content.Shared.Light.Components;
using Content.Shared.Light.EntitySystems;
using Content.Shared.NightVision;
using Content.Shared.NPC.Components;
using Content.Shared.Overlays;
using Content.Shared.Physics;
using Content.Shared.Weapons.Ranged.Components;
using Content.Shared.Weapons.Ranged.Systems;
using Robust.Server.GameObjects;
using Robust.Shared.Map;
using Robust.Shared.Player;
using Robust.Shared.Random;

namespace Content.Server._Mono.Expeditions;

[DataDefinition]
public sealed partial class ExpeditionSenses
{
    [DataField(required: true)]
    public float Hearing;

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

    private HashSet<Entity<PointLightComponent>> _lights = new();
    private HashSet<Entity<ExpeditionSoldierComponent>> _hearing = new();

    private void OnShot(Entity<GunComponent> gun, ref GunShotEvent args)
    {
        if (args.Ammo.Count == 0 || Count<ExpeditionSoldierComponent>() == 0 ||
            !TryComp<NpcFactionMemberComponent>(args.User, out var shooter))
            return;

        var xform = Transform(args.User);
        if (xform.GridUid is not { } grid || xform.MapUid != grid)
            return;

        var sound = args.Ammo[0].Shootable is CartridgeAmmoComponent { SoundGunshot: { } shot } ? shot : gun.Comp.SoundGunshotModified;
        if (sound == null || sound.Params.MaxDistance <= 0)
            return;

        var range = sound.Params.MaxDistance * Math.Min(1f, MathF.Pow(10f, sound.Params.Volume / 20f));
        if (range <= 0 || !float.IsFinite(range))
            return;

        var origin = _transform.GetMapCoordinates(xform);
        var now = _timing.CurTime;
        _hearing.Clear();
        _lookup.GetEntitiesInRange(origin, range, _hearing, LookupFlags.Dynamic | LookupFlags.Approximate);
        foreach (var (uid, soldier) in _hearing)
        {
            if (uid == args.User || soldier.Senses is not { } senses || soldier.AlertUntil > now ||
                soldier.Contact.IsValid() || HasComp<ActorComponent>(uid) || !_mobs.IsAlive(uid) ||
                !TryComp<NpcFactionMemberComponent>(uid, out var listener))
                continue;

            var enemies = listener.HostileFactions;
            if (!enemies.Overlaps(shooter.Factions) || _factions.IsEntityFriendly((uid, listener), (args.User, shooter)))
                continue;

            var observer = Transform(uid);
            if (observer.GridUid != grid || !origin.InRange(_transform.GetMapCoordinates(observer), Math.Min(senses.Hearing, range)))
                continue;

            var direction = origin.Position - _transform.GetWorldPosition(observer);
            if (direction.LengthSquared() < soldier.StepTolerance * soldier.StepTolerance)
                continue;

            var error = _random.NextFloat(-senses.Uncertainty, senses.Uncertainty);
            var search = origin.Position + Vector2.Normalize(new Vector2(-direction.Y, direction.X)) * error;
            soldier.LastKnown = new MapCoordinates(search, origin.MapId);
            soldier.HeardOnly = true;
            soldier.LastDirection = default;
            soldier.Search = ExpeditionSearch.None;
            soldier.AlertUntil = now + soldier.ReportLifetime;
        }
    }

    private void ReadyVision(EntityUid uid)
    {
        if (!HasComp<ActorComponent>(uid) && _inventory.TryGetSlotEntity(uid, "eyes", out var eyes) &&
            TryComp<NightVisionComponent>(eyes, out var goggles))
            _nightVision.SetEnabled((eyes.Value, goggles), true, uid);
    }

    internal bool CanDistinguish(EntityUid uid, ExpeditionSoldierComponent soldier, EntityUid target)
    {
        if (HasComp<FlashedComponent>(uid) || TryComp<BlindableComponent>(uid, out var sight) && sight.IsBlind)
            return false;

        if (soldier.Senses is not { } senses || Transform(uid).MapUid is not { } map ||
            !TryComp<LightCycleComponent>(map, out var cycle) || !cycle.Enabled)
            return true;

        var position = _transform.GetMapCoordinates(target);
        if (position.InRange(_transform.GetMapCoordinates(uid), senses.NightRange) ||
            _inventory.TryGetSlotEntity(uid, "eyes", out var eyes) && TryComp<NightVisionComponent>(eyes, out var goggles) && goggles.Enabled)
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
            if (!light.Enabled || light.ContainerOccluded || light.Energy <= 0 || light.Radius <= 0)
                continue;

            var source = _transform.GetMapCoordinates(uid);
            var strength = light.Energy * (1f - (source.Position - point.Position).LengthSquared() / (light.Radius * light.Radius));
            if (strength >= senses.Twilight && (!light.CastShadows ||
                _interaction.InRangeUnobstructed(uid, point, light.Radius, CollisionGroup.Opaque)))
                return true;
        }
        return false;
    }
}
