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
    public int Machine = -1;
    public bool Tabletop;
    public int Rotation;
    public Vector2i? Source;
    public int Upgrade = -1;
    public bool Remove;
}

[Serializable, NetSerializable]
public sealed record StrategicMountSlot(Vector2i Tile, string Prototype, bool Available);

[Serializable, NetSerializable]
public sealed record StrategicMountGun(string Prototype, DrydockSupplyEntry Label);

[Serializable, NetSerializable]
public sealed record StrategicMachineOffer(int Index, string Prototype, int Price, int RequiredSeconds, Vector2i Size, bool Rotatable);

[Serializable, NetSerializable]
public sealed record StrategicMachineSite(Vector2i Tile, int Index, int Rotation);

[Serializable, NetSerializable]
public sealed record StrategicUpgradeOffer(string Kind, int Level, int Capacity, int Step, int Price, int Points, int RequiredSeconds, bool CanRemove);

[Serializable, NetSerializable]
public sealed class StrategicMountLayout : BoundUserInterfaceMessage
{
    public Guid View;
    public int Used;
    public int Capacity;
    public int Balance;
    public int ControlSeconds;
    public List<StrategicMachineOffer> Machines = new();
    public List<StrategicMachineSite> Sites = new();
    public List<StrategicUpgradeOffer> Upgrades = new();
    public Vector2i Terminal;
    public Dictionary<Vector2i, (ulong Floor, ulong Blocked, ulong Walls)> Chunks = new();
    public HashSet<Vector2i> Tables = new();
    public List<StrategicMountSlot> Slots = new();
    public List<StrategicMountGun> Guns = new();

    public static Vector2i Chunk(Vector2i tile) => new(tile.X & ~7, tile.Y & ~7);
    public static ulong Bit(Vector2i tile) => 1UL << ((tile.X & 7) + (tile.Y & 7) * 8);

    public bool HasFloor(Vector2i tile) => Chunks.TryGetValue(Chunk(tile), out var chunk) && (chunk.Floor & Bit(tile)) != 0;

    public static Vector2i FootprintMin(Vector2i size, int rotation)
    {
        var x = -size.X / 2;
        var y = -size.Y / 2;
        var right = x + size.X - 1;
        var top = y + size.Y - 1;
        return rotation switch
        {
            1 => new(-top, x),
            2 => new(-right, -top),
            3 => new(y, -right),
            _ => new(x, y),
        };
    }

    public static Vector2i DisplaySize(Vector2i size, int rotation) =>
        rotation % 2 == 0 ? size : new Vector2i(size.Y, size.X);

    public string? MachineBlocker(Vector2i tile, Vector2i size, int rotation = 0, Vector2i? source = null, bool tabletop = false)
    {
        var min = tile + FootprintMin(size, rotation);
        var span = DisplaySize(size, rotation);
        for (var x = 0; x < span.X; x++)
        for (var y = 0; y < span.Y; y++)
        {
            var pos = min + new Vector2i(x, y);
            if (!HasFloor(pos))
                return "strategic-machine-floor";
            if (pos != source && (Chunks[Chunk(pos)].Blocked & Bit(pos)) != 0 && !(tabletop && Tables.Contains(pos)))
                return "strategic-mount-blocked";
        }
        foreach (var slot in Slots)
        {
            if ((uint) (slot.Tile.X - min.X) < span.X && (uint) (slot.Tile.Y - min.Y) < span.Y)
                return "strategic-mount-blocked";
        }
        return OverlapsMachine(min, span, source) ? "strategic-mount-blocked" : null;
    }

    private bool OverlapsMachine(Vector2i min, Vector2i span, Vector2i? source)
    {
        foreach (var site in Sites)
        {
            if (site.Tile == source)
                continue;
            var size = Machines[site.Index].Size;
            var start = site.Tile + FootprintMin(size, site.Rotation);
            var end = start + DisplaySize(size, site.Rotation);
            if (min.X < end.X && min.Y < end.Y && min.X + span.X > start.X && min.Y + span.Y > start.Y)
                return true;
        }
        return false;
    }

    public string? Blocker(Vector2i tile, int spacing, Vector2i? source = null)
    {
        if (source != null && !HasFloor(tile))
            return "strategic-machine-floor";
        if (!HasFloor(tile) && !HasFloor(tile + Vector2i.Left) && !HasFloor(tile + Vector2i.Right) &&
            !HasFloor(tile + Vector2i.Up) && !HasFloor(tile + Vector2i.Down))
            return "strategic-mount-off-grid";
        if (Chunks.TryGetValue(Chunk(tile), out var chunk) && (chunk.Blocked & Bit(tile)) != 0 ||
            OverlapsMachine(tile, Vector2i.One, null))
            return "strategic-mount-blocked";
        foreach (var slot in Slots)
        {
            if (slot.Tile != source && (slot.Tile - tile).LengthSquared < spacing * spacing)
                return "strategic-mount-close";
        }
        return null;
    }
}
