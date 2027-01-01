using System.Diagnostics.CodeAnalysis;
using Content.Server._CE.ZLevels.Core;
using Content.Server._NF.GameRule.Components;
using Content.Server.Explosion.EntitySystems;
using Content.Server.GameTicking;
using Content.Server.GameTicking.Rules;
using Content.Server.Pinpointer;
using Content.Server.Popups;
using Content.Server.Power.Components;
using Content.Server.Power.EntitySystems;
using Content.Server.RoundEnd;
using Content.Server.Thief.Components;
using Content.Shared._Mono.Crocus;
using Content.Shared.Damage;
using Content.Shared.DoAfter;
using Content.Shared.Examine;
using Content.Shared.GameTicking;
using Content.Shared.GameTicking.Components;
using Content.Shared.Hands.EntitySystems;
using Content.Shared.Interaction;
using Content.Shared.Mobs.Systems;
using Content.Shared.Pinpointer;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Robust.Shared.Player;
using Robust.Shared.Random;

namespace Content.Server._Mono.Crocus;

public sealed partial class CrocusOperationsSystem : GameRuleSystem<CrocusOperationsComponent>
{
    [Dependency] private ApcSystem _apc = default!;
    [Dependency] private CEZLevelsSystem _levels = default!;
    [Dependency] private CrocusCivilianSystem _civilians = default!;
    [Dependency] private CrocusStatisticsSystem _statistics = default!;
    [Dependency] private ExplosionSystem _explosions = default!;
    [Dependency] private MobStateSystem _mob = default!;
    [Dependency] private PinpointerSystem _pinpointers = default!;
    [Dependency] private PopupSystem _popup = default!;
    [Dependency] private RoundEndSystem _roundEnd = default!;
    [Dependency] private SharedDoAfterSystem _doAfter = default!;
    [Dependency] private SharedHandsSystem _hands = default!;
    [Dependency] private SharedMapSystem _maps = default!;

    public override void Initialize()
    {
        base.Initialize();
        SubscribeLocalEvent<RoundStartedEvent>(OnStarted);
        SubscribeLocalEvent<PlayerSpawnCompleteEvent>(OnSpawn);
        SubscribeNetworkEvent<CrocusWatchObjectives>(OnWatchObjectives);
        SubscribeLocalEvent<CrocusObjectivesComponent, PlayerDetachedEvent>((uid, _, _) => StopWatching(uid));
        SubscribeLocalEvent<CrocusRelayTrackerComponent, MapInitEvent>(OnTrackerInit);
        SubscribeLocalEvent<CrocusTargetComponent, ExaminedEvent>(OnExamined);
        SubscribeLocalEvent<CrocusTargetComponent, ActivateInWorldEvent>(OnActivate);
        SubscribeLocalEvent<CrocusTargetComponent, InteractUsingEvent>(OnDeliver);
        SubscribeLocalEvent<CrocusTargetComponent, CrocusRelayEvent>(OnCapture);
        InitializeTacticalMaps();
        SubscribeLocalEvent<CrocusInfantryComponent, DamageChangedEvent>(OnInfantryHit);
    }

    protected override void Added(EntityUid uid, CrocusOperationsComponent ops, GameRuleComponent rule, GameRuleAddedEvent args)
    {
        if (!GameTicker.CrocusInfantryEnabled)
            ops.NextWave = TimeSpan.MaxValue;
    }

    private void OnStarted(RoundStartedEvent args)
    {
        var rules = QueryActiveRules();
        if (!rules.MoveNext(out var uid, out _, out var ops, out _))
            return;

        if (!_maps.TryGetMap(GameTicker.DefaultMap, out var map) || !HasComp<MapGridComponent>(map))
        {
            ops.NextCheck = ops.Deadline = GameTicker.RoundStartTimeSpan + ops.RoundDuration;
            return;
        }

        ops.Map = map.Value;

        var beacons = EntityQueryEnumerator<SyndicateFOBComponent>();
        while (beacons.MoveNext(out var id, out _))
        {
            if (MetaData(id).EntityPrototype?.ID == "CrocusBeaconBroken")
                QueueDel(id);
        }

        var extraction = EntityQueryEnumerator<ThiefBeaconComponent>();
        while (extraction.MoveNext(out var id, out _))
        {
            if (MetaData(id).EntityPrototype?.ID is "TSFThiefBeacon" or "PDVThiefBeacon")
                QueueDel(id);
        }

        StartMission(uid, ops);
    }

    private void OnTrackerInit(Entity<CrocusRelayTrackerComponent> ent, ref MapInitEvent args)
    {
        var rules = QueryActiveRules();
        if (rules.MoveNext(out _, out _, out var ops, out _) && ops.Target is { } target)
            _pinpointers.SetTarget(ent, target);
    }

    private bool TryGetBreaker(CrocusOperationsComponent ops, [NotNullWhen(true)] out ApcComponent? apc)
    {
        if (TryComp(ops.Breaker, out apc) && !EntityManager.IsQueuedForDeletion(ops.Breaker) &&
            Transform(ops.Breaker) is { Anchored: true } xform && xform.ParentUid == ops.Map &&
            xform.LocalPosition.Floored() == ops.BreakerTile)
            return true;

        foreach (var id in _maps.GetAnchoredEntities(ops.Map, Comp<MapGridComponent>(ops.Map), ops.BreakerTile))
        {
            if (!TryComp(id, out apc) || EntityManager.IsQueuedForDeletion(id))
                continue;

            ops.Breaker = id;
            return true;
        }

        apc = null;
        return false;
    }

    private void StartMission(EntityUid uid, CrocusOperationsComponent ops)
    {
        var roundEnd = GameTicker.RoundStartTimeSpan + ops.RoundDuration;
        if (Timing.CurTime >= roundEnd)
        {
            _roundEnd.EndRound();
            return;
        }

        var hasBreaker = TryGetBreaker(ops, out _);
        if (!hasBreaker)
            ops.Remaining.Remove(CrocusMission.Blackout);

        if (ops.Remaining.Count == 0)
        {
            foreach (var mission in ops.Sites.Keys)
            {
                if (mission != CrocusMission.Blackout || hasBreaker)
                    ops.Remaining.Add(mission);
            }
        }

        if (ops.Remaining.Count == 0)
        {
            QueueDel(ops.Target);
            ops.Target = null;
            RemComp<CrocusMapObjectiveComponent>(ops.Map);
            ops.NextCheck = ops.Deadline = roundEnd;
            UpdateMission(uid, ops);
            return;
        }

        var previous = ops.Mission;
        var deferPrevious = ops.Deadline != default && ops.Remaining.Count > 1 && ops.Remaining.Remove(previous);
        ops.Mission = RobustRandom.PickAndTake(ops.Remaining);
        if (deferPrevious)
            ops.Remaining.Add(previous);

        ops.Targets.Clear();
        ops.Targets.AddRange(ops.Sites[ops.Mission]);
        ops.Deadline = Timing.CurTime + ops.Duration;
        if (ops.Deadline > roundEnd)
            ops.Deadline = roundEnd;

        ops.Delivered = ops.Destroyed = 0;
        var stats = Comp<CrocusStatisticsComponent>(uid);
        stats.Tsf.HoldTime = stats.Pdv.HoldTime = TimeSpan.Zero;
        NextTarget(uid, ops);
    }

    private void NextTarget(EntityUid uid, CrocusOperationsComponent ops)
    {
        QueueDel(ops.Target);
        ops.Target = null;
        ops.Detonation = null;
        ops.OwnerTeam = null;
        ops.Contested = false;
        ops.NextCheck = ops.Mission is CrocusMission.Nanites or CrocusMission.Demolition
            ? ops.Deadline
            : Timing.CurTime + TimeSpan.FromSeconds(1);
        while (ops.Targets.Count > 0)
        {
            ops.Site = RobustRandom.PickAndTake(ops.Targets);
            if (!_levels.TryMapOffset(ops.Map, ops.Site.Level, out var map))
                continue;

            var target = SpawnAtPosition(ops.Relay, new EntityCoordinates(map.Owner, ops.Site.Position));
            ops.Target = target;
            RedirectSquads(ops);
            Comp<CrocusTargetComponent>(target).Rule = uid;
            var pointers = EntityQueryEnumerator<CrocusRelayTrackerComponent, PinpointerComponent>();
            while (pointers.MoveNext(out var pointer, out _, out var comp))
                _pinpointers.SetTarget(pointer, target, comp);

            var marker = EnsureComp<CrocusMapObjectiveComponent>(ops.Map);
            marker.Position = ops.Site.Position;
            marker.Level = ops.Site.Level;
            Dirty(ops.Map, marker);

            UpdateMission(uid, ops);
            ChatManager.DispatchServerAnnouncement(Orders(uid, ops));
            return;
        }

        RemComp<CrocusMapObjectiveComponent>(ops.Map);
        ops.NextCheck = ops.Deadline;
        UpdateMission(uid, ops);
        Log.Warning($"No available Crocus sites for {ops.Mission}.");
    }

    private bool IsCurrent(Entity<CrocusTargetComponent> target, [NotNullWhen(true)] out CrocusOperationsComponent? ops)
    {
        return TryComp(target.Comp.Rule, out ops) && target.Owner == ops.Target && Timing.CurTime < ops.Deadline &&
               GameTicker.RunLevel == GameRunLevel.InRound && HasComp<ActiveGameRuleComponent>(target.Comp.Rule);
    }

    private void OnDeliver(Entity<CrocusTargetComponent> ent, ref InteractUsingEvent args)
    {
        if (args.Handled || !IsCurrent(ent, out var ops) || ops.Mission != CrocusMission.Nanites ||
            !TryComp<CrocusDeploymentComponent>(args.User, out var soldier) || !_mob.IsAlive(args.User) ||
            MetaData(args.Used).EntityPrototype?.ID != ops.Canister.Id || EntityManager.IsQueuedForDeletion(args.Used) ||
            _hands.GetActiveItem(args.User) != args.Used)
            return;

        args.Handled = true;
        QueueDel(args.Used);
        Award(ops, soldier.Team, 1);
        ops.Delivered++;
        ChatManager.DispatchServerAnnouncement(Loc.GetString("crocus-delivery", ("team", Loc.GetString(soldier.Team.Name)),
            ("count", ops.Delivered), ("total", ops.ShipmentSize)));
        if (ops.Delivered >= ops.ShipmentSize)
            StartMission(ent.Comp.Rule, ops);
        else
            UpdateMission(ent.Comp.Rule, ops);
    }

    private bool TooLateToArm(EntityUid target, EntityUid user, CrocusOperationsComponent ops, TimeSpan armedAt)
    {
        if (ops.Mission != CrocusMission.Demolition || ops.Detonation != null || armedAt + ops.Fuse <= ops.Deadline)
            return false;

        _popup.PopupEntity(Loc.GetString("crocus-fuse-too-late"), target, user);
        return true;
    }

    private void OnActivate(Entity<CrocusTargetComponent> ent, ref ActivateInWorldEvent args)
    {
        if (args.Handled || !args.Complex || !IsCurrent(ent, out var ops) ||
            ops.Mission is CrocusMission.Nanites or CrocusMission.Occupation || ops.Detonation <= Timing.CurTime ||
            !TryComp<CrocusDeploymentComponent>(args.User, out var soldier) || !_mob.IsAlive(args.User) ||
            ops.OwnerTeam == soldier.Team)
            return;

        args.Handled = true;
        if (TooLateToArm(ent, args.User, ops, Timing.CurTime + ops.CaptureTime))
            return;

        _doAfter.TryStartDoAfter(new DoAfterArgs(EntityManager, args.User, ops.CaptureTime,
            new CrocusRelayEvent(), ent.Owner, ent.Owner)
        {
            MultiplyDelay = false,
            NeedHand = true,
            BreakOnMove = true,
            BreakOnDamage = true,
        });
    }

    private void OnCapture(Entity<CrocusTargetComponent> ent, ref CrocusRelayEvent args)
    {
        if (args.Cancelled || args.Handled || !IsCurrent(ent, out var ops) ||
            args.DoAfter.StartTime < ent.Comp.LastCapture || ops.Detonation <= Timing.CurTime ||
            !TryComp<CrocusDeploymentComponent>(args.User, out var soldier) || ops.OwnerTeam == soldier.Team ||
            !HasComp<ActorComponent>(args.User) || !_mob.IsAlive(args.User))
            return;

        args.Handled = true;
        if (TooLateToArm(ent, args.User, ops, Timing.CurTime))
            return;

        ent.Comp.LastCapture = Timing.CurTime;
        if (ops.Mission == CrocusMission.Demolition)
        {
            if (ops.Detonation != null)
            {
                ops.Detonation = null;
                ops.NextCheck = ops.Deadline;
                ops.OwnerTeam = null;
                UpdateMission(ent.Comp.Rule, ops);
                ChatManager.DispatchServerAnnouncement(Loc.GetString("crocus-disarmed", ("team", Loc.GetString(soldier.Team.Name))));
                return;
            }

            ops.NextCheck = Timing.CurTime + ops.Fuse;
            ops.Detonation = ops.NextCheck;
        }
        else if (ops.Mission == CrocusMission.Blackout)
        {
            if (!TryGetBreaker(ops, out var apc))
                return;

            if (apc.MainBreakerEnabled != (soldier.Team == Comp<CrocusStatisticsComponent>(ent.Comp.Rule).Tsf))
                _apc.ApcToggleBreaker(ops.Breaker, apc);
        }

        ops.OwnerTeam = soldier.Team;
        UpdateMission(ent.Comp.Rule, ops);
        ChatManager.DispatchServerAnnouncement(Status(ops));
    }

    private CrocusTeamTotals? OccupyingTeam(CrocusOperationsComponent ops)
    {
        var target = Transform(ops.Target!.Value);
        ops.Contested = false;
        CrocusTeamTotals? team = null;
        var soldiers = EntityQueryEnumerator<CrocusDeploymentComponent, ActorComponent, TransformComponent>();
        while (soldiers.MoveNext(out var uid, out var soldier, out _, out var xform))
        {
            if (xform.ParentUid != target.ParentUid ||
                (xform.LocalPosition - target.LocalPosition).LengthSquared() > ops.Radius * ops.Radius || !_mob.IsAlive(uid))
                continue;

            if (team != null && team != soldier.Team)
            {
                ops.Contested = true;
                return null;
            }

            team = soldier.Team;
        }

        return team;
    }

    protected override void ActiveTick(EntityUid uid, CrocusOperationsComponent ops, GameRuleComponent rule, float frameTime)
    {
        var now = Timing.CurTime;
        if (ops.Deadline == default || GameTicker.RunLevel != GameRunLevel.InRound)
            return;

        if (now >= ops.NextWave && ops.Target != null && now < ops.Deadline)
        {
            ops.NextWave = now + ops.WaveInterval;
            Reinforce(uid, ops);
        }

        if (ops.NextCheck > now && ops.Deadline > now && ops.EvacuationAt > now)
            return;

        if (now >= ops.EvacuationAt)
        {
            ops.EvacuationAt = TimeSpan.MaxValue;
            _civilians.CallEvacuation(uid);
        }

        if (ops.Target != null && ops.Mission == CrocusMission.Demolition && ops.Detonation <= now)
        {
            Award(ops, ops.OwnerTeam!, ops.DemolitionPoints);
            ops.Destroyed++;
            _explosions.TriggerExplosive(ops.Target.Value);
            ops.Target = null;
            if (ops.Targets.Count == 0 || now >= ops.Deadline)
                StartMission(uid, ops);
            else
                NextTarget(uid, ops);
            return;
        }

        if (ops.NextCheck <= now && ops.Target != null && ops.Mission is not (CrocusMission.Demolition or CrocusMission.Nanites))
        {
            var previous = ops.OwnerTeam;
            var contested = ops.Contested;
            var tick = TimeSpan.FromSeconds(1);
            ops.NextCheck += tick;
            if (ops.Mission == CrocusMission.Occupation)
                ops.OwnerTeam = OccupyingTeam(ops);
            else if (ops.Mission == CrocusMission.Blackout)
            {
                if (!TryGetBreaker(ops, out var apc))
                {
                    ChatManager.DispatchServerAnnouncement(Loc.GetString("crocus-breaker-lost"));
                    StartMission(uid, ops);
                    return;
                }

                if (ops.OwnerTeam != null)
                {
                    var stats = Comp<CrocusStatisticsComponent>(uid);
                    ops.OwnerTeam = apc.MainBreakerEnabled ? stats.Tsf : stats.Pdv;
                }
            }

            var changed = previous != ops.OwnerTeam || contested != ops.Contested;
            if (ops.OwnerTeam is { } team)
            {
                team.HoldTime += tick;
                if (team.HoldTime >= ops.HoldInterval)
                {
                    team.HoldTime -= ops.HoldInterval;
                    Award(ops, team, 1);
                    changed = true;
                }
            }

            if (changed && now < ops.Deadline)
                UpdateMission(uid, ops);
        }

        if (now >= ops.Deadline)
            StartMission(uid, ops);
    }

    private static void Award(CrocusOperationsComponent ops, CrocusTeamTotals team, int points)
    {
        team.Score += points;
        team.Objectives[ops.Mission] = team.Objectives.GetValueOrDefault(ops.Mission) + points;
    }

    protected override void Ended(EntityUid uid, CrocusOperationsComponent ops, GameRuleComponent rule, GameRuleEndedEvent args)
    {
        ops.MapLayers.Clear();
        ops.Viewers.Clear();
        CompOrNull<CrocusCivilianComponent>(uid)?.Viewers.Clear();
        var viewers = EntityQueryEnumerator<CrocusObjectivesComponent>();
        while (viewers.MoveNext(out var viewer, out _))
            RemCompDeferred<CrocusObjectivesComponent>(viewer);
        QueueDel(ops.Target);
        if (Exists(ops.Map))
            RemComp<CrocusMapObjectiveComponent>(ops.Map);
    }
}
