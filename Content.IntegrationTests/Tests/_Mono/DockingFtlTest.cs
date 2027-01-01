using System.Numerics;
using Content.Server._NF.PublicTransit.Components;
using Content.Server.Shuttles.Components;
using Content.Server.Shuttles.Systems;
using Content.Shared.CCVar;
using Content.Shared.Shuttles.Components;
using Content.Shared.Shuttles.Systems;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;
using Robust.Shared.Maths;

namespace Content.IntegrationTests.Tests._Mono;

public sealed class DockingFtlTest
{
    [TestCase(true)]
    [TestCase(false)]
    public async Task BusMovesOnlyAfterStartup(bool hasBerth)
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var em = server.EntMan;
        var shuttles = server.System<ShuttleSystem>();
        var docking = server.System<DockingSystem>();
        var origin = await pair.CreateTestMap();
        var destination = await pair.CreateTestMap();
        var bus = origin.Grid.Owner;
        var station = destination.Grid.Owner;
        var arrival = server.CfgMan.GetCVar(CCVars.FTLArrivalTime);
        var port = new Vector2(0.5f, 0.5f);
        var platform = EntityUid.Invalid;

        await server.WaitAssertion(() =>
        {
            var maps = server.System<SharedMapSystem>();
            var grid = maps.CreateGridEntity(origin.MapId);
            platform = grid.Owner;
            server.System<SharedTransformSystem>().SetLocalPosition(platform, new Vector2(12, 0));
            maps.SetTile(grid, Vector2i.Zero, origin.Tile.Tile);
            em.SpawnAttachedTo("AirlockShuttle", new EntityCoordinates(platform, port));
            em.EnsureComponent<TransitShuttleComponent>(bus);
            em.SpawnAttachedTo("AirlockShuttle", new EntityCoordinates(bus, port));
            if (hasBerth)
                em.SpawnAttachedTo("AirlockExternalGlassShuttleTransit", new EntityCoordinates(station, port));

            var shuttle = em.GetComponent<ShuttleComponent>(bus);
            Assert.That(shuttles.TryFTLDock(bus, shuttle, platform), Is.True);
            shuttles.TryAddFTLDestination(destination.MapId, false, out _);
            Assert.That(shuttles.FTLToDock(bus, shuttle, station), Is.False);
            Assert.That(em.HasComponent<FTLComponent>(bus), Is.False);
            Assert.That(docking.AreGridsDocked(bus, platform), Is.True);

            shuttles.TryAddFTLDestination(destination.MapId, true, out _);
            Assert.That(shuttles.FTLToDock(bus, shuttle, station, 0.25f, arrival + 1f, "DockTransit"), Is.True);
            Assert.That(docking.AreGridsDocked(bus, platform), Is.False);
            var ftl = em.GetComponent<FTLComponent>(bus);
            Assert.That(ftl.State, Is.EqualTo(FTLState.Starting));
            Assert.That(server.Transform(bus).MapUid, Is.EqualTo(origin.MapUid));
            Assert.That(docking.AreGridsDocked(bus, station), Is.False);
            Assert.That(ftl.TargetCoordinates.EntityId, Is.EqualTo(hasBerth ? station : destination.MapUid));
            Assert.That(shuttles.TryFTLDock(bus, shuttle, platform), Is.True);
        });

        await pair.RunSeconds(0.75f);
        await server.WaitAssertion(() =>
        {
            var ftl = em.GetComponent<FTLComponent>(bus);
            Assert.That(ftl.State, Is.EqualTo(FTLState.Travelling));
            Assert.That(em.HasComponent<FTLMapComponent>(server.Transform(bus).MapUid), Is.True);
            var target = ftl.TargetCoordinates;
            Assert.That(server.Transform(platform).MapUid, Is.EqualTo(origin.MapUid));
            Assert.That(docking.AreGridsDocked(bus, platform), Is.False);
            Assert.That(shuttles.FTLToDock(bus, em.GetComponent<ShuttleComponent>(bus), station), Is.False);
            Assert.That(ftl.State, Is.EqualTo(FTLState.Travelling));
            Assert.That(ftl.TargetCoordinates, Is.EqualTo(target));
        });

        await pair.RunSeconds(arrival + 1f);
        await server.WaitAssertion(() =>
        {
            Assert.That(em.GetComponent<FTLComponent>(bus).State, Is.EqualTo(FTLState.Cooldown));
            Assert.That(server.Transform(bus).MapUid, Is.EqualTo(destination.MapUid));
            Assert.That(docking.AreGridsDocked(bus, station), Is.EqualTo(hasBerth));
        });
        await pair.CleanReturnAsync();
    }
}
