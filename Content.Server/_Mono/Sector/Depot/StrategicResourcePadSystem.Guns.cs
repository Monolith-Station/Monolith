using System.Globalization;
using System.Linq;
using Content.Server._Mono.Sector.Drydock;
using Content.Shared._Crescent.Hardpoints;
using Content.Shared._Mono.Sector.Components;
using Content.Shared._Mono.Sector.Drydock;
using Content.Shared._Mono.Sector.UI;
using Content.Shared.Actions;
using Content.Shared.Containers.ItemSlots;
using Content.Shared.Database;
using Content.Shared.Weapons.Ranged.Components;
using Content.Shared.Weapons.Ranged.Systems;
using Robust.Shared.Audio.Components;
using Robust.Shared.Containers;
using Robust.Shared.Map;
using Robust.Shared.Player;
using Robust.Shared.Prototypes;
using Robust.Shared.Timing;

namespace Content.Server._Mono.Sector.Depot;

public sealed partial class StrategicResourcePadSystem
{
    [Dependency] private DrydockSystem _drydock = default!;
    [Dependency] private SharedTransformSystem _transform = default!;
    [Dependency] private SharedGunSystem _gun = default!;
    [Dependency] private ItemSlotsSystem _slots = default!;
    [Dependency] private IGameTiming _timing = default!;

    private sealed record PadView(Guid Revision, EntityUid Grid, DrydockComponent Dock, StrategicOutpostComponent Outpost,
        string? Owner, string? ActorCompany, Dictionary<string, int>? CompanyStock, Dictionary<string, int>? PersonalStock,
        LoadingRack? Company, LoadingRack? Personal, Dictionary<EntityUid, PadGun> Ready, List<PadSupply> Incoming,
        List<(EntityUid Pad, EntityCoordinates Position)> Pads, EntityCoordinates ConsolePosition, ICommonSession Session)
    {
        public uint AccessRevision = Outpost.StockAccessRevision;
        public Guid Ticket;
        public bool Withdraw;
    }

    private Dictionary<(EntityUid, EntityUid), PadView> _gunViews = new();
    private Dictionary<EntityUid, PadGun> _padGuns = new();
    private List<(EntityUid Pad, EntityCoordinates Position)> _linkedPads = [];
    private List<(EntityUid, EntityUid)> _revoked = [];
    private TimeSpan _nextStockCheck;
    private int _gunsOnPad;
    private int _anchoredGuns;
    private string? _gunBlocker;

    private void OnPadClosed(Entity<StrategicResourcePadConsoleComponent> ent, ref BoundUIClosedEvent args)
        => _gunViews.Remove((ent.Owner, args.Actor));

    public override void Update(float frameTime)
    {
        base.Update(frameTime);
        if (_gunViews.Count == 0 || _timing.CurTime < _nextStockCheck)
            return;
        _nextStockCheck = _timing.CurTime + TimeSpan.FromSeconds(0.5);
        foreach (var (key, view) in _gunViews)
        {
            if (!CurrentPadView(key.Item1, key.Item2, view))
                _revoked.Add(key);
        }
        foreach (var (console, actor) in _revoked)
        {
            _gunViews.Remove((console, actor));
            RevokeStock(console, actor);
        }
        _revoked.Clear();
    }

    private void RevokeStock(EntityUid console, EntityUid actor)
    {
        if (!TerminatingOrDeleted(console) && _ui.IsUiOpen(console, StrategicResourcePadUiKey.Key, actor))
            _ui.ServerSendUiMessage(console, StrategicResourcePadUiKey.Key, new StrategicGunStockMessage(), actor);
    }

    private string? ActorCompany(EntityUid actor) => _depot.TryGetActorCompany(actor, out var company) ? company.Id : null;

    private bool CurrentPadView(EntityUid console, EntityUid actor, PadView view)
    {
        if (TerminatingOrDeleted(console) || TerminatingOrDeleted(actor) || !_ui.IsUiOpen(console, StrategicResourcePadUiKey.Key, actor) ||
            !TryComp<StrategicResourcePadConsoleComponent>(console, out var padConsole) || Transform(console).Coordinates != view.ConsolePosition ||
            !TryComp<ActorComponent>(actor, out var user) || !ReferenceEquals(user.PlayerSession, view.Session) ||
            !_depot.TryGetOutpostFromMachine(console, out var grid, out var outpost) || grid != view.Grid ||
            !ReferenceEquals(outpost, view.Outpost) || outpost.StockAccessRevision != view.AccessRevision ||
            outpost.Owner?.Id != view.Owner || ActorCompany(actor) != view.ActorCompany ||
            !ReferenceEquals(CompOrNull<DrydockComponent>(grid), view.Dock) || !_drydock.CanOperateStock(console, actor, grid))
            return false;
        var stocks = _drydock.GetGunStocks(grid, view.Dock, actor);
        if (!ReferenceEquals(stocks.Company, view.CompanyStock) || !ReferenceEquals(stocks.Personal, view.PersonalStock) ||
            stocks.Company != null && !ReferenceEquals(_drydock.GetRack(stocks.Company), view.Company) ||
            stocks.Personal != null && !ReferenceEquals(_drydock.GetRack(stocks.Personal), view.Personal))
            return false;
        foreach (var (pad, position) in view.Pads)
        {
            if (TerminatingOrDeleted(pad) || EntityManager.IsQueuedForDeletion(pad) || !HasComp<StrategicResourcePadComponent>(pad) ||
                Transform(pad) is not { Anchored: true } xform || xform.Coordinates != position ||
                !_depot.TryGetOutpostFromMachine(pad, out _, out _) ||
                (position.Position - view.ConsolePosition.Position).Length() > padConsole.PadDistance)
                return false;
        }
        return view.Pads.Count != 0;
    }

    private void ScanPads(Entity<StrategicResourcePadConsoleComponent> console, EntityUid grid, PadView? view = null)
    {
        _setEnts.Clear();
        _padGuns.Clear();
        _gunsOnPad = 0;
        _anchoredGuns = 0;
        _gunBlocker = null;
        _linkedPads = view?.Pads ?? GetPads(console, grid);
        foreach (var (pad, _) in _linkedPads)
            _lookup.GetEntitiesIntersecting(pad, _setEnts, LookupFlags.Uncontained);

        foreach (var uid in _setEnts)
        {
            if (!TryComp<HardpointAnchorableOnlyComponent>(uid, out var gun) ||
                EntityManager.IsQueuedForDeletion(uid) || TerminatingOrDeleted(uid) ||
                MetaData(uid).EntityPrototype is not { } proto || !StoredHardpoint.CanStore(proto, Factory))
                continue;

            var xform = Transform(uid);
            if (xform.ParentUid != grid)
                continue;

            _gunsOnPad++;
            if (xform.Anchored || gun.anchoredTo != null)
                _anchoredGuns++;
            else if (_drydock.CapturePadGun(grid, uid, out var candidate))
                _padGuns[uid] = candidate;
            else
                _gunBlocker ??= Loc.GetString(_drydock.SupplyBlocker(uid), ("name", proto.Name));
        }
    }

    private bool IsUnloaded(EntityUid uid, TransformComponent xform)
    {
        if (TryComp<BallisticAmmoProviderComponent>(uid, out var ammo) && ammo.Count > 0)
            return false;

        if (xform.ChildCount == 0)
            return true;

        BaseContainer? actions = null;
        if (TryComp<ContainerManagerComponent>(uid, out var manager))
            manager.Containers.TryGetValue(ActionsContainerComponent.ContainerId, out actions);

        var children = xform.ChildEnumerator;
        while (children.MoveNext(out var child))
        {
            if (actions?.Contains(child) == true)
                continue;
            if (!HasComp<AudioComponent>(child) || Transform(child).ChildCount != 0 ||
                (MetaData(child).Flags & MetaDataFlags.InContainer) != 0)
                return false;
        }
        return true;
    }

    private void UpdateGunStock(Entity<StrategicResourcePadConsoleComponent> console, EntityUid grid)
    {
        TryComp<DrydockComponent>(grid, out var dock);
        var outpost = Comp<StrategicOutpostComponent>(grid);
        var incoming = new List<PadSupply>();
        string? blocker = null;
        if (dock != null)
            FindPadSupplies(grid, incoming, out blocker);
        var ready = new Dictionary<EntityUid, PadGun>(_padGuns);
        var removed = (int) Math.Min(int.MaxValue, ready.Values.Sum(gun => (long) (gun.Removed?.Count ?? 0)));
        foreach (var actor in _ui.GetActors(console.Owner, StrategicResourcePadUiKey.Key))
        {
            var (company, personal) = dock == null || _linkedPads.Count == 0 || !_drydock.CanOperateStock(console.Owner, actor, grid)
                ? default : _drydock.GetGunStocks(grid, dock, actor);
            var companyRack = company == null ? null : _drydock.GetRack(company);
            var personalRack = personal == null ? null : _drydock.GetRack(personal);
            var revision = Guid.Empty;
            if (dock != null && (company != null || personal != null))
            {
                revision = Guid.NewGuid();
                _gunViews[(console.Owner, actor)] = new PadView(revision, grid, dock, outpost, outpost.Owner?.Id,
                    ActorCompany(actor), company, personal, companyRack, personalRack, ready, incoming, _linkedPads,
                    Transform(console.Owner).Coordinates, Comp<ActorComponent>(actor).PlayerSession);
            }
            else
                _gunViews.Remove((console.Owner, actor));
            _ui.ServerSendUiMessage(console.Owner, StrategicResourcePadUiKey.Key, new StrategicGunStockMessage
            {
                Revision = revision,
                OnPad = _gunsOnPad,
                Ready = ready.Count,
                Anchored = _anchoredGuns,
                GunBlocker = _gunBlocker,
                AmmoOnGuns = removed,
                MaxCompany = dock?.MaxCompanyGuns ?? 0,
                MaxPersonal = dock?.MaxPersonalGuns ?? 0,
                Company = company == null ? null : new(company),
                Personal = personal == null ? null : new(personal),
                CompanyGuns = _drydock.GunLabels(companyRack),
                PersonalGuns = _drydock.GunLabels(personalRack),
                Incoming = personalRack == null ? new() : SupplyLabels(incoming.Select(x => x.Entry)),
                CompanySupplyCount = companyRack?.SupplyCount,
                PersonalSupplies = personalRack == null ? null : SupplyLabels(DrydockSystem.StockEntries(personalRack)),
                SupplyBlocker = companyRack == null && personalRack == null ? null : blocker,
            }, actor);
        }
    }

    private void OnGunTransfer(Entity<StrategicResourcePadConsoleComponent> ent, ref StrategicGunTransferMessage args)
    {
        if (!_ui.IsUiOpen(ent.Owner, StrategicResourcePadUiKey.Key, args.Actor))
            return;
        var error = TransferGun(ent, args);
        _audit.Add(LogType.Action, $"{ToPrettyString(args.Actor)} gun transfer at {ToPrettyString(ent.Owner)}: personal={args.Personal}, withdraw={args.Withdraw != null}, result={error ?? "success"}");
        if (error != null)
            _popup.PopupEntity(Loc.GetString(error), ent.Owner, args.Actor);
        else
            _audio.PlayPvs(ApproveSound, ent.Owner);
        UpdateUi(ent);
    }

    private string? TransferGun(Entity<StrategicResourcePadConsoleComponent> console, StrategicGunTransferMessage args)
    {
        if (!_gunViews.Remove((console.Owner, args.Actor), out var view) || view.Revision != args.Revision ||
            !CurrentPadView(console.Owner, args.Actor, view) ||
            (args.Personal ? view.PersonalStock : view.CompanyStock) is not { } stock)
            return "strategic-supplies-changed";
        var rack = args.Personal ? view.Personal : view.Company;
        var grid = view.Grid;
        if (args.Withdraw is not { } id)
        {
            if (rack == null)
                return "drydock-storage-unavailable";
            var limit = DrydockSystem.SupplyLimit(view.Dock, args.Personal);
            return _drydock.StorePadGuns(grid, stock, rack, limit, view.Ready, () =>
            {
                if (!CurrentPadView(console.Owner, args.Actor, view) || limit != DrydockSystem.SupplyLimit(view.Dock, args.Personal))
                    return null;
                ScanPads(console, grid, view);
                return _padGuns;
            });
        }

        var index = -1;
        if (rack != null)
        {
            if (id.Length is 0 or > 9 || !int.TryParse(id, NumberStyles.None, CultureInfo.InvariantCulture, out index))
                return "strategic-guns-missing";
        }
        else if (!stock.ContainsKey(id) || !_protos.TryIndex<EntityPrototype>(id, out var proto) || !StoredHardpoint.CanStore(proto, Factory))
            return "strategic-guns-missing";

        foreach (var (pad, position) in view.Pads)
        {
            if (!ClearSupplyPad(pad, null))
                continue;
            bool Authorized(EntityUid pending) => CurrentPadView(console.Owner, args.Actor, view) && ClearSupplyPad(pad, pending);
            if (rack != null)
                return _drydock.TryWithdrawPadGun(grid, stock, rack, index, position, Authorized) ? null : "strategic-guns-missing";

            var gun = SpawnAttachedTo(id, position);
            _transform.Unanchor(gun);
            if (_slots.TryGetSlot(gun, "gun_magazine", out var slot) && slot.Item is { } magazine)
                Del(magazine);
            if (TryComp<BallisticAmmoProviderComponent>(gun, out var ballistic))
                _gun.SetBallisticUnspawned((gun, ballistic), 0);
            if (!IsUnloaded(gun, Transform(gun)) || !Authorized(gun) || !DrydockSystem.TakeGun(stock, id))
            {
                Del(gun);
                return "strategic-guns-missing";
            }
            return null;
        }
        return "strategic-guns-pad-blocked";
    }
}
