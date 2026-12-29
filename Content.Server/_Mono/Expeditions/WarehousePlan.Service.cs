using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Content.Shared._Mono.Expeditions;
using Robust.Shared.Prototypes;

namespace Content.Server._Mono.Expeditions;

internal sealed partial class WarehousePlan
{
    private async Task BuildServiceRooms(Deck deck, DistrictLevels settings, DistrictChart chart,
        HashSet<Vector2i> lining, HashSet<Vector2i> mounted, HashSet<Vector2i> passage,
        HashSet<Vector2i> bays, Random rng, Func<Task> suspend)
    {
        var directions = new[] { Vector2i.Up, Vector2i.Left, Vector2i.Down, Vector2i.Right };
        var openings = new HashSet<Vector2i>();
        var panels = new HashSet<Vector2i>();
        var rock = new HashSet<Vector2i>();
        foreach (var (tile, floor) in deck.Floors)
        {
            if (floor != settings.CaveFloor)
                continue;
            foreach (var step in directions)
                rock.Add(tile + step);
        }
        foreach (var (tile, item, _) in deck.Objects)
        {
            if (item != style.Rubble)
                continue;
            mounted.Add(tile);
            foreach (var step in directions)
                mounted.Add(tile + step);
        }

        bool Clear(Vector2i tile) => !deck.Floors.ContainsKey(tile) && !rock.Contains(tile);
        bool Entry(Vector2i tile, Vector2i step) => lining.Contains(tile) && !mounted.Contains(tile) &&
            passage.Contains(tile - step) && !bays.Contains(tile - step) && Clear(tile + step);

        void Enclose(Vector2i tile)
        {
            for (var x = -1; x <= 1; x++)
            for (var y = -1; y <= 1; y++)
            {
                var edge = tile + new Vector2i(x, y);
                if (deck.Floors.ContainsKey(edge))
                    continue;
                deck.Floors.Add(edge, style.Hardstand);
                lining.Add(edge);
                panels.Add(edge);
            }
        }

        var fronts = new List<Breach>();
        void Fronts(IEnumerable<Vector2i> lanes)
        {
            fronts.Clear();
            foreach (var tile in lanes)
            foreach (var step in directions)
            {
                if (Entry(tile + step, step))
                    fronts.Add(new Breach(tile + step, step));
            }
            rng.Shuffle(CollectionsMarshal.AsSpan(fronts));
        }

        Fronts(passage);
        var wings = new HashSet<Vector2i>();
        var hall = new HashSet<Vector2i>();
        var turns = new List<Vector2i>();
        var lamps = new List<Vector2i>();
        var count = 0;
        for (var i = 0; i < fronts.Count && count < settings.ServiceWings; i++)
        {
            if (i % 24 == 0)
                await suspend();
            var (start, step) = fronts[i];
            var along = step.X == 0 ? Vector2i.Right : Vector2i.Up;
            bool Pair(Vector2i tile) => Entry(tile, step) && Entry(tile + along, step);
            if (!Pair(start))
                continue;

            var run = rng.Next(9, 18) * (rng.Next(2) == 0 ? 1 : -1);
            var end = start + along * run;
            var loop = Pair(end);
            if (!loop && i < fronts.Count / 2)
                continue;

            var reach = rng.Next(6, 12);
            var elbow = start + step * reach;
            var jog = elbow + along * (run / 2);
            var tip = jog + step * rng.Next(3, 7);
            turns.Clear();
            turns.Add(start - step);
            turns.Add(elbow);
            turns.Add(jog);
            turns.Add(tip);
            if (loop)
            {
                turns.Add(tip + along * (run - run / 2));
                turns.Add(end - step);
            }

            hall.Clear();
            bool Trace()
            {
                for (var j = 1; j < turns.Count; j++)
                {
                    var a = turns[j - 1];
                    var b = turns[j];
                    var dir = new Vector2i(Math.Sign(b.X - a.X), Math.Sign(b.Y - a.Y));
                    var side = dir.X == 0 ? Vector2i.Right : Vector2i.Up;
                    for (var tile = a; ; tile += dir)
                    {
                        hall.Add(tile);
                        hall.Add(tile + side);
                        if (tile == b)
                            break;
                    }
                    if (j < turns.Count - 1)
                        hall.Add(b + Vector2i.One);
                }
                hall.Remove(start - step);
                hall.Remove(start - step + along);
                if (loop)
                {
                    hall.Remove(end - step);
                    hall.Remove(end - step + along);
                }
                foreach (var tile in hall)
                {
                    if (!Clear(tile) && tile != start && tile != start + along &&
                        !(loop && (tile == end || tile == end + along)))
                        return false;
                }
                return true;
            }
            if (!Trace())
                continue;

            foreach (var tile in hall)
            {
                if (lining.Remove(tile))
                    openings.Add(tile);
                deck.Floors[tile] = style.Aisle;
            }
            foreach (var tile in hall)
                Enclose(tile);
            for (var j = 1; j < turns.Count; j++)
            {
                chart.Tunnels.Add(turns[j - 1]);
                chart.Tunnels.Add(turns[j]);
            }
            passage.UnionWith(hall);
            wings.UnionWith(hall);
            count++;
            await suspend();
        }

        var rooms = 0;
        var kind = rng.Next(5);
        Fronts(passage);
        for (var i = 0; i < fronts.Count && rooms < settings.ServiceRooms; i++)
        {
            if (i % 32 == 0)
                await suspend();
            var front = fronts[i];
            var (door, step) = front;
            if (!Entry(door, step))
                continue;
            var along = front.Along;
            var width = rng.Next(4, 9);
            var depth = rng.Next(4, 7);
            var offset = rng.Next(1, width - 1);
            var corner = door + step - along * offset;
            bool Fits()
            {
                for (var x = 0; x < width; x++)
                for (var y = 0; y < depth; y++)
                {
                    if (!Clear(corner + along * x + step * y))
                        return false;
                }
                return true;
            }
            if (!Fits())
                continue;

            var floors = kind switch { 2 or 3 => style.Office, 1 => style.Storage, _ => style.Workshop };
            var floor = floors[rng.Next(floors.Count)];
            for (var x = 0; x < width; x++)
            for (var y = 0; y < depth; y++)
                deck.Floors.Add(corner + along * x + step * y, floor);
            for (var x = 0; x < width; x++)
            {
                Enclose(corner + along * x);
                Enclose(corner + along * x + step * (depth - 1));
            }
            for (var y = 1; y < depth - 1; y++)
            {
                Enclose(corner + step * y);
                Enclose(corner + step * y + along * (width - 1));
            }
            var angle = Angle.FromDegrees(step.X * 90 + (step.Y > 0 ? 180 : 0));
            lining.Remove(door);
            openings.Add(door);
            deck.Objects.Add((door, kind is 2 or 3 ? style.OfficeDoor : style.WorkshopDoor, angle));
            var light = corner + along * (offset < width / 2 ? width - 1 : 0);
            deck.Objects.Add((light, style.Lamp, angle));
            mounted.Add(light - step);
            var window = door + along * (offset < width / 2 ? 1 : -1);
            if (kind is 2 or 3 && lining.Contains(window) && !mounted.Contains(window) && passage.Contains(window - step))
            {
                lining.Remove(window);
                openings.Add(window);
                deck.Objects.Add((window, style.Window, Angle.Zero));
            }
            FurnishService(deck, corner, along, step, width, depth, kind, rng);
            kind = (kind + rng.Next(1, 5)) % 5;
            rooms++;
        }

        foreach (var tile in wings)
        {
            var nearby = false;
            foreach (var other in lamps)
            {
                if ((tile - other).LengthSquared >= settings.LightSpacing * settings.LightSpacing / 2)
                    continue;
                nearby = true;
                break;
            }
            if (nearby)
                continue;
            for (var i = 0; i < directions.Length; i++)
            {
                var panel = tile + directions[i];
                if (!lining.Contains(panel) || !mounted.Add(panel))
                    continue;
                deck.Objects.Add((tile, style.Lamp, Angle.FromDegrees(i * 90)));
                lamps.Add(tile);
                break;
            }
        }
        deck.Objects.RemoveAll(item => item.Prototype == style.Wall && openings.Contains(item.Tile));
        foreach (var tile in panels)
        {
            if (lining.Contains(tile))
                deck.Objects.Add((tile, style.Wall, Angle.Zero));
        }
    }

    private void FurnishService(Deck deck, Vector2i corner, Vector2i along, Vector2i inward,
        int width, int depth, int kind, Random rng)
    {
        if (rng.Next(2) == 0)
        {
            corner += along * (width - 1);
            along *= -1;
        }

        var back = depth - 1;
        var far = width - 1;
        var bay = rng.Next(2, far);
        var side = rng.Next(1, back - 1);
        EntProtoId Pick(List<EntProtoId> items) => items[rng.Next(items.Count)];
        Angle Face(Vector2i direction) => Angle.FromDegrees(direction.X * 90 + (direction.Y > 0 ? 180 : 0));
        void Put(int x, int y, EntProtoId item, Angle rotation = default) =>
            deck.Objects.Add((corner + along * x + inward * y, item, rotation));

        switch (kind)
        {
            case 0:
                var bench = Pick(style.Benches);
                Put(0, side + 1, bench);
                Put(0, side, style.Stool, Face(inward));
                Put(bay, back, bench);
                break;
            case 1:
                var rack = Pick(style.Racks);
                var shelf = rng.Next(1, far - 1);
                Put(shelf, back, rack);
                Put(shelf + 1, back, rack);
                Put(0, side, rack);
                if (side + 1 < back - 1)
                    Put(0, side + 1, rack);
                Put(far, side, Pick(style.Benches));
                break;
            case 2:
                Put(0, side, Pick(style.Desks));
                Put(0, side, style.Monitor, Face(inward));
                Put(0, side + 1, Pick(style.Chairs), Face(-inward));
                Put(bay, back, Pick(style.Filing));
                if (width >= 6)
                    Put(far, side, Pick(style.Filing));
                break;
            case 3:
                var table = width == 4 ? 1 : rng.Next(2, far - 1);
                Put(table, back, style.FoldingTable);
                Put(table + 1, back, style.FoldingChair, Face(-along));
                if (width > 4)
                    Put(table - 1, back, style.FoldingChair, Face(along));
                Put(far, side, Pick(style.Plants));
                break;
            case 4:
                Put(bay, back, style.Machine);
                Put(0, side, Pick(style.Benches));
                Put(0, side + 1, Pick(style.Racks));
                if (width >= 6)
                    Put(far, side, style.Machine);
                break;
        }
    }
}
