using System.Numerics;
using System.Runtime.InteropServices;
using Content.Shared._Mono.Crocus;
using Robust.Client.Graphics;

namespace Content.Client._Mono.Crocus;

public enum CrocusMapTool : byte
{
    Pan,
    Draw,
    Pin,
    Erase,
}

public sealed partial class CrocusTacticalMapControl
{
    public event Action<BoundUserInterfaceMessage>? Edit;
    public event Action? PinSelected;

    private CrocusMapTool _tool;
    private List<CrocusMapMark> _marks = new();
    private List<Vector2> _stroke = new();
    private List<Vector2> _strip = new();
    private Vector2? _pendingPin;
    private int _hovered;
    private Color _ink = Color.FromHex("#ff6961");

    public void SetMarks(CrocusMapMark[] marks)
    {
        _marks.Clear();
        _marks.AddRange(marks);
    }

    public void ApplyChange(CrocusMapChange change)
    {
        if (change.Removed != 0)
            _marks.RemoveAll(mark => mark.Id == change.Removed);
        if (change.Added is { } mark)
            _marks.Add(mark);
    }

    public void SetTool(CrocusMapTool tool)
    {
        _tool = tool;
        _stroke.Clear();
        _pendingPin = _drag = null;
        _hovered = 0;
    }

    private Vector2 ToMap(Vector2 pixel) => _center + (pixel - Midpoint) / new Vector2(Scale, -Scale);

    private void BeginEdit(Vector2 pixel)
    {
        var point = ToMap(pixel);
        if (!_bounds.ContainsTile(point.Floored()))
            return;

        switch (_tool)
        {
            case CrocusMapTool.Draw:
                _stroke.Clear();
                _stroke.Add(point);
                break;
            case CrocusMapTool.Pin:
                _pendingPin = point;
                PinSelected?.Invoke();
                break;
            case CrocusMapTool.Erase:
                var id = HitTestMark(pixel);
                if (id != 0)
                    Edit?.Invoke(new CrocusMapErase(id));
                break;
        }
    }

    public bool PlacePin(string label)
    {
        if (_pendingPin is not { } point || _depth is not { } depth || string.IsNullOrWhiteSpace(label))
            return false;

        Edit?.Invoke(new CrocusMapPlace(depth, [point], label));
        _pendingPin = null;
        return true;
    }

    private void AppendPoint(Vector2 pixel, bool last = false)
    {
        var point = ToMap(pixel);
        var distance = Vector2.DistanceSquared(_stroke[^1], point) * Scale * Scale;
        if (distance < (last ? 1 : 25) || !_bounds.ContainsTile(point.Floored()) || !PixelSizeBox.Contains(pixel.Floored()))
            return;

        if (_stroke.Count >= _chart.MaxStrokePoints)
        {
            var keep = 1;
            for (var i = 2; i < _stroke.Count; i += 2)
                _stroke[keep++] = _stroke[i];
            _stroke.RemoveRange(keep, _stroke.Count - keep);
        }
        _stroke.Add(point);
    }

    private int HitTestMark(Vector2 pixel)
    {
        var point = ToMap(pixel);
        var radius = 10 * UIScale / Scale;
        var closest = radius * radius;
        var id = 0;
        var pin = false;
        foreach (var mark in _marks)
        {
            if (!mark.Mine || mark.Level != _depth || pin && mark.Points.Length > 1)
                continue;

            var start = mark.Points[0];
            if (mark.Points.Length == 1)
            {
                var distance = Vector2.DistanceSquared(point, start);
                if (distance <= (pin ? closest : radius * radius))
                {
                    pin = true;
                    closest = distance;
                    id = mark.Id;
                }
                continue;
            }

            foreach (var end in mark.Points.AsSpan(1))
            {
                var line = end - start;
                var t = line == Vector2.Zero ? 0 : Math.Clamp(Vector2.Dot(point - start, line) / line.LengthSquared(), 0, 1);
                var distance = Vector2.DistanceSquared(point, start + line * t);
                if (distance <= closest)
                {
                    closest = distance;
                    id = mark.Id;
                }
                start = end;
            }
        }
        return id;
    }

    protected override void MouseExited()
    {
        base.MouseExited();
        _hovered = 0;
    }

    private void DrawMarks(DrawingHandleScreen handle, Matrix3x2 view, int depth)
    {
        foreach (var mark in _marks)
        {
            if (mark.Level == depth && mark.Points.Length > 1)
                DrawStroke(handle, view, mark.Points, mark.Id == _hovered ? Color.White : _ink);
        }
        if (_stroke.Count > 1)
            DrawStroke(handle, view, CollectionsMarshal.AsSpan(_stroke), _ink);

        foreach (var mark in _marks)
        {
            if (mark.Level != depth || mark.Points.Length != 1)
                continue;

            var point = Vector2.Transform(mark.Points[0], view);
            if (!PixelSizeBox.Contains(point.Floored()))
                continue;

            var color = mark.Id == _hovered ? Color.White : _ink;
            DrawIcon(handle, point, _pin, color, 7);
            var size = handle.GetDimensions(_font, mark.Label, UIScale);
            var x = Math.Clamp(point.X - size.X / 2, 0, Math.Max(0, PixelWidth - size.X));
            var y = point.Y - 9 * UIScale - size.Y;
            if (y < 0)
                y = point.Y + 9 * UIScale;
            handle.DrawString(_font, new Vector2(x, y), mark.Label, UIScale, Color.White, TextOutline.Default);
        }

        if (_pendingPin is { } pin)
            DrawIcon(handle, Vector2.Transform(pin, view), _pin, Color.White, 7);
    }

    private void DrawStroke(DrawingHandleScreen handle, Matrix3x2 view, ReadOnlySpan<Vector2> points, Color ink)
    {
        _strip.Clear();
        var previous = Vector2.Transform(points[0], view);
        var current = previous;
        for (var i = 0; i < points.Length; i++)
        {
            var next = i + 1 == points.Length ? current : Vector2.Transform(points[i + 1], view);
            var tangent = next - previous;
            if (tangent != Vector2.Zero)
            {
                var normal = Vector2.Normalize(new Vector2(-tangent.Y, tangent.X)) * (1.5f * UIScale);
                _strip.Add(current - normal);
                _strip.Add(current + normal);
            }
            previous = current;
            current = next;
        }
        if (_strip.Count >= 4)
            handle.DrawPrimitives(DrawPrimitiveTopology.TriangleStrip, _strip, ink);
    }
}
