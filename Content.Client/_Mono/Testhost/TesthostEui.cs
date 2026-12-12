using System.Globalization;
using System.Linq;
using System.Numerics;
using System.Text;
using Content.Client.Eui;
using Content.Shared._Mono.Testhost;
using Content.Shared.Eui;
using JetBrains.Annotations;
using Robust.Client.GameObjects;
using Robust.Client.Graphics;
using Robust.Shared.Prototypes;
using Robust.Shared.Timing;
using Robust.Client.UserInterface;
using Robust.Client.UserInterface.Controls;
using Robust.Client.UserInterface.CustomControls;

namespace Content.Client._Mono.Testhost;

[UsedImplicitly]
public sealed class TesthostEui : BaseEui
{
    private readonly DefaultWindow _window;
    private readonly TabContainer _tabs = new() { VerticalExpand = true, Visible = false };
    private readonly BoxContainer _utilities = new() { Orientation = BoxContainer.LayoutOrientation.Vertical, SeparationOverride = 8, Margin = new Thickness(8) };
    private readonly BoxContainer _performance = new() { Orientation = BoxContainer.LayoutOrientation.Vertical, VerticalExpand = true };
    private readonly BoxContainer _admin = new() { Orientation = BoxContainer.LayoutOrientation.Vertical, Visible = false };
    private readonly Dictionary<TesthostAction, ClaimButton> _claims = new();
    private readonly Button _spawn;
    private readonly Button _respawn;
    private readonly Button _copy;
    private readonly Button _jump;
    private readonly OptionButton _planets = new() { HorizontalExpand = true };
    private readonly Label _summary = new();
    private readonly Label _feedback = new() { Visible = false };
    private readonly TickGraph _tps = new() { MinHeight = 100, VerticalExpand = true };
    private TesthostState? _state;
    private TesthostPlanet[] _destinations = [];

    public TesthostEui()
    {
        _window = new DefaultWindow { Title = Loc.GetString("testhost-title"), MinSize = new Vector2(450, 420) };
        var layout = new BoxContainer { Orientation = BoxContainer.LayoutOrientation.Vertical, SeparationOverride = 6 };
        var actions = new BoxContainer { SeparationOverride = 6 };
        _spawn = new Button { Text = Loc.GetString("testhost-ship"), Disabled = true, HorizontalExpand = true };
        _respawn = new Button { Text = Loc.GetString("testhost-respawn"), Disabled = true, HorizontalExpand = true };
        _spawn.OnPressed += _ => SendMessage(new TesthostRequest(TesthostAction.SpawnShip));
        _respawn.OnPressed += _ => SendMessage(new TesthostRequest(TesthostAction.Respawn));
        actions.AddChild(_spawn);
        actions.AddChild(_respawn);
        _admin.AddChild(actions);

        var travel = new BoxContainer { SeparationOverride = 6 };
        _jump = new Button { Text = Loc.GetString("testhost-jump"), Disabled = true };
        _jump.OnPressed += _ =>
        {
            if (_destinations.Length > 0)
                SendMessage(new TesthostRequest(TesthostAction.JumpToPlanet, _destinations[_planets.SelectedId].Id));
        };
        _planets.OnItemSelected += args => _planets.SelectId(args.Id);
        travel.AddChild(_planets);
        travel.AddChild(_jump);
        _admin.AddChild(travel);
        layout.AddChild(_admin);
        BuildPlayerTabs();
        layout.AddChild(_tabs);
        UpdatePlanets([]);

        layout.AddChild(_feedback);
        _performance.AddChild(new Label { Text = Loc.GetString("testhost-history") });
        _performance.AddChild(_summary);
        _performance.AddChild(_tps);
        _copy = new Button { Text = Loc.GetString("testhost-copy"), Disabled = true };
        _copy.OnPressed += _ => CopyPerformance();
        _performance.AddChild(_copy);
        _window.Contents.AddChild(layout);
        _window.OnClose += OnUserClose;
    }

    private void BuildPlayerTabs()
    {
        var prototypes = IoCManager.Resolve<IPrototypeManager>();
        var sprites = IoCManager.Resolve<IEntityManager>().System<SpriteSystem>();
        var scroll = new ScrollContainer { HScrollEnabled = false, VerticalExpand = true };
        var equipment = new BoxContainer { Orientation = BoxContainer.LayoutOrientation.Vertical, SeparationOverride = 5, Margin = new Thickness(6) };
        scroll.AddChild(equipment);
        _tabs.AddChild(scroll);
        _tabs.AddChild(_utilities);
        _tabs.SetTabTitle(0, Loc.GetString("testhost-equipment"));
        _tabs.SetTabTitle(1, Loc.GetString("testhost-utilities"));

        var chips = new BoxContainer
        {
            Orientation = BoxContainer.LayoutOrientation.Vertical,
            Margin = new Thickness(32, 0, 0, 0),
            SeparationOverride = 4,
            Visible = false,
        };
        equipment.AddChild(Item(TesthostAction.Fabricator, chips));
        equipment.AddChild(chips);
        chips.AddChild(Item(TesthostAction.StairsChip));
        chips.AddChild(Item(TesthostAction.WindowsChip));
        chips.AddChild(Item(TesthostAction.TallWallsChip));
        equipment.AddChild(Item(TesthostAction.HellpodHatch));
        equipment.AddChild(Item(TesthostAction.HellpodConsole));
        equipment.AddChild(Item(TesthostAction.Jetpack));

        _utilities.AddChild(Claim(TesthostAction.Deposit));

        ClaimButton Claim(TesthostAction action)
        {
            var button = new ClaimButton();
            button.OnPressed += _ =>
            {
                if (button.OnCooldown)
                    button.Flash(false);
                else
                    SendMessage(new TesthostRequest(action));
            };
            _claims.Add(action, button);
            return button;
        }

        Control Item(TesthostAction action, Control? children = null)
        {
            var item = prototypes.Index(TesthostEquipment.Items[action]);
            var panel = new PanelContainer { StyleClasses = { "PanelBackgroundBaseDark" } };
            var row = new BoxContainer { SeparationOverride = 10, Margin = new Thickness(6) };
            panel.AddChild(row);
            var icon = new TextureRect
            {
                Texture = sprites.GetPrototypeIcon(item).Default,
                Stretch = TextureRect.StretchMode.KeepAspectCentered,
                MinSize = new Vector2(52, 48),
                MouseFilter = Control.MouseFilterMode.Ignore,
            };
            if (children == null)
                row.AddChild(icon);
            else
            {
                var toggle = new ContainerButton { ToolTip = Loc.GetString("testhost-chips") };
                var stack = new BoxContainer { Orientation = BoxContainer.LayoutOrientation.Vertical, MouseFilter = Control.MouseFilterMode.Ignore };
                var arrow = new Label { Text = "▼", HorizontalAlignment = Control.HAlignment.Center, MouseFilter = Control.MouseFilterMode.Ignore };
                stack.AddChild(icon);
                stack.AddChild(arrow);
                toggle.AddChild(stack);
                toggle.OnPressed += _ =>
                {
                    children.Visible = !children.Visible;
                    arrow.Text = children.Visible ? "▲" : "▼";
                };
                row.AddChild(toggle);
            }

            var details = new BoxContainer { Orientation = BoxContainer.LayoutOrientation.Vertical, HorizontalExpand = true };
            details.AddChild(new Label { Text = item.Name });
            details.AddChild(Claim(action));
            row.AddChild(details);
            return panel;
        }
    }

    public override void Opened() => _window.OpenCentered();

    public override void Closed()
    {
        _window.OnClose -= OnUserClose;
        _window.Close();
    }

    private void OnUserClose() => SendMessage(new CloseEuiMessage());

    public override void HandleMessage(EuiMessageBase msg)
    {
        if (msg is TesthostResult result && _claims.TryGetValue(result.Action, out var button))
            button.Flash(result.Success);
    }

    public override void HandleState(EuiStateBase state)
    {
        if (state is not TesthostState data)
            return;

        if (_state == null)
            (data.Admin ? _admin : _utilities).AddChild(_performance);

        _state = data;
        _window.Title = Loc.GetString(data.Admin ? "testhost-admin-title" : "testhost-title");
        _admin.Visible = data.Admin;
        _tabs.Visible = !data.Admin;
        foreach (var (action, button) in _claims)
        {
            var wallet = action == TesthostAction.Deposit;
            var seconds = wallet ? data.WalletCooldown : data.EquipmentCooldown;
            button.OnCooldown = seconds > 0;
            button.Text = button.OnCooldown
                ? Loc.GetString(wallet ? "testhost-deposit-wait" : "testhost-equipment-wait", ("seconds", seconds))
                : Loc.GetString(wallet ? "testhost-deposit" : "testhost-spawn");
        }
        _spawn.Disabled = data.ShipCooldown > 0;
        _spawn.Text = data.ShipCooldown > 0
            ? Loc.GetString("testhost-ship-countdown", ("seconds", data.ShipCooldown))
            : Loc.GetString("testhost-ship");
        _respawn.Disabled = !data.IsGhost;
        _feedback.Text = data.Feedback;
        _feedback.Visible = data.Feedback.Length > 0;
        _copy.Disabled = data.Samples.Length == 0;
        if (!_destinations.SequenceEqual(data.Planets))
            UpdatePlanets(data.Planets);

        _tps.State = data;
        _summary.Text = data.Samples.Length == 0
            ? Loc.GetString("testhost-waiting")
            : Loc.GetString("testhost-performance", ("tps", data.Samples[^1].ToString("F1")), ("target", data.TargetTps));
    }

    private void UpdatePlanets(TesthostPlanet[] planets)
    {
        var previous = _destinations.Length == 0 ? default : _destinations[_planets.SelectedId].Id;
        _destinations = planets;
        _planets.Clear();
        _planets.Disabled = _jump.Disabled = planets.Length == 0;
        if (planets.Length == 0)
        {
            _planets.AddItem(Loc.GetString("testhost-no-planets"));
            return;
        }

        var selected = 0;
        for (var i = 0; i < planets.Length; i++)
        {
            _planets.AddItem(planets[i].Name, i);
            if (planets[i].Id == previous)
                selected = i;
        }

        _planets.SelectId(selected);
    }

    private void CopyPerformance()
    {
        if (_state is not { } data)
            return;

        var text = new StringBuilder($"Target TPS: {data.TargetTps}\nTPS\n");
        foreach (var sample in data.Samples)
            text.AppendLine(CultureInfo.InvariantCulture, $"{sample:F2}");

        IoCManager.Resolve<IClipboardManager>().SetText(text.ToString());
    }

    private sealed class ClaimButton : Button
    {
        public bool OnCooldown;
        private float _flash;

        public void Flash(bool success)
        {
            _flash = 1f;
            Modulate = success ? Color.LightGreen : Color.Salmon;
        }

        protected override void FrameUpdate(FrameEventArgs args)
        {
            base.FrameUpdate(args);
            if (_flash > 0f && (_flash -= args.DeltaSeconds) <= 0f)
                Modulate = Color.White;
        }
    }

    private sealed class TickGraph : Control
    {
        public TesthostState? State;

        protected override void Draw(DrawingHandleScreen handle)
        {
            var size = PixelSize;
            handle.DrawRect(PixelSizeBox, Color.FromHex("#151D22"));
            if (State is not { } data)
                return;

            var target = data.TargetTps;
            var ceiling = Math.Max(1, target * 1.25f);
            foreach (var sample in data.Samples)
                ceiling = Math.Max(ceiling, sample);

            float Y(float value) => size.Y - 1 - value / ceiling * (size.Y - 2);
            handle.DrawLine(new Vector2(0, Y(target)), new Vector2(size.X, Y(target)), Color.FromHex("#5D727A"));
            var color = Color.FromHex("#7AD9AC");
            var previous = Vector2.Zero;
            for (var i = 0; i < data.Samples.Length; i++)
            {
                var x = (size.X - 1) * (TesthostState.HistorySize - data.Samples.Length + i) / (TesthostState.HistorySize - 1);
                var point = new Vector2(x, Y(data.Samples[i]));
                if (i > 0)
                    handle.DrawLine(previous, point, color);
                else
                    handle.DrawLine(point - Vector2.UnitX, point + Vector2.UnitX, color);

                previous = point;
            }
        }
    }
}
