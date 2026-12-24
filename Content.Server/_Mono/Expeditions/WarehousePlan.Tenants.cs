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
        Vector2i Lot(int x, int y) => center + side * x + back * y;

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
            Contents.Add((tile, chair, Angle.FromDegrees(facing.X != 0 ? 90 * facing.X : facing.Y > 0 ? 180 : 0)));
        }

        for (var x = -edge; x <= edge; x++)
        for (var y = front; y <= rear; y++)
        {
            Floors[origin + Lot(x, y)] = tenant switch
            {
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
                    Put(-edge, -1, packing, Pick(style.Stationery));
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

                Sit(edge, front, district.Chair, back);
                if (width >= 5)
                    Sit(edge - 1, front, district.Chair, back);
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
                    if (depth > 3 || x != 2)
                        Put(-x, y, desk, district.Reading);
                    Put(-x - 1, y, desk, Pick(style.Stationery));
                    Put(x, y, desk, Pick(style.Stationery));
                    Put(x + 1, y, desk, district.Reading);
                    Sit(-x - 1, y - 1, chair, back);
                    Sit(x + 1, y - 1, chair, back);
                }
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
                Put(1, -1, Pick(style.Plants));
                Put(1, 0, style.EndTable, district.GardenSupplies);
                Put(edge, rear, Pick(style.Racks), district.GardenSupplies);
                if (width >= 6)
                    Put(edge - 1, rear, Pick(style.Racks), district.GardenSupplies);
                if (depth >= 4)
                {
                    Put(-edge, rear, Pick(style.Plants));
                    Put(-edge, -1, district.Counter, district.GardenSupplies);
                    Put(1, 1, Pick(style.Plants));
                }
                if (width >= 6)
                {
                    for (var y = front + 2; y <= 1; y++)
                        Put(edge, y, Pick(style.Plants));
                    Put(2 - edge, front, Pick(style.Plants));
                    Put(2 - edge, front + 1, style.FoldingTable, district.GardenSupplies);
                }
                break;
        }
    }
}
