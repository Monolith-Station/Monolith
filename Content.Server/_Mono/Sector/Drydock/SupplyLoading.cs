using Content.Shared._Mono.Sector.Components;
using Content.Shared._Mono.Sector.Datums;
using Content.Shared._Mono.Sector.Drydock;
using Content.Shared.Weapons.Ranged;
using Content.Shared.Weapons.Ranged.Components;
using Robust.Shared.Prototypes;

namespace Content.Server._Mono.Sector.Drydock;

public sealed partial class DrydockSystem
{
    private IEnumerable<DrydockLoadingOfferPrototype> GetLoadingOffers(StrategicOutpostComponent outpost)
    {
        var seen = new HashSet<ProtoId<DrydockLoadingOfferPrototype>>();
        foreach (var listId in outpost.LoadingLists)
        {
            if (!_prototypes.TryIndex(listId, out var list))
                continue;

            foreach (var id in list.Offers)
            {
                if (seen.Add(id) && _prototypes.TryIndex(id, out var offer) && LoadingOfferEnabled(outpost, offer))
                    yield return offer;
            }
        }
    }

    private bool LoadingOfferEnabled(StrategicOutpostComponent outpost, DrydockLoadingOfferPrototype offer)
    {
        if (offer.Sources.Count == 0 || outpost.DisabledLoadingOffers.Contains(offer.ID) ||
            !outpost.BuyEnabled && !offer.Sources.Contains(LoadSource.Stock))
            return false;

        return offer.ShopOffer is not { } shop ||
               outpost.ShopOffers.Contains(shop) && !outpost.DisabledShopOffers.Contains(shop) &&
               _prototypes.TryIndex(shop, out var linked) && linked.Product == offer.Product;
    }

    private bool TryResolveLoadingOffer(StrategicOutpostComponent outpost, LoadTarget target, LoadRequest request,
        out ResolvedLoad load, out string error)
    {
        load = default!;
        error = "drydock-loading-unavailable";
        if (!target.Editable || target.Id != request.TargetId || request.Quantity <= 0 ||
            string.IsNullOrWhiteSpace(request.OfferId) ||
            !_prototypes.TryIndex<DrydockLoadingOfferPrototype>(request.OfferId, out var offer) ||
            !LoadingOfferEnabled(outpost, offer) || offer.Kind != target.Kind || !offer.Targets.Contains(target.Host) ||
            !offer.Sources.Contains(request.Source) || offer.UnitsPerPack <= 0 || offer.LoadingFee < 0 ||
            !_prototypes.TryIndex(offer.Product, out var product) || product.Abstract)
            return false;

        switch (request.Source)
        {
            case LoadSource.Purchase when outpost.BuyEnabled && request.StockId == null:
            case LoadSource.Stock when offer.Kind == "Gun" && request.Quantity == 1 && !string.IsNullOrWhiteSpace(request.StockId):
                break;
            default:
                return false;
        }

        if (!FitsLoadingTarget(target, product, request.Quantity) ||
            request.Source == LoadSource.Purchase && product.TryComp<BallisticAmmoProviderComponent>(out var magazine, Factory) &&
            magazine.InfiniteUnspawned && (offer.UnitsPerPack != 1 || offer.CashCost <= 0 || offer.ResourceCost.Count != 0))
            return false;

        foreach (var listId in outpost.LoadingLists)
        {
            if (!_prototypes.TryIndex(listId, out var list) || !list.Offers.Contains(offer.ID))
                continue;

            load = new ResolvedLoad(target, request, product.ID, offer.UnitsPerPack, null);
            error = string.Empty;
            return true;
        }

        return false;
    }

    private bool FitsLoadingTarget(LoadTarget target, EntityPrototype product, int quantity)
    {
        switch (target.Kind)
        {
            case "Gun":
                if (!_prototypes.TryIndex<EntityPrototype>(target.Host, out var gun))
                    return false;

                if (gun.HasComp<MagazineAmmoProviderComponent>(Factory))
                    return quantity == 1 && product.HasComp<BallisticAmmoProviderComponent>(Factory);

                if (!gun.TryComp<BallisticAmmoProviderComponent>(out var provider, Factory) ||
                    provider.InfiniteUnspawned || !product.HasComp<CartridgeAmmoComponent>(Factory))
                    return false;

                return target.Quantity >= 0 && (long) target.Quantity + quantity <= Math.Min(target.Capacity, provider.Capacity);
            case "Material":
            case "Reagent":
                return target.Quantity >= 0 && (long) target.Quantity + quantity <= target.Capacity;
            case "Reactor":
            case "Ame":
            case "Canister":
                return quantity == 1;
            default:
                return false;
        }
    }

    private bool TryPriceLoading(ResolvedLoad load, out LoadCost cost, out string error)
    {
        cost = default!;
        error = "drydock-loading-unavailable";
        var request = load.Request;
        if (!_prototypes.TryIndex<DrydockLoadingOfferPrototype>(request.OfferId, out var offer) ||
            offer.Product.Id != load.Product || offer.UnitsPerPack != load.UnitsPerPack ||
            offer.UnitsPerPack <= 0 || offer.LoadingFee < 0 || request.Quantity <= 0 ||
            !offer.Sources.Contains(request.Source))
            return false;

        if (request.Source == LoadSource.Stock)
        {
            if (request.Quantity != 1 || load.StockItem is not { } item || item.Proto != load.Product || item.Spent)
                return false;

            cost = new LoadCost(0, offer.LoadingFee, []);
            error = string.Empty;
            return true;
        }

        if (request.Source != LoadSource.Purchase || load.StockItem != null)
            return false;

        var cash = offer.CashCost;
        var resources = offer.ResourceCost;
        if (offer.ShopOffer is { } shop)
        {
            if (!_prototypes.TryIndex(shop, out var linked) || linked.Product != offer.Product ||
                offer.UnitsPerPack != 1 || cash != 0 || resources.Count != 0)
                return false;

            cash = linked.CashCost;
            resources = linked.ResourceCost;
        }

        if (cash == 0 && resources.Count == 0 ||
            !TryScale(cash, out var total) || total > int.MaxValue - offer.LoadingFee)
            return false;

        var charges = new Dictionary<StrategicResource, int>(resources.Count);
        foreach (var (resource, amount) in resources)
        {
            if (!Enum.IsDefined(resource) || amount <= 0 || !TryScale(amount, out var charge))
                return false;

            charges.Add(resource, charge);
        }

        cost = new LoadCost(total, offer.LoadingFee, charges);
        error = string.Empty;
        return true;

        bool TryScale(int price, out int result)
        {
            var value = (long) price * request.Quantity;
            result = 0;
            if (value < 0 || value % offer.UnitsPerPack != 0 || value / offer.UnitsPerPack > int.MaxValue)
                return false;

            result = (int) (value / offer.UnitsPerPack);
            return true;
        }
    }
}
