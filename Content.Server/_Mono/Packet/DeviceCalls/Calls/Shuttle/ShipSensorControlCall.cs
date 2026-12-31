using Content.Server._KS14.Packet;
using Content.Server._KS14.Packet.Attributes;
using Content.Server._KS14.Packet.Components;
using Content.Server._KS14.Packet.States;
using Content.Shared._Mono.Sensors;
using Robust.Shared.Prototypes;

namespace Content.Server._Mono.Packet.DeviceCalls.Calls.Shuttle;

public sealed class ShipSensorControlCall : DeviceCall
{
    [PacketField(PacketFieldType.Accepts)]
    public bool? Enabled { get; set; }
    [PacketField(PacketFieldType.Accepts)]
    public bool? ActiveMode { get; set; }
    [PacketField(PacketFieldType.Accepts)]
    public float? ArcOffset { get; set; }

    protected override void GetCall(EntityUid entity, PacketSystem packetSystem, EntityManager entityMan, IPrototypeManager protoMan, PacketExecutorComponent executor)
    {
        if (!entityMan.TryGetComponent<ShipSensorComponent>(entity, out var sensor))
            return;

        var sensors = packetSystem.ShipSensorsSystem;
        sensors.SetEmcon((entity, sensor), Enabled, ActiveMode);
        if (ArcOffset is { } offset)
            sensors.TrySetArc((entity, sensor), offset);
    }
}
