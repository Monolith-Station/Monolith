using System.Diagnostics.CodeAnalysis;
using System.Linq;
using Content.Shared._ES.Weapons.Ranged.Attachments.Components;
using Content.Shared.ActionBlocker;
using Content.Shared.Containers.ItemSlots;
using Content.Shared.Examine;
using Content.Shared.Hands.EntitySystems;
using Content.Shared.Interaction;
using Content.Shared.Localizations;
using Content.Shared.Weapons.Ranged.Components;
using Content.Shared.Weapons.Ranged.Events;
using Content.Shared.Weapons.Ranged.Systems;
using Content.Shared.Whitelist;
using Content.Shared.Wieldable;
using Robust.Shared.Containers;
using Robust.Shared.Serialization.Manager; // Mono
using Robust.Shared.Timing; // Mono
using Robust.Shared.Utility;

namespace Content.Shared._ES.Weapons.Ranged.Attachments;

public abstract partial class ESSharedGunAttachmentsSystem : EntitySystem
{
    [Dependency] private ActionBlockerSystem _actionBlocker = default!;
    [Dependency] private SharedContainerSystem _container = default!;
    [Dependency] private EntityWhitelistSystem _entityWhitelist = default!;
    [Dependency] private SharedGunSystem _gun = default!;
    [Dependency] private SharedHandsSystem _hands = default!;
    [Dependency] private ISerializationManager _serializationManager = default!; // Mono
    [Dependency] private IGameTiming _timing = default!; // Mono
    [Dependency] private SharedWieldableSystem _wield = default!; // Mono
    [Dependency] private ItemSlotsSystem _slots = default!; // Mono

    private EntityQuery<ESGunAttachmentComponent> _attachmentQuery;

    /// <inheritdoc/>
    public override void Initialize()
    {
        SubscribeLocalEvent<ESAttachableGunComponent, EntInsertedIntoContainerMessage>(OnEntInsertedIntoContainer);
        SubscribeLocalEvent<ESAttachableGunComponent, EntRemovedFromContainerMessage>(OnEntRemovedFromContainer);
        SubscribeLocalEvent<ESAttachableGunComponent, GunRefreshModifiersEvent>(OnGunRefreshModifiers);
        SubscribeLocalEvent<ESAttachableGunComponent, WieldRefreshModifiersEvent>(OnGunWieldRefreshModifiers);
        SubscribeLocalEvent<ESAttachableGunComponent, InteractUsingEvent>(OnAfterInteract, before: [typeof(ItemSlotsSystem)]);
        SubscribeLocalEvent<ESAttachableGunComponent, ExaminedEvent>(OnExamined);
        InitializeWeaponSwitches(); // Mono

        SubscribeAllEvent<ESAttachableGunModifySlotEvent>(OnAttachableGunModifySlots);

        SubscribeLocalEvent<ESGunSoundAttachmentComponent, GunRefreshModifiersEvent>(OnGunSoundRefreshModifiers);
        SubscribeLocalEvent<ESGunRecoilAttachmentComponent, GunRefreshModifiersEvent>(OnGunRecoilRefreshModifiers); // Mono
        SubscribeLocalEvent<ESGunWieldRecoilAttachmentComponent, WieldRefreshModifiersEvent>(OnGunWieldRecoilRefreshModifiers); // Mono

        SubscribeLocalEvent<ESGunComponentAttachmentComponent, GunRefreshModifiersEvent>(OnCompAttachmentEquip); // Mono
        SubscribeLocalEvent<ESGunComponentAttachmentComponent, EntGotRemovedFromContainerMessage>(OnCompAttachmentUnequip); // Mono
        SubscribeLocalEvent<ESGunUnlockItemSlotAttachmentComponent, EntGotInsertedIntoContainerMessage>(OnSlotLockAttachmentEquip); // Mono
        SubscribeLocalEvent<ESGunUnlockItemSlotAttachmentComponent, EntGotRemovedFromContainerMessage>(OnSlotLockAttachmentUnequip); // Mono
        SubscribeLocalEvent<ESGunTemporaryItemSlotAttachmentComponent, EntGotInsertedIntoContainerMessage>(OnTempSlotAttachmentEquip); // Mono
        SubscribeLocalEvent<ESGunTemporaryItemSlotAttachmentComponent, EntGotRemovedFromContainerMessage>(OnTempSlotAttachmentUnequip); // Mono
        SubscribeLocalEvent<ESGunRecoilAttachmentComponent, ExaminedEvent>(OnRecoilAttachmentExamined); // Mono
        SubscribeLocalEvent<ESGunWieldRecoilAttachmentComponent, ExaminedEvent>(OnWieldRecoilAttachmentExamined); // Mono

        _attachmentQuery = GetEntityQuery<ESGunAttachmentComponent>();
    }

    protected virtual void OnEntInsertedIntoContainer(Entity<ESAttachableGunComponent> ent, ref EntInsertedIntoContainerMessage args)
    {
        var containerId = args.Container.ID;
        if (!ent.Comp.Slots.Any(s => s.ContainerId.Equals(containerId)))
            return;
        OnAttachmentChanged(ent, args, true); // Mono
    }

    protected virtual void OnEntRemovedFromContainer(Entity<ESAttachableGunComponent> ent, ref EntRemovedFromContainerMessage args)
    {
        var containerId = args.Container.ID;
        if (!ent.Comp.Slots.Any(s => s.ContainerId.Equals(containerId)))
            return;
        OnAttachmentChanged(ent, args, false); // Mono
    }

    private void OnGunRefreshModifiers(Entity<ESAttachableGunComponent> ent, ref GunRefreshModifiersEvent args)
    {
        foreach (var attachment in EnumerateAttachments(ent))
        {
            // Mono Start
            if (AppliesModifiers(ent.Owner, attachment.Owner))
                RaiseLocalEvent(attachment, ref args);
            // Mono End
        }
    }

    private void OnGunWieldRefreshModifiers(Entity<ESAttachableGunComponent> ent, ref WieldRefreshModifiersEvent args)
    {
        foreach (var attachment in EnumerateAttachments(ent))
        {
            // Mono Start
            if (AppliesModifiers(ent.Owner, attachment.Owner))
                RaiseLocalEvent(attachment, ref args);
            // Mono End
        }
    }

    private void OnAfterInteract(Entity<ESAttachableGunComponent> ent, ref InteractUsingEvent args)
    {
        if (args.Handled)
            return;

        if (!TryFindEmptyValidSlot(ent.AsNullable(), args.Used, out var slot))
            return;
        args.Handled = TryInsertAttachment(ent.AsNullable(), args.Used, slot.Value);
    }

    private void OnExamined(Entity<ESAttachableGunComponent> ent, ref ExaminedEvent args)
    {
        var attachments = EnumerateAttachments(ent).ToList();
        if (attachments.Count == 0)
            return;

        var attachmentString = ContentLocalizationManager.FormatList(attachments.Select(e => Name(e)).ToList());
        args.PushMarkup(Loc.GetString("es-gun-attachment-examine-text", ("attachments", attachmentString)));
    }

    private void OnAttachableGunModifySlots(ESAttachableGunModifySlotEvent msg, EntitySessionEventArgs args)
    {
        if (args.SenderSession.AttachedEntity is not { } user ||
            !TryGetEntity(msg.Gun, out var gunUid) ||
            !TryComp<ESAttachableGunComponent>(gunUid, out var gunComp) ||
            !gunComp.Slots.TryGetValue(msg.SlotIndex, out var slot))
            return;

        if (!_actionBlocker.CanInteract(user, gunUid))
            return;

        if (TryGetAttachment((gunUid.Value, gunComp), slot, out var attachment))
        {
            _container.Remove(attachment.Value.Owner, _container.GetContainer(gunUid.Value, slot.ContainerId));
            _hands.TryPickupAnyHand(user, attachment.Value);
        }
        else if (_hands.TryGetActiveItem(user, out var held))
        {
            TryInsertAttachment((gunUid.Value, gunComp), held.Value, slot);
        }
    }

    private void OnGunSoundRefreshModifiers(Entity<ESGunSoundAttachmentComponent> ent, ref GunRefreshModifiersEvent args)
    {
        args.SoundGunshot = ent.Comp.Sound;
    }

    // Mono start
    private void OnGunRecoilRefreshModifiers(Entity<ESGunRecoilAttachmentComponent> ent, ref GunRefreshModifiersEvent args)
    {
        args.AngleIncrease = (args.AngleIncrease * ent.Comp.RecoilIncreaseModifier);
        args.AngleDecay = (args.AngleDecay * ent.Comp.RecoilRecoveryModifier);

        args.MinAngle = (args.MinAngle * ent.Comp.MinSpreadModifier);
        args.MaxAngle = (args.MaxAngle * ent.Comp.MaxSpreadModifier);
    }
    private void OnGunWieldRecoilRefreshModifiers(Entity<ESGunWieldRecoilAttachmentComponent> ent, ref WieldRefreshModifiersEvent args)
    {
        args.MinAngle = args.MinAngle * ent.Comp.WieldMinSpreadModifier;
        args.MaxAngle = args.MaxAngle * ent.Comp.WieldMaxSpreadModifier;
        args.AngleDecay = args.AngleDecay * ent.Comp.WieldRecoilRecoveryModifier;
        args.AngleIncrease = args.AngleIncrease * ent.Comp.WieldRecoilIncreaseModifier;
    }
    // Mono end

    public bool HasAttachment(Entity<ESAttachableGunComponent> ent, ESGunAttachmentSlot slot)
    {
        return TryGetAttachment(ent, slot, out _);
    }

    public bool TryGetAttachment(Entity<ESAttachableGunComponent> ent, ESGunAttachmentSlot slot, [NotNullWhen(true)] out Entity<ESGunAttachmentComponent>? attachment)
    {
        attachment = null;
        if (!_container.TryGetContainer(ent, slot.ContainerId, out var container))
            return false;

        foreach (var contained in container.ContainedEntities)
        {
            if (!IsAttachmentValid(contained, slot))
                continue;
            attachment = (contained, _attachmentQuery.Get(contained));
            return true;
        }
        return false;
    }

    public bool IsAttachmentValid(Entity<ESGunAttachmentComponent?> ent, ESGunAttachmentSlot slot)
    {
        if (!_attachmentQuery.Resolve(ent, ref ent.Comp))
            return false;

        return _entityWhitelist.IsWhitelistPass(slot.Whitelist, ent);
    }

    public bool TryFindEmptyValidSlot(Entity<ESAttachableGunComponent?> gun,
        Entity<ESGunAttachmentComponent?> attachment,
        [NotNullWhen(true)] out ESGunAttachmentSlot? outSlot)
    {
        outSlot = null;
        if (!Resolve(gun, ref gun.Comp) ||
            !Resolve(attachment, ref attachment.Comp, false))
            return false;

        foreach (var slot in gun.Comp.Slots)
        {
            // Slot is filled, can't be used.
            if (HasAttachment((gun, gun.Comp), slot))
                continue;

            if (!IsAttachmentValid(attachment, slot))
                continue;
            outSlot = slot;
            break;
        }

        return outSlot != null;
    }

    public bool TryInsertAttachment(Entity<ESAttachableGunComponent?> gun, Entity<ESGunAttachmentComponent?> attachment, ESGunAttachmentSlot slot)
    {
        if (!Resolve(gun, ref gun.Comp) ||
            !Resolve(attachment, ref attachment.Comp, false))
            return false;

        if (HasAttachment((gun, gun.Comp), slot) || !IsAttachmentValid(attachment, slot))
            return false;

        InsertAttachment(gun, attachment, slot);
        return true;
    }

    public void InsertAttachment(Entity<ESAttachableGunComponent?> gun, Entity<ESGunAttachmentComponent?> attachment, ESGunAttachmentSlot slot)
    {
        if (!Resolve(gun, ref gun.Comp) ||
            !Resolve(attachment, ref attachment.Comp))
            return;

        var container = _container.GetContainer(gun, slot.ContainerId);
        _container.Insert(attachment.Owner, container);
    }

    public IEnumerable<Entity<ESGunAttachmentComponent>> EnumerateAttachments(Entity<ESAttachableGunComponent> ent)
    {
        foreach (var slot in ent.Comp.Slots)
        {
            if (TryGetAttachment(ent, slot, out var attachment))
                yield return attachment.Value;
        }
    }

    // Mono start
    private void OnCompAttachmentEquip(EntityUid uid, ESGunComponentAttachmentComponent component, GunRefreshModifiersEvent args)
    {
        if (_timing.ApplyingState || TerminatingOrDeleted(args.Gun.Owner)) // Mono
            return;
        var target = args.Gun.Owner;
        EntityManager.AddComponents(target, component.Components);
    }

    private void OnCompAttachmentUnequip(EntityUid uid, ESGunComponentAttachmentComponent component, EntGotRemovedFromContainerMessage args)
    {
        var target = args.Container.Owner;
        // Mono Start
        if (_timing.ApplyingState || !TryComp<ESAttachableGunComponent>(target, out var gun) ||
            !gun.Slots.Any(slot => slot.ContainerId == args.Container.ID))
            return;
        // Mono End
        EntityManager.RemoveComponents(target, component.Components);
    }

    private void OnSlotLockAttachmentEquip(EntityUid uid, ESGunUnlockItemSlotAttachmentComponent component, EntGotInsertedIntoContainerMessage args)
    {
        if (!HasComp<ItemSlotsComponent>(args.Container.Owner) || !HasComp<ESAttachableGunComponent>(args.Container.Owner))
            return;
        foreach (var slot in component.Slots)
        {
            if(_slots.TryGetSlot(args.Container.Owner, slot, out _))
                _slots.SetLock(args.Container.Owner, slot, false);
        }
    }

    private void OnSlotLockAttachmentUnequip(EntityUid uid, ESGunUnlockItemSlotAttachmentComponent component, EntGotRemovedFromContainerMessage args)
    {
        if (!HasComp<ItemSlotsComponent>(args.Container.Owner) || !HasComp<ESAttachableGunComponent>(args.Container.Owner))
            return;
        foreach (var slot in component.Slots)
        {
            if (_slots.TryGetSlot(args.Container.Owner, slot, out _))
            {
                _slots.TryEject(args.Container.Owner, slot, null, out _);
                _slots.SetLock(args.Container.Owner, slot, true);
            }
        }
    }

    private void OnTempSlotAttachmentEquip(EntityUid uid, ESGunTemporaryItemSlotAttachmentComponent component, EntGotInsertedIntoContainerMessage args)
    {
        if (!HasComp<ItemSlotsComponent>(args.Container.Owner) || !HasComp<ESAttachableGunComponent>(args.Container.Owner))
            return;
        if(!_slots.TryGetSlot(args.Container.Owner, component.SlotName, out _))
            _slots.AddItemSlot(args.Container.Owner, component.SlotName, component.ItemSlot);
    }

    private void OnTempSlotAttachmentUnequip(EntityUid uid, ESGunTemporaryItemSlotAttachmentComponent component, EntGotRemovedFromContainerMessage args)
    {
        if (!HasComp<ItemSlotsComponent>(args.Container.Owner) || !HasComp<ESAttachableGunComponent>(args.Container.Owner))
            return;
        if (_slots.TryGetSlot(args.Container.Owner, component.SlotName, out _))
        {
            _slots.TryEject(args.Container.Owner, component.SlotName, null, out _);
            _slots.RemoveItemSlot(args.Container.Owner, component.ItemSlot);
        }
    }

    private void OnRecoilAttachmentExamined(EntityUid uid, ESGunRecoilAttachmentComponent component, ExaminedEvent args)
    {
        TryComp<ESGunRecoilAttachmentComponent>(uid, out var recoilComponent);
        if (recoilComponent != null)
        {
            Color GetColor(float m) => m > 1 ? Color.Crimson : m < 1 ? Color.Lime : Color.Gold;

            var recoilRecovery = recoilComponent.RecoilRecoveryModifier;
            var recoilRecoveryColor = GetColor((1f / recoilRecovery));

            var recoilIncrease = recoilComponent.RecoilIncreaseModifier;
            var recoilIncreaseColor = GetColor(recoilIncrease);

            var minSpread = recoilComponent.MinSpreadModifier;
            var minSpreadColor = GetColor(minSpread);

            var maxSpread = recoilComponent.MaxSpreadModifier;
            var maxSpreadColor = GetColor(maxSpread);

            args.PushMarkup(Loc.GetString("es-gun-attachments-inspect-modifier-recovery",("color", recoilRecoveryColor),("modifier", recoilRecovery)));
            args.PushMarkup(Loc.GetString("es-gun-attachments-inspect-modifier-recoil",("color", recoilIncreaseColor),("modifier", recoilIncrease)));
            args.PushMarkup(Loc.GetString("es-gun-attachments-inspect-modifier-minspread",("color", minSpreadColor),("modifier", minSpread)));
            args.PushMarkup(Loc.GetString("es-gun-attachments-inspect-modifier-maxspread",("color", maxSpreadColor),("modifier", maxSpread)));
        }
    }

    private void OnWieldRecoilAttachmentExamined(EntityUid uid, ESGunWieldRecoilAttachmentComponent component, ExaminedEvent args)
    {
        TryComp<ESGunWieldRecoilAttachmentComponent>(uid, out var recoilComponent);
        if (recoilComponent != null)
        {
            Color GetColor(float m) => m > 1 ? Color.Crimson : m < 1 ? Color.Lime : Color.Gold;

            // wielded is inverse because its subtracted from the base. 50 - (20 * 0.0005) is worse, actually.
            var wieldRecoilRecovery = recoilComponent.WieldRecoilRecoveryModifier;
            var wieldRecoilRecoveryColor = GetColor((wieldRecoilRecovery));

            var wieldRecoilIncrease = recoilComponent.WieldRecoilIncreaseModifier;
            var wieldRecoilIncreaseColor = GetColor(1f / wieldRecoilIncrease);

            var wieldMinSpread = recoilComponent.WieldMinSpreadModifier;
            var wieldMinSpreadColor = GetColor(1f / wieldMinSpread);

            var wieldMaxSpread = recoilComponent.WieldMaxSpreadModifier;
            var wieldMaxSpreadColor = GetColor(1f / wieldMaxSpread);

            args.PushMarkup(Loc.GetString("es-gun-attachments-inspect-modifier-recovery-wield",("color", wieldRecoilRecoveryColor),("modifier", wieldRecoilRecovery)));
            args.PushMarkup(Loc.GetString("es-gun-attachments-inspect-modifier-recoil-wield",("color", wieldRecoilIncreaseColor),("modifier", wieldRecoilIncrease)));
            args.PushMarkup(Loc.GetString("es-gun-attachments-inspect-modifier-minspread-wield",("color", wieldMinSpreadColor),("modifier", wieldMinSpread)));
            args.PushMarkup(Loc.GetString("es-gun-attachments-inspect-modifier-maxspread-wield",("color", wieldMaxSpreadColor),("modifier", wieldMaxSpread)));
        }
    }
}
