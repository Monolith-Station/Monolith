using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Linq;
using Content.Server._Mono.Maintenance;
using Content.Server._Mono.Sector.Persistence;
using Content.Shared._FarHorizons.Power.Generation.FissionGenerator;
using Content.Shared._Mono.Sector.Drydock;
using Content.Shared.Access.Components;
using Content.Shared.Access.Systems;
using Content.Shared.ActionBlocker;
using Content.Shared.Ame.Components;
using Content.Shared.Atmos;
using Content.Shared.Atmos.Components;
using Content.Shared.Atmos.EntitySystems;
using Content.Shared.Chemistry.Components.SolutionManager;
using Content.Shared.Damage;
using Content.Shared.DeviceLinking;
using Content.Shared.Explosion.Components;
using Content.Shared.Interaction;
using Content.Shared.Lock;
using Content.Shared.Materials;
using Content.Shared.Movement.Pulling.Components;
using Content.Shared.Stacks;
using Robust.Shared.Audio.Components;
using Robust.Shared.Physics;
using Robust.Shared.Player;
using Robust.Shared.Prototypes;
using Robust.Shared.Spawners;

namespace Content.Server._Mono.Sector.Drydock;

public sealed partial class DrydockSystem
{
    [Dependency] private SharedStackSystem _supplyStacks = default!;
    [Dependency] private SharedAtmosphereSystem _supplyAtmos = default!;
    [Dependency] private MachineMaintenanceSystem _supplyPower = default!;
    [Dependency] private StrategicReplacementSystem _replacements = default!;
    [Dependency] private AccessReaderSystem _supplyAccess = default!;
    [Dependency] private ActionBlockerSystem _supplyBlocker = default!;
    [Dependency] private SharedInteractionSystem _supplyInteraction = default!;

    private Dictionary<string, DrydockLoadingOfferPrototype?>? _supplyCatalog;

    internal bool CanOperateStock(EntityUid terminal, EntityUid actor, EntityUid grid)
    {
        if (!EngineeringLive(terminal) || !EngineeringLive(actor) || !EngineeringLive(grid) ||
            !TryComp<ActorComponent>(actor, out var user) || user.PlayerSession.AttachedEntity != actor ||
            Transform(terminal) is not { Anchored: true } xform || xform.ParentUid != grid || !_replacements.MatchesSite(terminal, grid) ||
            !_supplyPower.HasPower(terminal) || !_supplyBlocker.CanInteract(actor, terminal) ||
            !_supplyBlocker.CanComplexInteract(actor) || !_supplyInteraction.InRangeUnobstructed(actor, terminal))
            return false;
        if (!TryComp<AccessReaderComponent>(terminal, out var reader) || !reader.Enabled)
            return true;
        var items = _supplyAccess.FindPotentialAccessItems(actor);
        var tags = _supplyAccess.FindAccessTags(actor, items);
        _supplyAccess.FindStationRecordKeys(actor, out var keys, items);
        return _supplyAccess.IsAllowed(tags, keys, terminal, reader);
    }

    private bool SupplyLinked(EntityUid uid) => CompOrNull<PullableComponent>(uid)?.BeingPulled == true ||
        CompOrNull<JointComponent>(uid)?.JointCount > 0 ||
        CompOrNull<DeviceLinkSourceComponent>(uid)?.LinkedPorts.Count > 0 ||
        CompOrNull<DeviceLinkSinkComponent>(uid)?.LinkedSources.Count > 0;

    private bool SupplyIntact(EntityUid uid) => EngineeringLive(uid) && !HasComp<ActiveTimerTriggerComponent>(uid) &&
        !HasComp<TimedDespawnComponent>(uid) && CompOrNull<ExplosiveComponent>(uid)?.Exploded != true &&
        (!TryComp<FlammableComponent>(uid, out var fire) || !fire.OnFire && fire.FireStacks == 0) && !SupplyLinked(uid) &&
        (!TryComp<DamageableComponent>(uid, out var damage) || damage.TotalDamage == 0);

    internal string SupplyBlocker(EntityUid uid)
    {
        if (Transform(uid).Anchored)
            return "strategic-supplies-anchored";
        if (CompOrNull<PullableComponent>(uid)?.BeingPulled == true)
            return "strategic-supplies-pulled";
        if (SupplyLinked(uid))
            return "strategic-supplies-linked";
        if (TryComp<DamageableComponent>(uid, out var damage) && damage.TotalDamage != 0)
            return "strategic-supplies-damaged";
        if (!SupplyIntact(uid))
            return "strategic-supplies-unsafe";
        if (HasComp<ReactorPartComponent>(uid) && MetaData(uid).EntityPrototype is { } proto)
        {
            if (!IntactIntrinsicSolution(uid, proto, out _))
                return "strategic-supplies-modified";
            return "strategic-supplies-part";
        }
        return "strategic-supplies-unavailable";
    }

    private bool TankChildren(EntityUid uid, GasTankComponent tank)
    {
        var children = Transform(uid).ChildEnumerator;
        while (children.MoveNext(out var child))
        {
            if (Transform(child).ChildCount != 0 || child != tank.ToggleActionEntity &&
                (!HasComp<AudioComponent>(child) || (MetaData(child).Flags & MetaDataFlags.InContainer) != 0))
                return false;
        }
        return true;
    }

    internal bool SupplyOffer(string product, [NotNullWhen(true)] out DrydockLoadingOfferPrototype? offer)
    {
        if (_supplyCatalog == null)
        {
            var catalog = new Dictionary<string, DrydockLoadingOfferPrototype?>();
            foreach (var candidate in _prototypes.EnumeratePrototypes<DrydockLoadingOfferPrototype>())
            {
                if (!candidate.Sources.Contains(LoadSource.Stock))
                    continue;
                Add(candidate.Product.Id, candidate);
                foreach (var variant in candidate.StockVariants)
                    Add(variant.Id, candidate);
            }
            _supplyCatalog = catalog;

            void Add(string id, DrydockLoadingOfferPrototype candidate)
            {
                if (!catalog.TryAdd(id, candidate))
                    catalog[id] = null;
            }
        }
        offer = _supplyCatalog.GetValueOrDefault(product);
        return offer != null;
    }

    private bool AllowedCanisterTank(string id)
    {
        foreach (var list in _prototypes.EnumeratePrototypes<DrydockLoadingListPrototype>())
        {
            if (list.CanisterTanks.Contains(id))
                return true;
        }
        return false;
    }

    private bool ValidSupply(StoredSupply? item)
    {
        if (item == null || (item.Part != null ? 1 : 0) + (item.Jar != null ? 1 : 0) + (item.Stack != null ? 1 : 0) +
            (item.Canister != null ? 1 : 0) + (item.Solution != null ? 1 : 0) != 1 ||
            !SupplyOffer(item.Proto, out var offer) || !EngineeringPrototype(item.Proto, out var proto))
            return false;

        return offer.Kind switch
        {
            "Ame" => item.Jar is { } jar && proto.TryComp<AmeFuelContainerComponent>(out var fuel, Factory) &&
                jar.Amount >= 0 && jar.Amount <= fuel.FuelCapacity,
            "Canister" => item.Canister is { } can && can.Locked.HasValue == proto.HasComp<LockComponent>(Factory) &&
                ValidStoredCanister(can),
            "Reactor" => item.Part is { } part && proto.TryComp<ReactorPartComponent>(out var original, Factory) &&
                part.Material == original.Material.Id && ApplyEngineeringPart(part, new ReactorPartComponent(original)),
            "Material" => item.Stack is { Count: > 0 } stack && proto.HasComp<MaterialComponent>(Factory) &&
                proto.TryComp<StackComponent>(out var spec, Factory) && !spec.Unlimited && stack.Count <= _supplyStacks.GetMaxCount(spec),
            "Reagent" => item.Solution is { } tank && ValidFuelTank(tank, proto, offer),
            _ => false,
        };
    }

    private bool ValidFuelTank(FuelTank tank, EntityPrototype proto, DrydockLoadingOfferPrototype offer)
    {
        return float.IsFinite(tank.Temperature) && tank.Temperature >= 0 && tank.Reagents.Count <= 1 &&
               proto.TryComp<SolutionContainerManagerComponent>(out var manager, Factory) &&
               _engineeringSolutions.TryGetSolution(manager, "tank", out var container) &&
               EngineeringPrototype(offer.Product.Id, out var full) &&
               full.TryComp<SolutionContainerManagerComponent>(out var source, Factory) &&
               _engineeringSolutions.TryGetSolution(source, "tank", out var template) && template.Contents.Count == 1 &&
               tank.Reagents.All(p => p.Key == template.Contents[0].Reagent.Prototype.Id && p.Value > 0 &&
                   p.Value <= container.MaxVolume.Value);
    }

    private bool SupplyAmmo(LoadItem ammo, DrydockLoadingOfferPrototype offer)
    {
        if (offer.Kind != "Gun" || !ValidStoredItem(ammo, false) || ammo.Spent ||
            ammo.Infinite && ammo.Proto is not ("90mmMagazineHE" or "90mmMagazineAP" or "90mmMagazineFlak"))
            return false;
        foreach (var host in offer.Targets)
        {
            if (CanLoadAmmo(host.Id, ammo))
                return true;
        }
        return false;
    }

    internal static IEnumerable<SupplyEntry> StockEntries(LoadingRack rack)
    {
        foreach (var ammo in rack.Ammo)
            yield return new SupplyEntry(ammo, null);
        if (rack.Supplies == null)
            yield break;
        foreach (var item in rack.Supplies)
            yield return new SupplyEntry(null, item);
    }

    internal static int SupplyLimit(DrydockComponent dock, bool personal) => personal ? dock.MaxPersonalGuns : dock.MaxCompanyGuns;

    internal DrydockSupplyEntry DescribeSupply(string token, SupplyEntry entry, int number)
    {
        var can = entry.Supply?.Canister;
        var text = can == null ? SupplyDetail(entry) : CanisterSummary(can);
        var hover = can != null ? SupplyDetail(entry) : entry.Ammo != null ? AmmoDetails(entry.Ammo) : null;
        return new(token, Loc.GetString("drydock-stock-numbered", ("number", number), ("item", text)), hover);
    }

    private string CanisterSummary(CanisterState can)
        => Loc.GetString("drydock-stock-total-moles", ("name", _prototypes.Index<EntityPrototype>(can.Proto).Name),
            ("amount", DisplayMoles(can.Gas.Moles.Values.Sum(x => (double) x))));

    private string DisplayMoles(double amount) => amount is > 0 and < 0.01
        ? Loc.GetString("drydock-stock-trace") : amount.ToString("0.##", CultureInfo.InvariantCulture);

    private string SupplyDetail(SupplyEntry entry)
    {
        var proto = _prototypes.Index<EntityPrototype>(entry.Proto);
        var name = proto.Name;
        var detail = name;
        if (entry.Ammo is { } ammo)
        {
            var target = GunTarget(string.Empty, "Spare", ammo, 0, 0);
            if (target.Infinite)
                detail = Loc.GetString("drydock-infinite", ("name", name));
            else if (target.Capacity > 0)
                detail = Loc.GetString("drydock-loaded", ("name", name), ("count", target.Quantity), ("max", target.Capacity));
            if (target.Mixed)
                detail = Loc.GetString("drydock-mixed", ("name", detail));
            if (target.Spent > 0)
                detail = Loc.GetString("drydock-spent", ("contents", detail), ("count", target.Spent));
        }
        else if (entry.Supply?.Jar is { } jar)
            detail = Loc.GetString("drydock-stock-jar", ("name", name), ("amount", jar.Amount));
        else if (entry.Supply?.Stack is { } stack)
            detail = Loc.GetString("strategic-guns-entry", ("name", name), ("count", stack.Count));
        else if (entry.Supply?.Solution is { } tank)
            detail = Loc.GetString("drydock-stock-liquid", ("name", name), ("amount", tank.Reagents.Values.Sum() / (float) Content.Shared.FixedPoint.FixedPoint2.New(1).Value),
                ("temp", tank.Temperature.ToString("0.#", CultureInfo.InvariantCulture)));
        else if (entry.Supply?.Part is { } part)
        {
            detail = Loc.GetString(part.Melted ? "drydock-stock-melted" : "drydock-stock-part", ("name", name),
                ("temp", part.Temperature.ToString("0.#", CultureInfo.InvariantCulture)));
            var spent = part.Properties["FissileIsotopes"];
            var total = spent + part.Properties["Radioactivity"] * 0.5f + part.Properties["NeutronRadioactivity"] * 0.25f;
            if (total > 0 && proto.TryComp<ReactorPartComponent>(out var spec, Factory) &&
                spec.HasRodType(ReactorPartComponent.RodTypes.FuelRod))
                detail = Loc.GetString("drydock-stock-rod", ("name", detail),
                    ("fuel", Math.Clamp(100 * (1 - spent / total), 0, 100).ToString("0.#", CultureInfo.InvariantCulture)));
            if (part.Gas is { Moles.Count: > 0 } gas)
                detail = DescribeGas(detail, gas);
        }
        else if (entry.Supply?.Canister is { } can)
        {
            detail = DescribeGas(name, can.Gas, true) + "\n" + Loc.GetString("drydock-stock-release",
                ("pressure", can.Pressure.ToString("0.##", CultureInfo.InvariantCulture)));
            if (can.Open)
                detail = Loc.GetString("drydock-stock-open", ("canister", detail));
            if (can.Locked == true)
                detail = Loc.GetString("drydock-stock-locked", ("canister", detail));
            if (can.Tank is { } held)
                detail = Loc.GetString("drydock-stock-tank", ("canister", detail),
                    ("tank", DescribeGas(_prototypes.Index<EntityPrototype>(held.Proto).Name, held.Gas, true)));
        }
        return detail;
    }

    private string DescribeGas(string name, GasState state, bool multiline = false)
    {
        var gases = new List<string>();
        foreach (var (id, moles) in state.Moles)
        {
            if (Enum.TryParse<Gas>(id, out var gas))
                gases.Add(Loc.GetString("drydock-stock-moles", ("gas", Loc.GetString(_supplyAtmos.GetGas(gas).Name)),
                    ("amount", DisplayMoles(moles))));
        }
        return Loc.GetString("drydock-stock-gas", ("name", name), ("temp", state.Temperature.ToString("0.#", CultureInfo.InvariantCulture)),
            ("contents", gases.Count == 0 ? Loc.GetString("drydock-mount-empty") : string.Join(multiline ? "\n" : ", ", gases)));
    }

    private static bool SameSupply(SupplyEntry a, SupplyEntry b)
    {
        if (a.Ammo != null || b.Ammo != null)
            return SameContents(a.Ammo, b.Ammo);
        var left = a.Supply!;
        var right = b.Supply!;
        if (left.Proto != right.Proto || left.Jar != right.Jar || left.Stack != right.Stack)
            return false;
        if (left.Solution is { } solution)
            return right.Solution is { } tank && tank.Temperature == solution.Temperature && Equal(tank.Reagents, solution.Reagents);
        if (left.Part is { } part)
            return right.Part is { } other && part with { Properties = other.Properties, Gas = other.Gas } == other &&
                   Equal(part.Properties, other.Properties) && GasMatches(part.Gas, other.Gas);
        if (left.Canister is { } can)
            return right.Canister is { } saved && can with { Gas = saved.Gas, Tank = saved.Tank } == saved &&
                   can.Tank?.Proto == saved.Tank?.Proto && GasMatches(can.Gas, saved.Gas) && GasMatches(can.Tank?.Gas, saved.Tank?.Gas);
        return left == right;

        static bool GasMatches(GasState? x, GasState? y) => x == null || y == null ? x == y :
            x.Volume == y.Volume && x.Temperature == y.Temperature && Equal(x.Moles, y.Moles);

        static bool Equal<T>(Dictionary<string, T> x, Dictionary<string, T> y) where T : struct, IEquatable<T>
            => x.Count == y.Count && x.All(p => y.TryGetValue(p.Key, out var value) && value.Equals(p.Value));
    }
}
