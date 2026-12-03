using System.Linq;
using Content.Shared._Mono.Sector.Components;
using Content.Shared._Mono.Sector.Datums;

namespace Content.Server._Mono.Sector.Depot;

public sealed partial class StrategicDepotSystem
{
    private void TickIo(EntityUid grid, StrategicOutpostComponent outpost)
    {
        if (outpost.Control != SectorControl.Controlled || outpost.Owner == null)
            return;

        if (outpost.IoInterval <= 0f)
            return;

        if (outpost.IoInputs.Count == 0 && outpost.IoOutputs.Count == 0 && outpost.PoolUpkeep.Count == 0)
            return;

        if (outpost.NextIoTick <= TimeSpan.Zero)
        {
            outpost.NextIoTick = _timing.CurTime + TimeSpan.FromSeconds(outpost.IoInterval);
            Dirty(grid, outpost);
            return;
        }

        if (_timing.CurTime < outpost.NextIoTick)
            return;

        outpost.NextIoTick = _timing.CurTime + TimeSpan.FromSeconds(outpost.IoInterval);

        var changed = false;

        foreach (var (res, amount) in outpost.PoolUpkeep)
        {
            if (amount <= 0)
                continue;

            var have = outpost.Pools.GetValueOrDefault(res, 0);
            if (have <= 0)
                continue;

            outpost.Pools[res] = Math.Max(0, have - amount);
            changed = true;
        }

        var canIo = true;
        foreach (var (res, amount) in outpost.IoInputs)
        {
            if (amount <= 0)
                continue;

            if (outpost.Pools.GetValueOrDefault(res, 0) < amount)
            {
                canIo = false;
                break;
            }
        }

        if (canIo && (outpost.IoInputs.Count > 0 || outpost.IoOutputs.Count > 0))
        {
            foreach (var (res, amount) in outpost.IoInputs)
            {
                if (amount <= 0)
                    continue;

                outpost.Pools[res] = outpost.Pools.GetValueOrDefault(res, 0) - amount;
            }

            foreach (var (res, amount) in outpost.IoOutputs)
            {
                if (amount <= 0)
                    continue;

                outpost.Pools[res] = outpost.Pools.GetValueOrDefault(res, 0) + amount;
            }

            changed = true;
        }

        if (changed)
            Dirty(grid, outpost);
    }

    private void TickMaterialUpkeep(EntityUid grid, StrategicMaterialStorageComponent storage, StrategicOutpostComponent outpost)
    {
        if (storage.UpkeepIntervalSeconds <= 0f)
            return;

        if (storage.NextUpkeep <= TimeSpan.Zero)
        {
            storage.NextUpkeep = _timing.CurTime + TimeSpan.FromSeconds(storage.UpkeepIntervalSeconds);
            Dirty(grid, storage);
            return;
        }

        if (_timing.CurTime < storage.NextUpkeep)
            return;

        storage.NextUpkeep = _timing.CurTime + TimeSpan.FromSeconds(storage.UpkeepIntervalSeconds);

        var n = storage.Materials.Values.Sum();

        if (n <= 0)
            return;

        var cost = storage.UpkeepBaseCash
                   + storage.UpkeepLinearPerUnit * n
                   + storage.UpkeepQuadraticPerUnit * n * n;
        var cash = Math.Clamp((int)Math.Ceiling(cost), 0, storage.UpkeepCashCap);

        if (outpost.Balance < cash)
        {
            Dirty(grid, storage);
            return;
        }

        outpost.Balance -= cash;
        Dirty(grid, outpost);
        Dirty(grid, storage);
    }

    private void TickClaim(EntityUid grid, StrategicOutpostComponent outpost)
    {
        if (outpost.ClaimStart == null)
            return;

        var elapsed = (float)(_timing.CurTime - outpost.ClaimStart.Value).TotalSeconds;
        var duration = Math.Max(0.01f, outpost.ClaimDuration);

        if (outpost.Relinquishing)
        {
            outpost.ClaimProgress = 1f - Math.Clamp(elapsed / duration, 0f, 1f);
            if (outpost.ClaimProgress <= 0f)
            {
                outpost.ClaimProgress = 0f;
                outpost.ClaimStart = null;
                outpost.Relinquishing = false;
                outpost.Owner = null;
                outpost.ClaimingCompany = null;
                outpost.Control = SectorControl.Unclaimed;
            }

            Dirty(grid, outpost);
            return;
        }

        if (outpost.ClaimingCompany == null)
            return;

        outpost.ClaimProgress = Math.Clamp(elapsed / duration, 0f, 1f);
        if (outpost.ClaimProgress >= 1f)
        {
            outpost.ClaimProgress = 1f;
            outpost.ClaimStart = null;
            outpost.Owner = outpost.ClaimingCompany;
            outpost.ClaimingCompany = null;
            outpost.Control = SectorControl.Controlled;
            outpost.Relinquishing = false;
        }

        Dirty(grid, outpost);
    }

    private void TickPassiveIncome(EntityUid grid, StrategicOutpostComponent outpost)
    {
        if (outpost.PassiveIncome <= 0 || outpost.PassiveIncomeInterval <= 0f)
            return;

        if (outpost.Control != SectorControl.Controlled || outpost.Owner == null)
            return;

        if (outpost.NextPassiveIncome <= TimeSpan.Zero)
        {
            outpost.NextPassiveIncome = _timing.CurTime + TimeSpan.FromSeconds(outpost.PassiveIncomeInterval);
            Dirty(grid, outpost);
            return;
        }

        if (_timing.CurTime < outpost.NextPassiveIncome)
            return;

        outpost.Balance += outpost.PassiveIncome;
        outpost.NextPassiveIncome = _timing.CurTime + TimeSpan.FromSeconds(outpost.PassiveIncomeInterval);
        Dirty(grid, outpost);
    }
}
