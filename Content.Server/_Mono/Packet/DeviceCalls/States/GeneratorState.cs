using Content.Server._KS14.Packet;
using Content.Server._KS14.Packet.Attributes;
using Content.Server._KS14.Packet.Components;
using Content.Server._KS14.Packet.States;
using Content.Server.Power.Components;
using Content.Server.Power.Generator;
using Content.Shared.Power.Generator;
using Robust.Shared.Prototypes;

namespace Content.Server._Mono.Packet.DeviceCalls.States;

public sealed class GeneratorState : DeviceCall
{
    [PacketField(PacketFieldType.Returns)]
    public bool On { get; set; }
    [PacketField(PacketFieldType.Returns)]
    public float Fuel { get; set; }
    [PacketField(PacketFieldType.Returns)]
    public bool Clogged { get; set; }
    [PacketField(PacketFieldType.Returns)]
    public float TargetPower { get; set; }
    [PacketField(PacketFieldType.Returns)]
    public float MaxTargetPower { get; set; }
    [PacketField(PacketFieldType.Returns)]
    public float CurrentSupply { get; set; }

    protected override void GetCall(EntityUid entity, PacketSystem packetSystem, EntityManager entityMan, IPrototypeManager protoMan, PacketExecutorComponent executor)
    {
        if (!entityMan.TryGetComponent<FuelGeneratorComponent>(entity, out var generator))
            return;

        On = generator.On;
        Fuel = packetSystem.GeneratorSystem.GetFuel(entity);
        Clogged = packetSystem.GeneratorSystem.GetIsClogged(entity);
        TargetPower = generator.TargetPower;
        MaxTargetPower = generator.MaxTargetPower;
        CurrentSupply = entityMan.TryGetComponent<PowerSupplierComponent>(entity, out var supplier) ? supplier.CurrentSupply : 0f;
    }
}
