/*
 * This file is sublicensed under MIT License
 * https://github.com/space-wizards/space-station-14/blob/master/LICENSE.TXT
 */

namespace Content.Server._CE.ZCollapse;

public sealed partial class CEZCollapseSystem
{
    private void OnCoreAnchorChanged(Entity<CEGridStabilityCoreComponent> ent, ref AnchorStateChangedEvent args)
    {
        if (args.Transform.GridUid is not { } gridUid || !_stabilityQuery.TryGetComponent(gridUid, out var comp))
            return;

        if (args.Anchored)
            comp.Cores.Add(ent.Owner);
        else
            comp.Cores.Remove(ent.Owner);
        MarkDirty(gridUid);
    }

    private void OnCoreReAnchor(Entity<CEGridStabilityCoreComponent> ent, ref EntParentChangedMessage args)
    {
        if (args.OldParent is { } oldGrid && _stabilityQuery.TryGetComponent(oldGrid, out var oldComp))
        {
            oldComp.Cores.Remove(ent.Owner);
            MarkDirty(oldGrid);
        }

        if (args.Transform.Anchored && args.Transform.GridUid is { } newGrid && _stabilityQuery.TryGetComponent(newGrid, out var newComp))
        {
            newComp.Cores.Add(ent.Owner);
            MarkDirty(newGrid);
        }
    }

    private void OnSupportAnchorChanged(Entity<CEGridStabilitySupportComponent> ent, ref AnchorStateChangedEvent args)
    {
        if (args.Transform.GridUid is not { } gridUid || !_stabilityQuery.TryGetComponent(gridUid, out var comp))
            return;

        if (args.Anchored)
            comp.Supports.Add(ent.Owner);
        else
            comp.Supports.Remove(ent.Owner);
        MarkDirty(gridUid);
    }

    private void OnSupportReAnchor(Entity<CEGridStabilitySupportComponent> ent, ref EntParentChangedMessage args)
    {
        if (args.OldParent is { } oldGrid && _stabilityQuery.TryGetComponent(oldGrid, out var oldComp))
        {
            oldComp.Supports.Remove(ent.Owner);
            MarkDirty(oldGrid);
        }

        if (args.Transform.Anchored && args.Transform.GridUid is { } newGrid && _stabilityQuery.TryGetComponent(newGrid, out var newComp))
        {
            newComp.Supports.Add(ent.Owner);
            MarkDirty(newGrid);
        }
    }

    private void OnTileChanged(Entity<CEGridStabilityComponent> ent, ref TileChangedEvent args)
    {
        if (HasImplicitGroundSupport(ent.Owner, ent.Comp))
            return; // Anchoring changes still invalidate supports that connect the ground to the next level.

        foreach (var change in args.Changes)
        {
            if (change.OldTile.TypeId == change.NewTile.TypeId)
                continue;

            MarkDirty(ent.Owner);
            break;
        }
    }

    private void OnStabilityMapInit(Entity<CEGridStabilityComponent> ent, ref MapInitEvent args)
    {
        _pendingIndexScan.Add(ent.Owner);
    }

    private void OnGridSplit(Entity<CEGridStabilityComponent> ent, ref GridSplitEvent args)
    {
        _pendingIndexScan.Add(ent.Owner);

        foreach (var newGrid in args.NewGrids)
        {
            EnsureComp<CEGridStabilityComponent>(newGrid);
            _pendingIndexScan.Add(newGrid);
        }
    }
}
