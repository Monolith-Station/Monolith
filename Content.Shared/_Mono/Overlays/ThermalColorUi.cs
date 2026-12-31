using Robust.Shared.Serialization;

namespace Content.Shared._Mono.Overlays;

[Serializable, NetSerializable]
public enum ThermalColorUiKey : byte
{
    Key,
}

[Serializable, NetSerializable]
public sealed class ThermalColorUiState(Color color) : BoundUserInterfaceState
{
    public Color Color = color;
}

[Serializable, NetSerializable]
public sealed class SetThermalColorMessage(Color color) : BoundUserInterfaceMessage
{
    public Color Color = color;
}
