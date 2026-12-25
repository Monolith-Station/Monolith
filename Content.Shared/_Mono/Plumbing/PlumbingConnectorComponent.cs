using Content.Shared.Atmos;
using Robust.Shared.GameStates;
using Robust.Shared.Serialization;
using Robust.Shared.Utility;

namespace Content.Shared._Mono.Plumbing;

[RegisterComponent, NetworkedComponent]
public sealed partial class RpldComponent : Component
{
    [DataField]
    public float RevealRange = 3f;

    [DataField]
    public Color PreviewColor = Color.White.WithAlpha(0.8f);

    [DataField(required: true)]
    public SpriteSpecifier.Rsi Link = default!;
}

[RegisterComponent, NetworkedComponent]
public sealed partial class PlumbingConnectorComponent : Component
{
    [DataField]
    public bool Deployable;

    /// <summary>Unrotated port directions shared by the plumbing nodes and placement preview.</summary>
    [DataField]
    public PipeDirection Duct;

    [DataField]
    public PipeDirection Inlets;

    [DataField]
    public PipeDirection Outlets;

    [DataField]
    public PipeDirection Mixing;

    public PipeDirection Directions => Duct | Inlets | Outlets | Mixing;

    [DataField]
    public SpriteSpecifier.Rsi Disconnected = new(new("_Mono/Structures/Piping/Plumbing/plumbers.rsi"), "ductConnector");

    [DataField]
    public SpriteSpecifier.Rsi Connected = new(new("_Mono/Structures/Piping/Plumbing/plumbers.rsi"), "ductConnector_connected");

    [DataField]
    public SpriteSpecifier.Rsi OutletDisconnected = new(new("_Mono/Structures/Piping/Plumbing/plumbers.rsi"), "outletConnector");

    [DataField]
    public SpriteSpecifier.Rsi OutletConnected = new(new("_Mono/Structures/Piping/Plumbing/plumbers.rsi"), "outletConnector_connected");

    [DataField]
    public Color InletColor = Color.FromHex("#ff5959");

    [DataField]
    public Color OutletColor = Color.FromHex("#5999ff");

    [DataField]
    public Color MixingColor = Color.FromHex("#59e659");
}

[Serializable, NetSerializable]
public enum PlumbingVisuals : byte
{
    Connections,
    Running,
}

public enum PlumbingVisualLayers : byte
{
    Base,
    Overlay,
    Manifold,
}
