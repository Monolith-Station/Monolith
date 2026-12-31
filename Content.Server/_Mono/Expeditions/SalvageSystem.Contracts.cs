using Content.Server._Mono.Expeditions;
using Content.Server.Defusable.Components;
using Content.Server.Defusable.Systems;
using Content.Server.Destructible;
using Content.Server.Destructible.Thresholds.Behaviors;
using Content.Server.Power.EntitySystems;
using Content.Server.Radio.EntitySystems;
using Content.Server.Shuttles.Components;
using Content.Shared._Mono.Expeditions;
using Content.Shared.ActionBlocker;
using Content.Shared.Examine;
using Content.Shared.Hands.EntitySystems;
using Content.Shared.Interaction;
using Content.Shared.Mobs;
using Content.Shared.Mobs.Components;
using Content.Shared.Radio.Components;
using Content.Shared.Salvage.Expeditions;
using Content.Shared.Stacks;
using Content.Shared.Toggleable;
using Robust.Shared.Audio;
using Robust.Shared.Containers;
using Robust.Shared.Map.Components;
using Robust.Shared.Player;
using Robust.Shared.Random;

namespace Content.Server.Salvage;

[RegisterComponent]
public sealed partial class DistrictManifestComponent : Component
{
    public EntityUid Original;
    public DistrictOrders Order;
    public int Reward;
}

[RegisterComponent]
public sealed partial class DistrictTargetComponent : Component
{
    [DataField]
    public SoundSpecifier? Alarm;

    [DataField]
    public SoundSpecifier? ReadySound;

    public DistrictOrders Order;
    public EntityUid? Operator;
    public TimeSpan? Ready;
    public bool Unlocked;
}

[RegisterComponent]
public sealed partial class DistrictRelayOperatorComponent : Component
{
    public EntityUid Relay;
}

[Serializable, DataDefinition]
public sealed partial class DisableDistrictJammerBehavior : IThresholdBehavior
{
    public void Execute(EntityUid owner, DestructibleSystem system, EntityUid? cause = null)
    {
        system.EntityManager.System<SalvageSystem>().DisableDistrictJammer(owner, cause);
    }
}

public sealed partial class SalvageSystem
{
    [Dependency] private SharedAppearanceSystem _districtAppearance = default!;
    [Dependency] private SharedHandsSystem _districtHands = default!;
    [Dependency] private SharedStackSystem _districtStacks = default!;
    [Dependency] private SharedInteractionSystem _districtInteraction = default!;
    [Dependency] private DefusableSystem _defusable = default!;
    [Dependency] private ActionBlockerSystem _districtActions = default!;

    private DistrictOrders _previousOrders;
    private Dictionary<EntityUid, long> _districtEarnings = new();

    private void InitializeContracts()
    {
        SubscribeLocalEvent<DistrictManifestComponent, ExaminedEvent>(OnManifestExamined);
        SubscribeLocalEvent<DistrictManifestComponent, EntGotInsertedIntoContainerMessage>(OnManifestTaken);
        SubscribeLocalEvent<DistrictTargetComponent, ExaminedEvent>(OnTargetExamined);
        SubscribeLocalEvent<SalvageExpeditionConsoleComponent, InteractUsingEvent>(OnDeliverManifest);
        SubscribeLocalEvent<DistrictTargetComponent, InteractHandEvent>(OnTargetHand);
        SubscribeLocalEvent<DistrictTargetComponent, BombDefusedEvent>(OnChargeDefused);
        SubscribeLocalEvent<DistrictTargetComponent, ActivateInWorldEvent>(OnTargetActivate, before: [typeof(JammerSystem)]);
        SubscribeLocalEvent<DistrictTargetComponent, ComponentShutdown>(OnTargetShutdown);
        SubscribeLocalEvent<DistrictRelayOperatorComponent, MoveEvent>(OnRelayOperatorMoved);
        SubscribeLocalEvent<DistrictRelayOperatorComponent, MobStateChangedEvent>(OnRelayOperatorStateChanged);
        SubscribeLocalEvent<DistrictRelayOperatorComponent, PlayerDetachedEvent>(OnRelayOperatorDetached);
        SubscribeLocalEvent<SalvageExpeditionConsoleComponent, CollectDistrictRewardMessage>(OnCollectDistrictReward);
        SubscribeLocalEvent<MapGridComponent, ComponentRemove>(OnDistrictRewardGridRemoved);
    }

    internal Dictionary<DistrictOrders, DistrictContract> SelectOrders(WarehousePlan plan, SharedDistrictDunGen settings)
    {
        var contracts = new Dictionary<DistrictOrders, DistrictContract>(3);
        var population = 0;
        var actors = EntityQueryEnumerator<ActorComponent, MobStateComponent>();
        while (actors.MoveNext(out var uid, out _, out var state))
        {
            if (!_mobState.IsDead(uid, state))
                population++;
        }

        var thresholds = settings.ContractThresholds;
        var count = population >= thresholds.Y ? 3 : population >= thresholds.X ? 2 : 1;
        var sites = new List<DistrictOrders>(3);
        if (plan.LabDesk != null)
            sites.Add(DistrictOrders.Lab);
        if (plan.SurplusDesk != null)
            sites.Add(DistrictOrders.Surplus);
        if (plan.FreightDesk != null)
            sites.Add(DistrictOrders.Freight);
        count = Math.Min(count, sites.Count);
        if (count == 1 && sites.Count > 1 && (_previousOrders & DistrictOrders.Disarm) != 0)
            sites.Remove(DistrictOrders.Freight);
        _random.Shuffle(sites);
        sites.RemoveRange(count, sites.Count - count);
        var fetch = DistrictOrders.None;
        if (count > 1)
        {
            if (sites.Contains(DistrictOrders.Freight) && (_previousOrders & DistrictOrders.Disarm) != 0)
                fetch = DistrictOrders.Freight;
            else
            {
                var index = _random.Next(count + 1);
                if (index < count && (_previousOrders & sites[index]) == 0)
                    fetch = sites[index];
            }
        }

        foreach (var site in sites)
        {
            var order = site == fetch ? site : site switch
            {
                DistrictOrders.Lab => PickOrder(DistrictOrders.Relay, DistrictOrders.Override),
                DistrictOrders.Surplus when plan.JammerFloor != null => PickOrder(DistrictOrders.Jammer, DistrictOrders.Safe),
                DistrictOrders.Surplus => DistrictOrders.Safe,
                _ => DistrictOrders.Disarm,
            };
            var tile = order switch
            {
                DistrictOrders.Jammer => plan.JammerFloor,
                DistrictOrders.Disarm => plan.ChargeFloor,
                DistrictOrders.Freight => plan.FreightDesk,
                _ when site == DistrictOrders.Lab => plan.LabDesk,
                _ => plan.SurplusDesk,
            };
            if (tile is { } target)
                contracts.Add(order, RollContract(settings, order, target));
        }
        return contracts;
    }

    private DistrictOrders PickOrder(DistrictOrders first, DistrictOrders second)
    {
        if ((_previousOrders & first) != 0)
            return second;
        if ((_previousOrders & second) != 0)
            return first;
        return _random.Prob(0.5f) ? first : second;
    }

    private bool IssueOrder(EntityUid map, SharedDistrictComponent district, DistrictOrders order)
    {
        var config = district.Settings;
        if (!district.Contracts.TryGetValue(order, out var contract))
            return false;
        var prototype = order switch
        {
            DistrictOrders.Lab => config.ResearchManifest,
            DistrictOrders.Surplus => config.SurplusManifest,
            DistrictOrders.Freight => config.FreightManifest,
            DistrictOrders.Relay => config.Relay,
            DistrictOrders.Override => config.Override,
            DistrictOrders.Jammer => config.Jammer,
            DistrictOrders.Safe => config.Safe,
            DistrictOrders.Disarm => config.Charge,
            _ => throw new ArgumentOutOfRangeException(nameof(order)),
        };
        var item = SpawnAtPosition(prototype, _mapSystem.GridTileToLocal(map, Comp<MapGridComponent>(map), contract.Tile));
        if (IsManifestOrder(order))
        {
            var manifest = EnsureComp<DistrictManifestComponent>(item);
            manifest.Original = item;
            manifest.Order = order;
            manifest.Reward = contract.Reward;
        }
        else
            EnsureComp<DistrictTargetComponent>(item).Order = order;

        if (order == DistrictOrders.Jammer)
            _districtAppearance.SetData(item, RadioJammerVisuals.LEDOn, true);

        district.Objectives.Add(order, item);
        district.Orders |= order;
        if (order == DistrictOrders.Disarm)
            _defusable.TryStartCountdown(item, null, Comp<DefusableComponent>(item));
        return true;
    }

    private static bool IsManifestOrder(DistrictOrders order)
    {
        return order is DistrictOrders.Lab or DistrictOrders.Surplus or DistrictOrders.Freight;
    }

    private void UpdateOrders(EntityUid map, SharedDistrictComponent district)
    {
        var previous = district.Orders;
        var now = _timing.CurTime;
        if (!IsLiveContractEntity(map) || now >= district.Deadline)
            return;

        if (district.LateOrder != DistrictOrders.None && now >= district.FreightDue)
        {
            var order = district.LateOrder;
            district.LateOrder = DistrictOrders.None;
            if (IssueOrder(map, district, order))
                Announce(map, Loc.GetString(order == DistrictOrders.Disarm
                    ? "expedition-district-charge-arrived" : "expedition-district-freight-arrived"));
        }

        foreach (var (order, item) in district.Objectives)
        {
            var live = IsLiveContractEntity(item);
            var present = live && InDistrict(Transform(item).MapUid, map);
            if (present)
                UpdateContractRisks(map, district, order, item, now);

            if (IsManifestOrder(order))
            {
                if (!live || !TryComp<DistrictManifestComponent>(item, out var proof) ||
                    proof.Original != item || proof.Reward <= 0)
                    RemoveOrder(district, order, item);
                else if (present)
                    district.Orders |= order;
                else
                    district.Orders &= ~order;
                continue;
            }

            if (!present || !TryComp<DistrictTargetComponent>(item, out var target) || target.Order != order)
            {
                if (TryComp<DistrictTargetComponent>(item, out var stale))
                    ClearRelayOperator(item, stale);
                RemoveOrder(district, order, item);
                continue;
            }

            if (order == DistrictOrders.Relay)
            {
                if (UpdateRelay(item, target, district, now, refresh: false))
                    continue;
            }
            else
                AdvanceTarget(item, target, district, now);

            if (target.Ready is { } next && next > now && next < _nextDistrictCheck)
                _nextDistrictCheck = next;
        }

        foreach (var contract in district.Contracts.Values)
        {
            if (contract.Response is { } response && now >= response.Next)
                EntityManager.System<ExpeditionSquadSystem>().DispatchReserves(map, district.Settings.Risks, contract, response);
        }

        if (previous != district.Orders)
            RefreshDistrictConsoles();
    }

    private bool UpdateRelay(EntityUid uid, DistrictTargetComponent target, SharedDistrictComponent district,
        TimeSpan now, bool refresh = true)
    {
        if (target.Operator is not { } user || target.Ready is not { } ready)
            return false;

        if (DistrictRewardShip(district, user) == null || !InRelayRange(user, uid, district.Settings.RelayRange) ||
            !CanUseContract(user, uid, range: district.Settings.RelayRange))
        {
            LoseRelay(uid, target, user);
            return false;
        }

        return now >= ready && CompleteOrder(uid, target, district, user, refresh);
    }

    private bool InRelayRange(EntityUid user, EntityUid uid, float range)
    {
        return _transform.GetMapCoordinates(user).InRange(_transform.GetMapCoordinates(uid), range);
    }

    private void OnRelayOperatorMoved(Entity<DistrictRelayOperatorComponent> ent, ref MoveEvent args)
    {
        if (!args.ParentChanged && args.OldPosition.Position == args.NewPosition.Position)
            return;

        var uid = ent.Comp.Relay;
        if (TryComp<DistrictTargetComponent>(uid, out var target) && target.Operator == ent.Owner &&
            (ActiveOrder(uid, target) is not { } district || !args.NewPosition.EntityId.IsValid() ||
             !_transform.ToMapCoordinates(args.NewPosition).InRange(_transform.GetMapCoordinates(uid), district.Settings.RelayRange) ||
             !_districtInteraction.InRangeAndAccessible(ent.Owner, uid, district.Settings.RelayRange)))
            LoseRelay(uid, target, ent.Owner);
    }

    private void OnRelayOperatorStateChanged(EntityUid uid, DistrictRelayOperatorComponent comp, MobStateChangedEvent args)
    {
        if (args.NewMobState != MobState.Alive && TryComp<DistrictTargetComponent>(comp.Relay, out var target) &&
            target.Operator == uid)
            LoseRelay(comp.Relay, target, uid);
    }

    private void OnRelayOperatorDetached(Entity<DistrictRelayOperatorComponent> ent, ref PlayerDetachedEvent args)
    {
        if (TryComp<DistrictTargetComponent>(ent.Comp.Relay, out var target) && target.Operator == ent.Owner)
            LoseRelay(ent.Comp.Relay, target, ent.Owner, notify: false);
    }

    private void OnTargetShutdown(EntityUid uid, DistrictTargetComponent target, ComponentShutdown args)
    {
        ClearRelayOperator(uid, target);
    }

    private void ClearRelayOperator(EntityUid uid, DistrictTargetComponent target)
    {
        var user = target.Operator;
        target.Operator = null;
        target.Ready = null;
        if (user is { } actor && !TerminatingOrDeleted(actor) &&
            TryComp<DistrictRelayOperatorComponent>(actor, out var operation) && operation.Relay == uid)
            RemComp<DistrictRelayOperatorComponent>(actor);
    }

    private void LoseRelay(EntityUid uid, DistrictTargetComponent target, EntityUid user, bool notify = true)
    {
        ClearRelayOperator(uid, target);
        if (IsLiveContractEntity(uid))
            _districtAppearance.SetData(uid, ToggleableVisuals.Enabled, false);
        if (notify && IsLiveContractEntity(user) && HasComp<ActorComponent>(user))
            _popupSystem.PopupEntity(Loc.GetString("expedition-relay-lost"), user, user);
    }

    private void AdvanceTarget(EntityUid uid, DistrictTargetComponent target, SharedDistrictComponent district, TimeSpan now)
    {
        if (target.Ready is not { } ready || now < ready)
            return;

        switch (target.Order)
        {
            case DistrictOrders.Override:
                var end = target.Unlocked ? ready : ready + district.Settings.OverrideWindow;
                if (now >= end)
                {
                    target.Ready = null;
                    target.Unlocked = false;
                    _districtAppearance.SetData(uid, ToggleableVisuals.Enabled, false);
                    return;
                }
                target.Ready = end;
                break;
            case DistrictOrders.Safe when !target.Unlocked:
                break;
            default:
                return;
        }

        target.Unlocked = true;
        _districtAppearance.SetData(uid, ToggleableVisuals.Enabled, true);
        _audio.PlayPvs(target.ReadySound, uid);
        _popupSystem.PopupEntity(Loc.GetString(target.Order == DistrictOrders.Safe
            ? "expedition-safe-ready" : "expedition-override-ready"), uid);
    }

    private bool IsLiveContractEntity(EntityUid uid)
    {
        return !TerminatingOrDeleted(uid) && !EntityManager.IsQueuedForDeletion(uid);
    }

    private SharedDistrictComponent? ActiveOrder(EntityUid uid, DistrictTargetComponent target)
    {
        if (_district is not { } map || !IsLiveContractEntity(uid) || !InDistrict(Transform(uid).MapUid, map) ||
            !TryComp<SharedDistrictComponent>(map, out var district) || _timing.CurTime >= district.Deadline ||
            !IsLiveContractEntity(map) ||
            !district.Objectives.TryGetValue(target.Order, out var original) || original != uid)
            return null;
        return district;
    }

    private EntityUid? DistrictRewardShip(SharedDistrictComponent district, EntityUid user, bool impact = false)
    {
        if (_district is not { } map || !district.Passengers.TryGetValue(user, out var ship) || !IsLiveContractEntity(user) ||
            !impact && (!HasComp<ActorComponent>(user) || !_mobState.IsAlive(user)) || !InDistrict(Transform(user).MapUid, map) ||
            !IsLiveContractEntity(ship) || !HasComp<ShuttleComponent>(ship) || Transform(ship).MapUid != _district)
            return null;
        return ship;
    }

    private bool CanUseContract(EntityUid user, EntityUid target, EntityUid? used = null,
        float range = SharedInteractionSystem.InteractionRange)
    {
        return IsLiveContractEntity(user) && _mobState.IsAlive(user) && _districtActions.CanComplexInteract(user) &&
            Transform(user).MapUid == Transform(target).MapUid && _districtActions.CanInteract(user, target, used) &&
            (used is not { } item || _districtActions.CanUseHeldEntity(user, item)) &&
            _districtInteraction.InRangeAndAccessible(user, target, range);
    }

    private void OnManifestExamined(EntityUid uid, DistrictManifestComponent proof, ExaminedEvent args)
    {
        if (args.IsInDetailsRange && proof.Original == uid && proof.Reward > 0 && IsLiveContractEntity(uid))
            args.PushMarkup(Loc.GetString("expedition-folder-value", ("reward", proof.Reward)));
    }

    private void OnTargetExamined(EntityUid uid, DistrictTargetComponent target, ExaminedEvent args)
    {
        if (!args.IsInDetailsRange || target.Ready is not { } ready || ActiveOrder(uid, target) is not { } district)
            return;

        var now = _timing.CurTime;
        var unlocked = target.Unlocked;
        if (now >= ready)
        {
            if (target.Order == DistrictOrders.Override && !unlocked)
            {
                ready += district.Settings.OverrideWindow;
                unlocked = true;
            }
            if (now >= ready && target.Order is DistrictOrders.Relay or DistrictOrders.Override)
                return;
            if (target.Order == DistrictOrders.Safe)
                unlocked = true;
        }

        var seconds = Math.Max(1, Math.Ceiling((ready - now).TotalSeconds));
        var key = target.Order switch
        {
            DistrictOrders.Relay => "expedition-relay-progress",
            DistrictOrders.Safe when !unlocked => "expedition-safe-wait",
            DistrictOrders.Safe => "expedition-safe-unlocked",
            DistrictOrders.Override when !unlocked => "expedition-override-wait",
            DistrictOrders.Override => "expedition-override-now",
            _ => null,
        };
        if (key != null)
            args.PushMarkup(Loc.GetString(key, ("seconds", seconds)));
    }

    private void OnTargetHand(EntityUid uid, DistrictTargetComponent target, InteractHandEvent args)
    {
        if (args.Handled || target.Order == DistrictOrders.Disarm || ActiveOrder(uid, target) is not { } district)
            return;

        var reach = SharedInteractionSystem.InteractionRange;
        switch (target.Order)
        {
            case DistrictOrders.Safe when !HasComp<ActorComponent>(args.User):
                if (!target.Unlocked || !TryComp<ExpeditionScavengerComponent>(args.User, out var scavenger))
                    return;
                reach = scavenger.Reach;
                break;
            case DistrictOrders.Relay or DistrictOrders.Override:
                if (DistrictRewardShip(district, args.User) == null)
                    return;
                break;
        }
        if (!CanUseContract(args.User, uid, range: reach))
            return;

        args.Handled = true;
        var config = district.Settings;
        var now = _timing.CurTime;
        switch (target.Order)
        {
            case DistrictOrders.Relay:
                if (UpdateRelay(uid, target, district, now) || !InRelayRange(args.User, uid, config.RelayRange))
                    return;
                if (target.Operator != args.User)
                {
                    var previous = target.Operator;
                    ClearRelayOperator(uid, target);
                    if (previous is { } displaced)
                        _popupSystem.PopupEntity(Loc.GetString("expedition-relay-stolen"), displaced, displaced);
                    target.Operator = args.User;
                    target.Ready = now + config.RelayTime;
                    StartContractRisks(district, target.Order);
                    EnsureComp<DistrictRelayOperatorComponent>(args.User).Relay = uid;
                    _districtAppearance.SetData(uid, ToggleableVisuals.Enabled, true);
                }
                Tell(Loc.GetString("expedition-relay-hold", ("range", config.RelayRange),
                    ("seconds", Math.Max(1, Math.Ceiling((target.Ready!.Value - now).TotalSeconds)))));
                break;
            case DistrictOrders.Safe:
                AdvanceTarget(uid, target, district, now);
                if (target.Ready == null)
                {
                    target.Ready = now + config.SafeTime;
                    StartContractRisks(district, target.Order);
                    _audio.PlayPvs(target.Alarm, uid);
                    EntityManager.System<ExpeditionSquadSystem>().HearAlarm(uid, target.Alarm);
                    Announce(_district!.Value, Loc.GetString("expedition-safe-alarm", ("seconds", config.SafeTime.TotalSeconds)));
                }
                if (target.Unlocked)
                    CompleteOrder(uid, target, district, args.User);
                else
                    Tell(Loc.GetString("expedition-safe-wait", ("seconds", Math.Max(1, Math.Ceiling((target.Ready.Value - now).TotalSeconds)))));
                break;
            case DistrictOrders.Override:
                AdvanceTarget(uid, target, district, now);
                if (target.Ready == null)
                {
                    target.Ready = now + config.OverrideDelay;
                    StartContractRisks(district, target.Order);
                    _districtAppearance.SetData(uid, ToggleableVisuals.Enabled, false);
                    Tell(Loc.GetString("expedition-override-start", ("delay", config.OverrideDelay.TotalSeconds),
                        ("window", config.OverrideWindow.TotalSeconds)));
                }
                else if (!target.Unlocked)
                {
                    target.Ready = null;
                    Tell(Loc.GetString("expedition-override-early"));
                }
                else
                    CompleteOrder(uid, target, district, args.User);
                break;
            case DistrictOrders.Jammer:
                Tell(Loc.GetString("expedition-jammer-smash"));
                break;
        }

        void Tell(string text) => _popupSystem.PopupEntity(text, uid, args.User);
    }

    private void OnChargeDefused(EntityUid uid, DistrictTargetComponent target, BombDefusedEvent args)
    {
        if (target.Order != DistrictOrders.Disarm || ActiveOrder(uid, target) is not { } district)
            return;

        if (args.User is { } user && CompleteOrder(uid, target, district, user))
            return;

        RemoveOrder(district, target.Order, uid);
        QueueDel(uid);
        RefreshDistrictConsoles();
    }

    private void OnTargetActivate(Entity<DistrictTargetComponent> ent, ref ActivateInWorldEvent args)
    {
        if (ent.Comp.Order == DistrictOrders.Jammer)
            args.Handled = true;
    }

    internal void DisableDistrictJammer(EntityUid uid, EntityUid? cause)
    {
        if (!TryComp<DistrictTargetComponent>(uid, out var target) || target.Order != DistrictOrders.Jammer ||
            ActiveOrder(uid, target) is not { } district)
            return;

        if (cause is { } user && CompleteOrder(uid, target, district, user))
            return;
        if (RemoveOrder(district, target.Order, uid))
            RefreshDistrictConsoles();
    }

    private static bool RemoveOrder(SharedDistrictComponent district, DistrictOrders order, EntityUid uid)
    {
        if (!district.Objectives.TryGetValue(order, out var original) || original != uid)
            return false;
        district.Objectives.Remove(order);
        district.Orders &= ~order;
        return true;
    }

    private bool CompleteOrder(EntityUid uid, DistrictTargetComponent target, SharedDistrictComponent district, EntityUid user,
        bool refresh = true)
    {
        if (ActiveOrder(uid, target) != district)
            return false;

        EntityUid? ship = null;
        if (target.Order == DistrictOrders.Safe)
        {
            if (_district is not { } map || !IsLiveContractEntity(user) || !_mobState.IsAlive(user) || !InDistrict(Transform(user).MapUid, map))
                return false;
        }
        else if ((ship = DistrictRewardShip(district, user, target.Order == DistrictOrders.Jammer)) == null)
            return false;

        if (!RemoveOrder(district, target.Order, uid))
            return false;
        if (target.Order == DistrictOrders.Relay)
            ClearRelayOperator(uid, target);
        if (target.Order != DistrictOrders.Jammer)
            QueueDel(uid);

        var reward = district.Contracts[target.Order].Reward;
        if (ship is not { } winner)
            PayOrder(user, reward);
        else
        {
            _districtEarnings[winner] = _districtEarnings.GetValueOrDefault(winner) + reward;
            _popupSystem.PopupEntity(Loc.GetString("expedition-contract-earned", ("reward", reward)), user, user);
        }
        if (refresh)
            RefreshDistrictConsoles();
        return true;
    }

    private void OnDistrictRewardGridRemoved(Entity<MapGridComponent> grid, ref ComponentRemove args)
    {
        _districtEarnings.Remove(grid.Owner);
    }

    private long DistrictBalance(TransformComponent console)
    {
        return console.GridUid is { } ship ? _districtEarnings.GetValueOrDefault(ship) : 0;
    }

    private void OnCollectDistrictReward(EntityUid uid, SalvageExpeditionConsoleComponent console, CollectDistrictRewardMessage args)
    {
        if (args.UiKey is not SalvageConsoleUiKey.Expedition || !IsLiveContractEntity(uid) || !HasComp<ActorComponent>(args.Actor))
            return;

        var xform = Transform(uid);
        if (xform.GridUid is not { } ship || xform.MapID != _gameTicker.DefaultMap ||
            !_districtEarnings.TryGetValue(ship, out var balance) || balance <= 0 || !IsLiveContractEntity(ship) ||
            !this.IsPowered(uid, EntityManager) || !CanUseContract(args.Actor, uid) || Transform(args.Actor).GridUid != ship)
            return;

        var amount = (int) Math.Min(balance, _districtStacks.GetMaxCount("SpaceCash"));
        if (amount <= 0 || args.Amount != amount)
            return;

        _districtEarnings.Remove(ship);
        if (PayOrder(args.Actor, amount))
            balance -= amount;
        if (balance > 0 && IsLiveContractEntity(ship))
            _districtEarnings[ship] = _districtEarnings.GetValueOrDefault(ship) + balance;
        RefreshDistrictConsoles(ship);
    }

    private void OnDeliverManifest(EntityUid uid, SalvageExpeditionConsoleComponent console, InteractUsingEvent args)
    {
        if (args.Handled || !IsLiveContractEntity(uid) || !HasComp<ActorComponent>(args.User) ||
            !TryComp<DistrictManifestComponent>(args.Used, out var proof) || proof.Original != args.Used || proof.Reward <= 0 ||
            !IsLiveContractEntity(args.Used) || !CanUseContract(args.User, uid, args.Used) ||
            _districtHands.GetActiveItem(args.User) != args.Used)
            return;

        args.Handled = true;
        if (Transform(uid).MapID != _gameTicker.DefaultMap || Transform(args.Used).MapID != _gameTicker.DefaultMap)
        {
            _popupSystem.PopupEntity(Loc.GetString("expedition-district-extract-first"), uid, args.User);
            return;
        }

        if (!this.IsPowered(uid, EntityManager))
            return;

        var reward = proof.Reward;
        proof.Reward = 0;
        if (PayOrder(args.User, reward))
            QueueDel(args.Used);
        else
            proof.Reward = reward;
    }

    private bool PayOrder(EntityUid user, int reward)
    {
        if (reward <= 0 || _districtStacks.GetMaxCount("SpaceCash") < reward)
        {
            Log.Error($"Invalid district cash reward: {reward}");
            return false;
        }

        var cash = SpawnAtPosition("SpaceCash", Transform(user).Coordinates);
        _districtStacks.SetCount(cash, reward);
        var paid = _districtHands.TryPickupAnyHand(user, cash);
        _popupSystem.PopupEntity(Loc.GetString(paid ? "expedition-district-paid" : "expedition-district-dropped",
            ("reward", reward)), user, user);
        return true;
    }
}
