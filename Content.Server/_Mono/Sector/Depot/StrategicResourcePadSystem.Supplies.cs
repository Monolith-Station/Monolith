using System.Globalization;
using System.Linq;
using Content.Server._Mono.Sector.Drydock;
using Content.Shared._Crescent.Hardpoints;
using Content.Shared._Mono.Sector.Components;
using Content.Shared._Mono.Sector.Drydock;
using Content.Shared._Mono.Sector.UI;
using Content.Shared.Atmos.Components;
using Content.Shared.Database;
using Content.Shared.Item;
using Content.Shared.Mobs.Components;
using Content.Shared.Physics;
using Robust.Shared.Map;
using Robust.Shared.Physics.Components;

namespace Content.Server._Mono.Sector.Depot;

public sealed partial class StrategicResourcePadSystem
{
    private void FindPadSupplies(EntityUid grid, List<PadSupply> incoming, out string? blocker)
    {
        blocker = null;
        foreach (var uid in _setEnts)
        {
            if (TerminatingOrDeleted(uid) || EntityManager.IsQueuedForDeletion(uid) || Transform(uid).ParentUid != grid ||
                MetaData(uid).EntityPrototype is not { } proto || !_drydock.SupplyOffer(proto.ID, out _))
                continue;
            if (_drydock.CapturePadSupply(grid, uid, out var item))
                incoming.Add(item);
            else if (blocker == null)
                blocker = Loc.GetString(_drydock.SupplyBlocker(uid), ("name", proto.Name));
        }
    }

    private List<DrydockSupplyEntry> SupplyLabels(IEnumerable<SupplyEntry> entries)
    {
        var result = new List<DrydockSupplyEntry>();
        foreach (var entry in entries)
            result.Add(_drydock.DescribeSupply(result.Count.ToString(CultureInfo.InvariantCulture), entry, result.Count + 1));
        return result;
    }

    private void OnCompanySupplies(Entity<StrategicResourcePadConsoleComponent> ent, ref StrategicCompanySuppliesRequest args)
    {
        if (!_ui.IsUiOpen(ent.Owner, StrategicResourcePadUiKey.Key, args.Actor))
            return;
        if (!_gunViews.TryGetValue((ent.Owner, args.Actor), out var view) || !CurrentPadView(ent.Owner, args.Actor, view))
        {
            _gunViews.Remove((ent.Owner, args.Actor));
            RevokeStock(ent.Owner, args.Actor);
            return;
        }
        if (args.Revision != view.Revision || args.Request == Guid.Empty || view.Company is not { } rack)
            return;

        view.Ticket = Guid.NewGuid();
        view.Withdraw = args.Withdraw;
        _ui.ServerSendUiMessage(ent.Owner, StrategicResourcePadUiKey.Key, new StrategicCompanySuppliesView
        {
            Revision = view.Revision,
            Request = args.Request,
            Ticket = view.Ticket,
            Withdraw = view.Withdraw,
            Entries = SupplyLabels(view.Withdraw ? DrydockSystem.StockEntries(rack) : view.Incoming.Select(x => x.Entry)),
        }, args.Actor);
    }

    private void OnCompanySuppliesClosed(Entity<StrategicResourcePadConsoleComponent> ent, ref StrategicCompanySuppliesClosed args)
    {
        if (_gunViews.TryGetValue((ent.Owner, args.Actor), out var view) && view.Ticket == args.Ticket)
            view.Ticket = Guid.Empty;
    }

    private void OnSupplyTransfer(Entity<StrategicResourcePadConsoleComponent> ent, ref StrategicSupplyTransferMessage args)
    {
        if (!_ui.IsUiOpen(ent.Owner, StrategicResourcePadUiKey.Key, args.Actor))
            return;
        var error = TransferSupply(ent, args);
        _audit.Add(LogType.Action, $"{ToPrettyString(args.Actor)} supply transfer at {ToPrettyString(ent.Owner)}: personal={args.Personal}, withdraw={args.Withdraw}, result={error ?? "success"}");
        if (error != null)
            _popup.PopupEntity(Loc.GetString(error), ent.Owner, args.Actor);
        else
            _audio.PlayPvs(ApproveSound, ent.Owner);
        UpdateUi(ent);
    }

    private string? TransferSupply(Entity<StrategicResourcePadConsoleComponent> console, StrategicSupplyTransferMessage args)
    {
        const string changed = "strategic-supplies-changed";
        if (!_gunViews.Remove((console.Owner, args.Actor), out var view) || view.Revision != args.Revision ||
            args.Token is not { Length: > 0 and <= 9 } || !int.TryParse(args.Token, NumberStyles.None, CultureInfo.InvariantCulture, out var index) ||
            (args.Personal ? args.Ticket != Guid.Empty : args.Ticket == Guid.Empty || args.Ticket != view.Ticket || args.Withdraw != view.Withdraw) ||
            !CurrentPadView(console.Owner, args.Actor, view))
            return changed;

        var grid = view.Grid;
        var dock = view.Dock;
        if ((args.Personal ? view.PersonalStock : view.CompanyStock) is not { } counts)
            return "drydock-not-owner";
        if ((args.Personal ? view.Personal : view.Company) is not { } rack || !ReferenceEquals(_drydock.GetRack(counts), rack))
            return changed;
        var limit = DrydockSystem.SupplyLimit(dock, args.Personal);
        var pads = view.Pads;
        PadSupply? incoming = null;
        SupplyEntry entry;
        EntityCoordinates position;
        var destination = EntityUid.Invalid;
        if (args.Withdraw)
        {
            if ((uint) index >= rack.SupplyCount)
                return changed;
            entry = DrydockSystem.StockEntries(rack).ElementAt(index);
            (destination, position) = pads.Find(pair => ClearSupplyPad(pair.Pad, null));
            if (!destination.IsValid())
                return "strategic-supplies-blocked";
        }
        else
        {
            if ((uint) index >= view.Incoming.Count)
                return changed;
            if (rack.SupplyCount >= limit)
                return "drydock-supply-full";
            incoming = view.Incoming[index];
            entry = incoming.Entry;
            position = incoming.Position;
        }
        return _drydock.TransferPadSupply(grid, counts, rack, limit, entry, incoming, position, Authorized) ? null : changed;

        bool Authorized(EntityUid? pending)
        {
            if (!CurrentPadView(console.Owner, args.Actor, view) || limit != DrydockSystem.SupplyLimit(dock, args.Personal))
                return false;
            if (pending != null)
                return ClearSupplyPad(destination, pending);
            _setEnts.Clear();
            foreach (var (pad, _) in pads)
                _lookup.GetEntitiesIntersecting(pad, _setEnts, LookupFlags.Uncontained);
            return incoming != null && _setEnts.Contains(incoming.Uid);
        }
    }

    private bool ClearSupplyPad(EntityUid pad, EntityUid? pending)
    {
        _setEnts.Clear();
        _lookup.GetEntitiesIntersecting(pad, _setEnts, LookupFlags.Uncontained);
        foreach (var uid in _setEnts)
        {
            if (uid == pad || uid == pending || TerminatingOrDeleted(uid) || EntityManager.IsQueuedForDeletion(uid))
                continue;
            if (HasComp<MobStateComponent>(uid) || HasComp<HardpointAnchorableOnlyComponent>(uid) ||
                HasComp<HardpointComponent>(uid) ||
                HasComp<ItemComponent>(uid) && (!Transform(uid).Anchored || !HasComp<AtmosPipeLayersComponent>(uid)) ||
                TryComp<PhysicsComponent>(uid, out var body) && (body.CollisionLayer & (int) CollisionGroup.MobMask) != 0)
                return false;
        }
        return true;
    }
}
