using Content.Shared.Preferences.Loadouts;
using Content.Shared.Storage;
using Robust.Shared.Containers;

namespace Content.Shared.Station;

public abstract partial class SharedStationSpawningSystem
{
    [Dependency] private SharedContainerSystem _containers = default!;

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

    protected List<EntityUid>? EquipInventory(EntityUid wearer, LoadoutInventory inventory, long initialBalance, ref long balance)
    {
        var coords = Transform(wearer).Coordinates;
        var entities = new Dictionary<PackedItem, EntityUid>();
        foreach (var item in inventory.Items)
        {
            if (item.Purchased)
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

        List<EntityUid>? purchases = null;
        foreach (var item in inventory.Items)
        {
            if (!item.Purchased || item.Price <= 0 || item.Price > balance || initialBalance - balance > int.MaxValue - item.Price ||
                item.Position is not { } position)
                continue;
            var uid = SpawnAtPosition(item.Prototype.ID, coords);
            var placed = position.InGrid ? InsertAt(item, uid) : InventorySystem.TryEquip(wearer, uid, position.Slot, silent: true);
            if (!placed || !_xformSystem.ContainsEntity(wearer, uid))
            {
                Del(uid);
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
