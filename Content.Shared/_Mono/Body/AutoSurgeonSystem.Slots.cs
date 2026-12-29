using Content.Shared._Mono.Body;
using Content.Shared.Body.Organ;
using Content.Shared.Body.Part;
using Content.Shared.Body.Systems;
using Content.Shared.Examine;
using Content.Shared.Popups;
using Robust.Shared.Containers;
using Robust.Shared.Prototypes;

namespace Content.Shared._Goobstation.Autosurgeon;

public sealed partial class AutoSurgeonSystem
{
    [Dependency] private SharedContainerSystem _containers = default!;
    [Dependency] private SharedTransformSystem _transform = default!;
    [Dependency] private SharedPopupSystem _popup = default!;
    [Dependency] private IPrototypeManager _prototypes = default!;

    private EntityUid? Occupant(EntityUid part, string slot)
    {
        if (!_containers.TryGetContainer(part, SharedBodySystem.GetOrganContainerId(slot), out var container) ||
            container.ContainedEntities.Count == 0)
            return null;
        return container.ContainedEntities[0];
    }

    private bool InstallOrgan(Entity<AutoSurgeonComponent> device, EntityUid patient, Entity<BodyPartComponent> part, EntityUid replacement)
    {
        if (!TryComp<OrganComponent>(replacement, out var organ) || part.Comp.Body != patient ||
            !string.Equals(device.Comp.TargetOrgan, organ.SlotId, StringComparison.OrdinalIgnoreCase))
            return false;
        var slot = organ.SlotId;
        if (TryComp<AugmentationComponent>(replacement, out var augment))
        {
            if (!augment.Fits(part.Comp))
                return false;
        }
        else if (!_body.CanInsertOrgan(part.Owner, slot, part.Comp))
            return false;

        var old = Occupant(part.Owner, slot);
        if (old is { } installed && (!TryComp<OrganComponent>(installed, out var previous) ||
            !previous.Removable || previous.SlotId != slot || !_body.RemoveOrgan(installed, previous)))
            return false;

        if (!_body.InsertOrgan(part.Owner, replacement, slot, part.Comp, organ))
        {
            if (old is { } original && !_body.InsertOrgan(part.Owner, original, slot, part.Comp))
                _transform.DropNextTo(original, patient);
            return false;
        }

        if (old is { } removed)
        {
            _transform.DropNextTo(removed, patient);
            _popup.PopupEntity(Loc.GetString("mmc-autosurgeon-replaced", ("old", removed), ("new", replacement)), patient, patient);
        }
        else
            _popup.PopupEntity(Loc.GetString("mmc-autosurgeon-installed", ("implant", replacement)), patient, patient);
        return true;
    }

    private void InstallationFailed(Entity<AutoSurgeonComponent> device, EntityUid patient) =>
        _popup.PopupEntity(Loc.GetString("mmc-autosurgeon-failed", ("slot", SlotLabel(device.Comp))), patient, patient);

    private void ExamineSlot(Entity<AutoSurgeonComponent> device, ExaminedEvent args)
    {
        var settings = device.Comp;
        args.PushMarkup(Loc.GetString("mmc-autosurgeon-slot", ("slot", SlotLabel(settings))));
        if (!args.IsInDetailsRange || settings.Used || settings.TargetOrgan == null || _netManager.IsClient)
            return;
        foreach (var (part, _) in _body.GetBodyChildrenOfType(args.Examiner, settings.TargetBodyPart, symmetry: settings.TargetBodyPartSymmetry))
        {
            if (Occupant(part, settings.TargetOrgan.ToLowerInvariant()) is { } old)
                args.PushMarkup(Loc.GetString("mmc-autosurgeon-occupied", ("implant", old)));
            return;
        }
    }

    private string SlotLabel(AutoSurgeonComponent settings)
    {
        if (settings.NewPartProto is { } id && _prototypes.TryIndex<EntityPrototype>(id, out var proto) &&
            proto.TryComp<BodyPartComponent>(out var part, _componentFactory) && part.PartType == BodyPartType.Leg)
            return Loc.GetString(part.Symmetry == BodyPartSymmetry.Left ? "mmc-slot-left-leg" : "mmc-slot-right-leg");
        return Loc.GetString(settings.TargetOrgan?.ToLowerInvariant() switch
        {
            "heart" => "mmc-slot-heart",
            "lungs" => "mmc-slot-lungs",
            "eyes" => "mmc-slot-eyes",
            "subdermal" => "mmc-slot-subdermal",
            "musculoskeletal" => "mmc-slot-musculoskeletal",
            "thoracic" => "mmc-slot-thoracic",
            "neural" => "mmc-slot-neural",
            "forearm" when settings.TargetBodyPartSymmetry == BodyPartSymmetry.Left => "mmc-slot-left-arm",
            "forearm" => "mmc-slot-right-arm",
            _ => "mmc-slot-other",
        });
    }
}
