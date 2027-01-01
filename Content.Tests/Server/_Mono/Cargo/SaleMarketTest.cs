using System;
using Content.Server._Mono.Cargo;
using NUnit.Framework;
using Robust.Shared.GameObjects;
using Robust.Shared.Network;

namespace Content.Tests.Server._Mono.Cargo;

[TestFixture]
public sealed class SaleMarketTest
{
    private SaleMarketRates _rates = new()
    {
        FullPrice = 2_000_000,
        Tail = 400_000,
        RecoveryPerHour = 750_000,
        MaterialWeight = 0.6,
        PrintableUnits = 250,
        PrintableTail = 90,
        PrintableRecoveryPerHour = 100,
        StationFullPrice = 2_000_000,
        StationTail = 2_000_000,
        StationRecoveryPerHour = 600_000,
        StationMaxDiscount = 0.04,
    };

    private EntityUid _station = new(1);
    private NetUserId _user = new(Guid.NewGuid());

    [Test]
    public void AppraisalsAndZeroSalesLeaveDemandAlone()
    {
        var market = new SaleMarket();
        var now = TimeSpan.Zero;
        var quote = market.Price(_rates, _station, _user, now, 10_000_000, default, false);
        Assert.That(market.Price(_rates, _station, _user, now, 0.25, default, false), Is.EqualTo(0.25));
        Assert.That((int) market.Price(_rates, _station, _user, now, 0.25, default, true), Is.Zero);
        Assert.That(market.Price(_rates, _station, _user, now, 10_000_000, default, true), Is.EqualTo(quote));
        Assert.That(market.Price(_rates, _station, _user, now, 100_000, default, false), Is.LessThan(10_000));
        Assert.That(market.Price(_rates, _station, _user, TimeSpan.FromHours(3), 100_000, default, false), Is.EqualTo(100_000));
    }

    [TestCase(0)]
    [TestCase(2000)]
    public void SplittingLoadsOnlyLosesRounding(int units)
    {
        int Sell(int parts)
        {
            var market = new SaleMarket();
            var amount = 100_000_000 / parts;
            var load = new SaleLoad();
            load.AddPrintable(amount, units / parts);
            var total = 0;
            for (var i = 0; i < parts; i++)
                total += (int) market.Price(_rates, _station, _user, TimeSpan.Zero, amount, load, true);
            return total;
        }

        var bulk = Sell(1);
        Assert.That(Sell(100), Is.InRange(bulk - 99, bulk));
    }

    [Test]
    public void MaterialsAndPrintables()
    {
        var market = new SaleMarket();
        int Quote(int value, SaleLoad load = default) => (int) market.Price(_rates, _station, _user, TimeSpan.Zero, value, load, false);
        Assert.That(Quote(100_000), Is.EqualTo(100_000));
        Assert.That(Quote(5_000_000, new SaleLoad { Materials = 5_000_000 }), Is.InRange(Quote(5_000_000) + 1, 4_999_999));
        var printed = new SaleLoad();
        printed.AddPrintable(100_000, 2000);
        Assert.That(Quote(100_000, printed), Is.InRange(20_000, 30_000));
        Assert.That(Quote(200_000, printed), Is.EqualTo(100_000 + Quote(100_000, printed)));
    }

    [Test]
    public void AddingOrdinaryGoodsCannotDevalueMaterials()
    {
        var market = new SaleMarket();
        var materials = new SaleLoad { Materials = 5_000_000 };
        var alone = market.Price(_rates, _station, _user, TimeSpan.Zero, 5_000_000, materials, true);
        var extra = market.Price(_rates, _station, _user, TimeSpan.Zero, 1_000_000, default, true);
        var combined = new SaleMarket().Price(_rates, _station, _user, TimeSpan.Zero, 6_000_000, materials, false);
        Assert.That(combined, Is.GreaterThan(alone));
        Assert.That(combined, Is.EqualTo(alone + extra).Within(0.001));
    }

    [TestCase(true)]
    [TestCase(false)]
    public void CheapPrintablesCannotDevalueExpensiveOnes(bool cheapFirst)
    {
        var load = new SaleLoad();
        if (cheapFirst)
            load.AddPrintable(1999, 1999);
        load.AddPrintable(100_000, 1);
        if (!cheapFirst)
            load.AddPrintable(1999, 1999);
        var market = new SaleMarket();
        var combined = market.Price(_rates, _station, _user, TimeSpan.Zero, 101_999, load, false);
        Assert.That(combined, Is.InRange(100_500, 100_550));
        load.Scale(0.5);
        Assert.That(market.Price(_rates, _station, _user, TimeSpan.Zero, 50_999.5, load, false),
            Is.EqualTo(combined * 0.5).Within(0.001));
    }

    [Test]
    public void SustainedMaterialSalesStillSaturate()
    {
        var market = new SaleMarket();
        var materials = new SaleLoad { Materials = 1_000_000 };
        var total = 0.0;
        for (var i = 0; i <= 18; i++)
            total += market.Price(_rates, _station, _user, TimeSpan.FromMinutes(10 * i), 1_000_000, materials, true);
        Assert.That(total, Is.InRange(7_500_000, 8_500_000));
    }

    [Test]
    public void StationSpilloverIsSmallAndLocal()
    {
        var market = new SaleMarket();
        market.Price(_rates, _station, new NetUserId(Guid.NewGuid()), TimeSpan.Zero, 10_000_000, default, true);
        Assert.That(market.Price(_rates, _station, _user, TimeSpan.Zero, 100_000, default, false), Is.InRange(98_000, 99_999));
        for (var i = 0; i < 20; i++)
            market.Price(_rates, _station, new NetUserId(Guid.NewGuid()), TimeSpan.Zero, 100_000_000, default, true);
        Assert.That(market.Price(_rates, _station, _user, TimeSpan.Zero, 100_000, default, false), Is.InRange(96_000, 99_999));
        Assert.That(market.Price(_rates, new EntityUid(2), _user, TimeSpan.Zero, 100_000, default, false), Is.EqualTo(100_000));
    }

    [TestCase(150_000, 2_850_000, 2_850_000)]
    [TestCase(500_000, 4_700_000, 5_000_000)]
    [TestCase(1_000_000, 5_000_000, 5_300_000)]
    [TestCase(5_000_000, 5_500_000, 5_900_000)]
    public void ThreeHoursOfSales(int grossPerLoad, int low, int high)
    {
        var market = new SaleMarket();
        var total = 0;
        for (var i = 0; i <= 18; i++)
            total += (int) market.Price(_rates, _station, _user, TimeSpan.FromMinutes(10 * i), grossPerLoad, default, true);
        Assert.That(total, Is.InRange(low, high));
    }
}
