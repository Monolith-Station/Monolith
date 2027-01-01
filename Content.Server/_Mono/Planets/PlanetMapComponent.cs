using Content.Shared.Maps;
using Robust.Shared.Prototypes;
using Robust.Shared.Serialization.TypeSerializers.Implementations.Custom;

namespace Content.Server._Mono.Planets;

[RegisterComponent]
public sealed partial class PlanetMapComponent : Component
{
    [DataField]
    public string Parallax = "bedrock";

    /// <summary>
    /// Use this map as Z0 when combining separately loaded levels.
    /// </summary>
    [DataField]
    public bool ZLevelOrigin;

    /// <summary>
    /// Floor beneath the mapped surface, filled before the biome places rock walls.
    /// </summary>
    [DataField]
    public ProtoId<ContentTileDefinition>? SubsoilTile;

    /// <summary>
    /// Buried cells by biome chunk origin, one bit per tile in row-major order.
    /// </summary>
    [DataField]
    public Dictionary<Vector2i, ulong>? Subsoil;

    /// <summary>Seabed used inside the mapped coastal shelf.</summary>
    [DataField]
    public ProtoId<ContentTileDefinition>? ShallowTile;

    /// <summary>Shallow water by biome chunk origin, one bit per tile in row-major order.</summary>
    [DataField]
    public Dictionary<Vector2i, ulong>? Shallows;
}
// Only excludes a grid from garbage clean really.
