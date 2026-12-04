using System.Linq;
using Content.Shared._Mono.Sector.Components;
using Content.Shared._Mono.Sector.Datums;
using Content.Shared._Mono.Sector.Prototypes;
using Content.Shared._Mono.Sector.UI;
using Content.Shared.Interaction;
using Content.Shared.Stacks;
using Robust.Shared.Prototypes;

namespace Content.Server._Mono.Sector.Depot;

public sealed partial class StrategicDepotSystem
{
    private List<StrategicStockpileOfferDto> BuildShopOffers(StrategicOutpostComponent outpost)
    {
        var offers = new List<StrategicStockpileOfferDto>();

        foreach (var offerId in outpost.ShopOffers)
        {
            if (outpost.DisabledShopOffers.Contains(offerId))
                continue;

            if (!_protos.TryIndex(offerId, out var offer))
                continue;

            var canPools = true;
            foreach (var (res, need) in offer.ResourceCost)
            {
                if (need <= 0)
                    continue;

                if (outpost.Pools.GetValueOrDefault(res, 0) < need)
                {
                    canPools = false;
                    break;
                }
            }

            var name = offer.Product.Id;
            if (_protos.TryIndex(offer.Product, out var entProto))
                name = entProto.Name;

            offers.Add(new StrategicStockpileOfferDto
            {
                OfferId = offer.ID,
                Name = name,
                Resources = new Dictionary<StrategicResource, int>(offer.ResourceCost),
                CashCost = offer.CashCost,
                CanAffordPools = canPools,
                CanAffordCash = true,
            });
        }

        return offers;
    }

    private void RefreshOpenStockpileUis()
    {
        var query = EntityQueryEnumerator<StrategicStockpileTerminalComponent, UserInterfaceComponent>();
        while (query.MoveNext(out var uid, out _, out var ui))
        {
            if (!_ui.IsUiOpen((uid, ui), StrategicStockpileUiKey.Key))
                continue;

            foreach (var actor in _ui.GetActors((uid, ui), StrategicStockpileUiKey.Key))
            {
                UpdateStockpileUi(uid, actor);
            }
        }
    }

    [SubscribeLocalEvent]
    private void OnStockpileInteractUsing(Entity<StrategicStockpileTerminalComponent> ent, ref InteractUsingEvent args)
    {
        if (args.Handled)
            return;

        if (!TryGetOutpostFromMachine(ent.Owner, out var grid, out var outpost))
            return;

        if (TryComp<StackComponent>(args.Used, out var stack) &&
            MetaData(args.Used).EntityPrototype?.ID is { } protoId &&
            (protoId == "SpaceCash" || protoId.StartsWith("SpaceCash")))
        {
            args.Handled = true;
            var amount = stack.Count;
            outpost.Balance += amount;
            Dirty(grid, outpost);
            QueueDel(args.Used);
            _popup.PopupEntity(
                Loc.GetString("strategic-stockpile-cash-deposited", ("amount", amount), ("balance", outpost.Balance)),
                ent.Owner,
                args.User);
            UpdateStockpileUi(ent.Owner, args.User);
            return;
        }

        var meta = MetaData(args.Used);
        if (meta.EntityPrototype == null)
            return;

        if (!ByGood.TryGetValue(meta.EntityPrototype.ID, out var resources))
            return;

        args.Handled = true;

        if (!outpost.SellEnabled)
        {
            _popup.PopupEntity(Loc.GetString("strategic-stockpile-sell-disabled"), ent.Owner, args.User);
            return;
        }

        var payout = PriceOf(outpost, resources);
        if (payout > outpost.Balance)
        {
            _popup.PopupEntity(Loc.GetString("strategic-stockpile-insufficient-funds"), ent.Owner, args.User);
            return;
        }

        outpost.Balance -= payout;
        AddPools(outpost, resources);
        Dirty(grid, outpost);
        QueueDel(args.Used);

        if (payout > 0)
        {
            var cash = SpawnAtPosition("SpaceCash", Transform(args.User).Coordinates);
            if (TryComp<StackComponent>(cash, out var cashStack))
                _stacks.SetCount(cash, payout, cashStack);
        }

        _popup.PopupEntity(
            Loc.GetString("strategic-stockpile-deposited",
                ("resource", FormatResources(resources)),
                ("amount", 1),
                ("paid", payout)),
            ent.Owner,
            args.User);
        UpdateStockpileUi(ent.Owner, args.User);
    }

    private void OnBuy(Entity<StrategicStockpileTerminalComponent> ent, ref StrategicStockpileBuyMessage args)
    {
        if (!TryGetOutpostFromMachine(ent.Owner, out var grid, out var outpost))
            return;

        if (!outpost.BuyEnabled)
        {
            _popup.PopupEntity(Loc.GetString("strategic-stockpile-buy-disabled"), ent.Owner, args.Actor);
            return;
        }

        if (string.IsNullOrWhiteSpace(args.OfferId))
            return;

        var offerProtoId = new ProtoId<StrategicShopOfferPrototype>(args.OfferId);

        if (!outpost.ShopOffers.Contains(offerProtoId))
            return;

        if (outpost.DisabledShopOffers.Contains(offerProtoId))
            return;

        if (!_protos.TryIndex(offerProtoId, out var offer))
            return;

        var amount = Math.Max(1, args.Amount);

        foreach (var (res, need) in offer.ResourceCost)
        {
            if (need <= 0)
                continue;

            if (outpost.Pools.GetValueOrDefault(res, 0) < need * amount)
            {
                _popup.PopupEntity(Loc.GetString("strategic-stockpile-insufficient-stock"), ent.Owner, args.Actor);
                return;
            }
        }

        var cash = offer.CashCost * amount;
        if (cash > 0 && !TryChargeActor(args.Actor, cash))
        {
            _popup.PopupEntity(Loc.GetString("strategic-stockpile-cannot-afford", ("cost", cash)), ent.Owner, args.Actor);
            return;
        }

        foreach (var (res, need) in offer.ResourceCost)
        {
            if (need <= 0)
                continue;

            outpost.Pools[res] = outpost.Pools.GetValueOrDefault(res, 0) - need * amount;
        }

        if (cash > 0)
            outpost.Balance += cash;

        Dirty(grid, outpost);

        for (var i = 0; i < amount; i++)
        {
            SpawnAtPosition(offer.Product, Transform(args.Actor).Coordinates);
        }

        _popup.PopupEntity(
            Loc.GetString("strategic-stockpile-bought",
                ("resource", offer.ID),
                ("amount", amount),
                ("cost", cash)),
            ent.Owner,
            args.Actor);
        UpdateStockpileUi(ent.Owner, args.Actor);
    }

    private static string FormatResources(Dictionary<StrategicResource, int> resources)
    {
        return string.Join(", ",
            resources
            .Where(kv => kv.Value > 0)
            .Select(kv => $"{kv.Value} {kv.Key}"));
    }

    private static int PriceOf(StrategicOutpostComponent outpost, Dictionary<StrategicResource, int> resources)
    {
        var total = 0;
        foreach (var (res, amount) in resources)
        {
            if (amount <= 0)
                continue;
            total += amount * outpost.ResourcePrices.GetValueOrDefault(res, 0);
        }
        return total;
    }

    private static void AddPools(StrategicOutpostComponent outpost, Dictionary<StrategicResource, int> resources)
    {
        foreach (var (res, amount) in resources)
        {
            if (amount <= 0)
                continue;
            outpost.Pools[res] = outpost.Pools.GetValueOrDefault(res, 0) + amount;
        }
    }

    private void OnStockpileOpened(Entity<StrategicStockpileTerminalComponent> ent, ref BoundUIOpenedEvent args)
    {
        UpdateStockpileUi(ent.Owner, args.Actor);
    }

    private void UpdateStockpileUi(EntityUid terminal, EntityUid? actor = null)
    {
        if (!TryGetOutpostFromMachine(terminal, out var grid, out var outpost))
            return;

        var isOwner = false;
        if (actor != null && TryGetActorCompany(actor.Value, out var company))
            isOwner = SameCompany(outpost.Owner, company);

        var offers = BuildShopOffers(outpost);

        _ui.SetUiState(terminal,
            StrategicStockpileUiKey.Key,
            new StrategicStockpileBoundUserInterfaceState
            {
                OutpostName = MetaData(grid).EntityName,
                Owner = outpost.Owner,
                BuyEnabled = outpost.BuyEnabled,
                SellEnabled = outpost.SellEnabled,
                Balance = outpost.Balance,
                PassiveIncome = outpost.PassiveIncome,
                PassiveInterval = outpost.PassiveIncomeInterval,
                ResourcePrices = new Dictionary<StrategicResource, int>(outpost.ResourcePrices),
                Pools = new Dictionary<StrategicResource, int>(outpost.Pools),
                Offers = offers,
                IsOwner = isOwner,
            });
    }

    private Dictionary<string, Dictionary<StrategicResource, int>> ByGood
    {
        get
        {
            if (_byGood != null)
                return _byGood;

            _byGood = new Dictionary<string, Dictionary<StrategicResource, int>>();

            foreach (var proto in _protos.EnumeratePrototypes<StrategicTradeContributionPrototype>())
            {
                if (proto.Resources.Count == 0)
                    continue;

                _byGood[proto.GoodPrototype] = new Dictionary<StrategicResource, int>(proto.Resources);
            }

            foreach (var offer in _protos.EnumeratePrototypes<StrategicShopOfferPrototype>())
            {
                if (offer.ResourceCost.Count == 0)
                    continue;

                var productId = offer.Product.Id;
                if (string.IsNullOrWhiteSpace(productId))
                    continue;

                if (_byGood.ContainsKey(productId))
                    continue;

                _byGood[productId] = new Dictionary<StrategicResource, int>(offer.ResourceCost);
            }

            return _byGood;
        }
    }
}
