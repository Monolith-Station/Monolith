using System.Diagnostics.CodeAnalysis;
using Content.Server._NF.Shipyard.Components;
using Content.Server.Shuttles.Components;
using Content.Shared._Mono.Sector.Components;
using Content.Shared._Mono.Sector.Datums;
using Content.Shared._Mono.Sector.Drydock;
using Content.Shared._Mono.Ships.Components;
using Content.Shared._NF.Shipyard.Components;
using Content.Shared._NF.Shipyard.Prototypes;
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

        drydock.StoredHulls.Add(new StoredHullRecord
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
            Hardpoints = CaptureHardpoints(shuttleUid),
        });

        if (TryComp<ShuttleDeedComponent>(shuttleUid, out _))
            RemComp<ShuttleDeedComponent>(shuttleUid);

        QueueDel(shuttleUid);
        return true;
    }

    public bool TryLaunchHull(
        EntityUid drydockUid,
        DrydockComponent drydock,
        string hullId,
        EntityUid actor,
        EntityUid dockStation,
        int quotedCash,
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

        if (!TryGetLaunchCost(drydock, vessel.Category, out var fuelCost, out var munitionsCost))
        {
            reason = "drydock-no-launch-cost";
            return false;
        }

        var fee = record.Personal ? ComputePersonalLaunchCash(drydock, outpost, record, fuelCost, munitionsCost) : 0;
        if (fee > quotedCash)
        {
            reason = "drydock-price-changed";
            return false;
        }

        if (fee > 0 && (!_bank.TryGetBalance(actor, out var balance) || balance < fee))
        {
            reason = "drydock-insufficient-funds";
            return false;
        }

        if (!record.Personal && (outpost.Pools.GetValueOrDefault(StrategicResource.Fuel) < fuelCost ||
                                outpost.Pools.GetValueOrDefault(StrategicResource.Munitions) < munitionsCost))
        {
            reason = "drydock-insufficient-resources";
            return false;
        }

        var failure = "drydock-spawn-failed";
        bool PrepareLaunch(EntityUid grid)
        {
            if (!ApplyHardpoints(grid, record))
            {
                failure = "drydock-loadout-changed";
                return false;
            }

            if (fee > 0 && (long) outpost.Balance + fee > int.MaxValue)
            {
                failure = "drydock-insufficient-funds";
                return false;
            }

            if (!record.Personal)
            {
                failure = "drydock-insufficient-resources";
                return TryDeductResources(outpostUid, outpost, fuelCost, munitionsCost);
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

        var shuttle = spawned.Value;
        if (!string.IsNullOrWhiteSpace(record.CustomName))
            _meta.SetEntityName(shuttle, record.CustomName);

        var vesselComp = EnsureComp<VesselComponent>(shuttle);
        vesselComp.VesselId = record.Vessel;
        Dirty(shuttle, vesselComp);

        if (record.RepairProgress < 1f && TryGetPartialModifier(drydock, record.RepairProgress, out var mod))
            _gridModifiers.ModifyGrid(shuttle, [mod]);

        SpawnAndAssignDeed(drydock, shuttle, actor, record.CustomName);

        drydock.StoredHulls.RemoveAt(index);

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
        StoredHullRecord record,
        int fuelCost,
        int munitionsCost)
    {
        var z = GetResourcePrice(outpost, StrategicResource.Parts);
        var x = GetResourcePrice(outpost, StrategicResource.Fuel);
        var y = GetResourcePrice(outpost, StrategicResource.Munitions);

        var repairParts = Math.Max(0,
            (int)Math.Floor(record.PartsCostFull * record.RepairProgress + 1e-4f) - record.PartsBaseline);

        long upkeepParts = record.AccruedUpkeepParts;
        if (record.RoundsStored > 0)
            upkeepParts += (long)drydock.HullCrossRoundPartsExtra * record.RoundsStored;

        var total = (upkeepParts + repairParts) * z + (long)fuelCost * x + (long)munitionsCost * y;
        return (int)Math.Clamp(total, 0, int.MaxValue);
    }
}
