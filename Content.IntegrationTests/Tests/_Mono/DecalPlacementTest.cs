using System.Linq;
using System.Numerics;
using Content.Client.Decals;
using Content.Shared.Decals;
using Robust.Client.GameObjects;
using Robust.Client.Input;
using Robust.Client.Placement;
using Robust.Shared.GameObjects;
using Robust.Shared.Input;
using Robust.Shared.Map;
using Robust.Shared.Maths;

namespace Content.IntegrationTests.Tests._Mono;

public sealed class DecalPlacementTest
{
    [Test]
    public async Task RightClickErasesAcrossChunkCorners()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Connected = true });
        var (server, client) = pair;
        var map = await pair.CreateTestMap(false);
        var tiles = server.System<SharedMapSystem>();
        var decals = client.System<DecalPlacementSystem>();
        var placement = client.System<PlacementSystem>();
        var input = client.System<InputSystem>();
        var manager = client.ResolveDependency<IInputManager>();
        var context = manager.Contexts.ActiveContext.Name;
        var serverGrid = server.EntMan.GetComponent<DecalGridComponent>(map.Grid);
        var clientGrid = client.EntMan.GetComponent<DecalGridComponent>(map.CGridUid);

        void Click(BoundKeyFunction key, float offset)
        {
            var coords = new EntityCoordinates(map.CGridUid, new Vector2(offset));
            var timing = client.Timing;
            var id = manager.NetworkBindMap.KeyFunctionID(key);
            input.HandleInputCommand(client.Session, key, new ClientFullInputCmdMessage(
                timing.CurTick, timing.TickFraction, id, coords, default, BoundKeyState.Down, default));
            input.HandleInputCommand(client.Session, key, new ClientFullInputCmdMessage(
                timing.CurTick, timing.TickFraction, id, coords, default, BoundKeyState.Up, default));
        }

        await server.WaitPost(() =>
        {
            tiles.SetTile(map.Grid, new Vector2i(-1, 0), map.Tile.Tile);
            tiles.SetTile(map.Grid, new Vector2i(0, -1), map.Tile.Tile);
            tiles.SetTile(map.Grid, new Vector2i(-1, -1), map.Tile.Tile);
        });
        await pair.RunTicksSync(5);
        await client.WaitPost(() =>
        {
            decals.SetActive(true);
            decals.UpdateDecalInfo("WoodTrimThinBox", Color.White, 0, false, 0, false);
            Click(EngineKeyFunctions.EditorPlaceObject, 0.25f);
            Click(EngineKeyFunctions.EditorPlaceObject, 0.5f);
            Click(EngineKeyFunctions.EditorPlaceObject, 0.875f);
        });
        await pair.RunTicksSync(10);
        Assert.That(serverGrid.DecalIndex, Has.Count.EqualTo(3));
        Assert.That(clientGrid.DecalIndex, Is.EqualTo(serverGrid.DecalIndex));

        await client.WaitAssertion(() =>
        {
            placement.ToggleEraser();
            Click(EngineKeyFunctions.EditorCancelPlace, 0.25f);
            Assert.That(placement.IsActive, Is.False);
        });
        await pair.RunTicksSync(10);
        Assert.That(serverGrid.DecalIndex, Has.Count.EqualTo(3));

        await client.WaitPost(() =>
        {
            decals.SetActive(true);
            Click(EngineKeyFunctions.EditorCancelPlace, 0.25f);
        });
        await pair.RunTicksSync(10);
        Assert.That(serverGrid.DecalIndex, Has.Count.EqualTo(1));
        Assert.That(clientGrid.DecalIndex, Is.EqualTo(serverGrid.DecalIndex));
        var remaining = clientGrid.ChunkCollection.ChunkCollection[Vector2i.Zero].Decals.Values.Single();
        Assert.That(remaining.Coordinates, Is.EqualTo(new Vector2(0.375f)));

        await client.WaitPost(() =>
        {
            Click(EngineKeyFunctions.EditorCancelPlace, 0.875f);
            decals.SetActive(false);
            manager.Contexts.SetActiveContext(context);
        });
        await pair.RunTicksSync(10);
        Assert.That(serverGrid.DecalIndex, Is.Empty);
        Assert.That(clientGrid.DecalIndex, Is.Empty);
        await pair.CleanReturnAsync();
    }
}
