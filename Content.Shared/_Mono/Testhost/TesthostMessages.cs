using Content.Shared.Eui;
using Robust.Shared.Prototypes;
using Robust.Shared.Serialization;

namespace Content.Shared._Mono.Testhost;

[Serializable, NetSerializable]
public enum TesthostAction : byte
{
    SpawnShip,
    Respawn,
    JumpToPlanet,
    Fabricator,
    StairsChip,
    WindowsChip,
    TallWallsChip,
    HellpodHatch,
    HellpodConsole,
    Jetpack,
    Deposit,
    WiringChip,
    OreProcessor,
    Autolathe,
    Protolathe,
    CircuitImprinter,
    EngineeringTechFab,
    Reclaimer,
    Silo,
    Rtg,
    OreDrill,
    VoidJetpack,
    Pickaxe,
    MiningDrill,
    OreBag,
    OreScanner,
    Multitool,
    Toolbox,
    FlooringChip,
}

public static class TesthostEquipment
{
    public static readonly IReadOnlyDictionary<TesthostAction, EntProtoId> Items = new Dictionary<TesthostAction, EntProtoId>()
    {
        [TesthostAction.Fabricator] = "HZMassFabricator",
        [TesthostAction.StairsChip] = "HZBlueprintChipStairs",
        [TesthostAction.WindowsChip] = "HZBlueprintChipWindows",
        [TesthostAction.TallWallsChip] = "HZBlueprintChipTallWalls",
        [TesthostAction.HellpodHatch] = "CEHellpodHatchFlatpack",
        [TesthostAction.HellpodConsole] = "CEHellpodConsoleFlatpack",
        [TesthostAction.Jetpack] = "JetpackMiniFilled",
        [TesthostAction.WiringChip] = "HZBlueprintChipWiring",
        [TesthostAction.FlooringChip] = "HZBlueprintChipOutpostFlooring",
        [TesthostAction.OreProcessor] = "OreProcessorFlatpack",
        [TesthostAction.Autolathe] = "AutolatheFlatpack",
        [TesthostAction.Protolathe] = "ProtolatheFlatpack",
        [TesthostAction.CircuitImprinter] = "CircuitImprinterFlatpack",
        [TesthostAction.EngineeringTechFab] = "EngineeringTechFabFlatpack",
        [TesthostAction.Reclaimer] = "MaterialReclaimerFlatpack",
        [TesthostAction.Silo] = "MaterialSiloFlatpack",
        [TesthostAction.Rtg] = "GeneratorRTGFlatpack",
        [TesthostAction.OreDrill] = "LaserDrillFlatpack",
        [TesthostAction.VoidJetpack] = "JetpackVoidFilled",
        [TesthostAction.Pickaxe] = "Pickaxe",
        [TesthostAction.MiningDrill] = "MiningDrill",
        [TesthostAction.OreBag] = "OreBag",
        [TesthostAction.OreScanner] = "OreDepositScanner",
        [TesthostAction.Multitool] = "Multitool",
        [TesthostAction.Toolbox] = "ToolboxMechanicalFilled",
    };
}

[Serializable, NetSerializable]
public sealed class TesthostRequest(TesthostAction action, NetEntity planet = default) : EuiMessageBase
{
    public readonly TesthostAction Action = action;
    public readonly NetEntity Planet = planet;
}

[Serializable, NetSerializable]
public sealed class TesthostResult(TesthostAction action, bool success) : EuiMessageBase
{
    public readonly TesthostAction Action = action;
    public readonly bool Success = success;
}

[Serializable, NetSerializable]
public readonly record struct TesthostPlanet(NetEntity Id, string Name);

[Serializable, NetSerializable]
public sealed class TesthostState(float[] samples, int targetTps, int shipCooldown, bool isGhost, string feedback,
    TesthostPlanet[] planets, bool admin, int equipmentCooldown, int walletCooldown)
    : EuiStateBase
{
    public const int HistorySize = 60;

    public readonly bool Admin = admin;
    public readonly int EquipmentCooldown = equipmentCooldown;
    public readonly int WalletCooldown = walletCooldown;
    public readonly float[] Samples = samples;
    public readonly int TargetTps = targetTps;
    public readonly int ShipCooldown = shipCooldown;
    public readonly bool IsGhost = isGhost;
    public readonly string Feedback = feedback;
    public readonly TesthostPlanet[] Planets = planets;
}
