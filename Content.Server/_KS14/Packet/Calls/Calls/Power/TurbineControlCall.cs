using Content.Server._KS14.Packet.Attributes;
using Content.Server._KS14.Packet.Components;
using Content.Shared._FarHorizons.Power.Generation.FissionGenerator;
using Robust.Shared.Prototypes;

namespace Content.Server._KS14.Packet.States.Calls;

public sealed class TurbineControlCall : NuclearReactorControlCall
{
    [PacketField(PacketFieldType.Accepts)]
    public float? FlowRate { get; set; }

    [PacketField(PacketFieldType.Accepts)]
    public float? StatorLoad { get; set; }

    protected override void GetCall(EntityUid entity, PacketSystem packetSystem, EntityManager entityMan, IPrototypeManager protoMan, PacketExecutorComponent executor)
    {
        if (entityMan.TryGetComponent<TurbineComponent>(entity, out var turbine))
            packetSystem.TurbineSystem.SetControls(entity, turbine, FlowRate, StatorLoad);
    }
}
