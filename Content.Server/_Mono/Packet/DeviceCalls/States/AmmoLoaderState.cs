using Content.Server._KS14.Packet;
using Content.Server._KS14.Packet.Attributes;
using Content.Server._KS14.Packet.Components;
using Content.Server._KS14.Packet.States;
using Content.Server.Power.Components;
using Content.Shared._Lua.AmmoLoader;
using Content.Shared._Mono.AmmoLoader;
using Robust.Shared.Prototypes;

namespace Content.Server._Mono.Packet.DeviceCalls.States;

public sealed class AmmoLoaderState : DeviceCall
{
    [PacketField(PacketFieldType.Returns)]
    public int Ammo { get; set; }
    [PacketField(PacketFieldType.Returns)]
    public int Capacity { get; set; }
    [PacketField(PacketFieldType.Returns)]
    public int LinkedGuns { get; set; }
    [PacketField(PacketFieldType.Returns)]
    public int MaxConnections { get; set; }
    [PacketField(PacketFieldType.Returns)]
    public bool Engaged { get; set; }

    protected override void GetCall(EntityUid entity, PacketSystem packetSystem, EntityManager entityMan, IPrototypeManager protoMan, PacketExecutorComponent executor)
    {
        if (!entityMan.TryGetComponent<AmmoLoaderComponent>(entity, out var loader))
            return;

        Ammo = AmmoLoaderCapacity.GetStoredAmmoUnitCount(entityMan, loader);
        Capacity = loader.MaxCapacity;
        LinkedGuns = packetSystem.AmmoLoaderSystem.GetLinkedArtillery((entity, loader)).Count;
        MaxConnections = loader.MaxConnections;
        Engaged = loader.Engaged;
    }
}
