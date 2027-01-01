using Robust.Shared.Network;
using Robust.Shared.Prototypes;

namespace Content.Server._Mono.Cargo;

[Prototype]
public sealed partial class SaleMarketPrototype : IPrototype
{
    [IdDataField] public string ID { get; private set; } = default!;
    [IncludeDataField] public SaleMarketRates Rates = new();
}

[DataDefinition]
public sealed partial class SaleMarketRates
{
    [DataField(required: true)] public double FullPrice;
    [DataField(required: true)] public double Tail;
    [DataField(required: true)] public double RecoveryPerHour;
    [DataField(required: true)] public double MaterialWeight;
    [DataField(required: true)] public double PrintableUnits;
    [DataField(required: true)] public double PrintableTail;
    [DataField(required: true)] public double PrintableRecoveryPerHour;
    [DataField(required: true)] public double StationFullPrice;
    [DataField(required: true)] public double StationTail;
    [DataField(required: true)] public double StationRecoveryPerHour;
    [DataField(required: true)] public double StationMaxDiscount;
}

internal struct SaleLoad
{
    private static IComparer<double> HighestFirst = Comparer<double>.Create((a, b) => b.CompareTo(a));

    public double Materials;
    public SortedDictionary<double, int>? Printables;
    public double PrintableScale;
    public int PrintableUnits;

    public void AddPrintable(double value, int count)
    {
        if (value <= 0 || count <= 0)
            return;

        if (Printables == null)
        {
            Printables = new(HighestFirst);
            PrintableScale = 1;
        }

        var unitPrice = value / count;
        Printables[unitPrice] = Printables.GetValueOrDefault(unitPrice) + count;
        PrintableUnits += count;
    }

    public void Scale(double multiplier)
    {
        Materials *= multiplier;
        PrintableScale *= multiplier;
    }
}

internal sealed class SaleMarket
{
    private record struct Demand(TimeSpan Updated, double Value, double Units = 0);

    private Dictionary<(EntityUid, NetUserId), Demand> _sellers = new();
    private Dictionary<EntityUid, Demand> _stations = new();

    public double Price(SaleMarketRates rates, EntityUid station, NetUserId user, TimeSpan now,
        double gross, SaleLoad load, bool commit)
    {
        if (!double.IsFinite(gross) || gross <= 0)
            return 0;

        var seller = _sellers.GetValueOrDefault((station, user));
        var hours = (now - seller.Updated).TotalHours;
        var value = Math.Max(0, seller.Value - hours * rates.RecoveryPerHour);
        var units = Math.Max(0, seller.Units - hours * rates.PrintableRecoveryPerHour);
        if (load.Printables != null)
        {
            foreach (var (unitPrice, count) in load.Printables)
            {
                var soldUnits = Marginal(units, count, rates.PrintableUnits, rates.PrintableTail);
                gross -= unitPrice * load.PrintableScale * (count - soldUnits);
                units += soldUnits;
            }
        }

        var market = _stations.GetValueOrDefault(station);
        var demand = Math.Max(0, market.Value - (now - market.Updated).TotalHours * rates.StationRecoveryPerHour);
        if (!double.IsFinite(gross) || gross <= 0)
            return 0;

        var materials = Math.Clamp(load.Materials, 0, gross);
        var price = Sell(materials, rates.MaterialWeight) + Sell(gross - materials, 1);

        double Sell(double amount, double weight)
        {
            if (amount <= 0)
                return 0;

            var sold = Marginal(value, amount * weight, rates.FullPrice, rates.Tail);
            var local = Marginal(demand, sold, rates.StationFullPrice, rates.StationTail);
            value += sold;
            demand += local;
            if (local == sold && sold == amount * weight)
                return amount;

            return (sold - (sold - local) * rates.StationMaxDiscount) / weight;
        }

        if (!double.IsFinite(price) || price <= 0 || price > int.MaxValue)
            return 0;

        if (commit && price >= 1)
        {
            _sellers[(station, user)] = new Demand(now, value, units);
            _stations[station] = new Demand(now, demand);
        }

        return price;
    }

    private static double Marginal(double used, double amount, double fullPrice, double tail)
    {
        var free = Math.Min(amount, Math.Max(0, fullPrice - used));
        if (amount <= free)
            return amount;

        var rate = Math.Exp(-Math.Max(0, used - fullPrice) / tail);
        return free + tail * double.LogP1((amount - free) * rate / tail);
    }
}
