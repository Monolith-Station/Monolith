using System.Numerics;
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
    private Dictionary<DistrictPlace, (string Text, Vector2 Size)> _names = new();
    private List<UIBox2> _occupied = new();
    private List<Vector2> _lines = new();
    private float _labelScale;
    private string _north = Loc.GetString("district-map-north");
    private string _scale = Loc.GetString("district-map-scale", ("meters", 50));
    private int _meters = 50;
    private Color _street = new(178, 170, 144);
    private Color _path = new(137, 132, 116);
    private Color _signal = new(126, 241, 203);
    private Color _pin = new(255, 189, 88);
    private Color _ink = new(19, 25, 23);
    private Color _text = new(229, 232, 214);
    public Vector2? Player;

    internal DistrictMapControl(DistrictMapSystem system, DistrictChart chart) : base(26, 1000, chart.Radius * 1.55f)
    {
        _system = system;
        _chart = chart;
        _font = new VectorFont(IoCManager.Resolve<IResourceCache>().GetResource<FontResource>("/Fonts/NotoSans/NotoSans-Regular.ttf"), 10);
        Draggable = true;
        SetSize = new Vector2(648, 500);
    }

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
        var relative = (args.RelativePixelPosition - PixelSize / 2f) / MinimapScale;
        _system.Waypoint = _chart.Origin + Offset + new Vector2(relative.X, -relative.Y);
        args.Handle();
    }

    protected override void MouseWheel(GUIMouseWheelEventArgs args)
    {
        var range = ActualRadarRange;
        base.MouseWheel(args);
        var cursor = args.RelativePixelPosition - PixelSize / 2f;
        Offset += new Vector2(cursor.X, -cursor.Y) * ((range - ActualRadarRange) / ScaledMinimapRadius);
        args.Handle();
    }

    protected override void Draw(DrawingHandleScreen handle)
    {
        base.Draw(handle);
        if (PixelSize.X <= 0 || PixelSize.Y <= 0)
            return;
        if (_labelScale != UIScale)
        {
            _names.Clear();
            _labelScale = UIScale;
        }
        handle.DrawRect(PixelSizeBox, _ink);
        var scale = MinimapScale;
        var meters = WorldRange < 110f ? 10 : WorldRange < 500f ? 50 : 100;
        if (_meters != meters)
        {
            _scale = Loc.GetString("district-map-scale", ("meters", meters));
            _meters = meters;
        }
        var step = meters * scale;
        var center = Screen(_chart.Origin);
        var grid = new Color(41, 49, 44);
        for (var x = center.X % step; x < PixelSize.X; x += step)
            handle.DrawLine(new Vector2(x, 0), new Vector2(x, PixelSize.Y), grid);
        for (var y = center.Y % step; y < PixelSize.Y; y += step)
            handle.DrawLine(new Vector2(0, y), new Vector2(PixelSize.X, y), grid);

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

        foreach (var (bounds, place) in _chart.Lots)
        {
            var rect = new UIBox2(Screen(bounds.TopLeft), Screen(bounds.BottomRight));
            if (!rect.Intersects(PixelSizeBox))
                continue;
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

        _occupied.Clear();
        var padding = new Vector2(8f * UIScale);
        var ruler = new Vector2(padding.X, PixelSize.Y - padding.Y);
        handle.DrawLine(ruler, ruler + new Vector2(step, 0), _text);
        handle.DrawString(_font, ruler - new Vector2(0, 19f * UIScale), _scale, UIScale, _text, TextOutline.Default);
        handle.DrawString(_font, padding, _north, UIScale, _text, TextOutline.Default);
        _occupied.Add(UIBox2.FromDimensions(Vector2.Zero, new Vector2(32, 32) * UIScale));
        _occupied.Add(UIBox2.FromDimensions(ruler - new Vector2(0, 20f * UIScale), new Vector2(step, 22f * UIScale)));
        if (Player is { } position)
            Mark(handle, position, _signal, true);
        if (_system.Waypoint is { } waypoint)
        {
            if (Player is { } start)
                handle.DrawLine(Screen(start), Screen(waypoint), _pin.WithAlpha(0.7f));
            Mark(handle, waypoint, _pin, false);
        }

        for (var tier = 0; tier < 3; tier++)
        {
            if (tier == 2 && WorldRange > 125f)
                break;
            foreach (var (bounds, place) in _chart.Lots)
            {
                if (place == DistrictPlace.Building || tier != (place <= DistrictPlace.Plaza ? 0 : place <= DistrictPlace.Park ? 1 : 2))
                    continue;
                var point = Screen(bounds.Center);
                if (PixelSizeBox.Contains(point.Floored()))
                    LabelSite(handle, point, place);
            }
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

    private void LabelSite(DrawingHandleScreen handle, Vector2 center, DistrictPlace place)
    {
        if (!_names.TryGetValue(place, out var label))
        {
            var name = Loc.GetString($"district-map-{place.ToString().ToLowerInvariant()}");
            _names[place] = label = (name, handle.GetDimensions(_font, name, UIScale));
        }
        var inset = new Vector2(3f, 1f) * UIScale;
        var half = label.Size / 2f + inset;
        var box = new UIBox2(center - half, center + half);
        if (box.Left < 0 || box.Top < 0 || box.Right > PixelSize.X || box.Bottom > PixelSize.Y)
            return;
        foreach (var taken in _occupied)
        {
            if (box.Intersects(taken))
                return;
        }
        _occupied.Add(box);
        handle.DrawRect(box, _ink.WithAlpha(0.86f));
        handle.DrawString(_font, box.TopLeft + inset, label.Text, UIScale, place <= DistrictPlace.Surplus ? _pin : _text);
    }
}
