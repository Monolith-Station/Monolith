using Content.Server.NPC;
using Content.Server.NPC.HTN;
using Content.Server.NPC.HTN.PrimitiveTasks;
using Content.Server.Physics.Controllers;
using Content.Server.Power.Components;
using Content.Server.Power.EntitySystems;
using Content.Shared.Construction.Components;
using Robust.Shared.Map;
using System.Threading;
using System.Threading.Tasks;

namespace Content.Server._Mono.NPC.HTN.Operators;

/// <summary>
/// Moves parent shuttle to specified target key. Hands the actual steering off to ShipSteeringSystem.
/// </summary>
public sealed partial class ShipMoveToOperator : HTNOperator, IHtnConditionalShutdown
{
    [Dependency] private IEntityManager _entManager = default!;
    private PowerReceiverSystem _power = default!;
    private ShipSteeringSystem _steering = default!;

    /// <summary>
    /// When to shut the task down.
    /// </summary>
    [DataField]
    public HTNPlanState ShutdownState { get; private set; } = HTNPlanState.TaskFinished;

    /// <summary>
    /// When we're finished moving to the target should we remove its key?
    /// </summary>
    [DataField]
    public bool RemoveKeyOnFinish = true;

    /// <summary>
    /// Target Coordinates to move to. This gets removed after execution.
    /// </summary>
    [DataField]
    public string TargetKey = "ShipTargetCoordinates";

    /// <summary>
    /// World angle to try to be at after arrival. This gets removed after execution.
    /// </summary>
    [DataField]
    public string AngleKey = "ShipTargetAngle";

    /// <summary>
    /// Whether to keep facing target if backing off due to RangeTolerance.
    /// </summary>
    [DataField]
    public bool AlwaysFaceTarget = false;

    /// <summary>
    /// Whether to avoid obstacles.
    /// </summary>
    [DataField]
    public bool AvoidCollisions = true;

    /// <summary>
    /// Keep steering on the active task until the plan is interrupted.
    /// </summary>
    [DataField]
    public bool KeepSteering;

    /// <summary>
    /// Whether to avoid shipgun projectiles.
    /// </summary>
    [DataField]
    public bool AvoidProjectiles = false;

    /// <summary>
    /// How unwilling we are to use brake to adjust our velocity. Higher means less willing.
    /// </summary>
    [DataField]
    public float BrakeThreshold = 0.3f;

    /// <summary>
    /// How many evasion sectors to init on the outer ring.
    /// </summary>
    [DataField]
    public int EvasionSectorCount = 24;

    /// <summary>
    /// How many layers of evasion sectors to have.
    /// </summary>
    [DataField]
    public int EvasionSectorDepth = 2;

    /// <summary>
    /// In what radius to search for projectiles in for collision evasion.
    /// </summary>
    [DataField]
    public float ProjectileSearchBounds = 896f;

    /// <summary>
    /// Whether to consider the movement finished if we collide with target.
    /// </summary>
    [DataField]
    public bool FinishOnCollide = true;

    /// <summary>
    /// Velocity below which we count as successfully braked.
    /// Don't care about velocity if null.
    /// </summary>
    [DataField]
    public float? InRangeMaxSpeed = 0.1f;

    /// <summary>
    /// Whether to try to match velocity with target.
    /// </summary>
    [DataField]
    public bool LeadingEnabled = true;

    /// <summary>
    /// Max rotation rate to be considered stationary, if not null.
    /// </summary>
    [DataField]
    public float? MaxRotateRate = null;

    /// <summary>
    /// What movement behavior to use.
    /// </summary>
    [DataField]
    public ShipSteeringMode Mode = ShipSteeringMode.GoToRange;

    /// <summary>
    /// In Orbit mode, how much to angularly offset our destination.
    /// </summary>
    [DataField]
    public float OrbitOffset = 30f;

    /// <summary>
    /// How close we need to get before considering movement finished.
    /// </summary>
    [DataField]
    public float Range = 5f;

    /// <summary>
    /// At most how far inside to have to stay into the desired range. If null, will consider the movement finished while in range.
    /// </summary>
    [DataField]
    public float? RangeTolerance = null;

    /// <summary>
    /// Whether to require us to be anchored.
    /// Here because HTN does not allow us to continuously check a condition by itself.
    /// Ignored if we're not anchorable.
    /// </summary>
    [DataField]
    public bool RequireAnchored = true;

    /// <summary>
    /// Whether to require us to be powered, if we have ApcPowerReceiver.
    /// </summary>
    [DataField]
    public bool RequirePowered = true;

    /// <summary>
    /// Whether to finish if there's another active pilot on the grid.
    /// </summary>
    [DataField]
    public bool RequireSolo = false;

    /// <summary>
    /// Rotation to move at relative to direction to target.
    /// </summary>
    [DataField]
    public float TargetRotation = 0f;

    private const string MovementCancelToken = "ShipMovementCancelToken";

    // needed so it doesn't do it twice
    private bool _raisedEvent = false;

    public override void Initialize(IEntitySystemManager sysManager)
    {
        base.Initialize(sysManager);
        _power = sysManager.GetEntitySystem<PowerReceiverSystem>();
        _steering = sysManager.GetEntitySystem<ShipSteeringSystem>();
    }

    public override async Task<(bool Valid, Dictionary<string, object>? Effects)> Plan(NPCBlackboard blackboard,
        CancellationToken cancelToken)
    {
        if (!blackboard.TryGetValue<EntityCoordinates>(TargetKey, out var targetCoordinates, _entManager))
        {
            return (false, null);
        }

        return (true, new Dictionary<string, object>()
        {
            {NPCBlackboard.OwnerCoordinates, targetCoordinates}
        });
    }

    public override void Startup(NPCBlackboard blackboard)
    {
        base.Startup(blackboard);

        _raisedEvent = false;

        // Need to remove the planning value for execution.
        blackboard.Remove<EntityCoordinates>(NPCBlackboard.OwnerCoordinates);
        if (!blackboard.TryGetValue<EntityCoordinates>(TargetKey, out var targetCoordinates, _entManager))
            return;
        Angle? targetAngle = blackboard.TryGetValue<Angle>(AngleKey, out var keyAngle, _entManager) ? keyAngle : null;

        var uid = blackboard.GetValue<EntityUid>(NPCBlackboard.Owner);

        var comp = _steering.Steer(uid, targetCoordinates);

        if (comp == null)
            return;

        comp.AlwaysFaceTarget = AlwaysFaceTarget;
        comp.AvoidCollisions = AvoidCollisions;
        comp.AvoidProjectiles = AvoidProjectiles;
        comp.BrakeThreshold = BrakeThreshold;
        comp.EvasionSectorCount = EvasionSectorCount;
        comp.EvasionSectorDepth = EvasionSectorDepth;
        comp.ProjectileSearchBounds = ProjectileSearchBounds;
        comp.FinishOnCollide = FinishOnCollide;
        comp.InRangeMaxSpeed = InRangeMaxSpeed;
        comp.InRangeRotation = targetAngle;
        comp.LeadingEnabled = LeadingEnabled;
        comp.MaxRotateRate = MaxRotateRate;
        comp.Mode = Mode;
        comp.NoFinish = KeepSteering || ShutdownState == HTNPlanState.PlanFinished;
        comp.OrbitOffset = Angle.FromDegrees(OrbitOffset);
        comp.Range = Range;
        comp.RangeTolerance = RangeTolerance;
        comp.TargetRotation = TargetRotation;
    }

    public override HTNOperatorStatus Update(NPCBlackboard blackboard, float frameTime)
    {
        var owner = blackboard.GetValue<EntityUid>(NPCBlackboard.Owner);

        if (!_entManager.TryGetComponent<ShipSteererComponent>(owner, out var steerer)
            || !blackboard.TryGetValue<EntityCoordinates>(TargetKey, out var target, _entManager)
            || !_entManager.TryGetComponent<TransformComponent>(owner, out var xform)
            // also fail if we're anchorable but are unanchored and require to be anchored
            || RequireAnchored
                && _entManager.TryGetComponent<AnchorableComponent>(owner, out var anchorable) && !xform.Anchored
            || RequirePowered
                && _entManager.TryGetComponent<ApcPowerReceiverComponent>(owner, out var receiver) && !_power.IsPowered(owner, receiver)
        )
            return HTNOperatorStatus.Failed;

        // ensure we're still steering if we e.g. move grids
        var comp = _steering.Steer(owner, target);
        if (comp == null)
            return HTNOperatorStatus.Failed;

        Angle? targetAngle = blackboard.TryGetValue<Angle>(AngleKey, out var keyAngle, _entManager) ? keyAngle : null;
        comp.InRangeRotation = targetAngle;

        if (KeepSteering)
            return HTNOperatorStatus.Continuing;

        // Just keep moving in the background and let the other tasks handle it.
        if (ShutdownState == HTNPlanState.PlanFinished && steerer.Status == ShipSteeringStatus.Moving)
        {
            return HTNOperatorStatus.Finished;
        }

        if (RequireSolo && _entManager.TryGetComponent<PilotedShuttleComponent>(xform.GridUid, out var piloted) && piloted.ActiveSources > 1)
            return HTNOperatorStatus.Finished;

        return steerer.Status switch
        {
            ShipSteeringStatus.InRange => HTNOperatorStatus.Finished,
            ShipSteeringStatus.Moving => HTNOperatorStatus.Continuing,
            _ => throw new ArgumentOutOfRangeException()
        };
    }

    public void ConditionalShutdown(NPCBlackboard blackboard)
    {
        // Cleanup the blackboard and remove steering.
        if (blackboard.TryGetValue<CancellationTokenSource>(MovementCancelToken, out var cancelToken, _entManager))
        {
            cancelToken.Cancel();
            blackboard.Remove<CancellationTokenSource>(MovementCancelToken);
        }

        if (RemoveKeyOnFinish)
        {
            blackboard.Remove<EntityCoordinates>(TargetKey);
            blackboard.Remove<Angle>(AngleKey);
        }

        var uid = blackboard.GetValue<EntityUid>(NPCBlackboard.Owner);
        _steering.Stop(uid);
        if (!_raisedEvent)
        {
            _raisedEvent = true;
            _entManager.EventBus.RaiseLocalEvent(uid, new SteeringDoneEvent(), false);
        }
    }

    public override void PlanShutdown(NPCBlackboard blackboard)
    {
        base.PlanShutdown(blackboard);

        ConditionalShutdown(blackboard);
    }
}

public record struct SteeringDoneEvent();
