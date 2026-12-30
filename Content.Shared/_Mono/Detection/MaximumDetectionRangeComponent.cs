using Robust.Shared.GameStates;

namespace Content.Shared._Mono.Detection;

/// <summary>
/// Limits the range at which sensors can detect a grid.
/// </summary>
[RegisterComponent, NetworkedComponent, AutoGenerateComponentState]
public sealed partial class MaximumDetectionRangeComponent : Component
{
    [DataField, AutoNetworkedField]
    public int Range = 8192;

    /// <summary>
    /// Also limit the grid's IFF broadcast to this range.
    /// </summary>
    [DataField, AutoNetworkedField]
    public bool ApplyOnIffOn;
}