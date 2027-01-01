using System.Linq;
using Content.Server.Administration.Logs;
using Content.Server.Popups;
using Content.Shared.Cargo.Components;
using Content.Shared.Chemistry.Components;
using Content.Shared.Database;
using Content.Shared._Crescent.Hardpoints;
using Content.Shared._Mono.Sector.Components;
using Content.Shared._Mono.Sector.Datums;
using Content.Shared._Mono.Sector.Prototypes;
using Content.Shared._Mono.Sector.UI;
using Content.Shared.Materials;
using Content.Shared.Mobs;
using Content.Shared.Mobs.Components;
using Content.Shared.Stacks;
using Robust.Server.GameObjects;
using Robust.Shared.Audio;
using Robust.Shared.Audio.Systems;
using Robust.Shared.Containers;
using Robust.Shared.Map;
using Robust.Shared.Prototypes;

namespace Content.Server._Mono.Sector.Depot;

public sealed partial class StrategicResourcePadSystem : EntitySystem
{
    [Dependency] private UserInterfaceSystem _ui = default!;
    [Dependency] private PopupSystem _popup = default!;
    [Dependency] private IPrototypeManager _protos = default!;
    [Dependency] private EntityLookupSystem _lookup = default!;
    [Dependency] private SharedAudioSystem _audio = default!;
    [Dependency] private SharedStackSystem _stacks = default!;
    [Dependency] private StrategicDepotSystem _depot = default!;
    [Dependency] private IAdminLogManager _audit = default!;

    private static readonly SoundPathSpecifier ApproveSound = new("/Audio/Effects/Cargo/ping.ogg");

    private readonly HashSet<EntityUid> _setEnts = [];
    private Dictionary<string, StrategicTradeContributionPrototype>? _byGood;

    public override void Initialize()
    {
        base.Initialize();

        Subs.BuiEvents<StrategicResourcePadConsoleComponent>(StrategicResourcePadUiKey.Key,
            subs =>
            {
                subs.Event<BoundUIOpenedEvent>(OnOpened);
                subs.Event<BoundUIClosedEvent>(OnPadClosed);
                subs.Event<StrategicResourcePadAppraiseMessage>(OnAppraise);
                subs.Event<StrategicResourcePadSellMessage>(OnSell);
                subs.Event<StrategicGunTransferMessage>(OnGunTransfer);
                subs.Event<StrategicSupplyTransferMessage>(OnSupplyTransfer);
                subs.Event<StrategicCompanySuppliesRequest>(OnCompanySupplies);
                subs.Event<StrategicCompanySuppliesClosed>(OnCompanySuppliesClosed);
            });

        _protos.PrototypesReloaded += _ =>
        {
            _byGood = null;
            foreach (var (console, actor) in _gunViews.Keys)
                RevokeStock(console, actor);
            _gunViews.Clear();
        };
    }

    private void OnOpened(Entity<StrategicResourcePadConsoleComponent> ent, ref BoundUIOpenedEvent args)
    {
        UpdateUi(ent);
    }

    private void OnAppraise(Entity<StrategicResourcePadConsoleComponent> ent, ref StrategicResourcePadAppraiseMessage args)
    {
        UpdateUi(ent);
    }

    private void OnSell(Entity<StrategicResourcePadConsoleComponent> ent, ref StrategicResourcePadSellMessage args)
    {
        if (!_depot.TryGetOutpostFromMachine(ent.Owner, out var grid, out var outpost))
        {
            UpdateUi(ent);
            return;
        }

        if (!_ui.IsUiOpen(ent.Owner, StrategicResourcePadUiKey.Key, args.Actor))
            return;

        if (!outpost.SellEnabled)
        {
            _popup.PopupEntity(Loc.GetString("strategic-stockpile-sell-disabled"), ent.Owner, args.Actor);
            UpdateUi(ent);
            return;
        }

        TryAppraise(ent, grid, outpost, out var toSell, out var resources, out var payout);
        var goods = toSell.Count;
        var units = 0;
        if (resources.Any(pair => pair.Value < 0 || outpost.Pools.GetValueOrDefault(pair.Key) > int.MaxValue - pair.Value))
        {
            _popup.PopupEntity(Loc.GetString("strategic-mat-full"), ent.Owner, args.Actor);
            return;
        }

        if (args.Donate)
        {
            payout = 0;
            if (TryComp(grid, out StrategicMaterialStorageComponent? storage))
            {
                var materials = FindMaterials(grid, storage, toSell, out units);
                if (units == int.MaxValue || units > storage.MaxUnits - storage.Materials.Values.Sum())
                {
                    _audit.Add(LogType.Action, $"{ToPrettyString(args.Actor)} donation rejected at {ToPrettyString(grid)}: no room for {units} units");
                    _popup.PopupEntity(Loc.GetString("strategic-mat-full"), ent.Owner, args.Actor);
                    UpdateUi(ent);
                    return;
                }

                foreach (var (id, count) in materials)
                    storage.Materials[id] = storage.Materials.GetValueOrDefault(id) + count;
                if (units > 0)
                    Dirty(grid, storage);
            }
        }

        if (toSell.Count == 0)
        {
            UpdateUi(ent);
            return;
        }

        if (!args.Donate && (payout < 0 || payout > outpost.Balance))
        {
            _popup.PopupEntity(Loc.GetString("strategic-stockpile-insufficient-funds"), ent.Owner, args.Actor);
            UpdateUi(ent);
            return;
        }

        if (!args.Donate)
            outpost.Balance -= payout;
        foreach (var (res, amount) in resources)
        {
            if (amount <= 0)
                continue;
            outpost.Pools[res] = outpost.Pools.GetValueOrDefault(res, 0) + amount;
        }

        Dirty(grid, outpost);

        foreach (var sold in toSell)
        {
            QueueDel(sold);
        }

        if (payout > 0)
        {
            var cash = SpawnAtPosition("SpaceCash", Transform(args.Actor).Coordinates);
            if (TryComp<StackComponent>(cash, out var cashStack))
                _stacks.SetCount(cash, payout, cashStack);
        }

        _audit.Add(LogType.Action, $"{ToPrettyString(args.Actor)} transferred {goods} goods and {units} material units to {ToPrettyString(grid)}, donation={args.Donate}, paid {payout}");
        _audio.PlayPvs(ApproveSound, ent.Owner);
        _popup.PopupEntity(
            args.Donate
                ? Loc.GetString("strategic-pad-donated", ("donation",
                    StrategicResourcePadBoundUserInterfaceState.FormatDonation(goods, units)))
                : Loc.GetString("strategic-pad-sold",
                ("count", toSell.Count),
                ("fuel", resources?.GetValueOrDefault(StrategicResource.Fuel) ?? 0),
                ("ammo", resources?.GetValueOrDefault(StrategicResource.Munitions) ?? 0),
                ("parts", resources?.GetValueOrDefault(StrategicResource.Parts) ?? 0),
                ("paid", payout)),
            ent.Owner,
            args.Actor);

        UpdateUi(ent);
    }

    private void UpdateUi(Entity<StrategicResourcePadConsoleComponent> ent)
    {
        if (!_depot.TryGetOutpostFromMachine(ent.Owner, out var grid, out var outpost))
        {
            foreach (var actor in _ui.GetActors(ent.Owner, StrategicResourcePadUiKey.Key))
            {
                _gunViews.Remove((ent.Owner, actor));
                RevokeStock(ent.Owner, actor);
            }
            _ui.SetUiState(ent.Owner, StrategicResourcePadUiKey.Key, new StrategicResourcePadBoundUserInterfaceState());
            return;
        }

        TryAppraise(ent, grid, outpost, out var toSell, out var resources, out var payout);
        var units = 0;
        if (TryComp(grid, out StrategicMaterialStorageComponent? storage))
            FindMaterials(grid, storage, null, out units);
        UpdateGunStock(ent, grid);

        _ui.SetUiState(ent.Owner,
            StrategicResourcePadUiKey.Key,
            new StrategicResourcePadBoundUserInterfaceState
        {
            SellEnabled = outpost.SellEnabled,
            CanSell = outpost.SellEnabled && toSell.Count > 0 && payout >= 0 && payout <= outpost.Balance,
            EntityCount = toSell.Count,
            DonationUnits = units,
            Payout = payout,
            Balance = outpost.Balance,
            Resources = resources,
        });
    }

    private Dictionary<string, int> FindMaterials(EntityUid grid, StrategicMaterialStorageComponent storage,
        HashSet<EntityUid>? take, out int units)
    {
        units = 0;
        var materials = new Dictionary<string, int>();
        foreach (var uid in _setEnts)
        {
            if (TerminatingOrDeleted(uid) || EntityManager.IsQueuedForDeletion(uid) ||
                !TryComp<StackComponent>(uid, out var stack) || stack.Count <= 0 ||
                Transform(uid) is not { Anchored: false } xform || xform.ParentUid != grid ||
                MetaData(uid).EntityPrototype?.ID is not { } id || ByGood.ContainsKey(id) ||
                storage.AllowedMaterials.Count > 0 && !storage.AllowedMaterials.Contains(id) ||
                !HasComp<MaterialComponent>(uid) || HasComp<CashComponent>(uid) || HasCargo(xform))
                continue;

            if (stack.Count > int.MaxValue - units)
            {
                units = int.MaxValue;
                break;
            }
            units += stack.Count;
            if (take != null)
            {
                take.Add(uid);
                materials[id] = materials.GetValueOrDefault(id) + stack.Count;
            }
        }
        return materials;
    }

    private bool HasCargo(TransformComponent xform)
    {
        var children = xform.ChildEnumerator;
        while (children.MoveNext(out var child))
        {
            if (!HasComp<SolutionComponent>(child))
                return true;
        }
        return false;
    }

    private bool TryAppraise(
        Entity<StrategicResourcePadConsoleComponent> console,
        EntityUid grid,
        StrategicOutpostComponent outpost,
        out HashSet<EntityUid> toSell,
        out Dictionary<StrategicResource, int> resources,
        out int payout)
    {
        toSell = [];
        resources = new Dictionary<StrategicResource, int>();
        payout = 0;

        ScanPads(console, grid);
        foreach (var ent in _setEnts)
        {
            if (Transform(ent).ParentUid == grid)
                CollectSellable(ent, toSell, resources);
        }

        payout = 0;
        foreach (var (res, amount) in resources)
        {
            if (amount <= 0)
                continue;
            var total = payout + (long) amount * outpost.ResourcePrices.GetValueOrDefault(res, 0);
            if (total is < 0 or > int.MaxValue)
            {
                payout = -1;
                return false;
            }
            payout = (int) total;
        }

        return toSell.Count > 0;
    }

    private List<(EntityUid Pad, EntityCoordinates Position)> GetPads(Entity<StrategicResourcePadConsoleComponent> console, EntityUid grid)
    {
        var result = new List<(EntityUid, EntityCoordinates)>();
        var consoleCoords = Transform(console).Coordinates;
        var max = console.Comp.PadDistance;

        var query = EntityQueryEnumerator<StrategicResourcePadComponent, TransformComponent>();
        while (query.MoveNext(out var uid, out _, out var xform))
        {
            if (xform.ParentUid != grid || !xform.Anchored || !_depot.TryGetOutpostFromMachine(uid, out _, out _) ||
                TerminatingOrDeleted(uid) || EntityManager.IsQueuedForDeletion(uid))
                continue;

            var dist = (xform.Coordinates.Position - consoleCoords.Position).Length();
            if (dist > max)
                continue;

            result.Add((uid, xform.Coordinates));
        }

        return result;
    }

    private bool CanSell(EntityUid uid, TransformComponent xform)
    {
        if (TryComp<MobStateComponent>(uid, out var mob) && mob.CurrentState != MobState.Dead)
            return false;

        var children = xform.ChildEnumerator;
        while (children.MoveNext(out var child))
        {
            if (!CanSell(child, Transform(child)))
                return false;
        }

        return true;
    }

    private void CollectSellable(EntityUid uid, HashSet<EntityUid> toSell, Dictionary<StrategicResource, int> resources)
    {
        if (toSell.Contains(uid) || EntityManager.IsQueuedForDeletion(uid) || HasComp<HardpointAnchorableOnlyComponent>(uid))
            return;

        if (!TryComp(uid, out TransformComponent? xform) || xform.Anchored || HasComp<MobStateComponent>(uid))
            return;

        if (!CanSell(uid, xform))
            return;

        var protoId = MetaData(uid).EntityPrototype?.ID;
        if (protoId != null && _drydock.SupplyOffer(protoId, out _))
            return;
        if (protoId != null && ByGood.TryGetValue(protoId, out var contrib) && contrib.Resources.Count > 0)
        {
            if (xform.ChildCount > 0)
                return;

            var mult = 1;
            if (TryComp<StackComponent>(uid, out var stack))
                mult = Math.Max(1, stack.Count);

            toSell.Add(uid);
            foreach (var (res, amount) in contrib.Resources)
            {
                if (amount <= 0)
                    continue;
                resources[res] = resources.GetValueOrDefault(res, 0) + amount * mult;
            }

            return;
        }

        if (!TryComp<ContainerManagerComponent>(uid, out var containers))
            return;

        foreach (var contained in containers.Containers.Values.SelectMany(container => container.ContainedEntities.ToArray()))
        {
            CollectSellable(contained, toSell, resources);
        }
    }

    private Dictionary<string, StrategicTradeContributionPrototype> ByGood
    {
        get
        {
            if (_byGood != null)
                return _byGood;

            _byGood = new Dictionary<string, StrategicTradeContributionPrototype>();
            foreach (var proto in _protos.EnumeratePrototypes<StrategicTradeContributionPrototype>())
            {
                if (proto.Resources.Count == 0)
                    continue;
                _byGood[proto.GoodPrototype] = proto;
            }

            return _byGood;
        }
    }
}
