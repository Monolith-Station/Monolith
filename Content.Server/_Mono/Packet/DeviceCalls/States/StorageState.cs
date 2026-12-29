using Content.Server._KS14.Packet;
using Content.Server._KS14.Packet.Attributes;
using Content.Server._KS14.Packet.Components;
using Content.Server._KS14.Packet.States;
using Content.Shared.Storage;
using Robust.Shared.Prototypes;

namespace Content.Server._Mono.Packet.DeviceCalls.States;

public sealed class StorageState : DeviceCall
{
    [PacketField(PacketFieldType.Returns)]
    public int Size { get; set; } = 0;
    [PacketField(PacketFieldType.Returns)]
    public string[] Contents { get; set; } = [];

    [PacketField(PacketFieldType.Returns)]
    public int AvailableSpace { get; set; } = 0;

    protected override void GetCall(EntityUid entity, PacketSystem packetSystem, EntityManager entityMan, IPrototypeManager protoMan, PacketExecutorComponent executor)
    {
        if (!entityMan.TryGetComponent<StorageComponent>(entity, out var storage))
            return;

        Size = storage.Grid.GetArea();
        var used = packetSystem.StorageSystem.GetCumulativeItemAreas((entity, storage));
        AvailableSpace = Math.Max(0, Size - used);

        var contents = storage.Container.ContainedEntities;
        var names = new string[contents.Count];
        for (var i = 0; i < contents.Count; i++)
            names[i] = entityMan.GetComponent<MetaDataComponent>(contents[i]).EntityName;

        Contents = names;
    }
}
