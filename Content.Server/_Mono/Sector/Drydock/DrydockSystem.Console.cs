using System.Linq;
using Content.Shared._Mono.Company;
using Content.Shared._Mono.Sector.Components;
using Content.Shared._Mono.Sector.Datums;
using Content.Shared._Mono.Sector.Drydock;
using Content.Shared._NF.Shipyard.Components;
using Content.Shared._NF.Shipyard.Prototypes;
using Robust.Shared.Prototypes;

namespace Content.Server._Mono.Sector.Drydock;

public sealed partial class DrydockSystem
{
    private void OnOpened(Entity<DrydockTerminalComponent> ent, ref BoundUIOpenedEvent args)
    {
        UpdateUi(ent.Owner, args.Actor);
    }

    private void OnDeposit(Entity<DrydockTerminalComponent> ent, ref DrydockDepositMessage args)
    {
        if (!TryResolveDrydock(ent.Owner, out var drydockUid, out var drydock))
            return;

        if (!TryGetSlotDeed(ent.Comp, out var deedUid, out var deed)
            || deed.ShuttleUid is not { Valid: true } shuttle)
        {
            _popup.PopupEntity(Loc.GetString("drydock-no-deed"), ent.Owner, args.Actor);
            PlayDenySound(args.Actor, ent.Owner, ent.Comp);
            return;
        }

        if (!TryDepositHull(drydockUid, drydock, shuttle, args.Actor, args.Personal, out var reason))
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

        if (!CanUseDrydock(drydockUid, drydock, args.Actor, out var outpost, out var ckey, out var company, out var reason))
        {
            _popup.PopupEntity(Loc.GetString(reason), ent.Owner, args.Actor);
            return;
        }

        var name = args.Name.Trim();
        if (name.Length is < 1 or > ShuttleDeedComponent.MaxNameLength)
        {
            _popup.PopupEntity(Loc.GetString("drydock-bad-name"), ent.Owner, args.Actor);
            return;
        }

        var hullId = args.HullId; // can't use args in lambda
        var hull = drydock.StoredHulls.Find(h => h.Id == hullId);
        if (hull == null)
            return;

        if (!CanAccessHull(hull, ckey, company, outpost, drydock))
        {
            _popup.PopupEntity(Loc.GetString("drydock-not-your-hull"), ent.Owner, args.Actor);
            return;
        }

        hull.CustomName = name;
        Dirty(drydockUid, drydock);
        UpdateUi(ent.Owner, args.Actor);
    }

    private void OnExpedite(Entity<DrydockTerminalComponent> ent, ref DrydockExpediteMessage args)
    {
        if (!TryResolveDrydock(ent.Owner, out var drydockUid, out var drydock))
            return;

        if (!CanUseDrydock(drydockUid, drydock, args.Actor, out var outpost, out var ckey, out var company, out var reason))
        {
            _popup.PopupEntity(Loc.GetString(reason), ent.Owner, args.Actor);
            return;
        }

        var hullId = args.HullId; // can't use args in lambda
        var hull = drydock.StoredHulls.Find(h => h.Id == hullId);
        if (hull == null || hull.RepairProgress >= 1f)
            return;

        if (hull.Personal)
        {
            _popup.PopupEntity(Loc.GetString("drydock-personal-no-expedite"), ent.Owner, args.Actor);
            return;
        }

        if (!CanAccessHull(hull, ckey, company, outpost, drydock))
        {
            _popup.PopupEntity(Loc.GetString("drydock-not-your-hull"), ent.Owner, args.Actor);
            return;
        }

        var oldFull = EffectivePartsCostFull(drydock, hull);
        hull.Expedite = args.Enabled;
        var newFull = EffectivePartsCostFull(drydock, hull);
        if (oldFull > 0 && newFull != oldFull)
        {
            var ratio = hull.PartsSpent / oldFull;
            hull.PartsSpent = ratio * newFull;
        }
        Dirty(drydockUid, drydock);
        UpdateUi(ent.Owner, args.Actor);
    }

    private static int EffectivePartsCostFull(DrydockComponent drydock, StoredHullRecord hull)
    {
        var full = Math.Max(0, hull.PartsCostFull);
        if (!hull.Expedite)
            return full;

        return (int)Math.Ceiling(full * drydock.ExpeditePartsMultiplier);
    }

    private static int PartsRemaining(DrydockComponent drydock, StoredHullRecord hull)
    {
        var full = EffectivePartsCostFull(drydock, hull);
        var spent = Math.Clamp(hull.PartsSpent, 0f, full);
        return Math.Max(0, (int)Math.Ceiling(full - spent));
    }

    private void UpdateUi(EntityUid terminal, EntityUid? actor = null)
    {
        if (!TryResolveDrydock(terminal, out var drydockUid, out var drydock))
            return;

        if (!TryComp(Transform(drydockUid).GridUid ?? drydockUid, out StrategicOutpostComponent? outpost))
            return;

        string? ckey = null;
        ProtoId<CompanyPrototype>? company = null;
        var canUse = false;
        var accessHint = string.Empty;

        if (actor != null)
        {
            canUse = CanUseDrydock(drydockUid, drydock, actor.Value, out _, out ckey, out company, out var reason);
            if (!canUse && reason != null)
                accessHint = Loc.GetString(reason);
        }

        var isOwner = canUse
                      && outpost.Owner is { } owner
                      && company is { } c
                      && owner.Id == c.Id;
        var isAuth = canUse && IsAuthorizedCompany(drydock, outpost, company);

        var companyCount = CountCompanyHulls(drydock);
        var personalCount = CountPersonalHulls(drydock, ckey);

        var canPersonalAccess = canUse
                                && drydock.AllowPersonalStorage
                                && ckey != null
                                && (!drydock.PersonalRequireMatchingCompany
                                    || (outpost.Owner is { } req && company is { } pc && pc.Id == req.Id));

        string? heldName = null;
        var canCompanyDeposit = false;
        var canPersonalDeposit = false;

        if (TryComp(terminal, out DrydockTerminalComponent? term)
            && TryGetSlotDeed(term, out _, out var deed)
            && deed.ShuttleUid is { Valid: true })
        {
            heldName = string.IsNullOrWhiteSpace(deed.ShuttleName)
                ? Loc.GetString("drydock-unnamed")
                : deed.ShuttleName;

            if (canUse)
            {
                if ((isOwner || isAuth) && companyCount < drydock.MaxStoredHulls)
                    canCompanyDeposit = true;

                if (canPersonalAccess && personalCount < drydock.MaxPersonalHulls)
                    canPersonalDeposit = true;
            }
        }

        var hulls = new List<DrydockHullEntry>();
        foreach (var record in drydock.StoredHulls.Where(record => actor == null || CanAccessHull(record, ckey, company, outpost, drydock)))
        {
            _prototypes.TryIndex(record.Vessel, out var vessel);
            var size = vessel?.Category ?? VesselSize.Small;
            drydock.LaunchFuelCostBySize.TryGetValue(size, out var fuelCost);
            drydock.LaunchMunitionsCostBySize.TryGetValue(size, out var munitionsCost);

            var partsRemaining = PartsRemaining(drydock, record);

            var launchCash = 0;
            if (record.Personal)
                launchCash = ComputePersonalLaunchCash(drydock, outpost, record, fuelCost, munitionsCost);

            var canManage = canUse && CanAccessHull(record, ckey, company, outpost, drydock);
            var canLaunch = canManage
                            && (record.RepairProgress >= 1f || drydock.AllowPartialLaunch);
            if (!record.Personal)
            {
                canLaunch = canLaunch
                            && outpost.Pools.GetValueOrDefault(StrategicResource.Fuel, 0) >= fuelCost
                            && outpost.Pools.GetValueOrDefault(StrategicResource.Munitions, 0) >= munitionsCost;
            }

            string status;
            if (record.RepairProgress >= 1f)
                status = Loc.GetString("drydock-status-ready");
            else if (drydock.AllowPartialLaunch)
                status = Loc.GetString("drydock-status-repairing-partial", ("percent", (int)(record.RepairProgress * 100)));
            else
                status = Loc.GetString("drydock-status-repairing", ("percent", (int)(record.RepairProgress * 100)));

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
                Expedite = record.Expedite && !record.Personal,
                Personal = record.Personal,
                CanLaunch = canLaunch,
                CanManage = canManage,
                LaunchFuelCost = fuelCost,
                LaunchMunitionsCost = munitionsCost,
                PartsRemaining = partsRemaining,
                LaunchCashCost = launchCash,
                Status = status,
            });
        }

        var grid = Transform(drydockUid).GridUid ?? drydockUid;
        var hasDeed = term is { TargetIdSlot.ContainerSlot.ContainedEntity: not null };
        string? ownerName = null;
        if (outpost.Owner is { } ownId && _prototypes.TryIndex(ownId, out var companyProto))
            ownerName = companyProto.Name;

        _ui.SetUiState(terminal,
            DrydockUiKey.Key,
            new DrydockBoundUserInterfaceState
            {
                OutpostName = MetaData(grid).EntityName,
                OwnerName = ownerName,
                Owner = outpost.Owner,
                IsOwner = isOwner,
                CanUse = canUse,
                StoredCount = companyCount,
                MaxStored = drydock.MaxStoredHulls,
                AllowPersonal = drydock.AllowPersonalStorage,
                PersonalCount = personalCount,
                MaxPersonal = drydock.MaxPersonalHulls,
                CanCompanyDeposit = canCompanyDeposit,
                CanPersonalDeposit = canPersonalDeposit,
                CanDeposit = canCompanyDeposit || canPersonalDeposit,
                Pools = new Dictionary<StrategicResource, int>(outpost.Pools),
                HeldDeedName = heldName,
                Hulls = hulls,
                IsTargetIdPresent = hasDeed,
                AccessHint = accessHint,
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

    private void PlayDenySound(EntityUid playerUid, EntityUid consoleUid, DrydockTerminalComponent component)
    {
        _audio.PlayEntity(component.ErrorSound, playerUid, consoleUid);
    }

    private void PlayConfirmSound(EntityUid playerUid, EntityUid consoleUid, DrydockTerminalComponent component)
    {
        _audio.PlayEntity(component.ConfirmSound, playerUid, consoleUid);
    }
}
