using System.Numerics;
using Content.Shared._Mono.Sector.UI;
using Robust.Client.Graphics;
using Robust.Client.UserInterface;
using Robust.Shared.Input;

namespace Content.Client._Mono.Sector.UI;

public sealed class StrategicMountMap : Control
{
    private List<(Vector2 Origin, int Width, Color Tint)> _rows = new();
    private List<Vector2> _outlines = new();
    private List<Vector2> _hatching = new();
    private List<Vector2> _extensionMarks = new();
    private List<Vector2> _screenLines = new();
    private StrategicMountLayout? _layout;
    private int _spacing;
    private Vector2 _center;
    private Vector2 _extent;
    private float _zoom = 1;
    private Vector2 _offset;
    private Vector2i? _hover;
    public Vector2i? Selected { get; private set; }
    public event Action? Picked;

    public StrategicMountMap()
    {
        MouseFilter = MouseFilterMode.Stop;
        RectClipContent = true;
    }

    public void SetLayout(StrategicMountLayout layout, int spacing)
    {
        _layout = layout;
        _spacing = spacing;
        _rows.Clear();
        _outlines.Clear();
        _hatching.Clear();
        _extensionMarks.Clear();
        var rim = new HashSet<Vector2i>();
        var min = new Vector2(float.MaxValue);
        var max = new Vector2(float.MinValue);
        foreach (var (origin, chunk) in layout.Chunks)
        {
            var clear = chunk.Floor & ~chunk.Blocked;
            var obstructed = chunk.Blocked & ~chunk.Walls;
            for (var bits = chunk.Floor; bits != 0; bits &= bits - 1)
            {
                var index = BitOperations.TrailingZeroCount(bits);
                var tile = origin + new Vector2i(index % 8, index / 8);
                var bit = 1UL << index;
                var wall = (chunk.Walls & bit) != 0;
                if (wall)
                {
                    _hatching.Add(tile + Vector2i.Up);
                    _hatching.Add(tile + Vector2i.Right);
                }
                else if ((clear & bit) != 0 && layout.Blocker(tile, spacing) != null)
                    obstructed |= bit;

                Edge(tile + Vector2i.Left, tile, tile + Vector2i.Up, wall);
                Edge(tile + Vector2i.Right, tile + Vector2i.Right, tile + Vector2i.One, wall);
                Edge(tile + Vector2i.Down, tile, tile + Vector2i.Right, wall);
                Edge(tile + Vector2i.Up, tile + Vector2i.Up, tile + Vector2i.One, wall);
            }
            clear &= ~obstructed;
            for (var y = 0; y < 8; y++)
            {
                var x = 0;
                while (x < 8)
                {
                    var start = x++;
                    var tile = origin + new Vector2i(start, y);
                    var bit = StrategicMountLayout.Bit(tile);
                    if ((chunk.Floor & bit) == 0)
                        continue;
                    var (mask, tint) = (chunk.Walls & bit) != 0 ? (chunk.Walls, new Color(13, 27, 20)) :
                        (obstructed & bit) != 0 ? (obstructed, new Color(114, 63, 33)) : (clear, new Color(30, 78, 52));
                    while (x < 8 && (mask & (bit << (x - start))) != 0)
                        x++;
                    _rows.Add((tile, x - start, tint));
                    min = Vector2.Min(min, tile);
                    max = Vector2.Max(max, (Vector2) tile + new Vector2(x - start, 1));
                }
            }
        }
        foreach (var tile in rim)
        {
            if (layout.Blocker(tile, spacing) != null)
                continue;
            _rows.Add((tile, 1, new Color(25, 75, 94)));
            var center = (Vector2) tile + new Vector2(0.5f);
            _extensionMarks.Add(center - Vector2.UnitX * 0.3f);
            _extensionMarks.Add(center + Vector2.UnitX * 0.3f);
            _extensionMarks.Add(center - Vector2.UnitY * 0.3f);
            _extensionMarks.Add(center + Vector2.UnitY * 0.3f);
        }
        _center = (min + max) / 2;
        _extent = Vector2.Max(Vector2.One, max - min + new Vector2(2));

        void Edge(Vector2i neighbor, Vector2i start, Vector2i end, bool wall)
        {
            if (!layout.HasFloor(neighbor))
                rim.Add(neighbor);
            else if (!wall || (layout.Chunks[StrategicMountLayout.Chunk(neighbor)].Walls & StrategicMountLayout.Bit(neighbor)) != 0)
                return;
            _outlines.Add(start);
            _outlines.Add(end);
        }
    }

    private float Scale => _zoom * MathF.Max(0.01f, MathF.Min((PixelWidth - 16) / _extent.X, (PixelHeight - 16) / _extent.Y));
    private Vector2 ToScreen(Vector2 tile) => (tile - _center - _offset) * new Vector2(Scale, -Scale) + (Vector2) PixelSize / 2;
    private Vector2 ToGrid(Vector2 pixel) => (pixel - (Vector2) PixelSize / 2) / new Vector2(Scale, -Scale) + _center + _offset;

    private void DrawLines(DrawingHandleScreen handle, List<Vector2> lines, Color color, float scale)
    {
        _screenLines.Clear();
        var offset = ToScreen(Vector2.Zero);
        var factor = new Vector2(scale, -scale);
        foreach (var point in lines)
            _screenLines.Add(point * factor + offset);
        if (_screenLines.Count != 0)
            handle.DrawPrimitives(DrawPrimitiveTopology.LineList, _screenLines, color);
    }

    protected override void Draw(DrawingHandleScreen handle)
    {
        base.Draw(handle);
        handle.DrawRect(new UIBox2(Vector2.Zero, PixelSize), new Color(12, 14, 12));
        if (_layout == null)
            return;
        var scale = Scale;
        foreach (var (origin, width, tint) in _rows)
        {
            var pos = ToScreen(origin);
            var right = pos.X + width * scale;
            if (pos.X > PixelWidth || right < 0 || pos.Y < 0 || pos.Y - scale > PixelHeight)
                continue;
            if (scale < 12 * UIScale)
            {
                handle.DrawRect(new UIBox2(pos.X, pos.Y - scale, right, pos.Y), tint);
                continue;
            }
            for (var x = 0; x < width; x++)
            {
                var left = pos.X + x * scale;
                handle.DrawRect(new UIBox2(left, pos.Y - scale, left + scale - 1, pos.Y - 1), tint);
            }
        }
        if (scale >= 4 * UIScale)
            DrawLines(handle, _hatching, new Color(82, 153, 96), scale);
        DrawLines(handle, _outlines, new Color(136, 216, 141), scale);
        DrawLines(handle, _extensionMarks, new Color(130, 221, 247), scale);
        var terminal = ToScreen((Vector2) _layout.Terminal + new Vector2(0.5f));
        handle.DrawCircle(terminal, 6 * UIScale, Color.Black);
        handle.DrawCircle(terminal, 4 * UIScale, Color.Cyan);
        foreach (var slot in _layout.Slots)
        {
            var pos = ToScreen((Vector2) slot.Tile + new Vector2(0.5f));
            var radius = MathF.Max(4 * UIScale, scale * 0.4f);
            handle.DrawCircle(pos, _spacing * scale, new Color(239, 163, 109, 170), false);
            handle.DrawCircle(pos, radius + 2 * UIScale, Color.Black);
            handle.DrawCircle(pos, radius, Color.White);
            if (slot.Available)
                handle.DrawCircle(pos, radius * 0.6f, Color.Black);
        }
        if (Selected is { } selected)
        {
            var pos = ToScreen((Vector2) selected + new Vector2(0.5f));
            var radius = MathF.Max(8 * UIScale, scale * 0.65f);
            handle.DrawCircle(pos, radius, Color.Gold, false);
            handle.DrawCircle(pos, radius + 1, Color.Gold, false);
        }
        if (_hover is { } tile)
        {
            var pos = ToScreen(tile);
            handle.DrawRect(new UIBox2(pos.X, pos.Y - scale, pos.X + scale, pos.Y),
                _layout.Blocker(tile, _spacing) == null ? Color.White : Color.OrangeRed, false);
        }
    }

    private Vector2i PickTile(Vector2 pixel)
    {
        var grid = ToGrid(pixel);
        var tile = grid.Floored();
        if (_layout == null || Scale >= 8 * UIScale)
            return tile;
        var best = 16 * UIScale * UIScale;
        foreach (var slot in _layout.Slots)
        {
            var distance = Vector2.DistanceSquared(pixel, ToScreen((Vector2) slot.Tile + new Vector2(0.5f)));
            if (distance >= best)
                continue;
            best = distance;
            tile = slot.Tile;
        }
        return tile;
    }

    protected override void MouseWheel(GUIMouseWheelEventArgs args)
    {
        base.MouseWheel(args);
        if (_layout == null)
            return;
        var before = ToGrid(args.RelativePixelPosition);
        _zoom = Math.Clamp(_zoom * MathF.Pow(1.3f, args.Delta.Y), 1, 16);
        _offset = _zoom == 1 ? Vector2.Zero : _offset + before - ToGrid(args.RelativePixelPosition);
        _hover = PickTile(args.RelativePixelPosition);
        args.Handle();
    }

    protected override void MouseMove(GUIMouseMoveEventArgs args)
    {
        base.MouseMove(args);
        if (_layout != null)
            _hover = PickTile(args.RelativePixelPosition);
    }

    protected override void MouseExited()
    {
        base.MouseExited();
        _hover = null;
    }

    protected override void KeyBindDown(GUIBoundKeyEventArgs args)
    {
        base.KeyBindDown(args);
        if (args.Handled || args.Function != EngineKeyFunctions.UIClick || _layout == null)
            return;
        Selected = PickTile(args.RelativePixelPosition);
        Picked?.Invoke();
        args.Handle();
    }
}
