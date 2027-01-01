using System.Numerics;
using Content.Server.Salvage;
using Content.Shared._Mono.Expeditions;
using Content.Shared.Physics;
using Robust.Shared.Map.Components;
using Robust.Shared.Player;
using Robust.Shared.Prototypes;

namespace Content.Server._Mono.Expeditions;

public sealed partial class ExpeditionSquadSystem
{
    internal Vector2i? GuardPost(EntityUid map, MapGridComponent grid, Vector2i target, EntProtoId prototype)
    {
        if (!_prototypes.Index(prototype).TryComp<ExpeditionSquadSpawnerComponent>(out var marker, Factory))
            return null;

        ReadOnlySpan<Vector2i> directions = [Vector2i.Left, Vector2i.Right, Vector2i.Up, Vector2i.Down];
        for (var distance = 1; distance <= marker.SpawnRadius; distance++)
        {
            foreach (var direction in directions)
            {
                var post = target + direction * distance;
                var tile = _map.GetTileRef(map, grid, post);
                if (!tile.Tile.IsEmpty && !_turf.IsTileBlocked(tile, CollisionGroup.MobMask) &&
                    ClearPositions(map, grid, post, marker.Members.Count, marker.SpawnRadius).Count == marker.Members.Count)
                    return post;
            }
        }
        return null;
    }

    internal void DispatchReserves(EntityUid map, DistrictRisks settings, DistrictContract contract, DistrictRelief response)
    {
        if (!TryComp<ExpeditionRoadsComponent>(map, out var roads) || !TryComp<MapGridComponent>(map, out var grid) ||
            !_prototypes.Index(settings.Reserves).TryComp<ExpeditionSquadSpawnerComponent>(out var marker, Factory))
        {
            contract.Response = null;
            return;
        }

        response.Next = _timing.CurTime + settings.ReserveInterval;
        var closest = float.MaxValue;
        Vector2i? start = null;
        var clearance = settings.ReserveDistance + marker.SpawnRadius;
        foreach (var route in roads.Routes)
        {
            foreach (var tile in route)
            {
                var distance = Vector2.DistanceSquared(contract.Tile, tile);
                if (distance < clearance * clearance || distance >= closest)
                    continue;
                var point = _transform.ToMapCoordinates(_map.GridTileToLocal(map, grid, tile));
                if (_lookup.AnyComponentsIntersecting(typeof(ActorComponent), point.MapId,
                    Box2.CenteredAround(point.Position, new Vector2(clearance * 2)), flags: LookupFlags.Dynamic))
                    continue;
                start = tile;
                closest = distance;
            }
        }

        if (start == null || ClearPositions(map, grid, start.Value, 1, marker.SpawnRadius) is not [var position])
        {
            contract.Response = null;
            return;
        }

        response.Squad = SpawnMember(marker, response.Deployed, position, response.Squad);
        if (response.Squad == null || ++response.Deployed >= marker.Members.Count)
            contract.Response = null;
        if (response.Squad != null && TryComp<ExpeditionSoldierComponent>(response.Squad.Members[^1], out var soldier))
        {
            soldier.Pursue = true;
            soldier.HeardOnly = true;
            soldier.LastKnown = _transform.ToMapCoordinates(_map.GridTileToLocal(map, grid, contract.Tile));
            soldier.AlertUntil = _timing.CurTime + soldier.MemoryLifetime;
        }
    }
}
