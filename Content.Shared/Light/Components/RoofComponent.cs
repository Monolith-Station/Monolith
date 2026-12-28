using Robust.Shared.GameStates;

namespace Content.Shared.Light.Components;

/// <summary>
/// Will draw shadows over tiles flagged as roof tiles on the attached grid. ImplicitRoofComponent will get removed if the grid has this component.
/// </summary>
[RegisterComponent, NetworkedComponent, AutoGenerateComponentState]
public sealed partial class RoofComponent : Component
{
    public const int ChunkSize = 8;

    [DataField, AutoNetworkedField]
    public Color Color = Color.Black;

    /// <summary>
    /// Chunk origin and bitmask of value in chunk.
    /// </summary>
    [DataField, AutoNetworkedField]
    public Dictionary<Vector2i, ulong> Data = new();

    // Mono Start - eris-webserv/Monolith pzn_planet_redo
    /// <summary>
    /// Roofs projected from higher CE maps, rebuilt on load. Null outside a map network.
    /// </summary>
    [AutoNetworkedField]
    public Dictionary<Vector2i, ulong>? ZLevelData;

    /// <summary>
    /// Transparent cover that stops precipitation without casting a shadow.
    /// </summary>
    [AutoNetworkedField]
    public Dictionary<Vector2i, ulong>? ZLevelWeatherData;
}

[ByRefEvent]
public readonly record struct RoofChangedEvent(Vector2i Index);
// Mono End
