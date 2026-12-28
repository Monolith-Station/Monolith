using Content.Server._KS14.Packet.Attributes;
using Content.Server._KS14.Packet.Components;
using Content.Shared._FarHorizons.Power.Generation.FissionGenerator;
using Robust.Shared.Prototypes;

namespace Content.Server._KS14.Packet.States.Calls;

public class NuclearReactorControlCall : DeviceCall
{
    [PacketField(PacketFieldType.Accepts)]
    public float RodInsertion { get; set; }

    protected override void GetCall(EntityUid entity, PacketSystem packetSystem, EntityManager entityMan, IPrototypeManager protoMan, PacketExecutorComponent executor)
    {
        if (!float.IsFinite(RodInsertion) || !entityMan.TryGetComponent<NuclearReactorComponent>(entity, out var reactor))
            return;

        reactor.ControlRodInsertion = Math.Clamp(RodInsertion, 0f, 2f);
    }
}
