#if DEBUG || TOOLS
using System.Globalization;
using System.Linq;
using System.Numerics;
using System.Xml.Linq;
using Robust.Shared.Localization;
using Robust.Shared.Maths;
using Robust.Client.Graphics;
using Robust.Client.UserInterface;
using Robust.Client.UserInterface.Controls;
using Robust.Client.UserInterface.CustomControls;
using Robust.Shared.Input;

namespace Content.Client.Debugging.XamlEditor;

/// <summary>Render a private XAML tree with a selection overlay.</summary>
internal sealed class XamlPreview : Control
{
    private readonly Dictionary<XElement, Control> _controls = new();
    private readonly Dictionary<XElement, bool> _visibilityBeforeHide = new();
    public XElement? Selected { get; set; }
    internal Control? SelectedControl => Selected == null ? null : _controls.GetValueOrDefault(Selected);
    public string? PreviewError { get; }
    public bool CompilationFailed { get; }

    public XamlPreview(XElement root, Action<XElement> select, string resourceName = "Content.Client.Preview.xaml")
    {
        ValidateLayout(root);
        Control contents;
        var nodes = new List<(XElement Source, string Name)>();
        var compiled = false;
        try
        {
            var populate = XamlPreviewCompiler.CompilePreview(root, resourceName, nodes);
            compiled = true;
            contents = XamlPreviewCompiler.Build(root, populate, nodes, _controls);
        }
        catch (Exception e)
        {
            // Missing types and constructors that require a running game shouldn't prevent editing.
            CompilationFailed = !compiled;
            PreviewError = e.GetBaseException().Message;
            _controls.Clear();
            contents = BuildFallback(root);
        }

        // Check the effective constraints, including vector setters and controls hidden from Measure.
        foreach (var control in _controls.Values)
        {
            if (control.MinWidth <= control.MaxWidth && control.MinHeight <= control.MaxHeight)
                continue;
            Release(contents);
            throw new FormatException("Minimum width and height must not exceed the corresponding maximum.");
        }
        if (contents is BaseWindow)
        {
            HorizontalAlignment = HAlignment.Center;
            VerticalAlignment = VAlignment.Center;
        }
        AddChild(contents);
        // Intercept clicks above the entire preview, including window close buttons and line edits.
        var overlay = new SelectionOverlay(this) { MouseFilter = MouseFilterMode.Stop };
        AddChild(overlay);
        overlay.OnKeyBindDown += args =>
        {
            if (args.Function != EngineKeyFunctions.UIClick)
                return;

            var position = overlay.GlobalPosition + args.RelativePosition;
            foreach (var (node, control) in _controls.Reverse())
            {
                if (!control.VisibleInTree || !control.GlobalRect.Contains(position))
                    continue;
                select(node);
                break;
            }
            args.Handle();
        };
    }

    internal static void Release(Control control)
    {
        // Detach first for ExitedTree, then run legacy controls' Dispose-only unsubscribe hooks.
        control.Orphan();
        ((IDisposable) control).Dispose();
    }

    public void SetHidden(XElement node, bool hidden)
    {
        if (!_controls.TryGetValue(node, out var control))
            return;

        if (hidden)
        {
            _visibilityBeforeHide.TryAdd(node, control.Visible);
            control.Visible = false;
        }
        else if (_visibilityBeforeHide.Remove(node, out var visible))
            control.Visible = visible;
    }

    private sealed class SelectionOverlay(XamlPreview preview) : Control
    {
        protected override void Draw(DrawingHandleScreen handle)
        {
            if (preview.SelectedControl is not { VisibleInTree: true } control)
                return;

            var rect = UIBox2.FromDimensions((control.GlobalPosition - GlobalPosition) * UIScale, control.PixelSize);
            handle.DrawRect(rect, Color.Cyan, false);
        }
    }

    public static readonly Dictionary<string, Func<Control>> Palette = new()
    {
        ["Label"] = () => new Label(),
        ["Button"] = () => new Button(),
        ["LineEdit"] = () => new LineEdit(),
        ["CheckBox"] = () => new CheckBox(),
        ["BoxContainer"] = () => new BoxContainer(),
        ["PanelContainer"] = () => new PanelContainer(),
        ["GridContainer"] = () => new GridContainer(),
        ["ScrollContainer"] = () => new ScrollContainer(),
        ["Control"] = () => new Control(),
    };

    // XamlX accepts non-finite floats and undefined numeric enum values. Reject those before the
    // candidate can reach the live layout pass, which runs outside the editor's error handler.
    private static void ValidateLayout(XElement root)
    {
        foreach (var attribute in root.DescendantsAndSelf().Attributes())
        {
            if (attribute.Name.Namespace != XNamespace.None || attribute.Value.StartsWith('{'))
                continue;

            var value = attribute.Value;
            switch (attribute.Name.LocalName)
            {
                case "Orientation" when attribute.Parent!.Name.LocalName == "BoxContainer":
                    Choice<BoxContainer.LayoutOrientation>(value);
                    break;
                case "Align" when attribute.Parent!.Name.LocalName == "BoxContainer":
                    Choice<BoxContainer.AlignMode>(value);
                    break;
                case "HorizontalAlignment": Choice<HAlignment>(value); break;
                case "VerticalAlignment": Choice<VAlignment>(value); break;
                case "MinSize" or "MaxSize" or "SetSize": ParseSize(value); break;
                case "MinWidth" or "MinHeight" or "MaxWidth" or "MaxHeight" or "SetWidth" or "SetHeight" or "SizeFlagsStretchRatio":
                    Number(value);
                    break;
                case "Margin" when Numbers(value).Length is not (1 or 2 or 4):
                    throw new FormatException("Margin expects 1, 2 or 4 numbers.");
            }
        }
    }

    private Control BuildFallback(XElement node)
    {
        var type = node.Name.LocalName;
        Control control = type switch
        {
            "DefaultWindow" or "FancyWindow" => new DefaultWindow(),
            _ when Palette.TryGetValue(type, out var create) => create(),
            _ when node.HasElements => new BoxContainer { Orientation = BoxContainer.LayoutOrientation.Vertical },
            _ => new Label { Text = $"[{type}]" },
        };

        _controls.Add(node, control);
        foreach (var attribute in node.Attributes())
        {
            if (!attribute.IsNamespaceDeclaration && attribute.Name.Namespace == XNamespace.None)
                Apply(control, attribute.Name.LocalName, attribute.Value);
        }

        foreach (var child in node.Elements().Where(e => !e.Name.LocalName.Contains('.')))
            control.XamlChildren.Add(BuildFallback(child));
        return control;
    }

    private static void Apply(Control control, string key, string value)
    {
        if (value.StartsWith("{Loc ") && value.EndsWith('}'))
            value = Loc.GetString(value[5..^1].Trim().Trim('\'', '"'));
        else if (value.StartsWith('{'))
            return;

        switch (key)
        {
            case "Text" when control is Label label: label.Text = value; break;
            case "Text" when control is CheckBox check: check.Text = value; break;
            case "Text" when control is Button button: button.Text = value; break;
            case "Text" when control is LineEdit line: line.Text = value; break;
            case "PlaceHolder" when control is LineEdit line: line.PlaceHolder = value; break;
            case "Title" when control is DefaultWindow window: window.Title = value; break;
            case "Disabled" when control is BaseButton button: button.Disabled = bool.Parse(value); break;
            case "Orientation" when control is BoxContainer box: box.Orientation = Choice<BoxContainer.LayoutOrientation>(value); break;
            case "SeparationOverride" when control is BoxContainer box: box.SeparationOverride = int.Parse(value, CultureInfo.InvariantCulture); break;
            case "Columns" when control is GridContainer grid: grid.Columns = int.Parse(value, CultureInfo.InvariantCulture); break;
            case "Visible": control.Visible = bool.Parse(value); break;
            case "HorizontalExpand": control.HorizontalExpand = bool.Parse(value); break;
            case "VerticalExpand": control.VerticalExpand = bool.Parse(value); break;
            case "HorizontalAlignment": control.HorizontalAlignment = Choice<HAlignment>(value); break;
            case "VerticalAlignment": control.VerticalAlignment = Choice<VAlignment>(value); break;
            case "SizeFlagsStretchRatio": control.SizeFlagsStretchRatio = Number(value); break;
            case "MinSize": control.MinSize = ParseSize(value); break;
            case "SetSize": control.SetSize = ParseSize(value); break;
            case "MaxSize": control.MaxSize = ParseSize(value); break;
            case "MinWidth": control.MinWidth = Number(value); break;
            case "MinHeight": control.MinHeight = Number(value); break;
            case "SetWidth": control.SetWidth = Number(value); break;
            case "SetHeight": control.SetHeight = Number(value); break;
            case "MaxWidth": control.MaxWidth = Number(value); break;
            case "MaxHeight": control.MaxHeight = Number(value); break;
            case "Margin":
                control.Margin = Numbers(value) switch
                {
                    [var all] => new Thickness(all),
                    [var x, var y] => new Thickness(x, y),
                    [var l, var t, var r, var b] => new Thickness(l, t, r, b),
                    _ => throw new FormatException("Margin expects 1, 2 or 4 numbers."),
                };
                break;
            case "StyleClasses":
                foreach (var style in value.Split(' ', StringSplitOptions.RemoveEmptyEntries))
                    control.AddStyleClass(style);
                break;
        }
    }

    private static T Choice<T>(string text) where T : struct, Enum
    {
        if (!Enum.IsDefined(typeof(T), text))
            throw new FormatException($"Expected one of: {string.Join(", ", Enum.GetNames<T>())}.");
        return Enum.Parse<T>(text);
    }

    private static float Number(string text)
    {
        if (!float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) || !float.IsFinite(value))
            throw new FormatException($"Expected a finite number, got '{text}'.");
        return value;
    }

    private static float[] Numbers(string text) =>
        text.Split([' ', ','], StringSplitOptions.RemoveEmptyEntries).Select(Number).ToArray();

    private static Vector2 ParseSize(string text) => Numbers(text) is [var x, var y]
        ? new Vector2(x, y)
        : throw new FormatException("Size expects two numbers.");
}
#endif
