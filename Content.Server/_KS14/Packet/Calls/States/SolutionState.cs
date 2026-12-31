using Content.Server._KS14.Packet.Attributes;
using Content.Server._KS14.Packet.Components;
using Content.Server.Chemistry.Components;
using Content.Shared._FarHorizons.Power.Generation.FissionGenerator;
using Content.Shared.Chemistry.Components;
using Content.Shared.Chemistry.Reagent;
using Robust.Shared.Prototypes;

namespace Content.Server._KS14.Packet.States;

public sealed class SolutionState : DeviceCall
{
    // Mono Start
    [PacketField(PacketFieldType.Returns)]
    public ProtoId<ReagentPrototype>[] Reagents { get; set; } = [];
    [PacketField(PacketFieldType.Returns)]
    public float[] Quantity { get; set; } = [];
    // Mono End

    protected override void GetCall(EntityUid entity, PacketSystem packetSystem, EntityManager entityMan, IPrototypeManager protoMan, PacketExecutorComponent executor)
    {
        if (!entityMan.TryGetComponent<SolutionComponent>(entity, out var solution))
            return;

        var contents = solution.Solution.Contents;

        Reagents = new ProtoId<ReagentPrototype>[contents.Count];
        Quantity = new float[contents.Count];

        for (var i = 0; i < solution.Solution.Contents.Count; i++)
        {
            Quantity[i] = contents[i].Quantity.Float();
            Reagents[i] = contents[i].Reagent.Prototype;
        }
    }
}
