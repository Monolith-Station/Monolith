using Content.Server.Administration.Logs;
using Content.Server.GameTicking;
using Content.Server.Power.Components;
using Content.Shared._Mono.Company;
using Content.Shared._Mono.Sector.Components;
using Content.Shared._Mono.Sector.Datums;
using Content.Shared._Mono.Sector.Drydock;
using Content.Shared._Mono.Sector.Persistence;
using Content.Shared.Database;
using Content.Shared.UserInterface;
using Robust.Shared.Enums;
using Robust.Shared.Map;
using Robust.Shared.Player;
using Robust.Shared.Prototypes;

namespace Content.Server._Mono.Sector.Drydock;

public sealed partial class DrydockSystem
{
    [Dependency] private IAdminLogManager _audit = default!;
    [Dependency] private GameTicker _ticker = default!;

    private record struct LegacyAccess(EntityUid Actor, ICommonSession Session, string Ckey, ProtoId<CompanyPrototype>? Company,
        DrydockTerminalComponent Terminal, EntityCoordinates Position, DrydockComponent Dock, StrategicOutpostComponent Outpost,
        PersistentPoiComponent Poi, string Key, ProtoId<CompanyPrototype>? Owner, uint AccessRevision,
        SectorControl Control, bool Relinquishing, bool PersonalAccess);

    private record struct LegacyTarget(StoredHullRecord Hull, string Id, string Vessel, string Name, bool Personal,
        string? Owner, ProtoId<CompanyPrototype>? Depositor);

    private sealed class LegacyView(LegacyAccess access)
    {
        public LegacyAccess Access = access;
        public Dictionary<string, (LegacyTarget Target, Guid Ticket)> Offers = new();
    }

    private Dictionary<EntityUid, LegacyView> _legacyViews = new();

    private void OnTerminalAnchor(Entity<DrydockTerminalComponent> ent, ref AnchorStateChangedEvent args)
    {
        if (_legacyViews.Remove(ent.Owner, out var view))
            ClearLegacyUi(ent.Owner, view);
    }

    private void ClearLegacyUi(EntityUid terminal, LegacyView? view)
    {
        if (view == null || !EngineeringLive(terminal) || !_ui.IsUiOpen(terminal, DrydockUiKey.Key, view.Access.Actor))
            return;

        _ui.ServerSendUiMessage(terminal, DrydockUiKey.Key, new DrydockUpdateMessage
        {
            AccessHint = Loc.GetString("drydock-storage-unavailable"),
        }, view.Access.Actor);
    }

    private void InvalidateLegacyHull(StoredHullRecord hull)
    {
        foreach (var view in _legacyViews.Values)
        {
            if (view.Offers.TryGetValue(hull.Id, out var offer) && ReferenceEquals(offer.Target.Hull, hull))
                view.Offers.Remove(hull.Id);
        }
    }

    private LegacyAccess? GetLegacyAccess(EntityUid terminal, DrydockTerminalComponent component, EntityUid actor,
        EntityUid grid, DrydockComponent dock, StrategicOutpostComponent outpost, string ckey, ProtoId<CompanyPrototype>? company)
    {
        if (_ticker.RunLevel != GameRunLevel.InRound || !_ui.IsUiOpen(terminal, DrydockUiKey.Key, actor) ||
            !TryComp<ActivatableUIComponent>(terminal, out var active) || active.CurrentSingleUser != actor ||
            !Equals(active.Key, DrydockUiKey.Key) || !HasComp<ApcPowerReceiverComponent>(terminal) ||
            !TryComp<ActorComponent>(actor, out var user) || user.PlayerSession.Status != SessionStatus.InGame ||
            !TryComp<PersistentPoiComponent>(grid, out var poi) || !poi.ReadyToSave || string.IsNullOrWhiteSpace(poi.PersistenceKey))
            return null;

        var personal = dock.AllowPersonalStorage && (!dock.PersonalRequireMatchingCompany || company != null && company == outpost.Owner);
        return new LegacyAccess(actor, user.PlayerSession, ckey, company, component, Transform(terminal).Coordinates,
            dock, outpost, poi, poi.PersistenceKey, outpost.Owner, outpost.StockAccessRevision,
            outpost.Control, outpost.Relinquishing, personal);
    }

    private static bool IsLegacyHull(StoredHullRecord hull, HullLoading? load)
        => hull.StoredFromPreviousRound && hull.LiveGridUid == null && load == null;

    private LegacyTarget? GetLegacyTarget(LegacyAccess access, StoredHullRecord hull)
    {
        if (!IsLegacyHull(hull, GetLoading(hull)) ||
            hull.Security != DrydockSecurity.None || string.IsNullOrWhiteSpace(hull.Id) ||
            !CanAccessHull(hull, access.Ckey, access.Company, access.Outpost, access.Dock))
            return null;

        if (hull.Personal ? !access.PersonalAccess : access.Company != access.Owner || !CompanyStockAvailable(access.Outpost))
            return null;

        var found = false;
        foreach (var candidate in access.Dock.StoredHulls)
        {
            if (candidate.Id != hull.Id)
                continue;
            if (found || !ReferenceEquals(candidate, hull))
                return null;
            found = true;
        }

        return found ? new LegacyTarget(hull, hull.Id, hull.Vessel.Id, hull.CustomName, hull.Personal, hull.OwnerCkey, hull.DepositorCompany) : null;
    }

    private void OnDestroyShip(Entity<DrydockTerminalComponent> ent, ref DrydockDestroyMessage args)
    {
        var actor = args.Actor;
        var destroyed = TryDestroyLegacy(ent, actor, args.HullId, args.Ticket);
        if (!destroyed)
            _audit.Add(LogType.Action, $"{ToPrettyString(actor)} denied legacy ship destruction at {ToPrettyString(ent.Owner)}");

        if (!EngineeringLive(ent.Owner) || !EngineeringLive(actor) || !_ui.IsUiOpen(ent.Owner, DrydockUiKey.Key, actor))
            return;

        _popup.PopupEntity(Loc.GetString(destroyed ? "drydock-destroyed" : "drydock-destroy-denied"), ent.Owner, actor);
        if (destroyed)
            PlayConfirmSound(actor, ent.Owner, ent.Comp);
        else
            PlayDenySound(actor, ent.Owner, ent.Comp);
        UpdateUi(ent.Owner, actor);
    }

    private bool TryDestroyLegacy(Entity<DrydockTerminalComponent> ent, EntityUid actor, string id, Guid ticket)
    {
        if (ticket == Guid.Empty || string.IsNullOrWhiteSpace(id) || !_legacyViews.TryGetValue(ent.Owner, out var view) ||
            view.Access.Actor != actor || !view.Offers.TryGetValue(id, out var offer) || offer.Ticket != ticket)
            return false;

        view.Offers.Remove(id);
        if (!EngineeringLive(ent.Owner) || !TryResolveDrydock(ent.Owner, out var grid, out var dock) || !_busyDocks.Add(grid))
            return false;

        try
        {
            if (!CanOperateStock(ent.Owner, actor, grid) || !ReferenceEquals(_legacyViews.GetValueOrDefault(ent.Owner), view) ||
                !CanUseDrydock(grid, dock, actor, out var outpost, out var ckey, out var company, out _) ||
                GetLegacyAccess(ent.Owner, ent.Comp, actor, grid, dock, outpost, ckey, company) != view.Access ||
                GetLegacyTarget(view.Access, offer.Target.Hull) != offer.Target)
                return false;

            var hull = offer.Target.Hull;
            if (!dock.StoredHulls.Remove(hull))
                return false;

            InvalidateLegacyHull(hull);
            foreach (var (key, loading) in _loadingViews)
            {
                if (ReferenceEquals(loading.Context.Hull, hull))
                    _loadingViews.Remove(key);
            }
            _audit.Add(LogType.Action, LogImpact.High,
                $"{ToPrettyString(actor)} destroyed legacy hull {id} ({hull.Vessel.Id}, personal: {hull.Personal}) at {ToPrettyString(grid)} without returns");
            return true;
        }
        finally
        {
            _busyDocks.Remove(grid);
        }
    }
}
