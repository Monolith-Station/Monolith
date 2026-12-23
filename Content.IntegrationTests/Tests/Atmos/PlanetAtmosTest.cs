using Content.Server.Atmos.Components;
using Content.Server.Atmos.EntitySystems;
using Content.Server._Mono.Planets;
using Content.Shared.Atmos;
using Content.Shared.Light.EntitySystems;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Robust.Shared.Maths;

namespace Content.IntegrationTests.Tests.Atmos;

[TestFixture]
public sealed class PlanetAtmosTest
{
    [Test]
    public async Task OpenAirDispersesButSealedRoomKeepsGas()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var entities = server.EntMan;
        var maps = server.System<SharedMapSystem>();
        var atmos = server.System<AtmosphereSystem>();
        var roofs = server.System<SharedRoofSystem>();
        var center = Vector2i.Zero;
        EntityUid map = default;
        EntityUid wall = default;
        GridAtmosphereComponent air = default!;
        GasMixture baseline = default!;

        await server.WaitAssertion(() =>
        {
            var network = server.System<PlanetMapSystem>().Create("Asclepiu", 42);
            map = entities.GetComponent<PlanetMapGenerationComponent>(network).Layers[0];
            var grid = entities.GetComponent<MapGridComponent>(map);
            air = entities.GetComponent<GridAtmosphereComponent>(map);
            var floor = new Tile(server.ResolveDependency<ITileDefinitionManager>()["Plating"].TileId);
            for (var x = -6; x <= 6; x++)
            for (var y = -6; y <= 6; y++)
                maps.SetTile(map, grid, new Vector2i(x, y), floor);

            baseline = atmos.GetTileMixture(map, map, center)!;
            Assert.That(baseline.Immutable);
            Assert.That(air.Tiles, Is.Empty);
            Assert.That(air.InvalidatedCoords, Is.Empty);

            foreach (var index in new[] { Vector2i.Left, Vector2i.Up, Vector2i.Down, Vector2i.Right })
                wall = entities.SpawnEntity("WallSolid", maps.GridTileToLocal(map, grid, index));
            roofs.SetRoof(map, center, true);
        });

        await pair.RunTicksSync(pair.SecondsToTicks(3));
        await server.WaitAssertion(() =>
        {
            var room = atmos.GetTileMixture(map, map, center, true)!;
            Assert.That(room.Immutable, Is.False);
            room.AdjustMoles(Gas.CarbonDioxide, 12);
        });
        await pair.RunTicksSync(pair.SecondsToTicks(10));
        await server.WaitAssertion(() =>
        {
            Assert.That(Carbon(center), Is.EqualTo(12).Within(0.01));
            roofs.SetRoof(map, center, false);
        });
        await pair.RunTicksSync(pair.SecondsToTicks(PlanetAtmosphereComponent.DefaultOutdoorHalfLife));
        await server.WaitAssertion(() =>
        {
            Assert.That(Carbon(center), Is.InRange(4.5f, 7.5f));
            roofs.SetRoof(map, center, true);
            entities.DeleteEntity(wall);
        });
        await pair.RunTicksSync(pair.SecondsToTicks(5));
        await server.WaitAssertion(() =>
        {
            Assert.That(Carbon(Vector2i.Right), Is.Positive);
            Assert.That(baseline.GetMoles(Gas.CarbonDioxide), Is.Zero);
            roofs.SetRoof(map, center, false);
        });
        await pair.RunTicksSync(pair.SecondsToTicks(120));
        await server.WaitAssertion(() =>
        {
            Assert.That(air.Tiles, Is.Empty);
            Assert.That(atmos.GetTileMixture(map, map, center), Is.SameAs(baseline));
        });
        await pair.CleanReturnAsync();

        float Carbon(Vector2i index) => atmos.GetTileMixture(map, map, index)!.GetMoles(Gas.CarbonDioxide);
    }
}
