using System.Linq;
using Content.Server._Mono.Sector.Persistence;
using Content.Server.GameTicking;
using Content.Server.Lathe;
using Content.Shared._Mono.Sector.Components;
using Content.Shared.Lathe;
using Content.Shared.Maps;
using Content.Shared.Research.Prototypes;
using Robust.Shared.GameObjects;
using Robust.Shared.Prototypes;

namespace Content.IntegrationTests.Tests._Mono;

[TestFixture]
public sealed class SectorPoiPersistenceTest
{
    [Test]
    public async Task SavesPoiWithQueuedCentrifuge()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Dirty = true });
        var map = await pair.CreateTestMap(initialized: false);
        var server = pair.Server;
        var entities = server.EntMan;
        var maps = server.System<SharedMapSystem>();
        var persistence = server.System<SectorPoiPersistenceSystem>();
        ProtoId<GameMapPrototype> zvezda = "Zvezda";
        var station = server.ProtoMan.Index(zvezda).Stations[zvezda.Id];

        await server.WaitAssertion(() =>
        {
            entities.EventBus.RaiseEvent(EventSource.Local, new LoadingMapsEvent([]));
            entities.AddComponents(map.Grid, station.gridComponents);
            maps.InitializeMap(map.MapId);
            entities.GetComponent<StrategicOutpostComponent>(map.Grid).Balance = 1234;

            var centrifuge = entities.SpawnAttachedTo("CentrifugeLatheMini", map.GridCoords);
            var lathe = entities.GetComponent<LatheComponent>(centrifuge);
            lathe.Loop = true;
            ProtoId<LatheRecipePrototype> recipe = "UraniumCentrifugeProcessingMini";
            var lathes = server.System<LatheSystem>();
            Assert.That(lathes.TryAddToQueue(centrifuge, server.ProtoMan.Index(recipe), 2, canDebt: true), Is.True);

            entities.EventBus.RaiseEvent(EventSource.Local,
                new GameRunLevelChangedEvent(GameRunLevel.InRound, GameRunLevel.PostRound));
            persistence.Flush();
            Assert.That(lathe.Queue, Has.Count.EqualTo(1));
            maps.DeleteMap(map.MapId);

            entities.EventBus.RaiseEvent(EventSource.Local, new LoadingMapsEvent([]));
            maps.CreateMap(out var nextMap, runMapInit: false);
            Assert.That(persistence.TryLoadGrid(nextMap, station, default, default, out var grid), Is.True);
            entities.AddComponents(grid.Value, station.gridComponents);
            maps.InitializeMap(nextMap);
            Assert.That(entities.GetComponent<StrategicOutpostComponent>(grid.Value).Balance, Is.EqualTo(1234));
            var machine = maps.GetAnchoredEntities(grid.Value, map.Tile.GridIndices).Single();
            var restored = entities.GetComponent<LatheComponent>(machine);
            Assert.That(restored.Loop, Is.True);
            Assert.That(restored.Queue, Is.Empty);
        });
        await pair.CleanReturnAsync();
    }
}
