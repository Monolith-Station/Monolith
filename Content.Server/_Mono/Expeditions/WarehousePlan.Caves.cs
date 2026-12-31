using System.Linq;
using System.Numerics;
using System.Threading.Tasks;
using Content.Shared._Mono.Expeditions;
using Robust.Shared.Noise;

namespace Content.Server._Mono.Expeditions;

internal sealed partial class WarehousePlan
{
    private record struct Breach(Vector2i Wall, Vector2i Outward)
    {
        public Vector2i Along => new(-Outward.Y, Outward.X);
        public Vector2i Throat => Wall + Outward * 4;

        public bool Crowds(Breach other) =>
            (Wall - other.Wall).LengthSquared < (Outward == -other.Outward ? 9 : 100);
    }

    private async Task BuildCaves(Deck deck, DistrictLevels settings, HashSet<Vector2i> lining,
        HashSet<Vector2i> mounted, HashSet<Vector2i> passage, HashSet<Vector2i> bays, Random rng, Func<Task> suspend)
    {
        if (settings.CaveLinks == 0)
            return;

        bool CanOpen(Breach mouth)
        {
            var tile = mouth.Wall;
            var inside = tile - mouth.Outward;
            return lining.Contains(tile) && !mounted.Contains(tile) && passage.Contains(inside) && !bays.Contains(inside) &&
                   lining.Contains(tile + mouth.Along) && lining.Contains(tile - mouth.Along) &&
                   !deck.Floors.ContainsKey(tile + mouth.Outward) && !deck.Floors.ContainsKey(tile + mouth.Outward * 2) &&
                   !deck.Floors.ContainsKey(tile + mouth.Outward * 3) && !deck.Floors.ContainsKey(mouth.Throat);
        }

        var choices = new List<Breach>();
        var directions = new[] { Vector2i.Up, Vector2i.Down, Vector2i.Left, Vector2i.Right };
        foreach (var tile in lining)
        foreach (var side in directions)
        {
            var opening = new Breach(tile, side);
            if (CanOpen(opening))
                choices.Add(opening);
        }

        var remaining = deck.Floors.Count - deck.Objects.Count;
        var breaches = new HashSet<Vector2i>();
        var holes = new HashSet<Vector2i>();
        var cave = new HashSet<Vector2i>();
        void Open(Breach mouth)
        {
            holes.Add(mouth.Wall);
            for (var i = 1; i < 4; i++)
                cave.Add(mouth.Wall + mouth.Outward * i);
        }

        void Widen(Breach mouth)
        {
            var offset = rng.Next(2) == 0 ? mouth.Along : -mouth.Along;
            var next = new Breach(mouth.Wall + offset, mouth.Outward);
            if (!CanOpen(next))
                return;
            if (rng.Next(3) != 0)
                holes.Add(next.Wall);
            var lip = holes.Contains(next.Wall) ? 1 : rng.Next(2, 4);
            for (var i = lip; i < 4; i++)
                cave.Add(next.Wall + next.Outward * i);
        }

        var banks = new Dictionary<Vector2i, int>();
        var bends = new List<Vector2i>();
        var partners = new List<(Breach Mouth, int Score)>();
        var deferred = new List<Breach>();
        var tight = false;
        for (var attempt = 0; bends.Count < settings.CaveLinks; attempt++)
        {
            if (choices.Count < 2)
            {
                if (tight || choices.Count + deferred.Count < 2)
                    break;
                choices.AddRange(deferred);
                deferred.Clear();
                tight = true;
            }
            if (attempt % 4 == 0)
                await suspend();
            var pick = rng.Next(choices.Count);
            var start = choices[pick];
            choices[pick] = choices[^1];
            choices.RemoveAt(choices.Count - 1);
            if (!tight)
                deferred.Add(start);
            partners.Clear();
            foreach (var other in choices)
            {
                var delta = other.Wall - start.Wall;
                if (delta.LengthSquared < (tight ? 144 : 196) || delta.LengthSquared > 1024 || start.Outward == other.Outward)
                    continue;
                var facing = start.Outward == -other.Outward;
                var depth = facing ? 10 : tight ? -4 : 6;
                if (Vector2.Dot(delta, start.Outward) < depth || Vector2.Dot(-delta, other.Outward) < depth)
                    continue;
                var score = rng.Next(100) + (facing ? 100 : 0);
                partners.Add((other, score));
            }

            partners.Sort((a, b) => b.Score.CompareTo(a.Score));
            for (var i = 0; i < Math.Min(4, partners.Count); i++)
            {
                var end = partners[i].Mouth;
                cave.Clear();
                if (!CarveCave(deck, start, end, cave, rng, out var bend))
                    continue;

                holes.Clear();
                Open(start);
                Open(end);
                Widen(start);
                Widen(end);
                if (cave.Count + holes.Count >= remaining || cave.Any(banks.ContainsKey) ||
                    cave.Max(t => t.X) - cave.Min(t => t.X) < 4 || cave.Max(t => t.Y) - cave.Min(t => t.Y) < 4)
                    continue;

                remaining -= cave.Count + holes.Count;
                breaches.UnionWith(holes);
                bends.Add(bend);
                foreach (var tile in cave)
                {
                    deck.Floors.Add(tile, settings.CaveFloor);
                    foreach (var step in directions)
                    {
                        var near = tile + step;
                        if (!banks.TryAdd(near, bends.Count) && banks[near] != bends.Count)
                            banks[near] = 0;
                    }
                }
                bool Taken(Breach b) => b.Crowds(start) || b.Crowds(end) || !CanOpen(b);
                choices.RemoveAll(Taken);
                deferred.RemoveAll(Taken);
                break;
            }
        }

        if (bends.Count > 0 && rng.NextSingle() < settings.ChamberChance)
        {
            await suspend();
            var index = rng.Next(bends.Count);
            var bend = bends[index];
            var noise = new FastNoiseLite(rng.Next());
            noise.SetFrequency(0.16f);
            var pending = new Queue<Vector2i>();
            var visited = new HashSet<Vector2i> { bend };
            var center = new Angle(rng.NextDouble() * Math.Tau).ToVec() * rng.Next(1, 5);
            var spur = center + new Angle(rng.NextDouble() * Math.Tau).ToVec() * rng.Next(6, 10);
            var radius = 5f + rng.NextSingle() * 1.5f;
            cave.Clear();
            pending.Enqueue(bend);
            while (pending.TryDequeue(out var tile))
            {
                foreach (var step in directions)
                {
                    var next = tile + step;
                    if (!visited.Add(next) || lining.Contains(next) ||
                        banks.TryGetValue(next, out var bank) && bank != index + 1)
                        continue;

                    var offset = next - bend;
                    var edge = noise.GetNoise(next.X - origin.X, next.Y - origin.Y) * 2.5f;
                    if (Vector2.Distance(offset, center) > radius + edge &&
                        Vector2.Distance(offset, spur) > 3.5f + edge)
                        continue;

                    if (!deck.Floors.ContainsKey(next))
                        cave.Add(next);
                    pending.Enqueue(next);
                }
            }

            if (cave.Count < remaining)
            {
                foreach (var tile in cave)
                    deck.Floors.Add(tile, settings.CaveFloor);
            }
        }

        deck.Objects.RemoveAll(item => item.Prototype == style.Wall && breaches.Contains(item.Tile));
        foreach (var tile in breaches)
            deck.Objects.Add((tile, style.Rubble, Angle.Zero));
    }

    private static bool CarveCave(Deck deck, Breach start, Breach end, HashSet<Vector2i> cave,
        Random rng, out Vector2i bend)
    {
        bend = default;
        var delta = end.Throat - start.Throat;
        var normal = Vector2.Normalize(new Vector2(-delta.Y, delta.X));
        var spans = Math.Max(4, (int) delta.Length / 5);
        var chamber = rng.Next(1, spans);
        Vector2 from = start.Throat;
        var width = 1.25f;
        for (var i = 1; i <= spans; i++)
        {
            var t = (float) i / spans;
            var to = Vector2.Lerp(start.Throat, end.Throat, t);
            var radius = 1.25f;
            if (i < spans)
            {
                to += normal * rng.Next(-3, 4);
                if (i == chamber)
                    bend = new Vector2i((int) MathF.Round(to.X), (int) MathF.Round(to.Y));
                radius = i == chamber ? 2f : 0.95f + rng.NextSingle() * 0.5f;
            }

            var steps = Math.Max(1, (int) MathF.Ceiling(Vector2.Distance(from, to) * 2));
            for (var j = 0; j <= steps; j++)
            {
                var fraction = (float) j / steps;
                var point = Vector2.Lerp(from, to, fraction);
                var size = width + (radius - width) * fraction;
                var reach = (int) MathF.Ceiling(size);
                var center = new Vector2i((int) MathF.Round(point.X), (int) MathF.Round(point.Y));
                for (var x = -reach; x <= reach; x++)
                for (var y = -reach; y <= reach; y++)
                {
                    var tile = center + new Vector2i(x, y);
                    if (Vector2.DistanceSquared(point, tile) > size * size)
                        continue;
                    if (deck.Floors.ContainsKey(tile))
                        return false;
                    cave.Add(tile);
                }
            }
            from = to;
            width = radius;
        }
        return true;
    }
}
