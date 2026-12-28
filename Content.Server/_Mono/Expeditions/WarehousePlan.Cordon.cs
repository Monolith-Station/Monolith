using Content.Shared._Mono.Expeditions;
using Robust.Shared.Prototypes;

namespace Content.Server._Mono.Expeditions;

internal sealed partial class WarehousePlan
{
    private void Cordon(FreightDistrictDunGen district, Vector2i center, bool resuscitation)
    {
        const int width = 9;
        const int depth = 7;
        var mirror = random.Next(2) == 0 ? 1 : -1;
        var line = random.Next(2) == 0 ? 1 : -1;
        var room = Shell(center.X - width, center.X + width, center.Y - depth, center.Y + depth,
            style.Aisle, PickWall(district.ClinicWalls));
        Cover(room.Bounds, DistrictPlace.Hospital);

        int X(int x) => center.X + x * mirror;
        int Y(int y) => center.Y + y * line;
        Vector2i Tile(int x, int y) => At(X(x), Y(y));
        void Prop(int x, int y, EntProtoId item, bool turn = false) => Add(X(x), Y(y), item, turn);
        void Put(int x, int y, EntProtoId item, EntProtoId? top = null)
        {
            Place(room, X(x), Y(y), item);
            if (top is { } prop)
                Prop(x, y, prop);
        }

        void Pane(int x, int y)
        {
            Window(X(x), Y(y));
            Reserve(room, Tile(x, y));
        }

        void Chair(int x, int y, EntProtoId item, bool turn)
        {
            Dungeon.CorridorExteriorTiles.Add(Tile(x, y));
            Seat(room, X(x), Y(y), item, turn);
        }

        for (var x = -width - 2; x <= width + 2; x++)
        for (var y = -depth - 2; y <= depth + 2; y++)
        {
            if (Math.Abs(x) > width || Math.Abs(y) > depth)
            {
                var walk = Math.Abs(x) == width + 2 || Math.Abs(y) == depth + 2 ||
                           y < -depth && x is >= -6 and <= 5 || y > depth && Math.Abs(x) <= 3 ||
                           x > width && y is >= -5 and <= -3;
                Floors[Tile(x, y)] = walk ? style.Hardstand : style.Yard;
            }
            else if (Math.Abs(x) < width && Math.Abs(y) < depth)
            {
                if (y is >= -5 and <= -3 && x is >= -4 and <= -2 || x == -1 && y is -4 or -3)
                    Floors[Tile(x, y)] = district.Reception;
                else if (y is >= -4 and <= -2 && x <= -6)
                    Floors[Tile(x, y)] = district.Ward;
                else if (y < -1 && x < -3)
                    Floors[Tile(x, y)] = district.Lounge;
                else if (y is >= -6 and <= -4 && x is >= 3 and <= 6 || y == -5 && x == 2)
                    Floors[Tile(x, y)] = district.Reception;
                else if (y < -1 && x > 2 || y >= 0 && x < -2)
                    Floors[Tile(x, y)] = district.Ward;
                else if (y >= 0 && x > 3)
                    Floors[Tile(x, y)] = resuscitation && x is >= 5 and <= 7 && y is >= 2 and <= 4
                        ? district.Treatment : district.Surgery;
            }
        }

        for (var x = 0; x <= 1; x++)
        {
            Opening(room, X(x), Y(-depth), 0, line);
            Gate(X(x), Y(-depth), 0, -line, true);
            Gate(X(x), Y(-1), 0, -line, true);
            Reserve(room, Tile(x, -1));
        }
        Opening(room, X(0), Y(depth), 0, -line);
        Gate(X(0), Y(depth), 0, line, true);
        Opening(room, X(width), Y(-4), -mirror, 0);
        Gate(X(width), Y(-4), mirror, 0, true);

        Pane(-4, -depth);
        Pane(5, -depth);
        Pane(-1, depth);
        Prop(-1, -depth, district.MedicalSign, line < 0);
        Prop(2, depth, style.DockSign, line > 0);
        Prop(-2, -6, style.Lamp, line > 0);
        Prop(3, -6, style.Lamp, line > 0);
        Prop(1, 6, style.Lamp, line < 0);
        Fixtures.Add(Tile(-6, -8), style.LightPost);
        Fixtures.Add(Tile(3, 8), style.LightPost);
        Prop(-2, -8, style.Cone);
        Prop(3, -8, style.Cone);
        Prop(2, -9, style.Cone);
        var abandoned = random.Next(2) == 0;
        Put(3, -2, style.FoldingTable, abandoned ? Pick(style.OfficeClutter) : district.Paper);
        if (abandoned)
            Put(6, -2, style.EndTable, district.Paper);
        else
            Markings.Add((Tile(-6, -5), district.Spill, Angle.Zero));
        Markings.Add((Tile(0, -8), style.Arrows, Angle.FromDegrees(line > 0 ? 0 : 180)));
        Markings.Add((Tile(0, 8), style.Loading, Angle.FromDegrees(line > 0 ? 0 : 180)));

        for (var x = -width + 1; x < width; x++)
        {
            if (x is 0 or 1)
                continue;

            if (x is -5 or -4 or 4 or 5)
                Pane(x, -1);
            else
                Put(x, -1, _roomWall);
        }
        Put(-3, -2, _roomWall);
        Put(-2, -2, _roomWall);
        Put(-1, -6, _roomWall);
        Put(-1, -5, _roomWall);
        Put(-6, -2, _roomWall);
        for (var y = -3; y <= -2; y++)
            Put(2, y, _roomWall);
        Prop(-3, -2, style.NoticeBoard, line < 0);
        Prop(-7, -2, style.Lamp, line < 0);
        Prop(7, -2, style.Lamp, line < 0);
        Prop(2, 0, style.Lamp, line > 0);
        Markings.Add((Tile(0, -3), district.FirstAidMark, Angle.Zero));
        Markings.Add((Tile(7, -5), district.Drain, Angle.Zero));
        Markings.Add((Tile(7, -4), district.StandClear, Angle.Zero));
        for (var y = -6; y <= 6; y++)
        {
            if (y == -1)
                continue;

            if (y >= -4)
                Markings.Add((Tile(-1, y), district.TriageLine, Angle.FromDegrees(mirror > 0 ? 0 : 180)));
            if (y is not (-3 or -2))
                Markings.Add((Tile(2, y), district.TriageLine, Angle.FromDegrees(mirror > 0 ? 180 : 0)));
        }

        Chair(-8, -6, mirror == line ? style.SofaLeft : style.SofaRight, line > 0);
        Chair(-7, -6, style.SofaMiddle, line > 0);
        Chair(-6, -6, mirror == line ? style.SofaRight : style.SofaLeft, line > 0);
        Put(-5, -6, style.EndTable, district.Reading);
        Put(-4, -6, Pick(style.Plants));
        Put(-8, -4, district.Water);
        Put(-8, -2, district.Bin);
        Chair(-6, -4, district.Armchair, line < 0);
        Reserve(room, Tile(-6, -3));
        Dungeon.CorridorExteriorTiles.Add(Tile(-6, -3));
        Contents.Add((Tile(-6, -3), district.Armchair, Angle.FromDegrees(-90 * mirror)));
        Put(-8, -3, style.EndTable, abandoned ? district.Paper : district.CanteenCup);
        var intake = resuscitation ? district.PatientCharts : Shared?.CordonNote ?? district.PatientCharts;
        Put(-4, -4, style.FoldingTable, district.Paper);
        Put(-3, -4, style.FoldingTable, intake);
        Chair(-4, -3, district.Chair, line < 0);
        Chair(-3, -3, district.Chair, line < 0);
        Put(-4, -2, Pick(style.Plants));
        Put(-3, -6, district.CoatRack);
        Put(4, -2, Pick(style.Filing));
        Put(5, -2, Pick(style.Filing));
        Put(8, -2, district.MedicalLocker);
        Put(4, -6, district.Stretcher);
        Put(4, -4, district.Counter);
        Prop(4, -4, style.Monitor, line < 0);
        Put(5, -4, district.Counter, Pick(style.Stationery));
        var intakeStock = Raid?.Supplies ?? Pick(district.Dressings);
        Put(6, -4, district.Counter, resuscitation ? intakeStock : (EntProtoId?) null);
        Chair(6, -3, district.EvacuationChair, line < 0);
        WashStation(room, district, X(7), Y(-6), line);
        Dungeon.CorridorExteriorTiles.Add(Tile(7, -6));
        Prop(8, -6, district.Towel);
        Put(8, -3, style.EndTable);

        for (var y = 0; y < depth; y++)
        {
            if (y is 1 or 5)
            {
                Passage(room, X(-2), Y(y), district.OpenCurtain, true);
                Passage(room, X(3), Y(y), district.GlassDoor, true);
                Reserve(room, Tile(-2, y));
                Reserve(room, Tile(3, y));
            }
            else
            {
                Put(-2, y, _roomWall);
                if (y is 2 or 4)
                    Pane(3, y);
                else
                    Put(3, y, _roomWall);
            }
        }

        for (var y = 1; y <= 5; y += 4)
        {
            var row = y == 1 ? 0 : 6;
            Pane(-width, y == 1 ? 2 : 4);
            Contents.Add((Tile(-8, y), style.Lamp, Angle.FromDegrees(90 * mirror)));
            Contents.Add((Tile(8, y), style.Lamp, Angle.FromDegrees(-90 * mirror)));
            Put(-7, row, district.Bed, district.BedSheet);
            Put(-6, row, district.InstrumentTable, y == 1 ? district.Towel : district.PatientCharts);
            Put(-4, row, district.Bed, y == 1 && abandoned ? (EntProtoId?) null : district.BedSheet);
            Chair(-3, row, district.Stool, false);
        }

        Put(-8, 3, district.MedicalLocker);
        Put(-7, 3, district.Counter);
        Prop(-7, 3, style.Monitor, line < 0);
        Put(-6, 3, district.Counter, abandoned ? district.Paper : district.CanteenCup);
        Chair(-7, 4, district.EvacuationChair, line < 0);
        Put(-3, 3, _roomWall);
        Passage(room, X(-4), Y(3), district.OpenCurtain);
        Passage(room, X(-5), Y(3), district.OpenCurtain);
        Put(-8, 6, district.Bin);

        WashStation(room, district, X(6), Y(6), -line);
        Dungeon.CorridorExteriorTiles.Add(Tile(6, 6));
        Prop(5, 6, district.Towel);
        Put(8, 6, district.LinenHamper);
        Put(8, 0, district.MedicalLocker);
        Put(6, 0, district.Counter, district.EmptyMedkit);
        Put(7, 0, district.Counter, Raid?.Supplies ?? Pick(district.Dressings));
        if (resuscitation)
        {
            Prop(3, 3, district.TheatreSign, line < 0);
            Put(6, 3, district.OperatingTable);
            Put(7, 3, district.InstrumentTable, district.Defibrillator);
            Chair(6, 4, district.Stool, false);
            Put(5, 0, district.Counter);
            Prop(5, 0, style.Monitor, line > 0);
        }
        else
        {
            Put(4, 3, _roomWall);
            Put(5, 3, _roomWall);
            Passage(room, X(6), Y(3), district.OpenCurtain);
            Put(7, 3, _roomWall);
            Put(8, 3, _roomWall);
            if (Shared?.CompressionBed is { } cuff)
            {
                Put(5, 2, cuff);
                Prop(4, 6, district.BedSheet);
            }
            else
                Put(5, 2, district.Bed, district.BedSheet);

            Put(4, 2, district.InstrumentTable, intakeStock);
            Put(5, 4, district.Bed, district.BedSheet);
            Put(4, 6, district.Dresser);
            Chair(7, 4, district.Stool, false);
        }
    }
}
