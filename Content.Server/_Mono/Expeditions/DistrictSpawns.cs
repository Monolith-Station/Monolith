using System.Linq;
using Content.Shared.Procedural;

namespace Content.Server._Mono.Expeditions;

internal sealed class DistrictSpawns
{
    private DungeonRoom[][] _sites;
    public HashSet<Vector2i> Occupied = new();

    public DistrictSpawns(Dungeon dungeon, Random random)
    {
        _sites = dungeon.Rooms.GroupBy(room => room.Site).Select(group => group.ToArray()).ToArray();
        random.Shuffle(_sites);
        foreach (var rooms in _sites)
            random.Shuffle(rooms);
    }

    public DungeonRoom Pick(int index)
    {
        var rooms = _sites[index % _sites.Length];
        return rooms[index / _sites.Length % rooms.Length];
    }
}
