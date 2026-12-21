using Content.Shared.Clothing.Components;
using Content.Shared.Item;
using Content.Shared.Storage;
using Robust.Shared.Prototypes;

namespace Content.Shared.Preferences.Loadouts;

public sealed class PackedItem
{
    public EntityPrototype Prototype { get; }
    public ItemComponent? Item { get; }
    public ClothingComponent? Clothing { get; }
    public StorageComponent? Storage { get; }
    public int Index { get; }
    public string? OriginalSlot { get; init; }
    public string? OriginalGrid { get; init; }
    public PackedItem? Parent { get; init; }
    public int Price { get; init; }
    public bool Purchased => Index is -1 or -2;
    public UplinkOffer? Offer { get; init; }
    public bool Optional { get; init; }
    public bool Removed { get; internal set; }
    public bool RemovedWithParent { get; internal set; }
    public bool StartsInHand => !Purchased && OriginalGrid == null && OriginalSlot == null;
    public LoadoutGrid? Contents { get; internal set; }
    public bool Locked { get; internal set; }
    public LoadoutPlacement? Position { get; internal set; }
    private IReadOnlyList<Box2i> _shape;
    private List<Vector2i>?[] _cells = new List<Vector2i>?[4];
    public int Area => _shape.GetArea();

    public PackedItem(EntityPrototype prototype, int index, IComponentFactory factory, SharedItemSystem items)
    {
        Prototype = prototype;
        Index = index;
        prototype.TryComp<ItemComponent>(out var item, factory);
        prototype.TryComp<ClothingComponent>(out var clothing, factory);
        prototype.TryComp<StorageComponent>(out var storage, factory);
        Item = item;
        Clothing = clothing;
        Storage = storage;
        _shape = item == null ? [] : items.GetItemShape(item);
    }

    public LoadoutPlacement At(string slot, int rotation = -1, int x = 0, int y = 0) =>
        new(Offer?.Key ?? Prototype.ID, Index, slot, rotation, x, y);

    public List<Vector2i> Cells(int rotation)
    {
        if (_cells[rotation] is { } cached)
            return cached;
        var cells = new List<Vector2i>();
        var angle = new ItemStorageLocation(Angle.FromDegrees(90 * rotation), Vector2i.Zero).Rotation;
        foreach (var box in SharedItemSystem.GetAdjustedItemShape(_shape, angle, Vector2i.Zero))
        {
            for (var y = box.Bottom; y <= box.Top; y++)
            for (var x = box.Left; x <= box.Right; x++)
                cells.Add((x, y));
        }
        return _cells[rotation] = cells;
    }
}

public sealed class LoadoutGrid(string key, PackedItem owner, StorageComponent storage, ItemSizePrototype maxSize)
{
    public string Key { get; } = key;
    public PackedItem Owner { get; } = owner;
    public StorageComponent Storage { get; } = storage;
    public ItemSizePrototype MaxSize { get; } = maxSize;
    public Box2i Bounds { get; } = storage.Grid.GetBoundingBox();
    public bool Edited { get; internal set; }
    public Dictionary<Vector2i, PackedItem> Occupied { get; } = new();

    public bool Fits(PackedItem item, LoadoutPlacement target, PackedItem? ignore = null)
    {
        var origin = new Vector2i(target.X, target.Y);
        if (!Bounds.Contains(origin))
            return false;
        var cells = item.Cells(target.Rotation);
        foreach (var cell in cells)
        {
            var pos = origin + cell;
            if (!Storage.Grid.Contains(pos) || Occupied.TryGetValue(pos, out var other) && other != item && other != ignore)
                return false;
        }
        return cells.Count != 0;
    }

    public void SetCells(PackedItem item, LoadoutPlacement target, bool occupy)
    {
        var origin = new Vector2i(target.X, target.Y);
        foreach (var cell in item.Cells(target.Rotation))
        {
            if (occupy)
                Occupied[origin + cell] = item;
            else
                Occupied.Remove(origin + cell);
        }
    }
}
