using System.Linq;
using Content.Shared._Mono.Company;
using Content.Shared._Mono.Sector.Components;
using Content.Shared._Mono.Sector.UI;
using Robust.Shared.Prototypes;

namespace Content.Server._Mono.Sector.Control;

public sealed partial class StrategicControlSystem
{
    private bool TryGetActorCompany(EntityUid actor, out ProtoId<CompanyPrototype> company)
    {
        company = default;
        if (!TryComp<CompanyComponent>(actor, out var comp))
            return false;

        if (string.IsNullOrEmpty(comp.CompanyName) || comp.CompanyName.Id is "None" or "")
            return false;

        company = comp.CompanyName;
        return true;
    }

    private bool TryRequireOwner(
        EntityUid terminal,
        EntityUid actor,
        out EntityUid grid,
        out StrategicOutpostComponent outpost)
    {
        grid = default;
        outpost = null!;

        if (!_depot.TryGetOutpostFromMachine(terminal, out grid, out outpost))
            return false;

        if (!TryGetActorCompany(actor, out var company))
        {
            _popup.PopupEntity(Loc.GetString("strategic-control-no-company"), terminal, actor);
            return false;
        }

        if (outpost.Owner is { } owner && owner.Id == company.Id)
            return true;
        _popup.PopupEntity(Loc.GetString("strategic-control-not-owner"), terminal, actor);
        return false;

    }

    private void OnAddDrydockCompany(Entity<StrategicControlTerminalComponent> ent, ref StrategicControlAddDrydockCompanyMessage args)
    {
        if (!TryRequireOwner(ent.Owner, args.Actor, out var grid, out var outpost))
        {
            UpdateUi(ent.Owner, args.Actor);
            return;
        }

        var id = args.CompanyId.Trim();
        if (string.IsNullOrWhiteSpace(id) || id == "None")
        {
            _popup.PopupEntity(Loc.GetString("strategic-control-company-invalid"), ent.Owner, args.Actor);
            UpdateUi(ent.Owner, args.Actor);
            return;
        }

        if (!_protos.TryIndex<CompanyPrototype>(id, out var proto))
        {
            _popup.PopupEntity(Loc.GetString("strategic-control-company-unknown", ("company", id)), ent.Owner, args.Actor);
            UpdateUi(ent.Owner, args.Actor);
            return;
        }

        var protoId = new ProtoId<CompanyPrototype>(id);
        if (outpost.Owner is { } owner && owner.Id == protoId.Id)
        {
            _popup.PopupEntity(Loc.GetString("strategic-control-company-is-owner"), ent.Owner, args.Actor);
            UpdateUi(ent.Owner, args.Actor);
            return;
        }

        if (outpost.DrydockExtraCompanies.Any(c => c.Id == protoId.Id))
        {
            _popup.PopupEntity(Loc.GetString("strategic-control-company-already", ("company", proto.Name)), ent.Owner, args.Actor);
            UpdateUi(ent.Owner, args.Actor);
            return;
        }

        outpost.DrydockExtraCompanies.Add(protoId);
        Dirty(grid, outpost);
        _popup.PopupEntity(Loc.GetString("strategic-control-company-added", ("company", proto.Name)), ent.Owner, args.Actor);
        UpdateUi(ent.Owner, args.Actor);
    }

    private void OnRemoveDrydockCompany(Entity<StrategicControlTerminalComponent> ent, ref StrategicControlRemoveDrydockCompanyMessage args)
    {
        if (!TryRequireOwner(ent.Owner, args.Actor, out var grid, out var outpost))
        {
            UpdateUi(ent.Owner, args.Actor);
            return;
        }

        var id = args.CompanyId.Trim();
        if (string.IsNullOrWhiteSpace(id))
            return;

        var removed = outpost.DrydockExtraCompanies.RemoveAll(c => c.Id == id);
        if (!_protos.TryIndex<CompanyPrototype>(id, out var proto))
        {
            _popup.PopupEntity(Loc.GetString("strategic-control-company-unknown", ("company", id)), ent.Owner, args.Actor);
            UpdateUi(ent.Owner, args.Actor);
            return;
        }

        if (removed <= 0)
        {
            _popup.PopupEntity(Loc.GetString("strategic-control-company-missing", ("company", proto.Name)), ent.Owner, args.Actor);
            UpdateUi(ent.Owner, args.Actor);
            return;
        }

        Dirty(grid, outpost);
        _popup.PopupEntity(Loc.GetString("strategic-control-company-removed", ("company", proto.Name)), ent.Owner, args.Actor);
        UpdateUi(ent.Owner, args.Actor);
    }
}
