using Content.Server._Mono.Expeditions;
using Content.Server.Destructible;
using Content.Server.Destructible.Thresholds.Behaviors;
using Content.Server.Power.EntitySystems;
using Content.Shared.Examine;
using Content.Shared.Hands.EntitySystems;
using Content.Shared.Interaction;
using Content.Shared.Mobs.Components;
using Content.Shared.Radio.Components;
using Content.Shared.Salvage.Expeditions;
using Content.Shared.Toggleable;
using Content.Shared.Stacks;
using Content.Shared.Tools.Components;
using Content.Shared.Tools.Systems;
using Robust.Shared.Audio;
using Robust.Shared.Map.Components;
using Robust.Shared.Player;
using Robust.Shared.Random;

namespace Content.Server.Salvage;

[RegisterComponent]
public sealed partial class DistrictManifestComponent : Component
{
    public EntityUid Original;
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
    [Dependency] private SharedToolSystem _districtTools = default!;

    private DistrictOrders _previousOrders;
    private Dictionary<EntityUid, long> _districtEarnings = new();

    private void InitializeContracts()
    {
        SubscribeLocalEvent<DistrictManifestComponent, ExaminedEvent>(OnManifestExamined);
        SubscribeLocalEvent<DistrictTargetComponent, ExaminedEvent>(OnTargetExamined);
        SubscribeLocalEvent<SalvageExpeditionConsoleComponent, InteractUsingEvent>(OnDeliverManifest);
        SubscribeLocalEvent<DistrictTargetComponent, InteractHandEvent>(OnTargetHand);
        SubscribeLocalEvent<DistrictTargetComponent, InteractUsingEvent>(OnTargetTool);
        SubscribeLocalEvent<SalvageExpeditionConsoleComponent, CollectDistrictRewardMessage>(OnCollectDistrictReward);
    }

    private void SelectOrders(EntityUid map, SharedDistrictComponent district)
    {
        var population = 0;
        var actors = EntityQueryEnumerator<ActorComponent, MobStateComponent>();
        while (actors.MoveNext(out var uid, out _, out var state))
        {
            if (!_mobState.IsDead(uid, state))
                population++;
        }

        var thresholds = district.Settings.ContractThresholds;
        var count = population >= thresholds.Y ? 3 : population >= thresholds.X ? 2 : 1;
        var sites = new List<DistrictOrders>(3);
        if (district.Sites.Lab != null)
            sites.Add(DistrictOrders.Lab);
        if (district.Sites.Surplus != null)
            sites.Add(DistrictOrders.Surplus);
        if (district.Sites.Freight != null)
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
                DistrictOrders.Surplus => PickOrder(DistrictOrders.Jammer, DistrictOrders.Safe),
                _ => DistrictOrders.Disarm,
            };
            if (count == 3 && site == DistrictOrders.Freight)
                district.LateOrder = order;
            else
                IssueOrder(map, district, order);
        }
        _previousOrders = district.Orders | district.LateOrder;
    }

    private DistrictOrders PickOrder(DistrictOrders first, DistrictOrders second)
    {
        if ((_previousOrders & first) != 0)
            return second;
        if ((_previousOrders & second) != 0)
            return first;
        return _random.Prob(0.5f) ? first : second;
    }

    private void IssueOrder(EntityUid map, SharedDistrictComponent district, DistrictOrders order)
    {
        var config = district.Settings;
        var (tile, prototype) = order switch
        {
            DistrictOrders.Lab => (district.Sites.Lab, config.ResearchManifest),
            DistrictOrders.Surplus => (district.Sites.Surplus, config.SurplusManifest),
            DistrictOrders.Freight => (district.Sites.Freight, config.FreightManifest),
            DistrictOrders.Relay => (district.Sites.Lab, config.Relay),
            DistrictOrders.Override => (district.Sites.Lab, config.Override),
            DistrictOrders.Jammer => (district.Sites.Jammer, config.Jammer),
            DistrictOrders.Safe => (district.Sites.Surplus, config.Safe),
            DistrictOrders.Disarm => (district.Sites.Freight, config.Charge),
            _ => throw new ArgumentOutOfRangeException(nameof(order)),
        };
        if (tile == null)
            return;

        var item = SpawnAtPosition(prototype, _mapSystem.GridTileToLocal(map, Comp<MapGridComponent>(map), tile.Value));
        if (order is DistrictOrders.Lab or DistrictOrders.Surplus or DistrictOrders.Freight)
        {
            var manifest = EnsureComp<DistrictManifestComponent>(item);
            manifest.Original = item;
            manifest.Reward = config.ContractRewards[order];
        }
        else
            EnsureComp<DistrictTargetComponent>(item).Order = order;

        if (order == DistrictOrders.Jammer)
            _districtAppearance.SetData(item, RadioJammerVisuals.LEDOn, true);

        district.Objectives.Add(order, item);
        district.Orders |= order;
    }

    private void UpdateOrders(EntityUid map, SharedDistrictComponent district)
    {
        var previous = district.Orders;
        var now = _timing.CurTime;
        if (district.LateOrder != DistrictOrders.None && now >= district.FreightDue)
        {
            var order = district.LateOrder;
            district.LateOrder = DistrictOrders.None;
            IssueOrder(map, district, order);
            Announce(map, Loc.GetString(order == DistrictOrders.Disarm
                ? "expedition-district-charge-arrived" : "expedition-district-freight-arrived"));
        }

        foreach (var (order, item) in district.Objectives)
        {
            if (TerminatingOrDeleted(item) || EntityManager.IsQueuedForDeletion(item) ||
                Transform(item).MapID == _gameTicker.DefaultMap)
            {
                district.Orders &= ~order;
                district.Objectives.Remove(order);
                continue;
            }

            if (!TryComp<DistrictTargetComponent>(item, out var target) || target.Ready is not { } ready)
                continue;

            if (order == DistrictOrders.Relay && target.Operator is { } user)
            {
                if (!TryComp<MobStateComponent>(user, out var state) || !_mobState.IsAlive(user, state) ||
                    !_districtInteraction.InRangeUnobstructed(user, item, district.Settings.RelayRange))
                {
                    target.Operator = null;
                    target.Ready = null;
                    _districtAppearance.SetData(item, ToggleableVisuals.Enabled, false);
                    if (Exists(user))
                        _popupSystem.PopupEntity(Loc.GetString("expedition-relay-lost"), user, user);
                }
                else if (now >= ready)
                    CompleteOrder(item, target, district, user);
            }
            else if (order == DistrictOrders.Override && target.Unlocked && now >= ready)
            {
                target.Ready = null;
                target.Unlocked = false;
                _districtAppearance.SetData(item, ToggleableVisuals.Enabled, false);
            }
            else if (order is DistrictOrders.Safe or DistrictOrders.Override && !target.Unlocked && now >= ready)
            {
                target.Unlocked = true;
                if (order == DistrictOrders.Override)
                    target.Ready = now + district.Settings.OverrideWindow;
                _districtAppearance.SetData(item, ToggleableVisuals.Enabled, true);
                _audio.PlayPvs(target.ReadySound, item);
                _popupSystem.PopupEntity(Loc.GetString(order == DistrictOrders.Safe
                    ? "expedition-safe-ready" : "expedition-override-ready"), item);
            }
            else if (order == DistrictOrders.Disarm && now >= ready)
            {
                target.Ready = null;
                _districtAppearance.SetData(item, ToggleableVisuals.Enabled, false);
                _popupSystem.PopupEntity(Loc.GetString("expedition-charge-reset"), item);
            }
        }

        if (previous != district.Orders)
            RefreshDistrictConsoles();
    }

    private SharedDistrictComponent? ActiveOrder(EntityUid uid, DistrictTargetComponent target)
    {
        if (_district is not { } map || Transform(uid).MapUid != map ||
            !TryComp<SharedDistrictComponent>(map, out var district) || _timing.CurTime >= district.Deadline ||
            !district.Objectives.TryGetValue(target.Order, out var original) || original != uid)
            return null;
        return district;
    }

    private void OnManifestExamined(EntityUid uid, DistrictManifestComponent proof, ExaminedEvent args)
    {
        if (args.IsInDetailsRange && proof.Original == uid && proof.Reward > 0)
            args.PushMarkup(Loc.GetString("expedition-folder-value", ("reward", proof.Reward)));
    }

    private void OnTargetExamined(EntityUid uid, DistrictTargetComponent target, ExaminedEvent args)
    {
        if (!args.IsInDetailsRange || target.Ready is not { } ready || ActiveOrder(uid, target) == null)
            return;

        var seconds = Math.Max(1, Math.Ceiling((ready - _timing.CurTime).TotalSeconds));
        var key = target.Order switch
        {
            DistrictOrders.Relay => "expedition-relay-progress",
            DistrictOrders.Safe when !target.Unlocked => "expedition-safe-wait",
            DistrictOrders.Safe => "expedition-safe-unlocked",
            DistrictOrders.Override when !target.Unlocked => "expedition-override-wait",
            DistrictOrders.Override => "expedition-override-now",
            DistrictOrders.Disarm => "expedition-charge-open",
            _ => null,
        };
        if (key != null)
            args.PushMarkup(Loc.GetString(key, ("seconds", seconds)));
    }

    private void OnTargetHand(EntityUid uid, DistrictTargetComponent target, InteractHandEvent args)
    {
        if (args.Handled || ActiveOrder(uid, target) is not { } district ||
            !TryComp<MobStateComponent>(args.User, out var state) || !_mobState.IsAlive(args.User, state))
            return;

        args.Handled = true;
        var config = district.Settings;
        var now = _timing.CurTime;
        switch (target.Order)
        {
            case DistrictOrders.Relay:
                if (target.Operator != args.User)
                {
                    if (target.Operator is { } previous && Exists(previous))
                        _popupSystem.PopupEntity(Loc.GetString("expedition-relay-stolen"), previous, previous);
                    target.Operator = args.User;
                    target.Ready = now + config.RelayTime;
                    _districtAppearance.SetData(uid, ToggleableVisuals.Enabled, true);
                }
                Tell(Loc.GetString("expedition-relay-hold", ("range", config.RelayRange),
                    ("seconds", Math.Max(1, Math.Ceiling((target.Ready!.Value - now).TotalSeconds)))));
                break;
            case DistrictOrders.Safe:
                if (target.Ready == null)
                {
                    target.Ready = now + config.SafeTime;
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
                if (target.Ready == null)
                {
                    target.Ready = now + config.OverrideDelay;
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
            case DistrictOrders.Disarm:
                Tell(Loc.GetString("expedition-charge-tools"));
                break;
            case DistrictOrders.Jammer:
                Tell(Loc.GetString("expedition-jammer-smash"));
                break;
        }

        void Tell(string text) => _popupSystem.PopupEntity(text, uid, args.User);
    }

    private void OnTargetTool(EntityUid uid, DistrictTargetComponent target, InteractUsingEvent args)
    {
        if (args.Handled || target.Order != DistrictOrders.Disarm || ActiveOrder(uid, target) is not { } district ||
            _districtHands.GetActiveItem(args.User) != args.Used || !TryComp<ToolComponent>(args.Used, out var tool))
            return;

        args.Handled = true;
        var now = _timing.CurTime;
        if (target.Ready > now && _districtTools.HasQuality(args.Used, SharedToolSystem.CutQuality, tool))
            CompleteOrder(uid, target, district, args.User);
        else if (!(target.Ready > now) && _districtTools.HasQuality(args.Used, "Screwing", tool))
        {
            target.Ready = now + district.Settings.FuseTime;
            _districtAppearance.SetData(uid, ToggleableVisuals.Enabled, true);
            _popupSystem.PopupEntity(Loc.GetString("expedition-charge-open", ("seconds", district.Settings.FuseTime.TotalSeconds)), uid);
        }
        else
            _popupSystem.PopupEntity(Loc.GetString("expedition-charge-tools"), uid, args.User);
    }

    internal void DisableDistrictJammer(EntityUid uid, EntityUid? cause)
    {
        if (TryComp<DistrictTargetComponent>(uid, out var target) && target.Order == DistrictOrders.Jammer &&
            ActiveOrder(uid, target) is { } district)
            CompleteOrder(uid, target, district, cause);
    }

    private void CompleteOrder(EntityUid uid, DistrictTargetComponent target, SharedDistrictComponent district, EntityUid? user)
    {
        if (!district.Objectives.Remove(target.Order))
            return;
        district.Orders &= ~target.Order;
        if (target.Order != DistrictOrders.Jammer)
            QueueDel(uid);

        var reward = district.Settings.ContractRewards[target.Order];
        if (target.Order == DistrictOrders.Safe && user is { } looter)
            PayOrder(looter, reward, looter);
        else if (user is { } winner && district.Passengers.TryGetValue(winner, out var ship) &&
                 !TerminatingOrDeleted(ship) && Transform(ship).MapUid == _district)
        {
            _districtEarnings[ship] = _districtEarnings.GetValueOrDefault(ship) + reward;
            if (Exists(winner))
                _popupSystem.PopupEntity(Loc.GetString("expedition-contract-earned", ("reward", reward)), winner, winner);
        }
        if (target.Order != DistrictOrders.Relay)
            RefreshDistrictConsoles();
    }

    private long DistrictBalance(TransformComponent console)
    {
        return console.GridUid is { } ship ? _districtEarnings.GetValueOrDefault(ship) : 0;
    }

    private void OnCollectDistrictReward(EntityUid uid, SalvageExpeditionConsoleComponent console, CollectDistrictRewardMessage args)
    {
        var xform = Transform(uid);
        if (xform.GridUid is not { } ship || xform.MapID != _gameTicker.DefaultMap ||
            !_districtEarnings.TryGetValue(ship, out var balance) || balance <= 0 ||
            !this.IsPowered(uid, EntityManager) || !_mobState.IsAlive(args.Actor) ||
            Transform(args.Actor).GridUid != ship || !_districtInteraction.InRangeUnobstructed(args.Actor, uid))
            return;

        var amount = (int) Math.Min(balance, _districtStacks.GetMaxCount("SpaceCash"));
        if (amount <= 0 || args.Amount != amount)
            return;

        _districtEarnings.Remove(ship);
        if (PayOrder(args.Actor, amount, args.Actor))
            balance -= amount;
        if (balance > 0)
            _districtEarnings[ship] = balance;
        RefreshDistrictConsoles(ship);
    }

    private void OnDeliverManifest(EntityUid uid, SalvageExpeditionConsoleComponent console, InteractUsingEvent args)
    {
        if (args.Handled || !TryComp<DistrictManifestComponent>(args.Used, out var proof) ||
            proof.Original != args.Used || proof.Reward <= 0 || EntityManager.IsQueuedForDeletion(args.Used) ||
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
        if (PayOrder(args.User, reward, args.User))
            QueueDel(args.Used);
        else
            proof.Reward = reward;
    }

    private bool PayOrder(EntityUid location, int reward, EntityUid? user)
    {
        if (_districtStacks.GetMaxCount("SpaceCash") < reward)
        {
            Log.Error($"District reward {reward} exceeds cash stack limit");
            return false;
        }

        var cash = SpawnAtPosition("SpaceCash", Transform(location).Coordinates);
        _districtStacks.SetCount(cash, reward);
        if (user is { } recipient)
        {
            _districtHands.TryPickupAnyHand(recipient, cash);
            _popupSystem.PopupEntity(Loc.GetString("expedition-district-paid", ("reward", reward)), recipient, recipient);
        }
        return true;
    }
}
