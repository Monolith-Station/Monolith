using Content.Server.Atmos.Components;
using Content.Shared.Atmos.Components;
using Robust.Shared.Map.Components;

namespace Content.Server.Atmos.EntitySystems;

public sealed partial class AtmosphereSystem
{
    internal void RebindZLevelAir(Entity<GridAtmosphereComponent> ent)
    {
        if (!TryComp<MapGridComponent>(ent, out var grid) || !TryComp<GasTileOverlayComponent>(ent, out var overlay))
            return;

        var transform = Transform(ent);
        var mapAtmos = CompOrNull<MapAtmosphereComponent>(transform.MapUid);
        var planet = _planetQuery.CompOrNull(ent.Owner);
        foreach (var cell in ent.Comp.InvalidatedCoords)
        {
            if (ent.Comp.Tiles.TryGetValue(cell, out var tile) && tile.Air == null)
                UpdateTileData((ent.Owner, ent.Comp, overlay, grid, transform), mapAtmos, tile, planet);
        }
    }
}
