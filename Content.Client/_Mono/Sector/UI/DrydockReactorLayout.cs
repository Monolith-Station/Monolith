using System.IO;
using System.Linq;
using Content.Shared._Mono.Sector.Drydock;
using Robust.Client.UserInterface.Controls;
using Robust.Shared.ContentPack;
using Robust.Shared.Utility;

namespace Content.Client._Mono.Sector.UI;

public sealed partial class DrydockLoadingPanel
{
    [Dependency] private IResourceManager _resources = default!;

    private Dictionary<string, List<LoadTarget>> _cores = [];
    private Dictionary<(int X, int Y), LoadChoice> _plan = [];
    private Dictionary<(int X, int Y), Button> _buttons = [];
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
            RefreshPlan();
            CancelQuote();
        };
        ClearPlan.OnPressed += _ =>
        {
            _plan.Clear();
            RefreshPlan();
            CancelQuote();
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

    private void DrawCore(LoadTarget target)
    {
        var cells = _cores[target.Group];
        if (_shownCore != cells)
        {
            _shownCore = cells;
            CoreGrid.RemoveAllChildren();
            _buttons.Clear();
            CoreGrid.Columns = target.Width;
            var group = new ButtonGroup(false);
            foreach (var cell in cells.OrderBy(c => c.Y).ThenBy(c => c.X))
            {
                var button = new Button
                {
                    SetSize = new(40, 30),
                    Group = group,
                    StyleClasses = { "ButtonSquare" },
                };
                button.OnPressed += _ => SelectTarget(cell);
                _buttons.Add((cell.X, cell.Y), button);
                CoreGrid.AddChild(button);
            }
        }
        _buttons[(target.X, target.Y)].Pressed = true;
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
        PlanRows.RemoveAllChildren();
        foreach (var cell in _shownCore)
        {
            var button = _buttons[(cell.X, cell.Y)];
            var staged = _plan.TryGetValue((cell.X, cell.Y), out var choice);
            var number = cell.Y * cell.Width + cell.X + 1;
            button.Text = number.ToString();
            button.Modulate = staged ? Color.FromHex("#edb96a") : cell.Installed != null ? Color.White : Color.LightGray;
            if (choice == null)
            {
                button.ToolTip = Contents(cell);
                continue;
            }
            var text = Loc.GetString("drydock-plan-entry", ("number", number), ("product", ProductText(choice)));
            button.ToolTip = text;
            PlanRows.AddChild(new Label { Text = text, ToolTip = text, ClipText = true });
        }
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

            var offers = _choices.GetValueOrDefault(cell.Id)?
                .Where(c => c.Product == fields[2] && c.Source == LoadSource.Purchase).ToList();
            if (!cell.Editable || offers is not { Count: 1 })
            {
                Notify(Loc.GetString("drydock-preset-unavailable"));
                return;
            }
            draft.Add((x, y), offers[0]);
        }

        _plan = draft;
        RefreshPlan();
        CancelQuote();
        if (draft.Count == 0)
            Notify(Loc.GetString("drydock-preset-installed"));
        else
            RequestQuote();
    }
}
