using Content.Client._ES.Weapons.Ranged.Attachments;
using Content.Client.Hands.Systems;
using Content.Shared._ES.Weapons.Ranged.Attachments.Components;
using Content.Shared._Mono.Expeditions;
using Content.Shared.Verbs;
using Content.Shared.Wieldable.Components;
using Robust.Client.Graphics;
using Robust.Shared.Containers;

namespace Content.Client._Mono.Overlays;

public sealed partial class ThermalScopeSystem : EntitySystem
{
    [Dependency] private HandsSystem _hands = default!;
    [Dependency] private ESGunAttachmentsSystem _attachments = default!;
    [Dependency] private IOverlayManager _overlays = default!;

    private ThermalScopeOverlay _overlay = default!;
    private EntityUid? _lastGun;
    private ThermalScopeComponent? _scope;
    private Dictionary<ScopeReticle, bool> _preferences = new();

    public override void Initialize()
    {
        base.Initialize();
        SubscribeLocalEvent<ESAttachableGunComponent, GetVerbsEvent<Verb>>(OnVerbs);
        SubscribeLocalEvent<ESAttachableGunComponent, EntInsertedIntoContainerMessage>(OnInserted);
        SubscribeLocalEvent<ESAttachableGunComponent, EntRemovedFromContainerMessage>(OnRemoved);
        _overlay = new ThermalScopeOverlay();
        _overlays.AddOverlay(_overlay);
    }

    public override void Shutdown()
    {
        _overlays.RemoveOverlay(_overlay);
        _overlay.Dispose();
        base.Shutdown();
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

    private ThermalScopeComponent? Scope(Entity<ESAttachableGunComponent> gun)
    {
        if (_lastGun == gun.Owner)
            return _scope;

        _lastGun = gun.Owner;
        _scope = null;
        foreach (var slot in gun.Comp.Slots)
        {
            if (_attachments.TryGetAttachment(gun, slot, out var optic) &&
                TryComp<ThermalScopeComponent>(optic.Value.Owner, out var scope))
                return _scope = scope;
        }

        return null;
    }

    private void OnVerbs(Entity<ESAttachableGunComponent> gun, ref GetVerbsEvent<Verb> args)
    {
        if (!args.CanInteract || !args.CanAccess || _hands.GetActiveHandEntity() != gun.Owner || Scope(gun) is not { } scope)
            return;

        var next = !_preferences.GetValueOrDefault(scope.Reticle, scope.WhiteHot);
        args.Verbs.Add(new Verb
        {
            Text = Loc.GetString(next ? "thermal-scope-white" : "thermal-scope-black"),
            ClientExclusive = true,
            Act = () => _preferences[scope.Reticle] = next,
        });
    }

    public override void FrameUpdate(float frameTime)
    {
        _overlay.Scope = null;
        if (_hands.GetActiveHandEntity() is not { } uid || !TryComp<WieldableComponent>(uid, out var wield) ||
            !wield.Wielded || !TryComp<ESAttachableGunComponent>(uid, out var gun) || Scope((uid, gun)) is not { } scope)
            return;

        _overlay.Scope = scope;
        _overlay.WhiteHot = _preferences.GetValueOrDefault(scope.Reticle, scope.WhiteHot);
    }
}
