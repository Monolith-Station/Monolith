using System.Numerics;
using Content.Server._Mono.NPC.HTN;
using Content.Server.Shuttles.Components;
using Content.Server.Warps;
using Content.Shared._Crescent.DroneControl;
using Content.Shared._Mono.Administration;
using Content.Shared._NF.Shipyard.Prototypes;
using Content.Shared.Buckle;
using Content.Shared.GameTicking;
using Robust.Server.Player;
using Robust.Shared.Containers;
using Robust.Shared.EntitySerialization.Systems;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Robust.Shared.Network;
using Robust.Shared.Physics.Components;
using Robust.Shared.Physics.Systems;
using Robust.Shared.Player;
using Robust.Shared.Prototypes;
using Robust.Shared.Timing;

namespace Content.Server._Mono.Administration;

public sealed partial class ShipBattleSystem : EntitySystem
{
    [Dependency] private MapLoaderSystem _loader = default!;
    [Dependency] private SharedMapSystem _maps = default!;
    [Dependency] private SharedTransformSystem _transform = default!;
    [Dependency] private SharedPhysicsSystem _physics = default!;
    [Dependency] private SharedBuckleSystem _buckle = default!;
    [Dependency] private SharedContainerSystem _containers = default!;
    [Dependency] private IPrototypeManager _prototypes = default!;
    [Dependency] private IPlayerManager _players = default!;
    [Dependency] private MetaDataSystem _metadata = default!;

    [Dependency] private IGameTiming _timing = default!;

    private Dictionary<NetUserId, (EntityUid Map, EntityCoordinates Return)> _battles = new();
    private List<Arrival> _pending = new();

    private record struct Arrival(EntityUid Map, EntityUid PlayerGrid, TimeSpan Due, VesselPrototype Ship,
        string Core, int Range, Angle Bearing);

    public override void Initialize()
    {
        base.Initialize();
        SubscribeLocalEvent<RoundRestartCleanupEvent>(_ =>
        {
            _battles.Clear();
            _pending.Clear();
        });
    }

    public string? Start(ICommonSession host, StartShipBattle request)
    {
        if (host.AttachedEntity is not { } player || _containers.IsEntityInContainer(player))
            return Loc.GetString("ship-battle-join");

        if (request.Enemies.Count is < 1 or > StartShipBattle.MaxEnemies ||
            !_prototypes.TryIndex<VesselPrototype>(request.PlayerShip, out var vessel))
            return Loc.GetString("ship-battle-select");

        foreach (var (ship, core, delay, range) in request.Enemies)
        {
            if (delay is < 0 or > StartShipBattle.MaxDelay || range is < StartShipBattle.MinRange or > StartShipBattle.MaxRange)
                return StartShipBattle.BoundsMessage();

            if (!_prototypes.HasIndex<VesselPrototype>(ship) ||
                !_prototypes.TryIndex<EntityPrototype>(core, out var proto) || !StartShipBattle.IsCore(_prototypes, proto))
                return Loc.GetString("ship-battle-invalid");
        }

        var xform = Transform(player);
        var origin = _transform.WithEntityId(xform.Coordinates, xform.GridUid ?? xform.MapUid ?? xform.ParentUid);
        var replacing = _battles.TryGetValue(host.UserId, out var old) && !TerminatingOrDeleted(old.Map);
        if (replacing)
        {
            if (Occupied(old.Map, player))
                return Loc.GetString("ship-battle-occupied");
            if (xform.MapUid == old.Map)
                origin = old.Return;
        }

        var map = _maps.CreateMap(out var mapId);
        try
        {
            _metadata.SetEntityName(map, Loc.GetString("ship-battle-map", ("host", host.Name)));
            var spawn = LoadShip(mapId, vessel, Vector2.Zero, Angle.Zero, null);
            for (var i = 0; i < request.Enemies.Count; i++)
            {
                var (ship, core, delay, range) = request.Enemies[i];
                var bearing = Angle.FromDegrees((i - (request.Enemies.Count - 1) / 2f) * 30f);
                var arrival = new Arrival(map, spawn.EntityId, _timing.CurTime + TimeSpan.FromSeconds(delay),
                    _prototypes.Index<VesselPrototype>(ship), core, range, bearing);
                if (delay == 0)
                    SpawnEnemy(arrival);
                else
                    _pending.Add(arrival);
            }

            Move(player, spawn);
        }
        catch (Exception e)
        {
            DeleteBattle(map);
            Log.Error($"Ship battle setup failed: {e}");
            return Loc.GetString("ship-battle-load-error");
        }

        if (replacing)
            DeleteBattle(old.Map);
        _battles[host.UserId] = (map, origin);
        return null;
    }

    public string? End(ICommonSession host)
    {
        if (!_battles.TryGetValue(host.UserId, out var battle) || TerminatingOrDeleted(battle.Map))
            return Loc.GetString("ship-battle-none");
        if (Occupied(battle.Map, host.AttachedEntity))
            return Loc.GetString("ship-battle-occupied");

        if (host.AttachedEntity is { } player && Transform(player).MapUid == battle.Map)
        {
            if (!battle.Return.IsValid(EntityManager) || _containers.IsEntityInContainer(player))
                return Loc.GetString("ship-battle-leave");
            Move(player, battle.Return);
        }

        DeleteBattle(battle.Map);
        _battles.Remove(host.UserId);
        return null;
    }

    private void DeleteBattle(EntityUid map)
    {
        _pending.RemoveAll(a => a.Map == map);
        QueueDel(map);
    }

    public override void Update(float frameTime)
    {
        base.Update(frameTime);
        for (var i = _pending.Count - 1; i >= 0; i--)
        {
            var arrival = _pending[i];
            if (_timing.CurTime < arrival.Due)
                continue;

            _pending.RemoveAt(i);
            if (TerminatingOrDeleted(arrival.Map) || TerminatingOrDeleted(arrival.PlayerGrid) ||
                Transform(arrival.PlayerGrid).MapUid != arrival.Map)
                continue;

            try
            {
                SpawnEnemy(arrival);
            }
            catch (Exception e)
            {
                Log.Error($"Failed to spawn delayed battle ship {arrival.Ship.ID}: {e}");
            }
        }
    }

    private void SpawnEnemy(Arrival arrival)
    {
        var center = Comp<MapGridComponent>(arrival.PlayerGrid).LocalAABB.Center;
        var origin = _transform.ToMapCoordinates(new EntityCoordinates(arrival.PlayerGrid, center));
        var offset = arrival.Bearing.RotateVec(Vector2.UnitY * arrival.Range);
        LoadShip(origin.MapId, arrival.Ship, origin.Position + offset, arrival.Bearing + Angle.FromDegrees(180), arrival.Core);
    }

    private bool Occupied(EntityUid map, EntityUid? player)
    {
        foreach (var session in _players.Sessions)
        {
            if (session.AttachedEntity is { } uid && uid != player && Transform(uid).MapUid == map)
                return true;
        }
        return false;
    }

    private EntityCoordinates LoadShip(MapId map, VesselPrototype ship, Vector2 offset, Angle rotation, string? core)
    {
        if (!_loader.TryLoadGrid(map, ship.ShuttlePath, out var loaded, offset: offset, rot: rotation))
            throw new InvalidOperationException($"Could not load {ship.ID}.");

        var grid = loaded.Value.Owner;
        _transform.SetWorldPositionRotation(grid, offset - rotation.RotateVec(loaded.Value.Comp.LocalAABB.Center), rotation);
        _metadata.SetEntityName(grid, ship.Name);
        EntityManager.AddComponents(grid, ship.AddComponents);
        EntityCoordinates? warp = null;
        var consoles = new List<EntityUid>();
        var children = Transform(grid).ChildEnumerator;
        while (children.MoveNext(out var uid))
        {
            if (HasComp<WarpPointComponent>(uid))
                warp ??= Transform(uid).Coordinates;
            if (HasComp<ShuttleConsoleComponent>(uid) || HasComp<DroneControlComponent>(uid))
                consoles.Add(uid);
            if (core != null && HasComp<ShipNpcTargetComponent>(uid))
                RemComp<ShipNpcTargetComponent>(uid);
        }

        if (core == null && warp is { } point)
            return point;
        if (consoles.Count == 0)
        {
            QueueDel(grid);
            throw new InvalidOperationException($"No helm on {ship.ID}.");
        }

        var helm = Transform(consoles[0]).Coordinates;
        if (core == null)
        {
            if (HasComp<DroneControlComponent>(consoles[0]))
            {
                Del(consoles[0]);
                SpawnAttachedTo("ComputerTabletopShuttle", helm);
            }
            return helm;
        }

        foreach (var console in consoles)
            Del(console);
        SpawnAttachedTo(core, helm);
        return helm;
    }

    private void Move(EntityUid player, EntityCoordinates destination)
    {
        _buckle.Unbuckle(player, player);
        _transform.SetCoordinates(player, destination);
        if (TryComp<PhysicsComponent>(player, out var body))
            _physics.SetLinearVelocity(player, Vector2.Zero, body: body);
    }
}
