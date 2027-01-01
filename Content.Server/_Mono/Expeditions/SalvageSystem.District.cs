using System.Numerics;
using Content.Server._Mono.Expeditions;
using Content.Server.Power.EntitySystems;
using Content.Server.Salvage.Expeditions;
using Content.Server.Shuttles.Components;
using Content.Shared._Mono.Expeditions;
using Content.Shared.Chat;
using Content.Shared.Humanoid;
using Content.Shared.Mind.Components;
using Content.Shared.Mobs.Components;
using Content.Shared.Parallax.Biomes;
using Content.Shared.Popups;
using Content.Shared.Salvage.Expeditions;
using Content.Shared.Shuttles.Components;
using Content.Shared.Station.Components;
using Robust.Shared.Map.Components;
using Robust.Shared.Player;
using Robust.Shared.Prototypes;
using Robust.Shared.Random;

namespace Content.Server.Salvage;

[RegisterComponent]
public sealed partial class SharedDistrictComponent : Component
{
    public SharedDistrictDunGen Settings = default!;
    public DistrictChart Chart = default!;
    public Dictionary<EntityUid, TimeSpan> NextChartRequest = new();
    public DistrictLayout Layout;
    public Vector2 Center;
    public int Radius;
    public TimeSpan Deadline;
    public TimeSpan BoardingEnds;
    public bool Warned;
    public bool Closed;
    public DistrictOrders Orders;
    public Dictionary<DistrictOrders, EntityUid> Objectives = new();
    internal Dictionary<DistrictOrders, DistrictContract> Contracts = new();
    public DistrictOrders LateOrder;
    public TimeSpan FreightDue;
    public List<EntProtoId> Reinforcements = new();
    public DistrictRelief? Relief;
    public HashSet<EntityUid> Arrivals = new();
    public Dictionary<EntityUid, TimeSpan> NextDistress = new();
    public Dictionary<EntityUid, EntityUid> Passengers = new();
}

public sealed partial class SalvageSystem
{
    private EntityUid? _district;
    private TimeSpan _nextDistrictCheck;
    private TimeSpan _nextDistrictOpening;
    private int _lastDistrictArrivals;

    internal bool CanOpenDistrict(EntityUid map)
    {
        return TryComp<MapComponent>(map, out var world) && world.MapId != _gameTicker.DefaultMap &&
            HasComp<BiomeComponent>(map) && !HasComp<SalvageExpeditionComponent>(map) &&
            !HasComp<SharedDistrictComponent>(map) && !HasComp<FTLDestinationComponent>(map) &&
            (map == _preparingDistrict || _district == null && _preparingDistrict == null &&
                _timing.CurTime >= _nextDistrictOpening);
    }

    internal void OpenDistrict(EntityUid map, SharedDistrictDunGen settings, DistrictChart chart,
        Dictionary<DistrictOrders, DistrictContract> contracts)
    {
        var district = AddComp<SharedDistrictComponent>(map);
        district.Settings = settings;
        district.Chart = chart;
        district.Layout = chart.Layout;
        district.Center = chart.Origin;
        district.Radius = chart.Radius;
        district.Contracts = contracts;
        if (map != _preparingDistrict)
            StartDistrict(map, district);
    }

    private void StartDistrict(EntityUid map, SharedDistrictComponent district)
    {
        var settings = district.Settings;
        district.Deadline = _timing.CurTime + settings.Duration;
        district.Chart.Deadline = district.Deadline;
        district.Chart.MusicStart = district.Deadline - settings.MusicLead;
        district.Chart.CountdownMusic = _audio.ResolveSound(settings.CountdownMusic);
        district.Chart.MusicVolume = settings.CountdownMusic.Params.Volume;
        AddComp<DistrictChartComponent>(map).Chart = district.Chart;
        if (TryComp<DistrictStackComponent>(map, out var stack))
        {
            foreach (var floor in stack.Maps.Keys)
            {
                if (floor != map)
                    _mapSystem.SetPaused(floor, false);
            }
            EntityManager.System<DistrictWeatherSystem>().StartFronts(map, stack, district.Chart);
        }
        district.BoardingEnds = district.Deadline - settings.Startup - settings.Travel - settings.ExitMargin;
        district.FreightDue = _timing.CurTime + settings.FreightDelay;
        _district = map;
        _lastDistrictArrivals = 0;
        foreach (var order in district.Contracts.Keys)
        {
            if (district.Contracts.Count == 3 && (order & DistrictOrders.Warehouse) != 0)
                district.LateOrder = order;
            else
                IssueOrder(map, district, order);
        }
        _previousOrders = district.Orders | district.LateOrder;
        district.Reinforcements.AddRange(settings.Reinforcements);
        _random.Shuffle(district.Reinforcements);
        ScheduleReinforcements(district);
        RefreshDistrictConsoles();
    }

    private void ScheduleReinforcements(SharedDistrictComponent district)
    {
        if (district.Reinforcements.Count == 0)
            return;

        var window = district.Settings.ReinforcementSeconds;
        var next = _timing.CurTime + TimeSpan.FromSeconds(_random.Next(window.X, window.Y + 1));
        if (next < district.BoardingEnds)
            district.Relief = new DistrictRelief(next);
    }

    private void RecordArrival(SharedDistrictComponent district, EntityUid ship)
    {
        district.Arrivals.Add(ship);
        var passengers = AllEntityQuery<MobStateComponent, TransformComponent>();
        while (passengers.MoveNext(out var uid, out _, out var xform))
        {
            if (xform.GridUid == ship && (HasComp<HumanoidAppearanceComponent>(uid) || HasComp<ActorComponent>(uid) ||
                TryComp<MindContainerComponent>(uid, out var mind) && mind.HasMind))
                district.Passengers[uid] = ship;
        }
    }

    internal bool IsExpeditionMap(EntityUid? map) => HasComp<SalvageExpeditionComponent>(map) ||
        HasComp<SharedDistrictComponent>(map) || _district is { } root && InDistrict(map, root);

    private bool InDistrict(EntityUid? location, EntityUid root) => location == root ||
        location is { } level && TryComp<DistrictStackComponent>(root, out var stack) && stack.Maps.ContainsKey(level);

    private void WarnDistrictCrew(EntityUid ship, EntityUid map)
    {
        if (!TryComp<SharedDistrictComponent>(map, out var district))
            return;

        foreach (var (passenger, arrival) in district.Passengers)
        {
            if (arrival != ship || !TryComp<TransformComponent>(passenger, out var xform) ||
                !InDistrict(xform.MapUid, map) || xform.GridUid == ship)
                continue;

            var text = Loc.GetString("expedition-district-crew-ashore");
            _chat.ChatMessageToManyFiltered(Filter.BroadcastGrid(ship), ChatChannel.Radio, text, text, ship, false, true, null);
            return;
        }
    }

    private void RefreshDistrictConsoles(EntityUid? ship = null)
    {
        var consoles = EntityQueryEnumerator<SalvageExpeditionConsoleComponent, TransformComponent>();
        while (consoles.MoveNext(out var uid, out var console, out var xform))
        {
            if (ship == null || ship == xform.GridUid)
                UpdateConsole((uid, console));
        }
    }

    private bool DistrictOccupied(EntityUid map, SharedDistrictComponent district)
    {
        foreach (var flight in _districtFlights.Values)
        {
            if (!flight.Returning && flight.District == district)
                return true;
        }

        if (DistrictArrivalPending(map))
            return true;

        var grids = AllEntityQuery<MapGridComponent, TransformComponent>();
        while (grids.MoveNext(out var grid, out _, out var xform))
        {
            if (grid != xform.MapUid && InDistrict(xform.MapUid, map))
                return true;
        }

        foreach (var passenger in district.Passengers.Keys)
        {
            if (TryComp<TransformComponent>(passenger, out var transform) && InDistrict(transform.MapUid, map))
                return true;
        }

        var minds = AllEntityQuery<MindContainerComponent, TransformComponent>();
        while (minds.MoveNext(out var mind, out var mindXform))
        {
            if (mind.HasMind && InDistrict(mindXform.MapUid, map))
                return true;
        }

        var people = AllEntityQuery<HumanoidAppearanceComponent, TransformComponent>();
        while (people.MoveNext(out var uid, out _, out var personXform))
        {
            if (InDistrict(personXform.MapUid, map) && !HasComp<ExpeditionSoldierComponent>(uid))
                return true;
        }

        return false;
    }

    private void UpdateDistrict()
    {
        ClearRetiredDistricts();
        if (_timing.CurTime < _nextDistrictCheck)
            return;

        _nextDistrictCheck = _timing.CurTime + TimeSpan.FromSeconds(1);
        var retiring = EntityQueryEnumerator<SharedDistrictComponent>();
        while (retiring.MoveNext(out var old, out var previous))
        {
            if (old == _district || old == _preparingDistrict || previous.Deadline > _timing.CurTime)
                continue;

            ExpireDistrict(old);
        }

        if (_district is not { } map)
            return;

        if (!TryComp<SharedDistrictComponent>(map, out var district) || TerminatingOrDeleted(map))
        {
            _district = null;
            RefreshDistrictConsoles();
            return;
        }

        var left = district.Deadline - _timing.CurTime;
        if (left <= TimeSpan.Zero)
        {
            _lastDistrictArrivals = district.Arrivals.Count;
            _district = null;
            district.Closed = true;
            district.Orders = DistrictOrders.None;
            Announce(map, Loc.GetString("expedition-district-ended"));
            ExpireDistrict(map);
            RefreshDistrictConsoles();
            return;
        }

        UpdateOrders(map, district);
        if (district.Relief is { } relief && _timing.CurTime >= relief.Next && _timing.CurTime < district.BoardingEnds)
        {
            var report = EntityManager.System<ExpeditionSquadSystem>().Reinforce(map, district, relief);
            if (district.Relief == null)
            {
                district.Reinforcements.RemoveAt(district.Reinforcements.Count - 1);
                ScheduleReinforcements(district);
            }
            if (report != null)
                Announce(map, Loc.GetString(report));
        }

        var departure = district.Deadline - district.Settings.Startup;
        if (_timing.CurTime >= departure)
        {
            ReturnDistrictShips(map);
            if (_nextDistrictCheck > district.Deadline)
                _nextDistrictCheck = district.Deadline;
        }
        else if (_nextDistrictCheck > departure)
            _nextDistrictCheck = departure;

        if (_timing.CurTime >= district.BoardingEnds && !DistrictOccupied(map, district))
        {
            _nextDistrictOpening = district.Deadline;
            _lastDistrictArrivals = district.Arrivals.Count;
            _district = null;
            RetireDistrict(map);
            RefreshDistrictConsoles();
        }
        else if (!district.Closed && _timing.CurTime >= district.BoardingEnds)
        {
            district.Closed = true;
            Announce(map, Loc.GetString("expedition-district-extract"));
            RefreshDistrictConsoles();
        }
        else if (!district.Warned && !district.Closed && left <= TimeSpan.FromMinutes(5))
        {
            district.Warned = true;
            Announce(map, Loc.GetString("expedition-district-warning"));
        }
    }

    private DistrictTravel? DistrictOffer(EntityUid console, out EntityUid destination)
    {
        destination = default;
        var xform = Transform(console);
        if (xform.MapUid is not { } map || xform.GridUid is not { } ship || !HasComp<ShuttleComponent>(ship))
            return null;

        bool returning;
        if (TryComp<SharedDistrictComponent>(map, out var district))
        {
            if (district.Deadline <= _timing.CurTime || !_mapSystem.TryGetMap(_gameTicker.DefaultMap, out var home))
                return null;
            destination = home.Value;
            returning = true;
        }
        else
        {
            if (xform.MapID != _gameTicker.DefaultMap || _district is not { } active ||
                !TryComp(active, out district) || _timing.CurTime >= district.BoardingEnds ||
                !TryComp<SalvageExpeditionDataComponent>(_station.GetOwningStation(console), out var data) || data.Claimed)
                return null;
            destination = active;
            returning = false;
        }

        return new DistrictTravel(district.Deadline, district.BoardingEnds,
            district.Settings.Startup + district.Settings.Travel, returning, district.Layout);
    }

    private void OnDistrictConsoleOpened(EntityUid uid, SalvageExpeditionConsoleComponent console, BoundUIOpenedEvent args)
    {
        if (args.UiKey is SalvageConsoleUiKey.Expedition &&
            (_district != null || HasComp<SharedDistrictComponent>(Transform(uid).MapUid) || DistrictBalance(Transform(uid)) > 0))
            UpdateConsole((uid, console));
    }

    private void OnDistrictChart(EntityUid uid, SalvageExpeditionConsoleComponent console, RequestDistrictChartMessage args)
    {
        var now = _timing.CurTime;
        if (args.UiKey is not SalvageConsoleUiKey.Expedition || _district is not { } map ||
            !TryComp<SharedDistrictComponent>(map, out var district) || args.Deadline != district.Deadline ||
            now >= district.Deadline || now < district.NextChartRequest.GetValueOrDefault(args.Actor) ||
            Transform(uid).MapID != _gameTicker.DefaultMap || !this.IsPowered(uid, EntityManager) ||
            !_districtInteraction.InRangeAndAccessible(args.Actor, uid))
            return;

        district.NextChartRequest[args.Actor] = now + TimeSpan.FromSeconds(1);
        _ui.ServerSendUiMessage(uid, SalvageConsoleUiKey.Expedition, new DistrictChartMessage(district.Chart), args.Actor);
    }

    private void OnDistrictTravel(EntityUid uid, SalvageExpeditionConsoleComponent console, DistrictTravelMessage args)
    {
        var trip = DistrictOffer(uid, out var destination);
        if (trip == null || args.Trip != trip || !this.IsPowered(uid, EntityManager) ||
            Transform(uid).GridUid is not { } ship || !TryComp<ShuttleComponent>(ship, out var shuttle) ||
            !TryComp<MapGridComponent>(ship, out var grid) || !TryComp<MapComponent>(destination, out var target) ||
            target.MapPaused || TerminatingOrDeleted(destination) || EntityManager.IsQueuedForDeletion(destination))
        {
            UpdateConsole((uid, console));
            return;
        }

        if (!trip.Value.Returning)
        {
            var station = _station.GetOwningStation(uid);
            if (!TryComp<SalvageExpeditionDataComponent>(station, out var data) || data.Claimed ||
                !TryComp<StationDataComponent>(station, out var owner) || _station.GetLargestGrid((station.Value, owner)) != ship ||
                !shuttle.Enabled)
            {
                Deny("expedition-district-unavailable");
                return;
            }
        }

        if (!_shuttle.CanFTL(ship, out var reason))
        {
            _popupSystem.PopupEntity(reason, uid, args.Actor, PopupType.MediumCaution);
            return;
        }
        if (!TryDistrictJump((ship, shuttle, grid), destination, trip.Value.Returning, out var error))
            Deny(error);
        else if (trip.Value.Returning && Transform(ship).MapUid is { } map)
            WarnDistrictCrew(ship, map);

        void Deny(string key)
        {
            _popupSystem.PopupEntity(Loc.GetString(key), uid, args.Actor, PopupType.MediumCaution);
        }
    }
}
