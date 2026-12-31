using System.Diagnostics.CodeAnalysis;
using Content.Server._Mono.SlotMachine;
using Content.Server._NF.Shipyard.Components;
using Content.Server._NF.Station.Components;
using Content.Server.Shuttles.Components;
using Content.Shared._Mono.Sector.Components;
using Content.Shared._Mono.Sector.Datums;
using Content.Shared._Mono.Sector.Drydock;
using Content.Shared._Mono.Ships.Components;
using Content.Shared._NF.Shipyard.Components;
using Content.Shared.Access.Components;
using Content.Shared.Mobs.Components;
using Robust.Shared.Containers;

namespace Content.Server._Mono.Sector.Drydock;

public sealed partial class DrydockSystem
{
    public bool TryDepositHull(
        EntityUid drydockUid,
        DrydockComponent drydock,
        EntityUid shuttleUid,
        EntityUid actor,
        bool personal,
        [NotNullWhen(false)] out string? reason)
    {
        reason = null;

        if (!CanUseDrydock(drydockUid, drydock, actor, out var outpost, out var ckey, out var company, out reason))
            return false;

        var isOwner = outpost.Owner is { } owner && company is { } c && owner.Id == c.Id;
        var isAuth = IsAuthorizedCompany(drydock, outpost, company);

        if (personal)
        {
            if (!drydock.AllowPersonalStorage)
            {
                reason = "drydock-personal-disabled";
                return false;
            }

            if (drydock.PersonalRequireMatchingCompany
                && (outpost.Owner is not { } req || company is not { } pc || pc.Id != req.Id))
            {
                reason = "drydock-company-required";
                return false;
            }

            if (CountPersonalHulls(drydock, ckey) >= drydock.MaxPersonalHulls)
            {
                reason = "drydock-personal-full";
                return false;
            }
        }
        else
        {
            if (!isOwner && !isAuth)
            {
                reason = "drydock-not-owner";
                return false;
            }

            if (CountCompanyHulls(drydock) >= drydock.MaxStoredHulls)
            {
                reason = "drydock-full";
                return false;
            }
        }

        if (!TryComp<VesselComponent>(shuttleUid, out var vesselComp)
            || !_prototypes.TryIndex(vesselComp.VesselId, out var vessel))
        {
            reason = "drydock-no-vessel";
            return false;
        }

        if (!HasComp<ShuttleComponent>(shuttleUid) || TerminatingOrDeleted(shuttleUid) || EntityManager.IsQueuedForDeletion(shuttleUid))
        {
            reason = "drydock-not-shuttle";
            return false;
        }

        var outpostGrid = Transform(drydockUid).GridUid ?? drydockUid;
        if (!_docking.AreGridsDocked(shuttleUid, outpostGrid))
        {
            reason = "drydock-not-docked";
            return false;
        }

        if (_shipyard.FoundOrganics(shuttleUid, GetEntityQuery<MobStateComponent>(), GetEntityQuery<TransformComponent>()) != null)
        {
            reason = "drydock-crew-aboard";
            return false;
        }

        if (EntityManager.System<SlotMachineSystem>().HasCabinetFunds(shuttleUid))
        {
            reason = "casino-reserve-aboard";
            return false;
        }

        if (EstimateDurability(shuttleUid) is not { } progress)
        {
            reason = "drydock-no-repair-data";
            return false;
        }

        var name = MetaData(shuttleUid).EntityName;
        var size = vessel.Category;
        if (!drydock.PartsCostBySize.TryGetValue(size, out var partsFull) || partsFull <= 0)
            partsFull = 50;
        var baseline = (int)Math.Floor(partsFull * progress + 1e-4f);

        if (!TryGetLoadingMap(vessel, out var mapped))
        {
            reason = "drydock-capture-failed";
            return false;
        }
        if (!TryCaptureArmaments(shuttleUid, mapped, out var arms, out var capturedRoots, out var captureError) ||
            !TryCaptureEngineering(shuttleUid, mapped, capturedRoots, out var machines, out captureError))
        {
            reason = captureError;
            return false;
        }

        var record = new StoredHullRecord
        {
            Vessel = vesselComp.VesselId,
            CustomName = name,
            Durability = progress,
            RepairProgress = progress,
            PartsCostFull = partsFull,
            PartsSpent = partsFull * progress,
            Expedite = false,
            OwnerCkey = ckey,
            Personal = personal,
            DepositorCompany = personal ? null : company,
            AccruedUpkeepParts = 0,
            PartsBaseline = baseline,
            Hardpoints = CaptureHardpoints(shuttleUid, out var transferred),
        };
        var load = new HullLoading(arms, machines);
        if (!ValidLoading(load, record.Hardpoints) || !CanRestoreHosts(mapped, load) || !TryQueueDel(shuttleUid))
        {
            reason = "drydock-capture-failed";
            return false;
        }

        foreach (var gun in transferred)
            ReleaseGunSnapshot(gun, shuttleUid);
        foreach (var root in capturedRoots)
            Del(root);

        SetLoading(record, load);
        drydock.StoredHulls.Add(record);

        if (TryComp<ShuttleDeedComponent>(shuttleUid, out _))
            RemComp<ShuttleDeedComponent>(shuttleUid);

        if (_station.GetOwningStation(shuttleUid) is { } shuttleStation && HasComp<ExtraShuttleInformationComponent>(shuttleStation))
            _station.DeleteStation(shuttleStation);

        return true;
    }

    public bool TryLaunchHull(
        EntityUid drydockUid,
        DrydockComponent drydock,
        string hullId,
        EntityUid actor,
        EntityUid dockStation,
        int quotedCash,
        Guid revision,
        [NotNullWhen(false)] out string? reason,
        [NotNullWhen(true)] out EntityUid? launchedShuttle)
    {
        reason = null;
        launchedShuttle = null;

        if (!CanUseDrydock(drydockUid, drydock, actor, out var outpost, out var ckey, out var company, out reason))
            return false;

        var outpostUid = Transform(drydockUid).GridUid ?? drydockUid;

        var index = drydock.StoredHulls.FindIndex(h => h.Id == hullId);
        if (index < 0)
        {
            reason = "drydock-hull-missing";
            return false;
        }

        var record = drydock.StoredHulls[index];
        if (!CanAccessHull(record, ckey, company, outpost, drydock))
        {
            reason = record.Security == DrydockSecurity.Company ? "drydock-company-locked" : "drydock-not-your-hull";
            return false;
        }

        if (record.RepairProgress < 1f && !drydock.AllowPartialLaunch)
        {
            reason = "drydock-needs-repair";
            return false;
        }

        if (!_prototypes.TryIndex(record.Vessel, out var vessel))
        {
            reason = "drydock-invalid-vessel";
            return false;
        }

        if (GetLoading(record) is not { } load || load.Revision != revision || !ValidLoading(load, record.Hardpoints))
        {
            reason = "drydock-storage-unavailable";
            return false;
        }

        var fee = record.Personal ? ComputePersonalLaunchCash(drydock, outpost, record) : 0;
        if (fee != quotedCash)
        {
            reason = "drydock-price-changed";
            return false;
        }

        if (fee > 0 && (!_bank.TryGetBalance(actor, out var balance) || balance < fee))
        {
            reason = "drydock-insufficient-funds";
            return false;
        }

        var failure = "drydock-spawn-failed";
        bool PrepareLaunch(EntityUid grid)
        {
            if (!ApplyHardpoints(grid, record) || !TryApplyArmaments(grid, load.Arms, out _) ||
                !TryApplyEngineering(grid, load.Engineering, out _) || !ReferenceEquals(GetLoading(record), load) ||
                !drydock.StoredHulls.Contains(record) ||
                !CanUseDrydock(drydockUid, drydock, actor, out var current, out var key, out var affiliation, out _) ||
                current != outpost || !CanAccessHull(record, key, affiliation, current, drydock) ||
                record.Personal && ComputePersonalLaunchCash(drydock, current, record) != fee)
            {
                failure = "drydock-loadout-changed";
                return false;
            }

            _shipyard.SetVesselPrototype(grid, vessel);

            if (fee > 0 && (long) outpost.Balance + fee > int.MaxValue)
            {
                failure = "drydock-insufficient-funds";
                return false;
            }

            if (fee <= 0)
                return true;
            if (!_bank.TryBankWithdraw(actor, fee))
            {
                failure = "drydock-insufficient-funds";
                return false;
            }

            outpost.Balance += fee;
            Dirty(outpostUid, outpost);
            return true;
        }

        if (!_shipyard.TryPurchaseShuttle(dockStation, vessel.ShuttlePath, out var spawned, PrepareLaunch))
        {
            reason = failure;
            return false;
        }

        drydock.StoredHulls.Remove(record);
        var shuttle = spawned.Value;
        var name = string.IsNullOrWhiteSpace(record.CustomName) ? null : record.CustomName;
        if (name != null)
            _meta.SetEntityName(shuttle, name);

        if (record.RepairProgress < 1f && TryGetPartialModifier(drydock, record.RepairProgress, out var mod))
            _gridModifiers.ModifyGrid(shuttle, [mod]);

        _shipyard.InitializeVesselLaunch(shuttle, vessel, company?.Id, name);
        SpawnAndAssignDeed(drydock, shuttle, actor, record.CustomName);
        _shipyard.ApplyVesselLaunchComponents(shuttle, vessel, outpostUid);
        _shipyard.CompleteVesselLaunch(shuttle, actor);

        launchedShuttle = shuttle;
        return true;
    }


    private bool TryGetSlotDeed(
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

    private void SpawnAndAssignDeed(DrydockComponent drydock, EntityUid shuttle, EntityUid actor, string shipName)
    {
        var name = string.IsNullOrWhiteSpace(shipName) ? MetaData(shuttle).EntityName : shipName;
        var owner = Name(actor).Trim();

        var deed = Spawn(drydock.DeedPrototype);
        _shipyard.BindShuttleDeed(shuttle, deed, name, owner, purchasedWithVoucher: false);
        _hands.PickupOrDrop(actor, deed, dropNear: true);
    }

    private static int CountCompanyHulls(DrydockComponent drydock)
    {
        var count = 0;
        foreach (var h in drydock.StoredHulls)
        {
            if (!h.Personal)
                count++;
        }

        return count;
    }

    private static int CountPersonalHulls(DrydockComponent drydock, string? ckey)
    {
        if (ckey == null)
            return 0;

        var count = 0;
        foreach (var h in drydock.StoredHulls)
        {
            if (h.Personal && string.Equals(h.OwnerCkey, ckey, StringComparison.OrdinalIgnoreCase))
                count++;
        }

        return count;
    }

    private static int GetResourcePrice(StrategicOutpostComponent outpost, StrategicResource res)
    {
        return Math.Max(0, outpost.ResourcePrices.GetValueOrDefault(res, 0));
    }

    private int ComputePersonalLaunchCash(
        DrydockComponent drydock,
        StrategicOutpostComponent outpost,
        StoredHullRecord record)
    {
        var price = GetResourcePrice(outpost, StrategicResource.Parts);

        var repairParts = Math.Max(0,
            (int)Math.Floor(record.PartsCostFull * record.RepairProgress + 1e-4f) - record.PartsBaseline);

        long upkeepParts = record.AccruedUpkeepParts;
        if (record.RoundsStored > 0)
            upkeepParts += (long)drydock.HullCrossRoundPartsExtra * record.RoundsStored;

        var total = (upkeepParts + repairParts) * price;
        return (int)Math.Clamp(total, 0, int.MaxValue);
    }
}
