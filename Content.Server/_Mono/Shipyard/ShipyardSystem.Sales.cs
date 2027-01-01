using Content.Server._Mono.Cargo;
using Content.Shared._NF.Shipyard.Components;

namespace Content.Server._NF.Shipyard.Systems;

public sealed partial class ShipyardSystem
{
    [Dependency] private SaleMarketSystem _saleMarket = default!;

    internal record struct ShipSale(int Appraisal, int TaxBase, int Proceeds, SaleLoad Load);
    internal record struct ShipQuote(int Payout, float? Rate);

    internal bool TryAppraiseShip(EntityUid shuttle, ShipyardConsoleComponent console, out ShipSale sale)
    {
        sale = default;
        var load = new SaleLoad();
        var price = _pricing.AppraiseGrid(shuttle, LacksPreserveOnSaleComp,
            onItem: (item, value) => _saleMarket.Classify(ref load, item, value));
        if (!double.IsFinite(price) || price is < 0 or > int.MaxValue)
            return false;

        var appraisal = (int) price;
        var taxBase = console.IgnoreBaseSaleRate ? appraisal : (int) Math.Min(int.MaxValue, (double) (appraisal * _baseSaleRate));
        var proceeds = Math.Max(0, taxBase - CalculateTotalSalesTax(console, taxBase));
        load.Scale(price > 0 ? proceeds / price : 0);
        sale = new ShipSale(appraisal, taxBase, proceeds, load);
        return true;
    }

    internal ShipQuote QuoteShipSale(Entity<ShipyardConsoleComponent> console, EntityUid player, ShuttleDeedComponent? deed)
    {
        if (deed is not { PurchasedWithVoucher: false, ShuttleUid: { Valid: true } shuttle } ||
            _station.GetOwningStation(console.Owner) is not { } station ||
            !TryAppraiseShip(shuttle, console.Comp, out var sale))
            return default;

        return QuoteShipSale(station, player, sale);
    }

    private ShipQuote QuoteShipSale(EntityUid station, EntityUid player, ShipSale sale)
    {
        var payout = _saleMarket.Price(station, player, sale.Proceeds, sale.Load);
        return new ShipQuote(payout, payout < sale.Proceeds ? (float) payout / sale.Appraisal : null);
    }

    private bool RevalidateShipSale(EntityUid shuttle, ShipyardConsoleComponent console, EntityUid station,
        EntityUid player, ref ShipSale sale, int payout)
    {
        if (!TryAppraiseShip(shuttle, console, out var current) || current.Appraisal != sale.Appraisal ||
            current.TaxBase != sale.TaxBase || current.Proceeds != sale.Proceeds ||
            _saleMarket.Price(station, player, current.Proceeds, current.Load) < payout)
            return false;

        sale = current;
        return true;
    }
}
