using System.Numerics;
using System.Threading;
using Content.Server.NPC.Pathfinding;
using Robust.Shared.Map;
using Robust.Shared.Random;

namespace Content.Server._Mono.Expeditions;

[DataDefinition]
public sealed partial class ExpeditionRoamSettings
{
    [DataField(required: true)]
    public float Radius;

    [DataField(required: true)]
    public float LegRange;

    [DataField(required: true)]
    public float MinProgress;

    [DataField(required: true)]
    public int Nodes;

    [DataField(required: true)]
    public int Attempts;

    [DataField]
    public TimeSpan StairInterval;

    [DataField]
    public float StairRange;

    [DataField]
    public float StairChance;

    [DataField]
    public TimeSpan FloorVisit;

    [DataField]
    public bool TransitRamps;
}

internal sealed class ExpeditionRoam(Vector2 home, ExpeditionRoamSettings settings)
{
    private List<Vector2> _trail = new();
    private Vector2? _previous;
    private Vector2? _goal;
    private bool _indoor;
    private int _attempt;
    private bool _pending;
    private float _length;

    public EntityUid? ObjectiveFloor;
    public bool Ready => _trail.Count > 0;
    public Vector2 End => _trail[^1];
    public bool TransitRamps => settings.TransitRamps;
    public Vector2 Home => home;
    public float StairRange => settings.StairRange;
    public float StairChance => settings.StairChance;
    public ExpeditionStair? Return;
    public TimeSpan ReturnAt;
    public TimeSpan StairInterval => settings.StairInterval;
    public TimeSpan CheckStairsAt;
    public EntityUid LastRamp;
    public ExpeditionStair? Transfer;
    public TimeSpan TransferUntil;
    private Dictionary<EntityUid, ExpeditionStair> _crossings = new();

    public ExpeditionStair? Route(EntityUid from, TimeSpan now)
    {
        if (Return is { } back && back.From == from && from != ObjectiveFloor && now >= ReturnAt)
            return back;
        if (Transfer is { } stair && stair.From == from && now < TransferUntil)
            return stair;
        return _crossings.TryGetValue(from, out var link) ? link : null;
    }

    public bool Backtracks(ExpeditionStair stair) => TransitRamps && ObjectiveFloor == null &&
        _crossings.TryGetValue(stair.To, out var last) && last.To == stair.From &&
        Vector2.DistanceSquared(last.Exit, stair.Entrance) <= StairRange * StairRange;

    public void Crossed(ExpeditionStair stair, TimeSpan now)
    {
        if (TransitRamps || Return == stair)
            Return = null;
        else
        {
            Return = stair.Reverse();
            ReturnAt = now + settings.FloorVisit;
        }
        if (TransitRamps && ObjectiveFloor == null)
            home = stair.Exit;
        _previous = null;
        _goal = null;
        _crossings.Remove(stair.To);
        _crossings[stair.From] = stair;
        Transfer = null;
        LastRamp = stair.Ramp;
        CheckStairsAt = now + StairInterval;
    }

    public void Redirect(ExpeditionPatrol patrol, Vector2 objective, EntityUid floor, TimeSpan now)
    {
        if (home == objective && ObjectiveFloor == floor)
            return;

        Transfer = null;
        CheckStairsAt = default;
        if (Return != null)
            ReturnAt = now;
        patrol.Advance(now, false);
        home = objective;
        ObjectiveFloor = floor;
        _goal = null;
        _previous = null;
    }

    public bool InBounds(Vector2 point) => Vector2.DistanceSquared(home, point) <= settings.Radius * settings.Radius;

    public void Clear(bool failed)
    {
        if (failed)
            _goal = null;
        if (Ready)
            _previous = _trail[0];
        _trail.Clear();
        _length = 0;
        _attempt = 0;
    }

    public Vector2 Position(int rank, int count, float spacing)
    {
        if (rank == 0)
            return End;
        var behind = rank * Math.Min(spacing, _length / count);
        for (var i = _trail.Count - 1; i > 0; i--)
        {
            var segment = Vector2.Distance(_trail[i], _trail[i - 1]);
            if (segment > 0 && segment >= behind)
                return Vector2.Lerp(_trail[i], _trail[i - 1], behind / segment);
            behind -= segment;
        }

        return _trail[0];
    }

    private Vector2? PickShop(ExpeditionRoadsComponent? roads, Vector2 origin, IRobustRandom random, float tolerance)
    {
        if (roads == null || roads.ShopStops.Count == 0 || !random.Prob(roads.IndoorChance))
            return null;

        var start = random.Next(roads.ShopStops.Count);
        for (var i = 0; i < roads.ShopStops.Count; i++)
        {
            var shop = roads.ShopStops[(start + i) % roads.ShopStops.Count];
            var target = (Vector2) shop.Inside + new Vector2(0.5f);
            if (InBounds(target) && Vector2.DistanceSquared(origin, target) > tolerance * tolerance)
                return target;
        }
        return null;
    }

    public async void Select(EntityUid leader, Vector2 origin, ExpeditionPatrol patrol, PathfindingSystem paths,
        IRobustRandom random, TimeSpan retry, ExpeditionRoadsComponent? roads, float tolerance)
    {
        if (_pending)
            return;

        _pending = true;
        var order = patrol.Order;
        try
        {
            var progress = settings.MinProgress * settings.MinProgress;
            if (_goal == null || Vector2.DistanceSquared(origin, _goal.Value) <= (_indoor ? tolerance * tolerance : progress))
            {
                _goal = PickShop(roads, origin, random, tolerance);
                _indoor = _goal != null;
            }
            if (_goal == null)
            {
                var (sin, cos) = MathF.SinCos(random.NextFloat(0, MathF.Tau));
                var destinationOffset = new Vector2(cos, sin) * settings.Radius;
                if (Vector2.DistanceSquared(origin, home + destinationOffset) < settings.LegRange * settings.LegRange)
                    destinationOffset = -destinationOffset;
                _goal = ObjectiveFloor != null && !InBounds(origin) && _attempt > 0
                    ? origin + destinationOffset
                    : home + destinationOffset;
            }
            var goal = _goal.Value;
            var result = await paths.GetRandomPath(leader, settings.LegRange, CancellationToken.None,
                settings.Nodes, paths.GetFlags(leader), new EntityCoordinates(patrol.Grid, goal), settings.MinProgress, _previous);
            if (order != patrol.Order)
                return;
            if (result.Result != PathResult.Path || result.Path.Count == 0)
            {
                _goal = null;
                patrol.LeadIndex++;
                patrol.NextCheck += retry;
                return;
            }

            var end = result.Path.Count - 1;
            var limit = Math.Max(settings.Radius * settings.Radius, Vector2.DistanceSquared(home, origin));
            if (ObjectiveFloor != null && !InBounds(origin))
                limit = float.PositiveInfinity;
            for (var i = 0; i <= end; i++)
            {
                var node = result.Path[i];
                if (node.GraphUid != patrol.Grid || !node.IsValid() ||
                    Vector2.DistanceSquared(origin, node.Box.Center) > settings.LegRange * settings.LegRange ||
                    Vector2.DistanceSquared(home, node.Box.Center) > limit ||
                    patrol.Avoids(origin, node.Box.Center, patrol.NextCheck))
                {
                    end = i - 1;
                    break;
                }
            }

            while (end >= 0 && !result.Path[end].Data.IsFreeSpace)
                end--;
            if (end < 0 || Vector2.DistanceSquared(result.Path[end].Box.Center, origin) <= tolerance * tolerance)
            {
                _goal = null;
                if (++_attempt >= settings.Attempts)
                {
                    _attempt = 0;
                    patrol.LeadIndex++;
                    patrol.NextCheck += retry;
                }
                return;
            }

            var destination = result.Path[end].Box.Center;
            var remaining = Vector2.DistanceSquared(destination, goal);
            var reachedShop = _indoor && remaining <= tolerance * tolerance;
            if (!reachedShop && (Vector2.DistanceSquared(origin, destination) < progress ||
                _previous is { } previous && Vector2.DistanceSquared(previous, destination) < progress ||
                ObjectiveFloor == null && remaining >= Vector2.DistanceSquared(origin, goal)))
            {
                _goal = null;
                if (++_attempt < settings.Attempts)
                    return;
            }

            _trail.Add(origin);
            for (var i = 0; i <= end; i++)
            {
                var next = result.Path[i].Box.Center;
                _length += Vector2.Distance(_trail[^1], next);
                _trail.Add(next);
            }
        }
        finally
        {
            _pending = false;
        }
    }
}
