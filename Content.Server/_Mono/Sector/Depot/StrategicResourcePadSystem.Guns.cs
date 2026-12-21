using System.Linq;
using Content.Server._Mono.Sector.Drydock;
using Content.Shared._Crescent.Hardpoints;
using Content.Shared._Mono.Sector.Components;
using Content.Shared._Mono.Sector.Drydock;
using Content.Shared._Mono.Sector.UI;
using Content.Shared.Actions;
using Content.Shared.Containers.ItemSlots;
using Content.Shared.Mobs.Components;
using Content.Shared.Weapons.Ranged.Components;
using Content.Shared.Weapons.Ranged.Systems;
using Robust.Shared.Audio.Components;
using Robust.Shared.Containers;
using Robust.Shared.Prototypes;

namespace Content.Server._Mono.Sector.Depot;

public sealed partial class StrategicResourcePadSystem
{
    [Dependency] private DrydockSystem _drydock = default!;
    [Dependency] private SharedTransformSystem _transform = default!;
    [Dependency] private SharedGunSystem _gun = default!;
    [Dependency] private ItemSlotsSystem _slots = default!;

    private sealed record PadView(Guid Revision, LoadingRack? Company, LoadingRack? Personal, HashSet<EntityUid> Ready);
    private Dictionary<(EntityUid, EntityUid), PadView> _gunViews = new();
    private Dictionary<EntityUid, string> _padGuns = new();

    private void OnPadClosed(Entity<StrategicResourcePadConsoleComponent> ent, ref BoundUIClosedEvent args)
        => _gunViews.Remove((ent.Owner, args.Actor));

    private int _gunsOnPad;
    private int _anchoredGuns;

    private void ScanPads(Entity<StrategicResourcePadConsoleComponent> console, EntityUid grid)
    {
        _setEnts.Clear();
        _padGuns.Clear();
        _gunsOnPad = 0;
        _anchoredGuns = 0;
        foreach (var pad in GetPads(console, grid))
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
            else if (IsUnloaded(uid, xform))
                _padGuns[uid] = proto.ID;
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
        foreach (var actor in _ui.GetActors(console.Owner, StrategicResourcePadUiKey.Key))
        {
            var (company, personal) = dock == null ? default : _drydock.GetGunStocks(grid, dock, actor);
            var view = new PadView(Guid.NewGuid(), company == null ? null : _drydock.GetRack(company),
                personal == null ? null : _drydock.GetRack(personal), new(_padGuns.Keys));
            _gunViews[(console.Owner, actor)] = view;
            _ui.ServerSendUiMessage(console.Owner, StrategicResourcePadUiKey.Key, new StrategicGunStockMessage
            {
                Revision = view.Revision,
                OnPad = _gunsOnPad,
                Ready = _padGuns.Count,
                Anchored = _anchoredGuns,
                MaxCompany = dock?.MaxCompanyGuns ?? 0,
                MaxPersonal = dock?.MaxPersonalGuns ?? 0,
                Company = company == null ? null : new(company),
                Personal = personal == null ? null : new(personal),
            }, actor);
        }
    }

    private void OnGunTransfer(Entity<StrategicResourcePadConsoleComponent> ent, ref StrategicGunTransferMessage args)
    {
        if (!_ui.IsUiOpen(ent.Owner, StrategicResourcePadUiKey.Key, args.Actor) ||
            !_depot.TryGetOutpostFromMachine(ent.Owner, out var grid, out _) ||
            !TryComp<DrydockComponent>(grid, out var dock))
            return;

        var stocks = _drydock.GetGunStocks(grid, dock, args.Actor);
        if ((args.Personal ? stocks.Personal : stocks.Company) is not { } stock)
        {
            _popup.PopupEntity(Loc.GetString("drydock-not-owner"), ent.Owner, args.Actor);
            return;
        }

        if (!_gunViews.Remove((ent.Owner, args.Actor), out var view) || view.Revision != args.Revision ||
            !ReferenceEquals(args.Personal ? view.Personal : view.Company, _drydock.GetRack(stock)))
        {
            UpdateUi(ent);
            return;
        }
        var limit = args.Personal ? dock.MaxPersonalGuns : dock.MaxCompanyGuns;
        var error = args.Withdraw is { } id
            ? WithdrawGun(ent, grid, stock, id)
            : StoreGuns(ent, grid, stock, limit, view.Ready);
        if (error != null)
            _popup.PopupEntity(Loc.GetString(error), ent.Owner, args.Actor);
        else
            _audio.PlayPvs(ApproveSound, ent.Owner);
        UpdateUi(ent);
    }

    private string? StoreGuns(Entity<StrategicResourcePadConsoleComponent> console, EntityUid grid, Dictionary<string, int> stock, int limit, HashSet<EntityUid> ready)
    {
        ScanPads(console, grid);
        if (_padGuns.Count == 0 || !ready.SetEquals(_padGuns.Keys))
            return "strategic-guns-none";
        if (_padGuns.Count > limit - stock.Values.Sum())
            return "strategic-guns-full";

        return _drydock.TryStorePadGuns(stock, _padGuns) ? null : "drydock-storage-unavailable";
    }

    private string? WithdrawGun(Entity<StrategicResourcePadConsoleComponent> console, EntityUid grid, Dictionary<string, int> stock, string id)
    {
        if (!stock.ContainsKey(id) || !_protos.TryIndex<EntityPrototype>(id, out var proto) || !StoredHardpoint.CanStore(proto, Factory))
            return "strategic-guns-missing";

        foreach (var pad in GetPads(console, grid))
        {
            _setEnts.Clear();
            _lookup.GetEntitiesIntersecting(pad, _setEnts, LookupFlags.Uncontained);
            if (_setEnts.Any(uid => HasComp<HardpointAnchorableOnlyComponent>(uid) || HasComp<HardpointComponent>(uid) || HasComp<MobStateComponent>(uid)))
                continue;

            if (_drydock.GetRack(stock) is { } rack)
                return _drydock.TryWithdrawPadGun(stock, rack, id, Transform(pad).Coordinates) ? null : "strategic-guns-missing";

            var gun = SpawnAttachedTo(id, Transform(pad).Coordinates);
            _transform.Unanchor(gun);
            if (_slots.TryGetSlot(gun, "gun_magazine", out var slot) && slot.Item is { } magazine)
                Del(magazine);
            if (TryComp<BallisticAmmoProviderComponent>(gun, out var ballistic))
                _gun.SetBallisticUnspawned((gun, ballistic), 0);
            if (!IsUnloaded(gun, Transform(gun)) || !DrydockSystem.TakeGun(stock, id))
            {
                Del(gun);
                return "strategic-guns-missing";
            }
            return null;
        }
        return "strategic-guns-pad-blocked";
    }
}
