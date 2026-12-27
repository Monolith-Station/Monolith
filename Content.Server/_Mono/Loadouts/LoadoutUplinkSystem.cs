using Content.Server.Store.Conditions;
using Content.Shared.Preferences.Loadouts;
using Content.Shared.Roles;
using Content.Shared.Store;
using Content.Shared.Whitelist;
using Robust.Server.Player;
using Robust.Shared.Enums;
using Robust.Shared.Player;
using Robust.Shared.Prototypes;

namespace Content.Server._Mono.Loadouts;

public sealed partial class LoadoutUplinkSystem : SharedLoadoutUplinkSystem
{
    [Dependency] private IPrototypeManager _prototypes = default!;
    [Dependency] private IComponentFactory _factory = default!;
    [Dependency] private IPlayerManager _players = default!;
    [Dependency] private EntityWhitelistSystem _whitelist = default!;
    private LoadoutRestrictions? _restrictions;

    public override void Initialize()
    {
        base.Initialize();
        _players.PlayerStatusChanged += OnStatus;
        SubscribeLocalEvent<PrototypesReloadedEventArgs>(OnReload);
    }

    public override void Shutdown()
    {
        _players.PlayerStatusChanged -= OnStatus;
        base.Shutdown();
    }

    private void OnStatus(object? sender, SessionStatusEventArgs args)
    {
        if (args.NewStatus == SessionStatus.Connected)
            RaiseNetworkEvent(GetRestrictions(), args.Session);
    }

    private void OnReload(PrototypesReloadedEventArgs args)
    {
        if (!args.WasModified<ListingPrototype>() && !args.WasModified<EntityPrototype>() &&
            !args.WasModified<JobPrototype>() && !args.WasModified<StartingGearPrototype>() &&
            !args.WasModified<CurrencyPrototype>())
            return;

        _restrictions = null;
        if (_players.PlayerCount > 0)
            RaiseNetworkEvent(GetRestrictions());
    }

    private LoadoutRestrictions GetRestrictions()
    {
        if (_restrictions == null)
        {
            var limits = new Dictionary<string, Dictionary<string, int>>();
            foreach (var job in _prototypes.EnumeratePrototypes<JobPrototype>())
            {
                if (!job.SetPreference || job.JobEntity != null || !_prototypes.TryIndex(job.StartingGear, out var gear) ||
                    LoadoutUplink.Find(gear, _prototypes, _factory) is not { } uplink)
                    continue;
                var stock = new Dictionary<string, int>();
                uplink.Populate(job, _prototypes, _factory, this, stock);
                limits[job.ID] = stock;
            }
            _restrictions = new LoadoutRestrictions(limits);
        }
        return _restrictions;
    }

    public override int Stock(JobPrototype job, EntityPrototype radio, ListingData listing, EntityUid? device = null)
    {
        var stock = int.MaxValue;
        if (listing.Conditions == null)
            return stock;
        foreach (var condition in listing.Conditions)
        {
            if (condition is BuyerJobCondition buyer && buyer.Blacklist?.Contains(job.ID) != true &&
                buyer.Whitelist?.Contains(job.ID) != false)
                continue;
            if (condition is StoreWhitelistCondition store && (device is { } uid
                    ? store.Condition(new ListingConditionArgs(default, uid, listing, EntityManager))
                    : _whitelist.CheckPrototype(radio, store.Blacklist, store.Whitelist)))
                continue;
            if (condition is ListingLimitedStockCondition limit && listing.PurchaseAmount < limit.Stock)
            {
                stock = Math.Min(stock, limit.Stock - listing.PurchaseAmount);
                continue;
            }
            return 0;
        }
        return stock;
    }
}
