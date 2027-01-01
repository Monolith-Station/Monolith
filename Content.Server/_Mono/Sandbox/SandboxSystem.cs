using System.Numerics;
using Content.Server._Mono.FireControl;
using Content.Server._Mono.Projectiles.TargetSeeking;
using Content.Server._Mono.Sensors;
using Content.Server._Mono.Ships.Systems;
using Content.Server.Administration.Logs;
using Content.Server.Explosion.EntitySystems;
using Content.Server.Power.EntitySystems;
using Content.Server.Weapons.Ranged.Systems;
using Content.Shared._Mono.Company;
using Content.Shared._Mono.Projectiles;
using Content.Shared._Mono.Sandbox;
using Content.Shared._Mono.Sensors;
using Content.Shared._Mono.Ships.Components;
using Content.Shared.Access.Components;
using Content.Shared.Access.Systems;
using Content.Shared.ActionBlocker;
using Content.Shared.Database;
using Content.Shared.Interaction;
using Content.Shared.Popups;
using Content.Shared.UserInterface;
using Content.Shared.Weapons.Ranged.Components;
using Content.Shared.Weapons.Ranged.Events;
using Robust.Server.GameObjects;
using Robust.Shared.Containers;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Robust.Shared.Player;
using Robust.Shared.Prototypes;
using Robust.Shared.Timing;

namespace Content.Server._Mono.Sandbox;

public sealed partial class SandboxSystem : EntitySystem
{
    [Dependency] private IPrototypeManager _prototypes = default!;
    [Dependency] private FireControlSystem _fire = default!;
    [Dependency] private CrewedShuttleSystem _crew = default!;
    [Dependency] private GunSystem _guns = default!;
    [Dependency] private ShipSensorsSystem _sensors = default!;
    [Dependency] private SharedTransformSystem _xform = default!;
    [Dependency] private UserInterfaceSystem _ui = default!;
    [Dependency] private IGameTiming _timing = default!;
    [Dependency] private IAdminLogManager _log = default!;
    [Dependency] private PowerReceiverSystem _power = default!;
    [Dependency] private ActionBlockerSystem _blocker = default!;
    [Dependency] private SharedInteractionSystem _interaction = default!;
    [Dependency] private AccessReaderSystem _access = default!;
    [Dependency] private TriggerSystem _trigger = default!;

    [Dependency] private SharedPopupSystem _popup = default!;
    private const SandboxUiKey Key = SandboxUiKey.Key;
    private HashSet<EntityUid> _pendingLaunchers = new();
    private HashSet<EntityUid> _launcherChanges = new();
    private (EntityUid Launcher, SandboxRound Round, SandboxFlight Flight)? _launch;

    public override void Initialize()
    {
        base.Initialize();
        Subs.BuiEvents<SandboxPlannerComponent>(Key, subs =>
        {
            subs.Event<BoundUIOpenedEvent>(OnOpen);
            subs.Event<SandboxCommand>(OnCommand);
            subs.Event<SandboxAim>(OnAim);
        });
        SubscribeLocalEvent<SandboxLauncherComponent, MapInitEvent>(OnLauncherInit);
        SubscribeLocalEvent<SandboxLauncherComponent, AnchorStateChangedEvent>(OnLauncherAnchor);
        SubscribeLocalEvent<SandboxLauncherComponent, TakeAmmoEvent>(OnTakeAmmo, before: [_guns.GetType()]);
        SubscribeLocalEvent<SandboxLauncherComponent, EntInsertedIntoContainerMessage>(OnLoadChanged);
        SubscribeLocalEvent<SandboxLauncherComponent, EntRemovedFromContainerMessage>(OnLoadChanged);
        SubscribeLocalEvent<SandboxPlannerComponent, ComponentShutdown>(OnPlannerShutdown);
        SubscribeLocalEvent<SandboxMissileComponent, ComponentShutdown>(OnShutdown);
        SubscribeLocalEvent<SandboxMissileComponent, EntityStartedBeingSeekedTargetEvent>(OnThreat);
    }

    private void OnLauncherInit(Entity<SandboxLauncherComponent> ent, ref MapInitEvent args) => _pendingLaunchers.Add(ent);

    private void OnLauncherAnchor(Entity<SandboxLauncherComponent> ent, ref AnchorStateChangedEvent args)
    {
        _pendingLaunchers.Add(ent);
        if (args.Transform.GridUid is { } grid)
            LaunchersChanged(grid);
    }

    private void OnTakeAmmo(EntityUid uid, SandboxLauncherComponent component, TakeAmmoEvent args)
    {
        if (args.WillBeFired && args.Shots == 1)
            _guns.SelectSandboxRound(uid, _launch is { } launch && launch.Launcher == uid ? launch.Round : SandboxRound.Legacy);
    }

    private void OnLoadChanged(EntityUid uid, SandboxLauncherComponent component, ContainerModifiedMessage args)
    {
        if (Transform(uid).GridUid is { } grid)
            LaunchersChanged(grid);
    }

    internal void LaunchersChanged(EntityUid grid) => _launcherChanges.Add(grid);

    private bool Authorized(Entity<SandboxPlannerComponent> console, EntityUid actor, out EntityUid host)
    {
        host = default;
        if (TerminatingOrDeleted(actor) || EntityManager.IsQueuedForDeletion(console.Owner) ||
            !_ui.IsUiOpen(console.Owner, Key, actor) || !TryComp<ActivatableUIComponent>(console, out var ui) ||
            ui.CurrentSingleUser != actor || !TryComp<ActorComponent>(actor, out var player) || player.PlayerSession.AttachedEntity != actor ||
            Transform(console) is not { Anchored: true, GridUid: { } grid } || Transform(actor).GridUid != grid ||
            !_power.IsPowered(console.Owner) || !_blocker.CanComplexInteract(actor) || !_blocker.CanInteract(actor, console) ||
            !_interaction.InRangeUnobstructed(actor, console.Owner) ||
            HasComp<AccessReaderComponent>(console) && !_access.IsAllowed(actor, console) ||
            HasComp<CrewedShuttleComponent>(grid) && !HasComp<AdvancedPilotComponent>(actor) && _crew.AnyShuttleConsoleActiveByPlayer(grid, actor))
            return false;
        host = grid;
        return true;
    }

    private bool Server(EntityUid host, out Entity<FireControlServerComponent> server)
    {
        server = default;
        if (!_fire.CanFireWeapons(host) || !TryComp<FireControlGridComponent>(host, out var grid) ||
            grid.ControllingServer is not { } uid || !TryComp<FireControlServerComponent>(uid, out var comp) ||
            comp.ConnectedGrid != host || Transform(uid).GridUid != host || !_power.IsPowered(uid))
            return false;
        server = (uid, comp);
        return true;
    }

    private bool Tube(EntityUid uid, SandboxPlannerComponent planner, Entity<FireControlServerComponent> server, out SandboxTube tube)
    {
        tube = default;
        if (!server.Comp.Controlled.Contains(uid) || !TryComp<FireControllableComponent>(uid, out var control) ||
            control.ControllingServer != server.Owner || !TryComp<GunComponent>(uid, out var gun) ||
            MetaData(uid).EntityPrototype?.ID != planner.Launcher.Id || !Transform(uid).Anchored ||
            Transform(uid).GridUid != server.Comp.ConnectedGrid || !_power.IsPowered(uid))
            return false;
        var next = gun.NextFire > control.NextFire ? gun.NextFire : control.NextFire;
        if (next > _timing.CurTime && next < planner.NextUpdate)
            planner.NextUpdate = next;
        var (first, second) = _guns.SandboxLoad(uid);
        tube = new SandboxTube(GetNetEntity(uid), first, second,
            Math.Max(0, (int)Math.Ceiling((next - _timing.CurTime).TotalSeconds)));
        return true;
    }

    private void OnPlannerShutdown(Entity<SandboxPlannerComponent> ent, ref ComponentShutdown args)
    {
        foreach (var uid in ent.Comp.Missiles)
        {
            if (TryComp<SandboxMissileComponent>(uid, out var missile) && missile.Holding)
                QueueDel(uid);
        }
    }

    private void OnOpen(Entity<SandboxPlannerComponent> ent, ref BoundUIOpenedEvent args)
    {
        ent.Comp.Revision++;
        ent.Comp.NextUpdate = TimeSpan.Zero;
    }

    public override void Update(float frameTime)
    {
        foreach (var launcher in _pendingLaunchers)
            _fire.RefreshSandboxLauncher(launcher);
        _pendingLaunchers.Clear();
        var updated = _missions.Count > 0 && _timing.CurTime >= _nextProcessing;
        if (updated)
        {
            UpdateProcessing();
            _nextProcessing = _timing.CurTime + _missions[0].Refresh;
        }
        var planners = EntityQueryEnumerator<SandboxPlannerComponent>();
        while (planners.MoveNext(out var uid, out var planner))
        {
            if (_timing.CurTime < planner.NextUpdate && (_launcherChanges.Count == 0 ||
                Transform(uid).GridUid is not { } host || !_launcherChanges.Contains(host)))
                continue;
            if (!_ui.IsUiOpen(uid, Key))
                continue;
            planner.NextUpdate = _timing.CurTime + planner.Refresh;
            if (!TryComp<ActivatableUIComponent>(uid, out var ui) || ui.CurrentSingleUser is not { } actor ||
                !Authorized((uid, planner), actor, out var grid))
            {
                _ui.CloseUi(uid, Key);
                continue;
            }
            if (!updated)
            {
                UpdateProcessing();
                updated = true;
                _nextProcessing = _timing.CurTime + planner.Refresh;
            }
            Refresh((uid, planner), grid, actor);
        }
        _launcherChanges.Clear();
    }

    private void Refresh(Entity<SandboxPlannerComponent> console, EntityUid host, EntityUid actor)
    {
        var planner = console.Comp;
        var origin = _xform.GetWorldPosition(host);
        var tubes = new List<SandboxTube>();
        var tracks = new List<SandboxTrack>();
        var missiles = new List<SandboxContact>();
        var online = Server(host, out var server);
        if (online)
        {
            foreach (var weapon in server.Comp.Controlled)
            {
                if (Tube(weapon, planner, server, out var tube))
                    tubes.Add(tube);
            }
            tubes.Sort(static (a, b) => a.Id.Id.CompareTo(b.Id.Id));
        }
        if (TryComp<GridSensorsComponent>(host, out var sensors))
        {
            foreach (var (net, contact) in sensors.Contacts)
            {
                if (!Visible(host, net, sensors, out var grid) || !InRange(origin, contact.WorldPosition, planner.Range))
                    continue;
                tracks.Add(new SandboxTrack(net, contact.WorldPosition, contact.Designation, _sensors.HasSandboxLock(host, grid)));
                if (tracks.Count == 128)
                    break;
            }
        }
        foreach (var uid in planner.Missiles)
        {
            if (!Controlled(console, host, uid, out var missile) || !TryComp<TargetGuidedComponent>(uid, out var guided))
                continue;
            NetEntity? target = null;
            if (missile.Target is { } t && Exists(t) && sensors != null && Visible(host, GetNetEntity(t), sensors, out _))
                target = GetNetEntity(t);
            missiles.Add(new SandboxContact(GetNetEntity(uid), missile.Flight!.Number, missile.Round, missile.Mode,
                missile.Phase, _xform.GetWorldPosition(uid), target, (int)Math.Ceiling(guided.MaxLifetime - guided.CurrentLifetime),
                missile.Countermeasures, missile.Load, missile.Flight.Offline, missile.FlareUntil > _timing.CurTime));
        }
        _ui.ServerSendUiMessage(console.Owner, Key, new SandboxState(planner.Revision, origin, planner.Range, online,
            tubes.ToArray(), tracks.ToArray(), missiles.ToArray(), planner.Costs, _capacity.GetValueOrDefault(host),
            _load.GetValueOrDefault(host)), actor);
    }

    private static bool InRange(Vector2 origin, Vector2 point, float range) =>
        float.IsFinite(point.X) && float.IsFinite(point.Y) && Vector2.DistanceSquared(origin, point) <= range * range;

    private bool Visible(EntityUid host, NetEntity net, GridSensorsComponent sensors, out EntityUid grid)
    {
        grid = default;
        if (!sensors.Contacts.TryGetValue(net, out var contact) || (contact.Flags & (SensorContactFlags.Lost | SensorContactFlags.Decoy)) != 0 ||
            !TryGetEntity(net, out var uid) || uid == host || !HasComp<MapGridComponent>(uid) ||
            Transform(uid.Value).MapID != Transform(host).MapID)
            return false;
        grid = uid.Value;
        return true;
    }

    private bool Controlled(Entity<SandboxPlannerComponent> ent, EntityUid host, EntityUid uid, out SandboxMissileComponent missile)
    {
        missile = default!;
        if (!ent.Comp.Missiles.Contains(uid) || !TryComp<SandboxMissileComponent>(uid, out var comp) ||
            EntityManager.IsQueuedForDeletion(uid) || comp.Flight is not { } flight || flight.Console != ent.Owner ||
            flight.Host != host || Transform(uid).MapID != flight.Map || Transform(host).MapID != flight.Map)
            return false;
        missile = comp;
        return true;
    }

    private bool ValidPlan(EntityUid host, SandboxPlan? plan, float range)
    {
        var origin = _xform.GetWorldPosition(host);
        if (plan == null || !Enum.IsDefined(plan.Mode) || !InRange(origin, plan.Aim, range) ||
            plan.Route is not { Length: <= SandboxPlan.MaxPoints } || plan.Tracks is not { Length: <= SandboxPlan.MaxTracks })
            return false;
        foreach (var point in plan.Route)
        {
            if (!InRange(origin, point, range))
                return false;
        }
        if (plan.Company is { } company && (plan.Mode == SandboxMode.Cursor || company is "None" or { Length: > 128 } ||
            !_prototypes.HasIndex<CompanyPrototype>(company)))
            return false;
        if (plan.Tracks.Length == 0 && plan.Mode != SandboxMode.SemiActive)
            return true;
        if (!TryComp<GridSensorsComponent>(host, out var sensors))
            return false;
        var locked = false;
        for (var i = 0; i < plan.Tracks.Length; i++)
        {
            var track = plan.Tracks[i];
            if (plan.Mode == SandboxMode.Cursor || track.Min < 1 || track.Max > SandboxPlan.MaxSalvo || track.Min > track.Max ||
                !Visible(host, track.Id, sensors, out var grid) || !InRange(origin, sensors.Contacts[track.Id].WorldPosition, range))
                return false;
            for (var j = 0; j < i; j++)
            {
                if (plan.Tracks[j].Id == track.Id)
                    return false;
            }
            if (plan.Mode == SandboxMode.SemiActive && _sensors.HasSandboxLock(host, grid))
                locked = true;
        }
        if (plan.Mode != SandboxMode.SemiActive || locked)
            return true;
        if (plan.Tracks.Length == 0)
        {
            foreach (var net in sensors.Contacts.Keys)
            {
                if (Visible(host, net, sensors, out var grid) && _sensors.HasSandboxLock(host, grid))
                    return true;
            }
        }
        return false;
    }

    private void OnAim(Entity<SandboxPlannerComponent> ent, ref SandboxAim args)
    {
        if (_timing.CurTime < ent.Comp.NextAim || !Authorized(ent, args.Actor, out var host) ||
            !_fire.CanFireWeapons(host) || !InRange(_xform.GetWorldPosition(host), args.Point, ent.Comp.Range))
            return;
        ent.Comp.NextAim = _timing.CurTime + ent.Comp.AimInterval;
        foreach (var uid in ent.Comp.Missiles)
        {
            if (Controlled(ent, host, uid, out var missile) && missile.Mode == SandboxMode.Cursor &&
                missile.Flight is { Offline: false } flight && flight.Number == args.Flight)
            {
                flight.Aim = args.Point;
                break;
            }
        }
    }

    private void OnCommand(Entity<SandboxPlannerComponent> ent, ref SandboxCommand args)
    {
        if (args.Revision != ent.Comp.Revision || !Enum.IsDefined(args.Order) || _timing.CurTime < ent.Comp.NextCommand ||
            args.Selection is not { Length: > 0 and <= SandboxPlan.MaxSalvo } || !Authorized(ent, args.Actor, out var host) ||
            !_fire.CanFireWeapons(host) || Transform(host).MapUid is not { } map)
            return;
        ent.Comp.NextCommand = _timing.CurTime + ent.Comp.CommandInterval;
        var launching = args.Order == SandboxOrder.Launch;
        if ((launching || args.Order == SandboxOrder.Retask) && !ValidPlan(host, args.Plan, ent.Comp.Range))
            return;
        if (launching && (args.Rounds == null || args.Rounds.Length != args.Selection.Length ||
            ent.Comp.Missiles.Count + args.Selection.Length > ent.Comp.MaxActive))
            return;
        Entity<FireControlServerComponent> server = default;
        if (launching && !Server(host, out server))
            return;
        var selection = new List<EntityUid>(args.Selection.Length);
        for (var i = 0; i < args.Selection.Length; i++)
        {
            if (!TryGetEntity(args.Selection[i], out var uid) || selection.Contains(uid.Value))
                return;
            if (launching)
            {
                if (!Tube(uid.Value, ent.Comp, server, out var tube) || !tube.CanLaunch(args.Rounds[i]))
                    return;
            }
            else if (!Controlled(ent, host, uid.Value, out var controlled))
                return;
            else if (args.Order == SandboxOrder.Hold && !controlled.Phase.CanStop())
                continue;
            selection.Add(uid.Value);
        }
        if (selection.Count == 0)
            return;
        SandboxFlight? flight = null;
        if (launching || args.Order == SandboxOrder.Retask)
        {
            if (!CanProcess(host, ent.Comp.Costs, args.Plan!, selection, launching ? args.Rounds : null, out var cost))
            {
                ent.Comp.NextUpdate = TimeSpan.Zero;
                return;
            }
            flight = new SandboxFlight(ent.Owner, host, Transform(host).MapID, ++ent.Comp.NextFlight, args.Plan!,
                cost, ent.Comp.Costs, ent.Comp.Refresh);
            if (!Allocate(flight, selection.Count))
            {
                _popup.PopupEntity(Loc.GetString("sandbox-no-assignment"), ent, args.Actor);
                return;
            }
        }
        if (args.Order is SandboxOrder.Resume or SandboxOrder.Attack)
        {
            UpdateProcessing();
            foreach (var uid in selection)
            {
                if (Comp<SandboxMissileComponent>(uid).Flight!.Offline)
                    return;
            }
        }
        ent.Comp.Revision++;
        ent.Comp.NextUpdate = TimeSpan.Zero;
        for (var i = 0; i < selection.Count; i++)
        {
            var uid = selection[i];
            if (launching)
            {
                var plan = flight!.Plan;
                var point = plan.Route.Length == 0 ? plan.Aim : plan.Route[0];
                _launch = (uid, args.Rounds[i], flight);
                try
                {
                    _fire.AttemptFire(uid, uid, new EntityCoordinates(map, point), sandbox: true);
                }
                finally
                {
                    _launch = null;
                }
                continue;
            }
            var missile = Comp<SandboxMissileComponent>(uid);
            switch (args.Order)
            {
                case SandboxOrder.Retask:
                    Assign(uid, missile, flight!);
                    break;
                case SandboxOrder.Hold:
                case SandboxOrder.Resume:
                    Hold(uid, missile, args.Order == SandboxOrder.Hold);
                    break;
                case SandboxOrder.Attack:
                    Hold(uid, missile, false);
                    missile.Released = true;
                    break;
                case SandboxOrder.Destroy:
                    _trigger.Trigger(uid, args.Actor);
                    QueueDel(uid);
                    break;
            }
        }
        if (flight is { Members.Count: > 0, Plan.Tracks.Length: > 0 })
        {
            if (flight.Members.Count == selection.Count || Allocate(flight, flight.Members.Count))
                AssignTargets(flight);
            else
            {
                foreach (var uid in flight.Members)
                    Hold(uid, Comp<SandboxMissileComponent>(uid), true);
            }
        }
        _log.Add(LogType.ShipgunFired, LogImpact.High,
            $"{ToPrettyString(args.Actor):user} ordered Sandbox {args.Order} on {ToPrettyString(host):entity}, {selection.Count} selected, {flight?.Members.Count ?? 0} assigned");
    }

    internal bool TryAssign(EntityUid weapon, EntityUid uid)
    {
        if (_launch is not { } launch || launch.Launcher != weapon || !TryComp<SandboxMissileComponent>(uid, out var missile) ||
            !TryComp<SandboxPlannerComponent>(launch.Flight.Console, out var planner))
            return false;
        planner.Missiles.Add(uid);
        missile.Round = launch.Round;
        var seeker = EnsureComp<TargetSeekingComponent>(uid);
        seeker.SeekingDisabled = true;
        seeker.ArcLines = false;
        Assign(uid, missile, launch.Flight);
        return true;
    }

    private void Assign(EntityUid uid, SandboxMissileComponent missile, SandboxFlight flight)
    {
        if (missile.Flight is { } previous)
            RemoveMember(previous, uid, missile);
        missile.Flight = flight;
        if (flight.Members.Count == 0)
            _missions.Add(flight);
        missile.Load = flight.PerMissile + flight.Costs.Defense(missile.Round);
        flight.Load += missile.Load;
        missile.Slot = flight.Members.Count;
        flight.Members.Add(uid);
        missile.Assigned = null;
        missile.Target = null;
        missile.Mode = flight.Plan.Mode;
        missile.Waypoint = 0;
        missile.Released = false;
        missile.Interference = false;
        missile.Blind = false;
        missile.Tracking = false;
        missile.Spread = 0;
        _seeking.SetSeekerTarget((uid, Comp<TargetSeekingComponent>(uid)), null);
    }

    private bool Allocate(SandboxFlight flight, int count)
    {
        var tracks = flight.Plan.Tracks;
        if (tracks.Length == 0)
            return true;
        var unavailable = 0;
        for (var i = 0; i < tracks.Length; i++)
        {
            if (!TryGetEntity(tracks[i].Id, out var target) || !_sensors.MatchesSandboxCompany(flight, target.Value, false) ||
                flight.Plan.Mode == SandboxMode.SemiActive && !_sensors.HasSandboxLock(flight.Host, target.Value))
                unavailable |= 1 << i;
        }
        return SandboxTarget.TryAllocate(tracks, count, unavailable, flight.Counts);
    }

    private void AssignTargets(SandboxFlight flight)
    {
        var sensors = Comp<GridSensorsComponent>(flight.Host);
        var slot = 0;
        for (var i = 0; i < flight.Plan.Tracks.Length; i++)
        {
            var net = flight.Plan.Tracks[i].Id;
            if (flight.Counts[i] == 0)
                continue;
            var target = GetEntity(net);
            var contact = sensors.Contacts[net];
            var velocity = TryComp<Robust.Shared.Physics.Components.PhysicsComponent>(target, out var body)
                ? body.LinearVelocity : Vector2.Zero;
            for (var rank = 0; rank < flight.Counts[i]; rank++)
            {
                var missile = Comp<SandboxMissileComponent>(flight.Members[slot++]);
                missile.Assigned = target;
                missile.Rank = rank;
                missile.GroupSize = flight.Counts[i];
                if (missile.Mode != SandboxMode.Passive || (contact.Flags & SensorContactFlags.PassiveRadar) != 0)
                    missile.Target = target;
                missile.LastPoint = contact.WorldPosition;
                missile.LastSeen = contact.LastSeen;
                missile.LastVelocity = velocity;
            }
        }
    }
}
