using Content.Shared._Mono.Sector.Drydock;
using Robust.Shared.Serialization;

namespace Content.Shared._Mono.Sector.UI;

[Serializable, NetSerializable]
public sealed class StrategicMountRequest : BoundUserInterfaceMessage
{
    public Guid View;
    public Vector2i Tile;
    public int Mount = -1;
    public int Gun = -1;
}

[Serializable, NetSerializable]
public sealed record StrategicMountSlot(Vector2i Tile, string Prototype, bool Available);

[Serializable, NetSerializable]
public sealed record StrategicMountGun(string Prototype, DrydockSupplyEntry Label);

[Serializable, NetSerializable]
public sealed class StrategicMountLayout : BoundUserInterfaceMessage
{
    public Guid View;
    public int Used;
    public int Capacity;
    public int Balance;
    public Vector2i Terminal;
    public Dictionary<Vector2i, (ulong Floor, ulong Blocked, ulong Walls)> Chunks = new();
    public List<StrategicMountSlot> Slots = new();
    public List<StrategicMountGun> Guns = new();

    public static Vector2i Chunk(Vector2i tile) => new(tile.X & ~7, tile.Y & ~7);
    public static ulong Bit(Vector2i tile) => 1UL << ((tile.X & 7) + (tile.Y & 7) * 8);

    public bool HasFloor(Vector2i tile) => Chunks.TryGetValue(Chunk(tile), out var chunk) && (chunk.Floor & Bit(tile)) != 0;

    public string? Blocker(Vector2i tile, int spacing)
    {
        if (!HasFloor(tile) && !HasFloor(tile + Vector2i.Left) && !HasFloor(tile + Vector2i.Right) &&
            !HasFloor(tile + Vector2i.Up) && !HasFloor(tile + Vector2i.Down))
            return "strategic-mount-off-grid";
        if (Chunks.TryGetValue(Chunk(tile), out var chunk) && (chunk.Blocked & Bit(tile)) != 0)
            return "strategic-mount-blocked";
        foreach (var slot in Slots)
        {
            if ((slot.Tile - tile).LengthSquared < spacing * spacing)
                return "strategic-mount-close";
        }
        return null;
    }
}
