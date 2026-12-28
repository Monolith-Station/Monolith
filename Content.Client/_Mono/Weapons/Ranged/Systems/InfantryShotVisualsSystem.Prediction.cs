using System.Numerics;
using Content.Shared._Emberfall.Weapons.Ranged;
using Content.Shared._Mono.ShipGuns;
using Content.Shared._Mono.SpaceArtillery;
using Content.Shared._Mono.Weapons.Ranged.Components;
using Content.Shared.Explosion.Components;
using Content.Shared.Hands.Components;
using Content.Shared.Item;
using Content.Shared.Mech.Components;
using Content.Shared.Projectiles;
using Content.Shared.Shuttles.Components;
using Content.Shared.Turrets;
using Content.Shared.Vehicle.Components;
using Content.Shared.Weapons.Hitscan.Components;
using Content.Shared.Weapons.Ranged;
using Content.Shared.Weapons.Ranged.Components;
using Robust.Client.Player;
using Robust.Shared.Map;
using Robust.Shared.Physics.Systems;
using Robust.Shared.Timing;

namespace Content.Client._Mono.Weapons.Ranged.Systems;

public sealed partial class InfantryShotVisualsSystem
{
    [Dependency] private IPlayerManager _player = default!;
    [Dependency] private SharedPhysicsSystem _physics = default!;

    private const int FlightLimit = 8;
    private List<Flight> _flights = new(FlightLimit);

    [ViewVariables] public int PredictedTracerCount => _flights.Count;

    internal void PredictShot(EntityUid shooter, Entity<GunComponent> gun, Angle angle, byte style, byte muzzleStyle,
        (EntityUid? Entity, IShootable Shootable) ammo)
    {
        if (shooter != _player.LocalEntity || gun.Comp.PhaseProjectiles || gun.Comp.ProjectileSpeedModified <= 0f ||
            !TryComp<HandsComponent>(shooter, out var hands) || hands.ActiveHandEntity != gun.Owner ||
            !HasComp<ItemComponent>(gun) || HasComp<AutoShootGunComponent>(gun) ||
            HasComp<ShipGunClassComponent>(gun) || HasComp<ShipGunTypeComponent>(gun) ||
            HasComp<DeployableTurretComponent>(gun) || HasComp<InVehicleComponent>(gun) ||
            HasComp<MechPilotComponent>(shooter) || HasComp<MechComponent>(shooter) ||
            HasComp<RiderComponent>(shooter) || HasComp<VehicleComponent>(shooter) || HasComp<PilotComponent>(shooter))
            return;

        TracerComponent? tracer;
        if (ammo.Shootable is CartridgeAmmoComponent cartridge)
        {
            if (cartridge.Spent || !_prototypes.TryIndex(cartridge.Prototype, out var bullet) ||
                !bullet.TryComp<InfantryRoundComponent>(out _, Factory) ||
                !bullet.TryComp<ProjectileComponent>(out var projectile, Factory) || projectile.ProjectileSpent ||
                bullet.TryComp<ShipWeaponProjectileComponent>(out _, Factory) || bullet.TryComp<HitscanAmmoComponent>(out _, Factory) ||
                bullet.TryComp<ProjectileSpreadComponent>(out _, Factory) || bullet.TryComp<ExplosiveComponent>(out _, Factory) ||
                !bullet.TryComp<TracerComponent>(out tracer, Factory))
                return;
        }
        else if (ammo.Shootable is not AmmoComponent || ammo.Entity is not { } round ||
                 !HasComp<InfantryRoundComponent>(round) || !TryComp<ProjectileComponent>(round, out var directProjectile) ||
                 directProjectile.ProjectileSpent || HasComp<ShipWeaponProjectileComponent>(round) || HasComp<HitscanAmmoComponent>(round) ||
                 HasComp<ProjectileSpreadComponent>(round) || HasComp<ExplosiveComponent>(round) || !TryComp(round, out tracer))
            return;

        var velocity = angle.ToVec() * gun.Comp.ProjectileSpeedModified + _physics.GetMapLinearVelocity(gun);
        var speed = velocity.Length();
        if (!float.IsFinite(speed) || speed <= 0f || tracer.Lifetime <= 0f || tracer.Color.A <= 0f ||
            !TryProfile(style, out var profile) || profile.TracerWidth <= 0f ||
            profile.PredictionDuration <= 0f || profile.PredictionRange <= 0f)
            return;

        var origin = _transform.GetMapCoordinates(shooter);
        var length = TraceLength(tracer, profile);
        if (origin.MapId == MapId.Nullspace || length <= 0f)
            return;

        var muzzle = origin;
        if (TryProfile(muzzleStyle, out var flash))
        {
            var suppressed = (muzzleStyle & InfantryShotVisualProfilePrototype.Suppressed) != 0;
            var offset = flash.MuzzleLength * (suppressed ? flash.SuppressedMuzzleScale : 1f);
            muzzle = new MapCoordinates(origin.Position + angle.ToVec() * offset, origin.MapId);
            if (!_occluders.InRangeUnoccluded(origin, muzzle, 0f, false))
                return;
        }

        if (_flights.Count >= FlightLimit)
            _flights.RemoveAt(0);
        var lifetime = MathF.Min(tracer.Lifetime, profile.PredictionDuration);
        var travel = MathF.Min((float) _timing.TickPeriod.TotalSeconds, profile.PredictionRange / speed);
        _flights.Add(new Flight(shooter, gun, muzzle, velocity, _timing.CurTick, _clock, lifetime, travel,
            length / speed, profile.TracerWidth, tracer.Color));
    }

    private void RetireFlight(ProjectileComponent projectile, GameTick received)
    {
        for (var i = 0; i < _flights.Count; i++)
        {
            var flight = _flights[i];
            if (flight.Tick > received || flight.Shooter != projectile.Shooter || flight.Gun != projectile.Weapon)
                continue;

            _flights.RemoveAt(i);
            break;
        }
    }

    private void UpdateFlights(MapCoordinates eye, bool drawFov)
    {
        for (var i = _flights.Count - 1; i >= 0; i--)
        {
            var flight = _flights[i];
            var age = (float) (_clock - flight.Start);
            var tailAge = MathF.Max(0f, age - flight.TrailTime);
            if (age >= flight.Lifetime || tailAge >= flight.Travel ||
                flight.Shooter != _player.LocalEntity || flight.Muzzle.MapId != _map)
            {
                _flights.RemoveAt(i);
                continue;
            }

            flight.Head = flight.Muzzle.Position + flight.Velocity * MathF.Min(age, flight.Travel);
            var head = new MapCoordinates(flight.Head, _map);
            if (!_occluders.InRangeUnoccluded(flight.Muzzle, head, 0f, false) ||
                (drawFov && !_occluders.InRangeUnoccluded(eye, head, 0f, false)))
            {
                _flights.RemoveAt(i);
                continue;
            }

            flight.Tail = flight.Muzzle.Position + flight.Velocity * tailAge;
            _flights[i] = flight;
        }
    }

    private record struct Flight(EntityUid Shooter, EntityUid Gun, MapCoordinates Muzzle, Vector2 Velocity,
        GameTick Tick, double Start, float Lifetime, float Travel, float TrailTime, float Width, Color Color)
    {
        public Vector2 Head;
        public Vector2 Tail;
    }
}
