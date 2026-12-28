using System.Linq;
using Content.Server.Power.Generator;
using Content.Shared._Mono.Sector.Components;
using Content.Shared._Mono.Sector.Drydock;
using Content.Shared.Ame.Components;
using Content.Shared.Chemistry.Components.SolutionManager;
using Content.Shared.FixedPoint;
using Content.Shared.Materials;
using Content.Shared.Weapons.Ranged;
using Content.Shared.Weapons.Ranged.Components;
using Robust.Shared.Player;
using Robust.Shared.Prototypes;

namespace Content.Server._Mono.Sector.Drydock;

public sealed partial class DrydockSystem
{
    private sealed record LoadingContext(DrydockComponent Dock, StrategicOutpostComponent Outpost, StoredHullRecord Hull,
        HullLoading Load, Dictionary<string, int> Stock, LoadingRack? Rack)
    {
        public required ICommonSession Session;
        public string? ActorCompany;
        public uint AccessRevision = Outpost.StockAccessRevision;
    }

    private sealed class LoadingView(LoadingContext context)
    {
        public Guid Revision = Guid.NewGuid();
        public LoadingQuote? Quote;
        public LoadingContext Context = context;
        public string? Owner = context.Outpost.Owner?.Id;
        public DrydockSecurity Security = context.Hull.Security;
        public Dictionary<string, int> Guns = [];
        public Dictionary<string, SupplyEntry> Stock = [];
        public Dictionary<string, (LoadTarget Target, LoadKey Key)> Targets = [];
        public List<LoadChoice> Choices = [];
    }

    private Dictionary<(EntityUid, EntityUid), LoadingView> _loadingViews = [];

    private void OnLoadingClosed(Entity<DrydockTerminalComponent> ent, ref BoundUIClosedEvent args)
    {
        _loadingViews.Remove((ent.Owner, args.Actor));
        _legacyViews.Remove(ent.Owner);
    }

    private LoadingContext? ResolveLoading(EntityUid terminal, EntityUid actor, string id)
    {
        if (string.IsNullOrWhiteSpace(id) || !_ui.IsUiOpen(terminal, DrydockUiKey.Key, actor) ||
            !TryResolveDrydock(terminal, out var grid, out var dock) || _busyDocks.Contains(grid) || !CanOperateStock(terminal, actor, grid) ||
            !CanUseDrydock(grid, dock, actor, out var outpost, out var key, out var company, out _) ||
            dock.StoredHulls.Find(h => h.Id == id) is not { } hull || !CanAccessHull(hull, key, company, outpost, dock) ||
            GetLoading(hull) is not { } load)
            return null;
        var stocks = GunStocks(dock, outpost, key, company);
        if ((hull.Personal ? stocks.Personal : stocks.Company) is not { } stock)
            return null;
        return new LoadingContext(dock, outpost, hull, load, stock, GetRack(stock))
        {
            Session = Comp<ActorComponent>(actor).PlayerSession,
            ActorCompany = company?.Id,
        };
    }

    private static bool CurrentLoading(LoadingView view, LoadingContext context, Guid revision)
        => revision == view.Revision && ReferenceEquals(context.Dock, view.Context.Dock) &&
           ReferenceEquals(context.Outpost, view.Context.Outpost) && context.AccessRevision == view.Context.AccessRevision &&
           ReferenceEquals(context.Session, view.Context.Session) && context.ActorCompany == view.Context.ActorCompany &&
           ReferenceEquals(context.Hull, view.Context.Hull) && ReferenceEquals(context.Load, view.Context.Load) &&
           ReferenceEquals(context.Stock, view.Context.Stock) && ReferenceEquals(context.Rack, view.Context.Rack) &&
           view.Owner == context.Outpost.Owner?.Id && view.Security == context.Hull.Security;

    private void SendLoadout(EntityUid terminal, EntityUid actor, string id)
    {
        if (ResolveLoading(terminal, actor, id) is not { } context)
            return;
        var view = new LoadingView(context);
        var message = new DrydockLoadoutMessage
        {
            HullId = id,
            Revision = view.Revision,
            Hardpoints = new(context.Hull.Hardpoints),
            Choices = view.Choices,
        };
        var stockGroups = new HashSet<string>();
        if (context.Rack is { } rack)
        {
            for (var i = 0; i < rack.Guns.Count; i++)
            {
                var token = $"g{i}";
                view.Guns.Add(token, i);
                var label = GunLabel(rack.Guns[i], token, i + 1);
                message.Targets.Add(GunTarget(token, "Stock", rack.Guns[i], 0, 0) with { Detail = label.Detail, Hover = label.Hover });
            }
            foreach (var entry in StockEntries(rack))
            {
                var token = $"s{view.Stock.Count}";
                view.Stock.Add(token, entry);
                message.Supplies.Add(DescribeSupply(token, entry, view.Stock.Count));
            }
        }
        var offers = GetLoadingOffers(context.Outpost).ToArray();
        foreach (var arm in context.Load.Arms)
        {
            if (arm.Item is not { } item)
                continue;
            var key = arm.Key;
            var kind = key.Kind == "gun" ? "Gun" : "Spare";
            Add(GunTarget(NextId(), kind, item, key.X, key.Y), key, null);
        }
        foreach (var machine in context.Load.Engineering)
        {
            if (!machine.Present)
                continue;
            var key = machine.Key;
            if (key.Kind != EngineeringReactor)
            {
                Add(MachineTarget(NextId(), machine), key, machine);
                continue;
            }
            var canRefit = CanRefitReactor(terminal, context);
            var refitCost = Comp<DrydockTerminalComponent>(terminal).ReactorRefitPartsCost;
            if (machine.Melted)
            {
                var cleared = ReactorCleared(machine);
                Add(new LoadTarget(NextId(), "ReactorService", key.Host, key.X, key.Y, 0, 0, null, 0, 0, false, false,
                    Removable: cleared && canRefit && refitCost > 0, ReactorRefitParts: refitCost,
                    Detail: Loc.GetString(cleared ? "drydock-reactor-refit-ready" : "drydock-reactor-refit-clear")),
                    key with { Path = "refit" }, machine);
            }
            if (machine.Staged is { } staged)
            {
                Add(new LoadTarget(NextId(), "Stage", key.Host, key.X, key.Y, 0, 0, staged.Proto, 1, 1, false, false,
                    Removable: canRefit || !(machine.Melted || staged.Melted), Discard: staged.Melted,
                    Detail: SupplyDetail(new SupplyEntry(null, new StoredSupply(Part: staged)))),
                    key with { Path = "stage" }, machine);
            }
            var group = NextId();
            foreach (var cell in machine.Cells)
            {
                Add(new LoadTarget(NextId(), "Reactor", key.Host, cell.X, cell.Y, machine.Width, machine.Height,
                    cell.Part?.Proto, cell.Part == null ? 0 : 1, 1, false, !machine.Melted && cell.Part == null,
                    group, key.X, key.Y, Removable: cell.Part is { } part && (!(machine.Melted || part.Melted) || canRefit),
                    Discard: cell.Part is { Melted: true },
                    Detail: cell.Part == null ? null : SupplyDetail(new SupplyEntry(null, new StoredSupply(Part: cell.Part)))),
                    EngineeringCellKey(key, cell.X, cell.Y), machine);
            }
        }
        _loadingViews[(terminal, actor)] = view;
        _ui.ServerSendUiMessage(terminal, DrydockUiKey.Key, message, actor);

        string NextId() => $"t{message.Targets.Count}";

        void Add(LoadTarget target, LoadKey key, MachineState? machine)
        {
            message.Targets.Add(target);
            if (target.Editable || target.Removable)
                view.Targets.Add(target.Id, (target, key));
            if (!target.Editable)
                return;
            var includeStock = target.Kind != "Reactor" || stockGroups.Add(target.Group);
            foreach (var offer in offers)
            {
                if (offer.Kind != target.Kind || !offer.Targets.Contains(target.Host) ||
                    machine != null && !CanLoadEngineering(machine, key, offer.Product.Id))
                    continue;
                if (offer.Sources.Contains(LoadSource.Purchase))
                    AddChoice(view, target, offer, null);
                if (!includeStock || !offer.Sources.Contains(LoadSource.Stock))
                    continue;
                foreach (var (token, item) in view.Stock)
                {
                    if (item.Proto == offer.Product.Id || offer.StockVariants.Contains(item.Proto))
                        AddChoice(view, target, offer, token);
                }
            }
        }
    }

    private LoadTarget GunTarget(string id, string kind, LoadItem gun, int x, int y)
    {
        var contents = gun.Magazine ?? gun;
        var quantity = contents.VirtualCount + contents.Rounds.Sum(round => round.Count);
        var capacity = EngineeringPrototype(contents.Proto, out var proto) &&
            proto.TryComp<BallisticAmmoProviderComponent>(out var provider, Factory) ? provider.Capacity : 0;
        var installed = gun.Magazine?.Proto ?? contents.Rounds.FirstOrDefault()?.Proto ??
            (quantity > 0 || contents.Infinite ? contents.VirtualProto : gun.Chamber?.Proto);
        if (kind == "Spare")
        {
            installed = gun.Proto;
            if (capacity == 0)
                quantity = gun.Count;
        }
        var editable = kind == "Gun" && !contents.Infinite && gun.Magazine == null &&
            (quantity < capacity || proto != null && proto.HasComp<MagazineAmmoProviderComponent>(Factory));
        if (kind == "Gun" && gun.Proto is "WeaponTurretDravon" or "WeaponTurretDravonFlak")
            editable = true;
        var first = contents.VirtualCount > 0 ? contents.VirtualProto : contents.Rounds.FirstOrDefault()?.Proto;
        return new LoadTarget(id, kind, gun.Proto, x, y, 0, 0, installed, quantity, capacity, contents.Infinite, editable,
            Chamber: gun.Chamber?.Proto, ChamberSpent: gun.Chamber?.Spent == true,
            Spent: contents.Spent ? 1 : contents.Rounds.Sum(r => r.Spent ? r.Count : 0),
            Mixed: contents.Rounds.Exists(r => r.Proto != first), Removable: kind == "Gun" && RemovableAmmo(gun, out _) != null,
            Hover: kind == "Gun" ? AmmoDetails(contents) : null);
    }

    private LoadTarget MachineTarget(string id, MachineState machine)
    {
        var key = machine.Key;
        var host = _prototypes.Index<EntityPrototype>(key.Host);
        var installed = machine.Jar?.Proto ?? machine.Canister?.Proto;
        var quantity = installed == null ? 0 : 1;
        var capacity = 1;
        var editable = installed == null;
        float? fuelAmount = null;
        float? fuelCapacity = null;
        if (machine.Jar is { } jar && EngineeringPrototype(jar.Proto, out var proto) &&
            proto.TryComp<AmeFuelContainerComponent>(out var fuel, Factory))
        {
            quantity = jar.Amount;
            capacity = fuel.FuelCapacity;
        }
        if (key.Kind == EngineeringSolid && host.TryComp<SolidFuelGeneratorAdapterComponent>(out var solid, Factory) &&
            host.TryComp<MaterialStorageComponent>(out var store, Factory))
        {
            var material = _prototypes.Index(solid.FuelMaterial);
            var sheet = Math.Max(1, _engineeringMaterials.GetSheetVolume(material));
            var amount = machine.Materials.Values.Sum();
            quantity = amount / sheet;
            capacity = quantity + Math.Max(0, (store.StorageLimit ?? 0) - amount) / sheet;
            fuelAmount = (amount + machine.FractionalMaterial) / sheet;
            fuelCapacity = (store.StorageLimit ?? 0) / (float) sheet;
            installed = fuelAmount > 0 ? material.StackEntity?.Id : null;
            editable = quantity < capacity;
        }
        if (key.Kind == EngineeringChemical && host.TryComp<ChemicalFuelGeneratorAdapterComponent>(out var chemical, Factory) &&
            host.TryComp<SolutionContainerManagerComponent>(out var solutions, Factory) &&
            _engineeringSolutions.TryGetSolution(solutions, chemical.SolutionName, out var tank))
        {
            var amount = machine.Reagents.Values.Sum();
            var unit = FixedPoint2.New(1).Value;
            quantity = amount / unit;
            capacity = quantity + Math.Max(0, tank.MaxVolume.Value - amount) / unit;
            fuelAmount = (amount + machine.FractionalReagents.Values.Sum()) / unit;
            fuelCapacity = tank.MaxVolume.Value / (float) unit;
            installed = machine.Reagents.Keys.FirstOrDefault() ?? machine.FractionalReagents.FirstOrDefault(p => p.Value > 0).Key;
            editable = quantity < capacity;
        }
        return new LoadTarget(id, EngineeringTargetKind(key.Kind), key.Host, key.X, key.Y, 0, 0,
            installed, quantity, capacity, false, editable, Mixed: machine.Reagents.Count > 1 || machine.Materials.Count > 1,
            FuelAmount: fuelAmount, FuelCapacity: fuelCapacity, Removable: installed != null,
            Detail: machine.Canister == null ? null : CanisterSummary(machine.Canister),
            Hover: machine.Canister == null ? null : SupplyDetail(new SupplyEntry(null, new StoredSupply(Canister: machine.Canister))));
    }
}
