using System.Diagnostics.CodeAnalysis;
using Content.Server._CE.ZLevels.Core;
using Content.Server._NF.GameRule.Components;
using Content.Server.Explosion.EntitySystems;
using Content.Server.GameTicking;
using Content.Server.GameTicking.Rules;
using Content.Server.Pinpointer;
using Content.Server.Power.Components;
using Content.Server.Power.EntitySystems;
using Content.Server.Roles;
using Content.Server.Thief.Components;
using Content.Shared._Mono.Crocus;
using Content.Shared.DoAfter;
using Content.Shared.Examine;
using Content.Shared.GameTicking;
using Content.Shared.GameTicking.Components;
using Content.Shared.Hands.EntitySystems;
using Content.Shared.Interaction;
using Content.Shared.Mobs.Systems;
using Content.Shared.Pinpointer;
using Content.Shared.Roles;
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
    [Dependency] private SharedDoAfterSystem _doAfter = default!;
    [Dependency] private SharedHandsSystem _hands = default!;
    [Dependency] private SharedMapSystem _maps = default!;

    public override void Initialize()
    {
        base.Initialize();
        SubscribeLocalEvent<RoundStartedEvent>(OnStarted);
        SubscribeLocalEvent<PlayerSpawnCompleteEvent>(OnSpawn);
        SubscribeLocalEvent<MindRoleComponent, GetBriefingEvent>(OnBriefing);
        SubscribeLocalEvent<CrocusTargetComponent, ExaminedEvent>(OnExamined);
        SubscribeLocalEvent<CrocusTargetComponent, ActivateInWorldEvent>(OnActivate);
        SubscribeLocalEvent<CrocusTargetComponent, InteractUsingEvent>(OnDeliver);
        SubscribeLocalEvent<CrocusTargetComponent, CrocusRelayEvent>(OnCapture);
    }

    private void OnStarted(RoundStartedEvent args)
    {
        var rules = QueryActiveRules();
        if (!rules.MoveNext(out var uid, out _, out var ops, out _) ||
            !_maps.TryGetMap(GameTicker.DefaultMap, out var map) || !TryComp<MapGridComponent>(map, out var grid))
            return;

        ops.Map = map.Value;
        foreach (var id in _maps.GetAnchoredEntities(ops.Map, grid, ops.BreakerTile))
        {
            if (HasComp<ApcComponent>(id))
                ops.Breaker = id;
        }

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

    private void StartMission(EntityUid uid, CrocusOperationsComponent ops)
    {
        if (ops.Remaining.Count == 0)
            ops.Remaining.AddRange(ops.Sites.Keys);

        ops.Mission = RobustRandom.PickAndTake(ops.Remaining);
        ops.Targets.Clear();
        ops.Targets.AddRange(ops.Sites[ops.Mission]);
        ops.Deadline = Timing.CurTime + ops.Duration;
        ops.NextCheck = Timing.CurTime + TimeSpan.FromSeconds(1);
        ops.Delivered = 0;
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
        while (ops.Targets.Count > 0)
        {
            ops.Site = RobustRandom.PickAndTake(ops.Targets);
            if (!_levels.TryMapOffset(ops.Map, ops.Site.Level, out var map))
                continue;

            var target = SpawnAtPosition(ops.Relay, new EntityCoordinates(map.Owner, ops.Site.Position));
            ops.Target = target;
            Comp<CrocusTargetComponent>(target).Rule = uid;
            var pointers = EntityQueryEnumerator<PinpointerComponent>();
            while (pointers.MoveNext(out var pointer, out var comp))
            {
                if (comp.Component == "CrocusTarget")
                    _pinpointers.SetTarget(pointer, target, comp);
            }

            ChatManager.DispatchServerAnnouncement(Orders(uid, ops));
            return;
        }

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
    }

    private void OnActivate(Entity<CrocusTargetComponent> ent, ref ActivateInWorldEvent args)
    {
        if (args.Handled || !args.Complex || !IsCurrent(ent, out var ops) ||
            ops.Mission is CrocusMission.Nanites or CrocusMission.Occupation ||
            !TryComp<CrocusDeploymentComponent>(args.User, out var soldier) || !_mob.IsAlive(args.User) ||
            ops.OwnerTeam == soldier.Team)
            return;

        args.Handled = true;
        _doAfter.TryStartDoAfter(new DoAfterArgs(EntityManager, args.User, ops.CaptureTime,
            new CrocusRelayEvent(), ent.Owner, ent.Owner)
        {
            NeedHand = true,
            BreakOnMove = true,
            BreakOnDamage = true,
        });
    }

    private void OnCapture(Entity<CrocusTargetComponent> ent, ref CrocusRelayEvent args)
    {
        if (args.Cancelled || args.Handled || !IsCurrent(ent, out var ops) ||
            !TryComp<CrocusDeploymentComponent>(args.User, out var soldier) || !_mob.IsAlive(args.User) ||
            ops.OwnerTeam == soldier.Team)
            return;

        args.Handled = true;
        if (ops.Mission == CrocusMission.Demolition)
        {
            if (ops.Detonation != null)
            {
                ops.Detonation = null;
                ops.OwnerTeam = null;
                ChatManager.DispatchServerAnnouncement(Loc.GetString("crocus-disarmed", ("team", Loc.GetString(soldier.Team.Name))));
                return;
            }

            ops.Detonation = Timing.CurTime + ops.Fuse;
        }
        else if (ops.Mission == CrocusMission.Blackout && TryComp<ApcComponent>(ops.Breaker, out var apc))
        {
            if (apc.MainBreakerEnabled != (soldier.Team == Comp<CrocusStatisticsComponent>(ent.Comp.Rule).Tsf))
                _apc.ApcToggleBreaker(ops.Breaker, apc);
        }

        ops.OwnerTeam = soldier.Team;
        ChatManager.DispatchServerAnnouncement(Status(ops));
    }

    private CrocusTeamTotals? OccupyingTeam(CrocusOperationsComponent ops)
    {
        var target = Transform(ops.Target!.Value);
        CrocusTeamTotals? team = null;
        var soldiers = EntityQueryEnumerator<CrocusDeploymentComponent, ActorComponent, TransformComponent>();
        while (soldiers.MoveNext(out var uid, out var soldier, out _, out var xform))
        {
            if (xform.ParentUid != target.ParentUid ||
                (xform.LocalPosition - target.LocalPosition).LengthSquared() > ops.Radius * ops.Radius || !_mob.IsAlive(uid))
                continue;

            if (team != null && team != soldier.Team)
                return null;
            team = soldier.Team;
        }

        return team;
    }

    protected override void ActiveTick(EntityUid uid, CrocusOperationsComponent ops, GameRuleComponent rule, float frameTime)
    {
        var now = Timing.CurTime;
        if (ops.NextCheck > now || ops.Deadline == default || GameTicker.RunLevel != GameRunLevel.InRound)
            return;

        var tick = TimeSpan.FromSeconds(1);
        ops.NextCheck += tick;
        if (ops.Target != null && ops.Mission == CrocusMission.Demolition && ops.Detonation <= now && ops.Detonation <= ops.Deadline)
        {
            Award(ops, ops.OwnerTeam!, ops.DemolitionPoints);
            _explosions.TriggerExplosive(ops.Target.Value);
            ops.Target = null;
            if (ops.Targets.Count == 0)
                StartMission(uid, ops);
            else
                NextTarget(uid, ops);
            return;
        }

        if (ops.Target != null && ops.Mission is not (CrocusMission.Demolition or CrocusMission.Nanites))
        {
            if (ops.Mission == CrocusMission.Occupation)
                ops.OwnerTeam = OccupyingTeam(ops);
            else if (ops.Mission == CrocusMission.Blackout && ops.OwnerTeam != null && TryComp<ApcComponent>(ops.Breaker, out var apc))
            {
                var stats = Comp<CrocusStatisticsComponent>(uid);
                ops.OwnerTeam = apc.MainBreakerEnabled ? stats.Tsf : stats.Pdv;
            }

            if (ops.OwnerTeam is { } team)
            {
                team.HoldTime += tick;
                if (team.HoldTime >= ops.HoldInterval)
                {
                    team.HoldTime -= ops.HoldInterval;
                    Award(ops, team, 1);
                }
            }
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
        QueueDel(ops.Target);
    }
}
