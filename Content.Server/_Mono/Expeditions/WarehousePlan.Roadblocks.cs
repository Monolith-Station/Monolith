using Content.Shared._Mono.Expeditions;
using Robust.Shared.Prototypes;

namespace Content.Server._Mono.Expeditions;

internal sealed partial class WarehousePlan
{
    private void Roadblocks(FreightDistrictDunGen district, HashSet<Vector2i> occupied)
    {
        var placed = 0;
        var first = Math.Abs(_columns[0] + _columns[2] + _rows[^1] + _rows[3]) % 4;
        for (var i = 0; i < 4 && placed < district.Roadblocks; i++)
        {
            var side = first ^ i;
            var vertical = side < 2;
            var sign = (side & 1) == 0 ? -1 : 1;
            var streets = vertical ? _columns : _rows;
            var crossings = vertical ? _rows : _columns;
            var street = sign < 0 ? streets[0] : streets[^1];
            var along = vertical ? new Vector2i(0, 1) : new Vector2i(1, 0);
            var outward = vertical ? new Vector2i(sign, 0) : new Vector2i(0, sign);
            var rotation = Angle.FromDegrees(vertical ? 0 : 90);

            for (var block = 0; block < crossings.Length - 1; block++)
            {
                var index = (side + block) % (crossings.Length - 1);
                var low = crossings[index] + 8;
                var high = crossings[index + 1] - 8;
                var found = false;
                for (var offset = 0; offset <= high - low; offset++)
                {
                    var position = low + (high - low) / 2 + (offset % 2 == 0 ? -offset / 2 : (offset + 1) / 2);
                    var center = vertical ? At(street, position) : At(position, street);
                    if (!ClearRun(center, along, outward) || NearOuterPatrol(center))
                        continue;

                    var closed = center + outward;
                    Place(closed, style.Rubble, Angle.Zero);
                    for (var end = -1; end <= 1; end += 2)
                    {
                        var barrier = closed + along * end;
                        Place(barrier, district.RoadblockBarrier, rotation);
                        Dungeon.CorridorExteriorTiles.Add(barrier);
                        Place(closed + along * (2 * end), style.Cone, Angle.Zero);
                    }
                    for (var step = -4; step <= 4; step++)
                    {
                        occupied.Add(center + along * step);
                        occupied.Add(closed + outward + along * step);
                    }
                    placed++;
                    found = true;
                    break;
                }

                if (found)
                    break;
            }
        }

        bool Clear(Vector2i tile) => !occupied.Contains(tile) && !Fixtures.ContainsKey(tile) &&
            !Dungeon.AllTiles.Contains(tile) && !Dungeon.CorridorExteriorTiles.Contains(tile);

        bool ClearRun(Vector2i center, Vector2i along, Vector2i outward)
        {
            for (var i = -4; i <= 4; i++)
            {
                var tile = center + along * i;
                for (var lane = -1; lane <= 1; lane++)
                {
                    var road = tile + outward * lane;
                    if (Floors.GetValueOrDefault(road) != style.Road || !Clear(road))
                        return false;
                }

                for (var side = -1; side <= 1; side += 2)
                for (var depth = 2; depth <= 3; depth++)
                {
                    var sidewalk = tile + outward * (side * depth);
                    if (Floors.GetValueOrDefault(sidewalk) != style.Hardstand || !Clear(sidewalk))
                        return false;
                }

                if (Math.Abs(i) > 2)
                    continue;

                for (var depth = 4; depth <= 6; depth++)
                {
                    var near = tile + outward * depth;
                    var far = tile - outward * depth;
                    var floor = Floors.GetValueOrDefault(near);
                    if (floor == style.Road || floor == style.Track || floor == style.Gravel ||
                        Dungeon.Entrances.Contains(near) || Dungeon.Entrances.Contains(far))
                        return false;
                }
            }

            return true;
        }

        bool NearOuterPatrol(Vector2i center)
        {
            if (PatrolRoute is not { Count: > 0 } route)
                return false;

            var a = route[^1];
            foreach (var b in route)
            {
                if (center.X >= Math.Min(a.X, b.X) - 3 && center.X <= Math.Max(a.X, b.X) + 3 &&
                    center.Y >= Math.Min(a.Y, b.Y) - 3 && center.Y <= Math.Max(a.Y, b.Y) + 3)
                    return true;
                a = b;
            }

            return false;
        }

        void Place(Vector2i tile, EntProtoId prototype, Angle rotation)
        {
            occupied.Add(tile);
            Contents.Add((tile, prototype, rotation));
        }
    }
}
