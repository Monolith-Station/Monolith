using Content.Shared._Mono.Expeditions;
using Content.Shared.Procedural;
using Robust.Shared.Prototypes;

namespace Content.Server._Mono.Expeditions;

internal sealed partial class WarehousePlan
{
    private void FurnishTenant(FreightDistrictDunGen district, DungeonRoom room, Vector2i center, Vector2i along,
        Vector2i back, int width, int depth, int mirror, Tenant tenant)
    {
        var side = along * mirror;
        var edge = width - 1;
        var front = 1 - depth;
        var rear = depth - 1;
        var alternate = ((center.X ^ center.Y) & 4) != 0;
        Vector2i Lot(int x, int y) => center + side * x + back * y;
        Angle Facing(Vector2i facing) => Angle.FromDegrees(facing.X != 0 ? 90 * facing.X : facing.Y > 0 ? 180 : 0);

        void AddContent(int x, int y, EntProtoId item, Angle rotation = default)
        {
            Contents.Add((origin + Lot(x, y), item, rotation));
        }

        void Put(int x, int y, EntProtoId fixture, EntProtoId? prop = null)
        {
            var tile = Lot(x, y);
            Place(room, tile.X, tile.Y, fixture);
            if (prop is { } item)
                Contents.Add((origin + tile, item, Angle.Zero));
        }

        void Sit(int x, int y, EntProtoId chair, Vector2i facing)
        {
            var tile = origin + Lot(x, y);
            Reserve(room, tile);
            Dungeon.CorridorExteriorTiles.Add(tile);
            Contents.Add((tile, chair, Facing(facing)));
        }

        for (var x = -edge; x <= edge; x++)
        for (var y = front; y <= rear; y++)
        {
            Floors[origin + Lot(x, y)] = tenant switch
            {
                Tenant.Research when x >= 0 => district.Surgery,
                Tenant.Research => district.Treatment,
                Tenant.Surplus when y > 0 => district.WorkPad,
                Tenant.Surplus => district.Boards,
                Tenant.Pub when y > 0 => district.Kitchen,
                Tenant.Pub when x > 0 && y < 0 => district.Booth,
                Tenant.Pub => district.Parquet,
                Tenant.Arcade when x < -1 => district.Border,
                Tenant.Arcade when x > 0 && y >= 0 => district.ReadingRoom,
                Tenant.Arcade => district.Lounge,
                Tenant.Practice when x > 0 => district.Ward,
                Tenant.Practice => district.Reception,
                Tenant.PostOffice when x <= 0 && y >= 0 => style.Receiving,
                Tenant.PostOffice when y > 0 => district.Border,
                Tenant.Classroom when y >= rear - 1 => district.Boards,
                Tenant.Classroom => district.Study,
                Tenant.Florist when x <= 1 - edge && y >= 0 => district.Kitchen,
                Tenant.Florist when x > 0 && y < rear => district.Market,
                _ => district.Concourse,
            };
        }

        switch (tenant)
        {
            case Tenant.Research:
            {
                var cleanRoom = edge >= 4 && depth >= 4 && !CornerShop(center, along, width);
                var compactLab = !cleanRoom && depth == 4;
                var returnAisle = compactLab && edge == 5;
                if (compactLab)
                {
                    for (var x = edge - (returnAisle ? 2 : 1); x <= edge; x++)
                    for (var y = 0; y < rear; y++)
                        Floors[origin + Lot(x, y)] = district.WorkPad;
                }

                if (cleanRoom)
                {
                    for (var x = 0; x <= edge; x++)
                    for (var y = front + 2; y <= 0; y++)
                        Floors[origin + Lot(x, y)] = district.WorkPad;

                    for (var y = front + 1; y < -1; y++)
                        Put(-1, y, _roomWall);
                    for (var y = 1; y <= rear; y++)
                        Put(-1, y, _roomWall);
                    var receipt = Lot(-1, -1);
                    Reserve(room, origin + receipt);
                    Window(receipt.X, receipt.Y);
                    Put(0, 1, _roomWall);
                    var pane = Lot(1, 1);
                    Reserve(room, origin + pane);
                    Window(pane.X, pane.Y);
                    var labDoor = Lot(2, 1);
                    Passage(room, labDoor.X, labDoor.Y, district.GlassDoor, back.X != 0);
                    for (var x = 3; x < edge - 1; x++)
                        Put(x, 1, _roomWall);

                    Markings.Add((origin + Lot(2, 0), style.Stripe, Facing(back)));
                    Markings.Add((origin + Lot(2, 2), style.Stripe, Facing(back)));
                    Markings.Add((origin + Lot(2, rear), style.Stripe, Facing(back)));
                }
                else
                {
                    for (var y = front + 1; y <= rear; y++)
                    {
                        if (y is -1 or 1)
                        {
                            var pane = Lot(-1, y);
                            Window(pane.X, pane.Y);
                        }
                        else if (y != 0)
                            Put(-1, y, _roomWall);
                    }
                    AddContent(-1, 0, district.GlassDoor, side.X == 0 ? Angle.Zero : Angle.FromDegrees(90));
                    for (var y = -1; y <= 1; y++)
                        Markings.Add((origin + Lot(0, y), style.Stripe, Facing(-side)));
                }
                Put(-edge, front, district.Locker);
                Put(-edge, rear, Pick(style.Filing));
                Put(-edge, rear - 1, Pick(style.Desks), district.ResearchDisk);
                LabDesk = origin + Lot(-edge, rear - 1);
                if (edge >= 4)
                    Sit(1 - edge, rear - 1, Pick(style.Chairs), -side);
                for (var x = 1; x < edge; x++)
                    Put(x, front, district.Counter, x == 1 ? Pick(district.LabSalvage) : Pick(style.Parts));
                var coldStorageAtRear = alternate && depth == 3;
                Put(edge, coldStorageAtRear ? rear : front, district.Freezer);
                var cabinetInside = cleanRoom || returnAisle;
                Put(cabinetInside ? 0 : edge, cabinetInside ? 2 : coldStorageAtRear ? front : rear, Pick(style.Cabinets));
                Put(edge, rear - 1, district.InstrumentTable, district.LabEquipment);
                Put(0, rear, district.InstrumentTable, Pick(district.LabSalvage));
                if (depth >= 4)
                {
                    var benchX = alternate ? edge : 1;
                    var benchY = alternate ? front + 2 : -1;
                    var benchStep = alternate ? -1 : 1;
                    Put(benchX, benchY, Pick(style.Benches), Pick(district.LabSalvage));
                    Put(benchX + benchStep, benchY, Pick(style.Benches), Pick(style.Stationery));
                    if (cleanRoom)
                        Sit(alternate ? edge - (edge >= 5 ? 3 : 2) : 0, benchY, district.Stool, side);
                    else if (compactLab && alternate)
                        Sit(edge == 3 ? 1 : 2, benchY, district.Stool, side);
                    else
                        Sit(alternate ? edge - 1 : 1, benchY + 1, district.Stool, -back);
                    Put(-edge, 0, Pick(style.Racks), Pick(district.LabSalvage));
                    Put(-edge, -1, Pick(style.Racks), Pick(district.LabSalvage));
                    Put(edge, 1, district.InstrumentTable, Pick(district.LabSalvage));
                    Put(edge, 0, district.InstrumentTable, Pick(district.LabSalvage));
                    if (edge >= 5)
                    {
                        Put(benchX + 2 * benchStep, benchY, Pick(style.Benches), Pick(district.LabSalvage));
                        Put(3, rear - 1, district.InstrumentTable, Pick(district.LabSalvage));
                        Put(4, rear - 1, district.InstrumentTable, Pick(district.LabSalvage));
                        Put(alternate ? 1 - edge : -3, alternate ? front : -1, Pick(style.Desks), Pick(style.Stationery));
                        Put(alternate ? 2 - edge : -3, alternate ? front : 0, Pick(style.Desks), Pick(district.LabSalvage));
                    }
                }
                Markings.Add((origin + Lot(-2, 0), district.StandClear, Facing(side)));
                Markings.Add((origin + Lot(1, cleanRoom ? rear - 1 : rear), district.Drain, Facing(-back)));
                AddContent(cleanRoom ? -2 : 1 - edge, cleanRoom ? rear - 1 : rear, district.Paper);
                break;
            }

            case Tenant.Surplus:
                var compactStock = edge == 3 && depth == 4;
                var secureStock = edge >= 4 && depth >= 4 && !CornerShop(center, along, width);
                var frontStock = alternate && depth == 3;
                Put(-edge, frontStock ? 0 : front, district.Locker);
                Put(-edge, rear, Pick(style.Crates));
                Put(-edge, frontStock ? front : 0, Pick(style.Racks), Pick(district.SurplusStock));
                for (var x = 0; x < edge; x++)
                    Put(x, 0, district.Counter, x == 0 ? Pick(style.Stationery) : x == edge - 1 ? Pick(district.SurplusStock) : (EntProtoId?) null);
                var counterFacing = Facing(back);
                for (var x = 0; x <= 2; x++)
                    Markings.Add((origin + Lot(x, -1), style.Stripe, counterFacing));
                SurplusDesk = origin + Lot(1, 0);
                JammerFloor = origin + Lot(-2, rear);
                Reserve(room, JammerFloor.Value);
                Markings.Add((origin + Lot(-2, rear - 1), style.Stripe, counterFacing));
                Markings.Add((origin + Lot(-1, -1), district.LoadingBox, Angle.Zero));
                if (depth >= 4)
                {
                    Markings.Add((origin + Lot(-1, 1), district.Scuff, counterFacing));
                    Markings.Add((origin + Lot(2, 1), district.Drain, counterFacing));
                }
                Put(0, rear, Pick(style.Racks), district.WeaponCase);
                var (cabinetX, cabinetY) = !secureStock ? (-1, rear) : edge >= 5 ? (-3, rear) : (3, 2);
                Put(cabinetX, cabinetY, Pick(style.Cabinets));
                Put(edge, rear, district.Locker);
                Put(edge, front, Pick(style.Racks), Pick(district.SurplusStock));
                if (depth >= 4)
                {
                    Put(compactStock ? 0 : edge, front + 1, Pick(style.Racks), Pick(district.SurplusStock));
                    Put(-edge, compactStock ? 1 : rear - 1, style.Pallet, district.Ammunition);
                    if (compactStock)
                    {
                        _serviceAisles.Add((origin + Lot(0, front + 1), origin + Lot(edge, front + 1)));
                        _serviceAisles.Add((origin + Lot(-edge, 1), origin + Lot(-edge, rear - 1)));
                    }
                    Put(-edge, -1, Pick(style.Racks), Pick(district.SurplusStock));
                    Put(-edge, front + 1, Pick(style.Racks), Pick(district.SurplusStock));
                    Put(edge, rear - 1, Pick(style.Racks), district.Ammunition);
                    var displayRow = alternate && edge >= 4 ? front + 1 : front;
                    Put(1, displayRow, Pick(style.Racks), Pick(district.SurplusStock));
                    Put(2, displayRow, Pick(style.Racks), Pick(district.SurplusStock));
                    if (edge >= 5)
                    {
                        Put(3, displayRow, Pick(style.Racks), Pick(district.SurplusStock));
                        Put(3, rear - 1, Pick(style.Benches), district.WeaponCase);
                        Put(4, rear - 1, Pick(style.Benches), Pick(style.Parts));
                        Put(-3, 0, Pick(style.Racks), Pick(district.SurplusStock));
                        Put(-3, 1, Pick(style.Racks), Pick(district.SurplusStock));
                    }
                    var inspectionRow = secureStock ? 2 : 1;
                    Put(0, inspectionRow, district.Counter, Pick(style.Parts));
                    Sit(1, inspectionRow, district.Stool, secureStock ? -side : -back);
                }
                if (secureStock)
                {
                    for (var x = -edge; x < -2; x++)
                    {
                        if (x != -3 || edge < 5)
                            Put(x, 1, _roomWall);
                        for (var y = 2; y <= rear; y++)
                            Floors[origin + Lot(x, y)] = style.Receiving;
                    }
                    for (var y = 2; y <= rear; y++)
                    {
                        Put(-1, y, _roomWall);
                        Floors[origin + Lot(-2, y)] = style.Receiving;
                        Floors[origin + Lot(2, y)] = style.Aisle;
                    }
                    var stockDoor = Lot(-2, 1);
                    Passage(room, stockDoor.X, stockDoor.Y, style.OfficeDoor, back.X != 0);
                    for (var x = -2; x <= edge; x++)
                        Floors[origin + Lot(x, 1)] = style.Aisle;
                }
                break;

            case Tenant.Pub:
            {
                var end = edge - 1;
                var barStart = 2 - edge;
                var screen = end - 1;
                var snug = depth >= 4 && !CornerShop(center, along, width);
                for (var x = barStart; x <= end; x++)
                {
                    var wrap = alternate && depth == 3 && x == end && end == 2;
                    Put(wrap ? end - 1 : x, wrap ? 1 : 0,
                        district.Counter, x % 2 == 0 ? district.Barware : (EntProtoId?) null);
                    if (x >= 0 && x % 2 == 0 && x < end)
                        Sit(snug && x == screen ? x - 1 : x, -1, district.Stool, back);
                }
                if (end != 2 || depth >= 4)
                    Put(end, 1, district.Counter, district.Barware);
                Put(-edge, rear, district.Fridge);
                for (var x = 1 - edge; x <= 0; x++)
                    Put(x, rear, x == 1 - edge ? district.Pantry : district.Counter, x == 1 - edge ? (EntProtoId?) null : district.Barware);
                Put(edge, rear, district.Bin);
                if (edge >= 4)
                    Put(-edge, front, Pick(style.Plants));
                if (depth >= 4)
                {
                    var boothRow = alternate ? front + 1 : front;
                    Put(end, boothRow, Pick(style.Desks), district.TabletopGames);
                    if (alternate)
                    {
                        Sit(end, boothRow + 1, district.LoungeChair, -back);
                        Sit(end, boothRow - 1, district.LoungeChair, back);
                    }
                    else
                    {
                        Sit(edge, front, district.LoungeChair, -side);
                        Sit(end - 1, front, district.LoungeChair, side);
                    }
                    if (edge >= 5)
                    {
                        Put(-edge, -1, Pick(style.Desks), district.Barware);
                        Sit(-edge, 0, district.Chair, -back);
                        Sit(-edge, -2, district.Chair, back);
                    }
                }
                if (snug)
                {
                    for (var y = front + 2; y < 0; y++)
                        Put(screen, y, _roomWall);
                    for (var x = -edge; x <= edge; x++)
                    for (var y = front; y <= rear; y++)
                    {
                        Floors[origin + Lot(x, y)] = y < 0 && x >= screen ? district.Booth :
                            y > 0 && x < 2 ? district.Kitchen : district.Parquet;
                    }
                }
                AddContent(snug ? -edge : 0, 1, style.Mat, Facing(-back));
                break;
            }

            case Tenant.Arcade:
                var arcadePockets = edge >= 4 && depth >= 4 && !CornerShop(center, along, width);
                var loungeRow = rear - 2;
                if (arcadePockets)
                {
                    for (var x = -edge; x <= edge; x++)
                    for (var y = front + 2; y <= rear; y++)
                    {
                        Floors[origin + Lot(x, y)] = x <= 1 - edge || x >= edge - 1 && y > loungeRow ? district.Border :
                            x is >= -2 and <= 0 && y >= loungeRow - 1 && y < rear ? district.Lounge :
                            x >= edge - 2 && y < loungeRow ? district.ReadingRoom : district.Concourse;
                    }
                    Put(-edge, 0, _roomWall);
                    Put(edge, loungeRow, _roomWall);
                }
                for (var y = front + 1; y < rear; y++)
                {
                    var across = arcadePockets && edge == 4 && y >= loungeRow;
                    if (y == 0 && depth >= 4)
                        Put(arcadePockets ? 2 - edge : -edge, y, district.Bin);
                    else
                        Sit(across ? edge : -edge, across ? y + 1 : y, Pick(district.ArcadeCabinets), across ? -side : side);
                }
                Put(-edge, rear, district.Vending);
                if (edge >= 5)
                    Put(arcadePockets ? 0 : edge, rear, district.Bookshelf);
                var tables = depth >= 4 ? 2 : 1;
                for (var i = 0; i < tables; i++)
                {
                    var y = tables == 1 ? 0 : i == 0 ? front + 2 : loungeRow;
                    var wallTable = alternate && i == 0;
                    var tableX = arcadePockets && i == 1 ? -1 : wallTable ? edge : edge - 1;
                    Put(tableX, y, Pick(style.Desks), district.TabletopGames);
                    if (wallTable)
                    {
                        Sit(edge, y - 1, district.Armchair, back);
                        Sit(edge, y + 1, district.Armchair, -back);
                    }
                    else
                    {
                        Sit(tableX + 1, y, district.Armchair, -side);
                        Sit(tableX - 1, y, district.Armchair, side);
                    }
                }
                if (edge >= 5)
                {
                    Put(1, front, district.Counter, Pick(style.Stationery));
                    Put(2, front, district.Counter, district.Reading);
                    Put(3, front, district.Counter, district.TabletopGames);
                    if (edge >= 7)
                        Put(edge, front, Pick(style.Plants));
                    Sit(arcadePockets ? edge : -2, rear, Pick(district.ArcadeCabinets), arcadePockets ? -side : -back);
                    Sit(arcadePockets ? edge : -3, arcadePockets ? rear - 1 : rear,
                        Pick(district.ArcadeCabinets), arcadePockets ? -side : -back);
                }
                AddContent(arcadePockets ? 2 - edge : 1 - edge, rear, style.Mat, Facing(-side));
                break;

            case Tenant.Practice:
                var screenedWard = edge >= 4 && depth >= 4 && !CornerShop(center, along, width);
                for (var y = front + 1; y <= rear; y++)
                {
                    if (y != 0)
                        Put(0, y, _roomWall);
                }
                var practiceDoor = Lot(0, 0);
                Passage(room, practiceDoor.X, practiceDoor.Y, style.OfficeDoor, side.X != 0);
                if (screenedWard)
                {
                    for (var x = 3; x <= edge; x++)
                        Put(x, 0, _roomWall);
                    if (edge >= 5)
                    {
                        for (var y = 1; y < rear - 1; y++)
                            Put(3, y, _roomWall);
                        for (var x = 3; x <= edge; x++)
                        {
                            if (x != 4)
                                Put(x, rear - 1, _roomWall);
                        }
                        var examDoor = Lot(4, rear - 1);
                        Passage(room, examDoor.X, examDoor.Y, style.OfficeDoor, back.X != 0);
                    }
                    for (var x = 1; x <= 2; x++)
                    for (var y = 0; y <= rear; y++)
                        Floors[origin + Lot(x, y)] = district.Concourse;
                    for (var x = -edge; x < -2; x++)
                    for (var y = front; y < 0; y++)
                        Floors[origin + Lot(x, y)] = district.Lounge;
                }
                Put(-1, rear, Pick(style.Filing));
                for (var x = 1 - edge; x < 0; x++)
                    Put(x, rear - 1, district.Counter, x == -1 ? Pick(style.Stationery) : (EntProtoId?) null);
                var compactPractice = edge == 3 && depth == 3;
                Sit(compactPractice ? 1 : -2, compactPractice ? 1 : rear - 2,
                    Pick(style.Chairs), compactPractice ? side : back);
                Put(-edge, front, district.Water);
                var waitingAcross = alternate && edge >= depth + 1;
                for (var y = front + 1; y < 0; y++)
                {
                    if (waitingAcross)
                        Sit(-edge + y - front, front, district.Armchair, back);
                    else if (screenedWard && y == -1)
                        Sit(1 - edge, y, district.Armchair, -back);
                    else
                        Sit(-edge, y, district.Armchair, side);
                }
                Put(edge, front, district.MedicalLocker);
                Put(edge, front + 1, district.InstrumentTable, Pick(district.Dressings));
                Sit(edge, 1, district.Bed, -side);
                Put(edge, rear, district.InstrumentTable, district.MedicalLoot);
                if (edge >= 4)
                {
                    Stores?.Dressings.Add(origin + Lot(edge, front + 1));
                    Put(1, front, district.Counter, Pick(district.Dressings));
                    Put(2, front, district.Counter, Pick(style.Stationery));
                    Sit(1, front + 1, Pick(style.Chairs), -back);
                }
                AddContent(1 - edge, 0, district.Paper);
                break;

            case Tenant.PostOffice:
            {
                var stations = width >= 6 ? 3 : 2;
                var sorting = edge >= 4 && !CornerShop(center, along, width);
                var screened = sorting && depth >= 4;
                var packingRow = depth >= 4 && (screened || !alternate || edge < 5) ? -1 : 0;
                if (screened)
                {
                    for (var x = -edge; x <= -2; x++)
                    {
                        Put(x, 0, _roomWall);
                        for (var y = front + 2; y < 0; y++)
                            Floors[origin + Lot(x, y)] = district.WorkPad;
                    }
                    for (var y = 0; y <= rear; y++)
                        Floors[origin + Lot(-1, y)] = district.Concourse;
                    for (var x = 1; x <= stations; x++)
                        Floors[origin + Lot(x, -1)] = district.Border;

                    var nearJamb = Lot(0, 0);
                    var farJamb = Lot(stations + 1, 0);
                    Reserve(room, origin + nearJamb);
                    Reserve(room, origin + farJamb);
                    Window(nearJamb.X, nearJamb.Y);
                    Window(farJamb.X, farJamb.Y);
                }
                else if (edge >= 4 && depth >= 4)
                {
                    for (var x = -edge; x <= 2 - edge; x++)
                        Floors[origin + Lot(x, -1)] = district.WorkPad;
                    for (var x = 1; x <= stations; x++)
                        Floors[origin + Lot(x, -1)] = district.Border;
                    for (var x = 1 - edge; x < edge; x++)
                        Floors[origin + Lot(x, 2)] = style.Aisle;
                    for (var y = 3; y <= rear; y++)
                        Floors[origin + Lot(2, y)] = style.Aisle;
                }

                for (var x = 1; x <= stations; x++)
                    Put(x, 0, district.Counter, district.PostalSupplies);
                if (width >= 6 && depth >= 4)
                    Put(stations, 1, district.Counter, district.PostalSupplies);
                Sit(1, 1, Pick(style.Chairs), -back);

                var packing = Pick(style.Desks);
                Put(-edge, screened ? -1 : 0, packing, district.PostalSupplies);
                if (depth >= 4)
                {
                    if (alternate && edge >= 5)
                        Put((screened ? 3 : 2) - edge, screened ? 1 : 0, packing, Pick(style.Stationery));
                    else
                        Put(screened ? 2 - edge : -edge, screened ? rear - 2 : -1, packing, Pick(style.Stationery));
                }
                for (var y = 1; y < rear; y++)
                {
                    var (rackX, rackY) = edge >= 4 && y == rear - 1
                        ? (screened ? (1 - edge, rear - 2) : (0, rear))
                        : (-edge, y);
                    Put(rackX, rackY, Pick(style.Racks), district.Parcels);
                }
                Put(-edge, rear, Pick(style.Crates));
                if (!sorting && edge >= 4)
                {
                    _serviceAisles.Add((origin + Lot(0, rear), origin + Lot(-edge, rear - 1)));
                    Stores?.ParcelCrates.Add(origin + Lot(-edge, rear));
                }
                for (var x = 1 - edge; x <= -3; x++)
                    Put(x, rear, Pick(style.Racks), district.Parcels);
                if (edge >= 4)
                {
                    Put(edge, rear, Pick(style.Filing));
                    Put(edge, rear - 1, Pick(style.Filing));
                    Put(1 - edge, packingRow, packing, district.Parcels);
                }
                if (depth >= 5)
                {
                    Put(1, -2, style.EndTable, district.Reading);
                    Sit(2, -2, district.Armchair, -side);
                    Sit(1, -3, district.Armchair, back);
                }

                Sit(edge, front, district.Chair, alternate ? -side : back);
                if (width >= 5)
                {
                    if (alternate)
                        Sit(edge, front + 1, district.Chair, -side);
                    else
                        Sit(edge - 1, front, district.Chair, back);
                }
                AddContent(sorting ? -edge : 1 - edge, sorting ? rear : rear - 1, district.Paper);
                break;
            }

            case Tenant.Classroom:
            {
                var corner = CornerShop(center, along, width);
                var zoned = edge >= 4 && !corner;
                var projectLayout = depth >= 4 && !corner;
                var alcove = zoned && projectLayout;
                var studyRoom = alcove && width >= 7 && depth == 5;
                var shallow = zoned && depth == 3;
                var desk = Pick(style.Desks);
                var chair = Pick(style.Chairs);
                Put(projectLayout ? 0 : -1, shallow ? rear : rear - 1, desk, Pick(style.Stationery));
                Put(studyRoom ? -4 : shallow ? edge : alcove ? 2 - edge : projectLayout ? 1 - edge : 0,
                    zoned ? rear : rear - 1, desk, district.Reading);
                if (studyRoom)
                    Sit(-4, rear - 1, chair, back);
                else if (alcove)
                    Sit(0, rear, chair, -back);
                else if (projectLayout)
                    Sit(2 - edge, rear - 1, chair, -side);
                else
                    Sit(shallow ? -2 : -1, rear, chair, shallow ? side : -back);

                Put(-edge, rear, district.Bookshelf);
                if (width >= 6)
                    Put(studyRoom ? -edge : 1 - edge, studyRoom ? rear - 1 : rear, district.Bookshelf);
                if (depth >= 4)
                    Put(edge, rear, district.Water);

                for (var y = depth >= 5 ? -2 : 0; y <= 1; y += 3)
                for (var x = 2; x < edge; x += 3)
                {
                    var project = projectLayout && y >= 0;
                    if (studyRoom && project)
                    {
                        var inner = x == 2;
                        var groupX = inner ? 4 : 5;
                        Put(inner ? -2 : 0, 0, desk, district.Reading);
                        Put(inner ? -1 : 0, inner ? 0 : 1, desk, Pick(style.Stationery));
                        Put(groupX, 1, desk, Pick(style.Stationery));
                        Put(groupX, inner ? 0 : 2, desk, district.Reading);
                        Sit(inner ? -1 : 1, 1, chair, inner ? -back : -side);
                        Sit(inner ? 3 : 0, inner ? 1 : rear, chair, inner ? side : -back);
                        continue;
                    }

                    var paired = alternate && y < 0;
                    var partnerRow = project ? y - 1 : paired ? y + 1 : y;
                    var chairRow = project ? y : paired ? partnerRow : y - 1;
                    if (depth > 3 || x != 2)
                        Put(-x, project ? partnerRow : y, desk, district.Reading);
                    Put(paired ? -x : -x - 1, partnerRow, desk, Pick(style.Stationery));
                    Put(x, y, desk, Pick(style.Stationery));
                    Put(project || paired ? x : x + 1, partnerRow, desk, district.Reading);
                    Sit(project ? -x : -x - 1, chairRow, chair, project ? -back : paired ? side : back);
                    Sit(project ? x - 1 : x + 1, chairRow, chair, project ? side : paired ? -side : back);
                }

                if (zoned)
                {
                    var dropX = shallow ? -1 : 0;
                    Put(dropX, front + 2, district.CoatRack);
                    Put(dropX + 1, front + 2, style.EndTable);
                    if (studyRoom)
                    {
                        for (var x = -edge; x <= edge; x++)
                        for (var y = front; y <= rear; y++)
                            Floors[origin + Lot(x, y)] = x < -3 && y > 0 ? district.Study :
                                x is >= 3 and <= 5 && y is >= 0 and <= 2 ? district.ReadingRoom : district.Boards;

                        for (var x = -edge; x < -4; x++)
                            Put(x, 0, _roomWall);
                        Put(-3, 0, _roomWall);
                        for (var y = 1; y <= rear; y++)
                        {
                            if (y != 2)
                                Put(-3, y, _roomWall);
                        }
                        var pane = Lot(-4, 0);
                        Reserve(room, origin + pane);
                        Window(pane.X, pane.Y);
                        var studyDoor = Lot(-3, 2);
                        Passage(room, studyDoor.X, studyDoor.Y, style.OfficeDoor, side.X != 0);

                        Put(-edge, 1, style.EndTable, district.Paper);
                        Sit(1 - edge, 1, district.Armchair, -side);
                        LooseFiles(Lot(-edge, 2));
                        AddContent(1 - edge, 2, district.Paper);

                        Sit(3, 0, style.FoldingChair, side);
                        Put(4, rear, style.Filing[0]);
                        LooseFiles(Lot(5, 0));
                        LooseFiles(Lot(6, 0));
                        Put(-1, rear - 1, style.EndTable);
                        Sit(-1, rear, district.Stool, -back);
                        break;
                    }
                    if (alcove)
                    {
                        for (var x = edge == 6 ? 1 - edge : -edge; x <= (edge >= 6 ? 2 : 1) - edge; x++)
                            Put(x, rear - 2, _roomWall);
                        Sit(3 - edge, rear, district.Armchair, -side);
                    }
                    else if (edge >= 5)
                        Sit(edge - 1, rear, district.Armchair, side);
                    else
                        Sit(edge, rear - 1, district.Armchair, back);
                    Put(alcove ? edge : 0, alcove ? rear - 1 : rear, style.EndTable, district.Paper);

                    for (var x = -edge; x <= edge; x++)
                    for (var y = front + 2; y <= rear; y++)
                    {
                        if (y == front + 2 && x >= dropX - 1 && x <= dropX + 1)
                            Floors[origin + Lot(x, y)] = district.Matting;
                        else if (y >= rear - 1)
                            Floors[origin + Lot(x, y)] = (alcove && x <= 3 - edge) || (shallow && x >= 3)
                                ? district.ReadingRoom
                                : x is >= -2 and <= 0 ? district.Boards : district.Concourse;
                    }
                }
                else
                {
                    if (projectLayout)
                    {
                        for (var x = -edge; x <= edge; x++)
                        {
                            Floors[origin + Lot(x, rear - 2)] = district.Concourse;
                            if (x is >= 0 and <= 1)
                                continue;
                            var finish = x < 0 ? district.ReadingRoom : district.Concourse;
                            Floors[origin + Lot(x, rear - 1)] = finish;
                            Floors[origin + Lot(x, rear)] = finish;
                        }
                    }
                    AddContent(projectLayout ? 0 : -1, projectLayout ? rear : rear - 2, district.Paper);
                }
                break;
            }

            case Tenant.Florist:
            {
                var propagation = width >= 5 && depth >= 4 && !CornerShop(center, along, width);
                var tightWrap = alternate && edge >= 5 && depth >= 4 && (!propagation || depth == 4);
                var salesIsland = propagation && edge >= 6 && rear >= 4;
                var shallowWrap = depth == 3 && width >= 6;
                if (shallowWrap)
                {
                    for (var x = 2 - edge; x <= edge; x++)
                        Floors[origin + Lot(x, 1)] = style.Aisle;
                    for (var x = 2 - edge; x <= 3 - edge; x++)
                    {
                        Floors[origin + Lot(x, 0)] = district.Boards;
                        Floors[origin + Lot(x, rear)] = district.WorkPad;
                    }
                }
                if (propagation)
                {
                    for (var x = -edge; x <= edge; x++)
                    for (var y = front + 2; y <= rear; y++)
                    {
                        Floors[origin + Lot(x, y)] = y switch
                        {
                            >= 2 when x <= 1 - edge => district.WorkPad,
                            >= -1 and <= 1 when x <= 1 - edge => district.Kitchen,
                            <= 1 when x >= edge - 3 => district.Market,
                            _ => district.Concourse,
                        };
                    }

                    var screen = 2 - edge;
                    Put(screen, 1, _roomWall);
                    var pane = Lot(screen, 2);
                    Reserve(room, origin + pane);
                    Window(pane.X, pane.Y);
                    var entrance = Lot(screen, 3);
                    Passage(room, entrance.X, entrance.Y, district.GlassDoor, side.X != 0);
                    if (rear > 3)
                        Put(screen, rear, _roomWall);
                }

                Put(-edge, 0, district.Counter, district.GardenSupplies);
                Put(-edge, 1, district.Counter, district.GardenSupplies);
                if (width >= 5)
                    Put(1 - edge, 1, district.Counter, district.GardenSupplies);
                Put(-edge, front, Pick(style.Plants));
                Put(edge, front, Pick(style.Plants));
                if (width >= 5)
                    Put(edge - (salesIsland ? 1 : tightWrap ? 3 : 2), front, Pick(style.Plants));
                Put(edge, salesIsland ? front + 2 : front + 1, Pick(style.Plants));
                var displayX = alternate && edge >= 5 && depth >= 4 ? edge - 1 : 1;
                var flowerRow = alternate ? -1 : 0;
                if (propagation && flowerRow - 1 > front + 1)
                    displayX = edge - 2;
                Put(displayX, flowerRow - 1, Pick(style.Plants));
                Put(displayX, flowerRow, style.EndTable, district.GardenSupplies);
                Put(edge, rear, Pick(style.Racks), district.GardenSupplies);
                if (width >= 6)
                {
                    var nookRack = propagation && rear > 3;
                    Put(nookRack ? -edge : edge - 1, nookRack ? rear - 1 : rear, Pick(style.Racks), district.GardenSupplies);
                }
                if (depth >= 4)
                {
                    Put(-edge, rear, Pick(style.Plants));
                    Put(-edge, -1, district.Counter, district.GardenSupplies);
                    var returnX = displayX == 1 ? 2 : displayX - 1;
                    if (propagation || tightWrap)
                        Put(returnX, flowerRow, Pick(style.Plants));
                    else
                        Put(displayX, flowerRow + 1, Pick(style.Plants));
                }
                if (width >= 6)
                {
                    for (var y = front + 2; y <= 1; y++)
                    {
                        var (plantX, plantY) = (tightWrap, y) switch
                        {
                            (_, -2) when salesIsland => (0, -1),
                            (_, -1) when salesIsland => (0, 0),
                            (_, 0) when salesIsland => (1, 0),
                            (_, 1) when salesIsland => (1, 1),
                            (true, -1) => (0, rear),
                            (true, 0) => (edge - 1, 1),
                            (_, 1) when shallowWrap => (3 - edge, rear),
                            _ => (edge, y),
                        };
                        Put(plantX, plantY, Pick(style.Plants));
                    }
                    Put(2 - edge, front, Pick(style.Plants));
                    Put(2 - edge, front + 1, style.FoldingTable, district.GardenSupplies);
                }
                if (salesIsland)
                {
                    for (var x = 0; x < edge - 3; x++)
                    for (var y = -1; y <= 1; y++)
                        Floors[origin + Lot(x, y)] = district.Market;
                    for (var x = -3; x <= -1; x++)
                    for (var y = 0; y <= 1; y++)
                        Floors[origin + Lot(x, y)] = district.WorkPad;

                    Put(-3, 0, style.FoldingTable);
                    Put(-2, 0, style.FoldingTable, district.Paper);
                    Put(-3, 1, style.EndTable);
                    Sit(-2, 1, district.Stool, -back);
                }
                AddContent(1 - edge, -1, style.Mat, Facing(-side));
                break;
            }
        }
    }
}
