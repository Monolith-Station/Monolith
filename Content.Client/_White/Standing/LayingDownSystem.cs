using Content.Client.Rotation; // Mono
using Content.Shared._White.Standing;
using Content.Shared.Buckle;
using Content.Shared.CCVar; // Mono
using Content.Shared.Rotation;
using Content.Shared.Standing;
using Robust.Client.GameObjects;
using Robust.Client.Graphics;
// Mono Start
using Robust.Client.Player;
using Robust.Shared.Configuration;
using Robust.Shared.Input;
using Robust.Shared.Input.Binding;
// Mono End
using Robust.Shared.Timing;

namespace Content.Client._White.Standing;

// Mono
public sealed partial class LayingDownSystem : SharedLayingDownSystem
{
    [Dependency] private IGameTiming _timing = default!;
    [Dependency] private IEyeManager _eyeManager = default!;
    [Dependency] private StandingStateSystem _standing = default!;
    [Dependency] private AnimationPlayerSystem _animation = default!;
    [Dependency] private SharedBuckleSystem _buckle = default!;
    [Dependency] private IConfigurationManager _cfg = default!;
    [Dependency] private IPlayerManager _player = default!;

    public override void Initialize()
    {
        base.Initialize();

        SubscribeLocalEvent<LayingDownComponent, MoveEvent>(OnMovementInput);
        SubscribeLocalEvent<LayingDownComponent, AppearanceChangeEvent>(OnAppearanceChange,
            before: new[] { typeof(RotationVisualizerSystem) });

        CommandBinds.Builder
            .Bind(EngineKeyFunctions.UseSecondary, new PointerInputCmdHandler(OnUseSecondary, outsidePrediction: true))
            .Register<LayingDownSystem>();
    }

    public override void Shutdown()
    {
        CommandBinds.Unregister<LayingDownSystem>();
        base.Shutdown();
    }

    protected override bool WantsAutoGetUp(EntityUid uid) => uid == _player.LocalEntity && _cfg.GetCVar(CCVars.AutoGetUp);

    private bool OnUseSecondary(in PointerInputCmdHandler.PointerInputCmdArgs args)
    {
        if (args.Session?.AttachedEntity is not { } uid || args.EntityUid != uid || !Combat.IsInCombatMode(uid) ||
            !HasComp<LayingDownComponent>(uid) || !_standing.IsDown(uid))
            return false;

        RaisePredictiveEvent(new ForceStandUpEvent());
        return true;
    }

    private void OnMovementInput(EntityUid uid, LayingDownComponent component, MoveEvent args)
    {
        if (!_timing.IsFirstTimePredicted || !_standing.IsDown(uid) || _buckle.IsBuckled(uid) ||
            _animation.HasRunningAnimation(uid, "rotate") || !TryComp<SpriteComponent>(uid, out var sprite) ||
            !TryComp<RotationVisualsComponent>(uid, out var rotationVisuals))
            return;

        rotationVisuals.HorizontalRotation = GetRotation(args.Component);
        sprite.Rotation = rotationVisuals.HorizontalRotation;
    }

    private void OnAppearanceChange(Entity<LayingDownComponent> ent, ref AppearanceChangeEvent args)
    {
        if (_standing.IsDown(ent) && !_buckle.IsBuckled(ent) && TryComp<RotationVisualsComponent>(ent, out var visuals))
            visuals.HorizontalRotation = GetRotation(Transform(ent));
    }

    private Angle GetRotation(TransformComponent transform)
    {
        var rotation = transform.WorldRotation + _eyeManager.CurrentEye.Rotation;
        return rotation.GetDir() is Direction.SouthEast or Direction.East or Direction.NorthEast or Direction.North
            ? Angle.FromDegrees(270)
            : Angle.FromDegrees(90);
    }
}
