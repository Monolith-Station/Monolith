using Content.Shared._Mono.Expeditions;
using Content.Shared.Maps;
using Content.Shared.Procedural;
using Robust.Shared.Prototypes;

namespace Content.Server._Mono.Expeditions;

internal sealed partial class WarehousePlan
{
    private void LooseFiles(Vector2i tile)
    {
        var scraps = style.OfficeClutter;
        var index = Math.Abs(tile.X - tile.Y) % scraps.Count;
        Add(tile.X, tile.Y, scraps[index]);
    }

    private bool FacesStreet(Vector2i center, Vector2i side, int width)
    {
        return Floors.GetValueOrDefault(origin + center + side * (width + 4)) == style.Road;
    }

    private bool CornerShop(Vector2i center, Vector2i along, int width)
    {
        return FacesStreet(center, along, width) || FacesStreet(center, -along, width);
    }

    private void FurnishInterior(FreightDistrictDunGen district, DungeonRoom room, Vector2i center, Vector2i side,
        Vector2i back, int width, int depth, Tenant tenant)
    {
        var edge = width - 1;
        var front = 1 - depth;
        var rear = depth - 1;
        var alternate = ((center.X ^ center.Y) & 4) != 0;
        Vector2i Lot(int x, int y) => center + side * x + back * y;
        Angle Facing(Vector2i dir) => Angle.FromDegrees(dir.X != 0 ? 90 * dir.X : dir.Y > 0 ? 180 : 0);

        void Lay(int left, int bottom, int right, int top, ProtoId<ContentTileDefinition> finish)
        {
            for (var x = left; x <= right; x++)
            for (var y = bottom; y <= top; y++)
                Floors[origin + Lot(x, y)] = finish;
        }

        void Put(int x, int y, EntProtoId item, EntProtoId? top = null)
        {
            var tile = Lot(x, y);
            Place(room, tile.X, tile.Y, item);
            if (item == district.Nightstand)
                Stores?.Drawers.Add(origin + tile);
            if (top is { } prop)
                Contents.Add((origin + tile, prop, prop == style.Monitor ? Facing(back) : Angle.Zero));
        }

        void Face(int x, int y, EntProtoId item, Vector2i direction)
        {
            var tile = origin + Lot(x, y);
            Reserve(room, tile);
            Dungeon.CorridorExteriorTiles.Add(tile);
            Contents.Add((tile, item, Facing(direction)));
        }

        void TwoTop(int x, int y, EntProtoId table, EntProtoId top, EntProtoId chair)
        {
            Put(x, y, table, top);
            Face(x - 1, y, chair, side);
            Face(x + 1, y, chair, -side);
        }

        if (tenant is Tenant.Flat or Tenant.Studio)
        {
            var studio = tenant == Tenant.Studio;
            var large = edge >= 5 && rear >= 3;
            var corner = edge >= 4 && rear >= 3;
            var run = large ? 3 : 2;
            var mug = Pick(style.Drinks);
            var plate = Pick(district.Dishes);
            var plant = Pick(style.Plants);
            var desk = edge >= 4 ? Pick(style.Desks) : style.EndTable;
            var easyChair = edge >= 4 && random.Next(2) == 0 ? district.LoungeChair : district.Armchair;
            var crosswise = large && random.Next(2) == 0;
            var rug = large && random.Next(2) == 0 ? district.ReadingRoom : studio ? district.Study : district.Lounge;
            Contents.Add((origin + Lot(-2, front), style.Mat, Facing(back)));
            if (large && edge >= 6)
                Put(1, front, Pick(style.Plants));
            if (large && edge >= 7)
                Put(studio ? -edge : edge, studio ? front : rear, Pick(style.Plants));

            var sign = studio ? -1 : 1;
            var wall = front * sign;
            var end = edge * sign;
            if (studio)
                Lay(-edge, rear - (corner ? 2 : 1), run - edge, rear, district.Kitchen);
            else
                Lay(edge - run, front, edge, front + (corner ? 2 : 1), district.Kitchen);
            if (corner)
            {
                var cupboard = end - (run + 1) * sign;
                Put(cupboard, wall, district.Pantry);
                Stores?.Pantries.Add(origin + Lot(cupboard, wall));
                Put(end, wall, district.Counter, district.Microwave);
                _serviceAisles.Add((origin + Lot(end, wall), origin + Lot(end, wall + sign)));
                Put(end, wall + 2 * sign, district.Fridge);
                Put(end - sign, wall, district.Counter, plate);
                Put(end - 2 * sign, wall, district.Counter);
                if (large)
                    Put(end - 3 * sign, wall, district.Counter, district.Coffee);
            }
            else
            {
                Put(end, wall, district.Fridge);
                Put(end - sign, wall, district.Counter, edge == 3 ? plate : district.Microwave);
                Put(end - 2 * sign, wall, district.Counter, edge == 3 ? district.Microwave : plate);
            }

            if (studio)
            {
                var alcove = corner && !CornerShop(center, side, width);
                var studyNook = edge >= 6 && rear >= 3;
                if (!alcove)
                    Lay(edge - (large ? 2 : 1), 0, edge, rear - 1, rug);
                if (studyNook)
                    Lay(2, front, 4, front + 1, district.Study);

                if (edge >= 4 || rear >= 3)
                    Put(edge == 4 ? -edge : -3, front, district.CoatRack);
                Put(edge, front, plant);
                Put(2, front, desk, district.Reading);
                if (rear >= 3 || edge >= 4 && alternate)
                    Face(studyNook ? 3 : 2, front + 1, easyChair, -back);
                else
                    Face(1, front, easyChair, side);
                if (edge >= 4)
                {
                    Put(3, front, desk, large ? Pick(district.Dishes) : (EntProtoId?) null);
                    Put(edge, rear, district.LinenHamper);
                }
                if (corner)
                    Put(edge, -1, district.Dresser);
                if (alcove)
                {
                    var tableX = large ? (rear == 3 ? 3 : 2) - edge : -1;
                    var tableY = large ? rear - 3 : 0;
                    if (large)
                    {
                        var jamb = edge == 5 ? 3 : 4;
                        Lay(-edge, tableY - 1, tableX + 1, tableY, district.Booth);
                        Lay(-edge, front + 2, 1 - edge, front + 2, district.ReadingRoom);
                        if (!studyNook)
                            Lay(2, front, 4, front + 2, district.Study);
                        Lay(1, 0, jamb - 1, rear, district.Parquet);
                        Lay(jamb + 1, 1, edge, rear, rug);
                        for (var x = jamb; x <= edge; x++)
                            Put(x, 0, _roomWall);
                        for (var y = 1; y < rear; y++)
                        {
                            if (y != 2)
                                Put(jamb, y, _roomWall);
                        }
                        var door = Lot(jamb, 2);
                        Passage(room, door.X, door.Y, style.OfficeDoor, side.X != 0);

                        Put(edge == 5 ? jamb + 1 : jamb, rear, _roomWall);
                        Put(edge, 1, district.SingleBed);
                        Put(jamb + 1, 1, district.Nightstand);
                        if (edge == 5)
                            Put(jamb - 1, 1, district.Bookshelf);
                        else
                        {
                            Put(jamb + 1, rear, district.Bookshelf);
                            Put(jamb - 1, 1, district.CoatRack);
                        }
                        Face(-edge, front + 2, district.Armchair, side);
                        Put(1 - edge, front + 2, style.EndTable);
                        LooseFiles(Lot(4, front + 2));
                    }
                    else
                    {
                        Lay(-2, -1, 0, 0, district.Booth);
                        Lay(edge - 2, 1, edge, rear, rug);
                        Put(edge - 1, 0, _roomWall);
                        Put(edge, 0, _roomWall);
                        Put(edge, 1, district.SingleBed);
                        Put(edge, rear - 1, district.Nightstand);
                    }

                    if (crosswise)
                        TwoTop(tableX, tableY, district.ParlorTable, mug, district.Chair);
                    else
                    {
                        Put(tableX, tableY, district.ParlorTable, mug);
                        Face(tableX - 1, tableY, district.Chair, side);
                        if (large)
                            Face(tableX, tableY - 1, district.Chair, back);
                    }
                    return;
                }

                if (large)
                {
                    Put(edge - 1, -1, district.Bookshelf);
                    Put(edge - 1, 1, district.SingleBed);
                    if (crosswise)
                        TwoTop(1 - edge, -1, district.ParlorTable, mug, district.Chair);
                    else
                    {
                        Put(-edge, -1, district.ParlorTable, mug);
                        Face(1 - edge, -1, district.Chair, -side);
                        Face(-edge, 0, district.Chair, -back);
                    }
                }
                else
                {
                    Put(edge, 0, district.SingleBed);
                    Put(-edge, 0, district.ParlorTable, mug);
                    Face(-edge, -1, district.Chair, back);
                    if (edge >= 4 && !corner)
                        Face(1 - edge, 0, district.Chair, -side);
                }
                Put(edge, 1, district.Nightstand);

                if (studyNook)
                {
                    Lay(-1, 0, 1, 2, district.Lounge);
                    Put(1, 0, _roomWall);
                    Put(1, 1, _roomWall);
                    Put(0, 1, style.EndTable);
                    Face(0, 0, district.Armchair, back);
                    Face(0, 2, district.Chair, -back);
                    LooseFiles(Lot(-1, 0));
                    var papers = Lot(-1, -1);
                    Add(papers.X, papers.Y, district.Paper);

                    var bedroomReturn = edge - 2;
                    Put(bedroomReturn, 1, _roomWall);
                    Put(bedroomReturn, 2, _roomWall);
                    Put(bedroomReturn - 1, 2, _roomWall);
                }
                return;
            }

            if (rear == 2 && edge >= 6)
            {
                Lay(-edge, 1, -4, rear, rug);
                for (var x = -edge; x < -4; x++)
                    Put(x, 0, _roomWall);
                Put(-3, 0, _roomWall);
                Put(-3, 1, _roomWall);
                Put(-3, rear, _roomWall);
                var bedroom = Lot(-4, 0);
                Passage(room, bedroom.X, bedroom.Y, style.OfficeDoor, back.X != 0);
                Face(-edge, rear, district.Bunk, -back);
                Put(1 - edge, rear, district.Nightstand);
                Put(-4, rear, district.CoatRack);

                Put(-edge, front, plant);
                Put(-3, front, district.CoatRack);
                Lay(-1, 1, 0, rear, district.Study);
                Put(-1, rear, desk, district.Reading);
                Face(-1, 1, easyChair, back);
                Put(0, rear, style.EndTable);

                Lay(edge - 2, 0, edge, 0, district.Kitchen);
                TwoTop(edge - 1, 0, district.ParlorTable, mug, district.Chair);
                Lay(edge - 2, 1, edge - 1, rear, district.Lounge);
                Put(edge - 2, rear, style.EndTable);
                Face(edge - 1, rear, district.Armchair, -side);
                return;
            }

            if (corner && !CornerShop(center, side, width))
            {
                Lay(-edge, 1, -2, rear, rug);
                Lay(-edge, 1, -2, 1, district.Kitchen);
                for (var x = -edge; x <= -1; x++)
                    Put(x, 0, _roomWall);
                for (var y = 2; y <= rear; y++)
                    Put(-1, y, _roomWall);
                var door = Lot(-1, 1);
                Passage(room, door.X, door.Y, style.OfficeDoor, side.X != 0);

                Face(-edge, rear, district.Bunk, -back);
                Put(1 - edge, rear, district.Nightstand);
                Put(-edge, 1, district.Dresser);
                Put(-edge, front, plant);
                Put(-3, front, district.CoatRack);
                Lay(-4, -1, -2, -1, district.Study);
                Lay(edge - 3, 0, edge, 1, district.Booth);
                if (large)
                {
                    Put(1 - edge, 1, district.LinenHamper);
                    Face(2 - edge, rear, district.Stool, -back);
                    Put(0, rear, district.Bookshelf);
                    TwoTop(-3, -1, desk, district.Reading, easyChair);
                    Lay(0, -1, 1, 0, district.Lounge);
                    Put(0, 0, style.EndTable);
                    Face(0, -1, district.Armchair, back);
                    if (crosswise)
                    {
                        Put(edge - 2, 1, district.ParlorTable, mug);
                        Face(edge - 2, 0, district.Chair, back);
                        Face(edge - 1, 0, district.Chair, back);
                        Put(edge - 1, 1, district.ParlorTable, Pick(district.Dishes));
                        Face(edge - 2, 2, district.Chair, -back);
                    }
                    else
                    {
                        Put(edge - 1, 0, district.ParlorTable, mug);
                        Face(edge - 2, 0, district.Chair, side);
                        Face(edge, 0, district.Chair, -side);
                        Put(edge - 1, 1, district.ParlorTable, Pick(district.Dishes));
                        Face(edge - 2, 1, district.Chair, side);
                    }
                }
                else
                {
                    Put(-3, -1, desk, district.Reading);
                    Face(alternate ? -2 : -4, -1, easyChair, alternate ? -side : side);
                    TwoTop(edge - 1, 0, district.ParlorTable, mug, district.Chair);
                }
                return;
            }

            Lay(-edge, 1, -1, rear, rug);
            var divider = edge >= 5 ? -3 : -2;
            for (var x = -edge; x <= divider; x++)
                Put(x, 0, _roomWall);
            Face(-edge, rear, district.Bunk, -back);
            Put(1 - edge, rear, district.Nightstand);
            Put(-edge, front, plant);
            if (edge >= 4)
                Put(-3, front, district.CoatRack);
            if (corner)
                Put(-edge, 1, district.Dresser);
            if (large)
            {
                Put(1 - edge, 1, district.LinenHamper);
                Put(-1, rear, district.Bookshelf);
                TwoTop(1 - edge, -1, desk, district.Reading, easyChair);
                Put(edge - 2, 0, district.ParlorTable, mug);
                Face(edge - 3, 0, district.Chair, side);
                Face(edge - 1, 1, district.Chair, crosswise ? -back : -side);
                if (crosswise)
                {
                    Put(edge - 1, 0, district.ParlorTable, Pick(district.Dishes));
                    Face(edge, 0, district.Chair, -side);
                }
                else
                {
                    Put(edge - 2, 1, district.ParlorTable, Pick(district.Dishes));
                    Face(edge - 1, 0, district.Chair, -side);
                }
            }
            else
            {
                Put(-1, rear, desk, district.Reading);
                if (rear >= 3 && alternate)
                    Face(-1, rear - 1, easyChair, back);
                else
                    Face(0, rear, easyChair, -side);
                TwoTop(edge - 1, 0, district.ParlorTable, mug, district.Chair);
            }
            return;
        }

        if (tenant == Tenant.Bookshop)
        {
            var till = front + 2;
            var longTable = edge >= 4 && rear >= 3;
            var stockroom = longTable && !CornerShop(center, side, width);
            var browse = stockroom && edge >= 5;
            var compact = !longTable && edge <= 5 && (edge >= 4 || rear >= 3) && !CornerShop(center, side, width);
            var plant = Pick(style.Plants);
            Lay(-edge, front, edge, rear, district.Boards);
            for (var x = -edge; x <= (stockroom ? -1 : 0); x++)
            {
                if (compact && x == -edge)
                    Put(-1, rear - 2, district.Bookshelf);
                else if (x != -2 && (rear > 2 || x != 1 - edge))
                    Put(x, rear, district.Bookshelf);
            }
            if (stockroom)
            {
                var archive = rear - 2;
                Lay(-edge, archive, 0, rear, district.Study);
                for (var x = -edge; x <= 0; x++)
                {
                    if (x == -2)
                    {
                        var door = Lot(x, archive);
                        Passage(room, door.X, door.Y, style.OfficeDoor, back.X != 0);
                    }
                    else
                        Put(x, archive, _roomWall);
                }
                var doorToAisle = Lot(0, rear - 1);
                Passage(room, doorToAisle.X, doorToAisle.Y, district.GlassDoor, side.X != 0);
                Put(0, rear, _roomWall);
                if (browse)
                {
                    Lay(-edge, till, 3 - edge, till + 1, district.Border);
                    Lay(1, till, 1, rear - 1, district.Parquet);
                    Lay(2, rear - 1, edge - 1, rear - 1, district.Parquet);
                    Lay(edge - 1, archive, edge - 1, rear - 2, district.Parquet);
                    Lay(2, archive - 2, edge - 2, archive, district.Booth);

                    Put(2 - edge, till, style.EndTable);
                    Put(3 - edge, till, district.Bookshelf);
                    Put(-1, till, district.Bookshelf);
                    Put(0, till, district.Bookshelf);
                    Put(-2, rear, district.Bookshelf);
                    if (rear == 4)
                        Put(0, till + 1, district.DisplayShelf);
                    for (var x = 1 - edge; x < -3; x++)
                        Put(x, front, district.DisplayShelf);
                    if (rear > 3)
                        Put(edge, archive - 1, district.DisplayShelf);
                    Put(2, archive - 1, district.DisplayShelf);
                    for (var x = 2; x <= edge - 2; x++)
                        Put(x, archive, district.DisplayShelf);
                    if (edge == 5 && rear == 3)
                    {
                        Put(2, archive - 2, style.EndTable);
                        Face(3, archive - 2, district.Chair, -side);
                    }
                    else
                    {
                        Put(2, archive - 2, district.DisplayShelf);
                        Put(3, archive - 1, style.EndTable);
                        Face(3, archive - 2, district.Chair, back);
                    }

                    var returns = Lot(2 - edge, till + 1);
                    Add(returns.X, returns.Y, district.Paper);
                    var clubPapers = Lot(edge == 5 ? 1 : 4, archive - 1);
                    Add(clubPapers.X, clubPapers.Y, district.Paper);
                }
                else
                {
                    Put(-1, archive - 2, district.Bookshelf);
                    Put(0, archive - 2, district.Bookshelf);
                    Put(0, archive - 1, district.Bookshelf);
                    Put(1, archive - 2, district.DisplayShelf);
                    Put(1, archive - 1, district.DisplayShelf);
                }
                var slips = Lot(-3, archive + 1);
                Add(slips.X, slips.Y, district.Paper);
                LooseFiles(Lot(-edge, archive + 1));
                LooseFiles(Lot(-1, archive - 1));
                LooseFiles(Lot(-1, archive - 3));
                LooseFiles(Lot(edge - 1, till + 2));
            }
            else if (longTable)
            {
                for (var x = -2; x <= (edge >= 5 ? 0 : -1); x++)
                    Put(x, rear - 3, district.Bookshelf);
            }
            if (!longTable || edge >= 5)
            {
                var displayEdge = compact && edge >= 4 ? 3 : edge;
                for (var y = 0; y < rear - 1; y++)
                    Put(displayEdge, longTable ? y + 2 : y, district.Bookshelf);
            }

            if (!browse)
                Put(edge == 4 ? edge : 3, rear - 1, district.DisplayShelf);
            var lastShelf = longTable && edge >= 5 ? edge - 2 : edge;
            for (var x = 4; x <= lastShelf; x++)
                Put(x, rear, district.DisplayShelf);

            Put(-edge, till, district.Counter, style.Monitor);
            Put(1 - edge, till, district.Counter, Pick(style.Stationery));
            Face(-edge, till + 1, district.Stool, -back);
            if (longTable)
            {
                Lay(edge - (browse ? 1 : 2), front + 1, edge, stockroom ? till + 2 : till + 1, district.ReadingRoom);
                Put(edge, front, plant);
                Put(edge, till, district.ParlorTable, district.Reading);
                Put(edge, till + 1, district.ParlorTable);
                Face(edge - 1, till, district.Armchair, side);
                if (stockroom)
                    Face(edge, till + 2, district.Armchair, -back);
                else
                    Face(edge - 1, till + 1, district.Armchair, side);
                Put(-edge, front, district.CoatRack);
            }
            else
            {
                Lay(1, front, 3, compact ? rear - 2 : front + 1, district.ReadingRoom);
                if (compact)
                    Lay(-edge, till, 1 - edge, rear, district.Study);
                Put(-edge, front, plant);
                TwoTop(2, front, district.ParlorTable, district.Reading, district.Armchair);
                if (edge >= 5)
                {
                    Put(edge - 1, front, district.Bookshelf);
                    Put(edge, front, district.Bookshelf);
                }
            }
            return;
        }

        var order = Pick(district.Dishes);
        var setting = Pick(district.Dishes);
        var wood = Pick(style.Desks);
        var drink = Pick(style.Drinks);
        var greenery = Pick(style.Plants);
        if (edge >= 7)
            Put(-3, front, random.Next(2) == 0 ? district.CoatRack : district.Water);

        if (tenant == Tenant.Cafe)
        {
            var sheltered = edge >= 5 && rear >= 3 && !CornerShop(center, side, width);
            Lay(-edge, 0, -1, rear, district.Kitchen);
            if (sheltered)
            {
                Lay(-edge, -1, -1, -1, district.Border);
                Put(-1, 1, _roomWall);
            }
            Put(-edge, rear, district.Fridge);
            for (var x = 1 - edge; x <= -2; x++)
                Put(x, rear, district.Counter, x == 1 - edge ? district.Groceries : (EntProtoId?) null);
            Put(-1, rear, district.Counter, setting);
            Put(0, rear, district.Pantry);
            Put(-edge, 0, district.Counter, order);
            for (var x = 1 - edge; x < -2; x++)
                Put(x, 0, district.Counter, edge >= 5 && x == -3 ? Pick(district.Dishes) : (EntProtoId?) null);
            Put(-2, 0, district.Counter, district.Coffee);
            if (rear >= 3)
                Put(-2, 1, district.Counter, Pick(district.Dishes));

            var teal = edge >= 5 && random.Next(2) == 0;
            var windowSeat = teal ? district.Armchair : district.LoungeChair;
            var lounge = teal ? district.LoungeChair : district.Armchair;
            var patio = edge >= 4 && rear >= 3 && alternate;
            if (rear >= 4)
            {
                var row = patio ? front + 2 : front + 1;
                Put(1, row, wood, drink);
                Put(2, row, wood, Pick(style.Drinks));
                Face(1, row + 1, windowSeat, -back);
                Face(2, row + 1, windowSeat, -back);
                if (patio)
                    Face(3, row, windowSeat, -side);
                else
                    Face(random.Next(1, 3), front, windowSeat, back);
            }
            else
                TwoTop(2, patio ? front + 2 : front, wood, drink, windowSeat);

            if (edge == 3)
            {
                Lay(1, front, edge, rear - 2, district.Study);
                TwoTop(2, rear - 2, district.ParlorTable, district.Coffee, lounge);
            }
            else if (sheltered)
            {
                Lay(edge - 2, rear - 2, edge, rear, district.ReadingRoom);
                Put(edge, rear - 3, _roomWall);
                if (edge == 5 || rear >= 4)
                    Put(edge - 1, rear - 3, _roomWall);
                Put(edge - 1, rear - 1, district.ParlorTable, district.Coffee);
                Face(edge - 1, rear, lounge, -back);
                Face(edge - 2, rear - 1, lounge, side);
            }
            else
            {
                Lay(edge - 1, rear - 2, edge, rear, district.ReadingRoom);
                Put(edge, rear - 1, district.ParlorTable, district.Coffee);
                Face(edge, rear, lounge, -back);
                Face(edge, rear - 2, lounge, back);
            }
            if (rear == 2)
                Put(-edge, front, greenery);
            else
            {
                var table = Pick(style.Desks);
                var cup = Pick(style.Drinks);
                if (edge >= 5)
                    TwoTop(1 - edge, front, table, cup, district.Chair);
                else if (edge == 4)
                {
                    Put(-edge, front, table, cup);
                    Face(1 - edge, front, district.Chair, -side);
                }
                else
                {
                    Put(-edge, front + 1, table, cup);
                    Face(-edge, front, district.Chair, back);
                }
                if (patio)
                    Put(-edge, -1, greenery);
                else
                    Put(edge, edge == 3 ? 0 : front, greenery);
            }
            if (edge >= 6)
            {
                Put(sheltered ? edge : edge - 2, rear, Pick(style.Plants));
                if (rear >= 3)
                {
                    Put(edge - 2, -1, Pick(style.Desks), Pick(district.Dishes));
                    Face(edge - 2, -2, district.Chair, back);
                    Face(edge - 2, 0, district.Chair, -back);
                }
            }
            return;
        }

        var bar = -edge + (edge >= 5 ? 3 : 2);
        var start = edge >= 5 ? front + 2 : 0;
        var hatch = edge >= 4 && !CornerShop(center, side, width);
        var screen = hatch && rear > 2;
        var longReturn = screen && edge >= 6;
        var lunchCounter = screen && edge >= 5;
        var pairedStools = edge == 4 && rear >= 4;
        var stove = screen ? (edge >= 5 ? start + 1 : start) : rear - 1;
        if (lunchCounter)
            Lay(-edge, front, edge, rear, district.Parquet);
        Lay(-edge, edge == 4 && screen ? start - 1 : start, bar, rear, district.Kitchen);
        if (hatch && !pairedStools)
            Lay(bar + 1, start, bar + 1, start, district.Kitchen);
        Put(-edge, screen ? stove - 1 : rear, district.Fridge);
        Put(-edge, stove, district.Stove);
        Put(-edge, rear - 2, district.Counter, district.Groceries);
        if (rear >= 4)
        {
            Put(-edge, rear - 3, district.Counter, order);
            Put(0, rear, Pick(style.Plants));
        }
        for (var y = start; y <= rear; y++)
        {
            if (hatch && y == start)
            {
                if (screen && !lunchCounter)
                    Put(bar, y, _roomWall);
                Put(bar + 1, y, district.Counter, district.Rations);
            }
            else
                Put(bar, y, district.Counter, y == rear ? district.Coffee : y == start ? district.Rations : (EntProtoId?) null);
        }
        var straightReturn = false;
        if (edge >= 5)
        {
            straightReturn = random.Next(2) == 0;
            Put(lunchCounter ? bar : bar - 1, lunchCounter || straightReturn ? start : rear,
                district.Counter, Pick(district.Dishes));
        }
        if (lunchCounter)
        {
            var doorByFridge = straightReturn || !longReturn;
            var kitchenDoor = Lot(bar - (doorByFridge ? 2 : 1), start);
            Passage(room, kitchenDoor.X, kitchenDoor.Y, style.OfficeDoor, back.X != 0);
            var hatchWindow = Lot(bar - (doorByFridge ? 1 : 2), start);
            Reserve(room, origin + hatchWindow);
            Window(hatchWindow.X, hatchWindow.Y);
            Face(bar + 2, start, district.Stool, -side);
            var crossAisle = longReturn ? (straightReturn ? 1 : 0) : 3;
            for (var y = start + 1; y < rear; y++)
            {
                if (y != crossAisle)
                    Face(bar + 1, y, district.Stool, -side);
            }
        }
        else if (hatch && !pairedStools)
        {
            if (edge == 4 && screen)
                Face(bar + 1, start - 1, district.Stool, back);
            else
                Face(bar + 2, start, district.Stool, -side);
            if (edge != 4 || rear > 2)
                Face(bar + 1, Math.Min(2, rear - 1), district.Stool, -side);
            if (start < 0)
                Face(bar + 1, start + 1, district.Stool, -side);
        }
        else
        {
            Face(bar + 1, 1, district.Stool, -side);
            if (edge != 4)
                Face(bar + 1, 0, district.Stool, -side);
            else if (rear > 2)
                Face(bar + 1, 2, district.Stool, -side);
            if (start < 0)
                Face(bar + 1, -1, district.Stool, -side);
        }
        Put(-edge, front, greenery);
        if (edge >= 6)
            Put(edge, front, Pick(style.Plants));

        if (edge == 3)
        {
            Lay(2, front, edge, front + 2, district.Booth);
            Put(edge, front + 1, wood, setting);
            Face(edge, front, district.Chair, back);
            Face(edge, front + 2, district.Chair, -back);
            Put(-edge, rear == 2 ? -1 : 0, district.Counter, drink);
            if (rear >= 3)
            {
                Put(edge, rear - 2, Pick(style.Desks), Pick(style.Drinks));
                Face(edge, rear - 1, district.Chair, -back);
            }
            return;
        }

        var leftFirst = side.X * back.Y > side.Y * back.X;
        var near = leftFirst ? district.BenchLeft : district.BenchRight;
        var far = leftFirst ? district.BenchRight : district.BenchLeft;
        var aisleSeat = edge - 3;
        var wallSeat = edge - 1;
        void Booth(int y, EntProtoId meal, EntProtoId cup)
        {
            Face(aisleSeat, y, near, side);
            Face(aisleSeat, y + 1, far, side);
            Face(wallSeat, y, far, -side);
            Face(wallSeat, y + 1, near, -side);
            Put(edge - 2, y, wood, meal);
            Put(edge - 2, y + 1, wood, cup);
        }

        var doubleBooth = rear >= 4 && edge >= 6;
        var backedBooth = lunchCounter && edge == 5 && rear == 4;
        var first = doubleBooth ? -2 : -1;
        var carpetEnd = doubleBooth ? 2 : rear == 2 ? 0 : 1;
        Lay(aisleSeat, rear == 2 ? front : first, backedBooth ? wallSeat : edge, carpetEnd, district.Booth);
        Booth(first, setting, drink);
        if (backedBooth)
        {
            Put(aisleSeat - 1, first, _roomWall);
            Put(aisleSeat - 1, first + 1, _roomWall);
        }
        if (rear >= 3)
            TwoTop(2, front, Pick(style.Desks), Pick(style.Drinks), district.Chair);
        if (doubleBooth)
            Booth(1, Pick(district.Dishes), Pick(style.Drinks));
        else if (edge >= 6 && rear >= 3)
        {
            var table = Pick(style.Desks);
            var meal = Pick(district.Dishes);
            if (lunchCounter)
            {
                Put(edge, rear - 1, table, meal);
                Face(edge, rear - 2, district.Chair, back);
                Face(edge, rear, district.Chair, -back);
            }
            else
                TwoTop(edge - 1, rear - 1, table, meal, district.Chair);
        }

        if (!screen)
            return;

        if (lunchCounter)
        {
            if (longReturn)
                Put(bar + 1, rear, _roomWall);
            if (doubleBooth || !longReturn)
            {
                Put(edge, rear - 1, style.EndTable);
                Face(edge, rear - 2, doubleBooth ? district.Chair : district.Armchair, back);
                Face(edge, rear, doubleBooth ? district.Armchair : district.Chair, -back);
            }

            if (doubleBooth)
            {
                Lay(0, start, 1, start, district.Reception);
                Put(1, start, style.EndTable, district.Paper);
                Face(0, start, style.FoldingChair, side);
                Put(0, start + 1, _roomWall);
                Put(1, start + 1, _roomWall);
                Put(0, rear - 1, district.CoatRack);
            }
            else
            {
                Lay(-1, rear - 1, 0, rear, district.Reception);
                if (longReturn || rear > 3)
                    Put(-1, rear, longReturn ? style.EndTable : style.FoldingTable);
                Put(longReturn ? 0 : 1, rear - 1, backedBooth ? district.CoatRack : _roomWall);
                if (longReturn)
                {
                    Face(0, rear, district.Armchair, -side);
                    Put(edge, 0, district.CoatRack);
                }
                else if (!backedBooth)
                    Put(rear == 3 ? -edge : edge - 1, rear == 3 ? rear : front + 2, district.CoatRack);
            }

            Markings.Add((origin + Lot(edge - 1, rear - 1), district.Spill, Facing(-side)));
            var napkin = Lot(edge - 1, rear);
            Add(napkin.X, napkin.Y, district.Paper);
            var slip = doubleBooth ? Lot(2, start) : Lot(0, rear - 2);
            Add(slip.X, slip.Y, district.Paper);
            return;
        }

        Lay(edge - 1, rear - 2, edge, rear, district.Reception);
        Put(edge, rear - 3, _roomWall);
        Put(edge, rear - 1, style.EndTable);
        Face(edge, rear - 2, district.Armchair, back);
        if (rear == 3)
            Put(-edge, rear, district.CoatRack);
        else
            Put(edge - 1, front + 2, district.CoatRack);
    }
}
