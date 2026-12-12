using Content.Shared._Mono.Grid;
using Content.Shared._Mono.Sector.Components;
using Content.Shared._Mono.Sector.Datums;
using Content.Shared._Mono.Sector.Drydock;
using Content.Shared._Mono.ShipRepair.Components;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Robust.Shared.Prototypes;

namespace Content.Server._Mono.Sector.Drydock;

public sealed partial class DrydockSystem
{
    private static bool TryGetPartialModifier(
        DrydockComponent drydock,
        float progress,
        out ProtoId<GridModificationPrototype> mod)
    {
        mod = default;
        foreach (var tier in drydock.PartialLaunchTiers)
        {
            if (!(progress >= tier.MinProgress) || !(progress < tier.MaxProgress) || tier.Modifier == null)
                continue;
            mod = tier.Modifier.Value;
            return true;
        }

        return false;
    }

    private void TickHullUpkeep(EntityUid drydockUid, DrydockComponent drydock, StrategicOutpostComponent outpost)
    {
        if (drydock.StoredHulls.Count == 0)
            return;

        if (drydock is { HullUpkeepPartsPerHour: <= 0f, HullCrossRoundPartsExtra: <= 0 })
            return;

        if (drydock.NextHullUpkeep <= TimeSpan.Zero)
        {
            drydock.NextHullUpkeep = _timing.CurTime + TimeSpan.FromSeconds(Math.Max(1f, drydock.HullUpkeepIntervalSeconds));
            Dirty(drydockUid, drydock);
            return;
        }

        if (_timing.CurTime < drydock.NextHullUpkeep)
            return;

        drydock.NextHullUpkeep = _timing.CurTime + TimeSpan.FromSeconds(Math.Max(1f, drydock.HullUpkeepIntervalSeconds));

        var hours = drydock.HullUpkeepIntervalSeconds / 3600f;
        var perHull = (int)Math.Ceiling(drydock.HullUpkeepPartsPerHour * hours);
        var companyParts = 0;
        var changed = false;

        foreach (var hull in drydock.StoredHulls)
        {
            if (hull.Personal)
            {
                if (perHull > 0)
                {
                    hull.AccruedUpkeepParts += perHull;
                    changed = true;
                }

                continue;
            }

            companyParts += perHull;
        }

        var outpostUid = Transform(drydockUid).GridUid ?? drydockUid;

        if (companyParts > 0)
        {
            var avail = outpost.Pools.GetValueOrDefault(StrategicResource.Parts, 0);
            var spend = Math.Min(avail, companyParts);
            outpost.Pools[StrategicResource.Parts] = avail - spend;
            Dirty(outpostUid, outpost);
        }

        if (changed || companyParts > 0)
            Dirty(drydockUid, drydock);
    }

private void TickRepairs(
    EntityUid drydockUid,
    DrydockComponent drydock,
    StrategicOutpostComponent outpost,
    float frameTime)
{
    if (drydock.StoredHulls.Count == 0)
        return;

    if (drydock.RepairRatePerSecond <= 0f)
        return;

    var changed = false;

    foreach (var hull in drydock.StoredHulls)
    {
        if (hull.RepairProgress >= 1f)
        {
            hull.RepairProgress = 1f;
            hull.Durability = MathF.Max(hull.Durability, 1f);
            var doneFull = EffectivePartsCostFull(drydock, hull);
            if (hull.PartsSpent < doneFull)
                hull.PartsSpent = doneFull;
            continue;
        }

        if (hull.Personal && hull.Expedite)
        {
            hull.Expedite = false;
            changed = true;
        }

        var full = EffectivePartsCostFull(drydock, hull);
        if (full <= 0)
        {
            hull.RepairProgress = 1f;
            hull.Durability = 1f;
            hull.PartsSpent = 0f;
            changed = true;
            continue;
        }

        var rate = drydock.RepairRatePerSecond;
        if (hull.Expedite)
            rate *= drydock.ExpediteRateMultiplier;

        if (rate <= 0f)
            continue;

        var delta = rate * frameTime;
        if (delta <= 0f)
            continue;

        var newProgress = Math.Clamp(hull.RepairProgress + delta, 0f, 1f);
        var targetSpent = newProgress * full;
        var need = targetSpent - hull.PartsSpent;

        if (need > 0.0001f)
        {
            if (hull.Personal)
            {
                hull.PartsSpent = targetSpent;
                hull.RepairProgress = newProgress;
                hull.Durability = newProgress;
                changed = true;
            }
            else
            {
                var have = outpost.Pools.GetValueOrDefault(StrategicResource.Parts, 0);
                if (have <= 0)
                    continue;

                var take = Math.Min(need, have);
                var allowedProgress = hull.RepairProgress;
                if (need > 0.0001f)
                    allowedProgress = hull.RepairProgress + delta * (take / need);

                allowedProgress = Math.Clamp(allowedProgress, 0f, 1f);
                var allowedSpent = allowedProgress * full;

                outpost.Pools[StrategicResource.Parts] = Math.Max(0, have - (int)Math.Ceiling(take));
                hull.PartsSpent = allowedSpent;
                hull.RepairProgress = allowedProgress;
                hull.Durability = allowedProgress;
                changed = true;
            }
        }
        else
        {
            hull.RepairProgress = newProgress;
            hull.Durability = newProgress;
            if (hull.PartsSpent < targetSpent)
                hull.PartsSpent = targetSpent;
            changed = true;
        }

        if (hull.RepairProgress >= 1f)
        {
            hull.RepairProgress = 1f;
            hull.Durability = 1f;
            hull.PartsSpent = Math.Max(hull.PartsSpent, full);
            hull.Expedite = false;
            changed = true;
        }
    }

    if (changed)
    {
        Dirty(drydockUid, drydock);
        Dirty(drydockUid, outpost);
    }
}

    private float EstimateDurability(EntityUid shuttleUid)
    {
        if (!TryComp<ShipRepairDataComponent>(shuttleUid, out var data)
            || !TryComp<MapGridComponent>(shuttleUid, out var grid))
            return 1f;

        var expected = 0;
        var present = 0;

        foreach (var (chunkIdx, chunk) in data.Chunks)
        {
            for (var i = 0; i < chunk.Tiles.Length; i++)
            {
                var stored = chunk.Tiles[i];
                if (stored == Tile.Empty.TypeId)
                    continue;

                expected++;
                var relX = i % data.ChunkSize;
                var relY = i / data.ChunkSize;
                var gridIndices = new Vector2i(
                    chunkIdx.X * data.ChunkSize + relX,
                    chunkIdx.Y * data.ChunkSize + relY);

                var current = _map.GetTileRef(shuttleUid, grid, gridIndices).Tile.TypeId;
                if (current == stored)
                    present++;
            }

            foreach (var spec in chunk.Entities.Values)
            {
                expected++;
                if (spec.OriginalEntity == null)
                    continue;

                var uid = GetEntity(spec.OriginalEntity.Value);
                if (!Deleted(uid) && !Terminating(uid))
                    present++;
            }
        }

        if (expected <= 0)
            return 1f;

        return Math.Clamp(present / (float)expected, 0f, 1f);
    }
}
