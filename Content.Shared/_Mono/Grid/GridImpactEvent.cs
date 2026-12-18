using System.Numerics;
using Robust.Shared.Serialization;

namespace Content.Shared._Mono.Grid;

[Serializable, NetSerializable]
public enum GridImpactKind : byte
{
    Spall,
    Sparks,
    Shield,
}

[Serializable, NetSerializable]
public record struct ShieldContact(ushort Vertex, byte Strength);

[Serializable, NetSerializable]
public sealed class ShieldContactsEvent(NetEntity shield, ShieldContact[] contacts) : EntityEventArgs
{
    public NetEntity Shield = shield;
    public ShieldContact[] Contacts = contacts;
}

[Serializable, NetSerializable]
public sealed class GridImpactEvent(NetEntity grid, GridImpactKind kind, float strength, Vector2 position, float angle) : EntityEventArgs
{
    public NetEntity Grid = grid;
    public GridImpactKind Kind = kind;
    public float Strength = strength;
    public Vector2 Position = position;
    public float Angle = angle;
}
