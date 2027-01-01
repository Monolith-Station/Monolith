using Content.Shared._Mono.Expeditions;
using Robust.Shared.Prototypes;

namespace Content.Server._Mono.Expeditions;

internal sealed partial class WarehousePlan
{
    private void Crossroads(FreightDistrictDunGen district, int[] columns, int[] rows, HashSet<Vector2i> occupied)
    {
        var skip = random.Next(8);
        var first = random.Next(2);

        for (var quadrant = 0; quadrant < 4; quadrant++)
        {
            if (quadrant == skip)
                continue;

            var x = (quadrant & 1) * 2;
            var y = (quadrant >> 1) * 2;
            for (var attempt = 0; attempt < 40; attempt++)
            {
                var horizontal = random.Next(2) == 0;
                var streets = horizontal ? rows : columns;
                var crossings = horizontal ? columns : rows;
                var block = (horizontal ? x : y) + random.Next(2);
                var low = crossings[block] + 6;
                var high = crossings[block + 1] - 6;
                if (low > high)
                    continue;

                var bank = random.Next(3);
                var street = streets[(horizontal ? y : x) + bank];
                var side = bank == 0 ? 1 : bank == 2 ? -1 : random.Next(2) * 2 - 1;
                var position = random.Next(low, high + 1);
                var center = horizontal ? At(position, street) : At(street, position);
                var along = horizontal ? new Vector2i(1, 0) : new Vector2i(0, 1);
                var outward = horizontal ? new Vector2i(0, side) : new Vector2i(side, 0);
                if (!ClearRun(center, along, outward))
                    continue;

                var forward = along * (horizontal ? -side : side);
                var curb = center + outward * 2;
                var heading = Angle.FromDegrees(horizontal ? 90 * side : side > 0 ? 0 : 180);
                if ((quadrant + first) % 2 == 0)
                {
                    Decorate(curb - forward * 2, style.Cone);
                    Decorate(curb + outward, style.Bricks);
                    Decorate(curb, style.Rubble);
                    Decorate(curb + forward * 2, style.Cone);
                    Markings.Add((curb - forward, Pick(style.Grime), heading));
                    occupied.Add(curb - forward);
                    Markings.Add((curb + forward, Pick(style.Pebbles), heading));
                    occupied.Add(curb + forward);
                }
                else
                {
                    if (occupied.Contains(center) || occupied.Contains(center - forward))
                        continue;
                    Markings.Add((center, district.SkidStart, heading));
                    Markings.Add((center - forward, district.SkidEnd, heading));
                    occupied.Add(center);
                    occupied.Add(center - forward);
                    Decorate(curb, style.Pallet);
                    Decorate(curb + outward, Pick(style.Packing));
                    Decorate(curb + forward, district.Paper);
                    Decorate(curb + forward * 2 + outward, Pick(style.OfficeClutter));
                }
                break;
            }
        }

        bool Road(Vector2i tile) => Floors.GetValueOrDefault(tile) == style.Road && !Fixtures.ContainsKey(tile);

        bool SidewalkClear(Vector2i tile) => Floors.GetValueOrDefault(tile) == style.Hardstand &&
            !occupied.Contains(tile) && !Fixtures.ContainsKey(tile) && !Dungeon.AllTiles.Contains(tile) &&
            !Dungeon.CorridorExteriorTiles.Contains(tile);

        bool ClearRun(Vector2i center, Vector2i along, Vector2i outward)
        {
            for (var i = -2; i <= 2; i++)
            {
                var tile = center + along * i;
                if (!Road(tile) || !Road(tile - outward) || !Road(tile + outward) ||
                    Floors.GetValueOrDefault(tile - outward * 2) == style.Road ||
                    !SidewalkClear(tile + outward * 2) || !SidewalkClear(tile + outward * 3))
                    return false;

                if (Math.Abs(i) > 1)
                    continue;

                for (var offset = 4; offset <= 6; offset++)
                {
                    var apron = tile + outward * offset;
                    if (occupied.Contains(apron) || Dungeon.Entrances.Contains(apron))
                        return false;
                }
            }

            return true;
        }

        void Decorate(Vector2i tile, EntProtoId prototype)
        {
            if (occupied.Add(tile))
                Contents.Add((tile, prototype, Angle.Zero));
        }
    }
}
