using System.Numerics;
using Content.Shared._Mono.Sensors;
using Robust.Shared.Map.Components;
using Robust.Shared.Physics.Components;

namespace Content.Shared._Mono.Detection;

/// <summary>
///     Handles the logic for grid and entity detection.
/// </summary>
public sealed partial class DetectionSystem : EntitySystem
{
    [Dependency] private SharedTransformSystem _xform = default!;

    private const float MediumMass = 300;
    private const float LargeMass = 600;
    private const float HugeMass = 1000;
    private const float SupermassiveMass = 2000;

    private const float VisualRangeFloor = 500f;
    private const float VisualMaxRange = 3000f;
    private const float DefaultPortableVisualMul = 2f;

    public bool IsIffInRange(EntityUid grid, EntityUid? observer, List<EntityUid>? detectors = null)
    {
        if (!TryComp<MaximumDetectionRangeComponent>(grid, out var limit) || !limit.ApplyOnIffOn)
            return true;

        var target = _xform.GetMapCoordinates(grid);
        if (observer is { } uid && InRange(uid))
            return true;

        if (detectors != null)
        {
            foreach (var source in detectors)
            {
                if (source != observer && InRange(source))
                    return true;
            }
        }

        return false;

        bool InRange(EntityUid source)
        {
            if (!TryComp(source, out TransformComponent? xform))
                return false;

            var origin = xform.Anchored && xform.GridUid is { } ship && !HasComp<GridSensorsComponent>(source)
                ? _xform.GetMapCoordinates(ship)
                : _xform.GetMapCoordinates(xform);
            return origin.MapId == target.MapId &&
                   Vector2.DistanceSquared(origin.Position, target.Position) <= (float)limit.Range * limit.Range;
        }
    }

    public DetectionLevel IsGridDetected(Entity<MapGridComponent?> grid, EntityUid byUid)
    {
        if (!Resolve(grid, ref grid.Comp))
            return DetectionLevel.Undetected;

        if (grid.Owner == byUid)
            return DetectionLevel.Detected;

        var byXform = Transform(byUid);
        if (byXform.GridUid == grid.Owner)
            return DetectionLevel.Detected;

        if (byXform.MapID != Transform(grid.Owner).MapID)
            return DetectionLevel.Undetected;

        if (TryComp<DetectionRangeMultiplierComponent>(byUid, out var observerMul) && observerMul.AlwaysDetect)
            return DetectionLevel.Detected;

        if (TryGetSensorSource(byUid, byXform, out var sensorUid, out var gs))
        {
            if (TryComp<DetectionRangeMultiplierComponent>(sensorUid, out var rangeMul)
                && rangeMul.AlwaysDetect)
                return DetectionLevel.Detected;

            return gs != null && gs.Returns.TryGetValue(GetNetEntity(grid.Owner), out var contact)
                ? contact.Level : DetectionLevel.Undetected;
        }

        return GetPortableVisualLevel(grid, byUid);
    }

    public DetectionLevel IsGridDetected(Entity<MapGridComponent?> grid, IEnumerable<EntityUid> byUids)
    {
        var bestLevel = DetectionLevel.Undetected;
        foreach (var uid in byUids)
        {
            var level = IsGridDetected(grid, uid);
            if (level == DetectionLevel.Detected)
                return level;

            if ((int)level < (int)bestLevel)
                bestLevel = level;
        }
        return bestLevel;
    }

    private MassLevel CheckMass(Entity<MapGridComponent?> grid)
    {
        var physics = Comp<PhysicsComponent>(grid);

        if (physics.FixturesMass >= SupermassiveMass)
            return MassLevel.Supermassive;
        if (physics.FixturesMass >= HugeMass)
            return MassLevel.Huge;
        if (physics.FixturesMass >= LargeMass)
            return MassLevel.Large;
        if (physics.FixturesMass >= MediumMass)
            return MassLevel.Medium;
        return physics.FixturesMass >= 0 ? MassLevel.Small : MassLevel.Unknown;
    }

    public string HandleUnknownMassLabel(Entity<MapGridComponent?> grid)
    {
        var massLevel = CheckMass(grid);
        var massLevelKey = massLevel.ToString().ToLowerInvariant();

        return Loc.GetString("shuttle-console-signature-unknown", ("mass", massLevelKey));
    }

    public string GetSignatureLabel(EntityUid target, EntityUid observer)
    {
        if (!TryGetObserverContact(observer, target, out var contact))
        {
            var level = IsGridDetected((target, null), observer);
            return level == DetectionLevel.PartialDetected
                ? Loc.GetString("shuttle-console-signature-infrared")
                : HandleUnknownMassLabel((target, null));
        }

        var flags = contact.Flags;

        if ((flags & SensorContactFlags.ActiveRadar) != 0 ||
            (flags & SensorContactFlags.Decoy) != 0)
        {
            TryComp(target, out MapGridComponent? grid);
            var massLabel = HandleUnknownMassLabel((target, grid));
            return Loc.GetString("shuttle-console-signature-radar-lock",
                ("label", massLabel),
                ("strength", (int)contact.LockStrength));
        }

        if ((flags & SensorContactFlags.Visual) != 0)
            return HandleUnknownMassLabel((target, null));

        if ((flags & SensorContactFlags.PassiveRadar) != 0)
            return Loc.GetString("shuttle-console-signature-em");

        return (flags & SensorContactFlags.Infrared) != 0 ? Loc.GetString("shuttle-console-signature-infrared") : HandleUnknownMassLabel((target, null));
    }

    private bool TryGetObserverContact(EntityUid observer, EntityUid target, out SensorReturn contact)
    {
        contact = default;

        var xform = Transform(observer);
        if (!TryGetSensorSource(observer, xform, out _, out var sensors) || sensors == null)
            return false;

        var netTarget = GetNetEntity(target);
        return sensors.Returns.TryGetValue(netTarget, out contact)
               && contact.Level != DetectionLevel.Undetected;
    }

    private bool TryGetSensorSource(
        EntityUid observer,
        TransformComponent xform,
        out EntityUid sensorUid,
        out GridSensorsComponent? sensors)
    {
        sensorUid = observer;
        if (TryComp(observer, out sensors))
            return true;

        if (!xform.Anchored)
            return false;

        if (xform.GridUid is not { } gridUid)
            return false;

        if (!TryComp<GridSensorsComponent>(gridUid, out var gridSensors))
            return false;

        sensorUid = gridUid;
        sensors = gridSensors;
        return true;
    }

    private DetectionLevel GetPortableVisualLevel(Entity<MapGridComponent?> grid, EntityUid observer)
    {
        if (!Resolve(grid, ref grid.Comp, false))
            return DetectionLevel.Undetected;

        var visualMul = DefaultPortableVisualMul;
        if (TryComp<DetectionRangeMultiplierComponent>(observer, out var mul))
        {
            if (mul.AlwaysDetect)
                return DetectionLevel.Detected;
            if (mul.VisualMultiplier > 0f)
                visualMul = mul.VisualMultiplier;
        }

        var aabb = grid.Comp.LocalAABB;
        var diagonal = MathF.Sqrt(aabb.Width * aabb.Width + aabb.Height * aabb.Height);
        var visualRange = MathF.Min(VisualMaxRange, MathF.Max(VisualRangeFloor, diagonal * visualMul * 12f));

        var observerPos = _xform.GetWorldPosition(observer);
        var targetPos = _xform.GetWorldPosition(grid.Owner);
        var dist = Vector2.Distance(observerPos, targetPos);

        return dist <= visualRange ? DetectionLevel.Detected : DetectionLevel.Undetected;
    }
}

public enum DetectionLevel
{
    Detected = 0,
    PartialDetected = 1,
    Undetected = 2,
}

public enum MassLevel
{
    Unknown = 0,
    Small = 1,
    Medium = 2,
    Large = 3,
    Huge = 4,
    Supermassive = 5,
}
