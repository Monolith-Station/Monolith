using System.Linq;
using Content.Shared.Clothing.Components;
using Content.Shared.Humanoid.Prototypes;
using Content.Shared.FixedPoint;
using Content.Shared.Inventory;
using Content.Shared.Item;
using Content.Shared.Roles;
using Content.Shared.PDA;
using Content.Shared.Store.Components;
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
    private bool _expandedSupplies;

    public Dictionary<string, SlotDefinition> Slots { get; } = new();
    public Dictionary<string, PackedItem> Equipped { get; } = new();
    public Dictionary<string, LoadoutGrid> Grids { get; } = new();
    public List<PackedItem> Items { get; } = new();
    public int PurchaseCount { get; private set; }
    public long Cost { get; private set; }
    public FixedPoint2 UplinkSpent { get; private set; }
    public PackedItem? JobRadio { get; private set; }
    public LoadoutUplink? Uplink { get; private set; }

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
                    result.AddGear(option, prototypes.Index(group).MinLimit == 0);
            }
        }
        if (prototypes.TryIndex(job.StartingGear, out var gear))
            result.AddJobGear(gear);
        return result;
    }

    public static bool IsSupplyBox(EntProtoId id) => id.Id.StartsWith("BoxMagazine", StringComparison.Ordinal) || id.Id == "ThrowingKnivesKit";

    public void AddJobGear(StartingGearPrototype gear)
    {
        var start = Items.Count;
        AddGear(gear);
        for (var n = start; n < Items.Count; n++)
        {
            if (Items[n].Prototype.TryComp<StoreComponent>(out var store, _factory) && store.LoadoutUplink)
                JobRadio = Items[n];
        }
    }

    public void AddGear(IEquipmentLoadout gear, bool optional = false)
    {
        if (gear is LoadoutPrototype option && _prototypes.TryIndex(option.StartingGear, out var starting))
            AddGear(starting, optional);

        foreach (var (slot, id) in gear.Equipment)
        {
            if (Slots.ContainsKey(slot))
                AddItem(id, slot, null, optional);
        }
        foreach (var id in gear.Inhand)
            AddItem(id, null, null, optional);
        foreach (var (slot, contents) in gear.Storage)
        {
            if (contents == null)
                continue;
            foreach (var id in contents)
            {
                if (IsSupplyBox(id) && _prototypes.Index(id).TryComp<StorageFillComponent>(out var fill, _factory) &&
                    fill.Contents.Count > 0 && fill.Contents.All(e => e.PrototypeId != null && e.SpawnProbability == 1 && e.GroupId == null))
                {
                    _expandedSupplies = true;
                    foreach (var entry in fill.Contents)
                    for (var i = 0; i < entry.Amount; i++)
                        AddItem(entry.PrototypeId!.Value, null, slot, optional);
                    continue;
                }
                AddItem(id, null, slot, optional);
            }
        }
    }

    private void AddItem(EntProtoId id, string? slot, string? storage, bool optional, PackedItem? parent = null)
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
            Optional = optional,
            Locked = proto.TryComp<PdaComponent>(out _, _factory) || proto.TryComp<StoreComponent>(out _, _factory) && slot != null,
        };
        Items.Add(item);
        if (item.Storage == null || item.Storage.Grid.Count == 0)
            return;

        var key = slot ?? $"{id.Id}:{index}";
        var grid = new LoadoutGrid(key, item, item.Storage, _storage.GetMaxItemSize(item.Storage, item.Item));
        if (Grids.TryAdd(key, grid))
            item.Contents = grid;
    }

    public void Arrange(List<LoadoutPlacement> layout, LoadoutOffers? offers)
    {
        Uplink = offers?.Uplink;
        for (var n = 0; n < Items.Count && Items.Count < MaxPlacements; n++)
        {
            if (Items[n].Contents is not { } grid || !grid.Owner.Prototype.TryComp<StorageFillComponent>(out var fill, _factory))
                continue;
            foreach (var entry in fill.Contents)
            {
                if (entry.PrototypeId is not { } id || entry.SpawnProbability != 1 || entry.GroupId != null)
                    continue;
                for (var i = 0; i < entry.Amount && Items.Count < MaxPlacements; i++)
                    AddItem(id, null, grid.Key, grid.Owner.Optional, grid.Owner);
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
            item.Locked |= required.Contains(slot) || Grids.ContainsKey(slot) || !item.Optional;
            if (item.Locked || !requested.ContainsKey((item.Prototype.ID, item.Index)))
                EquipDefault(item, slot);
        }

        foreach (var item in Items)
        {
            if (!item.Locked && requested.TryGetValue((item.Prototype.ID, item.Index), out var target) && target.Slot != "discard")
                TryMove(item, target);
        }

        for (var n = Items.Count - 1; n >= 0; n--)
        {
            var item = Items[n];
            if (requested.TryGetValue((item.Prototype.ID, item.Index), out var target) && target == item.At("discard"))
                Remove(item);
        }

        foreach (var item in Items)
        {
            if (!item.Removed && item.Position == null && item.OriginalSlot is { } slot)
                EquipDefault(item, slot);
        }

        foreach (var item in Items.Where(i => !i.Removed && i.Position == null && i.OriginalGrid != null)
                     .OrderByDescending(i => i.Parent != null).ThenByDescending(i => i.Area))
        {
            if (Grids.TryGetValue(item.OriginalGrid!, out var grid) && AutoPack(item, grid))
                continue;
            if (Grids.TryGetValue("back", out var back) && back != grid)
                AutoPack(item, back);
        }

        if (_expandedSupplies)
        {
            foreach (var item in Items)
            {
                if (!item.Removed && item.Position == null && item.Parent == null && item.OriginalGrid == "back")
                    PackOverflow(item);
            }
        }

        if (offers == null)
            return;
        foreach (var target in layout)
        {
            if (!target.Purchased || string.IsNullOrEmpty(target.Item) || PurchaseCount >= offers.Limit || Items.Count >= MaxPlacements)
                continue;
            if (target.Uplink)
            {
                if (Uplink != null && Uplink.Offers.TryGetValue(target.Item, out var offer))
                    TryMove(CreatePurchase(offer), target);
            }
            else if (offers.Prices.TryGetValue(target.Item, out var price))
                TryMove(CreatePurchase(target.Item, price), target);
        }
    }

    private void PackOverflow(PackedItem item)
    {
        foreach (var (slot, owner) in Equipped)
        {
            if (slot == "back" || owner.Contents is not { } grid || !AutoPack(item, grid))
                continue;
            grid.Edited = true;
            return;
        }

        foreach (var slot in Slots.Values)
        {
            if ((slot.SlotFlags & SlotFlags.POCKET) != 0 && TryMove(item, item.At(slot.Name)))
                return;
        }
    }

    private void EquipDefault(PackedItem item, string slot)
    {
        if (Equipped.TryAdd(slot, item))
            item.Position = item.At(slot);
    }

    public PackedItem CreatePurchase(EntProtoId id, int price) =>
        new(_prototypes.Index(id), -1, _factory, _items) { Price = price };

    public PackedItem CreatePurchase(UplinkOffer offer) =>
        new(_prototypes.Index(offer.Product), -2, _factory, _items) { Offer = offer };

    public bool CanBuy(UplinkOffer offer) => Uplink != null && offer.Price <= Uplink.Budget - UplinkSpent &&
        (offer.Stock == int.MaxValue || Items.Count(item => item.Offer == offer) < offer.Stock);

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
        return !grid.Owner.Removed && item != grid.Owner && item.Item != null && _items.GetSizePrototype(item.Item.Size) <= grid.MaxSize &&
               (item.Storage == null || _storage.GetMaxItemSize(item.Storage, item.Item) < grid.MaxSize) &&
               _whitelist.CheckPrototype(item.Prototype, grid.Storage.Blacklist, grid.Storage.Whitelist);
    }

    public bool CanMove(PackedItem item, LoadoutPlacement target, PackedItem? ignore = null)
    {
        if (item.Removed || item.Locked || item.Offer is { } offer && item.Position == null && !CanBuy(offer) ||
            string.IsNullOrEmpty(target.Slot) || target.Rotation is < -1 or > 3)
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
            if (item.Offer is { } offer)
                UplinkSpent += offer.Price;
            else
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

    public bool CanRemove(PackedItem item)
    {
        if (item.Purchased)
            return item.Position != null;
        if (item.Locked || item.Removed || item.Prototype.TryComp<StoreComponent>(out _, _factory))
            return false;
        if (!item.Optional && !(item.Contents != null && item.Prototype.ID.StartsWith("Box", StringComparison.Ordinal)))
            return false;
        return item.Contents == null || item.Contents.Occupied.Count == 0 &&
            !Items.Any(child => child.Parent == item && !child.Removed && child.Position == null);
    }

    public void Remove(PackedItem item)
    {
        if (!CanRemove(item))
            return;
        Unplace(item);
        if (!item.Purchased)
        {
            item.Removed = true;
            if (item.Parent?.Contents is { } parent)
                parent.Edited = true;
            return;
        }
        Items.Remove(item);
        PurchaseCount--;
        if (item.Offer is { } offer)
            UplinkSpent -= offer.Price;
        else
            Cost -= item.Price;
    }

    public List<LoadoutPlacement> Save()
    {
        var result = new List<LoadoutPlacement>();
        foreach (var item in Items)
        {
            if (item.Removed)
                result.Add(item.At("discard"));
            if (item.Position is not { } position)
                continue;
            if (position.InGrid ? Grids[position.Slot].Edited : position.Slot != item.OriginalSlot)
                result.Add(position);
        }
        return result;
    }
}
