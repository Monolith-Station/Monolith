using System.Linq;
using Content.Shared._Mono.Detection;
using Content.Shared.Atmos.Components;
using Content.Shared.Pinpointer;
using Robust.Shared.GameObjects;
using Robust.Shared.Timing;

namespace Content.IntegrationTests.Tests._Mono;

public sealed class GridReplicationTest
{
    [Test]
    public async Task RegionChangesAndServerHeat()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Connected = true });
        var map = await pair.CreateTestMap();
        var grid = map.Grid.Owner;
        var server = pair.Server;
        var em = server.EntMan;
        var nav = server.System<SharedNavMapSystem>();
        const AtmosAlertsComputerUiKey key = AtmosAlertsComputerUiKey.Key;
        var owner = em.GetNetEntity(grid);
        NavMapComponent component = null!;
        GameTick last = default;
        await server.WaitAssertion(() =>
        {
            var heat = em.GetComponent<ThermalSignatureComponent>(grid);
            Assert.That(heat.NetSyncEnabled, Is.False);
            heat.StoredHeat = 128f;
            component = em.EnsureComponent<NavMapComponent>(grid);
            nav.AddOrUpdateNavMapRegion(grid, component, owner, new(owner, key, [new(0, 1), new(2, 3)]));
            last = component.LastModifiedTick;
        });
        await pair.RunSeconds(1.25f);
        await pair.RunUntilSynced();
        var clientGrid = pair.ToClientUid(grid);
        await server.WaitAssertion(() =>
        {
            var heat = em.GetComponent<ThermalSignatureComponent>(grid);
            Assert.That(heat.TotalHeat, Is.Positive.And.LessThan(128f));
            nav.AddOrUpdateNavMapRegion(grid, component, owner, new(owner, key, [new(0, 1), new(2, 3)]));
            Assert.That(component.LastModifiedTick, Is.EqualTo(last));
            nav.AddOrUpdateNavMapRegion(grid, component, owner, new(owner, key, [new(2, 3), new(0, 1)]));
            Assert.That(component.LastModifiedTick, Is.GreaterThan(last));
            last = component.LastModifiedTick;
        });
        await pair.RunUntilSynced();
        await pair.Client.WaitAssertion(() =>
        {
            var client = pair.Client.EntMan;
            Assert.That(client.HasComponent<ThermalSignatureComponent>(clientGrid), Is.False);
            var region = client.GetComponent<NavMapComponent>(clientGrid).RegionProperties[owner];
            Assert.That(region.Seeds.First().X, Is.EqualTo(2));
        });
        await server.WaitAssertion(() =>
        {
            nav.AddOrUpdateNavMapRegion(grid, component, owner, new(owner, key, [new(2, 8), new(0, 1)]));
            Assert.That(component.LastModifiedTick, Is.GreaterThan(last));
            last = component.LastModifiedTick;
        });
        await pair.RunUntilSynced();
        await server.WaitAssertion(() =>
        {
            nav.AddOrUpdateNavMapRegion(grid, component, owner, new(owner, key, [new(2, 8), new(0, 1)]) { MaxArea = 400 });
            Assert.That(component.LastModifiedTick, Is.GreaterThan(last));
        });
        await pair.RunUntilSynced();
        await pair.Client.WaitAssertion(() =>
        {
            var region = pair.Client.EntMan.GetComponent<NavMapComponent>(clientGrid).RegionProperties[owner];
            Assert.That(region.MaxArea, Is.EqualTo(400));
            Assert.That(region.Seeds.Contains(new(2, 8)), Is.True);
        });
        await server.WaitAssertion(() => nav.RemoveNavMapRegion(grid, component, owner));
        await pair.RunUntilSynced();
        await pair.Client.WaitAssertion(() =>
            Assert.That(pair.Client.EntMan.GetComponent<NavMapComponent>(clientGrid).RegionProperties.ContainsKey(owner), Is.False));
        await pair.CleanReturnAsync();
    }
}
