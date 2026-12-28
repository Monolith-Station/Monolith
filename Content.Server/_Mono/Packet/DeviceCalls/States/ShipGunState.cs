using Content.Server._KS14.Packet;
using Content.Server._KS14.Packet.Attributes;
using Content.Server._KS14.Packet.Components;
using Content.Server._KS14.Packet.States;
using Content.Shared._Mono.ShipGuns;
using Content.Shared.Weapons.Ranged.Components;
using Content.Shared.Weapons.Ranged.Events;
using Robust.Shared.Prototypes;

namespace Content.Server._Mono.Packet.DeviceCalls.States;

public sealed class ShipGunState : DeviceCall
{
    [PacketField(PacketFieldType.Returns)]
    public string GunClass { get; set; } = string.Empty;
    [PacketField(PacketFieldType.Returns)]
    public string GunType { get; set; } = string.Empty;
    [PacketField(PacketFieldType.Returns)]
    public int Ammo { get; set; }
    [PacketField(PacketFieldType.Returns)]
    public int Capacity { get; set; }
    [PacketField(PacketFieldType.Returns)]
    public float FireRate { get; set; }

    protected override void GetCall(EntityUid entity, PacketSystem packetSystem, EntityManager entityMan, IPrototypeManager protoMan, PacketExecutorComponent executor)
    {
        if (!entityMan.TryGetComponent<ShipGunClassComponent>(entity, out var gunClass)
            || !entityMan.TryGetComponent<GunComponent>(entity, out var gun))
            return;

        var ammo = new GetAmmoCountEvent();
        entityMan.EventBus.RaiseLocalEvent(entity, ref ammo, false);
        GunClass = gunClass.Class.ToString();
        GunType = entityMan.TryGetComponent<ShipGunTypeComponent>(entity, out var type) ? type.Type.ToString() : string.Empty;
        Ammo = ammo.Count;
        Capacity = ammo.Capacity;
        FireRate = gun.FireRateModified;
    }
}
