using Content.Shared._Mono.Expeditions;
using Robust.Shared.Prototypes;

namespace Content.Server._Mono.Expeditions;

internal sealed partial class WarehousePlan
{
    private void Plaza(FreightDistrictDunGen district, int[] columns, int[] rows)
    {
        var start = random.Next(16);
        for (var i = 0; i < 16; i++)
        {
            var block = (start + i) % 16;
            var x = block % 4;
            var y = block / 4;
            if (columns[x + 1] - columns[x] < 34 || rows[y + 1] - rows[y] < 28)
                continue;
            for (var corner = 0; corner < 4; corner++)
            {
                var cx = corner % 2 == 0 ? columns[x] + 17 : columns[x + 1] - 17;
                var cy = corner < 2 ? rows[y] + 14 : rows[y + 1] - 14;
                if (!ClearPlot(new Vector2i(cx, cy), 13, 10))
                    continue;

                Pave(cx - 13, cx + 13, cy - 10, cy + 10);
                Arcade(district, cx, cy);
                return;
            }
        }
    }

    private void Arcade(FreightDistrictDunGen district, int cx, int cy)
    {
        var room = Shell(cx - 12, cx + 12, cy - 9, cy + 9, district.Concourse, district.CommercialWall);
        Roofs.Add(room.Bounds);
        for (var i = -2; i <= 2; i++)
        {
            for (var j = -11; j <= 11; j++)
            {
                var border = Math.Abs(j) <= 2 ? Math.Abs(i) + Math.Abs(j) == 2 : Math.Abs(i) == 2;
                var tile = border ? district.Border : district.Concourse;
                Floors[At(cx + j, cy + i)] = tile;
                if (Math.Abs(j) is > 2 and <= 8)
                    Floors[At(cx + i, cy + j)] = tile;
            }
        }
        for (var side = -1; side <= 1; side += 2)
        {
            for (var offset = -1; offset <= 1; offset++)
            {
                Opening(room, cx + offset, cy + side * 9, 0, -side);
                Add(cx + offset, cy + side * 9, district.GlassDoor);
                Opening(room, cx + side * 12, cy + offset, -side, 0);
                Contents.Add((At(cx + side * 12, cy + offset), district.GlassDoor, Angle.FromDegrees(90)));
            }
        }

        var shop = random.Next(4);
        for (var dx = -1; dx <= 1; dx += 2)
        for (var dy = -1; dy <= 1; dy += 2)
        {
            int X(int x) => cx + x * dx;
            int Y(int y) => cy + y * dy;
            void Put(int x, int y, EntProtoId item, EntProtoId? prop = null)
            {
                Place(room, X(x), Y(y), item);
                if (prop is { } top)
                    Add(X(x), Y(y), top, top == style.Monitor && dy > 0);
            }

            var finish = shop switch
            {
                0 => district.Parquet,
                1 => district.Gym,
                2 => district.Lounge,
                _ => district.WorkPad,
            };
            for (var x = 4; x <= 11; x++)
            for (var y = 4; y <= 8; y++)
            {
                var tile = At(X(x), Y(y));
                Floors[tile] = shop switch
                {
                    0 when x >= 8 => district.ReadingRoom,
                    1 when x >= 8 && y <= 7 => district.Matting,
                    1 when y == 8 || x == 4 => district.Boards,
                    2 when y <= 5 => district.Parquet,
                    3 when x >= 9 => style.Aisle,
                    _ => finish,
                };
            }
            for (var x = 3; x <= 11; x++)
            {
                if (x is 5 or 6)
                    Add(X(x), Y(3), district.GlassDoor);
                else if (x is 8 or 9)
                    Window(X(x), Y(3));
                else
                    Put(x, 3, district.Partition);
            }
            for (var y = 4; y <= 8; y++)
            {
                if (y == 6)
                    Contents.Add((At(X(3), Y(y)), district.GlassDoor, Angle.FromDegrees(90)));
                else
                    Put(3, y, district.Partition);
            }
            Opening(room, X(10), Y(9), 0, -dy);
            Add(X(10), Y(9), shop == 3 ? style.WorkshopDoor : style.OfficeDoor);
            if (shop is 1 or 2)
            {
                Window(X(5), Y(9));
                Window(X(12), Y(6));
            }
            Add(X(7), Y(8), style.Lamp, dy < 0);
            Add(X(4), Y(2), style.Lamp, dy < 0);
            Add(X(10), Y(4), style.Lamp, dy > 0);
            var inward = Angle.FromDegrees(-90 * dx);
            Contents.Add((At(X(2), Y(7)), style.Lamp, inward));
            Contents.Add((At(X(11), Y(2)), style.Lamp, inward));
            Contents.Add((At(X(2), Y(5)), district.ParkBench, Angle.FromDegrees(-90 * dx)));
            Put(2, 2, dx == dy ? district.Vending : Pick(style.Plants));
            Put(10, 2, district.Bin);
            Add(X(8), Y(2), dx == dy ? district.BenchLeft : district.BenchRight, dy < 0);
            Add(X(9), Y(2), dx == dy ? district.BenchRight : district.BenchLeft, dy < 0);
            Add(X(7), Y(3), shop switch
            {
                0 => district.LibrarySign,
                1 or 2 => style.NoticeBoard,
                _ => style.WorkshopSign,
            });
            switch (shop)
            {
                case 0:
                    for (var x = 4; x <= 6; x++)
                    {
                        Put(x, 8, district.Bookshelf);
                        if (x == 4)
                            Put(x, 5, district.Bookshelf);
                    }
                    for (var y = 5; y <= 7; y++)
                        Put(11, y, district.Bookshelf);
                    Put(8, 6, Pick(style.Desks), district.Reading);
                    Put(9, 6, Pick(style.Desks), Pick(style.Stationery));
                    Seat(room, X(8), Y(7), district.Armchair, dy < 0);
                    Seat(room, X(9), Y(5), district.Armchair, dy > 0);
                    break;
                case 1:
                    Put(4, 4, district.Locker);
                    Put(4, 5, district.Locker);
                    Put(4, 8, district.Water);
                    Put(5, 6, district.WeightRack);
                    Put(6, 8, district.Counter, district.Towel);
                    Put(7, 5, district.WeightBench);
                    Put(9, 5, district.PunchingBag);
                    Put(11, 5, district.PunchingBag);
                    Put(8, 8, district.Counter, district.Gloves);
                    Seat(room, X(9), Y(8), district.ParkBench, dy < 0);
                    Put(11, 8, district.Locker);
                    break;
                case 2:
                    for (var x = 5; x <= 9; x += 4)
                    {
                        Put(x, 6, Pick(style.Desks), style.Monitor);
                        Put(x + 1, 6, Pick(style.Desks), Pick(style.Stationery));
                        Seat(room, X(x), Y(7), Pick(style.Chairs), dy < 0);
                        Put(x - 1, 8, Pick(style.Filing));
                    }
                    Put(11, 4, Pick(style.Plants));
                    Put(4, 4, Pick(style.Amenities));
                    break;
                default:
                    for (var y = 4; y <= 8; y++)
                    {
                        if (y != 6)
                            Put(8, y, district.Partition);
                        Put(11, y, Pick(style.Racks), Pick(style.Parts));
                    }
                    for (var x = 4; x <= 6; x++)
                        Put(x, 8, Pick(style.Benches), x == 5 ? style.Tools : Pick(style.Parts));
                    Put(4, 4, Pick(style.Cabinets));
                    Put(7, 4, Pick(style.Crates));
                    Put(9, 4, style.Machine);
                    Put(9, 5, Pick(style.Tires));
                    break;
            }
            shop = (shop + 1) % 4;
        }
    }
}
