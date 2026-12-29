using Content.Server._KS14.Packet;
using Content.Server._KS14.Packet.Attributes;
using Content.Server._KS14.Packet.Components;
using Content.Server._KS14.Packet.States;
using Content.Server.Power.Components;
using Content.Shared.Power.Components;
using Robust.Shared.Prototypes;

namespace Content.Server._Mono.Packet.DeviceCalls.States;

public sealed class BatteryState : DeviceCall
{
    [PacketField(PacketFieldType.Returns)]
    public float Charge { get; set; }
    [PacketField(PacketFieldType.Returns)]
    public float Capacity { get; set; }
    [PacketField(PacketFieldType.Returns)]
    public float ChargePercent { get; set; }
    [PacketField(PacketFieldType.Returns)]
    public float CurrentReceiving { get; set; }
    [PacketField(PacketFieldType.Returns)]
    public float CurrentSupply { get; set; }
    [PacketField(PacketFieldType.Returns)]
    public float MaxChargeRate { get; set; }
    [PacketField(PacketFieldType.Returns)]
    public float MaxSupply { get; set; }
    [PacketField(PacketFieldType.Returns)]
    public bool CanCharge { get; set; }
    [PacketField(PacketFieldType.Returns)]
    public bool CanDischarge { get; set; }

    protected override void GetCall(EntityUid entity, PacketSystem packetSystem, EntityManager entityMan, IPrototypeManager protoMan, PacketExecutorComponent executor)
    {
        if (!entityMan.TryGetComponent<BatteryComponent>(entity, out var battery))
            return;

        Charge = battery.CurrentCharge;
        Capacity = battery.MaxCharge;
        ChargePercent = Capacity > 0f ? Charge / Capacity * 100f : 0f;

        entityMan.TryGetComponent<PowerNetworkBatteryComponent>(entity, out var network);
        CurrentReceiving = network?.CurrentReceiving ?? 0f;
        CurrentSupply = network?.CurrentSupply ?? 0f;
        MaxChargeRate = network?.MaxChargeRate ?? 0f;
        MaxSupply = network?.MaxSupply ?? 0f;
        CanCharge = network?.CanCharge ?? false;
        CanDischarge = network?.CanDischarge ?? false;
    }
}
