using Content.Shared._Mono.Expeditions;
using Robust.Shared.Prototypes;

namespace Content.Server._Mono.Expeditions;

internal sealed partial class WarehousePlan
{
    internal Dictionary<Vector2i, Vector2i>? BellCords;

    private void Tenements(FreightDistrictDunGen district, Vector2i center)
    {
        for (var x = -10; x <= 10; x++)
        for (var y = -8; y <= 8; y++)
        {
            var walk = Math.Abs(x) <= 1 || Math.Abs(x) >= 9 || Math.Abs(y) >= 7;
            Floors.TryAdd(At(center.X + x, center.Y + y), walk ? style.Hardstand : style.Yard);
        }

        var dorm = random.Next(2) == 0 ? -1 : 1;
        var back = random.Next(2) == 0 ? -1 : 1;
        var supplies = Raid?.Supplies;
        var cacheInBunks = random.Next(2) == 0;
        Vector2i bellTile = default;
        Vector2i cacheTile = default;
        for (var side = -1; side <= 1; side += 2)
        {
            var bunks = side == dorm;
            var x = center.X + 5 * side;
            var y = center.Y + random.Next(-1, 2);
            var room = Shell(x - 3, x + 3, y - 4, y + 4, bunks ? district.Quarters : district.Canteen, PickWall(district.HousingWalls));
            Cover(room.Bounds, bunks ? DistrictPlace.Shelter : DistrictPlace.Building);

            Vector2i Lot(int u, int v) => new(x + u * side, y + v * back);

            void Open(int u, int v, int dx, int dy)
            {
                var tile = Lot(u, v);
                Opening(room, tile.X, tile.Y, dx, dy);
            }

            void Prop(int u, int v, EntProtoId item, bool turn = false)
            {
                var tile = Lot(u, v);
                Add(tile.X, tile.Y, item, turn);
            }

            void Put(int u, int v, EntProtoId item, EntProtoId? top = null)
            {
                var tile = Lot(u, v);
                Place(room, tile.X, tile.Y, item);
                if (top is { } prop)
                    Add(tile.X, tile.Y, prop);
            }

            var entry = random.Next(-1, 2);
            var alley = random.Next(-1, 1);
            Open(entry, -4, 0, back);
            Open(-entry, 4, 0, -back);
            Open(-3, alley, side, 0);
            if (!bunks)
                Open(-3, alley + 1, side, 0);
            Prop(entry, -4, style.OfficeDoor);
            Prop(entry, -3, style.Mat);
            var lip = Angle.FromDegrees(back > 0 ? 0 : 180);
            Markings.Add((origin + Lot(entry, -5), district.Threshold, lip));
            Markings.Add((origin + Lot(-entry, 5), district.Threshold, lip + Angle.FromDegrees(180)));
            Markings.Add((origin + Lot(-4, alley), district.Threshold, Angle.FromDegrees(-90 * side)));

            for (var row = -2; row <= 2; row += 4)
            {
                var pane = Lot(3, row);
                Window(pane.X, pane.Y);
            }

            if (bunks)
            {
                for (var u = -2; u <= -1; u++)
                for (var v = 1; v <= 3; v++)
                    Floors[origin + Lot(u, v)] = district.Booth;

                Put(0, 0, _roomWall);
                Put(random.Next(2) == 0 ? -1 : 1, 0, _roomWall);
                Put(2, 0, _roomWall);
                var bed = random.Next(2) == 0 ? district.Bunk : district.SingleBed;
                Put(2, -2, bed);
                Put(2, 2, bed);
                var dispatch = cacheInBunks ? Shared?.BunkDispatch : Shared?.PantryDispatch;
                Put(-2, -2, district.Dresser, supplies == null ? null : dispatch);
                if (Shared?.MusterBell is { } bell)
                {
                    Prop(0, 0, bell, back < 0);
                    bellTile = origin + Lot(0, 0);
                }

                Put(2, 3, supplies != null && cacheInBunks ? district.EvacuationFootlocker : district.Footlocker);
                if (cacheInBunks)
                    cacheTile = origin + Lot(2, 3);
                if (random.Next(2) == 0)
                    Put(-2, 2, bed);
                else
                    Put(-2, 2, style.EndTable, district.Towel);
                Put(2, -3, district.CoatRack);
                Put(2, -1, style.EndTable);
                var stool = Lot(-1, 2);
                Dungeon.CorridorExteriorTiles.Add(origin + stool);
                Seat(room, stool.X, stool.Y, district.Stool, false);
                Prop(-2, -3, style.Lamp, back > 0);
                Prop(-2, 3, style.Lamp, back < 0);
                if (random.Next(2) == 0)
                {
                    Prop(1, 2, supplies != null && cacheInBunks ? district.EvacuationPacking : district.Paper);
                    Prop(1, 1, Pick(style.OfficeClutter));
                }
                else
                    Prop(-1, -2, district.Towel);
            }
            else
            {
                for (var u = -2; u <= 2; u++)
                for (var v = 1; v <= 3; v++)
                    Floors[origin + Lot(u, v)] = district.Kitchen;

                Markings.Add((origin + Lot(-2, 1), district.Drain, lip));
                Markings.Add((origin + Lot(-4, alley + 1), district.Threshold, Angle.FromDegrees(-90 * side)));
                Put(-2, 2, district.Water);
                Put(0, 2, style.EndTable);
                Put(2, 0, _roomWall);
                var cacheInPantry = supplies != null && !cacheInBunks;
                Put(2, 1, cacheInPantry ? district.EvacuationCabinet : district.Pantry);
                if (cacheInPantry)
                    cacheTile = origin + Lot(2, 1);
                Put(2, 2, district.Counter, supplies ?? district.Rations);
                Put(2, 3, district.Counter, supplies == null ? Pick(district.Dishes) : (EntProtoId?) null);
                Put(2, -1, style.FoldingTable, Pick(style.Drinks));
                Put(1, -1, style.FoldingTable);
                var chair = Lot(1, 0);
                Dungeon.CorridorExteriorTiles.Add(origin + chair);
                Seat(room, chair.X, chair.Y, district.EvacuationChair, back < 0);
                var stool = Lot(0, -1);
                Dungeon.CorridorExteriorTiles.Add(origin + stool);
                Seat(room, stool.X, stool.Y, district.Stool, false);
                Put(-2, -2, district.Bin);
                Prop(-2, -4, style.NoticeBoard);
                Prop(2, -3, style.Lamp, back > 0);
                Prop(-2, 3, style.Lamp, back < 0);
                if (random.Next(2) == 0)
                {
                    Markings.Add((origin + Lot(1, -2), district.Spill, Angle.Zero));
                    var cup = Lot(0, -2);
                    Contents.Add((origin + cup, district.CanteenCup, Angle.FromDegrees(90 * side)));
                }
                else
                {
                    if (cacheInPantry)
                        Prop(-1, 2, district.EvacuationPacking);
                    else
                        Prop(-1, 2, Pick(style.Packing));
                    Prop(-1, 1, district.Paper);
                }

                var light = Lot(3, -5);
                Fixtures.Add(At(light.X, light.Y), style.LightPost);
                Prop(2, -5, style.Cone);
                Prop(-2, 5, Pick(style.Refuse));
            }
        }

        if (supplies != null && Shared?.MusterBell != null)
            (BellCords ??= new()).Add(cacheTile, bellTile);
    }
}
