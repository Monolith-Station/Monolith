using Content.Client._ES.Weapons.Ranged.Attachments;
using Content.Client._RMC14.CombatMode;
using Content.Client._White.Overlays;
using Content.Client.Hands.Systems;
using Content.Shared._ES.Weapons.Ranged.Attachments.Components;
using Content.Shared._Mono.Expeditions;
using Content.Shared.Verbs;
using Content.Shared.Weapons.Ranged.Components;
using Content.Shared.Wieldable.Components;
using Robust.Client.Graphics;
using Robust.Client.UserInterface;
using Robust.Shared.Containers;

namespace Content.Client._Mono.Overlays;

public sealed partial class ThermalScopeSystem : EntitySystem
{
    [Dependency] private HandsSystem _hands = default!;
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
        SubscribeLocalEvent<GunComponent, GetVerbsEvent<Verb>>(OnVerbs);
        SubscribeLocalEvent<ESAttachableGunComponent, EntInsertedIntoContainerMessage>(OnInserted);
        SubscribeLocalEvent<ESAttachableGunComponent, EntRemovedFromContainerMessage>(OnRemoved);
    }

    private void OnInserted(Entity<ESAttachableGunComponent> gun, ref EntInsertedIntoContainerMessage args)
    {
        if (_lastGun == gun.Owner)
            _lastGun = null;
    }

    private void OnRemoved(Entity<ESAttachableGunComponent> gun, ref EntRemovedFromContainerMessage args)
    {
        if (_lastGun == gun.Owner)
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

    private void OnVerbs(Entity<GunComponent> gun, ref GetVerbsEvent<Verb> args)
    {
        if (!args.CanInteract || !args.CanAccess || _hands.GetActiveHandEntity() != gun.Owner || Scope(gun.Owner) is not { } scope)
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

    public override void FrameUpdate(float frameTime)
    {
        if (_hands.GetActiveHandEntity() is { } uid && TryComp<WieldableComponent>(uid, out var wield) &&
            wield.Wielded && Scope(uid) is { DisplayOff: false } scope && ReferenceEquals(_ui.CurrentlyHovered, _eye.MainViewport))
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
