using System.Threading.Tasks;
using Content.Shared._Mono.Expeditions;
using Content.Shared.Procedural;
using Robust.Shared.Prototypes;

namespace Content.Server._Mono.Expeditions;

internal sealed partial class WarehousePlan
{
    public DistrictRaidDunGen? Raid;

    private async Task Blocks(FreightDistrictDunGen district, int[] columns, int[] rows, Func<Task> suspend)
    {
        if (Raid is { Layout: not DistrictLayout.Freight } raid)
        {
            var half = raid.Layout == DistrictLayout.Evacuation ? new Vector2i(10, 8) : new Vector2i(11, 9);
            var blocks = new[] { 0, 1, 2, 3, 4, 7, 8, 11, 12, 13, 14, 15 };
            random.Shuffle(blocks);
            var placed = 0;
            foreach (var block in blocks)
            {
                var x = block % 4;
                var y = block / 4;
                var min = new Vector2i(columns[x] + 4, rows[y] + 4) + half;
                var max = new Vector2i(columns[x + 1] - 4, rows[y + 1] - 4) - half;
                if (min.X > max.X || min.Y > max.Y)
                    continue;

                var first = random.Next(4);
                for (var i = 0; i < 4; i++)
                {
                    var corner = (first + i) % 4;
                    var center = new Vector2i(corner % 2 == 0 ? min.X : max.X, corner < 2 ? min.Y : max.Y);
                    if (!ClearPlot(center, half.X, half.Y))
                        continue;

                    switch (raid.Layout)
                    {
                        case DistrictLayout.Industrial:
                            Foundry(district, center, placed);
                            break;
                        case DistrictLayout.Evacuation:
                            Tenements(district, center);
                            break;
                        case DistrictLayout.Cordon:
                            Cordon(district, center, placed < district.ResuscitationLots);
                            break;
                    }
                    placed++;
                    break;
                }
                await suspend();
                if (placed >= raid.SpecialtyLots)
                    break;
            }
        }

        var plots = new List<(int Left, int Right, int Bottom, int Top)>();
        for (var x = 0; x < columns.Length - 1; x++)
        for (var y = 0; y < rows.Length - 1; y++)
        {
            if (x > 0 && x < columns.Length - 2 && y > 0 && y < rows.Length - 2)
                continue;

            var left = columns[x];
            var right = columns[x + 1];
            var bottom = rows[y];
            var top = rows[y + 1];
            var verticalFirst = right - left + random.Next(-4, 5) >= top - bottom;
            var divided = false;
            for (var axis = 0; axis < 2 && !divided; axis++)
            {
                var vertical = (axis == 0) == verticalFirst;
                var lanes = random.Next(1, 3);
                if (!ThroughLane(vertical, vertical ? left : bottom, vertical ? right : top,
                        vertical ? bottom : left, vertical ? top : right, lanes, out var cut))
                    continue;

                if (vertical)
                {
                    plots.Add((left + 4, cut - 1, bottom + 4, top - 4));
                    plots.Add((cut + lanes, right - 4, bottom + 4, top - 4));
                }
                else
                {
                    plots.Add((left + 4, right - 4, bottom + 4, cut - 1));
                    plots.Add((left + 4, right - 4, cut + lanes, top - 4));
                }
                divided = true;
            }
            if (!divided)
                plots.Add((left + 4, right - 4, bottom + 4, top - 4));
        }

        foreach (var (left, right, bottom, top) in plots)
        {
            BlockLots(district, left, right, bottom, top);
            await suspend();
        }
    }

    private bool ThroughLane(bool vertical, int low, int high, int from, int to, int lanes, out int cut)
    {
        var margin = Math.Max(to - from < 22 ? 20 : 16, (high - low) / 3);
        var first = low + margin;
        var last = high - margin - 1;
        cut = 0;
        if (first > last || to - from < 18)
            return false;

        var start = random.Next(first, last + 1);
        Vector2i Tile(int across, int along) => vertical ? At(across, along) : At(along, across);
        for (var offset = 0; offset <= last - first; offset++)
        {
            var candidate = first + (start - first + offset) % (last - first + 1);
            var clear = true;
            for (var i = from; i <= to && clear; i++)
            for (var lane = 0; lane < lanes; lane++)
            {
                var tile = Tile(candidate + lane, i);
                var inset = Math.Min(i - from, to - i);
                var occupied = Floors.TryGetValue(tile, out var floor);
                if (!Fixtures.ContainsKey(tile) && (inset < 2 ? occupied && floor == style.Road :
                        inset < 4 ? occupied && (floor == style.Hardstand || floor == style.Road) : !occupied))
                    continue;

                clear = false;
                break;
            }
            if (!clear)
                continue;

            for (var i = from + 2; i <= to - 2; i++)
            for (var lane = 0; lane < lanes; lane++)
                Floors[Tile(candidate + lane, i)] = style.Road;
            Route(Tile(candidate, from), Tile(candidate, to), true);
            cut = candidate;
            return true;
        }
        return false;
    }

    private void BlockLots(FreightDistrictDunGen district, int left, int right, int bottom, int top)
    {
        var first = random.Next(4);
        (Vector2i Back, Vector2i Along, Vector2i Corner, int Span, int Run) Front(int side)
        {
            var back = ((first + side) % 4) switch
            {
                0 => new Vector2i(0, 1),
                1 => new Vector2i(-1, 0),
                2 => new Vector2i(0, -1),
                _ => new Vector2i(1, 0),
            };
            var along = new Vector2i(back.Y, -back.X);
            var corner = new Vector2i(back.X > 0 || along.X > 0 ? left : right,
                back.Y > 0 || along.Y > 0 ? bottom : top);
            var span = back.X == 0 ? right - left : top - bottom;
            var run = back.X == 0 ? top - bottom : right - left;
            return (back, along, corner, span, run);
        }

        for (var side = 0; side < 4; side++)
        {
            var (back, along, corner, span, run) = Front(side);
            if (span < 20 || run < 14)
                continue;

            var length = Math.Min(run / 2, random.Next(8, 11));
            for (var count = Math.Min(4, span / 10); count >= 2; count--)
            {
                var width = Math.Min(7, span / (2 * count));
                var half = width * count;
                var extent = along * half + back * length;
                var placed = false;
                for (var offset = 0; offset <= span - 2 * half; offset++)
                {
                    var center = corner + along * (offset + half) + back * length;
                    var dx = Math.Abs(extent.X);
                    var dy = Math.Abs(extent.Y);
                    if (!ClearPlot(center, dx, dy))
                        continue;

                    var depth = random.Next(3, Math.Min(5, length - 4) + 1);
                    var wing = 2 * (length - depth - 1);
                    Pave(center.X - dx, center.X + dx, center.Y - dy, center.Y + dy);
                    var rowWall = PickWall(district.TerraceWalls);
                    for (var shop = 0; shop < count; shop++)
                    {
                        var lot = center + along * ((2 * shop + 1) * width - half) - back * (wing / 2);
                        Terrace(district, lot, along, back, width, depth, wing,
                            linkedLeft: shop > 0, linkedRight: shop < count - 1, rowWall: rowWall);
                    }
                    placed = true;
                    break;
                }
                if (placed)
                    break;
            }
        }

        (int Width, int Length)[] sizes = [(random.Next(7, 10), random.Next(9, 11)), (6, 8), (6, 7), (5, 7)];
        foreach (var (width, length) in sizes)
        for (var side = 0; side < 4; side++)
        {
            var (back, along, corner, span, run) = Front(side);
            if (2 * length > run)
                continue;

            var extent = back.X == 0 ? new Vector2i(width, length) : new Vector2i(length, width);
            for (var i = width; i <= span - width; i++)
            {
                var center = corner + along * i + back * length;
                if (!ClearPlot(center, extent.X, extent.Y))
                    continue;

                var depth = random.Next(Math.Max(3, length - 5), Math.Min(5, length - 4) + 1);
                var wing = 2 * (length - depth - 1);
                Pave(center.X - extent.X, center.X + extent.X, center.Y - extent.Y, center.Y + extent.Y);
                Terrace(district, center - back * (wing / 2), along, back, width - 1, depth, wing);
                var gap = run - 2 * length;
                if (gap is > 0 and <= 4)
                    RearWalk(center + back * length, back, gap);
                i += 2 * width;
            }
        }
    }

    private void RearWalk(Vector2i apron, Vector2i back, int gap)
    {
        var edge = origin + apron + back * (gap + 1);
        if (Floors.GetValueOrDefault(edge) != style.Hardstand || Fixtures.ContainsKey(edge))
            return;

        for (var i = 1; i <= gap; i++)
        {
            var tile = origin + apron + back * i;
            if (Floors.ContainsKey(tile) || Fixtures.ContainsKey(tile))
                return;
        }
        for (var i = 1; i <= gap; i++)
            Floors.Add(origin + apron + back * i, style.Hardstand);
    }

    private void TerraceWing(FreightDistrictDunGen district, DungeonRoom room, Vector2i center, Vector2i along,
        Vector2i back, int width, int depth, int wing, int mirror, Tenant tenant, bool linkedLeft, bool linkedRight)
    {
        var rear = depth + wing;
        var hall = width >= 6 ? 2 : 1;
        var jamb = 2 * mirror;
        var industrial = tenant is Tenant.Garage or Tenant.Workshop;
        var partition = _roomWall;
        var serviceDoor = industrial ? style.WorkshopDoor : style.OfficeDoor;
        var passage = industrial ? style.Aisle : tenant is Tenant.Flat or Tenant.Studio ? district.Parquet : district.Concourse;
        Vector2i Lot(int x, int y) => center + along * x + back * y;
        Angle Facing(Vector2i dir) => Angle.FromDegrees(dir.X != 0 ? 90 * dir.X : dir.Y > 0 ? 180 : 0);
        void Put(int x, int y, EntProtoId item, EntProtoId? prop = null)
        {
            var tile = Lot(x, y);
            Place(room, tile.X, tile.Y, item);
            if (item == district.Pantry && tenant is Tenant.Flat or Tenant.Studio)
                Stores?.Pantries.Add(origin + tile);
            if (prop is { } top)
                Contents.Add((origin + tile, top, top == style.Monitor ? Facing(along * Math.Sign(x)) : Angle.Zero));
        }
        void FacingItem(int x, int y, EntProtoId item, Vector2i direction)
        {
            var tile = origin + Lot(x, y);
            Reserve(room, tile);
            if (item != style.Lamp)
                Dungeon.CorridorExteriorTiles.Add(tile);
            Contents.Add((tile, item, Facing(direction)));
        }
        void Door(int x, int y, EntProtoId item, Vector2i normal)
        {
            var tile = origin + Lot(x, y);
            Reserve(room, tile);
            Contents.Add((tile, item, normal.X == 0 ? Angle.Zero : Angle.FromDegrees(90)));
        }

        if (!linkedLeft && !linkedRight && width >= 5 && (tenant is Tenant.Pub or Tenant.Arcade or Tenant.Practice or Tenant.Surplus or Tenant.Research || random.Next(3) == 0))
        {
            var stock = industrial || tenant is Tenant.Grocer or Tenant.PostOffice or Tenant.Florist or Tenant.Surplus or Tenant.Research;
            var clinic = tenant == Tenant.Practice;
            var lounge = tenant is Tenant.Pub or Tenant.Arcade or Tenant.Cafe or Tenant.Diner;
            var last = rear - 1;
            var far = (width - 1) * mirror;
            var divider = depth + 2;
            var jambX = !stock && !clinic && width == 5 ? 0 : -1;
            var surface = clinic ? district.Ward : stock ? style.Receiving : district.Boards;
            var common = clinic ? district.Reception : stock ? district.WorkPad : lounge ? district.Booth : district.Study;
            for (var x = 1 - width; x < width; x++)
            {
                if (x != 2 && x != 3)
                    Put(x * mirror, depth, partition);
                if (x <= jambX && x != -2)
                    Put(x * mirror, divider, partition);
                for (var y = depth + 1; y < rear; y++)
                    Floors[origin + Lot(x * mirror, y)] = y < divider ? passage : x <= jambX ? surface : common;
            }
            Door(-2 * mirror, divider, serviceDoor, back);
            for (var y = divider + 1; y < rear; y++)
            {
                if (y == last - 1)
                    Door(jambX * mirror, y, serviceDoor, along);
                else
                    Put(jambX * mirror, y, partition);
            }
            var loading = Lot(-width * mirror, depth + 1);
            Opening(room, loading.X, loading.Y, along.X * mirror, along.Y * mirror);
            Door(-width * mirror, depth + 1, serviceDoor, along);
            var garden = Lot(mirror, rear);
            Opening(room, garden.X, garden.Y, -back.X, -back.Y);
            Door(mirror, rear, serviceDoor, back);
            FacingItem(0, depth + 1, style.Lamp, back);
            if (!stock && !clinic && wing == 6)
                FacingItem(-far + mirror, divider + 1, style.Lamp, back);
            else
                FacingItem(-far, divider + 1, style.Lamp, along * mirror);
            FacingItem(2 * mirror, last, style.Lamp, -back);
            for (var y = divider; y <= last - 1; y++)
            {
                var pane = Lot(width * mirror, y);
                Window(pane.X, pane.Y);
            }
            var office = Lot(-3 * mirror, rear);
            Window(office.X, office.Y);
            if (stock || clinic)
            {
                Put(-far, last, clinic ? district.MedicalLocker : Pick(style.Crates));
                Put(-far, last - 1, clinic ? district.InstrumentTable : Pick(style.Racks),
                    clinic ? Pick(district.Dressings) : district.Parcels);
                if (width >= 6)
                {
                    var shelf = -far + 2 * mirror;
                    Put(shelf, last, stock ? Pick(style.Racks) : Pick(style.Desks),
                        stock ? Pick(style.Parts) : Pick(style.Stationery));
                    if (stock)
                    {
                        var parts = origin + Lot(shelf, last);
                        _serviceAisles.Add((parts, origin + Lot(shelf - mirror, last)));
                        Stores?.Stock.Add(origin + Lot(-far, last), parts);
                    }
                }
            }
            else
            {
                Put((jambX - 1) * mirror, last, Pick(style.Filing));
                var desk = Pick(style.Desks);
                Put(-far, last - 1, desk);
                Contents.Add((origin + Lot(-far, last - 1), style.Monitor, Facing(-back)));
                Put(-far + mirror, last - 1, width >= 6 ? Pick(style.Desks) : desk,
                    width >= 6 ? Pick(style.Stationery) : district.Paper);
                FacingItem(-far, last - 2, district.Chair, back);
                if (tenant == Tenant.Bookshop)
                    Put(far - 2 * mirror, last - 2, district.DisplayShelf);
            }
            if (wing >= 8)
                Put(-far, divider + 2, stock ? Pick(style.Crates) : district.Bookshelf);

            if (tenant is Tenant.Research or Tenant.Surplus)
            {
                var lab = tenant == Tenant.Research;
                var supplies = lab ? district.LabSalvage : district.SurplusStock;
                Put(far, divider, district.Locker);
                Put(far, divider + 1, style.Pallet, lab ? district.LabEquipment : district.Ammunition);
                Put(0, divider, Pick(style.Racks), Pick(supplies));
                Put(0, divider + 1, Pick(style.Racks), Pick(supplies));
                for (var x = 3; x < width; x++)
                    Put(x * mirror, last, lab ? district.InstrumentTable : Pick(style.Benches), Pick(supplies));
            }
            else if (stock)
            {
                for (var x = 3; x < width; x++)
                    Put(x * mirror, last, Pick(style.Benches), industrial ? Pick(style.Parts) :
                        tenant == Tenant.Florist ? district.GardenSupplies : tenant == Tenant.Grocer ? district.Groceries : district.Parcels);
                Put(far, divider, Pick(style.Cabinets));
                Put(far, divider + 1, style.Pallet, industrial ? style.Tools : district.Parcels);

                if (industrial && width >= 7 && wing >= 8)
                {
                    var inspection = divider + 2;
                    for (var x = 3; x <= 5; x++)
                    for (var y = divider; y <= inspection + 1; y++)
                        Floors[origin + Lot(x * mirror, y)] = y == divider ? style.Receiving : style.Plate;

                    Put(3 * mirror, divider, style.Pallet);
                    Put(3 * mirror, inspection, style.FoldingTable);
                    Put(4 * mirror, inspection, style.FoldingTable);
                    FacingItem(3 * mirror, inspection + 1, style.FoldingChair, -back);
                    FacingItem(4 * mirror, inspection - 1, district.Stool, back);
                    Put(5 * mirror, inspection, partition);
                    Put(5 * mirror, inspection + 1, partition);

                    var packing = Lot(4 * mirror, divider);
                    Add(packing.X, packing.Y, district.EvacuationPacking);
                    LooseFiles(Lot(3 * mirror, inspection - 1));
                    var paperwork = Lot(4 * mirror, inspection + 1);
                    Add(paperwork.X, paperwork.Y, district.Paper);
                }
            }
            else
            {
                Put(far, last, clinic ? district.Water : Pick(style.Plants));
                Put(far - mirror, last - 1, Pick(style.Desks), lounge ? district.TabletopGames : district.Reading);
                FacingItem(far, last - 1, district.Armchair, -along * mirror);
                FacingItem(far - 2 * mirror, last - 1, district.Armchair, along * mirror);
                if (tenant == Tenant.Arcade)
                    FacingItem(far, divider, Pick(district.ArcadeCabinets), -along * mirror);
                else if (lounge)
                    Put(far, divider, district.Counter, district.Barware);
                else
                    Put(far, divider, district.Bookshelf);
                if (wing >= 8)
                {
                    Put(far, divider + 1, style.EndTable, Pick(style.Drinks));
                    FacingItem(far - mirror, divider + 1, district.LoungeChair, along * mirror);
                }
            }
            return;
        }

        var openSide = tenant switch
        {
            Tenant.Grocer or Tenant.Garage or Tenant.Workshop or Tenant.PostOffice => mirror,
            Tenant.Cafe or Tenant.Bookshop or Tenant.Diner or Tenant.Florist => -mirror,
            _ => 0,
        };
        var crossDoor = tenant is Tenant.Office or Tenant.Tailor ? -mirror * (hall + 1) : 0;
        var residential = tenant is Tenant.Flat or Tenant.Studio;
        var bayWidth = width - hall;
        var workday = wing >= 10 && (linkedLeft || linkedRight) && (industrial || residential) &&
            bayWidth is 4 or 5 && !CornerShop(center, along, width);
        for (var x = 1 - width; x < width; x++)
        {
            if (x != jamb)
                Put(x, depth, partition);
            if (Math.Abs(x) >= hall && Math.Sign(x) != openSide)
            {
                if (x == crossDoor)
                    Door(x, depth + 2, serviceDoor, back);
                else
                    Put(x, depth + 2, partition);
            }
            Floors[origin + Lot(x, depth + 1)] = passage;
        }
        Door(jamb, depth, serviceDoor, back);
        for (var side = -1; side <= 1; side += 2)
        {
            var end = Lot(width * side, depth + 1);
            if (side < 0 ? linkedLeft : linkedRight)
            {
                Opening(room, end.X, end.Y, -along.X * side, -along.Y * side);
                Floors[origin + end] = passage;
            }
            else if (linkedLeft || linkedRight
                         ? Floors.GetValueOrDefault(origin + end + along * side) == style.Road
                         : side == mirror && (industrial || random.Next(2) == 0))
            {
                Opening(room, end.X, end.Y, -along.X * side, -along.Y * side);
                Door(width * side, depth + 1, serviceDoor, along);
            }
            else
                Window(end.X, end.Y);
        }
        var exit = Lot(0, rear);
        Opening(room, exit.X, exit.Y, -back.X, -back.Y);
        Door(0, rear, serviceDoor, back);
        FacingItem(-mirror, depth + 1, style.Lamp, back);
        for (var x = 1 - hall; x < hall; x++)
        for (var y = depth + 2; y < rear; y++)
            Floors[origin + Lot(x, y)] = passage;

        if (hall > 1)
            FacingItem(workday && residential && bayWidth == 5 ? -mirror : mirror, rear - 1, style.Lamp, -back);

        for (var side = -1; side <= 1; side += 2)
        {
            var utility = side == mirror;
            var far = side * (width - 1);
            var front = depth + 3;
            var last = rear - 1;
            var door = random.Next(front + 1, last);
            var split = front + (utility ? 4 : 3);
            var access = split + bayWidth - 3;
            var office = tenant switch
            {
                Tenant.Flat or Tenant.Studio or Tenant.Diner or Tenant.Cafe or Tenant.Florist or Tenant.Grocer => false,
                Tenant.PostOffice => !utility,
                Tenant.Bookshop => utility,
                _ => !industrial,
            };
            if (workday && side != openSide)
            {
                var returnRow = front + bayWidth - 1;
                for (var x = hall + (split < returnRow ? 1 : 0); x < width; x++)
                    Put(x * side, split, partition);
                for (var y = Math.Min(returnRow, split); y < rear; y++)
                {
                    if (y != split && y != access)
                        Put(hall * side, y, partition);
                }
                Door(hall * side, access, serviceDoor, along);
            }
            else if (workday)
            {
                Put(far, split, partition);
                Put(far - side, split, partition);
            }
            else if (side != openSide)
            {
                var wallEnd = rear;
                if (bayWidth == 3 && office)
                {
                    door = front;
                    wallEnd = last - 1;
                }
                else if (bayWidth == 3 && industrial && !utility)
                    wallEnd = last;

                for (var y = front; y < wallEnd; y++)
                {
                    if (y != door)
                        Put(side * hall, y, partition);
                }
                Door(side * hall, door, serviceDoor, along);
            }
            var floor = tenant switch
            {
                Tenant.Flat or Tenant.Studio => utility ? district.Kitchen : district.Boards,
                Tenant.Diner or Tenant.Cafe => utility ? district.Kitchen : district.Booth,
                Tenant.Garage or Tenant.Workshop => utility ? style.Receiving : district.WorkPad,
                Tenant.Grocer or Tenant.Florist => utility ? district.Border : district.Market,
                Tenant.PostOffice => utility ? style.Receiving : district.Boards,
                Tenant.Bookshop => utility ? district.Study : district.ReadingRoom,
                _ => utility ? district.Boards : district.Lounge,
            };
            var inset = side == openSide ? 0 : 1;
            var bayFloor = industrial ? style.Receiving : utility ? floor : district.Study;
            var nookFloor = residential && utility ? district.Booth : floor;
            for (var x = hall + inset; x < width; x++)
            for (var y = depth + 2 + inset; y < rear; y++)
                Floors[origin + Lot(x * side, y)] = !workday || y < front ? floor :
                    side == openSide ? x == hall || y == split - 2 ? passage : floor :
                    y <= split ? bayFloor : nookFloor;
            if (workday && side != openSide)
            {
                for (var y = front; y <= access; y++)
                    Floors[origin + Lot(side * hall, y)] = passage;
            }
            FacingItem(far, front, style.Lamp, -along * side);
            var window = Lot(side * (hall + 1), rear);
            Window(window.X, window.Y);

            if (width - hall >= 4 && (side == openSide || width - hall >= 5))
            {
                var station = far - 2 * side;
                if (industrial || tenant is Tenant.PostOffice or Tenant.Grocer)
                {
                    Put(station, front, Pick(style.Racks), industrial ? Pick(style.Parts) :
                        tenant == Tenant.PostOffice ? district.Parcels : district.Groceries);
                    if (width - hall >= 6)
                        Put(station - side, front, Pick(style.Crates));
                }
                else if (tenant is Tenant.Bookshop or Tenant.Classroom)
                {
                    Put(station, front, district.Bookshelf);
                    if (width - hall >= 6)
                        Put(station - side, front, district.Bookshelf);
                }
                else if (tenant == Tenant.Florist)
                    Put(station, front, Pick(style.Plants));
                else if (!utility)
                    Put(station, front, style.EndTable, Pick(style.Drinks));
            }

            if (width - hall >= 4 && wing >= 8)
            {
                if (tenant is Tenant.Cafe or Tenant.Diner && !utility)
                {
                    Put(far, front + 1, Pick(style.Desks), Pick(district.Dishes));
                    FacingItem(far - side, front + 1, district.Chair, along * side);
                }
                else if (industrial || tenant is Tenant.PostOffice or Tenant.Grocer)
                {
                    Put(far, front + 1, Pick(style.Racks), industrial ? Pick(style.Parts) :
                        tenant == Tenant.PostOffice ? district.PostalSupplies : district.Groceries);
                    Put(far, front + 2, Pick(style.Crates));
                }
                else if (utility && tenant is Tenant.Flat or Tenant.Studio or Tenant.Cafe or Tenant.Diner)
                {
                    Put(far, front + 1, district.Counter, Pick(district.Dishes));
                    Put(far, front + 2, district.Counter, district.Groceries);
                    Put(far - side, front + 1, district.Counter, district.Microwave);
                }
                else
                {
                    Put(far, front + 1, tenant == Tenant.Florist ? Pick(style.Plants) : district.Bookshelf);
                    if (workday && residential)
                        Put((width - 3) * mirror, bayWidth == 4 ? last : last - 1, style.EndTable, district.Reading);
                    else
                        Put(far, front + 2, style.EndTable, district.Reading);
                }
            }

            switch (tenant)
            {
                case Tenant.Flat or Tenant.Studio when !utility:
                    FacingItem(far, last, district.SingleBed, -back);
                    Put(workday ? far - side : far, workday ? last : last - 1, district.Dresser);
                    break;
                case Tenant.Flat or Tenant.Studio or Tenant.Diner or Tenant.Cafe when utility:
                    Put(far, last, district.Fridge);
                    Put(far, last - 1, district.Counter, district.Coffee);
                    if (width - hall > 3)
                        Put(workday ? far : far - 2 * side, workday ? split - 1 : last,
                            tenant == Tenant.Diner ? district.Stove : district.Pantry);
                    break;
                case Tenant.Diner or Tenant.Cafe or Tenant.Bookshop when !utility:
                    Put(far, last, style.EndTable, tenant == Tenant.Bookshop ? district.Reading : Pick(style.Drinks));
                    FacingItem(far - side, last, district.Armchair, along * side);
                    Put(far - 2 * side, last, tenant == Tenant.Bookshop ? district.Bookshelf : district.Water);
                    break;
                case Tenant.Garage or Tenant.Workshop:
                    Put(far, last, utility ? Pick(style.Racks) : Pick(style.Benches), utility ? Pick(style.Parts) : style.Tools);
                    if (utility)
                    {
                        Put(far, last - 1, Pick(style.Crates));
                        if (bayWidth >= 5 && wing >= 8)
                        {
                            for (var x = 3; x <= 4; x++)
                            for (var y = front + 1; y <= front + 3; y++)
                                Floors[origin + Lot(x * side, y)] = style.Plate;

                            Put(2 * side, front + 2, partition);
                            Put(2 * side, front + 3, partition);
                            Put(3 * side, front + 2, style.FoldingTable);
                            Put(4 * side, front + 2, style.FoldingTable);
                            FacingItem(3 * side, front + 3, style.FoldingChair, -back);
                            LooseFiles(Lot(4 * side, front + 3));
                            Put(3 * side, front - 1, style.Pallet);
                            var packing = Lot(2 * side, front - 1);
                            Add(packing.X, packing.Y, district.EvacuationPacking);
                        }
                    }
                    else
                    {
                        Put(workday ? far : far - 2 * side, workday ? last - 2 : last, Pick(style.Cabinets));
                        FacingItem(far - side, last, style.Stool, along * side);
                    }
                    break;
                case Tenant.Florist:
                    Put(far, last, district.Counter, district.GardenSupplies);
                    Put(far, last - 1, Pick(style.Plants));
                    break;
                case Tenant.PostOffice when utility:
                    Put(far, last, Pick(style.Racks), district.PostalSupplies);
                    Put(far, last - 1, Pick(style.Crates));
                    break;
                case Tenant.Grocer:
                    Put(far, last, Pick(style.Racks), district.Groceries);
                    Put(far, last - 1, utility ? district.Freezer : Pick(style.Crates));
                    break;
                default:
                    if (bayWidth == 3)
                        Put(side * hall, last - 1, style.Filing[0]);
                    else
                        Put(far - side, last - 2, style.Filing[0]);
                    var surface = Pick(style.Desks);
                    Put(far - side, last, surface, utility ? Pick(style.Stationery) : style.Monitor);
                    Put(far - 2 * side, last, surface, utility ? district.Reading : Pick(style.Drinks));
                    FacingItem(far, last, Pick(style.Chairs), -along * side);
                    if (FacesStreet(center, along * side, width))
                    {
                        var files = Lot(far, last - 1);
                        Add(files.X, files.Y, district.Paper);
                    }
                    break;
            }
        }
    }
}
