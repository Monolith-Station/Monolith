using System.Linq;
using Content.Shared._Mono.MassFabricator;
using Robust.Client.GameObjects;
using Robust.Client.Graphics;
using Robust.Client.Placement;
using Robust.Shared.Map;
using Robust.Shared.Prototypes;

namespace Content.Client._Mono.MassFabricator;

public sealed class MassFabricatorPlacementHijack(
    MassFabricatorClientSystem system,
    MassFabricatorBlueprintPrototype blueprint,
    string target,
    IPrototypeManager prototypes,
    SpriteSystem sprites) : PlacementHijack
{
    public override bool CanRotate => blueprint.Kind == MassFabricatorBlueprintKind.Entity &&
        system.CanRotatePlan(target);

    public bool Matches(ProtoId<MassFabricatorBlueprintPrototype> id, string selectedTarget) =>
        blueprint.ID == id && target == selectedTarget;

    public override bool HijackPlacementRequest(EntityCoordinates coordinates)
    {
        system.Place(coordinates, CanRotate ? Manager.Direction.ToAngle() : Angle.Zero);
        return true;
    }

    public override void StartHijack(PlacementManager manager)
    {
        base.StartHijack(manager);
        if (!CanRotate)
            manager.Direction = Direction.South;
        if (blueprint.Kind == MassFabricatorBlueprintKind.Tile &&
            system.TilePreview(target) is { } texture)
        {
            manager.CurrentTextures = new List<IDirectionalTextureProvider> { texture };
        }
        else if (blueprint.Kind == MassFabricatorBlueprintKind.Entity &&
                 prototypes.TryIndex<EntityPrototype>(target, out var proto))
        {
            manager.CurrentTextures = sprites.GetPrototypeTextures(proto).ToList();
        }
    }
}
