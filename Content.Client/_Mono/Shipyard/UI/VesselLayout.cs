using System.Numerics;
using Content.Client.Shuttles.UI;
using Robust.Client.Graphics;
using Robust.Client.UserInterface;
using Robust.Client.UserInterface.Controls;
using Robust.Shared.Input;

namespace Content.Client._Mono.Shipyard.UI;

internal record struct VesselMarker(Vector2 Position, int Index, string Name, bool Empty = false);

public sealed class VesselLayout : Control
{
    private GridDrawData? _layout;
    private List<VesselMarker> _markers = [];
    private Vector2 _center;
    private Vector2 _extent;
    private int _hovered = -1;
    internal int Selected = -1;
    internal event Action<int>? Picked;

    public VesselLayout()
    {
        MouseFilter = MouseFilterMode.Stop;
        RectClipContent = true;
    }

    internal static void RevealRow(ScrollContainer scroll, Control row)
    {
        var top = row.GlobalPosition.Y - scroll.GlobalPosition.Y;
        var overflow = top + row.Height - scroll.Height;
        if (top < 0)
            scroll.VScroll += top;
        else if (overflow > 0)
            scroll.VScroll += overflow;
    }

    internal void SetLayout(GridDrawData? layout, List<VesselMarker> markers, int selected = -1)
    {
        _layout = layout;
        _markers = markers;
        _hovered = -1;
        ToolTip = null;
        Selected = selected;
        _extent = Vector2.Zero;
        var min = new Vector2(float.MaxValue);
        var max = new Vector2(float.MinValue);
        void Include(Vector2 point)
        {
            min = Vector2.Min(min, point);
            max = Vector2.Max(max, point);
        }

        if (layout != null)
        {
            foreach (var point in layout.Vertices)
                Include(point);
        }
        foreach (var marker in markers)
            Include(marker.Position);

        if (min.X > max.X)
            return;
        _center = (min + max) / 2;
        _extent = Vector2.Max(Vector2.One, max - min);
    }

    private Matrix3x2 GridToScreen()
    {
        var available = (Vector2) PixelSize - new Vector2(18 * UIScale);
        var scale = MathF.Max(0, MathF.Min(available.X / _extent.X, available.Y / _extent.Y));
        return Matrix3x2.CreateTranslation(-_center) * Matrix3x2.CreateScale(scale, -scale) *
               Matrix3x2.CreateTranslation((Vector2) PixelSize / 2);
    }

    protected override void Draw(DrawingHandleScreen handle)
    {
        base.Draw(handle);
        handle.DrawRect(new UIBox2(Vector2.Zero, PixelSize), new Color(17, 17, 17));
        if (_extent == Vector2.Zero)
            return;

        var transform = GridToScreen();
        if (_layout != null)
        {
            BaseShuttleControl.DrawGridMesh(handle, transform, _layout, new Color(43, 51, 43), true);
            BaseShuttleControl.DrawGridMesh(handle, transform, _layout, new Color(208, 168, 77), false);
        }

        foreach (var marker in _markers)
        {
            if (marker.Index == Selected)
                continue;
            var pos = Vector2.Transform(marker.Position, transform);
            var color = marker.Index == _hovered ? Color.White : new Color(169, 224, 151);
            handle.DrawCircle(pos, (marker.Empty ? 4 : 3) * UIScale, color, !marker.Empty);
        }

        if (Selected < 0)
            return;
        foreach (var marker in _markers)
        {
            if (marker.Index != Selected)
                continue;
            var pos = Vector2.Transform(marker.Position, transform);
            handle.DrawCircle(pos, 4 * UIScale, Color.Gold, !marker.Empty);
            handle.DrawCircle(pos, 7 * UIScale, Color.Gold, false);
        }
    }

    private VesselMarker? MarkerAt(Vector2 mouse)
    {
        if (_extent == Vector2.Zero)
            return null;

        var transform = GridToScreen();
        VesselMarker? closest = null;
        var distance = 100 * UIScale * UIScale;
        foreach (var marker in _markers)
        {
            var d = Vector2.DistanceSquared(Vector2.Transform(marker.Position, transform), mouse);
            if (d >= distance)
                continue;
            closest = marker;
            distance = d;
        }
        return closest;
    }

    protected override void MouseMove(GUIMouseMoveEventArgs args)
    {
        base.MouseMove(args);
        var marker = MarkerAt(args.RelativePixelPosition);
        var hovered = marker?.Index ?? -1;
        if (_hovered == hovered)
            return;
        _hovered = hovered;
        ToolTip = marker?.Name;
    }

    protected override void MouseExited()
    {
        base.MouseExited();
        _hovered = -1;
        ToolTip = null;
    }

    protected override void KeyBindDown(GUIBoundKeyEventArgs args)
    {
        base.KeyBindDown(args);
        if (args.Handled || args.Function != EngineKeyFunctions.UIClick || MarkerAt(args.RelativePixelPosition) is not { } marker)
            return;

        Picked?.Invoke(marker.Index);
        args.Handle();
    }
}
