using Content.Server.Destructible;
using Content.Server.Storage.Components;
using Content.Shared._Mono.Expeditions;
using Content.Shared.ActionBlocker;
using Content.Shared.Damage;
using Content.Shared.Examine;
using Content.Shared.Hands.EntitySystems;
using Content.Shared.Interaction;
using Content.Shared.Lock;
using Content.Shared.Popups;
using Robust.Server.Audio;
using Robust.Shared.Audio;

namespace Content.Server._Mono.Expeditions;

[RegisterComponent]
public sealed partial class DistrictClaimTagComponent : Component
{
    /// <summary>
    /// The printed delivery address, even if somebody's moved the crate since.
    /// </summary>
    public string? Destination;
}

[RegisterComponent]
public sealed partial class DistrictSealComponent : Component
{
    /// <summary>
    /// Only the original tag fits. Neither the serial number nor the bearer grants access.
    /// </summary>
    public EntityUid? Tag;

    [DataField(required: true)]
    public SoundSpecifier Alarm = default!;

    public bool AlarmFired;
}

public sealed partial class DistrictSealSystem : EntitySystem
{
    [Dependency] private ActionBlockerSystem _actionBlocker = default!;
    [Dependency] private AudioSystem _audio = default!;
    [Dependency] private ExpeditionSquadSystem _squads = default!;
    [Dependency] private LockSystem _lock = default!;
    [Dependency] private MetaDataSystem _meta = default!;
    [Dependency] private SharedHandsSystem _hands = default!;
    [Dependency] private SharedInteractionSystem _interaction = default!;
    [Dependency] private SharedPopupSystem _popup = default!;
    [Dependency] private SharedTransformSystem _transform = default!;

    public override void Initialize()
    {
        SubscribeLocalEvent<DistrictClaimTagComponent, ExaminedEvent>(OnExamineTag);
        SubscribeLocalEvent<DistrictSealComponent, ExaminedEvent>(OnExamineSeal);
        SubscribeLocalEvent<DistrictSealComponent, InteractUsingEvent>(OnUseTag);
        SubscribeLocalEvent<DistrictSealComponent, LockToggledEvent>(OnLockToggled);
        SubscribeLocalEvent<DistrictSealComponent, ComponentShutdown>(OnSealShutdown);
        SubscribeLocalEvent<DistrictSealComponent, DamageChangedEvent>(OnDamaged, before: [typeof(DestructibleSystem)]);
    }

    internal void Pair(EntityUid crate, EntityUid tag, string serial, string destination)
    {
        var seal = Comp<DistrictSealComponent>(crate);
        var claim = Comp<DistrictClaimTagComponent>(tag);
        if (seal.Tag != null || claim.Destination != null || !_lock.IsLocked(crate) ||
            !HasComp<DistrictClaimLockComponent>(crate) || Comp<EntityStorageComponent>(crate).Open)
            throw new InvalidOperationException("Invalid district freight pair");

        seal.Tag = tag;
        claim.Destination = destination;
        _meta.SetEntityName(crate, $"{Name(crate)} {serial}");
        _meta.SetEntityName(tag, $"{Name(tag)} {serial}");
    }

    private void OnExamineTag(EntityUid uid, DistrictClaimTagComponent tag, ExaminedEvent args)
    {
        if (args.IsInDetailsRange && tag.Destination is { } destination)
            args.PushMarkup(Loc.GetString("district-tag-destination", ("address", destination)));
    }

    private void OnExamineSeal(EntityUid uid, DistrictSealComponent seal, ExaminedEvent args)
    {
        if (!args.IsInDetailsRange || !_lock.IsLocked(uid))
            return;

        args.PushText(Loc.GetString("district-seal-waybill"));
        if (!seal.AlarmFired)
            args.PushText(Loc.GetString("district-seal-armed"));
    }

    private void OnUseTag(EntityUid uid, DistrictSealComponent seal, InteractUsingEvent args)
    {
        if (args.Handled || !_lock.IsLocked(uid) || !HasComp<DistrictClaimTagComponent>(args.Used) ||
            EntityManager.IsQueuedForDeletion(uid) || EntityManager.IsQueuedForDeletion(args.Used) ||
            !_hands.IsHolding(args.User, args.Used) || !_actionBlocker.CanComplexInteract(args.User) ||
            !_interaction.InRangeAndAccessible(args.User, uid) ||
            !TryComp<EntityStorageComponent>(uid, out var storage) || storage.Open || storage.Contents.Contains(args.User))
            return;

        args.Handled = true;
        if (seal.Tag != args.Used)
        {
            _popup.PopupEntity(Loc.GetString("district-seal-wrong-tag"), uid, args.User);
            return;
        }

        _lock.Unlock(uid, null);
        _popup.PopupEntity(Loc.GetString("district-seal-unlocked"), uid, args.User);
    }

    private void OnLockToggled(Entity<DistrictSealComponent> crate, ref LockToggledEvent args)
    {
        if (!args.Locked)
            RetireClaim(crate.Comp);
    }

    private void OnSealShutdown(EntityUid uid, DistrictSealComponent seal, ComponentShutdown args)
    {
        RetireClaim(seal);
    }

    private void RetireClaim(DistrictSealComponent seal)
    {
        if (seal.Tag is { } tag && !TerminatingOrDeleted(tag))
            RemComp<DistrictFiledClaimComponent>(tag);
    }

    private void OnDamaged(EntityUid uid, DistrictSealComponent seal, DamageChangedEvent args)
    {
        if (seal.AlarmFired || !args.DamageIncreased || !_lock.IsLocked(uid))
            return;

        seal.AlarmFired = true;
        _audio.PlayPvs(seal.Alarm, _transform.GetMoverCoordinates(uid));
        _squads.HearAlarm(uid, seal.Alarm);
    }
}
