using Robust.Shared.Serialization;

namespace Content.Shared._Mono.Overlays;

[Serializable, NetSerializable]
public enum ThermalColorUiKey : byte
{
    Key,
}

[Serializable, NetSerializable]
public sealed class ThermalColorUiState(Color color, bool blackHot) : BoundUserInterfaceState
{
    public Color Color = color;
    public bool BlackHot = blackHot;
}

[Serializable, NetSerializable]
public sealed class SetThermalColorMessage(Color color, bool blackHot) : BoundUserInterfaceMessage
{
    public Color Color = color;
    public bool BlackHot = blackHot;
}
