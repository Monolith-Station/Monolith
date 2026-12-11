/*
 * This file is sublicensed under MIT License
 * https://github.com/space-wizards/space-station-14/blob/master/LICENSE.TXT
 */

using System.Threading;
using System.Threading.Tasks;
using Robust.Shared.Utility;

namespace Content.Server._CE.ZCollapse;

internal sealed class StabilityJob
{
    public readonly HashSet<(EntityUid Grid, Vector2i Tile)> LiveNodes = new();
    public readonly List<(EntityUid Grid, Vector2i Tile, int Value)> CoreSeeds = new();
    public readonly Dictionary<(EntityUid, Vector2i), List<((EntityUid Grid, Vector2i Tile) Node, int Strength, int Loss)>> Bridges = new();
    public readonly HashSet<EntityUid> SupportedBaseGrids = new();

    public sealed class GridResult
    {
        public readonly Dictionary<Vector2i, int> Stability = new();
        public readonly List<Vector2i> Unsupported = new();
    }

    public Task<Dictionary<EntityUid, GridResult>> Run(CancellationToken cancellation) =>
        Task.Run(() => Calculate(cancellation), cancellation);

    private Dictionary<EntityUid, GridResult> Calculate(CancellationToken cancellation)
    {
        var stability = new Dictionary<(EntityUid, Vector2i), int>(LiveNodes.Count);
        var queue = new Queue<((EntityUid Grid, Vector2i Tile) Node, int Value)>();
        foreach (var node in LiveNodes)
        {
            cancellation.ThrowIfCancellationRequested();
            if (!SupportedBaseGrids.Contains(node.Grid))
                continue;

            stability.Add(node, CEZCollapseSystem.LowestLevelSupportValue);
            // Every live neighbor on this grid already has the same baseline support.
            if (Bridges.ContainsKey(node))
                queue.Enqueue((node, CEZCollapseSystem.LowestLevelSupportValue));
        }

        CEStabilityFloodFill.SeedCores(stability, queue, LiveNodes, CoreSeeds, cancellation);
        while (CEStabilityFloodFill.Process(queue, stability, LiveNodes, Bridges, 256) > 0)
            cancellation.ThrowIfCancellationRequested();

        var results = new Dictionary<EntityUid, GridResult>();
        foreach (var node in LiveNodes)
        {
            cancellation.ThrowIfCancellationRequested();
            var result = results.GetOrNew(node.Grid);
            if (stability.TryGetValue(node, out var strength))
                result.Stability.Add(node.Tile, strength);
            else
                result.Unsupported.Add(node.Tile);
        }

        return results;
    }
}
