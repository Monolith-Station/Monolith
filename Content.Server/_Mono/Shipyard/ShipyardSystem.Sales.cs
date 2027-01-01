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
            onItem: (item, value) => load.Add(_saleMarket.Classify(item, value)));
        if (!double.IsFinite(price) || price is < 0 or > int.MaxValue)
            return false;

        var appraisal = (int) price;
        var taxBase = console.IgnoreBaseSaleRate ? appraisal : (int) Math.Min(int.MaxValue, (double) (appraisal * _baseSaleRate));
        var proceeds = Math.Max(0, taxBase - CalculateTotalSalesTax(console, taxBase));
        var scale = price > 0 ? proceeds / price : 0;
        load.Materials *= scale;
        load.PrintableValue *= scale;
        sale = new ShipSale(appraisal, taxBase, proceeds, load);
        return true;
    }

    internal ShipQuote QuoteShipSale(Entity<ShipyardConsoleComponent> console, EntityUid player, ShuttleDeedComponent? deed)
    {
        if (deed is not { PurchasedWithVoucher: false, ShuttleUid: { Valid: true } shuttle } ||
            _station.GetOwningStation(console.Owner) is not { } station ||
            !TryAppraiseShip(shuttle, console.Comp, out var sale))
            return default;

        var payout = _saleMarket.Price(station, player, sale.Proceeds, sale.Load);
        return new ShipQuote(payout, payout < sale.Proceeds ? (float) payout / sale.Appraisal : null);
    }

    private bool RevalidateShipSale(EntityUid shuttle, ShipyardConsoleComponent console, EntityUid station,
        EntityUid player, ShipSale sale, int payout)
    {
        return TryAppraiseShip(shuttle, console, out var current) && current == sale &&
               _saleMarket.Price(station, player, sale.Proceeds, sale.Load) >= payout;
    }
}
