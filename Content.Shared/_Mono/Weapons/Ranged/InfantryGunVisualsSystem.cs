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

    public byte ResolveShot(EntityUid gun)
    {
        if (!TryComp<InfantryGunVisualsComponent>(gun, out var visuals))
            return 0;

        var style = (byte) visuals.Style;
        if (visuals.IntegratedSuppressor)
            return (byte) (style | InfantryShotVisualProfilePrototype.Suppressed);

        if (TryComp<ESAttachableGunComponent>(gun, out var attachable))
        {
            foreach (var slot in attachable.Slots)
            {
                if (_attachments.TryGetAttachment((gun, attachable), slot, out var attachment) &&
                    _tags.HasTag(attachment.Value.Owner, SuppressorTag))
                    return (byte) (style | InfantryShotVisualProfilePrototype.Suppressed);
            }
        }
        return style;
    }
}
