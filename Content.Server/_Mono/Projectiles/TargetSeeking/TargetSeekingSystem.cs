using System.Numerics;
using Content.Shared._Mono.Projectiles;
using Content.Shared._Mono.Company;
using Content.Shared._Mono.Detection;
using Content.Shared._Mono.Ships.Components.Hullmods;
using Robust.Shared.Map.Components;
using Content.Shared.Station;
using Robust.Shared.Prototypes;
using Content.Shared.Interaction;
using Content.Shared.Projectiles;
using Content.Shared.Tag;
using Robust.Server.GameObjects;
using Robust.Shared.Physics.Components;
using Robust.Shared.Timing;
using Robust.Shared.Utility;

namespace Content.Server._Mono.Projectiles.TargetSeeking;

/// <summary>
///     Handles the logic for target-seeking projectiles.
/// </summary>
public sealed partial class TargetSeekingSystem : EntitySystem
{
    [Dependency] private SharedTransformSystem _transform = null!;
    [Dependency] private RotateToFaceSystem _rotateToFace = null!;
    [Dependency] private PhysicsSystem _physics = null!;
    [Dependency] private IGameTiming _gameTiming = default!;
    [Dependency] private TagSystem _tag = default!;
    [Dependency] private SharedStationSystem _station = default!;

    private EntityQuery<ProjectileComponent> _projectileQuery;
    private EntityQuery<PhysicsComponent> _physicsQuery;

    public override void Initialize()
    {
        base.Initialize();

        _projectileQuery = GetEntityQuery<ProjectileComponent>();
        _physicsQuery = GetEntityQuery<PhysicsComponent>();

        SubscribeLocalEvent<TargetSeekingComponent, ProjectileHitEvent>(OnProjectileHit);
        SubscribeLocalEvent<TargetSeekingComponent, EntParentChangedMessage>(OnParentChanged);

        SubscribeLocalEvent<TargetSeekingComponent, ComponentShutdown>(OnTargetSeekingShutdown);
    }

    public void RecordLaunch(Entity<TargetSeekingComponent> missile, EntityUid gun)
    {
        if (!TryComp<TransformComponent>(gun, out var xform) || xform.GridUid is not { } grid)
            return;

        missile.Comp.LaunchGrid = grid;
        missile.Comp.LaunchCompany = GetGridCompany(grid);
    }

    public ProtoId<CompanyPrototype>? GetGridCompany(EntityUid grid)
    {
        if (!TryComp<CompanyComponent>(grid, out var company) &&
            !TryComp<CompanyComponent>(_station.GetOwningStation(grid), out company))
            return null;

        if (company.CompanyName.Id is null or "None")
            return null;

        return company.CompanyName;
    }

    private void OnTargetSeekingShutdown(Entity<TargetSeekingComponent> seekerEntity, ref ComponentShutdown args)
    {
        if (seekerEntity.Comp.CurrentTarget is { } oldTargetEntity)
            OnChangingSeekingTarget(seekerEntity, oldTargetEntity);
    }

    /// <summary>
    /// Called on a seeker when its <see cref="TargetSeekingComponent.CurrentTarget"/> is changed, directed at the new target.
    /// </summary>
    private void OnStartingSeeking(Entity<TargetSeekingComponent, TransformComponent?> seekerTransformEntity, EntityUid newTargetUid)
    {
        if (!Resolve(seekerTransformEntity, ref seekerTransformEntity.Comp2))
            return;

        var startedSeekingEvent = new EntityStartedBeingSeekedTargetEvent(seekerTransformEntity!, seekerTransformEntity.Comp1.ExposesTracking);
        RaiseLocalEvent(newTargetUid, ref startedSeekingEvent);
    }

    /// <summary>
    /// Called on a seeker when it either loses or changes its <see cref="TargetSeekingComponent.CurrentTarget"/>, directed at the old target.
    /// </summary>
    private void OnChangingSeekingTarget(Entity<TargetSeekingComponent, TransformComponent?> seekerTransformEntity, EntityUid oldTargetUid)
    {
        if (!Resolve(seekerTransformEntity, ref seekerTransformEntity.Comp2))
            return;

        // because you shouldn't be calling this outside of SetSeekerTarget and OnTargetSeekingShutdown improperly
        DebugTools.AssertNotNull(seekerTransformEntity.Comp1.CurrentTarget, "When raising EntityStoppedBeingSeekedTarget, CurrentTarget was already set to null!");

        var changedSeekingEvent = new EntityStoppedBeingSeekedTargetEvent(seekerTransformEntity!, seekerTransformEntity.Comp1.ExposesTracking);
        RaiseLocalEvent(oldTargetUid, ref changedSeekingEvent);
    }

    /// <summary>
    /// Sets a target-seeking projectile's <see cref="TargetSeekingComponent.CurrentTarget"/>, and raises
    /// the appropriate events.
    /// </summary>
    // NOTE: In the future, someone could want to change this to separate whether `CurrentTarget` is null with whether the seeker is actually targeting something.
    //       If so, change this to take in whether the seeker should be targeting something, rather than whether the target exists.
    //       Then, you'd be free to set `CurrentTarget` without needing to use this function.. ideally.
    public void SetSeekerTarget(Entity<TargetSeekingComponent> seekerEntity, EntityUid? targetUid, TransformComponent? seekerTransform = null)
    {
        var (_, seekerComponent) = seekerEntity;

        // if the new target is different from the old target,
        if (seekerComponent.CurrentTarget != targetUid)
        {
            // and we had an old target, then raise changing-seeking
            if (seekerComponent.CurrentTarget is { } oldTargetUid)
                OnChangingSeekingTarget((seekerEntity, seekerComponent, seekerTransform), oldTargetUid);

            // and our new target isn't null, then raise starting-seeking
            if (targetUid != null)
                OnStartingSeeking((seekerEntity, seekerComponent, seekerTransform), targetUid.Value);
        }

        seekerComponent.CurrentTarget = targetUid;
    }

    /// <summary>
    /// Called when a target-seeking projectile hits something.
    /// </summary>
    private void OnProjectileHit(EntityUid uid, TargetSeekingComponent component, ref ProjectileHitEvent args)
    {
        // If we hit our actual target, we could perform additional effects here
        if (component.CurrentTarget.HasValue && component.CurrentTarget.Value == args.Target)
        {
            // Target hit successfully
        }

        // Reset the target since we've hit something
        SetSeekerTarget((uid, component), null);
    }

    /// <summary>
    /// Called when a target-seeking projectile changes parent (e.g., enters a grid).
    /// </summary>
    private void OnParentChanged(Entity<TargetSeekingComponent> seekerEntity, ref EntParentChangedMessage args)
    {
        // Check if the projectile has entered a grid
        if (args.Transform.GridUid == null)
            return;

        // Get the shooter's grid to compare
        if (!_projectileQuery.TryGetComponent(seekerEntity.Owner, out var projectile) ||
            !TryComp(projectile.Shooter, out TransformComponent? shooterTransform))
            return;

        var shooterGridUid = shooterTransform.GridUid;
        var currentGridUid = args.Transform.GridUid;

        // If we've entered a different grid than the shooter's grid, disable seeking
        if (currentGridUid != shooterGridUid)
            seekerEntity.Comp.SeekingDisabled = true;
    }

    public override void Update(float frameTime)
    {
        base.Update(frameTime);

        var ticktime = _gameTiming.TickPeriod;

        var query = EntityQueryEnumerator<TargetSeekingComponent, PhysicsComponent, TransformComponent>();
        while (query.MoveNext(out var uid, out var seekingComp, out var body, out var xform))
        {
            if (seekingComp.SeekingDisabled && HasComp<Sandbox.SandboxMissileComponent>(uid))
                continue;

            var acceleration = seekingComp.Acceleration * frameTime;
            // Initialize launch speed.
            if (seekingComp.Launched == false)
            {
                acceleration += seekingComp.LaunchSpeed;
                seekingComp.Launched = true;
            }

            // Apply acceleration in the direction the projectile is facing
            _physics.SetLinearVelocity(uid, body.LinearVelocity + _transform.GetWorldRotation(xform).ToWorldVec() * acceleration, body: body);

            var velLen = body.LinearVelocity.Length();
            // cut off velocity above max
            if (velLen > seekingComp.MaxSpeed)
                _physics.SetLinearVelocity(uid, body.LinearVelocity * (seekingComp.MaxSpeed / velLen), body: body);

            // Skip seeking behavior if disabled (e.g., after entering an enemy grid)
            if (seekingComp.SeekingDisabled)
                continue;

            if (seekingComp.TrackDelay > 0f)
            {
                seekingComp.TrackDelay -= frameTime;
                continue;
            }

            if (seekingComp.CurrentTarget is { } target && !TerminatingOrDeleted(target) &&
                Transform(target).MapID == xform.MapID && TryGetHeatTrack(target, out var source, out var targetPos, out _))
            {
                var offset = targetPos - _transform.GetWorldPosition(xform);
                var targetVelocity = _physics.GetMapLinearVelocity(source);
                var relativeVelocity = targetVelocity - _physics.GetMapLinearVelocity(uid, body, xform);
                var wantAngle = seekingComp.TrackingAlgorithm switch
                {
                    TrackingMethod.Predictive => ApplyPredictiveTracking(offset, targetVelocity, relativeVelocity),
                    TrackingMethod.AdvancedPredictive => CalculateAdvancedTracking(offset, relativeVelocity, seekingComp.Acceleration),
                    _ => offset.ToWorldAngle(),
                };

                _rotateToFace.TryRotateTo(
                    uid,
                    wantAngle,
                    frameTime,
                    seekingComp.Tolerance,
                    seekingComp.TurnRate?.Theta ?? MathF.PI * 2,
                    xform
                );
            }
            else
            {
                if (seekingComp.CurrentTarget != null)
                    SetSeekerTarget((uid, seekingComp), null, xform);
                AcquireTarget(uid, seekingComp, xform);
            }
        }
    }

    public bool TryGetHeatTrack(EntityUid target, out EntityUid source, out Vector2 position, out float heat)
    {
        source = target;
        position = default;
        heat = 0f;
        if (!_physicsQuery.TryComp(target, out var body))
            return false;

        if (!HasComp<MapGridComponent>(target))
        {
            position = _transform.GetWorldPosition(target);
            heat = TryComp<ThermalSignatureComponent>(target, out var pointSignature) && pointSignature.TotalHeat > 0f
                ? pointSignature.TotalHeat : 1f;
            return true;
        }

        if (!TryComp<ThermalSignatureComponent>(target, out var signature) || !(signature.TotalHeat > 0f))
            return false;

        heat = signature.TotalHeat;
        if (TryComp<ShipThermalSignatureReductionGridComponent>(target, out var insulation))
            heat *= insulation.ReductionCoefficient;

        if (signature.HottestSource is { } hot && !TerminatingOrDeleted(hot) && Transform(hot).GridUid == target)
        {
            source = hot;
            position = _transform.GetWorldPosition(hot);
        }
        else
        {
            position = Vector2.Transform(body.LocalCenter, _transform.GetWorldMatrix(target));
        }

        return heat > 0f;
    }

    public void AcquireTarget(EntityUid uid, TargetSeekingComponent component, TransformComponent transform)
    {
        var bestSignal = 0f;
        EntityUid? bestTarget = null;
        var sourcePos = _transform.GetWorldPosition(transform);
        var rotation = _transform.GetWorldRotation(transform);
        var rangeSquared = component.DetectionRange * component.DetectionRange;
        EntityUid? launchGrid = component.LaunchGrid;
        if (launchGrid == null && _projectileQuery.TryComp(uid, out var projectile) &&
            TryComp<TransformComponent>(projectile.Shooter, out var shooter))
            launchGrid = shooter.GridUid;

        var targets = EntityQueryEnumerator<TargetSeekingTargetComponent, TransformComponent>();
        while (targets.MoveNext(out var marker, out var rules, out var targetXform))
        {
            var target = targetXform.GridUid ?? marker;
            if (target == launchGrid || target == uid || targetXform.MapID != transform.MapID ||
                (component.Tag is { } tag ? !_tag.HasTag(target, tag) : rules.RequireSeekerWhitelist) ||
                !TryGetHeatTrack(target, out _, out var position, out var heat))
                continue;

            var offset = position - sourcePos;
            var distanceSquared = offset.LengthSquared();
            var signal = heat / MathF.Max(1f, distanceSquared);
            if (distanceSquared > rangeSquared || signal <= bestSignal ||
                Math.Abs(Angle.ShortestDistance(rotation, offset.ToWorldAngle()).Degrees) > component.ScanArc / 2 ||
                component.LaunchCompany is { } company && GetGridCompany(target) == company)
                continue;

            bestSignal = signal;
            bestTarget = target;
        }

        if (bestTarget.HasValue)
            SetSeekerTarget((uid, component), bestTarget, transform);
    }

    private static Angle ApplyPredictiveTracking(Vector2 offset, Vector2 targetVelocity, Vector2 relativeVelocity)
    {
        var distance = offset.Length();
        var closingRate = distance > 0f ? -Vector2.Dot(relativeVelocity, offset) / distance : 0f;
        var timeToIntercept = closingRate > 0f ? MathF.Max(distance / closingRate, 0.1f) : 0.1f;
        return (offset + targetVelocity * timeToIntercept).ToWorldAngle();
    }

    /// <summary>
    /// More advanced and accurate tracking.
    /// Works best for missiles with low friction and high max speed, where they spend all or most of their lifetime accelerating and being under max speed.
    /// </summary>
    // see: https://github.com/Ilya246/orbitfight/blob/master/src/entities.cpp for original
    public float CalculateAdvancedTrackingTime(Vector2 relPos, Vector2 relVel, float accel)
    {
        const int guidanceIterations = 3;

        var vel = relVel.Length();
        var refVec = vel == 0f ? new Vector2(1f, 0f) : relVel / vel;
        var projX = Vector2.Dot(relPos, refVec);
        var projY = relPos.Y * refVec.X - relPos.X * refVec.Y;
        var itime = GuessInterceptTime(0f, -projX, -vel, projY, accel);
        for (var i = 0; i < guidanceIterations; i++)
            itime = GuessInterceptTime(itime, -projX, -vel, projY, accel);

        return itime;

        // the explanation for how this works would take more space than the enclosing method so it's not included here
        float GuessInterceptTime(float prev, float x0, float vel, float y0, float accel)
        {
            var x = x0 + vel * prev;
            var d = MathF.Sqrt(x * x + y0 * y0);
            var dd = vel * x / d;
            return (dd + MathF.Sqrt(dd * dd + 2f * accel * (d - dd * prev))) / (accel);
        }
    }

    public Angle CalculateAdvancedTracking(Vector2 relPos, Vector2 relVel, float accel)
    {
        var itime = CalculateAdvancedTrackingTime(relPos, relVel, accel);
        var targetRot = (relPos + relVel * itime).ToWorldAngle();

        return targetRot;
    }

}
