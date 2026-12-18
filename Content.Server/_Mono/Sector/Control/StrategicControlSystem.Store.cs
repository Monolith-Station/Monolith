using Content.Shared._Mono.Sector.Components;
using Content.Shared._Mono.Sector.Prototypes;
using Content.Shared._Mono.Sector.UI;
using Robust.Shared.Prototypes;

namespace Content.Server._Mono.Sector.Control;

public sealed partial class StrategicControlSystem
{
    private void OnSetTrade(Entity<StrategicControlTerminalComponent> ent, ref StrategicControlSetTradeMessage args)
    {
        if (!TryRequireOwner(ent.Owner, args.Actor, out var grid, out var outpost))
        {
            UpdateUi(ent.Owner, args.Actor);
            return;
        }

        outpost.BuyEnabled = args.BuyEnabled;
        outpost.SellEnabled = args.SellEnabled;

        foreach (var (res, price) in args.ResourcePrices)
        {
            outpost.ResourcePrices[res] = Math.Clamp(price, 0, 1000000);
        }

        Dirty(grid, outpost);
        UpdateUi(ent.Owner, args.Actor);
    }

    private void OnSetShopOffer(Entity<StrategicControlTerminalComponent> ent, ref StrategicControlSetShopOfferMessage args)
    {
        if (!TryRequireOwner(ent.Owner, args.Actor, out var grid, out var outpost))
        {
            UpdateUi(ent.Owner, args.Actor);
            return;
        }

        if (string.IsNullOrWhiteSpace(args.OfferId))
        {
            _popup.PopupEntity(Loc.GetString("strategic-control-shop-invalid"), ent.Owner, args.Actor);
            UpdateUi(ent.Owner, args.Actor);
            return;
        }

        var offerId = new ProtoId<StrategicShopOfferPrototype>(args.OfferId);
        if (!outpost.ShopOffers.Contains(offerId))
        {
            _popup.PopupEntity(Loc.GetString("strategic-control-shop-not-listed"), ent.Owner, args.Actor);
            UpdateUi(ent.Owner, args.Actor);
            return;
        }

        if (args.Enabled)
            outpost.DisabledShopOffers.Remove(offerId);
        else
            outpost.DisabledShopOffers.Add(offerId);

        Dirty(grid, outpost);
        UpdateUi(ent.Owner, args.Actor);
    }
}
