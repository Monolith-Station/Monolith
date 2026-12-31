using Content.Server._KS14.Packet.Attributes;
using Content.Server._KS14.Packet.Components;
using Content.Server._KS14.Raycast;
using Robust.Shared.Prototypes;

namespace Content.Server._KS14.Packet.States.Calls;

public sealed class RaycastCall : DeviceCall
{
    // Mono Start
    [PacketField(PacketFieldType.Accepts)]
    public int Amount { get; set; } = 1;
    [PacketField(PacketFieldType.Accepts)]
    public float Angle { get; set; } = 30f;
    [PacketField(PacketFieldType.Accepts)]
    public float Range { get; set; } = 5f;

    [PacketField(PacketFieldType.Returns)]
    public RaycastData[] Results { get; set; } = [];
    // Mono End
    protected override void GetCall(EntityUid entity, PacketSystem packetSystem, EntityManager entityMan, IPrototypeManager protoMan, PacketExecutorComponent executor)
    {
        Results = entityMan.TryGetComponent<BasicRaycasterComponent>(entity, out var raycaster)
            ? packetSystem.RaycasterSystem.Raycast((entity, raycaster), Amount, Angle, Range)
            : [];
    }
}
