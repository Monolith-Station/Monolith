using Content.Server._KS14.Packet.Attributes;
using Content.Server._KS14.Packet.Components;
using Content.Shared._FarHorizons.Power.Generation.FissionGenerator;
using Robust.Shared.Prototypes;

namespace Content.Server._KS14.Packet.States;

public sealed class TurbineState : DeviceCall
{
    [PacketField(PacketFieldType.Returns)]
    public float StatorLoad { get; set; }
    [PacketField(PacketFieldType.Returns)]
    public float FlowRate { get; set; }
    [PacketField(PacketFieldType.Returns)]
    public float Rpm { get; set; }
    [PacketField(PacketFieldType.Returns)]
    public float BestRpm { get; set; }
    [PacketField(PacketFieldType.Returns)]
    public float StatorLoadMax { get; set; }
    [PacketField(PacketFieldType.Returns)]
    public float FlowRateMax { get; set; }
    [PacketField(PacketFieldType.Returns)]
    public float PowerGeneration { get; set; }
    [PacketField(PacketFieldType.Returns)]
    public float PowerSupply { get; set; }
    [PacketField(PacketFieldType.Returns)]
    public int BladeHealth { get; set; }
    [PacketField(PacketFieldType.Returns)]
    public int BladeHealthMax { get; set; }
    [PacketField(PacketFieldType.Returns)]
    public bool Overspeed { get; set; }
    [PacketField(PacketFieldType.Returns)]
    public bool Stalling { get; set; }
    [PacketField(PacketFieldType.Returns)]
    public bool Overtemp { get; set; }
    [PacketField(PacketFieldType.Returns)]
    public bool Undertemp { get; set; }
    [PacketField(PacketFieldType.Returns)]
    public bool Ruined { get; set; }

    protected override void GetCall(EntityUid entity, PacketSystem packetSystem, EntityManager entityMan, IPrototypeManager protoMan, PacketExecutorComponent executor)
    {
        if (!entityMan.TryGetComponent<TurbineComponent>(entity, out var turbine))
            return;

        StatorLoad = turbine.StatorLoad;
        FlowRate = turbine.FlowRate;
        Rpm = turbine.RPM;
        BestRpm = turbine.BestRPM;
        StatorLoadMax = turbine.StatorLoadMax;
        FlowRateMax = turbine.FlowRateMax;
        PowerGeneration = turbine.SupplierMaxSupply;
        PowerSupply = turbine.SupplierLastSupply;
        BladeHealth = turbine.BladeHealth;
        BladeHealthMax = turbine.BladeHealthMax;
        Overspeed = turbine.Overspeed;
        Stalling = turbine.Stalling;
        Overtemp = turbine.Overtemp;
        Undertemp = turbine.Undertemp;
        Ruined = turbine.Ruined;
    }
}
