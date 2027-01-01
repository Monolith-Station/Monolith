using Content.Server._KS14.Packet;
using Content.Server._KS14.Packet.Attributes;
using Content.Server._KS14.Packet.Components;
using Content.Server._KS14.Packet.States;
using Content.Server._KS14.Raycast;
using Content.Shared._Mono.Sensors;
using Robust.Shared.Prototypes;

namespace Content.Server._Mono.Packet.DeviceCalls.States;

public sealed class ShipSensorState : DeviceCall
{
    [PacketField(PacketFieldType.Returns)]
    public string SensorType { get; set; } = string.Empty;
    [PacketField(PacketFieldType.Returns)]
    public bool Enabled { get; set; }
    [PacketField(PacketFieldType.Returns)]
    public bool Powered { get; set; }
    [PacketField(PacketFieldType.Returns)]
    public bool ActiveMode { get; set; }
    [PacketField(PacketFieldType.Returns)]
    public float Sensitivity { get; set; }
    [PacketField(PacketFieldType.Returns)]
    public float ArcDegrees { get; set; }
    [PacketField(PacketFieldType.Returns)]
    public float ArcOffset { get; set; }
    [PacketField(PacketFieldType.Returns)]
    public bool ArcConfigurable { get; set; }
    [PacketField(PacketFieldType.Returns)]
    public bool GridRelativeArc { get; set; }
    [PacketField(PacketFieldType.Returns)]
    public bool AutoTrack { get; set; }
    [PacketField(PacketFieldType.Returns)]
    public int MaxRaycastAmount { get; set; }
    [PacketField(PacketFieldType.Returns)]
    public float MaxRange { get; set; }
    [PacketField(PacketFieldType.Returns)]
    public float MaxAngle { get; set; }

    protected override void GetCall(EntityUid entity, PacketSystem packetSystem, EntityManager entityMan, IPrototypeManager protoMan, PacketExecutorComponent executor)
    {
        if (!entityMan.TryGetComponent<ShipSensorComponent>(entity, out var sensor))
            return;

        SensorType = sensor.SensorType.ToString();
        Enabled = sensor.Enabled;
        Powered = packetSystem.ShipSensorsSystem.IsSensorPowered(entity);
        ActiveMode = sensor.ActiveMode;
        Sensitivity = sensor.Sensitivity;
        ArcDegrees = sensor.ArcDegrees;
        ArcOffset = sensor.ArcOffset;
        ArcConfigurable = sensor.ArcConfigurable;
        GridRelativeArc = sensor.GridRelativeArc;
        AutoTrack = sensor.TrackingConsole != null;

        entityMan.TryGetComponent<BasicRaycasterComponent>(entity, out var raycaster);
        MaxRaycastAmount = raycaster?.MaxRaycastAmount ?? 0;
        MaxRange = raycaster?.MaxRange ?? 0f;
        MaxAngle = raycaster?.MaxAngle ?? 0f;
    }
}
