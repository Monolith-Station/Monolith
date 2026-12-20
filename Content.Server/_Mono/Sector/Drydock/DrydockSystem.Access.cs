using System.Diagnostics.CodeAnalysis;
using Content.Shared._Mono.Company;
using Content.Shared._Mono.Sector.Components;
using Content.Shared._Mono.Sector.Drydock;
using Content.Shared._Mono.Sector.Persistence;
using Robust.Shared.Player;
using Robust.Shared.Prototypes;

namespace Content.Server._Mono.Sector.Drydock;

public sealed partial class DrydockSystem
{
    private bool CanUseDrydock(
        EntityUid drydockUid,
        DrydockComponent drydock,
        EntityUid actor,
        [NotNullWhen(true)] out StrategicOutpostComponent? outpost,
        [NotNullWhen(true)] out string? ckey,
        out ProtoId<CompanyPrototype>? company,
        [NotNullWhen(false)] out string? reason)
    {
        outpost = null;
        ckey = null;
        company = null;
        reason = null;

        var grid = Transform(drydockUid).GridUid ?? drydockUid;
        if (!TryComp(grid, out StrategicOutpostComponent? op))
        {
            reason = "drydock-no-outpost";
            return false;
        }

        outpost = op;

        if (EntityManager.IsQueuedForDeletion(grid)
            || TryComp<PersistentPoiComponent>(grid, out var poi) && !poi.ReadyToSave && !string.IsNullOrWhiteSpace(poi.PersistenceKey))
        {
            reason = "drydock-storage-unavailable";
            return false;
        }

        if (!TryGetActorCkey(actor, out ckey))
        {
            reason = "drydock-no-session";
            return false;
        }

        if (_depot.TryGetActorCompany(actor, out var comp))
        {
            company = comp;
        }

        if (op.Owner is { } owner && company is { } c && owner.Id == c.Id)
        {
            return true;
        }

        if (IsAuthorizedCompany(drydock, op, company))
        {
            return true;
        }

        if (!drydock.AllowPersonalStorage)
        {
            reason = "drydock-not-owner";
            return false;
        }

        if (drydock.PersonalRequireMatchingCompany)
        {
            if (op.Owner is not { } req || company is not { } pc || pc.Id != req.Id)
            {
                reason = "drydock-company-required";
                return false;
            }
        }

        return true;
    }

    private static bool IsAuthorizedCompany(
        DrydockComponent drydock,
        StrategicOutpostComponent outpost,
        ProtoId<CompanyPrototype>? company)
    {
        if (company is not { } c)
        {
            return false;
        }

        foreach (var auth in drydock.AuthorizedCompanies)
        {
            if (auth.Id == c.Id)
            {
                return true;
            }
        }

        foreach (var auth in outpost.DrydockExtraCompanies)
        {
            if (auth.Id == c.Id)
            {
                return true;
            }
        }

        return false;
    }

    private static bool CanAccessHull(
        StoredHullRecord hull,
        string? ckey,
        ProtoId<CompanyPrototype>? company,
        StrategicOutpostComponent outpost,
        DrydockComponent drydock)
    {
        return CanViewHull(hull, ckey, company, outpost, drydock) && HasHullKey(hull, company);
    }

    private static bool HasHullKey(StoredHullRecord hull, ProtoId<CompanyPrototype>? company)
    {
        return hull.Security != DrydockSecurity.Company || company != null && company == hull.DepositorCompany;
    }

    private static bool CanViewHull(
        StoredHullRecord hull,
        string? ckey,
        ProtoId<CompanyPrototype>? company,
        StrategicOutpostComponent outpost,
        DrydockComponent drydock)
    {
        if (hull.Personal)
        {
            return ckey != null
                   && hull.OwnerCkey != null
                   && string.Equals(hull.OwnerCkey, ckey, StringComparison.OrdinalIgnoreCase);
        }

        if (outpost.Owner is { } owner && company is { } c && owner.Id == c.Id)
            return true;

        return IsAuthorizedCompany(drydock, outpost, company);
    }

    private bool TryGetActorCkey(EntityUid actor, [NotNullWhen(true)] out string? ckey)
    {
        ckey = null;
        if (!TryComp<ActorComponent>(actor, out var actorComp))
        {
            return false;
        }

        ckey = actorComp.PlayerSession.Name;
        return !string.IsNullOrWhiteSpace(ckey);
    }
}
