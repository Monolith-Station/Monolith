using System.Threading.Tasks;
using Content.Shared._Mono.Expeditions;
using Content.Shared.Maps;
using Robust.Shared.Prototypes;

namespace Content.Server._Mono.Expeditions;

internal sealed partial class WarehousePlan
{
    internal sealed class Deck
    {
        internal Dictionary<Vector2i, ProtoId<ContentTileDefinition>> Floors = new();
        internal List<(Vector2i Tile, EntProtoId Prototype, Angle Rotation)> Objects = new();
        internal List<Vector2i> Cover = new();
        internal List<Vector2i> Grime = new();
    }

    internal sealed class Storeys(DistrictLevels settings, DistrictChart chart)
    {
        internal DistrictLevels Settings = settings;
        internal DistrictChart Chart = chart;
        internal Deck Basement = new();
        internal Deck Street = new();
        internal Deck[] Upper = [new(), new(), new()];
    }

    private record struct Landing(int Lot, Vector2i Tile, int X, int Y, int Front, bool Railed)
    {
        public Vector2i Step => new(0, Front);
        public Box2i Street => Well(-Front, Railed ? 0 : 1);
        public Box2i Basement => Well(Front, 1);

        private Box2i Well(int back, int radius) =>
            Box2i.FromDimensions(Tile.X - radius, Math.Min(Tile.Y, Tile.Y + back), radius * 2 + 1, 2);
    }

    private EntProtoId LotWall(Vector2i corner) =>
        Fixtures.TryGetValue(corner, out var wall) && _walls.Contains(wall) ? wall : style.Wall;

    private void StreetStair(Deck street, Landing site, DistrictLevels settings, EntProtoId wall)
    {
        var bounds = site.Street;
        for (var x = bounds.Left; x < bounds.Right; x++)
        for (var y = bounds.Bottom; y < bounds.Top; y++)
        {
            var tile = new Vector2i(x, y);
            if (tile != site.Tile && !Fixtures.ContainsKey(tile))
                street.Objects.Add((tile, wall, Angle.Zero));
        }

        street.Objects.Add((site.Tile - site.Step, settings.StairSign, Angle.FromDegrees(site.Front > 0 ? 180 : 0)));
        if (site.Railed)
        {
            street.Objects.Add((site.Tile + Vector2i.Left, settings.Handrail, Angle.FromDegrees(90)));
            street.Objects.Add((site.Tile + Vector2i.Right, settings.Handrail, Angle.FromDegrees(-90)));
        }
    }

    internal async Task<Storeys> PlanLevels(FreightDistrictDunGen district, DistrictLevels settings,
        DistrictChart chart, Random rng, Func<Task> suspend)
    {
        var plan = new Storeys(settings, chart);
        var occupied = new HashSet<Vector2i>(Contents.Count);
        var reserved = new HashSet<Vector2i>(Markings.Count);
        foreach (var (tile, item, rotation) in Contents)
        {
            occupied.Add(tile);
            if (item != style.OfficeDoor && item != district.GlassDoor && item != style.WorkshopDoor &&
                item != style.Shutter && item != style.OpenShutter)
                continue;
            var normal = Math.Abs(Math.Sin(rotation.Theta)) > 0.5 ? Vector2i.Right : Vector2i.Up;
            reserved.Add(tile + normal);
            reserved.Add(tile - normal);
        }
        foreach (var (_, approach) in _serviceAisles)
            occupied.Add(approach);
        foreach (var mark in Markings)
            reserved.Add(mark.Tile);
        if (PatrolRoute != null)
            occupied.UnionWith(PatrolRoute);
        await suspend();

        var directions = new[] { Vector2i.Up, Vector2i.Down, Vector2i.Left, Vector2i.Right };
        var nearby = new HashSet<Vector2i>();
        var pending = new Queue<Vector2i>();
        bool Walkable(Vector2i tile) => Floors.ContainsKey(tile) && !Fixtures.ContainsKey(tile) &&
            !Dungeon.RoomExteriorTiles.Contains(tile) && !Dungeon.CorridorExteriorTiles.Contains(tile);

        bool Reachable(Vector2i tile) => nearby.Contains(tile + Vector2i.Up) || nearby.Contains(tile + Vector2i.Down) ||
            nearby.Contains(tile + Vector2i.Left) || nearby.Contains(tile + Vector2i.Right);

        bool Clear(Landing site)
        {
            var approach = site.Tile + site.Step;
            if (!Walkable(approach) || occupied.Contains(approach) || occupied.Contains(site.Tile - site.Step))
                return false;

            if (site.Railed)
            {
                var left = site.Tile + Vector2i.Left;
                var right = site.Tile + Vector2i.Right;
                if (!Walkable(left) || !Walkable(right) || occupied.Contains(left) || occupied.Contains(right))
                    return false;
            }

            var pocket = site.Street;
            for (var x = pocket.Left; x < pocket.Right; x++)
            for (var y = pocket.Bottom; y < pocket.Top; y++)
            {
                var tile = new Vector2i(x, y);
                if (tile != site.Tile && Fixtures.TryGetValue(tile, out var fixture) && _walls.Contains(fixture))
                    continue;
                if (!Walkable(tile) || occupied.Contains(tile) || reserved.Contains(tile) || Dungeon.Entrances.Contains(tile) ||
                    tile == JammerFloor || tile == ChargeFloor || tile == FreightDesk || tile == LabDesk || tile == SurplusDesk)
                    return false;
            }

            nearby.Clear();
            nearby.Add(approach);
            pending.Enqueue(approach);
            var area = pocket.Enlarged(3);
            while (pending.TryDequeue(out var tile))
            {
                foreach (var step in directions)
                {
                    var next = tile + step;
                    if (!area.ContainsTile(next) || pocket.ContainsTile(next) || nearby.Contains(next) || !Walkable(next))
                        continue;
                    nearby.Add(next);
                    pending.Enqueue(next);
                }
            }
            if (nearby.Count < 3)
                return false;

            for (var x = pocket.Left; x < pocket.Right; x++)
            for (var y = pocket.Bottom; y < pocket.Top; y++)
            {
                var tile = new Vector2i(x, y);
                if (Fixtures.ContainsKey(tile))
                    continue;
                foreach (var step in directions)
                {
                    var next = tile + step;
                    if (pocket.ContainsTile(next) || nearby.Contains(next))
                        continue;
                    if (Walkable(next) || Fixtures.TryGetValue(next, out var fixture) && !_walls.Contains(fixture) && !Reachable(next))
                        return false;
                }
            }
            return true;
        }

        var choices = new List<Landing>();
        var upper = new List<Landing>();
        var service = new List<Landing>();
        for (var i = 0; i < chart.Lots.Count; i++)
        {
            if (i % 32 == 0)
                await suspend();
            var (box, place) = chart.Lots[i];
            var plaza = place == DistrictPlace.Plaza;
            var basement = plaza || place is DistrictPlace.Garage or DistrictPlace.Workshop or DistrictPlace.Warehouse;
            if (!basement && (place is not (DistrictPlace.PostOffice or DistrictPlace.Office or DistrictPlace.Housing or
                    DistrictPlace.Bookshop or DistrictPlace.Practice or DistrictPlace.Classroom or DistrictPlace.Grocer) ||
                box.Width < 11 || box.Height < 10))
                continue;

            choices.Clear();
            for (var x = box.Left + 1; x < box.Right - 1; x++)
            for (var y = box.Bottom + 2; y < box.Top - 2; y++)
            {
                var dx = Math.Min(x - box.Left, box.Right - 1 - x);
                var dy = Math.Min(y - box.Bottom, box.Top - 1 - y);
                if (!basement && (dx > 4 || dy > 3))
                    continue;
                var tile = new Vector2i(x, y);
                if (place == DistrictPlace.Warehouse && (Math.Abs(x - origin.X) < 4 || Math.Abs(y - origin.Y) < 3) ||
                    plaza && (x != box.Left + box.Width / 2 || Math.Abs(y - box.Bottom - box.Height / 2) < 4) ||
                    !Walkable(tile) || occupied.Contains(tile) || reserved.Contains(tile))
                    continue;
                for (var front = -1; front <= 1; front += 2)
                    choices.Add(new Landing(i, tile, x < box.Center.X ? 1 : -1, y < box.Center.Y ? 1 : -1, front, plaza));
            }

            while (choices.Count > 0)
            {
                var index = rng.Next(choices.Count);
                var site = choices[index];
                if (Clear(site))
                {
                    (basement ? service : upper).Add(site);
                    break;
                }
                choices[index] = choices[^1];
                choices.RemoveAt(choices.Count - 1);
            }
        }

        var towers = new List<Landing>();
        for (var i = 0; i < settings.Towers && upper.Count > 0; i++)
        {
            var best = int.MinValue;
            var pick = 0;
            for (var j = 0; j < upper.Count; j++)
            {
                var candidate = upper[j];
                var (box, place) = chart.Lots[candidate.Lot];
                var score = box.Width + box.Height + rng.Next(10);
                if (i == 0 && place is DistrictPlace.PostOffice or DistrictPlace.Office or DistrictPlace.Bookshop ||
                    i == 1 && place == DistrictPlace.Housing)
                    score += 50;
                if (towers.Exists(t => chart.Lots[t.Lot].Place == place))
                    score -= 20;
                if (score <= best)
                    continue;
                best = score;
                pick = j;
            }

            var site = upper[pick];
            towers.Add(site);
            var bounds = chart.Lots[site.Lot].Bounds;
            upper.RemoveAll(other => chart.Lots[other.Lot].Bounds.Intersects(bounds) ||
                chart.Sector(other.Tile) == chart.Sector(site.Tile));
            BuildTower(plan, district, settings, chart, site, i == 0, rng);
            await suspend();
        }

        var stops = new List<Landing>();
        while (stops.Count < settings.ServiceStops && service.Count > 0)
        {
            var best = float.MaxValue;
            var pick = 0;
            for (var i = 0; i < service.Count; i++)
            {
                var candidate = service[i];
                var place = chart.Lots[candidate.Lot].Place;
                var distance = (candidate.Tile - (stops.Count == 0 ? origin : stops[^1].Tile)).Length + rng.Next(15);
                if (stops.Count == 0 && place == DistrictPlace.Warehouse || stops.Count == 1 && place == DistrictPlace.Plaza)
                    distance = 0;
                if (distance >= best)
                    continue;
                best = distance;
                pick = i;
            }
            var next = service[pick];
            stops.Add(next);
            service.RemoveAll(other => (next.Tile - other.Tile).Length < 14);
        }
        if (stops.Count >= 2)
        {
            foreach (var stop in stops)
                StreetStair(plan.Street, stop, settings, LotWall(chart.Lots[stop.Lot].Bounds.BottomLeft));
            await BuildTunnels(plan.Basement, settings, chart, stops, rng, suspend);
        }
        await BuildRoofs(plan, suspend);
        foreach (var tile in plan.Basement.Floors.Keys)
        {
            var chunk = new Vector2i(tile.X >> 3, tile.Y >> 3);
            chart.Basement[chunk] = chart.Basement.GetValueOrDefault(chunk) | 1UL << ((tile.Y & 7) * 8 + (tile.X & 7));
        }
        return plan;
    }

    private async Task BuildRoofs(Storeys plan, Func<Task> suspend)
    {
        var chart = plan.Chart;
        var slab = plan.Upper[0];
        var peak = plan.Upper[1];
        var openings = new HashSet<Vector2i>();
        foreach (var stair in chart.Stairs)
        {
            if (stair.From == 0)
                openings.Add(stair.Tile);
        }
        for (var i = 0; i < chart.Lots.Count; i++)
        {
            var lot = chart.Lots[i];
            if (lot.Place == DistrictPlace.Park)
                continue;

            foreach (var stair in chart.Stairs)
            {
                if (stair.Lot == i && stair.From >= 0)
                    lot.Roof = (byte) Math.Max(lot.Roof, stair.From + 1);
            }
            if (lot.Roof > 0)
            {
                chart.Lots[i] = lot;
                continue;
            }

            var box = lot.Bounds;
            lot.Pitched = box.Width >= 5 && box.Height >= 5 && lot.Place is not
                (DistrictPlace.Warehouse or DistrictPlace.Works or DistrictPlace.Garage or DistrictPlace.Workshop);
            for (var j = 0; lot.Pitched && j < chart.Lots.Count; j++)
            {
                var other = chart.Lots[j].Bounds;
                if (j != i && other.Left < box.Right && other.Right > box.Left &&
                    other.Bottom < box.Top && other.Top > box.Bottom)
                    lot.Pitched = false;
            }
            lot.Roof = lot.Pitched ? (byte) 2 : (byte) 1;
            chart.Lots[i] = lot;
            for (var x = box.Left; x < box.Right; x++)
            for (var y = box.Bottom; y < box.Top; y++)
            {
                var tile = new Vector2i(x, y);
                if (openings.Contains(tile) || !slab.Floors.TryAdd(tile, style.Hardstand) || !lot.Pitched)
                    continue;

                var dx = Math.Min(x - box.Left, box.Right - 1 - x);
                var dy = Math.Min(y - box.Bottom, box.Top - 1 - y);
                if (dx > 0 && dy > 0)
                {
                    peak.Floors.Add(tile, plan.Settings.Shingles);
                    if (dx == 1 || dy == 1)
                        slab.Objects.Add((tile, style.Wall, Angle.Zero));
                    continue;
                }

                var corner = dx == 0 && dy == 0;
                var north = y == box.Top - 1;
                var east = x == box.Right - 1;
                var angle = corner ? (north ? (east ? 180 : -90) : (east ? 90 : 0)) :
                    dx == 0 ? (east ? 90 : -90) : north ? 180 : 0;
                slab.Objects.Add((tile, corner ? plan.Settings.RoofCorner : plan.Settings.Eaves, Angle.FromDegrees(angle)));
            }
            await suspend();
        }
    }
}
