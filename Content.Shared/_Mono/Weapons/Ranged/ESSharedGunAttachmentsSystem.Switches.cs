using Content.Shared._ES.Weapons.Ranged.Attachments.Components;
using Content.Shared._Goobstation.Weapons.SmartGun;
using Content.Shared._Mono.Weapons.Ranged;
using Content.Shared.Item.ItemToggle;
using Content.Shared.Item.ItemToggle.Components;
using Content.Shared.Light.Components;
using Content.Shared.Verbs;
using Content.Shared.Weapons.Ranged.Components;
using Robust.Shared.Containers;

namespace Content.Shared._ES.Weapons.Ranged.Attachments;

public abstract partial class ESSharedGunAttachmentsSystem
{
    [Dependency] private ItemToggleSystem _toggle = default!;
    [Dependency] private SharedLaserPointerSystem _pointers = default!;

    private void InitializeWeaponSwitches()
    {
        SubscribeLocalEvent<GunComponent, GetVerbsEvent<Verb>>(OnWeaponSwitchVerbs);
    }

    private void OnAttachmentChanged(EntityUid gun, ContainerModifiedMessage args, bool inserted)
    {
        if (HasComp<ItemTogglePointLightComponent>(args.Entity))
            args.Container.OccludesLight = !inserted;

        if (!_timing.ApplyingState && TryComp<WeaponLaserAttachmentComponent>(args.Entity, out var sight))
        {
            if (inserted && !HasComp<LaserPointerComponent>(gun))
            {
                var pointer = AddComp<LaserPointerComponent>(gun);
                pointer.Attachment = args.Entity;
                pointer.DefaultColor = pointer.TargetedColor = sight.Color;
                pointer.Enabled = sight.Enabled;
            }
            else if (!inserted && TryComp<LaserPointerComponent>(gun, out var pointer) && pointer.Attachment == args.Entity)
            {
                if (sight.Enabled != pointer.Enabled)
                {
                    sight.Enabled = pointer.Enabled;
                    Dirty(args.Entity, sight);
                }
                RemComp<LaserPointerComponent>(gun);
            }
        }

        RefreshAttachmentModifiers(gun);
    }

    private void RefreshAttachmentModifiers(EntityUid gun)
    {
        if (!TryComp<GunComponent>(gun, out var weapon))
            return;

        if (TryComp<GunWieldBonusComponent>(gun, out var bonus))
            _wield.RefreshModifiers((gun, bonus));
        _gun.RefreshModifiers((gun, weapon), weapon.Holder);
    }

    private bool AppliesModifiers(EntityUid gun, EntityUid attachment)
    {
        if (HasComp<WeaponLaserAttachmentComponent>(attachment))
            return TryComp<LaserPointerComponent>(gun, out var laser) && laser.Attachment == attachment && laser.Enabled;

        return _toggle.IsActivated(attachment);
    }

    private void OnWeaponSwitchVerbs(Entity<GunComponent> gun, ref GetVerbsEvent<Verb> args)
    {
        if (!args.CanAccess || !args.CanInteract || args.Target != gun.Owner ||
            args.Using != gun.Owner || args.Hands?.ActiveHandEntity != gun.Owner)
            return;

        if (TryComp<ESAttachableGunComponent>(gun, out var slots) && GetLightVerb((gun, slots), args.User) is { } light)
            args.Verbs.Add(light);
        if (TryComp<LaserPointerComponent>(gun, out var laser))
            args.Verbs.Add(GetLaserVerb((gun, laser)));
    }

    public Verb? GetLightVerb(Entity<ESAttachableGunComponent> gun, EntityUid user)
    {
        foreach (var slot in gun.Comp.Slots)
        {
            if (!TryGetAttachment(gun, slot, out var attachment) ||
                !HasComp<ItemTogglePointLightComponent>(attachment.Value.Owner) ||
                !TryComp<ItemToggleComponent>(attachment.Value.Owner, out var toggle))
                continue;

            var light = attachment.Value.Owner;
            return new Verb
            {
                Text = Loc.GetString(toggle.Activated ? toggle.VerbToggleOff : toggle.VerbToggleOn),
                Act = () =>
                {
                    if (_toggle.Toggle((light, toggle), user, toggle.Predictable))
                        RefreshAttachmentModifiers(gun);
                },
            };
        }

        return null;
    }

    public Verb GetLaserVerb(Entity<LaserPointerComponent> gun)
    {
        return new Verb
        {
            Text = Loc.GetString(gun.Comp.Enabled ? "weapon-laser-off" : "weapon-laser-on"),
            Act = () =>
            {
                gun.Comp.Enabled = !gun.Comp.Enabled;
                Dirty(gun);
                if (!gun.Comp.Enabled)
                    _pointers.RemoveLine(GetNetEntity(gun));
                if (HasComp<ESAttachableGunComponent>(gun))
                    RefreshAttachmentModifiers(gun);
            },
        };
    }
}
