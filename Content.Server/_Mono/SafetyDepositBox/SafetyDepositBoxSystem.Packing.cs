using System.IO;
using Content.Server.Database;
using Content.Shared._WF.SafetyDepositBox.Components;
using Content.Shared.Item;
using Content.Shared.Storage;

namespace Content.Server._WF.SafetyDepositBox;

public sealed partial class SafetyDepositBoxSystem
{
    [Dependency] private SharedItemSystem _items = default!;

    private bool RestoreItems(EntityUid box, List<WayfarerSafetyDepositBoxItem> records)
    {
        if (!TryComp<StorageComponent>(box, out var storage) || records.Count > storage.Grid.GetArea())
            return false;

        var loaded = new List<EntityUid>(records.Count);
        var complete = false;
        try
        {
            foreach (var record in records)
            {
                using var reader = new StringReader(record.EntityData);
                if (!_loader.TryLoadEntity(reader, "safety deposit box", out var entity))
                    return false;

                var item = entity.Value.Owner;
                loaded.Add(item);
                if (!IsLive(item) || !HasComp<ItemComponent>(item))
                    return false;

                // Mark item as having been stored in a deposit box
                EnsureComp<SafetyDepositStoredComponent>(item);
            }

            complete = TryPack((box, storage), loaded);
            return complete;
        }
        finally
        {
            if (!complete)
            {
                foreach (var item in loaded)
                {
                    if (Exists(item))
                        Del(item);
                }
            }
        }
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
