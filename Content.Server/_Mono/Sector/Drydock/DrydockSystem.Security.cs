using Content.Shared._Mono.Company;
using Content.Shared._Mono.Sector.Components;
using Content.Shared._Mono.Sector.Drydock;
using Robust.Shared.Prototypes;

namespace Content.Server._Mono.Sector.Drydock;

public sealed partial class DrydockSystem
{
    private static DrydockSecurityAction SecurityActions(
        StoredHullRecord hull,
        StrategicOutpostComponent outpost,
        ProtoId<CompanyPrototype>? company,
        DrydockTerminalComponent terminal)
    {
        if (hull.Personal || company == null || !HasHullKey(hull, company) ||
            company != (hull.DepositorCompany ?? outpost.Owner))
            return DrydockSecurityAction.None;

        if (hull.Security != DrydockSecurity.None)
            return DrydockSecurityAction.Remove;

        var actions = DrydockSecurityAction.None;
        if (terminal.CompanyLockCost > 0)
            actions |= DrydockSecurityAction.Lock;
        if (terminal.SelfDestructCost > 0)
            actions |= DrydockSecurityAction.Arm;
        return actions;
    }

    private void OnSecurity(Entity<DrydockTerminalComponent> ent, ref DrydockSecurityMessage args)
    {
        if (!TryResolveDrydock(ent.Owner, out var grid, out var drydock))
            return;

        var error = ChangeSecurity(ent.Comp, grid, drydock, args.Actor, args.HullId, args.Action);
        if (error != null)
        {
            _popup.PopupEntity(Loc.GetString(error), ent.Owner, args.Actor);
            PlayDenySound(args.Actor, ent.Owner, ent.Comp);
        }
        else
        {
            Log.Info($"{ToPrettyString(args.Actor)} used {args.Action} on hull {args.HullId} at {ToPrettyString(grid)}.");
            PlayConfirmSound(args.Actor, ent.Owner, ent.Comp);
        }
        UpdateUi(ent.Owner, args.Actor);
    }

    internal string? ChangeSecurity(
        DrydockTerminalComponent terminal,
        EntityUid grid,
        DrydockComponent drydock,
        EntityUid actor,
        string hullId,
        DrydockSecurityAction action)
    {
        if (!CanUseDrydock(grid, drydock, actor, out var outpost, out var ckey, out var company, out var reason))
            return reason;

        var hull = drydock.StoredHulls.Find(h => h.Id == hullId);
        if (hull == null)
            return "drydock-hull-missing";

        if (!CanViewHull(hull, ckey, company, outpost, drydock) ||
            (SecurityActions(hull, outpost, company, terminal) & action) == 0)
            return "drydock-security-denied";

        switch (action)
        {
            case DrydockSecurityAction.Lock:
            case DrydockSecurityAction.Arm:
                var locking = action == DrydockSecurityAction.Lock;
                if (!_bank.TryBankWithdraw(actor, locking ? terminal.CompanyLockCost : terminal.SelfDestructCost))
                    return "drydock-insufficient-funds";
                hull.DepositorCompany = company;
                hull.Security = locking ? DrydockSecurity.Company : DrydockSecurity.SelfDestruct;
                break;
            case DrydockSecurityAction.Remove:
                hull.Security = DrydockSecurity.None;
                break;
            default:
                return "drydock-security-denied";
        }

        InvalidateLegacyHull(hull);
        return null;
    }
}
