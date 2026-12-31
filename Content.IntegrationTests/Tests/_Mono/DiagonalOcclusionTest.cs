using System.Numerics;
using Content.Shared.Examine;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;
using Robust.Shared.Maths;

namespace Content.IntegrationTests.Tests._Mono;

public sealed class DiagonalOcclusionTest
{
    [TestCase("WallShuttleDiagonal")]
    [TestCase("WallWoodDiagonal")]
    [TestCase("WallUraniumDiagonal")]
    [TestCase("WallNanolaminateDiagonal")]
    [TestCase("WallPlastitaniumDiagonalCapital")]
    public async Task SightLinesFollowWall(string prototype)
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Connected = true });
        var map = await pair.CreateTestMap();
        var (server, client) = pair;
        var transform = server.System<SharedTransformSystem>();
        EntityUid wall = default;
        await server.WaitPost(() =>
        {
            transform.SetWorldRotation(map.Grid.Owner, Angle.FromDegrees(33));
            wall = server.EntMan.SpawnAttachedTo(prototype, map.GridCoords);
        });
        var net = server.EntMan.GetNetEntity(wall);
        for (var i = 0; i < 4; i++)
        {
            var angle = Angle.FromDegrees(90 * i);
            await server.WaitPost(() => transform.SetLocalRotation(wall, angle));
            await pair.RunTicksSync(4);
            await server.WaitAssertion(() => CheckSight(server.EntMan, wall, angle));
            await client.WaitAssertion(() => CheckSight(client.EntMan, client.EntMan.GetEntity(net), angle));
        }
        await pair.CleanReturnAsync();
    }

    private static void CheckSight(IEntityManager em, EntityUid wall, Angle angle)
    {
        var occluder = em.GetComponent<OccluderComponent>(wall);
        Assert.That(occluder.Enabled);
        Assert.That(occluder.Polygon.Length, Is.EqualTo(3));
        var xform = em.GetComponent<TransformComponent>(wall);
        Assert.That(xform.LocalRotation.EqualsApprox(angle));
        var matrix = em.System<SharedTransformSystem>().GetWorldMatrix(xform);
        MapCoordinates Point(float x, float y) => new(Vector2.Transform(new Vector2(x, y), matrix), xform.MapID);
        var examine = em.System<ExamineSystemShared>();
        var open = Point(-0.2f, 0.2f);
        var right = Point(0.9f, -0.2f);
        var solid = Point(0.2f, -0.2f);
        Assert.That(examine.InRangeUnOccluded(Point(-0.9f, -0.3f), Point(0.3f, 0.9f), 3, null));
        Assert.That(examine.InRangeUnOccluded(open, right, 3, null), Is.False);
        Assert.That(examine.InRangeUnOccluded(right, open, 3, null), Is.False);
        Assert.That(examine.InRangeUnOccluded(open, right, 3, uid => uid == wall));
        Assert.That(examine.InRangeUnOccluded(open, solid, 3, null));
        Assert.That(examine.InRangeUnOccluded(open, solid, 3, null, ignoreInsideBlocker: false), Is.False);
    }
}
