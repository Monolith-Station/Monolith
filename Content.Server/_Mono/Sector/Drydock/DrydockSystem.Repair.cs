using Content.Shared._Mono.Grid;
using Content.Shared._Mono.Sector.Components;
using Content.Shared._Mono.Sector.Datums;
using Content.Shared._Mono.Sector.Drydock;
using Content.Shared._Mono.ShipRepair;
using Content.Shared._Mono.ShipRepair.Components;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Robust.Shared.Prototypes;

namespace Content.Server._Mono.Sector.Drydock;

public sealed partial class DrydockSystem
{
    [Dependency] private SharedShipRepairSystem _repair = default!;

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
            return;
        }

        if (_timing.CurTime < drydock.NextHullUpkeep)
            return;

        drydock.NextHullUpkeep = _timing.CurTime + TimeSpan.FromSeconds(Math.Max(1f, drydock.HullUpkeepIntervalSeconds));

        var hours = drydock.HullUpkeepIntervalSeconds / 3600f;
        var perHull = (int)Math.Ceiling(drydock.HullUpkeepPartsPerHour * hours);
        var companyParts = 0;

        foreach (var hull in drydock.StoredHulls)
        {
            if (hull.Personal)
            {
                if (perHull > 0)
                    hull.AccruedUpkeepParts += perHull;

                continue;
            }

            companyParts += perHull;
        }

        var avail = outpost.Pools.GetValueOrDefault(StrategicResource.Parts, 0);
        var spend = Math.Min(avail, companyParts);
        if (spend > 0)
        {
            outpost.Pools[StrategicResource.Parts] = avail - spend;
            Dirty(drydockUid, outpost);
        }
    }

    private void TickRepairs(EntityUid drydockUid, DrydockComponent drydock, StrategicOutpostComponent outpost, float frameTime)
    {
        if (drydock.StoredHulls.Count == 0 || drydock.RepairRatePerSecond <= 0f || frameTime <= 0f)
            return;

        var parts = outpost.Pools.GetValueOrDefault(StrategicResource.Parts);
        var available = Math.Max(0, parts);
        foreach (var hull in drydock.StoredHulls)
        {
            if (hull.RepairProgress >= 1f)
                continue;

            if (hull.Personal)
                hull.Expedite = false;

            var rate = drydock.RepairRatePerSecond * (hull.Expedite ? drydock.ExpediteRateMultiplier : 1f);
            if (rate <= 0f)
                continue;

            var full = EffectivePartsCostFull(drydock, hull);
            var next = full <= 0 ? 1f : Math.Min(1f, hull.RepairProgress + rate * frameTime);
            if (hull.Personal)
                hull.PartsSpent = Math.Max(hull.PartsSpent, next * full);
            else if (full > 0)
            {
                var paid = Math.Max(hull.PartsSpent, hull.RepairProgress * full);
                var needed = Math.Max(0, (int)Math.Ceiling(next * full - paid));
                var take = Math.Min(available, needed);
                available -= take;
                hull.PartsSpent = paid + take;
                next = Math.Min(next, hull.PartsSpent / full);
            }

            if (next <= hull.RepairProgress)
                continue;

            hull.RepairProgress = next;
            hull.Durability = next;
            if (next >= 1f)
            {
                hull.Expedite = false;
                hull.PartsSpent = hull.PartsCostFull;
            }
        }

        if (available < parts)
        {
            outpost.Pools[StrategicResource.Parts] = available;
            Dirty(drydockUid, outpost);
        }
    }

    private float? EstimateDurability(EntityUid shuttleUid)
    {
        if (!TryComp<ShipRepairDataComponent>(shuttleUid, out var data)
            || !TryComp<MapGridComponent>(shuttleUid, out var grid))
            return null;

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
                if (_repair.IsInstalled(shuttleUid, spec))
                    present++;
            }
        }

        if (expected <= 0)
            return null;

        return Math.Clamp(present / (float)expected, 0f, 1f);
    }
}
