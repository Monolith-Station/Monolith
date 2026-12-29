using Content.Shared._Mono.ArmoredVehicle;
using Content.Shared.Movement.Components;
using Content.Shared.Movement.Events;
using Content.Shared.Movement.Systems;
using Robust.Shared.Audio;
using Robust.Shared.Audio.Systems;

namespace Content.Server._Mono.ArmoredVehicle;

public sealed partial class ArmoredVehicleSystem
{
    [Dependency] private SharedAudioSystem _audio = default!;

    private void OnThrottle(Entity<ArmoredVehicleComponent> hull, ref MoveInputEvent args)
    {
        if (args.HasDirectionalMovement == ((args.OldMovement & MoveButtons.AnyDirection) != 0) ||
            !TryComp<ArmoredHullComponent>(hull, out var engine) || !engine.EngineRunning)
            return;

        SetMotorLoop(hull, args.HasDirectionalMovement);
        SetMotorLoop(hull.Comp.Plant, args.HasDirectionalMovement);
    }

    private void SetMotorAudio(Entity<ArmoredVehicleComponent> hull, bool enabled)
    {
        var driving = TryComp<InputMoverComponent>(hull, out var mover) && (mover.HeldMoveButtons & MoveButtons.AnyDirection) != 0;
        SwitchMotor(hull, enabled, driving);
        SwitchMotor(hull.Comp.Plant, enabled, driving);
    }

    private void SwitchMotor(EntityUid uid, bool enabled, bool driving)
    {
        if (!TryComp<VehicleMotorAudioComponent>(uid, out var motor))
            return;

        _audio.Stop(motor.Transition);
        motor.Transition = _audio.PlayPvs(enabled ? motor.StartSound : motor.StopSound, uid)?.Entity;
        if (enabled)
            SetMotorLoop(uid, driving, motor);
        else
            motor.Stream = _audio.Stop(motor.Stream);
    }

    private void SetMotorLoop(EntityUid uid, bool driving, VehicleMotorAudioComponent? motor = null)
    {
        if (!Resolve(uid, ref motor, false))
            return;

        _audio.Stop(motor.Stream);
        var sound = driving ? motor.DriveSound : motor.IdleSound;
        motor.Stream = _audio.PlayPvs(sound, uid, sound.Params.WithLoop(true))?.Entity;
    }

    private void PlayBoth(Entity<ArmoredVehicleComponent> hull, SoundSpecifier sound)
    {
        _audio.PlayPvs(sound, hull);
        if (Exists(hull.Comp.Shell))
            _audio.PlayPvs(sound, hull.Comp.Shell);
    }

    private void PlayCabin(Entity<ArmoredVehicleComponent> hull, SoundSpecifier sound)
    {
        if (!Exists(hull.Comp.Shell))
            return;

        _audio.PlayPvs(sound, hull.Comp.Shell);
        if (hull.Comp.Driver is { } driver && TryComp<EyeComponent>(driver, out var eye) && eye.Target == hull.Owner)
            _audio.PlayGlobal(sound, driver);
    }
}
