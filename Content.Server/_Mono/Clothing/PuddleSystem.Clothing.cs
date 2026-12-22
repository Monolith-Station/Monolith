using Content.Server._Mono.Clothing;
using Content.Shared.Buckle;
using Content.Shared.Gravity;
using Content.Shared.Standing;
using Robust.Shared.Map.Components;
using Robust.Shared.Physics;
using Robust.Shared.Physics.Components;

namespace Content.Server.Fluids.EntitySystems;

public sealed partial class PuddleSystem
{
    [Dependency] private ClothingStainSystem _clothingStains = default!;
    [Dependency] private StandingStateSystem _standing = default!;
    [Dependency] private SharedGravitySystem _gravity = default!;
    [Dependency] private SharedBuckleSystem _buckle = default!;

    private void InitializeClothingStains()
    {
        SubscribeLocalEvent<ClothingStainSourceComponent, MoveEvent>(OnWearerMoved);
        SubscribeLocalEvent<ClothingStainSourceComponent, DownedEvent>(OnWearerDowned);
    }

    private void OnWearerMoved(Entity<ClothingStainSourceComponent> wearer, ref MoveEvent args)
    {
        if (!args.ParentChanged && args.OldPosition.Position.Floored() == args.NewPosition.Position.Floored())
            return;

        var gridUid = args.NewPosition.EntityId;
        if (args.Component.GridUid != gridUid || !TryComp<MapGridComponent>(gridUid, out var grid))
            return;

        var tile = _map.LocalToTile(gridUid, grid, args.NewPosition);
        if (!args.ParentChanged && grid.TileSize > 1 && tile == _map.LocalToTile(gridUid, grid, args.OldPosition))
            return;

        CheckPuddleContact(wearer, (gridUid, grid), tile, true);
    }

    private void OnWearerDowned(Entity<ClothingStainSourceComponent> wearer, ref DownedEvent args)
    {
        var xform = Transform(wearer);
        if (xform.GridUid != xform.ParentUid || !TryComp<MapGridComponent>(xform.ParentUid, out var grid))
            return;

        CheckPuddleContact(wearer, (xform.ParentUid, grid), _map.LocalToTile(xform.ParentUid, grid, xform.Coordinates), false);
    }

    private void CheckPuddleContact(Entity<ClothingStainSourceComponent> wearer, Entity<MapGridComponent> grid,
        Vector2i tile, bool entered)
    {
        foreach (var uid in _map.GetAnchoredEntities(grid, tile))
        {
            if (!_puddleQuery.TryComp(uid, out var puddle))
                continue;

            if (!TryComp<PhysicsComponent>(wearer, out var body) || body.BodyStatus != BodyStatus.OnGround ||
                _gravity.IsWeightless(wearer.Owner) || _buckle.IsBuckled(wearer) ||
                !_solutionContainerSystem.ResolveSolution(uid, puddle.SolutionName, ref puddle.Solution, out var solution))
                return;

            _clothingStains.OnPuddleContact(wearer, solution, entered, !entered || _standing.IsDown(wearer));
            return;
        }
    }
}
