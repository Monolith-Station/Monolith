using Content.Server._KS14.Packet.Attributes;
using Content.Server._KS14.Packet.Components;
using Content.Server.Botany.Components;
using Robust.Shared.Prototypes;

namespace Content.Server._KS14.Packet.States;

public sealed class HydroTrayState : DeviceCall
{
    [PacketField(PacketFieldType.Returns)]
    public string SeedName { get; set; } = "none"; // Mono
    [PacketField(PacketFieldType.Returns)]
    public float Potency { get; set; }
    [PacketField(PacketFieldType.Returns)]
    public int Yield { get; set; }
    [PacketField(PacketFieldType.Returns)]
    public float WaterLevel  { get; set; }
    [PacketField(PacketFieldType.Returns)]
    public float NutritionLevel  { get; set; }
    [PacketField(PacketFieldType.Returns)]
    public int Age  { get; set; }
    [PacketField(PacketFieldType.Returns)]
    public float Health  { get; set; }
    [PacketField(PacketFieldType.Returns)]
    public bool Dead  { get; set; }

    protected override void GetCall(EntityUid entity, PacketSystem packetSystem, EntityManager entityMan, IPrototypeManager protoMan, PacketExecutorComponent executor)
    {
        if (!entityMan.TryGetComponent<PlantHolderComponent>(entity, out var tray))
            return;

        WaterLevel = tray.WaterLevel;
        NutritionLevel = tray.NutritionLevel;
        Age = tray.Age;
        Health = tray.Health;
        Dead = tray.Dead;

        SeedName = tray.Seed?.Name ?? "none";
        Potency = tray.Seed?.Potency ?? 0;
        Yield = tray.Seed?.Yield ?? 0;
    }
}
