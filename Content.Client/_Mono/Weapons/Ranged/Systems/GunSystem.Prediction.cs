using System.Numerics;
using Content.Client.UserInterface.Systems.Actions;
using Content.Shared._Mono.Weapons.Ranged.Components;
using Content.Shared.CombatMode;
using Content.Shared.Projectiles;
using Content.Shared.Weapons.Hitscan.Components;
using Content.Shared.Weapons.Hitscan.Events;
using Content.Shared.Weapons.Hitscan.Systems;
using Content.Shared.Weapons.Ranged;
using Content.Shared.Weapons.Ranged.Components;
using Content.Shared.Weapons.Ranged.Events;
using Robust.Shared.Input;
using Robust.Shared.Input.Binding;
using Robust.Shared.Map;
using Robust.Shared.Prototypes;

namespace Content.Client.Weapons.Ranged.Systems;

public sealed partial class GunSystem
{
    [Dependency] private HitscanBasicRaycastSystem _beamTrace = default!;
    [Dependency] private HitscanBasicVisualsSystem _beamVisuals = default!;

    private void InitializeTrigger()
    {
        CommandBinds.Builder
            .BindAfter(EngineKeyFunctions.Use, new PointerInputCmdHandler(OnTrigger, ignoreUp: false), typeof(ActionUIController))
            .Bind(EngineKeyFunctions.UseSecondary, new PointerInputCmdHandler(OnTrigger, ignoreUp: false))
            .Register<GunSystem>();
    }

    public override void Shutdown()
    {
        CommandBinds.Unregister<GunSystem>();
        base.Shutdown();
    }

    private bool TriggerReady(GunComponent gun) => gun.NextFire <= FireTime &&
        (gun.BurstActivated || gun.SelectedMode != SelectiveFire.SemiAuto || gun.ShotCounter == 0);

    private bool OnTrigger(in PointerInputCmdHandler.PointerInputCmdArgs args)
    {
        if (_inputSystem.Predicted || !Timing.IsFirstTimePredicted || !Timing.InPrediction ||
            _player.LocalEntity is not { } player || args.Session?.AttachedEntity != player ||
            !TryComp<CombatModeComponent>(player, out var mode) || !mode.IsInCombatMode ||
            !TryGetGun(player, out var gun) || !CanPredictGun(player, gun))
            return false;

        var key = gun.Comp.UseKey ? EngineKeyFunctions.Use : EngineKeyFunctions.UseSecondary;
        if (args.OriginalMessage.InputFunctionId != _inputManager.NetworkBindMap.KeyFunctionID(key))
            return false;

        if (args.State == BoundKeyState.Up)
        {
            if (gun.Comp.ShotCounter != 0 && !gun.Comp.BurstActivated)
                RaisePredictiveEvent(new RequestStopShootEvent { Gun = GetNetEntity(gun) });
        }
        else if (TriggerReady(gun.Comp) && args.Coordinates.IsValid(EntityManager))
        {
            var mouse = TransformSystem.ToMapCoordinates(args.Coordinates);
            if (mouse.MapId == Transform(player).MapID)
                RequestShot(player, gun, mouse);
        }

        return false;
    }

    private void PredictBeam(EntityUid shooter, Entity<GunComponent> gun, EntityCoordinates origin, Angle angle,
        EntityPrototype bullet, SharedProjectileSystem.ZShot? zShot)
    {
        if (!bullet.TryComp<HitscanBasicRaycastComponent>(out var ray, Factory) ||
            !bullet.TryComp<HitscanBasicVisualsComponent>(out var visuals, Factory) ||
            bullet.TryComp<ProjectileSpreadComponent>(out _, Factory))
            return;

        var direction = angle.ToVec();
        var trace = new HitscanTraceEvent
        {
            Gun = gun,
            Shooter = shooter,
            Target = gun.Comp.Target,
            FromCoordinates = origin,
            ShotDirection = direction,
            ZDestination = zShot is { } plan ? Projectiles.GetZShotDestination(plan, direction) : null,
        };
        bullet.TryComp<HitscanBasicDamageComponent>(out var shot, Factory);
        var result = _beamTrace.TraceSegment(ray, trace, shot);
        var muzzle = bullet.TryComp<InfantryRoundComponent>(out _, Factory) &&
                     TryComp<InfantryGunVisualsComponent>(gun, out var style) &&
                     (style.MuzzleStyle ?? style.Style) != InfantryShotStyle.None;
        if (_beamVisuals.GetEffects(in result, visuals, muzzle) is { } effects)
            OnHitscan(effects);
        if (!result.ToOpening || trace.ZDestination is not { } destination)
            return;

        var continuation = _beamTrace.TraceSegment(ray, trace, shot, destination);
        if (_beamVisuals.GetEffects(in continuation, visuals, muzzle) is { } next)
            OnHitscan(next);
    }

    private void PredictRound(EntityUid shooter, Entity<GunComponent> gun, (EntityUid? Entity, IShootable Shootable) ammo,
        EntityCoordinates origin, Vector2 velocity, Angle aim, Angle angle, byte style, float offset, SharedProjectileSystem.ZShot? zShot)
    {
        EntityPrototype? bullet;
        if (ammo.Shootable is CartridgeAmmoComponent cartridge)
        {
            if (cartridge.Spent || !ProtoManager.TryIndex(cartridge.Prototype, out bullet))
                return;
        }
        else
        {
            if (ammo.Entity is not { } round || !TryComp(round, out MetaDataComponent? meta) || meta.EntityPrototype == null)
                return;
            bullet = meta.EntityPrototype;
        }

        if (bullet.TryComp<HitscanAmmoComponent>(out _, Factory))
        {
            PredictBeam(shooter, gun, origin, angle, bullet, zShot);
            return;
        }

        if (!_gameStates.IsPredictionEnabled || gun.Comp.ProjectileSpeedModified <= 0f)
            return;

        if (!bullet.TryComp<ProjectileSpreadComponent>(out var pellets, Factory))
        {
            _infantryShots.PredictShot(shooter, gun, bullet, origin, angle, velocity, style, offset, zShot);
            return;
        }

        if (!ProtoManager.TryIndex(pellets.Proto, out var pellet))
            return;

        var spread = GetPelletSpread(gun, pellets);
        for (var i = 0; i < pellets.Count; i++)
        {
            var direction = PelletAngle(aim, spread, i, pellets.Count);
            var shotStyle = style != 0 && i != pellets.Count / 2 ? (byte) (style | InfantryShotVisualProfilePrototype.SecondaryPellet) : style;
            _infantryShots.PredictShot(shooter, gun, i == 0 ? bullet : pellet, origin, direction, velocity, shotStyle, offset, zShot);
        }
    }
}
