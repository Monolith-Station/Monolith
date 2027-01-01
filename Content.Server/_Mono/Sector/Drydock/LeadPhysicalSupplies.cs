using System.Diagnostics.CodeAnalysis;
using System.Linq;
using Content.Server.NodeContainer.EntitySystems;
using Content.Server.NodeContainer.Nodes;
using Content.Shared._FarHorizons.Power.Generation.FissionGenerator;
using Content.Shared._Mono.Sector.Drydock;
using Content.Shared.Ame.Components;
using Content.Shared.Atmos.Piping.Unary.Components;
using Content.Shared.Chemistry.Components.SolutionManager;
using Content.Shared.FixedPoint;
using Content.Shared.Materials;
using Content.Shared.Stacks;
using Content.Shared.Weapons.Ranged.Components;
using Robust.Shared.Audio.Components;
using Robust.Shared.Map;
using Robust.Shared.Prototypes;

namespace Content.Server._Mono.Sector.Drydock;

internal sealed record PadSupply(EntityUid Uid, EntityCoordinates Position, SupplyEntry Entry, EntityUid[]? Contents = null);

public sealed partial class DrydockSystem
{
    [Dependency] private NodeContainerSystem _supplyNodes = default!;

    private bool OnlySupplyChildren(EntityUid uid, EntityUid? expected = null)
    {
        var children = Transform(uid).ChildEnumerator;
        while (children.MoveNext(out var child))
        {
            if (child == expected)
            {
                expected = null;
                continue;
            }
            if (Transform(child).ChildCount != 0 || !HasComp<AudioComponent>(child) ||
                (MetaData(child).Flags & MetaDataFlags.InContainer) != 0)
                return false;
        }
        return expected == null;
    }

    internal bool CapturePadSupply(EntityUid grid, EntityUid uid, [NotNullWhen(true)] out PadSupply? candidate)
    {
        candidate = null;
        if (!SupplyIntact(uid) || MetaData(uid).EntityPrototype is not { } proto ||
            (MetaData(uid).Flags & MetaDataFlags.InContainer) != 0 || !SupplyOffer(proto.ID, out var offer) ||
            Transform(uid) is not { Anchored: false } xform || xform.ParentUid != grid)
            return false;

        StoredSupply supply;
        EntityUid? child = null;
        switch (offer.Kind)
        {
            case "Gun":
                if (!TryReadArmItem(uid, out var ammo) || !SupplyAmmo(ammo, offer))
                    return false;
                candidate = new PadSupply(uid, xform.Coordinates, new SupplyEntry(ammo, null), PadAmmoIds(uid, ammo));
                return true;
            case "Ame":
                if (!TryComp<AmeFuelContainerComponent>(uid, out var jar) || !OnlySupplyChildren(uid) ||
                    !proto.TryComp<AmeFuelContainerComponent>(out var original, Factory) || jar.FuelCapacity != original.FuelCapacity)
                    return false;
                supply = new StoredSupply(Jar: new JarState(proto.ID, jar.FuelAmount));
                break;
            case "Reactor":
                if (!TryComp<ReactorPartComponent>(uid, out var part) || !IntactIntrinsicSolution(uid, proto, out child) ||
                    !CaptureEngineeringPart(proto.ID, part, out var saved))
                    return false;
                supply = new StoredSupply(Part: saved);
                break;
            case "Canister":
                if (!TryComp<GasCanisterComponent>(uid, out var gas) ||
                    !_supplyNodes.TryGetNode(uid, gas.PortName, out PortablePipeNode? node) ||
                    node.ReachableNodes.Count != 0 || node.NodeGroup?.Nodes.Count > 1 ||
                    !CaptureSupplyCanister(uid, out var canister))
                    return false;
                supply = new StoredSupply(Canister: canister);
                child = gas.GasTankSlot.Item;
                break;
            case "Material":
                if (!TryComp<StackComponent>(uid, out var stack) || stack.Unlimited || stack.Lingering ||
                    !proto.TryComp<StackComponent>(out var spec, Factory) || spec.StackTypeId != stack.StackTypeId ||
                    spec.MaxCountOverride != stack.MaxCountOverride || !UnchangedMaterial(uid, proto) ||
                    !IntactIntrinsicSolution(uid, proto, out child))
                    return false;
                supply = new StoredSupply(Stack: new FuelStack(proto.ID, stack.Count));
                break;
            case "Reagent":
                if (!_engineeringSolutions.TryGetSolution(uid, "tank", out var container, out var solution) ||
                    !OnlySolutionChild(uid, container.Value.Owner, "tank") || solution.Contents.Count > 1)
                    return false;
                child = container.Value.Owner;
                var reagents = new Dictionary<string, int>();
                foreach (var (reagent, amount) in solution)
                {
                    if (reagent.Data is { Count: > 0 } || amount != solution.Volume)
                        return false;
                    reagents.Add(reagent.Prototype.Id, amount.Value);
                }
                if (solution.Volume.Value != reagents.Values.Sum())
                    return false;
                supply = new StoredSupply(Solution: new FuelTank(proto.ID, solution.Temperature, reagents));
                break;
            default:
                return false;
        }
        if (!ValidSupply(supply))
            return false;
        candidate = new PadSupply(uid, xform.Coordinates, new SupplyEntry(null, supply), child is { } id ? [id] : null);
        return true;
    }

    private EntityUid[]? PadAmmoIds(EntityUid uid, LoadItem item)
    {
        if (item.Magazine == null && item.Chamber == null && item.Rounds.Count == 0)
            return null;
        var ids = new List<EntityUid>();
        if (item.Magazine != null && _slots.GetItemOrNull(uid, ArmMagazine) is { } magazine)
        {
            ids.Add(magazine);
            if (TryComp<BallisticAmmoProviderComponent>(magazine, out var loader))
                ids.AddRange(loader.Entities);
        }
        if (item.Chamber != null && _slots.GetItemOrNull(uid, ArmChamber) is { } chamber)
            ids.Add(chamber);
        if (TryComp<BallisticAmmoProviderComponent>(uid, out var provider))
            ids.AddRange(provider.Entities);
        return ids.ToArray();
    }

    private bool CleanAmmoChildren(EntityUid uid)
    {
        if (!TryComp<BallisticAmmoProviderComponent>(uid, out var provider))
            return OnlySupplyChildren(uid);
        var xform = Transform(uid);
        var extra = xform.ChildCount - provider.Entities.Count;
        if (extra > 0)
        {
            var children = xform.ChildEnumerator;
            while (children.MoveNext(out var child))
            {
                if (HasComp<AudioComponent>(child) && Transform(child).ChildCount == 0 &&
                    (MetaData(child).Flags & MetaDataFlags.InContainer) == 0)
                    extra--;
            }
        }
        return extra == 0;
    }

    private bool UnchangedMaterial(EntityUid uid, EntityPrototype proto)
    {
        return HasComp<MaterialComponent>(uid) && TryComp<PhysicalCompositionComponent>(uid, out var live) &&
               proto.TryComp<PhysicalCompositionComponent>(out var original, Factory) && original.MaterialComposition.Count == 1 &&
               live.MaterialComposition.SequenceEqual(original.MaterialComposition) && live.ChemicalComposition.Count == 0;
    }

    private bool OnlySolutionChild(EntityUid uid, EntityUid child, string name)
        => EngineeringLive(child) && OnlySupplyChildren(uid, child) && Transform(child).ChildCount == 0 &&
           TryComp<ContainedSolutionComponent>(child, out var relation) && relation.Container == uid && relation.ContainerName == name;

    private bool IntactIntrinsicSolution(EntityUid uid, EntityPrototype proto, out EntityUid? solutionId)
    {
        solutionId = null;
        if (!proto.TryComp<SolutionContainerManagerComponent>(out var definitions, Factory))
            return OnlySupplyChildren(uid);
        using var templates = _engineeringSolutions.EnumerateSolutions(definitions).GetEnumerator();
        if (!templates.MoveNext())
            return OnlySupplyChildren(uid);
        var (name, template) = templates.Current;
        if (templates.MoveNext() || !_engineeringSolutions.TryGetSolution(uid, name, out var child, out var solution) ||
            !OnlySolutionChild(uid, child.Value.Owner, name) || solution.Temperature != template.Temperature ||
            solution.CanReact != template.CanReact || solution.Contents.Count != template.Contents.Count)
            return false;
        var volume = FixedPoint2.Zero;
        foreach (var expected in template.Contents)
        {
            if (expected.Reagent.Data is { Count: > 0 } || !solution.Contents.Exists(actual =>
                    actual.Reagent.Data is not { Count: > 0 } && actual.Reagent.Prototype == expected.Reagent.Prototype &&
                    actual.Quantity == expected.Quantity))
                return false;
            volume += expected.Quantity;
        }
        solutionId = child.Value.Owner;
        return solution.Volume == volume && solution.MaxVolume == (template.MaxVolume == 0 ? volume : template.MaxVolume);
    }

    private bool RestoreSupply(EntityUid uid, SupplyEntry entry)
    {
        if (entry.Ammo is { } ammo)
            return TryRestoreArmItem(uid, ammo, Transform(uid).Coordinates);
        if (entry.Supply is not { } supply || !ValidSupply(supply))
            return false;
        if (supply.Part is { } part)
            return TryComp<ReactorPartComponent>(uid, out var reactorPart) && ApplyEngineeringPart(part, reactorPart);
        if (supply.Canister is { } canister)
            return ApplySupplyCanister(uid, canister);
        if (supply.Jar is { } saved && TryComp<AmeFuelContainerComponent>(uid, out var jar))
        {
            jar.FuelAmount = saved.Amount;
            Dirty(uid, jar);
            return true;
        }
        if (supply.Stack is { } stack)
        {
            _supplyStacks.SetCount(uid, stack.Count);
            return true;
        }
        if (supply.Solution is not { } tank || !_engineeringSolutions.TryGetSolution(uid, "tank", out var container, out var solution))
            return false;
        solution.RemoveAllSolution();
        foreach (var (id, amount) in tank.Reagents)
            solution.AddReagent(id, FixedPoint2.FromCents(amount));
        solution.Temperature = tank.Temperature;
        _engineeringSolutions.UpdateChemicals(container.Value, needsReactionsProcessing: false);
        return true;
    }

    internal bool TransferPadSupply(EntityUid grid, Dictionary<string, int> counts, LoadingRack rack, int limit,
        SupplyEntry entry, PadSupply? deposit, EntityCoordinates position, Func<EntityUid?, bool> authorized)
    {
        if (!ReferenceEquals(GetRack(counts), rack) || !ValidRack(rack, counts) || !_busyDocks.Add(grid))
            return false;
        EntityUid? pending = null;
        try
        {
            var next = rack.Draft();
            if (deposit != null)
            {
                if (rack.SupplyCount >= limit)
                    return false;
                if (entry.Ammo is { } ammo)
                    next.Ammo.Add(ammo);
                else
                    next.Supplies!.Add(entry.Supply!);
            }
            else
            {
                if (!SupplyOffer(entry.Proto, out var offer) || !EngineeringPrototype(entry.Proto, out _) ||
                    entry.Ammo != null && !SupplyAmmo(entry.Ammo, offer))
                    return false;
                if (entry.Ammo is { } ammo)
                {
                    var index = next.Ammo.FindIndex(a => ReferenceEquals(a, ammo));
                    if (index < 0)
                        return false;
                    next.Ammo.RemoveAt(index);
                }
                else
                {
                    var index = next.Supplies!.FindIndex(s => ReferenceEquals(s, entry.Supply));
                    if (index < 0)
                        return false;
                    next.Supplies!.RemoveAt(index);
                }
                pending = SpawnAttachedTo(entry.Proto, position);
                if (!RestoreSupply(pending.Value, entry))
                    return false;
            }
            if (!ValidRack(next, counts) || !authorized(pending) || !ReferenceEquals(GetRack(counts), rack) ||
                !CapturePadSupply(grid, deposit?.Uid ?? pending!.Value, out var current) ||
                current.Position != position || !SameSupply(entry, current.Entry) ||
                deposit != null && !deposit.Contents.AsSpan().SequenceEqual(current.Contents))
                return false;
            if (deposit != null)
            {
                ReleaseGunSnapshot(deposit.Uid);
                Del(deposit.Uid);
            }
            SetRack(counts, next);
            pending = null;
            return true;
        }
        finally
        {
            if (pending != null)
                Del(pending.Value);
            _busyDocks.Remove(grid);
        }
    }
}
