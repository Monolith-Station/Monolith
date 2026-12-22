using System.Numerics;
using System.Threading;
using Content.Server.NPC.Pathfinding;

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
}

internal sealed class ExpeditionRoam(Vector2 home, ExpeditionRoamSettings settings)
{
    private List<Vector2> _trail = new();
    private Vector2? _previous;
    private int _attempt;
    private bool _pending;
    private float _length;

    public bool Ready => _trail.Count > 0;

    public void Clear()
    {
        if (Ready)
            _previous = _trail[0];
        _trail.Clear();
        _length = 0;
        _attempt = 0;
    }

    public Vector2 Position(int rank, int count, float spacing)
    {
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

    public async void Select(EntityUid leader, Vector2 origin, ExpeditionPatrol patrol, PathfindingSystem paths, TimeSpan retry)
    {
        if (_pending)
            return;

        _pending = true;
        var order = patrol.Order;
        try
        {
            var result = await paths.GetRandomPath(leader, settings.LegRange, CancellationToken.None,
                settings.Nodes, paths.GetFlags(leader));
            if (order != patrol.Order)
                return;
            if (result.Result != PathResult.Path || result.Path.Count == 0)
            {
                patrol.NextCheck += retry;
                return;
            }

            var end = result.Path.Count - 1;
            var limit = Math.Max(settings.Radius * settings.Radius, Vector2.DistanceSquared(home, origin));
            for (var i = 0; i <= end; i++)
            {
                var node = result.Path[i];
                if (node.GraphUid != patrol.Grid || !node.IsValid() ||
                    Vector2.DistanceSquared(origin, node.Box.Center) > settings.LegRange * settings.LegRange ||
                    Vector2.DistanceSquared(home, node.Box.Center) > limit)
                {
                    end = i - 1;
                    break;
                }
            }

            while (end >= 0 && !result.Path[end].Data.IsFreeSpace)
                end--;
            if (end < 0 || result.Path[end].Box.Center == origin)
            {
                patrol.NextCheck += retry;
                return;
            }

            var destination = result.Path[end].Box.Center;
            var progress = settings.MinProgress * settings.MinProgress;
            if (++_attempt < settings.Attempts && (Vector2.DistanceSquared(origin, destination) < progress ||
                _previous is { } previous && Vector2.DistanceSquared(previous, destination) < progress))
                return;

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
