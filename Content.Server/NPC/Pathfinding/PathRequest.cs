using System.Numerics; // Mono
using System.Threading;
using System.Threading.Tasks;
using Content.Shared.Access; // Mono
using Content.Shared.NPC;
using Robust.Shared.Map;
using Robust.Shared.Prototypes; // Mono
using Robust.Shared.Timing;
using Robust.Shared.Utility;

namespace Content.Server.NPC.Pathfinding;

/// <summary>
/// Stores the in-progress data of a pathfinding request.
/// </summary>
public abstract class PathRequest
{
    public EntityCoordinates Start;

    // Mono Start
    internal CancellationToken Cancellation { get; }
    internal float Diameter;
    internal EntityCoordinates BlockedStep;
    internal float DetourCost;
    internal ICollection<ProtoId<AccessLevelPrototype>>? AccessTags;
    // Mono End
    public Task<PathResult> Task => Tcs.Task;
    public readonly TaskCompletionSource<PathResult> Tcs;

    public List<PathPoly> Polys = new();

    public bool Started = false;
    internal int PreviousExpansions; // Mono

    #region Pathfinding state

    public readonly Stopwatch Stopwatch = new();
    public PriorityQueue<ValueTuple<float, PathPoly>> Frontier = default!;
    public readonly Dictionary<PathPoly, float> CostSoFar = new();
    public readonly Dictionary<PathPoly, PathPoly> CameFrom = new();

    #endregion

    #region Data

    public readonly PathFlags Flags;
    public readonly int CollisionLayer;
    public readonly int CollisionMask;

    #endregion

    // Mono Start
    internal bool TrySeedFrontier(PathPoly origin)
    {
        if (PreviousExpansions > 0)
            return CostSoFar.TryGetValue(origin, out var cost) && cost == 0f;

        Frontier.Add((0f, origin));
        CostSoFar[origin] = 0f;
        return true;
    }
    // Mono End

    public PathRequest(EntityCoordinates start, PathFlags flags, int layer, int mask, CancellationToken cancelToken)
    {
        Start = start;
        Flags = flags;
        CollisionLayer = layer;
        CollisionMask = mask;
        // Mono Start
        Cancellation = cancelToken;
        Tcs = new TaskCompletionSource<PathResult>();
        // Mono End
    }
}

public sealed class AStarPathRequest : PathRequest
{
    public EntityCoordinates End;

    /// <summary>
    /// How close we need to be to the end node to be considered as arrived.
    /// </summary>
    public float Distance;

    public AStarPathRequest(
        EntityCoordinates start,
        EntityCoordinates end,
        PathFlags flags,
        float distance,
        int layer,
        int mask,
        CancellationToken cancelToken) : base(start, flags, layer, mask, cancelToken)
    {
        Distance = distance;
        End = end;
    }
}

public sealed class BFSPathRequest : PathRequest
{
    /// <summary>
    /// How far away we're allowed to expand in distance.
    /// </summary>
    public float ExpansionRange;

    /// <summary>
    /// How many nodes we're allowed to expand
    /// </summary>
    public int ExpansionLimit;

    // Mono Start
    public EntityCoordinates? PreferredDestination;
    internal float MinProgress;
    internal bool RequireClearance;
    internal Vector2? Previous;
    // Mono End

    public BFSPathRequest(
        float expansionRange,
        int expansionLimit,
        EntityCoordinates start,
        PathFlags flags,
        int layer,
        int mask,
        CancellationToken cancelToken) : base(start, flags, layer, mask, cancelToken)
        {
            ExpansionRange = expansionRange;
            ExpansionLimit = expansionLimit;
        }
}

/// <summary>
/// Stores the final result of a pathfinding request
/// </summary>
public sealed class PathResultEvent
{
    public PathResult Result;
    public readonly List<PathPoly> Path;

    public PathResultEvent(PathResult result, List<PathPoly> path)
    {
        Result = result;
        Path = path;
    }
}
