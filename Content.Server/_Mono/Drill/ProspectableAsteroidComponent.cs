using System.Numerics;
using Content.Shared.Mining;
using Content.Shared.Mining.Components;
using Robust.Shared.Prototypes;

namespace Content.Server._Mono.Drill;

[RegisterComponent]
public sealed partial class ProspectableAsteroidComponent : Component
{
    [DataField(required: true)]
    public Dictionary<ProtoId<OrePrototype>, LocId> Ores = new();

    /// <summary>Additional minerals identified on the exposed face, never used for bonuses.</summary>
    [DataField]
    public Dictionary<ProtoId<OrePrototype>, LocId> SurfaceOres = new();

    [DataField(required: true)]
    public int MaxPockets;

    /// <summary>Minimum inward depth of a vein, excluding sideways cuts.</summary>
    [DataField(required: true)]
    public byte MinDepth;

    [DataField(required: true)]
    public byte MaxDepth;

    [DataField(required: true)]
    public int MaxVeins;

    /// <summary>How many rocks can be lost from the sides of a cut before it caves in.</summary>
    [DataField(required: true)]
    public int LooseRocks;

    /// <summary>Maximum number of single-tile offsets in a cut.</summary>
    [DataField(required: true)]
    public byte MaxOffsets;

    /// <summary>Work per precision cut relative to ordinary mining.</summary>
    [DataField(required: true)]
    public int WorkMultiplier;

    /// <summary>Total yield of all clean routes relative to stripping the whole asteroid.</summary>
    [DataField(required: true)]
    public float YieldMultiplier;

    /// <summary>Null until the first survey. Spent pockets aren't replaced.</summary>
    internal List<ProspectPocket>? Pockets;

    internal bool Reserved(ProspectRock rock)
    {
        if (Pockets == null)
            return false;

        foreach (var pocket in Pockets)
        {
            if (!pocket.Spent && (Array.IndexOf(pocket.Steps, rock) >= 0 ||
                Array.IndexOf(pocket.Veins, rock) >= 0 || pocket.Flanks.Contains(rock)))
                return true;
        }
        return false;
    }

    internal LocId? Identify(OreVeinComponent? vein)
    {
        if (vein is not { PreventSpawning: false, CurrentOre: { } ore })
            return null;

        if (Ores.TryGetValue(ore, out var name) || SurfaceOres.TryGetValue(ore, out name))
            return name;
        return null;
    }
}

internal sealed class ProspectSample
{
    private int _rocks;
    private Dictionary<LocId, int> _ores = new();

    public void Reset()
    {
        _rocks = 0;
        _ores.Clear();
    }

    public void Add(LocId? ore)
    {
        _rocks++;
        if (ore is { } name)
            _ores[name] = _ores.GetValueOrDefault(name) + 1;
    }

    public float Concentration(LocId ore) => _rocks == 0 ? 0f : _ores.GetValueOrDefault(ore) / (float) _rocks;
}

[RegisterComponent, UnsavedComponent]
public sealed partial class ProspectRockComponent : Component
{
    internal ProspectPocket Pocket = default!;
    internal int RequiredWork;
}

internal record struct ProspectRock(EntityUid Uid, Vector2 Position);
internal record struct ProspectCell(ProspectRock Rock, ProtoId<OrePrototype>? Ore, float Units = 0);

internal sealed class ProspectRim
{
    internal record struct Edge(ProspectRock Rock, Vector2i Inward, float Score = 0);

    private Dictionary<(Vector2i Inward, int Line), Edge> _outer = new();
    private HashSet<Vector2i> _solid = new();
    private List<Edge> _remaining = new();
    private int _rankedAt = -1;

    public void Add(ProspectRock rock)
    {
        var tile = rock.Position.Floored();
        _solid.Add(tile);
        Consider(new Vector2i(1, 0), tile.Y);
        Consider(new Vector2i(-1, 0), tile.Y);
        Consider(new Vector2i(0, 1), tile.X);
        Consider(new Vector2i(0, -1), tile.X);

        void Consider(Vector2i inward, int line)
        {
            var key = (inward, line);
            if (!_outer.TryGetValue(key, out var edge) || Vector2.Dot(rock.Position - edge.Rock.Position, inward) < 0)
                _outer[key] = new Edge(rock, inward);
        }
    }

    public bool Enclosed(Vector2i tile)
    {
        return _solid.Contains(tile + new Vector2i(1, 0)) && _solid.Contains(tile + new Vector2i(-1, 0)) &&
               _solid.Contains(tile + new Vector2i(0, 1)) && _solid.Contains(tile + new Vector2i(0, -1));
    }

    public void Prepare()
    {
        foreach (var edge in _outer.Values)
            _remaining.Add(edge);
    }

    public bool TryNext(List<ProspectPocket> pockets, Vector2 origin, out Edge edge)
    {
        if (_remaining.Count == 0)
        {
            edge = default;
            return false;
        }

        if (_rankedAt != pockets.Count)
        {
            _rankedAt = pockets.Count;
            for (var i = 0; i < _remaining.Count; i++)
            {
                var candidate = _remaining[i];
                var position = candidate.Rock.Position;
                var score = pockets.Count == 0 ? -Vector2.DistanceSquared(position, origin) : float.MaxValue;
                foreach (var pocket in pockets)
                    score = MathF.Min(score, Vector2.DistanceSquared(position, pocket.Support.Position));
                _remaining[i] = candidate with { Score = score };
            }
            _remaining.Sort(static (a, b) => a.Score.CompareTo(b.Score));
        }

        edge = _remaining[^1];
        _remaining.RemoveAt(_remaining.Count - 1);
        return true;
    }

    public void Clear()
    {
        _outer.Clear();
        _solid.Clear();
        _remaining.Clear();
        _rankedAt = -1;
    }
}

internal sealed class ProspectPocket(EntityUid grid, ProspectRock[] steps, ProspectRock[] veins, ProtoId<OrePrototype> ore)
{
    public EntityUid Grid { get; } = grid;
    public ProspectRock[] Steps { get; } = steps;
    public ProspectRock Support => Steps[Index];
    public ProspectRock[] Veins { get; } = veins;
    public ProtoId<OrePrototype> Ore { get; } = ore;
    public List<ProspectRock> Flanks { get; } = new();
    public int BonusBundles { get; private set; }
    public byte Index { get; private set; }
    public bool NextCleared { get; private set; }
    public bool Spent { get; private set; }
    public bool Collapsed { get; private set; }
    public EntityUid? PendingCutter => _cut;
    private EntityUid? _cut;

    public static ProspectPocket? Find(EntityUid grid, ProspectRock entry, Vector2 origin,
        ProspectableAsteroidComponent data, Func<Vector2i, ProspectCell?> cellAt)
    {
        var inward = Angle.FromWorldVec(entry.Position - origin).GetCardinalDir().ToIntVec();
        var across = new Vector2i(-inward.Y, inward.X);
        var start = entry.Position.Floored();
        var path = new List<ProspectRock>(data.MaxDepth + data.MaxOffsets) { entry };
        var group = new List<ProspectRock>(data.MaxVeins);
        ProspectPocket? best = null;
        (bool Bent, int Veins, bool Aligned, int Depth, int Offsets) score = default;
        var side = (entry.Uid.Id & 1) == 0 ? across : -across;
        var preferred = data.MaxOffsets == 0 ? 0 : 1 + (entry.Uid.Id >> 1) % data.MaxOffsets;
        Search(start + inward, 1, 0, -1);
        return best;

        void Search(Vector2i tile, int depth, int offsets, int lastOffset)
        {
            var center = cellAt(tile);
            if (depth >= data.MinDepth && depth - lastOffset >= 2)
            {
                CheckVein(center, depth, offsets, true);
                CheckVein(cellAt(tile + across), depth, offsets, false);
                CheckVein(cellAt(tile - across), depth, offsets, false);
            }
            if (center == null || depth >= data.MaxDepth)
                return;

            path.Add(center.Value.Rock);
            var turnFirst = ((entry.Uid.Id >> (depth + 1)) & 1) != 0;
            if (!turnFirst)
                Search(tile + inward, depth + 1, offsets, lastOffset);
            if (offsets < data.MaxOffsets && depth - lastOffset >= 2 && depth + 1 < data.MaxDepth)
            {
                TryOffset(tile + side, depth, offsets);
                TryOffset(tile - side, depth, offsets);
            }
            if (turnFirst)
                Search(tile + inward, depth + 1, offsets, lastOffset);
            path.RemoveAt(path.Count - 1);
        }

        void TryOffset(Vector2i tile, int depth, int offsets)
        {
            if (cellAt(tile) is not { } next)
                return;
            path.Add(next.Rock);
            Search(tile + inward, depth + 1, offsets + 1, depth);
            path.RemoveAt(path.Count - 1);
        }

        void CheckVein(ProspectCell? cell, int depth, int offsets, bool aligned)
        {
            if (cell is not { Ore: { } mineral } first)
                return;

            group.Clear();
            group.Add(first.Rock);
            while (group.Count < data.MaxVeins)
            {
                var tile = group[^1].Position.Floored();
                if (!Follow(tile + inward) && !Follow(tile + across) && !Follow(tile - across))
                    break;
            }
            var candidate = (offsets > 0, group.Count, aligned, depth, -Math.Abs(offsets - preferred));
            if (best == null || candidate.CompareTo(score) > 0)
            {
                score = candidate;
                best = new ProspectPocket(grid, path.ToArray(), group.ToArray(), mineral);
            }

            bool Follow(Vector2i tile)
            {
                if (cellAt(tile) is not { } next || next.Ore != mineral || group.Contains(next.Rock))
                    return false;
                group.Add(next.Rock);
                return true;
            }
        }
    }

    public void FindFlanks(Vector2i inward, Dictionary<Vector2i, ProspectCell> cells)
    {
        var across = new Vector2i(-inward.Y, inward.X) * 2;
        foreach (var step in Steps)
        {
            var tile = step.Position.Floored();
            Add(tile + across);
            Add(tile - across);
        }

        void Add(Vector2i tile)
        {
            if (!cells.TryGetValue(tile, out var cell) || Flanks.Contains(cell.Rock) || Array.IndexOf(Veins, cell.Rock) >= 0)
                return;

            foreach (var step in Steps)
            {
                if (Vector2.DistanceSquared(step.Position, cell.Rock.Position) <= 2f)
                    return;
            }
            Flanks.Add(cell.Rock);
        }
    }

    public static void Allocate(List<ProspectPocket> pockets, float total, float marked, float multiplier,
        Dictionary<ProtoId<OrePrototype>, (int Bundle, float Mean)> yields)
    {
        var cuts = 0;
        foreach (var pocket in pockets)
            cuts += pocket.Steps.Length;

        var remaining = MathF.Max(0, total * multiplier - marked);
        foreach (var pocket in pockets)
        {
            var bundle = yields[pocket.Ore].Bundle;
            var share = remaining * pocket.Steps.Length / cuts;
            pocket.BonusBundles = (int) MathF.Round(share / bundle);
            remaining = MathF.Max(0, remaining - pocket.BonusBundles * bundle);
            cuts -= pocket.Steps.Length;
        }
    }

    public int BonusForVein(int index) => BonusBundles / Veins.Length + (index < BonusBundles % Veins.Length ? 1 : 0);

    public bool BuriedOn(List<ProspectRock> face)
    {
        if (Spent || !face.Contains(Support))
            return false;
        foreach (var vein in Veins)
        {
            if (face.Contains(vein))
                return false;
        }
        return true;
    }

    public bool Cleared(EntityUid uid)
    {
        for (var i = 0; i < Index; i++)
        {
            if (Steps[i].Uid == uid)
                return true;
        }
        return NextCleared && Steps[Index + 1].Uid == uid;
    }

    public bool StopsPiercing(EntityUid uid) =>
        !Spent && uid == Support.Uid && (NextCleared || Index + 1 == Steps.Length || TurnsAt(Index));

    private bool TurnsAt(int index) => index > 0 &&
        Steps[index + 1].Position - Steps[index].Position != Steps[index].Position - Steps[index - 1].Position;

    private bool Next(EntityUid uid) => !NextCleared && Index + 1 < Steps.Length && Steps[Index + 1].Uid == uid;

    public bool Chip(EntityUid uid, bool ship)
    {
        if (Spent || uid == Support.Uid)
            return !Spent;
        if (!ship || !Next(uid))
            Collapse();
        return false;
    }

    public bool Gather(EntityUid uid, EntityUid? cutter, bool ship = false)
    {
        if (Spent)
            return false;
        if (cutter != null && ship && Next(uid))
        {
            NextCleared = true;
            return false;
        }
        if (_cut != null || uid != Support.Uid || cutter == null)
        {
            Collapse();
            return false;
        }
        _cut = cutter;
        return true;
    }

    public bool TrySettle(out EntityUid cutter)
    {
        cutter = _cut.GetValueOrDefault();
        if (Spent || _cut == null)
            return false;

        _cut = null;
        var next = Index + (NextCleared ? 2 : 1);
        NextCleared = false;
        if (next >= Steps.Length)
            Spent = true;
        else
            Index = (byte) next;
        return true;
    }

    public void Collapse()
    {
        Collapsed = true;
        Invalidate();
    }

    public void Invalidate()
    {
        Spent = true;
        _cut = null;
    }
}
