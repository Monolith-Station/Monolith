using Robust.Shared.GameStates;

namespace Content.Shared._Mono.Expeditions;

[ByRefEvent]
public record struct DistrictExcavatedEvent(Vector2i Tile);

[RegisterComponent, NetworkedComponent]
public sealed partial class DistrictBedrockComponent : Component
{
}

[RegisterComponent, NetworkedComponent, AutoGenerateComponentState]
public sealed partial class DistrictSurfaceComponent : Component
{
    /// <summary>Open stairwells in the streamed terrain. Unloaded ground elsewhere still supports walkers.</summary>
    [AutoNetworkedField]
    public List<Vector2i> Openings = new();
}
