using Content.Server._Mono.Cleanup;
using Robust.Shared.Map;

namespace Content.IntegrationTests.Tests._Mono;

public sealed class SpaceCleanupTest
{
    [Test]
    public async Task SweepSkipsEmptySearchAndAllowsZeroProtectionRadius()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var map = await pair.CreateTestMap();
        var cleanup = server.System<SpaceCleanupSystem>();

        await server.WaitAssertion(() =>
        {
            var coordinates = new EntityCoordinates(map.MapUid, 500f, 500f);
            var debris = server.EntMan.SpawnEntity("SheetGlass1", coordinates);

            cleanup.QueueSweep(coordinates, TimeSpan.Zero, 0f, 1f);
            cleanup.Update(0f);
            Assert.That(server.EntMan.IsQueuedForDeletion(debris), Is.False);

            cleanup.QueueSweep(coordinates, TimeSpan.Zero, 5f, 0f);
            cleanup.Update(0f);
            Assert.That(server.EntMan.IsQueuedForDeletion(debris), Is.True);
        });

        await pair.CleanReturnAsync();
    }
}
