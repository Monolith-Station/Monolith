using Content.Server.Salvage;
using Content.Shared.Mobs.Components;
using Robust.Shared.Map.Components;
using Robust.Shared.Player;
using Robust.Shared.Prototypes;

namespace Content.Server._Mono.Expeditions;

public sealed class DistrictRelief(TimeSpan next)
{
    public TimeSpan Next = next;
    public ExpeditionSquad? Squad;
    public List<Vector2i>? Route;
    public int Deployed;
}

public sealed partial class ExpeditionSquadSystem
{
    internal string? Reinforce(EntityUid map, SharedDistrictComponent district, DistrictRelief relief)
    {
        var settings = district.Settings;
        if (!TryComp<ExpeditionRoadsComponent>(map, out var roads) || roads.Approaches.Count == 0 ||
            !TryComp<MapGridComponent>(map, out var grid) ||
            !_prototypes.Index(district.Reinforcements[^1]).TryComp<ExpeditionSquadSpawnerComponent>(out var marker, Factory) ||
            marker.Members.Count == 0)
        {
            district.Relief = null;
            return null;
        }

        var remaining = marker.Members.Count - relief.Deployed;
        var available = settings.ScavengerLimit;
        TryComp<DistrictStackComponent>(map, out var stack);
        var scavengers = EntityQueryEnumerator<ExpeditionSoldierComponent, MobStateComponent, TransformComponent>();
        while (scavengers.MoveNext(out var uid, out _, out var state, out var xform))
        {
            if (xform.MapUid is { } level && (level == map || stack?.Maps.ContainsKey(level) == true) && !_mobs.IsDead(uid, state))
                available--;
        }

        if (available >= remaining)
        {
            if (relief.Route is { } route)
            {
                if (TryDeploy(route))
                    return null;
            }
            else
            {
                var start = _random.Next(roads.Approaches.Count);
                for (var i = 0; i < roads.Approaches.Count; i++)
                {
                    var (side, path) = roads.Approaches[(start + i) % roads.Approaches.Count];
                    if (!TryDeploy(path))
                        continue;

                    return side switch
                    {
                        Direction.North => "expedition-district-north",
                        Direction.South => "expedition-district-south",
                        Direction.West => "expedition-district-west",
                        _ => "expedition-district-east",
                    };
                }
            }
        }

        if (relief.Deployed > 0)
            district.Relief = null;
        else
            relief.Next = _timing.CurTime + settings.ReinforcementRetry;
        return null;

        bool TryDeploy(List<Vector2i> path)
        {
            if (path.Count < 2)
                return false;

            var entrance = _transform.ToMapCoordinates(_map.GridTileToLocal(map, grid, path[0]));
            var clearance = settings.ReinforcementClearance + marker.SpawnRadius;
            var players = EntityQueryEnumerator<ActorComponent, TransformComponent>();
            while (players.MoveNext(out _, out var player))
            {
                if (player.MapUid == map && (_transform.GetWorldPosition(player) - entrance.Position).LengthSquared() < clearance * clearance)
                    return false;
            }

            var positions = ClearPositions(map, grid, path[0], remaining, marker.SpawnRadius);
            if (positions.Count < remaining)
                return false;

            var squad = SpawnMember(marker, relief.Deployed, positions[0], relief.Squad);
            if (squad == null)
                return false;

            if (relief.Squad == null)
            {
                relief.Squad = squad;
                relief.Route = path;
                squad.Patrol = new ExpeditionPatrol(map, path, 0, 1);
            }

            if (++relief.Deployed >= marker.Members.Count)
                district.Relief = null;
            return true;
        }
    }
}
