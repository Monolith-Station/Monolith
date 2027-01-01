using Content.Shared._ES.Weapons.Ranged.Attachments;
using Content.Shared._ES.Weapons.Ranged.Attachments.Components;
using Content.Shared._Mono.Weapons.Ranged.Components;
using Content.Shared.Tag;
using Robust.Shared.Prototypes;

namespace Content.Shared._Mono.Weapons.Ranged;

public sealed class InfantryGunVisualsSystem : EntitySystem
{
    [Dependency] private ESSharedGunAttachmentsSystem _attachments = default!;
    [Dependency] private TagSystem _tags = default!;

    private static ProtoId<TagPrototype> SuppressorTag = "MonoSuppressor";

    public byte ResolveShot(EntityUid gun, out byte muzzleStyle)
    {
        muzzleStyle = 0;
        if (!TryComp<InfantryGunVisualsComponent>(gun, out var visuals))
            return 0;

        var suppression = IsSuppressed(gun, visuals) ? InfantryShotVisualProfilePrototype.Suppressed : (byte) 0;
        muzzleStyle = Pack(visuals.MuzzleStyle ?? visuals.Style, suppression);
        return Pack(visuals.Style, suppression);
    }

    private static byte Pack(InfantryShotStyle style, byte suppression) =>
        style == InfantryShotStyle.None ? (byte) 0 : (byte) ((byte) style | suppression);

    private bool IsSuppressed(EntityUid gun, InfantryGunVisualsComponent visuals)
    {
        if (visuals.IntegratedSuppressor)
            return true;

        if (TryComp<ESAttachableGunComponent>(gun, out var attachable))
        {
            foreach (var slot in attachable.Slots)
            {
                if (_attachments.TryGetAttachment((gun, attachable), slot, out var attachment) &&
                    _tags.HasTag(attachment.Value.Owner, SuppressorTag))
                    return true;
            }
        }
        return false;
    }
}
