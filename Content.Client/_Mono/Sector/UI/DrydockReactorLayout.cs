using System.IO;
using System.Linq;
using Content.Shared._FarHorizons.Power.Generation.FissionGenerator;
using Content.Shared._Mono.Sector.Drydock;
using Robust.Client.Graphics;
using Robust.Client.UserInterface.Controls;
using Robust.Shared.ContentPack;
using Robust.Shared.Prototypes;
using Robust.Shared.Utility;

namespace Content.Client._Mono.Sector.UI;

public sealed partial class DrydockLoadingPanel
{
    [Dependency] private IResourceManager _resources = default!;
    [Dependency] private IComponentFactory _factory = default!;

    private Dictionary<string, List<LoadTarget>> _cores = [];
    private Dictionary<(int X, int Y), LoadChoice> _plan = [];
    private Dictionary<(int X, int Y), CoreCell> _cells = [];
    private List<LoadTarget>? _shownCore;

    private void InitReactor()
    {
        for (var i = 1; i <= 5; i++)
            Preset.AddItem(Loc.GetString("drydock-preset", ("number", i)), i);
        Preset.SelectId(1);
        Preset.OnItemSelected += args =>
        {
            Preset.SelectId(args.Id);
            SavePreset.CancelConfirmation();
            CancelQuote();
        };
        SavePreset.OnPressed += _ => SaveLayout();
        ApplyPreset.OnPressed += _ => ApplyLayout();
        Stage.OnPressed += _ =>
        {
            if (_target == null || _choice == null)
                return;
            _plan[(_target.X, _target.Y)] = _choice;
            RefreshPlan();
            CancelQuote();
        };
        Undo.OnPressed += _ =>
        {
            if (_target == null)
                return;
            _plan.Remove((_target.X, _target.Y));
            SelectTarget(_target, true);
        };
        ClearPlan.OnPressed += _ =>
        {
            _plan.Clear();
            if (_target != null)
                SelectTarget(_target, true);
        };
    }

    private bool ValidCore(LoadTarget target)
    {
        var cells = _cores[target.Group];
        return target.Width is > 0 and <= 7 && target.Height is > 0 and <= 7 &&
            cells.Count == target.Width * target.Height &&
            cells.All(c => c.Width == target.Width && c.Height == target.Height &&
                (uint) c.X < target.Width && (uint) c.Y < target.Height) &&
            cells.Select(c => (c.X, c.Y)).Distinct().Count() == cells.Count;
    }

    private static int CellNumber(LoadTarget cell) => cell.X * cell.Height + cell.Y + 1;

    private string PartIcon(string? product)
    {
        if (product != null && _prototypes.TryIndex<EntityPrototype>(product, out var proto) &&
            proto.TryComp<ReactorPartComponent>(out var part, _factory) &&
            part.IconStateInserted is "fuel" or "control" or "gas" or "heat")
            return part.IconStateInserted;

        return "base";
    }

    private sealed class CoreCell : PanelContainer
    {
        private StyleBoxFlat _background = new();
        private TextureRect _icon = new() { SetSize = new(32, 32) };
        private Button _button = new() { StyleBoxOverride = new StyleBoxFlat(Color.Transparent), TooltipDelay = 0.5f };
        private string? _product;

        public CoreCell(DrydockLoadingPanel panel, LoadTarget cell)
        {
            Margin = new(2);
            PanelOverride = _background;
            AddChild(_button);
            _button.AddChild(_icon);
            _button.OnPressed += _ => panel.SelectTarget(cell);
        }

        public void Refresh(DrydockLoadingPanel panel, LoadTarget cell, LoadChoice? planned, string tooltip)
        {
            _button.ToolTip = tooltip;
            _background.BackgroundColor = panel._target == cell ? Color.Yellow :
                planned != null ? Color.FromHex("#edb96a") : Color.Gray;
            var product = planned?.Product ?? cell.Installed;
            if (_product == product && _icon.Texture != null)
                return;

            _product = product;
            _icon.TexturePath = "/Textures/_FarHorizons/Structures/Power/Generation/FissionGenerator/reactor_part_inserted/" +
                panel.PartIcon(product) + ".png";
        }
    }

    private void DrawCore(LoadTarget target)
    {
        var cells = _cores[target.Group];
        if (_shownCore == cells)
            return;

        _shownCore = cells;
        CoreGrid.RemoveAllChildren();
        _cells.Clear();
        CoreGrid.Columns = target.Width;
        foreach (var cell in cells.OrderBy(CellNumber))
        {
            var control = new CoreCell(this, cell);
            _cells.Add((cell.X, cell.Y), control);
            CoreGrid.AddChild(control);
        }
    }

    private void RefreshPlan()
    {
        SavePreset.CancelConfirmation();
        PlanControls.Visible = ReactorControls.Visible;
        PlanScroll.Visible = ReactorControls.Visible && _plan.Count != 0;
        if (!ReactorControls.Visible || _target == null || _shownCore == null)
            return;

        Stage.Visible = _choice != null;
        Undo.Visible = _plan.ContainsKey((_target.X, _target.Y));
        ClearPlan.Visible = _plan.Count > 0;
        SavePreset.Disabled = _plan.Count == 0;
        var count = 0;
        foreach (var cell in _shownCore)
        {
            var control = _cells[(cell.X, cell.Y)];
            if (!_plan.TryGetValue((cell.X, cell.Y), out var choice))
            {
                control.Refresh(this, cell, null, Contents(cell));
                continue;
            }
            var text = Loc.GetString("drydock-plan-entry", ("number", CellNumber(cell)), ("product", ProductText(choice)));
            control.Refresh(this, cell, choice, text);
            if (count == PlanRows.ChildCount)
                PlanRows.AddChild(new DrydockName());
            var row = (DrydockName) PlanRows.GetChild(count++);
            row.Text = row.ToolTip = text;
        }
        DrydockName.Trim(PlanRows, count);
    }

    private ResPath PresetPath => new($"/drydock-layout-{Preset.SelectedId}.txt");

    private void SaveLayout()
    {
        if (!ReactorControls.Visible || _target == null || _plan.Count == 0)
            return;

        CancelQuote();
        var lines = new List<string> { $"1 {_target.Width} {_target.Height} {_plan.Count}" };
        foreach (var (position, choice) in _plan)
        {
            if (choice.Product.Length is 0 or > 128 || choice.Product.Any(ch => char.IsWhiteSpace(ch) || char.IsControl(ch)))
            {
                Notify(Loc.GetString("drydock-preset-save-failed"));
                return;
            }
            lines.Add($"{position.X} {position.Y} {choice.Product}");
        }
        try
        {
            _resources.UserData.WriteAllText(PresetPath, string.Join('\n', lines));
            Notify(Loc.GetString("drydock-preset-saved", ("number", Preset.SelectedId)));
        }
        catch (Exception)
        {
            Notify(Loc.GetString("drydock-preset-save-failed"));
        }
    }

    private void ApplyLayout()
    {
        CancelQuote();
        SavePreset.CancelConfirmation();
        if (_target == null || !ReactorControls.Visible || _shownCore == null)
            return;

        string[] lines;
        try
        {
            using TextReader reader = _resources.UserData.OpenText(PresetPath);
            var buffer = new char[8193];
            var length = reader.ReadBlock(buffer, 0, buffer.Length);
            lines = length == buffer.Length ? [] : new string(buffer, 0, length).Split('\n');
        }
        catch (Exception)
        {
            Notify(Loc.GetString("drydock-preset-read-failed"));
            return;
        }

        if (lines.Length < 2 || lines.Length > _shownCore.Count + 1 ||
            lines[0] != $"1 {_target.Width} {_target.Height} {lines.Length - 1}")
        {
            Notify(Loc.GetString("drydock-preset-invalid"));
            return;
        }

        var draft = new Dictionary<(int X, int Y), LoadChoice>();
        var seen = new HashSet<(int X, int Y)>();
        var reserved = new HashSet<string>();
        foreach (var line in lines.Skip(1))
        {
            var fields = line.Split(' ');
            if (fields.Length != 3 || fields[2].Length is 0 or > 128 ||
                !int.TryParse(fields[0], out var x) || !int.TryParse(fields[1], out var y) ||
                !seen.Add((x, y)) || _shownCore.Find(c => c.X == x && c.Y == y) is not { } cell)
            {
                Notify(Loc.GetString("drydock-preset-invalid"));
                return;
            }
            if (cell.Installed == fields[2])
                continue;

            var choice = OffersFor(cell).FirstOrDefault(c => c.Product == fields[2] &&
                (c.StockId == null || !reserved.Contains(c.StockId)));
            if (choice == null)
            {
                Notify(Loc.GetString("drydock-preset-unavailable"));
                return;
            }
            if (choice.StockId != null)
                reserved.Add(choice.StockId);
            draft.Add((x, y), choice);
        }

        _plan = draft;
        SelectTarget(_target, true);
        if (draft.Count == 0)
            Notify(Loc.GetString("drydock-preset-installed"));
        else
            RequestQuote();
    }
}
