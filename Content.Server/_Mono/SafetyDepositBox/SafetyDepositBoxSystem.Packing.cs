using System.IO;
using Content.Server.Database;
using Content.Shared._WF.SafetyDepositBox.Components;
using Content.Shared.Item;
using Content.Shared.Storage;

namespace Content.Server._WF.SafetyDepositBox;

public sealed partial class SafetyDepositBoxSystem
{
    [Dependency] private SharedItemSystem _items = default!;

    private bool RestoreItems(EntityUid box, WayfarerSafetyDepositBox snapshot, bool recover,
        List<EntityUid> overflow, out int skipped)
    {
        skipped = 0;
        if (!TryComp<StorageComponent>(box, out var storage))
            return false;

        var loaded = new List<EntityUid>(snapshot.Items.Count);
        var complete = false;
        try
        {
            foreach (var record in snapshot.Items)
            {
                if (!TryLoadStoredItem(snapshot.BoxId, record, out var item))
                {
                    if (!recover)
                        return false;

                    skipped++;
                    continue;
                }

                loaded.Add(item);
                // Mark item as having been stored in a deposit box
                EnsureComp<SafetyDepositStoredComponent>(item);
            }

            if (loaded.Count <= storage.Grid.GetArea() && TryPack((box, storage), loaded))
            {
                complete = true;
                return true;
            }

            Log.Warning($"Couldn't pack all restored items for safety deposit box {snapshot.BoxId}.");
            if (!recover)
                return false;

            foreach (var item in loaded)
            {
                if (!IsLive(item) || !TryComp<ItemComponent>(item, out var component))
                    return false;

                if (storage.Container.Contains(item))
                    continue;

                if (_storage.TryGetAvailableGridSpace((box, storage), (item, component), out var location) &&
                    _storage.InsertAt((box, storage), (item, component), location.Value, out _, playSound: false, stackAutomatically: false))
                    continue;

                overflow.Add(item);
            }

            complete = true;
            return true;
        }
        finally
        {
            if (!complete)
            {
                overflow.Clear();
                foreach (var item in loaded)
                {
                    if (Exists(item))
                        Del(item);
                }
            }
        }
    }

    private bool TryLoadStoredItem(Guid boxId, WayfarerSafetyDepositBoxItem record, out EntityUid item)
    {
        item = default;
        var source = $"safety deposit box {boxId}, item record {record.Id}";
        try
        {
            using var reader = new StringReader(record.EntityData);
            if (!_loader.TryLoadEntity(reader, source, out var entity))
            {
                Log.Warning($"Couldn't load {source}.");
                return false;
            }

            item = entity.Value.Owner;
        }
        catch (Exception ex)
        {
            Log.Error($"Couldn't load {source}: {ex}");
            return false;
        }

        if (IsLive(item) && HasComp<ItemComponent>(item))
            return true;

        Log.Warning($"{source} didn't restore a live item.");
        if (Exists(item))
            Del(item);
        return false;
    }

    private bool TryPack(Entity<StorageComponent> box, List<EntityUid> items)
    {
        Entity<StorageComponent?> storage = (box.Owner, box.Comp);
        var bounds = box.Comp.Grid.GetBoundingBox();
        var width = bounds.Right - bounds.Left + 1;
        if (width * (bounds.Top - bounds.Bottom + 1) > sizeof(ulong) * 8)
            return false;

        var choices = new List<(EntityUid Item, Dictionary<ulong, ItemStorageLocation> Placements)>(items.Count);
        foreach (var item in items)
        {
            var placements = new Dictionary<ulong, ItemStorageLocation>();
            var ent = (item, Comp<ItemComponent>(item));
            for (var y = bounds.Bottom; y <= bounds.Top; y++)
            for (var x = bounds.Left; x <= bounds.Right; x++)
            for (var turn = 0; turn < 4; turn++)
            {
                var location = new ItemStorageLocation(Angle.FromDegrees(90 * turn), (x, y));
                if (!_storage.ItemFitsInGridLocation(ent, storage, location))
                    continue;

                var mask = 0UL;
                foreach (var shape in _items.GetAdjustedItemShape(ent, location))
                {
                    for (var row = shape.Bottom; row <= shape.Top; row++)
                    for (var col = shape.Left; col <= shape.Right; col++)
                        mask |= 1UL << ((row - bounds.Bottom) * width + col - bounds.Left);
                }
                if (mask != 0)
                    placements.TryAdd(mask, location);
            }
            if (placements.Count == 0)
                return false;
            choices.Add((item, placements));
        }

        choices.Sort((a, b) => a.Placements.Count.CompareTo(b.Placements.Count));
        var visited = new HashSet<(int, ulong)>();
        var plan = new ItemStorageLocation[items.Count];
        bool Place(int index, ulong occupied)
        {
            if (index == choices.Count)
                return true;
            if (!visited.Add((index, occupied)))
                return false;

            foreach (var (mask, location) in choices[index].Placements)
            {
                if ((occupied & mask) != 0)
                    continue;
                plan[index] = location;
                if (Place(index + 1, occupied | mask))
                    return true;
            }
            return false;
        }

        if (!Place(0, 0))
            return false;

        for (var i = 0; i < choices.Count; i++)
        {
            if (!_storage.InsertAt(storage, choices[i].Item, plan[i], out _, playSound: false, stackAutomatically: false))
                return false;
        }
        return box.Comp.Container.ContainedEntities.Count == items.Count;
    }
}
