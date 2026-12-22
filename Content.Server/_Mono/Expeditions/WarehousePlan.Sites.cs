using Content.Shared._Mono.Expeditions;
using Content.Shared.Maps;
using Content.Shared.Procedural;
using Robust.Shared.Prototypes;

namespace Content.Server._Mono.Expeditions;

internal sealed partial class WarehousePlan
{
    private DungeonRoom Building(int x, int front, int side, int width, int depth,
        ProtoId<ContentTileDefinition> floor, EntProtoId door, EntProtoId sign)
    {
        var back = front + side * depth;
        var bottom = Math.Min(front, back);
        var top = Math.Max(front, back);
        Pave(x - width - 2, x + width + 2, bottom - 2, top + 2);
        var room = Shell(x - width, x + width, bottom, top, floor);
        Roofs.Add(room.Bounds);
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
        {
            Window(x + dx * width, front + side * (depth / 2));
            Add(x + dx * (width - 2), back - side, style.Lamp, side < 0);
        }

        return room;
    }

    private void Clinic(Vector2i center, FreightDistrictDunGen district)
    {
        _site = FreightSite.Clinic;
        var x = center.X;
        var y = center.Y;
        var side = random.Next(2) == 0 ? 1 : -1;
        var front = y + side * 4;
        var width = random.Next(10, 13);
        var ward = Building(x, front, side, width, 10, district.Ward, style.WorkshopDoor, district.MedicalSign);
        var bench = Pick(style.Benches);
        for (var dx = -1; dx <= 1; dx += 2)
        {
            var end = x + dx * (width - 1);
            Place(ward, end, front + side, district.MedicalLocker);
            for (var i = 0; i < 2; i++)
            {
                var bed = x + dx * (4 + i * 4);
                for (var row = 3; row <= 7; row += 4)
                {
                    Place(ward, bed, front + row * side, district.Bed);
                    Place(ward, bed + dx, front + row * side, style.EndTable);
                    Add(bed + dx, front + row * side, row == 3 ? Pick(style.Drinks) : Pick(district.Dressings));
                }
            }

            for (var i = 4; i <= width - 2; i++)
            {
                var open = dx == side ? i <= 5 : i == width - 2;
                Place(ward, x + dx * i, front + 5 * side, open ? district.OpenCurtain : district.Curtain);
            }
            Place(ward, x + 5 * dx, front + side, district.Sink);
            Place(ward, x + dx, front + 5 * side, bench);
            Add(x + dx, front + 5 * side, dx < 0 ? style.Monitor : style.Supplies);
            Place(ward, end, front + 9 * side, Pick(style.Cabinets));
        }
        Place(ward, x, front + 5 * side, bench);
        Add(x, front + 5 * side, Pick(style.Stationery));
        Seat(ward, x, front + 6 * side, Pick(style.Chairs), side < 0);
        Finish(ward);
        Add(x - 5, front - side, style.Cone);
        Add(x + 3, front - side, style.Cone);

        var desk = x - 6;
        front = y - side * 4;
        var reception = Building(desk, front, -side, 7, 8, district.Reception, style.OfficeDoor, style.NoticeBoard);
        Seat(reception, desk - 6, front - side, side > 0 ? style.SofaLeft : style.SofaRight, side < 0);
        Seat(reception, desk - 5, front - side, style.SofaMiddle, side < 0);
        Seat(reception, desk - 4, front - side, side > 0 ? style.SofaRight : style.SofaLeft, side < 0);
        Place(reception, desk - 6, front - 2 * side, Pick(style.Plants));
        Place(reception, desk + 6, front - side, Pick(style.Amenities));
        for (var i = 3; i <= 5; i++)
            Seat(reception, desk + i, front - side, district.Chair, side < 0);
        var counter = Pick(style.Desks);
        for (var i = -1; i <= 4; i++)
        {
            Place(reception, desk + i, front - 4 * side, counter);
            Add(desk + i, front - 4 * side, i == 0 ? style.Monitor : Pick(style.Stationery));
        }
        Seat(reception, desk, front - 5 * side, Pick(style.Chairs), side > 0);
        for (var i = -6; i <= -3; i++)
            Place(reception, desk + i, front - 6 * side, i == -3 ? district.MedicalLocker : Pick(style.Filing));
        Finish(reception);
        ServiceYard(x + 9, y, -side);
        Fixtures.Add(At(x - width - 2, y + 2 * side), style.LightPost);
    }

    private void Camp(Vector2i center, FreightDistrictDunGen district)
    {
        _site = FreightSite.Camp;
        var x = center.X;
        var y = center.Y;
        var side = random.Next(2) == 0 ? 1 : -1;
        var front = y + side * 4;
        for (var dx = -1; dx <= 1; dx += 2)
        {
            var block = x + dx * 9;
            var width = random.Next(5, 7);
            var room = Building(block, front, side, width, random.Next(8, 10), district.Quarters, style.OfficeDoor, style.NoticeBoard);
            for (var end = -1; end <= 1; end += 2)
            {
                var wall = block + end * (width - 1);
                for (var row = 2; row <= 5; row += 3)
                {
                    Place(room, wall, front + row * side, district.BunkBottom);
                    Add(wall, front + row * side, district.BunkTop);
                    Place(room, wall, front + (row + 1) * side, district.Locker);
                }
            }
            Place(room, block - width + 2, front + 2 * side, district.Footlocker);
            Place(room, block + width - 2, front + 5 * side, district.Footlocker);
            Place(room, block + dx, front + 4 * side, style.EndTable);
            Add(block + dx, front + 4 * side, dx == side ? district.Television : district.Manual);
            Seat(room, block, front + 5 * side, district.Chair, side < 0);
            Place(room, block, front + 4 * side, style.EndTable);
            Add(block, front + 4 * side, Pick(style.Drinks));
            Seat(room, block, front + 3 * side, district.Chair, side > 0);
            Add(block - 1, front + 5 * side, Pick(style.OfficeClutter));
            Finish(room);
        }

        var hall = x + 5;
        front = y - side * 4;
        var mess = Building(hall, front, -side, 10, 10, district.Canteen, style.OfficeDoor, district.KitchenSign);
        var table = Pick(style.Desks);
        for (var i = -8; i <= 4; i += 6)
        {
            for (var j = 0; j <= 2; j++)
            {
                var seat = hall + i + j;
                Place(mess, seat, front - 4 * side, table);
                Add(seat, front - 4 * side, j == 1 ? Pick(style.Drinks) : Pick(district.Dishes));
                Seat(mess, seat, front - 3 * side, district.Chair, side < 0);
                if (j != 1)
                    Seat(mess, seat, front - 5 * side, district.Chair, side > 0);
            }
        }
        var counter = Pick(style.Benches);
        for (var i = -7; i <= -2; i++)
        {
            Place(mess, hall + i, front - 7 * side, counter);
            Add(hall + i, front - 7 * side, Pick(district.Dishes));
        }
        Place(mess, hall - 9, front - 8 * side, district.Fridge);
        Place(mess, hall - 6, front - 9 * side, district.Sink);
        Place(mess, hall - 5, front - 9 * side, counter);
        Place(mess, hall - 4, front - 9 * side, counter);
        Place(mess, hall - 3, front - 9 * side, district.Microwave);
        Add(hall - 4, front - 9 * side, district.Rations);
        Place(mess, hall + 6, front - 8 * side, district.Locker);
        Place(mess, hall + 7, front - 8 * side, style.TrashCart);
        Add(hall + 7, front - 7 * side, style.Refuse[0]);
        Place(mess, hall + 9, front - 8 * side, Pick(style.Amenities));
        Place(mess, hall + 9, front - side, Pick(style.Plants));
        Finish(mess);
        ServiceYard(x - 12, y, -side);
        Fixtures.Add(At(x + 15, y + 2 * side), style.LightPost);
    }

    private void ServiceYard(int x, int y, int side)
    {
        Pave(x - 5, x + 5, y + Math.Min(side * 11, side * 2), y + Math.Max(side * 11, side * 2));
        for (var i = -4; i <= 4; i++)
            Fixtures.Add(At(x + i, y + 10 * side), style.Fence);
        Stage(x - 3, y + 6 * side, 1, side, true);
        Fixtures.Add(At(x + 3, y + 4 * side), style.TrashCart);
        Add(x + 3, y + 5 * side, Pick(style.Refuse));
        Fixtures.Add(At(x - 4, y + 2 * side), style.LightPost);
        Markings.Add((At(x, y + 3 * side), style.Loading, side > 0 ? Angle.Zero : Angle.FromDegrees(180)));
    }
}
