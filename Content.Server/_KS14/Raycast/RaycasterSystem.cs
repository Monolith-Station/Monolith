// Mono Start
using Content.Server.Power.Components;
using Content.Shared._Mono.Sensors;
// Mono End
using Content.Shared.Physics;
using Robust.Server.GameObjects;
using Robust.Shared.Map;
using Robust.Shared.Physics;

namespace Content.Server._KS14.Raycast;

public sealed partial class RaycasterSystem : EntitySystem
{
    [Dependency] private PhysicsSystem _physics = default!;
    [Dependency] private SharedTransformSystem _transform = default!;

    public RaycastData[] Raycast(Entity<BasicRaycasterComponent> ent, int amount, float angle, float distance)
    {
        if (amount <= 0 || !float.IsFinite(angle) || !float.IsFinite(distance) || distance <= 0)
            return [];

        var position = _transform.GetMapCoordinates(ent);
        if (position.MapId == MapId.Nullspace)
            return [];

        // Mono Start
        Angle rotation;
        if (TryComp<ShipSensorComponent>(ent, out var sensor))
        {
            if (!sensor.Enabled || TryComp<ApcPowerReceiverComponent>(ent, out var receiver) && !receiver.Powered)
                return [];

            rotation = Angle.FromDegrees(sensor.ArcOffset);
            if (sensor.GridRelativeArc)
                rotation += _transform.GetWorldRotation(Transform(ent).GridUid ?? ent.Owner);
        }
        else
        {
            rotation = _transform.GetWorldRotation(ent) - Math.PI / 2;
        }
        // Mono End
        amount = Math.Clamp(amount, 0, ent.Comp.MaxRaycastAmount);
        distance = Math.Clamp(distance, 0, ent.Comp.MaxRange);
        angle = Math.Clamp(angle, 0, ent.Comp.MaxAngle);
        var results = new List<RaycastData>();
        for (var i = 0; i < amount; i++)
        {
            var offset = amount > 1 ? angle * ((float) i / (amount - 1) - 0.5f) : 0f;
            var direction = (rotation + Angle.FromDegrees(offset)).ToVec();
            var ray = new CollisionRay(position.Position, direction, (int) CollisionGroup.Opaque);
            foreach (var hit in _physics.IntersectRay(position.MapId, ray, distance, ent.Owner, false))
                results.Add(new RaycastData(Name(hit.HitEntity), hit.Distance));
        }

        return [.. results];
    }
}
