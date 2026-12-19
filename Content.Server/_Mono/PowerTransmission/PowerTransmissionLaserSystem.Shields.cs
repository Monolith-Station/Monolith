using System.Numerics;
using Content.Server._Mono.Ships;
using Content.Shared._CE.ZLevels.Core.EntitySystems;
using Content.Shared._Crescent.ShipShields;
using Content.Shared._Mono.PowerTransmission;
using Content.Shared._Mono.Ships;
using Content.Shared.Damage;
using Robust.Shared.Map.Components;

namespace Content.Server._Mono.PowerTransmission;

[RegisterComponent]
public sealed partial class PowerTransmissionLaserImmuneComponent : Component;

public sealed partial class PowerTransmissionLaserSystem
{
    [Dependency] private SharedShipShieldShellSystem _shells = default!;
    [Dependency] private ShipShieldCollisionSystem _contacts = default!;
    [Dependency] private ShipShieldProjectorSystem _projectors = default!;
    [Dependency] private CESharedZLevelsSystem _levels = default!;

    private readonly List<Interception> _hits = new();
    private readonly List<BeamShieldMask> _masks = new();
    private readonly BeamPath _path = new();

    private readonly record struct Interception(EntityUid Shield, BeamShieldMask Mask, Vector2 Point);

    private bool TraceShields(EntityUid source, EntityUid receiver, Vector2 start, Vector2 end, bool reverse = false)
    {
        _hits.Clear();
        _masks.Clear();
        var origin = Transform(source);
        var otherGrid = CompOrNull<TransformComponent>(receiver)?.GridUid;
        var altitude = _levels.GetAbsoluteAltitude(source);
        var delta = end - start;
        var length = delta.Length();
        _path.Reset(length, receiver == EntityUid.Invalid);
        if (length < 0.001f)
            return false;

        var axis = (reverse ? -delta : delta) / length;
        var side = new Vector2(axis.Y, -axis.X);
        const float radius = PowerTransmissionBeamComponent.Radius;

        var projectors = EntityQueryEnumerator<ShipShieldProjectorComponent, TransformComponent>();
        while (projectors.MoveNext(out var uid, out var shield, out var xform))
        {
            if (xform.GridUid is { } grid && (grid == origin.GridUid || grid == otherGrid))
                continue;
            if (_shells.IsSolid(shield) && _shells.TryGetSlice((uid, shield), origin.MapUid, altitude, out var radii))
                Check(uid, xform, radii);
        }

        var bubbles = EntityQueryEnumerator<ShipShieldComponent, ShipShieldVisualsComponent, TransformComponent>();
        while (bubbles.MoveNext(out var uid, out var bubble, out var visuals, out var xform))
        {
            if (xform.MapID != origin.MapID || bubble.Shielded == origin.GridUid || bubble.Shielded == otherGrid ||
                EntityManager.IsQueuedForDeletion(uid) || !TryComp<MapGridComponent>(bubble.Shielded, out var grid))
                continue;
            Check(uid, xform, (grid.LocalAABB.Size + new Vector2(visuals.Padding)) * 0.5f);
        }
        if (_hits.Count == 0)
            return false;

        // Only unoccluded strips can hit another shield farther down the beam.
        _hits.Sort(static (a, b) => a.Mask.Distance.CompareTo(b.Mask.Distance));
        var blocked = 0f;
        for (var i = 0; i < _hits.Count; i++)
        {
            var hit = _hits[i];
            var loss = _path.Clip(hit.Mask);
            if (loss <= blocked)
                continue;

            _hits[_masks.Count] = hit;
            _masks.Add(hit.Mask with { Blocked = loss });
            blocked = loss;
            if (blocked >= 1f)
                return true;
        }

        return false;

        void Check(EntityUid uid, TransformComponent xform, Vector2 radii)
        {
            var (center, rotation) = _transform.GetWorldPositionRotation(xform);
            var relative = center - (reverse ? end : start);
            var along = Vector2.Dot(relative, axis);
            var across = Vector2.Dot(relative, side);
            var forward = (-rotation).RotateVec(axis);
            var lateral = new Vector2(forward.Y, -forward.X);
            var x = forward * radii;
            var y = lateral * radii;
            var reach = x.Length();
            var span = y.Length();
            if (along + reach <= 0f || along - reach >= length || MathF.Abs(across) >= span + radius)
                return;

            // Project the ellipse onto the beam width, clipping at either end of the finite shot.
            var skew = Vector2.Dot(x, y);
            var left = Math.Max(-radius, across + Edge(-1f));
            var right = Math.Min(radius, across + Edge(1f));
            if (left >= right)
                return;

            var offset = (left + right) * 0.5f;
            var t = Math.Clamp((offset - across) / span, -1f, 1f);
            var mid = along + skew / span * t;
            var half = radii.X * radii.Y / span * MathF.Sqrt(1f - t * t);
            var distance = mid - half >= 0f ? mid - half : mid + half;
            if (distance < 0f || distance > length)
                return;

            var point = (reverse ? end : start) + axis * distance + side * offset;
            var mask = new BeamShieldMask(GetNetEntity(uid), center, rotation, radii, distance, new Vector2(left, right), 0f);
            _hits.Add(new Interception(uid, mask, point));

            float Edge(float sign)
            {
                var extreme = along + sign * skew / span;
                if (extreme >= 0f && extreme <= length)
                    return sign * span;

                var u = Math.Clamp((Math.Clamp(extreme, 0f, length) - along) / reach, -1f, 1f);
                return (skew * u + sign * radii.X * radii.Y * MathF.Sqrt(1f - u * u)) / reach;
            }
        }
    }

    private void AbsorbBeam(EntityUid uid, PowerTransmissionBeamComponent beam, Interception hit, float fraction)
    {
        var watts = beam.UnblockedPowerAt(hit.Mask.Distance) * fraction;
        if (watts <= 0f)
            return;

        var damage = PowerTransmissionBeamComponent.DamagePerTick(watts);
        var total = (float) (damage.Structural + damage.Heat + damage.Shock);
        if (TryComp<ShipShieldProjectorComponent>(hit.Shield, out var shield))
        {
            _contacts.BeamPressure((hit.Shield, shield), hit.Point, Transform(uid).MapID,
                _levels.GetAbsoluteAltitude(beam.Source), uid, total, fraction);
            if (HasComp<PowerTransmissionLaserImmuneComponent>(hit.Shield))
                return;

            var spec = new DamageSpecifier
            {
                DamageDict =
                {
                    ["Structural"] = Math.Min(damage.Structural, shield.MaxCapacity),
                    ["Heat"] = damage.Heat,
                    ["Shock"] = damage.Shock,
                },
            };
            _projectors.AbsorbHit((hit.Shield, shield), spec);
        }
        else if (TryComp<ShipShieldComponent>(hit.Shield, out var bubble) &&
                 TryComp<ShipShieldEmitterComponent>(bubble.Source, out var emitter) &&
                 !HasComp<PowerTransmissionLaserImmuneComponent>(bubble.Source) && emitter.Damage <= emitter.DamageLimit)
        {
            emitter.Damage = Math.Min(emitter.Damage + total, emitter.DamageLimit + emitter.HealPerSecond + 1f);
        }
    }
}
