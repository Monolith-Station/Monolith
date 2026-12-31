using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using Content.Shared._Mono.Expeditions;
using Robust.Shared.Prototypes;

namespace Content.Server._Mono.Expeditions;

internal sealed partial class WarehousePlan
{
    public List<(Vector2i Outside, Vector2i Inside)> ShopStops = new();
    private int[] _columns = [];
    private int[] _rows = [];
    private List<(Vector2i Display, Vector2i Approach)> _serviceAisles = new();
    internal DistrictStores? Stores;

    internal sealed class DistrictStores
    {
        public Dictionary<Vector2i, Vector2i> Stock = new();
        public List<Vector2i> Pantries = new();
        public List<Vector2i> Drawers = new();
        public List<Vector2i> Groceries = new();
        public List<Vector2i> Dressings = new();
        public List<Vector2i> ParcelCrates = new();
        public List<(Vector2i Cabinet, Vector2i Bench)> Repairs = new();

        public void Distribute()
        {
            for (var i = 0; i < Pantries.Count && i < Groceries.Count; i++)
                Stock.Add(Pantries[i], Groceries[i]);
            for (var i = 0; i < Drawers.Count && i < Dressings.Count; i++)
                Stock.Add(Drawers[i], Dressings[i]);
            for (var i = 0; i < Repairs.Count; i++)
            {
                var (cabinet, bench) = Repairs[i];
                Stock.Add(i < ParcelCrates.Count ? ParcelCrates[i] : cabinet, bench);
            }
        }
    }

    public List<Vector2i> CityRoute(Direction side, int step)
    {
        Vector2i Junction(int x, int y) => At(_columns[x], _rows[y]);
        Vector2i[] corners = side switch
        {
            Direction.West => [Junction(0, 2), Junction(0, 3), Junction(1, 3), Junction(1, 0), Junction(0, 0)],
            Direction.East => [Junction(4, 2), Junction(4, 1), Junction(3, 1), Junction(3, 4), Junction(4, 4)],
            Direction.North => [Junction(2, 4), Junction(4, 4), Junction(4, 3), Junction(1, 3), Junction(1, 4)],
            Direction.South => [Junction(2, 0), Junction(3, 0), Junction(3, 1), Junction(0, 1), Junction(0, 0)],
            _ => throw new ArgumentOutOfRangeException(nameof(side)),
        };
        var route = new List<Vector2i>();
        var interval = Shared?.ShopInterval ?? 0;
        var untilShop = interval;
        for (var leg = 0; leg < corners.Length; leg++)
        {
            var start = corners[leg];
            var end = corners[(leg + 1) % corners.Length];
            var delta = end - start;
            var segments = Math.Max(1, (Math.Abs(delta.X) + Math.Abs(delta.Y) + step - 1) / step);
            for (var i = 0; i < segments; i++)
            {
                var street = start + new Vector2i(delta.X * i / segments, delta.Y * i / segments);
                route.Add(street);
                if (interval == 0 || --untilShop > 0)
                    continue;

                var best = step * step * 4;
                var stop = -1;
                for (var j = 0; j < ShopStops.Count; j++)
                {
                    var (outside, inside) = ShopStops[j];
                    var offset = street - outside;
                    var inward = inside - outside;
                    var distance = offset.X * offset.X + offset.Y * offset.Y;
                    if (distance >= best || offset.X * inward.X + offset.Y * inward.Y >= 0)
                        continue;

                    best = distance;
                    stop = j;
                }
                if (stop < 0)
                    continue;

                var shop = ShopStops[stop];
                route.Add(shop.Outside);
                route.Add(shop.Inside);
                route.Add(shop.Outside);
                route.Add(street);
                untilShop = interval;
            }
        }
        return route;
    }

    private async Task Streets(FreightDistrictDunGen district, int edge, int end, int cross, Func<Task> suspend)
    {
        if (Shared != null)
            Stores = new DistrictStores();

        var radius = RadiusOverride ?? district.Radius;
        var limit = radius * 46 / 100 - 12;
        var extent = district.GridExtent + (radius - district.Radius) / 2;
        int Extent() => Math.Clamp(extent + random.Next(-4, 5), 57, limit);
        var west = -Extent();
        var east = Extent();
        var south = -Extent();
        var north = Extent();
        var right = new Vector2i(1, 0);
        var up = new Vector2i(0, 1);
        var columns = _columns = [west, -edge - 2, cross, edge + 2, east];
        var rows = _rows = [south, -end - 2, 0, end + 2, north];
        foreach (var x in columns)
        {
            if (x == cross)
            {
                Street(new Vector2i(x, south), up, right, -end - south);
                Street(new Vector2i(x, end), up, right, north - end);
            }
            else
                Street(new Vector2i(x, south), up, right, north - south);
        }
        foreach (var y in rows)
        {
            if (y == 0)
            {
                Street(new Vector2i(west, y), right, up, -edge - west);
                Street(new Vector2i(edge, y), right, up, east - edge);
            }
            else
                Street(new Vector2i(west, y), right, up, east - west);
        }
        await suspend();
        await District(district, west, east, south, north, suspend);
        await suspend();

        var seam = random.Next(district.Veins.Count);
        for (var dx = -1; dx <= 1; dx += 2)
        for (var dy = -1; dy <= 1; dy += 2)
        {
            var corner = new Vector2i(dx < 0 ? west : east, dy < 0 ? south : north);
            var across = right * dx;
            var outward = up * dy;
            if (random.Next(2) == 0)
                (across, outward) = (outward, across);
            if (!Landfill(district, corner, outward, -across, seam) &&
                !Landfill(district, corner, across, -outward, seam))
                Landfill(district, corner, -outward, -across, seam);
            seam = (seam + 1) % district.Veins.Count;
        }

        var first = random.Next(4);
        var horizontal = random.Next(1, 3);
        var vertical = random.Next(1, 3);
        for (var i = 0; i < district.ParkBlocks; i++)
        {
            var side = (first + i) % 4;
            var half = side % 2 == 0 ? vertical : horizontal;
            if (side >= 2)
                half = 3 - half;
            var x = side switch { 0 => 0, 2 => 3, _ => half };
            var y = side switch { 1 => 0, 3 => 3, _ => half };
            Park(district, columns[x] + 4, columns[x + 1] - 4, rows[y] + 4, rows[y + 1] - 4);
        }

        await suspend();
        if (RuntimeFeature.IsDynamicCodeCompiled)
        {
            RuntimeHelpers.PrepareMethod(((Delegate) TerraceWing).Method.MethodHandle);
            await suspend();
            RuntimeHelpers.PrepareMethod(((Delegate) FurnishTenant).Method.MethodHandle);
            await suspend();
            RuntimeHelpers.PrepareMethod(((Delegate) Shopfront).Method.MethodHandle);
            await suspend();
        }

        Landmark(district, Tenant.Research, rows[3], 1);
        Landmark(district, Tenant.Surplus, rows[1], -1);
        await suspend();
        Plaza(district, columns, rows);
        await suspend();
        await Blocks(district, columns, rows, suspend);
        for (var i = 1; i <= 3; i += 2)
        {
            Frontage(district, new Vector2i(west, rows[i]), right, up, east - west);
            Frontage(district, new Vector2i(columns[i], south), up, right, north - south);
            await suspend();
        }
        Frontage(district, new Vector2i(cross, south), up, right, north - south);
        Frontage(district, new Vector2i(west, 0), right, up, east - west);
        await suspend();
        Frontage(district, new Vector2i(west, south), right, up, east - west, 1);
        Frontage(district, new Vector2i(west, north), right, up, east - west, -1);
        Frontage(district, new Vector2i(west, south), up, right, north - south, 1);
        Frontage(district, new Vector2i(east, south), up, right, north - south, -1);
        await suspend();

        for (var i = 0; i < 4; i++)
        {
            var side = (first + i) % 4;
            var outward = side switch { 0 => -right, 1 => -up, 2 => right, _ => up };
            var along = outward.X == 0 ? right : up;
            var streets = outward.X == 0 ? columns : rows;
            var start = side switch { 0 => -west, 1 => -south, 2 => east, _ => north };
            Fringe(district, outward * start, along, outward, streets, i < 2);
            await suspend();
        }

        Stores?.Distribute();
        var occupied = new HashSet<Vector2i>();
        foreach (var item in Contents)
            occupied.Add(item.Tile);
        foreach (var (display, approach) in _serviceAisles)
        {
            occupied.Remove(display);
            occupied.Add(approach);
        }
        foreach (var mark in Markings)
            occupied.Add(mark.Tile);
        Roadblocks(district, occupied);
        await RoadEdges(district, edge, end, occupied, suspend);
        foreach (var x in columns)
            Sidewalk(district, At(x, south), up, right, north - south, occupied);
        await suspend();
        foreach (var y in rows)
            Sidewalk(district, At(west, y), right, up, east - west, occupied);
        Crossroads(district, columns, rows, occupied);
        await suspend();
        await Thresholds(district, occupied, suspend);
    }

    private async Task Thresholds(FreightDistrictDunGen district, HashSet<Vector2i> occupied, Func<Task> suspend)
    {
        bool Clear(Vector2i tile) => Floors.GetValueOrDefault(tile) == style.Hardstand &&
            !occupied.Contains(tile) && !Fixtures.ContainsKey(tile) && !Dungeon.CorridorExteriorTiles.Contains(tile);

        for (var i = 0; i < Contents.Count; i++)
        {
            if (i % 512 == 0)
                await suspend();

            var (tile, item, rotation) = Contents[i];
            var freight = item == style.Shutter || item == style.OpenShutter;
            if (!freight && item != district.GlassDoor && item != style.WorkshopDoor && item != style.OfficeDoor)
                continue;

            var normal = Math.Abs(Math.Sin(rotation.Theta)) > 0.5 ? new Vector2i(1, 0) : new Vector2i(0, 1);
            if (!Clear(tile + normal))
                normal = -normal;
            var step = tile + normal;
            if (!Clear(step))
                continue;

            if (!freight && Shared is { ShopInterval: > 0 })
            {
                var inside = tile;
                for (var depth = 1; depth <= district.PatrolStep; depth++)
                {
                    var next = tile - normal * depth;
                    if (!Floors.ContainsKey(next) || Fixtures.ContainsKey(next) || occupied.Contains(next))
                        break;
                    inside = next;
                }
                if (inside != tile && inside != tile - normal)
                    ShopStops.Add((step, inside));
            }

            var facing = Angle.FromDegrees(normal.X != 0 ? 90 * normal.X : normal.Y > 0 ? 180 : 0);
            var tangent = new Vector2i(-normal.Y, normal.X);
            var approach = step + normal;
            occupied.Add(step);
            if (freight && Floors.GetValueOrDefault(tile - tangent) == style.Plate &&
                Floors.GetValueOrDefault(tile + tangent) == style.Plate && Clear(approach))
            {
                occupied.Add(approach);
                Markings.Add((step, district.SkidStart, facing));
                Markings.Add((approach, district.SkidEnd, facing));
            }
            else
                Markings.Add((step, district.Threshold, facing));
        }
    }

    private async Task RoadEdges(FreightDistrictDunGen district, int edge, int end, HashSet<Vector2i> occupied,
        Func<Task> suspend)
    {
        var processed = 0;
        var right = new Vector2i(1, 0);
        var up = new Vector2i(0, 1);
        foreach (var (tile, floor) in Floors)
        {
            if (++processed % 1024 == 0)
                await suspend();
            if (floor != style.Road || Fixtures.ContainsKey(tile))
                continue;
            var local = tile - origin;
            if (Math.Abs(local.X) < edge - 1 && Math.Abs(local.Y) < end - 1)
                continue;

            var n = Floors.GetValueOrDefault(tile + up);
            var e = Floors.GetValueOrDefault(tile + right);
            var s = Floors.GetValueOrDefault(tile - up);
            var w = Floors.GetValueOrDefault(tile - right);
            var north = n == style.Hardstand;
            var east = e == style.Hardstand;
            var south = s == style.Hardstand;
            var west = w == style.Hardstand;
            var before = Markings.Count;
            if (!east && !west)
            {
                if (north)
                    Markings.Add((tile, district.RoadEdge, Angle.Zero));
                if (south)
                    Markings.Add((tile, district.RoadEdge, Angle.FromDegrees(180)));
            }
            if (!north && !south)
            {
                if (east)
                    Markings.Add((tile, district.RoadEdge, Angle.FromDegrees(-90)));
                if (west)
                    Markings.Add((tile, district.RoadEdge, Angle.FromDegrees(90)));
            }

            Corner(north && east, n == style.Road && e == style.Road, up + right, 0);
            Corner(north && west, n == style.Road && w == style.Road, up - right, 90);
            Corner(south && west, s == style.Road && w == style.Road, -up - right, 180);
            Corner(south && east, s == style.Road && e == style.Road, -up + right, -90);
            if (Markings.Count != before)
                occupied.Add(tile);

            void Corner(bool bend, bool junction, Vector2i diagonal, int angle)
            {
                if (bend)
                    Markings.Add((tile, district.RoadBend, Angle.FromDegrees(angle)));
                else if (junction && Floors.GetValueOrDefault(tile + diagonal) == style.Hardstand)
                    Markings.Add((tile, district.RoadCorner, Angle.FromDegrees(angle)));
            }
        }
    }

    private void Sidewalk(FreightDistrictDunGen district, Vector2i start, Vector2i along, Vector2i normal,
        int length, HashSet<Vector2i> occupied)
    {
        bool Clear(Vector2i tile) => Floors.GetValueOrDefault(tile) == style.Hardstand &&
            !Fixtures.ContainsKey(tile) && !occupied.Contains(tile);

        var bank = -1;
        for (var i = 5; i < length - 3; i++)
        {
            var center = start + along * i;
            if (Floors.GetValueOrDefault(center) != style.Road)
                continue;
            for (var side = 0; side < 2; side++)
            {
                var outward = normal * (side == 0 ? bank : -bank);
                var curb = center + outward * 2;
                if (!Clear(curb) || !Clear(curb + outward) || !Clear(curb - along) || !Clear(curb + along) ||
                    Floors.GetValueOrDefault(center + outward) != style.Road || occupied.Contains(curb + outward * 2) ||
                    occupied.Contains(curb + outward * 3))
                    continue;
                Fixtures.Add(curb, style.LightPost);
                bank = -bank;
                i += Math.Clamp(district.StreetlightSpacing, 5, length) - 1;
                break;
            }
        }

        for (var side = -1; side <= 1; side += 2)
        {
            var outward = normal * side;
            var facing = Angle.FromDegrees(outward.X == 0 ? side > 0 ? 0 : 180 : -90 * side);
            var next = random.Next(4, 10);
            var travel = normal.X != 0 ? side : -side;
            var heading = Angle.FromDegrees(along.X != 0 ? -90 * travel : travel > 0 ? 0 : 180);
            bool Road(Vector2i t) => Floors.GetValueOrDefault(t) == style.Road && !Fixtures.ContainsKey(t);
            for (var i = 2; i < length - 2; i++)
            {
                var center = start + along * i;
                var lane = center + outward;
                var curb = lane + outward;
                if (!Road(center) || !Road(lane) || !Road(center - outward))
                    continue;

                var forward = along * travel;
                if (along.Y != 0 && Clear(curb) && Road(curb + forward) && Road(curb + forward + outward) &&
                    Road(center + forward * 3) && Road(center - forward) && occupied.Add(center))
                    Markings.Add((center, district.StopLine, heading));
                else if (side > 0 && random.Next(38) == 0 && Road(center + forward) && Road(center - forward) &&
                         !occupied.Contains(center) && !occupied.Contains(center + forward))
                {
                    occupied.Add(center);
                    occupied.Add(center + forward);
                    Markings.Add((center + forward, district.SkidStart, heading));
                    Markings.Add((center, district.SkidEnd, heading));
                }

                if (i < next || i >= length - 4)
                    continue;
                var clear = true;
                for (var j = -2; j <= 2; j++)
                {
                    var tile = curb + along * j;
                    if (Floors.GetValueOrDefault(tile - outward) == style.Road && Clear(tile) && Clear(tile + outward))
                        continue;
                    clear = false;
                    break;
                }
                if (!clear)
                    continue;

                if (occupied.Contains(curb + outward * 3) || occupied.Contains(curb + outward * 2))
                    continue;

                var nearCorner = Road(curb + along * 3) || Road(curb - along * 3);
                var park = Floors.GetValueOrDefault(curb + outward * 2) == district.Lawn;
                next = i + random.Next(8, 17);
                if (nearCorner)
                {
                    Fixtures.Add(curb, district.Bin);
                }
                else if (park || random.Next(3) != 0)
                {
                    var span = random.Next(1, 3);
                    for (var j = -span; j <= span; j++)
                    {
                        var bed = curb + along * j;
                        Floors[bed] = district.Trail;
                        if (j == 0)
                            Fixtures.Add(bed, district.Tree);
                        else
                            Markings.Add((bed, Pick(j < 0 ? district.Shrubs : district.Flowers), Angle.Zero));
                    }
                }
                else
                {
                    Contents.Add((curb, district.ParkBench, facing + Angle.FromDegrees(180)));
                    occupied.Add(curb);
                    Dungeon.CorridorExteriorTiles.Add(curb);
                    Fixtures.Add(curb - along, district.Bin);
                    Fixtures.Add(curb + along, Pick(style.Plants));
                }
            }
        }
    }

    private void Fringe(FreightDistrictDunGen district, Vector2i edge, Vector2i along, Vector2i outward,
        int[] streets, bool through)
    {
        var first = random.Next(4);
        var best = 0;
        var block = -1;
        for (var i = 0; i < 4; i++)
        {
            var index = (first + i) % 4;
            var start = edge + along * streets[index];
            var width = streets[index + 1] - streets[index];
            var depth = 4;
            var limit = random.Next(30, 55);
            for (; depth <= limit; depth++)
            {
                var clear = true;
                for (var lane = -3; lane <= width + 3; lane++)
                {
                    var tile = start + outward * depth + along * lane;
                    var boundary = (RadiusOverride ?? district.Radius) - 4;
                    if (Floors.ContainsKey(origin + tile) || tile.LengthSquared > boundary * boundary)
                    {
                        clear = false;
                        break;
                    }
                }
                if (!clear)
                    break;
            }

            if (depth < 23 || depth <= best)
                continue;
            best = depth;
            block = index;
        }

        if (block >= 0)
        {
            var a = edge + along * streets[block];
            var b = edge + along * streets[block + 1];
            if (random.Next(2) == 0)
                (a, b) = (b, a);
            var length = best - 9;
            if (!through || !LinkRoad(district, a, along, outward, length) && !LinkRoad(district, b, along, outward, length))
            {
                var shortLeg = random.Next(5, length * 2 / 3);
                var far = a + outward * length;
                var near = b + outward * shortLeg;
                Curve(far, far + outward * 7, near + outward * 7, near);
                Taper(a, along, outward, length);
                Taper(b, along, outward, shortLeg);
                Frontage(district, a, outward, along, length);
                Frontage(district, b, outward, along, shortLeg, random.Next(2) == 0 ? -1 : 1);
            }
        }

        Frontage(district, edge + along * streets[0], along, outward, streets[^1] - streets[0], 1);
    }

    private bool LinkRoad(FreightDistrictDunGen district, Vector2i start, Vector2i along, Vector2i outward, int length)
    {
        for (var i = length; i <= length + 55; i++)
        {
            var end = start + outward * i;
            var connected = true;
            for (var lane = -4; lane <= 4; lane++)
            {
                var tile = origin + end + along * lane;
                if (!Floors.TryGetValue(tile, out var floor))
                {
                    if (Math.Abs(lane) <= 1)
                        connected = false;
                    continue;
                }
                if (floor != style.Track && floor != style.Gravel)
                    return false;
            }
            if (!connected)
                continue;

            var bend = along * random.Next(-4, 5);
            var tip = start + outward * length;
            var third = outward * ((i - length) / 3);
            Curve(tip, tip + third + bend, end - third + bend, end, gravel: 4);
            Taper(start, along, outward, length);
            Frontage(district, start, outward, along, length);
            return true;
        }
        return false;
    }

    private void Taper(Vector2i start, Vector2i along, Vector2i outward, int length)
    {
        Street(start, outward, along, length - 3);
        Route(origin + start + outward * (length - 3), origin + start + outward * length, true);
        for (var lane = -1; lane <= 1; lane++)
        {
            var gravel = random.Next(2, 5);
            for (var i = 0; i < gravel; i++)
                Floors[origin + start + along * lane + outward * (length - i)] = style.Gravel;
        }
    }

    private void Park(FreightDistrictDunGen district, int left, int right, int bottom, int top)
    {
        var x = Math.Clamp((left + right) / 2 + random.Next(-3, 4), left + 3, right - 3);
        var y = Math.Clamp((bottom + top) / 2 + random.Next(-3, 4), bottom + 3, top - 3);
        for (var i = left; i <= right; i++)
        for (var j = bottom; j <= top; j++)
        {
            var distance = Math.Abs(i - x) + Math.Abs(j - y);
            Floors.Add(At(i, j), distance <= 5 ? style.Yard : Math.Abs(i - x) <= 1 || Math.Abs(j - y) <= 1 ? style.Hardstand : district.Lawn);
        }

        Chart?.Lots.Add(new DistrictLot(new Box2i(At(left, bottom), At(right + 1, top + 1)), DistrictPlace.Park));
        var picnicSide = random.Next(2) == 0 ? 1 : -1;
        for (var side = -1; side <= 1; side += 2)
        {
            for (var dx = -1; dx <= 1; dx += 2)
            {
                var width = dx < 0 ? x - left : right - x;
                var height = side < 0 ? y - bottom : top - y;
                var picnic = dx == side * picnicSide && width >= 8 && height >= 8;
                var a = picnic ? random.Next(5, width - 2) : random.Next(2, width);
                var b = picnic ? random.Next(5, height - 2) : random.Next(2, height);
                var px = x + dx * a;
                var py = y + side * b;
                if (picnic)
                {
                    for (var i = -2; i <= 2; i++)
                    for (var j = -2; j <= 2; j++)
                        Floors[At(px + i, py + j)] = style.Hardstand;
                    for (var i = 0; i <= 1; i++)
                    {
                        Fixtures.Add(At(px + i, py), style.FoldingTable);
                        Add(px + i, py, i == 0 ? Pick(style.Drinks) : Pick(district.Dishes));
                        Add(px + i, py + 1, district.ParkBench);
                        Add(px + i, py - 1, district.ParkBench, true);
                    }
                    Fixtures.Add(At(px - 2, py + 2), district.Bin);
                }

                if (picnic || random.Next(3) != 0)
                {
                    var u = 1;
                    var v = picnic ? random.Next(3, height) : b;
                    var target = picnic ? b : 1;
                    while (u < a || v != target)
                    {
                        if (u < a && random.Next(a - u + Math.Abs(v - target)) < a - u)
                            u++;
                        else
                            v += Math.Sign(target - v);
                        var tile = At(x + dx * u, y + side * v);
                        if (Floors[tile] == district.Lawn)
                            Floors[tile] = district.Trail;
                    }
                }

                var grove = random.Next(2) == 0;
                for (var i = 2; i < width; i++)
                for (var j = 2; j < height; j++)
                {
                    var tile = At(x + dx * i, y + side * j);
                    if (Floors[tile] != district.Lawn)
                        continue;
                    var roll = random.Next(100);
                    if (roll < (grove ? 18 : 5) && !Fixtures.ContainsKey(tile - new Vector2i(dx, 0)) &&
                        !Fixtures.ContainsKey(tile - new Vector2i(0, side)) &&
                        !Fixtures.ContainsKey(tile - new Vector2i(dx, 1)) && !Fixtures.ContainsKey(tile - new Vector2i(dx, -1)))
                        Fixtures.Add(tile, district.Tree);
                    else if (roll < (grove ? 42 : 26))
                        Markings.Add((tile, Pick(random.Next(3) == 0 ? district.Shrubs : district.Flowers), Angle.Zero));
                }
            }
            for (var i = 1; i <= 2; i++)
                Add(x + side * i, y + 2 * side, district.ParkBench, side < 0);
        }
    }

    private void Street(Vector2i start, Vector2i along, Vector2i normal, int length)
    {
        Route(origin + start, origin + start + along * length);
        for (var i = -3; i <= length + 3; i++)
        for (var lane = -3; lane <= 3; lane++)
        {
            var tile = origin + start + along * i + normal * lane;
            if (Math.Abs(lane) > 1 || i < -1 || i > length + 1)
                Floors.TryAdd(tile, style.Hardstand);
            else if (Floors.GetValueOrDefault(tile) == style.Hardstand || !Floors.ContainsKey(tile))
                Floors[tile] = style.Road;
        }
    }

    private void Frontage(FreightDistrictDunGen district, Vector2i start, Vector2i along, Vector2i normal, int length,
        int facing = 0)
    {
        for (var side = -1; side <= 1; side += 2)
        {
            if (facing != 0 && facing != side)
                continue;

            var back = normal * side;
            for (var i = random.Next(7, 13); i < length - 6;)
            {
                var half = random.Next(5, 8);
                var depth = random.Next(4, 6);
                var center = start + along * i + back * (depth + 4);
                var extent = along.X == 0 ? new Vector2i(depth, half) : new Vector2i(half, depth);
                if (!ClearPlot(center, extent.X, extent.Y))
                {
                    half = 5;
                    depth = 4;
                    center = start + along * i + back * (depth + 4);
                    extent = along.X == 0 ? new Vector2i(depth, half) : new Vector2i(half, depth);
                    if (!ClearPlot(center, extent.X, extent.Y))
                    {
                        i++;
                        continue;
                    }
                }

                var plot = center;
                var wing = 0;
                if (random.Next(4) != 0 && ClearPlot(center + back * (depth + 4),
                        along.X == 0 ? 3 : half, along.X == 0 ? half : 3))
                {
                    plot += back * 3;
                    extent += along.X == 0 ? new Vector2i(3, 0) : new Vector2i(0, 3);
                    wing = 6;
                }
                Pave(plot.X - extent.X, plot.X + extent.X, plot.Y - extent.Y, plot.Y + extent.Y);
                Terrace(district, center, along, back, half - 1, depth - 1, wing);
                i += 2 * half + random.Next(1, 5);
            }
        }
    }

    private void Landmark(FreightDistrictDunGen district, Tenant tenant, int street, int side)
    {
        var first = random.Next(2) == 0 ? 1 : -1;
        var along = new Vector2i(1, 0);
        var back = new Vector2i(0, side);
        for (var width = 7; width >= 5; width--)
        {
            var depth = Math.Min(5, width - 1);
            var limit = Math.Max(_columns[4], -_columns[0]) - width - 4;
            for (var distance = width + 4; distance <= limit; distance++)
            for (var sign = -1; sign <= 1; sign += 2)
            {
                var x = _columns[2] + distance * sign * first;
                if (x - width <= _columns[0] || x + width >= _columns[4])
                    continue;
                var center = new Vector2i(x, street + side * (depth + 4));
                if (!ClearPlot(center, width, depth))
                    continue;

                var wing = ClearPlot(center + back * (depth + 4), width, 3) ? 6 : 0;
                var plot = center + back * (wing / 2);
                var length = depth + wing / 2;
                Pave(x - width, x + width, plot.Y - length, plot.Y + length);
                Terrace(district, center, along, back, width - 1, depth - 1, wing, tenant);
                return;
            }
        }
    }

    private enum Tenant : byte
    {
        Flat,
        Studio,
        Office,
        Grocer,
        Cafe,
        Tailor,
        Garage,
        Bookshop,
        Workshop,
        Diner,
        PostOffice,
        Classroom,
        Florist,
        Arcade,
        Pub,
        Practice,
        Surplus,
        Research,
    }

    private Tenant[] _tenants = Enum.GetValues<Tenant>();
    private int _remaining;
    private bool _restocking;

    private void Terrace(FreightDistrictDunGen district, Vector2i center, Vector2i along, Vector2i back, int width, int depth,
        int wing = 0, Tenant? landmark = null, bool linkedLeft = false, bool linkedRight = false, EntProtoId? rowWall = null)
    {
        if (_remaining == 0)
        {
            _remaining = _tenants.Length;
            if (_restocking)
            {
                for (var i = _remaining - 1; i >= 0; i--)
                {
                    if (_tenants[i] is not (Tenant.Arcade or Tenant.Surplus or Tenant.Research))
                        continue;
                    _remaining--;
                    (_tenants[i], _tenants[_remaining]) = (_tenants[_remaining], _tenants[i]);
                }
            }
            _restocking = true;
        }
        var index = landmark is { } requested ? Array.IndexOf(_tenants, requested, 0, _remaining) : random.Next(_remaining);
        _remaining--;
        var tenant = _tenants[index];
        (_tenants[index], _tenants[_remaining]) = (_tenants[_remaining], tenant);
        var flat = tenant is Tenant.Flat or Tenant.Studio;
        var garage = tenant == Tenant.Garage;
        var workshop = tenant == Tenant.Workshop;
        var floor = tenant switch
        {
            Tenant.Flat or Tenant.Cafe or Tenant.Pub => district.Parquet,
            Tenant.Arcade => district.Lounge,
            Tenant.Practice => district.Reception,
            Tenant.Surplus => district.Boards,
            Tenant.Research => district.Treatment,
            Tenant.Studio or Tenant.Tailor => district.Boards,
            Tenant.Diner => district.Diner,
            Tenant.Bookshop => district.Study,
            Tenant.Grocer => district.Market,
            Tenant.Office => district.Lounge,
            Tenant.PostOffice or Tenant.Florist or Tenant.Classroom => district.Concourse,
            _ => Pick(style.Workshop),
        };
        var extent = along * width + back * depth;
        var left = center.X - Math.Abs(extent.X);
        var bottom = center.Y - Math.Abs(extent.Y);
        var extension = back * wing;
        var room = Shell(left + Math.Min(0, extension.X), 2 * center.X - left + Math.Max(0, extension.X),
            bottom + Math.Min(0, extension.Y), 2 * center.Y - bottom + Math.Max(0, extension.Y),
            floor, rowWall ?? PickWall(flat ? district.HousingWalls :
                garage || workshop ? district.IndustrialWalls : district.CommercialWalls));
        Cover(room.Bounds, Business(tenant));
        Vector2i AtLot(int x, int y) => center + along * x + back * y;
        var rotation = Angle.FromDegrees(back.X != 0 ? 90 * back.X : back.Y > 0 ? 180 : 0);
        void Put(int x, int y, EntProtoId item, EntProtoId? top = null)
        {
            var t = AtLot(x, y);
            Place(room, t.X, t.Y, item);
            if (top is { } prop)
                Contents.Add((origin + t, prop, prop == style.Monitor ? rotation : Angle.Zero));
        }

        void Face(int x, int y, EntProtoId item, Vector2i facing)
        {
            var tile = origin + AtLot(x, y);
            Dungeon.CorridorExteriorTiles.Add(tile);
            Contents.Add((tile, item, Angle.FromDegrees(facing.X != 0 ? 90 * facing.X : facing.Y > 0 ? 180 : 0)));
        }

        var mirror = random.Next(2) == 0 ? 1 : -1;
        var entry = AtLot(-2 * mirror, -depth);
        var exit = AtLot(2 * mirror, depth);
        if (flat || garage)
            Opening(room, entry.X, entry.Y, back.X, back.Y);
        var doorAngle = back.X == 0 ? Angle.Zero : Angle.FromDegrees(90);
        if (wing > 0)
            TerraceWing(district, room, center, along, back, width, depth, wing, mirror, tenant, linkedLeft, linkedRight);
        else
        {
            Opening(room, exit.X, exit.Y, -back.X, -back.Y);
            Contents.Add((origin + exit, style.WorkshopDoor, doorAngle));
        }
        if (garage)
        {
            for (var i = -1; i <= 1; i++)
            {
                var t = entry + along * i;
                if (i != 0)
                    Opening(room, t.X, t.Y, back.X, back.Y);
                Gate(t.X, t.Y, -back.X, -back.Y, false);
            }
        }
        else if (flat)
            Contents.Add((origin + entry, style.OfficeDoor, doorAngle));

        if (tenant is Tenant.Research or Tenant.Surplus)
        {
            var sign = tenant == Tenant.Research ? district.ResearchSign : district.SurplusSign;
            var fascia = AtLot(-3 * mirror, -depth);
            Add(fascia.X, fascia.Y, sign);
            var service = AtLot(wing > 0 ? -mirror : 3 * mirror, depth + wing);
            Add(service.X, service.Y, sign);
        }
        if (wing == 0)
        {
            var rear = AtLot(-2 * mirror, depth);
            Window(rear.X, rear.Y);
        }
        var warmFront = tenant is Tenant.Studio or Tenant.Cafe or Tenant.Bookshop or Tenant.Pub;
        Contents.Add((origin + AtLot(0, 1 - depth), warmFront ? district.WarmLamp : style.Lamp, rotation));
        if (!garage || wing > 0)
        {
            var rearLight = tenant is Tenant.Flat or Tenant.Bookshop ? district.WarmLamp : style.Lamp;
            Contents.Add((origin + AtLot(garage ? -2 * mirror : mirror, depth - 1), rearLight,
                rotation + Angle.FromDegrees(180)));
        }

        var markingStart = Markings.Count;
        var edge = (width - 1) * mirror;
        var interior = flat || tenant is Tenant.Cafe or Tenant.Diner or Tenant.Bookshop;
        if (!interior)
        {
            for (var i = 1 - width; i < width; i++)
            for (var j = 1 - depth; j < depth; j++)
            {
                var tile = origin + AtLot(i * mirror, j);
                if (garage)
                {
                    if (i is >= -3 and <= -1 && j < depth - 1)
                        Floors[tile] = style.Aisle;
                    else if (j == depth - 1 || i >= width - 2)
                        Floors[tile] = district.WorkPad;
                }
                else if (workshop && (i > 0 || j > 0))
                    Floors[tile] = district.WorkPad;
                else if (tenant == Tenant.Tailor && j >= 0)
                    Floors[tile] = district.Study;
                else if (tenant == Tenant.Office && j < 0)
                    Floors[tile] = district.Boards;
                else if (tenant == Tenant.Grocer && j >= 1)
                    Floors[tile] = district.Border;
            }
        }

        if (tenant is Tenant.PostOffice or Tenant.Florist or Tenant.Classroom or Tenant.Pub or Tenant.Arcade or
            Tenant.Practice or Tenant.Surplus or Tenant.Research)
        {
            FurnishTenant(district, room, center, along, back, width, depth, mirror, tenant);
        }
        else if (interior)
        {
            FurnishInterior(district, room, center, along * mirror, back, width, depth, tenant);
        }
        else if (garage)
        {
            var rear = depth - 1;
            var workBay = width >= 5 && !CornerShop(center, along, width);
            var screened = workBay && depth >= 4;
            var island = screened && width >= 7;
            var receiving = island && width <= 8 && depth <= 5;
            if (workBay)
            {
                for (var x = 1 - width; x < width; x++)
                for (var y = island ? -2 : 3 - depth; y <= rear; y++)
                {
                    var tile = origin + AtLot(x * mirror, y);
                    if (island)
                    {
                        Floors[tile] = (x, y) switch
                        {
                            (-3 or -1, -2 or -1) => style.Plate,
                            (-2, -2 or -1) => style.Plating,
                            (>= 4, >= 2) => district.Boards,
                            (-5, >= 0 and <= 2) when receiving => district.WorkPad,
                            (>= 4, <= 0) or (<= -5, >= 0) => style.Receiving,
                            (-2 or 2, _) or (3, >= 1) or (>= -3 and <= 3, -2 or 2) => style.Aisle,
                            (>= -1 and <= 1, >= -1 and <= 1) or (3, -1 or 0) or (-4, 0 or 1 or 2) => district.WorkPad,
                            _ => floor,
                        };
                    }
                    else if (screened)
                    {
                        Floors[tile] = (x is >= -3 and <= -1 && y <= 0) || x == 2 || (y == 1 && x < 3)
                            ? style.Aisle
                            : x >= 3 ? (y > 1 ? district.WorkPad : style.Receiving)
                            : x < -3 && y <= 0 ? style.Receiving
                            : x is 0 or 1 && y <= 0 ? district.WorkPad
                            : floor;
                    }
                    else if ((x < -3 && y >= 0) || (x >= width - 2 && y <= 0))
                        Floors[tile] = style.Receiving;
                    else if ((y == 1 && x is >= -3 and <= 2) || (y > 1 && x == 2))
                        Floors[tile] = style.Aisle;
                    else if (x > 2 && y >= 1)
                        Floors[tile] = district.WorkPad;
                    else if (y == rear)
                        Floors[tile] = floor;
                }

                if (screened)
                {
                    for (var x = island ? 4 : 3; x < width; x++)
                        Put(x * mirror, 1, _roomWall);
                    if (island)
                    {
                        var cubbyDoor = AtLot(4 * mirror, 2);
                        Passage(room, cubbyDoor.X, cubbyDoor.Y, style.OfficeDoor, along.X != 0);
                        var pane = AtLot(4 * mirror, 3);
                        Reserve(room, origin + pane);
                        Window(pane.X, pane.Y);
                        if (rear > 3)
                            Put(4 * mirror, rear, _roomWall);
                    }
                }
            }

            for (var x = -1; x <= 1; x++)
            {
                var benchX = x * mirror;
                var benchY = rear;
                if (island)
                    benchY = 0;
                else if (workBay)
                {
                    benchX = x == 0 ? edge : x < 0 || screened ? 0 : mirror;
                    benchY = x == 0 ? rear - 1 : x > 0 && screened ? 2 : 0;
                }
                var bench = Pick(style.Benches);
                Put(benchX, benchY, bench, x == 0 ? style.Tools : Pick(style.Parts));
                if (island)
                    Put(benchX, 1, bench);
            }
            Put(-edge, rear, Pick(style.Cabinets));
            Stores?.Repairs.Add((origin + AtLot(-edge, rear), origin + AtLot(edge, 0)));
            Put(-edge, rear - 1, Pick(style.Freight));
            Put(edge, 1 - depth, Pick(style.Tires));
            Put(mirror, 1 - depth, Pick(style.Benches), Pick(style.Parts));
            if (width >= 5)
            {
                Put(-edge, 0, Pick(style.Racks), Pick(style.Parts));
                Put(island ? 3 * mirror : -edge, -1, Pick(style.Tires));
            }
            var loading = island ? along * mirror : back;
            var arrow = Angle.FromDegrees(loading.X != 0 ? 90 * loading.X : loading.Y > 0 ? 180 : 0);
            Markings.Add((origin + AtLot((island ? width - 3 : -2) * mirror, 0), style.Loading, arrow));
            Put(island ? mirror : edge, island ? -1 : workBay ? rear : 1, style.Machine);
            Put(edge, 0, Pick(style.Racks), Pick(style.Parts));
            Put(edge - mirror, 0, Pick(style.Crates));
            if (screened)
            {
                Put(island ? -4 * mirror : 0, island ? 1 : -1, style.EndTable);
                if (island)
                    Face(-4 * mirror, 2, district.Stool, -back);
                else
                    Face(mirror, 0, district.Stool, -along * mirror);
                Put(-edge, 1, district.CoatRack);
                if (island)
                {
                    Put(5 * mirror, rear, style.EndTable, district.Paper);
                    Face(6 * mirror, rear, style.FoldingChair, -along * mirror);
                }
                else if (depth >= 5)
                    Put(edge, 2, style.EndTable, district.Paper);
            }
            else if (workBay && width >= 7)
            {
                Put(-4 * mirror, 1, district.CoatRack);
                Put(3 * mirror, rear, style.EndTable, district.Paper);
                Face(3 * mirror, 1, style.FoldingChair, back);
            }

            if (island)
            {
                Markings.Add((origin + AtLot(-2 * mirror, -1), district.Drain, rotation));
                for (var x = 4; x <= 5; x++)
                {
                    var packing = AtLot(x * mirror, -1);
                    Add(packing.X, packing.Y, district.EvacuationPacking);
                }
                LooseFiles(AtLot(-5 * mirror, 1));
                LooseFiles(AtLot(-5 * mirror, 2));
            }

            if (receiving)
            {
                Put(-5 * mirror, -1, _roomWall);
                Put(-4 * mirror, -1, _roomWall);
                Put(-4 * mirror, 0, style.FoldingTable);
                var openedPacking = AtLot(-5 * mirror, 0);
                Add(openedPacking.X, openedPacking.Y, district.EvacuationPacking);
            }
        }
        else if (tenant == Tenant.Grocer)
        {
            var rear = depth - 1;
            var market = width >= 5 && depth >= 4 && !CornerShop(center, along, width);
            var coldRoom = market && width >= 6;
            if (market)
            {
                for (var x = 1 - width; x < width; x++)
                for (var y = -1; y <= rear; y++)
                {
                    Floors[origin + AtLot(x * mirror, y)] = x >= (coldRoom ? 4 : 3) && y > 0 ? style.Receiving :
                        x is 0 or 1 && y <= 0 ? district.Concourse :
                        x == 2 || y == rear ? district.Border : district.Market;
                }

                if (coldRoom)
                {
                    for (var x = 3; x < width; x++)
                        Put(x * mirror, 0, _roomWall);
                    for (var y = 2; y < rear; y++)
                        Put(3 * mirror, y, _roomWall);
                    Put(4 * mirror, rear, _roomWall);
                    var door = AtLot(3 * mirror, 1);
                    Passage(room, door.X, door.Y, style.WorkshopDoor, along.X != 0);
                }
                else
                    Put(edge, 0, _roomWall);
            }

            for (var y = 2 - depth; y < depth; y++)
                Put(-edge, y, Pick(style.Racks), y % 2 == 0 ? district.Groceries : district.Rations);
            Stores?.Groceries.Add(origin + AtLot(-edge, 0));
            Stores?.Groceries.Add(origin + AtLot(-edge, rear));
            Put(0, -1, district.Counter, style.Monitor);
            Put(mirror, -1, district.Counter, Pick(style.Drinks));
            Face(market ? -mirror : 0, market ? -1 : 0, district.Stool, market ? along * mirror : -back);
            if (width >= 6)
            {
                for (var y = 2 - depth; y < depth - 1; y++)
                    Put(-edge + 2 * mirror, y, Pick(style.Racks), district.Groceries);
            }
            Put(edge, 1 - depth, Pick(style.Plants));
            Put(edge, rear, district.Fridge);
            for (var x = -1; x <= 1; x++)
            {
                var endcap = market && x == 1;
                Put(endcap ? 0 : x * mirror, endcap ? 2 : 1, Pick(style.Racks),
                    x == 0 ? district.Groceries : district.Rations);
            }
            Put(edge, coldRoom ? 1 : market ? rear - 1 : 0, district.Freezer);
        }
        else if (workshop || tenant == Tenant.Tailor)
        {
            var rear = depth - 1;
            var corner = CornerShop(center, along, width);
            var cornerDesk = corner && depth == 3 && width >= 6;
            var compactRack = depth == 3 && !corner;
            var stockroom = workshop && (width >= 6 && depth >= 4 || !corner && (width >= 6 || width == 5 && depth >= 4));
            var repairFloor = workshop && width >= 6 && depth >= 4 && !corner;
            var screen = 3 - width;
            for (var x = 1 - width; x < width; x++)
            for (var y = repairFloor ? -1 : 0; y <= rear; y++)
            {
                if (repairFloor)
                {
                    Floors[origin + AtLot(x * mirror, y)] = x == 2 || y == 2 && x is >= -4 and <= 1 ||
                        x == -2 && y == -1 ? style.Plate :
                        x > 2 || x == 1 && y is 0 or 1 ? style.Receiving :
                        y == rear && x is not (-1 or 0) ? style.Aisle :
                        x <= -4 && y <= 1 || y == -1 && x is >= -1 and <= 1 ? district.Reception :
                        district.WorkPad;
                    continue;
                }

                if (cornerDesk && x < screen && y < rear)
                {
                    Floors[origin + AtLot(x * mirror, y)] = district.Reception;
                    continue;
                }

                var aisle = x == 2 || y == 0 && (stockroom ? x > screen + (depth == 3 ? 1 : 0) && x < 2 : x <= 0);
                Floors[origin + AtLot(x * mirror, y)] = workshop
                    ? aisle ? style.Aisle : x > 2 ? style.Receiving : stockroom && x < screen && y <= 1
                        ? district.Boards : district.WorkPad
                    : y > 0 && x <= 0 ? district.Study : district.Boards;
            }

            if (stockroom)
            {
                for (var x = 3; x < width; x++)
                {
                    if (x != 4)
                        Put(x * mirror, 0, _roomWall);
                }
                var stockEntry = width == 5 ? 1 : rear;
                for (var y = 1; y < rear; y++)
                {
                    if (y != stockEntry)
                        Put(3 * mirror, y, _roomWall);
                }
                var stockDoor = AtLot(3 * mirror, stockEntry);
                Passage(room, stockDoor.X, stockDoor.Y, style.WorkshopDoor, along.X != 0);

                if (width == 5 && Fixtures.ContainsKey(origin + AtLot(3 * mirror, depth)))
                    Put(3 * mirror, rear, _roomWall);
                if (repairFloor)
                {
                    if (width >= 7)
                        Face(3 * mirror, -1, district.Armchair, along * mirror);
                    else
                        Put(3 * mirror, -1, _roomWall);
                }
                else
                {
                    Put(screen * mirror, 0, _roomWall);
                    if (width != 6 || depth != 4)
                        Put(screen * mirror, 1, width == 6 && depth == 3 ? district.CoatRack : _roomWall);
                }
            }
            else
                Put(workshop ? mirror : 0, workshop ? 1 : 0, _roomWall);
            var pane = AtLot((stockroom ? 4 : 1) * mirror, 0);
            Reserve(room, origin + pane);
            Window(pane.X, pane.Y);
            Put(edge, 1 - depth, workshop ? Pick(style.Cabinets) : district.Dresser);
            Put(mirror, -1, district.Counter, workshop ? Pick(style.Parts) : district.Towel);
            if (workshop)
                Stores?.Repairs.Add((origin + AtLot(edge, 1 - depth), origin + AtLot(mirror, -1)));
            if (width >= 6)
            {
                Put(0, -1, district.Counter, Pick(style.Stationery));
                var (rackX, rackY) = repairFloor ? (edge, -2) : cornerDesk ? (screen * mirror, 1) :
                    !compactRack ? (-edge, rear - 1) : stockroom ? (mirror, 1) : (edge, 0);
                Put(rackX, rackY, Pick(style.Racks), workshop ? style.Tools : district.Towel);
                Put(-edge + 2 * mirror, rear, Pick(style.Cabinets));
                Put(edge, 1, workshop ? Pick(style.Racks) : district.Dresser);
            }
            if (depth >= 4)
            {
                var bench = workshop ? Pick(style.Benches) : Pick(style.Desks);
                Put(repairFloor ? -mirror : edge, repairFloor ? 0 : -1, bench,
                    workshop ? Pick(style.Parts) : district.Towel);
                Put(repairFloor ? -mirror : edge, repairFloor ? 1 : -2, bench,
                    workshop ? style.Tools : Pick(style.Stationery));
                if (width >= 5)
                {
                    var narrowStockroom = stockroom && width == 5;
                    Put(narrowStockroom ? mirror : edge, narrowStockroom ? rear - 1 : 2, Pick(style.Filing));
                }
            }
            var surface = Pick(style.Desks);
            var deskRow = repairFloor ? -1 : 0;
            Put(-edge, deskRow, surface);
            var crosswise = corner && !cornerDesk;
            Put(crosswise ? -edge + mirror : -edge, repairFloor || crosswise ? 0 : 1, surface, Pick(style.Stationery));
            var narrow = !workshop && width == 6 && depth == 3 && !corner;
            var facing = repairFloor || narrow ? along * mirror : -back;
            Contents.Add((origin + AtLot(-edge, deskRow), style.Monitor,
                Angle.FromDegrees(facing.X != 0 ? 90 * facing.X : facing.Y > 0 ? 180 : 0)));
            Face(repairFloor || narrow ? -edge + mirror : -edge, narrow ? 0 : -1, Pick(style.Chairs), -facing);
            var fittingReturn = !workshop && depth >= 4;
            Put(fittingReturn ? -mirror : -edge, fittingReturn ? rear - 1 : rear,
                workshop ? style.Machine : district.Dresser);
            var benchRow = repairFloor ? 1 : workshop ? rear - 1 : rear;
            var benchX = workshop && width >= 5 && depth >= 4 ? -2 : -1;
            Put(benchX * mirror, repairFloor ? 0 : benchRow, Pick(style.Benches),
                workshop ? style.Tools : Pick(style.Stationery));
            Put((repairFloor ? benchX : benchX + 1) * mirror, benchRow, Pick(style.Benches),
                workshop ? Pick(style.Parts) : Pick(style.Drinks));
            Put(edge, rear, workshop ? Pick(style.Crates) : district.Locker);
            if (workshop)
                Put(-edge, 1 - depth, Pick(style.Freight));
            else
                Face(-edge, 1 - depth, district.LoungeChair, along * mirror);

            if (repairFloor)
            {
                Put(-3 * mirror, -1, _roomWall);
                var screenPane = AtLot(-3 * mirror, 0);
                Reserve(room, origin + screenPane);
                Window(screenPane.X, screenPane.Y);

                Put(0, 0, style.EndTable, district.Paper);
                Face(0, 1, style.FoldingChair, -back);
                Face(-3 * mirror, 1, district.Stool, along * mirror);
                Put(-edge, 1, district.CoatRack);
                Put(-mirror, rear, style.EndTable);
                Face(0, rear, district.Chair, -along * mirror);
                Put(width >= 7 ? -edge : edge, width >= 7 ? rear - 1 : -1, style.EndTable, district.Paper);
                if (width >= 7)
                {
                    Put(4 * mirror, -1, style.EndTable);
                    Put(4 * mirror, 1, style.Pallet);
                }

                Put(mirror, 1, style.Pallet);
                var packing = AtLot(-2 * mirror, rear);
                Add(packing.X, packing.Y, district.EvacuationPacking);
                LooseFiles(AtLot(-2 * mirror, -1));
            }
            else if (!workshop && cornerDesk)
            {
                var rail = width == 6 ? 4 : 5;
                var side = along * mirror;
                for (var x = 3; x <= rail; x++)
                for (var y = 1; y <= rear; y++)
                    Floors[origin + AtLot(x * mirror, y)] = district.ReadingRoom;

                for (var x = 3; x < rail; x++)
                    Put(x * mirror, 0, _roomWall);
                Put(rail * mirror, 0, district.CoatRack);
                Face(3 * mirror, 1, style.FoldingChair, -side);
                Face(4 * mirror, 1, district.Chair, rail == 4 ? back : side);
                if (rail == 5)
                    Put(rail * mirror, 1, style.EndTable);
                else
                {
                    var packing = AtLot(4 * mirror, -1);
                    Add(packing.X, packing.Y, district.EvacuationPacking);
                }
            }
            else if (stockroom)
            {
                if (depth == 3)
                {
                    Put(0, rear, style.EndTable, district.Paper);
                    Face(-mirror, rear, district.Stool, -back);
                    if (width > 6)
                        Put((screen + 1) * mirror, 0, district.CoatRack);
                }
                else
                {
                    Put(0, benchRow, style.EndTable, district.Paper);
                    Face(0, benchRow - 1, style.FoldingChair, back);
                    Face(-mirror, benchRow - 1, district.Stool, back);
                    Put(screen * mirror, -1, district.CoatRack);
                    if (width >= 7)
                    {
                        Put(3 * mirror, -1, style.EndTable);
                        Face(4 * mirror, -1, district.Armchair, -along * mirror);
                    }
                }
            }
        }
        else
        {
            var records = width >= 5 && depth >= 4 && !CornerShop(center, along, width);
            var meetingOffice = !records && width >= 6 && depth >= 4;
            var rear = depth - 1;
            if (records)
            {
                for (var x = 1 - width; x < -1; x++)
                {
                    if (x != -3)
                        Put(x * mirror, 0, _roomWall);
                }
                for (var y = 0; y < rear - 1; y++)
                    Put(-mirror, y, _roomWall);
                var archiveEntry = AtLot(-3 * mirror, 0);
                Passage(room, archiveEntry.X, archiveEntry.Y, style.OfficeDoor, back.X != 0);
                var archiveExit = AtLot(-mirror, rear - 1);
                Passage(room, archiveExit.X, archiveExit.Y, district.GlassDoor, along.X != 0);
                Put(-mirror, rear, _roomWall);

                for (var x = 1 - width; x < width; x++)
                for (var y = 0; y <= rear; y++)
                    Floors[origin + AtLot(x * mirror, y)] = y == 0 ? district.Boards : district.Study;

                Put(-2 * mirror, 1, style.EndTable, district.Paper);
                if (depth >= 5)
                    Face(-2 * mirror, 2, style.FoldingChair, -back);
                if (width == 5)
                {
                    Put(edge, -1, style.EndTable);
                    Face(3 * mirror, -1, district.Armchair, along * mirror);
                }
                else
                {
                    Put(mirror, 2, style.EndTable, district.Paper);
                    Face(mirror, 1, district.Chair, back);
                    if (width >= 7)
                    {
                        for (var x = depth == 4 ? 6 : 5; x < width; x++)
                            Put(x * mirror, 1, _roomWall);
                        Put(4 * mirror, rear, style.EndTable, district.Paper);
                        Face(5 * mirror, rear, style.FoldingChair, -along * mirror);
                    }
                }
            }
            else if (meetingOffice)
            {
                for (var x = 1 - width; x < width; x++)
                for (var y = 0; y <= rear; y++)
                    Floors[origin + AtLot(x * mirror, y)] = y >= 2 && x >= 4 ? district.Study : district.Boards;

                for (var x = 4; x < width; x++)
                {
                    if (x == width - 2 || x == width - 3)
                    {
                        var pane = AtLot(x * mirror, 1);
                        Reserve(room, origin + pane);
                        Window(pane.X, pane.Y);
                    }
                    else
                        Put(x * mirror, 1, _roomWall);
                }
                for (var y = 2; y < rear; y++)
                    Put(3 * mirror, y, _roomWall);
                var meetingDoor = AtLot(4 * mirror, rear);
                Passage(room, meetingDoor.X, meetingDoor.Y, district.GlassDoor, along.X != 0);

                Put(5 * mirror, 2, style.EndTable);
                Face(4 * mirror, 2, district.Armchair, along * mirror);
                if (depth >= 5 && width >= 7)
                    Face(5 * mirror, 3, style.FoldingChair, -back);
                else if (width >= 8)
                    Face(6 * mirror, 2, style.FoldingChair, -along * mirror);

                LooseFiles(AtLot(-edge + mirror, rear - 1));
                var papers = AtLot(-edge + 2 * mirror, rear - 1);
                Add(papers.X, papers.Y, district.Paper);
                LooseFiles(AtLot(3 * mirror, 1));
            }

            for (var x = 0; x <= 2; x++)
            {
                var bend = records && width == 5 && x == 2;
                Put(bend ? 0 : x * mirror, records && !bend ? -1 : 0, district.Counter,
                    x == 1 ? style.Monitor : Pick(style.Stationery));
            }
            if (!records && width >= 5)
            {
                Put(meetingOffice ? -edge : edge, meetingOffice ? rear : rear - 1, Pick(style.Filing));
                if (depth == 3)
                    Put(edge, 0, Pick(style.Filing));
                else
                    Put(meetingOffice ? -edge + mirror : edge - mirror, meetingOffice ? rear : rear - 1, Pick(style.Filing));
            }
            else
            {
                var files = width >= 7 && depth != 4 ? -4 * mirror : -edge;
                Put(files, 1, Pick(style.Filing));
                if (records && width == 5 && depth == 4)
                    Put(0, rear, Pick(style.Filing));
                else
                    Put(files, 2, Pick(style.Filing));
            }
            Put(edge, 1 - depth, district.CoatRack);
            Face(mirror, records ? 0 : 1, Pick(style.Chairs), -back);
            if (width >= 6 && depth >= 4)
            {
                Put(0, records ? 0 : 1, district.Counter, Pick(style.Stationery));
                var worktop = Pick(style.Desks);
                Put(records ? edge - mirror : edge, -1, worktop, Pick(style.Stationery));
                Put(edge, records ? -1 : 0, worktop, Pick(style.Drinks));
                Face(records ? edge : edge - mirror, meetingOffice ? -1 : 0, Pick(style.Chairs), records ? -back : along * mirror);
            }
            Put(-edge, 1 - depth, Pick(style.Amenities));
            Put(-edge, -1, style.EndTable, Pick(style.Drinks));
            Put(meetingOffice ? -edge + 2 * mirror : edge, records && width == 5 ? 2 : rear, Pick(style.Filing));
            Put(records ? -2 * mirror : 0, rear, district.Counter, Pick(style.Stationery));
            Put(records ? -3 * mirror : -mirror, rear, district.Counter, Pick(style.Drinks));
            if (random.Next(2) == 0)
            {
                Face(mirror, 1 - depth, district.Chair, back);
                Face(2 * mirror, 1 - depth, district.Chair, back);
            }
            else
            {
                Put(mirror, 1 - depth, Pick(style.Racks), Pick(style.Stationery));
                Face(2 * mirror, 1 - depth, district.Armchair, back);
            }
            if (width >= 5)
            {
                Put(-edge, records ? rear : 0, Pick(style.Filing));
                var desk = Pick(style.Desks);
                var station = records ? 3 * mirror : -edge + mirror;
                Put(station, records ? 1 : 0, desk, style.Monitor);
                Put(station + mirror, records ? 1 : 0, desk, Pick(style.Stationery));
                Face(station, records ? 2 : 1, Pick(style.Chairs), -back);
            }
            var paper = AtLot(-mirror, -1);
            Add(paper.X, paper.Y, Pick(style.OfficeClutter));
        }

        Shopfront(district, room, center, along * mirror, back, width, depth, tenant,
            mirror > 0 ? !linkedLeft : !linkedRight, mirror > 0 ? !linkedRight : !linkedLeft, markingStart);
        var palette = random.Next(district.FloorPalettes.Count + 1);
        if (palette == 0)
            return;

        var swaps = district.FloorPalettes[palette - 1];
        for (var x = room.Bounds.Left; x < room.Bounds.Right; x++)
        for (var y = room.Bounds.Bottom; y < room.Bounds.Top; y++)
        {
            var tile = new Vector2i(x, y);
            if (swaps.TryGetValue(Floors[tile], out var replacement))
                Floors[tile] = replacement;
        }
    }
}
