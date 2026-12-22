using Content.Shared._Mono.Expeditions;

namespace Content.Server._Mono.Expeditions;

internal sealed partial class WarehousePlan
{
    private void Roadside(FreightDistrictDunGen district, List<(Vector2i Road, Vector2i Normal)> stops,
        List<(Vector2i Road, Vector2i Normal)> caches)
    {
        var first = random.Next(district.Stops.Count);
        for (var i = 0; i < stops.Count; i++)
        {
            var (road, normal) = stops[i];
            if (!TryPlot(road, normal, 7, 6, out var center))
                continue;

            var stop = district.Stops[(first + i) % district.Stops.Count];
            var x = center.X;
            var y = center.Y;
            if (normal.X == 0)
                Storefront(stop, x, y, normal.Y);
            else
                WorkYard(stop, x, y, normal.X);
        }

        foreach (var (road, normal) in caches)
        {
            var inward = normal;
            if (!TryPlot(road, inward, 4, 3, out var center))
            {
                inward = new Vector2i(-Math.Sign(road.X), -Math.Sign(road.Y)) - normal;
                if (!TryPlot(road, inward, 4, 3, out center))
                    continue;
            }

            var x = center.X;
            var y = center.Y;
            var dx = inward.X == 0 ? random.Next(2) * 2 - 1 : inward.X;
            var dy = inward.Y == 0 ? random.Next(2) * 2 - 1 : inward.Y;
            Fixtures.Add(At(x + 2 * dx, y + dy), style.Machine);
            Fixtures.Add(At(x + 2 * dx, y), Pick(style.Freight));
            Add(x + dx, y, Pick(style.Tires));
            for (var i = 0; i < 3; i++)
            {
                Fixtures.Add(At(x - i * dx, y + dy), Pick(style.Racks));
                Add(x - i * dx, y + dy, Pick(district.Salvage));
            }
            Add(x - 2 * dx, y, Pick(style.Packing));
            Fixtures.Add(At(x - 2 * dx, y - dy), Pick(style.Crates));
            Add(x - dx, y - dy, Pick(style.YardClutter));
        }
    }

    private bool TryPlot(Vector2i road, Vector2i normal, int width, int depth, out Vector2i center)
    {
        var tangent = new Vector2i(-normal.Y, normal.X);
        var extent = normal.X == 0 ? depth : width;
        for (var distance = extent + 3; distance <= extent + 9; distance++)
        {
            center = road + normal * distance;
            var clear = true;
            for (var dx = -width; clear && dx <= width; dx++)
            for (var dy = -depth; dy <= depth; dy++)
            {
                if (!Floors.ContainsKey(At(center.X + dx, center.Y + dy)))
                    continue;

                clear = false;
                break;
            }
            if (!clear)
                continue;

            for (var i = 1; i <= distance - extent; i++)
            for (var lane = -1; lane <= 1; lane++)
                Floors.TryAdd(origin + road + normal * i + tangent * lane, style.Track);
            Pave(center.X - width, center.X + width, center.Y - depth, center.Y + depth);
            return true;
        }

        center = default;
        return false;
    }

    private void Storefront(FreightStop stop, int x, int y, int side)
    {
        int Row(int i) => y + i * side;
        var room = Shell(x - 4, x + 4, y - 3, y + 3, stop.Floor);
        Roofs.Add(room.Bounds);
        Opening(room, x - 1, Row(-3), 0, side);
        Opening(room, x + 2, Row(3), 0, -side);
        Add(x - 1, Row(-3), style.OfficeDoor);
        Add(x + 2, Row(3), style.WorkshopDoor);
        Add(x, Row(-3), stop.Sign);
        Window(x - 2, Row(-3));
        Window(x + 2, Row(-3));
        Window(x + 4, y);
        Add(x + 1, Row(-2), style.Lamp, side > 0);
        Add(x - 2, Row(2), style.Lamp, side < 0);
        Place(room, x - 3, Row(2), stop.Cargo);
        Place(room, x - 3, Row(1), Pick(style.Cabinets));
        Place(room, x - 3, y, style.Wall);
        Place(room, x - 2, y, style.Wall);
        for (var i = 0; i <= 3; i++)
        {
            Place(room, x + i, Row(-1), stop.Bench);
            Add(x + i, Row(-1), Pick(stop.Stock));
        }
        for (var i = -1; i <= 1; i++)
        {
            Place(room, x + i, Row(2), Pick(style.Racks));
            Add(x + i, Row(2), Pick(stop.Stock));
        }
        Add(x - 2, Row(-1), Pick(style.OfficeClutter));
        Add(x + 3, Row(1), Pick(style.Packing));
        Stage(x + 3, Row(-4), 1, -side, false);
        Fixtures.Add(At(x - 5, Row(-4)), style.LightPost);
        Fixtures.Add(At(x - 5, Row(2)), style.TrashCart);
        Add(x - 5, Row(1), Pick(style.Refuse));
    }

    private void WorkYard(FreightStop stop, int x, int y, int side)
    {
        int Col(int i) => x + i * side;
        for (var i = -5; i <= 5; i++)
        {
            Fixtures.Add(At(Col(i), y + 5), style.Fence);
            if (i is < -1 or > 1)
                Fixtures.Add(At(Col(i), y - 5), style.Fence);
        }
        var shed = Shell(Math.Min(Col(-2), Col(5)), Math.Max(Col(-2), Col(5)), y, y + 4, stop.Floor);
        Roofs.Add(shed.Bounds);
        for (var i = 0; i <= 2; i++)
            Opening(shed, Col(i), y, 0, 1);
        Opening(shed, Col(5), y + 1, -side, 0);
        Add(Col(5), y + 1, style.WorkshopDoor);
        Add(Col(-1), y, stop.Sign);
        Add(Col(-1), y + 3, style.Lamp);
        Window(Col(-2), y + 2);
        for (var i = 0; i <= 4; i++)
        {
            Place(shed, Col(i), y + 3, stop.Bench);
            Add(Col(i), y + 3, Pick(stop.Stock));
        }
        Place(shed, Col(4), y + 2, stop.Cargo);
        Add(Col(-1), y + 1, Pick(style.YardClutter));
        Container(Math.Min(Col(-5), Col(-2)), y - 3);
        Fixtures.Add(At(Col(-5), y + 3), style.LightPost);
        for (var i = 2; i <= 4; i++)
        {
            Fixtures.Add(At(Col(i), y - 3), Pick(style.Racks));
            Add(Col(i), y - 3, Pick(stop.Stock));
        }
        Add(Col(3), y - 2, style.Pallet);
        Fixtures.Add(At(Col(3), y - 2), Pick(style.Crates));
        Add(Col(4), y - 2, Pick(style.Packing));
        Add(Col(-4), y + 2, Pick(style.Tires));
    }
}
