using System.Numerics;
using Content.Shared.Maps;
using Content.Shared.Whitelist;
using Robust.Shared.Prototypes;

namespace Content.Server._Mono.Drill;

/// <summary>
/// Drill that destroys tiles. Behavior is based on DrillType.
/// </summary>
[RegisterComponent]
public sealed partial class ShipDrillComponent : Component
{
    /// <summary>Seconds between passes of the drill head.</summary>
    [DataField(required: true)]
    public float Interval;

    internal float Cooldown;

    [DataField]
    public Vector2 DrillOffsets = new(0, 1f);

    [DataField]
    public Vector2 DrillSize = new(2f, 2f);

    /// <summary>
    /// Which target grids can be drilled. Null allows any grid except the drill's own.
    /// </summary>
    [DataField]
    public EntityWhitelist? GridWhitelist;

    [DataField]
    public List<ProtoId<ContentTileDefinition>>? TileWhitelist =
    [
        "FloorCaveDrought", "FloorAsteroidSand", "FloorIce",
        "FloorBasalt", "FloorChromite", "FloorLowDesert",
        "Lattice",
    ];

    [DataField]
    public DrillType? DrillType = default!;
}
