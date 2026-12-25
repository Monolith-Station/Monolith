using Content.Server._Mono.Expeditions;
using Content.Shared.Humanoid;
using Content.Shared.Mind.Components;

namespace Content.Server.Salvage;

public sealed partial class SalvageSystem
{
    private const int DistrictCleanupBatch = 48;
    private Queue<EntityUid> _retiredDistricts = new();
    private List<EntityUid> _districtChildren = new();
    private int _districtCleanupOffset;

    private void RetireDistrict(EntityUid map)
    {
        var minds = AllEntityQuery<MindContainerComponent, TransformComponent>();
        while (minds.MoveNext(out var uid, out var mind, out var xform))
        {
            if (mind.HasMind && xform.MapUid == map)
                QueueDel(uid);
        }

        var people = AllEntityQuery<HumanoidAppearanceComponent, TransformComponent>();
        while (people.MoveNext(out var uid, out _, out var xform))
        {
            if (xform.MapUid == map && !HasComp<ExpeditionSoldierComponent>(uid))
                QueueDel(uid);
        }

        _biome.RetireDistrictTerrain(map);
        _mapSystem.SetPaused(map, true);
        _retiredDistricts.Enqueue(map);
    }

    private void ClearRetiredDistricts()
    {
        if (!_retiredDistricts.TryPeek(out var map))
            return;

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

            var stride = (_districtChildren.Count + DistrictCleanupBatch - 1) / DistrictCleanupBatch;
            for (var i = _districtCleanupOffset; i < _districtChildren.Count; i += stride)
            {
                var child = _districtChildren[i];
                if (TryComp(child, out TransformComponent? xform) && xform.ParentUid == map)
                    QueueDel(child);
            }

            if (++_districtCleanupOffset < stride)
                return;

            QueueDel(map);
        }

        _retiredDistricts.Dequeue();
        _districtChildren.Clear();
        _districtCleanupOffset = 0;
    }
}
