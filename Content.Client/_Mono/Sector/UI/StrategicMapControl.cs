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
    private List<SectorMapOutpostDto> _sites = [];
    private List<Color> _colors = [];
    private List<Vector2[]> _regions = [];
    private List<UIBox2> _occupied = [];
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

        var rebuild = _sites.Count != state.Outposts.Count;
        _colors.Clear();
        for (var i = 0; i < state.Outposts.Count; i++)
        {
            var site = state.Outposts[i];
            if (!rebuild && (site.WorldPos != _sites[i].WorldPos || site.SectorRadius != _sites[i].SectorRadius))
                rebuild = true;

            _colors.Add(site.Control switch
            {
                SectorControl.Contested => Color.FromHex("#EDAD42"),
                SectorControl.Controlled when _prototypes.TryIndex(site.Owner, out CompanyPrototype? company) => company.Color,
                _ => Color.FromHex("#9DA7A3"),
            });
        }

        _sites = state.Outposts;
        if (rebuild)
            BuildRegions();
    }

    public Color SiteColor(int index) => _colors[index];

    public void Fit() => _fit = true;

    private void BuildRegions()
    {
        _regions.Clear();
        var polygon = new List<Vector2>(8 + _sites.Count);
        var clipped = new List<Vector2>(8 + _sites.Count);
        for (var i = 0; i < _sites.Count; i++)
        {
            var site = _sites[i];
            var r = SectorGrid.Reach(site.SectorRadius);
            var c = r * SectorGrid.CornerRatio;
            polygon.Clear();
            polygon.Add(new Vector2(r, c));
            polygon.Add(new Vector2(c, r));
            polygon.Add(new Vector2(-c, r));
            polygon.Add(new Vector2(-r, c));
            polygon.Add(new Vector2(-r, -c));
            polygon.Add(new Vector2(-c, -r));
            polygon.Add(new Vector2(c, -r));
            polygon.Add(new Vector2(r, -c));

            for (var j = 0; j < _sites.Count && polygon.Count != 0; j++)
            {
                if (i == j)
                    continue;

                var normal = _sites[j].WorldPos - site.WorldPos;
                if (normal == Vector2.Zero)
                {
                    if (j < i)
                        polygon.Clear();
                    continue;
                }

                var limit = normal.LengthSquared() * 0.5f;
                if (limit >= 2f * (r * r + c * c))
                    continue;

                clipped.Clear();
                var previous = polygon[^1];
                var previousSide = Vector2.Dot(previous, normal) - limit;
                foreach (var current in polygon)
                {
                    var side = Vector2.Dot(current, normal) - limit;
                    if ((side <= 0f) != (previousSide <= 0f))
                        clipped.Add(Vector2.Lerp(previous, current, previousSide / (previousSide - side)));
                    if (side <= 0f)
                        clipped.Add(current);

                    previous = current;
                    previousSide = side;
                }

                (polygon, clipped) = (clipped, polygon);
            }

            for (var j = 0; j < polygon.Count; j++)
                polygon[j] += site.WorldPos;
            _regions.Add(polygon.ToArray());
            if (_vertices.Length <= polygon.Count)
                _vertices = new Vector2[polygon.Count + 1];
        }
    }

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

        _occupied.Clear();
        for (var i = 0; i < _sites.Count; i++)
        {
            if (i != hovered && i != selected)
                DrawMarker(handle, i, false);
        }

        if (selected >= 0 && selected != hovered)
            DrawMarker(handle, selected, true);
        if (hovered >= 0)
        {
            DrawMarker(handle, hovered, true);
            DrawLabel(handle, hovered, true);
        }
        if (selected >= 0 && selected != hovered)
            DrawLabel(handle, selected, true);

        for (var i = 0; i < _sites.Count; i++)
        {
            if (i != selected && i != hovered)
                DrawLabel(handle, i, false);
        }
    }

    private void DrawGrid(DrawingHandleScreen handle)
    {
        var step = SectorGrid.CellSize * _scale;
        while (step < 26f * UIScale)
            step *= 2f;

        var origin = ToScreen(Vector2.Zero);
        var color = Color.White.WithAlpha(0.17f);
        var dx = new Vector2(2f * UIScale, 0f);
        var dy = new Vector2(0f, 2f * UIScale);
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
        var extent = new Vector2((highlight ? 8f : 6f) * UIScale);
        _occupied.Add(new UIBox2(center - extent, center + extent));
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

    private void DrawLabel(DrawingHandleScreen handle, int index, bool highlight)
    {
        var site = _sites[index];
        var center = ToScreen(site.WorldPos);
        if (center.X < 0 || center.Y < 0 || center.X > PixelSize.X || center.Y > PixelSize.Y)
            return;

        var padding = new Vector2(3f, 1f) * UIScale;
        var size = handle.GetDimensions(_font, site.Name, UIScale) + 2f * padding;
        var x = Math.Clamp(center.X - size.X / 2f, 0f, Math.Max(0f, PixelSize.X - size.X));
        var gap = 10f * UIScale;
        var box = UIBox2.FromDimensions(new Vector2(x, center.Y + gap), size);
        if (box.Bottom > PixelSize.Y || Overlaps(box))
        {
            box = UIBox2.FromDimensions(new Vector2(x, center.Y - gap - size.Y), size);
            if (box.Top < 0 || Overlaps(box))
                return;
        }

        _occupied.Add(box);
        handle.DrawRect(box, Color.Black.WithAlpha(0.7f));
        handle.DrawString(_font, box.TopLeft + padding, site.Name, UIScale, highlight ? Color.White : Color.LightGray);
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
        if (!_dragging && SectorGrid.TerritoryAt(_sites, ToWorld(args.RelativePixelPosition)) is { } site)
            OnOutpostClicked?.Invoke(site.Grid);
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

        _hovered = SectorGrid.TerritoryAt(_sites, ToWorld(mouse))?.Grid;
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
