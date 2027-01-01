using System.Linq;
using Content.Server._Mono.Cargo;
using Content.Server.Power.EntitySystems;
using Content.Shared._Mono.CCVar;
using Content.Shared._NF.Shipyard.BUI;
using Content.Shared.Chemistry.EntitySystems;
using Content.Shared.FixedPoint;
using Content.Server._NF.SectorServices;
using Content.Server._NF.Shipyard.Systems;
using Content.Server.Cargo.Systems;
using Content.Server.Shuttles.Components;
using Content.Server.Shuttles.Systems;
using Content.Server.Station.Systems;
using Content.Shared._Mono.Traits.Physical;
using Content.Shared._NF.Bank.Components;
using Content.Shared._NF.Shipyard;
using Content.Shared._NF.Shipyard.Components;
using Content.Shared._NF.Shipyard.Events;
using Content.Shared.Cargo.Components;
using Content.Shared.Stacks;
using Content.Shared.Station.Components;
using Robust.Shared.Containers;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;
using Robust.Shared.Maths;

namespace Content.IntegrationTests.Tests._Mono;

[TestFixture]
public sealed class ShipSaleTest
{
    [Test]
    public async Task StackVariantsAndFilledContainers()
    {
        await using var pair = await PoolManager.GetServerClient();
        var map = await pair.CreateTestMap();
        var server = pair.Server;
        await server.WaitAssertion(() =>
        {
            var pricing = server.System<PricingSystem>();
            foreach (var variant in new[] { "CableApcStack", "CableApcStack10", "CableApcStack1" })
            {
                var cable = server.EntMan.SpawnAttachedTo(variant, map.GridCoords);
                var load = new SaleLoad();
                pricing.GetPriceWithVendingDiscount(cable, map.Grid.Owner, ref load);
                Assert.That(load.PrintableUnits, Is.EqualTo(server.EntMan.GetComponent<StackComponent>(cable).Count), variant);
            }

            var beaker = server.EntMan.SpawnAttachedTo("Beaker", map.GridCoords);
            server.EntMan.EnsureComponent<StaticPriceComponent>(beaker).Price = 25;
            var solutions = server.System<SharedSolutionContainerSystem>();
            Assert.That(solutions.TryGetSolution(beaker, "beaker", out var solution));
            Assert.That(solutions.TryAddReagent(solution.Value, "Nutriment", FixedPoint2.New(10)));
            var filled = new SaleLoad();
            var gross = pricing.GetPriceWithVendingDiscount(beaker, map.Grid.Owner, ref filled);
            Assert.That(gross, Is.EqualTo(45));
            Assert.That(filled.Printables.Single().Key, Is.EqualTo(25));
        });
        await pair.CleanReturnAsync();
    }

    [TestCase(true)]
    [TestCase(false)]
    public async Task ShipResaleSharesLocalAppraisals(bool physical)
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Connected = true, Dirty = true });
        var map = await pair.CreateTestMap();
        var server = pair.Server;
        var entities = server.EntMan;
        var maps = server.System<SharedMapSystem>();
        var yards = server.System<ShipyardSystem>();
        var pricing = server.System<PricingSystem>();
        await server.WaitAssertion(() =>
        {
            yards.SetupShipyardIfNeeded();
            var station = entities.Spawn(null, MapCoordinates.Nullspace);
            entities.AddComponent<StationDataComponent>(station);
            entities.AddComponent<StationSectorServiceHostComponent>(station);
            server.System<StationSystem>().AddGridToStation(station, map.Grid.Owner);
            var ship = maps.CreateGridEntity(map.MapId);
            entities.EnsureComponent<ShuttleComponent>(ship);
            server.System<SharedTransformSystem>().SetLocalPosition(ship, new System.Numerics.Vector2(2, 0));
            maps.SetTile(map.Grid, Vector2i.Right, map.Tile.Tile);
            maps.SetTile(ship, Vector2i.Zero, map.Tile.Tile);
            maps.SetTile(ship, Vector2i.Right, map.Tile.Tile);
            var a = entities.SpawnAttachedTo("AirlockShuttle", new EntityCoordinates(map.Grid, 1.5f, 0.5f));
            var b = entities.SpawnAttachedTo("AirlockShuttle", new EntityCoordinates(ship, 0.5f, 0.5f));
            server.System<DockingSystem>().Dock((a, entities.GetComponent<DockingComponent>(a)), (b, entities.GetComponent<DockingComponent>(b)));

            var counter = new EntityCoordinates(map.Grid, 0.5f, 0.5f);
            var player = entities.SpawnAttachedTo("MobHuman", counter);
            server.PlayerMan.SetAttachedEntity(pair.Player!, player);
            var bank = entities.EnsureComponent<BankAccountComponent>(player);
            if (physical)
                entities.EnsureComponent<IronmanComponent>(player);
            var uid = entities.SpawnAttachedTo("ComputerShipyard", counter);
            var console = entities.GetComponent<ShipyardConsoleComponent>(uid);
            var card = entities.SpawnAttachedTo("PassengerIDCard", counter);
            var deed = entities.EnsureComponent<ShuttleDeedComponent>(card);
            yards.AssignShuttleDeedProperties(deed, ship, "Test", "Seller", false);
            Assert.That(server.System<SharedContainerSystem>().Insert(card, console.TargetIdSlot.ContainerSlot));

            Assert.That(yards.TryAppraiseShip(ship, console, out var empty));
            var hold = new EntityCoordinates(ship, 1.5f, 0.5f);
            var sign = entities.SpawnAttachedTo("WetFloorSign", hold);
            entities.EnsureComponent<StaticPriceComponent>(sign).Price = 10_000_000;
            entities.SpawnAttachedTo("SheetSteel", hold);
            var kept = entities.SpawnAttachedTo("WetFloorSign", hold);
            entities.EnsureComponent<StaticPriceComponent>(kept).Price = 20_000_000;
            entities.EnsureComponent<ShipyardSellConditionComponent>(kept).PreserveOnSale = true;
            Assert.That(yards.TryAppraiseShip(ship, console, out var sale));
            Assert.That(sale.Load.Materials, Is.Positive);
            Assert.That(sale.Load.PrintableUnits, Is.EqualTo(empty.Load.PrintableUnits + 1));
            Assert.That(sale.Appraisal, Is.InRange(10_000_000, 11_000_000));
            var quote = yards.QuoteShipSale((uid, console), player, deed);
            Assert.That(quote.Payout, Is.InRange(1, sale.Proceeds - 1));
            var ui = server.System<SharedUserInterfaceSystem>();
            const ShipyardConsoleUiKey key = ShipyardConsoleUiKey.Shipyard;
            server.System<PowerReceiverSystem>().SetNeedsPower(uid, false);
            ui.OpenUi(uid, key, player);
            void Sell(int expected) => yards.OnSellMessage(uid, console, new ShipyardConsoleSellMessage
            {
                Actor = player, UiKey = key, ExpectedPayout = expected,
            });
            server.System<SaleMarketSystem>().Price(map.Grid.Owner, player, 4_000_000, commit: true);
            var before = pricing.AppraiseForPlayer(kept, player);
            Sell(quote.Payout);
            Assert.That(entities.IsQueuedForDeletion(ship), Is.False);
            Assert.That(ui.TryGetUiState<ShipyardConsoleInterfaceState>(uid, key, out var refreshed));
            Assert.That(refreshed.ShipSellValue, Is.InRange(1, quote.Payout - 1));
            Assert.That(pricing.AppraiseForPlayer(kept, player), Is.EqualTo(before));
            if (!physical)
            {
                server.CfgMan.SetCVar(MonoCVars.DepositEnabled, false);
                Sell(refreshed.ShipSellValue);
                Assert.That(entities.IsQueuedForDeletion(ship), Is.False);
                Assert.That(pricing.AppraiseForPlayer(kept, player), Is.EqualTo(before));
                server.CfgMan.SetCVar(MonoCVars.DepositEnabled, true);
            }

            int Cash() => entities.EntityQuery<StackComponent>().Where(s => s.StackTypeId.Id == "Credit").Sum(s => s.Count);
            var initial = Cash();
            var balance = bank.Balance;
            Sell(refreshed.ShipSellValue);
            Assert.That(entities.IsQueuedForDeletion(ship), Is.True);
            Assert.That(Cash() - initial, Is.EqualTo(physical ? refreshed.ShipSellValue : 0));
            if (!physical)
                Assert.That(bank.Balance, Is.GreaterThan(balance));
            Assert.That(pricing.AppraiseForPlayer(kept, player), Is.LessThan(before));
            server.PlayerMan.SetAttachedEntity(pair.Player!, null);
        });
        await pair.CleanReturnAsync();
    }
}
