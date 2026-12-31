using System.Linq; // Frontier
using Content.Server._Mono.Construction; // Mono
using Content.Server.Construction.Components;
using Content.Shared.Construction.Components;
using Content.Shared.Construction.Prototypes;
using Content.Shared.Stacks; // Mono
using Robust.Shared.Containers;
using Robust.Shared.Map.Components;
using Robust.Shared.Prototypes; // Frontier
using Robust.Shared.Utility;

namespace Content.Server.Construction;

public sealed partial class ConstructionSystem
{
    [Dependency] private IPrototypeManager _prototypeManager = default!; // Frontier
    private void InitializeMachines()
    {
        SubscribeLocalEvent<MachineComponent, ComponentInit>(OnMachineInit);
        SubscribeLocalEvent<MachineComponent, MapInitEvent>(OnMachineMapInit);
    }

    private void OnMachineInit(EntityUid uid, MachineComponent component, ComponentInit args)
    {
        component.BoardContainer = _container.EnsureContainer<Container>(uid, MachineFrameComponent.BoardContainerName);
        component.PartContainer = _container.EnsureContainer<Container>(uid, MachineFrameComponent.PartContainerName);
    }

    private void OnMachineMapInit(EntityUid uid, MachineComponent component, MapInitEvent args)
    {
        // Mono Start
        if (!HasComp<ConstructionPartsLoadedComponent>(uid))
            CreateBoardAndStockParts(uid, component);
        // Mono End
        component.RestoredParts = null; // Mono
        RefreshParts(uid, component); // Frontier: get initial upgrade values
    }

    private void CreateBoardAndStockParts(EntityUid uid, MachineComponent component)
    {
        // Entity might not be initialized yet.
        var boardContainer = _container.EnsureContainer<Container>(uid, MachineFrameComponent.BoardContainerName);
        var partContainer = _container.EnsureContainer<Container>(uid, MachineFrameComponent.PartContainerName);

        if (string.IsNullOrEmpty(component.Board))
            return;

        // We're done here, let's suppose all containers are correct just so we don't screw SaveLoadSave.
        if (boardContainer.ContainedEntities.Count > 0)
            return;

        var xform = Transform(uid);
        if (!TrySpawnInContainer(component.Board, uid, MachineFrameComponent.BoardContainerName, out var board))
        {
            throw new Exception($"Couldn't insert board with prototype {component.Board} to machine with prototype {Prototype(uid)?.ID ?? "N/A"}!");
        }

        if (!TryComp<MachineBoardComponent>(board, out var machineBoard))
        {
            throw new Exception($"Entity with prototype {component.Board} doesn't have a {nameof(MachineBoardComponent)}!");
        }

        foreach (var (stackType, amount) in machineBoard.StackRequirements)
        {
            var stack = _stackSystem.Spawn(amount, stackType, xform.Coordinates);
            if (!_container.Insert(stack, partContainer))
                throw new Exception($"Couldn't insert machine material of type {stackType} to machine with prototype {Prototype(uid)?.ID ?? "N/A"}");
        }

        foreach (var (compName, info) in machineBoard.ComponentRequirements)
        {
            for (var i = 0; i < info.Amount; i++)
            {
                if(!TrySpawnInContainer(info.DefaultPrototype, uid, MachineFrameComponent.PartContainerName, out _))
                    throw new Exception($"Couldn't insert machine component part with default prototype '{compName}' to machine with prototype {Prototype(uid)?.ID ?? "N/A"}");
            }
        }

        foreach (var (tagName, info) in machineBoard.TagRequirements)
        {
            for (var i = 0; i < info.Amount; i++)
            {
                if(!TrySpawnInContainer(info.DefaultPrototype, uid, MachineFrameComponent.PartContainerName, out _))
                    throw new Exception($"Couldn't insert machine component part with default prototype '{tagName}' to machine with prototype {Prototype(uid)?.ID ?? "N/A"}");
            }
        }

        // Frontier: keep separate lists for upgradeable parts
        foreach (var (part, amount) in machineBoard.Requirements)
        {
            // Mono - PartOverrides
            var partProto = component.PartOverrides.ContainsKey(part)
                ? component.PartOverrides[part]
                : _prototypeManager.Index<MachinePartPrototype>(part).StockPartPrototype;
            var replacements = component.RestoredParts?.GetValueOrDefault(part.Id); // Mono
            for (var i = 0; i < amount; i++)
            {
                // Mono Start
                var installed = partProto;
                if (replacements != null && i < replacements.Count &&
                    _prototypeManager.TryIndex<EntityPrototype>(replacements[i], out var proto) &&
                    !proto.Abstract && proto.TryComp<MachinePartComponent>(out var stock, Factory) &&
                    stock.PartType == part && (!proto.TryComp<StackComponent>(out var stack, Factory) || stack.Count == 1))
                    installed = proto.ID;

                var p = SpawnAttachedTo(installed, xform.Coordinates);
                // Mono End

                if (!_container.Insert(p, partContainer))
                    throw new Exception($"Couldn't insert machine part of type {part} to machine with prototype {partProto.ToString() ?? "N/A"}!");
            }
        }
        // End Frontier: keep separate lists for upgradeable parts

        // Mono
        if (component.PartOverrides.Count > 0)
            RefreshParts(uid, component);
    }
}
