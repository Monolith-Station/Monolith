using System.Linq;
using Content.Server.Atmos.Piping.Unary.Components;
using Content.Server.Power.Generator;
using Content.Shared._Crescent.Hardpoints;
using Content.Shared._FarHorizons.Power.Generation.FissionGenerator;
using Content.Shared._Mono.Sector.Drydock;
using Content.Shared.Ame.Components;
using Content.Shared.Atmos.Components;
using Content.Shared.Atmos.Piping.Unary.Components;
using Content.Shared.Chemistry.Components.SolutionManager;
using Content.Shared.Chemistry.Reagent;
using Content.Shared.Materials;
using Robust.Shared.Prototypes;

namespace Content.Server._Mono.Sector.Drydock;

public sealed partial class DrydockSystem
{
    private bool ValidStoredItem(LoadItem item, bool gun)
    {
        return item != null && EngineeringPrototype(item.Proto, out var proto) &&
               (gun ? StoredHardpoint.CanStore(proto, Factory) : IsArmSpare(proto)) && ValidArmItem(item, proto);
    }

    internal bool ValidRack(LoadingRack rack, Dictionary<string, int> counts)
    {
        var remaining = new Dictionary<string, int>(counts);
        foreach (var gun in rack.Guns)
        {
            if (!ValidStoredItem(gun, true) || !TakeGun(remaining, gun.Proto))
                return false;
        }
        return remaining.Count == 0 && rack.Ammo.All(item => ValidStoredItem(item, false));
    }

    internal bool ValidLoading(HullLoading load, List<StoredHardpoint> slots)
    {
        var keys = new HashSet<LoadKey>();
        var guns = new Dictionary<Vector2i, ArmState>();
        var ordinals = new Dictionary<LoadKey, int>();
        foreach (var arm in load.Arms)
        {
            if (arm == null || !keys.Add(arm.Key) || arm.Key.Path is not { Length: > 0 and <= 32 } ||
                string.IsNullOrWhiteSpace(arm.Key.Host) || arm.Present != (arm.Item != null) ||
                !EngineeringPrototype(arm.Key.Host, out var host))
                return false;
            var key = arm.Key;
            if (key.Kind == "spare")
            {
                var split = key.Path.LastIndexOf('/');
                if (split < 1 || arm.Item is not { } spare || !ValidStoredItem(spare, false))
                    return false;
                var holder = key with { Path = key.Path[..split] };
                var next = ordinals.GetValueOrDefault(holder);
                if (holder.Path is not ("storage" or "loose" or "ammo_loader") ||
                    holder.Path == "loose" && key.Host != spare.Proto ||
                    key.Path != FormattableString.Invariant($"{holder.Path}/{next}"))
                    return false;
                ordinals[holder] = next + 1;
                continue;
            }
            if (key.Kind != "gun" || key.Path is not ("mount" or "fixed") ||
                !guns.TryAdd(new Vector2i(key.X, key.Y), arm) ||
                (key.Path == "mount" ? !host.HasComp<HardpointComponent>(Factory) : !IsArmGun(host)))
                return false;
            if (arm.Item is not { } item)
                continue;
            if (!EngineeringPrototype(item.Proto, out var gun) || !IsArmGun(gun) || !ValidArmItem(item, gun) ||
                key.Path == "fixed" && item.Proto != key.Host)
                return false;
        }
        var visited = new HashSet<Vector2i>();
        foreach (var slot in slots)
        {
            var tile = new Vector2i(slot.X, slot.Y);
            if (!visited.Add(tile) || !guns.TryGetValue(tile, out var arm) || arm.Key.Path != "mount" ||
                arm.Key.Host != slot.Mount || arm.Item?.Proto != slot.Gun ||
                slot.Gun != null && (!EngineeringPrototype(slot.Mount, out var mount) ||
                    !mount.TryComp<HardpointComponent>(out var point, Factory) ||
                    !EngineeringPrototype(slot.Gun, out var gun) || !StoredHardpoint.Fits(point, gun, Factory)))
                return false;
        }
        foreach (var (tile, arm) in guns)
        {
            if (arm.Key.Path == "mount" && arm.Item != null && !visited.Contains(tile) && ValidStoredItem(arm.Item, true))
                return false;
        }
        foreach (var machine in load.Engineering)
        {
            if (machine == null || !keys.Add(machine.Key) || string.IsNullOrWhiteSpace(machine.Key.Host) ||
                !EngineeringPrototype(machine.Key.Host, out var host) ||
                EngineeringKind(host) != machine.Key.Kind || !ValidMachine(machine, host))
                return false;
        }
        return true;
    }

    private bool ValidMachine(MachineState machine, EntityPrototype host)
    {
        var kind = machine.Present ? machine.Key.Kind : null;
        if (machine.Key.Kind == EngineeringPort && (!int.TryParse(machine.Key.Path, out var layer) ||
                !Enum.IsDefined((AtmosPipeLayer) layer) || machine.Key.Path != FormattableString.Invariant($"{layer}")) ||
            machine.Key.Kind != EngineeringPort && machine.Key.Path != "0" ||
            kind != EngineeringReactor && (machine.Cells.Count != 0 || machine.Staged != null || machine.Gas != null) ||
            kind != EngineeringSolid && (machine.Materials.Count != 0 || machine.FractionalMaterial != 0) ||
            kind != EngineeringChemical && (machine.Reagents.Count != 0 || machine.FractionalReagents.Count != 0) ||
            kind != EngineeringAme && machine.Jar != null || kind != EngineeringPort && machine.Canister != null)
            return false;
        switch (kind)
        {
            case EngineeringReactor:
                if (!host.TryComp<NuclearReactorComponent>(out var reactor, Factory) ||
                    machine.Width != reactor.ReactorGridWidth || machine.Height != reactor.ReactorGridHeight ||
                    machine.Cells.Count != machine.Width * machine.Height || machine.Insertion is < 0 or > 2 ||
                    !TryEngineeringGas(machine.Gas, out _))
                    return false;
                var seen = new HashSet<Vector2i>();
                foreach (var cell in machine.Cells)
                {
                    if (cell == null || (uint) cell.X >= machine.Width || (uint) cell.Y >= machine.Height ||
                        !seen.Add(new Vector2i(cell.X, cell.Y)) || !ValidPart(cell.Part))
                        return false;
                }
                return ValidPart(machine.Staged);
            case EngineeringAme when machine.Jar is { } jar:
                return EngineeringPrototype(jar.Proto, out var product) && EngineeringAcceptsJar(host, product) &&
                       product.TryComp<AmeFuelContainerComponent>(out var fuel, Factory) && jar.Amount >= 0 && jar.Amount <= fuel.FuelCapacity;
            case EngineeringPort when machine.Canister is { } can:
                return EngineeringPrototype(can.Proto, out var portable) && portable.HasComp<GasPortableComponent>(Factory) &&
                       portable.TryComp<GasCanisterComponent>(out var gas, Factory) && ValidEngineeringCanister(can, gas) &&
                       (can.Tank == null || EngineeringPrototype(can.Tank.Proto, out var tank) && tank.HasComp<GasTankComponent>(Factory) &&
                           _loadingWhitelist.CheckPrototype(tank, gas.GasTankSlot.Blacklist, gas.GasTankSlot.Whitelist));
            case EngineeringSolid:
                return EngineeringFraction(machine.FractionalMaterial) && host.TryComp<MaterialStorageComponent>(out var storage, Factory) &&
                       machine.Materials.All(p => p.Value > 0 && _prototypes.HasIndex<MaterialPrototype>(p.Key) &&
                           storage.MaterialWhiteList?.Contains(p.Key) != false) &&
                       machine.Materials.Values.Sum(v => (long) v) <= (storage.StorageLimit ?? int.MaxValue);
            case EngineeringChemical:
                return host.TryComp<ChemicalFuelGeneratorAdapterComponent>(out var adapter, Factory) &&
                       host.TryComp<SolutionContainerManagerComponent>(out var solutions, Factory) &&
                       _engineeringSolutions.TryGetSolution(solutions, adapter.SolutionName, out var solution) &&
                       machine.Reagents.Values.Sum(v => (long) v) <= solution.MaxVolume.Value &&
                       machine.Reagents.All(p => p.Value > 0 && _prototypes.HasIndex<ReagentPrototype>(p.Key)) &&
                       machine.FractionalReagents.All(p => EngineeringFraction(p.Value) && EngineeringAcceptsReagent(adapter, p.Key));
            default:
                return true;
        }

        bool ValidPart(PartState? part) => part == null || EngineeringPrototype(part.Proto, out var proto) &&
            EngineeringAcceptsPart(host, proto) && proto.TryComp<ReactorPartComponent>(out var original, Factory) &&
            ApplyEngineeringPart(part, new ReactorPartComponent(original));
    }
}
