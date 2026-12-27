using Content.Shared._Mono.Expeditions;
using Content.Shared.Procedural;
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

    private enum PlazaTenant : byte
    {
        Bookshop,
        Gym,
        Office,
        Workshop,
    }

    private void Arcade(FreightDistrictDunGen district, int cx, int cy)
    {
        var room = Shell(cx - 12, cx + 12, cy - 9, cy + 9, district.Concourse, PickWall(district.CommercialWalls));
        Cover(room.Bounds, DistrictPlace.Plaza);
        for (var x = -13; x <= 13; x++)
        for (var y = -10; y <= 10; y++)
        {
            var ax = Math.Abs(x);
            var ay = Math.Abs(y);
            if (ax == 13 || ay == 10)
                Floors[At(cx + x, cy + y)] = style.Hardstand;
            else if (ax <= 2 && ay <= 2)
            {
                Floors[At(cx + x, cy + y)] = (ax + ay) switch
                {
                    < 2 => district.Market,
                    2 => district.Border,
                    _ => district.Concourse,
                };
            }
            else if (Math.Min(ax, ay) == 2)
                Floors[At(cx + x, cy + y)] = district.Border;
        }

        for (var side = -1; side <= 1; side += 2)
        {
            var facing = side > 0 ? Angle.FromDegrees(180) : Angle.Zero;
            for (var i = -10; i <= 10; i++)
            {
                if (Math.Abs(i) < 3)
                    continue;
                Markings.Add((At(cx + i, cy + side), district.GalleryLine, facing));
                if (Math.Abs(i) <= 7)
                    Markings.Add((At(cx + side, cy + i), district.GalleryLine, facing - Angle.FromDegrees(90)));
            }
            for (var offset = -1; offset <= 1; offset++)
            {
                Opening(room, cx + offset, cy + side * 9, 0, -side);
                Add(cx + offset, cy + side * 9, district.GlassDoor);
                Opening(room, cx + side * 12, cy + offset, -side, 0);
                Contents.Add((At(cx + side * 12, cy + offset), district.GlassDoor, Angle.FromDegrees(90)));
            }
        }

        Span<PlazaTenant> shops = [PlazaTenant.Bookshop, PlazaTenant.Gym, PlazaTenant.Office, PlazaTenant.Workshop];
        random.Shuffle(shops);
        var gallerySide = random.Next(2) == 0 ? -1 : 1;
        var splitGalleries = random.Next(2) == 0;
        var shop = 0;
        for (var dx = -1; dx <= 1; dx += 2)
        for (var dy = -1; dy <= 1; dy += 2)
        {
            var loggia = dx == gallerySide * (splitGalleries ? dy : 1);
            ArcadeShop(district, room, cx, cy, dx, dy, shops[shop++], loggia);
        }
    }

    private void ArcadeShop(FreightDistrictDunGen district, DungeonRoom room, int cx, int cy, int dx, int dy,
        PlazaTenant shop, bool loggia)
    {
        var flank = loggia ? 11 : 12;
        var edge = flank - 1;
        var workshop = shop == PlazaTenant.Workshop;
        var cutCorner = shop is PlazaTenant.Bookshop or PlazaTenant.Gym;
        var outerEntry = shop is PlazaTenant.Gym or PlazaTenant.Workshop;
        var entry = outerEntry ? 9 : 5;
        var display = outerEntry ? 5 : 9;
        var sideDoor = outerEntry ? 6 : 7;
        int X(int x) => cx + x * dx;
        int Y(int y) => cy + y * dy;
        Vector2i Tile(int x, int y) => At(X(x), Y(y));

        void Put(int x, int y, EntProtoId item, EntProtoId? prop = null, bool turn = false)
        {
            Place(room, X(x), Y(y), item);
            if (prop is { } top)
                Add(X(x), Y(y), top, turn);
        }

        void Sit(int x, int y, EntProtoId item, int faceX = 0, int faceY = -1)
        {
            var tile = Tile(x, y);
            Reserve(room, tile);
            Dungeon.CorridorExteriorTiles.Add(tile);
            Contents.Add((tile, item, Angle.FromDegrees(faceX != 0 ? 90 * faceX * dx : faceY * dy > 0 ? 180 : 0)));
        }

        void Pane(int x, int y)
        {
            Reserve(room, Tile(x, y));
            Window(X(x), Y(y));
        }

        for (var x = 4; x <= edge; x++)
        for (var y = 4; y <= 8; y++)
        {
            Floors[Tile(x, y)] = shop switch
            {
                PlazaTenant.Bookshop when x is >= 7 and <= 9 && y <= 6 => district.ReadingRoom,
                PlazaTenant.Bookshop => district.Parquet,
                PlazaTenant.Gym when y >= 7 && x <= 9 => district.Boards,
                PlazaTenant.Gym when x is >= 5 and <= 8 && y <= 5 => district.Matting,
                PlazaTenant.Gym => district.Gym,
                PlazaTenant.Office when x >= 8 && y <= 6 => district.Lounge,
                PlazaTenant.Office when x is (8 or 9) && y == 8 => district.Lounge,
                PlazaTenant.Office when x <= 7 && y <= 5 => district.Reception,
                PlazaTenant.Office when x <= 6 && y >= 7 => district.Study,
                PlazaTenant.Office => district.Parquet,
                PlazaTenant.Workshop when x >= 9 => style.Aisle,
                _ => district.WorkPad,
            };
        }

        if (cutCorner)
        {
            Floors[Tile(3, 3)] = district.Border;
            Put(3, 3, Pick(style.Plants));
            Pane(4, 4);
        }
        if (workshop && !loggia)
            Put(11, 4, _roomWall);

        for (var x = cutCorner ? 4 : 3; x <= 11; x++)
        {
            if (x == entry || x == entry + 1)
            {
                Floors[Tile(x, 2)] = district.Concourse;
                if (workshop)
                    Floors[Tile(x, 3)] = district.WorkPad;
                var door = workshop ? 4 : 3;
                Floors[Tile(x, door)] = district.Border;
                Add(X(x), Y(door), district.GlassDoor);
            }
            else if (x == display || x == display + 1 || !outerEntry && x == 8)
                Pane(x, 3);
            else
                Put(x, 3, _roomWall);
        }

        var sideAngle = Angle.FromDegrees(90);
        for (var y = 4; y <= 8; y++)
        {
            if (y == sideDoor)
            {
                Floors[Tile(2, y)] = district.Concourse;
                Floors[Tile(3, y)] = district.Border;
                Contents.Add((Tile(3, y), district.GlassDoor, sideAngle));
            }
            else if (cutCorner && y <= 5 || shop == PlazaTenant.Office && y is (5 or 6))
                Pane(3, y);
            else
                Put(3, y, _roomWall);
        }

        var rearDoor = workshop ? style.WorkshopDoor : style.OfficeDoor;
        Opening(room, X(10), Y(9), 0, -dy);
        Floors[Tile(10, 9)] = workshop ? style.Plate : district.Border;
        Add(X(10), Y(9), rearDoor);
        if (workshop)
            Markings.Add((Tile(10, 10), style.Stripe, dy > 0 ? Angle.Zero : Angle.FromDegrees(180)));
        else if (shop is PlazaTenant.Gym or PlazaTenant.Office)
            Pane(shop == PlazaTenant.Gym ? 9 : 8, 9);

        if (loggia)
        {
            for (var y = 3; y <= 8; y++)
            {
                var tile = Tile(12, y);
                Fixtures.Remove(tile);
                room.Exterior.Remove(tile);
                Floors[tile] = district.Concourse;
            }

            for (var y = 4; y <= 8; y++)
            {
                if (y == 5)
                    Pane(flank, y);
                else if (y == 6)
                {
                    Floors[Tile(flank, y)] = district.Border;
                    Contents.Add((Tile(flank, y), workshop ? rearDoor : district.GlassDoor, sideAngle));
                }
                else
                    Put(flank, y, _roomWall);
            }

            Put(12, 8, district.Bin);
            Contents.Add((Tile(12, 7), style.Lamp, Angle.FromDegrees(90 * dx)));
        }
        else if (shop is PlazaTenant.Gym or PlazaTenant.Office)
            Pane(flank, 6);

        var light = outerEntry ? style.Lamp : district.WarmLamp;
        Add(X(4), Y(2), light, dy < 0);
        if (workshop)
            Contents.Add((Tile(7, 7), light, Angle.FromDegrees(-90 * dx)));
        else
            Add(X(7), Y(8), light, dy < 0);
        Contents.Add((Tile(2, 8), style.Lamp, Angle.FromDegrees(-90 * dx)));
        if (outerEntry)
        {
            Floors[Tile(7, 2)] = district.Market;
            Floors[Tile(8, 2)] = district.Market;
            Put(7, 2, district.Bin);
            Put(8, 2, district.Vending);
            if (workshop)
                Sit(2, 5, district.ParkBench, -1, 0);
            else
                Put(2, 4, district.Water);
        }
        else
        {
            Floors[Tile(9, 2)] = district.Market;
            Floors[Tile(10, 2)] = district.Market;
            Sit(9, 2, dx == dy ? district.BenchLeft : district.BenchRight);
            Sit(10, 2, dx == dy ? district.BenchRight : district.BenchLeft);
            if (shop == PlazaTenant.Office)
            {
                for (var y = 4; y <= 6; y++)
                    Floors[Tile(2, y)] = district.Market;
                Put(2, 4, Pick(style.Plants));
                Sit(2, 5, style.FoldingChair, -1, 0);
                Put(2, 6, style.EndTable);
            }
        }

        Add(X(7), Y(3), shop switch
        {
            PlazaTenant.Bookshop => district.LibrarySign,
            PlazaTenant.Office => district.ReceptionSign,
            PlazaTenant.Workshop => style.WorkshopSign,
            _ => style.NoticeBoard,
        });

        switch (shop)
        {
            case PlazaTenant.Bookshop:
                for (var x = 4; x <= 6; x++)
                    Put(x, 8, district.Bookshelf);
                Put(6, 5, district.Bookshelf);
                Put(6, 6, district.Bookshelf);
                Put(8, 8, district.Bookshelf);
                if (loggia)
                    Put(9, 8, district.Bookshelf);
                else
                    Put(edge, 7, district.Bookshelf);
                Put(8, 5, district.ParlorTable, district.Reading);
                Sit(7, 5, district.Armchair, 1, 0);
                Sit(9, 5, district.Armchair, -1, 0);
                Put(4, 5, Pick(style.Desks), Pick(style.Stationery));
                break;
            case PlazaTenant.Gym:
                Put(8, 8, district.Locker);
                Put(4, 8, district.Locker);
                Put(9, 8, district.Locker);
                Put(8, 4, district.WeightRack);
                Put(5, 8, district.Counter, district.Towel);
                Put(6, 8, district.Counter, district.Gloves);
                Put(8, 5, district.WeightBench);
                Put(5, 5, district.PunchingBag);
                Put(7, 4, district.PunchingBag);
                Sit(9, 7, district.ParkBench, -1, 0);
                break;
            case PlazaTenant.Office:
                Put(7, 5, Pick(style.Desks), style.Monitor, dy > 0);
                Put(6, 5, Pick(style.Desks), Pick(style.Stationery));
                Sit(7, 6, Pick(style.Chairs));
                Sit(8, 8, dy == dx ? style.SofaLeft : style.SofaRight);
                Sit(9, 8, dy == dx ? style.SofaRight : style.SofaLeft);
                Put(5, 8, Pick(style.Desks), style.Monitor, dy < 0);
                Put(6, 8, Pick(style.Desks), Pick(style.Stationery));
                Sit(5, 7, Pick(style.Chairs), faceY: 1);
                Put(4, 5, Pick(style.Filing));
                Put(7, 4, Pick(style.Filing));
                Put(edge, 4, Pick(style.Plants));
                Put(4, 4, district.CoatRack);
                Sit(8, 4, district.Armchair, faceY: 1);
                Put(9, 4, style.EndTable, district.Paper);
                Sit(9, 6, district.Armchair);
                break;
            case PlazaTenant.Workshop:
                for (var y = 4; y <= 8; y++)
                {
                    if (y == 6)
                        continue;
                    if (y == 5)
                        Pane(8, y);
                    else
                        Put(8, y, _roomWall);
                    if (loggia && y == 5)
                        Put(7, 8, Pick(style.Racks), Pick(style.Parts));
                    else if (y != 4)
                        Put(loggia ? 9 : edge, y, Pick(style.Racks), Pick(style.Parts));
                }

                Put(5, 4, Pick(style.Racks), Pick(style.Parts));
                Put(6, 6, Pick(style.Racks), Pick(style.Parts));
                for (var x = 4; x <= 6; x++)
                    Put(x, 8, Pick(style.Benches), x == 5 ? style.Tools : Pick(style.Parts));
                Put(4, 4, Pick(style.Tires));
                Put(7, 4, Pick(style.Cabinets));
                Put(5, 6, style.Machine);
                Put(7, 5, Pick(style.Crates));
                break;
        }
    }
}
