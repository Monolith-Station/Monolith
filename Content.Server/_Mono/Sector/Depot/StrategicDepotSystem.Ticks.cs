using System.Linq;
using Content.Server._Mono.Maintenance;
using Content.Shared._Mono.Sector.Components;
using Content.Shared._Mono.Sector.Datums;

namespace Content.Server._Mono.Sector.Depot;

public sealed partial class StrategicDepotSystem
{
    private void TickIo(EntityUid grid, StrategicOutpostComponent outpost)
    {
        if (outpost.Control != SectorControl.Controlled || outpost.Owner == null)
            return;

        TickOutpostIo(grid, outpost);
        TickMachineIo(grid, outpost);
    }

    private void TickOutpostIo(EntityUid grid, StrategicOutpostComponent outpost)
    {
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

        if (TryRunIo(outpost, outpost.IoInputs, outpost.IoOutputs))
            changed = true;

        if (changed)
            Dirty(grid, outpost);
    }

    private void TickMachineIo(EntityUid grid, StrategicOutpostComponent outpost)
    {
        var query = EntityQueryEnumerator<StrategicIoMachineComponent, TransformComponent>();
        var changed = false;

        while (query.MoveNext(out var uid, out var machine, out var xform))
        {
            if (xform.GridUid != grid)
                continue;

            if (machine.Interval <= 0f)
                continue;

            if (machine.Inputs.Count == 0 && machine.Outputs.Count == 0)
                continue;

            TryComp(uid, out MachineMaintenanceComponent? maintenance);
            if (maintenance is { Due: true } || (machine.RequirePower && !_maintenance.HasPower(uid)))
            {
                machine.NextTick = TimeSpan.Zero;
                continue;
            }

            if (machine.NextTick <= TimeSpan.Zero)
            {
                machine.NextTick = _timing.CurTime + TimeSpan.FromSeconds(machine.Interval);
                Dirty(uid, machine);
                continue;
            }

            if (_timing.CurTime < machine.NextTick)
                continue;

            machine.NextTick = _timing.CurTime + TimeSpan.FromSeconds(machine.Interval);
            Dirty(uid, machine);

            if (TryRunIo(outpost, machine.Inputs, machine.Outputs))
            {
                if (maintenance is { WearOnUse: true })
                    _maintenance.RecordRuntime(uid, machine.Interval, maintenance);

                changed = true;
            }
        }

        if (changed)
            Dirty(grid, outpost);
    }

    private void UpdateMachineFeedback()
    {
        var query = EntityQueryEnumerator<StrategicIoMachineComponent, AppearanceComponent>();
        while (query.MoveNext(out var uid, out var machine, out var appearance))
        {
            var running = machine.NextTick > TimeSpan.Zero && machine.Interval > 0 &&
                          TryGetOutpostFromMachine(uid, out _, out var outpost) &&
                          outpost.Control == SectorControl.Controlled && outpost.Owner != null &&
                          HasInputs(outpost, machine.Inputs);
            _ambient.SetAmbience(uid, running);
            _appearance.SetData(uid, StrategicIoVisuals.Running, running, appearance);
        }
    }

    private static bool HasInputs(StrategicOutpostComponent outpost, Dictionary<StrategicResource, int> inputs)
    {
        foreach (var (res, amount) in inputs)
        {
            if (amount > 0 && outpost.Pools.GetValueOrDefault(res, 0) < amount)
                return false;
        }

        return true;
    }

    private static bool TryRunIo(
        StrategicOutpostComponent outpost,
        Dictionary<StrategicResource, int> inputs,
        Dictionary<StrategicResource, int> outputs)
    {
        if ((inputs.Count == 0 && outputs.Count == 0) || !HasInputs(outpost, inputs))
            return false;

        foreach (var (res, amount) in inputs)
        {
            if (amount <= 0)
                continue;

            outpost.Pools[res] = outpost.Pools.GetValueOrDefault(res, 0) - amount;
        }

        foreach (var (res, amount) in outputs)
        {
            if (amount <= 0)
                continue;

            outpost.Pools[res] = outpost.Pools.GetValueOrDefault(res, 0) + amount;
        }

        return true;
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
