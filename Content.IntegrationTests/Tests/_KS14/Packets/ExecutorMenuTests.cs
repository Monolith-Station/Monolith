using System.Linq;
using System.Numerics;
using Content.Client._KS14.Packets.UI;
using Content.IntegrationTests.Fixtures;
using Content.Server._KS14.Packet;
using Content.Server._KS14.Packet.Components;
using Content.Server.Power.Components;
using Content.Server.Power.EntitySystems;
using Content.Shared._KS14.Packets;
using Content.Shared._KS14.Packets.BUI;
using Content.Shared.Atmos.Components;
using Robust.Client.Input;
using Robust.Client.UserInterface;
using Robust.Client.UserInterface.Controls;
using Robust.Shared.GameObjects;
using Robust.Shared.Input;
using Robust.Shared.Map;
using Robust.Shared.Maths;
using Robust.Shared.Utility;

namespace Content.IntegrationTests.Tests._KS14.Packets;

[TestFixture, TestOf(typeof(ExecutorMenu))]
public sealed class ExecutorMenuTests : GameTest
{
    public override PoolSettings PoolSettings => new() { Connected = true, Dirty = true };

    [Test]
    public async Task FilterDeviceCards()
    {
        ExecutorMenu window = null;
        await Client.WaitPost(() =>
        {
            window = new ExecutorMenu();
            window.OpenCentered();
            window.UpdateDefinitions([
                new DeviceCallEntry("Reset", new(), new()),
                new DeviceCallEntry("ReadSensor", new() { ["port"] = "Int32" }, new() { ["value"] = "Single" }),
            ]);
        });
        await Pair.RunTicksSync(5);
        await Client.WaitAssertion(() =>
        {
            var cards = window.FindControl<BoxContainer>("Definitions");
            var filter = window.FindControl<LineEdit>("FilterText");
            Assert.That(cards.ChildCount, Is.EqualTo(2));
            var content = cards.GetChild(0).GetChild(0);
            var header = (RichTextLabel) content.GetChild(0).GetChild(0);
            var inputs = (RichTextLabel) content.GetChild(1);
            var outputs = (RichTextLabel) content.GetChild(2);
            Assert.That(header.GetFormattedMessage().ToString(), Is.EqualTo("ReadSensor"));
            Assert.That(inputs.GetFormattedMessage().ToString(), Does.Contain("port: Int32"));
            Assert.That(outputs.GetFormattedMessage().ToString(), Does.Contain("value: Single"));
            Assert.That(outputs.PixelHeight, Is.Positive);
            Assert.That(outputs.GlobalPixelPosition.Y, Is.GreaterThan(inputs.GlobalPixelPosition.Y));
            filter.InsertAtCursor("SENSOR");
            Assert.That(cards.GetChild(0).Visible, Is.True);
            Assert.That(cards.GetChild(1).Visible, Is.False);
            filter.InsertAtCursor("?");
            Assert.That(window.FindControl<RichTextLabel>("EmptyCalls").Visible, Is.True);
            window.UpdateDefinitions([]);
            window.Close();
        });
    }

    [Test]
    public async Task ExecutePacketCallFromClient()
    {
        var map = await Pair.CreateTestMap();
        EntityUid actor = default;
        EntityUid executor = default;
        EntityUid pump = default;
        string script = null;
        await Server.WaitAssertion(() =>
        {
            var maps = Server.System<SharedMapSystem>();
            maps.SetTile(map.Grid, new Vector2i(-1, 0), map.Tile.Tile);
            maps.SetTile(map.Grid, new Vector2i(1, 0), map.Tile.Tile);
            actor = SEntMan.SpawnAttachedTo("MobHuman", map.GridCoords.Offset(new Vector2(-0.5f, 0.5f)));
            executor = SEntMan.SpawnAttachedTo("ComputerExecutor", map.GridCoords.Offset(new Vector2(0.5f, 0.5f)));
            pump = SEntMan.SpawnAttachedTo("GasPressurePump", map.GridCoords.Offset(new Vector2(1.5f, 0.5f)));
            Server.System<PowerReceiverSystem>().SetNeedsPower(executor, false);
            SEntMan.GetComponent<ApcPowerReceiverComponent>(executor).Powered = true;
            var receiver = SEntMan.GetComponent<PacketNetworkComponent>(pump);
            var frequency = Server.System<PacketSystem>().GetFrequency(receiver.Frequency);
            SEntMan.GetComponent<PacketExecutorComponent>(executor).MemoryAllocation = 8 * 1024 * 1024;
            script = $$"""
                const pump = new GasPumpCall();
                pump.TransferRate = 73.5;
                pump.Enabled = true;
                call({{frequency}}, '{{receiver.Address}}', pump);
                log('packet-client-executed');
                """;
            Assert.That(Server.PlayerMan.SetAttachedEntity(ServerSession, actor), Is.True);
        });

        await Pair.RunTicksSync(5);
        await Server.WaitAssertion(() =>
            Assert.That(Server.System<SharedUserInterfaceSystem>().TryOpenUi(executor, ExecutorUiKey.Key, actor), Is.True));
        await Pair.RunTicksSync(5);
        ExecutorMenu window = null;
        Button execute = null;
        ScreenCoordinates buttonCenter = default;
        await Client.WaitAssertion(() =>
        {
            var windows = Client.ResolveDependency<IUserInterfaceManager>().WindowRoot.Children.OfType<ExecutorMenu>().ToArray();
            Assert.That(windows, Has.Length.EqualTo(1), "Expected one open executor window on the client.");
            window = windows[0];
            window.Input.InsertAtCursor(script);
            execute = window.FindControl<Button>("ExecuteButton");
            buttonCenter = new ScreenCoordinates(execute.GlobalPixelPosition + execute.PixelSize / 2, execute.Window?.Id ?? default);
        });
        await Client.DoGuiEvent(execute, new GUIBoundKeyEventArgs(EngineKeyFunctions.UIClick, BoundKeyState.Down, buttonCenter, true, default, default));
        await Client.DoGuiEvent(execute, new GUIBoundKeyEventArgs(EngineKeyFunctions.UIClick, BoundKeyState.Up, buttonCenter, true, default, default));
        await Pair.RunTicksSync(10);

        await Server.WaitAssertion(() =>
        {
            var state = SEntMan.GetComponent<GasPressurePumpComponent>(pump);
            Assert.That(state.TargetPressure, Is.EqualTo(73.5f));
            Assert.That(state.Enabled, Is.True);
        });
        await Client.WaitAssertion(() =>
            Assert.That(Rope.Collapse(window.ExecutorLog.TextRope), Does.Contain("[@]: packet-client-executed")));
    }

    [Test]
    public async Task EditScript()
    {
        ExecutorMenu window = null;
        await Client.WaitPost(() =>
        {
            window = new ExecutorMenu();
            window.OpenCentered();
        });
        await Pair.RunTicksSync(5);
        await Client.WaitAssertion(() =>
        {
            var keyboard = Client.ResolveDependency<IInputManager>();
            void Press(Keyboard.Key key)
            {
                var args = new KeyEventArgs(key, false, false, false, false, false, 0);
                keyboard.KeyDown(args);
                keyboard.KeyUp(args);
            }

            var editor = window.Input;
            window.UpdateState(new ExecutorBoundUserInterfaceState(100, 1000, 100, "previous script", []));
            Assert.That(Rope.Collapse(editor.TextRope), Is.EqualTo("previous script"));
            editor.GrabKeyboardFocus();
            editor.CursorPosition = default;
            editor.SelectionStart = new TextEdit.CursorPos("previous script".Length, TextEdit.LineBreakBias.Top);
            const string script = "const x = '[color=red]';\nfoo(x);\n{}";
            editor.InsertAtCursor(script);
            var highlight = window.FindControl<ExecutorHighlight>("Highlight");
            Assert.That(highlight.GetFormattedMessage().ToString(), Is.EqualTo(script));
            Assert.That(highlight.Nodes.Count, Is.GreaterThan(1));
            Assert.That(highlight.PixelSize, Is.EqualTo(editor.PixelSize));
            Assert.That(editor.PixelHeight, Is.GreaterThan(0));

            editor.CursorPosition = default;
            editor.SelectionStart = new TextEdit.CursorPos(script.Length - 2, TextEdit.LineBreakBias.Top);
            Press(Keyboard.Key.Tab);
            Assert.That(Rope.Collapse(editor.TextRope), Is.EqualTo("    const x = '[color=red]';\n    foo(x);\n{}"));
            Assert.That(editor.CursorPosition.Index, Is.EqualTo(4));

            var shift = new KeyEventArgs(Keyboard.Key.Shift, false, false, false, true, false, 0);
            keyboard.KeyDown(shift);
            Press(Keyboard.Key.Tab);
            keyboard.KeyUp(shift);
            Assert.That(Rope.Collapse(editor.TextRope), Is.EqualTo(script));
            editor.CursorPosition = new TextEdit.CursorPos(script.Length - 1, TextEdit.LineBreakBias.Top);
            Press(Keyboard.Key.Return);
            Assert.That(Rope.Collapse(editor.TextRope), Does.EndWith("{\n    \n}"));
            Press(Keyboard.Key.BackSpace);
            Assert.That(Rope.Collapse(editor.TextRope), Does.EndWith("{\n\n}"));

            var draft = window.Source;
            window.UpdateState(new ExecutorBoundUserInterfaceState(100, 1000, draft.Length, "previous script", []));
            Assert.That(window.Source, Is.EqualTo(draft));
            Assert.That(window.CanSave, Is.False);
            editor.CursorPosition = default;
            editor.SelectionStart = new TextEdit.CursorPos(draft.Length, TextEdit.LineBreakBias.Top);
            editor.InsertAtCursor(string.Empty);
            Assert.That(window.Source, Is.Empty);
            Assert.That(window.CanSave, Is.True);
            window.Close();
        });
    }
}
