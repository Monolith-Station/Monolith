using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Content.Client.Shuttles.UI;
using Content.Client._Mono.Radar;
using Content.Server._Mono.Grid;
using Content.Server._Mono.Projectiles.TargetSeeking;
using Content.Server._Mono.Radar;
using Content.Shared._Mono.SpaceArtillery;
using Content.Shared.Damage;
using Content.Shared.Shuttles.Components;
using Content.Shared.Shuttles.Systems;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Robust.Shared.Maths;
using Robust.Shared.Physics.Components;

namespace Content.IntegrationTests.Tests._Mono;

[TestFixture]
public sealed class RadarCombatTest
{
    [Test]
    public void ApproachUsesFirstHullCrossing()
    {
        var hull = new GridDrawData
        {
            Vertices = [new(4, -2), new(4, 2), new(-4, -2), new(-4, 2)],
        };
        var bounds = new Box2(-4, -5, 4, 5);
        Assert.That(ShuttleNavControl.TryApproach(hull, bounds, new(-14, 0), new(5, 0), out var time));
        Assert.That(time, Is.EqualTo(2f));
        Assert.That(ShuttleNavControl.TryApproach(hull, bounds, new(-14, 4), new(5, 0), out _), Is.False);
        Assert.That(ShuttleNavControl.TryApproach(hull, bounds, new(-14, 0), new(-5, 0), out _), Is.False);
        Assert.That(ShuttleNavControl.TryApproach(hull, bounds, new(-14, 0), new(1, 0), out _), Is.False);
    }

    [Test]
    public async Task HullPatchBoundaries()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Connected = true, Dirty = true });
        var map = await pair.CreateTestMap();
        var maps = pair.Server.System<SharedMapSystem>();
        await pair.Server.WaitAssertion(() =>
        {
            var tiles = new List<(Vector2i, Tile)>();
            for (var x = -9; x <= 9; x++)
            for (var y = 0; y < 2; y++)
                tiles.Add((new Vector2i(x, y), map.Tile.Tile));
            maps.SetTiles(map.Grid, tiles);
        });
        await pair.RunTicksSync(5);
        ShuttleNavControl nav = default!;
        await pair.Client.WaitAssertion(() => nav = new ShuttleNavControl());

        void Check(float area, float perimeter)
        {
            var grid = pair.Client.EntMan.GetComponent<MapGridComponent>(map.CGridUid);
            var mesh = nav.GetGridGeometry((map.CGridUid, grid));
            var vertices = mesh.Vertices;
            var fill = 0f;
            for (var i = 0; i < mesh.EdgeIndex; i += 3)
                fill += MathF.Abs(Vector2Helpers.Cross(vertices[i + 1] - vertices[i], vertices[i + 2] - vertices[i])) / 2f;
            var length = 0f;
            for (var i = mesh.EdgeIndex; i < vertices.Count; i += 2)
                length += Vector2.Distance(vertices[i], vertices[i + 1]);
            Assert.That(fill, Is.EqualTo(area));
            Assert.That(length, Is.EqualTo(perimeter));
        }

        await pair.Client.WaitAssertion(() => Check(38f, 42f));
        var seam = new Vector2i(-1, 1);
        await pair.Server.WaitAssertion(() => maps.SetTile(map.Grid, seam, Tile.Empty));
        await pair.RunTicksSync(5);
        await pair.Client.WaitAssertion(() => Check(37f, 44f));
        await pair.Server.WaitAssertion(() => maps.SetTile(map.Grid, seam, map.Tile.Tile));
        await pair.RunTicksSync(5);
        await pair.Client.WaitAssertion(() => Check(38f, 42f));
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task HullReportAndMissileRemoval()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Connected = true, Dirty = true });
        var map = await pair.CreateTestMap();
        var server = pair.Server;
        var client = pair.Client;
        var entities = server.EntMan;
        var radar = client.System<RadarBlipsSystem>();
        var effects = server.System<GridImpactEffectsSystem>();
        EntityUid missile = default;
        NetEntity netMissile = default;
        NetEntity detected = default;
        await server.WaitAssertion(() =>
        {
            entities.AddComponent<RadarConsoleComponent>(map.Grid.Owner);
            var viewer = entities.SpawnAttachedTo("MobHuman", map.GridCoords);
            server.PlayerMan.SetAttachedEntity(pair.Player!, viewer);
            missile = entities.SpawnAttachedTo(null, map.GridCoords);
            netMissile = entities.GetNetEntity(missile);
            entities.AddComponent<PhysicsComponent>(missile);
            entities.AddComponent<RadarBlipComponent>(missile);
            entities.AddComponent<TargetSeekingComponent>(missile);
            entities.AddComponent<ShipWeaponProjectileComponent>(missile);
        });
        await pair.RunTicksSync(20);
        await server.WaitAssertion(() =>
        {
            var damage = new DamageSpecifier();
            damage.DamageDict["Structural"] = 500;
            for (var i = 0; i < 1000; i++)
                effects.Projectile(map.Grid, missile, map.MapCoords, damage, Vector2.UnitX, false);
            effects.Projectile(map.Grid, missile, map.MapCoords, damage, Vector2.UnitY, true);
            var state = entities.GetComponent<GridStructuralStressComponent>(map.Grid);
            Assert.That(state.HullHits, Has.Count.EqualTo(1));
            var maps = server.System<SharedMapSystem>();
            foreach (var range in new[] { 100, 200, 1200 })
            {
                var target = maps.CreateGridEntity(map.MapId);
                server.System<SharedTransformSystem>().SetWorldPosition(target, new Vector2(range, 0));
                maps.SetTile(target, Vector2i.Zero, map.Tile.Tile);
                if (range == 100)
                    detected = entities.GetNetEntity(target.Owner);
                if (range == 200)
                    server.System<SharedShuttleSystem>().AddIFFFlag(target.Owner, IFFFlags.Hide);
                effects.Projectile(target, missile, map.MapCoords.Offset(range, 0), damage, Vector2.UnitX, false);
            }
        });
        await client.WaitAssertion(() => radar.RequestBlips(map.CGridUid));
        await pair.RunTicksSync(5);
        await client.WaitAssertion(() =>
        {
            Assert.That(radar.HullHits, Has.Count.EqualTo(2));
            Assert.That(radar.HullHits.Single(hit => hit.Grid == detected).PenetrationAngle, Is.Null);
            Assert.That(radar.HullHits.Single(hit => hit.Grid != detected).PenetrationAngle, Is.EqualTo(64));
            Assert.That(radar.GetCurrentBlips().Any(b => b.NetUid == netMissile && b.Missile != null));
        });
        await server.WaitAssertion(() => entities.DeleteEntity(missile));
        await pair.RunTicksSync(4);
        await client.WaitAssertion(() =>
        {
            Assert.That(radar.GetCurrentBlips().Any(b => b.NetUid == netMissile), Is.False);
            Assert.That(radar.TryGetBreakup(netMissile, out _));
        });
        await pair.CleanReturnAsync();
    }
}
