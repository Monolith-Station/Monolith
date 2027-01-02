using Content.Server.Atmos.Components;
using Content.Shared.Atmos;
using Content.Shared.Atmos.Components;
using Robust.Shared.Map.Components;

namespace Content.Server.Atmos.EntitySystems;

public readonly record struct AtmosPort(EntityUid Grid, Vector2i Tile, AtmosDirection Direction);

[ByRefEvent]
public readonly struct AtmosConnectionsEvent(AtmosphereSystem atmos)
{
    public void Connect(AtmosPort first, AtmosPort second) => atmos.Connect(first, second);
}

internal sealed class AirLinks
{
    public AtmosDirection Directions;
    public AtmosDirection Seen;
    public readonly (TileAtmosphere? Tile, AtmosDirection Back, bool Primary)[] Edges =
        new (TileAtmosphere?, AtmosDirection, bool)[Atmospherics.Directions];
}

public sealed partial class AtmosphereSystem
{
    private readonly List<TileAtmosphere> _linkedTiles = new();
    // A single flood can now visit tiles owned by different grids.
    private long _equalizationQueue;

    private void RefreshConnections()
    {
        var ev = new AtmosConnectionsEvent(this);
        RaiseLocalEvent(ref ev);

        for (var i = _linkedTiles.Count - 1; i >= 0; i--)
        {
            var tile = _linkedTiles[i];
            var links = tile.Links!;
            if (links.Seen == AtmosDirection.Invalid)
            {
                tile.Links = null;
                _linkedTiles.RemoveAt(i);
                continue;
            }

            if (links.Directions != links.Seen)
            {
                for (var j = 0; j < links.Edges.Length; j++)
                {
                    if (!links.Seen.IsFlagSet((AtmosDirection) (1 << j)))
                        links.Edges[j] = default;
                }
            }

            links.Directions = links.Seen;
            links.Seen = AtmosDirection.Invalid;
        }
    }

    internal void Connect(AtmosPort first, AtmosPort second)
    {
        if (ResolvePort(first) is not { Air: { } airA } a || ResolvePort(second) is not { Air: { } airB } b ||
            a == b || airA.Immutable && airB.Immutable || Transform(first.Grid).MapID != Transform(second.Grid).MapID)
            return;

        Link(a, first.Direction, b, second.Direction, !airA.Immutable);
        Link(b, second.Direction, a, first.Direction, airA.Immutable);
    }

    private TileAtmosphere? ResolvePort(AtmosPort port)
    {
        var (uid, position, direction) = port;
        if (direction is not (AtmosDirection.North or AtmosDirection.South or AtmosDirection.East or AtmosDirection.West) ||
            !_atmosQuery.TryComp(uid, out var grid) || !grid.Simulated || Paused(uid) ||
            grid.ProcessingPaused && grid.State == AtmosphereProcessingState.Revalidate ||
            grid.InvalidatedCoords.Contains(position) || grid.InvalidatedCoords.Contains(position.Offset(direction)))
            return null;

        if (!grid.Tiles.TryGetValue(position, out var tile) || tile.AdjacentBits.IsFlagSet(direction) ||
            tile.Links?.Seen.IsFlagSet(direction) == true || tile.AirtightData.BlockedDirections.IsFlagSet(direction))
            return null;

        return tile;
    }

    private void Link(TileAtmosphere from, AtmosDirection direction, TileAtmosphere to, AtmosDirection back, bool primary)
    {
        if (from.Links == null)
        {
            from.Links = new AirLinks();
            _linkedTiles.Add(from);
        }

        from.Links.Seen |= direction;
        ref var edge = ref from.Links.Edges[direction.ToIndex()];
        if (edge == (to, back, primary))
            return;

        edge = (to, back, primary);
        AddActiveTile(_atmosQuery.GetComponent(from.GridIndex), from);
    }

    private static void DisconnectBlockedEdges(TileAtmosphere tile)
    {
        if (tile.Links is not { } links)
            return;

        var blocked = links.Directions & tile.AirtightData.BlockedDirections;
        for (var i = 0; i < links.Edges.Length; i++)
        {
            var direction = (AtmosDirection) (1 << i);
            if (!blocked.IsFlagSet(direction))
                continue;

            var (other, back, _) = links.Edges[i];
            other!.Links!.Directions &= ~back;
            other.Links.Edges[back.ToIndex()] = default;
            links.Directions &= ~direction;
            links.Edges[i] = default;
        }
    }

    private Entity<GridAtmosphereComponent, GasTileOverlayComponent, MapGridComponent, TransformComponent> GridFor(
        Entity<GridAtmosphereComponent, GasTileOverlayComponent, MapGridComponent, TransformComponent> grid,
        TileAtmosphere tile)
    {
        var uid = tile.GridIndex;
        return uid == grid.Owner
            ? grid
            : (uid, _atmosQuery.GetComponent(uid), Comp<GasTileOverlayComponent>(uid), Comp<MapGridComponent>(uid), Transform(uid));
    }
}
