using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using Content.Server.Ame.Components;
using Content.Server.Atmos.Piping.Binary.Components;
using Content.Server.Power.Generator;
using Content.Shared._FarHorizons.Power.Generation.FissionGenerator;
using Content.Shared._Mono.ShipRepair.Components;
using Content.Shared.Atmos.Components;
using Content.Shared.Atmos.Piping.Unary.Components;
using Content.Shared.Power.Generator;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Robust.Shared.Prototypes;

namespace Content.Server._Mono.Sector.Drydock;

public sealed partial class DrydockSystem
{
    private const string EngineeringReactor = "reactor";
    private const string EngineeringAme = "ame";
    private const string EngineeringSolid = "solid";
    private const string EngineeringChemical = "chemical";
    private const string EngineeringPort = "canister";

    private bool EngineeringPrototype(string id, [NotNullWhen(true)] out EntityPrototype? proto)
        => _prototypes.TryIndex<EntityPrototype>(id, out proto) && !proto.Abstract;

    private bool EngineeringLive(EntityUid uid)
        => !TerminatingOrDeleted(uid) && !EntityManager.IsQueuedForDeletion(uid);

    private string? EngineeringKind(EntityPrototype proto)
    {
        if (proto.HasComp<NuclearReactorComponent>(Factory))
            return EngineeringReactor;
        if (proto.HasComp<AmeControllerComponent>(Factory))
            return EngineeringAme;
        if (proto.HasComp<GasPortComponent>(Factory))
            return EngineeringPort;
        if (!proto.HasComp<FuelGeneratorComponent>(Factory))
            return null;
        if (proto.HasComp<SolidFuelGeneratorAdapterComponent>(Factory))
            return EngineeringSolid;
        return proto.HasComp<ChemicalFuelGeneratorAdapterComponent>(Factory) ? EngineeringChemical : null;
    }

    private bool EngineeringIndex(Entity<MapGridComponent> grid, out Dictionary<LoadKey, EntityUid> hosts)
    {
        hosts = new();
        var ports = new HashSet<Vector2i>();
        var canisters = new HashSet<Vector2i>();
        var children = Transform(grid.Owner).ChildEnumerator;
        while (children.MoveNext(out var uid))
        {
            if (!EngineeringLive(uid))
                continue;
            var port = HasComp<GasPortComponent>(uid);
            var canister = HasComp<GasCanisterComponent>(uid);
            if (!port && !canister && !HasComp<NuclearReactorComponent>(uid) &&
                !HasComp<AmeControllerComponent>(uid) && !HasComp<FuelGeneratorComponent>(uid))
                continue;
            var transform = Transform(uid);
            if ((port || canister) && !transform.Anchored)
                continue;
            var tile = _map.LocalToTile(grid.Owner, grid.Comp, transform.Coordinates);
            if (canister)
            {
                if (!canisters.Add(tile))
                    return false;
                continue;
            }

            if (MetaData(uid).EntityPrototype is not { } proto || EngineeringKind(proto) is not { } kind)
                return false;
            var path = "0";
            if (port)
            {
                if (!ports.Add(tile))
                    return false;
                if (TryComp<AtmosPipeLayersComponent>(uid, out var layers))
                    path = ((int) layers.CurrentPipeLayer).ToString(CultureInfo.InvariantCulture);
            }
            if (!hosts.TryAdd(new LoadKey(kind, tile.X, tile.Y, proto.ID, path), uid))
                return false;
        }
        return canisters.IsSubsetOf(ports);
    }

    private bool TryCaptureEngineering(EntityUid grid, LoadingMap layout, HashSet<EntityUid> capturedRoots, out List<MachineState> machines, out string error)
    {
        machines = new();
        error = "drydock-engineering-failed";
        if (!TryComp<MapGridComponent>(grid, out var map) || !EngineeringIndex((grid, map), out var hosts))
            return false;

        var mapped = new HashSet<LoadKey>();
        if (TryComp<ShipRepairDataComponent>(grid, out var data))
        {
            var palette = new Dictionary<int, (string Kind, string Host)>();
            for (var i = 0; i < data.EntityPalette.Count; i++)
            {
                if (_prototypes.TryIndex(data.EntityPalette[i], out var proto) &&
                    EngineeringKind(proto) is { } kind)
                    palette.Add(i, (kind, proto.ID));
            }
            foreach (var chunk in data.Chunks.Values)
            foreach (var spec in chunk.Entities.Values)
            {
                if (!palette.TryGetValue(spec.ProtoIndex, out var entry))
                    continue;
                var tile = _map.LocalToTile(grid, map, new EntityCoordinates(grid, spec.LocalPosition));
                var path = entry.Kind == EngineeringPort && spec.PipeLayer is { } layer
                    ? ((int) layer).ToString(CultureInfo.InvariantCulture)
                    : "0";
                var key = new LoadKey(entry.Kind, tile.X, tile.Y, entry.Host, path);
                if (!mapped.Add(key))
                    return false;
                if (!hosts.ContainsKey(key))
                    machines.Add(new MachineState { Key = key, Present = false });
            }
        }

        foreach (var (key, uid) in hosts)
        {
            if (data != null && !mapped.Contains(key) &&
                (key.Kind is not (EngineeringSolid or EngineeringChemical) || !layout.Hosts.Contains((key.Host, key.X, key.Y))))
                return false;
            var state = new MachineState { Key = key, Present = true };
            var captured = key.Kind switch
            {
                EngineeringReactor => CaptureEngineeringReactor(uid, state),
                EngineeringAme => CaptureEngineeringJar(uid, state),
                EngineeringSolid => CaptureEngineeringSolid(uid, state),
                EngineeringChemical => CaptureEngineeringChemical(uid, state),
                EngineeringPort => CaptureEngineeringPort((grid, map), state, capturedRoots),
                _ => false,
            };
            if (!captured || key.Kind != EngineeringPort && !capturedRoots.Add(uid))
                return false;
            machines.Add(state);
        }
        error = string.Empty;
        return true;
    }

    private bool TryApplyEngineering(EntityUid grid, IReadOnlyList<MachineState> machines, out string error)
    {
        error = "drydock-engineering-failed";
        if (!TryComp<MapGridComponent>(grid, out var map) || !EngineeringIndex((grid, map), out var hosts))
            return false;
        var saved = new Dictionary<LoadKey, MachineState>();
        foreach (var machine in machines)
        {
            if (!saved.TryAdd(machine.Key, machine) || machine.Present && !hosts.ContainsKey(machine.Key))
                return false;
        }

        foreach (var (key, uid) in hosts)
        {
            if (!saved.TryGetValue(key, out var state) || !state.Present)
            {
                if (key.Kind == EngineeringPort)
                {
                    if (!ApplyEngineeringPort((grid, map), key, uid, null))
                        return false;
                }
                else
                    Del(uid);
                continue;
            }
            var applied = key.Kind switch
            {
                EngineeringReactor => ApplyEngineeringReactor(uid, state),
                EngineeringAme => ApplyEngineeringJar(uid, state.Jar),
                EngineeringSolid => ApplyEngineeringSolid(uid, state),
                EngineeringChemical => ApplyEngineeringChemical(uid, state),
                EngineeringPort => ApplyEngineeringPort((grid, map), key, uid, state.Canister),
                _ => false,
            };
            if (!applied)
                return false;
        }
        error = string.Empty;
        return true;
    }
}
