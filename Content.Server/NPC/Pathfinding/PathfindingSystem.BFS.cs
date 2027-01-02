using Robust.Shared.Random;
using Robust.Shared.Utility;

namespace Content.Server.NPC.Pathfinding;

public sealed partial class PathfindingSystem
{
    // Mono
    private PathResult UpdateBFSPath(IRobustRandom random, BFSPathRequest request)
    {
        if (request.Cancellation.IsCancellationRequested) // Mono
        {
            return PathResult.NoPath;
        }

        // TODO: Need partial planning that uses best node.
        PathPoly? currentNode = null;

        // First run
        if (!request.Started)
        {
            request.Frontier = new PriorityQueue<(float, PathPoly)>(PathPolyComparer);
            request.Started = true;
        }
        // Re-validate nodes
        else
        {
            // Theoretically this shouldn't be happening, but practically...
            if (request.Frontier.Count == 0)
            {
                return PathResult.NoPath;
            }

            (_, currentNode) = request.Frontier.Peek();

            if (!currentNode.IsValid())
            {
                return PathResult.NoPath;
            }

            // Re-validate parents too.
            if (request.CameFrom.TryGetValue(currentNode, out var parentNode) && !parentNode.IsValid())
            {
                return PathResult.NoPath;
            }
        }

        DebugTools.Assert(!request.Task.IsCompleted);
        request.Stopwatch.Restart();

        var startNode = GetPoly(request.Start);

        if (startNode == null)
        {
            return PathResult.NoPath;
        }

        // Mono Start
        if (!request.TrySeedFrontier(startNode))
            return PathResult.NoPath;

        var count = request.PreviousExpansions;
        // Mono End

        while (request.Frontier.Count > 0 && count < NodeLimit && count < request.ExpansionLimit)
        {
            // Handle whether we need to pause if we've taken too long
            if (count % 20 == 0 && count > request.PreviousExpansions && request.Stopwatch.Elapsed > PathTime) // Mono
            {
                // I had this happen once in testing but I don't think it should be possible?
                DebugTools.Assert(request.Frontier.Count > 0);
                request.PreviousExpansions = count; // Mono
                return PathResult.Continuing;
            }

            // Mono Start
            if (count == 20 && request.ExpansionLimit > request.CostSoFar.Count)
            {
                var limit = Math.Min(request.ExpansionLimit, NodeLimit);
                var capacity = limit + Math.Max(count, limit / 4);
                request.CostSoFar.EnsureCapacity(capacity);
                request.CameFrom.EnsureCapacity(capacity);
            }
            // Mono End

            count++;

            // Actual pathfinding here
            (_, currentNode) = request.Frontier.Take();

            var currentCost = request.CostSoFar[currentNode]; // Mono
            foreach (var neighbor in currentNode.Neighbors)
            {
                // Mono Start
                if (ReferenceEquals(currentNode, neighbor) || request.RequireClearance && neighbor.Data.IsFreeSpace &&
                    (neighbor.Box.Width < request.Diameter || neighbor.Box.Height < request.Diameter))
                    continue;
                // Mono End

                var tileCost = GetTileCost(request, currentNode, neighbor);

                if (tileCost.Equals(0f))
                {
                    continue;
                }

                // f = g + h
                // gScore is distance to the start node
                // hScore is distance to the end node
                // Mono Start
                var gScore = currentCost + tileCost;
                if (!TryVisit(request, currentNode, neighbor, gScore))
                    continue;
                // Mono End

                request.Frontier.Add((gScore, neighbor));
            }
        }

        if (request.CostSoFar.Count == 0)
        {
            return PathResult.NoPath;
        }

        if (request.PreferredDestination is { } goal)
        {
            currentNode = null;
            var best = float.PositiveInfinity;
            foreach (var node in request.CostSoFar.Keys)
            {
                if (node.GraphUid != goal.EntityId || !node.IsValid() || !node.Data.IsFreeSpace)
                    continue;

                // Mono Start
                if (request.MinProgress > 0 && (node.Box.Center - request.Start.Position).LengthSquared() >
                    request.ExpansionRange * request.ExpansionRange)
                    continue;
                var distance = PatrolScore(request.Start.Position, node.Box.Center, goal.Position, request.Previous, request.MinProgress);
                // Mono End
                if (distance >= best)
                    continue;
                best = distance;
                currentNode = node;
            }
            if (currentNode == null)
                return PathResult.NoPath;
        }
        else
            (currentNode, _) = random.Pick(request.CostSoFar);

        return FinishPath(request, currentNode); // Mono
    }
}
