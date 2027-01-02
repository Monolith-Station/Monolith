using System.Linq;
using System.Numerics;
using Content.Client.Cargo.UI;
using Content.IntegrationTests.Fixtures;
using Content.Server.Power.Components;
using Content.Server.Power.EntitySystems;
using Content.Shared.Cargo;
using Content.Shared.Cargo.Events;
using Content.Shared.Stacks;
using Robust.Client.UserInterface;
using Robust.Client.UserInterface.Controls;
using Robust.Shared.GameObjects;
using Robust.Shared.Input;
using Robust.Shared.Map;
using Robust.Shared.Maths;

namespace Content.IntegrationTests.Tests._Mono;

[TestFixture]
public sealed class CargoSaleConsoleTest : GameTest
{
    public override PoolSettings PoolSettings => new() { Connected = true, Dirty = true };

    [Test]
    public async Task CanRetryAppraisalWhenInitialRequestIsDropped()
    {
        var map = await Pair.CreateTestMap();
        var key = CargoPalletConsoleUiKey.Sale;
        EntityUid actor = default;
        EntityUid console = default;
        EntityUid cargo = default;
        await Server.WaitAssertion(() =>
        {
            var maps = Server.System<SharedMapSystem>();
            for (var x = 0; x < 3; x++)
                maps.SetTile(map.Grid, new Vector2i(x, 0), map.Tile.Tile);

            EntityUid Place(string prototype, int x) =>
                SEntMan.SpawnAttachedTo(prototype, map.GridCoords.Offset(new Vector2(x + 0.5f, 0.5f)));

            actor = Place("MobHuman", 0);
            console = Place("ComputerPalletConsoleNFNormalMarket", 1);
            Server.System<PowerReceiverSystem>().SetNeedsPower(console, false);
            SEntMan.GetComponent<ApcPowerReceiverComponent>(console).Powered = true;
            Place("CargoPalletSell", 2);
            cargo = Place("IngotGold", 2);
            Assert.That(Server.PlayerMan.SetAttachedEntity(ServerSession, actor), Is.True);
        });

        await Pair.RunTicksSync(5);
        var serverUi = Server.System<SharedUserInterfaceSystem>();
        var dropRequest = Server.System<DropAppraisalSystem>();
        await Server.WaitAssertion(() =>
        {
            dropRequest.Target = console;
            Assert.That(serverUi.TryOpenUi(console, key, actor), Is.True);
        });
        await Pair.RunTicksSync(10);
        await Server.WaitAssertion(() => Assert.That(dropRequest.Target, Is.Null));

        CargoPalletMenu window = null;
        Button appraise = null;
        Button sell = null;
        await Client.WaitAssertion(() =>
        {
            window = Client.ResolveDependency<IUserInterfaceManager>().WindowRoot.Children.OfType<CargoPalletMenu>().Single();
            appraise = window.FindControl<Button>("AppraiseButton");
            sell = window.FindControl<Button>("SellButton");
            Assert.That(appraise.Disabled, Is.False);
            Assert.That(sell.Disabled, Is.True);
        });

        await Click(appraise);
        await Pair.RunTicksSync(10);
        await Client.WaitAssertion(() =>
        {
            Assert.That(window.FindControl<Label>("CountLabel").Text, Is.EqualTo("1"));
            Assert.That(sell.Disabled, Is.False);
        });

        await Click(sell);
        await Pair.RunTicksSync(10);
        await Server.WaitAssertion(() =>
        {
            Assert.That(SEntMan.EntityExists(cargo), Is.False);
            Assert.That(SEntMan.EntityQuery<StackComponent, TransformComponent>()
                .Where(e => e.Item2.GridUid == map.Grid.Owner && e.Item1.StackTypeId.Id == "Credit")
                .Sum(e => e.Item1.Count), Is.Positive);
        });

        async Task Click(Button button)
        {
            ScreenCoordinates center = default;
            await Client.WaitPost(() =>
                center = new ScreenCoordinates(button.GlobalPixelPosition + button.PixelSize / 2, button.Window?.Id ?? default));
            await Client.DoGuiEvent(button, new GUIBoundKeyEventArgs(EngineKeyFunctions.UIClick, BoundKeyState.Down, center, true, default, default));
            await Client.DoGuiEvent(button, new GUIBoundKeyEventArgs(EngineKeyFunctions.UIClick, BoundKeyState.Up, center, true, default, default));
        }
    }

    private sealed class DropAppraisalSystem : EntitySystem
    {
        public EntityUid? Target;

        public override void Initialize()
        {
            base.Initialize();
            SubscribeLocalEvent<BoundUserInterfaceMessageAttempt>(OnMessage);
        }

        private void OnMessage(ref BoundUserInterfaceMessageAttempt ev)
        {
            if (ev.Target != Target || ev.Message is not CargoPalletAppraiseMessage)
                return;

            Target = null;
            ev.Cancel();
        }
    }
}
