using System.Linq;
using Content.Server.Power.Generator;
using Content.Shared._FarHorizons.Power.Generation.FissionGenerator;
using Content.Shared._Mono.Sector.Datums;
using Content.Shared._Mono.Sector.Drydock;
using Content.Shared._Mono.Sector.Persistence;
using Content.Shared.Atmos;
using Content.Shared.Chemistry.Components.SolutionManager;
using Content.Shared.Materials;
using Content.Shared.Weapons.Ranged.Components;
using Robust.Shared.Prototypes;

namespace Content.Server._Mono.Sector.Drydock;

public sealed partial class DrydockSystem
{
    private LoadItem? RemovableAmmo(LoadItem gun, out int next)
    {
        next = -1;
        var ammo = gun.Magazine;
        if (ammo == null)
        {
            if (gun.Infinite || !EngineeringPrototype(gun.Proto, out var host) ||
                !host.TryComp<BallisticAmmoProviderComponent>(out var provider, Factory) || !provider.Cycleable)
                return null;
            if (gun.Rounds.Count != 0)
            {
                next = provider.FireInLoadOrder ? 0 : gun.Rounds.Count - 1;
                ammo = gun.Rounds[next] with { Count = 1 };
            }
            else
            {
                if (gun.VirtualCount <= 0 || gun.VirtualProto is not { } id || !EngineeringPrototype(id, out var cartridge) ||
                    !cartridge.TryComp<CartridgeAmmoComponent>(out var round, Factory) || round.Spent)
                    return null;
                ammo = new LoadItem { Proto = id, Count = 1, Rounds = new() };
            }
        }
        return SupplyOffer(ammo.Proto, out var offer) && offer.Targets.Contains(gun.Proto) &&
               SupplyAmmo(ammo, offer) && CanLoadAmmo(gun.Proto, ammo) ? ammo : null;
    }

    private bool UnloadAmmo(LoadPlan plan, LoadKey key)
    {
        var index = plan.Hull.Arms.FindIndex(a => a.Key == key);
        if (key.Kind != "gun" || index < 0 || plan.Hull.Arms[index] is not { Present: true, Item: { } gun } arm ||
            RemovableAmmo(gun, out var next) is not { } removed)
            return false;
        if (gun.Magazine != null)
            gun = gun with { Magazine = null };
        else if (next < 0)
            gun = gun with { VirtualCount = gun.VirtualCount - 1 };
        else
        {
            var rounds = new List<LoadItem>(gun.Rounds);
            var run = rounds[next];
            if (run.Count == 1)
                rounds.RemoveAt(next);
            else
                rounds[next] = run with { Count = run.Count - 1 };
            gun = gun with { Rounds = rounds };
        }
        plan.Hull.Arms[index] = arm with { Item = gun };
        plan.Rack.Ammo.Add(removed);
        return true;
    }

    private bool CanRefitReactor(EntityUid terminal, LoadingContext context) =>
        context.Outpost is { Control: SectorControl.Controlled, ClaimStart: null, Owner: { } owner } &&
        owner.Id == context.ActorCompany &&
        TryComp<PersistentPoiComponent>(Transform(terminal).GridUid, out var poi) && poi.ReadyToSave;

    private static bool ReactorCleared(MachineState machine) =>
        machine.Staged == null && machine.Cells.All(cell => cell.Part == null);

    private bool PlanReactorRefit(LoadPlan plan, LoadKey key)
    {
        if (key is not { Kind: EngineeringReactor, Path: "refit" } ||
            !EngineeringPrototype(key.Host, out var host) || !host.TryComp<NuclearReactorComponent>(out var reactor, Factory))
            return false;

        var hostKey = key with { Path = "0" };
        var index = plan.Hull.Engineering.FindIndex(machine => machine.Key == hostKey);
        if (index < 0 || plan.Hull.Engineering[index] is not { Present: true, Melted: true } original || !ReactorCleared(original))
            return false;

        var machine = original.CopyForPlanning();
        machine.Melted = false;
        machine.Gas = null;
        machine.Temperature = Atmospherics.T20C;
        machine.Insertion = reactor.ControlRodInsertion;
        plan.Hull.Engineering[index] = machine;
        return true;
    }

    private bool UnloadMachine(LoadPlan plan, LoadKey key, LoadTarget target, int limit, bool canRefit, out string error)
    {
        error = "drydock-supply-unsupported";
        var hostKey = key.Kind == EngineeringReactor ? key with { Path = "0" } : key;
        var index = plan.Hull.Engineering.FindIndex(m => m.Key == hostKey);
        if (index < 0 || !EngineeringPrototype(key.Host, out var host) || plan.Hull.Engineering[index] is not { Present: true } original)
            return false;
        var machine = original.CopyForPlanning();
        plan.Hull.Engineering[index] = machine;
        StoredSupply item;
        switch (key.Kind)
        {
            case EngineeringAme when machine.Jar != null:
                item = new StoredSupply(Jar: machine.Jar);
                machine.Jar = null;
                break;
            case EngineeringPort when machine.Canister != null:
                item = new StoredSupply(Canister: machine.Canister);
                machine.Canister = null;
                break;
            case EngineeringReactor:
                PartState part;
                if (key.Path == "stage" && machine.Staged is { } staged)
                {
                    part = staged;
                    machine.Staged = null;
                }
                else
                {
                    var cell = machine.Cells.FindIndex(c => c.X == target.X && c.Y == target.Y);
                    if (cell < 0 || key != EngineeringCellKey(hostKey, target.X, target.Y) || machine.Cells[cell].Part is not { } installed)
                        return false;
                    part = installed;
                    machine.Cells[cell] = machine.Cells[cell] with { Part = null };
                }
                if ((machine.Melted || part.Melted) && !canRefit || target.Discard != part.Melted)
                    return false;
                if (part.Melted)
                    return true;
                item = new StoredSupply(Part: part);
                break;
            case EngineeringSolid:
                return UnloadSolid(plan.Rack, machine, host, limit, out error);
            case EngineeringChemical:
                return UnloadLiquid(plan.Rack, machine, host, out error);
            default:
                return false;
        }
        if (!ValidSupply(item))
            return false;
        plan.Rack.Supplies!.Add(item);
        return true;
    }

    private bool UnloadSolid(LoadingRack rack, MachineState machine, EntityPrototype host, int limit, out string error)
    {
        error = "drydock-supply-partial";
        if (!host.TryComp<SolidFuelGeneratorAdapterComponent>(out var solid, Factory) || machine.FractionalMaterial != 0 ||
            machine.Materials.Count != 1 || !machine.Materials.TryGetValue(solid.FuelMaterial.Id, out var amount) || amount <= 0 ||
            !_prototypes.TryIndex(solid.FuelMaterial, out var material) || material.StackEntity is not { } stack ||
            !SupplyOffer(stack.Id, out var offer) || !offer.Targets.Contains(host.ID))
            return false;
        var volume = _engineeringMaterials.GetSheetVolume(material);
        var max = _supplyStacks.GetMaxCount(stack.Id);
        if (volume <= 0 || amount % volume != 0 || max <= 0)
            return false;
        var remaining = amount / volume;
        if ((long) remaining > (long) (limit - rack.SupplyCount) * max)
        {
            error = "drydock-supply-full";
            return false;
        }
        while (remaining > 0)
        {
            var count = Math.Min(remaining, max);
            rack.Supplies!.Add(new StoredSupply(Stack: new FuelStack(stack.Id, count)));
            remaining -= count;
        }
        machine.Materials.Clear();
        return true;
    }

    private bool UnloadLiquid(LoadingRack rack, MachineState machine, EntityPrototype host, out string error)
    {
        error = "drydock-supply-partial";
        if (machine.FractionalReagents.Values.Any(x => x != 0) || machine.Reagents.Count != 1 ||
            !host.TryComp<ChemicalFuelGeneratorAdapterComponent>(out var adapter, Factory) ||
            !EngineeringAcceptsReagent(adapter, machine.Reagents.First().Key))
            return false;
        error = "drydock-supply-tank";
        var supplies = rack.Supplies!;
        for (var i = 0; i < supplies.Count; i++)
        {
            if (supplies[i].Solution is not { } tank || !SupplyOffer(tank.Proto, out var offer) ||
                !offer.Targets.Contains(host.ID) || !EngineeringPrototype(tank.Proto, out var proto))
                continue;
            var (reagent, amount) = machine.Reagents.First();
            if (tank.Reagents.Count > 0 && (tank.Temperature != machine.Temperature || !tank.Reagents.ContainsKey(reagent)))
                continue;
            var total = (long) amount + tank.Reagents.GetValueOrDefault(reagent);
            if (total > int.MaxValue)
                continue;
            var filled = new FuelTank(tank.Proto, machine.Temperature, new() { [reagent] = (int) total });
            if (!ValidFuelTank(filled, proto, offer))
                continue;
            supplies[i] = new StoredSupply(Solution: filled);
            machine.Reagents.Clear();
            return true;
        }
        return false;
    }

    private bool LoadLiquid(MachineState machine, EntityPrototype host, FuelTank tank, out FuelTank remainder)
    {
        remainder = tank;
        if (tank.Reagents.Count != 1 || !host.TryComp<ChemicalFuelGeneratorAdapterComponent>(out var adapter, Factory) ||
            !host.TryComp<SolutionContainerManagerComponent>(out var manager, Factory) ||
            !_engineeringSolutions.TryGetSolution(manager, adapter.SolutionName, out var capacity))
            return false;
        var (reagent, amount) = tank.Reagents.First();
        if (!EngineeringAcceptsReagent(adapter, reagent) ||
            machine.Reagents.Count != 0 && (machine.Reagents.Count != 1 || !machine.Reagents.ContainsKey(reagent)) ||
            (machine.Reagents.Count > 0 || machine.FractionalReagents.Values.Any(x => x > 0)) && machine.Temperature != tank.Temperature)
            return false;
        var present = machine.Reagents.GetValueOrDefault(reagent);
        var moved = Math.Min(amount, capacity.MaxVolume.Value - present);
        if (moved <= 0)
            return false;
        machine.Temperature = tank.Temperature;
        machine.Reagents[reagent] = present + moved;
        remainder = tank with { Reagents = new() };
        if (moved < amount)
            remainder.Reagents.Add(reagent, amount - moved);
        return true;
    }

    private bool PlanStockSupply(LoadPlan plan, ResolvedLoad load, LoadKey key, MachineState machine)
    {
        if (load.Supply is not { } item || !ReferenceEquals(plan.Hull.Engineering.Find(m => m.Key == machine.Key), machine) ||
            !machine.Present || machine.Melted || !EngineeringPrototype(machine.Key.Host, out var host) ||
            !EngineeringPrototype(item.Proto, out var product) || !ValidSupply(item) || plan.Rack.Supplies is not { } supplies)
            return false;
        var index = supplies.FindIndex(s => ReferenceEquals(s, item));
        if (index < 0 || key.Kind != EngineeringReactor && key != machine.Key)
            return false;
        switch (key.Kind)
        {
            case EngineeringAme when item.Jar != null && machine.Jar == null && EngineeringAcceptsJar(host, product):
                machine.Jar = item.Jar;
                break;
            case EngineeringPort when item.Canister != null && machine.Canister == null:
                machine.Canister = item.Canister;
                break;
            case EngineeringReactor when item.Part is { Melted: false } part && EngineeringAcceptsPart(host, product):
                var cell = machine.Cells.FindIndex(c => c.X == load.Target.X && c.Y == load.Target.Y);
                if (cell < 0 || key != EngineeringCellKey(machine.Key, load.Target.X, load.Target.Y) || machine.Cells[cell].Part != null)
                    return false;
                machine.Cells[cell] = machine.Cells[cell] with { Part = part };
                break;
            case EngineeringSolid when item.Stack is { } stack:
                if (!EngineeringLoadSolid(machine, host, product, stack.Count, true))
                    return false;
                break;
            case EngineeringChemical when item.Solution is { } tank:
                if (!LoadLiquid(machine, host, tank, out var remainder))
                    return false;
                supplies[index] = new StoredSupply(Solution: remainder);
                return true;
            default:
                return false;
        }
        supplies.RemoveAt(index);
        return true;
    }

    private void OnUnload(Entity<DrydockTerminalComponent> ent, ref DrydockUnloadMessage args)
    {
        if (!_loadingViews.Remove((ent.Owner, args.Actor), out var view))
            return;
        var error = "drydock-quote-failed";
        if (ResolveLoading(ent.Owner, args.Actor, args.HullId) is { Rack: { } rack } context &&
            CurrentLoading(view, context, args.Revision) && args.TargetId is { Length: > 0 and <= 24 } &&
            view.Targets.TryGetValue(args.TargetId, out var entry) && entry.Target.Removable && ValidRack(rack, context.Stock))
        {
            var limit = SupplyLimit(context.Dock, context.Hull.Personal);
            var plan = Draft(context);
            error = "drydock-supply-unsupported";
            var canRefit = CanRefitReactor(ent.Owner, context);
            var repairParts = entry.Target.ReactorRefitParts;
            bool removed;
            if (repairParts is { } parts)
            {
                var available = context.Outpost.Pools.GetValueOrDefault(StrategicResource.Parts);
                if (!canRefit || parts <= 0 || parts != ent.Comp.ReactorRefitPartsCost)
                    removed = false;
                else if (available < parts)
                {
                    _popup.PopupEntity(Loc.GetString("drydock-reactor-refit-parts", ("parts", parts)), ent.Owner, args.Actor);
                    Log.Info($"{ToPrettyString(args.Actor)} couldn't refit {entry.Target.Host}: {available}/{parts} Parts.");
                    PlayDenySound(args.Actor, ent.Owner, ent.Comp);
                    SendLoadout(ent.Owner, args.Actor, args.HullId);
                    return;
                }
                else
                    removed = PlanReactorRefit(plan, entry.Key);
            }
            else
            {
                removed = entry.Target.Kind == "Gun" ? UnloadAmmo(plan, entry.Key) :
                    UnloadMachine(plan, entry.Key, entry.Target, limit, canRefit, out error);
            }
            if (removed && plan.Rack.SupplyCount > limit && plan.Rack.SupplyCount > rack.SupplyCount)
                error = "drydock-supply-full";
            else if (removed && CommitStock(ent.Owner, context, plan))
            {
                if (repairParts is { } cost)
                {
                    context.Outpost.Pools[StrategicResource.Parts] -= cost;
                    Dirty(Transform(ent.Owner).GridUid!.Value, context.Outpost);
                    _popup.PopupEntity(Loc.GetString("drydock-reactor-refit-done"), ent.Owner, args.Actor);
                    Log.Info($"{ToPrettyString(args.Actor)} refitted {entry.Target.Host} at {ToPrettyString(ent.Owner)} for {cost} Parts.");
                }
                else if (entry.Target.Discard)
                {
                    _popup.PopupEntity(Loc.GetString("drydock-reactor-discard-done"), ent.Owner, args.Actor);
                    Log.Info($"{ToPrettyString(args.Actor)} scrapped a melted part from {entry.Target.Host} at {ToPrettyString(ent.Owner)}.");
                }
                else
                    Log.Info($"{ToPrettyString(args.Actor)} unloaded {entry.Target.Host} into stock at {ToPrettyString(ent.Owner)}.");
                PlayConfirmSound(args.Actor, ent.Owner, ent.Comp);
                SendLoadout(ent.Owner, args.Actor, args.HullId);
                return;
            }
        }
        Log.Info($"Denied supply removal by {ToPrettyString(args.Actor)} at {ToPrettyString(ent.Owner)}: {error}.");
        _popup.PopupEntity(Loc.GetString(error), ent.Owner, args.Actor);
        PlayDenySound(args.Actor, ent.Owner, ent.Comp);
        SendLoadout(ent.Owner, args.Actor, args.HullId);
    }

    private bool CommitStock(EntityUid terminal, LoadingContext context, LoadPlan plan)
    {
        if (!ValidLoading(plan.Hull, context.Hull.Hardpoints) || !ValidRack(plan.Rack, context.Stock) ||
            !ReferenceEquals(context.Load, GetLoading(context.Hull)) || !ReferenceEquals(context.Rack, GetRack(context.Stock)) ||
            Transform(terminal).GridUid is not { } grid || !_busyDocks.Add(grid))
            return false;
        try
        {
            SetLoading(context.Hull, plan.Hull);
            SetRack(context.Stock, plan.Rack);
            return true;
        }
        finally
        {
            _busyDocks.Remove(grid);
        }
    }
}
