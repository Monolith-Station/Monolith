using Content.Server.Atmos.Piping.Unary.Components;
using Content.Shared.Access.Components;
using Content.Shared.Atmos;
using Content.Shared.Atmos.Components;
using Content.Shared.Atmos.Piping.Unary.Components;
using Content.Shared.Lock;
using Robust.Shared.Map.Components;
using Robust.Shared.Prototypes;

namespace Content.Server._Mono.Sector.Drydock;

public sealed partial class DrydockSystem
{
    [Dependency] private LockSystem _supplyLocks = default!;

    private static GasState? CaptureEngineeringGas(GasMixture? gas)
    {
        if (gas == null)
            return null;

        var moles = new Dictionary<string, float>();
        for (var i = 0; i < Atmospherics.TotalNumberOfGases; i++)
        {
            var amount = gas.GetMoles(i);
            if (amount != 0)
                moles.Add(((Gas) i).ToString(), amount);
        }

        return new GasState(gas.Volume, gas.Temperature, moles);
    }

    private static bool TryEngineeringGas(GasState? state, out GasMixture? gas)
    {
        gas = null;
        if (state == null)
            return true;
        if (!float.IsFinite(state.Volume) || state.Volume < 0 ||
            !(state.Temperature >= Atmospherics.TCMB && state.Temperature <= Atmospherics.Tmax) ||
            state.Moles.Count > Atmospherics.TotalNumberOfGases)
            return false;

        gas = new GasMixture(state.Volume) { Temperature = state.Temperature };
        foreach (var (name, amount) in state.Moles)
        {
            if (!Enum.TryParse<Gas>(name, out var id) || (uint) id >= Atmospherics.TotalNumberOfGases ||
                id.ToString() != name || !float.IsFinite(amount) || amount <= 0)
                return false;
            gas.SetMoles(id, amount);
        }

        return float.IsFinite(gas.TotalMoles) && float.IsFinite(gas.Pressure);
    }

    private bool TryEngineeringCanister(Entity<MapGridComponent> grid, LoadKey key, out EntityUid? canister)
    {
        canister = null;
        foreach (var uid in _map.GetAnchoredEntities(grid.Owner, grid.Comp, new Vector2i(key.X, key.Y)))
        {
            if (!HasComp<GasPortableComponent>(uid) || !EngineeringLive(uid))
                continue;
            if (canister != null || !HasComp<GasCanisterComponent>(uid))
                return false;
            canister = uid;
        }

        return true;
    }

    private bool CaptureEngineeringPort(Entity<MapGridComponent> grid, MachineState state, HashSet<EntityUid> capturedRoots)
    {
        if (!TryEngineeringCanister(grid, state.Key, out var uid))
            return false;
        if (uid == null)
            return true;
        if (!CaptureSupplyCanister(uid.Value, out var saved) || !capturedRoots.Add(uid.Value))
            return false;
        state.Canister = saved;
        return true;
    }

    private bool CaptureSupplyCanister(EntityUid uid, out CanisterState saved)
    {
        saved = default!;
        if (MetaData(uid).EntityPrototype is not { } proto || !proto.HasComp<GasPortableComponent>(Factory) ||
            !TryComp<GasCanisterComponent>(uid, out var can) || !SupplyIntact(uid) ||
            !OnlySupplyChildren(uid, can.GasTankSlot.Item) ||
            TryComp<AccessReaderComponent>(uid, out var reader) && (!reader.Enabled || reader.AccessKeys.Count != 0 ||
                reader.DenyTags.Count != 0 || reader.AccessLists.Count != 0 || reader.ContainerAccessProvider != null))
            return false;
        TankState? tank = null;
        if (can.GasTankSlot.Item is { } item)
        {
            if (!SupplyIntact(item) || Transform(item).ParentUid != uid || !TryComp<GasTankComponent>(item, out var held) ||
                !TankChildren(item, held) ||
                MetaData(item).EntityPrototype is not { } tankProto ||
                !tankProto.TryComp<GasTankComponent>(out var original, Factory) || held.IsConnected ||
                held.Integrity != original.Integrity || held.OutputPressure != original.OutputPressure ||
                held.IsValveOpen != original.IsValveOpen || held.ValveOutputRate != original.ValveOutputRate ||
                !_loadingWhitelist.CheckPrototype(tankProto, can.GasTankSlot.Blacklist, can.GasTankSlot.Whitelist))
                return false;
            tank = new TankState(tankProto.ID, CaptureEngineeringGas(held.Air)!);
        }

        saved = EngineeringCanisterState(proto.ID, can, tank) with
        {
            Locked = HasComp<LockComponent>(uid) ? _supplyLocks.IsLocked(uid) : null,
        };
        return ValidStoredCanister(saved);
    }

    private bool ValidStoredCanister(CanisterState can)
    {
        return EngineeringPrototype(can.Proto, out var portable) && portable.HasComp<GasPortableComponent>(Factory) &&
               (can.Locked == null || portable.HasComp<LockComponent>(Factory)) &&
               portable.TryComp<GasCanisterComponent>(out var gas, Factory) && ValidEngineeringCanister(can, gas) &&
               (can.Tank == null || AllowedCanisterTank(can.Tank.Proto) && EngineeringPrototype(can.Tank.Proto, out var tank) &&
                   tank.HasComp<GasTankComponent>(Factory) &&
                   _loadingWhitelist.CheckPrototype(tank, gas.GasTankSlot.Blacklist, gas.GasTankSlot.Whitelist));
    }

    private static CanisterState EngineeringCanisterState(string proto, GasCanisterComponent can, TankState? tank)
        => new(proto, CaptureEngineeringGas(can.Air)!, can.ReleasePressure, can.ReleaseValve, tank);

    private static bool ValidEngineeringCanister(CanisterState state, GasCanisterComponent can)
        => state.Gas != null && state.Tank is not { Gas: null } && TryEngineeringGas(state.Gas, out _) &&
           TryEngineeringGas(state.Tank?.Gas, out _) &&
           state.Pressure >= can.MinReleasePressure && state.Pressure <= can.MaxReleasePressure;

    private bool ApplyEngineeringPort(Entity<MapGridComponent> grid, LoadKey key, EntityUid port, CanisterState? saved)
    {
        if (!TryEngineeringCanister(grid, key, out var current))
            return false;
        if (current is { } old && MetaData(old).EntityPrototype?.ID != saved?.Proto)
        {
            Del(old);
            current = null;
        }
        if (saved == null)
            return true;
        if (!ValidStoredCanister(saved))
            return false;
        var uid = current ?? SpawnAttachedTo(saved.Proto, Transform(port).Coordinates);
        var xform = Transform(uid);
        return (xform.Anchored || _transform.AnchorEntity(uid, xform)) && xform.ParentUid == grid.Owner &&
               ApplySupplyCanister(uid, saved);
    }

    private bool ApplySupplyCanister(EntityUid uid, CanisterState saved)
    {
        if (!TryComp<GasCanisterComponent>(uid, out var can) || !TryEngineeringGas(saved.Gas, out var gas) || gas == null ||
            !(saved.Pressure >= can.MinReleasePressure && saved.Pressure <= can.MaxReleasePressure))
            return false;
        if (saved.Locked is { } locked && _supplyLocks.IsLocked(uid) != locked)
        {
            if (locked)
                _supplyLocks.Lock(uid, null);
            else
                _supplyLocks.Unlock(uid, null);
        }

        if (saved.Locked is { } expected && _supplyLocks.IsLocked(uid) != expected)
            return false;
        can.Air = gas;
        can.ReleasePressure = saved.Pressure;
        can.ReleaseValve = saved.Open;
        if (can.GasTankSlot.Item is { } mapped)
            Del(mapped);
        if (saved.Tank is { } tank)
        {
            if (!EngineeringPrototype(tank.Proto, out var tankProto) || !tankProto.HasComp<GasTankComponent>(Factory) ||
                !TryEngineeringGas(tank.Gas, out var air) || air == null)
                return false;
            var item = SpawnAttachedTo(tankProto.ID, Transform(uid).Coordinates);
            Comp<GasTankComponent>(item).Air = air;
            if (!_slots.TryInsert(uid, can.GasTankSlot, item, null) || can.GasTankSlot.Item != item)
            {
                Del(item);
                return false;
            }
        }

        Dirty(uid, can);
        return true;
    }
}
