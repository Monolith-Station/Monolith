using Robust.Shared.Serialization;

namespace Content.Shared._Mono.Sector.UI;

[Serializable, NetSerializable]
public enum StrategicMaterialStorageUiKey : byte
{
    Key,
}

[Serializable, NetSerializable]
public sealed class StrategicMaterialEntryDto
{
    public string MaterialId = string.Empty;
    public string Name = string.Empty;
    public int Amount;
}

[Serializable, NetSerializable]
public sealed class StrategicMaterialStorageBoundUserInterfaceState : BoundUserInterfaceState
{
    public string OutpostName = string.Empty;
    public int Used;
    public int MaxUnits;
    public int NextUpkeepCash;
    public int Balance;
    public bool IsOwner;
    public List<StrategicMaterialEntryDto> Materials = [];
}

[Serializable, NetSerializable]
public sealed class StrategicMaterialWithdrawMessage : BoundUserInterfaceMessage
{
    public string MaterialId = string.Empty;
    public int Amount = 1;
}
