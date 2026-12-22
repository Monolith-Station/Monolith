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
    public List<(Vector2i Tile, EntProtoId Prototype, Angle Rotation)> Contents = new();
    public List<Box2i> Roofs = new();
    public List<(Vector2i Tile, Angle Rotation)> Stripes = new();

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

        Roofs.Add(new Box2i(At(-width, -limit), At(width + 1, limit + 1)));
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

    private void Reserve(DungeonRoom room, Vector2i tile)
    {
        room.Tiles.Remove(tile);
        room.Exterior.Add(tile);
    }

    private void Place(DungeonRoom room, int x, int y, EntProtoId prototype)
    {
        var tile = At(x, y);
        Fixtures.Add(tile, prototype);
        Reserve(room, tile);
    }

    private EntProtoId Pick(List<EntProtoId> choices) => choices[random.Next(choices.Count)];

    private void Add(int x, int y, EntProtoId item, bool turn = false)
    {
        Contents.Add((At(x, y), item, turn ? Angle.FromDegrees(180) : Angle.Zero));
    }

    private void Window(int x, int y)
    {
        Fixtures[At(x, y)] = style.Grille;
        Floors[At(x, y)] = style.Plating;
        Add(x, y, style.Window);
    }

    private void Bay(int left, int right, int depth)
    {
        var room = Shell(left, right, -depth, depth, style.Storage);
        var dock = random.Next(left + 3, right - 2);
        var shutterSide = random.Next(2) == 0 ? -1 : 1;
        for (var i = -1; i <= 1; i++)
        {
            Opening(room, left, i, 1, 0);
            Opening(room, right, i, -1, 0);
            Opening(room, dock + i, -depth, 0, 1);
            Opening(room, dock + i, depth, 0, -1);
            Add(dock + i, shutterSide * depth, style.Shutter);
            Stripes.Add((At(dock + i, -depth + 1), Angle.Zero));
            Stripes.Add((At(dock + i, depth - 1), Angle.FromDegrees(180)));
            for (var x = left + 1; x < right; x++)
                Floors[At(x, i)] = style.Aisle;
            for (var y = -depth + 1; y < depth; y++)
                Floors[At(dock + i, y)] = style.Aisle;
        }

        for (var side = -1; side <= 1; side += 2)
        {
            var containerLeft = dock - left >= 6 && (right - dock < 6 || random.Next(2) == 0);
            Stacks(room, left + 1, dock - 2, side, depth, containerLeft);
            Stacks(room, dock + 2, right - 1, side, depth, !containerLeft);
        }

        Dungeon.AddRoom(room);
    }

    private void Stacks(DungeonRoom room, int first, int last, int side, int depth, bool container)
    {
        Add((first + last) / 2, side * (depth - 1), style.Lamp, side < 0);
        var x = first;
        if (container)
        {
            var y = random.Next(2, depth - 2);
            var bottom = side > 0 ? y : -y - 1;
            Fixtures.Add(At(x + 1, bottom), Pick(style.Containers));
            for (var column = x; column < x + 4; column++)
            for (var row = bottom; row <= bottom + 1; row++)
                Reserve(room, At(column, row));

            if (y >= 4)
                StackRow(room, x, side * 2);
            else if (depth - y >= 5)
                StackRow(room, x, side * (depth - 2));
            else
                Add(x + 1, side * (y == 2 ? y + 2 : 2), style.Pallet);
            x += 5;
        }

        var shelves = !container;
        for (; x <= last; x += 3)
        {
            if (shelves || x == last)
            {
                var end = random.Next(3, depth - 1);
                for (var y = 2; y <= end; y++)
                {
                    Place(room, x, side * y, style.Rack);
                    Add(x, side * y, y == 2 && x == first ? style.Tools : Pick(style.Parts));
                }
                if (x < last)
                    Add(x + 1, side * end, style.Packing);
            }
            else
            {
                StackRow(room, x, side * 2);
                StackRow(room, x, side * 3);
                if (depth >= 7)
                    StackRow(room, x, side * (depth - 2));
            }

            shelves = !shelves;
        }
    }

    private void StackRow(DungeonRoom room, int x, int y)
    {
        Place(room, x, y, Pick(style.Crates));
        Place(room, x + 1, y, Pick(style.Freight));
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
        Roofs.Add(new Box2i(At(left, Math.Min(front + side, back)), At(right + 1, Math.Max(front + side, back) + 1)));
        var door = random.Next(left + 2, right - 1);
        Opening(room, door, front, 0, side);
        Add(door, front, office ? style.OfficeDoor : style.WorkshopDoor);
        Add(door, front + side, style.Mat);
        Window(door - 1, front);
        Window(door + 1, front);
        Window(door, back);
        var far = door - left >= right - door ? left + 1 : right - 1;
        var near = far == left + 1 ? right - 1 : left + 1;
        var step = Math.Sign(door - far);
        Add(door + step, back - side, style.Lamp, side < 0);

        if (office)
        {
            Place(room, near, front + side, style.Plant);
            Place(room, far, front + side, step > 0 ? style.SofaLeft : style.SofaRight);
            Place(room, far + step, front + side, step > 0 ? style.SofaRight : style.SofaLeft);
            var desk = front + side * (Math.Abs(back - front) / 2);
            for (var x = far; Math.Abs(x - door) >= 3; x += 3 * step)
            {
                Place(room, x, desk, style.Desk);
                Place(room, x + step, desk, style.Desk);
                Reserve(room, At(x, desk + side));
                Add(x, desk + side, style.Chair, side < 0);
                Add(x, desk, style.Monitor, side > 0);
                Add(x + step, desk, x == far ? style.Supplies : Pick(style.Stationery));
                Add(x + 2 * step, desk, Pick(style.OfficeClutter));
            }

            Place(room, near, back - 2 * side, style.Desk);
            Add(near, back - 2 * side, Pick(style.Stationery));
            for (var x = left + 1; x < right; x++)
            {
                if (Math.Abs(x - door) > 1)
                    Place(room, x, back - side, Pick(style.Filing));
            }
        }
        else
        {
            for (var x = far; x != door - step; x += step)
            {
                Place(room, x, back - side, style.Bench);
                Add(x, back - side, x == far ? style.Tools : Pick(style.Parts));
            }

            for (var y = front + side * 2; y != back - side; y += side)
            {
                Place(room, near, y, style.Rack);
                Add(near, y, Pick(style.Parts));
            }

            if (Math.Abs(near - door) >= 4)
            {
                var island = near - 2 * step;
                var mid = front + 3 * side;
                Place(room, island, mid, style.Bench);
                Place(room, island - step, mid, style.Bench);
                Add(island, mid, Pick(style.Parts));
                Add(island - step, mid, Pick(style.Parts));
            }

            Place(room, far, front + side, Pick(style.Freight));
            StackRow(room, Math.Min(far, far + step), front + side * 2);
            Add(far + 2 * step, front + side * 2, style.Pallet);
            Add(far + step, back - 2 * side, style.Packing);
        }

        Dungeon.AddRoom(room);
    }
}
