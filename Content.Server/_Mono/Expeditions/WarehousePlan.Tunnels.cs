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
        var wall = style.Wall;
        void Run(Vector2i from, Vector2i to)
        {
            if (from == to)
                return;

            chart.Tunnels.Add(from);
            chart.Tunnels.Add(to);
            var step = new Vector2i(Math.Sign(to.X - from.X), Math.Sign(to.Y - from.Y));
            var side = step.X == 0 ? Vector2i.Right : Vector2i.Up;
            var count = 0;
            for (var tile = from; ; tile += step)
            {
                passage.Add(tile);
                passage.Add(tile + side);
                deck.Floors[tile] = style.Aisle;
                deck.Floors[tile + side] = style.Plate;
                if (++count % settings.LightSpacing == 0)
                    lamps.Add(tile);
                if (tile == to)
                    break;
            }
        }

        for (var i = 0; i < stops.Count; i++)
        {
            var stop = stops[i];
            var tile = stop.Tile;
            chart.Stairs.Add(new DistrictStair(stop.Lot, tile, -1));
            deck.Objects.Add((tile, settings.Stairs, Angle.Zero));
            for (var x = -3; x <= 3; x++)
            for (var y = -2; y <= 2; y++)
            {
                var point = tile + new Vector2i(x, y);
                deck.Floors[point] = style.Workshop[i % style.Workshop.Count];
                bays.Add(point);
            }
            lamps.Add(tile + new Vector2i(-1, 2));
            lamps.Add(tile + new Vector2i(1, -2));
            if (i == 0)
                continue;

            var previous = stops[i - 1].Tile;
            var bend = rng.Next(2) == 0 ? new Vector2i(tile.X, previous.Y) : new Vector2i(previous.X, tile.Y);
            Run(previous, bend);
            Run(bend, tile);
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
        var fixtures = new HashSet<Vector2i>();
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
                var corner = tile + new Vector2i(3 * side, 2 * side);
                if (!lining.Contains(corner + new Vector2i(side, 0)) || !lining.Contains(corner + new Vector2i(0, side)))
                    corner -= new Vector2i(0, 4 * side);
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
    }
}
