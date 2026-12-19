using System.Numerics;
using Content.Client.Shuttles.UI;
using Robust.Client.Graphics;
using Robust.Client.UserInterface;
using Robust.Shared.Input;

namespace Content.Client._Mono.Shipyard.UI;

public sealed class VesselLayout : Control
{
    private VesselLoadout? _loadout;
    private Vector2 _center;
    private Vector2 _extent;
    internal ReferenceEquipment? Selected;
    internal event Action<ReferenceEquipment>? Picked;

    public VesselLayout()
    {
        MouseFilter = MouseFilterMode.Stop;
        RectClipContent = true;
    }

    internal void SetLoadout(VesselLoadout? loadout)
    {
        Selected = null;
        _loadout = loadout;
        _extent = Vector2.Zero;
        if (loadout == null)
            return;

        var min = new Vector2(float.MaxValue);
        var max = new Vector2(float.MinValue);
        void Include(Vector2 point)
        {
            min = Vector2.Min(min, point);
            max = Vector2.Max(max, point);
        }

        foreach (var point in loadout.Layout.Vertices)
            Include(point);
        foreach (var group in loadout.Groups)
        foreach (var item in group.Items)
        foreach (var point in item.Positions)
            Include(point);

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
        if (_loadout == null || _extent == Vector2.Zero)
            return;

        var transform = GridToScreen();
        BaseShuttleControl.DrawGridMesh(handle, transform, _loadout.Layout, new Color(43, 51, 43), true);
        BaseShuttleControl.DrawGridMesh(handle, transform, _loadout.Layout, new Color(208, 168, 77), false);
        foreach (var group in _loadout.Groups)
        foreach (var item in group.Items)
        foreach (var point in item.Positions)
            handle.DrawCircle(Vector2.Transform(point, transform), 3 * UIScale, new Color(169, 224, 151));

        if (Selected == null)
            return;

        foreach (var point in Selected.Positions)
        {
            var pos = Vector2.Transform(point, transform);
            handle.DrawCircle(pos, 4 * UIScale, Color.Gold);
            handle.DrawCircle(pos, 7 * UIScale, Color.Gold, false);
        }
    }

    protected override void KeyBindDown(GUIBoundKeyEventArgs args)
    {
        base.KeyBindDown(args);
        if (args.Handled || args.Function != EngineKeyFunctions.UIClick || _loadout == null || _extent == Vector2.Zero)
            return;

        var transform = GridToScreen();
        ReferenceEquipment? closest = null;
        var distance = 10 * UIScale;
        foreach (var group in _loadout.Groups)
        foreach (var item in group.Items)
        foreach (var point in item.Positions)
        {
            var d = Vector2.Distance(Vector2.Transform(point, transform), args.RelativePosition * UIScale);
            if (d >= distance)
                continue;
            closest = item;
            distance = d;
        }

        if (closest != null)
        {
            Picked?.Invoke(closest);
            args.Handle();
        }
    }
}
