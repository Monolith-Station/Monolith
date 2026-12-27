using System.Linq;
using Content.IntegrationTests.Pair;
using Content.Server._Mono.Sector.Persistence;
using Content.Server.Doors.Systems;
using Content.Server.GameTicking;
using Content.Server.Lathe;
using Content.Server.Speech.Components;
using Content.Server.StationRecords.Components;
using Content.Server.Telephone;
using Content.Shared._Mono.Sector.Components;
using Content.Shared._Mono.Sector.Persistence;
using Content.Shared.Access.Components;
using Content.Shared.Access.Systems;
using Content.Shared.DoAfter;
using Content.Shared.Instruments;
using Content.Shared.Lathe;
using Content.Shared.MagicMirror;
using Content.Shared.Power;
using Content.Shared.Research.Prototypes;
using Content.Shared.SmartFridge;
using Content.Shared.Station;
using Content.Shared.StationRecords;
using Content.Shared.Telephone;
using Robust.Shared.Containers;
using Robust.Shared.GameObjects;
using Robust.Shared.Map.Components;
using Robust.Shared.Maths;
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
    public async Task RestoresDoorElectronics()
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
            EntityUid Board(EntityUid door) => containers.GetContainer(door, "board").ContainedEntities.Single();

            Place(pair, map, "AirlockGlass", 0);
            Place(pair, map, "AirlockHeavyUSSPLocked", 1);
            var custom = Place(pair, map, "Windoor", 2);
            entities.DeleteEntity(Board(custom));
            Assert.That(entities.TrySpawnInContainer("DoorElectronicsExternal", custom, "board", out _), Is.True);
            var board = Board(custom);
            readers.SetAccesses(board, entities.GetComponent<AccessReaderComponent>(board), ["USSP"]);

            var empty = Place(pair, map, "Airlock", 3);
            entities.DeleteEntity(Board(empty));
            var locker = Place(pair, map, "SuitStorageCE", 4);
            Assert.That(containers.GetContainer(locker, "entity_storage").Count, Is.Positive);
            var cleared = Board(Place(pair, map, "AirlockHeavyUSSPLocked", 5));
            readers.SetAccesses(cleared, entities.GetComponent<AccessReaderComponent>(cleared), []);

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
            var electronics = entities.GetComponent<MetaDataComponent>(Board(windoor));
            Assert.That(electronics.EntityPrototype!.ID, Is.EqualTo("DoorElectronicsExternal"));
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
