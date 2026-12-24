using Content.Shared._Mono.Expeditions;
using Robust.Shared.Prototypes;

namespace Content.Server._Mono.Expeditions;

internal sealed partial class WarehousePlan
{
    private void Streets(FreightDistrictDunGen district, List<(Vector2i Road, Vector2i Normal)> stops)
    {
        var west = 0;
        var east = 0;
        var north = 0;
        var south = 0;
        foreach (var (road, normal) in stops)
        {
            var distance = district.Radius / 3 + random.Next(-5, 6);
            if (normal.X == 0)
            {
                var x = Math.Min(distance, Math.Abs(road.X) - 12);
                if (road.X < 0)
                    west = -x;
                else
                    east = x;
            }
            else
            {
                var y = Math.Min(distance, Math.Abs(road.Y) - 11);
                if (road.Y < 0)
                    south = -y;
                else
                    north = y;
            }
        }

        var right = new Vector2i(1, 0);
        var up = new Vector2i(0, 1);
        Street(new Vector2i(west, north), right, up, east - west);
        Street(new Vector2i(west, south), right, up, east - west);
        Street(new Vector2i(west, south), up, right, north - south);
        Street(new Vector2i(east, south), up, right, north - south);

        var seam = random.Next(district.Veins.Count);
        for (var dx = -1; dx <= 1; dx += 2)
        for (var dy = -1; dy <= 1; dy += 2)
        {
            var corner = new Vector2i(dx < 0 ? west : east, dy < 0 ? south : north);
            var across = right * dx;
            var outward = up * dy;
            if (random.Next(2) == 0)
                (across, outward) = (outward, across);
            if (!Landfill(district, corner, outward, -across, seam) &&
                !Landfill(district, corner, across, -outward, seam))
                Landfill(district, corner, -outward, -across, seam);
            seam = (seam + 1) % district.Veins.Count;
        }

        for (var side = -1; side <= 1; side += 2)
        {
            Frontage(district, new Vector2i(west, side < 0 ? south : north), right, up, east - west);
            Frontage(district, new Vector2i(side < 0 ? west : east, south), up, right, north - south);
        }
    }

    private void Street(Vector2i start, Vector2i along, Vector2i normal, int length)
    {
        for (var i = -3; i <= length + 3; i++)
        for (var lane = -3; lane <= 3; lane++)
        {
            var tile = origin + start + along * i + normal * lane;
            if (Math.Abs(lane) > 1 || i < -1 || i > length + 1)
                Floors.TryAdd(tile, style.Hardstand);
            else if (Floors.GetValueOrDefault(tile) == style.Hardstand || !Floors.ContainsKey(tile))
                Floors[tile] = style.Road;
        }
    }

    private void Frontage(FreightDistrictDunGen district, Vector2i start, Vector2i along, Vector2i normal, int length)
    {
        for (var side = -1; side <= 1; side += 2)
        {
            var back = normal * side;
            for (var i = random.Next(7, 13); i < length - 6;)
            {
                var half = random.Next(5, 8);
                var depth = random.Next(4, 6);
                var center = start + along * i + back * (depth + 4);
                var extent = along * half + normal * depth;
                if (!ClearPlot(center, extent.X, extent.Y))
                {
                    i += 2;
                    continue;
                }

                Pave(center.X - extent.X, center.X + extent.X, center.Y - extent.Y, center.Y + extent.Y);
                Terrace(district, center, along, back, half - 1, depth - 1);
                i += 2 * half + random.Next(1, 5);
            }
        }
    }

    private void Terrace(FreightDistrictDunGen district, Vector2i center, Vector2i along, Vector2i back, int width, int depth)
    {
        var flat = random.Next(3) == 0;
        var garage = !flat && random.Next(2) == 0;
        var extent = along * width + back * depth;
        var left = center.X - Math.Abs(extent.X);
        var bottom = center.Y - Math.Abs(extent.Y);
        var room = Shell(left, 2 * center.X - left, bottom, 2 * center.Y - bottom,
            flat ? district.Quarters : garage ? Pick(style.Workshop) : Pick(style.Office),
            flat ? district.HousingWall : garage ? district.GarageWall : district.CommercialWall);
        Roofs.Add(room.Bounds);
        Vector2i AtLot(int x, int y) => center + along * x + back * y;
        void Put(int x, int y, EntProtoId item, EntProtoId? top = null)
        {
            var t = AtLot(x, y);
            Place(room, t.X, t.Y, item);
            if (top is { } prop)
                Add(t.X, t.Y, prop);
        }

        var mirror = random.Next(2) == 0 ? 1 : -1;
        var entry = AtLot(-2 * mirror, -depth);
        var exit = AtLot(2 * mirror, depth);
        Opening(room, entry.X, entry.Y, back.X, back.Y);
        Opening(room, exit.X, exit.Y, -back.X, -back.Y);
        var doorAngle = back.X == 0 ? Angle.Zero : Angle.FromDegrees(90);
        Contents.Add((origin + exit, style.WorkshopDoor, doorAngle));
        if (garage)
        {
            for (var i = -1; i <= 1; i += 2)
            {
                var t = entry + along * i;
                Opening(room, t.X, t.Y, back.X, back.Y);
            }
        }
        else
            Contents.Add((origin + entry, style.OfficeDoor, doorAngle));

        var front = AtLot(2 * mirror, -depth);
        var rear = AtLot(-2 * mirror, depth);
        Window(front.X, front.Y);
        Window(rear.X, rear.Y);
        var rotation = Angle.FromDegrees(back.X != 0 ? 90 * back.X : back.Y > 0 ? 180 : 0);
        Contents.Add((origin + AtLot(0, 1 - depth), style.Lamp, rotation));
        var edge = (width - 1) * mirror;
        if (flat)
        {
            Put(edge, 1, district.Bunk);
            Put(edge, 2, district.Locker);
            Put(edge, 1 - depth, district.Pantry);
            Put(-edge, 1, style.EndTable, Pick(style.Drinks));
            Put(-edge, 2, district.Chair);
            for (var x = 0; x < width; x++)
            {
                if (x != 1)
                    Put(x * mirror, 0, district.HousingWall);
            }
            Put(mirror, 1 - depth, district.Counter, Pick(district.Dishes));
        }
        else if (garage)
        {
            for (var x = -2; x <= 0; x++)
                Put(x * mirror, depth - 1, Pick(style.Benches), x == 0 ? style.Tools : Pick(style.Parts));
            Put(edge, 1, style.Machine);
            Put(edge, 0, Pick(style.Racks), Pick(style.Packing));
            Put(edge - mirror, 0, Pick(style.Crates));
        }
        else
        {
            for (var x = 0; x <= 2; x++)
                Put(x * mirror, 0, district.Counter, x == 1 ? style.Monitor : Pick(style.Stationery));
            Put(-edge, 1, Pick(style.Filing));
            Put(-edge, 2, Pick(style.Filing));
            Put(edge, 1 - depth, Pick(style.Plants));
            Put(mirror, 1, Pick(style.Chairs));
        }
    }
}
