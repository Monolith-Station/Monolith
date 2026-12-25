using Content.Shared._Mono.Sector.Components;
using Content.Shared._Mono.Sector.Datums;
using Content.Shared._Mono.Sector.Drydock;
using Content.Shared._NF.Shipyard.Components;
using Content.Shared._NF.Shipyard.Prototypes;

namespace Content.Server._Mono.Sector.Drydock;

public sealed partial class DrydockSystem
{
    private void OnOpened(Entity<DrydockTerminalComponent> ent, ref BoundUIOpenedEvent args)
    {
        UpdateUi(ent.Owner, args.Actor);
    }

    private void OnDeposit(Entity<DrydockTerminalComponent> ent, ref DrydockDepositMessage args)
    {
        if (!_ui.IsUiOpen(ent.Owner, DrydockUiKey.Key, args.Actor) || !TryResolveDrydock(ent.Owner, out var drydockUid, out var drydock))
            return;

        if (!TryGetSlotDeed(ent.Comp, out var deedUid, out var deed)
            || deed.ShuttleUid is not { Valid: true } shuttle)
        {
            _popup.PopupEntity(Loc.GetString("drydock-no-deed"), ent.Owner, args.Actor);
            PlayDenySound(args.Actor, ent.Owner, ent.Comp);
            return;
        }

        if (TerminatingOrDeleted(shuttle) || EntityManager.IsQueuedForDeletion(shuttle) || EntityManager.IsQueuedForDeletion(deedUid)
            || args.Target != new DrydockDepositTarget(GetNetEntity(deedUid), GetNetEntity(shuttle)))
        {
            _popup.PopupEntity(Loc.GetString("drydock-deed-changed"), ent.Owner, args.Actor);
            PlayDenySound(args.Actor, ent.Owner, ent.Comp);
            UpdateUi(ent.Owner, args.Actor);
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
        if (!_ui.IsUiOpen(ent.Owner, DrydockUiKey.Key, args.Actor) || !TryResolveDrydock(ent.Owner, out var drydockUid, out var drydock))
            return;

        var station = _station.GetOwningStation(ent.Owner);
        if (station == null)
        {
            _popup.PopupEntity(Loc.GetString("drydock-no-station"), ent.Owner, args.Actor);
            PlayDenySound(args.Actor, ent.Owner, ent.Comp);
            return;
        }

        if (!_busyDocks.Add(drydockUid))
            return;
        try
        {
            if (!TryLaunchHull(drydockUid, drydock, args.HullId, args.Actor, station.Value, args.QuotedCash, args.Revision, out var reason, out _))
            {
                _popup.PopupEntity(Loc.GetString(reason), ent.Owner, args.Actor);
                PlayDenySound(args.Actor, ent.Owner, ent.Comp);
                return;
            }
        }
        finally
        {
            _busyDocks.Remove(drydockUid);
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

        if (hull.CustomName != name)
            InvalidateLegacyHull(hull);
        hull.CustomName = name;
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
        if (hull.Expedite != args.Enabled)
            InvalidateLegacyHull(hull);
        hull.Expedite = args.Enabled;
        var newFull = EffectivePartsCostFull(drydock, hull);
        if (oldFull > 0 && newFull != oldFull)
        {
            var credit = Math.Max(0f, hull.PartsSpent - hull.RepairProgress * oldFull);
            hull.PartsSpent = hull.RepairProgress * newFull + credit;
        }
        UpdateUi(ent.Owner, args.Actor);
    }

    private static int EffectivePartsCostFull(DrydockComponent drydock, StoredHullRecord hull)
    {
        var full = Math.Max(0, hull.PartsCostFull);
        if (!hull.Expedite)
            return full;

        return (int)Math.Ceiling(full * drydock.ExpeditePartsMultiplier);
    }

    internal static float NormalPartsCredit(DrydockComponent drydock, StoredHullRecord hull)
    {
        if (!hull.Expedite)
            return hull.PartsSpent;

        var credit = Math.Max(0f, hull.PartsSpent - hull.RepairProgress * EffectivePartsCostFull(drydock, hull));
        return hull.RepairProgress * hull.PartsCostFull + credit;
    }

    private static int PartsRemaining(DrydockComponent drydock, StoredHullRecord hull)
    {
        if (hull.RepairProgress >= 1f)
            return 0;

        var full = EffectivePartsCostFull(drydock, hull);
        var spent = Math.Clamp(hull.PartsSpent, 0f, full);
        return Math.Max(0, (int)Math.Ceiling(full - spent));
    }

    private void UpdateUi(EntityUid terminal, EntityUid actor)
    {
        _legacyViews.Remove(terminal, out var previous);
        if (!TryResolveDrydock(terminal, out var drydockUid, out var drydock))
        {
            ClearLegacyUi(terminal, previous);
            return;
        }

        var canUse = CanUseDrydock(drydockUid, drydock, actor, out var outpost, out var ckey, out var company, out var reason);
        if (outpost == null || !TryComp(terminal, out DrydockTerminalComponent? term))
        {
            ClearLegacyUi(terminal, previous);
            return;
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

        DrydockDepositTarget? target = null;
        string? heldName = null;
        var canCompanyDeposit = false;
        var canPersonalDeposit = false;

        if (TryGetSlotDeed(term, out var deedUid, out var deed)
            && deed.ShuttleUid is { Valid: true } shuttle && !TerminatingOrDeleted(shuttle)
            && !EntityManager.IsQueuedForDeletion(shuttle) && !EntityManager.IsQueuedForDeletion(deedUid))
        {
            target = new DrydockDepositTarget(GetNetEntity(deedUid), GetNetEntity(shuttle));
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

        var canOperate = canUse && drydock.StoredHulls.Count > 0 && CanOperateStock(terminal, actor, drydockUid);
        LegacyAccess? access = null;
        LegacyView? legacyView = null;
        var companyStock = (isOwner || isAuth) && CompanyStockAvailable(outpost);
        var hulls = new List<DrydockHullEntry>();
        var showBreachCost = false;
        foreach (var record in drydock.StoredHulls)
        {
            if (!canUse || !CanViewHull(record, ckey, company, outpost, drydock))
                continue;

            var actions = SecurityActions(record, outpost, company, term);
            showBreachCost |= actions == DrydockSecurityAction.Break;
            _prototypes.TryIndex(record.Vessel, out var vessel);
            var size = vessel?.Category ?? VesselSize.Small;
            var load = GetLoading(record);
            var legacy = IsLegacyHull(record, load);
            if (legacy && canOperate && ckey != null && !_busyDocks.Contains(drydockUid))
                access ??= GetLegacyAccess(terminal, term, actor, drydockUid, drydock, outpost, ckey, company);

            Guid? destroyTicket = null;
            if (legacy && access is { } current && GetLegacyTarget(current, record) is { } targetHull)
            {
                legacyView ??= new LegacyView(current);
                var ticket = previous != null && previous.Access == current &&
                             previous.Offers.TryGetValue(record.Id, out var prior) && prior.Target == targetHull
                    ? prior.Ticket
                    : Guid.NewGuid();
                legacyView.Offers.Add(record.Id, (targetHull, ticket));
                destroyTicket = ticket;
            }

            var partsRemaining = PartsRemaining(drydock, record);

            var launchCash = 0;
            if (record.Personal)
                launchCash = ComputePersonalLaunchCash(drydock, outpost, record);

            var canManage = HasHullKey(record, company);
            var canLaunch = canManage && load != null && (record.RepairProgress >= 1f || drydock.AllowPartialLaunch);

            string status;
            if (load == null)
                status = Loc.GetString(legacy ? "drydock-legacy" : "drydock-storage-unavailable");
            else if (record.RepairProgress >= 1f)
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
                RepairProgress = record.RepairProgress,
                Expedite = record.Expedite && !record.Personal,
                Personal = record.Personal,
                Security = record.Security,
                SecurityActions = actions,
                DepositorCompany = record.Personal ? null : record.DepositorCompany ?? outpost.Owner,
                CanLaunch = canLaunch,
                Legacy = legacy,
                DestroyTicket = destroyTicket,
                CanManage = canManage,
                CanRefit = canOperate && canManage && (record.Personal ? canPersonalAccess : companyStock) && load != null &&
                           (record.Hardpoints.Count != 0 || load.Engineering.Count != 0 || load.Arms.Count != 0),
                Revision = load?.Revision ?? Guid.Empty,
                PartsRemaining = partsRemaining,
                LaunchCashCost = launchCash,
                Status = status,
            });
        }

        if (legacyView != null)
            _legacyViews.Add(terminal, legacyView);

        var grid = Transform(drydockUid).GridUid ?? drydockUid;
        var hasDeed = term is { TargetIdSlot.ContainerSlot.ContainedEntity: not null };

        _ui.ServerSendUiMessage(terminal,
            DrydockUiKey.Key,
            new DrydockUpdateMessage
            {
                OutpostName = MetaData(grid).EntityName,
                Owner = outpost.Owner,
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
                DepositTarget = target,
                HeldDeedName = heldName,
                Hulls = hulls,
                IsTargetIdPresent = hasDeed,
                AccessHint = reason == null ? string.Empty : Loc.GetString(reason),
                CompanyLockCost = term.CompanyLockCost,
                SelfDestructCost = term.SelfDestructCost,
                BreakLockCost = term.BreakLockCost,
                BreakLockMaterials = showBreachCost ? term.BreakLockMaterials : null,
            }, actor);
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
