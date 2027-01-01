using Content.Server._KS14.Packet.Attributes;
using Content.Server._KS14.Packet.Components;
using Content.Server.Materials;
using Content.Shared.Materials;
using Robust.Shared.Prototypes;

namespace Content.Server._KS14.Packet.States;

public sealed class MaterialStorageState : DeviceCall
{
    // Mono Start
    [PacketField(PacketFieldType.Returns)]
    public ProtoId<MaterialPrototype>[] Materials { get; set; } = [];
    [PacketField(PacketFieldType.Returns)]
    public int[] Amount { get; set; } = [];
    // Mono End

    protected override void GetCall(EntityUid entity, PacketSystem packetSystem, EntityManager entityMan, IPrototypeManager protoMan, PacketExecutorComponent executor)
    {
        var mats = packetSystem.MaterialStorageSystem.GetStoredMaterials(entity);

        Materials = [..mats.Keys];
        Amount = [..mats.Values];
    }
}
