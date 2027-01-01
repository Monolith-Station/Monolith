/*
 * This file is sublicensed under MIT License
 * https://github.com/space-wizards/space-station-14/blob/master/LICENSE.TXT
 */

using Content.Shared._CE.ZLevels.Core.Components;
using Content.Shared._CE.ZLevels.Core.EntitySystems;
using Content.Shared.Light.Components;
using Content.Shared.Light.EntitySystems;
using Content.Shared.Maps;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;

namespace Content.Shared._CE.ZLevels.Roof;

/// <summary>
/// Systems that automatically covers tiles with roofs (or removes roofs)
/// if there is a tile on one of the levels above in the ZLevels Map or Grid network.
/// </summary>
public abstract partial class CESharedZLevelsRoofSystem : EntitySystem
{
    [Dependency] protected CESharedZLevelsSystem ZLevel = null!;
    [Dependency] protected SharedRoofSystem Roof = null!;
    [Dependency] protected SharedMapSystem Map = null!;
    [Dependency] protected ITileDefinitionManager TilDefMan = null!;

    [Dependency] protected EntityQuery<MapGridComponent> GridQuery = default!;
    [Dependency] protected EntityQuery<RoofComponent> RoofQuery = default!;
    [Dependency] protected EntityQuery<CEZMapComponent> ZMapQuery = default!;

    public override void Initialize()
    {
        base.Initialize();

        SubscribeLocalEvent<CEZLevelRoofComponent, TileChangedEvent>(OnTileChanged);
    }

    private void OnTileChanged(Entity<CEZLevelRoofComponent> ent, ref TileChangedEvent args)
    {
        if (ZMapQuery.HasComp(ent) || !GridQuery.TryComp(ent, out var currentMapGrid)) // Mono
            return;
        if (!RoofQuery.TryComp(ent, out var currentRoof))
            return;

        if (args.Changes.Length == 0)
            return;

        OnGridTileChanged(ent, currentMapGrid, currentRoof, args); // Mono
    }

    /// <summary>
    /// Space grid path: propagate roof state to sibling grids in the z-grid network using world tile coords.
    /// </summary>
    private void OnGridTileChanged(
        EntityUid gridUid,
        MapGridComponent currentMapGrid,
        RoofComponent currentRoof,
        TileChangedEvent args)
    {
        if (!ZLevel.TryGetGridNetwork(gridUid, out var network))
            return;

        Dictionary<Vector2i, bool> worldRoofMap = new();
        foreach (var change in args.Changes)
        {
            var worldTile = ZLevel.GridTileToWorldTile(gridUid, currentMapGrid, change.GridIndices);
            var tileDef = (ContentTileDefinition)TilDefMan[change.NewTile.TypeId];
            var roovedAbove = Roof.IsRooved((gridUid, currentMapGrid, currentRoof), change.GridIndices);
            worldRoofMap[worldTile] = roovedAbove || !tileDef.Transparent;
        }

        foreach (var otherGrid in network.Comp.Grids)
        {
            if (otherGrid == gridUid)
                continue;

            if (!GridQuery.TryComp(otherGrid, out var otherMapGrid))
                continue;

            var otherRoof = EnsureComp<RoofComponent>(otherGrid);
            var enumerator = Map.GetAllTilesEnumerator(otherGrid, otherMapGrid);
            while (enumerator.MoveNext(out var tileRef))
            {
                var worldTile = ZLevel.GridTileToWorldTile(otherGrid, otherMapGrid, tileRef.Value.GridIndices);
                if (!worldRoofMap.TryGetValue(worldTile, out var rooved))
                    continue;

                Roof.SetRoof((otherGrid, otherMapGrid, otherRoof), tileRef.Value.GridIndices, rooved);
            }
        }
    }
}