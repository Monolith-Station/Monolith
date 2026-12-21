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

    protected void EquipOrPack(EntityUid wearer, LoadoutPrototype gear, LoadoutInventory? inventory, bool optional = false)
    {
        if (inventory == null)
        {
            EquipStartingGear(wearer, gear, raiseEvent: false);
            return;
        }
        inventory.AddGear(gear, optional);
        EntityManager.AddComponents(wearer, gear.Components);
    }

    protected List<EntityUid>? EquipInventory(EntityUid wearer, JobPrototype job, LoadoutInventory inventory, long initialBalance, ref long balance)
    {
        var coords = Transform(wearer).Coordinates;
        var entities = new Dictionary<PackedItem, EntityUid>();
        foreach (var grid in inventory.Grids.Values)
        {
            if (!grid.Edited && !grid.Owner.Removed)
                continue;
            for (var owner = grid.Owner.Parent; owner != null; owner = owner.Parent)
                owner.Contents!.Edited = true;
        }
        foreach (var item in inventory.Items)
        {
            if (item.Purchased || item.Removed && item.Contents == null && item.Parent == null)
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
            if (!item.Removed || !entities.TryGetValue(item, out var uid) ||
                _storageQuery.TryComp(uid, out var storage) && storage.Container.ContainedEntities.Count != 0)
                continue;
            entities.Remove(item);
            Del(uid);
        }

        var remaining = new List<PackedItem>();
        foreach (var (slot, item) in inventory.Equipped)
        {
            if (entities.TryGetValue(item, out var uid) &&
                !InventorySystem.TryEquip(wearer, uid, slot, silent: true, force: slot == item.OriginalSlot))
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
            if (item.OriginalSlot != null && InventorySystem.TryEquip(wearer, uid, item.OriginalSlot, silent: true, force: true))
                continue;
            if (item.OriginalGrid != null && InsertDefault(item.OriginalGrid, uid))
                continue;
            if (item.OriginalGrid != null && item.OriginalGrid != "back" && InsertDefault("back", uid))
                continue;
            if (_handsQuery.TryComp(wearer, out var hands))
                _handsSystem.TryPickupAnyHand(wearer, uid, checkActionBlocker: false, handsComp: hands);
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
                    !_xformSystem.ContainsEntity(wearer, device) ||
                    (listing = uplink.Validate(job, device, store, offer, EntityManager.System<SharedLoadoutUplinkSystem>())) == null)
                    continue;
            }
            else if (item.Price <= 0 || item.Price > balance || initialBalance - balance > int.MaxValue - item.Price)
                continue;
            var uid = SpawnAtPosition(item.Prototype.ID, coords);
            var placed = position.InGrid ? InsertAt(item, uid) : InventorySystem.TryEquip(wearer, uid, position.Slot, silent: true);
            if (!placed || !_xformSystem.ContainsEntity(wearer, uid))
            {
                Del(uid);
                continue;
            }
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
}
