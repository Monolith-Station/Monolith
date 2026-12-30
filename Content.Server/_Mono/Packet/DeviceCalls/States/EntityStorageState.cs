using Content.Server._KS14.Packet;
using Content.Server._KS14.Packet.Attributes;
using Content.Server._KS14.Packet.Components;
using Content.Server._KS14.Packet.States;
using Content.Server.Storage.Components;
using Content.Shared.Stacks;
using Content.Shared.Storage;
using Robust.Shared.Containers;
using Robust.Shared.Prototypes;

namespace Content.Server._Mono.Packet.DeviceCalls.States;

public sealed class EntityStorageState : DeviceCall
{
    [PacketField(PacketFieldType.Returns)]
    public bool Open { get; set; }

    [PacketField(PacketFieldType.Returns)]
    public int Capacity { get; set; }

    [PacketField(PacketFieldType.Returns)]
    public string[] Items { get; set; } = [];

    [PacketField(PacketFieldType.Returns)]
    public int[] Amount { get; set; } = [];

    protected override void GetCall(EntityUid entity, PacketSystem packetSystem, EntityManager entityMan, IPrototypeManager protoMan, PacketExecutorComponent executor)
    {
        Container contents;
        if (entityMan.TryGetComponent<EntityStorageComponent>(entity, out var storage))
        {
            Open = storage.Open;
            Capacity = storage.Capacity;
            contents = storage.Contents;
        }
        else if (entityMan.TryGetComponent<StorageComponent>(entity, out var grid))
        {
            Open = packetSystem.UserInterfaceSystem.IsUiOpen(entity, StorageComponent.StorageUiKey.Key);
            Capacity = grid.Grid.GetArea();
            contents = grid.Container;
        }
        else
        {
            Open = false;
            Capacity = 0;
            Items = [];
            Amount = [];
            return;
        }

        var counts = new Dictionary<string, int>();
        foreach (var item in contents.ContainedEntities)
        {
            if (!entityMan.TryGetComponent<MetaDataComponent>(item, out var meta) || meta.EntityPrototype is not { } prototype)
                continue;

            var amount = entityMan.TryGetComponent<StackComponent>(item, out var stack) ? stack.Count : 1;
            counts[prototype.ID] = counts.GetValueOrDefault(prototype.ID) + amount;
        }

        Items = [..counts.Keys];
        Amount = [..counts.Values];
    }
}
