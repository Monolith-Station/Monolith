using Robust.Shared.Serialization;

namespace Content.Shared._Mono.Research;

[Serializable, NetSerializable]
public enum PointDiskConsoleUiKey : byte
{
    Key
}

[Serializable, NetSerializable]
public sealed class PointDiskConsoleBoundUserInterfaceState(int serverPoints, int maxPoints, bool isPrinting) : BoundUserInterfaceState
{
    public int ServerPoints = serverPoints;
    public int MaxPoints = maxPoints;
    public bool IsPrinting = isPrinting;

    public bool CanPrint(int points) => !IsPrinting && points > 0 && points <= MaxPoints && points <= ServerPoints;
}

[Serializable, NetSerializable]
public sealed class PointDiskConsolePrintDiskMessage(int points) : BoundUserInterfaceMessage
{
    public int Points = points;
}
