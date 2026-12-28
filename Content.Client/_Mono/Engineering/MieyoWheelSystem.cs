using System.Numerics;
using Content.Client.UserInterface.Controls;
using Content.Shared._Mono.Body;
using Content.Shared._Mono.Engineering;
using Content.Shared.Radio;
using Robust.Client.Graphics;
using Robust.Client.Input;
using Robust.Client.Player;
using Robust.Client.UserInterface;
using Robust.Client.UserInterface.Controls;
using Robust.Client.UserInterface.CustomControls;
using Robust.Shared.Prototypes;

namespace Content.Client._Mono.Engineering;

public sealed partial class MieyoWheelSystem : EntitySystem
{
    [Dependency] private IClyde _display = default!;
    [Dependency] private IInputManager _input = default!;
    [Dependency] private IPlayerManager _player = default!;
    [Dependency] private IPrototypeManager _prototypes = default!;

    private BaseWindow? _window;
    private EntityUid? _viewer;

    public override void Initialize()
    {
        SubscribeNetworkEvent<OpenMieyoModesEvent>(OnModes);
        SubscribeNetworkEvent<OpenTacticalSettingsEvent>(OnShirase);
    }

    public override void Shutdown() => _window?.Close();

    public override void Update(float frameTime)
    {
        if (_window != null && _viewer != _player.LocalEntity)
            _window.Close();
    }

    private void Open(BaseWindow window)
    {
        _window?.Close();
        _viewer = _player.LocalEntity;
        _window = window;
        window.OnClose += () => _window = null;
        window.OpenCenteredAt(_input.MouseScreenPosition.Position / _display.ScreenSize);
    }

    private static RadialMenu Wheel() => new()
    {
        MinSize = new Vector2(440),
        CloseButtonStyleClass = "RadialMenuCloseButton",
        BackButtonStyleClass = "RadialMenuBackButton",
        Resizable = false,
    };

    private static RadialContainer Layer(RadialMenu menu, string name)
    {
        var layer = new RadialContainer
        {
            Name = name,
            InitialRadius = 105,
            HorizontalExpand = true,
            VerticalExpand = true,
        };
        menu.AddChild(layer);
        return layer;
    }

    private static void Option(RadialContainer layer, string label, bool active, Action? choose = null,
        string target = "", bool destructive = false)
    {
        var accent = destructive ? Color.Salmon : Color.FromHex("#76EAD9");
        var button = new RadialMenuTextureButtonWithSector
        {
            SetSize = new Vector2(100, 46),
            TargetLayer = target,
            DrawBorder = true,
            BackgroundColor = active ? Color.FromHex("#164A43EE") : Color.FromHex("#181C1FE8"),
            BorderColor = active ? accent : Color.FromHex("#656B6C"),
            HoverBackgroundColor = destructive ? Color.FromHex("#70302CEE") : Color.FromHex("#414B4BEE"),
            HoverBorderColor = accent,
        };
        button.AddChild(new Label
        {
            Text = label,
            Align = Label.AlignMode.Center,
            VerticalAlignment = Control.VAlignment.Center,
            FontColorOverride = active || destructive ? accent : Color.White,
            ClipText = true,
        });
        if (choose != null)
            button.OnButtonUp += _ => choose();
        layer.AddChild(button);
    }

    private void OnModes(OpenMieyoModesEvent ev)
    {
        var menu = Wheel();
        var layer = Layer(menu, "Modes");
        foreach (var mode in ev.Options)
        {
            var label = Loc.GetString($"mmc-wheel-{mode.ToString().ToLowerInvariant()}");
            Option(layer, label, mode == ev.Active, () =>
            {
                menu.Close();
                if (ev.Active != mode)
                    RaiseNetworkEvent(new SelectMieyoModeEvent(ev.Source, mode));
            }, destructive: mode is MieyoMode.Cancel or MieyoMode.Disconnect);
        }
        Open(menu);
    }

    private void OnShirase(OpenTacticalSettingsEvent ev)
    {
        var menu = Wheel();
        var mark = ev.Mark;
        if (!ev.NetworkOnly)
        {
            var main = Layer(menu, "Marks");
            foreach (var choice in Enum.GetValues<TacticalMark>())
            {
                if (choice == TacticalMark.Contact)
                    continue;
                var label = Loc.GetString($"mmc-mark-{choice.ToString().ToLowerInvariant()}");
                Option(main, label, choice == ev.Mark, () =>
                {
                    mark = choice;
                    if (ev.Frequency == null && (ev.Selected == null || Array.IndexOf(ev.Channels, ev.Selected) < 0))
                    {
                        menu.TryToMoveToNewLayer("Network");
                        return;
                    }
                    menu.Close();
                    RaiseNetworkEvent(new SetTacticalSettingsEvent(ev.Frequency == null ? ev.Selected : null, ev.Frequency, mark));
                });
            }
            Option(main, Loc.GetString("mmc-wheel-network"), false, target: "Network");
        }
        var network = Layer(menu, "Network");
        if (ev.DefaultFrequency != 0)
        {
            Option(network, Loc.GetString("mmc-wheel-handheld"), ev.Frequency != null, () =>
            {
                menu.Close();
                Frequency(ev.Frequency ?? ev.DefaultFrequency, mark);
            });
        }
        var page = 0;
        foreach (var id in ev.Channels)
        {
            if (!_prototypes.TryIndex<RadioChannelPrototype>(id, out var channel))
                continue;
            if (network.ChildCount >= 6)
            {
                var next = $"Channels{++page}";
                Option(network, Loc.GetString("mmc-wheel-more"), false, target: next);
                network = Layer(menu, next);
            }
            Option(network, channel.LocalizedName, ev.Frequency == null && ev.Selected == id, () =>
            {
                menu.Close();
                RaiseNetworkEvent(new SetTacticalSettingsEvent(id, null, mark));
            });
        }
        Open(menu);
    }

    private void Frequency(int current, TacticalMark mark)
    {
        var window = new FancyWindow { Title = Loc.GetString("mmc-shirase-title"), Resizable = false, MinHeight = 0 };
        var row = new BoxContainer { SeparationOverride = 6, Margin = new Thickness(4, 2), VerticalAlignment = Control.VAlignment.Center };
        var frequency = new LineEdit { Text = current.ToString(), MinWidth = 68 };
        var apply = new Button { Text = Loc.GetString("mmc-shirase-apply") };
        row.AddChild(new Label { Text = Loc.GetString("mmc-shirase-range") });
        row.AddChild(frequency);
        row.AddChild(apply);
        window.ContentsContainer.AddChild(row);
        void Submit()
        {
            if (!int.TryParse(frequency.Text, out var value) || value is < 1000 or > 3000)
                return;
            RaiseNetworkEvent(new SetTacticalSettingsEvent(null, value, mark));
            window.Close();
        }
        frequency.OnTextChanged += _ => apply.Disabled = !int.TryParse(frequency.Text, out var value) || value is < 1000 or > 3000;
        frequency.OnTextEntered += _ => Submit();
        apply.OnPressed += _ => Submit();
        Open(window);
        frequency.GrabKeyboardFocus();
        frequency.CursorPosition = frequency.Text.Length;
        frequency.SelectionStart = 0;
    }
}
