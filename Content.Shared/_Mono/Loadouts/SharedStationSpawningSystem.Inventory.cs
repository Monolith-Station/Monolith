using Content.Shared.Preferences.Loadouts;
using Content.Shared.Storage;
using Content.Shared.Store;
using Content.Shared.Store.Components;
using Content.Shared.Roles;
using Robust.Shared.Containers;

namespace Content.Shared.Station;

public abstract partial class SharedStationSpawningSystem
{
    [Dependency] private SharedContainerSystem _containers = default!;
    private const string PendingPresetDrops = "pending-preset-drops";

    protected void EquipOrPack(EntityUid wearer, LoadoutPrototype gear, LoadoutInventory? inventory)
    {
        if (inventory == null)
        {
            EquipStartingGear(wearer, gear, raiseEvent: false);
            return;
        }
        inventory.AddGear(gear);
        EntityManager.AddComponents(wearer, gear.Components);
    }

    protected void AddAvailableHands(EntityUid wearer, LoadoutInventory inventory)
    {
        if (!_handsQuery.TryComp(wearer, out var hands))
            return;
        foreach (var hand in _handsSystem.EnumerateHands(wearer, hands))
        {
            if (hand.Container != null && hand.IsEmpty)
                inventory.Hands.Add(LoadoutInventory.HandPrefix + hand.Name, hand.Location);
        }
    }

    protected List<EntityUid>? EquipInventory(EntityUid wearer, JobPrototype job, LoadoutInventory inventory, long initialBalance, ref long balance,
        out EntityUid? presetId, List<(PackedItem Item, Func<EntityUid?> Place)>? pending = null)
    {
        var coords = Transform(wearer).Coordinates;
        var entities = new Dictionary<PackedItem, EntityUid>();
        var needed = new HashSet<PackedItem>();
        for (var i = inventory.Items.Count - 1; i >= 0; i--)
        {
            var item = inventory.Items[i];
            if (item.Parent != null && (!item.Removed || needed.Contains(item)))
                needed.Add(item.Parent);
        }
        foreach (var grid in inventory.Grids.Values)
        {
            grid.Edited |= grid.Owner.Removed;
            if (!grid.Edited)
                continue;
            for (var owner = grid.Owner.Parent; owner != null; owner = owner.Parent)
                owner.Contents!.Edited = true;
        }
        foreach (var item in inventory.Items)
        {
            if (item.Purchased || item.Parent == null && item.Removed && !needed.Contains(item))
                continue;
            if (item.Parent == null)
            {
                entities.Add(item, SpawnAtPosition(item.Prototype.ID, coords));
                continue;
            }

            if (!inventory.Grids[item.OriginalGrid!].Edited || !entities.TryGetValue(item.Parent, out var parent) ||
                !_storageQuery.TryComp(parent, out var storage))
                continue;
            foreach (var child in storage.Container.ContainedEntities)
            {
                if (MetaData(child).EntityPrototype != item.Prototype || !_containers.Remove(child, storage.Container, destination: coords))
                    continue;
                entities.Add(item, child);
                break;
            }
        }

        for (var n = inventory.Items.Count - 1; n >= 0; n--)
        {
            var item = inventory.Items[n];
            if (!item.Removed || !entities.Remove(item, out var uid))
                continue;
            Del(uid);
        }

        var remaining = new List<PackedItem>();
        foreach (var (slot, item) in inventory.Equipped)
        {
            if (entities.TryGetValue(item, out var uid) &&
                !EquipPreset(slot, item, uid))
                remaining.Add(item);
        }
        foreach (var (slot, item) in inventory.Held)
        {
            if (entities.TryGetValue(item, out var uid) && !Pickup(slot, uid))
                remaining.Add(item);
        }
        foreach (var (item, uid) in entities)
        {
            if (item.Position == null || item.Position.Value.InGrid && !InsertAt(item, uid))
                remaining.Add(item);
        }
        foreach (var item in remaining)
        {
            var uid = entities[item];
            if (item.OriginalSlot != null && EquipPreset(item.OriginalSlot, item, uid))
                continue;
            if (item.OriginalGrid != null && InsertDefault(item.OriginalGrid, uid))
                continue;
            if (item.OriginalGrid != "back" && InsertDefault("back", uid))
                continue;
            foreach (var hand in inventory.Hands.Keys)
            {
                if (!inventory.Held.ContainsKey(hand) && Pickup(hand, uid))
                    break;
            }
        }

        presetId = null;
        foreach (var item in inventory.Items)
        {
            if (item.OriginalSlot != "id" || !entities.TryGetValue(item, out var card))
                continue;

            presetId = card;
            break;
        }

        if (pending != null)
        {
            Container? loose = null;
            foreach (var uid in entities.Values)
            {
                if (TerminatingOrDeleted(uid) || _xformSystem.ContainsEntity(wearer, uid))
                    continue;

                loose ??= _containers.EnsureContainer<Container>(wearer, PendingPresetDrops);
                if (!_containers.Insert(uid, loose, force: true))
                    Del(uid);
            }
        }

        var uplink = inventory.Uplink;
        var device = inventory.JobRadio is { } radio ? entities.GetValueOrDefault(radio) : EntityUid.Invalid;

        List<EntityUid>? purchases = null;
        foreach (var item in inventory.Items)
        {
            if (!item.Purchased || item.Position is not { } position)
                continue;
            ListingDataWithCostModifiers? listing = null;
            StoreComponent? store = null;
            if (item.Offer is { } offer)
            {
                if (uplink == null || !TryComp(device, out store) || MetaData(device).EntityPrototype != uplink.Radio ||
                    !IsCarried(device) ||
                    (listing = uplink.Validate(job, device, store, offer, EntityManager.System<SharedLoadoutUplinkSystem>())) == null)
                    continue;
            }
            else if (item.Price <= 0 || item.Price > balance || initialBalance - balance > int.MaxValue - item.Price)
                continue;
            if (listing == null && pending != null)
            {
                pending.Add((item, () => PlacePurchase(item, position)));
                balance -= item.Price;
                continue;
            }
            if (PlacePurchase(item, position) is not { } uid)
                continue;
            if (listing != null)
            {
                var currency = uplink!.Currency.ID;
                var price = item.Offer!.Price;
                store!.Balance[currency] -= price;
                store.BalanceSpent[currency] = store.BalanceSpent.GetValueOrDefault(currency) + price;
                listing.PurchaseAmount++;
                continue;
            }
            (purchases ??= new()).Add(uid);
            balance -= item.Price;
        }
        return purchases;

        EntityUid? PlacePurchase(PackedItem item, LoadoutPlacement position)
        {
            if (position.InGrid && (!inventory.Grids.TryGetValue(position.Slot, out var grid) ||
                                    !entities.TryGetValue(grid.Owner, out var owner) || TerminatingOrDeleted(owner) ||
                                    EntityManager.IsQueuedForDeletion(owner) || !IsCarried(owner)))
                return null;

            var uid = SpawnAtPosition(item.Prototype.ID, Transform(wearer).Coordinates);
            var placed = position.InGrid ? InsertAt(item, uid) : inventory.Hands.ContainsKey(position.Slot)
                ? Pickup(position.Slot, uid)
                : InventorySystem.TryEquip(wearer, uid, position.Slot, silent: true);
            if (placed && _xformSystem.ContainsEntity(wearer, uid))
                return uid;
            Del(uid);
            return null;
        }

        bool IsCarried(EntityUid uid)
        {
            if (!_xformSystem.ContainsEntity(wearer, uid))
                return false;
            if (!_containers.TryGetContainer(wearer, PendingPresetDrops, out var loose))
                return true;

            foreach (var drop in loose.ContainedEntities)
            {
                if (drop == uid || _xformSystem.ContainsEntity(drop, uid))
                    return false;
            }
            return true;
        }

        bool EquipPreset(string slot, PackedItem item, EntityUid uid)
        {
            var dependsOn = inventory.Slots[slot].DependsOn;
            return InventorySystem.TryEquip(wearer, uid, slot, silent: true, force: slot == item.OriginalSlot &&
                (dependsOn == null || InventorySystem.TryGetSlotEntity(wearer, dependsOn, out _)));
        }

        bool Pickup(string slot, EntityUid uid) =>
            _handsSystem.TryPickup(wearer, uid, slot[LoadoutInventory.HandPrefix.Length..], checkActionBlocker: false, animate: false);

        bool InsertAt(PackedItem item, EntityUid uid)
        {
            if (item.Position is not { InGrid: true } pos || !inventory.Grids.TryGetValue(pos.Slot, out var grid) ||
                !entities.TryGetValue(grid.Owner, out var owner) || !_storageQuery.TryComp(owner, out var storage))
                return false;
            var location = new ItemStorageLocation(Angle.FromDegrees(pos.Rotation * 90), (pos.X, pos.Y));
            return _storage.InsertAt((owner, storage), uid, location, out _, playSound: false, stackAutomatically: false);
        }

        bool InsertDefault(string key, EntityUid uid)
        {
            return inventory.Grids.TryGetValue(key, out var grid) && entities.TryGetValue(grid.Owner, out var owner) &&
                   _storageQuery.TryComp(owner, out var storage) && _storage.Insert(owner, uid, out _, storageComp: storage, playSound: false);
        }
    }

    protected void ReleasePresetDrops(EntityUid wearer)
    {
        if (!_containers.TryGetContainer(wearer, PendingPresetDrops, out var loose))
            return;

        var coords = Transform(wearer).Coordinates;
        for (var i = loose.ContainedEntities.Count - 1; i >= 0; i--)
            _containers.Remove(loose.ContainedEntities[i], loose, force: true, destination: coords);
        _containers.ShutdownContainer(loose);
    }
}
