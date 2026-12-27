using System.Linq;
using Content.Client._Mono.Sensors.UI;
using Content.Server._Mono.FireControl;
using Content.Server._Mono.Sensors;
using Content.Shared._Mono.FireControl;
using Content.Shared._Mono.Sensors;
using Robust.Client.UserInterface;
using Robust.Client.UserInterface.Controls;
using Robust.Shared.GameObjects;
using Robust.Shared.Input;

namespace Content.IntegrationTests.Tests._Mono;

[TestFixture]
public sealed class SensorsControlTest
{
    [Test]
    public async Task RefreshPreservesControlsAndPredictedBearing()
    {
        await using var pair = await PoolManager.GetServerClient();
        await pair.Client.WaitAssertion(() =>
        {
            using var control = new SensorsControl();
            var hardware = control.FindControl<BoxContainer>("HardwareBox");
            var contacts = control.FindControl<BoxContainer>("ContactsBox");
            var state = new SensorsBuiState
            {
                Hardware = [new SensorHardwareDto { Entity = new NetEntity(1), SensorType = SensorType.ActiveRadar,
                    ArcDegrees = 45, ArcConfigurable = true, GridRelativeArc = true, Powered = true }],
                Contacts = [new SensorContactDto { Target = new NetEntity(2) }],
            };
            control.UpdateState(state);
            var power = hardware.GetChild(0).Children.OfType<Button>().First();
            var contact = contacts.GetChild(0);
            var bearing = hardware.GetChild(0).Children.OfType<LineEdit>().Single();
            var sent = 0;
            control.OnArc += message =>
            {
                Assert.That(message.ArcOffsetDegrees, Is.EqualTo(330f));
                sent++;
            };
            state.GridWorldRotationDegrees = 30f;
            control.UpdateState(state);
            bearing.SetText("NaN", true);
            bearing.ForceSubmitText();
            Assert.That(bearing.Text, Is.EqualTo("60"));
            bearing.SetText("450", true);
            bearing.ForceSubmitText();
            bearing.ForceSubmitText();
            control.UpdateState(state);
            Assert.That(sent, Is.EqualTo(1));
            Assert.That(bearing.Text, Is.EqualTo("90"));
            Assert.That(hardware.GetChild(0).Children.OfType<Button>().First(), Is.SameAs(power));
            Assert.That(contacts.GetChild(0), Is.SameAs(contact));
            var codes = control.FindControl<LineEdit>("DatalinkEdit");
            control.OnDatalink += message => Assert.That(message.Codes, Is.EqualTo(new[] { "A", "B" }));
            codes.SetText("a; A, b", true);
            codes.ForceSubmitText();
            var apply = control.FindControl<Button>("DatalinkApply");
            Assert.That(apply.Disabled, Is.True);
            state.DatalinkCodes = ["B", "A"];
            control.UpdateState(state);
            Assert.That(apply.Disabled, Is.False);
            control.UpdateState(null);
            Assert.That(hardware.ChildCount, Is.Zero);
            Assert.That(contacts.ChildCount, Is.Zero);
        });
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task ContactClickSurvivesResort()
    {
        await using var pair = await PoolManager.GetServerClient();
        SensorsControl control = default!;
        Control row = default!;
        var target = new NetEntity(2);
        var contact = new SensorContactDto { Target = target, Range = 10, Sources = SensorContactFlags.ActiveRadar };
        var state = new SensorsBuiState
        {
            FireControl = true,
            Contacts = [contact, new SensorContactDto { Target = new NetEntity(3), Range = 20 }],
        };
        var requests = 0;
        NetEntity? requested = null;
        await pair.Client.WaitAssertion(() =>
        {
            control = new SensorsControl();
            control.OnContactLock += entity =>
            {
                requested = entity;
                requests++;
            };
            control.UpdateState(state);
            row = control.FindControl<BoxContainer>("ContactsBox").GetChild(0);
        });
        await pair.Client.DoGuiEvent(row, new GUIBoundKeyEventArgs(EngineKeyFunctions.UIClick, BoundKeyState.Down, default, true, default, default));
        await pair.Client.WaitAssertion(() =>
        {
            contact.Range = 30;
            control.UpdateState(state, new RadarLockStateDto { LockValid = true, LockedTarget = target });
            Assert.That(control.FindControl<BoxContainer>("ContactsBox").GetChild(1), Is.SameAs(row));
        });
        await pair.Client.DoGuiEvent(row, new GUIBoundKeyEventArgs(EngineKeyFunctions.UIClick, BoundKeyState.Up, default, true, default, default));
        await pair.Client.WaitAssertion(() =>
        {
            control.UpdateState(null);
            Assert.That(requested, Is.EqualTo(target));
            Assert.That(requests, Is.EqualTo(1));
        });
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task CursorUpdatesGuidanceWithoutRebuildingConsole()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Dirty = true });
        var map = await pair.CreateTestMap();
        await pair.Server.WaitAssertion(() =>
        {
            var entities = pair.Server.EntMan;
            var fire = pair.Server.System<FireControlSystem>();
            var ui = pair.Server.System<SharedUserInterfaceSystem>();
            var console = entities.SpawnAttachedTo("ComputerGunneryConsole", map.GridCoords);
            var component = entities.GetComponent<FireControlConsoleComponent>(console);
            var server = entities.SpawnAttachedTo(null, map.GridCoords);
            var control = entities.AddComponent<FireControlServerComponent>(server);
            control.ConnectedGrid = map.Grid.Owner;
            control.Consoles.Add(console);
            component.ConnectedServer = server;
            const FireControlConsoleUiKey key = FireControlConsoleUiKey.Key;
            fire.OnUIOpened(console, component, new BoundUIOpenedEvent(key, console, server));
            Assert.That(ui.TryGetUiState<FireControlConsoleBoundInterfaceState>(console, key, out var before));
            var aim = map.GridCoords.Offset(new System.Numerics.Vector2(18, 7));
            entities.EventBus.RaiseLocalEvent(console, new FireControlConsoleFireMessage([], entities.GetNetCoordinates(aim))
            {
                UiKey = key,
                Actor = server,
            });
            Assert.That(fire.GetConsolePosition(console), Is.EqualTo(aim));
            Assert.That(ui.TryGetUiState<FireControlConsoleBoundInterfaceState>(console, key, out var after));
            Assert.That(after, Is.SameAs(before));
        });
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task IndependentTogglesAndTrackingEligibility()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Dirty = true });
        var map = await pair.CreateTestMap();
        await pair.Server.WaitAssertion(() =>
        {
            var entities = pair.Server.EntMan;
            var sensors = pair.Server.System<ShipSensorsSystem>();
            var console = entities.SpawnAttachedTo(null, map.GridCoords);
            entities.AddComponent<FireControlConsoleComponent>(console);
            var uid = entities.SpawnAttachedTo(null, map.GridCoords);
            var sensor = entities.AddComponent<ShipSensorComponent>(uid);
            sensor.SensorType = SensorType.ActiveRadar;
            var net = entities.GetNetEntity(uid);
            sensors.TrySetEmcon(console, new SensorsSetEmconMessage { Sensor = net, Enabled = true });
            sensors.TrySetEmcon(console, new SensorsSetEmconMessage { Sensor = net, ActiveMode = true });
            Assert.That(sensor.Enabled && sensor.ActiveMode, Is.True);
            var auto = new SensorsSetEmconMessage { Sensor = net, AutoTrack = true };
            Assert.That(sensors.TrySetEmcon(console, auto), Is.False);
            sensor.ArcDegrees = 45;
            sensor.ArcConfigurable = false;
            Assert.That(sensors.TrySetEmcon(console, auto), Is.False);
            sensor.ArcConfigurable = true;
            sensor.CanProvideLock = false;
            Assert.That(sensors.TrySetEmcon(console, auto), Is.False);
            sensor.CanProvideLock = true;
            Assert.That(sensors.TrySetEmcon(console, auto), Is.True);
            Assert.That(sensor.TrackingConsole, Is.EqualTo(console));
            var manual = new SensorsSetArcMessage { Sensor = net, ArcOffsetDegrees = 45 };
            Assert.That(sensors.TrySetArc(console, manual), Is.False);
            sensors.TrySetEmcon(console, new SensorsSetEmconMessage { Sensor = net, AutoTrack = false });
            Assert.That(sensors.TrySetArc(console, manual), Is.True);
        });
        await pair.CleanReturnAsync();
    }
}
