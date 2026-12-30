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
        Plant,
        Court,
    }

    private static Angle ServiceFacing(Vector2i step) => Angle.FromDegrees(step.X * 90 + (step.Y > 0 ? 180 : 0));

    private Task BuildServiceRooms(Deck deck, DistrictLevels settings,
        HashSet<Vector2i> lining, HashSet<Vector2i> mounted, HashSet<Vector2i> passage,
        HashSet<Vector2i> bays, HashSet<Vector2i> fixtures, Random rng, Func<Task> suspend) =>
        new ServiceLayout(this, style, deck, settings, lining, mounted, passage, bays, fixtures, rng, suspend).Build();

    private sealed class ServiceLayout(WarehousePlan plan, WarehouseDunGen style, Deck deck, DistrictLevels settings,
        HashSet<Vector2i> lining, HashSet<Vector2i> mounted, HashSet<Vector2i> passage,
        HashSet<Vector2i> bays, HashSet<Vector2i> fixtures, Random rng, Func<Task> suspend)
    {
        private Vector2i[] _directions = [Vector2i.Up, Vector2i.Left, Vector2i.Down, Vector2i.Right];
        private List<(Box2i Bounds, ServiceRoom Kind, int Suite)> _rooms = new();
        private Dictionary<Vector2i, int> _owners = new();
        private Dictionary<int, int> _sizes = new();
        private HashSet<(int, int)> _links = new();
        private HashSet<Vector2i> _openings = new();
        private HashSet<Vector2i> _rock = new();
        private HashSet<Vector2i> _reserved = new(fixtures);
        private HashSet<Vector2i> _walkways = new(passage);
        private HashSet<Vector2i> _busy = new();
        private List<Breach> _fronts = new();
        private List<Breach> _edges = new();
        private List<Breach> _growth = new();
        private List<Breach> _exits = new();
        private List<Breach> _panels = new();
        private List<Vector2i> _crawl = new();
        private List<Box2i> _cutouts = new();
        private List<Vector2i> _places = new();
        private HashSet<Vector2i> _occupied = new();
        private Vector2i? _entrance;
        private Breach? _office;
        private Breach? _rear;
        private int _wing = -1;
        private int _attempts;

        public async Task Build()
        {
            await GrowWings();
            await CutPassages();
            await Crosscuts();
            await BuildBays();
            await FurnishRooms();
            await BuildStalls();
            Finish();
        }

        private bool Clear(Vector2i tile) => !deck.Floors.ContainsKey(tile) && !_rock.Contains(tile);
        private bool Entry(Vector2i tile, Vector2i step) => lining.Contains(tile) && !mounted.Contains(tile) &&
            passage.Contains(tile - step) && !bays.Contains(tile - step) && Clear(tile + step);

        private void Enclose(Vector2i tile)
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

        private bool Panel(Breach face) => lining.Contains(face.Wall) && !mounted.Contains(face.Wall) &&
            !_rock.Contains(face.Wall) && !_reserved.Contains(face.Wall - face.Outward);

        private void Open(Breach face)
        {
            _reserved.Add(face.Wall - face.Outward);
            _reserved.Add(face.Wall + face.Outward);
            lining.Remove(face.Wall);
            _openings.Add(face.Wall);
        }

        private int Suite(Vector2i tile) => _owners.TryGetValue(tile, out var index) ? _rooms[index].Suite : -1;

        private void Connect(int from, int to)
        {
            _links.Add((from, to));
            _links.Add((to, from));
        }

        private void Door(Breach face, bool wooden = false)
        {
            Open(face);
            var (wall, step) = face;
            deck.Objects.Add((wall, wooden ? style.OfficeDoor : style.WorkshopDoor, ServiceFacing(step)));
        }

        private void Join(Breach face, int parent)
        {
            Open(face);
            var length = rng.Next(2, 6);
            for (var side = -1; side <= 1; side += 2)
            for (var i = 1; i < length; i++)
            {
                var panel = face with { Wall = face.Wall + face.Along * (i * side) };
                var near = panel.Wall - face.Outward;
                if (!Panel(panel) || _owners.GetValueOrDefault(near, -1) != parent ||
                    parent < 0 && (!passage.Contains(near) || bays.Contains(near)) ||
                    _owners.GetValueOrDefault(panel.Wall + face.Outward, -1) != _rooms.Count - 1)
                    break;
                Open(panel);
            }
        }

        private ServiceRoom Industrial() => (ServiceRoom) rng.Next((int) ServiceRoom.Workshop, (int) ServiceRoom.Office);

        private bool Grow(Breach face, bool office = false, int offset = -1)
        {
            var (door, step) = face;
            if (!Panel(face) || !Clear(door + step))
                return false;

            var along = face.Along;
            var source = door - step;
            var parent = _owners.GetValueOrDefault(source, -1);
            var closet = parent >= 0 && _rooms[parent].Kind != ServiceRoom.Office && rng.Next(7) == 0;
            var hall = parent < 0 && !office && rng.Next(4) != 0;
            var width = office ? 6 : offset >= 0 ? 3 : hall ? rng.Next(6, 10) : closet ? rng.Next(2, 4) : rng.Next(3, 7);
            var depth = office ? 4 : offset >= 0 ? 3 : hall ? rng.Next(5, 8) : closet ? 3 : rng.Next(3, 6);
            var corner = door + step - along * (office ? 2 : offset >= 0 ? offset : rng.Next(width));
            var opposite = corner + along * (width - 1) + step * (depth - 1);
            var room = new Box2i(Math.Min(corner.X, opposite.X), Math.Min(corner.Y, opposite.Y),
                Math.Max(corner.X, opposite.X) + 1, Math.Max(corner.Y, opposite.Y) + 1);
            for (var x = room.Left; x < room.Right; x++)
            for (var y = room.Bottom; y < room.Top; y++)
            {
                if (!Clear(new Vector2i(x, y)))
                    return false;
            }

            var backPanel = opposite + step;
            var end = 0;
            while (end < width && mounted.Contains(backPanel - along * end))
                end++;
            if (!office && end == width)
                return false;

            if (parent < 0)
            {
                _entrance = door;
                if (!office)
                    _wing++;
            }
            var kind = parent >= 0 ? _rooms[parent].Kind switch
            {
                _ when closet => ServiceRoom.Closet,
                ServiceRoom.Mess => ServiceRoom.Squat,
                ServiceRoom.Squat => rng.Next(4) == 0 ? ServiceRoom.Mess : ServiceRoom.Squat,
                ServiceRoom.Office => ServiceRoom.Workshop,
                ServiceRoom.Ruins => ServiceRoom.Ruins,
                _ => Industrial(),
            } : office ? ServiceRoom.Office : _wing >= settings.ServiceWings ? Industrial() :
                _wing % 2 == 1 ? ServiceRoom.Ruins : ServiceRoom.Mess;
            var floor = office ? style.MatchingWood[rng.Next(style.MatchingWood.Count)] :
                kind is ServiceRoom.Workshop or ServiceRoom.Machinery or ServiceRoom.Ruins
                    ? settings.Concrete[rng.Next(settings.Concrete.Count)]
                    : style.Hardstand;
            var suite = Suite(source);
            var shared = parent < 0 ? hall && _wing % 4 == 0 :
                _rooms[parent].Kind != ServiceRoom.Office && suite >= 0 && _sizes[suite] < 5 &&
                !closet && rng.Next(4) != 0;
            if (!shared)
                suite = _rooms.Count;
            _sizes[suite] = _sizes.GetValueOrDefault(suite) + 1;
            for (var x = room.Left; x < room.Right; x++)
            for (var y = room.Bottom; y < room.Top; y++)
            {
                var tile = new Vector2i(x, y);
                deck.Floors.Add(tile, floor);
                _owners.Add(tile, _rooms.Count);
            }
            _rooms.Add((room, kind, suite));
            if (shared)
                Join(face, parent);
            else
            {
                Connect(suite, Suite(source));
                Door(face, office);
            }

            if (office)
            {
                plan.FurnishOffice(deck, settings, corner, along, step, rng);
                for (var x = 0; x < width; x++)
                for (var y = 0; y < depth; y++)
                {
                    var point = corner + along * x + step * y;
                    Enclose(point);
                    _reserved.Add(point);
                }
                var lamp = corner + along * 3;
                mounted.Add(lamp - step);
                deck.Objects.Add((lamp, style.Lamp, ServiceFacing(step)));
                _office = face;
                _rear = new Breach(opposite - along * 2 + step, step);
                for (var i = 1; i <= 2; i++)
                {
                    var window = door - along * i;
                    if (!passage.Contains(window - step) || !lining.Contains(window) || !mounted.Add(window))
                        continue;
                    _openings.Add(window);
                    deck.Objects.Add((window, style.Window, Angle.Zero));
                }
                return true;
            }

            _edges.Clear();
            void Edge(Vector2i tile, Vector2i outward)
            {
                Enclose(tile);
                var edge = new Breach(tile + outward, outward);
                if (Panel(edge))
                    _edges.Add(edge);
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
            rng.Shuffle(CollectionsMarshal.AsSpan(_edges));
            var backing = _edges[0];
            foreach (var edge in _edges)
            {
                if (!Clear(edge.Wall + edge.Outward))
                    continue;
                backing = edge;
                break;
            }
            var light = backing.Wall - backing.Outward;
            mounted.Add(backing.Wall);
            _reserved.Add(light);
            deck.Objects.Add((light, style.Lamp, ServiceFacing(-backing.Outward)));

            _exits.Clear();
            foreach (var edge in _edges)
            {
                if (!Panel(edge))
                    continue;
                var next = edge.Wall + edge.Outward;
                var other = Suite(next);
                if (other != suite && !_links.Contains((suite, other)) && !_reserved.Contains(next) &&
                    (other >= 0 || passage.Contains(next) && !bays.Contains(next)))
                    _exits.Add(edge);
                else if (Clear(next))
                {
                    _panels.Add(edge);
                    if (!closet)
                        _growth.Add(edge);
                }
            }
            if (_exits.Count > 0)
            {
                var exit = _exits[0];
                Connect(suite, Suite(exit.Wall + exit.Outward));
                Door(exit);
            }
            return true;
        }

        private async Task GrowWings()
        {
            foreach (var tile in passage)
            foreach (var step in _directions)
            {
                if (Entry(tile + step, step))
                    _fronts.Add(new Breach(tile + step, step));
            }
            rng.Shuffle(CollectionsMarshal.AsSpan(_fronts));

            if (settings.ServiceRooms > 0 && style.MatchingWood.Count > 0)
            {
                foreach (var face in _fronts)
                {
                    var neighbor = face.Wall + face.Along;
                    if (Entry(neighbor, face.Outward) && Grow(face, true))
                        break;
                }
            }

            if (_rear is { } back && _rooms.Count < settings.ServiceRooms)
            {
                _reserved.Remove(back.Wall - back.Outward);
                if (!Grow(back))
                {
                    for (var offset = 0; offset < 3; offset++)
                    {
                        if (Grow(back, offset: offset))
                            break;
                    }
                }
                _reserved.Add(back.Wall - back.Outward);
            }

            var deferred = new List<Breach>();
            var cluster = _rooms.Count + 3;
            var distances = new float[_fronts.Count];
            Array.Fill(distances, float.MaxValue);
            while (_rooms.Count < settings.ServiceRooms)
            {
                if (++_attempts % 24 == 0)
                    await suspend();
                if (_growth.Count > 0)
                {
                    var edge = _growth[^1];
                    _growth.RemoveAt(_growth.Count - 1);
                    if (Grow(edge) && _rooms.Count >= cluster && _fronts.Count > 0)
                    {
                        deferred.AddRange(_growth);
                        _growth.Clear();
                    }
                    continue;
                }
                if (_fronts.Count == 0)
                {
                    if (deferred.Count == 0)
                        break;
                    (_growth, deferred) = (deferred, _growth);
                    continue;
                }

                var best = 0;
                for (var i = 0; i < _fronts.Count; i++)
                {
                    if (_entrance is { } last)
                        distances[i] = Math.Min(distances[i], (_fronts[i].Wall - last).LengthSquared);
                    if (distances[i] > distances[best])
                        best = i;
                }
                _entrance = null;
                var face = _fronts[best];
                _fronts[best] = _fronts[^1];
                distances[best] = distances[_fronts.Count - 1];
                _fronts.RemoveAt(_fronts.Count - 1);
                if (Grow(face))
                    cluster = _rooms.Count + rng.Next(4, 7);
            }
        }

        private async Task CutPassages()
        {
            var approaches = new HashSet<Vector2i>(passage);
            approaches.UnionWith(_owners.Keys);
            approaches.ExceptWith(_reserved);
            await plan.BuildCaves(deck, settings, lining, mounted, approaches, bays, rng, suspend);
            foreach (var (tile, floor) in deck.Floors)
            {
                if (floor != settings.CaveFloor)
                    continue;
                foreach (var step in _directions)
                    _rock.Add(tile + step);
            }
            foreach (var (tile, item, _) in deck.Objects)
            {
                if (item != style.Rubble)
                    continue;
                lining.Remove(tile);
                foreach (var step in _directions)
                {
                    mounted.Add(tile + step);
                    _reserved.Add(tile + step);
                }
            }

            foreach (var edge in _panels)
            {
                var (wall, step) = edge;
                if (!Panel(edge) || !_owners.TryGetValue(wall + step, out var other) || _reserved.Contains(wall + step))
                    continue;
                var from = Suite(wall - step);
                var to = _rooms[other].Suite;
                if (from < 0 || to < 0 || from == to || _links.Contains((from, to)) ||
                    !lining.Contains(wall - edge.Along) || !lining.Contains(wall + edge.Along))
                    continue;
                Connect(from, to);
                Door(edge);
            }

            var returns = 0;
            foreach (var front in _fronts)
            {
                if (returns >= settings.ServiceWings)
                    break;
                if (++_attempts % 32 == 0)
                    await suspend();
                if (Bypass(front, true))
                    returns++;
            }

            rng.Shuffle(CollectionsMarshal.AsSpan(_panels));
            var cuts = 0;
            for (var j = 0; j < _panels.Count && cuts < _rooms.Count / 6; j++)
            {
                if (j % 64 == 0)
                    await suspend();
                if (Bypass(_panels[j], false))
                    cuts++;
            }
        }

        private bool Bypass(Breach from, bool returnToHall)
        {
            var (wall, step) = from;
            if (!Panel(from))
                return false;

            var shift = from.Along * (rng.Next(2) == 0 ? 1 : -1);
            var turn = rng.Next(2, 5);
            var across = returnToHall && rng.Next(2) == 0 ? 12 : rng.Next(1, 4);
            var tile = wall;
            _crawl.Clear();
            for (var i = 0; i < 12; i++)
            {
                var heading = i >= turn && i < turn + across ? shift : step;
                tile += heading;
                if (Clear(tile))
                {
                    _crawl.Add(tile);
                    continue;
                }

                var to = new Breach(tile, -heading);
                var end = tile + heading;
                if (i <= turn + 1 || heading == step && i <= turn + across || !Panel(to) || !_owners.ContainsKey(end))
                    return false;

                var elbow = _crawl[turn - 1];
                var backing = elbow - shift;
                if (mounted.Contains(backing) || deck.Floors.ContainsKey(backing) && !lining.Contains(backing))
                    return false;

                var startSuite = Suite(wall - step);
                var endSuite = Suite(end);
                if (startSuite == endSuite || _links.Contains((startSuite, endSuite)))
                    return false;
                Connect(startSuite, endSuite);
                Door(from);
                Door(to);
                foreach (var point in _crawl)
                    deck.Floors.Add(point, style.Receiving);
                _walkways.UnionWith(_crawl);
                if (_crawl.Count >= 5)
                    WidenBend(backing);
                foreach (var point in _crawl)
                    Enclose(point);
                mounted.Add(backing);
                deck.Objects.Add((elbow, style.Lamp, ServiceFacing(shift)));
                return true;
            }
            return false;
        }

        private void WidenBend(Vector2i backing)
        {
            for (var i = _crawl.Count - 1; i >= 2; i--)
            {
                var tip = _crawl[i];
                var run = _crawl[i - 1] - tip;
                if (tip + run * 2 != _crawl[i - 2])
                    continue;
                for (var sign = -1; sign <= 1; sign += 2)
                {
                    var side = new Vector2i(-run.Y, run.X) * sign;
                    var start = tip + side;
                    var end = tip + run * 2 + side * 3;
                    var room = new Box2i(Math.Min(start.X, end.X), Math.Min(start.Y, end.Y),
                        Math.Max(start.X, end.X) + 1, Math.Max(start.Y, end.Y) + 1);
                    if (room.ContainsTile(backing))
                        continue;
                    var clear = true;
                    for (var x = room.Left; x < room.Right && clear; x++)
                    for (var y = room.Bottom; y < room.Top && clear; y++)
                        clear = Clear(new Vector2i(x, y));
                    if (!clear)
                        continue;

                    for (var x = room.Left; x < room.Right; x++)
                    for (var y = room.Bottom; y < room.Top; y++)
                        deck.Floors.Add(new Vector2i(x, y), style.Receiving);
                    for (var x = room.Left; x < room.Right; x++)
                    for (var y = room.Bottom; y < room.Top; y++)
                        Enclose(new Vector2i(x, y));
                    _reserved.Add(start + run);
                    _cutouts.Add(room);
                    return;
                }
            }
        }

        private async Task Crosscuts()
        {
            var cuts = 0;
            foreach (var face in _fronts)
            {
                if (cuts >= settings.ServiceWings / 3 || _rooms.Count == 0)
                    break;
                if (++_attempts % 64 == 0)
                    await suspend();
                var (wall, step) = face;
                var side = face.Along;
                if (!Panel(face) || _busy.Contains(wall - step) || !lining.Contains(wall + side) || !lining.Contains(wall - side))
                    continue;

                var far = wall + step;
                var span = 1;
                while (span < 9 && Clear(far))
                {
                    far += step;
                    span++;
                }
                var exit = new Breach(far, -step);
                var end = far + step;
                if (!passage.Contains(end) || bays.Contains(end) || _busy.Contains(end) || !Panel(exit) ||
                    !lining.Contains(far + side) || !lining.Contains(far - side))
                    continue;

                var middle = wall + step * (span / 2);
                if (span > 1 && deck.Floors.ContainsKey(middle + side) && !lining.Contains(middle + side))
                    continue;
                Open(face);
                Open(exit);
                for (var j = 0; j <= span; j++)
                {
                    var tile = wall + step * j;
                    deck.Floors[tile] = j == 0 || j == span ? style.Hardstand : style.Aisle;
                    _walkways.Add(tile);
                }
                for (var j = 1; j < span; j++)
                    Enclose(wall + step * j);
                if (span > 1 && mounted.Add(middle + side))
                    deck.Objects.Add((middle, style.Lamp, ServiceFacing(-side)));
                MarkFront(wall - step);
                MarkFront(end);
                cuts++;
            }
        }

        private void MarkFront(Vector2i tile)
        {
            for (var x = -2; x <= 2; x++)
            for (var y = -2; y <= 2; y++)
                _busy.Add(tile + new Vector2i(x, y));
        }

        private bool Reconnect(Breach face)
        {
            var other = face.Wall + face.Outward;
            var suite = Suite(other);
            if (suite < 0 || _links.Contains((-1, suite)) || _reserved.Contains(other) || !Panel(face) ||
                !lining.Contains(face.Wall + face.Along) || !lining.Contains(face.Wall - face.Along))
                return false;
            Connect(-1, suite);
            Door(face);
            return true;
        }

        private bool CutPartition(Breach face)
        {
            var (wall, step) = face;
            var side = face.Along;
            if (!Panel(face) || !lining.Contains(wall + side) || !lining.Contains(wall - side))
                return false;

            var back = wall + step;
            for (var gap = 0; gap < 2 && Clear(back); gap++)
            {
                if (_reserved.Contains(back) || deck.Floors.ContainsKey(back + side) && !lining.Contains(back + side) ||
                    deck.Floors.ContainsKey(back - side) && !lining.Contains(back - side))
                    return false;
                back += step;
            }
            var exit = new Breach(back, -step);
            if (!Panel(exit) || !lining.Contains(back + side) || !lining.Contains(back - side))
                return false;

            var from = Suite(wall - step);
            var to = Suite(back + step);
            if (to < 0 || from == to || _links.Contains((from, to)))
                return false;

            Connect(from, to);
            Open(face);
            Door(exit);
            deck.Floors[wall] = style.Hardstand;
            for (var tile = wall + step; tile != back; tile += step)
            {
                deck.Floors.Add(tile, style.Receiving);
                _reserved.Add(tile);
                _walkways.Add(tile);
            }
            for (var tile = wall + step; tile != back; tile += step)
                Enclose(tile);
            return true;
        }

        private bool Recess(Breach face, int length, int depth, ServiceRoom kind, bool gallery = false, bool landing = false,
            bool arcade = false)
        {
            var step = face.Outward;
            var along = face.Along;
            var start = face.Wall - along * (length / 2);
            var finish = start + along * (length - 1);
            if (landing && !Panel(face))
                return false;
            if (!landing && (!Panel(new Breach(start, step)) || !Panel(new Breach(finish, step)) ||
                !lining.Contains(start - along) || !lining.Contains(finish + along)))
                return false;
            for (var i = 0; i < length; i++)
            {
                var edge = start + along * i;
                var front = edge - step;
                if (!lining.Contains(edge) || bays.Contains(front) != landing || !landing && !passage.Contains(front) ||
                    _reserved.Contains(front) && !fixtures.Contains(front) ||
                    _rock.Contains(edge) || mounted.Contains(edge + step * (depth + 1)))
                    return false;
                for (var j = 1; j <= depth; j++)
                {
                    if (!Clear(edge + step * j))
                        return false;
                }
            }

            var backing = face.Wall + step * (depth + 1);
            if (deck.Floors.ContainsKey(backing) && !lining.Contains(backing))
                return false;

            var middle = length / 2;
            var open = arcade || gallery || kind == ServiceRoom.Court || rng.Next(3) == 0;
            var floor = gallery ? style.Receiving : kind switch
            {
                ServiceRoom.Stores => style.Receiving,
                ServiceRoom.Machinery => style.Plating,
                _ => settings.Concrete[rng.Next(settings.Concrete.Count)],
            };
            for (var i = 0; i < length; i++)
            {
                var edge = start + along * i;
                for (var j = 1; j <= depth; j++)
                {
                    var tile = edge + step * j;
                    deck.Floors.Add(tile, floor);
                    if (gallery && (i == 0 || i == length - 1 || j == 1 || j == depth))
                        _walkways.Add(tile);
                }
                var panel = new Breach(edge, step);
                if (!Panel(panel))
                    continue;
                if (arcade && i == middle)
                    continue;
                if (landing ? i != middle : !open && i >= 2 && i < length - 2)
                {
                    if (i > 0 && i < length - 1 && (landing || i != middle))
                    {
                        _openings.Add(edge);
                        mounted.Add(edge);
                        deck.Objects.Add((edge, style.Window, Angle.Zero));
                    }
                    continue;
                }
                Open(panel);
                _walkways.Add(edge);
                deck.Floors[edge] = style.Hardstand;
                if (arcade && i > 0 && i < length - 1)
                {
                    var item = kind switch
                    {
                        ServiceRoom.Squat => style.EndTable,
                        ServiceRoom.Workshop => style.Benches[rng.Next(style.Benches.Count)],
                        _ => style.Freight[rng.Next(style.Freight.Count)],
                    };
                    deck.Objects.Add((edge, item, ServiceFacing(-step)));
                    if (kind == ServiceRoom.Squat)
                        deck.Objects.Add((edge, settings.Wrappers[rng.Next(settings.Wrappers.Count)], Angle.Zero));
                    else if (kind == ServiceRoom.Workshop)
                        deck.Objects.Add((edge, settings.ScrapPaper, Angle.Zero));
                }
                else if (!landing && rng.Next(3) == 0)
                    deck.Objects.Add((edge, settings.Litter[rng.Next(settings.Litter.Count)], ServiceFacing(step)));
            }
            for (var i = 0; i < length; i++)
            {
                Enclose(start + along * i + step);
                Enclose(start + along * i + step * depth);
            }
            for (var j = 1; j <= depth; j++)
            {
                Enclose(start + step * j);
                Enclose(finish + step * j);
            }

            var lamp = start + along * middle + step * depth;
            mounted.Add(lamp + step);
            _reserved.Add(lamp);
            deck.Objects.Add((lamp, style.Lamp, ServiceFacing(-step)));
            var a = start + step;
            var b = finish + step * depth;
            for (var i = 0; i < length; i++)
                Reconnect(new Breach(start + along * i + step * (depth + 1), step));
            for (var j = 1; j <= depth; j++)
            {
                Reconnect(new Breach(start + step * j - along, -along));
                Reconnect(new Breach(finish + step * j + along, along));
            }

            if (kind == ServiceRoom.Court)
            {
                FurnishCourt(face with { Wall = start }, length, depth);
                MarkFront(start - step);
                MarkFront(finish - step);
                return true;
            }
            if (gallery)
            {
                Vector2i Inside(int x, int y) => start + along * x + step * y;
                var left = rng.Next(3, depth - 1);
                var right = depth + 1 - left;
                for (var x = 1; x < length - 1; x++)
                for (var y = 2; y < depth; y++)
                {
                    var tile = Inside(x, y);
                    deck.Floors[tile] = style.Hardstand;
                    if (x == 1 && y == left || x == length - 2 && y == right)
                    {
                        _reserved.Add(tile + along * (x == 1 ? 1 : -1));
                        deck.Objects.Add((tile, style.Mat, ServiceFacing(x == 1 ? along : -along)));
                        continue;
                    }
                    if (x != 1 && x != length - 2 && y != 2 && y != depth - 1)
                        continue;
                    var glass = y == 2 ? x > 1 && x < length - 2 :
                        y == depth - 1 ? x > middle && x < length - 2 : y == 3 || y == depth - 2;
                    deck.Objects.Add((tile, glass ? style.Window : style.Wall, Angle.Zero));
                }
                a = Inside(2, 3);
                b = Inside(length - 3, depth - 2);
                var light = Inside(middle, depth - 2);
                _reserved.Add(light);
                deck.Objects.Add((light, style.Lamp, ServiceFacing(-step)));
            }
            var area = new Box2i(Math.Min(a.X, b.X), Math.Min(a.Y, b.Y), Math.Max(a.X, b.X) + 1, Math.Max(a.Y, b.Y) + 1);
            Outfit(area, kind);
            if (arcade)
            {
                var finishFloor = deck.Floors[a];
                for (var i = 0; i < length; i++)
                {
                    var edge = start + along * i;
                    deck.Floors[edge - step] = finishFloor;
                    deck.Floors[edge - step * 2] = finishFloor;
                }
            }
            MarkFront(start - step);
            MarkFront(finish - step);
            return true;
        }

        private void FurnishCourt(Breach edge, int length, int depth)
        {
            var step = edge.Outward;
            var along = edge.Along;
            Vector2i At(int x, int y) => edge.Wall + along * x + step * y;
            void Furnish(int left, int bottom, int right, int top, ServiceRoom kind)
            {
                var a = At(left, bottom);
                var b = At(right, top);
                var bounds = new Box2i(Math.Min(a.X, b.X), Math.Min(a.Y, b.Y),
                    Math.Max(a.X, b.X) + 1, Math.Max(a.Y, b.Y) + 1);
                Outfit(bounds, kind);
            }

            var split = rng.Next(4, length - 4);
            var kitchen = rng.Next(2) == 0;
            for (var x = 0; x < length; x++)
            {
                deck.Floors[At(x, 4)] = style.Aisle;
                deck.Floors[At(x, depth)] = style.Receiving;
                if (x == 0 || x == length - 1 || x == 2 || x == length - 3)
                    continue;
                var glass = x > 2 && x < length - 3 && x != split;
                deck.Objects.Add((At(x, 5), glass ? style.Window : style.Wall, Angle.Zero));
            }
            for (var y = 6; y < depth; y++)
                deck.Objects.Add((At(split, y), style.Wall, Angle.Zero));
            for (var i = 0; i < 2; i++)
            {
                var x = i == 0 ? 2 : length - 3;
                var entry = At(x, 6);
                _reserved.Add(entry);
                deck.Objects.Add((At(x, 5), style.Mat, ServiceFacing(step)));
                var lamp = At(i == 0 ? 1 : length - 2, 6);
                _reserved.Add(lamp);
                deck.Objects.Add((lamp, style.Lamp, ServiceFacing(step)));
            }
            Furnish(1, 6, split - 1, depth - 1, ServiceRoom.Squat);
            Furnish(split + 1, 6, length - 2, depth - 1, kitchen ? ServiceRoom.Mess : ServiceRoom.Ruins);
            Furnish(1, 1, split, 3, kitchen ? ServiceRoom.Stores : ServiceRoom.Workshop);
            Furnish(split + 2, 1, length - 2, 3, kitchen ? ServiceRoom.Squat : ServiceRoom.Mess);
        }

        private async Task BuildBays()
        {
            foreach (var tile in passage)
            {
                if (_reserved.Contains(tile) && !fixtures.Contains(tile))
                    MarkFront(tile);
            }

            var recesses = 0;
            var landings = new List<Vector2i>();
            foreach (var (tile, item, _) in deck.Objects)
            {
                if (item == settings.Stairs)
                    landings.Add(tile);
            }
            foreach (var stair in landings)
            {
                if (recesses >= settings.ServiceWings / 2 || _rooms.Count == 0)
                    break;
                await suspend();
                var side = rng.Next(4);
                var kind = recesses switch
                {
                    0 => ServiceRoom.Controls,
                    1 => ServiceRoom.Workshop,
                    _ => ServiceRoom.Mess,
                };
                for (var i = 0; i < 4; i++)
                {
                    var outward = _directions[(i + side) % 4];
                    var face = new Breach(stair + outward * 4, outward);
                    if (!Recess(face, 7, 7, kind, gallery: kind != ServiceRoom.Workshop, landing: true) &&
                        !Recess(face, 5, 4, kind, landing: true))
                        continue;
                    recesses++;
                    break;
                }
            }

            if (_office is { } office && recesses < settings.ServiceWings)
            {
                var opposite = new Breach(office.Wall - office.Outward * 3, -office.Outward);
                if (Recess(opposite, 8, 5, ServiceRoom.Mess) || Recess(opposite, 5, 3, ServiceRoom.Mess))
                    recesses++;
            }

            rng.Shuffle(CollectionsMarshal.AsSpan(_fronts));
            var shops = 0;
            foreach (var face in _fronts)
            {
                if (shops >= settings.ServiceWings / 2 || _rooms.Count == 0)
                    break;
                if (++_attempts % 32 == 0)
                    await suspend();
                if (ThroughShop(face))
                    shops++;
            }
            if (recesses < settings.ServiceWings && _rooms.Count >= 6)
            {
                var booth = rng.Next(2) == 0 ? ServiceRoom.Controls : ServiceRoom.Mess;
                foreach (var face in _fronts)
                {
                    if (++_attempts % 32 == 0)
                        await suspend();
                    if (_busy.Contains(face.Wall - face.Outward) || !Recess(face, rng.Next(8, 12), 7, booth, true))
                        continue;
                    recesses++;
                    break;
                }
            }

            var limit = recesses + Math.Min(settings.ServiceWings, _rooms.Count / 6);
            PrioritizeGaps();
            if (recesses < limit)
            {
                foreach (var face in _fronts)
                {
                    if (++_attempts % 32 == 0)
                        await suspend();
                    if (_busy.Contains(face.Wall - face.Outward) || !Recess(face, 12, 8, ServiceRoom.Plant))
                        continue;
                    recesses++;
                    break;
                }
            }
            if (recesses < limit && _rooms.Count >= 12)
            {
                foreach (var face in _fronts)
                {
                    if (++_attempts % 32 == 0)
                        await suspend();
                    if (_busy.Contains(face.Wall - face.Outward) || !Recess(face, rng.Next(10, 14), 9, ServiceRoom.Court))
                        continue;
                    recesses++;
                    break;
                }
            }
            for (var i = 0; i < _fronts.Count && recesses < limit; i++)
            {
                if (i % 32 == 0)
                    await suspend();
                var face = _fronts[i];
                if (_busy.Contains(face.Wall - face.Outward) || !Clear(face.Wall + face.Outward))
                    continue;
                var kind = (recesses % 5) switch
                {
                    0 => ServiceRoom.Stores,
                    1 => ServiceRoom.Machinery,
                    2 => ServiceRoom.Stores,
                    3 => ServiceRoom.Workshop,
                    _ => ServiceRoom.Ruins,
                };
                if (!Recess(face, rng.Next(7, 11), rng.Next(4, 6), kind) && !Recess(face, rng.Next(4, 7), 3, kind))
                    continue;
                recesses++;
                var opposite = new Breach(face.Wall - face.Outward * 3, -face.Outward);
                if (recesses < limit && Recess(opposite, rng.Next(5, 9), rng.Next(3, 6), ServiceRoom.Controls))
                    recesses++;
            }

            rng.Shuffle(CollectionsMarshal.AsSpan(_fronts));
            foreach (var face in _fronts)
            {
                if (Reconnect(face) || CutPartition(face))
                    MarkFront(face.Wall - face.Outward);
            }
            foreach (var panel in _panels)
            {
                if (++_attempts % 64 == 0)
                    await suspend();
                CutPartition(panel);
            }

            var counters = 0;
            foreach (var face in _fronts)
            {
                if (counters >= settings.ServiceWings / 2)
                    break;
                if (++_attempts % 64 == 0)
                    await suspend();
                if (Counter(face))
                    counters++;
            }

            var infill = 0;
            foreach (var face in _fronts)
            {
                if (infill >= settings.ServiceWings / 2 || _rooms.Count == 0)
                    break;
                if (++_attempts % 64 == 0)
                    await suspend();
                if (!EmptyStretch(face))
                    continue;
                var kind = infill switch
                {
                    0 => ServiceRoom.Squat,
                    1 => ServiceRoom.Workshop,
                    _ => ServiceRoom.Ruins,
                };
                if (!Recess(face, 5, 4, kind, arcade: true) && !Recess(face, 5, 3, kind, arcade: true))
                    continue;
                infill++;
                var opposite = new Breach(face.Wall - face.Outward * 3, -face.Outward);
                var other = kind == ServiceRoom.Squat ? ServiceRoom.Mess : ServiceRoom.Stores;
                Recess(opposite, 5, 3, other);
            }
        }

        private bool Counter(Breach face)
        {
            var (wall, step) = face;
            if (!Panel(face) || !_owners.TryGetValue(wall + step, out var owner) || _reserved.Contains(wall + step))
                return false;
            var room = _rooms[owner];
            var side = face.Along;
            var next = face with { Wall = wall + side };
            if (room.Kind is ServiceRoom.Office or ServiceRoom.Closet || !Panel(next) ||
                !room.Bounds.ContainsTile(next.Wall + step) || _reserved.Contains(next.Wall + step) ||
                !passage.Contains(next.Wall - step) || bays.Contains(next.Wall - step) ||
                !lining.Contains(wall - side) || !lining.Contains(next.Wall + side))
                return false;
            Open(face);
            Open(next);
            var camp = room.Kind is ServiceRoom.Squat or ServiceRoom.Mess;
            var top = style.Desks[rng.Next(style.Desks.Count)];
            var paper = camp ? settings.Wrappers[rng.Next(settings.Wrappers.Count)] : settings.ScrapPaper;
            deck.Objects.Add((wall, top, ServiceFacing(-step)));
            deck.Objects.Add((wall, paper, ServiceFacing(-step)));
            var end = camp ? style.EndTable : style.Freight[rng.Next(style.Freight.Count)];
            deck.Objects.Add((next.Wall, end, ServiceFacing(-step)));
            return true;
        }

        private bool EmptyStretch(Breach face)
        {
            var (wall, step) = face;
            if (!Panel(face) || !Clear(wall + step))
                return false;
            for (var i = -3; i <= 3; i++)
            {
                var edge = wall + face.Along * i;
                if (!lining.Contains(edge) || !lining.Contains(edge - step * 3) ||
                    bays.Contains(edge - step) || bays.Contains(edge - step * 2) ||
                    !passage.Contains(edge - step) || !passage.Contains(edge - step * 2))
                    return false;
            }
            return true;
        }

        private bool ThroughShop(Breach face)
        {
            var (wall, step) = face;
            var along = face.Along;
            if (!Panel(face) || _busy.Contains(wall - step) || !lining.Contains(wall + along) || !lining.Contains(wall - along))
                return false;

            var depth = 0;
            while (depth <= 5 && Clear(wall + step * (depth + 1)))
                depth++;
            if (depth is < 2 or > 5)
                return false;
            var back = wall + step * (depth + 1);
            var exit = new Breach(back, -step);
            if (!Panel(exit) || !_owners.TryGetValue(back + step, out var index) || _rooms[index].Suite < 0 ||
                !lining.Contains(back + along) || !lining.Contains(back - along))
                return false;

            var left = 0;
            var right = 0;
            bool Fits(int i)
            {
                for (var j = 1; j <= depth; j++)
                {
                    if (!Clear(wall + along * i + step * j))
                        return false;
                }
                return true;
            }
            while (left > -2 && Fits(left - 1))
                left--;
            while (right < 2 && Fits(right + 1))
                right++;
            if (right - left < 2 || depth * (right - left + 1) < 9)
                return false;

            var start = wall + along * left + step;
            var end = back + along * right - step;
            var side = left < 0 ? -along : along;
            var lamp = (left < 0 ? start : end) + (left < 0 ? step : -step);
            var backing = lamp + side;
            if (mounted.Contains(backing) || deck.Floors.ContainsKey(backing) && !lining.Contains(backing))
                return false;
            var room = new Box2i(Math.Min(start.X, end.X), Math.Min(start.Y, end.Y),
                Math.Max(start.X, end.X) + 1, Math.Max(start.Y, end.Y) + 1);
            for (var x = room.Left; x < room.Right; x++)
            for (var y = room.Bottom; y < room.Top; y++)
                deck.Floors.Add(new Vector2i(x, y), style.Receiving);
            for (var x = room.Left; x < room.Right; x++)
            for (var y = room.Bottom; y < room.Top; y++)
                Enclose(new Vector2i(x, y));
            Door(face);
            Door(exit);
            mounted.Add(backing);
            _reserved.Add(lamp);
            deck.Objects.Add((lamp, style.Lamp, ServiceFacing(-side)));
            var kind = _rooms[index].Kind switch
            {
                ServiceRoom.Squat or ServiceRoom.Mess => ServiceRoom.Controls,
                ServiceRoom.Ruins => ServiceRoom.Stores,
                _ => ServiceRoom.Workshop,
            };
            Outfit(room, kind);
            MarkFront(wall - step);
            return true;
        }

        private void PrioritizeGaps()
        {
            var next = 0;
            for (var i = 0; i < _fronts.Count; i++)
            {
                var face = _fronts[i];
                var lane = face.Wall - face.Outward;
                if (!Clear(face.Wall + face.Outward) || _busy.Contains(lane))
                    continue;
                var span = 1;
                while (span <= 5 && passage.Contains(lane - face.Along * span) && passage.Contains(lane + face.Along * span) &&
                       !_busy.Contains(lane - face.Along * span) && !_busy.Contains(lane + face.Along * span))
                    span++;
                if (span <= 5)
                    continue;
                (_fronts[next], _fronts[i]) = (_fronts[i], _fronts[next]);
                next++;
            }
        }

        private void Outfit(Box2i room, ServiceRoom kind)
        {
            _occupied.Clear();
            _places.Clear();
            plan.OutfitService(deck, settings, room, _reserved, kind, rng, _directions, _occupied, _places);
        }

        private async Task FurnishRooms()
        {
            for (var i = 0; i < _rooms.Count; i++)
            {
                if (i % 8 == 0)
                    await suspend();
                var (room, kind, _) = _rooms[i];
                if (kind == ServiceRoom.Office)
                    continue;
                if (_rear is { } rear && room.ContainsTile(rear.Wall + rear.Outward))
                    kind = ServiceRoom.Squat;
                else if (kind == ServiceRoom.Squat && rng.Next(3) == 0)
                    kind = rng.Next(3) switch
                    {
                        0 => ServiceRoom.Stores,
                        1 => ServiceRoom.Mess,
                        _ => ServiceRoom.Controls,
                    };
                else if (kind == ServiceRoom.Ruins && rng.Next(3) == 0)
                    kind = rng.Next(2) == 0 ? ServiceRoom.Workshop : ServiceRoom.Machinery;
                Outfit(room, kind);
            }
        }

        private async Task BuildStalls()
        {
            foreach (var cutout in _cutouts)
            {
                var kind = rng.Next(4) switch
                {
                    0 => ServiceRoom.Squat,
                    1 => ServiceRoom.Workshop,
                    2 => ServiceRoom.Ruins,
                    _ => ServiceRoom.Stores,
                };
                Outfit(cutout, kind);
            }

            var stalls = 0;
            foreach (var face in _fronts)
            {
                if (stalls >= settings.ServiceWings * 2 || _rooms.Count == 0)
                    break;
                if (++_attempts % 64 == 0)
                    await suspend();
                var (wall, step) = face;
                var apron = wall - step;
                if (!Panel(face) || _busy.Contains(apron) || !Clear(wall + step))
                    continue;
                var along = face.Along;
                var width = rng.Next(2, 6);
                var span = 0;
                for (; span < width; span++)
                {
                    var edge = wall + along * span;
                    if (!Entry(edge, step) || !Panel(new Breach(edge, step)))
                        break;
                }
                if (span < 2 || !lining.Contains(wall - along) || !lining.Contains(wall + along * span))
                    continue;

                var pallet = style.Freight[rng.Next(style.Freight.Count)];
                var wreck = settings.Wrecks[rng.Next(settings.Wrecks.Count)];
                var floor = settings.Concrete[rng.Next(settings.Concrete.Count)];
                var freight = rng.Next(3) != 0;
                var gap = rng.Next(span);
                var stack = rng.Next(2) == 0 ? style.Machine : style.Freight[rng.Next(style.Freight.Count)];
                for (var i = 0; i < span; i++)
                {
                    var edge = wall + along * i;
                    lining.Remove(edge);
                    _openings.Add(edge);
                    deck.Floors[edge] = freight ? style.Receiving : floor;
                    Enclose(edge);
                    var item = i == gap ? settings.Litter[rng.Next(settings.Litter.Count)] :
                        freight ? i % 2 == 0 ? stack : pallet : i == (gap + 1) % span ? wreck : style.Refuse[rng.Next(style.Refuse.Count)];
                    deck.Objects.Add((edge, item, ServiceFacing(-step)));
                    _reserved.Add(edge - step);
                }
                MarkFront(apron);
                MarkFront(apron + along * (span - 1));
                stalls++;
            }
        }

        private void Finish()
        {
            foreach (var tile in passage)
            {
                if (bays.Contains(tile) || _reserved.Contains(tile) || rng.Next(13) != 0)
                    continue;
                var turn = _directions[rng.Next(_directions.Length)];
                var paper = rng.Next(3) == 0;
                for (var i = 0; i < 3; i++)
                {
                    var point = tile + turn * i;
                    if (!passage.Contains(point) || bays.Contains(point) || !_reserved.Add(point))
                        break;
                    var scraps = paper ? style.OfficeClutter : settings.Litter;
                    deck.Objects.Add((point, scraps[rng.Next(scraps.Count)], ServiceFacing(turn)));
                    if (rng.Next(2) == 0)
                        break;
                }
            }

            foreach (var wall in lining)
            {
                if (mounted.Contains(wall) || _rock.Contains(wall))
                    continue;
                foreach (var step in _directions)
                {
                    var near = wall - step;
                    var far = wall + step;
                    if (!_owners.ContainsKey(near) || bays.Contains(far) ||
                        !(_walkways.Contains(far) || _owners.ContainsKey(far) && Suite(near) != Suite(far)) ||
                        rng.Next(passage.Contains(far) ? 3 : _walkways.Contains(far) ? 2 : 6) != 0)
                        continue;
                    _openings.Add(wall);
                    mounted.Add(wall);
                    deck.Objects.Add((wall, style.Window, Angle.Zero));
                    break;
                }
            }

            deck.Objects.RemoveAll(item => item.Prototype == style.Wall && _openings.Contains(item.Tile));
        }
    }

    private void FurnishOffice(Deck deck, DistrictLevels settings, Vector2i corner, Vector2i along,
        Vector2i inward, Random rng)
    {
        void Put(int x, int y, EntProtoId item, Vector2i face) =>
            deck.Objects.Add((corner + along * x + inward * y, item, ServiceFacing(face)));

        var desk = style.Desks[rng.Next(style.Desks.Count)];
        var firstBroken = rng.Next(2) == 0;
        var wrapper = settings.Wrappers[rng.Next(settings.Wrappers.Count)];
        var plant = style.Plants[rng.Next(style.Plants.Count)];

        void Desk(int x, int y, Vector2i face, EntProtoId item)
        {
            Put(x, y, desk, face);
            Put(x, y, item, face);
        }

        void Station(int x, int y, int dx, int dy, bool broken)
        {
            var face = along * dx + inward * dy;
            Desk(x, y, face, style.Monitor);
            Put(x + dx, y + dy, settings.OfficeRug, face);
            Put(x + dx, y + dy, broken ? settings.BrokenChair : style.Chairs[rng.Next(style.Chairs.Count)], -face);
        }

        void Filing(int x, int y, Vector2i face) =>
            Put(x, y, style.Filing[rng.Next(style.Filing.Count)], face);

        void Papers(int x, int y) => Put(x, y, style.OfficeClutter[rng.Next(style.OfficeClutter.Count)], along);

        switch (rng.Next(3))
        {
            case 0:
                Station(2, 1, 0, 1, firstBroken);
                Station(3, 2, 0, -1, !firstBroken);
                Desk(0, 1, along, settings.ScrapPaper);
                Desk(0, 2, along, wrapper);
                Filing(0, 0, along);
                Filing(5, 0, -along);
                Filing(5, 1, -along);
                Filing(5, 2, -along);
                Papers(1, 0);
                Papers(1, 2);
                Papers(4, 3);
                Put(0, 3, plant, along);
                Put(5, 3, settings.WasteBin, -along);
                break;
            case 1:
                Station(0, 1, 0, 1, firstBroken);
                Station(2, 2, 1, 0, !firstBroken);
                Desk(2, 1, -inward, settings.ScrapPaper);
                Desk(3, 1, along, wrapper);
                Filing(4, 0, inward);
                Filing(5, 0, inward);
                Filing(5, 2, -along);
                Filing(5, 3, -along);
                Papers(1, 1);
                Papers(4, 2);
                Papers(2, 3);
                Put(0, 0, plant, along);
                Put(0, 3, settings.WasteBin, along);
                break;
            default:
                Station(0, 2, 0, -1, firstBroken);
                Station(3, 1, -1, 0, !firstBroken);
                Desk(3, 2, inward, settings.ScrapPaper);
                Desk(2, 2, inward, wrapper);
                Filing(5, 0, -along);
                Filing(5, 1, -along);
                Filing(5, 2, -along);
                Filing(5, 3, -along);
                Papers(1, 2);
                Papers(2, 3);
                Papers(4, 1);
                Put(0, 0, plant, inward);
                Put(0, 3, settings.WasteBin, along);
                break;
        }
    }

    private static bool ServiceAccess(Box2i room, HashSet<Vector2i> occupied, Vector2i[] directions)
    {
        var area = room.Width * room.Height;
        Span<Vector2i> pending = stackalloc Vector2i[area];
        Span<bool> visited = stackalloc bool[area];
        visited.Clear();
        int Index(Vector2i tile) => (tile.Y - room.Bottom) * room.Width + tile.X - room.Left;

        var count = 0;
        for (var i = 0; i < area; i++)
        {
            var tile = room.BottomLeft + new Vector2i(i % room.Width, i / room.Width);
            if (occupied.Contains(tile))
                continue;
            pending[count++] = tile;
            visited[i] = true;
            break;
        }

        var touched = count;
        for (var i = 0; i < count; i++)
        foreach (var step in directions)
        {
            var next = pending[i] + step;
            if (!room.ContainsTile(next))
                continue;
            var index = Index(next);
            if (visited[index])
                continue;
            visited[index] = true;
            touched++;
            if (!occupied.Contains(next))
                pending[count++] = next;
        }
        return touched == area && count >= 3;
    }

    private void OutfitService(Deck deck, DistrictLevels settings, Box2i room, HashSet<Vector2i> reserved,
        ServiceRoom kind, Random rng, Vector2i[] directions, HashSet<Vector2i> occupied, List<Vector2i> places)
    {
        EntProtoId Pick(List<EntProtoId> items) => items[rng.Next(items.Count)];
        var inside = room.Enlarged(-1);
        for (var x = room.Left; x < room.Right; x++)
        for (var y = room.Bottom; y < room.Top; y++)
        {
            var tile = new Vector2i(x, y);
            if (!reserved.Contains(tile))
                places.Add(tile);
        }
        rng.Shuffle(CollectionsMarshal.AsSpan(places));

        bool Fits(Vector2i tile) => room.ContainsTile(tile) && !reserved.Contains(tile) && !occupied.Contains(tile);

        bool Place(Vector2i tile, EntProtoId item, Vector2i facing)
        {
            if (!Fits(tile))
                return false;
            var storage = item == settings.WorkshopShelf || style.Cabinets.Contains(item) ||
                style.Filing.Contains(item) || style.Racks.Contains(item);
            var reach = tile + facing;
            if (storage && (!room.ContainsTile(reach) || occupied.Contains(reach)))
                return false;
            occupied.Add(tile);
            if (!ServiceAccess(room, occupied, directions))
            {
                occupied.Remove(tile);
                return false;
            }
            if (storage)
                reserved.Add(reach);
            deck.Objects.Add((tile, item, ServiceFacing(facing)));
            return true;
        }

        void Top(Vector2i tile, EntProtoId item, Vector2i facing) =>
            deck.Objects.Add((tile, item, ServiceFacing(facing)));

        var area = room.Width * room.Height;
        var large = area >= 30;
        var camp = kind is ServiceRoom.Squat or ServiceRoom.Mess;
        var budget = Math.Min(places.Count, area / (camp || kind == ServiceRoom.Workshop ? 4 : 6) + rng.Next(1, 3));
        var bench = Pick(style.Benches);
        var face = rng.Next(4);
        var turned = rng.Next(2) == 0;
        var pallet = Pick(style.Freight);
        if (camp || kind == ServiceRoom.Controls)
        {
            var finish = settings.Concrete[rng.Next(settings.Concrete.Count)];
            for (var x = room.Left; x < room.Right; x++)
            for (var y = room.Bottom; y < room.Top; y++)
                deck.Floors[new Vector2i(x, y)] = finish;
        }

        if (large && room.Width >= 5 && room.Height >= 5 &&
            kind is ServiceRoom.Squat or ServiceRoom.Ruins)
        {
            var across = room.Width >= room.Height ? Vector2i.Right : Vector2i.Up;
            var along = new Vector2i(-across.Y, across.X);
            if (turned)
                along = -along;
            var start = room.Center.Floored() - across * (face % 2);
            while (room.ContainsTile(start - along))
                start -= along;
            var length = Math.Min(5, Math.Min(room.Width, room.Height) - 2);
            if (Fits(start) && Fits(start + along))
            {
                for (var i = 0; i < length; i++)
                {
                    var tile = start + along * i;
                    var glass = !camp && i > 0 && i < length - 1;
                    if (!Place(tile, glass ? style.Window : style.Wall, across))
                        break;
                    budget++;
                }
                var nook = start + along - across;
                if (camp && Place(nook, Pick(settings.Mattresses), -across))
                {
                    if (Place(nook + along, style.EndTable, -across))
                        Top(nook + along, Pick(settings.Wrappers), -across);
                    Place(nook + across * 2, Pick(style.Filing), across);
                }
            }
        }

        if (kind == ServiceRoom.Plant)
        {
            var run = room.Width > room.Height ? Vector2i.Right : Vector2i.Up;
            var side = new Vector2i(-run.Y, run.X);
            var center = room.Center.Floored();
            var rack = Pick(style.Racks);
            for (var i = -4; i <= 3; i++)
            {
                var aisle = center + run * i;
                deck.Floors[aisle] = style.Plating;
                deck.Floors[aisle - side] = style.Plating;
                if (i is -1 or 0)
                    continue;
                var bank = aisle + side;
                deck.Floors[bank] = style.Plate;
                Place(bank, i == 3 ? Pick(settings.Wrecks) : style.Machine, -side);
                Place(aisle - side * 2, i < 0 ? rack : pallet, side);
            }
            var console = center - run * 5 - side;
            if (Place(console, bench, -side) && Place(console - side, style.FoldingChair, side))
                Top(console, style.Monitor, -side);
        }

        var quarters = kind == ServiceRoom.Squat && !large && turned;
        if (quarters)
        {
            var run = room.Width >= room.Height ? Vector2i.Right : Vector2i.Up;
            var front = new Vector2i(-run.Y, run.X);
            if (face % 2 == 0)
                front = -front;
            foreach (var nightstand in places)
            {
                if (room.ContainsTile(nightstand - front) || !Fits(nightstand - run) || !Fits(nightstand + run) ||
                    !Fits(nightstand + front) || !Place(nightstand, style.EndTable, front))
                    continue;
                Top(nightstand, Pick(settings.Wrappers), front);
                Place(nightstand - run, Pick(settings.Mattresses), front);
                Place(nightstand + run, Pick(settings.Mattresses), front);
                reserved.Add(nightstand + front);
                break;
            }
        }

        var repair = false;
        if (!large && kind == ServiceRoom.Workshop && turned)
        {
            var front = directions[face];
            var along = directions[(face + 1) % 4];
            foreach (var tile in places)
            {
                var counter = tile + along;
                var machine = tile + front;
                if (!Fits(tile) || !Fits(counter) || !Fits(machine) || !Fits(counter + front))
                    continue;
                occupied.Add(tile);
                occupied.Add(counter);
                occupied.Add(machine);
                if (!ServiceAccess(room, occupied, directions))
                {
                    occupied.Remove(tile);
                    occupied.Remove(counter);
                    occupied.Remove(machine);
                    continue;
                }
                Top(tile, pallet, along);
                Top(machine, style.Machine, along);
                Top(counter, bench, front);
                Top(counter, settings.ScrapPaper, front);
                reserved.Add(counter + front);
                repair = true;
                break;
            }
        }

        var dismantled = kind == ServiceRoom.Machinery && turned;
        var salvage = kind == ServiceRoom.Workshop && rng.Next(3) == 0;
        var centerpiece = kind switch
        {
            ServiceRoom.Squat => Pick(settings.Mattresses),
            ServiceRoom.Mess => style.FoldingTable,
            ServiceRoom.Machinery => dismantled ? Pick(settings.Wrecks) : style.Machine,
            ServiceRoom.Stores => rng.Next(2) == 0 ? Pick(style.Racks) : pallet,
            ServiceRoom.Ruins => Pick(settings.Wrecks),
            _ => bench,
        };
        foreach (var tile in places)
        {
            if (repair || quarters && occupied.Count >= 3 || kind is ServiceRoom.Closet or ServiceRoom.Plant)
                break;
            if (!inside.ContainsTile(tile))
                continue;
            var front = directions[face];
            var along = directions[(face + (turned ? 1 : 3)) % 4];
            if (kind == ServiceRoom.Squat && !Fits(tile - front))
                front = -front;
            if (large && kind == ServiceRoom.Machinery && (tile - room.Center.Floored()).LengthSquared > 2)
                continue;
            if (!Place(tile, centerpiece, front))
                continue;

            if (dismantled)
            {
                deck.Floors[tile] = style.Plate;
                var axle = tile + along;
                Place(axle, Pick(style.Tires), front);
                Place(tile - front, pallet, along);
                if (large)
                {
                    Place(axle - front, Pick(style.Tires), -along);
                    Place(tile + front * 2, style.Machine, -front);
                    Place(tile + front * 2 - along, Pick(settings.Wrecks), -front);
                }
            }
            else if (salvage)
            {
                Top(tile, settings.ScrapPaper, front);
                Place(tile + front, style.FoldingChair, -front);
                Place(tile - along, Pick(settings.Wrecks), front);
                Place(tile - front, Pick(style.Racks), along);
            }
            else if (large && kind == ServiceRoom.Machinery)
            {
                for (var i = -1; i <= 1; i++)
                for (var j = -1; j <= 1; j++)
                {
                    var point = tile + front * i + along * j;
                    deck.Floors[point] = i == 0 ? style.Plate : style.Plating;
                    if (i == 0 && j != 0)
                        Place(point, style.Machine, front);
                }
                if (Place(tile + front, bench, front) && Place(tile + front * 2, Pick(style.Chairs), -front))
                    Top(tile + front, style.Monitor, front);
            }
            else if (large && kind == ServiceRoom.Mess && rng.Next(2) == 0)
            {
                Top(tile, Pick(settings.Wrappers), front);
                var counter = tile + along;
                if (Place(counter, bench, front))
                {
                    Top(counter, settings.ScrapPaper, front);
                    var sideTable = counter - front;
                    if (Place(sideTable, style.EndTable, -along))
                        Top(sideTable, Pick(settings.Wrappers), -along);
                    Place(counter + front, style.FoldingChair, -front);
                }
                if (!Place(tile + front, style.FoldingChair, -front))
                    Place(tile - along, style.FoldingChair, along);
                Place(tile - along - front, settings.WasteBin, along);
                var mat = tile - front;
                if (Fits(mat) && reserved.Add(mat))
                    Top(mat, style.Mat, front);
            }
            else if (kind == ServiceRoom.Mess)
            {
                Top(tile, Pick(settings.Wrappers), front);
                deck.Floors[tile] = style.Plate;
                var seatSide = rng.Next(2) == 0 ? front : -front;
                if (!Place(tile + seatSide, style.FoldingChair, -seatSide))
                    Place(tile - along, style.FoldingChair, along);

                var mealBench = tile + along;
                if (large && rng.Next(3) != 0 && Place(mealBench, Pick(style.Benches), front))
                {
                    Top(mealBench, Pick(settings.Wrappers), front);
                    Place(mealBench - seatSide, style.FoldingChair, seatSide);
                    Place(mealBench + along, settings.WasteBin, front);
                }
                else
                {
                    var sideTable = tile + along - seatSide;
                    if (Place(sideTable, style.EndTable, -along))
                        Top(sideTable, rng.Next(2) == 0 ? Pick(settings.Wrappers) : settings.ScrapPaper, -along);
                    if (large)
                        Place(tile + along + seatSide, Pick(style.Refuse), front);
                }
            }
            else if (kind == ServiceRoom.Squat)
            {
                var bedside = tile - front;
                if (rng.Next(3) == 0 && Place(bedside, Pick(style.Desks), along))
                {
                    if (Place(bedside + along, style.FoldingChair, -along))
                        Top(bedside, style.Monitor, along);
                    else
                        Top(bedside, settings.ScrapPaper, along);
                    Place(bedside - along, Pick(style.Plants), along);
                }
                else if (rng.Next(3) == 0)
                {
                    Place(bedside, Pick(style.Filing), along);
                    Place(bedside - along, Pick(style.Racks), front);
                }
                else if (Place(bedside, style.EndTable, front))
                    Top(bedside, rng.Next(2) == 0 ? Pick(settings.Wrappers) : settings.ScrapPaper, front);
                if (Fits(tile + front) && reserved.Add(tile + front))
                    Top(tile + front, style.Mat, front);

                var mealTable = tile + along;
                if (large && Place(mealTable, rng.Next(2) == 0 ? Pick(style.Benches) : style.FoldingTable, front))
                {
                    Top(mealTable, Pick(settings.Wrappers), front);
                    Place(mealTable + front, style.FoldingChair, -front);
                }
                if (large && rng.Next(2) == 0)
                    Place(bedside - along, Pick(settings.Mattresses), along);
            }
            else if (kind == ServiceRoom.Controls && face < 2)
            {
                Top(tile, settings.ScrapPaper, front);
                var files = Pick(style.Filing);
                Place(tile + along, files, front);
                Place(tile + along * 2, files, front);
                if (Place(tile - along, style.EndTable, front))
                    Top(tile - along, Pick(style.OfficeClutter), front);
                Place(tile - front, Pick(settings.Wrecks), -front);
            }
            else if (kind == ServiceRoom.Controls)
            {
                if (Place(tile + front, Pick(style.Chairs), -front))
                    Top(tile, style.Monitor, front);
                if (turned)
                {
                    if (Place(tile + along, bench, front))
                        Top(tile + along, settings.ScrapPaper, front);
                }
                else
                {
                    Place(tile - front, style.Machine, -front);
                    Place(tile - along, Pick(style.Filing), -along);
                }
            }
            else if (kind == ServiceRoom.Stores && large)
            {
                var rack = Pick(style.Racks);
                for (var i = -1; i <= 2; i++)
                {
                    var point = tile + along * i;
                    if (i != 0)
                        Place(point, centerpiece, front);
                    if (Place(point + front * 3, rack, -front))
                        deck.Floors[point + front * 2] = style.Receiving;
                }
            }
            else if (kind == ServiceRoom.Ruins)
            {
                switch (rng.Next(large ? 4 : 6))
                {
                    case 0:
                        Place(tile + along, pallet, front);
                        Place(tile - along, Pick(style.Racks), front);
                        break;
                    case 1:
                        if (Place(tile + along, bench, front))
                            Top(tile + along, settings.ScrapPaper, front);
                        Place(tile - front, Pick(style.Refuse), front);
                        break;
                    case 2:
                        Place(tile - along, Pick(settings.Wrecks), front);
                        Place(tile + along, Pick(settings.Wrecks), front);
                        break;
                    case 3:
                        Place(tile - front, Pick(style.Tires), along);
                        Place(tile - front + along, Pick(style.Refuse), along);
                        break;
                }
            }
            else
            {
                var span = large ? rng.Next(2, 5) : rng.Next(1, 3);
                for (var i = 1; i < span; i++)
                {
                    if (!Place(tile + along * i, centerpiece, front))
                        break;
                }
                if (kind == ServiceRoom.Workshop)
                {
                    Top(tile, settings.ScrapPaper, front);
                    Place(tile + front, style.FoldingChair, -front);
                }
                else if (kind == ServiceRoom.Machinery)
                {
                    deck.Floors[tile] = style.Plate;
                    Place(tile - front, bench, -front);
                }
            }
            break;
        }

        if (kind == ServiceRoom.Workshop)
        {
            foreach (var start in places)
            {
                if (inside.ContainsTile(start) || !Fits(start))
                    continue;
                var front = start.X == room.Left ? Vector2i.Right : start.X == room.Right - 1 ? Vector2i.Left :
                    start.Y == room.Bottom ? Vector2i.Up : Vector2i.Down;
                var along = new Vector2i(-front.Y, front.X);
                if (turned)
                    along = -along;
                var work = start + along;
                var mat = work + front;
                if (!Fits(work) || !Fits(mat) || !Place(start, settings.WorkshopShelf, front))
                    continue;
                if (Place(work, bench, front))
                {
                    reserved.Add(mat);
                    deck.Floors[mat] = style.Hardstand;
                    Top(mat, style.Mat, front);
                    if (large)
                        Place(work + along, bench, front);
                }
                break;
            }
        }
        else if (large && occupied.Count > 0 && kind is not (ServiceRoom.Machinery or ServiceRoom.Plant))
        {
            var distance = 5f;
            Vector2i? second = null;
            foreach (var tile in places)
            {
                if (!inside.ContainsTile(tile) || !Fits(tile))
                    continue;
                var clearance = float.MaxValue;
                foreach (var point in occupied)
                    clearance = MathF.Min(clearance, (tile - point).LengthSquared);
                if (clearance <= distance)
                    continue;
                distance = clearance;
                second = tile;
            }

            if (second is { } start)
            {
                var offset = room.Center.Floored() - start;
                var front = Math.Abs(offset.X) > Math.Abs(offset.Y) ? new Vector2i(Math.Sign(offset.X), 0) :
                    offset.Y >= 0 ? Vector2i.Up : Vector2i.Down;
                var along = new Vector2i(-front.Y, front.X);
                var screen = start - front;
                if (camp)
                {
                    if (rng.Next(2) == 0)
                    {
                        if (Place(start, style.EndTable, front))
                            Top(start, Pick(settings.Wrappers), front);
                        Place(start + along, Pick(settings.Mattresses), front);
                        Place(start - along, Pick(settings.Mattresses), front);
                        Place(screen, Pick(style.Filing), along);
                        Place(screen - along, Pick(settings.Wrecks), front);
                    }
                    else
                    {
                        if (Place(start, Pick(style.Desks), front))
                        {
                            if (kind == ServiceRoom.Squat && Place(start + front, style.FoldingChair, -front))
                                Top(start, style.Monitor, front);
                            else
                                Top(start, settings.ScrapPaper, front);
                        }
                        if (Place(start + along, style.EndTable, front))
                            Top(start + along, Pick(settings.Wrappers), front);
                        Place(screen, Pick(style.Filing), -along);
                        Place(screen + along, Pick(style.Plants), front);
                    }
                }
                else if (kind == ServiceRoom.Ruins || kind == ServiceRoom.Stores)
                {
                    Place(start, pallet, front);
                    Place(start - along, pallet, front);
                    Place(screen + along, Pick(style.Tires), front);
                    Place(start + along, Pick(style.Racks), front);
                }
                else if (kind == ServiceRoom.Controls)
                {
                    Place(start, Pick(style.Filing), front);
                    Place(start + along, Pick(style.Filing), front);
                    Place(screen - along, Pick(style.Plants), front);
                }
                else
                {
                    Place(start, pallet, front);
                    Place(start + along, Pick(style.Racks), front);
                    Place(screen, Pick(settings.Wrecks), along);
                }
            }
        }

        foreach (var tile in places)
        {
            if (occupied.Count >= budget)
                break;
            if (inside.ContainsTile(tile) || occupied.Contains(tile))
                continue;
            var inward = tile.X == room.Left ? Vector2i.Right : tile.X == room.Right - 1 ? Vector2i.Left :
                tile.Y == room.Bottom ? Vector2i.Up : Vector2i.Down;
            var item = kind switch
            {
                ServiceRoom.Closet => turned ? Pick(style.Cabinets) : Pick(style.Filing),
                ServiceRoom.Mess => rng.Next(6) switch
                {
                    0 => settings.WasteBin,
                    1 => Pick(style.Refuse),
                    2 => style.EndTable,
                    3 => Pick(style.Filing),
                    4 => Pick(style.Racks),
                    _ => Pick(settings.Wrecks),
                },
                ServiceRoom.Squat => rng.Next(6) switch
                {
                    0 => Pick(style.Filing),
                    1 => Pick(style.Refuse),
                    2 => Pick(settings.Wrecks),
                    3 => style.EndTable,
                    4 => Pick(style.Racks),
                    _ => Pick(style.Plants),
                },
                ServiceRoom.Ruins => rng.Next(3) == 0 ? Pick(style.Refuse) : Pick(settings.Wrecks),
                ServiceRoom.Controls => Pick(style.Filing),
                ServiceRoom.Stores => rng.Next(3) == 0 ? pallet : Pick(style.Racks),
                ServiceRoom.Workshop => rng.Next(3) == 0 ? settings.WorkshopShelf : bench,
                ServiceRoom.Machinery => dismantled ? Pick(style.Refuse) : rng.Next(2) == 0 ? style.Machine : pallet,
                _ => rng.Next(4) switch
                {
                    0 => Pick(style.Cabinets),
                    1 => Pick(style.Tires),
                    2 => pallet,
                    _ => Pick(style.Racks),
                },
            };
            if (!Place(tile, item, inward))
                continue;
            if (kind is ServiceRoom.Stores or ServiceRoom.Controls && rng.Next(2) == 0)
                Place(tile + new Vector2i(inward.Y, -inward.X), item, inward);
        }

        var loose = kind == ServiceRoom.Ruins || dismantled ? rng.Next(2, 6) : camp ? rng.Next(1, 4) : rng.Next(2);
        foreach (var tile in places)
        {
            if (loose == 0)
                break;
            if (occupied.Contains(tile) || reserved.Contains(tile))
                continue;
            var debris = camp && rng.Next(4) == 0 ? Pick(settings.Wrappers) : Pick(settings.Litter);
            deck.Objects.Add((tile, debris, Angle.FromDegrees(90 * rng.Next(4))));
            loose--;
        }
    }
}
