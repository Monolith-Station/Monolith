using System.Linq;
using Content.Shared.Clothing.Components;
using Content.Shared.Humanoid.Prototypes;
using Content.Shared.Inventory;
using Content.Shared.Item;
using Content.Shared.Roles;
using Content.Shared.Storage;
using Content.Shared.Storage.Components;
using Content.Shared.Storage.EntitySystems;
using Content.Shared.Whitelist;
using Robust.Shared.Prototypes;

namespace Content.Shared.Preferences.Loadouts;

public sealed class LoadoutInventory
{
    public const int MaxPlacements = 128;

    private IPrototypeManager _prototypes;
    private IComponentFactory _factory;
    private InventorySystem _inventory;
    private SharedStorageSystem _storage;
    private SharedItemSystem _items;
    private EntityWhitelistSystem _whitelist;
    private Dictionary<EntProtoId, int> _counts = new();

    public Dictionary<string, SlotDefinition> Slots { get; } = new();
    public Dictionary<string, PackedItem> Equipped { get; } = new();
    public Dictionary<string, LoadoutGrid> Grids { get; } = new();
    public List<PackedItem> Items { get; } = new();
    public int PurchaseCount { get; private set; }
    public long Cost { get; private set; }

    public LoadoutInventory(IDependencyCollection collection, SlotDefinition[] slots)
    {
        _prototypes = collection.Resolve<IPrototypeManager>();
        _factory = collection.Resolve<IComponentFactory>();
        var entities = collection.Resolve<IEntityManager>();
        _inventory = entities.System<InventorySystem>();
        _storage = entities.System<SharedStorageSystem>();
        _items = entities.System<SharedItemSystem>();
        _whitelist = entities.System<EntityWhitelistSystem>();
        foreach (var slot in slots)
            Slots[slot.Name] = slot;
    }

    public static LoadoutInventory ForProfile(JobPrototype job, RoleLoadout loadout, HumanoidCharacterProfile profile,
        IDependencyCollection collection)
    {
        var prototypes = collection.Resolve<IPrototypeManager>();
        var species = prototypes.Index<SpeciesPrototype>(profile.Species);
        var mob = prototypes.Index(species.Prototype);
        var slots = mob.TryComp<InventoryComponent>(out var inventory, collection.Resolve<IComponentFactory>())
            ? prototypes.Index(inventory.TemplateId).Slots : [];
        var result = new LoadoutInventory(collection, slots);
        foreach (var group in prototypes.Index(loadout.Role).Groups)
        {
            if (!loadout.SelectedLoadouts.TryGetValue(group, out var selected))
                continue;
            foreach (var selection in selected)
            {
                if (prototypes.TryIndex(selection.Prototype, out var option))
                    result.AddGear(option);
            }
        }
        if (prototypes.TryIndex(job.StartingGear, out var gear))
            result.AddGear(gear);
        return result;
    }

    public void AddGear(IEquipmentLoadout gear)
    {
        if (gear is LoadoutPrototype option && _prototypes.TryIndex(option.StartingGear, out var starting))
            AddGear(starting);

        foreach (var (slot, id) in gear.Equipment)
        {
            if (Slots.ContainsKey(slot))
                AddItem(id, slot, null);
        }
        foreach (var id in gear.Inhand)
            AddItem(id, null, null);
        foreach (var (slot, contents) in gear.Storage)
        {
            if (contents == null)
                continue;
            foreach (var id in contents)
                AddItem(id, null, slot);
        }
    }

    private void AddItem(EntProtoId id, string? slot, string? storage, PackedItem? parent = null)
    {
        if (!_prototypes.TryIndex(id, out var proto))
            return;
        var index = _counts.GetValueOrDefault(id);
        _counts[id] = index + 1;
        var item = new PackedItem(proto, index, _factory, _items)
        {
            OriginalSlot = slot,
            OriginalGrid = storage,
            Parent = parent,
        };
        Items.Add(item);
        if (parent != null || item.Storage == null || item.Storage.Grid.Count == 0)
            return;

        var key = slot ?? $"{id.Id}:{index}";
        Grids.TryAdd(key, new LoadoutGrid(key, item, item.Storage, _storage.GetMaxItemSize(item.Storage, item.Item)));
    }

    public void Arrange(List<LoadoutPlacement> layout, LoadoutOffers? offers)
    {
        foreach (var grid in Grids.Values)
        {
            if (!grid.Owner.Prototype.TryComp<StorageFillComponent>(out var fill, _factory))
                continue;
            foreach (var entry in fill.Contents)
            {
                if (entry.PrototypeId is not { } id || entry.SpawnProbability != 1 || entry.GroupId != null)
                    continue;
                for (var i = 0; i < entry.Amount; i++)
                    AddItem(id, null, grid.Key, grid.Owner);
            }
        }

        var requested = new Dictionary<(string, int), LoadoutPlacement>();
        foreach (var placement in layout)
        {
            if (!placement.Purchased)
                requested.TryAdd((placement.Item, placement.Index), placement);
        }

        var required = new HashSet<string> { "id" };
        foreach (var item in Items)
        {
            if (item.OriginalSlot is { } original && Slots[original].DependsOn is { } dependency)
                required.Add(dependency);
        }
        foreach (var item in Items)
        {
            if (item.OriginalSlot is not { } slot)
                continue;
            item.Locked = required.Contains(slot) || Grids.ContainsKey(slot);
            if (item.Locked || !requested.ContainsKey((item.Prototype.ID, item.Index)))
                EquipDefault(item, slot);
        }

        foreach (var item in Items)
        {
            if (!item.Locked && requested.TryGetValue((item.Prototype.ID, item.Index), out var target))
                TryMove(item, target);
        }

        foreach (var item in Items)
        {
            if (item.Position == null && item.OriginalSlot is { } slot)
                EquipDefault(item, slot);
        }

        foreach (var item in Items.Where(i => i.Position == null && i.OriginalGrid != null)
                     .OrderByDescending(i => i.Parent == null ? 0 : i.Area))
        {
            if (Grids.TryGetValue(item.OriginalGrid!, out var grid) && AutoPack(item, grid))
                continue;
            if (Grids.TryGetValue("back", out var back) && back != grid)
                AutoPack(item, back);
        }

        if (offers == null)
            return;
        foreach (var target in layout)
        {
            if (!target.Purchased || string.IsNullOrEmpty(target.Item) || PurchaseCount >= offers.Limit || Items.Count >= MaxPlacements ||
                !offers.Prices.TryGetValue(target.Item, out var price))
                continue;
            TryMove(CreatePurchase(target.Item, price), target);
        }
    }

    private void EquipDefault(PackedItem item, string slot)
    {
        if (Equipped.TryAdd(slot, item))
            item.Position = item.At(slot);
    }

    public PackedItem CreatePurchase(EntProtoId id, int price) => new(_prototypes.Index(id), -1, _factory, _items) { Price = price };

    private bool AutoPack(PackedItem item, LoadoutGrid grid)
    {
        if (!CanStore(item, grid))
            return false;
        var bounds = grid.Bounds;
        var rotation = grid.Storage.DefaultStorageOrientation switch
        {
            StorageDefaultOrientation.Horizontal => bounds.Width < bounds.Height ? 0 : 1,
            StorageDefaultOrientation.Vertical => bounds.Width < bounds.Height ? 1 : 0,
            _ => ((int) Math.Round(-(item.Item?.StoredRotation ?? 0) / 90) % 4 + 4) % 4,
        };
        for (var y = bounds.Bottom; y <= bounds.Top; y++)
        for (var x = bounds.Left; x <= bounds.Right; x++)
        for (var turn = 0; turn < 4; turn++)
        {
            var target = item.At(grid.Key, (rotation + turn) % 4, x, y);
            if (!grid.Fits(item, target))
                continue;
            Place(item, target);
            return true;
        }
        return false;
    }

    private bool CanStore(PackedItem item, LoadoutGrid grid)
    {
        return item != grid.Owner && item.Item != null && _items.GetSizePrototype(item.Item.Size) <= grid.MaxSize &&
               (item.Storage == null || _storage.GetMaxItemSize(item.Storage, item.Item) < grid.MaxSize) &&
               _whitelist.CheckPrototype(item.Prototype, grid.Storage.Blacklist, grid.Storage.Whitelist);
    }

    public bool CanMove(PackedItem item, LoadoutPlacement target, PackedItem? ignore = null)
    {
        if (item.Locked || string.IsNullOrEmpty(target.Slot) || target.Rotation is < -1 or > 3)
            return false;
        if (target.InGrid)
            return Grids.TryGetValue(target.Slot, out var grid) && CanStore(item, grid) && grid.Fits(item, target, ignore);

        return target.Slot != "id" && Slots.TryGetValue(target.Slot, out var slot) &&
               (!Equipped.TryGetValue(slot.Name, out var other) || other == item || other == ignore) &&
               (slot.DependsOn == null || Equipped.ContainsKey(slot.DependsOn)) &&
               _inventory.FitsSlot(slot, item.Clothing, item.Item) &&
               _whitelist.CheckPrototype(item.Prototype, slot.Blacklist, slot.Whitelist);
    }

    public bool TrySwap(PackedItem item, PackedItem other, bool preview)
    {
        if (item == other || item.Position is not { } from || other.Position is not { InGrid: false } to)
            return false;
        var destination = item.At(to.Slot);
        var replacement = other.At(from.Slot, from.Rotation, from.X, from.Y);
        if (!CanMove(item, destination, other) || !CanMove(other, replacement, item))
            return false;
        if (!preview)
        {
            Unplace(item);
            Unplace(other);
            Place(item, destination, true);
            Place(other, replacement, true);
        }
        return true;
    }

    public bool TryMove(PackedItem item, LoadoutPlacement target)
    {
        if (!CanMove(item, target))
            return false;
        if (item.Position != null)
            Unplace(item);
        else if (item.Purchased)
        {
            Items.Add(item);
            PurchaseCount++;
            Cost += item.Price;
        }
        Place(item, target, true);
        return true;
    }

    private void Place(PackedItem item, LoadoutPlacement target, bool edited = false)
    {
        if (edited && item.OriginalGrid != null && Grids.TryGetValue(item.OriginalGrid, out var original))
            original.Edited = true;
        item.Position = target;
        if (target.InGrid)
        {
            var grid = Grids[target.Slot];
            grid.Edited |= edited;
            grid.SetCells(item, target, true);
        }
        else
            Equipped[target.Slot] = item;
    }

    private void Unplace(PackedItem item)
    {
        if (item.Position is not { } current)
            return;
        if (current.InGrid)
            Grids[current.Slot].SetCells(item, current, false);
        else
            Equipped.Remove(current.Slot);
        item.Position = null;
    }

    public void RemovePurchase(PackedItem item)
    {
        if (!item.Purchased || !Items.Remove(item))
            return;
        Unplace(item);
        PurchaseCount--;
        Cost -= item.Price;
    }

    public List<LoadoutPlacement> Save()
    {
        var result = new List<LoadoutPlacement>();
        foreach (var item in Items)
        {
            if (item.Position is not { } position)
                continue;
            if (position.InGrid ? Grids[position.Slot].Edited : position.Slot != item.OriginalSlot)
                result.Add(position);
        }
        return result;
    }
}
