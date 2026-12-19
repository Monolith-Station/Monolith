using System.Collections.Generic;
using System.Numerics;
using Content.Server._Mono.PowerTransmission;
using Content.Server._NF.Shuttles.Components;
using Content.Server.Shuttles.Systems;
using Content.Shared._Mono.PowerTransmission;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;
using Robust.Shared.Maths;

namespace Content.IntegrationTests.Tests;

[TestFixture]
public sealed class PowerTransmissionTest
{
    [Test]
    public async Task HousingRendersAboveBeam()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Connected = true });
        var map = await pair.CreateTestMap();
        EntityUid uid = default;
        await pair.Server.WaitPost(() => uid = pair.Server.EntMan.SpawnEntity("PowerTransmissionLaser", map.GridCoords));
        await pair.RunTicksSync(6);
        var clientUid = pair.ToClientUid(uid);
        await pair.Client.WaitAssertion(() =>
        {
            var entities = pair.Client.EntMan;
            var laser = entities.GetComponent<PowerTransmissionLaserComponent>(clientUid);
            Assert.That(laser.Housing, Is.Not.Null);
            var housing = laser.Housing!.Value;
            Assert.That(entities.GetComponent<TransformComponent>(housing).ParentUid, Is.EqualTo(clientUid));
            var rear = entities.GetComponent<Robust.Client.GameObjects.SpriteComponent>(clientUid);
            var front = entities.GetComponent<Robust.Client.GameObjects.SpriteComponent>(housing);
            Assert.That(rear["ptlHousing"].Visible, Is.False);
            Assert.That(front.DrawDepth, Is.GreaterThan(rear.DrawDepth));
        });
        await pair.Server.WaitPost(() => pair.Server.EntMan.DeleteEntity(uid));
        await pair.RunTicksSync(6);
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task SwivelStopsAtWallAndResumes()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var map = await pair.CreateTestMap();
        var entities = server.EntMan;
        EntityUid wall = default;
        EntityUid anchor = default;
        EntityUid beam = default;
        PowerTransmissionLaserComponent laser = default!;
        TransformComponent head = default!;
        TransformComponent peer = default!;
        await server.WaitAssertion(() =>
        {
            var tiles = new List<(Vector2i, Tile)>();
            for (var x = -4; x <= 4; x++)
            for (var y = -4; y <= 4; y++)
                tiles.Add((new Vector2i(x, y), map.Tile.Tile));
            server.System<SharedMapSystem>().SetTiles(map.Grid, tiles);
            EntityUid Place(string prototype, int x, int y) =>
                entities.SpawnEntity(prototype, new EntityCoordinates(map.Grid, x + 0.5f, y + 0.5f));
            var uid = Place("PowerTransmissionLaser", 0, 0);
            laser = entities.GetComponent<PowerTransmissionLaserComponent>(uid);
            head = entities.GetComponent<TransformComponent>(uid);
            wall = Place("WallSolid", 2, 2);
            var maps = server.System<SharedMapSystem>();
            var remote = maps.CreateGridEntity(map.MapId);
            var tilt = Angle.FromDegrees(23.5);
            var center = new Vector2(0.5f);
            var origin = center + new Vector2(10f, 0f) - tilt.RotateVec(center);
            server.System<SharedTransformSystem>().SetLocalPositionRotation(remote, origin, tilt);
            maps.SetTile(remote, Vector2i.Zero, map.Tile.Tile);
            var other = entities.SpawnEntity("PowerTransmissionLaser", new EntityCoordinates(remote, center));
            peer = entities.GetComponent<TransformComponent>(other);
            var system = server.System<PowerTransmissionLaserSystem>();
            Assert.That(system.TryPair((uid, laser), other), Is.False);
            anchor = entities.SpawnEntity("StationAnchorIndestructible", new EntityCoordinates(map.Grid, -2.5f, 0.5f));
            Assert.That(system.TryPair((uid, laser), other), Is.False);
            var targetGrid = peer.GridUid!.Value;
            server.System<ShuttleSystem>().Disable(targetGrid);
            Assert.That(system.TryPair((uid, laser), other), Is.False);
            entities.AddComponent<ForceAnchorComponent>(targetGrid);
            Assert.That(system.TryPair((uid, laser), other));
        });
        await server.WaitRunTicks(6);
        await server.WaitAssertion(() => Assert.That(Math.Abs(laser.Velocity), Is.InRange(0.01f, laser.TurnRate - 0.01f)));
        await server.WaitRunTicks(120);
        await server.WaitAssertion(() =>
        {
            Assert.That(laser.Blocked);
            Assert.That(laser.Beam, Is.Null);
            Assert.That(head.LocalRotation.Degrees, Is.InRange(-45d, -1d));
            entities.DeleteEntity(wall);
        });
        await server.WaitRunTicks(180);
        await server.WaitAssertion(() =>
        {
            Assert.That(head.LocalRotation.Degrees, Is.EqualTo(-90d).Within(0.01));
            Assert.That(laser.Velocity, Is.Zero);
            var xform = server.System<SharedTransformSystem>();
            Assert.That(peer.LocalRotation.Degrees, Is.EqualTo(66.5d).Within(0.01));
            var difference = Angle.ShortestDistance(xform.GetWorldRotation(head), xform.GetWorldRotation(peer));
            Assert.That(Math.Abs(difference.Degrees),
                Is.EqualTo(180d).Within(0.01));
            Assert.That(laser.Beam, Is.Not.Null);
            beam = laser.Beam!.Value;
            Assert.That(entities.GetComponent<PowerTransmissionLaserComponent>(peer.Owner).Beam, Is.EqualTo(beam));
        });
        await server.WaitRunTicks(5);
        await server.WaitAssertion(() =>
        {
            Assert.That(entities.EntityExists(beam));
            entities.DeleteEntity(anchor);
        });
        await server.WaitRunTicks(2);
        await server.WaitAssertion(() =>
        {
            Assert.That(entities.Deleted(beam));
            Assert.That(laser.Beam, Is.Null);
            Assert.That(entities.GetComponent<PowerTransmissionLaserComponent>(peer.Owner).Beam, Is.Null);
            anchor = entities.SpawnEntity("StationAnchorIndestructible", new EntityCoordinates(map.Grid, -2.5f, 0.5f));
            Assert.That(server.System<PowerTransmissionLaserSystem>().StartBeam((head.Owner, laser), peer.Owner));
            beam = laser.Beam!.Value;
            var effect = entities.GetComponent<PowerTransmissionBeamComponent>(beam);
            effect.StartedAt -= TimeSpan.FromSeconds(PowerTransmissionBeamComponent.ChargeSeconds);
            entities.DeleteEntity(anchor);
        });
        await server.WaitRunTicks(2);
        await server.WaitAssertion(() =>
        {
            Assert.That(laser.Beam, Is.Null);
            Assert.That(entities.GetComponent<PowerTransmissionBeamComponent>(beam).CutAt, Is.Not.Null);
            entities.DeleteEntity(peer.Owner);
            Assert.That(laser.Partner, Is.Null);
        });
        await server.WaitRunTicks(65);
        await server.WaitAssertion(() =>
        {
            Assert.That(entities.Deleted(beam));
        });
        await pair.CleanReturnAsync();
    }
}
