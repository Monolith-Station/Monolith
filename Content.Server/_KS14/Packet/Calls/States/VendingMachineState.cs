using System.Linq;
using Content.Server._KS14.Packet.Attributes;
using Content.Server._KS14.Packet.Components;
using Content.Server.Chemistry.Components;
using Content.Shared._FarHorizons.Power.Generation.FissionGenerator;
using Content.Shared.Chemistry.Components;
using Content.Shared.Chemistry.Reagent;
using Content.Shared.VendingMachines;
using Robust.Shared.Prototypes;

namespace Content.Server._KS14.Packet.States;

public sealed class VendingMachineState : DeviceCall
{
    // Mono Start
    [PacketField(PacketFieldType.Returns)]
    public string[] Items { get; set; } = [];
    [PacketField(PacketFieldType.Returns)]
    public int[] Amount { get; set; } = [];
    // Mono End

    protected override void GetCall(EntityUid entity, PacketSystem packetSystem, EntityManager entityMan, IPrototypeManager protoMan, PacketExecutorComponent executor)
    {
        if (!entityMan.TryGetComponent<VendingMachineComponent>(entity, out var vend))
            return;

        var inventory = vend.Inventory;

        Items = new String[inventory.Count];
        Amount = new int[inventory.Count];

        for (var i = 0; i < inventory.Count; i++)
        {
            Items[i] = inventory.Values.ToArray()[i].ID;
            Amount[i] = (int) inventory.Values.ToArray()[i].Amount;
        }
    }
}
