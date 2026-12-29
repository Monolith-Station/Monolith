using Content.Server._Mono.Expeditions;
using Content.Server.NPC.Pathfinding;
using Content.Server.Shuttles.Components;
using Content.Shared.Shuttles.Components;
using Content.Shared.Shuttles.Systems;
using Content.Shared.Humanoid;
using Content.Shared.Mind.Components;

namespace Content.Server.Salvage;

public sealed partial class SalvageSystem
{
    [Dependency] private PathfindingSystem _districtPaths = default!;

    private const int DistrictCleanupBatch = 48;
    private Queue<(EntityUid Map, bool Root)> _retiredDistricts = new();
    private List<EntityUid> _districtChildren = new();
    private int _districtCleanupOffset;

    private bool DistrictArrivalPending(EntityUid map)
    {
        var flights = AllEntityQuery<FTLComponent>();
        while (flights.MoveNext(out var ship, out var flight))
        {
            if (flight.State is not (FTLState.Starting or FTLState.Travelling or FTLState.Arriving) ||
                _districtFlights.ContainsKey(ship))
                continue;

            if (flight.TargetCoordinates.EntityId == map ||
                TryComp<TransformComponent>(flight.TargetCoordinates.EntityId, out var target) && target.MapUid == map)
                return true;
        }
        return false;
    }

    private void ExpireDistrict(EntityUid map)
    {
        var pending = ReturnDistrictShips(map) || DistrictArrivalPending(map);
        bool Ashore(TransformComponent xform) => InDistrict(xform.MapUid, map) &&
            (!pending || !HasComp<ShuttleComponent>(xform.GridUid));

        var minds = AllEntityQuery<MindContainerComponent, TransformComponent>();
        while (minds.MoveNext(out var uid, out var mind, out var xform))
        {
            if (mind.HasMind && Ashore(xform))
                QueueDel(uid);
        }

        var people = AllEntityQuery<HumanoidAppearanceComponent, TransformComponent>();
        while (people.MoveNext(out var uid, out _, out var xform))
        {
            if (Ashore(xform) && !HasComp<ExpeditionSoldierComponent>(uid))
                QueueDel(uid);
        }

        if (!pending)
            RetireDistrict(map);
    }

    private void RetireDistrict(EntityUid map)
    {
        _biome.RetireDistrictTerrain(map);
        _mapSystem.SetPaused(map, true);
        if (TryComp<DistrictStackComponent>(map, out var stack))
        {
            foreach (var floor in stack.Maps.Keys)
            {
                if (floor == map || TerminatingOrDeleted(floor))
                    continue;
                _biome.RetireDistrictTerrain(floor);
                _mapSystem.SetPaused(floor, true);
                _retiredDistricts.Enqueue((floor, false));
            }
        }
        _retiredDistricts.Enqueue((map, true));
    }

    private void ClearRetiredDistricts()
    {
        if (!_retiredDistricts.TryPeek(out var pending))
            return;

        var (map, isRoot) = pending;

        if (!TerminatingOrDeleted(map) && !EntityManager.IsQueuedForDeletion(map))
        {
            if (_districtChildren.Count == 0)
            {
                var root = Transform(map);
                _districtChildren.EnsureCapacity(root.ChildCount);
                var children = root.ChildEnumerator;
                while (children.MoveNext(out var child))
                    _districtChildren.Add(child);
            }

            var cleared = _districtPaths.ClearDistrictPaths(map);
            var stride = (_districtChildren.Count + DistrictCleanupBatch - 1) / DistrictCleanupBatch;
            if (_districtCleanupOffset < stride)
            {
                for (var i = _districtCleanupOffset; i < _districtChildren.Count; i += stride)
                {
                    var child = _districtChildren[i];
                    if (TryComp(child, out TransformComponent? xform) && xform.ParentUid == map)
                        QueueDel(child);
                }
                _districtCleanupOffset++;
            }

            if (!cleared || _districtCleanupOffset < stride)
                return;

            if (isRoot)
                QueueDel(map);
        }

        _retiredDistricts.Dequeue();
        _districtChildren.Clear();
        _districtCleanupOffset = 0;
    }
}
