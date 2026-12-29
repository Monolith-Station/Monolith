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
        Squat,
        Mess,
        Ruins,
    }

    private static Angle ServiceFacing(Vector2i step) => Angle.FromDegrees(step.X * 90 + (step.Y > 0 ? 180 : 0));

    private async Task BuildServiceRooms(Deck deck, DistrictLevels settings,
        HashSet<Vector2i> lining, HashSet<Vector2i> mounted, HashSet<Vector2i> passage,
        HashSet<Vector2i> bays, HashSet<Vector2i> fixtures, Random rng, Func<Task> suspend)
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
        foreach (var tile in passage)
        foreach (var step in directions)
        {
            if (Entry(tile + step, step))
                fronts.Add(new Breach(tile + step, step));
        }
        rng.Shuffle(CollectionsMarshal.AsSpan(fronts));

        var rooms = new List<(Box2i Bounds, ServiceRoom Kind)>();
        var owners = new Dictionary<Vector2i, int>();
        var reserved = new HashSet<Vector2i>(fixtures);
        var growth = new List<Breach>();
        var deferred = new List<Breach>();
        var exits = new List<Breach>();
        var panels = new List<Breach>();
        Vector2i? entrance = null;
        var wing = -1;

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

        ServiceRoom Industrial() => (ServiceRoom) rng.Next((int) ServiceRoom.Workshop, (int) ServiceRoom.Office);

        bool Grow(Breach face, bool office = false)
        {
            var (door, step) = face;
            if (!Panel(face) || !Clear(door + step))
                return false;

            var along = face.Along;
            var source = door - step;
            var parent = owners.GetValueOrDefault(source, -1);
            var closet = parent >= 0 && rng.Next(5) == 0;
            var width = office ? 6 : closet ? rng.Next(2, 4) : rng.Next(3, 7);
            var depth = office ? 4 : closet ? 3 : rng.Next(3, 6);
            var corner = door + step - along * (office ? 2 : rng.Next(width));
            var opposite = corner + along * (width - 1) + step * (depth - 1);
            var room = new Box2i(Math.Min(corner.X, opposite.X), Math.Min(corner.Y, opposite.Y),
                Math.Max(corner.X, opposite.X) + 1, Math.Max(corner.Y, opposite.Y) + 1);
            for (var x = room.Left; x < room.Right; x++)
            for (var y = room.Bottom; y < room.Top; y++)
            {
                if (!Clear(new Vector2i(x, y)))
                    return false;
            }

            if (parent < 0)
            {
                entrance = door;
                if (!office)
                    wing++;
            }
            var kind = parent >= 0 ? rooms[parent].Kind switch
            {
                _ when closet => ServiceRoom.Closet,
                ServiceRoom.Mess or ServiceRoom.Squat => ServiceRoom.Squat,
                ServiceRoom.Ruins => ServiceRoom.Ruins,
                _ => Industrial(),
            } : office ? ServiceRoom.Office : wing >= settings.ServiceWings ? Industrial() :
                wing % 2 == 1 ? ServiceRoom.Ruins : ServiceRoom.Mess;
            var floor = office ? style.MatchingWood[rng.Next(style.MatchingWood.Count)] :
                kind is ServiceRoom.Workshop or ServiceRoom.Machinery or ServiceRoom.Ruins
                    ? style.Workshop[rng.Next(style.Workshop.Count)]
                    : style.Hardstand;
            Door(face, office);
            for (var x = room.Left; x < room.Right; x++)
            for (var y = room.Bottom; y < room.Top; y++)
            {
                var tile = new Vector2i(x, y);
                deck.Floors.Add(tile, floor);
                owners.Add(tile, rooms.Count);
            }
            rooms.Add((room, kind));

            if (office)
            {
                FurnishOffice(deck, settings, corner, along, step, rng);
                for (var x = 0; x < width; x++)
                for (var y = 0; y < depth; y++)
                {
                    var point = corner + along * x + step * y;
                    Enclose(point);
                    reserved.Add(point);
                }
                var lamp = corner + along * 3;
                mounted.Add(lamp - step);
                deck.Objects.Add((lamp, style.Lamp, ServiceFacing(step)));
                return true;
            }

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

        if (settings.ServiceRooms > 0 && style.MatchingWood.Count > 0)
        {
            foreach (var face in fronts)
            {
                var neighbor = face.Wall + face.Along;
                if (Entry(neighbor, face.Outward) && Grow(face, true))
                    break;
            }
        }

        var attempts = 0;
        var cluster = 0;
        var distances = new float[fronts.Count];
        Array.Fill(distances, float.MaxValue);
        while (rooms.Count < settings.ServiceRooms)
        {
            if (++attempts % 24 == 0)
                await suspend();
            if (growth.Count > 0)
            {
                var edge = growth[^1];
                growth.RemoveAt(growth.Count - 1);
                if (Grow(edge) && rooms.Count >= cluster && fronts.Count > 0)
                {
                    deferred.AddRange(growth);
                    growth.Clear();
                }
                continue;
            }
            if (fronts.Count == 0)
            {
                if (deferred.Count == 0)
                    break;
                (growth, deferred) = (deferred, growth);
                continue;
            }

            var best = 0;
            for (var i = 0; i < fronts.Count; i++)
            {
                if (entrance is { } last)
                    distances[i] = Math.Min(distances[i], (fronts[i].Wall - last).LengthSquared);
                if (distances[i] > distances[best])
                    best = i;
            }
            entrance = null;
            var face = fronts[best];
            fronts[best] = fronts[^1];
            distances[best] = distances[fronts.Count - 1];
            fronts.RemoveAt(fronts.Count - 1);
            if (Grow(face))
                cluster = rooms.Count + rng.Next(3, 6);
        }

        var approaches = new HashSet<Vector2i>(passage);
        approaches.UnionWith(owners.Keys);
        approaches.ExceptWith(reserved);
        await BuildCaves(deck, settings, lining, mounted, approaches, bays, rng, suspend);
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
            lining.Remove(tile);
            foreach (var step in directions)
            {
                mounted.Add(tile + step);
                reserved.Add(tile + step);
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
        {
            if (kind != ServiceRoom.Office)
                OutfitService(deck, settings, room, reserved, kind, rng, directions);
        }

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

        deck.Objects.RemoveAll(item => item.Prototype == style.Wall && openings.Contains(item.Tile));
    }

    private void FurnishOffice(Deck deck, DistrictLevels settings, Vector2i corner, Vector2i along,
        Vector2i inward, Random rng)
    {
        void Put(int x, int y, EntProtoId item, Vector2i face) =>
            deck.Objects.Add((corner + along * x + inward * y, item, ServiceFacing(face)));

        var broken = rng.Next(2);
        for (var i = 0; i < 2; i++)
        {
            var x = i == 0 ? 1 : 4;
            var side = i == 0 ? 1 : -1;
            var desk = style.Desks[rng.Next(style.Desks.Count)];
            Put(x, 3, desk, -inward);
            Put(x + side, 3, desk, -inward);
            Put(x, 3, style.Monitor, -inward);
            Put(x + side, 3, i == broken ? settings.ScrapPaper : settings.Wrappers[rng.Next(settings.Wrappers.Count)], -inward);
            Put(x + side, i + 1, style.OfficeClutter[rng.Next(style.OfficeClutter.Count)], along);
            Put(x, 2, settings.OfficeRug, -inward);
            Put(x, 2, i == broken ? settings.BrokenChair : style.Chairs[rng.Next(style.Chairs.Count)], inward);
            Put(x - side, 3, style.Filing[rng.Next(style.Filing.Count)], -inward);
        }
        Put(0, 0, style.Plants[rng.Next(style.Plants.Count)], inward);
        Put(1, 0, settings.WasteBin, inward);
        Put(4, 0, style.Filing[rng.Next(style.Filing.Count)], inward);
        Put(5, 0, style.Filing[rng.Next(style.Filing.Count)], inward);
        Put(broken == 0 ? 0 : 5, 1, style.OfficeClutter[rng.Next(style.OfficeClutter.Count)], along);
    }

    private void FurnishCamp(Deck deck, DistrictLevels settings, ServiceRoom kind, Vector2i start,
        Vector2i along, Vector2i inward, int length, int depth, HashSet<Vector2i> reserved, Random rng)
    {
        EntProtoId Pick(List<EntProtoId> items) => items[rng.Next(items.Count)];
        var shared = kind == ServiceRoom.Squat && rng.Next(3) == 0;
        var table = kind == ServiceRoom.Squat ? Math.Clamp(length - 2, 1, 2) : length >= 3 ? 1 : 0;
        var low = kind == ServiceRoom.Squat && rng.Next(2) == 0;
        for (var i = 0; i < length; i++)
        {
            var tile = start + along * i;
            var proto = kind switch
            {
                ServiceRoom.Squat when i == 0 => Pick(settings.Mattresses),
                ServiceRoom.Squat when shared && i == 1 => Pick(settings.Mattresses),
                ServiceRoom.Squat or ServiceRoom.Mess when i == table => low ? style.EndTable : style.FoldingTable,
                ServiceRoom.Squat when i == table + 1 => style.FoldingChair,
                ServiceRoom.Squat => Pick(style.Filing),
                ServiceRoom.Mess when Math.Abs(i - table) == 1 => style.FoldingChair,
                ServiceRoom.Ruins when i == 0 => Pick(settings.Wrecks),
                ServiceRoom.Ruins when i == 1 => rng.Next(2) == 0 ? Pick(style.Tires) : Pick(settings.Wrecks),
                _ => Pick(style.Refuse),
            };
            var facing = proto == style.FoldingChair ? (i < table ? along : -along) : inward;
            deck.Objects.Add((tile, proto, ServiceFacing(facing)));
            if (proto == style.FoldingTable || proto == style.EndTable)
                deck.Objects.Add((tile, Pick(settings.Wrappers), ServiceFacing(inward)));
            if (proto == style.FoldingChair && rng.Next(2) == 0)
                deck.Objects.Add((tile, style.Mat, ServiceFacing(inward)));
        }

        if (depth < 4)
            return;

        var count = rng.Next(1, Math.Min(length, 3) + 1);
        for (var i = 0; i < length && count > 0; i++)
        {
            var tile = start + along * i + inward * (depth - 1);
            if (reserved.Contains(tile))
                continue;

            var proto = kind switch
            {
                ServiceRoom.Squat when count == 1 && !shared => Pick(settings.Mattresses),
                ServiceRoom.Squat when count == 2 => Pick(style.Cabinets),
                ServiceRoom.Mess when count == 1 => settings.WasteBin,
                ServiceRoom.Ruins when count == 1 => Pick(settings.Wrecks),
                ServiceRoom.Ruins when count == 2 => Pick(style.Tires),
                _ => Pick(style.Refuse),
            };
            deck.Objects.Add((tile, proto, ServiceFacing(-inward)));
            count--;
        }
    }

    private void OutfitService(Deck deck, DistrictLevels settings, Box2i room, HashSet<Vector2i> reserved,
        ServiceRoom kind, Random rng, Vector2i[] directions)
    {
        var limit = kind switch
        {
            ServiceRoom.Closet => 2,
            ServiceRoom.Stores or ServiceRoom.Squat or ServiceRoom.Mess => 4,
            _ => 3,
        };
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
        var depth = inward.X == 0 ? room.Height : room.Width;
        if (kind is ServiceRoom.Squat or ServiceRoom.Mess or ServiceRoom.Ruins)
        {
            FurnishCamp(deck, settings, kind, start, along, inward, length, depth, reserved, rng);
            var litter = kind == ServiceRoom.Ruins ? depth - 2 : rng.Next(1, depth - 1);
            for (var i = 1; i <= litter; i++)
            {
                var tile = start + along * rng.Next(length) + inward * i;
                if (!reserved.Contains(tile))
                {
                    var debris = kind == ServiceRoom.Ruins || rng.Next(3) != 0 ? Pick(settings.Litter) : Pick(settings.Wrappers);
                    deck.Objects.Add((tile, debris, Angle.FromDegrees(90 * rng.Next(4))));
                }
            }
            return;
        }

        var station = kind == ServiceRoom.Controls;
        var bank = kind switch
        {
            ServiceRoom.Closet => Pick(style.Cabinets),
            ServiceRoom.Stores => Pick(style.Racks),
            ServiceRoom.Machinery => style.Machine,
            _ => Pick(style.Benches),
        };
        for (var i = 0; i < length; i++)
        {
            var tile = start + along * i;
            var item = kind switch
            {
                ServiceRoom.Workshop when i > 0 && i == length - 1 => Pick(style.Cabinets),
                ServiceRoom.Controls when i == 1 => Pick(style.Chairs),
                ServiceRoom.Controls when i > 1 => Pick(style.Cabinets),
                _ => bank,
            };
            deck.Objects.Add((tile, item, ServiceFacing(station && i == 1 ? -along : inward)));
            if (station && length >= 2 && i == 0)
                deck.Objects.Add((tile, style.Monitor, ServiceFacing(along)));
        }

        if (depth < 4 || kind == ServiceRoom.Closet)
            return;

        var stock = kind switch
        {
            ServiceRoom.Workshop => Pick(style.Racks),
            ServiceRoom.Machinery => Pick(style.Benches),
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
