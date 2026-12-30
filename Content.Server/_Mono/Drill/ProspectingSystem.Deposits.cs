using System.Numerics;
using Content.Server.Gatherable.Components;
using Content.Shared.Damage;
using Content.Shared.Mining;
using Content.Shared.Mining.Components;
using Content.Shared.Stacks;
using Robust.Shared.Prototypes;

namespace Content.Server._Mono.Drill;

public sealed partial class ProspectingSystem
{
    [Dependency] private IPrototypeManager _prototypes = default!;
    [Dependency] private IComponentFactory _factory = default!;

    private Dictionary<Vector2i, ProspectCell> _cells = new();
    private ProspectRim _rim = new();
    private Dictionary<ProtoId<OrePrototype>, (int Bundle, float Mean)> _yields = new();

    private float Sample(EntityUid asteroid, ProspectableAsteroidComponent data, ProspectSample? sample, bool assigning)
    {
        sample?.Reset();
        var total = 0f;
        var gatherables = GetEntityQuery<GatherableComponent>();
        var veins = GetEntityQuery<OreVeinComponent>();
        var children = Transform(asteroid).ChildEnumerator;
        while (children.MoveNext(out var uid))
        {
            if (!gatherables.TryComp(uid, out var rock) || rock.Gathered || EntityManager.IsQueuedForDeletion(uid) ||
                Transform(uid) is not { Anchored: true } xform)
                continue;

            veins.TryComp(uid, out var vein);
            var name = data.Identify(vein);
            sample?.Add(name);
            if (!assigning)
                continue;

            var position = xform.LocalPosition;
            var candidate = new ProspectRock(uid, position);
            _rim.Add(candidate);
            if (rock.ShipMiningHardness <= 0)
                continue;

            var mean = 0f;
            ProtoId<OrePrototype>? bonus = null;
            if (vein is { PreventSpawning: false, CurrentOre: { } id })
            {
                if (!_yields.TryGetValue(id, out var output))
                {
                    if (_prototypes.TryIndex(id, out var ore) && ore.OreEntity is { } entity &&
                        _prototypes.TryIndex(entity, out var drop) && drop.TryComp<StackComponent>(out var stack, _factory))
                        output = (stack.Count, (ore.MinOreYield + ore.MaxOreYield) * 0.5f * stack.Count);
                    _yields.Add(id, output);
                }
                mean = output.Mean;
                total += mean;
                if (output.Bundle > 0 && data.Ores.ContainsKey(id))
                    bonus = id;
            }
            if (rock.Work.Amount > 0 || HasComp<ProspectRockComponent>(uid) || vein != null && name == null ||
                TryComp<DamageableComponent>(uid, out var damage) && damage.TotalDamage > 0)
                continue;

            _cells.TryAdd(position.Floored(), new ProspectCell(candidate, bonus, mean));
        }
        return total;
    }

    private List<ProspectPocket> AssignPockets(EntityUid grid, ProspectableAsteroidComponent data,
        List<ProspectRock> face, Vector2 origin, float range, ProspectSample? sample = null)
    {
        var total = Sample(grid, data, sample, true);
        var marked = 0f;
        var pockets = new List<ProspectPocket>(data.MaxPockets);
        var exposed = new HashSet<Vector2i>();
        foreach (var rock in face)
            exposed.Add(rock.Position.Floored());

        ProspectCell? Cell(Vector2i tile)
        {
            if (!_cells.TryGetValue(tile, out var cell) || exposed.Contains(tile))
                return null;
            if (cell.Ore != null && !_rim.Enclosed(tile))
            {
                cell.Ore = null;
                _cells[tile] = cell;
            }
            return cell;
        }

        void Claim(ProspectRock rock, ProspectPocket pocket)
        {
            if (_cells.Remove(rock.Position.Floored(), out var cell))
                marked += cell.Units;
            AddComp<ProspectRockComponent>(rock.Uid).Pocket = pocket;
        }

        void TryClaim(ProspectRock support, Vector2 from)
        {
            if (!_cells.TryGetValue(support.Position.Floored(), out var entry) || entry.Rock != support ||
                ProspectPocket.Find(grid, support, from, data, Cell) is not { } pocket)
                return;

            var inward = Angle.FromWorldVec(support.Position - from).GetCardinalDir().ToIntVec();
            pocket.FindFlanks(inward, _cells);
            if (pocket.Flanks.Count <= data.LooseRocks)
                return;
            foreach (var flank in pocket.Flanks)
                _cells.Remove(flank.Position.Floored());
            pockets.Add(pocket);
            foreach (var rock in pocket.Steps)
                Claim(rock, pocket);
            foreach (var rock in pocket.Veins)
                Claim(rock, pocket);
        }

        var index = 0;
        void ClaimVisible(int limit)
        {
            while (index < face.Count && pockets.Count < limit)
            {
                var support = face[index++];
                if (Vector2.DistanceSquared(support.Position, origin) <= range * range)
                    TryClaim(support, origin);
            }
        }

        ClaimVisible(Math.Min(1, data.MaxPockets));
        _rim.Prepare();
        while (pockets.Count < data.MaxPockets && _rim.TryNext(pockets, origin, out var edge))
            TryClaim(edge.Rock, edge.Rock.Position - edge.Inward);
        _rim.Clear();
        ClaimVisible(data.MaxPockets);

        ProspectPocket.Allocate(pockets, total, marked, data.YieldMultiplier, _yields);
        _cells.Clear();
        _yields.Clear();
        return pockets;
    }
}
