using System.Threading.Tasks;

namespace Content.Server._Mono.Expeditions;

internal sealed partial class WarehousePlan
{
    private void Yard(int edge, int end, int cross, int hall)
    {
        var freight = random.Next(2) == 0 ? 1 : -1;
        var entry = random.Next(2) == 0 ? 1 : -1;
        var fenceX = edge + 12;
        for (var side = -1; side <= 1; side += 2)
        {
            var ring = side * (edge - 1);
            var row = side * (end - 1);
            Route(At(ring, 0), At(side * (edge + 15), 0));
            Route(At(cross, side * (hall + 2)), At(cross, side * (end + 12)));
            Route(At(1 - edge, row), At(edge - 1, row));
            Route(At(ring, 1 - end), At(ring, end - 1));
            Hardstand(edge, side, hall, side == freight);
            Driveway(end, cross, side, side == entry, fenceX);
        }

        var fenceY = end + 9;
        for (var x = -fenceX; x <= fenceX; x++)
        for (var y = -fenceY; y <= fenceY; y++)
        {
            var tile = At(x, y);
            Floors.TryAdd(tile, style.Yard);
            if (Math.Abs(x) == fenceX && Math.Abs(y) > 1 && Math.Abs(Math.Abs(y) - hall) > 1)
                Fixtures.Add(tile, style.Fence);
        }

        for (var dx = -1; dx <= 1; dx += 2)
        for (var dy = -1; dy <= 1; dy += 2)
        {
            var x = dx * (edge + 5);
            var y = dy * (end + 2);
            for (var i = -3; i <= 3; i++)
            for (var j = -5; j <= 4; j++)
                Floors[At(x + dx * i, y + dy * j)] = style.Hardstand;
            for (var row = -1; row <= 1; row += 2)
            {
                var rack = y + dy * row * 3;
                for (var i = 0; i < 3; i++)
                {
                    var at = x + dx * i;
                    Fixtures.Add(At(at, rack), Pick(style.Racks));
                    Add(at, rack, i == 0 ? style.Tools : Pick(style.Parts));
                }
                Fixtures.Add(At(x - 2 * dx, rack), Pick(style.Freight));
            }
            Stage(x + dx, y, dx, dy, dx == freight);
            Add(x - 2 * dx, y, style.Cone);
        }
    }

    private void DirtRoad(Vector2i start, Vector2i direction, int length)
    {
        var lateral = new Vector2i(-direction.Y, direction.X);
        var bend = random.Next(2) == 0 ? -1 : 1;
        var center = start;
        for (var i = 0; i < length; i++)
        {
            center += direction;
            if (i > 1 && random.Next(3) == 0)
            {
                center += lateral * bend;
                Floors.TryAdd(center - direction + lateral * bend, style.Track);
            }

            for (var j = -1; j <= 1; j++)
                Floors.TryAdd(center + lateral * j, style.Track);
        }
    }

    private async Task Verge(bool erodePaving, Func<Task> suspend)
    {
        var processed = 0;
        var edge = new List<Vector2i>();
        foreach (var (tile, floor) in Floors)
        {
            if (++processed % 1024 == 0)
                await suspend();

            if (floor != style.Road && floor != style.Yard && floor != style.Hardstand && floor != style.Track)
                continue;

            if (!Floors.ContainsKey(tile + new Vector2i(1, 0)) || !Floors.ContainsKey(tile - new Vector2i(1, 0)) ||
                !Floors.ContainsKey(tile + new Vector2i(0, 1)) || !Floors.ContainsKey(tile - new Vector2i(0, 1)))
                edge.Add(tile);
        }

        foreach (var tile in edge)
        {
            if (++processed % 512 == 0)
                await suspend();

            var radius = random.Next(4) == 0 ? random.Next(2, 4) : 1;
            for (var x = -radius; x <= radius; x++)
            for (var y = -radius; y <= radius; y++)
            {
                var distance = x * x + y * y;
                if (distance > radius * radius)
                    continue;

                var at = tile + new Vector2i(x, y);
                if (Floors.TryGetValue(at, out var floor))
                {
                    if (erodePaving && distance < radius && (floor == style.Yard || floor == style.Hardstand && !ByRoad(at)))
                        Floors[at] = style.Verge;
                    continue;
                }

                Floors.Add(at, style.Verge);
                if (random.Next(16) == 0)
                    Markings.Add((at, Pick(style.Stones), Angle.Zero));
            }
        }
    }

    private bool ByRoad(Vector2i tile)
    {
        for (var i = 1; i <= 2; i++)
        {
            if (Floors.GetValueOrDefault(tile + new Vector2i(i, 0)) == style.Road ||
                Floors.GetValueOrDefault(tile - new Vector2i(i, 0)) == style.Road ||
                Floors.GetValueOrDefault(tile + new Vector2i(0, i)) == style.Road ||
                Floors.GetValueOrDefault(tile - new Vector2i(0, i)) == style.Road)
                return true;
        }
        return false;
    }

    private async Task Weathering(bool scatterGrime, Func<Task> suspend)
    {
        var marked = new HashSet<Vector2i>();
        foreach (var marking in Markings)
            marked.Add(marking.Tile);

        var processed = 0;
        foreach (var (tile, floor) in Floors)
        {
            if (++processed % 512 == 0)
                await suspend();

            if (floor == style.Track || floor == style.Gravel)
            {
                if (floor == style.Track && random.NextSingle() < style.GravelChance)
                {
                    var length = random.Next(3, 8);
                    var at = tile;
                    for (var i = 0; i < length; i++)
                    {
                        if (Floors.TryGetValue(at, out var surface) && surface == style.Track)
                            Floors[at] = style.Gravel;

                        at += new Vector2i(random.Next(-1, 2), random.Next(-1, 2));
                    }
                }

                if (random.NextSingle() < style.PebbleChance && !marked.Contains(tile))
                    Markings.Add((tile, Pick(style.Pebbles), Angle.FromDegrees(random.Next(4) * 90)));
                continue;
            }

            if (!scatterGrime || floor == style.Verge || floor == style.Plating || floor == style.Road ||
                random.NextSingle() >= style.GrimeChance || marked.Contains(tile) || Fixtures.ContainsKey(tile) ||
                Dungeon.RoomExteriorTiles.Contains(tile) || Dungeon.CorridorExteriorTiles.Contains(tile))
                continue;

            Markings.Add((tile, Pick(style.Grime), Angle.FromDegrees(random.Next(4) * 90)));
        }
    }

    private void Hardstand(int edge, int side, int hall, bool freight)
    {
        var length = hall + random.Next(6, 9);
        int X(int offset) => side * (edge + offset);
        for (var x = 1; x <= 15; x++)
        for (var y = -length; y <= length; y++)
        {
            var lane = Math.Abs(y) <= 1 || Math.Abs(Math.Abs(y) - hall) <= 1 || x >= 13 && Math.Abs(y) <= hall + 1;
            Floors.Add(At(X(x), y), lane ? style.Road : freight ? style.Yard : style.Hardstand);
        }

        Markings.Add((At(X(5), 0), style.Stop, Angle.FromDegrees(90 * side)));
        for (var row = -1; row <= 1; row += 2)
        {
            Fixtures.Add(At(X(2), row * 2), style.LightPost);
            Fixtures.Add(At(X(13), row * (hall + 2)), style.LightPost);
            Markings.Add((At(X(8), row * hall), style.Arrows, Angle.FromDegrees(90 * row * side)));
            Markings.Add((At(X(14), row * (hall / 2)), style.Arrows, Angle.Zero));
            var near = random.Next(2, 4);
            var far = random.Next(7, 9);
            var back = row * (hall + 4);
            var front = row * 4;
            if (row < 0)
                (near, far) = (far, near);

            if (freight)
            {
                Container(Math.Min(X(near), X(near + 3)), front);
                Container(Math.Min(X(far), X(far + 3)), back);
            }
            else
            {
                for (var i = 0; i < 3; i++)
                {
                    Fixtures.Add(At(X(near + i), front), style.Bricks);
                    Fixtures.Add(At(X(far + i), back), i == 2 ? style.Machine : style.Bricks);
                }

                Add(X(near + 3), front, style.Rubble);
                Add(X(far + 1), back + row, style.Rubble);
            }

            Stage(X(far), front, side, row, freight);
            Stage(X(near), back, side, row, freight);
            var loading = row * (hall - 2);
            Markings.Add((At(X(near + 1), loading), style.Loading, row > 0 ? Angle.Zero : Angle.FromDegrees(180)));
            Add(X(far + 2), loading, style.Cone);
        }
    }

    private void Container(int left, int y)
    {
        var bottom = y < 0 ? y - 1 : y;
        Fixtures.Add(At(left + 1, bottom), Pick(style.Containers));
        for (var x = left; x < left + 4; x++)
        for (var i = 0; i < 2; i++)
            Dungeon.CorridorExteriorTiles.Add(At(x, bottom + i));
    }

    private void Stage(int x, int y, int dx, int dy, bool freight)
    {
        var cargo = freight ? Pick(style.Crates) : Pick(style.Freight);
        for (var i = 0; i < 2; i++)
        {
            Add(x + dx * i, y, style.Pallet);
            Fixtures.Add(At(x + dx * i, y), cargo);
        }

        Fixtures.Add(At(x, y + dy), Pick(style.Freight));
        Add(x + dx * 2, y + dy, Pick(style.YardClutter));
        Add(x + dx * 3, y, Pick(style.Packing));
    }

    private void Driveway(int end, int cross, int side, bool entry, int fenceX)
    {
        var direction = random.Next(2) == 0 ? 1 : -1;
        int X(int offset) => cross + direction * offset;
        int Y(int offset) => side * (end + offset);
        var right = entry ? 7 : 13;
        for (var x = 1 - fenceX; x < fenceX; x++)
        {
            var offset = (x - cross) * direction;
            if (Math.Abs(offset) <= 1 || Math.Abs(offset - 10) <= 1 ||
                offset == 3 || offset == right || entry && offset is >= 4 and <= 6)
                continue;
            Fixtures.Add(At(x, Y(9)), style.Fence);
        }
        var floor = Pick(entry ? style.Office : style.Workshop);
        for (var x = -4; x <= 15; x++)
        for (var y = 1; y <= 12; y++)
        {
            var lane = Math.Abs(x) <= 1 || Math.Abs(x - 10) <= 1 || y >= 10 && x is >= 2 and <= 8;
            var covered = x >= 3 && x <= right && y is >= 3 and <= 9;
            var surface = covered ? floor : style.Yard;
            if (lane)
                surface = covered ? style.Plate : style.Road;
            else if (covered && y is 4 or 8)
                surface = entry ? style.Receiving : style.Aisle;
            else if (covered && x is 4 or 5)
                surface = entry ? style.Office[0] : style.Receiving;
            Floors.Add(At(X(x), Y(y)), surface);
        }

        Markings.Add((At(X(5), Y(11)), style.Arrows, Angle.FromDegrees(direction * (entry ? -90 : 90))));
        var bottom = Math.Min(Y(3), Y(9));
        var left = Math.Min(X(3), X(right));
        Cover(new Box2i(At(left, bottom), At(left + right - 2, bottom + 7)));
        for (var y = 3; y <= 9; y++)
        {
            Fixtures.Add(At(X(3), Y(y)), _warehouseWall ?? style.Wall);
            Fixtures.Add(At(X(right), Y(y)), _warehouseWall ?? style.Wall);
        }

        for (var i = 0; i < 2; i++)
        {
            var y = Y(3 + 6 * i);
            var angle = Angle.FromDegrees(90 * direction * (1 - 2 * i));
            Contents.Add((At(X(i == 0 ? 4 : right - 1), Y(6)), style.Lamp, angle));
            Fixtures.Add(At(X(-2), Y(i == 0 ? 3 : 8)), style.LightPost);
            Add(X(2), Y(i == 0 ? 3 : 8), style.Cone);
            Markings.Add((At(X(10 * i), Y(8 - i * 6)), entry ? style.Stop : style.Arrows,
                side == 1 - 2 * i ? Angle.FromDegrees(180) : Angle.Zero));
            if (entry)
            {
                Window(X(3), Y(5 + i * 2));
                Window(X(7), Y(5 + i * 2));
                Window(X(4), y);
                Window(X(6), y);
                Add(X(5), y, style.OfficeDoor);
                Fixtures.Add(At(X(12), Y(i == 0 ? 3 : 8)), style.LightPost);
            }
            else
            {
                for (var lane = 9; lane <= 11; lane++)
                    Markings.Add((At(X(lane), y), style.Stripe, side == 1 - 2 * i ? Angle.Zero : Angle.FromDegrees(180)));
            }
        }

        if (entry)
        {
            Fixtures.Add(At(X(4), Y(5)), Pick(style.Desks));
            Add(X(4), Y(5), style.Monitor, side < 0);
            Add(X(4), Y(4), Pick(style.Chairs), side > 0);
            Fixtures.Add(At(X(6), Y(8)), Pick(style.Filing));
            Add(X(6), Y(7), Pick(style.OfficeClutter));
            Add(X(3), Y(4), style.DockSign);
            Stage(X(12), Y(6), direction, side, true);
        }
        else
        {
            Add(X(3), Y(4), style.WorkshopSign);
            Fixtures.Add(At(X(4), Y(8)), Pick(style.Cabinets));
            var bench = Pick(style.Benches);
            for (var x = 4; x <= 6; x++)
            {
                Fixtures.Add(At(X(x), Y(4)), bench);
                Add(X(x), Y(4), Pick(style.Parts));
            }

            Fixtures.Add(At(X(7), Y(8)), style.Machine);
            Fixtures.Add(At(X(12), Y(8)), Pick(style.Tires));
            Add(X(7), Y(7), Pick(style.YardClutter));
        }

        Fixtures.Add(At(X(-4), Y(6)), style.TrashCart);
        Fixtures.Add(At(X(-4), Y(7)), Pick(style.Refuse));
        Add(X(-3), Y(5), Pick(style.YardClutter));
        Fixtures.Add(At(X(-3), Y(7)), Pick(style.Refuse));
    }
}
