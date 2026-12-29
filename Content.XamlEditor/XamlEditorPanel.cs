#if DEBUG || TOOLS
using System.Linq;
using System.Numerics;
using System.Xml.Linq;
using Robust.Client.Graphics;
using Robust.Client.UserInterface;
using Robust.Client.UserInterface.Controls;
using Robust.Shared.Input;
using Robust.Shared.Maths;
using Robust.Shared.Utility;

namespace Content.Client.Debugging.XamlEditor;

internal sealed class XamlEditorPanel : BoxContainer
{
    private readonly XamlDocument _source;
    private readonly ElementTree _tree;
    private readonly XamlAttributeEditor _attributes = new();
    private readonly Button _toggleVisibility;
    private readonly Button _move;
    private readonly Button _cancelMove;
    private int? _moving;
    private readonly ScrollContainer _preview = new() { HorizontalExpand = true, HScrollEnabled = true };
    private readonly TextEdit _raw = new() { HorizontalExpand = true, Editable = false, Visible = false };
    private readonly Button _rawToggle;
    private readonly Button _confirmSave;
    private readonly Label _status = new() { ClipText = true };
    private readonly Stack<(XDocument Document, int Selection)> _history = new();
    private XElement[] _nodes = [];
    private int _selection;
    private XamlPreview? _canvas;

    public XamlEditorPanel(XamlDocument source)
    {
        _source = source;
        Orientation = LayoutOrientation.Vertical;
        var main = new BoxContainer { VerticalExpand = true, SeparationOverride = 10 };
        AddChild(main);
        var sidebar = new BoxContainer { SetWidth = 355, Orientation = BoxContainer.LayoutOrientation.Vertical };
        main.AddChild(sidebar);
        main.AddChild(_preview);
        main.AddChild(_raw);
        _tree = new ElementTree(this) { VerticalExpand = true };
        sidebar.AddChild(_tree);
        _tree.OnItemSelected += args => Inspect(args.ItemIndex);

        var palette = new OptionButton { HorizontalExpand = true };
        var types = XamlPreview.Palette.Keys.ToArray();
        for (var i = 0; i < types.Length; i++)
            palette.AddItem(types[i], i);
        palette.SelectId(0);
        palette.OnItemSelected += args => palette.SelectId(args.Id);
        var add = new BoxContainer();
        sidebar.AddChild(add);
        add.AddChild(palette);
        AddButton(add, "Add child", () => Edit(node => XamlDocument.AddChild(node, types[palette.SelectedId])));
        var structure = new BoxContainer();
        sidebar.AddChild(structure);
        AddButton(structure, "Up", () => Edit(node => XamlDocument.Move(node, true)));
        AddButton(structure, "Down", () => Edit(node => XamlDocument.Move(node, false)));
        AddButton(structure, "Delete subtree", () => Edit(XamlDocument.Delete));

        var moveRow = new BoxContainer();
        sidebar.AddChild(moveRow);
        _move = AddButton(moveRow, "Move subtree", () =>
        {
            if (_moving is { } index)
            {
                Edit(parent => XamlDocument.Reparent(parent.Document!.Descendants().ElementAt(index), parent));
                return;
            }
            _moving = _selection;
            UpdateMoveButtons();
        });
        _cancelMove = AddButton(moveRow, "Cancel move", () =>
        {
            _moving = null;
            UpdateMoveButtons();
        });

        _toggleVisibility = AddButton(sidebar, "Hide in preview", () =>
        {
            SetHidden(_selection, !State(_nodes[_selection]).Hidden);
            UpdateVisibilityButtons();
        });

        sidebar.AddChild(_attributes);
        var attributes = new BoxContainer();
        sidebar.AddChild(attributes);
        AddButton(attributes, "Set attribute", () => SetAttribute(_attributes.Value));
        AddButton(attributes, "Remove attribute", () => SetAttribute(null));

        var footer = new BoxContainer();
        AddChild(footer);
        AddButton(footer, "Undo", () =>
        {
            if (!_history.TryPeek(out var previous))
                return;
            Show(previous.Document, previous.Document.Descendants().ElementAt(previous.Selection));
            _history.Pop();
            if (_history.Count > 0)
                ShowUnsavedStatus();
        });
        AddButton(footer, "Save to file", () => Save(false));
        _confirmSave = AddButton(footer, "Save anyway", () => Save(true));
        _confirmSave.Visible = false;
        _rawToggle = AddButton(footer, "Show raw XAML", ToggleRaw);
        AddChild(_status);
        Show(source.Document, source.Document.Root!);
    }

    private sealed class ElementTree(XamlEditorPanel editor) : ItemList
    {
        private int _source = -1;
        private Vector2 _start;
        private int _target = -1;

        private int RowAt(Vector2 pixel)
        {
            if (!SizeBox.Contains(pixel / UIScale))
                return -1;
            for (var i = 0; i < Count; i++)
            {
                if (this[i].Region?.Contains(pixel) == true)
                    return i;
            }
            return -1;
        }

        protected override void KeyBindDown(GUIBoundKeyEventArgs args)
        {
            if (args.Function != EngineKeyFunctions.UIClick || editor._moving != null)
            {
                base.KeyBindDown(args);
                return;
            }

            // ItemList normally deselects a selected row on mouse-down. Keep it selected for dragging.
            _start = args.RelativePixelPosition;
            _source = RowAt(_start);
            if (_source >= 0)
                this[_source].Selected = true;
        }

        private int DropTarget(Vector2 pixel)
        {
            if (_source <= 0 || Vector2.Distance(_start, pixel) < 5 * UIScale)
                return -1;
            var row = RowAt(pixel);
            return row >= 0 && XamlDocument.CanReparent(editor._nodes[_source], editor._nodes[row]) ? row : -1;
        }

        protected override void MouseMove(GUIMouseMoveEventArgs args)
        {
            base.MouseMove(args);
            _target = DropTarget(args.RelativePixelPosition);
        }

        protected override void Draw(DrawingHandleScreen handle)
        {
            base.Draw(handle);
            if (_target >= 0 && this[_target].Region is { } region)
                handle.DrawRect(region, Color.Cyan, false);
        }

        public void CancelDrag() => _source = _target = -1;

        protected override void KeyBindUp(GUIBoundKeyEventArgs args)
        {
            base.KeyBindUp(args);
            if (args.Function != EngineKeyFunctions.UIClick)
                return;

            var target = DropTarget(args.RelativePixelPosition);
            var source = _source;
            CancelDrag();
            if (target < 0 || source != editor._selection)
                return;

            try
            {
                editor.Edit(node => XamlDocument.Reparent(node, node.Document!.Descendants().ElementAt(target)));
            }
            catch (Exception e)
            {
                editor._status.Text = e.Message;
            }
        }
    }

    private void Save(bool confirmed)
    {
        if (_history.Count == 0)
        {
            _status.Text = "No changes to save.";
            return;
        }
        if (_canvas is { CompilationFailed: true } && !confirmed)
        {
            _confirmSave.Visible = true;
            _status.Text = $"XAML did not compile. Save anyway? {_canvas.PreviewError}";
            return;
        }
        _source.Save();
        _confirmSave.Visible = false;
        _history.Clear();
        _status.Text = "Saved. Reopen the game UI to see hot-reloaded changes.";
    }

    protected override void ExitedTree()
    {
        base.ExitedTree();
        ReleasePreview();
    }

    internal void ReleasePreview()
    {
        if (_canvas is not { } canvas)
            return;
        _canvas = null;
        XamlPreview.Release(canvas);
    }

    private void ToggleRaw()
    {
        _raw.Visible = !_raw.Visible;
        _rawToggle.Text = _raw.Visible ? "Hide raw XAML" : "Show raw XAML";
        RefreshRaw();
    }

    private void RefreshRaw()
    {
        if (!_raw.Visible)
            return;

        _raw.CursorPosition = default;
        _raw.TextRope = new Rope.Leaf(_source.GetSourceText().ReplaceLineEndings("\n"));
    }

    private Button AddButton(BoxContainer row, string text, Action action)
    {
        var button = new Button { Text = text, HorizontalExpand = true };
        row.AddChild(button);
        button.OnPressed += _ =>
        {
            try
            {
                action();
            }
            catch (Exception e)
            {
                _status.Text = e.Message;
            }
        };
        return button;
    }

    private void SetAttribute(string? value)
    {
        Edit(node =>
        {
            var key = _attributes.Key;
            if (key == "xmlns" || key.Contains('{'))
                throw new ArgumentException("Namespace changes are not supported.");
            node.SetAttributeValue(key, value);
            return node;
        });
    }

    private void Edit(Func<XElement, XElement> edit)
    {
        // Build a candidate first so an invalid property cannot break the current preview.
        var previous = (_source.Document, _selection);
        var candidate = _source.CopyForEdit();
        // Share preview state across undo versions before moving or deleting any nodes. LINQ to XML
        // neither clones nor serializes annotations, so hiding never changes the saved document.
        foreach (var (original, copy) in _nodes.Zip(candidate.Descendants()))
            copy.AddAnnotation(State(original));
        var selected = edit(candidate.Descendants().ElementAt(_selection));
        if (XNode.DeepEquals(candidate, _source.Document))
            return;
        Show(candidate, selected);
        _history.Push(previous);
        ShowUnsavedStatus();
    }

    private void ShowUnsavedStatus()
    {
        _status.Text = _canvas?.PreviewError is { } error
            ? $"Unsaved changes. {PreviewWarning(_canvas)}: {error}"
            : "Unsaved changes. Closing discards them.";
    }

    private static string PreviewWarning(XamlPreview preview) =>
        preview.CompilationFailed ? "XAML did not compile" : "Approximate preview";

    private void Show(XDocument document, XElement selected)
    {
        var preview = new XamlPreview(document.Root!, SelectNode, _source.ResourceName);
        // A custom control can fail in EnteredTree, after AddChild has already parented it.
        try
        {
            _preview.AddChild(preview);
            foreach (var node in document.Descendants())
            {
                if (State(node).Hidden)
                    preview.SetHidden(node, true);
            }
            // ScrollContainer measures on both unbounded axes. Exercise layout now, while
            // a failure can still roll back, rather than in the next client frame.
            preview.Measure(Vector2Helpers.Infinity);
            var size = Vector2.Max(preview.DesiredSize, _preview.Size);
            preview.Arrange(UIBox2.FromDimensions(Vector2.Zero, size));
        }
        catch
        {
            XamlPreview.Release(preview);
            throw;
        }
        ReleasePreview();
        _canvas = preview;
        _confirmSave.Visible = false;
        _source.Document = document;
        RefreshRaw();
        _moving = null;
        _nodes = document.Descendants().ToArray();
        _tree.CancelDrag();
        _tree.Clear();
        _tree.AddItems(_nodes.Select(TreeText));
        SelectNode(selected);
        _status.Text = preview.PreviewError is { } error
            ? $"{PreviewWarning(preview)}: {error}"
            : "Select a control in the preview or tree.";
    }

    private sealed class PreviewState
    {
        public bool Hidden;
    }

    private static PreviewState State(XElement node)
    {
        if (node.Annotation<PreviewState>() is { } state)
            return state;
        state = new PreviewState();
        node.AddAnnotation(state);
        return state;
    }

    private static string TreeText(XElement node)
    {
        var indent = new string(' ', node.Ancestors().Count() * 3);
        var name = (string?) node.Attribute("Name") ?? (string?) node.Attribute("Text");
        var marker = State(node).Hidden ? "[hidden] " : "";
        return $"{indent}{marker}{node.Name.LocalName} {name}";
    }

    private void SetHidden(int index, bool hidden)
    {
        var node = _nodes[index];
        _canvas!.SetHidden(node, hidden);
        State(node).Hidden = hidden;
        _tree[index].Text = TreeText(node);
    }

    private void UpdateMoveButtons()
    {
        var target = _nodes[_selection];
        _cancelMove.Visible = _moving.HasValue;
        _move.Text = _moving.HasValue ? "Move here" : "Move subtree";
        _move.Disabled = _moving is { } index
            ? !XamlDocument.CanReparent(_nodes[index], target)
            : target.Parent == null;
    }

    private void UpdateVisibilityButtons()
    {
        _toggleVisibility.Disabled = _canvas!.SelectedControl == null;
        _toggleVisibility.Text = State(_nodes[_selection]).Hidden ? "Show in preview" : "Hide in preview";
    }

    private void SelectNode(XElement node)
    {
        // ItemList raises OnItemSelected for programmatic selections too.
        _tree[Array.IndexOf(_nodes, node)].Selected = true;
    }

    private void Inspect(int index)
    {
        _selection = index;
        var node = _nodes[index];
        _canvas!.Selected = node;
        UpdateMoveButtons();
        UpdateVisibilityButtons();
        _attributes.Inspect(node, _canvas.PreviewError == null ? _canvas.SelectedControl?.GetType() : null);
    }
}
#endif
