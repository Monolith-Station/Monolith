using Content.Client._ES.Weapons.Ranged.Attachments;
using Content.Client._RMC14.CombatMode;
using Content.Client._White.Overlays;
using Content.Client.Hands.Systems;
using Content.Shared._CE.ZLevels.Core.Components;
using Content.Shared._CE.ZLevels.Core.EntitySystems;
using Content.Shared._ES.Weapons.Ranged.Attachments.Components;
using Content.Shared._Mono.Expeditions;
using Content.Shared.Administration;
using Content.Shared.Verbs;
using Content.Shared.Wieldable.Components;
using Robust.Client.Graphics;
using Robust.Client.Player;
using Robust.Client.UserInterface;
using Robust.Shared.Console;
using Robust.Shared.Containers;

namespace Content.Client._Mono.Overlays;

public sealed partial class ThermalScopeSystem : EntitySystem
{
    internal const string PowerCommand = "thermalsight";
    internal const string PolarityCommand = "thermalpolarity";

    [Dependency] private HandsSystem _hands = default!;
    [Dependency] private IPlayerManager _player = default!;
    [Dependency] private CESharedZLevelsSystem _levels = default!;
    [Dependency] private ESGunAttachmentsSystem _attachments = default!;
    [Dependency] private ThermalVisionSystem _thermals = default!;
    [Dependency] private IUserInterfaceManager _ui = default!;
    [Dependency] private IEyeManager _eye = default!;

    private EntityUid? _lastGun;
    private ThermalScopeComponent? _scope;

    public bool DisplayActive { get; private set; }

    public override void Initialize()
    {
        base.Initialize();
        UpdatesBefore.Add(typeof(RMCCombatModeUISystem));
        SubscribeLocalEvent<GetVerbsEvent<Verb>>(OnVerbs);
        SubscribeLocalEvent<ThermalScopeComponent, EntGotInsertedIntoContainerMessage>(OnScopeMoved);
        SubscribeLocalEvent<ThermalScopeComponent, EntGotRemovedFromContainerMessage>(OnScopeMoved);
    }

    internal void ToggleHeld(bool polarity)
    {
        if (_hands.GetActiveHandEntity() is not { } held || Scope(held) is not { } scope)
            return;

        if (polarity)
            scope.LocalWhiteHot = !(scope.LocalWhiteHot ?? scope.WhiteHot);
        else
            scope.DisplayOff = !scope.DisplayOff;
    }

    internal string? GetStatus(EntityUid uid)
    {
        if (Scope(uid) is not { } scope)
            return null;

        var white = scope.LocalWhiteHot ?? scope.WhiteHot;
        var mode = Loc.GetString(white ? "thermal-color-white-hot" : "thermal-color-black-hot");
        return Loc.GetString(scope.DisplayOff ? "thermal-scope-status-off" : "thermal-scope-status-on", ("mode", mode));
    }

    private void OnScopeMoved(EntityUid uid, ThermalScopeComponent scope, ContainerModifiedMessage args)
    {
        if (_lastGun == args.Container.Owner)
            _lastGun = null;
    }

    private ThermalScopeComponent? Scope(EntityUid uid)
    {
        if (_lastGun == uid)
            return _scope;

        _lastGun = uid;
        if (TryComp<ThermalScopeComponent>(uid, out _scope))
            return _scope;

        if (!TryComp<ESAttachableGunComponent>(uid, out var gun))
            return null;

        foreach (var slot in gun.Slots)
        {
            if (_attachments.TryGetAttachment((uid, gun), slot, out var optic) &&
                TryComp<ThermalScopeComponent>(optic.Value.Owner, out _scope))
                return _scope;
        }

        return null;
    }

    private void OnVerbs(GetVerbsEvent<Verb> args)
    {
        if (!args.CanInteract || !args.CanAccess || Scope(args.Target) is not { } scope)
            return;

        var enable = scope.DisplayOff;
        args.Verbs.Add(new Verb
        {
            Text = Loc.GetString(enable ? "thermal-scope-on" : "thermal-scope-off"),
            ClientExclusive = true,
            Act = () => scope.DisplayOff = !enable,
        });

        var next = !(scope.LocalWhiteHot ?? scope.WhiteHot);
        args.Verbs.Add(new Verb
        {
            Text = Loc.GetString(next ? "thermal-scope-white" : "thermal-scope-black"),
            ClientExclusive = true,
            Act = () => scope.LocalWhiteHot = next,
        });
    }

    private bool LookingUp()
    {
        return _player.LocalEntity is { } user && TryComp<CEZLevelViewerComponent>(user, out var viewer) &&
               viewer.LookUp && Transform(user).MapUid is { } map && _levels.TryMapUp(map, out _);
    }

    public override void FrameUpdate(float frameTime)
    {
        if (_hands.GetActiveHandEntity() is { } uid && TryComp<WieldableComponent>(uid, out var wield) &&
            wield.Wielded && Scope(uid) is { DisplayOff: false } scope &&
            ReferenceEquals(_ui.CurrentlyHovered, _eye.MainViewport) && !LookingUp())
        {
            DisplayActive = true;
            _thermals.SetScope(scope, scope.LocalWhiteHot ?? scope.WhiteHot);
        }
        else
        {
            DisplayActive = false;
            _thermals.SetScope(null, false);
        }
    }
}

public abstract partial class ThermalSightCommand : LocalizedCommands
{
    [Dependency] private IEntitySystemManager _systems = default!;

    public override void Execute(IConsoleShell shell, string argStr, string[] args)
    {
        if (_systems.TryGetEntitySystem<ThermalScopeSystem>(out var scopes))
            scopes.ToggleHeld(Command == ThermalScopeSystem.PolarityCommand);
    }
}

[AnyCommand]
public sealed partial class ThermalSightPowerCommand : ThermalSightCommand
{
    public override string Command => ThermalScopeSystem.PowerCommand;
}

[AnyCommand]
public sealed partial class ThermalSightPolarityCommand : ThermalSightCommand
{
    public override string Command => ThermalScopeSystem.PolarityCommand;
}
