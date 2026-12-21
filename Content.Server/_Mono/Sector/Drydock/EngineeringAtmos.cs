using Content.Server.Atmos.Piping.Unary.Components;
using Content.Shared.Atmos;
using Content.Shared.Atmos.Components;
using Content.Shared.Atmos.Piping.Unary.Components;
using Robust.Shared.Map.Components;
using Robust.Shared.Prototypes;

namespace Content.Server._Mono.Sector.Drydock;

public sealed partial class DrydockSystem
{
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

    private bool CaptureEngineeringPort(Entity<MapGridComponent> grid, MachineState state)
    {
        if (!TryEngineeringCanister(grid, state.Key, out var uid))
            return false;
        if (uid == null)
            return true;
        if (MetaData(uid.Value).EntityPrototype is not { } proto ||
            !proto.HasComp<GasPortableComponent>(Factory) || !proto.HasComp<GasCanisterComponent>(Factory))
            return false;

        var can = Comp<GasCanisterComponent>(uid.Value);
        TankState? tank = null;
        if (can.GasTankSlot.Item is { } item)
        {
            if (!EngineeringLive(item) || !TryComp<GasTankComponent>(item, out var held) ||
                MetaData(item).EntityPrototype is not { } tankProto ||
                !tankProto.TryComp<GasTankComponent>(out var original, Factory) || held.IsConnected ||
                held.Integrity != original.Integrity || held.OutputPressure != original.OutputPressure ||
                held.IsValveOpen != original.IsValveOpen || held.ValveOutputRate != original.ValveOutputRate ||
                !_loadingWhitelist.CheckPrototype(tankProto, can.GasTankSlot.Blacklist, can.GasTankSlot.Whitelist))
                return false;
            tank = new TankState(tankProto.ID, CaptureEngineeringGas(held.Air)!);
        }

        state.Canister = EngineeringCanisterState(proto.ID, can, tank);
        return ValidEngineeringCanister(state.Canister, can);
    }

    private static CanisterState EngineeringCanisterState(string proto, GasCanisterComponent can, TankState? tank)
        => new(proto, CaptureEngineeringGas(can.Air)!, can.ReleasePressure, can.ReleaseValve, tank);

    private static bool ValidEngineeringCanister(CanisterState state, GasCanisterComponent can)
        => TryEngineeringGas(state.Gas, out _) && TryEngineeringGas(state.Tank?.Gas, out _) &&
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
        if (!EngineeringPrototype(saved.Proto, out var proto) || !proto.HasComp<GasPortableComponent>(Factory) ||
            !proto.HasComp<GasCanisterComponent>(Factory) || !TryEngineeringGas(saved.Gas, out var gas) || gas == null)
            return false;

        var uid = current ?? SpawnAttachedTo(proto.ID, Transform(port).Coordinates);
        var xform = Transform(uid);
        if ((!xform.Anchored && !_transform.AnchorEntity(uid, xform)) || xform.ParentUid != grid.Owner ||
            !TryComp<GasCanisterComponent>(uid, out var can) ||
            !(saved.Pressure >= can.MinReleasePressure && saved.Pressure <= can.MaxReleasePressure))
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
            var item = SpawnAttachedTo(tankProto.ID, xform.Coordinates);
            Comp<GasTankComponent>(item).Air = air;
            if (!_slots.TryInsert(uid, can.GasTankSlot, item, null) || can.GasTankSlot.Item != item)
                return false;
        }

        Dirty(uid, can);
        return true;
    }
}
