using System.Linq;
using System.Numerics;
using Content.Client.Eui;
using Content.Shared._Mono.Administration;
using Content.Shared._NF.Shipyard.Prototypes;
using Content.Shared.Eui;
using JetBrains.Annotations;
using Robust.Client.UserInterface.Controls;
using Robust.Client.UserInterface.CustomControls;
using Robust.Shared.Localization;
using Robust.Shared.Prototypes;

namespace Content.Client._Mono.Administration;

[UsedImplicitly]
public sealed partial class ShipBattleEui : BaseEui
{
    [Dependency] private IPrototypeManager _prototypes = default!;
    [Dependency] private ILocalizationManager _loc = default!;

    private DefaultWindow _window = new() { Title = Loc.GetString("ship-battle-title"), MinSize = new Vector2(920, 530) };
    private Label _status = new();
    private Button _start = new() { Text = Loc.GetString("ship-battle-start"), Disabled = true };
    private Button _end = new() { Text = Loc.GetString("ship-battle-end") };
    private Button _add = new() { Text = Loc.GetString("ship-battle-add"), Disabled = true };
    private List<(string Ship, OptionButton Core, LineEdit Delay, LineEdit Range)> _enemies = new();
    private string? _playerShip;

    public ShipBattleEui()
    {
        IoCManager.InjectDependencies(this);
        _window.OnClose += OnClose;
        var vessels = _prototypes.EnumeratePrototypes<VesselPrototype>().OrderBy(v => v.Name).ToArray();
        var cores = _prototypes.EnumeratePrototypes<EntityPrototype>()
            .Where(p => StartShipBattle.IsCore(_prototypes, p)).OrderBy(p => p.ID).ToArray();
        var search = new LineEdit { PlaceHolder = Loc.GetString("ship-battle-search") };
        var ships = new ItemList { VerticalExpand = true };
        var use = new Button { Text = Loc.GetString("ship-battle-use"), Disabled = true };
        var player = new Label { Text = Loc.GetString("ship-battle-choose") };
        var enemies = new BoxContainer { Orientation = BoxContainer.LayoutOrientation.Vertical };
        var fleet = new BoxContainer
        {
            Orientation = BoxContainer.LayoutOrientation.Vertical,
            HorizontalExpand = true,
            Children =
            {
                player,
                new Label { Text = StartShipBattle.BoundsMessage() },
                new ScrollContainer { VerticalExpand = true, Children = { enemies } },
            },
        };
        var catalog = new BoxContainer
        {
            Orientation = BoxContainer.LayoutOrientation.Vertical,
            MinWidth = 270,
            Children = { search, ships, new BoxContainer { Children = { use, _add } } },
        };
        _window.Contents.AddChild(new BoxContainer
        {
            Orientation = BoxContainer.LayoutOrientation.Vertical,
            Children =
            {
                new BoxContainer { VerticalExpand = true, SeparationOverride = 12, Children = { catalog, fleet } },
                _status,
                new BoxContainer { Children = { _start, _end } },
            },
        });

        VesselPrototype? selected = null;
        void UpdateButtons()
        {
            use.Disabled = selected == null;
            _add.Disabled = selected == null || cores.Length == 0 || _enemies.Count >= StartShipBattle.MaxEnemies;
            _start.Disabled = _playerShip == null || _enemies.Count == 0;
        }

        void Search()
        {
            selected = null;
            ships.Clear();
            foreach (var ship in vessels)
            {
                if (ship.Name.Contains(search.Text, StringComparison.OrdinalIgnoreCase) ||
                    ship.ID.Contains(search.Text, StringComparison.OrdinalIgnoreCase))
                    ships.AddItem(ship.Name, metadata: ship).TooltipText = ship.ID;
            }
            UpdateButtons();
        }

        Search();
        search.OnTextChanged += _ => Search();
        ships.OnItemSelected += args =>
        {
            selected = (VesselPrototype?) ships[args.ItemIndex].Metadata;
            UpdateButtons();
        };
        use.OnPressed += _ =>
        {
            if (selected == null)
                return;
            _playerShip = selected.ID;
            player.Text = Loc.GetString("ship-battle-player", ("ship", selected.Name));
            UpdateButtons();
        };
        _add.OnPressed += _ =>
        {
            if (selected == null)
                return;
            var picker = new OptionButton { MinWidth = 250 };
            foreach (var proto in cores)
            {
                var key = $"ship-battle-core-{proto.ID}";
                picker.AddItem(_loc.TryGetString(key, out var label) ? label : proto.ID, picker.ItemCount);
            }
            picker.Select(Math.Max(0, Array.FindIndex(cores, p => p.ID == "NpcStationAiAttacker")));
            picker.OnItemSelected += args => picker.SelectId(args.Id);
            var remove = new Button { Text = Loc.GetString("ship-battle-remove") };
            var delay = new LineEdit { Text = "0", MinWidth = 58 };
            var range = new LineEdit { Text = "500", MinWidth = 70 };
            var row = new BoxContainer
            {
                Orientation = BoxContainer.LayoutOrientation.Vertical,
                Children =
                {
                    new BoxContainer
                    {
                        Children = { new Label { Text = selected.Name, HorizontalExpand = true }, picker, remove },
                    },
                    new BoxContainer
                    {
                        Children =
                        {
                            new Label { Text = Loc.GetString("ship-battle-delay") }, delay,
                            new Label { Text = Loc.GetString("ship-battle-seconds"), MinWidth = 24 },
                            new Label { Text = Loc.GetString("ship-battle-range") }, range,
                            new Label { Text = Loc.GetString("ship-battle-meters") },
                        },
                    },
                },
            };
            var entry = (selected.ID, picker, delay, range);
            _enemies.Add(entry);
            enemies.AddChild(row);
            remove.OnPressed += _ =>
            {
                _enemies.Remove(entry);
                enemies.RemoveChild(row);
                UpdateButtons();
            };
            UpdateButtons();
        };
        _start.OnPressed += _ =>
        {
            var request = new StartShipBattle { PlayerShip = _playerShip! };
            foreach (var enemy in _enemies)
            {
                if (!int.TryParse(enemy.Delay.Text, out var delay) || delay is < 0 or > StartShipBattle.MaxDelay ||
                    !int.TryParse(enemy.Range.Text, out var range) || range is < StartShipBattle.MinRange or > StartShipBattle.MaxRange)
                {
                    _status.Text = Loc.GetString("ship-battle-invalid-row", ("ship", enemy.Ship));
                    return;
                }
                request.Enemies.Add((enemy.Ship, cores[enemy.Core.SelectedId].ID, delay, range));
            }
            Submit(request);
        };
        _end.OnPressed += _ => Submit(new EndShipBattle());
    }

    private void Submit(EuiMessageBase message)
    {
        _start.Disabled = _end.Disabled = true;
        _status.Text = Loc.GetString("ship-battle-updating");
        SendMessage(message);
    }

    public override void HandleMessage(EuiMessageBase msg)
    {
        if (msg is not ShipBattleError error)
            return;
        _status.Text = error.Reason;
        _start.Disabled = _playerShip == null || _enemies.Count == 0;
        _end.Disabled = false;
    }

    private void OnClose() => SendMessage(new CloseEuiMessage());

    public override void Opened() => _window.OpenCentered();

    public override void Closed()
    {
        _window.OnClose -= OnClose;
        _window.Close();
    }
}
