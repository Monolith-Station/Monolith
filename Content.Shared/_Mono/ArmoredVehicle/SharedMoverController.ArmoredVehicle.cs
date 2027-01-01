using System.Numerics;
using Content.Shared._Mono.ArmoredVehicle;
using Content.Shared.Movement.Components;
using Robust.Shared.Physics.Components;

namespace Content.Shared.Movement.Systems;

public abstract partial class SharedMoverController
{
    [Dependency] private SharedAppearanceSystem _appearance = default!;
    private EntityQuery<ArmoredHullComponent> _armoredHullQuery;

    private void HandleWheeledMovement(Entity<InputMoverComponent> mover, ArmoredHullComponent hull,
        PhysicsComponent body, TransformComponent xform, MovementSpeedModifierComponent? speeds, bool weightless,
        float frameTime)
    {
        if (weightless || speeds == null)
            return;

        var buttons = mover.Comp.HeldMoveButtons;
        var throttle = buttons & (MoveButtons.Up | MoveButtons.Down);
        var braking = !hull.EngineRunning || throttle == (MoveButtons.Up | MoveButtons.Down);
        var limit = mover.Comp.Sprinting ? speeds.CurrentSprintSpeed : speeds.CurrentWalkSpeed;
        var target = throttle switch
        {
            MoveButtons.Up => limit,
            MoveButtons.Down => -MathF.Min(limit, hull.ReverseSpeed),
            _ => 0f,
        };
        if (braking)
            target = 0f;

        var velocity = body.LinearVelocity;
        if (velocity == Vector2.Zero && target == 0f && mover.Comp.WishDir == Vector2.Zero)
            return;

        if (target != 0f && TryComp<AmphibiousHullComponent>(mover.Owner, out var amphibious) &&
            MapGridQuery.TryComp(xform.GridUid, out var grid) &&
            _mapSystem.TryGetTileRef(xform.GridUid.Value, grid, xform.Coordinates, out var tile) &&
            tile.Tile.TypeId == _tileDefinitionManager[amphibious.ShallowTile.Id].TileId)
            target *= amphibious.WaterSpeed;

        var heading = _transform.GetWorldRotation(xform);
        var forward = heading.ToWorldVec();
        var speed = Vector2.Dot(velocity, forward);
        var sideways = velocity - forward * speed;
        if (speed * target < 0f)
        {
            target = 0f;
            braking = true;
        }

        var rate = speeds.Acceleration;
        if (!braking && target == 0f)
            rate = hull.CoastDeceleration;
        else if (braking || MathF.Abs(speed) > MathF.Abs(target))
            rate = hull.Braking;
        speed += Math.Clamp(target - speed, -rate * frameTime, rate * frameTime);

        var steer = (buttons & (MoveButtons.Left | MoveButtons.Right)) switch
        {
            MoveButtons.Left => 1,
            MoveButtons.Right => -1,
            _ => 0,
        };
        if (steer != 0 && speed != 0f)
        {
            var maxRate = MathHelper.DegreesToRadians(hull.TurnRate);
            var turn = steer * Math.Clamp(speed / hull.TurnRadius, -maxRate, maxRate) * frameTime;
            _transform.SetLocalRotation(mover.Owner, xform.LocalRotation + turn, xform);
            forward = (heading + turn).ToWorldVec();
        }

        var slip = sideways.Length();
        var grip = hull.Braking * frameTime;
        var drive = forward * speed;
        var result = slip > grip ? drive + sideways * (1f - grip / slip) : drive;
        PhysicsSystem.SetLinearVelocity(mover.Owner, result, body: body);

        var rolling = MathF.Abs(speed) >= hull.MinimumRollSpeed;
        if (rolling != (mover.Comp.WishDir != Vector2.Zero))
            _appearance.SetData(mover.Owner, ArmoredHullVisuals.Rolling, rolling);
        SetWishDir(mover, rolling ? drive : Vector2.Zero);
    }
}
