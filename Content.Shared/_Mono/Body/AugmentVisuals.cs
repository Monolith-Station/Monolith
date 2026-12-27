using System.Numerics;
using Robust.Shared.GameStates;
using Robust.Shared.Map;
using Robust.Shared.Serialization;

namespace Content.Shared._Mono.Body;

[Serializable, NetSerializable]
public sealed class KineticWaveEvent(NetCoordinates origin, Vector2 axis, float range, float cosine, float power) : EntityEventArgs
{
    public NetCoordinates Origin = origin;
    public Vector2 Axis = axis;
    public float Range = range;
    public float Cosine = cosine;
    public float Power = power;
}

[Serializable, NetSerializable]
public enum CirculatoryMode : byte
{
    Blood,
    Oxygen,
    Perfusion,
}

[RegisterComponent, NetworkedComponent, AutoGenerateComponentState]
public sealed partial class CirculatoryFlowComponent : Component
{
    [AutoNetworkedField] public EntityUid Recipient;
    [AutoNetworkedField] public CirculatoryMode Mode;
    [AutoNetworkedField] public bool Transferring;
}
