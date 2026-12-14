using System.Linq;
using Content.Server.Administration;
using Content.Server.Administration.Managers;
using Content.Server.EUI;
using Content.Server.GameTicking;
using Content.Server.Mind;
using Content.Server.Station.Systems;
using Content.Shared._Mono.Testhost;
using Content.Shared.Administration;
using Content.Shared.Buckle;
using Content.Shared.Eui;
using Content.Shared.Ghost;
using Content.Shared.Roles;
using Content.Shared.Roles.Jobs;
using Robust.Shared.Console;
using Robust.Shared.Containers;
using Robust.Shared.EntitySerialization.Systems;
using Robust.Shared.Map;
using Robust.Shared.Network;
using Robust.Shared.Player;
using Robust.Shared.Timing;
using Robust.Shared.Utility;

namespace Content.Server._Mono.Testhost;

[AdminCommand(AdminFlags.Debug)]
public sealed class TesthostAdminCommand : LocalizedEntityCommands
{
    public override string Command => "pzntest_admin";

    public override void Execute(IConsoleShell shell, string argStr, string[] args)
    {
        if (shell.Player is not { } player)
        {
            shell.WriteError(Loc.GetString("shell-cannot-run-command-from-server"));
            return;
        }

        EntityManager.System<TesthostSystem>().Open(player, admin: true);
    }
}

public sealed partial class TesthostSystem : EntitySystem
{
    [Dependency] private readonly EuiManager _eui = default!;
    [Dependency] private IAdminManager _admins = default!;
    [Dependency] private readonly IGameTiming _timing = default!;
    [Dependency] private readonly MapLoaderSystem _loader = default!;
    [Dependency] private readonly GameTicker _ticker = default!;
    [Dependency] private readonly MindSystem _minds = default!;
    [Dependency] private readonly SharedJobSystem _jobs = default!;
    [Dependency] private readonly SharedRoleSystem _roles = default!;
    [Dependency] private readonly StationSpawningSystem _spawning = default!;
    [Dependency] private readonly SharedBuckleSystem _buckle = default!;
    [Dependency] private readonly SharedContainerSystem _containers = default!;
    [Dependency] private readonly SharedTransformSystem _transform = default!;

    private static readonly ResPath TestShip = new("/SharedMaps/_Mono/Shuttles/testship.yml");
    private readonly Dictionary<(ICommonSession Player, bool Admin), TesthostEui> _windows = new();
    private readonly Dictionary<NetUserId, TimeSpan> _shipCooldowns = new();
    private readonly Queue<float> _history = new(TesthostState.HistorySize);
    private float[] _samples = [];
    private TesthostPlanet[] _planets = [];
    private TimeSpan? _sampleStart;
    private int _ticks;

    public void Open(ICommonSession player, bool admin)
    {
        if (admin && !_admins.HasAdminFlag(player, AdminFlags.Debug))
            return;

        var window = new TesthostEui(this, admin);
        if (!_windows.TryAdd((player, admin), window))
            return;

        if (admin)
            _planets = GetPlanets();
        _eui.OpenEui(window, player);
    }

    public override void Update(float frameTime)
    {
        var now = _timing.RealTime;
        CheckTickTime(now);
        if (_sampleStart is not { } sampleStart)
        {
            _sampleStart = now;
            return;
        }

        _ticks++;
        var elapsed = (now - sampleStart).TotalSeconds;
        if (elapsed < 1)
            return;

        if (_history.Count == TesthostState.HistorySize)
            _history.Dequeue();

        _history.Enqueue((float) (_ticks / elapsed));
        if (_windows.Count > 0)
            _samples = _history.ToArray();
        if (_windows.Keys.Any(key => key.Admin))
            _planets = GetPlanets();

        _sampleStart = now;
        _ticks = 0;
        foreach (var window in _windows.Values)
            window.StateDirty();
    }

    private int Cooldown(ICommonSession player) =>
        Math.Max(0, (int) Math.Ceiling((_shipCooldowns.GetValueOrDefault(player.UserId) - _timing.RealTime).TotalSeconds));

    private string SpawnShip(ICommonSession player, MapCoordinates position)
    {
        var cooldown = Cooldown(player);
        if (cooldown > 0)
            return Loc.GetString("testhost-ship-cooldown", ("seconds", cooldown));

        _shipCooldowns[player.UserId] = _timing.RealTime + TimeSpan.FromSeconds(60);
        try
        {
            if (_loader.TryLoadGrid(position.MapId, TestShip, out _, offset: position.Position))
                return string.Empty;
        }
        catch (Exception exception)
        {
            Log.Error($"Failed to spawn the test ship: {exception}");
        }

        return Loc.GetString("testhost-ship-failed");
    }

    private string Respawn(ICommonSession player, EntityUid ghost)
    {
        if (!HasComp<GhostComponent>(ghost))
            return Loc.GetString("testhost-ghost-only");

        _minds.TryGetMind(player, out var oldMindId, out var oldMind);
        _jobs.MindTryGetJobId(oldMindId, out var previousJob);
        var job = previousJob ?? "Contractor";
        var profile = _ticker.GetPlayerProfile(player);
        var body = _spawning.SpawnPlayerMob(Transform(ghost).Coordinates, job, profile, station: null, session: player);

        if (oldMind != null)
        {
            _minds.TransferTo(oldMindId, null, ghostCheckOverride: true, createGhost: false, mind: oldMind);
            _minds.SetUserId(oldMindId, null, oldMind);
        }

        var (mindId, mind) = _minds.CreateMind(player.UserId, profile.Name);
        _minds.SetUserId(mindId, player.UserId, mind);
        _minds.TransferTo(mindId, body, mind: mind);
        _roles.MindAddJobRole(mindId, mind, silent: true, jobPrototype: job.Id);
        return string.Empty;
    }

    private string PerformAdminAction(ICommonSession player, TesthostRequest request)
    {
        if (player.AttachedEntity is not { } entity || TerminatingOrDeleted(entity))
            return Loc.GetString("testhost-no-position");

        var position = _transform.GetMapCoordinates(entity);
        if (position.MapId == MapId.Nullspace || TerminatingOrDeleted(Transform(entity).MapUid))
            return Loc.GetString("testhost-no-position");

        return request.Action switch
        {
            TesthostAction.SpawnShip => SpawnShip(player, position),
            TesthostAction.Respawn => Respawn(player, entity),
            TesthostAction.JumpToPlanet => JumpToPlanet(entity, request.Planet),
            _ => string.Empty,
        };
    }

    private sealed class TesthostEui(TesthostSystem system, bool admin) : BaseEui
    {
        private string _feedback = string.Empty;

        public override void Opened()
        {
            if (admin)
                system._admins.OnPermsChanged += OnPermsChanged;
            system._samples = system._history.ToArray();
            StateDirty();
        }

        public override void Closed()
        {
            system._admins.OnPermsChanged -= OnPermsChanged;
            system._windows.Remove((Player, admin));
        }

        private void OnPermsChanged(AdminPermsChangedEventArgs args)
        {
            if (args.Player == Player && !system._admins.HasAdminFlag(Player, AdminFlags.Debug))
                Close();
        }

        public override EuiStateBase GetNewState() => new TesthostState(
            system._samples,
            system._timing.TickRate,
            admin ? system.Cooldown(Player) : 0,
            system.HasComp<GhostComponent>(Player.AttachedEntity),
            _feedback,
            admin ? system._planets : [],
            admin,
            system.Remaining(Player, false),
            system.Remaining(Player, true));

        public override void HandleMessage(EuiMessageBase msg)
        {
            base.HandleMessage(msg);
            if (msg is not TesthostRequest request || admin && !system._admins.HasAdminFlag(Player, AdminFlags.Debug))
                return;

            if (!admin)
            {
                var success = system.TryPlayerAction(Player, request.Action);
                SendMessage(new TesthostResult(request.Action, success));
                if (success)
                    StateDirty();
                return;
            }

            var feedback = system.PerformAdminAction(Player, request);
            if (feedback.Length > 0 && feedback == _feedback)
                return;

            _feedback = feedback;
            StateDirty();
        }
    }
}
