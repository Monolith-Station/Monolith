using System.Numerics;
using Content.Shared.Movement.Components;
using Content.Shared.Movement.Systems;
using Prometheus;
using Robust.Shared;
using Robust.Shared.Configuration;
using Robust.Shared.Physics.Components;

namespace Content.Server.Physics.Controllers;

public sealed partial class MoverController
{
    [Dependency] private IConfigurationManager _movementConfig = default!;

    private const string TickInputs = "movement.tick_inputs";
    private static Counter _inputPasses = Metrics.CreateCounter("monolith_movement_input_passes",
        "Full server movement and piloting input passes.");

    private bool _tickInputs;
    private bool _rosterChanged;
    private int _steps;
    private int _remainingSteps;

    private void InitializeMovementSteps()
    {
        SubscribeLocalEvent<ActiveInputMoverComponent, ComponentStartup>(OnActiveMoverStartup);
        SubscribeLocalEvent<ActiveInputMoverComponent, ComponentRemove>(OnActiveMoverRemove);

        if (!_movementConfig.IsCVarRegistered(TickInputs))
            _movementConfig.RegisterCVar(TickInputs, true, CVar.SERVERONLY);

        Subs.CVar<bool>(_movementConfig, TickInputs, value => _tickInputs = value, true);
        Subs.CVar(_movementConfig, CVars.TargetMinimumTickrate, UpdateMovementSteps, true);
        Subs.CVar(_movementConfig, CVars.NetTickrate, UpdateMovementSteps);
    }

    private void OnActiveMoverStartup(Entity<ActiveInputMoverComponent> ent, ref ComponentStartup args)
    {
        _rosterChanged = true;
    }

    private void OnActiveMoverRemove(Entity<ActiveInputMoverComponent> ent, ref ComponentRemove args)
    {
        _rosterChanged = true;
    }

    private void UpdateMovementSteps(int value)
    {
        var target = _movementConfig.GetCVar(CVars.TargetMinimumTickrate);
        var ticks = _movementConfig.GetCVar(CVars.NetTickrate);
        _steps = (int) MathF.Ceiling((float) target / ticks);
    }

    private bool ContinueMovementStep(float frameTime)
    {
        var first = _remainingSteps == 0 || PhysicsSystem.EffectiveCurTime == Timing.CurTime;
        if (first)
            _remainingSteps = _tickInputs && PhysicsSystem.EffectiveCurTime != null ? Math.Max(0, _steps - 1) : 0;
        else
            _remainingSteps--;

        if (first || _rosterChanged)
        {
            _rosterChanged = false;
            UsedMobMovement.Clear();
            _pilotInputs.Clear();
            if (PhysicsSystem.MetricsEnabled)
                _inputPasses.Inc();
            return false;
        }

        foreach (var ent in _moversToUpdate)
        {
            var uid = ent.Owner;
            if (ent.Comp.Deleted || IsPaused(uid) && !_ghostQuery.HasComp(uid))
            {
                UsedMobMovement.Remove(uid);
                continue;
            }

            if (IsStationary(ent))
                continue;

            UsedMobMovement.Remove(uid);
            HandleMobMovement(ent, frameTime);
        }

        HandleShuttleMovement(frameTime);
        return true;
    }

    private bool IsStationary(Entity<InputMoverComponent> ent)
    {
        var (uid, mover) = ent;
        return mover.WishDir == Vector2.Zero && mover.HeldMoveButtons == MoveButtons.None && mover.CanMove &&
               mover.RelativeRotation == mover.TargetRelativeRotation &&
               PhysicsQuery.TryComp(uid, out var body) && body.BodyStatus == BodyStatus.OnGround &&
               body.LinearVelocity == Vector2.Zero && body.AngularVelocity == 0f &&
               XformQuery.TryComp(uid, out var xform) && xform.GridUid != null && xform.GridUid == mover.RelativeEntity &&
               !RelayTargetQuery.HasComp(uid) && !RelayQuery.HasComp(uid) &&
               (!PullableQuery.TryComp(uid, out var pullable) || !pullable.BeingPulled) && UseMobMovement(uid);
    }

    public override void UpdateAfterSolve(bool prediction, float frameTime)
    {
        if (_remainingSteps == 0)
            base.UpdateAfterSolve(prediction, frameTime);
    }
}
