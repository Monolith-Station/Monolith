using Content.Server._KS14.Packet;
using Content.Server._KS14.Packet.Attributes;
using Content.Server._KS14.Packet.Components;
using Content.Server._KS14.Packet.States;
using Content.Shared.Radiation.Components;
using Robust.Shared.Prototypes;

namespace Content.Server._Mono.Packet.DeviceCalls.States;

public sealed class RadiationState : DeviceCall
{
    [PacketField(PacketFieldType.Returns)]
    public bool Enabled { get; set; }
    [PacketField(PacketFieldType.Returns)]
    public float CurrentRadiation { get; set; }
    [PacketField(PacketFieldType.Returns)]
    public string DangerLevel { get; set; } = string.Empty;

    protected override void GetCall(EntityUid entity, PacketSystem packetSystem, EntityManager entityMan, IPrototypeManager protoMan, PacketExecutorComponent executor)
    {
        if (!entityMan.TryGetComponent<GeigerComponent>(entity, out var geiger))
            return;

        Enabled = geiger.IsEnabled;
        CurrentRadiation = geiger.CurrentRadiation;
        DangerLevel = Enum.GetName(geiger.DangerLevel) ?? string.Empty;
    }
}
