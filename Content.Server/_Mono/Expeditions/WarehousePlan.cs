using Content.Shared._Mono.Expeditions;
using Content.Shared.Maps;
using Content.Shared.Procedural;
using Robust.Shared.Prototypes;

namespace Content.Server._Mono.Expeditions;

internal sealed class WarehousePlan(Vector2i origin, WarehouseDunGen style, Random random)
{
    public Dungeon Dungeon = new();
    public Dictionary<Vector2i, ProtoId<ContentTileDefinition>> Floors = new();
    public Dictionary<Vector2i, EntProtoId> Fixtures = new();
    public List<(Vector2i Tile, EntProtoId Prototype)> Contents = new();

    public void Generate()
    {
        var width = random.Next(16, 21);
        var depth = random.Next(6, 9);
        var cross = random.Next(-2, 3);
        var hall = depth + 2;
        var limit = hall + 2;

        for (var x = -width - 2; x <= width + 2; x++)
        for (var y = -limit - 2; y <= limit + 2; y++)
        {
            var tile = At(x, y);
            if (Math.Abs(x) > width || Math.Abs(y) > limit)
            {
                Floors[tile] = style.Yard;
                continue;
            }

            Floors[tile] = style.Aisle;
            if (Math.Abs(y) == limit && Math.Abs(x - cross) > 1)
                Fixtures[tile] = style.Wall;
        }

        Bay(-width, cross - 2, depth);
        Bay(cross + 2, width, depth);
        for (var side = -1; side <= 1; side += 2)
        {
            Annexes(-width, cross - 2, side, limit);
            Annexes(cross + 2, width, side, limit);
        }

        foreach (var tile in Floors.Keys)
        {
            if (Dungeon.RoomTiles.Contains(tile) || Dungeon.RoomExteriorTiles.Contains(tile) || Dungeon.Entrances.Contains(tile))
                continue;

            if (Fixtures.ContainsKey(tile))
                Dungeon.CorridorExteriorTiles.Add(tile);
            else
                Dungeon.CorridorTiles.Add(tile);
        }

        Dungeon.RefreshAllTiles();
    }

    private Vector2i At(int x, int y) => origin + new Vector2i(x, y);

    private DungeonRoom Shell(int left, int right, int bottom, int top, ProtoId<ContentTileDefinition> floor)
    {
        var bounds = new Box2i(At(left, bottom), At(right + 1, top + 1));
        var room = new DungeonRoom(new(), bounds.Center, bounds, new());
        for (var x = left; x <= right; x++)
        for (var y = bottom; y <= top; y++)
        {
            var tile = At(x, y);
            Floors[tile] = floor;
            if (x == left || x == right || y == bottom || y == top)
            {
                Fixtures[tile] = style.Wall;
                room.Exterior.Add(tile);
            }
            else
                room.Tiles.Add(tile);
        }

        return room;
    }

    private void Opening(DungeonRoom room, int x, int y, int dx, int dy)
    {
        var tile = At(x, y);
        Fixtures.Remove(tile);
        room.Exterior.Remove(tile);
        room.Entrances.Add(tile);
        Floors[tile] = style.Aisle;
        var approach = At(x + dx, y + dy);
        room.Tiles.Remove(approach);
        Floors[approach] = style.Aisle;
    }

    private void Place(DungeonRoom room, int x, int y, EntProtoId prototype)
    {
        var tile = At(x, y);
        Fixtures.Add(tile, prototype);
        room.Tiles.Remove(tile);
        room.Exterior.Add(tile);
    }

    private void Bay(int left, int right, int depth)
    {
        var room = Shell(left, right, -depth, depth, style.Storage);
        var dock = random.Next(left + 3, right - 2);
        for (var i = -1; i <= 1; i++)
        {
            Opening(room, left, i, 1, 0);
            Opening(room, right, i, -1, 0);
            Opening(room, dock + i, -depth, 0, 1);
            Opening(room, dock + i, depth, 0, -1);
        }

        for (var side = -1; side <= 1; side += 2)
        {
            var shelving = random.Next(2) == 0;
            for (var x = left + 2; x <= right - 2; x += 3)
            {
                if (Math.Abs(x - dock) < 2)
                    continue;

                var end = random.Next(3, depth - 1);
                for (var y = 3; y <= end; y++)
                {
                    var item = shelving ? style.Rack : style.Crates[random.Next(style.Crates.Count)];
                    Place(room, x, side * y, item);
                }

                if (shelving)
                    Contents.Add((At(x, side * 3), style.Tools));
                shelving = !shelving;
            }
        }

        Contents.Add((At(left + 1, depth - 1), style.Lamp));
        Contents.Add((At(right - 1, depth - 1), style.Lamp));
        Dungeon.AddRoom(room);
    }

    private void Annexes(int left, int right, int side, int limit)
    {
        var split = right - left >= 14 ? random.Next(left + 7, right - 6) : right;
        var office = random.Next(2) == 0;
        Annex(left, split, side, limit, office);
        if (split != right)
            Annex(split, right, side, limit, !office);
    }

    private void Annex(int left, int right, int side, int limit, bool office)
    {
        var front = side * limit;
        var back = side * (limit + random.Next(6, 10));
        var room = Shell(left, right, Math.Min(front, back), Math.Max(front, back), office ? style.Office : style.Storage);
        var door = random.Next(left + 2, right - 1);
        Opening(room, door, front, 0, side);
        Fixtures[At(door - 1, front)] = style.Window;
        Fixtures[At(door + 1, front)] = style.Window;

        var desk = random.Next(2) == 0 ? left + 2 : right - 2;
        if (office)
        {
            Place(room, desk, back - 3 * side, style.Desk);
            Place(room, desk, back - 2 * side, style.Chair);
            Contents.Add((At(desk, back - 3 * side), style.Supplies));
            Contents.Add((At(desk + 1, back - 3 * side), style.OfficeClutter));
        }
        else
        {
            for (var x = left + 1; x < right - 2; x++)
                Place(room, x, back - side, style.Bench);
            Contents.Add((At(left + 2, back - side), style.Tools));
            Place(room, right - 1, front + side * 2, style.Rack);
        }

        var north = Math.Max(front, back);
        Contents.Add((At(right - 1, north - 1), style.Lamp));
        Dungeon.AddRoom(room);
    }
}
