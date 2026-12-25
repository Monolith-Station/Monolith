using System.Diagnostics.CodeAnalysis;
using Content.Server._Mono.Grid;
using Content.Server._Mono.Sector.Depot;
using Content.Server._NF.Bank;
using Content.Server._NF.Shipyard.Systems;
using Content.Server.Popups;
using Content.Server.Shuttles.Systems;
using Content.Server.Station.Systems;
using Content.Shared._Mono.Sector.Components;
using Content.Shared._Mono.Sector.Drydock;
using Content.Shared._Mono.ShipRepair;
using Content.Shared._Mono.ShipRepair.Components;
using Content.Shared.Containers.ItemSlots;
using Content.Shared.Hands.EntitySystems;
using Robust.Server.GameObjects;
using Robust.Shared.Audio.Systems;
using Robust.Shared.Prototypes;
using Robust.Shared.Timing;

namespace Content.Server._Mono.Sector.Drydock;

public sealed partial class DrydockSystem : EntitySystem
{
    [Dependency] private IPrototypeManager _prototypes = default!;
    [Dependency] private StrategicDepotSystem _depot = default!;
    [Dependency] private ShipyardSystem _shipyard = default!;
    [Dependency] private MetaDataSystem _meta = default!;
    [Dependency] private UserInterfaceSystem _ui = default!;
    [Dependency] private PopupSystem _popup = default!;
    [Dependency] private StationSystem _station = default!;
    [Dependency] private IGameTiming _timing = default!;
    [Dependency] private DockingSystem _docking = default!;
    [Dependency] private MapSystem _map = default!;
    [Dependency] private ItemSlotsSystem _slots = default!;
    [Dependency] private SharedAudioSystem _audio = default!;
    [Dependency] private GridModifierSystem _gridModifiers = default!;
    [Dependency] private BankSystem _bank = default!;
    [Dependency] private SharedHandsSystem _hands = default!;

    private HashSet<EntityUid> _busyDocks = [];
    private TimeSpan _nextUiRefresh;

    public override void Initialize()
    {
        base.Initialize();
        _prototypes.PrototypesReloaded += _ =>
        {
            _loadingHosts.Clear();
            _supplyCatalog = null;
            _loadingViews.Clear();
            _legacyViews.Clear();
        };
        SubscribeLocalEvent<ShipRepairableComponent, ShipRepairStoreQueryEvent>(OnRepairSnapshot);
        SubscribeLocalEvent<DrydockTerminalComponent, ComponentInit>(OnTerminalInit);
        SubscribeLocalEvent<DrydockTerminalComponent, ComponentRemove>(OnTerminalRemove);
        SubscribeLocalEvent<DrydockTerminalComponent, AnchorStateChangedEvent>(OnTerminalAnchor);

        Subs.BuiEvents<DrydockTerminalComponent>(DrydockUiKey.Key,
            subs =>
        {
            subs.Event<BoundUIOpenedEvent>(OnOpened);
            subs.Event<DrydockDepositMessage>(OnDeposit);
            subs.Event<DrydockLaunchMessage>(OnLaunch);
            subs.Event<DrydockDestroyMessage>(OnDestroyShip);
            subs.Event<DrydockRenameMessage>(OnRename);
            subs.Event<DrydockExpediteMessage>(OnExpedite);
            subs.Event<DrydockSecurityMessage>(OnSecurity);
            subs.Event<DrydockRefitMessage>(OnRefit);
            subs.Event<DrydockUnloadMessage>(OnUnload);
            subs.Event<BoundUIClosedEvent>(OnLoadingClosed);
            subs.Event<DrydockQuoteRequest>(OnQuote);
            subs.Event<DrydockConfirmMessage>(OnConfirmLoading);
        });
    }

    private void OnTerminalInit(Entity<DrydockTerminalComponent> ent, ref ComponentInit args)
    {
        _slots.AddItemSlot(ent.Owner, DrydockTerminalComponent.TargetIdSlotId, ent.Comp.TargetIdSlot);
    }

    private void OnTerminalRemove(Entity<DrydockTerminalComponent> ent, ref ComponentRemove args)
    {
        _legacyViews.Remove(ent.Owner);
        _slots.RemoveItemSlot(ent.Owner, ent.Comp.TargetIdSlot);
    }

    public override void Update(float frameTime)
    {
        base.Update(frameTime);

        var query = EntityQueryEnumerator<DrydockComponent, StrategicOutpostComponent>();
        while (query.MoveNext(out var uid, out var drydock, out var outpost))
        {
            TickRepairs(uid, drydock, outpost, frameTime);
            TickHullUpkeep(uid, drydock, outpost);
        }

        if (_timing.CurTime < _nextUiRefresh)
            return;

        _nextUiRefresh = _timing.CurTime + TimeSpan.FromSeconds(0.5);
        RefreshOpenUis();
    }

    private bool TryResolveDrydock(EntityUid terminal, out EntityUid drydockUid, [NotNullWhen(true)] out DrydockComponent? drydock)
    {
        drydockUid = default;
        drydock = null;

        var xform = Transform(terminal);
        var grid = xform.GridUid;
        if (grid == null || !_depot.EquipmentInService(terminal, xform) || !_replacements.MatchesSite(terminal, grid.Value))
            return false;

        if (!TryComp(grid.Value, out DrydockComponent? comp))
            return false;

        drydockUid = grid.Value;
        drydock = comp;
        return true;
    }
}
