using Content.Server._KS14.Packet;
using Content.Server._KS14.Packet.Attributes;
using Content.Server._KS14.Packet.Components;
using Content.Server._KS14.Packet.States;
using Content.Server.Medical.Components;
using Content.Server.Temperature.Components;
using Content.Shared.Damage;
using Content.Shared.Medical.Cryogenics;
using Content.Shared.Mobs.Components;
using Robust.Shared.Prototypes;

namespace Content.Server._Mono.Packet.DeviceCalls.States;

public sealed class CryoPodState : DeviceCall
{
    [PacketField(PacketFieldType.Returns)]
    public bool Powered { get; set; }
    [PacketField(PacketFieldType.Returns)]
    public bool Locked { get; set; }
    [PacketField(PacketFieldType.Returns)]
    public bool Occupied { get; set; }
    [PacketField(PacketFieldType.Returns)]
    public string PatientState { get; set; } = string.Empty;
    [PacketField(PacketFieldType.Returns)]
    public float PatientTemperature { get; set; }
    [PacketField(PacketFieldType.Returns)]
    public float PatientDamage { get; set; }
    [PacketField(PacketFieldType.Returns)]
    public float GasTemperature { get; set; }
    [PacketField(PacketFieldType.Returns)]
    public float GasPressure { get; set; }
    [PacketField(PacketFieldType.Returns)]
    public bool HasBeaker { get; set; }
    [PacketField(PacketFieldType.Returns)]
    public float BeakerVolume { get; set; }
    [PacketField(PacketFieldType.Returns)]
    public float BeakerCapacity { get; set; }

    protected override void GetCall(EntityUid entity, PacketSystem packetSystem, EntityManager entityMan, IPrototypeManager protoMan, PacketExecutorComponent executor)
    {
        if (!entityMan.TryGetComponent<CryoPodComponent>(entity, out var pod))
            return;

        Powered = entityMan.HasComponent<ActiveCryoPodComponent>(entity);
        Locked = pod.Locked;
        var patient = pod.BodyContainer.ContainedEntity;
        Occupied = patient != null;
        PatientState = entityMan.TryGetComponent<MobStateComponent>(patient, out var mob)
            ? Enum.GetName(mob.CurrentState) ?? string.Empty
            : string.Empty;
        PatientTemperature = entityMan.TryGetComponent<TemperatureComponent>(patient, out var temp) ? temp.CurrentTemperature : 0f;
        PatientDamage = entityMan.TryGetComponent<DamageableComponent>(patient, out var damage) ? (float) damage.TotalDamage : 0f;

        entityMan.TryGetComponent<CryoPodAirComponent>(entity, out var air);
        GasTemperature = air?.Air.Temperature ?? 0f;
        GasPressure = air?.Air.Pressure ?? 0f;

        var beaker = packetSystem.ItemSlots.GetItemOrNull(entity, pod.SolutionContainerName);
        HasBeaker = beaker != null;
        BeakerVolume = 0f;
        BeakerCapacity = 0f;
        if (beaker is { } container && packetSystem.Solutions.TryGetFitsInDispenser(container, out _, out var solution))
        {
            BeakerVolume = (float) solution.Volume;
            BeakerCapacity = (float) solution.MaxVolume;
        }
    }
}
