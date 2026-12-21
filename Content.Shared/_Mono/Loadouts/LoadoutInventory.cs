using System.Linq;
using Content.Shared.Access.Components;
using Content.Shared.Body.Components;
using Content.Shared.Body.Part;
using Content.Shared.Body.Prototypes;
using Content.Shared.Body.Systems;
using Content.Shared.Clothing.Components;
using Content.Shared.Containers;
using Content.Shared.Hands.Components;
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
using Robust.Shared.Physics;
using Robust.Shared.Physics.Components;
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

    public const string HandPrefix = "hand:";
    public Dictionary<string, HandLocation> Hands { get; } = new();
    public Dictionary<string, PackedItem> Held { get; } = new();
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
        if (mob.TryComp<HandsComponent>(out _, result._factory) && mob.TryComp<BodyComponent>(out var body, result._factory) &&
            prototypes.TryIndex(body.Prototype, out var template))
            result.AddHands(template);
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

    private void AddHands(BodyPrototype body)
    {
        var visited = new HashSet<string> { body.Root };
        var queue = new Queue<(string Slot, bool ParentEnabled)>();
        queue.Enqueue((body.Root, false));
        while (queue.TryDequeue(out var current))
        {
            if (!body.Slots.TryGetValue(current.Slot, out var slot) || !_prototypes.TryIndex(slot.Part, out var proto) ||
                !proto.TryComp<BodyPartComponent>(out var part, _factory))
                continue;
            foreach (var next in slot.Connections)
            {
                if (visited.Add(next))
                    queue.Enqueue((next, part.Enabled));
            }
            if (!current.ParentEnabled || !part.Enabled || part.PartType != BodyPartType.Hand)
                continue;
            Hands.Add(HandPrefix + SharedBodySystem.GetPartSlotContainerId(current.Slot), part.Symmetry switch
            {
                BodyPartSymmetry.Left => HandLocation.Left,
                BodyPartSymmetry.Right => HandLocation.Right,
                _ => HandLocation.Middle,
            });
        }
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
            Locked = proto.TryComp<PdaComponent>(out _, _factory) || proto.TryComp<IdCardComponent>(out _, _factory) ||
                     proto.TryComp<StoreComponent>(out _, _factory) && slot != null,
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
            if (item.StartsInHand && requested.TryGetValue((item.Prototype.ID, item.Index), out var target))
                TryMove(item, target);
        }
        foreach (var item in Items)
        {
            if (!item.StartsInHand && !item.Locked && requested.TryGetValue((item.Prototype.ID, item.Index), out var target))
                TryMove(item, target);
        }

        for (var n = Items.Count - 1; n >= 0; n--)
        {
            var item = Items[n];
            if (requested.TryGetValue((item.Prototype.ID, item.Index), out var target) && target == item.At("discard") && CanRemove(item))
                ApplyDiscard(item, requested);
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

        if (offers != null)
            ReplayPurchases(layout, offers);

        if (_expandedSupplies)
        {
            foreach (var item in Items)
            {
                if (!item.Removed && item.Position == null && item.Parent == null && item.OriginalGrid == "back")
                    PackOverflow(item);
            }
        }

        foreach (var item in Items)
        {
            if (!item.StartsInHand || item.Removed || item.Position != null)
                continue;
            foreach (var hand in Hands.Keys)
            {
                if (!Held.TryAdd(hand, item))
                    continue;
                item.Position = item.At(hand);
                break;
            }
            if (item.Position == null && !item.Locked)
                Stow(item);
        }
    }

    private void ReplayPurchases(List<LoadoutPlacement> layout, LoadoutOffers offers)
    {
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

    private bool AutoPack(PackedItem item, LoadoutGrid grid, bool edited = false)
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
            if (item.Position != null)
                Unplace(item);
            Place(item, target, edited);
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

        if (Hands.ContainsKey(target.Slot))
            return target.X == 0 && target.Y == 0 && item.Item != null &&
                   (!Held.TryGetValue(target.Slot, out var held) || held == item || held == ignore) &&
                   (item.Item.PickupStatic || !item.Prototype.TryComp<PhysicsComponent>(out var physics, _factory) || physics.BodyType != BodyType.Static);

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
        else if (Hands.ContainsKey(target.Slot))
            Held[target.Slot] = item;
        else
            Equipped[target.Slot] = item;
    }

    private void Unplace(PackedItem item)
    {
        if (item.Position is not { } current)
            return;
        if (current.InGrid)
            Grids[current.Slot].SetCells(item, current, false);
        else if (Hands.ContainsKey(current.Slot))
            Held.Remove(current.Slot);
        else
            Equipped.Remove(current.Slot);
        item.Position = null;
    }

    public bool CanRemove(PackedItem item)
    {
        if (item.Purchased)
            return item.Position != null;
        return !item.Removed && (item.Optional || item.Contents != null && item.Prototype.ID.StartsWith("Box", StringComparison.Ordinal)) &&
               CanDiscard(item);
    }

    private bool CanDiscard(PackedItem item)
    {
        if (item.Locked || item.Purchased || item.Prototype.TryComp<StoreComponent>(out _, _factory) ||
            item.Contents != null && (item.Prototype.TryComp<EntityTableContainerFillComponent>(out _, _factory) ||
                                      item.Prototype.TryComp<ContainerFillComponent>(out _, _factory)))
            return false;
        if (!item.Prototype.TryComp<StorageFillComponent>(out var fill, _factory))
            return true;
        return item.Contents != null && fill.Contents.All(entry => entry.PrototypeId != null && entry.SpawnProbability == 1 &&
            entry.GroupId == null && entry.MaxAmount <= entry.Amount) &&
            fill.Contents.Sum(entry => entry.Amount) == Items.Count(child => child.Parent == item);
    }

    private void MarkRemoved(PackedItem item, bool withParent)
    {
        Unplace(item);
        item.Removed = true;
        item.RemovedWithParent = withParent;
        if (item.Parent?.Contents is { } parent)
            parent.Edited = true;
    }

    private void ApplyDiscard(PackedItem root, Dictionary<(string, int), LoadoutPlacement> requested)
    {
        var group = new List<PackedItem> { root };
        for (var i = 0; i < group.Count; i++)
        {
            var parent = group[i];
            if (parent.Contents is not { } grid)
                continue;
            if (grid.Occupied.Count != 0)
                return;
            foreach (var child in Items)
            {
                if (child.Parent != parent || child.Removed || child.Position != null)
                    continue;
                if (!requested.TryGetValue((child.Prototype.ID, child.Index), out var marker) ||
                    marker != child.At($"discard:{grid.Key}") || !CanDiscard(child))
                    return;
                group.Add(child);
            }
        }
        foreach (var item in group)
            MarkRemoved(item, item != root);
    }

    public bool TryRemove(PackedItem item, bool contents)
    {
        if (!CanRemove(item) || !Items.Contains(item))
            return false;
        if (item.Purchased)
        {
            Unplace(item);
            Items.Remove(item);
            PurchaseCount--;
            if (item.Offer is { } offer)
                UplinkSpent -= offer.Price;
            else
                Cost -= item.Price;
            return true;
        }

        var discard = new List<PackedItem> { item };
        var keep = new List<PackedItem>();
        for (var i = 0; i < discard.Count; i++)
        {
            var parent = discard[i];
            if (parent.Contents is not { } grid)
                continue;
            foreach (var child in Items)
            {
                if (child.Removed || !(child.Position is { InGrid: true } pos && pos.Slot == grid.Key ||
                                      child.Position == null && child.Parent == parent))
                    continue;
                if (contents && child.Parent == parent && CanDiscard(child))
                    discard.Add(child);
                else
                    keep.Add(child);
            }
        }
        return EditPresets(() =>
        {
            foreach (var removed in discard)
                MarkRemoved(removed, removed != item);
            return keep.OrderByDescending(child => child.Area).All(child => !child.Locked && Stow(child));
        });
    }

    public bool TryRestore(PackedItem item)
    {
        if (!item.Removed || item.RemovedWithParent || !Items.Contains(item))
            return false;
        return EditPresets(() =>
        {
            item.Removed = false;
            if (!Stow(item))
                return false;
            var parents = new Queue<PackedItem>();
            parents.Enqueue(item);
            while (parents.TryDequeue(out var parent))
            {
                foreach (var child in Items.Where(child => child.RemovedWithParent && child.Parent == parent)
                             .OrderByDescending(child => child.Area))
                {
                    child.Removed = child.RemovedWithParent = false;
                    if (!Stow(child))
                        return false;
                    if (child.Contents != null)
                        parents.Enqueue(child);
                }
            }
            return true;
        });
    }

    private bool Stow(PackedItem item)
    {
        if (item.OriginalSlot is { } slot && TryMove(item, item.At(slot)))
            return true;
        if (item.StartsInHand && Hands.Keys.Any(hand => TryMove(item, item.At(hand))))
            return true;
        if (item.OriginalGrid != null && Grids.TryGetValue(item.OriginalGrid, out var original) && AutoPack(item, original, true))
            return true;
        foreach (var owner in Equipped.Values)
        {
            if (owner.Contents is { } grid && grid.Key != item.OriginalGrid && AutoPack(item, grid, true))
                return true;
        }
        foreach (var pocket in Slots.Values)
        {
            if ((pocket.SlotFlags & SlotFlags.POCKET) != 0 && TryMove(item, item.At(pocket.Name)))
                return true;
        }
        return !item.StartsInHand && Hands.Keys.Any(hand => TryMove(item, item.At(hand)));
    }

    private bool EditPresets(Func<bool> edit)
    {
        var previous = Items.Select(item => (item.Position, item.Removed, item.RemovedWithParent)).ToArray();
        var edits = Grids.Values.Where(grid => grid.Edited).ToHashSet();
        if (edit() && (Items.Count <= MaxPlacements || Save().Count <= MaxPlacements))
            return true;
        foreach (var item in Items)
            Unplace(item);
        for (var i = 0; i < Items.Count; i++)
        {
            var item = Items[i];
            item.Removed = previous[i].Removed;
            item.RemovedWithParent = previous[i].RemovedWithParent;
            if (previous[i].Position is { } position)
                Place(item, position);
        }
        foreach (var grid in Grids.Values)
            grid.Edited = edits.Contains(grid);
        return false;
    }

    public List<LoadoutPlacement> Save()
    {
        var result = new List<LoadoutPlacement>();
        foreach (var item in Items)
        {
            if (item.Removed)
                result.Add(item.At(item.RemovedWithParent ? $"discard:{item.OriginalGrid}" : "discard"));
            if (item.Position is not { } position)
                continue;
            if (position.InGrid ? Grids[position.Slot].Edited : position.Slot != item.OriginalSlot)
                result.Add(position);
        }
        return result;
    }
}
