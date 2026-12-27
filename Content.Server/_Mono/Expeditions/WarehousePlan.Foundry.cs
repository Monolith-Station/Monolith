using Content.Shared._Mono.Expeditions;
using Robust.Shared.Prototypes;

namespace Content.Server._Mono.Expeditions;

internal sealed partial class WarehousePlan
{
    private void Foundry(FreightDistrictDunGen district, Vector2i center, int bay)
    {
        const int width = 9;
        const int depth = 7;
        var flow = random.Next(2) == 0 ? 1 : -1;
        var line = random.Next(2) == 0 ? 1 : -1;
        var cross = random.Next(-1, 2);
        var failed = random.Next(2) == 0 ? -1 : 1;
        var dispatch = Pick(style.Storage);
        var room = Shell(center.X - width, center.X + width, center.Y - depth, center.Y + depth,
            Pick(style.Workshop), PickWall(district.FoundryWalls));
        Cover(room.Bounds, DistrictPlace.Works);

        int X(int x) => center.X + x * flow;
        int Y(int y) => center.Y + y * line;
        Vector2i Tile(int x, int y) => At(X(x), Y(y));
        void Put(int x, int y, EntProtoId item, EntProtoId? prop = null)
        {
            Place(room, X(x), Y(y), item);
            if (prop is { } top)
                Add(X(x), Y(y), top);
        }

        for (var x = -width - 2; x <= width + 2; x++)
        for (var y = -depth - 2; y <= depth + 2; y++)
        {
            if (Math.Abs(x) > width || Math.Abs(y) > depth)
            {
                var walk = Math.Abs(x) == width + 2 || Math.Abs(y) == depth + 2 ||
                           Math.Abs(y) <= 1 || x == cross || x == cross + 1;
                Floors[Tile(x, y)] = walk ? style.Hardstand : style.Yard;
            }
            else if (Math.Abs(x) < width && Math.Abs(y) < depth)
            {
                if (Math.Abs(y) <= 1 || x == cross || x == cross + 1 || y == -5 && x is >= -7 and <= 4)
                    Floors[Tile(x, y)] = style.Aisle;
                else if (x >= 5 && (y is >= -5 and <= -3 || y == -6 && x <= 6))
                    Floors[Tile(x, y)] = district.Study;
                else if (x <= -7)
                    Floors[Tile(x, y)] = style.Receiving;
                else if (x >= 7)
                    Floors[Tile(x, y)] = dispatch;
                else if (y is >= 2 and <= 4 || y is >= -4 and <= -2 && x <= -3)
                    Floors[Tile(x, y)] = district.WorkPad;
            }
        }

        var forward = Angle.FromDegrees(90 * flow);
        for (var side = -1; side <= 1; side += 2)
        {
            var end = X(side * width);
            var edge = Y(side * depth);
            for (var y = -1; y <= 1; y++)
            {
                Opening(room, end, Y(y), -side * flow, 0);
                Gate(end, Y(y), side * flow, 0, true);
            }
            for (var x = cross; x <= cross + 1; x++)
            {
                Opening(room, X(x), edge, 0, -side * line);
                Gate(X(x), edge, 0, side * line, true);
            }

            Window(end, Y(-4));
            Window(X(side * 5), edge);
            Fixtures.Add(Tile(side * (width + 1), 2), style.LightPost);
            Contents.Add((Tile(side * (width - 1), side > 0 ? -3 : -5), style.Lamp,
                Angle.FromDegrees(-90 * side * flow)));
            Add(X(side * 3), Y(6), style.Lamp, line < 0);
            Contents.Add((Tile(side * width, -2), style.DockSign, Angle.FromDegrees(90 * side * flow)));
        }

        Markings.Add((Tile(-5, 0), district.BayNumbers[bay], Angle.Zero));
        for (var x = 1 - width; x < width; x++)
        {
            Markings.Add((Tile(x, -1), district.LaneLine, Angle.FromDegrees(line > 0 ? 180 : 0)));
            Markings.Add((Tile(x, 1), district.LaneLine, Angle.FromDegrees(line > 0 ? 0 : 180)));
        }

        Put(-8, 3, Pick(style.Freight));
        Put(-7, 3, Pick(style.Crates), style.Pallet);
        Put(-8, 6, Pick(style.Crates));
        Put(-6, 6, district.IndustrialRack, Raid?.Supplies ?? Pick(style.Parts));
        Put(7, 3, Pick(style.Crates), style.Pallet);
        Put(8, 3, style.Pallet);
        Put(6, 6, district.IndustrialRack, Raid?.Supplies ?? Pick(style.Parts));
        Put(7, 6, Pick(style.Crates));
        Put(8, 6, Pick(style.Crates));

        var bench = Pick(style.Benches);
        var stripFrame = bay % 2 == 1;
        var toolBenchStock = style.Tools;
        for (var side = -1; side <= 1; side += 2)
        {
            var machine = side == failed ? Pick(district.Wreckage) : style.Machine;
            var parts = Pick(style.Parts);
            if (stripFrame && side == failed)
            {
                machine = district.FoundrySalvageFrame;
                toolBenchStock = parts;
                parts = district.FoundryWelder;
            }
            else if (stripFrame && Shared?.FoundryPress is { } press)
                machine = press;
            else if (!stripFrame && side == failed && Shared?.FoundrySpares is { } spares && bay / 2 < spares.Count)
                parts = spares[bay / 2];

            Put(side * 5, 3, machine);
            Put(side * 4, 3, bench, parts);
        }
        Put(failed * 6, 3, style.Rubble);
        if (random.Next(2) == 0)
        {
            var heading = Angle.FromDegrees(line > 0 ? 180 : 0);
            Markings.Add((Tile(6 * failed, 1), district.SkidEnd, heading));
            Markings.Add((Tile(6 * failed, 2), district.SkidStart, heading));
            Add(X(6 * failed), Y(5), district.CableOffcut);
            Add(X(4 * failed), Y(4), Pick(style.Packing));
        }
        else
        {
            Markings.Add((Tile(6 * failed, 2), district.Spill, forward));
            Markings.Add((Tile(6 * failed, 1), Pick(style.Grime), forward));
            Add(X(7 * failed), Y(2), style.Cone);
            Add(X(4 * failed), Y(2), style.Cone);
        }

        Put(-5, -3, bench, toolBenchStock);
        var repairStock = Raid?.Supplies ?? Pick(style.Parts);
        Put(-4, -3, bench, stripFrame ? Shared?.FoundryNote : repairStock);
        Put(-7, -6, Pick(style.Cabinets));
        Put(-6, -6, district.IndustrialRack, Pick(style.Parts));
        Add(X(-6), Y(-7), style.WorkshopSign, line < 0);
        for (var x = 3; x <= 6; x++)
            Put(x, -2, _roomWall);
        Put(3, -3, _roomWall);
        Put(3, -4, _roomWall);
        Put(5, -3, bench);
        Add(X(5), Y(-3), style.Monitor, line < 0);
        Put(6, -3, bench, Pick(style.Stationery));
        Dungeon.CorridorExteriorTiles.Add(Tile(5, -4));
        Seat(room, X(5), Y(-4), district.Chair, line > 0);
        Put(7, -6, Pick(style.Crates));
        Put(8, -6, Pick(style.Freight));
    }
}
