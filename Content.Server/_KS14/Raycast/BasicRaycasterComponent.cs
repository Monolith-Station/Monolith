using Content.Server._KS14.Packet;

namespace Content.Server._KS14.Raycast;

[RegisterComponent]
public sealed partial class BasicRaycasterComponent : Component
{
    [DataField]
    public int MaxRaycastAmount = 10;

    [DataField]
    public float MaxAngle = 90f;

    [DataField]
    public float MaxRange = 5f;
}

public sealed class RaycastData(string name, float range) : IPacketSerializable
{
    public string Name = name;
    public float Range = range;
}
