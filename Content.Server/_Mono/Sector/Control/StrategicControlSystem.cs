using System.Linq;
using Content.Server._Mono.Sector.Depot;
using Content.Server.Popups;
using Content.Shared._Mono.Company;
using Content.Shared._Mono.Sector.Components;
using Content.Shared._Mono.Sector.Datums;
using Content.Shared._Mono.Sector.UI;
using Robust.Server.GameObjects;
using Robust.Shared.Prototypes;
using Robust.Shared.Timing;

namespace Content.Server._Mono.Sector.Control;

public sealed partial class StrategicControlSystem : EntitySystem
{
    [Dependency] private StrategicDepotSystem _depot = default!;
    [Dependency] private UserInterfaceSystem _ui = default!;
    [Dependency] private PopupSystem _popup = default!;
    [Dependency] private SharedTransformSystem _transform = default!;
    [Dependency] private IGameTiming _timing = default!;
    [Dependency] private IPrototypeManager _protos = default!;

    private TimeSpan _nextUiRefresh;

    public override void Initialize()
    {
        base.Initialize();

        Subs.BuiEvents<StrategicControlTerminalComponent>(StrategicControlUiKey.Key,
            subs =>
        {
            subs.Event<BoundUIOpenedEvent>(OnOpened);
            subs.Event<StrategicControlClaimMessage>(OnClaim);
            subs.Event<StrategicControlRelinquishMessage>(OnRelinquish);
            subs.Event<StrategicControlSetTradeMessage>(OnSetTrade);
            subs.Event<StrategicControlSetShopOfferMessage>(OnSetShopOffer);
            subs.Event<StrategicControlAddDrydockCompanyMessage>(OnAddDrydockCompany);
            subs.Event<StrategicControlRemoveDrydockCompanyMessage>(OnRemoveDrydockCompany);
        });
    }

    public override void Update(float frameTime)
    {
        base.Update(frameTime);

        if (_timing.CurTime < _nextUiRefresh)
            return;

        _nextUiRefresh = _timing.CurTime + TimeSpan.FromSeconds(0.5);

        var query = EntityQueryEnumerator<StrategicControlTerminalComponent, UserInterfaceComponent>();
        while (query.MoveNext(out var uid, out _, out var ui))
        {
            if (!_ui.IsUiOpen((uid, ui), StrategicControlUiKey.Key))
                continue;

            foreach (var actor in _ui.GetActors((uid, ui), StrategicControlUiKey.Key))
            {
                UpdateUi(uid, actor);
            }
        }
    }

    private void OnOpened(Entity<StrategicControlTerminalComponent> ent, ref BoundUIOpenedEvent args)
    {
        UpdateUi(ent.Owner, args.Actor);
    }

    private void UpdateUi(EntityUid terminal, EntityUid? actor = null)
    {
        if (!_depot.TryGetOutpostFromMachine(terminal, out var grid, out var outpost))
            return;

        var worldPos = _transform.GetWorldPosition(Transform(grid));
        var cell = SectorGrid.FromWorld(worldPos);

        var isOwner = false;
        if (actor != null && TryGetActorCompany(actor.Value, out var company))
            isOwner = outpost.Owner is { } owner && owner.Id == company.Id;

        var shop = new List<StrategicControlShopOfferDto>();
        foreach (var offerId in outpost.ShopOffers)
        {
            if (!_protos.TryIndex(offerId, out var offer))
                continue;

            var name = offer.Product.Id;
            if (_protos.TryIndex(offer.Product, out var entProto))
                name = entProto.Name;

            shop.Add(new StrategicControlShopOfferDto
            {
                OfferId = offer.ID,
                Name = name,
                Resources = new Dictionary<StrategicResource, int>(offer.ResourceCost),
                CashCost = offer.CashCost,
                Enabled = !outpost.DisabledShopOffers.Contains(offerId),
            });
        }

        var authorized = new List<StrategicControlCompanyDto>();
        foreach (var c in outpost.DrydockExtraCompanies)
        {
            var name = c.Id;
            if (_protos.TryIndex(c, out var proto))
                name = proto.Name;

            authorized.Add(new StrategicControlCompanyDto { Id = c.Id, Name = name });
        }

        var available = new List<StrategicControlCompanyDto>();
        foreach (var proto in _protos.EnumeratePrototypes<CompanyPrototype>())
        {
            if (proto.ID == "None")
                continue;

            if (outpost.Owner is { } owner && owner.Id == proto.ID)
                continue;

            if (outpost.DrydockExtraCompanies.Any(c => c.Id == proto.ID))
                continue;

            available.Add(new StrategicControlCompanyDto { Id = proto.ID, Name = proto.Name });
        }

        available.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));

        var ownerName = string.Empty;
        if(_protos.TryIndex(outpost.Owner, out var ownerProto))
            ownerName = ownerProto.Name;

        _ui.SetUiState(terminal,
            StrategicControlUiKey.Key,
            new StrategicControlBoundUserInterfaceState
        {
            OutpostName = MetaData(grid).EntityName,
            OwnerName = ownerName,
            Owner = outpost.Owner,
            Control = outpost.Control,
            ClaimProgress = outpost.ClaimProgress,
            Relinquishing = outpost.Relinquishing,
            BuyEnabled = outpost.BuyEnabled,
            SellEnabled = outpost.SellEnabled,
            ResourcePrices = new Dictionary<StrategicResource, int>(outpost.ResourcePrices),
            Pools = new Dictionary<StrategicResource, int>(outpost.Pools),
            WorldPos = worldPos,
            SectorX = cell.X,
            SectorY = cell.Y,
            SectorRadius = outpost.SectorRadius,
            ShopOffers = shop,
            DrydockExtraCompanies = authorized,
            AvailableCompanies = available,
            IsOwner = isOwner,
        });
    }

    private void OnClaim(Entity<StrategicControlTerminalComponent> ent, ref StrategicControlClaimMessage args)
    {
        if (!_depot.TryGetOutpostFromMachine(ent.Owner, out var grid, out var outpost))
            return;

        if (!TryGetActorCompany(args.Actor, out var company))
        {
            _popup.PopupEntity(Loc.GetString("strategic-control-no-company"), ent.Owner, args.Actor);
            return;
        }

        _depot.StartClaim(grid, outpost, company);
        UpdateUi(ent.Owner, args.Actor);
        _popup.PopupEntity(Loc.GetString("strategic-control-claim-started"), ent.Owner, args.Actor);
    }

    private void OnRelinquish(Entity<StrategicControlTerminalComponent> ent, ref StrategicControlRelinquishMessage args)
    {
        if (!TryRequireOwner(ent.Owner, args.Actor, out var grid, out var outpost))
        {
            UpdateUi(ent.Owner, args.Actor);
            return;
        }

        _depot.StartRelinquish(grid, outpost);
        UpdateUi(ent.Owner, args.Actor);
        _popup.PopupEntity(Loc.GetString("strategic-control-relinquish-started"), ent.Owner, args.Actor);
    }
}
