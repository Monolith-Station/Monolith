using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using Content.Server._Mono.FireControl;
using Content.Shared._Crescent.Hardpoints;
using Content.Shared._Mono.Sector.Drydock;
using Content.Shared.Actions;
using Content.Shared.Weapons.Ranged.Components;
using Robust.Shared.Audio.Components;
using Robust.Shared.Map;
using Robust.Shared.Prototypes;

namespace Content.Server._Mono.Sector.Drydock;

internal sealed record PadGun(EntityCoordinates Position, EntityUid[]? Contents, LoadItem Original, LoadItem Stored, LoadItem? Removed);

public sealed partial class DrydockSystem
{
    internal bool CapturePadGun(EntityUid grid, EntityUid uid, [NotNullWhen(true)] out PadGun? result)
    {
        result = null;
        if (!SupplyIntact(uid) || MetaData(uid).EntityPrototype is not { } proto || !StoredHardpoint.CanStore(proto, Factory) ||
            !TryComp<HardpointAnchorableOnlyComponent>(uid, out var mount) || mount.anchoredTo != null ||
            Transform(uid) is not { Anchored: false } xform || xform.ParentUid != grid || _armContainers.IsEntityInContainer(uid) ||
            !TryCaptureGun(uid, out var item, out _))
            return false;

        TryComp<BallisticAmmoProviderComponent>(uid, out var provider);
        var children = xform.ChildEnumerator;
        while (children.MoveNext(out var child))
        {
            if (!_armContainers.TryGetContainingContainer(uid, child, out var container))
            {
                if (!HasComp<AudioComponent>(child) || Transform(child).ChildCount != 0 || _armContainers.IsEntityInContainer(child))
                    return false;
                continue;
            }
            if (container.ID == ActionsContainerComponent.ContainerId)
            {
                if (Transform(child).ChildCount != 0 || !HasComp<InstantActionComponent>(child) &&
                    !HasComp<EntityTargetActionComponent>(child) && !HasComp<WorldTargetActionComponent>(child) &&
                    !HasComp<EntityWorldTargetActionComponent>(child))
                    return false;
                continue;
            }
            if (container != provider?.Container && container.ID is not (ArmMagazine or ArmChamber))
                return false;
        }

        var stored = item;
        LoadItem? removed = null;
        if (RemovableAmmo(item, out _) is { } ammo)
        {
            if (item.Magazine != null)
            {
                removed = ammo;
                stored = item with { Magazine = null };
            }
            else if (provider is { Cycleable: true, InfiniteUnspawned: false })
            {
                if (item.Rounds is [var run] && item.VirtualCount == 0)
                {
                    removed = run;
                    stored = item with { Rounds = new() };
                }
                else if (item.Rounds.Count == 0)
                {
                    removed = ammo with { Count = item.VirtualCount };
                    stored = item with { VirtualCount = 0 };
                }
            }
        }
        result = new PadGun(xform.Coordinates, PadAmmoIds(uid, item), item, stored, removed);
        return true;
    }

    internal string? StorePadGuns(EntityUid grid, Dictionary<string, int> counts, LoadingRack rack, int limit,
        Dictionary<EntityUid, PadGun> expected, Func<Dictionary<EntityUid, PadGun>?> rescan)
    {
        if (!ReferenceEquals(GetRack(counts), rack) || !ValidRack(rack, counts) || expected.Count == 0 || !_busyDocks.Add(grid))
            return "strategic-supplies-changed";
        try
        {
            if (expected.Count > limit - rack.Guns.Count)
                return "strategic-guns-full";
            var next = rack.Draft();
            var projected = new Dictionary<string, int>(counts);
            foreach (var gun in expected.Values)
            {
                next.Guns.Add(gun.Stored);
                projected[gun.Stored.Proto] = projected.GetValueOrDefault(gun.Stored.Proto) + 1;
                if (gun.Removed is not { } ammo)
                    continue;
                if (ammo.Count > limit - next.SupplyCount)
                    return "drydock-supply-full";
                for (var i = 0; i < ammo.Count; i++)
                    next.Ammo.Add(ammo with { Count = 1 });
            }
            if (!ValidRack(next, projected) || rescan() is not { } current || !ReferenceEquals(GetRack(counts), rack) ||
                current.Count != expected.Count)
                return "strategic-supplies-changed";
            foreach (var (uid, original) in expected)
            {
                if (!current.TryGetValue(uid, out var gun) || original.Position != gun.Position ||
                    !original.Contents.AsSpan().SequenceEqual(gun.Contents) || !SameContents(original.Original, gun.Original) ||
                    !SameContents(original.Stored, gun.Stored) || !SameContents(original.Removed, gun.Removed))
                    return "strategic-supplies-changed";
            }
            foreach (var uid in expected.Keys)
            {
                ReleaseGunSnapshot(uid);
                Del(uid);
            }
            foreach (var (id, count) in projected)
                counts[id] = count;
            SetRack(counts, next);
            return null;
        }
        finally
        {
            _busyDocks.Remove(grid);
        }
    }

    internal List<DrydockSupplyEntry>? GunLabels(LoadingRack? rack)
    {
        if (rack == null)
            return null;
        var labels = new List<DrydockSupplyEntry>(rack.Guns.Count);
        foreach (var gun in rack.Guns)
            labels.Add(GunLabel(gun, labels.Count.ToString(CultureInfo.InvariantCulture), labels.Count + 1));
        return labels;
    }

    private DrydockSupplyEntry GunLabel(LoadItem gun, string token, int number)
    {
        var text = SupplyDetail(new SupplyEntry(gun, null));
        if (gun.Chamber is { } shot)
            text = Loc.GetString(shot.Spent ? "drydock-chamber-spent" : "drydock-chamber", ("contents", text),
                ("round", _prototypes.Index<EntityPrototype>(shot.Proto).Name));
        text = Loc.GetString("drydock-stock-numbered", ("number", number), ("item", text));
        var hover = gun.Magazine is { } magazine
            ? Loc.GetString("drydock-stock-contents", ("name", text), ("contents", _prototypes.Index<EntityPrototype>(magazine.Proto).Name))
            : text;
        if (AmmoDetails(gun.Magazine ?? gun) is { } ammo)
            hover += "\n" + ammo;
        if (gun.BoltClosed is { } closed)
            hover += "\n" + Loc.GetString(closed ? "drydock-bolt-closed" : "drydock-bolt-open");
        return new DrydockSupplyEntry(token, text, hover == text ? null : hover);
    }

    private string? AmmoDetails(LoadItem ammo)
    {
        if (ammo.Rounds.Count == 0 && ammo.VirtualCount == 0)
            return null;
        var counts = new Dictionary<(string Proto, bool Spent), int>();
        foreach (var run in ammo.Rounds)
        {
            var key = (run.Proto, run.Spent);
            counts[key] = counts.GetValueOrDefault(key) + run.Count;
        }
        if (ammo.VirtualCount > 0 && ammo.VirtualProto is { } id)
            counts[(id, false)] = counts.GetValueOrDefault((id, false)) + ammo.VirtualCount;
        var lines = new List<string>(counts.Count);
        foreach (var ((proto, spent), count) in counts)
            lines.Add(Loc.GetString(spent ? "drydock-spent-rounds" : "strategic-guns-entry",
                ("name", _prototypes.Index<EntityPrototype>(proto).Name), ("count", count)));
        return string.Join("\n", lines);
    }

    internal bool TryMountStoredGun(EntityUid grid, Dictionary<string, int> counts, LoadingRack rack, int index,
        EntityUid mount)
    {
        if ((uint) index >= rack.Guns.Count || !TryComp<HardpointComponent>(mount, out var socket) ||
            socket.anchoring != null || !_prototypes.TryIndex<EntityPrototype>(rack.Guns[index].Proto, out var proto) ||
            !StoredHardpoint.Fits(socket, proto, Factory))
            return false;

        var xform = Transform(mount);
        if (!TryWithdrawPadGun(grid, counts, rack, index, xform.Coordinates,
                gun => Transform(gun).Anchored && Comp<HardpointAnchorableOnlyComponent>(gun).anchoredTo == mount &&
                       socket.anchoring == gun, mount))
            return false;
        if (TryComp<FireControlGridComponent>(grid, out var control))
            _fireControl.RefreshControllables(grid, control);
        return true;
    }

    internal bool TryWithdrawPadGun(EntityUid grid, Dictionary<string, int> counts, LoadingRack rack, int index,
        EntityCoordinates coords, Func<EntityUid, bool> authorized, EntityUid? mount = null)
    {
        if ((uint) index >= rack.Guns.Count || !ValidRack(rack, counts) || !_busyDocks.Add(grid))
            return false;
        EntityUid? pending = null;
        try
        {
            var id = rack.Guns[index].Proto;
            var uid = SpawnAttachedTo(id, coords, rotation: mount is { } point ? Transform(point).LocalRotation : default);
            pending = uid;
            if (mount == null)
                _transform.Unanchor(uid);
            if (Transform(uid).Anchored != mount.HasValue || !TryApplyGun(uid, rack.Guns[index], out _) || !authorized(uid))
                return false;
            if (mount == null && (!CapturePadGun(grid, uid, out var restored) || restored.Position != coords ||
                !SameContents(rack.Guns[index], restored.Original)))
                return false;
            if (!ReferenceEquals(GetRack(counts), rack))
                return false;
            var next = rack with { Guns = new(rack.Guns) };
            next.Guns.RemoveAt(index);
            var projected = new Dictionary<string, int>(counts);
            if (!TakeGun(projected, id) || !ValidRack(next, projected) || !TakeGun(counts, id))
                return false;
            SetRack(counts, next);
            pending = null;
            return true;
        }
        finally
        {
            if (pending != null)
                Del(pending.Value);
            _busyDocks.Remove(grid);
        }
    }
}
