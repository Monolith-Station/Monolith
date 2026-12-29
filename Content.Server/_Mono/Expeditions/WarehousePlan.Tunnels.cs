using System.Threading.Tasks;
using Content.Shared._Mono.Expeditions;
using Robust.Shared.Prototypes;

namespace Content.Server._Mono.Expeditions;

internal sealed partial class WarehousePlan
{
    private async Task BuildTunnels(Deck deck, DistrictLevels settings, DistrictChart chart,
        List<Landing> stops, Random rng, Func<Task> suspend)
    {
        var lamps = new List<Vector2i>();
        var lining = new HashSet<Vector2i>();
        var bays = new HashSet<Vector2i>();
        var passage = new HashSet<Vector2i>();
        var fixtures = new HashSet<Vector2i>();
        var wall = style.Wall;

        void Run(Vector2i from, Vector2i to)
        {
            var step = new Vector2i(Math.Sign(to.X - from.X), Math.Sign(to.Y - from.Y));
            var side = step.X == 0 ? Vector2i.Right : Vector2i.Up;
            var count = 0;
            var start = from;
            for (var tile = from; ; tile += step)
            {
                var blocked = fixtures.Contains(tile) || fixtures.Contains(tile + side);
                if (!blocked)
                {
                    passage.Add(tile);
                    passage.Add(tile + side);
                    deck.Floors[tile] = style.Aisle;
                    deck.Floors[tile + side] = style.Plate;
                    if (++count % settings.LightSpacing == 0)
                        lamps.Add(tile);
                    if (tile != to)
                        continue;
                }

                if (count > 1)
                {
                    chart.Tunnels.Add(start);
                    chart.Tunnels.Add(blocked ? tile - step : tile);
                }
                if (tile == to)
                    break;
                count = 0;
                start = tile + step;
            }
        }

        for (var i = 0; i < stops.Count; i++)
        {
            var stop = stops[i];
            var tile = stop.Tile;
            chart.Stairs.Add(new DistrictStair(stop.Lot, tile, -1));
            deck.Objects.Add((tile, settings.Stairs, Angle.FromDegrees(stop.Front > 0 ? 0 : 180)));
            for (var x = -3; x <= 3; x++)
            for (var y = -3; y <= 3; y++)
            {
                var point = tile + new Vector2i(x, y);
                deck.Floors[point] = style.Workshop[i % style.Workshop.Count];
                bays.Add(point);
            }
            lamps.Add(tile + new Vector2i(-1, 3));
            lamps.Add(tile + new Vector2i(1, -3));
            var shaft = stop.Basement;
            for (var x = shaft.Left; x < shaft.Right; x++)
            for (var y = shaft.Bottom; y < shaft.Top; y++)
            {
                var point = new Vector2i(x, y);
                fixtures.Add(point);
                if (point != tile)
                    deck.Objects.Add((point, wall, Angle.Zero));
            }
            deck.Objects.Add((tile + stop.Step, settings.StairSign, Angle.FromDegrees(stop.Front > 0 ? 0 : 180)));
        }

        for (var i = 1; i < stops.Count; i++)
        {
            var from = stops[i - 1].Tile;
            var to = stops[i].Tile;
            if (rng.Next(2) == 0)
                (from, to) = (to, from);
            var bend = new Vector2i(to.X + (to.X >= from.X ? 2 : -3), from.Y + (from.Y <= to.Y ? -3 : 2));
            Run(new Vector2i(from.X, bend.Y), bend);
            Run(bend, new Vector2i(bend.X, to.Y));
            var outer = bend + new Vector2i(1, 1);
            if (!fixtures.Contains(outer) && passage.Add(outer))
                deck.Floors[outer] = style.Plate;
            await suspend();
        }

        foreach (var tile in deck.Floors.Keys)
        {
            for (var x = -1; x <= 1; x++)
            for (var y = -1; y <= 1; y++)
            {
                var neighbor = tile + new Vector2i(x, y);
                if (!deck.Floors.ContainsKey(neighbor))
                    lining.Add(neighbor);
            }
        }
        foreach (var tile in lining)
        {
            deck.Floors.Add(tile, style.Hardstand);
            deck.Objects.Add((tile, wall, Angle.Zero));
        }
        await suspend();

        var mounted = new HashSet<Vector2i>();
        bool Mount(Vector2i tile, EntProtoId item)
        {
            var lamp = item == style.Lamp;
            if (lamp && (!deck.Floors.ContainsKey(tile) || lining.Contains(tile) || fixtures.Contains(tile)))
                return false;
            for (var i = 0; i < 4; i++)
            {
                var offset = i switch { 0 => Vector2i.Up, 1 => Vector2i.Left, 2 => Vector2i.Down, _ => Vector2i.Right };
                var panel = tile + offset;
                if (!lining.Contains(panel) || !mounted.Add(panel))
                    continue;
                deck.Objects.Add((lamp ? tile : panel, item, Angle.FromDegrees(i * 90)));
                if (lamp)
                    fixtures.Add(tile);
                return true;
            }
            return false;
        }

        foreach (var stop in stops)
        {
            var tile = stop.Tile;
            var garage = chart.Lots[stop.Lot].Place is DistrictPlace.Garage or DistrictPlace.Workshop;
            for (var side = -1; side <= 1; side += 2)
            {
                var corner = tile + new Vector2i(3 * side, 3 * side);
                if (passage.Contains(corner) || !lining.Contains(corner + new Vector2i(side, 0)) ||
                    !lining.Contains(corner + new Vector2i(0, side)))
                    corner -= new Vector2i(0, 6 * side);
                if (passage.Contains(corner) || !Mount(corner, side > 0 ? settings.StairSign : garage ? style.WorkshopSign : style.DockSign))
                    continue;

                fixtures.Add(corner);
                deck.Objects.Add((corner, side < 0 ? style.Cabinets[rng.Next(style.Cabinets.Count)] :
                    garage ? style.Machine : style.Freight[rng.Next(style.Freight.Count)], Angle.Zero));
                var bench = corner - new Vector2i(side, 0);
                if (passage.Contains(bench))
                    continue;
                fixtures.Add(bench);
                deck.Objects.Add((bench, side < 0 ? style.Benches[rng.Next(style.Benches.Count)] : style.Pallet, Angle.Zero));
                deck.Objects.Add((bench, side < 0 ? style.Parts[rng.Next(style.Parts.Count)] : style.Packing[rng.Next(style.Packing.Count)], Angle.Zero));
            }
        }
        foreach (var tile in lamps)
        {
            if (Mount(tile, style.Lamp))
                continue;
            if (bays.Contains(tile))
                Mount(tile + Vector2i.Left, style.Lamp);
            else if (!Mount(tile + Vector2i.Right, style.Lamp))
                Mount(tile + Vector2i.Up, style.Lamp);
        }

        await BuildCaves(deck, settings, lining, mounted, passage, bays, rng, suspend);
        await BuildServiceRooms(deck, settings, chart, lining, mounted, passage, bays, rng, suspend);
    }
}
