using System.Globalization;
using System.Linq;
using Content.Server._NF.Power.Generator;
using Content.Server.Atmos.Piping.Unary.Components;
using Content.Server.Power.Generator;
using Content.Shared._FarHorizons.Power.Generation.FissionGenerator;
using Content.Shared._Mono.Sector.Drydock;
using Content.Shared.Ame.Components;
using Content.Shared.Atmos.Piping.Unary.Components;
using Content.Shared.Chemistry.Components.SolutionManager;
using Content.Shared.FixedPoint;
using Content.Shared.Materials;
using Robust.Shared.Prototypes;

namespace Content.Server._Mono.Sector.Drydock;

public sealed partial class DrydockSystem
{
    private static LoadKey EngineeringCellKey(LoadKey host, int x, int y)
        => host with { Path = FormattableString.Invariant($"{x},{y}") };

    private static string EngineeringTargetKind(string kind) => kind switch
    {
        EngineeringReactor => "Reactor",
        EngineeringAme => "Ame",
        EngineeringSolid => "Material",
        EngineeringChemical => "Reagent",
        EngineeringPort => "Canister",
        _ => string.Empty,
    };

    private bool TryPlanEngineeringAt(LoadPlan plan, ResolvedLoad load, LoadKey target, out string error)
    {
        error = "drydock-engineering-failed";
        if (!load.Target.Editable || load.Target.Host != target.Host || load.Target.Kind != EngineeringTargetKind(target.Kind) ||
            load.Request.TargetId != load.Target.Id || load.Request.Source != LoadSource.Purchase ||
            load.Request.StockId != null || load.StockItem != null || load.Request.Quantity <= 0 ||
            load.UnitsPerPack <= 0)
            return false;
        var key = target.Kind == EngineeringReactor ? target with { Path = "0" } : target;
        if (target.Kind == EngineeringReactor
            ? target != EngineeringCellKey(key, load.Target.X, load.Target.Y)
            : load.Target.X != target.X || load.Target.Y != target.Y)
            return false;
        MachineState? machine = null;
        foreach (var entry in plan.Hull.Engineering)
        {
            if (entry.Key != key)
                continue;
            if (machine != null)
                return false;
            machine = entry;
        }
        if (machine == null || !EngineeringLoad(machine, target, load.Product, load.Request.Quantity, true))
            return false;
        error = string.Empty;
        return true;
    }

    private bool CanLoadEngineering(MachineState machine, LoadKey target, string product)
        => EngineeringLoad(machine, target, product, 1, false);

    private bool EngineeringLoad(MachineState machine, LoadKey target, string product, int units, bool apply)
    {
        if (!machine.Present || machine.Melted || units <= 0 || !EngineeringPrototype(machine.Key.Host, out var host) ||
            EngineeringKind(host) != machine.Key.Kind || !EngineeringPrototype(product, out var item))
            return false;

        if (machine.Key.Kind == EngineeringReactor)
        {
            if (units != 1 || !host.TryComp<NuclearReactorComponent>(out var reactor, Factory) ||
                machine.Width != reactor.ReactorGridWidth || machine.Height != reactor.ReactorGridHeight ||
                !EngineeringAcceptsPart(host, item) || !item.TryComp<ReactorPartComponent>(out var part, Factory))
                return false;
            var path = target.Path.AsSpan();
            var comma = path.IndexOf(',');
            if (comma <= 0 || !int.TryParse(path[..comma], NumberStyles.None, CultureInfo.InvariantCulture, out var x) ||
                !int.TryParse(path[(comma + 1)..], NumberStyles.None, CultureInfo.InvariantCulture, out var y) ||
                x >= machine.Width || y >= machine.Height || target != EngineeringCellKey(machine.Key, x, y) ||
                machine.Cells.Count != machine.Width * machine.Height || part.Melted)
                return false;
            var index = -1;
            for (var i = 0; i < machine.Cells.Count; i++)
            {
                var cell = machine.Cells[i];
                if (cell.X != x || cell.Y != y)
                    continue;
                if (index >= 0 || cell.Part != null)
                    return false;
                index = i;
            }
            if (index < 0)
                return false;
            if (!apply)
                return true;
            if (!CaptureEngineeringPart(product, part, out var saved))
                return false;
            machine.Cells[index] = new CellState(x, y, saved);
            return true;
        }

        if (machine.Key != target)
            return false;
        switch (target.Kind)
        {
            case EngineeringAme:
                if (machine.Jar != null || units != 1 || !EngineeringAcceptsJar(host, item) ||
                    !item.TryComp<AmeFuelContainerComponent>(out var jar, Factory) || jar.FuelAmount <= 0 ||
                    jar.FuelAmount > jar.FuelCapacity)
                    return false;
                if (apply)
                    machine.Jar = new JarState(product, jar.FuelAmount);
                return true;
            case EngineeringPort:
                if (machine.Canister != null || units != 1 || !item.HasComp<GasPortableComponent>(Factory) ||
                    !item.TryComp<GasCanisterComponent>(out var can, Factory))
                    return false;
                if (!apply)
                    return true;
                var canister = EngineeringCanisterState(product, can, null);
                if (!ValidEngineeringCanister(canister, can))
                    return false;
                machine.Canister = canister;
                return true;
            case EngineeringSolid:
                return EngineeringLoadSolid(machine, host, item, units, apply);
            case EngineeringChemical:
                return EngineeringLoadChemical(machine, host, item, units, apply);
            default:
                return false;
        }
    }

    private bool EngineeringLoadSolid(MachineState machine, EntityPrototype host, EntityPrototype item, int sheets, bool apply)
    {
        if (!host.TryComp<SolidFuelGeneratorAdapterComponent>(out var adapter, Factory) ||
            !host.TryComp<MaterialStorageComponent>(out var storage, Factory) ||
            !_loadingWhitelist.CheckPrototype(item, null, storage.Whitelist) ||
            !item.HasComp<MaterialComponent>(Factory) ||
            !item.TryComp<PhysicalCompositionComponent>(out var composition, Factory) ||
            composition.MaterialComposition.Count != 1)
            return false;

        var (material, volume) = composition.MaterialComposition.First();
        if (volume <= 0 || storage.MaterialWhiteList?.Contains(material) == false ||
            storage.MaterialWhiteList?.Contains(adapter.FuelMaterial) == false ||
            material != adapter.FuelMaterial &&
            (!host.TryComp<FuelGradeAdapterComponent>(out var grade, Factory) ||
             grade.InputMaterial != material || grade.OutputMaterial != adapter.FuelMaterial))
            return false;

        var amount = (long) sheets * volume;
        if (machine.Materials.Values.Any(value => value < 0) ||
            amount > (storage.StorageLimit ?? int.MaxValue) - machine.Materials.Values.Sum(value => (long) value))
            return false;
        if (apply)
        {
            string fuel = adapter.FuelMaterial;
            machine.Materials[fuel] = machine.Materials.GetValueOrDefault(fuel) + (int) amount;
        }
        return true;
    }

    private bool EngineeringLoadChemical(MachineState machine, EntityPrototype host, EntityPrototype item, int units, bool apply)
    {
        if (!host.TryComp<ChemicalFuelGeneratorAdapterComponent>(out var adapter, Factory) ||
            !host.TryComp<SolutionContainerManagerComponent>(out var storage, Factory) ||
            !_engineeringSolutions.TryGetSolution(storage, adapter.SolutionName, out var tank) ||
            !item.TryComp<SolutionContainerManagerComponent>(out var source, Factory) ||
            source.Solutions is not { Count: 1 } || source.Solutions.Values.First().Contents is not { Count: 1 } contents ||
            contents[0].Reagent.Data is { Count: > 0 } || contents[0].Quantity <= 0 ||
            !EngineeringAcceptsReagent(adapter, contents[0].Reagent.Prototype))
            return false;

        var amount = (long) units * FixedPoint2.New(1).Value;
        if (machine.Reagents.Values.Any(value => value < 0) ||
            amount > tank.MaxVolume.Value - machine.Reagents.Values.Sum(value => (long) value))
            return false;
        if (apply)
        {
            string fuel = contents[0].Reagent.Prototype;
            machine.Reagents[fuel] = machine.Reagents.GetValueOrDefault(fuel) + (int) amount;
        }
        return true;
    }
}
