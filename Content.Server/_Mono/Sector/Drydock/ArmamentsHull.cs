using System.Globalization;
using System.Linq;
using Content.Server._Mono.FireControl;
using Content.Server.Storage.Components;
using Content.Shared._Crescent.Hardpoints;
using Content.Shared._Lua.AmmoLoader;
using Content.Shared._Mono.AmmoLoader;
using Content.Shared._Mono.ShipRepair.Components;
using Content.Shared.Storage.EntitySystems;
using Content.Shared.Weapons.Ranged.Components;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Robust.Shared.Prototypes;

namespace Content.Server._Mono.Sector.Drydock;

public sealed partial class DrydockSystem
{
    [Dependency] private SharedEntityStorageSystem _armStorage = default!;

    private sealed class ArmScan
    {
        public Dictionary<Vector2i, EntityUid> Guns = new();
        public Dictionary<Vector2i, EntityUid> Mounts = new();
        public Dictionary<LoadKey, EntityUid> Holders = new();
        public HashSet<LoadKey> Ambiguous = new();
        public List<(LoadKey Holder, EntityUid Owner, EntityUid Item)> Spares = new();
    }

    private bool TryScanArms(EntityUid grid, MapGridComponent map, out ArmScan scan)
    {
        scan = new();
        var children = Transform(grid).ChildEnumerator;
        while (children.MoveNext(out var uid))
        {
            if (TerminatingOrDeleted(uid) || EntityManager.IsQueuedForDeletion(uid) ||
                MetaData(uid).EntityPrototype is not { } proto)
                continue;

            var gun = HasComp<GunComponent>(uid) && IsArmGun(proto);
            var mount = HasComp<HardpointComponent>(uid);
            var loader = CompOrNull<AmmoLoaderComponent>(uid);
            var storage = CompOrNull<EntityStorageComponent>(uid);
            if (!gun && !mount && loader == null && storage == null &&
                ((!HasComp<BallisticAmmoProviderComponent>(uid) && !HasComp<CartridgeAmmoComponent>(uid)) || !IsArmSpare(proto)))
                continue;

            var transform = Transform(uid);
            if (transform.ParentUid != grid || transform.GridUid != grid)
                return false;
            var tile = _map.LocalToTile(grid, map, transform.Coordinates);
            if (gun || mount)
            {
                if (!transform.Anchored || !(gun ? scan.Guns : scan.Mounts).TryAdd(tile, uid))
                    return false;
                continue;
            }

            var path = loader != null ? AmmoLoaderComponent.ContainerId : storage != null ? "storage" : "loose";
            var holder = new LoadKey("spare", tile.X, tile.Y, proto.ID, path);
            if (loader == null && storage == null)
            {
                scan.Spares.Add((holder, uid, uid));
                continue;
            }

            if (!scan.Holders.TryAdd(holder, uid))
                scan.Ambiguous.Add(holder);
            var container = loader?.Container ?? storage!.Contents;
            if (container.Owner != uid || loader != null &&
                AmmoLoaderCapacity.GetStoredAmmoUnitCount(EntityManager, loader) > loader.MaxCapacity)
                return false;
            foreach (var child in container.ContainedEntities)
            {
                if (MetaData(child).EntityPrototype is not { } ammo || !IsArmSpare(ammo))
                {
                    if (loader != null)
                        return false;
                    continue;
                }
                if (Transform(child).ParentUid != uid)
                    return false;
                scan.Spares.Add((holder, uid, child));
            }
        }

        foreach (var (tile, uid) in scan.Mounts)
        {
            if (Comp<HardpointComponent>(uid).anchoring is { } linked &&
                (!scan.Guns.TryGetValue(tile, out var gun) || gun != linked))
                return false;
        }
        foreach (var (tile, uid) in scan.Guns)
        {
            if (!TryComp<HardpointAnchorableOnlyComponent>(uid, out var gun))
                continue;
            if (!scan.Mounts.TryGetValue(tile, out var mount) || gun.anchoredTo != mount ||
                !TryComp<HardpointComponent>(mount, out var socket) || socket.anchoring != uid ||
                !SharedHardpointSystem.TypesCompatible(socket.CompatibleTypes, gun.CompatibleTypes) ||
                !SharedHardpointSystem.SizeCompatible(socket.CompatibleSizes, gun.CompatibleSizes))
                return false;
        }
        return true;
    }

    private LoadKey ArmGunKey(ArmScan scan, Vector2i tile, EntityUid gun)
    {
        var mounted = scan.Mounts.TryGetValue(tile, out var mount) && HasComp<HardpointAnchorableOnlyComponent>(gun);
        var host = MetaData(mounted ? mount : gun).EntityPrototype!.ID;
        return new LoadKey("gun", tile.X, tile.Y, host, mounted ? "mount" : "fixed");
    }

    private static Dictionary<EntityUid, LoadKey> MatchStorage(LoadingMap mapped, ArmScan scan)
    {
        var assigned = new Dictionary<EntityUid, LoadKey>();
        var reserved = new HashSet<LoadKey>();
        var loaded = scan.Spares.Where(spare => spare.Holder.Path == "storage")
            .DistinctBy(spare => spare.Owner).OrderBy(spare => spare.Owner).ToArray();
        foreach (var (source, owner, _) in loaded)
        {
            if (mapped.Hosts.Contains((source.Host, source.X, source.Y)) && reserved.Add(source))
                assigned.Add(owner, source);
        }
        foreach (var (source, owner, _) in loaded)
        {
            if (assigned.ContainsKey(owner) || !mapped.Storage.TryGetValue(source.Host, out var slots))
                continue;
            foreach (var tile in slots)
            {
                var target = source with { X = tile.X, Y = tile.Y };
                if (!mapped.Hosts.Contains((source.Host, tile.X, tile.Y)) || !reserved.Add(target))
                    continue;
                assigned.Add(owner, target);
                break;
            }
        }
        return assigned;
    }

    internal bool TryCaptureArmaments(EntityUid grid, LoadingMap mapped, out List<ArmState> arms, out HashSet<EntityUid> capturedRoots, out string error)
    {
        error = "drydock-capture-failed";
        arms = new();
        capturedRoots = new();
        if (!TryComp<MapGridComponent>(grid, out var map) || !TryScanArms(grid, map, out var scan))
            return false;

        foreach (var (tile, uid) in scan.Guns)
        {
            if (!capturedRoots.Add(uid) || !TryCaptureGun(uid, out var gun, out _))
                return false;
            arms.Add(new ArmState(ArmGunKey(scan, tile, uid), true, gun));
        }
        foreach (var (tile, uid) in scan.Mounts)
        {
            if (!scan.Guns.ContainsKey(tile))
                arms.Add(new ArmState(new LoadKey("gun", tile.X, tile.Y, MetaData(uid).EntityPrototype!.ID, "mount"), false, null));
        }

        if (TryComp<ShipRepairDataComponent>(grid, out var snapshot))
        {
            var missing = new HashSet<Vector2i>();
            var palette = new Dictionary<int, (string Host, string Path)>();
            for (var i = 0; i < snapshot.EntityPalette.Count; i++)
            {
                if (!_prototypes.TryIndex(snapshot.EntityPalette[i], out var proto))
                    continue;
                if (proto.HasComp<HardpointComponent>(Factory))
                    palette[i] = (proto.ID, "mount");
                else if (IsArmGun(proto) && !proto.HasComp<HardpointAnchorableOnlyComponent>(Factory))
                    palette[i] = (proto.ID, "fixed");
            }
            foreach (var chunk in snapshot.Chunks.Values)
            {
                foreach (var spec in chunk.Entities.Values)
                {
                    if (!palette.TryGetValue(spec.ProtoIndex, out var original))
                        continue;
                    var tile = _map.LocalToTile(grid, map, new EntityCoordinates(grid, spec.LocalPosition));
                    if (scan.Guns.ContainsKey(tile) || scan.Mounts.ContainsKey(tile))
                        continue;
                    if (!missing.Add(tile))
                        return false;
                    arms.Add(new ArmState(new LoadKey("gun", tile.X, tile.Y, original.Host, original.Path), false, null));
                }
            }
        }

        var assigned = MatchStorage(mapped, scan);
        var ordinals = new Dictionary<LoadKey, int>();
        var previous = EntityUid.Invalid;
        var holder = default(LoadKey);
        foreach (var (source, owner, uid) in scan.Spares)
        {
            if (owner != previous)
            {
                previous = owner;
                holder = source;
                if (source.Path == "storage")
                {
                    if (!assigned.TryGetValue(owner, out holder))
                    {
                        error = "drydock-ammo-storage-failed";
                        return false;
                    }
                }
                else if (scan.Ambiguous.Contains(source))
                    return false;
            }
            if (!capturedRoots.Add(uid) || !TryReadArmItem(uid, out var spare) ||
                !ValidArmItem(spare, MetaData(uid).EntityPrototype!))
                return false;
            var index = ordinals.GetValueOrDefault(holder);
            if (holder.Path == "storage" && (!mapped.SpareCapacity.TryGetValue(holder.Host, out var capacity) || index >= capacity))
            {
                error = "drydock-ammo-storage-full";
                return false;
            }
            ordinals[holder] = index + 1;
            var key = holder with { Path = holder.Path + "/" + index.ToString(CultureInfo.InvariantCulture) };
            arms.Add(new ArmState(key, true, spare));
        }
        error = string.Empty;
        return true;
    }

    internal bool TryApplyArmaments(EntityUid grid, IReadOnlyList<ArmState> arms, out string error)
    {
        error = ArmError;
        if (!TryComp<MapGridComponent>(grid, out var map) || !TryScanArms(grid, map, out var scan))
            return false;

        var guns = new Dictionary<Vector2i, ArmState>();
        var ordinals = new Dictionary<LoadKey, int>();
        foreach (var state in arms)
        {
            if (state.Present != (state.Item != null))
                return false;
            var key = state.Key;
            if (key.Kind == "gun")
            {
                var tile = new Vector2i(key.X, key.Y);
                if (key.Path is not ("mount" or "fixed") || !guns.TryAdd(tile, state))
                    return false;
                if (state.Item is { } item && (!scan.Guns.TryGetValue(tile, out var uid) ||
                    ArmGunKey(scan, tile, uid) != key || !TryApplyGun(uid, item, out _)))
                    return false;
            }
            else if (key.Kind != "spare")
                return false;
        }

        var removed = false;
        foreach (var (tile, gun) in scan.Guns)
        {
            if (guns.TryGetValue(tile, out var state) && state.Present)
                continue;
            _transform.Unanchor(gun);
            Del(gun);
            removed = true;
        }
        if (removed && TryComp<FireControlGridComponent>(grid, out var fireControl))
            _fireControl.RefreshControllables(grid, fireControl);

        foreach (var (_, _, uid) in scan.Spares)
            Del(uid);
        foreach (var state in arms)
        {
            if (state.Key.Kind != "spare")
                continue;
            var key = state.Key;
            if (string.IsNullOrEmpty(key.Path) || key.Path.Length > 32)
                return false;
            var split = key.Path.LastIndexOf('/');
            if (split <= 0 || !int.TryParse(key.Path.AsSpan(split + 1), NumberStyles.None, CultureInfo.InvariantCulture, out var index))
                return false;
            var holder = key with { Path = key.Path[..split] };
            if (index != ordinals.GetValueOrDefault(holder))
                return false;
            ordinals[holder] = index + 1;
            if (state.Item is { } spare && !TryRestoreSpare(grid, map, scan, holder, spare))
                return false;
        }
        error = string.Empty;
        return true;
    }

    private bool TryRestoreSpare(EntityUid grid, MapGridComponent map, ArmScan scan, LoadKey key, LoadItem item)
    {
        var tile = new Vector2i(key.X, key.Y);
        if (!_prototypes.TryIndex<EntityPrototype>(item.Proto, out var proto) || !IsArmSpare(proto) ||
            !ValidArmItem(item, proto) || _map.GetTileRef(grid, map, tile).Tile.IsEmpty)
            return false;
        var coords = _map.GridTileToLocal(grid, map, tile);
        if (key.Path == "loose")
            return key.Host == item.Proto && TrySpawnArmItem(item, coords, out _);

        if (scan.Ambiguous.Contains(key) || !scan.Holders.TryGetValue(key, out var holder) ||
            !TrySpawnArmItem(item, coords, out var uid))
            return false;

        if (key.Path == "storage" && TryComp<EntityStorageComponent>(holder, out var storage) && !storage.Open)
        {
            if (storage.Contents.ContainedEntities.Count >= storage.Capacity && Transform(uid).Coordinates == coords)
                return true;
            if (_armStorage.CanInsert(uid, holder, storage) && _armStorage.Insert(uid, holder, storage) && storage.Contents.Contains(uid))
                return true;
        }
        if (key.Path == AmmoLoaderComponent.ContainerId && TryComp<AmmoLoaderComponent>(holder, out var loader) &&
            AmmoLoaderCapacity.GetStoredAmmoUnitCount(EntityManager, uid) <= loader.MaxCapacity - AmmoLoaderCapacity.GetStoredAmmoUnitCount(EntityManager, loader) &&
            _armContainers.Insert(uid, loader.Container))
            return true;
        Del(uid);
        return false;
    }
}
