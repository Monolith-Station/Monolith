using Content.Server._Mono.Maintenance;
using Content.Server._Mono.Sector.Depot;
using Content.Server.Power.Components;
using Content.Shared._Mono.Sector.Components;
using Content.Shared._Mono.Sector.Persistence;
using Content.Shared._Mono.SlotMachine;
using Content.Shared.Access.Components;
using Content.Shared.Access.Systems;
using Content.Shared.ActionBlocker;
using Content.Shared.Cargo.Components;
using Content.Shared.Database;
using Content.Shared.DeviceNetwork.Components;
using Content.Shared.Interaction;
using Content.Shared.UserInterface;
using Robust.Server.GameObjects;
using Robust.Shared.Map.Components;
using Robust.Shared.Player;
using Robust.Shared.Prototypes;

namespace Content.Server._Mono.SlotMachine;

public sealed partial class SlotMachineSystem
{
    [Dependency] private StrategicDepotSystem _depot = default!;
    [Dependency] private MachineMaintenanceSystem _maintenance = default!;
    [Dependency] private ActionBlockerSystem _blocker = default!;
    [Dependency] private SharedInteractionSystem _interaction = default!;
    [Dependency] private AccessReaderSystem _access = default!;
    [Dependency] private IPrototypeManager _prototypes = default!;
    [Dependency] private MapSystem _map = default!;

    private const CasinoConsoleUiKey CasinoKey = CasinoConsoleUiKey.Key;
    private const int PageSize = CasinoPageMessage.PageSize;

    private void InitializeCasino()
    {
        Subs.BuiEvents<CasinoConsoleComponent>(CasinoKey, subs =>
        {
            subs.Event<BoundUIOpenedEvent>(OnCasinoOpened);
            subs.Event<BoundUIClosedEvent>(OnCasinoClosed);
            subs.Event<CasinoRefreshMessage>(OnCasinoRefresh);
            subs.Event<CasinoApplyMessage>(OnCasinoApply);
            subs.Event<CasinoPolicyMessage>(OnCasinoPolicy);
            subs.Event<CasinoTransferMessage>(OnCasinoTransfer);
        });
        SubscribeLocalEvent<CashComponent, BoundUserInterfaceMessageAttempt>(OnCashUiAttempt);
        SubscribeLocalEvent<SlotMachineComponent, AnchorStateChangedEvent>(OnCabinetAnchor);
        SubscribeLocalEvent<CasinoConsoleComponent, AnchorStateChangedEvent>(OnConsoleAnchor);
    }

    private void OnCabinetAnchor(Entity<SlotMachineComponent> ent, ref AnchorStateChangedEvent args)
    {
        CloseReserve(ent.Owner);
        _prying.Remove(ent.Owner);
        ent.Comp.CasinoRevision++;
        ent.Comp.CasinoView = null;
        if (!args.Anchored && ent.Comp.CasinoOutpost != null)
            ent.Comp.CasinoCompany = null;
    }

    private void OnConsoleAnchor(Entity<CasinoConsoleComponent> ent, ref AnchorStateChangedEvent args)
    {
        if (ent.Comp.Operator is { } actor)
            _ui.CloseUi(ent.Owner, CasinoKey, actor);
    }

    private bool CanUseCasinoMachine(EntityUid uid, EntityUid actor)
    {
        if (!HasComp<ApcPowerReceiverComponent>(uid) || !_maintenance.HasPower(uid) ||
            !_blocker.CanComplexInteract(actor) || !_blocker.CanInteract(actor, uid) ||
            !_interaction.InRangeUnobstructed(actor, uid))
            return false;

        if (!TryComp<AccessReaderComponent>(uid, out var reader) || !reader.Enabled)
            return true;

        var items = _access.FindPotentialAccessItems(actor);
        var tags = _access.FindAccessTags(actor, items);
        _access.FindStationRecordKeys(actor, out var keys, items);
        return _access.IsAllowed(tags, keys, uid, reader);
    }

    private bool TryCasinoAccess(Entity<CasinoConsoleComponent> ent, EntityUid actor, bool opening,
        out MapGridComponent grid, out int[] bets)
    {
        grid = default!;
        bets = [];
        if (TerminatingOrDeleted(ent.Owner) || EntityManager.IsQueuedForDeletion(ent.Owner) ||
            TerminatingOrDeleted(actor) || EntityManager.IsQueuedForDeletion(actor) ||
            !TryComp<ActorComponent>(actor, out var user) || user.PlayerSession.AttachedEntity != actor ||
            !_ui.IsUiOpen(ent.Owner, CasinoKey, actor) ||
            !TryComp<ActivatableUIComponent>(ent.Owner, out var ui) || ui.CurrentSingleUser != actor ||
            !Transform(ent).Anchored || !CanUseCasinoMachine(ent.Owner, actor) ||
            !_depot.TryGetOutpostFromMachine(ent.Owner, out var uid, out var outpost) ||
            Transform(ent).ParentUid != uid || Transform(actor).GridUid != uid ||
            TerminatingOrDeleted(uid) || EntityManager.IsQueuedForDeletion(uid) || !TryComp<MapGridComponent>(uid, out var map) ||
            !TryComp<PersistentPoiComponent>(uid, out var poi) || !poi.ReadyToSave || !poi.PersistGrid ||
            string.IsNullOrWhiteSpace(poi.PersistenceKey) ||
            !ControlledCasino(outpost) || !_depot.TryGetActorCompany(actor, out var company) ||
            outpost.Owner != company || !_prototypes.TryIndex(ent.Comp.Cabinet, out var prototype) ||
            !prototype.TryComp<SlotMachineComponent>(out var defaults, Factory) || defaults.Bets.Length != 4)
            return false;

        if (opening)
        {
            ent.Comp.Operator = actor;
            ent.Comp.Session = user.PlayerSession;
            ent.Comp.Position = Transform(ent).Coordinates;
            ent.Comp.Grid = uid;
            ent.Comp.Site = outpost;
            ent.Comp.ControlRevision = outpost.ControlRevision;
            ent.Comp.Company = company.Id;
            ent.Comp.Outpost = poi.PersistenceKey;
        }
        else if (ent.Comp.Operator != actor || !ReferenceEquals(ent.Comp.Session, user.PlayerSession) ||
                 ent.Comp.Position != Transform(ent).Coordinates || ent.Comp.Grid != uid ||
                 !ReferenceEquals(ent.Comp.Site, outpost) || ent.Comp.ControlRevision != outpost.ControlRevision ||
                 ent.Comp.Company != company.Id || ent.Comp.Outpost != poi.PersistenceKey)
            return false;

        grid = map;
        bets = defaults.Bets;
        return true;
    }

    private void OnCasinoOpened(Entity<CasinoConsoleComponent> ent, ref BoundUIOpenedEvent args)
    {
        if (!TryCasinoAccess(ent, args.Actor, true, out _, out _))
        {
            DenyCasinoAccess(ent, args.Actor);
            return;
        }

        ent.Comp.Revision = Guid.Empty;
        ent.Comp.Cabinets.Clear();
        ent.Comp.NextRefresh = TimeSpan.Zero;
        ent.Comp.Page = 0;
        _ui.SetUiState(ent.Owner, CasinoKey, new CasinoConsoleOpenState());
    }

    private void OnCasinoClosed(Entity<CasinoConsoleComponent> ent, ref BoundUIClosedEvent args)
    {
        if (ent.Comp.Operator != args.Actor)
            return;

        _ui.SetUiState(ent.Owner, CasinoKey, null);
        ent.Comp.Operator = null;
        ent.Comp.Session = null;
        ent.Comp.Site = null;
        ent.Comp.Revision = Guid.Empty;
        ent.Comp.Cabinets.Clear();
    }

    private void DenyCasinoAccess(Entity<CasinoConsoleComponent> ent, EntityUid actor)
    {
        _admin.Add(LogType.Action, LogImpact.Low,
            $"{ToPrettyString(actor):actor} was denied casino management at {ToPrettyString(ent)}");
        _popup.PopupEntity(Loc.GetString("casino-access-denied"), ent.Owner, actor);
        _ui.CloseUi(ent.Owner, CasinoKey, actor);
    }

    private void OnCasinoRefresh(Entity<CasinoConsoleComponent> ent, ref CasinoRefreshMessage args)
    {
        if (args.Delta is < -1 or > 1 || args.Revision != ent.Comp.Revision || _timing.CurTime < ent.Comp.NextRefresh)
            return;

        if (!TryCasinoAccess(ent, args.Actor, false, out var grid, out var bets))
        {
            DenyCasinoAccess(ent, args.Actor);
            return;
        }

        SendCasinoPage(ent, args.Actor, grid, bets, ent.Comp.Page + args.Delta,
            args.Delta == 0 && args.Revision != Guid.Empty);
    }

    private bool OnCasinoGrid(CasinoConsoleComponent console, EntityUid uid, TransformComponent transform)
    {
        return transform.Anchored && transform.GridUid == console.Grid && transform.ParentUid == console.Grid &&
               !TerminatingOrDeleted(uid) && !EntityManager.IsQueuedForDeletion(uid) &&
               MetaData(uid).EntityPrototype?.ID == console.Cabinet.Id;
    }

    private bool CabinetInUse(EntityUid uid)
    {
        return HasComp<SpinningSlotMachineComponent>(uid) || _ui.IsUiOpen(uid, Key) ||
               _operators.ContainsKey(uid) || ConstructionBusy(uid) ||
               !TryComp<ActivatableUIComponent>(uid, out var active) || active.CurrentSingleUser != null ||
               !_slots.TryGetSlot(uid, SlotMachineComponent.CashSlot, out var slot) || slot.Item != null;
    }

    private static byte BetMask(int[] bets, SlotMachineComponent machine)
    {
        var mask = 0;
        for (var i = 0; i < bets.Length; i++)
        {
            if (Array.IndexOf(machine.Bets, bets[i]) >= 0)
                mask |= 1 << i;
        }

        return (byte) mask;
    }

    private void SendCasinoPage(Entity<CasinoConsoleComponent> ent, EntityUid actor, MapGridComponent grid,
        int[] bets, int page, bool refreshed = false)
    {
        var console = ent.Comp;
        var outpost = Comp<StrategicOutpostComponent>(console.Grid);
        var house = GetCasinoHouse(console.Grid, outpost);
        var machines = new List<(EntityUid Uid, SlotMachineComponent Machine, Vector2i Tile)>();
        var query = EntityQueryEnumerator<SlotMachineComponent, TransformComponent>();
        while (query.MoveNext(out var uid, out var machine, out var transform))
        {
            if (OnCasinoGrid(console, uid, transform))
                machines.Add((uid, machine, _map.LocalToTile(console.Grid, grid, transform.Coordinates)));
        }

        machines.Sort(static (a, b) =>
        {
            var y = b.Tile.Y.CompareTo(a.Tile.Y);
            if (y != 0)
                return y;
            var x = a.Tile.X.CompareTo(b.Tile.X);
            return x != 0 ? x : a.Uid.CompareTo(b.Uid);
        });

        var pages = Math.Max(1, (machines.Count + PageSize - 1) / PageSize);
        console.Page = Math.Clamp(page, 0, pages - 1);
        console.NextRefresh = _timing.CurTime + TimeSpan.FromMilliseconds(250);
        console.Revision = Guid.NewGuid();
        console.Cabinets.Clear();
        var start = console.Page * PageSize;
        var rows = new CasinoCabinet[Math.Min(PageSize, machines.Count - start)];
        for (var i = 0; i < rows.Length; i++)
        {
            var (uid, machine, tile) = machines[start + i];
            var mask = BetMask(bets, machine);
            var busy = CabinetInUse(uid) || Funded(uid);
            console.Cabinets.Add((uid, machine.CasinoRevision, tile, mask, busy));
            var active = machine.CasinoOutpost == console.Outpost && machine.CasinoCompany == console.Company;
            var address = CompOrNull<DeviceNetworkComponent>(uid)?.Address;
            rows[i] = new CasinoCabinet(address, mask, busy, machine.Managed, active);
        }

        console.HouseRevision = house.Revision;
        console.PolicyRevision = house.PolicyRevision;
        console.Treasury = outpost.Balance;
        _ui.ServerSendUiMessage(ent.Owner, CasinoKey, new CasinoPageMessage
        {
            Revision = console.Revision,
            Refreshed = refreshed,
            Treasury = outpost.Balance,
            House = house.Balance,
            Policy = house.Policy,
            Page = console.Page,
            Pages = pages,
            Bets = bets,
            Cabinets = rows,
        }, actor);
    }

    private void OnCasinoApply(Entity<CasinoConsoleComponent> ent, ref CasinoApplyMessage args)
    {
        if (!TryCasinoAccess(ent, args.Actor, false, out var grid, out var bets))
        {
            DenyCasinoAccess(ent, args.Actor);
            return;
        }

        var console = ent.Comp;
        if (args.Revision == Guid.Empty || args.Revision != console.Revision ||
            !TryComp<CasinoHouseComponent>(console.Grid, out var house) || house.Company != console.Company ||
            house.OwnershipRevision != console.Site?.OwnershipRevision || house.PolicyRevision != console.PolicyRevision ||
            args.Index < 0 || args.Index >= console.Cabinets.Count ||
            args.Mask == 0 || args.Mask >= 1 << bets.Length || !args.Managed && args.Mask != (1 << bets.Length) - 1)
        {
            _admin.Add(LogType.Action, LogImpact.Low,
                $"{ToPrettyString(args.Actor):actor} submitted an invalid or stale casino selection at {ToPrettyString(ent)}");
            _popup.PopupEntity(Loc.GetString("casino-stale"), ent.Owner, args.Actor);
            return;
        }

        var row = console.Cabinets[args.Index];
        var uid = row.Uid;
        if (row.Busy || !TryComp<SlotMachineComponent>(uid, out var machine) ||
            machine.CasinoRevision != row.Revision || !TryComp<TransformComponent>(uid, out var transform) ||
            !OnCasinoGrid(console, uid, transform) || _map.LocalToTile(console.Grid, grid, transform.Coordinates) != row.Tile ||
            row.Mask != BetMask(bets, machine) || CabinetInUse(uid) || Funded(uid) ||
            (machine.CasinoOutpost == console.Outpost && machine.CasinoCompany == console.Company
                ? args.Managed && row.Mask == args.Mask
                : !args.Managed))
        {
            _admin.Add(LogType.Action, LogImpact.Low,
                $"{ToPrettyString(args.Actor):actor} couldn't change bets at cabinet {uid} (busy or stale selection)");
            _popup.PopupEntity(Loc.GetString("casino-stale"), ent.Owner, args.Actor);
            return;
        }

        var enabled = new List<int>(bets.Length);
        for (var i = 0; i < bets.Length; i++)
        {
            if ((args.Mask & (1 << i)) != 0)
                enabled.Add(bets[i]);
        }

        var previous = machine.Bets;
        machine.CasinoOutpost = args.Managed ? console.Outpost : null;
        machine.CasinoCompany = args.Managed ? console.Company : null;
        machine.Bets = enabled.ToArray();
        machine.CasinoRevision++;
        _admin.Add(LogType.Action, LogImpact.Medium,
            $"{ToPrettyString(args.Actor):actor} set managed={args.Managed} at {ToPrettyString(uid)} on {ToPrettyString(console.Grid)}, bets [{string.Join(", ", previous)}] to [{string.Join(", ", enabled)}] via {ToPrettyString(ent)}");
        _popup.PopupEntity(Loc.GetString("casino-saved"), ent.Owner, args.Actor);
        SendCasinoPage(ent, args.Actor, grid, bets, console.Page);
    }
}
