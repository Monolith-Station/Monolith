using Content.Shared._Mono.CCVar;
using Robust.Shared.Configuration;
using Robust.Shared.Map.Components;
using Robust.Shared.Physics.Components;
using Content.Shared._Mono.Sensors;

namespace Content.Shared._Mono.Detection;

/// <summary>
///     Handles the logic for grid and entity detection.
/// </summary>
public sealed partial class DetectionSystem : EntitySystem
{
    [Dependency] private IConfigurationManager _cfg = default!;
    [Dependency] private SharedTransformSystem _xform = default!;

    private float _thermalMul;
    private float _visualMul;
    private const float MediumMass = 300;
    private const float LargeMass = 600;
    private const float HugeMass = 1000;
    private const float SupermassiveMass = 2000;

    public override void Initialize()
    {
        base.Initialize();

        Subs.CVar(_cfg, MonoCVars.ThermalDetectionMultiplier, value => _thermalMul = value, true);
        Subs.CVar(_cfg, MonoCVars.VisualDetectionMultiplier, value => _visualMul = value, true);
    }

    public DetectionLevel IsGridDetected(Entity<MapGridComponent?> grid, EntityUid byUid)
    {
        if (!Resolve(grid, ref grid.Comp))
            return DetectionLevel.Undetected;

        var byXform = Transform(byUid);
        var observerGrid = byXform.GridUid ?? byUid;

        var comp = EnsureComp<DetectionRangeMultiplierComponent>(observerGrid);

        if (comp.AlwaysDetect)
            return DetectionLevel.Detected;

        var gridAABB = grid.Comp.LocalAABB;
        var gridDiagonal = MathF.Sqrt(gridAABB.Width * gridAABB.Width + gridAABB.Height * gridAABB.Height);

        const float visualRangeFloor = 500f;
        const float visualMaxRange = 3000f;
        var visualRadius = comp.VisualMultiplier > 0f
            ? MathF.Min(visualMaxRange, MathF.Max(visualRangeFloor, gridDiagonal * comp.VisualMultiplier * _visualMul * 12))
            : 0f;

        var thermalSig = TryComp<ThermalSignatureComponent>(grid, out var sigComp)
            ? MathF.Max(sigComp.TotalHeat, 0f)
            : 0f;
        var thermalRadius = MathF.Sqrt(thermalSig) * comp.InfraredMultiplier * _thermalMul;

        if (TryComp<DetectedAtRangeMultiplierComponent>(grid, out var compAt))
        {
            visualRadius *= compAt.VisualMultiplier;
            thermalRadius *= compAt.InfraredMultiplier;
            visualRadius += compAt.VisualBias;
            if (comp.VisualMultiplier > 0f)
                visualRadius = MathF.Min(visualMaxRange, MathF.Max(visualRangeFloor, visualRadius));
        }

        var level = DetectionLevel.Undetected;

        var xform = Transform(grid);
        if (!xform.Coordinates.TryDistance(EntityManager, byXform.Coordinates, out var distance))
            return DetectionLevel.Undetected;

        if (visualRadius > 0f && distance <= visualRadius)
            level = DetectionLevel.Detected;
        else if ((thermalRadius > 0f && distance < thermalRadius)
                 || IsEsmDetected(observerGrid, grid, distance, byXform, xform))
            level = DetectionLevel.PartialDetected;

        if (TryComp<GridSensorsComponent>(observerGrid, out var gs))
        {
            var netTarget = GetNetEntity(grid.Owner);
            if (gs.Contacts.TryGetValue(netTarget, out var contact)
                && contact.Level != DetectionLevel.Undetected)
            {
                level = BestLevel(level, contact.Level);
            }
        }

        return level;
    }

    private static DetectionLevel BestLevel(DetectionLevel a, DetectionLevel b)
    {
        return (int)a <= (int)b ? a : b;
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

    public MassLevel CheckMass(Entity<MapGridComponent?> grid)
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

    private bool IsEsmDetected(
        EntityUid observerGrid,
        EntityUid targetGrid,
        float distance,
        TransformComponent byXform,
        TransformComponent targetXform)
    {
        if (byXform.MapID != targetXform.MapID)
            return false;

        var delta = _xform.GetWorldPosition(targetXform) - _xform.GetWorldPosition(byXform);
        var bearing = delta.ToWorldAngle();

        var passiveSens = 0f;
        var obsQuery = EntityQueryEnumerator<ShipSensorComponent, TransformComponent>();
        while (obsQuery.MoveNext(out _, out var sens, out var sx))
        {
            if (sx.GridUid != observerGrid)
                continue;
            if (sens.SensorType != SensorType.PassiveRadar)
                continue;
            if (!sens.Enabled)
                continue;

            if (sens.ArcDegrees < 360f)
            {
                Angle center;
                if (sens.GridRelativeArc)
                    center = _xform.GetWorldRotation(observerGrid) + Angle.FromDegrees(sens.ArcOffset + 90);
                else
                    center = Angle.FromDegrees(sens.ArcOffset + 90);

                var half = Angle.FromDegrees(sens.ArcDegrees * 0.5f);
                if (Math.Abs(Angle.ShortestDistance(center, bearing).Theta) > half.Theta)
                    continue;
            }

            passiveSens = MathF.Max(passiveSens, sens.Sensitivity);
        }

        if (passiveSens <= 0f)
            return false;

        var tgtQuery = EntityQueryEnumerator<ShipSensorComponent, TransformComponent>();
        while (tgtQuery.MoveNext(out _, out var esens, out var ex))
        {
            if (ex.GridUid != targetGrid)
                continue;
            if (!esens.Enabled || !esens.ActiveMode)
                continue;

            if (esens.SensorType != SensorType.ActiveRadar)
                continue;

            var kilowatts = esens.Sensitivity * 25f;
            if (distance <= passiveSens * MathF.Sqrt(kilowatts) * 10f)
                return true;
        }

        return false;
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
