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

internal record struct SaleLoad
{
    public double Materials;
    public double PrintableValue;
    public double PrintableUnits;

    public void Add(SaleLoad other, double multiplier = 1)
    {
        Materials += other.Materials * multiplier;
        PrintableValue += other.PrintableValue * multiplier;
        PrintableUnits += other.PrintableUnits;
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
        var soldUnits = Marginal(units, load.PrintableUnits, rates.PrintableUnits, rates.PrintableTail);
        if (load.PrintableUnits > 0)
            gross -= load.PrintableValue * (1 - soldUnits / load.PrintableUnits);

        var weighted = gross - load.Materials * (1 - rates.MaterialWeight);
        if (weighted <= 0)
            return 0;

        var sold = Marginal(value, weighted, rates.FullPrice, rates.Tail);
        var market = _stations.GetValueOrDefault(station);
        var demand = Math.Max(0, market.Value - (now - market.Updated).TotalHours * rates.StationRecoveryPerHour);
        var local = Marginal(demand, sold, rates.StationFullPrice, rates.StationTail);
        var net = sold - (sold - local) * rates.StationMaxDiscount;
        var price = gross * (net / weighted);
        if (!double.IsFinite(price) || price <= 0 || price > int.MaxValue)
            return 0;

        if (commit && price >= 1)
        {
            _sellers[(station, user)] = new Demand(now, value + sold, units + soldUnits);
            _stations[station] = new Demand(now, demand + local);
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
