using Content.Server._KS14.Packet.Attributes;
using Content.Server._KS14.Packet.Components;
using Content.Server.Chemistry.Components;
using Content.Shared.Chemistry;
using Content.Shared.Chemistry.Components;
using Content.Shared.Chemistry.Reagent;
using Robust.Shared.Prototypes;

namespace Content.Server._KS14.Packet.States;

public sealed class ChemMasterState : DeviceCall
{
    // Mono Start
    [PacketField(PacketFieldType.Returns)]
    public ProtoId<ReagentPrototype>[] BeakerReagents { get; set; } = [];
    [PacketField(PacketFieldType.Returns)]
    public ProtoId<ReagentPrototype>[] BufferReagents { get; set; } = [];
    [PacketField(PacketFieldType.Returns)]
    public float[] BeakerQuantity { get; set; } = [];
    [PacketField(PacketFieldType.Returns)]
    public float[] BufferQuantity { get; set; } = [];
    // Mono End

    protected override void GetCall(EntityUid entity, PacketSystem packetSystem, EntityManager entityMan, IPrototypeManager protoMan, PacketExecutorComponent executor)
    {
        var solutions = packetSystem.Solutions;
        if (!entityMan.HasComponent<ChemMasterComponent>(entity) ||
            !solutions.TryGetSolution(entity, SharedChemMaster.BufferSolutionName, out _, out var buffer))
        {
            (BufferReagents, BufferQuantity) = ([], []);
            (BeakerReagents, BeakerQuantity) = ([], []);
            return;
        }

        (BufferReagents, BufferQuantity) = ReadSolution(buffer);
        (BeakerReagents, BeakerQuantity) =
            packetSystem.ItemSlots.GetItemOrNull(entity, SharedChemMaster.InputSlotName) is { } beaker &&
            solutions.TryGetFitsInDispenser(beaker, out _, out var solution)
                ? ReadSolution(solution)
                : ([], []);
    }

    private static (ProtoId<ReagentPrototype>[], float[]) ReadSolution(Solution solution)
    {
        var reagents = new ProtoId<ReagentPrototype>[solution.Contents.Count];
        var quantities = new float[reagents.Length];
        for (var i = 0; i < reagents.Length; i++)
        {
            var entry = solution.Contents[i];
            reagents[i] = entry.Reagent.Prototype;
            quantities[i] = entry.Quantity.Float();
        }
        return (reagents, quantities);
    }
}
