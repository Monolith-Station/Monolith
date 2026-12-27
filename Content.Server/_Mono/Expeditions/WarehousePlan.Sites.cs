using Content.Shared._Mono.Expeditions;
using Content.Shared.Maps;
using Content.Shared.Procedural;
using Robust.Shared.Prototypes;

namespace Content.Server._Mono.Expeditions;

internal sealed partial class WarehousePlan
{
    public SharedDistrictDunGen? Shared;

    private DungeonRoom Building(int x, int front, int side, int width, int depth,
        ProtoId<ContentTileDefinition> floor, EntProtoId wall, EntProtoId door, EntProtoId sign)
    {
        var back = front + side * depth;
        var bottom = Math.Min(front, back);
        var top = Math.Max(front, back);
        Pave(x - width - 2, x + width + 2, bottom - 2, top + 2);
        var room = Shell(x - width, x + width, bottom, top, floor, wall);
        Cover(room.Bounds, _site == FreightSite.Clinic ? DistrictPlace.Clinic : DistrictPlace.Camp);
        Opening(room, x - 2, front, 0, side);
        Opening(room, x + 2, back, 0, -side);
        Add(x - 2, front, door);
        Add(x + 2, back, door);
        Add(x - 2, front + side, style.Mat);
        for (var i = -3; i <= -1; i++)
            Floors[At(x + i, front - 2 * side)] = style.Hardstand;
        Add(x, front, sign);
        Window(x - 3, front);
        Window(x + 2, front);
        Window(x - 1, back);
        Add(x + 1, front + side, style.Lamp, side > 0);
        for (var dx = -1; dx <= 1; dx += 2)
            Add(x + dx * (width - 2), back - side, style.Lamp, side < 0);

        return room;
    }

    private void Passage(DungeonRoom room, int x, int y, EntProtoId door, bool horizontal = false)
    {
        var tile = At(x, y);
        var across = horizontal ? new Vector2i(1, 0) : new Vector2i(0, 1);
        room.Tiles.Remove(tile + across);
        room.Tiles.Remove(tile - across);
        Contents.Add((tile, door, horizontal ? Angle.FromDegrees(90) : Angle.Zero));
    }

    private void WashStation(DungeonRoom room, FreightDistrictDunGen district, int x, int y, int side)
    {
        Place(room, x - 1, y, district.Counter);
        Reserve(room, At(x, y));
        Add(x, y, district.Sink, side > 0);
        Place(room, x + 1, y, district.Counter);
    }

    private void Clinic(Vector2i center, FreightDistrictDunGen district)
    {
        _site = FreightSite.Clinic;
        var x = center.X;
        var y = center.Y;
        var side = random.Next(2) == 0 ? 1 : -1;
        var front = y + side * 4;
        var width = random.Next(10, 13);
        var ward = Building(x, front, side, width, 10, district.Ward, PickWall(district.ClinicWalls), district.GlassDoor, district.MedicalSign);
        int Row(int i) => front + i * side;
        void Put(DungeonRoom room, int col, int row) => Place(room, col, row, _roomWall);

        for (var row = 1; row <= 9; row++)
        for (var i = -3; i <= 3; i++)
        {
            if (row is 3 or 7 || i == (row < 3 ? -2 : 2))
                Floors[At(x + i, Row(row))] = district.Treatment;
            else if (row is >= 4 and <= 6 && Math.Abs(i) < 2)
                Floors[At(x + i, Row(row))] = district.Surgery;
        }
        for (var dx = -1; dx <= 1; dx += 2)
        {
            int Col(int i) => x + dx * i;
            var screen = width - 3;
            var privateBed = dx < 0 ? 3 : 7;
            var intakeFloor = dx < 0 ? district.Treatment : district.Ward;
            for (var row = 1; row <= 9; row++)
            {
                if (row is 3 or 7)
                    Passage(ward, Col(4), Row(row), district.GlassDoor, true);
                else if (row is 2 or 8)
                {
                    Window(Col(4), Row(row));
                    Reserve(ward, At(Col(4), Row(row)));
                }
                else
                    Put(ward, Col(4), Row(row));

                for (var i = 5; i < width; i++)
                    Floors[At(Col(i), Row(row))] = row switch
                    {
                        9 => district.Ward,
                        >= 6 => district.Surgery,
                        5 => district.Treatment,
                        _ => intakeFloor
                    };
            }

            for (var i = 5; i < width; i++)
            {
                if (i == 6)
                    Passage(ward, Col(i), Row(5), district.OpenCurtain);
                else
                    Put(ward, Col(i), Row(5));
            }
            Put(ward, Col(screen), Row(privateBed - 1));
            Put(ward, Col(screen), Row(privateBed + 1));
            if (screen > 7)
                Put(ward, Col(screen), Row(dx < 0 ? 1 : 9));

            for (var row = 3; row <= 7; row += 4)
            {
                Place(ward, Col(width - 1), Row(row), district.Bed);
                Add(Col(width - 1), Row(row), district.BedSheet);
                var instruments = Row(row == 3 ? 2 : 8);
                Place(ward, Col(width - 1), instruments, district.InstrumentTable);
                Add(Col(width - 1), instruments, row == 3 ? Pick(district.Dressings) : district.MedicalLoot);
                Passage(ward, Col(screen), Row(row), district.OpenCurtain, true);
                Seat(ward, Col(width - 1), Row(row == 3 ? 4 : 6), district.Stool, false);
                Add(Col(row == privateBed ? screen - 1 : screen), Row(row + dx), district.Paper);
            }

            Place(ward, Col(width - 1), Row(1), district.MedicalLocker);
            Place(ward, Col(width - 1), Row(9), district.Bin);
            Add(Col(width - 2), Row(1), style.Lamp, side > 0);
            WashStation(ward, district, Col(6), Row(1), side);
            Add(Col(5), Row(1), Pick(district.Dressings));
            Add(Col(7), Row(1), district.MedicalLoot);
            Place(ward, Col(5), Row(9), district.InstrumentTable);
            Add(Col(5), Row(9), style.Supplies);
            Place(ward, Col(6), Row(9), district.Counter);
            Add(Col(6), Row(9), style.Monitor);
            Place(ward, Col(7), Row(9), district.Counter);
            Add(Col(7), Row(9), Pick(district.Dressings));
            Seat(ward, Col(5), Row(4), district.Chair, side < 0);
            Place(ward, Col(5), Row(6), district.LinenHamper);
            Place(ward, Col(1), Row(5), district.Counter);
            Add(Col(1), Row(5), dx < 0 ? style.Monitor : style.Supplies);
        }
        Seat(ward, x - 1, Row(1), district.Chair, side > 0);
        Seat(ward, x, Row(1), district.Chair, side > 0);
        Place(ward, x + 2, Row(1), style.EndTable);
        Add(x + 2, Row(1), district.Paper);
        Place(ward, x - 3, Row(1), district.Bin);
        Place(ward, x - 1, Row(9), district.Counter);
        Add(x - 1, Row(9), district.Reading);
        Place(ward, x, Row(9), district.Counter);
        Add(x, Row(9), style.Monitor);
        Place(ward, x + 1, Row(9), district.MedicalLocker);
        Place(ward, x + 3, Row(9), district.Pantry);
        Add(x + 2, Row(9), style.Mat);
        Place(ward, x, Row(5), district.Counter);
        Add(x, Row(5), Pick(style.Stationery));
        Seat(ward, x, Row(6), Pick(style.Chairs), side < 0);
        Place(ward, x - 3, Row(9), district.Bin);
        Place(ward, x + 3, Row(1), Pick(style.Plants));
        Add(x - 1, Row(4), Pick(style.OfficeClutter));
        Add(x + 2, Row(7), district.Paper);
        Finish(ward);
        Add(x - 5, front - side, style.Cone);
        Add(x + 3, front - side, style.Cone);

        var desk = x - 6;
        front = y - side * 4;
        var reception = Building(desk, front, -side, 7, 8, district.Reception, PickWall(district.ClinicWalls), style.OfficeDoor, style.NoticeBoard);
        int ReceptionRow(int i) => front - i * side;
        Window(desk + 7, ReceptionRow(3));
        for (var i = -6; i <= 6; i++)
        for (var row = 1; row <= 7; row++)
        {
            if (row >= 4)
                Floors[At(desk + i, ReceptionRow(row))] = district.Ward;
            else if (i == -2 || row >= 2 && i is >= -1 and <= 3)
                Floors[At(desk + i, ReceptionRow(row))] = district.Treatment;
        }
        Seat(reception, desk - 6, front - side, side > 0 ? style.SofaLeft : style.SofaRight, side < 0);
        Seat(reception, desk - 5, front - side, style.SofaMiddle, side < 0);
        Seat(reception, desk - 4, front - side, side > 0 ? style.SofaRight : style.SofaLeft, side < 0);
        Place(reception, desk - 6, ReceptionRow(3), Pick(style.Plants));
        Place(reception, desk + 6, ReceptionRow(1), Pick(style.Amenities));
        var windowSeat = At(desk + 5, ReceptionRow(3));
        Reserve(reception, windowSeat);
        Contents.Add((windowSeat, district.Chair, Angle.FromDegrees(90)));
        for (var i = 4; i <= 5; i++)
            Seat(reception, desk + i, ReceptionRow(1), district.Chair, side < 0);
        for (var i = -6; i <= -3; i++)
        {
            if (i == -5)
                Passage(reception, desk + i, front - 4 * side, style.OfficeDoor);
            else
                Put(reception, desk + i, ReceptionRow(4));
        }
        for (var row = 5; row <= 7; row++)
        {
            Put(reception, desk - 3, ReceptionRow(row));
            Place(reception, desk - 6, front - row * side, row == 7 ? district.MedicalLocker : Pick(style.Filing));
        }
        Place(reception, desk - 4, front - 7 * side, district.InstrumentTable);
        Add(desk - 4, front - 7 * side, district.MedicalLoot);
        Add(desk - 5, front - 6 * side, district.Paper);
        for (var i = -1; i <= 3; i++)
        {
            Place(reception, desk + i, front - 4 * side, district.Counter);
            Add(desk + i, front - 4 * side, i == 0 ? style.Monitor : Pick(style.Stationery), i == 0 && side < 0);
        }
        Place(reception, desk + 3, front - 5 * side, district.Counter);
        Add(desk + 3, front - 5 * side, Pick(style.Drinks));
        Seat(reception, desk, front - 5 * side, Pick(style.Chairs), side > 0);
        Place(reception, desk + 6, front - 5 * side, district.Bin);
        Add(desk + 5, front - 5 * side, district.Paper);
        Add(desk + 4, ReceptionRow(6), Pick(style.OfficeClutter));
        Finish(reception);
        TriageYard(district, x + 9, y, -side);
        Fixtures.Add(At(x - width - 2, y + 2 * side), style.LightPost);
    }

    private void Camp(Vector2i center, FreightDistrictDunGen district)
    {
        void Put(DungeonRoom room, int column, int row) => Place(room, column, row, _roomWall);

        _site = FreightSite.Camp;
        var x = center.X;
        var y = center.Y;
        var side = random.Next(2) == 0 ? 1 : -1;
        var front = y + side * 4;
        for (var dx = -1; dx <= 1; dx += 2)
        {
            var block = x + dx * 9;
            var width = random.Next(5, 7);
            var depth = random.Next(8, 10);
            var room = Building(block, front, side, width, depth, district.Quarters, PickWall(district.HousingWalls), style.OfficeDoor, style.NoticeBoard);
            for (var i = 1 - width; i < width; i++)
            {
                if (i == dx * 2)
                    Passage(room, block + i, front + 4 * side, style.OfficeDoor);
                else if (i != -dx * 2)
                    Put(room, block + i, front + 4 * side);
                else
                    room.Tiles.Remove(At(block + i, front + 4 * side));
            }
            for (var end = -1; end <= 1; end += 2)
            {
                var wall = block + end * (width - 1);
                Place(room, wall, front + 2 * side, district.Bunk);
                Place(room, wall, front + 3 * side, district.Locker);
                Place(room, wall, front + (depth - 1) * side, district.Bunk);
                Place(room, wall, front + 5 * side, district.Locker);
                Place(room, end < 0 ? wall : block + 1, front + (end < 0 ? 1 : 7) * side, district.Footlocker);
            }
            for (var i = -1; i <= 1; i++)
            for (var row = 2; row <= 6; row++)
                if (row != 4)
                    Floors[At(block + i, front + row * side)] = district.Lounge;
            Place(room, block + dx, front + 3 * side, style.EndTable);
            Add(block + dx, front + 3 * side, district.Reading);
            Seat(room, block, front + 6 * side, district.Chair, side < 0);
            Place(room, block, front + 5 * side, style.EndTable);
            Add(block, front + 5 * side, Pick(style.Drinks));
            Seat(room, block + dx, front + 2 * side, district.Chair, side > 0);
            Add(block - 1, front + 5 * side, Pick(style.OfficeClutter));
            Add(block - dx, front + 3 * side, district.Paper);
            if (width == 6)
                Place(room, block + 3 * dx, front + side, district.CoatRack);
            if (width == 6 && depth == 9)
            {
                for (var row = 5; row <= 6; row++)
                    Put(room, block + 3 * dx, front + row * side);
                for (var row = 6; row <= 7; row++)
                for (var i = 4; i <= 5; i++)
                    Floors[At(block + i * dx, front + row * side)] = district.Lounge;
                Place(room, block + 5 * dx, front + 7 * side, style.EndTable);
                Add(block + 5 * dx, front + 7 * side, district.Paper);
                Seat(room, block + 5 * dx, front + 6 * side, district.Stool, side > 0);
            }
            Finish(room);
        }

        var hall = x + 5;
        front = y - side * 4;
        int Row(int row) => front - row * side;
        var mess = Building(hall, front, -side, 10, 10, district.Canteen, PickWall(district.CommercialWalls), style.OfficeDoor, district.KitchenSign);
        Window(hall + 10, front - 5 * side);
        Window(hall - 10, front - 5 * side);
        for (var i = 5; i <= 9; i++)
        for (var row = 3; row <= 9; row++)
            Floors[At(hall + i, Row(row))] = row < 7 ? district.Lounge : district.Kitchen;
        for (var i = 7; i <= 9; i++)
            Put(mess, hall + i, Row(7));

        var table = Pick(style.Desks);
        for (var i = 0; i < 3; i++)
        {
            var start = hall - 8 + i * 7;
            for (var j = 0; j <= 2; j++)
            {
                var windowTable = i == 2 && j == 2;
                var row = i == 2 && !windowTable ? 5 : i == 0 ? 4 : 3;
                var seat = start + j + (windowTable ? 1 : 0);
                Place(mess, seat, Row(row), table);
                Add(seat, Row(row), j == 1 ? Pick(style.Drinks) : Pick(district.Dishes));
                Seat(mess, seat, Row(row - 1), district.Chair, side < 0);
                if (i == 2 ? j != 1 : j == 1)
                    Seat(mess, i == 2 ? seat : start + 2 * i, Row(row + 1), district.Chair, side > 0);
            }
        }
        for (var i = -9; i <= 0; i++)
        {
            for (var row = 7; row <= 9; row++)
                Floors[At(hall + i, front - row * side)] = district.Kitchen;
            if (i == -4)
                Passage(mess, hall + i, front - 6 * side, style.OfficeDoor);
            else if (i is >= -8 and <= -6)
            {
                Place(mess, hall + i, front - 6 * side, district.Counter);
                Add(hall + i, front - 6 * side, Pick(district.Dishes));
            }
            else
                Put(mess, hall + i, Row(6));
        }
        Put(mess, hall, Row(7));
        Put(mess, hall, Row(9));
        for (var row = 3; row <= 5; row++)
        for (var i = -4; i <= -3; i++)
            Floors[At(hall + i, Row(row))] = district.Kitchen;
        for (var row = 4; row <= 5; row++)
            Put(mess, hall - 2, Row(row));
        Place(mess, hall - 3, Row(3), style.EndTable);
        Place(mess, hall - 3, Row(4), style.EndTable);
        Add(hall - 3, Row(4), district.Paper);

        for (var row = 4; row <= 6; row++)
        for (var i = 3; i <= 4; i++)
            Floors[At(hall + i, Row(row))] = district.Lounge;
        for (var i = 8; i <= 9; i++)
            Floors[At(hall + i, Row(2))] = district.Lounge;
        Place(mess, hall + 3, Row(5), style.EndTable);
        Seat(mess, hall + 3, Row(4), district.Armchair, side < 0);
        Seat(mess, hall + 3, Row(6), district.Stool, side > 0);

        Place(mess, hall - 9, Row(9), district.Fridge);
        Place(mess, hall - 9, front - 7 * side, district.Freezer);
        Place(mess, hall - 2, front - 9 * side, district.Stove);
        Place(mess, hall - 2, front - 7 * side, district.Counter);
        Add(hall - 2, front - 7 * side, Pick(district.Dishes));
        WashStation(mess, district, hall - 6, front - 9 * side, side);
        Add(hall - 7, front - 9 * side, Pick(district.Dishes));
        Place(mess, hall - 4, front - 9 * side, district.Counter);
        Place(mess, hall - 1, front - 9 * side, Shared?.MessRationLocker ?? district.Pantry);
        Add(hall - 8, front - 2 * side, district.Paper);
        Add(hall + 3, Row(5), Pick(style.OfficeClutter));
        Place(mess, hall - 3, front - 9 * side, district.Microwave);
        if (Shared?.MessRationLocker == null)
            Add(hall - 4, front - 9 * side, district.Rations);
        Place(mess, hall + 9, Row(9), district.Locker);
        Place(mess, hall + 7, Row(9), style.TrashCart);
        Add(hall + 6, Row(7), style.Refuse[0]);
        Place(mess, hall + 6, Row(9), Pick(style.Amenities));
        Place(mess, hall + 9, front - side, Pick(style.Plants));
        Finish(mess);
        ReliefYard(district, x - 12, y, -side);
        Fixtures.Add(At(x + 15, y + 2 * side), style.LightPost);
    }

    private void TriageYard(FreightDistrictDunGen district, int x, int y, int side)
    {
        ServiceYard(x, y, side, Shared?.TriageRepairPost);
        var facing = side > 0 ? Angle.Zero : Angle.FromDegrees(180);
        Markings.Add((At(x, y + 3 * side), style.Arrows, facing));
        for (var bay = 1; bay <= 3; bay += 2)
        for (var row = 6; row <= 8; row++)
        {
            var tile = At(x + bay, y + row * side);
            if (PaveAisle(tile) && row == 8)
                Markings.Add((tile, style.Stripe, facing));
        }

        var chart = At(x + 2, y + 8 * side);
        if (Floors.GetValueOrDefault(chart) == style.Yard && !Fixtures.ContainsKey(chart))
            Contents.Add((chart, district.Paper, Angle.Zero));
    }

    private void ReliefYard(FreightDistrictDunGen district, int x, int y, int side)
    {
        ServiceYard(x, y, side);
        var facing = side > 0 ? Angle.Zero : Angle.FromDegrees(180);
        Markings.Add((At(x, y + 3 * side), style.Loading, facing));
        PaveAisle(At(x, y + 4 * side));
        for (var lane = -4; lane <= 0; lane++)
        {
            var tile = At(x + lane, y + 5 * side);
            if (PaveAisle(tile) && lane is (-3 or -2))
                Markings.Add((tile, style.Stripe, facing));
        }

        var slips = At(x - 2, y + 4 * side);
        if (Floors.GetValueOrDefault(slips) == style.Yard && !Fixtures.ContainsKey(slips))
            Contents.Add((slips, district.Paper, Angle.Zero));
    }

    private bool PaveAisle(Vector2i tile)
    {
        if (Floors.GetValueOrDefault(tile) != style.Yard || Fixtures.ContainsKey(tile))
            return false;

        Floors[tile] = style.Hardstand;
        return true;
    }

    private void ServiceYard(int x, int y, int side, EntProtoId? lightPost = null)
    {
        Pave(x - 5, x + 5, y + Math.Min(side * 11, side * 2), y + Math.Max(side * 11, side * 2));
        for (var i = -4; i <= 4; i++)
            Fixtures.Add(At(x + i, y + 10 * side), style.Fence);
        Stage(x - 3, y + 6 * side, 1, side, true);
        Fixtures.Add(At(x + 3, y + 4 * side), style.TrashCart);
        Add(x + 3, y + 5 * side, Pick(style.Refuse));
        Fixtures.Add(At(x - 4, y + 2 * side), lightPost ?? style.LightPost);
    }
}
