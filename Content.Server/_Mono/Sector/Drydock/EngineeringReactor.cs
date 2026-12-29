using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Linq;
using Content.Server._FarHorizons.Power.Generation.FissionGenerator;
using Content.Shared._FarHorizons.Materials;
using Content.Shared._FarHorizons.Power.Generation.FissionGenerator;
using Content.Shared.Materials;
using Robust.Shared.Prototypes;

namespace Content.Server._Mono.Sector.Drydock;

public sealed partial class DrydockSystem
{
    [Dependency] private NuclearReactorSystem _engineeringReactors = default!;

    internal const string EngineeringStage = "part_slot";

    private bool EngineeringAcceptsPart(EntityPrototype host, EntityPrototype product)
    {
        return product.HasComp<ReactorPartComponent>(Factory) &&
               LoadingSlotAccepts(host, EngineeringStage, product);
    }

    private bool CaptureEngineeringPart(string id, ReactorPartComponent part, [NotNullWhen(true)] out PartState? saved)
    {
        saved = null;
        if (!EngineeringPrototype(id, out var proto) || !proto.TryComp<ReactorPartComponent>(out var original, Factory) ||
            !_prototypes.TryIndex(part.Material, out var material) || !float.IsFinite(part.Temperature) ||
            !float.IsFinite(part.MeltHealth) || !float.IsFinite(part.ConfiguredInsertionLevel) ||
            !float.IsFinite(part.NeutronCrossSection))
            return false;

        var properties = part.Properties ?? material.Properties;
        var values = new Dictionary<string, float>
        {
            [nameof(properties.Radioactivity)] = properties.Radioactivity,
            [nameof(properties.NeutronRadioactivity)] = properties.NeutronRadioactivity,
            [nameof(properties.FissileIsotopes)] = properties.FissileIsotopes,
        };
        if (part.Melted)
        {
            if (!part.IconStateCap.StartsWith(original.IconStateCap + "_melted_", StringComparison.Ordinal) ||
                part.IconStateCap[^1] is < '1' or > '4')
                return false;
            values[nameof(part.IconStateCap)] = part.IconStateCap[^1] - '0';
            values[nameof(part.ThermalCrossSection)] = part.ThermalCrossSection;
            values[nameof(part.GasThermalCrossSection)] = part.GasThermalCrossSection;
        }

        var gas = CaptureEngineeringGas(part.AirContents);
        if (!values.Values.All(float.IsFinite) || !TryEngineeringGas(gas, out _))
            return false;
        saved = new PartState(id, material.ID, part.Temperature, part.MeltHealth, part.Melted,
            part.ConfiguredInsertionLevel, part.NeutronCrossSection, values, gas);
        return true;
    }

    private bool ApplyEngineeringPart(PartState saved, ReactorPartComponent part)
    {
        var values = saved.Properties;
        if (!_prototypes.TryIndex<MaterialPrototype>(saved.Material, out var material) ||
            !float.IsFinite(saved.Temperature) || !float.IsFinite(saved.MeltHealth) ||
            !float.IsFinite(saved.Insertion) || !float.IsFinite(saved.NeutronCrossSection) ||
            !values.Values.All(float.IsFinite) || values.Count != (saved.Melted ? 6 : 3) ||
            !values.TryGetValue(nameof(MaterialProperties.Radioactivity), out var radiation) ||
            !values.TryGetValue(nameof(MaterialProperties.NeutronRadioactivity), out var neutrons) ||
            !values.TryGetValue(nameof(MaterialProperties.FissileIsotopes), out var spent) ||
            !TryEngineeringGas(saved.Gas, out var gas))
            return false;

        part.ProtoId = saved.Proto;
        part.Material = saved.Material;
        part.Properties = new MaterialProperties(part.Properties ?? material.Properties)
        {
            Radioactivity = radiation,
            NeutronRadioactivity = neutrons,
            FissileIsotopes = spent,
        };
        part.Temperature = saved.Temperature;
        part.MeltHealth = saved.MeltHealth;
        part.ConfiguredInsertionLevel = saved.Insertion;
        part.NeutronCrossSection = saved.NeutronCrossSection;
        part.AirContents = gas;
        part.Melted = saved.Melted;
        if (!saved.Melted)
            return true;
        if (!values.TryGetValue(nameof(part.IconStateCap), out var cap) || cap is < 1 or > 4 || cap != (int) cap ||
            !values.TryGetValue(nameof(part.ThermalCrossSection), out var thermal) ||
            !values.TryGetValue(nameof(part.GasThermalCrossSection), out var gasThermal))
            return false;
        part.IconStateCap += $"_melted_{(int) cap}";
        part.ThermalCrossSection = thermal;
        part.GasThermalCrossSection = gasThermal;
        part.IsControlRod = false;
        return true;
    }

    internal MachineState CapturePoiReactor(EntityUid uid, Vector2i tile)
    {
        var host = MetaData(uid).EntityPrototype ?? throw new InvalidDataException("Missing POI reactor prototype.");
        var state = new MachineState { Key = new LoadKey(EngineeringReactor, tile.X, tile.Y, host.ID, "0"), Present = true };
        if (!CaptureEngineeringReactor(uid, state, includeStaged: false))
            throw new InvalidDataException($"Couldn't save the reactor at {tile}.");
        return state;
    }

    internal bool RestorePoiReactor(EntityUid uid, MachineState state)
    {
        return state.Present && state.Key.Kind == EngineeringReactor && state.Staged == null &&
               MetaData(uid).EntityPrototype?.ID == state.Key.Host && HasComp<NuclearReactorComponent>(uid) &&
               ApplyEngineeringReactor(uid, state, restoreStaged: false);
    }

    private bool CaptureEngineeringReactor(EntityUid uid, MachineState state, bool includeStaged = true)
    {
        var reactor = Comp<NuclearReactorComponent>(uid);
        if (reactor.ApplyPrefab || !float.IsFinite(reactor.Temperature) ||
            !(reactor.ControlRodInsertion >= 0 && reactor.ControlRodInsertion <= 2) ||
            !_slots.TryGetSlot(uid, EngineeringStage, out var slot) ||
            !EngineeringPrototype(state.Key.Host, out var host))
            return false;

        state.Width = reactor.ReactorGridWidth;
        state.Height = reactor.ReactorGridHeight;
        state.Gas = CaptureEngineeringGas(reactor.AirContents);
        state.Temperature = reactor.Temperature;
        state.Insertion = reactor.ControlRodInsertion;
        state.Melted = reactor.Melted;
        if (!TryEngineeringGas(state.Gas, out _) || reactor.ComponentGrid.GetLength(0) != state.Width ||
            reactor.ComponentGrid.GetLength(1) != state.Height)
            return false;

        for (var x = 0; x < state.Width; x++)
        for (var y = 0; y < state.Height; y++)
        {
            PartState? saved = null;
            if (reactor.ComponentGrid[x, y] is { } part &&
                (!EngineeringPrototype(part.ProtoId, out var proto) || !EngineeringAcceptsPart(host, proto) ||
                 !CaptureEngineeringPart(proto.ID, part, out saved)))
                return false;
            state.Cells.Add(new CellState(x, y, saved));
        }

        if (includeStaged && slot.Item is { } item)
        {
            if (!SupplyIntact(item) || !TryComp<ReactorPartComponent>(item, out var staged) ||
                MetaData(item).EntityPrototype is not { } proto || !EngineeringAcceptsPart(host, proto) ||
                !IntactIntrinsicSolution(item, proto, out _) ||
                !CaptureEngineeringPart(proto.ID, staged, out var saved))
                return false;
            state.Staged = saved;
        }
        return true;
    }

    private bool ApplyEngineeringReactor(EntityUid uid, MachineState state, bool restoreStaged = true)
    {
        var reactor = Comp<NuclearReactorComponent>(uid);
        if (!EngineeringPrototype(state.Key.Host, out var host) ||
            !_slots.TryGetSlot(uid, EngineeringStage, out var slot) ||
            reactor.ReactorGridWidth != state.Width || reactor.ReactorGridHeight != state.Height ||
            state.Cells.Count != state.Width * state.Height || !float.IsFinite(state.Temperature) ||
            !(state.Insertion >= 0 && state.Insertion <= 2) || !TryEngineeringGas(state.Gas, out var gas))
            return false;

        var cells = new ReactorPartComponent?[state.Width, state.Height];
        var visited = new bool[state.Width, state.Height];
        foreach (var cell in state.Cells)
        {
            if ((uint) cell.X >= state.Width || (uint) cell.Y >= state.Height || visited[cell.X, cell.Y])
                return false;
            visited[cell.X, cell.Y] = true;
            if (cell.Part is not { } saved)
                continue;
            if (!EngineeringPrototype(saved.Proto, out var proto) || !EngineeringAcceptsPart(host, proto) ||
                !proto.TryComp<ReactorPartComponent>(out var original, Factory))
                return false;
            var part = new ReactorPartComponent(original);
            if (!ApplyEngineeringPart(saved, part))
                return false;
            cells[cell.X, cell.Y] = part;
        }

        reactor.ApplyPrefab = false;
        reactor.ComponentGrid = cells;
        reactor.Temperature = state.Temperature;
        reactor.ControlRodInsertion = state.Insertion;
        reactor.Melted = state.Melted;
        reactor.AirContents = gas;
        foreach (var cell in state.Cells)
            reactor.TemperatureGrid[cell.X, cell.Y] = cell.Part?.Temperature ?? 0;

        if (restoreStaged && slot.Item is { } mapped)
            Del(mapped);
        if (state.Staged is { } staged)
        {
            if (!EngineeringPrototype(staged.Proto, out var proto) || !EngineeringAcceptsPart(host, proto))
                return false;
            var item = SpawnAttachedTo(proto.ID, Transform(uid).Coordinates);
            if (!ApplyEngineeringPart(staged, Comp<ReactorPartComponent>(item)) ||
                !_slots.TryInsert(uid, slot, item, null) || slot.Item != item)
                return false;
        }

        reactor.RefreshDrydockVolume = true;
        _engineeringReactors.UpdateGridVisual((uid, reactor));
        return true;
    }
}
