using System.Numerics;
using Content.Shared._Mono.Company;
using Content.Shared._Mono.Sector.Datums;
using Robust.Client.Graphics;
using Robust.Client.ResourceManagement;
using Robust.Client.UserInterface;
using Robust.Shared.Input;
using Robust.Shared.Prototypes;

namespace Content.Client._Mono.Sector.UI;

public sealed partial class StrategicMapControl : Control
{
    [Dependency] private IPrototypeManager _prototypes = default!;
    [Dependency] private IResourceCache _resources = default!;

    private Font _font;
    private SectorTerritories _territories = new();
    private List<SectorMapOutpostDto> _sites = [];
    private List<Color> _colors = [];
    private List<Vector2[]> _regions = [];
    private List<UIBox2> _occupied = [];
    private List<(int Index, int Split, Vector2 First, Vector2 Second)> _labels = [];
    private (Vector2i Size, float UiScale, Vector2 Center, float Zoom, int Selected, int Hovered)? _labelView;
    private List<Vector2> _gridLines = [];
    private Vector2[] _vertices = new Vector2[9];
    private Vector2 _center;
    private float _scale = 1f;
    private bool _fit = true;
    private Vector2? _press;
    private Vector2 _panStart;
    private bool _dragging;
    private NetEntity? _hovered;

    public NetEntity? Selected { get; set; }
    public event Action<NetEntity>? OnOutpostClicked;

    public StrategicMapControl()
    {
        IoCManager.InjectDependencies(this);
        _font = new VectorFont(_resources.GetResource<FontResource>("/Fonts/NotoSans/NotoSans-Regular.ttf"), 10);
        MouseFilter = MouseFilterMode.Stop;
        MinHeight = 400;
        RectClipContent = true;
    }

    public void SetState(SectorMapStateMessage state)
    {
        if (_sites.Count == 0)
            Fit();

        _sites = state.Outposts;
        _labelView = null;
        _colors.Clear();
        foreach (var site in _sites)
        {
            _colors.Add(site.Control switch
            {
                SectorControl.Contested => Color.FromHex("#EDAD42"),
                SectorControl.Controlled when _prototypes.TryIndex(site.Owner, out CompanyPrototype? company) => company.Color,
                _ => Color.FromHex("#9DA7A3"),
            });
        }

        if (!_territories.Update(_sites))
            return;

        _regions.Clear();
        for (var i = 0; i < _sites.Count; i++)
        {
            var polygon = _territories.GetRegion(i);
            _regions.Add(polygon);
            if (_vertices.Length <= polygon.Length)
                _vertices = new Vector2[polygon.Length + 1];
        }
    }

    public Color SiteColor(int index) => _colors[index];

    public void Fit() => _fit = true;

    private NetEntity? SiteAt(Vector2 screen) =>
        _territories.TerritoryAt(ToWorld(screen)) is { } index ? _sites[index].Grid : null;

    private void CenterOnContent()
    {
        var min = new Vector2(float.MaxValue);
        var max = new Vector2(float.MinValue);
        foreach (var region in _regions)
        {
            foreach (var point in region)
            {
                min = Vector2.Min(min, point);
                max = Vector2.Max(max, point);
            }
        }

        _center = (min + max) * 0.5f;
        var scale = (Vector2) PixelSize / (max - min);
        _scale = Math.Min(scale.X, scale.Y) * 0.9f;
        _fit = false;
    }

    private Vector2 ToScreen(Vector2 world) => PixelSize / 2f + (world - _center) * new Vector2(_scale, -_scale);

    private Vector2 ToWorld(Vector2 screen) => _center + (screen - PixelSize / 2f) / new Vector2(_scale, -_scale);

    protected override void Draw(DrawingHandleScreen handle)
    {
        base.Draw(handle);
        if (_sites.Count == 0 || PixelSize.X <= 0 || PixelSize.Y <= 0)
            return;

        if (_fit)
            CenterOnContent();

        DrawGrid(handle);
        var selected = -1;
        var hovered = -1;
        for (var i = 0; i < _sites.Count; i++)
        {
            if (_sites[i].Grid == Selected)
                selected = i;
            else
                DrawRegion(handle, i, false);
            if (_sites[i].Grid == _hovered)
                hovered = i;
        }

        if (selected >= 0)
            DrawRegion(handle, selected, true);

        for (var i = 0; i < _sites.Count; i++)
        {
            if (i != hovered && i != selected)
                DrawMarker(handle, i, false);
        }

        if (selected >= 0 && selected != hovered)
            DrawMarker(handle, selected, true);
        if (hovered >= 0)
            DrawMarker(handle, hovered, true);

        DrawLabels(handle, selected, hovered);
    }

    private void DrawGrid(DrawingHandleScreen handle)
    {
        var step = SectorGrid.CellSize * _scale;
        while (step < 26f * UIScale)
            step *= 2f;

        var origin = ToScreen(Vector2.Zero);
        var color = Color.White.WithAlpha(0.11f);
        var dx = new Vector2(1.5f * UIScale, 0f);
        var dy = new Vector2(0f, 1.5f * UIScale);
        for (var x = origin.X % step; x < PixelSize.X; x += step)
        {
            _gridLines.Clear();
            for (var y = origin.Y % step; y < PixelSize.Y; y += step)
            {
                var point = new Vector2(x, y);
                _gridLines.Add(point - dx);
                _gridLines.Add(point + dx);
                _gridLines.Add(point - dy);
                _gridLines.Add(point + dy);
            }

            if (_gridLines.Count > 0)
                handle.DrawPrimitives(DrawPrimitiveTopology.LineList, _gridLines, color);
        }
    }

    private void DrawRegion(DrawingHandleScreen handle, int index, bool selected)
    {
        var polygon = _regions[index];
        if (polygon.Length < 3)
            return;

        var vertices = _vertices.AsSpan(0, polygon.Length + 1);
        for (var i = 0; i < polygon.Length; i++)
            vertices[i] = ToScreen(polygon[i]);
        vertices[^1] = vertices[0];

        var site = _sites[index];
        var color = _colors[index];
        var alpha = site.Control == SectorControl.Unclaimed ? 0.09f : 0.24f;
        if (selected || site.Grid == _hovered)
            alpha += 0.12f;

        handle.DrawPrimitives(DrawPrimitiveTopology.TriangleFan, vertices[..^1], color.WithAlpha(alpha));
        handle.DrawPrimitives(DrawPrimitiveTopology.LineStrip, vertices, selected ? Color.White : color.WithAlpha(0.75f));
    }

    private void DrawMarker(DrawingHandleScreen handle, int index, bool highlight)
    {
        var site = _sites[index];
        var center = ToScreen(site.WorldPos);
        var radius = 5f * UIScale;
        var color = _colors[index];
        handle.DrawCircle(center, radius + UIScale, Color.Black);
        if (site.Capturable)
        {
            handle.DrawCircle(center, radius, color, site.Control != SectorControl.Unclaimed);
        }
        else
        {
            var x = new Vector2(radius, 0f);
            var y = new Vector2(0f, radius);
            _vertices[0] = center - y;
            _vertices[1] = center + x;
            _vertices[2] = center + y;
            _vertices[3] = center - x;
            handle.DrawPrimitives(DrawPrimitiveTopology.TriangleFan, _vertices.AsSpan(0, 4), color);
        }

        if (highlight)
            handle.DrawCircle(center, radius + 3f * UIScale, Color.White, false);
    }

    private void DrawLabels(DrawingHandleScreen handle, int selected, int hovered)
    {
        var view = (PixelSize, UIScale, _center, _scale, selected, hovered);
        if (_labelView != view)
        {
            _labelView = view;
            _labels.Clear();
            _occupied.Clear();
            for (var i = 0; i < _sites.Count; i++)
            {
                var center = ToScreen(_sites[i].WorldPos);
                var extent = new Vector2((i == selected || i == hovered ? 8f : 6f) * UIScale);
                _occupied.Add(new UIBox2(center - extent, center + extent));
            }

            if (hovered >= 0)
                PlaceLabel(handle, hovered);
            if (selected >= 0 && selected != hovered)
                PlaceLabel(handle, selected);
            for (var i = 0; i < _sites.Count; i++)
            {
                if (i != selected && i != hovered)
                    PlaceLabel(handle, i);
            }
        }

        foreach (var (index, split, first, second) in _labels)
        {
            var name = _sites[index].Name.AsSpan();
            var color = index == selected || index == hovered ? Color.White : Color.LightGray;
            handle.DrawString(_font, first, name[..split], UIScale, color, TextOutline.Default);
            if (split < name.Length)
                handle.DrawString(_font, second, name[(split + 1)..], UIScale, color, TextOutline.Default);
        }
    }

    private void PlaceLabel(DrawingHandleScreen handle, int index)
    {
        var site = _sites[index];
        var center = ToScreen(site.WorldPos);
        if (center.X < 0 || center.Y < 0 || center.X > PixelSize.X || center.Y > PixelSize.Y)
            return;

        var name = site.Name.AsSpan();
        var first = handle.GetDimensions(_font, name, UIScale);
        var second = Vector2.Zero;
        var split = name.Length;
        if (first.X > MathF.Max(96f * UIScale, 3f * SectorGrid.CellSize * _scale))
        {
            for (var i = 1; i < name.Length - 1; i++)
            {
                if (name[i] == ' ' && Math.Abs(2 * i - name.Length) < Math.Abs(2 * split - name.Length))
                    split = i;
            }

            if (split < name.Length)
            {
                first = handle.GetDimensions(_font, name[..split], UIScale);
                second = handle.GetDimensions(_font, name[(split + 1)..], UIScale);
            }
        }

        var padding = 2f * UIScale;
        var size = new Vector2(Math.Max(first.X, second.X), first.Y + second.Y) + new Vector2(2f * padding);
        var gap = 12f * UIScale;
        var best = float.NegativeInfinity;
        UIBox2? placement = null;
        for (var i = 0; i < 8; i++)
        {
            var offset = i switch
            {
                0 => new Vector2(-size.X / 2f, gap),
                1 => new Vector2(-size.X / 2f, -gap - size.Y),
                2 => new Vector2(gap, -size.Y / 2f),
                3 => new Vector2(-gap - size.X, -size.Y / 2f),
                4 => new Vector2(0f, gap),
                5 => new Vector2(-size.X, gap),
                6 => new Vector2(0f, -gap - size.Y),
                _ => new Vector2(-size.X, -gap - size.Y),
            };
            var pos = Vector2.Clamp(center + offset, Vector2.Zero, Vector2.Max(Vector2.Zero, PixelSize - size));
            var box = UIBox2.FromDimensions(pos, size);
            if (Overlaps(box))
                continue;

            var clearance = LabelClearance(_regions[index], box);
            if (clearance <= best)
                continue;

            best = clearance;
            placement = box;
            if (clearance >= 0f)
                break;
        }

        if (placement is not { } label)
            return;

        _occupied.Add(label);
        var top = label.Top + padding;
        _labels.Add((index, split,
            new Vector2(label.Center.X - first.X / 2f, top),
            new Vector2(label.Center.X - second.X / 2f, top + first.Y)));
    }

    private float LabelClearance(Vector2[] region, UIBox2 box)
    {
        if (region.Length < 3)
            return float.NegativeInfinity;

        var clearance = float.PositiveInfinity;
        var previous = ToScreen(region[^1]);
        foreach (var point in region)
        {
            var current = ToScreen(point);
            var edge = current - previous;
            previous = current;
            if (edge == Vector2.Zero)
                continue;

            var normal = Vector2.Normalize(new Vector2(edge.Y, -edge.X));
            var distance = Vector2.Dot(normal, box.Center - current);
            var extent = Vector2.Dot(Vector2.Abs(normal), box.Size) * 0.5f;
            clearance = Math.Min(clearance, distance - extent + Math.Min(0f, distance));
        }

        return clearance;
    }

    private bool Overlaps(UIBox2 box)
    {
        foreach (var other in _occupied)
        {
            if (box.Intersects(other))
                return true;
        }

        return false;
    }

    protected override void KeyBindDown(GUIBoundKeyEventArgs args)
    {
        base.KeyBindDown(args);
        if (args.Handled || args.Function != EngineKeyFunctions.UIClick)
            return;

        _press = args.RelativePixelPosition;
        _panStart = _center;
        _dragging = false;
        args.Handle();
    }

    protected override void KeyBindUp(GUIBoundKeyEventArgs args)
    {
        base.KeyBindUp(args);
        if (args.Function != EngineKeyFunctions.UIClick || _press == null)
            return;

        _press = null;
        if (!_dragging && SiteAt(args.RelativePixelPosition) is { } grid)
            OnOutpostClicked?.Invoke(grid);
        args.Handle();
    }

    protected override void MouseMove(GUIMouseMoveEventArgs args)
    {
        base.MouseMove(args);
        var mouse = args.RelativePixelPosition;
        if (_press is { } start)
        {
            var delta = mouse - start;
            _dragging |= delta.LengthSquared() > 9f * UIScale * UIScale;
            if (_dragging)
                _center = _panStart - delta / new Vector2(_scale, -_scale);
        }

        _hovered = SiteAt(mouse);
    }

    protected override void MouseExited()
    {
        base.MouseExited();
        _hovered = null;
    }

    protected override void MouseWheel(GUIMouseWheelEventArgs args)
    {
        base.MouseWheel(args);
        if (_sites.Count == 0 || _press != null || args.Delta.Y == 0)
            return;

        var mouse = args.RelativePixelPosition;
        var before = ToWorld(mouse);
        var unit = UIScale / SectorGrid.CellSize;
        _scale = Math.Clamp(_scale * (args.Delta.Y > 0 ? 1.15f : 1f / 1.15f), 5f * unit, 240f * unit);
        _center += before - ToWorld(mouse);
        args.Handle();
    }
}
