using System.Numerics;
using Robust.Shared.Serialization;

namespace Content.Shared._Mono.Crocus;

[Serializable, NetSerializable]
public record struct CrocusMapMark(int Id, int Level, Vector2[] Points, string Label, bool Mine = false);

[Serializable, NetSerializable]
public sealed class CrocusMapRequest : BoundUserInterfaceMessage;

[Serializable, NetSerializable]
public sealed class CrocusMapSnapshot(CrocusMapMark[] marks) : BoundUserInterfaceMessage
{
    public CrocusMapMark[] Marks = marks;
}

[Serializable, NetSerializable]
public sealed class CrocusMapChange(CrocusMapMark? added, int removed) : BoundUserInterfaceMessage
{
    public CrocusMapMark? Added = added;
    public int Removed = removed;
}

[Serializable, NetSerializable]
public sealed class CrocusMapPlace(int level, Vector2[] points, string label) : BoundUserInterfaceMessage
{
    public int Level = level;
    public Vector2[] Points = points;
    public string Label = label;
}

[Serializable, NetSerializable]
public sealed class CrocusMapErase(int id) : BoundUserInterfaceMessage
{
    public int Id = id;
}
