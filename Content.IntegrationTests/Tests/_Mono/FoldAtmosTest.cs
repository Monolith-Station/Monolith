using System.Numerics;
using Content.Server.Atmos.Components;
using Content.Server.Atmos.EntitySystems;
using Content.Shared._Mono.Fold;
using Content.Shared.Atmos;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Robust.Shared.Maths;

namespace Content.IntegrationTests.Tests._Mono;

public sealed class FoldAtmosTest
{
    [Test]
    public async Task RotatedGridsShareOnePressureZone()
    {
        await using var pair = await PoolManager.GetServerClient();
        var map = await pair.CreateTestMap();
        var server = pair.Server;
        var em = server.EntMan;
        var maps = server.System<SharedMapSystem>();
        var atmos = server.System<AtmosphereSystem>();
        var first = map.Grid;
        Entity<MapGridComponent> second = default;
        EntityUid gun = default;

        void Chamber(Entity<MapGridComponent> grid, Vector2i inward, bool orange)
        {
            em.EnsureComponent<GridAtmosphereComponent>(grid);
            for (var x = -2; x <= 2; x++)
            for (var y = -2; y <= 2; y++)
            {
                var cell = new Vector2i(x, y);
                maps.SetTile(grid, cell, map.Tile.Tile);
                if (cell == Vector2i.Zero || cell == inward)
                    continue;

                var wall = em.SpawnAttachedTo("WallSolid", new EntityCoordinates(grid.Owner, x + 0.5f, y + 0.5f));
                if (cell != -inward)
                    continue;

                var surface = em.AddComponent<FoldSurfaceComponent>(wall);
                surface.Projector = em.GetNetEntity(gun);
                surface.Normal = inward;
                surface.Second = orange;
                surface.Sequence = orange ? 2u : 1u;
                em.Dirty(wall, surface);
            }
        }

        await server.WaitPost(() =>
        {
            gun = em.SpawnAttachedTo("WeaponFoldProjector", map.GridCoords);
            Chamber(first, new Vector2i(-1, 0), false);
        });
        await pair.RunTicksSync(30);
        await server.WaitPost(() =>
        {
            second = maps.CreateGridEntity(map.MapId);
            server.System<SharedTransformSystem>().SetWorldPositionRotation(second, new Vector2(25, 0), Angle.FromDegrees(90));
            Chamber(second, new Vector2i(0, -1), true);
        });
        await pair.RunTicksSync(40);

        GasMixture Air(EntityUid grid, int x, int y) => atmos.GetTileMixture(grid, null, new Vector2i(x, y), true)!;
        await server.WaitPost(() =>
        {
            Air(first, -1, 0).SetMoles(Gas.Oxygen, 100);
        });
        await pair.RunTicksSync(40);
        await server.WaitAssertion(() =>
        {
            foreach (var air in new[] { Air(first, -1, 0), Air(first, 0, 0), Air(second, 0, 0), Air(second, 0, -1) })
                Assert.That(air.GetMoles(Gas.Oxygen), Is.EqualTo(25f).Within(0.01f));

            em.DeleteEntity(gun);
            Air(second, 0, 0).SetMoles(Gas.Nitrogen, 20);
        });
        await pair.RunTicksSync(40);
        await server.WaitAssertion(() => Assert.That(Air(first, 0, 0).GetMoles(Gas.Nitrogen), Is.Zero));
        await pair.CleanReturnAsync();
    }
}
