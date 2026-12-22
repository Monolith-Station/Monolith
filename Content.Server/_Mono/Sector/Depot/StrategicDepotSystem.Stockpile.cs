using System.Linq;
using Content.Server.Administration.Logs;
using Content.Shared._Mono.Sector.Components;
using Content.Shared._Mono.Sector.Datums;
using Content.Shared._Mono.Sector.Persistence;
using Content.Shared._Mono.Sector.Prototypes;
using Content.Shared._Mono.Sector.UI;
using Content.Shared.Cargo.Components;
using Content.Shared.Database;
using Content.Shared.Hands.Components;
using Content.Shared.Interaction;
using Content.Shared.UserInterface;
using Content.Shared.Stacks;
using Robust.Shared.Prototypes;

namespace Content.Server._Mono.Sector.Depot;

public sealed partial class StrategicDepotSystem
{
    [Dependency] private IAdminLogManager _stockpileAudit = default!;

    private List<StrategicStockpileOfferDto> BuildShopOffers(StrategicOutpostComponent outpost)
    {
        var offers = new List<StrategicStockpileOfferDto>();

        foreach (var offerId in outpost.ShopOffers)
        {
            if (outpost.DisabledShopOffers.Contains(offerId))
                continue;

            if (!_protos.TryIndex(offerId, out var offer) || !_protos.TryIndex(offer.Product, out var entProto))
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

            offers.Add(new StrategicStockpileOfferDto
            {
                OfferId = offer.ID,
                Name = StockName(entProto),
                Resources = new Dictionary<StrategicResource, int>(offer.ResourceCost),
                CashCost = GetShopPrice(outpost, offer),
                CanAffordPools = canPools,
                CanAffordCash = true,
            });
        }

        return offers;
    }

    private string StockName(EntityPrototype proto) => proto.TryComp<StackComponent>(out var stack, Factory)
        ? Loc.GetString("strategic-stockpile-stack", ("name", proto.Name), ("count", stack.Count))
        : proto.Name;

    internal int MinShopPrice(StrategicOutpostComponent outpost, StrategicShopOfferPrototype offer) =>
        outpost.SellEnabled && ByGood.TryGetValue(offer.Product.Id, out var resources)
            ? Math.Max(1, PriceOf(outpost, resources))
            : 1;

    internal int GetShopPrice(StrategicOutpostComponent outpost, StrategicShopOfferPrototype offer) =>
        outpost.ShopPrices.TryGetValue(offer.ID, out var price) && offer.CanSetOwnerPrice
            ? Math.Max(price, MinShopPrice(outpost, offer))
            : offer.CashCost;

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

    private void OnControlInteractUsing(EntityUid terminal, StrategicControlTerminalComponent component, InteractUsingEvent args)
    {
        if (args.Handled || !HasComp<CashComponent>(args.Used) || EntityManager.IsQueuedForDeletion(args.Used) ||
            !TryGetOutpostFromMachine(terminal, out _, out _))
            return;

        args.Handled = true;
        _popup.PopupEntity(Loc.GetString("strategic-control-use-stockpile"), terminal, args.User);
    }

    private void OnStockpileInteractUsing(EntityUid terminal, StrategicStockpileTerminalComponent component, InteractUsingEvent args)
    {
        if (args.Handled || EntityManager.IsQueuedForDeletion(args.Used))
            return;

        if (!TryGetOutpostFromMachine(terminal, out var grid, out var outpost))
            return;

        if (HasComp<CashComponent>(args.Used))
        {
            args.Handled = true;
            DepositCash(terminal, args.User, args.Used, grid, outpost);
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
            _popup.PopupEntity(Loc.GetString("strategic-stockpile-sell-disabled"), terminal, args.User);
            return;
        }

        var payout = PriceOf(outpost, resources);
        if (payout > outpost.Balance)
        {
            _popup.PopupEntity(Loc.GetString("strategic-stockpile-insufficient-funds"), terminal, args.User);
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
            terminal,
            args.User);
        UpdateStockpileUi(terminal, args.User);
    }

    private void DepositCash(EntityUid terminal, EntityUid actor, EntityUid cash, EntityUid grid, StrategicOutpostComponent outpost)
    {
        if (!TryGetActorCompany(actor, out var company) || !SameCompany(outpost.Owner, company))
        {
            Reject("strategic-control-not-owner");
            return;
        }
        if (!TryComp<HandsComponent>(actor, out var hands) || hands.ActiveHandEntity != cash ||
            !_blocker.CanComplexInteract(actor) || !Transform(terminal).Anchored || !_maintenance.HasPower(terminal) ||
            TryComp<PersistentPoiComponent>(grid, out var poi) && !poi.ReadyToSave)
        {
            Reject("strategic-stockpile-deposit-failed");
            return;
        }
        if (!TryComp<StackComponent>(cash, out var stack) || stack.StackTypeId.Id != "Credit" || stack.Count <= 0)
        {
            Reject("strategic-stockpile-deposit-credit");
            return;
        }

        var amount = stack.Count;
        if (outpost.Balance > int.MaxValue - amount)
        {
            Reject("strategic-stockpile-treasury-full");
            return;
        }
        if (!TryQueueDel(cash))
            return;

        outpost.Balance += amount;
        _stacks.SetCount(cash, 0, stack);
        Dirty(grid, outpost);
        _stockpileAudit.Add(LogType.Action, $"{ToPrettyString(actor)} deposited {amount} at {ToPrettyString(grid)}, balance {outpost.Balance}.");
        _popup.PopupEntity(Loc.GetString("strategic-stockpile-cash-deposited", ("amount", amount), ("balance", outpost.Balance)), terminal, actor);
        if (_ui.IsUiOpen(terminal, StrategicStockpileUiKey.Key, actor))
            UpdateStockpileUi(terminal, actor);

        void Reject(string reason)
        {
            _stockpileAudit.Add(LogType.Action, $"{ToPrettyString(actor)} failed to deposit cash at {ToPrettyString(grid)}: {reason}.");
            _popup.PopupEntity(Loc.GetString(reason), terminal, actor);
        }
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

        if (!_protos.TryIndex(offerProtoId, out var offer) || !_protos.TryIndex(offer.Product, out var product) || product.Abstract)
            return;

        var cash = GetShopPrice(outpost, offer);
        if (args.Amount != 1 || cash < 0 || outpost.Balance > int.MaxValue - cash)
            return;
        if (args.ExpectedCashCost != cash)
        {
            _popup.PopupEntity(Loc.GetString("strategic-stockpile-price-stale"), ent.Owner, args.Actor);
            UpdateStockpileUi(ent.Owner, args.Actor);
            return;
        }

        foreach (var (res, need) in offer.ResourceCost)
        {
            if (need <= 0)
                continue;

            if (outpost.Pools.GetValueOrDefault(res, 0) < need)
            {
                _popup.PopupEntity(Loc.GetString("strategic-stockpile-insufficient-stock"), ent.Owner, args.Actor);
                return;
            }
        }

        if (cash > 0 && !TryChargeActor(args.Actor, cash))
        {
            _popup.PopupEntity(Loc.GetString("strategic-stockpile-cannot-afford", ("cost", cash)), ent.Owner, args.Actor);
            return;
        }

        foreach (var (res, need) in offer.ResourceCost)
        {
            if (need <= 0)
                continue;

            outpost.Pools[res] = outpost.Pools.GetValueOrDefault(res, 0) - need;
        }

        if (cash > 0)
            outpost.Balance += cash;

        Dirty(grid, outpost);

        SpawnAtPosition(offer.Product, Transform(args.Actor).Coordinates);
        Log.Info($"{ToPrettyString(args.Actor)} bought {offer.ID} at {ToPrettyString(grid)} for {cash}.");
        _popup.PopupEntity(
            Loc.GetString("strategic-stockpile-purchase-done", ("item", StockName(product)), ("cost", cash)),
            ent.Owner,
            args.Actor);
        UpdateStockpileUi(ent.Owner, args.Actor);
    }

    private string FormatResources(Dictionary<StrategicResource, int> resources)
    {
        return string.Join(", ",
            resources
            .Where(kv => kv.Value > 0)
            .Select(kv => Loc.GetString("strategic-io-amount",
                ("amount", kv.Value),
                ("resource", Loc.GetString($"strategic-resource-{kv.Key.ToString().ToLowerInvariant()}")))));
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

            return _byGood;
        }
    }
}
