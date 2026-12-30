// Mono Start
using System.Numerics;
using System.Runtime.InteropServices;
using Content.Server._Mono.Cleanup;
using Content.Server._Mono.Hangars;
using Content.Server._Mono.Shuttles.Systems;
using Content.Server._NF.Shuttles.Components;
using Content.Server.Shuttles.Components;
using Content.Shared._Crescent.ShipShields;
using Content.Shared._Mono;
using Content.Shared._Mono.Armor; // Mono
using Content.Shared._Mono.CCVar;
using Content.Shared._Mono.Hangars;
using Content.Shared.Atmos.Components;
using Content.Shared.Audio;
using Content.Shared.CCVar;
using Content.Shared.Damage;
using Content.Shared.Database;
using Content.Shared.Maps;
using Content.Shared.Physics;
using Content.Shared.Projectiles;
using Robust.Shared.Audio;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Robust.Shared.Physics;
using Robust.Shared.Physics.Components;
using Robust.Shared.Physics.Dynamics;
using Robust.Shared.Physics.Events;
using Robust.Shared.Physics.Systems;
using Robust.Shared.Prototypes;
using Robust.Shared.Random;
using PhysicsTransform = Robust.Shared.Physics.Transform;
// Mono End

namespace Content.Server.Shuttles.Systems;

// shuttle impact damage ported from Goobstation (AGPLv3) with agreement of all coders involved
public sealed partial class ShuttleSystem
{
    [Dependency] private ArmorResponseSystem _impactArmor = default!; // Mono
    [Dependency] private SpaceCleanupSystem _sweep = default!;

    private bool _enabled;
    private float _minimumImpactInertia;
    private float _minimumImpactVelocity;
    private float _tileBreakEnergyMultiplier;
    private float _impactRadius; // Mono
    private float _damageMultiplier;
    private float _structuralDamage;
    private float _sparkEnergy;
    private float _impactSlowdown;
    private float _minThrowVelocity;
    private float _massBias;
    private float _inertiaScaling;
    // this doesn't update if plating mass is changed but edgecase
    private float _platingMass;

    // Mono
    private float _sweepAggression;
    private float _sweepDelay;
    private float _sweepRadius;

    private const float _sparkChance = 0.2f;
    // shuttle mass to consider the neutral point for inertia scaling
    private const float _baseShuttleMass = 50f;
    // exists primarily for optimisation so not a cvar
    private const float _minImpulseVelocity = 0.07f;
    // high-speed collisions tend to be a series of increasingly smaller collisions so don't spam admin logs
    private readonly TimeSpan _adminLogSpacing = TimeSpan.FromSeconds(3);

    private readonly SoundCollectionSpecifier _shuttleImpactSound = new("ShuttleImpactSound");
    private readonly ProtoId<ContentTileDefinition> _platingId = "Plating";
    private readonly EntProtoId _sparkEffect = "EffectSparks";

    private EntityQuery<DamageableComponent> _dmgQuery;
    private EntityQuery<ProjectileComponent> _projQuery;

    // Mono Start
    private List<HullContact> _contacts = new();
    private List<(EntityUid Grid, HullTile Surface)> _brokenTiles = new();
    private Dictionary<Vector2i, float> _breachTiles = new();
    private List<(Vector2i Index, Tile Tile)> _tileChanges = new();
    private bool _applyingImpacts;
    private HashSet<EntityUid> _looseEntities = new();
    // Mono End
    // for _adminLogSpacing
    private Dictionary<EntityUid, TimeSpan> _impactedAt = new();

    private void InitializeImpact()
    {
        SubscribeLocalEvent<ShuttleComponent, StartCollideEvent>(OnShuttleCollide);
        // Mono Start
        SubscribeLocalEvent<HangarImpactEvent>(OnHangarImpact);
        SubscribeLocalEvent<PhysicsUpdateAfterSolveEvent>(ApplyImpacts, after: [typeof(ServerHangarDeckSystem)]);
        SubscribeLocalEvent<GridRemovalEvent>(OnImpactGridShutdown);
        // Mono End

        _dmgQuery = GetEntityQuery<DamageableComponent>();
        _projQuery = GetEntityQuery<ProjectileComponent>();

        Subs.CVar(_cfg, CCVars.ImpactEnabled, value => _enabled = value, true);
        Subs.CVar(_cfg, CCVars.MinimumImpactInertia, value => _minimumImpactInertia = value, true);
        Subs.CVar(_cfg, CCVars.MinimumImpactVelocity, value => _minimumImpactVelocity = value, true);
        Subs.CVar(_cfg, CCVars.TileBreakEnergyMultiplier, value => _tileBreakEnergyMultiplier = value, true);
        Subs.CVar(_cfg, CCVars.ImpactRadius, value => _impactRadius = value, true); // Mono
        Subs.CVar(_cfg, CCVars.ImpactDamageMultiplier, value => _damageMultiplier = value, true);
        Subs.CVar(_cfg, CCVars.ImpactStructuralDamage, value => _structuralDamage = value, true);
        Subs.CVar(_cfg, CCVars.SparkEnergy, value => _sparkEnergy = value, true);
        Subs.CVar(_cfg, CCVars.ImpactSlowdown, value => _impactSlowdown = value, true);
        Subs.CVar(_cfg, CCVars.ImpactMinThrowVelocity, value => _minThrowVelocity = value, true);
        Subs.CVar(_cfg, CCVars.ImpactMassBias, value => _massBias = value, true);
        Subs.CVar(_cfg, CCVars.ImpactInertiaScaling, value => _inertiaScaling = value, true);

        // Mono
        Subs.CVar(_cfg, MonoCVars.ImpactSweepAggression, val => _sweepAggression = val, true);
        Subs.CVar(_cfg, MonoCVars.ImpactSweepDelay, val => _sweepDelay = val, true);
        Subs.CVar(_cfg, MonoCVars.ImpactSweepRadius, val => _sweepRadius = val, true);

        _platingMass = _protoManager.Index(_platingId).Mass;
    }

    // Mono Start
    private void OnImpactGridShutdown(GridRemovalEvent args)
    {
        _impactedAt.Remove(args.EntityUid);
    }

    /// <summary>
    /// Mono - Handles collision between two shuttles, applying impact damage and effects.
    /// </summary>
    private void OnShuttleCollide(EntityUid uid, ShuttleComponent component, ref StartCollideEvent args)
    {
        if (args.PointCount == 0 || !args.OurFixture.Hard || !args.OtherFixture.Hard ||
            !_gridQuery.HasComp(args.OtherEntity) ||
            uid.CompareTo(args.OtherEntity) > 0 && HasComp<ShuttleComponent>(args.OtherEntity))
            return;

        CaptureContact(args.OurFixture, args.OtherFixture, args.WorldNormal, args.WorldPoints);
    }

    private void OnHangarImpact(ref HangarImpactEvent impact)
    {
        if (!HasComp<ShuttleComponent>(impact.Ship.Owner) && !HasComp<ShuttleComponent>(impact.Hangar.Owner))
            return;

        CaptureContact(impact.Hangar, impact.Ship, impact.Normal, [impact.Point], impact);
    }

    private bool ImpactAlive(EntityUid uid) => !TerminatingOrDeleted(uid) && !EntityManager.IsQueuedForDeletion(uid);

    private void CaptureContact(Fixture first, Fixture second, Vector2 normal, ReadOnlySpan<Vector2> points,
        HangarImpactEvent? resolved = null)
    {
        var a = first.Owner;
        var b = second.Owner;
        var reverse = a.CompareTo(b) > 0;
        if (_applyingImpacts || a == b || !ImpactAlive(a) || !ImpactAlive(b) ||
            !_gridQuery.TryComp(a, out var gridA) || !_gridQuery.TryComp(b, out var gridB) ||
            !_physicsQuery.TryComp(a, out var bodyA) || !_physicsQuery.TryComp(b, out var bodyB))
            return;

        var xfA = Transform(a);
        var xfB = Transform(b);
        if (xfA.MapUid == null || xfA.MapUid != xfB.MapUid)
            return;

        var poseA = _physics.GetPhysicsTransform(a, xfA);
        var poseB = _physics.GetPhysicsTransform(b, xfB);
        var boundsA = first.Shape.ComputeAABB(PhysicsTransform.Empty, 0);
        var boundsB = second.Shape.ComputeAABB(PhysicsTransform.Empty, 0);
        if (resolved == null)
            normal = HullContact.OrientNormal(normal, PhysicsTransform.Mul(poseA, boundsA.Center),
                PhysicsTransform.Mul(poseB, boundsB.Center));

        foreach (var point in points)
        {
            var localA = resolved?.HangarPoint ?? PhysicsTransform.MulT(poseA, point);
            var localB = resolved?.ShipPoint ?? PhysicsTransform.MulT(poseB, point);
            var armA = PhysicsTransform.Mul(poseA.Quaternion2D, localA - bodyA.LocalCenter);
            var armB = PhysicsTransform.Mul(poseB.Quaternion2D, localB - bodyB.LocalCenter);
            var velocityA = resolved?.HangarVelocity ?? HullContact.PointVelocity(bodyA.LinearVelocity, bodyA.AngularVelocity, armA);
            var velocityB = resolved?.ShipVelocity ?? HullContact.PointVelocity(bodyB.LinearVelocity, bodyB.AngularVelocity, armB);
            var speed = Vector2.Dot(velocityA - velocityB, normal);
            var inverse = HullContact.InverseMass(bodyA.InvMass, bodyA.InvI, armA, normal) +
                          HullContact.InverseMass(bodyB.InvMass, bodyB.InvI, armB, normal);
            if (!HullContact.Qualifies(speed, inverse, _minimumImpactVelocity, _minimumImpactInertia))
                continue;

            var tileA = HullContact.ContactTile(localA, boundsA, gridA.TileSize);
            var tileB = HullContact.ContactTile(localB, boundsB, gridB.TileSize);
            var hit = reverse
                ? new HullContact(point, -normal, localB, localA, tileB, tileA, speed, 1f / inverse, resolved != null, b, a)
                : new HullContact(point, normal, localA, localB, tileA, tileB, speed, 1f / inverse, resolved != null, a, b);
            if (float.IsFinite(hit.Strength) && hit.Strength > 0f)
                _contacts.Add(hit);
        }
    }

    private void ApplyImpacts(ref PhysicsUpdateAfterSolveEvent args)
    {
        if (_applyingImpacts || _contacts.Count == 0)
            return;

        _applyingImpacts = true;
        try
        {
            _contacts.Sort();
            var contacts = CollectionsMarshal.AsSpan(_contacts);
            while (!contacts.IsEmpty)
            {
                var first = contacts[0];
                var end = 1;
                while (end < contacts.Length && contacts[end].GridA == first.GridA && contacts[end].GridB == first.GridB)
                    end++;

                ProcessGridImpact(first.GridA, first.GridB, contacts[..end]);
                contacts = contacts[end..];
            }
            BreakHullTiles();
        }
        finally
        {
            _contacts.Clear();
            _brokenTiles.Clear();
            _applyingImpacts = false;
        }
    }

    private void ProcessGridImpact(EntityUid a, EntityUid b, ReadOnlySpan<HullContact> contacts)
    {
        if (!ImpactAlive(a) || !ImpactAlive(b) || !_gridQuery.TryComp(a, out var gridA) ||
            !_gridQuery.TryComp(b, out var gridB) || !_physicsQuery.TryComp(a, out var bodyA) ||
            !_physicsQuery.TryComp(b, out var bodyB) || Transform(a).MapUid is not { } map || Transform(b).MapUid != map)
            return;

        var hit = default(HullContact);
        var secondary = default(HullContact);
        var surfaceA = default(HullTile);
        var surfaceB = default(HullTile);
        var secondA = default(HullTile);
        var secondB = default(HullTile);
        foreach (ref readonly var candidate in contacts)
        {
            if (hit.Speed > 0f && hit.SharesTile(candidate) ||
                !TryHullTile((a, gridA), candidate.TileA, candidate.LocalA, out var faceA) ||
                !TryHullTile((b, gridB), candidate.TileB, candidate.LocalB, out var faceB))
                continue;

            if (hit.Speed == 0f)
            {
                (hit, surfaceA, surfaceB) = (candidate, faceA, faceB);
                continue;
            }

            (secondary, secondA, secondB) = (candidate, faceA, faceB);
            break;
        }
        if (hit.Speed == 0f)
            return;

        // TODO: Would also be nice to have a continuous sound for scraping.
        var coordinates = new EntityCoordinates(map, hit.Point);
        var volume = MathF.Min(10f, MathF.Sqrt(hit.Speed) - 5f);
        var audioParams = AudioParams.Default.WithVariation(SharedContentAudioSystem.DefaultVariation).WithVolume(volume);
        _audio.PlayPvs(_shuttleImpactSound, coordinates, audioParams);

        // if we're not enabled, stop after playing sound
        if (!_enabled || !ImpactAlive(a) || !ImpactAlive(b) || gridA.Deleted || gridB.Deleted || bodyA.Deleted || bodyB.Deleted ||
            HasComp<GridGodModeComponent>(a) || HasComp<ForceAnchorComponent>(a) ||
            HasComp<GridGodModeComponent>(b) || HasComp<ForceAnchorComponent>(b) || _dockSystem.HasDockingJoint(a, b))
            return;

        var split = secondary.Speed > 0f;
        var scale = split ? 0.5f : 1f;
        var energy = ContactEnergy(hit, (a, gridA), surfaceA, (b, gridB), surfaceB, scale);
        var otherEnergy = split ? ContactEnergy(secondary, (a, gridA), secondA, (b, gridB), secondB, scale) : default;
        var extreme = energy.A + energy.B + otherEnergy.A + otherEnergy.B > 2f * _tileBreakEnergyMultiplier * _platingMass;
        // TODO: would be nice for it to also log who is piloting the grid(s)
        if (CheckShouldLog(a) && CheckShouldLog(b))
        {
            _logger.Add(LogType.ShuttleImpact, extreme ? LogImpact.Extreme : LogImpact.High,
                $"Shuttle impact of {ToPrettyString(a)} with {ToPrettyString(b)} at {hit.Point}");
            _impactedAt[a] = _impactedAt[b] = _gameTiming.CurTime;
        }
        if (extreme)
            _sweep.QueueSweep(coordinates, _gameTiming.CurTime + TimeSpan.FromSeconds(_sweepDelay), _sweepRadius, _sweepAggression);

        // Mono Edit - partial credit to https://github.com/Sector-Crescent/Hullrot/pull/692
        //ShipShieldedComp is removed when shields are broken, reduces both energies when shields are active. ShipShieldsSystem ln 256.
        var shields = ShieldFactor(a) * ShieldFactor(b);
        var slowdown = Math.Clamp(_impactSlowdown * TileDensityMultiplier * (bodyA.InvMass + bodyB.InvMass), 0f, 1f);
        var throwA = bodyA.InvMass * slowdown;
        var throwB = -bodyB.InvMass * slowdown;

        // slow us down since destroying impacting grid tiles prevents the collision
        // without this impacts which destroy tiles just make grids slice straight through each other
        if (!hit.Resolved && slowdown > 0f)
        {
            var armA = _transform.GetWorldRotation(a).RotateVec(hit.LocalA - bodyA.LocalCenter);
            var armB = _transform.GetWorldRotation(b).RotateVec(hit.LocalB - bodyB.LocalCenter);
            var relative = HullContact.PointVelocity(bodyA.LinearVelocity, bodyA.AngularVelocity, armA) -
                           HullContact.PointVelocity(bodyB.LinearVelocity, bodyB.AngularVelocity, armB);
            var remaining = Math.Clamp(Vector2.Dot(relative, hit.Normal), 0f, hit.Speed);
            var inverse = HullContact.InverseMass(bodyA.InvMass, bodyA.InvI, armA, hit.Normal) +
                          HullContact.InverseMass(bodyB.InvMass, bodyB.InvI, armB, hit.Normal);
            if (remaining > 0f && inverse > 0f)
            {
                var correction = hit.Normal * (remaining / inverse * slowdown);
                if (bodyA.InvMass > 0f)
                    _physics.ApplyLinearImpulse(a, -correction, hit.LocalA, body: bodyA);
                if (!bodyB.Deleted && bodyB.InvMass > 0f && ImpactAlive(b))
                    _physics.ApplyLinearImpulse(b, correction, hit.LocalB, body: bodyB);
            }
        }

        var impulse = hit.Normal * (hit.Speed * hit.Mass);
        DamageHull((a, gridA), surfaceA, energy.A * shields, impulse * throwA);
        DamageHull((b, gridB), surfaceB, energy.B * shields, impulse * throwB);
        if (split)
        {
            var otherImpulse = secondary.Normal * (secondary.Speed * secondary.Mass);
            DamageHull((a, gridA), secondA, otherEnergy.A * shields, otherImpulse * throwA);
            DamageHull((b, gridB), secondB, otherEnergy.B * shields, otherImpulse * throwB);
        }

        DamageThroughBreach((a, gridA), surfaceA, energy.A * shields, split ? secondA : null, otherEnergy.A * shields);
        DamageThroughBreach((b, gridB), surfaceB, energy.B * shields, split ? secondB : null, otherEnergy.B * shields);
    }

    private float ShieldFactor(EntityUid uid)
    {
        return TryComp<ShipShieldedComponent>(uid, out var shield) &&
               TryComp<ShipShieldEmitterComponent>(shield.Source, out var emitter)
            ? emitter.CollisionResistanceMultiplier
            : 1f;
    }

    private record struct HullTile(Vector2i Index, Vector2 Face, int Type, float FloorMass, float Mass, EntityUid? Blocker);

    private bool TryHullTile(Entity<MapGridComponent> grid, Vector2i index, Vector2 point, out HullTile surface)
    {
        surface = default;
        var tile = _mapSystem.GetTileRef(grid, index).Tile;
        if (tile.IsEmpty)
            return false;

        var def = _turf.GetContentTileDefinition(tile);
        var origin = (Vector2) index * grid.Comp.TileSize;
        var bounds = new Box2(origin, origin + new Vector2(grid.Comp.TileSize));
        var face = bounds.Enlarged(-2f * PhysicsConstants.PolygonRadius).ClosestPoint(point);
        var blocker = FindBlocker(grid, index, face, out var mass);
        if (def.ID == HangarDeckSystem.DeckTileId && blocker == null)
            return false;

        surface = new HullTile(index, face, tile.TypeId, def.Mass, def.Mass + mass, blocker);
        return true;
    }

    private EntityUid? FindBlocker(Entity<MapGridComponent> grid, Vector2i index, Vector2 face, out float mass)
    {
        mass = 0f;
        EntityUid? blocker = null;
        var anchors = _mapSystem.GetAnchoredEntities(grid, index);
        while (anchors.MoveNext(out var uid))
        {
            if (!_physicsQuery.TryComp(uid, out var body) || !body.CanCollide || !body.Hard ||
                (body.CollisionLayer & (int) CollisionGroup.MobMask) == 0 || !ImpactAlive(uid.Value) ||
                !TryComp<FixturesComponent>(uid, out var fixtures) || !_xformQuery.TryComp(uid, out var xform) ||
                xform.ParentUid != grid.Owner)
                continue;

            var pose = new PhysicsTransform(xform.LocalPosition, xform.LocalRotation);
            foreach (var fixture in fixtures.Fixtures.Values)
            {
                if (!fixture.Hard || (fixture.CollisionLayer & (int) CollisionGroup.MobMask) == 0 ||
                    !_fixtures.TestPoint(fixture.Shape, pose, face))
                    continue;

                var fixtureMass = FixtureSystem.GetMassData(fixture.Shape, fixture.Density).Mass;
                if (blocker == null || fixtureMass > mass || fixtureMass == mass && uid.Value.CompareTo(blocker.Value) < 0)
                {
                    mass = fixtureMass;
                    blocker = uid;
                }
            }
        }
        return blocker;
    }

    private float GetImpactMass(Entity<MapGridComponent> grid, HullTile surface)
    {
        var mass = surface.Mass;
        if (_impactRadius <= 0f || !float.IsFinite(_impactRadius))
            return mass;

        var halfTile = new Vector2(grid.Comp.TileSize * 0.5f);
        var center = (Vector2) surface.Index * grid.Comp.TileSize + halfTile;
        var extent = new Vector2(_impactRadius);
        var radiusSquared = _impactRadius * _impactRadius;
        foreach (var tile in _mapSystem.GetLocalTilesIntersecting(grid.Owner, grid.Comp, new Box2(center - extent, center + extent)))
        {
            var tileCenter = (Vector2) tile.GridIndices * grid.Comp.TileSize + halfTile;
            if (tile.GridIndices == surface.Index || Vector2.DistanceSquared(tileCenter, center) > radiusSquared)
                continue;

            FindBlocker(grid, tile.GridIndices, tileCenter, out var blockerMass);
            mass += blockerMass;
        }
        return mass;
    }

    private (float A, float B) ContactEnergy(HullContact hit, Entity<MapGridComponent> gridA, HullTile a,
        Entity<MapGridComponent> gridB, HullTile b, float scale)
    {
        // E = MV^2/2
        var inertia = MathF.Pow(hit.Mass / _baseShuttleMass, _inertiaScaling);
        return HullContact.Transfer(hit.Speed * hit.Speed * 0.5f * inertia * scale,
            GetImpactMass(gridA, a), GetImpactMass(gridB, b), _massBias);
    }

    private void DamageHull(Entity<MapGridComponent> grid, HullTile surface, float energy, Vector2 throwDirection)
    {
        if (energy <= 0f || !float.IsFinite(energy) || !ImpactAlive(grid.Owner) || grid.Comp.Deleted ||
            _mapSystem.GetTileRef(grid, surface.Index).Tile.TypeId != surface.Type)
            return;

        if (surface.Blocker is { } wall && ImpactAlive(wall) && _dmgQuery.TryComp(wall, out var damageable) &&
            _xformQuery.TryComp(wall, out var xform) && xform.Anchored && xform.ParentUid == grid.Owner &&
            _mapSystem.LocalToTile(grid.Owner, grid.Comp, xform.Coordinates) == surface.Index)
        {
            var blunt = energy * _damageMultiplier;
            var structural = blunt * _structuralDamage;
            if (blunt > 0f && float.IsFinite(blunt) && float.IsFinite(structural))
            {
                const float limit = int.MaxValue / 200;
                var spec = new DamageSpecifier
                {
                    DamageDict = { ["Blunt"] = Math.Min(blunt, limit), ["Structural"] = Math.Clamp(structural, 0f, limit) },
                };
                _damageSys.TryChangeDamage(wall, spec, damageable: damageable);
            }
        }
        else if (surface.Blocker == null && throwDirection.LengthSquared() > _minImpulseVelocity * _minImpulseVelocity)
        {
            ThrowAtContact(grid, surface.Index, throwDirection);
        }

        if (!ImpactAlive(grid.Owner) || grid.Comp.Deleted || _mapSystem.GetTileRef(grid, surface.Index).Tile.TypeId != surface.Type)
            return;

        if (energy > _sparkEnergy && _random.Prob(_sparkChance))
            SpawnAttachedTo(_sparkEffect, _mapSystem.GridTileToLocal(grid.Owner, grid.Comp, surface.Index));

        if (energy > surface.FloorMass * _tileBreakEnergyMultiplier)
            _brokenTiles.Add((grid.Owner, surface));
    }

    private void DamageThroughBreach(Entity<MapGridComponent> grid, HullTile primary, float energy,
        HullTile? secondary, float secondaryEnergy)
    {
        if (_impactRadius < grid.Comp.TileSize || !float.IsFinite(_impactRadius) || grid.Comp.Deleted || !ImpactAlive(grid.Owner))
            return;

        _breachTiles.Clear();
        CollectBreachTiles(grid, primary, energy, secondary?.Index);
        if (secondary is { } second)
            CollectBreachTiles(grid, second, secondaryEnergy, primary.Index);

        foreach (var (index, tileEnergy) in _breachTiles)
        {
            if (grid.Comp.Deleted || !ImpactAlive(grid.Owner))
                break;

            var center = (Vector2) index * grid.Comp.TileSize + grid.Comp.TileSizeHalfVector;
            if (TryHullTile(grid, index, center, out var surface))
                DamageHull(grid, surface, tileEnergy, Vector2.Zero);
        }
    }

    private void CollectBreachTiles(Entity<MapGridComponent> grid, HullTile surface, float energy, Vector2i? otherContact)
    {
        if (!float.IsFinite(energy) || energy <= 0f || energy <= surface.FloorMass * _tileBreakEnergyMultiplier ||
            surface.Blocker is not { } blocker || ImpactAlive(blocker) ||
            FindBlocker(grid, surface.Index, surface.Face, out _) != null)
            return;

        var radius = MathF.Min(_impactRadius, MathF.Sqrt(energy / (_tileBreakEnergyMultiplier * _platingMass)));
        var size = grid.Comp.TileSize;
        if (radius < size || !float.IsFinite(radius))
            return;

        var center = (Vector2) surface.Index * size + grid.Comp.TileSizeHalfVector;
        var bounds = Box2.CenteredAround(center, new Vector2(2f * radius));
        foreach (var tile in _mapSystem.GetLocalTilesIntersecting(grid.Owner, grid.Comp, bounds))
        {
            var index = tile.GridIndices;
            if (index == surface.Index || index == otherContact)
                continue;

            var distance = ((Vector2) (index - surface.Index) * size).Length();
            if (distance > radius)
                continue;

            var incoming = energy * (1f - distance / (radius + size));
            ref var stored = ref CollectionsMarshal.GetValueRefOrAddDefault(_breachTiles, index, out _);
            stored = MathF.Max(stored, incoming);
        }
    }

    private void BreakHullTiles()
    {
        _brokenTiles.Sort(static (left, right) => (left.Grid, left.Surface.Index.X, left.Surface.Index.Y)
            .CompareTo((right.Grid, right.Surface.Index.X, right.Surface.Index.Y)));
        for (var i = 0; i < _brokenTiles.Count;)
        {
            var uid = _brokenTiles[i].Grid;
            var start = i++;
            while (i < _brokenTiles.Count && _brokenTiles[i].Grid == uid)
                i++;

            if (!ImpactAlive(uid) || !_gridQuery.TryComp(uid, out var grid))
                continue;

            _tileChanges.Clear();
            for (var j = start; j < i; j++)
            {
                var surface = _brokenTiles[j].Surface;
                // no breaking tiles under walls that haven't been destroyed
                if ((_tileChanges.Count == 0 || _tileChanges[^1].Index != surface.Index) &&
                    _mapSystem.GetTileRef((uid, grid), surface.Index).Tile.TypeId == surface.Type &&
                    FindBlocker((uid, grid), surface.Index, surface.Face, out _) == null)
                    _tileChanges.Add((surface.Index, Tile.Empty));
            }
            _mapSystem.SetTiles((uid, grid), _tileChanges);
        }
    }

    private void ThrowAtContact(Entity<MapGridComponent> grid, Vector2i index, Vector2 direction)
    {
        var speed = direction.Length();
        _looseEntities.Clear();
        _lookup.GetLocalEntitiesIntersecting(grid.Owner, index, _looseEntities,
            flags: LookupFlags.Dynamic | LookupFlags.Sundries | LookupFlags.Approximate, gridComp: grid.Comp);
        foreach (var uid in _looseEntities)
        {
            if (!ImpactAlive(grid.Owner) || grid.Comp.Deleted)
                break;
            if (!ImpactAlive(uid) || !_xformQuery.TryComp(uid, out var xform) || xform.Anchored ||
                xform.ParentUid != grid.Owner || _mapSystem.LocalToTile(grid.Owner, grid.Comp, xform.Coordinates) != index ||
                !_physicsQuery.TryComp(uid, out var body) || body.InvMass <= 0f)
                continue;

            // don't throw if buckled
            if (_buckle.IsBuckled(uid, _buckleQuery.CompOrNull(uid)))
                continue;

            // don't throw them if they have magboots
            if (TryComp<MovedByPressureComponent>(uid, out var moved) && !moved.Enabled)
                continue;

            if (speed > _minThrowVelocity)
            {
                _stuns.TryKnockdown(uid, _impactArmor.ImpactDuration(uid, TimeSpan.FromSeconds(5)), true); // Mono
                if (ImpactAlive(uid) && !body.Deleted && !xform.Deleted)
                    _throwing.TryThrow(uid, direction, body, xform, _projQuery, speed, playSound: false);
            }
            else
            {
                _physics.ApplyLinearImpulse(uid, direction * body.Mass, body: body);
            }
        }
    }

    /// <summary>
    /// Mono - Check whether this impact should be logged to admins.
    /// Used to prevent spamming logs.
    /// </summary>
    private bool CheckShouldLog(EntityUid uid)
    {
        return !_impactedAt.TryGetValue(uid, out var previous) || _gameTiming.CurTime >= previous + _adminLogSpacing;
    }
    // Mono End
}
