using Content.Server._KS14.Packet;
using Content.Server._KS14.Packet.Attributes;
using Content.Server._KS14.Packet.Components;
using Content.Server._KS14.Packet.States;
using Content.Server.Power.Components;
using Content.Shared._Crescent.ShipShields;
using Robust.Shared.Prototypes;

namespace Content.Server._Mono.Packet.DeviceCalls.States;

public sealed class ShieldState : DeviceCall
{
    [PacketField(PacketFieldType.Returns)]
    public bool Active { get; set; }
    [PacketField(PacketFieldType.Returns)]
    public bool Powered { get; set; }
    [PacketField(PacketFieldType.Returns)]
    public bool Recharging { get; set; }
    [PacketField(PacketFieldType.Returns)]
    public float Damage { get; set; }
    [PacketField(PacketFieldType.Returns)]
    public float DamageLimit { get; set; }
    [PacketField(PacketFieldType.Returns)]
    public float OverloadRemaining { get; set; }

    protected override void GetCall(EntityUid entity, PacketSystem packetSystem, EntityManager entityMan, IPrototypeManager protoMan, PacketExecutorComponent executor)
    {
        if (!entityMan.TryGetComponent<ShipShieldEmitterComponent>(entity, out var emitter))
            return;

        Active = emitter.Shield != null;
        Powered = entityMan.TryGetComponent<ApcPowerReceiverComponent>(entity, out var receiver) && receiver.Powered;
        Recharging = emitter.Recharging;
        Damage = emitter.Damage;
        DamageLimit = emitter.DamageLimit;
        OverloadRemaining = Math.Max(0f, emitter.OverloadAccumulator);
    }
}
