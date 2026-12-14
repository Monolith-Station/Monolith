using Content.Shared._Mono.CCVar;
using Content.Shared._Mono.Sensors;
using Robust.Shared.Configuration;
using Robust.Shared.Map.Components;
using Robust.Shared.Physics.Components;

namespace Content.Shared._Mono.Detection;

/// <summary>
///     Handles the logic for grid and entity detection.
/// </summary>
public sealed partial class DetectionSystem : EntitySystem
{
    [Dependency] private IConfigurationManager _cfg = default!;

    private const float MediumMass = 300;
    private const float LargeMass = 600;
    private const float HugeMass = 1000;
    private const float SupermassiveMass = 2000;

    public override void Initialize()
    {
        base.Initialize();
        Subs.CVar(_cfg, MonoCVars.ThermalDetectionMultiplier, _ => { }, true);
        Subs.CVar(_cfg, MonoCVars.VisualDetectionMultiplier, _ => { }, true);
    }

    public DetectionLevel IsGridDetected(Entity<MapGridComponent?> grid, EntityUid byUid)
    {
        if (!Resolve(grid, ref grid.Comp))
            return DetectionLevel.Undetected;

        var byXform = Transform(byUid);
        var observerGrid = byXform.GridUid ?? byUid;

        if (TryComp<DetectionRangeMultiplierComponent>(observerGrid, out var rangeMul)
            && rangeMul.AlwaysDetect)
            return DetectionLevel.Detected;

        if (!TryComp<GridSensorsComponent>(observerGrid, out var gs))
            return DetectionLevel.Undetected;

        var netTarget = GetNetEntity(grid.Owner);
        if (gs.Contacts.TryGetValue(netTarget, out var contact)
            && contact.Level != DetectionLevel.Undetected)
            return contact.Level;

        return DetectionLevel.Undetected;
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
