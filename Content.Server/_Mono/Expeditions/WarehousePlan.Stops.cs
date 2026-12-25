using Content.Shared._Mono.Expeditions;
using Content.Shared.Decals;
using Robust.Shared.Prototypes;

namespace Content.Server._Mono.Expeditions;

internal sealed partial class WarehousePlan
{
    private const int StopHalfWidth = 7;
    private const int StopHalfDepth = 6;

    private void Roadside(FreightDistrictDunGen district, List<(List<Vector2i> Road, Vector2i Normal)> stops,
        List<(Vector2i Road, Vector2i Normal)> caches)
    {
        var first = random.Next(district.Stops.Count);
        for (var i = 0; i < stops.Count; i++)
        {
            var (road, normal) = stops[i];
            if (!TryFrontage(road, ref normal, out var center))
                continue;

            var stop = district.Stops[(first + i) % district.Stops.Count];
            var x = center.X;
            var y = center.Y;
            if (normal.X == 0)
                Storefront(stop, x, y, normal.Y);
            else
                WorkYard(stop, x, y, normal.X);

            StopApron(district, stop, center, normal);
        }

        foreach (var (road, normal) in caches)
        {
            var inward = normal;
            if (!TryPlot(road, inward, 4, 3, out var center))
            {
                inward = new Vector2i(-Math.Sign(road.X), -Math.Sign(road.Y)) - normal;
                if (!TryPlot(road, inward, 4, 3, out center))
                {
                    inward = -normal;
                    if (!TryPlot(road, inward, 4, 3, out center))
                        continue;
                }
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

    private void StopApron(FreightDistrictDunGen district, FreightStop stop, Vector2i center, Vector2i inward)
    {
        var yard = inward.X != 0;
        var across = yard ? new Vector2i(0, 1) : new Vector2i(1, 0);
        var edge = origin + center - inward * (yard ? StopHalfWidth : StopHalfDepth);
        var facing = Angle.FromDegrees(yard ? -90 * inward.X : inward.Y > 0 ? 0 : 180);
        var flank = facing + Angle.FromDegrees(90);
        Vector2i Apron(int lane, int depth) => edge + across * lane + inward * depth;
        void Mark(int lane, int depth, ProtoId<DecalPrototype> decal, Angle angle) =>
            Markings.Add((Apron(lane, depth), decal, angle));

        if (stop.Sign == district.KitchenSign)
        {
            PaveAisle(Apron(-1, 2));
            Mark(-1, 1, style.Arrows, facing);
            Mark(-2, 1, style.Stripe, flank);
            Mark(0, 2, style.Stripe, flank);
            Contents.Add((Apron(-3, 1), district.Paper, Angle.Zero));
        }
        else if (stop.Sign == district.ResearchSign)
        {
            Mark(-1, 2, style.Stripe, flank);
            Mark(2, 2, style.Stripe, flank);
            Contents.Add((Apron(0, 2), style.Mat, facing));
            Contents.Add((Apron(1, 2), style.Mat, facing));
        }
        else if (stop.Sign == style.DockSign)
        {
            for (var lane = 1; lane <= 2; lane++)
            for (var depth = 1; depth <= 2; depth++)
                PaveAisle(Apron(lane, depth));

            Mark(2, 1, style.Loading, facing);
            Mark(1, 2, style.Stripe, flank);
            Contents.Add((Apron(2, 2), style.Pallet, Angle.Zero));
        }
        else
        {
            Mark(0, 1, style.Stop, facing);
            Mark(1, 1, district.SkidEnd, facing);
            Mark(1, 2, district.SkidStart, facing);
            Contents.Add((Apron(2, 1), district.Paper, Angle.Zero));
            Contents.Add((Apron(2, 2), style.Rubble, Angle.Zero));
        }
    }

    private bool Landfill(FreightDistrictDunGen district, Vector2i corner, Vector2i inward, Vector2i along, int seam)
    {
        var span = Math.Abs(along.X == 0 ? corner.Y : corner.X);
        for (var offset = 10; offset <= span; offset += 3)
        {
            var center = corner + inward * 11 + along * offset;
            if (!ClearPlot(center, 7, 7))
                continue;

            Pave(center.X - 7, center.X + 7, center.Y - 7, center.Y + 7);
            var across = random.Next(2) == 0 ? along : -along;

            Vector2i Pad(int x, int y) => origin + center + across * x + inward * y;
            var vein = district.Veins[seam];
            for (var x = -4; x <= 4; x++)
            {
                var depth = random.Next(1, 4);
                for (var y = 0; y < depth; y++)
                    Fixtures.Add(Pad(x, 5 - y), y == 1 || x % 3 == 0 ? vein : district.ScrapPile);
            }

            for (var y = -4; y <= 1; y++)
            {
                Fixtures.Add(Pad(-5, y), district.ScrapPile);
                if (random.Next(2) == 0)
                    Fixtures.Add(Pad(-4, y), vein);
            }

            for (var i = -6; i <= 6; i++)
            {
                if (Math.Abs(i) > 1)
                    Fixtures.Add(Pad(i, -6), style.Fence);
                Fixtures.Add(Pad(i, 6), style.Fence);
                if (Math.Abs(i) == 6)
                    continue;
                Fixtures.Add(Pad(-6, i), style.Fence);
                if (i is not (2 or 3))
                    Fixtures.Add(Pad(6, i), style.Fence);
            }
            for (var x = -4; x <= 4; x += 2)
                Contents.Add((Pad(x, 2), Pick(style.Refuse), Angle.Zero));
            Fixtures.Add(Pad(-2, -4), style.TrashCart);
            Fixtures.Add(Pad(-3, -4), style.TrashCart);
            Contents.Add((Pad(-3, -3), Pick(style.Refuse), Angle.Zero));
            Contents.Add((Pad(3, -3), Pick(style.Tires), Angle.Zero));
            Fixtures.Add(Pad(4, -4), style.LightPost);
            Fixtures.Add(Pad(4, -2), Pick(style.Racks));
            Fixtures.Add(Pad(4, -1), Pick(style.Racks));
            Contents.Add((Pad(4, -2), district.MiningKit, Angle.Zero));
            Contents.Add((Pad(4, -1), Pick(style.Parts), Angle.Zero));
            Fixtures.Add(Pad(4, 1), district.Surplus);
            for (var x = -2; x <= 2; x += 2)
            {
                var tile = Pad(x, random.Next(0, 2));
                Fixtures.Add(tile, Pick(district.Wreckage));
                Contents.Add((tile, style.Pallet, Angle.Zero));
            }
            return true;
        }
        return false;
    }

    private bool TryFrontage(List<Vector2i> road, ref Vector2i normal, out Vector2i center)
    {
        for (var i = 0; i < road.Count; i++)
        {
            var offset = i % 2 == 0 ? i / 2 : -(i + 1) / 2;
            var point = road[road.Count / 2 + offset];
            if (TryPlot(point, normal, StopHalfWidth, StopHalfDepth, out center))
                return true;
            if (TryPlot(point, -normal, StopHalfWidth, StopHalfDepth, out center))
            {
                normal = -normal;
                return true;
            }
        }

        center = default;
        return false;
    }

    private bool ClearPlot(Vector2i center, int width, int depth)
    {
        for (var dx = -width; dx <= width; dx++)
        for (var dy = -depth; dy <= depth; dy++)
        {
            if (Floors.ContainsKey(At(center.X + dx, center.Y + dy)))
                return false;
        }
        return true;
    }

    private bool TryPlot(Vector2i road, Vector2i normal, int width, int depth, out Vector2i center)
    {
        var tangent = new Vector2i(-normal.Y, normal.X);
        var extent = normal.X == 0 ? depth : width;
        for (var distance = extent + 3; distance <= extent + 9; distance++)
        {
            center = road + normal * distance;
            if (!ClearPlot(center, width, depth))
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
        var room = Shell(x - 4, x + 4, y - 3, y + 3, stop.Floor, stop.Wall);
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
        Place(room, x - 3, y, stop.Wall);
        Place(room, x - 2, y, stop.Wall);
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
        var shed = Shell(Math.Min(Col(-2), Col(5)), Math.Max(Col(-2), Col(5)), y, y + 4, stop.Floor, stop.Wall);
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
