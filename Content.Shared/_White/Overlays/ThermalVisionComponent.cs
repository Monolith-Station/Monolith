using Content.Shared.Actions;
using Robust.Shared.GameStates;
using Robust.Shared.Prototypes;

namespace Content.Shared._White.Overlays;

[RegisterComponent, NetworkedComponent]
public sealed partial class ThermalVisionComponent : SwitchableVisionOverlayComponent
{
    public override EntProtoId? ToggleAction { get; set; } = "ToggleThermalVision";

    public override Color Color { get; set; } = Color.FromHex("#d06764");

    [DataField]
    public float LightRadius = 2f;

    // Mono Start
    /// <summary>
    /// Radius of the equipment's thermal lens in thousandths of the viewport height. Zero disables the lens mask.
    /// </summary>
    [DataField]
    public float ViewCircleRadius = 420f;

    /// <summary>
    /// Vertical sensor resolution in pixels. Zero uses the native viewport resolution.
    /// </summary>
    [DataField]
    public int SensorResolution;
    // Mono End
}

public sealed partial class ToggleThermalVisionEvent : InstantActionEvent;
