using System.Linq;
using Content.Shared._Mono.Expeditions;
using Content.Shared.Procedural;

namespace Content.Server._Mono.Expeditions;

internal sealed class DistrictSpawns
{
    private DungeonRoom[][] _sites;
    private List<Vector2i>? _route;
    private HashSet<FreightSite> _patrolling = new();
    public HashSet<Vector2i> Occupied = new();

    public DistrictSpawns(Dungeon dungeon, Random random)
    {
        _route = dungeon.PatrolRoute;
        _sites = dungeon.Rooms.GroupBy(room => room.Site).Select(group => group.ToArray()).ToArray();
        random.Shuffle(_sites);
        foreach (var rooms in _sites)
            random.Shuffle(rooms);
    }

    public void AssignPatrol(EntityUid grid, ExpeditionSquad squad, DungeonRoom room, int group)
    {
        if (group == 0 || _route is not { Count: > 1 } || room.Entrances.Count == 0 ||
            room.Site is not { } site || site == FreightSite.Warehouse || !_patrolling.Add(site))
            return;

        var entrance = room.Entrances[0];
        var nearest = 0;
        for (var i = 1; i < _route.Count; i++)
        {
            if ((_route[i] - entrance).LengthSquared < (_route[nearest] - entrance).LengthSquared)
                nearest = i;
        }

        squad.Patrol = new ExpeditionPatrol(grid, _route, nearest, site == FreightSite.Camp ? 1 : -1);
    }

    public DungeonRoom Pick(int index)
    {
        var rooms = _sites[index % _sites.Length];
        return rooms[index / _sites.Length % rooms.Length];
    }
}
