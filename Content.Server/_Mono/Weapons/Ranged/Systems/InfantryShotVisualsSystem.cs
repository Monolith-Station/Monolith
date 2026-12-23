using Content.Server._ES.Weapons.Ranged.Attachments;
using Content.Server._Mono.FireControl;
using Content.Shared._ES.Weapons.Ranged.Attachments.Components;
using Content.Shared._Mono.Weapons.Ranged.Components;
using Content.Shared.Projectiles;
using Content.Shared.Tag;
using Robust.Shared.Prototypes;

namespace Content.Server._Mono.Weapons.Ranged.Systems;

public sealed class InfantryShotVisualsSystem : EntitySystem
{
    [Dependency] private ESGunAttachmentsSystem _attachments = default!;
    [Dependency] private TagSystem _tags = default!;

    private static ProtoId<TagPrototype> SuppressorTag = "MonoSuppressor";

    public byte ResolveShot(EntityUid gun)
    {
        if (!TryComp<InfantryGunVisualsComponent>(gun, out var visuals) || HasComp<FireControllableComponent>(gun))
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

    public void ApplyShot(EntityUid uid, byte style, bool secondaryPellet = false)
    {
        if (style == 0 || !HasComp<InfantryRoundComponent>(uid) || !HasComp<ProjectileComponent>(uid))
            return;

        var visuals = EnsureComp<InfantryShotVisualsComponent>(uid);
        visuals.StyleAndSuppression = secondaryPellet ? (byte) (style | InfantryShotVisualProfilePrototype.SecondaryPellet) : style;
        Dirty(uid, visuals);
    }
}
