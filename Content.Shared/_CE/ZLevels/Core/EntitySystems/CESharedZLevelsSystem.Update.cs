/*
 * This file is sublicensed under MIT License
 * https://github.com/space-wizards/space-station-14/blob/master/LICENSE.TXT
 */

using Content.Shared._CE.Planets.Hellpods;
using Content.Shared._CE.ZLevels.Core.Components;
using Content.Shared._Mono.Ships; // Mono
using Content.Shared.Throwing;
using Robust.Shared.Map.Components; // Mono
using Robust.Shared.Physics.Components;

namespace Content.Shared._CE.ZLevels.Core.EntitySystems;

public abstract partial class CESharedZLevelsSystem
{
    [Dependency] private SharedShipShieldShellSystem _shieldContainment = default!; // Mono

    public int UpdateCalls { get; private set; }

    public override void Update(float frameTime)
    {
        base.Update(frameTime);

        UpdateCalls = 0;

        if (_net.IsClient && !_clientSimulation)
            return;

        UpdateZPhysics(frameTime);
    }

    private void UpdateZPhysics(float frameTime)
    {
        UpdateDirtyMovement();

        for (var i = _activeBodies.Count - 1; i >= 0; i--)
        {
            var uid = _activeBodies[i];

            if (!ZPhysicsQuery.TryComp(uid, out var zPhysicsComponent) ||
                !_transformQuery.TryComp(uid, out var xform) ||
                !_physicsQuery.TryComp(uid, out var physics))
            {
                _activeBodies.RemoveAt(i);
                continue;
            }

            if (!_zMapQuery.HasComp(xform.MapUid) || !IsDirectlyOnGridOrMap(xform))
            {
                _activeBodies.RemoveAt(i);
                continue;
            }

            // Mono: The client only handles predicted stuff (non-predicted is the server's problem)
            if (_net.IsClient && !physics.Predict)
                continue;

            // Keep a launched projectile airborne even when transit hands it off to another map.
            if (zPhysicsComponent.ProjectileFlight)
                continue;

            ProcessZPhysics((uid, zPhysicsComponent, physics), frameTime);
        }
    }

    private void ProcessZPhysics(Entity<CEZPhysicsComponent, PhysicsComponent> entity, float frameTime)
    {
        UpdateCalls++;

        var zPhysicsComponent = entity.Comp1;

        var oldVelocity = zPhysicsComponent.Velocity;
        var oldHeight = zPhysicsComponent.LocalPosition;

        if (zPhysicsComponent.VelocityGravity)
            zPhysicsComponent.Velocity -= ZGravityForce * zPhysicsComponent.GravityMultiplier * frameTime;

        if (zPhysicsComponent.VelocityRaiseEvent)
        {
            var velocityEvent = new CEGetZVelocityEvent((entity, zPhysicsComponent), frameTime);
            RaiseLocalEvent(entity, ref velocityEvent);

            zPhysicsComponent.Velocity += velocityEvent.VelocityDelta * frameTime;
        }

        zPhysicsComponent.Velocity = Math.Clamp(zPhysicsComponent.Velocity, -ZVelocityLimit, ZVelocityLimit);
        zPhysicsComponent.LocalPosition += zPhysicsComponent.Velocity * frameTime;
        var distanceToGround = zPhysicsComponent.LocalPosition - zPhysicsComponent.CachedGroundHeight;

        var sticksToGround = zPhysicsComponent.CachedStickyGround && zPhysicsComponent.Velocity is <= 0f and > -2f;
        if (sticksToGround || zPhysicsComponent.AutoStep && distanceToGround < 0)
        {
            zPhysicsComponent.LocalPosition = zPhysicsComponent.CachedGroundHeight;
            distanceToGround = 0;
        }

        // Mono Start
        var xform = Transform(entity);
        if (CompOrNull<CEHellpodComponent>(entity) is { InFlight: true })
        {
            var ground = zPhysicsComponent.CachedGroundHeight;
            var next = MathF.Max(zPhysicsComponent.LocalPosition, ground);
            if (next < oldHeight)
            {
                var plane = _zMapQuery.TryComp(xform.MapUid, out var podLevel) ? podLevel.Depth : GetAbsoluteAltitude(entity);
                _shieldContainment.ClampVertical(entity, xform.MapUid, plane + oldHeight, plane + next, false);
            }
        }
        else if (!xform.Anchored && entity.Comp2.CanCollide && entity.Comp2.InvMass > 0f &&
            !HasComp<MapGridComponent>(entity) && _zMapQuery.TryComp(xform.MapUid, out var level))
        {
            var from = level.Depth + oldHeight;
            var to = level.Depth + zPhysicsComponent.LocalPosition;
            var altitude = _shieldContainment.ClampVertical(entity, xform.MapUid, from, to,
                _shieldContainment.HasMovementIntent(entity) || oldVelocity > 0f && zPhysicsComponent.VelocityRaiseEvent,
                verticalSpeed: zPhysicsComponent.Velocity);
            if (altitude != to)
            {
                zPhysicsComponent.LocalPosition = altitude - level.Depth;
                zPhysicsComponent.Velocity = 0f;
                distanceToGround = zPhysicsComponent.LocalPosition - zPhysicsComponent.CachedGroundHeight;
            }
        }
        // Mono End

        if (zPhysicsComponent is { Velocity: < 0, Fallable: true })
        {
            if (distanceToGround <= 0.05f)
            {
                if (float.Abs(zPhysicsComponent.Velocity) >= ImpactVelocityLimit)
                {
                    var hitEv = new CEZLevelHitEvent(-zPhysicsComponent.Velocity);
                    RaiseLocalEvent(entity, ref hitEv);

                    var land = new LandEvent(null, true);
                    RaiseLocalEvent(entity, ref land);
                }

                if (float.Abs(zPhysicsComponent.Velocity) < zPhysicsComponent.SleepThreshold)
                {
                    zPhysicsComponent.Velocity = 0;
                    zPhysicsComponent.LocalPosition = zPhysicsComponent.CachedGroundHeight;
                }
                else
                {
                    zPhysicsComponent.Velocity = -zPhysicsComponent.Velocity * zPhysicsComponent.Bounciness;
                }
            }
        }

        if (zPhysicsComponent.LocalPosition < 0)
        {
            if (TryMoveDown(entity))
            {
                if (_zMapQuery.HasComp(xform.MapUid))
                    zPhysicsComponent.LocalPosition += 1;
                if (!sticksToGround && zPhysicsComponent.Fallable)
                {
                    var fallEv = new CEZLevelFallMapEvent();
                    RaiseLocalEvent(entity, ref fallEv);
                }
            }
        }

        if (zPhysicsComponent.LocalPosition >= 1)
        {
            if (HasTileAbove(entity))
            {
                if (zPhysicsComponent.Velocity >= ImpactVelocityLimit)
                {
                    var hitEv = new CEZLevelHitEvent(zPhysicsComponent.Velocity);
                    RaiseLocalEvent(entity, ref hitEv);

                    var land = new LandEvent(null, true);
                    RaiseLocalEvent(entity, ref land);
                }
                zPhysicsComponent.LocalPosition = 1;
                if (zPhysicsComponent.Velocity > 0)
                    zPhysicsComponent.Velocity = -zPhysicsComponent.Velocity * zPhysicsComponent.Bounciness;
            }
            else
            {
                if (TryMoveUp(entity))
                    zPhysicsComponent.LocalPosition -= 1;
                else
                {
                    zPhysicsComponent.LocalPosition = 1f;
                    zPhysicsComponent.Velocity = MathF.Min(0f, zPhysicsComponent.Velocity);
                }
            }
        }

        if (float.Abs(oldVelocity - zPhysicsComponent.Velocity) > 0.001f)
            DirtyField(entity, zPhysicsComponent, nameof(CEZPhysicsComponent.Velocity));

        if (float.Abs(oldHeight - zPhysicsComponent.LocalPosition) > 0.001f)
            DirtyField(entity, zPhysicsComponent, nameof(CEZPhysicsComponent.LocalPosition));

        UpdateGroundStatus(entity);
        SleepUpdate((entity, entity.Comp1), frameTime);
    }

    private void UpdateGroundStatus(Entity<CEZPhysicsComponent, PhysicsComponent> entity)
    {
        if (!entity.Comp1.VelocityGravity || HasComp<MapGridComponent>(entity))
            return;

        var height = entity.Comp1.LocalPosition - entity.Comp1.CachedGroundHeight;
        var status = height > AirborneHeightThreshold ? BodyStatus.InAir : BodyStatus.OnGround;
        if (entity.Comp2.BodyStatus == status)
            return;

        _physicsSystem.SetBodyStatus(entity, entity.Comp2, status);
        var ev = new CEZBodyStatusChangedEvent(status);
        RaiseLocalEvent(entity, ref ev);
    }

    private void SleepUpdate(Entity<CEZPhysicsComponent> entity, float frameTime)
    {
        var distanceToGround = entity.Comp.LocalPosition - entity.Comp.CachedGroundHeight;
        var almostStopped = float.Abs(entity.Comp.Velocity) < entity.Comp.SleepThreshold && float.Abs(distanceToGround) <= 0.01f;

        if (!almostStopped)
        {
            entity.Comp.SleepTimer = 0f;
            return;
        }

        entity.Comp.SleepTimer += frameTime;
        if (entity.Comp.SleepTimer < entity.Comp.TimeToSleep)
            return;

        SleepBody((entity, entity));
    }
}

/// <summary>
/// Raised directed on an entity when its BodyStatus changes due to Z-physics height sync.
/// </summary>
[ByRefEvent]
public readonly record struct CEZBodyStatusChangedEvent(BodyStatus NewStatus);
