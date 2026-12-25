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
