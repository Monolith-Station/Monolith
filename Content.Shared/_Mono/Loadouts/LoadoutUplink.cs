using System.Linq;
using Content.Shared.FixedPoint;
using Content.Shared.Item;
using Content.Shared.Roles;
using Content.Shared.Store;
using Content.Shared.Store.Components;
using Robust.Shared.Prototypes;
using Robust.Shared.Serialization;

namespace Content.Shared.Preferences.Loadouts;

[Serializable, NetSerializable]
public sealed class LoadoutRestrictions(Dictionary<string, Dictionary<string, int>> limits) : EntityEventArgs
{
    public Dictionary<string, Dictionary<string, int>> Limits = limits;
}

public abstract partial class SharedLoadoutUplinkSystem : EntitySystem
{
    public abstract int Stock(JobPrototype job, EntityPrototype radio, ListingData listing, EntityUid? device = null);
}

public sealed record UplinkOffer(string Key, string Listing, EntProtoId Product, FixedPoint2 Price, int Stock);

public sealed class LoadoutUplink(EntityPrototype radio, CurrencyPrototype currency, FixedPoint2 budget)
{
    public EntityPrototype Radio { get; } = radio;
    public CurrencyPrototype Currency { get; } = currency;
    public FixedPoint2 Budget { get; } = budget;
    public Dictionary<string, UplinkOffer> Offers { get; } = new();

    public static LoadoutUplink? Find(IEquipmentLoadout gear, IPrototypeManager prototypes, IComponentFactory factory)
    {
        LoadoutUplink? result = null;
        foreach (var id in gear.Equipment.Values.Concat(gear.Inhand).Concat(gear.Storage.Values.SelectMany(items => items ?? [])))
        {
            if (!prototypes.TryIndex(id, out var proto) || !proto.TryComp<StoreComponent>(out var store, factory) || !store.LoadoutUplink)
                continue;
            if (result != null || store.RefundAllowed || store.OwnerOnly || store.AccountOwner != null || store.Balance.Count != 1)
                return null;
            var (key, amount) = store.Balance.First();
            if (amount <= 0 || !store.CurrencyWhitelist.Contains(key) || !prototypes.TryIndex(key, out var currency))
                return null;
            result = new LoadoutUplink(proto, currency, amount);
        }
        return result;
    }

    private UplinkOffer? GetOffer(JobPrototype job, ListingData listing, StoreComponent store,
        SharedLoadoutUplinkSystem system, EntityUid? device = null)
    {
        if (listing.ProductEntity is not { } id || listing.ProductAction != null || listing.ProductEvent != null ||
            listing.ProductUpgradeId != null || !store.Categories.Overlaps(listing.Categories))
            return null;
        var costs = listing is ListingDataWithCostModifiers live ? live.Cost : listing.OriginalCost;
        if (costs.Count != 1 || !costs.TryGetValue(Currency.ID, out var cost) || cost <= 0 || cost > Budget)
            return null;
        var stock = system.Stock(job, Radio, listing, device);
        var key = $"{job.ID}:{Radio.ID}:{listing.ID}:{id.Id}:{Currency.ID}:{cost.Value}";
        return new UplinkOffer(key, listing.ID, id, cost, stock);
    }

    public void Populate(JobPrototype job, IPrototypeManager prototypes, IComponentFactory factory, SharedLoadoutUplinkSystem system,
        Dictionary<string, int>? limits = null)
    {
        if (!Radio.TryComp<StoreComponent>(out var store, factory))
            return;
        foreach (var listing in prototypes.EnumeratePrototypes<ListingPrototype>())
        {
            if (GetOffer(job, listing, store, system) is not { } offer ||
                !prototypes.TryIndex(offer.Product, out var item) || item.Abstract || !item.TryComp<ItemComponent>(out _, factory))
                continue;
            if (limits != null)
            {
                if (offer.Stock != int.MaxValue)
                    limits[listing.ID] = offer.Stock;
                continue;
            }
            if (offer.Stock > 0)
                Offers.Add(offer.Key, offer);
        }
    }

    public ListingDataWithCostModifiers? Validate(JobPrototype job, EntityUid device, StoreComponent store,
        UplinkOffer offer, SharedLoadoutUplinkSystem system)
    {
        if (!store.LoadoutUplink || store.OwnerOnly || store.RefundAllowed || store.AccountOwner != null ||
            !store.CurrencyWhitelist.Contains(Currency.ID) || !store.Balance.TryGetValue(Currency.ID, out var credit) || credit < offer.Price)
            return null;
        foreach (var listing in store.FullListingsCatalog)
        {
            if (listing.ID == offer.Listing && GetOffer(job, listing, store, system, device) is { Stock: > 0 } current && current.Key == offer.Key)
                return listing;
        }
        return null;
    }
}
