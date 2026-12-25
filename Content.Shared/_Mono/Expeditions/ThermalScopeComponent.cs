using Robust.Shared.GameStates;

namespace Content.Shared._Mono.Expeditions;

[RegisterComponent, NetworkedComponent]
public sealed partial class ThermalScopeComponent : Component
{
    /// <summary>
    /// Display width and height in thousandths of viewport height.
    /// </summary>
    [DataField(required: true)]
    public Vector2i Size;

    [DataField(required: true)]
    public int SensorResolution;

    /// <summary>
    /// Maximum number of occluders between the user and a heat signature. Zero requires clear sight.
    /// </summary>
    [DataField(required: true)]
    public int MaxWalls;

    /// <summary>
    /// Maximum user-to-target distance in meters when the target is behind cover.
    /// </summary>
    [DataField(required: true)]
    public float WallRange;

    /// <summary>
    /// Maximum distance in meters from the target to the nearest occluder along the sightline.
    /// </summary>
    [DataField(required: true)]
    public float WallProximity;

    [DataField(required: true)]
    public ScopeReticle Reticle;

    [DataField]
    public bool WhiteHot;

    [DataField]
    public bool Readout = true;

    [DataField]
    public Color Color = Color.White;

    public bool DisplayOff;
    public bool? LocalWhiteHot;
}

public enum ScopeReticle : byte
{
    Brackets,
    Chevron,
}
