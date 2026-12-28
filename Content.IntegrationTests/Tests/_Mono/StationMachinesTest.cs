using System.Linq;
using Content.Server._Mono.Sector.Control;
using Content.Server._Mono.Sector.Depot;
using Content.Server._NF.Atmos.Components;
using Content.Server._NF.Cargo.Components;
using Content.Server._NF.PublicTransit;
using Content.Server._NF.PublicTransit.Components;
using Content.Server._NF.Shipyard.Systems;
using Content.Server.Atmos.EntitySystems;
using Content.Server.Cargo.Components;
using Content.Server.GameTicking;
using Content.Server.Power.Components;
using Content.Server.Power.EntitySystems;
using Content.Shared._Crescent.Hardpoints;
using Content.Shared._Crescent.ShipShields;
using Content.Shared._FarHorizons.Power.Generation.FissionGenerator;
using Content.Shared._Mono.Company;
using Content.Shared._Mono.Sector.Components;
using Content.Shared._Mono.Sector.UI;
using Content.Shared._NF.Atmos.BUI;
using Content.Shared._NF.Atmos.Events;
using Content.Shared._NF.Bank.Components;
using Content.Shared._NF.CCVar;
using Content.Shared._NF.Shipyard;
using Content.Shared.Atmos;
using Content.Shared.Cargo;
using Content.Shared.Cargo.BUI;
using Content.Shared.Cargo.Events;
using Content.Shared.Construction.Components;
using Content.Shared.Stacks;
using Robust.Shared;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Robust.Shared.Maths;

namespace Content.IntegrationTests.Tests._Mono;

[TestFixture]
public sealed class StationMachinesTest
{
    [Test]
    public async Task InstallsCatalogueAndBindsMachinesToSite()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Dirty = true });
        var map = await pair.CreateTestMap();
        var server = pair.Server;
        var entities = server.EntMan;
        var maps = server.System<SharedMapSystem>();
        var transform = server.System<SharedTransformSystem>();
        var control = server.System<StrategicControlSystem>();
        var depot = server.System<StrategicDepotSystem>();
        var grid = map.Grid;
        await server.WaitAssertion(() =>
        {
            var site = entities.AddComponent<StrategicOutpostComponent>(grid);
            var actor = entities.SpawnAttachedTo(null, map.GridCoords);
            var company = entities.AddComponent<CompanyComponent>(actor);
            company.CompanyName = "HorizonEnergy";
            depot.ResetClaim(site, company.CompanyName);
            site.Balance = 500_000_000;
            site.ControlSeconds[company.CompanyName.Id] = 43200;
            for (var x = -3; x <= 15; x++)
            for (var y = -3; y <= 3; y++)
                maps.SetTile(grid, new Vector2i(x, y), map.Tile.Tile);
            StrategicMountLayout Survey() => control.Survey(grid, site, default, out _);
            var layout = Survey();
            var shipyard = layout.Machines.Single(m => m.Prototype == "ComputerShipyard");
            Assert.That(shipyard.Price, Is.GreaterThan(layout.Machines.Single(m => m.Prototype == "SellOnlyCarrierComputer").Price));
            var fortress = layout.Machines.Single(m => m.Prototype == "ShieldGeneratorPOI");
            Assert.That(fortress.RequiredSeconds, Is.EqualTo(43200));
            Assert.That(fortress.Price, Is.GreaterThan(shipyard.Price));
            Assert.That(layout.Machines.Max(m => m.RequiredSeconds), Is.EqualTo(43200));
            Assert.That(layout.Machines.Count(m => m.RequiredSeconds <= 3600), Is.LessThan(3));
            foreach (var offer in layout.Machines)
            {
                var pos = new Vector2i(0, 0);
                var request = new StrategicMountRequest { Machine = offer.Index, Tile = pos };
                var balance = site.Balance;
                Assert.That(control.PlaceMachine(grid, site, actor, layout, request), Is.Null, offer.Prototype);
                Assert.That(site.Balance, Is.EqualTo(balance - offer.Price), offer.Prototype);
                var uid = maps.GetAnchoredEntities(grid, pos).Single(entities.HasComponent<StrategicMachineComponent>);
                var binding = entities.GetComponent<StrategicMachineComponent>(uid);
                Assert.That(binding.Grid, Is.EqualTo(grid.Owner));
                Assert.That(entities.GetComponent<MetaDataComponent>(uid).EntityPrototype!.ID, Is.EqualTo(offer.Prototype));
                Assert.That(entities.HasComponent<AnchorableComponent>(uid), Is.EqualTo(!binding.MenuOnly), offer.Prototype);
                Assert.That(entities.HasComponent<StrategicMovableEquipmentComponent>(uid), Is.EqualTo(!binding.MenuOnly), offer.Prototype);
                if (offer == fortress)
                {
                    Assert.That(binding.MenuOnly, Is.True);
                    Assert.That(entities.HasComponent<ShipShieldEmitterComponent>(uid), Is.True);
                }
                if (offer.Prototype is "ComputerStrategicGasSale" or "ComputerStrategicCargoSale")
                {
                    var rate = entities.GetComponent<MarketModifierComponent>(uid);
                    Assert.That(rate.Mod, Is.EqualTo(0.5f));
                    Assert.That(rate.Buy, Is.False);
                    if (offer.Prototype == "ComputerStrategicCargoSale")
                        Assert.That(entities.GetComponent<CargoPalletConsoleComponent>(uid).ApplyMarketModifierToTotal, Is.True);
                }
                if (binding.MenuOnly)
                {
                    var next = Survey();
                    Assert.That(next.Sites.Single().Index, Is.EqualTo(offer.Index));
                    request.Source = pos;
                    request.Tile = new Vector2i(10, 0);
                    if (offer.Rotatable)
                        request.Rotation = 1;
                    if (entities.TryGetComponent<NuclearReactorComponent>(uid, out var reactor))
                    {
                        reactor.Temperature = 500;
                        Assert.That(control.PlaceMachine(grid, site, actor, next, request), Is.EqualTo("strategic-machine-stop"));
                        reactor.Temperature = 300;
                        Array.Clear(reactor.ComponentGrid);
                    }
                    Assert.That(control.PlaceMachine(grid, site, actor, next, request), Is.Null, offer.Prototype);
                    Assert.That(maps.GetAnchoredEntities(grid, request.Tile), Does.Contain(uid));
                    Assert.That(entities.IsQueuedForDeletion(uid), Is.False);
                    Assert.That(site.Balance, Is.EqualTo(balance - offer.Price));
                }
                entities.DeleteEntity(uid);
            }

            var yards = server.System<ShipyardSystem>();
            foreach (var (owner, model, key) in new[]
            {
                ("TSF", "ComputerShipyardNfsd", ShipyardConsoleUiKey.Security),
                ("USSP", "ComputerShipyardUSSP", ShipyardConsoleUiKey.Ussp),
                ("PDV", "ComputerShipyardBlackMarket", ShipyardConsoleUiKey.BlackMarket),
                ("MMC", "ComputerShipyardMMC", ShipyardConsoleUiKey.Mieyo),
                ("Colonial", "ComputerShipyardSr", ShipyardConsoleUiKey.Sr),
                ("MD", "ComputerShipyardMedical", ShipyardConsoleUiKey.Medical),
                ("Underground", "ComputerShipyardSyndicate", ShipyardConsoleUiKey.Syndicate),
                ("TheViperGroup", "ComputerShipyardViper", ShipyardConsoleUiKey.Viper),
                ("DrakeIndustries", "ComputerShipyardDrakeIndustries", ShipyardConsoleUiKey.DrakeIndustries),
                ("SteelHammerManufacturing", "ComputerShipyardSHM", ShipyardConsoleUiKey.SHM),
            })
            {
                depot.ResetClaim(site, owner);
                company.CompanyName = owner;
                site.ControlSeconds[owner] = 43200;
                var current = Survey();
                Assert.That(current.Machines[shipyard.Index].Prototype, Is.EqualTo(model));
                Assert.That(control.PlaceMachine(grid, site, actor, current, new StrategicMountRequest { Machine = shipyard.Index }), Is.Null);
                var installed = maps.GetAnchoredEntities(grid, Vector2i.Zero).Single(entities.HasComponent<StrategicMachineComponent>);
                var (available, locked) = yards.GetAvailableShuttles(installed, key);
                Assert.That(available.Count + locked.Count, Is.Positive, model);
                entities.DeleteEntity(installed);
            }
            depot.ResetClaim(site, "TheViperGroup");
            site.ControlSeconds["TheViperGroup"] = 43200;
            var yard = Survey().Machines[shipyard.Index];
            Assert.That(yard.Prototype, Is.EqualTo("ComputerShipyardViper"));
            var buy = new StrategicMountRequest { Machine = yard.Index };
            company.CompanyName = "TheViperGroup";
            Assert.That(control.PlaceMachine(grid, site, actor, Survey(), buy), Is.Null);
            company.CompanyName = "HorizonEnergy";
            var console = maps.GetAnchoredEntities(grid, Vector2i.Zero).Single(entities.HasComponent<StrategicMachineComponent>);
            var machine = entities.GetComponent<StrategicMachineComponent>(console);
            Assert.That(control.MachineInService((console, machine), actor), Is.False);
            var wrench = new UnanchorAttemptEvent(actor, actor);
            entities.EventBus.RaiseLocalEvent(console, wrench);
            Assert.That(wrench.Cancelled, Is.True);
            company.CompanyName = "TheViperGroup";
            Assert.That(control.MachineInService((console, machine), actor), Is.True);
            wrench = new UnanchorAttemptEvent(actor, actor);
            entities.EventBus.RaiseLocalEvent(console, wrench);
            Assert.That(wrench.Cancelled, Is.False);
            depot.ResetClaim(site, "TSF");
            Assert.That(control.MachineInService((console, machine), actor), Is.False);
            transform.Unanchor(console);
            Assert.That(entities.IsQueuedForDeletion(console), Is.False);
            transform.SetCoordinates(console, new EntityCoordinates(map.MapUid, 0, 0));
            Assert.That(entities.IsQueuedForDeletion(console), Is.True);
        });
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task CargoAndGasPayHalfTheNormalAppraisal()
    {
        await using var pair = await PoolManager.GetServerClient();
        var map = await pair.CreateTestMap();
        var server = pair.Server;
        var entities = server.EntMan;
        var maps = server.System<SharedMapSystem>();
        var ui = server.System<SharedUserInterfaceSystem>();
        await server.WaitAssertion(() =>
        {
            for (var x = 0; x <= 6; x++)
                maps.SetTile(map.Grid, new Vector2i(x, 0), map.Tile.Tile);
            EntityUid Place(string id, int x) => entities.SpawnAttachedTo(id, new EntityCoordinates(map.Grid, x + 0.5f, 0.5f));
            int Cash() => entities.EntityQuery<StackComponent, TransformComponent>()
                .Where(e => e.Item2.GridUid == map.Grid.Owner && e.Item1.StackTypeId.Id == "Credit").Sum(e => e.Item1.Count);
            int Cargo(EntityUid uid)
            {
                entities.EventBus.RaiseLocalEvent(uid, new CargoPalletAppraiseMessage());
                Assert.That(ui.TryGetUiState<CargoPalletConsoleInterfaceState>(uid, CargoPalletConsoleUiKey.Sale, out var state), Is.True);
                Assert.That(state.Count, Is.EqualTo(2));
                return state.Appraisal;
            }
            int GasPrice(EntityUid uid)
            {
                entities.EventBus.RaiseLocalEvent(uid, new GasSaleRefreshMessage());
                Assert.That(ui.TryGetUiState<GasSaleConsoleBoundUserInterfaceState>(uid, GasSaleConsoleUiKey.Key, out var state), Is.True);
                return state.Appraisal;
            }
            var normal = Place("ComputerPalletConsoleNFNormalMarket", 0);
            var strategic = Place("ComputerStrategicCargoSale", 1);
            Place("CargoPalletSell", 2);
            Place("IngotGold", 2);
            entities.EnsureComponent<IgnoreMarketModifierComponent>(Place("SheetSteel", 2));
            var credits = Cargo(normal) / 2;
            Assert.That(credits, Is.Positive);
            Assert.That(Cargo(strategic), Is.EqualTo(credits));
            entities.EventBus.RaiseLocalEvent(strategic, new CargoPalletSellMessage());
            Assert.That(Cash(), Is.EqualTo(credits));
            var gas = Place("ComputerStrategicGasSale", 4);
            var point = Place("GasSalePoint", 5);
            var tank = new GasMixture();
            tank.AdjustMoles(Gas.Oxygen, 1000);
            server.System<AtmosphereSystem>().Merge(entities.GetComponent<GasSalePointComponent>(point).GasStorage, tank);
            var value = GasPrice(Place("GasSaleConsole", 6)) / 2;
            Assert.That(value, Is.Positive);
            Assert.That(GasPrice(gas), Is.EqualTo(value));
            entities.EventBus.RaiseLocalEvent(gas, new GasSaleSellMessage());
            Assert.That(Cash(), Is.EqualTo(credits + value));
        });
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task BusStopFollowsIdleOwnerAndInvalidatesPendingDestination()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Dirty = true, InLobby = true, Map = "NFDev" });
        var server = pair.Server;
        var entities = server.EntMan;
        var maps = server.System<SharedMapSystem>();
        var ticker = server.System<GameTicker>();
        var depot = server.System<StrategicDepotSystem>();
        var transit = server.System<PublicTransitSystem>();
        var ui = server.System<SharedUserInterfaceSystem>();
        var key = StrategicControlUiKey.Key;
        var actor = EntityUid.Invalid;
        var terminal = EntityUid.Invalid;
        Entity<MapGridComponent> grid = default;
        await server.WaitPost(() =>
        {
            server.CfgMan.SetCVar(NFCCVars.PublicTransit, false);
            ticker.StartRound(true);
        });
        var map = await pair.CreateTestMap();
        await server.WaitPost(() =>
        {
            grid = maps.CreateGridEntity(ticker.DefaultMap);
            server.System<SharedTransformSystem>().SetWorldPosition(grid, new System.Numerics.Vector2(1000, 7000));
            maps.SetTile(grid, Vector2i.Zero, map.Tile.Tile);
            maps.SetTile(grid, Vector2i.Left, map.Tile.Tile);
            var site = entities.AddComponent<StrategicOutpostComponent>(grid);
            depot.ResetClaim(site, "TSF");
            terminal = entities.SpawnAttachedTo("ComputerStrategicControlTerminal", new EntityCoordinates(grid, 0.5f, 0.5f));
            server.System<PowerReceiverSystem>().SetNeedsPower(terminal, false);
            actor = entities.SpawnAttachedTo("MobHuman", new EntityCoordinates(grid, -0.5f, 0.5f));
            entities.EnsureComponent<CompanyComponent>(actor).CompanyName = "TheViperGroup";
            server.PlayerMan.SetAttachedEntity(pair.Player!, actor);
        });
        await pair.RunTicksSync(4);
        await server.WaitAssertion(() =>
        {
            var site = entities.GetComponent<StrategicOutpostComponent>(grid);
            entities.GetComponent<ApcPowerReceiverComponent>(terminal).Powered = true;
            ui.OpenUi(terminal, key, actor);
            Assert.That(depot.CanOperateControl(terminal, actor, grid), Is.True);
            var expected = new StrategicBusStop(entities.GetNetEntity(grid), site.ControlRevision, false);
            void Toggle(StrategicBusStop stop) => entities.EventBus.RaiseLocalEvent(terminal,
                new StrategicControlToggleBusStopMessage { Actor = actor, UiKey = key, Expected = stop });
            Toggle(expected);
            Assert.That(transit.GetBusStopOverride(grid), Is.Null);
            entities.GetComponent<CompanyComponent>(actor).CompanyName = "TSF";
            depot.StartRelinquish(grid, site);
            Toggle(expected);
            Assert.That(transit.GetBusStopOverride(grid), Is.Null);
            depot.CancelClaim(grid, site);
            Toggle(expected);
            Assert.That(transit.GetBusStopOverride(grid), Is.Null);
            expected.ControlRevision = site.ControlRevision;
            Assert.That(depot.TryGetActorCompany(actor, out var current), Is.True);
            Assert.That(current, Is.EqualTo(site.Owner));
            Assert.That(transit.TryGetBusStop(grid, out var enabled), Is.True);
            Assert.That(enabled, Is.False);
            Toggle(expected);
            Assert.That(transit.GetBusStopOverride(grid), Is.True);
            Toggle(expected);
            Assert.That(transit.StationList.Count(g => g == grid.Owner), Is.EqualTo(1));
            var shuttle = entities.AddComponent<TransitShuttleComponent>(map.Grid);
            transit.Counter = transit.StationList.IndexOf(grid.Owner);
            Assert.That(transit.EnsureNextStation(shuttle), Is.True);
            Assert.That(shuttle.NextStation, Is.EqualTo(grid.Owner));
            Toggle(expected with { Enabled = true });
            Assert.That(shuttle.NextStation.Valid, Is.False);
            Assert.That(transit.StationList, Does.Not.Contain(grid.Owner));
            entities.AddComponent<StationTransitComponent>(grid);
            Assert.That(transit.StationList, Does.Not.Contain(grid.Owner));
            transit.SetBusStopOverride(grid, null);
            Assert.That(transit.StationList, Does.Contain(grid.Owner));
            server.PlayerMan.SetAttachedEntity(pair.Player!, null);
            entities.DeleteEntity(grid);
            Assert.That(transit.StationList, Does.Not.Contain(grid.Owner));
        });
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task RotationObstructionsAndHardpointSpacing()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Dirty = true });
        var map = await pair.CreateTestMap();
        var server = pair.Server;
        var entities = server.EntMan;
        var grid = map.Grid;
        var maps = server.System<SharedMapSystem>();
        var control = server.System<StrategicControlSystem>();
        var depot = server.System<StrategicDepotSystem>();
        await server.WaitAssertion(() =>
        {
            var site = entities.AddComponent<StrategicOutpostComponent>(grid);
            depot.ResetClaim(site, "TSF");
            var actor = entities.SpawnAttachedTo(null, map.GridCoords);
            for (var x = -1; x <= 15; x++)
            for (var y = -1; y <= 1; y++)
                maps.SetTile(grid, new Vector2i(x, y), map.Tile.Tile);
            EntityUid Place(string id, int x) => entities.SpawnAttachedTo(id, maps.GridTileToLocal(grid, grid.Comp, new Vector2i(x, 0)));
            var mount = Place("HardpointBallisticLight", -1);
            entities.AddComponent<StrategicHardpointComponent>(mount).Grid = grid.Owner;
            Place("HardpointBallisticLight", 5);
            StrategicMountLayout Survey() => control.Survey(grid, site, default, out _);
            var layout = Survey();
            var offer = layout.Machines.Single(m => m.Prototype == "TurbineSmall");
            var request = new StrategicMountRequest { Machine = offer.Index, Rotation = 1 };
            string Install() => control.PlaceMachine(grid, site, actor, Survey(), request);
            site.Balance = offer.Price;
            Assert.That(Install(), Is.EqualTo("strategic-machine-time"));
            site.ControlSeconds["TSF"] = offer.RequiredSeconds;
            request.Rotation = 4;
            Assert.That(Install(), Is.EqualTo("strategic-mount-stale"));
            request.Rotation = 0;
            Assert.That(Install(), Is.EqualTo("strategic-mount-blocked"));
            request.Rotation = 1;
            var edge = new Vector2i(1, -1);
            maps.SetTile(grid, edge, Tile.Empty);
            Assert.That(Install(), Is.EqualTo("strategic-machine-floor"));
            maps.SetTile(grid, edge, map.Tile.Tile);
            var wall = entities.SpawnAttachedTo("WallSolid", maps.GridTileToLocal(grid, grid.Comp, edge));
            Assert.That(Install(), Is.EqualTo("strategic-mount-blocked"));
            entities.DeleteEntity(wall);
            Assert.That(site.Balance, Is.EqualTo(offer.Price));
            Assert.That(Install(), Is.Null);
            Assert.That(site.Balance, Is.Zero);
            Assert.That(Install(), Is.EqualTo("strategic-control-insufficient"));
            var installed = Survey();
            Assert.That(installed.Used, Is.EqualTo(layout.Used));
            Assert.That(installed.Sites.Single().Rotation, Is.EqualTo(1));
            Assert.That(installed.Blocker(new Vector2i(1, -1), 0), Is.EqualTo("strategic-mount-blocked"));
            Assert.That(control.MoveHardpoint(grid, installed, actor, new(-1, 0), new(7, 0)), Is.EqualTo("strategic-mount-close"));
            Assert.That(control.MoveHardpoint(grid, installed, actor, new(-1, 0), new(14, 0)), Is.Null);
            Assert.That(maps.GetAnchoredEntities(grid, new Vector2i(14, 0)), Does.Contain(mount));
            Assert.That(entities.IsQueuedForDeletion(mount), Is.False);
            Assert.That(Survey().Used, Is.EqualTo(layout.Used));
            Assert.That(entities.GetComponent<HardpointComponent>(mount).anchoring, Is.Null);

            server.CfgMan.SetCVar(CVars.GridSplitting, true);
            for (var x = 16; x <= 23; x++)
                maps.SetTile(grid, new Vector2i(x, 0), map.Tile.Tile);
            site.ControlSeconds["TSF"] = 43200;
            site.Balance = 20_000_000;
            var equipment = new[] { "CrateMachine", "ComputerStrategicCargoSale", "StrategicResourcePad" };
            var detached = new EntityUid[equipment.Length];
            for (var i = 0; i < equipment.Length; i++)
            {
                var tile = new Vector2i(18 + i, 0);
                request = new StrategicMountRequest { Tile = tile, Machine = layout.Machines.Single(m => m.Prototype == equipment[i]).Index };
                Assert.That(Install(), Is.Null);
                detached[i] = maps.GetAnchoredEntities(grid, tile).Single(entities.HasComponent<StrategicMachineComponent>);
            }
            maps.SetTile(grid, new Vector2i(16, 0), Tile.Empty);
            foreach (var uid in detached)
            {
                Assert.That(server.Transform(uid).GridUid, Is.Not.EqualTo(grid.Owner));
                Assert.That(entities.IsQueuedForDeletion(uid), Is.True);
            }
            Assert.That(entities.IsQueuedForDeletion(mount), Is.False);
        });
        await pair.CleanReturnAsync();
    }
}
