using Content.Server._KS14.Packet;
using Content.Server._KS14.Packet.Attributes;
using Content.Server._KS14.Packet.Components;
using Content.Server._KS14.Packet.States;
using Content.Server.Shuttles.Components;
using Content.Shared.Doors.Components;
using Robust.Shared.Prototypes;

namespace Content.Server._Mono.Packet.DeviceCalls.States;

public sealed class DockState : DeviceCall
{
    [PacketField(PacketFieldType.Returns)]
    public string Name { get; set; } = string.Empty;
    [PacketField(PacketFieldType.Returns)]
    public bool Docked { get; set; }
    [PacketField(PacketFieldType.Returns)]
    public bool ReceiveOnly { get; set; }

    protected override void GetCall(EntityUid entity, PacketSystem packetSystem, EntityManager entityMan, IPrototypeManager protoMan, PacketExecutorComponent executor)
    {
        if (!entityMan.TryGetComponent<DockingComponent>(entity, out var dock))
            return;

        Name = dock.Name ?? string.Empty;
        Docked = dock.Docked;
        ReceiveOnly = dock.ReceiveOnly;
    }
}
