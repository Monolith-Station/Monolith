using System.Numerics;
using Robust.Shared.GameStates;
using Robust.Shared.Map;
using Robust.Shared.Serialization;

namespace Content.Shared._Mono.Fold;

[RegisterComponent, NetworkedComponent, AutoGenerateComponentState(true), AutoGenerateComponentPause]
public sealed partial class FoldProjectorComponent : Component
{
    [DataField(required: true)] public Color FirstColor;
    [DataField(required: true)] public Color SecondColor;
    [DataField] public float Range = 4096f;
    [AutoNetworkedField] public uint Sequence;
    [AutoNetworkedField] public bool Second;
    [AutoNetworkedField, AutoPausedField] public TimeSpan NextReset;

    public Color CurrentColor => Second ? SecondColor : FirstColor;
}

[RegisterComponent, NetworkedComponent, AutoGenerateComponentState, UnsavedComponent]
public sealed partial class FoldSurfaceComponent : Component
{
    [AutoNetworkedField] public NetEntity Projector;
    [AutoNetworkedField] public uint Sequence;
    [AutoNetworkedField] public bool Second;
    [AutoNetworkedField] public Color Color;
    [AutoNetworkedField] public Vector2 Normal;
}

[RegisterComponent, NetworkedComponent, AutoGenerateComponentState, UnsavedComponent]
public sealed partial class FoldPullComponent : Component
{
    [AutoNetworkedField] public EntityUid Near;
    [AutoNetworkedField] public EntityUid Far;
    [AutoNetworkedField] public NetEntity Gun;
    [AutoNetworkedField] public uint NearSequence;
    [AutoNetworkedField] public uint FarSequence;
}

[Serializable, NetSerializable]
public sealed class FoldTraceEvent(MapCoordinates start, Vector2 end, Color color) : EntityEventArgs
{
    public readonly MapCoordinates Start = start;
    public readonly Vector2 End = end;
    public readonly Color Color = color;
}
