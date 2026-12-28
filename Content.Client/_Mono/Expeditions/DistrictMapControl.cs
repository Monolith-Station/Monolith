using System.Globalization;
using System.Numerics;
using System.Text;
using Content.Client.UserInterface.Controls;
using Content.Shared._Mono.Expeditions;
using Robust.Client.Graphics;
using Robust.Client.ResourceManagement;
using Robust.Client.UserInterface;
using Robust.Shared.Input;

namespace Content.Client._Mono.Expeditions;

internal sealed partial class DistrictMapControl : MapGridControl
{
    private DistrictMapSystem _system;
    private DistrictChart _chart;
    private Font _font;
    private Dictionary<DistrictPlace, (string Text, Vector2 Size, float Scale)> _names = new();
    private string?[] _hoverNames;
    private List<UIBox2> _occupied = new();
    private List<Vector2> _lines = new();
    private float _labelScale;
    private string _north = Loc.GetString("district-map-north");
    private (string Text, float Width) _scale10 = (Loc.GetString("district-map-scale", ("meters", 10)), 0f);
    private (string Text, float Width) _scale50 = (Loc.GetString("district-map-scale", ("meters", 50)), 0f);
    private (string Text, float Width) _scale100 = (Loc.GetString("district-map-scale", ("meters", 100)), 0f);
    private (string Text, Vector2 Size)[] _columns = new (string, Vector2)[DistrictChart.SectorCount];
    private (string Text, Vector2 Size)[] _rows = new (string, Vector2)[DistrictChart.SectorCount];
    private Vector2? _cursor;
    private int _hoverLabelIndex = -1;
    private int _hoverDepth;
    private HashSet<int> _stairLots = new();
    private (string Text, Vector2 Size) _hoverLabel;
    private float _rowInkHeight;
    private float _rowTextOffset;
    private Color _grid = new(52, 60, 53);
    private Color _gridText = new(169, 179, 161);
    private Color _street = new(178, 170, 144);
    private Color _path = new(137, 132, 116);
    private Color _signal = new(126, 241, 203);
    private Color _pin = new(255, 189, 88);
    private Color _ink = new(19, 25, 23);
    private Color _text = new(229, 232, 214);
    public Vector2? Player;
    public int Depth;

    internal DistrictMapControl(DistrictMapSystem system, DistrictChart chart) : base(26, 1000, chart.Radius * 1.55f)
    {
        _system = system;
        _chart = chart;
        _font = new VectorFont(IoCManager.Resolve<IResourceCache>().GetResource<FontResource>("/Fonts/NotoSans/NotoSans-Regular.ttf"), 10);
        Draggable = true;
        SetSize = new Vector2(648, 500);
        for (var i = 0; i < DistrictChart.SectorCount; i++)
        {
            _columns[i].Text = DistrictChart.SectorColumns[i].ToString();
            _rows[i].Text = (i + 1).ToString(CultureInfo.InvariantCulture);
        }
        _hoverNames = new string?[chart.Lots.Count];
        for (var i = 0; i < chart.Lots.Count; i++)
        {
            var (bounds, place) = chart.Lots[i];
            if (place == DistrictPlace.Building)
                continue;
            if (!_names.TryGetValue(place, out var name))
            {
                name = (Loc.GetString($"district-map-{place.ToString().ToLowerInvariant()}"), Vector2.Zero, 0f);
                _names.Add(place, name);
            }
            var sector = chart.Sector(bounds.Center);
            _hoverNames[i] = sector == null
                ? name.Text
                : Loc.GetString("district-map-place-sector", ("place", name.Text), ("sector", sector));
        }
        foreach (var stair in chart.Stairs)
            _stairLots.Add(stair.Lot);
    }

    private Vector2 Gutter => new Vector2(28f, 22f) * UIScale;

    public void Fit()
    {
        Offset = Vector2.Zero;
        var extent = Player is { } player ? Vector2.Distance(_chart.Origin, player) + 16f : 0f;
        ActualRadarRange = Math.Min(WorldMaxRange, Math.Max(_chart.Radius * 1.55f, extent * 1.32f));
    }

    public void Locate()
    {
        if (Player is not { } player)
            return;
        Offset = player - _chart.Origin;
        ActualRadarRange = Math.Min(ActualRadarRange, 92f);
    }

    private Vector2 Screen(Vector2 world) => ScalePosition((world - _chart.Origin - Offset) * new Vector2(1, -1), MinimapScale, PixelSize / 2f);

    protected override void KeyBindDown(GUIBoundKeyEventArgs args)
    {
        base.KeyBindDown(args);
        if (args.Handled || args.Function != EngineKeyFunctions.UIClick || _draggin)
            return;
        if (args.RelativePixelPosition.X < Gutter.X || args.RelativePixelPosition.Y < Gutter.Y)
        {
            args.Handle();
            return;
        }
        var relative = (args.RelativePixelPosition - PixelSize / 2f) / MinimapScale;
        _system.Waypoint = _chart.Origin + Offset + new Vector2(relative.X, -relative.Y);
        args.Handle();
    }

    protected override void MouseWheel(GUIMouseWheelEventArgs args)
    {
        var range = ActualRadarRange;
        base.MouseWheel(args);
        _cursor = args.RelativePixelPosition;
        var cursor = args.RelativePixelPosition - PixelSize / 2f;
        Offset += new Vector2(cursor.X, -cursor.Y) * ((range - ActualRadarRange) / ScaledMinimapRadius);
        args.Handle();
    }

    protected override void MouseMove(GUIMouseMoveEventArgs args)
    {
        base.MouseMove(args);
        _cursor = args.RelativePixelPosition;
    }

    protected override void MouseExited()
    {
        base.MouseExited();
        _cursor = null;
    }

    protected override void Draw(DrawingHandleScreen handle)
    {
        base.Draw(handle);
        var gutter = Gutter;
        if (PixelSize.X <= gutter.X || PixelSize.Y <= gutter.Y)
            return;
        if (_labelScale != UIScale)
        {
            _hoverLabelIndex = -1;
            _labelScale = UIScale;
            var digit = _font.GetCharMetrics(new Rune('8'), UIScale);
            var ascent = _font.GetAscent(UIScale);
            _rowInkHeight = digit?.Height ?? _font.GetLineHeight(UIScale);
            _rowTextOffset = (digit?.BearingY ?? ascent) - ascent - _rowInkHeight / 2f;
            _scale10.Width = handle.GetDimensions(_font, _scale10.Text, UIScale).X;
            _scale50.Width = handle.GetDimensions(_font, _scale50.Text, UIScale).X;
            _scale100.Width = handle.GetDimensions(_font, _scale100.Text, UIScale).X;
            for (var i = 0; i < DistrictChart.SectorCount; i++)
            {
                _columns[i].Size = handle.GetDimensions(_font, _columns[i].Text, UIScale);
                _rows[i].Size = handle.GetDimensions(_font, _rows[i].Text, UIScale);
            }
        }
        var plot = new UIBox2(gutter, PixelSize);
        var scale = MinimapScale;
        var sectorStep = DistrictChart.SectorSize * scale;
        var gridStart = Screen(_chart.Origin) - new Vector2(DistrictChart.SectorExtent * scale);
        var gridEnd = gridStart + new Vector2(sectorStep * DistrictChart.SectorCount);
        var visibleStart = Vector2.Max(plot.TopLeft, gridStart);
        var visibleEnd = Vector2.Min(plot.BottomRight, gridEnd);
        var gridVisible = visibleStart.X < visibleEnd.X && visibleStart.Y < visibleEnd.Y;
        handle.DrawRect(PixelSizeBox, _ink);
        if (gridVisible)
        {
            for (var i = 0; i <= DistrictChart.SectorCount; i++)
            {
                var edge = gridStart + new Vector2(i * sectorStep);
                if (edge.X >= visibleStart.X && edge.X <= visibleEnd.X)
                    handle.DrawLine(new Vector2(edge.X, visibleStart.Y), new Vector2(edge.X, visibleEnd.Y), _grid);
                if (edge.Y >= visibleStart.Y && edge.Y <= visibleEnd.Y)
                    handle.DrawLine(new Vector2(visibleStart.X, edge.Y), new Vector2(visibleEnd.X, edge.Y), _grid);
            }
        }

        _lines.Clear();
        foreach (var point in _chart.Paths)
            _lines.Add(Screen(point + new Vector2(0.5f)));
        if (_lines.Count > 0)
            handle.DrawPrimitives(DrawPrimitiveTopology.LineList, _lines, _path);
        var half = new Vector2(Math.Max(1f, scale * 1.45f));
        for (var i = 1; i < _chart.Streets.Count; i += 2)
        {
            var a = Screen(_chart.Streets[i - 1] + new Vector2(0.5f));
            var b = Screen(_chart.Streets[i] + new Vector2(0.5f));
            handle.DrawRect(new UIBox2(Vector2.Min(a, b) - half, Vector2.Max(a, b) + half), _street);
        }

        var hovering = !_draggin && _cursor is { } mouse && plot.Contains(mouse);
        var cursor = _cursor.GetValueOrDefault();
        var hovered = -1;
        var hoverArea = float.PositiveInfinity;
        for (var i = 0; i < _chart.Lots.Count; i++)
        {
            var (bounds, place) = _chart.Lots[i];
            var rect = new UIBox2(Screen(bounds.TopLeft), Screen(bounds.BottomRight));
            if (!rect.Intersects(plot))
                continue;
            if (hovering && _hoverNames[i] != null && rect.Contains(cursor, false))
            {
                var area = rect.Width * rect.Height;
                if (area < hoverArea)
                {
                    hoverArea = area;
                    hovered = i;
                }
            }
            var color = place switch
            {
                DistrictPlace.Warehouse or DistrictPlace.Laboratory or DistrictPlace.Surplus => _pin,
                DistrictPlace.Clinic or DistrictPlace.Hospital => new Color(239, 140, 131),
                DistrictPlace.Camp or DistrictPlace.Shelter or DistrictPlace.Plaza => new Color(145, 200, 178),
                DistrictPlace.Works => new Color(208, 153, 102),
                DistrictPlace.Park => new Color(97, 153, 90),
                _ => new Color(127, 143, 140),
            };
            handle.DrawRect(rect, color.WithAlpha(0.42f));
            handle.DrawRect(rect, color, false);
        }

        if (Depth < 0)
        {
            _lines.Clear();
            foreach (var point in _chart.Tunnels)
                _lines.Add(Screen(point + new Vector2(0.5f)));
            if (_lines.Count > 0)
                handle.DrawPrimitives(DrawPrimitiveTopology.LineList, _lines, _signal);
        }
        _occupied.Clear();
        var size = new Vector2(Math.Clamp(scale / 2f, 2f * UIScale, 5f * UIScale));
        foreach (var stair in _chart.Stairs)
        {
            if (stair.From != Depth && stair.From + 1 != Depth)
                continue;
            var center = Screen(stair.Tile + new Vector2(0.5f));
            var marker = new UIBox2(center - size, center + size);
            if (!marker.Intersects(plot))
                continue;
            _occupied.Add(marker);
            handle.DrawRect(marker, _ink);
            handle.DrawRect(marker, stair.From < 0 ? _signal : _pin, stair.From == Depth);
        }

        if (hovered >= 0)
        {
            var bounds = _chart.Lots[hovered].Bounds;
            handle.DrawRect(new UIBox2(Screen(bounds.TopLeft), Screen(bounds.BottomRight)), _text, false);
        }

        if (Player is { } position)
            Mark(handle, position, _signal, true);
        if (_system.Waypoint is { } waypoint)
        {
            if (Player is { } start)
                handle.DrawLine(Screen(start), Screen(waypoint), _pin.WithAlpha(0.7f));
            Mark(handle, waypoint, _pin, false);
        }

        var topRail = new UIBox2(0, 0, PixelSize.X, gutter.Y);
        var leftRail = new UIBox2(0, gutter.Y, gutter.X, PixelSize.Y);
        handle.DrawRect(topRail, _ink);
        handle.DrawRect(leftRail, _ink);
        handle.DrawLine(new Vector2(gutter.X, gutter.Y), new Vector2(PixelSize.X, gutter.Y), _grid);
        handle.DrawLine(new Vector2(gutter.X, gutter.Y), new Vector2(gutter.X, PixelSize.Y), _grid);
        handle.DrawString(_font, new Vector2(9f, 3f) * UIScale, _north, UIScale, _text, TextOutline.Default);
        if (gridVisible)
            DrawHeadings(handle, gridStart, visibleStart, visibleEnd, sectorStep, gutter);

        _occupied.Add(topRail);
        _occupied.Add(leftRail);
        var padding = 8f * UIScale;
        var ruler = new Vector2(gutter.X + padding, PixelSize.Y - padding);
        var meters = WorldRange < 110f ? 10 : WorldRange < 500f ? 50 : 100;
        var rulerStep = meters * scale;
        var (rulerText, rulerWidth) = meters == 10 ? _scale10 : meters == 50 ? _scale50 : _scale100;
        handle.DrawLine(ruler, ruler + new Vector2(rulerStep, 0), _text);
        handle.DrawString(_font, ruler - new Vector2(0, 19f * UIScale), rulerText, UIScale, _text, TextOutline.Default);
        _occupied.Add(UIBox2.FromDimensions(ruler - new Vector2(UIScale, 20f * UIScale),
            new Vector2(Math.Max(rulerStep, rulerWidth) + 2f * UIScale, 22f * UIScale)));

        if (hovered >= 0 && !LabelHovered(handle, hovered, plot, padding))
            hovered = -1;

        for (var tier = 0; tier < 3; tier++)
        {
            if (tier == 2 && WorldRange > 125f)
                break;
            for (var i = 0; i < _chart.Lots.Count; i++)
            {
                var (bounds, place) = _chart.Lots[i];
                if (i == hovered || place == DistrictPlace.Building || tier != (place <= DistrictPlace.Plaza ? 0 : place <= DistrictPlace.Park ? 1 : 2))
                    continue;
                var point = Screen(bounds.Center);
                if (plot.Contains(point))
                {
                    var label = SiteLabel(handle, place);
                    var color = place <= DistrictPlace.Surplus ? _pin : _text;
                    var at = point - label.Size / 2f;
                    if (!DrawLabel(handle, at, label, color) && _stairLots.Contains(i))
                        DrawLabel(handle, at - new Vector2(0f, label.Size.Y + padding), label, color);
                }
            }
        }
    }

    private void DrawHeadings(DrawingHandleScreen handle, Vector2 start, Vector2 visibleStart, Vector2 visibleEnd, float step, Vector2 gutter)
    {
        var gap = 2f * UIScale;
        for (var i = 0; i < DistrictChart.SectorCount; i++)
        {
            var a = Vector2.Max(visibleStart, start + new Vector2(i * step));
            var b = Vector2.Min(visibleEnd, start + new Vector2((i + 1) * step));
            var mid = (a + b) / 2f;
            var (column, columnSize) = _columns[i];
            var (row, rowSize) = _rows[i];
            if (b.X - a.X >= columnSize.X + gap)
                handle.DrawString(_font, (new Vector2(mid.X, gutter.Y / 2f) - columnSize / 2f).Floored(), column, UIScale, _gridText);
            if (b.Y - a.Y >= _rowInkHeight + gap)
                handle.DrawString(_font, new Vector2((gutter.X - rowSize.X) / 2f, mid.Y + _rowTextOffset).Floored(), row, UIScale, _gridText);
        }
    }

    private void Mark(DrawingHandleScreen handle, Vector2 position, Color color, bool filled)
    {
        var center = Screen(position);
        var radius = 5f * UIScale;
        handle.DrawCircle(center, radius + UIScale, _ink);
        handle.DrawCircle(center, radius, color, filled);
        if (!filled)
            handle.DrawCircle(center, 1.5f * UIScale, color);
        var gap = new Vector2(8f * UIScale);
        _occupied.Add(new UIBox2(center - gap, center + gap));
    }

    private (string Text, Vector2 Size) SiteLabel(DrawingHandleScreen handle, DistrictPlace place)
    {
        var label = _names[place];
        if (label.Scale != UIScale)
        {
            label.Size = handle.GetDimensions(_font, label.Text, UIScale);
            label.Scale = UIScale;
            _names[place] = label;
        }
        return (label.Text, label.Size);
    }

    private bool LabelHovered(DrawingHandleScreen handle, int index, UIBox2 plot, float padding)
    {
        if (_hoverNames[index] is not { } text)
            return false;
        if (_hoverLabelIndex != index || _hoverDepth != Depth)
        {
            if (_stairLots.Contains(index))
            {
                var up = false;
                var down = false;
                foreach (var stair in _chart.Stairs)
                {
                    if (stair.Lot != index)
                        continue;
                    up |= stair.From == Depth;
                    down |= stair.From + 1 == Depth;
                }
                if (up || down)
                {
                    var key = Depth switch
                    {
                        0 => up ? "district-map-stairs" : "district-map-service",
                        _ when up && down => "district-map-both",
                        _ => up ? "district-map-up" : "district-map-down",
                    };
                    text = Loc.GetString(key, ("place", text));
                }
            }
            _hoverLabel = (text, handle.GetDimensions(_font, text, UIScale));
            _hoverLabelIndex = index;
            _hoverDepth = Depth;
        }
        var bounds = _chart.Lots[index].Bounds;
        var width = _hoverLabel.Size.X;
        var left = plot.Left + padding;
        var right = plot.Right - padding - width;
        var x = Math.Clamp(Screen(bounds.Center).X - width / 2f, left, Math.Max(left, right));
        return DrawLabel(handle, new Vector2(x, Screen(bounds.TopLeft).Y - padding - _hoverLabel.Size.Y), _hoverLabel, _pin)
            || DrawLabel(handle, new Vector2(x, Screen(bounds.BottomRight).Y + padding), _hoverLabel, _pin)
            || DrawLabel(handle, new Vector2(right, plot.Bottom - padding - _hoverLabel.Size.Y), _hoverLabel, _pin)
            || DrawLabel(handle, new Vector2(right, plot.Top + padding), _hoverLabel, _pin);
    }

    private bool DrawLabel(DrawingHandleScreen handle, Vector2 position, (string Text, Vector2 Size) label, Color color)
    {
        var inset = new Vector2(3f, 1f) * UIScale;
        var box = new UIBox2(position - inset, position + label.Size + inset);
        if (box.Left < 0 || box.Top < 0 || box.Right > PixelSize.X || box.Bottom > PixelSize.Y)
            return false;
        foreach (var taken in _occupied)
        {
            if (box.Intersects(taken))
                return false;
        }
        _occupied.Add(box);
        handle.DrawRect(box, _ink.WithAlpha(0.86f));
        handle.DrawString(_font, position, label.Text, UIScale, color);
        return true;
    }
}
