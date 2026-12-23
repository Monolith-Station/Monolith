using System.Numerics;
using Content.Server.Destructible;
using Content.Shared._Mono.PowerTransmission;
using Content.Shared.Damage;
using Content.Shared.FixedPoint;
using Content.Shared.Item;
using Content.Shared.Maps;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Robust.Shared.Physics;
using Robust.Shared.Physics.Collision.Shapes;
using Robust.Shared.Physics.Components;
using Robust.Shared.Utility;

namespace Content.Server._Mono.PowerTransmission;

public sealed partial class PowerTransmissionLaserSystem
{
    [Dependency] private DamageableSystem _damage = default!;
    [Dependency] private SharedMapSystem _maps = default!;
    [Dependency] private TurfSystem _turf = default!;

    private readonly HashSet<EntityUid> _targets = new();
    private readonly PolygonShape _beamSlice = new();
    private List<Entity<MapGridComponent>> _grids = new();
    private readonly Dictionary<Entity<MapGridComponent>, HashSet<Vector2i>> _holes = new();
    private readonly List<(Vector2i, Tile)> _tiles = new();

    private void DamageBeam(PowerTransmissionBeamComponent beam, MapId map)
    {
        var start = beam.FlowWatts < 0f ? beam.End : beam.Start;
        var delta = beam.FlowWatts < 0f ? beam.Start - beam.End : beam.End - beam.Start;
        var length = delta.Length();
        if (beam.FlowWatts == 0f || length < 0.001f)
            return;

        var axis = delta / length;
        var angle = new Angle(Math.Atan2(axis.Y, axis.X));
        _targets.Clear();
        _holes.Clear();
        var side = new Vector2(axis.Y, -axis.X);
        foreach (var strip in _path.Sections)
        {
            var span = strip.End - strip.Start;
            if (span >= 0.001f)
                TraceSection(beam, map, start + side * strip.Offset, axis, angle, strip.Start, span, strip.Radius);
        }

        foreach (var target in _targets)
        {
            if (target == beam.Source || target == beam.Receiver || TerminatingOrDeleted(target) ||
                EntityManager.IsQueuedForDeletion(target))
                continue;

            var distance = Vector2.Dot(_transform.GetWorldPosition(target) - start, axis);
            var damage = PowerTransmissionBeamComponent.DamagePerTick(beam.PowerAt(distance));
            if (damage.Structural <= 0)
                continue;

            if (HasComp<ItemComponent>(target) && !HasComp<DestructibleComponent>(target) &&
                damage.Structural >= (CompOrNull<PhysicsComponent>(target)?.FixturesMass ?? 0f))
            {
                QueueDel(target);
                continue;
            }

            if (!TryComp<DamageableComponent>(target, out var damageable))
                continue;

            var hit = new DamageSpecifier();
            var remaining = int.MaxValue - damageable.TotalDamage.Value;
            Add("Heat", damage.Heat);
            Add("Shock", damage.Shock);
            Add("Structural", damage.Structural);
            if (!hit.Empty)
                _damage.TryChangeDamage(target, hit, damageable: damageable, origin: beam.FlowWatts > 0 ? beam.Source : beam.Receiver);

            void Add(string type, double amount)
            {
                if (remaining <= 0 || !damageable.Damage.DamageDict.ContainsKey(type))
                    return;

                // Both the individual channels and their sum must fit in FixedPoint2.
                var value = FixedPoint2.New(Math.Min(amount, MathF.BitDecrement(remaining / 100f)));
                if (value <= 0)
                    return;
                hit.DamageDict[type] = value;
                remaining -= value.Value;
            }
        }

        foreach (var (grid, holes) in _holes)
        {
            if (!grid.Comp.Running)
                continue;
            _tiles.Clear();
            foreach (var index in holes)
                _tiles.Add((index, Tile.Empty));
            _maps.SetTiles(grid, _tiles);
        }
    }

    private void TraceSection(PowerTransmissionBeamComponent beam, MapId map, Vector2 start, Vector2 axis,
        Angle angle, float from, float length, float radius)
    {
        // Keep the broadphase narrow on long diagonals. A target spanning two slices is still hit once.
        var slices = (int) MathF.Ceiling(length / 16f);
        var span = length / slices;
        _beamSlice.SetAsBox(span / 2 + PhysicsConstants.LinearSlop, radius);
        for (var i = 0; i < slices; i++)
        {
            var center = start + axis * (from + (i + 0.5f) * span);
            var bounds = new Box2Rotated(Box2.CenteredAround(center, new Vector2(span, radius * 2)), angle, center);
            var pose = new Robust.Shared.Physics.Transform(center, angle);
            _lookup.GetEntitiesIntersecting(map, _beamSlice, pose, _targets, LookupFlags.Uncontained);
            _grids.Clear();
            _maps.FindGridsIntersecting(map, bounds, ref _grids, approx: true);
            foreach (var grid in _grids)
            {
                var inverse = _transform.GetInvWorldMatrix(grid.Owner);
                var local = Vector2.Transform(center, inverse);
                var along = Vector2.TransformNormal(axis, inverse);
                var across = new Vector2(-along.Y, along.X);
                var padding = (Math.Abs(along.X) + Math.Abs(along.Y)) * grid.Comp.TileSize / 2;
                foreach (var tile in _maps.GetTilesIntersecting(grid.Owner, grid.Comp, bounds))
                {
                    var def = _turf.GetContentTileDefinition(tile);
                    if (def.Indestructible)
                        continue;

                    var relative = _maps.TileCenterToVector(grid, tile.GridIndices) - local;
                    var depth = Vector2.Dot(relative, along);
                    if (Math.Abs(depth) >= span / 2 + padding || Math.Abs(Vector2.Dot(relative, across)) >= radius + padding)
                        continue;

                    var distance = from + (i + 0.5f) * span + depth;
                    if (PowerTransmissionBeamComponent.DamagePerTick(beam.PowerAt(distance)).Structural >= def.Mass)
                        _holes.GetOrNew(grid).Add(tile.GridIndices);
                }
            }
        }
    }
}
