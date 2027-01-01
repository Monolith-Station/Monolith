using Content.Client.Verbs;
using Content.Shared._ES.Weapons.Ranged.Attachments;
using Content.Shared._ES.Weapons.Ranged.Attachments.Components;
using Content.Shared._Goobstation.Weapons.SmartGun;
using Content.Shared.ActionBlocker;
using Content.Shared.Hands.Components;
using Content.Shared.Weapons.Ranged.Components;
using Robust.Client.Input;
using Robust.Client.Player;
using Robust.Shared.Input.Binding;

namespace Content.Client._Mono.Weapons.Ranged.Systems;

public sealed partial class WeaponSwitchSystem : EntitySystem
{
    public const string LightCommand = "ToggleWeaponLight";
    public const string LaserCommand = "ToggleWeaponLaser";

    [Dependency] private IInputManager _input = default!;
    [Dependency] private IPlayerManager _player = default!;
    [Dependency] private ActionBlockerSystem _actionBlocker = default!;
    [Dependency] private ESSharedGunAttachmentsSystem _attachments = default!;
    [Dependency] private VerbSystem _verbs = default!;

    public override void Initialize()
    {
        base.Initialize();
        _input.SetInputCommand(LightCommand, InputCmdHandler.FromDelegate(_ => Toggle(laser: false)));
        _input.SetInputCommand(LaserCommand, InputCmdHandler.FromDelegate(_ => Toggle(laser: true)));
    }

    public override void Shutdown()
    {
        _input.SetInputCommand(LightCommand, null);
        _input.SetInputCommand(LaserCommand, null);
        base.Shutdown();
    }

    private void Toggle(bool laser)
    {
        if (_player.LocalEntity is not { } user || !TryComp<HandsComponent>(user, out var hands) ||
            hands.ActiveHandEntity is not { } gun || !HasComp<GunComponent>(gun) || !_actionBlocker.CanInteract(user, gun))
            return;

        if (laser)
        {
            if (TryComp<LaserPointerComponent>(gun, out var pointer))
                _verbs.ExecuteVerb(gun, _attachments.GetLaserVerb((gun, pointer)));
            return;
        }

        if (TryComp<ESAttachableGunComponent>(gun, out var slots) &&
            _attachments.GetLightVerb((gun, slots), user) is { } verb)
            _verbs.ExecuteVerb(gun, verb);
    }
}
