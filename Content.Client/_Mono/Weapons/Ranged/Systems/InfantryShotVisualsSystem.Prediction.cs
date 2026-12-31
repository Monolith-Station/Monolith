using System.Numerics;
using Content.Shared._Emberfall.Weapons.Ranged;
using Content.Shared._Goobstation.Wizard.Projectiles;
using Content.Shared._Mono.SpaceArtillery;
using Content.Shared._Mono.Weapons;
using Content.Shared._Mono.Weapons.Ranged.Components;
using Content.Shared._RMC14.Weapons.Ranged.Prediction;
using Content.Shared.Damage.Components;
using Content.Shared.Explosion.Components;
using Content.Shared.Projectiles;
using Content.Shared.Weapons.Ranged.Components;
using Robust.Client.GameObjects;
using Robust.Client.Graphics;
using Robust.Client.Player;
using Robust.Shared.Map;
using Robust.Shared.Physics;
using Robust.Shared.Physics.Components;
using Robust.Shared.Physics.Systems;
using Robust.Shared.Prototypes;
using Robust.Shared.Spawners;
using Robust.Shared.Timing;

namespace Content.Client._Mono.Weapons.Ranged.Systems;

public sealed partial class InfantryShotVisualsSystem
{
    [Dependency] private IPlayerManager _player = default!;
    [Dependency] private SharedPhysicsSystem _physics = default!;
    [Dependency] private SharedProjectileSystem _projectiles = default!;
    [Dependency] private SpriteSystem _sprites = default!;

    private List<Flight> _flights = new(TrackLimit);

    [ViewVariables] public int PredictedTracerCount => _flights.Count;

    internal void PredictShot(EntityUid shooter, Entity<GunComponent> gun, EntityPrototype bullet, EntityCoordinates origin,
        Angle angle, Vector2 velocity, byte style, float offset, SharedProjectileSystem.ZShot? zShot)
    {
        if (_flights.Count >= TrackLimit || !bullet.TryComp<ProjectileComponent>(out var projectile, Factory) ||
            projectile.ProjectileSpent || !projectile.DeleteOnCollide || projectile.LinearDampening != 0f ||
            bullet.TryComp<ShipWeaponProjectileComponent>(out _, Factory) || bullet.TryComp<IgnorePredictionHideComponent>(out _, Factory) ||
            bullet.TryComp<HomingProjectileComponent>(out _, Factory) || bullet.TryComp<ExplosiveComponent>(out _, Factory) ||
            !bullet.TryComp<SpriteComponent>(out var sprite, Factory) || !sprite.Visible ||
            !bullet.TryComp<FixturesComponent>(out var fixtures, Factory) ||
            !fixtures.Fixtures.TryGetValue(SharedProjectileSystem.ProjectileFixture, out var fixture))
            return;

        if (!bullet.TryComp<InfantryRoundComponent>(out _, Factory))
            style = 0;
        if (!TryProfile(style == 0 ? (byte) InfantryShotStyle.Standard : style, out var profile) ||
            profile.PredictionDuration <= 0f || profile.PredictionRange <= 0f)
            return;

        var map = _transform.ToMapCoordinates(origin);
        velocity += angle.ToVec() * gun.Comp.ProjectileSpeedModified;
        var speed = velocity.Length();
        if (map.MapId == MapId.Nullspace || !float.IsFinite(speed) || speed <= 0f)
            return;

        var travel = MathF.Min(profile.PredictionRange / speed, profile.PredictionDuration);
        if (bullet.TryComp<TimedDespawnComponent>(out var despawn, Factory))
            travel = MathF.Min(travel, despawn.Lifetime);

        var localVelocity = (-_transform.GetWorldRotation(origin.EntityId)).RotateVec(velocity);
        var source = new Segment(map.MapId, origin, localVelocity, 0f);
        Segment? continuation = null;
        if (zShot is { } plan)
        {
            var worldVelocity = velocity;
            if (TryComp<PhysicsComponent>(origin.EntityId, out var parent))
                worldVelocity += _physics.GetLinearVelocity(origin.EntityId, origin.Position, parent);
            if (_projectiles.GetZShotDestination(plan, worldVelocity) is { } destination)
            {
                var time = Vector2.Distance(map.Position, destination.Position) / worldVelocity.Length();
                if (time < travel)
                    continuation = new Segment(destination.MapId, _transform.ToCoordinates(destination), worldVelocity, time);
            }
        }

        var rotation = angle.ToVec().ToWorldAngle() + projectile.Angle;
        if (Hit(map, velocity, speed, continuation?.Start ?? travel, shooter) is { } hit)
        {
            var redirect = new PredictProjectileRedirectEvent(origin, velocity, rotation, fixture);
            RaiseLocalEvent(hit.HitEntity, ref redirect);
            if (redirect.Redirect is { } path)
            {
                continuation = new Segment(_transform.GetMapId(path.Origin), path.Origin, path.Velocity, path.Time, path.Turn);
            }
            else
            {
                travel = hit.Distance / speed;
                continuation = null;
            }
        }
        if (continuation is { } next)
        {
            var start = _transform.ToMapCoordinates(next.Origin);
            var nextSpeed = next.Velocity.Length();
            if (nextSpeed <= 0f || !float.IsFinite(nextSpeed))
                return;
            var remaining = MathF.Min(travel - next.Start, (profile.PredictionRange - next.Start * speed) / nextSpeed);
            var target = Hit(start, next.Velocity, nextSpeed, remaining, next.Turn == null ? shooter : null);
            travel = next.Start + (target?.Distance / nextSpeed ?? remaining);
            if (next.Turn != null)
                continuation = next with { Velocity = (-_transform.GetWorldRotation(next.Origin.EntityId)).RotateVec(next.Velocity) };
        }

        var ghost = SpawnAttachedTo(null, origin);
        _transform.SetWorldRotationNoLerp(ghost, rotation);
        _sprites.CopySprite((EntityUid.Invalid, sprite), (ghost, AddComp<SpriteComponent>(ghost)));
        if (style != 0)
            AddComp(ghost, new InfantryShotVisualsComponent { StyleAndSuppression = style });
        if (bullet.TryComp<TracerComponent>(out var tracer, Factory))
            AddComp(ghost, new TracerComponent { Length = tracer.Length, Lifetime = tracer.Lifetime, Color = tracer.Color });

        var end = _timing.CurTick + (uint) Math.Ceiling(travel / _timing.TickPeriod.TotalSeconds);
        _flights.Add(new Flight(ghost, shooter, gun, bullet, source, continuation, _timing.CurTick, end,
            _clock - offset * _timing.TickPeriod.TotalSeconds, travel, profile.TracerLength));

        RayCastResults? Hit(MapCoordinates start, Vector2 motion, float rate, float duration, EntityUid? ignore)
        {
            var ray = new CollisionRay(start.Position, motion / rate, fixture.CollisionMask);
            foreach (var result in _physics.IntersectRay(start.MapId, ray, rate * duration, ignore, false))
            {
                if (result.HitEntity == gun.Owner || result.HitEntity != gun.Comp.Target &&
                    TryComp<RequireProjectileTargetComponent>(result.HitEntity, out var required) && required.Active)
                    continue;

                return result;
            }
            return null;
        }
    }

    private void OnProjectileStartup(Entity<ProjectileComponent> ent, ref ComponentStartup args)
    {
        if (_flights.Count == 0 || ent.Comp.Shooter != _player.LocalEntity || IsClientSide(ent) ||
            !TryComp<SpriteComponent>(ent, out var sprite) || !sprite.Visible ||
            !TryComp<PhysicsComponent>(ent, out var body) || HasComp<IgnorePredictionHideComponent>(ent))
            return;

        var meta = MetaData(ent);
        var map = Transform(ent).MapID;
        var match = -1;
        var best = float.MaxValue;
        for (var i = 0; i < _flights.Count; i++)
        {
            var flight = _flights[i];
            if (flight.Replica != null || flight.Tick > meta.LastStateApplied || flight.Shooter != ent.Comp.Shooter ||
                flight.Gun != ent.Comp.Weapon || flight.Bullet != meta.EntityPrototype ||
                !flight.TrySegment(map, out var segment) || !TryComp(segment.Origin.EntityId, out TransformComponent? parent))
                continue;

            var velocity = _transform.GetWorldRotation(parent).RotateVec(segment.Velocity);
            var error = Vector2.DistanceSquared(body.LinearVelocity, velocity);
            if (flight.Continuation is { Turn: not null } exit &&
                TryComp(exit.Origin.EntityId, out TransformComponent? exitParent))
            {
                var outgoing = _transform.GetWorldRotation(exitParent).RotateVec(exit.Velocity);
                error = MathF.Min(error, Vector2.DistanceSquared(body.LinearVelocity, outgoing));
            }

            if (error >= best)
                continue;

            match = i;
            best = error;
        }

        if (match < 0)
            return;

        var predicted = _flights[match];
        predicted.Replica = ent.Owner;
        _flights[match] = predicted;
        _sprites.SetVisible((ent.Owner, sprite), false);
    }

    private void UpdateFlights()
    {
        for (var i = _flights.Count - 1; i >= 0; i--)
        {
            var flight = _flights[i];
            var age = (float) (_clock - flight.Start);
            var segment = flight.Continuation is { } next && age >= next.Start ? next : flight.Source;
            if (flight.Shooter != _player.LocalEntity || flight.Source.Map != _map ||
                !TryComp(flight.Ghost, out TransformComponent? xform) || _transform.GetMapId(segment.Origin) != segment.Map ||
                !Active(flight))
            {
                RemoveFlight(i);
                continue;
            }

            if (age >= flight.Travel)
            {
                if (TryComp<SpriteComponent>(flight.Ghost, out var sprite) && sprite.Visible)
                    _sprites.SetVisible((flight.Ghost, sprite), false);
                continue;
            }

            var point = segment.Origin.Offset(segment.Velocity * (age - segment.Start));
            if (xform.MapID != segment.Map || segment.Turn != null && !flight.Crossed)
            {
                if (segment.Turn is { } turn)
                {
                    var rotation = _transform.GetWorldRotation(xform) + turn;
                    _transform.SetCoordinates(flight.Ghost, point);
                    _transform.SetWorldRotationNoLerp(flight.Ghost, rotation);
                    _shots.Remove(flight.Ghost);
                    flight.Crossed = true;
                    _flights[i] = flight;
                }
                else
                    _transform.SetCoordinates(flight.Ghost, point);
                if (TryComp<TracerComponent>(flight.Ghost, out var tracer))
                    tracer.Data.PositionHistory.Clear();
                continue;
            }
            if (point.EntityId != xform.ParentUid)
                point = _transform.WithEntityId(point, xform.ParentUid);
            _transform.SetLocalPositionNoLerp(flight.Ghost, point.Position, xform);
        }
    }

    internal void DrawCrossingTracers(InfantryShotOverlay overlay, in OverlayDrawArgs args)
    {
        foreach (var flight in _flights)
        {
            if (flight.Continuation is not { } segment || segment.Turn != null || segment.Map != args.MapId)
                continue;

            var age = (float) (_clock - flight.Start);
            if (age <= segment.Start || age >= flight.Travel ||
                !TryComp<TracerComponent>(flight.Ghost, out var tracer) || tracer.Data.EndTime <= _timing.CurTime ||
                !TryComp<InfantryShotVisualsComponent>(flight.Ghost, out var visuals) ||
                !TryProfile(visuals.StyleAndSuppression, out var profile))
                continue;

            var delta = segment.Velocity * (age - segment.Start);
            var head = segment.Origin.Position + delta;
            if (!args.WorldAABB.Contains(head) || delta.LengthSquared() == 0f)
                continue;

            var tail = head - delta * MathF.Min(TraceLength(tracer, profile) / delta.Length(), 1f);
            var secondary = (visuals.StyleAndSuppression & InfantryShotVisualProfilePrototype.SecondaryPellet) != 0;
            overlay.AddTracer(tail, head, profile.TracerWidth, tracer.Color, secondary);
        }
    }

    private bool Active(in Flight flight)
    {
        if (flight.Replica is not { } replica)
            return _timing.LastRealTick < flight.Tick;

        if (_timing.LastRealTick > flight.End || !TryComp<ProjectileComponent>(replica, out var projectile) || projectile.ProjectileSpent ||
            projectile.Shooter != flight.Shooter || projectile.Weapon != flight.Gun ||
            !TryComp(replica, out TransformComponent? transform) || !flight.TrySegment(transform.MapID, out var segment))
            return false;

        if (flight.Continuation is { Turn: not null } exit &&
            OnSegment(transform, exit, flight.Travel, flight.Tolerance))
            return true;

        var limit = transform.MapID == _map && flight.Continuation is { } next ? next.Start : flight.Travel;
        return OnSegment(transform, segment, limit, flight.Tolerance);
    }

    private bool OnSegment(TransformComponent transform, Segment segment, float limit, float tolerance)
    {
        var position = transform.LocalPosition;
        if (transform.ParentUid != segment.Origin.EntityId)
        {
            if (_transform.GetMapId(segment.Origin) != transform.MapID)
                return false;
            position = _transform.WithEntityId(transform.Coordinates, segment.Origin.EntityId).Position;
        }
        var displacement = position - segment.Origin.Position;
        var progress = Vector2.Dot(displacement, segment.Velocity) / segment.Velocity.LengthSquared();
        return (segment.Turn == null || progress >= -0.01f) && segment.Start + progress < limit &&
               Vector2.DistanceSquared(displacement, segment.Velocity * progress) < tolerance * tolerance;
    }

    private void RemoveFlight(int index)
    {
        var flight = _flights[index];
        if (flight.Replica is { } replica && !TerminatingOrDeleted(replica) && TryComp<SpriteComponent>(replica, out var sprite))
            _sprites.SetVisible((replica, sprite), true);
        if (!TerminatingOrDeleted(flight.Ghost))
        {
            _sprites.SetVisible(flight.Ghost, false);
            QueueDel(flight.Ghost);
        }
        _flights.RemoveAt(index);
    }

    private record struct Segment(MapId Map, EntityCoordinates Origin, Vector2 Velocity, float Start, Angle? Turn = null);

    private record struct Flight(EntityUid Ghost, EntityUid Shooter, EntityUid Gun, EntityPrototype Bullet,
        Segment Source, Segment? Continuation, GameTick Tick, GameTick End, double Start, float Travel, float Tolerance)
    {
        public EntityUid? Replica;
        public bool Crossed;

        public bool TrySegment(MapId map, out Segment segment)
        {
            segment = Source;
            if (Source.Map == map)
                return true;
            if (Continuation is not { } next || next.Map != map)
                return false;

            segment = next;
            return true;
        }
    }
}
