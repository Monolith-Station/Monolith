namespace Content.Client.Power.Visualizers;

[RegisterComponent]
public sealed partial class CableVisualizerComponent : Component
{
    [DataField("statePrefix")]
    public string? StatePrefix;

    /// <summary>
    /// Mono - Select the cable's connection state in camera space so off-center wires line up across rotated grids.
    /// </summary>
    [DataField]
    public bool ViewRelative;
}
