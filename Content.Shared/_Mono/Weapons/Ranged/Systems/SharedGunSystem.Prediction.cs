using System.Numerics;
using Content.Shared._Mono.ShipGuns;
using Content.Shared._RMC14.Random;
using Content.Shared.Hands.Components;
using Content.Shared.Item;
using Content.Shared.Mech.Components;
using Content.Shared.Projectiles;
using Content.Shared.Shuttles.Components;
using Content.Shared.Turrets;
using Content.Shared.Vehicle.Components;
using Content.Shared.Weapons.Ranged.Components;
using Content.Shared.Weapons.Ranged.Events;
using Robust.Shared.Map;
using Robust.Shared.Random;
using Robust.Shared.Utility;

namespace Content.Shared.Weapons.Ranged.Systems;

public abstract partial class SharedGunSystem
{
    protected TimeSpan FireTime => Timing.InSimulation ? Timing.CurTime : Timing.CurTime - Timing.TickRemainder;

    public bool CanPredictGun(EntityUid shooter, Entity<GunComponent> gun)
    {
        return GunPrediction && !gun.Comp.PhaseProjectiles &&
               TryComp<HandsComponent>(shooter, out var hands) && hands.ActiveHandEntity == gun.Owner &&
               HasComp<ItemComponent>(gun) && !HasComp<AutoShootGunComponent>(gun) &&
               !HasComp<ShipGunClassComponent>(gun) && !HasComp<ShipGunTypeComponent>(gun) &&
               !HasComp<DeployableTurretComponent>(gun) && !HasComp<InVehicleComponent>(gun) &&
               !HasComp<MechPilotComponent>(shooter) && !HasComp<MechComponent>(shooter) &&
               !HasComp<RiderComponent>(shooter) && !HasComp<VehicleComponent>(shooter) && !HasComp<PilotComponent>(shooter);
    }

    protected EntityCoordinates GetProjectileOrigin(EntityUid gun, EntityCoordinates from, MapCoordinates map, out Vector2 velocity)
    {
        velocity = Physics.GetMapLinearVelocity(gun);
        if (!Maps.TryFindGridAt(map, out var grid, out _))
            return TransformSystem.ToCoordinates(map);

        var origin = TransformSystem.WithEntityId(from, grid);
        if (_physQuery.TryComp(grid, out var body))
            velocity -= Physics.GetLinearVelocity(grid, origin.Position, body);
        return origin;
    }

    protected Xoroshiro64S ShotRandom(EntityUid gun)
    {
        return new Xoroshiro64S(((long) Timing.CurTick.Value << 32) | (uint) GetNetEntity(gun).Id);
    }

    protected Angle GetRecoilAngle(Entity<GunComponent> gun, Angle direction, bool predicted, ref Xoroshiro64S random)
    {
        var component = gun.Comp;
        var timeSinceLastFire = (FireTime - component.LastFire).TotalSeconds;
        var newTheta = MathHelper.Clamp(component.CurrentAngle.Theta + component.AngleIncreaseModified.Theta - component.AngleDecayModified.Theta * timeSinceLastFire, component.MinAngleModified.Theta, component.MaxAngleModified.Theta);
        if (predicted && component.CurrentAngle.Theta != newTheta)
            DirtyField(gun.Owner, component, nameof(GunComponent.CurrentAngle));
        component.CurrentAngle = new Angle(newTheta);
        component.LastFire = component.NextFire;
        if (predicted)
            DirtyField(gun.Owner, component, nameof(GunComponent.LastFire));

        // Convert it so angle can go either side.
        var roll = predicted ? random.NextFloat(-0.5f, 0.5f) : Random.NextFloat(-0.5f, 0.5f);
        var spread = component.CurrentAngle.Theta * roll;
        DebugTools.Assert(spread <= component.MaxAngleModified.Theta);
        return new Angle(direction.Theta + spread);
    }

    protected Angle GetPelletSpread(EntityUid gun, ProjectileSpreadComponent spread)
    {
        var ev = new GunGetAmmoSpreadEvent(spread.Spread);
        RaiseLocalEvent(gun, ref ev);
        return ev.Spread;
    }

    /// <summary>
    /// Gets a linear spread of angles between start and end.
    /// </summary>
    protected static Angle PelletAngle(Angle center, Angle spread, int index, int count)
    {
        return count > 1 ? center - spread / 2 + spread * index / (count - 1) : center;
    }
}
