using System.Linq;
using System.Numerics;
using Content.Server.Construction;
using Content.Server.Construction.Components;
using Content.Server.Power.Components;
using Content.Server.Power.EntitySystems;
using Content.Shared._Crescent.ShipShields;
using Content.Shared._Mono.PowerTransmission;
using Content.Shared._Mono.Ships;
using Content.Shared.Emag.Systems;
using Content.Shared.Examine;
using Content.Shared.Physics;
using Robust.Shared.Map;
using Robust.Shared.Physics;
using Robust.Shared.Physics.Dynamics;
using Robust.Shared.Physics.Systems;

namespace Content.Server._Mono.PowerTransmission;

public sealed partial class PowerTransmissionLaserSystem : SharedPowerTransmissionLaserSystem
{
    [Dependency] private ConstructionSystem _construction = default!;
    [Dependency] private SharedTransformSystem _transform = default!;
    [Dependency] private SharedUserInterfaceSystem _ui = default!;
    [Dependency] private EntityLookupSystem _lookup = default!;
    private TimeSpan _nextRefresh;

    public override void Initialize()
    {
        base.Initialize();
        UpdatesAfter.Add(typeof(PowerChargeSystem));
        UpdatesBefore.Add(typeof(PowerNetSystem));
        SubscribeLocalEvent<NetworkBatteryPreSync>(OnPowerSync);
        SubscribeLocalEvent<NetworkBatteryPostSync>(OnPowerSolved);
        SubscribeLocalEvent<PowerTransmissionLaserComponent, ComponentStartup>(OnStartup);
        SubscribeLocalEvent<PowerTransmissionLaserComponent, RefreshPartsEvent>(OnRefreshParts);
        SubscribeLocalEvent<PowerTransmissionLaserComponent, UpgradeExamineEvent>(OnUpgradeExamine);
        SubscribeLocalEvent<PowerTransmissionLaserComponent, ComponentShutdown>(OnShutdown);
        SubscribeLocalEvent<PowerTransmissionLaserComponent, GotEmaggedEvent>(OnEmag);
        SubscribeLocalEvent<PowerTransmissionLaserComponent, ExaminedEvent>(OnExamined);
        Subs.BuiEvents<PowerTransmissionConsoleComponent>(PowerTransmissionUiKey.Key, subs =>
        {
            subs.Event<BoundUIOpenedEvent>(OnOpen);
            subs.Event<TurnLaserMessage>(OnTurn);
            subs.Event<SetPowerBeamMessage>(OnSetBeam);
            subs.Event<FirePowerLaserMessage>(OnFire);
        });
    }

    private void OnStartup(Entity<PowerTransmissionLaserComponent> ent, ref ComponentStartup args)
    {
        // Already initialized saves skip the machine's MapInit refresh.
        if (TryComp<MachineComponent>(ent, out var machine) && machine.PartContainer.ContainedEntities.Count > 0)
            _construction.RefreshParts(ent, machine);
    }

    private void OnRefreshParts(Entity<PowerTransmissionLaserComponent> ent, ref RefreshPartsEvent args)
    {
        ent.Comp.CapacitorRating = args.PartRatings["Capacitor"];
        ent.Comp.Optics.ManipulatorRating = args.PartRatings["Manipulator"];
    }

    private void OnUpgradeExamine(Entity<PowerTransmissionLaserComponent> ent, ref UpgradeExamineEvent args)
    {
        var laser = ent.Comp;
        var optics = laser.Optics;
        args.AddPercentageUpgrade("ptl-upgrade-power", laser.PowerLimit / laser.BasePowerLimit);
        args.AddPercentageUpgrade("ptl-upgrade-coherence", optics.LockCoherence / optics.BaseLockCoherence);
        args.AddPercentageUpgrade("ptl-upgrade-spread", optics.ReceivingSpreadPerMeter / optics.BaseSpreadPerMeter);
    }

    private void OnOpen(Entity<PowerTransmissionConsoleComponent> console, ref BoundUIOpenedEvent args) =>
        Refresh(console, Transform(console));

    private void OnTurn(Entity<PowerTransmissionConsoleComponent> console, ref TurnLaserMessage args)
    {
        var panel = Transform(console);
        if (!TryLocalLaser(panel, args.Source, out var local))
            return;
        var laser = local.Comp;

        if (args.Partner is { } id)
        {
            if (args.Bearing != null || !TryGetEntity(id, out var partner) || !TryPair(local, partner.Value))
                return;
        }
        else
        {
            if (args.Bearing is { } degrees && !float.IsFinite(degrees))
                return;
            Unpair(local);
            laser.Bearing = args.Bearing is { } angle ? Angle.FromDegrees(-angle % 360) : null;
        }
        Refresh(console, panel);
    }

    internal bool TryPair(Entity<PowerTransmissionLaserComponent> source, EntityUid target)
    {
        var origin = Transform(source);
        if (source.Comp.Partner != null || source.Comp.Beam != null || !origin.Anchored || origin.NoLocalRotation || origin.MapID == MapId.Nullspace ||
            target == source.Owner || !TryComp<PowerTransmissionLaserComponent>(target, out var receiver) ||
            receiver.Partner != null || receiver.Beam != null || !TryComp<TransformComponent>(target, out var other) ||
            !other.Anchored || other.NoLocalRotation || other.MapID != origin.MapID ||
            _emag.CheckFlag(source, EmagType.Interaction) || _emag.CheckFlag(target, EmagType.Interaction) ||
            !HasAnchor(origin.GridUid) || !HasAnchor(other.GridUid) ||
            _transform.GetWorldPosition(origin) == _transform.GetWorldPosition(other))
            return false;

        source.Comp.AutoStart = true;
        source.Comp.ShieldBlocked = receiver.ShieldBlocked = false;
        source.Comp.Bearing = receiver.Bearing = null;
        source.Comp.Partner = target;
        receiver.Partner = source.Owner;
        receiver.Blocked = false;
        return true;
    }

    private void OnShutdown(Entity<PowerTransmissionLaserComponent> ent, ref ComponentShutdown args) => Unpair(ent);

    private void Unpair(Entity<PowerTransmissionLaserComponent> source)
    {
        if (source.Comp.Beam is { } beam)
            StopBeam(beam);
        if (TryComp<PowerTransmissionLaserComponent>(source.Comp.Partner, out var other) && other.Partner == source.Owner)
        {
            other.Partner = null;
            other.AutoStart = false;
            other.ShieldBlocked = false;
            other.Blocked = false;
        }
        source.Comp.Partner = null;
        source.Comp.AutoStart = false;
        source.Comp.ShieldBlocked = false;
        source.Comp.Blocked = false;
    }

    private Angle? Facing(EntityUid partner, TransformComponent source, Vector2 position, Angle rotation)
    {
        if (source.MapID == MapId.Nullspace || !TryComp<TransformComponent>(partner, out var other) ||
            !other.Anchored || other.MapID != source.MapID)
            return null;

        var delta = _transform.GetWorldPosition(other) - position;
        if (delta.LengthSquared() < 0.0001f)
            return null;

        var gridRotation = rotation - source.LocalRotation;
        return new Angle(Math.Atan2(-delta.X, delta.Y)) - gridRotation;
    }

    public override void Update(float frameTime)
    {
        var lasers = EntityQueryEnumerator<PowerTransmissionLaserComponent, TransformComponent, FixturesComponent>();
        while (lasers.MoveNext(out var uid, out var laser, out var xform, out var fixtures))
        {
            if (laser.Partner == null && laser.Bearing == null && laser.Velocity == 0f)
                continue;
            if (!xform.Anchored || xform.NoLocalRotation)
            {
                Unpair((uid, laser));
                laser.Bearing = null;
                laser.Velocity = 0f;
                continue;
            }
            var (position, rotation) = _transform.GetWorldPositionRotation(xform);
            var target = laser.Bearing;
            if (laser.Partner is { } partner)
            {
                target = Facing(partner, xform, position, rotation);
                if (target == null || laser.AutoStart && (!HasAnchor(xform.GridUid) || !HasAnchor(Transform(partner).GridUid)))
                {
                    Unpair((uid, laser));
                    target = null;
                }
                else if (laser.AutoStart && xform.LocalRotation.EqualsApprox(target.Value))
                    StartBeam((uid, laser), partner);
            }

            var turn = Advance(laser, xform.LocalRotation, target, frameTime);
            laser.Blocked = false;
            if (turn == 0f || !fixtures.Fixtures.TryGetValue("head", out var head))
                continue;

            // Sweep in small increments even on slow ticks, using the same shape that blocks movement.
            var steps = (int) MathF.Ceiling(MathF.Abs(turn));
            var allowed = 0f;
            var clearance = new Clearance(this, xform.GridUid, CompOrNull<TransformComponent>(laser.Partner)?.GridUid);
            for (var i = 1; i <= steps; i++)
            {
                var next = turn * i / steps;
                var pose = new Robust.Shared.Physics.Transform(position, rotation + Angle.FromDegrees(next));
                if (!_lookup.ForEachFixtureIntersecting(xform.MapID, head.Shape, pose, ref uid, clearance, Obstructions))
                {
                    laser.Velocity = 0f;
                    laser.Blocked = true;
                    break;
                }
                allowed = next;
            }
            if (allowed != 0f)
                _transform.SetLocalRotation(uid, xform.LocalRotation + Angle.FromDegrees(allowed), xform);
        }

        UpdateBeams();
        if (Timing.CurTime < _nextRefresh)
            return;
        _nextRefresh = Timing.CurTime + TimeSpan.FromSeconds(0.2);
        var panels = EntityQueryEnumerator<PowerTransmissionConsoleComponent, TransformComponent>();
        while (panels.MoveNext(out var uid, out _, out var xform))
            if (_ui.IsUiOpen(uid, PowerTransmissionUiKey.Key))
                Refresh(uid, xform);
    }

    private static float Advance(PowerTransmissionLaserComponent laser, Angle current, Angle? target, float dt)
    {
        var error = (float) Angle.ShortestDistance(current, target ?? current).Degrees;
        var brakingSpeed = MathF.Sqrt(2f * laser.Acceleration * MathF.Abs(error));
        var desired = MathF.CopySign(MathF.Min(laser.TurnRate, brakingSpeed), error);
        var change = laser.Acceleration * dt;
        laser.Velocity += Math.Clamp(desired - laser.Velocity, -change, change);
        var step = laser.Velocity * dt;
        if (target != null && step * error >= 0f && MathF.Abs(step) >= MathF.Abs(error))
        {
            laser.Velocity = 0f;
            return error;
        }
        return step;
    }

    private static readonly FixtureQueryArgs Obstructions = new(new QueryFilter
    {
        MaskBits = (int) (CollisionGroup.Impassable | CollisionGroup.HighImpassable | CollisionGroup.MidImpassable),
        Flags = QueryFlags.Static,
    });

    private readonly struct Clearance(PowerTransmissionLaserSystem system, EntityUid? grid, EntityUid? peerGrid) : IFixtureQueryCallback<EntityUid>
    {
        public bool Invoke(ref EntityUid self, in FixtureProxy fixture)
        {
            if (fixture.Entity == self)
                return true;
            if (grid == null)
                return false;
            if (system.TryComp<ShipShieldComponent>(fixture.Entity, out var shield))
                return shield.Shielded == grid || shield.Shielded == peerGrid;

            return fixture.FixtureId.StartsWith(ShipShieldProjectorComponent.FixturePrefix, StringComparison.Ordinal) &&
                   system.TryComp<ShipShieldColliderComponent>(fixture.Entity, out var shell) &&
                   shell.Grid is { } host && (host == grid || host == peerGrid);
        }
    }

    private void Refresh(EntityUid console, TransformComponent panel)
    {
        var stations = new List<LaserStation>();
        var query = EntityQueryEnumerator<PowerTransmissionLaserComponent, TransformComponent>();
        while (query.MoveNext(out var uid, out var laser, out var xform))
        {
            if (!xform.Anchored || xform.MapID != panel.MapID)
                continue;
            var (position, rotation) = _transform.GetWorldPositionRotation(xform);
            var bearing = (float) ((360 - xform.LocalRotation.Degrees) % 360);
            var turning = laser.Velocity != 0f || laser.Bearing is { } target && !xform.LocalRotation.EqualsApprox(target) ||
                laser.Partner is { } partner && !Aligned(partner, xform, position, rotation);
            var beam = CompOrNull<PowerTransmissionBeamComponent>(laser.Beam);
            var input = CompOrNull<PowerConsumerComponent>(uid);
            var output = CompOrNull<PowerSupplierComponent>(uid);
            var local = panel.GridUid != null && panel.GridUid == xform.GridUid;
            stations.Add(new LaserStation(GetNetEntity(uid), position, local, bearing, GetNetEntity(laser.Partner),
                turning, laser.Blocked, HasAnchor(xform.GridUid), GetNetEntity(laser.Beam), beam?.StartedAt,
                laser.PowerLimit, laser.Optics, input?.ReceivedPower ?? 0f, output?.CurrentSupply ?? 0f,
                input?.Net?.IsConnectedNetwork == true, laser.ShieldBlocked || beam?.ShieldLoss == 1f, beam?.RequestedWatts ?? 0f,
                _emag.CheckFlag(uid, EmagType.Interaction), beam?.ShieldLoss ?? 0f));
        }
        const PowerTransmissionUiKey key = PowerTransmissionUiKey.Key;
        if (!_ui.TryGetUiState<PowerTransmissionState>(console, key, out var old) || !old.Stations.SequenceEqual(stations))
            _ui.SetUiState(console, key, new PowerTransmissionState(stations.ToArray()));
    }
}
