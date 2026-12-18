using System.Linq;
using Content.Server.Popups;
using Content.Shared._Mono.Sector.Components;
using Content.Shared._Mono.Sector.Datums;
using Content.Shared._Mono.Sector.Prototypes;
using Content.Shared._Mono.Sector.UI;
using Content.Shared.Mobs;
using Content.Shared.Mobs.Components;
using Content.Shared.Stacks;
using Robust.Server.GameObjects;
using Robust.Shared.Audio;
using Robust.Shared.Audio.Systems;
using Robust.Shared.Containers;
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
                subs.Event<StrategicResourcePadAppraiseMessage>(OnAppraise);
                subs.Event<StrategicResourcePadSellMessage>(OnSell);
            });

        _protos.PrototypesReloaded += _ => _byGood = null;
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

        if (!outpost.SellEnabled)
        {
            _popup.PopupEntity(Loc.GetString("strategic-stockpile-sell-disabled"), ent.Owner, args.Actor);
            UpdateUi(ent);
            return;
        }

        if (!TryAppraise(ent, grid, outpost, out var toSell, out var resources, out var payout) || toSell.Count == 0)
        {
            UpdateUi(ent);
            return;
        }

        if (payout > outpost.Balance)
        {
            _popup.PopupEntity(Loc.GetString("strategic-stockpile-insufficient-funds"), ent.Owner, args.Actor);
            UpdateUi(ent);
            return;
        }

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

        _audio.PlayPvs(ApproveSound, ent.Owner);
        _popup.PopupEntity(
            Loc.GetString("strategic-pad-sold",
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
            _ui.SetUiState(ent.Owner, StrategicResourcePadUiKey.Key, new StrategicResourcePadBoundUserInterfaceState());
            return;
        }

        TryAppraise(ent, grid, outpost, out var toSell, out var resources, out var payout);

        _ui.SetUiState(ent.Owner,
            StrategicResourcePadUiKey.Key,
            new StrategicResourcePadBoundUserInterfaceState
        {
            SellEnabled = outpost.SellEnabled,
            CanSell = outpost.SellEnabled && toSell.Count > 0 && payout <= outpost.Balance,
            EntityCount = toSell.Count,
            Payout = payout,
            Balance = outpost.Balance,
            Resources = resources,
        });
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

        var pads = GetPads(console, grid);
        if (pads.Count == 0)
            return false;

        foreach (var pad in pads)
        {
            _setEnts.Clear();
            _lookup.GetEntitiesIntersecting(pad, _setEnts, LookupFlags.Dynamic | LookupFlags.Sundries);

            foreach (var ent in _setEnts)
            {
                CollectSellable(ent, toSell, resources);
            }
        }

        payout = 0;
        foreach (var (res, amount) in resources)
        {
            if (amount <= 0)
                continue;
            payout += amount * outpost.ResourcePrices.GetValueOrDefault(res, 0);
        }

        return toSell.Count > 0;
    }

    private List<EntityUid> GetPads(Entity<StrategicResourcePadConsoleComponent> console, EntityUid grid)
    {
        var result = new List<EntityUid>();
        var consoleCoords = Transform(console).Coordinates;
        var max = console.Comp.PadDistance;

        var query = EntityQueryEnumerator<StrategicResourcePadComponent, TransformComponent>();
        while (query.MoveNext(out var uid, out _, out var xform))
        {
            if (xform.GridUid != grid || !xform.Anchored)
                continue;

            var dist = (xform.Coordinates.Position - consoleCoords.Position).Length();
            if (dist > max)
                continue;

            result.Add(uid);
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
        if (toSell.Contains(uid))
            return;

        if (!TryComp(uid, out TransformComponent? xform) || xform.Anchored)
            return;

        if (!CanSell(uid, xform))
            return;

        var protoId = MetaData(uid).EntityPrototype?.ID;
        if (protoId != null && ByGood.TryGetValue(protoId, out var contrib) && contrib.Resources.Count > 0)
        {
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

        var before = toSell.Count;
        foreach (var contained in containers.Containers.Values.SelectMany(container => container.ContainedEntities.ToArray()))
        {
            CollectSellable(contained, toSell, resources);
        }

        if (toSell.Count > before)
            toSell.Add(uid);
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
