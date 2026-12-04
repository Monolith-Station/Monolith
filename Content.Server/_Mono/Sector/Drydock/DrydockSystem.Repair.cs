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

    private void TickRepairs(EntityUid drydockUid, DrydockComponent drydock, StrategicOutpostComponent outpost, float frameTime)
    {
        if (drydock.RepairRatePerSecond <= 0f || drydock.StoredHulls.Count == 0)
            return;

        if (outpost.Control != SectorControl.Controlled || outpost.Owner == null)
            return;

        var outpostUid = Transform(drydockUid).GridUid ?? drydockUid;
        var partsAvail = outpost.Pools.GetValueOrDefault(StrategicResource.Parts, 0);
        var changed = false;

        foreach (var hull in drydock.StoredHulls)
        {
            if (hull.RepairProgress >= 1f)
                continue;

            var cost = hull.PartsCostFull;
            if (cost <= 0)
            {
                hull.RepairProgress = 1f;
                hull.Durability = 1f;
                hull.Expedite = false;
                changed = true;
                continue;
            }

            var rate = drydock.RepairRatePerSecond;
            var partsMult = 1f;

            if (hull.Personal)
            {
                hull.Expedite = false;
            }
            else if (hull.Expedite)
            {
                rate *= drydock.ExpediteRateMultiplier;
                partsMult = drydock.ExpeditePartsMultiplier;
            }

            hull.PartsSpent += cost * rate * partsMult * frameTime;

            var earned = (int)Math.Floor(hull.PartsSpent);
            if (earned < 1)
            {
                changed = true;
                continue;
            }

            var alreadyApplied = (int)Math.Floor(cost * hull.RepairProgress + 1e-4f);
            var remaining = cost - alreadyApplied;
            if (remaining <= 0)
            {
                hull.RepairProgress = 1f;
                hull.Durability = 1f;
                hull.PartsSpent = 0f;
                hull.Expedite = false;
                changed = true;
                continue;
            }

            int spend;
            if (hull.Personal)
            {
                spend = Math.Min(earned, remaining);
            }
            else
            {
                if (partsAvail < 1)
                    continue;

                spend = Math.Min(earned, Math.Min(partsAvail, remaining));
                partsAvail -= spend;
                outpost.Pools[StrategicResource.Parts] = partsAvail;
            }

            hull.PartsSpent -= spend;
            hull.RepairProgress = Math.Clamp(alreadyApplied + spend, 0, cost) / (float)cost;
            if (hull.RepairProgress >= 1f)
            {
                hull.RepairProgress = 1f;
                hull.Durability = 1f;
                hull.PartsSpent = 0f;
                hull.Expedite = false;
            }

            changed = true;
        }

        if (!changed)
            return;

        Dirty(drydockUid, drydock);
        Dirty(outpostUid, outpost);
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
