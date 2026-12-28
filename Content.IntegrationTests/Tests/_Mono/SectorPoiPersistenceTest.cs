using System.Linq;
using Content.IntegrationTests.Pair;
using Content.Server._Mono.Sector.Persistence;
using Content.Server.Construction.Components;
using Content.Server.Database;
using Content.Server.Doors.Systems;
using Content.Server.GameTicking;
using Content.Server.Lathe;
using Content.Server.Players.PlayTimeTracking;
using Content.Server.Power.EntitySystems;
using Content.Server.Speech.Components;
using Content.Server.StationRecords.Components;
using Content.Server.Telephone;
using Content.Shared._FarHorizons.Power.Generation.FissionGenerator;
using Content.Shared._Mono.Sector.Components;
using Content.Shared._Mono.Sector.Datums;
using Content.Shared._Mono.Sector.Persistence;
using Content.Shared.Access.Components;
using Content.Shared.Access.Systems;
using Content.Shared.CCVar;
using Content.Shared.Clothing.EntitySystems;
using Content.Shared.Construction.Components;
using Content.Shared.DoAfter;
using Content.Shared.Hands.EntitySystems;
using Content.Shared.Instruments;
using Content.Shared.Inventory;
using Content.Shared.Lathe;
using Content.Shared.MagicMirror;
using Content.Shared.Power;
using Content.Shared.Preferences;
using Content.Shared.Research.Prototypes;
using Content.Shared.SmartFridge;
using Content.Shared.Station;
using Content.Shared.StationRecords;
using Content.Shared.Telephone;
using Robust.Shared.Asynchronous;
using Robust.Shared.Containers;
using Robust.Shared.GameObjects;
using Robust.Shared.Map.Components;
using Robust.Shared.Maths;
using Robust.Shared.Network;
using Robust.Shared.Prototypes;

namespace Content.IntegrationTests.Tests._Mono;

[TestFixture]
public sealed class SectorPoiPersistenceTest
{
    private static StationConfig StartPoi(TestPair pair, TestMapData map)
    {
        var server = pair.Server;
        var station = new StationConfig();
        station.gridComponents.Add("PersistentPoi", new(new PersistentPoiComponent
        {
            PersistenceKey = Guid.NewGuid().ToString("N"),
            PersistGrid = true,
        }));
        station.gridComponents.Add("StrategicOutpost", new(new StrategicOutpostComponent()));

        server.EntMan.EventBus.RaiseEvent(EventSource.Local, new LoadingMapsEvent([]));
        server.EntMan.AddComponents(map.Grid, station.gridComponents);
        server.System<SharedMapSystem>().InitializeMap(map.MapId);
        return station;
    }

    private static EntityUid Place(TestPair pair, TestMapData map, string prototype, int x)
    {
        var server = pair.Server;
        var maps = server.System<SharedMapSystem>();
        var tile = new Vector2i(x, 0);
        maps.SetTile(map.Grid, tile, map.Tile.Tile);
        var uid = server.EntMan.SpawnAttachedTo(prototype, maps.GridTileToLocal(map.Grid, map.Grid.Comp, tile));
        if (!server.EntMan.GetComponent<TransformComponent>(uid).Anchored)
            Assert.That(server.System<SharedTransformSystem>().AnchorEntity(uid), Is.True);
        return uid;
    }

    private static void SavePoi(TestPair pair)
    {
        pair.Server.EntMan.EventBus.RaiseEvent(EventSource.Local,
            new GameRunLevelChangedEvent(GameRunLevel.InRound, GameRunLevel.PostRound));
        pair.Server.System<SectorPoiPersistenceSystem>().Flush();
    }

    private static Entity<MapGridComponent> ReloadPoi(TestPair pair, TestMapData map, StationConfig station)
    {
        var server = pair.Server;
        var maps = server.System<SharedMapSystem>();
        var persistence = server.System<SectorPoiPersistenceSystem>();
        maps.DeleteMap(map.MapId);
        server.EntMan.EventBus.RaiseEvent(EventSource.Local, new LoadingMapsEvent([]));
        maps.CreateMap(out var nextMap, runMapInit: false);
        Assert.That(persistence.TryLoadGrid(nextMap, station, default, default, out var grid), Is.True);
        server.EntMan.AddComponents(grid.Value, station.gridComponents);
        maps.InitializeMap(nextMap);
        return grid.Value;
    }

    [Test]
    public async Task RestoresInstalledPartsWithoutRefillingStorage()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Dirty = true });
        var map = await pair.CreateTestMap(initialized: false);
        var server = pair.Server;
        var entities = server.EntMan;
        var maps = server.System<SharedMapSystem>();
        var containers = server.System<SharedContainerSystem>();
        var doors = server.System<DoorSystem>();
        var readers = server.System<AccessReaderSystem>();

        await server.WaitAssertion(() =>
        {
            var station = StartPoi(pair, map);
            EntityUid Part(EntityUid owner, string slot) => containers.GetContainer(owner, slot).ContainedEntities.Single();

            Place(pair, map, "AirlockGlass", 0);
            Place(pair, map, "AirlockHeavyUSSPLocked", 1);
            var custom = Place(pair, map, "Windoor", 2);
            entities.DeleteEntity(Part(custom, "board"));
            Assert.That(entities.TrySpawnInContainer("DoorElectronicsExternal", custom, "board", out _), Is.True);
            var board = Part(custom, "board");
            var reader = entities.GetComponent<AccessReaderComponent>(board);
            readers.SetAccesses(board, reader, ["USSP"]);
            reader.LoggingDisabled = true;

            var empty = Place(pair, map, "Airlock", 3);
            entities.DeleteEntity(Part(empty, "board"));
            var locker = Place(pair, map, "SuitStorageCE", 4);
            Assert.That(containers.GetContainer(locker, "entity_storage").Count, Is.Positive);
            var cleared = Part(Place(pair, map, "AirlockHeavyUSSPLocked", 5), "board");
            readers.SetAccesses(cleared, entities.GetComponent<AccessReaderComponent>(cleared), []);
            var intercom = Place(pair, map, "IntercomCommon", 6);
            Assert.That(containers.GetContainer(intercom, "key_slots").Count, Is.Positive);
            var substation = Place(pair, map, "SubstationWallBasic", 7);
            entities.DeleteEntity(Part(substation, "powercell"));
            Assert.That(entities.TrySpawnInContainer("PowerCellMedium", substation, "powercell", out _), Is.True);
            server.System<BatterySystem>().SetCharge(Part(substation, "powercell"), 42);
            var machine = entities.GetComponent<MachineComponent>(Place(pair, map, "CentrifugeLatheMini", 8));
            entities.DeleteEntity(machine.BoardContainer.ContainedEntities.Single());
            var remaining = machine.PartContainer.Count;
            var computer = Place(pair, map, "ComputerTabletopStationRecords", 9);
            entities.DeleteEntity(Part(computer, "board"));

            SavePoi(pair);
            var grid = ReloadPoi(pair, map, station);
            EntityUid Restored(int x) => maps.GetAnchoredEntities(grid, new Vector2i(x, 0)).Single();

            var user = entities.SpawnAttachedTo(null, maps.GridTileToLocal(grid, grid.Comp, Vector2i.Zero));
            var airlock = Restored(0);
            var power = new PowerChangedEvent(true, 20f);
            entities.EventBus.RaiseLocalEvent(airlock, ref power);
            Assert.That(doors.TryOpen(airlock, user: user), Is.True);

            var locked = Restored(1);
            var windoor = Restored(2);
            var installed = Part(windoor, "board");
            Assert.That(entities.GetComponent<MetaDataComponent>(installed).EntityPrototype!.ID, Is.EqualTo("DoorElectronicsExternal"));
            Assert.That(entities.GetComponent<AccessReaderComponent>(installed).LoggingDisabled, Is.True);
            Assert.That(doors.HasAccess(locked, user), Is.False);
            Assert.That(doors.HasAccess(windoor, user), Is.False);
            Assert.That(doors.HasAccess(Restored(5), user), Is.True);
            entities.AddComponent<AccessComponent>(user);
            Assert.That(server.System<SharedAccessSystem>().TrySetTags(user, ["USSP"]), Is.True);
            Assert.That(doors.HasAccess(locked, user), Is.True);
            Assert.That(doors.HasAccess(windoor, user), Is.True);

            var boardless = Restored(3);
            Assert.That(containers.GetContainer(boardless, "board").Count, Is.Zero);
            Assert.That(doors.HasAccess(boardless, user), Is.False);
            Assert.That(containers.GetContainer(Restored(4), "entity_storage").Count, Is.Zero);
            var radio = Restored(6);
            var radioBoard = Part(radio, "board");
            Assert.That(entities.GetComponent<MetaDataComponent>(radioBoard).EntityPrototype!.ID, Is.EqualTo("IntercomElectronics"));
            Assert.That(containers.GetContainer(radio, "key_slots").Count, Is.Zero);
            var cell = Part(Restored(7), "powercell");
            Assert.That(entities.GetComponent<MetaDataComponent>(cell).EntityPrototype!.ID, Is.EqualTo("PowerCellMedium"));
            var charge = new GetChargeEvent();
            entities.EventBus.RaiseLocalEvent(cell, ref charge);
            Assert.That(charge.CurrentCharge, Is.EqualTo(42));
            var restored = entities.GetComponent<MachineComponent>(Restored(8));
            Assert.That(restored.PartContainer.Count, Is.EqualTo(remaining));
            Assert.That(restored.BoardContainer.Count, Is.Zero);
            Assert.That(containers.GetContainer(Restored(9), "board").Count, Is.Zero);
        });
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task WakeAndAlternateJobRespectPlaytime()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Dirty = true, InLobby = true, Map = "NFDev" });
        var server = pair.Server;
        var ticker = server.System<GameTicker>();
        var timers = server.System<PlayTimeTrackingSystem>();
        var player = pair.Player!;
        await server.WaitPost(() => ticker.StartRound(true));
        await server.WaitAssertion(() =>
        {
            server.CfgMan.SetCVar(CCVars.GameRoleTimers, true);
            Assert.That(timers.IsAllowed(player, "Contractor"), Is.True);
            Assert.That(timers.IsAllowed(player, "MdMedic"), Is.False);
            Assert.That(ticker.CanWake(player, "Contractor"), Is.True);
            Assert.That(ticker.CanWake(player, "Contractor", equipping: true), Is.True);
            Assert.That(ticker.CanWake(player, "MdMedic"), Is.False);
        });
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task WornHelmetStaysLinkedAcrossCryo()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Dirty = true });
        var map = await pair.CreateTestMap();
        var server = pair.Server;
        var entities = server.EntMan;
        var inventory = server.System<InventorySystem>();
        var clothing = server.System<ToggleableClothingSystem>();
        var persistence = server.System<SectorPoiPersistenceSystem>();
        await server.WaitAssertion(() =>
        {
            var body = entities.SpawnAttachedTo("MobHuman", map.GridCoords);
            var suit = entities.SpawnAttachedTo("ClothingOuterHardsuitViperGroupStandard", map.GridCoords);
            EntityUid Helmet(EntityUid owner) => clothing.GetAttachedClothingsList(owner)!.Single(uid =>
                entities.GetComponent<MetaDataComponent>(uid).EntityPrototype!.ID == "ClothingHeadHelmetHardsuitViperGroupStandard");
            var helmet = Helmet(suit);
            Assert.That(inventory.TryEquip(body, suit, "outerClothing", force: true), Is.True);
            Assert.That(inventory.TryEquip(body, helmet, "head", force: true), Is.True);
            Assert.That(persistence.TryPackBody(body, EntityUid.Invalid, "Contractor", out var payload), Is.True);
            entities.DeleteEntity(body);
            Assert.That(persistence.TryStageBody(payload, out var restored, out _, out _), Is.True);
            Assert.That(inventory.TryGetSlotEntity(restored, "outerClothing", out var worn), Is.True);
            Assert.That(inventory.TryGetSlotEntity(restored, "head", out var head), Is.True);
            Assert.That(Helmet(worn!.Value), Is.EqualTo(head));
            entities.DeleteEntity(restored);
        });
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task OccupiedPodStaysReservedUntilWake()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Dirty = true, DummyTicker = false });
        var map = await pair.CreateTestMap(initialized: false);
        var server = pair.Server;
        var entities = server.EntMan;
        var persistence = server.System<SectorPoiPersistenceSystem>();
        var maps = server.System<SharedMapSystem>();
        var hands = server.System<SharedHandsSystem>();
        var db = server.ResolveDependency<IServerDbManager>();
        var tasks = server.ResolveDependency<ITaskManager>();

        T Finish<T>(Task<T> task)
        {
            tasks.BlockWaitOnTask(task);
            return task.GetAwaiter().GetResult();
        }

        await server.WaitAssertion(() =>
        {
            var station = StartPoi(pair, map);
            var account = new NetUserId(Guid.NewGuid());
            var profile = HumanoidCharacterProfile.DefaultWithSpecies("Human").WithCompany("HorizonEnergy");
            Finish(db.InitPrefsAsync(account, profile, default));
            var outpost = entities.GetComponent<StrategicOutpostComponent>(map.Grid);
            outpost.Owner = profile.Company;
            outpost.Control = SectorControl.Controlled;
            var pod = Place(pair, map, "MachineCryoSleepPod", 0);
            var berth = entities.GetComponent<StoredBerthComponent>(pod);
            Place(pair, map, "MachineCryoSleepPod", 1);
            var body = entities.SpawnAttachedTo("MobHuman", map.GridCoords);
            var tool = entities.SpawnAttachedTo("Crowbar", map.GridCoords);
            Assert.That(hands.TryPickup(body, tool), Is.True);
            Assert.That(persistence.TryPackBody(body, EntityUid.Invalid, "Contractor", out var payload), Is.True);
            Assert.That(Finish(persistence.CheckBerthOccupancy(pod)), Is.Null);
            Assert.That(Finish(persistence.StoreOccupant(account, profile.CharacterKey, profile.Company, profile.Company,
                (pod, berth), payload, () => true)), Is.True);

            var grid = ReloadPoi(pair, map, station);
            var stored = Finish(db.GetStoredCharacterAsync(account, profile.CharacterKey));
            Assert.That(stored, Is.Not.Null);
            var target = persistence.FindReturnBerth(stored!);
            Assert.That(target, Is.Not.Null);
            var other = maps.GetAnchoredEntities(grid, new Vector2i(1, 0)).Single();
            Assert.That(Finish(persistence.CheckBerthOccupancy(other)), Is.Null);
            const string occupied = "strategic-sleep-block-occupied";
            Assert.That(Finish(persistence.CheckBerthOccupancy(target!.Berth)), Is.EqualTo(occupied));
            var claim = new CharacterClaim(account, stored!, Guid.NewGuid(), 1);
            var saved = Finish(db.ClaimCharacterAsync(claim));
            Assert.That(saved, Is.Not.Null);
            Assert.That(Finish(persistence.CheckBerthOccupancy(target.Berth)), Is.EqualTo(occupied));
            Assert.That(persistence.TryStageBody(saved!, out var restored, out var job, out _), Is.True);
            Assert.That(job, Is.EqualTo("Contractor"));
            Assert.That(hands.TryGetActiveItem(restored, out var held), Is.True);
            Assert.That(entities.GetComponent<MetaDataComponent>(held!.Value).EntityPrototype!.ID, Is.EqualTo("Crowbar"));
            Assert.That(Finish(db.AdvanceClaimAsync(claim, ClaimStep.Handoff)), Is.True);
            Assert.That(Finish(persistence.CheckBerthOccupancy(target.Berth)), Is.EqualTo(occupied));
            Assert.That(Finish(db.AdvanceClaimAsync(claim, ClaimStep.Complete)), Is.True);
            Assert.That(Finish(persistence.CheckBerthOccupancy(target.Berth)), Is.Null);

            maps.DeleteMap(server.Transform(grid).MapID);
        });
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task RestoresReactorCellsWithoutRefillingEmptySlots()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Dirty = true });
        var map = await pair.CreateTestMap(initialized: false);
        var server = pair.Server;
        var entities = server.EntMan;
        var maps = server.System<SharedMapSystem>();
        await server.WaitAssertion(() =>
        {
            var station = StartPoi(pair, map);
            for (var x = -2; x <= 7; x++)
            for (var y = -2; y <= 2; y++)
                maps.SetTile(map.Grid, new Vector2i(x, y), map.Tile.Tile);
            var normal = entities.GetComponent<NuclearReactorComponent>(Place(pair, map, "NuclearReactorNormal", 0));
            var small = entities.GetComponent<NuclearReactorComponent>(Place(pair, map, "NuclearReactorSmall", 6));
            Array.Clear(normal.ComponentGrid);
            Array.Clear(small.ComponentGrid);
            var rod = entities.SpawnAttachedTo("UraniumReactorFuelRod", map.GridCoords);
            var fuel = new ReactorPartComponent(entities.GetComponent<ReactorPartComponent>(rod))
            {
                ProtoId = "UraniumReactorFuelRod",
                Temperature = 451,
                MeltHealth = 57,
            };
            entities.DeleteEntity(rod);
            normal.ComponentGrid[1, 5] = fuel;
            normal.ControlRodInsertion = 0.75f;
            SavePoi(pair);
            var grid = ReloadPoi(pair, map, station);
            NuclearReactorComponent Restored(int x) => entities.GetComponent<NuclearReactorComponent>(
                maps.GetAnchoredEntities(grid, new Vector2i(x, 0)).Single());
            var reactor = Restored(0);
            var restored = reactor.ComponentGrid[1, 5];
            Assert.That(restored?.ProtoId.Id, Is.EqualTo("UraniumReactorFuelRod"));
            Assert.That(restored!.Temperature, Is.EqualTo(451));
            Assert.That(restored.MeltHealth, Is.EqualTo(57));
            Assert.That(reactor.TemperatureGrid[1, 5], Is.EqualTo(451));
            Assert.That(reactor.ControlRodInsertion, Is.EqualTo(0.75f));
            Assert.That(reactor.VisualData.Keys, Is.EquivalentTo(new[] { new Vector2i(1, 5) }));
            Assert.That(reactor.ComponentGrid.OfType<ReactorPartComponent>().Count(), Is.EqualTo(1));
            Assert.That(Restored(6).ComponentGrid.OfType<ReactorPartComponent>(), Is.Empty);
        });
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task SavesPoiWithActiveEquipment()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Dirty = true });
        var map = await pair.CreateTestMap(initialized: false);
        var server = pair.Server;
        var entities = server.EntMan;
        var maps = server.System<SharedMapSystem>();

        await server.WaitAssertion(() =>
        {
            var station = StartPoi(pair, map);
            entities.GetComponent<StrategicOutpostComponent>(map.Grid).Balance = 1234;

            var centrifuge = Place(pair, map, "CentrifugeLatheMini", 0);
            var machine = entities.GetComponent<MachineComponent>(centrifuge);
            var board = machine.BoardContainer.ContainedEntities.Single();
            entities.GetComponent<MachineBoardComponent>(board).Flatpackable = true;
            var partCount = machine.PartContainer.Count;
            Assert.That(partCount, Is.Positive);
            var lathe = entities.GetComponent<LatheComponent>(centrifuge);
            lathe.Loop = true;
            ProtoId<LatheRecipePrototype> recipe = "UraniumCentrifugeProcessingMini";
            var lathes = server.System<LatheSystem>();
            Assert.That(lathes.TryAddToQueue(centrifuge, server.ProtoMan.Index(recipe), 2, canDebt: true), Is.True);

            var fridge = Place(pair, map, "SmartFridge", 1);
            var inventory = entities.GetComponent<SmartFridgeComponent>(fridge);
            Assert.That(entities.TrySpawnInContainer("Beaker", fridge, inventory.Container, out _), Is.True);

            var records = Place(pair, map, "ComputerTabletopStationRecords", 2);
            var search = new SetStationRecordFilter(StationRecordFilterType.Name, "Test")
            {
                UiKey = GeneralStationRecordConsoleKey.Key,
            };
            entities.EventBus.RaiseLocalEvent(records, search);

            var user = entities.SpawnAttachedTo(null, map.GridCoords);
            var caller = Place(pair, map, "Holopad", 3);
            var receiver = Place(pair, map, "Holopad", 4);
            var phone = entities.GetComponent<TelephoneComponent>(receiver);
            server.System<TelephoneSystem>().CallTelephone((caller, entities.GetComponent<TelephoneComponent>(caller)),
                (receiver, phone), user, new TelephoneCallOptions { IgnoreRange = true, ForceConnect = true, MuteReceiver = true });

            var mirror = Place(pair, map, "Mirror", 5);
            entities.GetComponent<MagicMirrorComponent>(mirror).DoAfter = new DoAfterId(user, 1);
            var piano = Place(pair, map, "PianoInstrument", 6);
            entities.AddComponent<ActiveInstrumentComponent>(piano).Tracks = [new MidiTrack()];

            SavePoi(pair);
            Assert.That(lathe.Queue, Has.Count.EqualTo(1));
            Assert.That(inventory.ContainedEntries, Is.Not.Empty);
            Assert.That(entities.GetComponent<GeneralStationRecordConsoleComponent>(records).Filter, Is.Not.Null);
            Assert.That(phone.LastCallerId, Is.Not.Null);
            Assert.That(phone.CurrentState, Is.EqualTo(TelephoneState.InCall));

            var grid = ReloadPoi(pair, map, station);
            Assert.That(entities.GetComponent<StrategicOutpostComponent>(grid).Balance, Is.EqualTo(1234));

            EntityUid Restored(int x) => maps.GetAnchoredEntities(grid, new Vector2i(x, 0)).Single();

            var restoredMachine = entities.GetComponent<MachineComponent>(Restored(0));
            var restoredBoard = restoredMachine.BoardContainer.ContainedEntities.Single();
            Assert.That(entities.GetComponent<MachineBoardComponent>(restoredBoard).Flatpackable, Is.True);
            Assert.That(restoredMachine.PartContainer.Count, Is.EqualTo(partCount));
            var restoredLathe = entities.GetComponent<LatheComponent>(Restored(0));
            Assert.That(restoredLathe.Loop, Is.True);
            Assert.That(restoredLathe.Queue, Is.Empty);
            Assert.That(entities.GetComponent<SmartFridgeComponent>(Restored(1)).ContainedEntries, Is.Empty);
            Assert.That(entities.GetComponent<GeneralStationRecordConsoleComponent>(Restored(2)).Filter, Is.Null);
            Assert.That(entities.HasComponent<ActiveListenerComponent>(Restored(3)), Is.False);
            var restoredPhone = entities.GetComponent<TelephoneComponent>(Restored(4));
            Assert.That(restoredPhone.CurrentState, Is.EqualTo(TelephoneState.Idle));
            Assert.That(restoredPhone.Muted, Is.False);
            Assert.That(restoredPhone.LastCallerId, Is.Null);
            Assert.That(entities.GetComponent<MagicMirrorComponent>(Restored(5)).DoAfter, Is.Null);
            Assert.That(entities.HasComponent<ActiveInstrumentComponent>(Restored(6)), Is.False);
        });
        await pair.CleanReturnAsync();
    }
}
