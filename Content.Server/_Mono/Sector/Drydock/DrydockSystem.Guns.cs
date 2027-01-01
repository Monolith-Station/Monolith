using Content.Server._Mono.FireControl;
using Content.Shared._Crescent.Hardpoints;
using Content.Shared._Mono.Company;
using Content.Shared._Mono.Sector.Components;
using Content.Shared._Mono.Sector.Datums;
using Content.Shared._Mono.Sector.Drydock;
using Content.Shared._Mono.ShipRepair.Components;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Robust.Shared.Prototypes;

namespace Content.Server._Mono.Sector.Drydock;

public sealed partial class DrydockSystem
{
    [Dependency] private SharedTransformSystem _transform = default!;
    [Dependency] private FireControlSystem _fireControl = default!;

    public (Dictionary<string, int>? Company, Dictionary<string, int>? Personal) GetGunStocks(
        EntityUid grid, DrydockComponent dock, EntityUid actor)
    {
        return CanUseDrydock(grid, dock, actor, out var outpost, out var ckey, out var company, out _)
            ? GunStocks(dock, outpost, ckey, company)
            : default;
    }

    private static bool CompanyStockAvailable(StrategicOutpostComponent outpost)
        => outpost.Owner != null && outpost.Control == SectorControl.Controlled && outpost.ClaimStart == null &&
           !outpost.Relinquishing && outpost.ClaimingCompany == null && outpost.Capture == null;

    private static (Dictionary<string, int>? Company, Dictionary<string, int>? Personal) GunStocks(
        DrydockComponent dock, StrategicOutpostComponent outpost, string ckey, ProtoId<CompanyPrototype>? company)
    {
        var owner = company != null && company == outpost.Owner;
        var shared = CompanyStockAvailable(outpost) && (owner || IsAuthorizedCompany(dock, outpost, company))
            ? dock.CompanyGuns : null;
        if (!dock.AllowPersonalStorage || dock.PersonalRequireMatchingCompany && !owner)
            return (shared, null);

        if (!dock.PersonalGuns.TryGetValue(ckey, out var personal))
            dock.PersonalGuns[ckey] = personal = new();
        return (shared, personal);
    }

    public static bool TakeGun(Dictionary<string, int> stock, string id)
    {
        if (!stock.TryGetValue(id, out var count) || count <= 0)
            return false;

        if (count == 1)
            stock.Remove(id);
        else
            stock[id] = count - 1;
        return true;
    }

    public void ReleaseGunSnapshot(EntityUid gun, EntityUid? depositingHull = null)
    {
        _repair.ReleaseStoredEntity(gun, depositingHull);
    }

    private void OnRefit(Entity<DrydockTerminalComponent> ent, ref DrydockRefitMessage args)
    {
        if (ResolveLoading(ent.Owner, args.Actor, args.HullId) is not { } context)
        {
            _popup.PopupEntity(Loc.GetString("drydock-not-your-hull"), ent.Owner, args.Actor);
            return;
        }

        if (args.Slot is { } index)
        {
            var key = (ent.Owner, args.Actor);
            if (_loadingViews.Remove(key, out var view) && CurrentLoading(view, context, args.Revision) &&
                TryRefit(context, view, index, args))
                PlayConfirmSound(args.Actor, ent.Owner, ent.Comp);
            else
            {
                _popup.PopupEntity(Loc.GetString("drydock-refit-failed"), ent.Owner, args.Actor);
                PlayDenySound(args.Actor, ent.Owner, ent.Comp);
            }
        }

        SendLoadout(ent.Owner, args.Actor, args.HullId);
    }

    private bool TryRefit(LoadingContext context, LoadingView view, int index, DrydockRefitMessage request)
    {
        var (dock, _, hull, load, stock, rack) = context;
        if ((uint) index >= hull.Hardpoints.Count || rack == null || !ValidRack(rack, stock))
            return false;

        var slot = hull.Hardpoints[index];
        var key = new LoadKey("gun", slot.X, slot.Y, slot.Mount, "mount");
        var armIndex = load.Arms.FindIndex(arm => arm.Key == key);
        if (armIndex < 0 || slot.Gun != request.PreviousGun || load.Arms[armIndex].Item?.Proto != slot.Gun)
            return false;

        var guns = new List<LoadItem>(rack.Guns);
        var counts = new Dictionary<string, int>(stock);
        LoadItem? replacement = null;
        if (request.Gun is { } gun)
        {
            if (request.StockId == null || !view.Guns.TryGetValue(request.StockId, out var selected) ||
                (uint) selected >= guns.Count || guns[selected].Proto != gun || !TakeGun(counts, gun))
                return false;
            replacement = guns[selected];
            guns.RemoveAt(selected);
        }
        else if (request.StockId != null || slot.Gun == null)
            return false;

        if (load.Arms[armIndex].Item is { } previous)
        {
            guns.Add(previous);
            counts[previous.Proto] = counts.GetValueOrDefault(previous.Proto) + 1;
        }
        if (guns.Count > (hull.Personal ? dock.MaxPersonalGuns : dock.MaxCompanyGuns))
            return false;

        var updated = new HullLoading(new(load.Arms), load.Engineering);
        updated.Arms[armIndex] = new ArmState(key, replacement != null, replacement);
        var slots = new List<StoredHardpoint>(hull.Hardpoints) { [index] = slot with { Gun = request.Gun } };
        var updatedRack = rack with { Guns = guns };
        if (!ValidLoading(updated, slots) || !ValidRack(updatedRack, counts))
            return false;

        hull.Hardpoints = slots;
        SetLoading(hull, updated);
        stock.Clear();
        foreach (var (id, count) in counts)
            stock.Add(id, count);
        SetRack(stock, updatedRack);
        return true;
    }

    private List<StoredHardpoint> CaptureHardpoints(EntityUid shuttle, out List<EntityUid> transferred)
    {
        transferred = [];
        var slots = new List<StoredHardpoint>();
        if (!TryComp<MapGridComponent>(shuttle, out var grid))
            return slots;

        var mounts = new Dictionary<Vector2i, string>();
        var fixedGuns = new HashSet<Vector2i>();
        if (TryComp<ShipRepairDataComponent>(shuttle, out var data))
        {
            var palette = new Dictionary<int, string?>();
            for (var i = 0; i < data.EntityPalette.Count; i++)
            {
                if (!_prototypes.TryIndex(data.EntityPalette[i], out var proto))
                    continue;
                if (proto.HasComp<HardpointComponent>(Factory))
                    palette[i] = proto.ID;
                else if (proto.HasComp<HardpointAnchorableOnlyComponent>(Factory) && !StoredHardpoint.CanStore(proto, Factory))
                    palette[i] = null;
            }

            foreach (var chunk in data.Chunks.Values)
            {
                foreach (var spec in chunk.Entities.Values)
                {
                    if (!palette.TryGetValue(spec.ProtoIndex, out var mount))
                        continue;
                    var tile = _map.LocalToTile(shuttle, grid, new EntityCoordinates(shuttle, spec.LocalPosition));
                    if (mount != null)
                        mounts[tile] = mount;
                    else
                        fixedGuns.Add(tile);
                }
            }
        }
        else
        {
            var children = Transform(shuttle).ChildEnumerator;
            while (children.MoveNext(out var uid))
            {
                if (HasComp<HardpointComponent>(uid) && Transform(uid).Anchored && MetaData(uid).EntityPrototype is { } mount)
                    mounts[_map.LocalToTile(shuttle, grid, Transform(uid).Coordinates)] = mount.ID;
            }
        }

        foreach (var (tile, mount) in mounts)
        {
            if (fixedGuns.Contains(tile))
                continue;

            string? gunId = null;
            if (MountedGun(shuttle, grid, tile) is { } gun)
            {
                if (MetaData(gun).EntityPrototype is not { } proto || !StoredHardpoint.CanStore(proto, Factory))
                    continue;
                gunId = proto.ID;
                transferred.Add(gun);
            }
            slots.Add(new StoredHardpoint { X = tile.X, Y = tile.Y, Mount = mount, Gun = gunId });
        }
        slots.Sort((a, b) => a.Y == b.Y ? a.X.CompareTo(b.X) : b.Y.CompareTo(a.Y));
        return slots;
    }

    private EntityUid? MountedGun(EntityUid shuttle, MapGridComponent grid, Vector2i tile)
    {
        foreach (var uid in _map.GetAnchoredEntities(shuttle, grid, tile))
        {
            if (HasComp<HardpointAnchorableOnlyComponent>(uid) && !TerminatingOrDeleted(uid) && !EntityManager.IsQueuedForDeletion(uid))
                return uid;
        }
        return null;
    }

    private bool ApplyHardpoints(EntityUid shuttle, StoredHullRecord hull)
    {
        var grid = Comp<MapGridComponent>(shuttle);
        var changed = false;
        var visited = new HashSet<Vector2i>();
        foreach (var slot in hull.Hardpoints)
        {
            var tile = new Vector2i(slot.X, slot.Y);
            if (!visited.Add(tile))
                return false;

            EntityUid? mount = null;
            foreach (var uid in _map.GetAnchoredEntities(shuttle, grid, tile))
            {
                if (HasComp<HardpointComponent>(uid))
                {
                    mount = uid;
                    break;
                }
            }

            if (mount == null)
            {
                if (slot.Gun != null)
                    return false;
                continue;
            }

            if (MountedGun(shuttle, grid, tile) is { } old)
            {
                if (MetaData(old).EntityPrototype is not { } original)
                    return false;
                if (original.ID == slot.Gun)
                    continue;
                if (!StoredHardpoint.CanStore(original, Factory))
                {
                    if (slot.Gun != null)
                        return false;
                    continue;
                }
                _transform.Unanchor(old);
                Del(old);
                changed = true;
            }

            if (slot.Gun == null)
                continue;
            if (!_prototypes.TryIndex<EntityPrototype>(slot.Gun, out var gun) ||
                !StoredHardpoint.Fits(Comp<HardpointComponent>(mount.Value), gun, Factory))
                return false;

            var transform = Transform(mount.Value);
            var replacement = SpawnAttachedTo(gun.ID, transform.Coordinates, rotation: transform.LocalRotation);
            if (!Transform(replacement).Anchored || Comp<HardpointAnchorableOnlyComponent>(replacement).anchoredTo != mount)
                return false;
            changed = true;
        }

        if (changed && TryComp<FireControlGridComponent>(shuttle, out var fireControl))
            _fireControl.RefreshControllables(shuttle, fireControl);
        return true;
    }
}
