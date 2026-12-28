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
    }

    internal sealed class Storeys(DistrictLevels settings, DistrictChart chart)
    {
        internal DistrictLevels Settings = settings;
        internal DistrictChart Chart = chart;
        internal Deck Basement = new();
        internal Deck Street = new();
        internal Deck[] Upper = [new(), new(), new()];
    }

    private record struct Landing(int Lot, Vector2i Tile, int X, int Y);

    internal async Task<Storeys> PlanLevels(FreightDistrictDunGen district, DistrictLevels settings,
        DistrictChart chart, Random rng, Func<Task> suspend)
    {
        var plan = new Storeys(settings, chart);
        var occupied = new HashSet<Vector2i>(Contents.Count);
        foreach (var prop in Contents)
            occupied.Add(prop.Tile);
        foreach (var mark in Markings)
            occupied.Add(mark.Tile);
        if (PatrolRoute != null)
            occupied.UnionWith(PatrolRoute);
        await suspend();

        bool Clear(Vector2i stair)
        {
            if (occupied.Contains(stair))
                return false;

            for (var x = -1; x <= 1; x++)
            for (var y = -1; y <= 1; y++)
            {
                var tile = stair + new Vector2i(x, y);
                if (!Floors.ContainsKey(tile) || Fixtures.ContainsKey(tile) || Dungeon.Entrances.Contains(tile) ||
                    Dungeon.RoomExteriorTiles.Contains(tile) || Dungeon.CorridorExteriorTiles.Contains(tile) ||
                    tile == JammerFloor || tile == ChargeFloor || tile == FreightDesk || tile == LabDesk || tile == SurplusDesk)
                    return false;
            }
            return true;
        }

        var upper = new List<Landing>();
        var service = new List<Landing>();
        for (var i = 0; i < chart.Lots.Count; i++)
        {
            if (i % 32 == 0)
                await suspend();
            var (box, place) = chart.Lots[i];
            var basement = place is DistrictPlace.Garage or DistrictPlace.Workshop or DistrictPlace.Warehouse or DistrictPlace.Plaza;
            if (!basement && (place is not (DistrictPlace.PostOffice or DistrictPlace.Office or DistrictPlace.Housing or
                    DistrictPlace.Bookshop or DistrictPlace.Practice or DistrictPlace.Classroom or DistrictPlace.Grocer) ||
                box.Width < 11 || box.Height < 10))
                continue;

            var choices = 0;
            var landing = default(Landing);
            for (var x = box.Left + 2; x < box.Right - 2; x++)
            for (var y = box.Bottom + 2; y < box.Top - 2; y++)
            {
                var dx = Math.Min(x - box.Left, box.Right - 1 - x);
                var dy = Math.Min(y - box.Bottom, box.Top - 1 - y);
                if (!basement && (dx > 3 || dy > 3))
                    continue;
                var tile = new Vector2i(x, y);
                if (place == DistrictPlace.Warehouse && (Math.Abs(x - origin.X) < 4 || Math.Abs(y - origin.Y) < 3) ||
                    place == DistrictPlace.Plaza && Math.Abs(x - box.Center.X) < 3 && Math.Abs(y - box.Center.Y) < 3 ||
                    !Clear(tile) || rng.Next(++choices) != 0)
                    continue;
                landing = new Landing(i, tile, x < box.Center.X ? 1 : -1, y < box.Center.Y ? 1 : -1);
            }

            if (choices > 0)
                (basement ? service : upper).Add(landing);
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
            await BuildTunnels(plan.Basement, settings, chart, stops, rng, suspend);
        return plan;
    }
}
