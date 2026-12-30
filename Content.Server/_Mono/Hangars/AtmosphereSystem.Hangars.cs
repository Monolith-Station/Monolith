using Content.Shared._Mono.Hangars;
using Content.Shared.Atmos;

namespace Content.Server.Atmos.EntitySystems;

public sealed partial class AtmosphereSystem
{
    private bool TryGetHangarAir(TransformComponent transform, EntityUid map, bool excite, out GasMixture? air)
    {
        air = null;
        if (Count<HangarDeckComponent>() == 0)
            return false;

        var world = _transformSystem.GetWorldPosition(transform);
        if (!_mapSystem.TryFindGridAt(map, world, out var uid, out var grid) || uid == transform.GridUid ||
            !HasComp<HangarDeckComponent>(uid) || !_mapSystem.TryGetTileRef(uid, grid, world, out var tile) ||
            !_tileDefinitionManager.TryGetDefinition(HangarDeckSystem.DeckTileId, out var deck) || tile.Tile.TypeId != deck.TileId)
            return false;

        air = GetTileMixture(uid, map, tile.GridIndices, excite);
        return true;
    }
}
