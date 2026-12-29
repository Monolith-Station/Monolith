using System.Numerics;
using Content.Server._Mono.Projectiles.TargetSeeking;
using Content.Server._Mono.Sensors;
using Content.Shared._Mono.Detection;
using Content.Shared._Mono.Projectiles;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;
using Robust.Shared.Maths;
using Robust.Shared.Physics.Components;

namespace Content.IntegrationTests.Tests._Mono;

public sealed class MissileTrackingTest
{
    [Test]
    public async Task RadarUsesGridCenterAndSeekerUsesHottestSource()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var map = await pair.CreateTestMap();
        var maps = server.System<SharedMapSystem>();
        var xform = server.System<SharedTransformSystem>();
        var radar = server.System<RadarLockSystem>();
        var seekers = server.System<TargetSeekingSystem>();
        EntityUid grid = default;
        EntityUid hot = default;
        EntityUid marker = default;
        EntityUid seeker = default;

        await server.WaitAssertion(() =>
        {
            var gridEntity = maps.CreateGridEntity(map.MapId);
            grid = gridEntity;
            xform.SetLocalPosition(grid, new Vector2(100, -100));
            xform.SetLocalRotation(grid, Angle.FromDegrees(90));
            maps.SetTile(gridEntity, new Vector2i(6, 0), new Tile(1));
            maps.SetTile(gridEntity, new Vector2i(7, 0), new Tile(1));
            marker = server.EntMan.SpawnEntity(null, new EntityCoordinates(grid, 6.5f, 0.5f));
            server.EntMan.EnsureComponent<TargetSeekingTargetComponent>(marker);
            hot = server.EntMan.SpawnEntity(null, new EntityCoordinates(grid, 7.5f, 0.5f));
            server.EntMan.EnsureComponent<ThermalSignatureComponent>(hot).StoredHeat = 100f;
            server.EntMan.EnsureComponent<ThermalSignatureComponent>(marker).StoredHeat = 10f;
            seeker = server.EntMan.SpawnEntity(null, new EntityCoordinates(map.MapUid, 100, -50));

            var body = server.EntMan.GetComponent<PhysicsComponent>(grid);
            var expected = Vector2.Transform(body.LocalCenter, xform.GetWorldMatrix(grid));
            Assert.That(expected, Is.Not.EqualTo(xform.GetWorldPosition(grid)));
            Assert.That(radar.GetTrackingPoint(marker).Position, Is.EqualTo(expected));
        });

        await server.WaitRunTicks(80);
        await server.WaitAssertion(() =>
        {
            Assert.That(seekers.TryGetHeatTrack(grid, out var emitter, out var point, out var heat), Is.True);
            Assert.That(emitter, Is.EqualTo(hot));
            Assert.That(point, Is.EqualTo(xform.GetWorldPosition(hot)));
            Assert.That(heat, Is.GreaterThan(0f));

            var seekerComp = server.EntMan.EnsureComponent<TargetSeekingComponent>(seeker);
            xform.SetLocalRotation(seeker, (point - xform.GetWorldPosition(seeker)).ToWorldAngle());
            seekers.AcquireTarget(seeker, seekerComp, server.EntMan.GetComponent<TransformComponent>(seeker));
            Assert.That(seekerComp.CurrentTarget, Is.EqualTo(grid));
        });

        await pair.CleanReturnAsync();
    }
}
