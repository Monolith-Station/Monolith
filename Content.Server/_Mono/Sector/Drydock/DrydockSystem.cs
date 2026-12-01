using System.Diagnostics.CodeAnalysis;
using System.Numerics;
using Content.Server._NF.Shipyard.Components;
using Content.Server._NF.Shipyard.Systems;
using Content.Server.Popups;
using Content.Server.Shuttles.Components;
using Content.Server.Shuttles.Systems;
using Content.Server.Station.Systems;
using Content.Shared._Mono.Company;
using Content.Shared._Mono.Sector;
using Content.Shared._Mono.Sector.Drydock;
using Content.Shared._Mono.Ships.Components;
using Content.Shared._NF.Shipyard.Components;
using Content.Shared._NF.Shipyard.Prototypes;
using Content.Shared.Access.Components;
using Content.Shared.Containers.ItemSlots;
using Robust.Server.GameObjects;
using Robust.Shared.Audio.Systems;
using Robust.Shared.Containers;
using Robust.Shared.Map;
using Robust.Shared.Prototypes;
using Robust.Shared.Timing;

namespace Content.Server._Mono.Sector.Drydock;

public sealed partial class DrydockSystem : EntitySystem
{
    [Dependency] private IPrototypeManager _prototypes = default!;
    [Dependency] private ShipyardSystem _shipyard = default!;
    [Dependency] private ShuttleSystem _shuttle = default!;
    [Dependency] private MetaDataSystem _meta = default!;
    [Dependency] private SharedTransformSystem _xform = default!;
    [Dependency] private UserInterfaceSystem _ui = default!;
    [Dependency] private PopupSystem _popup = default!;
    [Dependency] private StationSystem _station = default!;
    [Dependency] private IGameTiming _timing = default!;
    [Dependency] private DockingSystem _docking = default!;
    [Dependency] private MapSystem _map = default!;
    [Dependency] private ItemSlotsSystem _slots = default!;
    [Dependency] private SharedAudioSystem _audio = default!;

    private TimeSpan _nextUiRefresh;
    private float _parkIndex;

    public override void Initialize()
    {
        base.Initialize();

        SubscribeLocalEvent<DrydockTerminalComponent, ComponentInit>(OnTerminalInit);
        SubscribeLocalEvent<DrydockTerminalComponent, ComponentRemove>(OnTerminalRemove);

        Subs.BuiEvents<DrydockTerminalComponent>(DrydockUiKey.Key,
            subs =>
        {
            subs.Event<BoundUIOpenedEvent>(OnOpened);
            subs.Event<DrydockDepositMessage>(OnDeposit);
            subs.Event<DrydockLaunchMessage>(OnLaunch);
            subs.Event<DrydockRenameMessage>(OnRename);
        });
    }

    private void OnTerminalInit(EntityUid uid, DrydockTerminalComponent component, ComponentInit args)
    {
        _slots.AddItemSlot(uid, DrydockTerminalComponent.TargetIdSlotId, component.TargetIdSlot);
    }

    private void OnTerminalRemove(EntityUid uid, DrydockTerminalComponent component, ComponentRemove args)
    {
        _slots.RemoveItemSlot(uid, component.TargetIdSlot);
    }

    public override void Update(float frameTime)
    {
        base.Update(frameTime);

        var query = EntityQueryEnumerator<DrydockComponent, StrategicOutpostComponent>();
        while (query.MoveNext(out var uid, out var drydock, out var outpost))
        {
            TickRepairs(uid, drydock, outpost, frameTime);
        }

        if (_timing.CurTime < _nextUiRefresh)
            return;

        _nextUiRefresh = _timing.CurTime + TimeSpan.FromSeconds(0.5);
        RefreshOpenUis();
    }

    private void OnOpened(Entity<DrydockTerminalComponent> ent, ref BoundUIOpenedEvent args)
    {
        UpdateUi(ent.Owner, args.Actor);
    }

    private void OnDeposit(Entity<DrydockTerminalComponent> ent, ref DrydockDepositMessage args)
    {
        if (!TryResolveDrydock(ent.Owner, out var drydockUid, out var drydock))
            return;

        if (!TryGetSlotDeed(ent.Owner, ent.Comp, out var deedUid, out var deed)
            || deed.ShuttleUid is not { Valid: true } shuttle)
        {
            _popup.PopupEntity(Loc.GetString("drydock-no-deed"), ent.Owner, args.Actor);
            PlayDenySound(args.Actor, ent.Owner, ent.Comp);
            return;
        }

        if (!TryDepositHull(drydockUid, drydock, shuttle, args.Actor, out var reason))
        {
            _popup.PopupEntity(Loc.GetString(reason), ent.Owner, args.Actor);
            PlayDenySound(args.Actor, ent.Owner, ent.Comp);
            return;
        }

        ClearDeedAfterDeposit(deedUid);
        _popup.PopupEntity(Loc.GetString("drydock-deposited"), ent.Owner, args.Actor);
        UpdateUi(ent.Owner, args.Actor);
        PlayConfirmSound(args.Actor, ent.Owner, ent.Comp);
    }

    private void OnLaunch(Entity<DrydockTerminalComponent> ent, ref DrydockLaunchMessage args)
    {
        if (!TryResolveDrydock(ent.Owner, out var drydockUid, out var drydock))
            return;

        var station = _station.GetOwningStation(ent.Owner);
        if (station == null)
        {
            _popup.PopupEntity(Loc.GetString("drydock-no-station"), ent.Owner, args.Actor);
            PlayDenySound(args.Actor, ent.Owner, ent.Comp);
            return;
        }

        if (!TryLaunchHull(drydockUid, drydock, args.HullId, args.Actor, station.Value, out var reason, out _))
        {
            _popup.PopupEntity(Loc.GetString(reason), ent.Owner, args.Actor);
            PlayDenySound(args.Actor, ent.Owner, ent.Comp);
            return;
        }

        _popup.PopupEntity(Loc.GetString("drydock-launched"), ent.Owner, args.Actor);
        UpdateUi(ent.Owner, args.Actor);
        PlayConfirmSound(args.Actor, ent.Owner, ent.Comp);
    }

    private void OnRename(Entity<DrydockTerminalComponent> ent, ref DrydockRenameMessage args)
    {
        if (!TryResolveDrydock(ent.Owner, out var drydockUid, out var drydock))
            return;

        if (!TryGetOwnedOutpost(drydockUid, args.Actor, out _, out _))
        {
            _popup.PopupEntity(Loc.GetString("drydock-not-owner"), ent.Owner, args.Actor);
            return;
        }

        var name = args.Name.Trim();
        if (name.Length is < 1 or > ShuttleDeedComponent.MaxNameLength)
        {
            _popup.PopupEntity(Loc.GetString("drydock-bad-name"), ent.Owner, args.Actor);
            return;
        }

        var id = args.HullId;
        var hull = drydock.StoredHulls.Find(h => h.Id == id);
        if (hull == null)
            return;

        hull.CustomName = name;
        Dirty(drydockUid, drydock);
        UpdateUi(ent.Owner, args.Actor);
    }

    private void UpdateUi(EntityUid terminal, EntityUid? actor = null)
    {
        if (!TryResolveDrydock(terminal, out var drydockUid, out var drydock))
            return;

        if (!TryComp(Transform(drydockUid).GridUid ?? drydockUid, out StrategicOutpostComponent? outpost))
            return;

        var isOwner = false;
        if (actor != null && TryGetActorCompany(actor.Value, out var company))
            isOwner = outpost.Owner is { } owner && owner.Id == company.Id;

        string? heldName = null;
        var canDeposit = false;
        if (TryComp(terminal, out DrydockTerminalComponent? term)
            && TryGetSlotDeed(terminal, term, out _, out var deed)
            && deed.ShuttleUid is { Valid: true })
        {
            heldName = string.IsNullOrWhiteSpace(deed.ShuttleName)
                ? Loc.GetString("drydock-unnamed")
                : deed.ShuttleName;
            canDeposit = isOwner && drydock.StoredHulls.Count < drydock.MaxStoredHulls;
        }

        var hulls = new List<DrydockHullEntry>(drydock.StoredHulls.Count);
        foreach (var record in drydock.StoredHulls)
        {
            _prototypes.TryIndex(record.Vessel, out var vessel);
            var size = vessel?.Category ?? VesselSize.Small;
            drydock.LaunchFuelCostBySize.TryGetValue(size, out var fuelCost);
            drydock.LaunchMunitionsCostBySize.TryGetValue(size, out var munitionsCost);

            var partsRemaining = 0;
            if (record.RepairProgress < 1f)
                partsRemaining = (int)Math.Ceiling(drydock.PartsCostPerFullRepair * (1f - record.RepairProgress));

            var canLaunch = isOwner
                            && (!record.StoredFromPreviousRound || record.RepairProgress >= 1f)
                            && outpost.Pools.GetValueOrDefault(StrategicResource.Fuel, 0) >= fuelCost
                            && outpost.Pools.GetValueOrDefault(StrategicResource.Munitions, 0) >= munitionsCost;

            var status = record is { StoredFromPreviousRound: true, RepairProgress: < 1f }
                ? Loc.GetString("drydock-status-repairing", ("percent", (int)(record.RepairProgress * 100)))
                : Loc.GetString("drydock-status-ready");

            hulls.Add(new DrydockHullEntry
            {
                Id = record.Id,
                Name = string.IsNullOrWhiteSpace(record.CustomName)
                    ? (vessel?.Name ?? record.Vessel.Id)
                    : record.CustomName,
                VesselId = record.Vessel.Id,
                VesselName = vessel?.Name ?? record.Vessel.Id,
                Size = size,
                Durability = record.Durability,
                RepairProgress = record.RepairProgress,
                StoredFromPreviousRound = record.StoredFromPreviousRound,
                CanLaunch = canLaunch,
                LaunchFuelCost = fuelCost,
                LaunchMunitionsCost = munitionsCost,
                PartsRemaining = partsRemaining,
                Status = status,
            });
        }

        var grid = Transform(drydockUid).GridUid ?? drydockUid;
        var hasDeed = term is { TargetIdSlot.ContainerSlot.ContainedEntity: not null };
        _ui.SetUiState(terminal,
            DrydockUiKey.Key,
            new DrydockBoundUserInterfaceState
            {
                OutpostName = MetaData(grid).EntityName,
                Owner = outpost.Owner,
                IsOwner = isOwner,
                StoredCount = drydock.StoredHulls.Count,
                MaxStored = drydock.MaxStoredHulls,
                Pools = new Dictionary<StrategicResource, int>(outpost.Pools),
                HeldDeedName = heldName,
                CanDeposit = canDeposit,
                Hulls = hulls,
                IsTargetIdPresent = hasDeed,
            });
    }

    private void RefreshOpenUis()
    {
        var query = EntityQueryEnumerator<DrydockTerminalComponent, UserInterfaceComponent>();
        while (query.MoveNext(out var uid, out _, out var ui))
        {
            if (!_ui.IsUiOpen((uid, ui), DrydockUiKey.Key))
                continue;

            foreach (var actor in _ui.GetActors((uid, ui), DrydockUiKey.Key))
            {
                UpdateUi(uid, actor);
            }
        }
    }

    private bool TryResolveDrydock(EntityUid terminal, out EntityUid drydockUid, [NotNullWhen(true)] out DrydockComponent? drydock)
    {
        drydockUid = default;
        drydock = null;

        var grid = Transform(terminal).GridUid;
        if (grid == null)
            return false;

        if (!TryComp(grid.Value, out DrydockComponent? comp))
            return false;

        drydockUid = grid.Value;
        drydock = comp;
        return true;
    }

    public bool TryDepositHull(
        EntityUid drydockUid,
        DrydockComponent drydock,
        EntityUid shuttleUid,
        EntityUid actor,
        [NotNullWhen(false)] out string? reason)
    {
        reason = null;

        if (!TryGetOwnedOutpost(drydockUid, actor, out _, out _))
        {
            reason = "drydock-not-owner";
            return false;
        }

        if (drydock.StoredHulls.Count >= drydock.MaxStoredHulls)
        {
            reason = "drydock-full";
            return false;
        }

        if (!TryComp<VesselComponent>(shuttleUid, out var vesselComp))
        {
            reason = "drydock-no-vessel";
            return false;
        }

        if (!_prototypes.TryIndex(vesselComp.VesselId, out var _))
        {
            reason = "drydock-invalid-vessel";
            return false;
        }

        if (!HasComp<ShuttleComponent>(shuttleUid))
        {
            reason = "drydock-not-shuttle";
            return false;
        }

        var outpostGrid = Transform(drydockUid).GridUid ?? drydockUid;
        if (!IsDockedToGrid(shuttleUid, outpostGrid))
        {
            reason = "drydock-not-docked";
            return false;
        }

        var durability = EstimateDurability(shuttleUid);
        var name = MetaData(shuttleUid).EntityName;

        if (!TryParkShuttle(shuttleUid))
        {
            reason = "drydock-park-failed";
            return false;
        }

        drydock.StoredHulls.Add(new StoredHullRecord
        {
            Vessel = vesselComp.VesselId,
            CustomName = name,
            Durability = durability,
            RepairProgress = durability >= 1f ? 1f : durability,
            StoredFromPreviousRound = false,
            LiveGridUid = shuttleUid,
        });
        Dirty(drydockUid, drydock);

        if (TryComp<ShuttleDeedComponent>(shuttleUid, out _))
            RemComp<ShuttleDeedComponent>(shuttleUid);

        return true;
    }

    public bool TryLaunchHull(
        EntityUid drydockUid,
        DrydockComponent drydock,
        string hullId,
        EntityUid actor,
        EntityUid dockStation,
        [NotNullWhen(false)] out string? reason,
        [NotNullWhen(true)] out EntityUid? launchedShuttle)
    {
        reason = null;
        launchedShuttle = null;

        if (!TryGetOwnedOutpost(drydockUid, actor, out var outpostUid, out var outpost))
        {
            reason = "drydock-not-owner";
            return false;
        }

        var index = drydock.StoredHulls.FindIndex(h => h.Id == hullId);
        if (index < 0)
        {
            reason = "drydock-hull-missing";
            return false;
        }

        var record = drydock.StoredHulls[index];
        if (record is { StoredFromPreviousRound: true, RepairProgress: < 1f })
        {
            reason = "drydock-needs-repair";
            return false;
        }

        if (!_prototypes.TryIndex(record.Vessel, out var vessel))
        {
            reason = "drydock-invalid-vessel";
            return false;
        }

        if (!TryGetLaunchCost(drydock, vessel.Category, out var fuelCost, out var munitionsCost))
        {
            reason = "drydock-no-launch-cost";
            return false;
        }

        if (!TryDeductResources(outpostUid, outpost, fuelCost, munitionsCost))
        {
            reason = "drydock-insufficient-resources";
            return false;
        }

        EntityUid shuttle;
        var hasLive = record.LiveGridUid is { Valid: true } live
                      && !Deleted(live)
                      && HasComp<ShuttleComponent>(live);
        if (hasLive)
        {
            shuttle = record.LiveGridUid!.Value;
            if (!TryDockToStation(shuttle, dockStation))
            {
                RefundResources(outpostUid, outpost, fuelCost, munitionsCost);
                reason = "drydock-dock-failed";
                return false;
            }
        }
        else
        {
            if (!_shipyard.TryPurchaseShuttle(dockStation, vessel.ShuttlePath, out var spawned))
            {
                RefundResources(outpostUid, outpost, fuelCost, munitionsCost);
                reason = "drydock-spawn-failed";
                return false;
            }

            shuttle = spawned.Value;
            if (!string.IsNullOrWhiteSpace(record.CustomName))
                _meta.SetEntityName(shuttle, record.CustomName);

            var vesselComp = EnsureComp<VesselComponent>(shuttle);
            vesselComp.VesselId = record.Vessel;
            Dirty(shuttle, vesselComp);
        }

        SpawnAndAssignDeed(drydock, shuttle, actor, record.CustomName);
        var removed = drydock.StoredHulls.RemoveAll(h => h.Id == hullId);
        if (removed <= 0)
        {
            reason = "drydock-hull-missing";
            launchedShuttle = null;
            return false;
        }

        Dirty(drydockUid, drydock);
        launchedShuttle = shuttle;
        return true;
    }

    private void TickRepairs(EntityUid drydockUid, DrydockComponent drydock, StrategicOutpostComponent outpost, float frameTime)
    {
        if (drydock.RepairRatePerSecond <= 0f || drydock.StoredHulls.Count == 0)
            return;

        var changed = false;
        foreach (var hull in drydock.StoredHulls)
        {
            if (hull.RepairProgress >= 1f)
                continue;

            var missing = 1f - hull.RepairProgress;
            var step = Math.Min(missing, drydock.RepairRatePerSecond * frameTime);
            if (step <= 0f)
                continue;

            var partsNeeded = drydock.PartsCostPerFullRepair * step;
            var partsAvail = outpost.Pools.GetValueOrDefault(StrategicResource.Parts, 0);
            if (partsNeeded > 0f && partsAvail <= 0)
                continue;

            if (partsNeeded > 0f)
            {
                var spend = Math.Min(partsAvail, (int)Math.Ceiling(partsNeeded));
                outpost.Pools[StrategicResource.Parts] = partsAvail - spend;
            }

            hull.RepairProgress = Math.Clamp(hull.RepairProgress + step, 0f, 1f);
            if (hull.RepairProgress >= 1f)
                hull.Durability = 1f;

            changed = true;
        }

        if (!changed)
            return;

        Dirty(drydockUid, drydock);
        Dirty(drydockUid, outpost);
    }

    private bool TryGetOwnedOutpost(
        EntityUid drydockUid,
        EntityUid actor,
        out EntityUid outpostUid,
        [NotNullWhen(true)] out StrategicOutpostComponent? outpost)
    {
        outpostUid = default;
        outpost = null;

        var grid = Transform(drydockUid).GridUid ?? drydockUid;
        if (!TryComp(grid, out StrategicOutpostComponent? op))
            return false;

        if (!TryGetActorCompany(actor, out var company))
            return false;

        if (op.Owner is not { } owner || owner.Id != company.Id)
            return false;

        outpostUid = grid;
        outpost = op;
        return true;
    }

    private bool TryGetActorCompany(EntityUid actor, out ProtoId<CompanyPrototype> company)
    {
        company = default;
        if (!TryComp(actor, out CompanyComponent? comp))
            return false;

        if (comp.CompanyName.Id is "None" or null or "")
            return false;

        company = comp.CompanyName;
        return true;
    }

    private bool TryGetSlotDeed(
        EntityUid terminal,
        DrydockTerminalComponent terminalComp,
        out EntityUid deedUid,
        [NotNullWhen(true)] out ShuttleDeedComponent? deed)
    {
        deedUid = default;
        deed = null;

        if (terminalComp.TargetIdSlot.ContainerSlot?.ContainedEntity is not { Valid: true } inserted)
            return false;

        if (TryComp(inserted, out ShuttleDeedComponent? onCard) && onCard.ShuttleUid != null)
        {
            deedUid = inserted;
            deed = onCard;
            return true;
        }

        return TryFindDeedInEntity(inserted, out deedUid, out deed);
    }

    private void ClearDeedAfterDeposit(EntityUid deedUid)
    {
        if (TryComp<ShipyardVoucherComponent>(deedUid, out var voucher))
        {
            if (voucher.DestroyOnDeposit)
                QueueDel(deedUid);
            else
                RemComp<ShuttleDeedComponent>(deedUid);
            return;
        }

        if (HasComp<IdCardComponent>(deedUid))
        {
            RemComp<ShuttleDeedComponent>(deedUid);
            return;
        }

        QueueDel(deedUid);
    }

    private bool TryFindDeedInEntity(EntityUid uid, out EntityUid deedUid, [NotNullWhen(true)] out ShuttleDeedComponent? deed)
    {
        deedUid = default;
        deed = null;

        if (!TryComp(uid, out ContainerManagerComponent? manager))
            return false;

        foreach (var container in manager.Containers.Values)
        {
            foreach (var ent in container.ContainedEntities)
            {
                if (!TryComp(ent, out ShuttleDeedComponent? d) || d.ShuttleUid == null)
                    continue;

                deedUid = ent;
                deed = d;
                return true;
            }
        }

        return false;
    }

    private float EstimateDurability(EntityUid shuttleUid)
    {
        return 1f;
    }

    private bool IsDockedToGrid(EntityUid shuttleUid, EntityUid targetGrid)
    {
        var shuttleDocks = _docking.GetDocks(shuttleUid);
        var gridDocks = _docking.GetDocks(targetGrid);

        foreach (var shuttleDock in shuttleDocks)
        {
            foreach (var gridDock in gridDocks)
            {
                if (shuttleDock.Comp.DockedWith == gridDock.Owner)
                    return true;
            }
        }

        return false;
    }

    private bool TryParkShuttle(EntityUid shuttleUid)
    {
        _docking.UndockDocks(shuttleUid);

        _shipyard.SetupShipyardIfNeeded();
        if (_shipyard.ShipyardMap is not { } mapId || !_map.MapExists(mapId))
            return false;

        var mapUid = _map.GetMap(mapId);
        var xform = Transform(shuttleUid);
        if (xform.MapUid == mapUid)
            return true;

        _parkIndex += 64f;
        _xform.SetCoordinates(shuttleUid, new EntityCoordinates(mapUid, new Vector2(500f + _parkIndex, 0f)));
        return Transform(shuttleUid).MapUid == mapUid;
    }

    private bool TryDockToStation(EntityUid shuttleUid, EntityUid station)
    {
        if (!TryComp<ShuttleComponent>(shuttleUid, out var shuttle))
            return false;

        if (!TryComp(station, out Content.Shared.Station.Components.StationDataComponent? data))
            return false;

        var target = _station.GetLargestGrid((station, data));
        if (target == null)
            return false;

        _docking.UndockDocks(shuttleUid);
        return _shuttle.TryFTLDock(shuttleUid, shuttle, target.Value);
    }

    private bool TryGetLaunchCost(DrydockComponent drydock, VesselSize size, out int fuel, out int munitions)
    {
        fuel = 0;
        munitions = 0;
        return drydock.LaunchFuelCostBySize.TryGetValue(size, out fuel)
               && drydock.LaunchMunitionsCostBySize.TryGetValue(size, out munitions);
    }

    private bool TryDeductResources(EntityUid outpostUid, StrategicOutpostComponent outpost, int fuel, int munitions)
    {
        var fuelPool = outpost.Pools.GetValueOrDefault(StrategicResource.Fuel, 0);
        var munitionsPool = outpost.Pools.GetValueOrDefault(StrategicResource.Munitions, 0);
        if (fuelPool < fuel || munitionsPool < munitions)
            return false;

        outpost.Pools[StrategicResource.Fuel] = fuelPool - fuel;
        outpost.Pools[StrategicResource.Munitions] = munitionsPool - munitions;
        Dirty(outpostUid, outpost);
        return true;
    }

    private void RefundResources(EntityUid outpostUid, StrategicOutpostComponent outpost, int fuel, int munitions)
    {
        outpost.Pools[StrategicResource.Fuel] = outpost.Pools.GetValueOrDefault(StrategicResource.Fuel, 0) + fuel;
        outpost.Pools[StrategicResource.Munitions] = outpost.Pools.GetValueOrDefault(StrategicResource.Munitions, 0) + munitions;
        Dirty(outpostUid, outpost);
    }

    private void SpawnAndAssignDeed(DrydockComponent drydock, EntityUid shuttle, EntityUid actor, string shipName)
    {
        var name = string.IsNullOrWhiteSpace(shipName) ? MetaData(shuttle).EntityName : shipName;
        var owner = Name(actor).Trim();

        var deed = Spawn(drydock.DeedPrototype);
        var deedComp = EnsureComp<ShuttleDeedComponent>(deed);
        _shipyard.AssignShuttleDeedProperties(deedComp, shuttle, name, owner, purchasedWithVoucher: false);

        var shuttleDeed = EnsureComp<ShuttleDeedComponent>(shuttle);
        _shipyard.AssignShuttleDeedProperties(shuttleDeed, shuttle, name, owner, purchasedWithVoucher: false);

        _xform.SetCoordinates(deed, Transform(actor).Coordinates);
    }

    private void PlayDenySound(EntityUid playerUid, EntityUid consoleUid, DrydockTerminalComponent component)
    {
        _audio.PlayEntity(component.ErrorSound, playerUid, consoleUid);
    }

    private void PlayConfirmSound(EntityUid playerUid, EntityUid consoleUid, DrydockTerminalComponent component)
    {
        _audio.PlayEntity(component.ConfirmSound, playerUid, consoleUid);
    }
}
