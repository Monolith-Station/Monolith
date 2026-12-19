using System.Linq;
using Content.Server._Mono.FireControl;
using Content.Shared._Crescent.Hardpoints;
using Content.Shared._Mono.Company;
using Content.Shared._Mono.Sector.Components;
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

    private static (Dictionary<string, int>? Company, Dictionary<string, int>? Personal) GunStocks(
        DrydockComponent dock, StrategicOutpostComponent outpost, string ckey, ProtoId<CompanyPrototype>? company)
    {
        var owner = company != null && company == outpost.Owner;
        var shared = owner || IsAuthorizedCompany(dock, outpost, company) ? dock.CompanyGuns : null;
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
        if (!TryComp<ShipRepairableComponent>(gun, out var repairable) ||
            repairable.SnapshotGrid is not { } grid || grid == depositingHull ||
            !TryComp<ShipRepairDataComponent>(grid, out var data))
            return;

        var net = GetNetEntity(gun);
        foreach (var chunk in data.Chunks.Values)
        {
            foreach (var (id, spec) in chunk.Entities)
            {
                if (spec.OriginalEntity != net)
                    continue;

                chunk.Entities.Remove(id);
                Dirty(grid, data);
                return;
            }
        }
    }

    private void OnRefit(Entity<DrydockTerminalComponent> ent, ref DrydockRefitMessage args)
    {
        if (!TryResolveDrydock(ent.Owner, out var grid, out var dock) ||
            !CanUseDrydock(grid, dock, args.Actor, out var outpost, out var ckey, out var company, out _))
            return;

        var id = args.HullId;
        var hull = dock.StoredHulls.Find(h => h.Id == id);
        var stocks = GunStocks(dock, outpost, ckey, company);
        if (hull == null || !CanAccessHull(hull, ckey, company, outpost, dock) ||
            (hull.Personal ? stocks.Personal : stocks.Company) is not { } stock)
        {
            _popup.PopupEntity(Loc.GetString("drydock-not-your-hull"), ent.Owner, args.Actor);
            return;
        }

        if (args.Slot is { } index)
        {
            var limit = hull.Personal ? dock.MaxPersonalGuns : dock.MaxCompanyGuns;
            if (TryRefit(hull, stock, limit, index, args.PreviousGun, args.Gun))
                PlayConfirmSound(args.Actor, ent.Owner, ent.Comp);
            else
            {
                _popup.PopupEntity(Loc.GetString("drydock-refit-failed"), ent.Owner, args.Actor);
                PlayDenySound(args.Actor, ent.Owner, ent.Comp);
            }
        }

        _ui.ServerSendUiMessage(ent.Owner, DrydockUiKey.Key, new DrydockLoadoutMessage
        {
            HullId = id,
            Hardpoints = new(hull.Hardpoints),
            Stock = new(stock),
        }, args.Actor);
    }

    private bool TryRefit(StoredHullRecord hull, Dictionary<string, int> stock, int limit, int index, string? previous, string? gun)
    {
        if ((uint) index >= hull.Hardpoints.Count)
            return false;

        var slot = hull.Hardpoints[index];
        if (slot.Gun != previous || previous == gun)
            return false;

        if (gun != null)
        {
            if (!stock.ContainsKey(gun) || !_prototypes.TryIndex<EntityPrototype>(gun, out var weapon) ||
                !_prototypes.TryIndex<EntityPrototype>(slot.Mount, out var mount) ||
                !mount.TryComp<HardpointComponent>(out var hardpoint, Factory) ||
                !StoredHardpoint.Fits(hardpoint, weapon, Factory) || !TakeGun(stock, gun))
                return false;
        }
        else if (stock.Values.Sum() >= limit)
            return false;

        if (previous != null)
            stock[previous] = stock.GetValueOrDefault(previous) + 1;
        hull.Hardpoints[index] = slot with { Gun = gun };
        return true;
    }

    private List<StoredHardpoint> CaptureHardpoints(EntityUid shuttle)
    {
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
                ReleaseGunSnapshot(gun, shuttle);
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
        foreach (var slot in hull.Hardpoints)
        {
            var tile = new Vector2i(slot.X, slot.Y);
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

            var old = MountedGun(shuttle, grid, tile);
            if (old != null && MetaData(old.Value).EntityPrototype is { } original)
            {
                if (original.ID == slot.Gun)
                    continue;
                if (!StoredHardpoint.CanStore(original, Factory))
                {
                    if (slot.Gun != null)
                        return false;
                    continue;
                }
                _transform.Unanchor(old.Value);
                Del(old.Value);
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
