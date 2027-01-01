using System.Linq;
using Content.Server.Ame.Components;
using Content.Server.Materials;
using Content.Server.Power.Generator;
using Content.Shared.Ame.Components;
using Content.Shared.Chemistry.EntitySystems;
using Content.Shared.Chemistry.Reagent;
using Content.Shared.FixedPoint;
using Content.Shared.Materials;
using Robust.Shared.Prototypes;

namespace Content.Server._Mono.Sector.Drydock;

public sealed partial class DrydockSystem
{
    [Dependency] private GeneratorSystem _engineeringGenerators = default!;
    [Dependency] private MaterialStorageSystem _engineeringMaterials = default!;
    [Dependency] private SharedSolutionContainerSystem _engineeringSolutions = default!;

    private bool EngineeringAcceptsJar(EntityPrototype host, EntityPrototype product)
    {
        return host.TryComp<AmeControllerComponent>(out var controller, Factory) &&
               product.HasComp<AmeFuelContainerComponent>(Factory) &&
               _loadingWhitelist.CheckPrototype(product, controller.FuelSlot.Blacklist, controller.FuelSlot.Whitelist);
    }

    private bool CaptureEngineeringJar(EntityUid uid, MachineState state)
    {
        if (!_slots.TryGetSlot(uid, SharedAmeControllerComponent.FuelSlotId, out var slot))
            return false;
        if (slot.Item is not { } item)
            return true;
        if (!SupplyIntact(item) || !OnlySupplyChildren(item) || MetaData(item).EntityPrototype is not { } proto ||
            !EngineeringPrototype(state.Key.Host, out var host) || !EngineeringAcceptsJar(host, proto) ||
            !proto.TryComp<AmeFuelContainerComponent>(out var original, Factory) ||
            !TryComp<AmeFuelContainerComponent>(item, out var jar) || jar.FuelCapacity != original.FuelCapacity ||
            jar.FuelAmount < 0 || jar.FuelAmount > jar.FuelCapacity)
            return false;

        state.Jar = new JarState(proto.ID, jar.FuelAmount);
        return true;
    }

    private bool ApplyEngineeringJar(EntityUid uid, JarState? saved)
    {
        if (!_slots.TryGetSlot(uid, SharedAmeControllerComponent.FuelSlotId, out var slot))
            return false;
        if (slot.Item is { } mapped)
            Del(mapped);
        if (saved == null)
            return true;
        if (!EngineeringPrototype(saved.Proto, out var proto) ||
            !proto.TryComp<AmeFuelContainerComponent>(out var original, Factory) ||
            saved.Amount < 0 || saved.Amount > original.FuelCapacity)
            return false;

        var item = SpawnAttachedTo(proto.ID, Transform(uid).Coordinates);
        var jar = Comp<AmeFuelContainerComponent>(item);
        jar.FuelAmount = saved.Amount;
        Dirty(item, jar);
        return _slots.TryInsert(uid, slot, item, null) && slot.Item == item;
    }

    private static bool EngineeringFraction(float amount) => amount is >= 0 and < 1;

    private bool CaptureEngineeringSolid(EntityUid uid, MachineState state)
    {
        if (!TryComp<MaterialStorageComponent>(uid, out var storage))
            return false;
        foreach (var (id, amount) in storage.Storage)
        {
            if (amount < 0 || !_prototypes.HasIndex(id) || !_engineeringMaterials.IsMaterialWhitelisted((uid, storage), id))
                return false;
            if (amount != 0)
                state.Materials.Add(id, amount);
        }

        state.FractionalMaterial = Comp<SolidFuelGeneratorAdapterComponent>(uid).FractionalMaterial;
        return EngineeringFraction(state.FractionalMaterial) &&
               state.Materials.Values.Sum(amount => (long) amount) <= (storage.StorageLimit ?? int.MaxValue);
    }

    private bool ApplyEngineeringSolid(EntityUid uid, MachineState state)
    {
        if (!TryComp<MaterialStorageComponent>(uid, out var storage) ||
            !EngineeringFraction(state.FractionalMaterial) ||
            state.Materials.Values.Sum(amount => (long) amount) > (storage.StorageLimit ?? int.MaxValue))
            return false;

        foreach (var (id, amount) in storage.Storage.ToArray())
        {
            if (!_engineeringMaterials.TryChangeMaterialAmount(uid, id, -amount, storage, localOnly: true))
                return false;
        }
        foreach (var (id, amount) in state.Materials)
        {
            if (amount <= 0 || !_prototypes.HasIndex<MaterialPrototype>(id) ||
                !_engineeringMaterials.TryChangeMaterialAmount(uid, id, amount, storage, localOnly: true))
                return false;

            IReadOnlyDictionary<ProtoId<MaterialPrototype>, int> stored = storage.Storage;
            if (!stored.TryGetValue(id, out var volume) || volume != amount)
                return false;
        }

        _engineeringGenerators.RestoreDrydockFraction(Comp<SolidFuelGeneratorAdapterComponent>(uid), state.FractionalMaterial);
        return storage.Storage.Count == state.Materials.Count;
    }

    private static bool EngineeringAcceptsReagent(ChemicalFuelGeneratorAdapterComponent adapter, ProtoId<ReagentPrototype> id)
    {
        IReadOnlyDictionary<ProtoId<ReagentPrototype>, float> fuels = adapter.Reagents;
        return fuels.ContainsKey(id);
    }

    private bool CaptureEngineeringChemical(EntityUid uid, MachineState state)
    {
        var adapter = Comp<ChemicalFuelGeneratorAdapterComponent>(uid);
        if (!_engineeringSolutions.TryGetSolution(uid, adapter.SolutionName, out _, out var solution) ||
            !float.IsFinite(solution.Temperature) || solution.Volume > solution.MaxVolume)
            return false;

        state.Temperature = solution.Temperature;
        foreach (var (reagent, amount) in solution)
        {
            if (reagent.Data is { Count: > 0 } || amount.Value <= 0 || !_prototypes.HasIndex(reagent.Prototype) ||
                !state.Reagents.TryAdd(reagent.Prototype, amount.Value))
                return false;
        }
        foreach (var (id, amount) in adapter.FractionalReagents)
        {
            if (!EngineeringFraction(amount) || !EngineeringAcceptsReagent(adapter, id))
                return false;
            state.FractionalReagents.Add(id, amount);
        }

        return state.Reagents.Values.Sum(amount => (long) amount) == solution.Volume.Value;
    }

    private bool ApplyEngineeringChemical(EntityUid uid, MachineState state)
    {
        var adapter = Comp<ChemicalFuelGeneratorAdapterComponent>(uid);
        if (!_engineeringSolutions.TryGetSolution(uid, adapter.SolutionName, out var entity, out var solution) ||
            !float.IsFinite(state.Temperature) ||
            state.Reagents.Values.Sum(amount => (long) amount) > solution.MaxVolume.Value ||
            state.FractionalReagents.Any(pair => !EngineeringFraction(pair.Value) || !EngineeringAcceptsReagent(adapter, pair.Key)))
            return false;

        solution.RemoveAllSolution();
        foreach (var (id, amount) in state.Reagents)
        {
            if (amount <= 0 || !_prototypes.HasIndex<ReagentPrototype>(id))
                return false;
            solution.AddReagent(id, FixedPoint2.FromCents(amount));
        }
        solution.Temperature = state.Temperature;
        _engineeringGenerators.RestoreDrydockFractions(adapter, state.FractionalReagents);
        _engineeringSolutions.UpdateChemicals(entity.Value, needsReactionsProcessing: false);
        return true;
    }
}
