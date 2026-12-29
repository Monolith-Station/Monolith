using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Content.Shared._Mono.Expeditions;
using Robust.Shared.Prototypes;

namespace Content.Server._Mono.Expeditions;

internal sealed partial class WarehousePlan
{
    private enum ServiceRoom : byte
    {
        Closet,
        Workshop,
        Stores,
        Machinery,
        Controls,
        Office,
    }

    private static Angle ServiceFacing(Vector2i step) => Angle.FromDegrees(step.X * 90 + (step.Y > 0 ? 180 : 0));

    private async Task BuildServiceRooms(Deck deck, DistrictLevels settings, DistrictChart chart,
        HashSet<Vector2i> lining, HashSet<Vector2i> mounted, HashSet<Vector2i> passage,
        HashSet<Vector2i> bays, Random rng, Func<Task> suspend)
    {
        var directions = new[] { Vector2i.Up, Vector2i.Left, Vector2i.Down, Vector2i.Right };
        var openings = new HashSet<Vector2i>();
        var rock = new HashSet<Vector2i>();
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
                deck.Objects.Add((edge, style.Wall, Angle.Zero));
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

            var run = rng.Next(8, 16) * (rng.Next(2) == 0 ? 1 : -1);
            var end = start + along * run;
            var loop = Pair(end) && rng.Next(3) != 0;
            if (!loop && i < fronts.Count / 4)
                continue;

            var reach = rng.Next(7, 13);
            var elbow = start + step * reach;
            var jog = elbow + along * (run / 2);
            var tip = jog + step * rng.Next(4, 9);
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

        await BuildCaves(deck, settings, lining, mounted, passage, bays, rng, suspend);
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

        var rooms = new List<(Box2i Bounds, ServiceRoom Kind)>();
        var owners = new Dictionary<Vector2i, int>();
        var reserved = new HashSet<Vector2i>();
        var growth = new List<Breach>();
        var exits = new List<Breach>();
        var panels = new List<Breach>();
        var office = false;
        Fronts(passage);

        bool Panel(Breach face) => lining.Contains(face.Wall) && !mounted.Contains(face.Wall) &&
            !rock.Contains(face.Wall) && !reserved.Contains(face.Wall - face.Outward);

        void Door(Breach face, bool wooden)
        {
            var (wall, step) = face;
            reserved.Add(wall - step);
            reserved.Add(wall + step);
            lining.Remove(wall);
            openings.Add(wall);
            deck.Objects.Add((wall, wooden ? style.OfficeDoor : style.WorkshopDoor, ServiceFacing(step)));
        }

        bool Grow(Breach face)
        {
            var (door, step) = face;
            if (!Panel(face) || !Clear(door + step))
                return false;

            var along = face.Along;
            var source = door - step;
            var parent = owners.GetValueOrDefault(source, -1);
            var closet = parent >= 0 && rng.Next(4) == 0;
            var width = closet ? rng.Next(2, 4) : rng.Next(3, 8);
            var depth = closet ? 3 : rng.Next(3, 6);
            var corner = door + step - along * rng.Next(width);
            var opposite = corner + along * (width - 1) + step * (depth - 1);
            var room = new Box2i(Math.Min(corner.X, opposite.X), Math.Min(corner.Y, opposite.Y),
                Math.Max(corner.X, opposite.X) + 1, Math.Max(corner.Y, opposite.Y) + 1);
            for (var x = room.Left; x < room.Right; x++)
            for (var y = room.Bottom; y < room.Top; y++)
            {
                if (!Clear(new Vector2i(x, y)))
                    return false;
            }

            var desk = !office && parent >= 0 && width >= 4 && depth >= 4 && width * depth <= 20 && style.MatchingWood.Count > 0;
            var kind = desk ? ServiceRoom.Office : closet ? ServiceRoom.Closet :
                (ServiceRoom) rng.Next((int) ServiceRoom.Workshop, (int) ServiceRoom.Office);
            office |= desk;
            var floor = desk ? style.MatchingWood[rng.Next(style.MatchingWood.Count)] :
                kind is ServiceRoom.Workshop or ServiceRoom.Machinery
                    ? style.Workshop[rng.Next(style.Workshop.Count)]
                    : style.Hardstand;
            Door(face, desk);
            for (var x = room.Left; x < room.Right; x++)
            for (var y = room.Bottom; y < room.Top; y++)
            {
                var tile = new Vector2i(x, y);
                deck.Floors.Add(tile, floor);
                owners.Add(tile, rooms.Count);
            }
            rooms.Add((room, kind));

            var lit = false;

            var first = growth.Count;
            exits.Clear();
            void Edge(Vector2i tile, Vector2i outward)
            {
                Enclose(tile);
                var edge = new Breach(tile + outward, outward);
                if (!Panel(edge))
                    return;
                if (!lit)
                {
                    lit = true;
                    mounted.Add(edge.Wall);
                    reserved.Add(tile);
                    deck.Objects.Add((tile, style.Lamp, ServiceFacing(-outward)));
                    return;
                }
                var next = edge.Wall + outward;
                var other = owners.GetValueOrDefault(next, -1);
                if (other != parent && !reserved.Contains(next) && (other >= 0 || passage.Contains(next) && !bays.Contains(next)))
                    exits.Add(edge);
                else if (Clear(next))
                {
                    panels.Add(edge);
                    if (!closet)
                        growth.Add(edge);
                }
            }

            for (var x = 0; x < width; x++)
            {
                Edge(corner + along * x, -step);
                Edge(opposite - along * x, step);
            }
            for (var y = 0; y < depth; y++)
            {
                Edge(corner + step * y, -along);
                Edge(opposite - step * y, along);
            }
            rng.Shuffle(CollectionsMarshal.AsSpan(growth)[first..]);
            if (exits.Count > 0)
                Door(exits[rng.Next(exits.Count)], false);
            return true;
        }

        var attempts = 0;
        var cluster = 0;
        for (var i = 0; rooms.Count < settings.ServiceRooms;)
        {
            if (++attempts % 24 == 0)
                await suspend();
            if (growth.Count == 0)
            {
                if (i == fronts.Count)
                    break;
                cluster = rooms.Count + rng.Next(5, 9);
                Grow(fronts[i++]);
            }
            else
            {
                var face = growth[^1];
                growth.RemoveAt(growth.Count - 1);
                if (Grow(face) && rooms.Count >= cluster && i < fronts.Count)
                    growth.Clear();
            }
        }

        var crawl = new List<Vector2i>();
        bool Bypass(Breach from, int room)
        {
            var (wall, step) = from;
            if (!Panel(from))
                return false;

            var shift = from.Along * (rng.Next(2) == 0 ? 1 : -1);
            var turn = rng.Next(2, 5);
            var across = rng.Next(1, 4);
            var tile = wall;
            crawl.Clear();
            for (var i = 0; i < 12; i++)
            {
                tile += i >= turn && i < turn + across ? shift : step;
                if (Clear(tile))
                {
                    crawl.Add(tile);
                    continue;
                }

                var to = new Breach(tile, -step);
                var end = tile + step;
                if (i <= turn + across || !Panel(to) || !owners.TryGetValue(end, out var other) || room == other)
                    return false;

                var elbow = crawl[turn - 1];
                var backing = elbow - shift;
                if (mounted.Contains(backing) || deck.Floors.ContainsKey(backing) && !lining.Contains(backing))
                    return false;

                Door(from, false);
                Door(to, false);
                foreach (var point in crawl)
                    deck.Floors.Add(point, style.Plating);
                foreach (var point in crawl)
                    Enclose(point);
                mounted.Add(backing);
                deck.Objects.Add((elbow, style.Lamp, ServiceFacing(shift)));
                return true;
            }
            return false;
        }

        rng.Shuffle(CollectionsMarshal.AsSpan(panels));
        var cuts = 0;
        for (var j = 0; j < panels.Count && cuts < rooms.Count / 6; j++)
        {
            if (j % 64 == 0)
                await suspend();
            var face = panels[j];
            if (Bypass(face, owners[face.Wall - face.Outward]))
                cuts++;
        }

        foreach (var (room, kind) in rooms)
            OutfitService(deck, room, reserved, kind, rng, directions);

        foreach (var wall in lining)
        {
            if (mounted.Contains(wall) || rock.Contains(wall))
                continue;
            foreach (var step in directions)
            {
                var near = wall - step;
                var far = wall + step;
                if (!owners.ContainsKey(near) || !passage.Contains(far) || bays.Contains(far) || rng.Next(5) != 0)
                    continue;
                openings.Add(wall);
                mounted.Add(wall);
                deck.Objects.Add((wall, style.Window, Angle.Zero));
                break;
            }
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
    }

    private void OutfitService(Deck deck, Box2i room, HashSet<Vector2i> reserved, ServiceRoom kind,
        Random rng, Vector2i[] directions)
    {
        var limit = kind switch { ServiceRoom.Closet => 2, ServiceRoom.Stores or ServiceRoom.Office => 4, _ => 3 };
        var first = rng.Next(directions.Length);
        var reverse = rng.Next(2) == 0;
        var start = default(Vector2i);
        var along = default(Vector2i);
        var inward = default(Vector2i);
        var length = 0;
        for (var side = 0; side < directions.Length && length < limit; side++)
        {
            var step = directions[(first + side) % directions.Length];
            var tangent = step.X == 0 ? Vector2i.Right : Vector2i.Up;
            var span = step.X == 0 ? room.Right - room.Left : room.Top - room.Bottom;
            var edge = new Vector2i(step.X < 0 ? room.Right - 1 : room.Left,
                step.Y < 0 ? room.Top - 1 : room.Bottom);
            if (reverse)
            {
                edge += tangent * (span - 1);
                tangent *= -1;
            }

            var run = 0;
            for (var i = 0; i < span && length < limit; i++)
            {
                var tile = edge + tangent * i;
                run = reserved.Contains(tile) ? 0 : run + 1;
                if (run <= length)
                    continue;
                start = tile - tangent * (run - 1);
                along = tangent;
                inward = step;
                length = run;
            }
        }

        if (length == 0)
            return;

        EntProtoId Pick(List<EntProtoId> items) => items[rng.Next(items.Count)];
        var station = kind is ServiceRoom.Controls or ServiceRoom.Office;
        var bank = kind switch
        {
            ServiceRoom.Closet => Pick(style.Cabinets),
            ServiceRoom.Stores => Pick(style.Racks),
            ServiceRoom.Machinery => style.Machine,
            ServiceRoom.Office => Pick(style.Desks),
            _ => Pick(style.Benches),
        };
        for (var i = 0; i < length; i++)
        {
            var tile = start + along * i;
            var item = kind switch
            {
                ServiceRoom.Workshop when i > 0 && i == length - 1 => Pick(style.Cabinets),
                ServiceRoom.Controls or ServiceRoom.Office when i == 1 => Pick(style.Chairs),
                ServiceRoom.Office when i > 1 => Pick(style.Filing),
                ServiceRoom.Controls when i > 1 => Pick(style.Cabinets),
                _ => bank,
            };
            deck.Objects.Add((tile, item, ServiceFacing(station && i == 1 ? -along : inward)));
            if (station && length >= 2 && i == 0)
                deck.Objects.Add((tile, style.Monitor, ServiceFacing(along)));
        }

        var depth = inward.X == 0 ? room.Height : room.Width;
        if (depth < 4 || kind == ServiceRoom.Closet)
            return;

        var stock = kind switch
        {
            ServiceRoom.Workshop => Pick(style.Racks),
            ServiceRoom.Machinery => Pick(style.Benches),
            ServiceRoom.Office => Pick(style.Filing),
            _ => Pick(style.Cabinets),
        };
        for (var i = 0; i < length; i++)
        {
            var tile = start + along * i + inward * (depth - 1);
            if (!reserved.Contains(tile))
                deck.Objects.Add((tile, stock, ServiceFacing(-inward)));
        }
    }
}
