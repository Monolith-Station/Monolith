using System.Linq;
using Content.Server._Mono.Sector.Persistence;
using Content.Server.GameTicking;
using Content.Server.Lathe;
using Content.Server.Speech.Components;
using Content.Server.StationRecords.Components;
using Content.Server.Telephone;
using Content.Shared._Mono.Sector.Components;
using Content.Shared._Mono.Sector.Persistence;
using Content.Shared.DoAfter;
using Content.Shared.Instruments;
using Content.Shared.Lathe;
using Content.Shared.MagicMirror;
using Content.Shared.Research.Prototypes;
using Content.Shared.SmartFridge;
using Content.Shared.Station;
using Content.Shared.StationRecords;
using Content.Shared.Telephone;
using Robust.Shared.GameObjects;
using Robust.Shared.Maths;
using Robust.Shared.Prototypes;

namespace Content.IntegrationTests.Tests._Mono;

[TestFixture]
public sealed class SectorPoiPersistenceTest
{
    [Test]
    public async Task SavesPoiWithActiveEquipment()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Dirty = true });
        var map = await pair.CreateTestMap(initialized: false);
        var server = pair.Server;
        var entities = server.EntMan;
        var maps = server.System<SharedMapSystem>();
        var persistence = server.System<SectorPoiPersistenceSystem>();
        var station = new StationConfig();
        station.gridComponents.Add("PersistentPoi", new(new PersistentPoiComponent
        {
            PersistenceKey = Guid.NewGuid().ToString("N"),
            PersistGrid = true,
        }));
        station.gridComponents.Add("StrategicOutpost", new(new StrategicOutpostComponent()));

        await server.WaitAssertion(() =>
        {
            entities.EventBus.RaiseEvent(EventSource.Local, new LoadingMapsEvent([]));
            entities.AddComponents(map.Grid, station.gridComponents);
            maps.InitializeMap(map.MapId);
            entities.GetComponent<StrategicOutpostComponent>(map.Grid).Balance = 1234;

            EntityUid Place(string prototype, int x)
            {
                var tile = new Vector2i(x, 0);
                maps.SetTile(map.Grid, tile, map.Tile.Tile);
                var uid = entities.SpawnAttachedTo(prototype, maps.GridTileToLocal(map.Grid, map.Grid.Comp, tile));
                if (!entities.GetComponent<TransformComponent>(uid).Anchored)
                    Assert.That(server.System<SharedTransformSystem>().AnchorEntity(uid), Is.True);
                return uid;
            }

            var centrifuge = Place("CentrifugeLatheMini", 0);
            var lathe = entities.GetComponent<LatheComponent>(centrifuge);
            lathe.Loop = true;
            ProtoId<LatheRecipePrototype> recipe = "UraniumCentrifugeProcessingMini";
            var lathes = server.System<LatheSystem>();
            Assert.That(lathes.TryAddToQueue(centrifuge, server.ProtoMan.Index(recipe), 2, canDebt: true), Is.True);

            var fridge = Place("SmartFridge", 1);
            var inventory = entities.GetComponent<SmartFridgeComponent>(fridge);
            Assert.That(entities.TrySpawnInContainer("Beaker", fridge, inventory.Container, out _), Is.True);

            var records = Place("ComputerTabletopStationRecords", 2);
            var search = new SetStationRecordFilter(StationRecordFilterType.Name, "Test")
            {
                UiKey = GeneralStationRecordConsoleKey.Key,
            };
            entities.EventBus.RaiseLocalEvent(records, search);

            var user = entities.SpawnAttachedTo(null, map.GridCoords);
            var caller = Place("Holopad", 3);
            var receiver = Place("Holopad", 4);
            var phone = entities.GetComponent<TelephoneComponent>(receiver);
            server.System<TelephoneSystem>().CallTelephone((caller, entities.GetComponent<TelephoneComponent>(caller)),
                (receiver, phone), user, new TelephoneCallOptions { IgnoreRange = true, ForceConnect = true, MuteReceiver = true });

            var mirror = Place("Mirror", 5);
            entities.GetComponent<MagicMirrorComponent>(mirror).DoAfter = new DoAfterId(user, 1);
            var piano = Place("PianoInstrument", 6);
            entities.AddComponent<ActiveInstrumentComponent>(piano).Tracks = [new MidiTrack()];

            entities.EventBus.RaiseEvent(EventSource.Local,
                new GameRunLevelChangedEvent(GameRunLevel.InRound, GameRunLevel.PostRound));
            persistence.Flush();
            Assert.That(lathe.Queue, Has.Count.EqualTo(1));
            Assert.That(inventory.ContainedEntries, Is.Not.Empty);
            Assert.That(entities.GetComponent<GeneralStationRecordConsoleComponent>(records).Filter, Is.Not.Null);
            Assert.That(phone.LastCallerId, Is.Not.Null);
            Assert.That(phone.CurrentState, Is.EqualTo(TelephoneState.InCall));
            maps.DeleteMap(map.MapId);

            entities.EventBus.RaiseEvent(EventSource.Local, new LoadingMapsEvent([]));
            maps.CreateMap(out var nextMap, runMapInit: false);
            Assert.That(persistence.TryLoadGrid(nextMap, station, default, default, out var grid), Is.True);
            entities.AddComponents(grid.Value, station.gridComponents);
            maps.InitializeMap(nextMap);
            Assert.That(entities.GetComponent<StrategicOutpostComponent>(grid.Value).Balance, Is.EqualTo(1234));

            EntityUid Restored(int x) => maps.GetAnchoredEntities(grid.Value, new Vector2i(x, 0)).Single();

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
