using System.Numerics;
using Content.Client.Gameplay;
using Content.Shared._Goobstation.Weapons.SmartGun;
using Content.Shared.CombatMode;
using Content.Shared.Hands.Components;
using Content.Shared.Wieldable.Components;
using Robust.Client.GameObjects;
using Robust.Client.Graphics;
using Robust.Client.Input;
using Robust.Client.Player;
using Robust.Client.State;
using Robust.Shared.Map;
using Robust.Shared.Prototypes;

namespace Content.Client._Goobstation.Weapons.LaserPointer;

public sealed partial class LaserPointerSystem : SharedLaserPointerSystem
{
    [Dependency] private IOverlayManager _overlay = default!;
    [Dependency] private IPrototypeManager _prototype = default!;
    [Dependency] private IPlayerManager _player = default!;
    [Dependency] private IEyeManager _eye = default!;
    [Dependency] private IInputManager _input = default!;
    [Dependency] private IStateManager _state = default!;
    [Dependency] private TransformSystem _transform = default!;

    public override void Initialize()
    {
        base.Initialize();

        _overlay.AddOverlay(new LaserPointerOverlay(EntityManager, _prototype));
    }

    public override void Shutdown()
    {
        base.Shutdown();

        _overlay.RemoveOverlay<LaserPointerOverlay>();
    }

    public override void Update(float frameTime)
    {
        base.Update(frameTime);

        if (!Timing.IsFirstTimePredicted)
            return;

        // Mono Start
        if (_player.LocalEntity is not { } player || !TryComp<HandsComponent>(player, out var hands) ||
            hands.ActiveHandEntity is not { } held || !TryComp<LaserPointerComponent>(held, out var pointer) ||
            !pointer.Enabled || TryComp<WieldableComponent>(held, out var wieldable) && !wieldable.Wielded ||
            !TryComp(player, out TransformComponent? xform))
            return;
        // Mono End

        EntityUid? hovered = null;
        MapCoordinates? mousePos = null;
        if (_state.CurrentState is GameplayStateBase screen && TryComp(player, out CombatModeComponent? combat) &&
            combat.IsInCombatMode)
        {
            mousePos = _eye.PixelToMap(_input.MouseScreenPosition);

            if (mousePos.Value.MapId == MapId.Nullspace)
                mousePos = null;
            else
                hovered = screen.GetDamageableClickedEntity(mousePos.Value);
        }

        Vector2? dir = mousePos == null ? null : mousePos.Value.Position - _transform.GetWorldPosition(xform);

        RaisePredictiveEvent(new LaserPointerEntityHoveredEvent(GetNetEntity(hovered), dir, GetNetEntity(held))); // Mono
    }
}
