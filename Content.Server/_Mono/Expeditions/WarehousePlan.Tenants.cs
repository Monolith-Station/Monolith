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
                for (var y = front + 1; y <= rear; y++)
                {
                    if (y is -1 or 1)
                    {
                        var pane = Lot(-1, y);
                        Window(pane.X, pane.Y);
                    }
                    else if (y != 0)
                        Put(-1, y, district.Partition);
                }
                AddContent(-1, 0, district.GlassDoor, side.X == 0 ? Angle.Zero : Angle.FromDegrees(90));
                for (var y = -1; y <= 1; y++)
                    Markings.Add((origin + Lot(0, y), style.Stripe, Facing(-side)));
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
                Put(edge, coldStorageAtRear ? front : rear, Pick(style.Cabinets));
                Put(edge, rear - 1, district.InstrumentTable, district.LabEquipment);
                Put(0, rear, district.InstrumentTable, Pick(district.LabSalvage));
                if (depth >= 4)
                {
                    var benchX = alternate ? edge : 1;
                    var benchY = alternate ? front + 2 : -1;
                    var benchStep = alternate ? -1 : 1;
                    Put(benchX, benchY, Pick(style.Benches), Pick(district.LabSalvage));
                    Put(benchX + benchStep, benchY, Pick(style.Benches), Pick(style.Stationery));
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
                Markings.Add((origin + Lot(1, rear), district.Drain, Facing(-back)));
                AddContent(1 - edge, rear, district.Paper);
                break;

            case Tenant.Surplus:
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
                Put(-1, rear, Pick(style.Cabinets));
                Put(edge, rear, district.Locker);
                Put(edge, front, Pick(style.Racks), Pick(district.SurplusStock));
                if (depth >= 4)
                {
                    Put(edge, front + 1, Pick(style.Racks), Pick(district.SurplusStock));
                    Put(-edge, rear - 1, style.Pallet, district.Ammunition);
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
                    Put(0, 1, district.Counter, Pick(style.Parts));
                    Sit(1, 1, district.Stool, -back);
                }
                break;

            case Tenant.Pub:
                var end = edge - 1;
                for (var x = 2 - edge; x <= end; x++)
                {
                    var wrap = alternate && depth == 3 && x == end && end == 2;
                    Put(wrap ? end - 1 : x, wrap ? 1 : 0,
                        district.Counter, x % 2 == 0 ? district.Barware : (EntProtoId?) null);
                    if (x >= 0 && x % 2 == 0 && x < end)
                        Sit(x, -1, district.Stool, back);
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
                AddContent(0, 1, style.Mat, Facing(-back));
                break;

            case Tenant.Arcade:
                for (var y = front + 1; y < rear; y++)
                {
                    if (y == 0 && depth >= 4)
                        Put(-edge, y, district.Bin);
                    else
                        Sit(-edge, y, Pick(district.ArcadeCabinets), side);
                }
                Put(-edge, rear, district.Vending);
                if (edge >= 5)
                    Put(edge, rear, district.Bookshelf);
                var tables = depth >= 4 ? 2 : 1;
                for (var i = 0; i < tables; i++)
                {
                    var y = tables == 1 ? 0 : i == 0 ? front + 2 : rear - 2;
                    var wallTable = alternate && i == 0;
                    Put(wallTable ? edge : edge - 1, y, Pick(style.Desks), district.TabletopGames);
                    if (wallTable)
                    {
                        Sit(edge, y - 1, district.Armchair, back);
                        Sit(edge, y + 1, district.Armchair, -back);
                    }
                    else
                    {
                        Sit(edge, y, district.Armchair, -side);
                        Sit(edge - 2, y, district.Armchair, side);
                    }
                }
                if (edge >= 5)
                {
                    Put(1, front, district.Counter, Pick(style.Stationery));
                    Put(2, front, district.Counter, district.Reading);
                    Put(3, front, district.Counter, district.TabletopGames);
                    if (edge >= 7)
                        Put(edge, front, Pick(style.Plants));
                    Sit(-2, rear, Pick(district.ArcadeCabinets), -back);
                    Sit(-3, rear, Pick(district.ArcadeCabinets), -back);
                }
                AddContent(1 - edge, rear, style.Mat, Facing(-side));
                break;

            case Tenant.Practice:
                for (var y = front + 1; y <= rear; y++)
                {
                    if (y != 0)
                        Put(0, y, district.Partition);
                }
                AddContent(0, 0, style.OfficeDoor, side.X == 0 ? Angle.Zero : Angle.FromDegrees(90));
                Put(-1, rear, Pick(style.Filing));
                for (var x = 1 - edge; x < 0; x++)
                    Put(x, rear - 1, district.Counter, x == -1 ? Pick(style.Stationery) : (EntProtoId?) null);
                Sit(-2, rear, Pick(style.Chairs), -back);
                Put(-edge, front, district.Water);
                var waitingAcross = alternate && edge >= depth + 1;
                for (var y = front + 1; y < 0; y++)
                {
                    if (waitingAcross)
                        Sit(-edge + y - front, front, district.Armchair, back);
                    else
                        Sit(-edge, y, district.Armchair, side);
                }
                Put(edge, front, district.MedicalLocker);
                Put(edge, front + 1, district.InstrumentTable, Pick(district.Dressings));
                Sit(edge, 1, district.Bed, -side);
                Put(edge, rear, district.InstrumentTable, district.MedicalLoot);
                if (edge >= 4)
                {
                    Put(1, front, district.Counter, Pick(district.Dressings));
                    Put(2, front, district.Counter, Pick(style.Stationery));
                    Sit(1, front + 1, Pick(style.Chairs), -back);
                }
                AddContent(1 - edge, 0, district.Paper);
                break;

            case Tenant.PostOffice:
                var stations = width >= 6 ? 3 : 2;
                for (var x = 1; x <= stations; x++)
                    Put(x, 0, district.Counter, district.PostalSupplies);
                if (width >= 6 && depth >= 4)
                    Put(stations, 1, district.Counter, district.PostalSupplies);
                Sit(1, 1, Pick(style.Chairs), -back);

                var packing = Pick(style.Desks);
                Put(-edge, 0, packing, district.PostalSupplies);
                if (depth >= 4)
                {
                    if (alternate && edge >= 5)
                        Put(2 - edge, 0, packing, Pick(style.Stationery));
                    else
                        Put(-edge, -1, packing, Pick(style.Stationery));
                }
                for (var y = 1; y < rear; y++)
                    Put(-edge, y, Pick(style.Racks), district.Parcels);
                Put(-edge, rear, Pick(style.Crates));
                for (var x = 1 - edge; x <= -3; x++)
                    Put(x, rear, Pick(style.Racks), district.Parcels);
                if (edge >= 4)
                {
                    Put(edge, rear, Pick(style.Filing));
                    Put(edge, rear - 1, Pick(style.Filing));
                    Put(-edge + 1, 0, packing, district.Parcels);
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
                AddContent(1 - edge, rear - 1, district.Paper);
                break;

            case Tenant.Classroom:
                var desk = Pick(style.Desks);
                var chair = Pick(style.Chairs);
                Put(-1, rear - 1, desk, Pick(style.Stationery));
                Put(0, rear - 1, desk, district.Reading);
                Sit(-1, rear, chair, -back);
                Put(-edge, rear, district.Bookshelf);
                if (width >= 6)
                    Put(1 - edge, rear, district.Bookshelf);
                if (depth >= 4)
                    Put(edge, rear, district.Water);

                for (var y = depth >= 5 ? -2 : 0; y <= 1; y += 3)
                for (var x = 2; x < edge; x += 3)
                {
                    var paired = alternate && y < 0;
                    var partnerRow = paired ? y + 1 : y;
                    var chairRow = paired ? partnerRow : y - 1;
                    if (depth > 3 || x != 2)
                        Put(-x, y, desk, district.Reading);
                    Put(paired ? -x : -x - 1, partnerRow, desk, Pick(style.Stationery));
                    Put(x, y, desk, Pick(style.Stationery));
                    Put(paired ? x : x + 1, partnerRow, desk, district.Reading);
                    Sit(-x - 1, chairRow, chair, paired ? side : back);
                    Sit(x + 1, chairRow, chair, paired ? -side : back);
                }
                AddContent(-1, rear - 2, district.Paper);
                break;

            case Tenant.Florist:
                Put(-edge, 0, district.Counter, district.GardenSupplies);
                Put(-edge, 1, district.Counter, district.GardenSupplies);
                if (width >= 5)
                    Put(1 - edge, 1, district.Counter, district.GardenSupplies);
                Put(-edge, front, Pick(style.Plants));
                Put(edge, front, Pick(style.Plants));
                if (width >= 5)
                    Put(edge - 1, front, Pick(style.Plants));
                Put(edge, front + 1, Pick(style.Plants));
                var displayX = alternate && edge >= 5 && depth >= 4 ? edge - 1 : 1;
                var flowerRow = alternate ? -1 : 0;
                Put(displayX, flowerRow - 1, Pick(style.Plants));
                Put(displayX, flowerRow, style.EndTable, district.GardenSupplies);
                Put(edge, rear, Pick(style.Racks), district.GardenSupplies);
                if (width >= 6)
                    Put(edge - 1, rear, Pick(style.Racks), district.GardenSupplies);
                if (depth >= 4)
                {
                    Put(-edge, rear, Pick(style.Plants));
                    Put(-edge, -1, district.Counter, district.GardenSupplies);
                    Put(displayX, flowerRow + 1, Pick(style.Plants));
                }
                if (width >= 6)
                {
                    for (var y = front + 2; y <= 1; y++)
                        Put(edge, y, Pick(style.Plants));
                    Put(2 - edge, front, Pick(style.Plants));
                    Put(2 - edge, front + 1, style.FoldingTable, district.GardenSupplies);
                }
                AddContent(1 - edge, -1, style.Mat, Facing(-side));
                break;
        }
    }
}
