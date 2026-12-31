using System.Threading.Tasks;
using Content.Shared._Mono.Expeditions;
using Content.Shared.Decals;
using Content.Shared.Maps;
using Content.Shared.Procedural;
using Robust.Shared.Prototypes;

namespace Content.Server._Mono.Expeditions;

internal sealed partial class WarehousePlan(Vector2i origin, WarehouseDunGen style, Random random, int wallSeed = 0)
{
    private const int MaxAnnexDepth = 9;

    public Dungeon Dungeon = new();
    public Vector2i? LabDesk;
    public Vector2i? SurplusDesk;
    public Vector2i? JammerFloor;
    public Vector2i? FreightDesk;
    public Vector2i? ChargeFloor;
    public Dictionary<Vector2i, ProtoId<ContentTileDefinition>> Floors = new();
    public Dictionary<Vector2i, EntProtoId> Fixtures = new();
    public List<(Vector2i Tile, EntProtoId Prototype, Angle Rotation)> Contents = new();
    public List<Box2i> Roofs = new();
    public List<(Vector2i Tile, ProtoId<DecalPrototype> Decal, Angle Rotation)> Markings = new();
    private int _officeFloor;
    private int _roomStart;
    private Random _wallRandom = new(wallSeed);
    private HashSet<EntProtoId> _walls = new();
    private EntProtoId? _warehouseWall;
    private EntProtoId _roomWall;

    private EntProtoId PickWall(List<EntProtoId> walls) =>
        walls.Count == 0 ? style.Wall : walls[_wallRandom.Next(walls.Count)];

    public async Task Generate(FreightDistrictDunGen? district, Func<Task> suspend)
    {
        if (district != null)
        {
            _site = FreightSite.Warehouse;
            _warehouseWall = PickWall(district.IndustrialWalls);
            var radius = RadiusOverride ?? district.Radius;
            if (Raid != null)
                Chart = new DistrictChart { Origin = origin, Radius = radius, Layout = Raid.Layout };
            var area = radius * radius;
            Floors.EnsureCapacity(radius * 320);
            Fixtures.EnsureCapacity(area / 4);
            Contents.EnsureCapacity(area / 10);
            Markings.EnsureCapacity(radius * 32);
        }

        var width = random.Next(16, 21);
        var depth = random.Next(6, 9);
        var cross = random.Next(-2, 3);
        var hall = depth + 2;
        var limit = hall + 2;

        for (var x = -width; x <= width; x++)
        for (var y = -limit; y <= limit; y++)
            Floors[At(x, y)] = Math.Abs(x - cross) <= 1 ? style.Road : style.Aisle;

        Cover(new Box2i(At(-width, -limit), At(width + 1, limit + 1)), DistrictPlace.Warehouse);
        Bay(-width, cross - 2, depth, -1, district);
        Bay(cross + 2, width, depth, 1, district);
        _officeFloor = random.Next(style.Office.Count);
        for (var side = -1; side <= 1; side += 2)
        {
            Annexes(-width, cross - 2, side, limit);
            Annexes(cross + 2, width, side, limit);
            Road(width, cross, side, hall, limit);
        }

        var edge = width + 4;
        var end = limit + MaxAnnexDepth + 4;
        Yard(edge, end, cross, hall);
        await suspend();
        if (district != null)
        {
            await Streets(district, edge + 15, end + 12, cross, suspend);
            await suspend();
        }
        else
        {
            for (var side = -1; side <= 1; side += 2)
            {
                DirtRoad(At(side * (edge + 15), 0), new Vector2i(side, 0), 6);
                DirtRoad(At(cross, side * (end + 12)), new Vector2i(0, side), random.Next(12, 18));
            }
        }

        await Verge(district == null, suspend);
        await Weathering(district == null, suspend);
        foreach (var roof in Roofs)
        {
            TrimFloors(roof);
            await suspend();
        }
        Dungeon.CorridorTiles.EnsureCapacity(Floors.Count - Dungeon.AllTiles.Count);
        var processed = 0;
        foreach (var tile in Floors.Keys)
        {
            if (++processed % 1024 == 0)
                await suspend();

            if (Dungeon.RoomTiles.Contains(tile) || Dungeon.RoomExteriorTiles.Contains(tile) ||
                Dungeon.Entrances.Contains(tile) || Dungeon.CorridorExteriorTiles.Contains(tile))
                continue;

            if (Fixtures.ContainsKey(tile))
                Dungeon.CorridorExteriorTiles.Add(tile);
            else
                Dungeon.CorridorTiles.Add(tile);
        }

        await suspend();
        Dungeon.RefreshAllTiles();
    }

    private void TrimFloors(Box2i roof)
    {
        int FinishAt(Vector2i tile)
        {
            if (!Floors.TryGetValue(tile, out var floor) ||
                Fixtures.TryGetValue(tile, out var fixture) && _walls.Contains(fixture))
                return -1;

            return style.TrimFloors.IndexOf(floor);
        }

        void Join(Vector2i tile, int finish, Vector2i next, int angle)
        {
            var other = FinishAt(next);
            if (other < 0 || finish == other ||
                style.MatchingWood.Contains(style.TrimFloors[finish]) && style.MatchingWood.Contains(style.TrimFloors[other]))
                return;

            Markings.Add(finish < other
                ? (tile, style.Trim, Angle.FromDegrees(angle))
                : (next, style.Trim, Angle.FromDegrees(angle + 180)));
        }

        for (var y = roof.Bottom; y < roof.Top; y++)
        for (var x = roof.Left; x < roof.Right; x++)
        {
            var tile = new Vector2i(x, y);
            var finish = FinishAt(tile);
            if (finish < 0)
                continue;
            if (x < roof.Right - 1)
                Join(tile, finish, tile + new Vector2i(1, 0), -90);
            if (y < roof.Top - 1)
                Join(tile, finish, tile + new Vector2i(0, 1), 0);
        }
    }

    public (EntProtoId Prototype, Angle Rotation) CounterAt(Vector2i tile, FreightDistrictDunGen district)
    {
        var north = Fixtures.GetValueOrDefault(tile + new Vector2i(0, 1));
        var south = Fixtures.GetValueOrDefault(tile - new Vector2i(0, 1));
        var east = Fixtures.GetValueOrDefault(tile + new Vector2i(1, 0));
        var west = Fixtures.GetValueOrDefault(tile - new Vector2i(1, 0));
        var counter = district.Counter;
        var right = Angle.FromDegrees(90);
        var left = Angle.FromDegrees(-90);
        var reverse = Angle.FromDegrees(180);

        return (north == counter, south == counter, east == counter, west == counter) switch
        {
            (true, true, true, true) => (district.CounterCross, Angle.Zero),
            (false, true, true, true) => (district.CounterIntersect, Angle.Zero),
            (true, false, true, true) => (district.CounterIntersect, reverse),
            (true, true, true, false) => (district.CounterIntersect, right),
            (true, true, false, true) => (district.CounterIntersect, left),
            (false, true, true, false) => (district.CounterBend, Angle.Zero),
            (true, false, false, true) => (district.CounterBend, reverse),
            (true, false, true, false) => (district.CounterBend, right),
            (false, true, false, true) => (district.CounterBend, left),
            (false, false, false, false) when !_walls.Contains(north) && !_walls.Contains(south) &&
                (_walls.Contains(east) || _walls.Contains(west)) => (counter, right),
            (true, _, false, false) or (_, true, false, false) => (counter, right),
            _ => (counter, Angle.Zero),
        };
    }

    private Vector2i At(int x, int y) => origin + new Vector2i(x, y);

    private void Road(int width, int cross, int side, int hall, int limit)
    {
        var shoulderEnd = limit + MaxAnnexDepth + 1;
        for (var x = width + 1; x <= width + 4; x++)
        for (var y = -shoulderEnd; y <= shoulderEnd; y++)
            Floors[At(side * x, y)] = x == width + 1 ? style.Yard : style.Road;

        for (var i = -1; i <= 1; i++)
        {
            for (var x = -width - 4; x <= width + 4; x++)
                Floors[At(x, side * (shoulderEnd + 2 + i))] = style.Road;

            for (var y = limit + 1; y <= shoulderEnd; y++)
                Floors[At(cross + i, side * y)] = style.Road;

            Gate(cross + i, side * limit, 0, side, false);
            Gate(side * width, hall + i, side, 0, false);
            Gate(side * width, -hall + i, side, 0, false);
        }

        var angle = side > 0 ? Angle.Zero : Angle.FromDegrees(180);
        Markings.Add((At(cross, side * (limit + 3)), style.Slow, angle));
        Markings.Add((At(cross, side * 4), style.Arrows, angle));
        Contents.Add((At(cross + side, side * 3), style.Lamp, Angle.FromDegrees(-90 * side)));
        var shoulder = side * (width + 1);
        for (var end = -1; end <= 1; end += 2)
        {
            Markings.Add((At(side * (width + 3), end * 3), style.Slow, end > 0 ? Angle.Zero : Angle.FromDegrees(180)));
            Markings.Add((At(end * (width / 2), side * (shoulderEnd + 2)), style.Arrows, Angle.FromDegrees(90 * side)));
            Fixtures.Add(At(shoulder, end * shoulderEnd), style.LightPost);
            Add(shoulder, end * 2, style.Cone);
            Add(shoulder, end * 3, style.Pallet);
            Fixtures.Add(At(shoulder, end * 3), Pick(style.Crates));
            Fixtures.Add(At(shoulder, end * 4), Pick(style.Freight));
            Add(shoulder, end * 5, Pick(style.Packing));
        }
    }

    private void Gate(int x, int y, int dx, int dy, bool open, bool stripe = true)
    {
        var rotation = Angle.FromDegrees(dx != 0 ? dx * 90 : dy > 0 ? 180 : 0);
        Floors[At(x, y)] = style.Plate;
        Contents.Add((At(x, y), open ? style.OpenShutter : style.Shutter, rotation));
        if (stripe)
            Markings.Add((At(x - dx, y - dy), style.Stripe, rotation));
    }

    private DungeonRoom Shell(int left, int right, int bottom, int top, ProtoId<ContentTileDefinition> floor,
        EntProtoId? wall = null)
    {
        _roomStart = Contents.Count;
        _roomWall = wall ?? _warehouseWall ?? style.Wall;
        _walls.Add(_roomWall);
        var bounds = new Box2i(At(left, bottom), At(right + 1, top + 1));
        var room = new DungeonRoom(new(), bounds.Center, bounds, new()) { Site = _site };
        for (var x = left; x <= right; x++)
        for (var y = bottom; y <= top; y++)
        {
            var tile = At(x, y);
            Floors[tile] = floor;
            if (x == left || x == right || y == bottom || y == top)
            {
                Fixtures[tile] = _roomWall;
                room.Exterior.Add(tile);
            }
            else
                room.Tiles.Add(tile);
        }

        return room;
    }

    private void Finish(DungeonRoom room)
    {
        for (var i = _roomStart; i < Contents.Count; i++)
            room.Tiles.Remove(Contents[i].Tile);

        Dungeon.AddRoom(room);
    }

    private void Opening(DungeonRoom room, int x, int y, int dx, int dy)
    {
        var tile = At(x, y);
        Fixtures.Remove(tile);
        room.Exterior.Remove(tile);
        room.Entrances.Add(tile);
        room.Tiles.Remove(At(x + dx, y + dy));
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

    private T Pick<T>(List<T> choices) => choices[random.Next(choices.Count)];

    private void Seat(DungeonRoom room, int x, int y, EntProtoId item, bool turn)
    {
        Reserve(room, At(x, y));
        Add(x, y, item, turn);
    }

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

    private void Bay(int left, int right, int depth, int outside, FreightDistrictDunGen? district)
    {
        var room = Shell(left, right, -depth, depth, Pick(style.Storage));
        var dock = random.Next(left + 6, right - 5);
        var receiving = random.Next(4);
        for (var i = -1; i <= 1; i++)
        {
            Opening(room, left, i, 1, 0);
            Opening(room, right, i, -1, 0);
            Opening(room, dock + i, -depth, 0, 1);
            Opening(room, dock + i, depth, 0, -1);
            Gate(left, i, -1, 0, outside > 0);
            Gate(right, i, 1, 0, outside < 0);
            Gate(dock + i, -depth, 0, -1, false);
            Gate(dock + i, depth, 0, 1, false);
            for (var x = left + 1; x < right; x++)
                Floors[At(x, i)] = style.Aisle;
            for (var y = -depth + 1; y < depth; y++)
                Floors[At(dock + i, y)] = style.Aisle;
        }

        for (var side = -1; side <= 1; side += 2)
        {
            var staging = dock - left > right - dock ? -1 : 1;
            var edge = side * (depth + 1);
            var crate = Pick(style.Crates);
            for (var i = 2; i <= 4; i++)
            {
                var x = dock + staging * i;
                Add(x, edge, style.Pallet);
                Fixtures.Add(At(x, edge), i == 4 ? Pick(style.Freight) : crate);
            }

            Add(dock + staging * 2, side * depth, style.DockSign);
            if (district == null)
                Markings.Add((At(dock, side * (depth - 2)), style.Loading, side > 0 ? Angle.Zero : Angle.FromDegrees(180)));
            else if (receiving == side + 1 || receiving == side + 2)
            {
                for (var i = 0; i < district.LoadingText.Count; i++)
                    Markings.Add((At(dock + i - 1, side * (depth - 3)), district.LoadingText[i], Angle.Zero));
            }

            Stacks(room, left + 1, dock - 2, side, depth, receiving == side + 1);
            Stacks(room, dock + 2, right - 1, side, depth, receiving == side + 2);
            var row = side * (depth - 1);
            var jamb = dock - staging * 2;
            Add(room.Tiles.Contains(At(jamb, row)) ? jamb : jamb - staging, row, style.Lamp, side < 0);
            Add((dock + (staging < 0 ? left : right)) / 2, row, style.Lamp, side < 0);
        }

        for (var end = -1; end <= 1; end += 2)
        {
            var x = end < 0 ? left + 1 : right - 1;
            for (var side = -1; side <= 1; side += 2)
            {
                var tile = At(x, side * 2);
                if (!room.Tiles.Contains(tile) || Contents.FindIndex(_roomStart, item => item.Tile == tile) >= 0)
                    continue;

                Contents.Add((tile, style.Lamp, Angle.FromDegrees(-90 * end)));
                break;
            }
        }

        Finish(room);
    }

    private void Stacks(DungeonRoom room, int first, int last, int side, int depth, bool receiving)
    {
        var start = random.Next(first, last - 2);
        var near = !receiving && random.Next(2) == 0;
        var y = near ? 2 : depth - 3;
        var loading = side * (near ? y + 2 : y - 1);
        var stack = random.Next(2) == 0 ? start : start + 2;
        if (receiving)
        {
            for (var x = first; x <= last; x++)
            {
                Floors[At(x, side * 2)] = style.Plate;
                for (var row = 3; row < depth - 1; row++)
                    Floors[At(x, side * row)] = style.Receiving;
            }

            var rack = Pick(style.Racks);
            for (var i = 0; i < 3; i++)
            {
                var column = start + i;
                Place(room, column, side * y, rack);
                Add(column, side * y, i == 1 ? style.Tools : Pick(style.Parts));
            }
            Place(room, start + 3, side * y, Pick(style.Freight));
            Add(start + 1, side * (y + 1), Pick(style.Packing));
        }
        else
        {
            var bottom = side > 0 ? y : -y - 1;
            Fixtures.Add(At(start + 1, bottom), Pick(style.Containers));
            for (var column = start; column < start + 4; column++)
            for (var row = bottom; row <= bottom + 1; row++)
                Reserve(room, At(column, row));
        }

        if (receiving)
        {
            var desk = start + 1;
            if (FreightDesk == null)
            {
                FreightDesk = At(desk, side * 2);
                if (Raid != null)
                {
                    ChargeFloor = At(start + 2, side * (y + 1));
                    Reserve(room, ChargeFloor.Value);
                }
            }
            Place(room, desk, side * 2, style.FoldingTable);
            Place(room, desk + 1, side * 2, style.FoldingTable);
            Add(desk, side * 2, Pick(style.Stationery));
            Add(desk + 1, side * 2, Pick(style.Drinks));
            Seat(room, stack == start ? start : start + 3, side * 2, style.FoldingChair, side > 0);
        }
        else
        {
            StackRow(room, stack, loading);
            Add(stack == start ? start + 3 : start, loading, Pick(style.Packing));
        }
        var gap = near ? -1 : 1;
        var far = near ? depth - 2 : 2;
        if (depth >= 7)
        {
            var rack = stack == start ? start + 3 : start;
            Place(room, rack, side * far, Pick(style.Racks));
            Add(rack, side * far, Pick(style.Parts));
        }

        for (var end = -1; end <= 1; end += 2)
        {
            var edge = end < 0 ? first : last;
            var width = end < 0 ? start - first : last - start - 3;
            if (width < 2)
                continue;

            var row = random.Next(3, depth - 1);
            Place(room, edge, side * row, Pick(style.Racks));
            Add(edge, side * row, style.Tools);
            Place(room, edge, side * (row + gap), Pick(style.Freight));
            if (width >= 4)
                StackRow(room, Math.Min(edge - end, edge - 2 * end), side * far);
        }
    }

    private void StackRow(DungeonRoom room, int x, int y)
    {
        var cargo = random.Next(3) == 0 ? Pick(style.Freight) : Pick(style.Crates);
        Place(room, x, y, cargo);
        Place(room, x + 1, y, random.Next(2) == 0 ? cargo : Pick(style.Freight));
        Add(x, y, style.Pallet);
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
        var depth = random.Next(6, MaxAnnexDepth + 1);
        var back = front + side * depth;
        for (var x = left; x <= right; x++)
        for (var y = depth + 1; y <= MaxAnnexDepth + 1; y++)
            Floors.TryAdd(At(x, front + side * y), style.Yard);

        var floor = office ? style.Office[_officeFloor++ % style.Office.Count] : Pick(style.Workshop);
        var room = Shell(left, right, Math.Min(front, back), Math.Max(front, back), floor);
        Cover(new Box2i(At(left, Math.Min(front + side, back)), At(right + 1, Math.Max(front + side, back) + 1)));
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
        for (var x = left + 1; x < right; x++)
        for (var row = 1; row < depth; row++)
        {
            var tile = At(x, front + row * side);
            if (office)
            {
                if (row <= 2 && (door - x) * step >= 0)
                    Floors[tile] = style.Office[(_officeFloor + 1) % style.Office.Count];
                else if (row >= depth - 2 || (x - door) * step > 0)
                    Floors[tile] = style.Office[_officeFloor % style.Office.Count];
            }
            else if (row >= depth - 2 || Math.Abs(near - x) <= 1)
                Floors[tile] = style.Receiving;
            else if (Math.Abs(door - x) <= 1)
                Floors[tile] = style.Aisle;
        }
        Floors[At(door, front)] = Floors[At(door, front + side)];
        Add(door + step, back - side, style.Lamp, side < 0);
        Add(far, front - side, style.Lamp, side < 0);
        Add(door - 2 * step, front, office ? style.NoticeBoard : style.WorkshopSign);
        Contents.Add((At(far, front + side * (office ? 2 : 3)), style.Lamp, Angle.FromDegrees(step * 90)));

        if (depth < MaxAnnexDepth)
        {
            Add(far, back + side, style.Pallet);
            Fixtures.Add(At(far, back + side), Pick(style.Crates));
            Fixtures.Add(At(far + step, back + side), Pick(style.Freight));
            Add(near, back + side, Pick(style.Packing));
        }

        if (office)
            Office(room, far, near, door, front, back, step, side);
        else
            Workshop(room, far, near, door, front, back, step, side);

        Finish(room);
    }

    private void Office(DungeonRoom room, int far, int near, int door, int front, int back, int step, int side)
    {
        var depth = Math.Abs(back - front);
        var space = Math.Abs(far - door);
        var districtOffice = _warehouseWall.HasValue && _site == FreightSite.Warehouse;
        var length = space >= 5 ? 3 : 2;
        if (districtOffice && depth >= 8 && space >= 5)
        {
            void Put(int x, int y) => Place(room, x, y, _roomWall);
            Put(door - step, front + 2 * side);
            Put(door - step, front + 3 * side);
            var runner = style.Office[(_officeFloor + 1) % style.Office.Count];
            for (var row = 2; row < depth - 1; row++)
                Floors[At(door, front + row * side)] = runner;
            for (var x = far; x != near + step; x += step)
                Floors[At(x, back - 2 * side)] = runner;
        }

        var left = step == side;
        Seat(room, far, front + side, left ? style.SofaLeft : style.SofaRight, side > 0);
        if (length == 3)
            Seat(room, far + step, front + side, style.SofaMiddle, side > 0);
        Seat(room, far + (length - 1) * step, front + side, left ? style.SofaRight : style.SofaLeft, side > 0);
        if (space > length)
        {
            var table = far + length * step;
            Place(room, table, front + side, style.EndTable);
            Add(table, front + side, Pick(style.Drinks));
        }

        Place(room, near, front + side, Pick(style.Plants));
        Place(room, near, front + 2 * side, Pick(style.Amenities));
        var desk = front + side * (depth / 2);
        var surface = Pick(style.Desks);
        var chair = Pick(style.Chairs);
        for (var x = far; Math.Abs(x - door) >= 3; x += 3 * step)
        {
            Place(room, x, desk, surface);
            Place(room, x + step, desk, surface);
            var across = districtOffice && depth == 6;
            if (across)
            {
                var seat = At(x + 2 * step, desk);
                Reserve(room, seat);
                Contents.Add((seat, chair, Angle.FromDegrees(-90 * step)));
                Contents.Add((At(x + step, desk), style.Monitor, Angle.FromDegrees(90 * step)));
            }
            else
            {
                Seat(room, x, desk + side, chair, side < 0);
                Add(x, desk, style.Monitor, side > 0);
            }
            Add(across ? x : x + step, desk, x == far ? style.Supplies : Pick(style.Stationery));
            if (depth >= 7 && Math.Abs(x - door) >= 4)
            {
                Place(room, x + 2 * step, desk, surface);
                Add(x + 2 * step, desk, Pick(style.Stationery));
            }
            Add(x + 2 * step, desk + side, Pick(style.OfficeClutter));
            if (depth >= 8)
                Seat(room, x + step, desk - side, chair, side > 0);
        }

        if (depth >= 7 && Math.Abs(near - door) >= 3)
        {
            var meeting = front + (districtOffice && depth == 7 ? 3 : 4) * side;
            var end = districtOffice ? near - step : near;
            Place(room, end, meeting, surface);
            Place(room, end - step, meeting, surface);
            Seat(room, end, meeting - side, chair, side > 0);
            Seat(room, end, meeting + side, chair, side < 0);
            Seat(room, end - step, meeting - side, chair, side > 0);
            Add(end, meeting, Pick(style.Drinks));
            Add(end - step, meeting, Pick(style.Stationery));
        }
        else
        {
            var reference = back - (districtOffice ? 3 : 2) * side;
            Place(room, near, reference, surface);
            Add(near, reference, Pick(style.Stationery));
        }

        for (var x = far; x != near + step; x += step)
        {
            if (Math.Abs(x - door) > 1)
                Place(room, x, back - side, Pick(style.Filing));
        }
        Add(door - step, back - side, Pick(style.OfficeClutter));
    }

    private void Workshop(DungeonRoom room, int far, int near, int door, int front, int back, int step, int side)
    {
        var depth = Math.Abs(back - front);
        var space = Math.Abs(far - door);
        var screened = _warehouseWall.HasValue && _site == FreightSite.Warehouse && depth >= 8 && space >= 5;
        var bench = Pick(style.Benches);
        var rack = Pick(style.Racks);
        for (var x = far; x != door - step; x += step)
        {
            Place(room, x, back - side, bench);
            Add(x, back - side, x == far ? style.Tools : Pick(style.Parts));
        }

        Place(room, near, front + side, Pick(style.Cabinets));
        for (var y = front + side * 2; y != back - side; y += side)
        {
            Place(room, near, y, rack);
            Add(near, y, Pick(style.Parts));
        }

        if (Math.Abs(near - door) > 1)
            Place(room, near, back - side, Pick(style.Cabinets));

        if (depth >= 7)
        {
            var island = far + Math.Min(2, space - 2) * step;
            var mid = front + (screened ? 5 : 4) * side;
            if (screened)
            {
                void Put(int x, int y) => Place(room, x, y, _roomWall);
                Put(island, front + 3 * side);
                Put(island + step, front + 3 * side);
                for (var x = far; x != near; x += step)
                    Floors[At(x, mid + side)] = style.Aisle;
            }
            for (var i = 0; i < 2; i++)
            {
                var x = island + i * step;
                Place(room, x, mid, bench);
                Add(x, mid, Pick(style.Parts));
                Floors[At(x, mid)] = style.Receiving;
                Floors[At(x, mid - side)] = style.Receiving;
            }
            Seat(room, island, mid - side, style.Stool, side > 0);
        }

        Place(room, far, front + side, Pick(style.Freight));
        StackRow(room, Math.Min(far, far + step), front + side * 2);
        Add(far + 2 * step, front + side * 2, style.Pallet);
        Add(screened ? far : far + step, screened ? front + 4 * side : back - 2 * side, Pick(style.Packing));
    }
}
